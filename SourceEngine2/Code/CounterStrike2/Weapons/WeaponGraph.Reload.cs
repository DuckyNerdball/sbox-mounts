using Sandbox.Animation;
using System;
using System.Collections.Generic;
using System.Linq;
using Machine = Sandbox.Animation.GraphBuilder.StateMachineBuilder;

namespace SourceEngine2.CounterStrike2;

sealed partial class WeaponGraph
{
	// CS2 enters the longer quiet clip at the same elapsed time. Releasing Reload
	// speeds up that clip unless the weapon has a transition back to the normal take.
	internal static GraphBuilder.Node ReloadPose( GraphBuilder builder, GraphBuilder.Node pose, GraphBuilder.Node quietPose,
		GraphBuilder.Node silent, WeaponBlends blends )
	{
		var rate = builder.Switch( silent, 1f, 1 / Firearm.SilentSpeed );
		var reload = builder.StateMachine();
		var standard = reload.AddState( pose );
		var careful = reload.AddState( builder.SpeedScale( quietPose, rate ) );
		reload.SetEntryCondition( careful, silent );
		reload.AddTransition( standard, careful, silent, Match( blends.QuietReload, true ) );
		if ( blends.ResumeReload( out var resume ) ) reload.AddTransition( careful, standard, builder.Not( silent ), Match( resume ) );
		return reload;
	}

	// Both views use the viewmodel's handling timeline, even when the world pose
	// stays on the quiet take. Only the rig that owns the callbacks needs this layer.
	internal static GraphBuilder.Node WithReloadEvents( GraphBuilder builder, GraphBuilder.Node reload, GraphBuilder.Node silent,
		WeaponBlends blends, Clip normal, Clip quiet )
	{
		var reversible = blends.ResumeReload( out _ );
		var rate = builder.Switch( silent, 1f, 1 / Firearm.SilentSpeed );
		var events = builder.StateMachine();
		// The source is evaluated before its transitions. Don't consume a normal
		// cue on the frame the quiet take takes over.
		var loud = builder.Clip( normal, new() { Looping = false, SampleRootMotion = false } );
		var loudEvents = events.AddState( builder.SpeedScale( loud, builder.Switch( silent, 0f, 1f ) ) );
		var soft = builder.Clip( quiet, new() { Looping = false, SampleRootMotion = false } );
		var softEvents = events.AddState( builder.SpeedScale( soft, rate ) );
		events.SetEntryCondition( softEvents, silent );
		Change( loudEvents, softEvents, normal, quiet, silent );
		if ( reversible ) Change( softEvents, loudEvents, quiet, normal, builder.Not( silent ) );
		return builder.Layers( events ).AddLayer( reload, new() { IgnoreEvents = true } );

		void Change( Machine.State from, Machine.State to, Clip source, Clip target, GraphBuilder.Node request )
		{
			// A cut on the drop frame discards the outgoing event.
			var dropping = builder.IdEventCondition( ["WPN_DROP_MAG"], settings: new() { SourceState = from } );
			var change = builder.And( request, builder.Not( dropping ) );
			var ready = new List<GraphBuilder.Node> { change };
			var pending = Cues( target ).ToList();
			foreach ( var (name, a) in Cues( source ) )
			{
				var index = pending.FindIndex( cue => cue.Name == name );
				if ( index < 0 ) continue;
				var b = pending[index].Time;
				if ( to == softEvents ) b *= target.Duration / source.Duration;
				pending.RemoveAt( index );
				if ( a == b ) continue;

				var before = Math.Min( a, b );
				var after = Math.Max( a, b );
				ready.Add( builder.Or( At( Machine.TimeComparison.LessThan, before ), At( Machine.TimeComparison.GreaterThan, after ) ) );
			}
			// A paused state reports zero duration. Read elapsed time from the
			// clip's single sync interval before entering the longer take.
			var cut = to == softEvents ? new GraphBuilder.TransitionSettings
			{
				Duration = 0,
				OffsetTimeInSeconds = true,
				TimeOffsetOverride = builder.Multiply( builder.CurrentSyncEvent( from ), source.Duration )
			} : Match( default );
			events.AddTransition( from, to, builder.And( ready.ToArray() ), cut );

			// If the normal take already played a cue, switching to its later copy
			// would repeat it. Keep this timeline at the requested speed instead.
			if ( to == softEvents )
			{
				var clip = builder.Clip( normal, new() { Looping = false, SampleRootMotion = false } );
				var slowed = events.AddState( builder.SpeedScale( clip, builder.Switch( silent, Firearm.SilentSpeed, 1f ) ) );
				events.AddTransition( from, slowed, change, Match( default ) );
			}

			GraphBuilder.Node At( Machine.TimeComparison comparison, float value ) => events.TimeCondition( from, new()
			{
				Type = Machine.TimeComparisonType.PercentageThroughState, Comparison = comparison, Value = value
			} );
		}

		static IEnumerable<(string Name, float Time)> Cues( Clip clip )
		{
			foreach ( var cue in clip.GetEvents<Base.ClipEvent>() )
			{
				if ( cue.Data.Name == "CNmSoundEvent" ) yield return (WeaponModel.Field( cue.Data, "m_name" ), cue.StartTime / clip.Duration);
				else if ( WeaponModel.IsMagazineDrop( cue.Data ) ) yield return (null, cue.StartTime / clip.Duration);
			}
		}
	}

