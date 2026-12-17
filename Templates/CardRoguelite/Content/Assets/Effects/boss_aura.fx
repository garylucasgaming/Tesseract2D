#if OPENGL
#define SV_POSITION POSITION
#define PS_SHADERMODEL ps_3_0
#else
#define PS_SHADERMODEL ps_4_0_level_9_1
#endif

// Boss aura: swirling ring behind the Lich King. Color/Strength tint the aura
// (the controller shifts it to hot red when the boss enrages).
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

    float2 d = input.TextureCoordinates - float2(0.5, 0.5);
    float radial = sqrt(dot(d, d));
    float swirl = 0.5 + 0.5 * sin(atan2(d.y, d.x) * 6.0 + EngineTime * 2.6 - radial * 16.0);
    float pulse = 0.78 + 0.22 * sin(EngineTime * 4.0);

    float3 rgb = texel.rgb * Color.rgb * (0.55 + 0.45 * swirl) * pulse;
    rgb += Color.rgb * texel.a * swirl * 0.35;
    float alpha = texel.a * saturate(Strength) * (0.72 + 0.28 * pulse);

    return float4(rgb, alpha) * input.Color;
}

technique SpriteDrawing
{
    pass P0
    {
        PixelShader = compile PS_SHADERMODEL MainPS();
    }
};
