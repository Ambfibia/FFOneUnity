Shader "FFOne/WaterFlow"
{
    Properties
    {
        _MainTex("Foam",2D)="white"{}
        _Color("Foam tint and opacity",Color)=(.82,.95,1,.85)
        _FlowColor("Stream",Color)=(.035,.56,.86,.68)
        _RimColor("Turquoise edge",Color)=(.18,.95,1,1)
        [Enum(Waterfall,0,Foam,1,Splash,2)] _Mode("Mode",Float)=0
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent+3" "RenderType"="Transparent" }
        Pass
        {
            // A stream often overlaps a river. Alpha blending keeps its blue core
            // visible against the sky and avoids washing out the two layers.
            Blend SrcAlpha OneMinusSrcAlpha
            ColorMask RGB
            Cull Off
            ZWrite Off
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "WaterClock.hlsl"
            #include "WorldLighting.hlsl"
            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);
            CBUFFER_START(UnityPerMaterial)
            float4 _Color, _FlowColor, _RimColor;
            float _Mode;
            CBUFFER_END
            struct Input { float3 pos:POSITION; float2 uv:TEXCOORD0; float2 flow:TEXCOORD1; };
            struct Output { float4 pos:SV_POSITION; float2 uv:TEXCOORD0; float2 flow:TEXCOORD1; };
            Output Vert(Input v)
            {
                Output o;
                o.uv = v.uv;
                o.flow = v.flow;
                if (_Mode > 1.5 && v.flow.y < 0)
                {
                    float seed = -v.flow.y;
                    float peak = v.pos.y * (.12 + .88 * frac(seed * .7548777));
                    float duration = sqrt(8 * peak / 9.81);
                    float age = frac(seed * .41421356 + WaterSeconds() * abs(v.flow.x) * 3 / max(duration,.05));
                    // Reserve a quarter of the mesh's SprayHeight margin for the stretched quad.
                    float2 drift = float2(frac(seed * .371) - .5, frac(seed * .531) - .15) * float2(1.44,.85) * peak;
                    float3 p = float3(v.pos.x, 4 * peak * age * (1-age), v.pos.z);
                    p.xz += drift * age;
                    float3 view = TransformWorldToView(TransformObjectToWorld(p));
                    // Stretch a drop along the projected tangent, rounding it at the apex.
                    float3 tangent = float3(drift.x, 4 * peak * (1 - 2 * age), drift.y);
                    float2 velocity = TransformWorldToViewDir(TransformObjectToWorldDir(tangent, false)).xy;
                    float2 axis = dot(velocity, velocity) > .00001 ? normalize(velocity) : float2(0,1);
                    float size = (.029 + .087 * frac(seed * .137)) * v.pos.y * length(TransformObjectToWorldDir(float3(0,1,0), false));
                    float2 corner = v.uv * 2 - 1;
                    view.xy += size * (float2(axis.y, -axis.x) * corner.x + axis * corner.y * (1 + abs(2*age-1)));
                    o.pos = mul(UNITY_MATRIX_P, float4(view,1));
                    o.flow.x = smoothstep(0,.35,4 * age * (1-age));
                }
                else o.pos = TransformObjectToHClip(v.pos);
                return o;
            }

            // The foam threshold was tuned on the base alpha. This texture also
            // supplies mip-filtered colour to NativeWorld waterfall surfaces.
            float FoamNoise(float2 uv)
            {
                return SAMPLE_TEXTURE2D_LOD(_MainTex, sampler_MainTex, uv, 0).a;
            }

            half4 Drop(float2 p, float life)
            {
                p.x *= 1 - .24 * p.y;
                float radius = length(p);
                float aa = clamp(fwidth(radius), .04, .48);
                float highlight = 1 - smoothstep(.18, .24 + aa, length(p - float2(-.26,.32)));
                half3 tint = lerp(_RimColor.rgb, _Color.rgb, .34 + .66 * smoothstep(.42,.82,radius));
                float alpha = (1 - smoothstep(.82 - aa, .82 + aa, radius)) * (.66 + highlight * .34);
                return half4(lerp(tint, 1, highlight), alpha * life * _Color.a);
            }

            half4 Impact(float2 uv, float phase)
            {
                // Wrap the foam around the line where the whole sheet meets the pool.
                float2 p = uv * 2 - 1;
                float coarse = FoamNoise(uv * float2(1.47,.66) + float2(phase * .12, -phase * .17));
                float fine = FoamNoise(uv.yx * float2(2.5,1.53) - phase * .26);
                float chop = coarse + fine - .84;
                float x = max(0, abs(p.x) - .37);
                float y = p.y + .041 * sin(p.x * 11 + phase * 4) + .032 * sin(23 * p.x - phase * 2);
                float radius = length(float2(x * 1.45, y));
                float edge = abs(radius - .34 + .21 * chop);
                float ring = 1 - smoothstep(.055,.175,edge);
                float froth = smoothstep(.31,.43, fine + .22 * chop) * ring;
                float crest = radius * 2.85 - phase * 1.37 + .15 * chop;
                float aa = min(.38, fwidth(crest));
                float ripple = 1 - smoothstep(.018, .082 + aa, abs(frac(crest) - .5));
                ripple *= (1 - smoothstep(.11,.38,aa)) * smoothstep(.18,.4,radius) * smoothstep(.27,.47,coarse);
                float fade = (1 - smoothstep(.48,.88,radius)) * (1 - smoothstep(.81,1,abs(p.x)));
                float white = max(froth, ripple);
                half3 tint = lerp(_RimColor.rgb, lerp(_Color.rgb, 1, .62), white);
                return half4(tint, _Color.a * fade * saturate(.1 + .48 * ring + white));
            }

            half4 Flow(Output i)
            {
                float phase = WaterSeconds() * i.flow.x;
                float2 uv = i.uv;
                if (_Mode > 1.5)
                {
                    if (i.flow.y < 0) return Drop(uv * 2 - 1, i.flow.x);
                    return Impact(uv, phase);
                }

                float progress = i.flow.y;
                float width = abs(uv.x * 2 - 1);
                if (_Mode > .5)
                {
                    float clumps = FoamNoise(float2(uv.y - phase * .66, uv.x * .21));
                    float edge = width + .32 * abs(2 * progress - 1) - (clumps - .42);
                    float fade = (1 - smoothstep(.37,.84,edge)) * (1 - smoothstep(.52,1,abs(2 * progress - 1)));
                    return half4(lerp(_RimColor.rgb, _Color.rgb, smoothstep(.28,.5,clumps)),
                        _Color.a * fade * smoothstep(.2,.48,clumps));
                }

                // UV.y is travelled distance, progress is normalized along the whole
                // path. Changing repeat length must not move the lip or the impact.
                float travel = uv.y - phase;
                float side = uv.x + .011 * sin(travel * 13 + uv.x * 8);
                float ribbons = FoamNoise(float2(side * 1.28, travel * .17));
                float glints = FoamNoise(float2(side * 1.83 + .053 * ribbons, (uv.y - phase * 1.24) * .44));
                float edge = 1 - width - .05 * (ribbons - .19);
                float aa = max(.003, fwidth(edge) * .7);
                float rim = 1 - smoothstep(.015,.048 + aa,edge);
                float shade = smoothstep(.36,.43,ribbons) * .6 + smoothstep(.46,.51,ribbons) * .4;
                float churn = smoothstep(.66,.98,progress);
                float streak = smoothstep(.54,.615,lerp(ribbons, glints, .27 + .42 * churn) + .055 * churn);
                float shine = max(streak, rim * smoothstep(.45,.6,glints));
                float gleam = saturate(rim + .28 * shade + .21 * churn);
                half3 tint = lerp(_FlowColor.rgb * (.68 + .32 * shade), _RimColor.rgb, gleam);
                tint = lerp(tint, lerp(_Color.rgb, 1, .6), shine);
                float alpha = lerp(_FlowColor.a, _RimColor.a, max(gleam, shine));
                float fade = smoothstep(-aa, aa, edge) * smoothstep(0,.036,progress) * (1 - smoothstep(.95,1,progress));
                return half4(tint, saturate(_Color.a * alpha * fade));
            }

            half4 Frag(Output i):SV_Target
            {
                half4 color = Flow(i);
                color.rgb *= WorldSkyAttenuation();
                return color;
            }
            ENDHLSL
        }
    }
}
