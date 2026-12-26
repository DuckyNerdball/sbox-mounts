using Sandbox;
using System;
using System.Collections.Generic;

namespace SourceEngine2.CounterStrike2;

public sealed partial class Projectile
{
	void Blast()
	{
		if ( Damage < 1 || BlastRadius <= 0 ) return;
		var source = Attacker.IsValid() ? Attacker : GameObject;

		// CS2's blast radius is three standard deviations. Damage below one is discarded.
		var origin = WorldPosition + Vector3.Up;
		var falloff = 4.5f / (BlastRadius * BlastRadius);
		var range = MathF.Sqrt( MathF.Log( Damage ) / falloff );
		var targets = new HashSet<GameObject>();
		foreach ( var obj in Scene.FindInPhysics( new Sphere( origin, range ) ) )
		{
			if ( obj.GetComponentInParent<IDamageable>() is Component victim ) targets.Add( victim.GameObject );
			if ( obj.GetComponentInParent<Rigidbody>() is { MotionEnabled: true } body ) targets.Add( body.GameObject );
		}

		var trace = Scene.Trace.IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "trigger", "playerclip", "debris", "player", "npc" );
		foreach ( var target in targets )
		{
			if ( !target.IsValid() || target == GameObject ) continue;
			var body = target.GetComponent<Rigidbody>();

			// Standing and crouched CS2 hits sample the upper 30% of the origin-to-eye segment.
			var player = target.GetComponent<PlayerController>();
			var point = player.IsValid()
				? Vector3.Lerp( target.WorldPosition, player.EyeTransform.Position, Game.Random.Float( 0.7f, 1 ) )
				: body?.GetWorldBounds().Center ?? target.GetBounds().Center;
			var amount = Damage * MathF.Exp( -falloff * origin.DistanceSquared( point ) );
			if ( amount < 1 ) continue;
			var hit = trace.Ray( origin, point ).Run();
			if ( hit.Hit && (!hit.GameObject.IsValid() || !target.IsDescendant( hit.GameObject )) ) continue;

			// Match the Source mount's impulse per damage point, shared across ragdoll parts.
			var impulse = (point - origin).Normal * (75 * 4 * amount);
			if ( body is { MotionEnabled: true } && !player.IsValid() )
			{
				if ( body.GetComponentInParent<ModelPhysics>() is { Mass: > 0 } model ) impulse *= body.Mass / model.Mass;
				if ( body.IsProxy && body.Network.Owner is { } owner )
				{
					using ( Rpc.FilterInclude( owner ) ) PushBody( body, hit.EndPosition, impulse );
				}
				else if ( !body.IsProxy ) body.ApplyImpulseAt( hit.EndPosition, impulse );
			}

			foreach ( var victim in target.GetComponents<IDamageable>() )
			{
				var info = new DamageInfo( amount, source, GameObject )
				{
					Origin = origin, Position = hit.EndPosition, Impulse = impulse
				};
				info.Tags.Add( "explosion" );
				ApplyDamage( victim, info );
			}
		}
	}

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	static void PushBody( Rigidbody body, Vector3 position, Vector3 impulse )
	{
		if ( body.IsValid() && !body.IsProxy && body.MotionEnabled ) body.ApplyImpulseAt( position, impulse );
	}

	// Players take damage on the host. A networked Prop handles it on the owning peer.
	internal static void ApplyDamage( IDamageable victim, DamageInfo info )
	{
		if ( victim is Prop { IsProxy: true } prop && prop.Network.Owner is { } owner )
		{
			using ( Rpc.FilterInclude( owner ) ) DamageProp( prop, info );
		}
		else victim.OnDamage( info );
	}

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	static void DamageProp( Prop prop, DamageInfo info )
	{
		if ( prop.IsValid() && !prop.IsProxy ) prop.OnDamage( info );
	}
}
