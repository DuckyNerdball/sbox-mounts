using Sandbox;

namespace SourceEngine2.Base;

[Hide]
sealed class ParticleAcceleration : ParticleController
{
	[Property] public ParticleVector3 Acceleration { get; set; }
	[Property] public ParticleFloat Scale { get; set; } = 1;
	[Property] public bool Local { get; set; }

	[Property] public Curve? Strength { get; set; }
	[Property] public float SpawnDuration { get; set; }
	[Property, Range( 0, 1 )] public float Drag { get; set; }

	float step, age, retention;
	Rotation rotation;

	protected override void OnEnabled()
	{
		base.OnEnabled();
		age = 0;
	}

	protected override void OnBeforeStep( float delta )
	{
		step = delta * (Strength?.Evaluate( age ) ?? 1);
		age += delta;
		retention = Drag > 0 ? ParticleDrag.Retention( Drag, step ) : 1;
		rotation = WorldRotation;
	}

	protected override void OnParticleStep( Particle p, float life )
	{
		var force = Acceleration.Evaluate( p, 1 ) * Scale.Evaluate( p, 2 );
		if ( SpawnDuration > 0 && p.TimeScale > 0 )
		{
			// Recover the age of the collection at birth. Motion integrates in scaled particle seconds.
			var born = age - p.Age / p.TimeScale;
			force *= System.Math.Max( 0, born ) / (SpawnDuration * p.TimeScale);
		}
		p.Velocity = p.Velocity * retention + (Local ? rotation * force : force) * step;
	}
}
