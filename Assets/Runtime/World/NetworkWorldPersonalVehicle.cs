using FFOne.UI;
using FFOne.Content;
using UnityEngine;

namespace FFOne.World
{
    public sealed partial class NetworkWorldController
    {
        public bool PersonalVehicleMounted => avatar && avatar.PersonalVehicleId > 0;
        public int PersonalVehicleId => avatar ? avatar.PersonalVehicleId : 0;
        public float PersonalVehicleSpeed { get; private set; }
        internal event System.Action VehicleDismountRequested;
        readonly PersonalVehicleMotion vehicleMotion = new();
        MotionProfiles motionProfiles = new();
        MotionProfile vehicleProfile, walkingProfile;
        AudioSource vehicleEngine;
        float engineGain;
        bool fixedEnginePitch, touchingVehicleWall;

        internal void ApplyMotionProfiles(MotionProfiles profiles)
        {
            motionProfiles = profiles;
            walkingProfile = motionProfiles.For(0);
            SelectVehicleProfile(PersonalVehicleId);
        }

        internal bool CanMountVehicle(int id) =>
            motionProfiles.For(id).Get(MotionField.AirActivation, 1) > 0 ||
            !Jumping && !chatFlight && (support || motor && NativePlayerMotor.IsGrounded(motor, vertical));

        internal bool CanDismountVehicle() =>
            !PersonalVehicleMounted || !vehicleProfile.Wheeled ||
            vehicleMotion.Momentum.sqrMagnitude == 0 && !Jumping && vertical == 0;

        void SelectVehicleProfile(int id)
        {
            vehicleProfile = motionProfiles.For(id);
            int speed = id > 0 ? GameplayUiCatalog.Load().Item(10, id)?.VehicleSpeed ?? 0 : 0;
            PersonalVehicleSpeed = vehicleProfile.Get(MotionField.TopSpeed, speed) / 100f;
        }

        public void SetPersonalVehicle(int id)
        {
            if (!avatar) return;
            int previous = PersonalVehicleId;
            bool applied = avatar.SetPersonalVehicle(id);
            int mounted = PersonalVehicleId;
            SelectVehicleProfile(mounted);
            if (!applied || previous != mounted)
            {
                wallRun = default;
                touchingVehicleWall = false;
                StopSlope();
                vehicleMotion.Reset(mounted > 0 ? Velocity : default, Player.eulerAngles.y, vehicleProfile.Wheeled);
                cameraInput.ResetVehicleFollow();
                ConfigureVehicleEngine(mounted);
                if (applied && (previous == 0) != (mounted == 0))
                    PlayMotionCue(avatar, mounted > 0 ? "vehicles/vehicle_geton" : "vehicles/vehicle_getoff", 1);
            }
        }
        internal float GroundSpeed(float forward, float runBlend = 1) =>
            BuffGroundSpeed(NativePlayerMotor.GroundSpeed(forward, runBlend, WalkSpeed, runSpeed), runBlend);

        Vector3 HorizontalMovement(float side, float forward, float delta, bool grounded = true, float runBlend = 1, bool faceMovement = false)
        {
            if (!PersonalVehicleMounted)
            {
                var heading = Quaternion.Euler(0, MovementYaw, 0) * new Vector3(side, 0, forward).normalized;
                float speed = GroundSpeed(SecretCamera || faceMovement ? 1 : forward, runBlend);
                if (grounded && !Jumping && !chatFlight && heading.sqrMagnitude > 0 && walkingProfile != null &&
                    (walkingProfile.Has(MotionField.WalkUphill) || walkingProfile.Has(MotionField.WalkDownhill)) &&
                    NativePlayerMotor.ProbeGround(motor, motor.stepOffset + motor.skinWidth, out var support))
                    speed *= walkingProfile.OnFootScale(support.normal, heading);
                return heading * speed;
            }
            var floor = Vector3.up;
            bool rough = false;
            if (grounded && !Jumping && Stream.TryVehicleFloor(Player.position, out var contact))
            {
                floor = contact.normal;
                rough = floor != Vector3.up && vehicleProfile.Get(MotionField.Roughness, 0) > 0 &&
                    Stream.UnevenVehicleFloor(contact, Player.forward);
            }
            var movement = vehicleMotion.Drive(side, forward, SecretCamera ? MovementYaw : yaw, BuffVehicleSpeed, grounded, delta,
                floor, Jumping, Buffs.FromEgg(1), NativePlayerMotor.ConfiguredUphillPenalty(Preferences),
                NativePlayerMotor.ConfiguredRollbackAcceleration(Preferences), vehicleProfile, rough, PersonalVehicleSpeed);
            if (vehicleEngine && vehicleEngine.loop)
            {
                vehicleEngine.volume = VehicleEngineGain();
                vehicleEngine.pitch = EnginePitch(movement.magnitude, PersonalVehicleSpeed, fixedEnginePitch);
            }
            return movement;
        }

