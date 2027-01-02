Shader "FFOne/NativeToon"
{
    Properties
    {
        [HideInInspector] _IrisWhite("White iris variant", 2D) = "white" {}
        [HideInInspector] _IrisTint("Custom iris color", Vector) = (0,0,0,0)
        [HideInInspector] _BlinkEyes("Closed eyelids", 2D) = "black" {}
        [HideInInspector] _BlinkBrow("Brow boundary in decal pixels", Vector) = (0,0,0,0)
        [HideInInspector] _BlinkBand("Lid top, eye bottom, left, right", Vector) = (0,0,0,0)
        _MainTex("Texture", 2D) = "white" {}
        [HideInInspector] _MainTexRotation("Texture rotation degrees", Float) = 0
        [HideInInspector] _MainTexPivot("Texture rotation pivot", Vector) = (0,0,0,0)
        _MainTexMotion("UV speed XY, frame rate, loop frames", Vector) = (0,0,0,0)
        _MainTexRowKeys("Four-row UV animation frames", Vector) = (0,0,0,0)
        _MainTexFlipbook("Atlas columns, rows, frames per second, transition", Vector) = (0,0,0,0)
        [HideInInspector] _VertexColorAD("Source ColorMaterial AmbientAndDiffuse", Float) = 0
        _ShaderMap("Original toon ramp", 2D) = "white" {}
        _Color("Encoded palette tint", Vector) = (0.5,0.5,0.5,1)
        _Emission("Encoded emission", Vector) = (0.235,0.235,0.235,1)
        _AmbColor("Encoded ambient", Vector) = (0,0,0,1)
        [HideInInspector] _AmbientEnabled("Fixed function ambient", Float) = 0
        _Comic("Comic surface", Float) = 1
        _Toon("Source toon alpha", Float) = 1
        _AnimatedAlpha("Animated opacity", Range(0,1)) = 1
        [HideInInspector] _SelfLit("Self-lit surface", Float) = 0
        [HideInInspector] _ParticleCard("Unlit texture card", Float) = 0
        [HideInInspector] _ParticleTint("Texture card tint", Vector) = (.5,.5,.5,.5)
        [PerRendererData] _AvatarVisibility("Avatar visibility", Range(0,1)) = 1
        [HideInInspector] _GarmentWaist("Pelvis position and signed garment scale", Vector) = (0,0,0,0)
        [HideInInspector] _SkirtTex("Projected skirt", 2D) = "white" {}
        [HideInInspector] _SkirtTint("Skirt palette correction", Vector) = (0,0,0,0)
        [PerRendererData] _FusionBoss("Fusion boss", Float) = 0
        [PerRendererData] _FFOverhead("Overhead icon", Float) = 0
        [PerRendererData] _RadarMark("Radar target", Float) = 0
        _FusionEffect("Animated Fusion surface", Float) = 0
        _Speed("Fusion scroll speed", Float) = 0
        _BumpMap("Fusion bubbles", 2D) = "black" {}
        _FusionMatter("Packed Fusion Matter masks", Float) = 0
        _FusionTint("Encoded Fusion tint", Vector) = (0,1,0,1)
        _BubblesTint("Encoded bubbles tint", Vector) = (1,.976,.208,1)
        _ElectricityTint("Encoded electricity tint", Vector) = (.529,.576,1,1)
        _InkRim("Inset eye ink", Float) = 0
        _FatFactor("Source deformation", Float) = 0
        _RimColor("Encoded rim color", Vector) = (1,1,1,1)
        _RimPower("Rim power", Float) = 4
        _RimIntensity("Rim intensity", Float) = 0
        _Outline("Outline width", Float) = 0.005
        _OutlineColor("Outline color", Color) = (0,0,0,1)
        [HideInInspector] _SrcBlend("Source blend", Float) = 1
        [HideInInspector] _DstBlend("Destination blend", Float) = 0
        [HideInInspector] _ZWrite("Depth write", Float) = 1
        [HideInInspector] _Cull("Cull", Float) = 2
        [HideInInspector] _OutlineCull("Late pass culling", Float) = 1
        [HideInInspector] _FFLateGlow("Draw glow with late transparent surfaces", Float) = 0
        [HideInInspector] _ColorMask("Color writes", Float) = 15
        [HideInInspector] _Cutoff("Discard alpha at or below", Float) = -1
        [HideInInspector] _FixedFogMode("Source fog off, scene, black", Float) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Opaque" }
        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
        #include "FusionMasks.hlsl"
        #include "WorldShadows.hlsl"
        #include "WorldLighting.hlsl"
        TEXTURE2D(_IrisWhite);
        TEXTURE2D(_BlinkEyes);
        TEXTURE2D(_SkirtTex);
        TEXTURE2D(_MainTex); SAMPLER(sampler_MainTex);
        TEXTURE2D(_BumpMap); SAMPLER(sampler_BumpMap);
        TEXTURE2D(_ShaderMap); SAMPLER(sampler_ShaderMap);
        float _FFOneDisableToon;
        CBUFFER_START(UnityPerMaterial)
        float4 _MainTex_ST;
        float4 _MainTexPivot;
        float4 _MainTexMotion, _MainTexRowKeys, _MainTexFlipbook;
        float _MainTexRotation, _VertexColorAD, _AmbientEnabled;
        half4 _Color, _Emission, _AmbColor, _OutlineColor;
        half4 _RimColor, _FusionTint, _BubblesTint, _ElectricityTint;
        float _FusionEffect, _Speed, _FusionMatter, _AvatarVisibility, _Cutoff, _AnimatedAlpha, _ParticleCard;
        float4 _ParticleTint, _IrisTint, _BlinkBrow, _BlinkBand, _GarmentWaist;
        float4 _SkirtTint, _SkirtRange;
        float4x4 _WorldToSkirt;
        float _Outline, _Comic, _Toon, _InkRim, _FatFactor, _RimPower, _RimIntensity, _FixedFogMode, _DstBlend, _FFLateGlow;
        float _ZWrite, _FusionBoss, _RadarMark, _FFOverhead, _SelfLit;
        CBUFFER_END
        float4 _FFWorldFog;
        float _FFOverheadDimming;
        struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; float2 uv : TEXCOORD0; float4 color : COLOR; };
        struct Varyings { float4 positionCS : SV_POSITION; float3 normalWS : TEXCOORD0; float2 uv : TEXCOORD1; float3 positionWS : TEXCOORD2; float4 primary : TEXCOORD3; float2 fusionUV : TEXCOORD4; };
        #include "StationMotion.hlsl"
        Varyings Vertex(Attributes input)
        {
            Varyings output;
            output.positionWS = TransformObjectToWorld(input.positionOS.xyz + input.normalOS * _FatFactor);
            output.positionCS = TransformWorldToHClip(output.positionWS);
            output.normalWS = TransformObjectToWorldNormal(input.normalOS);
            output.uv = TRANSFORM_TEX(input.uv, _MainTex) + AnimatedOffset();
            float uvSine, uvCosine;
            sincos(radians(_MainTexRotation), uvSine, uvCosine);
            float2 relativeUv = output.uv - _MainTexPivot.xy;
            output.uv = float2(relativeUv.x * uvCosine - relativeUv.y * uvSine,
                relativeUv.x * uvSine + relativeUv.y * uvCosine) + _MainTexPivot.xy;
            float3 light = normalize(GetMainLight().direction);
            float ndotl = dot(normalize(output.normalWS), light);
            float3 view = normalize(GetWorldSpaceViewDir(output.positionWS));
            float ramp = clamp(ndotl + saturate(ndotl + (1 - dot(output.normalWS, view)) * dot(view, -light)), .01, .99);
            output.primary = float4(_Color.rgb * max(ndotl, 0) + _Emission.rgb + _AmbColor.rgb * (.2 * _AmbientEnabled), ramp);
            output.fusionUV = 0;
            if (_FusionEffect > .5)
            {
                // A normal is a direction. Camera translation must not scroll the glow.
                output.fusionUV = TransformWorldToViewDir(output.normalWS).xy;
                output.primary.a = _Color.r + max(ndotl, 0) * _Color.a;
            }
            if (_FusionMatter > .5)
                output.primary.rgb = _Color.rgb * lerp(.35, 1, saturate(ndotl)) + .3;
            // Original ColorMaterial AmbientAndDiffuse replaces material diffuse/ambient
            // with vertex RGB; emission stays independent. Native legacy ambient is .2.
            if (_VertexColorAD > .5)
                output.primary.rgb = input.color.rgb * (max(ndotl, 0) + .2) + _Emission.rgb;
            return output;
        }
        void ApplyWaistDepth(inout Varyings output)
        {
            if (_GarmentWaist.w == 0 || output.positionCS.w <= 0) return;
            // Some high waistbands protrude 5-6 cm through a fitted top. Split the
            // separation between the two fabrics and fade it out past the hips.
            float radius = distance(output.positionWS, _GarmentWaist.xyz) / abs(_GarmentWaist.w);
            float bias = .035 * _GarmentWaist.w * (1 - smoothstep(.22, .33, radius));
            if (bias == 0) return;
            // Change only projected depth, retaining the silhouette, lighting and
            // shadow caster. Use the actual projection for both portraits and gameplay.
            float2 zw = output.positionCS.zw + mul(UNITY_MATRIX_P, float4(0, 0, bias, 0)).zw;
            if (zw.y > 0) output.positionCS.z = zw.x * output.positionCS.w / zw.y;
        }
        Varyings SurfaceVertex(Attributes input)
        {
            Varyings output = Vertex(input);
            ApplyWaistDepth(output);
            return output;
        }
        float4 VisibilityVertex(Attributes input) : SV_POSITION
        {
            // Use the same garment separation as the colour pass. The generic
            // isometric mask's 1 cm tolerance alone cannot cover a raised waistband.
            float4 positionCS = SurfaceVertex(input).positionCS;
            positionCS.z += mul(UNITY_MATRIX_P, float4(0, 0, .01, 0)).z;
            return positionCS;
        }
        half4 VisibilityFragment() : SV_Target { return 1; }
        Varyings OutlineVertex(Attributes input)
        {
            Varyings output = Vertex(input);
            if (_FFLateGlow > .5) return output;
            float4 baseClip = output.positionCS;
            output.positionCS = TransformObjectToHClip(input.positionOS.xyz + input.normalOS * (_FatFactor + _Outline));
            if (_Comic > .5 && _Outline > 0 && baseClip.w > 0 && output.positionCS.w > 0)
            {
                float2 delta = (output.positionCS.xy / output.positionCS.w - baseClip.xy / baseClip.w) * _ScaledScreenParams.xy * .5;
                float width = length(delta);
                delta *= clamp(width, 1.1, 2.0) / max(width, .001);
                output.positionCS.xy = (baseClip.xy / baseClip.w + delta * 2 / _ScaledScreenParams.xy) * output.positionCS.w;
            }
            ApplyWaistDepth(output);
            return output;
        }
        float3 FixedFog(float3 encoded, float3 positionWS)
        {
            // Opaque character materials also need the district haze. Portrait
            // and preview cameras receive zero density from WorldTerrainEnvironment.
            // Fog Off on additive decals keeps black texels neutral. Adding
            // district fog here exposes the whole quad on the Nano Machine.
            if (_FFWorldFog.a <= 0 || (_DstBlend == 1 && _FixedFogMode < .5)) return encoded;
            float eyeDepth = max(-TransformWorldToView(positionWS).z, 0);
            float densityDepth = _FFWorldFog.a * eyeDepth;
            float amount = 1 - exp(-densityDepth * densityDepth);
            float3 target = _FixedFogMode > 1.5 ? float3(0, 0, 0) : _FFWorldFog.rgb;
            return lerp(encoded, target, amount);
        }
        void ApplyAvatarVisibility(float2 pixel)
        {
            if (_AvatarVisibility < 1)
            {
                float threshold = frac(52.9829189 * frac(dot(floor(pixel), float2(.06711056, .00583715))));
                clip(_AvatarVisibility - max(threshold, .00001));
            }
        }
        float2 FrameUV(float2 uv, float frame)
        {
            float2 grid = max(_MainTexFlipbook.xy, 1);
            float row = floor(frame / grid.x);
            return (uv + float2(frame - row * grid.x, fmod(row, grid.y))) / grid;
        }
        half4 SurfaceTexture(float2 uv)
        {
            half4 color = 0;
            if (_MainTexFlipbook.z <= 0)
                color = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv);
            else
            {
                // The atlas starts at the lower left. Fade only during the end of each frame.
                float time = _Time.y * _MainTexFlipbook.z;
                float blend = saturate(1 - (1 - frac(time)) / max(_MainTexFlipbook.w, .0001));
                half4 current = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, FrameUV(uv, floor(time)));
                half4 next = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, FrameUV(uv, floor(time) + 1));
                color = lerp(current, next, .5 - .5 * cos(PI * blend));
            }
            return color;
        }
        #if defined(FFONE_SKIRT_PROJECTION)
        StructuredBuffer<float4> _SkirtPanels;
        bool ProjectSkirt(float3 positionWS, out float2 uv)
        {
            uv = 0;
            float3 p = mul(_WorldToSkirt, float4(positionWS, 1)).xyz;
            float radiusSquared = dot(p.xy, p.xy);
            if (p.z < 0 || p.z > _SkirtRange.y || radiusSquared > _SkirtRange.w) return false;
            // Only a protruding fragment crosses the fabric on the way to the
            // axis. Test the actual hem instead of interpolating a vertex mask.
            float3 ray = float3(-p.xy, 0);
            float nearest = .65;
            [loop] for (int i = 0; i < (int)_SkirtRange.x; i += 4)
            {
                float4 a = _SkirtPanels[i];
                float4 b = _SkirtPanels[i + 1];
                float3 c = _SkirtPanels[i + 2].xyz;
                if (p.z < min(a.z, min(b.z, c.z)) || p.z > max(a.z, max(b.z, c.z))) continue;
                float3 first = b.xyz - a.xyz;
                float3 second = c - a.xyz;
                float3 h = cross(ray, second);
                float det = dot(first, h);
                if (abs(det) < 1e-8) continue;
                float3 offset = p - a.xyz;
                float3 q = cross(offset, first);
                float u = dot(offset, h) / det;
                float v = dot(ray, q) / det;
                float t = dot(second, q) / det;
                if (u < 0 || v < 0 || u + v > 1 || t < 0 || t >= nearest) continue;
                float4 bc = _SkirtPanels[i + 3];
                uv = float2(a.w, b.w) * (1 - u - v) + bc.xy * u + bc.zw * v;
                nearest = t;
            }
            return nearest < .65 && nearest * nearest * radiusSquared <= _SkirtRange.z;
        }
        #endif
        half4 ShadeSurface(Varyings input)
        {
            ApplyAvatarVisibility(input.positionCS.xy);
            float scroll = _Time.x * _Speed * _FusionEffect;
            half4 baseColor = SurfaceTexture(input.uv + float2(0, scroll));
            Light light = GetMainLight();
            float3 normal = normalize(input.normalWS);
            float ndotl = dot(normal, normalize(light.direction));
            half4 ramp = SAMPLE_TEXTURE2D(_ShaderMap, sampler_ShaderMap, float2(input.primary.w, 0.5));
            // FFOneClient legacy_model_base.wgsl: calculate cel bands in the encoded art palette.
            float3 encoded = LinearToSRGB(baseColor.rgb);
            #if defined(FFONE_SKIRT_PROJECTION)
            float2 clothUV;
            if (ProjectSkirt(input.positionWS, clothUV))
                encoded = LinearToSRGB(SAMPLE_TEXTURE2D(_SkirtTex, sampler_MainTex, clothUV).rgb) * _SkirtTint.rgb;
            #endif
            // The authored black and white variants differ only in the iris.
            // Interpolate in the same color space as the cel combiner.
            if (_IrisTint.a > .5)
            {
                float3 white = LinearToSRGB(SAMPLE_TEXTURE2D(_IrisWhite, sampler_MainTex, input.uv).rgb);
                encoded = lerp(encoded, white, _IrisTint.rgb);
            }
            if (_BlinkBrow.x > 0)
            {
                // Face decals use top-left artwork coordinates. Clear the open
                // lashes up to the original brow, excluding the donor's brows.
                float2 pixel = float2(frac(input.uv.x), 1 - frac(input.uv.y)) * 256;
                float edge = max(_BlinkBrow.y, _BlinkBrow.z - _BlinkBrow.w * abs(pixel.x - _BlinkBrow.x));
                half4 lids = SAMPLE_TEXTURE2D(_BlinkEyes, sampler_MainTex, input.uv);
                if (pixel.y >= edge && pixel.y < _BlinkBand.y && pixel.x >= _BlinkBand.z && pixel.x < _BlinkBand.w)
                {
                    baseColor.a = lids.a * step(_BlinkBand.x, pixel.y);
                    encoded = LinearToSRGB(lids.rgb);
                }
            }
            float3 color;
            if (_ParticleCard > .5)
                color = encoded * _ParticleTint.rgb * 2;
            else if (_FusionEffect > .5)
            {
                // Both secondary maps are additive colour stages in the D3D9 gamma combiner.
                float3 bubbles = SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap, input.uv - float2(0, scroll)).rgb;
                float3 glow = SAMPLE_TEXTURE2D(_ShaderMap, sampler_ShaderMap, input.fusionUV + float2(scroll, 0)).rgb;
                color = saturate(encoded * input.primary.rgb * 2) + LinearToSRGB(bubbles) + LinearToSRGB(glow);
                baseColor.a = saturate(baseColor.a * input.primary.a * 2);
            }
            else if (_FusionMatter > .5)
            {
                float3 masks = SampleFusionMasks(TEXTURE2D_ARGS(_MainTex, sampler_MainTex), input.uv, _Time.y);
                float3 viewNormal = normalize(TransformWorldToViewDir(normal));
                float3 matter = masks.r * _FusionTint.rgb + masks.g * _BubblesTint.rgb * .5;
                matter += saturate(viewNormal.y * 2 - .6) * float3(.6,.45,.24);
                matter *= input.primary.rgb * 1.25;
                color = matter + masks.b * _ElectricityTint.rgb;
                baseColor.a = _Color.a;
            }
            else if (_Comic > .5 && _FFOneDisableToon < .5)
            {
                float3 base = saturate(encoded * _Color.rgb * 2);
                float aa = max(fwidth(ndotl), .015);
                float shade = 1 - smoothstep(.25 - aa, .25 + aa, ndotl);
                float deep = 1 - smoothstep(-.50 - aa, -.50 + aa, ndotl);
                color = lerp(lerp(base, base * float3(.94, .86, 1), shade),
                    base * float3(.72, .55, .88) + float3(.075, .045, .20) * .12, deep);
                float facing = dot(normal, normalize(GetWorldSpaceViewDir(input.positionWS)));
                float rim = pow(1 - saturate(facing), _RimPower);
                float rimAa = max(fwidth(rim), .02);
                color += _RimColor.rgb * smoothstep(.55 - rimAa, .55 + rimAa, rim)
                    * min(_RimIntensity, 1) * smoothstep(.20, .30, ndotl) * .08;
                if (_InkRim > .5)
                {
                    float edgeAa = max(fwidth(facing), .015);
                    color *= smoothstep(.48 - edgeAa, .48 + edgeAa, facing);
                }
            }
            else if (_Toon > .5 && _FFOneDisableToon < .5)
            {
                // The source toon program modulates RGB as well as alpha by its ramp.
                // Eye decals use the separate directional/emissive surface below.
                color = encoded * _Color.rgb * ramp.rgb * 2;
                float facing = dot(normal, normalize(GetWorldSpaceViewDir(input.positionWS)));
                color += _RimColor.rgb * pow(1 - saturate(facing), _RimPower) * _RimIntensity;
            }
            else color = encoded * input.primary.rgb * 2;
            if (_SelfLit < .5 && _FFOverhead < .5 && _ZWrite > .5 && _DstBlend != 1 && _ParticleCard < .5 && _FFLateGlow < .5)
                color *= WorldShadowTint(input.positionWS);
            // Preserve a hint of cel shading without darkening the texture in caves or at night.
            if (_SelfLit > .5)
                color = lerp(color, encoded * _Color.rgb * 2, .75) * 1.12;
            // Overhead markers use the speech palette instead of receiving world darkness twice.
            else if (_FFOverhead > .5)
                color = saturate(color) * (1 - _FFOverheadDimming);
            else if (_ParticleCard < .5 && _DstBlend != 1 && _FFWorldDarkness.x > .5)
            {
                // Character palettes already contain highlights. Keep their detail
                // when the room uses extra exposure for dark scenery.
                half3 tint = CaveTint(input.positionWS, input.positionCS, normal, 1);
                if (_FusionBoss > .5)
                {
                    half rim = 1 - saturate(dot(normal, GetWorldSpaceNormalizeViewDir(input.positionWS)));
                    half3 lime = half3(.66h, 1, .16h);
                    color = color * max(tint, lime * .87h) + lime * (.10h + .54h * rim * rim);
                }
                else color *= tint;
            }
            else if (_ParticleCard < .5 && _DstBlend != 1)
            {
                half3 illumination = lerp(1, half3(.12h,.19h,.29h), _FFWorldDarkness.w);
                if (_DstBlend == 0 || _FFWorldDarkness.w > 0)
                    illumination += saturate(WorldLocalLight(input.positionWS, input.positionCS, normal, 0)) * .35;
                color *= illumination;
            }
            if (_RadarMark > .5 && _ParticleCard < .5)
            {
                half pulse = .5h + .5h * sin(_Time.y * 5);
                color.gb *= .82h - .42h * pulse;
                color.r += .32h + .48h * pulse;
            }
            float alpha = _Toon > .5 ? saturate(baseColor.a * _Color.a * ramp.a * 2) : baseColor.a;
            alpha = saturate(alpha * _AnimatedAlpha * (_ParticleCard > .5 ? 2 : 1));
            if (alpha <= _Cutoff || (_GarmentWaist.w > 0 && alpha <= 0)) discard;
            return half4(SRGBToLinear(FixedFog(saturate(color), input.positionWS)), alpha);
        }
        half4 Fragment(Varyings input) : SV_Target
        {
            if (_FFLateGlow > .5) discard;
            return ShadeSurface(input);
        }
        half4 OutlineFragment(Varyings input) : SV_Target
        {
            // Depthless additive cards share the foliage colour pass, after
            // its queue 2900 edges. A zero source alpha preserves the target.
            if (_FFLateGlow > .5) return half4(ShadeSurface(input).rgb, 0);
            ApplyAvatarVisibility(input.positionCS.xy);
            clip((_FFOneDisableToon < .5 ? _Outline : 0) - 0.000001);
            float3 encoded = LinearToSRGB(_OutlineColor.rgb);
            if (_Comic > .5) encoded = max(encoded, float3(.075, .045, .20));
            return half4(SRGBToLinear(FixedFog(encoded, input.positionWS)), _OutlineColor.a);
        }
        Varyings ShadowVertex(Attributes input)
        {
            Varyings output = Vertex(input);
            output.positionCS = WorldShadowPosition(output.positionWS, output.normalWS);
            return output;
        }
        half4 ShadowFragment(Varyings input) : SV_Target
        {
            if (_ZWrite < .5 || _DstBlend == 1 || _ParticleCard > .5 || _FFLateGlow > .5) discard;
            ApplyAvatarVisibility(input.positionCS.xy);
            half alpha = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex,
                input.uv + float2(0, _Time.x * _Speed * _FusionEffect)).a;
            if (_FusionMatter > .5) alpha = _Color.a;
            if (_Toon > .5) alpha = saturate(alpha * _Color.a * 2);
            if (alpha * _AnimatedAlpha <= (_Cutoff >= 0 ? _Cutoff : .5)) discard;
            return 0;
        }
        ENDHLSL
        Pass
        {
            Name "Surface"
            Tags { "LightMode"="UniversalForwardOnly" }
            Stencil { Ref 0 WriteMask 3 Comp Always Pass Replace }
            Blend [_SrcBlend] [_DstBlend]
            ZWrite [_ZWrite]
            Cull [_Cull]
            ColorMask [_ColorMask]
            HLSLPROGRAM
            #pragma vertex SurfaceVertex
            #pragma fragment Fragment
            #pragma multi_compile_local_fragment _ FFONE_SKIRT_PROJECTION
            #pragma target 4.5 FFONE_SKIRT_PROJECTION
            #pragma multi_compile_fragment _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _CLUSTER_LIGHT_LOOP
            ENDHLSL
        }
        Pass
        {
            Name "Outline"
            Tags { "LightMode"="FFCharacterOutline" }
            Blend [_SrcBlend] [_DstBlend]
            ZWrite [_ZWrite]
            Cull [_OutlineCull]
            HLSLPROGRAM
            #pragma vertex OutlineVertex
            #pragma fragment OutlineFragment
            ENDHLSL
        }
        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            ZWrite On ColorMask 0 Cull [_Cull]
            HLSLPROGRAM
            #pragma vertex ShadowVertex
            #pragma fragment ShadowFragment
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            ENDHLSL
        }
        Pass
        {
            Name "PlayerVisibility"
            Tags { "LightMode"="FFPlayerVisibility" }
            ZWrite Off ZTest LEqual Cull Off ColorMask G
            HLSLPROGRAM
            #pragma vertex VisibilityVertex
            #pragma fragment VisibilityFragment
            ENDHLSL
        }
    }
}
