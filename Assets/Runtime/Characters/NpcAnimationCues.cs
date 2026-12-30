using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace FFOne.Content
{
    // Tools/build_npc_animation_cues.py projects the original GLB sound, particle
    // and tag_p events onto the matching Animator overrides and their loop variants.
    public sealed class NpcAnimationCues : ScriptableObject
    {
        public const string Catalog = "NativeEditable/NpcAnimationCues";

        public enum CueKind
        {
            Sound = 0,
            Particle = 1,
            AttachedEffect = 2
        }

        [Serializable]
        public struct Cue
        {
            public string Controller;
            public string Motion;
            [Min(0)] public float Time;
            public CueKind Kind;
            public string Parameter;
        }

        public Cue[] Cues = Array.Empty<Cue>();
        Dictionary<(string Controller, string Motion), List<AnimationEvent>> byMotion;

        void OnValidate() => byMotion = null;

        Dictionary<(string, string), List<AnimationEvent>> IndexCues()
        {
            var result = new Dictionary<(string, string), List<AnimationEvent>>();
            foreach (var cue in Cues)
            {
                var key = (cue.Controller, cue.Motion);
                if (!result.TryGetValue(key, out var events)) result.Add(key, events = new List<AnimationEvent>());
                events.Add(new AnimationEvent
                {
                    time = cue.Time,
                    functionName = cue.Kind switch
                    {
                        CueKind.Sound => nameof(NativeNpcAnimator.FFOneNpcSound),
                        CueKind.Particle => nameof(NativeNpcAnimator.FFOneParticleEffect),
                        CueKind.AttachedEffect => nameof(NativeNpcAnimator.FFOneAttachedEffect),
                        _ => throw new ArgumentOutOfRangeException(nameof(cue.Kind))
                    },
                    stringParameter = cue.Parameter,
                    messageOptions = SendMessageOptions.DontRequireReceiver
                });
            }
            return result;
        }

        internal IReadOnlyList<AnimationEvent> ForMotion(string controller, string motion)
        {
            byMotion ??= IndexCues();
            if (motion.EndsWith(NativeNpcAnimator.LoopSuffix, StringComparison.Ordinal))
                motion = motion[..^NativeNpcAnimator.LoopSuffix.Length];
            return byMotion.TryGetValue((controller, motion), out var events) ? events : Array.Empty<AnimationEvent>();
        }

        // Keep the lookup weak: leaving a district must still unload the clip and its bundle.
        readonly System.Runtime.CompilerServices.ConditionalWeakTable<AnimationClip, HashSet<string>> bound = new();

        internal void Bind(string controller, AnimationClip clip)
        {
            var events = ForMotion(controller, NativeNpcAnimator.MotionName(clip));
            if (events.Count == 0) return;
            var controllers = bound.GetOrCreateValue(clip);
            if (controllers.Contains(controller)) return;
            // Every instance of a mob can share this loaded clip. Keep any existing
            // authored events, and add each missing event only once per clip.
            var existing = clip.events;
            foreach (var cue in events)
                if (!existing.Any(e => e.functionName == cue.functionName && e.stringParameter == cue.stringParameter &&
                    Mathf.Approximately(e.time, cue.time)))
                    clip.AddEvent(cue);
            controllers.Add(controller);
        }
    }
}
