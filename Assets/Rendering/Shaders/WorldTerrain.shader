Shader "FFOne/WorldTerrain"
{
    Properties
    {
        _Layers("Accepted layer mip array", 2DArray) = "" {}
        _Weights("Accepted control mip array", 2DArray) = "" {}
        _Lightmap("Accepted terrain lightmap", 2D) = "white" {}
        _Metadata("Layer count, render mode, splat distance", Vector) = (0,1,150,0)
        _AnisotropicTaps("Native quality taps", Float) = 4
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" "Queue"="Geometry-100" }
        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"
        TEXTURE2D_ARRAY(_Layers);
        TEXTURE2D_ARRAY(_Weights);
        TEXTURE2D(_Lightmap); SAMPLER(sampler_Lightmap);
        float _FFOneDisableTerrainAnisotropy;
        CBUFFER_START(UnityPerMaterial)
        float4 _LayerScaleMode[17], _LayerSourceSize[17], _LayerTint[17], _WeightSampler[5];
        float4 _Metadata;
        float _AnisotropicTaps;
        CBUFFER_END
        float4 _FFWorldAmbienceLight, _FFWorldFog;
        struct Attributes { float4 positionOS:POSITION; float2 uv:TEXCOORD0; };
        struct Varyings { float4 positionCS:SV_POSITION; float2 uv:TEXCOORD0; float eyeDepth:TEXCOORD1; };
        Varyings Vertex(Attributes input)
        {
            Varyings output;
            float3 world = TransformObjectToWorld(input.positionOS.xyz);
            output.positionCS = TransformWorldToHClip(world);
            output.eyeDepth = max(-TransformWorldToView(world).z, 0);
            output.uv = input.uv;
            return output;
        }
        // frac(uv) places the four taps at most one texel beyond either edge.
        int2 Wrap(int2 coordinate, int2 size)
        {
            return coordinate + (int2)(coordinate < 0) * size - (int2)(coordinate >= size) * size;
        }
        float Lod(float2 uv, float2 size, float lastMip, float bias)
        {
            float footprint = max(length(ddx(uv) * size), length(ddy(uv) * size));
            return clamp(log2(max(footprint, 1)) + bias, 0, lastMip);
        }
        float4 LayerBilinear(uint layer, float2 uv, uint mip, bool fullSlice)
        {
            // Only full slices wrap at the texture boundary. Small legacy
            // tiles are packed in one corner and must wrap at their own edge.
            float4 value = 0;
            UNITY_BRANCH if (fullSlice)
            {
                value = SAMPLE_TEXTURE2D_ARRAY_LOD(_Layers, sampler_LinearRepeat, uv, layer, mip);
            }
            else
            {
                int2 size = max((int2)_LayerSourceSize[layer].xy >> (int)mip, 1);
                float2 texel = frac(uv) * size - .5;
                int2 base = (int2)floor(texel); float2 f = frac(texel);
                float4 a = _Layers.Load(int4(Wrap(base, size), layer, mip));
                float4 b = _Layers.Load(int4(Wrap(base + int2(1,0), size), layer, mip));
                float4 c = _Layers.Load(int4(Wrap(base + int2(0,1), size), layer, mip));
                float4 d = _Layers.Load(int4(Wrap(base + int2(1,1), size), layer, mip));
                value = lerp(lerp(a,b,f.x), lerp(c,d,f.x), f.y);
            }
            return value;
        }
        struct LayerFootprint { float2 uv; float2 tapStep; uint taps; float mip; };
        LayerFootprint LayerCoordinates(uint layer, float2 terrainUv, float2 uvDx, float2 uvDy)
        {
            float2 uv = terrainUv * _LayerScaleMode[layer].xy;
            float4 source = _LayerSourceSize[layer];
            float2 dx = uvDx * _LayerScaleMode[layer].xy, dy = uvDy * _LayerScaleMode[layer].xy;
            float lx = length(dx * source.xy), ly = length(dy * source.xy);
            float2 axis = lx >= ly ? dx : dy;
            float maxTaps = _FFOneDisableTerrainAnisotropy > .5 ? 1 : max(_AnisotropicTaps, 1);
            uint taps = (uint)clamp(round(clamp(max(lx,ly) / max(min(lx,ly),.000001), 1, maxTaps)), 1, maxTaps);
            // Keep fractional LOD when moving across mip transitions. Rounding
            // makes an entire band of the ground change detail in one frame.
            float mip = clamp(log2(max(max(lx,ly) / taps, 1)) + source.w, 0, source.z);
            LayerFootprint result; result.uv=uv; result.tapStep=axis/taps; result.taps=taps; result.mip=mip;
            return result;
        }
        float3 LayerRgb(uint layer, LayerFootprint footprint, uint2 sliceSize)
        {
            bool fullSlice = all((uint2)_LayerSourceSize[layer].xy == sliceSize);
            float3 rgb=0; float first=-.5*(footprint.taps-1);
            uint lo = (uint)floor(footprint.mip);
            uint hi = (uint)ceil(footprint.mip);
            [loop] for (uint tap=0; tap<footprint.taps; tap++)
            {
                float2 uv = footprint.uv + footprint.tapStep * (first + tap);
                float3 value = LayerBilinear(layer, uv, lo, fullSlice).rgb;
                if (lo != hi) value = lerp(value, LayerBilinear(layer, uv, hi, fullSlice).rgb, frac(footprint.mip));
                rgb += value;
            }
            return rgb/footprint.taps*_LayerTint[layer].rgb;
        }
        float4 WeightLoad(uint map, int2 coordinate, int size, uint mip)
        {
            return _Weights.Load(int4(clamp(coordinate, 0, size - 1), map, mip));
        }
        float4 WeightBilinear(uint map, float2 uv, uint mip)
        {
            uint w = 0, h = 0, slices = 0;
            _Weights.GetDimensions(w, h, slices);
            float4 value = 0;
            if (w == (uint)_WeightSampler[map].w && h == w)
            {
                value = SAMPLE_TEXTURE2D_ARRAY_LOD(_Weights, sampler_LinearClamp, uv, map, mip);
            }
            else
            {
                int size = max((int)_WeightSampler[map].w >> (int)mip, 1);
                float2 texel = uv * size - .5; int2 base = (int2)floor(texel); float2 f = frac(texel);
                value = lerp(lerp(WeightLoad(map,base,size,mip), WeightLoad(map,base+int2(1,0),size,mip), f.x),
                    lerp(WeightLoad(map,base+int2(0,1),size,mip), WeightLoad(map,base+int2(1,1),size,mip), f.x), f.y);
            }
            return value;
        }
        float4 Weight(uint map, float2 uv)
        {
            float4 source = _WeightSampler[map];
            float lod = Lod(uv, source.ww, source.y, source.z);
            float4 value = 0;
            if (source.x < .5)
            {
                uint mip = (uint)floor(lod + .5); int size = max((int)source.w >> (int)mip, 1);
                value = WeightLoad(map, (int2)floor(uv * size), size, mip);
            }
            else if (source.x < 1.5)
            {
                value = WeightBilinear(map, uv, (uint)floor(lod + .5));
            }
            else
            {
                uint lo = (uint)floor(lod), hi = (uint)min(lo + 1, source.y);
                value = lerp(WeightBilinear(map,uv,lo), WeightBilinear(map,uv,hi), frac(lod));
            }
            return value;
        }
        float4 Fragment(Varyings input):SV_Target
        {
            // Evaluate derivatives before branching on the per-pixel weights.
            float2 uvDx = ddx(input.uv), uvDy = ddy(input.uv);
            uint w = 0, h = 0, slices = 0;
            _Layers.GetDimensions(w, h, slices);
            uint2 sliceSize = uint2(w, h);
            float3 framebuffer = 0; uint count = (uint)_Metadata.x; uint mode = (uint)(_Metadata.y + .5);
            bool first = false;
            // Preserve the native quartet boundaries and every saturated legacy pass.
            [loop] for (uint group=0; group<count; group+=4)
            {
                if (_LayerScaleMode[group].z < .5)
                {
                    float4 control = Weight(group/4, input.uv); float3 sum = 0;
                    [loop] for (uint layer=group; layer<min(group+4,count); layer++)
                    {
                        float weight = control[layer-group];
                        UNITY_BRANCH if (weight > 0)
                            sum += LayerRgb(layer, LayerCoordinates(layer, input.uv, uvDx, uvDy), sliceSize) * weight;
                    }
                    sum=saturate(sum); framebuffer = first ? saturate(framebuffer+sum) : sum; first=true;
                }
            }
            [loop] for (uint overlay=0; overlay<count; overlay+=4)
            {
                if (_LayerScaleMode[overlay].z > .5)
                {
                    float4 control=Weight(overlay/4,input.uv); float3 sum=0; float alpha=0;
                    [loop] for (uint layer=overlay; layer<min(overlay+4,count); layer++)
                    {
                        float weight=control[layer-overlay];
                        // Mode 1 uses the first layer as the base of the lerp.
                        // Other modes multiply every layer by its weight.
                        UNITY_BRANCH if ((mode==1 && layer==overlay) || weight>0)
                        {
                            float3 rgb=LayerRgb(layer, LayerCoordinates(layer, input.uv, uvDx, uvDy), sliceSize);
                            sum=mode==1 ? (layer==overlay ? rgb : lerp(sum,rgb,weight)) : sum+rgb*weight;
                        }
                        alpha+=weight;
                    }
                    framebuffer=saturate(saturate(sum)*saturate(alpha)+framebuffer*(1-saturate(alpha)));
                }
            }
            float3 lightmap=SAMPLE_TEXTURE2D(_Lightmap,sampler_Lightmap,input.uv).rgb;
            // A baked lightmap supplies local shading. The near-field pass in
            // mode 2 already applies the district light, so tint only once.
            if (mode==1) framebuffer *= lightmap * lerp(1.0, _FFWorldAmbienceLight.rgb, saturate(_FFWorldAmbienceLight.a));
            else if (mode==2)
            {
                float start=_Metadata.z*.8; float width=max(_Metadata.z-start,.0001);
                float fade=saturate((input.eyeDepth-start)/width);
                framebuffer=saturate(framebuffer*lerp(_FFWorldAmbienceLight.rgb,lightmap,fade));
            }
            else framebuffer*=.2;
            float densityDepth=_FFWorldFog.a*input.eyeDepth;
            float fog=_FFWorldFog.a>0 ? 1-exp(-densityDepth*densityDepth) : 0;
            framebuffer=lerp(framebuffer,_FFWorldFog.rgb,fog);
            return float4(SRGBToLinear(framebuffer),1);
        }
        float4 Depth(Varyings input):SV_Target { return 0; }
        ENDHLSL
        Pass
        {
            Name "Native splat compositor"
            Tags { "LightMode"="UniversalForwardOnly" }
            ZWrite On Cull Back
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vertex
            #pragma fragment Fragment
            ENDHLSL
        }
        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode"="DepthOnly" }
            ZWrite On Cull Back ColorMask 0
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vertex
            #pragma fragment Depth
            ENDHLSL
        }
        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            ZWrite On Cull Back ColorMask 0
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vertex
            #pragma fragment Depth
            ENDHLSL
        }
    }
}
