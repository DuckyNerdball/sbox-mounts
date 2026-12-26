using Sandbox;
using System;
using System.Collections.Generic;
using System.Linq;

namespace SourceEngine2.CounterStrike2;

// CS2 smoke journals advance once per seven server ticks. Density and horizontal
// flow travel between adjacent 20-unit cells. The renderer handles temporary holes.
sealed class SmokeGrid( Scene scene, Vector3 origin )
{
	internal const int Side = 32, Layer = Side * Side, Count = Side * Layer;
	internal const float Size = 20, Diameter = Side * Size, Interval = 7f / 64;
	internal const int Stop = 174;
	const float Full = 50;
	const int SourceCount = 44, WallSourceCount = 43;
	const int Middle = 16 + 16 * Side + 16 * Layer;

	enum State : byte { Unknown, Solid, New, Active }

	struct Cell
	{
		public float Density, Next;
		public State State;
		public byte Flow, NextFlow;
	}

	// Movable props obstruct smoke too. Actors and projectiles passing through
	// the cloud must not leave permanent holes in the grid.
	readonly SceneTrace obstacles = scene.Trace.WithoutTags( "trigger", "playerclip", "player", "playercontroller", "npc", "projectile" );
	readonly Cell[] grid = new Cell[Count];
	readonly List<int> sources = new( SourceCount );
	readonly Dictionary<PhysicsBody, (Transform Transform, List<int> Cells)> obstructions = new();
	internal readonly List<int> Cells = new();
	internal int Frame { get; private set; }

	internal Vector3 Position( int i ) => origin + (new Vector3( i % Side, i / Side % Side, i / Layer ) - Vector3.One * 15.5f) * Size;

	internal float Density( int i ) => grid[i].Density / Full;

	internal bool Contains( Vector3 point )
	{
		// Match the volume sampler between cell centres, especially along walls.
		var p = (point - origin) / Size + Vector3.One * 15.5f;
		if ( p.x < 0 || p.x >= Side - 1 || p.y < 0 || p.y >= Side - 1 || p.z < 0 || p.z >= Side - 1 ) return false;
		int i = (int)p.x + (int)p.y * Side + (int)p.z * Layer;
		float x = p.x - (int)p.x, y = p.y - (int)p.y, z = p.z - (int)p.z;
		int cx = (int)(p.x + 0.5f), cy = (int)(p.y + 0.5f), cz = (int)(p.z + 0.5f);
		if ( grid[cx + cy * Side + cz * Layer].State == State.Solid )
			return TouchesSmoke( point, cx, cy, cz );

		float total = 0;
		for ( int dz = 0; dz <= 1; dz++ )
		for ( int dy = 0; dy <= 1; dy++ )
		for ( int dx = 0; dx <= 1; dx++ )
		{
			int j = i + dx + dy * Side + dz * Layer;
			float value = Density( j );
			if ( value <= 0 ) continue;

			total += value * (dx == 0 ? 1 - x : x) * (dy == 0 ? 1 - y : y) * (dz == 0 ? 1 - z : z);
			if ( total > 0.03f ) return true;
		}
		return false;
	}

	// A wall can exclude a whole voxel while a flame occupies its open side.
	// Only count neighbouring smoke that can actually reach the flame.
	bool TouchesSmoke( Vector3 point, int x, int y, int z )
	{
		for ( int k = Math.Max( z - 1, 0 ); k <= Math.Min( z + 1, Side - 1 ); k++ )
		for ( int j = Math.Max( y - 1, 0 ); j <= Math.Min( y + 1, Side - 1 ); j++ )
		for ( int i = Math.Max( x - 1, 0 ); i <= Math.Min( x + 1, Side - 1 ); i++ )
		{
			int index = i + j * Side + k * Layer;
			if ( Density( index ) <= 0.03f ) continue;
			var hit = obstacles.Ray( Position( index ), point ).Run();
			if ( !hit.Hit && !hit.StartedSolid ) return true;
		}
		return false;
	}

