using System;
using System.Collections;
using System.Linq;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.Creation;
using FFOne.Network;
using FFOne.UI;
using FFOne.World;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;
using UnityEditor.Animations;

namespace FFOne.Tests
{
    public sealed class GameplayVehicleTests
    {
        [Test]
        public void AllVehicleAppearancesResolveWithThePlayerAddresses()
        {
            var appearances = NativeData.Object("characters/player/shared/vehicles")["vehicles"]
                .ToDictionary(row => (int)row["itemId"]);
            CollectionAssert.AreEquivalent(Enumerable.Range(1, 167), appearances.Keys);
            CollectionAssert.AreEquivalent(GameplayUiCatalog.Load().VehicleIds, appearances.Keys);
            foreach (var pair in appearances)
            {
                var row = pair.Value;
                bool invisible = (bool?)row["invisible"] == true;
                Assert.AreEqual(pair.Key is 31 or 32, invisible, "Vehicle " + pair.Key);
                if (invisible) continue;
                string model = NativeModelAssets.PublishedResourcePath((string)row["model"]);
                string texture = (string)row["texture"];
                Assert.IsNotNull(ContentPaths.ResourcePath(model), model);
                Assert.IsNotNull(ContentPaths.ResourcePath(texture.Substring(0, texture.LastIndexOf('.'))), texture);
            }
        }

        static GameplayUiSession Session()
        {
            var p = new byte[2700]; Protocol0104.Write32(p, 0, 51); Protocol0104.Write64(p, 8, 1234); Protocol0104.Write16(p, 1676, -1);
            Protocol0104.Write32(p, 4 + 92, 100);
            ProtocolServices.WriteItem(p, 4 + 136 + 8 * 12, new EquipmentItem { ItemType = 10, ItemId = 1, Option = 1, TimeLimit = 1234567 });
            ProtocolServices.WriteItem(p, 4 + 244 + 47 * 12, new EquipmentItem { ItemType = 10, ItemId = 4, Option = 1 });
            var s = new GameplayUiSession(_ => null); s.SetWorld(Protocol0104.DecodeWorldEntry(p, 1234)); return s;
        }
        [Test] public void OneByteToggleReceiptsAndPaddedStateUseTheirExactAbi()
        {
            Assert.AreEqual(new byte[1], ProtocolVehicle.TogglePayload());
            foreach (uint type in new[] { ProtocolVehicle.OnSuccess, ProtocolVehicle.OffSuccess })
            {
                Assert.IsTrue(ProtocolVehicle.TryDecode(new ProtocolFrame(type, new byte[1]), out var v));
                Assert.AreEqual(type == ProtocolVehicle.OnSuccess, v.Mounted);
                Assert.Throws<ProtocolException>(() => ProtocolVehicle.TryDecode(new ProtocolFrame(type, new byte[4]), out _));
            }
            var p = ProtocolTravel.Words(51, unchecked((int)0x7fffff08));
            ProtocolVehicle.TryDecode(new ProtocolFrame(ProtocolVehicle.StateChanged, p), out var state);
            Assert.AreEqual(8, state.StateFlags, "Padding must never be read as state bits."); Assert.IsTrue(state.Mounted);
        }
        [Test] public void MountFailureForeignStateAndEquipmentAloneNeverInventAMount()
        {
            var s = Session(); var before = s.Snapshot;
            Assert.IsFalse(before.VehicleMounted);
            s.ApplyFrame(new ProtocolFrame(ProtocolVehicle.OnFailure, ProtocolTravel.Words(7))); Assert.AreSame(before, s.Snapshot);
            s.ApplyFrame(new ProtocolFrame(ProtocolVehicle.StateChanged, ProtocolTravel.Words(52, 8))); Assert.AreSame(before, s.Snapshot);
            s.ApplyFrame(new ProtocolFrame(ProtocolVehicle.OnSuccess, new byte[1])); Assert.IsTrue(s.Snapshot.VehicleMounted);
            s.ApplyFrame(new ProtocolFrame(ProtocolVehicle.OffFailure, ProtocolTravel.Words(3))); Assert.IsTrue(s.Snapshot.VehicleMounted);
            s.ApplyFrame(new ProtocolFrame(ProtocolVehicle.StateChanged, ProtocolTravel.Words(51, 0))); Assert.IsFalse(s.Snapshot.VehicleMounted);
        }
        [TestCase(ProtocolVehicle.OffSuccess, false, 1)]
        [TestCase(ProtocolVehicle.StateChanged, false, 1)]
        [TestCase(ProtocolVehicle.OffFailure, false, 0)]
        [TestCase(ProtocolVehicle.OffSuccess, true, 0)]
        public async Task DialogueWaitsForLocalDismountAndCancelsOnFailureOrWindowChange(uint reply, bool changeWindow, int conversations)
        {
            var session = GameplayUiValidationData.Session();
            using var ui = new GameplayUiController(new UnityEngine.UIElements.VisualElement(), session, "en", null, null);
            int sent = 0, opened = 0;
            Receive(new ProtocolFrame(ProtocolVehicle.OnSuccess, new byte[1]));
            Assert.That(session.Vehicle.Remaining, Is.Zero);
            session.Vehicle.Connect((mount, token) =>
            {
                if (!mount) sent++;
                return Task.CompletedTask;
            }, default, () => true);
            void Receive(ProtocolFrame frame)
            {
                session.ApplyFrame(frame);
            }
            await ui.ToggleVehicle(() => opened++);
            await ui.ToggleVehicle(() => opened++);
            Assert.AreEqual(1, sent);
            Receive(new ProtocolFrame(ProtocolVehicle.StateChanged, ProtocolTravel.Words(session.Snapshot.PlayerId + 1, 0)));
            Assert.That(ui.VehicleBusy, Is.True);
            Assert.That(session.Vehicle.Remaining, Is.Zero, "A foreign broadcast cannot start a local cooldown.");
            Assert.AreEqual(0, opened);
            if (changeWindow)
            {
                Assert.That(ui.Windows.Open(GameplayWindow.NanoCom), Is.True);
                ui.Windows.Close();
            }
            var payload = reply switch
            {
                ProtocolVehicle.StateChanged => ProtocolTravel.Words(session.Snapshot.PlayerId, 0),
                ProtocolVehicle.OffFailure => ProtocolTravel.Words(3),
                _ => new byte[1]
            };
            Receive(new ProtocolFrame(reply, payload));
            Assert.That(ui.VehicleBusy, Is.False);
            Assert.That(session.Snapshot.VehicleMounted, Is.EqualTo(reply == ProtocolVehicle.OffFailure));
            if (reply == ProtocolVehicle.OffFailure) Assert.That(session.Vehicle.Remaining, Is.Zero);
            else Assert.That(session.Vehicle.Remaining, Is.InRange(4.9f, 5f));
            Assert.AreEqual(conversations, opened);
            float remaining = session.Vehicle.Remaining;
            Receive(new ProtocolFrame(ProtocolVehicle.OffSuccess, new byte[1]));
            if (reply != ProtocolVehicle.OffFailure)
                Assert.That(session.Vehicle.Remaining, Is.LessThanOrEqualTo(remaining), "A duplicate receipt cannot extend the cooldown.");
            Assert.AreEqual(conversations, opened, "Late replies must not resume a stale conversation.");
        }

        [Test]
        public async Task MovingVehicleBlocksToggleAndBothEquipmentSwapDirectionsUntilStopped()
        {
            var session = Session();
            session.ApplyFrame(new ProtocolFrame(ProtocolVehicle.OnSuccess, new byte[1]));
            bool stopped = false;
            int sent = 0;
            session.Vehicle.Connect((mount, token) =>
            {
                Assert.False(mount);
                sent++;
                return Task.CompletedTask;
            }, default, () => true, dismount: () => stopped);
            foreach (bool allow in new[] { false, true })
            {
                stopped = allow;
                Assert.AreEqual(allow, session.Vehicle.CanToggle);
                Assert.AreEqual(allow, session.CanMoveItem(ItemContainer.Inventory, 47, ItemContainer.Equipment, 8));
                Assert.AreEqual(allow, session.CanMoveItem(ItemContainer.Equipment, 8, ItemContainer.Inventory, 47));
                await session.Vehicle.ToggleAsync();
                Assert.AreEqual(allow ? 1 : 0, sent);
            }
        }

        [Test] public void ExpiryRemovesOnlyAuthoritativeSlotsAndDismountsEquippedVehicle()
        {
            var s = Session(); s.ApplyFrame(new ProtocolFrame(ProtocolVehicle.OnSuccess, new byte[1])); var previous = s.Snapshot;
            using var ui = new GameplayUiController(new UnityEngine.UIElements.VisualElement(), s, "en", null, null);
            s.ApplyFrame(new ProtocolFrame(ProtocolVehicle.ExpiredItems, ProtocolTravel.Words(2, 0, 8, 1, 47)));
            Assert.That(s.Vehicle.Remaining, Is.InRange(4.9f, 5f));
            Assert.IsTrue(s.Snapshot.Equipment[8].IsEmpty); Assert.IsTrue(s.Snapshot.Inventory[47].IsEmpty); Assert.IsFalse(s.Snapshot.VehicleMounted);
            Assert.AreEqual(1, previous.Equipment[8].ItemId); Assert.AreEqual(4, previous.Inventory[47].ItemId); Assert.IsTrue(previous.VehicleMounted);
        }

        [TestCase(ProtocolVehicle.OffSuccess, false)]
        [TestCase(ProtocolVehicle.OffFailure, true)]
        [TestCase(ProtocolVehicle.StateChanged, false)]
        public async Task ImpactHidesTheMountImmediatelyAndReconcilesTheServerReply(uint reply, bool restored)
        {
            var session = GameplayUiValidationData.Session();
            using var ui = new GameplayUiController(new UnityEngine.UIElements.VisualElement(), session, "en", null, null);
            session.ApplyFrame(new ProtocolFrame(ProtocolVehicle.OnSuccess, new byte[1]));
            Assert.IsTrue(ui.Windows.Open(GameplayWindow.NanoCom));
            int sent = 0;
            bool visible = true;
            session.Vehicle.Connect((mount, token) =>
            {
                Assert.False(mount);
                sent++;
                return Task.CompletedTask;
            }, default, () => true);
            void Refresh() => visible = session.Snapshot.VehicleMounted && !session.Vehicle.DismountingOnImpact;
            session.Vehicle.PresentationChanged += Refresh;
            await session.Vehicle.DismountOnImpactAsync();
            await session.Vehicle.DismountOnImpactAsync();
            Assert.AreEqual(1, sent);
            Assert.False(visible);
            Assert.True(session.Snapshot.VehicleMounted);
            var frame = new ProtocolFrame(reply, reply switch
            {
                ProtocolVehicle.StateChanged => ProtocolTravel.Words(session.Snapshot.PlayerId, 0),
                ProtocolVehicle.OffFailure => ProtocolTravel.Words(1),
                _ => new byte[1]
            });
            session.ApplyFrame(frame);
            Assert.AreEqual(restored, visible);
            Assert.False(ui.VehicleBusy);
            Assert.False(session.Vehicle.DismountingOnImpact);
        }
        [Test] public void BadExpiryPageIsAtomicAndUnopenedBankExpiryDoesNotInventContents()
        {
            var s = Session(); var before = s.Snapshot;
            foreach (var p in new[] { ProtocolTravel.Words(2, 0, 8), ProtocolTravel.Words(2, 0, 8, 0, 9), ProtocolTravel.Words(2, 0, 8, 0, 8), ProtocolTravel.Words(-1) })
            { Assert.Throws<ProtocolException>(() => s.ApplyFrame(new ProtocolFrame(ProtocolVehicle.ExpiredItems, p))); Assert.AreSame(before, s.Snapshot); }
            s.ApplyFrame(new ProtocolFrame(ProtocolVehicle.ExpiredItems, ProtocolTravel.Words(1, 3, 199)));
            Assert.AreEqual(-1, s.Snapshot.BankNumber); Assert.IsEmpty(s.Snapshot.Bank);
        }
        [Test] public void RemoteMountedStateSurvivesMovementAndLateAppearanceEntry()
        {
            var world = new WorldEntitySession(51); var p = new byte[232]; Protocol0104.Write32(p, 0, 52); p[84] = 8;
            ProtocolServices.WriteItem(p, 112 + 8 * 12, new EquipmentItem { ItemType = 10, ItemId = 4 });
            world.Apply(new ProtocolFrame(ProtocolWorld.PlayerEnter, p));
            Assert.IsTrue(world.TryGet(WorldEntityKind.Player, 52, out var actor)); Assert.AreEqual(8, actor.StateFlags);
            var move = new byte[56]; Protocol0104.Write32(move, 44, 52); Protocol0104.Write32(move, 40, 900);
            world.Apply(new ProtocolFrame(ProtocolWorld.PlayerMove, move)); world.TryGet(WorldEntityKind.Player, 52, out actor);
            Assert.AreEqual(8, actor.StateFlags); Assert.AreEqual(900, actor.Speed);
            world.Apply(new ProtocolFrame(ProtocolVehicle.StateChanged, ProtocolTravel.Words(52, 0))); world.TryGet(WorldEntityKind.Player, 52, out actor);
            Assert.AreEqual(0, actor.StateFlags);
        }
        [Test]
        public void PeerReplicationClearsGroundMotionOnDismountWithoutAnExtraStop()
        {
            var session = new WorldEntitySession(51);
            var entry = new byte[232];
            Protocol0104.Write32(entry, 0, 52);
            Protocol0104.Write32(entry, 80, 512);
            entry[84] = ProtocolVehicle.MountedFlag;
            Protocol0104.Write32(entry, 92, 3);
            session.Apply(new ProtocolFrame(ProtocolWorld.PlayerEnter, entry));
            var move = new byte[56];
            Protocol0104.MovementPayload(100, 200, -5000, 90, 2, -3, 0, 360, 4, false).CopyTo(move, 0);
            Protocol0104.Write32(move, 44, 52);
            session.Apply(new ProtocolFrame(ProtocolWorld.PlayerMove, move));
            Assert.IsTrue(session.TryGet(WorldEntityKind.Player, 52, out var peer));
            Assert.AreEqual(512, peer.ConditionFlags);
            Assert.AreEqual(4, peer.MoveDirection);
            session.Apply(new ProtocolFrame(ProtocolVehicle.StateChanged, ProtocolTravel.Words(52, 0)));
            Assert.IsTrue(session.TryGet(WorldEntityKind.Player, 52, out peer));
            Assert.AreEqual(0, peer.Speed);
            Assert.AreEqual(0, peer.MoveDirection);
            Assert.AreEqual((0f, 0f), peer.HorizontalVelocity);
            session.Apply(new ProtocolFrame(ProtocolTravel.PeerRiding, ProtocolTravel.Words(52, 1)));
            session.Apply(new ProtocolFrame(ProtocolTravel.FlightMove, ProtocolTravel.Words(52, 120, 310, -2000, 800)));
            Assert.IsTrue(session.TryGet(WorldEntityKind.Player, 52, out peer));
            Assert.AreEqual(1, peer.RideState);
            Assert.AreEqual(800, peer.Speed);
            session.Apply(new ProtocolFrame(ProtocolTravel.PeerRiding, ProtocolTravel.Words(52, 0)));
            Assert.IsTrue(session.TryGet(WorldEntityKind.Player, 52, out peer));
            Assert.AreEqual(0, peer.RideState);
            Assert.AreEqual(0, peer.Speed);
            Assert.AreEqual(-2000, peer.Z);
        }

