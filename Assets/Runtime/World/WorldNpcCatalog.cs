using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FFOne.Content;
using UnityEngine;

namespace FFOne.World
{
    [Serializable]
    internal sealed class NpcDialogue
    {
        public int ty;
        public bool airborne;
        public string en = "What do you think you are doing?";
        public string ru = "Ты чего это делаешь?";

        internal string Reply(string language) => language == "ru" ? ru : en;
    }

    public sealed class WorldNpcDefinition
    {
        public int Type, MaxHp, Team, Category, AiType, Effect, SightRange, Style;
        public int MapIcon, Sound, EruptionSkill;
        public bool Hostile => Team == 2;
        internal bool IsFusionBoss;
        internal bool IsFusionPortal;
        internal bool IsNanoStation => Category == 8;
        // WOOSH shares the warp service and its legacy icon with S.C.A.M.P.E.R.
        internal static bool IsWooshOperator(int type) => type is >= 973 and <= 976;
        internal bool HorizontalLook => IsFusionPortal || IsNanoStation;
        internal bool FixedConversationHeading;
        internal bool AmbientOnly;
        internal bool IsWarpAgent;
        internal const int AlwaysInteractiveLocation = 112;
        internal bool IsWarpContact;
        internal bool HasLocationService => Category == AlwaysInteractiveLocation || IsVendor || IsBank || IsWarpContact;
        internal string MapIconAddress, OverheadIconAddress;
        internal int OverheadEffect;
        // ES681 supplies a single camera-facing particle. A custom texture replaces
        // its symbol on the instance, leaving the shared effect material intact.
        internal int ServiceIcon(bool? raceRunning) => !string.IsNullOrEmpty(OverheadIconAddress) ? 681 :
            OverheadEffect > 0 ? OverheadEffect : Category switch
        {
            // The infected-zone Dexbots have the warp map symbol, but no ES number.
            // Static Fusion gates also use type 5 and must not acquire a second sign.
            5 when Effect == 681 || IsWarpAgent => 681,
            // The combine service belongs to the attendant beside the decorative pot.
            26 when Effect == 825 => Effect,
            // NpcMoveController.MakeGameIcon waits for the player's race state.
            13 when raceRunning == false && Effect == 685 => Effect,
            14 when raceRunning == true && Effect == 685 => Effect,
            15 when Effect is 681 or 683 => Effect,
            16 when Effect == 682 => Effect,
            _ when IsVendor && Effect is >= 672 and <= 678 or 824 or 825 or 826 => Effect,
            _ => 0
        };
        internal (int Id, int Motion)[] SkillMotions = Array.Empty<(int, int)>();
        public bool IsGroupNpc => Team == 1 && (Category == 6 || AiType > 0 && AiType < 11);
        internal NpcDialogue Dialogue { get; set; }
        internal const int BodyLayer = 2; // Ignore Raycast. Physics.IgnoreRaycastLayer is a bitmask.
        internal bool BlocksPlayer => Team == 1 && !HiddenMarker &&
            (HnpcAppearance >= 0 || !string.IsNullOrEmpty(Model));

        internal bool AllowsConversation(bool airborne, bool onHead) =>
            !onHead && (!airborne || Dialogue?.airborne == true);

        internal string HeadReply(string language) => (Dialogue ?? new NpcDialogue()).Reply(language);

        internal BoxCollider CreateBody(Transform root, Transform head)
        {
            if (!BlocksPlayer) return null;
            // Keep the large interaction trigger independent. A flat top supports
            // the player without sliding down the interaction capsule's dome.
            var body = new GameObject("NPC body") { layer = BodyLayer };
            body.transform.SetParent(root, false);
            float height = head ? root.InverseTransformPoint(head.position).y + Mathf.Clamp(Height * .15f, .12f, .42f) : Height;
            if (height <= .1f) height = Mathf.Max(.2f, Height);
            float radius = Mathf.Clamp(Radius, .15f, height * .32f);
            var collider = body.AddComponent<BoxCollider>();
            collider.size = new Vector3(2 * radius, height, 2 * radius);
            collider.center = Vector3.up * (.5f * height);
            return collider;
        }
        // XDT has one legacy bank probe among the category 111 mission locations.
        const int BankLocation = 686;
        public bool IsBank => Category is 12 or 50 || Category == 111 && Type == BankLocation;
        public bool HiddenMarker => Category >= 100 && HnpcAppearance < 0;
        public bool IsVendor;
        public float Scale, Height, Radius, AttackDelay;
        public float WalkAnimationSpeed = 1, RunAnimationSpeed = 1;
        public string Name, Model, VoiceOwner;
        internal Dictionary<string, NpcMediaBinding> VoiceOverrides;
        internal string VoiceAddress(string cue, string locale) =>
            cue != null && VoiceOverrides != null && VoiceOverrides.TryGetValue(cue, out var media)
                ? media.Address(locale) : null;
        public string[] IdleClips;
        public int GreetingId, BarkerType, ServiceNumber;
        public string Greeting;
        public int[] BarkSets;
        public int HnpcAppearance;
    }

