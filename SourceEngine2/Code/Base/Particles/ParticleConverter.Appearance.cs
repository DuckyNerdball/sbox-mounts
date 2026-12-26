using Sandbox;
using Sandbox.Mounting;
using SourceEngine2.Formats;
using System;
using System.Linq;
using System.Collections.Generic;
using KV = System.Collections.Generic.Dictionary<string, object>;
using static SourceEngine2.Base.ParticleData;

namespace SourceEngine2.Base;

sealed partial class ParticleConverter
{
	// Compiled particle files omit both defaults independently, including an enabled 15-unit fade.
	static float DepthFeather( KV renderer ) => renderer.Text( "m_nFeatheringMode" ) is
		"PARTICLE_DEPTH_FEATHERING_ON_REQUIRED" or "PARTICLE_DEPTH_FEATHERING_ON_OPTIONAL"
		? renderer.Number( "m_flFeatheringMaxDist", 15 ) : 0;

	Color SpriteTint( KV renderer )
	{
		var rgb = renderer.Vector( "m_vecColorScale", renderer.Vector( "m_ColorScale", Vector3.One * 255 ) / 255 );
		return new( rgb.x, rgb.y, rgb.z, ControlValue( renderer.Input( "m_flAlphaScale" ) ) ?? renderer.Number( "m_flAlphaScale", 1 ) );
	}

	void ConfigureSpriteAppearance( ParticleEffect effect, KV renderer )
	{
		effect.Brightness = renderer.Value( "m_flOverbrightFactor", 1 );
		effect.Tint = SpriteTint( renderer );
		effect.SheetSequence = renderer.Text( "_class" ) is "C_OP_RenderSprites" or "C_OP_RenderTrails" or "C_OP_RenderRopes";
		effect.SequenceId = data.Index( "m_nConstantSequenceNumber" );
		effect.SequenceSpeed = renderer.Text( "m_nAnimationType" ) == "ANIMATION_TYPE_MANUAL_FRAMES" ? 0 : renderer.Value( "m_flAnimationRate", 0.1f );
		effect.SequenceTime = 0;
		effect.SnapToFrame = !renderer.Flag( "m_bBlendFramesSeq0", true );
		effect.SequenceFitToLifetime = renderer.Text( "m_nAnimationType" ) == "ANIMATION_TYPE_FIT_LIFETIME";
	}

	internal static IEnumerable<KV> SheetLookups( KV renderer ) => renderer.Entries( "m_vecTexturesInput" ).Where( layer =>
		layer.Flag( "m_bEnabled", true ) && layer.Flag( "m_bReplaceTextureWithGradient" )
		&& layer.Text( "m_nTextureType" ) == "SPRITECARD_TEXTURE_1D_COLOR_LOOKUP" );

	// Several layers can share one motion texture. Read its signed displacement
	// once during prefab conversion. The texture itself still streams from the mount.
	Dictionary<string, short> motionDistances;

	short MotionDistance( string file )
	{
		if ( parent is not null ) return parent.MotionDistance( file );
		motionDistances ??= [];
		if ( motionDistances.TryGetValue( file, out var pixels ) ) return pixels;
		return motionDistances[file] = content.ReadDependency( file ) is { } bytes
			? TextureLoader.MotionDistance( CompiledResource.Read( bytes ).GetBlock( "DATA" ) ) : (short)0;
	}

	void ConfigureMotionSheet( ParticleMaskedSprite.Layer layer, KV renderer )
	{
		var input = renderer.Entries( "m_vecTexturesInput" ).FirstOrDefault( t =>
			t.Flag( "m_bEnabled", true ) && t.Text( "m_nTextureType" ) == "SPRITECARD_TEXTURE_ANIMMOTIONVEC" );
		var file = input.Text( "m_hTexture" );
		if ( content.FindDependency( file, ResourceType.Texture ) is not { } path ) return;
		var distance = MotionDistance( file );
		if ( distance == 0 ) return;
		var motion = Texture.Load( path, false );
		if ( !motion.IsValid() || motion.IsError || motion.SequenceCount != layer.Sheet.SequenceCount ) return;
		for ( int i = 0; i < motion.SequenceCount; i++ )
			if ( motion.GetSequenceFrameCount( i ) != layer.Sheet.GetSequenceFrameCount( i ) ) return;

		layer.Motion = motion;
		layer.MotionDistance = distance;
	}

	GameObject EffectRoot => parent?.EffectRoot ?? Root;

	// Each bloom card has its own material and geometry but follows the same particles.
	bool AddBloom( ParticleEffect effect, KV renderer )
	{
		if ( renderer.Text( "_class" ) is not ("C_OP_RenderSprites" or "C_OP_RenderTrails") ) return false;
		if ( content.FindDependency( TextureName( renderer ), ResourceType.Texture ) is not { } path ) return false;
		if ( BloomLayer( renderer, path ) is not { } layer ) return false;
		// A bloom-only effect has no base renderer to consume the material tint.
		if ( renderer == renderers[0] )
		{
			effect.Tint = Color.White;
			effect.Brightness = 1;
		}
		EffectRoot.GetOrAddComponent<ParticleBloom>().Cards.Add( new() { Source = effect, Layer = layer } );
		return true;
	}

	ParticleMaskedSprite.Layer BloomLayer( KV renderer, string path )
	{
		var input = renderer.Entries( "m_vecTexturesInput" ).FirstOrDefault( t => t.Flag( "m_bEnabled", true ) );
		if ( input.Text( "m_nTextureChannels" ) == "SPRITECARD_TEXTURE_CHANNEL_MIX_RALPHA" )
			return RedAlphaLayer( renderer, path );

		var tint = SpriteTint( renderer );
		if ( SheetLookups( renderer ).Any() ) return GradientLayer( renderer, path, tint );
		if ( renderer.Text( "m_nOrientationType" ) is not (null or "PARTICLE_ORIENTATION_ALIGN_TO_PARTICLE_NORMAL") ) return null;

		var layer = MaskedLayer( renderer, path, false );
		if ( layer is null )
		{
			var sheet = Texture.Load( path, false );
			if ( !sheet.IsValid() || sheet.IsError ) return null;
			layer = new() { Sheet = sheet, Plain = true };
			layer.Aligned = renderer.Text( "m_nOrientationType" ) == "PARTICLE_ORIENTATION_ALIGN_TO_PARTICLE_NORMAL";
			ConfigureMotionSheet( layer, renderer );
		}
		if ( layer.HasControls ) return null;
		ConfigureLayer( layer, renderer, tint );
		if ( renderer.Text( "_class" ) == "C_OP_RenderTrails" ) ConfigureTrail( layer, renderer );
		return layer;
	}

