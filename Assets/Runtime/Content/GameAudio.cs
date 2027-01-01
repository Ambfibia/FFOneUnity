using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Audio;
using UnityEngine.Pool;

namespace FFOne.Content
{
    internal enum AudioBus { SFX, UI, Voice, Ambience, Music }

    internal static class GameAudio
    {
        static readonly Dictionary<AudioBus, AudioMixerGroup> groups = new();
        static AudioMixer mixer;

        static AudioMixer Mixer
        {
            get
            {
                if (!mixer) mixer = Resources.Load<AudioMixer>("FFOneAudio");
                if (!mixer) throw new InvalidOperationException("Missing FFOneAudio mixer");
                return mixer;
            }
        }

        internal static AudioSource AddSource(GameObject owner, AudioBus bus = AudioBus.SFX)
        {
            if (!groups.TryGetValue(bus, out var group) || !group)
            {
                // FindMatchingGroups also returns child buses (UI lives under SFX).
                string name = bus.ToString();
                group = Mixer.FindMatchingGroups(name).Single(candidate => candidate.name == name);
                groups[bus] = group;
            }
            var source = owner.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.outputAudioMixerGroup = group;
            return source;
        }

        // The third-person listener can travel several metres in one camera turn.
        // Distance for centered cues is measured by the caller from the avatar.
        internal static AudioSource AddCenteredSource(GameObject owner, AudioBus bus)
        {
            var source = AddSource(owner, bus);
            source.spatialBlend = 0;
            source.dopplerLevel = 0;
            return source;
        }

        // A pool belongs to one hierarchy and mixer bus. Never transfer a playing
        // source to another actor, or carry a clip reference past its content lease.
        internal static ObjectPool<AudioSource> CreatePool(Transform owner, AudioBus bus, bool centered)
        {
            AudioSource Create()
            {
                var child = new GameObject(centered ? "Centered audio" : "World audio");
                child.transform.SetParent(owner, false);
                return centered ? AddCenteredSource(child, bus) : AddSource(child, bus);
            }

            return new ObjectPool<AudioSource>(Create,
                source => source.enabled = true,
                source =>
                {
                    source.Stop();
                    source.clip = null;
                    source.enabled = false;
                },
                source =>
                {
                    if (source && source.gameObject.scene.isLoaded)
                        UnityEngine.Rendering.CoreUtils.Destroy(source.gameObject);
                },
                defaultCapacity: 2, maxSize: 32);
        }

        internal static AudioSource PlayLoop(GameObject owner, AudioSource source, AudioClip clip,
            float gain, AudioBus bus = AudioBus.SFX)
        {
            if (!source) source = AddCenteredSource(owner, bus);
            source.clip = clip;
            source.loop = true;
            source.pitch = 1;
            source.volume = gain;
            source.Play();
            return source;
        }

        internal static void StopLoop(AudioSource source)
        {
            if (!source || !source.loop) return;
            source.Stop();
            source.clip = null;
            source.loop = false;
        }

        internal static void PlayLoop(GameObject owner, List<AudioSource> loops, AudioClip clip,
            float gain, bool unique)
        {
            int free = -1;
            for (int i = 0; i < loops.Count; i++)
            {
                var current = loops[i];
                if (!current || !current.loop) free = i;
                else if (unique && current.clip == clip) return;
            }
            if (free < 0) loops.Add(PlayLoop(owner, null, clip, gain));
            else loops[free] = PlayLoop(owner, loops[free], clip, gain);
        }

        internal static void SetMasterGain(float gain)
        {
            // Channel gains and fades stay on their sources. The listener remains
            // an exact mute for silence and for gameplay checks such as voice guidance.
            gain = Mathf.Clamp01(gain);
            float decibels = gain > 0 ? 20 * Mathf.Log10(gain) : -80;
            bool applied = Mixer.SetFloat("MasterVolume", decibels);
            AudioListener.volume = applied && gain > 0 ? 1 : gain;
        }
    }
}
