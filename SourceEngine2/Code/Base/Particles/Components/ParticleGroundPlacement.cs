using Sandbox;

namespace SourceEngine2.Base;

[Hide]
sealed class ParticleGroundPlacement : ParticleController
{
	public enum TraceMiss { TraceEnd, KeepPosition, Kill }
	public enum TraceSet { All, Static, StaticAndKeyframed }

	[Property] public TraceSet Targets { get; set; }

	[Property] public TraceMiss OnMiss { get; set; }
	[Property] public float Distance { get; set; } = 128;
	[Property] public bool OffsetOnHitOnly { get; set; }
	[Property] public float Offset { get; set; }
	[Property] public float RadiusOffset { get; set; }
	[Property] public bool AlignToNormal { get; set; }
	[Property] public bool TraceAlongNormal { get; set; }

	protected override void OnParticleCreated( Particle p )
	{
		var direction = TraceAlongNormal ? -p.Angles.Forward : Vector3.Down;
		var end = p.Position + direction * Distance;
		var trace = Scene.Trace.Ray( p.Position, end );
		if ( Targets != TraceSet.All ) trace = trace.IgnoreDynamic();
		if ( Targets == TraceSet.Static ) trace = trace.IgnoreKeyframed();
		var hit = trace.Run();
		if ( hit.StartedSolid || (!hit.Hit && OnMiss != TraceMiss.TraceEnd) )
		{
			if ( OnMiss == TraceMiss.Kill ) p.Kill();
			return;
		}

		var position = hit.Hit ? hit.EndPosition : end;
		if ( hit.Hit || !OffsetOnHitOnly )
			position += (hit.Hit ? hit.Normal : -direction) * (Offset + p.StartScale * 0.5f * RadiusOffset);

		p.StartPosition = p.Position = position;
		if ( hit.Hit && AlignToNormal ) p.StartAngles = p.Angles = Rotation.LookAt( hit.Normal ).Angles();
	}
}