	static void ConfigureLayer( ParticleMaskedSprite.Layer layer, KV renderer, Color tint )
	{
		var sheet = renderer.Entries( "m_vecTexturesInput" ).FirstOrDefault( t => t.Flag( "m_bEnabled", true ) );
		layer.RgbAlpha = sheet.Text( "m_nTextureChannels" ) == "SPRITECARD_TEXTURE_CHANNEL_MIX_RGBA_RGBALPHA";
		var controls = sheet.Input( "m_TextureControls" );
		if ( controls.Flag( "m_bClampUVs" ) )
			layer.SheetUV = new( controls.Number( "m_flFinalTextureScaleU", 1 ), controls.Number( "m_flFinalTextureScaleV", 1 ),
				controls.Number( "m_flFinalTextureOffsetU" ), controls.Number( "m_flFinalTextureOffsetV" ) );

		layer.RadiusScale = renderer.Number( "m_flRadiusScale", 1 );
		layer.CenterOffset = renderer.Number( "m_flCenterYOffset" );
		layer.DepthFeather = DepthFeather( renderer );
		layer.Desaturation = renderer.Number( "m_flDesaturation" );
		if ( renderer.Flag( "m_bDistanceAlpha" ) && renderer.Flag( "m_bSoftEdges" ) )
		{
			var start = renderer.Number( "m_flEdgeSoftnessStart", 0.5f );
			var end = renderer.Number( "m_flEdgeSoftnessEnd", 0.5f );
			layer.SoftEdges = new( Math.Min( start, end ), Math.Max( start, end ) );
		}
		layer.SizeFade = new( renderer.Number( "m_flStartFadeSize" ), renderer.Number( "m_flEndFadeSize" ) );
		// Literal colour inputs are sRGB bytes. Vector inputs are already linear.
		if ( renderer.Input( "m_vecColorScale" ).Text( "m_nType" ) == "PVEC_TYPE_LITERAL_COLOR" )
			tint = tint.ToColor32().ToColor( srgb: true ).WithAlpha( tint.a );

		// Keep renderer multipliers above one out of the packed vertex color.
		layer.Tint = tint * new Color( renderer.Number( "m_flOverbrightFactor", 1 ), 1 );
	}

	bool AddGradientSheet( ParticleEffect effect, KV renderer, string path )
	{
		if ( renderer != renderers[0] )
		{
			if ( effect.GameObject.GetComponent<ParticleMaskedSprite>( true ) is not { BaseLayer.Lookup: not null, Emission: null } batch ) return false;
			batch.Emission = GradientLayer( renderer, path, SpriteTint( renderer ) );
			return batch.Emission is not null;
		}

		if ( GradientLayer( renderer, path, effect.Tint ) is not { } layer ) return false;
		var draw = effect.GameObject.AddComponent<ParticleMaskedSprite>();
		draw.Source = effect;
		draw.BaseLayer = layer;
		effect.Tint = Color.White;
		effect.Brightness = 1;
		return true;
	}

	static bool SupportsGradientSprite( KV renderer, KV lookup )
	{
		if ( renderer.Text( "m_nAnimationType" ) != "ANIMATION_TYPE_MANUAL_FRAMES" || renderer.Text( "m_nOrientationType" ) is not null ) return false;
		return Additive( renderer ) || (renderer.Number( "m_flAddSelfAmount" ) >= 1
			&& (lookup.Text( "m_nTextureBlendMode" ) == "SPRITECARD_TEXTURE_BLEND_REPLACE"
				|| renderer.Flag( "m_bDistanceAlpha" ) && renderer.Flag( "m_bSoftEdges" )));
	}

	ParticleMaskedSprite.Layer GradientLayer( KV renderer, string path, Color tint )
	{
		var trail = renderer.Text( "_class" ) == "C_OP_RenderTrails";
		using var lookups = SheetLookups( renderer ).GetEnumerator();
		if ( !lookups.MoveNext() ) return null;
		var lookup = lookups.Current;
		if ( !renderer.Flag( "m_bOnlyRenderInEffectsBloomPass" ) )
		{
			if ( trail && renderer.Index( "m_nPrevPntSource" ) != 17 ) return null;
			if ( !trail && !SupportsGradientSprite( renderer, lookup ) ) return null;
		}
		if ( content.FindDependency( file, ResourceType.PrefabFile ) is not { } prefab ) return null;
		var sheet = Texture.Load( path, false );
		if ( !sheet.IsValid() || sheet.IsError || sheet.SequenceCount == 0 ) return null;
		var index = Array.IndexOf( data.Items( "m_Renderers" ), renderer );
		var ramp = Texture.Load( $"{prefab}/gradient_{index}.vtex", false );
		if ( !ramp.IsValid() || ramp.IsError ) return null;

		var layer = new ParticleMaskedSprite.Layer
		{
			Sheet = sheet,
			Lookup = ramp,
			FitLifetime = renderer.Text( "m_nAnimationType" ) == "ANIMATION_TYPE_FIT_LIFETIME",
			FrameScale = frameScale,
			LookupBlend = lookup.Number( "m_flTextureBlend", 1 ),
			ReplaceColor = lookup.Text( "m_nTextureBlendMode" ) == "SPRITECARD_TEXTURE_BLEND_REPLACE",
			LookupRgbOnly = lookup.Text( "m_nTextureChannels" ) == "SPRITECARD_TEXTURE_CHANNEL_MIX_RGB",
			LookupTransition = lookups.MoveNext() ? RendererCurve( lookups.Current.Input( "m_flTextureBlend" ) ) : null
		};
		ConfigureLayer( layer, renderer, tint );
		ConfigureMotionSheet( layer, renderer );
		ConfigureZoomMask( layer, renderer );
		if ( trail ) ConfigureTrail( layer, renderer );
		return layer;
	}

