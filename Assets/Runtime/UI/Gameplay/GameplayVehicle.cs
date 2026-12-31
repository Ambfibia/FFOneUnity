using System;
using System.Threading;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.Network;
using FFOne.World;
using UnityEngine;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        Func<bool, CancellationToken, Task> sendVehicle;
        CancellationToken vehicleToken;
        Func<bool> vehicleWorldGate;
        uint vehiclePending;
        Action afterDismount;
        Action reconcileImpact;
        internal bool DismountingOnImpact => reconcileImpact != null;
        float vehicleDeadline;
        internal const float VehicleCooldown = 5;
        double vehicleReadyAt;
        internal float VehicleRemaining => Mathf.Max(0, (float)(vehicleReadyAt - Time.unscaledTimeAsDouble));
        string vehicleStatus = "";
        public bool VehicleBusy => vehiclePending != 0;
        public void ConfigureVehicle(Func<bool, CancellationToken, Task> send, CancellationToken token, Func<bool> worldGate)
        {
            sendVehicle = send; vehicleToken = token; vehicleWorldGate = worldGate;
            RefreshVehicle();
        }
        bool CanToggleVehicle => CanUseVehicle && (session.Snapshot.VehicleMounted || VehicleRemaining == 0);
        bool CanUseVehicle => sendVehicle != null && !disposed && !interactionSuspended && !VehicleBusy && !TravelBusy && !MailBusy &&
            !ServiceActive && !serviceFaulted && !inventoryPending && !TradeWindowActive && prompt == null &&
            trade?.Snapshot.Phase != GameplayTradePhase.OutgoingOffer && trade?.Snapshot.Phase != GameplayTradePhase.IncomingOffer &&
            session.Snapshot.Hp > 0 && vehicleWorldGate?.Invoke() == true;
        public async Task ToggleVehicle(Action onDismounted = null)
        {
            if (Windows.IsOpen || !CanToggleVehicle) return;
            var state = session.Snapshot; bool mounted = !state.VehicleMounted;
            var item = state.Equipment[ProtocolVehicle.EquipmentSlot];
            if (mounted && (state.MapNumber != 0 || state.IsTutorial || item.IsEmpty || item.ItemType != 10))
            {
                playSound?.Invoke("action_failure01");
                vehicleStatus = T("ui.vehicle.equip_a_vehicle_in_the_overworld_first");
                RefreshVehicle();
                return;
            }
            await RequestVehicle(mounted, onDismounted);
        }

        internal Task DismountOnImpact(Action refresh)
        {
            // A collision during coasting can happen with a menu open. It can only
            // request OFF, and must never turn a stale collision into a new mount.
            if (disposed || sendVehicle == null || vehicleToken.IsCancellationRequested ||
                !session.Snapshot.VehicleMounted || vehicleWorldGate?.Invoke() != true)
                return Task.CompletedTask;
            if (VehicleBusy && vehiclePending != ProtocolVehicle.OffSuccess) return Task.CompletedTask;
            reconcileImpact = refresh;
            refresh();
            return VehicleBusy ? Task.CompletedTask : RequestVehicle(false, null);
        }

        async Task RequestVehicle(bool mounted, Action onDismounted)
        {
            vehiclePending = mounted ? ProtocolVehicle.OnSuccess : ProtocolVehicle.OffSuccess;
            afterDismount = mounted ? null : onDismounted;
            vehicleDeadline = Time.unscaledTime + 3; vehicleStatus = T("ui.vehicle.waiting_for_server"); RefreshVehicle();
            try { await sendVehicle(mounted, vehicleToken); }
            catch (Exception e) { if (!disposed) { ClearVehicleRequest(); vehicleStatus = e.Message; RefreshVehicle(); Error?.Invoke(e.Message); } }
        }
        void ClearVehicleRequest()
        {
            vehiclePending = 0;
            afterDismount = null;
            var refresh = reconcileImpact;
            reconcileImpact = null;
            refresh?.Invoke();
        }
        public void ReceiveVehicle(ProtocolFrame frame)
        {
            if (!ProtocolVehicle.TryDecode(frame, out var v)) { if (frame.PacketType == ProtocolVehicle.ExpiredItems) RefreshVehicle(); return; }
            bool broadcast = v.Type == ProtocolVehicle.StateChanged;
            if (broadcast && v.PlayerId != session.Snapshot.PlayerId) return;
            // Either the direct reply or our own state broadcast can arrive first.
            bool complete = broadcast ? vehiclePending == (v.Mounted ? ProtocolVehicle.OnSuccess : ProtocolVehicle.OffSuccess)
                : VehicleBusy && (v.Type == vehiclePending || v.Type == vehiclePending + 1 || v.Type == ProtocolVehicle.OffSuccess);
            Action resume = null;
            if (complete)
            {
                if (v.Failed) playSound?.Invoke("action_failure01");
                else if (!v.Mounted && !session.Snapshot.VehicleMounted && Time.unscaledTime < vehicleDeadline)
                    resume = afterDismount;
                ClearVehicleRequest();
            }
            vehicleStatus = v.Failed ? T("ui.vehicle.server_rejected_vehicle_toggle") + v.Error : "";
            RefreshVehicle();
            if (resume != null && !vehicleToken.IsCancellationRequested && !Windows.IsOpen && CanUseVehicle) resume();
        }
        void BindVehicle(GameplayUiState previous, GameplayUiState current)
        {
            if (!current.IsActive || previous.PlayerId != current.PlayerId || previous.CharacterUid != current.CharacterUid ||
                current.VehicleMounted)
            {
                vehicleReadyAt = 0;
                Hud.UpdateVehicleCooldown(0);
                return;
            }
            // A reply, a state broadcast, expiry or a warp can confirm the same dismount.
            if (!previous.VehicleMounted) return;
            vehicleReadyAt = Time.unscaledTimeAsDouble + VehicleCooldown;
            var equipment = previous.Equipment;
            int id = equipment.Count > ProtocolVehicle.EquipmentSlot ? equipment[ProtocolVehicle.EquipmentSlot].ItemId : 0;
            Hud.StartVehicleCooldown(GameplayUiCatalog.Load().Item(10, id)?.IconAddress);
        }
        void TickVehicle()
        {
            Hud.UpdateVehicleCooldown(VehicleRemaining);
            if (afterDismount != null && (interactionSuspended || InputBlocked || vehicleWorldGate?.Invoke() != true)) afterDismount = null;
            if (vehiclePending != 0 && Time.unscaledTime >= vehicleDeadline)
            { ClearVehicleRequest(); vehicleStatus = T("ui.vehicle.no_vehicle_acknowledgement_confirmed_state_retained"); }
            RefreshVehicle();
        }
        void RefreshVehicle()
        {
            if (Windows.Current != GameplayWindow.NanoCom || menuVehicle == null) return;
            var state = session.Snapshot;
            var item = state.Equipment.Count > ProtocolVehicle.EquipmentSlot ? state.Equipment[ProtocolVehicle.EquipmentSlot] : default;
            bool equipped = state.VehicleMounted || state.MapNumber == 0 && !item.IsEmpty && item.ItemType == 10;
            menuVehicle.SetEnabled(CanToggleVehicle && equipped);
            menuVehicle.tooltip = vehicleStatus.Length > 0 ? vehicleStatus : T("ui.vehicle.vehicle_toggle") + " (V)";
            string caption = state.VehicleMounted ? T("ui.vehicle.hop_off_vehicle") : T("ui.nanocom.action.vehicle");
            if (menuVehicleCaption.text != caption) menuVehicleCaption.SetCopy(caption);
        }
        void DisposeVehicle() { sendVehicle = null; vehicleWorldGate = null; reconcileImpact = null; ClearVehicleRequest(); }
    }
    public sealed partial class FrontendController
    {
        void OnVehicleImpact()
        {
            if (gameplayUi != null) _ = gameplayUi.DismountOnImpact(RefreshPersonalVehicle);
        }

        void RefreshPersonalVehicle()
        {
            if (!networkWorld || gameplayState == null) return;
            var state = gameplayState.Snapshot;
            int id = state.VehicleMounted && gameplayUi?.DismountingOnImpact != true &&
                state.MapNumber == 0 && state.Hp > 0 && !networkWorld.Riding && networkWorld.SliderId == 0
                ? state.Equipment[ProtocolVehicle.EquipmentSlot].ItemId : 0;
            networkWorld.SetPersonalVehicle(id);
        }
    }
}
