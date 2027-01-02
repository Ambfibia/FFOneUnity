using FFOne.Content;
using UnityEngine;
using UnityEngine.Rendering;

namespace FFOne.World
{
    // Both gameplay cameras are created at runtime. Keep the temporary profile
    // on the owning camera so changing worlds also releases the active pulse.
    internal sealed class PlayerDamagePulse : MonoBehaviour
    {
        const float Duration = .32f;
        Volume volume;
        VolumeProfile profile;
        GeneratedRenderResources resources;
        DamageOverlayVolume overlay;
        float started;

        internal static PlayerDamagePulse Attach(Camera camera)
        {
            var pulse = camera.gameObject.AddComponent<PlayerDamagePulse>();
            pulse.volume = camera.gameObject.AddComponent<Volume>();
            pulse.volume.isGlobal = true;
            pulse.volume.weight = 0;
            pulse.resources = GeneratedRenderResources.For(camera.gameObject);
            pulse.profile = pulse.resources.Own(pulse.volume.profile);
            pulse.overlay = pulse.resources.Own(pulse.profile.Add<DamageOverlayVolume>(true));
            pulse.enabled = false;
            return pulse;
        }

        internal void Play(AvatarDamage damage)
        {
            overlay.Hit.value = damage == AvatarDamage.Hit ? 1 : 0;
            overlay.Critical.value = damage == AvatarDamage.Critical ? 1 : 0;
            overlay.Infection.value = damage == AvatarDamage.Infection ? 1 : 0;
            started = Time.time;
            volume.weight = 1;
            enabled = true;
        }

        void Update()
        {
            volume.weight = Mathf.SmoothStep(1, 0, (Time.time - started) / Duration);
            if (volume.weight <= 0) enabled = false;
        }

        void OnDisable()
        {
            if (volume) volume.weight = 0;
        }

        void OnDestroy()
        {
            if (volume)
            {
                volume.enabled = false;
                CoreUtils.Destroy(volume);
            }
            if (!resources) return;
            resources.Release(profile);
            resources.Release(overlay);
        }
    }
}
