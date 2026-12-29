using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.Network;
using UnityEngine;
using Random = UnityEngine.Random;

namespace FFOne.World
{
    internal sealed partial class WorldNanoCompanion
    {
        internal event Action<string, AudioSource> AudioStarted;
        internal event Action<int, GameObject> EffectSpawned;
        NanoPresentationCatalog.ModelData presentation;
        NanoPresentationCatalog.Cue[] events;
        string activeClip, activeAssetClip, pendingAction;
        int cursor, sceneGeneration;
        bool clipEnded, forceIdleSound;
        float clipStarted;
        bool PresentationEnded => (events == null || cursor >= events.Length) &&
            (clipEnded || !animationPlayer.IsPlaying(activeAssetClip));
        readonly List<GameObject> effects = new();
        readonly Dictionary<string, Transform> effectAnchors = new(StringComparer.Ordinal);

        void IndexEffectAnchors()
        {
            foreach (var node in Model.GetComponentsInChildren<Transform>(true))
                effectAnchors.TryAdd(node.name, node);
        }

        internal void ShowSkill(int nanoId, int skillId)
        {
            if (nanoId <= 0 || nanoId != NanoId || withdrawing) return;
            var clip = NanoClipNames.Skill(nanoId, skillId);
            if (clip != null) QueueAction(clip);
        }

        internal void ShowCorruption(int nanoId, CorruptionOutcome outcome)
        {
            if (nanoId <= 0 || nanoId != NanoId || withdrawing) return;
            string reaction = outcome switch
            {
                CorruptionOutcome.Win => "win",
                CorruptionOutcome.Tie => "tie",
                CorruptionOutcome.Lose => "lose",
                _ => null
            };
            if (reaction == null) return;
            // NanoContainer.RPSDamage plays a separate result cue even without a motion.
            QueueSound("audio/sfx/ui/" + reaction + "effect", false, false);
            QueueAction(reaction);
        }

        void QueueAction(string clip)
        {
            pendingAction = clip;
            if (Model && !calling) PlayPendingAction();
        }

        bool PlayPendingAction()
        {
            string next = pendingAction;
            pendingAction = null;
            return next != null && Play(next);
        }

        void StartEvents(string clip, string assetClip)
        {
            forceIdleSound = clip == "discharge" && activeClip != "discharge";
            activeClip = clip;
            activeAssetClip = assetClip;
            clipStarted = Time.time;
            cursor = 0; clipEnded = false;
            events = presentation?.FindCues(assetClip);
        }