        [Test]
        public void PeerReplicationKeepsNearbyPartyMarkersClearOfTheArrow()
        {
            var a = GameplayMinimap.GroupOffset(Vector2.zero, 0);
            var b = GameplayMinimap.GroupOffset(Vector2.zero, 1);
            Assert.That(a.magnitude, Is.GreaterThanOrEqualTo(17));
            Assert.That((a - b).magnitude, Is.GreaterThanOrEqualTo(16));
            var delta = new Vector2(3, -4);
            Assert.AreEqual(delta.normalized, GameplayMinimap.GroupOffset(delta, 0).normalized);
            Assert.AreEqual(delta * 10, GameplayMinimap.GroupOffset(delta * 10, 0));
        }

        [Test]
        public void PeerReplicationCanReportAMissWithoutAFakeTarget()
        {
            CollectionAssert.AreEqual(new byte[4], ProtocolGameplay.AttackPayload(Array.Empty<int>()));
            Assert.Throws<ArgumentException>(() => ProtocolGameplay.AttackPayload(new[] { 0 }));
            Assert.Throws<ArgumentException>(() => ProtocolGameplay.AttackPayload(null));
        }

        static byte[] MountedEntry(int gender, int item, out FFOne.Network.CharacterInfo character)
        {
            var catalog = new CreationCatalog(); int Choice(string category) => (int)catalog.Choices(category, gender)[0]["value"];
            character = CreationCatalog.Preview(new CharacterCreation { Style = new CharacterStyle { Gender = gender, FaceStyle = Choice("face"), HairStyle = Choice("hair"), EyeColor = 1 },
                UpperBodyId = Choice("shirt"), LowerBodyId = Choice("pants"), FootId = Choice("shoes") });
            var entry = new byte[232]; Protocol0104.Write32(entry, 0, 52); Protocol0104.Write64(entry, 4, character.Uid);
            var style = character.Style;
            int[] appearance = { style.Gender, style.FaceStyle, style.HairStyle, style.HairColor, style.SkinColor, style.EyeColor, style.Height, style.Body };
            for (int i = 0; i < appearance.Length; i++) entry[66 + i] = (byte)appearance[i];
            entry[84] = ProtocolVehicle.MountedFlag; Protocol0104.Write32(entry, 88, 100);
            for (int i = 0; i < character.Equipment.Length; i++) ProtocolServices.WriteItem(entry, 112 + i * 12, character.Equipment[i]);
            ProtocolServices.WriteItem(entry, 112 + 8 * 12, new EquipmentItem { ItemType = 10, ItemId = item });
            return entry;
        }

        [Test]
        public void FullUiSwitchAndWindowModesFollowTheOriginalGameFrame()
        {
            CollectionAssert.AreEqual(new byte[] { 52, 0, 0, 0, 16, 0, 0, 0 }, ProtocolWorld.FullUiPayload(52));
            Assert.Throws<ProtocolException>(() => ProtocolWorld.ReadSpecialState(new byte[6]));
            Assert.Throws<ProtocolException>(() => ProtocolWorld.FullUiPayload(0));
            var payload = new byte[2700];
            payload[4 + 112] = 16;
            Assert.IsTrue(Protocol0104.DecodeWorldEntry(payload, 0).FullUi);
            // FFOne opens its additional Admin tab on the same personal computer.
            var windows = new[] { GameplayWindow.Inventory, GameplayWindow.Nanos, GameplayWindow.Journal,
                GameplayWindow.Service, GameplayWindow.Trade, GameplayWindow.Map, GameplayWindow.Mail,
                GameplayWindow.Mentor, GameplayWindow.Barber, GameplayWindow.Admin };
            foreach (GameplayWindow window in Enum.GetValues(typeof(GameplayWindow)))
                Assert.AreEqual(windows.Contains(window), GameplayUiController.IsComputerWindow(window), window.ToString());
            Assert.IsFalse(GameplayUiController.IsComputerWindow(null));
        }

        [TestCase(1, 1, "board_", 833)]
        [TestCase(2, 4, "scooter_", 834)]
        public async Task JoiningObserverSeesTheComputerAndTracksOtherSpecialFlags(int gender, int item, string prefix, int id)
        {
            var entry = MountedEntry(gender, item, out _);
            entry[85] = ProtocolWorld.FullUiFlag;
            var page = new byte[236];
            Protocol0104.Write32(page, 0, 1);
            Array.Copy(entry, 0, page, 4, entry.Length);
            var owner = new GameObject("Late observer");
            try
            {
                var replicas = owner.AddComponent<NetworkWorldEntities>();
                replicas.Begin(51, new[] { new ProtocolFrame(ProtocolWorld.PlayersAround, page) });
                var peer = replicas.Actors.Single();
                await peer.PlayerModelLoad;
                Assert.IsTrue(peer.Entity.FullUi);
                Assert.AreEqual(id, peer.Avatar.ComputerId);
                Assert.AreEqual(prefix + "inven", peer.Avatar.LocomotionClip(peer.LastClip));
                var update = ProtocolWorld.FullUiPayload(52);
                update[4] = 32;
                update[5] = 48;
                update[6] = update[7] = 255;
                replicas.Receive(new ProtocolFrame(ProtocolWorld.SpecialStateChanged, update));
                Assert.AreEqual(id, peer.Avatar.ComputerId);
                Assert.AreEqual(48, peer.Entity.SpecialStateFlags);
                replicas.Receive(new ProtocolFrame(ProtocolVehicle.StateChanged, ProtocolTravel.Words(52, 0)));
                await peer.PlayerModelLoad;
                Assert.AreEqual(425, peer.Avatar.ComputerId);
                update[4] = 16;
                update[5] = 32;
                replicas.Receive(new ProtocolFrame(ProtocolWorld.SpecialStateChanged, update));
                Assert.IsFalse(peer.Entity.FullUi);
                Assert.IsTrue(peer.Entity.InCombat);
                Assert.AreEqual(0, peer.Avatar.ComputerId);
                Assert.AreEqual("stand1", peer.LastClip);
            }
            finally { UnityEngine.Object.DestroyImmediate(owner); }
        }

        static bool DisplaysTexture(NativeAvatarPreview avatar, string name) =>
            avatar.DisplayedParts.SelectMany(part => part.GetComponentsInChildren<Renderer>())
                .SelectMany(renderer => renderer.sharedMaterials)
                .Where(material => material && material.HasProperty("_MainTex"))
                .Select(material => material.GetTexture("_MainTex"))
                .Any(texture => texture && texture.name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0);

        [Test]
        public async Task MissingMountStillShowsThePlayerAndAReplacementOnlyChangesTheVehicle()
        {
            var owner = new GameObject("Remote vehicle recovery");
            try
            {
                var replicas = owner.AddComponent<NetworkWorldEntities>();
                replicas.Begin(51, new[] { new ProtocolFrame(ProtocolWorld.PlayerEnter, MountedEntry(1, 32000, out _)) });
                var peer = replicas.Actors.Single();
                await peer.PlayerModelLoad;
                Assert.That(replicas.ContentFailures.Single(), Does.Contain("32000"));
                Assert.That(peer.Avatar.IsReady, Is.True);
                Assert.That(peer.Avatar.PersonalVehicleId, Is.Zero);
                var visible = peer.Avatar.DisplayedParts.ToArray();
                var equipment = new byte[20];
                Protocol0104.Write32(equipment, 0, 52);
                Protocol0104.Write32(equipment, 4, 8);
                ProtocolServices.WriteItem(equipment, 8, new EquipmentItem { ItemType = 10, ItemId = 1 });
                replicas.Receive(new ProtocolFrame(ProtocolInventory.EquipmentChanged, equipment));
                await peer.PlayerModelLoad;
                Assert.That(replicas.ContentFailures.Count, Is.EqualTo(1));
                Assert.That(replicas.ModelsPending, Is.False);
                Assert.That(peer.Avatar.PersonalVehicleId, Is.EqualTo(1));
                CollectionAssert.AreEqual(visible, peer.Avatar.DisplayedParts);
            }
            finally { UnityEngine.Object.DestroyImmediate(owner); }
        }

        [Test]
        public async Task RemotePlayerKeepsVisibleModelUntilInvalidAppearanceIsCorrected()
        {
            var entry = MountedEntry(1, 1, out _);
            var owner = new GameObject("Remote appearance recovery");
            try
            {
                var replicas = owner.AddComponent<NetworkWorldEntities>();
                replicas.Begin(51, new[] { new ProtocolFrame(ProtocolWorld.PlayerEnter, entry) });
                var peer = replicas.Actors.Single();
                await peer.PlayerModelLoad;
                Assert.That(replicas.ContentFailures, Is.Empty);
                var visible = peer.Avatar.DisplayedParts.ToArray();

                var appearance = entry.Take(80).ToArray();
                appearance[67] = 13;
                appearance[71] = 0; // No eye texture exists for color zero.
                replicas.Receive(new ProtocolFrame(ProtocolBarber.Broadcast, appearance));
                await peer.PlayerModelLoad;
                Assert.That(replicas.ContentFailures.Single(), Does.Contain("Player 52"));
                Assert.That(replicas.ModelsPending, Is.False);
                Assert.That(peer.Avatar.IsReady, Is.True);
                CollectionAssert.AreEqual(visible, peer.Avatar.DisplayedParts);

                appearance[71] = 8;
                replicas.Receive(new ProtocolFrame(ProtocolBarber.Broadcast, appearance));
                await peer.PlayerModelLoad;
                Assert.That(replicas.ContentFailures.Count, Is.EqualTo(1));
                Assert.That(replicas.ModelsPending, Is.False);
                Assert.That(DisplaysTexture(peer.Avatar, "m_face_008_h"), Is.True);
            }
            finally { UnityEngine.Object.DestroyImmediate(owner); }
        }