	void ConfigureZoomMask( ParticleMaskedSprite.Layer layer, KV renderer )
	{
		foreach ( var input in renderer.Entries( "m_vecTexturesInput" ) )
		{
			if ( !input.Flag( "m_bEnabled", true ) || input.Text( "m_nTextureType" ) != "SPRITECARD_TEXTURE_ZOOM"
				|| input.Text( "m_nTextureBlendMode" ) != "SPRITECARD_TEXTURE_BLEND_SUBTRACT" ) continue;

			var controls = input.Input( "m_TextureControls" );
			if ( controls.Text( "m_nPerParticleZoom" ) != "SPRITECARD_TEXTURE_PP_SCALE_PARTICLE_AGE" ) continue;
			var channels = input.Text( "m_nTextureChannels" );
			if ( channels is not (null or "SPRITECARD_TEXTURE_CHANNEL_MIX_RGBA" or "SPRITECARD_TEXTURE_CHANNEL_MIX_RGB_A") ) continue;
			if ( content.FindDependency( input.Text( "m_hTexture" ), ResourceType.Texture ) is not { } path ) return;
			var mask = Texture.Load( path, false );
			if ( !mask.IsValid() || mask.IsError ) return;
			layer.Mask = mask;
			layer.ZoomRate = controls.Number( "m_flZoomScale", 1 );
			layer.MaskStrength = input.Number( "m_flTextureBlend", 1 );
			layer.MaskUsesSheetAlpha = channels == "SPRITECARD_TEXTURE_CHANNEL_MIX_RGB_A";
			return;
		}
	}

	void ConfigureTrail( ParticleMaskedSprite.Layer layer, KV renderer )
	{
		layer.FromVelocity = renderer.Index( "m_nPrevPntSource" ) != 17;
		layer.LengthFade = renderer.Number( "m_flLengthFadeInTime" );
		layer.MinLength = renderer.Number( "m_flMinLength" );
		layer.Head = renderer.Number( "m_flRadiusHeadTaper", 1 );
		layer.Length = TrailTime( renderer.Number( "m_flLengthScale", 1 ) );
		layer.MaxLength = renderer.Number( "m_flMaxLength", 2000 );
		layer.ForwardShift = renderer.Number( "m_flForwardShift" );
		layer.RadiusLimit = renderer.Number( "m_flConstrainRadiusToLengthRatio", 1 );
		layer.Taper = renderer.Number( "m_flRadiusTaper", 1 );
		layer.TailAlpha = renderer.Number( "m_flTailAlphaScale", 1 );
		if ( layer.FromVelocity ) return;

		foreach ( var op in initializers )
		{
			if ( op.Text( "_class" ) != "C_INIT_InitVec" || op.Index( "m_nOutputField" ) != 17 ) continue;
			var value = op.Input( "m_InputValue" );
			if ( value.Text( "m_nType" ) == "PVEC_TYPE_PARTICLE_VECTOR" && value.Index( "m_nVectorAttribute" ) == 21 )
				layer.NormalOffset = value.Vector( "m_vVectorAttributeScale", Vector3.One );
		}

		foreach ( var op in operators )
		{
			if ( op.Text( "_class" ) != "C_OP_SetVec" || op.Index( "m_nOutputField" ) != 17
				|| op.Text( "m_nSetMethod" ) != "PARTICLE_SET_ADD_TO_CURRENT_VALUE" ) continue;

			var value = op.Input( "m_InputValue" );
			if ( value.Text( "m_nType" ) == "PVEC_TYPE_LITERAL" )
				layer.AnchorStep += value.Vector( "m_vLiteralValue" );
			else if ( value.Text( "m_nType" ) == "PVEC_TYPE_PARTICLE_VECTOR" && value.Index( "m_nVectorAttribute" ) == 21 )
				layer.NormalStep += value.Vector( "m_vVectorAttributeScale", Vector3.One );
		}
	}

	bool AddRedAlphaSprite( ParticleEffect effect, KV renderer, string path )
	{
		if ( RedAlphaLayer( renderer, path ) is not { } layer ) return false;
		var draw = effect.GameObject.AddComponent<ParticleMaskedSprite>();
		draw.Source = effect;
		draw.BaseLayer = layer;
		if ( renderer == renderers[0] )
		{
			effect.Brightness = 1;
			effect.Tint = Color.White;
		}
		return true;
	}

	ParticleMaskedSprite.Layer RedAlphaLayer( KV renderer, string path )
	{
		var color = renderer.Input( "m_vecColorScale" );
		if ( renderer.Text( "_class" ) != "C_OP_RenderSprites" || (!Additive( renderer ) && renderer.Number( "m_flAddSelfAmount" ) <= 0) ) return null;
		var sheet = Texture.Load( path, false );
		if ( !sheet.IsValid() || sheet.IsError || sheet.SequenceCount == 0 ) return null;
		var layer = new ParticleMaskedSprite.Layer { Sheet = sheet, RedAlpha = true };
		if ( color is null || color.Text( "m_nType" ) == "PVEC_TYPE_LITERAL_COLOR" )
		{
			ConfigureLayer( layer, renderer, SpriteTint( renderer ) );
			return layer;
		}
		if ( color.Text( "m_nType" ) != "PVEC_TYPE_FLOAT_INTERP_GRADIENT"
			|| RendererCurve( color.Input( "m_FloatInterp" ) ) is not { } time ) return null;
		var gradient = new Gradient();
		foreach ( var stop in color.Input( "m_Gradient" ).Entries( "m_Stops" ) )
			gradient.AddColor( stop.Number( "m_flPosition" ), stop.Tint( "m_Color", Color.White ) );
		if ( gradient.Colors.Count == 0 ) return null;
		layer.ColorOverTime = gradient;
		layer.ColorTime = time;
		ConfigureLayer( layer, renderer, Color.White.WithAlpha( renderer.Number( "m_flAlphaScale", 1 ) ) );
		return layer;
	}