	static GraphBuilder.TransitionSettings Match( WeaponBlends.Blend blend, bool seconds = false ) => new()
	{
		TimeMode = GraphBuilder.TransitionTimeMode.MatchSourceTime,
		MatchTimeInSeconds = seconds,
		SyncMatch = seconds ? GraphBuilder.TransitionSyncMatch.None : GraphBuilder.TransitionSyncMatch.EventPercentage | GraphBuilder.TransitionSyncMatch.EventIndex,
		Duration = blend.Duration,
		BlendEasing = blend.Easing
	};

	// The player, weapon and viewmodel all repeat the insertion interval of their own clip.
	internal sealed class ShellReload( GraphBuilder builder, Clip source )
	{
		Machine.State idle, intro, start, repeat, finish;

		// A late reload cancellation must never cut off a shot already in progress.
		internal bool Allows( ActionState from, Machine.State to ) => to != idle || from.Name == "Reload";

		readonly GraphBuilder.Node loading = builder.BoolParameter( "b_reloading" );
		readonly GraphBuilder.Node remaining = Marker( source, "WPN_RELOAD_1SHELL" ).Duration > 0
			? builder.FloatParameter( "shells_needed" ) : null;

		readonly ClipEvent<Base.ClipEvent> loop = Marker( source, "WPN_RELOAD_LOOP" );
		readonly ClipEvent<Base.ClipEvent> outro = Marker( source, "WPN_RELOAD_OUTRO" );

		internal bool Add( Machine machine, Machine.State rest,
			List<ActionState> states,
			GraphBuilder.Node trigger, GraphBuilder.Node speed, Clip clip, Clip crouch = null, GraphBuilder.Node duck = null,
			GraphBuilder.Node opening = null, Clip quiet = null, GraphBuilder.Node weight = null )
		{
			if ( loop.Duration <= 0 || outro.StartTime <= 0 ) return false;

			idle = rest;
			Machine.State State()
			{
				GraphBuilder.Node Sample( Clip track ) => builder.Clip( track, new() { Looping = false, SampleRootMotion = false } );
				var pose = Sample( clip );
				if ( crouch is not null ) pose = builder.Blend( pose, Sample( crouch ), duck );
				if ( quiet is not null )
					pose = builder.Layers( pose ).AddLayer( Sample( quiet ), new() { Synchronized = true, IgnoreEvents = true, Weight = weight } );
				return machine.AddState( builder.SpeedScale( pose, speed ) );
			}

			intro = opening is null ? State() : machine.AddState( opening );
			repeat = State();
			finish = State();
			start = remaining is null && opening is null ? intro : State();
			states.Add( new( intro, trigger, null, "Reload" ) );
			states.Add( new( repeat, null, null, "Reload" ) );
			states.Add( new( finish, null, rest, "Reload" ) );
			if ( start != intro ) states.Add( new( start, null, null, "Reload" ) );
			return true;
		}

		internal void Connect( Machine machine )
		{
			if ( intro is null ) return;

			// Some viewmodels have separate hand and shell poses for the last few rounds.
			var last = Marker( source, "WPN_RELOAD_1SHELL" );
			if ( remaining is not null )
			{
				var end = At( intro, loop.StartTime );
				LastShells( intro, end );
				machine.AddTransition( intro, repeat, end, Jump( loop.StartTime ) );
			}
			else if ( start != intro ) Route( intro, repeat );
			Route( start, repeat );
			Route( repeat, start );

			GraphBuilder.Node At( Machine.State state, float time ) => machine.TimeCondition( state, new()
			{
				Type = Machine.TimeComparisonType.PercentageThroughState,
				Comparison = Machine.TimeComparison.GreaterThanEqual,
				Value = time / source.Duration
			} );

			static GraphBuilder.TransitionSettings Jump( float time ) => new() { Duration = 0, OffsetTimeInSeconds = true, TimeOffset = time };

			void LastShells( Machine.State from, GraphBuilder.Node end )
			{
				for ( int count = 1; ; count++ )
				{
					var section = count == 1 ? last : Marker( source, $"WPN_RELOAD_{count}SHELLS" );
					if ( section.Duration <= 0 ) break;
					var match = builder.Compare( remaining, GraphBuilder.FloatComparison.NearEqual, count );
					machine.AddTransition( from, finish, builder.And( end, match ), Jump( section.StartTime ) );
				}
			}

			void Route( Machine.State from, Machine.State to )
			{
				var end = At( from, loop.StartTime + loop.Duration );
				if ( remaining is not null ) LastShells( from, end );
				machine.AddTransition( from, to, builder.And( end, loading ), Jump( loop.StartTime ) );
				machine.AddTransition( from, finish, end, Jump( outro.StartTime ) );
			}
		}
	}
}
