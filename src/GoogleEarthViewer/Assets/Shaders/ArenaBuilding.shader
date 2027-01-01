Shader "Liftoff/ArenaBuilding"
{
    Properties
    {
        _MainTex ("Facade", 2D) = "white" {}
        _RoofTex ("Roof", 2D) = "gray" {}
    }
    SubShader
    {
        Tags { "Queue"="Geometry" "RenderType"="Opaque" }
        Cull Back
        ZWrite On
        ZTest LEqual
        Pass
        {
            Tags { "LightMode"="ForwardBase" }
            CGPROGRAM
            #pragma multi_compile_fwdbase nolightmap nodirlightmap nodynlightmap novertexlight
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            #include "AutoLight.cginc"
            half4 _EnvTint, _DroneLightColor, _EnvFogColor;
            half _EnvExposure, _EnvNightAmount;
            float4 _EnvFogParams, _DroneLightPos, _DroneLightDir, _DroneLightParams;
            #define GREENERY_ENV_DECLARED
            #include "GreeneryCommon.cginc"
            #include "ArenaLighting.cginc"
            #ifndef ARENA_POST_PROCESS_ACTIVE_DECLARED
            #define ARENA_POST_PROCESS_ACTIVE_DECLARED
            float _ArenaPostProcessActive;
            #endif
            sampler2D _MainTex, _RoofTex;

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                float2 uv : TEXCOORD0;
                float2 style : TEXCOORD1;
                fixed4 color : COLOR;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float3 worldPos : TEXCOORD0;
                float3 normal : TEXCOORD1;
                float4 uv : TEXCOORD2;
                float2 region : TEXCOORD3;
                half4 color : COLOR0;
                SHADOW_COORDS(4)
            };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.normal = UnityObjectToWorldNormal(v.normal);
                o.uv = float4(v.uv, v.style);
                o.region = mul(_GreeneryWorldToRegion, float4(o.worldPos, 1)).xz;
                o.color = v.color;
                TRANSFER_SHADOW(o);
                return o;
            }

            half4 frag(v2f i) : SV_Target
            {
                float2 uv = i.uv.xy;
                float2 dx = ddx(uv), dy = ddy(uv);
                if (GreeneryDither(i.region) >= ArenaFade(i.region)) clip(-1);
                half4 paint;
                float3 n = normalize(i.normal);
                if (i.uv.w < 0.5)
                {
                    float cell = floor(i.uv.z + 0.5) + (uv.y < 1.0 ? 8.0 : 0.0);
                    float2 tile = float2(fmod(cell, 4.0), floor(cell / 4.0));
                    // Choose mip before wrapping and stay half a texel inside both sampled mip levels.
                    float lod = clamp(0.5 * log2(max(1.0, max(dot(dx,dx), dot(dy,dy)) * 65536.0)), 0.0, 8.0);
                    float pad = exp2(ceil(lod)) / 512.0;
                    float2 local = clamp(frac(uv), pad, 1.0 - pad);
                    paint = tex2Dlod(_MainTex, float4((tile + local) * 0.25, 0, lod));
                    paint.rgb *= lerp(0.76h, 1.0h, smoothstep(0.0, 0.24, uv.y));
                }
                else if (i.uv.w < 1.5)
                    paint = tex2Dgrad(_RoofTex, uv, dx, dy);
                else if (i.uv.w >= 4.5 && uv.x > 0.5)
                    paint = half4(0.05, 0.08, 0.11, 1.0);
                else
                {
                    half3 wall = i.color.rgb;
                    if (i.uv.w < 2.5)
                        wall *= 1.0h + 0.06h * saturate(n.y) - 0.23h * saturate(-n.y);
                    else if (i.uv.w < 3.5)
                        wall *= lerp(0.84h, 1.0h, smoothstep(0.0, 0.35, uv.y));
                    else if (i.uv.w < 4.5)
                    {
                        float joint = smoothstep(0.0, 0.06, frac(uv.y * 2.5));
                        wall = half3(0.58, 0.56, 0.52) * lerp(0.88h, 1.0h, joint);
                    }
                    else
                    {
                        float vent = step(0.2, uv.y) * step(uv.y, 0.8) * step(frac(uv.y * 12.0), 0.3);
                        wall = half3(0.54, 0.56, 0.58) * (1.0h - 0.18h * vent);
                    }
                    #ifndef UNITY_COLORSPACE_GAMMA
                        wall = GammaToLinearSpace(wall);
                    #endif
                    paint = half4(wall, 0);
                }
                float3 view = normalize(_WorldSpaceCameraPos - i.worldPos);
                if (_ArenaLightingFlags.x > 0.5)
                {
                    half shadowAtten = UNITY_SHADOW_ATTENUATION(i, i.worldPos);
                    half diffuse = ArenaWrappedLambert(n, _ArenaSunDir.xyz, 0.18h);
                    half3 ambient = 0.28h + 0.55h * ArenaEvalHemisphere(n);
                    half3 lightColor = ambient + _ArenaSunColor.rgb * (diffuse * shadowAtten);
                    half3 lighting = lightColor * _EnvTint.rgb * _EnvExposure
                        + ArenaNightFill(_EnvNightAmount) + ArenaHeadlight(i.worldPos);
                    half roughness = lerp(0.84h, 0.14h, paint.a);
                    half3 color = paint.rgb * i.color.a * lighting;
                    float3 refl = reflect(-view, n);
                    half3 skyRefl = ArenaEvalHemisphere(refl);
                    half fresnel = 0.14h + 0.86h * pow(max(1e-5, 1.0 - saturate(dot(n, view))), 4.0);
                    color = lerp(color, skyRefl * (_EnvTint.rgb * _EnvExposure * 0.72h), paint.a * fresnel * 0.65h);
                    color += ArenaEvalSkyIbl(n, view, roughness) * (0.45h * paint.a);
                    if (paint.a > 0.5 && dot(n, _ArenaSunDir.xyz) > 0.0)
                    {
                        float3 halfDir = normalize(view + _ArenaSunDir.xyz);
                        float glint = pow(max(1e-5, saturate(dot(n, halfDir))), 192.0);
                        color += _ArenaSunColor.rgb * (glint * shadowAtten * _ArenaSunDir.w * paint.a);
                    }
                    color = ArenaApplyAerialPerspective(color, distance(i.worldPos, _WorldSpaceCameraPos),
                        _EnvFogColor.rgb, _EnvFogParams);
                    if (_ArenaPostProcessActive < 0.5)
                        color = ArenaTonemap(color);
                    return half4(color, 1);
                }
                float sky = saturate(reflect(-view, n).y * 0.5 + 0.5);
                float fresnel = pow(max(1e-5, 1.0 - saturate(dot(view, n))), 4.0);
                float day = 1.0 - saturate(_EnvNightAmount);
                half3 albedo = lerp(paint.rgb, _EnvFogColor.rgb, paint.a * day * sky * (0.22 + 0.44 * fresnel));
                float light = 0.68 + 0.13 * n.y + 0.39 * saturate(dot(n, _SunDir.xyz));
                return GreeneryLit(albedo * (i.color.a * lerp(1.0, light, day)), i.worldPos);
            }
            ENDCG
        }

        Pass
        {
            Tags { "LightMode"="ShadowCaster" }
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_shadowcaster
            #include "UnityCG.cginc"
            #include "GreeneryCommon.cginc"

            struct v2f
            {
                V2F_SHADOW_CASTER;
                float2 region : TEXCOORD5;
            };

            v2f vert(appdata_base v)
            {
                v2f o;
                o.region = mul(_GreeneryWorldToRegion, mul(unity_ObjectToWorld, v.vertex)).xz;
                TRANSFER_SHADOW_CASTER_NORMALOFFSET(o)
                return o;
            }

            float4 frag(v2f i) : SV_Target
            {
                if (GreeneryDither(i.region) >= ArenaFade(i.region)) clip(-1);
                SHADOW_CASTER_FRAGMENT(i)
            }
            ENDCG
        }
    }
    Fallback Off
}
