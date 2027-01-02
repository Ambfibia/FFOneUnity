Shader "FFOne/TutorialSkybox"
{
    Properties
    {
        [NoScaleOffset] _FusionStar("Planet Fusion", 2D) = "black" {}
        _FusionStarScale("Planet scale", Float) = 1
        _CloudSpeed("Cloud drift (degrees per second)", Range(-2, 2)) = 0.3
        [HideInInspector] _CycleSun("Moving sun", Vector) = (0,0,0,0)
        [HideInInspector] _CloudMotion("Wind rotation", Vector) = (0,0,0,0)
        [HideInInspector] _Night("Night blend", Float) = 0
        [HideInInspector] _DistrictNight("Night district", Float) = 0
        [HideInInspector] _Flare("Camera motion", Float) = 0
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
        float4 _CycleSun, _CloudMotion;
        float _Night, _DistrictNight, _Flare;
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
            if (dot(_CloudMotion, _CloudMotion) > .5)
                sky += 2 * cross(_CloudMotion.xyz, cross(_CloudMotion.xyz, sky) + _CloudMotion.w * sky);
            else sky.xz = mul(float2x2(c, s, -s, c), sky.xz);
            output.positionCS = TransformObjectToHClip(sky);
            output.uv = input.uv;
            output.ray = TransformObjectToWorldDir(sky, false);
            return output;
        }
        // The source fixed-function texture matrices scale the side faces
        // around their (0,1) pivot. Unity's six-sided skybox ignores these
        // matrices, placing clouds at the horizon instead of the cyan band.
        float2 SideUV(float2 uv, float4 st) { return (uv - float2(0,1)) * st.xy + float2(0,1) + st.zw; }

        // Only the Future sky uses half-height side faces.
        bool IsFutureSky() { return _FrontTex_ST.y > 1; }

        half CloudCoverage(half3 paint, float elevation)
        {
            // Both paintings are opaque. Measure the clouds above the clear-sky
            // gradient in the original sRGB palette, before district tinting.
            half clear = lerp(.56, .44, smoothstep(.28, .60, elevation));
            if (IsFutureSky())
            {
                // The half-height Future faces have a dark violet sky with
                // blue/green clouds and a bright cyan horizon.
                clear = lerp(.37, .26, smoothstep(.22, .53, elevation));
                clear = lerp(.78, clear, smoothstep(.05, .20, elevation));
            }
            half density = max(paint.g, paint.b) - clear;
            half feather = min(.085h, .025h + 1.5h * fwidth(density));
            return smoothstep(-feather, .13h, density);
        }

        float SunRay(float2 p, float angle)
        {
            float2 axis = float2(cos(radians(angle)), sin(radians(angle)));
            float offset = abs(dot(p, float2(-axis.y, axis.x)));
            return step(0, dot(p, axis)) * (1 - smoothstep(0, .03, offset));
        }

        half3 FutureSun(half3 sky, float radius, half clouds)
        {
            // Let the warm light reach thin cloud edges. The coverage blend
            // below still occludes both the core and its glow in dense clouds.
            half3 warmth = SRGBToLinear(half3(255, 231, 197) / 255.0);
            half glow = .96 * exp2(-32 * radius * radius) * (1 - smoothstep(.30, .44, radius));
            half3 haze = lerp(sky, warmth, glow);
            float edge = max(radius - .022, 0);
            half3 sun = lerp(haze, 1, exp2(-540 * edge * edge));
            return sun + (sun - sky) * clouds;
        }

        half3 PresentSun(half3 sky, float3 direction, half clouds, float3 light, float alignment)
        {
            // Project onto the light's tangent plane to keep the ring
            // continuous across skybox faces, independently of the disk.
            float3 up = light.y < .999 ? float3(0, 1, 0) : float3(0, 0, -1);
            float3 right = normalize(cross(up, light));
            float2 p = float2(dot(direction, right), dot(direction, cross(light, right))) / (.15 * alignment);
            float radius = length(p);
            float3 axis = -UNITY_MATRIX_V[2].xyz;
            float facing = dot(axis, light);
            float focus = smoothstep(rsqrt(1 + rcp(UNITY_MATRIX_P._m11 * UNITY_MATRIX_P._m11)), 1, facing);
            float ringRadius = radius / lerp(.55, 1, focus);
            float disk = radius * 1.5;

            half3 pearl = SRGBToLinear(half3(237, 231, 255) / 255.0);
            half3 blue = SRGBToLinear(half3(166, 236, 255) / 255.0);
            half3 core = lerp(1, pearl, smoothstep(.18, .44, disk));
            half scatter = lerp(.30, .92, Max3(sky.r, sky.g, sky.b));
            half3 halo = lerp(sky, blue, scatter * (1 - smoothstep(.64, 1.56, radius)));
            half3 sun = lerp(core, halo, smoothstep(.34, .60, disk));

            half ring = .22 * smoothstep(.87, .99, ringRadius) * (1 - smoothstep(.99, 1.06, ringRadius));
            half rays = .14 * (SunRay(p, 38) + SunRay(p, 198)) * (1 - smoothstep(.58, 1.42, radius))
                + .08 * (SunRay(p, 78) + SunRay(p, 168) + SunRay(p, 239) + SunRay(p, 260) + SunRay(p, 358))
                * (1 - smoothstep(.46, 1, radius));
            // Reflections slide along the camera-to-sun line during a pan.
            float2 lens = float2(dot(axis, right), dot(axis, cross(light, right))) / .15;
            float ghost = length(p - 1.35 * lens);
            float glint = length(p - .65 * lens);
            sun += _Flare * focus * (1 - smoothstep(.96, 1, focus)) * (1 - clouds) *
                (half3(.24,.13,.06) * (1 - smoothstep(.10,.19,ghost))
                + half3(.05,.18,.28) * (1 - smoothstep(.005,.04,abs(glint - .23))));
            return lerp(sun, 1, scatter * (ring + rays * focus));
        }

        half3 Sun(half3 sky, float3 direction, half clouds)
        {
            float3 light = _CycleSun.w > .5 ? _CycleSun.xyz : _MainLightPosition.xyz;
            float alignment = dot(direction, light);
            // The sun clears the horizon before the night palette lifts. Fade
            // the disk, halo and lens reflections together as the sky brightens.
            half visibility = 1 - smoothstep(.15, .375, _Night);
            half daylight = visibility * (1 - _DistrictNight) * saturate(light.y * 10)
                * saturate(Max3(_MainLightColor.r, _MainLightColor.g, _MainLightColor.b));
            half3 result = sky;
            UNITY_BRANCH if (alignment >= .90 && daylight > 0)
            {
                half3 sun = IsFutureSky()
                    ? FutureSun(sky, length(direction - light), clouds)
                    : PresentSun(sky, direction, clouds, light, alignment);
                result = lerp(sky, sun, daylight);
            }
            return result;
        }

        half3 NightSky(float3 direction, half3 sky)
        {
            // Fixed stellar directions keep the stars independent of cloud
            // motion. A spherical lattice avoids a seam on the north axis.
            float3 cell = direction * 105;
            float3 id = floor(cell);
            float hash = frac(sin(dot(id, float3(13.13, 61.2, 37.7))) * 4375.5);
            float star = smoothstep(.92, 1, hash) * (1 - smoothstep(.06, .23, length(frac(cell) - .5)));
            return sky * half3(.035,.05,.11) + half3(.006,.009,.038) + star * half3(.78,.89,1);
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
            UNITY_BRANCH if (_Night > 0)
            {
                half3 night = lerp(NightSky(direction, sky), sky * half3(.06,.09,.18), clouds);
                sky = lerp(sky, night, _Night);
            }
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
        half4 Up(Varyings i) : SV_Target { return Palette(i.ray, SAMPLE_TEXTURE2D(_UpTex,sampler_UpTex,(IsFutureSky() ? float2(1-i.uv.y,i.uv.x) : i.uv)*_UpTex_ST.xy+_UpTex_ST.zw)); }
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
