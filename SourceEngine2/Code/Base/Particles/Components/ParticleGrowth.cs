using Sandbox;

namespace SourceEngine2.Base;

/// <summary>Evaluate size and lifetime in initializer order, after any inherited radius.</summary>
[Hide]
sealed class ParticleGrowth : ParticleController
{
	[Property] public ParticleFloat? Value { get; set; }
	[Property] public bool Lifetime { get; set; }
	[Property] public bool FromParticle { get; set; }
	[Property] public bool Multiply { get; set; } = true;
	[Property] public float Duration { get; set; }
	[Property] public Vector2 Range { get; set; }

	float age, duration;

	protected override void OnEnabled()
	{
		base.OnEnabled();
		age = 0;
		duration = Duration > 0 ? Duration : GetComponentInParent<TemporaryEffect>()?.DestroyAfterSeconds ?? 0;
	}

	protected override void OnBeforeStep( float delta ) => age += delta;

	protected override void OnParticleCreated( Particle p )
	{
		if ( Value is null && duration <= 0 ) return;
		// Lifetime can be driven by radius, and radius by the already resolved lifetime.
		var time = FromParticle ? (Lifetime ? p.StartScale * 0.5f : p.LifeTimeRemaining / p.TimeScale) : age;
		var value = Value is { } input
			? input.Evaluation == ParticleFloat.EvaluationType.Life ? input.Evaluate( time, 0 ) : input.Evaluate( p, 1 )
			: age.Remap( 0, duration, Range.x, Range.y );
		if ( Lifetime )
		{
			if ( value <= 0 ) p.Kill();
			else p.TimeScale = (Multiply ? p.TimeScale : p.LifeTimeRemaining) / value;
			return;
		}
		// ParticleEffect takes diameter. Only absolute radii need converting.
		p.Size = p.StartScale = value * (Multiply ? p.StartScale : 2);
	}
}
