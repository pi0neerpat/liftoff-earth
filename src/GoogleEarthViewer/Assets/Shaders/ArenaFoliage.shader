Shader "Liftoff/ArenaFoliage"
{
    Properties
    {
        _MainTex ("Albedo (RGBA)", 2D) = "white" {}
        _BumpMap ("Normal Map", 2D) = "bump" {}
        _BumpScale ("Normal Scale", Range(0,2)) = 1.0
        _Color ("Base Tint", Color) = (1,1,1,1)
        _Cutoff ("Alpha Cutoff", Range(0,1)) = 0.40
        _Roughness ("Roughness", Range(0.05,1)) = 0.72
        _TranslucencyColor ("Translucency Color", Color) = (0.58, 0.78, 0.24, 1)
        _TranslucencyStrength ("Translucency Strength", Range(0,2)) = 0.65
        _IsBark ("Is Bark", Float) = 0
        _IsImpostor ("Is Impostor", Float) = 0
        _AlphaToMask ("Alpha To Mask", Float) = 1
        _Cull ("Cull", Float) = 0
        _WindAmplitude ("Wind Amplitude", Float) = 0.22
        [HideInInspector] _PlantTint ("Plant Tint", Vector) = (1,1,1,1)
        [HideInInspector] _InstanceParams ("Instance Params", Vector) = (0,0,1,0)
    }

    SubShader
    {
        Tags { "Queue"="AlphaTest" "RenderType"="TransparentCutout" "IgnoreProjector"="True" }
        Cull [_Cull]
        AlphaToMask [_AlphaToMask]
        ZWrite On
        ZTest LEqual

        CGINCLUDE
        #include "UnityCG.cginc"
        #include "Lighting.cginc"
        #include "AutoLight.cginc"

        sampler2D _MainTex, _BumpMap;
        float4 _MainTex_ST, _BumpMap_ST;
        half4 _Color, _TranslucencyColor;
        half _BumpScale, _Cutoff, _Roughness, _TranslucencyStrength, _IsBark, _IsImpostor;
        float _WindAmplitude;
        float4 _FoliageWindFlags; // wind enabled, translucency enabled, strength, reserved
        half4 _EnvTint, _EnvFogColor, _DroneLightColor;
        half _EnvExposure, _EnvNightAmount;
        float4 _EnvFogParams, _DroneLightPos, _DroneLightDir, _DroneLightParams;
        #include "ArenaLighting.cginc"

        UNITY_INSTANCING_BUFFER_START(ArenaFoliageProps)
            UNITY_DEFINE_INSTANCED_PROP(float4, _PlantTint) // RGB tint, fade coverage
            UNITY_DEFINE_INSTANCED_PROP(float4, _InstanceParams) // phase, roughness bias, wind scale, hue radians
        UNITY_INSTANCING_BUFFER_END(ArenaFoliageProps)

        float3 ApplyWind(inout appdata_full v, float4 instanceParams)
        {
            float3 world = mul(unity_ObjectToWorld, v.vertex).xyz;
            if (_FoliageWindFlags.x > 0.5)
            {
                float phase = dot(world.xz, float2(0.31, 0.17)) + instanceParams.x + _Time.y * 1.35;
                float bend = v.color.r * (0.65 * sin(phase) + 0.35 * sin(phase * 1.73));
                float flutter = v.color.r * v.color.g * sin(phase * 5.7 + world.y * 3.1);
                world += (float3(0.88, 0, 0.47) * bend + float3(0.04, 0.08, -0.09) * flutter)
                       * (_WindAmplitude * _FoliageWindFlags.z * instanceParams.z);
                v.vertex = mul(unity_WorldToObject, float4(world, 1));
            }
            return world;
        }

        void ClipCoverage(float3 world, float coverage)
        {
            if (coverage < 1.0)
            {
                float3 p = frac(floor(world * 64.0) * float3(0.1031, 0.1030, 0.0973));
                p += dot(p, p.yzx + 33.33);
                clip(coverage - max(0.00001, frac((p.x + p.y) * p.z)));
            }
        }
        ENDCG

        Pass
        {
            Tags { "LightMode"="ForwardBase" }
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fwdbase
            #pragma multi_compile_instancing

            struct v2f
            {
                float4 pos : SV_POSITION;
                float4 uv : TEXCOORD0;
                float3 world : TEXCOORD1;
                half3 normal : TEXCOORD2;
                half4 tangent : TEXCOORD3;
                float4 tint : TEXCOORD4;
                half4 surface : TEXCOORD5;
                SHADOW_COORDS(6)
            };

            v2f vert(appdata_full v)
            {
                UNITY_SETUP_INSTANCE_ID(v);
                v2f o;
                float4 params4 = UNITY_ACCESS_INSTANCED_PROP(ArenaFoliageProps, _InstanceParams);
                o.world = ApplyWind(v, params4);
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = float4(TRANSFORM_TEX(v.texcoord, _MainTex), TRANSFORM_TEX(v.texcoord, _BumpMap));
                o.normal = UnityObjectToWorldNormal(v.normal);
                float3 t = mul((float3x3)unity_ObjectToWorld, v.tangent.xyz);
                t -= o.normal * dot(t, o.normal);
                if (dot(t,t) < 1e-8)
                    t = cross(abs(o.normal.y) < 0.99 ? float3(0,1,0) : float3(1,0,0), o.normal);
                o.tangent = half4(normalize(t), (v.tangent.w < 0 ? -1 : 1) * unity_WorldTransformParams.w);
                o.tint = UNITY_ACCESS_INSTANCED_PROP(ArenaFoliageProps, _PlantTint);
                o.surface = half4(v.color.ba, params4.yw);
                TRANSFER_SHADOW(o);
                return o;
            }

            float3 ToLinear(float3 rgb)
            {
                #ifdef UNITY_COLORSPACE_GAMMA
                    return GammaToLinearSpace(rgb);
                #else
                    return rgb;
                #endif
            }

            float LeafSpecular(float3 n, float3 l, float3 v, float roughness)
            {
                float3 h = (l + v) * rsqrt(max(dot(l + v, l + v), 1e-6));
                float nl = saturate(dot(n,l)), nv = saturate(dot(n,v)), nh = saturate(dot(n,h));
                float a2 = pow(max(1e-5, roughness), 4.0);
                float d = (1 - nh * nh) + nh * nh * a2;
                float ggx = a2 / (UNITY_PI * d * d);
                float k = (roughness + 1) * (roughness + 1) * 0.125;
                float visibility = 0.25 / (lerp(k, 1.0, nl) * lerp(k, 1.0, nv));
                float fresnel = 0.04 + 0.96 * pow(max(1e-5, 1 - saturate(dot(v,h))), 5.0);
                return min(0.35, ggx * visibility * fresnel * nl);
            }

            half4 frag(v2f i, float facing : VFACE) : SV_Target
            {
                half4 texSample = tex2D(_MainTex, i.uv.xy);
                half outAlpha = _IsBark > 0.5 ? 1.0h : saturate((texSample.a - _Cutoff) / max(fwidth(texSample.a), 0.08) + 0.5);
                clip(texSample.a - _Cutoff);
                ClipCoverage(i.world, i.tint.a);
                float3 map = UnpackNormal(tex2D(_BumpMap, i.uv.zw));
                map.xy *= _BumpScale;
                map.z = sqrt(saturate(1 - dot(map.xy, map.xy)));
                float3 normal = normalize(i.normal);
                float3 tangent = normalize(i.tangent.xyz);
                float3 bitangent = cross(normal, tangent) * i.tangent.w;
                float3 n = normalize(tangent * map.x + bitangent * map.y + normal * map.z);
                if (facing < 0) n = -n;

                float3 albedo = ToLinear(texSample.rgb) * ToLinear(_Color.rgb) * ToLinear(i.tint.rgb);
                float3 axis = normalize(float3(0.2126, 0.7152, 0.0722));
                float s, c;
                sincos(i.surface.w, s, c);
                albedo = max(0, albedo * c + cross(axis, albedo) * s + axis * dot(axis, albedo) * (1 - c));

                if (_IsBark <= 0.5) albedo *= float3(1.08, 1.24, 0.96);
                float3 sunDir = _ArenaSunDir.xyz;
                float day = saturate(1 - _EnvNightAmount);
                float3 viewDir = normalize(UnityWorldSpaceViewDir(i.world));
                float roughness = clamp(_Roughness + i.surface.z, 0.05, 1.0);
                float wrap = _IsBark > 0.5 ? 0 : 0.18;
                float diffuse = ArenaWrappedLambert(n, sunDir, wrap);
                float3 direct = albedo * diffuse + LeafSpecular(n, sunDir, viewDir, roughness)
                    * (_IsBark > 0.5 ? 0.05 : 0.10);
                if (_FoliageWindFlags.y > 0.5 && _IsBark <= 0.5)
                    direct += i.surface.x * pow(max(1e-5, saturate(dot(viewDir, -sunDir))), 3.0)
                            * ToLinear(_TranslucencyColor.rgb) * _TranslucencyStrength * day;

                float3 sky = ArenaEvalSkyIbl(n, viewDir, max(roughness, 0.86))
                    * (_IsBark > 0.5 ? 0.04 : 0.08)
                    * lerp(half3(1,1,1), saturate(albedo * 4.0), _IsBark > 0.5 ? 0.0 : 0.45);
                float3 ambient = (albedo * ArenaEvalHemisphere(n) + sky) * i.surface.y;
                float3 color = (ambient + direct * _ArenaSunColor.rgb * SHADOW_ATTENUATION(i)) * _EnvTint.rgb * _EnvExposure
                    + albedo * (ArenaNightFill(_EnvNightAmount) + ArenaHeadlight(i.world));
                color = ArenaApplyAerialPerspective(color, distance(_WorldSpaceCameraPos, i.world),
                    _EnvFogColor.rgb, _EnvFogParams);
                return half4(ArenaTonemap(color), outAlpha);
            }
            ENDCG
        }

        Pass
        {
            Tags { "LightMode"="ShadowCaster" }
            AlphaToMask Off
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vertShadow
            #pragma fragment fragShadow
            #pragma multi_compile_shadowcaster
            #pragma multi_compile_instancing

            struct shadowV2f
            {
                V2F_SHADOW_CASTER;
                float2 uv : TEXCOORD1;
                float3 world : TEXCOORD2;
                float coverage : TEXCOORD3;
            };

            shadowV2f vertShadow(appdata_full v)
            {
                UNITY_SETUP_INSTANCE_ID(v);
                shadowV2f o;
                o.world = ApplyWind(v, UNITY_ACCESS_INSTANCED_PROP(ArenaFoliageProps, _InstanceParams));
                o.uv = TRANSFORM_TEX(v.texcoord, _MainTex);
                o.coverage = UNITY_ACCESS_INSTANCED_PROP(ArenaFoliageProps, _PlantTint).a;
                TRANSFER_SHADOW_CASTER_NORMALOFFSET(o)
                return o;
            }

            float4 fragShadow(shadowV2f i) : SV_Target
            {
                if (_IsBark <= 0.5) clip(tex2D(_MainTex, i.uv).a - _Cutoff);
                ClipCoverage(i.world, i.coverage);
                SHADOW_CASTER_FRAGMENT(i)
            }
            ENDCG
        }
    }
    Fallback Off
}
