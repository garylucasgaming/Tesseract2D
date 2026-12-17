#if OPENGL
#define SV_POSITION POSITION
#define PS_SHADERMODEL ps_3_0
#else
#define PS_SHADERMODEL ps_4_0_level_9_1
#endif

// Enemy modulation: persistent color tint plus a script-driven Flash hit
// parameter (Gameplay scripts call ShaderComponent.AddParameter("Flash") and
// decay it after each impact). Built-in EngineTime drives the idle glow.
float4 Color;
float Strength;
float EngineTime;
float Flash;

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

    float3 rgb = lerp(texel.rgb, texel.rgb * Color.rgb, saturate(Strength));
    float pulse = 0.5 + 0.5 * sin(EngineTime * 3.6 + input.TextureCoordinates.y * 11.0);
    rgb += Color.rgb * (pulse * Strength * 0.16 * texel.a);

    float flash = saturate(Flash);
    rgb = lerp(rgb, float3(1.0, 0.9, 0.78), flash * 0.85);

    return float4(rgb, texel.a) * input.Color;
}

technique SpriteDrawing
{
    pass P0
    {
        PixelShader = compile PS_SHADERMODEL MainPS();
    }
};
