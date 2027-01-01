using System;
using System.Threading;
using System.Threading.Tasks;
using FFOne.Network;
using FFOne.UI;
using UnityEngine;

namespace FFOne.Gameplay
{
    internal enum VehicleResult { Mounted, Dismounted, Rejected, TimedOut, ConfirmedLate, SendFailed, MissingVehicle }

    internal sealed class VehicleActions
    {
        internal const float Cooldown = 5;
        const double ReplyTimeout = 3;

        readonly GameplayUiSession session;
        Func<bool, CancellationToken, Task> send;
        Func<bool> worldReady, canDismount;
        Func<int, bool> canMount;
        CancellationToken cancellation;
        bool? requestedMount;
        int requestVersion;
        double deadline, readyAt;

        internal VehicleActions(GameplayUiSession session) => this.session = session;

        internal event Action<VehicleResult, int, string> Resolved;
        internal event Action PresentationChanged;
        internal bool Busy => requestedMount.HasValue;
        internal bool DismountingOnImpact { get; private set; }
        internal int DismountedItemId { get; private set; }
        internal float Remaining => Mathf.Max(0, (float)(readyAt - Time.unscaledTimeAsDouble));
        internal bool WorldReady => send != null && !cancellation.IsCancellationRequested && worldReady();
        internal bool CanUse => !Busy && session.Snapshot.Hp > 0 && WorldReady;
        internal bool CanDismount => canDismount == null || canDismount();
        internal bool CanToggle => CanUse && (session.Snapshot.VehicleMounted
            ? CanDismount : Remaining == 0 && (canMount == null || canMount(Equipped(session.Snapshot).ItemId)));

        static GameplayItemState Equipped(GameplayUiState state) =>
            state.Equipment.Count > ProtocolVehicle.EquipmentSlot ? state.Equipment[ProtocolVehicle.EquipmentSlot] : default;

        internal bool EquippedForMount
        {
            get
            {
                var state = session.Snapshot;
                var item = Equipped(state);
                return state.MapNumber == 0 && !state.IsTutorial && !item.IsEmpty && item.ItemType == 10;
            }
        }

        internal int VisibleVehicleId(bool riding, int sliderId)
        {
            var state = session.Snapshot;
            return state.VehicleMounted && !DismountingOnImpact && state.MapNumber == 0 && state.Hp > 0 && !riding && sliderId == 0
                ? Equipped(state).ItemId : 0;
        }

        internal void Connect(Func<bool, CancellationToken, Task> sender, CancellationToken token,
            Func<bool> ready, Func<int, bool> mount = null, Func<bool> dismount = null)
        {
            send = sender;
            cancellation = token;
            worldReady = ready;
            canMount = mount;
            canDismount = dismount;
        }

        internal void Reset()
        {
            send = null;
            cancellation = default;
            worldReady = null;
            canMount = null;
            canDismount = null;
            requestedMount = null;
            DismountingOnImpact = false;
            readyAt = 0;
            DismountedItemId = 0;
        }

        // Expiry and warps can dismount the player without a toggle reply.
        // Only a transition of the authoritative state starts the cooldown.
        internal void Observe(GameplayUiState previous, GameplayUiState current)
        {
            if (current.VehicleMounted || !current.IsActive || previous.CharacterUid != current.CharacterUid ||
                previous.PlayerId != current.PlayerId)
            {
                readyAt = 0;
                DismountedItemId = 0;
                return;
            }
            DismountedItemId = Equipped(previous).ItemId;
            readyAt = Time.unscaledTimeAsDouble + Cooldown;
        }

        internal Task ToggleAsync()
        {
            if (!CanToggle) return Task.CompletedTask;
            if (session.Snapshot.VehicleMounted) return RequestAsync(false);
            if (EquippedForMount) return RequestAsync(true);
            Resolved?.Invoke(VehicleResult.MissingVehicle, 0, null);
            return Task.CompletedTask;
        }

        internal Task DismountOnImpactAsync()
        {
            // Coasting with a menu open may request OFF, never a new mount.
            if (!session.Snapshot.VehicleMounted || !WorldReady || requestedMount == true || DismountingOnImpact)
                return Task.CompletedTask;
            DismountingOnImpact = true;
            PresentationChanged?.Invoke();
            return Busy ? Task.CompletedTask : RequestAsync(false);
        }

        async Task RequestAsync(bool mount)
        {
            requestedMount = mount;
            int version = ++requestVersion;
            deadline = Time.unscaledTimeAsDouble + ReplyTimeout;
            try { await send(mount, cancellation); }
            catch (Exception failure)
            {
                if (version != requestVersion || !Busy) return;
                Finish(VehicleResult.SendFailed, message: cancellation.IsCancellationRequested ? null : failure.Message);
            }
        }

        internal void Advance(double now)
        {
            if (Busy && now >= deadline) Finish(VehicleResult.TimedOut);
        }

        internal void Receive(VehicleUpdate reply)
        {
            // Either our own broadcast or a direct reply can arrive first.
            if (!Busy) return;
            bool matches = reply.Type == ProtocolVehicle.StateChanged
                ? requestedMount == reply.Mounted
                : reply.Type == ProtocolVehicle.OffSuccess ||
                    (requestedMount.Value ? reply.Type is ProtocolVehicle.OnSuccess or ProtocolVehicle.OnFailure
                        : reply.Type == ProtocolVehicle.OffFailure);
            if (!matches) return;
            if (reply.Failed) Finish(VehicleResult.Rejected, reply.Error);
            // Dispatch runs before the frame timeout. Accept a late server state
            // without resuming an old conversation or displaying a missing reply.
            else if (Time.unscaledTimeAsDouble >= deadline) Finish(VehicleResult.ConfirmedLate);
            else Finish(reply.Mounted ? VehicleResult.Mounted : VehicleResult.Dismounted);
        }

        void Finish(VehicleResult result, int error = 0, string message = null)
        {
            requestedMount = null;
            DismountingOnImpact = false;
            // A conversation resumed by the HUD must observe the reconciled world.
            PresentationChanged?.Invoke();
            Resolved?.Invoke(result, error, message);
        }
    }
}
