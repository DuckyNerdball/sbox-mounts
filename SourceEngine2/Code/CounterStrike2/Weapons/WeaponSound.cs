using Sandbox;
using Sandbox.Mounting;
using SourceEngine2.Base;
using SourceEngine2.Formats;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using KV = System.Collections.Generic.Dictionary<string, object>;

namespace SourceEngine2.CounterStrike2;

sealed class WeaponSoundBank( Content content, Lazy<Dictionary<string, KV>> events ) : ResourceLoader
{
	protected override object Load() => content.ReadDependency( WeaponLibrary.SoundBank );

	protected override ResourceLoader ResolveChild( string name, out ResourceType type )
	{
		type = ResourceType.GameResource;
		return name.EndsWith( ".sound", StringComparison.OrdinalIgnoreCase ) && events.Value.TryGetValue( name[..^6], out var sound )
			? new Event( content, events.Value, sound ) : null;
	}

	sealed class Event( Content content, Dictionary<string, KV> events, KV sound ) : SoundEventLoader( content, events, sound, null )
	{
		protected override SoundEvent CreateEvent( KV data )
		{
			// Child events play simultaneously. The files within each event are alternatives.
			var result = new WeaponSound
			{
				Doppler = data.GetValueOrDefault( "use_doppler" ) is true,
				OcclusionEnabled = Convert.ToSingle( data.GetValueOrDefault( "occlusion_intensity" ) ) > 0,
				RoomMix = Convert.ToSingle( data.GetValueOrDefault( "reverb_wet" ) ),
				InstanceLimit = Convert.ToInt32( data.GetValueOrDefault( "instance_limit" ) ),
				Envelope = ReadMappingCurve( data, "time_volume_mapping_curve" ),
				Release = ReadMappingCurve( data, "fadetime_volume_mapping_curve" ),
				Stereo = ReadMappingCurve( data, "distance_unfiltered_stereo_mapping_curve" ),
				StereoOverTime = ReadMappingCurve( data, "time_unfiltered_stereo_mapping_curve" ),
				Offset = data.Vector( "position_offset" ),
				Delay = Convert.ToSingle( data.GetValueOrDefault( "delay" ) ),
				BlockDuration = Convert.ToSingle( data.GetValueOrDefault( "block_duration" ) )
			};
			result.ReverbEnabled = result.RoomMix > 0;
			if ( data.GetValueOrDefault( "enable_child_events" ) is true )
				result.Layers = data.Items( "soundevent_01" ).OfType<string>().Select( WeaponLibrary.Sound ).Where( s => s is not null ).ToArray();
			return result;
		}
	}
}

sealed class WeaponSound : SoundEvent
{
	internal (Curve Curve, float Range)? Stereo { get; init; }
	internal (Curve Curve, float Duration)? StereoOverTime { get; init; }
	internal (Curve Curve, float Duration)? Envelope { get; init; }
	internal (Curve Curve, float Duration)? Release { get; init; }
	internal float RoomMix { get; init; }
	internal int InstanceLimit { get; init; }
	internal Vector3 Offset { get; init; }
	internal float Delay { get; init; }
	internal float BlockDuration { get; init; }
	internal WeaponSound[] Layers { get; set; } = [];

	internal readonly record struct Loop( SoundHandle Handle, float FadeTime )
	{
		internal void Stop() => Handle?.Stop( FadeTime );
	}

	internal Loop PlayLoop( GameObject source ) => new( Play( source.WorldPosition, source ), Release?.Duration ?? 0 );

