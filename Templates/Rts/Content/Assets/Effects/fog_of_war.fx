#if OPENGL
#define SV_POSITION POSITION
#define PS_SHADERMODEL ps_3_0
#else
#define PS_SHADERMODEL ps_4_0_level_9_1
#endif

// Fog of war overlay for the Rts template.
// FogMask is fed directly by FogMaskFeed (R = live visibility, G = explored)
// via shader.Effect.Parameters["FogMask"].SetValue(texture); it is intentionally
// NOT a serialized ShaderComponent parameter.
float4 Color;
float Strength;
float EngineTime;

Texture2D SpriteTexture;
sampler2D SpriteTextureSampler = sampler_state
{
    Texture = <SpriteTexture>;
};

Texture2D FogMask;
sampler2D FogMaskSampler = sampler_state
{
    Texture = <FogMask>;
};

struct SpritePixelInput
{
    float4 Color : COLOR0;
    float2 TextureCoordinates : TEXCOORD0;
};

float4 MainPS(SpritePixelInput input) : COLOR
{
    float4 overlay = tex2D(SpriteTextureSampler, input.TextureCoordinates) * input.Color;
    float2 mask = tex2D(FogMaskSampler, input.TextureCoordinates).rg;
    float2 uv = input.TextureCoordinates;

    float drift = sin(uv.x * 24.0 + EngineTime * 0.35) * sin(uv.y * 20.0 - EngineTime * 0.28);
    drift = drift * 0.5 + 0.5;
    float current = smoothstep(0.15, 0.75, mask.r);
    float known = smoothstep(0.25, 0.75, mask.g);
    float fog = lerp(lerp(0.92 + 0.04 * drift, 0.32 + 0.06 * drift, known), 0.0, current);

    float3 fogCol = lerp(float3(0.025, 0.038, 0.080), float3(0.075, 0.110, 0.190), known);
    float alpha = saturate(fog * overlay.a * saturate(Strength));
    return float4(fogCol * alpha, alpha);
}

technique SpriteDrawing
{
    pass P0
    {
        PixelShader = compile PS_SHADERMODEL MainPS();
    }
};
