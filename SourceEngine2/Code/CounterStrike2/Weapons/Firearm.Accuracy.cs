using Sandbox;
using Sandbox.Movement;
using System;

namespace SourceEngine2.CounterStrike2;

public sealed partial class Firearm : PlayerController.IEvents
{
	public struct Accuracy
	{
		public float Stand { get; set; }
		public float Crouch { get; set; }
		public float Ladder { get; set; }
		public float Move { get; set; }
		public float Jump { get; set; }
		public float JumpInitial { get; set; }
		public float JumpApex { get; set; }
		public float Land { get; set; }
		public float Fire { get; set; }
		public float Reload { get; set; }
		public float Spread { get; set; }
		public float Speed { get; set; }
		public float RecoveryStand { get; set; }
		public float RecoveryCrouch { get; set; }
		public float RecoveryStandFinal { get; set; }
		public float RecoveryCrouchFinal { get; set; }
		public int RecoveryStart { get; set; }
		public int RecoveryEnd { get; set; }
		public float Kick { get; set; }
		public float KickAngle { get; set; }
		public float AngleVariance { get; set; }
		public float KickVariance { get; set; }

		internal Accuracy( WeaponData data, bool alternate )
		{
			float Value( string key ) => data.Number( key, alternate );
			Stand = Value( "m_flInaccuracyStand" );
			Crouch = Value( "m_flInaccuracyCrouch" );
			Ladder = Value( "m_flInaccuracyLadder" );
			Move = Value( "m_flInaccuracyMove" );
			Jump = Value( "m_flInaccuracyJump" );
			JumpInitial = Value( "m_flInaccuracyJumpInitial" );
			JumpApex = Value( "m_flInaccuracyJumpApex" );
			Land = Value( "m_flInaccuracyLand" );
			Fire = Value( "m_flInaccuracyFire" );
			Reload = Value( "m_flInaccuracyReload" );
			Spread = Value( "m_flSpread" );
			Speed = Value( "m_flMaxSpeed" );
			RecoveryStand = Value( "m_flRecoveryTimeStand" );
			RecoveryCrouch = Value( "m_flRecoveryTimeCrouch" );
			RecoveryStandFinal = Value( "m_flRecoveryTimeStandFinal" );
			RecoveryCrouchFinal = Value( "m_flRecoveryTimeCrouchFinal" );
			RecoveryStart = data.Int( "m_nRecoveryTransitionStartBullet" );
			RecoveryEnd = data.Int( "m_nRecoveryTransitionEndBullet" );
			Kick = Value( "m_flRecoilMagnitude" );
			KickAngle = Value( "m_flRecoilAngle" );
			AngleVariance = Value( "m_flRecoilAngleVariance" );
			KickVariance = Value( "m_flRecoilMagnitudeVariance" );
		}

		internal readonly float Recovery( bool crouching, int shots )
		{
			var initial = crouching ? RecoveryCrouch : RecoveryStand;
			var final = crouching ? RecoveryCrouchFinal : RecoveryStandFinal;
			if ( final <= 0 || RecoveryEnd <= RecoveryStart ) return initial;
			var t = (float)(shots - RecoveryStart) / (RecoveryEnd - RecoveryStart);
			return float.Lerp( initial, final, t.Clamp( 0, 1 ) );
		}

		internal readonly float Stance( PlayerController player ) => player.Mode is MoveModeLadder ? 2 * Ladder
			: Airborne( player ) ? Stand + Jump : player.IsDucking ? Crouch : Stand;

		internal readonly float Movement( Vector3 velocity, bool walking, float jumpSpeed )
		{
			var speed = velocity.WithZ( 0 ).Length / Math.Max( 1, Speed );
			var fraction = speed.Remap( 0.34f, 0.95f, 0, 1 ).Clamp( 0, 1 );
			// CS2 ramps up running inaccuracy with the fourth root of the speed fraction.
			var result = Move * (walking ? fraction : MathF.Sqrt( MathF.Sqrt( fraction ) ));
			if ( jumpSpeed <= 0 ) return result;

			var vertical = MathF.Sqrt( MathF.Abs( velocity.z ) / jumpSpeed );
			return result + Math.Max( 0, float.Lerp( JumpApex, JumpInitial, (vertical - 0.25f) / 0.75f ) );
		}
	}

	float penalty;
	bool Alternate => Zoomed || Suppressed || Burst || Fanning;
	Accuracy Mode => Alternate ? AlternateAccuracy : PrimaryAccuracy;
	static Vector2 Degrees( float cone ) => Vector2.One * (2 * MathF.Asin( Math.Clamp( cone, 0, 1 ) ).RadianToDegree());

	[Property] public float RangeModifier { get; set; } = 1;

	static bool Airborne( PlayerController player ) => !player.IsOnGround && player.Mode is { AllowFalling: true };