        [UnityTest]
        public IEnumerator RemotePlayerLoadsLatestAppearanceAcrossLeaveAndReactivation()
        {
            static IEnumerator WaitForLoad(Task load)
            {
                float deadline = Time.realtimeSinceStartup + 60;
                while (!load.IsCompleted && Time.realtimeSinceStartup < deadline) yield return null;
                Assert.That(load.IsCompleted, Is.True, "Timed out waiting for remote player assets.");
                Assert.That(load.IsCompletedSuccessfully, Is.True, load.Exception?.ToString());
            }

            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            yield return WaitForLoad(ContentAssets.InitializeAsync());
            var owner = new GameObject("Remote player loading");
            try
            {
                var replicas = owner.AddComponent<NetworkWorldEntities>();
                replicas.Begin(51, new[] { new ProtocolFrame(ProtocolWorld.PlayerEnter, MountedEntry(2, 4, out _)) });
                var first = replicas.Actors.Single();
                var departed = first.PlayerModelLoad;
                Assert.That(replicas.ModelsPending, Is.True);
                Assert.That(departed.IsCompleted, Is.False);
                Assert.That(first.Avatar.IsReady, Is.False);
                replicas.Receive(new ProtocolFrame(ProtocolWorld.PlayerLeave, ProtocolTravel.Words(52, 0)));
                Assert.That(replicas.Actors, Is.Empty);
                Assert.That(replicas.ModelsPending, Is.False);

                var entry = MountedEntry(1, 1, out _);
                replicas.Receive(new ProtocolFrame(ProtocolWorld.PlayerEnter, entry));
                var peer = replicas.Actors.Single();
                Assert.AreNotSame(first, peer);
                var disabled = peer.PlayerModelLoad;
                Assert.That(disabled.IsCompleted, Is.False);
                peer.gameObject.SetActive(false);
                yield return WaitForLoad(Task.WhenAll(departed, disabled));
                Assert.That(replicas.ModelsPending, Is.False);
                Assert.That(peer.Avatar.IsReady, Is.False);

                peer.gameObject.SetActive(true);
                var original = peer.PlayerModelLoad;
                Assert.That(original.IsCompleted, Is.False);
                var appearance = entry.Take(80).ToArray();
                appearance[67] = 13; // Face style
                appearance[71] = 8; // Eye color
                replicas.Receive(new ProtocolFrame(ProtocolBarber.Broadcast, appearance));
                var computer = ProtocolWorld.FullUiPayload(52);
                computer[5] = ProtocolWorld.FullUiFlag;
                replicas.Receive(new ProtocolFrame(ProtocolWorld.SpecialStateChanged, computer));
                Assert.That(replicas.ModelsPending, Is.True);
                Assert.That(peer.Avatar.IsReady, Is.False);
                yield return WaitForLoad(Task.WhenAll(original, peer.PlayerModelLoad));
                Assert.That(replicas.ContentFailures, Is.Empty);
                Assert.That(replicas.ModelsPending, Is.False);
                Assert.AreSame(peer, replicas.Actors.Single());
                Assert.That(peer.Avatar.IsReady, Is.True, peer.Avatar.LastError);
                Assert.That(DisplaysTexture(peer.Avatar, "m_face_008_h"), Is.True);
                Assert.That(peer.Avatar.ComputerId, Is.EqualTo(833));
                Assert.That(peer.Avatar.LocomotionClip(peer.LastClip), Is.EqualTo("board_inven"));

                var visible = peer.Avatar.DisplayedParts.ToArray();
                var vehicle = peer.Avatar.PersonalVehicleObject;
                var equipment = new byte[20];
                Protocol0104.Write32(equipment, 0, 52);
                Protocol0104.Write32(equipment, 4, 1);
                ProtocolServices.WriteItem(equipment, 8, new EquipmentItem { ItemType = 1, ItemId = 193, Option = 736 << 16 });
                replicas.Receive(new ProtocolFrame(ProtocolInventory.EquipmentChanged, equipment));
                Assert.That(replicas.ModelsPending, Is.True);
                Assert.That(peer.Avatar.IsReady, Is.True);
                CollectionAssert.AreEqual(visible, peer.Avatar.DisplayedParts);
                Assert.That(visible.All(part => part.activeInHierarchy), Is.True);
                yield return WaitForLoad(peer.PlayerModelLoad);
                Assert.That(replicas.ContentFailures, Is.Empty);
                Assert.That(replicas.ModelsPending, Is.False);
                Assert.That(DisplaysTexture(peer.Avatar, "TDWT"), Is.True);
                Assert.That(DisplaysTexture(peer.Avatar, "m_face_008_h"), Is.True);
                Assert.AreSame(vehicle, peer.Avatar.PersonalVehicleObject);
                Assert.That(peer.Avatar.ComputerId, Is.EqualTo(833));
            }
            finally { UnityEngine.Object.Destroy(owner); }
            yield return new ExitPlayMode();
        }

        [TestCase(1, 1, "board_")] [TestCase(2, 4, "scooter_")]
        public async Task RemoteEquipmentAndOtherStateBitsPreserveMountedJumpUntilGroundMovement(int gender, int item, string prefix)
        {
            var entry = MountedEntry(gender, item, out var character);
            var owner = new GameObject("Remote mounted jump acceptance");
            try
            {
                var replicas = owner.AddComponent<NetworkWorldEntities>();
                replicas.Begin(51, new[] { new ProtocolFrame(ProtocolWorld.PlayerEnter, entry) });
                var peer = replicas.Actors.Single();
                await peer.PlayerModelLoad;
                Assert.That(replicas.ContentFailures, Is.Empty);
                var avatar = peer.Avatar;
                var model = avatar.PersonalVehicleObject;
                var animator = avatar.PlayerAnimation.Animator;
                var parts = avatar.DisplayedParts.ToArray();
                var movement = new byte[56]; Protocol0104.Write32(movement, 40, 750); Protocol0104.Write32(movement, 44, 52);
                movement[36] = WorldCoordinates.Direction(0, 1);
                replicas.Receive(new ProtocolFrame(ProtocolWorld.PlayerJump, movement)); animator.Update(.01f); animator.Update(.2f);
                Assert.That(animator.GetCurrentAnimatorStateInfo(0).IsName(prefix + "jumpstart"), Is.True);
                var equipment = new byte[20]; Protocol0104.Write32(equipment, 0, 52); Protocol0104.Write32(equipment, 4, 1);
                ProtocolServices.WriteItem(equipment, 8, character.Equipment[1]);
                var combined = (byte[])equipment.Clone();
                ProtocolServices.WriteItem(combined, 8, new EquipmentItem { ItemType = 1, ItemId = 193, Option = 736 << 16 });
                var weapon = new byte[20];
                Protocol0104.Write32(weapon, 0, 52);
                ProtocolServices.WriteItem(weapon, 8, character.Equipment[0]);
                foreach (var update in new[] { new ProtocolFrame(ProtocolInventory.EquipmentChanged, equipment),
                    new ProtocolFrame(ProtocolInventory.EquipmentChanged, combined),
                    new ProtocolFrame(ProtocolInventory.EquipmentChanged, weapon),
                    new ProtocolFrame(ProtocolVehicle.StateChanged, ProtocolTravel.Words(52, ProtocolVehicle.MountedFlag | 16)) })
                {
                    float previous = animator.GetCurrentAnimatorStateInfo(0).normalizedTime;
                    replicas.Receive(update);
                    await peer.PlayerModelLoad;
                    animator.Update(.01f);
                    Assert.That(peer.Entity.Jumping, Is.True);
                    Assert.AreSame(model, avatar.PersonalVehicleObject, "A peer's ordinary equipment/state update must retain its confirmed mount.");
                    Assert.That(animator.IsInTransition(0), Is.False, "Equipment and other state bits cannot invent a grounded landing.");
                    Assert.That(animator.GetCurrentAnimatorStateInfo(0).IsName(prefix + "jumpstart"), Is.True);
                    Assert.That(animator.GetCurrentAnimatorStateInfo(0).normalizedTime, Is.GreaterThan(previous));
                }
                Assert.That(replicas.ContentFailures, Is.Empty);
                Assert.AreSame(animator, avatar.PlayerAnimation.Animator);
                Assert.That(DisplaysTexture(avatar, "TDWT"), Is.True);
                Assert.That(avatar.DisplayedParts.Count, Is.EqualTo(parts.Length));
                Assert.That(parts.Intersect(avatar.DisplayedParts).Count(), Is.EqualTo(parts.Length - 1),
                    "Only the combined shirt should have been replaced.");
                replicas.Receive(new ProtocolFrame(ProtocolWorld.PlayerMove, movement)); animator.Update(.01f);
                Assert.That(peer.Entity.Jumping, Is.False);
                Assert.That(animator.GetNextAnimatorStateInfo(0).IsName(prefix + "jumplandrun"), Is.True,
                    "The actual ground movement packet must still enter the mounted landing animation.");
            }
            finally { UnityEngine.Object.DestroyImmediate(owner); }
        }
        [TestCase(1, 1, "board_")] [TestCase(2, 4, "scooter_")]
        public async Task RemoteRiderUsesMovementKeysWhileSpeedStaysPositive(int gender, int item, string prefix)
        {
            var owner = new GameObject("Remote mounted direction");
            try
            {
                var replicas = owner.AddComponent<NetworkWorldEntities>();
                replicas.Begin(51, new[] { new ProtocolFrame(ProtocolWorld.PlayerEnter, MountedEntry(gender, item, out _)) });
                var peer = replicas.Actors.Single();
                await peer.PlayerModelLoad;
                Assert.That(replicas.ContentFailures, Is.Empty);
                var animator = peer.Avatar.PlayerAnimation.Animator;
                void Move(int side, int forward, string clip, float left = 0, float right = 0)
                {
                    var packet = new byte[56];
                    packet[36] = WorldCoordinates.Direction(side, forward);
                    Protocol0104.Write32(packet, 40, 720);
                    Protocol0104.Write32(packet, 44, 52);
                    replicas.Receive(new ProtocolFrame(ProtocolWorld.PlayerMove, packet));
                    animator.Update(.01f);
                    animator.Update(.2f);
                    Assert.That(peer.Entity.MoveDirection, Is.EqualTo(packet[36]));
                    Assert.That(animator.GetCurrentAnimatorStateInfo(0).IsName(prefix + clip), Is.True, clip);
                    Assert.That(animator.GetFloat("LeftTurn"), Is.EqualTo(left));
                    Assert.That(animator.GetFloat("RightTurn"), Is.EqualTo(right));
                }
                Move(0, 1, "run");
                Move(1, 1, "run", right: .5f);
                Move(1, -1, "runback", left: .5f);
                Move(-1, -1, "runback", right: .5f);
                Move(0, -1, "runback");
                Move(0, 0, "stand1");
                Move(-1, 0, "run", left: 1);
                peer.Animate("attack1");
                Assert.That(animator.GetLayerWeight(1), Is.Zero);
                var stop = new byte[32];
                Protocol0104.Write32(stop, 20, 52);
                replicas.Receive(new ProtocolFrame(ProtocolWorld.PlayerStop, stop));
                animator.Update(.01f);
                animator.Update(.2f);
                Assert.That(peer.Entity.MoveDirection, Is.Zero);
                Assert.That(animator.GetCurrentAnimatorStateInfo(0).IsName(prefix + "stand1"), Is.True);
                Assert.That(animator.GetFloat("LeftTurn"), Is.Zero);
            }
            finally { UnityEngine.Object.DestroyImmediate(owner); }
        }

        [TestCase(1, 1, "board_")] [TestCase(2, 4, "scooter_")]
        public void MountClearsUpperAttackAndRiderFallsOnlyPastTheLedgeThreshold(int gender, int item, string prefix)
        {
            MountedEntry(gender, item, out var character);
            var owner = new GameObject("Local mounted direction");
            try
            {
                var avatar = owner.AddComponent<NativeAvatarPreview>();
                avatar.Apply(character);
                Assert.That(avatar.IsReady, Is.True, avatar.LastError);
                var motion = avatar.PlayerAnimation;
                var animator = motion.Animator;
                Assert.That(motion.Play("stickattack1upper", true), Is.True);
                Assert.That(animator.GetLayerWeight(1), Is.EqualTo(1));
                Assert.That(avatar.SetPersonalVehicle(item), Is.True, avatar.LastError);
                Assert.That(animator.GetLayerWeight(1), Is.Zero);
                void Tick(bool supported, float vertical, string clip)
                {
                    avatar.UpdateVehicleTravel(1, -1, supported, false, .25f, vertical);
                    animator.Update(.01f);
                    animator.Update(.2f);
                    Assert.That(animator.GetCurrentAnimatorStateInfo(0).IsName(prefix + clip), Is.True, clip);
                }
                Tick(true, 0, "runback");
                Assert.That(animator.GetFloat("LeftTurn"), Is.EqualTo(.5f));
                Tick(false, -NativePlayerMotor.Gravity * .5f, "runback");
                Tick(false, -NativePlayerMotor.Gravity * .5f - .1f, "jumpstart");
                Tick(true, 0, "jumplandrun");
                Assert.That(avatar.SetPersonalVehicle(0), Is.True);
                Assert.That(animator.GetFloat("LeftTurn"), Is.Zero);
            }
            finally { UnityEngine.Object.DestroyImmediate(owner); }
        }

        [TestCase(1, 1, 900)] [TestCase(4, 2, 900)]
        public void VehicleCatalogRetainsSourceFamilySpeedAndSound(int id, int family, int speed)
        {
            var row = GameplayUiCatalog.Load().Item(10, id);
            Assert.AreEqual(family, row.VehicleEquipType); Assert.AreEqual(speed, row.VehicleSpeed); Assert.IsNotEmpty(row.VehicleEngineSound);
        }

        [Test]
        public void ObserverUsesHorizontalVelocityFromBothMovementLayoutsAndClearsItOnStop()
        {
            var session = new WorldEntitySession(51);
            var entry = new byte[232];
            Protocol0104.Write32(entry, 0, 52);
            session.Apply(new ProtocolFrame(ProtocolWorld.PlayerEnter, entry));
            void Receive(uint type, byte[] payload, float x, float y)
            {
                var packet = new byte[type == ProtocolWorld.PlayerStop ? 32 : 56];
                Array.Copy(payload, packet, payload.Length);
                Protocol0104.Write32(packet, type == ProtocolWorld.PlayerStop ? 20 : 44, 52);
                session.Apply(new ProtocolFrame(type, packet));
                Assert.IsTrue(session.TryGet(WorldEntityKind.Player, 52, out var peer));
                Assert.That(peer.HorizontalVelocity.x, Is.EqualTo(x).Within(.0001f));
                Assert.That(peer.HorizontalVelocity.y, Is.EqualTo(y).Within(.0001f));
            }
            Receive(ProtocolWorld.PlayerMove, Protocol0104.MovementPayload(0, 0, 0, 0, 2, -3, 1, 360, 4, false), 2, -3);
            Receive(ProtocolWorld.PlayerJump, Protocol0104.JumpPayload(0, 0, 0, 0, -300, 250, 550, 568, 8, 5.68f, 1), -3, 2.5f);
            Receive(ProtocolWorld.PlayerStop, new byte[20], 0, 0);
            Receive(ProtocolWorld.PlayerMove, Protocol0104.MovementPayload(0, 0, 0, -90, 0, 0, 0, 0, 0, false), 0, 0);
            Receive(ProtocolWorld.PlayerStop, new byte[20], 0, 0);
            Assert.IsTrue(session.TryGet(WorldEntityKind.Player, 52, out var stationary));
            Assert.AreEqual(-90, stationary.Angle);
            Assert.AreEqual(0, stationary.MoveDirection);
            Assert.AreEqual(0, stationary.Speed);
        }

