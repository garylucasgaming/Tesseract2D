#if OPENGL
#define SV_POSITION POSITION
#define PS_SHADERMODEL ps_3_0
#else
#define PS_SHADERMODEL ps_4_0_level_9_1
#endif

// ============================================================================
// raycast_floor.fx — doc 36 R3/R4/R5 floors/ceilings + skybox pass.
//
// SpriteBatch-compatible, PIXEL-ONLY (the SpriteBatch default vertex shader
// stays bound; do NOT declare MatrixTransform). Drawn once per frame as one
// fullscreen quad by RaycastRenderSystem on the sector path
// (Map.IsRaycastGeometry). Extra textures are bound as effect parameters.
//
// R4 span texture (width = columnCount, height = 12, PointClamp):
//   fixed MaxSpansPerColumn = 4 slots, 3 rows per slot:
//   rows 0..3 : span s range yStart (R,G 16-bit) + yEnd (B,A 16-bit)
//   rows 4..7 : span s floor height (R,G) + ceiling height (B,A), 1/16 px
//   rows 8..11: span s meta R = sector index, G = hasCeiling,
//               B = isUpper (1 = ceiling/sky, 0 = floor),
//               A = R5 surface provider slot (0..3, 255 = none/fallback)
//   Unused slots encode range (0,0).
//
// R5 per-sector surface providers: 4 slots (SurfaceTextureN +
// SurfaceGridTextureN + SurfaceSlotNOriginTileCols/TilePixelTexSize/GridSize)
// so a span samples ITS sector's floor/ceiling tile grid (split floor/ceiling
// role maps stay the fallback provider when the span sector lacks the role).
//
// Per pixel inside a span: rowDist = (eyeZ - height) * focal / (y - horizon)
// -> world XZ -> cell -> grid texture (per-cell sheet tile index + 1) ->
// tileset atlas rect -> sample. Lighting v1 = radius falloff only (no shadow
// bins/spot cones); R5 adds the light-elevation vertical term
// sqrt(dx^2 + dy^2 + (lightZ - surfaceZ)^2).
// ============================================================================

// MonoGame's SpriteBatcher.FlushVertexArray re-binds GraphicsDevice.Textures[0]
// to the sprite being drawn AFTER EffectPass.Apply (and SpriteBatch.Setup
// overwrites SamplerStates[0]). A SpriteBatch pixel-only effect must therefore
// keep the drawn sprite texture as its FIRST sampler; engine-bound textures
// (SpanTexture + surface providers) must live on sampler units 1..N so their
// pass.Apply bindings survive. Sampling SpriteTexture here also keeps it from
// being optimized out (which would shift SpanTexture back onto unit 0).
Texture2D SpriteTexture;
sampler2D SpriteTextureSampler = sampler_state
{
    Texture = <SpriteTexture>;
    MinFilter = Point;
    MagFilter = Point;
    MipFilter = Point;
    AddressU = Clamp;
    AddressV = Clamp;
};

Texture2D SpanTexture;
sampler2D SpanSampler = sampler_state
{
    Texture = <SpanTexture>;
    MinFilter = Point;
    MagFilter = Point;
    MipFilter = Point;
    AddressU = Clamp;
    AddressV = Clamp;
};

Texture2D SurfaceTexture0;
sampler2D SurfaceTexture0Sampler = sampler_state
{
    Texture = <SurfaceTexture0>;
    MinFilter = Point;
    MagFilter = Point;
    MipFilter = Point;
    AddressU = Clamp;
    AddressV = Clamp;
};

Texture2D SurfaceGridTexture0;
sampler2D SurfaceGridTexture0Sampler = sampler_state
{
    Texture = <SurfaceGridTexture0>;
    MinFilter = Point;
    MagFilter = Point;
    MipFilter = Point;
    AddressU = Clamp;
    AddressV = Clamp;
};

Texture2D SurfaceTexture1;
sampler2D SurfaceTexture1Sampler = sampler_state
{
    Texture = <SurfaceTexture1>;
    MinFilter = Point;
    MagFilter = Point;
    MipFilter = Point;
    AddressU = Clamp;
    AddressV = Clamp;
};

