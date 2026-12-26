using Sandbox;
using SourceEngine2.Formats;
using System.Collections.Generic;
using System.Linq;
using KV = System.Collections.Generic.Dictionary<string, object>;

namespace SourceEngine2.Base;

sealed partial class ParticleConverter
{
	Dictionary<int, GameObject> points;

	// Keep the emitter below its own ParticleEffect. Only create anchors that are actually referenced.
	GameObject Point( int index )
	{
		if ( index <= 0 ) return Root;
		points ??= [];
		if ( points.TryGetValue( index, out var point ) ) return point;

		var offset = PointOffset( index );
		point = new GameObject( Root, true, offset.HasValue ? $"Offset {index}" : $"cpoint{index}" );
		point.LocalPosition = offset ?? Vector3.Zero;
		if ( index == 1 && !offset.HasValue ) point.AddComponent<ParticleTarget>();
		points.Add( index, point );
		return point;
	}

	Vector3? PointOffset( int index )
	{
		Vector3? result = null;
		foreach ( var op in data.Entries( "m_PreEmissionOperators" ) )
		{
			var count = op.Text( "_class" ) switch
			{
				"C_OP_SetSingleControlPointPosition" => 1,
				"C_OP_SetControlPointPositions" => 4,
				_ => 0
			};
			if ( op.Flag( "m_bUseWorldLocation" ) ) continue;
			for ( int i = 1; i <= count; i++ )
			{
				if ( op.Index( $"m_nCP{i}", i ) != index ) continue;
				var key = $"m_vecCP{i}Pos";
				if ( op.ContainsKey( key ) && op.Input( key ).Text( "m_nType" ) is null or "PVEC_TYPE_LITERAL" )
					result = op.Vector( key );
			}
		}
		return result ?? parent?.PointOffset( index );
	}

	void AddPath( KV op )
	{
		var path = op.Input( "m_PathParams" );
		var line = Root.AddComponent<ParticlePath>();
		line.Start = Point( path.Index( "m_nStartControlPointNumber" ) );
		line.End = Point( path.Index( "m_nEndControlPointNumber" ) );
		line.StartOffset = path.Vector( "m_vStartPointOffset" );
		line.EndOffset = path.Vector( "m_vEndOffset" );
		if ( line.Start == Root && line.End.GetComponent<ParticleTarget>( true ) is { } target )
		{
			target.Path = line;
			foreach ( var init in initializers )
			{
				if ( init.Text( "_class" ) != "C_INIT_InitFloat" || init.Index( "m_nOutputField", 3 ) != 1 ) continue;
				if ( DistanceCurve( init.Input( "m_InputValue" ) ) is not { } curve ) continue;
				if ( init.Text( "m_nSetMethod" ) == "PARTICLE_SET_SCALE_INITIAL_VALUE" ) line.LifetimeScale = curve;
				else line.Lifetime = curve;
			}

			var burst = data.Entries( "m_Emitters" ).FirstOrDefault( e => e.Text( "_class" ) == "C_OP_InstantaneousEmitter" );
			var input = burst.Input( "m_nParticlesToEmit" );
			if ( op.Input( "m_flNumToAssign" ) is not null && DistanceCurve( input ) is { } count )
			{
				line.Count = count;
				var spline = input.Input( "m_Curve" );
				var min = spline.Items( "m_vDomainMins" );
				var max = spline.Items( "m_vDomainMaxs" );
				if ( min.Length > 1 && max.Length > 1 )
					line.CountBounds = new( System.Convert.ToSingle( min[1] ), System.Convert.ToSingle( max[1] ) );
			}
		}
		line.Radius = op.Number( "m_fMaxDistance" );
		if ( op.Text( "_class" ) == "C_INIT_CreateSequentialPathV2" )
		{
			line.Steps = op.Index( "m_flNumToAssign", Effect.MaxParticles );
			line.Loop = op.Flag( "m_bLoop", true );
		}
	}

	// Fold the distance control point and its reader into a single curve in world units.
	Curve? DistanceCurve( KV input )
	{
		if ( input.Text( "m_nType" ) != "PF_TYPE_CONTROL_POINT_COMPONENT" ) return null;
		var remap = data.Entries( "m_PreEmissionOperators" ).LastOrDefault( op =>
			op.Text( "_class" ) == "C_OP_DistanceBetweenCPsToCP" && op.Index( "m_nStartCP" ) == 0 && op.Index( "m_nEndCP", 1 ) == 1
			&& op.Index( "m_nOutputCP", 2 ) == input.Index( "m_nControlPoint" ) && op.Index( "m_nOutputCPField" ) == input.Index( "m_nVectorComponent" ) );
		if ( remap is null ) return null;

		var min = remap.Number( "m_flInputMin" );
		var max = remap.Number( "m_flInputMax", 128 );
		var low = remap.Number( "m_flOutputMin" );
		var high = remap.Number( "m_flOutputMax", 1 );
		if ( high == low || min == max ) return null;
		float Distance( float value ) => min + (max - min) * (value - low) / (high - low);

		var curve = Curve.Linear;
		switch ( input.Text( "m_nMapType" ) )
		{
			case "PF_MAP_TYPE_CURVE":
				curve = ParticleData.Spline( input, 1 );
				curve.TimeRange = new( Distance( 0 ), Distance( 1 ) );
				break;
			case "PF_MAP_TYPE_REMAP":
				curve.TimeRange = new( Distance( input.Number( "m_flInput0" ) ), Distance( input.Number( "m_flInput1", 1 ) ) );
				curve.ValueRange = new( input.Number( "m_flOutput0" ), input.Number( "m_flOutput1", 1 ) );
				break;
			default:
				curve.TimeRange = new( min, max );
				curve.ValueRange = new( low, high );
				break;
		}
		return curve;
	}

	void Inherit( KV op )
	{
		var spawn = op.Text( "_class" ) == "C_INIT_CreateFromParentParticles";
		var field = spawn ? 0 : op.Index( "m_nFieldOutput", 3 );
		if ( field is not (0 or 2 or 3 or 6 or 21) ) return;
		var source = Root.GetOrAddComponent<ParticleInheritance>();
		source.Source = parent.Effect;
		source.Randomize = op.Flag( "m_bRandomDistribution" );
		source.Stride = op.Index( "m_nIncrement", 1 );
		if ( spawn ) source.VelocityScale = op.Number( "m_flVelocityScale" );
		switch ( field )
		{
			case 0: source.Position = true; break;
			case 2:
				if ( operators.Any( o => o.Text( "_class" ) == "C_OP_BasicMovement" ) || data.Entries( "m_Children" ).Any() )
					source.VelocityScale = op.Number( "m_flScale", 1 );
				break;
			case 3: source.Size = op.Number( "m_flScale", 1 ); break;
			case 6:
				source.Tint = op.Number( "m_flScale", 1 );
				Effect.ApplyColor = false;
				break;
			case 21: source.Orientation = true; break;
		}
	}
}