        [Test]
        public void VehicleGroundAlignmentFollowsTheVisualHeadingAndResetsInFlight()
        {
            var tilt = new NativeVehicleTilt(1);
            var heading = Quaternion.Euler(0, 97, 0);
            var slope = heading * Quaternion.Euler(24, 0, 0);
            var normal = slope * Vector3.up;
            var midway = tilt.Step(heading, heading, normal, Vector3.zero, false, .125f);
            Assert.That(Quaternion.Angle(heading, midway), Is.EqualTo(12).Within(.001f));
            var aligned = tilt.Step(midway, heading, normal, Vector3.zero, false, .25f);
            Assert.That(Vector3.Distance(aligned * Vector3.up, normal), Is.LessThan(.00001f));
            Assert.That(Vector3.Distance(aligned * Vector3.forward, slope * Vector3.forward), Is.LessThan(.00001f));
            var airborne = tilt.Step(aligned, heading, normal, Vector3.zero, true, .016f);
            Assert.That(Vector3.Distance(airborne * Vector3.up, Vector3.up), Is.LessThan(.00001f));
            var verticalFace = heading * Quaternion.Euler(-75, 0, 0) * Vector3.up;
            var guarded = tilt.Step(heading, heading, verticalFace, Vector3.zero, false, .25f);
            Assert.That(Vector3.Distance(guarded * Vector3.up, Vector3.up), Is.LessThan(.00001f));
        }

        [TestCase(1, .25f)] [TestCase(2, .875f)] [TestCase(3, 2.5f)]
        public void VehicleTurnLeanUsesHorizontalMomentumAndOriginalTypeLimit(int type, float limit)
        {
            var tilt = new NativeVehicleTilt(type);
            var rotation = Quaternion.identity;
            float Roll(Vector3 velocity, float delta)
            {
                rotation = tilt.Step(rotation, Quaternion.identity, Vector3.up, velocity, false, delta);
                return Mathf.DeltaAngle(0, rotation.eulerAngles.z);
            }
            Assert.That(Roll(Vector3.right * 5, .05f), Is.Zero);
            Assert.That(Roll(Vector3.forward * 2 + Vector3.up * 6, .05f), Is.Zero);
            Assert.That(Roll(Vector3.right * 5, .05f), Is.EqualTo(-limit * .2f).Within(.001f));
            Assert.That(Roll(Vector3.right * 5, .05f), Is.EqualTo(-limit * .1f).Within(.001f));
            Assert.That(Roll(Vector3.zero, .1f), Is.EqualTo(0).Within(.001f));
            Assert.That(Roll(Vector3.back * 5, .05f), Is.Zero);
        }

        [TestCase(30)] [TestCase(60)] [TestCase(120)]
        public void ContinuousVehicleTurnDoesNotAccumulateThePreviousFramesRoll(int fps)
        {
            var tilt = new NativeVehicleTilt(3);
            var local = Quaternion.identity;
            float delta = 1f / fps;
            for (int frame = 0; frame <= fps * 3; frame++)
            {
                var heading = Quaternion.Euler(0, 90 * frame * delta, 0);
                var velocity = heading * Vector3.forward * 8f;
                var rotation = tilt.Step(heading * local, heading, Vector3.up, velocity, false, delta);
                local = Quaternion.Inverse(heading) * rotation;
            }
            Assert.That(Mathf.DeltaAngle(0, local.eulerAngles.z), Is.EqualTo(-.9f).Within(.005f));
        }
        [TestCase("board_jumpstart", .683333337f, "Vehicle_JumpStart.wav")]
        [TestCase("scooter_jumpend", .350000083f, "Vehicle_JumpLnd.wav")]
        [TestCase("board_jumplandrun", .350000083f, "Vehicle_JumpLnd.wav")]
        [TestCase("scooter_jumplandrun", .350000083f, "Vehicle_JumpLnd.wav")]
        [TestCase("scooter_run", .816666722f, null)]
        public void VehicleAnimationRetainsOriginalEndAndQuarterSecondSoundEvents(string name, float end, string sound)
        {
            Assert.AreEqual(end, NativeVehicleAnimation.EndSeconds(name)); Assert.AreEqual(sound, NativeVehicleAnimation.Sound(name));
            Assert.AreEqual(.25f, NativeVehicleAnimation.SoundSeconds);
            foreach (string gender in new[] { "male", "female" })
            {
                var profile = ContentAssets.Load<NativePlayerAnimationProfile>("characters/player/shared/animation/" + gender + "-profile");
                var clip = profile.Controller.animationClips.Single(c => NativePlayerAnimator.MotionName(c) == name);
                var controller = (AnimatorController)((AnimatorOverrideController)profile.Controller).runtimeAnimatorController;
                var root = controller.layers.Single(l => l.name == NativePlayerAnimator.BaseLayer).stateMachine;
                var state = PlayerAnimatorTests.States(root).Single(s => s.name == name);
                string next = NativeVehicleAnimation.NextClip(name);
                var timed = state.transitions.Where(t => t.hasExitTime);
                if (next == null) Assert.That(timed, Is.Empty, gender + "/" + name + " loops across its end event.");
                else
                {
                    var transition = timed.Single();
                    Assert.That(transition.destinationState.name, Is.EqualTo(next));
                    Assert.That(transition.hasExitTime, Is.True);
                    Assert.That(transition.exitTime * clip.length, Is.EqualTo(end).Within(.00001f), gender + "/" + name + " original event boundary");
                    Assert.That(transition.duration, Is.EqualTo(.3f));
                }
            }
        }
        [TestCase(0)] [TestCase(1)]
        public void MovingAndStandingBoardJumpsPlayOneTakeoffAndLanding(int forward)
        {
            MountedEntry(1, 1, out var character);
            var owner = new GameObject("Local board sounds");
            try
            {
                var avatar = owner.AddComponent<NativeAvatarPreview>();
                avatar.Apply(character);
                Assert.IsTrue(avatar.SetPersonalVehicle(1), avatar.LastError);
                var heard = new System.Collections.Generic.List<string>();
                avatar.MotionSound = (_, cue) => heard.Add(cue);
                var motion = avatar.PlayerAnimation;
                void Tick(bool grounded, bool launch)
                {
                    avatar.UpdateVehicleTravel(0, forward, grounded, launch, .01f);
                    motion.Animator.Update(.01f);
                    motion.TickMotionSound();
                }
                for (int i = 0; i < 45; i++) Tick(true, false);
                for (int i = 0; i < 100; i++) Tick(false, i == 0);
                for (int i = 0; i < 90; i++) Tick(true, false);
                CollectionAssert.AreEqual(new[] { "Vehicle_JumpStart.wav", "Vehicle_JumpLnd.wav" }, heard);
                foreach (string cue in new[] { "vehicle_jumpstart", "vehicle_jumplnd", "vehicle_geton", "vehicle_getoff" })
                    Assert.IsNotNull(ContentAssets.Load<AudioClip>("audio/sfx/vehicles/" + cue), cue);
            }
            finally { UnityEngine.Object.DestroyImmediate(owner); }
        }

        [Test]
        public void TriggersControlTheBoardAndVerticalStickControlsOnlyWalking()
        {
            var map = GameplayInput.Map;
            bool enabled = map.enabled;
            var pad = InputSystem.AddDevice<Gamepad>();
            try
            {
                map.Enable();
                void Input(GamepadState state)
                {
                    InputSystem.QueueStateEvent(pad, state);
                    InputSystem.Update();
                }
                Input(default);
                Input(new GamepadState { leftStick = Vector2.up });
                Assert.That(GameplayInput.Movement().forward, Is.EqualTo(1));
                Assert.That(GameplayInput.Movement(vehicle: true).forward, Is.Zero);
                Input(new GamepadState { leftStick = Vector2.down, rightTrigger = 1 });
                Assert.That(GameplayInput.Movement(vehicle: true).forward, Is.EqualTo(1));
                Assert.That(GameplayInput.VehicleActionPressed(GameplayAction.Fire1), Is.False);
                Input(new GamepadState { leftStick = Vector2.left, leftTrigger = 1 });
                var input = GameplayInput.Movement(vehicle: true);
                Assert.That(input.side, Is.EqualTo(-1));
                Assert.That(input.forward, Is.EqualTo(-1));
            }
            finally
            {
                if (!enabled) map.Disable();
                InputSystem.RemoveDevice(pad);
            }
        }

        [TestCase(4, false)]
        [TestCase(15, true)]
        public void WheeledAutoRunKeepsGasAndSteeringAfterNeutral(int id, bool isometric)
        {
            var camera = new LegacyGameplayCameraInput();
            var prefs = new SettingsPreferences();
            prefs.Set("camera.secret", isometric);
            prefs.Apply();
            camera.Configure(prefs, ChatCommandCatalog.Developer);
            var profile = new MotionProfiles().For(id);
            float side = 0, gas = 0;
            bool running = camera.UpdateWorldAutoRun(false, true, 30, profile.Wheeled, ref side, ref gas);
            foreach (float steer in new[] { -1f, 0, .35f, -.75f, 1, 0 })
            {
                side = steer;
                gas = 0;
                running = camera.UpdateWorldAutoRun(running, false, 40, profile.Wheeled, ref side, ref gas);
                Assert.True(running);
                Assert.AreEqual(steer, side);
                Assert.AreEqual(1, gas);
            }
            gas = -1;
            Assert.False(camera.UpdateWorldAutoRun(true, false, 40, profile.Wheeled, ref side, ref gas));
            Assert.AreEqual(-1, gas);
            side = 1;
            gas = 0;
            Assert.False(camera.UpdateWorldAutoRun(true, true, 40, profile.Wheeled, ref side, ref gas));
            Assert.False(camera.UpdateWorldAutoRun(true, false, 40, false, ref side, ref gas), "On foot or on a board");
        }

        [TestCase(true)]
        [TestCase(false)]
        public void IdleBrakeWithinDeadzoneDoesNotBlockVehicleStart(bool keyboard)
        {
            var map = GameplayInput.Map;
            bool enabled = map.enabled;
            var keys = InputSystem.AddDevice<Keyboard>();
            GameplayInput.TrackGamepads();
            var pad = InputSystem.AddDevice<Gamepad>();
            try
            {
                map.Enable();
                float idle = InputSystem.settings.defaultDeadzoneMin * .8f;
                InputSystem.QueueStateEvent(pad, new GamepadState { rightTrigger = 1 });
                InputSystem.Update();
                Assert.That(GameplayInput.Movement(vehicle: true).forward, Is.Zero, "Wait for neutral on connect");

                InputSystem.QueueStateEvent(pad, new GamepadState { leftTrigger = idle });
                InputSystem.Update();
                Assert.That(GameplayInput.ActivePad, Is.SameAs(pad));
                Assert.That(GameplayInput.Movement(vehicle: true).forward, Is.Zero, "Idle brake");

                if (keyboard) InputSystem.QueueStateEvent(keys, new KeyboardState(Key.W));
                else InputSystem.QueueStateEvent(pad, new GamepadState { leftTrigger = idle, rightTrigger = 1 });
                InputSystem.Update();
                var input = GameplayInput.Movement(vehicle: true);
                Assert.That(input.forward, Is.EqualTo(1));
                var motion = new PersonalVehicleMotion();
                var velocity = motion.Drive(input.side, input.forward, 0, 9, true, 1f / 60,
                    Vector3.up, false, false, 7.2f, 5, new MotionProfile(), false);
                Assert.That(velocity.z, Is.Positive);

                InputSystem.QueueStateEvent(pad, new GamepadState { leftTrigger = 1, rightTrigger = keyboard ? 0 : 1 });
                InputSystem.Update();
                Assert.That(GameplayInput.Movement(vehicle: true).forward, Is.EqualTo(-1), "Brake overrides gas");
            }
            finally
            {
                if (!enabled) map.Disable();
                InputSystem.RemoveDevice(pad);
                GameplayInput.StopTrackingGamepads();
                InputSystem.RemoveDevice(keys);
            }
        }

