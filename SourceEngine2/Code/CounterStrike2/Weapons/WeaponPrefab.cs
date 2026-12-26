using Sandbox;
using Sandbox.Mounting;
using Sandbox.Animation;
using System;

namespace SourceEngine2.CounterStrike2;

sealed class WeaponPrefab( WeaponLibrary library ) : ResourceLoader<GameMount>
{
	WeaponData Data => field ??= library.Find( Name );
	PrefabFile prefab;

	protected override ResourceLoader ResolveChild( string name, out ResourceType type )
	{
		type = ResourceType.PrefabFile;
		switch ( name )
		{
			case "reserve.ammo":
				type = ResourceType.GameResource;
				return new Ammo( Data );
			case "world.prefab": return new WeaponModelPrefab( library, Data, false );
			case "view.prefab": return new WeaponModelPrefab( library, Data, true );
			case "hold.ag" or "held.ag":
				type = ResourceType.AnimationGraph;
				return new HoldGraph( library, Data, name == "held.ag" );
			case "hands.ag" or "weapon.ag":
				type = ResourceType.AnimationGraph;
				return new WeaponGraph( library, Data, name == "weapon.ag" );
			case "groundfire.prefab" when Name is "molotov" or "incgrenade":
				return Inferno.GroundFire( library.Content, Name == "incgrenade" );
			case "projectile.prefab" when Data.Grenade || Name == "c4":
				return new ProjectilePrefab( Data, library );
			default: return null;
		}
	}

	sealed class Ammo( WeaponData data ) : ResourceLoader
	{
		protected override object Load() => new BaseAmmoResource { Title = data.Text( "m_nPrimaryAmmoType" ) ?? data.Name, MaxReserve = data.Reserve };
	}

