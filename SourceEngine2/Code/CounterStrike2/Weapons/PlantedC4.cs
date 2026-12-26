using Sandbox;
using System;
using System.Collections.Generic;
using System.Linq;

namespace SourceEngine2.CounterStrike2;

public sealed class PlantedC4 : Component, Component.IPressable
{
	internal const float Timer = 40;
	internal const float WaveSpeed = 3000;
	BombDamage bake;
	int siteIndex;
	List<IDamageable> pending;

	float nextCue = 1;
	PlayerController defuser;
	TimeUntil defused, nextUse;
	TimeSince lastUse;

	protected override void OnStart()
	{
		if ( Networking.IsHost ) Play( "c4.plantquiet" );
	}

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e ) => new( "Defuse C4", "build", null );
	bool IPressable.Press( IPressable.Event e ) => Hold( e );
	bool IPressable.Pressing( IPressable.Event e ) => Hold( e );
	void IPressable.Release( IPressable.Event e ) => Use( e.Source.GameObject, false );

	bool Hold( IPressable.Event e )
	{
		if ( nextUse <= 0 )
		{
			nextUse = 0.1f;
			Use( e.Source.GameObject, true );
		}
		return true;
	}

	bool InReach( PlayerController player ) => player.IsOnGround && player.WorldPosition.DistanceSquared( WorldPosition ) <= 80 * 80;

	[Rpc.Host]
	void Use( GameObject source, bool held )
	{
		var player = source?.GetComponentInParent<PlayerController>();
		if ( nextCue > Timer || !player.IsValid() || (Rpc.Caller != Connection.Local && Rpc.Caller != player.Network.Owner) ) return;
		if ( defuser.IsValid() && defuser != player ) return;
		if ( !held || !InReach( player ) ) { defuser = null; return; }
		if ( !defuser.IsValid() )
		{
			defused = 10;
			Play( "c4.disarmstart" );
		}
		defuser = player;
		lastUse = 0;
	}

	internal void Tick( float elapsed, BombSite site )
	{
		if ( elapsed >= nextCue )
		{
			// The last beep gives way to a two-second light. The warning sounds at zero.
			if ( nextCue >= Timer - 1 )
			{
				Play( nextCue == Timer ? "C4.ExplodeWarning" : "C4.ExplodeTriggerTrip" );
				nextCue++;
			}
			else
			{
				// Keep the 64 Hz schedule independent of the host's fixed update rate.
				var interval = MathF.Max( 0.15f, 1 - 0.9f * nextCue / Timer );
				Pulse( site.IsValid() && site.IsSiteB, nextCue >= Timer - 11, interval );
				nextCue = MathF.Min( Timer - 1, nextCue + MathF.Ceiling( interval * 64 ) / 64 );
			}
		}
		if ( elapsed >= Timer || !defuser.IsValid() ) return;
		if ( lastUse > 0.35f || !InReach( defuser ) ) defuser = null;
		else if ( defused <= 0 )
		{
			Play( "c4.disarmfinish" );
			GameObject.Destroy();
		}
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	void Pulse( bool siteB, bool lastTen, float interval )
	{
		if ( Application.IsHeadless ) return;
		GetComponent<Projectile>().Attach( "led", "explosions_fx/c4_timer_light", interval );
		WeaponLibrary.Sound( siteB ? "C4.PlantSoundB" : "C4.PlantSound" )?.Play( WorldPosition );
		if ( lastTen ) WeaponLibrary.Sound( siteB ? "C4.PlantSoundB_10sec" : "C4.PlantSound_10sec" )?.Play( WorldPosition );
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	void Play( string name )
	{
		if ( Application.IsHeadless ) return;
		if ( name == "C4.ExplodeTriggerTrip" ) GetComponent<Projectile>().Attach( "led", "explosions_fx/c4_timer_light_trigger", 2 );
		WeaponLibrary.Sound( name )?.Play( WorldPosition );
	}

	// Players can move into or out of the blast between detonation and impact.
	internal bool AdvanceWave( Projectile projectile, float elapsed )
	{
		var site = projectile.Site;
		var origin = WorldPosition;
		var attacker = projectile.Attacker.IsValid() ? projectile.Attacker : GameObject;
		if ( pending is null )
		{
			if ( !site.IsValid() || !site.TryGetDamage( out bake, out siteIndex ) )
			{
				var info = new DamageInfo( projectile.Damage, attacker, GameObject );
				info.Tags.Add( "explosion" );
				RadiusDamage.ApplyDamage( new Sphere( origin, projectile.BlastRadius ), info, 1, GameObject );
				return false;
			}
			pending = Scene.GetAll<IDamageable>().ToList();
		}

		if ( !site.IsValid() ) return false;
		var map = site.GameObject.Parent.WorldTransform;
		var radius = WaveSpeed * elapsed;
		for ( var i = pending.Count - 1; i >= 0; i-- )
		{
			var victim = pending[i];
			var target = victim as Component;
			if ( target.IsValid() && target.WorldPosition.DistanceSquared( origin ) > radius * radius ) continue;
			pending.RemoveAt( i );
			if ( !target.IsValid() ) continue;

			var point = target.WorldPosition;
			var damage = bake.Sample( siteIndex, map.PointToLocal( point ) );
			if ( damage is null )
			{
				// The bake only covers walkable surfaces. For airborne targets use the floor below.
				var floor = Scene.Trace.Ray( point, point + Vector3.Down * projectile.BlastRadius ).IgnoreDynamic()
					.IgnoreGameObjectHierarchy( target.GameObject ).WithoutTags( "trigger" ).Run();
				if ( floor.Hit ) damage = bake.Sample( siteIndex, map.PointToLocal( floor.EndPosition ) );
			}
			if ( damage is not > 0 ) continue;
			var info = new DamageInfo( damage.Value, attacker, GameObject ) { Origin = origin, Position = point };
			info.Tags.Add( "explosion" );
			Projectile.ApplyDamage( victim, info );
		}
		return pending.Count > 0 && radius < bake.Span + projectile.BlastRadius;
	}
}
