using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FFOne.Network;
using Newtonsoft.Json.Linq;
using UnityEngine;
using CharacterInfo = FFOne.Network.CharacterInfo;

namespace FFOne.Content
{
    [DefaultExecutionOrder(100)]
    public sealed partial class NativeAvatarPreview : MonoBehaviour
    {
        static JObject rigCatalog, customization;
        static Dictionary<(string category, int id), JToken> items;
        static Dictionary<string, string> texturePaths;

        static Dictionary<(string, int), JToken> IndexItems(JObject catalog) =>
            catalog["items"].ToDictionary(row => ((string)row["category"], (int)row["itemNumber"]));

        static Dictionary<string, string> IndexTextures(JObject catalog) =>
            catalog["textures"].ToDictionary(row => (string)row["trueName"],
                row => (string)row["nativeAsset"]?["path"], StringComparer.Ordinal);

        static JToken BodyItem(string category, int id) =>
            items.GetValueOrDefault((category == "hair" ? "head" : category, id));

        readonly List<GameObject> displayedParts = new();
        readonly List<Renderer> weaponRenderers = new();
        ContentAssets.Scope appearanceAssets;
        GeneratedRenderResources previewResources;
        World.NetworkEntityView replica;
        GameObject actor;
        SkirtPose skirtPose;
        GroundLegPose legPose;
        float heelHeight;
        internal bool AdaptFeet { get; set; }
        internal bool AdaptMovingFeet { get; set; }
        internal bool FixSkirt { get; set; }
        NativeAvatarMaterials.WaistLayers waistLayers;
        HairPose hairPose;
        FaceBlink blink;
        PlayerPart[] playerParts;
        Texture2D playerSkin;
        (int height, int body) bodyShape;
        int hairColor, eyeColor;
        bool previewing;
        Transform leftFoot, rightFoot, head, waist;
        Vector3 headForward;
        Transform lookTarget;
        float? lookHeight;
        Quaternion? animatedHeadPose;
        Vector2 lookAngles, lastGoal, lookOffset;
        bool trackingLook, holdingLook, horizontalLook;
        int anchoredStance;
        Vector3 footCenter, stanceOrigin;
        string actorGender;
        NativePlayerAnimator playerAnimation;
        Dictionary<string, Transform> actorBones;
        bool ready;
        public string LastError { get; private set; }
        public bool IsReady => actor != null && ready;
        public NativePlayerAnimator PlayerAnimation => playerAnimation;
        internal Transform Head => head;
        internal Transform Waist => waist;
        internal IReadOnlyList<GameObject> DisplayedParts => displayedParts;
        internal Action<NativeAvatarPreview, string> MotionSound;

        void PlayMotionSound(string cue) => MotionSound?.Invoke(this, cue);

        // CnCharSelectionMode.DressupAvatars only distinguishes the three firearm stances.
        internal static string PreviewStance(int weaponType) => weaponType switch
        {
            3 => "pistolstand1",
            4 => "riflestand1",
            11 => "rocketstand1",
            _ => "stand1"
        };

        public void Apply(CharacterInfo character) => Apply(character, false);

        internal void ApplyDraftTints(CharacterStyle style) => ApplyTints(style, ColorAt("hair", style.HairColor));

        void ApplyTints(CharacterStyle style, Color color)
        {
            if (playerParts == null) return;
            if (hairColor != style.HairColor)
            {
                foreach (var part in playerParts)
                {
                    if (part.HairTints == null) continue;
                    foreach (var (material, emission) in part.HairTints)
                        NativeAvatarMaterials.Tint(material, color, emission);
                }
                hairColor = style.HairColor;
            }
            var iris = playerParts[(int)PartSlot.Face].Iris;
            if (iris && eyeColor != style.EyeColor) iris.SetVector("_IrisTint", UI.ColorPalette.Tint(style.EyeColor));
            eyeColor = style.EyeColor;
        }

        internal void Apply(CharacterInfo character, bool previewPose)
        {
            if (character == null) { Clear(); return; }
            using var change = new OutfitChange(this, character);
            Apply(change, previewPose);
        }

