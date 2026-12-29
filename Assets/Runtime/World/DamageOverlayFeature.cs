using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace FFOne.World
{
    public sealed class DamageOverlayFeature : FullScreenPassRendererFeature
    {
        static readonly int Weights = Shader.PropertyToID("_DamageWeights");
        Material instance;

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            // Portrait, inventory and minimap cameras also render while the player takes damage.
            if (renderingData.cameraData.cameraType != CameraType.Game ||
                !renderingData.cameraData.camera.CompareTag("MainCamera") || !passMaterial) return;
            var overlay = VolumeManager.instance.stack.GetComponent<DamageOverlayVolume>();
            if (!overlay || !overlay.active) return;
            var weights = new Vector4(overlay.Hit.value, overlay.Critical.value, overlay.Infection.value, 0);
            if (weights.sqrMagnitude == 0) return;

            // The URP pass captures the material when enqueued. Keep the serialized
            // material untouched and never write per-frame values into the asset.
            var template = passMaterial;
            if (!instance) instance = new Material(template) { hideFlags = HideFlags.HideAndDontSave };
            instance.SetVector(Weights, weights);
            passMaterial = instance;
            try { base.AddRenderPasses(renderer, ref renderingData); }
            finally { passMaterial = template; }
        }

        protected override void Dispose(bool disposing)
        {
            CoreUtils.Destroy(instance);
            instance = null;
            base.Dispose(disposing);
        }
    }
}
