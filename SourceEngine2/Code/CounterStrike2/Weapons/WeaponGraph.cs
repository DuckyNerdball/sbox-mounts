using Sandbox;
using Sandbox.Animation;
using Sandbox.Mounting;
using SourceEngine2.Formats;
using System;
using System.Collections.Generic;
using System.Linq;
using KV = System.Collections.Generic.Dictionary<string, object>;
using Machine = Sandbox.Animation.GraphBuilder.StateMachineBuilder;

namespace SourceEngine2.CounterStrike2;

// Each first-person clip has a secondary track relative to the "wpn" bone on the arms.
sealed partial class WeaponGraph( WeaponLibrary library, WeaponData data, bool secondary ) : ResourceLoader
{
	internal readonly record struct ActionState( Machine.State State, GraphBuilder.Node Trigger, Machine.State Return, string Name = null );

	internal static ClipEvent<Base.ClipEvent> Marker( Clip clip, string name )
	{
		foreach ( var ev in clip.GetEvents<Base.ClipEvent>() )
			if ( ev.Data.Fields.TryGetValue( "m_ID", out var id ) && id.ToString() == name ) return ev;
		return default;
	}

	// Compose the grip in model space before the viewmodel lens scales camera Y and Z.
	// Parenting a rotated gun to a stretched bone would stretch it along its own axes.
	static Clip ViewTrack( Clip hands, Clip weapon, Clip overlay = null, KV mask = null )
	{
		var grip = hands.Skeleton.Bones.First( b => b.Name == "wpn" );
		var clip = new ClipBuilder { Skeleton = weapon.Skeleton };
		var count = Math.Max( hands.FrameCount, weapon.FrameCount );
		if ( count > 1 ) clip.FrameRate = (count - 1) / hands.Duration;
		var frame = new Transform[weapon.Skeleton.BoneCount];
		var bones = mask.Items( "m_boneIDs" );
		var weights = mask.Items( "m_weights" );
		for ( int i = 0; i < count; ++i )
		{
			var cycle = (float)i / Math.Max( 1, count - 1 );
			var pose = hands.GetLocalTransform( cycle, grip.Index );
			for ( var parent = grip.ParentIndex; parent >= 0; parent = hands.Skeleton.Bones[parent].ParentIndex )
				pose = hands.GetLocalTransform( cycle, parent ).ToWorld( pose );
			foreach ( var bone in weapon.Skeleton.Bones )
			{
				var local = weapon.GetLocalTransform( cycle, bone.Index );
				var index = overlay is null ? -1 : Array.IndexOf( bones, bone.Name );
				if ( (uint)index < weights.Length )
					local = Transform.Lerp( local, overlay.GetLocalTransform( 0, bone.Index ), Convert.ToSingle( weights[index] ), true );
				frame[bone.Index] = bone.ParentIndex < 0 ? pose.ToWorld( local ) : local;
			}
			clip.AddFrame( frame );
		}
		if ( hands.SyncEventCount > 1 )
		{
			foreach ( var cue in hands.GetEvents<Base.ClipEvent>() )
				if ( cue.Data.SyncId is { } id ) clip.AddSyncEvent( cue.StartTime / hands.Duration, id );
		}
		return clip.Create();
	}