	float Inaccuracy( Accuracy mode )
	{
		if ( !Owner.IsValid() ) return mode.Stand;
		var walking = Owner.RunByDefault == Input.Down( Owner.AltMoveButton );
		var movement = mode.Movement( Owner.Velocity, walking, Airborne( Owner ) ? Owner.JumpSpeed : 0 );
		return Math.Max( penalty, mode.Stance( Owner ) ) + movement;
	}

	public override Vector2 CurrentSpread => Degrees( Mode.Spread + Inaccuracy( Mode ) ) * SpreadScale;

	// A Zeus discharge always travels straight and reports a generic hit.
	ShotEffect Discharge( Ray aim )
	{
		var hit = BulletTrace( aim, Ballistics.Range, 0 ).Run();
		if ( hit.Hit ) ShootBullet( hit, Ballistics.Damage, 0, ["shock"], hitboxTags: false );
		return new ShotEffect( hit.EndPosition, hit.Hit, hit.Normal, hit.GameObject, hit.Surface );
	}

	ShotEffect[] FireBullets( Ray aim, Accuracy mode, float inaccuracy, int index )
	{
		var axes = Rotation.LookAt( aim.Forward );
		var volley = new ShotEffect[Ballistics.Pellets];
		int count = 0;
		var offsets = ShotOffsets( Game.Random.Next(), index, inaccuracy, mode.Spread );
		for ( int i = 0; i < offsets.Length; i++ )
		{
			var offset = offsets[i] * SpreadScale;
			var ray = aim with { Forward = (aim.Forward + axes.Right * offset.x + axes.Up * offset.y).Normal };
			TraceRound( ray, ref volley, ref count );
		}
		if ( count != volley.Length ) Array.Resize( ref volley, count );
		return volley;
	}

	void Shoot( Accuracy mode, double firedAt )
	{
		var index = RecoveredIndex( Time.NowDouble );
		var inaccuracy = Taser ? 0 : Inaccuracy( mode );
		var aim = Taser ? AimRay : AimAt( firedAt );
		ShotEffect[] volley = Taser ? [Discharge( aim )] : FireBullets( aim, mode, inaccuracy, (int)index );
		Kick( mode, index, firedAt );
		TimeSinceShoot = 0;

		// Dual Berettas use the second fire penalty on right-hand shots. Stance stays primary.
		var dual = WeaponModel is WeaponModel { Dual: true };
		penalty += dual && Rounds % 2 == 0 ? AlternateAccuracy.Fire : mode.Fire;
		var action = Gesture.Shoot;
		if ( Fanning ) action = Gesture.ShootAlt;
		else if ( dual )
		{
			action = Rounds switch
			{
				0 => Gesture.ShootRightLast,
				1 => Gesture.ShootLeftLast,
				var count => count % 2 != 0 ? Gesture.ShootLeft : Gesture.Shoot
			};
		}

		var accurate = inaccuracy < AccurateThreshold;
		// Include the boundary shot for observers. Only the shooter has the predicted magazine count.
		var lowAmmo = IsHeld && UsesAmmo && ClipMaxSize > 1 && Rounds <= ClipMaxSize / 5;
		PlayVolley( volley, aim.Position, action, accurate, lowAmmo );
	}

	float RecoveryTime( Accuracy mode )
	{
		if ( !Owner.IsValid() || Owner.Mode is MoveModeLadder ) return mode.RecoveryStand;
		if ( Airborne( Owner ) ) return mode.RecoveryCrouch * 4;

		// The recovery rate for this interval uses the whole recoil index at its start.
		return mode.Recovery( Owner.IsDucking, (int)RecoveredIndex( Time.NowDouble - Time.Delta ) );
	}

	protected override void OnFixedUpdate()
	{
		base.OnFixedUpdate();
		if ( !IsActive || !Owner.IsValid() ) return;
		// Recovery precedes input. Count a scope that returned between ticks,
		// but one returning exactly on this tick affects the next interval.
		var mode = resumeZoom > 0 && NextPrimaryFire < 0 && CanResumeZoom ? AlternateAccuracy : Mode;
		var target = mode.Stance( Owner ) + (IsReloading ? mode.Reload : 0);
		var recovery = RecoveryTime( mode );
		penalty = penalty <= target || recovery <= 0 ? target : target + (penalty - target) * MathF.Pow( 0.1f, Time.Delta / recovery );
	}

	void PlayerController.IEvents.OnLanded( float distance, Vector3 impactVelocity )
	{
		if ( !IsActive ) return;
		var impact = Mode.Land * Math.Max( -impactVelocity.z, 0 );
		penalty += impact;
		if ( IsProxy || impact <= 0 ) return;

		AdvanceRecoil( Time.NowDouble, landing: true );
		var pitch = MathF.Asin( Math.Min( impact, 1 ) ).RadianToDegree() * 0.2f;
		punch += new Vector2( pitch, pitch * Game.Random.Float( -0.1f, 0.1f ) );
	}
}
