Shader "Liftoff/GreeneryPatch"
{
    SubShader
    {
        Tags { "Queue"="Geometry+1" "RenderType"="Opaque" }
        ZWrite On
        ZTest LEqual
        Cull Off
        Pass
        {
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            #include "GreeneryCommon.cginc"

            struct appdata
            {
                float4 position : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 worldPos : TEXCOORD1;
            };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.position);
                o.worldPos = mul(unity_ObjectToWorld, v.position).xyz;
                o.uv = v.uv;
                return o;
            }

            half4 frag(v2f i) : SV_Target
            {
                half4 mask = tex2D(_GreeneryMaskTex, i.uv);
                half variation = GreeneryVariation(i.uv);
                float2 park = (i.uv - 0.5) * 224.0;
                half pit = smoothstep(0.025h, 0.28h, 1.0h - mask.a) * smoothstep(0.05h, 0.30h, mask.r);
                half mulch = smoothstep(0.15h, 0.40h, mask.g);
                half3 color = lerp(GreeneryGravel(park), half3(0.28h, 0.23h, 0.17h) * variation, pit);
                color = lerp(color, half3(0.22h, 0.17h, 0.12h) * variation, mulch);
                color = lerp(color, half3(0.25h, 0.34h, 0.13h) * variation, mask.b);
                return GreeneryLit(color * mask.a, i.worldPos);
            }
            ENDCG
        }
    }
    Fallback Off
}
