using System;
using System.Threading;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.Network;
using UnityEngine;
using CharacterInfo = FFOne.Network.CharacterInfo;

namespace FFOne.World
{
    public sealed partial class NetworkEntityView : MonoBehaviour
    {
        NetworkWorldEntities replicas;
        CharacterInfo displayed, requested;
        int requestedVehicle;
        CancellationTokenSource playerLoad;
        internal Task PlayerModelLoad { get; private set; } = Task.CompletedTask;

        int MountedVehicle => Entity.Hp > 0 && (Entity.StateFlags & ProtocolVehicle.MountedFlag) != 0
            ? Entity.Character.Equipment[8].ItemId : 0;

        internal void AttachPlayer(NetworkWorldEntities owner)
        {
            replicas = owner;
            RefreshPlayerModel();
        }

        internal void DetachPlayer()
        {
            // A departing actor may stay active for the remainder of its fade.
            if (!replicas) return;
            replicas = null;
            CancelPlayerLoad();
        }

        void OnDisable()
        {
            if (!replicas) return;
            CancelPlayerLoad();
            if (modelFade != null) StopCoroutine(modelFade);
            modelFade = null;
        }

        void OnEnable()
        {
            if (!replicas) return;
            if (Avatar.IsReady)
            {
                RestorePlayerNano();
                if (modelOpacity < 1) FadeModel(true);
            }
            RefreshPlayerModel();
        }

        void CancelPlayerLoad()
        {
            var old = playerLoad;
            playerLoad = null;
            requested = null;
            LoadingModel = false;
            old?.Cancel();
        }

        internal void RefreshPlayerModel()
        {
            if (!replicas || !isActiveAndEnabled) return;
            int vehicle = MountedVehicle;
            var character = Entity.Character;
            if (playerLoad != null && requestedVehicle == vehicle &&
                NativeAvatarPreview.SameAppearance(requested, character)) return;

            CancelPlayerLoad();
            bool changeBody = !Avatar.IsReady || !NativeAvatarPreview.SameAppearance(displayed, character);
            if (vehicle == 0 && Avatar.PersonalVehicleId != 0)
            {
                Avatar.SetPersonalVehicle(0);
                RestorePlayerPose();
            }
            if (!changeBody && Avatar.PersonalVehicleId == vehicle) return;

            // Session replaces style and equipment on the same CharacterInfo. Never
            // prepare one outfit and then bind a newer one through that mutable object.
            requested = changeBody ? NativeAvatarPreview.Snapshot(character) : displayed;
            requestedVehicle = vehicle;
            playerLoad = new CancellationTokenSource();
            LoadingModel = true;
            PlayerModelLoad = LoadPlayerAsync(playerLoad, requested, vehicle, changeBody);
        }

        async Task LoadPlayerAsync(CancellationTokenSource request, CharacterInfo snapshot, int vehicle, bool changeBody)
        {
            var owner = replicas;
            var token = request.Token;
            NativeAvatarPreview.OutfitChange outfit = null;
            ContentAssets.Scope mount = null;
            bool Current() => !token.IsCancellationRequested && this && owner && isActiveAndEnabled &&
                owner.FindActor(WorldEntityKind.Player, Entity.Id) == this;
            try
            {
                // Even cache hits must leave the receive loop before resolving item tables.
                if (Application.isPlaying) await Awaitable.NextFrameAsync(token);
                while (Current() && !owner.CanPreparePlayer) await Awaitable.NextFrameAsync(token);
                if (!Current()) return;
                if (changeBody) outfit = new NativeAvatarPreview.OutfitChange(Avatar, snapshot);
                if (vehicle != 0 && vehicle != Avatar.PersonalVehicleId) mount = new ContentAssets.Scope();
                string mountError = await owner.PreparePlayerAsync(vehicle, outfit, mount, token);
                while (Current() && (!owner.CanBindModel || owner.PlayerPresentationPaused))
                    await Awaitable.NextFrameAsync(token);
                if (!Current()) return;
                double started = Time.realtimeSinceStartupAsDouble;
                try { PublishPlayer(snapshot, mountError == null ? vehicle : 0, outfit, ref mount); }
                finally { owner.RecordModelWork(started); }
                if (mountError != null) owner.ContentFailure($"Player {Entity.Id}, vehicle {vehicle}: {mountError}");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error)
            {
                if (Current()) owner.ContentFailure($"Player {Entity.Id}: {error.Message}");
            }
            finally
            {
                // Published dependencies belong to the avatar through its final fade.
                // Stale, failed and cancelled preparations retain no references.
                outfit?.Dispose();
                mount?.Dispose();
                if (playerLoad == request)
                {
                    playerLoad = null;
                    requested = null;
                    LoadingModel = false;
                }
                request.Dispose();
            }
        }

