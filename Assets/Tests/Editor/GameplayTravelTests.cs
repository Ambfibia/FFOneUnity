using System;
using System.Linq;
using System.Threading.Tasks;
using FFOne.Gameplay;
using FFOne.Network;
using FFOne.World;
using FFOne.UI;
using FFOne.Content;
using FFOne.Tutorial;
using NUnit.Framework;
using UnityEngine.UIElements;

namespace FFOne.Tests
{
    public sealed class GameplayTravelTests
    {
        [Test]
        public void TimeLabRosterChangesOnlyOnPastWarpAndOwnLevelConfirmation()
        {
            using var client = new FusionClient();
            var session = GameplayUiValidationData.Session();
            var traveler = new CharacterInfo { Uid = 9001, Slot = client.SelectedSlot, Level = 1 };
            var other = new CharacterInfo { Uid = 9002, Slot = client.SelectedSlot + 1 };
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            typeof(FusionClient).GetField("characters", flags).SetValue(client, new[] { traveler, other });
            using var ui = new GameplayUiController(new VisualElement(), session, "ru", null, null);
            ui.ConfigureTravel(client, default, GameplayUiValidationData.Entry());
            void Warp(int id)
            {
                var dest = WorldTravelCatalog.Load().Warps.Single(w => w.Id == id);
                var frame = new ProtocolFrame(ProtocolTravel.WarpOk, ProtocolTravel.Words(dest.X, dest.Y, dest.Z, 4, 0, 0, 0, 0, 0));
                session.ApplyFrame(frame);
                ui.ReceiveTravel(frame);
                session.Relocate(dest.Map, dest.X, dest.Y, dest.Z);
            }
            Warp(28);
            Assert.False(traveler.Style.Payzone);
            Assert.AreEqual(1, traveler.Level);
            ui.ReceiveTravel(new ProtocolFrame(ProtocolTravel.WarpFail, ProtocolTravel.Words(1)));
            Warp(29);
            Assert.False(GameplayUiController.HasPastCharacter(client.Characters, other.Slot));
            Warp(28);
            Warp(76);
            Assert.True(GameplayUiController.HasPastCharacter(client.Characters, other.Slot));
            Assert.False(GameplayUiController.HasPastCharacter(client.Characters, traveler.Slot));
            void Level(int id) => ui.ReceiveTravel(new ProtocolFrame(ProtocolWorld.PlayerLevelChanged, ProtocolTravel.Words(id, 4)));
            Level(session.Snapshot.PlayerId + 1);
            Assert.AreEqual(1, traveler.Level);
            Level(session.Snapshot.PlayerId);
            Assert.AreEqual(4, traveler.Level);
        }

        [TestCase(707)]
        [TestCase(728)]
        [TestCase(731)]
        [TestCase(732)]
        [TestCase(1171)]
        [TestCase(3392)]
        public void VisitingAGuideDoesNotOfferChangingGuides(int type)
        {
            using var client = new FusionClient();
            using var ui = new GameplayUiController(new VisualElement(), GameplayUiValidationData.Session(), "ru", null, null);
            ui.ConfigureTravel(client, default, GameplayUiValidationData.Entry());
            var npc = new WorldEntity { Kind = WorldEntityKind.Npc, Id = 10, Hp = 1, NpcType = type };
            if (ui.OpenNpcTravel(npc, WorldNpcCatalog.Load().Find(type)))
                Assert.IsNull(ui.Windows.View.Q<Button>("npc-mentor"));
            ui.OpenMentor(type, 1);
            Assert.AreNotEqual(GameplayWindow.Mentor, ui.Windows.Current);
        }

        [TestCase(3035)]
        [TestCase(1175)]
        public void GuideMachinesOfferTheirActionWithoutAnEmptyMissionList(int type)
        {
            using var client = new FusionClient();
            using var ui = new GameplayUiController(new VisualElement(), GameplayUiValidationData.Session(), "ru", null, null);
            ui.ConfigureTravel(client, default, GameplayUiValidationData.Entry());
            var npc = new WorldEntity { Kind = WorldEntityKind.Npc, Id = 10, Hp = 1, NpcType = type };
            Assert.True(ui.OpenNpcTravel(npc, WorldNpcCatalog.Load().Find(type)));
            Assert.NotNull(ui.Windows.View.Q<Button>("npc-mentor"));
            Assert.IsNull(ui.Windows.View.Q<Button>("travel-missions"));
            ui.OpenMentor(type, 1);
            Assert.AreEqual(GameplayWindow.Mentor, ui.Windows.Current);
        }

        [Test]
        public void RecallRegistrationNeedsACarriedRecallPowerAndNeverOpensADialog()
        {
            using var client = new FusionClient();
            var session = GameplayUiValidationData.Session();
            using var ui = new GameplayUiController(new VisualElement(), session, "ru", null, null);
            var entry = GameplayUiValidationData.Entry();
            entry.MapNumber = 75;
            var bytes = entry.RawLoadData;
            Protocol0104.Write16(bytes, 1444 + 9 * 6, 9);
            Protocol0104.Write16(bytes, 1446 + 9 * 6, 25);
            session.SetWorld(entry);
            ui.ConfigureTravel(client, default, entry);
            var npc = new WorldEntity { Kind = WorldEntityKind.Npc, Id = 569, Hp = 1, NpcType = 1386 };
            Assert.False(GameplayUiController.CarriesRecallNano(session.Snapshot), "The Nano is in the bank");
            Assert.True(ui.OpenNpcTravel(npc, WorldNpcCatalog.Load().Find(1386)));
            Assert.False(ui.TravelBusy);
            Assert.False(ui.Windows.IsOpen);
            Protocol0104.Write16(bytes, 1666 + 2, 9);
            Protocol0104.Write16(bytes, 1446 + 9 * 6, 26);
            session.SetWorld(entry);
            Assert.False(GameplayUiController.CarriesRecallNano(session.Snapshot), "Different power on the same Nano");
            Protocol0104.Write16(bytes, 1446 + 9 * 6, 25);
            session.SetWorld(entry);
            Assert.True(GameplayUiController.CarriesRecallNano(session.Snapshot));
            Assert.True(WorldSkillCatalog.Load().Find(255).IsRecall, "Group Recall");
        }

