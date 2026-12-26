using Sandbox;
using Sandbox.Mounting;

namespace SourceEngine2.CounterStrike2;

sealed class ProjectilePrefab( WeaponData data, WeaponLibrary library ) : ResourceLoader
{
	PrefabFile prefab;
	protected override object Load()
	{
		var builder = new PrefabBuilder().WithName( Path );
		using ( builder.Scope() )
		{
			Game.ActiveScene.Enabled = false;
			var root = new GameObject( true, data.Name ) { NetworkMode = NetworkMode.Object };
			var model = root.AddComponent<ModelRenderer>().Model = Model.Load( data.Model );
			if ( data.Grenade ) root.Tags.Add( "projectile" );
			else
			{
				var box = root.AddComponent<BoxCollider>();
				box.Center = model.Bounds.Center;
				box.Scale = model.Bounds.Size;
				root.AddComponent<PlantedC4>();
			}

			var projectile = root.AddComponent<Projectile>();
			projectile.Kind = data.Name;
			if ( data.Name == "decoy" && library.Find( "glock" ) is { } fallback ) projectile.Decoy = DecoyPattern.From( fallback );
			// The decoy's vdata is for the thrown item. The projectile pops with its own smaller blast.
			(projectile.BlastRadius, projectile.Damage) = data.Name switch
			{
				"c4" => (1750f, 500f),
				"decoy" => (87.5f, 25f),
				_ => (data.Number( "m_flRange" ), data.Number( "m_nDamage" ))
			};
		}
		return prefab = builder.Create();
	}

	protected override void Shutdown() => PrefabBuilder.Destroy( prefab );
}

// Burst and pause ranges measured from CS2 decoy shot ticks. The imitated
// weapon is captured at release, even if the owner drops it afterwards.
public record struct DecoyPattern( string Shot, float Cycle, int MinShots, int MaxShots, float Jitter )
{
	internal static DecoyPattern From( WeaponData data )
	{
		var (min, max, jitter) = data.Type switch
		{
			"WEAPONTYPE_MACHINEGUN" => (5, 20, 0f),
			"WEAPONTYPE_SUBMACHINEGUN" => (1, 5, 0f),
			"WEAPONTYPE_SHOTGUN" => (1, 3, 0f),
			"WEAPONTYPE_PISTOL" => (1, 3, 0.3f),
			_ => (1, 3, 0.5f)
		};
		return new( data.SoundName( "SINGLE" ), data.Number( "m_flCycleTime" ), min, max, jitter );
	}

	internal int BurstLength() => Game.Random.Int( MinShots, MaxShots );
}

public sealed partial class Projectile : Component
{
	[Property] public string Kind { get; set; }
	[Property] public float BlastRadius { get; set; }
	[Property] public float Damage { get; set; }
	[Property] public DecoyPattern Decoy { get; set; }
	int burst;
	internal BombSite Site { get; set; }
	internal GameObject Attacker { get; set; }
	TimeUntil fuse, expire, nextTick, nextBounce;
	bool active;
	PlantedC4 bomb;
	WeaponSound.Loop flight;
	GameObject trail;
	bool WaitForRest => Kind is "smokegrenade" or "decoy";
	bool Incendiary => Kind is "molotov" or "incgrenade";

	protected override void OnStart()
	{
		bomb = GetComponent<PlantedC4>();
		// Minimum activation delays from stationary CS2 throws. Moving smoke
		// grenades and decoys also have to come to rest.
		var delay = Kind switch
		{
			"c4" => PlantedC4.Timer + 1,
			"smokegrenade" => SmokeDelay,
			"decoy" => 2,
			"molotov" or "incgrenade" => 129f / 64,
			_ => 105f / 64
		};
		fuse = delay;
		flightLimit = WaitForRest ? int.MaxValue : (int)(delay / Step);
		if ( !Incendiary || Application.IsHeadless ) return;
		flight = WeaponLibrary.Sound( $"{Kind}.Throw.Loop" )?.PlayLoop( GameObject ) ?? default;
		var name = Kind == "molotov" ? "weapon_molotov_thrown" : "weapon_incend_thrown";
		trail = Attach( $"{Kind}_particle", $"weapons/cs_weapon_fx/{name}", 0 );
	}

	internal GameObject Attach( string attachment, string particle, float lifetime )
	{
		if ( WeaponModel.Particle( $"particles/{particle}.vpcf" ) is not { } fx ) return null;
		var anchor = GetComponent<ModelRenderer>()?.Model?.Attachments.Get( attachment );
		return anchor is null ? null : WeaponModel.Spawn( fx, anchor.WorldTransform, GameObject, lifetime );
	}

