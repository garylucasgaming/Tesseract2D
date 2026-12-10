#if OPENGL
#define SV_POSITION VPOS
#define PS_SHADERMODEL ps_3_0
#else
#define PS_SHADERMODEL ps_4_0_level_9_1
#endif

// ============================================================================
// lighting.fx — Tier 2 normal-mapped lighting (LIGHTING_PLAN.md, decisions
// 7/12/13/15). Created in a project as Effects/lighting (New File → Lighting
// Effect); the project content pipeline compiles it in-process and the
// LightingSystem loads it by key "lighting". While the asset is absent the
// engine keeps Tier 1 gradient lighting and flat normals.
//
// Two techniques, both SpriteBatch-compatible and PIXEL-ONLY (the SpriteBatch
// default vertex shader stays bound; do NOT declare MatrixTransform here):
//
//   LightAccumulation — one fullscreen/bounding-box quad per light, drawn by
//     LightingSystem into the lightmap (half-res by default) with additive
//     blending.
//     Samples the screen-space normals render target and lights it with
//     N·L + falloff + optional cone. All uniforms are engine-set per draw
//     (never authored parameters — this file stays engine-shaped, decision 15).
//
//   NormalMapping — per-sprite normal-map draw into the normals render target
//     with non-premultiplied blending. The flip state rides in the vertex
//     tint (R=0 flips X, G=0 flips Y) because SpriteBatch cannot pass
//     per-sprite data to a pixel-only effect any other way.
//
// Screen-space convention: texel (0,0) of both render targets is the top-left
// of the device viewport, Y grows downward (SpriteBatch space). TEXCOORD0
// across the drawn quad already matches that space, so no Position/gl_FragCoord
// sampling happens here.
// ============================================================================

Texture2D SpriteTexture;
sampler2D SpriteTextureSampler = sampler_state
{
    Texture = <SpriteTexture>;
};

Texture2D NormalMapTexture;
sampler2D NormalMapTextureSampler = sampler_state
{
    Texture = <NormalMapTexture>;
    MinFilter = Linear;
    MagFilter = Linear;
};

// ---------- LightAccumulation uniforms (engine-set per light) ----------

// Light tint * intensity, channel-clamped to 0..1 by the engine.
float3 LightColor;
// Light center in lightmap pixels, top-left origin (TEXCOORD0 space * size).
float2 LightCenter;
// Lightmap pixel size (the engine sets this to the lightmap target's actual
// pixel size — viewport/2 by default, full-res via the project setting).
float2 LightMapSize;
// Point/spot: radius in lightmap pixels. Directional: unused.
float LightRadius;
// Light elevation above the surface plane, in lightmap pixels — gives flat
// normals a nonzero N·L so plain surfaces keep close to the Tier 1 look.
// Point/spot: the light radius. Directional: 1.
float LightHeight;
// Falloff exponent, shared with the Tier 1 radial gradient (pow(1 - t, p)).
float FalloffPower;
// Cone axis / directional light travel direction: normalized, screen space
// Y-down, +X rotated by the entity's transform rotation.
float2 LightDirection;
// Spot: half cone angle in radians (engine clamps like the CPU gradient).
float ConeAngleRadians;
// Spot: angular falloff exponent (1 - |angle| / halfAngle)^p.
float ConeFalloff;
// 0 = point, 1 = spot, 2 = directional.
float LightType;
// Bounding box of the drawn quad in lightmap UV: TEXCOORD0 spans the quad, so
// the technique maps it back to viewport UV.
float2 QuadOrigin;
float2 QuadScale;

// ---------- Phase 5: in-shader shadow sampling ----------
// The engine's per-light 1D radial shadow map, uploaded as a resolution×1
// texture. R = visibility (1 = lit, lower = shadowed), indexed by LIGHT-LOCAL
// angle (t / 2π; cone axis at local 0 for spots, world angle for points — the
// same convention the CPU footprint rasterization uses). ShadowAngleOffset is
// the engine-set angle the fragment angle must be reduced by: the light's own
// screen-space axis angle for spots, the camera rotation for points.
// ShadowMapEnabled gates sampling (0 = no shadowing); the engine always binds
// a texture so the sampler unit is never left unbound. Older copies of this
// file without these uniforms keep the engine's CPU footprint path.
Texture2D ShadowMapTexture;
sampler2D ShadowMapSampler = sampler_state
{
    Texture = <ShadowMapTexture>;
    MinFilter = Linear;
    MagFilter = Linear;
    AddressU = Wrap;
    AddressV = Clamp;
};
float ShadowMapEnabled;
float ShadowAngleOffset;

// RGB-direct unpack orientation (locked decision 13): +1 keeps the green
// channel as authored ("RGB-DirectX", green down-positive — the JuiceFX
// sampleNormalMap default); authors of OpenGL-style (+Y up) maps flip it to
// -1. The engine sets 1.
float NormalYDirection;

