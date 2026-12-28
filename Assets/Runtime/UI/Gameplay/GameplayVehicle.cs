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
        float vehicleDeadline;
        string vehicleStatus = "";
        public bool VehicleBusy => vehiclePending != 0;
        public void ConfigureVehicle(Func<bool, CancellationToken, Task> send, CancellationToken token, Func<bool> worldGate)
        {
            sendVehicle = send; vehicleToken = token; vehicleWorldGate = worldGate;
            RefreshVehicle();
        }
        bool VehicleAvailable => !Windows.IsOpen && CanToggleVehicle;
        bool CanToggleVehicle => sendVehicle != null && !disposed && !interactionSuspended && !VehicleBusy && !TravelBusy && !MailBusy &&
            !ServiceActive && !serviceFaulted && !inventoryPending && !TradeWindowActive && prompt == null &&
            trade?.Snapshot.Phase != GameplayTradePhase.OutgoingOffer && trade?.Snapshot.Phase != GameplayTradePhase.IncomingOffer &&
            session.Snapshot.Hp > 0 && vehicleWorldGate?.Invoke() == true;
        public async Task ToggleVehicle(Action onDismounted = null)
        {
            if (!VehicleAvailable) return;
            var state = session.Snapshot; bool mounted = !state.VehicleMounted;
            var item = state.Equipment[ProtocolVehicle.EquipmentSlot];
            if (mounted && (state.MapNumber != 0 || state.IsTutorial || item.IsEmpty || item.ItemType != 10))
            {
                playSound?.Invoke("action_failure01");
                vehicleStatus = T("Equip a vehicle in the overworld first.", "Сначала наденьте транспорт в открытом мире.");
                RefreshVehicle();
                return;
            }
            vehiclePending = mounted ? ProtocolVehicle.OnSuccess : ProtocolVehicle.OffSuccess;
            afterDismount = mounted ? null : onDismounted;
            vehicleDeadline = Time.unscaledTime + 3; vehicleStatus = T("Waiting for server…", "Ожидание сервера…"); RefreshVehicle();
            try { await sendVehicle(mounted, vehicleToken); }
            catch (Exception e) { if (!disposed) { ClearVehicleRequest(); vehicleStatus = e.Message; RefreshVehicle(); Error?.Invoke(e.Message); } }
        }
        void ClearVehicleRequest()
        {
            vehiclePending = 0;
            afterDismount = null;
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
            vehicleStatus = v.Failed ? T("Server rejected vehicle toggle: ", "Сервер отклонил транспорт: ") + v.Error : "";
            RefreshVehicle();
            if (resume != null && !vehicleToken.IsCancellationRequested && VehicleAvailable) resume();
        }
        void TickVehicle()
        {
            if (afterDismount != null && (interactionSuspended || InputBlocked || vehicleWorldGate?.Invoke() != true)) afterDismount = null;
            if (vehiclePending != 0 && Time.unscaledTime >= vehicleDeadline)
            { ClearVehicleRequest(); vehicleStatus = T("No vehicle acknowledgement; confirmed state retained.", "Нет подтверждения транспорта; сохранено подтверждённое состояние."); }
            RefreshVehicle();
        }
        void RefreshVehicle()
        {
            if (Windows.Current != GameplayWindow.NanoCom || menuVehicle == null) return;
            var state = session.Snapshot;
            var item = state.Equipment.Count > ProtocolVehicle.EquipmentSlot ? state.Equipment[ProtocolVehicle.EquipmentSlot] : default;
            bool equipped = state.VehicleMounted || state.MapNumber == 0 && !item.IsEmpty && item.ItemType == 10;
            menuVehicle.SetEnabled(CanToggleVehicle && equipped);
            menuVehicle.tooltip = vehicleStatus.Length > 0 ? vehicleStatus : T("Vehicle toggle", "Транспорт") + " (V)";
            menuVehicleCaption.text = state.VehicleMounted ? T("HOP OFF VEHICLE", "СЛЕЗТЬ") : T("HOP ON VEHICLE", "НА ТРАНСПОРТ");
        }
        void DisposeVehicle() { sendVehicle = null; vehicleWorldGate = null; ClearVehicleRequest(); }
    }
    public sealed partial class FrontendController
    {
        void RefreshPersonalVehicle()
        {
            if (!networkWorld || gameplayState == null) return;
            var state = gameplayState.Snapshot;
            int id = state.VehicleMounted && state.MapNumber == 0 && state.Hp > 0 && !networkWorld.Riding && networkWorld.SliderId == 0
                ? state.Equipment[ProtocolVehicle.EquipmentSlot].ItemId : 0;
            networkWorld.SetPersonalVehicle(id);
        }
    }
}
