using Sandbox;
using System;

namespace SourceEngine2.Base;

/// <summary>Animated sprite sheets with scrolling opacity masks. Keep emission after the base draw in the same translucent batch.</summary>
[Hide]
sealed class ParticleMaskedSprite : Renderer, Component.ExecuteInEditor
{
	public sealed class Layer
	{
		internal bool HasControls;
		public bool Aligned { get; set; }
		public bool Plain { get; set; }
		public bool RgbAlpha { get; set; }
		public bool RedAlpha { get; set; }
		public Texture Sheet { get; set; }
		public Vector4 SheetUV { get; set; } = new( 1, 1, 0, 0 );
		public Texture Motion { get; set; }
		public float MotionDistance { get; set; }
		public Texture Mask { get; set; }
		public Texture Lookup { get; set; }
		public bool FitLifetime { get; set; }
		public ParticleFloat? FrameScale { get; set; }
		public float LookupBlend { get; set; }
		public bool ReplaceColor { get; set; }
		public bool LookupRgbOnly { get; set; }
		public float ZoomRate { get; set; }
		public float MaskStrength { get; set; }
		public bool MaskUsesSheetAlpha { get; set; }
		public Curve? LookupTransition { get; set; }
		public float Desaturation { get; set; }
		public Gradient? ColorOverTime { get; set; }
		public Curve ColorTime { get; set; }
		public float RadiusScale { get; set; } = 1;
		public float CenterOffset { get; set; }
		public float TailAlpha { get; set; } = 1;
		public Curve Blend { get; set; }
		public Vector2 UVOffset { get; set; }
		public Vector2 UVScale { get; set; } = Vector2.One;
		public float Rotation { get; set; }
		public bool RandomizeOffsets { get; set; }
		public Color Tint { get; set; } = Color.White;
		public float DepthFeather { get; set; }
		public Vector2 SizeFade { get; set; }
		public Vector2 SoftEdges { get; set; }

		public ParticleFloat Length { get; set; } = 1;
		public bool FromVelocity { get; set; }
		public float MinLength { get; set; }
		public float LengthFade { get; set; }
		public float Head { get; set; } = 1;
		public float MaxLength { get; set; }
		public float ForwardShift { get; set; }
		public float RadiusLimit { get; set; }
		public float Taper { get; set; } = 1;
		public Vector3 NormalOffset { get; set; }
		public Vector3 NormalStep { get; set; }
		public Vector3 AnchorStep { get; set; }

		internal Vector3 TrailAxis( Particle p )
		{
			if ( FromVelocity ) return p.Velocity;

			// The scratch point accumulates the same delta each simulation step, even when several views draw it.
			var normal = NormalOffset + NormalStep * p.Frame;
			var anchor = p.StartPosition + AnchorStep * p.Frame;
			if ( normal != Vector3.Zero ) anchor += p.StartAngles.Forward * normal;
			return p.Position - anchor;
		}

		// A lifetime trail and a manual sprite can share particles. Only the sprite reads the frame attribute.
		internal float FrameTime( Particle p )
		{
			var time = p.SequenceTime;
			if ( FitLifetime ) return time.y;
			var frame = Math.Max( 0, time.x );
			return FrameScale is { } scale ? frame * scale.Evaluate( p, 7234 ) : frame + time.y + time.z;
		}

		internal void Bind( RenderAttributes attributes, bool subtract, bool bloom = false )
		{
			attributes.SetCombo( "D_BLOOM", bloom ? 1 : 0 );
			attributes.SetCombo( "D_MODE", Plain ? 4 : RedAlpha ? 3 : Lookup is not null ? 2 : subtract ? 1 : 0 );
			attributes.Set( "Sheet", Sheet );
			attributes.Set( "SheetUV", SheetUV );
			attributes.Set( "RgbAlpha", RgbAlpha ? 1f : 0f );
			attributes.SetCombo( "D_MOTION", Motion is not null ? 1 : 0 );
			if ( Motion is not null )
			{
				attributes.Set( "Motion", Motion );
				attributes.Set( "MotionScale", new Vector2( MotionDistance / Sheet.Width, MotionDistance / Sheet.Height ) );
			}
			attributes.Set( "TailAlpha", TailAlpha );
			if ( Lookup is not null )
			{
				attributes.Set( "Lookup", Lookup );
				attributes.Set( "LookupBlend", LookupBlend );
				attributes.Set( "ReplaceColor", ReplaceColor ? 1f : 0f );
				attributes.Set( "LookupRgbOnly", LookupRgbOnly ? 1f : 0f );
				attributes.Set( "MaskBlend", MaskStrength );
				attributes.Set( "MaskUsesSheetAlpha", MaskUsesSheetAlpha ? 1f : 0f );
			}
			attributes.Set( "Desaturation", Desaturation );
			attributes.Set( "SoftEdges", SoftEdges );
			attributes.Set( "Mask", Mask ?? Texture.White );
			attributes.Set( "MaskScale", UVScale );
			attributes.Set( "Tint", new Vector4( Tint.r, Tint.g, Tint.b, Tint.a ) );
			attributes.Set( "DepthFeather", DepthFeather );
		}

