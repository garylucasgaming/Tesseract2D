#if OPENGL
#define SV_POSITION POSITION
#define PS_SHADERMODEL ps_3_0
#else
#define PS_SHADERMODEL ps_4_0_level_9_1
#endif

// Procedural water ripple overlay: draws animated cream ripples on a solid
// white sprite mask, tinted by ShaderComponent.Color and scaled by Strength.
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

    float edgeFade = smoothstep(0.0, 0.18, uv.y) * (1.0 - smoothstep(0.82, 1.0, uv.y));
    float waveA = 0.5 + 0.5 * sin(uv.x * 17.0 + EngineTime * 3.2 + sin(uv.y * 7.0 + EngineTime * 2.1));
    float waveB = 0.5 + 0.5 * sin(uv.x * 29.0 - EngineTime * 4.4 + uv.y * 5.0);
    float ripple = smoothstep(0.72, 0.98, waveA) * 0.65 + smoothstep(0.82, 0.99, waveB) * 0.35;

    float alpha = (0.08 + ripple * 0.65) * edgeFade * saturate(Strength) * mask.a;
    float3 rgb = Color.rgb * alpha;

    return float4(rgb, alpha) * input.Color;
}

technique SpriteDrawing
{
    pass P0
    {
        PixelShader = compile PS_SHADERMODEL MainPS();
    }
};

