using Sandbox;
using Sandbox.Npcs;
using Sandbox.Rendering;
using System;
using static SourceEngine2.CounterStrike2.WeaponModel;

namespace SourceEngine2.CounterStrike2;

public sealed partial class Firearm : Weapon
{
	[Property] public float BurstInterval { get; set; }
	[Property] public float BurstCycle { get; set; }
	[Property] public float[] ZoomTimes { get; set; }
	[Property] public float[] ZoomLevels { get; set; }
	[Property] public bool HideWhenZoomed { get; set; }
	[Property] public bool UnzoomAfterShot { get; set; }
	[Property] public SoundEvent ZoomIn { get; set; }
	[Property] public SoundEvent ZoomOut { get; set; }
	[Property] public float AttachTime { get; set; }
	[Property] public float DetachTime { get; set; }
	[Property] public bool Detachable { get; set; }
	[Property] public SoundEvent SuppressedShot { get; set; }
	[Property] public DecoyPattern Decoy { get; set; }
	[Property] public float ShotDistance { get; set; }
	[Property] public float SuppressedDistance { get; set; }
	[Property] public SoundEvent Flyby { get; set; }
	[Property] public SoundEvent SuppressedFlyby { get; set; }
	[Property] public SoundEvent LowAmmo { get; set; }
	[Property] public SoundEvent EmptyShot { get; set; }
	[Property] public SoundEvent NormalShot { get; set; }
	[Property] public SoundEvent AccurateShot { get; set; }
	[Property] public float AccurateThreshold { get; set; }
	[Property] public Accuracy PrimaryAccuracy { get; set; }
	[Property] public Accuracy AlternateAccuracy { get; set; }
	[Property] public bool Revolver { get; set; }
	[Property] public bool Taser { get; set; }
	[Property, Sync] public bool Suppressed { get; set; }
	[Sync] public bool Burst { get; set; }
	internal bool Zoomed => zoom > 0;
	bool Fanning;

	// Clip1 is host-owned. Multiple rounds can leave the magazine before its next snapshot.
	int? predictedClip;
	internal int Rounds => predictedClip is { } count && !IsProxy ? Math.Min( count, Clip1 ) : Clip1;

	Texture scopeArc, scopeLine;
	int zoom, resumeZoom, remaining;
	double nextShot, nextSecondary;
	TimeUntil nextRound, nextNoise, nextFlyby;
	TimeUntil? hammer, silencer;
	IDisposable recharge;
	TimeSince zoomChanged;
	(float Fov, float Weight) fromZoom;

