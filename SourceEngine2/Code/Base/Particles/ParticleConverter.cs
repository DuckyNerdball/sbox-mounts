using Sandbox;
using Sandbox.Mounting;
using SourceEngine2.Formats;
using System;
using System.Collections.Generic;
using System.Linq;
using KV = System.Collections.Generic.Dictionary<string, object>;

namespace SourceEngine2.Base;

sealed partial class ParticleConverter( KV data, Content content, ParticleConverter parent, GameObject root, string file, float delay )
{
	readonly KV[] initializers = data.Entries( "m_Initializers" ).ToArray();
	readonly KV[] operators = data.Entries( "m_Operators" ).ToArray();
	readonly KV[] renderers = VisibleRenderers( data );

	static KV[] VisibleRenderers( KV data )
	{
		// Keep dedicated bloom passes separate from the main view.
		// Water-only layers contribute to the water pass, never to the main view.
		var all = data.Entries( "m_Renderers" ).Where( r => !r.Flag( "m_bOnlyRenderInEffectsWaterPass" ) ).ToArray();
		if ( !all.Any( r => r.Flag( "m_bOnlyRenderInEffectsBloomPass" ) ) ) return all;
		var visible = all.Where( r => !r.Flag( "m_bOnlyRenderInEffectsBloomPass" ) ).ToArray();
		return visible.Length == 0 ? all : visible;
	}

	public GameObject Root { get; } = root;
	ParticleEffect Effect { get; set; }

