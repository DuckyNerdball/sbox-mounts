using Sandbox;

namespace SourceEngine2.Base;

[Hide]
sealed class ParticleLocalVelocity : ParticleController
{
	[Property] public ParticleFloat? NormalSpeed { get; set; }
	[Property] public Vector3? FixedNormal { get; set; }
	[Property] public ParticleVector3 Velocity { get; set; }

	[Property] public GameObject Origin { get; set; }
	[Property] public ParticleFloat RadialSpeed { get; set; }

	protected override void OnParticleCreated( Particle p )
	{
		if ( NormalSpeed is { } speed )
		{
			p.Velocity += (FixedNormal ?? p.Angles.Forward) * speed.Evaluate( p, 1 );
			return;
		}

		p.Velocity += WorldRotation * Velocity.Evaluate( p, 1 );
		if ( Origin.IsValid() ) p.Velocity += (p.Position - Origin.WorldPosition).Normal * RadialSpeed.Evaluate( p, 2 );
	}
}