	internal void Configure( WeaponData data, WeaponLibrary library )
	{
		float Value( string name ) => data.Number( name );
		Taser = data.Name == "taser";
		Penetration = Value( "m_flPenetration" );
		HeadshotMultiplier = Value( "m_flHeadshotMultiplier" );
		RangeModifier = Taser ? 1 : Value( "m_flRangeModifier" );
		RecoilSeed = data.Int( "m_nRecoilSeed" );
		SpreadSeed = data.Int( "m_nSpreadSeed" );
		Negev = data.Name == "negev";
		PrimaryAccuracy = Taser ? default : new( data, false );
		AlternateAccuracy = Taser ? default : new( data, true );
		Ballistics = new()
		{
			Damage = data.Int( "m_nDamage" ), Pellets = data.Int( "m_nNumBullets" ), Range = Value( "m_flRange" ), Radius = 0,
			SpreadBase = Degrees( PrimaryAccuracy.Spread + PrimaryAccuracy.Stand ),
			SpreadGrowth = Degrees( PrimaryAccuracy.Fire ), SpreadRecovery = PrimaryAccuracy.RecoveryStand
		};
		Npc = Npc with
		{
			MaxRange = Math.Min( Npc.MaxRange, Ballistics.Range ),
			BurstMin = Math.Min( Npc.BurstMin, data.Clip ),
			BurstMax = Math.Min( Npc.BurstMax, data.Clip )
		};
		PrimaryDelay = Value( "m_flCycleTime" );
		PrimaryAutomatic = data.Flag( "m_bIsFullAuto" );
		Revolver = data.Flag( "m_bIsRevolver" );
		if ( Revolver ) SecondaryDelay = data.Number( "m_flCycleTime", true );
		IncrementalReloading = data.ReloadByShell;
		CanCancelReload = IncrementalReloading;
		Decoy = DecoyPattern.From( data );
		var shot = data.SoundName( "SINGLE" );
		ShotDistance = library.HearingDistance( shot );
		NormalShot = WeaponLibrary.Sound( shot );
		LowAmmo = data.Sound( "NEARLYEMPTY" );
		AccurateShot = data.Sound( "SINGLE_ACCURATE" );
		AccurateThreshold = Value( "m_flInaccuracyAltSoundThreshold" );
		EmptyShot = WeaponLibrary.Sound( Taser ? "Weapon_Taser.ChargeNotReady" : data.Type == "WEAPONTYPE_PISTOL" ? "Default.ClipEmpty_Pistol" : "Default.ClipEmpty_Rifle" );
		Suppressed = data.Text( "m_eSilencerType" ) is "WEAPONSILENCER_INTEGRATED" or "WEAPONSILENCER_DETACHABLE";
		Detachable = data.Text( "m_eSilencerType" ) == "WEAPONSILENCER_DETACHABLE";
		if ( Suppressed )
		{
			SuppressedShot = data.Sound( "SPECIAL1" );
			SuppressedDistance = library.HearingDistance( data.SoundName( "SPECIAL1" ) );
		}
		if ( !Taser )
		{
			var supersonic = data.Type is "WEAPONTYPE_RIFLE" or "WEAPONTYPE_SNIPER_RIFLE" or "WEAPONTYPE_SUBMACHINEGUN";
			if ( !Suppressed || Detachable )
				Flyby = WeaponLibrary.Sound( supersonic ? "BulletBy.Supersonic.Crack" : "BulletBy.Subsonic" );
			if ( Suppressed )
				SuppressedFlyby = WeaponLibrary.Sound( "BulletBy.Subsonic" );
		}
		if ( data.Flag( "m_bHasBurstMode" ) )
		{
			BurstInterval = Value( "m_flTimeBetweenBurstShots" );
			BurstCycle = Value( "m_flCycleTimeWhenInBurstMode" );
		}
		ZoomLevels = new float[data.Int( "m_nZoomLevels" )];
		for ( int i = 0; i < ZoomLevels.Length; i++ ) ZoomLevels[i] = Value( $"m_nZoomFOV{i + 1}" );
		ZoomTimes = new float[ZoomLevels.Length + 1];
		for ( int i = 0; i < ZoomTimes.Length; i++ ) ZoomTimes[i] = Value( $"m_flZoomTime{i}" );
		HideWhenZoomed = data.Flag( "m_bHideViewModelWhenZoomed" );
		// CS2 cycles scopes and fire modes every 19.2 ticks at 64 Hz.
		if ( ZoomLevels.Length > 0 || BurstInterval > 0 ) SecondaryDelay = 0.3f;
		SecondaryAutomatic = BurstInterval > 0;
		UnzoomAfterShot = data.Flag( "m_bUnzoomsAfterShot" );
		ZoomIn = data.Sound( "ZOOM_IN" );
		ZoomOut = data.Sound( "ZOOM_OUT" );
	}

	public override bool CanSecondaryAttack() => (BurstInterval > 0 || ZoomLevels.Length > 0 || Detachable || Revolver)
		&& base.CanSecondaryAttack() && remaining == 0 && !hammer.HasValue && (!Revolver || CanPrimaryAttack());

	public override void DryFire()
	{
		PlayWeaponSound( EmptyShot );
		base.DryFire();
	}

	void PlayWeaponSound( SoundEvent cue )
	{
		if ( cue is null || Application.IsDedicatedServer ) return;
		if ( cue is WeaponSound sound ) sound.Play( WorldPosition, GameObject, IsHeld );
		else GameObject.PlaySound( cue );
	}

	public override void PrimaryAttack()
	{
		FireRound( Owner.IsValid() && Input.Pressed( "attack1" ) );
		if ( Burst )
		{
			remaining = 2;
			nextRound = BurstInterval;
			SetNextFire( BurstCycle );
		}
	}

