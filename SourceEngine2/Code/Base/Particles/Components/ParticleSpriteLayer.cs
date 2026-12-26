using Sandbox;
using System;

namespace SourceEngine2.Base;

/// <summary>Sprite renderers share the effect's particle colors. Keep a separate render layer for a differently tinted sheet.</summary>
[Hide]
sealed class ParticleSpriteLayer : Component, Component.ExecuteInEditor
{
	[Property] public ParticleEffect Source { get; set; }
	[Property] public ParticleEffect Layer { get; set; }

	IDisposable update;

	protected override void OnEnabled()
	{
		// Sample after parent inheritance has finished positioning the source particles.
		update = Scene.AddHook( GameObjectSystem.Stage.FinishUpdate, 2, UpdateLayer, nameof( ParticleSpriteLayer ), "Update particle sprite layer" );
	}

	protected override void OnDisabled()
	{
		update?.Dispose();
		update = null;
		if ( Layer.IsValid() ) Layer.Clear();
	}

	void UpdateLayer()
	{
		if ( !Layer.IsValid() ) return;
		var count = Source.IsValid() && Source.Active ? Source.Particles.Count : 0;
		var particles = Layer.Particles;
		while ( particles.Count > count )
			Layer.Terminate( particles[^1] );

		for ( int i = 0; i < count; i++ )
		{
			var from = Source.Particles[i];
			var to = i < particles.Count ? particles[i] : Layer.Emit( from.Position, 0 );
			to.Position = from.Position;
			to.Angles = from.Angles;
			to.Velocity = from.Velocity;
			to.Size = from.Size;
			to.Age = from.Age;
			to.Alpha = from.Alpha;
			to.Color = Layer.Tint * Source.Gradient.Evaluate( from, 2 ) * new Color( Layer.Brightness.Evaluate( from, 1 ), 1 );
			to.Sequence = from.Sequence;
			to.SequenceTime = from.SequenceTime;
			if ( Layer.SequenceFitToLifetime && from.LifeTimeRemaining > 0 )
				to.SequenceTime.y = Layer.SequenceSpeed.Evaluate( from, 3 ) * from.Age / from.LifeTimeRemaining;
		}
	}
}
