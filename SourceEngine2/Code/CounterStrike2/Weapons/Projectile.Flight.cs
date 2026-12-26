using Sandbox;

namespace SourceEngine2.CounterStrike2;

public sealed partial class Projectile
{
	// CS2 sweeps an axis-aligned hull twice per 64 Hz tick. The model tumbles
	// independently so its rotation can't change the contact point or trajectory.
	const float Step = 1f / 128;
	const float SmokeDelay = 78f / 64;
	const float SeparationSpeed = 1f / 32;
	internal static readonly Vector3 Hull = Vector3.One * 4;

	Vector3 velocity;
	Vector3 spin;
	float remainder;
	int steps, flightLimit;
	bool bounced, hitActor, atRest;
	byte smokeOffset;

	static readonly string[] IgnoredTags = ["trigger", "playerclip", "projectile"];
	static readonly string[] ActorTags = ["player", "playercontroller", "npc"];
	SceneTrace WorldTrace => Scene.Trace.WithoutTags( IgnoredTags ).WithoutTags( ActorTags );

	internal void Launch( Vector3 speed )
	{
		velocity = speed;
		var axis = WorldRotation.Right;
		WorldRotation *= Rotation.FromRoll( -20 );
		spin = WorldRotation.Inverse * axis * 1500;
	}

	bool AdvanceFlight()
	{
		remainder += Time.Delta;
		var trace = (hitActor ? WorldTrace : Scene.Trace.WithoutTags( IgnoredTags )).Size( Hull );
		if ( Attacker.IsValid() ) trace = trace.IgnoreGameObjectHierarchy( Attacker );
		var position = WorldPosition;
		while ( remainder >= Step && !atRest && steps < flightLimit )
		{
			remainder -= Step;
			var fall = Vector3.Down * (320 * Step);
			var end = position + (velocity + fall * 0.5f) * Step;
			velocity += fall;
			var start = position;
			var hit = trace.FromTo( position, end ).Run();
			position = hit.EndPosition;
			if ( hit.StartedSolid )
			{
				atRest = true;
				velocity = default;
				break;
			}
			if ( hit.Hit )
			{
				var actor = hit.GameObject?.GetComponentInParent<PlayerController>()?.GameObject
					?? hit.GameObject?.GetComponentInParent<Sandbox.Npcs.BaseNpc>()?.GameObject;
				if ( Incendiary && actor is null && hit.Normal.z >= Inferno.FloorNormal )
				{
					Ignite( position );
					return false;
				}
				if ( !hitActor && actor.IsValid() )
				{
					// CS2 grenades bounce off one player, then only collide with the environment.
					hitActor = true;
					trace = trace.WithoutTags( ActorTags );
					if ( Incendiary )
					{
						// Both fire grenades get four extra seconds from their original deadline.
						const int extension = 4;
						fuse = (double)fuse + extension;
						flightLimit += (int)(extension / Step);
					}
				}
				Rebound( hit, actor );
				if ( !atRest )
					position = trace.FromTo( position, position + velocity * (Step * (1 - hit.Fraction)) ).Run().EndPosition;
			}
			steps++;
			// Smoke checks speed once per server tick and blooms on the next one.
			// At the apex of a vertical throw it can trigger without touching the ground.
			if ( Kind == "smokegrenade" && flightLimit == int.MaxValue
				&& (atRest || (steps % 2 == 0 && steps * Step >= SmokeDelay && velocity.LengthSquared <= 0.1f * 0.1f)) )
			{
				smokeOffset = SmokeGrid.SourceOffset( position - start );
				flightLimit = steps + steps % 2 + 2;
				fuse = System.Math.Max( fuse, flightLimit * Step - fuse.Passed );
			}
			if ( steps % 2 != 0 || atRest ) continue;
			if ( spin.LengthSquared > 0 )
			{
				if ( !bounced && spin.Normal.Dot( Vector3.Right ) < 0.995f )
					spin = Vector3.Lerp( spin.Normal, Vector3.Right, 0.03f ).Normal * spin.Length;
				spin *= 0.995f;
				WorldRotation *= Rotation.FromAxis( spin.Normal, spin.Length / 64 );
			}
		}
		WorldPosition = position;
		return true;
	}

	void Rebound( in SceneTraceResult hit, GameObject actor )
	{
		bounced = true;
		var normal = hit.Normal;
		if ( actor?.GetComponent<IDamageable>() is { } victim )
		{
			var info = new DamageInfo( 2, Attacker.IsValid() ? Attacker : GameObject, GameObject ) { Origin = WorldPosition, Position = hit.HitPosition };
			ApplyDamage( victim, info );
		}
		if ( velocity.LengthSquared >= 50 * 50 ) Bounce( hit.HitPosition );
		// Repeated throws randomize the spin rate, around the axis across the impact plane.
		var axis = normal.Cross( velocity.Normal );
		spin = WorldRotation.Inverse * axis * (-normal.Dot( velocity ) * Game.Random.Float( 8, 16 ));
		velocity = (Vector3.Reflect( velocity, normal ) + normal * SeparationSpeed) * (actor.IsValid() ? 0.3f : 0.45f);
		if ( normal.z > 0.7f )
		{
			if ( velocity.LengthSquared < 20 * 20 )
			{
				atRest = true;
				velocity = default;
				return;
			}
			// Fast, steep impacts lose additional energy along the floor.
			if ( velocity.LengthSquared > 96000 )
				velocity *= 1 - (velocity.Normal.Dot( normal ) - 0.5f).Clamp( 0, 0.5f );
		}
	}
}
