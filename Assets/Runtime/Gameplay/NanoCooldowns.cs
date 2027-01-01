using System.Collections.Generic;
using UnityEngine;

namespace FFOne.Gameplay
{
    // The shard keeps a timer on each Nano, including while it is out of the loadout.
    internal sealed class NanoCooldowns
    {
        readonly Dictionary<int, (int skill, float until, float duration)> timers = new();

        internal void Clear() => timers.Clear();

        internal void Start(int nanoId, int skillId, float seconds, float now)
        {
            timers[nanoId] = (skillId, now + seconds, seconds);
        }

        internal float Remaining(int nanoId, int skillId, float now)
        {
            if (!timers.TryGetValue(nanoId, out var timer)) return 0;
            if (timer.skill != skillId || now >= timer.until || timer.duration <= 0)
            {
                timers.Remove(nanoId);
                return 0;
            }
            return Mathf.Clamp01((timer.until - now) / timer.duration);
        }
    }
}
