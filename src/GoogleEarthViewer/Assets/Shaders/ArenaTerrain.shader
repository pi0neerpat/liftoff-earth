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
            #pragma multi_compile_fwdbase nolightmap nodirlightmap nodynlightmap novertexlight
            #include "UnityCG.cginc"
            #include "AutoLight.cginc"
            #include "GreeneryCommon.cginc"

            #include "ArenaLighting.cginc"
            half4 _ArenaPbrFlags;
            float _ArenaVectorTrails;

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

            void RankSurface(int id, float weight, inout int id0, inout float w0, inout int id1, inout float w1)
            {
                if (weight > w0)
                {
                    id1 = id0; w1 = w0;
                    id0 = id; w0 = weight;
                }
                else if (weight > w1) { id1 = id; w1 = weight; }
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

            half3 ConcreteAlbedo(half3 c)
            {
                #ifdef UNITY_COLORSPACE_GAMMA
                    c = GammaToLinearSpace(c);
                #endif
                c = 4.15 * c / (1.0 + 3.15 * c) * half3(1.0,0.995,0.985);
                #ifdef UNITY_COLORSPACE_GAMMA
                    return LinearToGammaSpace(c);
                #else
                    return c;
                #endif
            }

            half4 frag(v2f i) : SV_Target
            {
                float2 p = i.region;
                float2 rotated = float2(.798636*p.x-.601815*p.y,.601815*p.x+.798636*p.y);
                // Neighboring fragments can take different surface branches.
                float2 pWidth = fwidth(p);
                float2 dpDx = ddx(p), dpDy = ddy(p);
                float2 drDx = ddx(rotated), drDy = ddy(rotated);
                float footprint = max(length(dpDx), length(dpDy));
                // The buried vertical skirt closes the edge below the fading top.
                if (abs(i.normal.y) > 0.001 && GreeneryDither(p) >= ArenaFade(p)) clip(-1);
                float2 uv = p * _GreeneryGrid.x + 0.5;
                float res = _GreeneryGrid.y;
                float2 maskUV = GridUV(uv, _GreeneryGrid.y);
                float4 field = tex2D(_ArenaMaskTex, maskUV);
                float d = ArenaDistance(field.g);
                float4 arenaExtra = tex2D(_ArenaExtraTex, maskUV);
                bool hasExtra = _ArenaExtraParams.x > 0.5;
                bool isPark = hasExtra ? (arenaExtra.a > 0.5) : (tex2D(_GreeneryMaskTex, maskUV).b > 0.5);
                if (_GreeneryMode >= 4.5)
                {
                    float surface = ArenaMaskPoint(uv).r * 255.0;
                    bool isWater = surface >= 236.0;
                    bool isPath = (surface >= 112.0 && surface < 152.0) && (!hasExtra || isPark);
                    bool isRoad = (surface >= 196.0 && surface < 236.0) && (d > 2.5);
                    if (!((d > 2.5) && (isPark || isWater || isPath || isRoad))) clip(-1);
                }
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

                float chm = field.a * 32.0;
                UNITY_LIGHT_ATTENUATION(atten,i,i.worldPos);
                float sunVisibility = _ArenaPbrFlags.w > 0 ? atten : 1;
                float mid = GreeneryNoise(p / 8.0);
                float3 view = normalize(_WorldSpaceCameraPos - i.worldPos);
                float daylight = 1.0 - saturate(_EnvNightAmount);
                float detailWeight = 1.0 - smoothstep(0.25, 1.2, footprint);
                float buildingPad = 1.0 - smoothstep(0.0, 0.55, d);
                float apron = (1.0 - smoothstep(1.9, 2.55, d)) * (1.0 - smoothstep(2.5, 3.0, chm));
                float wPave = hard.y + apron * (soft.x + soft.y + hard.z) + buildingPad * hard.x;
                float wLawnEff = soft.y * (1.0 - apron);
                float wWoodEff = soft.x * (1.0 - apron);
                float wGravelEff = hard.z * (1.0 - apron);
                if (_ArenaVectorTrails > 0.5 && isPark && _ArenaPbrFlags.x >= 0.5)
                {
                    float toWood = smoothstep(2.0, 3.0, chm);
                    wWoodEff += wGravelEff * toWood;
                    wLawnEff += wGravelEff * (1.0 - toWood);
                    wGravelEff = 0.0;
                }
                float wRoadEff = hard.x * (1.0 - buildingPad);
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
                    half3 woodland = lerp(half3(42,56,31), half3(58,74,39), variation) * (1.0 - 0.14 * smoothstep(2.0, 19.0, chm));
                    half3 lawn = lerp(half3(62,88,41), half3(84,110,54), variation);
                    half3 ground = soft.x * woodland + soft.y * lawn + hard.z * (half3(142,134,118) + grain * 12.0);
                    ground *= 1.0 + (variation - 0.5) * 0.18 + (detail - 0.5) * detailWeight * 0.12;
                    half3 rgb = ground * (1.0 - apron) + wPave * concrete + wRoadEff * road;
                    roughness = 0.92 - wRoadEff * (0.1 + 0.24 * tracks) - wPave * 0.16;
                    albedo = WorkingColor(rgb / (255.0 * max(0.001, 1.0 - hard.w)));
                }
                else
                {
                    // Water is blended separately. Rank land coverage before dropping minor layers.
                    float land = max(1e-5, wLawnEff + wWoodEff + wGravelEff + wPave + wRoadEff);
                    int id0 = 0, id1 = 1;
                    float w0 = wLawnEff / land, w1 = 0;
                    RankSurface(1, wWoodEff / land, id0, w0, id1, w1);
                    RankSurface(2, wGravelEff / land, id0, w0, id1, w1);
                    RankSurface(3, wPave / land, id0, w0, id1, w1);
                    RankSurface(4, wRoadEff / land, id0, w0, id1, w1);
                    if (w1 <= 0.02) { w0 = 1; w1 = 0; }
                    else { w1 /= w0 + w1; w0 = 1.0 - w1; }

                    float2 spacing = float2(1.5, 1.8), slab = p / spacing;
                    float2 edge = (frac(slab + .5) - .5) * spacing;
                    float2 aa = max(.001, pWidth * .5);
                    float2 joint = (1 - smoothstep(.009 - aa, .009 + aa, abs(edge))) * (1 - smoothstep(.015, .11, aa));
                    float groove = max(joint.x, joint.y);
                    float tint = (GreeneryHash(floor(slab)) * 2 - 1) * (1 - smoothstep(.08, .4, max(aa.x, aa.y)));
                    half3 concreteTint = (1 - .30 * groove) * (1 + tint * half3(.063,.05,.037));
                    half3 woodTint = half3(1.02,1.02,1.0) * (1.0 - 0.12 * smoothstep(2.0, 19.0, chm));
                    float lawnWeight = id0 == 0 ? w0 : (id1 == 0 ? w1 : 0);
                    half3 lawnTint = half3(1.0,1.0,0.98);
                    float lawnRoughness = .90;
                    UNITY_BRANCH if (lawnWeight > 0)
                    {
                        float meadow = GreeneryNoise(p / 18.0) - .5;
                        float clump = GreeneryNoise(rotated / 3.5) - .5;
                        float clover = (GreeneryNoise(p / .7) - .5) * detailWeight;
                        lawnTint += meadow * half3(.20,.12,.03) + clump * half3(.05,.18,.09)
                                  + clover * half3(-.09,.14,.04);
                        lawnRoughness += .05 * clump - .03 * clover;
                    }
                    float2 perturb;
                    // Explicit gradients keep mip selection stable across divergent material branches.
                    UNITY_BRANCH if (id0 == 0)
                    {
                        albedo = tex2Dgrad(_ArenaGrassTex, p/2.0, dpDx/2.0, dpDy/2.0).rgb * lawnTint * w0;
                        perturb = UnpackNormal(tex2Dgrad(_ArenaGrassNorm, p/2.0, dpDx/2.0, dpDy/2.0)).xy * w0;
                        roughness = lawnRoughness * w0;
                    }
                    else if (id0 == 1)
                    {
                        albedo = tex2Dgrad(_ArenaWoodlandTex, p/2.11, dpDx/2.11, dpDy/2.11).rgb * woodTint * w0;
                        perturb = UnpackNormal(tex2Dgrad(_ArenaWoodlandNorm, p/2.11, dpDx/2.11, dpDy/2.11)).xy * w0;
                        roughness = .93 * w0;
                    }
                    else if (id0 == 2)
                    {
                        albedo = tex2Dgrad(_ArenaGravelTex, p/3.0, dpDx/3.0, dpDy/3.0).rgb * half3(0.98,0.975,0.96) * w0;
                        perturb = UnpackNormal(tex2Dgrad(_ArenaGravelNorm, p/3.0, dpDx/3.0, dpDy/3.0)).xy * w0;
                        roughness = .86 * w0;
                    }
                    else if (id0 == 3)
                    {
                        albedo = ConcreteAlbedo(tex2Dgrad(_ArenaSidewalkTex, p/2.1, dpDx/2.1, dpDy/2.1).rgb) * concreteTint * w0;
                        perturb = (UnpackNormal(tex2Dgrad(_ArenaSidewalkNorm, p/2.1, dpDx/2.1, dpDy/2.1)).xy - .28 * sign(edge) * joint) * w0;
                        roughness = (.78 + .04*tint + .08*groove) * w0;
                    }
                    else
                    {
                        albedo = tex2Dgrad(_ArenaAsphaltTex, p/2.0, dpDx/2.0, dpDy/2.0).rgb * half3(0.96,0.97,0.98) * w0;
                        perturb = UnpackNormal(tex2Dgrad(_ArenaAsphaltNorm, p/2.0, dpDx/2.0, dpDy/2.0)).xy * w0;
                        roughness = .72 * w0;
                    }
                    UNITY_BRANCH if (w1 > 0.02)
                    {
                        UNITY_BRANCH if (id1 == 0)
                        {
                            albedo += tex2Dgrad(_ArenaGrassTex, p/2.0, dpDx/2.0, dpDy/2.0).rgb * lawnTint * w1;
                            perturb += UnpackNormal(tex2Dgrad(_ArenaGrassNorm, p/2.0, dpDx/2.0, dpDy/2.0)).xy * w1;
                            roughness += lawnRoughness * w1;
                        }
                        else if (id1 == 1)
                        {
                            albedo += tex2Dgrad(_ArenaWoodlandTex, p/2.11, dpDx/2.11, dpDy/2.11).rgb * woodTint * w1;
                            perturb += UnpackNormal(tex2Dgrad(_ArenaWoodlandNorm, p/2.11, dpDx/2.11, dpDy/2.11)).xy * w1;
                            roughness += .93 * w1;
                        }
                        else if (id1 == 2)
                        {
                            albedo += tex2Dgrad(_ArenaGravelTex, p/3.0, dpDx/3.0, dpDy/3.0).rgb * half3(0.98,0.975,0.96) * w1;
                            perturb += UnpackNormal(tex2Dgrad(_ArenaGravelNorm, p/3.0, dpDx/3.0, dpDy/3.0)).xy * w1;
                            roughness += .86 * w1;
                        }
                        else if (id1 == 3)
                        {
                            albedo += ConcreteAlbedo(tex2Dgrad(_ArenaSidewalkTex, p/2.1, dpDx/2.1, dpDy/2.1).rgb) * concreteTint * w1;
                            perturb += (UnpackNormal(tex2Dgrad(_ArenaSidewalkNorm, p/2.1, dpDx/2.1, dpDy/2.1)).xy - .28 * sign(edge) * joint) * w1;
                            roughness += (.78 + .04*tint + .08*groove) * w1;
                        }
                        else
                        {
                            albedo += tex2Dgrad(_ArenaAsphaltTex, p/2.0, dpDx/2.0, dpDy/2.0).rgb * half3(0.96,0.97,0.98) * w1;
                            perturb += UnpackNormal(tex2Dgrad(_ArenaAsphaltNorm, p/2.0, dpDx/2.0, dpDy/2.0)).xy * w1;
                            roughness += .72 * w1;
                        }
                    }
                    float2 macroUV = rotated / 30.0 + float2(.37, .61);
                    half3 macroColor = tex2Dgrad(_ArenaMacroTex, macroUV, drDx/30, drDy/30).rgb;
                    half macroLuma = dot(macroColor, half3(.3, .59, .11));
                    half macroTint = lerp(.90, 1.10, macroLuma) + (mid - .5) * .08;
                    float d_bldg = d;
                    albedo *= lerp(0.60, 1.0, smoothstep(-0.5, 1.2, d_bldg)) * macroTint;
                    roughness = clamp(roughness + lerp(-.08, .08, macroLuma) * (1 - lawnWeight), .18, 1);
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
                // ArenaLighting.cginc owns _ArenaPostProcessActive gating.
                return half4(ArenaTonemap(result), 1);
            }
            ENDCG
        }

        Pass
        {
            Tags { "LightMode"="ShadowCaster" }
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vertShadow
            #pragma fragment fragShadow
            #pragma multi_compile_shadowcaster
            #include "UnityCG.cginc"
            #include "GreeneryCommon.cginc"

            struct v2fShadow
            {
                V2F_SHADOW_CASTER;
                float2 region : TEXCOORD1;
                float normalY : TEXCOORD2;
            };

            v2fShadow vertShadow(appdata_base v)
            {
                v2fShadow o;
                o.region = v.vertex.xz;
                o.normalY = UnityObjectToWorldNormal(v.normal).y;
                TRANSFER_SHADOW_CASTER_NORMALOFFSET(o)
                return o;
            }

            float4 fragShadow(v2fShadow i) : SV_Target
            {
                if (abs(i.normalY) > 0.001 && GreeneryDither(i.region) >= ArenaFade(i.region)) clip(-1);
                SHADOW_CASTER_FRAGMENT(i)
            }
            ENDCG
        }
    }
    Fallback Off
}