        [Test]
        public void MotionProfilesRoundTripIndependentOverridesAndRejectInvalidData()
        {
            var profiles = new MotionProfiles();
            var source = profiles.For(1);
            source.Set(MotionField.TopSpeed, 1900);
            source.Set(MotionField.FallAcceleration, -100);
            source.Set(MotionField.CanJump, 0);
            source.Set(MotionField.AirActivation, 0);
            Assert.AreEqual(VehicleCollisionReaction.Stop, source.CollisionReaction);
            source.Set(MotionField.CollisionReaction, (int)VehicleCollisionReaction.ReflectAndTurn);
            source.Set(MotionField.CollisionPenalty, 37.5f);
            source.Set(MotionField.PostCollisionDuration, 2.5f);
            source.Set(MotionField.PostCollisionPenalty, 80);
            source.Set(MotionField.VehicleClass, (int)VehicleClass.OffRoad);
            profiles.For(4).CopyFrom(source);
            source.Reset(MotionField.TopSpeed);
            source.Reset(MotionField.CollisionReaction);
            profiles.For(0).Set(MotionField.WalkUphill, 33);
            MotionProfiles Read(string text) => MotionProfiles.Parse(text, new[] { 1, 4 });
            var restored = Read(profiles.Serialize());
            Assert.AreEqual(1000, restored.For(1).Get(MotionField.TopSpeed, 1000));
            Assert.AreEqual(1900, restored.For(4).Get(MotionField.TopSpeed));
            Assert.AreEqual(-100, restored.For(4).Get(MotionField.FallAcceleration));
            Assert.AreEqual(0, restored.For(4).Get(MotionField.CanJump));
            Assert.AreEqual(0, restored.For(4).Get(MotionField.AirActivation));
            Assert.Throws<System.IO.InvalidDataException>(() => Read("{'4':{'AirActivation':2}}"));
            Assert.AreEqual(VehicleCollisionReaction.Stop, restored.For(1).CollisionReaction);
            Assert.AreEqual(VehicleCollisionReaction.ReflectAndTurn, restored.For(4).CollisionReaction);
            Assert.AreEqual(37.5f, restored.For(4).Get(MotionField.CollisionPenalty));
            Assert.AreEqual(2.5f, restored.For(4).Get(MotionField.PostCollisionDuration));
            Assert.AreEqual(80, restored.For(4).Get(MotionField.PostCollisionPenalty));
            Assert.AreEqual(VehicleClass.OffRoad, restored.For(4).Class);
            Assert.AreEqual(33, restored.For(0).Get(MotionField.WalkUphill));
            Assert.Throws<System.IO.InvalidDataException>(() => Read("{'0':{'CollisionReaction':0}}"));
            Assert.Throws<System.IO.InvalidDataException>(() => Read("{'1':{'CollisionReaction':4}}"));
            Assert.Throws<System.IO.InvalidDataException>(() => Read("{'1':{'CollisionReaction':1.5}}"));
            Assert.Throws<System.IO.InvalidDataException>(() => Read("{'1':{'CollisionPenalty':100.1}}"));
            Assert.Throws<System.IO.InvalidDataException>(() => Read("{'1':{'Drift':101}}"));
            Assert.Throws<System.IO.InvalidDataException>(() => Read("{'1':{'VehicleClass':1.5}}"));
            Assert.Throws<System.IO.InvalidDataException>(() => Read("{'1':{'PostCollisionPenalty':101}}"));
            Assert.Throws<System.IO.InvalidDataException>(() => Read("{'1':{'PostCollisionDuration':-2}}"));
            Assert.Throws<System.IO.InvalidDataException>(() => Read("{'0':{'CanJump':1}}"));
            Assert.Throws<System.IO.InvalidDataException>(() => Read("{'4':{'Rate500':0}}"));
            Assert.Throws<System.IO.InvalidDataException>(() => Read("{'3':{'TopSpeed':900}}"));
            Assert.Throws<System.IO.InvalidDataException>(() => Read("{'1':{'VehicleType':4}}"));
            Assert.Throws<System.IO.InvalidDataException>(() => Read("{'1':{'TurnLossPercent':100.1}}"));
            var old = Read("{'1':{'DownhillBonus':20,'TurnLoss':90,'TopSpeed':1500}}");
            Assert.That(old.For(1).Get(MotionField.DownhillBonusClasses), Is.EqualTo(300).Within(.001f));
            Assert.That(Read(old.Serialize()).For(1).Get(MotionField.TurnLossPercent), Is.EqualTo(9).Within(.001f));
            Assert.Throws<System.IO.InvalidDataException>(() => Read("{'1':{'TurnLoss':5,'TurnLossPercent':7}}"));
        }

        [Test]
        public void VehicleAccelerationSplitsAtEveryBandAndClipsAtTheSelectedMaximum()
        {
            var profile = new MotionProfile();
            profile.Set(MotionField.Rate0, 1000);
            profile.Set(MotionField.Rate500, 500);
            profile.Set(MotionField.Rate1000, 250);
            profile.Set(MotionField.Rate1500, 125);
            Assert.That(profile.Accelerate(0, 750, .75f), Is.EqualTo(625));
            Assert.That(profile.Accelerate(0, 750, 3), Is.EqualTo(750));
            Assert.That(profile.Accelerate(0, 1800, 4.5f), Is.EqualTo(1625));
            Assert.That(MotionProfile.LastBandSpan(1800) / profile.BandRate(3, 1800), Is.EqualTo(2.4f));
            Assert.That(profile.Accelerate(0, 1800, 10), Is.EqualTo(1800));
            Assert.That(MotionProfile.LastBandSpan(1400), Is.Zero);
        }

        [Test]
        public void VehicleBonusesDoNotEnableAnAccelerationBandAboveTheRatedMaximum()
        {
            var profile = new MotionProfile();
            profile.Set(MotionField.Rate0, 500);
            profile.Set(MotionField.Rate500, 500);
            profile.Set(MotionField.Rate1000, .1f);
            profile.Set(MotionField.RunBonus, 20);
            var motion = new PersonalVehicleMotion();
            var normal = (Vector3.up + Vector3.forward).normalized;
            for (int i = 0; i < 108; i++)
                motion.Drive(0, 1, 0, 9, true, 1f / 60, normal, false, true, 0, 5, profile, false);
            Assert.That(motion.Momentum.z, Is.EqualTo(9 * 1.2f * 1.2f).Within(.001f));
            profile.Set(MotionField.JumpPenalty, 100);
            var jump = motion.Drive(0, 1, 0, 9, false, .1f, Vector3.up, true, true, 0, 5, profile, false);
            Assert.That(jump, Is.EqualTo(Vector3.zero));
        }

        [TestCase(0)]
        [TestCase(-1)]
        public void ReducedVehicleMaximumAppliesWhileCoastingOrBraking(int pedal)
        {
            var motion = new PersonalVehicleMotion();
            motion.Reset(Vector3.forward * 15);
            var movement = motion.Drive(0, pedal, 0, 7, true, .1f, Vector3.up, false, false, 0, 5, new MotionProfile(), false);
            Assert.That(movement.z, Is.GreaterThan(0).And.LessThanOrEqualTo(7));
        }

        [Test]
        public void BrakeRequiresANewPressAtRestToReverseWithoutRotating()
        {
            var motion = new PersonalVehicleMotion();
            var profile = new MotionProfile();
            profile.Set(MotionField.Rate0, 500);
            profile.Set(MotionField.Brake, 1000);
            Vector3 Drive(float pedal, float yaw) => motion.Drive(0, pedal, yaw, 10, true, .1f,
                Vector3.up, false, false, 7.2f, 5, profile, false);
            Assert.That(Drive(1, 90).x, Is.EqualTo(.5f).Within(.0001f));
            Assert.That(Drive(1, 180).x, Is.EqualTo(1).Within(.0001f));
            Assert.That(Drive(-1, 45).magnitude, Is.LessThan(.0001f));
            Assert.That(Drive(-1, 0), Is.EqualTo(Vector3.zero));
            Assert.That(Drive(0, 0), Is.EqualTo(Vector3.zero));
            Assert.That(Drive(-1, 0).x, Is.EqualTo(-.5f).Within(.0001f));
            Assert.That(motion.Heading, Is.EqualTo(90));
            Assert.That(motion.Travel, Is.EqualTo(-1));
            Assert.That(Drive(1, 0), Is.EqualTo(Vector3.zero));
            Assert.That(Drive(1, 0).z, Is.GreaterThan(0));
        }

        [TestCase(30)]
        [TestCase(60)]
        [TestCase(120)]
        public void CoastTakesTwiceTheBrakeTime(int fps)
        {
            var motion = new PersonalVehicleMotion();
            var profile = new MotionProfile();
            profile.Set(MotionField.Brake, 1000);
            int UntilStopped(float pedal)
            {
                motion.Reset(Vector3.forward * 5);
                for (int i = 1; i <= 2 * fps; i++)
                    if (motion.Drive(0, pedal, 0, 10, true, 1f / fps, Vector3.up, false, false, 0, 5,
                        profile, false) == Vector3.zero) return i;
                return -1;
            }
            Assert.AreEqual(fps / 2, UntilStopped(-1));
            Assert.AreEqual(fps, UntilStopped(0));
        }

        [TestCase(1, 0, true)]
        [TestCase(38, 0, true)]
        [TestCase(4, 1, false)]
        [TestCase(16, 2, true)]
        [TestCase(15, 3, false)]
        public void StationarySteeringAndLaunchRespectTheVehicleType(int id, int type, bool cameraStart)
        {
            var profile = new MotionProfiles().For(id);
            Assert.AreEqual(type, (int)profile.VehicleType);
            var motion = new PersonalVehicleMotion();
            Vector3 Drive(float side, float pedal) => motion.Drive(side, pedal, 90, 10, true, .1f,
                Vector3.up, false, false, 0, 5, profile, false);
            Assert.That(Drive(-1, 0), Is.EqualTo(Vector3.zero));
            float ramp = profile.VehicleType == VehicleMotionType.Car ? .35f : .22f;
            float firstTurn = cameraStart ? 13.5f : 13.5f * .05f / ramp;
            Assert.That(motion.Heading, Is.EqualTo(360 - firstTurn).Within(.001f));
            Assert.That(Drive(1, 0), Is.EqualTo(Vector3.zero));
            if (!cameraStart)
            {
                Assert.That(motion.Heading, Is.EqualTo(360 - 2 * firstTurn).Within(.001f));
                Drive(1, 0);
                float release = motion.Heading;
                Drive(0, 0);
                Assert.That(motion.Heading, Is.EqualTo(release), "A short turn ends on release.");
            }
            else Assert.That(Mathf.DeltaAngle(0, motion.Heading), Is.EqualTo(0).Within(.001f));
            motion.Reset();
            var launch = Drive(0, 1);
            Assert.That(cameraStart ? launch.x : launch.z, Is.GreaterThan(0));
            Assert.That(motion.Heading, Is.EqualTo(cameraStart ? 90 : 0));
        }

        [TestCase(0)]
        [TestCase(100)]
        public void InstantTurnKeepsMomentumAndAddsOnlyNewThrustInTheNewDirection(int drift)
        {
            var motion = new PersonalVehicleMotion();
            var profile = new MotionProfile();
            profile.Set(MotionField.InstantTurn, 1);
            profile.Set(MotionField.Brake, 1000);
            profile.Set(MotionField.Drift, drift);
            profile.Set(MotionField.AirSteering, 0);
            profile.Set(MotionField.Rate500, 100);
            motion.Reset(Vector3.forward * 10);
            Vector3 Drive(float side, float pedal, float yaw = 0) =>
                motion.Drive(side, pedal, yaw, 10, true, .1f, Vector3.up, false, false, 0, 5, profile, false);
            var coast = Drive(1, 0);
            Assert.That(motion.Heading, Is.EqualTo(90));
            Assert.That(coast, Is.EqualTo(Vector3.forward * 9.5f));
            Assert.That(Drive(1, 0), Is.EqualTo(Vector3.forward * 9));
            var push = Drive(0, 1);
            Assert.That(push.x, Is.EqualTo(.1f).Within(.001f));
            Assert.That(push.z, Is.EqualTo(9).Within(.001f));
            Drive(-1, 1, 15);
            Assert.That(motion.Heading, Is.EqualTo(330).Within(.001f));
            motion.Drive(1, 1, 270, 10, false, .1f, Vector3.up, true, false, 7.2f, 5, profile, false);
            Assert.That(motion.Heading, Is.EqualTo(330).Within(.001f));
        }

        [TestCase(30)]
        [TestCase(60)]
        [TestCase(120)]
        public void InstantTurnSmoothlyFacesTheNewHeadingAcrossNorthWithoutRedirectingTheCoast(int fps)
        {
            var profile = new MotionProfile();
            profile.Set(MotionField.InstantTurn, 1);
            profile.Set(MotionField.Brake, 0);
            var motion = new PersonalVehicleMotion();
            motion.Reset(Vector3.forward * 10, 350, true);
            float facing = motion.Heading;
            for (int i = 0; i < fps / 2; i++)
            {
                var coast = motion.Drive(i == 0 ? 1 : 0, 0, 350, 10, true, 1f / fps,
                    Vector3.up, false, false, 0, 5, profile, false);
                Assert.That(motion.Heading, Is.EqualTo(80).Within(.001f));
                Assert.That(coast, Is.EqualTo(Vector3.forward * 10));
                float next = motion.Facing(facing, profile, 1f / fps);
                Assert.That(Mathf.DeltaAngle(facing, next), Is.EqualTo(180f / fps).Within(.001f));
                facing = next;
            }
            Assert.That(Mathf.DeltaAngle(facing, motion.Heading), Is.EqualTo(0).Within(.001f));
            profile.Set(MotionField.InstantTurn, 0);
            Assert.That(motion.Facing(350, profile, 1f / fps), Is.EqualTo(motion.Heading));
        }

