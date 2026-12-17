#if OPENGL
#define SV_POSITION POSITION
#define PS_SHADERMODEL ps_3_0
#else
#define PS_SHADERMODEL ps_4_0_level_9_1
#endif

// Selection ring pulse. Color (legacy ShaderComponent.Color, set each frame by
// TurnSystem) selects the mood: gold for selection, teal for action choice,
// red for targets, violet for the enemy phase.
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
    float2 uv = input.TextureCoordinates;

    float breathe = 0.72 + 0.28 * sin(EngineTime * 5.0);
    float sweep = 0.86 + 0.14 * sin(EngineTime * 9.0 + uv.x * 12.0 + uv.y * 7.0);
    float gain = breathe * sweep * saturate(Strength);

    float3 rgb = texel.rgb * input.Color.rgb * Color.rgb * (1.0 + 0.35 * gain);
    float alpha = saturate(texel.a * input.Color.a * Color.a) * saturate(Strength);
    return float4(rgb * gain, alpha * gain);
}

technique SpriteDrawing
{
    pass P0
    {
        PixelShader = compile PS_SHADERMODEL MainPS();
    }
};
