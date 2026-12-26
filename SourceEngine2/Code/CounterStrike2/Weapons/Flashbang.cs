using Sandbox;
using Sandbox.Rendering;
using System;
using System.Linq;

namespace SourceEngine2.CounterStrike2;

public sealed class Flashbang : Component
{
	TimeUntil expires;
	readonly CommandList commands = new( "CS2 Flashbang" );
	CameraComponent camera;
	Material material;
	Texture frame;

	internal static void Blind( Scene scene, Vector3 position )
	{
		if ( !scene.Camera.IsValid() ) return;
		var viewer = scene.GetAll<PlayerController>().FirstOrDefault( p => p.Active && !p.IsProxy && p.UseCameraControls );
		var eye = viewer?.EyeTransform ?? scene.Camera.WorldTransform;
		position += Vector3.Up;
		var delta = position - eye.Position;
		var distance = delta.Length;
		if ( distance >= 3000 ) return;
		var trace = scene.Trace.Ray( position, eye.Position ).WithoutTags( "trigger", "playerclip" );
		if ( viewer.IsValid() ) trace = trace.IgnoreGameObjectHierarchy( viewer.GameObject );
		if ( trace.Run().Hit ) return;

		// CS2 uses four eye-direction bands, each with linear distance falloff.
		var exposure = eye.Forward.Dot( delta.Normal ) switch
		{
			>= 0.6f => 2.5f,
			>= 0.3f => 1.75f,
			>= -0.2f => 1,
			_ => 0.5f
		};
		var duration = 3 * (1 - distance / 3000) * exposure / 1.4f;
		var effect = scene.GetAll<Flashbang>().FirstOrDefault();
		if ( !effect.IsValid() )
		{
			var go = new GameObject( false, "Flashbang" ) { NetworkMode = NetworkMode.Never };
			effect = go.AddComponent<Flashbang>();
			go.Enabled = true;
		}
		if ( effect.expires > duration ) return;
		effect.expires = duration;
		effect.ResetFrame();
		Ringing( duration )?.Play( eye.Position );
	}

	// All three events play the same sample. Match the volume envelope to the exposure.
	static WeaponSound Ringing( float duration )
	{
		var sound = WeaponLibrary.Sound( "Flashbang.Ring.Short" );
		if ( sound?.Envelope?.Duration >= duration ) return sound;

		sound = WeaponLibrary.Sound( "Flashbang.Ring.Medium" );
		if ( sound?.Envelope?.Duration >= duration ) return sound;

		return WeaponLibrary.Sound( "Flashbang.Ring.Long" );
	}

	protected override void OnUpdate()
	{
		if ( expires <= 0 ) GameObject.Destroy();
	}

	protected override void OnPreRender()
	{
		if ( Scene.Camera is not { } view || expires <= 0 ) return;
		var size = view.ScreenRect.Size;
		if ( size.x < 1 || size.y < 1 ) return;

		commands.Reset();
		if ( camera != view )
		{
			ResetFrame();
			camera = view;
			camera.AddCommandList( commands, Stage.AfterPostProcess );
			material ??= Material.FromShader( "shaders/cs2/flashbang.shader" );
			// Freeze the view at detonation, before the HUD and the flash itself.
			frame = Texture.CreateRenderTarget().WithSize( (int)size.x, (int)size.y ).WithFormat( ImageFormat.R11G11B10F ).Create();
			commands.Attributes.GrabFrameTexture( "FlashFrame" );
			commands.SetRenderTarget( RenderTarget.From( frame ) );
			commands.Attributes.Set( "FlashWeights", new Vector3( 0, 0, 1 ) );
			commands.Blit( material );
			commands.ClearRenderTarget();
		}

		// Both layers ramp up in 100 ms. Only the white layer uses a fixed three-second fade.
		float rise = MathF.Max( 0, expires.Passed ) / 0.1f;
		float white = (expires.Relative / 3).Clamp( 0, 1 );
		float image = rise < 1 ? rise : 1 - expires.Fraction;
		white = rise < 1 ? rise : white * white;
		commands.Attributes.Set( "FlashFrame", frame );
		commands.Attributes.Set( "FlashWeights", new Vector3( 4 * MathF.Pow( image, 2.2f ), MathF.Pow( white, 2.2f ), 0 ) );
		commands.Blit( material );
	}

	protected override void OnDisabled() => ResetFrame();

	void ResetFrame()
	{
		if ( camera.IsValid() ) camera.RemoveCommandList( commands );
		camera = null;
		frame?.Dispose();
		frame = null;
	}
}
