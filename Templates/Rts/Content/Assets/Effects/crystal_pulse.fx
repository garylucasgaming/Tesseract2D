#if OPENGL
#define SV_POSITION POSITION
#define PS_SHADERMODEL ps_3_0
#else
#define PS_SHADERMODEL ps_4_0_level_9_1
#endif

// Crystal node pulse: time-driven brightness + slight cyan glow.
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
    float pulse = 0.82 + 0.18 * sin(EngineTime * 3.2);
    float gain = (1.0 + 0.32 * pulse) * saturate(Strength);
    float3 rgb = texel.rgb * input.Color.rgb * Color.rgb * gain + float3(0.04, 0.10, 0.14) * pulse;
    float alpha = saturate(texel.a * input.Color.a * Color.a);
    return float4(rgb, alpha);
}

technique SpriteDrawing
{
    pass P0
    {
        PixelShader = compile PS_SHADERMODEL MainPS();
    }
};
