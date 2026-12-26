using Sandbox;
using System;

namespace SourceEngine2.Base;

[Hide]
sealed class ParticlePointCloud : ParticleController
{
	[Property] public int ControlPoint { get; set; }
	[Property] public Vector3[] Positions { get; set; }
	[Property] public Vector3[] Velocities { get; set; }
	[Property] public Vector3[] Normals { get; set; }
	[Property] public Vector3[] Colors { get; set; }
	[Property] public float[] Lifetimes { get; set; }
	[Property] public float[] Sizes { get; set; }
	[Property] public float[] Opacities { get; set; }
	[Property] public bool Shuffle { get; set; }
	[Property] public bool Stationary { get; set; }
	[Property] public bool Reverse { get; set; }

	int next;

	protected override void OnEnabled()
	{
		base.OnEnabled();
		next = 0;
	}

	protected override void OnAfterStep( float delta )
	{
		// Without BasicMovement a snapshot can supply velocity to its children
		// while the source particles stay at their projected positions.
		if ( !Stationary ) return;
		foreach ( var particle in ParticleEffect.Particles )
			particle.Position = particle.StartPosition;
	}

	protected override void OnParticleCreated( Particle p )
	{
		var count = Positions?.Length ?? Velocities?.Length ?? Normals?.Length ?? Colors?.Length ?? Lifetimes?.Length ?? Sizes?.Length ?? Opacities?.Length ?? 0;
		if ( count == 0 ) return;
		var i = Shuffle ? Random.Shared.Next( count ) : next++ % count;
		if ( Reverse ) i = count - 1 - i;

		if ( Positions is not null && i < Positions.Length ) p.StartPosition = p.Position = WorldTransform.PointToWorld( Positions[i] );
		if ( Velocities is not null && i < Velocities.Length ) p.Velocity = WorldRotation * Velocities[i];
		if ( Normals is not null && i < Normals.Length && !Normals[i].IsNearlyZero() )
			p.StartAngles = p.Angles = Rotation.LookAt( WorldRotation * Normals[i] ).Angles();
		if ( Colors is not null && i < Colors.Length )
		{
			var c = Colors[i];
			p.Color = new Color( c.x, c.y, c.z );
		}
		// ParticleEffect re-evaluates Lifetime each step. Advance each sample's age at its authored rate.
		if ( Lifetimes is not null && i < Lifetimes.Length && Lifetimes[i] > 0 )
			p.TimeScale = p.LifeTimeRemaining / Lifetimes[i];
		if ( Sizes is not null && i < Sizes.Length ) p.Size = p.StartScale = Sizes[i];
		if ( Opacities is not null && i < Opacities.Length ) p.Alpha = Opacities[i];
	}
}
