Shader "Liftoff/GreeneryPlant"
{
    Properties
    {
        _MainTex ("Sprig", 2D) = "white" {}
        _Cutoff ("Cutoff", Float) = 0
        _PlantTint ("Plant tint", Color) = (1,1,1,1)
    }
    SubShader
    {
        Tags { "Queue"="AlphaTest" "RenderType"="TransparentCutout" }
        Cull Off
        ZWrite On
        ZTest LEqual
        Pass
        {
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"
            #include "GreeneryCommon.cginc"

            sampler2D _MainTex;
            half _Cutoff;
            UNITY_INSTANCING_BUFFER_START(GreeneryProps)
                UNITY_DEFINE_INSTANCED_PROP(float4, _PlantTint)
            UNITY_INSTANCING_BUFFER_END(GreeneryProps)

            struct appdata
            {
                float4 position : POSITION;
                float3 normal : NORMAL;
                fixed4 color : COLOR;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 worldPos : TEXCOORD1;
                float3 worldNormal : TEXCOORD2;
                half4 color : COLOR0;
                float coverage : TEXCOORD3;
            };

            v2f vert(appdata v)
            {
                UNITY_SETUP_INSTANCE_ID(v);
                float4 tint = UNITY_ACCESS_INSTANCED_PROP(GreeneryProps, _PlantTint);
                v2f o;
                o.pos = UnityObjectToClipPos(v.position);
                o.uv = v.uv;
                o.worldPos = mul(unity_ObjectToWorld, v.position).xyz;
                o.worldNormal = UnityObjectToWorldNormal(v.normal);
                o.coverage = tint.w;
                o.color = half4(v.color.rgb * tint.rgb, v.color.a);
                return o;
            }

            half4 frag(v2f i) : SV_Target
            {
                half4 sampleColor = tex2D(_MainTex, i.uv);
                clip(sampleColor.a - _Cutoff);
                if (i.coverage < 1.0)
                {
                    float2 p = mul(_GreeneryWorldToRegion, float4(i.worldPos, 1.0)).xz;
                    if (GreeneryDither(p) >= i.coverage) clip(-1);
                }
                half directional = lerp(0.72h, 1.08h, saturate(dot(normalize(i.worldNormal), _SunDir.xyz)));
                directional = lerp(directional, 1.0h, saturate(_EnvNightAmount));
                return GreeneryLit(sampleColor.rgb * i.color.rgb * (i.color.a * directional), i.worldPos);
            }
            ENDCG
        }
    }
    Fallback Off
}
