#if OPENGL
#define SV_POSITION POSITION
#define PS_SHADERMODEL ps_3_0
#else
#define PS_SHADERMODEL ps_4_0_level_9_1
#endif

// Torch flame flicker: warm tint modulation using two out-of-phase time waves.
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

    float flicker = 0.75
        + 0.15 * sin(EngineTime * 11.0 + input.TextureCoordinates.x * 6.0)
        + 0.10 * sin(EngineTime * 17.0 + input.TextureCoordinates.y * 5.0);

    float3 rgb = lerp(texel.rgb, texel.rgb * Color.rgb, saturate(Strength));
    rgb *= lerp(1.0, flicker, saturate(Strength));
    rgb += Color.rgb * (max(0.0, flicker - 0.8) * Strength * texel.a);

    return float4(rgb, texel.a) * input.Color;
}

technique SpriteDrawing
{
    pass P0
    {
        PixelShader = compile PS_SHADERMODEL MainPS();
    }
};