	protected override object Load()
	{
		var clips = data.ViewClips( library );
		var tracks = secondary ? new Dictionary<string, (Clip Source, Clip Pose)>() : null;

		Clip LoadClip( string uri )
		{
			if ( !secondary ) return Clip.Load( uri );
			if ( tracks.TryGetValue( uri, out var track ) ) return track.Pose;
			var weapon = Clip.Load( $"{uri}/secondary_0.anim" );
			if ( weapon is not { IsError: false } || weapon.IsAdditive ) return weapon;
			var pose = ViewTrack( Clip.Load( uri ), weapon );
			tracks.Add( uri, (weapon, pose) );
			return pose;
		}

		if ( !clips.TryGetValue( "idle", out var uri ) || LoadClip( uri ) is not { IsError: false } idle ) return null;

		var builder = Graph.Builder.WithSkeleton( idle.Skeleton );

		// The pose owns playback so a non-looping clip holds its last frame. On sync tracks
		// with a nonzero start, the event layer can wrap to its first marker at the end.
		GraphBuilder.Node eventsOnly = null;
		GraphBuilder.Node Play( string path, Clip pose, GraphBuilder.ClipSettings settings )
		{
			var node = builder.Clip( pose, settings );
			if ( !secondary || !tracks.TryGetValue( path, out var track ) ) return node;
			eventsOnly ??= builder.BoneMask( 0f );
			return builder.Layers( node ).AddLayer( builder.Clip( track.Source, settings ), new() { Synchronized = true, BoneMask = eventsOnly } );
		}

		var triggers = clips.Keys.Where( key => key != "bullet_hide" && !key.StartsWith( "throwcharge_" ) && !key.StartsWith( "idle_" ) && !key.EndsWith( "_silent" ) ).ToDictionary( key => key, key => builder.BoolParameter( key ) );
		Clip Optional( string name ) => clips.TryGetValue( name, out var path ) && LoadClip( path ) is { IsError: false } clip ? clip : null;
		var aimed = Optional( "idle_ironsight" );
		var settle = Optional( "idle_from_activity" );
		var belt = secondary ? Optional( "bullet_hide" ) : null;
		// Empty poses only change the masked moving parts. Preserve the normal idle grip and clock.
		Clip EmptyPose( string name )
		{
			if ( !clips.TryGetValue( name, out var path ) || library.EmptyMask( data, name == "idle_leftrightempty" ) is not { } mask ) return null;
			if ( Clip.Load( $"{path}/secondary_0.anim" ) is not { IsError: false } pose ) return null;
			return ViewTrack( Clip.Load( uri ), tracks[uri].Source, pose, mask );
		}

		var empty = secondary ? EmptyPose( "idle_slide_back" ) ?? EmptyPose( "idle_leftrightempty" ) : null;
		var cylinder = secondary && data.Flag( "m_bIsRevolver" );
		var ammo = belt is not null || empty is not null || cylinder ? builder.FloatParameter( "weapon_ammo" ) : null;
		var silent = clips.ContainsKey( "reload" ) ? builder.BoolParameter( "silent_reload" ) : null;
		var shells = data.ReloadByShell && clips.TryGetValue( "reload", out var reload ) && Clip.Load( reload ) is { } source
			? new ShellReload( builder, source ) : null;
		var variation = clips.Variants.Count > 0 ? builder.FloatParameter( "variation" ) : null;
		var idleVariation = clips.Variants.ContainsKey( "idle" ) ? builder.FloatParameter( "idle_variation" ) : null;
		var inspecting = triggers.ContainsKey( "lookat01" ) ? builder.BoolParameter( "inspect_held" ) : null;
		var aim = aimed is not null ? builder.FloatParameter( "weapon_ironsight_amount" ) : null;
		var strength = data.Grenade ? builder.FloatParameter( "attack_throw_strength", 0, 1 ) : null;
		// A hard cut still evaluates the outgoing state. Stop its clock on the shot
		// so the last frame can't play a handling cue on top of the attack.
		var attacks = triggers.Where( x => WeaponBlends.State( x.Key ) is "Attack" or "Charge" ).Select( x => x.Value ).ToArray();
		var firing = attacks.Length == 0 ? null : builder.Or( attacks );
		var handling = firing is null ? null : builder.Switch( firing, 0f, 1f );
		var speed = silent is null ? null : builder.FloatSelector( [(firing, 0f), (silent, Firearm.SilentSpeed)], 1f, 0 );
		var quietWeight = shells is null ? null : builder.FloatSelector( [(silent, 1f)], 0, 0.1f );
		var machine = builder.StateMachine();

		GraphBuilder.Node Variants( string action, GraphBuilder.Node pose, GraphBuilder.Node trigger )
		{
			if ( !clips.Variants.TryGetValue( action, out var choices ) ) return pose;
			var options = new List<GraphBuilder.Node> { pose };
			foreach ( var path in choices.Paths.Skip( 1 ) )
			{
				if ( LoadClip( path ) is not { IsError: false } option ) return pose;
				options.Add( Play( path, option, new() { Looping = action == "idle", SampleRootMotion = false, ResetTime = trigger } ) );
			}
			var selection = action == "idle" ? idleVariation : variation;
			return builder.ParameterizedSelector( selection, options, new() { Weights = choices.Weights, HasWeights = true } );
		}

		GraphBuilder.Node Pose( Clip clip ) => builder.Pose( clip, builder.Constant( 0f ) );
		// The slide pose must run on the same clock as the arms, including the Glock's two-frame idle.
		GraphBuilder.Node Idle( Clip clip ) => idle.FrameCount == 1 ? Pose( clip ) : builder.Clip( clip, new() { SampleRootMotion = false } );
		var standing = Idle( idle );
		if ( idleVariation is not null ) standing = IdleLoop( builder, standing, Variants( "idle", Idle( idle ), null ), clips.Blends );
		if ( aimed is not null ) standing = builder.Blend( standing, Pose( aimed ), aim );
		if ( empty is not null )
		{
			// The last two rounds in the Dual Berettas lock the slides independently.
			var poses = builder.BlendSpace( ammo ).Add( 0, Idle( empty ) );
			var left = EmptyPose( "idle_leftempty" );
			if ( left is not null ) poses.Add( 1, Idle( left ) );
			standing = poses.Add( left is null ? 1 : 2, standing );
		}

		// Drive the settle layer from accepted changes of state. A blocked inspect never enters the layer.
		string[] activity = settle is null ? null : ["WPN_ACTIVITY"];
		var rest = machine.AddState( standing, entryEvents: settle is null ? null : ["WPN_STATE_IDLE"] );
		var states = new List<ActionState>();
		Machine.State repeat = null;
		foreach ( var (action, path) in clips )
		{
			if ( action == "idle" || !triggers.TryGetValue( action, out var trigger ) || LoadClip( path ) is not { IsError: false } clip ) continue;
			if ( action == "lookat01" )
			{
				states.Add( new( InspectPose( action, path, clip ), trigger, rest, "Inspect" ) );
				repeat = InspectPose( action, path, clip );
				states.Add( new( repeat, null, rest, "Inspect" ) );
				continue;
			}
			var settings = new GraphBuilder.ClipSettings { Looping = false, ResetTime = trigger, SampleRootMotion = false };
			var pose = action.StartsWith( "draw" ) || belt is not null ? Play( path, clip, settings ) : builder.Clip( clip, settings );
			if ( action.StartsWith( "reload" ) )
			{
				var name = action is "reload2" or "reload2_empty" ? "reload2_silent" : "reload_silent";
				var quiet = Optional( name );
				if ( quiet is null ) pose = builder.SpeedScale( pose, speed );
				else
				{
					var slow = builder.Clip( quiet, new() { Looping = false, SampleRootMotion = false } );
					pose = ReloadPose( builder, pose, slow, silent, clips.Blends );
					if ( !secondary && !data.ReloadByShell )
						pose = WithReloadEvents( builder, pose, silent, clips.Blends, clip, quiet );
					pose = builder.SpeedScale( pose, handling );
				}
				if ( action == "reload" && shells?.Add( machine, rest, states, trigger, speed, clip,
					opening: pose, quiet: quiet, weight: quietWeight ) == true ) continue;
			}
			// The revolver cocks over the first frame of its primary attack until released or fired.
			var charging = action == "prepare_shoot";
			if ( charging )
			{
				var start = builder.Pose( LoadClip( clips["shoot1"] ), builder.Constant( 0f ) );
				pose = builder.Layers( start ).AddLayer( pose, new() { BlendMode = GraphBuilder.LayerBlendMode.Additive } );
			}
			pose = Variants( action, pose, trigger );
			if ( handling is not null && action is "draw" or "draw2" ) pose = builder.SpeedScale( pose, handling );
			var state = machine.AddState( pose, entryEvents: action is "draw" or "reload" ? activity : null );
			if ( action == "pullpin" && Optional( "throwcharge_low" ) is { } low && Optional( "throwcharge_mid" ) is { } mid && Optional( "throwcharge_high" ) is { } high )
			{
				var ready = machine.AddState( builder.BlendSpace( strength ).Add( 0, Pose( low ) ).Add( 0.5f, Pose( mid ) ).Add( 1, Pose( high ) ) );
				states.Add( new( state, trigger, ready, "Charge" ) );
				states.Add( new( ready, null, null, "ReadyToThrow" ) );
				continue;
			}
			states.Add( new( state, trigger, charging ? null : rest, WeaponBlends.State( action ) ) );
		}

		Machine.State InspectPose( string key, string path, Clip clip )
		{
			var pose = Variants( key, Play( path, clip, new() { Looping = false, SampleRootMotion = false } ), null );
			return machine.AddState( handling is null ? pose : builder.SpeedScale( pose, handling ), entryEvents: activity );
		}

		var inspect = states.Find( x => x.Name == "Inspect" );
		if ( inspect.Trigger is not null )
		{
			for ( int i = 0; i < states.Count; ++i )
				if ( states[i].Name == "Deploying" ) InspectDuringDraw( states[i].State );
		}

		// Each draw variation has its own windows. Both rigs follow the same clip markers.
		void InspectDuringDraw( Machine.State draw )
		{
			GraphBuilder.Node Active( string id ) => builder.IdEventCondition( [id], settings: new() { SourceState = draw } );
			var allowed = builder.And( inspect.Trigger, builder.Not( Active( "WPN_BLOCK_INSPECT" ) ) );

			Add( WeaponBlends.InspectDraw );
			Add( WeaponBlends.InspectFix );
			Add( null );

			void Add( string marker )
			{
				var blend = clips.Blends.Between( "Deploying", "Inspect" );
				if ( marker is not null && !clips.Blends.TryInspect( marker, out blend ) ) return;
				var target = inspect.State;
				if ( marker is not null && clips.Variants.TryGetValue( marker, out var choices ) && LoadClip( choices.Paths[0] ) is { IsError: false } special )
				{
					target = InspectPose( marker, choices.Paths[0], special );
					states.Add( new( target, null, rest, "Inspect" ) );
				}
				var condition = marker is null ? allowed : builder.And( allowed, Active( marker ) );
				machine.AddTransition( draw, target, condition, new GraphBuilder.TransitionSettings { Duration = blend.Duration, BlendEasing = blend.Easing } );
			}
		}

		// Firing can cancel a reload in the same tick. Prefer the action over returning to idle.
		states.Add( new( rest, triggers["idle"], null, "Idle" ) );
		Connect( machine, states, shells, data.Knife, clips.Blends );

		if ( repeat is not null ) RepeatInspect( builder, machine, states, inspect, repeat, inspecting, clips.Blends.Between( "inspect0", "inspect1" ) );

		GraphBuilder.Node result = machine;
		if ( settle is { IsAdditive: true } )
		{
			var layer = SettleLayer( builder, settle, firing, clips.Blends );
			result = builder.Layers( result ).AddLayer( layer, new() { BlendMode = GraphBuilder.LayerBlendMode.Additive } );
		}

		// The belt pose samples the remaining round count as a frame index. The last frame shows the full belt.
		if ( belt is { IsAdditive: true } )
		{
			var pose = builder.Pose( belt, new GraphBuilder.PoseSettings { Time = ammo, RemapRangeEnd = belt.FrameCount - 1 } );
			var show = builder.IdEventCondition( ["WPN_SHOW_BULLETS"] );
			var weight = builder.FloatSelector( [(show, 0f)], 1f, clips.Blends.BeltFade );
			result = builder.Layers( result ).AddLayer( pose, new() { BlendMode = GraphBuilder.LayerBlendMode.Additive, Weight = weight } );
		}
		else if ( cylinder && Cylinder( builder, ammo ) is { } chambers )
			result = builder.Layers( result ).AddLayer( chambers, new() { BlendMode = GraphBuilder.LayerBlendMode.Additive } );
		return builder.Create( result, Path );
	}

