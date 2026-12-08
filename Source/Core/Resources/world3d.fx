// 3D world rendering shader
// Copyright (c) 2007 Pascal vd Heiden, www.codeimp.com

// Vertex input data
struct VertexData
{
    float3 pos		: POSITION;
	float4 color	: COLOR0;
    float2 uv		: TEXCOORD0;
};

// Pixel input data
struct PixelData
{
    float4 pos		: POSITION;
    float4 color	: COLOR0;
    float2 uv		: TEXCOORD0;
    float depth : TEXCOORD1;
};

// Modulation color
float4 modulatecolor;

// Highlight color
float4 highlightcolor;

// Texture coordinate offset (xy) and height offset (z), used for the Doom 64 texture scrolling
float4 uvoffset;

// Additive sector glow (Doom 64 light level / 255), added to the texture color before lighting
float glowlevel;

// Doom 64 projected-depth fog: x - y / depth, enabled by z.
float4 doom64fog;
float4 doom64fogcolor;

// Matrix for final transformation
float4x4 worldviewproj;

// Texture input
texture texture1;

// Filter settings
dword minfiltersettings;
dword magfiltersettings;

// Texture sampler settings
sampler2D texturesamp = sampler_state
{
    Texture = <texture1>;
    MagFilter = magfiltersettings;
    MinFilter = minfiltersettings;
    MipFilter = magfiltersettings;
	MipMapLodBias = 0.0f;
};

// Vertex shader
PixelData vs_main(VertexData vd)
{
    PixelData pd;
    
    // Fill pixel data input
    pd.pos = mul(float4(vd.pos.x, vd.pos.y, vd.pos.z + uvoffset.z, 1.0f), worldviewproj);
    pd.depth = pd.pos.w;
    pd.color = vd.color;
    pd.uv = vd.uv + uvoffset.xy;
    
    // Return result
    return pd;
}

float4 ApplyDoom64Fog(PixelData pd, float4 color)
{
    float amount = saturate(doom64fog.x - doom64fog.y / max(8.0f, pd.depth)) * doom64fog.z;
    color.rgb = lerp(color.rgb, doom64fogcolor.rgb, amount);
    return color;
}

// Normal pixel shader
float4 ps_main(PixelData pd) : COLOR
{
	float4 tcolor = tex2D(texturesamp, pd.uv);
	tcolor.rgb = saturate(tcolor.rgb + glowlevel);
	
	// Blend texture color, vertex color and modulation color
    return ApplyDoom64Fog(pd, tcolor * pd.color * modulatecolor);
}

// Full-bright pixel shader
float4 ps_fullbright(PixelData pd) : COLOR
{
	float4 tcolor = tex2D(texturesamp, pd.uv);
	
	// Ignore vertex RGB for full brightness, but preserve vertex alpha.
	// Translucent geometry (including the top layer of Doom 64 liquid floors)
	// stores its opacity in the vertex alpha channel.
    return float4(tcolor.rgb * modulatecolor.rgb,
                  tcolor.a * pd.color.a * modulatecolor.a);
}

// Normal pixel shader with highlight
float4 ps_main_highlight(PixelData pd) : COLOR
{
	float4 tcolor = tex2D(texturesamp, pd.uv);
	tcolor.rgb = saturate(tcolor.rgb + glowlevel);
	
	// Blend texture color, vertex color and modulation color
	float4 ncolor = ApplyDoom64Fog(pd, tcolor * pd.color * modulatecolor);
	float4 hcolor = float4(highlightcolor.rgb, ncolor.a);
	
    //return lerp(ncolor, hcolor, highlightcolor.a);
    return hcolor * highlightcolor.a + (ncolor - 0.4f * highlightcolor.a);
}

// Full-bright pixel shader with highlight
float4 ps_fullbright_highlight(PixelData pd) : COLOR
{
	float4 tcolor = tex2D(texturesamp, pd.uv);
	
	// Ignore vertex RGB for full brightness, but preserve vertex alpha.
	// This keeps translucent geometry translucent while highlighted.
	float4 ncolor = float4(tcolor.rgb * modulatecolor.rgb,
	                       tcolor.a * pd.color.a * modulatecolor.a);
	float4 hcolor = float4(highlightcolor.rgb, ncolor.a);
	
    //return lerp(ncolor, hcolor, highlightcolor.a);
    return hcolor * highlightcolor.a + (ncolor - 0.4f * highlightcolor.a);
}

// Technique for shader model 2.0
technique SM20
{
	// Normal
    pass p0
    {
	    VertexShader = compile vs_2_0 vs_main();
	    PixelShader = compile ps_2_0 ps_main();
    }
    
    // Full brightness mode
    pass p1
    {
	    VertexShader = compile vs_2_0 vs_main();
	    PixelShader = compile ps_2_0 ps_fullbright();
    }
	
	// Normal with highlight
    pass p2
    {
	    VertexShader = compile vs_2_0 vs_main();
	    PixelShader = compile ps_2_0 ps_main_highlight();
    }
    
    // Full brightness mode with highlight
    pass p3
    {
	    VertexShader = compile vs_2_0 vs_main();
	    PixelShader = compile ps_2_0 ps_fullbright_highlight();
    }
}
