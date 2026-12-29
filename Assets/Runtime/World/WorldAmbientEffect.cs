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

        void Awake() => effect = GetComponent<VisualEffect>();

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
            if (restart) effect.Reinit();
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
            if (effect) effect.enabled = false;
        }
    }
}