    /// <summary>Projects only NPC rows and the accepted native model routes; no giant JObject is retained.</summary>
    public sealed class WorldNpcCatalog
    {
        // Exact renderless primary RXcom prefab. The renderer-based native model
        // exporter omits this owner; recovery preserves its MeshFilter and clips.
        // Source identity and replay: docs/recall-point-rxcom.md.
        public const string RecallPointModel = "ffone/6949aa01f8c678a3f4f3390964a8aaf8";
        readonly Dictionary<int, WorldNpcDefinition> definitions = new();
        readonly Dictionary<int, string[]> barkLines = new();
        public string BarkLine(int set, int slot) => slot >= 0 && slot < 4 && barkLines.TryGetValue(set, out var lines) ? lines[slot] : "";
        static WorldNpcCatalog cached;
        public IEnumerable<WorldNpcDefinition> Definitions => definitions.Values;
        public static WorldNpcCatalog Load() => cached ??= ContentAssets.Read<NativeDataDocument, WorldNpcCatalog>(NativeData.Resource("data/tables/xdt"), Read);
        public WorldNpcDefinition Find(int type) => definitions.TryGetValue(type, out var value) ? value : null;
        public static WorldNpcCatalog Read(NativeDataDocument d) => ReadRows(new NativeDataDocument.RowReader(d));

        // A service can use either a character or a fixed object. In particular,
        // warp agents and Fusion portals share type 5. Use the XDT mesh identity.
        static bool IsFixedInstallation(string mesh) => mesh is
            "Nanomachine" or "RXcom" or "ObjectNPC1" or "npc_unstablenano" or
            "npc_fusiongate" or "npc_portalbase" or "npc_key" or "npc_frogwarp" or
            "npc_cocoeggmachine" or "npc_crocpot" or "npc_talkingtree" or
            "npc_timepod" or "npc_kevincar";

        static IEnumerable<(string, string, IEnumerable<string>)> ModelRows(NativeDataDocument.RowReader d)
        {
            foreach (int table in Children(d, Child(d, Child(d, 0, "_ffone"), "tables")))
            {
                if (Text(d, table, "name") != "native_asset_routes") continue;
                int rows = Child(d, Child(d, table, "value"), "m_pCharacterModelData");
                foreach (int row in Children(d, rows))
                    yield return (Text(d, row, "logicalName"), Text(d, row, "glb"),
                        Children(d, Child(d, row, "legacyAliases")).Select(alias => d.Nodes[alias].Value));
            }
        }

