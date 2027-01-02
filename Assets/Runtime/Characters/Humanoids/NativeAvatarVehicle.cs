using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FFOne.UI;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace FFOne.Content
{
    public sealed partial class NativeAvatarPreview
    {
        const string VehicleCatalog = "characters/player/shared/vehicles";
        static JObject vehicles;
        static Task<JObject> vehicleCatalogWarmup;
        GameObject personalVehicle;
        Bounds vehicleBounds;
        ContentAssets.Scope vehicleAssets;
        int vehicleId;
        string vehiclePrefix;
        NativeVehicleTilt vehicleTilt;
        Transform tiltedModel;
        Quaternion untiltedRotation;
        Quaternion boardSocketRotation, boardTilt;
        BoardPose boardPose;
        public int PersonalVehicleId => vehicleId;
        public GameObject PersonalVehicleObject => personalVehicle;
        internal Bounds VehicleBounds => vehicleBounds;
        internal bool HasTransportPose => PersonalVehicleId > 0 || ziplinePresentation || launcherPresentation || skywayPresentation;
        public string LocomotionClip(string clip) => vehicleId > 0 && clip is "stand1" or "run" or "runback" or "jumpstart" or "jump" or "jumpend" or "jumplandrun" or "inven"
            ? vehiclePrefix + clip : clip;
        public bool PlayLocomotion(string clip, bool restart = false)
        {
            if (!playerAnimation) return false;
            if (emoteCode != 0)
            {
                if (clip == "stand1" && !restart) return true;
                CancelEmote();
            }
            if (vehicleId > 0 && clip is "stand1" or "run" or "runback" or "jumpstart")
            {
                UpdateTravel(clip, vehiclePrefix);
                return true;
            }
            return playerAnimation.Play(LocomotionClip(clip), restart);
        }

        // Remote movement and vehicle packets report contact, not the landing pose or its duration.
        internal void UpdateTravel(string clip, string prefix)
        {
            bool launch = clip == "jumpstart";
            float forward = clip == "run" ? 1 : clip == "runback" ? -1 : 0;
            playerAnimation.UpdateLocomotion(0, forward, !launch, launch, prefix, false, 1);
        }

        internal void UpdateVehicleTravel(float side, float forward, bool grounded, bool launched,
            float delta, float vertical = float.NegativeInfinity)
        {
            playerAnimation.UpdateLocomotion(side, forward, grounded, launched, vehiclePrefix, false, delta, vertical);
        }

        internal void UpdateVehicleTilt(Vector3 normal, Vector3 velocity, bool jumping, float delta)
        {
            if (!actor || vehicleId <= 0) return;
            if (vehiclePrefix == "board_")
            {
                var heading = transform.rotation;
                boardTilt = Quaternion.Inverse(heading) *
                    vehicleTilt.Step(heading * boardTilt, heading, normal, velocity, jumping, delta);
                return;
            }
            if (!tiltedModel)
            {
                tiltedModel = actor.transform;
                untiltedRotation = tiltedModel.localRotation;
            }
            tiltedModel.rotation = vehicleTilt.Step(tiltedModel.rotation, transform.rotation, normal, velocity, jumping, delta);
        }

        void FinishBoardPose()
        {
            if (vehiclePrefix != "board_" || !personalVehicle) return;
            var board = personalVehicle.transform;
            var heading = transform.rotation;
            var tilt = heading * boardTilt * Quaternion.Inverse(heading);
            var rotation = tilt * board.parent.rotation * boardSocketRotation;
            boardPose?.Fit(board.parent.position.y, tilt);
            board.rotation = rotation;
        }

        static (bool invisible, string model, string texture) VehicleAppearance(int itemId)
        {
            vehicles ??= Read(VehicleCatalog);
            var row = vehicles["vehicles"]!.SingleOrDefault(v => (int)v["itemId"] == itemId)
                ?? throw new InvalidDataException("Missing accepted vehicle appearance: " + itemId);
            return ((bool?)row["invisible"] == true, (string)row["model"], (string)row["texture"]);
        }

        internal static async Task PreloadVehicleAsync(int itemId, CancellationToken token, ContentAssets.Scope scope)
        {
            token.ThrowIfCancellationRequested();
            if (itemId == 0) return;
            if (vehicles == null)
            {
                if (vehicleCatalogWarmup == null || vehicleCatalogWarmup.IsFaulted || vehicleCatalogWarmup.IsCanceled)
                    vehicleCatalogWarmup = NativeData.ObjectAsync(VehicleCatalog, preloadLifetime.Token);
                var pending = vehicleCatalogWarmup;
                await ContentAssets.AwaitSharedAsync(pending, token);
                vehicles = pending.Result;
            }

            var appearance = VehicleAppearance(itemId);
            if (appearance.invisible) return;
            var model = NativeModelAssets.PreloadAsync(appearance.model, token, scope);
            await Task.WhenAll(model, LoadTextureAsync(appearance.texture, token, scope),
                NativeVehicleExhaust.PreloadAsync(appearance.model, token));
            token.ThrowIfCancellationRequested();
            if (!model.Result) throw new FileNotFoundException("Missing vehicle model", appearance.model);
        }

        public bool SetPersonalVehicle(int itemId)
        {
            ContentAssets.Scope scope = null;
            return SetPersonalVehicle(itemId, ref scope);
        }

        internal bool SetPersonalVehicle(int itemId, ref ContentAssets.Scope scope)
        {
            if (vehicleId == itemId && (itemId == 0 || personalVehicle)) return true;
            CancelEmote();
            if (playerAnimation) playerAnimation.ResetLocomotion();
            ClearPersonalVehicle();
            try
            {
                if (itemId == 0 || !actor || actorBones == null)
                {
                    if (itemId == 0 && playerAnimation) playerAnimation.Play("stand1");
                    return itemId == 0;
                }
                var appearance = VehicleAppearance(itemId);
                var item = GameplayUiCatalog.Load().Item(10, itemId) ?? throw new InvalidDataException("Missing vehicle table row: " + itemId);
                string prefix = item.VehicleEquipType switch { 1 => "board_", 2 or 3 => "scooter_", _ => throw new InvalidDataException("Unsupported vehicle equip type: " + item.VehicleEquipType) };
                string root = actorGender == "male" ? "m" : "w";
                string socketPath = root + "/Bip01/Bip01 NonAccum/Bip01 Pelvis/Bip01 R Thigh/Bip01 R Calf/Bip01 R Foot/vehicle";
                if (!actorBones.TryGetValue(socketPath, out var socket)) throw new InvalidDataException("Missing accepted vehicle socket: " + socketPath);
                // The invisible mounts still own a socket, locomotion and an engine.
                // GameFrame.LoadVehicle instantiates at socket.position and socket.rotation * Euler(90,0,0),
                // then reparents retaining world scale. This is different from equipment's scale-one socket policy.
                vehicleAssets = scope ?? new ContentAssets.Scope();
                scope = null;
                personalVehicle = appearance.invisible ? new GameObject() : Instantiate(Load<GameObject>(appearance.model, vehicleAssets));
                personalVehicle.transform.SetPositionAndRotation(socket.position, socket.rotation * Quaternion.Euler(90, 0, 0));
                personalVehicle.name = "Personal vehicle " + itemId;
                personalVehicle.transform.SetParent(socket, true);
                boardSocketRotation = personalVehicle.transform.localRotation;
                boardTilt = Quaternion.identity;
                if (prefix == "board_" && leftFoot && rightFoot)
                    boardPose = new BoardPose(leftFoot, rightFoot);
                personalVehicle.layer = gameObject.layer;
                if (!appearance.invisible) ConfigureVehicleVisual(appearance.model, appearance.texture);
                vehicleId = itemId;
                vehiclePrefix = prefix;
                vehicleTilt = new NativeVehicleTilt(item.VehicleEquipType);
                playerAnimation.CancelUpperMotion();
                playerAnimation.Play(LocomotionClip("stand1"), true);
                LastError = null;
                return true;
            }
            catch (Exception e)
            {
                ClearPersonalVehicle();
                if (playerAnimation) playerAnimation.Play("stand1");
                LastError = e.Message;
                Debug.LogWarning("FFOne vehicle: " + LastError, this);
                return false;
            }
            finally { RefreshWeaponVisibility(); }
        }
        void ConfigureVehicleVisual(string modelPath, string texturePath)
        {
            foreach (var animation in personalVehicle.GetComponentsInChildren<Animation>(true))
            {
                foreach (AnimationState clip in animation) clip.wrapMode = WrapMode.Loop;
                animation.wrapMode = WrapMode.Loop; if (animation.clip) animation.Play();
            }
            var texture = Load<Texture2D>(texturePath, vehicleAssets);
            var resources = GeneratedRenderResources.For(personalVehicle);
            // Measure once in chassis axes, before exhaust and other effects are
            // attached. World renderer bounds would grow as the rider turns.
            Vector3 min = Vector3.positiveInfinity, max = Vector3.negativeInfinity;
            var toVehicle = personalVehicle.transform.worldToLocalMatrix;
            foreach (var renderer in personalVehicle.GetComponentsInChildren<Renderer>(true))
            {
                var bounds = renderer is SkinnedMeshRenderer skin && skin.sharedMesh
                    ? skin.sharedMesh.bounds : renderer.localBounds;
                World.WorldObjectRange.Accumulate(bounds.min, bounds.max, toVehicle * renderer.transform.localToWorldMatrix,
                    ref min, ref max);
                renderer.sharedMaterials = renderer.sharedMaterials.Select(source => {
                    var material = resources.Own(new Material(source));
                    if (!source.name.Contains("override", StringComparison.OrdinalIgnoreCase))
                        material.SetTexture("_MainTex", texture);
                    NativeAvatarMaterials.Configure(material, "vehicle");
                    return material;
                }).ToArray();
            }
            if (float.IsFinite(min.x)) vehicleBounds.SetMinMax(min, max);
            foreach (var node in personalVehicle.GetComponentsInChildren<Transform>(true)) node.gameObject.layer = gameObject.layer;
            personalVehicle.AddComponent<NativeVehicleExhaust>().Initialize(modelPath);
        }
        void RestorePersonalVehicle()
        {
            int wanted = vehicleId;
            if (wanted <= 0) return;
            // Equipment updates on the same rig keep the mount and its jump phase.
            if (personalVehicle && personalVehicle.transform.IsChildOf(actor.transform)) return;
            // A replacement rig needs a new socket, but uses the same resident vehicle.
            var scope = vehicleAssets;
            vehicleAssets = null;
            vehicleId = -1;
            try { SetPersonalVehicle(wanted, ref scope); }
            finally { scope?.Dispose(); }
        }
        void ClearPersonalVehicle()
        {
            boardPose?.Restore();
            boardPose = null;
            if (tiltedModel) tiltedModel.localRotation = untiltedRotation;
            tiltedModel = null;
            vehicleTilt = default;
            if (personalVehicle) { personalVehicle.SetActive(false); Release(personalVehicle); }
            personalVehicle = null;
            vehicleBounds = default;
            vehicleAssets?.Dispose();
            vehicleAssets = null;
            vehicleId = 0;
            vehiclePrefix = null;
        }
    }
}
