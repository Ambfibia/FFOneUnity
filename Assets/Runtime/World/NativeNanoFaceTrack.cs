using UnityEngine;

namespace FFOne.World
{
    [DisallowMultipleComponent, RequireComponent(typeof(Animation))]
    internal sealed class NativeNanoFaceTrack : MonoBehaviour
    {
        static readonly int MainTexture = Shader.PropertyToID("_MainTex");
        [SerializeField] SkinnedMeshRenderer face;
        MaterialPropertyBlock properties;
        Texture previous;
        AnimationClip activeClip;

        public void SetNanoFace(AnimationEvent cue)
        {
            if (cue.isFiredByLegacy)
            {
                // During CrossFade the outgoing clip can still send its face-off event.
                var clip = cue.animationState.clip;
                if (cue.time == 0) activeClip = clip;
                if (clip != activeClip) return;
            }
            Apply(cue.objectReferenceParameter as Texture);
        }

        void Apply(Texture texture)
        {
            if (!face || !texture && !previous) return;
            properties ??= new MaterialPropertyBlock();
            face.GetPropertyBlock(properties, 0);
            if (!previous)
            {
                previous = properties.GetTexture(MainTexture);
                if (!previous)
                {
                    var material = face.sharedMaterial;
                    if (material) previous = material.GetTexture(MainTexture);
                }
            }
            properties.SetTexture(MainTexture, texture ? texture : previous);
            face.SetPropertyBlock(properties, 0);
            if (!texture) previous = null;
        }

        void OnDisable()
        {
            Apply(null);
            activeClip = null;
        }
    }
}