        internal void Apply(OutfitChange change, bool previewPose)
        {
            GameObject candidate = null;
            bool published = false;
            try
            {
                if (change.Gender == null)
                {
                    rigCatalog ??= Read("characters/player/shared/player_rig_contract");
                    items ??= IndexItems(Read("data/character_creation/avatar_items"));
                    texturePaths ??= IndexTextures(Read("data/character_creation/runtime_textures"));
                    customization ??= Read("data/character_creation/customization");
                    change.Describe();
                }
                var character = change.Character;
                var style = character.Style;
                bool newRig = change.SkeletonPath != null;
                var hairTint = ColorAt("hair", style.HairColor);
                if (newRig)
                {
                    change.RigAssets ??= new ContentAssets.Scope();
                    candidate = Instantiate(Load<GameObject>(change.SkeletonPath, change.RigAssets), transform, false);
                    InstallRig(change, candidate, hairTint);
                }
                else if (change.HasChanges)
                    BuildParts(change, actor, actorBones, playerSkin, hairTint);

                // All replacements are ready, including the face and hair variants
                // required by the new hat. The previous look survives a failed bind.
                published = true;
                if (!newRig && bodyShape != (style.Height, style.Body))
                    playerAnimation.SetBodyShape(style.Height, style.Body);
                bodyShape = (style.Height, style.Body);
                maleVoice = character.MaleVoice;
                bool weaponChanged = change.Parts[(int)PartSlot.Weapon] != null;
                if (change.HasChanges) PublishParts(change);
                ApplyTints(style, hairTint);
                int weaponType = playerParts[(int)PartSlot.Weapon].EquipType;
                if (previewPose && (weaponChanged || !previewing)) playerAnimation.Play(PreviewStance(weaponType), true);
                previewing = previewPose;
                if (change.HasChanges) FinishPose();
                if (weaponChanged) playerAnimation.BindWeaponTrail(this, weaponType);
                LastError = null;
                if (newRig)
                {
                    RestorePersonalVehicle();
                    ResumeTraversal();
                }
                if (weaponChanged) RefreshWeaponVisibility();
                if (newRig && ComputerId != 0) PlayLocomotion("inven", true);
                if (newRig && launcherPresentation) PlayLocomotion("luncher", true);
            }
            catch (Exception exception)
            {
                if (published || candidate && candidate == actor) Clear();
                else if (candidate) { candidate.SetActive(false); Release(candidate); }
                LastError = exception.Message;
                Debug.LogWarning("FFOne avatar preview: " + LastError, this);
            }
        }

        void InstallRig(OutfitChange change, GameObject candidate, Color hairTint)
        {
            var style = change.Character.Style;
            var skin = Load<Texture2D>(change.SkinPath, change.RigAssets);
            candidate.name = "Avatar " + change.Character.Uid;
            var bones = candidate.GetComponentsInChildren<Transform>(true)
                .ToDictionary(t => RelativePath(t, candidate.transform), StringComparer.Ordinal);
            foreach (var node in bones.Values) node.gameObject.layer = gameObject.layer;
            BuildParts(change, candidate, bones, skin, hairTint);

            // Capture the bind pose and head axis before Mecanim evaluates the first clip.
            var skirt = SkirtPose.FromRig(bones);
            bones.TryGetValue(change.ActorRoot + Spine + "/Bip01 Head", out var nextHead);
            var forward = nextHead ? nextHead.InverseTransformDirection(transform.forward) : default;
            var hair = nextHead ? new HairPose(nextHead, forward) : null;
            var legacy = candidate.GetComponent<Animation>();
            if (legacy) { legacy.enabled = false; Release(legacy); }
            var animation = candidate.AddComponent<NativePlayerAnimator>();
            animation.Configure(change.Gender, style.Height, style.Body);

            UnbindMotionAudio();
            ClearSkywayMount();
            ClearZiplineTrolley();
            skirtPose?.Dispose();
            ClearParts();
            if (actor) { actor.SetActive(false); Release(actor); }
            TakeAppearanceAssets(ref change.RigAssets);
            actor = candidate;
            actorGender = change.Gender;
            actorBones = bones;
            playerSkin = skin;
            playerParts = new PlayerPart[(int)PartSlot.Count];
            playerAnimation = animation;
            if (isActiveAndEnabled) BindMotionAudio();
            skirtPose = skirt;
            head = nextHead;
            headForward = forward;
            hairPose = hair;
            HnpcWeaponIdle = null;
            ResetHeadTracking();
            BindStance();
        }

        static void BuildParts(OutfitChange change, GameObject rig, Dictionary<string, Transform> bones,
            Texture2D skin, Color hairTint)
        {
            var style = change.Character.Style;
            var skinTint = ColorAt("skin", style.SkinColor);
            foreach (var part in change.Parts)
            {
                if (part?.ModelPath == null) continue;
                BuildPart(part, rig, bones, change.ActorRoot, skin, skinTint, hairTint, style.EyeColor);
            }
        }