        void AdvanceEvents()
        {
            if (events == null || cursor >= events.Length) return;
            var state = animationPlayer[activeAssetClip];
            float time = animationPlayer.IsPlaying(activeAssetClip) ? state.time : Mathf.Max(state.length, Time.time - clipStarted);
            while (cursor < events.Length && events[cursor].time <= time)
            {
                var cue = events[cursor++];
                if (cue.function == "end") clipEnded = true;
                else if (cue.function == "sound")
                {
                    // NanoAnimation.IsStand samples each ordinary idle cue independently.
                    if (activeClip is "stand1" or "stand2" or "stand3" or "discharge" &&
                        !forceIdleSound && !cue.payload.Contains("_SFX_Dance") && Random.Range(0, 20) != 1) continue;
                    if (cue.voices?.Length > 0) QueueVoice(string.IsNullOrEmpty(cue.voiceOwner) ? presentation.voiceOwner : cue.voiceOwner, cue.voices, false);
                    if (cue.sfx?.Length > 0) QueueSound(cue.sfx[Random.Range(0, cue.sfx.Length)], false, false);
                }
                else if (cue.function is "particle" or "tag_p")
                {
                    string[] fields = cue.payload.Split(new[] { ':' }, 2);
                    if (!int.TryParse(fields[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) || id <= 0) continue;
                    Transform node = null;
                    if (fields.Length == 2) effectAnchors.TryGetValue(fields[1], out node);
                    _ = SpawnEffectAsync(id, node ? node : Model.transform, Vector3.zero,
                        node ? Quaternion.Euler(90, 0, 0) : Quaternion.identity, true);
                }
            }
        }

        void SpawnDetachedEffect(int id, Vector3 at, Quaternion facing) =>
            _ = SpawnEffectAsync(id, transform.parent, at, facing, false);

        async Task SpawnEffectAsync(int id, Transform anchor, Vector3 at, Quaternion facing, bool attached)
        {
            int generation = sceneGeneration;
            try
            {
                string address = EffectPrefabs.Resource(id);
                var definition = ContentAssets.Known(address)
                    ? await EffectPrefabs.GetAsync(address, destroyCancellationToken)
                    : WorldNanoEffectLibrary.Find(id);
                if (!this || generation != sceneGeneration || !anchor || !anchor.gameObject.activeInHierarchy) return;
                if (!definition) { contentFailure($"Nano effect ES{id} has no published prefab."); return; }
                var instance = NativeCombatEffect.Spawn(anchor, definition, view, attached ? (Vector3?)null : at);
                if (attached) instance.transform.localRotation = facing;
                else instance.transform.rotation = facing;
                effects.RemoveAll(item => !item);
                effects.Add(instance);
                EffectSpawned?.Invoke(id, instance);
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                if (this && generation == sceneGeneration) contentFailure($"Nano effect ES{id}: {error.Message}");
            }
        }

        sealed class Sound
        {
            public string Address;
            public bool Voice, Farewell;
            public GameObject Speaker;
            public ContentAssets.Request Request;
            public AudioSource Source;
        }

        readonly List<Sound> sounds = new();
        static int playingSources;
        // Unity 2.x VOLoad/SFXLoad set rolloffFactor to 0.1. Unity 6 exposes a
        // per-source distance curve. Sample the corresponding inverse-distance law.
        static AnimationCurve attenuation;
        static AnimationCurve NanoAttenuation()
        {
            if (attenuation != null) return attenuation;
            var keys = new Keyframe[41];
            for (int distance = 0; distance <= 40; distance++)
            {
                float volume = 1f / (1 + .1f * Mathf.Max(0, distance - 1));
                keys[distance] = new Keyframe(distance / 40f, volume);
            }
            return attenuation = new AnimationCurve(keys);
        }

        void QueueVoice(string owner, string[] takes, bool farewell)
        {
            if (string.IsNullOrEmpty(owner) || takes == null || takes.Length == 0 || voiceLocale == null) return;
            string locale = voiceLocale() ?? "en";
            string Choose(string language)
            {
                // Some localized sets omit individual takes. Rolling before filtering
                // would give the take following a gap twice the intended probability.
                using var pooled = UnityEngine.Pool.ListPool<string>.Get(out var available);
                foreach (string take in takes)
                {
                    string address = $"audio/voice/{language}/{owner}/{take}";
                    if (ContentAssets.Known(address)) available.Add(address);
                }
                return available.Count == 0 ? null : available[Random.Range(0, available.Count)];
            }
            string chosen = Choose(locale);
            if (chosen == null && locale != "en") chosen = Choose("en");
            if (chosen != null) QueueSound(chosen, true, farewell);
        }

        void QueueSound(string address, bool voice, bool farewell)
        {
            if (string.IsNullOrEmpty(address) || this.listener == null || !ContentAssets.Known(address)) return;
            Transform listener = this.listener();
            bool playerPresent = listener;
            if (!listener && view) listener = view.transform;
            if (!listener) return;
            float range = playingSources < 10 ? (playerPresent ? 18 : 40) : (playerPresent ? 16 : 30);
            Vector3 origin = farewell ? transform.position : position;
            if (playingSources >= 20 || (origin - listener.position).sqrMagnitude >= range * range ||
                Gain(voice) <= 0 || AudioListener.volume <= 0) return;
            sounds.Add(new Sound { Address = address, Voice = voice, Farewell = farewell, Speaker = Model,
                Request = ContentAssets.AcquireAsync<AudioClip>(address) });
        }

        float Gain(bool voice) => audioGain(voice);

        void UpdateSounds()
        {
            if (sounds.Count == 0) return;
            Sound previousVoice = null;
            for (int i = 0; i < sounds.Count;)
            {
                var cue = sounds[i];
                // Retrobution queues VO per summoned model. Its farewell can outlive the
                // model, so compare managed identities even after Unity destroys the object.
                bool waitForVoice = cue.Voice && previousVoice != null &&
                    ReferenceEquals(previousVoice.Speaker, cue.Speaker);
                if (!ReferenceEquals(cue.Source, null))
                {
                    if (!cue.Source || !cue.Source.isPlaying) { ReleaseSound(i); continue; }
                    cue.Source.volume = Gain(cue.Voice);
                }
                else if (!waitForVoice && cue.Request.isDone)
                {
                    if (!(cue.Request.asset is AudioClip clip) || Gain(cue.Voice) <= 0)
                    { ReleaseSound(i); continue; }
                    var root = new GameObject("Nano audio " + clip.name);
                    root.transform.SetParent(transform.parent, false);
                    root.transform.position = cue.Farewell ? transform.position : position;
                    cue.Source = GameAudio.AddSource(root, cue.Voice ? AudioBus.Voice : AudioBus.SFX);
                    cue.Source.spatialBlend = 1;
                    // The listener orbits with the camera. Fast turns must not bend speech pitch.
                    if (cue.Voice) cue.Source.dopplerLevel = 0;
                    cue.Source.maxDistance = 40; cue.Source.rolloffMode = AudioRolloffMode.Custom;
                    cue.Source.SetCustomCurve(AudioSourceCurveType.CustomRolloff, NanoAttenuation());
                    cue.Source.volume = Gain(cue.Voice); cue.Source.clip = clip;
                    cue.Source.Play(); playingSources++;
                    AudioStarted?.Invoke(cue.Address, cue.Source);
                }
                if (cue.Voice) previousVoice = cue;
                i++;
            }
        }

        void ReleaseSound(int i)
        {
            var sound = sounds[i];
            if (sound.Source)
            {
                sound.Source.Stop();
                Destroy(sound.Source.gameObject);
            }
            if (!ReferenceEquals(sound.Source, null)) playingSources--;
            sound.Request.Dispose();
            sounds.RemoveAt(i);
        }

        void CancelPendingModelSounds()
        {
            for (int i = sounds.Count - 1; i >= 0; i--)
                if (!sounds[i].Source && !sounds[i].Farewell) ReleaseSound(i);
        }

        void ClearPresentation()
        {
            sceneGeneration++;
            foreach (var fx in effects)
                if (fx) { fx.SetActive(false); Destroy(fx); }
            effects.Clear();
            for (int i = sounds.Count - 1; i >= 0; i--) ReleaseSound(i);
        }
    }
}