	protected override void OnDisabled() => flight.Stop();

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Unreliable )]
	void Bounce( Vector3 position )
	{
		if ( nextBounce > 0 ) return;
		var name = Kind == "decoy" ? "Flashbang" : Kind;
		if ( WeaponLibrary.Sound( $"{name}.Bounce" ) is not { } sound ) return;
		nextBounce = sound.BlockDuration;
		sound.Play( position );
	}

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost ) return;
		if ( Kind != "c4" && !atRest && steps < flightLimit && !AdvanceFlight() ) return;
		if ( fuse > 0 )
		{
			bomb?.Tick( fuse.Passed, Site );
			return;
		}
		if ( bomb.IsValid() )
		{
			if ( !active ) Detonate( WorldPosition );
			active = true;
			if ( !bomb.AdvanceWave( this, -fuse.Relative ) ) GameObject.Destroy();
			return;
		}
		if ( Incendiary )
		{
			var floor = WorldTrace.FromTo( WorldPosition, WorldPosition + Vector3.Down * 128 ).Run();
			if ( floor.Hit && !floor.StartedSolid && floor.Normal.z >= Inferno.FloorNormal )
				Ignite( floor.EndPosition + Vector3.Up );
			else
			{
				Detonate( WorldPosition, true );
				GameObject.Destroy();
			}
			return;
		}
		if ( !active )
		{
			if ( WaitForRest && !atRest && steps < flightLimit )
			{
				// Moving decoys recheck on a 13-tick cadence after the initial delay.
				if ( Kind == "decoy" ) fuse = (float)fuse + 13f / 64;
				return;
			}
			active = true;
			if ( Kind != "decoy" )
			{
				if ( Kind == "smokegrenade" ) SmokeCloud.Create( GetComponent<ModelRenderer>(), smokeOffset );
				Detonate( WorldPosition );
				if ( Kind == "hegrenade" ) Blast();
				GameObject.Destroy();
				return;
			}
			expire = 14;
			burst = Decoy.BurstLength();
			nextTick = 0;
			BeginDecoy();
		}
		// CS2 finishes on a shot boundary. After 14 seconds the last shot
		// of the scheduled burst is replaced by the pop.
		if ( nextTick > 0 ) return;
		if ( expire <= 0 && burst <= 1 )
		{
			Detonate( WorldPosition );
			Blast();
			GameObject.Destroy();
			return;
		}
		PlayDecoy( Decoy.Shot );
		bool pause = --burst == 0;
		if ( pause ) burst = Decoy.BurstLength();
		float interval = Decoy.Cycle + (pause ? Game.Random.Float( 0.5f, 4 ) : Game.Random.Float( 0, Decoy.Jitter ));
		// Preserve the recorded tick spacing without accumulating local frame rounding.
		nextTick = (float)nextTick + System.MathF.Round( interval * 64 ) / 64;
	}

	void Ignite( Vector3 position )
	{
		if ( GameObject.IsDestroyed ) return;
		if ( SmokeCloud.Contains( Scene, position + Vector3.Up * 15 ) ) Extinguish( position );
		else if ( !WaterBody.Find( Scene, position ).IsValid() )
		{
			Detonate( position );
			Inferno.Ignite( position, Attacker, Kind == "incgrenade", Damage, velocity );
		}
		GameObject.Destroy();
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	void Extinguish( Vector3 position ) => WeaponLibrary.Sound( "Molotov.Extinguish" )?.Play( position );

	[Rpc.Broadcast( NetFlags.HostOnly )]
	void BeginDecoy()
	{
		if ( !Application.IsHeadless ) Attach( "decoy_particle", "weapons/cs_weapon_fx/weapon_decoy_ground_effect", 0 );
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	void PlayDecoy( string name )
	{
		if ( Application.IsHeadless ) return;
		Attach( "decoy_particle", "weapons/cs_weapon_fx/weapon_decoy_ground_effect_shot", 2 );
		if ( WeaponLibrary.Sound( name ) is { } shot ) shot.Play( WorldPosition );
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	void Detonate( Vector3 position, bool airborne = false )
	{
		if ( GetComponent<Collider>() is { } collider ) collider.Enabled = false;
		GetComponent<ModelRenderer>().Enabled = false;
		if ( Application.IsHeadless ) return;
		flight.Stop();
		trail?.Destroy();
		var (particle, sound) = Kind switch
		{
			"hegrenade" => ("explosions_fx/explosion_hegrenade", "BaseGrenade.Explode"),
			"c4" => ("explosions_fx/explosion_c4_500", "c4.shockwave.boom"),
			"flashbang" => ("explosions_fx/explosion_flashbang", "Flashbang.Explode"),
			"smokegrenade" => (null, "BaseSmokeEffect.Sound"),
			"decoy" => ("explosions_fx/explosion_hegrenade_brief", "BaseGrenade.Explode"),
			"incgrenade" when airborne => ("inferno_fx/explosion_incend_air", "IncGrenade.StartFailed"),
			"molotov" when airborne => ("inferno_fx/explosion_molotov_air", "Molotov.StartFailed"),
			"incgrenade" => ("inferno_fx/incendiary_explosion", "IncGrenade.Start"),
			"molotov" => ("inferno_fx/molotov_explosion", "Molotov.Start"),
			_ => (null, null)
		};
		if ( Kind is "hegrenade" or "c4" ) SmokeCloud.Disperse( Scene, new Line( position, position ), true );
		if ( Kind == "flashbang" ) Flashbang.Blind( Scene, position );
		if ( Kind == "c4" )
		{
			// The shockwave sound leads the impact by 0.2 seconds, even for distant listeners.
			var travel = Sound.Listener.Position.Distance( position ) / PlantedC4.WaveSpeed;
			WeaponLibrary.Sound( "c4.shockwave.hit" )?.Play( position, travelTime: System.MathF.Max( 0, travel - 0.2f ) );
		}
		if ( WeaponLibrary.Sound( sound ) is { } audio ) audio.Play( position );
		if ( particle is not null && WeaponModel.Particle( $"particles/{particle}.vpcf" ) is { } effect )
			WeaponModel.Spawn( effect, new Transform( position ), duration: 7 );
	}
}