        [TestCase(0, 90, 0)]
        [TestCase(2, 90, 0)]
        [TestCase(1, 45, 0)]
        [TestCase(3, 45, 0)]
        [TestCase(1, 46, 4)]
        [TestCase(3, 46, 8)]
        [TestCase(1, 90, 6)]
        [TestCase(3, 90, 11)]
        [TestCase(1, 165, 8)]
        [TestCase(3, 165, 15)]
        public void SharpTurnsChangeCourseOnlyAfterReleaseThenRecoverTheHeading(int type, int angle, int extra)
        {
            var profile = new MotionProfile((VehicleMotionType)type);
            profile.Set(MotionField.InstantTurn, 1);
            profile.Set(MotionField.Brake, 0);
            var motion = new PersonalVehicleMotion();
            motion.Reset(Vector3.forward * 10);
            void Drive(float side) => motion.Drive(side, 0, 90 - angle, 10, true, 1f / 60,
                Vector3.up, false, false, 0, 5, profile, false);
            for (int i = 0; i < 30; i++) Drive(-1);
            Assert.That(motion.Heading, Is.EqualTo(360 - angle).Within(.001f));
            float release = motion.Heading;
            Drive(0);
            if (extra != 0) Assert.That(release - motion.Heading, Is.InRange(.01f, extra - .01f));
            for (int i = 1; i < 6; i++) Drive(0);
            Assert.That(release - motion.Heading, Is.EqualTo(extra).Within(.001f));
            float Course() => Vector3.SignedAngle(Vector3.forward, motion.Momentum, Vector3.up);
            if (extra != 0) Assert.That(Mathf.DeltaAngle(release, Course()), Is.LessThan(-1));
            Drive(0);
            if (extra != 0) Assert.That(release - motion.Heading, Is.InRange(.01f, extra - .01f));
            for (int i = 0; i < 20; i++) Drive(0);
            Assert.That(motion.Heading, Is.EqualTo(release).Within(.001f));
            if (profile.Wheeled)
            {
                Assert.That(Mathf.DeltaAngle(Course(), motion.Heading), Is.EqualTo(0).Within(.1f));
            }
            else Assert.That(motion.Momentum.normalized, Is.EqualTo(Vector3.forward));
        }

        [TestCase(1)]
        [TestCase(3)]
        public void FasterPoweredCornersSlipMoreAndRecoverWhenSteeringStops(int type)
        {
            var profile = new MotionProfile((VehicleMotionType)type);
            profile.Set(MotionField.Brake, 0);
            profile.Set(MotionField.InstantTurn, 1);
            float Slip(float speed, float gas)
            {
                var motion = new PersonalVehicleMotion();
                motion.Reset(Vector3.forward * speed);
                // Both inputs produce the same 45-degree change in facing.
                motion.Drive(1, gas, gas == 0 ? -45 : 0, 10, true, .1f, Vector3.up, false, false, 0, 5, profile, false);
                float Difference() => Mathf.Abs(Mathf.DeltaAngle(motion.Heading,
                    Vector3.SignedAngle(Vector3.forward, motion.Momentum, Vector3.up)));
                float slip = Difference();
                Assert.That(slip, Is.InRange(.01f, 44.99f));
                motion.Drive(0, 0, 0, 10, true, .1f, Vector3.up, false, false, 0, 5, profile, false);
                Assert.That(Difference(), Is.LessThan(slip));
                return slip;
            }
            Assert.Greater(Slip(10, 1), Slip(2, 1));
            Assert.Greater(Slip(10, 1), Slip(10, 0));
        }

        [TestCase(1)]
        [TestCase(3)]
        public void AClimbThatExactlyCancelsTheSpeedLimitReversesTheApproach(int type)
        {
            var profile = new MotionProfile((VehicleMotionType)type);
            var motion = new PersonalVehicleMotion();
            var normal = (Vector3.up + Vector3.back + Vector3.left * .5f).normalized;
            motion.Reset(Vector3.forward * 3);
            Vector3 Drive(float pedal) =>
                motion.Drive(0, pedal, 0, 10, true, .1f, normal, false, false, 10, 5, profile, false);
            Assert.That(Drive(1), Is.EqualTo(Vector3.zero));
            Assert.That(Drive(1), Is.EqualTo(Vector3.back * .5f));
            Assert.That(Drive(0), Is.EqualTo(Vector3.back));
            Assert.AreEqual(-1, motion.Travel);
            Assert.That(Drive(-1), Is.EqualTo(Vector3.zero));
            Assert.That(Drive(-1), Is.EqualTo(Vector3.zero));
        }

        [TestCase(30, 20)]
        [TestCase(120, 20)]
        [TestCase(60, 100)]
        public void TurnLossUsesSecondsNotSteeringAngle(int fps, float percent)
        {
            var profile = new MotionProfile();
            profile.Set(MotionField.Brake, 0);
            profile.Set(MotionField.TurnLossPercent, percent);
            foreach (float gas in new[] { 0f, 1f })
            foreach (float side in new[] { -.5f, 1 })
            {
                var motion = new PersonalVehicleMotion();
                motion.Reset(Vector3.forward * 10);
                for (int i = 0; i < fps; i++)
                    motion.Drive(side, gas, 0, 10, true, 1f / fps, Vector3.up, false, false, 0, 5, profile, false);
                Assert.That(motion.Momentum.magnitude, Is.EqualTo(10 * (1 - percent / 100)).Within(.001f));
            }
        }

        [TestCase(30, 3, .35f)]
        [TestCase(60, 3, .35f)]
        [TestCase(120, 3, .35f)]
        [TestCase(30, 1, .22f)]
        [TestCase(120, 1, .22f)]
        public void ContinuousSteeringSettlesAfterReleaseWithoutDriftingTheHeading(int fps, int type, float ramp)
        {
            var profile = new MotionProfile((VehicleMotionType)type);
            var motion = new PersonalVehicleMotion();
            void Drive(float side) => motion.Drive(side, 0, 0, 10, true, 1f / fps,
                Vector3.up, false, false, 0, 5, profile, false);
            for (int i = 0; i < fps * 2 / 3; i++) Drive(1);
            float release = 90 - 135 * ramp * .5f;
            Assert.AreEqual(release, motion.Heading, .001f);
            for (int i = 0; i < fps / 10; i++) Drive(0);
            Assert.AreEqual(release + (type == 3 ? 9 : 5), motion.Heading, .001f);
            for (int i = 0; i < fps / 4; i++) Drive(0);
            Assert.AreEqual(release, motion.Heading, .001f);
            Assert.AreEqual(Vector3.zero, motion.Momentum);
        }

        [Test]
        public void NewSteeringTakesOverMidRecoveryAcrossNorth()
        {
            var profile = new MotionProfile(VehicleMotionType.Car);
            profile.Set(MotionField.InstantTurn, 1);
            var motion = new PersonalVehicleMotion();
            motion.Reset(heading: 268);
            void Drive(float side, float yaw) => motion.Drive(side, 0, yaw, 10, true, .1f,
                Vector3.up, false, false, 0, 5, profile, false);
            Drive(1, 268);
            Drive(0, 268);
            Assert.That(motion.Heading, Is.EqualTo(9).Within(.001f));
            Drive(-1, 85);
            for (int i = 0; i < 5; i++) Drive(0, 0);
            Assert.That(motion.Heading, Is.EqualTo(355).Within(.001f));
        }

        [Test]
        public void OrdinaryDriftKeepsTheOldCourseWhenGripIsZero()
        {
            var profile = new MotionProfile();
            profile.Set(MotionField.Drift, 100);
            var motion = new PersonalVehicleMotion();
            motion.Reset(Vector3.forward * 10);
            motion.Drive(1, 1, 0, 10, true, .1f, Vector3.up, false, false, 0, 5, profile, false);
            Assert.That(motion.Heading, Is.EqualTo(13.5f).Within(.001f));
            Assert.That(motion.Momentum.normalized, Is.EqualTo(Vector3.forward));
        }

        [TestCase(8)]
        [TestCase(15)]
        public void DownhillAddsTheSameNumberOfClassesAtAnySpeed(float speed)
        {
            var profile = new MotionProfile();
            profile.Set(MotionField.DownhillBonusClasses, 240);
            var motion = new PersonalVehicleMotion();
            var slope = (Vector3.up + Vector3.forward).normalized;
            var result = motion.Drive(0, 1, 0, speed, true, 10, slope, false, false, 0, 5, profile, false);
            Assert.That(result.z, Is.EqualTo(speed + 2.4f).Within(.001f));
        }

        [Test]
        public void SteeringFollowsLateralSpeedAndDisabledAirControlKeepsTheLaunchDirection()
        {
            var motion = new PersonalVehicleMotion();
            var profile = new MotionProfile();
            profile.Set(MotionField.AirSteering, 0);
            void Drive(float side, bool flying) =>
                motion.Drive(side, 1, 90, 10, !flying, .1f, Vector3.up, flying, false, 0, 5, profile, false);
            Drive(1, true);
            Assert.That(motion.Momentum, Is.EqualTo(Vector3.zero));
            motion.Reset(Vector3.forward * 5);
            Drive(1, false);
            Assert.That(motion.Heading, Is.EqualTo(6.75f).Within(.001f));
            var launch = motion.Momentum.normalized;
            Drive(-1, true);
            Assert.That(Vector3.Distance(launch, motion.Momentum.normalized), Is.LessThan(.0001f));
            motion.Reset(Vector3.forward * 10);
            Drive(.5f, false);
            Assert.That(motion.Heading, Is.EqualTo(6.75f).Within(.001f));
        }

        [Test]
        public void UniformInclineIsSmoothButAStepOrChangeOfNormalIsRough()
        {
            var normal = (Vector3.up + Vector3.forward).normalized;
            var center = new RaycastHit { point = new Vector3(3, 5, 1), normal = normal };
            var sample = new RaycastHit { point = center.point + new Vector3(0, -.5f, .5f), normal = normal };
            Assert.IsFalse(WorldStreamer.UnevenVehicleContact(center, sample));
            sample.point += Vector3.up * .1f;
            Assert.IsTrue(WorldStreamer.UnevenVehicleContact(center, sample));
            sample.point = center.point + Vector3.right * .3f;
            sample.normal = Vector3.up;
            Assert.IsTrue(WorldStreamer.UnevenVehicleContact(center, sample));
        }

        [Test]
        public void SlopeThresholdControlsTiltSpeedAndRollingFromRestTogether()
        {
            var motion = new PersonalVehicleMotion();
            var profile = new MotionProfile();
            profile.Set(MotionField.SlopeAngle, 22.5f);
            profile.Set(MotionField.Resistance, 9);
            float Drive(float angle, float pedal)
            {
                motion.Reset();
                var normal = Quaternion.Euler(angle, 0, 0) * Vector3.up;
                return motion.Drive(0, pedal, 0, 10, true, 5, normal, false, false, 2, 5, profile, false).z;
            }
            Assert.That(Drive(22, 1), Is.EqualTo(10).Within(.001f));
            Assert.That(motion.GroundNormal, Is.EqualTo(Vector3.up));
            Assert.That(Drive(22, 0), Is.Zero);
            Assert.That(Drive(22.5f, 1), Is.EqualTo(11).Within(.001f));
            Assert.That(Vector3.Angle(motion.GroundNormal, Vector3.up), Is.EqualTo(22.5f).Within(.001f));
            Assert.That(Drive(22.5f, 0), Is.EqualTo(11).Within(.001f));
        }

        [Test]
        public void RoughGroundAndPassiveRollingRespectTheConfiguredThresholds()
        {
            var motion = new PersonalVehicleMotion();
            var profile = new MotionProfile();
            profile.Set(MotionField.Roughness, 100);
            var slope = (Vector3.up + Vector3.forward).normalized;
            float Drive(Vector3 normal, bool rough, float pedal = 1)
            {
                motion.Reset();
                return motion.Drive(0, pedal, 0, 10, true, 5, normal, false, false, 2, 5, profile, rough).z;
            }
            Assert.That(Drive(slope, false), Is.EqualTo(12).Within(.0001f));
            Assert.That(Drive(slope, true), Is.EqualTo(10).Within(.0001f));
            Assert.That(Drive(Vector3.up - Vector3.forward, true), Is.EqualTo(6).Within(.0001f));
            profile.Set(MotionField.Resistance, 21);
            Assert.That(Drive(slope, false, 0), Is.Zero);
            profile.Set(MotionField.Resistance, 20);
            Assert.That(Drive(slope, false, 0), Is.GreaterThan(0));
            profile.Set(MotionField.Resistance, 19);
            Assert.That(Drive(slope, false, 0), Is.GreaterThan(0));
            Assert.That(Drive(slope, true, 0), Is.Zero);
            for (int i = 0; i < 60; i++)
                motion.Drive(0, 0, 0, 10, true, 1f / 60, slope, false, false, 2, 5, profile, false);
            Assert.That(motion.Momentum.z, Is.EqualTo(5).Within(.001f));
        }

