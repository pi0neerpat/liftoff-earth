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
            Tags { "LightMode"="ForwardBase" }
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fwdbase
            #include "UnityCG.cginc"
            #include "AutoLight.cginc"
            #include "GreeneryCommon.cginc"

            #include "ArenaLighting.cginc"
            half4 _ArenaPbrFlags;

            sampler2D _ArenaGrassTex;
            sampler2D _ArenaGrassNorm;
            sampler2D _ArenaWoodlandTex;
            sampler2D _ArenaWoodlandNorm;
            sampler2D _ArenaGravelTex;
            sampler2D _ArenaGravelNorm;
            sampler2D _ArenaSidewalkTex;
            sampler2D _ArenaSidewalkNorm;
            sampler2D _ArenaAsphaltTex;
            sampler2D _ArenaAsphaltNorm;
            sampler2D _ArenaMacroTex;

            float2 MixNormal(half4 a, half4 b, float blend)
            {
                float2 r = UnpackNormal(b).xy;
                return lerp(UnpackNormal(a).xy,float2(.798636*r.x+.601815*r.y,-.601815*r.x+.798636*r.y),blend);
            }

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 region : TEXCOORD0;
                float3 worldPos : TEXCOORD1;
                float3 normal : TEXCOORD2;
                SHADOW_COORDS(3)
            };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.region = v.vertex.xz;
                o.worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.normal = UnityObjectToWorldNormal(v.normal);
                TRANSFER_SHADOW(o);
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

            half4 frag(v2f i) : SV_Target
            {
                float2 p = i.region;
                float2 rotated = float2(.798636*p.x-.601815*p.y,.601815*p.x+.798636*p.y);
                // Neighboring fragments can take different surface branches.
                float2 dpDx = ddx(p), dpDy = ddy(p);
                float2 drDx = ddx(rotated), drDy = ddy(rotated);
                float footprint = max(length(dpDx), length(dpDy));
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
                // Filtered mask codes between surface IDs must belong to exactly one bucket.
                float4 woodUp = step(32.0, codes);
                float4 gravelUp = step(96.0, codes);
                float4 sideUp = step(152.0, codes);
                float4 roadUp = step(196.0, codes);
                float4 waterUp = step(236.0, codes);
                float wLawn = dot(weights, 1.0 - woodUp);
                float wWood = dot(weights, woodUp - gravelUp);
                float wGravel = dot(weights, gravelUp - sideUp);
                float wSide = dot(weights, sideUp - roadUp);
                float wRoad = dot(weights, roadUp - waterUp);
                float wWater = dot(weights, waterUp);
                float4 hard = float4(wRoad, wSide, wGravel, wWater);
                float2 soft = float2(wWood, wLawn);
                // Keep a valid blend even where four different surfaces share a cell.
                hard = max(hard * 0.01, smoothstep(0.32, 0.68, hard));
                soft = max(soft * 0.01, smoothstep(0.32, 0.68, soft));
                float total = dot(hard, float4(1,1,1,1)) + soft.x + soft.y;
                total = max(total, 1e-4);
                hard /= total;
                soft /= total;

                float4 field = tex2D(_ArenaMaskTex, maskUV);
                float d = ArenaDistance(field.g);
                float chm = field.a * 32.0;
                UNITY_LIGHT_ATTENUATION(atten,i,i.worldPos);
                float sunVisibility = _ArenaPbrFlags.w > 0 ? atten : 1;
                float mid = GreeneryNoise(p / 8.0);
                float3 view = normalize(_WorldSpaceCameraPos - i.worldPos);
                float daylight = 1.0 - saturate(_EnvNightAmount);
                float detailWeight = 1.0 - smoothstep(0.25, 1.2, footprint);
                float apron = (1.0 - smoothstep(2.1, 2.6, d)) * (1.0 - smoothstep(2.5, 3.0, chm));
                float paving = hard.y + apron * (soft.x + soft.y + hard.z);
                float3 n;
                float roughness, fresnel;
                half3 albedo;
                float3 lightDir = _ArenaSunDir.xyz;
                half3 sunlight = _ArenaSunColor.rgb;
                if (_ArenaPbrFlags.x < .5)
                {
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
                    float2 st = p / 1.5;
                    float detail = GreeneryNoise(st);
                    float2 slope = float2(GreeneryNoise(st + float2(0.09,0)), GreeneryNoise(st + float2(0,0.09))) - detail;
                    n = normalize(i.normal - float3(slope.x, 0, slope.y) * detailWeight);
                    fresnel = pow(max(1e-5, 1.0 - saturate(dot(n, view))), 4.0);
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
                    half3 rgb = ground * (1.0 - apron) + paving * concrete + hard.x * road;
                    roughness = 0.92 - hard.x * (0.1 + 0.24 * tracks) - paving * 0.16;
                    albedo = WorkingColor(rgb / (255.0 * max(0.001, 1.0 - hard.w)));
                }
                else
                {
                    float2 macroUV = rotated/30;
                    half3 macroColor = tex2Dgrad(_ArenaMacroTex, macroUV, drDx/30, drDy/30).rgb;
                    half macroLuma = dot(macroColor, half3(0.3, 0.59, 0.11));
                    half macroTint = lerp(0.86, 1.14, macroLuma);
                    float blend = smoothstep(.15,.85,mid);
                    float2 perturb = 0;
                    roughness = 0;
                    albedo = 0;
                    float weight;
                    weight = soft.y*(1-apron);
                    if (weight > .00001)
                    {
                        const float scaleU = 2.51, scaleV = 4.091;
                        float2 u = p/scaleU, v = rotated/scaleV;
                        half3 c = lerp(tex2Dgrad(_ArenaGrassTex, u, dpDx/scaleU, dpDy/scaleU),
                            tex2Dgrad(_ArenaGrassTex, v, drDx/scaleV, drDy/scaleV), blend).rgb;
                        albedo += c * half3(.94,1.06,.91) * weight;
                        roughness += 0.90 * weight;
                        perturb += MixNormal(tex2Dgrad(_ArenaGrassNorm, u, dpDx/scaleU, dpDy/scaleU),
                            tex2Dgrad(_ArenaGrassNorm, v, drDx/scaleV, drDy/scaleV), blend) * weight;
                    }
                    weight = soft.x*(1-apron);
                    if (weight > .00001)
                    {
                        const float scaleU = 2.00, scaleV = 3.260;
                        float2 u = p/scaleU, v = rotated/scaleV;
                        half3 c = lerp(tex2Dgrad(_ArenaWoodlandTex, u, dpDx/scaleU, dpDy/scaleU),
                            tex2Dgrad(_ArenaWoodlandTex, v, drDx/scaleV, drDy/scaleV), blend).rgb;
                        albedo += c * (1-.32*smoothstep(2,19,chm)) * weight;
                        roughness += 0.93 * weight;
                        perturb += MixNormal(tex2Dgrad(_ArenaWoodlandNorm, u, dpDx/scaleU, dpDy/scaleU),
                            tex2Dgrad(_ArenaWoodlandNorm, v, drDx/scaleV, drDy/scaleV), blend) * weight;
                    }
                    weight = hard.z*(1-apron);
                    if (weight > .00001)
                    {
                        const float scaleU = 2.48, scaleV = 4.042;
                        float2 u = p/scaleU, v = rotated/scaleV;
                        half3 c = lerp(tex2Dgrad(_ArenaGravelTex, u, dpDx/scaleU, dpDy/scaleU),
                            tex2Dgrad(_ArenaGravelTex, v, drDx/scaleV, drDy/scaleV), blend).rgb;
                        albedo += c * half3(.94,.99,1.06) * weight;
                        roughness += 0.86 * weight;
                        perturb += MixNormal(tex2Dgrad(_ArenaGravelNorm, u, dpDx/scaleU, dpDy/scaleU),
                            tex2Dgrad(_ArenaGravelNorm, v, drDx/scaleV, drDy/scaleV), blend) * weight;
                    }
                    weight = paving;
                    if (weight > .00001)
                    {
                        const float scaleU = 1.80, scaleV = 2.934;
                        float2 u = p/scaleU, v = rotated/scaleV;
                        half3 c = lerp(tex2Dgrad(_ArenaSidewalkTex, u, dpDx/scaleU, dpDy/scaleU),
                            tex2Dgrad(_ArenaSidewalkTex, v, drDx/scaleV, drDy/scaleV), blend).rgb;
                        albedo += c * half3(.96,1,1.045) * weight;
                        roughness += 0.78 * weight;
                        perturb += MixNormal(tex2Dgrad(_ArenaSidewalkNorm, u, dpDx/scaleU, dpDy/scaleU),
                            tex2Dgrad(_ArenaSidewalkNorm, v, drDx/scaleV, drDy/scaleV), blend) * weight;
                    }
                    weight = hard.x;
                    if (weight > .00001)
                    {
                        const float scaleU = 3.00, scaleV = 4.890;
                        float2 u = p/scaleU, v = rotated/scaleV;
                        half3 c = lerp(tex2Dgrad(_ArenaAsphaltTex, u, dpDx/scaleU, dpDy/scaleU),
                            tex2Dgrad(_ArenaAsphaltTex, v, drDx/scaleV, drDy/scaleV), blend).rgb;
                        albedo += c * 1 * weight;
                        roughness += 0.72 * weight;
                        perturb += MixNormal(tex2Dgrad(_ArenaAsphaltNorm, u, dpDx/scaleU, dpDy/scaleU),
                            tex2Dgrad(_ArenaAsphaltNorm, v, drDx/scaleV, drDy/scaleV), blend) * weight;
                    }
                    float land = max(.001,1-hard.w);
                    float d_bldg = d;
                    albedo *= lerp(.54,1,smoothstep(0,1.8,d_bldg))*macroTint/land;
                    roughness = clamp(roughness/land + lerp(-0.08, 0.08, macroLuma),.18,1);
                    float3 delta = mul((float3x3)_GreeneryRegionToWorld,float3(perturb.x,0,perturb.y));
                    n = normalize(i.normal + delta*(0.85*detailWeight));
                    fresnel = pow(max(1e-5, 1-saturate(dot(n,view))),4);
                }
                half3 surface = albedo;
                albedo *= .68 * ArenaEvalHemisphere(n) + .67 * sunlight * saturate(dot(n, lightDir)) * sunVisibility;
                albedo += 0.18 * ArenaEvalSkyIbl(n, view, roughness);
                // Dielectric GGX highlight with a fixed 4% normal-incidence reflectance.
                float3 h = normalize(view + lightDir);
                float nh = saturate(dot(n, h));
                float nl = saturate(dot(n, lightDir));
                float nv = saturate(dot(n, view));
                float a2 = roughness * roughness;
                a2 *= a2;
                float denom = nh * nh * (a2 - 1.0) + 1.0;
                float distribution = a2 / (UNITY_PI * denom * denom);
                float k = (roughness + 1.0) * (roughness + 1.0) * 0.125;
                float visibility = 0.25 / (lerp(nv, 1.0, k) * lerp(nl, 1.0, k));
                float specF = 0.04 + 0.96 * pow(max(1e-5, 1.0 - saturate(dot(view, h))), 5.0);
                albedo += distribution * visibility * specF * nl * sunlight * sunVisibility;
                if (hard.w > 0.0)
                {
                    float ripple = sin(dot(p, float2(5.1, 8.3)) + mid * 9.0 + _Time.y) *
                        (1.0 - smoothstep(0.08, 0.35, footprint));
                    float3 wave = normalize(n + float3(0.035, 0, 0.06) * ripple);
                    float glint = pow(max(1e-5, saturate(dot(reflect(-view, wave), lightDir))), 128.0);
                    half3 water = WorkingColor(half3(0.06, 0.22, 0.25) + ripple * 0.012);
                    half3 reflection = _EnvFogColor.rgb;
                    if (_ArenaLightingFlags.y > .5)
                        reflection = lerp(reflection, ArenaEvalHemisphere(reflect(-view, wave)), .67);
                    surface = lerp(surface, water, hard.w);
                    water = lerp(water, reflection, 0.12 + 0.60 * fresnel) + glint * daylight * sunVisibility * 0.36;
                    albedo = lerp(albedo, water, hard.w);
                }
                half3 result = albedo * _EnvTint.rgb * _EnvExposure
                    + surface * (ArenaNightFill(_EnvNightAmount) + ArenaHeadlight(i.worldPos));
                result = ArenaApplyAerialPerspective(result, distance(i.worldPos, _WorldSpaceCameraPos),
                    _EnvFogColor.rgb, _EnvFogParams);
                return half4(ArenaTonemap(result), 1);
            }
            ENDCG
        }
    }
    Fallback Off
}