	// Keep the fractional tick across consecutive inputs, never across a pause.
	static double CycleStart( double next )
	{
		var now = Time.NowDouble;
		return next > now || now - next >= Time.Delta ? now : next;
	}

	// Float roundoff mustn't defer an on-time input by a frame.
	static float RemainingCycle( double next ) => (float)(next - Time.NowDouble) - 0.000001f;

	void FireRound( bool pressed = false )
	{
		hammer = null;
		var mode = Mode;
		if ( IsHeld )
		{
			var rounds = Rounds;
			if ( !HasPrimaryAmmo() || !TakePrimaryAmmo() ) return;
			if ( !Networking.IsHost && UsesAmmo ) predictedClip = rounds - 1;
		}

		var now = Time.NowDouble;
		nextShot = CycleStart( nextShot );
		// A new trigger press fires now. A held trigger can fire between ticks.
		// The cooldown keeps its fractional cycle in either case.
		var firedAt = pressed ? now : nextShot;
		Shoot( mode, firedAt );
		var cycle = Fanning ? SecondaryDelay : PrimaryDelay;
		nextShot += cycle;
		// Shots lock both triggers. A burst has one cooldown for the whole volley.
		if ( !Burst )
		{
			nextSecondary = nextShot;
			SetNextFire( PrimaryAutomatic && !Fanning ? RemainingCycle( nextShot ) : cycle );
		}
		var recoverAt = firedAt + cycle;
		recoveryStart = Time.Delta > 0 ? now + Math.Ceiling( (recoverAt - now) / Time.Delta ) * Time.Delta : recoverAt;
		if ( UnzoomAfterShot && Zoomed )
		{
			resumeZoom = zoom;
			SetZoom( 0 );
		}
	}

	public override void SecondaryAttack()
	{
		if ( BurstInterval > 0 || ZoomLevels.Length > 0 )
		{
			nextSecondary = CycleStart( nextSecondary ) + SecondaryDelay;
			SetNextSecondaryFire( RemainingCycle( nextSecondary ) );
		}

		if ( BurstInterval > 0 )
		{
			Burst = !Burst;
			PlayWeaponSound( WeaponLibrary.Sound( "Weapon.AutoSemiAutoSwitch" ) );
		}
		else if ( ZoomLevels.Length > 0 )
		{
			SetZoom( (zoom + 1) % (ZoomLevels.Length + 1) );
			if ( Zoomed ) PlayZoomIn();
			else PlayWeaponSound( ZoomOut );
		}
		else if ( Detachable )
		{
			ToggleSilencer( Suppressed );
			silencer = Suppressed ? DetachTime : AttachTime;
			SetNextFire( silencer.Value );
		}
		else if ( Revolver )
		{
			Fanning = true;
			FireRound();
			Fanning = false;
		}
	}

	// Only the shooter hears the scope disengage.
	[Rpc.Broadcast( NetFlags.OwnerOnly )]
	void PlayZoomIn() => PlayWeaponSound( ZoomIn );

	[Rpc.Broadcast( NetFlags.OwnerOnly )]
	void ToggleSilencer( bool detach )
	{
		if ( !detach )
		{
			View?.Renderer.ClearPhysicsBones();
			WorldModel?.GetComponent<WeaponModel>()?.Renderer.ClearPhysicsBones();
		}
		PendingGesture = detach ? Gesture.Detach : Gesture.Attach;
		View?.Play( detach ? "silencer_detach" : "silencer_attach" );
	}

	// Share the shooter's ray origin across pellets. A remote player's eyes can be behind the shot or offset from the camera.
	[Rpc.Broadcast( NetFlags.OwnerOnly )]
	void PlayVolley( ShotEffect[] volley, Vector3 origin, Gesture action, bool accurate, bool lowAmmo )
	{
		if ( volley is null ) return;
		foreach ( var shot in volley )
			PlayShot( shot, shot.Origin ?? origin, action, accurate ? AccurateShot : null, lowAmmo );
	}

	protected override void OnShootEffects( ShotEffect shot )
	{
		var start = shot.Origin ?? (!IsProxy ? base.AimRay.Position : Owner.IsValid() ? Owner.EyeTransform.Position : GetMuzzleTransform().Position);
		PlayShot( shot, start, Gesture.Shoot );
	}

