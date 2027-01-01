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
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fwdbase
            #include "UnityCG.cginc"
            #include "AutoLight.cginc"
            half4 _EnvTint, _DroneLightColor, _EnvFogColor;
            half _EnvExposure, _EnvNightAmount;
            float4 _EnvFogParams, _DroneLightPos, _DroneLightDir, _DroneLightParams;
            #define GREENERY_ENV_DECLARED
            #include "GreeneryCommon.cginc"

            // Matches ArenaLighting.cginc. Standalone packs use a coastal daylight palette.
            half4 _ArenaPbrFlags, _ArenaLightingFlags, _ArenaSkyColor, _ArenaHorizonColor;
            half4 _ArenaGroundBounce, _ArenaSunDir, _ArenaSunColor;

            float3 SunDirection()
            {
                float3 s = dot(_ArenaSunDir.xyz,_ArenaSunDir.xyz) > .001 ? _ArenaSunDir.xyz : _SunDir.xyz;
                return normalize(dot(s,s) > .001 ? s : float3(.34,.81,-.48));
            }

            half3 Palette(half4 value, half3 fallback)
            {
                return value.a > 0 && dot(value.rgb,value.rgb) > .0001 ? value.rgb : fallback;
            }

            half3 SkyLight(float3 ray)
            {
                half3 sky = Palette(_ArenaSkyColor,half3(.39,.59,.86));
                half3 horizon = Palette(_ArenaHorizonColor,half3(.77,.81,.85));
                half3 ground = Palette(_ArenaGroundBounce,half3(.22,.20,.18));
                return lerp(lerp(horizon,ground,saturate(-ray.y)),sky,saturate(ray.y));
            }

            half3 Filmic(half3 c)
            {
                if (max(_ArenaPbrFlags.y,_ArenaLightingFlags.x) < .5) return c;
                #ifdef UNITY_COLORSPACE_GAMMA
                    c = GammaToLinearSpace(c);
                #endif
                c = saturate(c*(2.51*c+.03)/(c*(2.43*c+.59)+.14));
                #ifdef UNITY_COLORSPACE_GAMMA
                    c = LinearToGammaSpace(c);
                #endif
                return c;
            }

            // All maps repeat. Share the two trilinear samplers to stay below 16 sampler states.
            UNITY_DECLARE_TEX2D(_ArenaGrassTex);
            UNITY_DECLARE_TEX2D_NOSAMPLER(_ArenaGrassNorm);
            UNITY_DECLARE_TEX2D(_ArenaGrassRough);
            UNITY_DECLARE_TEX2D_NOSAMPLER(_ArenaWoodlandTex);
            UNITY_DECLARE_TEX2D_NOSAMPLER(_ArenaWoodlandNorm);
            UNITY_DECLARE_TEX2D_NOSAMPLER(_ArenaWoodlandRough);
            UNITY_DECLARE_TEX2D_NOSAMPLER(_ArenaGravelTex);
            UNITY_DECLARE_TEX2D_NOSAMPLER(_ArenaGravelNorm);
            UNITY_DECLARE_TEX2D_NOSAMPLER(_ArenaGravelRough);
            UNITY_DECLARE_TEX2D_NOSAMPLER(_ArenaSidewalkTex);
            UNITY_DECLARE_TEX2D_NOSAMPLER(_ArenaSidewalkNorm);
            UNITY_DECLARE_TEX2D_NOSAMPLER(_ArenaSidewalkRough);
            UNITY_DECLARE_TEX2D_NOSAMPLER(_ArenaAsphaltTex);
            UNITY_DECLARE_TEX2D_NOSAMPLER(_ArenaAsphaltNorm);
            UNITY_DECLARE_TEX2D_NOSAMPLER(_ArenaAsphaltRough);
            UNITY_DECLARE_TEX2D_NOSAMPLER(_ArenaMacroTex);
            UNITY_DECLARE_TEX2D_NOSAMPLER(_ArenaMacroRough);
            #define MAP(tex,uv) UNITY_SAMPLE_TEX2D_SAMPLER(tex,_ArenaGrassTex,uv)
            #define ROUGH(tex,uv) UNITY_SAMPLE_TEX2D_SAMPLER(tex,_ArenaGrassRough,uv).r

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
                UNITY_LIGHT_ATTENUATION(atten,i,i.worldPos);
                float sunVisibility = _ArenaPbrFlags.w > 0 ? atten : 1;
                float mid = GreeneryNoise(p / 8.0);
                float3 view = normalize(_WorldSpaceCameraPos - i.worldPos);
                float daylight = 1.0 - saturate(_EnvNightAmount);
                float detailWeight = 1.0 - smoothstep(0.25, 1.2, footprint);
                float apron = (1.0 - smoothstep(2.1, 2.6, d)) * (1.0 - smoothstep(2.5, 3.0, chm));
                float paving = hard.y + apron * (soft.x + soft.y + hard.z);
                float3 n;
                float roughness, directional, fresnel;
                half3 albedo;
                float3 lightDir = SunDirection();
                half3 sunlight = half3(1,1,1);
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
                    directional = lerp(1.0, 0.77 + 0.36 * saturate(dot(n, lightDir)) * sunVisibility, daylight);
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
                    float2 rotated = float2(.798636*p.x-.601815*p.y,.601815*p.x+.798636*p.y);
                    float2 macroUV = rotated/30;
                    float2 offset = (MAP(_ArenaMacroTex,macroUV).rg-.5)*.29;
                    float modulation = ROUGH(_ArenaMacroRough,p/57+offset);
                    float blend = smoothstep(.15,.85,.6*mid+.4*modulation);
                    float2 perturb = 0;
                    roughness = 0;
                    albedo = 0;
                    float weight;
                    weight = soft.y*(1-apron);
                    if (weight > .00001)
                    {
                        float2 u = p/2.51 + offset, v = rotated/4.091 - offset;
                        half3 c = lerp(MAP(_ArenaGrassTex,u), MAP(_ArenaGrassTex,v), blend).rgb;
                        albedo += c * half3(.94,1.06,.91) * weight;
                        roughness += lerp(ROUGH(_ArenaGrassRough,u), ROUGH(_ArenaGrassRough,v), blend) * weight;
                        perturb += MixNormal(MAP(_ArenaGrassNorm,u), MAP(_ArenaGrassNorm,v), blend) * weight;
                    }
                    weight = soft.x*(1-apron);
                    if (weight > .00001)
                    {
                        float2 u = p/2.00 + offset, v = rotated/3.260 - offset;
                        half3 c = lerp(MAP(_ArenaWoodlandTex,u), MAP(_ArenaWoodlandTex,v), blend).rgb;
                        albedo += c * (1-.32*smoothstep(2,19,chm)) * weight;
                        roughness += lerp(ROUGH(_ArenaWoodlandRough,u), ROUGH(_ArenaWoodlandRough,v), blend) * weight;
                        perturb += MixNormal(MAP(_ArenaWoodlandNorm,u), MAP(_ArenaWoodlandNorm,v), blend) * weight;
                    }
                    weight = hard.z*(1-apron);
                    if (weight > .00001)
                    {
                        float2 u = p/2.48 + offset, v = rotated/4.042 - offset;
                        half3 c = lerp(MAP(_ArenaGravelTex,u), MAP(_ArenaGravelTex,v), blend).rgb;
                        albedo += c * half3(.94,.99,1.06) * weight;
                        roughness += lerp(ROUGH(_ArenaGravelRough,u), ROUGH(_ArenaGravelRough,v), blend) * weight;
                        perturb += MixNormal(MAP(_ArenaGravelNorm,u), MAP(_ArenaGravelNorm,v), blend) * weight;
                    }
                    weight = paving;
                    if (weight > .00001)
                    {
                        float2 u = p/1.80 + offset, v = rotated/2.934 - offset;
                        half3 c = lerp(MAP(_ArenaSidewalkTex,u), MAP(_ArenaSidewalkTex,v), blend).rgb;
                        albedo += c * half3(.96,1,1.045) * weight;
                        roughness += lerp(ROUGH(_ArenaSidewalkRough,u), ROUGH(_ArenaSidewalkRough,v), blend) * weight;
                        perturb += MixNormal(MAP(_ArenaSidewalkNorm,u), MAP(_ArenaSidewalkNorm,v), blend) * weight;
                    }
                    weight = hard.x;
                    if (weight > .00001)
                    {
                        float2 u = p/3.00 + offset, v = rotated/4.890 - offset;
                        half3 c = lerp(MAP(_ArenaAsphaltTex,u), MAP(_ArenaAsphaltTex,v), blend).rgb;
                        albedo += c * 1 * weight;
                        roughness += lerp(ROUGH(_ArenaAsphaltRough,u), ROUGH(_ArenaAsphaltRough,v), blend) * weight;
                        perturb += MixNormal(MAP(_ArenaAsphaltNorm,u), MAP(_ArenaAsphaltNorm,v), blend) * weight;
                    }
                    float land = max(.001,1-hard.w);
                    float d_bldg = d;
                    albedo *= lerp(.54,1,smoothstep(0,1.8,d_bldg))*(.94+.12*modulation)/land;
                    roughness = clamp(roughness/land + .12*(modulation-.5),.18,1);
                    float3 delta = mul((float3x3)_GreeneryRegionToWorld,float3(perturb.x,0,perturb.y));
                    n = normalize(i.normal + delta*(.58*detailWeight));
                    fresnel = pow(max(1e-5, 1-saturate(dot(n,view))),4);
                    sunlight = Palette(_ArenaSunColor,half3(1,.95,.88));
                    directional = 1;
                    half3 ambient = SkyLight(n);
                    albedo *= lerp(half3(1,1,1),.68*ambient+.67*sunlight*saturate(dot(n,lightDir))*sunVisibility,daylight);
                    if (max(_ArenaPbrFlags.z,_ArenaLightingFlags.y) > .5)
                        albedo += SkyLight(reflect(-view,n))*(.04+.3*fresnel)*(1-roughness)*daylight;
                }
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
                albedo += distribution * visibility * specF * nl * daylight * sunlight * sunVisibility;
                albedo *= directional;
                if (hard.w > 0.0)
                {
                    float ripple = sin(dot(p, float2(5.1, 8.3)) + mid * 9.0 + _Time.y) *
                        (1.0 - smoothstep(0.08, 0.35, footprint));
                    float3 wave = normalize(n + float3(0.035, 0, 0.06) * ripple);
                    float glint = pow(max(1e-5, saturate(dot(reflect(-view, wave), lightDir))), 128.0);
                    half3 water = WorkingColor(half3(0.06, 0.22, 0.25) + ripple * 0.012);
                    half3 reflection = _EnvFogColor.rgb;
                    if (_ArenaPbrFlags.x >= .5 && max(_ArenaPbrFlags.z,_ArenaLightingFlags.y) > .5)
                        reflection = lerp(reflection,SkyLight(reflect(-view,wave)),.67);
                    water = lerp(water, reflection, 0.12 + 0.60 * fresnel) + glint * daylight * sunVisibility * 0.36;
                    albedo = lerp(albedo, water, hard.w);
                }
                if (max(_ArenaPbrFlags.y,_ArenaLightingFlags.x) < .5) return GreeneryLit(albedo, i.worldPos);
                half3 result = Filmic(albedo*GreeneryLighting(i.worldPos));
                if (_EnvFogParams.z > 0 && _EnvFogParams.y > 0)
                    result = lerp(result,_EnvFogColor.rgb,GreeneryFogAmount(distance(i.worldPos,_WorldSpaceCameraPos))*_EnvFogParams.z);
                return half4(result,1);
            }
            ENDCG
        }
    }
    Fallback Off
}