Texture2D SurfaceGridTexture1;
sampler2D SurfaceGridTexture1Sampler = sampler_state
{
    Texture = <SurfaceGridTexture1>;
    MinFilter = Point;
    MagFilter = Point;
    MipFilter = Point;
    AddressU = Clamp;
    AddressV = Clamp;
};

Texture2D SurfaceTexture2;
sampler2D SurfaceTexture2Sampler = sampler_state
{
    Texture = <SurfaceTexture2>;
    MinFilter = Point;
    MagFilter = Point;
    MipFilter = Point;
    AddressU = Clamp;
    AddressV = Clamp;
};

Texture2D SurfaceGridTexture2;
sampler2D SurfaceGridTexture2Sampler = sampler_state
{
    Texture = <SurfaceGridTexture2>;
    MinFilter = Point;
    MagFilter = Point;
    MipFilter = Point;
    AddressU = Clamp;
    AddressV = Clamp;
};

Texture2D SurfaceTexture3;
sampler2D SurfaceTexture3Sampler = sampler_state
{
    Texture = <SurfaceTexture3>;
    MinFilter = Point;
    MagFilter = Point;
    MipFilter = Point;
    AddressU = Clamp;
    AddressV = Clamp;
};

Texture2D SurfaceGridTexture3;
sampler2D SurfaceGridTexture3Sampler = sampler_state
{
    Texture = <SurfaceGridTexture3>;
    MinFilter = Point;
    MagFilter = Point;
    MipFilter = Point;
    AddressU = Clamp;
    AddressV = Clamp;
};

// ---- per-frame camera / view constants ----
float2 ViewportSize;
float ColumnCount;
float EyeHeight;
float Focal;
float Horizon;
float2 CameraPos;
float2 CameraDir;
float2 CameraPlane;
float3 SkyColor;
float DistanceShading;
float ViewDistance;

// ---- lighting constants (v1: ambient + radius falloff, max 16 lights) ----
float3 AmbientFloor;
float3 AmbientMult;
float LightCount;
float4 LightPosRadius[16];   // xy = world position, z = radius px, w = falloff power
float4 LightColorBlend[16];  // rgb = color * intensity, a = 0 additive / 1 multiplicative
float LightElevation[16];    // R5 light world Z px (shader adds (lightZ - surfaceZ)^2)

// ---- per-surface-slot providers (max 4, dense provider slots) ----
float4 SurfaceSlot0OriginTileCols;   // xy = map origin, z = tileSize, w = tileset columns
float4 SurfaceSlot0TilePixelTexSize; // xy = tile cell px, zw = tileset texture size px
float2 SurfaceSlot0GridSize;
float4 SurfaceSlot1OriginTileCols;
float4 SurfaceSlot1TilePixelTexSize;
float2 SurfaceSlot1GridSize;
float4 SurfaceSlot2OriginTileCols;
float4 SurfaceSlot2TilePixelTexSize;
float2 SurfaceSlot2GridSize;
float4 SurfaceSlot3OriginTileCols;
float4 SurfaceSlot3TilePixelTexSize;
float2 SurfaceSlot3GridSize;

struct SpritePixelInput
{
    float4 Color : COLOR0;
    float2 TexCoord : TEXCOORD0;
};

float3 EvalLighting(float2 world, float surfaceZ)
{
    float3 additive = AmbientFloor;
    float3 multiplicative = AmbientMult;
    int count = (int)LightCount;
    for (int i = 0; i < 16; i++)
    {
        if (i >= count)
            break;

        float2 lp = LightPosRadius[i].xy;
        float radius = max(LightPosRadius[i].z, 1.0);
        float falloff = max(LightPosRadius[i].w, 0.05);
        float2 delta = world - lp;
        float dz = LightElevation[i] - surfaceZ;
        float dist = sqrt(dot(delta, delta) + dz * dz);
        if (dist >= radius)
            continue;

        float t = 1.0 - saturate(dist / radius);
        float atten = pow(max(t, 0.0001), falloff);
        float3 contribution = LightColorBlend[i].rgb * atten;
        if (LightColorBlend[i].a > 0.5)
            multiplicative *= saturate(contribution);
        else
            additive += contribution;
    }

    return saturate(additive) * multiplicative;
}