        static void BuildPart(PlayerPart part, GameObject rig, Dictionary<string, Transform> bones, string actorRoot,
            Texture2D skin, Color skinTint, Color hairTint, int eyeColor)
        {
            part.Assets ??= new ContentAssets.Scope();
            var model = Instantiate(Load<GameObject>(part.ModelPath, part.Assets), rig.transform, false);
            part.Instance = model;
            var resources = GeneratedRenderResources.For(model);
            model.SetActive(false);
            foreach (var node in model.GetComponentsInChildren<Transform>(true)) node.gameObject.layer = rig.layer;
            if (part.Category == "shoes" && !part.BaseApparel) part.HeelHeight = GroundLegPose.HeelHeight(model);
            if (part.SkinContract != null) BindCreatorRig(model, bones, actorRoot, part.SkinContract);
            else if (part.Category is "hat" or "glasses" or "weapon" || part.Category == "back" && part.EquipType != 1)
                AttachRigid(model, part.Category == "weapon" ? "rightWeapon" : part.Category, bones, actorRoot);
            else BindSharedRig(model, bones, actorRoot);

            Texture2D Texture(string path) => path == null ? null : Load<Texture2D>(path, part.Assets);
            var primary = Texture(part.PrimaryPath);
            var secondary = Texture(part.SecondaryPath);
            var whiteIris = Texture(part.IrisPath);
            var closedEyes = Texture(part.BlinkPath);
            part.Materials = new List<Material>();
            foreach (var renderer in model.GetComponentsInChildren<Renderer>(true))
            {
                var materials = renderer.sharedMaterials;
                for (int i = 0; i < materials.Length; i++)
                {
                    var material = resources.Own(new Material(materials[i]));
                    materials[i] = material;
                    part.Materials.Add(material);
                    var emission = NativeAvatarMaterials.Bind(material, part.Category, primary, secondary, skin, skinTint, hairTint);
                    if (emission.HasValue)
                    {
                        part.HairTints ??= new List<(Material, Color)>();
                        part.HairTints.Add((material, emission.Value));
                    }
                    if (part.Category != "face" || material.GetTexture("_MainTex") != primary) continue;
                    if (whiteIris && material.HasProperty("_IrisTint"))
                    {
                        material.SetTexture("_IrisWhite", whiteIris);
                        material.SetVector("_IrisTint", UI.ColorPalette.Tint(eyeColor));
                        part.Iris = material;
                    }
                    if (closedEyes) part.Blink = new FaceBlink(material, part.FaceTexture, closedEyes);
                }
                renderer.sharedMaterials = materials;
            }
        }

        static void BindCreatorRig(GameObject model, Dictionary<string, Transform> bones, string actorRoot, JToken contract)
        {
            foreach (var renderer in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                // Imported primitives can have generic names. The parent is the authored renderer.
                string identity = renderer.transform.parent.name;
                var remap = contract["skins"].SingleOrDefault(s => (string)s["rendererTrueName"] == identity);
                if (remap == null) throw new InvalidDataException("Missing accepted skin remap: " + identity);
                var sourcePaths = (JArray)remap["gltfJointPaths"];
                var actorPaths = (JArray)remap["actorBonePaths"];
                var joints = renderer.bones;
                if (sourcePaths.Count != joints.Length || actorPaths.Count != joints.Length)
                    throw new InvalidDataException("Accepted skin remap joint count differs: " + renderer.sharedMesh.name);
                for (int i = 0; i < joints.Length; i++)
                {
                    if (RelativePath(joints[i], model.transform) != (string)sourcePaths[i])
                        throw new InvalidDataException("Accepted skin remap joint order differs: " + renderer.sharedMesh.name);
                    string actorPath = (string)actorPaths[i];
                    if (!bones.TryGetValue(actorPath, out joints[i])) throw new InvalidDataException("Missing actor bone: " + actorPath);
                }
                renderer.bones = joints;
                renderer.rootBone = bones[actorRoot];
                renderer.updateWhenOffscreen = true;
            }
        }

        void PublishParts(OutfitChange change)
        {
            bool garments = change.Parts[(int)PartSlot.Shirt] != null || change.Parts[(int)PartSlot.Pants] != null;
            bool hair = change.Parts[(int)PartSlot.Hair] != null;
            if (garments) waistLayers?.Unbind();
            displayedParts.Clear();
            ready = false;
            for (int i = 0; i < playerParts.Length; i++)
            {
                var replacement = change.Parts[i];
                if (replacement != null)
                {
                    playerParts[i]?.Dispose();
                    playerParts[i] = replacement;
                    change.Parts[i] = null;
                    if (replacement.Instance)
                    {
                        replacement.Instance.SetActive(true);
                        if (replacement.Instance.transform.parent != actor.transform) PlayAttachmentLoops(replacement.Instance);
                    }
                }
                var part = playerParts[i];
                if (!part.Instance) continue;
                displayedParts.Add(part.Instance);
                ready |= part.Materials.Count > 0;
            }
            blink = playerParts[(int)PartSlot.Face].Blink;
            heelHeight = playerParts[(int)PartSlot.Shoes].HeelHeight;
            if (hair) hairPose?.Bind(playerParts[(int)PartSlot.Hair].Instance);
            if (garments)
            {
                var shirt = playerParts[(int)PartSlot.Shirt];
                var pants = playerParts[(int)PartSlot.Pants];
                waistLayers = null;
                if (!shirt.BaseApparel && !pants.BaseApparel)
                {
                    var waist = new NativeAvatarMaterials.WaistLayers(actorBones, change.ActorRoot);
                    foreach (var material in shirt.Materials) waist.Add(material, shirt.Category);
                    foreach (var material in pants.Materials) waist.Add(material, pants.Category);
                    waistLayers = waist.Bind();
                }
                skirtPose?.BindGarment(new[] { shirt.Instance, pants.Instance });
            }
        }

