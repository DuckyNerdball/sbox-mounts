using SourceEngine2.Formats;
using System;
using System.Collections.Generic;
using System.Linq;
using Gesture = SourceEngine2.CounterStrike2.Weapon.Gesture;
using KV = System.Collections.Generic.Dictionary<string, object>;

namespace SourceEngine2.CounterStrike2;

// Resolve graph clip slots and selector weights once, when the weapon loads.
sealed class WeaponClips : Dictionary<string, string>
{
	internal static string Variation( WeaponData data )
	{
		var rig = System.IO.Path.GetFileNameWithoutExtension( data.Text( "m_szAnimSkeleton" ) );
		if ( data.Knife )
			return rig switch
			{
				"knife_butterfly" or "knife_karambit" or "knife_talon" => $"_{rig}",
				"knife_navaja" => "_knife.vnmgraph+navajo",
				_ => $"_knife.vnmgraph+{rig["knife_".Length..]}"
			};

		if ( data.Grenade )
			return "_grenade.vnmgraph+" + rig.Replace( "grenade", "" ).Replace( "flashbang", "flash" );

		return rig switch
		{
			"c4" or "healthshot" => "",
			"elite" => "_gun_elites",
			"revolver" => "_gun_revolver",
			"cz75a" => "_gun_cz75",
			"m4a1_silencer" => "_gun.vnmgraph+m4a1s",
			"usp_silencer" => "_gun.vnmgraph+usp",
			"glock18" => "_gun.vnmgraph+glock",
			"fiveseven" => "_gun.vnmgraph+five_seven",
			_ => $"_gun.vnmgraph+{rig}"
		};
	}

	static readonly string[] Actions =
	[
		"lookat01", "bullet_hide", "reload2_silent", "reload_silent", "reload2_empty", "reload2",
		"ironsight_fidget", "idle_from_activity", "idle_slide_back", "idle_leftempty", "idle_leftrightempty", "idle", "idle1",
		"draw", "draw2", "reload_empty", "reload", "shoot1", "shoot_empty", "ironsight_shoot", "silencer_attach", "silencer_detach",
		"shoot_left1", "shoot_right1", "shoot_leftlast", "shoot_rightlast", "prepare_shoot", "shoot_alt1", "dryfire",
		"pullpin", "throwcharge_high", "throwcharge_mid", "throwcharge_low", "throw_overhand", "throw_underhand", "inject", "plant"
	];

	internal WeaponBlends Blends { get; } = new();

	internal Dictionary<string, (string[] Paths, int[] Weights)> Variants { get; } = new();

	// Follow the graph's option slots: e.g. the AK has inspect 01 and 03, with an unused third slot.
	internal void ReadVariants( KV graph )
	{
		var nodes = graph.Items( "m_nodes" );
		var inputs = graph.Items( "m_controlParameterIDs" );
		var resources = graph.Items( "m_resources" );
		var names = graph.Items( "m_nodePaths" );
		for ( int n = 0; n < nodes.Length; ++n )
		{
			if ( nodes[n] is not KV node || node.GetValueOrDefault( "m_parameterNodeIdx" ) is not { } parameter ) continue;
			var index = Convert.ToInt32( parameter );
			if ( (uint)index >= inputs.Length ) continue;
			var action = inputs[index] switch
			{
				"deploy_variation" => "draw", "idle_variation" => "idle", "inspect_variation" => "lookat01", _ => null
			};
			if ( action is null || !TryGetValue( action, out var first ) ) continue;
			if ( action == "lookat01" && n < names.Length && names[n] is string name )
			{
				if ( name.Contains( "/Draw/" ) ) action = WeaponBlends.InspectDraw;
				else if ( name.Contains( "/Transition Fix/" ) ) action = WeaponBlends.InspectFix;
				else if ( name.Contains( "/Transition Fix cancel/" ) ) continue;
			}
			if ( Variants.ContainsKey( action ) ) continue;
			var options = node.Items( "m_optionNodeIndices" );
			var weights = node.Items( "m_optionWeights" );
			var paths = new List<string>();
			var odds = new List<int>();
			for ( int i = 0; i < options.Length; i++ )
			{
				var option = Convert.ToInt32( options[i] );
				if ( (uint)option >= nodes.Length || nodes[option] is not KV child || child.GetValueOrDefault( "m_nDataSlotIdx" ) is not { } value ) continue;
				var slot = Convert.ToInt32( value );
				if ( (uint)slot >= resources.Length || resources[slot] is not string path || !path.EndsWith( ".vnmclip" ) ) continue;
				paths.Add( Uri( path ) );
				odds.Add( i < weights.Length ? Convert.ToInt32( weights[i] ) : 1 );
			}
			if ( action is WeaponBlends.InspectDraw or WeaponBlends.InspectFix )
			{
				if ( paths.Count == 0 || (Variants.TryGetValue( "lookat01", out var normal )
					&& paths.SequenceEqual( normal.Paths ) && odds.SequenceEqual( normal.Weights )) ) continue;
			}
			else if ( paths.Count <= 1 || paths[0] != first ) continue;
			Variants[action] = (paths.ToArray(), odds.ToArray());
		}
	}

