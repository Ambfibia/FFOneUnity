using FFOne.Content;
using UnityEngine;

namespace FFOne.World
{
    internal static class NativeParticleEmitter
    {
        internal static ParticleSystem Spawn(ParticleSystem prefab, Transform parent, float scale)
        {
            var system = Object.Instantiate(prefab, parent, false);
            Scale(system, scale);
            return system;
        }

        internal static void Scale(ParticleSystem system, float scale)
        {
            if (scale == 1) return;
            var main = system.main;
            if (main.startSize3D)
            {
                main.startSizeXMultiplier *= scale;
                main.startSizeYMultiplier *= scale;
                main.startSizeZMultiplier *= scale;
            }
            else main.startSizeMultiplier *= scale;
        }

        internal static void ApplyMaterial(ParticleSystem system, Material material, bool steppedPalette,
            bool useSourceTint, bool lateGlow, float accumulationGain = 1)
        {
            var renderer = system.GetComponent<ParticleSystemRenderer>();
            renderer.sharedMaterial = material;
            if (!steppedPalette && !useSourceTint && !lateGlow && accumulationGain == 1) return;

            var properties = new MaterialPropertyBlock();
            // The doubled texture pass treats encoded 0.5 as neutral, before Unity's linear conversion.
            if (useSourceTint) properties.SetVector("_TintColor", material.GetColor("_TintColor"));
            if (lateGlow) properties.SetFloat("_FFLateGlow", 1);
            if (accumulationGain != 1) properties.SetFloat("_LegacyAccumulationGain", accumulationGain);

            // World effects sample their five colour stops in 16 steps. Keep the editable
            // gradient on the prefab as the only source for both rendering paths.
            var color = system.colorOverLifetime;
            if (steppedPalette && color.enabled && color.color.mode == ParticleSystemGradientMode.Gradient)
            {
                var gradient = color.color.gradient;
                properties.SetFloat("_FFSteppedPalette", 1);
                for (int i = 0; i < 5; i++)
                    properties.SetVector("_FFParticleColor" + i, gradient.Evaluate(i * .25f));
            }
            renderer.SetPropertyBlock(properties);
        }

        internal static bool Sample(NativeEffectKey[] keys, float age, float maximumTimer, out Vector3 translation)
        {
            float duration = Mathf.Abs(maximumTimer);
            float time = duration > .000001f ? (maximumTimer < 0 ? age % duration : age) / duration : age;
            int index = 0;
            while (index + 1 < keys.Length && time > keys[index + 1].Time) index++;
            var key = keys[index];
            translation = key.Translation;
            if (index + 1 < keys.Length && time > key.Time)
            {
                var next = keys[index + 1];
                float span = next.Time - key.Time;
                translation = Vector3.Lerp(key.Translation, next.Translation, span <= .000001f ? 1 : (time - key.Time) / span);
            }
            return key.Emit && (maximumTimer <= 0 || age <= maximumTimer);
        }
    }
}
