using FFOne.Network;

namespace FFOne.World
{
    // Both sides of combat affect the stance and the shard's regeneration gate.
    // Only incoming damage renews the HUD warning.
    internal sealed class WorldCombatState
    {
        float lastActivity = float.NegativeInfinity;
        float lastDamage = float.NegativeInfinity;
        bool reported;
        bool sending;
        float retryAt;

        internal bool Active { get; private set; }
        internal bool InDanger(float now) => Active && WithinTimeout(lastDamage, now);

        // F1 changes target selection locally and never extends the regeneration timeout.
        internal bool IgnorePlayers { get; private set; }
        int lastToggleFrame = -1;

        internal void ToggleTargeting(int frame)
        {
            if (lastToggleFrame == frame) return;
            lastToggleFrame = frame;
            IgnorePlayers = !IgnorePlayers;
        }

        internal static bool WithinTimeout(float last, float now) =>
            float.IsFinite(last) && float.IsFinite(now) && now >= last && now - last <= 5f;

        internal void Observe(CombatUpdate combat, int player, float now)
        {
            foreach (var hit in combat.Hits)
            {
                if (hit.Kind != WorldEntityKind.Player || hit.Id != player) continue;
                Record(now, damaged: hit.Damage > 0);
                return;
            }
            if (combat.WeaponBattery.HasValue || combat.AttackerKind == WorldEntityKind.Player && combat.AttackerId == player)
                Record(now);
        }

        internal void Record(float now, bool damaged = false)
        {
            lastActivity = now;
            if (damaged) lastDamage = now;
            Active = true;
        }

        internal void Advance(float now, bool dead)
        {
            if (dead || !WithinTimeout(lastActivity, now))
            {
                Active = false;
                lastDamage = float.NegativeInfinity;
            }
        }

        internal bool TryBeginSend(float now, out bool active)
        {
            active = Active;
            if (sending || active == reported || now < retryAt) return false;
            sending = true;
            return true;
        }

        internal void FinishSend(bool sentState, bool success, float now)
        {
            // Activity can change while another gameplay operation owns the socket.
            sending = false;
            if (success) reported = sentState;
            retryAt = success ? 0 : now + 1;
        }
    }
}
