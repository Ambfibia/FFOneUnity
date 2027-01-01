using FFOne.Gameplay;
using FFOne.Network;
using FFOne.Tutorial;
using FFOne.UI;
using FFOne.World;
using NUnit.Framework;
using UnityEngine;

namespace FFOne.Tests
{
    public sealed class ParityHudTests
    {
        [TestCase(4)]
        [TestCase(8)]
        [TestCase(16)]
        public void MinimapBackgroundMovesWithMarkersAcrossTileCorners(int ratio)
        {
            var samples = new System.Collections.Generic.List<TutorialMinimapLayout.Sample>();
            var corner = new Vector3(4096, 0, 4096);
            var position = corner + new Vector3(19, 0, -31);
            TutorialMinimapLayout.Tiles(position, ratio, samples);
            Assert.AreEqual(4, samples.Count);
            var expected = new Vector2(74, 74) + GameplayMinimap.Project(corner - position, ratio);
            foreach (var sample in samples)
            {
                var rect = sample.FullTile;
                float x = rect.center.x < 74 ? rect.xMax : rect.xMin;
                float y = rect.center.y < 74 ? rect.yMax : rect.yMin;
                Assert.That(x, Is.EqualTo(expected.x).Within(.001f));
                Assert.That(y, Is.EqualTo(expected.y).Within(.001f));
            }
        }

        [Test]
        public void WideCameraPrefetchKeepsTheClosestNineCells()
        {
            var tiles = new WorldTileReference[10];
            for (int i = 0; i < tiles.Length; i++)
            {
                var point = Vector3.right * (402 - i * 40);
                tiles[i] = new WorldTileReference { Minimum = point, Maximum = point };
            }
            var plan = new WorldTilePlan();
            plan.Select(tiles, Vector3.zero);
            Assert.AreEqual(8, plan.Required.Count);
            plan.Select(tiles, Vector3.zero, WorldStreamer.TileRadius(340, 45, 1.91f));
            Assert.AreEqual(9, plan.Required.Count);
            Assert.AreSame(tiles[9], plan.Required[0].Tile);
            Assert.AreSame(tiles[1], plan.Required[8].Tile);
        }

        [TestCase(1042, 681)] // Sector V to the KND training area
        [TestCase(1043, 681)] // return agent
        [TestCase(1044, 681)]
        [TestCase(1045, 681)]
        [TestCase(681, 681)] // explicitly authored warp effect
        [TestCase(657, 0)] // static Fusion gate
        [TestCase(3258, 0)] // unmarked test Dexbot
        [TestCase(3202, 825)] // Ranger Thermidor
        [TestCase(3206, 825)] // Mandroid M-110
        [TestCase(3219, 0)] // the pot next to the attendant is scenery
        public void WarpAndCombineServicesKeepTheirOverheadIconOutsideRaces(int type, int effect)
        {
            var npc = WorldNpcCatalog.Load().Find(type);
            Assert.That(npc.ServiceIcon(null), Is.EqualTo(effect));
            Assert.That(npc.ServiceIcon(false), Is.EqualTo(effect));
            Assert.That(npc.ServiceIcon(true), Is.EqualTo(effect));
        }

        [Test]
        public void CustomNpcMarkersRetainMissionPriority()
        {
            var npc = new WorldNpcDefinition { Team = 1, MapIconAddress = "ui/en/world-map/markers/map_icon_27",
                OverheadIconAddress = "ui/en/world-map/markers/map_icon_27" };
            Assert.That(npc.ServiceIcon(null), Is.EqualTo(681));
            Assert.That(GameplayUiController.NpcIcon(npc, NpcMissionStatus.None, false), Is.EqualTo(18));
            Assert.That(GameplayUiController.NpcIcon(npc, NpcMissionStatus.Offer, false), Is.EqualTo(15));
            npc.OverheadIconAddress = null;
            npc.OverheadEffect = 682;
            Assert.That(npc.ServiceIcon(null), Is.EqualTo(682));
        }

        [TestCase(1030, 685, 0)]
        [TestCase(1031, 0, 685)]
        [TestCase(3166, 0, 0)]
        [TestCase(3167, 0, 0)]
        public void RaceOfficialsShowOnlyTheOverheadEffectAssignedByXdt(int npcType, int before, int during)
        {
            var npc = WorldNpcCatalog.Load().Find(npcType);
            Assert.That(npc.ServiceIcon(null), Is.Zero);
            Assert.That(npc.ServiceIcon(false), Is.EqualTo(before));
            Assert.That(npc.ServiceIcon(true), Is.EqualTo(during));
        }

