#if OPENGL
#define SV_POSITION POSITION
#define PS_SHADERMODEL ps_3_0
#else
#define PS_SHADERMODEL ps_4_0_level_9_1
#endif

// Animated hero aura: pixel-only SpriteBatch effect that breathes a soft
// colored highlight over the player sprite. Driven by the built-in
// ShaderParameterBinder (Color/Strength + EngineTime).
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

    float breathe = 0.5 + 0.5 * sin(EngineTime * 4.5);
    float sweep = 0.5 + 0.5 * sin(EngineTime * 3.0 + input.TextureCoordinates.y * 9.0);
    float highlight = pow(sweep, 8.0) * Strength * 0.35 * texel.a;

    float3 rgb = lerp(texel.rgb, texel.rgb * Color.rgb, saturate(Strength));
    rgb *= lerp(1.0, 0.9 + 0.1 * breathe, saturate(Strength));
    rgb += Color.rgb * highlight;

    return float4(rgb, texel.a) * input.Color;
}

technique SpriteDrawing
{
    pass P0
    {
        PixelShader = compile PS_SHADERMODEL MainPS();
    }
};

