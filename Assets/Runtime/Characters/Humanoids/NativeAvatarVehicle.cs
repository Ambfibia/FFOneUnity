using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FFOne.UI;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace FFOne.Content
{
    public sealed partial class NativeAvatarPreview
    {
        static JObject vehicles;
        GameObject personalVehicle;
        readonly List<Material> vehicleMaterials = new();
        int vehicleId;
        string vehiclePrefix;
        NativeVehicleTilt vehicleTilt;
        Transform tiltedModel;
        Quaternion untiltedRotation;
        Quaternion boardSocketRotation, boardTilt;
        BoardPose boardPose;
        public int PersonalVehicleId => vehicleId;
        public GameObject PersonalVehicleObject => personalVehicle;
        internal bool HasTransportPose => PersonalVehicleId > 0 || ziplinePresentation || launcherPresentation || skywayModel != null;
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

        public bool SetPersonalVehicle(int itemId)
        {
            if (vehicleId == itemId && (itemId == 0 || personalVehicle)) return true;
            CancelEmote();
            playerAnimation?.ResetLocomotion();
            ClearVehicleVisual(); vehicleId = 0; vehiclePrefix = null;
            if (itemId == 0 || !actor || actorBones == null) { if (itemId == 0) playerAnimation?.Play("stand1"); return itemId == 0; }
            try
            {
                vehicles ??= Read("characters/player/shared/vehicles");
                var row = vehicles["vehicles"]!.SingleOrDefault(v => (int)v["itemId"] == itemId)
                    ?? throw new InvalidDataException("Missing accepted vehicle appearance: " + itemId);
                var item = GameplayUiCatalog.Load().Item(10, itemId) ?? throw new InvalidDataException("Missing vehicle table row: " + itemId);
                string prefix = item.VehicleEquipType switch { 1 => "board_", 2 or 3 => "scooter_", _ => throw new InvalidDataException("Unsupported vehicle equip type: " + item.VehicleEquipType) };
                string root = actorGender == "male" ? "m" : "w";
                string socketPath = root + "/Bip01/Bip01 NonAccum/Bip01 Pelvis/Bip01 R Thigh/Bip01 R Calf/Bip01 R Foot/vehicle";
                if (!actorBones.TryGetValue(socketPath, out var socket)) throw new InvalidDataException("Missing accepted vehicle socket: " + socketPath);
                // The invisible mounts still own a socket, locomotion and an engine.
                bool invisible = (bool?)row["invisible"] == true;
                // GameFrame.LoadVehicle instantiates at socket.position and socket.rotation * Euler(90,0,0),
                // then reparents retaining world scale. This is different from equipment's scale-one socket policy.
                personalVehicle = invisible ? new GameObject() : Instantiate(Load<GameObject>((string)row["model"]));
                personalVehicle.transform.SetPositionAndRotation(socket.position, socket.rotation * Quaternion.Euler(90, 0, 0));
                personalVehicle.name = "Personal vehicle " + itemId;
                personalVehicle.transform.SetParent(socket, true);
                boardSocketRotation = personalVehicle.transform.localRotation;
                boardTilt = Quaternion.identity;
                if (prefix == "board_" && leftFoot && rightFoot)
                    boardPose = new BoardPose(leftFoot, rightFoot);
                personalVehicle.layer = gameObject.layer;
                if (!invisible) ConfigureVehicleVisual(row);
                vehicleId = itemId;
                vehiclePrefix = prefix;
                vehicleTilt = new NativeVehicleTilt(item.VehicleEquipType);
                playerAnimation.CancelUpperMotion();
                SetWeaponVisible(false);
                playerAnimation.Play(LocomotionClip("stand1"), true);
                LastError = null;
                return true;
            }
            catch (Exception e)
            {
                ClearPersonalVehicle();
                playerAnimation?.Play("stand1");
                LastError = e.Message;
                Debug.LogWarning("FFOne vehicle: " + LastError, this);
                return false;
            }
        }
        void ConfigureVehicleVisual(JToken row)
        {
            foreach (var animation in personalVehicle.GetComponentsInChildren<Animation>(true))
            {
                foreach (AnimationState clip in animation) clip.wrapMode = WrapMode.Loop;
                animation.wrapMode = WrapMode.Loop; if (animation.clip) animation.Play();
            }
            var texture = Load<Texture2D>((string)row["texture"]);
            foreach (var renderer in personalVehicle.GetComponentsInChildren<Renderer>(true))
                renderer.sharedMaterials = renderer.sharedMaterials.Select(source => {
                    var material = new Material(source); vehicleMaterials.Add(material);
                    if (!source.name.Contains("override", StringComparison.OrdinalIgnoreCase))
                        material.SetTexture("_MainTex", texture);
                    NativeAvatarMaterials.Configure(material, "vehicle");
                    return material;
                }).ToArray();
            foreach (var node in personalVehicle.GetComponentsInChildren<Transform>(true)) node.gameObject.layer = gameObject.layer;
            personalVehicle.AddComponent<NativeVehicleExhaust>().Initialize((string)row["model"]);
        }
        internal bool WeaponHolstered { get; private set; }

        internal void SetWeaponHolstered(bool hidden)
        {
            if (WeaponHolstered == hidden) return;
            WeaponHolstered = hidden;
            SetWeaponVisible(!hidden && !HasTransportPose && !HasActiveEmote);
        }

        void SetWeaponVisible(bool visible)
        {
            if (actorBones == null) return;
            visible &= ComputerId == 0 && !WeaponHolstered;
            foreach (var pair in actorBones.Where(p => p.Key.EndsWith("/Bip01 Rweapon01", StringComparison.Ordinal) || p.Key.EndsWith("/Bip01 Lweapon01", StringComparison.Ordinal)))
                foreach (var renderer in pair.Value.GetComponentsInChildren<Renderer>(true))
                    if (!ziplineTrolley || !renderer.transform.IsChildOf(ziplineTrolley.transform)) renderer.enabled = visible;
        }
        void RestorePersonalVehicle()
        {
            int wanted = vehicleId;
            if (wanted <= 0) return;
            if (personalVehicle && personalVehicle.transform.IsChildOf(actor.transform))
            {
                // Ordinary equipment updates reuse this rig. Keep the active mount and
                // jump/landing state, but hide any weapon renderers the update replaced.
                SetWeaponVisible(false); return;
            }
            vehicleId = -1; SetPersonalVehicle(wanted);
        }
        void ClearVehicleVisual()
        {
            boardPose?.Restore();
            boardPose = null;
            if (tiltedModel) tiltedModel.localRotation = untiltedRotation;
            tiltedModel = null;
            vehicleTilt = default;
            if (personalVehicle) { personalVehicle.SetActive(false); Release(personalVehicle); }
            personalVehicle = null;
            foreach (var material in vehicleMaterials) if (material) Release(material);
            vehicleMaterials.Clear(); SetWeaponVisible(true);
        }
        void ClearPersonalVehicle() { ClearVehicleVisual(); vehicleId = 0; vehiclePrefix = null; }
    }
}