	public void Configure()
	{
		// A container can supply transforms to its children without simulating any particles.
		if ( renderers.Length == 0 && data.Index( "m_nInitialParticles" ) == 0 && !data.Entries( "m_Emitters" ).Any() ) return;

		if ( renderers.Length == 0 && !data.Entries( "m_Children" ).Any()
			&& data.Entries( "m_Renderers" ).Any( r => r.Flag( "m_bOnlyRenderInEffectsWaterPass" ) ) ) return;

		var go = Root;
		var effect = Effect = go.AddComponent<ParticleEffect>();
		effect.MaxParticles = Math.Max( 1, data.Index( "m_nMaxParticles", 1000 ) );
		foreach ( var op in data.Entries( "m_PreEmissionOperators" ) )
		{
			if ( op.Text( "_class" ) != "C_OP_StopAfterCPDuration" || !op.Flag( "m_bDestroyImmediately" ) ) continue;
			var duration = ControlValue( op.Input( "m_flDuration" ) ) ?? op.Number( "m_flDuration" );
			if ( duration <= 0 ) continue;
			var stop = go.AddComponent<TemporaryEffect>();
			stop.DestroyAfterSeconds = delay + duration;
			stop.WaitForChildEffects = false;
		}
		ConfigureAppearance( effect );
		// A configuration can suppress a layer by scaling its lifespan to zero.
		// Don't emit particles with identical birth and death times.
		if ( effect.Lifetime is { IsConstant: true, ConstantValue: <= 0 } ) return;

		ConfigureInitializers( go, effect );
		ConfigureMotion( go, effect );
		var count = ConfigurePointCloud( go, effect );
		var skin = go.GetComponent<ParticleSkin>( true );
		if ( skin is null ) AddEmitters( go, delay, count );
		else skin.Delay += delay;

		foreach ( var constraint in data.Entries( "m_Constraints" ) )
		{
			if ( constraint.Text( "_class" ) == "C_OP_ConstrainDistance" )
			{
				var limit = go.AddComponent<ParticleDistanceConstraint>();
				limit.Minimum = constraint.Number( "m_fMinDistance" );
				limit.Maximum = constraint.Number( "m_fMaxDistance", float.MaxValue );
				limit.Offset = constraint.Vector( "m_CenterOffset" );
			}
			if ( constraint.Text( "_class" ) != "C_OP_WorldTraceConstraint" ) continue;

			if ( go.GetComponent<ParticleModelSpin>( true ) is { } spin )
				spin.StopSpeed = constraint.Value( "m_flStopSpeed" );

			effect.Collision = true;
			effect.Bounce = constraint.Number( "m_flBounceAmount" );
			effect.Friction = 1 - constraint.Number( "m_flSlideAmount" );
			effect.DieOnCollisionChance = constraint.Flag( "m_bKillonContact" ) ? 1 : 0;
			effect.CollisionRadius = constraint.Number( "m_flRadiusScale", 1 );
		}

		foreach ( var renderer in data.Entries( "m_Renderers" ) )
		{
			if ( renderer.Flag( "m_bOnlyRenderInEffectsWaterPass" ) ) continue;
			if ( renderer.Flag( "m_bOnlyRenderInEffectsBloomPass" ) && (AddBloom( effect, renderer ) || !renderers.Contains( renderer )) ) continue;
			switch ( renderer.Text( "_class" ) )
			{
				case "C_OP_RenderSprites":
				case "C_OP_RenderTrails":
					AddSprite( go, effect, renderer );
					break;
				case "C_OP_RenderProjected":
					AddDecals( go, renderer );
					break;
				case "C_OP_RenderModels":
					AddModels( go, renderer );
					break;
				case "C_OP_RenderDeferredLight":
				case "C_OP_RenderStandardLight":
				case "C_OP_RenderOmni2Light":
					var light = go.AddComponent<ParticleLightRenderer>();
					light.MaximumLights = renderer.Index( "m_nMaxAllowed", 8 );
					light.CastShadows = renderer.Flag( "m_bCastShadows" );
					light.Scale = renderer.Number( "m_flRadiusMultiplier", 1 ) * 0.5f;
					light.Brightness = renderer.Number( "m_flIntensity", renderer.Number( "m_flAlphaScale", 1 ) );
					break;
				case "C_OP_RenderRopes":
				case "C_OP_RenderCables":
					var line = go.AddComponent<LineRenderer>();
					var path = go.AddComponent<ParticleLine>();
					path.Line = line;
					path.Effect = effect;
					path.SizeByIndex = sizeByIndex;
					path.Skin = skin;
					path.Scale = renderer.Number( "m_flRadiusScale", 1 );
					var opacity = operators.LastOrDefault( op => op.Text( "_class" ) == "C_OP_SetFloat" && op.Index( "m_nOutputField" ) == 16
						&& op.Input( "m_InputValue" ).Text( "m_nType" ) == "PF_TYPE_COLLECTION_AGE" ).Input( "m_InputValue" );
					path.Opacity = CollectionCurve( opacity );
					line.SplineInterpolation = Math.Clamp( renderer.Index( "m_nMinTesselation", 1 ), 1, 32 );
					var config = line.Texturing;
					var layers = renderer.Entries( "m_vecTexturesInput" ).Where( layer => layer.Flag( "m_bEnabled", true ) ).ToArray();
					var texture = renderer.Text( "m_hTexture" ) ?? layers.FirstOrDefault().Text( "m_hTexture" );
					if ( content.FindDependency( texture, ResourceType.Texture ) is { } rope )
						config.Texture = Texture.Load( rope, false );
					if ( content.FindDependency( renderer.Text( "m_hMaterial" ), ResourceType.Material ) is { } cable )
						config.Material = Material.Load( cable );
					var controls = layers.FirstOrDefault().Input( "m_TextureControls" );
					if ( config.Texture is { SequenceCount: > 0 } && config.Material is null )
					{
						path.Sheet = config.Texture;
						config.WorldSpace = false;
						config.Scale = controls.Number( "m_flFinalTextureScaleV", 1 );
						ConfigureRibbon( path, layers, texture, config.Scale );
					}
					else if ( renderer.Number( "m_flTextureVWorldSize" ) is > 0 and var length )
					{
						config.WorldSpace = true;
						config.UnitsPerTexture = length;
						config.Scroll = renderer.Number( "m_flTextureVScrollRate" ) / length;
						config.Offset = renderer.Number( "m_flTextureVOffset" ) / length;
					}
					if ( controls.Flag( "m_bClampUVs" ) )
						config.TextureAddressMode = Sandbox.Rendering.TextureAddressMode.Clamp;
					line.Texturing = config;
					line.UseVectorPoints = true;
					line.VectorPoints = [];
					line.Opaque = renderer.Text( "_class" ) == "C_OP_RenderCables";
					line.Additive = Additive( renderer );
					line.DepthFeather = DepthFeather( renderer );
					line.CastShadows = line.Opaque;
					line.Lighting = line.Opaque;
					break;
			}
		}
	}