float3 SampleSurfaceSlot(float slot, float2 world)
{
    float3 result = float3(0.12, 0.11, 0.14);
    if (slot > -0.5 && slot < 3.5)
    {
        float4 data0;
        float4 data1;
        float2 gridSize;
        if (slot < 0.5)
        {
            data0 = SurfaceSlot0OriginTileCols;
            data1 = SurfaceSlot0TilePixelTexSize;
            gridSize = SurfaceSlot0GridSize;
        }
        else if (slot < 1.5)
        {
            data0 = SurfaceSlot1OriginTileCols;
            data1 = SurfaceSlot1TilePixelTexSize;
            gridSize = SurfaceSlot1GridSize;
        }
        else if (slot < 2.5)
        {
            data0 = SurfaceSlot2OriginTileCols;
            data1 = SurfaceSlot2TilePixelTexSize;
            gridSize = SurfaceSlot2GridSize;
        }
        else
        {
            data0 = SurfaceSlot3OriginTileCols;
            data1 = SurfaceSlot3TilePixelTexSize;
            gridSize = SurfaceSlot3GridSize;
        }

        float2 local = (world - data0.xy) / max(data0.z, 1.0);
        float2 gs = max(gridSize, float2(1.0, 1.0));
        float2 cell = floor(local);
        if (cell.x >= 0.0 && cell.y >= 0.0 && cell.x < gs.x && cell.y < gs.y)
        {
            float2 gridUv = (cell + 0.5) / gs;
            float4 gridTexel;
            if (slot < 0.5)
                gridTexel = tex2Dlod(SurfaceGridTexture0Sampler, float4(gridUv, 0.0, 0.0));
            else if (slot < 1.5)
                gridTexel = tex2Dlod(SurfaceGridTexture1Sampler, float4(gridUv, 0.0, 0.0));
            else if (slot < 2.5)
                gridTexel = tex2Dlod(SurfaceGridTexture2Sampler, float4(gridUv, 0.0, 0.0));
            else
                gridTexel = tex2Dlod(SurfaceGridTexture3Sampler, float4(gridUv, 0.0, 0.0));

            float code = floor(gridTexel.r * 255.0 + 0.5);
            if (code >= 0.5)
            {
                float tileIndex = code - 1.0;
                float cols = max(data0.w, 1.0);
                float tileCol = tileIndex - floor(tileIndex / cols) * cols;
                float tileRow = floor(tileIndex / cols);
                float2 fracPos = local - cell;
                float2 tilePixel = data1.xy;
                float2 texSize = max(data1.zw, float2(1.0, 1.0));
                float2 uv = float2((tileCol + fracPos.x) * tilePixel.x, (tileRow + fracPos.y) * tilePixel.y) / texSize;

                if (slot < 0.5)
                    result = tex2Dlod(SurfaceTexture0Sampler, float4(uv, 0.0, 0.0)).rgb;
                else if (slot < 1.5)
                    result = tex2Dlod(SurfaceTexture1Sampler, float4(uv, 0.0, 0.0)).rgb;
                else if (slot < 2.5)
                    result = tex2Dlod(SurfaceTexture2Sampler, float4(uv, 0.0, 0.0)).rgb;
                else
                    result = tex2Dlod(SurfaceTexture3Sampler, float4(uv, 0.0, 0.0)).rgb;
            }
        }
    }

    return result;
}

float DecodeRangeStart(float4 texel)
{
    return floor(texel.r * 255.0 + 0.5) * 256.0 + floor(texel.g * 255.0 + 0.5);
}

float DecodeRangeEnd(float4 texel)
{
    return floor(texel.b * 255.0 + 0.5) * 256.0 + floor(texel.a * 255.0 + 0.5);
}

