// MIT License
// Copyright (c) 2019 Sebastian Lague
// Adapted from Clouds/Assets/Scripts/Clouds/Shaders/Clouds.shader
//
// Permission is hereby granted, free of charge, to any person obtaining a copy
// of this software and associated documentation files (the "Software"), to deal
// in the Software without restriction, including without limitation the rights
// to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
// copies of the Software, and to permit persons to whom the Software is
// furnished to do so, subject to the following conditions:
// The above copyright notice and this permission notice shall be included in all
// copies or substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
// IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
// FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
// AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
// LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
// OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
// SOFTWARE.

Shader "Liftoff/CloudPuff"
{
    Properties
    {
        _ShapeNoise3D ("Shape Noise", 3D) = "white" {}
        _DetailNoise3D ("Detail Noise", 3D) = "white" {}
        _WeatherMap2D ("Weather Map", 2D) = "gray" {}
        _BlueNoise2D ("Blue Noise", 2D) = "gray" {}
        _CloudLightColor ("Cloud Light", Color) = (1,0.96,0.88,1)
        _CloudShadowColor ("Cloud Shadow", Color) = (0.57,0.64,0.74,1)
        _SunDir ("Sun Direction", Vector) = (0,1,0,0)
        [HDR] _SunColor ("Sun", Color) = (1.5,1.3,1,1)
        _SkyHorizon ("Sky Horizon", Color) = (0.64,0.80,0.92,1)
        _SkyZenith ("Sky Zenith", Color) = (0.16,0.44,0.80,1)
        _HazeAmount ("Haze Amount", Range(0,1)) = 0
        _OvercastAmount ("Overcast Amount", Range(0,1)) = 0
        _BaseElevationY ("Ground Elevation", Float) = 0
        _BaseAltitude ("Cloud Base", Float) = 1050
        _TopAltitude ("Cloud Top", Float) = 2150
        _Coverage ("Cloud Coverage", Range(0,1)) = 0.5
        _DensityScale ("Cloud Density", Range(0,3)) = 1
        _WindOffset ("Wind Offset", Vector) = (0,0,0,0)
        _WeatherPhase ("Weather Phase", Vector) = (0,0,0,0)
    }
    SubShader
    {
        Tags { "Queue"="Transparent-100" "IgnoreProjector"="True" "RenderType"="Transparent" }
        Cull Front
        ZWrite Off
        ZTest LEqual
        Blend SrcAlpha OneMinusSrcAlpha

        Pass
        {
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
            sampler3D _ShapeNoise3D;
            sampler3D _DetailNoise3D;
            sampler2D _WeatherMap2D;
            sampler2D _BlueNoise2D;

            half4 _CloudLightColor, _CloudShadowColor, _SunColor, _SkyHorizon, _SkyZenith;
            float4 _SunDir, _WindOffset, _WeatherPhase;
            float _BaseElevationY, _BaseAltitude, _TopAltitude, _Coverage, _DensityScale;
            float _HazeAmount, _OvercastAmount;

            // The curved altitude bands use the shell approach from Guerrilla's Nubis presentations.
            static const float EARTH_RADIUS = 640000.0;
            static const float MAX_CLOUD_DISTANCE = 22000.0;
            static const int PRIMARY_STEPS = 64;
            static const float CLOUD_EXTINCTION = 0.014;

            struct appdata { float4 position : POSITION; };
            struct v2f
            {
                float4 pos : SV_POSITION;
                float3 localRay : TEXCOORD0;
                float4 screenPos : TEXCOORD1;
            };

            struct fragOutput
            {
                float4 color : SV_Target;
                float depth : SV_Depth;
            };

            v2f vert(appdata v)
            {
                v2f o;
                // One queued draw serves both flight and the manually rendered thumbnail.
                o.localRay = v.position.xyz;
                o.pos = mul(UNITY_MATRIX_P, float4(mul((float3x3)UNITY_MATRIX_V, o.localRay), 1.0));
                o.screenPos = ComputeScreenPos(o.pos);
                return o;
            }

            float2 sphereInterval(float3 origin, float3 direction, float radius)
            {
                float b = dot(origin, direction);
                float c = dot(origin, origin) - radius * radius;
                float discriminant = b * b - c;
                if (discriminant < 0.0) return float2(1e20, -1e20);
                float root = sqrt(discriminant);
                return float2(-b - root, -b + root);
            }

            float sampleBaseDensity(float3 position, float3 shellCenter, out float height01, out float shapeFbm)
            {
                height01 = 0.0;
                shapeFbm = 0.0;
                float altitude = length(position - shellCenter) - EARTH_RADIUS;
                if (altitude <= _BaseAltitude || altitude >= _TopAltitude) return 0.0;
                float2 weatherUv = position.xz / 28000.0 + _WeatherPhase.xy;
                float4 weather = tex2Dlod(_WeatherMap2D, float4(weatherUv, 0.0, 0.0));
                float cumulus = lerp(0.35, 1.0, weather.g);
                float stratocumulus = lerp(0.60, 1.0, weather.g);
                float cloudType = lerp(cumulus, stratocumulus, _OvercastAmount);
                float cloudTop = lerp(_BaseAltitude + 100.0, _TopAltitude, cloudType);
                height01 = saturate((altitude - _BaseAltitude) / max(1.0, cloudTop - _BaseAltitude));
                float heightGradient = smoothstep(0.0, 0.07, height01)
                    * (1.0 - smoothstep(0.72, 1.0, height01));
                if (heightGradient <= 0.001) return 0.0;

                float3 shapeUv = float3(position.x + _WindOffset.x, position.y - _BaseElevationY + _WindOffset.y,
                    position.z + _WindOffset.z) / 2600.0;
                float4 shape = tex3Dlod(_ShapeNoise3D, float4(shapeUv, 0.0));
                shapeFbm = dot(shape, float4(0.52, 0.28, 0.14, 0.06));
                float weatherCoverage = saturate(_Coverage + (weather.r - 0.5) * 2.0);
                float threshold = 1.0 - weatherCoverage;
                float coverageDensity = saturate((shapeFbm * heightGradient - threshold)
                    / max(0.06, weatherCoverage * 0.68));
                return coverageDensity * weather.b * _DensityScale;
            }

            float sampleDensity(float3 position, float3 shellCenter, out float height01)
            {
                float shapeFbm;
                float density = sampleBaseDensity(position, shellCenter, height01, shapeFbm);
                if (density <= 0.001) return 0.0;
                float3 detailUv = (position - float3(0.0, _BaseElevationY, 0.0)
                    + _WindOffset.xyz * 1.25) / 380.0;
                float3 detail = tex3Dlod(_DetailNoise3D, float4(detailUv, 0.0)).rgb;
                float detailFbm = dot(detail, float3(0.625, 0.25, 0.125));
                float edge = 1.0 - saturate(density);
                float erosion = (1.0 - detailFbm) * edge * edge * (1.0 - shapeFbm);
                density = max(0.0, density - erosion * lerp(0.85, 0.68, _OvercastAmount));
                return density * smoothstep(0.01, 0.10, density);
            }

            float lightmarch(float3 position, float3 shellCenter, float3 sunDir)
            {
                float densitySum = 0.0;
                float sunStride = 50.0;
                [unroll] for (int step = 0; step < 5; step++)
                {
                    float ignoredHeight, ignoredShape;
                    float3 sunSample = position + sunDir * (sunStride * 0.5);
                    densitySum += sampleBaseDensity(sunSample, shellCenter, ignoredHeight, ignoredShape) * sunStride;
                    position += sunDir * sunStride;
                    sunStride *= 2.0;
                }
                float extinction = densitySum * CLOUD_EXTINCTION;
                return max(exp(-extinction), exp(-extinction * 0.25) * 0.58);
            }

            float hg(float cosine, float g)
            {
                float g2 = g * g;
                return (1.0 - g2) / (4.0 * UNITY_PI * pow(max(0.001, 1.0 + g2 - 2.0 * g * cosine), 1.5));
            }

            fragOutput frag(v2f i)
            {
                float3 cameraPosition = _WorldSpaceCameraPos;
                float3 cameraForward = -UNITY_MATRIX_V[2].xyz;
                float2 uv = i.screenPos.xy / i.screenPos.w;
                float3 rayDir = normalize(i.localRay);
                float rawDepth = SAMPLE_DEPTH_TEXTURE_PROJ(_CameraDepthTexture, UNITY_PROJ_COORD(i.screenPos));
                float eyeDepth = LinearEyeDepth(rawDepth);
                float forwardCos = max(0.001, dot(rayDir, cameraForward));
                float terrainDistance = eyeDepth / forwardCos;
                #if defined(UNITY_REVERSED_Z)
                if (rawDepth == 0.0) terrainDistance = MAX_CLOUD_DISTANCE;
                #else
                if (rawDepth == 1.0) terrainDistance = MAX_CLOUD_DISTANCE;
                #endif
                float dstLimit = min(MAX_CLOUD_DISTANCE, terrainDistance);

                float3 shellCenter = float3(cameraPosition.x, _BaseElevationY - EARTH_RADIUS, cameraPosition.z);
                float3 localOrigin = cameraPosition - shellCenter;
                float topRadius = EARTH_RADIUS + _TopAltitude;
                float2 outerHit = sphereInterval(localOrigin, rayDir, topRadius);
                if (outerHit.y <= max(0.0, outerHit.x)) clip(-1);
                float dstStart = max(0.0, outerHit.x);
                float dstEnd = min(dstLimit, outerHit.y);
                if (dstEnd <= dstStart) clip(-1);

                float firstStart = dstStart;
                float firstEnd = dstEnd;
                float secondStart = dstEnd;
                float secondEnd = dstEnd;
                // Subtract the hollow interior without marching across its empty span.
                float2 innerHit = sphereInterval(localOrigin, rayDir, EARTH_RADIUS + _BaseAltitude);
                if (innerHit.y > dstStart && innerHit.x < dstEnd)
                {
                    firstEnd = min(dstEnd, max(dstStart, innerHit.x));
                    secondStart = max(dstStart, innerHit.y);
                }
                float firstLength = max(0.0, firstEnd - firstStart);
                float secondLength = max(0.0, secondEnd - secondStart);
                float totalCloudLength = firstLength + secondLength;
                if (totalCloudLength <= 0.0) clip(-1);

                float blue = tex2Dlod(_BlueNoise2D, float4(uv * _ScreenParams.xy / 64.0, 0.0, 0.0)).r;
                float baseStride = clamp(totalCloudLength / PRIMARY_STEPS, 22.0, 140.0);
                bool secondSegment = firstLength <= 0.0;
                float activeLength = secondSegment ? secondLength : firstLength;
                float t = (secondSegment ? secondStart : firstStart) + blue * min(baseStride, activeLength * 0.5);
                float transmittance = 1.0;
                float3 radiance = 0.0;
                float3 sunDir = normalize(_SunDir.xyz);
                float phase = hg(dot(rayDir, sunDir), 0.58) * 0.72 + hg(dot(rayDir, sunDir), -0.22) * 0.28;
                float weightedDistance = 0.0;
                float previousEmptyStride = 0.0;

                [loop] for (int step = 0; step < PRIMARY_STEPS && t < dstEnd; step++)
                {
                    if (!secondSegment && t >= firstEnd)
                    {
                        secondSegment = true;
                        t = secondStart + blue * min(baseStride, secondLength * 0.5);
                        previousEmptyStride = 0.0;
                    }
                    float segmentEnd = secondSegment ? secondEnd : firstEnd;
                    if (t >= segmentEnd) break;
                    float3 position = cameraPosition + rayDir * t;
                    float height01;
                    float density = sampleDensity(position, shellCenter, height01);
                    if (density > 0.001 && previousEmptyStride > 0.0)
                    {
                        // Recover a thin edge skipped by the previous empty step.
                        float halfStep = previousEmptyStride * 0.5;
                        float3 entryPosition = position - rayDir * halfStep;
                        float entryHeight;
                        float entryDensity = sampleDensity(entryPosition, shellCenter, entryHeight);
                        if (entryDensity > 0.001)
                        {
                            t -= halfStep;
                            position = entryPosition;
                            density = entryDensity;
                            height01 = entryHeight;
                        }
                    }

                    bool dense = density > 0.001;
                    float marchStride = min(baseStride * (dense ? 0.5 : 1.4), segmentEnd - t);
                    previousEmptyStride = dense ? 0.0 : marchStride;
                    if (dense)
                    {
                        float light = lightmarch(position, shellCenter, sunDir);
                        float opticalDepth = density * marchStride * CLOUD_EXTINCTION;
                        float sampleT = exp(-opticalDepth);
                        float powder = 1.0 - exp(-opticalDepth * 2.0);
                        float3 ambient = lerp(_CloudShadowColor.rgb * 0.70, _CloudShadowColor.rgb, height01);
                        float directLight = saturate(light * (1.15 + height01 * 0.30) + powder * light * 0.18);
                        float3 shade = lerp(ambient, _CloudLightColor.rgb, directLight);
                        float3 skyAmbient = lerp(_SkyHorizon.rgb, _SkyZenith.rgb, height01);
                        shade = lerp(shade, skyAmbient, 0.07);
                        float3 hazyTint = lerp(_SkyHorizon.rgb, _CloudLightColor.rgb, 0.55);
                        shade = lerp(shade, hazyTint, _HazeAmount * 0.28);
                        float3 sunSilver = _SunColor.rgb * saturate(phase * 1.5) * powder * light * 0.24;
                        float visibleOpacity = transmittance * (1.0 - sampleT);
                        radiance += visibleOpacity * (shade + sunSilver);
                        weightedDistance += visibleOpacity * t;
                        transmittance *= sampleT;
                        if (transmittance < 0.015) break;
                    }
                    t += marchStride;
                }

                float alpha = 1.0 - transmittance;
                if (alpha <= 0.001) clip(-1);
                float meanCloudDistance = weightedDistance / alpha;
                float3 color = radiance / alpha;
                float haze = saturate(_HazeAmount * smoothstep(3500.0, 18000.0, meanCloudDistance));
                color = lerp(color, _SkyHorizon.rgb, haze);
                alpha *= 1.0 - smoothstep(16000.0, MAX_CLOUD_DISTANCE, meanCloudDistance);
                // Invert LinearEyeDepth on both Z conventions and clamp clouds past the far plane.
                float eyeCloudDepth = max(0.01, meanCloudDistance * forwardCos);
                float rawCloudDepth = saturate((rcp(eyeCloudDepth) - _ZBufferParams.w) / _ZBufferParams.z);
                fragOutput o;
                o.color = float4(color, min(0.96, alpha));
                o.depth = rawCloudDepth;
                return o;
            }
            ENDCG
        }
    }
    Fallback Off
}
