Shader "Liftoff/SimpleLit"
{
    Properties
    {
        _BaseMap ("Base Map", 2D) = "white" {}
        _BaseColor ("Base Color", Color) = (1,1,1,1)
        _Smoothness ("Smoothness", Range(0, 1)) = 0.25
        _Metallic ("Metallic", Range(0, 1)) = 0.0
        [HDR] _EmissionColor ("Emission Color", Color) = (0,0,0,0)
        _AlphaClip ("Alpha Clip", Float) = 0.0
        _Cutoff ("Cutoff", Range(0, 1)) = 0.5
        _SrcBlend ("Src Blend", Float) = 1.0
        _DstBlend ("Dst Blend", Float) = 0.0
        _ZWrite ("ZWrite", Float) = 1.0
    }

    SubShader
    {
        Tags { "Queue"="Geometry" "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" }
        Blend [_SrcBlend] [_DstBlend]
        ZWrite [_ZWrite]
        Cull Back

        Pass
        {
            Name "UniversalForward"
            Tags { "LightMode"="UniversalForward" }

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                half4 _BaseColor;
                half _Smoothness;
                half _Metallic;
                half4 _EmissionColor;
                half _AlphaClip;
                half _Cutoff;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float2 uv : TEXCOORD2;
            };

            Varyings Vert(Attributes v)
            {
                Varyings result;
                result.positionWS = TransformObjectToWorld(v.positionOS.xyz);
                result.positionCS = TransformWorldToHClip(result.positionWS);
                result.normalWS = TransformObjectToWorldNormal(v.normalOS);
                result.uv = TRANSFORM_TEX(v.uv, _BaseMap);
                return result;
            }

            half4 Frag(Varyings fin) : SV_Target
            {
                half4 col = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, fin.uv) * _BaseColor;
                if (_AlphaClip > 0.5h) clip(col.a - _Cutoff);
                half3 normalWS = normalize(fin.normalWS);
                half3 viewDirWS = normalize(GetWorldSpaceViewDir(fin.positionWS));
                Light mainLight = GetMainLight();
                half ndl = saturate(dot(normalWS, mainLight.direction));
                half3 halfVec = normalize(mainLight.direction + viewDirWS);
                half specPower = lerp(8.0h, 96.0h, saturate(_Smoothness));
                half specStrength = lerp(0.04h, 0.45h, saturate(_Smoothness)) * (1.0h + saturate(_Metallic));
                half spec = pow(saturate(dot(normalWS, halfVec)), specPower) * specStrength * ndl;
                half3 diffuseColor = col.rgb * (1.0h - saturate(_Metallic) * 0.5h);
                half3 specTint = lerp(half3(1.0h, 1.0h, 1.0h), col.rgb, saturate(_Metallic));
                half3 ambient = SampleSH(normalWS) * diffuseColor;
                half3 lit = ambient + mainLight.color * (diffuseColor * ndl + specTint * spec) + _EmissionColor.rgb;
                return half4(lit, col.a);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
