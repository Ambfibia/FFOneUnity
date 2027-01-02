using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.World;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace FFOne.UI
{
    // Primary main.unity3d SHA256 01b544976b2d54355507cf30fe6dfada2b476b92b209a3d47c1499669ed9b4ef.
    // first pass MusicController: Awake 0600024e, FadeInNewAudio.MoveNext
    // 060004ce (IL0309-0385 / 0693-070f), replay end time IL045b-047d.
    // SoundUtil.PlayLoopSound 060002a2 IL0052-0085 retains the playing UI loop.
    // MusicController and SoundUtil have separate lifetimes in the primary client.
    // A UI mode change must not restart SoundUtil's already playing creator loop.
    public sealed class RetrobutionAudioController : MonoBehaviour
    {
        public const string MainTheme = "audio/music/00_main_theme";
        public const string CreatorTheme = "audio/music/charactercreation_loop";
        public enum Mode { Lobby, Loading, Creation, Tutorial, World }
        public Mode CurrentMode { get; private set; }
        internal float WorldAmbienceGain => CurrentMode == Mode.World ? ambientGain : 0;
        public RetrobutionAudioChannel Bgm { get; private set; }
        public RetrobutionAudioChannel Ambient { get; private set; }
        internal RetrobutionAudioChannel Footing { get; private set; }
        float nextCreak;
        public AudioSource Creator { get; private set; }
        public AudioSource UiEffects { get; private set; }
#if UNITY_EDITOR || DEBUG
        internal event Action<string> UiCuePlayed;
        internal event Action<Transform, string, AudioSource> NpcVoicePlayed;
#endif
        Voice serviceVoice, firstUseVoice, nanoComVoice;
        readonly List<Voice> npcVoices = new();
        public int CreatorStarts { get; private set; }
        public RetrobutionAudioCatalog Catalog { get; private set; }
        Transform sourceRoot;
        CancellationTokenSource lifetime;
        ContentAssets.Request creatorClip;
        CancellationTokenSource preloading;
        CancellationToken preloadLifetime;
        ContentAssets.Scope worldClips;
        Vector2 preloadPosition;
        int preloadMap;
        const float PreloadRadius = WorldTileReference.Size + WorldStreamer.LoadDistance;
        float nextScan, musicGain = .5f, ambientGain = .5f;
        bool musicEnabled = true, creatorWanted, modeSelected;
        Vector3? playerPosition;
        bool instance;
        int worldMap;
        const string LairAmbience = "audio/ambient/ambient_fusion_lairs";

        void Awake()
        {
            lifetime = new CancellationTokenSource();
            sourceRoot = new GameObject("Retrobution audio").transform;
            sourceRoot.SetParent(transform, false);
            Bgm = new RetrobutionAudioChannel(NewSource("Retrobution BGM", AudioBus.Music), false, lifetime.Token);
            Ambient = new RetrobutionAudioChannel(NewSource("Retrobution ambient", AudioBus.Ambience), true, lifetime.Token);
            Footing = new RetrobutionAudioChannel(NewSource("Walking surface", AudioBus.Ambience), false, lifetime.Token);
            UiEffects = NewSource("Retrobution UI effects", AudioBus.UI);
            serviceVoice = new Voice(NewSource("Retrobution service voice (2D)", AudioBus.Voice));
            firstUseVoice = new Voice(NewSource("Retrobution first use voice", AudioBus.Voice));
            nanoComVoice = new Voice(NewSource("Retrobution NanoCom voice", AudioBus.UI));
            Creator = NewSource("Retrobution UI loop", AudioBus.Music); Creator.loop = true;
        }

        AudioSource NewSource(string label, AudioBus bus)
        {
            var root = new GameObject(label); root.transform.SetParent(sourceRoot, false);
            return GameAudio.AddCenteredSource(root, bus);
        }

        public async Task InitializeAsync(CancellationToken cancellation)
        {
            using var loading = CancellationTokenSource.CreateLinkedTokenSource(cancellation, lifetime.Token);
            var token = loading.Token;
            if (Application.isPlaying) await ContentAssets.InitializeAsync(token);
            var creator = ContentAssets.AcquireAsync<AudioClip>(CreatorTheme);
            try
            {
                var catalog = NativeData.ObjectAsync("data/audio/retrobution-world", token);
                await Task.WhenAll(catalog, creator.WaitAsync(token));
                token.ThrowIfCancellationRequested();
                if (creator.asset is not AudioClip clip || !clip)
                    throw new InvalidOperationException("Missing character creation soundtrack.");
                Catalog = new RetrobutionAudioCatalog(catalog.Result);
                Creator.clip = clip;
                creatorClip?.Dispose();
                creatorClip = creator;
                creator = null;
                nextScan = 0;
            }
            finally { creator?.Dispose(); }
        }

        public void SetGain(float music, float ambient, bool enabled)
        {
            musicGain = music; ambientGain = ambient; musicEnabled = enabled;
            Creator.volume = enabled ? music : 0;
        }

        public void SetEffectsGain(float gain) => UiEffects.volume = .7f * gain;

        // SoundUtil.ButtonSound chooses a fresh sample at each accepted control action.
        public void PlayUi(string cue) => PlayUiClip(cue);

        // The shard sends the pickup and its hit together. Leave room for the
        // avatar reaction, which only plays if the local player actually lost HP.
        internal static float EggPickupScale(int skill) =>
            skill > 0 && WorldSkillCatalog.Load().Find(skill)?.Type == 1 ? .25f : 1f;

        internal void PlayEggPickup(int skill) => PlayUiClip("egg_pickup", EggPickupScale(skill));

        AudioClip PlayUiClip(string cue, float scale = 1)
        {
            if (!UiEffects || !isActiveAndEnabled || UiEffects.volume <= 0 || AudioListener.volume <= 0) return null;
            if (cue == "button") cue = "mouse_click0" + UnityEngine.Random.Range(1, 6);
            string folder = cue switch {
                "taros" => "environment",
                "hologramoff" => "character_creation",
                "nano_creation" or "nano_creation_complete" or "nano_potion" => "nano",
                "transportation_warp" or "resurrectm_warp" or "dexbot_warp" or "foster_door" or
                    "fusionmatter" or "sfx_bouncetech" or "sfx_poisondamage" => "world_events",
                _ => "ui"
            };
            string address = "audio/sfx/" + folder + "/" + cue;
            var clip = ContentAssets.Load<AudioClip>(address);
            if (!clip) return null;
            UiEffects.PlayOneShot(clip, scale);
#if UNITY_EDITOR || DEBUG
            UiCuePlayed?.Invoke(address);
#endif
            return clip;
        }

        internal async Task PlayTransportDeparture(WorldNpcDefinition npc, string locale, float gain,
            CancellationToken cancellation, Transform speaker)
        {
            // PlayOneShot shares the UI bus with unrelated clicks. Measure just this take.
            var effect = PlayUiClip("transportation_warp");
            double effectEnd = Time.realtimeSinceStartupAsDouble + (effect ? effect.length / Mathf.Max(.01f, UiEffects.pitch) : 0);
            await PlayServiceVoice(npc?.VoiceOwner, "ClickMove", locale, gain, cancellation, speaker,
                npc?.VoiceAddress("ClickMove", locale), waitForEnd: true);
            while (this && !cancellation.IsCancellationRequested && Time.realtimeSinceStartupAsDouble < effectEnd)
                await Task.Yield();
        }

        sealed class Voice
        {
            public readonly AudioSource Source;
            public Transform Speaker;
            // A destroyed NPC still owns its voice until Stop releases the clip.
            // A 2D voice or a free slot has no assigned speaker.
            public bool HasAssignedSpeaker => !ReferenceEquals(Speaker, null);
            public float Gain;
            public int Request;
            public ContentAssets.Request Pending, Playing;
            public CancellationToken Cancellation;

            public Voice(AudioSource source) => Source = source;

            public void Stop()
            {
                ++Request;
                Pending?.Dispose();
                Pending = null;
                Speaker = null;
                if (Source)
                {
                    Source.Stop();
                    Source.clip = null;
                }
                Playing?.Dispose();
                Playing = null;
                Cancellation = default;
            }
        }

        // NpcMoveController replaces speech only on the actor that owns it.
        // Reuse idle sources without retaining an audio object for every NPC we visit.
        Voice NpcVoice(Transform speaker)
        {
            Voice idle = null;
            foreach (var voice in npcVoices)
            {
                if (voice.Speaker == speaker) return voice;
                if (!voice.HasAssignedSpeaker) idle = voice;
            }
            if (idle == null)
            {
                var source = NewSource("Retrobution service voice", AudioBus.Voice);
                idle = new Voice(source);
                npcVoices.Add(idle);
            }
            idle.Speaker = speaker;
            return idle;
        }

        internal void StopFirstUseVoice() => firstUseVoice.Stop();

        void StopConversationVoice(Transform speaker)
        {
            if (!speaker)
            {
                serviceVoice?.Stop();
                return;
            }
            foreach (var voice in npcVoices)
            {
                if (voice.Speaker != speaker) continue;
                voice.Stop();
                return;
            }
        }

        void StopVoices()
        {
            serviceVoice?.Stop();
            firstUseVoice?.Stop();
            nanoComVoice?.Stop();
            foreach (var voice in npcVoices) voice.Stop();
        }

        static bool VoiceAvailable(string address)
        {
#if UNITY_EDITOR
            // Edit-mode previews can resolve the actual take without a player content build.
            if (!Application.isPlaying) return ContentAssets.Load<AudioClip>(address);
#endif
            return ContentAssets.Known(address);
        }

        internal static string VoiceAddress(string owner, string cue, string locale, bool firstUse)
        {
            // XDT owners and the retained desktop voice folders can have different names.
            string folder = owner.Trim().ToLowerInvariant() switch
            {
                "echoecho" => "echo",
                "vv argost" => "argost",
                "ice king" => "iceking",
                var name => name
            };
            if (cue is "QGreeting" or "Farewell" or "GoodLuck" or "NiceJob" or "CommOut")
            {
                int first = folder.IndexOf('_');
                int role = first < 0 ? -1 : folder.IndexOf('_', first + 1);
                if (role >= 0) folder = folder.Substring(0, role);
            }
            string stem = folder.StartsWith("m_",StringComparison.Ordinal) || folder.StartsWith("f_",StringComparison.Ordinal)
                ? folder.Substring(2) : folder;
            int count = cue == "Greeting" ? 2 : cue is "QGreeting" or "ClickBarb" ? 1 : 3;
            int firstTake = UnityEngine.Random.Range(0, count);
            string key = cue.ToLowerInvariant();
            string Address(string language)
            {
                string prefix = "audio/voice/" + language + "/" + folder + "/";
                if (firstUse || cue == "Death")
                {
                    string exact = prefix + key;
                    return VoiceAvailable(exact) ? exact : null;
                }
                for (int i = 0; i < count; i++)
                {
                    int number = 1 + (firstTake + i) % count;
                    string take = cue == "QGreeting" ? key : key + "0" + number;
                    string prefixed = prefix + stem + "_" + take;
                    if (VoiceAvailable(prefixed)) return prefixed;
                    if (VoiceAvailable(prefix + take)) return prefix + take;
                    // Some CommOut takes are published with a single digit in both locales.
                    if (cue == "CommOut")
                    {
                        string unpadded = prefix + stem + "_" + key + number;
                        if (VoiceAvailable(unpadded)) return unpadded;
                        // CharacterCreation's UI sound routes point to these existing clips.
                        // All three Gunter routes share the same AudioClip.
                        string alias = folder switch
                        {
                            "iceking" => prefix + "comm0" + number,
                            "gunter" => prefix + "call2",
                            _ => null
                        };
                        if (alias != null && VoiceAvailable(alias)) return alias;
                    }
                }
                return null;
            }
            return Address(locale) ?? (locale == "en" ? null : Address("en")) ??
                (cue == "QGreeting" ? VoiceAddress(owner, "Greeting", locale, false) : null);
        }

        internal Task PlayNpcVoice(WorldNpcDefinition npc, string cue, string locale, float gain, CancellationToken cancellation, Transform speaker) =>
            PlayServiceVoice(npc?.VoiceOwner, cue, locale, gain, cancellation, speaker, npc?.VoiceAddress(cue, locale));

        internal async Task PlayServiceVoice(string owner, string cue, string locale, float gain, CancellationToken cancellation,
            Transform speaker = null, string address = null, bool waitForEnd = false)
        {
            // Closing a conversation must also cancel a pending greeting when there is no farewell take.
            if (cue == "Farewell") StopConversationVoice(speaker);
            if (!isActiveAndEnabled || string.IsNullOrEmpty(cue) || gain <= 0 || AudioListener.volume <= 0 ||
                cancellation.IsCancellationRequested || CurrentMode is not (Mode.World or Mode.Tutorial)) return;
            bool firstUse = cue.StartsWith("FirstUse", StringComparison.OrdinalIgnoreCase);
            if (address != null && !VoiceAvailable(address)) address = null;
            if (address == null && !string.IsNullOrWhiteSpace(owner)) address = VoiceAddress(owner, cue, locale, firstUse);
            if (address == null) return;
            // AvatarUtil plays CommOut through SoundUtil, independent of the NPC's own voice.
            var voice = cue == "CommOut" ? nanoComVoice : firstUse ? firstUseVoice :
                speaker ? NpcVoice(speaker) : serviceVoice;
            int request = ++voice.Request;
            voice.Pending?.Dispose();
            try
            {
                voice.Pending = ContentAssets.AcquireAsync<AudioClip>(address);
                await voice.Pending.WaitAsync(cancellation);
                if (request != voice.Request) return;
                var clip = voice.Pending.asset as AudioClip;
                if (!clip || !voice.Source || cancellation.IsCancellationRequested) return;
                if (voice.HasAssignedSpeaker && !voice.Speaker) return;
                voice.Source.Stop();
                // CommOut is gated by voice preferences but played by SoundUtil as a UI effect.
                voice.Gain = cue == "CommOut" ? UiEffects.volume : gain;
                if (voice.Speaker) UpdateSpeaker(voice);
                else voice.Source.volume = voice.Gain;
                voice.Source.clip = clip;
                voice.Playing?.Dispose();
                voice.Playing = voice.Pending;
                voice.Pending = null;
                voice.Cancellation = cancellation;
                voice.Source.Play();
#if UNITY_EDITOR || DEBUG
                if (voice.Speaker) NpcVoicePlayed?.Invoke(voice.Speaker, address, voice.Source);
#endif
                while (waitForEnd && request == voice.Request && voice.Source && voice.Source.isPlaying &&
                    !cancellation.IsCancellationRequested) await Task.Yield();
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { if (this && request == voice.Request) Debug.LogWarning("NPC voice " + owner + " / " + cue + ": " + error.Message); }
            finally
            {
                if (request == voice.Request)
                {
                    voice.Pending?.Dispose();
                    voice.Pending = null;
                }
            }
        }

        internal static float SpeakerGain(float distance) => 3f / Mathf.Clamp(distance, 3, 30);

        void UpdateSpeaker(Voice voice)
        {
            var origin = voice.Speaker.position;
            voice.Source.transform.position = origin + Vector3.up;
            float distance = CurrentMode == Mode.World && playerPosition.HasValue
                ? Vector3.Distance(origin, playerPosition.Value) : 0;
            voice.Source.volume = voice.Gain * SpeakerGain(distance);
        }

        void LateUpdate()
        {
            UpdateVoice(serviceVoice);
            UpdateVoice(firstUseVoice);
            UpdateVoice(nanoComVoice);
            foreach (var voice in npcVoices) UpdateVoice(voice);
        }

        void UpdateVoice(Voice voice)
        {
            if (!voice.HasAssignedSpeaker && voice.Playing == null) return;
            bool lostSpeaker = voice.HasAssignedSpeaker && !voice.Speaker;
            if (!voice.Source || lostSpeaker ||
                voice.Pending == null && (voice.Cancellation.IsCancellationRequested || !voice.Source.isPlaying))
            {
                voice.Stop();
                return;
            }
            if (voice.Speaker) UpdateSpeaker(voice);
        }

        public void SetMode(Mode mode)
        {
            if (modeSelected && CurrentMode == mode) return;
            modeSelected = true;
            CurrentMode = mode; nextScan = 0; Ambient.ResetZone();
            if (mode is not (Mode.World or Mode.Loading)) ClearWorldPreload();
            Footing.Select(null);
            StopVoices();
            if (mode != Mode.Creation) StopCreator();
            if (!isActiveAndEnabled) return;
            if (mode == Mode.Creation || mode == Mode.Tutorial)
            { Bgm.Select(null); Ambient.Select(null); }
            else if (mode == Mode.World)
            {
                if (Catalog != null) RefreshWorldAudio(Time.unscaledTime);
            }
            else if (mode != Mode.World)
            { Bgm.Select(MainTheme); Ambient.Select(null); }
        }

        public void PlayCreator()
        {
            SetMode(Mode.Creation);
            if (creatorWanted) return;
            creatorWanted = true;
            Creator.volume = musicEnabled ? musicGain : 0;
            if (!isActiveAndEnabled) return;
            Creator.Play(); CreatorStarts++;
            Debug.Log("RETROBUTION AUDIO: UI loop started " + CreatorTheme);
        }

        public void StopCreator()
        {
            creatorWanted = false;
            if (Creator) Creator.Stop();
        }

        public void SetWorldPosition(Vector3 value, bool inInstance, bool relocated = false, int mapNumber = 0)
        {
            // Published polygons retain Unity X/Z. The native Rust X reflection
            // belongs to Bevy coordinates and must not be applied in Unity.
            playerPosition = value;
            if (worldClips != null && (preloadMap != mapNumber ||
                (new Vector2(value.x, value.z) - preloadPosition).sqrMagnitude > PreloadRadius * PreloadRadius))
                ReleaseWorldClips();
            if (instance != inInstance || worldMap != mapNumber || relocated) { instance = inInstance; worldMap = mapNumber; nextScan = 0; Ambient.ResetZone(); }
        }

        internal void SetWalkingSurface(Collider surface)
        {
            if (!isActiveAndEnabled) return;
            string cue = surface && CurrentMode == Mode.World && !instance && playerPosition.HasValue
                ? Catalog?.WalkingSound(worldMap, playerPosition.Value, surface) : null;
            // Losing foot contact fades the current sound. Landing or dismounting
            // on the same span must not bypass the interval between creaks.
            if (cue == null) Footing.Select(null);
            else if (Time.unscaledTime >= nextCreak && Footing.Select(cue))
                nextCreak = Time.unscaledTime + UnityEngine.Random.Range(30f, 60f);
        }

        // The second KND and Sweet Revenge entrances have no polygons. Their counterparts
        // are maps 15 and 6. An explicit silent polygon still takes precedence.
        internal static string MusicAddress(RetrobutionAudioCatalog.Zone zone, int map)
        {
            if (zone != null) return zone.Address;
            return map switch
            {
                5 => "audio/music/01_knd_training",
                18 => "audio/music/06_sweet_revenge",
                _ => null
            };
        }

        internal static string AmbientAddress(RetrobutionAudioCatalog.Zone zone, int map)
        {
            if (zone != null) return zone.Address;
            return map switch
            {
                5 => "audio/ambient/01_ambient_knd_training",
                18 => "audio/ambient/06_ambient_sweet_revenge",
                // The ammunition depot is inside Skypad Space Port (warps 192 and 226).
                99 => "audio/ambient/13_ambient_skypad_space_port",
                // Warp 3 leads to Flapjack's lair under the generic name "Group Ins".
                // Spring Chicken Cave maps 130–132 share the ambience of maps 133–134.
                2 or 130 or 131 or 132 => LairAmbience,
                _ => map > 0 && FFOne.World.WorldTravelCatalog.Load().LairMaps.Contains(map) ? LairAmbience : null
            };
        }

        public async Task PreloadWorldAsync(Vector3 value, bool inInstance, CancellationToken cancellation, int mapNumber = 0)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!isActiveAndEnabled) return;
            var point = new Vector2(value.x, value.z);
            var addresses = new HashSet<string> { MusicAddress(Catalog.Find(Catalog.Music, point, inInstance), mapNumber),
                AmbientAddress(Catalog.Find(Catalog.Ambient, point, inInstance), mapNumber) };
            if (!inInstance)
            {
                if (RetrobutionMapLayout.Zone(mapNumber, value) == RetrobutionMapLayout.Future)
                    addresses.Add(RetrobutionAudioCatalog.WoodBridge);
                // Include the audible boundaries in the next cell and its loading band.
                foreach (var zone in Catalog.Music.Concat(Catalog.Ambient))
                    if (!zone.Instance && zone.Address != null && zone.NearBoundary(point, PreloadRadius))
                        addresses.Add(zone.Address);
            }
            addresses.Remove(null);
            using var loading = CancellationTokenSource.CreateLinkedTokenSource(cancellation, lifetime.Token);
            preloading?.Cancel();
            preloading = loading;
            var token = loading.Token;
            var assets = new ContentAssets.Scope();
            try
            {
                var clips = await Task.WhenAll(addresses.Select(address => assets.GetAsync<AudioClip>(address, token)));
                foreach (var clip in clips)
                {
                    // The published bundles defer decoding to the first Play. Keep that work
                    // on the loading screen and let it repaint between synchronous decodes.
                    if (!clip || clip.loadState != AudioDataLoadState.Unloaded) continue;
                    await Awaitable.NextFrameAsync(token);
                    token.ThrowIfCancellationRequested();
                    if (!clip.LoadAudioData()) Debug.LogWarning("Unable to prepare world audio " + clip.name);
                }
                token.ThrowIfCancellationRequested();
                // Channels hold their own references while playing or fading. Keep only
                // the latest destination warm, including the nearby zone boundaries.
                ReleaseWorldClips();
                worldClips = assets;
                preloadLifetime = cancellation;
                preloadPosition = point;
                preloadMap = mapNumber;
            }
            finally
            {
                if (preloading == loading) preloading = null;
                if (assets != worldClips) assets.Dispose();
            }
        }

        void ClearWorldPreload()
        {
            preloading?.Cancel();
            ReleaseWorldClips();
        }

        void ReleaseWorldClips()
        {
            preloadLifetime = default;
            worldClips?.Dispose();
            worldClips = null;
        }

        void Update()
        {
            if (preloadLifetime.IsCancellationRequested) ReleaseWorldClips();
            if (modeSelected && Catalog != null && Time.unscaledTime >= nextScan)
            {
                nextScan = Time.unscaledTime + 1;
                if (CurrentMode == Mode.World) RefreshWorldAudio(Time.unscaledTime);
                else if (CurrentMode == Mode.Lobby || CurrentMode == Mode.Loading) Bgm.Select(MainTheme);
            }
            Bgm.Tick(Time.unscaledDeltaTime, CurrentMode != Mode.Tutorial && musicEnabled ? musicGain : 0);
            // CnGuiCharSelection.ResetMusicOff mutes ambience immediately.
            Ambient.Tick(Time.unscaledDeltaTime, WorldAmbienceGain);
            Footing.Tick(Time.unscaledDeltaTime, WorldAmbienceGain);
        }

        void RefreshWorldAudio(float now)
        {
            var player = playerPosition.GetValueOrDefault();
            var position = new Vector2(player.x, player.z);
            var music = Catalog.Find(Catalog.Music, position, instance);
            // A quiet zone or a gap in the catalog must release the previous track.
            Bgm.SelectWorldMusic(MusicAddress(music, worldMap), now);
            var ambient = Catalog.Find(Catalog.Ambient, position, instance);
            if (ambient == null && AmbientAddress(null, worldMap) is string fallback)
                Ambient.Select(fallback);
            else if (ambient != null && ambient.Address != Bgm.TargetAddress)
                Ambient.SelectZone(Catalog.Ambient, position, instance, now);
            else
            {
                Ambient.Select(null);
                Ambient.ResetZone();
            }
        }

        void OnEnable()
        {
            nextScan = 0;
            if (creatorWanted && Creator) Creator.Play();
        }

        void OnDisable()
        {
            StopVoices();
            ClearWorldPreload();
            Bgm?.Stop();
            Ambient?.Stop();
            Footing?.Stop();
            if (UiEffects) UiEffects.Stop();
            if (Creator) Creator.Stop();
        }

        void OnDestroy()
        {
            lifetime?.Cancel();
            lifetime?.Dispose();
            if (Creator) Creator.clip = null;
            creatorClip?.Dispose();
            if (sourceRoot) Destroy(sourceRoot.gameObject);
        }
    }

    public sealed class RetrobutionAudioCatalog
    {
        public sealed class Zone
        {
            public int Index;
            public bool Instance;
            public float Delay;
            public string Address;
            public Vector2[] Points;
            internal bool NearBoundary(Vector2 point, float radius)
            {
                for (int i = 0, j = Points.Length - 1; i < Points.Length; j = i++)
                {
                    var offset = point - Points[j];
                    var edge = Points[i] - Points[j];
                    float t = edge.sqrMagnitude > 0 ? Mathf.Clamp01(Vector2.Dot(offset, edge) / edge.sqrMagnitude) : 0;
                    if ((offset - edge * t).sqrMagnitude <= radius * radius) return true;
                }
                return false;
            }

            public bool Contains(Vector2 point)
            {
                bool inside = false;
                for (int i = 0, j = Points.Length - 1; i < Points.Length; j = i++)
                {
                    var a = Points[i]; var b = Points[j];
                    if ((a.y > point.y) != (b.y > point.y) && point.x < (b.x - a.x) * (point.y - a.y) / (b.y - a.y) + a.x)
                        inside = !inside;
                }
                return inside;
            }
        }
        public Zone[] Music { get; }
        public Zone[] Ambient { get; }
        const string BridgeKey = "sfx/environment/woodbridge";
        internal const string WoodBridge = "audio/" + BridgeKey;
        readonly Vector3[] bridgeEmitters;

        public RetrobutionAudioCatalog(JObject document)
        {
            if ((string)document["schema"] != "ffone.retrobution-world-audio.v1") throw new InvalidOperationException("Unsupported world audio catalog.");
            Music = Read(document["musicZones"]); Ambient = Read(document["ambientZones"]);
            // Environment points use native X, unlike the already converted music polygons.
            bridgeEmitters = document["environmentTiles"].Where(tile => (string)tile["scope"] == "worldMap")
                .SelectMany(tile => tile["emitters"]).Where(row => (string)row["logicalKey"] == BridgeKey)
                .Select(row => row["position"]).Select(p => new Vector3(-(float)p[0], (float)p[1], (float)p[2])).ToArray();
        }

        internal string WalkingSound(int map, Vector3 player, Collider deck)
        {
            if (RetrobutionMapLayout.Zone(map, player) != RetrobutionMapLayout.Future) return null;
            // Road meshes can span a whole block. Their bounds include the bridge
            // emitters even when there is no pavement beneath those points.
            var bounds = deck.bounds;
            foreach (var point in bridgeEmitters)
                if (bounds.Contains(point) && deck.Raycast(new Ray(point + Vector3.up * 2, Vector3.down), out var hit, 4)
                    && hit.normal.y > .5f) return WoodBridge;
            return null;
        }

        static Zone[] Read(JToken rows) => rows.Select(row => new Zone {
            Index = (int)row["index"], Instance = (bool)row["instance"], Delay = (float)row["delaySeconds"],
            Address = row["logicalKey"].Type == JTokenType.Null ? null : "audio/" + (string)row["logicalKey"],
            Points = row["points"].Select(p => new Vector2((float)p[0], (float)p[1])).ToArray()
        }).ToArray();
        public Zone Find(Zone[] zones, Vector2 point, bool instance) => zones.FirstOrDefault(z => z.Instance == instance && z.Contains(point));
    }

    // Latest request wins while Addressables is pending. Fade the old source only
    // once the new clip is ready; stale loads can never replace a newer mode.
    public sealed class RetrobutionAudioChannel
    {
        public const float FadeOutSeconds = .5f, FadeInSeconds = 1;
        const float WorldMusicRepeatDelay = 180;
        public AudioSource Source { get; }
        public string TargetAddress { get; private set; }
        public string CurrentAddress { get; private set; }
        public int Starts { get; private set; }
        readonly bool looping;
        readonly CancellationToken cancellation;
        readonly System.Collections.Generic.Dictionary<string, float> lastEnded = new();
        int version;
        bool forceZoneSelection = true;
        AudioClip pending;
        ContentAssets.Request replacement, playingClip;
        bool ready, fadingOut, loading, fadeIn;
        bool wasPlaying;
        float replayAfter;
        float envelope = 1, fadeFrom = 1, elapsed;

        public RetrobutionAudioChannel(AudioSource source, bool loop, CancellationToken token)
        {
            Source = source;
            looping = loop;
            Source.loop = loop;
            cancellation = token;
            token.Register(Stop, useSynchronizationContext: true);
        }

        internal void Stop()
        {
            CancelReplacement();
            if (Source)
            {
                Source.Stop();
                Source.clip = null;
            }
            playingClip?.Dispose();
            playingClip = null;
            TargetAddress = CurrentAddress = null;
            replayAfter = 0;
            wasPlaying = fadeIn = false;
            ResetZone();
        }

        void CancelReplacement()
        {
            ++version;
            pending = null;
            ready = loading = fadingOut = false;
            replacement?.Dispose();
            replacement = null;
        }

        public void ResetZone() => forceZoneSelection = true;

        internal bool SelectWorldMusic(string address, float now)
        {
            ObserveMusicEnd(now);
            if (address == TargetAddress && now < replayAfter) return false;
            return Select(address);
        }

        void ObserveMusicEnd(float now)
        {
            if (looping) return;
            bool playing = Source.isPlaying;
            if (wasPlaying && !playing)
            {
                if (CurrentAddress != null && CurrentAddress == TargetAddress)
                    replayAfter = now + WorldMusicRepeatDelay;
                if (playingClip != null)
                {
                    Source.clip = null;
                    playingClip.Dispose();
                    playingClip = null;
                }
            }
            wasPlaying = playing;
        }

        public void SelectZone(RetrobutionAudioCatalog.Zone[] zones, Vector2 point, bool instance, float now)
        {
            var zone = zones.FirstOrDefault(z => z.Instance == instance && z.Contains(point));
            if (zone == null) return;
            bool force = forceZoneSelection; forceZoneSelection = false;
            if (force || !lastEnded.TryGetValue(zone.Address ?? "", out float last) || last + zone.Delay < now)
            {
                Select(zone.Address);
            }
        }
        public bool Select(string address)
        {
            if (cancellation.IsCancellationRequested || !Source) return false;
            if (TargetAddress == address && (loading || ready || fadingOut || CurrentAddress == address && (address == null || Source.isPlaying))) return false;
            CancelReplacement();
            TargetAddress = address;
            if (address != null && address == CurrentAddress && Source.isPlaying)
            {
                // A rapid return cancels the pending replacement and retains the
                // playing clip's sample position, rather than restarting it.
                fadeIn = true; elapsed = envelope * FadeInSeconds;
                return false;
            }
            replayAfter = 0;
            loading = address != null;
            if (address == null) Queue(null);
            else _ = LoadAsync(address, version);
            return true;
        }
        async Task LoadAsync(string address, int request)
        {
            try
            {
                if (Application.isPlaying) await ContentAssets.InitializeAsync(cancellation);
                if (request != version || !Source) return;
                replacement = ContentAssets.AcquireAsync<AudioClip>(address);
                await replacement.WaitAsync(cancellation);
                if (request != version || cancellation.IsCancellationRequested || !Source) return;
                var clip = replacement.asset as AudioClip;
                if (!clip) Debug.LogWarning("Missing Retrobution audio: " + address);
                Queue(clip);
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { if (request == version) { Debug.LogException(error); Queue(null); } }
            finally
            {
                if (request == version && !pending)
                {
                    replacement?.Dispose();
                    replacement = null;
                    loading = false;
                }
            }
        }
        public void SelectClip(AudioClip clip)
        {
            if (cancellation.IsCancellationRequested || !Source) return;
            CancelReplacement();
            TargetAddress = clip ? clip.name : null;
            Queue(clip);
        }

        void Queue(AudioClip clip)
        {
            pending = clip; ready = true; loading = false;
            if (fadingOut) return;
            fadingOut = Source.isPlaying; fadeIn = fadingOut; fadeFrom = envelope; elapsed = 0;
        }
        public void Tick(float delta, float gain) => Tick(delta, gain, Time.unscaledTime);

        internal void Tick(float delta, float gain, float now)
        {
            if (!Source) { Stop(); return; }
            ObserveMusicEnd(now);
            if (ready)
            {
                if (fadingOut)
                {
                    elapsed += delta; envelope = fadeFrom * (1 - Mathf.Clamp01(elapsed / FadeOutSeconds));
                    if (elapsed < FadeOutSeconds) { Source.volume = envelope * gain; return; }
                }
                Source.Stop(); wasPlaying = false; Source.clip = pending; Source.loop = looping;
                playingClip?.Dispose();
                playingClip = replacement;
                replacement = null;
                CurrentAddress = TargetAddress; ready = fadingOut = false; elapsed = 0;
                envelope = pending && fadeIn ? 0 : 1;
                if (pending)
                {
                    Source.Play(); Starts++;
                    wasPlaying = Source.isPlaying;
                    if (looping) lastEnded[CurrentAddress] = now + pending.length;
                    Debug.Log("RETROBUTION AUDIO: " + CurrentAddress);
                }
                pending = null;
            }
            else if (!loading && Source.clip && fadeIn) { elapsed += delta; envelope = Mathf.Clamp01(elapsed / FadeInSeconds); }
            Source.volume = envelope * gain;
        }
    }
}
