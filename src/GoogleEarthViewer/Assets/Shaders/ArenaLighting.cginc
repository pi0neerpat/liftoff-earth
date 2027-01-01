#ifndef ARENA_LIGHTING_INCLUDED
#define ARENA_LIGHTING_INCLUDED

float4 _ArenaLightingFlags; // filmic, sky IBL, building polish, reserved
half4 _ArenaSkyColor;
half4 _ArenaHorizonColor;
half4 _ArenaGroundBounce;
float4 _ArenaSunDir; // toward the active light, daylight
half4 _ArenaSunColor;

half3 ArenaAcesFilm(half3 x)
{
    x = max(x, 0.0h);
    return saturate((x * (2.51h * x + 0.03h)) / (x * (2.43h * x + 0.59h) + 0.14h));
}

half3 ArenaTonemap(half3 color)
{
    color = max(color, 0.0h);
    if (_ArenaLightingFlags.x <= 0.5) return color;
    half luma = dot(color, half3(0.2126h, 0.7152h, 0.0722h));
    color = lerp(luma.xxx, color, 1.025h);
    // Ease the ACES toe for shaded facades while retaining highlight headroom.
    color *= 0.88h + 0.42h * (1.0h - smoothstep(0.0h, 0.15h, luma));
    return ArenaAcesFilm(color);
}

half3 ArenaEvalHemisphere(float3 N)
{
    half3 lower = lerp(_ArenaGroundBounce.rgb, _ArenaHorizonColor.rgb, smoothstep(-1.0, 0.0, N.y));
    return lerp(lower, _ArenaSkyColor.rgb, smoothstep(0.0, 1.0, N.y));
}

half3 ArenaEvalSkyIbl(float3 N, float3 V, float roughness)
{
    if (_ArenaLightingFlags.y <= 0.5) return half3(0, 0, 0);
    float3 R = reflect(-V, N);
    float gloss = saturate(1.0 - roughness);
    float sun = pow(max(saturate(dot(R, _ArenaSunDir.xyz)), 0.0001), lerp(8.0, 96.0, gloss));
    half3 sky = ArenaEvalHemisphere(R) + _ArenaSunColor.rgb * (sun * gloss * _ArenaSunDir.w * 0.35);
    float fresnel = 0.04 + 0.96 * pow(max(1.0 - saturate(dot(N, V)), 0.0001), 5.0);
    return sky * (fresnel * gloss);
}

half3 ArenaApplyAerialPerspective(half3 color, float camDist, half3 fogColor, float4 fogParams)
{
    if (fogParams.z <= 0.0 || fogParams.y <= 0.0) return color;
    float start = lerp(fogParams.x, fogParams.x * 0.45, saturate(fogParams.w));
    float t = smoothstep(start, fogParams.y, camDist);
    if (_ArenaLightingFlags.x > 0.5)
    {
        float density = 0.85 + 0.55 * saturate(fogParams.w);
        t = (1.0 - exp(-density * t)) / (1.0 - exp(-density));
        fogColor = lerp(fogColor, _ArenaHorizonColor.rgb, t);
    }
    return lerp(color, fogColor, t * fogParams.z);
}

half3 ArenaNightFill(half nightAmount)
{
    half3 fill = half3(0.025h, 0.042h, 0.075h);
#ifndef UNITY_COLORSPACE_GAMMA
    fill = GammaToLinearSpace(fill);
#endif
    return fill * nightAmount;
}

half3 ArenaHeadlight(float3 worldPos)
{
    if (_DroneLightParams.z <= 0.001) return 0;
    float3 toTile = worldPos - _DroneLightPos.xyz;
    float distanceToLight = max(length(toTile), 0.001);
    float cone = dot(toTile / distanceToLight, _DroneLightDir.xyz);
    float beam = smoothstep(_DroneLightParams.y, _DroneLightParams.w, cone);
    float reach = saturate(1.0 - distanceToLight / _DroneLightParams.x);
    return _DroneLightColor.rgb * (_DroneLightParams.z * beam * reach * reach);
}

half ArenaWrappedLambert(float3 N, float3 L, half wrap)
{
    return saturate((dot(N, L) + wrap) / (1.0h + wrap));
}

#endif
