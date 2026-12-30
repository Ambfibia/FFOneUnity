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
        readonly PersonalVehicleMotion vehicleMotion = new();
        Vector3 vehicleFloor = Vector3.up;
        AudioSource vehicleEngine;
        float engineGain;
        bool fixedEnginePitch;
        public void SetPersonalVehicle(int id)
        {
            if (!avatar) return;
            int previous = PersonalVehicleId;
            bool applied = avatar.SetPersonalVehicle(id);
            int mounted = PersonalVehicleId;
            PersonalVehicleSpeed = mounted > 0 ? (GameplayUiCatalog.Load().Item(10, mounted)?.VehicleSpeed ?? 0) / 100f : 0;
            if (!applied || previous != mounted)
            {
                StopSlope();
                cameraInput.StopFollowing();
                vehicleMotion.Reset(mounted > 0 ? Velocity : default);
                ConfigureVehicleEngine(mounted);
                if (applied && (previous == 0) != (mounted == 0))
                    PlayMotionCue(avatar, mounted > 0 ? "vehicles/vehicle_geton" : "vehicles/vehicle_getoff", 1);
            }
        }
        float GroundSpeed(float forward, float runBlend = 1) =>
            BuffGroundSpeed(NativePlayerMotor.GroundSpeed(forward, runBlend, NativePlayerMotor.ConfiguredWalkSpeed(Preferences)) *
                runSpeed / NativePlayerMotor.RunSpeed);

        Vector3 HorizontalMovement(float side, float forward, float delta, bool grounded = true, float runBlend = 1, bool faceMovement = false)
        {
            if (!PersonalVehicleMounted)
            {
                return Quaternion.Euler(0, MovementYaw, 0) * new Vector3(side, 0, forward).normalized *
                    GroundSpeed(faceMovement ? 1 : forward, runBlend);
            }
            vehicleFloor = grounded && !Jumping ? Stream.VehicleGroundNormal(Player.position) : Vector3.up;
            var movement = vehicleMotion.Step(side, forward, MovementYaw, BuffVehicleSpeed, grounded, delta,
                vehicleFloor, Jumping, Buffs.FromEgg(1), NativePlayerMotor.ConfiguredUphillPenalty(Preferences),
                NativePlayerMotor.ConfiguredRollbackAcceleration(Preferences));
            if ((side != 0 || forward != 0) && movement.sqrMagnitude > .001f)
                foreach (var hit in worldHits.Ray(new Ray(Player.position + Vector3.up, movement.normalized), .5f, QueryTriggerInteraction.Ignore))
                {
                    if (hit.collider.transform.IsChildOf(Player)) continue;
                    movement = vehicleMotion.Bounce();
                    // SoundUtil.PlaySoundAtPoint takes volume 1 and pitchOffset .15.
                    PlayMotionCue(avatar, "vehicles/vehicle_jumplnd", Random.Range(.85f, 1.15f));
                    break;
                }
            if (vehicleEngine)
            {
                vehicleEngine.volume = VehicleEngineGain();
                vehicleEngine.pitch = EnginePitch(movement.magnitude, PersonalVehicleSpeed, fixedEnginePitch);
            }
            return movement;
        }
        internal static float EnginePitch(float speed, float baseSpeed, bool fixedPitch)
            => fixedPitch || baseSpeed <= 0 ? 1 : Mathf.Max(1, speed / (baseSpeed * 1.5f) * 2);

        void ConfigureVehicleEngine(int id)
        {
            if (vehicleEngine) { vehicleEngine.Stop(); Destroy(vehicleEngine); vehicleEngine = null; }
            if (id <= 0 || !Player) return;
            // GameFrame.LoadVehicle checks the local player's ID before starting the loop.
            var item = GameplayUiCatalog.Load().Item(10, id);
            engineGain = item?.VehicleEquipType == 1 ? .5f : 1;
            string cue = item?.VehicleEngineSound;
            fixedEnginePitch = cue?.StartsWith("Vehicle_TimeSquad", System.StringComparison.OrdinalIgnoreCase) == true;
            if (string.IsNullOrWhiteSpace(cue)) return;
            var clip = ContentAssets.Load<AudioClip>("audio/sfx/vehicles/" + System.IO.Path.GetFileNameWithoutExtension(cue).ToLowerInvariant());
            if (!clip) { Debug.LogWarning("Missing accepted personal vehicle engine audio: " + cue); return; }
            vehicleEngine = GameAudio.AddSource(Player.gameObject);
            vehicleEngine.clip = clip; vehicleEngine.loop = true; vehicleEngine.spatialBlend = 0;
            vehicleEngine.volume = VehicleEngineGain(); vehicleEngine.Play();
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
            var clip = ContentAssets.Load<AudioClip>("audio/sfx/" + path);
            if (clip) NativeCombatEffect.PlayWorldSound(ownedRoot.transform, "Motion sound " + path,
                clip, position, gain, local, pitch);
        }
#if UNITY_EDITOR || DEBUG
        // Live acceptance drives the production momentum resolver and CharacterController. It
        // bypasses OS focus only; collision, authored scene geometry and network movement remain active.
        internal Vector3 AcceptVehicleMotorStep(float side, float forward, float delta)
        {
            if (!PersonalVehicleMounted || !IsReady || delta <= 0 || delta > .1f) throw new System.InvalidOperationException("Vehicle motor acceptance is not ready.");
            var horizontal = HorizontalMovement(side, forward, delta, NativePlayerMotor.IsGrounded(motor, vertical)); var before = Player.position;
            motor.Move((horizontal + Vector3.down * .1f) * delta);
            Velocity = (Player.position - before) / delta; MoveDirection = WorldCoordinates.Direction(side, forward);
            avatar.UpdateVehicleTravel(side, forward, true, false, delta);
            Stream.Anchor = Player.position; Moved?.Invoke(Player.position, yaw); UpdateCamera();
            return horizontal;
        }
#endif
    }
}
