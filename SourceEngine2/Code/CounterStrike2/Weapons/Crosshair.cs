using Sandbox;
using System;

namespace SourceEngine2.CounterStrike2;

static partial class Crosshair
{
	// Values follow CS2's cl_crosshairstyle, including the older split cross.
	enum Style { Dynamic, DynamicCircle, Legacy, Circle, Static, ShotFeedback, Dot, DynamicQuad, Square, Quad }

	[ConVar( "cs2_crosshairstyle", ConVarFlags.Saved, Min = 0, Max = 9,
		Help = "0 Dynamic cross, 1 Dynamic circle, 2 Classic, 3 Circle, 4 Cross, 5 Shot feedback, 6 Dot, 7 Dynamic quad, 8 Square, 9 Quad." )]
	static int Shape { get; set; } = (int)Style.DynamicQuad;

	[ConVar( "cs2_crosshair_recoil", ConVarFlags.Saved )]
	internal static bool FollowRecoil { get; set; } = true;

	[ConVar( "cs2_crosshairdot", ConVarFlags.Saved )]
	static bool Dot { get; set; }

	[ConVar( "cs2_crosshair_t", ConVarFlags.Saved )]
	static bool TStyle { get; set; }

	[ConVar( "cs2_crosshair_dynamic_spread_limit", ConVarFlags.Saved, Min = 0, Max = 255 )]
	static float SpreadLimit { get; set; } = 255;

	[ConVar( "cs2_crosshair_dynamic_splitdist", ConVarFlags.Saved, Min = 0, Max = 127 )]
	static float SplitDistance { get; set; } = 3;

	[ConVar( "cs2_crosshair_dynamic_maxdist_splitratio", ConVarFlags.Saved, Min = 0, Max = 1 )]
	static float SplitRatio { get; set; } = 1;

	[ConVar( "cs2_crosshair_dynamic_splitalpha_innermod", ConVarFlags.Saved, Min = 0, Max = 1 )]
	static float SplitInnerAlpha { get; set; }

	[ConVar( "cs2_crosshair_dynamic_splitalpha_outermod", ConVarFlags.Saved, Min = 0.3f, Max = 1 )]
	static float SplitOuterAlpha { get; set; } = 1;

	[ConVar( "cs2_crosshair_gap", ConVarFlags.Saved, Min = -3840, Max = 3840 )]
	static float Gap { get; set; } = 4;

	[ConVar( "cs2_crosshair_length", ConVarFlags.Saved, Min = 0, Max = 255 )]
	static float Length { get; set; } = 8;

	[ConVar( "cs2_crosshair_thickness", ConVarFlags.Saved, Min = 0, Max = 32 )]
	static float Thickness { get; set; } = 2;

	[ConVar( "cs2_crosshair_drawoutline", ConVarFlags.Saved, Min = 0, Max = 2, Help = "0 Off, 1 Full, 2 Half." )]
	static int Outline { get; set; } = 1;

	[ConVar( "cs2_crosshaircolor", ConVarFlags.Saved )]
	internal static Color Tint { get; set; } = Color.Green;

	[ConVar( "cs2_crosshairoutline", ConVarFlags.Saved )]
	static Color OutlineTint { get; set; } = Color.Black;

	[ConVar( "cs2_crosshair_sniper_width", ConVarFlags.Saved, Min = 1 )]
	static int SniperWidth { get; set; } = 1;