	bool AddMaskedSprite( ParticleEffect source, KV renderer, string path, Color? emission = null )
	{
		if ( renderer.Text( "_class" ) != "C_OP_RenderSprites" ) return false;
		// Manual sheets take their frame from the particle, irrespective of playback rate.
		if ( renderer.Text( "m_nAnimationType" ) != "ANIMATION_TYPE_MANUAL_FRAMES"
			&& (renderer.Text( "m_nAnimationType" ) != "ANIMATION_TYPE_FIT_LIFETIME" || renderer.Number( "m_flAnimationRate" ) != 1) ) return false;

		var draw = source.GameObject.GetComponent<ParticleMaskedSprite>( true );
		if ( emission.HasValue && (draw is null || draw.Emission is not null) ) return false;

		if ( MaskedLayer( renderer, path, emission.HasValue ) is not { } layer ) return false;
		layer.DepthFeather = DepthFeather( renderer );
		layer.Desaturation = renderer.Number( "m_flDesaturation" );
		layer.SizeFade = new( renderer.Number( "m_flStartFadeSize" ), renderer.Number( "m_flEndFadeSize" ) );
		if ( emission is { } tint )
		{
			layer.Tint = tint * new Color( renderer.Number( "m_flOverbrightFactor", 1 ), 1 );
			draw.Emission = layer;
			return true;
		}

		draw = source.GameObject.AddComponent<ParticleMaskedSprite>();
		draw.Source = source;
		draw.BaseLayer = layer;
		if ( !layer.HasControls )
		{
			layer.Tint = new Color( renderer.Number( "m_flOverbrightFactor", 1 ), 1 );
			source.Brightness = 1;
			return true;
		}
		foreach ( var op in operators )
		{
			if ( op.Text( "_class" ) != "C_OP_SetFloat" ) continue;
			if ( op.Index( "m_nOutputField" ) == 39 ) draw.Scale = op.Value( "m_InputValue" );
			if ( op.Index( "m_nOutputField" ) == 40 ) draw.Offset = op.Value( "m_InputValue" );
		}
		return true;
	}

	ParticleMaskedSprite.Layer MaskedLayer( KV renderer, string path, bool emission )
	{
		var mask = renderer.Entries( "m_vecTexturesInput" ).FirstOrDefault( layer => layer.Flag( "m_bEnabled", true )
			&& layer.Input( "m_flTextureBlend" ).Text( "m_nType" ) == "PF_TYPE_COLLECTION_AGE"
			&& layer.Text( "m_nTextureBlendMode" ) == (emission ? null : "SPRITECARD_TEXTURE_BLEND_SUBTRACT") );
		if ( mask is null && !emission ) return null;

		var layer = new ParticleMaskedSprite.Layer();
		if ( mask is not null )
		{
			var blend = mask.Input( "m_flTextureBlend" );
			var uv = mask.Input( "m_TextureControls" );
			if ( content.FindDependency( mask.Text( "m_hTexture" ), ResourceType.Texture ) is not { } maskPath ) return null;
			if ( uv is not null && (uv.Text( "m_nPerParticleScale" ) != "SPRITECARD_TEXTURE_PP_SCALE_SHADER_EXTRA_DATA1"
				|| uv.Text( "m_nPerParticleOffsetU" ) != "SPRITECARD_TEXTURE_PP_SCALE_SHADER_EXTRA_DATA2"
				|| uv.Text( "m_nPerParticleRotation" ) != uv.Text( "m_nPerParticleScale" )
				|| uv.Text( "m_nPerParticleOffsetV" ) != uv.Text( "m_nPerParticleOffsetU" )) ) return null;

			layer.HasControls = uv is not null;
			layer.Mask = Texture.Load( maskPath, false );
			if ( !layer.Mask.IsValid() || layer.Mask.IsError ) return null;
			if ( RendererCurve( blend ) is not { } curve ) return null;
			layer.Blend = curve;
			layer.UVOffset = new( uv.Number( "m_flFinalTextureOffsetU" ), uv.Number( "m_flFinalTextureOffsetV" ) );
			layer.UVScale = new( uv.Number( "m_flFinalTextureScaleU", 1 ), uv.Number( "m_flFinalTextureScaleV", 1 ) );
			layer.Rotation = uv.Number( "m_flFinalTextureUVRotation" ).DegreeToRadian();
			layer.RandomizeOffsets = uv.Flag( "m_bRandomizeOffsets" );
		}

		layer.Sheet = Texture.Load( path, false );
		if ( !layer.Sheet.IsValid() || layer.Sheet.IsError || layer.Sheet.SequenceCount == 0 ) return null;
		ConfigureMotionSheet( layer, renderer );
		return layer;
	}

	ParticleEffect AddSpriteLayer( ParticleEffect source, KV renderer )
	{
		var go = new GameObject( source.GameObject, true, "Emission" );
		var layer = go.AddComponent<ParticleEffect>();
		ConfigureSpriteAppearance( layer, renderer );

		// Only the source simulates. The layer reuses its render particles until the source count drops.
		layer.Paused = true;
		layer.Lifetime = float.MaxValue;
		layer.MaxParticles = source.MaxParticles;
		var copy = go.AddComponent<ParticleSpriteLayer>();
		copy.Source = source;
		copy.Layer = layer;
		return layer;
	}

	// A linear black-to-color lookup on a monochrome additive sheet is a tint.
	// Leave the black background at zero emission, including any neutral pedestal.
	static Color? EmissionTint( KV renderer )
	{
		var lookup = renderer.Entries( "m_vecTexturesInput" ).FirstOrDefault( layer => layer.Flag( "m_bEnabled", true )
			&& layer.Flag( "m_bReplaceTextureWithGradient" ) && layer.Text( "m_nTextureType" ) == "SPRITECARD_TEXTURE_1D_COLOR_LOOKUP"
			&& layer.Text( "m_nTextureBlendMode" ) == "SPRITECARD_TEXTURE_BLEND_REPLACE"
			&& layer.Text( "m_nTextureChannels" ) == "SPRITECARD_TEXTURE_CHANNEL_MIX_RGB" );
		if ( lookup is null || lookup.Input( "m_Gradient" ).Items( "m_Stops" ) is not [KV start, KV end]
			|| start.Number( "m_flPosition" ) != 0 || end.Number( "m_flPosition" ) != 1 ) return null;

		var low = start.Tint( "m_Color", Color.Black );
		if ( low.r != low.g || low.g != low.b ) return null;
		var high = end.Tint( "m_Color", Color.White );
		static float Linear( float c ) => c <= 0.04045f ? c / 12.92f : MathF.Pow( (c + 0.055f) / 1.055f, 2.4f );
		return new Color( Linear( high.r ), Linear( high.g ), Linear( high.b ) );
	}