	void PlayShot( ShotEffect shot, Vector3 start, Gesture action, SoundEvent soundOverride = null, bool lowAmmo = false )
	{
		var path = new Line( start, shot.HitPosition );
		SmokeCloud.Disperse( Scene, path );
		PlayFlyby( path );
		if ( !shot.NoEvents )
		{
			// NPC shooters announce their own bursts. Match the Source mount's cadence for players.
			if ( Networking.IsHost && nextNoise <= 0 && Owner is { IsValid: true } player )
			{
				var distance = Suppressed && SuppressedDistance > 0 ? SuppressedDistance : ShotDistance;
				Scene.GetSystem<NpcSystem>()?.EmitStimulus( StimulusKinds.Gunshot, player.WorldPosition, player.GameObject, distance, 1.5f );
				nextNoise = 0.25f;
			}
			PlayWeaponSound( soundOverride ?? (Suppressed ? SuppressedShot : null) ?? NormalShot );
			// In live CS2 an AK warns at six rounds for listeners and five for the shooter.
			if ( lowAmmo && (IsProxy || Rounds < ClipMaxSize / 5) ) PlayWeaponSound( LowAmmo );
			if ( Taser && IsHeld && UsesAmmo ) BeginRecharge();
			PendingGesture = action;
		}
		if ( WeaponModel is WeaponModel model )
		{
			if ( !shot.NoEvents ) model.PrepareShot( this, action );
			// Visual tracers start at the animated muzzle unless the bullet just exited cover.
			model.Trace( shot );
		}
		base.OnShootEffects( shot with { Origin = start } );
	}

	void PlayFlyby( Line path )
	{
		if ( nextFlyby > 0 || (Suppressed ? SuppressedFlyby : Flyby) is not WeaponSound sound ) return;
		if ( Owner is { IsProxy: false } ) return;

		// cl_tracer_whiz_distance applies to the bullet path, independent of visible tracer frequency.
		var listener = Sound.Listener.Position;
		var delta = path.Delta;
		var along = (listener - path.Start).Dot( delta );
		if ( along <= 0 || along >= delta.LengthSquared ) return;
		var closest = path.Start + delta * (along / delta.LengthSquared);
		if ( closest.DistanceSquared( listener ) > 72 * 72 ) return;

		sound.Play( closest );
		nextFlyby = Math.Max( 0.1f, sound.BlockDuration );
	}

	protected override void OnShootImpact( in ShotEffect shot )
	{
		if ( !Taser )
		{
			base.OnShootImpact( shot );
			return;
		}

		if ( !shot.Hit || !shot.HitObject.IsValid() ) return;
		var player = shot.HitObject.GetComponentInParent<PlayerController>();
		var npc = shot.HitObject.GetComponentInParent<BaseNpc>();
		var body = player?.Renderer ?? npc?.Renderer;
		var victim = body?.GameObject ?? player?.GameObject ?? npc?.GameObject;
		if ( !victim.IsValid() ) return;

		WeaponLibrary.Sound( "Weapon_Taser.Hit" )?.Play( shot.HitPosition );
		var impact = Particle( "particles/blood_impact/impact_taser_bodyfx.vpcf" );
		if ( !impact.IsValid() ) return;
		var fx = Spawn( impact, new Transform( victim.WorldTransform.PointToLocal( shot.HitPosition ) ), victim );
		if ( body.IsValid() && fx.GetComponentInChildren<Base.ParticleSkin>() is { } skin )
			HoldPose.BindImpact( body, skin );
	}

	protected override bool WantsPrimaryAttack()
	{
		if ( Burst ) return Input.Pressed( "attack1" );
		if ( Revolver && HasPrimaryAmmo() ) return hammer is { } ready && ready <= 0;
		return base.WantsPrimaryAttack();
	}