        [TestCase("M_KNDOp2_Armor")]
        [TestCase("M_Dexbot1_Gear")]
        [TestCase("M_Monkey2_Gear")]
        [TestCase("fvehicle")]
        [TestCase("F_KNDTransport1")]
        [TestCase("M_KNDTransport1")]
        [TestCase("M_KNDTransport2")]
        [TestCase("Woosh")]
        [TestCase("MonkeyTransport1")]
        [TestCase("MonkeyTransport2")]
        [TestCase("NumTwo")]
        [TestCase("Fatima")]
        public void ServiceGreetingsResolvePublishedCharacterAndQuestVoices(string bank)
        {
            foreach (string cue in new[] { "Greeting", "QGreeting" })
                foreach (string locale in new[] { "en", "ru" })
                    Assert.That(RetrobutionAudioController.VoiceAddress(bank, cue, locale, false),
                        Does.Contain("greeting"), bank + " " + cue + " " + locale);
        }

        [Test]
        public void BarberPreviewUncoversHairAndEyesWithoutUnequippingThePlayer()
        {
            var draft = new CharacterInfo();
            draft.Equipment[4] = new EquipmentItem { ItemType = 4, ItemId = 12 };
            draft.Equipment[5] = new EquipmentItem { ItemType = 5, ItemId = 8 };
            draft.Equipment[6] = new EquipmentItem { ItemType = 6, ItemId = 7 };
            var visible = GameplayUiController.BarberPreview(draft);
            Assert.AreEqual(0, visible.Equipment[4].ItemId);
            Assert.AreEqual(0, visible.Equipment[5].ItemId);
            Assert.AreEqual(7, visible.Equipment[6].ItemId);
            Assert.AreEqual(12, draft.Equipment[4].ItemId);
            Assert.AreEqual(8, draft.Equipment[5].ItemId);
        }

        [Test] public void AcceptedLegacyAliasesResolveRealNpcModelsWithoutRenamingIds()
        {
            var npcs = WorldNpcCatalog.Load();
            Assert.AreEqual("characters/npcs/npc_iceking/npc_simon.glb", npcs.Find(2567).Model);
            Assert.AreEqual("characters/npcs/npc_father2/npc_daddy.glb", npcs.Find(709).Model);
            Assert.AreEqual("characters/npcs/npc_unstablenano/effect_unstablenanocapsule.glb", npcs.Find(3076).Model);
            Assert.AreEqual(WorldNpcCatalog.RecallPointModel, npcs.Find(1386).Model);
            Assert.AreEqual(446, npcs.Find(1386).Effect);
        }
        static GameplayUiSession Session()
        {
            var p = new byte[2700]; Protocol0104.Write32(p, 0, 51); Protocol0104.Write64(p, 8, 1234); Protocol0104.Write16(p, 1676, -1);
            var s = new GameplayUiSession(_ => null); s.SetWorld(Protocol0104.DecodeWorldEntry(p, 1234)); return s;
        }
        [TestCase(true, 0, false, 1, "ru", "Портал")]
        [TestCase(true, 1, false, 1, "en", "Портал")]
        [TestCase(false, 2, false, 1, "ru", "Портал")]
        [TestCase(true, 2, false, 1, "ru", "Портал — Участники группы рядом перейдут вместе.")]
        [TestCase(true, 0, true, 0, "ru", "")]
        [TestCase(true, 2, true, 0, "en", "Nearby group members travel together.")]
        public void WarpWarningRequiresAnotherPlayerAndAGroupPortal(bool groupPortal, int members, bool race,
            int map, string language, string expected)
        {
            var warp = new NpcWarp { Group = groupPortal, Map = map };
            Assert.That(GameplayUiController.NpcWarpMessage(warp, "Портал", members, language, race), Is.EqualTo(expected));
        }

        [TestCase(30)]
        [TestCase(24)]
        [TestCase(25)]
        [TestCase(31)]
        public void SoloPortalSelectionDoesNotRepeatTheDestination(int id)
        {
            var warp = WorldTravelCatalog.Load().Warps.Single(w => w.Id == id);
            Assert.False(GameplayUiController.NpcWarpNeedsConfirmation(warp, 0));
            Assert.False(GameplayUiController.NpcWarpNeedsConfirmation(warp, 1));
        }

        [Test]
        public void PortalAsksBeforeTakingPaymentOrMovingOtherPlayers()
        {
            var warp = new NpcWarp { RequiredItem = 3 };
            Assert.False(GameplayUiController.NpcWarpNeedsConfirmation(warp, 2));
            warp.Group = true;
            Assert.True(GameplayUiController.NpcWarpNeedsConfirmation(warp, 2));
            warp.Cost = 12;
            Assert.True(GameplayUiController.NpcWarpNeedsConfirmation(warp, 0));
            StringAssert.Contains("12 таро", GameplayUiController.NpcWarpMessage(warp, "Войти", 0, "ru", false));
            warp.Cost = 0;
            warp.ConsumedItem = 2;
            Assert.True(GameplayUiController.NpcWarpNeedsConfirmation(warp, 0));
            StringAssert.Contains("consumed", GameplayUiController.NpcWarpMessage(warp, "Enter", 0, "en", false));
        }