	void ConfigureRibbon( ParticleLine path, KV[] layers, string texture, float scale )
	{
		var opacity = operators.LastOrDefault( op => op.Text( "_class" ) == "C_OP_SetFloat" && op.Index( "m_nOutputField" ) == 7
			&& op.Input( "m_InputValue" ).Text( "m_nType" ) == "PF_TYPE_PARTICLE_NUMBER_NORMALIZED" );
		var profile = opacity.Input( "m_InputValue" );
		Gradient gradient = Color.White;
		if ( profile.Text( "m_nMapType" ) == "PF_MAP_TYPE_CURVE" )
		{
			foreach ( var point in profile.Input( "m_Curve" ).Entries( "m_spline" ) )
				gradient.AddAlpha( point.Number( "x" ), point.Number( "y" ) );
			path.ReplaceAlpha = !ScalesValue( opacity );
		}
		path.Line.Color = gradient;

		if ( layers.Length < 2 || scale == 0 ) return;
		var detail = layers[1];
		if ( detail.Text( "m_hTexture" ) != texture
			|| detail.Text( "m_nTextureBlendMode" ) != "SPRITECARD_TEXTURE_BLEND_MOD2X"
			|| detail.Text( "m_nTextureChannels" ) != "SPRITECARD_TEXTURE_CHANNEL_MIX_RGB_RGBMASK" ) return;

		var repeat = detail.Input( "m_TextureControls" ).Number( "m_flFinalTextureScaleV", 1 );
		path.Detail = new Vector2( repeat / scale, detail.Number( "m_flTextureBlend", 1 ) );
	}

	static string TextureName( KV renderer ) =>
		renderer.Text( "m_hTexture" ) ?? renderer.Entries( "m_vecTexturesInput" )
			.FirstOrDefault( layer => layer.Flag( "m_bEnabled", true ) ).Text( "m_hTexture" );

	static bool Additive( KV renderer ) => renderer.Flag( "m_bAdditive" ) || renderer.Text( "m_nOutputBlendMode" ) is
		"PARTICLE_OUTPUT_BLEND_MODE_ADD" or "PARTICLE_OUTPUT_BLEND_MODE_HALF_BLEND_ADD" or
		"PARTICLE_OUTPUT_BLEND_MODE_LIGHTEN" or "PARTICLE_OUTPUT_BLEND_MODE_BLEND_ADD";