        void ClearParts()
        {
            waistLayers = null;
            if (playerParts != null)
                foreach (var part in playerParts) part?.Dispose();
            playerParts = null;
            playerSkin = null;
            displayedParts.Clear();
        }

        // XDT puts every face accessory in slot 5 with equipType 0. The published
        // Facewear/Masks family distinguishes masks from glasses and visors.
        static readonly HashSet<string> faceMasks = new(StringComparer.OrdinalIgnoreCase)
        {
            "f_glass_gasspawn", "face_edmonkeymask", "face_ghostfreakset", "face_guardianmask",
            "face_harlequinmask", "galss_grouchomask", "glass_bunny", "glass_eustacesfrightmask",
            "glass_galacticenforcer", "glass_gasmask", "glass_gasmask2", "glass_gasspawn",
            "glass_gbmmaskofbeast", "glass_him", "glass_jetrayface", "glass_luckygirlmask",
            "glass_majorglory", "glass_maskoahpuk", "glass_maskofthehollow", "glass_orlandoblooface",
            "glass_princehotbod", "glass_skull", "glass_smilemask", "glass_themask", "glass_thiefmask",
            "head_rojocowl"
        };

        internal static bool IsFaceMask(string model) => faceMasks.Contains(model);

        static bool WearingFaceMask(CharacterInfo character)
        {
            int id = AppearanceItem(character, 5);
            if (id == 0) return false;
            string gender = character.Style.Gender == 1 ? "male" : "female";
            var facewear = items[("glasses", id)];
            return IsFaceMask((string)facewear[gender]?["models"]?.First?["trueName"]);
        }

        static (int face, int hair, bool glasses) PlayerHatPolicy(CharacterInfo character)
        {
            int id = AppearanceItem(character, 4);
            int type = id == 0 ? 0 : (int)items[("hat", id)]["equipType"];
            return HatPolicy(type, type == 2 && WearingFaceMask(character));
        }

        internal static (int face, int hair, bool glasses) HatPolicy(int type, bool mask)
        {
            return type switch {
                0 => (1, 1, true),
                1 => (1, 2, true),
                2 => (2, 0, !mask),
                3 => (2, 0, false),
                4 => (1, 1, false),
                5 => (1, 2, false),
                _ => throw new InvalidDataException($"Unknown hat equipType {type}.")
            };
        }

        // Some valid server items have no mesh for this rig. Only an explicit catalog
        // status permits the empty slot. Unknown IDs and broken references still fail.
        internal static bool UnavailableAppearance(JToken visual) =>
            (string)(visual as JObject)?["modelStatus"] == "missing";

        internal static bool UsesBaseApparel(string category, int id, JToken visual) =>
            (category is "shirt" or "pants" or "shoes") && (id == 0 || UnavailableAppearance(visual));

        // FFOneClient resolves zero slots to wear/{m,f}_{shirt,pants,shoes}_naked.nif.
        // The two shoes are stored in different collections in the accepted player-items catalog.
        static string EmptyApparelModel(string gender, string category)
        {
            string model = (gender == "male" ? "m_" : "f_") + category + "_naked";
            string collection = category == "shoes"
                ? "collections/" + (gender == "male" ? "m_shoes_naked" : "f_pants_trandyset")
                : category + "/" + model;
            return "characters/player/items/" + collection + "/models/" + model + "/model.glb";
        }
        static string EmptyApparelTexture(string gender) => gender == "male" ? "m_naked" : "f_naked";

        static int AppearanceItem(CharacterInfo character, int slot)
        {
            if (character.Equipment == null || character.Equipment.Length <= slot) throw new InvalidDataException("Character equipment is incomplete.");
            var item = character.Equipment[slot];
            // The high word of iOpt carries the appearance of combined equipment.
            int appearance = item.Option >> 16;
            return item.ItemId > 0 && item.ItemType is >= 0 and <= 6 && appearance > 0 ? appearance : item.ItemId;
        }
        static string BlinkTexturePath(string textureName)
        {
            var brow = FaceBlink.BrowLine(textureName);
            return brow == default ? null : TexturePath(textureName[0] + "_face_008_i");
        }

        static string EyeTextureSuffix(int code)
        {
            if (UI.ColorPalette.IsCustom(code)) return "_e";
            if (code < 1 || code > ((JArray)customization["eye"]!).Count) throw new InvalidDataException("Invalid eye color code.");
            return "_" + (char)('a' + code - 1);
        }

