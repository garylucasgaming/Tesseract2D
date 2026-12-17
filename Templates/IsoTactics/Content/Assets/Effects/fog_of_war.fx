#if OPENGL
#define SV_POSITION POSITION
#define PS_SHADERMODEL ps_3_0
#else
#define PS_SHADERMODEL ps_4_0_level_9_1
#endif

// Fog of war overlay for the IsoTactics template.
// FogMask is fed directly by FogOfWarSystem (R = live visibility, G = explored)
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
    // Drifting mist bands keep the unexplored shroud alive without hiding grid edges.
    float drift = sin(uv.x * 24.0 + EngineTime * 0.35) * sin(uv.y * 20.0 - EngineTime * 0.28);
    drift = drift * 0.5 + 0.5;
    float detail = sin(uv.x * 61.0 - EngineTime * 0.18 + uv.y * 17.0) * 0.5 + 0.5;

    float current = smoothstep(0.20, 0.80, mask.r);
    float known = smoothstep(0.25, 0.75, mask.g);

    float fogUnknown = 0.92 + 0.04 * drift;
    float fogKnown = 0.34 + 0.07 * drift;
    float fog = lerp(lerp(fogUnknown, fogKnown, known), 0.0, current);

    // A faint rim at the edge of live vision softens the reveal boundary.
    float rim = smoothstep(0.02, 0.30, mask.r) * (1.0 - current) * 0.16;
    fog = saturate(fog + rim);

    float3 colUnknown = float3(0.030, 0.044, 0.090);
    float3 colKnown = float3(0.085, 0.125, 0.205);
    float3 fogCol = lerp(colUnknown, colKnown, known);
    fogCol += float3(0.045, 0.070, 0.110) * drift * 0.45 + float3(0.02, 0.03, 0.05) * detail * 0.25;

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
