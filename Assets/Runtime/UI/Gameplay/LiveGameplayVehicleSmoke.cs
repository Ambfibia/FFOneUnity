#if UNITY_EDITOR || DEBUG
using System.Linq;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.Network;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    public sealed partial class LiveGameplayPlayerSmoke
    {
        static bool InPose(NativeAvatarPreview avatar, string motion)
        {
            var animator = avatar.PlayerAnimation.Animator;
            return !animator.IsInTransition(0) && animator.GetCurrentAnimatorStateInfo(0).shortNameHash == Animator.StringToHash(motion);
        }

        void CaptureComputer(NativeAvatarPreview actor, string name)
        {
            var camera = new GameObject("Computer acceptance camera").AddComponent<Camera>();
            try
            {
                camera.enabled = false;
                camera.fieldOfView = 43;
                camera.nearClipPlane = .05f;
                camera.transform.position = actor.transform.TransformPoint(2.9f, 1.55f, 1.7f);
                camera.transform.LookAt(actor.transform.TransformPoint(0, 1.04f, .35f));
                var request = new UniversalRenderPipeline.SingleCameraRequest { destination = worldTexture };
                RenderPipeline.SubmitRenderRequest(camera, request);
                Capture(worldTexture, name);
            }
            finally { Destroy(camera.gameObject); }
        }

        async Task ComputerMenu(NativeAvatarPreview avatar, int effect, string prefix)
        {
            var windows = frontend.LiveUi.Windows;
            peerFrames.Clear();
            bool Seen(bool open) => peerFrames.Any(f => f.PacketType == ProtocolWorld.SpecialStateChanged &&
                f.Payload[4] == ProtocolWorld.FullUiFlag && ProtocolWorld.ReadSpecialState(f.Payload).Id == frontend.Session.World.PlayerId &&
                ProtocolWorld.ReadSpecialState(f.Payload).FullUi == open);
            Check(windows.Open(GameplayWindow.Inventory), "open inventory in " + prefix + "pose");
            await Wait(() => Seen(true) && avatar.ComputerEffect && InPose(avatar, prefix + "inven"),
                "peer sees FULL_UI and the local Animator enters " + prefix + "inven");
            var first = avatar.ComputerEffect;
            Check(avatar.ComputerId == effect && first.GetComponentsInChildren<Renderer>().Any(r => r.enabled),
                "inventory computer has a rendered ES" + effect + " model");
            var loop = ContentAssets.Load<AudioClip>("audio/sfx/ui/invenlooping");
            bool Looping() => loop && avatar.GetComponents<AudioSource>().Any(s => s.isPlaying && s.loop && s.clip == loop);
            Check(Looping(), "inventory loop plays locally");
            await Frames(18);
            CaptureComputer(avatar, "local-computer-" + effect);
            if (effect == 425)
            {
                Capture(uiTexture, "inventory-computer");
                foreach (var window in new[] { GameplayWindow.Nanos, GameplayWindow.Journal, GameplayWindow.Map })
                {
                    Check(windows.Open(window), "open " + window);
                    await Frames(4);
                    Check(avatar.ComputerEffect == first && !Seen(false), "continuous computer across " + window);
                    Check(Looping() == (window == GameplayWindow.Nanos), "inventory loop follows " + window);
                }
            }
            windows.Close();
            await Wait(() => Seen(false) && !avatar.ComputerEffect && !InPose(avatar, prefix + "inven"),
                "closing restores the pose and clears the peer's FULL_UI bit");
            Check(!Looping(), "no inventory loop after close");
            Check(peerFrames.Count(f => f.PacketType == ProtocolWorld.SpecialStateChanged && f.Payload[4] == ProtocolWorld.FullUiFlag) == 2,
                "one FULL_UI switch per edge");
        }

        async Task PeerComputer(NativeAvatarPreview remote, int effect, string prefix)
        {
            if (remote.PersonalVehicleId > 0)
            {
                Check(frontend.LiveWorld.Replicas.Session.TryGet(WorldEntityKind.Player, peer.World.PlayerId, out var rider),
                    "observer has a mounted peer");
                await peer.SendMovementAsync(rider.X, rider.Y, rider.Z, rider.Angle, 0, -1, 0, 100, 5, false);
                await Wait(() => InPose(remote, prefix + "runback"), "observer plays " + prefix + "runback on reverse input");
                await peer.SendMovementAsync(rider.X, rider.Y, rider.Z, rider.Angle, 0, -.5f, 0, 50, 0, false);
                await Wait(() => InPose(remote, prefix + "stand1"), "observer returns to idle while the mount coasts");
                await peer.SendMovementAsync(rider.X, rider.Y, rider.Z, rider.Angle, 0, 0, 0, 0, 0, true);
            }
            await peer.ToggleFullUiAsync();
            await Wait(() => remote.ComputerId == effect && remote.ComputerEffect && InPose(remote, prefix + "inven"),
                "observer renders peer computer ES" + effect + " with " + prefix + "inven");
            await Frames(18);
            CaptureComputer(remote, "peer-computer-" + effect);
            await peer.ToggleFullUiAsync();
            await Wait(() => !remote.ComputerEffect && !InPose(remote, prefix + "inven"), "peer computer and pose end together");
        }

        async Task<Button> OpenVehicleMenu()
        {
            var windows = frontend.LiveUi.Windows;
            windows.Open(GameplayWindow.NanoCom);
            await Frames(3);
            return GameplayNanoComView.Action(windows.View, "vehicle");
        }

        async Task PersonalVehicles(bool extended = false)
        {
            var state = frontend.LiveState;
            var avatar = frontend.LiveWorld.Player.GetComponent<NativeAvatarPreview>();
            Check(!state.Snapshot.VehicleMounted && !frontend.LiveWorld.PersonalVehicleMounted, "equipped inventory never invents a personal mount");
            if (extended)
            {
                // The fixture spawns the peer over a Nano station. Move onto the terrain
                // so the station's hologram does not obscure the computer in the captures.
                var world = frontend.LiveWorld;
                var spot = world.Player.position + Vector3.forward * 4.5f;
                spot.y = world.Stream.NpcFloor(spot, 2) ?? spot.y;
                var point = FFOne.World.WorldCoordinates.ToServer(spot);
                await peer.SendMovementAsync(point.x, point.y, point.z, 90, 0, 1, 0, 400, 1, false);
                await peer.SendMovementAsync(point.x, point.y, point.z, 90, 0, 0, 0, 0, 0, true);
                await Wait(() => world.Replicas.Actors.Any(a => a.Entity.Kind == WorldEntityKind.Player &&
                    a.Entity.Id == peer.World.PlayerId && Vector3.Distance(a.transform.position, spot) < .1f),
                    "peer stands on the terrain clear of the Nano station");
                await ComputerMenu(avatar, 425, "");
            }
            var mounts = new[] { (47, 1, "board_"), (48, 4, "scooter_") }.AsEnumerable();
            if (extended)
                mounts = mounts.Concat(new[] { (32, 132, "board_"), (33, 139, "scooter_"), (34, 148, "board_"),
                    (35, 161, "scooter_"), (36, 31, "scooter_"), (37, 32, "board_") });
            foreach (var item in mounts)
            {
                await frontend.LiveUi.RequestItemMove(ItemContainer.Inventory, item.Item1, ItemContainer.Equipment, 8);
                await Wait(() => state.Snapshot.Equipment[8].ItemId == item.Item2, "vehicle equips through the native item movement path");
                await Frames(3);
                bool checkRecall = extended && item.Item2 == 1;
                if (checkRecall)
                {
                    await frontend.Session.ActivateNanoAsync(0);
                    await Wait(() => state.Snapshot.ActiveNanoSlot == 0 && frontend.LiveWorld.LocalNano.Model,
                        "the active companion is rendered before mounting the hoverboard");
                    Capture(worldTexture, "hoverboard-before-mount");
                    peerFrames.Clear();
                }
                await Wait(() => frontend.LiveState.Vehicle.Remaining == 0, "previous dismount cooldown expires");
                Submit(await OpenVehicleMenu());
                await Wait(() => state.Snapshot.VehicleMounted && frontend.LiveWorld.PersonalVehicleMounted && !frontend.LiveUi.VehicleBusy,
                    "vehicle button waits for the production mount acknowledgement");
                Check(frontend.LiveState.Vehicle.Remaining == 0, "mounting leaves the cooldown inactive");
                if (checkRecall)
                {
                    Check(state.Snapshot.ActiveNanoSlot == -1 && !frontend.LiveWorld.LocalNano.Model,
                        "the hoverboard replaces the summoned Nano on the owner");
                    await Wait(() => peerFrames.Any(f => f.PacketType == ProtocolGameplay.NanoActiveBroadcast &&
                        Protocol0104.Read32(f.Payload, 0) == state.Snapshot.PlayerId && Protocol0104.Read16(f.Payload, 4) == 0),
                        "a nearby player receives the Nano withdrawal");
                }
                var model = avatar.PersonalVehicleObject;
                bool invisible = item.Item2 is 31 or 32;
                Check(avatar.PersonalVehicleId == item.Item2 && model && model.transform.parent.name == "vehicle"
                    && model.GetComponentsInChildren<Renderer>().Any() != invisible, "vehicle appearance and socket " + item.Item2);
                var exhaust = model.GetComponent<NativeVehicleExhaust>();
                Check(invisible ? !exhaust : exhaust && exhaust.TrailCount > 0,
                    "accepted persistent vehicle exhaust attaches to the original model tags");
                if (item.Item2 == 132)
                    Check(exhaust.Style == "cloud" && exhaust.TrailCount == 2, "Omniverse Hoverboard uses both ES836 trails");
                Check(avatar.LocomotionClip("stand1") == item.Item3 + "stand1" && avatar.PlayerAnimation.Supports(item.Item3 + "run"),
                    "mounted family selects its imported idle and movement animations");
                Check(frontend.LiveWorld.PersonalVehicleSpeed == GameplayUiCatalog.Load().Item(10, item.Item2).VehicleSpeed / 100f,
                    "local motor uses the exact equipped vehicle XDT speed");
                if (extended && item.Item2 is 1 or 4) await ComputerMenu(avatar, item.Item2 == 1 ? 833 : 834, item.Item3);
                var before = frontend.LiveWorld.Player.position; Vector3 moving = Vector3.zero;
                for (int frame = 0; frame < 30; frame++) moving = frontend.LiveWorld.AcceptVehicleMotorStep(0, 1, 1f / 60);
                Check(Vector3.Distance(before, frontend.LiveWorld.Player.position) > .3f && moving.magnitude > 1,
                    "production vehicle acceleration moves the CharacterController through authored world collision");
                var coast = frontend.LiveWorld.AcceptVehicleMotorStep(0, 0, 1f / 60);
                Check(coast.magnitude < moving.magnitude && coast.magnitude > 0,
                    "releasing vehicle movement retains decaying native momentum");
                if (GameplayUiCatalog.Load().DefaultVehicleType(item.Item2) is FFOne.World.VehicleMotionType.Car or FFOne.World.VehicleMotionType.Scooter)
                {
                    Check(!state.Vehicle.CanToggle, "wheeled vehicle cannot dismount while coasting");
                    Check(!state.CanMoveItem(ItemContainer.Equipment, 8, ItemContainer.Inventory, item.Item1),
                        "wheeled vehicle cannot be unequipped while coasting");
                }
                var sound = frontend.LiveWorld.Player.GetComponents<AudioSource>().FirstOrDefault(s => s.loop);
                Check(sound && sound.clip && sound.isPlaying && sound.clip.name.ToLowerInvariant().Contains("vehicle_"), "mounted vehicle plays its accepted table engine loop");
                await Frames(10); Capture(worldTexture, item.Item3 + "vehicle" + (extended ? "-" + item.Item2 : ""));
                await Wait(() => state.Vehicle.CanToggle, "a stopped vehicle can dismount");
                Submit(await OpenVehicleMenu());
                await Wait(() => !state.Snapshot.VehicleMounted && !frontend.LiveWorld.PersonalVehicleMounted && !frontend.LiveUi.VehicleBusy,
                    "vehicle button dismount restores the ordinary avatar motor");
                Check(frontend.LiveState.Vehicle.Remaining > 0, "dismount starts the remount cooldown");
                if (checkRecall)
                    Check(state.Snapshot.ActiveNanoSlot == -1 && !frontend.LiveWorld.LocalNano.Model,
                        "dismount leaves the Nano stowed");
                Check(!sound || !sound.isPlaying, "dismount stops the engine loop");
                var start = FFOne.World.WorldCoordinates.ToServer(before); await frontend.LiveMoveTo(start.x, start.y, start.z);
                await frontend.LiveUi.RequestItemMove(ItemContainer.Equipment, 8, ItemContainer.Inventory, item.Item1);
                await Wait(() => state.Snapshot.Equipment[8].IsEmpty && state.Snapshot.Inventory[item.Item1].ItemId == item.Item2, "vehicle returns to its exact source inventory slot");
            }
            Check(!(await OpenVehicleMenu()).enabledSelf, "vehicle button blocks a mount without equipped transport");
            frontend.LiveUi.Windows.Close();
            peerFrames.Clear(); await peer.SendItemMoveAsync(ItemContainer.Inventory, 47, ItemContainer.Equipment, 8);
            await Wait(() => peerFrames.Any(f => f.PacketType == ProtocolInventory.MoveSuccess), "peer equips its vehicle through the production server");
            await peer.SetVehicleAsync(true);
            NativeAvatarPreview remoteVehicle = null;
            await Wait(() =>
            {
                var actor = frontend.LiveWorld.Replicas.Actors.FirstOrDefault(a => a && a.Entity.Kind == WorldEntityKind.Player && a.Entity.Id == peer.World.PlayerId);
                remoteVehicle = actor ? actor.Avatar : null;
                return remoteVehicle && remoteVehicle.PersonalVehicleId == 1 && remoteVehicle.PersonalVehicleObject;
            }, "native interest renderer attaches a peer's confirmed vehicle");
            Check(remoteVehicle.LocomotionClip("run") == "board_run", "peer locomotion uses the mounted animation family");
            if (extended) await PeerComputer(remoteVehicle, 833, "board_");
            peerFrames.Clear(); await peer.SendItemMoveAsync(ItemContainer.Equipment, 8, ItemContainer.Inventory, 47);
            await Wait(() => peerFrames.Any(f => f.PacketType == ProtocolVehicle.OffSuccess) && remoteVehicle && remoteVehicle.PersonalVehicleId == 0,
                "peer equipment replacement removes its vehicle after the server forced dismount");
            double peerReady = Time.unscaledTimeAsDouble + Gameplay.VehicleActions.Cooldown;
            if (extended)
            {
                await PeerComputer(remoteVehicle, 425, "");
                peerFrames.Clear();
                await peer.SendItemMoveAsync(ItemContainer.Inventory, 48, ItemContainer.Equipment, 8);
                await Wait(() => peerFrames.Any(f => f.PacketType == ProtocolInventory.MoveSuccess), "peer equips scooter");
                await Wait(() => Time.unscaledTimeAsDouble >= peerReady, "peer vehicle cooldown expires");
                await peer.SetVehicleAsync(true);
                await Wait(() => remoteVehicle.PersonalVehicleId == 4, "observer sees mounted scooter");
                await PeerComputer(remoteVehicle, 834, "scooter_");
                await peer.SetVehicleAsync(false);
                await Wait(() => remoteVehicle.PersonalVehicleId == 0, "observer sees scooter dismount");
                await peer.SendItemMoveAsync(ItemContainer.Equipment, 8, ItemContainer.Inventory, 48);
            }
        }
    }
}
#endif
