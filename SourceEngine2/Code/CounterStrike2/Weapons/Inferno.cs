using Sandbox;
using SourceEngine2.Base;
using System;
using System.Collections.Generic;

namespace SourceEngine2.CounterStrike2;

[Hide]
public sealed partial class Inferno : Component
{
	internal const float FloorNormal = 0.8660254f; // 30 degrees, as for CS:GO.

	// CS2 inferno_* server defaults. Incendiaries fill a smaller area faster.
	const int MaxFlames = 16;
	const int MaxTracesPerWave = 16;
	const float BurnInterval = 0.2f;
	const float ServerTick = 1f / 64;
	float SpreadInterval => Incendiary ? ServerTick : 0.1f;
	static float Radius( bool incendiary ) => incendiary ? 50 : 60;
	static float Duration( bool incendiary ) => incendiary ? 5.5f : 7;
	float BurnRadius => Radius( Incendiary );
	float Lifetime => Duration( Incendiary );
	float Range => Incendiary ? 110 : 150;

	[Sync( SyncFlags.FromHost )] bool Incendiary { get; set; }
	[Sync( SyncFlags.FromHost )] NetList<Vector3> Flames { get; set; } = [];
	[Sync( SyncFlags.FromHost )] int Doused { get; set; }

	readonly WeaponRandom random = new();
	readonly List<(int Parent, int Depth)> spread = [];
	readonly HashSet<GameObject> targets = [];
	GameObject attacker;
	float damage;
	Vector3 drift;
	int cursor;
	TimeSince age;
	float nextSpread;
	int spreadStep = 1;
	int nextRootStep = 1;
	int burnStep = 1;
	WeaponSound.Loop loop;

	internal static void Ignite( Vector3 origin, GameObject source, bool incendiary, float damagePerSecond, Vector3 velocity )
	{
		var go = new GameObject( false, "Inferno" ) { WorldPosition = origin };
		var fire = go.AddComponent<Inferno>();
		fire.Incendiary = incendiary;
		fire.attacker = source;
		fire.damage = damagePerSecond * BurnInterval;
		fire.drift = velocity.WithZ( 0 ) * 0.003f; // inferno_velocity_factor
		fire.random.Reset( SpreadSeed( origin, velocity ) );
		fire.age = 0;
		fire.nextSpread = Deadline( fire.spreadStep, fire.SpreadInterval );
		fire.AddFlame( origin );
		go.Enabled = true;
		go.NetworkSpawn( true, null );
	}

	// Repeated CS2 impacts share a pattern, including the first direction across
	// grenade types. Approximate its seed with whole units to ignore trace jitter.
	static int SpreadSeed( Vector3 origin, Vector3 velocity )
	{
		int seed = (int)MathF.Floor( origin.x );
		seed = seed * 397 ^ (int)MathF.Floor( origin.y );
		seed = seed * 397 ^ (int)MathF.Floor( origin.z );
		seed = seed * 397 ^ (int)MathF.Round( velocity.x );
		seed = seed * 397 ^ (int)MathF.Round( velocity.y );
		return seed * 397 ^ (int)MathF.Round( velocity.z );
	}

	void AddFlame( Vector3 point, int parent = -1 )
	{
		Flames.Add( point );
		var depth = parent < 0 ? 0 : spread[parent].Depth + 1;
		spread.Add( (parent, depth) );
	}

