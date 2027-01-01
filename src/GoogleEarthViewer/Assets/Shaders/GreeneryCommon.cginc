#ifndef GREENERY_COMMON_INCLUDED
#define GREENERY_COMMON_INCLUDED

#ifndef GREENERY_ENV_DECLARED
#define GREENERY_ENV_DECLARED
half4 _EnvTint, _DroneLightColor, _EnvFogColor;
half _EnvExposure, _EnvNightAmount;
float4 _EnvFogParams, _DroneLightPos, _DroneLightDir, _DroneLightParams;
#endif
float4 _SunDir;
sampler2D _GreeneryMaskTex;
sampler2D _GreeneryHeightTex;
sampler2D _ArenaMaskTex;
sampler2D _ArenaExtraTex;
float4 _ArenaExtraParams;
float _ArenaSdfRange;

float4x4 _GreeneryWorldToRegion;
float4x4 _GreeneryRegionToWorld;

float4 _GreeneryHeightScale;
// x = demMin
// y = demMax - demMin
// z = datumOffset
// w = enabled

float4 _GreeneryGrid;
// x = 1 / sizeM
// y = maskResolution
// z = demResolution
// w = reserved

float _GreeneryMode;

float2 GridUV(float2 uv, float resolution)
{
    return (uv * (resolution - 1.0) + 0.5) / resolution;
}

float GreeneryHash(float2 p)
{
    float3 q = frac(p.xyx * float3(0.1031, 0.1030, 0.0973));
    q += dot(q, q.yzx + 33.33);
    return frac((q.x + q.y) * q.z);
}

float GreeneryNoise(float2 p)
{
    float2 cell = floor(p);
    float2 t = smoothstep(0.0, 1.0, frac(p));
    return lerp(lerp(GreeneryHash(cell), GreeneryHash(cell + float2(1,0)), t.x),
                lerp(GreeneryHash(cell + float2(0,1)), GreeneryHash(cell + 1.0), t.x), t.y);
}

float GreeneryDither(float2 p)
{
    return GreeneryHash(floor(p * 4.0));
}

float4 GreeneryMaskPoint(float2 uv)
{
    float maskRes = _GreeneryGrid.y;
    float2 center = floor(saturate(uv) * (maskRes - 1.0) + 0.5) + 0.5;
    return tex2D(_GreeneryMaskTex, center / maskRes);
}

float4 ArenaMaskPoint(float2 uv)
{
    float maskRes = _GreeneryGrid.y;
    float2 center = floor(saturate(uv) * (maskRes - 1.0) + 0.5) + 0.5;
    return tex2D(_ArenaMaskTex, center / maskRes);
}

float4 _ArenaLoadedMask[3];
bool ArenaLoaded(int2 cell)
{
    float4 row = cell.y == 0 ? _ArenaLoadedMask[0] : cell.y == 1 ? _ArenaLoadedMask[1] : _ArenaLoadedMask[2];
    float loaded = cell.x == 0 ? row.x : cell.x == 1 ? row.y : row.z;
    return all(cell >= 0) && all(cell < 3) && loaded > 0.5;
}
float ArenaFade(float2 region)
{
    if (_ArenaLoadedMask[2].w < 0.5)
    {
        float halfSize = 0.5 / _GreeneryGrid.x;
        float edgeDist = min(halfSize - abs(region.x), halfSize - abs(region.y));
        return smoothstep(0.0, 25.0, edgeDist);
    }
    float side = _ArenaLoadedMask[1].w;
    float2 grid = region / side + 1.5;
    int2 cell = (int2)floor(grid);
    if (!ArenaLoaded(cell)) return 0;
    float2 local = frac(grid) - 0.5;
    int2 toward = int2(local.x < 0 ? -1 : 1, local.y < 0 ? -1 : 1);
    float2 d = (0.5 - abs(local)) * side;
    float gap = 25;
    if (!ArenaLoaded(cell + int2(toward.x,0))) gap = min(gap,d.x);
    if (!ArenaLoaded(cell + int2(0,toward.y))) gap = min(gap,d.y);
    if (!ArenaLoaded(cell + toward)) gap = min(gap,length(d));
    return smoothstep(0,25,gap);
}