        [Test]
        public void OnFootSlopesAndFallBonusAreDirectional()
        {
            var profile = new MotionProfile();
            profile.Set(MotionField.WalkUphill, 40);
            profile.Set(MotionField.WalkDownhill, 20);
            profile.Set(MotionField.WalkUphillAngle, 30);
            var incline = new Vector3(0, 1, Mathf.Tan(22.5f * Mathf.Deg2Rad)).normalized;
            Assert.That(profile.OnFootScale(incline, Vector3.back), Is.EqualTo(1));
            Assert.That(profile.OnFootScale(incline, Vector3.forward), Is.EqualTo(1.1f).Within(.0001f));
            Assert.That(profile.OnFootScale(incline, Vector3.right), Is.EqualTo(1));
            Assert.That(profile.OnFootScale(Vector3.up + Vector3.back, Vector3.forward), Is.EqualTo(.6f).Within(.0001f));
            Assert.That(NativePlayerMotor.AdvanceJump(4, .1f, -5), Is.EqualTo(3));
            Assert.That(NativePlayerMotor.AdvanceJump(-1, .1f, -5), Is.EqualTo(-1.5f));
            Assert.That(NativePlayerMotor.AdvanceJump(.5f, .1f, -5), Is.EqualTo(-.25f).Within(.0001f));
            Assert.That(NativePlayerMotor.AdvanceJump(.5f, .1f, 10), Is.EqualTo(-1f).Within(.0001f));
        }

        [Test]
        public void VehicleGradeFollowsTravelAndJumpPenaltyDoesNotStack()
        {
            var normal = (Vector3.up + Vector3.forward).normalized;
            var motion = new PersonalVehicleMotion();
            Assert.That(motion.Step(0, 1, 0, 10, true, 1, normal).z, Is.EqualTo(10 * 1.2f * 1.35f).Within(.0001f));
            Assert.That(motion.Step(0, 1, 180, 10, true, 1, normal).z, Is.EqualTo(-(10 - 7.2f) * 1.35f).Within(.0001f));
            Assert.That(motion.Step(1, 0, 0, 10, true, 1, normal, egg: true).x, Is.EqualTo(10 * 1.1f * .9f).Within(.0001f));
            motion.Reset(Vector3.forward * 10);
            for (int i = 0; i < 12; i++)
                motion.Step(0, 0, 0, 10, false, 1f / 60, Vector3.up, jumping: true);
            Assert.That(motion.Momentum.z, Is.EqualTo(9 * Mathf.Pow(.997f, 12)).Within(.0001f));
            var buff = new BuffState();
            buff.Apply(new BuffUpdate { Id = 1, Source = 3, Operation = 1, Condition = 1 }, 0);
            Assert.IsTrue(buff.FromEgg(1));
            buff.Apply(new BuffUpdate { Id = 1, Source = 1, Operation = 3, Condition = 1 }, 1);
            Assert.IsFalse(buff.FromEgg(1));
        }

        [Test]
        public void UphillPenaltySubtractsTheSameSpeedFromEveryBoardAndScalesWithGrade()
        {
            float Speed(float speed, float degrees, float penalty)
            {
                var motion = new PersonalVehicleMotion();
                var normal = Quaternion.Euler(-degrees, 0, 0) * Vector3.up;
                for (int i = 0; i < 240; i++)
                    motion.Step(0, 1, 0, speed, true, 1f / 60, normal, uphillPenalty: penalty, rollbackAcceleration: 0);
                return motion.Momentum.z / 1.35f;
            }
            Assert.That(Speed(9, 45, 7.2f), Is.EqualTo(1.8f).Within(.001f));
            Assert.That(Speed(12, 45, 7.2f), Is.EqualTo(4.8f).Within(.001f));
            Assert.That(Speed(9, 22.5f, 7.2f), Is.EqualTo(5.4f).Within(.001f));
            Assert.That(Speed(9, 45, 0), Is.EqualTo(9).Within(.001f));
            Assert.That(Speed(9, 45, 9), Is.EqualTo(0).Within(.001f));
            Assert.That(Speed(9, 0, 20), Is.EqualTo(9).Within(.001f));
        }

        [TestCase(30, 12)] [TestCase(60, 12)] [TestCase(120, 12)] [TestCase(60, 9)]
        public void ImpassableClimbStopsThenAcceleratesDownhillDespiteHeldForward(int fps, float penalty)
        {
            var motion = new PersonalVehicleMotion();
            motion.Reset(Vector3.forward * 8);
            var normal = (Vector3.up + Vector3.back).normalized;
            Vector3 Step(float forward) => motion.Step(0, forward, 0, 9, true, 1f / fps, normal,
                uphillPenalty: penalty, rollbackAcceleration: 4);
            Assert.That(Step(1), Is.EqualTo(Vector3.zero));
            for (int i = 0; i < fps; i++) Step(1);
            Assert.That(motion.Momentum.z, Is.EqualTo(-4f).Within(.001f));
            for (int i = 0; i < fps; i++) Step(0);
            Assert.That(motion.Momentum.z, Is.EqualTo(-8f).Within(.001f));
            for (int i = 0; i < 3 * fps; i++) Step(1);
            Assert.That(motion.Momentum.z, Is.EqualTo(-10.8f).Within(.001f));
            motion.Reset();
            Assert.That(Step(0), Is.EqualTo(Vector3.zero));
            Assert.That(motion.Step(0, 1, 0, 9, true, .1f, Vector3.up).z, Is.GreaterThan(0));
        }

        [TestCase(30)] [TestCase(60)] [TestCase(120)] [TestCase(240)]
        public void MountInheritsHorizontalSpeedAndCoastsEquallyAcrossFrameRates(int fps)
        {
            var motion = new PersonalVehicleMotion();
            motion.Reset(new Vector3(0, 3, 8));
            Assert.That(motion.Momentum, Is.EqualTo(Vector3.forward * 8));
            for (int i = 0; i < fps; i++) motion.Step(0, 0, 0, 7.5f, true, 1f / fps);
            float coast = 8 * Mathf.Pow(.98f, 60);
            Assert.That(motion.Momentum.z, Is.EqualTo(coast).Within(.0001f));
            for (int i = 0; i < fps; i++) motion.Step(0, 0, 0, 7.5f, false, 1f / fps);
            Assert.That(motion.Momentum.z, Is.EqualTo(coast * Mathf.Pow(.997f, 60)).Within(.0001f));
        }

        [TestCase(0, 1, 1.35f)] [TestCase(0, -1, .54f)] [TestCase(1, 1, 1.215f)] [TestCase(1, 0, .9f)]
        public void NativeVehicleAccelerationReachesDirectionalCapsAndCoastsPerFrame(float side, float forward, float multiplier)
        {
            var motion = new PersonalVehicleMotion();
            var first = motion.Step(side, forward, 0, 7.5f, true, 1f / 60);
            Assert.That(first.magnitude, Is.GreaterThan(0).And.LessThan(7.5f * multiplier));
            Vector3 last = first;
            for (int i = 0; i < 600; i++) last = motion.Step(side, forward, 0, 7.5f, true, 1f / 60);
            Assert.That(last.magnitude, Is.EqualTo(7.5f * multiplier).Within(.001));
            var coast = motion.Step(0, 0, 0, 7.5f, true, 1f / 60);
            Assert.That(coast.magnitude, Is.EqualTo(last.magnitude * .98f).Within(.00001));
            var air = motion.Step(0, 0, 0, 7.5f, false, 1f / 60);
            Assert.That(air.magnitude, Is.EqualTo(coast.magnitude * .997f).Within(.00001));
            motion.Reset(); Assert.AreEqual(Vector3.zero, motion.Momentum);
        }
        [TestCase(4, .68f, 1.63f)]
        [TestCase(15, 2.72f, 3.55f)]
        public void VehicleFootprintComesFromTheChassisBeforeExhaust(int id, float width, float length)
        {
            MountedEntry(1, id, out var character);
            var owner = new GameObject("Vehicle footprint");
            try
            {
                owner.transform.rotation = Quaternion.Euler(0, 47, 0);
                var avatar = owner.AddComponent<NativeAvatarPreview>();
                avatar.Apply(character);
                Assert.True(avatar.SetPersonalVehicle(id), avatar.LastError);
                Assert.That(avatar.VehicleBounds.size.x, Is.EqualTo(width).Within(.04f));
                Assert.That(avatar.VehicleBounds.size.z, Is.EqualTo(length).Within(.04f));
                Assert.True(avatar.SetPersonalVehicle(0));
                Assert.AreEqual(Vector3.zero, avatar.VehicleBounds.size);
            }
            finally { UnityEngine.Object.DestroyImmediate(owner); }
        }

