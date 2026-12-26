using Sandbox;

namespace SourceEngine2.Base;

[Hide]
sealed class ParticlePositionWarp : ParticleController
{
	[Property] public GameObject Origin { get; set; }
	[Property] public Vector3 Minimum { get; set; }
	[Property] public Vector3 Maximum { get; set; }
	[Property] public float Start { get; set; }
	[Property] public float Duration { get; set; }
	[Property] public bool UseCount { get; set; }

	float age;
	int count;

	protected override void OnEnabled()
	{
		base.OnEnabled();
		age = 0;
		count = 0;
	}

	protected override void OnAfterStep( float delta ) => age += delta;

	protected override void OnParticleCreated( Particle p )
	{
		var scale = Minimum;
		if ( Minimum != Maximum )
		{
			var t = UseCount ? count++ : age;
			scale += (Maximum - Minimum) * (Duration > 0
				? Vector3.One * t.Remap( Start, Start + Duration )
				: new Vector3( p.Rand( 12 ), p.Rand( 13 ), p.Rand( 14 ) ));
		}

		// Source scales current and previous positions around the same control point.
		// Their difference is the velocity, so only the position takes the translation.
		var origin = Origin.WorldPosition;
		var rotation = Origin.WorldRotation;
		var inverse = rotation.Inverse;
		p.Position = origin + rotation * ((inverse * (p.Position - origin)) * scale);
		p.StartPosition = p.Position;
		p.Velocity = rotation * ((inverse * p.Velocity) * scale);
	}
}
