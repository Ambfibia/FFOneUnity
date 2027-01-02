using System;
using System.Collections.Generic;
using System.Linq;
using FFOne.Content;
using UnityEngine;
using UnityEngine.Playables;
using Object = UnityEngine.Object;

namespace FFOne.Tutorial
{
    public sealed partial class TutorialCinematics : IDisposable
    {
        readonly TutorialController owner;
        readonly Dictionary<TutorialScene, TutorialCinematicStage> scenes;
        TutorialCinematicStage stage;
        double duration;

        public TutorialScene Scene { get; private set; }
        public bool Finished { get; private set; } = true;
        public float Duration => (float)duration;
        public float Elapsed => Finished ? Duration : (float)Math.Min(duration, Director.time);
        internal TutorialCinematicStage Stage => stage;
        internal PlayableDirector Director => stage ? stage.Director : null;

        public TutorialCinematics(TutorialController owner) : this(owner,
            ContentAssets.Gameplay.Load<TutorialContent>("Tutorial/Content").Cinematics) { }

        internal TutorialCinematics(TutorialController owner, IEnumerable<TutorialCinematicStage> authored)
        {
            this.owner = owner;
            scenes = authored.ToDictionary(s => s.Scene);
        }

        public void Begin(TutorialScene scene)
        {
            Dispose();
            if (!scenes.TryGetValue(scene, out var prefab) || !prefab.Timeline)
                throw new InvalidOperationException("Missing tutorial Timeline for " + scene);
            Scene = scene;
            duration = prefab.Timeline.duration;
            // Camera, cast, skip marks and particle tracks all use the stage's local space.
            stage = Object.Instantiate(prefab, TutorialController.ToWorld(prefab.transform.position),
                TutorialScenery.Rotation * prefab.transform.rotation, owner.PlaybackRoot);
            Finished = false;
            try
            {
                stage.Begin(owner);
                if (Application.isPlaying && owner.WorldStream) presentation = new PresentationGate(owner);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal void SetSuspended(bool suspended) => presentation?.SetSuspended(suspended);

        public void Tick(float seconds)
        {
            if (Finished || Director.state != PlayState.Playing) return;
            if (!float.IsFinite(seconds)) throw new ArgumentOutOfRangeException(nameof(seconds));
            if (presentation != null)
            {
                if (!presentation.Ready) return;
                presentation.Dispose();
                presentation = null;
                seconds = 0;
            }

            var director = Director;
            double remaining = Math.Max(0, duration - director.time);
            double step = Math.Min(Math.Max(0, seconds), remaining);
            // Longer localized lines slow down the shot until the next dialogue cue.
            float voiceLeft = owner.GuidanceSecondsLeft;
            if (voiceLeft > 0)
            {
                double available = Math.Max(0, stage.NextVoiceBoundary(duration) - director.time);
                if (voiceLeft > available) step *= available / voiceLeft;
                step = Math.Min(step, Math.Max(0, available - .00001));
            }
            director.playableGraph.Evaluate((float)step);
            stage.Present((float)step);
            // The graph takes a float delta. A single long frame can round
            // 33.1 or 39.6 seconds down even though it consumed the whole shot.
            if (step >= remaining || director.time >= duration) End(false, true);
        }

        public void Skip() => End(true, true);
        public void Dispose() => End(false, false);

        void End(bool skipped, bool resume)
        {
            presentation?.Dispose();
            presentation = null;
            Finished = true;
            if (!stage) return;
            try
            {
                stage.Release(skipped, resume);
            }
            finally
            {
                if (Application.isPlaying) Object.Destroy(stage.gameObject);
                else Object.DestroyImmediate(stage.gameObject);
                stage = null;
            }
        }
    }
}