	// A point test misses thin walls that cut through the middle of a voxel.
	bool Clear( int i, int from )
	{
		if ( grid[i].State == State.Solid ) return false;
		var p = Position( i );
		var hit = obstacles.Box( Vector3.One * Size, Position( from ), p ).Run();
		if ( !hit.StartedSolid && !hit.Hit ) return true;

		// A diagonal sweep can clip a corner while the destination is empty.
		// Only cache hits confined to the source and destination cells.
		if ( Math.Abs( i - from ) is 0 or 1 or Side or Layer )
		{
			grid[i].State = State.Solid;
			if ( hit.Body is { BodyType: not PhysicsBodyType.Static } body )
			{
				if ( !obstructions.TryGetValue( body, out var entry ) )
					obstructions[body] = entry = (body.Transform, []);
				entry.Cells.Add( i );
			}
		}
		return false;
	}

	void Open( int i, float density )
	{
		grid[i] = new Cell { State = State.New, Density = density, Next = density };
		Cells.Add( i );
	}

	// The server journals contain a dense core and more widely spaced sources.
	// Approximate their placement by taking the closest unobstructed cells first.
	static readonly int[] Candidates = BuildCandidates();

	static int[] BuildCandidates()
	{
		var offsets = new List<(int Index, float Distance)>();
		for ( int z = 0; z <= 4; z += 2 )
		for ( int y = -5; y <= 5; y += 2 )
		for ( int x = -5; x <= 5; x += 2 )
		{
			float distance = x * x + y * y + (z - 1) * (z - 1) * 1.5f;
			if ( distance <= 40 ) offsets.Add( (x + y * Side + z * Layer, distance) );
		}

		return offsets.OrderBy( p => p.Distance ).Select( p => Middle + p.Index ).ToArray();
	}

	// The two-cell lattice starts on the trailing side of each horizontal axis.
	internal static byte SourceOffset( Vector3 approach ) =>
		(byte)((approach.x > 0 ? 1 : 0) + (approach.y > 0 ? Side : 0));

	internal void Fill( byte offset )
	{
		// In open air the lowest row starts three cells below the burst.
		// A floor pushes the source layers up and spreads the base out.
		var floor = obstacles.Ray( origin, origin + Vector3.Down * (3 * Size) ).Run();
		int drop = floor.StartedSolid ? 0 : floor.Hit ? (int)(floor.Distance / Size) : 3;
		int middle = Middle - drop * Layer;
		int expected = SourceCount;
		if ( drop == 3 )
			SeedAir( middle - offset, offset );
		else
			expected = SeedGround( middle, offset );

		if ( sources.Count != expected )
		{
			sources.Clear();
			SeedObstructed( drop );
		}

		if ( sources.Count == 0 && Clear( Middle, Middle ) ) sources.Add( Middle );
		Prime();
	}

	// Open ground journals have two broad layers around a raised core.
	int SeedGround( int middle, byte offset )
	{
		int center = middle - offset;
		// When the preferred cell straddles a wall, start on the free side of the burst.
		if ( !Clear( center, center ) )
		{
			int adjacent = middle - (offset ^ 1);
			center = Clear( adjacent, adjacent ) ? adjacent : middle - (offset ^ Side);
		}

		bool positiveX = (center & 1) != 0;
		int side = positiveX ? 2 : -2;
		Span<int> floor = stackalloc int[20];
		int count = 0;
		var bounds = new Rect();
		for ( int y = 4; y >= -4 && count < floor.Length; y -= 2 )
		for ( int x = -4; x <= 4 && count < floor.Length; x += 2 )
		{
			int i = center + x + y * Side;
			if ( !TrySeed( i ) ) continue;
			var point = new Vector2( x / 2, y / 2 );
			bounds = count == 0 ? new Rect( point ) : bounds.AddPoint( point );
			floor[count++] = i;
			if ( x != 0 && (y != 0 || x != side) ) TrySeed( i + 2 * Layer );
		}

		// Against a flush +X wall, CS2 journals have three columns and a
		// staggered inner row. Other wall orientations have different layouts.
		if ( positiveX && bounds.Right == 0 && bounds.Left == -2 && !Clear( center + 1, center + 1 ) )
		{
			SeedPositiveXWall( center );
			return WallSourceCount;
		}

		// A straight wall clips the footprint to a rectangle. Gaps inside it
		// need the obstruction search instead of stacking more smoke above them.
		if ( count < floor.Length && count != (bounds.Width + 1) * (bounds.Height + 1) ) return SourceCount;

		TrySeed( center - 3 * Side + 2 * Layer );
		TrySeed( center + 3 * Side + 2 * Layer );

		// Reserve seven sources for the core before filling the upper layer.
		if ( sources.Count < SourceCount - 7 ) TrySeed( center - 4 + 4 * Layer );
		int top = center + 3 * Layer;
		TrySeed( top - Side );
		TrySeed( top + Side );
		TrySeed( top + side );
		SeedPeak( top + (positiveX ? Side : side) );

		if ( sources.Count < SourceCount )
			FillWallGaps( center, bounds, floor[..count] );

		return SourceCount;
	}