	protected override void Think()
	{
		base.Think();
		CheckReloadInput();
		if ( silencer is { } timer && timer <= 0 )
		{
			silencer = null;
			Suppressed = !Suppressed;
		}
		if ( Revolver )
		{
			if ( !Input.Down( "attack1" ) || !CanPrimaryAttack() )
			{
				if ( hammer.HasValue ) View?.Play( "idle" );
				hammer = null;
			}
			else if ( !hammer.HasValue )
			{
				View?.Play( "prepare_shoot" );
				hammer = 0.25f;
			}
		}
		if ( IsReloading ) SetZoom( 0 );
		if ( resumeZoom > 0 && NextPrimaryFire <= 0 )
		{
			if ( CanResumeZoom ) SetZoom( resumeZoom );
			resumeZoom = 0;
		}
		if ( remaining > 0 && nextRound <= 0 )
		{
			if ( !HasPrimaryAmmo() ) remaining = 0;
			else
			{
				remaining--;
				nextRound = (float)nextRound + BurstInterval;
				FireRound();
			}
		}
	}

	bool CanResumeZoom => !IsReloading && HasPrimaryAmmo();

	void SetZoom( int level )
	{
		if ( zoom == level ) return;
		fromZoom = ZoomLens;
		zoomChanged = 0;
		zoom = level;
		if ( HideWhenZoomed && ViewModel.IsValid() )
			foreach ( var renderer in ViewModel.GetComponentsInChildren<SkinnedModelRenderer>( true ) )
				renderer.RenderOptions.Overlay = !Zoomed;
	}

	bool HasSight => !HideWhenZoomed && ZoomLevels.Length > 0 && ZoomLevels[0] < 90;
	internal float AimFraction => HasSight ? ZoomLens.Weight : 0;

	protected override void PlaceViewModel( CameraComponent camera, in CameraView view )
	{
		base.PlaceViewModel( camera, view );
		if ( HasSight && View is { } model )
			model.Renderer.Attributes.Set( "IronSight", AimFraction );
	}

	protected override (float MaxSpeed, float Weight) ViewMovement =>
		(Alternate ? AlternateAccuracy.Speed : MaxSpeed, 1 - AimFraction);

	// Keep the player's own camera FOV at either end of aiming. A change of scope
	// level interpolates between the weapon's authored lenses instead.
	(float Fov, float Weight) ZoomLens
	{
		get
		{
			var time = ZoomTimes[zoom];
			var t = time > 0 ? ((float)zoomChanged / time).Clamp( 0, 1 ) : 1;
			if ( !Zoomed ) return (fromZoom.Fov, fromZoom.Weight * (1 - t));
			var weight = float.Lerp( fromZoom.Weight, 1, t );
			var fov = weight > 0 ? float.Lerp( fromZoom.Fov, ZoomLevels[zoom - 1], t / weight ) : 0;
			return (fov, weight);
		}
	}

	public override void DrawCrosshair( Painter painter, Vector2 center )
	{
		if ( !ShowCrosshair || Zoomed && Owner is not { ThirdPerson: true } ) return;
		var camera = Scene.Camera;
		var height = camera.ScreenRect.Height;
		var focal = Crosshair.FocalLength( camera );
		if ( Crosshair.FollowRecoil && Owner is { ThirdPerson: false } && HasPunch )
		{
			var recoil = Recoil( Time.NowDouble ) - cameraKick;
			center += new Vector2( -recoil.yaw, recoil.pitch ) * (MathF.PI / 180 * focal);
		}
		var mode = Mode;
		var kick = recoilIndex > 0 && Owner.IsValid() ? MathF.Max( 0, penalty - mode.Stance( Owner ) ) : 0;
		Crosshair.Draw( painter, center, height, (Inaccuracy( mode ) + mode.Spread) * SpreadScale * focal, kick * focal );
	}

	public override void DrawHud( Painter painter, Vector2 crosshair )
	{
		if ( !Zoomed || Owner is { ThirdPerson: true } )
		{
			base.DrawHud( painter, crosshair );
			return;
		}
		var size = Scene.Camera.ScreenRect.Size;
		var center = size * 0.5f;
		using var scope = painter.Scope();
		painter.Stroke = Stroke.None;
		if ( HasSight )
		{
			painter.Fill = Crosshair.Tint;
			painter.Circle( center, Math.Max( 1, size.y / 360 ) );
			return;
		}
		var mode = Mode;
		var inaccuracy = Inaccuracy( mode );
		var steady = Owner is { IsDucking: true } ? mode.Crouch : mode.Stand;
		// CS2 authors horizontal scope FOV at 4:3. The inner lines show the projected shot cone.
		var focal = size.y * (2f / 3) / MathF.Tan( ZoomLevels[zoom - 1].DegreeToRadian() * 0.5f );
		var gap = (inaccuracy + mode.Spread) * SpreadScale * focal;
		var blur = MathF.Max( 0, inaccuracy - steady ) * SpreadScale * size.y;
		Crosshair.DrawScope( painter, size, scopeArc, scopeLine, gap, blur );
	}