        [Test]
        public async System.Threading.Tasks.Task RejectedWarpPreservesThePortalAndSourceMap()
        {
            using var client = new FusionClient();
            var state = GameplayUiValidationData.Session();
            using var ui = new GameplayUiController(new VisualElement(), state, "ru", null, null);
            ui.ConfigureTravel(client, default, GameplayUiValidationData.Entry());
            var warp = WorldTravelCatalog.Load().Warps.Single(w => w.Id == 30);
            var npc = new WorldEntity { Id = 123, Kind = WorldEntityKind.Npc, NpcType = warp.Npc, Hp = 1 };
            Assert.True(ui.OpenNpcTravel(npc, WorldNpcCatalog.Load().Find(npc.NpcType)));
            var portal = ui.Windows.View;
            var before = state.Snapshot;
            bool retaining = false;
            ui.RetainWarpActors = hold => retaining = hold;
            await ui.BeginTravel(ProtocolTravel.WarpOk, () => System.Threading.Tasks.Task.CompletedTask);
            Assert.True(ui.TravelBusy);
            Assert.True(retaining);
            var failure = new ProtocolFrame(ProtocolTravel.WarpFail, ProtocolTravel.Words(1));
            state.ApplyFrame(failure);
            ui.ReceiveTravel(failure);
            Assert.AreSame(portal, ui.Windows.View);
            Assert.AreEqual(npc.Id, ui.ConversationNpcId);
            Assert.False(ui.TravelBusy);
            Assert.False(retaining);
            Assert.AreEqual(before.MapNumber, state.Snapshot.MapNumber);
            Assert.AreEqual(before.WorldPosition, state.Snapshot.WorldPosition);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void WarpKeepsTheSourceActorsForEitherPacketOrder(bool passenger)
        {
            // A location probe has a network identity without asynchronous model loading.
            ProtocolFrame Enter(int id) => new ProtocolFrame(ProtocolWorld.NpcEnter,
                ProtocolTravel.Words(id, 686, 100, 0, 130715, 223861, -16066, 0, 0));
            var owner = new UnityEngine.GameObject("Warp source");
            try
            {
                var replicas = owner.AddComponent<NetworkWorldEntities>();
                replicas.Begin(99, new[] { Enter(41), Enter(42) });
                var original = replicas.FindNpc(41);
                var warp = new ProtocolFrame(ProtocolTravel.WarpOk, ProtocolTravel.Words(1, 2, 3, 4, 0, 0, 0, 0, 10));
                if (passenger) replicas.Receive(warp);
                else replicas.RetainWarpActors(true);
                replicas.Receive(new ProtocolFrame(ProtocolWorld.NpcLeave, ProtocolTravel.Words(41)));
                Assert.False(replicas.Session.TryGet(WorldEntityKind.Npc, 41, out _));
                Assert.AreSame(original, replicas.FindNpc(41));
                if (!passenger) replicas.Receive(warp);
                Assert.True(original && original.gameObject.activeInHierarchy);
                replicas.ClearWarpSource();
                Assert.AreEqual(0, replicas.Session.Count);
                Assert.AreEqual(0, replicas.VisibleCount);
                Assert.False(original && original.gameObject.activeInHierarchy);
                replicas.Receive(Enter(41));
                Assert.AreNotSame(original, replicas.FindNpc(41));
                replicas.Receive(new ProtocolFrame(ProtocolWorld.NpcLeave, ProtocolTravel.Words(41)));
                Assert.AreEqual(0, replicas.VisibleCount);
            }
            finally { UnityEngine.Object.DestroyImmediate(owner); }
        }

        [Test]
        public void PortalFlashUsesTheTutorialMaterialsAndFade()
        {
            var player = new UnityEngine.GameObject("Warp player");
            try
            {
                var flash = NativeCombatEffect.SpawnWarp(player.transform, null);
                var emitters = flash.GetComponentsInChildren<UnityEngine.ParticleSystemRenderer>();
                Assert.IsNotEmpty(emitters);
                foreach (var emitter in emitters)
                {
                    var material = emitter.sharedMaterial;
                    Assert.AreEqual((int)UnityEngine.Rendering.RenderQueue.Overlay, material.renderQueue);
                    Assert.AreEqual((int)UnityEngine.Rendering.CompareFunction.Always, material.GetInt("_DepthTest"));
                }
                Assert.AreEqual(0, TutorialEffectPlayback.WarpFade(1));
                Assert.AreEqual(.5f, TutorialEffectPlayback.WarpFade(1.25f));
                Assert.AreEqual(1, TutorialEffectPlayback.WarpFade(1.5f));
            }
            finally { UnityEngine.Object.DestroyImmediate(player); }
        }

        [Test]
        public void SkywayExhaustAddsLightWithoutDrawingOpaqueBlackCones()
        {
            var mount = NativeModelAssets.Load("characters/player/traversal/item_broom_01/item_broom_01");
            var exhaust = mount.GetComponentsInChildren<UnityEngine.MeshRenderer>(true)
                .Select(renderer => renderer.sharedMaterial)
                .Where(material => material.mainTexture.name == "bubble_tie_02").ToArray();
            Assert.That(exhaust, Has.Length.EqualTo(3));
            foreach (var material in exhaust)
            {
                Assert.AreEqual((int)UnityEngine.Rendering.BlendMode.One, material.GetInt("_SrcBlend"));
                Assert.AreEqual((int)UnityEngine.Rendering.BlendMode.One, material.GetInt("_DstBlend"));
                Assert.AreEqual(0, material.GetInt("_ZWrite"));
            }
        }

        [Test] public void WarpCarriesConsumedInventoryPostStateAndWallet()
        {
            var s = Session(); var p = ProtocolTravel.Words(123, 234, -50, 1, 49, 0, 0, 0, 75);
            ProtocolServices.WriteItem(p, 20, new EquipmentItem { ItemType = 7, ItemId = 1, Option = 2 });
            Assert.IsTrue(s.ApplyFrame(new ProtocolFrame(ProtocolTravel.WarpOk, p)));
            Assert.AreEqual(75, s.Snapshot.Taros); Assert.AreEqual(1, s.Snapshot.Inventory[49].ItemId); Assert.AreEqual(2, s.Snapshot.Inventory[49].Quantity);
        }
        [Test] public void GroupPassengerDoesNotEraseInventoryFromUnusedWarpItem()
        {
            var s = Session(); s.ApplyFrame(new ProtocolFrame(ProtocolTravel.WarpOk, ProtocolTravel.Words(1, 2, 3, 4, 0, 0, 0, 0, 10)));
            s.Relocate(75, 128765, 217346, -15377);
            Assert.AreEqual(75, s.Snapshot.MapNumber); Assert.AreEqual(1287.65f, s.Snapshot.WorldPosition.x, .001);
        }
        [Test] public void NpcWarpClearsTheServerForcedMountEvenAfterReturningToOverworld()
        {
            var s = Session(); s.ApplyFrame(new ProtocolFrame(ProtocolVehicle.OnSuccess, new byte[1]));
            Assert.IsTrue(s.Snapshot.VehicleMounted);
            s.ApplyFrame(new ProtocolFrame(ProtocolTravel.WarpOk, ProtocolTravel.Words(1, 2, 3, 4, 0, 0, 0, 0, 10)));
            s.Relocate(75, 128765, 217346, -15377); s.Relocate(0, 632032, 187177, -5500);
            Assert.IsFalse(s.Snapshot.VehicleMounted, "A scene return must not resurrect the mount removed by the authoritative warp.");
        }
        [Test]
        public void TravelVoucherMatchesOnlyItsOwnOperatorsAndIncludesTurbo()
        {
            var trips = WorldTravelCatalog.Load().Trips;
            var skyway = trips.Single(t => t.Id == 70);
            var scamper = trips.Single(t => t.Id == 5);
            Assert.AreEqual(74, GameplayUiController.TransportFare(scamper, false, 1));
            Assert.AreEqual(93, GameplayUiController.TransportFare(scamper, false, 6));
            Assert.AreEqual(77, GameplayUiController.TransportFare(skyway, false, 2));
            Assert.AreEqual(155, GameplayUiController.TransportFare(skyway, true, 2));
            Assert.AreEqual(194, GameplayUiController.TransportFare(skyway, true, 5));
            foreach (var woosh in trips.Where(t => t.Id is >= 89 and <= 100))
            {
                Assert.AreEqual(woosh.Cost * 4 / 5, GameplayUiController.TransportFare(woosh, false, 4));
                Assert.AreEqual(woosh.Cost, GameplayUiController.TransportFare(woosh, false, 3));
            }
        }

        [Test]
        public void SkywayOnlyOffersFaresThatTheTripRequestCanSelect()
        {
            var trips = WorldTravelCatalog.Load().Trips;
            var skyway = trips.Single(t => t.Id == 70);
            var warp = trips.Single(t => t.Id == 5);
            Assert.AreEqual(97, GameplayUiController.TransportFare(skyway, false));
            Assert.AreEqual(194, GameplayUiController.TransportFare(skyway, true));
            Assert.AreEqual(warp.Cost, GameplayUiController.TransportFare(warp, true));
            var payload = ProtocolTravel.TripPayload(123, skyway.Id);
            Assert.AreEqual(16, payload.Length);
            CollectionAssert.AreEqual(ProtocolTravel.Words(123, 70, 4, 0), payload);
            CollectionAssert.AreEqual(ProtocolTravel.Words(123, 0x40000046, 4, 0),
                ProtocolTravel.TripPayload(123, skyway.Id, true));
            Assert.Throws<ArgumentOutOfRangeException>(() => ProtocolTravel.TripPayload(123, 0x40000046));
        }

        [TestCase(0, 1f)]
        [TestCase(3600, .5f)]
        public void SkywaySegmentUsesServerSpeedOrTheStandardOneSecondInterval(int speed, float expected)
        {
            var frame = new ProtocolFrame(ProtocolTravel.FlightMove, ProtocolTravel.Words(45, 1800, 0, 0, speed));
            Assert.IsTrue(ProtocolTravel.TryDecode(frame, out var update));
            Assert.AreEqual(expected, NetworkWorldController.SkywaySegmentDuration(18f, update.FlightSpeed), .001f);
            Assert.Throws<ProtocolException>(() => ProtocolTravel.TryDecode(
                new ProtocolFrame(ProtocolTravel.FlightMove, ProtocolTravel.Words(45, 1800, 0, 0, -1)), out _));
        }

        [Test] public void CrocIntentRejectsSameOrOutsideSlots()
        { Assert.Throws<ArgumentException>(() => ProtocolCroc.Combine(1, 1)); Assert.Throws<ArgumentOutOfRangeException>(() => ProtocolCroc.Combine(1, 50)); Assert.AreEqual(16, ProtocolCroc.Combine(0, 49).Length); }
        [TestCase(0)] [TestCase(1)] public void CrocConsumesStatsOnlyOnSuccessfulRoll(int success)
        {
            var s = Session(); var given = ProtocolTravel.Words(1, 3, 0, 0, 0); ProtocolServices.WriteItem(given, 8, new EquipmentItem { ItemType = 1, ItemId = 68, Option = 1 });
            s.ApplyFrame(new ProtocolFrame(0x31000061, given));
            var p = ProtocolTravel.Words(2, 0, 0, 0, 3, 0, 0, 77, success); ProtocolServices.WriteItem(p, 4, new EquipmentItem { ItemType = 1, ItemId = 67, Option = (68 << 16) | 1, TimeLimit = 1234 });
            s.ApplyFrame(new ProtocolFrame(ProtocolCroc.Ok, p));
            Assert.AreEqual(77, s.Snapshot.Taros); Assert.AreEqual(success == 1 ? 0 : 68, s.Snapshot.Inventory[3].ItemId);
            Assert.AreEqual(1234, s.Snapshot.Inventory[2].TimeLimit); Assert.AreEqual((68 << 16) | 1, s.Snapshot.Inventory[2].Option);
        }
        [TestCase("en")]
        [TestCase("ru")]
        public void CrocPreviewAndReceiptUseTheStatsItemForBothGrids(string language)
        {
            var catalog = GameplayUiCatalog.Load();
            var combined = new GameplayItemState(2, 1, 67, (68 << 16) | 1, 0);
            var appearance = CrocRecipe.Appearance(catalog, combined, language);
            var stats = catalog.Item(combined.ItemType, combined.ItemId, language);
            Assert.AreEqual(68, appearance.ItemId);
            Assert.AreNotEqual(appearance.DefenseRating, stats.DefenseRating);

            var root = FFView.LoadTemplate("ui/views/Retrobution/CrocWorkshop").Instantiate();
            FFView.RequireClass<Image>(root, "looks-preview-icon");
            FFView.RequireClass<Label>(root, "croc-result-level");
            foreach (string role in new[] { "croc-panel", "croc-success" })
            {
                var card = FFView.RequireClass<VisualElement>(root, role);
                var details = new GameplayUiController.CrocDetails(card, language);
                Label Field(string key) => FFView.RequireClass<Label>(card, key);
                string Copy(string key) => LocalizationCatalog.Lookup(key, language);
                details.Bind(stats, appearance);
                var defense = Field("inventory-rating-defense");
                Assert.AreEqual(stats.DefenseRating.ToString(), defense.text);
                Assert.IsTrue(defense.ClassListContains("inventory-rating--worse"));
                Assert.AreEqual(Copy("ui.combi.type.body"), Field("croc-type").text);
                Assert.AreEqual(Copy("ui.combi.range.not_applicable"), Field("croc-range").text);
                Assert.AreEqual(Copy("ui.inventory.rarity.common"), Field("croc-rarity").text);
                Assert.AreEqual(Copy("ui.inventory.popup.not_tradable"), Field("croc-trade").text);

                var weapon = catalog.Item(0, 1, language);
                details.Bind(weapon, null);
                Assert.AreEqual(weapon.PointRating.ToString(), Field("inventory-rating-point").text);
                Assert.AreEqual(weapon.GroupRating.ToString(), Field("inventory-rating-group").text);
                Assert.AreEqual(Copy("ui.combi.range.medium"), Field("croc-range").text);
                Assert.IsFalse(defense.ClassListContains("inventory-rating--worse"));
            }
        }

        static CrocRecipe Recipe(GameplayItemState looks, GameplayItemState stats, int gender = 1) =>
            CrocRecipe.Evaluate(looks, stats, gender, GameplayUiCatalog.Load(), WorldTravelCatalog.Load());

        [Test]
        public async Task CrocRequiresTheOutstandingPairBeforeCommittingEitherInventoryOrTaros()
        {
            var entry = GameplayUiValidationData.Entry();
            entry.RawLoadData[66] = 1;
            GameplayInventoryTests.Item(entry.RawLoadData, 244, 1, 67, 1);
            GameplayInventoryTests.Item(entry.RawLoadData, 256, 1, 67, 1);
            var session = GameplayUiValidationData.Session();
            session.SetWorld(entry);
            var before = session.Snapshot;
            var recipe = Recipe(before.Inventory[0], before.Inventory[1]);
            var inventory = session.Inventory;
            int sent = 0, replies = 0;
            inventory.CombineItems = (looks, stats) =>
            {
                Assert.AreEqual((0, 1), (looks, stats));
                sent++;
                return Task.CompletedTask;
            };
            inventory.Combined += _ => replies++;
            ProtocolFrame Receipt(int stats) => new ProtocolFrame(ProtocolCroc.Ok,
                ProtocolTravel.Words(0, 1 | (67 << 16), 67 << 16, 0, stats, 0, 0, 77, 1));
            Assert.Throws<ProtocolException>(() => session.ApplyFrame(Receipt(1)));
            Assert.True(await inventory.CombineAsync(recipe));
            Assert.False(await inventory.CombineAsync(recipe));
            Assert.Throws<ProtocolException>(() => session.ApplyFrame(Receipt(2)));
            Assert.True(inventory.Combining);
            Assert.AreSame(before, session.Snapshot);
            var rejected = new ProtocolFrame(ProtocolCroc.Fail, ProtocolTravel.Words(2, 0, 1, 0, 0));
            session.ApplyFrame(rejected);
            Assert.AreSame(before, session.Snapshot);
            Assert.False(inventory.Combining);
            Assert.True(await inventory.CombineAsync(recipe));
            session.ApplyFrame(Receipt(1));
            Assert.AreEqual(77, session.Snapshot.Taros);
            Assert.True(session.Snapshot.Inventory[1].IsEmpty);
            Assert.False(await inventory.CombineAsync(recipe));
            Assert.Throws<ProtocolException>(() => session.ApplyFrame(Receipt(1)));
            Assert.AreEqual(2, sent);
            Assert.AreEqual(2, replies);

            session.SetWorld(entry);
            Assert.True(await inventory.CombineAsync(recipe));
            inventory.Tick(UnityEngine.Time.unscaledTime + 13);
            Assert.False(inventory.Combining);
            Assert.False(await inventory.CombineAsync(recipe));
            Assert.Throws<ProtocolException>(() => session.ApplyFrame(Receipt(1)));
            Assert.AreEqual(before.Taros, session.Snapshot.Taros);
        }

        [Test]
        public void CrocRecombinationUsesVisibleStyleAndDonorStatsIndependently()
        {
            var combined = new GameplayItemState(0, 1, 68, 67 << 16, 0);
            var basic = new GameplayItemState(1, 1, 67, 1, 0);
            var keepStyle = Recipe(combined, basic);
            Assert.IsTrue(keepStyle.Ready);
            Assert.AreEqual(948, keepStyle.Cost);
            Assert.AreEqual(5, keepStyle.Rank);
            var keepStats = Recipe(basic, combined);
            Assert.AreEqual(2463, keepStats.Cost);
            Assert.AreEqual(1, keepStats.Rank);
            Assert.AreEqual(-1, Recipe(basic, default).Rank);
            Assert.AreEqual(0, Recipe(basic, basic).Rank);
        }

        [TestCase(68, 1)]
        [TestCase(23, 2)]
        [TestCase(442, 3)]
        [TestCase(52, 4)]
        [TestCase(67, 5)]
        public void CrocPotShowsTheOriginalChanceGrade(int donorId, int expected)
        {
            var style = new GameplayItemState(0, 1, 67, 1, 0);
            var stats = new GameplayItemState(1, 1, donorId, 1, 0);
            Assert.AreEqual(expected, Recipe(style, stats).Rank);
        }

        [Test]
        public void CrocChecksGenderOfAppearanceAndGuideRestrictionsOfDonor()
        {
            var basic = new GameplayItemState(1, 1, 67, 1, 0);
            var restricted = new GameplayItemState(0, 1, 67, 107 << 16, 0);
            Assert.AreEqual("look.gender_mismatch", Recipe(restricted, basic).LooksError);
            Assert.IsTrue(Recipe(restricted, basic, 2).Ready);
            Assert.IsTrue(Recipe(basic, restricted).Ready);
            var guide = new GameplayItemState(0, 1, 45, 1, 0);
            Assert.AreEqual("stats.guide_item", Recipe(basic, guide).StatsError);
            Assert.AreEqual("stats.guide_item", Recipe(basic, new GameplayItemState(0, 1, 67, 45 << 16, 0)).StatsError);
            Assert.IsTrue(Recipe(guide, basic).Ready);
            Assert.IsFalse(Recipe(basic, new GameplayItemState(0, 1, 67, 1, 0, false)).Ready);
            Assert.IsFalse(Recipe(basic, new GameplayItemState(0, 7, 1, 2, 0)).Ready);
        }

        [Test]
        public void CrocComparesWeaponTargetModesUsingThePreservedStyle()
        {
            var thrown = new GameplayItemState(0, 0, 38, 1 << 16, 0);
            var mismatch = Recipe(thrown, new GameplayItemState(1, 0, 38, 1, 0));
            Assert.AreEqual("look.stats_type_mismatch", mismatch.LooksError);
            Assert.AreEqual("stats.style_type_mismatch", mismatch.StatsError);
            Assert.IsFalse(mismatch.Ready);
            Assert.IsTrue(Recipe(thrown, new GameplayItemState(1, 0, 3, 1, 0)).Ready);
        }

        [Test]
        public void CrocInventoryUsesLookRequirementsAndDonorLevel()
        {
            var catalog = GameplayUiCatalog.Load();
            var style = catalog.Item(1, 67);
            var donor = catalog.Item(1, 107);
            var item = catalog.Item(new GameplayItemState(0, 1, 107, 67 << 16, 0));
            Assert.AreNotEqual(style.RequiredGender, donor.RequiredGender);
            Assert.IsTrue(style.Tradable);
            Assert.IsFalse(item.Tradable);
            Assert.AreEqual(style.Name, item.Name);
            Assert.AreEqual(style.Description, item.Description);
            Assert.AreEqual(style.RequiredGender, item.RequiredGender);
            Assert.AreEqual(donor.RequiredLevel, item.RequiredLevel);
            Assert.AreEqual(donor.DefenseRating, item.DefenseRating);
            var mentorStyle = catalog.Item(new GameplayItemState(0, 1, 67, 45 << 16, 0));
            Assert.AreEqual(catalog.Item(1, 45).RequiredGuide, mentorStyle.RequiredGuide);
        }

        [TestCase(0, 0)]
        [TestCase(10, 1)]
        public void InvalidCrocResultCannotReplaceInventoryOrWallet(int type, int id)
        {
            var session = Session();
            var before = session.Snapshot;
            var payload = ProtocolTravel.Words(0, 0, 0, 0, 1, 0, 0, 100, 1);
            ProtocolServices.WriteItem(payload, 4, new EquipmentItem { ItemType = type, ItemId = id, Option = 1 });
            Assert.Throws<ProtocolException>(() => session.ApplyFrame(new ProtocolFrame(ProtocolCroc.Ok, payload)));
            Assert.AreSame(before, session.Snapshot);
        }

        [Test] public void RejectedCrocIsAtomicAndAcceptsEchoOfInvalidSameSlot()
        {
            var s = Session(); var before = s.Snapshot;
            s.ApplyFrame(new ProtocolFrame(ProtocolCroc.Fail, ProtocolTravel.Words(1, 2, 2, 0, 0)));
            Assert.AreSame(before, s.Snapshot);
        }
        [Test] public void InvalidCrocReplyCannotPartlyCommitWallet()
        {
            var s = Session(); var before = s.Snapshot;
            Assert.Throws<ProtocolException>(() => s.ApplyFrame(new ProtocolFrame(ProtocolCroc.Ok, ProtocolTravel.Words(0, 0, 0, 0, 51, 0, 0, 1, 1))));
            Assert.AreSame(before, s.Snapshot);
        }
        [Test] public void InstanceAndSkywayPacketsUsePackFourAlignment()
        {
            var p = new byte[60]; Protocol0104.Write32(p, 0, 75); Protocol0104.Write64(p, 4, 1234567890123);
            Assert.IsTrue(ProtocolTravel.TryDecode(new ProtocolFrame(ProtocolTravel.MapInfo, p), out var map)); Assert.AreEqual(75, map.Map);
            p = new byte[28]; Protocol0104.Write64(p, 12, 1L << 60); Protocol0104.Write64(p, 20, 3);
            ProtocolTravel.TryDecode(new ProtocolFrame(ProtocolTravel.RegisterOk, p), out var flags); Assert.AreEqual(1L << 60, flags.SkywayFlags0); Assert.AreEqual(3, flags.SkywayFlags1);
            Assert.Throws<ProtocolException>(() => ProtocolTravel.TryDecode(new ProtocolFrame(ProtocolTravel.FlightMove, new byte[19]), out _));
        }
        [Test] public void CountedNpcRosterKeepsSeparateNpcAndPlayerIdentities()
        {
            var p = new byte[16 + 112 + 32]; Protocol0104.Write32(p, 8, 1); Protocol0104.Write32(p, 12, 1); Protocol0104.Write32(p, 16, 7);
            Protocol0104.Write32(p, 128, 7); Protocol0104.Write32(p, 132, 2567); Protocol0104.Write32(p, 136, 123); Protocol0104.Write32(p, 144, 75);
            ProtocolSocial.TryDecode(new ProtocolFrame(0x310000f1, p), out var u); var social = new SocialSession(); social.Apply(u);
            Assert.AreEqual(7, social.Npcs.Single().Id); Assert.AreEqual(75, social.Npcs.Single().Map); Assert.AreEqual(1, social.Members.Count);
            social.Apply(new SocialUpdate { Type = ProtocolSocial.Left, Members = Array.Empty<GroupMember>() }); Assert.IsEmpty(social.Npcs);
        }
        [Test] public void AuthoredInstancesUsePublishedCellInsteadOfMapIdAsTileNumber()
        {
            var data = WorldTravelCatalog.Load(); Assert.AreEqual((2, 4), data.Maps[75]);
            Assert.IsTrue(NetworkWorldController.HasCoverage(75, WorldCoordinates.FromServer(128765, 217346, -15377)));
            Assert.IsFalse(NetworkWorldController.HasCoverage(1, WorldCoordinates.FromServer(128765, 217346, -15377)));
            Assert.IsTrue(data.Trips.Any(t => t.Type == 1 && t.Npc == 967)); Assert.IsTrue(data.Trips.Any(t => t.Type == 2));
            Assert.AreEqual(1, data.Croc[0].LooksCost); Assert.AreEqual(3, data.Croc[0].StatsCost); Assert.AreEqual(.95f, data.Croc[0].Rarity[0], .0001);
        }

        [TestCase(681, "ru", "ПЕРЕМЕСТИТЬСЯ")]
        [TestCase(3344, "en", "WARP")]
        [TestCase(1051, "ru", "ПЕРЕМЕСТИТЬСЯ")]
        public void PortalActionsShareACaptionButKeepTheirOwnRoutes(int type, string language, string action)
        {
            using var client = new FusionClient();
            using var ui = new GameplayUiController(new VisualElement(), GameplayUiValidationData.Session(), language, null, null);
            ui.ConfigureTravel(client, default, GameplayUiValidationData.Entry());
            var npc = new WorldEntity { Id = 123, Kind = WorldEntityKind.Npc, NpcType = type, Hp = 1 };
            Assert.True(ui.OpenNpcTravel(npc, WorldNpcCatalog.Load().Find(type)));
            var routes = WorldTravelCatalog.Load().Warps.Where(w => w.Npc == type).ToList();
            Assert.IsNotEmpty(routes);
            foreach (var route in routes)
            {
                var button = ui.Windows.View.Q<Button>("npc-warp-" + route.Id);
                Assert.That(button, Is.Not.Null, route.Id.ToString());
                Assert.That(button.text.ToUpperInvariant(), Is.EqualTo(action));
            }
        }

        [Test]
        public void NpcWarpNamesFollowDestinationMapAndLanguage()
        {
            var warps = WorldTravelCatalog.Load().Warps;
            var entrance = warps.Single(w => w.Id == 40);
            var exit = warps.Single(w => w.Id == 41);
            var unnamed = warps.Single(w => w.Id == 311);
            Assert.AreEqual((1050, 20, "Megas' Last Stand"), (entrance.Npc, entrance.Map, entrance.Name));
            Assert.AreEqual((1051, 0, ""), (exit.Npc, exit.Map, exit.Name));
            var choices = new[] { entrance, exit, unnamed };
            var ru = GameplayUiController.NpcWarpNames(choices, "ru", entrance.Map);
            var en = GameplayUiController.NpcWarpNames(choices, "en", entrance.Map);
            Assert.AreEqual("Последнее Пристанище Мегаса", ru[entrance]);
            Assert.AreEqual("Megas' Last Stand", en[entrance]);
            Assert.AreEqual(("Выйти", "Exit"), (ru[exit], en[exit]));
            Assert.AreEqual(("Войти", "Enter"), (ru[unnamed], en[unnamed]));
        }

        [TestCase("ru", "Нулевая Бездна")]
        [TestCase("en", "Null Void")]
        public void EchoEchoEntrancesIdentifyBothDestinationsAndConsumeDecodedCoordinates(string language, string area)
        {
            var entrances = WorldTravelCatalog.Load().Warps.Where(w => w.Npc == 681).OrderBy(w => w.Id).ToArray();
            CollectionAssert.AreEqual(new[] { 5, 321 }, entrances.Select(w => w.Id));
            CollectionAssert.AreEqual(new[] { 3, 4 }, entrances.Select(w => w.Map));
            var names = GameplayUiController.NpcWarpNames(entrances, language, 0);
            foreach (var warp in entrances)
            {
                Assert.AreEqual((7, 1), (warp.ConsumedType, warp.ConsumedItem));
                StringAssert.Contains(area, names[warp]);
                Assert.IsTrue(NetworkWorldController.HasCoverage(warp.Map, WorldCoordinates.FromServer(warp.X, warp.Y, warp.Z)));
            }
            Assert.AreNotEqual(names[entrances[0]], names[entrances[1]]);
        }

        [TestCase(295, 1464)]
        [TestCase(296, 690)]
        public void FosterFrontDoorConnectsTwoOverworldLocations(int route, int npc)
        {
            var warp = WorldTravelCatalog.Load().Warps.Single(w => w.Id == route);
            Assert.AreEqual((npc, 0, 0), (warp.Npc, warp.Map, warp.Task));
            Assert.IsTrue(NetworkWorldController.HasCoverage(0, WorldCoordinates.FromServer(warp.X, warp.Y, warp.Z)));
            Assert.AreEqual("Переместиться", GameplayUiController.NpcWarpNames(new[] { warp }, "ru", 0)[warp]);
            Assert.AreEqual("Warp", GameplayUiController.NpcWarpNames(new[] { warp }, "en", 0)[warp]);
        }

        [Test]
        public void OnlyFosterDoorDestinationsReplaceTheWarpPresentation()
        {
            var travel = WorldTravelCatalog.Load();
            CollectionAssert.AreEquivalent(new[] { 295, 296 }, travel.Warps
                .Where(w => travel.IsFosterDoor(w.X, w.Y, w.Z)).Select(w => w.Id));
            var door = ContentAssets.Load<UnityEngine.AudioClip>("audio/sfx/world_events/foster_door");
            Assert.IsNotNull(door);
            Assert.That(door.length, Is.Positive);
        }

        [Test]
        public void NpcWarpChoicesDistinguishSharedEntrances()
        {
            foreach (var npc in new[] { 3283, 3344 })
            foreach (var language in new[] { "ru", "en" })
            {
                var choices = WorldTravelCatalog.Load().Warps.Where(w => w.Npc == npc).ToArray();
                var names = GameplayUiController.NpcWarpNames(choices, language, 0);
                Assert.AreEqual(2, names.Values.Distinct().Count());
                StringAssert.EndsWith(" (1)", names[choices[0]]);
                StringAssert.EndsWith(" (2)", names[choices[1]]);
            }
        }

        [TestCase("ru")]
        [TestCase("en")]
        public void DexbotShowsBothUniqueLairEntrancesBeforeTravel(string language)
        {
            using var client = new FusionClient();
            using var ui = new GameplayUiController(new VisualElement(), GameplayUiValidationData.Session(), language, null, null);
            ui.ConfigureTravel(client, default, GameplayUiValidationData.Entry());
            var npc = new WorldEntity { Id = 123, Kind = WorldEntityKind.Npc, NpcType = 3283, Hp = 1 };
            Assert.True(ui.OpenNpcTravel(npc, WorldNpcCatalog.Load().Find(npc.NpcType)));
            var routes = WorldTravelCatalog.Load().Warps.Where(w => w.Map is 136 or 137).ToArray();
            CollectionAssert.AreEquivalent(new[] { (291, 137), (322, 136) }, routes.Select(w => (w.Id, w.Map)));
            var names = GameplayUiController.NpcWarpNames(routes, language, 0);
            foreach (var route in routes)
                Assert.That(ui.Windows.View.Q<Button>("npc-warp-" + route.Id).text,
                    Is.EqualTo(names[route]).IgnoreCase);
            Assert.That(ui.Windows.View.Q<Button>("npc-store").enabledSelf, Is.True);
        }

        [TestCase(1, 5, "Peach Creek Commons", "Пич-Крик", "Будущее")]
        [TestCase(2, 8, "Genius Grove", "Роща Гениев", "Будущее")]
        [TestCase(1, 8, "Endsville", "Эндсвилль", "Пригород")]
        [TestCase(1, 6, "City Station", "Городская Станция", "Город")]
        [TestCase(2, 4, "Pimpleback Mountains", "Запрыщенные Горы", "Природа")]
        [TestCase(2, 26, "Forsaken Valley", "Забытая Долина", "Темные земли")]
        public void TransportStopsUseServiceSpecificNamesAndLocalizedRegions(
            int type, int id, string english, string russian, string region)
        {
            var stop = WorldTravelCatalog.Load().Locations.Single(l => l.Type == type && l.Id == id);
            Assert.AreEqual(english, GameplayUiController.TransportLocationName(stop, "en"));
            Assert.AreEqual(russian, GameplayUiController.TransportLocationName(stop, "ru"));
            Assert.AreEqual(region, GameplayUiController.TransportRegionName(stop, "ru"));
        }

        [Test]
        public void FutureRegionUsesTransportZoneWhenDistrictIsUnknown()
        {
            var stop = WorldTravelCatalog.Load().Locations.Single(l => l.Type == 1 && l.Id == 5);
            Assert.IsTrue(stop.IsFuture);
            var outsideNamedDistricts = new TravelLocation { X = 1, Y = 1, IsFuture = stop.IsFuture };
            Assert.AreEqual("Будущее", GameplayUiController.TransportRegionName(outsideNamedDistricts, "ru"));
            Assert.AreEqual("The Future", GameplayUiController.TransportRegionName(outsideNamedDistricts, "en"));
        }
    }
}
