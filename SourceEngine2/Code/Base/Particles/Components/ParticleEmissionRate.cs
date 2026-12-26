using Sandbox;
using System;

namespace SourceEngine2.Base;

[Hide]
sealed class ParticleEmissionRate : ParticleController
{
	[Property] public ParticleEmitter Emitter { get; set; }
	[Property] public float Minimum { get; set; }
	[Property] public float Maximum { get; set; } = 100;
	[Property] public float Frequency { get; set; } = 1;

	[Property] public ParticleEffect ParentEffect { get; set; }
	[Property] public float ParentScale { get; set; }
	[Property] public ParticleFloat? BaseRate { get; set; }
	[Property] public Curve? Rate { get; set; }
	[Property] public Curve? Radius { get; set; }
	[Property] public Vector2 FadeIn { get; set; }
	[Property] public Vector2 FadeOut { get; set; }

	float pending;

	protected override void OnEnabled()
	{
		base.OnEnabled();
		pending = 0;
	}

	protected override void OnBeforeStep( float delta )
	{
		if ( Emitter is not { Active: true } || delta <= 0 ) return;
		var age = Emitter.time - Emitter.EvaluatedDelay;
		if ( age < 0 || age > Emitter.EvaluatedDuration ) return;
		// Integrate varying rates. The built-in emitter multiplies the current
		// rate by all elapsed time, which stalls emission when the rate falls.
		var rate = Rate?.Evaluate( age ) ?? BaseRate?.Evaluate( Emitter.Delta, Emitter.EmitRandom )
			?? float.Lerp( Minimum, Maximum, Sandbox.Utility.Noise.Perlin( age * Frequency ) );
		if ( ParentEffect is not null )
			rate *= ParentEffect.IsValid() && ParentEffect.Active ? ParentEffect.Particles.Count * ParentScale : 0;
		if ( FadeIn.y > FadeIn.x ) rate *= age.Remap( FadeIn.x, FadeIn.y, 0, 1 );
		if ( FadeOut.y > FadeOut.x ) rate *= age.Remap( FadeOut.x, FadeOut.y, 1, 0 );
		pending += Math.Max( 0, rate ) * delta;
		var count = (int)pending;
		pending -= count;
		if ( count > 0 && Radius is { } radius && Emitter is ParticleSphereEmitter sphere )
			sphere.Radius = radius.Evaluate( age );
		for ( int i = 0; i < count && !ParticleEffect.IsFull; i++ )
			Emitter.Emit( ParticleEffect );
	}
}
