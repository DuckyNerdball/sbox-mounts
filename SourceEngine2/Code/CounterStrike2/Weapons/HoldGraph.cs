using Sandbox;
using Sandbox.Animation;
using Sandbox.Mounting;
using System.Collections.Generic;
using Gesture = SourceEngine2.CounterStrike2.Weapon.Gesture;

namespace SourceEngine2.CounterStrike2;

// Both graphs consume the same gesture and crouch parameters. The human graph supplies
// locomotion and aim, while the model on hold_R plays the clip's secondary skeleton.
sealed class HoldGraph( WeaponLibrary library, WeaponData data, bool secondary ) : ResourceLoader
{
	// The world graphs use a duration scale for the return stroke, even on the dual knives.
	static float StrikeDuration( Gesture action, float original ) =>
		action is Gesture.LightMiss2 or Gesture.LightHit2 or Gesture.HeavyMissAlt ? 0.6f : original;

	protected override object Load()
	{
		var key = data.WorldKey;
		if ( library.WorldClip( $"idle_{key}" ) is not { } idleFile ) return null;
		var folder = idleFile[..(idleFile.LastIndexOf( '/' ) + 1)];
		var grenade = secondary && data.Grenade
			? Skeleton.Load( $"mount://cs2/{System.IO.Path.ChangeExtension( data.Text( "m_szAnimSkeleton" ), ".skel" )}" )
			: null;

		Clip WorldTrack( string file )
		{
			var clip = library.WorldTrack( file, secondary );
			if ( clip is null || grenade is not { IsError: false } || clip.Skeleton.Name == grenade.Name ) return clip;

			// Shared grenade actions have a static secondary track on the donor rig.
			// Keep the timing but use this grenade's own pin, ring and handle placement.
			var pose = new Transform[grenade.BoneCount];
			foreach ( var bone in grenade.Bones ) pose[bone.Index] = bone.LocalTransform;
			var rest = new ClipBuilder { Skeleton = grenade };
			rest.AddFrame( pose );
			if ( clip.Duration > 0 )
			{
				rest.FrameRate = 1f / clip.Duration;
				rest.AddFrame( pose );
			}
			return rest.Create();
		}

		var idle = WorldTrack( idleFile );
		var clips = data.ViewClips( library );
		var slots = clips.WorldSlots;
		// The graph can borrow a clip from another weapon or use a different filename.
		var drawPath = slots?.GetValueOrDefault( data.Knife ? "deploy" : "draw" ) ?? $"{folder}draw_{key}";
		var draw = WorldTrack( drawPath + ".vnmclip" );
		if ( draw is null || (!secondary && idle is null) ) return null;

		var retarget = secondary ? null : new HoldPose( draw.Skeleton );
		var builder = Graph.Builder.WithSkeleton( retarget?.Human ?? draw.Skeleton );
		var gesture = builder.FloatParameter( "holdtype_pose", 0, (int)Gesture.HoldGrenade );
		var duck = builder.FloatParameter( "duck", 0, 1 );
		var elapsed = data.Grenade ? builder.FloatParameter( "holdtype_attack" ) : null;
		var speed = data.Clip > 0 ? builder.FloatParameter( "speed_reload" ) : null;
		var shells = data.ReloadByShell && library.WorldTrack( $"{folder}reload_{key}.vnmclip", false ) is { } source
			? new WeaponGraph.ShellReload( builder, source ) : null;
		var machine = builder.StateMachine();
		var states = new List<WeaponGraph.ActionState>();
		GraphBuilder.Node Trigger( Gesture action ) => builder.Compare( gesture, GraphBuilder.FloatComparison.NearEqual, (float)action );
		Clip Track( string path )
		{
			var clip = WorldTrack( path + ".vnmclip" );
			return clip?.SkeletonName == draw.SkeletonName ? clip : null;
		}

		Clip Events( string path )
		{
			var clip = Clip.Load( $"{path}/secondary_0_with_events.anim" );
			return clip is { IsError: false } && clip.SkeletonName == draw.SkeletonName ? clip : null;
		}

		// Several knife states use the same full-body animation.
		var strikes = data.Knife && !secondary ? new Dictionary<Clip, Clip>() : null;
		Clip Convert( Clip clip, Gesture action )
		{
			if ( strikes is not null )
			{
				if ( !strikes.TryGetValue( clip, out var pose ) ) strikes[clip] = pose = retarget.Convert( clip );
				return pose;
			}
			if ( retarget is not null ) return retarget.Convert( clip );
			return !Application.IsHeadless && action != Gesture.None ? WithHandlingEvents( clip, action ) : clip;
		}

		GraphBuilder.Node Sample( Clip clip, GraphBuilder.Node trigger )
		{
			return trigger is null ? builder.Pose( clip, builder.Constant( 0f ) )
				: builder.Clip( clip, new() { Looping = false, SampleRootMotion = false, ResetTime = trigger } );
		}

		GraphBuilder.Node Pose( Clip clip, string crouch, GraphBuilder.Node trigger )
		{
			var node = Sample( clip, trigger );
			if ( crouch is null || Track( crouch ) is not { } low ) return node;
			// A blend space owns its playback clock and ignores repeated clip triggers.
			// Keep the action in charge of time, and follow it with the crouched pose.
			var layer = Sample( Convert( low, Gesture.None ), trigger );
			if ( trigger is null ) return builder.Blend( node, layer, duck );

			var pose = builder.Layers( node ).AddLayer( layer, new() { Weight = duck, Synchronized = true, IgnoreEvents = true } );
			// Static weapons carry the handling sounds. Crouching changes the player's pose,
			// but must not speed up the pin pull or knife swing on the held model.
			if ( clip.Duration == low.Duration || secondary && (data.Knife || data.Grenade) ) return pose;
			return builder.DurationScale( pose, builder.Remap( duck, new( 0, 1 ), new( clip.Duration, low.Duration ) ) );
		}

		// Most rigid guns omit a secondary idle. Their draw ends in the held pose.
		var rest = machine.AddState( idle is null ? builder.Pose( draw, builder.Constant( 1f ) ) : Pose( Convert( idle, Gesture.None ), $"{folder}idle_crouch_{key}", null ) );
		states.Add( new( rest, Trigger( Gesture.Cancel ), null ) );

		bool Add( Gesture action, string path, string crouch = null, Gesture alternate = Gesture.None )
		{
			var clip = action == Gesture.Draw ? draw : Track( path );
			var stationary = clip is null && secondary && data.Knife && !Application.IsHeadless;
			if ( stationary ) clip = WithHandlingEvents( draw, action, stationary: true );
			if ( clip is null ) return false;
			var trigger = Trigger( action );
			if ( alternate != Gesture.None ) trigger = builder.Or( trigger, Trigger( alternate ) );
			if ( action == Gesture.Reload && shells is not null )
			{
				var low = Track( crouch );
				if ( shells.Add( machine, rest, states, trigger, speed, Convert( clip, action ),
					low is null ? null : Convert( low, action ), duck ) ) return true;
			}
			// Rigid knives only need the held pose and the sound timeline.
			var quietPath = IsReload( action ) && !data.ReloadByShell ? clips.GetValueOrDefault( QuietReload( action ) ) : null;
			var track = stationary ? clip : Convert( clip, quietPath is null ? action : Gesture.None );
			var pose = stationary ? Sample( track, trigger ) : Pose( track, crouch, trigger );
			var duration = StrikeDuration( action, clip.Duration );
			if ( !secondary && duration != clip.Duration )
				pose = builder.DurationScale( pose, duration );
			if ( IsReload( action ) )
			{
				var silent = builder.Compare( speed, GraphBuilder.FloatComparison.LessThan, 1f );
				if ( clips.WorldBlends is { } blends && slots.GetValueOrDefault( "reload_silent" ) is { } silentPath && Track( silentPath ) is { } slow )
				{
					var quiet = Convert( slow, Gesture.None );
					var quietPose = Pose( quiet, slots.GetValueOrDefault( "reload_silent_crouch" ), trigger );
					pose = WeaponGraph.ReloadPose( builder, pose, quietPose, silent, blends );
				}
				else if ( quietPath is not null && Clip.Load( quietPath ) is { IsError: false } take )
				{
					// The CZ75 shares its world pose. Its two quiet takes have independent cue times.
					var quietPose = builder.DurationScale( Pose( track, crouch, trigger ), take.Duration );
					pose = WeaponGraph.ReloadPose( builder, pose, quietPose, silent, clips.Blends );
				}
				else pose = builder.SpeedScale( pose, speed );

				if ( secondary && !Application.IsHeadless && quietPath is not null
					&& clips.TryGetValue( ReloadName( action ), out var normalPath )
					&& Events( normalPath ) is { } normal && Events( quietPath ) is { } quietEvents )
					pose = WeaponGraph.WithReloadEvents( builder, pose, silent, clips.Blends, normal, quietEvents );
			}
			var state = machine.AddState( pose );
			states.Add( new( state, trigger, action == Gesture.PullPin ? null : rest ) );
			// Resume a grenade already in use without replaying earlier pin or lighter cues.
			if ( action == Gesture.PullPin )
			{
				machine.AddTransition( rest, state, Trigger( Gesture.HoldGrenade ), new GraphBuilder.TransitionSettings
				{
					Duration = 0,
					OffsetTimeInSeconds = true,
					TimeOffsetOverride = builder.Clamp( elapsed, 0, track.Duration )
				} );
			}
			return true;
		}

		Add( Gesture.Draw, null, slots?.GetValueOrDefault( data.Knife ? "deploy_ crouch" : "draw_ crouch" ) ?? $"{folder}draw_crouch_{key}" );
		if ( clips.Variants.ContainsKey( "draw" ) || clips.ContainsKey( "draw2" ) )
			Add( Gesture.Draw2, slots?.GetValueOrDefault( data.Knife ? "deploy1" : "draw1" ) ?? $"{folder}draw2_{key}",
				slots?.GetValueOrDefault( data.Knife ? "deploy_ crouch1" : "draw1_crouch" ) ?? $"{folder}draw2_crouch_{key}" );
		if ( data.Knife )
		{
			foreach ( var (action, strike) in WeaponClips.Strikes )
			{
				if ( !slots.TryGetValue( strike.World, out var path ) ) continue;
				Add( action, path, slots.GetValueOrDefault( strike.World + "_crouch" ) );
			}
		}
		else if ( data.Grenade )
		{
			const string common = "animation/anims/world/grenade/_default_grenade/";
			Add( Gesture.PullPin, $"{folder}pullpin_{key}", $"{folder}pullpin_crouch_{key}" );
			Add( Gesture.Throw, common + "throw_overhand_grenade", common + "crouch_throw_far_grenade" );
			Add( Gesture.Toss, common + "throw_underhand_grenade", common + "crouch_throw_near_grenade" );
		}
		else if ( key == "c4" ) Add( Gesture.Plant, folder + "planting", folder + "planting_crouch" );
		else
		{
			Add( Gesture.Shoot, folder + data.WorldShot, $"{folder}shoot_crouch_{key}" );
			if ( key == "elite" )
			{
				Add( Gesture.ShootLeft, folder + "shoot_left1_elite" );
				Add( Gesture.ShootLeftLast, folder + "shoot_leftlast_elite" );
				Add( Gesture.ShootRightLast, folder + "shoot_rightlast_elite" );
			}
			if ( key == "revolver" ) Add( Gesture.ShootAlt, folder + "shoot_alt_revolver" );
			// Empty and partial reloads can share a world pose but have distinct handling cues.
			var empty = clips.ContainsKey( "reload_empty" ) && Add( Gesture.ReloadEmpty,
				slots?.GetValueOrDefault( "reload_empty" ) ?? $"{folder}reload_empty_{key}",
				slots?.GetValueOrDefault( "reload_empty_crouch" ) ?? $"{folder}reload_empty_crouch_{key}" );
			Add( Gesture.Reload, slots?.GetValueOrDefault( "reload" ) ?? $"{folder}reload_{key}",
				slots?.GetValueOrDefault( "reload_crouch" ) ?? $"{folder}reload_crouch_{key}", empty ? Gesture.None : Gesture.ReloadEmpty );
			if ( clips.ContainsKey( "reload2" ) )
			{
				Add( Gesture.Reload2, $"{folder}reload2_{key}", $"{folder}reload2_crouch_{key}" );
				Add( Gesture.Reload2Empty, $"{folder}reload2_empty_{key}", $"{folder}reload2_empty_crouch_{key}" );
			}
			Add( Gesture.Attach, $"{folder}silencer_attach_{key}" );
			Add( Gesture.Detach, $"{folder}silencer_detach_{key}" );
		}

		WeaponGraph.Connect( machine, states, shells, data.Knife );
		GraphBuilder.Node result = machine;
		if ( !secondary )
			result = builder.TwoBoneIK( result, "hand_L", builder.BoneTarget( "hand_L_to_R_ikrule" ), new() { WorldSpace = false, BlendTime = 0 } );
		return builder.Create( result, Path );
	}