        [Test]
        public void AmbientActorsDoNotOfferServicesOrObscureTheSkywayAgent()
        {
            var npcs = WorldNpcCatalog.Load();
            foreach (int id in new[] { 3111, 3112, 3049, 3053 })
            {
                var actor = npcs.Find(id);
                Assert.IsTrue(actor.AmbientOnly);
                Assert.IsFalse(actor.IsVendor);
                Assert.AreEqual(0, actor.ServiceIcon(false));
                Assert.AreEqual(0, GameplayUiController.NpcIcon(actor, NpcMissionStatus.None, true));
            }
            Assert.IsFalse(npcs.Find(2544).AmbientOnly);
            Assert.AreEqual(682, npcs.Find(2544).ServiceIcon(false));
            Assert.AreEqual(683, npcs.Find(967).ServiceIcon(false));
            Assert.IsTrue(npcs.Find(700).IsVendor);
            Assert.IsFalse(npcs.Find(700).AmbientOnly);
            Assert.IsFalse(npcs.Find(691).AmbientOnly);
            Assert.IsFalse(npcs.Find(689).AmbientOnly);
        }

        [TestCase(0, 200, 0)]
        [TestCase(200, 0, 90)]
        [TestCase(-200, 0, -90)]
        public void MissionArrowPointsOutwards(float x, float z, float angle)
        {
            var offset = GameplayMinimap.Project(new Vector3(x, 200, z), 8);
            var point = GameplayMinimap.Waypoint(offset);
            Assert.That(point.edge, Is.True);
            Assert.That(point.offset.magnitude, Is.EqualTo(65).Within(.001f));
            Assert.That(point.angle, Is.EqualTo(angle).Within(.001f));
        }

        [Test]
        public void NearbyGoalKeepsPositionWhenZoomChanges()
        {
            var delta = new Vector3(32, -60, -16);
            var near = GameplayMinimap.Waypoint(GameplayMinimap.Project(delta, 8));
            Assert.That(near.edge, Is.False);
            Assert.That(near.offset, Is.EqualTo(new Vector2(18.5f, 9.25f)));
            Assert.That(GameplayMinimap.Project(delta, 4), Is.EqualTo(near.offset * 2));
        }

        [Test]
        public void MinimapClipsTheWorldBoundaryWithoutMovingThePlayer()
        {
            var samples = new System.Collections.Generic.List<TutorialMinimapLayout.Sample>();
            TutorialMinimapLayout.Tiles(Vector3.zero, 8, samples);
            Assert.That(samples.Count, Is.EqualTo(1));
            Assert.That(samples[0].Tile, Is.EqualTo(13));
            Assert.That(samples[0].Destination, Is.EqualTo(new Rect(74, 0, 74, 74)));
        }

        [Test]
        public void RadarMarkerStaysVisibleAcrossZoomLevels()
        {
            var delta = Vector3.right * 100;
            var close = GameplayMinimap.RadarOffset(delta, GameplayMinimap.MinRatio, null);
            Assert.That(close, Is.EqualTo(Vector2.right * 65));
            var far = GameplayMinimap.RadarOffset(delta, GameplayMinimap.MaxRatio, null);
            Assert.That(far, Is.EqualTo(GameplayMinimap.Project(delta, GameplayMinimap.MaxRatio)));
            var both = GameplayMinimap.RadarOffset(delta, GameplayMinimap.MinRatio, close);
            Assert.That(both.magnitude, Is.LessThanOrEqualTo(65.001f));
            Assert.That((both - close).magnitude, Is.GreaterThanOrEqualTo(17));
            Assert.That(GameplayMinimap.RadarOffset(Vector3.zero, 8, null).magnitude, Is.GreaterThanOrEqualTo(17));
        }

        [TestCase(0, 0, 19)]
        [TestCase(0, 2, 20)]
        [TestCase(25, 0, 19)]
        public void HostileMarkersRequireRadar(int category, int sound, int icon)
        {
            var enemy = new WorldNpcDefinition { Team = 2, Category = category, Sound = sound, MapIcon = icon };
            Assert.That(GameplayUiController.NpcIcon(enemy, NpcMissionStatus.None, false), Is.Zero);
            Assert.That(GameplayUiController.NpcIcon(enemy, NpcMissionStatus.None, true), Is.EqualTo(icon));
        }

        [Test]
        public void MissionMarkersTakePriorityOverNpcServices()
        {
            var npc = new WorldNpcDefinition { Team = 1, MapIcon = 8 };
            Assert.That(GameplayUiController.NpcIcon(npc, NpcMissionStatus.Offer, false), Is.EqualTo(15));
            Assert.That(GameplayUiController.NpcIcon(npc, NpcMissionStatus.TurnIn, false), Is.EqualTo(16));
            Assert.That(GameplayUiController.NpcIcon(npc, NpcMissionStatus.None, false), Is.EqualTo(8));
        }

