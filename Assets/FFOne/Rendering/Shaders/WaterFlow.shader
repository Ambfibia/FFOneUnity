Shader "FFOne/WaterFlow"
{
    Properties
    {
        _MainTex("Foam",2D)="white"{}
        _Color("Tint",Color)=(.82,.95,1,.85)
        [Enum(Waterfall,0,Foam,1,Splash,2)] _Mode("Mode",Float)=0
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent+3" "RenderType"="Transparent" }
        Pass
        {
            Blend SrcAlpha One
            Cull Off
            ZWrite Off
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);
            CBUFFER_START(UnityPerMaterial)
            float4 _Color;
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
                    float age = frac(seed * .41421356 + _Time.y * abs(v.flow.x) * 3 / max(duration,.05));
                    float3 p = float3(v.pos.x, 4 * peak * age * (1-age), v.pos.z);
                    p.xz += float2(frac(seed * .371) - .5, frac(seed * .531)) * age * peak;
                    float3 view = TransformWorldToView(TransformObjectToWorld(p));
                    float size = (.025 + .063 * frac(seed * .137)) * v.pos.y * length(TransformObjectToWorldDir(float3(0,1,0), false));
                    view.xy += (v.uv * 2 - 1) * size * float2(1,1 + abs(2*age-1));
                    o.pos = mul(UNITY_MATRIX_P, float4(view,1));
                    o.flow.x = 4 * age * (1-age);
                }
                else o.pos = TransformObjectToHClip(v.pos);
                return o;
            }
            half4 Frag(Output i):SV_Target
            {
                float phase = _Time.y * i.flow.x;
                float2 uv = i.uv;
                float width = abs(uv.x * 2 - 1);
                float fade = 1 - smoothstep(.73,1,width);
                if (_Mode > 1.5)
                {
                    float2 p = uv * 2 - 1;
                    if (i.flow.y < 0)
                        return half4(_Color.rgb, _Color.a * i.flow.x * (1 - smoothstep(.1,1,dot(p,p))));

                    // Distance from the line of impact keeps the fronts broad at the foot.
                    float noise = SAMPLE_TEXTURE2D(_MainTex,sampler_MainTex,uv * float2(4,2) + phase * .21).r;
                    float grain = SAMPLE_TEXTURE2D(_MainTex,sampler_MainTex,uv.yx * float2(3,8) - phase * .35).r;
                    float chop = noise + grain - 1;
                    float edge = max(0, abs(p.x) - .44);
                    float radius = length(float2(edge * 1.5, p.y + .055 * sin(p.x * 9 + phase) + .026 * sin(21*p.x - phase*2)));
                    float envelope = (1 - smoothstep(.55,1,abs(p.x))) * (1 - smoothstep(.18,1,radius));
                    float crest = radius * 4.8 - phase * 1.8 + chop * .32;
                    float aa = min(.3, fwidth(crest));
                    float bands = 1 - smoothstep(.025,.11 + aa,abs(frac(crest)-.5));
                    float ripple = bands * smoothstep(.08,.75,noise + grain * .45) * (1 - aa);
                    float foam = (1 - smoothstep(.025,.29,radius + .12 * chop)) * (.1 + noise * .54 + grain * .45);
                    return half4(_Color.rgb, _Color.a * envelope * (foam + 1.32 * ripple));
                }
                float4 a = SAMPLE_TEXTURE2D(_MainTex,sampler_MainTex,float2(uv.y * .38 - phase,uv.x * 2));
                float4 b = SAMPLE_TEXTURE2D(_MainTex,sampler_MainTex,float2(uv.y * .52 - phase * 1.23,1-uv.x * 3));
                if (_Mode > .5) fade *= (1-width) * (1-abs(i.flow.y*2-1));
                else fade *= smoothstep(0,.045,i.flow.y) * (1 - smoothstep(.83,1,i.flow.y));
                return half4(_Color.rgb * (.1 + a.rgb * .88 + b.rgb * .4), fade * _Color.a * (.14 + a.a * .85 + b.a * .35));
            }
            ENDHLSL
        }
    }
}