		internal void Update( RenderAttributes attributes, float age )
		{
			if ( ColorOverTime is { } gradient )
			{
				var color = gradient.Evaluate( ColorTime.Evaluate( age ) ) * Tint;
				attributes.Set( "Tint", new Vector4( color.r, color.g, color.b, color.a ) );
			}
			if ( Lookup is not null )
				attributes.Set( "LookupTransition", LookupTransition?.Evaluate( age ) ?? 0 );
			else if ( Mask is not null )
				attributes.Set( "MaskBlend", Blend.Evaluate( age ) );
			attributes.Set( "SheetData", Sheet.SequenceData );
			if ( Motion is not null ) attributes.Set( "MotionData", Motion.SequenceData );
		}
	}

	[Property] public ParticleEffect Source { get; set; }
	[Property] public Layer BaseLayer { get; set; }
	[Property] public Layer Emission { get; set; }
	[Property] public ParticleFloat Scale { get; set; } = 1;
	[Property] public ParticleFloat Offset { get; set; }

	[ThreadStatic] static VertexBuffer vertices;
	SceneCustomObject batch;
	Material material;
	RenderAttributes emissionAttributes;
	float age;

	protected override void OnEnabled()
	{
		material = Material.FromShader( "shaders/source2/particle_masked_sprite.shader" );
		batch = new SceneCustomObject( Scene.SceneWorld ) { RenderOverride = Draw };
		batch.Flags.IsOpaque = false;
		batch.Flags.IsTranslucent = true;
		batch.Flags.CastShadows = false;
		RenderOptions.Apply( batch );
		BaseLayer.Bind( Attributes, true );
		Emission?.Bind( emissionAttributes ??= new(), false );
		age = 0;
		Source.OnPostStep += Update;
	}

	protected override void OnDisabled()
	{
		if ( Source.IsValid() ) Source.OnPostStep -= Update;
		batch?.Delete();
		batch = null;
	}

	void Update( float dt )
	{
		age += dt;
		batch.Bounds = Source.ParticleBounds.Grow( Source.MaxParticleSize * MathF.Abs( WorldScale.x ) );
		BaseLayer.Update( Attributes, age );
		Emission?.Update( emissionAttributes, age );
	}

	void Draw( SceneObject obj )
	{
		if ( !Source.IsValid() || !Source.Active || Source.Particles.Count == 0 ) return;
		DrawLayer( Source, material, BaseLayer, Attributes, Scale, Offset );
		if ( Emission is not null ) DrawLayer( Source, material, Emission, emissionAttributes, Scale, Offset, Emission.Lookup is null );
	}

	internal static void DrawLayer( ParticleEffect source, Material material, Layer layer, RenderAttributes attributes,
		ParticleFloat scale, ParticleFloat offset, bool emission = false )
	{
		var buffer = vertices ??= new VertexBuffer();
		buffer.Init( true );
		var camera = Graphics.CameraRotation;
		var position = Graphics.CameraPosition;
		var halfScale = MathF.Abs( source.WorldScale.x ) * 0.5f;
		var fadeRange = layer.SizeFade;
		foreach ( var p in source.Particles )
		{
			var half = p.Size * (halfScale * layer.RadiusScale);
			var fade = 1f;
			if ( fadeRange.y > fadeRange.x )
			{
				var ratio = MathF.Max( half.x, half.y ) / MathF.Max( 0.0001f, position.Distance( p.Position ) );
				fade -= MathX.Remap( ratio, fadeRange.x, fadeRange.y );
			}
			if ( fade <= 0 || p.Alpha <= 0 ) continue;
			var rot = layer.Aligned ? p.Angles.ToRotation() : camera * Rotation.FromRoll( p.Angles.roll );
			var right = rot.Right * half.x;
			var up = rot.Up * half.y;
			var center = p.Position + up * layer.CenterOffset;
			if ( layer.MaxLength > 0 )
			{
				var axis = layer.TrailAxis( p );
				var length = axis.Length * layer.Length.Evaluate( p, 7193 );
				if ( layer.LengthFade > 0 ) length *= Math.Min( 1, p.Age / layer.LengthFade );
				length = length.Clamp( layer.MinLength, layer.MaxLength );
				if ( length <= 0 ) continue;
				up = axis.Normal * (length * 0.5f);
				var radius = layer.RadiusLimit > 0 ? Math.Min( half.x, length * layer.RadiusLimit ) : half.x;
				right = Vector3.Cross( up, position - p.Position ).Normal * radius;
				center += up * (layer.ForwardShift * 2 - 1);
			}
			var color = !emission ? p.Color : source.Gradient.Evaluate( p, 2 );
			buffer.Default.Color = color.WithAlphaMultiplied( p.Alpha * fade );
			buffer.Default.TexCoord0 = new( 0, 0, p.Sequence, layer.FrameTime( p ) );
			if ( layer.Lookup is not null && layer.Mask is not null )
				buffer.Default.TexCoord1 = new( 0, 0, p.Age * layer.ZoomRate, 0 );
			else if ( layer.Mask is not null )
			{
				var uv = layer.UVOffset + Vector2.One * offset.Evaluate( p, 0 );
				if ( layer.RandomizeOffsets ) uv += new Vector2( p.Rand( 0 ), p.Rand( 1 ) );
				var zoom = scale.Evaluate( p, 0 );
				buffer.Default.TexCoord1 = new( uv.x, uv.y, zoom, layer.Rotation * zoom );
			}
			buffer.AddQuad( center - right * layer.Head + up, center + right * layer.Head + up, center + right * layer.Taper - up, center - right * layer.Taper - up );
		}
		buffer.Draw( material, attributes );
	}
}
