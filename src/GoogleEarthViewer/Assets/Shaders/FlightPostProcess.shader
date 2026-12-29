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

        Pass
        {
            Name "FlightPostProcess"
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

            float4 _BlitTexture_TexelSize;
            CBUFFER_START(UnityPerMaterial)
                half _Sharpness;
                half _AaStrength;
                float _PostExposure;
                half _Contrast;
                half _Saturation;
                half _TonemapAmount;
            CBUFFER_END

            half3 SampleBlit(float2 uv)
            {
                return SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp, uv, 0).rgb;
            }

            half calcLuma(half3 c)
            {
                return dot(c, half3(0.299h, 0.587h, 0.114h));
            }

            half4 Frag(Varyings fin) : SV_Target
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

                    if (lRange >= max(0.0312h, lMax * 0.125h))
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
                    half3 casRgb = saturate((rgb + (cN + cS + cE + cW) * weight) * rcpWeight);
                    rgb = lerp(rgb, casRgb, saturate(_Sharpness));
                }

                // Gamma-aware exposure, hue-preserving filmic highlight rolloff, and shadow-safe contrast.
                half3 lin = pow(max(rgb, 0.0h), 2.2h);
                lin *= (half)exp2(_PostExposure);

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
            ENDHLSL
        }
    }
    Fallback Off
}