	void AddSprite( GameObject go, ParticleEffect effect, KV renderer )
	{
		var path = content.FindDependency( TextureName( renderer ), ResourceType.Texture );
		// Some games ship effects without their referenced sprite. Never use a glow as a refraction normal.
		if ( path is null && !renderer.Flag( "m_bRefract" ) )
			path = content.FindDependency( "materials/particle/particle_glow_01.vtex", ResourceType.Texture );
		if ( path is null ) return;
		var layer = renderer.Entries( "m_vecTexturesInput" ).FirstOrDefault( layer => layer.Flag( "m_bEnabled", true ) );
		var lit = initializers.Any( op => op.Text( "_class" ) == "C_INIT_ColorLitPerParticle" )
			|| renderer.Number( "m_flDiffuseAmount" ) > 0 && renderer.Number( "m_flSelfIllumAmount" ) < 1;
		if ( !lit && layer.Text( "m_nTextureChannels" ) == "SPRITECARD_TEXTURE_CHANNEL_MIX_RALPHA"
			&& AddRedAlphaSprite( effect, renderer, path ) ) return;
		if ( !lit && AddGradientSheet( effect, renderer, path ) ) return;
		if ( renderer == renderers[0] && !lit && !Additive( renderer ) && AddMaskedSprite( effect, renderer, path ) ) return;

		if ( layer.Text( "m_nTextureChannels" ) == "SPRITECARD_TEXTURE_CHANNEL_MIX_RGB_A_RGBALPHA"
			&& Additive( renderer ) && EmissionTint( renderer ) is { } tint )
		{
			if ( renderer != renderers[0] && AddMaskedSprite( effect, renderer, path, tint ) ) return;
			if ( renderer != renderers[0] ) effect = AddSpriteLayer( effect, renderer );
			effect.Tint *= tint;
			go = effect.GameObject;
		}

		var draw = go.AddComponent<ParticleSpriteRenderer>();
		var luminance = layer.Text( "m_nTextureBlendMode" ) == "SPRITECARD_TEXTURE_BLEND_LUMINANCE";
		draw.Sprite = GameResource.Load<Sprite>( path + (luminance ? "/luminance.sprite" : "/static.sprite") );
		// RGB-alpha cards carry emission on black with an opaque alpha channel.
		// Preserve their animated sheet and let black contribute zero to the framebuffer.
		draw.Additive = Additive( renderer ) || (renderer.Number( "m_flAddSelfAmount" ) > 0
			&& layer.Text( "m_nTextureChannels" ) == "SPRITECARD_TEXTURE_CHANNEL_MIX_RGBA_RGBALPHA" );
		if ( renderer.Flag( "m_bRefract" ) )
		{
			draw.Refraction = true;
			draw.NormalTexture = draw.RenderTexture;
			draw.RefractionStrength = renderer.Value( "m_flRefractAmount", 1 );
		}
		if ( renderer == renderers[0] && draw.RenderTexture is { SequenceCount: > 0 } sheet )
		{
			int first = (int)effect.SequenceId.Evaluate( 0, 0 );
			int frames = sheet.GetSequenceFrameCount( first );
			if ( frames > 0 )
			{
				// The sprite renderer advances in cycles per second, even on a sheet authored in FPS.
				if ( renderer.Flag( "m_bAnimateInFPS" ) )
					effect.SequenceSpeed = renderer.Value( "m_flAnimationRate", 0.1f, 1f / frames );
				var lifetime = initializers.FirstOrDefault( i => i.Text( "_class" ) == "C_INIT_SequenceLifeTime" );
				if ( lifetime.Number( "m_flFramerate" ) is > 0 and var fps )
					effect.Lifetime = frames / fps;
			}
		}
		draw.Lighting = lit;
		draw.Shadows = renderer.Flag( "m_bParticleShadows" );
		draw.Scale = ControlValue( renderer.Input( "m_flRadiusScale" ) ) ?? renderer.Number( "m_flRadiusScale", 1 );
		draw.DepthFeather = DepthFeather( renderer );
		if ( renderer.Text( "_class" ) == "C_OP_RenderSprites" || renderer.Flag( "m_bEnableFadingAndClamping" ) )
		{
			var start = renderer.Number( "m_flStartFadeSize", -1 );
			var end = renderer.Number( "m_flEndFadeSize" );
			if ( start >= 0 && end > start ) draw.ApparentSizeFade = new( start, end );
		}
		if ( data.Flag( "m_bShouldSort" ) ) draw.SortMode = ParticleSpriteRenderer.ParticleSortMode.ByDistance;
		draw.Alignment = renderer.GetValueOrDefault( "m_nOrientationType" )?.ToString() switch
		{
			"2" or "PARTICLE_ORIENTATION_WORLD_Z_ALIGNED" => ParticleSpriteRenderer.BillboardAlignment.RotateToCamera,
			"5" or "PARTICLE_ORIENTATION_FULL_3AXIS_ROTATION" => ParticleSpriteRenderer.BillboardAlignment.Object,
			"3" or "PARTICLE_ORIENTATION_ALIGN_TO_PARTICLE_NORMAL" => ParticleSpriteRenderer.BillboardAlignment.Particle,
			_ => ParticleSpriteRenderer.BillboardAlignment.LookAtCamera
		};
		if ( renderer.Text( "_class" ) != "C_OP_RenderTrails" ) return;

		draw.FaceVelocity = true;
		draw.VelocityStretch = true;
		draw.LeadingTrail = false;
		draw.StretchFadeIn = renderer.Number( "m_flLengthFadeInTime" );

		// Renderer scale affects both dimensions in s&box. Source sets width and length independently.
		var width = draw.Scale > 0 ? draw.Scale : 1;
		draw.StretchLengthLimits = new Vector2( renderer.Number( "m_flMinLength" ), renderer.Number( "m_flMaxLength", 2000 ) ) / width;
		var lengthScale = renderer.Number( "m_flLengthScale", 1 ) / width;
		draw.StretchTime = TrailTime( lengthScale );

		// Only a single burst shares one age across the whole renderer.
		if ( data.Index( "m_nInitialParticles" ) != 0 || data.Items( "m_Emitters" ) is not [KV emitter]
			|| emitter.Text( "_class" ) != "C_OP_InstantaneousEmitter" ) return;
		var ramp = operators.FirstOrDefault( op => op.Text( "_class" ) == "C_OP_RampScalarLinearSimple" && op.Index( "m_nField" ) == 10 );
		// Collection initializers roll once per burst, before the per-particle multipliers.
		var length = BurstScale( 10 );
		var radius = BurstScale( 3 );
		if ( ramp is null && length is null && radius is null ) return;
		var trail = go.AddComponent<ParticleBurstTrail>();
		trail.Renderer = draw;
		trail.Initial = draw.StretchTime;
		trail.LengthScale = length ?? 1;
		trail.RadiusScale = radius ?? 1;
		trail.Rate = ramp.Number( "m_Rate" ) * lengthScale;
		trail.Interval = new( ramp.Number( "m_flStartTime" ), ramp.Number( "m_flEndTime", 1 ) );
	}