	static GraphBuilder.Node IdleLoop( GraphBuilder builder, GraphBuilder.Node idle, GraphBuilder.Node variation, WeaponBlends blends )
	{
		// Only the idle breaker selects a variation. Always return to the base loop between choices.
		var loop = builder.StateMachine();
		var normal = loop.AddState( idle, entryEvents: ["WPN_IDLE_START"] );
		var alternate = loop.AddState( variation );
		var enter = blends.Between( "Idle", "IdleBreaker" );
		var exit = blends.Between( "IdleBreaker", "Idle" );
		loop.AddTransition( normal, alternate, loop.Completed( normal, blends.Lead( "Idle" ) ),
			new GraphBuilder.TransitionSettings { Duration = enter.Duration, BlendEasing = enter.Easing } );
		loop.AddTransition( alternate, normal, loop.Completed( alternate, exit.Duration ),
			new GraphBuilder.TransitionSettings { Duration = exit.Duration, BlendEasing = exit.Easing } );
		return loop;
	}

	static void RepeatInspect( GraphBuilder builder, Machine machine, List<ActionState> states, ActionState inspect,
		Machine.State repeat, GraphBuilder.Node held, WeaponBlends.Blend blend )
	{
		// Alternate instances so the outgoing clip keeps playing during a restart.
		var restart = new GraphBuilder.TransitionSettings { Duration = blend.Duration, BlendEasing = blend.Easing, CanBeForced = true };
		var loop = new GraphBuilder.TransitionSettings
		{
			Duration = 0, TimeMode = GraphBuilder.TransitionTimeMode.MatchSourceTime,
			SyncMatch = GraphBuilder.TransitionSyncMatch.EventId, TargetSyncId = builder.ConstantId( "WPN_INSPECT_LOOP" )
		};
		foreach ( var from in states.Where( s => s.Name == "Inspect" ) )
		{
			var next = from.State == inspect.State ? repeat : inspect.State;
			GraphBuilder.Node Active( string id ) => builder.IdEventCondition( [id], settings: new() { SourceState = from.State, IgnoreInactiveEvents = true } );
			machine.AddTransition( from.State, next, builder.And( inspect.Trigger, builder.Not( Active( "WPN_BLOCK_INSPECT" ) ) ), restart );
			machine.AddTransition( from.State, next, builder.And( held, Active( "WPN_INSPECT_OUTRO" ) ), loop );
		}
	}