        void PublishPlayer(CharacterInfo snapshot, int vehicle, NativeAvatarPreview.OutfitChange outfit, ref ContentAssets.Scope mount)
        {
            bool first = !Avatar.IsReady;
            bool newRig = first || displayed == null || displayed.Style.Gender != snapshot.Style.Gender;
            if (outfit != null)
            {
                Avatar.Apply(outfit, false);
                if (!Avatar.IsReady || Avatar.LastError != null)
                    throw new InvalidOperationException(Avatar.LastError ?? "No avatar renderers.");
                displayed = snapshot;
            }
            bool mountChanged = Avatar.PersonalVehicleId != vehicle;
            if (mountChanged && !Avatar.SetPersonalVehicle(vehicle, ref mount)) replicas.ContentFailure($"Player {Entity.Id}: {Avatar.LastError}");
            // Reusing a skeleton for a shirt change must not restart a jump or emote.
            Avatar.SetWeaponHolstered(Entity.Pose.Holstered);
            if (newRig || mountChanged) RestorePlayerPose();
            if (Entity.Hidden)
                foreach (var renderer in GetComponentsInChildren<Renderer>(true)) renderer.enabled = false;
            if (first || modelFade != null) FadeModel(true);
            if (first) RestorePlayerNano();
        }

        void RestorePlayerPose()
        {
            LastClip = null;
            if (Entity.Hp <= 0)
            {
                Animate("death");
                return;
            }
            Avatar.SetSkywayPresentation(Entity.RideState != 0);
            Avatar.SetComputerPresentation(WantsComputer, replicas.PlayerCamera);
            PresentPlayerMovement();
        }

        void RestorePlayerNano()
        {
            Nano.SetSummonedScale(Entity.Pose.NanoPercent * .01f);
            Nano.SetWeapon(Entity.Character.Equipment[0].ItemId);
            if (!Entity.Hidden) Nano.SetNano(Entity.NanoId, Entity.NanoStamina, style: Entity.NanoStyleOverride);
        }
    }

    public sealed partial class NetworkWorldEntities
    {
        // A single appearance fans out into several model and texture requests.
        const int ConcurrentPlayerLoads = 4;
        int playerReads;
        internal Camera PlayerCamera => world ? world.View : null;
        internal bool PlayerPresentationPaused => !isActiveAndEnabled || world && world.PhotoMode;
        internal bool CanPreparePlayer => !PlayerPresentationPaused && playerReads < ConcurrentPlayerLoads && ModelBudgetAvailable;

        internal async Task<string> PreparePlayerAsync(int vehicle, NativeAvatarPreview.OutfitChange change,
            ContentAssets.Scope mountAssets, CancellationToken token)
        {
            playerReads++;
            try
            {
                double started = Time.realtimeSinceStartupAsDouble;
                var outfit = change?.PreloadAsync(token) ?? Task.CompletedTask;
                var mount = mountAssets == null ? Task.CompletedTask : NativeAvatarPreview.PreloadVehicleAsync(vehicle, token, mountAssets);
                RecordModelWork(started);
                try { await Task.WhenAll(outfit, mount); }
                catch (Exception error) when (outfit.IsCompletedSuccessfully && mount.IsFaulted)
                {
                    // A missing mount must not hide a valid player or prevent later dismounts.
                    return error.Message;
                }
                return null;
            }
            finally { playerReads--; }
        }
    }
}