float DecodeHeight(float hi, float lo)
{
    return (floor(hi * 255.0 + 0.5) * 256.0 + floor(lo * 255.0 + 0.5)) / 16.0;
}

float4 MainPS(SpritePixelInput input) : COLOR
{
    float2 screen = input.TexCoord * ViewportSize;
    float col = min(floor(input.TexCoord.x * ColumnCount), max(ColumnCount - 1.0, 0.0));
    float colU = (col + 0.5) / max(ColumnCount, 1.0);
    float rowY = floor(screen.y);
    float camX = (col + 0.5) / max(ColumnCount, 1.0) * 2.0 - 1.0;
    float2 rayDir = CameraDir + CameraPlane * camX;
    float4 result = float4(SkyColor, 1.0);
    bool found = false;

    [loop]
    for (int s = 0; s < 4; s++)
    {
        if (!found)
        {
            float rangeRow = (s + 0.5) / 12.0;
            float4 range = tex2Dlod(SpanSampler, float4(colU, rangeRow, 0.0, 0.0));
            float rangeStart = DecodeRangeStart(range);
            float rangeEnd = DecodeRangeEnd(range);
            if (rangeEnd > rangeStart + 0.5 && rowY >= rangeStart && rowY < rangeEnd)
            {
                float heightRow = (4.0 + s + 0.5) / 12.0;
                float4 heights = tex2Dlod(SpanSampler, float4(colU, heightRow, 0.0, 0.0));
                float floorHeight = DecodeHeight(heights.r, heights.g);
                float ceilingHeight = DecodeHeight(heights.b, heights.a);
                float metaRow = (8.0 + s + 0.5) / 12.0;
                float4 meta = tex2Dlod(SpanSampler, float4(colU, metaRow, 0.0, 0.0));
                float hasCeiling = floor(meta.g * 255.0 + 0.5);
                float isUpper = floor(meta.b * 255.0 + 0.5);
                float providerSlot = floor(meta.a * 255.0 + 0.5);
                float dy = screen.y - Horizon;

                if (isUpper > 0.5)
                {
                    if (hasCeiling < 0.5)
                    {
                        result = float4(SkyColor, 1.0);
                        found = true;
                    }
                    else if (abs(dy) >= 0.0001)
                    {
                        float rowDist = (EyeHeight - ceilingHeight) * Focal / dy;
                        if (rowDist > 0.0)
                        {
                            float2 world = CameraPos + rayDir * rowDist;
                            float3 surface = SampleSurfaceSlot(providerSlot, world);
                            float3 lit = EvalLighting(world, ceilingHeight);
                            float shade = 1.0;
                            if (ViewDistance > 0.0)
                                shade = 1.0 - DistanceShading * saturate(rowDist / ViewDistance);
                            result = float4(surface * lit * shade, 1.0);
                            found = true;
                        }
                    }
                }
                else if (abs(dy) >= 0.0001)
                {
                    float rowDist = (EyeHeight - floorHeight) * Focal / dy;
                    if (rowDist > 0.0)
                    {
                        float2 world = CameraPos + rayDir * rowDist;
                        float3 surface = SampleSurfaceSlot(providerSlot, world);
                        float3 lit = EvalLighting(world, floorHeight);
                        float shade = 1.0;
                        if (ViewDistance > 0.0)
                            shade = 1.0 - DistanceShading * saturate(rowDist / ViewDistance);
                        result = float4(surface * lit * shade, 1.0);
                        found = true;
                    }
                }
            }
        }
    }

    // Bind to the SpriteBatch-drawn quad texture (the 1x1 white pixel): keeps
    // SpriteTextureSampler at sampler unit 0 and tints by the quad texel.
    float4 quadTexel = tex2Dlod(SpriteTextureSampler, float4(input.TexCoord.x, input.TexCoord.y, 0.0, 0.0));
    return result * quadTexel;
}

technique SurfaceDrawing
{
    pass P0
    {
        PixelShader = compile PS_SHADERMODEL MainPS();
    }
};