	void SeedPositiveXWall( int center )
	{
		int inner = center - 2;
		for ( int y = -Side; y <= Side; y += 2 * Side )
		{
			TrySeed( center + 3 * y + 2 * Layer );
			TrySeed( center + y + 3 * Layer );
			TrySeed( inner + y );
			TrySeed( inner + y + 2 * Layer );
			TrySeed( inner + 3 * y + Layer );
			TrySeed( inner + 3 * y + 4 * Layer );
			TrySeed( center - 4 + 4 * y + 4 * Layer );
		}

		TrySeed( center - 4 + 4 * Layer );
		TrySeed( center + Side + 4 * Layer );
		TrySeed( center - 1 + Side + 3 * Layer );
		TrySeed( center + 2 * Side + 3 * Layer );

		// A clipped row can extend along the wall instead.
		if ( sources.Count < WallSourceCount ) TrySeed( center - 5 * Side + 2 * Layer );
		if ( sources.Count < WallSourceCount ) TrySeed( center + 5 * Side + 4 * Layer );
	}

	void FillWallGaps( int center, Rect bounds, ReadOnlySpan<int> floor )
	{
		// A two-cell stride can leave room for another row beside the wall.
		int edge = bounds.Left == 0 ? -1 : bounds.Right == 0 ? 1
			: bounds.Top == 0 ? -Side : bounds.Bottom == 0 ? Side : 0;
		if ( edge != 0 )
		{
			int along = Math.Abs( edge ) == Side ? 1 : Side;
			TrySeed( center + edge - 2 * along );
			if ( sources.Count < SourceCount ) TrySeed( center + edge + 2 * along );
		}

		// Continue the upper layer from opposite ends so neither edge gets all the overflow.
		for ( int i = 0; i < floor.Length && sources.Count < SourceCount; i++ )
		{
			int index = i % 2 == 0 ? i / 2 : floor.Length - 1 - i / 2;
			int cell = floor[index] + 4 * Layer;
			if ( !sources.Contains( cell ) ) TrySeed( cell );
		}
	}

	// Both patterns end in a four-cell cluster around an existing source.
	void SeedPeak( int peak )
	{
		TrySeed( peak + Layer );
		TrySeed( peak - 1 );
		TrySeed( peak + 1 );
		TrySeed( peak + Side );
	}

	// Air bursts have three staggered layers and the cluster is on the bottom.
	void SeedAir( int center, byte offset )
	{
		for ( int z = 0; z <= 4; z += 2 )
		{
			int row = center + z * Layer;
			for ( int y = -2; y <= 2; y += 2 )
			for ( int x = -4; x <= 2; x += 2 )
			{
				if ( x == 0 && z != 2 ) continue;
				if ( !TrySeed( row + x + y * Side ) ) return;
			}

			if ( z == 2 )
			{
				TrySeed( row + 4 * Side - 4 );
				TrySeed( row + 4 * Side - 2 );
			}
			else
			{
				TrySeed( row - 3 * Side );
				TrySeed( row + 3 * Side );
			}
		}

		TrySeed( center - Side );
		TrySeed( center + Side );
		int stagger = offset >= Side ? -Side : Side;
		TrySeed( center + 4 * Layer + stagger );
		TrySeed( center + 5 * Layer - stagger );
		SeedPeak( center + 2 + (offset == 0 ? 0 : 2 * Side) );
	}

	void SeedObstructed( int drop )
	{
		for ( int z = 1; z <= 3; z += 2 )
		for ( int y = -1; y <= 0; y++ )
		for ( int x = -1; x <= 0; x++ )
			TrySeed( Middle + x + y * Side + (z - drop) * Layer );

		foreach ( int i in Candidates )
		{
			TrySeed( i - drop * Layer );
			if ( sources.Count == SourceCount ) break;
		}
	}

