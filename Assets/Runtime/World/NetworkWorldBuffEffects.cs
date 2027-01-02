using FFOne.Network;
using UnityEngine;
namespace FFOne.World
{
    public sealed partial class NetworkWorldController
    {
        internal System.Func<bool, System.Threading.Tasks.Task> ReportPoisonContact;
        System.Threading.Tasks.Task pendingPoison;
        bool sentPoison;
        bool pendingPoisonValue;
        internal bool PoisonContact { get; private set; }
        float nextPoisonSample;
        float nextPoisonReport;
        NativePlayerMotor.Surface surface;

        void UpdatePoisonContact()
        {
            if (!Player || !Stream || ReportPoisonContact == null) return;
            if (Time.unscaledTime >= nextPoisonSample)
            {
                nextPoisonSample = Time.unscaledTime + .1f;
                // Only local collision needs to be ready. Waiting for scenery
                // at the far end of the camera view can miss an entire strip.
                PoisonContact = MovementEnabled && !playerDead && !PersonalVehicleMounted && !Riding &&
                    !Ziplining && !UsingLauncher && !carrier && Stream.CanMove &&
                    NativePlayerMotor.IsPoisoned(surface, Player.position, Stream);
            }
            if (pendingPoison != null)
            {
                if (!pendingPoison.IsCompleted) return;
                if (pendingPoison.IsCompletedSuccessfully) sentPoison = pendingPoisonValue;
                else if (pendingPoison.IsFaulted) Debug.LogWarning(pendingPoison.Exception.GetBaseException().Message);
                pendingPoison = null;
            }
            if (sentPoison == PoisonContact || Time.unscaledTime < nextPoisonReport) return;
            pendingPoisonValue = PoisonContact;
            pendingPoison = ReportPoisonContact(PoisonContact);
            nextPoisonReport = Time.unscaledTime + 1;
        }

        public BuffState Buffs { get; private set; } = new();
        NativeBuffPresentation playerBuffs;
        public bool BuffMovementBlocked => Buffs.Has(10) || Buffs.Has(11) || Buffs.Has(12);
        public void SetBuffState(BuffState value)
        {
            Buffs = value ?? new BuffState();
            if (!Player) return;
            if (!Player.TryGetComponent(out playerBuffs))
                playerBuffs = Player.gameObject.AddComponent<NativeBuffPresentation>();
            RefreshBuffPresentation();
        }

        public void RefreshBuffPresentation()
        {
            if (playerBuffs) playerBuffs.SetCondition(Buffs.Condition, View);
        }
        public static float ResolveBuffSpeed(float baseSpeed, float positive, float negative, float vehicleSpeed = 0)
            => Mathf.Max(0, Mathf.Max(vehicleSpeed, baseSpeed + positive / 100f) - negative / 100f);
        public float BuffJumpVelocity => PersonalVehicleMounted ? NativePlayerMotor.JumpSpeed : Mathf.Max(0, jumpSpeed + Buffs.Value(3) / 100f);
        internal float BuffGroundSpeed(float baseSpeed, float runBlend = 1) => CurrentBuffSpeed(baseSpeed, runBlend: runBlend);
        float BuffVehicleSpeed => CurrentBuffSpeed(Mathf.Min(NativePlayerMotor.RunSpeed, PersonalVehicleSpeed), PersonalVehicleSpeed);
        float CurrentBuffSpeed(float baseSpeed, float vehicleSpeed = 0, float runBlend = 1)
        {
            if (BuffMovementBlocked) return 0;
            int slow = Buffs.Value(8);
            // Only the running part of stick travel gains speed. Snare still affects both gaits.
            // On a vehicle the egg gives a percentage in PersonalVehicleMotion.
            float bonus = vehicleSpeed > 0 && Buffs.FromEgg(1) ? 0 : Buffs.Value(1) * runBlend;
            float speed = ResolveBuffSpeed(baseSpeed, bonus, slow, vehicleSpeed);
            return slow == 0 && Buffs.Has(8) ? speed * .5f : speed;
        }
#if UNITY_EDITOR || DEBUG
        // Like vehicle acceptance: bypass window focus, retain the actual speed
        // resolver, CharacterController collision and normal movement notification.
        internal Vector3 AcceptBuffMotorStep(float forward, float delta)
        {
            if (!LocalReady || PersonalVehicleMounted || delta <= 0 || delta > .1f) throw new System.InvalidOperationException("Buff motor acceptance is not ready.");
            var horizontal = HorizontalMovement(0, forward, delta, out _); var before = Player.position;
            motor.Move((horizontal + Vector3.down * .1f) * delta);
            Velocity = (Player.position - before) / delta; Stream.Anchor = Player.position;
            Moved?.Invoke(Player.position, yaw); UpdateCamera(); return horizontal;
        }
        internal Vector3 AcceptBuffJumpStep(float delta)
        {
            if (!LocalReady || PersonalVehicleMounted || BuffMovementBlocked || !motor.isGrounded || delta <= 0 || delta > .1f)
                throw new System.InvalidOperationException("Buff jump acceptance is not grounded and ready.");
            var before = Player.position; LaunchJump();
            avatar.PlayLocomotion("jumpstart", true);
            motor.Move(Vector3.up * (vertical * delta));
            Velocity = (Player.position - before) / delta; Stream.Anchor = Player.position;
            Moved?.Invoke(Player.position, yaw); UpdateCamera(); return Player.position - before;
        }
#endif
    }
}
