Shader "Liftoff/FpvSky"
{
    Properties
    {
        _ZenithColor ("Zenith", Color) = (0.11,0.35,0.78,1)
        _HorizonColor ("Horizon", Color) = (0.52,0.72,0.89,1)
        _GroundColor ("Ground", Color) = (0.31,0.38,0.44,1)
        _HorizonExponent ("Horizon Exponent", Float) = 0.55
        _SunDir ("Sun Direction", Vector) = (0,1,0,0)
        [HDR] _SunColor ("Sun", Color) = (1.5,1.3,1,1)
        _SunSize ("Sun Angular Radius", Float) = 0.014
        [HDR] _MoonColor ("Moon", Color) = (0.6,0.72,0.92,1)
        _StarIntensity ("Star Intensity", Range(0,1)) = 0
        _HazeAmount ("Haze Amount", Range(0,1)) = 0
        _CloudCoverage ("Cloud Coverage", Range(0,1)) = 0
        _CloudSoftness ("Cloud Softness", Range(0,1)) = 0.28
        [HDR] _CloudColor ("Cloud Light", Color) = (1,0.96,0.88,1)
        [HDR] _CloudShadowColor ("Cloud Shadow", Color) = (0.57,0.64,0.74,1)
    }
    SubShader
    {
        Tags { "Queue"="Background" "RenderType"="Background" "PreviewType"="Skybox" }
        Cull Off
        ZWrite Off

        Pass
        {
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            #define ARENA_LIGHTING_NO_HEADLIGHT
            #include "ArenaLighting.cginc"

            float4 _ZenithColor, _HorizonColor, _GroundColor, _SunColor, _MoonColor;
            float4 _SunDir;
            float _HorizonExponent, _SunSize, _StarIntensity, _HazeAmount;
            float _CloudCoverage, _CloudSoftness;
            float4 _CloudColor, _CloudShadowColor;

            struct v2f
            {
                float4 pos : SV_POSITION;
                float3 direction : TEXCOORD0;
            };

            v2f vert(float4 modelPosition : POSITION)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(modelPosition);
                o.direction = modelPosition.xyz;
                return o;
            }

            float hash(float3 p)
            {
                p = frac(p * 0.1031);
                p += dot(p, p.yzx + 33.33);
                return frac((p.x + p.y) * p.z);
            }

            float cloudNoise(float2 p)
            {
                float2 cell = floor(p);
                float2 blend = frac(p);
                blend = blend * blend * (3.0 - 2.0 * blend);
                float lower = lerp(hash(float3(cell, 0)), hash(float3(cell + float2(1, 0), 0)), blend.x);
                float upper = lerp(hash(float3(cell + float2(0, 1), 0)), hash(float3(cell + 1.0, 0)), blend.x);
                return lerp(lower, upper, blend.y);
            }

            float cloudFbm(float2 p)
            {
                const float2x2 octave = float2x2(1.62, -1.22, 1.22, 1.62);
                float density = 0.54 * cloudNoise(p);
                p = mul(octave, p);
                density += 0.26 * cloudNoise(p);
                p = mul(octave, p);
                density += 0.13 * cloudNoise(p);
                return density + 0.07 * cloudNoise(mul(octave, p));
            }

            float detailFbm(float2 p)
            {
                return 0.67 * cloudNoise(p) + 0.33 * cloudNoise(mul(float2x2(1.62, -1.22, 1.22, 1.62), p));
            }

            float cloudDistance(float radial, float altitude)
            {
                // Positive quadratic root without subtracting two large radii.
                float shellGap = altitude * (2.0 * 6371000.0 + altitude);
                return shellGap / (sqrt(radial * radial + shellGap) + radial);
            }

            half4 frag(v2f i) : SV_Target
            {
                float3 dir = normalize(i.direction);
                half3 color = ArenaEvalPhysicalSky(dir, _ArenaSunDir.xyz, _ZenithColor.rgb,
                    _HorizonColor.rgb, _ArenaSunColor.rgb, _HorizonExponent, _HazeAmount);
                color = lerp(color, _GroundColor.rgb, smoothstep(0.0, 0.4, -dir.y));

                float alignment = clamp(dot(dir, _SunDir.xyz), -1.0, 1.0);
                float sunDisk = smoothstep(cos(_SunSize * 1.15), cos(_SunSize), alignment);
                float moonDisk = smoothstep(cos(_SunSize * 0.90), cos(_SunSize * 0.78), -alignment);
                float moonGlow = rcp(1.0 + 1600.0 * (1.0 + alignment) * (1.0 + alignment));
                color += _SunColor.rgb * (4.0 * sunDisk * smoothstep(-0.015, 0.015, dir.y));
                color += _MoonColor.rgb * (moonDisk + moonGlow * 0.035);

                if (_StarIntensity > 0.001 && dir.y > 0.0)
                {
                    float3 grid = dir * 110.0;
                    float star = hash(floor(grid));
                    float starSpot = 1.0 - smoothstep(0.13, 0.37, length(frac(grid) - 0.5));
                    color += _StarIntensity * smoothstep(0.975, 1.0, star) * starSpot
                        * smoothstep(0.02, 0.25, dir.y);
                }

                if (_CloudCoverage > 0.001 && dir.y > 0.02)
                {
                    const float cloudAltitude = 4200.0;
                    const float upperCloudAltitude = 5100.0;
                    const float2 upperOffset = float2(0.37, -0.21);
                    float radial = 6371000.0 * dir.y;
                    float rayDistance = cloudDistance(radial, cloudAltitude);
                    float upperDistance = cloudDistance(radial, upperCloudAltitude);
                    const float uvScale = 0.00026;
                    float2 p = (_WorldSpaceCameraPos.xz * 0.25 + dir.xz * rayDistance) * uvScale;
                    float2 upperP = p + dir.xz * (upperDistance - rayDistance) * uvScale + upperOffset;
                    float baseDensity = cloudFbm(p);
                    float upperDensity = cloudFbm(upperP);
                    float density = lerp(baseDensity, upperDensity, 0.38) + 0.09;
                    density -= 0.18 * detailFbm(p * 3.7);
                    float cutoff = 1.0 - _CloudCoverage;
                    float horizonFade = smoothstep(0.02, 0.24, dir.y);
                    float alpha = smoothstep(cutoff - 0.5 * _CloudSoftness, cutoff + 0.5 * _CloudSoftness, density)
                        * horizonFade;
                    if (alpha > 0.001)
                    {
                        float2 stepSun = _SunDir.xz * ((upperCloudAltitude - cloudAltitude) * uvScale / max(0.25, _SunDir.y));
                        float nearCloud = max(0.0, cloudFbm(p + 0.35 * stepSun) - cutoff);
                        float farCloud = max(0.0, cloudFbm(p + stepSun + upperOffset) - cutoff);
                        float transmission = exp(-4.2 * (nearCloud + 0.55 * farCloud));
                        float body = smoothstep(cutoff - 0.1, cutoff + 0.32, density);
                        float billow = saturate(0.5 + 2.0 * (upperDensity - baseDensity));
                        float illumination = saturate(0.10 + 0.68 * transmission + 0.38 * billow - 0.20 * body);
                        half3 cloud = lerp(_CloudShadowColor.rgb, _CloudColor.rgb, illumination);
                        float rim = (1.0 - body) * transmission * _ArenaSunDir.w;
                        float mie = rcp(1.0 + 16.0 * (1.0 - alignment));
                        cloud += _SunColor.rgb * half3(1.0h, 0.92h, 0.80h) * (0.32 * rim * mie);
                        cloud = lerp(cloud, color, 0.18 * (1.0 - horizonFade));
                        color = lerp(color, cloud, alpha);
                    }
                }
                color = ArenaTonemap(color);
                return half4(color, 1);
            }
            ENDCG
        }
    }
    Fallback Off
}
