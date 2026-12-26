using Sandbox;
using System.Linq;

namespace SourceEngine2.CounterStrike2;

[Hide]
public sealed class BombSite : Component
{
	[Property] public string DamagePath { get; set; }
	[Property] public bool IsSiteB { get; set; }

	internal static bool CanPlant( PlayerController player, out BombSite site )
	{
		site = null;
		if ( !player.IsValid() || !player.IsOnGround ) return false;
		var ground = player.GroundObject;
		if ( ground.IsValid() && (ground.GetComponentInParent<PlayerController>().IsValid()
			|| ground.GetComponentInParent<Rigidbody>() is { MotionEnabled: true }) ) return false;

		// Sandbox levels without authored sites still allow planting on solid ground.
		var restricted = false;
		foreach ( var target in player.Scene.GetAll<BombSite>() )
		{
			restricted = true;
			var trigger = target.GetComponent<ModelCollider>();
			if ( !trigger.IsValid() || !trigger.Touching.Contains( player.BodyCollider ) && !trigger.Touching.Contains( player.FeetCollider ) ) continue;
			site = target;
			return true;
		}
		return !restricted;
	}

	internal bool TryGetDamage( out BombDamage data, out int index )
	{
		data = GameResource.Load<BombDamage>( DamagePath );
		var center = LocalTransform.PointToWorld( GetComponent<ModelCollider>().Model.PhysicsBounds.Center );
		index = data is { IsError: false } ? data.FindSite( center ) : -1;
		return index >= 0;
	}
}
