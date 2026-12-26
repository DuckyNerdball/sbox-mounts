using Sandbox;

namespace SourceEngine2.CounterStrike2;

public sealed class Knife : Weapon
{
	const float SlashRange = 48;
	TimeSince lastSlash = 1;
	TimeUntil reverseUntil;

	[Property] public float ReverseOnHit { get; set; }
	[Property] public float ReverseOnMiss { get; set; }

	internal void Configure( WeaponLibrary library, WeaponData data )
	{
		Npc = Npc with { MaxRange = SlashRange };
		var slots = data.ViewClips( library ).WorldSlots;
		float ReverseWindow( string name )
		{
			if ( !slots.TryGetValue( name, out var path ) || library.WorldTrack( path + ".vnmclip", false ) is not { } clip ) return 0;
			var marker = WeaponGraph.Marker( clip, "KnifeSwingBack" );
			return marker.StartTime + marker.Duration;
		}
		ReverseOnHit = ReverseWindow( "LightHitA" );
		ReverseOnMiss = ReverseWindow( "LightMissA" );
	}

	// NPCs aim from the muzzle. A knife has no muzzle, so the default origin is the holder's feet.
	public override Transform GetMuzzleTransform() => Holder is Sandbox.Npcs.BaseNpc npc
		? new( npc.EyePosition, npc.WorldRotation ) : base.GetMuzzleTransform();

	public override void PrimaryAttack() => Swing( false );
	public override void SecondaryAttack() => Swing( true );

	void Swing( bool stab )
	{
		var aim = AimRay;
		var trace = BulletTrace( aim, stab ? 32 : SlashRange, 0 );
		var hit = trace.Run();
		if ( !hit.Hit ) hit = trace.Size( new BBox( new Vector3( -16, -16, -18 ), new Vector3( 16, 16, 18 ) ) ).Run();

		var player = hit.GameObject?.GetComponentInParent<PlayerController>();
		var victim = player?.GameObject ?? hit.GameObject?.GetComponentInParent<Sandbox.Npcs.BaseNpc>()?.GameObject;
		var back = false;
		if ( victim.IsValid() )
		{
			var toward = (victim.WorldPosition - aim.Position).WithZ( 0 ).Normal;
			var facing = player.IsValid() ? player.EyeTransform.Rotation.Forward : victim.WorldRotation.Forward;
			back = toward.Dot( facing.WithZ( 0 ).Normal ) > 0.8f;
		}
		var damage = stab ? (back ? 180 : 65) : back ? 90 : lastSlash > 0.9f ? 40 : 25;
		SetNextFire( stab ? (hit.Hit ? 1.1f : 1) : (hit.Hit ? 0.5f : 0.4f) );
		lastSlash = 0;
		var reverse = !reverseUntil;
		var flesh = victim.IsValid();
		var action = (stab, back, flesh) switch
		{
			(true, true, _) => Gesture.HeavyBackstab,
			(true, _, true) => Gesture.HeavyHit,
			(true, _, _) => reverse ? Gesture.HeavyMissAlt : Gesture.HeavyMiss,
			(_, true, _) => reverse ? Gesture.LightBackstab2 : Gesture.LightBackstab,
			(_, _, true) => reverse ? Gesture.LightHit2 : Gesture.LightHit1,
			_ => reverse ? Gesture.LightMiss2 : Gesture.LightMiss1
		};
		reverseUntil = action switch
		{
			Gesture.LightHit1 => ReverseOnHit,
			Gesture.LightMiss1 => ReverseOnMiss,
			_ => 0
		};
		var shot = new ShotEffect( hit.HitPosition, hit.Hit, hit.Normal, hit.GameObject, hit.Surface, aim.Position, NoEvents: true );
		if ( hit.Hit ) ShootBullet( hit, damage, 1000, ["slash"], hitboxTags: false );
		SwingEffects( shot, action );
	}

	protected override void OnShootImpact( in ShotEffect shot )
	{
		if ( shot.Hit ) ImpactPrefab( shot.HitObject, shot.Surface, shot.HitPosition, shot.Normal, GetShotDirection( shot ) );
	}

	[Rpc.Broadcast( NetFlags.OwnerOnly )]
	void SwingEffects( ShotEffect shot, Gesture action )
	{
		if ( !WeaponClips.Strikes.TryGetValue( action, out var strike ) ) return;
		// Use the regular surface and water effects. The knife supplies its own attack animation and audio.
		base.OnShootEffects( shot );
		View?.Play( strike.Name );
		PendingGesture = action;
		PostWeaponEvent( WeaponEvents.Attack );
		if ( !shot.Hit ) return;
		var sound = action switch
		{
			Gesture.HeavyHit => "Weapon_Knife.Hit.Heavy.Flesh",
			Gesture.HeavyBackstab => "Weapon_Knife.Hit.Heavy.Backstab.Flesh",
			Gesture.LightHit1 or Gesture.LightHit2 => "Weapon_Knife.Hit.Light.Flesh",
			Gesture.LightBackstab or Gesture.LightBackstab2 => "Weapon_Knife.Hit.Light.Backstab.Flesh",
			_ => "Weapon_Knife.HitWall"
		};
		WeaponLibrary.Sound( sound )?.Play( shot.HitPosition );
	}

	protected override bool OnValidateShotClaim( in ShotClaim claim ) =>
		claim.Damage <= 180 && claim.Force <= 1000 && claim.Pellets.Length == 1;
}
