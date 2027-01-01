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
        _TranslucencyColor ("Translucency Color", Color) = (0.36, 0.52, 0.14, 1)
        _TranslucencyStrength ("Translucency Strength", Range(0,2)) = 0.55
        _IsBark ("Is Bark", Float) = 0
        _IsImpostor ("Is Impostor", Float) = 0
        _AlphaToMask ("Alpha To Mask", Float) = 1
        _Cull ("Cull", Float) = 0
        _WindAmplitude ("Wind Amplitude", Float) = 0.14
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
        half _AlphaToMask;
        float _WindAmplitude;
        float4 _FoliageWindFlags; // wind enabled, translucency enabled, strength, reserved
        half4 _EnvTint, _EnvFogColor, _DroneLightColor;
        half _EnvExposure, _EnvNightAmount;
        float4 _EnvFogParams, _DroneLightPos, _DroneLightDir, _DroneLightParams;
        #include "ArenaLighting.cginc"
        #ifndef ARENA_POST_PROCESS_ACTIVE_DECLARED
        float _ArenaPostProcessActive;
        #endif

        UNITY_INSTANCING_BUFFER_START(ArenaFoliageProps)
            UNITY_DEFINE_INSTANCED_PROP(float4, _PlantTint) // value, far fade, reserved, signed coverage
            UNITY_DEFINE_INSTANCED_PROP(float4, _InstanceParams) // phase, roughness bias, wind scale, hue radians
        UNITY_INSTANCING_BUFFER_END(ArenaFoliageProps)

        float3 LeafFlutter(appdata_full v, float phase, float4 instanceParams)
        {
            float flutter = v.color.g * sin(phase * 5.3 + dot(v.vertex.xyz, float3(1.7, 2.3, 1.3)));
            float3 offset = float3(0.024, 0.018, -0.020) * flutter * (_FoliageWindFlags.z * clamp(instanceParams.z, 0.7, 1.25));
            return offset * min(1.0, 0.04 * rsqrt(max(dot(offset, offset), 1e-8)));
        }

        float3 ApplyWind(inout appdata_full v, float4 instanceParams)
        {
            float3 world = mul(unity_ObjectToWorld, v.vertex).xyz;
            if (_FoliageWindFlags.x > 0.5)
            {
                float2 rootXZ = float2(unity_ObjectToWorld._m03, unity_ObjectToWorld._m23);
                float phase = dot(rootXZ, float2(0.08, 0.05)) + instanceParams.x + _Time.y * 1.15;
                float bend = v.color.r * _WindAmplitude * (0.65 * sin(phase) + 0.35 * sin(phase * 1.73));
                world += float3(0.88, 0, 0.47) * bend * (_FoliageWindFlags.z * instanceParams.z);
                if (_IsBark <= 0.5 && _IsImpostor <= 0.5)
                    world += LeafFlutter(v, phase, instanceParams);
                v.vertex = mul(unity_WorldToObject, float4(world, 1));
            }
            return world;
        }

        void ClipCoverage(float2 screenPos, float coverage)
        {
            float dither = clamp(frac(52.9829189 * frac(dot(floor(screenPos), float2(0.06711056, 0.00583715)))), 0.001, 0.999);
            if (abs(coverage) < 1e-4) clip(-1);
            else if (coverage > 0.0)
            {
                if (coverage < 0.999) clip(coverage - dither);
            }
            else clip(dither - (1.0 + coverage));
        }
        ENDCG

        Pass
        {
            Tags { "LightMode"="ForwardBase" }
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fwdbase nolightmap nodirlightmap nodynlightmap novertexlight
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
                float4 frame1 : TEXCOORD7;
                float4 frame2 : TEXCOORD8;
                float3 weights : TEXCOORD9;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            float3 HemiOctDecode(float2 uv)
            {
                float a = uv.x * 2 - 1, b = uv.y * 2 - 1;
                float tx = 0.5 * (a + b), tz = 0.5 * (a - b);
                float ty = max(0, 1 - abs(tx) - abs(tz));
                return normalize(float3(tx, ty, tz));
            }

            float4 ProjectFrame(float2 cell, float3 pPlane)
            {
                float3 dir = HemiOctDecode(cell / 7.0);
                float3 refUp = dir.y < 0.999 ? float3(0,1,0) : float3(0,0,-1);
                float3 right = normalize(cross(refUp, dir));
                float3 up = cross(dir, right);
                return float4(float2(dot(pPlane, right), dot(pPlane, up)) * 0.5 + 0.5, cell);
            }

            v2f vert(appdata_full v)
            {
                UNITY_SETUP_INSTANCE_ID(v);
                v2f o;
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                UNITY_TRANSFER_INSTANCE_ID(v, o);
                float4 params4 = UNITY_ACCESS_INSTANCED_PROP(ArenaFoliageProps, _InstanceParams);
                if (_IsImpostor > 0.5)
                {
                    float3 C = v.normal;
                    float R_pad = v.tangent.w;
                    float2 cornerSign = v.texcoord.xy * 2.0 - 1.0;
                    float3 camPosOS = mul(unity_WorldToObject, float4(_WorldSpaceCameraPos, 1.0)).xyz;
                    float3 viewVec = camPosOS - C;
                    if (dot(viewVec, viewVec) < 1e-8) viewVec = float3(0,1,0);
                    float3 viewDirOS = viewVec * rsqrt(max(dot(viewVec, viewVec), 1e-8));
                    float3 refUp = abs(viewDirOS.y) < 0.999 ? float3(0,1,0) : float3(0,0,-1);
                    float3 rightCam = normalize(cross(refUp, viewDirOS));
                    float3 upCam = cross(viewDirOS, rightCam);
                    float3 pPlane = rightCam * cornerSign.x + upCam * cornerSign.y;
                    float3 posOS = C + pPlane * R_pad;
                    v.vertex = float4(posOS, 1);
                    float3 hemiDir = float3(viewDirOS.x, max(0.0, viewDirOS.y), viewDirOS.z);
                    hemiDir = dot(hemiDir, hemiDir) < 1e-8 ? float3(0,1,0) : normalize(hemiDir);
                    float3 d = hemiDir / (abs(hemiDir.x) + abs(hemiDir.y) + abs(hemiDir.z));
                    float2 octUV = saturate(float2(d.x + d.z, d.x - d.z) * 0.5 + 0.5);
                    float2 grid = octUV * 7.0;
                    float2 cell = min(floor(grid), 6.0);
                    float2 f = frac(grid);
                    float2 c0 = cell;
                    float2 c1 = cell + (f.x > f.y ? float2(1,0) : float2(0,1));
                    float2 c2 = cell + float2(1,1);
                    o.uv = ProjectFrame(c0, pPlane);
                    o.frame1 = ProjectFrame(c1, pPlane);
                    o.frame2 = ProjectFrame(c2, pPlane);
                    o.weights = float3(1.0 - max(f.x, f.y), abs(f.x - f.y), min(f.x, f.y));
                }
                else
                {
                    o.uv = float4(TRANSFORM_TEX(v.texcoord, _MainTex), TRANSFORM_TEX(v.texcoord, _BumpMap));
                    o.normal = UnityObjectToWorldNormal(v.normal);
                    float3 t = mul((float3x3)unity_ObjectToWorld, v.tangent.xyz);
                    t -= o.normal * dot(t, o.normal);
                    if (dot(t,t) < 1e-8)
                        t = cross(abs(o.normal.y) < 0.99 ? float3(0,1,0) : float3(1,0,0), o.normal);
                    o.tangent = half4(normalize(t), (v.tangent.w < 0 ? -1 : 1) * unity_WorldTransformParams.w);
                }
                o.world = ApplyWind(v, params4);
                o.pos = UnityObjectToClipPos(v.vertex);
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

            half4 ReadFrame(float4 frame, out float3 nObj)
            {
                float2 uv = frame.xy;
                float inB = step(0, uv.x) * step(uv.x, 1) * step(0, uv.y) * step(uv.y, 1);
                float2 atlasUV = (frame.zw + clamp(uv, 0.5 / 128.0, 127.5 / 128.0)) * 0.125;
                float2 dx = ddx(uv) * 0.125, dy = ddy(uv) * 0.125;
                half4 rgba = tex2Dgrad(_MainTex, atlasUV, dx, dy);
                rgba.a *= inB;
                nObj = tex2Dgrad(_BumpMap, atlasUV, dx, dy).rgb * 2.0 - 1.0;
                return rgba;
            }

            half4 frag(v2f i, float facing : VFACE) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                half4 texSample;
                float3 n, baseNormal;
                if (_IsImpostor > 0.5)
                {
                    float3 n0, n1, n2;
                    half4 s0 = ReadFrame(i.uv, n0);
                    half4 s1 = ReadFrame(i.frame1, n1);
                    half4 s2 = ReadFrame(i.frame2, n2);
                    float3 weights = float3(s0.a, s1.a, s2.a) * i.weights;
                    float a = weights.x + weights.y + weights.z;
                    float3 rgb = (s0.rgb * weights.x + s1.rgb * weights.y + s2.rgb * weights.z) / max(a, 1e-4);
                    texSample = half4(rgb, a);
                    float3 nObj = n0 * weights.x + n1 * weights.y + n2 * weights.z;
                    nObj = dot(nObj, nObj) < 1e-8 ? float3(0,1,0) : normalize(nObj);
                    n = normalize(UnityObjectToWorldNormal(nObj));
                    baseNormal = n;
                }
                else
                {
                    texSample = tex2D(_MainTex, i.uv.xy);
                    float3 map = UnpackNormal(tex2D(_BumpMap, i.uv.zw));
                    map.xy *= _BumpScale;
                    if (facing < 0) map.xy = -map.xy;
                    map.z = sqrt(saturate(1 - dot(map.xy, map.xy)));
                    baseNormal = normalize(i.normal);
                    float3 tangent = normalize(i.tangent.xyz);
                    float3 bitangent = cross(baseNormal, tangent) * i.tangent.w;
                    n = normalize(tangent * map.x + bitangent * map.y + baseNormal * map.z);
                }
                half outAlpha = (_IsBark > 0.5 || _AlphaToMask < 0.5) ? 1.0h : saturate((texSample.a - _Cutoff) / max(fwidth(texSample.a), 0.08) + 0.5);
                clip(texSample.a - _Cutoff);
                ClipCoverage(i.pos.xy, i.tint.a);
                if (i.tint.a < 0.0 && i.tint.g < 0.999) ClipCoverage(i.pos.xy, i.tint.g);

                float3 albedo = ToLinear(texSample.rgb) * ToLinear(_Color.rgb) * ToLinear(i.tint.rrr);
                float3 axis = normalize(float3(0.2126, 0.7152, 0.0722));
                float s, c;
                sincos(i.surface.w, s, c);
                albedo = max(0, albedo * c + cross(axis, albedo) * s + axis * dot(axis, albedo) * (1 - c));

                float ao = _IsImpostor > 0.5 ? 1.0 : i.surface.y;
                float shadowAtten = SHADOW_ATTENUATION(i);
                float3 sunDir = _ArenaSunDir.xyz;
                float day = saturate(1 - _EnvNightAmount);
                float3 viewDir = normalize(UnityWorldSpaceViewDir(i.world));
                float roughness = clamp(_Roughness + i.surface.z, 0.05, 1.0);
                float wrap = _IsBark > 0.5 ? 0 : 0.18;
                float diffuse = ArenaWrappedLambert(n, sunDir, wrap);
                float specular = LeafSpecular(n, sunDir, viewDir, roughness)
                    * (_IsBark > 0.5 ? 0.05 : 0.10);
                float3 direct = (albedo * diffuse * lerp(0.55, 1.0, ao) + specular) * shadowAtten;
                if (_FoliageWindFlags.y > 0.5 && _IsBark <= 0.5)
                    direct += i.surface.x * lerp(0.25, 1.0, shadowAtten) * pow(max(1e-5, saturate(dot(viewDir, -sunDir))), 3.0)
                            * ToLinear(_TranslucencyColor.rgb) * _TranslucencyStrength * day;

                float3 sky = ArenaEvalSkyIbl(n, viewDir, max(roughness, 0.86))
                    * (_IsBark > 0.5 ? 0.04 : 0.08)
                    * lerp(half3(1,1,1), saturate(albedo * 4.0), _IsBark > 0.5 ? 0.0 : 0.45);
                float3 ambient = albedo * ArenaEvalHemisphere(n) * ao;
                if (_IsBark > 0.5)
                {
                    float3 barkDeltaN = n - baseNormal;
                    float3 horizSun = float3(sunDir.x, 0.0, sunDir.z);
                    horizSun *= rsqrt(max(dot(horizSun, horizSun), 1e-6));
                    float3 horizCross = float3(-horizSun.z, 0.0, horizSun.x);
                    float3 barkFillDir = normalize(horizSun * 0.55 + horizCross * 0.72 + float3(0.0, 0.28, 0.0));
                    float barkHorizContrast = dot(barkDeltaN, barkFillDir);
                    float barkViewContrast = dot(barkDeltaN, viewDir);
                    float barkSlopeAo = lerp(0.76, 1.08, saturate(dot(n, baseNormal)));
                    float barkLumaAo = lerp(0.70, 1.16, smoothstep(0.10h, 0.36h,
                        dot(texSample.rgb, half3(0.2126h, 0.7152h, 0.0722h))));
                    ambient *= clamp((1.0 + 0.55 * barkHorizContrast + 0.28 * barkViewContrast)
                        * barkSlopeAo * barkLumaAo, 0.55, 1.45);
                    ambient += pow(max(1e-5, 1.0 - saturate(dot(n, viewDir))), 3.0)
                        * (0.55 + 0.45 * saturate(dot(n, barkFillDir) * 0.5 + 0.5))
                        * _ArenaHorizonColor.rgb * albedo * (0.38 * ao * barkLumaAo);
                }
                ambient += sky * ao;
                float3 color = (ambient + direct * _ArenaSunColor.rgb) * _EnvTint.rgb * _EnvExposure
                    + albedo * (ArenaNightFill(_EnvNightAmount) + ArenaHeadlight(i.world));
                color = ArenaApplyAerialPerspective(color, distance(_WorldSpaceCameraPos, i.world),
                    _EnvFogColor.rgb, _EnvFogParams);
                half3 finalColor = _ArenaPostProcessActive < 0.5 ? ArenaTonemap(color) : color;
                return half4(finalColor, outAlpha);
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
            };

            shadowV2f vertShadow(appdata_full v)
            {
                UNITY_SETUP_INSTANCE_ID(v);
                shadowV2f o;
                ApplyWind(v, UNITY_ACCESS_INSTANCED_PROP(ArenaFoliageProps, _InstanceParams));
                o.uv = TRANSFORM_TEX(v.texcoord, _MainTex);
                TRANSFER_SHADOW_CASTER_NORMALOFFSET(o)
                return o;
            }

            float4 fragShadow(shadowV2f i) : SV_Target
            {
                if (_IsBark <= 0.5) clip(tex2D(_MainTex, i.uv).a - _Cutoff);
                SHADOW_CASTER_FRAGMENT(i)
            }
            ENDCG
        }
    }
    Fallback Off
}
