Shader "Liftoff/FlightPostProcess"
{
    Properties
    {
        _MainTex ("Source", 2D) = "white" {}
        _Sharpness ("CAS Sharpness", Range(0, 1)) = 0.22
        _AaStrength ("AA Strength", Range(0, 1)) = 1.0
        _PostExposure ("Exposure EV", Range(-1.5, 1.5)) = 0.0
        _Contrast ("Contrast", Range(0.8, 1.35)) = 1.03
        _Saturation ("Saturation", Range(0.5, 1.5)) = 1.04
        _TonemapAmount ("Filmic Rolloff", Range(0, 1)) = 1.0
    }

    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" }
        Cull Off
        ZWrite Off
        ZTest Always

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

        float4 _BlitTexture_TexelSize;
        float4 _FlightAoTexelSize;
        float _FlightDepthAvailable;
        TEXTURE2D_X(_FlightAO);
        TEXTURE2D_X(_FlightBloom);
        TEXTURE2D_X(_BloomHigherMip);

        CBUFFER_START(UnityPerMaterial)
            half _Sharpness;
            half _AaStrength;
            float _PostExposure;
            half _Contrast;
            half _Saturation;
            half _TonemapAmount;
            float4 _AoParams;
            float4 _BloomParams;
        CBUFFER_END

        half3 SampleBlit(float2 uv)
        {
            return SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp, uv, 0).rgb;
        }

        half calcLuma(half3 c)
        {
            return dot(c, half3(0.299h, 0.587h, 0.114h));
        }

        bool IsSkyDepth(float rawDepth)
        {
            #if UNITY_REVERSED_Z
                return rawDepth <= 1e-6;
            #else
                return rawDepth >= 1.0 - 1e-6;
            #endif
        }

        float SampleSceneDepthLod(float2 uv)
        {
            return SAMPLE_TEXTURE2D_X_LOD(_CameraDepthTexture, sampler_CameraDepthTexture, UnityStereoTransformScreenSpaceTex(uv), 0).r;
        }

        float3 ReconstructViewPos(float2 uv, float eyeZ)
        {
            float2 ndcXY = uv * 2.0 - 1.0;
            float2 scale = rcp(max(abs(float2(unity_CameraProjection._m00, unity_CameraProjection._m11)), 1e-4));
            return float3(ndcXY * scale * eyeZ, eyeZ);
        }

        float DepthWeight(float2 uv, float eyeC)
        {
            float rawDepth = SampleSceneDepth(uv);
            if (IsSkyDepth(rawDepth)) return 0.0;
            float eyeTap = LinearEyeDepth(rawDepth, _ZBufferParams);
            return exp(-abs(eyeTap - eyeC) / max(0.08 * eyeC, 0.5));
        }

        float UpsampleAO(float2 uv, float eyeC)
        {
            float2 grid = uv * _FlightAoTexelSize.zw - 0.5;
            float2 baseUv = (floor(grid) + 0.5) * _FlightAoTexelSize.xy;
            float2 f = frac(grid);
            float sum = 0.0;
            float weightSum = 0.0;
            [unroll] for (int i = 0; i < 4; ++i)
            {
                float2 corner = float2(i % 2, i / 2);
                float2 tapUv = saturate(baseUv + corner * _FlightAoTexelSize.xy);
                float2 bilinear = lerp(1.0 - f, f, corner);
                float w = bilinear.x * bilinear.y * DepthWeight(tapUv, eyeC);
                sum += w * SAMPLE_TEXTURE2D_X_LOD(_FlightAO, sampler_LinearClamp, tapUv, 0).r;
                weightSum += w;
            }
            float fallbackAo = SAMPLE_TEXTURE2D_X_LOD(_FlightAO, sampler_LinearClamp, uv, 0).r;
            return weightSum < 1e-4 ? fallbackAo : (sum / weightSum);
        }

        half4 FragComposite(Varyings fin) : SV_Target
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(fin);
            float2 uv = fin.texcoord;
            float2 texel = _BlitTexture_TexelSize.xy;
            half3 cC = SampleBlit(uv);
            half3 cN = SampleBlit(uv + float2(0.0, texel.y));
            half3 cS = SampleBlit(uv - float2(0.0, texel.y));
            half3 cE = SampleBlit(uv + float2(texel.x, 0.0));
            half3 cW = SampleBlit(uv - float2(texel.x, 0.0));

            half3 rgb = cC;

            // Lightweight edge-directed FXAA (diagonal taps fetched only on contrast edges).
            if (_AaStrength > 0.001h)
            {
                half lC = calcLuma(cC);
                half lN = calcLuma(cN);
                half lS = calcLuma(cS);
                half lE = calcLuma(cE);
                half lW = calcLuma(cW);
                half lMin = min(lC, min(min(lN, lS), min(lE, lW)));
                half lMax = max(lC, max(max(lN, lS), max(lE, lW)));
                half lRange = lMax - lMin;

                if (lRange >= max(0.04h, lMax * 0.145h))
                {
                    half lNW = calcLuma(SampleBlit(uv + float2(-texel.x, texel.y)));
                    half lNE = calcLuma(SampleBlit(uv + float2(texel.x, texel.y)));
                    half lSW = calcLuma(SampleBlit(uv + float2(-texel.x, -texel.y)));
                    half lSE = calcLuma(SampleBlit(uv + float2(texel.x, -texel.y)));

                    float2 edgeDir;
                    edgeDir.x = -((lNW + lNE) - (lSW + lSE));
                    edgeDir.y = (lNW + lSW) - (lNE + lSE);

                    float dirReduce = max((lNW + lNE + lSW + lSE) * 0.03125, 0.0078125);
                    float rcpDirMin = rcp(min(abs(edgeDir.x), abs(edgeDir.y)) + dirReduce);
                    edgeDir = clamp(edgeDir * rcpDirMin, float2(-6.0, -6.0), float2(6.0, 6.0)) * texel;

                    half3 tapA = 0.5h * (
                        SampleBlit(uv + edgeDir * (1.0 / 3.0 - 0.5)) +
                        SampleBlit(uv + edgeDir * (2.0 / 3.0 - 0.5)));
                    half3 tapB = tapA * 0.5h + 0.25h * (
                        SampleBlit(uv + edgeDir * -0.5) +
                        SampleBlit(uv + edgeDir * 0.5));

                    half lB = calcLuma(tapB);
                    half lCornerMin = min(lMin, min(min(lNW, lNE), min(lSW, lSE)));
                    half lCornerMax = max(lMax, max(max(lNW, lNE), max(lSW, lSE)));
                    half3 aaRgb = (lB < lCornerMin || lB > lCornerMax) ? tapA : tapB;
                    rgb = lerp(rgb, aaRgb, saturate(_AaStrength));
                }
            }

            // AMD FidelityFX CAS reusing the 5-tap cross with zero extra texture fetches.
            if (_Sharpness > 0.001h)
            {
                half3 mn = min(rgb, min(min(cN, cS), min(cE, cW)));
                half3 mx = max(rgb, max(max(cN, cS), max(cE, cW)));
                half3 rcpMx = rcp(max(mx, half3(1e-4h, 1e-4h, 1e-4h)));
                half3 amp = sqrt(saturate(min(mn, 2.0h - mx) * rcpMx));
                half peak = -rcp(lerp(8.0h, 5.0h, saturate(_Sharpness)));
                half3 weight = amp * peak;
                half3 rcpWeight = rcp(1.0h + 4.0h * weight);
                half3 casRgb = clamp((rgb + (cN + cS + cE + cW) * weight) * rcpWeight, mn, mx);
                rgb = lerp(rgb, casRgb, saturate(_Sharpness));
            }

            // Gamma-aware exposure, hue-preserving filmic highlight rolloff, and shadow-safe contrast.
            half3 lin = pow(max(rgb, 0.0h), 2.2h);
            lin *= (half)exp2(_PostExposure);

            if (_AoParams.w > 0.5 && _FlightDepthAvailable > 0.5)
            {
                float rawC = SampleSceneDepth(uv);
                if (!IsSkyDepth(rawC))
                {
                    float eyeC = LinearEyeDepth(rawC, _ZBufferParams);
                    float ao = UpsampleAO(uv, eyeC);
                    lin *= (half)lerp(1.0, ao, saturate(_AoParams.x));
                }
            }
            if (_BloomParams.z > 0.001)
            {
                half3 bloom = SAMPLE_TEXTURE2D_X_LOD(_FlightBloom, sampler_LinearClamp, uv, 0).rgb;
                lin += bloom * (half)_BloomParams.z;
            }

            if (_TonemapAmount > 0.001h)
            {
                half peakLuma = max(dot(lin, half3(0.2126h, 0.7152h, 0.0722h)), 1e-4h);
                // Luminance-preserving soft highlight rolloff preserves natural sky blues without hue shift.
                half mappedLuma = (peakLuma * (1.04h + peakLuma * 0.22h)) / (1.0h + peakLuma * 0.26h);
                half3 rolled = lin * (mappedLuma / peakLuma);
                lin = lerp(lin, rolled, saturate(_TonemapAmount));
            }

            // Zero-anchored power contrast preserves dark shadow gradations without black crush.
            lin = pow(max(lin, 0.0h), _Contrast);
            half linLuma = dot(lin, half3(0.2126h, 0.7152h, 0.0722h));
            lin = max(0.0h, lerp(half3(linLuma, linLuma, linLuma), lin, _Saturation));

            rgb = pow(saturate(lin), 1.0h / 2.2h);
            return half4(rgb, 1.0h);
        }

        // Use the nearer depth difference on each axis to avoid crossing silhouettes.
        float3 ViewDerivative(float2 uv, float2 stepUv, float3 posC)
        {
            float2 uvL = saturate(uv - stepUv);
            float2 uvR = saturate(uv + stepUv);
            float rawL = SampleSceneDepth(uvL);
            float rawR = SampleSceneDepth(uvR);
            if (IsSkyDepth(rawL) && IsSkyDepth(rawR)) return 0.0;
            float zL = LinearEyeDepth(rawL, _ZBufferParams);
            float zR = LinearEyeDepth(rawR, _ZBufferParams);
            if (IsSkyDepth(rawR) || (!IsSkyDepth(rawL) && abs(zL - posC.z) < abs(zR - posC.z)))
                return posC - ReconstructViewPos(uvL, zL);
            return ReconstructViewPos(uvR, zR) - posC;
        }

        half4 FragAOGenerate(Varyings fin) : SV_Target
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(fin);
            float2 uv = fin.texcoord;
            float rawC = SampleSceneDepth(uv);
            if (IsSkyDepth(rawC)) return 1.0h;
            float zC = LinearEyeDepth(rawC, _ZBufferParams);
            float distFade = 1.0 - smoothstep(400.0, 1800.0, zC);
            if (distFade <= 0.001) return 1.0h;

            float3 posC = ReconstructViewPos(uv, zC);
            float3 dX = ViewDerivative(uv, float2(_FlightAoTexelSize.x, 0.0), posC);
            float3 dY = ViewDerivative(uv, float2(0.0, _FlightAoTexelSize.y), posC);
            float3 n = cross(dY, dX);
            float3 normalVS = dot(n, n) > 1e-20 ? normalize(n) : float3(0.0, 0.0, -1.0);
            if (dot(normalVS, -posC) < 0.0) normalVS = -normalVS;

            float radius = _AoParams.y;
            float projY = abs(unity_CameraProjection._m11);
            float aspect = max(_ScreenParams.x / max(_ScreenParams.y, 1.0), 0.25);
            float radiusY = clamp(radius * projY * 0.5 / max(zC, 0.5), 0.004, 0.055);
            float2 radiusUv = float2(radiusY / aspect, radiusY);
            int count = (_AoParams.z >= 7.5) ? 8 : 6;
            float sum = 0.0;
            // A fixed Vogel spiral keeps the pattern stable between frames.
            for (int i = 0; i < count; ++i)
            {
                float angle = i * 2.39996323;
                float2 dir = float2(cos(angle), sin(angle));
                float fracRadius = sqrt((i + 0.5) / count);
                float2 tapUv = saturate(uv + dir * (fracRadius * radiusUv));
                float rawT = SampleSceneDepthLod(tapUv);
                if (IsSkyDepth(rawT)) continue;
                float zT = LinearEyeDepth(rawT, _ZBufferParams);
                if (abs(zT - zC) > radius * 2.5) continue;
                float3 posT = ReconstructViewPos(tapUv, zT);
                float3 diff = posT - posC;
                float dist = length(diff);
                float rangeCheck = smoothstep(0.0, 1.0, radius / max(abs(posT.z - posC.z), 0.001));
                float occ = saturate(dot(normalVS, diff / max(dist, 0.001)) - 0.06);
                sum += occ * rangeCheck;
            }
            float ao = 1.0 - saturate((sum / max((float)count, 1.0)) * 2.2 * distFade);
            return half4(ao, ao, ao, 1.0h);
        }

        half4 BlurAO(float2 uv, float2 axis)
        {
            float rawC = SampleSceneDepth(uv);
            if (IsSkyDepth(rawC)) return 1.0h;
            float eyeC = LinearEyeDepth(rawC, _ZBufferParams);
            float sum = 0.0;
            float weightSum = 0.0;
            [unroll] for (int i = -2; i <= 2; ++i)
            {
                float2 tapUv = saturate(uv + i * axis);
                float gaussian = i == 0 ? 0.38774 : (abs(i) == 1 ? 0.24477 : 0.06136);
                float w = gaussian * DepthWeight(tapUv, eyeC);
                sum += w * SampleBlit(tapUv).r;
                weightSum += w;
            }
            half ao = (half)(sum / max(weightSum, 1e-4));
            return half4(ao, ao, ao, 1.0h);
        }

        half4 FragAOBlurHorizontal(Varyings fin) : SV_Target
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(fin);
            return BlurAO(fin.texcoord, float2(_FlightAoTexelSize.x, 0.0));
        }

        half4 FragAOBlurVertical(Varyings fin) : SV_Target
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(fin);
            return BlurAO(fin.texcoord, float2(0.0, _FlightAoTexelSize.y));
        }

        half3 DiagonalSum(float2 uv, float2 texel)
        {
            float2 other = float2(texel.x, -texel.y);
            return SampleBlit(uv + texel) + SampleBlit(uv - texel)
                 + SampleBlit(uv + other) + SampleBlit(uv - other);
        }

        half4 FragBloomPrefilter(Varyings fin) : SV_Target
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(fin);
            float2 uv = fin.texcoord;
            half3 avgRgb = DiagonalSum(uv, 0.5 * _BlitTexture_TexelSize.xy) * 0.25h;
            half3 lin = pow(max(avgRgb, 0.0h), 2.2h);
            lin = min(lin, 4.0h);
            if (_FlightDepthAvailable > 0.5 && _BloomParams.w > 0.0)
            {
                if (IsSkyDepth(SampleSceneDepth(uv))) lin *= (half)_BloomParams.w;
            }

            half threshold = (half)_BloomParams.x;
            half knee = (half)_BloomParams.y;
            half br = max(lin.r, max(lin.g, lin.b));
            half soft = clamp(br - threshold + knee, 0.0h, 2.0h * knee);
            soft = soft * soft / (4.0h * knee + 1e-4h);
            half contrib = max(soft, br - threshold) / max(br, 1e-4h);
            return half4(lin * max(contrib, 0.0h), 1.0h);
        }

        half4 FragBloomDown(Varyings fin) : SV_Target
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(fin);
            float2 uv = fin.texcoord;
            return half4(SampleBlit(uv) * 0.5h + DiagonalSum(uv, _BlitTexture_TexelSize.xy) * 0.125h, 1.0h);
        }

        half4 FragBloomUp(Varyings fin) : SV_Target
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(fin);
            float2 uv = fin.texcoord;
            float2 texel = _BlitTexture_TexelSize.xy;
            float2 dx = float2(texel.x, 0.0);
            float2 dy = float2(0.0, texel.y);
            half3 cardinal = SampleBlit(uv + dx) + SampleBlit(uv - dx) + SampleBlit(uv + dy) + SampleBlit(uv - dy);
            half3 tent = (DiagonalSum(uv, texel) + 2.0h * cardinal + 4.0h * SampleBlit(uv)) * 0.0625h;
            half3 higher = SAMPLE_TEXTURE2D_X_LOD(_BloomHigherMip, sampler_LinearClamp, uv, 0).rgb;
            return half4(tent + higher, 1.0h);
        }
        ENDHLSL

        Pass
        {
            Name "Composite"
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment FragComposite
            ENDHLSL
        }

        Pass
        {
            Name "AOGenerate"
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment FragAOGenerate
            ENDHLSL
        }

        Pass
        {
            Name "AOBlurHorizontal"
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment FragAOBlurHorizontal
            ENDHLSL
        }

        Pass
        {
            Name "AOBlurVertical"
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment FragAOBlurVertical
            ENDHLSL
        }

        Pass
        {
            Name "BloomPrefilter"
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment FragBloomPrefilter
            ENDHLSL
        }

        Pass
        {
            Name "BloomDown"
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment FragBloomDown
            ENDHLSL
        }

        Pass
        {
            Name "BloomUp"
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment FragBloomUp
            ENDHLSL
        }
    }
    Fallback Off
}