        bool ResolveVehicleImpact(CollisionFlags flags)
        {
            bool hit = (flags & CollisionFlags.Sides) != 0 && vehicleMotion.ResolveImpact(vehicleProfile);
            if (hit && !touchingVehicleWall)
                PlayMotionCue(avatar, "vehicles/vehicle_jumplnd", Random.Range(.85f, 1.15f));
            touchingVehicleWall = hit;
            if (!hit) return false;
            if (vehicleMotion.Momentum == Vector3.zero) autoRun = false;
            if (vehicleProfile.CollisionReaction == VehicleCollisionReaction.Dismount)
                VehicleDismountRequested?.Invoke();
            return true;
        }
        internal static float EnginePitch(float speed, float baseSpeed, bool fixedPitch)
            => fixedPitch || baseSpeed <= 0 ? 1 : Mathf.Max(1, speed / (baseSpeed * 1.5f) * 2);

        void ConfigureVehicleEngine(int id)
        {
            GameAudio.StopLoop(vehicleEngine);
            if (id <= 0 || !Player) return;
            // GameFrame.LoadVehicle checks the local player's ID before starting the loop.
            var item = GameplayUiCatalog.Load().Item(10, id);
            engineGain = item?.VehicleEquipType == 1 ? .5f : 1;
            string cue = item?.VehicleEngineSound;
            fixedEnginePitch = cue?.StartsWith("Vehicle_TimeSquad", System.StringComparison.OrdinalIgnoreCase) == true;
            if (string.IsNullOrWhiteSpace(cue)) return;
            var clip = ContentAssets.Gameplay.Load<AudioClip>("audio/sfx/vehicles/" + System.IO.Path.GetFileNameWithoutExtension(cue).ToLowerInvariant());
            if (!clip) { Debug.LogWarning("Missing accepted personal vehicle engine audio: " + cue); return; }
            vehicleEngine = GameAudio.PlayLoop(Player.gameObject, vehicleEngine, clip, VehicleEngineGain());
        }
        float VehicleEngineGain() => FrontendController.AudioGain(Preferences, "effects") * engineGain;
        internal void PlayAnimationSound(NativeAvatarPreview rider, string cue)
        {
            if (!rider) return;
            string path = cue switch
            {
                "SFX_Zipline_Final.wav" => "world_events/sfx_zipline_final",
                "Avatar_Flying.wav" => "movement/avatar_flying",
                _ when rider.PersonalVehicleId > 0 => "vehicles/" + System.IO.Path.GetFileNameWithoutExtension(cue).ToLowerInvariant(),
                _ => null
            };
            if (path != null) PlayMotionCue(rider, path, 1);
        }

        internal void PlayRemoteRespawn(NativeAvatarPreview actor, Vector3 destination) =>
            PlayMotionCue(actor, "world_events/resurrectm_warp", 1, destination);

        void PlayMotionCue(NativeAvatarPreview rider, string path, float pitch, Vector3? origin = null)
        {
            if (!ownedRoot || !Player || !rider) return;
            var position = origin ?? rider.transform.position;
            bool local = rider == avatar;
            if (!local && !NativeCombatEffect.InAvatarSoundRange(Player, position)) return;
            float gain = FrontendController.AudioGain(Preferences, "effects");
            if (gain <= 0) return;
            var clip = ContentAssets.Gameplay.Load<AudioClip>("audio/sfx/" + path);
            if (clip) NativeCombatEffect.PlayWorldSound(ownedRoot.transform, clip, position, gain, local, pitch);
        }
#if UNITY_EDITOR || DEBUG
        // Live acceptance drives the production momentum resolver and CharacterController. It
        // bypasses OS focus only; collision, authored scene geometry and network movement remain active.
        internal Vector3 AcceptVehicleMotorStep(float side, float forward, float delta)
        {
            if (!PersonalVehicleMounted || !LocalReady || delta <= 0 || delta > .1f) throw new System.InvalidOperationException("Vehicle motor acceptance is not ready.");
            var horizontal = HorizontalMovement(side, forward, delta, NativePlayerMotor.IsGrounded(motor, vertical)); var before = Player.position;
            var flags = NativePlayerMotor.Step(motor, horizontal, ref vertical, ref jumpAge, delta, false, false);
            if (ResolveVehicleImpact(flags)) horizontal = vehicleMotion.Momentum;
            Velocity = (Player.position - before) / delta;
            if (PersonalVehicleMounted) Player.rotation = Quaternion.Euler(0, vehicleMotion.VisualHeading, 0);
            float travel = vehicleMotion.Travel;
            MoveDirection = WorldCoordinates.Direction(0, travel);
            if (PersonalVehicleMounted) avatar.UpdateVehicleTravel(0, travel, true, false, delta);
            Stream.Anchor = Player.position; Moved?.Invoke(Player.position, Player.eulerAngles.y); UpdateCamera();
            return horizontal;
        }
#endif
    }
}