        static Color ColorAt(string field, int code)
        {
            if (field == "hair" && UI.ColorPalette.IsCustom(code))
                return UI.ColorPalette.Tint(code);
            var rows = customization[field] as JArray ?? throw new InvalidDataException("Missing color table " + field);
            if (code < 1 || code > rows.Count) throw new InvalidDataException($"Invalid {field} code {code}.");
            var row = rows[code - 1];
            return new Color((float)row[0], (float)row[1], (float)row[2], (float)row[3]);
        }
        static string BodyTexturePath(string category, JToken visual, string trueName)
        {
            if (string.IsNullOrEmpty(trueName)) return null;
            var replacement = customization["textures"]?.SingleOrDefault(t => (string)t["trueName"] == trueName);
            if (replacement != null) return (string)replacement["image"]["path"];
            if (category is "shirt" or "pants" or "shoes")
            {
                string path = EquippedTexturePath(visual, "primaryTexture");
                if (path != null) return path;
            }
            return TexturePath(trueName);
        }
        static string TexturePath(string trueName)
        {
            var replacement = customization["textures"]?.SingleOrDefault(t => (string)t["trueName"] == trueName);
            if (replacement != null) return (string)replacement["image"]!["path"];
            if (!texturePaths.TryGetValue(trueName, out string path))
                throw new InvalidDataException("Missing accepted texture identity: " + trueName);
            return path;
        }
        void TakeAppearanceAssets(ref ContentAssets.Scope scope)
        {
            // A cached preview may be discarded in Edit Mode or before its first
            // activation. Unity can skip OnDestroy on the preview in both cases.
            if (!previewResources && (!Application.isPlaying || !isActiveAndEnabled))
            {
                previewResources = GeneratedRenderResources.For(gameObject);
                previewResources.Destroyed += ReleasePreviewAssets;
            }
            var previous = appearanceAssets;
            appearanceAssets = scope;
            scope = null;
            previous?.Dispose();
        }

        void ReleasePreviewAssets()
        {
            // The hierarchy (including this component) may already be gone.
            appearanceAssets?.Dispose();
            appearanceAssets = null;
            vehicleAssets?.Dispose();
            vehicleAssets = null;
            if (playerParts != null)
                foreach (var part in playerParts) part?.Assets?.Dispose();
            previewResources = null;
        }

        static T Load<T>(string relative, ContentAssets.Scope scope) where T : UnityEngine.Object
        {
            string resource = relative.Substring(0, relative.LastIndexOf('.'));
            var asset = typeof(T) == typeof(GameObject)
                ? NativeModelAssets.Load(resource, scope) as T : scope.Load<T>(resource);
            return asset ? asset : throw new FileNotFoundException("Import required native asset: " + relative);
        }
        static JObject Read(string relative)
        {
            return NativeData.Object(relative);
        }
        static string RelativePath(Transform target, Transform parent)
        {
            if (target == parent) return "";
            var parts = new List<string>();
            while (target && target != parent) { parts.Add(target.name); target = target.parent; }
            parts.Reverse();
            return string.Join("/", parts);
        }
        void BindStance()
        {
            TryGetComponent(out replica);
            legPose = GroundLegPose.Bind(actor.transform, actorBones.Values);
            actorBones.TryGetValue(RigRoot + "/Bip01/Bip01 NonAccum/Bip01 Pelvis", out waist);
            actorBones.TryGetValue(RigRoot + LeftToe, out leftFoot);
            actorBones.TryGetValue(RigRoot + LeftToe.Replace(" L ", " R "), out rightFoot);
            anchoredStance = 0;
        }

        internal bool WeaponHolstered { get; private set; }

        internal void SetWeaponHolstered(bool hidden)
        {
            if (WeaponHolstered == hidden) return;
            WeaponHolstered = hidden;
            RefreshWeaponVisibility();
        }

        internal void RefreshWeaponVisibility()
        {
            if (actorBones == null) return;
            bool visible = !WeaponHolstered && !HasActiveEmote && !HasTransportPose && ComputerId == 0 &&
                (!replica || replica.Entity?.Hidden != true);
            RefreshSocket(RightWeaponSocket);
            RefreshSocket(Spine + LeftArm + "/Bip01 Lweapon01");

            void RefreshSocket(string path)
            {
                if (!actorBones.TryGetValue(RigRoot + path, out var socket) || !socket) return;
                // The zipline trolley shares the right weapon socket.
                socket.GetComponentsInChildren(true, weaponRenderers);
                foreach (var renderer in weaponRenderers)
                    if (!ziplineTrolley || !renderer.transform.IsChildOf(ziplineTrolley.transform))
                        renderer.enabled = visible;
                weaponRenderers.Clear();
            }
        }

