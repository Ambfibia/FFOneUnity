using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FFOne.Network;
using FFOne.Tutorial;
using FFOne.World;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    public sealed partial class FrontendController
    {
        async Task<bool> SyncNpcWarpPositionAsync(WorldEntity npc, CancellationToken cancellation)
        {
            await movementTask;
            cancellation.ThrowIfCancellationRequested();
            if (!networkWorld || !networkWorld.Player || networkWorld.Riding || networkWorld.Ziplining || networkWorld.Sliding || !Session.IsWorldLoaded) return false;
            // Recheck after the movement write using the same reach as opening the portal.
            if (!networkWorld.InInteractionRange(npc)) return false;
            var position = networkWorld.Player.position;
            var point = WorldCoordinates.ToServer(position);
            movementPending = lastMovementWasMoving = false;
            lastMovementPosition = movementPosition = position;
            lastMovementAt = Time.unscaledTime;
            await Session.SendMovementAsync(point.x, point.y, point.z,
                WorldCoordinates.ToServerHeading(networkWorld.Player.eulerAngles.y), 0, 0, 0, 0, 0, true, cancellation);
            return true;
        }

        void HandleTravelFrame(ProtocolFrame frame)
        {
            if (!networkWorld || !ProtocolTravel.TryDecode(frame, out var u) || u.Failed) return;
            if (u.Type == ProtocolTravel.WarpOk || u.Type == ProtocolTravel.TripOk && u.Transport == 1)
            {
                _ = FinishWarpAsync(u);
                return;
            }
            if (u.PlayerId != gameplayState.Snapshot.PlayerId) return;
            if (u.Type == ProtocolTravel.Riding || u.Type == ProtocolTravel.PeerRiding)
            {
                bool landing = networkWorld.Riding && u.Ride == 0;
                networkWorld.SetRiding(u.Ride != 0); movementPending = lastMovementWasMoving = false;
                if (landing)
                {
                    lastMovementPosition = movementPosition = networkWorld.Player.position; lastMovementAt = Time.unscaledTime;
                    var p = WorldCoordinates.ToServer(movementPosition); gameplayState.Relocate(networkWorld.MapNumber, p.x, p.y, p.z);
                    gameplayUi.ShowArrivalCaption();
                }
            }
            if (u.Type == ProtocolTravel.FlightMove) networkWorld.FlyTo(u.X, u.Y, u.Z, u.FlightSpeed);
        }
        void TeleportTo(int map, int x, int y, int z)
        {
            // A follow-up position correction belongs to the transition already on screen.
            if (worldTransition) ApplyServerRelocation(map, x, y, z);
            else _ = FinishWarpAsync(new TravelUpdate { Map = map, X = x, Y = y, Z = z });
        }

        async Task PresentWarpDepartureAsync(bool portal, CancellationToken cancellation)
        {
            var layers = UiLayers.For(Root);
            var hud = layers.Host(UiLayer.Hud);
            var notices = layers.Host(UiLayer.Notification);
            var previousHud = hud.style.display;
            var previousNotices = notices.style.display;
            var bars = FFView.InstantiateRoot("ui/views/Retrobution/WorldWarpBars");
            layers.Add(bars, UiLayer.Cinematic);
            GameObject flash = null;
            try
            {
                hud.style.display = notices.style.display = DisplayStyle.None;
                flash = NativeCombatEffect.SpawnWarp(networkWorld.Player, networkWorld.View);
                // S.C.A.M.P.E.R. already played the operator's take and transport cue.
                if (portal) PlayUiSound("dexbot_warp");
                double cut = Time.realtimeSinceStartupAsDouble + TutorialEffectPlayback.WarpDuration - .001;
                while (Time.realtimeSinceStartupAsDouble < cut)
                {
                    await Task.Yield();
                    cancellation.ThrowIfCancellationRequested();
                }
            }
            finally
            {
                if (flash) Destroy(flash);
                bars.RemoveFromHierarchy();
                hud.style.display = previousHud;
                notices.style.display = previousNotices;
            }
        }

        async Task EnterPortalAsync(TravelUpdate destination, FusionClient active, CancellationToken cancellation)
        {
            // Only portals require LOADING_COMPLETE. Clear source actors before reusing their IDs.
            if (networkWorld.LocalNano) networkWorld.LocalNano.Clear();
            if (networkWorld.Replicas) networkWorld.Replicas.ClearWarpSource();
            await movementTask;
            cancellation.ThrowIfCancellationRequested();
            bool instance = WorldTravelCatalog.Load().Warps.Any(w => w.Map != 0 && w.X == destination.X &&
                w.Y == destination.Y && w.Z == destination.Z);
            var entry = await active.CompleteWarpAsync(destination, instance, cancellation);
            cancellation.ThrowIfCancellationRequested();
            if (networkWorld.MapNumber == 0 && entry.MapNumber != 0)
                rosterReturnPosition = WorldCoordinates.ToServer(gameplayState.Snapshot.WorldPosition);
            networkWorld.RelocateMap(entry.MapNumber, entry.X, entry.Y, entry.Z);
            gameplayState.Relocate(entry.MapNumber, entry.X, entry.Y, entry.Z);
            foreach (var packet in entry.BootstrapPackets)
                HandleGameplayEvent(new NetworkEvent(true, packet));
        }

        async Task WaitForDestinationAsync(double visibleSince, CancellationToken cancellation)
        {
            double deadline = Time.realtimeSinceStartupAsDouble + 120;
            while (Time.realtimeSinceStartupAsDouble - visibleSince < 1)
            {
                await Task.Yield();
                cancellation.ThrowIfCancellationRequested();
            }
            // Drain the initial interest packets, including arrivals during the minimum display time.
            // Later unrelated traffic should never extend a transfer.
            long tail = Session.EventTail;
            bool Ready() => Session.EventsRead >= tail && deferredGameplayEvents.Count == 0 &&
                networkWorld.Stream.DestinationReady && (!networkWorld.Shinies || !networkWorld.Shinies.ModelsPending) &&
                !networkWorld.Replicas.ModelsPending && !networkWorld.LocalNano.ModelPending;
            while (true)
            {
                if (!string.IsNullOrEmpty(networkWorld.LastError)) throw new InvalidOperationException(networkWorld.LastError);
                if (Time.realtimeSinceStartupAsDouble > deadline) throw new TimeoutException("Destination scene did not load.");
                if (!Ready())
                {
                    await Task.Yield();
                    cancellation.ThrowIfCancellationRequested();
                    continue;
                }
                await WaitForWorldPresentationAsync(networkWorld.View, cancellation);
                cancellation.ThrowIfCancellationRequested();
                if (Ready()) return;
            }
        }

        async Task FinishWarpAsync(TravelUpdate destination)
        {
            if (worldTransition || worldLifetime == null) return;
            worldTransition = true;
            var operation = worldLifetime;
            var active = Session;
            var cancellation = operation.Token;
            try
            {
                bool portal = destination.Type == ProtocolTravel.WarpOk;
                bool transport = destination.Type == ProtocolTravel.TripOk;
                gameplayUi.Windows.Close();
                SetBusy(true);
                SetStatus("");
                movementPending = lastMovementWasMoving = false;
                networkWorld.MovementEnabled = false;
                if (portal && WorldTravelCatalog.Load().IsFosterDoor(destination.X, destination.Y, destination.Z))
                    PlayUiSound("foster_door");
                else if (portal || transport)
                {
                    if (transport) networkWorld.Replicas.RetainWarpActors(true);
                    networkWorld.BeginWarpDeparture();
                    await PresentWarpDepartureAsync(portal, cancellation);
                    cancellation.ThrowIfCancellationRequested();
                }

                bool future = IsFuture(destination.X, destination.Y, SelectedCharacter);
                var loading = ShowLoadingAsync(future ? FrontendLoadingStage.FutureAssets : FrontendLoadingStage.PastAssets);
                if (!portal && !transport)
                {
                    // Apply position packets in arrival order, before yielding to any later correction.
                    ApplyServerRelocation(destination.Map, destination.X, destination.Y, destination.Z);
                    gameplayState.Relocate(destination.Map, destination.X, destination.Y, destination.Z);
                }
                await loading;
                cancellation.ThrowIfCancellationRequested();
                double visibleSince = Time.realtimeSinceStartupAsDouble;
                if (portal) await EnterPortalAsync(destination, active, cancellation);
                if (transport)
                {
                    // The shard already refreshed interest on TripOk. Preserve those new actors.
                    networkWorld.Replicas.RetainWarpActors(false);
                    int map = networkWorld.MapNumber;
                    ApplyServerRelocation(map, destination.X, destination.Y, destination.Z);
                    gameplayState.Relocate(map, destination.X, destination.Y, destination.Z);
                }
                cancellation.ThrowIfCancellationRequested();
                int currentMap = networkWorld.MapNumber;
                if (audio) await audio.PreloadWorldAsync(networkWorld.Player.position, currentMap != 0, cancellation, currentMap);
                cancellation.ThrowIfCancellationRequested();
                SetLoadingProgress(.5f, 1);
                var point = WorldCoordinates.ToServer(networkWorld.Player.position);
                future = IsFuture(point.x, point.y, SelectedCharacter);
                await ShowLoadingAsync(future ? FrontendLoadingStage.FutureArea : FrontendLoadingStage.PastArea, false);
                cancellation.ThrowIfCancellationRequested();
                ApplyWorldNano(gameplayState.Snapshot);
                await WaitForDestinationAsync(visibleSince, cancellation);
                cancellation.ThrowIfCancellationRequested();
                SetLoadingProgress(1, 1);
                lastMovementPosition = movementPosition = networkWorld.Player.position;
                lastMovementAt = nextMovementAt = Time.unscaledTime;
                if (audio)
                {
                    audio.SetWorldPosition(networkWorld.Player.position, networkWorld.MapNumber != 0, relocated: true, mapNumber: networkWorld.MapNumber);
                    audio.SetMode(RetrobutionAudioController.Mode.World);
                }
                movementPending = lastMovementWasMoving = false;
                networkWorld.MovementEnabled = true;
                SetStatus("");
                worldTransition = false;
                SyncWorldNano(gameplayState.Snapshot);
                // The destination is known during loading, but the caption needs its full lifetime on screen.
                if (portal || transport) gameplayUi.ShowArrivalCaption();
            }
            catch (OperationCanceledException) when (!CurrentWorldOperation(operation)) { }
            catch (Exception e)
            {
                if (CurrentWorldOperation(operation))
                { DisposeWorldFlow(); active.Dispose(); Session = new FusionClient(); SetWorldPresentation(false); ShowLogin(); ShowError(e.Message); }
            }
            finally { if (this && (operation == worldLifetime || worldLifetime == null)) { HideLoading(); SetBusy(false); } }
        }
    }
}