	protected override object Load()
	{
		if ( Data is not { } data || Model.Load( data.Model ) is not { IsError: false } model ) return null;

		var title = $"CS2 {DisplayName( Name )}";
		var builder = new PrefabBuilder().WithName( Path ).WithMetadata( "Title", title )
			.WithMetadata( "Group", Host.Title ).WithMetadata( "PreviewModel", data.Model );
		using ( builder.Scope() )
		{
			Game.ActiveScene.Enabled = false;
			var root = new GameObject( true, title ) { NetworkMode = NetworkMode.Object };
			// A disabled skinned renderer above the viewmodel stops its animation hierarchy updating.
			var pickup = new GameObject( root, true, "Pickup" ) { NetworkMode = NetworkMode.Never };
			ModelRenderer pickupRenderer;
			if ( data.Clip > 0 )
			{
				var renderer = pickup.AddComponent<SkinnedModelRenderer>();
				renderer.Model = model;
				renderer.UseAnimGraph = false;
				renderer.CreateAttachments = true;
				pickup.AddComponent<WeaponModel>().Configure( renderer, library, data );
				pickupRenderer = renderer;
			}
			else
			{
				pickupRenderer = pickup.AddComponent<ModelRenderer>();
				pickupRenderer.Model = model;
			}
			AddPhysics( root, model );
			AddThumbnail( root, model.Bounds );

			Weapon weapon;
			if ( data.Knife )
			{
				var knife = root.AddComponent<Knife>();
				knife.Configure( library, data );
				weapon = knife;
			}
			else if ( data.Clip > 0 )
			{
				var gun = root.AddComponent<Firearm>();
				gun.Configure( data, library );
				if ( data.Flag( "m_bReserveAmmoAsClips" ) )
				{
					float Insert( string action ) => Marker( ClipFor( action ), "WPN_RELOAD_ADD_AMMO" );
					gun.Magazine = new()
					{
						Duration = data.Number( "m_flDisallowAttackAfterReloadStartDuration" ),
						Insert = Insert( "reload" ), InsertEmpty = Insert( "reload_empty" ),
						Insert2 = Insert( "reload2" ), Insert2Empty = Insert( "reload2_empty" ),
						SilentInsert = Insert( "reload_silent" ), SilentInsert2 = Insert( "reload2_silent" )
					};
				}
				else if ( gun.IncrementalReloading && ClipFor( "reload" ) is { } reload )
				{
					foreach ( var cue in reload.GetEvents<Base.ClipEvent>() )
					{
						if ( !cue.Data.Fields.TryGetValue( "m_ID", out var id ) ) continue;
						switch ( id.ToString() )
						{
							case "WPN_RELOAD_LOOP" when cue.Duration > 0:
								gun.ReloadTime = cue.Duration;
								break;
							case "WPN_RELOAD_ADD_AMMO":
								if ( gun.ReloadStartTime == 0 ) gun.ReloadStartTime = cue.StartTime;
								gun.ShellFinishTime = reload.Duration - cue.StartTime;
								break;
						}
					}
				}
				if ( gun.Detachable )
				{
					gun.AttachTime = Marker( ClipFor( "silencer_attach" ), "WPN_SILENCER_ATTACH" );
					gun.DetachTime = Marker( ClipFor( "silencer_detach" ), "WPN_SILENCER_DETACH" );
				}
				weapon = gun;
			}
			else
			{
				var item = root.AddComponent<Equipment>();
				item.Kind = Name;
				if ( Name == "healthshot" && ClipFor( "inject" ) is { } inject )
				{
					item.Healing = data.Number( "m_nDamage" );
					item.UseTime = Marker( inject, "WPN_HEALTHSHOT_INJECT" );
					item.InjectionRecovery = Math.Max( 0, inject.Duration - data.ViewClips( library ).Blends.Lead( "Inject" ) - item.UseTime );
				}
				else if ( Name == "c4" ) item.UseTime = 3.2f;
				item.ThrowSpeed = data.Number( "m_flThrowVelocity" );
				if ( data.Grenade )
				{
					if ( ClipFor( "pullpin" ) is { } pin )
					{
						item.UseTime = pin.Duration;
						foreach ( var cue in pin.GetEvents<Base.ClipEvent>() )
						{
							if ( cue.Data.Name != "CNmSoundEvent" ) continue;
							var name = WeaponModel.Field( cue.Data, "m_name" );
							if ( !WeaponModel.IsLoop( name ) ) continue;
							item.HeldLoop = name;
							item.HeldLoopStart = cue.StartTime;
						}
					}
					item.OverhandTime = ClipFor( "throw_overhand" )?.Duration ?? 0;
					item.UnderhandTime = ClipFor( "throw_underhand" )?.Duration ?? 0;
					// ReadyToThrow samples static poses, so the graph won't dispatch their creation cue.
					if ( ClipFor( "throwcharge_low" ) is { } pose )
					{
						foreach ( var cue in pose.GetEvents<Base.ClipEvent>() )
						{
							if ( cue.Data.Name != "CNmParticleEvent" ) continue;
							item.HeldEffect = WeaponModel.Field( cue.Data, "m_hParticleSystem" );
							item.HeldAttachment = WeaponModel.Field( cue.Data, "m_attachmentPoint0" );
							item.HeldDelay = item.UseTime - data.ViewClips( library ).Blends.Lead( "Charge" ) + cue.StartTime;
						}
					}
				}
				if ( data.Grenade || Name == "c4" ) item.Projectile = GameObject.GetPrefab( $"{Path}/projectile.prefab" );
				weapon = item;
			}

			var scale = data.Number( "m_flDroppedModelScale" );
			if ( scale > 0 )
			{
				weapon.DroppedScale = scale;
				root.LocalScale = Vector3.One * scale;
			}
			weapon.Pickup = pickupRenderer;
			weapon.ShowCrosshair = data.ShowCrosshair;
			weapon.MaxSpeed = data.Number( "m_flMaxSpeed" );
			weapon.DisplayName = title;
			if ( !Application.IsDedicatedServer && !Application.IsHeadless )
				weapon.DisplayIcon = Texture.Load( $"thumb:{Path}" );
			(weapon.PreferredSlot, weapon.HoldType) = data.Type switch
			{
				"WEAPONTYPE_KNIFE" => (0, WeaponHolds.Knife),
				"WEAPONTYPE_TASER" or "WEAPONTYPE_PISTOL" => (1, Name == "elite" ? WeaponHolds.DualPistols : WeaponHolds.Pistol),
				"WEAPONTYPE_SHOTGUN" => (3, WeaponHolds.Shotgun),
				"WEAPONTYPE_SNIPER_RIFLE" => (3, WeaponHolds.Rifle),
				"WEAPONTYPE_GRENADE" => (4, WeaponHolds.Throwable),
				"WEAPONTYPE_C4" or "WEAPONTYPE_STACKABLEITEM" => (5, WeaponHolds.Item),
				"WEAPONTYPE_SUBMACHINEGUN" => (2, WeaponHolds.Smg),
				_ => (2, WeaponHolds.Rifle)
			};
			weapon.DeployTime = data.Number( "m_flDeployDuration" );
			weapon.UsableByNpcs = weapon is Firearm or Knife;
			if ( data.ViewClips( library ).Variants.TryGetValue( "draw", out var draws ) )
				weapon.DrawWeights = draws.Weights;
			weapon.HoldGraph = Graph.Load( $"{Path}/hold.ag" );
			weapon.WorldModelPrefab = GameObject.GetPrefab( $"{Path}/world.prefab" );
			weapon.ViewModelPrefab = GameObject.GetPrefab( $"{Path}/view.prefab" );
			weapon.UsesAmmo = !data.Knife;
			weapon.UsesClips = data.Clip > 0;
			weapon.ClipMaxSize = data.Clip;
			weapon.StartingAmmo = data.Clip > 0 ? data.Reserve : Math.Min( data.Reserve, 1 );
			if ( weapon.UsesAmmo ) weapon.PrimaryAmmoType = GameResource.Load<BaseAmmoResource>( $"{Path}/reserve.ammo" );
		}
		return prefab = builder.Create();
	}