	// Knife nodes can share clips between attacks and even between skeletons.
	// Follow their slots in each graph instead of constructing paths from the weapon name.
	internal static readonly Dictionary<Gesture, (string Name, string View, string World)> Strikes = new()
	{
		[Gesture.LightMiss1] = ("light_miss1", "LightMiss1", "LightMissA"),
		[Gesture.LightMiss2] = ("light_miss2", "LightMiss2", "LightMissB"),
		[Gesture.LightHit1] = ("light_hit1", "LightHit1", "LightHitA"),
		[Gesture.LightHit2] = ("light_hit2", "LightHit2", "LightHitB"),
		[Gesture.LightBackstab] = ("light_backstab", "LightBackstab", "LightBackstab"),
		[Gesture.LightBackstab2] = ("light_backstab2", "LightBackstab2", "LightBackstab"),
		[Gesture.HeavyMiss] = ("heavy_miss1", "HeavyMiss0", "HeavyMissA"),
		[Gesture.HeavyMissAlt] = ("heavy_miss1", "HeavyMiss0", "HeavyMissB"),
		[Gesture.HeavyHit] = ("heavy_hit1", "HeavyHit1", "HeavyHitA"),
		[Gesture.HeavyBackstab] = ("heavy_backstab", "HeavyBackstab", "HeavyBackstabA")
	};

	internal Dictionary<string, string> WorldSlots { get; private set; }
	internal WeaponBlends WorldBlends { get; private set; }

	static Dictionary<string, string> ClipSlots( KV graph, string group )
	{
		var nodes = graph.Items( "m_nodes" );
		var paths = graph.Items( "m_nodePaths" );
		var resources = graph.Items( "m_resources" );
		var slots = new Dictionary<string, string>();
		for ( int i = 0; i < nodes.Length && i < paths.Length; i++ )
		{
			if ( nodes[i] is not KV node || node.GetValueOrDefault( "m_nDataSlotIdx" ) is not { } index
				|| paths[i] is not string path || !path.Contains( group ) ) continue;
			var slot = Convert.ToInt32( index );
			if ( (uint)slot >= resources.Length || resources[slot] is not string clip || !clip.EndsWith( ".vnmclip" ) ) continue;
			var name = path[(path.LastIndexOf( '/' ) + 1)..];
			if ( path.Contains( "/Crouch/" ) ) name += "_crouch";
			slots.TryAdd( name, clip[..^".vnmclip".Length] );
		}
		return slots;
	}

	static string Uri( string path ) => $"mount://cs2/{System.IO.Path.ChangeExtension( path, ".anim" )}";

	internal static WeaponClips Read( WeaponLibrary library, WeaponData data )
	{
		var result = new WeaponClips();
		var variation = Variation( data );
		var graph = library.Graph( variation );
		foreach ( var resource in graph.Items( "m_resources" ).OfType<string>() )
		{
			const string prefix = "animation/graphs/viewmodel/viewmodel";
			if ( resource.StartsWith( prefix + "_inspects." ) && (variation != "" || data.Name == "c4") )
			{
				var inspect = library.Graph( resource[prefix.Length..^".vnmgraph".Length] );
				foreach ( var path in inspect.Items( "m_resources" ).OfType<string>() )
					if ( !path.Contains( "_draw_" ) && !path.Contains( "_transfix" ) ) Add( path );
				result.ReadVariants( inspect );
				result.Blends.Read( inspect, "Inspect" );
			}
			else if ( variation != "" || resource.EndsWith( $"_{data.Name}.vnmclip" ) ) Add( resource );
		}
		// Other guns share the graph and have a placeholder M249 settle clip in this slot.
		var belt = result.ContainsKey( "bullet_hide" );
		if ( !belt ) result.Remove( "idle_from_activity" );
		result.ReadVariants( graph );
		result.Blends.Read( graph, variation != "" ? "actions" : data.Name == "c4" ? "WPN/Equipment/SM/C4/SM" : "WPN/Equipment/SM/HealthShot/SM", belt );
		if ( data.Knife )
		{
			const string group = "/KnifeSlashOptions";
			var view = ClipSlots( graph, group );
			foreach ( var strike in Strikes.Values )
				if ( view.TryGetValue( strike.View, out var clip ) ) result[strike.Name] = $"mount://cs2/{clip}.anim";

			var key = data.WorldKey == "navaja" ? "navajo" : data.WorldKey;
			result.WorldSlots = ClipSlots( library.Graph( $"_knife.vnmgraph+{key}", "worldmodel" ), "SM/" );
		}
		else if ( variation.StartsWith( "_gun" ) )
		{
			var world = library.Graph( variation switch
			{
				"_gun_elites" => "_gun.vnmgraph+elites",
				"_gun_revolver" => "_gun.vnmgraph+revolver",
				_ => variation
			}, "worldmodel" );
			result.WorldSlots = ClipSlots( world, "SM/" );
			if ( !data.ReloadByShell && result.ContainsKey( "reload_silent" ) && result.WorldSlots.ContainsKey( "reload" ) )
			{
				result.WorldBlends = new WeaponBlends();
				result.WorldBlends.Read( world, "SM/Reload/SM" );
			}
		}
		// A spare front magazine has its own draw after the first reload.
		if ( !result.ContainsKey( "reload2" ) ) result.Remove( "draw2" );
		return result;

		void Add( string path )
		{
			if ( !path.EndsWith( ".vnmclip" ) ) return;
			var name = System.IO.Path.GetFileNameWithoutExtension( path );
			foreach ( var action in Actions )
			{
				if ( name.Length <= action.Length || name[action.Length] != '_' || !name.StartsWith( action, StringComparison.Ordinal ) ) continue;
				result.TryAdd( action switch { "idle1" => "idle", "ironsight_fidget" => "idle_ironsight", _ => action }, Uri( path ) );
				return;
			}
		}
	}
}