	static string QuietReload( Gesture action ) => action is Gesture.Reload2 or Gesture.Reload2Empty ? "reload2_silent" : "reload_silent";

	static string ReloadName( Gesture action ) => action switch
	{
		Gesture.Reload => "reload", Gesture.ReloadEmpty => "reload_empty",
		Gesture.Reload2 => "reload2", Gesture.Reload2Empty => "reload2_empty",
		_ => null
	};

	static bool IsReload( Gesture action ) => ReloadName( action ) is not null;

	// Handling sounds and magazine drops are authored on the first-person timeline.
	// Transfer them to the world action for players without a viewmodel.
	Clip WithHandlingEvents( Clip clip, Gesture action, bool stationary = false )
	{
		var name = ReloadName( action ) ?? action switch
		{
			Gesture.Draw => "draw", Gesture.Draw2 => "draw2",
			Gesture.Attach => "silencer_attach", Gesture.Detach => "silencer_detach",
			Gesture.Shoot when data.Name == "healthshot" => "inject",
			Gesture.Shoot => "shoot1", Gesture.ShootAlt => "shoot_alt1",
			Gesture.PullPin => "pullpin", Gesture.Throw => "throw_overhand", Gesture.Toss => "throw_underhand",
			Gesture.Plant => "plant",
			_ => WeaponClips.Strikes.GetValueOrDefault( action ).Name
		};
		var clips = data.ViewClips( library );
		var path = action == Gesture.Draw2 && clips.Variants.TryGetValue( "draw", out var draws )
			? draws.Paths[1] : name is null ? null : clips.GetValueOrDefault( name );
		if ( path is null || Clip.Load( path ) is not { Duration: > 0 } view ) return stationary ? null : clip;

		// The world clip only has one insert. Skip extra viewmodel inserts and align the outro.
		var shells = action == Gesture.Reload && data.ReloadByShell;
		var loop = shells ? WeaponGraph.Marker( view, "WPN_RELOAD_LOOP" ) : default;
		var outro = shells ? WeaponGraph.Marker( view, "WPN_RELOAD_OUTRO" ).StartTime : 0;
		var strike = data.Knife && action is not (Gesture.Draw or Gesture.Draw2);
		var rate = stationary ? 1 / view.Duration : (clip.FrameCount - 1) / StrikeDuration( action, clip.Duration );
		var frames = stationary ? 2 : clip.FrameCount;
		// The world hand can return to rest before the final blade withdrawal sound.
		if ( strike && !stationary ) frames = System.Math.Max( frames, (int)System.Math.Ceiling( view.Duration * rate ) + 1 );
		// Extra settle frames on the world reload don't delay the slide or magazine.
		var timeline = strike || data.Grenade || IsReload( action ) || action is Gesture.Attach or Gesture.Detach
			? (frames - 1) / rate : view.Duration;
		ClipBuilder builder = null;
		foreach ( var cue in view.GetEvents<Base.ClipEvent>() )
		{
			if ( cue.Data.Name != "CNmSoundEvent" && !WeaponModel.IsMagazineDrop( cue.Data ) ) continue;
			builder ??= new ClipBuilder { Skeleton = clip.Skeleton, FrameRate = rate };
			var time = cue.StartTime / timeline;
			if ( shells )
			{
				if ( cue.StartTime >= loop.StartTime + loop.Duration && cue.StartTime < outro ) continue;
				time = cue.StartTime < outro ? cue.StartTime / clip.Duration : 1 - (view.Duration - cue.StartTime) / clip.Duration;
			}
			builder.AddEvent( time.Clamp( 0, 1 ), cue.Data );
		}
		if ( builder is null ) return stationary ? null : clip;

		var frame = new Transform[clip.Skeleton.BoneCount];
		for ( int i = 0; i < frames; i++ )
		{
			var time = stationary ? 1f : System.Math.Min( (float)i / (clip.FrameCount - 1), 1f );
			foreach ( var bone in clip.Skeleton.Bones ) frame[bone.Index] = clip.GetLocalTransform( time, bone.Index );
			builder.AddFrame( frame );
		}
		return builder.Create();
	}
}