        [TestCase(0, 1f)]
        [TestCase(90, 2f)]
        public void ChassisStopsBeforeTheCapsuleAndReleasesItOnFoot(float yaw, float travel)
        {
            var root = new GameObject("Vehicle course");
            try
            {
                root.transform.position = Vector3.up * 1000;
                var floor = root.AddComponent<BoxCollider>();
                floor.center = Vector3.down;
                floor.size = new Vector3(12, 2, 12);
                var wall = root.AddComponent<BoxCollider>();
                wall.center = new Vector3(0, 2, 3.5f);
                wall.size = new Vector3(12, 4, 1);
                var trigger = root.AddComponent<BoxCollider>();
                trigger.center = new Vector3(0, 2, 2.5f);
                trigger.isTrigger = true;
                var motor = new GameObject("Driver").AddComponent<CharacterController>();
                motor.transform.SetParent(root.transform, false);
                motor.transform.rotation = Quaternion.Euler(0, yaw, 0);
                NativePlayerMotor.Configure(motor);
                var vehicle = new PersonalVehicleMotion();
                var profile = new MotionProfile(VehicleMotionType.Car);
                var speed = Vector3.forward * 40;
                vehicle.Reset(speed, yaw, true);
                vehicle.FitBody(motor, motor.transform, new Bounds(Vector3.zero, new Vector3(2, 1, 4)), 2, true);
                Physics.SyncTransforms();
                float vertical = 0, age = 0;
                var flags = NativePlayerMotor.Step(motor, speed, ref vertical, ref age, .1f, false, false, vehicle: vehicle);
                Assert.True((flags & CollisionFlags.Sides) != 0);
                Assert.True(vehicle.ResolveImpact(profile));
                Assert.That(motor.transform.localPosition.z, Is.EqualTo(travel - motor.skinWidth).Within(.01f));
                Assert.True(NativePlayerMotor.IsGrounded(motor, vertical));
                vehicle.ReleaseBody();
                Assert.False(motor.GetComponent<BoxCollider>().enabled);
                NativePlayerMotor.Step(motor, speed, ref vertical, ref age, .1f, false, false);
                Assert.That(motor.transform.localPosition.z, Is.InRange(2.6f, 2.8f));
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }

        [TestCase(1.9f, 2.2f)]
        [TestCase(2.4f, 2.4f)]
        public void ChassisFollowsOffsetFootSocketAndEnclosesRider(float riderHeight, float top)
        {
            var root = new GameObject("Offset garage");
            try
            {
                root.transform.SetPositionAndRotation(Vector3.up * 1000, Quaternion.Euler(0, 47, 0));
                var wall = root.AddComponent<BoxCollider>();
                wall.center = new Vector3(2.5f, 2, 0);
                wall.size = new Vector3(1, 4, 10);
                var front = root.AddComponent<BoxCollider>();
                front.center = new Vector3(0, 2, 4.5f);
                front.size = new Vector3(10, 4, 1);
                var motor = new GameObject("Driver").AddComponent<CharacterController>();
                motor.transform.SetParent(root.transform, false);
                NativePlayerMotor.Configure(motor);
                var chassis = new GameObject("Vehicle").transform;
                chassis.SetParent(motor.transform, false);
                chassis.localPosition = new Vector3(.2f, .7f, .5f);
                var model = new Bounds(new Vector3(.15f, .8f, .1f), new Vector3(2, 1.4f, 4));
                var vehicle = new PersonalVehicleMotion();
                vehicle.FitBody(motor, chassis, model, riderHeight, true);
                Physics.SyncTransforms();
                var box = motor.GetComponent<BoxCollider>();
                Assert.That(box.center.y + box.size.y * .5f, Is.EqualTo(top).Within(.001f));
                var side = motor.transform.right * 3;
                var ahead = motor.transform.forward * 3;
                Assert.AreEqual(CollisionFlags.Sides, vehicle.SweepBody(motor, ref side));
                Assert.AreEqual(CollisionFlags.Sides, vehicle.SweepBody(motor, ref ahead));
                Assert.That(side.magnitude, Is.EqualTo(.65f - motor.skinWidth).Within(.01f));
                Assert.That(ahead.magnitude, Is.EqualTo(1.4f - motor.skinWidth).Within(.01f));
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }

        [Test]
        public void ChassisRespectsCornerClearanceDuringTurnsAndHeadroomDuringJumps()
        {
            var root = new GameObject("Tight garage");
            try
            {
                root.transform.position = Vector3.up * 1000;
                var wall = root.AddComponent<BoxCollider>();
                wall.center = new Vector3(1.7f, 2, 0);
                wall.size = new Vector3(1, 4, 10);
                var roof = root.AddComponent<BoxCollider>();
                roof.center = new Vector3(0, 2.6f, 1.8f);
                roof.size = Vector3.one;
                var motor = new GameObject("Driver").AddComponent<CharacterController>();
                motor.transform.SetParent(root.transform, false);
                NativePlayerMotor.Configure(motor);
                var vehicle = new PersonalVehicleMotion();
                var profile = new MotionProfile(VehicleMotionType.Scooter);
                vehicle.Reset(heading: 45);
                vehicle.FitBody(motor, motor.transform, new Bounds(Vector3.zero, new Vector3(2, 1, 4)), 2, true);
                Physics.SyncTransforms();
                float angle = vehicle.Facing(0, profile, .1f, motor);
                Assert.That(angle, Is.InRange(0, 6));
                Assert.AreEqual(angle, vehicle.Heading);
                float vertical = 5, age = 0;
                var flags = NativePlayerMotor.Step(motor, Vector3.zero, ref vertical, ref age, 1f / 60, false, true,
                    vehicle: vehicle);
                Assert.True((flags & CollisionFlags.Above) != 0);
                Assert.That(motor.transform.localPosition.y, Is.InRange(.055f, .09f));
                Assert.That(vertical, Is.LessThanOrEqualTo(0));
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }

        [TestCase(0)]
        [TestCase(50)]
        [TestCase(100)]
        public void EachImpactRestartsTheTimedAccelerationPenalty(float percent)
        {
            var root = new GameObject("Vehicle obstacle");
            try
            {
                var motor = root.AddComponent<CharacterController>();
                NativePlayerMotor.Configure(motor);
                var wall = new GameObject("Wall").AddComponent<BoxCollider>();
                wall.transform.SetParent(root.transform, false);
                wall.center = new Vector3(0, 1.5f, 1);
                wall.size = new Vector3(4, 3, 1);
                Physics.SyncTransforms();
                var profile = new MotionProfile(VehicleMotionType.Car);
                profile.Set(MotionField.PostCollisionDuration, .25f);
                profile.Set(MotionField.PostCollisionPenalty, percent);
                profile.Set(MotionField.Rate0, 500);
                var motion = new PersonalVehicleMotion();
                motion.Reset(Vector3.forward * 3);
                float Drive(float gas, float delta) => motion.Drive(0, gas, 0, 10, true, delta,
                    Vector3.up, false, false, 0, 5, profile, false).z;
                void Hit()
                {
                    motion.ConsiderWall(motor, wall, new Vector3(0, .6f, .5f), Vector3.back, false);
                    Assert.True(motion.ResolveImpact(profile));
                    Assert.AreEqual(Vector3.zero, motion.Momentum);
                }
                Hit();
                float expected = .5f * (1 - percent / 100);
                Assert.That(Drive(1, .1f), Is.EqualTo(expected).Within(.0001f));
                if (percent < 100) Hit();
                else HitAfterRecovery();
                Assert.Zero(Drive(0, .15f));
                Assert.That(Drive(1, .2f), Is.EqualTo(expected + .5f).Within(.0001f));
                Assert.That(Drive(1, .1f), Is.EqualTo(expected + 1).Within(.0001f));

                void HitAfterRecovery()
                {
                    Assert.That(Drive(1, .25f), Is.EqualTo(.5f).Within(.0001f));
                    Hit();
                }
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }

        [TestCase(0, 0, 0)]
        [TestCase(1, 0, 0)]
        [TestCase(2, 0, 10)]
        [TestCase(2, 100, 0)]
        [TestCase(3, 25, 7.5f)]
        public void VehicleWallImpactUsesTheContactNormalAndAppliesLossOnce(int reaction, float penalty, float expectedSpeed)
        {
            var root = new GameObject("Vehicle obstacle");
            try
            {
                var motor = root.AddComponent<CharacterController>();
                NativePlayerMotor.Configure(motor);
                var wall = new GameObject("Wall").AddComponent<BoxCollider>();
                wall.transform.SetParent(root.transform, false);
                wall.center = new Vector3(0, 1.5f, 1);
                wall.size = new Vector3(4, 3, 1);
                Physics.SyncTransforms();
                var profile = new MotionProfile();
                profile.Set(MotionField.CollisionReaction, reaction);
                profile.Set(MotionField.CollisionPenalty, penalty);
                var motion = new PersonalVehicleMotion();
                var incoming = new Vector3(6, 0, 8);
                motion.Reset(incoming);
                var point = new Vector3(0, .6f, .5f);
                motion.ConsiderWall(motor, wall, point, Vector3.up, true);
                motion.ConsiderWall(motor, wall, point, Vector3.forward, true);
                Assert.False(motion.ResolveImpact(profile), "Floor or separating contacts");
                motion.ConsiderWall(motor, wall, point, Vector3.back, true);
                motion.ConsiderWall(motor, wall, point, Vector3.back, true);
                Assert.True(motion.ResolveImpact(profile));
                Assert.False(motion.ResolveImpact(profile));
                Vector3 outgoing = new Vector3(.6f, 0, -.8f);
                Assert.That(Vector3.Distance(motion.Momentum, outgoing * expectedSpeed), Is.LessThan(.0001f));
                var facing = Quaternion.Euler(0, motion.Heading, 0) * Vector3.forward;
                Assert.That(Vector3.Distance(facing, reaction == 3 ? outgoing : incoming.normalized), Is.LessThan(.0001f));
                if (expectedSpeed == 0) return;
                var coast = motion.Drive(0, 0, 0, 12, true, 1f / 60, Vector3.up, false, false, 0, 5, profile, false);
                Assert.That(Vector3.Distance(coast, outgoing * (expectedSpeed - 7f / 60)), Is.LessThan(.0001f));
                profile.Set(MotionField.Drift, 0);
                foreach (float side in new[] { 1f, -1f })
                {
                    float before = motion.Heading;
                    var steered = motion.Drive(side, 0, 0, 12, true, 1f / 60, Vector3.up, false, false, 0, 5, profile, false);
                    float turn = Vector3.SignedAngle(coast, steered, Vector3.up);
                    Assert.That(turn * side, Is.GreaterThan(0));
                    Assert.That(turn, Is.EqualTo(Mathf.DeltaAngle(before, motion.Heading)).Within(.001f));
                    coast = steered;
                }
                wall.size = new Vector3(4, 1, 1);
                wall.center = new Vector3(0, .5f, 1);
                Physics.SyncTransforms();
                motion.Reset(incoming);
                motion.ConsiderWall(motor, wall, point, Vector3.back, true);
                Assert.False(motion.ResolveImpact(profile), "Reachable top");
                motion.ConsiderWall(motor, wall, point, Vector3.back, false);
                Assert.True(motion.ResolveImpact(profile), "Jump disabled");
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }

        [TestCase(0, 1, 1.35f)] [TestCase(0, -1, .54f)] [TestCase(1, 1, 1.215f)] [TestCase(1, 0, .9f)]
        public void ObstacleResponseRetainsOriginalDirectionalCapAndCoastsFromTheCappedBounce(float side, float forward, float multiplier)
        {
            var motion = new PersonalVehicleMotion();
            var approaching = motion.Step(side, forward, 35, 7.5f, true, 1f / 60);
            var bounced = motion.Bounce();
            Assert.That(Vector3.Dot(approaching.normalized, bounced.normalized), Is.EqualTo(-1).Within(.00001f));
            Assert.That(bounced.magnitude, Is.EqualTo(Mathf.Min(7.5f, 7.5f * multiplier)).Within(.00001f),
                "The source clamps momentum after its obstacle response, including reverse and strafe limits.");
            Assert.That(motion.Momentum, Is.EqualTo(bounced));
            var coast = motion.Step(0, 0, 35, 7.5f, true, 1f / 60);
            Assert.That(Vector3.Distance(coast, bounced * .98f), Is.LessThan(.00001f));
            motion.Reset(); Assert.That(motion.Bounce(), Is.EqualTo(Vector3.zero));
        }
        [TestCase(1, 1, "board_")] [TestCase(2, 4, "scooter_")]
        [TestCase(1, 132, "board_")] [TestCase(2, 148, "board_")]
        [TestCase(1, 31, "scooter_")] [TestCase(2, 32, "board_")]
        public void VehicleUsesExactFootSocketAndOriginalWorldScaleWhileEquipmentRefreshRetainsIt(int gender, int item, string prefix)
        {
            var catalog = new CreationCatalog(); int Choice(string category) => (int)catalog.Choices(category, gender)[0]["value"];
            var character = CreationCatalog.Preview(new CharacterCreation { Style = new CharacterStyle { Gender = gender, FaceStyle = Choice("face"), HairStyle = Choice("hair"), EyeColor = 1 },
                UpperBodyId = Choice("shirt"), LowerBodyId = Choice("pants"), FootId = Choice("shoes") });
            var owner = new GameObject("Vehicle acceptance");
            try
            {
                var avatar = owner.AddComponent<NativeAvatarPreview>(); avatar.Apply(character); Assert.IsTrue(avatar.IsReady, avatar.LastError);
                Assert.IsTrue(avatar.SetPersonalVehicle(item), avatar.LastError);
                var model = avatar.PersonalVehicleObject;
                var exhaust = model.GetComponent<NativeVehicleExhaust>();
                if (item is 31 or 32)
                {
                    Assert.IsNull(exhaust);
                    Assert.IsEmpty(model.GetComponentsInChildren<Renderer>(true));
                }
                else
                {
                    Assert.That(exhaust.TrailCount, Is.GreaterThan(0));
                    Assert.AreEqual(item switch { 1 => "board", 132 or 148 => "cloud", _ => "standard" }, exhaust.Style);
                    if (item == 132) Assert.AreEqual(2, exhaust.TrailCount);
                }
                Assert.AreEqual("vehicle", model.transform.parent.name); Assert.That(model.transform.localPosition.magnitude, Is.LessThan(.0001f));
                Assert.That(Vector3.Distance(model.transform.lossyScale, Vector3.one), Is.LessThan(.001));
                Assert.AreEqual(prefix + "run", avatar.LocomotionClip("run")); Assert.IsTrue(avatar.PlayerAnimation.Supports(prefix + "run"));
                Assert.IsTrue(avatar.PlayLocomotion("jumpstart", true));
                var animator = avatar.PlayerAnimation.Animator; animator.Update(.01f);
                Assert.That(animator.IsInTransition(0), Is.True, "Mounted jump entry must blend even when the movement caller requests a restart.");
                Assert.That(animator.GetNextAnimatorStateInfo(0).IsName(prefix + "jumpstart"), Is.True);
                Assert.That(animator.GetAnimatorTransitionInfo(0).duration, Is.EqualTo(.15f).Within(.00001f));
                animator.Update(.2f);
                Assert.IsTrue(avatar.PlayLocomotion("stand1")); animator.Update(.01f);
                Assert.That(animator.GetNextAnimatorStateInfo(0).IsName(prefix + "jumpend"), Is.True);
                Assert.That(animator.GetAnimatorTransitionInfo(0).duration, Is.EqualTo(.15f).Within(.00001f));
                animator.Update(.17f); animator.Update(.21f);
                Assert.That(animator.IsInTransition(0), Is.True);
                Assert.That(animator.GetNextAnimatorStateInfo(0).IsName(prefix + "stand1"), Is.True);
                Assert.That(animator.GetAnimatorTransitionInfo(0).duration, Is.EqualTo(.3f).Within(.00001f));
                Assert.IsTrue(avatar.PlayLocomotion("run")); animator.Update(.01f);
                Assert.That(animator.GetNextAnimatorStateInfo(0).IsName(prefix + "stand1"), Is.True,
                    "Ground movement must not interrupt the confirmed landing return blend.");
                Assert.That(animator.GetAnimatorTransitionInfo(0).duration, Is.EqualTo(.3f).Within(.00001f));
                var motion = avatar.PlayerAnimation;
                var landingState = animator.GetCurrentAnimatorStateInfo(0);
                var returnState = animator.GetNextAnimatorStateInfo(0);
                var returnBlend = animator.GetAnimatorTransitionInfo(0);
                avatar.Apply(character);
                Assert.AreSame(motion, avatar.PlayerAnimation); Assert.AreEqual(item, avatar.PersonalVehicleId); Assert.IsNotNull(avatar.PersonalVehicleObject);
                Assert.AreSame(model, avatar.PersonalVehicleObject, "An equipment refresh on the same rig must retain its mounted attachment and exhaust.");
                Assert.That(animator.IsInTransition(0), Is.True, "Equipment refresh must preserve the landing return blend.");
                Assert.That(animator.GetCurrentAnimatorStateInfo(0).fullPathHash, Is.EqualTo(landingState.fullPathHash));
                Assert.That(animator.GetNextAnimatorStateInfo(0).fullPathHash, Is.EqualTo(returnState.fullPathHash));
                Assert.That(animator.GetAnimatorTransitionInfo(0).normalizedTime, Is.EqualTo(returnBlend.normalizedTime).Within(.00001f));
                var initial = motion.transform.localRotation;
                var originalBoard = model.transform.rotation;
                var normal = Quaternion.Euler(18, 0, 0) * Vector3.up;
                avatar.UpdateVehicleTilt(normal, Vector3.zero, false, .25f);
                avatar.FinishPose();
                var riderUp = prefix == "board_" ? Vector3.up : normal;
                Assert.That(Vector3.Distance(motion.transform.up, riderUp), Is.LessThan(.00001f));
                if (prefix == "board_")
                {
                    Assert.That(Quaternion.Angle(originalBoard, model.transform.rotation), Is.EqualTo(18).Within(.001f));
                    avatar.UpdateVehicleTilt(normal, Vector3.zero, true, .016f);
                    avatar.FinishPose();
                    Assert.That(Vector3.Distance(model.transform.up, originalBoard * Vector3.up), Is.LessThan(.00001f));
                }
                Assert.That(owner.transform.rotation, Is.EqualTo(Quaternion.identity));
                Assert.IsTrue(avatar.SetPersonalVehicle(0)); Assert.IsNull(avatar.PersonalVehicleObject); Assert.AreEqual("run", avatar.LocomotionClip("run"));
                Assert.That(Quaternion.Angle(initial, motion.transform.localRotation), Is.LessThan(.001f));
            }
            finally { UnityEngine.Object.DestroyImmediate(owner); }
        }
    }
}
