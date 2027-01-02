using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.Network;
using FFOne.UI;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace FFOne.World
{
    // An interest ID survives asset loading. The server alone consumes the egg and grants its reward.
    internal sealed class NativeWorldShinies : MonoBehaviour
    {
        internal sealed class Definition
        {
            internal string Resource, NameEn, NameRu;
            internal bool TreasureOnly;
            internal int PickupEffect;

            internal string Name(string language) => language == "ru" ? NameRu : NameEn;
        }
        sealed class Egg
        {
            internal ShinyInterest Interest;
            internal Definition Definition;
            internal readonly ContentAssets.Scope Assets = new();
            internal GameObject Root;
            internal WorldTrigger Trigger;
            internal bool Touched, Loading;

            internal void ReleaseModel()
            {
                if (Root)
                {
                    Root.SetActive(false);
                    Destroy(Root);
                    Root = null;
                }
                Trigger = null;
                Assets.Dispose();
            }
        }
        static Dictionary<int, Definition> definitions;
        // The detector follows server interest even while photo mode freezes
        // model changes or a definition has no published mesh.
        readonly Dictionary<int, ShinyInterest> interests = new();
        readonly Dictionary<int, Egg> eggs = new();
        readonly Dictionary<int, ShinyInterest> photoChanges = new();
        readonly ContentAssets.Scope pickupAssets = new();
        NetworkWorldController world;
        GameplayUiSession session;
        FusionClient client;
        CancellationToken lifetime;
        NativeBuffPresentation playerBuffs;
        Egg pending;
        ShinyInterest findersSite;

        internal IReadOnlyCollection<ShinyInterest> Interests => interests.Values;
        internal event Action<int> PickupSound;
        internal event Action<int, int> PickedUp;

        internal bool ModelsPending
        {
            get
            {
                if (!world) return false;
                foreach (var egg in eggs.Values)
                    if (egg.Loading && egg.Interest.Map == world.MapNumber) return true;
                return false;
            }
        }

        internal static NativeWorldShinies Create(NetworkWorldController owner, GameplayUiSession session,
            FusionClient client, CancellationToken lifetime)
        {
            var holder = new GameObject("Network E.G.G. interests");
            holder.transform.SetParent(owner.transform, false);
            var shinies = holder.AddComponent<NativeWorldShinies>();
            shinies.world = owner;
            shinies.session = session;
            shinies.client = client;
            shinies.lifetime = lifetime;
            shinies.playerBuffs = owner.Player.GetComponent<NativeBuffPresentation>();
            return shinies;
        }

        static Dictionary<int, Definition> Read(NativeDataDocument d)
        {
            int Child(int p, string key) => p < 0 ? -1 : d.Children(p).Where(i => d.Nodes[i].Key == key).DefaultIfEmpty(-1).First();
            string Field(int p, string key) { int i = Child(p, key); return i < 0 ? null : d.Nodes[i].Value; }
            int Number(int p, string key) => int.TryParse(Field(p, key), out int n) ? n : 0;
            int table = Child(0, "m_pShinyTable");
            var meshes = d.Children(Child(table, "m_pShinyMeshData")).ToArray();
            var result = new Dictionary<int, Definition>();
            int index = 0;
            foreach (var row in d.Children(Child(table, "m_pShinyData")))
            {
                int id = index++, mesh = Number(row, "m_iMesh");
                if (mesh <= 0 || mesh >= meshes.Length) continue;
                string model = Field(meshes[mesh], "m_pstrMMeshModelString")?.Trim();
                if (string.IsNullOrEmpty(model) || model == "null") continue;
                int effect = Number(row, "m_iGetEffect");
                result[id] = new Definition {
                    Resource = $"characters/shinies/{model}/{model}",
                    TreasureOnly = Field(meshes[mesh], "ffoneTreasureOnly") == "true",
                    PickupEffect = effect > 0 ? effect : 397
                };
            }
            // Studio-authored egg variants can share a model and choose independent visibility.
            var tables = Child(Child(0, "_ffone"), "tables");
            if (tables < 0) return result;
            var original = new Dictionary<int, Definition>(result);
            foreach (int extra in d.Children(tables))
            {
                int authored = Child(Child(Child(extra, "value"), "ffone_egg_tips"), "EggTypes");
                if (authored < 0) continue;
                foreach (int row in d.Children(authored))
                {
                    if (!original.TryGetValue(Number(row, "ModelType"), out var source)) continue;
                    result[Number(row, "Id")] = new Definition { Resource = source.Resource,
                        NameEn = Field(row, "NameEn"), NameRu = Field(row, "NameRu"),
                        TreasureOnly = Field(row, "Visible") == "false" || source.TreasureOnly, PickupEffect = source.PickupEffect };
                }
            }
            return result;
        }

        internal static Definition Find(int type)
        {
            definitions ??= ContentAssets.Read<NativeDataDocument, Dictionary<int, Definition>>(NativeData.Resource("data/tables/xdt"), Read);
            return definitions.GetValueOrDefault(type);
        }

        internal void Receive(ProtocolFrame frame)
        {
            switch (frame.PacketType)
            {
                case ProtocolTravel.WarpOk:
                    Clear();
                    break;
                case ProtocolShiny.PickupOk:
                case ProtocolShiny.PickupFail:
                    Acknowledged(frame, PickupSound, PickedUp);
                    break;
                case ProtocolShiny.FindersSite:
                    if (ProtocolShiny.TryDecode(frame, out var sites)) findersSite = sites[0];
                    break;
                case ProtocolShiny.Enter:
                case ProtocolShiny.Leave:
                case ProtocolShiny.New:
                case ProtocolShiny.Around:
                case ProtocolShiny.RemoveAround:
                    if (!ProtocolShiny.TryDecode(frame, out var changes)) return;
                    foreach (var value in changes)
                    {
                        if (value.Id == findersSite?.Id) findersSite = null;
                        if (value.Removed) interests.Remove(value.Id);
                        else interests[value.Id] = value;
                        Apply(value);
                    }
                    break;
            }
        }

        void Apply(ShinyInterest value)
        {
            if (world && world.PhotoMode)
            {
                if (value.Removed && !eggs.ContainsKey(value.Id)) photoChanges.Remove(value.Id);
                else photoChanges[value.Id] = value;
                return;
            }
            if (eggs.TryGetValue(value.Id, out var previous))
            {
                if (!value.Removed && previous.Interest.Type == value.Type)
                {
                    previous.Interest = value;
                    if (previous.Root) previous.Root.transform.position = WorldCoordinates.FromServer(value.X, value.Y, value.Z);
                    return;
                }
                eggs.Remove(value.Id);
                previous.ReleaseModel();
            }
            if (value.Removed) return;
            var definition = Find(value.Type);
            if (definition == null) return;
            var egg = new Egg { Interest = value, Definition = definition };
            eggs[value.Id] = egg;
            _ = LoadModel(egg, destroyCancellationToken);
        }

        async Task LoadModel(Egg egg, CancellationToken cancellation)
        {
            bool Current() => !cancellation.IsCancellationRequested && !lifetime.IsCancellationRequested && world &&
                eggs.TryGetValue(egg.Interest.Id, out var current) && current == egg;
            egg.Loading = true;
            bool published = false;
            try
            {
                var prefab = await NativeModelAssets.PreloadAsync(egg.Definition.Resource, cancellation, egg.Assets);
                if (!Current()) return;
                if (!prefab)
                {
                    var replicas = world.Replicas;
                    if (replicas) replicas.ContentFailure("Missing published E.G.G. model " + egg.Definition.Resource);
                    return;
                }
                egg.Root = Instantiate(prefab, transform);
                if (!egg.Root.TryGetComponent(out egg.Trigger))
                {
                    var replicas = world.Replicas;
                    if (replicas) replicas.ContentFailure("Missing E.G.G. trigger on " + egg.Definition.Resource);
                    return;
                }
                egg.Root.name = "E.G.G. " + egg.Interest.Id;
                ApplyShell(egg.Root, egg.Interest.Type);
                egg.Root.transform.SetPositionAndRotation(WorldCoordinates.FromServer(egg.Interest.X, egg.Interest.Y, egg.Interest.Z), Quaternion.identity);
                var animation = egg.Root.GetComponentInChildren<Animation>(true);
                if (animation && animation["stand1"] != null) { animation["stand1"].wrapMode = WrapMode.Loop; animation.Play("stand1"); }
                Show(egg);
                published = true;
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                var replicas = Current() ? world.Replicas : null;
                if (replicas) replicas.ContentFailure("E.G.G. model: " + error.Message);
            }
            finally
            {
                egg.Loading = false;
                if (!published) egg.ReleaseModel();
            }
        }

        internal static void ApplyShell(GameObject root, int type)
        {
            if (type != ProtocolShiny.WhiteCocoEgg) return;
            // This variant shares the secret egg mesh. Keep its original
            // green material intact for every other authored placement.
            var shell = new MaterialPropertyBlock();
            shell.SetTexture("_MainTex", Texture2D.whiteTexture);
            shell.SetVector("_Color", new Vector4(.22f, .21f, .18f, 1));
            shell.SetVector("_Emission", new Vector4(.34f, .36f, .41f, 1));
            foreach (var renderer in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                renderer.SetPropertyBlock(shell);
            var light = root.GetComponentInChildren<Light>(true);
            if (light) light.color = Color.white;
        }

        void Show(Egg egg)
        {
            bool visible = isActiveAndEnabled && egg.Interest.Map == world.MapNumber &&
                (!egg.Definition.TreasureOnly || session.Buffs.Has(ProtocolShiny.FindersBuff));
            if (egg.Root && egg.Root.activeSelf != visible) egg.Root.SetActive(visible);
        }

        void OnEnable()
        {
            if (!world) return;
            foreach (var egg in eggs.Values) Show(egg);
        }

        void OnDisable()
        {
            foreach (var egg in eggs.Values)
                if (egg.Root) egg.Root.SetActive(false);
        }

        void Update()
        {
            if (!world || !world.Player || world.PhotoMode || lifetime.IsCancellationRequested) return;
            if (findersSite != null && findersSite.Map == world.MapNumber && world.IsReady)
            {
                var site = findersSite;
                findersSite = null;
                _ = CheckSite(site);
            }
            if (photoChanges.Count != 0)
            {
                foreach (var value in photoChanges.Values) Apply(value);
                photoChanges.Clear();
            }
            bool alive = session.Snapshot.Hp > 0;
            foreach (var egg in eggs.Values)
            {
                if (!egg.Root) continue;
                Show(egg);
                bool contact = egg.Root.activeInHierarchy && world.Touching(egg.Trigger);
                if (!contact) egg.Touched = false;
                if (!contact || egg.Touched || pending != null || !alive || !world.LocalReady || !world.MovementEnabled || world.Riding || world.Ziplining) continue;
                egg.Touched = true;
                pending = egg;
                _ = Send(egg);
            }
        }

        // Landings in the server table were sampled for an avatar. Check the
        // current scene as well. A downward ray from the sky sees one-sided
        // roofs and liquid sheets that an upward ray from the ground can miss.
        internal static int? FindersFloor(PhysicsScene physics, Vector3 sample, WorldStreamer stream)
        {
            const float altitude = 1024;
            if (!physics.Raycast(sample + Vector3.up * altitude, Vector3.down, out var hit, altitude + 2,
                    Physics.AllLayers, QueryTriggerInteraction.Ignore) ||
                hit.normal.y < .8f || hit.point.y > sample.y + .3f ||
                hit.collider.gameObject.layer is SurfaceInfection.WaterLayer or SurfaceInfection.FusionMatterLayer ||
                stream && !stream.Owns(hit.collider) ||
                Immersion.Sample(physics, hit.point, .02f).HasSurface) return null;

            var bottom = hit.point + Vector3.up * .55f;
            var top = hit.point + Vector3.up * 1.3f;
            if (physics.OverlapCapsule(bottom, top, .4f, new Collider[1], Physics.AllLayers,
                    QueryTriggerInteraction.Ignore) > 0) return null;
            return Mathf.RoundToInt(hit.point.y * 100);
        }

        async Task CheckSite(ShinyInterest site)
        {
            using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime, destroyCancellationToken);
            try
            {
                var sample = WorldCoordinates.FromServer(site.X, site.Y, site.Z);
                int? z = FindersFloor(world.gameObject.scene.GetPhysicsScene(), sample, world.Stream);
                await client.ConfirmFindersFloorAsync(site.Id, z, request.Token);
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { if (this) Debug.LogWarning("Finders Keepers: " + error.Message); }
        }

        async Task Send(Egg egg)
        {
            using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime, destroyCancellationToken);
            try { await client.PickupShinyAsync(egg.Interest.Id, request.Token); }
            catch (Exception error)
            {
                if (pending == egg) pending = null;
                if (error is not OperationCanceledException && this) Debug.LogWarning("E.G.G. pickup: " + error.Message);
            }
        }

        internal void Acknowledged(ProtocolFrame reply, Action<int> playPickup, Action<int, int> onPickedUp = null)
        {
            // The reply has no entity ID. Update permits only one outstanding
            // pickup, which survives the preceding removal of the egg model.
            if (pending == null || reply.PacketType is not (ProtocolShiny.PickupOk or ProtocolShiny.PickupFail)) return;
            var (skill, buff) = ProtocolShiny.PickupReward(reply);
            var egg = pending;
            pending = null;
            if (reply.PacketType == ProtocolShiny.PickupFail) return;
            onPickedUp?.Invoke(skill, buff);
            if (world && world.PhotoMode) return;
            if (buff > 0 && playerBuffs) playerBuffs.ReplayActiveInstant(buff);
            playPickup?.Invoke(skill);
            var at = WorldCoordinates.FromServer(egg.Interest.X, egg.Interest.Y, egg.Interest.Z);
            var definition = WorldCombatEffects.Find(egg.Definition.PickupEffect);
            if (definition)
            {
                NativeCombatEffect.Spawn(transform, definition, world.View, at);
                return;
            }
            if (ContentAssets.Known(EffectPrefabs.Resource(egg.Definition.PickupEffect)))
            {
                NativeCombatEffect.Spawn(transform, egg.Definition.PickupEffect, 1, false, world.View, -1, at);
                return;
            }
            if (egg.Definition.PickupEffect != 397) return;
            // This effect can outlive the egg that triggered it.
            var prefab = NativeModelAssets.Load("effects/shinies/pickup/shineni_ai", pickupAssets);
            if (!prefab) return;
            var pickup = Instantiate(prefab, at, Quaternion.identity, transform);
            var animation = pickup.GetComponentInChildren<Animation>(true);
            if (animation && animation.clip)
            {
                animation[animation.clip.name].wrapMode = WrapMode.Once;
                animation.Play();
                Destroy(pickup, animation.clip.length);
            }
            else Destroy(pickup, 1);
        }

        internal void Clear()
        {
            findersSite = null;
            interests.Clear();
            photoChanges.Clear();
            foreach (var egg in eggs.Values) egg.ReleaseModel();
            eggs.Clear(); pending = null;
        }

        void OnDestroy()
        {
            Clear();
            pickupAssets.Dispose();
        }
    }
}
