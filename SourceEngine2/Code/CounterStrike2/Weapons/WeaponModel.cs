using Sandbox;
using Sandbox.Animation;
using Sandbox.Mounting;
using System.Collections.Generic;
using System;
using Gesture = SourceEngine2.CounterStrike2.Weapon.Gesture;

namespace SourceEngine2.CounterStrike2;

sealed class WeaponModelPrefab( WeaponLibrary library, WeaponData data, bool view ) : ResourceLoader
{
	PrefabFile prefab;

	protected override object Load()
	{
		var builder = new PrefabBuilder().WithName( Path );
		using ( builder.Scope() )
		{
			Game.ActiveScene.Enabled = false;
			var root = new GameObject( true, data.Name ) { NetworkMode = NetworkMode.Never };
			var model = root.AddComponent<WeaponModel>();
			if ( view )
			{
				var arms = AddModel( root, "Arms", "mount://cs2/weapons/models/shared/arms/weapon_arms.vmdl" );
				arms.Animation.Graph = Graph.Load( $"{Parent.Path}/hands.ag" );
				model.Arms = arms;
				var gloves = AddModel( root, "Gloves", "mount://cs2/agents/models/shared/arms/glove_fullfinger/glove_fullfinger.vmdl" );
				gloves.SetBodyGroup( "first_or_third_person", 1 );
				gloves.BoneMergeTarget = arms;
			}

			var weapon = AddModel( root, "Weapon", data.Model );
			weapon.CreateAttachments = true;
			weapon.Animation.Graph = Graph.Load( view ? $"{Parent.Path}/weapon.ag" : $"{Parent.Path}/held.ag" );
			weapon.UseAnimGraph = weapon.Animation.Graph is not null;
			model.Configure( weapon, library, data );
			if ( !Application.IsHeadless && data.Flag( "m_bReserveAmmoAsClips" ) )
				model.LoadMagazine();
		}
		return prefab = builder.Create();
	}

	SkinnedModelRenderer AddModel( GameObject root, string name, string path )
	{
		var renderer = new GameObject( root, true, name ).AddComponent<SkinnedModelRenderer>();
		renderer.Model = Model.Load( path );
		renderer.UseAnimGraph = view;
		if ( view )
		{
			renderer.RenderOptions.Game = false;
			renderer.RenderOptions.Overlay = true;
			renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
		}
		return renderer;
	}

	protected override void Shutdown() => PrefabBuilder.Destroy( prefab );
}

public sealed partial class WeaponModel : BaseWeaponModel, Component.IAnimationEvent
{
	[Property] public SkinnedModelRenderer Arms { get; set; }
	[Property] public bool Dual { get; set; }
	[Property] public GameObject Smoke { get; set; }
	[Property] public GameObject Tracer { get; set; }
	[Property] public GameObject QuietFlash { get; set; }
	[Property] public int Frequency { get; set; }
	[Property] public int SilencedFrequency { get; set; }
	[Property] public float EjectDelay { get; set; }
	internal Weapon Weapon { get; set; }

	internal void Configure( SkinnedModelRenderer weapon, WeaponLibrary library, WeaponData data )
	{
		Renderer = weapon;
		Dual = data.Name == "elite";
		// The separate holster mesh belongs on the player’s belt.
		if ( Dual ) weapon.BodyGroups = 1;
		TracerEffect = MuzzleEffect = EjectBrass = null;
		if ( data.Clip > 0 )
		{
			Tracer = Particle( data.Text( "m_szTracerParticle" ) );
			Frequency = (int)data.Number( "m_nTracerFrequency" );
			SilencedFrequency = (int)data.Number( "m_nTracerFrequency", true );
			if ( !Arms.IsValid() && library.WorldClip( data.WorldShot ) is { } file && library.WorldTrack( file, false ) is { } shot )
			{
				foreach ( var ev in shot.GetEvents<Base.ClipEvent>() )
					if ( ev.Data.Name == "CNmParticleEvent" ) BindEffect( ev.Data, ev.StartTime );
			}
		}
	}

	protected override void OnEnabled()
	{
		Weapon = GetComponentInParent<Weapon>( true );
		if ( Arms.IsValid() ) Arms.OnAnimTagEvent += OnTag;
		SetMuzzle( false );
		attached = null;
		UpdateAttachments();
	}

