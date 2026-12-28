using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEngine;

namespace FFOne.Content
{
    // Tools/build_npc_animation_cues.py projects the original GLB sound, particle
    // and tag_p events onto the matching Animator overrides and their loop variants.
    public static class NpcAnimationCues
    {
        public const string Catalog = "NativeEditable/NpcAnimationCues";
        static Dictionary<(string Controller, string Motion), List<AnimationEvent>> byMotion;

        static Dictionary<(string, string), List<AnimationEvent>> Read(TextAsset table)
        {
            var result = new Dictionary<(string, string), List<AnimationEvent>>();
            if (!table) return result;
            using var reader = new StringReader(table.text);
            while (reader.ReadLine() is string line)
            {
                var fields = line.Split('\t');
                var key = (fields[0], fields[1]);
                if (!result.TryGetValue(key, out var events)) result.Add(key, events = new List<AnimationEvent>());
                events.Add(new AnimationEvent
                {
                    time = float.Parse(fields[2], CultureInfo.InvariantCulture),
                    functionName = fields[3] switch
                    {
                        "sound" => nameof(NativeNpcAnimator.FFOneNpcSound),
                        "particle" => nameof(NativeNpcAnimator.FFOneParticleEffect),
                        "tag_p" => nameof(NativeNpcAnimator.FFOneAttachedEffect),
                        _ => throw new InvalidDataException(line)
                    },
                    stringParameter = fields[4],
                    messageOptions = SendMessageOptions.DontRequireReceiver
                });
            }
            return result;
        }

        internal static IReadOnlyList<AnimationEvent> ForMotion(string controller, string motion)
        {
            byMotion ??= Read(ContentAssets.Load<TextAsset>(Catalog));
            if (motion.EndsWith(NativeNpcAnimator.LoopSuffix, StringComparison.Ordinal))
                motion = motion[..^NativeNpcAnimator.LoopSuffix.Length];
            return byMotion.TryGetValue((controller, motion), out var events) ? events : Array.Empty<AnimationEvent>();
        }

        internal static void Bind(string controller, AnimationClip clip)
        {
            var events = ForMotion(controller, NativeNpcAnimator.MotionName(clip));
            if (events.Count == 0) return;
            // Every instance of a mob can share this loaded clip. Keep any existing
            // authored events, and add each missing event only once per clip.
            var existing = clip.events;
            foreach (var cue in events)
                if (!existing.Any(e => e.functionName == cue.functionName && e.stringParameter == cue.stringParameter &&
                    Mathf.Approximately(e.time, cue.time)))
                    clip.AddEvent(cue);
        }
    }
}
