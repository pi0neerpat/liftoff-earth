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
        Cull Off
        ZWrite Off
        ZTest Always

        Pass
        {
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_TexelSize;
            half _Sharpness;
            half _AaStrength;
            float _PostExposure;
            half _Contrast;
            half _Saturation;
            half _TonemapAmount;

            struct appdata
            {
                float4 position : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            half calcLuma(half3 c)
            {
                return dot(c, half3(0.299h, 0.587h, 0.114h));
            }

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.position);
                o.uv = v.uv;
                return o;
            }

            half4 frag(v2f i) : SV_Target
            {
                float2 texel = _MainTex_TexelSize.xy;
                half3 cC = tex2D(_MainTex, i.uv).rgb;
                half3 cN = tex2D(_MainTex, i.uv + float2(0.0, texel.y)).rgb;
                half3 cS = tex2D(_MainTex, i.uv - float2(0.0, texel.y)).rgb;
                half3 cE = tex2D(_MainTex, i.uv + float2(texel.x, 0.0)).rgb;
                half3 cW = tex2D(_MainTex, i.uv - float2(texel.x, 0.0)).rgb;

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
                        half lNW = calcLuma(tex2D(_MainTex, i.uv + float2(-texel.x, texel.y)).rgb);
                        half lNE = calcLuma(tex2D(_MainTex, i.uv + float2(texel.x, texel.y)).rgb);
                        half lSW = calcLuma(tex2D(_MainTex, i.uv + float2(-texel.x, -texel.y)).rgb);
                        half lSE = calcLuma(tex2D(_MainTex, i.uv + float2(texel.x, -texel.y)).rgb);

                        float2 edgeDir;
                        edgeDir.x = -((lNW + lNE) - (lSW + lSE));
                        edgeDir.y = (lNW + lSW) - (lNE + lSE);

                        float dirReduce = max((lNW + lNE + lSW + lSE) * 0.03125, 0.0078125);
                        float rcpDirMin = rcp(min(abs(edgeDir.x), abs(edgeDir.y)) + dirReduce);
                        edgeDir = clamp(edgeDir * rcpDirMin, float2(-6.0, -6.0), float2(6.0, 6.0)) * texel;

                        half3 tapA = 0.5h * (
                            tex2D(_MainTex, i.uv + edgeDir * (1.0 / 3.0 - 0.5)).rgb +
                            tex2D(_MainTex, i.uv + edgeDir * (2.0 / 3.0 - 0.5)).rgb);
                        half3 tapB = tapA * 0.5h + 0.25h * (
                            tex2D(_MainTex, i.uv + edgeDir * -0.5).rgb +
                            tex2D(_MainTex, i.uv + edgeDir * 0.5).rgb);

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
            ENDCG
        }
    }
    Fallback Off
}
