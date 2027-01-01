using System;
using System.Threading.Tasks;
using FFOne.Gameplay;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        Action afterDismount;
        string vehicleStatus = "";
        public bool VehicleBusy => session.Vehicle.Busy;
        bool VehicleInputAllowed => !disposed && !interactionSuspended && !TravelBusy && !MailBusy &&
            !ServiceActive && !serviceFaulted && !inventoryPending && !TradeWindowActive && prompt == null &&
            trade?.Snapshot.Phase != GameplayTradePhase.OutgoingOffer && trade?.Snapshot.Phase != GameplayTradePhase.IncomingOffer;

        public Task ToggleVehicle(Action onDismounted = null)
        {
            if (Windows.IsOpen || !VehicleInputAllowed || !session.Vehicle.CanToggle) return Task.CompletedTask;
            afterDismount = session.Snapshot.VehicleMounted ? onDismounted : null;
            return session.Vehicle.ToggleAsync();
        }

        void VehicleResolved(VehicleResult result, int code, string message)
        {
            var resume = afterDismount;
            afterDismount = null;
            if (result is VehicleResult.MissingVehicle or VehicleResult.Rejected) playSound?.Invoke("action_failure01");
            vehicleStatus = result switch
            {
                VehicleResult.MissingVehicle => T("ui.vehicle.equip_a_vehicle_in_the_overworld_first"),
                VehicleResult.Rejected => T("ui.vehicle.server_rejected_vehicle_toggle") + code,
                VehicleResult.TimedOut => T("ui.vehicle.no_vehicle_acknowledgement_confirmed_state_retained"),
                _ => message ?? ""
            };
            RefreshVehicle();
            if (message != null) Error?.Invoke(message);
            if (result == VehicleResult.Dismounted && !Windows.IsOpen && VehicleInputAllowed && session.Vehicle.CanUse)
                resume?.Invoke();
        }

        void BindVehicle(GameplayUiState previous, GameplayUiState current)
        {
            if (previous.VehicleMounted != current.VehicleMounted || !current.IsActive || previous.CharacterUid != current.CharacterUid)
                vehicleStatus = "";
            var vehicle = session.Vehicle;
            if (vehicle.Remaining <= 0) Hud.UpdateVehicleCooldown(0);
            else if (previous.VehicleMounted || !previous.IsActive)
                Hud.StartVehicleCooldown(GameplayUiCatalog.Load().Item(10, vehicle.DismountedItemId)?.IconAddress);
        }

        void TickVehicle()
        {
            Hud.UpdateVehicleCooldown(session.Vehicle.Remaining);
            if (afterDismount != null && (interactionSuspended || InputBlocked || !session.Vehicle.WorldReady))
                afterDismount = null;
            RefreshVehicle();
        }

        void RefreshVehicle()
        {
            if (Windows.Current != GameplayWindow.NanoCom || menuVehicle == null) return;
            var vehicle = session.Vehicle;
            bool mounted = session.Snapshot.VehicleMounted;
            menuVehicle.SetEnabled(VehicleInputAllowed && vehicle.CanToggle && (mounted || vehicle.EquippedForMount));
            menuVehicle.tooltip = vehicle.Busy ? T("ui.vehicle.waiting_for_server") :
                vehicleStatus.Length > 0 ? vehicleStatus : T("ui.vehicle.vehicle_toggle") + " (V)";
            string caption = mounted ? T("ui.vehicle.hop_off_vehicle") : T("ui.nanocom.action.vehicle");
            if (menuVehicleCaption.text != caption) menuVehicleCaption.SetCopy(caption);
        }
    }
}
