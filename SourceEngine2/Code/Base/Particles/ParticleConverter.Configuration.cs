using Sandbox;
using System;
using System.Collections.Generic;
using System.Linq;
using KV = System.Collections.Generic.Dictionary<string, object>;

namespace SourceEngine2.Base;

sealed partial class ParticleConverter
{
	Dictionary<int, Vector3> constants = parent?.constants;

	// World-origin drivers supply constant inputs to this effect and its children.
	// Resolve them while building the prefab so instances only need the resulting settings.
	public void ConfigureInputs( string name, Dictionary<int, Vector3> inputs )
	{
		constants = inputs;
		if ( name is null ) return;
		var config = data.Entries( "m_controlPointConfigurations" ).FirstOrDefault( c =>
			string.Equals( c.Text( "m_name" ), name, StringComparison.OrdinalIgnoreCase ) );
		if ( config is null ) return;

		foreach ( var driver in config.Entries( "m_drivers" ) )
		{
			if ( driver.Text( "m_iAttachType" ) != "PATTACH_WORLDORIGIN" ) continue;
			constants ??= [];
			constants[driver.Index( "m_iControlPoint" )] = driver.Vector( "m_vecOffset" );
		}
	}

	float? ControlValue( KV input )
	{
		if ( constants is null || input.Text( "m_nType" ) != "PF_TYPE_CONTROL_POINT_COMPONENT" ||
			!constants.TryGetValue( input.Index( "m_nControlPoint" ), out var point ) ) return null;

		var axis = input.Index( "m_nVectorComponent" );
		if ( axis is < 0 or > 2 ) return null;
		var value = point[axis];
		return input.Text( "m_nMapType" ) switch
		{
			"PF_MAP_TYPE_DIRECT" => value,
			"PF_MAP_TYPE_CURVE" when ParticleData.Spline( input, 1 ) is { Length: > 0 } curve => curve.Evaluate( value ),
			"PF_MAP_TYPE_MULT" => value * input.Number( "m_flMultFactor", 1 ),
			"PF_MAP_TYPE_REMAP" => value.Remap( input.Number( "m_flInput0" ), input.Number( "m_flInput1", 1 ),
				input.Number( "m_flOutput0" ), input.Number( "m_flOutput1", 1 ) ),
			_ => null
		};
	}

	static ParticleFloat Scaled( ParticleFloat value, float factor )
	{
		if ( factor <= 0 ) return 0;
		if ( factor == 1 ) return value;
		if ( value.Type == ParticleFloat.ValueType.Curve )
		{
			var curve = value.CurveA;
			curve.ValueRange *= factor;
			value.CurveA = curve;
		}
		else value.Constants *= factor;
		return value;
	}
}
