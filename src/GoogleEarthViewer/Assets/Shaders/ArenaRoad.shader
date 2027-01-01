Shader "Liftoff/ArenaRoad"
{
    Properties
    {
        _SurfaceKind ("Surface kind", Float) = 0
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
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fwdbase
            #pragma multi_compile_instancing
            #include "AutoLight.cginc"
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

            sampler2D _ArenaAsphaltTex, _ArenaAsphaltNorm, _ArenaAsphaltRough;
            sampler2D _ArenaSidewalkTex, _ArenaSidewalkNorm, _ArenaSidewalkRough;
            sampler2D _ArenaCurbTex, _ArenaCurbNorm, _ArenaCurbRough;
            sampler2D _ArenaMacroTex, _ArenaMacroRough;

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

            half4 frag(v2f i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                float2 p = i.region, uv = i.road.xy;
                Cutout(p,uv,i.road.z);
                UNITY_LIGHT_ATTENUATION(atten,i,i.worldPos);
                float sunVisibility = _ArenaPbrFlags.w > 0 ? atten : 1;
                float3 n = normalize(i.normal);
                float3 view = normalize(_WorldSpaceCameraPos-i.worldPos);
                half3 baseColor;
                float rough = .78, metal = 0, emission = 0, ao = 1;
                if (_SurfaceKind == 4)
                {
                    baseColor = UNITY_ACCESS_INSTANCED_PROP(Props,_PropColor).rgb;
                    float3 paramsPbr = UNITY_ACCESS_INSTANCED_PROP(Props,_PropParams).xyz;
                    metal = paramsPbr.x; rough = paramsPbr.y; emission = paramsPbr.z;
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
                        float3 macro = (tex2D(_ArenaMacroTex,m).rgb+tex2D(_ArenaMacroTex,q).rgb)*.5;
                        #ifndef UNITY_COLORSPACE_GAMMA
                            macro = LinearToGammaSpace(macro);
                        #endif
                        variation = dot(macro,float3(.3,.55,.15))-.45;
                        grime = .5*(tex2D(_ArenaMacroRough,m).r+tex2D(_ArenaMacroRough,q).r);
                    }
                    if (_SurfaceKind == 0)
                    {
                        float width = i.road.z, lanes = floor(i.road.w);
                        float across = (uv.y-.5)*width;
                        float2 st = width > 0 ? float2(uv.x,across)/3+i.color.r : p/3;
                        baseColor = Working(half3(.225,.235,.25))*(.9+.2*GreeneryNoise(p*6));
                        if (_ArenaPbrFlags.x >= .5)
                        {
                            baseColor = tex2D(_ArenaAsphaltTex,st).rgb;
                            bump = UnpackNormal(tex2D(_ArenaAsphaltNorm,st));
                            rough = tex2D(_ArenaAsphaltRough,st).r;
                        }
                        float lane = max(1,width/max(1,lanes));
                        float wheel = abs(frac(across/lane+.5)-.5)*lane;
                        float tracks = (1-smoothstep(.09,.32,abs(wheel-abs(.5*lane-.76))))*i.color.g;
                        rough -= .22*tracks;
                        float wear = smoothstep(.35,.5,abs(uv.y-.5))*i.color.b;
                        baseColor *= 1-.09*tracks-.09*wear-.14*smoothstep(.82,.95,GreeneryNoise(p*3+variation));
                        float aa = max(.008,fwidth(across)*.6);
                        float dash = 1-smoothstep(.34,.36,frac(uv.x/8));
                        bool major = frac(i.road.w) > .25 || lanes >= 4;
                        float yellow = major ? Stripe(abs(across)-.145,aa) : Stripe(across,aa)*dash;
                        float white = Stripe(abs(across)-width*.5+.26,aa);
                        if (lanes >= 4) white = max(white,Stripe(abs(across)-width*.25,aa)*dash);
                        baseColor = lerp(baseColor,Working(half3(.97,.74,.18)),yellow*i.color.g);
                        baseColor = lerp(baseColor,Working(half3(.88,.88,.84)),white*i.color.g);
                    }
                    else if (_SurfaceKind == 1)
                    {
                        ao = i.color.a;
                        baseColor = Working(half3(.7,.69,.67));
                        if (_ArenaPbrFlags.x >= .5)
                        {
                            baseColor = tex2D(_ArenaCurbTex,uv/2.4).rgb*half3(.98,1,1.02);
                            bump = UnpackNormal(tex2D(_ArenaCurbNorm,uv/2.4));
                            rough = tex2D(_ArenaCurbRough,uv/2.4).r;
                        }
                    }
                    else if (_SurfaceKind == 2)
                    {
                        float d = ArenaDistance(tex2D(_ArenaMaskTex,GridUV(p*_GreeneryGrid.x+.5,_GreeneryGrid.y)).g);
                        ao = i.color.a*lerp(.56,1,smoothstep(0,1.6,d));
                        baseColor = Working(half3(.67,.66,.64))*(.86+.14*smoothstep(0,.016,abs(frac(uv.x/1.5)-.5)));
                        if (_ArenaPbrFlags.x >= .5)
                        {
                            float2 st = uv/1.8 + variation*.045;
                            baseColor = tex2D(_ArenaSidewalkTex,st).rgb*half3(.97,1,1.035);
                            bump = UnpackNormal(tex2D(_ArenaSidewalkNorm,st));
                            rough = tex2D(_ArenaSidewalkRough,st).r;
                        }
                    }
                    else
                    {
                        baseColor = Working(half3(.94,.94,.91))*(.96-.14*grime+.08*GreeneryNoise(p*12));
                        rough = .46;
                    }
                    baseColor *= 1+.26*variation+.035*(i.color.r-.5);
                    rough += .1*(grime-.5);
                    float3 t = i.tangent.xyz;
                    n = normalize(n+.54*(t*bump.x+cross(n,t)*i.tangent.w*bump.y));
                }
                #ifdef UNITY_COLORSPACE_GAMMA
                    baseColor = GammaToLinearSpace(baseColor);
                #endif
                rough = clamp(rough,.08,1);
                float3 l = SunDirection(), h = normalize(l+view);
                float nl = saturate(dot(n,l)), nv = saturate(dot(n,view)), nh = saturate(dot(n,h));
                float a2 = rough*rough*rough*rough;
                float den = nh*nh*(a2-1)+1;
                float k = (rough+1)*(rough+1)*.125;
                float3 f0 = lerp(float3(.04,.04,.04),baseColor,metal);
                float3 f = f0+(1-f0)*pow(max(1e-5, 1-saturate(dot(view,h))),5);
                float3 spec = f*a2/(4*UNITY_PI*den*den*lerp(nv,1,k)*lerp(nl,1,k));
                half3 sun = Palette(_ArenaSunColor,half3(1,.94,.85))*(1-saturate(_EnvNightAmount));
                float3 diffuse = baseColor*(1-metal);
                float3 lit = diffuse*SkyLight(n)*.69 + (diffuse+spec)*sun*nl*sunVisibility;
                if (max(_ArenaPbrFlags.z,_ArenaLightingFlags.y) > .5)
                    lit += SkyLight(reflect(-view,n))*(f0+(1-f0)*pow(max(1e-5, 1-nv),5))*(1-.8*rough);
                lit *= ao;
                #ifdef UNITY_COLORSPACE_GAMMA
                    lit = LinearToGammaSpace(lit);
                    baseColor = LinearToGammaSpace(baseColor);
                #endif
                half3 c = Filmic(lit*GreeneryLighting(i.worldPos)+baseColor*emission);
                if (_EnvFogParams.z > 0 && _EnvFogParams.y > 0)
                    c = lerp(c,_EnvFogColor.rgb,GreeneryFogAmount(distance(i.worldPos,_WorldSpaceCameraPos))*_EnvFogParams.z);
                return half4(c,1);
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
                if (_SurfaceKind == 4 && UNITY_ACCESS_INSTANCED_PROP(Props,_PropColor).a <= 0) clip(-1);
                Cutout(i.region,i.road.xy,i.road.z);
                SHADOW_CASTER_FRAGMENT(i)
            }
            ENDCG
        }
    }
    Fallback Off
}
