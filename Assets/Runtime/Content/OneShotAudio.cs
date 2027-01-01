using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Pool;

namespace FFOne.Content
{
    // Independent emitters preserve overlapping positions, pitches and gains.
    // Their lifetime follows actual playback, including changes to Time.timeScale.
    [DisallowMultipleComponent]
    internal sealed class OneShotAudio : MonoBehaviour
    {
        readonly List<AudioSource> active = new();
        ObjectPool<AudioSource> sources;

        internal static OneShotAudio For(Transform owner) =>
            owner.TryGetComponent<OneShotAudio>(out var audio) ? audio : owner.gameObject.AddComponent<OneShotAudio>();

        internal int ActiveCount => active.Count;

        internal AudioSource Acquire(AudioClip clip, Vector3 position, float volume, float pitch = 1)
        {
            sources ??= GameAudio.CreatePool(transform, AudioBus.SFX, centered: false);
            var source = sources.Get();
            source.transform.position = position;
            source.clip = clip;
            source.pitch = pitch;
            source.volume = volume;
            active.Add(source);
            return source;
        }

        void LateUpdate()
        {
            if (active.Count == 0 || AudioListener.pause) return;
            for (int i = active.Count - 1; i >= 0; i--)
            {
                var source = active[i];
                if (source && source.isPlaying) continue;
                if (source) sources.Release(source);
                active[i] = active[^1];
                active.RemoveAt(active.Count - 1);
            }
        }

        void OnDisable()
        {
            foreach (var source in active)
                if (source) sources.Release(source);
            active.Clear();
        }

        void OnDestroy() => sources?.Dispose();
    }
}
