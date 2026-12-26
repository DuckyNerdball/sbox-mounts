using Sandbox;
using System;
using System.Collections.Generic;

namespace SourceEngine2.Base;

[Hide]
sealed class ParticleLine : Component, Component.ExecuteInEditor
{
	[Property] public LineRenderer Line { get; set; }
	[Property] public ParticleEffect Effect { get; set; }
	[Property] public Texture Sheet { get; set; }
	[Property] public Vector2 Detail { get; set; }
	[Property] public bool ReplaceAlpha { get; set; }
	[Property] public Curve? Opacity { get; set; }
	[Property] public ParticleByIndex SizeByIndex { get; set; }
	[Property] public ParticleSkin Skin { get; set; }
	[Property] public float Scale { get; set; } = 1;

	TimeSince started;
	IDisposable update;
	Material ribbon;
	List<Curve.Frame> radii;
	float? width;
	Color? color;

	protected override void OnEnabled()
	{
		started = 0;
		// Build the line after particle simulation and parent inheritance.
		update = Scene.AddHook( GameObjectSystem.Stage.FinishUpdate, 2, UpdateLine, nameof( ParticleLine ), "Update particle line" );
	}

	protected override void OnDisabled()
	{
		update?.Dispose();
		update = null;
		if ( ribbon is null ) return;
		if ( Line.IsValid() ) Line.Texturing = Line.Texturing with { Material = null };
		ribbon.ReleaseCopy();
		ribbon = null;
		color = null;
	}

	void UpdateLine()
	{
		if ( !Line.IsValid() || !Effect.IsValid() ) return;
		var points = Line.VectorPoints ??= [];
		points.Clear();
		foreach ( var particle in Effect.Particles )
			points.Add( particle.Position );
		if ( points.Count < 2 ) return;
		var first = Effect.Particles[0];
		if ( Sheet.IsValid() )
		{
			if ( ribbon is null )
			{
				ribbon = Material.FromShader( "shaders/source2/particle_ribbon.shader" ).CreateCopy();
				ribbon.Set( "g_tColor", Sheet );
				ribbon.Set( "g_vDetail", Detail );
				Line.Texturing = Line.Texturing with { Material = ribbon };
			}
			var time = first.SequenceTime;
			ribbon.Set( "g_vSheet", Sheet.SequenceData );
			ribbon.Set( "g_vSequence", new Vector2( first.Sequence, time.x + time.y + time.z ) );
		}
		var tint = first.Color.WithAlphaMultiplied( (ReplaceAlpha ? 1 : first.Alpha) * (Opacity?.Evaluate( started ) ?? 1) );
		if ( Skin.IsValid() )
		{
			var profile = Skin.Width;
			profile.ValueRange *= Scale;
			Line.Width = profile;
			tint = Skin.Tint;
		}
		else if ( SizeByIndex.IsValid() )
		{
			// Map the particle-number spline onto the line, retaining its taper as the burst shrinks.
			var profile = SizeByIndex.Output;
			profile.TimeRange = SizeByIndex.Input / (points.Count - 1);
			var middle = Effect.Particles[points.Count / 2];
			profile.ValueRange *= middle.StartScale > 0 ? Scale * middle.Size.x / middle.StartScale : Scale;
			Line.Width = profile;
		}
		else if ( ribbon is not null )
		{
			UpdateRibbonWidth( points );
		}
		else if ( width != first.Size.x )
		{
			width = first.Size.x;
			Line.Width = first.Size.x * Scale;
		}
		if ( color != tint )
		{
			color = tint;
			if ( ribbon is null ) Line.Color = tint;
			else ribbon.Set( "g_vTint", new Vector4( tint.r, tint.g, tint.b, tint.a ) );
		}
	}

	void UpdateRibbonWidth( List<Vector3> points )
	{
		// LineRenderer samples splines by distance and straight segments by point index.
		radii ??= [];
		radii.Clear();
		float length = 0;
		for ( int i = 0; i < points.Count; i++ )
		{
			if ( i > 0 )
			{
				float step = Line.SplineInterpolation > 1 ? points[i].Distance( points[i - 1] ) : 1;
				if ( step <= 0 ) continue;
				length += step;
			}

			// Particle size is a diameter. The line extends by its width on each side.
			float radius = Effect.Particles[i].Size.x * Scale * 0.5f;
			radii.Add( new Curve.Frame( length, radius ) { Mode = Curve.HandleMode.Linear } );
		}

		if ( length <= 0 ) return;
		for ( int i = 0; i < radii.Count; i++ )
			radii[i] = radii[i] with { Time = radii[i].Time / length };

		Line.Width = new Curve( radii );
	}
}
