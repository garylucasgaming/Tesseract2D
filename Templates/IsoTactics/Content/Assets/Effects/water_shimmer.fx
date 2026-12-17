#if OPENGL
#define SV_POSITION POSITION
#define PS_SHADERMODEL ps_3_0
#else
#define PS_SHADERMODEL ps_4_0_level_9_1
#endif

// Animated water glints. SpriteTexture is the template's sparse
// water_glint mask (white + alpha); two moving sine fields add living
// highlights on top of it. Draws over the map as a low-alpha additive sheen.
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
    float2 uv = input.TextureCoordinates;
    float4 mask = tex2D(SpriteTextureSampler, uv);

    float fieldA = sin(uv.x * 46.0 + EngineTime * 1.25 + sin(uv.y * 19.0) * 1.4);
    float fieldB = sin(uv.y * 40.0 - EngineTime * 1.70 + sin(uv.x * 15.0) * 1.2);
    float glintA = pow(saturate(fieldA * 0.5 + 0.5), 7.0);
    float glintB = pow(saturate(fieldB * 0.5 + 0.5), 11.0);
    float shimmer = glintA * 0.85 + glintB * 0.55;

    float baseGlow = mask.a * 0.35;
    float strength = saturate(Strength) * input.Color.a;
    float alpha = saturate((baseGlow + mask.a * shimmer) * strength);

    float3 glow = float3(0.64, 0.94, 1.0) * (0.55 + 0.65 * shimmer);
    return float4(glow * alpha, alpha);
}

technique SpriteDrawing
{
    pass P0
    {
        PixelShader = compile PS_SHADERMODEL MainPS();
    }
};