        // The standing clips translate both feet together. Compensate only on the
        // visual rig so breathing remains intact and the motor never moves.
        void StabilizeStance()
        {
            int state = playerAnimation && leftFoot && rightFoot && !HasActiveEmote
                ? playerAnimation.StandingState : 0;
            if (state != anchoredStance)
            {
                if (anchoredStance != 0) actor.transform.localPosition = stanceOrigin;
                anchoredStance = state;
                if (state == 0) return;
                stanceOrigin = actor.transform.localPosition;
                footCenter = actor.transform.InverseTransformPoint((leftFoot.position + rightFoot.position) * .5f);
            }
            if (state == 0) return;
            Vector3 center = actor.transform.InverseTransformPoint((leftFoot.position + rightFoot.position) * .5f);
            actor.transform.localPosition = stanceOrigin + actor.transform.localRotation *
                Vector3.Scale(footCenter - center, actor.transform.localScale);
        }

        public void Rotate(float degrees) => transform.Rotate(Vector3.up, degrees, Space.Self);
        // Imported Mecanim clips contain bind-pose scale channels for sockets. AttachGO's
        // explicit scale-one policy must survive that animation evaluation on each instance.
        public void FinishPose()
        {
            if (!actor) return;
            boardPose?.Restore();
            StabilizeStance();
            foreach (var part in displayedParts)
                if (part && part.transform.parent && part.transform.parent != actor.transform)
                    part.transform.parent.localScale = Vector3.one;
            if (HasActiveEmote) skirtPose?.FollowThighs();
            FinishZiplinePose();
            FinishBoardPose();
            waistLayers?.Apply();
            if (playerAnimation) playerAnimation.SampleWeaponTrail();
        }
        const float MaxLookYaw = 84, MaxLookPitch = 30;

        internal struct NpcLookSearch
        {
            readonly Vector3 origin, forward;
            float nearestSquared;

            internal NpcLookSearch(Transform player)
            {
                origin = player.position;
                forward = player.forward;
                const float range = 300 * .01f; // Server coordinates are centimetres.
                nearestSquared = range * range;
            }

            internal bool Consider(Vector3 position)
            {
                var offset = position - origin;
                float squared = offset.sqrMagnitude;
                if (squared > nearestSquared) return false;
                offset.y = 0;
                if (offset.sqrMagnitude < .0001f || BeyondShoulder(Vector3.Angle(forward, offset))) return false;
                nearestSquared = squared;
                return true;
            }
        }

        internal void SetLookTarget(Transform target, float? eyeHeight = null, bool horizontalOnly = false)
        {
            holdingLook = false;
            lookTarget = target;
            lookHeight = eyeHeight;
            horizontalLook = horizontalOnly;
        }

        // NanoCom freezes the local goal, even if the speaker moves or despawns.
        internal void HoldLookTarget()
        {
            if (lookTarget) holdingLook = true;
        }

        void ResetHeadTracking()
        {
            lookTarget = null;
            lookHeight = null;
            animatedHeadPose = null;
            lookAngles = lastGoal = lookOffset = default;
            trackingLook = holdingLook = horizontalLook = false;
        }

        static bool BeyondShoulder(float degrees) => degrees > MaxLookYaw && !Mathf.Approximately(degrees, MaxLookYaw);

        internal static Vector2 HeadAngles(Vector3 localDirection)
        {
            float yaw = Mathf.Atan2(localDirection.x, localDirection.z) * Mathf.Rad2Deg;
            if (BeyondShoulder(Mathf.Abs(yaw))) return default;
            float horizontal = new Vector2(localDirection.x, localDirection.z).magnitude;
            float pitch = -Mathf.Atan2(localDirection.y, horizontal) * Mathf.Rad2Deg;
            return new Vector2(Mathf.Clamp(pitch, -MaxLookPitch, MaxLookPitch), Mathf.Clamp(yaw, -MaxLookYaw, MaxLookYaw));
        }

        internal static Vector2 TurnHead(Vector2 current, Vector2 goal, float delta)
        {
            // Limit large turns, then ease into the target even for a small change of gaze.
            float distance = Vector2.Distance(current, goal);
            if (distance < .01f) return goal;
            float step = Mathf.Min(540 * delta, distance * (1 - Mathf.Exp(-22 * delta)));
            return Vector2.MoveTowards(current, goal, step);
        }

        Vector2 LookGoal(Transform origin)
        {
            Vector3 direction;
            if (lookHeight is float height)
            {
                // Use the same horizontal origin as the search, independent of the clip's head sway.
                direction = lookTarget.position - origin.position;
                direction.y = horizontalLook ? 0 : height - head.position.y;
            }
            else direction = lookTarget.forward;
            return HeadAngles(origin.InverseTransformDirection(direction));
        }

