Shader "Liftoff/CesiumMatteTerrain"
{
    Properties
    {
        _baseColorTexture ("Base Color Texture", 2D) = "white" {}
        _baseColorFactor ("Base Color Factor", Color) = (1,1,1,1)
        _baseColorTextureRotation ("Base Color Texture Rotation", Vector) = (0,1,0,0)
        _baseColorTextureCoordinateIndex ("Base Color UV Index", Float) = 0
    }

    SubShader
    {
        Tags { "Queue"="Geometry" "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" }
        HLSLINCLUDE
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_baseColorTexture);
            SAMPLER(sampler_baseColorTexture);
            CBUFFER_START(UnityPerMaterial)
                float4 _baseColorTexture_ST;
                float4 _baseColorTextureRotation;
                float _baseColorTextureCoordinateIndex;
                half4 _baseColorFactor;
            CBUFFER_END
        ENDHLSL

        Pass
        {
            Name "UniversalForward"
            Tags { "LightMode"="UniversalForward" }
            Cull Back
            ZWrite On
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag

            half4 _EnvTint, _DroneLightColor;
            half4 _EnvFogColor, _EnvSunColor, _EnvZenithColor;
            float4 _EnvTerrainEnhance;
            float4 _EnvFogParams, _EnvSunDir;
            half _EnvExposure, _EnvNightAmount;
            float4 _DroneLightPos, _DroneLightDir, _DroneLightParams;

            struct appdata
            {
                float4 positionOS : POSITION;
                float2 uv0 : TEXCOORD0;
                float2 uv1 : TEXCOORD1;
                float2 uv2 : TEXCOORD2;
                float2 uv3 : TEXCOORD3;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 worldPos : TEXCOORD1;
            };

            float terrainHash(float2 p)
            {
                float3 p3 = frac(float3(p.xyx) * 0.1031);
                p3 += dot(p3, p3.yzx + 33.33);
                return frac((p3.x + p3.y) * p3.z);
            }

            float terrainNoise(float2 p)
            {
                float2 cell = floor(p);
                float2 f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                float a = terrainHash(cell);
                float b = terrainHash(cell + float2(1.0, 0.0));
                float c = terrainHash(cell + float2(0.0, 1.0));
                float d = terrainHash(cell + float2(1.0, 1.0));
                return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
            }

            // Procedural close-range grit blended across world axes using sign-invariant absN.
            half triplanarDetail(float3 wPos, float3 absN)
            {
                float3 blend = absN * absN + 0.01;
                blend /= max(blend.x + blend.y + blend.z, 0.001);
                float gX = terrainNoise(wPos.yz * 1.15) * 0.62 + terrainNoise(wPos.yz * 5.2) * 0.38;
                float gY = terrainNoise(wPos.xz * 1.15) * 0.62 + terrainNoise(wPos.xz * 5.2) * 0.38;
                float gZ = terrainNoise(wPos.xy * 1.15) * 0.62 + terrainNoise(wPos.xy * 5.2) * 0.38;
                return (half)(gX * blend.x + gY * blend.y + gZ * blend.z) - 0.5h;
            }

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = TransformObjectToHClip(v.positionOS.xyz);
                o.worldPos = TransformObjectToWorld(v.positionOS.xyz);
                int index = (int)_baseColorTextureCoordinateIndex;
                float2 uv = index == 1 ? v.uv1 : index == 2 ? v.uv2 : index == 3 ? v.uv3 : v.uv0;
                uv *= _baseColorTexture_ST.xy;
                // Cesium stores rotation as sine, cosine and adds the offset after rotating.
                float sine = _baseColorTextureRotation.x;
                float cosine = _baseColorTextureRotation.y;
                o.uv = float2(cosine * uv.x + sine * uv.y, cosine * uv.y - sine * uv.x)
                    + _baseColorTexture_ST.zw;
                return o;
            }

            half4 frag(v2f i) : SV_Target
            {
                half4 albedo = SAMPLE_TEXTURE2D(_baseColorTexture, sampler_baseColorTexture, i.uv) * _baseColorFactor;
                float dist = length(i.worldPos - _WorldSpaceCameraPos);
                float3 viewDir = (_WorldSpaceCameraPos - i.worldPos) / max(dist, 0.001);

                // Sign-invariant geometric axis weights only (never flips sign or shades vertical tile skirts).
                float3 geoN = abs(cross(ddx(i.worldPos), ddy(i.worldPos)));
                float geoLenSq = dot(geoN, geoN);
                float3 absN = geoLenSq > 1e-10 ? geoN * rsqrt(geoLenSq) : float3(0.0, 1.0, 0.0);

                // Heuristic mask for flat, dark/cool water bodies (horizontal surfaces only).
                half albedoLum = dot(albedo.rgb, half3(0.299h, 0.587h, 0.114h));
                half flatMask = smoothstep(0.92h, 0.965h, (half)absN.y);
                half darkBand = smoothstep(0.56h, 0.24h, albedoLum) * smoothstep(0.015h, 0.075h, albedoLum);
                half coolChroma = smoothstep(0.045h, -0.025h, albedo.r - max(albedo.g, albedo.b));
                half lowWarmth = smoothstep(0.14h, 0.02h, albedo.r - albedo.b);
                half sunStrength = saturate(dot(_EnvSunColor.rgb, half3(0.33h, 0.34h, 0.33h)));
                half waterMask = flatMask * darkBand * coolChroma * lowWarmth * step(0.001h, sunStrength);

                // Terrain-only aerial-haze clarity and selective vibrance (leaves skybox hue untouched).
                half daylight = 1.0h - _EnvNightAmount;
                half terrainClarity = lerp(0.96h, 1.07h, smoothstep(0.10h, 0.85h, albedoLum));
                half maxCh = max(albedo.r, max(albedo.g, albedo.b));
                half minCh = min(albedo.r, min(albedo.g, albedo.b));
                half sat = maxCh - minCh;
                half vibrance = (1.0h - sat) * 0.16h * daylight * step(0.001h, sunStrength);
                half3 enhanced = saturate(lerp(half3(albedoLum, albedoLum, albedoLum), albedo.rgb, 1.0h + vibrance) * terrainClarity);
                albedo.rgb = lerp(albedo.rgb, enhanced, _EnvTerrainEnhance.x);

                // Distance-faded triplanar micro-detail for close-range photogrammetry surfaces.
                half detailFade = (1.0h - smoothstep(10.0h, 58.0h, (half)dist)) * (1.0h - waterMask) * _EnvTerrainEnhance.y;
                if (detailFade > 0.005h)
                {
                    half grit = triplanarDetail(i.worldPos, absN);
                    albedo.rgb = saturate(albedo.rgb * (1.0h + grit * (0.16h * detailFade)));
                }

                // Preserve baked photogrammetry lighting with time-of-day tint and exposure (no skirt-exposing N.L).
                float3 sunDir = dot(_EnvSunDir.xyz, _EnvSunDir.xyz) > 0.01 ? normalize(_EnvSunDir.xyz) : float3(0.0, 1.0, 0.0);
                half3 lighting = _EnvTint.rgb * _EnvExposure;
                lighting += half3(0.025h, 0.042h, 0.075h) * _EnvNightAmount;
                if (_DroneLightParams.z > 0.001)
                {
                    float3 toTile = i.worldPos - _DroneLightPos.xyz;
                    float distanceToLight = max(length(toTile), 0.001);
                    float cone = dot(toTile / distanceToLight, _DroneLightDir.xyz);
                    float beam = smoothstep(_DroneLightParams.y, _DroneLightParams.w, cone);
                    float reach = saturate(1.0 - distanceToLight / _DroneLightParams.x);
                    lighting += _DroneLightColor.rgb * (_DroneLightParams.z * beam * reach * reach);
                }
                half4 color = half4(albedo.rgb * lighting, 1.0h);

                // Subtle Fresnel sky reflection and sun glint on flat horizontal water surfaces.
                waterMask *= _EnvTerrainEnhance.z;
                if (waterMask > 0.01h)
                {
                    float2 waveUv = i.worldPos.xz * 0.22 + float2(_Time.y * 0.35, -_Time.y * 0.24);
                    float wA = terrainNoise(waveUv) - 0.5;
                    float wB = terrainNoise(waveUv * 2.35 + float2(7.1, 3.7)) - 0.5;
                    float3 waterN = normalize(float3(wA * 0.065 + wB * 0.035, 1.0, wB * 0.065 - wA * 0.035));
                    half ndv = saturate((half)dot(waterN, viewDir));
                    half fresnel = 0.08h + 0.58h * pow(1.0h - ndv, 3.0h);
                    half3 skyReflect = lerp(_EnvFogColor.rgb, _EnvZenithColor.rgb, 0.35h) * lerp(0.22h, 1.0h, daylight);
                    float3 halfVec = normalize(sunDir + viewDir);
                    half glint = pow(saturate((half)dot(waterN, halfVec)), 72.0h) * daylight;
                    color.rgb = lerp(color.rgb, skyReflect, waterMask * fresnel * 0.62h);
                    color.rgb += _EnvSunColor.rgb * (glint * waterMask * (0.32h + 0.55h * fresnel));
                }

                // Layered exponential height fog + gentle aerial perspective + warm Mie sun scatter.
                if (_EnvFogParams.z > 0.0 && _EnvFogParams.y > 0.0)
                {
                    float haze = saturate(_EnvFogParams.w);
                    float fogStart = lerp(_EnvFogParams.x * 0.55, _EnvFogParams.x * 0.30, haze);
                    float fogSpan = max(_EnvFogParams.y - fogStart, 1.0);
                    float fogDist = max(0.0, dist - fogStart);
                    float expFog = 1.0 - exp(-2.35 * (fogDist / fogSpan));
                    float heightAboveFloor = max(0.0, i.worldPos.y - (_WorldSpaceCameraPos.y - 55.0));
                    float heightFactor = lerp(0.68, 1.0, exp(-heightAboveFloor * 0.0022));
                    float farCutoff = smoothstep(_EnvFogParams.y * 0.72, _EnvFogParams.y, dist);
                    float aerialDist = saturate(smoothstep(_EnvFogParams.x * 0.25, _EnvFogParams.y * 0.92, dist));
                    float fogAmount = saturate(max(expFog * heightFactor * lerp(0.55, 1.0, aerialDist), farCutoff));
                    half sunAlign = saturate((half)dot(-viewDir, sunDir));
                    half mie = pow(sunAlign, 5.0h) * daylight * (0.22h + 0.32h * (half)haze);
                    half aerial = (half)aerialDist * daylight;
                    half3 coolHaze = lerp(_EnvFogColor.rgb, _EnvZenithColor.rgb, 0.22h);
                    half3 fogRgb = lerp(_EnvFogColor.rgb, coolHaze, aerial);
                    fogRgb += _EnvSunColor.rgb * half3(0.38h, 0.24h, 0.11h) * (mie * (half)fogAmount);
                    float legacyFogStart = lerp(_EnvFogParams.x, _EnvFogParams.x * 0.45, haze);
                    float legacyFog = smoothstep(legacyFogStart, _EnvFogParams.y, dist);
                    half3 legacyColor = lerp(color.rgb, _EnvFogColor.rgb, legacyFog * _EnvFogParams.z);
                    half lum = dot(color.rgb, half3(0.299h, 0.587h, 0.114h));
                    half3 distant = lerp(color.rgb, lum.xxx, 0.16h * aerial);
                    half valley = saturate(((half)heightFactor - 0.68h) / 0.32h);
                    half lift = valley * aerial * (1.0h - (half)aerialDist) * saturate(1.0h - 2.0h * lum);
                    distant += half3(0.05h, 0.08h, 0.12h) * lift;
                    half3 heightColor = lerp(distant, fogRgb, fogAmount * _EnvFogParams.z);
                    color.rgb = lerp(legacyColor, heightColor, saturate(_EnvTerrainEnhance.w));
                }
                return color;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode"="DepthOnly" }
            ZWrite On
            ColorMask 0
            Cull Back
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex DepthVert
            #pragma fragment DepthFrag

            struct DepthAttributes { float4 positionOS : POSITION; };

            float4 DepthVert(DepthAttributes v) : SV_POSITION
            {
                return TransformObjectToHClip(v.positionOS.xyz);
            }

            half4 DepthFrag() : SV_Target
            {
                return 0;
            }
            ENDHLSL
        }
    }
    Fallback Off
}