	public static void Draw( Painter painter, Vector2 center, float height, float spread = 0, float kick = 0 )
	{
		if ( height <= 0 ) return;
		using var scope = painter.Scope();

		// The default dimensions are authored at 1080p. Keep straight edges on pixel boundaries.
		var style = (Style)Shape;
		var scale = height / 1080;
		var width = MathF.Max( 1, MathF.Round( Thickness * scale ) );
		var length = MathF.Round( Length * scale );
		var gap = MathF.Round( Gap * scale );
		var half = width / 2;
		center = new Vector2( MathF.Floor( center.x - half ), MathF.Floor( center.y - half ) ) + Vector2.One * half;

		painter.Stroke = Stroke.None;
		var radius = MathF.Max( width, gap );
		var fade = 0f;
		if ( style is Style.Dynamic or Style.DynamicCircle or Style.DynamicQuad )
		{
			radius = MathF.Max( width, SpreadRadius( spread, scale ) );
			fade = ((spread / scale - 5) / 216).Clamp( 0, 0.8f );
		}

		// Draw every outline before the fill so the ring never cuts through the cross.
		for ( int pass = Outline == 0 ? 0 : 1; pass >= 0; pass-- )
		{
			var border = pass == 0 ? 0 : Outline == 2 ? 0.5f : 1;
			var color = pass == 0 ? Tint : OutlineTint;
			painter.Fill = color;
			if ( Dot || style == Style.Dot )
				painter.Rect( new Rect( center - Vector2.One * half, Vector2.One * width ).Grow( border ) );

			switch ( style )
			{
				case Style.Dot:
					break;
				case Style.Dynamic:
					painter.Fill = color.WithAlpha( color.a * (1 - fade) );
					Cross( painter, center, radius, width, length, border );
					break;
				case Style.DynamicCircle:
				case Style.Circle:
					painter.Fill = color.WithAlpha( color.a * (1 - fade) );
					painter.Ring( center, radius + (width > 1 ? 1 : 0) - border, radius + width + border );
					break;
				case Style.Square:
					Square( painter, center, radius, width, border );
					break;
				case Style.Quad:
					Quad( painter, center, radius, width, border, 90 * SplitRatio );
					break;
				case Style.DynamicQuad:
					// The cross stays fixed. Only the spread indicator opens into arcs.
					Cross( painter, center, gap, width, length, border );
					painter.Fill = color.WithAlpha( color.a * (1 - fade) );
					if ( radius < 16 * scale )
						painter.Ring( center, radius - border, radius + MathF.Max( 1, width - 1 ) + border );
					else
						Quad( painter, center, radius, width, border, MathF.Max( 5, 45 - 60 * fade ) );
					break;
				case Style.Legacy:
					// The legacy split distance is specified at 480p.
					var split = MathF.Round( SplitDistance * height / 480, MidpointRounding.AwayFromZero );
					var offset = MathF.Round( spread );
					if ( offset <= split )
					{
						Cross( painter, center, gap + offset, width, length, border );
						break;
					}

					var outer = MathF.Floor( length * SplitRatio );
					painter.Fill = color.WithAlpha( color.a * SplitInnerAlpha );
					Cross( painter, center, gap + split, width, length - outer, border );
					painter.Fill = color.WithAlpha( color.a * SplitOuterAlpha );
					Cross( painter, center, gap + offset + length - outer, width, outer, border );
					break;
				default:
					var feedback = style == Style.ShotFeedback ? MathF.Round( kick ) : 0;
					Cross( painter, center, gap + feedback, width, length, border );
					break;
			}
		}
	}

	static float SpreadRadius( float spread, float scale )
	{
		// The last quarter of the available radius softens the approach to the limit.
		var limit = (64 + SpreadLimit) * scale;
		var range = limit * 0.25f;
		var excess = spread - (limit - range);
		return excess > 0 ? MathF.Floor( limit - range * MathF.Exp( -excess / range ) ) : MathF.Round( spread );
	}

	static void Cross( Painter painter, Vector2 c, float gap, float width, float length, float border )
	{
		if ( length <= 0 ) return;
		using var scope = painter.Scope();
		if ( border > 0 )
		{
			// Keep the outline out of the translucent bars as they fade.
			painter.Stroke = new Stroke( painter.Fill, border ) { Alignment = Stroke.StrokeAlignment.Outside };
			painter.Fill = Fill.None;
		}

		var half = width / 2;
		var end = gap + length;
		painter.Rect( new Rect( c.x - end, c.y - half, length, width ) );
		painter.Rect( new Rect( c.x + gap, c.y - half, length, width ) );
		painter.Rect( new Rect( c.x - half, c.y + gap, width, length ) );
		if ( !TStyle ) painter.Rect( new Rect( c.x - half, c.y - end, width, length ) );
	}

