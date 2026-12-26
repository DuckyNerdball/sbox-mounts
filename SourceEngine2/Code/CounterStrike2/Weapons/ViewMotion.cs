using Sandbox;
using System;

namespace SourceEngine2.CounterStrike2;

// Apply motion to the common view root so the hands, weapon and attachments stay in sync.
[Hide]
public sealed class ViewMotion : Component
{
	Angles previous;
	Angles sway;
	Angles heading;
	Vector3 strideVelocity;
	double last = double.NaN;
	double phase;
	float air;
	float fallSpeed;
	float dip;

	// Use the last downward speed on the first grounded frame. OnLanded arrives
	// on the next physics step. Distances here are fitted to CS2 landing footage.
	void UpdateLanding( float dt, bool grounded, float verticalSpeed )
	{
		if ( !grounded )
		{
			fallSpeed = MathF.Max( 0, -verticalSpeed );
			dip = 0;
			return;
		}

		dip = fallSpeed > 0 ? MathF.Min( 0.625f, fallSpeed / 8 ) : dip.Approach( 0, 5 * dt );
		fallSpeed = 0;
	}

	internal static float ProjectionAspect( CameraComponent camera )
	{
		if ( camera.FovAxis != CameraComponent.Axis.Horizontal ) return 1;
		var rect = camera.ScreenRect;
		return rect.Height > 0 && rect.Width > 0 ? rect.Width / rect.Height : Screen.Aspect;
	}

	// CS2's viewmodel uses a 60 degree horizontal lens at 4:3. Project both the eye
	// offset and the mesh through that lens, fading to the sight alignment when aimed.
	internal Transform Place( CameraComponent camera, in CameraView view, PlayerController owner, float speed, float weight )
	{
		var movement = speed > 0 && owner.Mode is not Sandbox.Movement.SitMoveMode
			? owner.Velocity / speed
			: Vector3.Zero;
		var grounded = owner.IsOnGround;
		var airborne = !grounded && owner.Mode is { AllowFalling: true };
		var offset = Sample( Time.NowDouble, view.Rotation, movement, airborne, grounded );

		var tangent = MathF.Tan( view.FieldOfView.DegreeToRadian() * 0.5f ) / ProjectionAspect( camera );
		var lens = MathF.Tan( 30f.DegreeToRadian() ) * 0.75f;
		var stretch = float.Lerp( 1, tangent / lens, weight );
		var scale = new Vector3( 1, stretch, stretch );
		var origin = view.Position + view.Rotation * ((new Vector3( 1, -1, -1 ) + offset) * weight * scale);
		return new Transform( origin, view.Rotation, scale );
	}

	Vector3 Sample( double now, Rotation rotation, Vector3 movement, bool airborne, bool grounded )
	{
		var angles = rotation.Angles();
		var travel = movement.WithZ( 0 ).ClampLength( 1 );
		var relative = Rotation.FromYaw( -angles.yaw ) * travel;
		var dt = (float)(now - last);
		if ( !float.IsFinite( dt ) || dt < 0 || dt > 0.2f )
		{
			strideVelocity = relative;
			phase = 0;
			air = dip = fallSpeed = 0;
			dt = 0;
			sway = heading = default;
		}
		else if ( dt > 0 )
		{
			// The hands follow the camera faster than the running pose turns.
			var delta = (angles - previous).Normal;
			sway = Follow( sway, delta, dt / 0.05f );
			heading = Follow( heading, delta, dt / 0.18f );

			// Ease over one tick. During a direction change the running pose
			// turns before reaching full stride. Integrate that turn across the
			// frame, normalized by the largest possible reversal at this speed.
			const float response = 1f / 64;
			var start = strideVelocity;
			strideVelocity = Vector3.Lerp( start, relative, 1 - MathF.Exp( -dt / response ) );
			var pace = travel.Length;
			var turn = (strideVelocity - start).Dot( relative ) - (strideVelocity.Length - start.Length) * pace;
			var distance = pace * dt - response * turn / (2 * (1 + pace));
			phase = (phase + distance / 0.64) % 1;
			air = air.Approach( airborne ? 1 : 0, dt * 3 );
		}
		UpdateLanding( dt, grounded, airborne ? movement.z : 0 );
		previous = angles;
		last = now;

		// One stride has two steps. Running in either direction pulls the gun back.
		var stride = (float)(Math.Tau * phase);
		var speed = strideVelocity.Length;
		// In flight only the horizontal part of the travel direction contributes to
		// pullback and lean. Side-to-side footsteps stop until we touch down.
		var local = Rotation.FromYaw( heading.yaw ) * strideVelocity;
		if ( airborne ) local *= movement.Normal.WithZ( 0 ).Length;
		var step = airborne ? 0 : 0.15f * speed * MathF.Sin( stride );
		var offset = new Vector3(
			-2 * MathF.Abs( local.x ),
			local.y * 0.36f + step,
			speed * (MathF.Sin( 2 * stride ) * (1 - air * 0.25f) / 15 - 0.6f) - 0.625f * air - dip );

		// Measured viewmodel displacement per degree of camera lag.
		var drift = new Vector3( 0, -sway.yaw, sway.pitch ) * 0.025f;
		return offset + drift.ClampLength( 0.5f );
	}

	// Integrate angular lag across the frame assuming constant turn rate.
	static Angles Follow( Angles lag, Angles delta, float elapsed )
	{
		var decay = MathF.Exp( -elapsed );
		return lag * decay + delta * ((1 - decay) / elapsed);
	}
}