        internal PlayerPose CapturePose(byte nanoPercent)
        {
            bool tracking = trackingLook && (holdingLook || lookTarget);
            return new PlayerPose(nanoPercent, WeaponHolstered, tracking,
                tracking ? (sbyte)Mathf.RoundToInt(lastGoal.x) : (sbyte)0,
                tracking ? (sbyte)Mathf.RoundToInt(lastGoal.y) : (sbyte)0);
        }

        internal void TickHeadTracking(float delta)
        {
            var peer = replica && replica.Entity?.Kind == WorldEntityKind.Player ? replica.Entity : null;
            bool hasTarget = peer != null ? peer.Pose.Tracking : holdingLook || lookTarget;
            if (!hasTarget && !trackingLook) return;
            if (!head || HasActiveEmote || playerAnimation.IsDying)
            {
                ResetHeadTracking();
                return;
            }
            // Shoulder shots stage the visible rig away from the collision capsule.
            var origin = actor.transform.parent;
            var gaze = head.TransformDirection(headForward);
            // Blend from and back to the clip's actual pose, including when a speaker despawns.
            var clipAngles = HeadAngles(origin.InverseTransformDirection(gaze));
            if (hasTarget)
            {
                if (peer != null) lastGoal = new Vector2(peer.Pose.Pitch, peer.Pose.Yaw);
                else if (!holdingLook) lastGoal = LookGoal(origin);
                lookAngles = TurnHead(trackingLook ? lookAngles : clipAngles, lastGoal, delta);
                lookOffset = lookAngles - clipAngles;
                trackingLook = true;
            }
            else
            {
                // Decay the correction itself so a moving clip cannot keep tracking alive.
                lookOffset = TurnHead(lookOffset, Vector2.zero, delta);
                trackingLook = lookOffset != Vector2.zero;
                if (!trackingLook) return;
                lookAngles = clipAngles + lookOffset;
            }
            var animated = Quaternion.LookRotation(gaze, Vector3.up);
            var desired = origin.rotation * Quaternion.Euler(lookAngles.x, lookAngles.y, 0);
            animatedHeadPose = head.localRotation;
            head.rotation = desired * Quaternion.Inverse(animated) * head.rotation;
        }

        void RestoreHeadPose()
        {
            if (animatedHeadPose is Quaternion pose && head) head.localRotation = pose;
            animatedHeadPose = null;
        }

        internal sealed class FaceBlink
        {
            readonly Material face;
            readonly Vector4 brow;
            bool closed;
            float remaining = NextDelay();

            static float NextDelay() => UnityEngine.Random.Range(15f, 32f);

            // The 256px eye decals share a UV layout, but the inner ends of the
            // brows dip below the outer lashes. Trace the gap in top-left pixels
            // with max(outerY, innerY - slope * abs(x - centreX)).
            internal static Vector4 BrowLine(string textureName)
            {
                // The bearded variant uses the same joined brow as face 005.
                if (textureName == "m_face_rugged") textureName = "m_face_005_a";
                if (textureName?.Length != 12 || textureName[10] != '_') return default;
                char variant = textureName[11];
                if (variant is < 'a' or > 'j') return default;
                return textureName[..10] switch
                {
                    "m_face_001" => new Vector4(128, 78, 95, .4f),
                    "m_face_002" => new Vector4(128, 80, 93, .4f),
                    "m_face_003" => new Vector4(128, 68, 80, .25f),
                    "m_face_004" => new Vector4(128, 74, 89, .45f),
                    "m_face_005" => new Vector4(128, 83, 106, .4f),
                    "m_face_006" when variant == 'a' => new Vector4(128, 64, 64, 0),
                    "m_face_006" when variant == 'e' => new Vector4(128, 80, 89, .2f),
                    "m_face_007" => new Vector4(128, 76, 84, .2f),
                    "m_face_008" when variant is 'b' or 'd' or 'g' => new Vector4(128, 81, 81, 0),
                    "m_face_008" when variant < 'h' => new Vector4(128, 74, 79, .1f),
                    "f_face_001" => new Vector4(115, 101, 111, .3f),
                    "f_face_002" => new Vector4(115, 100, 108, .25f),
                    "f_face_003" => new Vector4(115, 107, 119, .35f),
                    "f_face_004" => new Vector4(115, 103, 121, .5f),
                    "f_face_005" => new Vector4(115, 105, 120, .3f),
                    "f_face_006" when variant == 'd' => new Vector4(115, 106, 115, .2f),
                    "f_face_006" when variant <= 'e' => new Vector4(115, 100, 108, .25f),
                    "f_face_007" => new Vector4(115, 99, 121, .6f),
                    "f_face_008" when variant is 'b' or 'd' or 'g' => new Vector4(115, 113, 113, 0),
                    "f_face_008" when variant < 'h' => new Vector4(115, 107, 113, .15f),
                    // Closed expressions, full-face paint and unknown NPC decals.
                    _ => default
                };
            }