	bool? attached;

	void UpdateAttachments()
	{
		if ( Weapon is not Firearm gun || !(gun.Detachable || gun.FrontMagazine) ) return;
		// The CZ75_Front_mag mask scales magazine2 to zero after the first reload.
		// Apply it to the separate weapon renderer, including the dropped pickup.
		bool visible = gun.FrontMagazine ? !gun.FrontMagazineUsed : gun.Suppressed;
		if ( attached == visible ) return;
		if ( visible ) Renderer.ClearPhysicsBones();
		else if ( !Renderer.TrySetBoneTransform( gun.FrontMagazine ? "magazine2" : "silencer", Renderer.WorldTransform.WithScale( 0 ) ) ) return;

		attached = visible;
		if ( !gun.Detachable ) return;
		MuzzleGameObject = Renderer.GetAttachmentObject( gun.Suppressed ? "muzzle_flash2" : "muzzle_flash" );
	}

	internal void SetMuzzle( bool left )
	{
		MuzzleGameObject = Renderer.GetAttachmentObject( left ? "muzzle_flash2" : "muzzle_flash" );
		ShellEjectGameObject = Renderer.GetAttachmentObject( left ? "shell_eject2" : "shell_eject" );
	}

	void OnTag( SceneModel.AnimTagEvent tag )
	{
		if ( tag.Name == "WPN_IDLE_START" && tag.Status == SceneModel.AnimTagStatus.Start )
			ChooseVariation( "idle_variation" );
	}

	// The arms and weapon run separate graphs but must select the same clip.
	void ChooseVariation( string parameter, int? choice = null )
	{
		float variation = choice ?? Game.Random.Next( 1 << 20 );
		Arms.Animation.Parameters.TrySet( parameter, variation );
		Renderer.Animation.Parameters.TrySet( parameter, variation );
	}

	internal bool Play( string action )
	{
		if ( !Arms.IsValid() ) return false;
		if ( action == "draw" ) ChooseVariation( "variation", Weapon?.DrawVariation );
		if ( action == "lookat01" ) ChooseVariation( "variation" );
		if ( !Arms.Animation.Parameters.TryTrigger( action ) ) return false;
		Renderer.Animation.Parameters.TryTrigger( action );
		return true;
	}

	internal void Inspect( bool held )
	{
		if ( !Arms.IsValid() ) return;
		Arms.Animation.Parameters.TrySet( "inspect_held", held );
		Renderer.Animation.Parameters.TrySet( "inspect_held", held );
		if ( held ) Play( "lookat01" );
	}

	bool FrontMagazineUsed => Weapon is Firearm { FrontMagazineUsed: true };

	public override void OnDeploy()
	{
		UpdateAmmo();
		Play( FrontMagazineUsed ? "draw2" : "draw" );
	}

	void UpdateAmmo()
	{
		if ( Arms.IsValid() && Weapon is Firearm gun )
			Renderer.Animation.Parameters.TrySet( "weapon_ammo", (float)gun.Rounds );
	}

	internal void SetSilentReload( bool silent )
	{
		if ( !Arms.IsValid() ) return;
		Arms.Animation.Parameters.TrySet( "silent_reload", silent );
		Renderer.Animation.Parameters.TrySet( "silent_reload", silent );
	}

	public override void OnReloadStart()
	{
		SetSilentReload( Weapon is Firearm { SilentReload: true } );
		SetLoading( true );
		if ( Weapon is { IncrementalReloading: true } ) OnIncrementalReload();
		if ( Weapon?.Clip1 == 0 && Play( FrontMagazineUsed ? "reload2_empty" : "reload_empty" ) ) return;
		Play( FrontMagazineUsed ? "reload2" : "reload" );
	}

	public override void OnReloadFinish()
	{
		SetLoading( false );
		UpdateAmmo();
	}

	public override void OnIncrementalReload()
	{
		if ( !Arms.IsValid() || !Weapon.IsValid() ) return;
		float needed = Math.Min( Weapon.ClipMaxSize - Weapon.Clip1, Weapon.Ammo1 );
		Arms.Animation.Parameters.TrySet( "shells_needed", needed );
		Renderer.Animation.Parameters.TrySet( "shells_needed", needed );
	}

