using Sandbox;
using SourceEngine2.Base;
using System;
using System.Collections.Generic;
using System.Linq;

namespace SourceEngine2.CounterStrike2;

public sealed partial class Inferno
{
	internal static ParticleLoader GroundFire( Content content, bool incendiary )
	{
		var name = incendiary ? "incendiary" : "molotov";
		return new ParticleLoader( content, $"particles/inferno_fx/{name}_groundfire.vpcf_c" )
		{
			// Both effects read their burn duration and ground search extent from CP3.
			ControlPoints = new() { [3] = new Vector3( Duration( incendiary ), Radius( incendiary ), 80 ) }
		};
	}

	// The groundfire snapshots describe one fire, with a radial set of floor
	// and edge samples every five degrees around each burning point.
	const int Samples = 72;
	readonly record struct Sample( Vector3? Floor, float Fraction, Vector3? Edge, Vector3 WallNormal );
	readonly List<Sample[]> rings = [];
	GameObject effect;
	Vector3 floorJitter;
	int extinguished;

	protected override void OnUpdate()
	{
		if ( Application.IsHeadless || Application.IsDedicatedServer || Flames.Count == 0 ) return;
		if ( rings.Count == Flames.Count && Doused == extinguished ) return;

		if ( rings.Count == 0 )
		{
			loop = WeaponLibrary.Sound( "Inferno.Loop" )?.PlayLoop( GameObject ) ?? default;
			var name = Incendiary ? "incgrenade" : "molotov";
			var prefab = GameObject.GetPrefab( $"mount://cs2/entities/weapons/{name}.prefab/groundfire.prefab" );
			if ( prefab.IsValid() )
			{
				effect = prefab.Clone( new CloneConfig { Parent = GameObject, Transform = new Transform( Vector3.Zero ), StartEnabled = false } );
				effect.NetworkMode = NetworkMode.Never;
				// A random offset can move a ground sample past a ledge. Fire needs a supporting surface.
				foreach ( var placement in effect.GetComponentsInChildren<ParticleGroundPlacement>( true ) )
				{
					if ( placement.OnMiss == ParticleGroundPlacement.TraceMiss.TraceEnd )
						placement.OnMiss = ParticleGroundPlacement.TraceMiss.Kill;

					if ( placement.GetComponent<ParticlePointCloud>( true ) is not { ControlPoint: 11 or 12 } ) continue;
					if ( placement.GetComponent<ParticleOffset>( true ) is not { } offset ) continue;
					var min = offset.Offset.Evaluate( 0, 0, 0, 0 );
					var max = offset.Offset.Evaluate( 0, 1, 1, 1 );
					floorJitter = floorJitter.ComponentMax( min.Abs() ).ComponentMax( max.Abs() ).WithZ( 0 );
				}
			}
		}

		while ( rings.Count < Flames.Count )
			rings.Add( effect.IsValid() && !IsDoused( rings.Count ) ? SampleFlame( Flames[rings.Count] ) : null );

		if ( effect.IsValid() )
		{
			if ( Doused != extinguished )
			{
				foreach ( var particles in effect.GetComponentsInChildren<ParticleEffect>() )
					particles.Clear();

				// The ignition plume is the only branch without a spread snapshot.
				if ( IsDoused( 0 ) )
					foreach ( var child in effect.Children )
						if ( child.GetComponent<ParticlePointCloud>( true ) is null ) child.Enabled = false;
			}
			UpdateFootprint();
			effect.Enabled = true;
		}
		extinguished = Doused;
	}

	static Vector3 Direction( int i ) => Rotation.FromYaw( i * (360f / Samples) ).Forward;