	ParticleFloat? frameScale;

	void ConfigureAppearance( ParticleEffect effect )
	{
		var renderer = renderers.FirstOrDefault();
		var color = data.Items( "m_ConstantColor" );
		effect.ApplyShape = true;
		effect.ApplyColor = true;
		effect.ApplyAlpha = true;
		effect.ApplyRotation = true;
		effect.Lifetime = data.Number( "m_flConstantLifespan", 1 );
		effect.InitialScale = data.Number( "m_flConstantRadius", 1 ) * 2;
		effect.Alpha = color.Length > 3 && color[3] is not null ? Convert.ToSingle( color[3] ) / 255 : 1;
		effect.Gradient = data.Tint( "m_ConstantColor", Color.White );
		ConfigureSpriteAppearance( effect, renderer );

		ConfigureInitialValues( effect );

		ParticleFloat? opacityScale = null;
		var secondaryAlpha = initializers.LastOrDefault( op => op.Text( "_class" ) == "C_INIT_InitFloat" && op.Index( "m_nOutputField" ) == 16 );
		if ( ControlValue( secondaryAlpha.Input( "m_InputValue" ) ) is { } alpha ) opacityScale = alpha;
		else if ( secondaryAlpha.Input( "m_InputValue" ).Text( "m_nType" ) is "PF_TYPE_LITERAL" or "PF_TYPE_RANDOM_UNIFORM" or "PF_TYPE_RANDOM_BIASED" )
			opacityScale = secondaryAlpha.Value( "m_InputValue", 1 );

		bool decay = false;
		foreach ( var op in operators )
		{
			switch ( op.Text( "_class" ) )
			{
				case "C_OP_Decay":
				case "C_OP_FadeAndKill":
				// Older effects can have lifetime fades without a separate decay operator.
				// An infinite lifetime would keep their normalized age at zero.
				case "C_OP_FadeOut":
				case "C_OP_FadeOutSimple":
					decay = true;
					break;
				case "C_OP_RampScalarLinearSimple" when op.Index( "m_nField" ) == 38
					&& renderer.Text( "m_nAnimationType" ) == "ANIMATION_TYPE_MANUAL_FRAMES":
					// Manual sheets advance from each particle's starting frame at the authored rate.
					effect.SequenceSpeed = op.Number( "m_Rate" );
					break;
				case "C_OP_SetFloat" when op.Input( "m_InputValue" ).Text( "m_nType" ) == "PF_TYPE_PARTICLE_AGE_NORMALIZED":
					var value = op.Value( "m_InputValue" );
					switch ( op.Index( "m_nOutputField", 3 ) )
					{
						case 3:
							if ( op.Text( "m_nSetMethod" ) is null ) effect.InitialScale = 2;
							effect.Scale = value;
							break;
						case 4: effect.Roll = value; break;
						case 7 when op.Text( "m_nSetMethod" ) == "PARTICLE_SET_SCALE_INITIAL_VALUE":
						case 16: opacityScale = value; break;
						case 7: effect.Alpha = value; break;
						case 12: effect.Yaw = value; break;
						case 20: effect.Pitch = value; break;
						case 38:
							frameScale = op.Text( "m_nSetMethod" ) == "PARTICLE_SET_SCALE_INITIAL_VALUE" ? effect.SequenceTime : null;
							effect.SequenceTime = value;
							break;
					}
					break;
				case "C_OP_InterpolateRadius":
					var curve = Interpolate( op.Number( "m_flStartScale", 1 ), op.Number( "m_flEndScale", 1 ),
						op.Number( "m_flBias", 0.5f ), op.Flag( "m_bEaseInAndOut" ) );
					curve.TimeRange = new( op.Number( "m_flStartTime" ), op.Number( "m_flEndTime", 1 ) );
					effect.Scale = OverLife( curve );
					break;
				case "C_OP_ColorInterpolate":
					var fade = effect.GameObject.AddComponent<ParticleColorFade>();
					fade.Start = effect.Gradient;
					fade.End = op.Tint( "m_ColorFade", Color.White );
					fade.Interval = new( op.Number( "m_flFadeStartTime" ), op.Number( "m_flFadeEndTime", 1 ) );
					fade.Smooth = op.Flag( "m_bEaseInOut" );
					effect.ApplyColor = false;
					break;
				case "C_OP_RotateVector" when op.Index( "m_nFieldOutput", 21 ) == 21:
					if ( !renderers.Any( r => r.Text( "_class" ) == "C_OP_RenderModels" ) ) break;
					var rotation = effect.GameObject.AddComponent<ParticleModelSpin>();
					rotation.Axis = Range( op.Vector( "m_vecRotAxisMin", Vector3.Up ), op.Vector( "m_vecRotAxisMax", Vector3.Up ) );
					rotation.Rate = Range( op.Number( "m_flRotRateMin", 180 ), op.Number( "m_flRotRateMax", 180 ) );
					break;
				case "C_OP_Spin":
				case "C_OP_SpinYaw":
					var spin = Range( op.Number( "m_nSpinRateMinDegrees" ), op.Number( "m_nSpinRateDegrees" ) );
					SetSpin( effect, op.Text( "_class" ) == "C_OP_Spin" ? 4 : 12, spin );
					break;
			}
		}
		if ( !decay ) effect.Lifetime = float.MaxValue;
		ConfigureFades( effect, opacityScale );
	}