	Clip ClipFor( string action ) => Data.ViewClips( library ).TryGetValue( action, out var path ) ? Clip.Load( path ) : null;

	static float Marker( Clip clip, string name )
	{
		if ( clip is null ) return 0;
		var marker = WeaponGraph.Marker( clip, name );
		return marker.Data is null ? clip.Duration : marker.StartTime;
	}

	// Animated render bounds include the full range of motion. Frame the pickup pose instead.
	static void AddThumbnail( GameObject root, BBox bounds )
	{
		var size = bounds.Size;
		var rotation = size.z < size.y ? Rotation.From( 65, 250, 0 ) : Rotation.From( 12, 255, size.x > size.z ? 25 : -25 );
		var thumbnail = new GameObject( root, false, "Thumbnail" ) { NetworkMode = NetworkMode.Never, LocalRotation = rotation };
		var camera = thumbnail.AddComponent<ThumbnailCamera>();
		var half = bounds.Transform( new Transform( Vector3.Zero, rotation.Inverse ) ).Size * 0.5f;
		var distance = MathF.Max( half.y, half.z ) * (1 + camera.Padding) / MathF.Tan( camera.FieldOfView.DegreeToRadian() * 0.5f );
		thumbnail.LocalPosition = bounds.Center - rotation.Forward * (distance + half.x);
	}

	static void AddPhysics( GameObject root, Model model )
	{
		if ( model.Physics?.Parts.Count > 0 )
			root.AddComponent<ModelCollider>().Model = model;
		else
		{
			var box = root.AddComponent<BoxCollider>();
			box.Center = model.Bounds.Center;
			box.Scale = model.Bounds.Size;
		}
		root.AddComponent<Rigidbody>();
	}

	static string DisplayName( string name ) => name switch
	{
		"ak47" => "AK-47", "m4a1" => "M4A4", "m4a1_silencer" => "M4A1-S", "usp_silencer" => "USP-S",
		"galilar" => "Galil AR", "sg556" => "SG 553", "ssg08" => "SSG 08", "scar20" => "SCAR-20",
		"hkp2000" => "P2000", "glock" => "Glock-18", "elite" => "Dual Berettas", "fiveseven" => "Five-SeveN",
		"revolver" => "R8 Revolver", "deagle" => "Desert Eagle", "taser" => "Zeus x27", "cz75a" => "CZ75-Auto",
		"bizon" => "PP-Bizon", "mac10" => "MAC-10", "sawedoff" => "Sawed-Off", "ump45" => "UMP-45",
		"mp5sd" => "MP5-SD", "tec9" => "Tec-9", "mag7" => "MAG-7", "hegrenade" => "HE Grenade",
		"smokegrenade" => "Smoke Grenade", "decoy" => "Decoy Grenade", "incgrenade" => "Incendiary Grenade",
		"knife" => "Knife (CT)", "knife_t" => "Knife (T)", "knife_css" => "Classic Knife", "knife_tactical" => "Huntsman Knife",
		"knife_push" => "Shadow Daggers", "knife_outdoor" => "Nomad Knife", "knife_cord" => "Paracord Knife",
		"knife_canis" => "Survival Knife", "knife_gypsy_jackknife" => "Navaja Knife", "knife_widowmaker" => "Talon Knife",
		"knife_survival_bowie" => "Bowie Knife", "knife_m9_bayonet" => "M9 Bayonet", "knife_karambit" => "Karambit",
		_ when name.StartsWith( "knife_" ) => $"{char.ToUpperInvariant( name[6] )}{name[7..]} Knife",
		_ => name.ToUpperInvariant()
	};

	protected override void Shutdown() => PrefabBuilder.Destroy( prefab );
}
