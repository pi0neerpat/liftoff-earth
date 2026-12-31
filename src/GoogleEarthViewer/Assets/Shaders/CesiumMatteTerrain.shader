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
            #pragma target 3.5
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
                if (_GreeneryMode > 1.5 && _GreeneryGroundPlane.w > 0.5)
                {
                    float groundY = GreeneryGroundY(i.worldPos);
                    float3 projected = float3(i.worldPos.x, groundY, i.worldPos.z);
                    float2 uv = GreeneryUV(projected);
                    if (all(uv >= 0.0) && all(uv <= 1.0))
                    {
                        float2 park = (uv - 0.5) * 224.0;
                        float h = i.worldPos.y - groundY;
                        bool flatten = _GreeneryMode > 1.5 && _GreeneryMode < 2.5;
                        half4 mask = tex2D(_GreeneryMaskTex, uv);
                        half canopy = max(mask.r, mask.g);
                        bool walkway = (park.y >= 25.5 && park.y <= 31.5) ||
                                       (park.y >= -35.5 && park.y <= -31.5);
                        bool protectedCarousel = GreeneryInRect(park, _GreeneryCarouselKeep);
                        bool inside = GreeneryInRemovalFootprint(park) && !protectedCarousel;
                        float threshold = walkway ? 1.20 : (mask.g > 0.15h ? 0.55 : 0.85);
                        if (flatten && !walkway && canopy >= 0.65h)
                            threshold = 0.03;
                        if (inside && h > threshold)
                            clip(-1.0);

                        if (flatten && !protectedCarousel)
                        {
                            half variation = GreeneryVariation(uv);
                            albedo.rgb = lerp(albedo.rgb, GreenerySoil(variation), canopy * 0.70h);
                            half3 turf = half3(0.25h, 0.34h, 0.13h) * variation;
                            albedo.rgb = lerp(albedo.rgb, turf, mask.b * 0.32h);
                            albedo.rgb *= mask.a;
                        }
                    }
                }
                half4 color = half4(albedo.rgb * GreeneryLighting(i.worldPos), 1);
                if (_EnvFogParams.z > 0.0 && _EnvFogParams.y > 0.0)
                {
                    float fogAmount = GreeneryFogAmount(length(i.worldPos - _WorldSpaceCameraPos));
                    color.rgb = lerp(color.rgb, _EnvFogColor.rgb, fogAmount * _EnvFogParams.z);
                }
                return color;
            }
            ENDCG
        }
    }
    Fallback Off
}