	bool TrySeed( int i )
	{
		if ( !Clear( i, i ) ) return false;
		// A prop touching the grenade can occlude every ray. Only walls
		// separate the initial sources. Clear already checks each cell for props.
		var hit = obstacles.IgnoreDynamic().Ray( origin, Position( i ) ).Run();
		if ( hit.Hit || hit.StartedSolid ) return false;
		sources.Add( i );
		return true;
	}

	void Prime()
	{
		// A cell shared by multiple sources keeps the first contribution.
		foreach ( int i in sources )
		{
			for ( int z = -Layer; z <= Layer; z += Layer )
			for ( int y = -Side; y <= Side; y += Side )
			for ( int x = -1; x <= 1; x++ )
			{
				int j = i + x + y + z;
				if ( grid[j].State != State.Unknown || !Clear( j, i ) ) continue;
				Open( j, i == j ? 0 : 30 );
			}
		}
		foreach ( int i in Cells ) grid[i].State = State.Active;
	}

	// Earlier neighbours can draw from the same cell, so traverse the grid in
	// the same Morton order regardless of how the physics queries found them.
	static readonly int[] Order = BuildOrder();

	static int[] BuildOrder()
	{
		var order = new int[Count];
		for ( int i = 0; i < Count; i++ )
		for ( int bit = 0; bit < 5; bit++ )
		{
			int xyz = i >> (bit * 3);
			order[i] |= ((xyz & 1) | ((xyz & 2) << 4) | ((xyz & 4) << 8)) << bit;
		}
		return order;
	}

	internal void Step()
	{
		// Only invalidate the cells of a prop that moved or was removed.
		foreach ( var (body, entry) in obstructions )
		{
			if ( body.IsValid && body.Transform == entry.Transform ) continue;
			foreach ( int i in entry.Cells ) grid[i].State = State.Unknown;
			obstructions.Remove( body );
		}

		if ( Frame > 0 && Frame <= Stop )
		{
			float source = Frame < Stop ? Full : 0;
			foreach ( int i in sources ) grid[i].Density = grid[i].Next = source;
		}

		foreach ( int i in Order )
		{
			ref var cell = ref grid[i];
			if ( cell.State != State.Active ) continue;
			int x = i % Side, y = i / Side % Side, z = i / Layer;
			if ( x is 0 or 31 || y is 0 or 31 || z is 0 or 31 )
			{
				cell.Next *= 0.3f;
				continue;
			}

			float free = 1 - Math.Min( 1, cell.Next / Full );
			float incoming = 0;
			float dx = Exchange( i, 1, 1, free, ref incoming );
			float dy = Exchange( i, Side, 4, free, ref incoming );
			Exchange( i, Layer, 0, free, ref incoming );
			cell.Next = Math.Max( 0, cell.Next + incoming - (Frame >= Stop ? 0.25f : 0.5f) );

			// Only the sign and the 0.2 directional threshold affect the next step.
			float threshold = MathF.Sqrt( dx * dx + dy * dy ) * 0.2f;
			cell.NextFlow = (byte)((dx > threshold ? 1 : dx < -threshold ? 2 : 0)
				| (dy > threshold ? 4 : dy < -threshold ? 8 : 0));
		}

		foreach ( int i in Cells )
		{
			ref var cell = ref grid[i];
			cell.Density = cell.Next;
			cell.Flow = cell.NextFlow;
			cell.State = State.Active;
		}
		Frame++;
	}

	float Exchange( int i, int stride, int axis, float free, ref float incoming )
	{
		float a = Draw( i, i - stride, axis, 0.79f, free, ref incoming );
		float b = Draw( i, i + stride, axis * 2, 1.2f, free, ref incoming );
		return a < 0 || b < 0 ? 0 : a - b;
	}

	float Draw( int i, int j, int direction, float vertical, float free, ref float incoming )
	{
		ref var neighbour = ref grid[j];
		if ( neighbour.State == State.Unknown && grid[i].Density > 5 && Clear( j, i ) ) Open( j, 0 );
		if ( neighbour.State == State.Solid ) return -1;
		float weight = direction == 0 ? vertical : (neighbour.Flow & direction) != 0 ? 1.25f : 0.9f;
		float transfer = free * weight * (neighbour.Density / 6);
		neighbour.Next = Math.Max( 0, neighbour.Next - transfer );
		incoming += transfer;
		return neighbour.Density;
	}
}
