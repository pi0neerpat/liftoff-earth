Shader "Liftoff/FpvSky"
{
    Properties
    {
        _ZenithColor ("Zenith", Color) = (0.16,0.44,0.80,1)
        _HorizonColor ("Horizon", Color) = (0.64,0.80,0.92,1)
        _GroundColor ("Ground", Color) = (0.31,0.38,0.44,1)
        _HorizonExponent ("Horizon Exponent", Float) = 0.55
        _SunDir ("Sun Direction", Vector) = (0,1,0,0)
        [HDR] _SunColor ("Sun", Color) = (1.5,1.3,1,1)
        _SunSize ("Sun Angular Radius", Float) = 0.014
        [HDR] _MoonColor ("Moon", Color) = (0.6,0.72,0.92,1)
        _StarIntensity ("Star Intensity", Range(0,1)) = 0
        _HazeAmount ("Haze Amount", Range(0,1)) = 0
    }
    SubShader
    {
        Tags { "Queue"="Background" "RenderType"="Background" "PreviewType"="Skybox" }
        Cull Off
        ZWrite Off

        Pass
        {
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            float4 _ZenithColor, _HorizonColor, _GroundColor, _SunColor, _MoonColor;
            float4 _SunDir;
            float _HorizonExponent, _SunSize, _StarIntensity, _HazeAmount;

            struct v2f
            {
                float4 pos : SV_POSITION;
                float3 direction : TEXCOORD0;
            };

            v2f vert(float4 modelPosition : POSITION)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(modelPosition);
                o.direction = modelPosition.xyz;
                return o;
            }

            float hash(float3 p)
            {
                p = frac(p * 0.1031);
                p += dot(p, p.yzx + 33.33);
                return frac((p.x + p.y) * p.z);
            }

            float4 frag(v2f i) : SV_Target
            {
                float3 dir = normalize(i.direction);
                float3 color = lerp(_HorizonColor.rgb, _ZenithColor.rgb,
                    pow(saturate(dir.y), _HorizonExponent));
                color = lerp(color, _GroundColor.rgb, smoothstep(0.0, 0.4, -dir.y));

                float alignment = dot(dir, _SunDir.xyz);
                float sunDisk = smoothstep(cos(_SunSize * 1.15), cos(_SunSize), alignment);
                float moonDisk = smoothstep(cos(_SunSize * 0.90), cos(_SunSize * 0.78), -alignment);
                float mieAngle = max(0.0, 1.0 - alignment);
                float mieGlow = rcp(1.0 + 900.0 * mieAngle * mieAngle);
                float moonGlow = rcp(1.0 + 1600.0 * (1.0 + alignment) * (1.0 + alignment));
                color += _SunColor.rgb * (sunDisk + mieGlow * 0.075 * (1.0 - 0.65 * _HazeAmount));
                color += _MoonColor.rgb * (moonDisk + moonGlow * 0.035);

                if (_HazeAmount > 0.001)
                {
                    float hazeBand = smoothstep(0.0, 0.09, dir.y) * (1.0 - smoothstep(0.09, 0.65, dir.y));
                    float sunwardGlow = 0.16 + 0.26 * saturate(alignment);
                    color += _SunColor.rgb * float3(1.0, 0.65, 0.36) * (_HazeAmount * hazeBand * sunwardGlow);
                    color = lerp(color, _HorizonColor.rgb, _HazeAmount * (1.0 - smoothstep(0.0, 0.14, dir.y)) * 0.35);
                }

                if (_StarIntensity > 0.001 && dir.y > 0.0)
                {
                    float3 grid = dir * 110.0;
                    float star = hash(floor(grid));
                    float starSpot = 1.0 - smoothstep(0.13, 0.37, length(frac(grid) - 0.5));
                    color += _StarIntensity * smoothstep(0.975, 1.0, star) * starSpot
                        * smoothstep(0.02, 0.25, dir.y);
                }
                return float4(color, 1);
            }
            ENDCG
        }
    }
    Fallback Off
}