	internal SoundHandle Play( Vector3 position, GameObject source = null, bool held = false, float travelTime = 0 )
	{
		foreach ( var layer in Layers ) layer.Play( position, source, held, travelTime );

		// CS2 offsets are relative to the player origin. Loose weapons and world effects already have an emitter.
		var offset = held ? Offset : Vector3.Zero;
		var origin = source.IsValid() ? source.WorldTransform.PointToWorld( offset ) : position;
		var delay = Delay + travelTime;
		var handle = delay > 0 ? PlayDelayed( origin, delay ) : Sound.Play( this, origin, Envelope?.Duration ?? 0 );
		if ( !handle.IsValid() ) return handle;
		handle.Reverb = RoomMix;
		if ( Envelope is { } envelope ) handle.Fadein = envelope.Curve;
		if ( Release is { } release ) handle.Fadeout = release.Curve;
		if ( source.IsValid() )
		{
			handle.Parent = source;
			handle.FollowParent = true;
			handle.LocalTransform = new Transform( offset );
		}

		UpdateStereo( handle, 0 );
		if ( Game.ActiveScene is { } scene && (Stereo.HasValue || StereoOverTime.HasValue || (InstanceLimit > 0 && source.IsValid())) )
			Active.GetValue( scene, static s => new Voices( s ) ).Add( this, handle, source );
		return handle;
	}

	// World effects have no weapon, and a shot can outlive its emitter.
	static readonly ConditionalWeakTable<Scene, Voices> Active = new();

	sealed class Voices
	{
		readonly List<(WeaponSound Sound, SoundHandle Handle, GameObject Emitter, TimeSince Started)> voices = [];

		public Voices( Scene scene )
		{
			scene.AddHook( GameObjectSystem.Stage.FinishUpdate, 0, Update, nameof( WeaponSound ), "Update weapon sound stereo" );
		}

		public void Add( WeaponSound sound, SoundHandle handle, GameObject source )
		{
			GameObject emitter = null;
			if ( sound.InstanceLimit > 0 && source.IsValid() )
			{
				// The viewmodel and world weapon share the same per-layer limit.
				emitter = source.GetComponent<WeaponModel>()?.Weapon?.GameObject ?? source;
				int count = 0;
				for ( int i = voices.Count - 1; i >= 0; i-- )
				{
					var voice = voices[i];
					if ( voice.Sound != sound || voice.Emitter != emitter || !voice.Handle.IsValid() || voice.Handle.Finished ) continue;
					if ( ++count < sound.InstanceLimit ) continue;
					voice.Handle.Stop();
					voices.RemoveAt( i );
				}
			}
			voices.Add( (sound, handle, emitter, 0) );
		}

		void Update()
		{
			for ( int i = voices.Count - 1; i >= 0; i-- )
			{
				var voice = voices[i];
				if ( !voice.Handle.IsValid() || voice.Handle.Finished )
					voices.RemoveAt( i );
				else
					voice.Sound.UpdateStereo( voice.Handle, voice.Started );
			}
		}
	}

	void UpdateStereo( SoundHandle handle, float elapsed )
	{
		if ( Stereo is null && StereoOverTime is null ) return;
		// csgo_mega combines the two unfiltered stereo curves by multiplying their complements.
		var spatial = 1f;
		if ( Stereo is { } distance )
			spatial -= distance.Curve.Evaluate( Sound.Listener.Position.Distance( handle.Position ) / distance.Range );
		if ( StereoOverTime is { } time )
			spatial *= 1 - time.Curve.Evaluate( elapsed / time.Duration );
		handle.SpacialBlend = spatial.Clamp( 0, 1 );
	}

	SoundHandle PlayDelayed( Vector3 position, float delay )
	{
		// Schedule the delay on the audio sampler so it survives the source being removed.
		var file = Sounds[Game.Random.Next( Sounds.Count )];
		var handle = Sound.PlayFile( file, Volume.GetValue(), Pitch.GetValue(), delay: delay, fadeInTime: Envelope?.Duration ?? 0 );
		if ( !handle.IsValid() ) return handle;
		handle.Position = position;
		handle.Distance = Distance;
		handle.MinDistance = MinDistance;
		handle.Falloff = Falloff;
		handle.FalloffMode = FalloffMode;
		handle.DopplerScale = Doppler ? 1 : 0;
		handle.ReverbEnabled = ReverbEnabled;
		handle.OcclusionEnabled = OcclusionEnabled;
		return handle;
	}
}
