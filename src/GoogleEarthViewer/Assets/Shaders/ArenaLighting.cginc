#ifndef ARENA_LIGHTING_INCLUDED
#define ARENA_LIGHTING_INCLUDED

float4 _ArenaLightingFlags; // filmic, sky IBL, building polish, reserved
half4 _ArenaSkyColor;
half4 _ArenaAmbientSky;
half4 _ArenaHorizonColor;
half4 _ArenaGroundBounce;
float4 _ArenaSunDir; // toward the active light, daylight
half4 _ArenaSunColor;
#ifndef ARENA_POST_PROCESS_ACTIVE_DECLARED
#define ARENA_POST_PROCESS_ACTIVE_DECLARED
float _ArenaPostProcessActive;
#endif
float4 _ArenaFogHeightParams; // reference ground Y, height falloff, sun Mie strength, sky horizon exponent

half3 ArenaAcesFilm(half3 x)
{
    x = max(x, 0.0h);
    return saturate((x * (2.51h * x + 0.03h)) / (x * (2.43h * x + 0.59h) + 0.14h));
}

half3 ArenaFilmic(half3 color)
{
    half luma = dot(color, half3(0.2126h, 0.7152h, 0.0722h));
    color = lerp(luma.xxx, color, 1.025h);
    // Ease the ACES toe for shaded facades while retaining highlight headroom.
    color *= 0.88h + 0.42h * (1.0h - smoothstep(0.0h, 0.15h, luma));
    return ArenaAcesFilm(color);
}

half3 ArenaTonemap(half3 color)
{
    if (_ArenaPostProcessActive > 0.5 || _ArenaLightingFlags.x <= 0.5) return max(color, 0.0h);
    return ArenaFilmic(max(color, 0.0h));
}

half3 ArenaEvalHemisphere(float3 N)
{
    half3 lower = lerp(_ArenaGroundBounce.rgb, _ArenaHorizonColor.rgb, smoothstep(-1.0, 0.0, N.y));
    half3 ambientSky = dot(_ArenaAmbientSky.rgb, half3(1.0h, 1.0h, 1.0h)) > 1e-4h
        ? _ArenaAmbientSky.rgb
        : _ArenaSkyColor.rgb;
    half3 skyIrrad = lerp(_ArenaHorizonColor.rgb, ambientSky, 0.55h);
    return lerp(lower, skyIrrad, smoothstep(0.0, 1.0, N.y));
}

half3 ArenaEvalSkyIbl(float3 N, float3 V, float roughness)
{
    if (_ArenaLightingFlags.y <= 0.5) return half3(0, 0, 0);
    float3 R = reflect(-V, N);
    float gloss = saturate(1.0 - roughness);
    float sun = pow(max(1e-5, saturate(dot(R, _ArenaSunDir.xyz))), lerp(8.0, 96.0, gloss));
    half3 sky = ArenaEvalHemisphere(R) + _ArenaSunColor.rgb * (sun * gloss * _ArenaSunDir.w * 0.35);
    float fresnel = 0.04 + 0.96 * pow(max(1e-5, 1.0 - saturate(dot(N, V))), 5.0);
    return sky * (fresnel * gloss);
}

half3 ArenaEvalPhysicalSky(float3 dir, float3 sunDir, half3 zenithCol, half3 horizonCol,
    half3 sunCol, float horizonExp, float haze)
{
    float up = saturate(dir.y);
    float cosTheta = clamp(dot(dir, sunDir), -1.0, 1.0);
    float rayleigh = 0.88 + 0.16 * cosTheta * cosTheta;
    half3 sky = lerp(horizonCol, zenithCol, pow(max(1e-5, up), horizonExp)) * rayleigh;

    // Henyey-Greenstein phase normalized to one looking directly at the sun.
    float g = lerp(0.55, 0.42, haze);
    float a = (1.0 - g) * (1.0 - g);
    float phase = a / (a + 2.0 * g * (1.0 - cosTheta));
    float mie = phase * sqrt(phase);
    float aureole = rcp(1.0 + 480.0 * (1.0 - cosTheta));
    float sunAbove = smoothstep(0.0, 0.12, sunDir.y) * _ArenaSunDir.w;
    float strength = _ArenaFogHeightParams.z * sunAbove;
    half3 warm = lerp(half3(1.0h, 0.63h, 0.31h), half3(1.0h, 0.90h, 0.75h), up);
    return sky + sunCol * strength * (warm * mie + 2.0 * aureole);
}

half3 ArenaEvalHorizonScatter(float3 viewDir, half3 baseFogColor, float haze)
{
    float3 dir = float3(viewDir.x, max(viewDir.y, 0.0), viewDir.z);
    // A straight-down ray has no horizontal bearing.
    dir *= rsqrt(max(dot(dir, dir), 1e-8));
    return ArenaEvalPhysicalSky(dir, _ArenaSunDir.xyz, _ArenaSkyColor.rgb, baseFogColor,
        _ArenaSunColor.rgb, _ArenaFogHeightParams.w, haze);
}

float ArenaFogAmount(float camDist, float avgHeight, float4 fogParams)
{
    float start = lerp(fogParams.x, fogParams.x * 0.45, saturate(fogParams.w));
    float distBeyond = max(0.0, camDist - start);
    float span = max(1.0, fogParams.y - start);
    float heightFactor = clamp(exp(-_ArenaFogHeightParams.y * avgHeight), 0.35, 1.25);
    float density = lerp(1.10, 2.25, saturate(fogParams.w));
    return 1.0 - exp(-density * (distBeyond / span) * heightFactor);
}

half3 ArenaApplyDirectionalHeightFog(half3 color, float3 worldPos, float3 camPos,
    half3 baseFogColor, float4 fogParams)
{
    if (fogParams.z <= 0.0 || fogParams.y <= 0.0) return color;
    float3 delta = worldPos - camPos;
    float camDist = length(delta);
    if (camDist <= fogParams.x * 0.45) return color;
    float3 viewDir = delta / max(camDist, 1e-5);
    float refY = _ArenaFogHeightParams.x;
    float avgHeight = max(0.0, 0.5 * ((camPos.y - refY) + (worldPos.y - refY)));
    float t = ArenaFogAmount(camDist, avgHeight, fogParams);
    half3 fogColor = ArenaEvalHorizonScatter(viewDir, baseFogColor, saturate(fogParams.w));
    return lerp(color, fogColor, t * fogParams.z);
}

half3 ArenaApplyAerialPerspective(half3 color, float camDist, half3 fogColor, float4 fogParams)
{
    if (fogParams.z <= 0.0 || fogParams.y <= 0.0) return color;
    if (_ArenaPostProcessActive > 0.5) return color;
    float height = max(0.0, _WorldSpaceCameraPos.y - _ArenaFogHeightParams.x);
    float t = ArenaFogAmount(camDist, height, fogParams);
    fogColor = ArenaEvalHorizonScatter(-UNITY_MATRIX_V[2].xyz, fogColor, saturate(fogParams.w));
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

#ifndef ARENA_LIGHTING_NO_HEADLIGHT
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
#endif

half ArenaWrappedLambert(float3 N, float3 L, half wrap)
{
    return saturate((dot(N, L) + wrap) / (1.0h + wrap));
}

#endif
