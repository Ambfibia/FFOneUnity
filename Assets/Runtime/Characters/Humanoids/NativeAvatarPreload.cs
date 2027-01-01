using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FFOne.Network;
using Newtonsoft.Json.Linq;
using UnityEngine;
using CharacterInfo = FFOne.Network.CharacterInfo;

namespace FFOne.Content
{
    public sealed partial class NativeAvatarPreview
    {
        static Task catalogWarmup;
        static CancellationTokenSource preloadLifetime = new();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetPreloads()
        {
            preloadLifetime.Cancel(); preloadLifetime.Dispose(); preloadLifetime = new();
            catalogWarmup = null;
            rigCatalog = customization = null;
            items = null; texturePaths = null;
            vehicles = null; vehicleCatalogWarmup = null;
            hnpcCatalog = hnpcPalette = npcTextureCatalog = null;
            hnpcCatalogWarmup = npcTextureWarmup = null;
        }

        internal static Task PreloadMovementVoicesAsync(CharacterInfo character, string locale, CancellationToken cancellation)
        {
            bool male = character.MaleVoice;
            var clips = new List<Task>();
            void Add(string prefix, int count)
            {
                for (int i = 1; i <= count; i++)
                {
                    string address = VoiceAddress(prefix + i.ToString("00"), male, locale);
                    clips.Add(ContentAssets.GetAsync<AudioClip>(address, cancellation));
                }
            }
            Add("hurt", 2);
            Add("goodmg", 2);
            Add("critical", 2);
            Add("defeatlng", 3);
            Add("stun", 3);
            Add("jumpstart", 9);
            Add(male ? "jumplnd" : "jmplnd", 3);
            foreach (string motion in new[] { "swim", "swimback", "swimidle", "swimleft" })
                clips.Add(ContentAssets.GetAsync<AudioClip>(SwimSoundAddress(motion, male), cancellation));
            return Task.WhenAll(clips);
        }

        public static CharacterInfo Snapshot(CharacterInfo source)
        {
            var s = source.Style;
            return new CharacterInfo {
                Uid = source.Uid, Slot = source.Slot, Level = source.Level, Voice = source.Voice,
                FirstName = source.FirstName, LastName = source.LastName,
                Equipment = (EquipmentItem[])source.Equipment.Clone(),
                Style = new CharacterStyle {
                    Gender = s.Gender, FaceStyle = s.FaceStyle, HairStyle = s.HairStyle,
                    HairColor = s.HairColor, SkinColor = s.SkinColor, EyeColor = s.EyeColor,
                    Height = s.Height, Body = s.Body, Class = s.Class, NameCheck = s.NameCheck,
                    AppearanceComplete = s.AppearanceComplete, TutorialComplete = s.TutorialComplete, Payzone = s.Payzone
                }
            };
        }

        // A completed preparation for another preview cannot keep this outfit resident.
        // Share the underlying asset reads, but acquire each dependency for the caller.
        public static async Task PreloadAsync(CharacterInfo character, CancellationToken cancellation = default,
            Action<float> progress = null, ContentAssets.Scope scope = null)
        {
            cancellation.ThrowIfCancellationRequested();
            using var change = new OutfitChange(null, Snapshot(character));
            await change.PreloadAsync(cancellation, progress, scope ?? ContentAssets.Gameplay);
        }

        static async Task PrepareCatalogsAsync(CancellationToken cancellation)
        {
            var rig = NativeData.ObjectAsync("characters/player/shared/player_rig_contract", cancellation);
            var itemTable = NativeData.ObjectAsync("data/character_creation/avatar_items", cancellation);
            var textures = NativeData.ObjectAsync("data/character_creation/runtime_textures", cancellation);
            var choices = NativeData.ObjectAsync("data/character_creation/customization", cancellation);
            await Task.WhenAll(rig, itemTable, textures, choices);
            cancellation.ThrowIfCancellationRequested();
            rigCatalog = rig.Result;
            items = IndexItems(itemTable.Result);
            texturePaths = IndexTextures(textures.Result);
            customization = choices.Result;
        }

        static Task EnsureAvatarCatalogsAsync()
        {
            if (rigCatalog != null && items != null && texturePaths != null && customization != null) return Task.CompletedTask;
            if (catalogWarmup == null || catalogWarmup.IsFaulted || catalogWarmup.IsCanceled)
                catalogWarmup = PrepareCatalogsAsync(preloadLifetime.Token);
            return catalogWarmup;
        }

        internal static bool SameAppearance(CharacterInfo a, CharacterInfo b)
        {
            if (a == null || b == null || a.Uid != b.Uid || a.Voice != b.Voice) return false;
            var x = a.Style;
            var y = b.Style;
            if (x.Gender != y.Gender || x.FaceStyle != y.FaceStyle || x.HairStyle != y.HairStyle ||
                x.EyeColor != y.EyeColor || x.HairColor != y.HairColor || x.SkinColor != y.SkinColor ||
                x.Height != y.Height || x.Body != y.Body) return false;
            // Combined equipment can keep its stats ID while changing the model.
            for (int slot = 0; slot <= 6; slot++)
                if (AppearanceItem(a, slot) != AppearanceItem(b, slot)) return false;
            return true;
        }