        [TestCase("ru")]
        [TestCase("en")]
        public void MissionPreviewsFinalRewardsWithoutGrantingThemOnEarlierTasks(string language)
        {
            var catalog = GameplayUiCatalog.Load();
            var rules = WorldMissionCatalog.Load();
            foreach (int task in new[] { 449, 450, 451 })
            {
                var rewards = catalog.Mission(task, language).Rewards;
                Assert.That(rewards.FusionMatter, Is.EqualTo(55));
                Assert.That(rewards.Taros, Is.EqualTo(30));
                Assert.That(rewards.Items.Count, Is.EqualTo(1));
                Assert.That(rewards.Items[0].ItemType, Is.EqualTo(5));
                Assert.That(rewards.Items[0].ItemId, Is.EqualTo(24));
                Assert.That(rules.Find(task).RewardId > 0, Is.EqualTo(task == 451));
            }
        }

        [Test]
        public void LoopingMissionUsesItsOwnRewardAndDoesNotInventOneForOtherMissions()
        {
            var catalog = GameplayUiCatalog.Load();
            Assert.That(catalog.Mission(5175).Rewards?.HasAny, Is.True);
            Assert.That(catalog.Mission(2093).Rewards, Is.Null);
        }

        [Test]
        public void CooldownsFollowNanosAcrossPresetsAndResetWhenRetuned()
        {
            var cooldowns = new NanoCooldowns();
            cooldowns.Start(1, 1, 8, 10);
            cooldowns.Start(2, 7, 2, 13);
            Assert.That(cooldowns.Remaining(3, 1, 14), Is.Zero);
            Assert.That(cooldowns.Remaining(2, 7, 14), Is.EqualTo(.5f));
            Assert.That(cooldowns.Remaining(1, 1, 14), Is.EqualTo(.5f));
            Assert.That(cooldowns.Remaining(2, 7, 15), Is.Zero);
            Assert.That(cooldowns.Remaining(1, 2, 15), Is.Zero);
            Assert.That(cooldowns.Remaining(1, 1, 16), Is.Zero);
            cooldowns.Start(1, 1, 8, 16);
            cooldowns.Clear();
            Assert.That(cooldowns.Remaining(1, 1, 17), Is.Zero);
        }

        [Test]
        public void TimeLabUsesDedicated0104RequestWithEmptyContainers()
        {
            var payload = ProtocolTravel.TimeToGoPayload();
            Assert.That(ProtocolTravel.TimeToGo, Is.EqualTo(0x13000088u));
            Assert.That(payload.Length, Is.EqualTo(32));
            for (int i = 0; i < 8; i++)
                Assert.That(Protocol0104.Read32(payload, i * 4), Is.EqualTo(i == 2 || i == 4 ? 4 : 0));
        }

        [Test]
        public void FutureSkipRequiresAnotherSlotInThePastAndOnlyChangesTheRouteWord()
        {
            var active = new Network.CharacterInfo { Slot = 1 };
            var other = new Network.CharacterInfo { Slot = 2, Level = 4 };
            var roster = new[] { active, other };
            Assert.IsFalse(GameplayUiController.HasPastCharacter(roster, 1));
            other.Style.Payzone = true;
            Assert.IsTrue(GameplayUiController.HasPastCharacter(roster, 1));
            Assert.IsFalse(GameplayUiController.HasPastCharacter(roster, 2));
            var payload = ProtocolTravel.TimeToGoPayload(skipFuture: true);
            Assert.That(payload, Is.EqualTo(ProtocolTravel.Words(0, 1 << 30, 4, 0, 4, 0, 0, 0)));
        }

        [TestCase(0, 1, "LEVEL 0 NORMAL")]
        [TestCase(8, 2, "LEVEL 8 HARD")]
        [TestCase(1, 0, "LEVEL 1 EASY")]
        public void JournalIncludesDifficulty(int level, int difficulty, string text)
        {
            var rule = new WorldMissionDefinition { MinimumLevel = level, Difficulty = difficulty };
            Assert.That(GameplayJournalView.LevelText(rule, "en"), Is.EqualTo(text));
        }

        [Test]
        public void GameplayHorizonPreservesDefaultAndLoadedCoverage()
        {
            Assert.That(WorldCameraProjection.GameplayHorizon(5), Is.EqualTo(340));
            Assert.That(WorldCameraProjection.GameplayHorizon(0), Is.LessThan(340));
            Assert.That(WorldCameraProjection.GameplayHorizon(10), Is.LessThan(WorldStreamer.LoadDistance));
        }
    }
}
