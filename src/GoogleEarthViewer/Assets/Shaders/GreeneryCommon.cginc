#ifndef GREENERY_COMMON_INCLUDED
#define GREENERY_COMMON_INCLUDED

#ifndef GREENERY_ENV_DECLARED
#define GREENERY_ENV_DECLARED
half4 _EnvTint, _DroneLightColor, _EnvFogColor;
half _EnvExposure, _EnvNightAmount;
float4 _EnvFogParams, _DroneLightPos, _DroneLightDir, _DroneLightParams;
#endif
float4 _SunDir;
float _GreeneryMode;
sampler2D _GreeneryMaskTex;
float4 _GreeneryMaskU, _GreeneryMaskV, _GreeneryGroundPlane;

float4 _GreeneryRemovalRects[2];
float4 _GreeneryCarouselKeep;

bool GreeneryInRect(float2 p, float4 r)
{
    return p.x >= r.x && p.x <= r.y && p.y >= r.z && p.y <= r.w;
}

bool GreeneryInRemovalFootprint(float2 p)
{
    return GreeneryInRect(p, _GreeneryRemovalRects[0]) ||
           GreeneryInRect(p, _GreeneryRemovalRects[1]);
}

float2 GreeneryUV(float3 world)
{
    float4 p = float4(world, 1.0);
    return float2(dot(_GreeneryMaskU, p), dot(_GreeneryMaskV, p));
}

float GreeneryGroundY(float3 world)
{
    return dot(_GreeneryGroundPlane.xyz, float3(world.x, world.z, 1.0));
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

half3 GreeneryGravel(float2 p)
{
    float footprint = max(length(ddx(p)), length(ddy(p)));
    half coarse = GreeneryNoise(p * 1.35);
    half fine = lerp(0.5h, (half)GreeneryNoise(p * 5.5), 1.0h - smoothstep(0.10h, 0.30h, footprint));
    return half3(0.40h, 0.38h, 0.34h) * (0.84h + 0.18h * coarse + 0.14h * fine);
}

half GreeneryVariation(float2 uv)
{
    float2 park = (uv - 0.5) * 224.0;
    return 0.88h + 0.24h * GreeneryNoise(park * 1.1);
}

half3 GreenerySoil(half variation)
{
    return half3(0.24h, 0.18h, 0.12h) * variation;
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
