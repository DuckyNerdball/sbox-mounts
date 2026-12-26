using Sandbox;
using Sandbox.Animation;
using Sandbox.Mounting;
using SourceEngine2.Base;
using SourceEngine2.Formats;
using System.Linq;
using System;
using System.Collections.Generic;
using KV = System.Collections.Generic.Dictionary<string, object>;

namespace SourceEngine2.CounterStrike2;

sealed class WeaponLibrary( Content content )
{
	internal Content Content => content;
	internal const string SoundBank = "soundevents/game_sounds_weapons.vsndevts";

	// The dedicated server needs the shot's audible range even though it never loads audio samples.
	internal readonly Lazy<Dictionary<string, KV>> Sounds = new( () => content.ReadSoundEvents( "game_sounds_weapons" ) );

	internal float HearingDistance( string name )
	{
		if ( string.IsNullOrEmpty( name ) || !Sounds.Value.TryGetValue( name, out var sound ) ) return 0;
		if ( sound.GetValueOrDefault( "use_distance_volume_mapping_curve" ) is true
			&& sound.GetValueOrDefault( "distance_volume_mapping_curve" ) is object[] { Length: > 0 } curve
			&& curve[^1] is object[] { Length: > 0 } last ) return Convert.ToSingle( last[0] );

		return Convert.ToSingle( sound.GetValueOrDefault( "volume_falloff_max" ) );
	}

	readonly Lazy<KV> definitions = new( () => CompiledResource.Read( content.ReadDependency( "scripts/weapons.vdata" ) ).ReadData() );

	internal WeaponData Find( string name ) => definitions.Value.GetValueOrDefault( $"weapon_{name}" ) is KV data
		&& data.ContainsKey( "m_szWorldModel" ) ? new WeaponData( name, data ) : null;

	internal KV Graph( string name, string model = "viewmodel" )
	{
		var bytes = content.ReadDependency( $"animation/graphs/{model}/{model}{name}.vnmgraph" );
		return bytes is null ? null : CompiledResource.Read( bytes ).ReadData();
	}

	// The gun is a secondary skeleton of the CS2 arms. Its masks live on the arms asset.
	readonly Lazy<Dictionary<(string Mask, string Rig), KV>> emptyMasks = new( () =>
	{
		var masks = new Dictionary<(string, string), KV>();
		var bytes = content.ReadDependency( "animation/skeletons/characters/viewmodel.vnmskel" );
		if ( bytes is null ) return masks;
		foreach ( var mask in CompiledResource.Read( bytes ).ReadData().Items( "m_maskDefinitions" ).OfType<KV>() )
		{
			var id = mask.GetValueOrDefault( "m_ID" ) as string;
			if ( id is not ("GunEmpty" or "GunEmptyEliteXtra") ) continue;
			foreach ( var list in mask.Items( "m_secondaryWeightLists" ).OfType<KV>() )
				if ( list.GetValueOrDefault( "m_skeletonName" ) is string rig ) masks[(id, rig)] = list;
		}
		return masks;
	} );

	internal KV EmptyMask( WeaponData weapon, bool both ) =>
		emptyMasks.Value.GetValueOrDefault( (both ? "GunEmptyEliteXtra" : "GunEmpty", weapon.Text( "m_szAnimSkeleton" )) );

	readonly Lazy<Dictionary<string, string>> worldClips = new( () =>
	{
		var bytes = content.ReadDependency( "animation/graphs/worldmodel/worldmodel.vnmgraph" );
		var clips = new Dictionary<string, string>();
		if ( bytes is not null )
			foreach ( var path in CompiledResource.Read( bytes ).ReadData().Items( "m_resources" ).OfType<string>() )
				if ( path.EndsWith( ".vnmclip" ) ) clips.TryAdd( System.IO.Path.GetFileNameWithoutExtension( path ), path );
		return clips;
	} );

	internal string WorldClip( string name ) => worldClips.Value.GetValueOrDefault( name );

	internal Clip WorldTrack( string file, bool secondary )
	{
		if ( content.Contains( file + "+non_additive.vnmclip_c" ) ) file += "+non_additive.vnmclip";
		var path = System.IO.Path.ChangeExtension( file, ".anim" );
		if ( content.FindDependency( path, ResourceType.AnimationClip ) is not { } uri
			|| Clip.Load( uri ) is not { IsError: false, IsAdditive: false } clip ) return null;
		if ( !secondary ) return clip;
		return content.FindDependency( $"{path}/secondary_0.anim", ResourceType.AnimationClip ) is { } track ? Clip.Load( track ) : null;
	}

	internal static WeaponSound Sound( string name ) => string.IsNullOrEmpty( name ) || Application.IsHeadless ? null
		: GameResource.Load<SoundEvent>( $"mount://cs2/{SoundBank}/{name}.sound" ) as WeaponSound;
}

sealed class WeaponData( string name, KV data )
{
	internal string Name => name;
	WeaponClips clips;
	internal WeaponClips ViewClips( WeaponLibrary library ) => clips ??= WeaponClips.Read( library, this );
	internal string Model => $"mount://cs2/{data["m_szWorldModel"]}";
	internal string WorldKey => Knife ? System.IO.Path.GetFileNameWithoutExtension( Text( "m_szAnimSkeleton" ) )["knife_".Length..]
		: Grenade && Name != "molotov" ? "grenade" : Name switch
		{
			"hkp2000" => "hkp", "m4a1_silencer" => "m4a1s", "m4a1" => "m4a4",
			"usp_silencer" => "usp", "ak47" => "ak", _ => Name
		};

	internal string WorldShot => Name switch
	{
		"elite" => "shoot_right1_elite", "cz75a" => "shoot_cz75", _ => $"shoot_{WorldKey}"
	};

	internal string Type => (string)data["m_WeaponType"];
	internal int Clip => Int( "m_iMaxClip1" );
	internal bool Grenade => Type == "WEAPONTYPE_GRENADE";
	internal bool ShowCrosshair => data.GetValueOrDefault( "m_bShowCrosshair" ) is not false;
	internal bool ReloadByShell => Flag( "m_bReloadsSingleShells" );
	internal bool Knife => Type == "WEAPONTYPE_KNIFE";
	// Equipment carry limits are server settings, separate from weapons.vdata.
	internal int Reserve => Clip > 0 ? Int( "m_nPrimaryReserveAmmoMax" ) : Name switch
	{
		"healthshot" => 4,
		"flashbang" => 2,
		_ => Knife ? 0 : 1
	};

	internal string Text( string key ) => data.GetValueOrDefault( key ) as string;
	internal bool Flag( string key ) => data.GetValueOrDefault( key ) is true;
	internal int Int( string key ) => Convert.ToInt32( data.GetValueOrDefault( key ) );

	// Fire-mode values are stored as either one number or a primary/alternate pair.
	internal float Number( string key, bool alternate = false )
	{
		var value = data.GetValueOrDefault( key );
		return Convert.ToSingle( value is object[] pair ? pair[alternate && pair.Length > 1 ? 1 : 0] : value );
	}

	internal string SoundName( string key ) => (data.GetValueOrDefault( "m_aShootSounds" ) as KV)?.GetValueOrDefault( $"WEAPON_SOUND_{key}" ) as string;
	internal SoundEvent Sound( string key ) => WeaponLibrary.Sound( SoundName( key ) );
}
