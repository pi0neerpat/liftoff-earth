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

float ArenaFade(float2 region)
{
    float halfSize = 0.5 / _GreeneryGrid.x;
    float edgeDist = min(halfSize - abs(region.x), halfSize - abs(region.y));
    return smoothstep(0.0, 25.0, edgeDist);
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

bool GreeneryHaloFoliage(float3 albedo, float dh, bool allowDark)
{
    float3 c = albedo;
#ifndef UNITY_COLORSPACE_GAMMA
    c = LinearToGammaSpace(saturate(c));
#endif
    float luma = dot(c, float3(0.2126, 0.7152, 0.0722));
    bool bark = c.r >= c.g * 0.90 && c.g >= c.b * 0.85 && c.r - c.b >= 0.04 && luma < 0.45;
    if (luma < 0.22)
        return bark || allowDark || (c.g >= c.b * 0.96 && c.g >= c.r * 0.92);
    return bark || GreeneryExG(albedo, dh);
}

void GreeneryClip(float3 worldPos, float3 albedo)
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
        float4 arenaMask = tex2D(_ArenaMaskTex, GridUV(uv, _GreeneryGrid.y));
        float d_bldg = ArenaDistance(arenaMask.g);
        float chm = arenaMask.a * 32.0;
        float dem = tex2D(_GreeneryHeightTex, GridUV(uv, _GreeneryGrid.z)).r;
        float dh = q.y - (_GreeneryHeightScale.x + dem * _GreeneryHeightScale.y + _GreeneryHeightScale.z);
        float4 arenaExtra = tex2D(_ArenaExtraTex, GridUV(uv, _GreeneryGrid.y));
        bool hasExtra = _ArenaExtraParams.x > 0.5;
        float chmDilated = hasExtra ? arenaExtra.r * _ArenaExtraParams.y : chm;
        float expectedRoofH = hasExtra ? arenaExtra.g * _ArenaExtraParams.z : 1000.0;
        bool roofKnown = hasExtra && arenaExtra.b > 0.5;
        float margin = lerp(0.4, 0.70, smoothstep(0.8, 3.5, dh));
        bool overhangAboveRoof = roofKnown && chmDilated >= 2.0 && dh > expectedRoofH + 1.5;
        bool foliage = GreeneryHaloFoliage(albedo, dh, overhangAboveRoof || d_bldg > 0.55);
        bool isFoliageInHalo = chmDilated >= 2.0 && (d_bldg > 0.2 || overhangAboveRoof) && foliage;
        bool insideCore = d_bldg <= 0.4 && !(overhangAboveRoof && foliage);
        bool inOverhangHalo = d_bldg <= margin && dh > 0.8;
        bool keep = insideCore || (inOverhangHalo && !isFoliageInHalo);
        if (!keep && GreeneryDither(q.xz) < arenaFade) clip(-1);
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
