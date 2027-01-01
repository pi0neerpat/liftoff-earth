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
        Tags { "Queue"="Geometry" "RenderType"="Opaque" }
        Cull Back
        ZWrite On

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

            sampler2D _baseColorTexture;
            float4 _baseColorTexture_ST, _baseColorTextureRotation;
            float _baseColorTextureCoordinateIndex;
            half4 _baseColorFactor;
            half4 _EnvTint, _DroneLightColor;
            half4 _EnvFogColor;
            float4 _EnvFogParams;
            half _EnvExposure, _EnvNightAmount;
            float4 _DroneLightPos, _DroneLightDir, _DroneLightParams;

            #define GREENERY_ENV_DECLARED
            #include "GreeneryCommon.cginc"
            #include "ArenaLighting.cginc"
            #ifndef ARENA_POST_PROCESS_ACTIVE_DECLARED
            #define ARENA_POST_PROCESS_ACTIVE_DECLARED
            float _ArenaPostProcessActive;
            #endif

            struct appdata
            {
                float4 vertex : POSITION;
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
                SHADOW_COORDS(2)
            };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
                int index = (int)_baseColorTextureCoordinateIndex;
                float2 uv = index == 1 ? v.uv1 : index == 2 ? v.uv2 : index == 3 ? v.uv3 : v.uv0;
                uv *= _baseColorTexture_ST.xy;
                // Cesium stores rotation as sine, cosine and adds the offset after rotating.
                float sine = _baseColorTextureRotation.x;
                float cosine = _baseColorTextureRotation.y;
                o.uv = float2(cosine * uv.x + sine * uv.y, cosine * uv.y - sine * uv.x)
                    + _baseColorTexture_ST.zw;
                TRANSFER_SHADOW(o);
                return o;
            }

            half4 frag(v2f i) : SV_Target
            {
                half4 albedo = tex2D(_baseColorTexture, i.uv) * _baseColorFactor;
                float3 nc = cross(ddx(i.worldPos), ddy(i.worldPos));
                float3 worldN = dot(nc, nc) > 1e-20 ? normalize(nc) : float3(0,1,0);
                GreeneryClip(i.worldPos, albedo.rgb, worldN);
                half3 lighting = _EnvTint.rgb * _EnvExposure + ArenaNightFill(_EnvNightAmount);
                half3 sheen = 0;
                bool filmic = _ArenaLightingFlags.x > 0.5;
                bool polish = _ArenaLightingFlags.z > 0.5 && _GreeneryMode >= 4.5 && _GreeneryHeightScale.w > 0.5;
                if (filmic || polish)
                {
                    float3 viewDir = normalize(_WorldSpaceCameraPos - i.worldPos);
                    float3 N = worldN;
                    if (dot(N, viewDir) < 0) N = -N;
                    half facing = ArenaWrappedLambert(N, _ArenaSunDir.xyz, 0.22h);
                    if (filmic)
                    {
                        half shadowAtten = UNITY_SHADOW_ATTENUATION(i, i.worldPos);
                        half3 sun = _ArenaSunColor.rgb * facing * lerp(0.72h, 1.0h, shadowAtten);
                        // The tile already contains baked daylight.
                        lighting *= 0.84h + 0.18h * ArenaEvalHemisphere(N) + 0.24h * sun;
                    }
                    float camDist = distance(i.worldPos, _WorldSpaceCameraPos);
                    if (camDist <= 650.0)
                    {
                        if (_GreeneryHeightScale.w > 0.5)
                        {
                            float3 q = mul(_GreeneryWorldToRegion, float4(i.worldPos, 1.0)).xyz;
                            float2 uv = q.xz * _GreeneryGrid.x + 0.5;
                            if (all(uv >= 0.0) && all(uv <= 1.0))
                            {
                                half weight = ArenaFade(q.xz);
                                if (weight > 0.0h)
                                {
                                    if (filmic && _ArenaLightingFlags.y > 0.5)
                                        sheen = ArenaEvalSkyIbl(N, viewDir, 0.72) * (0.14h * weight);
                                    if (polish)
                                    {
                                        float dem = tex2D(_GreeneryHeightTex, GridUV(uv, _GreeneryGrid.z)).r;
                                        float dh = q.y - (_GreeneryHeightScale.x + dem * _GreeneryHeightScale.y + _GreeneryHeightScale.z);
                                        half luma = dot(albedo.rgb, half3(0.2126h, 0.7152h, 0.0722h));
                                        half3 lifted = albedo.rgb + 0.018h * (1.0h - smoothstep(0.0h, 0.24h, luma));
                                        lifted *= 1.0h - 0.09h * smoothstep(0.55h, 1.0h, luma);
                                        half3 tint = lerp(_ArenaSkyColor.rgb, _ArenaSunColor.rgb, facing);
                                        lifted *= lerp(1.0h, tint, 0.08h);
                                        if (dh >= -0.5 && dh <= 1.2)
                                            lifted *= lerp(0.64h, 1.0h, smoothstep(0.0, 1.2, dh));
                                        albedo.rgb = lerp(albedo.rgb, lifted, weight);
                                    }
                                }
                            }
                        }
                        else if (filmic && _ArenaLightingFlags.y > 0.5)
                            sheen = ArenaEvalSkyIbl(N, viewDir, 0.72) * 0.14h;
                    }
                }
                lighting += ArenaHeadlight(i.worldPos);
                half4 color = half4(albedo.rgb * lighting + sheen, 1);
                color.rgb = ArenaApplyAerialPerspective(color.rgb, length(i.worldPos - _WorldSpaceCameraPos),
                    _EnvFogColor.rgb, _EnvFogParams);
                if (_ArenaPostProcessActive < 0.5)
                    color.rgb = ArenaTonemap(color.rgb);
                return color;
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

            sampler2D _baseColorTexture;
            float4 _baseColorTexture_ST, _baseColorTextureRotation;
            float _baseColorTextureCoordinateIndex;
            half4 _baseColorFactor;

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                float2 uv0 : TEXCOORD0;
                float2 uv1 : TEXCOORD1;
                float2 uv2 : TEXCOORD2;
                float2 uv3 : TEXCOORD3;
            };

            struct v2f_shadow
            {
                V2F_SHADOW_CASTER;
                float2 uv : TEXCOORD5;
                float3 worldPos : TEXCOORD6;
            };

            v2f_shadow vert(appdata v)
            {
                v2f_shadow o;
                o.worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
                int index = (int)_baseColorTextureCoordinateIndex;
                float2 uv = index == 1 ? v.uv1 : index == 2 ? v.uv2 : index == 3 ? v.uv3 : v.uv0;
                uv *= _baseColorTexture_ST.xy;
                // Cesium stores rotation as sine, cosine and adds the offset after rotating.
                float sine = _baseColorTextureRotation.x;
                float cosine = _baseColorTextureRotation.y;
                o.uv = float2(cosine * uv.x + sine * uv.y, cosine * uv.y - sine * uv.x)
                    + _baseColorTexture_ST.zw;
                TRANSFER_SHADOW_CASTER_NORMALOFFSET(o)
                return o;
            }

            float4 frag(v2f_shadow i) : SV_Target
            {
                float3 wp = i.worldPos;
                float3 nc = cross(ddx(wp), ddy(wp));
                float3 worldN = dot(nc, nc) > 1e-20 ? normalize(nc) : float3(0, 1, 0);
                if (_GreeneryHeightScale.w >= 0.5 && _GreeneryMode >= 1.5)
                {
                    bool inRange;
                    if (_GreeneryMode >= 3.5)
                    {
                        float3 q = mul(_GreeneryWorldToRegion, float4(wp, 1.0)).xyz;
                        float2 uv = q.xz * _GreeneryGrid.x + 0.5;
                        inRange = all(uv >= 0.0) && all(uv <= 1.0);
                    }
                    else
                        inRange = distance(wp, _WorldSpaceCameraPos) < 550.0;

                    if (inRange)
                    {
                        half4 albedo = tex2Dlod(_baseColorTexture, float4(i.uv, 0, 0)) * _baseColorFactor;
                        GreeneryClip(wp, albedo.rgb, worldN);
                    }
                }
                SHADOW_CASTER_FRAGMENT(i)
            }
            ENDCG
        }
    }
    Fallback Off
}