	static Machine SettleLayer( GraphBuilder builder, Clip clip, GraphBuilder.Node firing, WeaponBlends blends )
	{
		var layer = builder.StateMachine();
		var off = layer.AddOffState();
		var active = layer.AddOffState();
		var motion = layer.AddState( builder.Clip( clip, new() { Looping = false, SampleRootMotion = false } ) );
		var busy = builder.GraphEventCondition( [("WPN_ACTIVITY", GraphBuilder.GraphEventType.Entry)] );
		var returning = builder.GraphEventCondition( [("WPN_STATE_IDLE", GraphBuilder.GraphEventType.Entry)] );
		var cut = new GraphBuilder.TransitionSettings { Duration = 0 };
		layer.AddTransition( off, active, busy, new GraphBuilder.TransitionSettings { Duration = blends.Between( "Off", "activity_state" ).Duration } );
		layer.AddTransition( active, off, firing, cut );
		layer.AddTransition( active, motion, returning, new GraphBuilder.TransitionSettings { Duration = blends.Between( "activity_state", "settle animation" ).Duration } );
		layer.AddTransition( motion, off, builder.Or( firing, layer.Completed( motion ) ), cut );
		return layer;
	}

	internal static void Connect( Machine machine, List<ActionState> states, ShellReload shells, bool knife, WeaponBlends blends = null )
	{
		var transitions = new Dictionary<WeaponBlends.Blend, GraphBuilder.Node>();
		foreach ( var to in states )
		{
			if ( to.Trigger is null ) continue;
			transitions.Clear();
			foreach ( var from in states )
			{
				if ( from.State == to.State || shells?.Allows( from, to.State ) == false ) continue;
				// Draw has its own inspect routes. Never let inspect interrupt a shot, pin pull or plant.
				if ( to.Name == "Inspect" && from.Name != "Idle" ) continue;
				var blend = blends?.Between( from.Name, to.Name ) ?? default;
				if ( !transitions.TryGetValue( blend, out var transition ) )
				{
					transition = machine.CreateTransition( to.State, new() { Duration = blend.Duration, BlendEasing = blend.Easing, CanBeForced = true } );
					transitions.Add( blend, transition );
				}
				machine.AddTransition( from.State, to.State, transition, new Machine.TransitionRouteSettings { Condition = to.Trigger, CanBeForced = true } );
			}
		}

		// The first matching route wins. A shot on the loop boundary must interrupt the reload.
		shells?.Connect( machine );

		foreach ( var (state, _, rest, name) in states )
		{
			if ( rest is null ) continue;
			var blend = blends?.Between( name, name == "Charge" ? "ReadyToThrow" : "Idle" ) ?? new WeaponBlends.Blend( 0.1f, GraphBuilder.Easing.Linear );
			var lead = blends?.Lead( name ) ?? (knife ? 0 : blend.Duration);
			// Matching seconds into a longer reload clip moves its percentage backwards.
			// Completed treats that as a loop, but reload clips never loop.
			var finished = name == "Reload" && lead == 0 ? machine.TimeCondition( state, new()
			{
				Type = Machine.TimeComparisonType.PercentageThroughState,
				Comparison = Machine.TimeComparison.GreaterThanEqual,
				Value = 1
			} ) : machine.Completed( state, lead );
			machine.AddTransition( state, rest, finished, new GraphBuilder.TransitionSettings { Duration = blend.Duration, BlendEasing = blend.Easing } );
		}
	}