float ArenaDistance(float g)
{
    return (g * 2.0 - 1.0) * (_ArenaSdfRange > 0.1 ? _ArenaSdfRange : 8.0);
}

bool GreeneryIsExcluded(float gByte)
{
    return abs(gByte - 128.0 / 255.0) < 0.002;
}

bool GreeneryExG(float3 c, float heightAboveGround)
{
#ifndef UNITY_COLORSPACE_GAMMA
    c = LinearToGammaSpace(saturate(c));
#endif

    float exg = 2.0 * c.g - c.r - c.b;
    float luma = dot(c, float3(0.2126, 0.7152, 0.0722));
    float other = max(c.r, c.b);

    bool green = exg >= 0.055
              && c.g >= other * 0.98;

    bool shadow = luma < 0.22
               && c.g >= other * 0.92
               && exg >= -0.012;

    bool fadedCanopy = heightAboveGround > 2.5
                    && luma <= 0.55
                    && c.r - c.g <= 0.07
                    && c.b - c.g <= 0.06;

    return green || shadow || fadedCanopy;
}

bool GreeneryStrictGreen(float3 albedo)
{
    float3 c = albedo;
#ifndef UNITY_COLORSPACE_GAMMA
    c = LinearToGammaSpace(saturate(albedo));
#endif
    float exg = 2.0 * c.g - c.r - c.b;
    return exg >= 0.06 && c.g >= max(c.r, c.b) * 1.02;
}

void GreeneryClip(float3 worldPos, float3 albedo, float3 worldN)
{
    if (_GreeneryHeightScale.w < 0.5 || _GreeneryMode < 1.5)
        return;

    float d = distance(worldPos, _WorldSpaceCameraPos);
    if (_GreeneryMode < 3.5 && d >= 550.0)
        return;

    float3 q = mul(_GreeneryWorldToRegion,
                   float4(worldPos, 1.0)).xyz;

    float2 uv = q.xz * _GreeneryGrid.x + 0.5;
    if (any(uv < 0.0) || any(uv > 1.0))
        return;

    if (_GreeneryMode >= 3.5)
    {
        float arenaFade = ArenaFade(q.xz);
        if (_GreeneryMode < 4.5)
        {
            if (GreeneryDither(q.xz) < arenaFade) clip(-1);
            return;
        }
        bool shouldClip = false;
        float surface = floor(ArenaMaskPoint(uv).r * 255.0 + 0.5);
        float4 arenaMask = tex2D(_ArenaMaskTex, GridUV(uv, _GreeneryGrid.y));
        float d_bldg = ArenaDistance(arenaMask.g);
        float chm = arenaMask.a * 32.0;
        float dem = tex2D(_GreeneryHeightTex, GridUV(uv, _GreeneryGrid.z)).r;
        float dh = q.y - (_GreeneryHeightScale.x + dem * _GreeneryHeightScale.y + _GreeneryHeightScale.z);
        float4 arenaExtra = tex2D(_ArenaExtraTex, GridUV(uv, _GreeneryGrid.y));
        bool hasExtra = _ArenaExtraParams.x > 0.5;
        float chmDilated = hasExtra ? arenaExtra.r * _ArenaExtraParams.y : chm;
        float ny = abs(worldN.y);
        bool strictGreen = GreeneryStrictGreen(albedo);
        bool isRoad = abs(surface - 216.0) < 0.5;
        bool isGroundOrSidewalk = (abs(surface - 176.0) < 0.5) || (surface <= 128.5) || (surface >= 236.0);
        bool isVerticalWall = (ny <= 0.55) && (dh > 0.45);

        // Above street level, keep offset buildings unless foliage is green or deep in the park.
        if (dh > 2.4)
        {
            shouldClip = (chmDilated >= 2.0 && d_bldg > 1.8 && strictGreen)
                      || (chmDilated >= 2.0 && d_bldg > 4.5 && surface < 128.0);
        }
        else
        {
            if (isRoad && d_bldg > 1.2 && dh <= 2.3) shouldClip = true;
            if (isGroundOrSidewalk && d_bldg > 1.2 && !isVerticalWall &&
                (dh <= 0.45 || (ny > 0.65 && dh <= 1.25))) shouldClip = true;
            if (chmDilated >= 2.0 && d_bldg > 2.2 && dh > 0.4) shouldClip = true;
            if (chmDilated >= 2.0 && d_bldg > 0.8 && d_bldg <= 2.2 && dh > 0.4 && strictGreen) shouldClip = true;
        }
        if (shouldClip && GreeneryDither(q.xz) < arenaFade) clip(-1);
        return;
    }

    float4 mask = tex2D(_GreeneryMaskTex,
                        GridUV(uv, _GreeneryGrid.y));

    // Filter the gate strength, but never borrow permission from a neighboring texel.
    float4 maskPoint = GreeneryMaskPoint(uv);
    if (mask.r <= 0.5 || maskPoint.r <= 0.5)
        return;

    float raw = tex2D(_GreeneryHeightTex,
                      GridUV(uv, _GreeneryGrid.z)).r;

    float h = _GreeneryHeightScale.x
            + raw * _GreeneryHeightScale.y
            + _GreeneryHeightScale.z;

    float heightAboveGround = q.y - h;
    float threshold = GreeneryIsExcluded(maskPoint.g) ? 1.6 : 1.1
        + 0.6 * (1.0 - smoothstep(0.5, 0.95, mask.r));

    if (heightAboveGround <= threshold)
        return;

    if (_GreeneryMode > 2.5 && !GreeneryExG(albedo, heightAboveGround))
        return;

    float coverage = 1.0 - smoothstep(450.0, 550.0, d);

    if (GreeneryDither(q.xz) < coverage)
        clip(-1);
}

