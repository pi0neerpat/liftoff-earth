Shader "Liftoff/AtmosphereRim"
{
    Properties { _Color ("Rim", Color) = (0.12, 0.48, 1, 1) }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" }
        Blend SrcAlpha One
        ZWrite Off
        Cull Back
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            fixed4 _Color;
            struct appdata { float4 position : POSITION; float3 normal : NORMAL; };
            struct v2f { float4 pos : SV_POSITION; float3 normal : TEXCOORD0; float3 view : TEXCOORD1; };
            v2f vert(appdata v) { v2f o; o.pos = UnityObjectToClipPos(v.position); o.normal = UnityObjectToWorldNormal(v.normal); o.view = WorldSpaceViewDir(v.position); return o; }
            fixed4 frag(v2f i) : SV_Target { float fresnel = pow(1 - saturate(dot(normalize(i.normal), normalize(i.view))), 3); return fixed4(_Color.rgb, fresnel * _Color.a * 0.8); }
            ENDCG
        }
    }
}
