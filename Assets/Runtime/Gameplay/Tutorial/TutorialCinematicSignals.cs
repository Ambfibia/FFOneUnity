using System;
using System.Linq;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Timeline;

namespace FFOne.Tutorial
{
    public sealed partial class TutorialController
    {
        internal TutorialCinematicEffects CinematicEffects => effects;
    }

    public sealed partial class TutorialCinematicStage
    {
        public SignalReceiver EffectSignals;
        internal Transform DexterHologram { get; set; }
        SignalEmitter[] effectMarkers = Array.Empty<SignalEmitter>();
        int nextEffect;

        internal void PrepareEffects(TutorialController controller)
        {
            owner = controller;
            if (!EffectSignals) return;
            var timeline = (TimelineAsset)Director.playableAsset;
            var tracks = timeline.GetOutputTracks().OfType<SignalTrack>()
                .Where(track => Director.GetGenericBinding(track) == EffectSignals).ToArray();
            // Timeline suppresses notifications during manual Evaluate. Keep the
            // authored receiver and dispatch each crossed marker once, including
            // the final frame where Timeline itself can also send a notification.
            effectMarkers = tracks.Where(track => !track.mutedInHierarchy)
                .SelectMany(track => track.GetMarkers().OfType<SignalEmitter>())
                .OrderBy(marker => marker.time).ToArray();
            foreach (var track in tracks) Director.ClearGenericBinding(track);
            nextEffect = 0;
        }

        internal void PresentEffects(double time)
        {
            while (nextEffect < effectMarkers.Length && effectMarkers[nextEffect].time <= time + .000001)
                EffectSignals.OnNotify(Playable.Null, effectMarkers[nextEffect++], null);
        }

        internal void ReleaseEffects(bool skipped)
        {
            if (skipped) ClearTrackedEffects();
            DexterHologram = null;
        }

        // SignalReceiver reactions refer directly to the cast marks. In Prefab
        // Mode there is no gameplay owner and no projectile simulation.
        public void LaunchToPlayer(Transform source)
        {
            if (!owner || !owner.CinematicEffects || !source) return;
            var player = owner.Player;
            owner.CinematicEffects.ProjectilePair(source.position, () => player.position, false);
        }

        public void LaunchFromPlayer(Transform target)
        {
            if (!owner || !owner.CinematicEffects || !target) return;
            var destination = target.position + Vector3.up * 3;
            owner.CinematicEffects.ProjectilePair(owner.Player.position, () => destination, true);
        }

        public void RemoveWorldActor(int actorId)
        {
            if (owner) owner.RemoveActor(actorId);
        }

        public void ClearTrackedEffects()
        {
            if (owner && owner.CinematicEffects) owner.CinematicEffects.ClearTracked();
        }
    }
}