	ParticleFloat? BurstScale( int field )
	{
		var value = initializers.LastOrDefault( op => op.Text( "_class" ) == "C_INIT_InitFloatCollection" && op.Index( "m_nOutputField", 3 ) == field );
		if ( value is null || !initializers.Any( op => op.Text( "_class" ) == "C_INIT_InitFloat" && op.Index( "m_nOutputField", 3 ) == field && ScalesValue( op ) ) )
			return null;
		return value.Value( "m_InputValue", 1 );
	}

	ParticleFloat TrailTime( float scale )
	{
		ParticleFloat length = 0.1f;
		foreach ( var op in initializers )
		{
			if ( op.Text( "_class" ) == "C_INIT_RandomTrailLength" )
				length = ParticleData.Range( op.Number( "m_flMinLength", 0.1f ), op.Number( "m_flMaxLength", 0.1f ) );
			if ( op.Text( "_class" ) != "C_INIT_InitFloat" || op.Index( "m_nOutputField" ) != 10 ) continue;
			var input = op.Input( "m_InputValue" );
			if ( input.Text( "m_nType" ) != "PF_TYPE_CONTROL_POINT_COMPONENT" )
				length = op.Value( "m_InputValue", 0.1f );
			else if ( ControlValue( input ) is { } value )
				length = ScalesValue( op ) ? Scaled( length, value ) : value;
		}

		length = Scaled( length, scale );
		foreach ( var op in operators )
		{
			if ( op.Text( "_class" ) != "C_OP_SetFloat" || op.Index( "m_nOutputField" ) != 10 ) continue;
			var input = op.Input( "m_InputValue" );
			if ( input.Text( "m_nType" ) != "PF_TYPE_PARTICLE_AGE_NORMALIZED" ) continue;
			if ( !ScalesValue( op ) ) return op.Value( "m_InputValue", scale: scale );
			if ( length.IsConstant ) return op.Value( "m_InputValue", scale: length.ConstantValue );
			if ( length.Type != ParticleFloat.ValueType.Range || input.Text( "m_nMapType" ) != "PF_MAP_TYPE_CURVE" ) continue;
			return new ParticleFloat
			{
				Type = ParticleFloat.ValueType.CurveRange,
				Evaluation = ParticleFloat.EvaluationType.Life,
				CurveA = ParticleData.Spline( input, length.ConstantA ),
				CurveB = ParticleData.Spline( input, length.ConstantB )
			};
		}
		return length;
	}

	void AddDecals( GameObject go, KV renderer )
	{
		var decals = renderer.Entries( "m_vecProjectedMaterials" ).Select( v => v.Text( "m_hMaterial" ) )
			.Append( renderer.Text( "m_hProjectedMaterial" ) )
			.Select( name => content.FindDependency( name, ResourceType.Material ) )
			.Where( path => path is not null )
			.Select( path => GameResource.Load<DecalDefinition>( path + "/projected.decal" ) )
			.Where( decal => decal?.ColorTexture is not null ).ToList();
		if ( decals.Count == 0 ) return;
		var draw = go.AddComponent<ParticleProjection>();
		draw.Decals = decals;
		draw.Depth = new( renderer.Number( "m_flMinProjectionDepth" ), renderer.Number( "m_flMaxProjectionDepth" ) );
		draw.AlignToNormal = renderer.Flag( "m_bOrientToNormal" );
	}

	void AddModels( GameObject go, KV renderer )
	{
		var models = renderer.Entries( "m_ModelList" )
			.Select( item => content.FindDependency( item.Text( "m_model" ), ResourceType.Model ) )
			.Where( path => path is not null ).Select( path => Model.Load( path ) )
			.Where( model => model is { IsError: false } ).ToList();
		if ( models.Count == 0 ) return;
		var draw = go.AddComponent<ParticleModelRenderer>();
		draw.Choices = models.ConvertAll( model => (ParticleModelRenderer.ModelEntry)model );
		draw.Scale = renderer.Number( "m_flRadiusScale", 1 ) * 0.5f;
		draw.CastShadows = !renderer.Flag( "m_bDisableShadows" );
		if ( content.FindDependency( renderer.Text( "m_hOverrideMaterial" ), ResourceType.Material ) is { } material )
			draw.MaterialOverride = Material.Load( material );
	}
}
