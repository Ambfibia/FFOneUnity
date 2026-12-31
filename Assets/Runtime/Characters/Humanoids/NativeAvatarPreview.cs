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
        static JObject rigCatalog, items, textureCatalog, customization;
        readonly List<Material> ownedMaterials = new();
        readonly List<GameObject> displayedParts = new();
        GameObject actor;
        SkirtPose skirtPose;
        NativeAvatarMaterials.WaistLayers waistLayers;
        HairPose hairPose;
        FaceBlink blink;
        List<(Material material, Color emission)> previewHair;
        Material previewIris;
        Transform leftFoot, rightFoot, head;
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

        internal void ApplyDraftTints(CharacterStyle style)
        {
            if (previewHair != null)
            {
                var color = ColorAt("hair", style.HairColor);
                foreach (var (material, emission) in previewHair)
                    NativeAvatarMaterials.Tint(material, color, emission);
            }
            if (previewIris) previewIris.SetVector("_IrisTint", UI.ColorPalette.Tint(style.EyeColor));
        }

        internal void Apply(CharacterInfo character, bool previewPose)
        {
            if (character == null) { Clear(); return; }
            GameObject candidate = null;
            GameObject hair = null;
            NativeAvatarMaterials.WaistLayers nextWaist = null;
            FaceBlink nextBlink = null;
            var nextHairMaterials = previewPose ? new List<(Material, Color)>() : null;
            Material nextIris = null;
            var pendingParts = new List<GameObject>();
            var pendingMaterials = new List<Material>();
            try
            {
                rigCatalog ??= Read("characters/player/shared/player_rig_contract");
                items ??= Read("data/character_creation/avatar_items");
                textureCatalog ??= Read("data/character_creation/runtime_textures");
                customization ??= Read("data/character_creation/customization");
                var style = character.Style;
                string gender = style.Gender == 1 ? "male" : style.Gender == 2 ? "female" : throw new InvalidDataException("Unknown avatar gender: " + style.Gender);
                var rig = rigCatalog["genders"]!.Single(g => (string)g["gender"] == gender);
                string actorRootPath = (string)rig["nodes"]!.Single(n => (int)n["actorBoneIndex"]! == 0)["fullPath"];
                bool reuse = actor && actorGender == gender;
                candidate = reuse ? actor : Instantiate(Load<GameObject>((string)rig["skeletonGlb"]), transform, false);
                candidate.name = "Avatar " + character.Uid;
                var bones = reuse ? actorBones : candidate.GetComponentsInChildren<Transform>(true)
                    .ToDictionary(t => RelativePath(t, candidate.transform), StringComparer.Ordinal);
                nextWaist = new NativeAvatarMaterials.WaistLayers(bones, actorRootPath);
                var parts = new[] {
                    ("face", style.FaceStyle), ("hair", style.HairStyle),
                    ("shirt", AppearanceItem(character, 1)), ("pants", AppearanceItem(character, 2)), ("shoes", AppearanceItem(character, 3))
                };
                var (faceVariant, hairVariant, showGlasses) = PlayerHatPolicy(character);
                var skin = ResolveTexture(gender == "male" ? "m_skin" : "f_skin");
                var skinColor = ColorAt("skin", style.SkinColor);
                var hairColor = ColorAt("hair", style.HairColor);
                foreach (var (category, itemId) in parts)
                {
                    if (category == "hair" && hairVariant == 0) continue;
                    var choice = rig["creatorChoices"]!.FirstOrDefault(c => (string)c["appearanceCategory"] == category && (int)c["itemNumber"]! == itemId);
                    var item = items["items"]!.SingleOrDefault(x => (string)x["category"] == (category == "hair" ? "head" : category) && (int)x["itemNumber"]! == itemId);
                    var visual = item?[gender];
                    bool emptyApparel = UsesBaseApparel(category, itemId, visual);
                    if (visual == null && !emptyApparel) throw new InvalidDataException($"Missing accepted {gender} {category} item {itemId}.");
                    string path = emptyApparel ? EmptyApparelModel(gender, category) : (string)choice?["glb"];
                    string exactRoute = emptyApparel ? null : (string)choice?["exactRoute"];
                    var variant = HatBodyModel(visual, category, faceVariant, hairVariant);
                    if (variant != null)
                    {
                        path = (string)variant["nativeAsset"]["path"];
                        exactRoute = (string)variant["exactRoute"];
                    }
                    if (!emptyApparel && choice == null && (category == "shirt" || category == "pants" || category == "shoes"))
                    {
                        // Many gameplay items reuse a creator mesh with a different texture. Resolve
                        // the complete item table, retaining its explicit source route.
                        var models = visual["models"] as JArray;
                        if ((string)visual["modelStatus"] == "verified_unique" && models?.Count == 1)
                        { path = (string)models[0]["nativeAsset"]?["path"]; exactRoute = (string)models[0]["exactRoute"]; }
                    }
                    var partContract = exactRoute == null ? null : rig["creatorParts"]!.SingleOrDefault(p => (string)p["exactRoute"] == exactRoute);
                    if (string.IsNullOrEmpty(path))
                        throw new InvalidDataException($"No accepted {gender} {category} model for ID {itemId} ({exactRoute ?? "unresolved model"}).");
                    var prefab = Load<GameObject>(path);
                    var part = Instantiate(prefab, candidate.transform, false);
                    if (category == "hair") hair = part;
                    part.SetActive(false);
                    pendingParts.Add(part);
                    var textureName = emptyApparel ? EmptyApparelTexture(gender) : (string)(visual["primaryTexture"] as JObject)?["trueName"];
                    Texture2D whiteIris = null, closedEyes = null;
                    if (category == "face")
                    {
                        if (UI.ColorPalette.IsCustom(style.EyeColor))
                            whiteIris = Load<Texture2D>(BodyTexturePath(category, visual, textureName + "_j"));
                        textureName += EyeTextureSuffix(style.EyeColor);
                        string blinkPath = BlinkTexturePath(textureName);
                        if (blinkPath != null) closedEyes = Load<Texture2D>(blinkPath);
                    }
                    if (category == "hair") textureName += "_a";
                    string texturePath = BodyTexturePath(category, emptyApparel ? null : visual, textureName);
                    Texture2D primary = texturePath == null ? null : Load<Texture2D>(texturePath);
                    if (partContract == null) BindSharedRig(part, bones, actorRootPath);
                    else foreach (var renderer in part.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                    {
                        // The imported primitive sits under its original renderer node. Hair meshes retain
                        // modeling-tool names such as 'Editable Poly'; these are not renderer identities.
                        string rendererIdentity = renderer.transform.parent.name;
                        var remap = partContract["skins"]!.SingleOrDefault(s => (string)s["rendererTrueName"] == rendererIdentity);
                        if (remap == null) throw new InvalidDataException("Missing accepted skin remap: " + rendererIdentity);
                        var sourcePaths = remap["gltfJointPaths"]!.Select(p => (string)p).ToArray();
                        var actorPaths = remap["actorBonePaths"]!.Select(p => (string)p).ToArray();
                        if (sourcePaths.Length != renderer.bones.Length || actorPaths.Length != renderer.bones.Length)
                            throw new InvalidDataException("Accepted skin remap joint count differs: " + renderer.sharedMesh.name);
                        renderer.bones = renderer.bones.Select((b, index) => {
                            if (RelativePath(b, part.transform) != sourcePaths[index])
                                throw new InvalidDataException("Accepted skin remap joint order differs: " + renderer.sharedMesh.name);
                            string actorPath = actorPaths[index];
                            if (!bones.TryGetValue(actorPath, out var match)) throw new InvalidDataException("Missing actor bone: " + actorPath);
                            return match;
                        }).ToArray();
                        renderer.rootBone = bones[actorRootPath];
                        renderer.updateWhenOffscreen = true;
                    }
                    foreach (var renderer in part.GetComponentsInChildren<Renderer>(true))
                    {
                        var replacements = renderer.sharedMaterials.Select(source => {
                            var material = new Material(source);
                            pendingMaterials.Add(material);
                            NativeAvatarMaterials.Bind(material, category, primary, null, skin, skinColor, hairColor, nextHairMaterials);
                            if (!emptyApparel) nextWaist.Add(material, category);
                            if (category == "face" && material.GetTexture("_MainTex") == primary)
                            {
                                if (whiteIris && material.HasProperty("_IrisTint"))
                                {
                                    material.SetTexture("_IrisWhite", whiteIris);
                                    material.SetVector("_IrisTint", UI.ColorPalette.Tint(style.EyeColor));
                                    nextIris = material;
                                }
                                if (closedEyes) nextBlink = new FaceBlink(material, textureName, closedEyes);
                            }
                            return material;
                        }).ToArray();
                        renderer.sharedMaterials = replacements;
                    }
                }
                int weaponType = AddEquippedParts(character, gender, candidate, bones, actorRootPath, pendingParts, pendingMaterials, hairColor, showGlasses);
                var nextSkirt = reuse ? skirtPose : SkirtPose.FromRig(bones);
                // Capture the forward axis before Mecanim evaluates the first pose.
                // The exported Biped head's local Z is not the character's gaze.
                bones.TryGetValue(actorRootPath + Spine + "/Bip01 Head", out var nextHead);
                var forward = !reuse && nextHead ? nextHead.InverseTransformDirection(transform.forward) : headForward;
                var nextHair = reuse ? hairPose : nextHead ? new HairPose(nextHead, forward) : null;
                NativePlayerAnimator nextAnimation;
                if (reuse) nextAnimation = playerAnimation;
                else
                {
                    var legacy = candidate.GetComponent<Animation>();
                    if (legacy) { legacy.enabled = false; Release(legacy); }
                    nextAnimation = candidate.AddComponent<NativePlayerAnimator>();
                    nextAnimation.Configure(gender, style.Height, style.Body);
                    nextAnimation.VoiceCue = PlayMotionVoice;
                }
                nextAnimation.SetBodyShape(style.Height, style.Body);
                if (previewPose) nextAnimation.Play(PreviewStance(weaponType), true);
                foreach (var node in candidate.GetComponentsInChildren<Transform>(true)) node.gameObject.layer = gameObject.layer;
                if (!reuse && actor)
                {
                    if (playerAnimation) playerAnimation.SourceSound -= PlayMotionSound;
                    actor.SetActive(false);
                    Release(actor);
                }
                else foreach (var part in displayedParts) { part.SetActive(false); Release(part); }
                waistLayers = nextWaist.Bind();
                foreach (var material in ownedMaterials) if (material) Release(material);
                displayedParts.Clear(); displayedParts.AddRange(pendingParts);
                ownedMaterials.Clear(); ownedMaterials.AddRange(pendingMaterials);
                if (skirtPose != nextSkirt) skirtPose?.Dispose();
                actor = candidate; actorGender = gender; playerAnimation = nextAnimation; actorBones = bones; skirtPose = nextSkirt;
                maleVoice = character.MaleVoice;
                hairPose = nextHair;
                hairPose?.Bind(hair);
                blink = nextBlink;
                previewHair = nextHairMaterials;
                previewIris = nextIris;
                HnpcWeaponIdle = null;
                if (!reuse)
                {
                    playerAnimation.SourceSound += PlayMotionSound;
                    head = nextHead;
                    headForward = forward;
                    ResetHeadTracking();
                    BindStance();
                }
                skirtPose?.BindGarment(displayedParts);
                foreach (var part in displayedParts)
                {
                    part.SetActive(true);
                    if (part.transform.parent != actor.transform) PlayAttachmentLoops(part);
                }
                FinishPose();
                playerAnimation.BindWeaponTrail(this, weaponType);
                ready = actor.GetComponentsInChildren<Renderer>(true).Length > 0;
                LastError = null;
                RestorePersonalVehicle();
                if (WeaponHolstered || ziplinePresentation || launcherPresentation || ComputerId != 0) SetWeaponVisible(false);
                if (!reuse && ComputerId != 0) PlayLocomotion("inven", true);
                if (!reuse && launcherPresentation) PlayLocomotion("luncher", true);
            }
            catch (Exception exception)
            {
                if (waistLayers == nextWaist) waistLayers = null;
                foreach (var part in pendingParts) if (part) { part.SetActive(false); Release(part); }
                foreach (var material in pendingMaterials) if (material) Release(material);
                if (candidate && candidate != actor) { candidate.SetActive(false); Release(candidate); }
                LastError = exception.Message;
                Debug.LogWarning("FFOne avatar preview: " + LastError, this);
            }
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
            var facewear = items["items"].Single(i => (string)i["category"] == "glasses" && (int)i["itemNumber"] == id);
            return IsFaceMask((string)facewear[gender]?["models"]?.First?["trueName"]);
        }

        static (int face, int hair, bool glasses) PlayerHatPolicy(CharacterInfo character)
        {
            int id = AppearanceItem(character, 4);
            int type = id == 0 ? 0 : (int)items["items"]
                .Single(i => (string)i["category"] == "hat" && (int)i["itemNumber"] == id)["equipType"];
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

        static JToken HatBodyModel(JToken visual, string category, int faceVariant, int hairVariant)
        {
            if (!(category == "face" && faceVariant == 2 || category == "hair" && hairVariant == 2)) return null;
            return visual["models"].Single(m => ((string)m["trueName"]).EndsWith("_type02", StringComparison.OrdinalIgnoreCase));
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
        static Texture2D ResolveTexture(string trueName)
            => Load<Texture2D>(TexturePath(trueName));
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
            var row = textureCatalog["textures"]!.SingleOrDefault(t => (string)t["trueName"] == trueName);
            if (row == null) throw new InvalidDataException("Missing accepted texture identity: " + trueName);
            return (string)row["nativeAsset"]!["path"];
        }
        static T Load<T>(string relative) where T : UnityEngine.Object
        {
            string resource = relative.Substring(0, relative.LastIndexOf('.'));
            var asset = typeof(T) == typeof(GameObject)
                ? NativeModelAssets.Load(resource) as T : FFOne.Content.ContentAssets.Load<T>(resource);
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
            actorBones.TryGetValue(RigRoot + LeftToe, out leftFoot);
            actorBones.TryGetValue(RigRoot + LeftToe.Replace(" L ", " R "), out rightFoot);
            anchoredStance = 0;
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
            playerAnimation?.SampleWeaponTrail();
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

        internal void TickHeadTracking(float delta)
        {
            bool hasTarget = holdingLook || lookTarget;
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
                if (!holdingLook) lastGoal = LookGoal(origin);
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

        sealed class FaceBlink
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
        internal void TickHair(float delta) => hairPose?.Tick(delta, transform, anchoredStance != 0);

        // Remove the previous procedural correction before Mecanim samples the next frame.
        void Update()
        {
            RestoreHeadPose();
            boardPose?.Restore();
        }

        void LateUpdate()
        {
            TickEmote();
            TickBlink(Time.deltaTime);
            FinishPose();
            TickHeadTracking(Time.deltaTime);
            TickHair(Time.deltaTime);
            TickComputer();
        }

        void OnDisable()
        {
            RestoreHeadPose();
            ResetHeadTracking();
            blink?.Open();
            boardPose?.Restore();
            hairPose?.Reset();
        }

        public void Clear()
        {
            ClearComputer();
            if (playerAnimation) playerAnimation.SourceSound -= PlayMotionSound;
            SetSkywayPresentation(false);
            SetZiplinePresentation(false);
            SetLauncherPresentation(false);
            CancelEmote();
            ClearPersonalVehicle();
            if (actor) { actor.SetActive(false); Release(actor); }
            actor = null;
            waistLayers = null;
            hairPose = null;
            blink = null;
            previewHair = null;
            previewIris = null;
            HnpcWeaponIdle = null;
            anchoredStance = 0; leftFoot = rightFoot = head = null;
            ResetHeadTracking();
            actorGender = null; playerAnimation = null; actorBones = null; skirtPose?.Dispose(); skirtPose = null; displayedParts.Clear();
            ready = false;
            foreach (var material in ownedMaterials) if (material) Release(material);
            ownedMaterials.Clear();
            LastError = null;
        }
        static void Release(UnityEngine.Object value)
        {
            if (Application.isPlaying) Destroy(value); else DestroyImmediate(value);
        }
        void OnDestroy() => Clear();
    }
}
