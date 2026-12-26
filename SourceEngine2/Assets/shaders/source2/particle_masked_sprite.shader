// HEADER: Description = "Source 2 masked particle sheet";

#include "sbox/pass.slangh"
Mode( Forward );
#include "sbox/shared.slangh"

DynamicCombo( D_MOTION, 0..1, Sys( ALL ) );

struct VertexInput
{
	float3 Position : POSITION < Semantic( None ); >;
	float4 Color : COLOR0 < Semantic( None ); >;
	float4 SheetUV : TEXCOORD0 < Semantic( None ); >;
	float4 MaskUV : TEXCOORD1 < Semantic( None ); >;
};

struct PixelInput
{
	float4 Position : SV_Position;
	float3 WorldPosition : TEXCOORD0;
	nointerpolation float4 Frames : TEXCOORD1;
	nointerpolation float4 FrameEnd : TEXCOORD5;
	float2 LocalUV : TEXCOORD6;
	float3 MaskUV : TEXCOORD2;
	float Blend : TEXCOORD3;
#if D_MOTION
	float4 MotionUV : TEXCOORD4;
#endif
	float4 Color : COLOR0;
};

#if ( PROGRAM == VFX_PROGRAM_VS )
float g_flTailAlpha < Attribute( "TailAlpha" ); >;
float2 g_vMaskScale < Attribute( "MaskScale" ); >;
float4 g_vSheetData < Attribute( "SheetData" ); >;
float4 g_vSheetUV < Attribute( "SheetUV" ); >;
#if D_MOTION
float4 g_vMotionData < Attribute( "MotionData" ); >;
#endif

[shader( "vertex" )] PixelInput MainVs( VertexInput v )
{
	PixelInput i;
	i.Position = Position3WsToPs( v.Position );
	i.WorldPosition = v.Position;
	i.Color = v.Color;
	i.Color.a *= lerp( 1.0, g_flTailAlpha, v.SheetUV.y );
	i.LocalUV = v.SheetUV.xy * g_vSheetUV.xy + g_vSheetUV.zw;
	float unused;
	Sheet::Blended( g_vSheetData, v.SheetUV.z, v.SheetUV.w, float2( 0, 0 ), i.Frames.xy, i.Frames.zw, i.Blend );
	Sheet::Blended( g_vSheetData, v.SheetUV.z, v.SheetUV.w, float2( 1, 1 ), i.FrameEnd.xy, i.FrameEnd.zw, unused );
#if D_MOTION
	// The motion texture has its own packing, even for identical frame counts.
	Sheet::Blended( g_vMotionData, v.SheetUV.z, v.SheetUV.w, v.SheetUV.xy, i.MotionUV.xy, i.MotionUV.zw, unused );
#endif
	float s, c;
	sincos( v.MaskUV.w, s, c );
	i.MaskUV.z = v.MaskUV.z;
	i.MaskUV.xy = mul( float2x2( c, -s, s, c ), (v.SheetUV.xy - 0.5) * g_vMaskScale ) * v.MaskUV.z + v.MaskUV.xy + 0.5;
	return i;
}
#endif

#if ( PROGRAM == VFX_PROGRAM_PS )
DynamicCombo( D_BLOOM, 0..1, Sys( ALL ) );
DynamicCombo( D_MODE, 0..4, Sys( ALL ) );
BoolAttribute( translucent, true );
RenderState( CullMode, NONE );
RenderState( DepthWriteEnable, false );
#if D_BLOOM
	RenderState( DepthEnable, false );
#endif
RenderState( BlendEnable, true );
RenderState( SrcBlend, SRC_ALPHA );
#if D_MODE == 1 && !D_BLOOM
	RenderState( DstBlend, INV_SRC_ALPHA );
#else
	RenderState( DstBlend, ONE );
#endif

Texture2D g_tSheet < Attribute( "Sheet" ); SrgbRead( true ); >;
Texture2D g_tLookup < Attribute( "Lookup" ); SrgbRead( true ); >;
Texture2D g_tMask < Attribute( "Mask" ); SrgbRead( true ); >;
#if D_MOTION
Texture2D g_tMotion < Attribute( "Motion" ); SrgbRead( false ); >;
float2 g_vMotionScale < Attribute( "MotionScale" ); >;
#endif
float4 g_vTint < Attribute( "Tint" ); >;
float g_flMaskBlend < Attribute( "MaskBlend" ); >;
float g_flMaskUsesSheetAlpha < Attribute( "MaskUsesSheetAlpha" ); >;
float g_flRgbAlpha < Attribute( "RgbAlpha" ); >;
float g_flLookupBlend < Attribute( "LookupBlend" ); >;
float g_flLookupTransition < Attribute( "LookupTransition" ); >;
float g_flReplaceColor < Attribute( "ReplaceColor" ); >;
float g_flLookupRgbOnly < Attribute( "LookupRgbOnly" ); >;
float g_flDesaturation < Attribute( "Desaturation" ); >;
float2 g_vSoftEdges < Attribute( "SoftEdges" ); >;
float g_flDepthFeather < Attribute( "DepthFeather" ); >;

