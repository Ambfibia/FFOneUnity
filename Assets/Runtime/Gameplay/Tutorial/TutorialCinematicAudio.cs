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

        readonly List<(AudioSource Source, float Gain)> effectsSources = new();
        readonly List<(double Start, AudioSource Channel, AudioClip Clip)> routedClips = new();
        int nextAudio;

        internal bool HasVoice => routedClips.Any(c => c.Channel == Dialogue);

        internal void PrepareAudio(TutorialController controller)
        {
            owner = controller;
            if (StopAmbience) owner.StopCinematicAmbience();
            foreach (var track in Timeline.GetOutputTracks().OfType<AudioTrack>())
            {
                var source = Director.GetGenericBinding(track) as AudioSource;
                if (!source || track.mutedInHierarchy) continue;
                if (source != Dialogue && source != Music && source != PersistentLoop)
                {
                    // Timeline mixes ordinary effects, including trims, fades and finite loops.
                    effectsSources.Add((source, source.volume));
                    if (owner.CinematicSound)
                    {
                        source.outputAudioMixerGroup = owner.CinematicSound.outputAudioMixerGroup;
                        source.volume *= owner.CinematicSound.volume;
                    }
                    else source.volume = 0;
                    continue;
                }

                // Only the instance relinquishes these outputs. The prefab plays
                // all tracks in preview, while gameplay owns translated lines and
                // sounds whose lifetime extends beyond the director.
                Director.ClearGenericBinding(track);
                foreach (var clip in track.GetClips())
                    if (clip.asset is AudioPlayableAsset audio && audio.clip)
                        routedClips.Add((clip.start, source, audio.clip));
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
            foreach (var effect in effectsSources)
                effect.Source.volume = sound ? sound.volume * effect.Gain : 0;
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
            var line = content?.Audio.FirstOrDefault(row => row.English == clip);
            PlayVoiceClip(line?.Cue, line, clip);
        }

        internal void StopCinematicDialogue()
        {
            if (voice) voice.Stop();
            voiceSubtitles.Clear();
        }
    }
}
