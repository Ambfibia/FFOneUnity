using UnityEngine;

namespace FFOne.World
{
    // A tile can contain hundreds of spores. Keep distant caps emissive
    // without filling the light list with sources from the other rooms.
    [DefaultExecutionOrder(10001)] // Read the room selected by WorldCameraProjection this frame.
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Light))]
    public sealed class WorldLightRange : MonoBehaviour
    {
        static readonly int Emission = Shader.PropertyToID("_Emission");
        [SerializeField] Light source;
        [SerializeField] Renderer glow;
        [SerializeField, Min(1)] float distance = 55;
        [SerializeField] bool scaleWithModel = true;
        internal Renderer Glow => glow;
        internal WorldCameraProjection CaveCamera { get; set; }
        WorldCameraProjection projection;
        Transform eye;
        float intensity;

        void Awake()
        {
            if (!source) source = GetComponent<Light>();
            source.cullingMask &= CameraLayers.WorldMask;
            float scale = scaleWithModel ? Mathf.Clamp(Mathf.Abs(transform.lossyScale.x), .55f, 1.8f) : 1;
            source.range *= scale;
            intensity = source.intensity * scale * scale;
        }

        void OnEnable()
        {
            if (CaveCamera)
            {
                eye = CaveCamera.transform;
                return;
            }
            var camera = WorldStreamer.ViewFor(gameObject.scene);
            eye = camera ? camera.transform : null;
            projection = camera ? camera.GetComponent<WorldCameraProjection>() : null;
            if (projection) source.shadows = LightShadows.None;
        }

        void LateUpdate()
        {
            float squared = eye ? (transform.position - eye.position).sqrMagnitude : 0;
            float limit = distance * distance;
            bool inRoom = CaveCamera is null || CaveCamera && CaveCamera.isActiveAndEnabled && CaveCamera.InCave;
            if (squared >= limit || !inRoom)
            {
                Extinguish();
                return;
            }
            float brightness = intensity * Mathf.InverseLerp(limit, limit * .49f, squared);
            // Scene animation can bind its material after Awake and pause offscreen.
            // Sample the shell after Update. Its unanimated emission is 0.5.
            var material = glow ? glow.sharedMaterial : null;
            if (material && material.HasProperty(Emission))
            {
                // The authored minima are close to zero and usually fall between frames.
                // Only the additive pulse fades. The base mesh retains the cap and stalk.
                float pulse = material.GetVector(Emission).x;
                brightness *= pulse < .5f ? Mathf.InverseLerp(.05f, .5f, pulse) : Mathf.Lerp(.4f, 1.6f, pulse);
            }
            if (source.intensity != brightness) source.intensity = brightness;
            if (brightness <= 0)
            {
                Extinguish();
                return;
            }
            if (!source.enabled) source.enabled = true;
            if (projection) projection.OfferPointShadow(source);
        }

        void Extinguish()
        {
            if (!source || !source.enabled) return;
            if (projection) projection.ReleasePointShadow(source);
            source.enabled = false;
        }

        void OnDisable() => Extinguish();
    }
}
