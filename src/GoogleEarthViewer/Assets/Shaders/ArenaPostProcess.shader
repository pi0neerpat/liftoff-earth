Shader "Liftoff/ArenaPostProcess"
{
    Properties
    {
        _MainTex ("Source", 2D) = "white" {}
        _ArenaOcclusion ("Ambient Occlusion", 2D) = "white" {}
        _ArenaBloom ("Bloom", 2D) = "black" {}
        _ArenaBloomPrev ("Bloom Level", 2D) = "black" {}
    }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always

        CGINCLUDE
        #include "UnityCG.cginc"
        #define ARENA_LIGHTING_NO_HEADLIGHT
        #include "ArenaLighting.cginc"

        sampler2D _MainTex, _ArenaOcclusion, _ArenaBloom, _ArenaBloomPrev;
        UNITY_DECLARE_DEPTH_TEXTURE(_CameraDepthTexture);
        float4 _MainTex_TexelSize, _ArenaOcclusion_TexelSize, _ArenaDepthTexelSize;
        float4 _ArenaCornerBL, _ArenaCornerTL, _ArenaCornerTR, _ArenaCornerBR;
        float4 _ArenaProjParams, _ArenaBlurAxis;
        float4 _EnvFogParams;
        half4 _EnvFogColor;

        // Keep full UV precision for depth reconstruction at Retina resolutions.
        struct BlitData
        {
            float4 pos : SV_POSITION;
            float2 uv : TEXCOORD0;
        };

        BlitData vert(float4 pos : POSITION, float2 uv : TEXCOORD0)
        {
            BlitData o;
            o.pos = UnityObjectToClipPos(pos);
            o.uv = uv;
            return o;
        }

        float2 depthUv(float2 uv)
        {
            #if UNITY_UV_STARTS_AT_TOP
            if (_MainTex_TexelSize.y < 0.0) uv.y = 1.0 - uv.y;
            #endif
            return uv;
        }

        float2 depthCenter(float2 uv)
        {
            return (floor(uv * _ArenaDepthTexelSize.zw + 0.001) + 0.5) * _ArenaDepthTexelSize.xy;
        }

        float eyeDepth(float2 uv)
        {
            return LinearEyeDepth(SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, uv));
        }

        float3 viewPos(float2 uv, float z)
        {
            return float3((uv * 2.0 - 1.0) * _ArenaProjParams.xy, 1.0) * z;
        }

        float3 viewDelta(float2 uv, float3 center)
        {
            return viewPos(uv, eyeDepth(uv)) - center;
        }

        float horizon(float2 uv, float3 center, float3 n, float invRadiusSq)
        {
            float3 d = viewDelta(depthCenter(uv), center);
            float d2 = max(dot(d, d), 1e-6);
            float elevation = saturate(dot(n, d) * rsqrt(d2) - 0.055);
            return elevation * saturate(1.0 - d2 * invRadiusSq);
        }

        half4 fragOcclusion(BlitData i) : SV_Target
        {
            float2 uv = depthCenter(depthUv(i.uv));
            float z = eyeDepth(uv);
            if (z >= 90.0) return 1.0h;
            float3 center = viewPos(uv, z);
            float2 texel = _ArenaDepthTexelSize.xy;
            float3 left = viewDelta(uv - float2(texel.x, 0), center);
            float3 right = viewDelta(uv + float2(texel.x, 0), center);
            float3 down = viewDelta(uv - float2(0, texel.y), center);
            float3 up = viewDelta(uv + float2(0, texel.y), center);
            float3 dx = abs(left.z) < abs(right.z) ? -left : right;
            float3 dy = abs(down.z) < abs(up.z) ? -down : up;
            float3 rawN = cross(dy, dx);
            float lenSq = dot(rawN, rawN);
            float3 n = lenSq > 1e-10 ? rawN * rsqrt(lenSq) : float3(0.0, 0.0, -1.0);
            if (n.z > 0.0) n = -n;

            float radius = lerp(0.8, 2.2, saturate(z / 45.0));
            float2 reach = radius / (2.0 * max(z, _ArenaProjParams.z) * _ArenaProjParams.xy);
            reach = min(reach, float2(0.08, 0.08));
            float noise = frac(52.9829189 * frac(dot(i.pos.xy, float2(0.06711056, 0.00583715))));
            float2 axis;
            sincos(noise * 6.2831853, axis.y, axis.x);
            float obscurance = 0.0;
            const float sampleCount = 4.0;
            [unroll]
            for (int k = 0; k < 4; ++k)
            {
                float2 delta = reach * axis;
                float r = (k + noise + 0.5) * 0.11;
                float nearH = horizon(uv + r * delta, center, n, rcp(radius * radius));
                float farH = horizon(uv + (r + 0.45) * delta, center, n, rcp(radius * radius));
                obscurance += nearH + 0.75 * farH;
                axis = float2(-axis.y, axis.x);
            }
            float fade = 1.0 - smoothstep(55.0, 90.0, z);
            float ao = saturate(1.0 - 0.85 * (obscurance / sampleCount) * fade);
            return max(0.25h, (half)ao);
        }

        float depthWeight(float z, float other)
        {
            float delta = abs(z - other) / max(0.06, z * 0.025);
            return saturate(1.0 - delta * delta);
        }

        half4 fragBilateral(BlitData i) : SV_Target
        {
            float z = eyeDepth(depthCenter(depthUv(i.uv)));
            if (z >= 90.0) return 1.0h;
            float2 stepUV = _ArenaBlurAxis.xy * _MainTex_TexelSize.xy;
            float sum = 6.0 * tex2D(_MainTex, i.uv).r;
            float weights = 6.0;
            [unroll]
            for (int k = 1; k <= 2; ++k)
            {
                float2 a = i.uv - k * stepUV;
                float2 b = i.uv + k * stepUV;
                float spatial = k == 1 ? 4.0 : 1.0;
                float wa = spatial * depthWeight(z, eyeDepth(depthCenter(depthUv(a))));
                float wb = spatial * depthWeight(z, eyeDepth(depthCenter(depthUv(b))));
                sum += wa * tex2D(_MainTex, a).r + wb * tex2D(_MainTex, b).r;
                weights += wa + wb;
            }
            return sum / weights;
        }

        half4 karis(float2 uv)
        {
            half3 c = clamp(tex2D(_MainTex, uv).rgb, 0.0h, 8.0h);
            half weight = rcp(1.0h + dot(c, half3(0.2126h, 0.7152h, 0.0722h)));
            return half4(c * weight, weight);
        }

        half4 fragPrefilter(BlitData i) : SV_Target
        {
            float2 d = abs(_MainTex_TexelSize.xy);
            half4 taps = karis(i.uv + d) + karis(i.uv - d)
                       + karis(i.uv + float2(d.x, -d.y)) + karis(i.uv + float2(-d.x, d.y));
            half3 c = taps.rgb / taps.a;
            half brightness = max(c.r, max(c.g, c.b));
            const half threshold = 1.05h, knee = 0.45h;
            half soft = clamp(brightness - threshold + knee, 0.0h, 2.0h * knee);
            soft = soft * soft / (4.0h * knee);
            half scale = max(soft, brightness - threshold) / max(brightness, 0.0001h);
            return half4(c * scale, 1.0h);
        }

        half3 bloomTap(float2 uv)
        {
            return tex2D(_MainTex, uv).rgb;
        }

        half4 fragDown(BlitData i) : SV_Target
        {
            float2 d = _MainTex_TexelSize.xy;
            float2 e = float2(d.x, -d.y);
            half3 c = 4.0h * bloomTap(i.uv) + bloomTap(i.uv - d) + bloomTap(i.uv + d)
                     + bloomTap(i.uv - e) + bloomTap(i.uv + e);
            return half4(c * 0.125h, 1.0h);
        }

        half4 fragUp(BlitData i) : SV_Target
        {
            float2 d = 0.5 * _MainTex_TexelSize.xy;
            float2 e = float2(d.x, -d.y);
            float2 dx = float2(2.0 * d.x, 0);
            float2 dy = float2(0, 2.0 * d.y);
            half3 tent = 2.0h * (bloomTap(i.uv - d) + bloomTap(i.uv + d)
                               + bloomTap(i.uv - e) + bloomTap(i.uv + e))
                       + bloomTap(i.uv - dx) + bloomTap(i.uv + dx)
                       + bloomTap(i.uv - dy) + bloomTap(i.uv + dy);
            half3 prev = tex2D(_ArenaBloomPrev, i.uv).rgb;
            return half4(lerp(prev, tent / 12.0h, 0.65h), 1.0h);
        }

        // Reject half-resolution neighbors across silhouettes during enlargement too.
        half upsampleAO(float2 uv, float z)
        {
            float2 grid = uv * _ArenaOcclusion_TexelSize.zw - 0.5;
            float2 f = frac(grid);
            float2 origin = floor(grid) + 0.5;
            float sum = 0.0, weights = 0.0;
            [unroll]
            for (int k = 0; k < 4; ++k)
            {
                float2 corner = float2(k & 1, k >> 1);
                float2 st = (origin + corner) * _ArenaOcclusion_TexelSize.xy;
                float2 w = lerp(1.0 - f, f, corner);
                float weight = w.x * w.y * depthWeight(z, eyeDepth(depthCenter(st)));
                weights += weight;
                sum += weight * tex2D(_ArenaOcclusion, st).r;
            }
            return weights > 0.0001 ? sum / max(weights, 0.0001) : 1.0h;
        }

        half4 fragComposite(BlitData i) : SV_Target
        {
            // AO is generated in depth coordinates. Bloom follows the source color.
            float2 uv = depthUv(i.uv);
            half4 scene = tex2D(_MainTex, i.uv);
            half3 col = max(scene.rgb, 0.0h);
            float linear01Depth = Linear01Depth(SAMPLE_DEPTH_TEXTURE(_CameraDepthTexture, uv));
            bool isSky = linear01Depth >= 0.9999;
            if (!isSky)
            {
                float z = linear01Depth * _ArenaProjParams.w;
                if (z < 90.0)
                {
                    half ao = upsampleAO(uv, z);
                    half luma = dot(col, half3(0.2126h, 0.7152h, 0.0722h));
                    half ambient = lerp(0.45h, 1.0h, 1.0h - smoothstep(0.35h, 1.8h, luma));
                    half3 ambientSky = dot(_ArenaAmbientSky.rgb, half3(1.0h, 1.0h, 1.0h)) > 1e-4h
                        ? _ArenaAmbientSky.rgb
                        : _ArenaSkyColor.rgb;
                    half3 skyFill = 0.14h * saturate(ambientSky);
                    col *= 1.0h - (1.0h - skyFill) * (ambient * (1.0h - ao) * 0.85h);
                }
                float3 worldRay = lerp(lerp(_ArenaCornerBL.xyz, _ArenaCornerBR.xyz, uv.x),
                                       lerp(_ArenaCornerTL.xyz, _ArenaCornerTR.xyz, uv.x), uv.y);
                float3 worldPos = _WorldSpaceCameraPos + worldRay * linear01Depth;
                col = ArenaApplyDirectionalHeightFog(col, worldPos, _WorldSpaceCameraPos, _EnvFogColor.rgb, _EnvFogParams);
            }
            col += tex2D(_ArenaBloom, i.uv).rgb * 0.14h;
            if (_ArenaLightingFlags.x > 0.5)
            {
                col = ArenaFilmic(col);
                col += 0.085h * col * (1.0h - col) * (2.0h * col - 1.0h);
                col *= half3(1.012h, 1.0h, 0.986h);
            }
            float2 offset = i.uv * 2.0 - 1.0;
            float radial = 0.5 * dot(offset, offset);
            col *= 1.0h - 0.11h * radial * radial;
            return half4(col, scene.a);
        }
        ENDCG

        Pass
        {
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert
            #pragma fragment fragOcclusion
            ENDCG
        }
        Pass
        {
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert
            #pragma fragment fragBilateral
            ENDCG
        }
        Pass
        {
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert
            #pragma fragment fragPrefilter
            ENDCG
        }
        Pass
        {
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert
            #pragma fragment fragDown
            ENDCG
        }
        Pass
        {
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert
            #pragma fragment fragUp
            ENDCG
        }
        Pass
        {
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert
            #pragma fragment fragComposite
            ENDCG
        }
    }
    Fallback Off
}
