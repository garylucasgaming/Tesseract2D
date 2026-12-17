#if OPENGL
#define SV_POSITION POSITION
#define PS_SHADERMODEL ps_3_0
#else
#define PS_SHADERMODEL ps_4_0_level_9_1
#endif

// Collectible / goal glint: diagonal shimmer bands and a gentle pulse tinted by
// ShaderComponent.Color/Strength and animated from the built-in EngineTime.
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

    float diagonal = input.TextureCoordinates.x + input.TextureCoordinates.y;
    float wave = 0.5 + 0.5 * sin(EngineTime * 5.5 + diagonal * 9.0);
    float sparkle = pow(wave, 10.0);
    float pulse = 0.86 + 0.14 * sin(EngineTime * 3.5);

    float3 rgb = lerp(texel.rgb, texel.rgb * Color.rgb, saturate(Strength));
    rgb *= lerp(1.0, pulse, saturate(Strength));
    rgb += Color.rgb * (sparkle * Strength * 0.85 * texel.a);

    return float4(rgb, texel.a) * input.Color;
}

technique SpriteDrawing
{
    pass P0
    {
        PixelShader = compile PS_SHADERMODEL MainPS();
    }
};