	void SetLoading( bool loading )
	{
		if ( !Arms.IsValid() ) return;
		Arms.Animation.Parameters.TrySet( "b_reloading", loading );
		Renderer.Animation.Parameters.TrySet( "b_reloading", loading );
	}

	public override void OnReloadCancel()
	{
		SetLoading( false );
		Play( "idle" );
	}

	public override void OnDryFire() => Play( "dryfire" );

	internal void PrepareShot( Firearm firearm, Gesture action )
	{
		if ( Dual ) SetMuzzle( action is Gesture.ShootLeft or Gesture.ShootLeftLast );
		suppressed = firearm.Suppressed;
		UpdateAttachments();
		var frequency = suppressed ? SilencedFrequency : Frequency;
		trace = frequency > 0 && shotCount++ % frequency == 0;
		if ( !Arms.IsValid() ) return;
		UpdateAmmo();
		bool last = firearm.Rounds == 0;
		if ( Dual )
			Play( action switch
			{
				Gesture.ShootLeftLast => "shoot_leftlast", Gesture.ShootLeft => "shoot_left1",
				Gesture.ShootRightLast => "shoot_rightlast", _ => "shoot_right1"
			} );
		else if ( !(last && Play( "shoot_empty" )) && !(firearm.AimFraction >= 0.1f && Play( "ironsight_shoot" )) )
			Play( action == Gesture.ShootAlt ? "shoot_alt1" : "shoot1" );
	}

	bool suppressed;
	int shotCount;
	bool trace;
	TimeUntil? ejectAt;
	WeaponSound.Loop loop;

	internal static GameObject Particle( string path ) => string.IsNullOrEmpty( path ) || Application.IsHeadless
		? null : GameObject.GetPrefab( $"mount://cs2/{path}.prefab" );

	static GameObject Particle( Base.ClipEvent ev )
	{
		var path = Field( ev, "m_hParticleSystem" );
		if ( string.IsNullOrEmpty( path ) ) return null;
		var config = Field( ev, "m_config" );
		if ( string.IsNullOrEmpty( config ) || config.StartsWith( "shell_eject" ) ) return Particle( path );
		return Particle( $"{path}.prefab/config_{config}" );
	}

	internal void BindEffect( Base.ClipEvent ev, float time )
	{
		var effect = Particle( ev );
		if ( Field( ev, "m_config" ).StartsWith( "shell_eject" ) )
		{
			EjectBrass = effect;
			EjectDelay = time;
		}
		else if ( Field( ev, "m_tags" ).Contains( " silenced" ) ) QuietFlash = effect;
		else if ( !MuzzleEffect.IsValid() ) MuzzleEffect = effect;
		else Smoke = effect;
	}

	internal void Trace( BaseCombatWeapon.ShotEffect shot )
	{
		if ( !trace || !Tracer.IsValid() || shot.HitPosition == default ) return;
		var muzzle = Arms.IsValid() && MuzzleGameObject.IsValid() ? Renderer.GetAttachment( MuzzleGameObject.Name ) : null;
		var origin = (muzzle ?? GetMuzzleTransform()).WithScale( 1 );
		Spawn( Tracer, shot.Origin.HasValue ? origin.WithPosition( shot.Origin.Value ) : origin, target: shot.HitPosition );
	}

	internal static GameObject Spawn( GameObject prefab, Transform transform, GameObject parent = null, float? duration = null, Vector3? target = null, SkinnedModelRenderer view = null )
	{
		var go = prefab.Clone( new CloneConfig { Transform = transform, Parent = parent, StartEnabled = false } );
		go.NetworkMode = NetworkMode.Never;
		if ( duration is null or > 0 )
		{
			var lifetime = go.GetOrAddComponent<TemporaryEffect>();
			if ( duration is { } seconds )
			{
				lifetime.DestroyAfterSeconds = seconds;
				lifetime.WaitForChildEffects = false;
			}
		}
		if ( target is { } point )
		{
			foreach ( var effect in go.GetComponentsInChildren<ITargetedEffect>( true ) )
				effect.SetTarget( point );
		}
		if ( view.IsValid() )
		{
			foreach ( var sprite in go.GetComponentsInChildren<ParticleSpriteRenderer>( true ) )
			{
				sprite.RenderOptions.Game = false;
				sprite.RenderOptions.Overlay = true;
			}
			go.AddComponent<ViewEffect>().Renderer = view;
		}
		go.Enabled = true;
		return go;
	}