        internal enum PartSlot { Face, Hair, Shirt, Pants, Shoes, Hat, Glasses, Back, Weapon, Count }

        // A part keeps its own Addressables references for exactly as long as its
        // instance is displayed. A missing model is a valid, empty visual slot.
        internal sealed class PlayerPart : IDisposable
        {
            internal (int item, int variant, int skin, int eyes) Key;
            internal string Category, ModelPath, PrimaryPath, SecondaryPath, IrisPath, BlinkPath, FaceTexture;
            internal JToken SkinContract;
            internal int EquipType;
            internal bool BaseApparel;
            internal ContentAssets.Scope Assets;
            internal GameObject Instance;
            internal List<Material> Materials;
            internal List<(Material material, Color emission)> HairTints;
            internal Material Iris;
            internal FaceBlink Blink;
            internal float HeelHeight;

            internal void DescribeBody(JToken rig, string gender)
            {
                string category = Category;
                int id = Key.item;
                if (category == "hair" && Key.variant == 0) return;
                var visual = BodyItem(category, id)?[gender];
                BaseApparel = UsesBaseApparel(category, id, visual);
                if (BaseApparel)
                {
                    ModelPath = EmptyApparelModel(gender, category);
                    PrimaryPath = TexturePath(EmptyApparelTexture(gender));
                    return;
                }
                if (visual == null) throw new InvalidDataException($"Missing accepted {gender} {category} item {id}.");
                var choice = rig["creatorChoices"].FirstOrDefault(c =>
                    (string)c["appearanceCategory"] == category && (int)c["itemNumber"] == id);
                ModelPath = (string)choice?["glb"];
                string route = (string)choice?["exactRoute"];
                // Gameplay clothes can reuse a creator mesh with another texture.
                JToken model = null;
                if (Key.variant == 2)
                    model = visual["models"].Single(m => ((string)m["trueName"]).EndsWith("_type02", StringComparison.OrdinalIgnoreCase));
                else if (choice == null && category is "shirt" or "pants" or "shoes" &&
                    (string)visual["modelStatus"] == "verified_unique" && visual["models"] is JArray { Count: 1 } models)
                    model = models[0];
                if (model != null)
                {
                    ModelPath = (string)model["nativeAsset"]?["path"];
                    route = (string)model["exactRoute"];
                }
                if (string.IsNullOrEmpty(ModelPath))
                    throw new InvalidDataException($"No accepted {gender} {category} model for ID {id} ({route ?? "unresolved model"}).");
                if (route != null) SkinContract = rig["creatorParts"].SingleOrDefault(p => (string)p["exactRoute"] == route);
                string texture = (string)(visual["primaryTexture"] as JObject)?["trueName"];
                if (category == "face")
                {
                    if (UI.ColorPalette.IsCustom(Key.eyes)) IrisPath = BodyTexturePath(category, visual, texture + "_j");
                    texture += EyeTextureSuffix(Key.eyes);
                    FaceTexture = texture;
                    BlinkPath = BlinkTexturePath(texture);
                }
                if (category == "hair") texture += "_a";
                PrimaryPath = BodyTexturePath(category, visual, texture);
            }

            internal void DescribeAttachment(string gender)
            {
                if (Key.item == 0) return;
                var item = items.GetValueOrDefault((Category, Key.item));
                var visual = item?[gender];
                // Even a weapon without a model determines the selection stance.
                if (item != null) EquipType = (int)item["equipType"];
                if (UnavailableAppearance(visual)) return;
                if ((string)visual?["modelStatus"] != "verified_unique" || visual["models"] is not JArray { Count: 1 } models)
                    throw new InvalidDataException($"Equipment {Category}:{Key.item} lacks one accepted {gender} model.");
                ModelPath = (string)models[0]["nativeAsset"]["path"] ??
                    throw new InvalidDataException($"Missing {gender} {Category} model for ID {Key.item}.");
                PrimaryPath = EquippedTexturePath(visual, "primaryTexture");
                SecondaryPath = EquippedTexturePath(visual, "secondaryTexture");
            }

            public void Dispose()
            {
                if (Instance) { Instance.SetActive(false); Release(Instance); }
                if (Materials != null)
                    foreach (var material in Materials) if (material) Release(material);
                Assets?.Dispose();
            }
        }

        // Only changed slots are staged. Ownership moves to the avatar at publication,
        // so cancellation or a failed bind cannot release the displayed outfit.
        internal sealed class OutfitChange : IDisposable
        {
            readonly NativeAvatarPreview owner;
            internal readonly CharacterInfo Character;
            internal readonly PlayerPart[] Parts = new PlayerPart[(int)PartSlot.Count];
            internal string Gender, ActorRoot, SkeletonPath, SkinPath;
            internal ContentAssets.Scope RigAssets;
            internal bool HasChanges;

