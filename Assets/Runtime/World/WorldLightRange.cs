using UnityEngine;

namespace FFOne.World
{
    // A tile can contain hundreds of spores. Keep distant caps emissive
    // without filling the light list with sources from the other rooms.
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Light))]
    public sealed class WorldLightRange : MonoBehaviour
    {
        static readonly int Emission = Shader.PropertyToID("_Emission");
        [SerializeField] Light source;
        [SerializeField] Renderer glow;
        [SerializeField, Min(1)] float distance = 55;
        Transform eye;
        float intensity;

        void Awake()
        {
            if (!source) source = GetComponent<Light>();
            float scale = Mathf.Clamp(Mathf.Abs(transform.lossyScale.x), .55f, 1.8f);
            source.range *= scale;
            intensity = source.intensity * scale * scale;
        }

        void OnEnable()
        {
            var camera = WorldStreamer.ViewFor(gameObject.scene);
            eye = camera ? camera.transform : null;
        }

        void LateUpdate()
        {
            float squared = eye ? (transform.position - eye.position).sqrMagnitude : 0;
            float limit = distance * distance;
            if (squared >= limit)
            {
                if (source.enabled) source.enabled = false;
                return;
            }
            float brightness = intensity * Mathf.InverseLerp(limit, limit * .49f, squared);
            // Scene animation can bind its material after Awake and pause offscreen.
            // Sample the shell after Update. Its unanimated emission is 0.5.
            var material = glow ? glow.sharedMaterial : null;
            if (material && material.HasProperty(Emission))
                brightness *= Mathf.Lerp(.4f, 1.6f, material.GetVector(Emission).x);
            if (source.intensity != brightness) source.intensity = brightness;
            if (!source.enabled) source.enabled = true;
        }

        void OnDisable()
        {
            if (source) source.enabled = false;
        }
    }
}