	void ConfigureInitialValues( ParticleEffect effect )
	{
		foreach ( var op in initializers )
		{
			switch ( op.Text( "_class" ) )
			{
				case "C_INIT_GlobalScale":
					if ( constants is not null && constants.TryGetValue( op.Index( "m_nScaleControlPointNumber" ), out var point ) )
						Root.LocalScale *= point.x;
					break;
				case "C_INIT_RandomLifeTime":
					effect.Lifetime = RandomRange( op.Number( "m_fLifetimeMin", 1 ), op.Number( "m_fLifetimeMax", 1 ), op.Number( "m_fLifetimeRandExponent", 1 ) );
					break;
				case "C_INIT_RandomRadius":
					effect.InitialScale = RandomRange( op.Number( "m_flRadiusMin", 1 ) * 2, op.Number( "m_flRadiusMax", 1 ) * 2, op.Number( "m_flRadiusRandExponent", 1 ) );
					break;
				case "C_INIT_RandomAlpha":
					effect.Alpha = RandomRange( op.Number( "m_nAlphaMin", 255 ) / 255, op.Number( "m_nAlphaMax", 255 ) / 255, op.Number( "m_flAlphaRandExponent", 1 ) );
					break;
				case "C_INIT_RandomRotation":
				case "C_INIT_RandomYaw":
				case "C_INIT_RandomRotationSpeed":
					var spinning = op.Text( "_class" ) == "C_INIT_RandomRotationSpeed";
					var degrees = op.Number( "m_flDegrees" );
					var angle = RandomRange( degrees + op.Number( "m_flDegreesMin" ), degrees + op.Number( "m_flDegreesMax", 360 ),
						op.Number( "m_flRotationRandExponent", 1 ), op.Flag( "m_bRandomlyFlipDirection", spinning ) );
					var field = op.Index( "m_nFieldOutput", op.Text( "_class" ) == "C_INIT_RandomYaw" ? 12 : 4 );
					if ( spinning ) SetSpin( effect, field, angle );
					else SetInitialValue( effect, field, angle );
					break;
				case "C_INIT_RandomScalar":
					var attribute = op.Index( "m_nFieldOutput", 3 );
					var scale = attribute switch { 3 => 2, 5 => 180 / MathF.PI, _ => 1 };
					SetInitialValue( effect, attribute, RandomRange( op.Number( "m_flMin" ) * scale, op.Number( "m_flMax", 1 ) * scale, op.Number( "m_flExponent", 1 ) ) );
					break;
				case "C_INIT_InitVec":
					var vector = op.Input( "m_InputValue" );
					switch ( op.Index( "m_nOutputField", 6 ) )
					{
						case 6 when vector.Text( "m_nType" ) == "PVEC_TYPE_LITERAL_COLOR":
							effect.Gradient = vector.Tint( "m_LiteralColor", Color.White );
							break;
						case 2 when vector.Text( "m_nType" ) == "PVEC_TYPE_RANDOM_UNIFORM_OFFSET":
							effect.GameObject.AddComponent<ParticleLocalVelocity>().Velocity = Range( vector.Vector( "m_vRandomMin" ), vector.Vector( "m_vRandomMax" ) );
							break;
						case 21 when vector.Text( "m_nType" ) == "PVEC_TYPE_LITERAL":
							var normal = vector.Vector( "m_vLiteralValue" );
							if ( normal.IsNearlyZero() ) break;
							var angles = Rotation.LookAt( normal ).Angles();
							effect.InitialPitch = angles.pitch;
							effect.InitialYaw = angles.yaw;
							break;
					}
					break;
				case "C_INIT_InitFloat":
					SetInitialValue( effect, op );
					break;
				case "C_INIT_ColorLitPerParticle":
				case "C_INIT_RandomColor":
					effect.Gradient = new ParticleGradient
					{
						Type = ParticleGradient.ValueType.Range,
						Evaluation = ParticleGradient.EvaluationType.Particle,
						ConstantA = op.Tint( "m_ColorMin", Color.White ),
						ConstantB = op.Tint( "m_ColorMax", Color.White )
					};
					break;
				case "C_INIT_RandomSequence":
					effect.SequenceId = Sequence( op );
					break;
				case "C_INIT_RandomYawFlip":
					var chance = op.Number( "m_flPercent", 0.5f );
					effect.InitialYaw = chance <= 0 ? 0 : chance >= 1 ? 180 : new ParticleFloat
					{
						Type = ParticleFloat.ValueType.Curve,
						Evaluation = ParticleFloat.EvaluationType.Seed,
						CurveA = new Curve( new Curve.Frame( 0, 0 ) { Mode = Curve.HandleMode.Stepped }, new Curve.Frame( 1 - chance, 180 ) )
					};
					break;
			}
		}
	}

	ParticleByIndex sizeByIndex;

	void ConfigureByIndex( ParticleEffect effect, KV op )
	{
		if ( op.Text( "_class" ) == "C_INIT_InitFloat" )
		{
			var input = op.Input( "m_InputValue" );
			var type = input.Text( "m_nType" );
			if ( type is not ("PF_TYPE_PARTICLE_NUMBER" or "PF_TYPE_PARTICLE_NUMBER_NORMALIZED") || input.Text( "m_nMapType" ) != "PF_MAP_TYPE_CURVE" ) return;

			var duration = CurveDuration( input );
			if ( duration <= 0 ) return;
			var sizes = Spline( input, 2, duration );
			if ( sizes.Length == 0 ) return;
			sizeByIndex = effect.GameObject.AddComponent<ParticleByIndex>();
			sizeByIndex.Channel = ParticleByIndex.Target.Size;
			sizeByIndex.Input = new( 0, type == "PF_TYPE_PARTICLE_NUMBER_NORMALIZED" ? effect.MaxParticles - 1 : duration );
			sizeByIndex.Output = sizes;
			return;
		}

		var field = op.Index( "m_nFieldOutput", 3 );
		if ( field is not (1 or 3 or 7 or 9 or 16) ) return;

		var order = effect.GameObject.AddComponent<ParticleByIndex>();
		order.Input = new( op.Index( "m_nInputMin" ), op.Index( "m_nInputMax", 10 ) );
		order.Wrap = op.Flag( "m_bWrap" );
		order.OnlyInRange = op.Flag( "m_bActiveRange" );
		order.Multiply = field == 16 || op.Flag( "m_bScaleInitialRange" ) || op.Text( "m_nSetMethod" ) == "PARTICLE_SET_SCALE_INITIAL_VALUE";
		var scale = field == 3 && !order.Multiply ? 2 : 1;
		order.Output = Interpolate( op.Number( "m_flOutputMin" ) * scale, op.Number( "m_flOutputMax", 1 ) * scale, op.Number( "m_flRemapBias", 0.5f ) );
		order.Channel = field switch
		{
			1 => ParticleByIndex.Target.Lifetime,
			3 => ParticleByIndex.Target.Size,
			9 => ParticleByIndex.Target.Sequence,
			_ => ParticleByIndex.Target.Opacity
		};
		if ( order.Channel != ParticleByIndex.Target.Opacity ) return;
		order.Fade = effect.GameObject.GetComponent<ParticleFade>( true );
		effect.ApplyAlpha = false;
	}