void GreeneryClip(float3 worldPos, float3 albedo)
{
    GreeneryClip(worldPos, albedo, float3(0.0, 1.0, 0.0));
}

half3 GreeneryLighting(float3 worldPos)
{
    half3 lighting = _EnvTint.rgb * _EnvExposure;
    lighting += half3(0.025h, 0.042h, 0.075h) * _EnvNightAmount;
    if (_DroneLightParams.z > 0.001)
    {
        float3 toTile = worldPos - _DroneLightPos.xyz;
        float distanceToLight = max(length(toTile), 0.001);
        float cone = dot(toTile / distanceToLight, _DroneLightDir.xyz);
        float beam = smoothstep(_DroneLightParams.y, _DroneLightParams.w, cone);
        float reach = saturate(1.0 - distanceToLight / _DroneLightParams.x);
        lighting += _DroneLightColor.rgb * (_DroneLightParams.z * beam * reach * reach);
    }
    return lighting;
}

float GreeneryFogAmount(float cameraDistance)
{
    float fogStart = lerp(_EnvFogParams.x, _EnvFogParams.x * 0.45, saturate(_EnvFogParams.w));
    return smoothstep(fogStart, _EnvFogParams.y, cameraDistance);
}

half4 GreeneryLit(half3 albedo, float3 worldPos)
{
    half4 color = half4(albedo * GreeneryLighting(worldPos), 1);
    if (_EnvFogParams.z > 0.0 && _EnvFogParams.y > 0.0)
    {
        float fogAmount = GreeneryFogAmount(length(worldPos - _WorldSpaceCameraPos));
        color.rgb = lerp(color.rgb, _EnvFogColor.rgb, fogAmount * _EnvFogParams.z);
    }
    return color;
}

#endif
