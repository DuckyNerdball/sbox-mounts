using Sandbox;
using System.Linq;
using ParticleSnapshot = SourceEngine2.Formats.ParticleSnapshot;

namespace SourceEngine2.Base;

sealed partial class ParticleConverter
{
	int ConfigurePointCloud( GameObject go, ParticleEffect effect )
	{
		if ( data.Text( "m_hSnapshot" ) is not { } path || content.ReadDependency( path ) is not { } bytes ) return 0;
		var snapshot = new ParticleSnapshot( bytes );
		ParticlePointCloud cloud = null;
		var skinned = initializers.FirstOrDefault( op => op.Text( "_class" ) == "C_INIT_InitSkinnedPositionFromCPSnapshot" );
		if ( skinned is not null && snapshot.Vectors( "position" ) is { } points )
		{
			cloud = go.AddComponent<ParticlePointCloud>();
			if ( skinned.Flag( "m_bSetRadius" ) ) cloud.Sizes = snapshot.Scalars( "radius", 2 );
			if ( skinned.Flag( "m_bCopyAlpha" ) ) cloud.Opacities = snapshot.Scalars( "opacity" );
			if ( cloud.Opacities is not null ) effect.ApplyAlpha = false;

			var burst = data.Entries( "m_Emitters" ).FirstOrDefault( e => e.Text( "_class" ) == "C_OP_InstantaneousEmitter" );
			if ( burst is not null && snapshot.RigidBones() is { } bones )
			{
				var skin = go.AddComponent<ParticleSkin>();
				skin.Positions = points;
				skin.Bones = bones;
				skin.PerFrame = burst.Index( "m_nMaxEmittedPerFrame" );
				skin.Delay = burst.Number( "m_flStartTime" );
				if ( operators.Any( op => op.Text( "_class" ) == "C_OP_MovementSkinnedPositionFromCPSnapshot" ) ) effect.LocalSpace = 1;
			}
			else cloud.Positions = points;
		}

		foreach ( var op in initializers )
		{
			if ( op.Text( "_class" ) != "C_INIT_InitFromCPSnapshot" || op.Index( "m_nControlPointNumber" ) != data.Index( "m_nSnapshotControlPoint" ) ) continue;
			cloud ??= go.AddComponent<ParticlePointCloud>();
			cloud.ControlPoint = op.Index( "m_nControlPointNumber" );
			cloud.Shuffle |= op.Flag( "m_bRandom" );
			cloud.Reverse |= op.Flag( "m_bReverse" );
			var source = op.Index( "m_nAttributeToRead" );
			switch ( op.Index( "m_nAttributeToWrite" ) )
			{
				case 0:
					cloud.Positions = snapshot.Vectors( source == 17 ? "scratch_vec" : source == 6 ? "color" : "position" );
					break;
				case 1 when source == 1:
					cloud.Lifetimes = snapshot.Scalars( "lifespan" );
					break;
				case 2:
					cloud.Velocities = snapshot.Vectors( source == 0 ? "position" : source == 2 ? "velocity" : "scratch_vec" );
					break;
				case 3: cloud.Sizes = snapshot.Scalars( source == 18 ? "scratch_float" : "radius", 2 ); break;
				case 6:
					cloud.Colors = snapshot.Vectors( "color" );
					if ( cloud.Colors is not null ) effect.ApplyColor = false;
					break;
				case 7:
					cloud.Opacities = snapshot.Scalars( "opacity" );
					if ( cloud.Opacities is not null ) effect.ApplyAlpha = false;
					break;
				case 21: cloud.Normals = snapshot.Vectors( "normal" ); break;
			}
		}
		if ( cloud is not null )
			cloud.Stationary = initializers.Any( op => op.Text( "_class" ) == "C_INIT_VelocityFromNormal" )
				&& !operators.Any( op => op.Text( "_class" ) == "C_OP_BasicMovement" );
		if ( cloud?.Lifetimes is { } lifetimes ) ScaleLifetimes( lifetimes );
		return snapshot.Count;
	}

	void ScaleLifetimes( float[] lifetimes )
	{
		foreach ( var op in initializers )
		{
			if ( op.Text( "_class" ) != "C_INIT_InitFloat" || op.Index( "m_nOutputField", 3 ) != 1
				|| op.Text( "m_nSetMethod" ) != "PARTICLE_SET_SCALE_INITIAL_VALUE" ) continue;
			var value = op.Input( "m_InputValue" );
			if ( value.Text( "m_nType" ) != "PF_TYPE_PARTICLE_FLOAT" || value.Index( "m_nScalarAttribute" ) != 1 ) continue;
			var curve = ParticleData.Spline( value, 1 );
			if ( curve.Length == 0 ) continue;
			for ( int i = 0; i < lifetimes.Length; i++ ) lifetimes[i] *= curve.Evaluate( lifetimes[i] );
		}
	}
}
