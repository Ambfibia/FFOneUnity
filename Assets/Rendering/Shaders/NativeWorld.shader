Shader "FFOne/NativeWorld"
{
    Properties
    {
        _MainTex("Accepted texture", 2D) = "white" {}
        [NoScaleOffset] _ParallaxMap("Height (B)", 2D) = "white" {}
        _ReliefDepth("Relief depth (metres)", Range(0, .08)) = 0
        _BumpMap("Accepted glow alpha mask", 2D) = "white" {}
        _Color("Source diffuse", Vector) = (0.5,0.5,0.5,1)
        _Emission("Source emission", Vector) = (0,0,0,1)
        _CaveEmission("Cave emission", Vector) = (0,0,0,0)
        _SpecColor("Retained source specular", Vector) = (0,0,0,1)
        _Shininess("Retained source shininess", Float) = 0
        _AmbColor("Source ambient", Vector) = (0,0,0,1)
        _Cutoff("Source alpha reference", Float) = .9
        [HideInInspector] _MainTexRotation("Texture rotation", Float) = 0
        [HideInInspector] _MainTexPivot("Texture pivot", Vector) = (0,0,0,0)
        _MainTexMotion("UV speed XY, frame rate, loop frames", Vector) = (0,0,0,0)
        _MainTexRowKeys("Four-row UV animation frames", Vector) = (0,0,0,0)
        [HideInInspector] _VertexColorAD("Vertex color", Float) = 0
        [HideInInspector] _AmbientEnabled("Fixed function ambient", Float) = 0
        [HideInInspector] _AlphaTest("Alpha test", Float) = 0
        [HideInInspector] _DepthCutout("Separate cutout depth", Float) = 0
        _FoliageWind("Foliage wind response", Range(0, 1)) = 0
        [HideInInspector] _LateDstBlend("Late color destination blend", Float) = 10
        [HideInInspector] _SrcBlend("Source blend", Float) = 1
        [HideInInspector] _DstBlend("Destination blend", Float) = 0
        [HideInInspector] _ZWrite("Depth write", Float) = 1
        [HideInInspector] _Cull("Cull", Float) = 2
        [HideInInspector] _ColorMask("Color writes", Float) = 15
        [HideInInspector] _GlowMask("Legacy glow stage", Float) = 0
        [HideInInspector] _FixedFogMode("Source fog off, scene, black", Float) = 0
        [PerRendererData] _AvatarVisibility("Avatar visibility", Range(0,1)) = 1
        [HideInInspector] _FFObjectRange("Native logical object center and end", Vector) = (0,0,0,0)
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Transparent" }
        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
        #include "WorldShadows.hlsl"
        #include "WorldLighting.hlsl"
        #include "WorldToon.hlsl"
        #include "WorldParallax.hlsl"
        TEXTURE2D(_MainTex); SAMPLER(sampler_MainTex);
        TEXTURE2D(_ParallaxMap);
        TEXTURE2D(_BumpMap); SAMPLER(sampler_BumpMap);
        CBUFFER_START(UnityPerMaterial)
        float4 _MainTex_ST, _MainTexPivot, _MainTexMotion, _MainTexRowKeys, _Color, _Emission, _AmbColor, _CaveEmission;
        float _LateDstBlend, _MainTexRotation, _VertexColorAD, _AmbientEnabled, _AlphaTest, _DepthCutout, _Cutoff, _GlowMask, _FixedFogMode;
        float _AvatarVisibility, _DstBlend, _ZWrite, _ReliefDepth, _FoliageWind;
        CBUFFER_END
        #include "StationMotion.hlsl"
        float4 _FFWorldFog, _FFWorldAmbienceLight, _FFFoliageWind;
        float _FFOneToonObjects;
        UNITY_INSTANCING_BUFFER_START(FFWorldRange)
            UNITY_DEFINE_INSTANCED_PROP(float4, _FFObjectRange)
        UNITY_INSTANCING_BUFFER_END(FFWorldRange)
        struct Attributes { float4 positionOS:POSITION; float3 normalOS:NORMAL; float2 uv:TEXCOORD0; float4 color:COLOR; UNITY_VERTEX_INPUT_INSTANCE_ID };
        struct Varyings { float4 positionCS:SV_POSITION; float2 uv:TEXCOORD0; float4 primary:TEXCOORD1; float eyeDepth:TEXCOORD2; nointerpolation float rangeLevel:TEXCOORD3; float3 positionWS:TEXCOORD4; half3 normalWS:TEXCOORD5; UNITY_VERTEX_OUTPUT_STEREO };
        bool ToonSurface()
        {
            return (_FFOneToonObjects > .5 || _FFOneCelShading > .5)
                && _DstBlend != 1 && _LateDstBlend != 1 && (_ZWrite > .5 || _DepthCutout > .5);
        }
        Varyings Vertex(Attributes input)
        {
            Varyings output;
            UNITY_SETUP_INSTANCE_ID(input);
            UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
            float3 world=TransformObjectToWorld(input.positionOS.xyz);
            if (_FoliageWind > 0)
            {
                // Shrub stems stay planted. Tree crowns share their trunk's pivot.
                float bend = saturate(abs(world.y - GetObjectToWorldMatrix()._m13) * 1.5);
                float phase = dot(world.xz, float2(.63, .37)) + world.y * .48;
                float wave = sin(phase - 2.2 * _Time.y) + .35 * sin(phase * 2.4 - 3.8 * _Time.y);
                world.xz += _FFFoliageWind.xz * (_FoliageWind * bend * (.012 + .009 * wave));
            }
            output.positionWS = world;
            output.positionCS = TransformWorldToHClip(world);
            // A long rail can cross behind the camera. Clamping its back
            // vertices before near-plane clipping brings far fog up to the eye.
            output.eyeDepth=-TransformWorldToView(world).z;
            float4 range=UNITY_ACCESS_INSTANCED_PROP(FFWorldRange,_FFObjectRange);
            output.rangeLevel=range.w>0 ? round(saturate((length(GetCameraPositionWS()-range.xyz)-(range.w-32))/32)*16) : 0;
            float3 normal = normalize(TransformObjectToWorldNormal(input.normalOS));
            output.normalWS = normal;
            // In toon mode the fragment ramp replaces the interpolated diffuse gradient.
            float diffuse = _FFWorldDarkness.x > .5 || ToonSurface() ? .7 : max(dot(normal, normalize(float3(-.89370085,.30901706,.32528046))), 0);
            output.primary = float4(_Color.rgb * diffuse + _Emission.rgb + _AmbColor.rgb * .2 * _AmbientEnabled,_Color.a);
            if (_VertexColorAD > .5) output.primary = float4(input.color.rgb * (diffuse + .2) + _Emission.rgb,input.color.a);
            output.uv = TRANSFORM_TEX(input.uv, _MainTex) + AnimatedOffset();
            float s, c; sincos(radians(_MainTexRotation), s, c);
            float2 v = output.uv - _MainTexPivot.xy;
            output.uv = float2(v.x*c-v.y*s, v.x*s+v.y*c)+_MainTexPivot.xy;
            return output;
        }
        void RangeDither(Varyings input)
        {
            if (_AvatarVisibility < 1)
            {
                float threshold = frac(52.9829189 * frac(dot(floor(input.positionCS.xy), float2(.06711056, .00583715))));
                clip(_AvatarVisibility - max(threshold, .00001));
            }
            if (input.rangeLevel<=0) return;
            clip(15.5-input.rangeLevel);
            uint2 coordinates=(uint2)floor(input.positionCS.xy)%4;
            uint row=coordinates.y==0 ? 0x0a020800u : coordinates.y==1 ? 0x060e040cu : coordinates.y==2 ? 0x09010b03u : 0x050d070fu;
            uint threshold=(row>>(coordinates.x*8))&255u;
            clip(15.5-input.rangeLevel-threshold);
        }
        half4 FixedFog(half4 surface,Varyings input)
        {
            // Some published additive surfaces have no source fog pass. With
            // Blend One One their light must fade to black, even over opaque fog.
            bool additive = _DstBlend == 1;
            if (_FFWorldFog.a<=0 || (_FixedFogMode<.5 && !additive)) return surface;
            float densityDepth=_FFWorldFog.a*max(input.eyeDepth,0);
            float amount=max(1-exp(-densityDepth*densityDepth),saturate(input.rangeLevel/16));
            float3 target=additive || _FixedFogMode>1.5 ? float3(0,0,0) : _FFWorldFog.rgb;
            surface.rgb=SRGBToLinear(lerp(LinearToSRGB(surface.rgb),target,amount));
            return surface;
        }
        static const float SolidAlpha = .9;
        half4 SampleSurface(Varyings input, bool late)
        {
            float2 uv = input.uv;
            UNITY_BRANCH if (_ReliefDepth > 0)
                uv = ReliefUV(TEXTURE2D_ARGS(_ParallaxMap, sampler_MainTex), uv, input.positionWS, _ReliefDepth);
            half4 sample = SAMPLE_TEXTURE2D_GRAD(_MainTex, sampler_MainTex, uv, ddx(input.uv), ddy(input.uv));
            float3 primary=input.primary.rgb; float rgbScale=2;
            // The terrain and legacy vertex colors are lit in encoded space.
            // An unbound environment (e.g. isolated prefab preview) is neutral.
            float3 light=lerp(1.0, _FFWorldAmbienceLight.rgb, saturate(_FFWorldAmbienceLight.a));
            if (_DstBlend != 1 && (_ZWrite > .5 || _DepthCutout > .5))
                light *= WorldShadowTint(input.positionWS);
            float3 source = LinearToSRGB(sample.rgb);
            float3 paint = source;
            if (ToonSurface())
            {
                if (_FFOneCelShading > .5) paint = WorldCelPaint(paint);
                light *= WorldToonTint(SafeNormalize(input.normalWS), input.positionWS, false, _FFOneToonObjects > .5);
            }
            float alpha=sample.a*(_VertexColorAD>.5 ? input.primary.a : 1);
            if (_GlowMask>.5)
            {
                float mask=SAMPLE_TEXTURE2D(_BumpMap,sampler_BumpMap,input.uv).a;
                paint=lerp(paint,source,mask);
                light=lerp(light,1.0,mask);
                primary=lerp(primary,float3(.5,.5,.5),mask); rgbScale=1; alpha=sample.a*input.primary.a;
            }
            if (_AlphaTest > .5 && alpha<=_Cutoff) discard;
            if ((_FFWorldDarkness.y > 0 || _FFWorldDarkness.z > 0) && _DstBlend != 1 && _LateDstBlend != 1)
            {
                half3 normal = SafeNormalize(input.normalWS);
                if (_FFWorldDarkness.x > .5)
                    light = CaveTint(input.positionWS, input.positionCS, normal, _FFWorldDarkness.x) + _CaveEmission.rgb;
                else
                    light += saturate(WorldLocalLight(input.positionWS, input.positionCS, normal, .25h)) * .35;
            }
            // The first pass already wrote solid texels into color and depth.
            // Repainting them after transparents erases nearer energy fences.
            if (_DepthCutout > .5 && _LateDstBlend != 1)
            {
                if (!late && alpha < SolidAlpha) discard;
                if (late && (alpha <= 0 || (_ZWrite > .5 && alpha >= SolidAlpha))) discard;
            }
            return half4(SRGBToLinear(saturate(paint * primary * rgbScale) * light), alpha);
        }
        half4 MainFragment(Varyings input):SV_Target
        {
            if (_LateDstBlend == 1) discard;
            RangeDither(input);
            half4 surface = SampleSurface(input, false);
            return FixedFog(surface,input);
        }
        half4 TransparentFragment(Varyings input):SV_Target
        {
            // Holograms share the late foliage color pass so queue ordering
            // applies to both. Solid leaves still occlude via the depth pass.
            bool glow = _LateDstBlend == 1;
            if (!glow && _DepthCutout < .5) discard;
            RangeDither(input);
            half4 surface = SampleSurface(input, true);
            if (glow) surface.a = 1;
            return FixedFog(surface,input);
        }
        Varyings ShadowVertex(Attributes input)
        {
            Varyings output = Vertex(input);
            output.positionCS = WorldShadowPosition(output.positionWS, TransformObjectToWorldNormal(input.normalOS));
            return output;
        }
        half4 ShadowFragment(Varyings input):SV_Target
        {
            if (_DstBlend == 1 || _LateDstBlend == 1 || (_ZWrite < .5 && _DepthCutout < .5)) discard;
            RangeDither(input);
            if (_DepthCutout > .5 || _AlphaTest > .5 || _DstBlend != 0)
            {
                half alpha = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv).a;
                if (_VertexColorAD > .5) alpha *= input.primary.a;
                if (alpha <= (_AlphaTest > .5 ? _Cutoff : .5)) discard;
            }
            return 0;
        }
        ENDHLSL
        Pass
        {
            Name "Source surface or cutout depth"
            Tags { "LightMode"="UniversalForwardOnly" }
            // Only depth writers own a contour. A glow over terrain must leave its stencil intact.
            Stencil { Ref 1 WriteMask [_ZWrite] Comp Always Pass Replace }
            Blend [_SrcBlend] [_DstBlend]
            ZWrite [_ZWrite]
            Cull [_Cull]
            ColorMask [_ColorMask]
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vertex
            #pragma fragment MainFragment
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_instancing
            ENDHLSL
        }
        Pass
        {
            Name "Source transparent color"
            Tags { "LightMode"="FFCharacterOutline" }
            Blend SrcAlpha [_LateDstBlend]
            ZWrite Off
            Cull [_Cull]
            ColorMask RGB
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vertex
            #pragma fragment TransparentFragment
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_instancing
            ENDHLSL
        }
        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            ZWrite On ColorMask 0 Cull [_Cull]
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex ShadowVertex
            #pragma fragment ShadowFragment
            #pragma multi_compile_instancing
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            ENDHLSL
        }
    }
}
