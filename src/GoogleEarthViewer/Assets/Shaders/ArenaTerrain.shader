Shader "Liftoff/ArenaTerrain"
{
    SubShader
    {
        Tags { "Queue"="Geometry" "RenderType"="Opaque" }
        Cull Back
        ZWrite On
        ZTest LEqual
        Pass
        {
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            half4 _EnvTint, _DroneLightColor, _EnvFogColor;
            half _EnvExposure, _EnvNightAmount;
            float4 _EnvFogParams, _DroneLightPos, _DroneLightDir, _DroneLightParams;
            #define GREENERY_ENV_DECLARED
            #include "GreeneryCommon.cginc"

            struct appdata
            {
                float4 position : POSITION;
                float3 normal : NORMAL;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 region : TEXCOORD0;
                float3 worldPos : TEXCOORD1;
                float3 normal : TEXCOORD2;
            };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.position);
                o.region = v.position.xz;
                o.worldPos = mul(unity_ObjectToWorld, v.position).xyz;
                o.normal = UnityObjectToWorldNormal(v.normal);
                return o;
            }

            half3 WorkingColor(half3 rgb)
            {
                #ifdef UNITY_COLORSPACE_GAMMA
                    return rgb;
                #else
                    return GammaToLinearSpace(rgb);
                #endif
            }

            float Occupancy(float4 codes, float4 weights, float id)
            {
                return dot(weights, 1.0 - step(0.5, abs(codes - id)));
            }

            half4 frag(v2f i) : SV_Target
            {
                float2 p = i.region;
                float footprint = max(length(ddx(p)), length(ddy(p)));
                // The buried vertical skirt closes the edge below the fading top.
                if (abs(i.normal.y) > 0.001 && GreeneryDither(p) >= ArenaFade(p)) clip(-1);
                float2 uv = p * _GreeneryGrid.x + 0.5;
                float res = _GreeneryGrid.y;
                float2 maskUV = GridUV(uv, _GreeneryGrid.y);
                float2 grid = maskUV * res - 0.5;
                float2 f = frac(grid);
                uv = floor(grid) / (res - 1.0);
                float2 cell = float2(1.0 / (res - 1.0), 0);
                float2 p00 = ArenaMaskPoint(uv).rb;
                float2 p10 = ArenaMaskPoint(uv + cell.xy).rb;
                float2 p01 = ArenaMaskPoint(uv + cell.yx).rb;
                float2 p11 = ArenaMaskPoint(uv + cell.xx).rb;
                float4 codes = 255.0 * float4(p00.x, p10.x, p01.x, p11.x);
                float4 weights = float4(1.0 - f.x, f.x, 1.0 - f.x, f.x) *
                                 float4(1.0 - f.y, 1.0 - f.y, f.y, f.y);
                float wRoad = Occupancy(codes, weights, 216);
                float wSide = Occupancy(codes, weights, 176);
                float4 hard = float4(wRoad, wSide, Occupancy(codes, weights, 128), Occupancy(codes, weights, 255));
                float2 soft = float2(Occupancy(codes, weights, 64), Occupancy(codes, weights, 0));
                // Keep a valid blend even where four different surfaces share a cell.
                hard = max(hard * 0.01, smoothstep(0.32, 0.68, hard));
                soft = max(soft * 0.01, smoothstep(0.32, 0.68, soft));
                float total = dot(hard, float4(1,1,1,1)) + soft.x + soft.y;
                hard /= total;
                soft /= total;

                float4 field = tex2D(_ArenaMaskTex, maskUV);
                float d = ArenaDistance(field.g);
                float chm = field.a * 32.0;
                float bSmooth = dot(weights, float4(p00.y, p10.y, p01.y, p11.y));
                float centerDist = (1.0 - bSmooth) * 2.0;
                // Unsigned distances average away the valley between texels. Opposite
                // samples straddle the axis and recover its sub-texel offset.
                if (centerDist < 0.70)
                {
                    float2 stepUV = float2(1.0 / res, 0);
                    float2 eastWest = float2(tex2Dlod(_ArenaMaskTex, float4(maskUV + stepUV.xy, 0, 0)).b,
                                             tex2Dlod(_ArenaMaskTex, float4(maskUV - stepUV.xy, 0, 0)).b);
                    float2 northSouth = float2(tex2Dlod(_ArenaMaskTex, float4(maskUV + stepUV.yx, 0, 0)).b,
                                               tex2Dlod(_ArenaMaskTex, float4(maskUV - stepUV.yx, 0, 0)).b);
                    float2 acrossRoad = eastWest.x + eastWest.y < northSouth.x + northSouth.y ? eastWest : northSouth;
                    centerDist = lerp(abs(acrossRoad.x - acrossRoad.y), centerDist, smoothstep(0.56, 0.70, centerDist));
                }
                float aa = max(fwidth(centerDist), 0.03);
                float macro = GreeneryNoise(p / 40.0);
                float mid = GreeneryNoise(p / 8.0);
                float detailWeight = 1.0 - smoothstep(0.25, 1.2, footprint);
                float2 st = p / 1.5;
                float detail = GreeneryNoise(st);
                float2 slope = float2(GreeneryNoise(st + float2(0.09,0)), GreeneryNoise(st + float2(0,0.09))) - detail;
                float3 n = normalize(i.normal - float3(slope.x, 0, slope.y) * detailWeight);
                float3 view = normalize(_WorldSpaceCameraPos - i.worldPos);
                float fresnel = pow(1.0 - saturate(dot(n, view)), 4.0);
                float daylight = 1.0 - saturate(_EnvNightAmount);
                float directional = lerp(1.0, 0.77 + 0.36 * saturate(dot(n, _SunDir.xyz)), daylight);
                float variation = macro * 0.6 + mid * 0.4;
                float grain = (GreeneryNoise(p / 0.18) - 0.5) * (1.0 - smoothstep(0.04, 0.18, footprint));
                float mottling = (GreeneryNoise(p / 0.75) - 0.5) * (1.0 - smoothstep(0.18, 0.75, footprint));
                float across = p.y - p.x / 16.0;
                float tracks = (1.0 - smoothstep(0.08, 0.32, abs(frac(across / 1.65) - 0.5))) * detailWeight;
                float asphalt = grain * 4.0 + mottling * 3.0 +
                    (GreeneryNoise(p / 3.2) - 0.5) * 4.0 * (1.0 - smoothstep(0.8, 3.2, footprint)) +
                    (GreeneryNoise(p / 22.0) - 0.5) * 3.0 * (1.0 - smoothstep(5.5, 22.0, footprint));
                half3 road = half3(57,59,63) + asphalt + tracks * 2.5 + fresnel * (3.0 + tracks * 5.0);
                float stripe = 1.0 - smoothstep(0.06 - aa, 0.06 + aa, abs(centerDist - 0.15));
                stripe *= saturate(0.12 / aa) * smoothstep(0.72, 0.95, wRoad) * smoothstep(0.05, 0.2, bSmooth);
                road = lerp(road, half3(218,172,62), stripe * (0.94 + 0.09 * grain + 0.03 * mottling));

                float2 joint = abs(frac(st + 0.5) - 0.5) * 1.5;
                float lineWidth = max(0.012, footprint);
                float seam = 1.0 - smoothstep(0.0, lineWidth, min(joint.x, joint.y));
                half3 concrete = (half3(170,167,160) + grain * 6.0 + mottling * 5.0) * (1.0 - seam * 0.28 * 0.012 / lineWidth);
                concrete *= d < 0.0 ? 0.54 : lerp(0.58, 1.0, smoothstep(0.0, 1.8, d));
                float curb = (1.0 - smoothstep(0.0, 0.14, abs(wRoad - 0.5))) * smoothstep(0.0, 0.3, wSide);
                road *= 1.0 - 0.24 * curb;
                concrete = lerp(concrete, half3(201,197,188), curb);
                half3 woodland = lerp(half3(42,56,31), half3(58,74,39), variation) * (1.0 - 0.32 * smoothstep(2.0, 19.0, chm));
                half3 lawn = lerp(half3(62,88,41), half3(84,110,54), variation);
                half3 ground = soft.x * woodland + soft.y * lawn + hard.z * (half3(142,134,118) + grain * 12.0);
                ground *= 1.0 + (variation - 0.5) * 0.18 + (detail - 0.5) * detailWeight * 0.12;
                float apron = (1.0 - smoothstep(2.1, 2.6, d)) * (1.0 - smoothstep(2.5, 3.0, chm));
                float paving = hard.y + apron * (soft.x + soft.y + hard.z);
                half3 rgb = ground * (1.0 - apron) + paving * concrete + hard.x * road;
                float roughness = 0.92 - hard.x * (0.1 + 0.24 * tracks) - paving * 0.16;
                half3 albedo = WorkingColor(rgb / (255.0 * max(0.001, 1.0 - hard.w)));
                // Dielectric GGX highlight with a fixed 4% normal-incidence reflectance.
                float3 h = normalize(view + _SunDir.xyz);
                float nh = saturate(dot(n, h));
                float nl = saturate(dot(n, _SunDir.xyz));
                float nv = saturate(dot(n, view));
                float a2 = roughness * roughness;
                a2 *= a2;
                float denom = nh * nh * (a2 - 1.0) + 1.0;
                float distribution = a2 / (UNITY_PI * denom * denom);
                float k = (roughness + 1.0) * (roughness + 1.0) * 0.125;
                float visibility = 0.25 / (lerp(nv, 1.0, k) * lerp(nl, 1.0, k));
                float specF = 0.04 + 0.96 * pow(1.0 - saturate(dot(view, h)), 5.0);
                albedo += distribution * visibility * specF * nl * daylight;
                albedo *= directional;
                if (hard.w > 0.0)
                {
                    float ripple = sin(dot(p, float2(5.1, 8.3)) + mid * 9.0 + _Time.y) *
                        (1.0 - smoothstep(0.08, 0.35, footprint));
                    float3 wave = normalize(n + float3(0.035, 0, 0.06) * ripple);
                    float glint = pow(saturate(dot(reflect(-view, wave), _SunDir.xyz)), 128.0);
                    half3 water = WorkingColor(half3(0.06, 0.22, 0.25) + ripple * 0.012);
                    water = lerp(water, _EnvFogColor.rgb, 0.12 + 0.60 * fresnel) + glint * daylight * 0.36;
                    albedo = lerp(albedo, water, hard.w);
                }
                return GreeneryLit(albedo, i.worldPos);
            }
            ENDCG
        }
    }
    Fallback Off
}