	// Renderers tick from prefab creation. Source starts a child's curves at its delayed spawn.
	Curve? RendererCurve( KV input )
	{
		if ( CollectionCurve( input ) is not { } curve ) return null;
		curve.TimeRange += Vector2.One * delay;
		return curve;
	}

	static Curve? CollectionCurve( KV input, float scale = 1 ) =>
		input.Text( "m_nType" ) == "PF_TYPE_COLLECTION_AGE" ? MappingCurve( input, scale ) : null;

	static Curve? MappingCurve( KV input, float scale = 1 )
	{
		var map = input.Text( "m_nMapType" );
		if ( map is "PF_MAP_TYPE_REMAP" or "PF_MAP_TYPE_REMAP_BIASED" )
		{
			var bias = map == "PF_MAP_TYPE_REMAP_BIASED" ? (1 + input.Number( "m_flBiasParameter" )) * 0.5f : 0.5f;
			var linear = Interpolate( input.Number( "m_flOutput0" ) * scale, input.Number( "m_flOutput1", 1 ) * scale, bias );
			linear.TimeRange = new( input.Number( "m_flInput0" ), input.Number( "m_flInput1", 1 ) );
			return linear;
		}
		if ( input.Text( "m_nMapType" ) != "PF_MAP_TYPE_CURVE" ) return null;
		var duration = CurveDuration( input );
		if ( duration <= 0 ) return null;
		var curve = Spline( input, scale, duration );
		curve.TimeRange = new( 0, duration );
		return curve;
	}

	static float CurveDuration( KV input )
	{
		var end = input.Input( "m_Curve" ).Items( "m_vDomainMaxs" );
		return end.Length > 0 ? Convert.ToSingle( end[0] ) : 0;
	}

	// Some bursts use a shared random length and an index curve to populate scratch
	// float 18. Convert the dependent position, radius and frame inputs together.
	void ConfigureBurstProfile( ParticleEffect effect, KV remap )
	{
		var order = initializers.LastOrDefault( op => op.Text( "_class" ) == "C_INIT_InitFloat" && op.Index( "m_nOutputField" ) == 18 );
		var input = order.Input( "m_InputValue" );
		if ( input.Text( "m_nType" ) != "PF_TYPE_PARTICLE_NUMBER" || input.Text( "m_nMapType" ) != "PF_MAP_TYPE_CURVE" ) return;

		var duration = CurveDuration( input );
		if ( duration <= 0 ) return;
		var distribution = Spline( input, 1, duration );
		if ( distribution.Length == 0 ) return;
		distribution.TimeRange = new( 0, duration );

		var profile = effect.GameObject.AddComponent<ParticleBurstProfile>();
		profile.Start = remap.Vector( "m_vecOutputMin" );
		profile.End = remap.Vector( "m_vecOutputMax", Vector3.One );
		profile.Distribution = distribution;
		foreach ( var op in initializers )
		{
			if ( op.Text( "_class" ) is not ("C_INIT_InitFloat" or "C_INIT_InitFloatCollection") ) continue;
			var field = op.Index( "m_nOutputField", 3 );
			if ( op.Text( "_class" ) == "C_INIT_InitFloatCollection" && field == 18 && order.Text( "m_nSetMethod" ) == "PARTICLE_SET_SCALE_INITIAL_VALUE" )
				profile.LengthScale = op.Value( "m_InputValue", 1 );

			var value = op.Input( "m_InputValue" );
			if ( value.Text( "m_nType" ) != "PF_TYPE_PARTICLE_FLOAT" || value.Index( "m_nScalarAttribute" ) != 18 ) continue;
			if ( field == 3 && op.Text( "m_nSetMethod" ) == "PARTICLE_SET_SCALE_INITIAL_VALUE" && value.Text( "m_nMapType" ) == "PF_MAP_TYPE_CURVE" )
				profile.SizeScale = Spline( value, 1 );
			if ( field == 38 && value.Text( "m_nMapType" ) == "PF_MAP_TYPE_REMAP" )
			{
				effect.SequenceTime = 0;
				profile.FrameRange = new Vector2( value.Number( "m_flOutput0" ), value.Number( "m_flOutput1", 1 ) );
			}
		}
	}

	static ParticleFloat Sequence( KV op )
	{
		if ( op.ContainsKey( "m_WeightedList" ) )
		{
			// A stepped curve maps one stable random sample to the weighted sprite sequence.
			var choices = op.Entries( "m_WeightedList" ).Where( v => v.Number( "m_flRelativeWeight", 1 ) > 0 ).ToArray();
			if ( choices.Length > 0 )
			{
				float total = choices.Sum( v => v.Number( "m_flRelativeWeight", 1 ) ), weight = 0;
				var frames = new List<Curve.Frame>( choices.Length );
				foreach ( var choice in choices )
				{
					frames.Add( new Curve.Frame( weight / total, choice.Index( "m_nSequence" ) ) { Mode = Curve.HandleMode.Stepped } );
					weight += choice.Number( "m_flRelativeWeight", 1 );
				}
				return new ParticleFloat { Type = ParticleFloat.ValueType.Curve, Evaluation = ParticleFloat.EvaluationType.Seed, CurveA = new Curve( frames ) };
			}
		}
		var min = op.Index( "m_nSequenceMin" );
		var max = op.Index( "m_nSequenceMax" );
		return max <= min ? min : new ParticleFloat( min, MathF.BitDecrement( max + 1f ) );
	}

	static bool ScalesValue( KV op ) => op.Text( "m_nSetMethod" ) is "PARTICLE_SET_SCALE_INITIAL_VALUE" or "PARTICLE_SET_SCALE_CURRENT_VALUE";

