using UnityEngine;
using UnityEngine.VFX;

namespace FFOne.World
{
    [DisallowMultipleComponent]
    [RequireComponent(typeof(VisualEffect))]
    public sealed class WorldAmbientEffect : MonoBehaviour
    {
        [SerializeField] bool requireInfection;
        VisualEffect effect;
        WorldStreamer stream;
        Vector2Int grid;
        Quaternion authoredRotation;
        float authoredRate;
        bool emissionStopped;

        void Awake()
        {
            effect = GetComponent<VisualEffect>();
            authoredRotation = transform.rotation;
            authoredRate = effect.playRate;
        }

        void OnEnable()
        {
            var scene = gameObject.scene;
            if (WorldTileReference.TryParse(scene.name, out grid))
                stream = WorldStreamer.ForScene(scene);
        }

        void LateUpdate()
        {
            // Several neighbours can be loaded. Only the player's tile emits.
            if (!stream || !stream.isActiveAndEnabled || stream.Tutorial || stream.MapNumber != 0 ||
                stream.ParticleQuality < 2 || !SystemInfo.supportsComputeShaders ||
                !string.IsNullOrEmpty(stream.LastError) || WorldTileReference.Grid(stream.Anchor) != grid ||
                !stream.Owns(transform) || requireInfection && !LargeInfectedArea(stream.SurfaceAt(stream.Anchor), stream.Anchor))
            {
                if (effect.enabled) effect.enabled = false;
                return;
            }

            // The graphs simulate in world space within eight metres of their origin.
            var position = stream.Anchor;
            bool restart = !effect.enabled || (position - transform.position).sqrMagnitude > 8 * 8;
            transform.position = position;
            if (!effect.enabled) effect.enabled = true;
            if (restart)
            {
                effect.Reinit();
                emissionStopped = false;
            }
            ApplyWind();
        }

        void ApplyWind()
        {
            var wind = WorldWind.Velocity;
            bool calm = WorldWind.Enabled && wind.sqrMagnitude < .0001f;
            // Only leaves need wind to spawn. Spores keep rising over infected ground.
            if (!requireInfection && emissionStopped != calm)
            {
                if (calm) effect.Stop();
                else effect.Play();
                emissionStopped = calm;
            }
            // Particles remain in world space. Only the force vector in each
            // graph is local, so a change of heading never rotates live leaves.
            if (WorldWind.Enabled)
            {
                var force = requireInfection ? new Vector3(.07f, 0, -.06f) : new Vector3(-.38f, 0, .24f);
                if (wind.sqrMagnitude > .0001f)
                    transform.rotation = Quaternion.AngleAxis(Vector3.SignedAngle(force, wind, Vector3.up), Vector3.up);
                // Both graphs need a running simulation to move and age live particles in a lull.
                effect.playRate = authoredRate * Mathf.Clamp(wind.magnitude * .5f, .5f, 2);
            }
            else
            {
                transform.rotation = authoredRotation;
                effect.playRate = authoredRate;
            }
        }

        internal static bool LargeInfectedArea(SurfaceInfection surface, Vector3 position)
        {
            // The visual cloud spans two four-metre cells in every direction. A single
            // strip can still damage the player, but should not fill the air with spores.
            if (surface == null) return false;
            bool Infected(Vector3 point) => surface.Contains(point) && surface.ExposedAt(point);
            if (!Infected(position)) return false;
            for (int radius = 4; radius <= 8; radius += 4)
            {
                if (!Infected(position + Vector3.right * radius) ||
                    !Infected(position - Vector3.right * radius) ||
                    !Infected(position + Vector3.forward * radius) ||
                    !Infected(position - Vector3.forward * radius)) return false;
            }
            return true;
        }

        void OnDisable()
        {
            stream = null;
            if (effect)
            {
                effect.enabled = false;
                effect.playRate = authoredRate;
                transform.rotation = authoredRotation;
            }
        }
    }
}