#if D_MODE == 2
float3 ApplyLookup( float4 color, float row, float amount )
{
	// RGBA lookups read premultiplied colour in display space. RGB reads the colour alone.
	float3 input = SrgbLinearToGamma( color.rgb * lerp( color.a, 1.0, g_flLookupRgbOnly ) );
	float value = dot( input, float3( 0.2125, 0.7154, 0.0721 ) );
	float3 ramp = g_tLookup.Sample( g_sBilinearClamp, float2( value, row ) ).rgb;
	return lerp( color.rgb, lerp( color.rgb * ramp, ramp, g_flReplaceColor ), amount );
}

float4 ZoomMask( float2 uv, float time )
{
	// Crossfade centred copies of the tile as the zoom wraps back to its starting scale.
	float phase = frac( time );
	float t = phase / (0.6 + 0.4 * phase);
	float2 center = uv - 0.5;
	float4 a = g_tMask.Sample( g_sBilinearWrap, center * lerp( 1.0, 0.0625, t ) + 0.5 );
	float4 b = g_tMask.Sample( g_sBilinearWrap, center * lerp( 4.0, 1.0, t ) + 0.5 );
	return lerp( a, b, t * t );
}
#endif

[shader( "pixel" )] float4 MainPs( PixelInput i ) : SV_Target0
{
	float2 pixel = i.Position.xy;
#if D_BLOOM
	// Bloom has no depth attachment. Test the card against the full-resolution scene.
	pixel = pixel * 2 + g_vViewportOffset;
	if ( Depth::GetNormalized( pixel ) > i.Position.z ) discard;
#endif
	// Clamp inside each animated frame. Clamping the whole atlas can pull in a neighbouring flame.
	float4 uv = lerp( i.Frames, i.FrameEnd, i.LocalUV.xyxy );
#if D_MOTION
	// Sample one velocity at the display time so the two frames stay aligned.
	float2 a = g_tMotion.Sample( g_sBilinearClamp, i.MotionUV.xy ).ga;
	float2 b = g_tMotion.Sample( g_sBilinearClamp, i.MotionUV.zw ).ga;
	float2 flow = (lerp( a, b, i.Blend ) * 2 - 1) * g_vMotionScale;
	uv.xy -= flow * i.Blend;
	uv.zw += flow * (1 - i.Blend);
#endif
	uv = clamp( uv, i.Frames, i.FrameEnd );
	float4 color = lerp( g_tSheet.Sample( g_sBilinearClamp, uv.xy ), g_tSheet.Sample( g_sBilinearClamp, uv.zw ), i.Blend );
#if D_MODE < 2
	float mask = g_tMask.Sample( g_sBilinearWrap, i.MaskUV.xy ).a;
#endif
#if D_MODE == 1
	color.a = saturate( color.a - mask * g_flMaskBlend );
#elif D_MODE == 3
	color = float4( 1, 1, 1, color.r );
	i.Color.rgb = SrgbGammaToLinear( i.Color.rgb );
#elif D_MODE == 2 || D_MODE == 4
	color.a = lerp( color.a, dot( color.rgb, float3( 0.299, 0.587, 0.114 ) ), g_flRgbAlpha );
#if D_MODE == 2
	color.rgb = ApplyLookup( color, 0.25, g_flLookupBlend );
	if ( g_flLookupTransition > 0 )
		color.rgb = ApplyLookup( color, 0.75, g_flLookupTransition );
	if ( g_flMaskBlend > 0 )
	{
		float4 mask = ZoomMask( i.LocalUV, i.MaskUV.z );
		// RGB_A combines the mask's RGB with the alpha of the preceding layers.
		mask.a = lerp( mask.a, color.a, g_flMaskUsesSheetAlpha );
		color = max( 0, color - mask * g_flMaskBlend );
	}
#endif
#elif D_MODE == 0
	// RGB_A_RGBALPHA uses sheet luminance as coverage. The lookup supplies the colour.
	float intensity = dot( color.rgb, float3( 0.299, 0.587, 0.114 ) );
	color = float4( 1, 1, 1, intensity * saturate( lerp( 1.0, mask, g_flMaskBlend ) ) );
#endif
	// For distance-field sheets the coverage channel stores distance, not opacity.
	if ( g_vSoftEdges.y > g_vSoftEdges.x )
		color.a = smoothstep( g_vSoftEdges.x, g_vSoftEdges.y, color.a );
	if ( g_flDepthFeather > 0 )
		color.a *= saturate( distance( Depth::GetWorldPosition( pixel ), i.WorldPosition ) / g_flDepthFeather );
	color.rgb = lerp( color.rgb, dot( color.rgb, float3( 0.2125, 0.7154, 0.0721 ) ).xxx, g_flDesaturation );
	return color * i.Color * g_vTint;
}
#endif
