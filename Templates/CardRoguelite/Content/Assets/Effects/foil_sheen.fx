#if OPENGL
#define SV_POSITION POSITION
#define PS_SHADERMODEL ps_3_0
#else
#define PS_SHADERMODEL ps_4_0_level_9_1
#endif

// Foil sheen: a slow diagonal highlight sweep over the battle backdrop
// (Color/Strength from ShaderComponent, animated by EngineTime).
float4 Color;
float Strength;
float EngineTime;

Texture2D SpriteTexture;
sampler2D SpriteTextureSampler = sampler_state
{
    Texture = <SpriteTexture>;
};

struct SpritePixelInput
{
    float4 Color : COLOR0;
    float2 TextureCoordinates : TEXCOORD0;
};

float4 MainPS(SpritePixelInput input) : COLOR
{
    float4 texel = tex2D(SpriteTextureSampler, input.TextureCoordinates);

    float diagonal = input.TextureCoordinates.x * 0.85 + input.TextureCoordinates.y * 0.65;
    float phase = frac(EngineTime * 0.11);
    float band = 1.0 - saturate(abs(diagonal - phase * 1.9 + 0.35) * 9.0);
    float sheen = pow(band, 3.0) * saturate(Strength);

    float3 rgb = lerp(texel.rgb, texel.rgb * Color.rgb, saturate(Strength * 0.5));
    rgb += Color.rgb * sheen * 0.28 * texel.a;

    return float4(rgb, texel.a) * input.Color;
}

technique SpriteDrawing
{
    pass P0
    {
        PixelShader = compile PS_SHADERMODEL MainPS();
    }
};
