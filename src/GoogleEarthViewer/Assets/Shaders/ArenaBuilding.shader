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
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            half4 _EnvTint, _DroneLightColor, _EnvFogColor;
            half _EnvExposure, _EnvNightAmount;
            float4 _EnvFogParams, _DroneLightPos, _DroneLightDir, _DroneLightParams;
            #define GREENERY_ENV_DECLARED
            #include "GreeneryCommon.cginc"
            sampler2D _MainTex, _RoofTex;

            struct appdata
            {
                float4 position : POSITION;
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
            };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.position);
                o.worldPos = mul(unity_ObjectToWorld, v.position).xyz;
                o.normal = UnityObjectToWorldNormal(v.normal);
                o.uv = float4(v.uv, v.style);
                o.region = v.position.xz;
                o.color = v.color;
                return o;
            }

            half4 frag(v2f i) : SV_Target
            {
                float2 uv = i.uv.xy;
                float2 dx = ddx(uv), dy = ddy(uv);
                if (GreeneryDither(i.region) >= ArenaFade(i.region)) clip(-1);
                half4 paint;
                if (i.uv.w > 1.5)
                {
                    half3 wall = i.color.rgb;
                    if (i.uv.w < 2.5)
                    {
                        wall *= 0.73 + 0.27 * smoothstep(0.0, 0.18, uv.y);
                        wall = lerp(wall, half3(0.32,0.31,0.29), smoothstep(0.80, 0.85, uv.y));
                    }
                    #ifndef UNITY_COLORSPACE_GAMMA
                        wall = GammaToLinearSpace(wall);
                    #endif
                    paint = half4(wall, 0);
                }
                else if (i.uv.w > 0.5) paint = tex2Dgrad(_RoofTex, uv, dx, dy);
                else
                {
                    float cell = floor(i.uv.z + 0.5) + (uv.y < 1.0 ? 6.0 : 0.0);
                    float2 tile = float2(fmod(cell, 4.0), floor(cell / 4.0));
                    // Choose mip before wrapping and stay half a texel inside both sampled mip levels.
                    float lod = clamp(0.5 * log2(max(1.0, max(dot(dx,dx), dot(dy,dy)) * 16384.0)), 0.0, 7.0);
                    float pad = exp2(ceil(lod)) / 256.0;
                    float2 local = clamp(frac(uv), pad, 1.0 - pad);
                    paint = tex2Dlod(_MainTex, float4((tile + local) * 0.25, 0, lod));
                }
                float3 n = normalize(i.normal);
                float3 view = normalize(_WorldSpaceCameraPos - i.worldPos);
                float sky = saturate(reflect(-view, n).y * 0.5 + 0.5);
                float fresnel = pow(1.0 - saturate(dot(view, n)), 4.0);
                float day = 1.0 - saturate(_EnvNightAmount);
                half3 albedo = lerp(paint.rgb, _EnvFogColor.rgb, paint.a * day * sky * (0.22 + 0.44 * fresnel));
                float light = 0.68 + 0.13 * n.y + 0.39 * saturate(dot(n, _SunDir.xyz));
                return GreeneryLit(albedo * (i.color.a * lerp(1.0, light, day)), i.worldPos);
            }
            ENDCG
        }
    }
    Fallback Off
}