struct SpritePixelInput
{
    float4 Color : COLOR0;
    float2 TextureCoordinates : TEXCOORD0;
};

float4 LightPS(SpritePixelInput input) : COLOR
{
    // TEXCOORD0 spans the drawn bounding quad; map back to viewport UV
    // (top-left origin, matching the lightmap texels).
    float2 uv = QuadOrigin + input.TextureCoordinates * QuadScale;
    float2 toFrag = uv * LightMapSize - LightCenter; // pixels
    float dist = length(toFrag);

    // Surface normal, RGB-direct unpack (decision 13).
    float3 n = tex2D(NormalMapTextureSampler, uv).rgb * 2 - 1;
    n.y *= NormalYDirection;
    n = normalize(n);

    // Phase 5: the fragment's light-local angle, in the engine's Y-down
    // convention. ShadowAngleOffset subtracts the light axis (spots) or the
    // camera rotation (points) so the 1D map's local indexing matches the CPU
    // footprint's sampling.
    float localAngle = atan2(toFrag.y, toFrag.x) - ShadowAngleOffset;
    float shadow = 1.0;
    if(ShadowMapEnabled > 0.5)
    {
        // Wrap the angle into [0, 1); the sampler also wraps AddressU.
        float shadowU = localAngle / 6.28318530718;
        shadow = tex2D(ShadowMapSampler, float2(shadowU - floor(shadowU), 0.5)).r;
    }

    float3 result = float3(0, 0, 0);
    if(LightType < 0.5)
    {
        // Point: radial falloff (same shape as the Tier 1 gradient) times a
        // Lambert term against the elevated light direction.
        float falloff = pow(saturate(1.0 - dist / max(LightRadius, 1e-4)), FalloffPower);
        float3 L = normalize(float3(-toFrag, max(LightHeight, 1e-4)));
        result = LightColor * (falloff * shadow * saturate(dot(n, L)));
    }
    else if(LightType < 1.5)
    {
        // Spot: point term constrained to the cone around LightDirection
        // (angle falloff mirrors the Tier 1 cone gradient).
        float falloff = pow(saturate(1.0 - dist / max(LightRadius, 1e-4)), FalloffPower);
        float2 fragDir = toFrag / max(dist, 1e-4);
        float cross = LightDirection.x * fragDir.y - LightDirection.y * fragDir.x;
        float angle = atan2(abs(cross), dot(LightDirection, fragDir));
        // Full-circle spot (ConeAngle = 360): the back seam's angle wraps
        // past the ±π cone edge and would fade to zero through the disc; the
        // angular term is skipped entirely so the spot lights as a uniform
        // disc, matching the Tier 1 cone gradient's full-circle special case.
        float angular = 1.0;
        if(ConeAngleRadians < 3.13)
        {
            float angularT = abs(angle) / max(ConeAngleRadians, 1e-4);
            angular = angularT >= 1.0 ? 0.0 : pow(saturate(1.0 - angularT), ConeFalloff);
        }
        float3 L = normalize(float3(-toFrag, max(LightHeight, 1e-4)));
        result = LightColor * (falloff * angular * shadow * saturate(dot(n, L)));
    }
    else
    {
        // Directional: no falloff; N·L from the light direction (elevation 1).
        float3 L = normalize(float3(-LightDirection, max(LightHeight, 1e-4)));
        result = LightColor * saturate(dot(n, L));
    }

    // Additive blend (engine AdditiveBlend: One/One on color), alpha ignored.
    return float4(result, 1);
}

float4 NormalMapPS(SpritePixelInput input) : COLOR
{
    float4 texel = tex2D(SpriteTextureSampler, input.TextureCoordinates);

    // Flip correction (decision 13): SpriteBatch mirrors the sampled texels
    // for FlipX/FlipY sprites, which mirrors the surface's tangent frame —
    // the sign rides in the vertex tint (R=0 → -X, G=0 → -Y).
    float sx = input.Color.r < 0.5 ? -1.0 : 1.0;
    float sy = input.Color.g < 0.5 ? -1.0 : 1.0;
    float3 n = float3((texel.r - 0.5) * sx + 0.5, (texel.g - 0.5) * sy + 0.5, texel.b);

    // Non-premultiplied blend (SrcAlpha/InvSrcAlpha): texels with alpha fade
    // back to the cleared flat normal; opaque texels overwrite.
    return float4(n, texel.a);
}

technique LightAccumulation
{
    pass P0
    {
        PixelShader = compile PS_SHADERMODEL LightPS();
    }
};

technique NormalMapping
{
    pass P0
    {
        PixelShader = compile PS_SHADERMODEL NormalMapPS();
    }
};
