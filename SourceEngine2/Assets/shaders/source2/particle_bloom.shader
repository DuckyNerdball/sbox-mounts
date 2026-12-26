#include "sbox/pass.slangh"
#include "sbox/post/shared.slangh"

Mode( Default );
Mode( Forward );

RenderState( DepthEnable, false );
RenderState( DepthWriteEnable, false );
RenderState( BlendEnable, true );
RenderState( SrcBlend, ONE );
RenderState( DstBlend, ONE );

float HaloMip < Attribute( "HaloMip" ); >;
Texture2D ParticleBloom < Attribute( "ParticleBloom" ); SrgbRead( false ); >;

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
	float3 core = ParticleBloom.SampleLevel( g_sTrilinearClamp, i.uv, HaloMip - 2 ).rgb;
	float3 halo = ParticleBloom.SampleLevel( g_sTrilinearClamp, i.uv, HaloMip ).rgb;
	// Combined intensity calibrated against paired effects-bloom captures.
	return float4( (core + halo) * 1.5, 0 );
}
