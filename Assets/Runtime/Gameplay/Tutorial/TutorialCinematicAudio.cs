using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Timeline;

namespace FFOne.Tutorial
{
    public sealed partial class TutorialCinematicStage
    {
        [Tooltip("Dialogue clips use the tutorial voice locale, captions and chat in game.")]
        public AudioSource Dialogue;
        [Tooltip("This loop continues into gameplay, including after a skip.")]
        public AudioSource PersistentLoop;
        public bool StopAmbience;
        public bool FocusPlayerAudio;

        readonly List<(AudioSource Source, float Gain, TimelineClip Timing, AudioPlayableAsset Audio)> effects = new();
        readonly List<(double Start, AudioSource Channel, AudioClip Clip)> routedClips = new();
        int nextAudio;
        double lastEffectTime = double.NegativeInfinity;

        internal bool HasVoice => routedClips.Any(c => c.Channel == Dialogue);

        internal void PrepareAudio(TutorialController controller)
        {
            owner = controller;
            if (StopAmbience) owner.StopCinematicAmbience();
            foreach (var track in Timeline.GetOutputTracks().OfType<AudioTrack>())
            {
                var source = Director.GetGenericBinding(track) as AudioSource;
                if (!source || track.mutedInHierarchy) continue;
                // Manual graph evaluation advances the shot but does not schedule
                // audio on the DSP clock. Keep all bindings intact on the preview prefab.
                Director.ClearGenericBinding(track);
                bool effect = source != Dialogue && source != Music && source != PersistentLoop;
                if (effect && owner.CinematicSound)
                    source.outputAudioMixerGroup = owner.CinematicSound.outputAudioMixerGroup;
                foreach (var clip in track.GetClips())
                {
                    if (clip.asset is not AudioPlayableAsset audio || !audio.clip) continue;
                    if (effect) effects.Add((source, source.volume, clip, audio));
                    else routedClips.Add((clip.start, source, audio.clip));
                }
            }
            routedClips.Sort((a, b) => a.Start.CompareTo(b.Start));
        }

        internal double NextVoiceBoundary(double duration)
        {
            for (int i = nextAudio; i < routedClips.Count; i++)
                if (routedClips[i].Channel == Dialogue) return Math.Min(duration, routedClips[i].Start);
            return duration;
        }

        internal void PresentAudio(double time)
        {
            owner.SetCinematicAudioFocus(FocusPlayerAudio);
            var sound = owner.CinematicSound;
            foreach (var (source, gain, timing, audio) in effects)
            {
                if (time < timing.start) continue;
                if (time >= timing.end)
                {
                    if (lastEffectTime >= timing.start && lastEffectTime < timing.end) source.Stop();
                    continue;
                }
                source.volume = sound ? sound.volume * gain * timing.EvaluateMixIn(time) * timing.EvaluateMixOut(time) : 0;
                if (lastEffectTime >= timing.start) continue;
                source.clip = audio.clip;
                source.loop = audio.loop;
                source.pitch = (float)timing.timeScale;
                source.time = (float)(timing.ToLocalTime(time) % audio.clip.length);
                source.Play();
            }
            lastEffectTime = time;
            while (nextAudio < routedClips.Count && routedClips[nextAudio].Start <= time + .000001)
            {
                var cue = routedClips[nextAudio++];
                if (cue.Channel == Dialogue) owner.PlayCinematicVoice(cue.Clip);
                else if (cue.Channel == Music) owner.PlayCinematicMusic(cue.Clip);
                else owner.PlayLoop(cue.Clip);
            }
        }

        internal void ReleaseAudio(bool skipped)
        {
            foreach (var effect in effects) effect.Source.Stop();
            owner.SetCinematicAudioFocus(true);
            if (!skipped) return;
            owner.StopCinematicDialogue();
            owner.PlayCinematicMusic(null);
            // The collapsing lair remains audible until the player takes the exit.
            for (int i = nextAudio; i < routedClips.Count; i++)
                if (routedClips[i].Channel == PersistentLoop) owner.PlayLoop(routedClips[i].Clip);
        }
    }

    public sealed partial class TutorialController
    {
        internal AudioSource CinematicSound => sound;
        internal void SetCinematicAudioFocus(bool player) => spatialAudioTarget = player ? "Player" : "None";
        internal void StopCinematicAmbience() => SetAmbient(null);
        internal void PlayCinematicMusic(AudioClip clip) => music?.SelectClip(clip);

        internal void PlayCinematicVoice(AudioClip clip)
        {
            var line = content ? content.Audio.FirstOrDefault(row => row.English == clip) : null;
            PlayVoiceClip(line?.Cue, line, clip);
        }

        internal void StopCinematicDialogue()
        {
            if (voice) voice.Stop();
            voiceSubtitles.Clear();
        }
    }
}
