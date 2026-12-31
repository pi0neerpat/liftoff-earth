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
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 region : TEXCOORD0;
                float3 worldPos : TEXCOORD1;
            };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.position);
                o.worldPos = mul(unity_ObjectToWorld, v.position).xyz;
                o.region = v.position.xz;
                return o;
            }

            half3 WorkingColor(float3 rgb)
            {
                rgb /= 255.0;
                #ifndef UNITY_COLORSPACE_GAMMA
                    rgb = GammaToLinearSpace(rgb);
                #endif
                return rgb;
            }

            half4 frag(v2f i) : SV_Target
            {
                if (_GreeneryHeightScale.w < 0.5 || _GreeneryMode < 1.5) clip(-1);
                float d = distance(i.worldPos, _WorldSpaceCameraPos);
                float coverage = 1.0 - smoothstep(450.0, 550.0, d);
                if (GreeneryDither(i.region) >= coverage) clip(-1);

                float2 uv = i.region * _GreeneryGrid.x + 0.5;
                half4 mask = tex2D(_GreeneryMaskTex, GridUV(uv, _GreeneryGrid.y));
                float footprint = max(length(ddx(i.region)), length(ddy(i.region)));
                half broad = GreeneryNoise(i.region / 4.5);
                half detail = lerp(GreeneryNoise(i.region / 0.25), 0.5, smoothstep(0.10, 0.30, footprint));
                half3 humus = WorkingColor(float3(34,39,27));
                half3 moss = WorkingColor(float3(45,61,34));
                half3 woodland = WorkingColor(float3(59,78,41));
                half3 meadow = WorkingColor(float3(74,94,50));
                half3 color = lerp(lerp(humus, woodland, broad), moss, detail * 0.7);
                color = lerp(color, meadow, 0.55 * mask.b);
                if (mask.r > 0.5) color *= 0.92;
                if (GreeneryIsExcluded(GreeneryMaskPoint(uv).g)) color *= 0.65;
                return GreeneryLit(color * lerp(0.65, 1.0, mask.a), i.worldPos);
            }
            ENDCG
        }
    }
    Fallback Off
}
