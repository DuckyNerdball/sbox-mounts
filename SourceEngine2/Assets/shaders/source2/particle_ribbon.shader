// HEADER: Description = "Source 2 animated particle ribbon";

#include "sbox/pass.slangh"
Mode( Forward );
#include "sbox/shared.slangh"

struct VertexInput
{
	float3 Position : POSITION < Semantic( None ); >;
	float4 Color : COLOR0 < Semantic( None ); >;
	float2 UV : TEXCOORD0 < Semantic( None ); >;
};

struct PixelInput
{
	float4 Position : SV_Position;
	float3 WorldPosition : TEXCOORD0;
	float2 UV : TEXCOORD1;
	float4 Color : COLOR0;
};

#if ( PROGRAM == VFX_PROGRAM_VS )
[shader( "vertex" )] PixelInput MainVs( VertexInput v )
{
	PixelInput i;
	i.Position = Position3WsToPs( v.Position );
	i.WorldPosition = v.Position;
	i.Color = v.Color;
	i.UV = v.UV;
	return i;
}
#endif

#if ( PROGRAM == VFX_PROGRAM_PS )
DynamicCombo( D_BLEND, 0..1, Sys( ALL ) );
BoolAttribute( translucent, true );
CreateInputTexture2D( TextureColor, Srgb, 8, "", "_color", "Material", Default4( 1, 1, 1, 1 ) );
Texture2D g_tColor < Channel( RGBA, Box( TextureColor ), Srgb ); SrgbRead( true ); OutputFormat( BC7 ); >;
float4 g_vSheet < Default4( 0, 0, 0, 0 ); >;
float2 g_vSequence < Default2( 0, 0 ); >;
float2 g_vDetail < Default2( 0, 0 ); >;
float4 g_vTint < Default4( 1, 1, 1, 1 ); >;
float g_DepthFeather < Attribute( "g_DepthFeather" ); >;

RenderState( CullMode, NONE );
RenderState( DepthWriteEnable, false );
RenderState( BlendEnable, true );
RenderState( SrcBlend, SRC_ALPHA );
#if D_BLEND
	RenderState( DstBlend, ONE );
#else
	RenderState( DstBlend, INV_SRC_ALPHA );
#endif

float4 SampleRibbon( float2 uv )
{
	float2 a, b;
	float blend;
	Sheet::Blended( g_vSheet, g_vSequence.x, g_vSequence.y, float2( uv.x, frac( uv.y ) ), a, b, blend );
	return lerp( g_tColor.SampleLevel( g_sBilinearClamp, a, 0 ), g_tColor.SampleLevel( g_sBilinearClamp, b, 0 ), blend );
}

[shader( "pixel" )] float4 MainPs( PixelInput i ) : SV_Target0
{
	float4 color = SampleRibbon( i.UV );
	if ( g_vDetail.y > 0 )
	{
		float4 detail = SampleRibbon( float2( i.UV.x, i.UV.y * g_vDetail.x ) );
		color.rgb *= lerp( 1.0, 2.0 * detail.rgb, detail.a * g_vDetail.y );
	}
	if ( g_DepthFeather > 0 )
		color.a *= saturate( distance( Depth::GetWorldPosition( i.Position.xy ), i.WorldPosition ) / g_DepthFeather );
	float4 tint = i.Color * g_vTint;
	return color * float4( SrgbGammaToLinear( tint.rgb ), tint.a );
}
#endif
