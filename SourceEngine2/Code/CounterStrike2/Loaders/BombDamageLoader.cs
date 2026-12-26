using Sandbox;
using Sandbox.Mounting;
using SourceEngine2.Base;
using System;
using System.Collections.Generic;
using KV = System.Collections.Generic.Dictionary<string, object>;

namespace SourceEngine2.CounterStrike2;

sealed class BombDamageLoader( Content content, string path ) : ResourceLoader
{
	protected override object Load()
	{
		var root = CompiledResource.Read( content.ReadDependency( path ) ).ReadData();
		if ( root.GetValueOrDefault( "generic_data_type" ) is not "CS2_BOMB_DAMAGE_DATA"
			|| root.GetValueOrDefault( "header" ) is not KV header || Convert.ToInt32( header.GetValueOrDefault( "version" ) ) is not (1 or 2)
			|| root.GetValueOrDefault( "data" ) is not KV data
			|| data.GetValueOrDefault( "bombsites" ) is not byte[] sites || sites.Length == 0 || sites.Length % 28 != 0
			|| data.GetValueOrDefault( "positions" ) is not byte[] positions || positions.Length == 0 || positions.Length % 6 != 0
			|| data.GetValueOrDefault( "damage_values" ) is not byte[] values || values.Length != (long)(sites.Length / 28) * (positions.Length / 6) * 4 )
			return null;

		return new BombDamage( sites, positions, values );
	}
}

sealed class BombDamage : GameResource
{
	readonly (BBox Bounds, float Power)[] sites;
	readonly Dictionary<Vector3, int> samples;
	readonly byte[] values;
	readonly int stride;
	internal float Span { get; }

	internal BombDamage( byte[] bounds, byte[] positions, byte[] values )
	{
		this.values = values;
		sites = new (BBox, float)[bounds.Length / 28];
		Vector3 Point( int i ) => new( BitConverter.ToSingle( bounds, i ), BitConverter.ToSingle( bounds, i + 4 ), BitConverter.ToSingle( bounds, i + 8 ) );
		for ( int i = 0; i < sites.Length; i++ )
			sites[i] = (new BBox( Point( i * 28 ), Point( i * 28 + 12 ) ), BitConverter.ToSingle( bounds, i * 28 + 24 ));

		// Each site has a separate array of phase and direction samples in the same position order.
		stride = positions.Length / 6;
		samples = new( stride );
		var extent = new BBox( sites[0].Bounds.Center );
		for ( int i = 0; i < positions.Length; i += 6 )
		{
			var point = new Vector3( BitConverter.ToInt16( positions, i ), BitConverter.ToInt16( positions, i + 2 ), BitConverter.ToInt16( positions, i + 4 ) );
			samples[point] = i / 6;
			extent = extent.AddPoint( point );
		}
		Span = extent.Size.Length;
	}

	internal int FindSite( Vector3 center ) => Array.FindIndex( sites, site => site.Bounds.Contains( center ) );

	internal float? Sample( int site, Vector3 position )
	{
		// The bake stores cell centers on the walkable surfaces, including stacked floors.
		var cell = (position - Vector3.One * 5).SnapToGrid( 10 ) + Vector3.One * 5;
		if ( !samples.TryGetValue( cell, out var index ) )
		{
			var distance = float.MaxValue;
			index = -1;
			for ( int x = -10; x <= 10; x += 10 )
			for ( int y = -10; y <= 10; y += 10 )
			for ( int z = -10; z <= 10; z += 10 )
			{
				var point = cell + new Vector3( x, y, z );
				var d = point.DistanceSquared( position );
				if ( d >= distance || !samples.TryGetValue( point, out var neighbor ) ) continue;
				distance = d;
				index = neighbor;
			}
			if ( index < 0 ) return null;
		}

		var phase = BitConverter.ToUInt16( values, (site * stride + index) * 4 );
		var power = sites[site].Power;
		if ( phase == 0 ) return power > 0 ? 100 : 0;
		return (100f - 100f * (phase - power) / MathF.Min( phase, 1800 )).Clamp( 0, 255 );
	}
}
