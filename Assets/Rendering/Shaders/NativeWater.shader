Shader "FFOne/NativeWater"
{
    Properties
    {
        _BumpMap("Water ripples",2D)="bump"{}
        _Shallow("Shallow water",Color)=(.19,.94,.88,1)
        _Deep("Deep water",Color)=(.025,.48,.76,1)
        _DepthRange("Deep colour at (m)", Range(.2,20))=5
        _FoamWidth("Shore foam (m)",Range(.01,2))=.48
        _Sparkle("Glint strength",Range(0,2))=1
        [NoScaleOffset] _FusionMasks("Fusion, bubbles, electricity",2D)="black"{}
        _FusionTint("Encoded Fusion tint",Vector)=(0,1,0,1)
        _BubblesTint("Encoded bubbles tint",Vector)=(1,.976,.208,1)
        _ElectricityTint("Encoded electricity tint",Vector)=(.529,.576,1,1)
        _FusionSize("Fusion pattern scale (m)",Range(2,50))=13
        _ReflectiveColor("Accepted reflective gradient",2D)="white"{}
        _Fresnel("Retained Fresnel",2D)="white"{}
        _Color("Source color",Vector)=(1,1,1,1)
        _HorizonColor("Horizon",Vector)=(.5,.5,.5,1)
        _FoamColor("Foam",Vector)=(1,1,1,1)
        _RefrColor("Retained refraction",Vector)=(1,1,1,1)
        WaveSpeed("Wave speed",Vector)=(1,1,1,1)
        _WaveScale("Wave scale",Float)=.1
        _InfectionPulse("Infection pulse strength",Range(0,1))=0
        _AerialTint("Aerial tint and opacity",Vector)=(1,1,1,0)
        _ReflDistort("Retained reflection distortion",Float)=0
        _RefrDistort("Retained refraction distortion",Float)=0
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent+2" "RenderType"="Transparent" }
        Pass
        {
            // ffWater writes the surface before the waterfall and spray.
            // Without its depth the submerged end of the stream shows through.
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite On
            ColorMask RGB
            Cull Off
            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vertex
            #pragma fragment Fragment
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "WaterClock.hlsl"
            #include "WorldLighting.hlsl"
            TEXTURE2D(_BumpMap); SAMPLER(sampler_BumpMap);
            TEXTURE2D(_FusionMasks); SAMPLER(sampler_FusionMasks);
            TEXTURE2D(_ReflectiveColor); SAMPLER(sampler_ReflectiveColor);
            float4 _FFWorldFog;
            float _FFWorldImmersion;
            CBUFFER_START(UnityPerMaterial)
            float4 _Color,_HorizonColor,_FoamColor,_RefrColor,WaveSpeed,_AerialTint;
            half4 _Shallow, _Deep, _FusionTint, _BubblesTint, _ElectricityTint;
            float _DepthRange, _FoamWidth, _Sparkle, _FusionSize;
            float _WaveScale,_ReflDistort,_RefrDistort,_InfectionPulse;
            CBUFFER_END
            struct Input { float4 position:POSITION; float3 normal:NORMAL; float4 river:TEXCOORD2; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Output
            {
                float4 position : SV_POSITION;
                float3 world : TEXCOORD0;
                float3 normal : TEXCOORD1;
                float2 uvA : TEXCOORD2;
                float2 uvB : TEXCOORD3;
                float2 pattern : TEXCOORD4;
            };
            Output Vertex(Input value)
            {
                UNITY_SETUP_INSTANCE_ID(value);
                Output result; result.world=TransformObjectToWorld(value.position.xyz); result.position=TransformWorldToHClip(result.world);
                result.normal=normalize(TransformObjectToWorldNormal(value.normal));
                // World coordinates keep the pattern continuous across tile boundaries.
                result.pattern = result.world.xz;
                float4 phase = (WaveSpeed * (WaterSeconds() / 20) + result.pattern.xyxy) * _WaveScale;
                // Only generated rivers supply a positive inverse repeat length in UV3.z.
                // Sample both layers along the channel, at slightly different velocities.
                if (value.river.z > 0)
                {
                    float travel = value.river.w * WaterSeconds();
                    result.pattern = float2(value.river.x, value.river.y - travel);
                    phase = float4(result.pattern, value.river.x, value.river.y - travel * .83) * value.river.z * .085;
                }
                result.uvA = phase.xy * float2(.56, .8);
                result.uvB = phase.wz * float2(1.43, 1.17);
                return result;
            }

            float WaterDepth(Output value)
            {
                float2 screen = GetNormalizedScreenSpaceUV(value.position);
                float raw = SampleSceneDepth(screen);
                if (raw <= .000001 || raw >= .999999) return _DepthRange;
                #if !UNITY_REVERSED_Z
                    raw = lerp(UNITY_NEAR_CLIP_VALUE, 1, raw);
                #endif
                // Invert the camera's extended world projection. Eye-space distance
                // alone would shrink the foam to a hairline at grazing angles.
                float3 floorPosition = ComputeWorldSpacePosition(screen, raw, UNITY_MATRIX_I_VP);
                float3 separation = value.world - floorPosition;
                return max(abs(separation.y), length(separation) * .14);
            }

            half Band(half x, half threshold)
            {
                half aa = max(fwidth(x) * .55, .012);
                return smoothstep(threshold - aa, threshold + aa, x);
            }

            float4 FusionPatch(float2 cell)
            {
                float3 h = frac(cell.xyx * float3(.1031, .11369, .13787));
                h += dot(h, h.yzx + 33.33);
                float4 seed = frac((h.xxyy + h.yzzx) * h.zyxx);
                float scale = .8 + .4 * frac(seed.z * 2);
                return float4(seed.xy, (step(.5, seed.zw) * 2 - 1) * scale);
            }

            float3 FusionSample(float2 uv, float4 gradients, float4 tile)
            {
                // XY is a random offset, ZW is signed scale. Only scale changes
                // the footprint, even where neighbouring pixels change patches.
                return SAMPLE_TEXTURE2D_GRAD(_FusionMasks, sampler_FusionMasks, uv * tile.zw + tile.xy,
                    gradients.xy * tile.zw, gradients.zw * tile.zw).rgb;
            }

            float3 FusionLayer(float2 uv, float4 gradients, float4 a, float4 b, float4 c, float3 weights)
            {
                return FusionSample(uv, gradients, a) * weights.x
                     + FusionSample(uv, gradients, b) * weights.y
                     + FusionSample(uv, gradients, c) * weights.z;
            }

            float3 FusionWaterMasks(float2 uv, float clock)
            {
                // Each vertex of an equilateral grid selects a different part of
                // the mask. Adjacent triangles share both samples along their edge.
                float2 grid = float2(uv.x - uv.y * .57735027, uv.y * 1.15470054) * 1.65;
                float2 cell = floor(grid);
                float2 f = frac(grid);
                float upper = step(1, f.x + f.y);
                float2 corner = lerp(f, 1 - f, upper);
                float3 weights = float3(1 - corner.x - corner.y, corner);
                float4 a = FusionPatch(cell + upper);
                float4 b = FusionPatch(cell + float2(1 - upper, upper));
                float4 c = FusionPatch(cell + float2(upper, 1 - upper));
                half activity = smoothstep(.08, .88, dot(weights, float3(a.y, b.y, c.y)));
                weights *= weights;
                weights /= weights.x + weights.y + weights.z;

                // Preserve the contrast of the red channel around its mean in
                // linear space. Drive the arcs from the blended, seamless field.
                float4 gradients = float4(ddx(uv), ddy(uv));
                float2 fusion = FusionLayer(uv + float2(0, clock * .25), gradients, a, b, c, weights).rg;
                fusion.r = .405 + (fusion.r - .405) * rsqrt(dot(weights, weights));
                fusion = LinearToSRGB(saturate(fusion));
                float mass = lerp(.594, fusion.r, .52 + .6 * activity);

                // Compute gradients before branching. Skip six reads once the
                // bubbles and arcs have faded out at grazing angles.
                float2 arcUV = uv - float2(0, clock * .35) + fusion * .65;
                float4 arcGradients = float4(ddx(arcUV), ddy(arcUV));
                float footprint = max(length(gradients.xy), length(gradients.zw));
                half fine = 1 - smoothstep(.018, .09, footprint);
                float2 detail = 0;
                UNITY_BRANCH if (fine > 0)
                {
                    float bubbles = FusionLayer(uv - float2(0, clock * .15), gradients, a, b, c, weights).g;
                    float arcs = FusionLayer(arcUV, arcGradients, a, b, c, weights).b;
                    detail = LinearToSRGB(float2(bubbles, arcs)) * (.2 + activity) * fine;
                }
                return float3(mass, detail);
            }

            half4 Fragment(Output value, FRONT_FACE_TYPE face : FRONT_FACE_SEMANTIC):SV_Target
            {
                // Preserve single-sided rendering on land. Underwater, looking up
                // through the ripples reveals more sky than a grazing angle does.
                bool underside = IS_FRONT_VFACE(face, false, true);
                if (underside && _FFWorldImmersion <= 0) discard;
                // Infinite projection keeps whole neighbouring tiles in the
                // raster pass. Discard water beyond the finite culling plane.
                float eyeDepth = max(-TransformWorldToView(value.world).z, 0);
                float rangeRatio = eyeDepth / _ProjectionParams.z;
                clip(1 - rangeRatio);
                float3 view = normalize(GetCameraPositionWS() - value.world);
                // Both materials share a linear RGBA32 slope map centred at 128.
                half2 wave = SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap, value.uvA).rg * 2 - 1;
                half2 chop = SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap, value.uvB + wave * .002).rg * 2 - 1;
                half2 slope = wave + chop.yx * .56;
                half grazing = 1 - saturate(abs(view.y));
                half fresnel = grazing * grazing;
                float thickness = underside ? _DepthRange : WaterDepth(value);
                half deep = smoothstep(0, _DepthRange, thickness);
                half detail = 1 - smoothstep(35, 155, eyeDepth);
                half flatness = smoothstep(.62, .99, abs(value.normal.y));
                half patches = Band(slope.x + slope.y * .35, .065) - Band(-slope.y, .16);
                half edge = thickness / max(.001, _FoamWidth);
                half lace = abs(wave.x * 2 + chop.y + .22 * sin(edge * 10 - WaterSeconds() * 2));
                half rim = 1 - smoothstep(.055, .15, edge);
                half foam = max(rim, (1 - smoothstep(.32, 1.3, edge)) * Band(lace, .32 + .15 * edge));
                foam *= detail * flatness;
                half3 color;
                half alpha;
                if (_InfectionPulse > 0)
                {
                    // Same packed channels as NativeToon, slowed for a lake-sized sheet.
                    float2 uv = value.pattern / max(.01, _FusionSize);
                    float3 masks = FusionWaterMasks(uv, WaterSeconds() * .23);
                    half pulse = .5 - .5 * cos(WaterSeconds() * 3.14159265);
                    half mass = smoothstep(.32, .94, masks.r);
                    half3 matter = half3(.018, .115, .072) + _FusionTint.rgb * (.11 + .56 * mass);
                    matter += half3(.16, .12, .01) * (Band(masks.r + slope.y * .16 * detail, .61) + patches * (.24 * detail));
                    matter += _BubblesTint.rgb * masks.g + _ElectricityTint.rgb * masks.b * 1.45;
                    matter += half3(.1, .14, .01) * fresnel;
                    matter *= 1 + .11 * _InfectionPulse * pulse;
                    color = SRGBToLinear(saturate(lerp(matter, _BubblesTint.rgb, foam * .9)));
                    alpha = .94;
                }
                else
                {
                    half3 base = lerp(_Shallow.rgb, _Deep.rgb, deep);
                    base *= 1 + .19 * patches * detail;
                    half3 sky = lerp(_HorizonColor.rgb, half3(.51, .88, 1), .57);
                    color = lerp(base, sky, saturate(.55 * fresnel + .13 * patches * detail));
                    // Broad facets and small breaking highlights have different frequencies.
                    half glint = Band(dot(slope, half2(.74, .82)), .33);
                    half2 ripple = SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap,
                        value.uvB * 3.8 - value.uvA.yx * 1.6 + slope * .012).rg * 2 - 1;
                    half sparkle = Band(dot(ripple, half2(.76, .9)) + .38 * chop.y, .33);
                    half flecks = Band(chop.x + wave.y * .65, .34);
                    half shine = (glint * .48 + flecks * .55) * (.42 + fresnel);
                    shine += sparkle * (.52 + .65 * grazing) * (1 - smoothstep(12, 45, eyeDepth));
                    shine = saturate(shine * _Sparkle * detail * flatness);
                    color = lerp(color, half3(.96, 1, .96), shine);
                    color = lerp(color, _FoamColor.rgb * 1.2, foam);
                    color *= WorldSkyAttenuation();
                    alpha = saturate(.54 + .34 * deep + fresnel * .16 + foam + shine);
                }
                alpha *= _Color.a;
                color *= _Color.rgb;
                // In the bridge flyover, the high view sees a deep pool below the skyline.
                // Keep the near-surface wave treatment as the camera descends.
                half aerial = smoothstep(60, 110, GetCameraPositionWS().y - value.world.y) * _AerialTint.a;
                color = lerp(color, color * _AerialTint.rgb, aerial);
                // Neighbour water extends beyond the terrain and culling plane.
                // Match the terrain fog in encoded colour, including the distant waves.
                float depth = eyeDepth * _FFWorldFog.a;
                float transmission = exp(-depth * depth);
                color = SRGBToLinear(lerp(_FFWorldFog.rgb, LinearToSRGB(color), transmission));
                float horizonFade = smoothstep(.85, 1, rangeRatio);
                half opacity = lerp(alpha, 1, aerial) * (1 - horizonFade);
                if (underside)
                {
                    opacity = _FFWorldImmersion * (.26 + .56 * grazing * grazing) * (1 - horizonFade);
                }
                if (opacity <= 0) discard;
                return half4(color, opacity);
            }
            ENDHLSL
        }
    }
}
