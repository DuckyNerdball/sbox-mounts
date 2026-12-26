using Sandbox;
using Sandbox.Animation;
using Sandbox.Mounting;
using SourceEngine2.Formats;
using System;
using System.Collections.Generic;
using KV = System.Collections.Generic.Dictionary<string, object>;

namespace SourceEngine2.Base;

sealed class AnimationLoader( Content content, string file, int eventTrack = -1 ) : ResourceLoader
{
	Clip[] secondary;

	// Some games render a clip's secondary tracks on a separate skinned model.
	protected override ResourceLoader ResolveChild( string name, out ResourceType type )
	{
		type = ResourceType.AnimationClip;
		const string prefix = "secondary_", suffix = ".anim", withEvents = "_with_events.anim";
		if ( eventTrack >= 0 || Type != ResourceType.AnimationClip || !name.StartsWith( prefix ) || !name.EndsWith( suffix ) ) return null;
		var events = name.EndsWith( withEvents );
		var length = events ? withEvents.Length : suffix.Length;
		if ( name.Length <= prefix.Length + length || !int.TryParse( name.AsSpan()[prefix.Length..^length], out var index ) || index < 0 ) return null;
		if ( secondary is not null && index >= secondary.Length ) return null;
		return events ? new AnimationLoader( content, file, index ) : new SecondaryClip( index );
	}

	sealed class SecondaryClip( int index ) : ResourceLoader
	{
		protected override object Load()
		{
			if ( Clip.Load( Parent.Path ) is not { IsError: false } ) return null;
			var clips = ((AnimationLoader)Parent).secondary;
			return clips is not null && index < clips.Length ? clips[index] : null;
		}
	}

	protected override object Load()
	{
		if ( content.Read( file ) is not { } bytes ) return null;
		var data = CompiledResource.Read( bytes ).ReadData();
		if ( eventTrack >= 0 )
		{
			// A standalone track can own the primary's events, including native
			// graph conditions and the flags for firing during transitions.
			var tracks = data.Items( "m_secondaryAnimations" );
			if ( eventTrack >= tracks.Length || tracks[eventTrack] is not KV track || !track.ContainsKey( "m_nNumFrames" ) ) return null;
			track["m_events"] = data.Items( "m_events" );
			return LoadClip( Path, track );
		}
		return Type == ResourceType.AnimationSkeleton ? LoadSkeleton( data ) : LoadClip( Path, data );
	}

	Skeleton LoadSkeleton( KV data )
	{
		var refs = data.Items( "m_secondarySkeletons" );
		var rigs = refs.Length == 0 ? Array.Empty<Skeleton>() : new Skeleton[refs.Length];
		for ( int i = 0; i < refs.Length; ++i )
		{
			if ( refs[i] is not KV item || ResolveSkeleton( item ) is not { IsError: false } rig ) return null;
			rigs[i] = rig;
		}
		// Mask entries identify the secondary skeleton by its original path.
		foreach ( var mask in data.Items( "m_maskDefinitions" ) )
		{
			if ( mask is not KV definition ) continue;
			foreach ( var weights in definition.Items( "m_secondaryWeightLists" ) )
				if ( weights is KV list && list.GetValueOrDefault( "m_skeletonName" ) is string name
					&& content.FindDependency( System.IO.Path.ChangeExtension( name, ".skel" ), ResourceType.AnimationSkeleton ) is { } uri )
					list["m_skeletonName"] = uri.Replace( ':', '_' );
		}
		return CompiledAnimation.CreateSkeleton( Path, data, rigs );
	}

	Clip LoadClip( string path, KV data, KV primary = null )
	{
		if ( ResolveSkeleton( data ) is not { IsError: false } skeleton ) return null;
		ClipEvent.Import( data );
		// A secondary pose sampled independently still follows the primary timeline.
		// Share graph markers only. Sound and particle callbacks belong to the primary.
		if ( primary is not null )
		{
			if ( data.Items( "m_events" ).Length == 0 )
				data["m_events"] = Array.FindAll( primary.Items( "m_events" ), e => e is KV marker && marker.GetValueOrDefault( "_class" ) as string == "CIDEvent" );

			if ( primary.GetValueOrDefault( "m_syncTrack" ) is KV track && track.Items( "m_syncEvents" ).Length > 1
				&& data.GetValueOrDefault( "m_syncTrack" ) is KV other && other.Items( "m_syncEvents" ) is [KV single]
				&& string.IsNullOrEmpty( single.GetValueOrDefault( "m_ID" ) as string ) )
				data["m_syncTrack"] = track;
		}

		var refs = data.Items( "m_secondaryAnimations" );
		var clips = refs.Length == 0 ? Array.Empty<Clip>() : new Clip[refs.Length];
		for ( int i = 0; i < refs.Length; i++ )
		{
			var clip = refs[i] is KV item && item.ContainsKey( "m_nNumFrames" )
				? LoadClip( $"{path}/secondary_{i}.anim", item, data )
				: ResolveClip( refs[i] );
			if ( clip is not { IsError: false } ) return null;
			clips[i] = clip;
		}
		if ( path == Path ) secondary = clips;
		return CompiledAnimation.CreateClip( path, data, skeleton, clips );
	}

	Clip ResolveClip( object reference ) =>
		content.FindDependency( System.IO.Path.ChangeExtension( ReferencePath( reference ), ".anim" ), ResourceType.AnimationClip ) is { } uri ? Clip.Load( uri ) : null;

	Skeleton ResolveSkeleton( KV data ) =>
		content.FindDependency( System.IO.Path.ChangeExtension( ReferencePath( data.GetValueOrDefault( "m_skeleton" ) ), ".skel" ), ResourceType.AnimationSkeleton ) is { } uri ? Skeleton.Load( uri ) : null;

	static string ReferencePath( object value )
	{
		if ( value is not KV reference ) return value as string;
		if ( reference.GetValueOrDefault( "Path" ) is string { Length: > 0 } path ) return path;
		return Guid.TryParse( reference.GetValueOrDefault( "Id" ) as string, out var id ) ? ((ResourceId)id).ResolvePath() : null;
	}
}
