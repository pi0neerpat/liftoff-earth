Shader "Liftoff/AtmosphereRim"
{
    Properties { _Color ("Rim", Color) = (0.12, 0.48, 1, 1) }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "RenderPipeline"="UniversalPipeline" }
        Blend SrcAlpha One
        ZWrite Off
        Cull Back
        Pass
        {
            Name "UniversalForward"
            Tags { "LightMode"="UniversalForward" }
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
            CBUFFER_END

            struct appdata { float4 positionOS : POSITION; float3 normalOS : NORMAL; };
            struct v2f { float4 pos : SV_POSITION; float3 normalWS : TEXCOORD0; float3 viewWS : TEXCOORD1; };

            v2f vert(appdata v)
            {
                v2f result;
                result.pos = TransformObjectToHClip(v.positionOS.xyz);
                result.normalWS = TransformObjectToWorldNormal(v.normalOS);
                result.viewWS = GetWorldSpaceViewDir(TransformObjectToWorld(v.positionOS.xyz));
                return result;
            }

            half4 frag(v2f i) : SV_Target
            {
                float fresnel = pow(1.0 - saturate(dot(normalize(i.normalWS), normalize(i.viewWS))), 3.0);
                return half4(_Color.rgb, fresnel * _Color.a * 0.8h);
            }
            ENDHLSL
        }
    }
}
