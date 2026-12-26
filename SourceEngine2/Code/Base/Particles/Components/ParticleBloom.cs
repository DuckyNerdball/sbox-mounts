using Sandbox;
using System;
using System.Collections.Generic;

namespace SourceEngine2.Base;

/// <summary>Collect the dedicated bloom cards of a particle hierarchy into one half-resolution HDR pass.</summary>
[Hide]
sealed class ParticleBloom : Renderer, Component.ExecuteInEditor
{
	public sealed class Card
	{
		public ParticleEffect Source { get; set; }
		public ParticleMaskedSprite.Layer Layer { get; set; }
		internal readonly RenderAttributes Attributes = new();
		float age;

		internal void Enable()
		{
			age = 0;
			Layer.Bind( Attributes, true, true );
			Layer.Update( Attributes, age );
			Source.OnPostStep += Step;
		}

		internal void Disable()
		{
			if ( Source.IsValid() ) Source.OnPostStep -= Step;
		}

		void Step( float dt )
		{
			age += dt;
			Layer.Update( Attributes, age );
		}

		internal bool Visible => Source.IsValid() && Source.Active && Source.Particles.Count != 0;
	}

	[Property] public List<Card> Cards { get; set; } = [];

	SceneCustomObject batch;
	Material material, composite;

	protected override void OnEnabled()
	{
		foreach ( var card in Cards ) card.Enable();
		material = Material.FromShader( "shaders/source2/particle_masked_sprite.shader" );
		composite = Material.FromShader( "shaders/source2/particle_bloom.shader" );
		batch = new SceneCustomObject( Scene.SceneWorld ) { RenderOverride = Draw };
		batch.Flags.IsOpaque = false;
		batch.Flags.IsTranslucent = true;
		batch.Flags.CastShadows = false;
		RenderOptions.Apply( batch );
	}

	protected override void OnDisabled()
	{
		foreach ( var card in Cards ) card.Disable();
		batch?.Delete();
		batch = null;
	}

	protected override void OnPreRender()
	{
		BBox? bounds = null;
		foreach ( var card in Cards )
		{
			if ( !card.Visible ) continue;
			var source = card.Source;
			var area = source.ParticleBounds.Grow( source.MaxParticleSize * MathF.Abs( source.WorldScale.x ) * card.Layer.RadiusScale );
			bounds = bounds?.AddBBox( area ) ?? area;
		}
		batch.RenderingEnabled = bounds.HasValue;
		if ( bounds is { } box ) batch.Bounds = box;
	}

	void Draw( SceneObject obj )
	{
		var viewport = Graphics.Viewport;
		if ( viewport.Width < 32 || viewport.Height < 32 ) return;
		var target = Graphics.RenderTarget;
		// Keep the halo the same fraction of the view at different resolutions.
		var halo = MathF.Max( 0, MathF.Log2( viewport.Height / 32 ) );
		using var glow = RenderTarget.GetTemporary( 2, ImageFormat.R11G11B10F, ImageFormat.None, numMips: 1 + (int)MathF.Ceiling( halo ) );
		try
		{
			Graphics.RenderTarget = glow;
			Graphics.Clear( Color.Transparent, true, false, false );
			foreach ( var card in Cards )
			{
				if ( card.Visible ) ParticleMaskedSprite.DrawLayer( card.Source, material, card.Layer, card.Attributes, 1, 0 );
			}
		}
		finally
		{
			Graphics.RenderTarget = target;
			Graphics.Viewport = viewport;
		}

		Graphics.GenerateMipMaps( glow.ColorTarget, Graphics.DownsampleMethod.GaussianBlur );
		Attributes.Set( "ParticleBloom", glow.ColorTarget );
		Attributes.Set( "HaloMip", halo );
		Graphics.Blit( composite, Attributes );
	}
}
