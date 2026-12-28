using System.Collections;
using System.IO;
using System.Linq;
using FFOne.Content;
using FFOne.Creation;
using FFOne.Network;
using FFOne.UI;
using FFOne.World;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace FFOne.Tests
{
    public sealed class GameplayUiViewTests
    {
        GameObject owner;
        PanelSettings settings;
        RenderTexture target;
        GameplayUiController ui;

        [TestCase("en")]
        [TestCase("ru")]
        public void PlayerTargetShowsLevelHealthAndOnlyActiveNano(string locale)
        {
            var root = new VisualElement();
            var hud = new GameplayTargetHud(root, "peer");
            var actor = new GameObject("test peer").AddComponent<NetworkEntityView>();
            try
            {
                actor.Entity = new WorldEntity { Kind = WorldEntityKind.Player, Id = 42, NanoId = 2, NanoSkill = 4, NanoStamina = 75 };
                hud.SetPlayerPortrait(actor);
                hud.Bind(actor, "Bobby", 1, false, .5f, -1, null, null, locale);
                var target = FFView.RequireClass<VisualElement>(root, "ff-target-info");
                Assert.That(FFView.RequireClass<Label>(target, "ff-target-name").text, Is.EqualTo("Bobby"));
                Assert.That(FFView.InstantiateClass("ui/views/Retrobution/GameplayHud", "world-nameplate")
                    .Q(className: "world-nameplate-vitals"), Is.Null);
                Assert.That(root.Q<Label>(className: "ff-target-level").text, Is.EqualTo("01"));
                Assert.That(root.Q<VisualElement>(className: "ff-target-hp").style.width.value.value, Is.EqualTo(93f));
                var nano = root.Q<VisualElement>(className: "ff-target-nano-info");
                var chat = root.Q<VisualElement>(className: "ff-target-chat");
                Assert.That(nano.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(chat.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                actor.Entity.NanoId = 0;
                actor.Entity.SpecialStateFlags = 0x40;
                hud.Bind(actor, "Bobby", 1, false, .25f, -1, null, null, locale);
                Assert.That(nano.style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(chat.style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(root.Q<VisualElement>(className: "ff-target-hp").style.width.value.value, Is.EqualTo(46.5f));
            }
            finally
            {
                hud.Hide();
                Object.DestroyImmediate(actor.gameObject);
            }
        }

        static IEnumerator WaitForGameTime(float seconds)
        {
            // The EditMode runner can advance past a WaitForSeconds after entering Play Mode.
            float until = Time.time + seconds;
            while (Time.time < until) yield return null;
            yield return null;
        }

        [TestCase(461, GameplayMissionEdge.Start, 769, true)]
        [TestCase(5234, GameplayMissionEdge.Start, 730, true)]
        [TestCase(462, GameplayMissionEdge.Start, 0, false)]
        [TestCase(463, GameplayMissionEdge.Start, 769, false)]
        [TestCase(463, GameplayMissionEdge.Success, 795, false)]
        [TestCase(501, GameplayMissionEdge.Failure, 0, false)]
        [TestCase(1874, GameplayMissionEdge.Failure, 728, false)]
        [TestCase(1910, GameplayMissionEdge.Complete, 701, false)]
        [TestCase(2248, GameplayMissionEdge.Success, 2671, false)]
        [TestCase(2250, GameplayMissionEdge.Start, 2672, true)]
        [TestCase(2250, GameplayMissionEdge.Success, 0, false)]
        [TestCase(2252, GameplayMissionEdge.Start, 2673, false)]
        [TestCase(2253, GameplayMissionEdge.Start, 2673, false)]
        public void MissionCallUsesTheCurrentEdgeAndOnlyTheFirstNanoTask(int id, GameplayMissionEdge edge, int npc, bool nano)
        {
            var task = WorldMissionCatalog.Load().Find(id);
            var call = MissionCall.FromTask(task, edge, "en", tutorial: id is >= 2248 and <= 2254);
            Assert.That(call?.Npc ?? 0, Is.EqualTo(npc));
            if (npc == 0) return;
            Assert.That(call.NanoMission, Is.EqualTo(nano));
            Assert.That(call.Message.Length, Is.GreaterThan(1));
            Assert.That(call.Icon, Is.Not.Null.Or.Empty);
        }

        [UnityTest]
        public IEnumerator MissionCallsLogOnArrivalAndPlayInOrder()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            yield return ExerciseMissionCalls();
        }

        IEnumerator ExerciseMissionCalls()
        {
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var root = panel.Root;
            var sounds = new System.Collections.Generic.List<string>();
            var voices = new System.Collections.Generic.List<(int npc, bool nano)>();
            ui = new GameplayUiController(root, GameplayUiValidationData.Session(), "en", null, null, sounds.Add);
            ui.NanoComPresented = (npc, nano) => voices.Add((npc, nano));
            var actor = owner.AddComponent<NetworkEntityView>();
            actor.Entity = new WorldEntity { Kind = WorldEntityKind.Npc, Id = 83, NpcType = 728, Hp = 100 };
            ui.MissionSpeaker = type => type == actor.Entity.NpcType ? actor : null;
            int contact = 0;
            ui.MissionVoiceRequested = (npc, cue, speaker) =>
            {
                Assert.That(cue, Is.EqualTo("GoodLuck"));
                Assert.That(speaker, Is.Null);
                contact = npc;
            };
            ui.SetInteractionSuspended(true);
            ui.QueueMissionDialogue(5234, GameplayMissionEdge.Start);
            Assert.That(contact, Is.EqualTo(730));
            var catalog = GameplayUiCatalog.Load();
            var chat = root.Query<Label>(className: "ff-chat-message").ToList();
            Assert.That(chat[^2].text, Does.EndWith(catalog.MissionLine(15387)));
            Assert.That(chat[^1].text, Does.EndWith(catalog.MissionLine(15442)));
            Assert.That(root.Q<NanoComMessageCard>(), Is.Null);
            ui.ApplyWorldDisplayPreferences(Newtonsoft.Json.Linq.JObject.Parse("{'display':{'balloon':false}}"));
            ui.QueueMissionDialogue(2250, GameplayMissionEdge.Success);
            Assert.That(root.Q(className: "world-speech--quest"), Is.Null);
            ui.QueueMissionDialogue(463, GameplayMissionEdge.Start);
            int count = root.Query<Label>(className: "ff-chat-message").ToList().Count;
            Assert.That(count, Is.EqualTo(chat.Count + 1));
            ui.Tick(0, null, false);
            var card = root.Q<NanoComMessageCard>();
            Assert.That(card, Is.Not.Null);
            Assert.That(ui.Windows.Open(GameplayWindow.Journal), Is.True);
            yield return WaitForGameTime(.75f);
            Assert.That(voices, Is.Empty);
            Assert.That(card.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            Assert.That(ui.CloseWindow(), Is.True);
            yield return WaitForGameTime(.75f);
            Assert.That(voices, Is.EqualTo(new[] { (730, true) }));
            Assert.That(root.Q<NanoComMessageCard>().Body.text, Is.EqualTo(catalog.MissionLine(15442)));
            SavePreview("quest-call-en");
            yield return WaitForGameTime(GameplayNanoComMessage.NpcLifetime);
            Assert.That(voices, Is.EqualTo(new[] { (730, true), (769, false) }));
            Assert.That(sounds.Count(s => s == "comm_slidein"), Is.EqualTo(2));
            Assert.That(sounds, Does.Not.Contain("comm_slideout"));
            Assert.That(root.Query<Label>(className: "ff-chat-message").ToList().Count, Is.EqualTo(count));
            yield return WaitForGameTime(GameplayNanoComMessage.NpcLifetime);
            Assert.That(root.Q<NanoComMessageCard>(), Is.Null);
            Assert.That(sounds.Count(s => s == "comm_slideout"), Is.EqualTo(1));
        }

        [TestCase("ampfibian", 3)]
        [TestCase("carl", 3)]
        [TestCase("buck", 1)]
        [TestCase("magic_tree", 1)]
        [TestCase("jeff", 2)]
        public void NanoComVoiceTakesResolveInEditor(string ownerName, int count)
        {
            for (int i = 1; i <= count; i++)
            {
                string key = $"audio/voice/en/{ownerName}/commout{i:00}";
                var clip = ContentAssets.Load<AudioClip>(key);
                Assert.That(clip, Is.Not.Null, key);
                Assert.That(clip.length, Is.GreaterThan(0), key);
            }
        }

        [UnityTest]
        public IEnumerator QuestContactAndNanoComHaveIndependentVoices()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            yield return ExerciseQuestVoices();
        }

        IEnumerator ExerciseQuestVoices()
        {
            owner = new GameObject("Quest contact");
            owner.AddComponent<AudioListener>();
            var audio = owner.AddComponent<RetrobutionAudioController>();
            audio.SetMode(RetrobutionAudioController.Mode.Tutorial);
            audio.SetEffectsGain(.5f);
            var contact = audio.PlayServiceVoice("F_Kid1", "GoodLuck", "ru", 1, default, owner.transform);
            var call = audio.PlayServiceVoice("F_Kndop3_gear", "CommOut", "en", 1, default);
            while (!contact.IsCompleted || !call.IsCompleted) yield return null;
            var sources = owner.GetComponentsInChildren<AudioSource>().Where(source => source.clip).ToArray();
            Assert.That(sources.Length, Is.EqualTo(2));
            Assert.That(sources.Single(source => source.spatialBlend == 1).clip.name.Replace("_", ""), Does.Contain("goodluck"));
            var radio = sources.Single(source => source.spatialBlend == 0);
            Assert.That(radio.clip.name.Replace("_", ""), Does.Contain("commout"));
            Assert.That(radio.volume, Is.EqualTo(.35f).Within(.001f));
            string played = null;
            audio.UiCuePlayed += key => played = key;
            audio.PlayUi("nano_creation_complete");
            Assert.That(played, Is.EqualTo("audio/sfx/nano/nano_creation_complete"));
            foreach (string speaker in new[] { "Ice King", "Gunter" })
            {
                var previous = radio.clip;
                var playback = audio.PlayServiceVoice(speaker, "CommOut", "en", 1, default);
                while (!playback.IsCompleted) yield return null;
                Assert.That(radio.clip, Is.Not.Null.And.Not.SameAs(previous), speaker);
            }
            audio.SetMode(RetrobutionAudioController.Mode.World);
            Assert.That(sources.All(source => !source.clip), Is.True);
        }

        [TestCase("ru", 1)]
        [TestCase("en", 2)]
        public void NearbyNpcsShareTheCooldownForTheDisplayedLine(string locale, int expectedLines)
        {
            var root = new VisualElement();
            ui = new GameplayUiController(root, GameplayUiValidationData.Session(), locale, null, null);
            owner = new GameObject("Bark speakers");
            NetworkEntityView Speaker(int id, int type)
            {
                var actor = owner.AddComponent<NetworkEntityView>();
                actor.Entity = new WorldEntity { Kind = WorldEntityKind.Npc, Id = id, NpcType = type, Hp = 100 };
                actor.Definition = WorldNpcCatalog.Load().Find(type);
                return actor;
            }
            var first = Speaker(1, 2631);
            var second = Speaker(2, 735);
            ui.ResolveServiceNpc = id => id == 1 ? first : second;
            int ChatLines() => root.Query<Label>(className: "ff-chat-message").ToList().Count;
            int initial = ChatLines();

            // "Anyone seen Ed?" and "Has anyone seen Ed?" have the same Russian translation.
            ui.ReceiveNpcSpeech(new ProtocolFrame(FusionClient.AmbientBarkReply, ProtocolTravel.Words(1, 129, 1)));
            ui.ReceiveNpcSpeech(new ProtocolFrame(FusionClient.AmbientBarkReply, ProtocolTravel.Words(2, 264, 0)));
            Assert.That(ChatLines() - initial, Is.EqualTo(expectedLines));
            Assert.That(root.Query<Label>(className: "world-speech-copy").ToList().Count, Is.EqualTo(expectedLines));

            ui.ReceiveNpcSpeech(new ProtocolFrame(FusionClient.MissionBarkReply, ProtocolTravel.Words(2, 12)));
            ui.ReceiveNpcSpeech(new ProtocolFrame(FusionClient.MissionBarkReply, ProtocolTravel.Words(1, 12)));
            Assert.That(ChatLines() - initial, Is.EqualTo(expectedLines + 1));
        }

        [Test]
        public void RejectedBarksDoNotExtendTheTenMinuteCooldown()
        {
            ui = new GameplayUiController(new VisualElement(), GameplayUiValidationData.Session(), "en", null, null);
            Assert.True(ui.TryRecordBark("Over here!", 10));
            Assert.True(ui.TryRecordBark("Welcome!", 11));
            Assert.False(ui.TryRecordBark(" Over\nhere! ", 609.99));
            Assert.True(ui.TryRecordBark("Over here!", 610));
        }

        [UnityTest]
        public IEnumerator ConversationGreetingSurvivesTimeoutAndYieldsToQuestSpeech()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var npc = new WorldEntity { Kind = WorldEntityKind.Npc, Id = 12, NpcType = 967, Hp = 100 };
            using var annotations = new GameplayWorldAnnotations(panel.Root);
            annotations.ShowNpcGreeting(npc, "Welcome");
            annotations.ApplyToggles(false, false);
            var text = FFView.RequireClass<Label>(panel.Root, "world-speech-copy");
            yield return WaitForGameTime(7.1f);
            annotations.Tick(null, true, 0, "", null, false, false, "en", npc.Id);
            Assert.That(text.panel, Is.Not.Null);
            Assert.That(text.text, Is.EqualTo("Welcome"));
            annotations.ShowNpcBubble(npc, "Quest", quest: true);
            annotations.ShowNpcBubble(npc, "Ambient");
            Assert.That(text.text, Is.EqualTo("Quest"));
            Assert.That(panel.Root.Q(className: "world-speech--ordinary"), Is.Null);
            yield return WaitForGameTime(7.1f);
            annotations.Tick(null, true, 0, "", null, false, false, "en", npc.Id);
            Assert.That(text.text, Is.EqualTo("Welcome"));
            Assert.That(panel.Root.Q(className: "world-speech--ordinary"), Is.Not.Null);
            annotations.DismissGreeting(npc.Id);
            Assert.That(text.panel, Is.Null);
        }

        [UnityTest]
        public IEnumerator RepeatedQuestLinesTakePriorityOverOrdinarySpeech()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var npc = new WorldEntity { Kind = WorldEntityKind.Npc, Id = 12, NpcType = 795, Hp = 100 };
            using var annotations = new GameplayWorldAnnotations(panel.Root);
            annotations.ShowNpcBubble(npc, "Greeting");
            annotations.ShowNpcBubble(npc, "First", quest: true);
            annotations.ShowNpcBubble(npc, "Ordinary");
            annotations.ShowNpcBubble(npc, "First", quest: true);
            annotations.ShowNpcBubble(npc, "Next", quest: true);
            var label = FFView.RequireClass<Label>(panel.Root, "world-speech-copy");
            Assert.That(label.text, Is.EqualTo("First"));
            Assert.That(panel.Root.Q(className: "world-speech--ordinary"), Is.Null);
            var other = new WorldEntity { Kind = WorldEntityKind.Npc, Id = 13, NpcType = 769, Hp = 100 };
            annotations.ShowNpcBubble(other, "Nearby greeting");
            var yellow = FFView.RequireClass<VisualElement>(panel.Root, "world-speech--quest");
            var green = FFView.RequireClass<VisualElement>(panel.Root, "world-speech--ordinary");
            Assert.That(yellow.parent.IndexOf(yellow), Is.GreaterThan(yellow.parent.IndexOf(green)));
            annotations.DismissGreeting(other.Id);
            foreach (var expected in new[] { "First", "Next" })
            {
                yield return WaitForGameTime(7.1f);
                annotations.Tick(null, false, 0, "", null, false, false, "en", npc.Id);
                Assert.That(label.text, Is.EqualTo(expected));
            }
            annotations.DismissGreeting(npc.Id);
            Assert.That(label.panel, Is.Not.Null);
            yield return WaitForGameTime(7.1f);
            annotations.Tick(null, false, 0, "", null, false, false, "en", npc.Id);
            Assert.That(label.panel, Is.Null);
        }

        [UnityTest]
        public IEnumerator QuestSpeechFollowsTheSelectedNpcAndConfirmedHandIn()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            yield return ExerciseQuestContact();
        }

        IEnumerator ExerciseQuestContact()
        {
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var root = panel.Root;
            var catalog = new CreationCatalog();
            int Item(string category) => (int)catalog.Choices(category, 1)[0]["value"];
            var character = CreationCatalog.Preview(new CharacterCreation
            {
                Style = new CharacterStyle { Gender = 1, FaceStyle = Item("face"), HairStyle = Item("hair"), EyeColor = 1 },
                UpperBodyId = Item("shirt"), LowerBodyId = Item("pants"), FootId = Item("shoes")
            });
            var entry = GameplayUiValidationData.Entry();
            entry.X = 632032; entry.Y = 187177; entry.Z = -5500; entry.Angle = -45;
            var world = owner.AddComponent<NetworkWorldController>();
            var background = new RenderTexture(target.width, target.height, 24);
            try
            {
                world.Begin(character, entry);
                float deadline = Time.realtimeSinceStartup + 120;
                while (!world.IsReady)
                {
                    Assert.That(world.LastError, Is.Null.Or.Empty);
                    Assert.That(Time.realtimeSinceStartup, Is.LessThan(deadline));
                    yield return null;
                }
                world.StartReplication(entry);
                // The conversation camera is advanced by the world movement loop.
                world.InputBlocked = true;
                world.MovementEnabled = true;
                world.View.targetTexture = background;
                var image = new Image { image = background, pickingMode = PickingMode.Ignore };
                image.StretchToParentSize();
                root.Insert(0, image);
                // Spawn relative to the street, after the player has fallen from the entry point.
                var motor = world.Player.GetComponent<CharacterController>();
                deadline = Time.realtimeSinceStartup + 10;
                while (!motor.isGrounded && Time.realtimeSinceStartup < deadline) yield return null;
                Assert.That(motor.isGrounded, Is.True);
                var position = WorldCoordinates.ToServer(world.Player.position + world.Player.forward * 2 + world.Player.right);
                var spawn = ProtocolTravel.Words(1001, 795, 100, 0, position.x, position.y, position.z, 135, 0);
                world.Replicas.Receive(new ProtocolFrame(ProtocolWorld.NpcEnter, spawn));
                var npc = world.Replicas.FindNpc(1001);
                var session = GameplayUiValidationData.Session();
                ui = new GameplayUiController(root, session, "ru", null, null);
                ui.MissionSpeaker = type => type == npc.Entity.NpcType ? npc : null;
                session.MissionEdge += ui.QueueMissionDialogue;
                int ends = 0;
                ui.ConfigureMissions(null, (task, id) =>
                {
                    Assert.That((task, id), Is.EqualTo((461, 1001)));
                    ends++;
                    return System.Threading.Tasks.Task.CompletedTask;
                }, null, null);
                IEnumerator Show(float seconds, string name)
                {
                    float until = Time.time + seconds;
                    do
                    {
                        world.ConversationNpcId = ui.ConversationNpcId;
                        ui.UpdateWorldAnnotations(world, ui.Windows.IsOpen, null);
                        yield return null;
                    } while (Time.time < until);
                    SavePreview("quest-" + name + "-ru");
                }
                session.ApplyFrame(new ProtocolFrame(0x3100001c, ProtocolTravel.Words(461, 0)));
                yield return Show(1, "nano");
                Assert.That(root.Q<NanoComMessageCard>().Body.text, Is.EqualTo(GameplayUiCatalog.Load().MissionLine(10821, "ru")));
                ui.OpenNpcConversation(npc.Entity);
                yield return Show(1, "contact");
                Assert.That(ends, Is.Zero);
                Assert.That(ui.Windows.Current, Is.EqualTo(GameplayWindow.NpcMissions));
                Assert.That(float.IsFinite(world.ConversationHeadTop), Is.True);
                var menu = FFView.RequireClass<VisualElement>(ui.Windows.View, "npc-mission-panel");
                var greeting = FFView.RequireClass<VisualElement>(root, "world-speech--ordinary");
                Assert.That(greeting.worldBound.Overlaps(menu.worldBound), Is.False);
                Submit(FFView.RequireClass<Button>(ui.Windows.View.Q(className: "npc-mission-active"), "npc-mission-option"));
                Assert.That(ends, Is.EqualTo(1));
                Assert.That(root.Q(className: "world-speech--quest"), Is.Null);
                // The selected live NPC has priority even if the type lookup misses it.
                ui.MissionSpeaker = _ => null;
                session.ApplyFrame(new ProtocolFrame(0x3100001e, ProtocolTravel.Words(461)));
                Assert.That(root.Q(className: "world-speech--ordinary"), Is.Null);
                Assert.That(root.Q(className: "world-speech--quest"), Is.Not.Null);
                yield return Show(.5f, "speech");
                var bubble = FFView.RequireClass<VisualElement>(root, "world-speech--quest");
                Assert.That(bubble.ClassListContains("world-annotation--visible"), Is.True);
                Assert.That(bubble.worldBound.Overlaps(ui.Windows.View.Q(className: "npc-mission-panel").worldBound), Is.False);
                Assert.That(bubble.Q<Label>().text, Is.EqualTo(GameplayUiCatalog.Load().MissionLine(2544, "ru")));
                Submit(FFView.RequireClass<Button>(ui.Windows.View, "npc-mission-close"));
                yield return Show(1, "return");
                Assert.That(bubble.panel, Is.Not.Null);
                Assert.That(bubble.pickingMode, Is.EqualTo(PickingMode.Ignore));
                Assert.That(bubble.worldBound.Overlaps(root.Q<NanoComMessageCard>().worldBound), Is.False);
            }
            finally
            {
                if (world.View) world.View.targetTexture = null;
                world.Stop();
                background.Release();
                Object.Destroy(background);
            }
        }

        [TestCase(1, 1, "mission/npc/edd_icon", 21, 21)]
        [TestCase(1, 2, "mission/npc/dexter_icon", 19, 18)]
        [TestCase(1, 3, "mission/npc/mojo_icon", 18, 22)]
        [TestCase(1, 4, "mission/npc/ben_icon", 18, 18)]
        [TestCase(1, 5, "mission/npc/compu_icon", 21, 12)]
        [TestCase(1, 0, "journal/world_banner", 547, 74)]
        [TestCase(1, 6, "journal/world_banner", 547, 74)]
        [TestCase(2, 1, "journal/world_banner", 547, 74)]
        [TestCase(3, 0, "journal/world_banner", 547, 74)]
        public void NpcMissionOptionsUseTransparentGuideOrWorldArt(int type, int guide, string art, int width, int height)
        {
            var rule = new FFOne.World.WorldMissionDefinition { MissionType = type, RequiredGuide = guide };
            Assert.That(GameplayNpcMissionView.OptionIconAddress(rule), Is.EqualTo("ui/en/gameplay/" + art));
            var image = new Texture2D(2, 2);
            try
            {
                Assert.That(image.LoadImage(File.ReadAllBytes("Assets/UI/Artwork/en/gameplay/" + art + ".png")), Is.True);
                Assert.That((image.width, image.height), Is.EqualTo((width, height)));
                Assert.That(image.GetPixel(0, image.height - 1).a, Is.Zero);
            }
            finally { Object.DestroyImmediate(image); }
        }

        [TestCase("ru", "машину времени", "Шокопроводов")]
        [TestCase("en", "time machine", "Shocktanglers")]
        public void GuideOfferDoesNotReuseThePreviousMissionHandIn(string language, string offer, string handIn)
        {
            var catalog = GameplayUiCatalog.Load();
            Assert.That(catalog.Mission(492, language).CompletionDescription, Does.Contain(handIn));
            foreach (int id in new[] { 613, 614, 616 })
            {
                var mission = catalog.Mission(id, language);
                Assert.That(mission.OfferDescription, Does.Contain(offer).And.Not.Contain(handIn));
                Assert.That(mission.OfferDescription, Is.EqualTo(catalog.MissionLine(3216, language)));
                Assert.That(mission.OfferDescription, Is.Not.EqualTo(mission.CompletionDescription));
            }
            Assert.That(catalog.Mission(489, language).ActiveDescription,
                Is.EqualTo(LocalizationCatalog.Lookup("content.mission.task.489.task_description", language)));
            Assert.That(catalog.Mission(613, language).Objective, Is.Not.EqualTo(catalog.Mission(616, language).Objective));
        }

        [TestCase("ru", "Номер Два", "Номер Пять")]
        [TestCase("en", "Numbuh Two", "Numbuh Five")]
        public void GoingPlacesFollowsBothStationsBackToTheReward(string language, string sender, string oldContact)
        {
            var catalog = GameplayUiCatalog.Load();
            var rules = FFOne.World.WorldMissionCatalog.Load();
            var first = rules.Find(657);
            Assert.AreEqual(3273, first.GiverNpc);
            Assert.AreEqual(658, first.NextTask);
            Assert.AreEqual(660, rules.Find(first.NextTask).NextTask);
            foreach (var (id, npc, number) in new[] { (657, 967, "599"), (658, 968, "808"), (660, 967, "599") })
            {
                var copy = catalog.Mission(id, language);
                Assert.AreEqual(npc, rules.Find(id).EndNpc);
                Assert.That(copy.OfferDescription, Is.EqualTo(catalog.MissionLine(3423, language)));
                Assert.That(copy.OfferDescription, Does.Contain(sender).And.Not.Contain(oldContact));
                Assert.That(copy.Objective, Does.Contain(number));
                Assert.That(copy.ActiveDescription, Does.Contain(number));
                Assert.That(copy.CompletedSummary, Does.Contain("1337"));
            }
            Assert.That(catalog.MissionLine(3439, language), Does.Contain("599"));
            Assert.That(catalog.MissionLine(rules.Find(660).SuccessDialogue.BubbleString, language), Does.Contain("1337"));
        }

        [TestCase("ru")]
        [TestCase("en")]
        public void MissionStagesKeepTheirOwnOfferAndCompletionText(string language)
        {
            var catalog = GameplayUiCatalog.Load();
            var rules = FFOne.World.WorldMissionCatalog.Load();
            foreach (var group in rules.Tasks.GroupBy(task => task.MissionId))
            {
                var first = catalog.Mission(group.First().TaskId, language);
                foreach (var rule in group.Skip(1))
                {
                    var stage = catalog.Mission(rule.TaskId, language);
                    var context = $"{language} mission {group.Key}, task {rule.TaskId}";
                    Assert.AreEqual(first.Title, stage.Title, context);
                    Assert.AreEqual(first.OfferDescription, stage.OfferDescription, context);
                    Assert.AreEqual(first.CompletionDescription, stage.CompletionDescription, context);
                    Assert.AreEqual(first.CompletedSummary, stage.CompletedSummary, context);
                }
            }
            Assert.That(catalog.Mission(458, language).ActiveDescription, Is.EqualTo(catalog.MissionLine(2522, language)));
            Assert.That(catalog.Mission(5068, language).Objective, Does.Contain("2020"));
        }

        [TestCase("ru")]
        [TestCase("en")]
        public void JournalUsesTheCurrentObjectiveAndStageText(string language)
        {
            var catalog = GameplayUiCatalog.Load();
            Assert.AreEqual(catalog.MissionLine(16114, language), catalog.Mission(469, language).Objective);
            foreach (var (task, line) in new[] { (5254, 16065), (5255, 16066), (5258, 16087), (5260, 16097) })
                Assert.That(catalog.Mission(task, language).ActiveDescription, Is.EqualTo(catalog.MissionLine(line, language)), $"Task {task}");
        }

        [Test]
        public void JournalPreviewSearchDistinguishesTaskMissionAndSpeakerIds()
        {
            var rule = FFOne.World.WorldMissionCatalog.Load().Find(657);
            bool Matches(string query) => FFOne.Editor.Integration.MissionJournalPreview.MatchesTask(rule, "657  Going Places", query);
            Assert.True(Matches("task 657"));
            Assert.True(Matches("ЭТАП 657"));
            Assert.True(Matches("миссия 533"));
            Assert.True(Matches("npc 967"));
            Assert.False(Matches("task 65"));
            Assert.False(Matches("mission 657"));
            Assert.False(Matches("нпс 0"));
            Assert.True(Matches("places"));
        }

        [Test]
        public void OhBrotherHasSeparateEnglishAndRussianJournalText()
        {
            var catalog = GameplayUiCatalog.Load();
            var english = catalog.Mission(5261, "en");
            var russian = catalog.Mission(5261, "ru");
            StringAssert.Contains("Numbuh 750", english.Objective);
            StringAssert.Contains("750", russian.Objective);
            Assert.AreNotEqual(english.OfferDescription, russian.OfferDescription);
            foreach (var task in FFOne.World.WorldMissionCatalog.Load().Tasks.Where(t => t.MissionId is >= 921 and <= 923))
            {
                var copy = catalog.Mission(task.TaskId, "en");
                foreach (var field in new[] { copy.Title, copy.Objective, copy.OfferDescription, copy.ActiveDescription,
                    copy.CompletionDescription, copy.CompletedSummary })
                    StringAssert.DoesNotMatch("[А-Яа-яЁё]", field ?? "", $"Task {task.TaskId}");
            }
        }

        [Test]
        public void RewardGainIgnoresAppearanceAndTimeLimitChanges()
        {
            var before = new GameplayItemState(2, 9, 1, 3, 0);
            Assert.True(before.IsGainOver(default));
            Assert.True(new GameplayItemState(2, 9, 1, 4, 0).IsGainOver(before));
            Assert.True(new GameplayItemState(2, 9, 2, 1, 0).IsGainOver(before));
            Assert.False(new GameplayItemState(2, 9, 1, 0x10003, 50).IsGainOver(before));
            Assert.False(new GameplayItemState(2, 9, 1, 2, 0).IsGainOver(before));
            Assert.False(default(GameplayItemState).IsGainOver(before));
        }

        [Test]
        public void MissionIconUsesServiceFrameAndLetsTheButtonHandleInput()
        {
            var row = FFView.InstantiateClass("ui/views/Retrobution/MissionJournal", "npc-service-action");
            var icon = FFView.RequireClass<Image>(row, "npc-service-icon");
            Assert.That(icon.pickingMode, Is.EqualTo(PickingMode.Ignore));
            Assert.That(icon.Query<VisualElement>(className: "npc-service-line").ToList().Count, Is.EqualTo(3));
        }

        [UnityTest]
        public IEnumerator NpcSpeechFitsTheSkinAndPointsToTheSpeakerAtScreenEdges()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var root = panel.Root;
            foreach (string role in new[] { "world-speech--ordinary", "world-speech--quest" })
            {
                var view = FFView.InstantiateClass("ui/views/Retrobution/GameplayHud", "world-speech");
                view.AddToClassList(role);
                view.AddToClassList("world-annotation--visible");
                var label = FFView.RequireClass<Label>(view, "world-speech-copy");
                var tail = FFView.RequireClass<VisualElement>(view, "world-speech-tail");
                root.Add(view);
                GameplayWorldAnnotations.SetNpcSpeech(label, "OK!");
                yield return null; yield return null;
                Assert.That(view.layout.width, Is.EqualTo(108).Within(1));
                Assert.That(label.resolvedStyle.fontSize, Is.EqualTo(10));
                Assert.That(view.pickingMode, Is.EqualTo(PickingMode.Ignore));
                Assert.That(tail.pickingMode, Is.EqualTo(PickingMode.Ignore));
                foreach (string locale in new[] { "ru", "en" })
                {
                    string line = LocalizationCatalog.Lookup("content.tabledata.npc.npc_barker.62.str_comment1", locale);
                    GameplayWorldAnnotations.SetNpcSpeech(label, line);
                    yield return null; yield return null;
                    Assert.That(view.layout.width, Is.EqualTo(308).Within(1));
                    Assert.That(label.contentRect.width, Is.EqualTo(280).Within(1));
                    var measured = label.MeasureTextSize(label.text, label.contentRect.width,
                        VisualElement.MeasureMode.AtMost, 0, VisualElement.MeasureMode.Undefined);
                    Assert.That(measured.y, Is.LessThanOrEqualTo(label.contentRect.height + 1));
                    foreach (float x in new[] { .05f, .95f, .5f })
                    {
                        GameplayWorldAnnotations.PlaceAnnotation(view, root, new Vector3(x, .5f, 1), 20, tail);
                        yield return null; yield return null;
                        Assert.That(view.worldBound.xMin, Is.GreaterThanOrEqualTo(-1));
                        Assert.That(view.worldBound.xMax, Is.LessThanOrEqualTo(root.worldBound.xMax + 1));
                        Assert.That(tail.worldBound.center.x, Is.EqualTo(x * root.layout.width).Within(4));
                        Assert.That(tail.worldBound.yMin, Is.EqualTo(label.worldBound.yMax).Within(1));
                    }
                }
                view.RemoveFromHierarchy();
            }
        }

        [UnityTest]
        public IEnumerator SourceGameplayViewsRenderBindAndKeepHitTargetsAcrossResolutions()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            yield return Exercise();
        }

        [UnityTest]
        public IEnumerator InventoryDetailsUseRetrobutionFramesAndLocalizedNanoNames()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            foreach (string locale in new[] { "ru", "en" })
            {
                var entry = GameplayUiValidationData.Entry();
                entry.RawLoadData[66] = 1;
                void Put(int offset, short type, short id)
                {
                    FFOne.Network.Protocol0104.Write16(entry.RawLoadData, offset, type);
                    FFOne.Network.Protocol0104.Write16(entry.RawLoadData, offset + 2, id);
                    FFOne.Network.Protocol0104.Write32(entry.RawLoadData, offset + 4, 1);
                }
                Put(148, 1, 559); // Equipped shirt for the comparison popup
                Put(244, 2, 89); // Basic Battle Cargos
                Put(256, 9, 3);  // Level 1 SOOPER crate
                Put(268, 0, 776);
                Put(280, 1, 18);
                var session = GameplayUiValidationData.Session();
                session.SetWorld(entry);
                ui = new GameplayUiController(panel.Root, session, locale, () => { }, () => { });
                using var client = new FFOne.Network.FusionClient();
                ui.ConfigureServices(client, default);
                ui.DeleteItem = _ => System.Threading.Tasks.Task.CompletedTask;
                int movedTo = -1;
                ui.SetItemMover((from, source, to, destination) =>
                {
                    movedTo = destination;
                    return System.Threading.Tasks.Task.CompletedTask;
                });
                Assert.That(ui.Windows.Open(GameplayWindow.Inventory), Is.True);
                yield return null; yield return null;
                var root = ui.Windows.View;
                foreach (var (opener, frame, preview) in new[]
                {
                    ("inventory-slot-0", "equip-popup", "inventory-pants"),
                    ("equipment-type-1", "unequip-popup", "inventory-equipped"),
                    ("inventory-slot-1", "use-dialog", "inventory-crate")
                })
                {
                    var slot = FFView.Require<Button>(root, opener);
                    Submit(slot);
                    yield return null; yield return null;
                    var detail = ui.ActiveInventoryDetail;
                    Assert.That(detail, Is.Not.Null, opener);
                    Assert.That(FFView.RequireClass<TemplateContainer>(detail, "inventory-detail-comparison").resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
                    var art = FFView.RequireClass<VisualElement>(detail, "inventory-detail-art").resolvedStyle.backgroundImage;
                    Assert.That(AssetDatabase.GetAssetPath((Object)art.texture ?? art.sprite), Does.EndWith("/" + frame + ".png"));
                    var action = FFView.RequireClass<Button>(detail, "inventory-detail-action");
                    var trash = FFView.RequireClass<Button>(detail, "inventory-detail-trash");
                    Assert.That(action.enabledInHierarchy, Is.True);
                    AssertFits(action);
                    Assert.That(root.panel.Pick(action.worldBound.center), Is.SameAs(action));
                    Assert.That(trash.resolvedStyle.display == DisplayStyle.None, Is.EqualTo(opener == "equipment-type-1"));
                    if (opener == "inventory-slot-0")
                    {
                        Assert.That(FFView.RequireClass<Label>(detail, "inventory-detail-level").resolvedStyle.color, Is.EqualTo(new Color(1, 1, 0)));
                        Assert.That(FFView.RequireClass<Label>(detail, "croc-trade").resolvedStyle.color, Is.EqualTo(Color.green));
                        Assert.That(FFView.RequireClass<Label>(detail, "inventory-rating-defense").text, Is.EqualTo("41"));
                    }
                    else if (opener == "inventory-slot-1")
                    {
                        Assert.That(FFView.RequireClass<VisualElement>(detail, "inventory-detail-ratings").resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
                        Assert.That(action.text, Is.EqualTo(locale == "ru" ? "ОТКРЫТЬ" : "OPEN"));
                    }
                    SavePreview(preview + "-" + locale);
                    var close = FFView.RequireClass<Button>(detail, "inventory-detail-close");
                    close.Focus();
                    Submit(close);
                    yield return null;
                    Assert.That(root.panel.focusController.focusedElement, Is.SameAs(slot));
                    Assert.That(ui.TakeDetailFocus(panel.Root), Is.Null);
                    Assert.That(ui.TakeDetailFocus(root), Is.SameAs(slot));
                    Assert.That(ui.TakeDetailFocus(root), Is.Null);
                }

                Submit(FFView.Require<Button>(root, "inventory-slot-3"));
                yield return null; yield return null;
                var popup = ui.ActiveInventoryDetail;
                var primary = FFView.RequireClass<TemplateContainer>(popup, "inventory-detail-primary");
                var comparison = FFView.RequireClass<TemplateContainer>(popup, "inventory-detail-comparison");
                Assert.That(FFView.RequireClass<Label>(comparison, "inventory-detail-title").text, Is.EqualTo(GameplayUiCatalog.Load().Item(1, 559, locale).Name));
                Assert.That(FFView.RequireClass<Label>(primary, "inventory-rating-defense").ClassListContains("inventory-rating--worse"), Is.True);
                Assert.That(FFView.RequireClass<Button>(comparison, "inventory-detail-action").resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
                var dismiss = FFView.RequireClass<Button>(comparison, "inventory-detail-close");
                foreach (var size in new[] { new Vector2(1920, 1080), new Vector2(800, 600) })
                {
                    panel.Root.style.width = size.x;
                    panel.Root.style.height = size.y;
                    yield return null; yield return null;
                    var left = FFView.RequireClass<VisualElement>(comparison, "inventory-detail-window").worldBound;
                    var right = FFView.RequireClass<VisualElement>(primary, "inventory-detail-window").worldBound;
                    Assert.That(left.width, Is.GreaterThan(0));
                    Assert.That(left.xMin, Is.GreaterThanOrEqualTo(0));
                    Assert.That(left.xMax, Is.LessThan(right.xMin));
                    Assert.That(right.xMax, Is.LessThanOrEqualTo(size.x));
                    Assert.That(left.yMax, Is.LessThanOrEqualTo(size.y));
                    Assert.That(left.yMin, Is.EqualTo(right.yMin).Within(1));
                    Assert.That(root.panel.Pick(dismiss.worldBound.center), Is.SameAs(dismiss));
                    SavePreview("inventory-compare-" + locale + "-" + (int)size.x);
                }
                Submit(dismiss);
                panel.Root.style.width = 1920;
                panel.Root.style.height = 1080;
                yield return null; yield return null;
                Assert.That(comparison.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
                Assert.That(ui.ActiveInventoryDetail, Is.SameAs(popup));
                Submit(FFView.RequireClass<Button>(primary, "inventory-detail-close"));
                Submit(FFView.RequireClass<Button>(root, "inventory-nanos-tab"));
                yield return null; yield return null;
                var nanos = FFView.RequireClass<VisualElement>(root, "nano-inventory-slots");
                Assert.That(nanos[4].name, Is.EqualTo("inventory-nano-39"));
                var finn = FFView.Require<Button>(nanos, "inventory-nano-45");
                FFView.RequireClass<ScrollView>(root, "nano-inventory-grid").ScrollTo(finn);
                yield return null;
                Submit(finn);
                yield return null; yield return null;
                var card = ui.ActiveInventoryDetail;
                Assert.That(FFView.RequireClass<Label>(card, "nano-station-description").text, Is.EqualTo(locale == "ru" ? "Нано Финна" : "Finn Nano"));
                SavePreview("inventory-finn-" + locale);
                Submit(FFView.Require<Button>(card, "close-nano-card"));
                Assert.That(ui.TakeDetailFocus(root), Is.SameAs(finn));
                Submit(FFView.RequireClass<Button>(root, "inventory-equipment-tab"));
                yield return null;
                Submit(FFView.Require<Button>(root, "inventory-slot-2"));
                yield return null; yield return null;
                var secondary = FFView.RequireClass<Button>(ui.ActiveInventoryDetail, "inventory-detail-secondary");
                Assert.That(FFView.RequireClass<Label>(ui.ActiveInventoryDetail, "croc-type").text, Is.EqualTo(locale == "ru" ? "Ближний бой" : "Melee"));
                Assert.That(FFView.RequireClass<Label>(ui.ActiveInventoryDetail, "croc-range").text, Is.EqualTo(locale == "ru" ? "Короткая" : "Short"));
                Assert.That(FFView.RequireClass<Label>(ui.ActiveInventoryDetail, "croc-trade").resolvedStyle.color, Is.EqualTo(Color.red));
                Assert.That(root.panel.Pick(secondary.worldBound.center), Is.SameAs(secondary));
                SavePreview("inventory-weapon-" + locale);
                Submit(secondary);
                Assert.That(movedTo, Is.EqualTo(7));
                ui.Dispose();
                ui = null;
            }
        }

        [UnityTest]
        public IEnumerator LocalizedVendorRedeemAndMissionOptions()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var root = panel.Root;
            foreach (string locale in new[] { "ru", "en" })
            {
                ui = new GameplayUiController(root, GameplayUiValidationData.Session(), locale, () => { }, () => { });
                // Install a received listing without opening a socket or issuing a purchase.
                const int vendorId = 651;
                SetServiceField("serviceNpc", new FFOne.Network.WorldEntity
                {
                    Kind = FFOne.Network.WorldEntityKind.Npc, Id = 1, NpcType = vendorId, Hp = 1
                });
                SetServiceField("serviceDefinition", FFOne.World.WorldNpcCatalog.Load().Find(vendorId));
                SetServiceField("vendorListings", new[]
                {
                    new FFOne.Network.VendorListing
                    {
                        VendorId = vendorId, SourceSlot = 0, Price = 100,
                        Item = new FFOne.Network.EquipmentItem { ItemType = 0, ItemId = 366, Option = 1 }
                    }
                });
                Assert.That(ui.Windows.Open(GameplayWindow.Service), Is.True);
                yield return new WaitForSecondsRealtime(1.1f);
                yield return null;
                var shop = FFView.RequireClass<VisualElement>(root, "vendor-panel");
                var stuff = shop.Query<Button>(className: "vendor-button").ToList().Single();
                Assert.That(stuff.ClassListContains("vendor-stuff"), Is.True);
                AssertFits(FFView.RequireClass<Label>(stuff, "retro-text"));
                var buy = FFView.RequireClass<Button>(shop, "vendor-buy");
                var restore = FFView.RequireClass<Button>(shop, "vendor-restore");
                Assert.That(buy.worldBound.xMax, Is.LessThanOrEqualTo(restore.worldBound.xMin + .1f));
                Assert.That(root.panel.Pick(restore.worldBound.center), Is.SameAs(restore));
                AssertFits(FFView.RequireClass<Label>(shop, "vendor-buy-label"));
                AssertFits(FFView.RequireClass<Label>(shop, "vendor-restore-label"));
                Assert.That(shop.Q<Button>(className: "vendor-row"), Is.Not.Null);
                SavePreview("vendor-buy-" + locale);
                Submit(FFView.RequireClass<Button>(shop, "vendor-row"));
                yield return null; yield return null;
                var cancelSale = FFView.RequireClass<Button>(root, "vendor-cancel");
                var acceptSale = FFView.RequireClass<Button>(root, "vendor-confirm");
                Assert.That(root.panel.focusController.focusedElement, Is.Not.InstanceOf<Button>());
                Assert.That(acceptSale.resolvedStyle.paddingLeft, Is.GreaterThanOrEqualTo(6));
                Assert.That(acceptSale.resolvedStyle.paddingRight, Is.GreaterThanOrEqualTo(6));
                Assert.That(cancelSale.resolvedStyle.fontSize, Is.EqualTo(acceptSale.resolvedStyle.fontSize).Within(.1f));
                AssertFits(acceptSale);
                AssertFits(cancelSale);
                cancelSale.Focus();
                Assert.That(root.panel.focusController.focusedElement, Is.SameAs(cancelSale));
                Submit(cancelSale);
                yield return null;
                Submit(restore);
                yield return null; yield return null;
                Assert.That(shop.ClassListContains("vendor-panel--buyback"), Is.True);
                Assert.That(shop.Q<Button>(className: "vendor-row"), Is.Null);
                SavePreview("vendor-buyback-" + locale);
                Submit(buy);
                Assert.That(shop.ClassListContains("vendor-panel--buyback"), Is.False);
                Submit(stuff);
                yield return null; yield return null;
                Assert.That(ui.Windows.Current, Is.EqualTo(GameplayWindow.Inventory));

                int sends = 0;
                ui.SetChatSender(_ => { sends++; return System.Threading.Tasks.Task.CompletedTask; });
                var redeem = FFView.RequireClass<Button>(ui.Windows.View, "inventory-redeem");
                Submit(redeem);
                yield return null; yield return null;
                var body = FFView.RequireClass<Label>(root, "gameplay-prompt-body");
                var field = FFView.RequireClass<TextField>(root, "gameplay-prompt-value");
                var confirm = FFView.RequireClass<Button>(root, "gameplay-prompt-confirm");
                AssertFits(confirm);
                Assert.That(field.worldBound.width, Is.EqualTo(body.worldBound.width).Within(1));
                string hint = body.text;
                SavePreview("redeem-" + locale);
                field.value = "x";
                Submit(confirm);
                yield return null; yield return null;
                Assert.That(sends, Is.Zero);
                Assert.That(body.text, Is.Not.EqualTo(hint));
                Assert.That(body.ClassListContains("gameplay-prompt-body--error"), Is.True);
                SavePreview("redeem-invalid-" + locale);
                field.value = new string('X', 32);
                Assert.That(body.text, Is.EqualTo(hint));
                Assert.That(field.value.Length, Is.EqualTo(32));
                yield return null; yield return null;
                SavePreview("redeem-edit-" + locale);
                Submit(FFView.RequireClass<Button>(root, "gameplay-prompt-cancel"));
                Assert.That(root.Q(className: "gameplay-prompt"), Is.Null);
                ui.CloseWindow();

                var menu = GameplayNpcMissionView.Instantiate();
                var mission = FFOne.World.WorldMissionCatalog.Load().Find(613);
                GameplayNpcMissionView.Bind(menu, LocalizationCatalog.Lookup("content.npc." + mission.GiverNpc + ".name", locale),
                    locale, System.Array.Empty<FFOne.World.WorldMissionDefinition>(), new[] { mission }, _ => { }, menu.RemoveFromHierarchy);
                UiLayers.For(root).Add(menu, UiLayer.Window);
                yield return null; yield return null;
                var icon = FFView.RequireClass<Image>(menu, "npc-mission-option-icon");
                Assert.That(icon.image, Is.Not.Null);
                Assert.That(icon.image, Is.SameAs(FFWidgets.Texture("ui/en/gameplay/mission/npc/compu_icon")));
                Assert.That(icon.layout.width, Is.EqualTo(21).Within(.5f));
                Assert.That(icon.layout.height, Is.EqualTo(12).Within(.5f));
                SavePreview("mission-guide-" + locale);
                Submit(FFView.RequireClass<Button>(menu, "npc-mission-close"));
                ui.Dispose();
                ui = null;
            }

            void SetServiceField(string field, object data)
            {
                typeof(GameplayUiController).GetField(field, System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.NonPublic).SetValue(ui, data);
            }
        }

        static void AssertFits(TextElement caption)
        {
            float width = caption.MeasureTextSize(caption.text, 0, VisualElement.MeasureMode.Undefined,
                0, VisualElement.MeasureMode.Undefined).x;
            Assert.That(width, Is.LessThanOrEqualTo(caption.contentRect.width + 1), caption.text);
        }

        [UnityTest]
        public IEnumerator LauncherSightFitsTheViewportAndRestoresTheHudOnExit()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var root = panel.Root;
            ui = new GameplayUiController(root, GameplayUiValidationData.Session(), "en", null, null);
            var layers = UiLayers.For(root);
            var hud = layers.Host(UiLayer.Hud);
            var chat = FFView.RequireClass<VisualElement>(hud, "ff-chat-root");
            ui.ShowLauncher(true, 0);
            var sight = FFView.RequireClass<VisualElement>(layers.Host(UiLayer.Window), "world-launcher");
            var cross = FFView.RequireClass<VisualElement>(sight, "world-launcher-cross");
            var gauge = FFView.RequireClass<VisualElement>(sight, "world-launcher-gauge");
            var bar = FFView.RequireClass<VisualElement>(sight, "world-launcher-power");
            var title = FFView.RequireClass<Label>(sight, "world-launcher-title");
            var tip = FFView.RequireClass<Label>(sight, "world-launcher-tip");
            var shades = sight.Query<VisualElement>(className: "world-launcher-shade").ToList();
            Assert.That(shades.Count, Is.EqualTo(4));
            Assert.That(ui.InputBlocked, Is.False, "The launcher owns its own input while aiming.");
            foreach (var size in new[] { new Vector2(1920, 1080), new Vector2(800, 600) })
            {
                root.style.width = size.x;
                root.style.height = size.y;
                foreach (var locale in new[] { "en", "ru" })
                {
                    ui.SetLanguage(locale);
                    ui.ShowLauncher(true, 0);
                    yield return null;
                    yield return null;
                    Assert.That(hud.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
                    foreach (var shade in shades)
                    {
                        Assert.That(shade.resolvedStyle.backgroundImage.texture, Is.Null);
                        Assert.That(shade.resolvedStyle.backgroundColor.a, Is.EqualTo(.8f).Within(.005f));
                    }
                    Assert.That(chat.parent, Is.SameAs(hud));
                    Assert.That(cross.worldBound.width, Is.EqualTo(cross.worldBound.height).Within(1));
                    Assert.That(Vector2.Distance(cross.worldBound.center, root.worldBound.center), Is.LessThan(1.5f));
                    Assert.That(gauge.worldBound.xMin, Is.GreaterThanOrEqualTo(root.worldBound.xMin));
                    Assert.That(gauge.worldBound.xMax, Is.LessThan(cross.worldBound.xMin));
                    Assert.That(title.text, Is.EqualTo(locale == "ru" ? "МОЩНОСТЬ" : "POWER"));
                    AssertFits(title);
                    Assert.That(tip.text, Does.Contain(locale == "ru" ? "ПРОБЕЛ" : "SPACE"));
                    Assert.That(tip.worldBound.yMax, Is.LessThanOrEqualTo(root.worldBound.yMax));
                    Assert.That(tip.worldBound.height, Is.GreaterThan(0));
                    Assert.That(bar.layout.y, Is.EqualTo(gauge.layout.height * 499 / 595).Within(1));
                    ui.ShowLauncher(true, 1);
                    yield return null;
                    yield return null;
                    Assert.That(bar.layout.y, Is.EqualTo(gauge.layout.height * 30 / 595).Within(1));
                    SavePreview("launcher-" + locale + "-" + (int)size.x);
                }
            }
            ui.ShowLauncher(false, 0);
            yield return null;
            Assert.That(sight.parent, Is.Null);
            Assert.That(hud.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(chat.parent, Is.SameAs(hud));
            Assert.That(ui.Windows.Open(GameplayWindow.NanoCom), Is.True);
            Assert.That(chat.parent, Is.SameAs(layers.Host(UiLayer.Window)));
            ui.Windows.Close();
            ui.ShowLauncher(true, .5f);
            ui.Dispose();
            ui = null;
            Assert.That(hud.ClassListContains("ff-hud--launcher"), Is.False);
            Assert.That(root.Q(className: "world-launcher"), Is.Null);
        }

        [UnityTest]
        public IEnumerator MapHintWaitsForAcceptedTaskAndOnlyAppearsOnce()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            yield return ExerciseMapHint();
        }

        IEnumerator ExerciseMapHint()
        {
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var session = GameplayUiValidationData.Session();
            session.SetLocalPosition(new Vector3(4095, 0, 4160));
            ui = new GameplayUiController(panel.Root, session, "en", null, null);
            var recorded = new System.Collections.Generic.List<int>();
            ui.ConfigureFirstUse(GameplayUiValidationData.Entry(), id =>
            {
                recorded.Add(id);
                return System.Threading.Tasks.Task.CompletedTask;
            });
            ui.PresentMap(0);
            Assert.That(ui.Windows.Open(GameplayWindow.Map), Is.True);
            ui.CloseWindow();
            Assert.That(session.ApplyFrame(new ProtocolFrame(0x3100001d, ProtocolTravel.Words(467, 1))), Is.True);
            Assert.That(recorded, Is.Empty);
            Assert.That(session.ApplyFrame(new ProtocolFrame(0x3100001c, ProtocolTravel.Words(467, 0))), Is.True);
            ui.Tick(0, null, false);
            var hint = FFView.RequireClass<Label>(panel.Root, "ff-world-welcome-body");
            Assert.That(hint.text, Does.Contain("comes with a map"));
            Assert.That(session.ApplyFrame(new ProtocolFrame(0x3100001c, ProtocolTravel.Words(613, 0))), Is.True);
            Assert.That(recorded.Count(id => id == 15), Is.EqualTo(1));
        }

        [UnityTest]
        public IEnumerator JournalKeepsScrollOnNanoTicksAndTrackingChanges()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var session = GameplayUiValidationData.Session();
            var entry = GameplayUiValidationData.Entry();
            var rules = WorldMissionCatalog.Load();
            Protocol0104.Write32(entry.RawLoadData, 2032, 467);
            Protocol0104.Write32(entry.RawLoadData, 2032 + 52, 613);
            Protocol0104.Write32(entry.RawLoadData, 2500, rules.Find(467).MissionId);
            session.SetWorld(entry);
            ui = new GameplayUiController(panel.Root, session, "ru", null, null);
            Assert.That(ui.Windows.Open(GameplayWindow.Journal), Is.True);
            var journal = ui.Windows.View;
            var list = FFView.RequireClass<ScrollView>(journal, "ff-journal-list");
            var body = FFView.RequireClass<ScrollView>(journal, "mission-description");
            // Force overflow independently of the current localization and screen size.
            list.style.height = 150;
            FFView.RequireClass<Label>(body, "mission-description-copy").style.minHeight = 260;
            yield return null; yield return null;
            list.scrollOffset = new Vector2(0, 65);
            body.scrollOffset = new Vector2(0, 50);
            var selected = FFView.RequireClass<VisualElement>(journal, "ff-mission-row--selected");
            var tick = new byte[32];
            Protocol0104.Write32(tick, 0, 700);
            Protocol0104.Write16(tick, 4, 1);
            Protocol0104.Write16(tick, 6, 1);
            Protocol0104.Write16(tick, 8, 29);
            Assert.That(session.ApplyFrame(new ProtocolFrame(ProtocolGameplay.Tick, tick)), Is.True);
            yield return null; yield return null;
            Assert.That(journal.Contains(selected), Is.True, "Stamina updates must keep existing rows.");
            Assert.That(list.scrollOffset.y, Is.EqualTo(65).Within(1));
            Assert.That(body.scrollOffset.y, Is.EqualTo(50).Within(1));
            Assert.That(session.ApplyFrame(new ProtocolFrame(0x310000ef, ProtocolTravel.Words(rules.Find(613).MissionId))), Is.True);
            yield return null; yield return null;
            Assert.That(list.scrollOffset.y, Is.EqualTo(65).Within(1));
            Assert.That(body.scrollOffset.y, Is.EqualTo(50).Within(1));
            var other = journal.Query<VisualElement>(className: "ff-mission-row").ToList()
                .Single(row => !row.ClassListContains("ff-mission-row--selected"));
            Submit(FFView.RequireClass<Button>(other, "ff-select-mission"));
            Assert.That(body.scrollOffset.y, Is.Zero);
            Submit(FFView.RequireClass<Button>(journal, "ff-tab-completed"));
            Assert.That(list.scrollOffset.y, Is.Zero);
        }

        [UnityTest]
        public IEnumerator WorldMapGamepadControlsCursorPanZoomAndWaypoints()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var session = GameplayUiValidationData.Session();
            session.SetLocalPosition(new Vector3(4096, 0, 4096));
            ui = new GameplayUiController(panel.Root, session, "ru", null, null);
            ui.PresentMap(0);
            Assert.That(ui.Windows.Open(GameplayWindow.Map), Is.True);
            var root = ui.Windows.View;
            var map = FFView.RequireClass<Image>(root, "ff-world-map-image");
            var cursor = root.Q<GameplayUiController.PadCursor>();
            var overview = map.image;
            var pad = InputSystem.AddDevice<Gamepad>();
            try
            {
                yield return Navigate(new GamepadState(GamepadButton.DpadRight));
                Assert.That(root.Q<Button>(className: "ff-world-map-my-view").ClassListContains("ff-world-map-selected"), Is.True);
                Assert.That(cursor.visible, Is.True);
                Assert.That(cursor.pickingMode, Is.EqualTo(PickingMode.Ignore));
                yield return WaitForGameTime(.75f);
                SavePreview("gamepad-map-local");
                var start = cursor.worldBound.center;
                var camera = map.uv.center;
                yield return Navigate(new GamepadState { leftStick = Vector2.up, rightStick = Vector2.right });
                yield return WaitForGameTime(.75f);
                Assert.That(cursor.worldBound.center.y, Is.LessThan(start.y));
                Assert.That(cursor.worldBound.center.x, Is.EqualTo(start.x).Within(1));
                Assert.That(map.uv.center.x, Is.GreaterThan(camera.x));
                SavePreview("gamepad-map-panned");

                yield return Navigate(new GamepadState(GamepadButton.South));
                var waypoint = root.Query<Image>(className: "ff-world-map-marker").ToList()
                    .Single(m => m.userData is int id && id >= 0);
                Assert.That(Vector2.Distance(waypoint.worldBound.center, cursor.worldBound.center), Is.LessThan(3));
                SavePreview("gamepad-map-waypoint");
                yield return Navigate(new GamepadState(GamepadButton.South));
                Assert.That(waypoint.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
                SavePreview("gamepad-map-removed");

                yield return Navigate(new GamepadState(GamepadButton.DpadLeft) { leftStick = Vector2.left }, 2f);
                Assert.That(map.image, Is.SameAs(overview));
                var cursorPoint = map.parent.WorldToLocal(cursor.worldBound.center);
                Assert.That(map.layout.Contains(cursorPoint), Is.True, "The cursor must stay out of the black side bars.");
                yield return WaitForGameTime(.75f);
                SavePreview("gamepad-map-world");
                yield return Navigate(new GamepadState(GamepadButton.DpadUp));
                Assert.That(map.image, Is.Not.SameAs(overview));
                yield return WaitForGameTime(.75f);
                SavePreview("gamepad-map-zoom-in");
                yield return Navigate(new GamepadState(GamepadButton.DpadDown));
                Assert.That(map.image, Is.SameAs(overview));
                ui.HidePadMapCursor();
                yield return null;
                Assert.That(cursor.visible, Is.False);
            }
            finally
            {
                InputSystem.RemoveDevice(pad);
            }

            IEnumerator Navigate(GamepadState state, float dt = .25f)
            {
                InputSystem.QueueStateEvent(pad, state);
                yield return null;
                Assert.That(ui.NavigateMap(pad, dt), Is.True);
                InputSystem.QueueStateEvent(pad, new GamepadState());
                yield return null;
                yield return null;
            }
        }

        [UnityTest]
        public IEnumerator WorldMapRepaintsWhenOnlyTheTextureRegionChanges()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var root = panel.Root;
            var session = GameplayUiValidationData.Session();
            ui = new GameplayUiController(root, session, "ru", () => { }, () => { });
            foreach (var size in new[] { new Vector2(1920, 1080), new Vector2(1600, 1000) })
            {
                root.style.width = size.x;
                root.style.height = size.y;
                // The exact atlas centre is outside the named Sector V tile.
                session.SetLocalPosition(new Vector3(4095, 0, 4160));
                ui.PresentMap(0);
                Assert.That(ui.Windows.Open(GameplayWindow.Map), Is.True);
                var map = FFView.RequireClass<Image>(ui.Windows.View, "ff-world-map-image");
                Rect painted = default;
                map.generateVisualContent += _ => painted = map.uv;
                yield return null;
                yield return null;
                var myView = FFView.RequireClass<Label>(ui.Windows.View, "ff-world-map-my-view-label");
                foreach (var caption in ui.Windows.View.Query<Label>(className: "ff-world-map-control-caption").ToList())
                {
                    Assert.That(caption.resolvedStyle.fontSize, Is.EqualTo(myView.resolvedStyle.fontSize));
                    var width = caption.MeasureTextSize(caption.text, 0, VisualElement.MeasureMode.Undefined,
                        0, VisualElement.MeasureMode.Undefined).x;
                    Assert.That(width, Is.LessThanOrEqualTo(caption.contentRect.width + 1), caption.text);
                }
                var heading = FFView.RequireClass<Label>(ui.Windows.View, "ff-world-map-location-heading");
                var location = FFView.RequireClass<Label>(ui.Windows.View, "ff-world-map-location");
                Assert.That(location.text, Is.EqualTo("СЕКТОР В"));
                AssertFits(heading);
                AssertFits(location);
                Assert.That(location.resolvedStyle.fontSize, Is.EqualTo(heading.resolvedStyle.fontSize));
                SavePreview("world-map-" + (int)size.x);
                Submit(FFView.RequireClass<Button>(ui.Windows.View, "ff-world-map-my-view"));
                yield return new WaitForSecondsRealtime(.25f);
                SavePreview("world-map-my-view-" + (int)size.x);
                session.SetLocalPosition(new Vector3(4096, 0, 4096));
                yield return new WaitForSecondsRealtime(.25f);
                Assert.That(painted.center.x, Is.EqualTo(.5f).Within(.001f));
                Texture atlas = map.image;
                session.SetLocalPosition(new Vector3(4224, 0, 4096));
                yield return new WaitForSecondsRealtime(.25f);
                Assert.That(map.image, Is.SameAs(atlas));
                Assert.That(painted.center.x, Is.GreaterThan(.51f), "Moving east must update the rendered UV without replacing the texture.");
                ui.CloseWindow();
                yield return null;
            }
        }

        [UnityTest]
        public IEnumerator NanoComMessageAndClockStayAnchoredToMinimap()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var root = panel.Root;
            var map = new GameplayMinimap(root, "tutorial", "Сквер технологий");
            map.Update(new Vector3(555.82f, -105, 654.2f), 8, .35f, 90, 90);
            var clock = FFView.RequireClass<VisualElement>(map.View, "ff-minimap-clock");
            var message = GameplayNanoComMessage.Create(map, "Номер Два",
                "У меня есть для тебя очень важное дело! И чем скорее — тем лучше!",
                GameplayNanoComMessage.NpcFrame, GameplayUiCatalog.Load().NpcPortrait(2671));
            message.AddToClassList("tutorial-mission-call");
            var menu = GameplayNanoComView.Instantiate();
            foreach (var size in new[] { new Vector2(1024, 600), new Vector2(1536, 872), new Vector2(1920, 1080) })
            {
                root.style.width = size.x;
                root.style.height = size.y;
                float scale = size.y / 704f;
                GameplayMinimap.Layout(map.View, size.x, size.y);
                GameplayNanoComMessage.Place(message, .2f);
                yield return null;
                yield return null;
                Assert.That(message.worldBound.xMax, Is.EqualTo(size.x - 122 * scale).Within(1));
                GameplayNanoComMessage.Place(message, GameplayNanoComMessage.RevealSeconds);
                yield return null;
                yield return null;
                Assert.That(message.worldBound.xMin, Is.EqualTo(size.x - 494 * scale).Within(1));
                Assert.That(message.worldBound.yMin, Is.EqualTo(0).Within(1));
                Assert.That(clock.worldBound.xMin, Is.EqualTo(size.x - 208 * scale).Within(1));
                Assert.That(clock.worldBound.yMin, Is.EqualTo(3 * scale).Within(1));
                SavePreview("nanocom-" + size.x);
                Rect original = message.worldBound;
                root.Add(menu);
                GameplayNanoComView.AttachMinimap(menu, map.View);
                GameplayNanoComView.Place(menu, size.x, size.y);
                yield return null;
                yield return null;
                Assert.That(message.worldBound, Is.EqualTo(original));
                Assert.That(clock.worldBound.xMin, Is.EqualTo(size.x - 208 * scale).Within(1));
                root.Add(map.View);
                menu.RemoveFromHierarchy();
                GameplayMinimap.Layout(map.View, size.x, size.y);
                yield return null;
                Assert.That(message.worldBound, Is.EqualTo(original));
            }
            message.RemoveFromHierarchy();
            yield return null;
            yield return null;
            SavePreview("nanocom-clock");
        }

        [TestCase(11f, -1, 1f, 0f)]
        [TestCase(10.75f, 10, 1f, 1f)]
        [TestCase(5.25f, 5, 1.25f, .5f)]
        [TestCase(.75f, 0, 1f, 1f)]
        [TestCase(0f, -1, 1f, 0f)]
        public void RaceCountdownScalesAndFadesInTheLastHalfSecond(float remaining, int digit, float scale, float opacity)
        {
            var frame = GameplayUiController.RaceCountdownFrame(remaining);
            Assert.That(frame.digit, Is.EqualTo(digit));
            Assert.That(frame.scale, Is.EqualTo(scale).Within(.001f));
            Assert.That(frame.opacity, Is.EqualTo(opacity).Within(.001f));
        }

        [Test]
        public void RacePodSettlesOneSecondAfterPickup()
        {
            Assert.That(GameplayUiController.RacePodOffset(0), Is.EqualTo(40).Within(.001f));
            Assert.That(GameplayUiController.RacePodOffset(.25f), Is.EqualTo(29.6753f).Within(.001f));
            Assert.That(GameplayUiController.RacePodOffset(1), Is.Zero);
            Assert.That(GameplayUiController.RacePodOffset(2), Is.Zero);
        }

        [TestCase(1035, 1, 0, false)]
        [TestCase(1035, 4, -1, true)]
        [TestCase(1035, 1, -1, true)]
        [TestCase(0, 4, -1, false)]
        public void RaceRewardDistinguishesUnclaimedItemsFromEmptyRewards(int itemId, int location, int slot, bool unclaimed)
        {
            var payload = new byte[72];
            Protocol0104.Write16(payload, 44, 9);
            Protocol0104.Write16(payload, 46, itemId);
            Protocol0104.Write32(payload, 56, location);
            Protocol0104.Write32(payload, 60, slot);
            Assert.That(GameplayUiSession.UnclaimedRaceItem(payload), Is.EqualTo(unclaimed));
        }

        [UnityTest]
        public IEnumerator RaceHudClearsNanoComMessagesAndTrackedObjectives()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var root = panel.Root;
            root.styleSheets.Add(ContentAssets.Load<StyleSheet>("ui/styles/Gameplay"));
            var map = new GameplayMinimap(root, "hud", "Пич-Крик");
            map.Update(new Vector3(555.82f, -105, 654.2f), 8, .35f, 90, 90);
            map.SetObjective(new GameplayMissionPresentation { Title = "Гонка", Objective = "Доберитесь до финиша" }, true);
            var objective = FFView.RequireClass<VisualElement>(map.View, "ff-current-objective");
            var message = GameplayNanoComMessage.Create(map, "Номер Два", "Продолжай в том же духе!",
                GameplayNanoComMessage.NpcFrame, GameplayUiCatalog.Load().NpcPortrait(2671));
            GameplayNanoComMessage.Place(message, GameplayNanoComMessage.RevealSeconds);

            const string hud = "ui/views/Retrobution/GameplayHud";
            var travel = FFView.InstantiateClass(hud, "ff-time-machine");
            travel.AddToClassList("ff-time-machine--below-message");
            travel.style.display = DisplayStyle.Flex;
            map.View.Add(travel);
            var timer = FFView.InstantiateClass(hud, "ff-race-hud");
            map.AttachRaceHud(timer);
            var pod = FFView.RequireClass<Image>(timer, "ff-race-hud-pod");
            var count = FFView.RequireClass<Label>(timer, "ff-race-hud-count");
            var prefix = FFView.RequireClass<Label>(timer, "ff-race-clock-prefix");
            FFWidgets.AutoFit(prefix);
            var clock = FFView.RequireClass<Label>(timer, "ff-race-hud-clock");
            var limit = FFView.RequireClass<Label>(timer, "ff-race-hud-limit");
            foreach (var locale in new[] { "ru", "en" })
            {
                string Copy(string key) => LocalizationCatalog.Lookup("ui.race.hud." + key, locale);
                count.text = Copy("pods").Replace("{pods}", "002");
                timer.EnableInClassList("ff-race-hud--ru", locale == "ru");
                prefix.text = Copy("time").Replace("{time}", "").TrimEnd();
                clock.text = "00:00:00";
                limit.text = Copy("limit").Replace("{time}", "10:00");
                foreach (var size in new[] { new Vector2(1024, 768), new Vector2(1920, 1080) })
                {
                    root.style.width = size.x;
                    root.style.height = size.y;
                    GameplayMinimap.Layout(map.View, size.x, size.y);
                    yield return null;
                    yield return null;
                    Assert.That(timer.worldBound.xMin, Is.GreaterThan(0));
                    Assert.That(timer.worldBound.xMin, Is.GreaterThan(map.View.worldBound.xMin));
                    Assert.That(timer.worldBound.xMax, Is.LessThan(map.View.worldBound.xMax));
                    Assert.That(timer.worldBound.yMin, Is.GreaterThan(objective.worldBound.yMax));
                    Assert.That(timer.worldBound.yMin, Is.GreaterThan(message.worldBound.yMax));
                    Assert.That(timer.worldBound.yMin, Is.GreaterThan(travel.worldBound.yMax));
                    Assert.That(timer.worldBound.Overlaps(objective.worldBound), Is.False);
                    foreach (var label in new[] { count, prefix, clock, limit })
                    {
                        float width = label.MeasureTextSize(label.text, 0, VisualElement.MeasureMode.Undefined,
                            0, VisualElement.MeasureMode.Undefined).x;
                        Assert.That(width, Is.LessThanOrEqualTo(label.contentRect.width + 1), label.text);
                    }
                    var art = pod.resolvedStyle.backgroundImage;
                    Assert.That(art.texture != null || art.sprite != null, Is.True);
                    Assert.That(pod.resolvedStyle.width, Is.EqualTo(64));
                    Assert.That(pod.resolvedStyle.height, Is.EqualTo(82));
                    Assert.That(timer.resolvedStyle.backgroundColor.a, Is.Zero);
                    Assert.That(timer.worldBound.Contains(pod.worldBound.center), Is.True);
                    SavePreview("race-hud-" + locale + "-" + size.x);
                }
            }
        }

        [UnityTest]
        public IEnumerator GroupInvitationWaitsForGuideAndExternalModalThenOpensOnce()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            yield return ExerciseGroupInvitation();
        }

        // Create the sound counter's closure after the play mode domain reload.
        IEnumerator ExerciseGroupInvitation()
        {
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var root = panel.Root;
            int shown = 0;
            ui = new GameplayUiController(root, GameplayUiValidationData.Session(), "ru", () => { }, () => { },
                cue => { if (cue == "comm_slidein") shown++; });
            Assert.That(ui.Windows.Open(GameplayWindow.NanoCom), Is.True);
            yield return WaitForGameTime(.6f);
            var guide = FFView.RequireClass<Button>(ui.Windows.View, "nanocom-action-guide");
            Submit(guide);
            Assert.That(root.Q(className: "game-guide"), Is.Not.Null);
            ui.ReceiveSocial(new FFOne.Network.ProtocolFrame(FFOne.Network.ProtocolSocial.Invite, FFOne.Network.ProtocolSocial.Id(42)));
            ui.Tick(0, null, false);
            Assert.That(root.Q<NanoComMessageCard>(), Is.Null);
            Assert.That(shown, Is.Zero);

            Assert.That(ui.CloseWindow(), Is.True);
            ui.Tick(0, null, true);
            Assert.That(root.Q<NanoComMessageCard>(), Is.Null);
            ui.Tick(0, null, false);
            var open = FFView.RequireClass<Button>(root, "nanocom-message-open");
            Assert.That(shown, Is.EqualTo(1));
            Submit(guide);
            Assert.That(root.Q(className: "game-guide"), Is.Not.Null);
            Submit(open);
            Assert.That(root.Q(className: "nanocom-invitation-dialog"), Is.Null);
            Assert.That(ui.CloseWindow(), Is.True);
            ui.Tick(0, null, false);
            Assert.That(FFView.RequireClass<Button>(root, "nanocom-message-open"), Is.SameAs(open));
            Assert.That(shown, Is.EqualTo(1));
            Submit(open);
            Assert.That(root.Q(className: "nanocom-invitation-dialog"), Is.Not.Null);
        }

        [UnityTest]
        public IEnumerator ItemDragTracksThePointerAndWaitsForTheMoveReply()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            yield return ExerciseItemDrag();
        }

        IEnumerator ExerciseItemDrag()
        {
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var root = panel.Root;
            var session = GameplayUiValidationData.Session();
            ui = new GameplayUiController(root, session, "ru", () => { }, () => { });
            int moves = 0;
            ui.SetItemMover((from, source, to, destination) =>
            {
                Assert.That((source, destination), Is.EqualTo((0, 1)));
                moves++;
                return System.Threading.Tasks.Task.CompletedTask;
            });
            ui.Windows.Open(GameplayWindow.Inventory);
            yield return null; yield return null;
            var slot = FFView.Require<Button>(root, "inventory-slot-0");
            var other = FFView.Require<Button>(root, "inventory-slot-1");
            var start = slot.worldBound.center;
            var end = other.worldBound.center;
            SavePreview("drag-start");
            foreach (bool cancel in new[] { true, false })
            {
                using (var press = PointerDownEvent.GetPooled(new Event { type = EventType.MouseDown, button = 0, mousePosition = start }))
                { press.target = slot; slot.SendEvent(press); }
                yield return null;
                foreach (var point in new[] { (start + end) / 2, end })
                {
                    using (var motion = PointerMoveEvent.GetPooled(new Event { type = EventType.MouseDrag, button = 0, mousePosition = point, delta = (end - start) / 2 }))
                    { motion.target = slot; slot.SendEvent(motion); }
                    yield return null; yield return null;
                    var preview = FFView.Require<Image>(root, "inventory-drag-preview");
                    Assert.That(preview.image, Is.SameAs(slot.Q<Image>().image).And.Not.Null);
                    Assert.That(Vector2.Distance(preview.worldBound.center, point), Is.LessThan(2));
                    Assert.That(root.panel.Pick(end), Is.SameAs(other));
                    if (!cancel) SavePreview(point == end ? "drag-target" : "drag-moving");
                }
                using (var release = PointerUpEvent.GetPooled(new Event { type = EventType.MouseUp, button = 0, mousePosition = cancel ? start : end }))
                { release.target = slot; slot.SendEvent(release); }
                yield return null; yield return null;
                Assert.That(root.Q("inventory-drag-preview"), Is.Null);
                Assert.That(ui.ActiveInventoryDetail, Is.Null);
                Assert.That(moves, Is.EqualTo(cancel ? 0 : 1));
                Assert.That(session.Snapshot.Inventory[1].IsEmpty, Is.True);
                if (cancel) SavePreview("drag-cancelled");
            }
            ui.ReceiveInventory(GameplayUiValidationData.MoveAcknowledgement());
            yield return null; yield return null;
            Assert.That(session.Snapshot.Inventory[0].IsEmpty, Is.True);
            Assert.That(session.Snapshot.Inventory[1].ItemId, Is.EqualTo(1));
            SavePreview("drag-released");
        }

        [UnityTest]
        public IEnumerator QuickChatColumnsFitLocalizedCaptionsWithoutShrinking()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            yield return ExerciseQuickChat();
        }

        IEnumerator ExerciseQuickChat()
        {
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var root = panel.Root;
            root.style.width = 1264;
            root.style.height = 681;
            foreach (string locale in new[] { "en", "ru" })
            {
                ui = new GameplayUiController(root, GameplayUiValidationData.Session(), locale, () => { }, () => { });
                ui.Windows.Open(GameplayWindow.NanoCom);
                yield return null; yield return null;
                var portrait = ui.Hud.Portrait;
                Assert.That(portrait.parent.IndexOf(root.Q("hud-free-chat")), Is.GreaterThan(portrait.parent.IndexOf(portrait)));
                foreach (string channel in new[] { "group", "friend", "all" })
                {
                    var tab = root.Q<Button>("chat-" + channel);
                    Assert.That(root.panel.Pick(tab.worldBound.center), Is.SameAs(tab));
                    Submit(tab);
                    yield return null; yield return null; yield return null;
                    Assert.That(root.Q<Label>("chat-active-tab-label").text, Is.EqualTo(tab.Q<Label>().text));
                    if (channel == "friend")
                    {
                        foreach (var button in root.Query<Button>(className: "social-buddy-button").ToList())
                            if (button.worldBound.width > 0) AssertFits(button);
                        var hint = FFView.RequireClass<Label>(root, "ff-chat-empty-text");
                        var size = hint.MeasureTextSize(hint.text, hint.contentRect.width, VisualElement.MeasureMode.AtMost,
                            0, VisualElement.MeasureMode.Undefined);
                        Assert.That(size.y, Is.LessThanOrEqualTo(hint.contentRect.height + 1));
                    }
                    SavePreview("chat-" + channel + "-" + locale);
                }
                var entry = FFView.RequireClass<TextField>(root, "ff-chat-input");
                entry.Focus();
                entry.value = locale == "ru" ? "Всем привет!" : "Hello everyone!";
                yield return null; yield return null;
                var editor = entry.Q(className: "unity-base-text-field__input");
                Assert.That(editor.contentRect.width, Is.GreaterThan(148));
                Assert.That(editor.contentRect.height, Is.GreaterThanOrEqualTo(18));
                Assert.That(entry.worldBound.xMax, Is.LessThan(root.Q("chat-send").worldBound.xMin));
                Assert.That(entry.resolvedStyle.backgroundImage.texture || entry.resolvedStyle.backgroundImage.sprite, Is.True);
                SavePreview("chat-input-" + locale);
                entry.value = "";
                const string place = "KND Training Ground Infected Zone";
                root.Q<Label>("hud-minimap-name").text = place;

                foreach (var (control, category) in new[] { ("chat-menu", 12), ("chat-emotes", 16), ("chat-emotes", 18) })
                {
                    Submit(root.Q<Button>(control));
                    yield return null; yield return null;
                    AssertCaptionWidths(root.Q("quick-root"));
                    foreach (var choice in root.Q("quick-root").Children().OfType<Button>())
                        Assert.That(root.panel.Pick(choice.worldBound.center), Is.SameAs(choice), choice.name);
                    SavePreview(control + "-root-" + locale);
                    Submit(root.Q<Button>($"quick-item-0-{category}"));
                    yield return null; yield return null;
                    var submenu = root.Q("quick-submenu");
                    AssertCaptionWidths(root.Q("quick-root"));
                    AssertCaptionWidths(submenu);
                    if (category == 12)
                        Assert.That(submenu.Query<Label>().ToList().Any(label => label.text.Contains(place)), Is.True);
                    var rootButton = root.Q<Button>($"quick-item-0-{category}");
                    Assert.That(submenu.worldBound.xMin, Is.GreaterThan(rootButton.worldBound.xMax));
                    foreach (var item in submenu.Children().OfType<Button>())
                        Assert.That(root.panel.Pick(item.worldBound.center), Is.SameAs(item), item.name);
                    if (category == 16)
                    {
                        Assert.That(submenu.childCount, Is.EqualTo(18));
                        Assert.That(submenu.Q<Button>("quick-item-16-116").Q<Label>().text,
                            Is.EqualTo(locale == "ru" ? "Танец 05" : "Dance 05"));
                    }
                    if (category == 18) Assert.That(submenu.childCount, Is.EqualTo(2));
                    SavePreview((category == 16 ? "chat-dances" : control) + "-" + locale);
                    Submit(root.Q<Button>(control));
                }
                ui.CloseWindow();
                int calls = 0, speaker = 0;
                bool nano = false;
                ui.NanoComPresented = (id, special) => { speaker = id; nano = special; calls++; };
                int task = locale == "ru" ? 461 : 463;
                ui.QueueMissionDialogue(task, FFOne.World.GameplayMissionEdge.Start);
                Assert.That(calls, Is.Zero);
                float deadline = Time.realtimeSinceStartup + 4;
                while (calls == 0 && Time.realtimeSinceStartup < deadline) yield return null;
                yield return null; yield return null;
                Assert.That(calls, Is.EqualTo(1));
                Assert.That(speaker, Is.EqualTo(769));
                Assert.That(nano, Is.EqualTo(task == 461));
                var call = root.Q<NanoComMessageCard>();
                var callIcon = FFView.RequireClass<Image>(call, "nanocom-message-icon");
                Assert.That(call.Body.LocalToWorld(call.Body.contentRect.min).x, Is.GreaterThanOrEqualTo(callIcon.worldBound.xMax));
                SavePreview("mission-nanocom-" + locale);
                ui.Dispose(); ui = null;
            }
        }

        static void AssertCaptionWidths(VisualElement column)
        {
            Assert.That(column, Is.Not.Null);
            var rows = column.Children().OfType<Button>().ToArray();
            Assert.That(rows, Is.Not.Empty);
            float width = rows[0].resolvedStyle.width;
            float longestWithPadding = 0;
            foreach (var row in rows)
            {
                var label = row.Q<Label>(className: "ff-quick-choice-copy");
                Assert.That(label.resolvedStyle.fontSize, Is.EqualTo(12), label.text);
                float textWidth = label.MeasureTextSize(label.text, 0, VisualElement.MeasureMode.Undefined,
                    0, VisualElement.MeasureMode.Undefined).x;
                longestWithPadding = Mathf.Max(longestWithPadding, textWidth + row.resolvedStyle.paddingLeft + row.resolvedStyle.paddingRight);
                Assert.That(textWidth, Is.LessThanOrEqualTo(label.contentRect.width + 1), label.text);
                Assert.That(row.resolvedStyle.width, Is.EqualTo(width).Within(1), label.text);
            }
            Assert.That(width, Is.EqualTo(longestWithPadding).Within(1), "Rows fit the widest actual caption and its padding.");
        }

        PanelTestRig CreateOffscreenPanel()
        {
            // UI Toolkit needs a stencil buffer for the circular minimap clip.
            target = new RenderTexture(1920, 1080, 24); target.Create();
            settings = Object.Instantiate(AssetDatabase.LoadAssetAtPath<PanelSettings>(ContentPaths.Resolve("Assets/UI/MainPanel.asset")));
            settings.targetTexture = target; settings.scaleMode = PanelScaleMode.ConstantPixelSize; settings.scale = 1;
            settings.clearColor = true; settings.colorClearValue = Color.clear;
            owner = new GameObject("Gameplay UI acceptance"); owner.SetActive(false);
            return new PanelTestRig(owner, settings);
        }

        IEnumerator Exercise()
        {
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var root = panel.Root;
            var session = GameplayUiValidationData.Session();
            int settingsRequests = 0, quitRequests = 0, gateChanges = 0;
            ui = new GameplayUiController(root, session, "ru", () => settingsRequests++, () => quitRequests++);
            var layers = UiLayers.For(root);
            var dialog = new VisualElement();
            var lateWindow = new VisualElement();
            var loading = new VisualElement();
            dialog.StretchToParentSize();
            lateWindow.StretchToParentSize();
            loading.StretchToParentSize();
            layers.Add(dialog, UiLayer.Dialog);
            layers.Add(loading, UiLayer.Loading);
            layers.Add(lateWindow, UiLayer.Window);
            yield return null;
            yield return null;
            Assert.That(root.panel.Pick(new Vector2(30, 30)), Is.SameAs(loading));
            loading.RemoveFromHierarchy();
            Assert.That(root.panel.Pick(new Vector2(30, 30)), Is.SameAs(dialog));
            dialog.RemoveFromHierarchy();
            lateWindow.RemoveFromHierarchy();
            Assert.That(root.Q("hud-exp-frame").style.display.value, Is.EqualTo(DisplayStyle.None), "The ordinary HUD has no optional EXP strip.");
            ui.InputGateChanged += () => gateChanges++;
            foreach (var size in new[] { new Vector2(1264,681), new Vector2(1280,720), new Vector2(1920,1080) })
            {
                root.style.width = size.x; root.style.height = size.y;
                ui.Hud.SetExperienceVisible(true);
                yield return null; yield return null;
                float readyBy = Time.realtimeSinceStartup + 20;
                while (Enumerable.Range(0,3).Any(i => !(root.Q<Image>($"nano-{i}-portrait").image is RenderTexture)) && Time.realtimeSinceStartup < readyBy)
                    yield return null;
                yield return null; yield return null;
                var chat = FFView.RequireClass<VisualElement>(root, "ff-chat-window");
                Assert.That(chat.resolvedStyle.width, Is.EqualTo(440));
                Assert.That(chat.resolvedStyle.height, Is.EqualTo(150));
                Assert.That(chat.worldBound.yMax, Is.EqualTo(root.worldBound.yMax).Within(1));
                Assert.That(root.Q("chat-friend").resolvedStyle.left, Is.EqualTo(95));
                Assert.That(root.Q("chat-group").resolvedStyle.left, Is.EqualTo(230));
                float scale = size.y / 704f;
                Assert.That(root.Q<Label>("hud-name").text, Is.EqualTo("UI Validation"));
                Assert.That(root.Q("hud-hp").worldBound.width, Is.EqualTo(186 * .7f * scale).Within(.8), "Allow UI Toolkit's logical pixel rounding before the source transform.");
                Assert.That(root.Q("hud-exp-frame").worldBound.width, Is.EqualTo(size.x * scale).Within(.2));
                ui.Hud.SetExperienceVisible(false);
                yield return null; yield return null;
                for (int i = 0; i < 3; i++)
                {
                    var portrait = root.Q<Image>($"nano-{i}-portrait");
                    var clip = root.Q($"nano-{i}-portrait-clip");
                    Assert.That(portrait.image, Is.TypeOf<RenderTexture>(), "HUD Nano must be a model camera render, never an inventory icon.");
                    Assert.That(clip.resolvedStyle.height, Is.EqualTo(72).Within(.1), "Animated Nano uses its full source camera viewport.");
                    Assert.That(portrait.worldBound.width, Is.EqualTo(72 * scale).Within(.8));
                    Assert.That(portrait.worldBound.height, Is.EqualTo(72 * scale).Within(.8));
                    Assert.That(clip.worldBound.height, Is.GreaterThan(0), "A bound texture inside a zero-height clip is still invisible.");
                }
                if (size.x == 1264) yield return VerifyNanoPortraitPixels(root);
                Assert.That(ui.Windows.Open(GameplayWindow.NanoCom), Is.True);
                yield return new WaitForSeconds(.6f);
                yield return null; yield return null;
                var inventory = FFView.Require<Button>(root, "inventory");
                Assert.That(root.panel.Pick(inventory.worldBound.center), Is.SameAs(inventory));
                Submit(inventory);
                yield return null; yield return null;
                Assert.That(ui.Windows.Current, Is.EqualTo(GameplayWindow.Inventory));
                Assert.That(ui.InputBlocked, Is.True);
                var slot = FFView.Require<Button>(root, "inventory-slot-0");
                Assert.That(((GameplayItemState)slot.userData).ItemId, Is.EqualTo(1));
                Assert.That(slot.Q<Image>("inventory-slot-0-image").image, Is.Not.Null, "The exact catalog icon must resolve.");
                Assert.That(root.panel.Pick(slot.worldBound.center), Is.SameAs(slot));
                Assert.That(root.Q<Button>("inventory-slot-1").enabledSelf, Is.False);
                Assert.That(root.Q<Button>("trash").enabledSelf, Is.False, "No item mutation before a server adapter exists.");
                Assert.That(root.Q("inventory-slot-49"), Is.Not.Null);
                Assert.That(root.Q("equipment-type-10"), Is.Not.Null);
                if (size.x == 1280) SavePreview("inventory");
                if (size.x == 1920) SavePreview("inventory-reference");
                Submit(FFView.Require<Button>(root, "tab-nanos"));
                yield return null; yield return null;
                Assert.That(root.Q("nano-inventory-slots").childCount, Is.EqualTo(GameplayUiCatalog.Load().NanoIds.Count()));
                Assert.That(root.Q("nano-inventory-grid").resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
                if (size.x == 1920) SavePreview("nanos-reference");
                Submit(FFView.Require<Button>(root, "close"));
                Assert.That(ui.InputBlocked, Is.False);
                // Reuse the session across viewport sizes, but start each mail walkthrough from the same inbox.
                var inbox = new byte[1024]; inbox[0] = 1;
                ui.ReceiveSocial(new FFOne.Network.ProtocolFrame(FFOne.Network.ProtocolMail.ListOk, inbox));
                ui.Windows.Open(GameplayWindow.Mail);
                Submit(FFView.RequireClass<Button>(ui.Windows.View, "mail-guide-tab"));
                yield return null; yield return null;
                var cabinet = root.Q("inventory-stuff"); var letterPanel = root.Q("mail-content");
                Assert.That(cabinet.worldBound.xMin, Is.GreaterThan(letterPanel.worldBound.xMin));
                Assert.That(cabinet.worldBound.xMax, Is.LessThanOrEqualTo(size.x + 1));
                AssertMailTabs(root, true);
                if (size.x == 1920) SavePreview("mail-guide-reference");
                Submit(root.Q<Button>("mail-player-tab"));
                yield return null; yield return null;
                AssertMailTabs(root, false);
                Assert.That(FFView.RequireClass<VisualElement>(ui.Windows.View, "mail-empty-folder").resolvedStyle.display,
                    Is.EqualTo(DisplayStyle.Flex));
                if (size.x == 1920) SavePreview("mail-empty-reference");
                FFOne.Network.Protocol0104.Write64(inbox, 4, 1); FFOne.Network.Protocol0104.Write64(inbox, 12, 123);
                FFOne.Network.Protocol0104.WriteUtf16(inbox, 20, 9, "Alice"); FFOne.Network.Protocol0104.WriteUtf16(inbox, 38, 17, "Unity");
                FFOne.Network.Protocol0104.WriteUtf16(inbox, 72, 32, "2x4 Technology");
                ui.ReceiveSocial(new FFOne.Network.ProtocolFrame(FFOne.Network.ProtocolMail.ListOk, inbox));
                typeof(GameplayUiController).GetField("mailSelected", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).SetValue(ui, 1L);
                var letter = new byte[1084]; FFOne.Network.Protocol0104.Write64(letter, 0, 1);
                FFOne.Network.Protocol0104.WriteUtf16(letter, 8, 512, "После прыжка во времени детали машины Декстера были повреждены. Поговори с Номером Два на платформе домика на дереве.\n\nПроверка оформления письма.");
                ui.ReceiveSocial(new FFOne.Network.ProtocolFrame(FFOne.Network.ProtocolMail.ReadOk, letter));
                yield return null; yield return null;
                if (size.x == 1920) SavePreview("mail-read-reference");
                Submit(root.Q<Button>("mail-compose"));
                yield return null; yield return null;
                Assert.That(FFView.RequireClass<VisualElement>(ui.Windows.View, "mail-table").resolvedStyle.display,
                    Is.EqualTo(DisplayStyle.None));
                if (size.x == 1920) SavePreview("mail-compose-reference");
                Submit(FFView.RequireClass<Button>(ui.Windows.View, "mail-compose"));
                yield return null; yield return null;
                AssertMailTabs(root, false);
                ui.CloseWindow();
                ui.Windows.Open(GameplayWindow.Journal);
                yield return null; yield return null;
                var row = FFView.Require<Button>(root, "select-mission");
                Assert.That(root.panel.Pick(row.worldBound.center), Is.SameAs(row));
                Submit(row);
                Assert.That(root.Q("journal-details").style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(root.Q<Label>("mission-title-label").text, Is.Not.Empty.And.Not.EqualTo("2248"));
                if (size.x == 1280) { yield return null; SavePreview("journal"); }
                var completed = FFView.RequireClass<Button>(root, "ff-tab-completed");
                Assert.That(root.panel.Pick(completed.worldBound.center), Is.SameAs(completed));
                Submit(completed);
                yield return null; yield return null;
                var activeCaption = FFView.RequireClass<Label>(root, "ff-tab-active-label");
                var completedCaption = FFView.RequireClass<Label>(root, "ff-tab-completed-label");
                var activeText = activeCaption.MeasureTextSize(activeCaption.text, 0, VisualElement.MeasureMode.Undefined,
                    0, VisualElement.MeasureMode.Undefined);
                Assert.That(activeText.x, Is.LessThanOrEqualTo(activeCaption.contentRect.width),
                    "The inactive Russian tab must show both ends of its caption.");
                Assert.That(activeCaption.worldBound.xMax, Is.LessThan(completedCaption.worldBound.xMin),
                    "Each tab must have its own text rectangle.");
                if (size.x == 1280) SavePreview("journal-ru-completed-tab");
                Submit(FFView.RequireClass<Button>(root, "ff-tab-active"));
                ui.CloseWindow();
            }
            session.SetTutorialHealth(300, 1000);
            ui.Hud.Tick(.5f); ui.Hud.Tick(.1f);
            yield return null;
            Assert.That(root.Q("hud-hp-damage").resolvedStyle.width, Is.GreaterThan(root.Q("hud-hp").resolvedStyle.width));
            ui.Windows.Open(GameplayWindow.NanoCom);
            yield return new WaitForSeconds(.6f);
            Submit(FFView.Require<Button>(root, "settings"));
            Assert.That(settingsRequests, Is.EqualTo(1)); Assert.That(ui.InputBlocked, Is.False);
            ui.Windows.Open(GameplayWindow.NanoCom);
            yield return new WaitForSeconds(.6f);
            Submit(FFView.Require<Button>(root, "quit"));
            Assert.That(quitRequests, Is.EqualTo(1)); Assert.That(ui.Windows.Current, Is.EqualTo(GameplayWindow.NanoCom), "Exit is an overlay above NanoCom.");
            Assert.That(gateChanges, Is.GreaterThan(6));
            ui.Dispose(); ui = null;
            Assert.That(root.Q("hud-root"), Is.Null);
            Assert.That(root.Q("nanocom-root"), Is.Null);
        }

        static void AssertMailTabs(VisualElement root, bool guideSelected)
        {
            var guide = FFView.RequireClass<Button>(root, "mail-guide-tab");
            var player = FFView.RequireClass<Button>(root, "mail-player-tab");
            var compose = FFView.RequireClass<Button>(root, "mail-compose");
            Assert.That(compose.worldBound.yMin, Is.GreaterThan(FFView.RequireClass<VisualElement>(root, "mail-content").worldBound.yMin));
            Assert.That(compose.worldBound.yMax, Is.LessThan(FFView.RequireClass<Label>(root, "mail-heading-from").worldBound.yMin));
            Assert.That(root.panel.Pick(compose.worldBound.center), Is.SameAs(compose));
            Assert.That(guide.worldBound.xMax, Is.LessThan(player.worldBound.xMin));
            Assert.That(guide.ClassListContains("mail-tab-selected"), Is.EqualTo(guideSelected));
            Assert.That(player.ClassListContains("mail-tab-selected"), Is.EqualTo(!guideSelected));
            Assert.That(FFView.RequireClass<VisualElement>(root, "mail-layout-template").ClassListContains("mail-inbox--read"), Is.True);
            foreach (var tab in new[] { guide, player })
            {
                Assert.That(root.panel.Pick(tab.worldBound.center), Is.SameAs(tab));
                var art = FFView.RequireClass<VisualElement>(tab, "mail-tab-art");
                Assert.That(art.resolvedStyle.display == DisplayStyle.None, Is.EqualTo(tab.ClassListContains("mail-tab-selected")));
                var caption = FFView.RequireClass<Label>(tab, "mail-tab-caption");
                float width = caption.MeasureTextSize(caption.text, 0, VisualElement.MeasureMode.Undefined,
                    0, VisualElement.MeasureMode.Undefined).x;
                Assert.That(width, Is.LessThanOrEqualTo(caption.contentRect.width + 1), caption.text);
            }
        }

        static void Submit(Button button)
        {
            using var evt = NavigationSubmitEvent.GetPooled(); evt.target = button; button.SendEvent(evt);
        }

        IEnumerator VerifyNanoPortraitPixels(VisualElement root)
        {
            var portraits = Enumerable.Range(0, 3).Select(i => root.Q<Image>($"nano-{i}-portrait")).ToArray();
            var bounds = portraits.Select(image => image.worldBound).ToArray();
            var visiblePixels = ReadTargetPixels();
            SavePreview("nano-belt");
            try
            {
                foreach (var portrait in portraits) portrait.style.visibility = Visibility.Hidden;
                yield return null; yield return null;
                var hiddenPixels = ReadTargetPixels();
                for (int slot = 0; slot < portraits.Length; slot++)
                {
                    Rect rect = bounds[slot];
                    int x0 = Mathf.Clamp(Mathf.CeilToInt(rect.xMin), 0, target.width);
                    int x1 = Mathf.Clamp(Mathf.FloorToInt(rect.xMax), 0, target.width);
                    int y0 = Mathf.Clamp(Mathf.CeilToInt(target.height - rect.yMax), 0, target.height);
                    int y1 = Mathf.Clamp(Mathf.FloorToInt(target.height - rect.yMin), 0, target.height);
                    int changed = 0;
                    for (int y = y0; y < y1; y++)
                        for (int x = x0; x < x1; x++)
                        {
                            int index = y * target.width + x;
                            var a = visiblePixels[index]; var b = hiddenPixels[index];
                            if (Mathf.Abs(a.r - b.r) + Mathf.Abs(a.g - b.g) + Mathf.Abs(a.b - b.b) > 12) changed++;
                        }
                    Assert.That(changed, Is.GreaterThan(32), "Nano " + slot + " must visibly contribute portrait pixels through its source frame, not merely hold a Texture reference.");
                }
            }
            finally
            {
                foreach (var portrait in portraits) portrait.style.visibility = Visibility.Visible;
            }
            yield return null; yield return null;
        }

        Color32[] ReadTargetPixels()
        {
            var previous = RenderTexture.active;
            var image = new Texture2D(target.width, target.height, TextureFormat.RGBA32, false);
            try
            {
                RenderTexture.active = target;
                image.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0); image.Apply();
                return image.GetPixels32();
            }
            finally { RenderTexture.active = previous; Object.DestroyImmediate(image); }
        }

        void SavePreview(string name)
        {
            var previous = RenderTexture.active;
            var image = new Texture2D(target.width, target.height, TextureFormat.RGBA32, false);
            try
            {
                RenderTexture.active = target; image.ReadPixels(new Rect(0,0,target.width,target.height),0,0); image.Apply();
                Assert.That(image.GetPixels32().Where((_,i) => i % 64 == 0).Select(c => (c.r,c.g,c.b,c.a)).Distinct().Count(), Is.GreaterThan(20));
                Directory.CreateDirectory("Logs/GameplayUiPreview");
                File.WriteAllBytes("Logs/GameplayUiPreview/" + name + ".png", image.EncodeToPNG());
            }
            finally { RenderTexture.active = previous; Object.DestroyImmediate(image); }
        }

        [UnityTearDown]
        public IEnumerator Cleanup()
        {
            ui?.Dispose(); ui = null;
            if (owner) Object.DestroyImmediate(owner);
            if (settings) Object.DestroyImmediate(settings);
            if (target) { target.Release(); Object.DestroyImmediate(target); }
            if (Application.isPlaying) yield return new ExitPlayMode();
        }
    }
}
