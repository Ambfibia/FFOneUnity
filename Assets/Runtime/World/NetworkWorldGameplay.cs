using System;
using System.Threading;
using FFOne.Gameplay;
using FFOne.Network;
using FFOne.UI;
using UnityEngine;
using CharacterInfo = FFOne.Network.CharacterInfo;

namespace FFOne.World
{
    public sealed partial class NetworkWorldController
    {
        GameplayUiSession playerSession;
        FusionClient gameplayClient;
        Func<bool> changingMap;
        CancellationToken poseLifetime;
        System.Threading.Tasks.Task poseSend;
        PlayerPose? lastPose;
        float nextPoseAt;

        internal NativeWorldShinies Shinies { get; private set; }
        internal int RadarTargetId => playerSession?.Snapshot.RadarTarget?.Id ?? 0;
        internal GameplayCommands Commands { get; private set; }
        internal PlayerCombat Weapons { get; private set; }
        internal NanoActions Nanos { get; private set; }
        internal MissionProgress Missions { get; private set; }
        internal RevivalActions Revival { get; private set; }

        internal void EnterGameplay(GameplayUiSession session, WorldEntry entry, CharacterInfo character,
            FusionClient client, CancellationToken lifetime, Func<bool> transitioning, Action<string> showError)
        {
            LeaveGameplay();
            playerSession = session;
            gameplayClient = client;
            changingMap = transitioning;
            poseLifetime = lifetime;
            lastPose = null;
            nextPoseAt = 0;
            poseSend = null;
            Commands = new GameplayCommands(lifetime, showError);
            Nanos = new NanoActions(session, this, client, lifetime, Commands);
            // The initial packet batch may grant a revival or start a timed task.
            Missions = new MissionProgress(session, this, client, lifetime, Commands, transitioning);
            Revival = new RevivalActions(client, lifetime);
            session.ContentChanged += Revival.Observe;
            session.GroupRevivalRequested += Revival.GrantGroupRevival;
            try
            {
                session.SetWorld(entry, character);
                Weapons = new PlayerCombat(this, session, entry.UserLevel, client, Commands, lifetime);
                SetBuffState(session.Buffs);
                if (Player)
                {
                    Shinies = NativeWorldShinies.Create(this, session, client, lifetime);
                    if (entry.BootstrapPackets != null)
                        foreach (var frame in entry.BootstrapPackets) Shinies.Receive(frame);
                }
                session.Inventory.Connect(client, lifetime);
                session.Vehicle.Connect(client.SetVehicleAsync, lifetime,
                    () => LocalReady && !changingMap() && !Riding && SliderId == 0, CanMountVehicle, CanDismountVehicle);
                VehicleDismountRequested += OnVehicleImpact;
                session.Vehicle.PresentationChanged += RefreshPersonalVehicle;
                session.ContentChanged += RefreshPlayerEffects;
                RefreshPlayerEffects(session.Snapshot);
            }
            catch
            {
                // Leaving the shard is asynchronous. A rejected entry must stop simulating immediately.
                LeaveGameplay();
                throw;
            }
        }

        internal void ApplyGameplayFrame(ProtocolFrame frame)
        {
            playerSession.ApplyFrame(frame);
            if (Shinies) Shinies.Receive(frame);
        }

        void OnVehicleImpact() => _ = playerSession.Vehicle.DismountOnImpactAsync();

        void RefreshPersonalVehicle() =>
            SetPersonalVehicle(playerSession.Vehicle.VisibleVehicleId(Riding, SliderId));

        void RefreshPlayerEffects(GameplayUiState state)
        {
            SetPlayerDead(state.Hp <= 0);
            RefreshBuffPresentation();
            RefreshPersonalVehicle();
        }

        // Gaze and equipment can change without a movement packet.
        void PublishPose()
        {
            if (!avatar || Time.unscaledTime < nextPoseAt || poseSend is { IsCompleted: false } ||
                changingMap() || !gameplayClient.IsWorldLoaded) return;
            nextPoseAt = Time.unscaledTime + .1f;
            var pose = avatar.CapturePose((byte)Mathf.Clamp(
                Mathf.RoundToInt(SettingsPreferences.NanoScale(Preferences) * 100), 50, 100));
            if (lastPose.HasValue && lastPose.Value.Equals(pose)) return;
            var owner = Commands;
            poseSend = owner.SendBackgroundAsync(async () =>
            {
                await gameplayClient.SendPoseAsync(pose, poseLifetime);
                if (owner == Commands) lastPose = pose;
            });
        }

        // These are the local player's simulation clocks. They continue while
        // menus cover the HUD and before movement resumes after a map change.
        void AdvanceGameplay()
        {
            if (playerSession == null) return;
            Weapons.Advance(Time.realtimeSinceStartup);
            PublishPose();
            playerSession.Inventory.Tick(Time.unscaledTime);
            playerSession.Vehicle.Advance(Time.unscaledTimeAsDouble);
            if (playerSession.Snapshot.Hp == 0)
                Revival.Advance(!changingMap() && gameplayClient.IsWorldLoaded && LocalReady,
                    Time.unscaledDeltaTime, Time.unscaledTimeAsDouble);
            Missions.Advance(!InputBlocked);
        }

        void LeaveGameplay()
        {
            if (playerSession == null) return;
            VehicleDismountRequested -= OnVehicleImpact;
            playerSession.Vehicle.PresentationChanged -= RefreshPersonalVehicle;
            playerSession.ContentChanged -= RefreshPlayerEffects;
            if (Shinies)
            {
                Shinies.gameObject.SetActive(false);
                Destroy(Shinies.gameObject);
                Shinies = null;
            }
            SetBuffState(null);
            playerSession.ContentChanged -= Revival.Observe;
            playerSession.GroupRevivalRequested -= Revival.GrantGroupRevival;
            Missions.Dispose();
            Weapons?.Dispose();
            playerSession.Clear();
            playerSession = null;
            gameplayClient = null;
            changingMap = null;
            Missions = null;
            Revival = null;
            Weapons = null;
            Nanos = null;
            Commands = null;
        }
    }
}
