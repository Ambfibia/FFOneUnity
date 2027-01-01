using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using FFOne.Tutorial;
using FFOne.UI;
using FFOne.World;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.Tests
{
    public sealed class TutorialHudTests
    {
        [TestCase(2248, GameplayMissionEdge.Success, true)]
        [TestCase(2250, GameplayMissionEdge.Start, true)]
        [TestCase(2252, GameplayMissionEdge.Start, true)]
        [TestCase(2253, GameplayMissionEdge.Start, false)]
        public void TutorialKeepsRemoteCallsAndTheNanoCardWithoutRepeatingThePortalGreeting(
            int id, GameplayMissionEdge edge, bool visible)
        {
            var task = WorldMissionCatalog.Load().Find(id);
            var call = MissionCall.FromTask(task, edge, "ru", tutorial: true);
            Assert.That(call?.Message, Is.Not.Null.Or.Empty);
            Assert.That(TutorialController.ShowTutorialCall(task, edge, call), Is.EqualTo(visible));
        }

        [TestCase("ru", "ПОКИНУТЬ ГРУППУ", "ТЕЛЕПОРТАЦИЯ", "НА ТРАНСПОРТ")]
        [TestCase("en", "LEAVE GROUP", "WARP AWAY", "HOP ON VEHICLE")]
        public void MenuShortcutsShareTheChatEdgeAndDoNotScaleWithTheMap(string language, string leave, string warp, string vehicle)
        {
            var menu = GameplayNanoComView.Instantiate();
            GameplayNanoComView.Localize(menu, language);
            var map = new VisualElement();
            GameplayNanoComView.AttachMinimap(menu, map);
            GameplayNanoComView.Place(menu, 1920, 1080);
            var shortcuts = menu.Q(className: "nanocom-shortcuts");
            Assert.AreSame(menu, shortcuts.parent);
            Assert.AreEqual(leave, GameplayNanoComView.Action(menu, "leave").Q<Label>().text);
            Assert.AreEqual(warp, GameplayNanoComView.Action(menu, "warp-away").Q<Label>().text);
            Assert.AreEqual(vehicle, GameplayNanoComView.Action(menu, "vehicle").Q<Label>().text);
            Assert.That(shortcuts.style.scale.value.value.x, Is.EqualTo(RetrobutionLayout.HudScale(1080)));
            Assert.That(map.style.scale.value.value.x, Is.EqualTo(1));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ChatAndShortcutsShareHudScaleBeforeFirstLayoutAndAfterResize(bool automatic)
        {
            var previous = RetrobutionLayout.ScaleFactor;
            try
            {
                RetrobutionLayout.ScaleFactor = automatic ? 1 : 0;
                var chat = FFView.InstantiateClass("ui/views/Retrobution/Chat", "ff-chat-root");
                GameplayChatPresentation.Configure(chat);
                var panel = chat.Q(className: "ff-chat-window");
                var menu = GameplayNanoComView.Instantiate();
                GameplayNanoComView.AttachMinimap(menu, new VisualElement());
                var shortcuts = menu.Q(className: "nanocom-shortcuts");
                foreach (var height in new[] { 720, 1080, 720 })
                {
                    var size = GameplayChatPresentation.Place(chat, height);
                    GameplayNanoComView.Place(menu, height * 16 / 9, height);
                    var expected = automatic ? height / 704f : 1;
                    Assert.That(size, Is.EqualTo(new Vector2(440, 150)));
                    Assert.That(panel.style.top.keyword, Is.EqualTo(StyleKeyword.Null), "The bottom anchor must not feed rounded heights back into top.");
                    Assert.That(panel.style.scale.value.value.x, Is.EqualTo(expected));
                    Assert.That(shortcuts.style.scale.value.value.x, Is.EqualTo(expected));
                }
                panel.style.width = 440;
                panel.style.height = 180;
                Assert.That(GameplayChatPresentation.Place(chat, 720), Is.EqualTo(new Vector2(440, 180)));
            }
            finally { RetrobutionLayout.ScaleFactor = previous; }
        }

        [TestCase(960, 440)]
        [TestCase(1024, 550)]
        [TestCase(1210, 550)]
        [TestCase(1680, 550)]
        public void RewardCountersClearChatAndNanoBelt(int width, int chatWidth)
        {
            var origin = GameplayRewardCounters.CounterOrigin(width, new Vector2(chatWidth, 162));
            var rewards = new Rect(origin.x - 172, origin.y, 342, 40);
            Assert.False(rewards.Overlaps(new Rect(0, 0, chatWidth, 162)));
            Assert.False(rewards.Overlaps(new Rect(width - 243, 0, 243, 121)));
            Assert.That(origin.y > 0, Is.EqualTo(width < chatWidth + 342 + 243 + 16));
        }

        [Test]
        public void TutorialHudUsesLocalHealthAndTemporaryButtercupWithoutChangingEntry()
        {
            var session = GameplayUiValidationData.Session();
            var entry = session.Snapshot;
            var local = TutorialController.ProjectTutorialHud(entry, 430, true, true, 150);
            Assert.That(local.Hp, Is.EqualTo(430));
            Assert.That(local.MaxHp, Is.EqualTo(1000));
            Assert.That(local.HealthOrigin, Is.EqualTo(GameplayHealthOrigin.LocalTutorial));
            Assert.That(local.NanoSlots, Is.EqualTo(new[] { 1, 0, 0 }));
            Assert.That(local.ActiveNanoSlot, Is.Zero);
            Assert.That(local.Nanos.Single(n => n.Id == 1).SkillId, Is.EqualTo(1));
            Assert.That(entry.Hp, Is.EqualTo(700));
            Assert.That(entry.NanoSlots, Is.EqualTo(new[] { 1, 2, 3 }));
            Assert.That(entry.ActiveNanoSlot, Is.EqualTo(-1));
            Assert.That(session.Snapshot, Is.SameAs(entry));
            Assert.That(local.Equipment, Is.SameAs(entry.Equipment));
            Assert.That(local.RunningQuests, Is.SameAs(entry.RunningQuests));
            var beforeAward = TutorialController.ProjectTutorialHud(entry, 1000, false, false, 150);
            Assert.That(beforeAward.NanoSlots, Is.EqualTo(new[] { 0, 0, 0 }));
            Assert.That(beforeAward.ActiveNanoSlot, Is.EqualTo(-1));
        }

        [Test]
        public void MissionControlsRespectVoicedDelayAndJournalCloseLesson()
        {
            var owner = new GameObject("Tutorial UI stage gates");
            var tutorial = owner.AddComponent<TutorialController>();
            try
            {
                Stage(3, 100); Assert.That(Flag("TutorialMissionAccept"), Is.False, "Do not accept during Computress's explanation.");
                Stage(3, 101); Assert.That(Flag("TutorialMissionAccept"), Is.True);
                Stage(3, 17); Assert.That(Flag("TutorialMissionReward"), Is.True);
                typeof(TutorialController).GetField("interacting", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(tutorial, 1005);
                Stage(3, 18);
                Assert.That(Flag("TutorialMissionReward"), Is.False);
                Assert.That(Flag("TutorialBriefingOpen"), Is.True);
                Assert.That(Flag("TutorialServiceCanClose"), Is.True);
                typeof(TutorialController).GetField("interacting", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(tutorial, 0);
                Stage(3, 8); Assert.That(Flag("TutorialWindowCanClose"), Is.False, "Keep the journal visible through its guided tour.");
                Stage(3, 11); Assert.That(Flag("TutorialWindowCanClose"), Is.False);
                Stage(3, 12); Assert.That(Flag("TutorialWindowCanClose"), Is.True);
                Stage(4, 2);
                Assert.That(Flag("TutorialMissionSelect"), Is.True);
                typeof(TutorialController).GetField("missionSelected", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(tutorial, true);
                Assert.That(Flag("TutorialMissionAccept"), Is.True);
                Stage(4, 101); Assert.That(Flag("TutorialMissionAccept"), Is.False);
                Stage(4, 109);
                Assert.That(Flag("TutorialMissionSelect"), Is.True);
                Assert.That(Flag("TutorialMissionAccept"), Is.False, "Dexter continues the accepted mission.");
            }
            finally { Object.DestroyImmediate(owner); }

            void Stage(int chapter, int step) => typeof(TutorialController).GetProperty("Stage").SetValue(tutorial, TutorialStages.Get(chapter, step));
            bool Flag(string name) => (bool)typeof(TutorialController).GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(tutorial);
        }

        [Test]
        public void TutorialOnlyTargetsTheCurrentSpeakerAndKeepsWarpDialogsReopenable()
        {
            var owner = new GameObject("Tutorial dialogue targets");
            var tutorial = owner.AddComponent<TutorialController>();
            var actor = owner.AddComponent<TutorialActor>();
            actor.Hp = 1;
            try
            {
                Stage(3, 1);
                actor.RuntimeId = 1005;
                Assert.That(tutorial.CanTarget(actor), Is.True);
                Stage(3, 4);
                Assert.That(tutorial.CanTarget(actor), Is.False, "Reclicking the giver during combat would trap the player in the journal.");
                actor.RuntimeId = 1100;
                actor.Hostile = true;
                Assert.That(tutorial.CanTarget(actor), Is.True);
                actor.Hostile = false;
                actor.RuntimeId = 1005;
                Stage(3, 14);
                Assert.That(tutorial.CanTarget(actor), Is.True, "Return to the giver to collect the reward.");
                Stage(4, 0);
                Assert.That(tutorial.CanTarget(actor), Is.False);
                actor.RuntimeId = 1007;
                Assert.That(tutorial.CanTarget(actor), Is.True);
                foreach (var (step, npc) in new[] { (6, 1009), (201, 1012), (16, 4001) })
                {
                    Stage(4, step);
                    actor.RuntimeId = npc;
                    Assert.That(tutorial.CanTarget(actor), Is.True, $"Reopen the warp dialog at step {step}.");
                }
            }
            finally { Object.DestroyImmediate(owner); }

            void Stage(int chapter, int step) => typeof(TutorialController).GetProperty("Stage").SetValue(tutorial, TutorialStages.Get(chapter, step));
        }

        [Test]
        public void GamepadCanTalkOnArrivalWithoutAimingAndRespectsTheLessonRange()
        {
            var owner = new GameObject("Tutorial gamepad interaction");
            var tutorial = owner.AddComponent<TutorialController>();
            var guide = new GameObject("Numbuh Two");
            var speaker = guide.AddComponent<TutorialActor>();
            try
            {
                speaker.RuntimeId = 1005;
                speaker.Hp = 1;
                var actors = (Dictionary<int, TutorialActor>)typeof(TutorialController)
                    .GetField("actors", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(tutorial);
                actors.Add(speaker.RuntimeId, speaker);
                Stage(2, 6);
                Assert.That(tutorial.GamepadSpeaker(Vector3.zero), Is.Null);
                Stage(3, 0);
                Assert.That(tutorial.GamepadSpeaker(Vector3.forward * 5.01f), Is.Null);
                Assert.That(tutorial.GamepadSpeaker(Vector3.forward * 5), Is.SameAs(speaker));
                Stage(3, 1);
                Assert.That(tutorial.GamepadSpeaker(Vector3.forward * 4), Is.SameAs(speaker));
                Assert.That(tutorial.GamepadSpeaker(Vector3.forward * 10), Is.Null);
                Stage(3, 4);
                Assert.That(tutorial.GamepadSpeaker(Vector3.zero), Is.Null);
                Stage(3, 14);
                Assert.That(tutorial.GamepadSpeaker(Vector3.forward * 9), Is.SameAs(speaker));
                var preferences = new SettingsPreferences();
                preferences.Set("camera.secret", true);
                preferences.Apply();
                tutorial.ConfigureCamera(preferences, ChatCommandCatalog.Developer);
                Assert.That(tutorial.GamepadSpeaker(Vector3.back * 1.01f), Is.Null);
                Assert.That(tutorial.GamepadSpeaker(Vector3.back), Is.SameAs(speaker));
                Stage(3, 0);
                Assert.That(tutorial.GamepadSpeaker(Vector3.right * 1.01f), Is.Null);
                Assert.That(tutorial.GamepadSpeaker(Vector3.right), Is.SameAs(speaker));
                speaker.Hostile = true;
                Assert.That(tutorial.GamepadSpeaker(Vector3.forward), Is.Null);
                speaker.Hostile = false;
                speaker.Hp = 0;
                Assert.That(tutorial.GamepadSpeaker(Vector3.forward), Is.Null);
            }
            finally
            {
                Object.DestroyImmediate(guide);
                Object.DestroyImmediate(owner);
            }

            void Stage(int chapter, int step) => typeof(TutorialController).GetProperty("Stage").SetValue(tutorial, TutorialStages.Get(chapter, step));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void NanoLessonRequiresSummonAndALivingTargetWithinSkillRange(bool russian)
        {
            var owner = new GameObject("Nano lesson");
            var tutorial = owner.AddComponent<TutorialController>();
            var enemy = new GameObject("Techwing");
            var actor = enemy.AddComponent<TutorialActor>();
            try
            {
                var skill = WorldSkillCatalog.Load().Find(1);
                Assert.That(skill.Duration, Is.EqualTo(3));
                Assert.That(skill.Cooldown, Is.EqualTo(8));
                typeof(TutorialController).GetProperty("Russian").SetValue(tutorial, russian);
                typeof(TutorialController).GetProperty("Player").SetValue(tutorial, owner.transform);
                typeof(TutorialController).GetProperty("Stage").SetValue(tutorial, TutorialStages.Get(5, 6));
                Set("nanoSkill", skill);
                actor.Hostile = actor.Invulnerable = true;
                actor.Hp = 1;
                actor.Radius = .75f;
                enemy.transform.position = Vector3.forward * (skill.Range + actor.Radius);
                Assert.That(tutorial.CanStun(actor), Is.False);
                Set("nanoActive", true);
                Assert.That(tutorial.CanStun(actor), Is.True);
                Assert.That(TutorialController.VirtualDamage(1, actor.Style, actor.Invulnerable), Is.Zero);
                enemy.transform.position += Vector3.forward;
                Assert.That(tutorial.CanStun(actor), Is.False);
                enemy.transform.position = Vector3.forward;
                Set("nanoReadyAt", Time.time + skill.Cooldown);
                Assert.That(tutorial.CanStun(actor), Is.False);
                Set("nanoReadyAt", 0f);
                actor.Hp = 0;
                Assert.That(tutorial.CanStun(actor), Is.False);
            }
            finally
            {
                Object.DestroyImmediate(enemy);
                Object.DestroyImmediate(owner);
            }

            void Set(string name, object value) => typeof(TutorialController).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(tutorial, value);
        }

        [Test]
        public void FriendlyVisibleModelsAndWisdomToothBlockPlayerMovement()
        {
            var definitions = WorldNpcCatalog.Load().Definitions;
            Assert.True(definitions.Single(npc => npc.Type == 3450).BlocksPlayer);
            Assert.True(definitions.Any(npc => npc.BlocksPlayer && npc.Type != 3450));
            Assert.True(definitions.Where(npc => npc.BlocksPlayer)
                .All(npc => npc.Team == 1 && !npc.HiddenMarker &&
                    (npc.HnpcAppearance >= 0 || !string.IsNullOrEmpty(npc.Model))));
        }

        [Test]
        public void AirborneDialogueIsOptInAndNeverAppliesOnTheSpeakersHead()
        {
            var npc = new WorldNpcDefinition();
            Assert.True(npc.AllowsConversation(false, false));
            Assert.False(npc.AllowsConversation(true, false));
            Assert.That(npc.HeadReply("ru"), Is.EqualTo("Ты чего это делаешь?"));
            Assert.That(npc.HeadReply("en"), Is.EqualTo("What do you think you are doing?"));
            npc.Dialogue = new NpcDialogue { airborne = true, en = " ", ru = "" };
            Assert.True(npc.AllowsConversation(true, false));
            Assert.False(npc.AllowsConversation(false, true));
            Assert.False(npc.AllowsConversation(true, true));
            Assert.True(string.IsNullOrWhiteSpace(npc.HeadReply("ru")));
            Assert.True(string.IsNullOrWhiteSpace(npc.HeadReply("en")));
        }

        [Test]
        public void PlanetFusionUsesTheFutureSkyInTutorialAndTechSquare()
        {
            static Material SkyAt(Vector3 position)
            {
                var cell = WorldTileReference.Grid(position);
                string path = FFOne.Editor.EnvironmentWorldWorkspace.ScenePath(WorldTileReference.IdAt(cell.x, cell.y));
                string material = UnityEditor.AssetDatabase.GetDependencies(path, false)
                    .Single(asset => asset.EndsWith("Skybox.mat", System.StringComparison.Ordinal));
                return UnityEditor.AssetDatabase.LoadAssetAtPath<Material>(material);
            }

            var future = SkyAt(TutorialController.StartPosition);
            var past = SkyAt(new Vector3(3500, 0, 3500));
            Assert.AreSame(future, SkyAt(new Vector3(6319, -57, 1873)));
            var planet = future.GetTexture("_FusionStar");
            Assert.That(planet, Is.Not.Null);
            Assert.That(past.GetTexture("_FusionStar"), Is.EqualTo(planet));
            Assert.That(future.GetFloat("_FusionStarScale"), Is.EqualTo(1));
            Assert.That(past.GetFloat("_FusionStarScale"), Is.EqualTo(.5f));
        }

        [TestCase(4, 5, 2494, 2870, true)]
        [TestCase(4, 5, 2496, 2870, false)]
        [TestCase(4, 5, 2498, 2870, false)]
        [TestCase(5, 5, 2798, 2826, true)]
        [TestCase(5, 5, 2802, 2826, false)]
        [TestCase(7, 7, 3900, 3699, true)]
        [TestCase(7, 7, 3900, 3700, false)]
        [TestCase(7, 7, 3899, 3710, true)]
        [TestCase(7, 7, 3900, 3710, false)]
        [TestCase(7, 7, 3899, 3716, false)]
        [TestCase(7, 7, 3900, 3716, false)]
        [TestCase(7, 7, 3900, 3720, false)]
        [TestCase(9, 6, 4866, 3250, false)]
        [TestCase(9, 6, 4870, 3250, true)]
        public void ImportedInfectionCellsUseTheCorrectTileAndAxis(int tileX, int tileZ, int x, int z, bool infected)
        {
            var tile = WorldTileReference.IdAt(tileX, tileZ);
            var painted = Editor.EnvironmentCellBinding.Read(tile, scene =>
            {
                var terrain = scene.RequireTerrain(out var collider);
                return new SurfaceInfection(terrain, collider).Painted(new Vector3(x, 0, z));
            });
            Assert.That(painted, Is.EqualTo(infected));
        }

        [Test]
        public void InfectionRequiresSurfaceContactAndCombatDefersAtMostOneHeal()
        {
            var point = new Vector3(520, -92, 516);
            Assert.True(NativePlayerMotor.IsPoisoned(NativePlayerMotor.Surface.FusionMatter, point, null));
            Assert.False(NativePlayerMotor.IsPoisoned(NativePlayerMotor.Surface.Water, point, null));
            Assert.False(NativePlayerMotor.IsPoisoned(NativePlayerMotor.Surface.Other, point, null));
            Assert.False(NativePlayerMotor.IsPoisoned(NativePlayerMotor.Surface.Terrain, point, null));
            float poison = 0, heal = 0;
            int Tick(bool infected, bool combat, float seconds) =>
                TutorialController.HealthTick(infected, combat, seconds, ref poison, ref heal);
            Assert.That(Tick(true, false, 1), Is.Zero);
            Assert.That(Tick(true, false, 1), Is.EqualTo(-150));
            Assert.That(Tick(false, true, 10), Is.Zero);
            Assert.That(Tick(false, false, .1f), Is.EqualTo(200));
            Assert.That(Tick(false, false, 1), Is.Zero);
            Assert.That(Tick(false, false, 3), Is.EqualTo(200));
        }

        [TestCase(2675, false)]
        [TestCase(2673, true)]
        [TestCase(3355, false)]
        [TestCase(3389, false)]
        [TestCase(3450, true)]
        public void ActorCollisionIsIndependentOfTargeting(int npcType, bool solid)
        {
            Assert.That(WorldNpcCatalog.Load().Find(npcType).BlocksPlayer, Is.EqualTo(solid));
        }

        [Test]
        public void FusionMeterKeepsBothTrackHalvesBehindTheNonInteractiveFill()
        {
            var minimap = new GameplayMinimap(new VisualElement(), "tutorial", "Tech Square");
            var track = minimap.View.Q(className: "ff-fusion-meter-track");
            Assert.That(track, Is.Not.Null);
            Assert.That(track.pickingMode, Is.EqualTo(PickingMode.Ignore));
            Assert.That(track[0].ClassListContains("ff-fusion-meter-right"), Is.True);
            Assert.That(track[0].pickingMode, Is.EqualTo(PickingMode.Ignore));
            var fill = minimap.View.Q<TutorialFusionMeter>();
            Assert.That(track[1], Is.SameAs(fill));
            Assert.That(fill.pickingMode, Is.EqualTo(PickingMode.Ignore));
        }

        [Test]
        public void TutorialMinimapTracksTheRotatedDistrictAcrossTheAtlasSeam()
        {
            var samples = new List<TutorialMinimapLayout.Sample>();
            TutorialMinimapLayout.Tiles(TutorialController.StartPosition, 8, samples);
            Assert.That(samples.Select(s => s.Tile), Is.EqualTo(new[] { 15, 16 }));
            Assert.That(samples[0].Destination.xMax, Is.EqualTo(samples[1].Destination.xMin).Within(.001));
            var sample = samples[0];
            var window = WorldMapArt.MinimapWindow(sample.Tile, sample.Uv);
            var player = Rect.NormalizedToPoint(window, Rect.PointToNormalized(sample.Destination, new Vector2(74, 74)));
            Assert.That(player.x, Is.EqualTo(6060.3554f).Within(.001f));
            Assert.That(player.y, Is.EqualTo(251.9727f).Within(.001f));
            var lab = TutorialController.ToWorld(895.1194f, -50.39328f, 714.4419f);
            Assert.That(lab.x, Is.EqualTo(3152.236f + 2560).Within(.001f));
            Assert.That(lab.z, Is.EqualTo(2752.5308f - 2560).Within(.001f));
            foreach (var zone in new[] { RetrobutionMapLayout.Tutorial, RetrobutionMapLayout.Future })
                Assert.True(RetrobutionMapLayout.Bounds(zone).Contains(new Vector2(lab.x, lab.z) / 8192));
            var south = TutorialController.ToWorld(596.12f, -133, 985.67f);
            TutorialMinimapLayout.Tiles(south, 8, samples, tutorial: true);
            var center = samples.Single(s => s.Destination.Contains(new Vector2(74, 74)));
            var crop = WorldMapArt.MinimapWindow(center.Tile, center.Uv);
            var marker = Rect.NormalizedToPoint(crop, Rect.PointToNormalized(center.Destination, new Vector2(74, 74)));
            Assert.That(marker.y, Is.EqualTo(south.z).Within(.001f));
        }

        [Test]
        public void TargetReticlesScaleAroundProjectedCenterAcrossViewportChanges()
        {
            foreach (Vector2 center in new[] { new Vector2(512, 384), new Vector2(960, 540), new Vector2(1920, 1080) })
            {
                float scale = center.y * 2 / 681f;
                var hostile = TutorialTargetHudLayout.Reticle(center, true, scale);
                var secondary = TutorialTargetHudLayout.Reticle(center, true, scale, secondary: true);
                var friendly = TutorialTargetHudLayout.Reticle(center, false, scale);
                Assert.That(hostile.center, Is.EqualTo(center));
                Assert.That(secondary.center, Is.EqualTo(center));
                Assert.That(friendly.center, Is.EqualTo(center));
                Assert.That(hostile.size, Is.EqualTo(new Vector2(100, 86) * scale));
                Assert.That(secondary.size, Is.EqualTo(new Vector2(80, 70) * scale));
                Assert.That(friendly.size, Is.EqualTo(new Vector2(42, 41) * scale));
            }
        }

        [Test]
        public void TargetAffinityRequiresActiveNanoAndPreservesAllThreeCyclicMatchups()
        {
            for (int style = 0; style < 3; style++)
            {
                Assert.That(TutorialTargetHudLayout.Matchup(style, style), Is.EqualTo(1));
                Assert.That(TutorialTargetHudLayout.Matchup((style + 1) % 3, style), Is.Zero);
                Assert.That(TutorialTargetHudLayout.Matchup((style + 2) % 3, style), Is.EqualTo(2));
                Assert.That(TutorialTargetHudLayout.Matchup(style, null), Is.EqualTo(-1));
            }
            Assert.That(TutorialTargetHudLayout.Matchup(-1, 0), Is.EqualTo(-1));
            Assert.That(TutorialTargetHudLayout.Matchup(3, 0), Is.EqualTo(-1));
            Assert.That(TutorialTargetHudLayout.Matchup(0, -1), Is.EqualTo(-1));
            Assert.That(TutorialTargetHudLayout.Matchup(0, 3), Is.EqualTo(-1));
        }

        [Test]
        public void TargetHudBindsBeforePanelLayoutAndHidesHostileFieldsForFriendlyActors()
        {
            var owner = new GameObject("Tutorial target HUD binding");
            var mob = new GameObject("Tutorial target");
            var friend = new GameObject("Tutorial friend");
            var tutorial = owner.AddComponent<TutorialController>();
            var root = new VisualElement();
            try
            {
                Set("tutorialHudRoot", root);
                typeof(TutorialController).GetProperty("Player").SetValue(tutorial, owner.transform);
                Invoke("CreateTutorialTargetHud");
                var actor = mob.AddComponent<TutorialActor>();
                actor.NpcType = 2674; actor.Hostile = true; actor.Style = 1; actor.Hp = 50; actor.MaxHp = 100;
                Set("target", actor); Invoke("TickTutorialTargetHud");
                Assert.That(root.Q("tutorial-target-info").style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(root.Q<Image>("tutorial-target-frame").image, Is.Not.Null);
                Assert.That(root.Q<Image>("tutorial-target-portrait").image, Is.Not.Null);
                Assert.That(root.Q("tutorial-target-hp").style.width.value.value, Is.EqualTo(99.5f));
                Assert.That(root.Q("tutorial-target-hp-damage").style.width.value.value, Is.EqualTo(99.5f));
                Assert.That(root.Q<Label>("tutorial-target-name").enableRichText, Is.False);
                Assert.That(root.Q<Label>("tutorial-target-level").text, Is.EqualTo(GameplayUiCatalog.Load().NpcLevel(2674).Value.ToString("00")));
                Assert.That(root.Q("tutorial-target-reticle").style.display.value, Is.EqualTo(DisplayStyle.None), "An unattached HUD has no viewport yet.");

                var friendly = friend.AddComponent<TutorialActor>();
                friendly.NpcType = 2663; friendly.Hp = friendly.MaxHp = 100;
                Set("target", friendly); Invoke("TickTutorialTargetHud");
                Assert.That(root.Q<Image>("tutorial-target-frame").image, Is.Not.Null);
                foreach (string name in new[] { "hp", "hp-damage", "level", "affinity-back", "affinity-front", "affinity-icon", "matchup" })
                    Assert.That(root.Q("tutorial-target-" + name).style.display.value, Is.EqualTo(DisplayStyle.None), name);
                friend.transform.position = Vector3.right * 20;
                Invoke("TickTutorialTargetHud");
                Assert.That(root.Q("tutorial-target-info").style.display.value, Is.EqualTo(DisplayStyle.None), "Friendly targeting requires the talk distance.");
            }
            finally { Object.DestroyImmediate(friend); Object.DestroyImmediate(mob); Object.DestroyImmediate(owner); }

            void Set(string name, object value) => typeof(TutorialController).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(tutorial, value);
            void Invoke(string name) => typeof(TutorialController).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(tutorial, null);
        }

        [Test]
        public void TutorialJournalSeparatesMissionCopyRewardAndContact()
        {
            var view = FFView.InstantiateClass("ui/views/Retrobution/MissionJournal", "ff-journal-root");
            var content = GameplayUiCatalog.Load().Mission(2249);
            var rule = FFOne.World.WorldMissionCatalog.Load().Find(2249);
            Assert.That(content, Is.Not.Null);
            string text = TutorialController.TutorialMissionDescription(content, null);
            Assert.That(text, Is.EqualTo(content.Objective));
            GameplayJournalView.Localize(view, "en");
            GameplayJournalView.ShowDetails(view, rule, content.Title, text, "en", rewards: content.Rewards);
            GameplayJournalView.BindContact(view, rule.JournalNpc, "Tech Square", "en");
            GameplayJournalView.AddRow(view, content.Title, content.Objective, rule: rule);
            Assert.That(view.Q<Label>(className: "ff-mission-reward-name").text, Is.EqualTo("Fusion Matter"));
            Assert.That(view.Q<Label>(className: "ff-mission-reward-detail").text, Is.EqualTo("75"));
            Assert.That(view.Q<Image>(className: "ff-mission-reward-icon").image, Is.Not.Null);
            Assert.That(view.Q<Image>(className: "ff-mission-detail-icon").image, Is.Not.Null);
            Assert.That(view.Q<Image>(className: "ff-mission-row-icon").image, Is.Not.Null);
            Assert.That(view.Q<Image>(className: "mission-contact-portrait").image, Is.Not.Null);
            Assert.That(view.Q<Button>(className: "ff-track-mission").style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(TutorialController.TutorialMissionDescription(null, null), Is.Empty);
        }

        [TestCase(2671, 0, 866)]
        [TestCase(2671, 2248, 0)]
        [TestCase(2671, 2249, 865)]
        [TestCase(2672, 2250, 865)]
        [TestCase(2673, 2253, 865)]
        [TestCase(2374, 2248, 0)]
        public void MissionSymbolsFollowTheTutorialNpcAndTask(int npc, int task, int effect)
            => Assert.That(TutorialController.TutorialMissionSymbolEffect(npc, task), Is.EqualTo(effect));

        [Test]
        public void TutorialInstructionsKeepSourceQuarterScreenAnchorAndSeparateMouseIllustration()
        {
            Assert.That(TutorialInstructionLayout.Text(1280, 720, false, 1), Is.EqualTo(new Rect(0, 180, 1280, 60)));
            Assert.That(TutorialInstructionLayout.Text(1280, 720, true, 1), Is.EqualTo(new Rect(0, 0, 1280, 60)));
            var scaledText = TutorialInstructionLayout.Text(3840, 2160, false, 3);
            Assert.That(scaledText, Is.EqualTo(new Rect(0, 540, 3840, 180)));
            var mouse = TutorialInstructionLayout.Illustration("tut_mouse", new Vector2(116, 154), 720, 1);
            Assert.That(mouse, Is.EqualTo(new Rect(112, 300, 116, 154)));
            var jump = TutorialInstructionLayout.Illustration("tut_jump", new Vector2(298, 91), 720, 1);
            Assert.That(jump, Is.EqualTo(new Rect(0, 430, 298, 91)));
            var arrow = TutorialInstructionLayout.Arrow(3, new Vector2(88, 69), mouse, 0, 1);
            Assert.That(arrow.xMin, Is.GreaterThan(mouse.xMax));
            Assert.That(arrow.center.y, Is.GreaterThan(mouse.center.y));
            var left = TutorialInstructionLayout.Arrow(4, new Vector2(90, 69), mouse, .125f, 1);
            Assert.That(left.xMin, Is.GreaterThanOrEqualTo(0));
            Assert.That(left.xMax, Is.LessThan(mouse.xMin));
            var up = TutorialInstructionLayout.Arrow(5, new Vector2(69, 89), mouse, 0, 1);
            Assert.That(up.yMax, Is.LessThan(mouse.yMin));
            Assert.That(up.center.x, Is.EqualTo(mouse.center.x));
            var down = TutorialInstructionLayout.Arrow(6, new Vector2(69, 89), mouse, 0, 1);
            Assert.That(down.yMin, Is.GreaterThan(mouse.yMax));
            Assert.That(down.center.x, Is.EqualTo(mouse.center.x));
            var scaled = TutorialInstructionLayout.Illustration("tut_mouse", new Vector2(116, 154), 1080, 1.5f);
            Assert.That(1080 - scaled.y, Is.EqualTo(420 * 1.5f));
            Assert.That(scaled.size, Is.EqualTo(mouse.size * 1.5f));
        }

        static void CreateChrome(TutorialController tutorial, VisualElement root)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var type = typeof(TutorialController);
            type.GetField("tutorialHudRoot", flags).SetValue(tutorial, root);
            type.GetField("tutorialNanoHud", flags).SetValue(tutorial, new GameplayNanoHudController(root));
            type.GetMethod("CreateTutorialChrome", flags).Invoke(tutorial, null);
        }

        [Test]
        public void TutorialChromeShowsOnlyEquippedActiveNanoAndKeepsChatInputLocked()
        {
            var owner = new GameObject("Tutorial chrome binding");
            var tutorial = owner.AddComponent<TutorialController>();
            var root = new VisualElement();
            try
            {
                CreateChrome(tutorial, root);
                typeof(TutorialController).GetField("nanoActive", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(tutorial, true);
                Tick(false);
                Assert.That(root.Q("tutorial-active-nano-info").style.display.value, Is.EqualTo(DisplayStyle.None));
                Tick(true);
                Assert.That(root.Q("tutorial-active-nano-info").style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(root.Q<Label>("tutorial-active-nano-name").text, Is.EqualTo("Buttercup"));
                Assert.That(root.Q<Image>("tutorial-active-nano-skill").image, Is.Not.Null);
                Assert.That(root.Q("chat-input").style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(root.Q("chat-send").style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(root.Q<Button>("chat-menu").enabledSelf, Is.False);
            }
            finally
            {
                tutorial.DetachHud();
                Object.DestroyImmediate(owner);
            }
            void Tick(bool equipped) => typeof(TutorialController).GetMethod("TickTutorialChrome", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(tutorial, new object[] { equipped });
        }

        [TestCase(false)]
        [TestCase(true)]
        public void CombatLeaseUsesFiveSecondsOfRealtimeAndSourceFrameSuppression(bool russian)
        {
            Assert.That(TutorialCombatHudPresentation.IsActive(float.NegativeInfinity, 0), Is.False);
            Assert.That(TutorialCombatHudPresentation.IsActive(10, 10), Is.True);
            Assert.That(TutorialCombatHudPresentation.IsActive(10, 15), Is.True, "EndCombatMode clears only when the source timeout is exceeded.");
            Assert.That(TutorialCombatHudPresentation.IsActive(10, 15.001f), Is.False);
            Assert.That(TutorialCombatHudPresentation.IsActive(10, 9), Is.False);
            Assert.That(TutorialCombatHudPresentation.FrameAlpha(0), Is.EqualTo(.5f).Within(.0001));
            Assert.That(TutorialCombatHudPresentation.FrameAlpha(.25f), Is.EqualTo(1).Within(.0001));
            Assert.That(TutorialCombatHudPresentation.FrameAlpha(.75f), Is.EqualTo(0).Within(.0001));

            var owner = new GameObject("Tutorial combat HUD lease");
            var tutorial = owner.AddComponent<TutorialController>();
            var root = new VisualElement();
            try
            {
                typeof(TutorialController).GetProperty(nameof(TutorialController.Russian)).SetValue(tutorial, russian);
                CreateChrome(tutorial, root);
                Assert.That(root.Q<Image>("tutorial-combat-danger").image, Is.EqualTo(FFOne.Content.ContentAssets.Load<Texture2D>(
                    "ui/" + (russian ? "ru" : "en") + "/gameplay/shared/danger")));
                typeof(TutorialController).GetMethod("RecordTutorialCombatResult", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(tutorial, null);
                Tick();
                Assert.That(root.Q("tutorial-combat-frame").style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(root.Q("tutorial-combat-danger").style.display.value, Is.EqualTo(DisplayStyle.None));
                typeof(TutorialController).GetMethod("ReceiveTutorialDamage", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(tutorial, new object[] { 1, FFOne.Content.AvatarDamage.Hit });
                Tick();
                Assert.That(root.Q("tutorial-combat-frame").style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(root.Q("tutorial-combat-danger").style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(root.ElementAt(0).name, Is.EqualTo("tutorial-combat-danger"));
                Assert.That(root.ElementAt(root.childCount - 1).name, Is.EqualTo("tutorial-combat-frame"),
                    "The screen frame must cover the chat and HUD chrome.");
                Set("eventScene", true); Tick();
                Assert.That(root.Q("tutorial-combat-frame").style.display.value, Is.EqualTo(DisplayStyle.None));
                Set("eventScene", false); Tick();
                Assert.That(root.Q("tutorial-combat-frame").style.display.value, Is.EqualTo(DisplayStyle.Flex), "Suppressing an event scene must not clear the live combat lease.");
                Set("tutorialLastDamage", Time.realtimeSinceStartup - 5.1f); Tick();
                Assert.That(root.Q("tutorial-combat-frame").style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(root.Q("tutorial-combat-danger").style.display.value, Is.EqualTo(DisplayStyle.None));
            }
            finally
            {
                tutorial.DetachHud();
                Object.DestroyImmediate(owner);
            }
            void Set(string name, object value) => typeof(TutorialController).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(tutorial, value);
            void Tick() => typeof(TutorialController).GetMethod("TickTutorialChrome", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(tutorial, new object[] { false });
        }

        [Test]
        public void MinimapSplitsAcrossFourTileCornersWithoutGapsOrOutOfRangeUv()
        {
            var samples = new List<TutorialMinimapLayout.Sample>();
            TutorialMinimapLayout.Tiles(new Vector3(2048, 0, 2048), 8, samples);
            Assert.That(samples.Select(s => s.Tile), Is.EquivalentTo(new[] { 9, 10, 13, 14 }));
            Assert.That(samples.Sum(s => s.Destination.width * s.Destination.height), Is.EqualTo(148 * 148).Within(.01));
            foreach (var sample in samples)
            {
                Assert.That(sample.Destination.width, Is.EqualTo(74).Within(.001));
                Assert.That(sample.Destination.height, Is.EqualTo(74).Within(.001));
                Assert.That(sample.Uv.xMin, Is.InRange(0, 1)); Assert.That(sample.Uv.xMax, Is.InRange(0, 1));
                Assert.That(sample.Uv.yMin, Is.InRange(0, 1)); Assert.That(sample.Uv.yMax, Is.InRange(0, 1));
            }
            TutorialMinimapLayout.Tiles(new Vector3(float.NaN, 0, 0), 8, samples);
            Assert.That(samples, Is.Empty);
        }
    }
}