        internal static Dictionary<string, string> ModelRoutes(IEnumerable<(string, string, IEnumerable<string>)> rows)
        {
            var routes = new Dictionary<string, string>(StringComparer.Ordinal);
            var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
            var ambiguousAliases = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (name, path, keys) in rows)
            {
                if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(path)) continue;
                routes[name] = path;
                foreach (string key in keys)
                {
                    if (string.IsNullOrEmpty(key)) continue;
                    if (aliases.TryGetValue(key, out var previous) && previous != path) ambiguousAliases.Add(key);
                    else aliases[key] = path;
                }
            }
            // Only unambiguous aliases may fill an absent canonical binding.
            foreach (var alias in aliases)
                if (!routes.ContainsKey(alias.Key) && !ambiguousAliases.Contains(alias.Key)) routes.Add(alias.Key, alias.Value);
            if (!routes.ContainsKey("RXcom")) routes.Add("RXcom", RecallPointModel);
            return routes;
        }

        static WorldNpcCatalog ReadRows(NativeDataDocument.RowReader d)
        {
            var result = new WorldNpcCatalog();
            var vendors = new HashSet<int>();
            foreach (int row in Children(d, Child(d, Child(d, 0, "m_pVendorTable"), "m_pItemData"))) vendors.Add(Number(d, row, "m_iNpcNumber"));
            // Category 25 also covers ambient animals and scenery. Only explicit
            // service, warp and mission bindings make these actors speakers.
            var contacts = new HashSet<int>(vendors);
            var transports = new HashSet<int>();
            foreach (int row in Children(d, Child(d, Child(d, 0, "m_pInstanceTable"), "m_pWarpData")))
                transports.Add(Number(d, row, "m_iNpcNumber"));
            int travel = Child(d, 0, "m_pTransportationTable");
            foreach (string key in new[] { "m_pTransportationWarpLocation", "m_pBroomstickLocation" })
                foreach (int row in Children(d, Child(d, travel, key))) transports.Add(Number(d, row, "m_iNPCID"));
            contacts.UnionWith(transports);
            var instanceTargets = new HashSet<int>();
            foreach (int row in Children(d, Child(d, Child(d, 0, "m_pMissionTable"), "m_pMissionData")))
            {
                contacts.Add(Number(d, row, "m_iHNPCID"));
                contacts.Add(Number(d, row, "m_iHTerminatorNPCID"));
                if (Number(d, row, "m_iRequireInstanceID") <= 0) continue;
                var types = WorldMissionCatalog.Array(d, row, "m_iCSUEnemyID", 3);
                var counts = WorldMissionCatalog.Array(d, row, "m_iCSUNumToKill", 3);
                for (int i = 0; i < types.Length; i++)
                    if (counts[i] == 1) instanceTargets.Add(types[i]);
            }
            var routes = ModelRoutes(ModelRows(d));
            int npc = Child(d, 0, "m_pNpcTable");
            var meshes = new List<int>(Children(d, Child(d, npc, "m_pNpcMeshData")));
            var barks = new List<int>(Children(d, Child(d, npc, "m_pNpcBarkerData")));
            var strings = new List<int>(Children(d, Child(d, npc, "m_pNpcStringData")));
            foreach (int row in Children(d, Child(d, npc, "m_pNpcData")))
            {
                int type = Number(d, row, "m_iNpcNumber"); if (type <= 0) continue;
                int mesh = Number(d, row, "m_iMesh"), name = Number(d, row, "m_iNpcName");
                // A speaker can share a voice bank through m_iComment while keeping its own name and greeting.
                int comment = Number(d, row, "m_iComment");
                string voiceOwner = comment > 0 && comment < strings.Count ? Text(d, strings[comment], "m_strComment2").Trim() : "";
                if (voiceOwner.Length == 0 && comment != name && name >= 0 && name < strings.Count)
                    voiceOwner = Text(d, strings[name], "m_strComment2").Trim();
                string logical = mesh >= 0 && mesh < meshes.Count ? Text(d, meshes[mesh], "m_pstrMMeshModelString") : "";
                // Fusion voice folders follow the mesh name without separators. Their XDT
                // comment is often blank, including the tutorial's first boss.
                if (voiceOwner.Length == 0 && logical.StartsWith("fusion_", StringComparison.OrdinalIgnoreCase))
                    voiceOwner = logical.Replace("_", "");
                routes.TryGetValue(logical, out var model);
                var sets = new List<int>();
                void AddSet(int set)
                {
                    if (set <= 0 || set >= barks.Count || sets.Contains(set)) return;
                    sets.Add(set);
                    if (result.barkLines.ContainsKey(set)) return;
                    int source = barks[set];
                    result.barkLines[set] = new[] { Text(d,source,"m_strName"), Text(d,source,"m_strComment"),
                        Text(d,source,"m_strComment1"), Text(d,source,"m_strComment2") };
                }
                AddSet(Number(d, row, "m_iBarkerNumber"));
                foreach (int child in Children(d, Child(d, row, "_ffoneBarkerSets")))
                    if (int.TryParse(d.Nodes[child].Value, out int set)) AddSet(set);
                int category = Number(d, row, "m_iNpcType");
                bool human = Number(d, row, "m_iHNpc") != 0;
                int team = Number(d, row, "m_iTeam"), icon = Number(d, row, "m_iMapIcon");
                float scale = Real(d, row, "m_fScale", 1);
                // NPC character GLBs are in metres. Some XDT rows still include the
                // centimetre conversion. Props and mobs use their own model units.
                if (!human && Mathf.Approximately(scale, .01f) && logical.StartsWith("npc_", StringComparison.OrdinalIgnoreCase))
                    scale = 1;
                result.definitions[type] = new WorldNpcDefinition { Type = type, MaxHp = Number(d, row, "m_iHP"), Team = team,
                    // Later lairs use the normal mob icon for some bosses. Merely sharing
                    // a Fusion rig (e.g. the Megawatt swarms) does not make a boss.
                    IsFusionBoss = team == 2 && logical.StartsWith("fusion_", StringComparison.OrdinalIgnoreCase) &&
                        (icon == 19 || instanceTargets.Contains(type)),
                    SkillMotions = new[] {
                        (Number(d, row, "m_iMegaType"), Number(d, row, "m_iMegaAni")),
                        (Number(d, row, "m_iActiveSkill1"), Number(d, row, "m_iActiveSkill1Ani")),
                        (Number(d, row, "m_iActiveSkill2"), Number(d, row, "m_iActiveSkill2Ani")),
                        (Number(d, row, "m_iSupportSkill"), Number(d, row, "m_iSupportSkillAni")) },
                    MapIcon = WorldNpcDefinition.IsWooshOperator(type) ? 34 : icon, Sound = Number(d, row, "m_iSound"),
                    Style = Child(d, row, "m_iNpcStyle") >= 0 ? Number(d, row, "m_iNpcStyle") : -1,
                    AiType = Number(d, row, "m_iAiType"), Category = category, SightRange = Number(d, row, "m_iSightRange"), Effect = Number(d, row, "m_iEffect"), EruptionSkill = Number(d, row, "m_iMegaType"),
                    IsVendor = vendors.Contains(type) || category == 2,
                    IsWarpContact = transports.Contains(type),
                    MapIconAddress = Text(d, row, "_ffoneMapIcon").Trim(),
                    OverheadEffect = Number(d, row, "_ffoneOverheadEffect"),
                    OverheadIconAddress = Text(d, row, "_ffoneOverheadIcon").Trim(),
                    FixedConversationHeading = !human && IsFixedInstallation(logical),
                    IsFusionPortal = !human && logical == "npc_fusiongate",
                    IsWarpAgent = category == 5 && logical == "npc_dexbot1" && Number(d, row, "m_iMapIcon") == 14,
                    AmbientOnly = category == 25 && Number(d, row, "m_iTeam") != 2 && !contacts.Contains(type),
                    ServiceNumber = Number(d, row, "m_iServiceNumber"),
                    BarkerType = Number(d,row,"m_iBarkerType"), GreetingId = name, Greeting = name >= 0 && name < strings.Count ? Text(d, strings[name], "m_strComment") : "",
                    BarkSets = sets.Count > 0 ? sets.ToArray() : Array.Empty<int>(),
                    Name = name >= 0 && name < strings.Count ? Text(d, strings[name], "m_strName") : type.ToString(),
                    VoiceOwner = voiceOwner,
                    IdleClips = human && mesh > 0 && mesh < meshes.Count ? new[] {
                        logical.Trim().ToLowerInvariant(), Text(d, meshes[mesh], "m_pstrMTextureString").Trim().ToLowerInvariant(),
                        Text(d, meshes[mesh], "m_pstrMTextureString2").Trim().ToLowerInvariant() } : null,
                    Model = model, HnpcAppearance = human ? Number(d, row, "m_iHNpcNum") : -1,
                    Scale = scale, Height = Number(d, row, "m_iHeight") / 100f,
                    Radius = Number(d, row, "m_iRadius") / 100f,
                    AttackDelay = Number(d, row, "m_iDelayTime") * .1f,
                    WalkAnimationSpeed = AnimationSpeed(d, row, "m_fWalkAnimationSpeed"),
                    RunAnimationSpeed = AnimationSpeed(d, row, "m_fRunAnimationSpeed") };
            }
            foreach (var media in NpcMediaBinding.Read(d, npc))
            {
                if (media.Cue == NpcMediaBinding.Portrait || !result.definitions.TryGetValue(media.Npc, out var definition)) continue;
                definition.VoiceOverrides ??= new Dictionary<string, NpcMediaBinding>(StringComparer.Ordinal);
                definition.VoiceOverrides[media.Cue] = media;
            }
            // Some copies of the same vending machine omit their voice bank in XDT.
            // Only reuse a bank when all voiced copies of that service agree.
            var machines = result.Definitions.Where(n => n.IsVendor && n.FixedConversationHeading &&
                !string.IsNullOrEmpty(n.Model) && !string.IsNullOrWhiteSpace(n.Name));
            foreach (var group in machines.GroupBy(n => (n.Name, n.Model, n.Category, n.ServiceNumber)))
            {
                var owners = group.Select(n => n.VoiceOwner).Where(owner => owner.Length > 0).Distinct().ToArray();
                if (owners.Length != 1) continue;
                foreach (var machine in group)
                    if (machine.VoiceOwner.Length == 0) machine.VoiceOwner = owners[0];
            }
            return result;
        }
        static IEnumerable<int> Children(NativeDataDocument.RowReader d, int node) => node < 0 ? Array.Empty<int>() : d.Children(node);
        static int Child(NativeDataDocument.RowReader d, int parent, string key) => d.Child(parent, key);
        static string Text(NativeDataDocument.RowReader d, int row, string key)
        { int i = Child(d, row, key); return i < 0 ? "" : d.Nodes[i].Value ?? ""; }
        static int Number(NativeDataDocument.RowReader d, int row, string key) => int.TryParse(Text(d, row, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : 0;
        static float Real(NativeDataDocument.RowReader d, int row, string key, float fallback) => float.TryParse(Text(d, row, key), NumberStyles.Float, CultureInfo.InvariantCulture, out float n) && float.IsFinite(n) ? n : fallback;
        static float AnimationSpeed(NativeDataDocument.RowReader d, int row, string key)
        {
            float value = Real(d, row, key, 1);
            return value > 0 ? value : 1;
        }
    }
}
