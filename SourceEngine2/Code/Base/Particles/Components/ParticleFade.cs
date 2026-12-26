using Sandbox;
using System;
using System.Collections.Generic;

namespace SourceEngine2.Base;

[Hide]
sealed class ParticleFade : ParticleController
{
	[Property] public ParticleFloat Opacity { get; set; } = 1;
	[Property] public Curve? CollectionAlpha { get; set; }
	[Property] public ParticleFloat Scale { get; set; } = 1;
	[Property] public ParticleFloat In { get; set; }
	[Property] public ParticleFloat Out { get; set; }
	[Property] public float StartAlpha { get; set; }
	[Property] public float EndAlpha { get; set; }
	[Property] public float Bias { get; set; } = 0.5f;
	[Property] public bool SmoothOut { get; set; } = true;
	[Property] public bool RelativeIn { get; set; } = true;
	[Property] public bool RelativeOut { get; set; } = true;

	// Only effects with per-particle opacity overrides need storage across frames.
	Dictionary<Particle, float> overrides;

	internal void SetOpacity( Particle p, float value, bool multiply )
	{
		overrides ??= [];
		overrides[p] = multiply ? GetOpacity( p ) * value : value;
	}

	float GetOpacity( Particle p ) => overrides is not null && overrides.TryGetValue( p, out var alpha ) ? alpha : Opacity.Evaluate( p, 3 );

	float elapsed;
	float alpha = 1;

	protected override void OnBeforeStep( float delta )
	{
		if ( CollectionAlpha is not { } curve ) return;
		elapsed += delta;
		alpha = curve.Evaluate( elapsed );
	}

	protected override void OnDisabled()
	{
		elapsed = 0;
		alpha = 1;
		overrides?.Clear();
		base.OnDisabled();
	}

	protected override void OnParticleDestroyed( Particle p ) => overrides?.Remove( p );

	protected override void OnParticleStep( Particle p, float life )
	{
		var a = In.Evaluate( p, 1 );
		var b = Out.Evaluate( p, 2 );
		var opacity = GetOpacity( p );
		var age = RelativeIn ? life : life * p.LifeTimeRemaining;
		var remaining = RelativeOut ? 1 - life : (1 - life) * p.LifeTimeRemaining;
		if ( b > 0 && remaining < b )
		{
			var t = Math.Max( 0, remaining / b );
			if ( SmoothOut ) t = Smooth( t );
			else if ( Bias is > 0 and < 1 ) t = t * (1 - Bias) / (Bias + (1 - 2 * Bias) * t);
			opacity = float.Lerp( EndAlpha, opacity, t );
		}
		else if ( a > 0 && age < a ) opacity = float.Lerp( StartAlpha, opacity, Smooth( age / a ) );
		p.Alpha = opacity * Scale.Evaluate( p, 4 ) * alpha;
	}

	static float Smooth( float t ) => t * t * (3 - 2 * t);
}
