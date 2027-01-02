#if UNITY_EDITOR || DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FFOne.Creation;
using FFOne.Integration;
using FFOne.Network;
using FFOne.UI;
using FFOne.World;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace FFOne.Content
{
    // Uses the actual player catalog, avatar, animation events and shot presentation.
    // Targets are local to this stage. The live weapon acceptance covers server damage.
    internal sealed class NativeEquipmentSmoke : MonoBehaviour
    {
        const int StageLayer = 30;
        readonly List<object> outfits = new();
        readonly List<object> attacks = new();
        readonly List<object> vehicles = new();
        readonly List<string> failures = new();
        string directory;
        Camera view;
        RenderTexture image;
        NativeAvatarPreview avatar;
        CancellationTokenSource lifetime;
        CancellationToken token;
        int previousFrameRate;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Launch()
        {
            if (Debug.isDebugBuild && Environment.GetCommandLineArgs().Any(arg => arg is "--native-equipment-smoke" or "--native-vehicle-smoke")
                && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(DevelopmentConnection.ProfilesVariable)))
                new GameObject("Equipment acceptance").AddComponent<NativeEquipmentSmoke>();
        }

        async void Start()
        {
            bool riders = Environment.GetCommandLineArgs().Contains("--native-vehicle-smoke");
            directory = Path.Combine(Environment.GetEnvironmentVariable(DevelopmentConnection.ProfilesVariable), riders ? "vehicles" : "equipment");
            Directory.CreateDirectory(directory);
            using var run = new CancellationTokenSource();
            lifetime = run;
            token = run.Token;
            try
            {
                await ContentAssets.InitializeAsync(token);
                var creation = await CreationCatalog.LoadAsync(token);
                var catalog = await WorldWeaponCatalog.LoadAsync(token);
                if (riders)
                {
                    await NativeData.ObjectAsync("characters/player/shared/vehicles", token);
                    foreach (var style in new[] { "standard", "board", "cloud" })
                        await EffectPrefabs.GetAsync(EffectPrefabs.VehicleResource(style), token);
                    foreach (int effect in new[] { 425, 833, 834 })
                        await EffectPrefabs.GetAsync(EffectPrefabs.Resource(effect), token);
                }
                else await CheckItemIcons(token);
                token.ThrowIfCancellationRequested();
                PrepareStage();
                foreach (int gender in new[] { 1, 2 })
                {
                    int Choice(string slot) => (int)creation.Choices(slot, gender)[0]["value"];
                    var character = CreationCatalog.Preview(new CharacterCreation
                    {
                        Style = new CharacterStyle { Gender = gender, FaceStyle = Choice("face"), HairStyle = Choice("hair") },
                        UpperBodyId = Choice("shirt"), LowerBodyId = Choice("pants"), FootId = Choice("shoes")
                    });
                    await Dress(character, 679, 829, 3);
                    if (riders)
                    {
                        await CheckRiders(gender);
                        avatar.Clear();
                        continue;
                    }
                    await Dress(character, 758, 822, 174);
                    await Dress(character, 758, 655, 174, 354);
                    await Dress(character, 758, 662, 174, 355);
                    await Dress(character, 758, 663, 174);
                    foreach (int id in new[] { 357, 358, 359, 360, 361, 712, 758, 759 })
                    {
                        await Dress(character, id, 829, 174);
                        var weapon = catalog.Find(id);
                        foreach (bool charged in new[] { false, true })
                            await Shoot(weapon, charged, gender);
                    }
                    avatar.Clear();
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (Exception error)
            {
                failures.Add(error.ToString());
                Debug.LogException(error);
            }
            finally
            {
                lifetime = null;
                ReleaseStage();
            }
            bool passed = failures.Count == 0;
            File.WriteAllText(Path.Combine(directory, "result.json"),
                JsonConvert.SerializeObject(new { passed, failures, outfits, attacks, vehicles }, Formatting.Indented));
            Application.Quit(passed ? 0 : 1);
        }

        void OnDisable()
        {
            lifetime?.Cancel();
            ReleaseStage();
        }

        void ReleaseStage()
        {
            if (avatar)
            {
                avatar.gameObject.SetActive(false);
                Destroy(avatar.gameObject);
                avatar = null;
                Application.targetFrameRate = previousFrameRate;
            }
            if (image)
            {
                image.Release();
                Destroy(image);
                image = null;
            }
            view = null;
        }

        async Task NextFrame()
        {
            await Task.Yield();
            token.ThrowIfCancellationRequested();
        }

        async Task CheckRiders(int gender)
        {
            var catalog = GameplayUiCatalog.Load();
            var animator = avatar.PlayerAnimation.Animator;
            int left = animator.GetLayerIndex(NativePlayerAnimator.LeftTurnLayer);
            int right = animator.GetLayerIndex(NativePlayerAnimator.RightTurnLayer);
            avatar.SetComputerPresentation(true, view);
            animator.Update(.01f);
            animator.Update(.45f);
            await NextFrame();
            await CaptureComputer(gender, 425);
            avatar.ClearComputer();
            var rows = NativeData.Object("characters/player/shared/vehicles")["vehicles"];
            foreach (var row in rows)
            {
                int item = (int)row["itemId"];
                int type = catalog.Item(10, item).VehicleEquipType;
                string prefix = type == 1 ? "board_" : "scooter_";
                string label = gender + "-" + item;
                if (type is < 1 or > 3 || !avatar.SetPersonalVehicle(item))
                    throw new InvalidDataException(label + " mount " + avatar.LastError);
                var poses = new List<string>();
                void Expect(string name, float advance = .2f)
                {
                    animator.Update(.01f);
                    animator.Update(advance);
                    string expected = prefix + name;
                    var clip = animator.GetCurrentAnimatorClipInfo(0).OrderByDescending(c => c.weight).FirstOrDefault().clip;
                    string actual = clip ? NativePlayerAnimator.MotionName(clip) : "empty";
                    poses.Add(actual);
                    if (actual != expected) failures.Add(label + " expected " + expected + " saw " + actual);
                }
                Expect("stand1");
                avatar.UpdateVehicleTravel(0, 1, true, false, .25f);
                Expect("run");
                avatar.UpdateVehicleTravel(1, -1, true, false, .25f);
                Expect("runback");
                string turns = type == 1 ? "" : "scooter_";
                if (!animator.GetCurrentAnimatorStateInfo(left).IsName(turns + "turnleft") ||
                    !animator.GetCurrentAnimatorStateInfo(right).IsName(turns + "turnright") ||
                    !Mathf.Approximately(animator.GetFloat(NativePlayerAnimator.LeftTurn), .5f)) failures.Add(label + " reverse turn");
                avatar.UpdateVehicleTravel(0, 1, false, true, .25f);
                Expect("jumpstart");
                animator.Update(.65f);
                Expect("jump", .35f);
                avatar.UpdateVehicleTravel(0, 1, true, false, .25f);
                Expect("jumplandrun");
                avatar.UpdateVehicleTravel(0, 0, false, true, .25f);
                Expect("jumpstart");
                avatar.UpdateVehicleTravel(0, 0, true, false, .25f);
                Expect("jumpend");
                avatar.SetComputerPresentation(true, view);
                Expect("inven", .45f);
                await NextFrame();
                int computer = avatar.ComputerId;
                if (computer != (type == 1 ? 833 : 834) || !avatar.ComputerEffect) failures.Add(label + " inventory computer");
                if (item is 1 or 4) await CaptureComputer(gender, computer);
                avatar.ClearComputer();
                avatar.SetPersonalVehicle(0);
                prefix = "";
                Expect("stand1", .35f);
                vehicles.Add(new { gender, item, type, computer, turns, poses });
                await NextFrame();
            }
        }

        async Task CaptureComputer(int gender, int effect)
        {
            if (avatar.ComputerId != effect || !avatar.ComputerEffect)
                throw new InvalidDataException("Missing inventory model ES" + effect);
            foreach (var node in avatar.ComputerEffect.GetComponentsInChildren<Transform>(true))
                node.gameObject.layer = StageLayer;
            for (int i = 0; i < 24; i++) await NextFrame();
            Capture($"{gender}-computer-{effect}", new Vector3(3.7f, 1.5f, 2.1f), new Vector3(0, 1.05f, .38f));
        }

        void PrepareStage()
        {
            var stage = new GameObject("Equipment stage") { layer = StageLayer };
            stage.transform.SetParent(transform, false);
            avatar = stage.AddComponent<NativeAvatarPreview>();
            previousFrameRate = Application.targetFrameRate;
            Application.targetFrameRate = 60;
            image = new RenderTexture(1280, 720, 24);
            image.Create();
            view = new GameObject("Equipment camera").AddComponent<Camera>();
            view.transform.SetParent(stage.transform, false);
            view.enabled = false;
            view.cullingMask = 1 << StageLayer;
            view.clearFlags = CameraClearFlags.SolidColor;
            view.backgroundColor = new Color(.14f, .18f, .24f, 1);
            view.fieldOfView = 36;
            view.aspect = 16f / 9;
            view.GetUniversalAdditionalCameraData().renderPostProcessing = false;
            var light = new GameObject("Equipment light").AddComponent<Light>();
            light.transform.SetParent(stage.transform, false);
            light.type = LightType.Directional;
            light.cullingMask = view.cullingMask;
            light.transform.rotation = Quaternion.Euler(35, -30, 0);
        }

        static async Task CheckItemIcons(CancellationToken token)
        {
            var catalog = GameplayUiCatalog.Load();
            foreach (var (type, id, icon) in new[] { (4, 354, 2316), (4, 355, 2445),
                         (1, 655, 2355), (1, 662, 2388), (1, 663, 2389) })
            {
                string address = catalog.Item(type, id).IconAddress;
                string expected = "cosicon_" + icon;
                var texture = await ContentAssets.GetAsync<Texture2D>(address, token);
                if (!texture || texture.name != expected || texture.width != 64 || texture.height != 64)
                    throw new InvalidDataException($"Item {type}:{id} expected {expected} at {address}");
            }
        }

        async Task Dress(FFOne.Network.CharacterInfo character, int weapon, int shirt, int back, int hat = 0)
        {
            foreach (var (slot, id) in new[] { (0, weapon), (1, shirt), (2, 653), (3, 653), (4, hat), (6, back) })
                character.Equipment[slot] = new EquipmentItem { ItemType = slot, ItemId = id, Option = 1 };
            using var change = new NativeAvatarPreview.OutfitChange(avatar, character);
            await change.PreloadAsync(token);
            token.ThrowIfCancellationRequested();
            avatar.Apply(change, true);
            string label = $"{character.Style.Gender}-{weapon}-{shirt}-{back}";
            if (!avatar.IsReady || !string.IsNullOrEmpty(avatar.LastError))
                throw new InvalidDataException(label + " " + avatar.LastError);
            var skins = avatar.GetComponentsInChildren<SkinnedMeshRenderer>();
            if (skins.Any(s => !s.sharedMesh || s.bones.Any(b => !b))) failures.Add(label + " skin binding");
            for (int i = 0; i < 12; i++) await NextFrame();
            var visible = avatar.GetComponentsInChildren<Renderer>().Where(r => r.enabled).ToArray();
            var models = visible.Select(r => r.name).ToArray();
            var textures = visible.SelectMany(s => s.sharedMaterials)
                .Where(m => m && m.HasProperty("_MainTex")).Select(m => m.GetTexture("_MainTex"))
                .Where(t => t).Select(t => t.name).Distinct().ToArray();
            if (!textures.Contains("m_pants_treasurehunter") || !textures.Contains("m_shoes_treasurehunter"))
                failures.Add(label + " missing Treasure Hunter clothing");
            foreach (var (socket, texture, equipped) in new[] {
                ("Bip01 back01", "back_mercenaryjetpack", back == 174),
                ("Bip01 Rweapon01", "pistolhat_musketpropeller", weapon == 758) })
            {
                bool attached = visible.OfType<MeshRenderer>().Any(r =>
                    r.GetComponentsInParent<Transform>().Any(t => t.name == socket) &&
                    r.sharedMaterials.Any(m =>
                    {
                        if (!m || !m.HasProperty("_MainTex")) return false;
                        var mainTexture = m.GetTexture("_MainTex");
                        return mainTexture && mainTexture.name == texture;
                    }));
                if (attached != equipped) failures.Add(label + " unexpected attachment state: " + socket);
            }
            var stance = avatar.PlayerAnimation.Animator.GetCurrentAnimatorStateInfo(0).shortNameHash;
            var expected = NativeAvatarPreview.PreviewStance(WorldWeaponCatalog.Load().Find(weapon).EquipType);
            if (stance != Animator.StringToHash(expected)) failures.Add(label + " stance " + expected);
            outfits.Add(new { label, models, textures, stance, expected });
            if (weapon is 679 or 712 or 758 or 759)
            {
                Capture(label + "-back", new Vector3(.75f, 1.2f, -3.75f), Vector3.up * .93f);
                Capture(label + "-front", new Vector3(1.4f, 1.2f, 3.7f), Vector3.up * .93f);
                if (weapon == 758 && shirt == 829)
                    Capture(label + "-side", new Vector3(-2.5f, 1.1f, .95f), Vector3.up);
            }
        }

        async Task Shoot(WorldWeaponDefinition weapon, bool charged, int gender)
        {
            var bullet = weapon.Bullet(charged) ?? throw new InvalidDataException("Missing bullet for " + weapon.Id);
            if (bullet.Id != (charged ? weapon.BoostedEffect : weapon.Effect))
                failures.Add("Substituted bullet for " + weapon.Id);
            foreach (string name in weapon.Sounds(charged))
                await ContentAssets.GetAsync<AudioClip>(NativeCombatEffect.CombatAudioAddress(name), token);
            if (bullet.Fire > 0) await EffectPrefabs.GetAsync(EffectPrefabs.Resource(bullet.Fire), token);
            await EffectPrefabs.GetAsync(EffectPrefabs.Resource(bullet.Particle, true), token);
            await EffectPrefabs.GetAsync(EffectPrefabs.Resource(bullet.Impact), token);
            string cue = NativeCombatEffect.CombatAudioAddress(bullet.ImpactSound);
            await ContentAssets.GetAsync<AudioClip>(cue, token);
            token.ThrowIfCancellationRequested();
            var parent = new GameObject("Attack").transform;
            parent.SetParent(avatar.transform, false);
            var targets = new Transform[weapon.Targets];
            var muzzle = avatar.FindWeaponLink(bullet.FireLink);
            string label = $"{gender}-{weapon.Id}-{(charged ? "charged" : "ordinary")}";
            if (weapon.Id == 758 && !muzzle) failures.Add(label + " missing " + bullet.FireLink);
            avatar.PlayerAnimation.Play(WorldWeaponCatalog.AttackClip(weapon.EquipType), true);
            for (int i = 0; i < targets.Length; i++)
            {
                var target = targets[i] = new GameObject("Target").transform;
                target.SetParent(parent);
                target.position = new Vector3((i - (targets.Length - 1) * .5f) * 1.5f, 0, 3);
                var contact = target.position + Vector3.up;
                if (i == 0)
                    NativeCombatEffect.PresentLocalAttack(avatar, parent, weapon, charged, bullet, muzzle, Vector3.up, target, contact, view, .5f);
                else
                    NativeCombatEffect.PresentShot(avatar, parent, bullet, muzzle, Vector3.up, target, contact, view, .5f, true, false);
            }
            float start = Time.time;
            string sound = null, hitSound = null;
            int flights = 0, impacts = 0, flashes = 0;
            bool captured = false, capturedImpact = false;
            while (Time.time - start < Mathf.Max(1.05f, bullet.HideTime + bullet.Lifetime + .2f))
            {
                await NextFrame();
                var audio = parent.GetComponentsInChildren<AudioSource>().Where(s => s.spatialBlend == 0 && s.isPlaying && s.clip).ToArray();
                if (audio.Length > 1) throw new InvalidOperationException(label + " repeated audio");
                if (audio.Length == 1) sound = audio[0].clip.name;
                var hit = parent.GetComponentsInChildren<AudioSource>().FirstOrDefault(s => s.spatialBlend > 0 && s.isPlaying && s.clip);
                if (hit) hitSound = hit.clip.name;
                var fx = parent.GetComponentsInChildren<NativeCombatEffect>();
                int Count(int id) => id > 0 ? fx.Count(e => e.name == "Native combat ES" + id) : 0;
                impacts = Math.Max(impacts, Count(bullet.Impact));
                flights = Math.Max(flights, Count(bullet.Particle));
                flashes = Math.Max(flashes, Count(bullet.Fire));
                if (!captured && weapon.Id >= 712 && Count(bullet.Particle) > 0 && Time.time - start > bullet.HideTime + .4f * bullet.Lifetime)
                {
                    foreach (var node in parent.GetComponentsInChildren<Transform>(true)) node.gameObject.layer = StageLayer;
                    Capture(label + "-flight", new Vector3(3.7f, 1.6f, 2.6f), new Vector3(0, .95f, 1.25f));
                    captured = true;
                }
                if (!capturedImpact && weapon.Id >= 712 && impacts > 0 && Time.time - start > bullet.HideTime + bullet.Lifetime + .06f)
                {
                    foreach (var node in parent.GetComponentsInChildren<Transform>(true)) node.gameObject.layer = StageLayer;
                    Capture(label + "-impact", new Vector3(2, 1.9f, 7), new Vector3(0, 1, 2));
                    capturedImpact = true;
                }
            }
            attacks.Add(new { label, sound, hitSound, route = bullet.Id, targets = targets.Length, flights, impacts, flashes });
            if (sound == null || hitSound == null || impacts != targets.Length
                || flashes != (bullet.Fire > 0 ? 1 : 0) || flights != targets.Length)
                failures.Add(label + " presentation");
            Destroy(parent.gameObject);
            await NextFrame();
        }

        void Capture(string name, Vector3 from, Vector3 target)
        {
            view.transform.SetPositionAndRotation(from, Quaternion.LookRotation(target - from));
            var request = new UniversalRenderPipeline.SingleCameraRequest { destination = image };
            var previous = RenderTexture.active;
            var previousTarget = view.targetTexture;
            var frame = new Texture2D(image.width, image.height, TextureFormat.RGB24, false);
            try
            {
                RenderPipeline.SubmitRenderRequest(view, request);
                RenderTexture.active = image;
                frame.ReadPixels(new Rect(0, 0, image.width, image.height), 0, 0);
                frame.Apply();
                File.WriteAllBytes(Path.Combine(directory, name + ".png"), frame.EncodeToPNG());
            }
            finally
            {
                RenderTexture.active = previous;
                if (view) view.targetTexture = previousTarget;
                Destroy(frame);
            }
        }
    }
}
#endif