	protected override void ModifyCamera( CameraComponent camera, ref CameraView view )
	{
		cameraKick = CameraRecoil( Time.NowDouble );
		if ( cameraKick != default ) view.Rotation = (view.Rotation.Angles() + cameraKick).ToRotation();
		if ( !Zoomed && (ZoomLevels.Length == 0 || zoomChanged >= ZoomTimes[0]) ) return;
		var lens = ZoomLens;
		var target = Screen.CreateVerticalFieldOfView( lens.Fov, ViewMotion.ProjectionAspect( camera ) * 0.75f );
		view.FieldOfView = float.Lerp( view.FieldOfView, target, lens.Weight );
	}

	protected override void OnEquipped()
	{
		if ( HideWhenZoomed && !IsProxy && !Application.IsHeadless )
		{
			scopeArc ??= Material.Load( "mount://cs2/materials/sprites/scope_arc.vmat" )?.GetTexture( "g_tColor" );
			scopeLine ??= Material.Load( "mount://cs2/materials/sprites/scope_line_blur.vmat" )?.GetTexture( "g_tColor" );
		}
		base.OnEquipped();
	}

	protected override void OnHolstered()
	{
		silencer = null;
		predictedClip = null;
		remaining = resumeZoom = 0;
		ResetRecoil();
		penalty = 0;
		nextShot = nextSecondary = 0;
		hammer = null;
		SetZoom( 0 );
		base.OnHolstered();
		reloadEnd = 0;
		reloadHeld = null;
		requestedSilent = false;
		if ( Networking.IsHost && SilentReload ) ApplySilentReload( false );
	}

	protected override void OnUpdate()
	{
		base.OnUpdate();
		if ( Networking.IsHost && SilentReload && !IsReloadActionActive ) ApplySilentReload( false );
		if ( HasSight && View is { } view )
		{
			var amount = AimFraction;
			view.Arms.Animation.Parameters.TrySet( "weapon_ironsight_amount", amount );
			view.Renderer.Animation.Parameters.TrySet( "weapon_ironsight_amount", amount );
		}
		if ( Clip1 <= predictedClip ) predictedClip = null;
		if ( Taser && Clip1 == 0 ) BeginRecharge();
	}

	void BeginRecharge()
	{
		if ( recharge is not null ) return;

		// Inventory disables holstered items. The Zeus still recharges and signals ready in the pocket.
		TimeUntil ready = 30;
		var empty = Clip1 == 0;
		recharge = Scene.AddHook( GameObjectSystem.Stage.FinishUpdate, 0, Tick, nameof( Firearm ), "Recharge Zeus" );

		void Tick()
		{
			if ( this.IsValid() )
			{
				// The shot can reach a client before the empty magazine snapshot.
				empty |= Clip1 == 0;
				if ( !empty && ready > 0 ) return;
				if ( Clip1 == 0 )
				{
					if ( !Networking.IsHost || ready > 0 ) return;
					Clip1 = 1;
				}

				predictedClip = null;
				if ( IsHeld ) PlayWeaponSound( WeaponLibrary.Sound( "Weapon_Taser.ChargeReady" ) );
			}

			recharge.Dispose();
			recharge = null;
		}
	}

	protected override bool OnValidateShotClaim( in ShotClaim claim )
	{
		if ( claim.Pellets.Length > Ballistics.Pellets || claim.Force > Ballistics.Force ) return false;
		foreach ( var pellet in claim.Pellets )
		{
			if ( claim.Damage > Ballistics.Damage * DamageScale( pellet.Tags ) ) return false;
		}
		return true;
	}
}
