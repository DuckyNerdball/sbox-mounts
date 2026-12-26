using Sandbox;
using Sandbox.Utility;
using System;

namespace SourceEngine2.Base;

/// <summary>Start particles partway through their lifetime without advancing their motion.</summary>
[Hide]
sealed class ParticleAgeNoise : ParticleController
{
	static readonly INoiseField Field = Noise.ValueField( new( Frequency: 1 ) );

	[Property] public Vector2 Range { get; set; }
	[Property] public Vector3 Offset { get; set; }
	[Property] public float SpatialFrequency { get; set; }
	[Property] public float TemporalFrequency { get; set; }
	[Property] public bool Absolute { get; set; }
	[Property] public bool Invert { get; set; }

	protected override void OnParticleCreated( Particle p )
	{
		var point = p.Position * SpatialFrequency + Offset + Vector3.One * (p.BornTime * TemporalFrequency);
		var noise = Field.Sample( point ) * 2 - 1;
		if ( Absolute ) noise = MathF.Abs( noise );
		if ( Invert ) noise = 1 - noise;
		var fraction = float.Lerp( Range.x, Range.y, Absolute ? noise : noise * 0.5f + 0.5f ).Clamp( 0, 1 );
		p.Age = fraction * p.LifeTimeRemaining;
		if ( ParticleEffect.SheetSequence )
			p.SequenceTime.y = ParticleEffect.SequenceSpeed.Evaluate( p, 1351 ) * (ParticleEffect.SequenceFitToLifetime ? fraction : p.Age);
	}
}
