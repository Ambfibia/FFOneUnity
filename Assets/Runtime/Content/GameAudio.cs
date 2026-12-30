using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Audio;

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