	// Read the authored ammo-to-chamber mapping. Chamber numbers are not in firing order.
	GraphBuilder.Node Cylinder( GraphBuilder builder, GraphBuilder.Node ammo )
	{
		var graph = library.Graph( WeaponClips.Variation( data ) );
		var nodes = graph.Items( "m_nodes" );
		var resources = graph.Items( "m_resources" );
		var parameter = Array.IndexOf( graph.Items( "m_controlParameterIDs" ), "weapon_ammo" );
		if ( parameter < 0 ) return null;

		var machine = builder.StateMachine();
		var states = new List<(Machine.State State, int Ammo)>();
		static int Index( KV source, string field ) => source?.GetValueOrDefault( field ) is { } value ? Convert.ToInt32( value ) : -1;
		KV Node( KV source, string field )
		{
			var index = Index( source, field );
			return (uint)index < nodes.Length ? nodes[index] as KV : null;
		}

		foreach ( var state in nodes.OfType<KV>().SelectMany( n => n.Items( "m_stateDefinitions" ) ).OfType<KV>() )
		{
			var condition = Node( state, "m_nEntryConditionNodeIdx" );
			if ( Index( condition, "m_nInputValueNodeIdx" ) != parameter ) continue;
			var pose = Node( Node( state, "m_nStateNodeIdx" ), "m_nChildNodeIdx" );
			var slot = Index( pose, "m_nDataSlotIdx" );
			if ( (uint)slot >= resources.Length || resources[slot] is not string resource ) continue;
			var source = Clip.Load( $"mount://cs2/{System.IO.Path.ChangeExtension( resource, ".anim" )}/secondary_0.anim" );
			if ( source is not { IsError: false, FrameCount: > 1, Duration: > 0 } ) continue;
			var clip = builder.Clip( CylinderTrack( source ), new() { Looping = false, SampleRootMotion = false } );
			states.Add( (machine.AddState( clip ), Index( condition, "m_flComparisonValue" )) );
		}

		if ( states.Count == 0 ) return null;
		foreach ( var (to, count) in states )
		{
			var selected = builder.Compare( ammo, GraphBuilder.FloatComparison.NearEqual, count );
			foreach ( var (from, _) in states )
				if ( from != to ) machine.AddTransition( from, to, selected, new GraphBuilder.TransitionSettings { Duration = 0 } );
		}
		return machine;
	}

	// The viewmodel's Revolver_cylinder mask selects a single bone on the secondary skeleton.
	static Clip CylinderTrack( Clip source )
	{
		var builder = Clip.Builder;
		builder.Skeleton = source.Skeleton;
		builder.IsAdditive = true;
		builder.FrameRate = (source.FrameCount - 1) / source.Duration;
		var index = source.Skeleton.Bones.First( b => b.Name == "cylinder" ).Index;
		var frame = new Transform[source.Skeleton.BoneCount];
		Array.Fill( frame, Transform.Zero.WithScale( 0 ) );
		for ( int i = 0; i < source.FrameCount; i++ )
		{
			frame[index] = source.GetLocalTransform( (float)i / (source.FrameCount - 1), index );
			builder.AddFrame( frame );
		}
		return builder.Create();
	}
}