            internal FaceBlink(Material face, string textureName, Texture2D closedEyes)
            {
                this.face = face;
                brow = BrowLine(textureName);
                face.SetTexture("_BlinkEyes", closedEyes);
                face.SetVector("_BlinkBand", textureName[0] == 'm'
                    ? new Vector4(81, 126, 16, 240) : new Vector4(113, 158, 16, 215));
            }

            internal void Tick(float delta, bool emoting, NativePlayerAnimator motion)
            {
                if (!closed && emoting) return;
                remaining -= delta;
                if (closed)
                {
                    if (remaining <= 0 || emoting || motion.IsDying) Open();
                    return;
                }
                if (remaining > 0) return;
                if (motion.IsDying) { remaining = NextDelay(); return; }
                closed = true;
                remaining = .1f;
                face.SetVector("_BlinkBrow", brow);
            }

            internal void Open()
            {
                remaining = NextDelay();
                if (!closed || !face) return;
                closed = false;
                face.SetVector("_BlinkBrow", Vector4.zero);
            }
        }

        internal void TickBlink(float delta) => blink?.Tick(delta, HasActiveEmote, playerAnimation);
        internal void TickHair(float delta) => hairPose?.Tick(delta, transform, anchoredStance != 0,
            trackingLook ? lookAngles : default);

        // Remove the previous procedural correction before Mecanim samples the next frame.
        void Update()
        {
            legPose?.Restore();
            RestoreHeadPose();
            boardPose?.Restore();
        }

        void LateUpdate()
        {
            TickEmote();
            TickBlink(Time.deltaTime);
            FinishPose();
            if ((AdaptFeet || AdaptMovingFeet || heelHeight > 0) && playerAnimation && !HasTransportPose &&
                !HasActiveEmote && !playerAnimation.IsDying)
            {
                // Human NPCs follow their own foot placement option and have no player speed profile.
                bool adapt = playerAnimation.CanPlantFeet(AdaptFeet, AdaptMovingFeet, requireSlope: playerParts != null);
                legPose?.Apply(adapt, heelHeight, Time.deltaTime);
                waistLayers?.Apply();
            }
            skirtPose?.ProjectSkirt(FixSkirt && !HasTransportPose);
            TickHeadTracking(Time.deltaTime);
            TickHair(Time.deltaTime);
            TickComputer();
        }

        void BindMotionAudio()
        {
            if (!playerAnimation || playerParts == null) return;
            playerAnimation.VoiceCue = PlayMotionVoice;
            playerAnimation.SourceSound += PlayMotionSound;
        }

        void UnbindMotionAudio()
        {
            if (!playerAnimation || playerParts == null) return;
            playerAnimation.VoiceCue = null;
            playerAnimation.SourceSound -= PlayMotionSound;
        }

        void OnEnable()
        {
            BindMotionAudio();
            ResumeTraversal();
        }

        void OnDisable()
        {
            UnbindMotionAudio();
            if (EndEmote(stopAllAudio: true) && playerAnimation && playerAnimation.Animator && playerAnimation.Animator.isInitialized)
                playerAnimation.Play("stand1");
            ClearSkywayMount();
            ClearZiplineTrolley();
            skirtPose?.ProjectSkirt(false);
            legPose?.Restore();
            RestoreHeadPose();
            ResetHeadTracking();
            blink?.Open();
            boardPose?.Restore();
            hairPose?.Reset();
        }

        public void Clear()
        {
            ClearComputer();
            UnbindMotionAudio();
            SetSkywayPresentation(false);
            SetZiplinePresentation(false);
            SetLauncherPresentation(false);
            EndEmote(stopAllAudio: true);
            ClearPersonalVehicle();
            skirtPose?.Dispose();
            skirtPose = null;
            ClearParts();
            if (actor) { actor.SetActive(false); Release(actor); }
            actor = null;
            replica = null;
            legPose = null;
            heelHeight = 0;
            hairPose = null;
            blink = null;
            previewing = false;
            HnpcWeaponIdle = null;
            anchoredStance = 0; leftFoot = rightFoot = head = waist = null;
            ResetHeadTracking();
            actorGender = null; playerAnimation = null; actorBones = null;
            ready = false;
            appearanceAssets?.Dispose();
            appearanceAssets = null;
            LastError = null;
        }
        static void Release(UnityEngine.Object value)
        {
            if (Application.isPlaying) Destroy(value); else DestroyImmediate(value);
        }
        void OnDestroy()
        {
            if (previewResources) previewResources.Destroyed -= ReleasePreviewAssets;
            Clear();
            // The component may be removed while its host and unrelated audio stay alive.
            if (avatarVoice) Destroy(avatarVoice);
            if (reactionVoice) Destroy(reactionVoice);
            if (damageVoice) Destroy(damageVoice);
            if (emoteVoice) Destroy(emoteVoice);
            if (danceMusic) Destroy(danceMusic);
            if (contactSound) Destroy(contactSound);
        }
    }
}
