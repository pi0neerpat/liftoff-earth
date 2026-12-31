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
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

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

            struct appdata
            {
                float4 position : POSITION;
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
            };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.position);
                o.worldPos = mul(unity_ObjectToWorld, v.position).xyz;
                int index = (int)_baseColorTextureCoordinateIndex;
                float2 uv = index == 1 ? v.uv1 : index == 2 ? v.uv2 : index == 3 ? v.uv3 : v.uv0;
                uv *= _baseColorTexture_ST.xy;
                // Cesium stores rotation as sine, cosine and adds the offset after rotating.
                float sine = _baseColorTextureRotation.x;
                float cosine = _baseColorTextureRotation.y;
                o.uv = float2(cosine * uv.x + sine * uv.y, cosine * uv.y - sine * uv.x)
                    + _baseColorTexture_ST.zw;
                return o;
            }

            half4 frag(v2f i) : SV_Target
            {
                half4 albedo = tex2D(_baseColorTexture, i.uv) * _baseColorFactor;
                GreeneryClip(i.worldPos, albedo.rgb);
                half3 lighting = _EnvTint.rgb * _EnvExposure;
                lighting += half3(0.025h, 0.042h, 0.075h) * _EnvNightAmount;
                if (_DroneLightParams.z > 0.001)
                {
                    float3 toTile = i.worldPos - _DroneLightPos.xyz;
                    float distanceToLight = max(length(toTile), 0.001);
                    float cone = dot(toTile / distanceToLight, _DroneLightDir.xyz);
                    float beam = smoothstep(_DroneLightParams.y, _DroneLightParams.w, cone);
                    float reach = saturate(1.0 - distanceToLight / _DroneLightParams.x);
                    lighting += _DroneLightColor.rgb * (_DroneLightParams.z * beam * reach * reach);
                }
                half4 color = half4(albedo.rgb * lighting, 1);
                if (_EnvFogParams.z > 0.0 && _EnvFogParams.y > 0.0)
                {
                    float fogStart = lerp(_EnvFogParams.x, _EnvFogParams.x * 0.45, saturate(_EnvFogParams.w));
                    float fogAmount = smoothstep(fogStart, _EnvFogParams.y, length(i.worldPos - _WorldSpaceCameraPos));
                    color.rgb = lerp(color.rgb, _EnvFogColor.rgb, fogAmount * _EnvFogParams.z);
                }
                return color;
            }
            ENDCG
        }
    }
    Fallback Off
}
