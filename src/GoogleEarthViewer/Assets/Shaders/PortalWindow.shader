Shader "Liftoff/PortalWindow"
{
    Properties
    {
        _MainTex ("Portal View", 2D) = "black" {}
        _RimColor ("Rim Color", Color) = (0.68, 0.35, 1.0, 0.95)
        _RimWidth ("Rim Width", Range(0.01, 0.2)) = 0.045
        _Tint ("View Tint", Color) = (1.0, 1.0, 1.0, 1.0)
        _HasTex ("Has Texture", Float) = 0
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "RenderPipeline"="UniversalPipeline" }
        Cull Off
        ZWrite On
        Blend SrcAlpha OneMinusSrcAlpha
        Pass
        {
            Name "UniversalForward"
            Tags { "LightMode"="UniversalForward" }
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);
            CBUFFER_START(UnityPerMaterial)
                float4 _RimColor, _Tint;
                float _RimWidth, _HasTex;
            CBUFFER_END
            struct appdata { float4 positionOS : POSITION; float2 uv : TEXCOORD0; };
            struct v2f { float4 clipPos : SV_POSITION; float4 screenPos : TEXCOORD0; float2 uv : TEXCOORD1; };
            v2f vert(appdata vin)
            {
                v2f result;
                result.clipPos = TransformObjectToHClip(vin.positionOS.xyz);
                result.screenPos = ComputeScreenPos(result.clipPos);
                result.uv = vin.uv;
                return result;
            }
            float4 frag(v2f fin) : SV_Target
            {
                float border = min(min(fin.uv.x, 1.0 - fin.uv.x), min(fin.uv.y, 1.0 - fin.uv.y));
                float4 color;
                if (_HasTex > 0.5)
                {
                    float2 uvs = fin.screenPos.xy / max(fin.screenPos.w, 1e-5);
                    color = float4(SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uvs).rgb * _Tint.rgb, 1.0);
                }
                else
                {
                    float wave = 0.5 + 0.5 * sin((fin.uv.x + fin.uv.y) * 12.0 + _Time.y * 1.7);
                    color = float4(lerp(float3(0.38, 0.12, 0.72), float3(0.17, 0.56, 0.78), wave), 0.58);
                }
                if (border < _RimWidth) color = _RimColor;
                return color;
            }
            ENDHLSL
        }
    }
}