            internal OutfitChange(NativeAvatarPreview owner, CharacterInfo character)
            {
                this.owner = owner;
                Character = character;
            }

            internal void Describe()
            {
                var style = Character.Style;
                Gender = style.Gender switch
                {
                    1 => "male",
                    2 => "female",
                    _ => throw new InvalidDataException("Unknown avatar gender: " + style.Gender)
                };
                var rig = rigCatalog["genders"].Single(g => (string)g["gender"] == Gender);
                bool reuse = owner && owner.actor && owner.actorGender == Gender && owner.playerParts != null;
                if (reuse) ActorRoot = owner.RigRoot;
                else
                {
                    ActorRoot = (string)rig["nodes"].Single(n => (int)n["actorBoneIndex"] == 0)["fullPath"];
                    SkeletonPath = (string)rig["skeletonGlb"];
                    SkinPath = TexturePath(Gender == "male" ? "m_skin" : "f_skin");
                }

                var (face, hair, glasses) = PlayerHatPolicy(Character);
                int eyes = UI.ColorPalette.IsCustom(style.EyeColor) ? UI.ColorPalette.FirstCustom : style.EyeColor;
                Add(PartSlot.Face, "face", style.FaceStyle, face, eyes);
                Add(PartSlot.Hair, "hair", hair == 0 ? 0 : style.HairStyle, hair);
                Add(PartSlot.Shirt, "shirt", AppearanceItem(Character, 1));
                Add(PartSlot.Pants, "pants", AppearanceItem(Character, 2));
                Add(PartSlot.Shoes, "shoes", AppearanceItem(Character, 3));
                Add(PartSlot.Hat, "hat", AppearanceItem(Character, 4));
                Add(PartSlot.Glasses, "glasses", glasses ? AppearanceItem(Character, 5) : 0);
                Add(PartSlot.Back, "back", AppearanceItem(Character, 6));
                Add(PartSlot.Weapon, "weapon", AppearanceItem(Character, 0));

                void Add(PartSlot slot, string category, int id, int variant = 0, int eyeColor = 0)
                {
                    bool body = slot <= PartSlot.Shoes;
                    var key = (id, variant, body ? style.SkinColor : 0, eyeColor);
                    if (reuse && owner.playerParts[(int)slot].Key == key) return;
                    var part = new PlayerPart { Key = key, Category = category };
                    if (body) part.DescribeBody(rig, Gender);
                    else part.DescribeAttachment(Gender);
                    Parts[(int)slot] = part;
                    HasChanges = true;
                }
            }

            internal async Task PreloadAsync(CancellationToken token, Action<float> progress = null, ContentAssets.Scope warmup = null)
            {
                token.ThrowIfCancellationRequested();
                progress?.Invoke(0);
                await ContentAssets.AwaitSharedAsync(EnsureAvatarCatalogsAsync(), token);
                token.ThrowIfCancellationRequested();
                Describe();
                var tasks = new List<Task>();
                if (SkeletonPath != null)
                {
                    var scope = warmup ?? (RigAssets = new ContentAssets.Scope());
                    tasks.Add(Model(SkeletonPath, scope));
                    tasks.Add(LoadTextureAsync(SkinPath, token, scope));
                    tasks.Add(ContentAssets.GetAsync<NativePlayerAnimationProfile>(NativePlayerAnimator.ProfileAddress(Gender), token));
                }
                foreach (var part in Parts)
                {
                    if (part?.ModelPath == null) continue;
                    var scope = warmup ?? (part.Assets = new ContentAssets.Scope());
                    tasks.Add(Model(part.ModelPath, scope));
                    if (part.PrimaryPath != null) tasks.Add(LoadTextureAsync(part.PrimaryPath, token, scope));
                    if (part.SecondaryPath != null) tasks.Add(LoadTextureAsync(part.SecondaryPath, token, scope));
                    if (part.IrisPath != null) tasks.Add(LoadTextureAsync(part.IrisPath, token, scope));
                    if (part.BlinkPath != null) tasks.Add(LoadTextureAsync(part.BlinkPath, token, scope));
                    if (part.Category == "weapon" && part.EquipType is 1 or 2) tasks.Add(NativeSwordTrail.PreloadAsync(token));
                }
                int completed = 0;
                if (progress != null && tasks.Count > 0) await Task.WhenAll(tasks.Select(Complete));
                else
                {
                    await Task.WhenAll(tasks);
                    token.ThrowIfCancellationRequested();
                    progress?.Invoke(1);
                }

                async Task Complete(Task task)
                {
                    await task;
                    token.ThrowIfCancellationRequested();
                    progress((float)++completed / tasks.Count);
                }

                async Task Model(string path, ContentAssets.Scope scope)
                {
                    if (!await NativeModelAssets.PreloadAsync(path, token, scope))
                        throw new FileNotFoundException("Missing avatar model", path);
                }
            }

            public void Dispose()
            {
                foreach (var part in Parts) part?.Dispose();
                RigAssets?.Dispose();
            }
        }
    }
}
