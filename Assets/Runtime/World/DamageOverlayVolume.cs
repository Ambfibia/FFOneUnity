using System;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace FFOne.World
{
    [Serializable, VolumeComponentMenu("FFOne/Damage Overlay")]
    [SupportedOnRenderPipeline(typeof(UniversalRenderPipelineAsset))]
    public sealed class DamageOverlayVolume : VolumeComponent
    {
        public ClampedFloatParameter Hit = new(0, 0, 1);
        public ClampedFloatParameter Critical = new(0, 0, 1);
        public ClampedFloatParameter Infection = new(0, 0, 1);
    }
}
