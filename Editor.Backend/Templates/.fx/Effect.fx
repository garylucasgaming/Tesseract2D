#if OPENGL
#define SV_POSITION POSITION
#define PS_SHADERMODEL ps_3_0
#else
#define PS_SHADERMODEL ps_4_0_level_9_1
#endif

// 2D sprite effect template (SpriteBatch-compatible, PIXEL-ONLY).
//
// The SpriteBatch default vertex shader stays bound; this template only
// replaces the pixel shader, which receives the vertex-tinted COLOR0 and
// TEXCOORD0. Pixel-only effects must NOT declare MatrixTransform —
// SpriteRenderSystem / the shader preview set it only for hand-written
// effects that declare it (vertex-shader effects).
//
// Required by SpriteBatch:
//   SpriteTexture — the sprite's Texture2D; SpriteBatch binds it per draw.
//
// Mapped from ShaderComponent (per batch, once per effect per frame):
//   Color    — RGBA tint (ShaderComponent.Color).
//   Strength — 0..1 grayscale/tint mix (ShaderComponent.Strength).
//
// One effect per sprite: combine the effects you need into this single
// uber-shader; there is no effect chaining.
float4 Color;
float Strength;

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

    // Demo params: Strength greyscales the sprite, Color tints the result.
    float grey = dot(texel.rgb, float3(0.299, 0.589, 0.114));
    float4 tinted = float4(grey, grey, grey, texel.a) * Color;

    return lerp(texel, tinted, Strength) * input.Color;
}

technique SpriteDrawing
{
    pass P0
    {
        PixelShader = compile PS_SHADERMODEL MainPS();
    }
};
