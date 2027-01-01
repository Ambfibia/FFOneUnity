using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace FFOne.Content
{
    public sealed partial class NativeAvatarPreview
    {
        static JObject hnpcCatalog, hnpcPalette, npcTextureCatalog;
        static Task hnpcCatalogWarmup;
        static Task<JObject> npcTextureWarmup;
        internal string HnpcWeaponIdle { get; private set; }

        internal sealed class HnpcPart
        {
            internal JToken Definition;
            internal string ModelPath, TextureName, SecondaryTextureName;
            internal bool DirectTextures;
            internal GameObject Model;
            internal Texture2D Texture, SecondaryTexture;
        }

        internal sealed class HnpcAppearance
        {
            internal int Index;
            internal string Gender, ActorRoot, SkeletonPath, SkinPath, FaceTextureName, BlinkPath;
            internal int Height, Shape;
            internal Color SkinTint, HairTint;
            internal GameObject Skeleton;
            internal Texture2D Skin, ClosedEyes;
            internal NativePlayerAnimationProfile Profile;
            internal HnpcPart[] Parts;
        }

        static string WeaponIdle(HnpcAppearance appearance)
        {
            var weapon = Array.Find(appearance.Parts, part => (string)part.Definition["kind"] == "rightWeapon");
            if (weapon == null) return null;
            // HNPCs reference models directly. Several item IDs can share a model,
            // and a rifle-named mesh can use the rocket launcher stance.
            int type = (int?)weapon.Definition["equipType"] ?? LegacyWeaponType();
            int LegacyWeaponType()
            {
                items ??= IndexItems(Read("data/character_creation/avatar_items"));
                var item = items.Values.FirstOrDefault(i => (string)i["category"] == "weapon" &&
                    (string)i[appearance.Gender]?["models"]?.First?["nativeAsset"]?["path"] == weapon.ModelPath);
                return (int?)item?["equipType"] ?? 0;
            }
            return type switch
            {
                1 or 2 => "swordguard",
                4 => "rifleguard",
                3 or 11 => PreviewStance(type),
                _ => null
            };
        }

        static HnpcAppearance DescribeHnpc(int index, JToken draft = null)
        {
            var appearance = draft ?? hnpcCatalog["appearances"].SingleOrDefault(a => (int)a["index"] == index)
                ?? throw new InvalidDataException("Missing accepted HNPC appearance " + index);
            string gender = (string)appearance["gender"];
            var rig = rigCatalog["genders"].Single(g => (string)g["gender"] == gender);
            var parts = HnpcParts(appearance).ToArray();
            var face = Array.Find(parts, p => (string)p.Definition["kind"] == "face");
            // NPC catalogs use texture keys, wardrobe drafts use full player paths.
            string faceTexture = Path.GetFileNameWithoutExtension(face?.TextureName);
            return new HnpcAppearance {
                Index = index, Gender = gender, Height = (int)appearance["height"], Shape = (int)appearance["shape"],
                ActorRoot = (string)rig["nodes"].Single(n => (int)n["actorBoneIndex"] == 0)["fullPath"],
                SkeletonPath = (string)rig["skeletonGlb"], SkinPath = TexturePath(gender == "male" ? "m_skin" : "f_skin"),
                SkinTint = HnpcColor("skin", (int)appearance["skinColor"]), HairTint = HnpcColor("hair", (int)appearance["hairColor"]),
                Parts = parts, FaceTextureName = faceTexture, BlinkPath = BlinkTexturePath(faceTexture)
            };
        }

        internal static IEnumerable<HnpcPart> HnpcParts(JToken appearance)
        {
            var parts = appearance["parts"];
            var hat = parts.FirstOrDefault(p => (string)p["kind"] == "hat");
            var glasses = parts.FirstOrDefault(p => (string)p["kind"] == "glasses");
            var policy = HatPolicy((int?)hat?["equipType"] ?? 0, IsFaceMask((string)glasses?["trueName"]));
            foreach (var part in parts)
            {
                string kind = (string)part["kind"];
                if (kind == "hair" && policy.hair == 0 || kind == "glasses" && !policy.glasses) continue;
                bool alternate = kind == "face" && policy.face == 2 || kind == "hair" && policy.hair == 2;
                // Player equipment can share a texture name with unrelated NPC
                // assets. Keep the exact published route, including an empty slot.
                var textures = part["playerTextures"] ?? part["textures"];
                yield return new HnpcPart {
                    Definition = part, DirectTextures = part["playerTextures"] != null,
                    ModelPath = (alternate ? (string)part["hatModel"] : null) ?? (string)part["nativeAsset"]?["path"],
                    TextureName = (string)textures?.FirstOrDefault(),
                    SecondaryTextureName = (string)textures?.ElementAtOrDefault(1)
                };
            }
        }

        static async Task PrepareHnpcCatalogsAsync(CancellationToken token)
        {
            var catalog = NativeData.ObjectAsync("data/hnpc/catalog", token);
            var palette = NativeData.ObjectAsync("data/hnpc/palette", token);
            await Task.WhenAll(catalog, palette, EnsureAvatarCatalogsAsync());
            token.ThrowIfCancellationRequested();
            hnpcCatalog = catalog.Result; hnpcPalette = palette.Result;
        }

        internal static async Task<HnpcAppearance> PrepareHnpcAsync(int index, CancellationToken token, ContentAssets.Scope scope)
        {
            token.ThrowIfCancellationRequested();
            if (hnpcCatalogWarmup == null || hnpcCatalogWarmup.IsFaulted || hnpcCatalogWarmup.IsCanceled)
                hnpcCatalogWarmup = PrepareHnpcCatalogsAsync(preloadLifetime.Token);
            await ContentAssets.AwaitSharedAsync(hnpcCatalogWarmup, token);
            var result = DescribeHnpc(index);
            var skeleton = NativeModelAssets.PreloadAsync(result.SkeletonPath, token, scope);
            var skin = LoadTextureAsync(result.SkinPath, token, scope);
            var closedEyes = LoadHnpcTextureAsync(result.BlinkPath, token, true, scope);
            var profile = ContentAssets.GetAsync<NativePlayerAnimationProfile>(NativePlayerAnimator.ProfileAddress(result.Gender), token);
            var pending = new List<Task> { skeleton, skin, closedEyes, profile };
            foreach (var part in result.Parts) pending.Add(LoadPart(part));
            await Task.WhenAll(pending);
            token.ThrowIfCancellationRequested();
            result.Skeleton = skeleton.Result; result.Skin = skin.Result; result.Profile = profile.Result;
            result.ClosedEyes = closedEyes.Result;
            return result;

            async Task LoadPart(HnpcPart part)
            {
                var model = NativeModelAssets.PreloadAsync(part.ModelPath, token, scope);
                var texture = LoadHnpcTextureAsync(part.TextureName, token, part.DirectTextures, scope);
                var secondary = LoadHnpcTextureAsync(part.SecondaryTextureName, token, part.DirectTextures, scope);
                await Task.WhenAll(model, texture, secondary);
                part.Model = model.Result; part.Texture = texture.Result; part.SecondaryTexture = secondary.Result;
            }
        }

        /// <summary>Uses accepted HNPC parts/textures directly; NPC appearance indexes are not player item IDs.</summary>
        public void ApplyHnpc(int appearanceIndex) => ApplyHnpc(appearanceIndex, null);

        // The editor previews a draft without replacing the shared appearance catalog.
        internal void ApplyHnpc(int appearanceIndex, JToken draft)
        {
            var scope = new ContentAssets.Scope();
            try
            {
                rigCatalog ??= Read("characters/player/shared/player_rig_contract");
                texturePaths ??= IndexTextures(Read("data/character_creation/runtime_textures"));
                customization ??= Read("data/character_creation/customization");
                hnpcCatalog ??= Read("data/hnpc/catalog");
                var appearance = DescribeHnpc(appearanceIndex, draft);
                appearance.Skeleton = Load<GameObject>(appearance.SkeletonPath, scope);
                appearance.Skin = Load<Texture2D>(appearance.SkinPath, scope);
                if (appearance.BlinkPath != null) appearance.ClosedEyes = Load<Texture2D>(appearance.BlinkPath, scope);
                appearance.Profile = ContentAssets.Load<NativePlayerAnimationProfile>(NativePlayerAnimator.ProfileAddress(appearance.Gender));
                foreach (var part in appearance.Parts)
                {
                    part.Model = Load<GameObject>(part.ModelPath, scope);
                    Texture2D Texture(string name) => string.IsNullOrEmpty(name) ? null :
                        part.DirectTextures ? Load<Texture2D>(name, scope) : ResolveHnpcTexture(name, scope);
                    part.Texture = Texture(part.TextureName);
                    part.SecondaryTexture = Texture(part.SecondaryTextureName);
                }
                ApplyHnpc(appearance, ref scope);
            }
            catch (Exception error) { ReportHnpcError(error); }
            finally { scope?.Dispose(); }
        }

        internal void ApplyHnpc(HnpcAppearance appearance, ref ContentAssets.Scope scope)
        {
            GameObject candidate = null; var parts = new List<GameObject>(); var materials = new List<Material>();
            try
            {
                if (!appearance.Skeleton) throw new FileNotFoundException("Missing HNPC skeleton", appearance.SkeletonPath);
                string actorRoot = appearance.ActorRoot;
                candidate = Instantiate(appearance.Skeleton, transform, false);
                candidate.name = "HNPC appearance " + appearance.Index;
                var bones = candidate.GetComponentsInChildren<Transform>(true).ToDictionary(t => RelativePath(t, candidate.transform), StringComparer.Ordinal);
                var nextWaist = new NativeAvatarMaterials.WaistLayers(bones, actorRoot);
                GameObject hair = null;
                float nextHeelHeight = 0;
                FaceBlink nextBlink = null;
                foreach (var loaded in appearance.Parts)
                {
                    var definition = loaded.Definition;
                    string kind = (string)definition["kind"];
                    if (!loaded.Model) throw new FileNotFoundException("Missing HNPC part " + kind, loaded.ModelPath);
                    var part = Instantiate(loaded.Model, candidate.transform, false); parts.Add(part);
                    if (kind == "hair") hair = part;
                    if (kind == "shoes") nextHeelHeight = GroundLegPose.HeelHeight(part);
                    // HNPC catalog clothes indices identify ActorSkinCombiner parts.
                    // Rigid attachments can contain their own skin (back_plumber's
                    // Box/Bone hierarchy); keep those joints on the attached model.
                    bool sharedSkin = (int?)definition["actorSkinCombinerClothesIndex"] != null;
                    if (sharedSkin) BindSharedRig(part, bones, actorRoot);
                    else
                    {
                        AttachRigid(part, kind, bones, actorRoot);
                        PlayAttachmentLoops(part);
                    }
                    foreach (var renderer in part.GetComponentsInChildren<Renderer>(true))
                    {
                        renderer.sharedMaterials = renderer.sharedMaterials.Select(source => {
                            var material = new Material(source); materials.Add(material);
                            NativeAvatarMaterials.Bind(material, kind, loaded.Texture, loaded.SecondaryTexture,
                                appearance.Skin, appearance.SkinTint, appearance.HairTint);
                            nextWaist.Add(material, kind);
                            if (kind == "face" && appearance.ClosedEyes && material.GetTexture("_MainTex") == loaded.Texture)
                                nextBlink = new FaceBlink(material, appearance.FaceTextureName, appearance.ClosedEyes);
                            return material;
                        }).ToArray();
                    }
                }
                if (parts.Count == 0) throw new InvalidDataException("HNPC appearance has no parts: " + appearance.Index);
                HairPose nextHair = null;
                if (hair && bones.TryGetValue(actorRoot + Spine + "/Bip01 Head", out var hairAnchor))
                {
                    nextHair = new HairPose(hairAnchor, hairAnchor.InverseTransformDirection(transform.forward));
                    nextHair.Bind(hair);
                }
                var legacy = candidate.GetComponent<Animation>(); if (legacy) { legacy.enabled = false; Release(legacy); }
                var animator = candidate.AddComponent<NativePlayerAnimator>(); animator.Configure(appearance.Profile, appearance.Height, appearance.Shape);
                string idle = WeaponIdle(appearance);
                if (idle != null && !animator.Play(idle, true)) idle = null;
                Clear(); actor = candidate; actorGender = appearance.Gender; actorBones = bones; playerAnimation = animator;
                waistLayers = nextWaist.Bind();
                maleVoice = actorGender == "male";
                hairPose = nextHair;
                blink = nextBlink;
                HnpcWeaponIdle = idle;
                heelHeight = nextHeelHeight;
                skirtPose = SkirtPose.FromRig(bones);
                skirtPose?.BindGarment(parts);
                BindStance();
                displayedParts.AddRange(parts); hnpcMaterials.AddRange(materials);
                FinishPose();
                foreach (var node in actor.GetComponentsInChildren<Transform>(true)) node.gameObject.layer = gameObject.layer;
                ready = actor.GetComponentsInChildren<Renderer>(true).Length > 0; LastError = null;
                TakeAppearanceAssets(ref scope);
            }
            catch (Exception error)
            {
                if (candidate == actor) waistLayers = null;
                foreach (var material in materials) if (material) Release(material);
                if (candidate) { candidate.SetActive(false); Release(candidate); }
                ReportHnpcError(error);
            }
        }

        void ReportHnpcError(Exception error)
        {
            LastError = error.Message;
            Debug.LogWarning("FFOne HNPC avatar: " + LastError, this);
        }

        public static Color HnpcColor(string field, int selector)
        {
            hnpcPalette ??= Read("data/hnpc/palette");
            var colors = hnpcPalette[field] as JArray ?? throw new InvalidDataException("Missing HNPC palette " + field);
            return HnpcColor(colors, selector);
        }

        internal static Color HnpcColor(JArray colors, int selector)
        {
            // Authored HNPC selectors index the complete 20-color palette from zero;
            // the player creator's one-based subset is a different contract.
            if (selector < 0 || selector >= colors.Count) return Color.white;
            var row = colors[selector]; return new Color((float)row[0], (float)row[1], (float)row[2], (float)row[3]);
        }

        static string DeclaredHnpcTexturePath(string trueName) => (string)hnpcCatalog["textures"]?
            .SingleOrDefault(t => string.Equals((string)t["trueName"], trueName, StringComparison.OrdinalIgnoreCase))?["path"];

        static string HnpcTextureAddress(string trueName) => "characters/player/hnpc-runtime-textures/" + trueName;

        static string FallbackHnpcTexturePath(string trueName)
        {
            var row = npcTextureCatalog["textures"].SingleOrDefault(t => (string)t["trueName"] == trueName);
            return row == null ? TexturePath(trueName) : (string)row["path"];
        }

        static Texture2D ResolveHnpcTexture(string trueName, ContentAssets.Scope scope)
        {
            string path = DeclaredHnpcTexturePath(trueName);
            if (path != null) return Load<Texture2D>(path, scope);
            // FFOneClient's HNPC runtime library retains literal true names, including spaces.
            var runtime = scope.Load<Texture2D>(HnpcTextureAddress(trueName));
            if (runtime) return runtime;
            npcTextureCatalog ??= Read("data/tables/npc_texture_overrides");
            return Load<Texture2D>(FallbackHnpcTexturePath(trueName), scope);
        }

        static async Task<Texture2D> LoadHnpcTextureAsync(string trueName, CancellationToken token, bool direct, ContentAssets.Scope scope)
        {
            if (string.IsNullOrEmpty(trueName)) return null;
            if (direct) return await LoadTextureAsync(trueName, token, scope);
            string path = DeclaredHnpcTexturePath(trueName);
            if (path == null)
            {
                var runtime = await scope.GetAsync<Texture2D>(HnpcTextureAddress(trueName), token);
                if (runtime) return runtime;
                if (npcTextureCatalog == null)
                {
                    if (npcTextureWarmup == null || npcTextureWarmup.IsFaulted || npcTextureWarmup.IsCanceled)
                        npcTextureWarmup = NativeData.ObjectAsync("data/tables/npc_texture_overrides", preloadLifetime.Token);
                    var pending = npcTextureWarmup;
                    await ContentAssets.AwaitSharedAsync(pending, token);
                    npcTextureCatalog = pending.Result;
                }
                path = FallbackHnpcTexturePath(trueName);
            }
            return await LoadTextureAsync(path, token, scope);
        }

        static async Task<Texture2D> LoadTextureAsync(string path, CancellationToken token, ContentAssets.Scope scope)
        {
            var texture = await scope.GetAsync<Texture2D>(path.Substring(0, path.LastIndexOf('.')), token);
            return texture ? texture : throw new FileNotFoundException("Missing avatar texture", path);
        }

        internal static string EquippedTexturePath(JToken visual, string field)
        {
            var texture = visual?[field] as JObject;
            var candidates = texture?["candidates"] as JArray;
            return (string)texture?["status"] == "verified_unique" && candidates?.Count == 1
                ? (string)candidates[0]["path"] : null;
        }

        /// <summary>Match the complete original hierarchy below the model root, never a first bone-name hit.</summary>
        public static void BindSharedRig(GameObject part, IReadOnlyDictionary<string, Transform> bones, string actorRoot)
        {
            foreach (var renderer in part.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                var remapped = renderer.bones;
                for (int i = 0; i < remapped.Length; i++)
                {
                    string source = RelativePath(remapped[i], part.transform); int slash = source.IndexOf('/');
                    if (slash < 0) throw new InvalidDataException("Skin joint lacks an exact shared hierarchy: " + source);
                    string destination = actorRoot + source.Substring(slash);
                    if (!bones.TryGetValue(destination, out remapped[i]))
                    {
                        // Match FFOneClient player_shared_rig/operations.rs for published compact
                        // wearables: preserve the ordered tail and accept only one verified actor path.
                        int bip = source.IndexOf("/Bip01/", StringComparison.Ordinal);
                        string tail = bip < 0 ? null : source.Substring(bip + 7);
                        var matches = tail == null ? Array.Empty<KeyValuePair<string, Transform>>() : bones.Where(b => b.Key.StartsWith(actorRoot + "/", StringComparison.Ordinal) && b.Key.EndsWith("/" + tail, StringComparison.Ordinal)).ToArray();
                        if (matches.Length != 1)
                        {
                            string terminal = source.Substring(source.LastIndexOf('/') + 1);
                            matches = bones.Where(b => b.Key.StartsWith(actorRoot + "/", StringComparison.Ordinal) && b.Value.name == terminal).ToArray();
                        }
                        if (matches.Length != 1) throw new InvalidDataException("Shared rig has no unique published joint mapping: " + destination);
                        remapped[i] = matches[0].Value;
                    }
                }
                renderer.bones = remapped; renderer.rootBone = bones[actorRoot]; renderer.updateWhenOffscreen = true;
            }
        }

        // FFOneClient characters/attachment/mod.rs: ActorSkinCombiner.Generate + AttachGO.
        static void AttachRigid(GameObject part, string kind, IReadOnlyDictionary<string, Transform> bones, string actorRoot)
        {
            const string spine = "/Bip01/Bip01 NonAccum/Bip01 Pelvis/Bip01 Spine/Bip01 Spine1";
            string suffix = kind switch {
                "hat" => spine + "/Bip01 Neck/Bip01 Head/Bip01 helmet01",
                "glasses" => spine + "/Bip01 Neck/Bip01 Head/Bip01 glass01",
                "back" => spine + "/Bip01 back01",
                "rightWeapon" => spine + "/Bip01 Neck/Bip01 R Clavicle/Bip01 R UpperArm/Bip01 R Forearm/Bip01 R Hand/Bip01 Rweapon01",
                "leftWeapon" => spine + "/Bip01 Neck/Bip01 L Clavicle/Bip01 L UpperArm/Bip01 L Forearm/Bip01 L Hand/Bip01 Lweapon01",
                _ => throw new InvalidDataException("Unknown rigid HNPC attachment: " + kind) };
            if (!bones.TryGetValue(actorRoot + suffix, out var socket)) throw new InvalidDataException("Missing exact attachment socket: " + kind);
            socket.localScale = Vector3.one; part.transform.SetParent(socket, false);
            part.transform.localPosition = Vector3.zero; part.transform.localRotation = Quaternion.Euler(90, 0, 0); part.transform.localScale = Vector3.one;
        }

        internal GameObject WeaponModel => displayedParts.FirstOrDefault(part => part && part.activeInHierarchy &&
            part.transform.parent && part.transform.parent.name == "Bip01 Rweapon01");

        internal Transform FindWeaponLink(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            var weapon = WeaponModel;
            return weapon ? FFOne.World.NativeCombatEffect.FindLink(weapon.transform, name) : null;
        }

        static void PlayAttachmentLoops(GameObject part)
        {
            foreach (var animation in part.GetComponentsInChildren<Animation>(true))
            {
                AnimationClip onlyClip = null;
                foreach (AnimationState clip in animation)
                {
                    clip.wrapMode = WrapMode.Loop;
                    if (clip.name == "nif-default") animation.clip = clip.clip;
                    onlyClip = clip.clip;
                }
                if (!animation.clip && animation.GetClipCount() == 1) animation.clip = onlyClip;
                animation.wrapMode = WrapMode.Loop;
                if (animation.clip) animation.Play();
            }
        }
    }
}
