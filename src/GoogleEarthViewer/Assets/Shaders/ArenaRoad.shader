Shader "Liftoff/ArenaRoad"
{
    Properties
    {
        _SurfaceKind ("Surface kind", Float) = 0
        _SrcBlend ("SrcBlend", Float) = 1
        _DstBlend ("DstBlend", Float) = 0
        _ZWrite ("ZWrite", Float) = 1
        _ZOffset ("ZOffset", Float) = 0
        _PropColor ("Paint", Color) = (1,1,1,1)
        _PropParams ("Metallic, roughness, emission", Vector) = (0,.7,0,0)
    }
    SubShader
    {
        Tags { "Queue"="Geometry+1" "RenderType"="Opaque" }
        CGINCLUDE
        #include "UnityCG.cginc"
        #include "GreeneryCommon.cginc"
        float _SurfaceKind;
        UNITY_INSTANCING_BUFFER_START(Props)
            UNITY_DEFINE_INSTANCED_PROP(float4, _PropColor)
            UNITY_DEFINE_INSTANCED_PROP(float4, _PropParams)
        UNITY_INSTANCING_BUFFER_END(Props)

        struct appdata
        {
            float4 vertex : POSITION;
            float3 normal : NORMAL;
            float4 tangent : TANGENT;
            float2 uv : TEXCOORD0;
            float2 data : TEXCOORD1;
            float4 color : COLOR;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        void Cutout(float2 p, float2 uv, float bar)
        {
            if (GreeneryDither(p) >= ArenaFade(p)) clip(-1);
            if (_SurfaceKind == 3 && bar < .5) clip(.29 - abs(frac(uv.y/1.02+.5)-.5));
        }
        ENDCG

        Pass
        {
            Tags { "LightMode"="ForwardBase" }
            Blend [_SrcBlend] [_DstBlend]
            ZWrite [_ZWrite]
            Offset [_ZOffset], [_ZOffset]
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fwdbase nolightmap nodirlightmap nodynlightmap novertexlight
            #pragma multi_compile_instancing
            #include "AutoLight.cginc"
            #include "ArenaLighting.cginc"
            half4 _ArenaPbrFlags;

            UNITY_DECLARE_TEX2D(_ArenaAsphaltTex);
            UNITY_DECLARE_TEX2D_NOSAMPLER(_ArenaAsphaltRough);
            sampler2D _ArenaAsphaltNorm;
            UNITY_DECLARE_TEX2D(_ArenaSidewalkTex);
            UNITY_DECLARE_TEX2D_NOSAMPLER(_ArenaSidewalkRough);
            sampler2D _ArenaSidewalkNorm;
            UNITY_DECLARE_TEX2D(_ArenaCurbTex);
            UNITY_DECLARE_TEX2D_NOSAMPLER(_ArenaCurbRough);
            sampler2D _ArenaCurbNorm;
            UNITY_DECLARE_TEX2D(_ArenaGravelTex);
            UNITY_DECLARE_TEX2D_NOSAMPLER(_ArenaGravelRough);
            sampler2D _ArenaGravelNorm;
            UNITY_DECLARE_TEX2D(_ArenaMacroTex);
            UNITY_DECLARE_TEX2D_NOSAMPLER(_ArenaMacroRough);

            struct v2f
            {
                float4 pos : SV_POSITION;
                float3 worldPos : TEXCOORD0;
                float3 normal : TEXCOORD1;
                float4 tangent : TEXCOORD2;
                float4 road : TEXCOORD3;
                float2 region : TEXCOORD4;
                float4 color : COLOR;
                SHADOW_COORDS(5)
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            v2f vert(appdata v)
            {
                UNITY_SETUP_INSTANCE_ID(v);
                v2f o;
                UNITY_INITIALIZE_OUTPUT(v2f,o);
                UNITY_TRANSFER_INSTANCE_ID(v,o);
                o.pos = UnityObjectToClipPos(v.vertex);
                o.worldPos = mul(unity_ObjectToWorld,v.vertex).xyz;
                o.region = mul(_GreeneryWorldToRegion,float4(o.worldPos,1)).xz;
                o.normal = UnityObjectToWorldNormal(v.normal);
                o.tangent = float4(1,0,0,1);
                if (dot(v.tangent.xyz, v.tangent.xyz) > 1e-6)
                    o.tangent = float4(UnityObjectToWorldDir(v.tangent.xyz),v.tangent.w*unity_WorldTransformParams.w);
                o.road = float4(v.uv,v.data);
                o.color = v.color;
                TRANSFER_SHADOW(o);
                return o;
            }

            half3 Working(half3 c)
            {
                #ifdef UNITY_COLORSPACE_GAMMA
                    return c;
                #else
                    return GammaToLinearSpace(c);
                #endif
            }

            float Stripe(float d, float aa)
            {
                return (1-smoothstep(.055-aa,.055+aa,abs(d)))*saturate(.14/aa);
            }

            float PaintCoverage(float2 p, float abrasion, float2 pFwidth)
            {
                float grain = .65*GreeneryNoise(p*28) + .35*GreeneryNoise(p*6.7);
                float holes = smoothstep(.58,.8,grain+.1*abrasion);
                return (.93-.12*abrasion)*(1-holes*saturate(1-pFwidth.x*6-pFwidth.y*6));
            }

            half4 frag(v2f i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                float2 p = i.region, uv = i.road.xy;
                float2 pFwidth = fwidth(p);
                float pFootprint = length(pFwidth);
                half4 propColor = UNITY_ACCESS_INSTANCED_PROP(Props,_PropColor);
                if (_SurfaceKind == 5)
                {
                    float alpha;
                    if (propColor.r > 0.5)
                    {
                        float2 d = abs(uv)-float2(.66,.60);
                        float sdf = length(max(d,0))+min(max(d.x,d.y),0)-.12;
                        alpha = 1-smoothstep(-.08,.22,sdf);
                    }
                    else alpha = 1-smoothstep(0.16, 0.96, length(uv));
                    return half4(0.02,0.025,0.032,alpha * ArenaFade(p) * propColor.a);
                }
                float trailAlpha = 1;
                if (_SurfaceKind != 6) Cutout(p,uv,i.road.z);
                UNITY_LIGHT_ATTENUATION(atten,i,i.worldPos);
                float sunVisibility = _ArenaPbrFlags.w > 0 ? atten : 1;
                float3 n = normalize(i.normal);
                float3 view = normalize(_WorldSpaceCameraPos-i.worldPos);
                half3 baseColor;
                float rough = .78, metallic = 0, emission = 0, ao = 1, paintMask = 1, tar = 0;
                if (_SurfaceKind == 4)
                {
                    baseColor = propColor.rgb;
                    ao = saturate(i.color.a);
                    float4 paramsPbr = UNITY_ACCESS_INSTANCED_PROP(Props,_PropParams);
                    metallic = paramsPbr.x; rough = paramsPbr.y; emission = paramsPbr.z;
                    if (paramsPbr.x < -0.5)
                    {
                        paintMask = saturate(i.road.w);
                        baseColor = lerp(Working(i.color.rgb), propColor.rgb, paintMask);
                        metallic = saturate(i.road.x);
                        rough = clamp(i.road.y, 0.06, 1.0);
                        emission = max(0.0, i.road.z);
                    }
                    if (paramsPbr.w > .5 && paintMask > .5)
                    {
                        float2 steel = float2(p.x+.65*p.y,i.worldPos.y)*24;
                        float zinc = (GreeneryNoise(steel)-.5)*saturate(1-length(fwidth(steel)));
                        baseColor *= 1+.12*zinc;
                        rough += .08*zinc;
                    }
                }
                else
                {
                    float2 m = float2(.8*p.x-.6*p.y,.6*p.x+.8*p.y)/30;
                    float2 q = float2(.35*p.x+.937*p.y,-.937*p.x+.35*p.y)/73;
                    float variation = GreeneryNoise(p/11)-.5;
                    float grime = GreeneryNoise(p*2.6);
                    float3 bump = float3(0,0,1);
                    if (_ArenaPbrFlags.x >= .5)
                    {
                        float3 macro = (UNITY_SAMPLE_TEX2D(_ArenaMacroTex,m).rgb+UNITY_SAMPLE_TEX2D(_ArenaMacroTex,q).rgb)*.5;
                        #ifndef UNITY_COLORSPACE_GAMMA
                            macro = LinearToGammaSpace(macro);
                        #endif
                        variation = dot(macro,float3(.3,.55,.15))-.45;
                        grime = .5*(UNITY_SAMPLE_TEX2D_SAMPLER(_ArenaMacroRough,_ArenaMacroTex,m).r+UNITY_SAMPLE_TEX2D_SAMPLER(_ArenaMacroRough,_ArenaMacroTex,q).r);
                    }
                    if (_SurfaceKind == 6)
                    {
                        float edgeDist = abs(uv.y - 0.5) * 2.0;
                        float fringe = .22*(GreeneryNoise(p * 1.8)-.5)+.14*(GreeneryNoise(p * 6.5)-.5);
                        trailAlpha = (1-smoothstep(.58,1,edgeDist+fringe*edgeDist)) * saturate(i.color.a) * ArenaFade(p);
                        float2 maskUV = GridUV(p * _GreeneryGrid.x + 0.5, _GreeneryGrid.y);
                        if (_ArenaExtraParams.x > 0.5)
                        {
                            float isPark = tex2D(_ArenaExtraTex, maskUV).a;
                            trailAlpha *= smoothstep(0.15, 0.65, isPark);
                        }
                        else trailAlpha *= smoothstep(1.2, 2.5, ArenaDistance(tex2D(_ArenaMaskTex, maskUV).g));
                        if (trailAlpha <= 0.01) clip(-1);
                        baseColor = Working(half3(.56,.52,.45));
                        rough = .88;
                        if (_ArenaPbrFlags.x >= .5)
                        {
                            float2 st = p/3, rot = float2(.8*p.x-.6*p.y,.6*p.x+.8*p.y)/1.65;
                            float mixPebbles = .35+.3*GreeneryNoise(p*.4);
                            baseColor = lerp(UNITY_SAMPLE_TEX2D(_ArenaGravelTex,st).rgb,UNITY_SAMPLE_TEX2D(_ArenaGravelTex,rot).rgb,mixPebbles);
                            float3 detail = UnpackNormal(tex2D(_ArenaGravelNorm,rot));
                            detail.xy = float2(.8*detail.x+.6*detail.y,-.6*detail.x+.8*detail.y);
                            bump = lerp(UnpackNormal(tex2D(_ArenaGravelNorm,st)),detail,mixPebbles);
                            rough = .84+.08*lerp(UNITY_SAMPLE_TEX2D_SAMPLER(_ArenaGravelRough,_ArenaGravelTex,st).r,UNITY_SAMPLE_TEX2D_SAMPLER(_ArenaGravelRough,_ArenaGravelTex,rot).r,mixPebbles);
                        }
                        baseColor *= half3(0.98, 0.975, 0.96)*(1+.08*(1-smoothstep(.05,.8,edgeDist)));
                        bump.xy += (float2(GreeneryNoise(p*23),GreeneryNoise(p*27+8))-.5)*.32*saturate(1-pFootprint*18);
                    }
                    else if (_SurfaceKind == 0)
                    {
                        float width = i.road.z, lanes = floor(i.road.w);
                        float across = (uv.y-.5)*width;
                        // Asphalt shares a region-space frame across overlapping arms and corner fills.
                        float2 st = p/3;
                        baseColor = Working(half3(.225,.235,.25))*(.9+.2*GreeneryNoise(p*6));
                        if (_ArenaPbrFlags.x >= .5)
                        {
                            float2 stA = st;
                            float2 stB = float2(.798636*p.x-.601815*p.y,.601815*p.x+.798636*p.y)/4.35+float2(.37,.61);
                            float blend = smoothstep(.18,.82,GreeneryNoise(p/14.0));
                            baseColor = lerp(UNITY_SAMPLE_TEX2D(_ArenaAsphaltTex,stA).rgb,UNITY_SAMPLE_TEX2D(_ArenaAsphaltTex,stB).rgb,blend);
                            float3 bumpB = UnpackNormal(tex2D(_ArenaAsphaltNorm,stB));
                            bumpB.xy = float2(.798636*bumpB.x+.601815*bumpB.y,-.601815*bumpB.x+.798636*bumpB.y);
                            bump = lerp(UnpackNormal(tex2D(_ArenaAsphaltNorm,stA)),bumpB,blend);
                            rough = lerp(UNITY_SAMPLE_TEX2D_SAMPLER(_ArenaAsphaltRough,_ArenaAsphaltTex,stA).r,UNITY_SAMPLE_TEX2D_SAMPLER(_ArenaAsphaltRough,_ArenaAsphaltTex,stB).r,blend);
                        }
                        float lane = max(1,width/max(1,lanes));
                        float wheel = abs(frac(across/lane+.5)-.5)*lane;
                        float tracks = (1-smoothstep(.09,.32,abs(wheel-abs(.5*lane-.76))))*i.color.g;
                        tracks *= lerp(0.35, 1.0, GreeneryNoise(p * 0.14 + float2(variation, 0))) * lerp(0.5, 1.0, GreeneryNoise(p * 0.8));
                        float oil = smoothstep(.78,.94,GreeneryNoise(p*1.3+variation));
                        float resurfacing = GreeneryNoise(p*.28+.06*grime);
                        float fresh = smoothstep(.68,.73,resurfacing), old = 1-smoothstep(.18,.25,resurfacing);
                        float nearDetail = saturate(1-pFootprint*22);
                        float mineral = GreeneryNoise(p * 26.0) + GreeneryNoise(p * 52.0);
                        float2 gradient = float2(GreeneryNoise(p*26+float2(.35,0))+GreeneryNoise(p*52+float2(.7,0)),
                                                GreeneryNoise(p*26+float2(0,.35))+GreeneryNoise(p*52+float2(0,.7)))-mineral;
                        bump.xy += .68*gradient*nearDetail;
                        float wander = .65*(GreeneryNoise(float2(uv.x*.33,i.color.r*52))-.5)+.05*(grime-.5);
                        float seam = abs(across-.21*width-wander);
                        float aaSeam = max(.006,fwidth(seam));
                        tar = (1-smoothstep(.024-aaSeam,.024+aaSeam,seam))*saturate(.05/aaSeam)
                            * smoothstep(.35,.56,GreeneryNoise(p*.12))*i.color.g;
                        float wear = smoothstep(.35,.5,abs(uv.y-.5))*i.color.b*i.color.g;
                        rough += .065*old-.08*fresh-.07*tracks-.12*oil-.2*tar+.05*(mineral-1)*nearDetail;
                        baseColor *= lerp(half3(.94,.97,1),half3(.7,.77,.85),fresh);
                        baseColor *= 1+.17*old-.12*tracks-.08*wear-.2*oil-.55*tar+.17*(mineral-1)*nearDetail;
                        float aa = max(.008,fwidth(across)*.6);
                        float dash = 1-smoothstep(.34,.36,frac(uv.x/8));
                        bool major = frac(i.road.w) > .25 || lanes >= 4;
                        float yellow = lanes < 2 ? 0 : major ? Stripe(abs(across)-.145,aa) : Stripe(across,aa)*dash;
                        float white = Stripe(abs(across)-width*.5+.26,aa);
                        if (lanes >= 4) white = max(white,Stripe(abs(across)-width*.25,aa)*dash);
                        float coverage = PaintCoverage(p,tracks,pFwidth)*i.color.g;
                        baseColor = lerp(baseColor,Working(half3(0.76,0.56,0.16)),yellow*coverage);
                        baseColor = lerp(baseColor,Working(half3(0.76,0.76,0.72)),white*coverage);
                    }
                    else if (_SurfaceKind == 1)
                    {
                        ao = i.color.a;
                        baseColor = Working(half3(.7,.69,.67));
                        if (_ArenaPbrFlags.x >= .5)
                        {
                            baseColor = UNITY_SAMPLE_TEX2D(_ArenaCurbTex,uv/2.4).rgb*half3(1.0,0.995,0.985);
                            bump = UnpackNormal(tex2D(_ArenaCurbNorm,uv/2.4));
                            rough = UNITY_SAMPLE_TEX2D_SAMPLER(_ArenaCurbRough,_ArenaCurbTex,uv/2.4).r;
                        }
                        float dirt = (1-smoothstep(.5,.82,ao))*(.55+.45*grime);
                        float scuff = smoothstep(.65,.85,GreeneryNoise(uv*float2(.75,12)))*dirt;
                        ao *= 1-.24*dirt;
                        baseColor *= lerp(half3(1,1,1),half3(.68,.59,.5),dirt)*(1-.29*scuff);
                        rough += .12*dirt+.08*scuff;
                    }
                    else if (_SurfaceKind == 2)
                    {
                        float d = ArenaDistance(tex2D(_ArenaMaskTex,GridUV(p*_GreeneryGrid.x+.5,_GreeneryGrid.y)).g);
                        ao = i.color.a*lerp(0.62,1.0,smoothstep(-0.5,1.2,d));
                        baseColor = Working(half3(.57,.59,.61));
                        if (_ArenaPbrFlags.x >= .5)
                        {
                            float2 st = uv/2.1 + variation*.045;
                            half3 concrete = UNITY_SAMPLE_TEX2D(_ArenaSidewalkTex,st).rgb;
                            #ifdef UNITY_COLORSPACE_GAMMA
                                concrete = GammaToLinearSpace(concrete);
                            #endif
                            baseColor = 4.15 * concrete / (1.0 + 3.15 * concrete) * half3(1.0,0.995,0.985);
                            #ifdef UNITY_COLORSPACE_GAMMA
                                baseColor = LinearToGammaSpace(baseColor);
                            #endif
                            bump = UnpackNormal(tex2D(_ArenaSidewalkNorm,st));
                            rough = UNITY_SAMPLE_TEX2D_SAMPLER(_ArenaSidewalkRough,_ArenaSidewalkTex,st).r;
                        }
                        float2 spacing = float2(1.5,1.8), cell = uv/spacing;
                        float2 edge = (frac(cell+.5)-.5)*spacing;
                        float2 aa = max(.001,fwidth(uv)*.5);
                        float2 joint = (1-smoothstep(.009-aa,.009+aa,abs(edge)))*(1-smoothstep(.015,.11,aa));
                        float groove = max(joint.x,joint.y);
                        float slab = (GreeneryHash(floor(cell))*2-1)*(1-smoothstep(.08,.4,max(aa.x,aa.y)));
                        baseColor *= (1-.30*groove)*(1+slab*half3(.063,.05,.037));
                        bump.xy -= .28*sign(edge)*joint;
                        rough += .04*slab+.08*groove;
                    }
                    else
                    {
                        half3 asphalt = _ArenaPbrFlags.x >= .5 ? UNITY_SAMPLE_TEX2D(_ArenaAsphaltTex,p/3).rgb : Working(half3(.225,.235,.25));
                        baseColor = lerp(asphalt,Working(half3(0.76,0.76,0.72)),PaintCoverage(p,grime,pFwidth));
                        rough = .46;
                    }
                    float tint = _SurfaceKind == 0 ? i.color.g : 1;
                    baseColor *= 1+.26*variation+.035*(i.color.r-.5)*tint;
                    rough += .1*(grime-.5);
                    float3 t = i.tangent.xyz;
                    float3 perturb = (_SurfaceKind == 0 || _SurfaceKind == 6)
                        ? mul(float3(bump.x,0,bump.y),(float3x3)_GreeneryWorldToRegion)
                        : t*bump.x+cross(n,t)*i.tangent.w*bump.y;
                    n = normalize(n+.54*perturb);
                }
                #ifdef UNITY_COLORSPACE_GAMMA
                    baseColor = GammaToLinearSpace(baseColor);
                #endif
                rough = _SurfaceKind == 0 ? clamp(rough, 0.55, 0.80) :
                    _SurfaceKind == 6 ? clamp(rough,.84,.92) : clamp(rough, 0.06, 1.0);
                float3 l = _ArenaSunDir.xyz, h = normalize(l+view);
                float nl = saturate(dot(n,l)), nv = saturate(dot(n,view)), nh = saturate(dot(n,h));
                float a2 = rough*rough*rough*rough;
                float den = nh*nh*(a2-1)+1;
                float k = (rough+1)*(rough+1)*.125;
                float3 f0 = lerp(float3(.04,.04,.04),baseColor,metallic);
                float3 f = f0+(1-f0)*pow(max(1e-5, 1-saturate(dot(view,h))),5);
                float3 spec = f*a2/(4*UNITY_PI*den*den*lerp(nv,1,k)*lerp(nl,1,k));
                float3 diffuse = baseColor * (1 - metallic);
                bool isCarGlass = _SurfaceKind == 4 && paintMask < 0.5 && rough < 0.12 && emission < 0.01;
                float iblGain = isCarGlass ? 0.65 : _SurfaceKind == 4 ? 1.0 : _SurfaceKind == 0 ? 0.32 : 0.15;
                float3 lit = diffuse * ArenaEvalHemisphere(n) * .69;
                if (isCarGlass)
                {
                    float fresnel = .08+.92*pow(max(1e-5, 1-nv),5);
                    lit = lerp(lit*.65, ArenaEvalHemisphere(reflect(-view, n)), fresnel)
                        + _ArenaSunColor.rgb*nl*sunVisibility*pow(max(1e-5, nh),512)*.8;
                }
                else
                    lit += (diffuse + spec) * _ArenaSunColor.rgb * nl * sunVisibility;
                lit += ArenaEvalSkyIbl(n, view, rough) * iblGain;
                if (_SurfaceKind == 0)
                {
                    float sheen = 0.32 * pow(max(1e-5, 1 - nv), 4) * (1 - rough);
                    lit += ArenaEvalHemisphere(reflect(-view,n))*sheen*saturate(_ArenaLightingFlags.y)
                        + _ArenaSunColor.rgb*sunVisibility*nl*tar*pow(max(1e-5, nh),180)*.36;
                }
                if (_SurfaceKind == 4 && paintMask > 0.5 && metallic > 0.35 && rough < 0.25)
                {
                    float coatRough = .08;
                    float coatA2 = pow(max(1e-5, coatRough),4);
                    float coatDen = nh*nh*(coatA2-1)+1;
                    float coatK = (coatRough+1)*(coatRough+1)*.125;
                    float coatF = .04+.96*pow(max(1e-5, 1-saturate(dot(view,h))),5);
                    float coat = coatF*coatA2/(4*UNITY_PI*coatDen*coatDen*lerp(nv,1,coatK)*lerp(nl,1,coatK));
                    lit = lit*(1-coatF) + coat*_ArenaSunColor.rgb*nl*sunVisibility + ArenaEvalSkyIbl(n,view,coatRough)*.55;
                }
                half3 c = lit * ao * _EnvTint.rgb * _EnvExposure
                    + baseColor * (ArenaNightFill(_EnvNightAmount) + ArenaHeadlight(i.worldPos) + emission);
                c = ArenaApplyAerialPerspective(c, distance(i.worldPos, _WorldSpaceCameraPos),
                    _EnvFogColor.rgb, _EnvFogParams);
                // ArenaLighting.cginc owns _ArenaPostProcessActive gating.
                return half4(ArenaTonemap(c), trailAlpha);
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
            #pragma multi_compile_instancing

            struct shadowOut
            {
                V2F_SHADOW_CASTER;
                float2 region : TEXCOORD1;
                float3 road : TEXCOORD2;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            shadowOut vertShadow(appdata v)
            {
                UNITY_SETUP_INSTANCE_ID(v);
                shadowOut o;
                UNITY_INITIALIZE_OUTPUT(shadowOut,o);
                UNITY_TRANSFER_INSTANCE_ID(v,o);
                o.region = mul(_GreeneryWorldToRegion,mul(unity_ObjectToWorld,v.vertex)).xz;
                o.road = float3(v.uv,v.data.x);
                TRANSFER_SHADOW_CASTER_NORMALOFFSET(o)
                return o;
            }

            float4 fragShadow(shadowOut i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                if (_SurfaceKind == 5 || _SurfaceKind == 6) clip(-1);
                if (_SurfaceKind == 4 && UNITY_ACCESS_INSTANCED_PROP(Props,_PropColor).a <= 0) clip(-1);
                Cutout(i.region,i.road.xy,i.road.z);
                SHADOW_CASTER_FRAGMENT(i)
            }
            ENDCG
        }
    }
    Fallback Off
}
