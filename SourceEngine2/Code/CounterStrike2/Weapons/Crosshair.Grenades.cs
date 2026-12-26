using Sandbox;
using System;

namespace SourceEngine2.CounterStrike2;

static partial class Crosshair
{
	[ConVar( "cs2_grenadecrosshair_keepusercrosshair", ConVarFlags.Saved )]
	internal static bool KeepCrosshair { get; set; } = true;

	[ConVar( "cs2_grenadecrosshair_smoke", ConVarFlags.Saved )]
	static bool Smoke { get; set; } = true;

	[ConVar( "cs2_grenadecrosshairdelay_smoke", ConVarFlags.Saved, Min = 0, Max = 5 )]
	static float SmokeDelay { get; set; } = 2;

	[ConVar( "cs2_grenadecrosshair_explosive", ConVarFlags.Saved )]
	static bool Explosive { get; set; } = true;

	[ConVar( "cs2_grenadecrosshairdelay_explosive", ConVarFlags.Saved, Min = 0, Max = 5 )]
	static float ExplosiveDelay { get; set; } = 2;

	[ConVar( "cs2_grenadecrosshair_fire", ConVarFlags.Saved )]
	static bool Fire { get; set; } = true;

	[ConVar( "cs2_grenadecrosshairdelay_fire", ConVarFlags.Saved, Min = 0, Max = 5 )]
	static float FireDelay { get; set; } = 2;

	[ConVar( "cs2_grenadecrosshair_flash", ConVarFlags.Saved )]
	static bool Flash { get; set; } = true;

	[ConVar( "cs2_grenadecrosshairdelay_flash", ConVarFlags.Saved, Min = 0, Max = 5 )]
	static float FlashDelay { get; set; } = 2;

	[ConVar( "cs2_grenadecrosshair_decoy", ConVarFlags.Saved )]
	static bool Decoy { get; set; } = true;

	[ConVar( "cs2_grenadecrosshairdelay_decoy", ConVarFlags.Saved, Min = 0, Max = 5 )]
	static float DecoyDelay { get; set; } = 2;

	internal static float GuideAlpha( string kind, float held )
	{
		var delay = kind switch
		{
			"smokegrenade" when Smoke => SmokeDelay,
			"hegrenade" when Explosive => ExplosiveDelay,
			"molotov" or "incgrenade" when Fire => FireDelay,
			"flashbang" when Flash => FlashDelay,
			"decoy" when Decoy => DecoyDelay,
			_ => float.PositiveInfinity
		};
		return ((held - delay) / 0.2f).Clamp( 0, 1 );
	}

	// CS2 marks ten-degree steps on either side of the aim ray.
	static readonly (float Tangent, int Length, string X, string Y)[] Ticks = BuildTicks();

	static (float, int, string, string)[] BuildTicks()
	{
		var ticks = new (float, int, string, string)[16];
		int count = 0;
		for ( int i = 1; i <= 8; i++ )
		{
			float tangent = MathF.Tan( (i * 10f).DegreeToRadian() );
			int length = (int)(10 * MathF.Pow( 1.1f, i - 1 ));
			ticks[count++] = (tangent, length, $"{i}x", $"{i}y");
			ticks[count++] = (-tangent, length, $"-{i}x", $"-{i}y");
		}
		return ticks;
	}

	internal static void DrawGuides( Painter painter, CameraComponent camera, Vector2 center, float alpha )
	{
		using var scope = painter.Scope();
		var size = camera.ScreenRect.Size;
		var color = Tint.WithAlpha( Tint.a * alpha );
		var scale = size.y / 1080;
		var width = MathF.Max( 1, MathF.Round( scale * 2 ) );
		var origin = new Vector2( MathF.Floor( center.x - width / 2 ), MathF.Floor( center.y - width / 2 ) );
		painter.Stroke = Stroke.None;
		painter.Fill = color;
		painter.Rect( new Rect( 0, origin.y, size.x, width ) );
		painter.Rect( new Rect( origin.x, 0, width, size.y ) );

		var font = MathF.Round( 15 * scale );
		var label = new Vector2( font * 3, font * 1.5f );
		var focal = FocalLength( camera );
		var style = new TextStyle( "Roboto", font, color ) { FontWeight = 600, Alignment = TextFlag.Center };
		foreach ( var (tangent, length, xLabel, yLabel) in Ticks )
		{
			float offset = tangent * focal;
			float x = origin.x + MathF.CopySign( MathF.Ceiling( MathF.Abs( offset ) ), offset );
			float y = origin.y - MathF.Truncate( offset );
			if ( x >= 0 && x < size.x )
			{
				painter.Rect( new Rect( x, center.y - length, width, length * 2 ) );
				painter.TextStyle = style;
				painter.Text( xLabel, new Rect( x + (width - label.x) / 2, center.y + length, label.x, label.y ) );
			}
			if ( y >= 0 && y < size.y )
			{
				painter.Rect( new Rect( center.x - length, y, length * 2, width ) );
				painter.TextStyle = style with { Alignment = TextFlag.LeftCenter };
				painter.Text( yLabel, new Rect( center.x + length + font / 2, y + (width - label.y) / 2, label.x, label.y ) );
			}
		}
	}
}