	void SetInitialValue( ParticleEffect effect, KV op )
	{
		var input = op.Input( "m_InputValue" );
		var field = op.Index( "m_nOutputField", 3 );
		var constant = ControlValue( input );
		if ( input.Text( "m_nType" ) is "PF_TYPE_LITERAL" or "PF_TYPE_PARTICLE_DETAIL_LEVEL" )
			constant = op.Number( "m_InputValue" );
		if ( constant is { } value )
		{
			if ( !ScalesValue( op ) )
				SetInitialValue( effect, field, field == 3 ? value * 2 : value );
			else if ( field == 3 ) effect.InitialScale = Scaled( effect.InitialScale, value );
			else if ( field == 1 ) effect.Lifetime = Scaled( effect.Lifetime, value );
			else if ( field == 7 ) effect.Alpha = Scaled( effect.Alpha, value );
			return;
		}

		// Relative radius inputs must run after the initializers supplying the size.
		if ( field == 3 && ScalesValue( op ) ) return;
		if ( input.Text( "m_nType" ) is not ("PF_TYPE_RANDOM_UNIFORM" or "PF_TYPE_RANDOM_BIASED") ) return;
		SetInitialValue( effect, field, op.Value( "m_InputValue", scale: field == 3 ? 2 : 1 ) );
	}

	// Fold the collection age / duration expression and its scratch attribute into spawn settings.
	float? SpawnDuration( KV input )
	{
		if ( input.Text( "m_nType" ) != "PF_TYPE_PARTICLE_FLOAT" ) return null;
		var field = input.Index( "m_nScalarAttribute" );
		var expression = initializers.LastOrDefault( op => op.Text( "_class" ) == "C_INIT_SetAttributeToScalarExpression"
			&& op.Index( "m_nOutputField" ) == field );
		if ( expression.Text( "m_nExpression" ) != "SCALAR_EXPRESSION_DIVIDE"
			|| expression.Input( "m_flInput1" ).Text( "m_nType" ) != "PF_TYPE_COLLECTION_AGE" ) return null;

		var duration = expression.Input( "m_flInput2" );
		return duration.Text( "m_nType" ) == "PF_TYPE_CONTROL_POINT_COMPONENT" ? ControlValue( duration ) ?? 0 : null;
	}

	void ConfigureGrowth( ParticleEffect effect, KV input )
	{
		if ( input.Text( "m_nMapType" ) != "PF_MAP_TYPE_REMAP" || SpawnDuration( input ) is not { } duration ) return;
		var growth = effect.GameObject.AddComponent<ParticleGrowth>();
		growth.Duration = duration;
		growth.Range = new( input.Number( "m_flOutput0" ), input.Number( "m_flOutput1", 1 ) );
	}

	static void SetSpin( ParticleEffect effect, int field, ParticleFloat speed )
	{
		var spin = effect.AngularVelocity;
		if ( field == 20 ) spin.X = speed;
		else if ( field == 12 ) spin.Y = speed;
		else spin.Z = speed;
		effect.AngularVelocity = spin;
	}

	static void SetInitialValue( ParticleEffect effect, int field, ParticleFloat value )
	{
		switch ( field )
		{
			case 1: effect.Lifetime = value; break;
			case 3: effect.InitialScale = value; break;
			case 4: effect.InitialRoll = value; break;
			case 5: SetSpin( effect, 4, value ); break;
			case 7: effect.Alpha = value; break;
			case 9: effect.SequenceId = value; break;
			case 12: effect.InitialYaw = value; break;
			case 20: effect.InitialPitch = value; break;
			case 38: effect.SequenceTime = value; break;
		}
	}

	void ConfigureFades( ParticleEffect effect, ParticleFloat? opacityScale )
	{
		var fadeIn = operators.LastOrDefault( op => op.Text( "_class" ) is "C_OP_FadeIn" or "C_OP_FadeInSimple" );
		var fadeOut = operators.LastOrDefault( op => op.Text( "_class" ) is "C_OP_FadeOut" or "C_OP_FadeOutSimple" );
		var kill = operators.LastOrDefault( op => op.Text( "_class" ) == "C_OP_FadeAndKill" );
		var collectionAlpha = renderers.Length == 1 ? CollectionCurve( renderers[0].Input( "m_flAlphaScale" ) ) : null;
		if ( fadeIn is null && fadeOut is null && kill is null && opacityScale is null && collectionAlpha is null ) return;
		var fade = effect.GameObject.AddComponent<ParticleFade>();
		// An animated renderer scale replaces the literal fallback in the tint.
		if ( collectionAlpha.HasValue ) effect.Tint = effect.Tint.WithAlpha( 1 );
		fade.CollectionAlpha = collectionAlpha;
		fade.Opacity = effect.Alpha;
		fade.Scale = opacityScale ?? 1;
		effect.ApplyAlpha = false;
		if ( kill is not null )
		{
			fade.In = kill.Number( "m_flEndFadeInTime", 0.5f );
			fade.Out = 1 - kill.Number( "m_flStartFadeOutTime", 0.5f );
			fade.StartAlpha = kill.Number( "m_flStartAlpha" );
			fade.EndAlpha = kill.Number( "m_flEndAlpha" );
		}
		if ( fadeIn is not null )
		{
			fade.In = fadeIn.Text( "_class" ) == "C_OP_FadeInSimple" ? fadeIn.Number( "m_flFadeInTime", 0.25f ) :
				Range( fadeIn.Number( "m_flFadeInTimeMin", 0.25f ), fadeIn.Number( "m_flFadeInTimeMax", 0.25f ) );
			fade.RelativeIn = fadeIn.Flag( "m_bProportional", true );
		}
		if ( fadeOut is not null )
		{
			fade.Out = fadeOut.Text( "_class" ) == "C_OP_FadeOutSimple" ? fadeOut.Number( "m_flFadeOutTime", 0.25f ) :
				Range( fadeOut.Number( "m_flFadeOutTimeMin", 0.25f ), fadeOut.Number( "m_flFadeOutTimeMax", 0.25f ) );
			fade.RelativeOut = fadeOut.Flag( "m_bProportional", true );
			fade.SmoothOut = fadeOut.Flag( "m_bEaseInAndOut", true );
			fade.Bias = fadeOut.Number( "m_flFadeBias", 0.5f );
		}
	}
}
