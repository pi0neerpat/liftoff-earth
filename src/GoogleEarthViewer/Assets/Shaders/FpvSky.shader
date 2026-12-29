Shader "Liftoff/FpvSky"
{
    Properties
    {
        _ZenithColor ("Zenith", Color) = (0.16,0.44,0.80,1)
        _HorizonColor ("Horizon", Color) = (0.64,0.80,0.92,1)
        _GroundColor ("Ground", Color) = (0.31,0.38,0.44,1)
        _HorizonExponent ("Horizon Exponent", Float) = 0.55
        _SunDir ("Sun Direction", Vector) = (0,1,0,0)
        [HDR] _SunColor ("Sun", Color) = (1.5,1.3,1,1)
        _SunSize ("Sun Angular Radius", Float) = 0.014
        [HDR] _MoonColor ("Moon", Color) = (0.6,0.72,0.92,1)
        _StarIntensity ("Star Intensity", Range(0,1)) = 0
        _HazeAmount ("Haze Amount", Range(0,1)) = 0
        _CloudCoverage ("Cloud Coverage", Range(0,1)) = 0
        _CloudSoftness ("Cloud Softness", Range(0,1)) = 0.10
        [HDR] _CloudColor ("Cloud Light", Color) = (1,0.96,0.88,1)
        [HDR] _CloudShadowColor ("Cloud Shadow", Color) = (0.57,0.64,0.74,1)
    }
    SubShader
    {
        Tags { "Queue"="Background" "RenderType"="Background" "PreviewType"="Skybox" "RenderPipeline"="UniversalPipeline" }
        Cull Off
        ZWrite Off

        Pass
        {
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _ZenithColor, _HorizonColor, _GroundColor, _SunColor, _MoonColor;
                float4 _SunDir;
                float _HorizonExponent, _SunSize, _StarIntensity, _HazeAmount;
                float _CloudCoverage, _CloudSoftness;
                float4 _CloudColor, _CloudShadowColor;
            CBUFFER_END

            struct v2f
            {
                float4 pos : SV_POSITION;
                float3 direction : TEXCOORD0;
            };

            v2f vert(float4 modelPosition : POSITION)
            {
                v2f o;
                o.pos = TransformObjectToHClip(modelPosition.xyz);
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

            float4 frag(v2f i) : SV_Target
            {
                float3 dir = normalize(i.direction);
                float3 color = lerp(_HorizonColor.rgb, _ZenithColor.rgb,
                    pow(saturate(dir.y), _HorizonExponent));
                color = lerp(color, _GroundColor.rgb, smoothstep(0.0, 0.4, -dir.y));

                float alignment = dot(dir, _SunDir.xyz);
                float sunDisk = smoothstep(cos(_SunSize * 1.15), cos(_SunSize), alignment);
                float moonDisk = smoothstep(cos(_SunSize * 0.90), cos(_SunSize * 0.78), -alignment);
                float mieAngle = max(0.0, 1.0 - alignment);
                float mieGlow = rcp(1.0 + 900.0 * mieAngle * mieAngle);
                float moonGlow = rcp(1.0 + 1600.0 * (1.0 + alignment) * (1.0 + alignment));
                color += _SunColor.rgb * (sunDisk + mieGlow * 0.075 * (1.0 - 0.65 * _HazeAmount));
                color += _MoonColor.rgb * (moonDisk + moonGlow * 0.035);

                if (_HazeAmount > 0.001)
                {
                    float hazeBand = smoothstep(0.0, 0.09, dir.y) * (1.0 - smoothstep(0.09, 0.65, dir.y));
                    float sunwardGlow = 0.16 + 0.26 * saturate(alignment);
                    color += _SunColor.rgb * float3(1.0, 0.65, 0.36) * (_HazeAmount * hazeBand * sunwardGlow);
                    color = lerp(color, _HorizonColor.rgb, _HazeAmount * (1.0 - smoothstep(0.0, 0.14, dir.y)) * 0.35);
                }

                if (_StarIntensity > 0.001 && dir.y > 0.0)
                {
                    float3 grid = dir * 110.0;
                    float star = hash(floor(grid));
                    float starSpot = 1.0 - smoothstep(0.13, 0.37, length(frac(grid) - 0.5));
                    color += _StarIntensity * smoothstep(0.975, 1.0, star) * starSpot
                        * smoothstep(0.02, 0.25, dir.y);
                }

                if (_CloudCoverage > 0.001 && dir.y > 0.004)
                {
                    const float earthRadius = 6371000.0;
                    const float cloudAltitude = 1800.0;
                    float shellGap = cloudAltitude * (2.0 * earthRadius + cloudAltitude);
                    float radial = earthRadius * dir.y;
                    // Equivalent to the positive quadratic root, without subtracting two large radii.
                    float rayDistance = shellGap / max(1.0, sqrt(radial * radial + shellGap) + radial);
                    float2 p = (_WorldSpaceCameraPos.xz * 0.25 + dir.xz * rayDistance) * 0.00072;
                    float billow = cloudNoise(p);
                    float density = 0.58 * billow + 0.28 * cloudNoise(p * 2.07) + 0.14 * cloudNoise(p * 4.19);
                    float cutoff = 1.0 - _CloudCoverage;
                    float alpha = smoothstep(cutoff, cutoff + _CloudSoftness, density)
                        * smoothstep(0.004, 0.09, dir.y);
                    if (alpha > 0.001)
                    {
                        float sunwardDensity = cloudNoise(p + 0.35 * _SunDir.xz);
                        float body = smoothstep(cutoff + 0.02, cutoff + 0.32, density);
                        float illumination = saturate(0.72 - 0.55 * body + 2.0 * (billow - sunwardDensity));
                        float3 cloud = lerp(_CloudShadowColor.rgb, _CloudColor.rgb, illumination);
                        color = lerp(color, cloud, alpha);
                    }
                }
                return float4(color, 1);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
