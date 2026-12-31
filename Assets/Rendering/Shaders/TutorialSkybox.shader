Shader "FFOne/TutorialSkybox"
{
    Properties
    {
        [NoScaleOffset] _FusionStar("Planet Fusion", 2D) = "black" {}
        _FusionStarScale("Planet scale", Float) = 1
        _CloudSpeed("Cloud drift (degrees per second)", Range(-2, 2)) = 0.3
        _Tint("Encoded sky tint", Vector) = (.5,.5,.5,1)
        _FrontTex("Front", 2D) = "white" {}
        _BackTex("Back", 2D) = "white" {}
        _LeftTex("Left", 2D) = "white" {}
        _RightTex("Right", 2D) = "white" {}
        _UpTex("Up", 2D) = "white" {}
        _DownTex("Down", 2D) = "white" {}
    }
    SubShader
    {
        Tags { "Queue"="Background" "RenderType"="Background" "PreviewType"="Skybox" }
        Cull Off ZWrite Off
        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"
        TEXTURE2D(_FrontTex); SAMPLER(sampler_FrontTex);
        TEXTURE2D(_BackTex); SAMPLER(sampler_BackTex);
        TEXTURE2D(_LeftTex); SAMPLER(sampler_LeftTex);
        TEXTURE2D(_RightTex); SAMPLER(sampler_RightTex);
        TEXTURE2D(_UpTex); SAMPLER(sampler_UpTex);
        TEXTURE2D(_DownTex); SAMPLER(sampler_DownTex);
        float4 _FrontTex_ST, _BackTex_ST, _LeftTex_ST, _RightTex_ST, _UpTex_ST, _DownTex_ST;
        TEXTURE2D(_FusionStar); SAMPLER(sampler_FusionStar);
        float _FusionStarScale;
        float _CloudSpeed;
        float4 _Tint;
        float4 _FFWorldFog, _FFWorldDarkness;
        struct Attributes { float4 positionOS : POSITION; float2 uv : TEXCOORD0; };
        struct Varyings { float4 positionCS : SV_POSITION; float2 uv : TEXCOORD0; float3 ray : TEXCOORD1; };
        Varyings Vertex(Attributes input)
        {
            Varyings output;
            // Both skies have the clouds painted across the six connected faces.
            // Rotate the cube as one piece so the edges stay stitched. Project the
            // planet from the resulting world ray to keep it fixed above the horizon.
            float s, c;
            sincos(radians(_CloudSpeed) * _Time.y, s, c);
            float3 sky = input.positionOS.xyz;
            sky.xz = mul(float2x2(c, s, -s, c), sky.xz);
            output.positionCS = TransformObjectToHClip(sky);
            output.uv = input.uv;
            output.ray = TransformObjectToWorldDir(sky, false);
            return output;
        }
        // The source fixed-function texture matrices scale the side faces
        // around their (0,1) pivot. Unity's six-sided skybox ignores these
        // matrices, placing clouds at the horizon instead of the cyan band.
        float2 SideUV(float2 uv, float4 st) { return (uv - float2(0,1)) * st.xy + float2(0,1) + st.zw; }

        half CloudCoverage(half3 paint, float elevation)
        {
            // Both paintings are opaque. Measure the clouds above the clear-sky
            // gradient in the original sRGB palette, before district tinting.
            half clear = lerp(.56, .44, smoothstep(.28, .60, elevation));
            if (_FrontTex_ST.y > 1)
            {
                // The half-height Future faces have a dark violet sky with
                // blue/green clouds and a bright cyan horizon.
                clear = lerp(.37, .26, smoothstep(.22, .53, elevation));
                clear = lerp(.78, clear, smoothstep(.05, .20, elevation));
            }
            return smoothstep(clear, clear + .13, max(paint.g, paint.b));
        }

        float SolarNoise(float2 uv)
        {
            uint2 cell = (uint2)(floor(uv) + 128);
            uint i = cell.x + 256u * cell.y;
            float2 f = smoothstep(0, 1, frac(uv));
            return lerp(lerp(Hash(i), Hash(i + 1u), f.x), lerp(Hash(i + 256u), Hash(i + 257u), f.x), f.y);
        }

        half3 SolarSurface(float2 p, float radius, float aa)
        {
            // Project the patches onto the visible hemisphere. Compress the
            // pattern towards the limb and filter small patches at gameplay FOV.
            float depth = sqrt(saturate(1 - radius * radius));
            float2 uv = p / (1 + depth);
            float2 rotated = mul(float2x2(.8, .6, -.6, .8), uv);
            float fine = 1 - smoothstep(.015, .06, aa);
            float noise = SolarNoise(uv * 10 + 3.2) * .52 + SolarNoise(rotated * 22) * .32
                        + lerp(.5, SolarNoise(uv * 47), fine) * .16;
            float width = .025 + aa * 1.5;
            float patches = .22 * smoothstep(.47 - width, .47 + width, noise)
                          + .14 * smoothstep(.66 - width, .66 + width, noise);

            // Uneven hot regions break up the yellow belt and the cooler poles.
            float2 core = (p - float2(-.25, -.16)) * float2(3.2, 4.4);
            float2 edge = (p - float2(.98, .04)) * float2(7.5, 3.7);
            float2 spot = (p - float2(.63, -.18)) * float2(5, 6);
            float heat = .08 + .25 * p.y - .11 * p.x + .5 * exp2(-5.5 * p.y * p.y)
                       - .27 * smoothstep(.2, .53, p.y) * smoothstep(-.65, 0, p.x)
                       + .62 * Pow4(1 - depth) + patches + .22 * (noise - .5)
                       + .67 * exp2(-dot(core, core)) + .7 * exp2(-dot(edge, edge)) + .53 * exp2(-dot(spot, spot));
            return half3(1, .2 + .8 * saturate(heat * 1.3),
                .018 + .09 * saturate(heat) + .08 * smoothstep(.72, 1.05, heat) + .81 * smoothstep(1.1, 1.34, heat));
        }

        half3 Sun(half3 sky, float3 direction, half clouds)
        {
            // Chord distance in solar radii stays continuous across the cube seams.
            float3 light = _MainLightPosition.xyz;
            float3 delta = (direction - light) / .052;
            float radius = length(delta);
            float aa = max(fwidth(radius) * .55, .003);
            half daylight = (1 - _FFWorldDarkness.y) * saturate(light.y * 10)
                * saturate(Max3(_MainLightColor.r, _MainLightColor.g, _MainLightColor.b));
            UNITY_BRANCH
            if (radius >= 7 || daylight <= 0 || clouds >= 1) return sky;

            float3 right = light.y < .999 ? normalize(float3(light.z, 0, -light.x)) : float3(1, 0, 0);
            float2 p = float2(dot(delta, right), dot(delta, cross(light, right)));
            float rim = max(radius - 1, 0);
            half glow = .4 * exp2(-8 * rim) + .33 * exp2(-28 * rim);
            half warmth = saturate(.52 + .42 * p.y - .28 * p.x);
            half3 haze = sky + (1 - sky) * half3(.1, .08, .055) * exp2(-1.65 * rim);
            half3 lit = lerp(haze, half3(1, .43 + .45 * warmth, .1 + .16 * warmth), glow);
            UNITY_BRANCH
            if (radius < 1 + aa)
                lit = lerp(lit, SolarSurface(p, radius, aa), 1 - smoothstep(1 - aa, 1 + aa, radius));

            // Only translucent cloud edges catch light. The final coverage
            // blend cuts off the disc, its glow and this scattering together.
            lit += half3(.55, .37, .13) * clouds * exp2(-.32 * radius * radius);
            return lerp(sky, lit, daylight);
        }

        half4 Palette(float3 ray, half4 sample)
        {
            half3 paint = LinearToSRGB(sample.rgb);
            half3 sky = SRGBToLinear(saturate(paint * _Tint.rgb * 2));
            float3 direction = normalize(ray);
            // FusionStar is a 10 x 10 plane at (0, 8, 12) relative to the camera,
            // fixed to the world axes. Intersect the sky ray so it never clips terrain.
            float2 uv = (ray.xy * (12 / max(ray.z, .0001)) - float2(0, 8)) / (10 * max(_FusionStarScale, .001)) + .5;
            half4 planet = SAMPLE_TEXTURE2D(_FusionStar, sampler_FusionStar, saturate(uv));
            half mask = ray.z > 0 && all(uv >= 0) && all(uv <= 1) ? planet.a : 0;
            half clouds = CloudCoverage(paint, direction.y);
            half3 background = lerp(Sun(sky, direction, clouds), planet.rgb, mask);
            sky = lerp(background, sky, clouds);

            // A high camera sees the lower sky beyond a finite set of terrain
            // meshes. Match their fog limit before the visible horizon.
            if (_FFWorldFog.a > 0)
            {
                sky = lerp(SRGBToLinear(_FFWorldFog.rgb), sky, smoothstep(0, .18, direction.y));
            }
            return half4(sky, 1);
        }
        half4 Front(Varyings i) : SV_Target { return Palette(i.ray, SAMPLE_TEXTURE2D(_FrontTex,sampler_FrontTex,SideUV(i.uv,_FrontTex_ST))); }
        half4 Back(Varyings i) : SV_Target { return Palette(i.ray, SAMPLE_TEXTURE2D(_BackTex,sampler_BackTex,SideUV(i.uv,_BackTex_ST))); }
        half4 Left(Varyings i) : SV_Target { return Palette(i.ray, SAMPLE_TEXTURE2D(_LeftTex,sampler_LeftTex,SideUV(i.uv,_LeftTex_ST))); }
        half4 Right(Varyings i) : SV_Target { return Palette(i.ray, SAMPLE_TEXTURE2D(_RightTex,sampler_RightTex,SideUV(i.uv,_RightTex_ST))); }
        half4 Up(Varyings i) : SV_Target { return Palette(i.ray, SAMPLE_TEXTURE2D(_UpTex,sampler_UpTex,(_FrontTex_ST.y > 1 ? float2(1-i.uv.y,i.uv.x) : i.uv)*_UpTex_ST.xy+_UpTex_ST.zw)); }
        half4 Down(Varyings i) : SV_Target { return Palette(i.ray, SAMPLE_TEXTURE2D(_DownTex,sampler_DownTex,i.uv*_DownTex_ST.xy+_DownTex_ST.zw)); }
        ENDHLSL
        Pass { HLSLPROGRAM
            #pragma vertex Vertex
            #pragma fragment Front
        ENDHLSL }
        Pass { HLSLPROGRAM
            #pragma vertex Vertex
            #pragma fragment Back
        ENDHLSL }
        Pass { HLSLPROGRAM
            #pragma vertex Vertex
            #pragma fragment Left
        ENDHLSL }
        Pass { HLSLPROGRAM
            #pragma vertex Vertex
            #pragma fragment Right
        ENDHLSL }
        Pass { HLSLPROGRAM
            #pragma vertex Vertex
            #pragma fragment Up
        ENDHLSL }
        Pass { HLSLPROGRAM
            #pragma vertex Vertex
            #pragma fragment Down
        ENDHLSL }
    }
}
