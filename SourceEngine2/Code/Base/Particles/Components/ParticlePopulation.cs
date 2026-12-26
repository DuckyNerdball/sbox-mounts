using Sandbox;
using System;

namespace SourceEngine2.Base;

[Hide]
sealed class ParticlePopulation : ParticleController
{
	[Property] public ParticleEmitter Emitter { get; set; }
	[Property] public ParticleFloat Count { get; set; } = 1;
	[Property] public ParticlePointCloud Snapshot { get; set; }
	[Property] public float EmissionRate { get; set; }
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
		var count = Count.Evaluate( Emitter.Delta, Emitter.EmitRandom );
		if ( Snapshot?.Positions is { } points ) count *= points.Length;
		if ( FadeOut.y > FadeOut.x ) count *= age.Remap( FadeOut.x, FadeOut.y, 1, 0 );

		int missing = Math.Min( ParticleEffect.MaxParticles, (int)count ) - ParticleEffect.ParticleCount;
		if ( EmissionRate > 0 )
		{
			pending += EmissionRate * delta;
			missing = Math.Min( missing, (int)pending );
			pending -= (int)pending;
		}
		for ( int i = 0; i < missing; i++ )
			Emitter.Emit( ParticleEffect );
	}
}