	static void Square( Painter painter, Vector2 c, float gap, float width, float border )
	{
		var edge = gap + width;
		foreach ( var offset in (ReadOnlySpan<float>)[-edge, gap] )
		{
			painter.Rect( new Rect( c.x + offset, c.y - edge, width, 2 * edge ).Grow( border ) );
			painter.Rect( new Rect( c.x - gap, c.y + offset, 2 * gap, width ).Grow( border ) );
		}
	}

	static void Quad( Painter painter, Vector2 c, float radius, float width, float border, float sweep )
	{
		if ( sweep >= 90 )
		{
			painter.Ring( c, radius - border, radius + width + border );
			return;
		}

		for ( int angle = 45; angle < 360; angle += 90 )
			painter.Ring( c, radius - border, radius + width + border, angle - sweep / 2, sweep );
	}

	public static void DrawScope( Painter painter, Vector2 size, Texture arc, Texture line, float gap, float blur )
	{
		var center = new Vector2( (int)size.x / 2, (int)size.y / 2 );
		// The mounted arc fades to black just inside its quad (visible radius ~42% of view height).
		var radius = MathF.Round( size.y * 0.43f );
		painter.Fill = Color.Black;
		painter.Translate( center );

		if ( arc.IsValid() )
		{
			foreach ( int x in (ReadOnlySpan<int>)[-1, 1] )
			foreach ( int y in (ReadOnlySpan<int>)[-1, 1] )
			{
				using var quadrant = painter.Scope();
				painter.Scale( x, y );
				painter.Texture( arc, new Rect( 0, 0, radius, radius ), Color.Black );
			}
			// Overlap the opaque edge of each quadrant to avoid seams.
			painter.Rect( new Rect( -center.x, -center.y, size.x, center.y - radius ).Grow( 1 ) );
			painter.Rect( new Rect( -center.x, radius, size.x, size.y - center.y - radius ).Grow( 1 ) );
			if ( center.x > radius )
			{
				painter.Rect( new Rect( -center.x, -radius, center.x - radius, radius * 2 ).Grow( 1 ) );
				painter.Rect( new Rect( radius, -radius, size.x - center.x - radius, radius * 2 ).Grow( 1 ) );
			}
		}
		else
		{
			painter.Ring( Vector2.Zero, radius, size.Length );
		}

		var width = SniperWidth;
		var offset = (width % 2) * 0.5f;
		var inner = MathF.Min( radius, MathF.Round( gap ) + offset );
		painter.Translate( offset, offset );
		for ( int axis = 0; axis < 2; axis++ )
		{
			if ( axis == 1 ) painter.Rotate( 90 );
			ScopeLine( painter, line, blur, -inner, inner * 2, 0.5f );
			if ( inner >= radius ) continue;
			ScopeLine( painter, line, blur, -radius, radius - inner, 1 );
			ScopeLine( painter, line, blur, inner, radius - inner, 1 );
		}
	}

	static void ScopeLine( Painter painter, Texture line, float blur, float start, float length, float alpha )
	{
		var width = SniperWidth;
		if ( blur > width && line.IsValid() )
		{
			painter.Texture( line, new Rect( -blur / 2, start, blur, length ), Color.Black.WithAlpha( alpha ) );
			return;
		}
		painter.Fill = Color.Black.WithAlpha( alpha );
		painter.Rect( new Rect( -width * 0.5f, start, width, length ) );
	}

	internal static float FocalLength( CameraComponent camera ) =>
		camera.ScreenRect.Height * 0.5f * ViewMotion.ProjectionAspect( camera ) / MathF.Tan( camera.FieldOfView.DegreeToRadian() * 0.5f );
}
