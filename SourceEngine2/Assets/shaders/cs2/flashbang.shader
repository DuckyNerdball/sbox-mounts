#include "sbox/pass.slangh"
#include "sbox/post/shared.slangh"
#include "sbox/math.slangh"
#include "sbox/post/common.slangh"

Mode( Default );
Mode( Forward );

RenderState( BlendEnable, true );
RenderState( SrcBlend, ONE );
RenderState( DstBlend, INV_SRC_ALPHA );

Texture2D FlashFrame < Attribute( "FlashFrame" ); SrgbRead( false ); >;
float3 FlashWeights < Attribute( "FlashWeights" ); >;

struct VertexInput
{
	float3 position : POSITION < Semantic( PosXyz ); >;
	float2 uv : TEXCOORD0 < Semantic( LowPrecisionUv ); >;
};

struct PixelInput
{
	float4 position : SV_Position;
	float2 uv : TEXCOORD0;
};

[shader( "vertex" )]
PixelInput MainVs( VertexInput i )
{
	PixelInput o;
	o.position = float4( i.position.xy, 0, 1 );
	o.uv = i.uv;
	return o;
}

[shader( "pixel" )]
float4 MainPs( PixelInput i ) : SV_Target0
{
	float3 frame = FlashFrame.SampleLevel( g_sTrilinearClamp, i.uv, 0 ).rgb;
	// Store the highlights once. Subsequent frames add them and the white flash to the live view.
	if ( FlashWeights.z > 0 ) return float4( pow( SrgbGammaToLinear( saturate( frame ) ), 2.2 ), 1 );
	return float4( frame * FlashWeights.x + FlashWeights.y, 0 );
}