	Sample[] SampleFlame( Vector3 point )
	{
		var samples = new Sample[Samples];
		var rng = new Random( SpreadSeed( point, Vector3.Zero ) );
		var start = point + Vector3.Up * 15;
		var trace = Scene.Trace.WithoutTags( "trigger", "playerclip", "projectile", "player", "npc" );
		Vector3? Ground( Vector3 from )
		{
			var floor = trace.Ray( from, from + Vector3.Down * 42 ).Run();
			return floor.Hit && !floor.StartedSolid && floor.Normal.z >= 0.5f ? floor.EndPosition : null;
		}

		// Sweep parallel to the floor so an uphill slope doesn't truncate the ring.
		// Project the interior and rim separately for steps and open edges.
		var normal = trace.Ray( start, start + Vector3.Down * 42 ).Run().Normal;
		for ( int i = 0; i < Samples; i++ )
		{
			var offset = Direction( i ) * BurnRadius;
			if ( normal.z >= FloorNormal ) offset.z = -offset.Dot( normal ) / normal.z;
			var hit = trace.Ray( start, start + offset ).Run();
			if ( hit.StartedSolid ) continue;
			var fraction = rng.NextSingle();
			var wall = hit.Hit && hit.Normal.z < FloorNormal ? hit.Normal : Vector3.Zero;
			// Keep the whole random offset on this side of thin walls.
			var travel = hit.EndPosition - start;
			var clearance = -travel.Dot( wall );
			if ( clearance > 0 ) travel *= Math.Max( 0, 1 - floorJitter.Dot( wall.Abs() ) / clearance );
			var floor = Ground( start + travel * fraction );
			var edge = wall.IsNearlyZero() ? Ground( hit.EndPosition ) : hit.EndPosition - Vector3.Up * 15;
			samples[i] = new( floor, fraction, edge, wall );
		}
		return samples;
	}

	void UpdateFootprint()
	{
		var origin = WorldPosition;
		var centers = Flames.ToArray();
		var doused = Doused;
		var capacity = centers.Length * Samples;
		var floor = new List<Vector3>( capacity );
		var outward = new List<Vector3>( capacity );
		var sizes = new List<float>( capacity );
		List<Vector3> edge = [], normals = [], walls = [], inward = [];

		// Keep the nearest flame's floor samples and discard internal edges.
		bool Covered( int owner, Vector3 position )
		{
			var distanceSquared = centers[owner].DistanceSquared( position );
			for ( int i = 0; i < centers.Length; i++ )
				if ( i != owner && (doused & (1 << i)) == 0 && centers[i].DistanceSquared( position ) < distanceSquared ) return true;
			return false;
		}

		// Interleave flames so effects with a lower particle limit cover the whole fire.
		for ( int i = 0; i < Samples; i++ )
		{
			var direction = Direction( i );
			for ( int j = 0; j < centers.Length; j++ )
			{
				if ( (doused & (1 << j)) != 0 || rings[j] is null ) continue;
				var (sample, fraction, rim, wall) = rings[j][i];
				if ( sample is { } point && !Covered( j, point ) )
				{
					floor.Add( point - origin );
					outward.Add( (centers[j] - origin).WithZ( 0 ).Normal );
					// CS2 stores a radius of at least 10. Particle sizes are diameters.
					sizes.Add( Math.Max( 20, (1 - fraction) * BurnRadius ) );
				}

				if ( rim is not { } end || Covered( j, end ) ) continue;
				var local = end - origin + Vector3.Up * 15;
				if ( wall.IsNearlyZero() )
				{
					edge.Add( local );
					normals.Add( direction );
				}
				else
				{
					walls.Add( local + wall * 5 );
					inward.Add( wall );
				}
			}
		}

		var positions = floor.ToArray();
		var directions = outward.ToArray();
		var diameters = sizes.ToArray();
		foreach ( var cloud in effect.GetComponentsInChildren<ParticlePointCloud>( true ) )
		{
			switch ( cloud.ControlPoint )
			{
				case 9:
					cloud.Positions = walls.ToArray();
					cloud.Normals = inward.ToArray();
					break;
				case 10:
					cloud.Positions = edge.ToArray();
					cloud.Normals = normals.ToArray();
					break;
				case 11 or 12:
					cloud.Positions = positions;
					cloud.Normals = directions;
					cloud.Sizes = diameters;
					break;
			}
		}
	}

	protected override void OnDisabled()
	{
		loop.Stop();
		if ( rings.Count > 0 ) WeaponLibrary.Sound( "Inferno.FadeOut" )?.Play( WorldPosition );
	}
}