	public override void OnAttack( Vector3? hitPoint = null, Vector3? origin = null )
	{
		// The first-person animation emits the casing at the authored frame, including bolt actions.
		if ( Arms.IsValid() ) return;
		var flash = suppressed && QuietFlash.IsValid() ? QuietFlash : MuzzleEffect;
		if ( flash.IsValid() && MuzzleGameObject.IsValid() ) Spawn( flash, global::Transform.Zero, MuzzleGameObject );
		if ( Smoke.IsValid() ) Spawn( Smoke, GetMuzzleTransform() );
		if ( !EjectBrass.IsValid() || !ShellEjectGameObject.IsValid() ) return;
		if ( EjectDelay > 0 ) ejectAt = EjectDelay;
		else Spawn( EjectBrass, GetShellEjectTransform() );
	}

	protected override void OnUpdate()
	{
		UpdateAttachments();
		if ( ejectAt is not { } timer || timer > 0 ) return;
		ejectAt = null;
		if ( ShellEjectGameObject.IsValid() ) Spawn( EjectBrass, GetShellEjectTransform() );
	}

	protected override void OnDisabled()
	{
		if ( Arms.IsValid() ) Arms.OnAnimTagEvent -= OnTag;
		ejectAt = null;
		StopLoop();
	}

	internal static bool IsLoop( string name ) => name.EndsWith( "Loop", StringComparison.OrdinalIgnoreCase );

	internal void PlayLoop( string name )
	{
		StopLoop();
		loop = WeaponLibrary.Sound( name )?.PlayLoop( GameObject ) ?? default;
	}

	internal void StopLoop()
	{
		loop.Stop();
		loop = default;
	}

	internal static string Field( Base.ClipEvent ev, string name ) => ev.Fields.GetValueOrDefault( name )?.ToString() ?? "";

	void Component.IAnimationEvent.OnAnimationEvent( AnimationEvent ev )
	{
		if ( ev is not Base.ClipEvent cue || ev.Renderer != (Arms ?? Renderer) || Application.IsHeadless ) return;
		if ( Weapon.IsValid() && Weapon.WeaponModel != this ) return;
		if ( IsMagazineDrop( cue ) )
		{
			DropMagazine( Field( cue, "m_secondaryID" ) );
			return;
		}
		if ( cue.Name == "CNmSoundEvent" )
		{
			if ( Weapon is Firearm { SilentReload: true, IsProxy: true } ) return;
			var name = Field( cue, "m_name" );
			if ( IsLoop( name ) ) PlayLoop( name );
			else WeaponLibrary.Sound( name )?.Play( WorldPosition, GameObject );
			return;
		}
		if ( cue.Name != "CNmParticleEvent" ) return;
		var tags = Field( cue, "m_tags" );
		if ( tags.Contains( suppressed ? " unsilenced" : " silenced" ) ) return;
		var config = Field( cue, "m_config" );
		var point = Field( cue, "m_attachmentPoint0" );
		var shell = config.StartsWith( "shell_eject" );
		var anchor = point.Length > 0 ? Renderer.GetAttachmentObject( point )
			: shell ? Renderer.GetAttachmentObject( config ) : MuzzleGameObject;
		// Some last-round clips address the suppressed muzzle directly without a silenced tag.
		if ( point is "muzzle_flash" or "muzzle_flash2" && anchor != MuzzleGameObject ) return;
		if ( !anchor.IsValid() || Particle( cue ) is not { } effect ) return;
		if ( shell ) Spawn( effect, (Renderer.GetAttachment( anchor.Name ) ?? anchor.WorldTransform).WithScale( 1 ) );
		else Spawn( effect, global::Transform.Zero, anchor, view: Arms.IsValid() ? Renderer : null );
	}
}

// The viewmodel has a non-uniform lens scale. Its generated attachment objects
// lose that scale on the way back to local space. Sample the animated world point directly.
[Hide]
public sealed class ViewEffect : Component
{
	internal SkinnedModelRenderer Renderer { get; set; }

	protected override void OnPreRender()
	{
		if ( Renderer.IsValid() && GameObject.Parent is { } anchor && Renderer.GetAttachment( anchor.Name ) is { } pose )
			WorldPosition = pose.Position;
	}
}
