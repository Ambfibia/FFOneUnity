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
        [SerializeField] bool streetLamp;
        [SerializeField] bool shadowless;
        [SerializeField, Range(0, 1)] float flicker;
        [Tooltip("Seconds per flash for static signal lenses. Animated lenses follow their emission track.")]
        [SerializeField, Min(0)] float pulsePeriod;
        [SerializeField, Range(0, 1)] float pulseOffset;
        [SerializeField] Renderer visibleWith;
        [Tooltip("Radius of the visible lens in metres. Zero fades in a distant glow only.")]
        [SerializeField, Min(0)] float lensRadius;
        [Tooltip("Separation of two lenses sharing a single headlight beam.")]
        [SerializeField, Min(0)] float lensSpacing;
        internal Renderer Glow => glow;
        internal WorldCameraProjection CaveCamera { get; set; }
        WorldCameraProjection projection;
        Transform eye;
        float intensity, flickerSeed;
        Color glowColor;
        float glowRadius;
        bool directionalLens;

        void Awake()
        {
            if (!source) source = GetComponent<Light>();
            source.cullingMask &= CameraLayers.WorldMask;
            float scale = scaleWithModel ? Mathf.Clamp(Mathf.Abs(transform.lossyScale.x), .55f, 1.8f) : 1;
            source.range *= scale;
            intensity = source.intensity * scale * scale;
            glowRadius = lensRadius > 0 ? lensRadius * scale : Mathf.Clamp(source.range * .1f, .18f, 1.2f);
            glowColor = source.color.linear;
            directionalLens = source.type == LightType.Spot;
            if (flicker > 0) flickerSeed = Mathf.Repeat(Vector3.Dot(transform.position, new Vector3(.73f, .29f, .51f)), 100);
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
            if (projection || shadowless) source.shadows = LightShadows.None;
        }

        void LateUpdate()
        {
            if (!source || streetLamp && (!projection || !projection.StreetLampsOn) ||
                visibleWith && (!visibleWith.enabled || !visibleWith.gameObject.activeInHierarchy) ||
                (CameraLayers.WorldMask & (1 << gameObject.layer)) == 0)
            {
                Extinguish();
                return;
            }
            var position = transform.position;
            var toEye = eye ? eye.position - position : Vector3.zero;
            float squared = toEye.sqrMagnitude;
            float limit = distance * distance;
            // An unassigned camera marks an outdoor light. A destroyed cave camera must leave its light off.
            var cave = CaveCamera;
            bool inRoom = ReferenceEquals(cave, null) || cave && cave.isActiveAndEnabled && cave.InCave;
            var camera = cave ? cave : projection;
            bool withinView = camera && squared < camera.LightHorizonSquared;
            if (!inRoom || squared >= limit && !withinView)
            {
                Extinguish();
                return;
            }
            float near = Mathf.InverseLerp(limit, limit * .49f, squared);
            float strength = flicker > 0 ? Flicker(WorldSimulationClock.Seconds) : 1;
            if (pulsePeriod > 0) strength *= Pulse(WorldSimulationClock.Seconds);
            // Scene animation can bind its material after Awake and pause offscreen.
            // Sample the shell after Update. Its unanimated emission is 0.5.
            var material = glow ? glow.sharedMaterial : null;
            if (material && material.HasProperty(Emission))
            {
                // The authored minima are close to zero and usually fall between frames.
                // Only the additive pulse fades. The base mesh retains the cap and stalk.
                float pulse = material.GetVector(Emission).x;
                strength *= pulse < .5f ? Mathf.InverseLerp(.05f, .5f, pulse) : Mathf.Lerp(.4f, 1.6f, pulse);
            }
            if (withinView && intensity > 0 && (near < 1 || lensRadius > 0))
            {
                float fade = Mathf.InverseLerp(camera.LightHorizonSquared, camera.LightHorizonSquared * .8f, squared);
                AddGlow(camera.LightGlows, position, toEye, strength * fade * (lensRadius > 0 ? 1 : 1 - near));
            }
            float brightness = intensity * near * strength;
            if (near > 0 && source.intensity != brightness) source.intensity = brightness;
            if (brightness <= 0)
            {
                Extinguish();
                return;
            }
            if (!source.enabled) source.enabled = true;
            if (!shadowless && projection) projection.OfferPointShadow(source);
        }

        void AddGlow(WorldLightGlows glows, Vector3 position, Vector3 toEye, float opacity)
        {
            if (directionalLens)
                opacity *= Mathf.InverseLerp(0, .55f, Vector3.Dot(transform.forward, toEye.normalized));
            if (opacity <= 0) return;
            var color = glowColor;
            color.a = opacity;
            var offset = lensSpacing > 0 ? transform.TransformVector(Vector3.right * (lensSpacing * .5f)) : Vector3.zero;
            glows.Add(position + offset, glowRadius, color);
            if (lensSpacing > 0) glows.Add(position - offset, glowRadius, color);
        }

        internal float Flicker(float time)
        {
            // Combine the slow rise of the fire with quicker irregular flame tips.
            float flame = Mathf.PerlinNoise(time * 2.7f, flickerSeed);
            float sparks = Mathf.PerlinNoise(time * 9.1f, flickerSeed + 7);
            return 1 + flicker * (2 * Mathf.Clamp01(Mathf.Lerp(flame, sparks, .35f)) - 1);
        }

        internal float Pulse(float time)
        {
            float phase = time / pulsePeriod + pulseOffset;
            return .55f + .45f * Mathf.Cos(phase * 2 * Mathf.PI);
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
