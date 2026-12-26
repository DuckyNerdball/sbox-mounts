using Sandbox;
using Sandbox.Mounting;
using SourceEngine2.Base;
using SourceEngine2.Formats;
using System;
using System.Collections.Generic;
using System.Linq;

namespace SourceEngine2.CounterStrike2;

sealed partial class GameMount
{
	// CS2 positions its sky camera relative to the world origin, even when the reference is offset.
	protected override Vector3 SkyboxOrigin( MapLoader.ObjectEntry reference ) => Vector3.Zero;

	protected override bool ClampToWhite => true;

	internal override Dictionary<string, List<SoundscapeLoader.Loop>> ReadSoundscapes( Content content, string map )
	{
		var result = new Dictionary<string, List<SoundscapeLoader.Loop>>( StringComparer.OrdinalIgnoreCase );
		var bank = map[(map.IndexOf( '_' ) + 1)..];
		var events = content.ReadSoundEvents( $"ambience/game_sounds_{bank}" );
		foreach ( var (name, zone) in events )
		{
			if ( zone.GetValueOrDefault( "enable_child_events" ) is not true || zone.GetValueOrDefault( "set_child_position" ) is not false ) continue;
			var loops = new List<SoundscapeLoader.Loop>();
			foreach ( var child in zone.Items( "soundevent_01" ).OfType<string>() )
			{
				// Only import continuous ambient beds. Positional emitters and retriggered
				// one-shots don't belong in the listener's loop mix.
				if ( !events.TryGetValue( child, out var track ) || track.ContainsKey( "position" )
					|| track.GetValueOrDefault( "enable_retrigger" ) is true
					|| track.Items( "vsnd_files_track_01" ) is not [string file] || file == "sounds/common/null.vsnd" ) continue;
				var volume = Convert.ToSingle( track.GetValueOrDefault( "volume" ) ?? 1f );
				if ( volume > 0 && content.FindDependency( file, ResourceType.Sound ) is { } path )
					loops.Add( new( path, volume ) );
			}
			if ( loops.Count > 0 ) result.Add( name, loops );
		}
		return result;
	}

	internal override ResourceLoader CreateMapData( Content content, string path ) =>
		path.EndsWith( "/baked_bomb_damage.vdata", StringComparison.OrdinalIgnoreCase ) ? new BombDamageLoader( content, path ) : null;

	protected override void ConfigureEnvironment( GameObject world, IReadOnlyList<MapLoader.ObjectEntry> entities, string path )
	{
		foreach ( var entity in entities )
		{
			if ( entity.TypeName != "func_bomb_target" || entity.GetValue<bool>( "startdisabled" ) ) continue;
			if ( entity.GetResource<Model>( "model" ) is not { IsError: false, Physics: not null } model ) continue;

			var site = new GameObject( world, true, "Bomb site" ) { LocalTransform = entity.Transform };
			var trigger = site.AddComponent<ModelCollider>();
			trigger.Model = model;
			trigger.IsTrigger = true;
			var target = site.AddComponent<BombSite>();
			target.DamagePath = $"{path}/baked_bomb_damage.vdata";
			target.IsSiteB = entity.GetValue<int>( "bomb_site_designation" ) == 1;
		}
	}

	protected override string ResolveMapEntity( string name ) => name switch
	{
		"info_player_counterterrorist" or "info_player_terrorist" => "info_player_start",
		"prop_physics_multiplayer" => "prop_physics",
		_ => name
	};
}
