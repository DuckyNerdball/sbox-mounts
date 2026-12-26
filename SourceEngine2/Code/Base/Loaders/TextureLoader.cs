using Sandbox;
using Sandbox.Mounting;
using System;
using static System.Buffers.Binary.BinaryPrimitives;

namespace SourceEngine2.Base;

sealed class TextureLoader( Content content, string file ) : ResourceLoader
{
	protected override object Load() => content.ReadTexture( Path, file );

	// VTEX v1 stores the signed motion range after the display rectangle in
	// VTEX_EXTRA_DATA_METADATA. CompiledTexture doesn't expose that field.
	internal static short MotionDistance( ReadOnlySpan<byte> data )
	{
		if ( data.Length < 40 || ReadUInt16LittleEndian( data ) != 1 ) return 0;
		int start = 32 + ReadInt32LittleEndian( data[32..] );
		int count = ReadInt32LittleEndian( data[36..] );
		if ( (uint)start > data.Length || count > (data.Length - start) / 12 ) return 0;
		for ( int i = 0; i < count; i++ )
		{
			int entry = start + i * 12;
			if ( ReadInt32LittleEndian( data[entry..] ) != 3 ) continue;
			int offset = entry + 4 + ReadInt32LittleEndian( data[(entry + 4)..] );
			if ( (uint)offset > data.Length - 8 || ReadInt32LittleEndian( data[(entry + 8)..] ) < 8 ) break;
			return ReadInt16LittleEndian( data[(offset + 6)..] );
		}
		return 0;
	}

	protected override ResourceLoader ResolveChild( string name, out ResourceType type )
	{
		type = ResourceType.GameResource;
		return name switch
		{
			"static.sprite" => new SpriteLoader(),
			"luminance.sprite" => new LuminanceSpriteLoader(),
			_ => null
		};
	}
}

file sealed class SpriteLoader : ResourceLoader
{
	protected override object Load() => Sprite.FromTexture( Texture.Load( Parent.Path, false ) );
}

// Sprite cards can use luminance from a colour texture as a monochrome mask.
// Convert it once for the mounted sprite, preserving the original alpha.
file sealed class LuminanceSpriteLoader : ResourceLoader
{
	protected override object Load()
	{
		var texture = Texture.Load( Parent.Path, false );
		if ( !texture.IsValid() || texture.IsError ) return null;
		var pixels = texture.GetPixels();
		foreach ( ref var pixel in new System.Span<Color32>( pixels ) )
		{
			byte value = (byte)(pixel.r * 0.2126f + pixel.g * 0.7152f + pixel.b * 0.0722f);
			pixel.r = pixel.g = pixel.b = value;
		}
		var mask = Texture.Create( texture.Width, texture.Height ).WithData<Color32>( pixels ).WithMips().Finish();
		return Sprite.FromTexture( mask );
	}
}
