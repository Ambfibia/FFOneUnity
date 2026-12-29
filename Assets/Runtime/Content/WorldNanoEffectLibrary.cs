using System;
using System.Threading;
using System.Threading.Tasks;
using FFOne.Tutorial;
using UnityEngine;

namespace FFOne.Content
{
    public sealed class WorldNanoEffectLibrary : ScriptableObject
    {
        public TutorialEffectPlayback[] Effects = Array.Empty<TutorialEffectPlayback>();
        static WorldNanoEffectLibrary loaded;
        static ResourceRequest pending;

        internal static async Task PrepareAsync(CancellationToken cancellation)
        {
            if (loaded) return;
            pending ??= Resources.LoadAsync<WorldNanoEffectLibrary>(nameof(WorldNanoEffectLibrary));
            var request = pending;
            while (!request.isDone)
            {
                cancellation.ThrowIfCancellationRequested();
                await Task.Yield();
            }
            cancellation.ThrowIfCancellationRequested();
            loaded = request.asset as WorldNanoEffectLibrary;
            pending = null;
        }

        internal static TutorialEffectPlayback Find(int id)
        {
            if (loaded)
                foreach (var effect in loaded.Effects)
                    if (effect && effect.Id == id) return effect;
            return null;
        }
    }
}