	// Spread and damage start one tick after ignition. Round each deadline
	// independently so fractional ticks don't accumulate across waves.
	static float Deadline( int step, float interval ) =>
		ServerTick * (1 + MathF.Ceiling( step * interval / ServerTick ));

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost ) return;
		if ( age >= Lifetime )
		{
			GameObject.Destroy();
			return;
		}

		while ( Flames.Count < MaxFlames && age >= nextSpread )
		{
			Spread();
			nextSpread = Deadline( ++spreadStep, SpreadInterval );
		}

		var pulse = Deadline( burnStep, BurnInterval );
		if ( age < pulse ) return;
		burnStep++;
		int previous = Doused;
		for ( int i = 0; i < Flames.Count; i++ )
			if ( SmokeCloud.Contains( Scene, Flames[i] + Vector3.Up * 15 ) ) Doused |= 1 << i;

		if ( previous != Doused ) Extinguish();
		if ( Doused == (1 << Flames.Count) - 1 )
		{
			GameObject.Destroy();
			return;
		}

		// Damage ramps with the fire's age, including for players entering it late.
		var amount = damage * Math.Min( pulse / 2, 1 );
		if ( amount >= 1 ) Burn( amount );
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	void Extinguish() => WeaponLibrary.Sound( "Molotov.Extinguish" )?.Play( WorldPosition );

	bool IsDoused( int i ) => (Doused & (1 << i)) != 0;

	void Spread()
	{
		// Resume after the last parent visited. New flames join the next wave.
		int count = Flames.Count;
		// Each candidate needs a path and a floor trace.
		int budget = MaxTracesPerWave / 2;
		for ( int i = 0; i < count && Flames.Count < MaxFlames && budget > 0; i++ )
		{
			// Round-robin starts with the root once there are competing branches.
			int index = cursor < count ? cursor : 0;
			if ( count > 1 ) cursor = index + 1;
			if ( IsDoused( index ) || spread[index].Depth >= 3 ) continue;

			if ( index != 0 )
			{
				SpreadFrom( index, 4, ref budget );
				continue;
			}

			// CS2 can spawn several branches from the ignition point in the
			// same wave. Keep the deadlines missed while visiting other flames.
			while ( nextRootStep <= spreadStep && budget > 0 && Flames.Count < MaxFlames )
			{
				nextRootStep += (int)MathF.Ceiling( 0.02f / SpreadInterval );
				SpreadFrom( index, 6, ref budget );
			}
		}
	}

	// Retry counts are estimated from the recorded split rates. The root
	// samples a full circle while child flames only search a forward arc.
	void SpreadFrom( int index, int attempts, ref int budget )
	{
		var (parent, depth) = spread[index];
		for ( int attempt = 0; attempt < attempts && budget > 0; attempt++ )
		{
			budget--;
			if ( TrySpread( index, parent, depth, attempt ) ) break;
		}
	}

	bool TrySpread( int index, int parent, int depth, int attempt )
	{
		var point = Flames[index];
		var angle = attempt == 0 ? 45 : 90;
		var yaw = parent < 0 ? random.Next() * 360
			: Rotation.LookAt( point - Flames[parent] ).Yaw() + random.Variation( angle );

		// Impact velocity biases the first branches. Its influence fades over the
		// fire's lifetime and falls to a fifth with each generation.
		var bias = drift * ((1 - nextSpread / Lifetime) * MathF.Pow( 0.2f, depth ));
		var direction = (Rotation.FromYaw( yaw ).Forward + bias).Normal;
		var distance = (Incendiary ? 45 : 65) + random.Variation( 10 );
		var offset = point - WorldPosition + direction * distance;
		var start = point + Vector3.Up * 15;
		var edge = WorldPosition + offset.ClampLength( Range ) + Vector3.Up * 15;
		var trace = Scene.Trace.WithoutTags( "trigger", "playerclip", "projectile", "player", "npc" );
		if ( trace.Ray( start, edge ).Run().Hit ) return false;
		var floor = trace.Ray( edge, edge + Vector3.Down * 42 ).Run();
		if ( !floor.Hit || floor.StartedSolid || floor.Normal.z < 0.5f ) return false;
		var child = floor.EndPosition;
		// Keep a point on the traced floor. Clamping after the down trace can
		// pull a flame off a step or onto the other side of a thin wall.
		if ( child.DistanceSquared( WorldPosition ) > (Range + 0.1f) * (Range + 0.1f) ) return false;
		// The recorded minimum gaps are 30 and 44.72, independent of inferno_flame_spacing.
		var minDistanceSquared = Incendiary ? 900 : 2000;
		for ( int i = 0; i < Flames.Count; i++ )
			if ( Flames[i].DistanceSquared( child ) < minDistanceSquared ) return false;
		if ( WaterBody.Find( Scene, child ).IsValid() || SmokeCloud.Contains( Scene, child + Vector3.Up * 15 ) ) return false;
		AddFlame( child, index );
		return true;
	}

	void Burn( float amount )
	{
		targets.Clear();
		foreach ( var obj in Scene.FindInPhysics( new Sphere( WorldPosition, Range + BurnRadius + 60 ) ) )
		{
			if ( obj.GetComponentInParent<IDamageable>() is not Component victim || !targets.Add( victim.GameObject ) ) continue;
			var bounds = victim.GetComponent<PlayerController>()?.Body?.GetWorldBounds() ?? victim.GameObject.GetBounds();
			for ( int i = 0; i < Flames.Count; i++ )
			{
				if ( IsDoused( i ) ) continue;
				var origin = Flames[i] + Vector3.Up * 15;
				var point = bounds.ClosestPoint( origin );
				var delta = point - Flames[i];
				if ( MathF.Abs( delta.z ) > 60 || delta.WithZ( 0 ).LengthSquared >= BurnRadius * BurnRadius ) continue;
				var hit = Scene.Trace.Ray( origin, point ).WithoutTags( "trigger", "playerclip", "projectile" ).Run();
				if ( hit.Hit && hit.GameObject?.GetComponentInParent<IDamageable>() != (IDamageable)victim ) continue;
				var info = new DamageInfo( amount, attacker.IsValid() ? attacker : GameObject, GameObject ) { Origin = origin, Position = point };
				info.Tags.Add( "burn" );
				Projectile.ApplyDamage( (IDamageable)victim, info );
				break;
			}
		}
	}
}
