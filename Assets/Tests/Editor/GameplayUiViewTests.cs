using System.Collections;
using System.IO;
using System.Linq;
using FFOne.Content;
using FFOne.Creation;
using FFOne.Gameplay;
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

        [Test]
        public void GameplayHudDoesNotConstructInactiveScreensOrRepeatedElements()
        {
            var hud = FFView.InstantiateRoot("ui/views/Retrobution/GameplayHud");
            Assert.NotNull(hud.Q(className: "ff-status-card"));
            Assert.That(FFView.RequireClass<VisualElement>(hud, "gameplay-buffs").childCount, Is.Zero);
            foreach (string role in new[] { "world-nameplate", "world-speech", "world-damage", "ff-current-objective",
                "ff-target-hud", "ff-race-finish", "tutorial-overlay", "dexter-ship-cutscene" })
                Assert.IsNull(hud.Q(className: role), role);

            var minimap = FFView.InstantiateRoot("ui/views/Retrobution/GameplayMinimap");
            var face = FFView.RequireClass<VisualElement>(minimap, "ff-minimap-face");
            Assert.NotNull(face.Q(className: "ff-minimap-clock"));
            Assert.NotNull(face.Q(className: "ff-fusion-meter-track"));
            Assert.AreSame(minimap, FFView.RequireClass<VisualElement>(minimap, "ff-current-objective").parent);
        }

        [TestCase("WorldNameplate", "world-nameplate")]
        [TestCase("WorldSpeech", "world-speech")]
        [TestCase("WorldDamage", "world-damage")]
        [TestCase("WorldLauncher", "world-launcher")]
        [TestCase("WorldWarpBars", "world-warp-bars")]
        [TestCase("WorldUseTrigger", "world-use-trigger")]
        [TestCase("WorldLocationCaption", "world-location-caption")]
        [TestCase("DialogueFade", "tutorial-fade")]
        [TestCase("TutorialPresentation", "tutorial-overlay")]
        [TestCase("DexterShipCutscene", "dexter-ship-cutscene")]
        [TestCase("RaceHud", "ff-race-hud")]
        [TestCase("RaceCountdown", "ff-race-countdown")]
        [TestCase("RaceFinish", "ff-race-finish")]
        [TestCase("TargetReticle", "ff-target-reticle")]
        [TestCase("GameplayBuffEffects", "gameplay-buff-cell")]
        [TestCase("MailRow", "mail-row-template")]
        [TestCase("MailComposeItem", "mail-compose-item-template")]
        [TestCase("NanoStation", "nano-card-modal")]
        [TestCase("NanoPresetPicker", "nano-preset-modal")]
        [TestCase("BankSearch", "ff-bank-search")]
        [TestCase("CashMallList", "ff-cashmall-list-skin")]
        public void IndependentUiElementsHaveTheirOwnRoot(string view, string role)
        {
            var root = FFView.InstantiateRoot("ui/views/Retrobution/" + view);
            Assert.That(root.ClassListContains(role), Is.True);
            Assert.That(root.parent, Is.Null);
        }

        [Test]
        public void EffectsKeepTheirCellsAndStayAheadOfTheVehicleTimer()
        {
            using var hud = new GameplayHudController(new VisualElement());
            var strip = FFView.RequireClass<VisualElement>(hud.View, "gameplay-buffs");
            hud.ShowConditions(5);
            Assert.AreEqual(2, strip.childCount);
            var first = strip[0];
            var second = strip[1];
            hud.StartVehicleCooldown();
            var vehicle = strip[2];
            var sign = FFOne.Content.EffectPrefabs.Load(FFOne.Content.EffectPrefabs.Resource(824));
            var texture = sign.Emitters[0].WorldMaterial.GetTexture("_MainTex");
            Assert.True(texture);
            Assert.AreSame(texture, FFView.RequireClass<Image>(vehicle, "gameplay-buff-icon").image);
            hud.ShowConditions(4);
            CollectionAssert.AreEqual(new[] { second, vehicle }, strip.Children());
            hud.ShowConditions(5);
            CollectionAssert.AreEqual(new[] { first, second, vehicle }, strip.Children());
            hud.ShowConditions(0);
            CollectionAssert.AreEqual(new[] { vehicle }, strip.Children());
            hud.UpdateVehicleCooldown(0);
            Assert.AreEqual(0, strip.childCount);
            hud.StartVehicleCooldown();
            Assert.AreSame(vehicle, strip[0]);
        }

        [Test]
        public void TargetEffectsKeepTheirIconsInFlagOrder()
        {
            var root = new VisualElement();
            var hud = new GameplayTargetHud(root, "test");
            var strip = FFView.RequireClass<VisualElement>(root, "ff-target-conditions");
            hud.SetConditions(5);
            var first = strip[0];
            var second = strip[1];
            hud.SetConditions(4);
            Assert.AreSame(second, strip[0]);
            hud.SetConditions(0);
            Assert.AreEqual(0, strip.childCount);
            hud.SetConditions(5);
            CollectionAssert.AreEqual(new[] { first, second }, strip.Children());
        }

        [Test]
        public void DamageAndSpeechReuseDetachedViewsWithoutPreviousActorState()
        {
            var root = new VisualElement();
            using var annotations = new GameplayWorldAnnotations(root);
            var numbers = FFView.RequireClass<VisualElement>(root, "world-damage-layer");
            var speech = FFView.RequireClass<VisualElement>(root, "world-speech-layer");
            annotations.ShowDamage(new CombatHit(WorldEntityKind.Player, 1, 15, 20), true);
            var first = numbers[0];
            first.AddToClassList("world-annotation--visible");
            first.style.opacity = .1f;
            for (int i = 1; i <= 24; i++)
                annotations.ShowDamage(new CombatHit(WorldEntityKind.Npc, i, 100 + i, 0), false);
            Assert.AreEqual(24, numbers.childCount);
            Assert.AreSame(first, numbers[23]);
            Assert.AreEqual("124", first.Q<Label>().text);
            Assert.False(first.ClassListContains("world-damage--incoming"));
            Assert.False(first.ClassListContains("world-annotation--visible"));
            Assert.AreEqual(StyleKeyword.Null, first.style.opacity.keyword);

            var npc = new WorldEntity { Kind = WorldEntityKind.Npc, Id = 12, NpcType = 795 };
            annotations.ShowNpcGreeting(npc, "Hello");
            annotations.ShowNpcBubble(npc, "Quest", quest: true);
            annotations.ShowNpcBubble(npc, "Queued", quest: true);
            var bubble = speech[0];
            annotations.DismissQuestSpeech(npc);
            Assert.AreEqual("Hello", bubble.Q<Label>().text);
            annotations.ApplyToggles(false, false);
            Assert.AreEqual(0, numbers.childCount);
            Assert.AreEqual(1, speech.childCount);
            annotations.EndConversation(npc.Id, false);
            Assert.AreEqual(0, speech.childCount);
            annotations.ShowPlayerBubble(7, "Player");
            Assert.AreSame(bubble, speech[0]);
            Assert.False(bubble.ClassListContains("world-speech--ordinary"));
            Assert.True(LocalizationTarget.IsExcluded(bubble.Q<Label>()));
            annotations.ApplyToggles(false, false);
            Assert.AreEqual(0, speech.childCount);
        }

        [Test]
        public void ChatRecyclesTheOldestRowAndClearsItsFormatting()
        {
            var list = new ScrollView();
            GameplayChatPresentation.AddLine(list, ChatLine.Localized("ui.hud.chat.submit"), "en", "[12:00] ", "instruction");
            var first = list.contentContainer[0];
            var label = first.Q<Label>();
            Assert.AreEqual("ui.hud.chat.submit", LocalizationTarget.Key(label));
            for (int i = 1; i <= 50; i++) GameplayChatPresentation.AddLine(list, new ChatLine(i.ToString()));
            Assert.AreEqual(50, list.contentContainer.childCount);
            Assert.AreSame(first, list.contentContainer[49]);
            Assert.AreEqual("50", label.text);
            Assert.False(label.ClassListContains("ff-chat-message--instruction"));
            Assert.True(LocalizationTarget.IsExcluded(label));
        }

        [TestCase("Inventory", true, true)]
        [TestCase("InventoryService", false, true)]
        [TestCase("InventoryBag", false, false)]
        public void InventoryCreatesOnlyThePanelsUsedByItsHost(string view, bool character, bool equipment)
        {
            var root = FFView.InstantiateRoot("ui/views/Retrobution/" + view);
            Assert.NotNull(root.Q(className: "inventory-slots"));
            Assert.AreEqual(character, root.Q(className: "inventory-character") != null);
            Assert.AreEqual(character, root.Q(className: "inventory-item-detail") != null);
            Assert.IsNull(root.Q(className: "inventory-detail-window"));
            Assert.AreEqual(equipment, root.Q(className: "equipment-panel") != null);
            foreach (string role in new[] { "croc-panel", "vendor-panel", "mail-layout-template", "mail-row-template",
                "nano-card-modal", "nano-preset-modal", "inventory-item-button", "inventory-nano-collection-slot" })
                Assert.IsNull(root.Q(className: role), role);
        }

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
                Assert.That(FFView.InstantiateRoot("ui/views/Retrobution/WorldNameplate")
                    .Q(className: "world-nameplate-vitals"), Is.Null);
                Assert.That(root.Q<Label>(className: "ff-target-level").text, Is.EqualTo("01"));
                Assert.That(root.Q<VisualElement>(className: "ff-target-hp").style.width.value.value, Is.EqualTo(93f));
                var nano = root.Q<VisualElement>(className: "ff-target-nano-info");
                var chat = root.Q<VisualElement>(className: "ff-target-chat");
                Assert.That(nano.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(chat, Is.Null);
                actor.Entity.NanoId = 0;
                actor.Entity.SpecialStateFlags = 0x40;
                hud.Bind(actor, "Bobby", 1, false, .25f, -1, null, null, locale);
                Assert.That(nano.style.display.value, Is.EqualTo(DisplayStyle.None));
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
        public IEnumerator FullJournalStillListsAndPreviewsNpcOffers()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            yield return ExerciseStreetScene(checkOffers: true);
        }

        IEnumerator ExerciseFullJournal(VisualElement root, NetworkWorldController world, WorldEntity npc)
        {
            foreach (string locale in new[] { "ru", "en" })
            {
                var entry = GameplayUiValidationData.Entry();
                entry.Level = 4;
                var session = GameplayUiValidationData.Session();
                session.SetWorld(entry);
                foreach (int task in new[] { 449, 456, 469 })
                    session.ApplyFrame(new ProtocolFrame(0x3100001c, ProtocolTravel.Words(task, 0)));
                var rules = WorldMissionCatalog.Load();
                Assert.That(session.Snapshot.RunningQuests.Count(q => rules.Find(q.TaskId)?.MissionType == WorldMissionDefinition.World), Is.EqualTo(4));
                Assert.True(MissionRules.HasNpcMissions(npc.NpcType, rules, session.Snapshot));
                ui = new GameplayUiController(root, session, locale, null, null);
                ui.ResolveServiceNpc = world.Replicas.FindNpc;
                ui.NanoRewardWorld = world;
                int requests = 0;
                ui.ConfigureMissions((task, id) =>
                {
                    requests++;
                    return System.Threading.Tasks.Task.CompletedTask;
                }, null, null, null);
                Button Find(string role) => FFView.RequireClass<Button>(ui.Windows.View, role);
                Button Offer()
                {
                    var list = FFView.RequireClass<VisualElement>(ui.Windows.View, "npc-mission-offers");
                    var offers = list.Query<Button>(className: "npc-mission-option").ToList();
                    Assert.That(offers.Count, Is.GreaterThanOrEqualTo(2));
                    return offers.First(row => row.Q<Label>(className: "npc-mission-option-title").text ==
                        GameplayUiCatalog.Load().Mission(729, locale).Title);
                }
                ui.OpenNpcConversation(npc);
                world.ConversationNpcId = ui.ConversationNpcId;
                yield return WaitForGameTime(.7f);
                SavePreview("full-journal-list-" + locale);
                Submit(Offer());
                yield return WaitForGameTime(.2f);
                Assert.That(ui.Windows.Current, Is.EqualTo(GameplayWindow.Journal));
                SavePreview("full-journal-offer-" + locale);
                Submit(Find("mission-primary"));
                yield return WaitForGameTime(.2f);
                Assert.That(requests, Is.Zero);
                var prompt = FFView.RequireClass<VisualElement>(root, "gameplay-prompt");
                var category = LocalizationCatalog.Lookup("ui.mission.journal.category.world", locale);
                Assert.That(prompt.Q<Label>(className: "gameplay-prompt-body").text, Does.Contain(category).And.Contain("4").And.Not.Contain("{"));
                SavePreview("full-journal-limit-" + locale);
                Submit(FFView.RequireClass<Button>(prompt, "gameplay-prompt-confirm"));
                Submit(Find("ff-tutorial-mission-decline"));
                Assert.That(ui.Windows.Current, Is.EqualTo(GameplayWindow.NpcMissions));
                Submit(Find("npc-mission-close"));
                Assert.That(ui.Windows.IsOpen, Is.False);
                ui.OpenNpcConversation(npc);
                yield return WaitForGameTime(.7f);
                Submit(Offer());
                session.ApplyFrame(new ProtocolFrame(0x3100002d, ProtocolTravel.Words(469)));
                yield return WaitForGameTime(.2f);
                SavePreview("free-journal-offer-" + locale);
                Submit(Find("mission-primary"));
                Assert.That(requests, Is.EqualTo(1));
                ui.Dispose();
                ui = null;
                world.ConversationNpcId = null;
                yield return null;
            }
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
            Assert.AreEqual("content.tabledata.mission.mission_string.15387.str_name_string", LocalizationTarget.Key(chat[^2]));
            Assert.AreEqual("content.tabledata.mission.mission_string.15442.str_name_string", LocalizationTarget.Key(chat[^1]));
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
            var speech = sources.Single(source => source.outputAudioMixerGroup.name == "Voice");
            Assert.That(speech.clip.name.Replace("_", ""), Does.Contain("goodluck"));
            Assert.That(speech.spatialBlend, Is.Zero);
            Assert.That(speech.dopplerLevel, Is.Zero);
            var radio = sources.Single(source => source.outputAudioMixerGroup.name == "UI");
            Assert.That(radio.spatialBlend, Is.Zero);
            Assert.That(radio.clip.name.Replace("_", ""), Does.Contain("commout"));
            Assert.That(radio.volume, Is.EqualTo(.35f).Within(.001f));
            string played = null;
            audio.UiCuePlayed += key => played = key;
            audio.PlayUi("nano_creation_complete");
            Assert.That(played, Is.EqualTo("audio/sfx/nano/nano_creation_complete"));
            audio.PlayUi("nano_potion");
            Assert.That(played, Is.EqualTo("audio/sfx/nano/nano_potion"));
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
            var bubbles = root.Query<Label>(className: "world-speech-copy").ToList();
            Assert.That(bubbles.Count, Is.EqualTo(expectedLines));
            Assert.That(bubbles.Select(LocalizationTarget.Key), Does.Contain("content.tabledata.npc.npc_barker.129.str_comment"));

            ui.ReceiveNpcSpeech(new ProtocolFrame(FusionClient.MissionBarkReply, ProtocolTravel.Words(2, 12)));
            ui.ReceiveNpcSpeech(new ProtocolFrame(FusionClient.MissionBarkReply, ProtocolTravel.Words(1, 12)));
            Assert.That(ChatLines() - initial, Is.EqualTo(expectedLines + 1));
            Assert.That(root.Query<Label>(className: "world-speech-copy").ToList().Select(LocalizationTarget.Key),
                Does.Contain("content.tabledata.mission.mission_string.12.str_name_string"));
            var messages = root.Query<Label>(className: "ff-chat-message").ToList().Skip(initial)
                .Select(LocalizationTarget.Key).ToArray();
            Assert.That(messages, Does.Contain("content.tabledata.npc.npc_barker.129.str_comment"));
            Assert.AreEqual("content.tabledata.mission.mission_string.12.str_name_string", messages[^1]);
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
            annotations.EndConversation(npc.Id, showSpeech: false);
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
        public IEnumerator GamepadDialogueSubmitCannotJumpWhenTheWindowCloses()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            yield return ExerciseGamepadDialogue();
        }

        IEnumerator ExerciseGamepadDialogue()
        {
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            // Exercise the real submit path without starting login or loading a second world.
            var host = new GameObject("Dialogue input");
            host.SetActive(false);
            var frontend = host.AddComponent<FrontendController>();
            var world = host.AddComponent<NetworkWorldController>();
            var tutorial = host.AddComponent<Tutorial.TutorialController>();
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            typeof(FrontendController).GetField("networkWorld", flags).SetValue(frontend, world);
            typeof(FrontendController).GetField("tutorial", flags).SetValue(frontend, tutorial);
            var submit = typeof(FrontendController).GetMethod("SubmitPadControl", flags);
            var pad = InputSystem.AddDevice<Gamepad>();
            var jump = GameplayInput.Map.FindAction("Jump", true);
            bool enabled = jump.enabled;
            try
            {
                jump.Enable();
                // EditMode enumerators can resume in the editor input buffer. Submit
                // and sample the motor gate in the player's actual input update.
                IEnumerator PressSouth(Button button)
                {
                    int submitted = -1;
                    bool pressed = false, consumed = false, launched = false;
                    void AfterInput()
                    {
                        if (submitted >= 0 || InputState.currentUpdateType != InputUpdateType.Dynamic ||
                            !pad.buttonSouth.wasPressedThisFrame) return;
                        submitted = Time.frameCount;
                        pressed = GameplayInput.Pressed(GameplayAction.Jump);
                        if (button != null) submit.Invoke(frontend, new object[] { button });
                        consumed = tutorial.HudConsumedInput;
                        var input = new NativePlayerMotor.JumpInput();
                        launched = input.TryLaunch(!world.InputBlocked, pressed, true, 0, Time.time);
                    }
                    InputSystem.onAfterUpdate += AfterInput;
                    try
                    {
                        InputSystem.QueueStateEvent(pad, new GamepadState(GamepadButton.South));
                        for (int i = 0; i < 30 && submitted < 0; i++) yield return null;
                        Assert.That(submitted, Is.GreaterThanOrEqualTo(0), "No gamepad submit in the player input update.");
                        Assert.That(pressed, Is.True, "South must produce the normal Jump edge.");
                        Assert.That(launched, Is.EqualTo(button == null));
                        Assert.That(consumed, Is.EqualTo(button != null));
                    }
                    finally
                    {
                        InputSystem.onAfterUpdate -= AfterInput;
                        InputSystem.QueueStateEvent(pad, new GamepadState());
                    }
                    yield return null;
                    Assert.That(world.InputBlocked || tutorial.HudConsumedInput, Is.False);
                }
                foreach (string role in new[] { "npc-mission-option", "npc-mission-corner" })
                {
                    var menu = GameplayNpcMissionView.Instantiate();
                    void Close()
                    {
                        world.InputBlocked = false;
                        menu.RemoveFromHierarchy();
                    }
                    GameplayNpcMissionView.Bind(menu, "NPC", "ru", System.Array.Empty<WorldMissionDefinition>(),
                        new[] { WorldMissionCatalog.Load().Find(613) }, _ => Close(), Close);
                    UiLayers.For(panel.Root).Add(menu, UiLayer.Window);
                    world.InputBlocked = true;
                    yield return PressSouth(FFView.RequireClass<Button>(menu, role));
                    Assert.That(menu.parent, Is.Null, role);
                }
                yield return PressSouth(null);
            }
            finally
            {
                if (!enabled) jump.Disable();
                InputSystem.RemoveDevice(pad);
                Object.DestroyImmediate(host);
            }
        }

        [UnityTest]
        public IEnumerator QuestSpeechFollowsTheSelectedNpcAndConfirmedHandIn()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            yield return ExerciseStreetScene();
        }

        [UnityTest]
        public IEnumerator StreetCameraShadowsAndHiddenNpcDiagnostics()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            yield return ExerciseStreetScene(checkPresentation: true);
        }

        IEnumerator CheckStreetPresentation(NetworkWorldController world, VisualElement root, NetworkEntityView npc)
        {
            yield return new WaitForSecondsRealtime(1);
            var activeQuality = (int)world.Preferences["graphics"]["shadow"];
            world.Preferences["graphics"]["shadow"] = 0;
            world.ApplyGraphics();
            yield return null;
            var shadow = npc.GetComponent<FFOne.Characters.PlayerContactShadow>();
            Assert.That(shadow && shadow.enabled, Is.True);
            var playerShadow = world.Player.GetComponentInChildren<FFOne.Characters.PlayerContactShadow>();
            Assert.That(playerShadow && playerShadow.enabled, Is.True);
            SavePreview("world-street-circles");
            world.Preferences["graphics"]["shadow"] = activeQuality;
            world.ApplyGraphics();
            Assert.That(activeQuality, Is.GreaterThan(0));
            Assert.That(shadow.enabled || playerShadow.enabled, Is.False);
            yield return null; yield return null;
            SavePreview("world-street");
            var volume = new GameObject("Local AO comparison").AddComponent<UnityEngine.Rendering.Volume>();
            volume.isGlobal = true;
            volume.priority = 9999;
            var profile = volume.profile;
            try
            {
                profile.Add<UnityEngine.Rendering.Universal.ScreenSpaceAmbientOcclusionVolumeOverride>(true).intensity = 0f;
                for (int i = 0; i < 6; i++) yield return null;
                SavePreview("world-street-no-ao");
            }
            finally
            {
                Object.Destroy(volume.gameObject);
                Object.Destroy(profile);
            }
            var cameraOptions = new SettingsPreferences();
            IEnumerator SetZoom(float distance)
            {
                cameraOptions.RememberCameraDistance(false, distance);
                world.ConfigureCamera(cameraOptions);
                // The live boom converges on the saved distance even with menu input blocked.
                float deadline = Time.realtimeSinceStartup + 10;
                for (float elapsed = 0; elapsed < .6f; elapsed += Mathf.Min(Time.deltaTime, .1f))
                {
                    Assert.That(Time.realtimeSinceStartup, Is.LessThan(deadline));
                    yield return null;
                }
            }
            yield return SetZoom(1);
            var focus = world.Player.position + Vector3.up * LegacyGameplayCameraInput.FocusAtDistance(1);
            Assert.That(Vector3.Distance(world.View.transform.position, focus),
                Is.LessThanOrEqualTo(LegacyGameplayCameraInput.OffsetAtDistance(world.View, 1).magnitude + .01f));
            SavePreview("world-shoulder");
            yield return SetZoom(LegacyGameplayCameraInput.InitialDistance);
        }

        IEnumerator CheckHiddenNpcCommands(NetworkWorldController world, VisualElement root)
        {
            var point = WorldCoordinates.ToServer(world.Player.position + world.Player.forward * 3 - world.Player.right * 2);
            var spawn = ProtocolTravel.Words(1002, 686, 0, 0, point.x, point.y, point.z, 135, 0);
            world.Replicas.Receive(new ProtocolFrame(ProtocolWorld.NpcEnter, spawn));
            var hidden = world.Replicas.FindNpc(1002);
            Assert.That(hidden.Definition.HiddenMarker, Is.True);
            Assert.That(hidden.GetComponent<FFOne.Characters.PlayerContactShadow>(), Is.Null);
            Assert.That(GameplayWorldAnnotations.VisibleActor(hidden), Is.False);
            var session = GameplayUiValidationData.Session();
            ui = new GameplayUiController(root, session, "ru", null, null);
            ui.ConfigureChatCommands(0, world);
            ui.SetChatSender(_ => throw new System.InvalidOperationException("Diagnostics should be handled locally."));
            var input = FFView.RequireClass<TextField>(root, "ff-chat-input");
            IEnumerator Command(string command, Label expected = null)
            {
                ui.Windows.Open(GameplayWindow.NanoCom);
                ui.UpdateTarget(null, world.Player, world.View, true);
                ui.UpdateWorldAnnotations(world, false, null);
                yield return null;
                yield return null;
                input.value = command;
                input.SelectRange(command.Length, command.Length);
                yield return null;
                if (expected != null)
                {
                    Assert.That(expected.panel, Is.SameAs(root.panel));
                    Assert.That(expected.worldBound.width, Is.Positive);
                    Assert.That(ui.InputBlocked, Is.True);
                    SavePreview(expected.ClassListContains("world-nameplate-location") ? "world-chat" : "world-chat-ids");
                }
                Submit(FFView.RequireClass<Button>(root, "ff-chat-send"));
                Assert.That(ui.Windows.IsOpen, Is.False);
                for (int i = 0; i < 5; i++)
                {
                    ui.UpdateWorldAnnotations(world, false, null);
                    yield return null;
                }
            }
            ui.UpdateWorldAnnotations(world, false, null);
            yield return Command("/viewloc npc 1002 server");
            Assert.That(ChatLocation.TryParse(new[] { "npc", "1002", "server" }, out var query), Is.True);
            var location = root.Query<Label>().ToList().Single(l => l.text == query.Position(Vector3.zero, 0, point, 135));
            yield return Command("/viewid", location);
            var plate = root.Query<Label>().ToList().Single(l => l.text == "NPC #1002 (686)");
            Assert.That(plate.parent, Is.SameAs(location.parent));
            Assert.That(plate.resolvedStyle.backgroundImage, Is.EqualTo(location.resolvedStyle.backgroundImage));
            Assert.That(plate.worldBound.Overlaps(location.worldBound), Is.False);
            SavePreview("world-hidden-npc");
            yield return Command("/viewid", plate);
            ui.UpdateWorldAnnotations(world, true, null);
            Assert.That(location.panel, Is.Null, "A world transition must still hide diagnostics.");
            yield return Command("/viewloc npc off");
            Assert.That(root.Query<Label>().ToList().Any(l => l.text == "NPC #1002 (686)"), Is.False);
            Assert.That(root.Query<Label>().ToList().Any(l => l.text == query.Position(Vector3.zero, 0, point, 135)), Is.False);

            using var client = new FusionClient();
            ui.ConfigureSocial(client, default, null, null);
            const string tab = "FFOne.Admin.Tab";
            int? savedTab = PlayerPrefs.HasKey(tab) ? PlayerPrefs.GetInt(tab) : null;
            try
            {
                PlayerPrefs.SetInt(tab, 5);
                Assert.True(ui.Windows.Open(GameplayWindow.Admin));
                var button = FFView.RequireClass<Button>(ui.Windows.View, "ff-admin-speedometer");
                Submit(button);
                ui.Windows.Close();
                yield return WaitForGameTime(.35f);
                var reading = FFView.RequireClass<Label>(root, "ff-location-debug");
                Assert.AreEqual(DisplayStyle.Flex, reading.resolvedStyle.display);
                StringAssert.Contains("см/с", reading.text);
                SavePreview("world-speedometer");
                Assert.True(ui.Windows.Open(GameplayWindow.Admin));
                Submit(FFView.RequireClass<Button>(ui.Windows.View, "ff-admin-speedometer"));
                ui.Windows.Close();
                yield return null;
                Assert.AreEqual(DisplayStyle.None, reading.resolvedStyle.display);
            }
            finally
            {
                if (savedTab.HasValue) PlayerPrefs.SetInt(tab, savedTab.Value); else PlayerPrefs.DeleteKey(tab);
            }
        }

        IEnumerator CheckMobAttack(NetworkWorldController world)
        {
            var origin = WorldCoordinates.ToServer(world.Player.position + world.Player.forward * 1.7f - world.Player.right * 1.5f);
            var mob = ProtocolTravel.Words(1003, 2039, 100, 0, origin.x, origin.y, origin.z, 135, 0);
            world.Replicas.Receive(new ProtocolFrame(ProtocolWorld.NpcEnter, mob));
            var attacker = world.Replicas.FindNpc(1003);
            float timeout = Time.realtimeSinceStartup + 15;
            while (!attacker.NpcAnimator && Time.realtimeSinceStartup < timeout) yield return null;
            Assert.That(attacker.NpcAnimator, Is.Not.Null, string.Join("; ", world.Replicas.ContentFailures));
            yield return new WaitForSecondsRealtime(.8f);
            var cues = ContentAssets.Load<NpcAnimationCues>(NpcAnimationCues.Catalog);
            Assert.That(cues, Is.Not.Null);
            var attack = attacker.NpcAnimator.GetClip("melee1", false);
            Assert.That(attack, Is.Not.Null);
            Assert.That(attacker.Definition.Effect, Is.EqualTo(106));
            string controller = attacker.NpcAnimator.Animator.runtimeAnimatorController.name;
            Assert.That(attack.events.Count(e => e.functionName == nameof(NativeNpcAnimator.FFOneNpcSound)),
                Is.EqualTo(1), controller + " " + attack.name);
            cues.Bind(controller, attack);
            Assert.That(attack.events.Count(e => e.functionName == nameof(NativeNpcAnimator.FFOneNpcSound)), Is.EqualTo(1));
            var hit = ProtocolTravel.Words(1003, 1, 1, world.Replicas.Session.LocalPlayerId, 0, 3, 640, 0);
            world.Replicas.Receive(new ProtocolFrame(ProtocolGameplay.NpcAttack, hit));
            timeout = Time.time + 1.5f;
            var effects = world.Replicas.GetComponentsInChildren<NativeCombatEffect>();
            while (Time.time < timeout && !effects.Any(e => e.name == "Native combat ES653"))
            {
                yield return null;
                effects = world.Replicas.GetComponentsInChildren<NativeCombatEffect>();
            }
            Assert.That(world.Replicas.ContentFailures, Is.Empty);
            Assert.That(effects.Any(e => e.name == "Native combat ES653"), Is.True,
                string.Join(", ", effects.Select(e => e.name)));
            yield return null;
            yield return null;
            SavePreview("world-mob-attack");
            Assert.That(attacker.GetComponentInChildren<AudioSource>(), Is.Not.Null);
        }

        IEnumerator CheckWeaponPresentation(NetworkWorldController world, FFOne.Network.CharacterInfo character)
        {
            character.Equipment[0] = new EquipmentItem { ItemType = 0, ItemId = 328, Option = 1 };
            world.Preferences["display"]["hide_idle_weapon"] = true;
            Assert.That(world.RefreshAppearance(character, out string error), Is.True, error);
            var motion = world.Player.GetComponentInChildren<NativePlayerAnimator>();
            var weapon = motion.GetComponentsInChildren<Transform>()
                .Where(t => t.name is "Bip01 Rweapon01" or "Bip01 Lweapon01")
                .SelectMany(t => t.GetComponentsInChildren<Renderer>()).First(r => r.enabled);
            yield return WaitForGameTime(1);
            Assert.That(weapon.enabled, Is.True, "Drawing a weapon starts the full grace period");
            SavePreview("world-rifle");
            yield return WaitForGameTime(4.5f);
            Assert.That(weapon.enabled, Is.False);
            Assert.That(motion.Animator.GetCurrentAnimatorStateInfo(0).IsName("stand1"), Is.True);
            SavePreview("world-unarmed");
            world.PlayAttack();
            Assert.That(weapon.enabled, Is.True, "The shot restores the weapon in the same frame");
            yield return WaitForGameTime(1);
            Assert.That(weapon.enabled, Is.True);
            Assert.That(character.Equipment[0].ItemId, Is.EqualTo(328));
        }

        static FFOne.Network.CharacterInfo PreviewCharacter()
        {
            var catalog = new CreationCatalog();
            int Item(string category) => (int)catalog.Choices(category, 1)[0]["value"];
            return CreationCatalog.Preview(new CharacterCreation
            {
                Style = new CharacterStyle { Gender = 1, FaceStyle = Item("face"), HairStyle = Item("hair"), EyeColor = 1 },
                UpperBodyId = Item("shirt"), LowerBodyId = Item("pants"), FootId = Item("shoes")
            });
        }

        IEnumerator CheckFusionPortal(VisualElement root, NetworkWorldController world, WorldEntry entry)
        {
            var point = WorldCoordinates.ToServer(world.Player.position + world.Player.forward * 4);
            int heading = WorldCoordinates.ToServerHeading(world.Player.eulerAngles.y + 180);
            var spawn = ProtocolTravel.Words(1010, 657, 100, 0, point.x, point.y, point.z, heading, 0);
            world.Replicas.Receive(new ProtocolFrame(ProtocolWorld.NpcEnter, spawn));
            var gate = world.Replicas.FindNpc(1010);
            Assert.True(gate.Definition.IsFusionPortal);
            Assert.False(WorldNpcCatalog.Load().Find(1735).IsFusionPortal, "Dexbot warp agents share the gate category.");
            float deadline = Time.realtimeSinceStartup + 30;
            while (gate.LoadingModel)
            {
                Assert.Less(Time.realtimeSinceStartup, deadline);
                yield return null;
            }
            using var client = new FusionClient();
            ui = new GameplayUiController(root, GameplayUiValidationData.Session(), "ru", null, null);
            ui.ResolveServiceNpc = world.Replicas.FindNpc;
            ui.NanoRewardWorld = world;
            ui.ConfigureTravel(client, default, entry);
            var avatar = world.Player.GetComponent<NativeAvatarPreview>();
            var motorPosition = world.Player.position;
            var normal = new Pose();
            foreach (var mode in new[] { DialogueCameraMode.Normal, DialogueCameraMode.Shoulder })
            {
                var settings = new SettingsPreferences();
                settings.Set("camera.dialogue", (int)mode);
                settings.Apply();
                world.ConfigureCamera(settings);
                Assert.True(ui.OpenNpcTravel(gate.Entity, gate.Definition));
                world.ConversationNpcId = ui.ConversationNpcId;
                yield return WaitForGameTime(.85f);
                SavePreview("fusion-gate-" + mode);
                var lens = world.View.transform;
                if (mode == DialogueCameraMode.Normal) normal = new Pose(lens.position, lens.rotation);
                else
                {
                    Assert.Less(Quaternion.Angle(normal.rotation, lens.rotation), .1f);
                    Assert.Greater(Vector3.Dot(normal.position - lens.position, lens.forward), 0);
                    var head = world.View.WorldToViewportPoint(avatar.Head.position);
                    Assert.That(head.x, Is.InRange(.05f, .48f));
                    Assert.That(head.y, Is.InRange(.05f, .95f));
                    Assert.Greater(head.z, 0);
                    Assert.Less(Vector3.Distance(motorPosition, world.Player.position), .05f);
                    Assert.True(avatar.GetComponentsInChildren<SkinnedMeshRenderer>().Any(r => r.enabled && !r.forceRenderingOff));
                }
                ui.Windows.Close();
                world.ConversationNpcId = null;
                yield return null;
                Assert.That(avatar.PlayerAnimation.transform.parent, Is.SameAs(avatar.transform));
            }
        }

        [TestCase("A line.\n\nNext line.", "A line.", true, "Next line.")]
        [TestCase("A line.\n\nNext line.", "A line.", false, "A line.\n\nNext line.")]
        [TestCase("Another line.", "A line.", true, "Another line.")]
        [TestCase("Collect ten items.", "Collect two items.", true, "Collect ten items.")]
        [TestCase("Arrival", "Arrive", true, "Arrival")]
        [TestCase("Same line. ", "Same line.", false, null)]
        [TestCase("Same line. ", "Same line.", true, null)]
        public void JournalPopupOnlyOmitsAnEntirePreviousEntry(string current, string previous, bool newTextOnly, string expected)
        {
            Assert.AreEqual(expected, GameplayJournalNotice.UpdateText(current, previous, newTextOnly));
        }

        [UnityTest]
        public IEnumerator JournalUpdateShowsTheNewStageWithoutTakingInput()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            yield return ExerciseStreetScene(checkJournalUpdate: true);
        }

        IEnumerator CheckJournalUpdate(VisualElement root)
        {
            var entry = GameplayUiValidationData.Entry();
            entry.CharacterUid = System.DateTime.UtcNow.Ticks;
            Protocol0104.Write64(entry.RawLoadData, 4, entry.CharacterUid);
            string receipts = "FFOne.GuideMail.Read." + entry.CharacterUid;
            var session = new GameplayUiSession(_ => new GameplayLevelLimits(1000, 10000));
            session.SetWorld(entry);
            session.ApplyFrame(new ProtocolFrame(0x3100001c, ProtocolTravel.Words(546, 0)));
            using var client = new FusionClient();
            int arrivals = 0;
            ui = new GameplayUiController(root, session, "ru", null, null,
                cue => { if (cue == "email_arrived") arrivals++; });
            ui.ConfigureSocial(client, default, null, null);
            session.MissionEdge += ui.QueueMissionDialogue;
            var catalog = GameplayUiCatalog.Load();
            var keyboard = InputSystem.AddDevice<Keyboard>();
            VisualElement Card() => root.Q(className: "ff-journal-update-frame");
            IEnumerator Draw(float delta)
            {
                ui.Tick(delta, null, false);
                yield return null;
                ui.Tick(0, null, false);
                yield return null;
            }
            IEnumerator Press(Key key)
            {
                bool sent = false;
                void AfterInput()
                {
                    if (sent || InputState.currentUpdateType != InputUpdateType.Dynamic) return;
                    sent = true;
                    InputState.Change(keyboard, new KeyboardState(key));
                    ui.Tick(0, null, false);
                    InputState.Change(keyboard, new KeyboardState());
                }
                InputSystem.onAfterUpdate += AfterInput;
                try
                {
                    for (int i = 0; i < 30 && !sent; i++) yield return null;
                    Assert.True(sent);
                }
                finally { InputSystem.onAfterUpdate -= AfterInput; }
                yield return null;
            }
            try
            {
                yield return Draw(1);
                Assert.IsNull(Card(), "Restoring running quests must not replay old journal entries.");
                SavePreview("journal-update-before");
                Assert.True(session.ApplyFrame(new ProtocolFrame(0x3100001c, ProtocolTravel.Words(5127, 0))));
                ui.QueueMissionDialogue(2249, GameplayMissionEdge.Complete);
                yield return Draw(1);
                Assert.IsNull(Card(), "Accepting and turning in missions should not show a journal update.");

                ui.QueueMissionDialogue(461, GameplayMissionEdge.Start);
                Assert.True(session.ApplyFrame(new ProtocolFrame(0x3100001e, ProtocolTravel.Words(546))));
                Assert.True(session.ApplyFrame(new ProtocolFrame(0x3100001c, ProtocolTravel.Words(548, 0))));
                var firstCall = root.Q<NanoComMessageCard>();
                Assert.NotNull(firstCall);
                yield return WaitForGameTime(GameplayNanoComMessage.NpcLifetime);
                yield return WaitForGameTime(.7f);
                yield return Draw(1);
                Assert.AreNotSame(firstCall, root.Q<NanoComMessageCard>());
                Assert.IsNotNull(root.Q<NanoComMessageCard>());
                Assert.IsNull(Card(), "Wait until the NanoCom has finished speaking.");
                SavePreview("journal-update-call");
                yield return WaitForGameTime(GameplayNanoComMessage.NpcLifetime);
                yield return Draw(.15f);
                var card = Card();
                Assert.NotNull(card);
                Assert.That(card.worldBound.xMin, Is.LessThan(0));
                Assert.That(card.worldBound.xMax, Is.GreaterThan(0));
                SavePreview("journal-update-slide");
                yield return Draw(1);
                Assert.That(card.worldBound.center.y, Is.EqualTo(root.worldBound.center.y).Within(2));
                Assert.That(card.worldBound.xMin, Is.InRange(1f, 20f));
                Assert.That(card.Q<Label>(className: "ff-journal-update-title").text, Is.EqualTo("ЖУРНАЛ ОБНОВЛЕН"));
                Assert.That(card.Q<Label>(className: "ff-journal-update-name").text, Is.EqualTo("ЭДДИ"));
                Assert.That(card.Q<Label>(className: "ff-journal-update-name").resolvedStyle.fontSize, Is.EqualTo(13).Within(.1));
                var lines = card.Q(className: "ff-journal-update-lines").resolvedStyle.backgroundImage;
                Assert.That(lines.sprite ? lines.sprite.texture : lines.texture,
                    Is.SameAs(AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/UI/Artwork/en/world-map/overlays/line_main.png")));
                Assert.Zero(arrivals, "Mail must wait until both calls and the journal have finished.");
                Assert.That(card.Q<Image>().image, Is.SameAs(FFWidgets.Texture(catalog.NpcPortrait(774, "ru"))));
                var description = card.Q<Label>(className: "ff-journal-update-body");
                Assert.That(description.text, Is.EqualTo(catalog.Mission(548, "ru").ActiveDescription));
                Assert.That(description.layout.height, Is.LessThanOrEqualTo(description.parent.layout.height + 1));
                Assert.IsNull(root.Q<NanoComMessageCard>());
                Assert.False(ui.InputBlocked);
                Assert.False(card.Contains(root.panel.Pick(description.worldBound.center)));
                SavePreview("journal-update-ru");

                yield return Press(Key.Enter);
                yield return WaitForGameTime(.7f);
                yield return Draw(.7f);
                Assert.That(ui.Windows.Current, Is.EqualTo(GameplayWindow.NanoCom));
                Assert.That(card.parent.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
                SavePreview("journal-update-menu");
                Assert.True(ui.CloseWindow());
                yield return WaitForGameTime(.7f);
                Assert.AreSame(card, Card());
                ui.SetLanguage("en");
                yield return Draw(1);
                Assert.That(Card().Q<Label>(className: "ff-journal-update-title").text, Is.EqualTo("JOURNAL UPDATED"));
                Assert.That(Card().Q<Label>(className: "ff-journal-update-body").text,
                    Is.EqualTo(catalog.Mission(548, "en").ActiveDescription));
                SavePreview("journal-update-en");
                Assert.True(session.ApplyFrame(new ProtocolFrame(0x31000034, ProtocolTravel.Words(1))));
                yield return Press(Key.R);
                Assert.IsNull(Card());
                Assert.False(ui.Windows.IsOpen);
                ui.SetLanguage("ru");
                yield return Draw(1);
                var mail = root.Q(className: "ff-mail-update");
                Assert.NotNull(mail);
                var letter = GameplayUiController.GuideLetters(session.Snapshot, "ru").Single(m => m.BodyId == 10825);
                Assert.AreEqual(1, arrivals);
                Assert.AreEqual("НОВОЕ ПИСЬМО", mail.Q<Label>(className: "ff-journal-update-title").text);
                Assert.AreEqual(letter.Body, mail.Q<Label>(className: "ff-journal-update-body").text);
                var sender = FFWidgets.Texture(catalog.NpcPortrait(letter.Npc, "ru"));
                Assert.That(mail.Q<Image>().image, Is.SameAs(sender ? sender : FFWidgets.Texture(GameplayMinimap.Art + "new-mail")));
                Assert.That(mail.Q(className: "ff-journal-update-lines").resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
                Assert.False(PlayerPrefs.HasKey(receipts), "A preview must not mark a letter read.");
                SavePreview("journal-update-mail");
                yield return Press(Key.P);
                Assert.That(ui.Windows.Current, Is.EqualTo(GameplayWindow.Mail));
                Assert.IsNull(Card());
                yield return Draw(.7f);
                Assert.AreEqual(letter.Body, ui.Windows.View.Q<Label>(className: "mail-detail-body").text);
                Assert.AreEqual("10825", PlayerPrefs.GetString(receipts));
                SavePreview("journal-update-mail-open");
                ui.CloseWindow();
                yield return Draw(1);
                Assert.IsNull(Card(), "A kill counter change must not replay the description.");
                Assert.AreEqual(1, arrivals);
                SavePreview("journal-update-dismissed");

                ui.QueueMissionDialogue(415, GameplayMissionEdge.Success);
                ui.QueueMissionDialogue(416, GameplayMissionEdge.Start);
                yield return Draw(1);
                Assert.IsNull(Card(), "Identical stage descriptions should be silent.");

                ui.QueueMissionDialogue(5214, GameplayMissionEdge.Success);
                ui.QueueMissionDialogue(5215, GameplayMissionEdge.Start);
                yield return WaitForGameTime(GameplayNanoComMessage.NpcLifetime + .5f);
                root.style.width = 1280;
                root.style.height = 720;
                ui.SetLanguage("ru");
                yield return null;
                yield return Draw(1);
                yield return Draw(0);
                description = Card().Q<Label>(className: "ff-journal-update-body");
                var transcript = catalog.Mission(5215, "ru").ActiveDescription;
                string previous = catalog.Mission(5214, "ru").ActiveDescription;
                Assert.AreEqual(transcript.Substring(previous.Length).TrimStart(), description.text);
                var options = SettingsPreferences.Defaults();
                options["display"]["journal_new_text_only"] = false;
                SavePreview("journal-update-new-only", 1280, 720);
                ui.ApplyDisplayPreferences(options);
                yield return Draw(.1f);
                yield return Draw(0);
                description = Card().Q<Label>(className: "ff-journal-update-body");
                Assert.AreEqual(transcript, description.text);
                Assert.AreEqual(transcript, catalog.Mission(5215, "ru").ActiveDescription);
                SavePreview("journal-update-long-ru", 1280, 720);
                Assert.That(Card().worldBound.yMin, Is.EqualTo(216).Within(2));
                Assert.That(Card().worldBound.yMax, Is.LessThan(root.Q(className: "ff-chat-window").worldBound.yMin));
                Assert.True(description.isElided || description.text.EndsWith("…"));
                using var navigation = new GamepadNavigation(root, ui);
                yield return navigation.Press(new GamepadState(GamepadButton.DpadLeft));
                Assert.IsNull(Card());
                Assert.False(ui.Windows.IsOpen);
                yield return navigation.Press(new GamepadState(GamepadButton.DpadLeft));
                Assert.That(ui.Windows.Current, Is.EqualTo(GameplayWindow.Journal));
                SavePreview("journal-update-pad-journal", 1280, 720);
                ui.CloseWindow();

                ui.OpenNpcConversation(new WorldEntity { Kind = WorldEntityKind.Npc, NpcType = 774, Id = 12, Hp = 1 });
                Assert.True(session.ApplyFrame(new ProtocolFrame(0x3100001e, ProtocolTravel.Words(5127))));
                Assert.True(session.ApplyFrame(new ProtocolFrame(0x3100001c, ProtocolTravel.Words(5128, 0))));
                yield return Draw(12);
                Assert.IsNull(Card());
                SavePreview("journal-update-npc", 1280, 720);
                ui.CloseWindow();
                yield return WaitForGameTime(.7f);
                yield return Draw(5);
                SavePreview("journal-update-resumed", 1280, 720);
                ui.SetLanguage("en");
                yield return Draw(4.4f);
                Assert.IsNotNull(Card());
                yield return Draw(.61f);
                Assert.IsNull(Card());
                SavePreview("journal-update-expired", 1280, 720);

                Assert.True(session.ApplyFrame(new ProtocolFrame(0x3100001c, ProtocolTravel.Words(462, 0))));
                yield return Draw(5);
                Assert.NotNull(root.Q(className: "ff-mail-update"));
                Assert.AreEqual(2, arrivals);
                ui.SetLanguage("ru");
                yield return Draw(4.5f);
                Assert.NotNull(root.Q(className: "ff-mail-update"));
                yield return Draw(.51f);
                Assert.IsNull(Card());
                Assert.AreEqual(2, arrivals, "A language change must not signal another delivery.");
                Assert.AreEqual("10825", PlayerPrefs.GetString(receipts));
            }
            finally
            {
                InputSystem.RemoveDevice(keyboard);
                session.MissionEdge -= ui.QueueMissionDialogue;
                ui.Dispose();
                ui = null;
                PlayerPrefs.DeleteKey(receipts);
            }
            Assert.IsNull(Card());
        }

        IEnumerator ExerciseStreetScene(bool checkPresentation = false, bool checkOffers = false, bool checkJournalUpdate = false)
        {
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var root = panel.Root;
            var character = PreviewCharacter();
            var entry = GameplayUiValidationData.Entry();
            entry.X = 632032; entry.Y = 187177; entry.Z = -5500; entry.Angle = -45;
            var world = owner.AddComponent<NetworkWorldController>();
            var background = new RenderTexture(target.width, target.height, 24);
            try
            {
                var sceneWorld = new GameObject("World");
                sceneWorld.SetActive(false);
                sceneWorld.transform.SetParent(owner.transform, false);
                var stream = sceneWorld.AddComponent<WorldStreamer>();
                if (checkPresentation || checkOffers || checkJournalUpdate)
                {
                    stream.terrainMaterial = AssetDatabase.LoadAssetAtPath<Material>("Assets/World/Settings/Terrain.mat");
                    stream.sun = sceneWorld.AddComponent<Light>();
                    stream.sun.type = LightType.Directional;
                    stream.sun.shadowStrength = .65f;
                    stream.sun.transform.rotation = Quaternion.Euler(48, 75, 0);
                }
                world.Begin(character, entry, stream);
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
                // Journal and mail use protocol events and don't need a nearby NPC to spawn.
                if (checkJournalUpdate) yield return CheckJournalUpdate(root);
                // Spawn relative to the street, after the player has fallen from the entry point.
                var motor = world.Player.GetComponent<CharacterController>();
                deadline = Time.realtimeSinceStartup + 10;
                while (!motor.isGrounded && Time.realtimeSinceStartup < deadline) yield return null;
                Assert.That(motor.isGrounded, Is.True);
                if (checkJournalUpdate) yield break;
                var position = WorldCoordinates.ToServer(world.Player.position + world.Player.forward * 2 + world.Player.right);
                var spawn = ProtocolTravel.Words(1001, checkOffers ? 704 : 795, 100, 0, position.x, position.y, position.z, 135, 0);
                world.Replicas.Receive(new ProtocolFrame(ProtocolWorld.NpcEnter, spawn));
                var npc = world.Replicas.FindNpc(1001);
                if (checkOffers)
                {
                    yield return ExerciseFullJournal(root, world, npc.Entity);
                    world.Replicas.Receive(new ProtocolFrame(ProtocolWorld.NpcLeave, ProtocolTravel.Words(1001)));
                    yield return CheckFusionPortal(root, world, entry);
                    yield break;
                }
                if (checkPresentation)
                {
                    yield return CheckStreetPresentation(world, root, npc);
                    yield return CheckHiddenNpcCommands(world, root);
                    yield return CheckMobAttack(world);
                    yield return CheckWeaponPresentation(world, character);
                    yield break;
                }
                var session = GameplayUiValidationData.Session();
                ui = new GameplayUiController(root, session, "ru", null, null);
                ui.ResolveServiceNpc = world.Replicas.FindNpc;
                ui.NanoRewardWorld = world;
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
                var blackout = FFView.RequireClass<VisualElement>(root, "npc-conversation-entering");
                Assert.That(blackout.style.opacity.value, Is.EqualTo(1));
                Assert.That(blackout.pickingMode, Is.EqualTo(PickingMode.Ignore));
                var greeting = FFView.RequireClass<VisualElement>(root, "world-speech--ordinary");
                ui.UpdateWorldAnnotations(world, true, null);
                Assert.That(greeting.ClassListContains("world-annotation--visible"), Is.False,
                    "The first greeting should wait for the conversation camera.");
                world.ConversationNpcId = ui.ConversationNpcId;
                yield return null;
                Assert.That(ReadTargetPixels().All(pixel => pixel.r == 0 && pixel.g == 0 && pixel.b == 0 && pixel.a == 255),
                    Is.True, "The camera cut should be fully covered by black.");
                yield return Show(.2f, "reveal");
                yield return Show(1, "contact");
                Assert.That(blackout.parent, Is.Null);
                Assert.That(ends, Is.Zero);
                Assert.That(ui.Windows.Current, Is.EqualTo(GameplayWindow.NpcMissions));
                Assert.That(float.IsFinite(world.ConversationHeadTop), Is.True);
                var menu = FFView.RequireClass<VisualElement>(ui.Windows.View, "npc-mission-panel");
                Assert.That(greeting.ClassListContains("world-annotation--visible"), Is.True);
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
                Assert.AreEqual("content.tabledata.mission.mission_string.2544.str_name_string", LocalizationTarget.Key(bubble.Q<Label>()));
                Submit(FFView.RequireClass<Button>(ui.Windows.View, "npc-mission-close"));
                Assert.That(blackout.parent, Is.Not.Null);
                Assert.That(blackout.style.opacity.value, Is.EqualTo(1));
                yield return Show(1, "return");
                Assert.That(blackout.parent, Is.Null);
                Assert.That(bubble.panel, Is.SameAs(root.panel));
                Assert.That(npc.InConversation, Is.False);
                yield return Show(GameplayWorldAnnotations.SpeechLifetime(bubble.Q<Label>().resolvedStyle.height), "expired");
                Assert.That(bubble.panel, Is.Null);
                Assert.IsNull(root.Q(className: "world-speech--ordinary"), "The closed conversation must not replay its greeting.");

                foreach (string shot in new[] { "stationary", "shoulder", "isometric" })
                {
                    var preferences = new SettingsPreferences();
                    preferences.Set("camera.dialogue", shot == "shoulder" ? 1 : 2);
                    preferences.Set("camera.secret", shot == "isometric");
                    preferences.Apply();
                    world.ConfigureCamera(preferences, ChatCommandCatalog.Developer);
                    yield return Show(.7f, shot + "-before");
                    var origin = world.View.transform.position;
                    var angle = world.View.transform.rotation;
                    var facing = npc.transform.rotation;
                    ui.OpenNpcConversation(npc.Entity);
                    Assert.IsTrue(npc.InConversation);
                    Assert.True(ui.Windows.View.ClassListContains("npc-dialogue-fullscreen"));
                    if (shot != "shoulder")
                        Assert.IsNull(root.Q(className: "npc-conversation-entering"));
                    yield return Show(1, shot);
                    var line = FFView.RequireClass<VisualElement>(root, "world-speech--ordinary");
                    var options = FFView.RequireClass<VisualElement>(ui.Windows.View, "npc-mission-panel");
                    Assert.IsFalse(line.worldBound.Overlaps(options.worldBound), shot);
                    if (shot != "shoulder")
                    {
                        Assert.Less(Quaternion.Angle(facing, npc.transform.rotation), .05f);
                        Assert.Less(Quaternion.Angle(angle, world.View.transform.rotation), .05f);
                        Assert.That(Vector3.Distance(origin, world.View.transform.position),
                            Is.EqualTo(shot == "isometric" ? 2f : 0f).Within(.05f));
                    }
                    ui.Windows.Close();
                    yield return Show(1, shot + "-after");
                    Assert.IsFalse(npc.InConversation);
                    Assert.That(line.panel, Is.SameAs(root.panel), shot);
                    if (shot == "isometric")
                    {
                        Assert.Less(Vector3.Distance(origin, world.View.transform.position), .05f);
                        var cover = GameObject.CreatePrimitive(PrimitiveType.Cube);
                        cover.transform.SetParent(owner.transform, false);
                        cover.transform.SetPositionAndRotation(world.View.transform.position + world.View.transform.forward * 9,
                            world.View.transform.rotation);
                        cover.transform.localScale = new Vector3(2, 2, .15f);
                        yield return Show(.3f, shot + "-cover");
                        cover.transform.position += world.View.transform.right;
                        yield return Show(.3f, shot + "-partial-cover");
                        Object.Destroy(cover);
                    }
                }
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
        public void QuestSearchDistinguishesTaskMissionAndSpeakerIds()
        {
            var rule = FFOne.World.WorldMissionCatalog.Load().Find(657);
            bool Matches(string query) => FFOne.Editor.QuestWindow.MatchesTask(rule, "657  Going Places", query);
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
        public IEnumerator NightTintsPlayerNpcAndQuestBubblesWithoutFadingText()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var root = panel.Root;
            using var annotations = new GameplayWorldAnnotations(root);
            annotations.ShowPlayerBubble(1, "Встречаемся у фонтана!");
            annotations.ShowNpcBubble(new WorldEntity { Kind = WorldEntityKind.Npc, Id = 2 }, "Привет!");
            annotations.ShowNpcBubble(new WorldEntity { Kind = WorldEntityKind.Npc, Id = 3 }, "Пора в путь!", quest: true);
            var views = root.Query<VisualElement>(className: "world-speech").ToList();
            Assert.AreEqual(3, views.Count);
            for (int i = 0; i < views.Count; i++)
            {
                var view = views[i];
                view.AddToClassList("world-annotation--visible");
                GameplayWorldAnnotations.PlaceAnnotation(view, root, new Vector3(.3f + i * .2f, .5f, 1), 0,
                    FFView.RequireClass<VisualElement>(view, "world-speech-tail"));
            }
            foreach (bool night in new[] { false, true, false })
            {
                annotations.ApplyNight(night);
                yield return null; yield return null;
                foreach (var view in views)
                {
                    var tail = FFView.RequireClass<VisualElement>(view, "world-speech-tail");
                    var tint = view.resolvedStyle.unityBackgroundImageTintColor;
                    Assert.AreEqual(night ? .7f : 1, tint.r, .005f);
                    Assert.AreEqual(tint, tail.resolvedStyle.unityBackgroundImageTintColor);
                    Assert.AreEqual(1, tint.a);
                    Assert.AreEqual(Color.black, FFView.RequireClass<Label>(view, "world-speech-copy").resolvedStyle.color);
                }
                SavePreview(night ? "speech-night" : "speech-day");
            }

            var camera = owner.AddComponent<Camera>();
            camera.enabled = false;
            var hud = new GameplayTargetHud(root, "overhead");
            hud.Bind(new object(), "NPC", null, false, null, -1, null, null, "ru");
            var icon = FFView.RequireClass<Image>(root, "ff-target-reticle");
            hud.AimAt(camera, Vector3.forward * 6, 1, false, overheadTop: 1, night: true);
            Assert.AreEqual(.7f, icon.tintColor.r / icon.tintColor.a, .001f);
            hud.AimAt(camera, Vector3.forward * 6, 1, true, night: true);
            Assert.AreEqual(icon.tintColor.a, icon.tintColor.r, "Attack reticles are not overhead signs.");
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
                var view = FFView.InstantiateRoot("ui/views/Retrobution/WorldSpeech");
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
        public IEnumerator AdminLocalizationEditsAndExportsBothLanguages()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            yield return ExerciseAdminLocalization();
        }

        IEnumerator ExerciseAdminLocalization()
        {
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            // In the client the frontend root receives clicks through non-interactive HUD labels.
            panel.Root.pickingMode = PickingMode.Position;
            const string tab = "FFOne.Admin.Tab", key = "ui.admin.character";
            int? savedTab = PlayerPrefs.HasKey(tab) ? PlayerPrefs.GetInt(tab) : null;
            string directory = Path.GetFullPath(Path.Combine("Logs", "GameplayUiPreview", System.Guid.NewGuid().ToString("N")));
            try
            {
                foreach (string locale in new[] { "ru", "en" })
                {
                    PlayerPrefs.SetInt(tab, 2);
                    settings.scale = locale == "ru" ? 1.5f : 1;
                    string file = Path.Combine(directory, locale, "ToSer", "FFOne_Localization_Patch.json");
                    using var client = new FusionClient();
                    var session = GameplayUiValidationData.Session();
                    ui = new GameplayUiController(panel.Root, session, locale, null, null)
                        { LocalizationFile = file };
                    ui.ConfigureSocial(client, default, null, null);
                    ui.ConfigureChatCommands(30, null);
                    Assert.True(ui.Windows.Open(GameplayWindow.Admin));
                    yield return null; yield return null;
                    T Find<T>(string role) where T : VisualElement => FFView.RequireClass<T>(panel.Root, "ff-l10n-" + role);
                    void Press(string role) => Submit(Find<Button>(role));
                    void Capture(string step) => SavePreview("localization-" + locale + "-" + step);
                    void Key(TextField field, KeyCode code, EventModifiers modifiers = EventModifiers.None)
                    {
                        using var evt = KeyDownEvent.GetPooled(new Event
                            { type = EventType.KeyDown, keyCode = code, modifiers = modifiers });
                        evt.target = field;
                        field.SendEvent(evt);
                    }
                    var character = FFView.RequireClass<Button>(ui.Windows.View, "ff-admin-character");
                    var caption = FFView.RequireClass<Label>(character, "ff-admin-tab-label");
                    var toggle = Find<Button>("toggle");
                    Assert.AreSame(toggle, toggle.panel.Pick(toggle.worldBound.center));
                    Assert.That(caption.pickingMode, Is.EqualTo(PickingMode.Ignore));
                    var input = new Event { button = 0, mousePosition = caption.worldBound.center, clickCount = 1,
                        modifiers = EventModifiers.Shift };
                    void ShiftClick(TextElement label = null)
                    {
                        label ??= caption;
                        input.mousePosition = label.worldBound.center;
                        var hit = label.panel.Pick(input.mousePosition);
                        Assert.NotNull(hit);
                        input.type = EventType.MouseDown;
                        using (var down = PointerDownEvent.GetPooled(input))
                        {
                            down.target = hit;
                            hit.SendEvent(down);
                        }
                        input.type = EventType.MouseUp;
                        using var up = PointerUpEvent.GetPooled(input);
                        up.target = hit;
                        hit.SendEvent(up);
                    }
                    Capture("disabled");
                    ShiftClick();
                    Assert.False(ui.EditingTranslation);
                    Submit(toggle);
                    yield return null; yield return null;
                    Capture("enabled");
                    ShiftClick();
                    yield return null; yield return null;
                    Assert.True(ui.EditingTranslation);
                    Assert.AreEqual(key, Find<Label>("key").text);
                    var en = Find<TextField>("en");
                    var ru = Find<TextField>("ru");
                    Assert.AreEqual(LocalizationCatalog.Original(key, "en"), en.value);
                    Assert.AreEqual(LocalizationCatalog.Original(key, "ru"), ru.value);
                    Assert.That(en.worldBound.width, Is.GreaterThan(200));
                    Assert.That(en.worldBound.xMax, Is.LessThan(ru.worldBound.xMin));
                    Assert.AreNotSame(toggle, toggle.panel.Pick(toggle.worldBound.center));
                    Capture("edit");
                    en.value = "HERO {unknown}";
                    ru.value = "ГЕРОЙ";
                    Press("save");
                    yield return null; yield return null;
                    Assert.True(Find<Label>("status").ClassListContains("ff-admin-error"));
                    Assert.False(File.Exists(file));
                    Capture("validation");
                    en.value = "HERO";
                    if (locale == "en") Key(en, KeyCode.S, EventModifiers.Control);
                    else Press("save");
                    yield return null; yield return null;
                    Assert.False(ui.EditingTranslation);
                    Assert.AreEqual(locale == "ru" ? "ГЕРОЙ" : "HERO", caption.text);
                    var exported = new LocalizationPatch(file, LocalizationCatalog.Original);
                    CollectionAssert.AreEqual(new[] { key }, exported.Keys);
                    Assert.AreEqual("HERO", exported.Lookup(key, "en"));
                    Assert.AreEqual("ГЕРОЙ", exported.Lookup(key, "ru"));
                    Capture("saved");
                    Press("changes");
                    yield return null; yield return null;
                    var records = Find<ListView>("records");
                    Assert.AreEqual(1, records.itemsSource.Count);
                    Capture("list");
                    var search = Find<TextField>("search");
                    search.value = "ui.hud.chat.reward.taros";
                    float deadline = Time.realtimeSinceStartup + 4;
                    while (!records.itemsSource.Contains(search.value) && Time.realtimeSinceStartup < deadline) yield return null;
                    Assert.That(records.itemsSource, Does.Contain(search.value));
                    yield return null; yield return null;
                    Capture("search");
                    records.selectedIndex = records.itemsSource.IndexOf(search.value);
                    yield return null; yield return null;
                    StringAssert.Contains("{amount}", Find<Label>("tokens").text);
                    Capture("template");
                    ru.value = "Черновик";
                    if (locale == "ru") Key(ru, KeyCode.Escape);
                    else Press("cancel");
                    yield return null; yield return null;
                    Press("reset");
                    yield return null; yield return null;
                    Capture("confirm-reset");
                    Press("keep");
                    yield return null;
                    Assert.AreEqual(locale == "ru" ? "ГЕРОЙ" : "HERO", caption.text);
                    Press("reset");
                    yield return null;
                    Press("confirm-reset");
                    yield return null; yield return null;
                    Assert.AreEqual(LocalizationCatalog.Original(key, locale), caption.text);
                    Assert.IsEmpty(new LocalizationPatch(file, LocalizationCatalog.Original).Keys);
                    Capture("reset");
                    Press("undo");
                    yield return null; yield return null;
                    Assert.AreEqual(locale == "ru" ? "ГЕРОЙ" : "HERO", caption.text);
                    Capture("undo");
                    Press("done");
                    yield return null; yield return null;
                    ShiftClick();
                    yield return null; yield return null;
                    Press("original");
                    yield return null; yield return null;
                    Assert.AreEqual(LocalizationCatalog.Original(key, locale), caption.text);
                    Capture("restored");
                    Assert.True(ui.CloseWindow());
                    Assert.True(ui.Windows.Open(GameplayWindow.Admin));
                    yield return null; yield return null;
                    Assert.True(Find<Button>("toggle").ClassListContains("ff-admin-current"));
                    Press("changes");
                    yield return null; yield return null;
                    Assert.IsEmpty(Find<ListView>("records").itemsSource);
                    Capture("empty");
                    Press("close");
                    yield return null;
                    Assert.False(ui.EditingTranslation);
                    Assert.True(ui.CloseWindow());
                    Assert.True(ui.Windows.Open(GameplayWindow.Inventory));
                    yield return null; yield return null;
                    ShiftClick(FFView.RequireClass<Label>(ui.Windows.View, "inventory-nanos-caption"));
                    yield return null; yield return null;
                    Assert.True(ui.EditingTranslation);
                    Assert.AreEqual("ui.inventory.caption.nanos", Find<Label>("key").text);
                    Assert.False(ui.Windows.View.ClassListContains("inventory-show-nanos"));
                    Capture("inventory");
                    Press("close");
                    Assert.True(ui.CloseWindow());
                    const string chatKey = "ui.chat.command.nano.rejected";
                    ui.ReceiveChat(new ProtocolFrame(0x31000054, ProtocolTravel.Words(session.Snapshot.PlayerId, 73)));
                    var player = new byte[264];
                    Protocol0104.Write32(player, 0, session.Snapshot.PlayerId);
                    Protocol0104.WriteUtf16(player, 4, 128, LocalizationCatalog.Lookup(chatKey, locale).Replace("{error}", "73"));
                    ui.ReceiveChat(new ProtocolFrame(ProtocolChat.Success, player));
                    yield return null; yield return null;
                    var rows = panel.Root.Query<Label>(className: "ff-chat-message").ToList();
                    Assert.IsTrue(LocalizationTarget.IsExcluded(rows[^1]));
                    ShiftClick(rows[^1]);
                    Assert.False(ui.EditingTranslation);
                    ShiftClick(rows[^2]);
                    yield return null; yield return null;
                    Assert.True(ui.EditingTranslation);
                    Assert.AreEqual(chatKey, Find<Label>("key").text);
                    StringAssert.Contains("{error}", Find<TextField>("ru").value);
                    Capture("chat");
                    Press("close");

                    const string districtKey = "content.location.world.orchid_bay";
                    session.Relocate(0, 170000, 110000, 0);
                    ui.PresentMap(0);
                    yield return null; yield return null;
                    var district = FFView.RequireClass<Label>(panel.Root, "ff-minimap-district");
                    Assert.AreEqual(GameplayMinimap.WrapDistrict(LocalizationCatalog.Original(districtKey, locale).ToUpperInvariant()), district.text);
                    Capture("district");
                    ShiftClick(district);
                    yield return null; yield return null;
                    Assert.AreEqual(districtKey, Find<Label>("key").text);
                    en = Find<TextField>("en");
                    ru = Find<TextField>("ru");
                    Assert.AreEqual(LocalizationCatalog.Original(districtKey, "en"), en.value);
                    Capture("district-edit");
                    en.value = "Blue Bay";
                    ru.value = "Синяя бухта";
                    Press("save");
                    ui.PresentMap(0);
                    yield return null; yield return null;
                    Assert.AreEqual(locale == "ru" ? "СИНЯЯ\nБУХТА" : "BLUE\nBAY", district.text);
                    Capture("district-saved");

                    var npc = new WorldEntity { Kind = WorldEntityKind.Npc, Id = 1001, NpcType = 795, Hp = 100 };
                    string speechKey = $"content.tabledata.npc.npc_string.{WorldNpcCatalog.Load().Find(npc.NpcType).GreetingId}.str_comment";
                    ui.OpenNpcConversation(npc);
                    yield return WaitForGameTime(.7f);
                    var speech = FFView.RequireClass<VisualElement>(panel.Root, "world-speech--ordinary");
                    var words = FFView.RequireClass<Label>(speech, "world-speech-copy");
                    speech.AddToClassList("world-annotation--visible");
                    GameplayWorldAnnotations.PlaceAnnotation(speech, panel.Root, new Vector3(.35f, .5f, 1), 38,
                        FFView.RequireClass<VisualElement>(speech, "world-speech-tail"), conversation: true);
                    yield return null; yield return null;
                    Assert.AreSame(ui.Windows.View, words.panel.Pick(words.worldBound.center));
                    Capture("greeting");
                    ShiftClick(words);
                    yield return null; yield return null;
                    Assert.AreEqual(speechKey, Find<Label>("key").text);
                    Assert.AreEqual(LocalizationCatalog.Original(speechKey, locale), words.text);
                    Capture("greeting-edit");
                    en.value += " Hello!";
                    ru.value += " Привет!";
                    Press("save");
                    yield return null; yield return null;
                    Assert.AreEqual(locale == "ru" ? ru.value : en.value, words.text);
                    Assert.AreEqual(GameplayWindow.NpcMissions, ui.Windows.Current);
                    CollectionAssert.AreEquivalent(new[] { districtKey, speechKey }, new LocalizationPatch(file, LocalizationCatalog.Original).Keys);
                    Capture("greeting-saved");
                    Assert.True(ui.CloseWindow());

                    const string messageKey = "content.tabledata.mission.mission_string.15442.str_name_string";
                    ui.QueueMissionDialogue(5234, GameplayMissionEdge.Start);
                    yield return WaitForGameTime(.7f);
                    var call = panel.Root.Q<NanoComMessageCard>();
                    Assert.NotNull(call);
                    var line = panel.Root.Query<Label>(className: "ff-chat-message").ToList().Last();
                    var original = LocalizationCatalog.Original(messageKey, locale);
                    Assert.AreEqual(messageKey, LocalizationTarget.Key(line));
                    string prefix = line.text.Substring(0, line.text.Length - original.Length);
                    ShiftClick(line);
                    yield return null; yield return null;
                    Assert.AreEqual(messageKey, Find<Label>("key").text);
                    Capture("npc-message-edit");
                    en.value = "Meet me by the bridge!";
                    ru.value = "Встретимся у моста!";
                    Press("save");
                    yield return null; yield return null;
                    string edited = locale == "ru" ? ru.value : en.value;
                    Assert.AreEqual(prefix + edited, line.text);
                    Assert.AreEqual(edited, call.Body.text);
                    Capture("npc-message-saved");
                    ShiftClick(call.Body);
                    yield return null; yield return null;
                    Assert.AreEqual(messageKey, Find<Label>("key").text);
                    Press("original");
                    yield return null; yield return null;
                    Assert.AreEqual(original, call.Body.text);
                    Assert.AreEqual(prefix + original, line.text);
                    ui.ConfigureChatCommands(100, null);
                    ui.Tick(.01f, null, false);
                    Assert.IsNull(LocalizationCatalog.Preview);
                    ui.Dispose();
                    ui = null;
                }
            }
            finally
            {
                ui?.Dispose();
                ui = null;
                if (savedTab.HasValue) PlayerPrefs.SetInt(tab, savedTab.Value);
                else PlayerPrefs.DeleteKey(tab);
                PlayerPrefs.Save();
            }
        }

        [UnityTest]
        public IEnumerator CameraModesEnterAndExitThroughLocalizedMenus()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var world = owner.AddComponent<NetworkWorldController>();
            var camera = new GameObject("Camera preview").AddComponent<Camera>();
            camera.enabled = false;
            camera.transform.SetParent(owner.transform, false);
            typeof(NetworkWorldController).GetProperty(nameof(world.View)).SetValue(world, camera);
            typeof(NetworkWorldController).GetProperty(nameof(world.Player)).SetValue(world, owner.transform);
            world.MovementEnabled = true;
            world.InputBlocked = true; // Keep the offscreen panel from capturing the editor cursor.
            float timeScale = Time.timeScale;
            var hud = UiLayers.For(panel.Root).Host(UiLayer.Hud);
            const string tab = "FFOne.Admin.Tab";
            int? savedTab = PlayerPrefs.HasKey(tab) ? PlayerPrefs.GetInt(tab) : null;
            try
            {
                foreach (string locale in new[] { "ru", "en" })
                foreach (bool photo in new[] { false, true })
                {
                    settings.scale = locale == "ru" ? 1.5f : 1;
                    int level = photo ? 100 : 30;
                    world.ConfigureCamera(new SettingsPreferences(), level);
                    using var client = new FusionClient();
                    ui = new GameplayUiController(panel.Root, GameplayUiValidationData.Session(), locale, null, null);
                    ui.ConfigureSocial(client, default, null, null);
                    ui.ConfigureChatCommands(level, world);
                    if (photo) Assert.False(ui.Windows.Open(GameplayWindow.Admin));
                    else PlayerPrefs.SetInt(tab, 2);
                    Assert.True(ui.Windows.Open(photo ? GameplayWindow.NanoCom : GameplayWindow.Admin));
                    var menu = ui.Windows.View;
                    if (photo) yield return WaitForGameTime(.65f);
                    else Submit(FFView.RequireClass<Button>(menu, "ff-admin-labels"));
                    yield return null; yield return null;
                    var button = photo ? GameplayNanoComView.Action(menu, "photo") :
                        FFView.RequireClass<Button>(menu, "ff-admin-free-camera");
                    TextElement caption = photo ? FFView.RequireClass<Label>(button, "nanocom-label-photo") : button;
                    string expected = (locale, photo) switch
                    {
                        ("ru", true) => "ФОТОРЕЖИМ",
                        ("ru", false) => "СВОБОДНАЯ КАМЕРА",
                        _ => photo ? "PHOTO MODE" : "FREE CAMERA"
                    };
                    Assert.AreEqual(expected, caption.text);
                    AssertFits(caption);
                    Assert.AreSame(button, button.panel.Pick(button.worldBound.center));
                    if (!photo)
                    {
                        var speedometer = FFView.RequireClass<Button>(menu, "ff-admin-speedometer");
                        StringAssert.StartsWith(locale == "ru" ? "Спидометр" : "Speedometer", speedometer.text);
                        AssertFits(speedometer);
                        Assert.AreSame(speedometer, speedometer.panel.Pick(speedometer.worldBound.center));
                        Submit(speedometer);
                        Assert.True(speedometer.ClassListContains("ff-admin-current"));
                        StringAssert.Contains(locale == "ru" ? "500 см/с" : "500 cm/s", ui.SpeedLine(new Vector3(3, 12, 4)));
                        Assert.AreEqual(ui.SpeedLine(Vector3.zero), ui.SpeedLine(Vector3.down * 10));
                        yield return null;
                    }
                    string preview = "camera-" + locale + (photo ? "-photo-" : "-free-");
                    SavePreview(preview + "menu");
                    Submit(button);
                    yield return null; yield return null;
                    Assert.True(world.DetachedCameraActive);
                    Assert.AreEqual(photo, world.PhotoMode);
                    Assert.AreEqual(photo ? 0f : timeScale, Time.timeScale);
                    Assert.False(ui.Windows.IsOpen);
                    Assert.AreEqual(DisplayStyle.None, hud.resolvedStyle.display);
                    var hint = FFView.RequireClass<Label>(panel.Root, "ff-camera-hint");
                    if (photo) StringAssert.Contains(locale == "ru" ? "сервере" : "server", hint.text);
                    else StringAssert.StartsWith(expected, hint.text);
                    foreach (string key in new[] { "Shift", "Alt", "Esc" }) StringAssert.Contains(key, hint.text);
                    SavePreview(preview + "hint");
                    if (photo && locale == "en")
                    {
                        world.enabled = false;
                        Assert.AreEqual(timeScale, Time.timeScale);
                        world.enabled = true;
                    }
                    else
                    {
                        var keyboard = InputSystem.AddDevice<Keyboard>();
                        try
                        {
                            yield return PressDuringPlayerUpdate(down =>
                                InputState.Change(keyboard, down ? new KeyboardState(Key.Escape) : default));
                        }
                        finally { InputSystem.RemoveDevice(keyboard); }
                    }
                    yield return null; yield return null;
                    Assert.False(world.DetachedCameraActive);
                    Assert.False(world.PhotoMode);
                    Assert.AreEqual(timeScale, Time.timeScale);
                    Assert.IsNull(hint.panel);
                    Assert.AreEqual(DisplayStyle.Flex, hud.resolvedStyle.display);
                    SavePreview(preview + "exit");
                    if (photo)
                    {
                        var keyboard = InputSystem.AddDevice<Keyboard>();
                        try
                        {
                            yield return PressDuringPlayerUpdate(down =>
                                InputState.Change(keyboard, down ? new KeyboardState(Key.F9) : default),
                                () => ui.Tick(Time.unscaledDeltaTime, null, false));
                            Assert.True(world.PhotoMode);
                            Assert.AreEqual(0, Time.timeScale);
                            yield return PressDuringPlayerUpdate(down =>
                                InputState.Change(keyboard, down ? new KeyboardState(Key.Escape) : default));
                            Assert.False(world.DetachedCameraActive);
                            Assert.AreEqual(timeScale, Time.timeScale);
                        }
                        finally { InputSystem.RemoveDevice(keyboard); }
                    }
                    ui.Dispose();
                    ui = null;
                }
            }
            finally
            {
                world.ExitDetachedCamera();
                Time.timeScale = timeScale;
                if (savedTab.HasValue) PlayerPrefs.SetInt(tab, savedTab.Value);
                else PlayerPrefs.DeleteKey(tab);
                PlayerPrefs.Save();
            }
        }

        [UnityTest]
        public IEnumerator ArchiveStationAndReportUseLiveWindowControls()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            const string tab = "FFOne.Admin.Tab", slot = "FFOne.NanoPreset.test.9001.0", report = "FFOne.Admin.LastLocationReport";
            string folder = Directory.CreateDirectory(Path.Combine(Application.temporaryCachePath, Path.GetRandomFileName())).FullName;
            string file = Path.Combine(folder, "ToFix.txt");
            int? savedTab = PlayerPrefs.HasKey(tab) ? PlayerPrefs.GetInt(tab) : null;
            string savedSlot = PlayerPrefs.HasKey(slot) ? PlayerPrefs.GetString(slot) : null;
            string savedReport = PlayerPrefs.HasKey(report) ? PlayerPrefs.GetString(report) : null;
            try
            {
                foreach (string locale in new[] { "ru", "en" })
                {
                    PlayerPrefs.DeleteKey(slot);
                    PlayerPrefs.DeleteKey(report);
                    PlayerPrefs.SetInt(tab, 0);
                    using var client = new FusionClient();
                    var entry = GameplayUiValidationData.Entry();
                    int bit = WorldMissionCatalog.Load().Find(2).MissionId - 1;
                    entry.RawLoadData[1712 + bit / 8] |= (byte)(1 << (bit % 8));
                    var session = GameplayUiValidationData.Session();
                    session.SetWorld(entry);
                    ui = new GameplayUiController(panel.Root, session, locale, null, null);
                    ui.ConfigureTravel(client, default, entry);
                    ui.AdminOutputDirectory = folder;
                    ui.PresetServer = "test";
                    ui.ConfigureSocial(client, default, null, null);
                    ui.ConfigureChatCommands(30, null);
                    T Find<T>(string role) where T : VisualElement => FFView.RequireClass<T>(ui.Windows.View, role);
                    Assert.True(ui.Windows.Open(GameplayWindow.Journal));
                    Submit(Find<Button>("ff-tab-completed"));
                    yield return null; yield return null;
                    SavePreview("archive-" + locale);
                    var mission = GameplayUiCatalog.Load().Mission(2, locale);
                    Assert.AreEqual(mission.MissionSummary, Find<Label>("ff-row-objective-label").text);
                    Assert.AreEqual(mission.CompletedSummary, Find<Label>("mission-description-copy").text);
                    ui.Windows.Close();
                    var npc = new WorldEntity { Kind = WorldEntityKind.Npc, NpcType = 640, Id = 10640, Hp = 1 };
                    Assert.True(ui.OpenNpcTravel(npc, WorldNpcCatalog.Load().Find(640)));
                    yield return new WaitForSecondsRealtime(.65f);
                    Submit(ui.Windows.View.Q<Button>("npc-use-service"));
                    yield return null; yield return null;
                    SavePreview("presets-" + locale);
                    var save = Find<Button>("nano-preset-save");
                    Assert.AreSame(save, save.panel.Pick(save.worldBound.center));
                    Submit(save);
                    yield return null; yield return null;
                    SavePreview("presets-choose-" + locale);
                    Assert.That(FFView.RequireClass<VisualElement>(ui.ActiveInventoryDetail, "nano-preset-cost")
                        .resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
                    var button = FFView.RequireClass<Button>(ui.ActiveInventoryDetail, "nano-preset-slot");
                    Assert.AreSame(button, button.panel.Pick(button.worldBound.center));
                    Submit(FFView.RequireClass<Button>(ui.ActiveInventoryDetail, "nano-preset-slot"));
                    Assert.AreEqual("1,2,3", PlayerPrefs.GetString(slot));
                    Submit(save);
                    Submit(FFView.RequireClass<Button>(ui.ActiveInventoryDetail, "nano-preset-slot"));
                    yield return null; yield return null;
                    SavePreview("presets-overwrite-" + locale);
                    Submit(FFView.RequireClass<Button>(panel.Root, "gameplay-prompt-cancel"));
                    Submit(FFView.RequireClass<Button>(ui.ActiveInventoryDetail, "nano-preset-cancel"));
                    ui.Windows.Close();
                    Assert.True(ui.Windows.Open(GameplayWindow.Admin));
                    Submit(Find<Button>("ff-admin-labels"));
                    Submit(Find<Button>("ff-report-open"));
                    var description = Find<TextField>("ff-report-text");
                    description.value = locale == "ru" ? "Проверить коллизию на повороте" : "Check collision on the bend";
                    yield return null; yield return null;
                    Assert.Greater(description.resolvedStyle.height, 120);
                    SavePreview("report-" + locale);
                    Assert.AreEqual(description.value, PlayerPrefs.GetString(report));
                    var write = Find<Button>("ff-report-save");
                    Assert.AreSame(write, write.panel.Pick(write.worldBound.center));
                    Find<TextField>("ff-report-x").value = "";
                    Submit(write);
                    yield return null; yield return null;
                    SavePreview("report-invalid-" + locale);
                    string previous = File.Exists(file) ? File.ReadAllText(file) : "";
                    Find<TextField>("ff-report-x").value = "-123";
                    Submit(write);
                    string contents = File.ReadAllText(file);
                    StringAssert.StartsWith(previous, contents);
                    StringAssert.Contains("X=-123", contents.Substring(previous.Length));
                    StringAssert.Contains(description.value, contents.Substring(previous.Length));
                    Submit(Find<Button>("ff-report-open"));
                    Assert.AreEqual(description.value, Find<TextField>("ff-report-text").value);
                    Submit(Find<Button>("ff-report-back"));
                    ui.Windows.Close();
                    ui.Dispose();
                    ui = null;
                }
            }
            finally
            {
                ui?.Dispose();
                ui = null;
                if (savedTab.HasValue) PlayerPrefs.SetInt(tab, savedTab.Value); else PlayerPrefs.DeleteKey(tab);
                if (savedSlot != null) PlayerPrefs.SetString(slot, savedSlot); else PlayerPrefs.DeleteKey(slot);
                if (savedReport != null) PlayerPrefs.SetString(report, savedReport); else PlayerPrefs.DeleteKey(report);
                PlayerPrefs.Save();
                File.Delete(file);
                Directory.Delete(folder);
            }
        }

        [UnityTest]
        public IEnumerator AchievementWindowsRespectSecrecyAndAnnounceOnlyNewUnlocks()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            const string tab = "FFOne.Admin.Tab";
            int? saved = PlayerPrefs.HasKey(tab) ? PlayerPrefs.GetInt(tab) : null;
            var folder = Directory.CreateDirectory(Path.Combine(Application.temporaryCachePath, Path.GetRandomFileName())).FullName;
            try
            {
                foreach (string locale in new[] { "ru", "en" })
                {
                    PlayerPrefs.SetInt(tab, 2);
                    settings.scale = locale == "ru" ? 1.5f : 1;
                    using var client = new FusionClient();
                    int chimes = 0;
                    var prefs = new SettingsPreferences();
                    prefs.SetLocale("text_locale", locale);
                    ui = new GameplayUiController(panel.Root, GameplayUiValidationData.Session(), locale, null, null,
                        sound => { if (sound == "wineffect") chimes++; });
                    ui.AdminOutputDirectory = folder;
                    ui.AdminPreferences = prefs;
                    ui.ConfigureSocial(client, default, null, null);
                    ui.ConfigureChatCommands(30, null);
                    var root = panel.Root;
                    T Find<T>(string role) where T : VisualElement => FFView.RequireClass<T>(root, role);
                    void Click(string role) => Submit(Find<Button>(role));
                    void Reply(uint type, object data) => ui.ReceiveChatGameplay(new ProtocolFrame(type,
                        System.Text.Encoding.UTF8.GetBytes(Newtonsoft.Json.JsonConvert.SerializeObject(data))));
                    void Sync(object item, bool earned, bool notify) => Reply(ProtocolAdministration.Achievement,
                        new { achievement = item, count = earned ? 1 : 0, unlocked = earned, notify });
                    object added = null;
                    ui.SendEditorCommand = bytes =>
                    {
                        var request = Newtonsoft.Json.Linq.JObject.Parse(System.Text.Encoding.UTF8.GetString(bytes));
                        added = request["achievement"];
                        Sync(added, false, false);
                        Reply(ProtocolAdministration.EditReply, new { id = (int)request["id"], more = false });
                        return System.Threading.Tasks.Task.CompletedTask;
                    };
                    Assert.True(ui.Windows.Open(GameplayWindow.Admin));
                    yield return null; yield return null;
                    var window = Find<VisualElement>("ff-admin-window");
                    Assert.LessOrEqual(Find<Button>("ff-admin-close").worldBound.xMax, window.worldBound.xMax + 1);
                    Click("ff-admin-export");
                    Assert.True(File.Exists(Path.Combine(folder, "PlayerSettings.txt")));
                    Click("ff-admin-import");
                    var right = Find<Button>("ff-admin-scroll-right");
                    for (int i = 0; i < 5 && right.enabledSelf; i++) Submit(right);
                    yield return null;
                    Assert.False(right.enabledSelf);
                    Assert.IsTrue(Find<Button>("ff-admin-scroll-left").enabledSelf);
                    var tabs = root.Query<Button>(className: "ff-admin-tab").ToList()
                        .Where(b => b.resolvedStyle.display != DisplayStyle.None).ToList();
                    Assert.That(tabs.Count, Is.EqualTo(8));
                    Assert.That(tabs.All(b => Mathf.Abs(b.layout.width - tabs[0].layout.width) < 1));
                    Click("ff-admin-achievements");
                    Click("ff-achievement-add");
                    yield return null;
                    Click("ff-achievement-cancel");
                    Click("ff-achievement-add");
                    var title = Find<TextField>("ff-achievement-title");
                    title.value = locale == "ru" ? "Старые знакомые" : "Old friends";
                    Find<TextField>("ff-achievement-copy").value = locale == "ru" ? "Поговорите с жителем города." : "Talk to a resident.";
                    Find<DropdownField>("ff-achievement-secrecy").index = 1;
                    var condition = Find<DropdownField>("ff-achievement-event");
                    condition.index = 1;
                    Assert.That(Find<DropdownField>("ff-achievement-npc").choices.Count, Is.GreaterThan(1));
                    condition.index = 0;
                    Find<DropdownField>("ff-achievement-icon-choice").index = 1;
                    yield return null; yield return null;
                    SavePreview("achievement-editor-" + locale);
                    Click("ff-achievement-save");
                    yield return null; yield return null;
                    Assert.NotNull(added, Find<Label>("ff-admin-status").text);
                    Click("ff-achievement-export");
                    Click("ff-achievement-import");
                    yield return null; yield return null;
                    var known = new { key = "1234567890abcdef1234567890abcdef", title = locale == "ru" ? "Первая победа" : "First victory",
                        description = locale == "ru" ? "Победите противника." : "Defeat an enemy.",
                        npc = 253, icon = 0, comparison = 0, value = 1, defeat = true, secret = false };
                    Sync(known, false, false);
                    Sync(added, true, false);
                    yield return null; yield return null;
                    SavePreview("achievement-admin-" + locale);
                    Assert.Zero(chimes);
                    Submit(root.Query<Button>(className: "ff-achievement-reset").ToList().First(b => b.enabledSelf));
                    yield return null; yield return null;
                    ui.Windows.Close();
                    Assert.True(ui.Windows.Open(GameplayWindow.NanoCom));
                    var guide = Find<Button>("nanocom-action-guide");
                    float until = Time.realtimeSinceStartup + 3;
                    while (!guide.enabledInHierarchy && Time.realtimeSinceStartup < until) yield return null;
                    Assert.True(guide.enabledInHierarchy);
                    Submit(guide);
                    var tabsInGuide = root.Query<Button>(className: "database-tab").ToList();
                    Assert.AreEqual(6, tabsInGuide.Count);
                    Submit(tabsInGuide[4]);
                    yield return null; yield return null;
                    var database = Find<VisualElement>("database-achievements");
                    Assert.AreEqual(1, database.Q<ListView>().itemsSource.Count);
                    Sync(added, true, true);
                    Sync(added, true, true);
                    yield return null; yield return null;
                    Assert.AreEqual(2, database.Q<ListView>().itemsSource.Count);
                    SavePreview("achievement-database-" + locale);
                    ui.CloseWindow();
                    ui.Windows.Close();
                    ui.Tick(.1f, null, false);
                    Assert.Zero(chimes, "The NanoCom drawer is still closing.");
                    until = Time.realtimeSinceStartup + 3;
                    while (chimes == 0 && Time.realtimeSinceStartup < until)
                    {
                        yield return null;
                        ui.Tick(Time.deltaTime, null, false);
                    }
                    Assert.IsNull(root.Q<VisualElement>(className: "nanocom-drawer"));
                    ui.Hud.StartVehicleCooldown();
                    yield return null; yield return null;
                    SavePreview("vehicle-cooldown-" + locale);
                    ui.Hud.UpdateVehicleCooldown(Gameplay.VehicleActions.Cooldown * .5f);
                    Assert.AreEqual(1, chimes);
                    yield return null; yield return null;
                    SavePreview("achievement-toast-" + locale);
                    ui.Tick(5, null, false);
                    ui.Tick(.1f, null, false);
                    Assert.AreEqual(1, chimes);
                    ui.Dispose();
                    ui = null;
                }
            }
            finally
            {
                if (saved.HasValue) PlayerPrefs.SetInt(tab, saved.Value); else PlayerPrefs.DeleteKey(tab);
                PlayerPrefs.Save();
                File.Delete(Path.Combine(folder, "PlayerSettings.txt"));
                File.Delete(Path.Combine(folder, "Achievements.txt"));
                Directory.Delete(folder);
            }
        }

        [UnityTest]
        public IEnumerator AdminWindValidatesAndRestoresEachDistrict()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            const string tab = "FFOne.Admin.Tab";
            int? savedTab = PlayerPrefs.HasKey(tab) ? PlayerPrefs.GetInt(tab) : null;
            string directory = Directory.CreateDirectory(Path.Combine(Application.temporaryCachePath, Path.GetRandomFileName())).FullName;
            try
            {
                foreach (string locale in new[] { "ru", "en" })
                {
                    PlayerPrefs.SetInt(tab, 2);
                    settings.scale = locale == "ru" ? 1.5f : 1;
                    using var client = new FusionClient();
                    ui = new GameplayUiController(panel.Root, GameplayUiValidationData.Session(), locale, null, null);
                    ui.AdminOutputDirectory = Path.Combine(directory, locale);
                    ui.ConfigureSocial(client, default, null, null);
                    ui.ConfigureChatCommands(30, null);
                    Assert.True(ui.Windows.Open(GameplayWindow.Admin));
                    yield return null; yield return null;
                    var root = ui.Windows.View;
                    var open = FFView.RequireClass<Button>(root, "ff-admin-wind");
                    var popup = FFView.RequireClass<VisualElement>(root, "ff-wind-editor");
                    T Find<T>(string role) where T : VisualElement => FFView.RequireClass<T>(popup, "ff-wind-" + role);
                    void Preview(string step) => SavePreview("admin-wind-" + locale + "-" + step);
                    Assert.AreSame(open, open.panel.Pick(open.worldBound.center));
                    Assert.That(open.text, Does.Not.Contain("ui.wind"));
                    Preview("menu");
                    Submit(open);
                    yield return null; yield return null;
                    var search = Find<TextField>("search");
                    var list = Find<ListView>("list");
                    var save = Find<Button>("save");
                    var total = Find<Label>("total");
                    var fields = popup.Query<TextField>(className: "ff-wind-percent").ToList();
                    Assert.AreEqual(11, fields.Count);
                    Assert.AreEqual(CharacterLocations.Districts.Count() + WorldTravelCatalog.Load().InfectedZones.Count, list.itemsSource.Count);
                    Assert.AreEqual("100 / 100 %", total.text);
                    Assert.False(open.enabledInHierarchy);
                    Assert.AreSame(save, save.panel.Pick(save.worldBound.center));
                    Preview("open");
                    search.value = "no such district";
                    Assert.False(save.enabledInHierarchy);
                    yield return null; yield return null;
                    Preview("empty");
                    search.value = "Candy Cove";
                    Assert.AreEqual(2, list.itemsSource.Count);
                    list.selectedIndex = 0;
                    var place = (CharacterLocations.Location)list.selectedItem;
                    string path = WindDistribution.FilePath(ui.AdminOutputDirectory, place);
                    fields[0].value = "101";
                    Assert.False(save.enabledInHierarchy);
                    yield return null; yield return null;
                    Preview("invalid");
                    fields[0].value = locale == "ru" ? "5,5" : "5.5";
                    Assert.False(save.enabledInHierarchy);
                    Assert.AreEqual("90.5 / 100 %", total.text.Replace(',', '.'));
                    yield return null; yield return null;
                    Preview("subtotal");
                    fields[10].value = "9.5";
                    Assert.True(save.enabledInHierarchy);
                    Assert.False(File.Exists(path));
                    list.selectedIndex = 1;
                    Assert.AreEqual("0", fields[10].value);
                    list.selectedIndex = 0;
                    Assert.AreEqual("9.5", fields[10].value);
                    Submit(save);
                    yield return null; yield return null;
                    Assert.True(File.Exists(path));
                    Assert.AreEqual(9.5m, WindDistribution.Load(path, out var error)[10]);
                    Assert.IsNull(error);
                    Preview("saved");
                    Submit(Find<Button>("defaults"));
                    Assert.AreEqual("0", fields[10].value);
                    yield return null; yield return null;
                    Preview("reset");
                    Assert.True(ui.CloseWindow());
                    Assert.AreSame(root, ui.Windows.View);
                    Assert.True(open.enabledInHierarchy);
                    Submit(open);
                    search.value = "Candy Cove";
                    list.selectedIndex = 0;
                    yield return null; yield return null;
                    Assert.AreEqual("9.5", fields[10].value.Replace(',', '.'));
                    Preview("reopened");
                    fields[10].value = "10";
                    Assert.False(save.enabledInHierarchy);
                    Assert.AreEqual("100.5 / 100 %", total.text.Replace(',', '.'));
                    Submit(Find<Button>("defaults"));
                    Submit(save);
                    Assert.Zero(WindDistribution.Load(path, out error)[10]);
                    Assert.IsNull(error);
                    search.value = locale == "ru" ? "Заражённая зона" : "Infected zone";
                    Assert.AreEqual(WorldTravelCatalog.Load().InfectedZones.Count, list.itemsSource.Count);
                    yield return null; yield return null;
                    Preview("infected");
                    search.value = "Mandark's House";
                    Assert.AreEqual(2, list.itemsSource.Count);
                    list.selectedIndex = 0;
                    var infected = (CharacterLocations.Location)list.selectedItem;
                    fields[0].value = "5";
                    fields[10].value = "10";
                    Submit(save);
                    string infectedPath = WindDistribution.FilePath(ui.AdminOutputDirectory, infected);
                    Assert.AreEqual(10m, WindDistribution.Load(infectedPath, out error)[10]);
                    Assert.IsNull(error);
                    list.selectedIndex = 1;
                    Assert.AreEqual("0", fields[10].value);
                    list.selectedIndex = 0;
                    Assert.AreEqual("10", fields[10].value);
                    yield return null; yield return null;
                    Preview("infected-saved");
                    Submit(Find<Button>("close"));
                    Assert.True(popup.ClassListContains("ff-admin-hidden"));
                    Assert.True(ui.CloseWindow());
                    File.WriteAllText(path, "[100, 100]");
                    Assert.AreSame(WindDistribution.Default, WindDistribution.Load(path, out error));
                    Assert.NotNull(error);
                    ui.Dispose();
                    ui = null;
                }
            }
            finally
            {
                ui?.Dispose();
                ui = null;
                if (savedTab.HasValue) PlayerPrefs.SetInt(tab, savedTab.Value);
                else PlayerPrefs.DeleteKey(tab);
                PlayerPrefs.Save();
                Directory.Delete(directory, true);
            }
        }

        [UnityTest]
        public IEnumerator AdminMotionPreviewsVehiclesAndSlopes()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            const string profiles = "FFOne.Admin.MotionProfiles.1";
            string savedProfiles = PlayerPrefs.HasKey(profiles) ? PlayerPrefs.GetString(profiles) : null;
            const string tab = "FFOne.Admin.Tab";
            string folder = Directory.CreateDirectory(Path.Combine(Application.temporaryCachePath, Path.GetRandomFileName())).FullName;
            string file = Path.Combine(folder, "VehicleSettings.txt");
            int? savedTab = PlayerPrefs.HasKey(tab) ? PlayerPrefs.GetInt(tab) : null;
            try
            {
                foreach (string locale in new[] { "ru", "en" })
                {
                    PlayerPrefs.DeleteKey(profiles);
                    PlayerPrefs.SetInt(tab, 2);
                    settings.scale = locale == "ru" ? 1.5f : 1;
                    using var client = new FusionClient();
                    ui = new GameplayUiController(panel.Root, GameplayUiValidationData.Session(), locale, null, null);
                    ui.AdminOutputDirectory = folder;
                    ui.ConfigureSocial(client, default, null, null);
                    ui.ConfigureChatCommands(30, null);
                    Assert.True(ui.Windows.Open(GameplayWindow.Admin));
                    yield return null; yield return null;
                    Submit(FFView.RequireClass<Button>(ui.Windows.View, "ff-admin-motion"));
                    yield return null; yield return null;
                    T Find<T>(string role) where T : VisualElement => FFView.RequireClass<T>(ui.Windows.View, "ff-motion-" + role);
                    void Preview(string step) => SavePreview("admin-motion-" + locale + "-" + step);
                    var select = Find<DropdownField>("select");
                    var source = Find<DropdownField>("source");
                    var rows = Find<ScrollView>("rows");
                    var all = rows.Query<VisualElement>(className: "ff-motion-row").ToList();
                    TextField Number(int row) => FFView.RequireClass<TextField>(all[row], "ff-motion-number");
                    Assert.AreEqual(27, all.Count);
                    var airActivation = FFView.RequireClass<Toggle>(all[26], "ff-motion-check");
                    Assert.True(airActivation.value);
                    airActivation.value = false;
                    Assert.False(airActivation.value);
                    airActivation.value = true;
                    Assert.AreEqual(GameplayUiCatalog.Load().VehicleIds.Count(), select.choices.Count);
                    CollectionAssert.AreEqual(select.choices, source.choices);
                    Assert.That(select.choices.Count, Is.GreaterThan(1));
                    Assert.That(Find<VisualElement>("graph").contentRect.height, Is.GreaterThan(50));
                    var save = Find<Button>("save");
                    Assert.AreSame(save, save.panel.Pick(save.worldBound.center));
                    select.index = 0;
                    yield return null; yield return null;
                    Preview("vehicles");
                    var type = Find<DropdownField>("type");
                    var vehicleClass = Find<DropdownField>("class");
                    CollectionAssert.AreEqual(locale == "ru" ? new[] { "Обычный", "Гоночный", "Внедорожный", "Дорожный", "Турбо" }
                        : new[] { "Normal", "Racing", "Off-road", "Road", "Turbo" }, vehicleClass.choices);
                    Assert.AreEqual(0, vehicleClass.index);
                    vehicleClass.index = 3;
                    Submit(FFView.RequireClass<Button>(all[1], "ff-motion-reset"));
                    Assert.AreEqual(0, vehicleClass.index);
                    vehicleClass.index = 4;
                    CollectionAssert.AreEqual(locale == "ru" ? new[] { "Доска", "Скутер", "Планер", "Машина" }
                        : new[] { "Board", "Scooter", "Glider", "Car" }, type.choices);
                    for (int ordinal = 0; ordinal < all.Count; ordinal++)
                        StringAssert.StartsWith((ordinal + 1) + ". ", FFView.RequireClass<Label>(all[ordinal], "ff-motion-label").text);
                    int defaultType = type.index;
                    type.index = (type.index + 1) % 4;
                    Submit(FFView.RequireClass<Button>(all[0], "ff-motion-reset"));
                    Assert.AreEqual(defaultType, type.index);
                    type.Focus();
                    using (var submit = NavigationSubmitEvent.GetPooled())
                    {
                        submit.target = type;
                        type.SendEvent(submit);
                    }
                    yield return null; yield return null;
                    var popup = FFView.RequireClass<VisualElement>(type.panel.visualTree, GenericDropdownMenu.containerOuterUssClassName);
                    var options = popup.Query<VisualElement>(className: GenericDropdownMenu.itemUssClassName).ToList();
                    Assert.AreEqual(4, options.Count);
                    Preview("types");
                    Press(type.panel.Pick(options[3].worldBound.center));
                    yield return null; yield return null;
                    Assert.IsNull(popup.panel);
                    Assert.AreEqual(3, type.index);
                    Number(4).value = "240";
                    Number(13).value = "101";
                    Assert.False(save.enabledSelf);
                    Number(13).value = "25";
                    Assert.True(save.enabledSelf);
                    var tooltip = Find<Label>("tooltip");
                    var speed = Number(2);
                    using (var hover = PointerMoveEvent.GetPooled(new Event
                        { type = EventType.MouseMove, mousePosition = speed.worldBound.center }))
                    {
                        hover.target = speed;
                        speed.SendEvent(hover);
                    }
                    yield return null; yield return null;
                    const string help = "ui.motion.help_top_speed";
                    Assert.That(tooltip.text, Is.EqualTo(LocalizationCatalog.Lookup(help, locale)).And.Not.EqualTo(help));
                    Assert.That(tooltip.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
                    Assert.That(tooltip.parent.worldBound.Contains(tooltip.worldBound.center), Is.True);
                    Assert.AreNotSame(tooltip, tooltip.panel.Pick(tooltip.worldBound.center));
                    Preview("hover");
                    using (var leave = PointerLeaveEvent.GetPooled())
                    {
                        leave.target = speed.parent;
                        speed.parent.SendEvent(leave);
                    }
                    yield return null;
                    Assert.That(tooltip.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
                    Number(2).value = "500";
                    Assert.IsFalse(Number(8).enabledSelf);
                    string partial = locale == "ru" ? "700,5" : "700.5";
                    Number(2).value = partial;
                    StringAssert.Contains(partial, Find<Label>("summary").text);
                    StringAssert.Contains(partial, FFView.RequireClass<Label>(all[8], "ff-motion-label").text);
                    Number(2).value = "700";
                    Assert.IsTrue(Number(8).enabledSelf);
                    Assert.IsFalse(Number(9).enabledSelf);
                    Assert.IsFalse(Number(11).enabledSelf);
                    Number(7).value = "400";
                    Number(8).value = "200";
                    yield return null; yield return null;
                    Preview("limited");
                    Number(2).value = "1000";
                    Assert.IsFalse(Number(9).enabledSelf);
                    Number(2).value = "1500";
                    Assert.IsTrue(Number(9).enabledSelf);
                    Assert.IsFalse(Number(10).enabledSelf);
                    Assert.IsFalse(Number(11).enabledSelf);
                    Number(2).value = "1900";
                    Number(11).value = "0";
                    Assert.False(save.enabledSelf);
                    Assert.False(select.enabledSelf);
                    Assert.False(Find<Button>("walking").enabledSelf);
                    Number(10).value = "250";
                    Assert.True(select.enabledSelf);
                    Assert.True(save.enabledSelf);
                    Assert.AreEqual("1.6", Number(11).value.Replace(',', '.'));
                    Number(10).value = "0";
                    Assert.False(save.enabledSelf);
                    Submit(FFView.RequireClass<Button>(all[11], "ff-motion-reset"));
                    Assert.True(save.enabledSelf);
                    Assert.AreEqual("-1", Number(10).value);
                    Assert.AreEqual("-1", Number(11).value);
                    Number(11).value = locale == "ru" ? "2,0" : "2.0";
                    Assert.AreEqual("200.0", Number(10).value.Replace(',', '.'));
                    yield return null; yield return null;
                    Preview("graph");
                    rows.ScrollTo(all[21]);
                    var air = FFView.RequireClass<Toggle>(all[15], "ff-motion-check");
                    Assert.True(air.value);
                    air.value = false;
                    Submit(FFView.RequireClass<Button>(all[15], "ff-motion-reset"));
                    Assert.True(air.value);
                    air.value = false;
                    Number(14).value = "-120";
                    Number(20).value = "101";
                    Assert.False(save.enabledSelf);
                    Assert.False(Find<Button>("export").enabledSelf);
                    yield return null; yield return null;
                    Preview("invalid");
                    Submit(FFView.RequireClass<Button>(all[20], "ff-motion-reset"));
                    Assert.AreEqual("-1", Number(20).value);
                    Assert.True(save.enabledSelf);
                    Number(20).value = "45";
                    yield return null; yield return null;
                    Preview("steering");
                    rows.ScrollTo(all[23]);
                    var reaction = Find<DropdownField>("reaction");
                    Assert.AreEqual(4, reaction.choices.Count);
                    Assert.AreEqual(0, reaction.index);
                    Assert.False(Number(23).enabledSelf);
                    Number(24).value = locale == "ru" ? "2,5" : "2.5";
                    Number(25).value = "120";
                    Assert.False(save.enabledSelf);
                    Number(25).value = "70";
                    Assert.True(save.enabledSelf);
                    yield return null; yield return null;
                    Preview("collision-stop");
                    reaction.index = 1;
                    Assert.False(Number(23).enabledSelf);
                    yield return null; yield return null;
                    Preview("collision-dismount");
                    reaction.index = 2;
                    Assert.True(Number(23).enabledSelf);
                    yield return null; yield return null;
                    Preview("collision-reflect");
                    Number(23).value = "101";
                    Assert.False(save.enabledSelf);
                    yield return null; yield return null;
                    Preview("collision-invalid");
                    Submit(FFView.RequireClass<Button>(all[23], "ff-motion-reset"));
                    Assert.AreEqual("0.0", Number(23).value.Replace(',', '.'));
                    Assert.True(save.enabledSelf);
                    Number(23).value = "25";
                    Submit(FFView.RequireClass<Button>(all[22], "ff-motion-reset"));
                    Assert.AreEqual(0, reaction.index);
                    Assert.False(Number(23).enabledSelf);
                    reaction.index = 3;
                    Assert.True(Number(23).enabledSelf);
                    Assert.AreEqual(locale == "ru" ? "Отражение с поворотом" : "Bounce and turn", reaction.value);
                    yield return null; yield return null;
                    Preview("collision");
                    rows.scrollOffset = Vector2.zero;
                    select.index = 1;
                    Assert.AreEqual(0, reaction.index);
                    source.index = 0;
                    Submit(Find<Button>("copy"));
                    Assert.AreEqual(3, type.index);
                    Assert.AreEqual("240.0", Number(4).value.Replace(',', '.'));
                    Assert.AreEqual("25.0", Number(13).value.Replace(',', '.'));
                    Assert.AreEqual(3, reaction.index);
                    Assert.AreEqual("25.0", Number(23).value.Replace(',', '.'));
                    Assert.AreEqual(4, vehicleClass.index);
                    Assert.AreEqual("2.5", Number(24).value.Replace(',', '.'));
                    Assert.AreEqual("70.0", Number(25).value.Replace(',', '.'));
                    rows.ScrollTo(all[26]);
                    yield return null; yield return null;
                    SavePreview("admin-air-activation-" + locale);
                    Assert.AreEqual("1900.0", Number(2).value.Replace(',', '.'));
                    Assert.AreEqual("45.0", Number(20).value.Replace(',', '.'));
                    Assert.AreEqual("-120.0", Number(14).value.Replace(',', '.'));
                    Assert.False(air.value);
                    yield return null; yield return null;
                    Preview("copy");
                    Submit(Find<Button>("walking"));
                    all = rows.Query<VisualElement>(className: "ff-motion-row").ToList();
                    Assert.AreEqual(4, all.Count);
                    Number(0).value = "40";
                    Number(1).value = "12";
                    Number(2).value = "20";
                    Number(3).value = "8";
                    yield return null; yield return null;
                    Preview("walking");
                    Submit(Find<Button>("vehicles"));
                    yield return null; yield return null;
                    all = rows.Query<VisualElement>(className: "ff-motion-row").ToList();
                    Assert.That(Number(2).value.Replace(',', '.'), Is.EqualTo("1900.0"));
                    Submit(Find<Button>("export"));
                    Assert.True(File.Exists(file));
                    string exported = File.ReadAllText(file);
                    Number(2).value = "333";
                    File.WriteAllText(file, "{'1':{'Drift':101}}");
                    LogAssert.Expect(LogType.Warning, "Motion settings: Drift");
                    Submit(Find<Button>("import"));
                    Assert.AreEqual("333", Number(2).value);
                    File.WriteAllText(file, exported);
                    Submit(Find<Button>("import"));
                    Assert.AreEqual("1900.0", Number(2).value.Replace(',', '.'));
                    Assert.False(PlayerPrefs.HasKey(profiles));
                    Submit(save);
                    Assert.AreEqual(File.ReadAllText(file), MotionProfiles.Load().Serialize());
                    Assert.AreEqual(12, MotionProfiles.Load().For(0).Get(MotionField.WalkUphillAngle));
                    Assert.True(ui.CloseWindow());
                    Assert.True(ui.Windows.Open(GameplayWindow.Admin));
                    yield return null; yield return null;
                    Assert.True(FFView.RequireClass<Button>(ui.Windows.View, "ff-admin-motion").ClassListContains("ff-admin-current"));
                    Preview("reopened");
                    ui.Dispose();
                    ui = null;
                }
            }
            finally
            {
                ui?.Dispose();
                ui = null;
                if (savedTab.HasValue) PlayerPrefs.SetInt(tab, savedTab.Value);
                else PlayerPrefs.DeleteKey(tab);
                if (savedProfiles == null) PlayerPrefs.DeleteKey(profiles); else PlayerPrefs.SetString(profiles, savedProfiles);
                PlayerPrefs.Save();
                File.Delete(file);
                Directory.Delete(folder);
            }
        }

        [UnityTest]
        public IEnumerator AdminEditorTabsPersistAndPreviewWorldAndQuestEdits()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            yield return ExerciseAdminEditors();
        }

        IEnumerator ExerciseAdminEditors()
        {
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            const string prefix = "FFOne.Admin.";
            var numeric = new[] { "Tab", "Npcs.Type", "Quest.Tab", "Quest.Part", "Quest.Current", "Quest.Mission", "Quest.Task" }
                .Select(s => prefix + s).ToDictionary(key => key, key => PlayerPrefs.HasKey(key) ? PlayerPrefs.GetInt(key) : (int?)null);
            var searches = new[] { "Npcs.Search", "Nearby.Search", "Quest.Search" }.Select(s => prefix + s)
                .ToDictionary(key => key, key => PlayerPrefs.HasKey(key) ? PlayerPrefs.GetString(key) : null);
            try
            {
                foreach (string locale in new[] { "ru", "en" })
                {
                    foreach (var key in numeric.Keys.Concat(searches.Keys)) PlayerPrefs.DeleteKey(key);
                    PlayerPrefs.SetInt(prefix + "Tab", 2);
                    var session = GameplayUiValidationData.Session();
                    using var client = new FusionClient();
                    ui = new GameplayUiController(panel.Root, session, locale, null, null);
                    ui.ConfigureSocial(client, default, null, null);
                    ui.ConfigureChatCommands(30, null);
                    string lastAction = "";
                    ui.SendEditorCommand = bytes =>
                    {
                        var request = Newtonsoft.Json.Linq.JObject.Parse(System.Text.Encoding.UTF8.GetString(bytes));
                        lastAction = (string)request["action"];
                        var rows = lastAction switch
                        {
                            "catalog" => new[] { new { ty = 253, kind = 2, group = -2 }, new { ty = 60, kind = 1, group = -1 },
                                new { ty = 141, kind = 1, group = -1 } } as object,
                            "routes" => new[] { new { key = "npc:0", name = "#0", count = 3, x = 390034, y = 371673, z = -5956 } },
                            "renameRoute" => new[] { new { key = "npc:0" } },
                            "nearby" => new[]
                            {
                                new { key = "npc", ty = 701, kind = 0, x = 390034, y = 371673, z = -5956, angle = 72 },
                                new { key = "egg", ty = 60, kind = 1, x = 390100, y = 371750, z = -5956, angle = 0 },
                                new { key = "mob", ty = 253, kind = 2, x = 390200, y = 371750, z = -5956, angle = 180 }
                            },
                            _ => System.Array.Empty<object>()
                        };
                        void Reply(uint type, object data) => ui.ReceiveChatGameplay(new ProtocolFrame(type,
                            System.Text.Encoding.UTF8.GetBytes(Newtonsoft.Json.JsonConvert.SerializeObject(data))));
                        if (lastAction == "mission") Reply(ProtocolAdministration.MissionEdit, request["edit"]);
                        if (lastAction == "dialogue") Reply(ProtocolAdministration.NpcDialogueEdit, request["dialogue"]);
                        if (lastAction == "renameRoute")
                        {
                            Assert.AreEqual("npc:0", (string)request["route"]["key"]);
                            Assert.AreEqual("Park", (string)request["route"]["name"]);
                        }
                        Reply(ProtocolAdministration.EditReply, new { id = (int)request["id"], rows, more = false });
                        return System.Threading.Tasks.Task.CompletedTask;
                    };
                    Assert.True(ui.Windows.Open(GameplayWindow.Admin));
                    yield return null; yield return null;
                    T Control<T>(VisualElement root, string role) where T : VisualElement =>
                        FFView.RequireClass<T>(root, "ff-admin-" + role);
                    Button Tab(string role) => Control<Button>(ui.Windows.View, role);
                    Assert.True(Tab("character").ClassListContains("ff-admin-current"));
                    Assert.That(Control<VisualElement>(ui.Windows.View, "stat-batteryW").worldBound.height, Is.GreaterThan(0));
                    var level = Control<TextField>(Control<VisualElement>(ui.Windows.View, "stat-level"), "stat-value");
                    var levelInput = (PadQuantity)level.userData;
                    levelInput.Tick(1, 0);
                    Assert.AreEqual("2", level.value);
                    levelInput.Tick(-1, .1f);
                    Assert.AreEqual("1", level.value);
                    var invisible = Control<VisualElement>(ui.Windows.View, "stat-invisible");
                    var toggle = Control<Button>(invisible, "stat-apply");
                    Assert.That(Control<Label>(invisible, "stat-name").text,
                        Is.EqualTo(locale == "ru" ? "Невидимость для Мобов" : "Invisible to mobs"));
                    Assert.That(toggle.text, Is.EqualTo(locale == "ru" ? "ВКЛЮЧИТЬ" : "ENABLE"));
                    Assert.That(toggle.panel.Pick(toggle.worldBound.center), Is.SameAs(toggle));
                    var stats = Control<VisualElement>(ui.Windows.View, "stats");
                    Assert.AreEqual(locale == "ru" ? "Без коллизии" : "No collision",
                        Control<Label>(Control<VisualElement>(stats, "stat-noclip"), "stat-name").text);
                    Assert.That(Control<VisualElement>(stats, "stat-batteryN").worldBound.yMax,
                        Is.LessThanOrEqualTo(stats.worldBound.yMax + 1));
                    SavePreview("admin-character-" + locale);
                    void ConfirmInvisibility(bool on) => session.ApplyFrame(new ProtocolFrame(ProtocolWorld.SpecialStateSuccess,
                        ProtocolTravel.Words(session.Snapshot.PlayerId, 2 | ((on ? 18 : 16) << 8))));
                    ConfirmInvisibility(true);
                    yield return null; yield return null;
                    Assert.True(toggle.ClassListContains("ff-admin-current"));
                    Assert.That(toggle.text, Is.EqualTo(locale == "ru" ? "ВЫКЛЮЧИТЬ" : "DISABLE"));
                    SavePreview("admin-invisible-to-mobs-" + locale);
                    ConfirmInvisibility(false);
                    Assert.False(toggle.ClassListContains("ff-admin-current"));
                    Submit(Tab("routes"));
                    yield return null; yield return null;
                    Assert.AreEqual("routes", lastAction);
                    var routes = Control<VisualElement>(ui.Windows.View, "route-panel");
                    var rename = FFView.RequireClass<Button>(routes, "ff-route-rename");
                    Assert.That(rename.panel.Pick(rename.worldBound.center), Is.SameAs(rename));
                    SavePreview("admin-routes-" + locale);
                    Submit(rename);
                    yield return null;
                    FFView.RequireClass<TextField>(routes, "ff-route-name").value = "Park";
                    Submit(FFView.RequireClass<Button>(routes, "ff-route-save"));
                    yield return null; yield return null; yield return null;
                    Assert.AreEqual("routes", lastAction);
                    Submit(Tab("npcs"));
                    yield return null; yield return null;
                    Assert.AreEqual("catalog", lastAction);
                    Submit(Tab("dialogues"));
                    yield return null; yield return null;
                    var popup = FFView.RequireClass<VisualElement>(ui.Windows.View, "ff-dialogue-editor");
                    var dialogueRows = FFView.RequireClass<ListView>(popup, "ff-dialogue-list");
                    Assert.That(dialogueRows.itemsSource.Count, Is.GreaterThan(1));
                    var entry = (GameplayUiController.AdminNpcEntry)dialogueRows.itemsSource[0];
                    var dialogueRow = dialogueRows.GetRootElementForIndex(0);
                    Assert.NotNull(dialogueRow);
                    var en = FFView.RequireClass<TextField>(dialogueRow, "ff-dialogue-en");
                    var ru = FFView.RequireClass<TextField>(dialogueRow, "ff-dialogue-ru");
                    Assert.AreEqual("What do you think you are doing?", en.value);
                    Assert.AreEqual("Ты чего это делаешь?", ru.value);
                    en.value = " ";
                    ru.value = "Слезай!";
                    Submit(FFView.RequireClass<Button>(dialogueRow, "ff-dialogue-flight"));
                    Submit(FFView.RequireClass<Button>(dialogueRow, "ff-dialogue-save"));
                    yield return null; yield return null;
                    Assert.AreEqual("dialogue", lastAction);
                    Assert.IsTrue(entry.Definition.AllowsConversation(true, false));
                    Assert.AreEqual("Слезай!", entry.Definition.HeadReply("ru"));
                    Assert.AreEqual(" ", entry.Definition.HeadReply("en"));
                    SavePreview("admin-dialogues-" + locale);
                    Submit(FFView.RequireClass<Button>(popup, "ff-dialogue-close"));
                    var catalog = Control<VisualElement>(ui.Windows.View, "catalog");
                    Control<TextField>(catalog, "search").value = "253";
                    Submit(Control<Button>(catalog, "next"));
                    Submit(Control<Button>(catalog, "next"));
                    yield return null; yield return null;
                    var entries = Control<ListView>(catalog, "list");
                    Assert.AreEqual(2, entries.itemsSource.Count);
                    entries.selectedIndex = 1;
                    yield return null; yield return null;
                    var amount = Control<TextField>(catalog, "amount");
                    ((PadQuantity)amount.userData).Tick(1, 0);
                    Assert.AreEqual("2", amount.value);
                    yield return null;
                    SavePreview("admin-trio-" + locale);
                    Assert.True(ui.CloseWindow());
                    Assert.True(ui.Windows.Open(GameplayWindow.Admin));
                    yield return null; yield return null;
                    Assert.True(Tab("npcs").ClassListContains("ff-admin-current"));
                    catalog = Control<VisualElement>(ui.Windows.View, "catalog");
                    Assert.AreEqual("253", Control<TextField>(catalog, "search").value);
                    Assert.AreEqual(1, PlayerPrefs.GetInt(prefix + "Npcs.Type"));
                    Control<TextField>(catalog, "search").value = "";
                    Submit(Control<Button>(catalog, "next"));
                    yield return null; yield return null;
                    SavePreview("admin-eggs-" + locale);
                    Control<TextField>(catalog, "search").value = locale == "ru" ? "белое Коко" : "white Coco";
                    yield return null; yield return null;
                    var whiteEntries = Control<ListView>(catalog, "list").itemsSource;
                    Assert.AreEqual(1, whiteEntries.Count);
                    var white = (GameplayUiController.AdminNpcEntry)whiteEntries[0];
                    Assert.AreEqual((1, 141), (white.Kind, white.Type));
                    Assert.AreEqual(locale == "ru" ? "Белое яйцо Коко" : "White Coco's Egg", white.Name);
                    SavePreview("admin-white-coco-" + locale);
                    Submit(Tab("nearby"));
                    yield return null; yield return null;
                    var nearby = Control<VisualElement>(ui.Windows.View, "near-panel");
                    Assert.AreEqual(3, Control<ListView>(nearby, "records").itemsSource.Count);
                    SavePreview("admin-nearby-" + locale);
                    Submit(Control<Button>(nearby, "remove"));
                    yield return null; yield return null;
                    Assert.AreEqual("nearby", lastAction);
                    Assert.AreEqual(DisplayStyle.Flex, Control<VisualElement>(nearby, "confirm").resolvedStyle.display);
                    SavePreview("admin-confirm-" + locale);
                    Submit(Control<Button>(nearby, "cancel-delete"));
                    Assert.AreEqual("nearby", lastAction);
                    Submit(Tab("quests"));
                    var quests = Control<VisualElement>(ui.Windows.View, "quest-panel");
                    Submit(Control<Button>(quests, "scope"));
                    yield return null; yield return null;
                    Assert.That(Control<ListView>(quests, "records").itemsSource.Count, Is.GreaterThan(0));
                    SavePreview("admin-quests-" + locale);
                    foreach (string section in new[] { "journal", "dialog", "objective", "target" })
                    {
                        Submit(Control<Button>(quests, "quest-" + section));
                        yield return null; yield return null;
                        SavePreview("admin-" + section + "-" + locale);
                    }
                    Submit(Control<Button>(quests, "quest-title"));
                    Control<TextField>(quests, "edit-en").value = "Test quest";
                    Control<TextField>(quests, "edit-ru").value = "Проверка задания";
                    Submit(Control<Button>(quests, "save"));
                    yield return null; yield return null;
                    Assert.AreEqual("mission", lastAction);
                    int task = PlayerPrefs.GetInt(prefix + "Quest.Task");
                    Assert.AreEqual("Проверка задания", GameplayUiCatalog.Load().Mission(task, "ru").Title);
                    SavePreview("admin-quest-saved-" + locale);
                    ui.Dispose();
                    Assert.IsNull(entry.Definition.Dialogue);
                    ui = null;
                    Assert.AreNotEqual("Проверка задания", GameplayUiCatalog.Load().Mission(task, "ru").Title);
                }
            }
            finally
            {
                ui?.Dispose();
                ui = null;
                foreach (var pair in numeric)
                    if (pair.Value.HasValue) PlayerPrefs.SetInt(pair.Key, pair.Value.Value);
                    else PlayerPrefs.DeleteKey(pair.Key);
                foreach (var pair in searches)
                    if (pair.Value != null) PlayerPrefs.SetString(pair.Key, pair.Value);
                    else PlayerPrefs.DeleteKey(pair.Key);
                PlayerPrefs.Save();
            }
        }

        [UnityTest]
        public IEnumerator GamepadCrocPlacesStyleWithSouthAndStatsWithWest()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            using var client = new FusionClient();
            var entry = GameplayUiValidationData.Entry();
            System.Buffer.BlockCopy(entry.RawLoadData, 244, entry.RawLoadData, 256, 12);
            var session = GameplayUiValidationData.Session();
            session.SetWorld(entry);
            ui = new GameplayUiController(panel.Root, session, "ru", null, null);
            ui.ConfigureTravel(client, default, entry);
            ui.OpenCroc();
            var view = ui.Windows.View;
            var first = FFView.Require<Button>(view, "inventory-slot-0");
            first.AddToClassList("ff-pad-default");
            yield return null; yield return null;
            using var navigation = new GamepadNavigation(panel.Root, ui);
            yield return navigation.Press(new GamepadState(GamepadButton.South));
            Assert.IsNotNull(view.Q<Image>("looks-selected-icon").image);
            Assert.IsNull(view.Q<Image>("stats-selected-icon").image);
            yield return navigation.Press(new GamepadState(GamepadButton.DpadRight));
            yield return navigation.Press(new GamepadState(GamepadButton.West));
            Assert.IsNotNull(view.Q<Image>("stats-selected-icon").image);
            Assert.IsTrue(view.Q<Button>("croc-combine").enabledSelf);
            SavePreview("croc-gamepad-ru");
        }

        [UnityTest]
        public IEnumerator RevivalRequestSurvivesReopeningThePrompt()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            yield return ExerciseReopenedRevival();
        }

        IEnumerator ExerciseReopenedRevival()
        {
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            // The dialog inherits its text color from the viewport created by FrontendController.
            panel.Root.AddToClassList("frontend-root");
            panel.Root.styleSheets.Add(ContentAssets.Load<StyleSheet>("ui/styles/Frontend"));
            var session = GameplayUiValidationData.Session();
            session.SetTutorialHealth(0, 1000);
            ui = new GameplayUiController(panel.Root, session, "ru", null, null);
            var host = UiLayers.For(panel.Root).Host(UiLayer.Dialog);
            var choices = new System.Collections.Generic.List<RevivalChoice>();
            var actions = new RevivalActions((choice, _) =>
            {
                choices.Add(choice);
                return System.Threading.Tasks.Task.CompletedTask;
            });
            actions.Observe(session.Snapshot.WithCondition(1 << 4));
            actions.Advance(true, 5, Time.unscaledTimeAsDouble);
            int errors = 0;
            using (var first = new GameplayResurrection(host, "ru", actions, _ => errors++, null))
            {
                first.Refresh(false);
                yield return null;
                yield return null;
                Assert.AreEqual(55, first.SecondsRemaining);
                SavePreview("revival-ready-ru");
                Submit(FFView.RequireClass<Button>(first.View, "ff-resurrection-alternative"));
                CollectionAssert.AreEqual(new[] { RevivalChoice.Phoenix }, choices);
            }

            ui.SetLanguage("en");
            using var reopened = new GameplayResurrection(host, "en", actions, _ => errors++, null);
            actions.Advance(true, 2, Time.unscaledTimeAsDouble);
            reopened.Refresh(false);
            yield return null;
            yield return null;
            var go = FFView.RequireClass<Button>(reopened.View, "ff-resurrection-go");
            Assert.False(go.enabledInHierarchy);
            Assert.AreEqual(53, reopened.SecondsRemaining);
            SavePreview("revival-pending-en");
            actions.Advance(true, 10, Time.unscaledTimeAsDouble + 11);
            reopened.Refresh(false);
            Assert.AreEqual(1, errors, "The disposed view must not receive timeouts.");
            Assert.True(go.enabledInHierarchy);
            Submit(go);
            CollectionAssert.AreEqual(new[] { RevivalChoice.Phoenix, RevivalChoice.Nearest }, choices);
        }

        [UnityTest]
        public IEnumerator InventoryGamepadXEquipsWithoutOpeningDetails()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            yield return ExerciseInventoryRightClick();
        }

        IEnumerator ExerciseInventoryRightClick()
        {
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var session = GameplayUiValidationData.Session();
            ui = new GameplayUiController(panel.Root, session, "ru", null, null);
            var moves = new System.Collections.Generic.List<(ItemContainer, int, ItemContainer, int)>();
            session.Inventory.SetItemMover((from, slot, to, destination) => {
                moves.Add((from, slot, to, destination));
                return System.Threading.Tasks.Task.CompletedTask;
            });
            Assert.True(ui.Windows.Open(GameplayWindow.Inventory));
            var shirt = FFView.Require<Button>(ui.Windows.View, "inventory-slot-0");
            shirt.AddToClassList("ff-pad-default");
            yield return null; yield return null;
            using var navigation = new GamepadNavigation(panel.Root, ui);
            yield return navigation.Press(new GamepadState(GamepadButton.West));
            CollectionAssert.AreEqual(new[] { (ItemContainer.Inventory, 0, ItemContainer.Equipment, 1) }, moves);
            Assert.IsNull(ui.ActiveInventoryDetail);
            AssertPadFocus(panel.Root.Q("gamepad-focus-frame"), shirt);
            SavePreview("gamepad-inventory-x");
        }

        [UnityTest]
        public IEnumerator InventoryGamepadYMovesBetweenBagAndBank()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            yield return ExerciseInventoryPadMove();
        }

        IEnumerator ExerciseInventoryPadMove()
        {
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var session = GameplayUiValidationData.Session();
            ui = new GameplayUiController(panel.Root, session, "ru", null, null);
            var moves = new System.Collections.Generic.List<(ItemContainer, int, ItemContainer, int)>();
            session.Inventory.SetItemMover((from, slot, to, destination) =>
            {
                moves.Add((from, slot, to, destination));
                return System.Threading.Tasks.Task.CompletedTask;
            });
            Assert.True(ui.Windows.Open(GameplayWindow.Inventory));
            var first = FFView.Require<Button>(ui.Windows.View, "inventory-slot-0");
            var second = FFView.Require<Button>(ui.Windows.View, "inventory-slot-1");
            first.AddToClassList("ff-pad-default");
            yield return null; yield return null;
            using var navigation = new GamepadNavigation(panel.Root, ui);
            var select = new GamepadState(GamepadButton.North);
            yield return navigation.Press(select);
            var frame = FFView.RequireClass<VisualElement>(first, "inventory-move-frame");
            Assert.AreEqual(PickingMode.Ignore, frame.pickingMode);
            Assert.AreEqual(2, frame.resolvedStyle.borderTopWidth);
            Assert.AreEqual(6, frame.resolvedStyle.borderTopLeftRadius);
            Assert.AreEqual(new Color32(0, 248, 248, 255), (Color32)frame.resolvedStyle.borderTopColor);
            Assert.AreEqual(DisplayStyle.Flex, frame.resolvedStyle.display);
            Assert.AreEqual(DisplayStyle.None, panel.Root.Q("gamepad-focus-frame").resolvedStyle.display);
            yield return navigation.Press(new GamepadState(GamepadButton.DpadRight));
            Assert.AreSame(first, frame.parent);
            AssertPadFocus(panel.Root.Q("gamepad-focus-frame"), second);
            Assert.IsEmpty(moves);
            SavePreview("gamepad-inventory-y");
            yield return navigation.Press(select);
            Assert.IsNull(frame.parent);
            Assert.IsNull(ui.ActiveInventoryDetail);
            Assert.AreEqual((ItemContainer.Inventory, 0, ItemContainer.Inventory, 1), moves.Single());
            Assert.True(session.Snapshot.Inventory[1].IsEmpty, "Wait for the server before repainting the destination.");
            session.ApplyFrame(GameplayUiValidationData.MoveAcknowledgement());
            yield return null; yield return null;
            SavePreview("gamepad-inventory-y-moved");
            yield return navigation.Press(new GamepadState(GamepadButton.LeftStick));
            yield return navigation.Press(select);
            Assert.AreSame(second, frame.parent, "The free cursor uses the same selection.");
            yield return navigation.Press(select);
            Assert.IsNull(frame.parent);

            var bank = new byte[ProtocolServices.BankCapacity * 12 + 4];
            GameplayInventoryTests.Item(bank, 0, 2, 1, 1);
            session.ApplyFrame(new ProtocolFrame(ProtocolServices.BankOpened, bank));
            SetServiceField("serviceNpc", new WorldEntity { Kind = WorldEntityKind.Npc, Id = 9, NpcType = 686, Hp = 1 });
            SetServiceField("serviceBank", true);
            Assert.True(ui.Windows.Open(GameplayWindow.Service));
            var bag = FFView.Require<Button>(ui.Windows.View, "inventory-slot-1");
            bag.AddToClassList("ff-pad-default");
            yield return null; yield return null;
            yield return navigation.Press(select);
            yield return navigation.Press(new GamepadState(GamepadButton.LeftShoulder));
            AssertPadFocus(panel.Root.Q("gamepad-focus-frame"), FFView.Require<Button>(ui.Windows.View, "bank-slot-0"));
            Assert.IsNotNull(bag.Q(className: "inventory-move-frame"));
            SavePreview("gamepad-bank-y");
            yield return navigation.Press(select);
            Assert.AreEqual((ItemContainer.Inventory, 1, ItemContainer.Bank, 0), moves[1]);
            var reply = ProtocolTravel.Words((int)ItemContainer.Inventory, 1, 0, 0, 0, (int)ItemContainer.Bank, 0, 0, 0, 0);
            GameplayInventoryTests.Item(reply, 8, 2, 1, 1);
            GameplayInventoryTests.Item(reply, 28, 1, 1, 1);
            session.ApplyFrame(new ProtocolFrame(ProtocolInventory.MoveSuccess, reply));
            yield return null; yield return null;
            yield return navigation.Press(select);
            yield return navigation.Press(new GamepadState(GamepadButton.RightShoulder));
            AssertPadFocus(panel.Root.Q("gamepad-focus-frame"), FFView.Require<Button>(ui.Windows.View, "inventory-slot-0"));
            var bankSlot = FFView.Require<Button>(ui.Windows.View, "bank-slot-0");
            Assert.IsNotNull(bankSlot.Q(className: "inventory-move-frame"));
            SavePreview("gamepad-bank-y-withdraw");
            yield return navigation.Press(select);
            Assert.AreEqual((ItemContainer.Bank, 0, ItemContainer.Inventory, 0), moves[2]);
            Assert.AreEqual(3, moves.Count);
            var withdrawn = ProtocolTravel.Words((int)ItemContainer.Bank, 0, 0, 0, 0, (int)ItemContainer.Inventory, 0, 0, 0, 0);
            GameplayInventoryTests.Item(withdrawn, 28, 1, 1, 1);
            session.ApplyFrame(new ProtocolFrame(ProtocolInventory.MoveSuccess, withdrawn));
            yield return null; yield return null;
            Assert.IsTrue(session.Snapshot.Bank[0].IsEmpty);
            Assert.IsNull(ui.Windows.View.Q(className: "inventory-move-frame"));
            SavePreview("gamepad-bank-y-withdrawn");
        }

        [UnityTest]
        public IEnumerator InventoryDeleteModeConfirmsAndChecksEachSlot()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            yield return ExerciseInventoryDeleteMode();
        }

        IEnumerator ExerciseInventoryDeleteMode()
        {
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var pad = InputSystem.AddDevice<Gamepad>();
            try
            {
                foreach (string locale in new[] { "ru", "en" })
                {
                    var session = GameplayUiValidationData.Session();
                    var entry = GameplayUiValidationData.Entry();
                    Protocol0104.Write16(entry.RawLoadData, 256, 9);
                    Protocol0104.Write16(entry.RawLoadData, 258, 3);
                    Protocol0104.Write32(entry.RawLoadData, 260, 1);
                    session.SetWorld(entry);
                    ui = new GameplayUiController(panel.Root, session, locale, null, null);
                    ui.ApplyDisplayPreferences(Newtonsoft.Json.Linq.JObject.Parse("{\"display\":{\"game_hint\":false}}"));
                    var sent = new System.Collections.Generic.List<int>();
                    session.Inventory.DeleteItem = index => { sent.Add(index); return System.Threading.Tasks.Task.CompletedTask; };
                    int moves = 0;
                    session.Inventory.SetItemMover((a, b, c, d) => { moves++; return System.Threading.Tasks.Task.CompletedTask; });
                    Assert.True(ui.Windows.Open(GameplayWindow.Inventory));
                    yield return null; yield return null;
                    var bag = ui.Windows.View;
                    var trash = FFView.RequireClass<Button>(bag, "inventory-trash");
                    var shirt = FFView.Require<Button>(bag, "inventory-slot-0");
                    var crate = FFView.Require<Button>(bag, "inventory-slot-1");
                    var nanos = FFView.RequireClass<Button>(bag, "inventory-nanos-tab");
                    var gear = FFView.RequireClass<Button>(bag, "inventory-equipment-tab");
                    VisualElement Dialog() => panel.Root.Q(className: "gameplay-prompt");
                    void Reply(int slot) => session.ApplyFrame(new ProtocolFrame(ProtocolInventory.DeleteSuccess, ProtocolInventory.DeletePayload(slot)));
                    void Enter(KeyCode key = KeyCode.Return)
                    {
                        var dialog = Dialog();
                        using var evt = KeyDownEvent.GetPooled(new Event { type = EventType.KeyDown, keyCode = key });
                        evt.target = dialog;
                        dialog.SendEvent(evt);
                    }
                    IEnumerator ClickOrDrag(Button destination)
                    {
                        using (var press = PointerDownEvent.GetPooled(new Event { type = EventType.MouseDown, button = 0, mousePosition = shirt.worldBound.center }))
                        { press.target = shirt; shirt.SendEvent(press); }
                        yield return null;
                        using var release = PointerUpEvent.GetPooled(new Event { type = EventType.MouseUp, button = 0, mousePosition = destination.worldBound.center });
                        release.target = shirt;
                        shirt.SendEvent(release);
                    }

                    yield return ClickOrDrag(trash);
                    yield return null;
                    Assert.NotNull(Dialog());
                    Assert.False(bag.ClassListContains("inventory-delete-mode"));
                    if (locale == "ru") Enter();
                    else yield return PressStart();
                    CollectionAssert.AreEqual(new[] { 0 }, sent);
                    Assert.False(session.Snapshot.Inventory[0].IsEmpty);
                    Reply(0);
                    Assert.True(session.Snapshot.Inventory[0].IsEmpty);
                    session.SetWorld(entry);
                    sent.Clear();
                    yield return null;

                    Submit(trash);
                    Enter();
                    Assert.NotNull(Dialog(), "The key that opened the warning must not accept it.");
                    yield return null; yield return null;
                    Submit(FFView.RequireClass<Button>(Dialog(), "gameplay-prompt-cancel"));
                    Assert.False(bag.ClassListContains("inventory-delete-mode"));
                    Submit(trash);
                    yield return null; yield return null;
                    var title = FFView.RequireClass<Label>(Dialog(), "gameplay-prompt-title");
                    var body = FFView.RequireClass<Label>(Dialog(), "gameplay-prompt-body");
                    Assert.AreEqual(locale == "ru" ? "Вы уверены? Нажатие на любой предмет в режиме удаления без подтверждения удаляет предмет" :
                        "Are you sure? In delete mode, clicking any item deletes it without confirmation.", title.text + " " + body.text);
                    SavePreview("inventory-delete-warning-" + locale);
                    if (locale == "ru") yield return PressStart();
                    else
                    {
                        Enter(KeyCode.KeypadEnter);
                        Submit(shirt);
                        Assert.IsEmpty(sent, "Submit leaked from the prompt into the bag.");
                    }
                    Assert.IsNull(Dialog());
                    Assert.AreSame(bag, ui.Windows.View);
                    Assert.True(bag.ClassListContains("inventory-delete-mode"));
                    Assert.AreSame(trash, ui.TakeDetailFocus(bag));
                    yield return null; yield return null;
                    AssertFits(FFView.RequireClass<Label>(bag, "inventory-delete-caption"));
                    SavePreview("inventory-delete-mode-" + locale);
                    Submit(FFView.Require<Button>(bag, "equipment-type-1"));
                    Submit(FFView.Require<Button>(bag, "inventory-slot-2"));
                    ui.QuickUsePadItem(shirt);
                    yield return ClickOrDrag(crate);
                    Assert.IsEmpty(sent);
                    Assert.AreEqual(0, moves);
                    yield return ClickOrDrag(shirt);
                    Submit(shirt);
                    Submit(crate);
                    Assert.IsNull(Dialog());
                    Assert.IsNull(ui.ActiveInventoryDetail);
                    CollectionAssert.AreEqual(new[] { 0, 1 }, sent);
                    Assert.Throws<ProtocolException>(() => Reply(49));
                    Submit(nanos);
                    Assert.False(bag.ClassListContains("inventory-delete-mode"));
                    Assert.False(trash.enabledSelf);
                    Submit(gear);
                    Reply(1);
                    Assert.True(session.Snapshot.Inventory[1].IsEmpty);
                    Assert.False(session.Snapshot.Inventory[0].IsEmpty);
                    Reply(0);
                    Assert.True(session.Snapshot.Inventory[0].IsEmpty);
                    Assert.False(bag.ClassListContains("inventory-delete-mode"));
                    session.SetWorld(entry);
                    Submit(trash);
                    yield return null;
                    Enter();
                    yield return null;
                    Submit(shirt);
                    Assert.AreEqual(3, sent.Count);
                    ui.Windows.Close();
                    ui.Windows.Open(GameplayWindow.Inventory);
                    Assert.False(ui.Windows.View.ClassListContains("inventory-delete-mode"));
                    Protocol0104.Write16(entry.RawLoadData, 246, 18);
                    session.SetWorld(entry);
                    Assert.Throws<ProtocolException>(() => Reply(0));
                    Assert.AreEqual(18, session.Snapshot.Inventory[0].ItemId);
                    ui.Dispose();
                    ui = null;
                }
            }
            finally { InputSystem.RemoveDevice(pad); }

            IEnumerator PressStart()
            {
                bool processed = false;
                void AfterInput()
                {
                    if (processed || InputState.currentUpdateType != InputUpdateType.Dynamic || !pad.startButton.wasPressedThisFrame) return;
                    processed = true;
                    ui.Tick(0, null, false);
                }
                InputSystem.onAfterUpdate += AfterInput;
                try
                {
                    InputSystem.QueueStateEvent(pad, new GamepadState(GamepadButton.Start));
                    for (int i = 0; i < 30 && !processed; i++) yield return null;
                    Assert.True(processed);
                }
                finally
                {
                    InputSystem.onAfterUpdate -= AfterInput;
                    InputSystem.QueueStateEvent(pad, new GamepadState());
                }
                yield return null;
            }
        }

        [UnityTest]
        public IEnumerator ClosingUiBlocksTheGamepadSummonButNotTheKeyboardOrRecall()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            yield return ExerciseNanoInput();
        }

        // In batch mode the editor may route queued keyboard events to its own buffer.
        // Press and release on consecutive player updates, even when the game is paused.
        static IEnumerator PressDuringPlayerUpdate(System.Action<bool> setPressed, System.Action readPressed = null)
        {
            int frames = 0;
            void AfterInput()
            {
                if (InputState.currentUpdateType != InputUpdateType.Dynamic || frames >= 2) return;
                bool down = frames++ == 0;
                setPressed(down);
                if (down) readPressed?.Invoke();
            }

            InputSystem.onAfterUpdate += AfterInput;
            try
            {
                for (int i = 0; i < 30 && frames < 2; i++) yield return null;
                Assert.AreEqual(2, frames);
            }
            finally { InputSystem.onAfterUpdate -= AfterInput; }
        }

        static IEnumerator ExerciseNanoInput()
        {
            var input = GameplayInput.Map.FindAction("Nano3", true);
            bool enabled = input.enabled;
            var pad = InputSystem.AddDevice<Gamepad>();
            var keys = InputSystem.AddDevice<Keyboard>();
            try
            {
                input.Enable();
                InputSystem.QueueStateEvent(pad, new GamepadState());
                yield return null;
                var guard = new NanoSummonGuard();
                guard.Observe(true, Time.unscaledTimeAsDouble);
                guard.Observe(false, Time.unscaledTimeAsDouble);
                IEnumerator Press(bool east, bool expected)
                {
                    bool pressed = false, summon = false, recall = false;
                    void SetPressed(bool down)
                    {
                        if (east) InputState.Change(pad, down ? new GamepadState(GamepadButton.East) : default);
                        else InputState.Change(keys, down ? new KeyboardState(Key.Digit3) : default);
                    }
                    void ReadPressed()
                    {
                        pressed = (east ? pad.buttonEast.wasPressedThisFrame : keys.digit3Key.wasPressedThisFrame) &&
                            input.WasPressedThisFrame();
                        summon = GameplayInput.NanoPressed(GameplayAction.Nano3, guard, false);
                        recall = GameplayInput.NanoPressed(GameplayAction.Nano3, guard, true);
                    }
                    yield return PressDuringPlayerUpdate(SetPressed, ReadPressed);
                    Assert.True(pressed, "The virtual input must drive Nano3.");
                    Assert.AreEqual(expected, summon);
                    Assert.True(recall);
                    yield return null;
                }
                yield return Press(true, false);
                yield return Press(false, true);
                yield return new WaitForSecondsRealtime(1.05f);
                yield return Press(true, true);
            }
            finally
            {
                if (!enabled) input.Disable();
                InputSystem.RemoveDevice(pad);
                InputSystem.RemoveDevice(keys);
            }
        }

        [UnityTest]
        public IEnumerator NanoSummonerUsesExistingPresetsAndWaitsForServerConfirmation()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            string server = System.Guid.NewGuid().ToString("N");
            string Key(int index) => $"FFOne.NanoPreset.{server}.9001.{index}";
            try
            {
                PlayerPrefs.SetString(Key(0), "3,2,1");
                PlayerPrefs.SetString(Key(1), "1,2,3");
                foreach (string locale in new[] { "ru", "en" })
                {
                    var entry = GameplayUiValidationData.Entry();
                    Protocol0104.Write16(entry.RawLoadData, 244, 7);
                    Protocol0104.Write16(entry.RawLoadData, 246, 183);
                    Protocol0104.Write32(entry.RawLoadData, 248, 10);
                    var session = GameplayUiValidationData.Session();
                    session.SetWorld(entry);
                    var item = GameplayUiCatalog.Load().Item(7, 183, locale);
                    Assert.That(item.Name, Is.EqualTo(locale == "ru" ? "Нано-призыватель" : "Nano Summoner"));
                    Assert.That(item.IconAddress, Does.EndWith("generalitemicon_07"));
                    Assert.That(item.MaxStack, Is.EqualTo(10));
                    Assert.That(item.BuyPrice, Is.EqualTo(1000));
                    // Each frontend owns its root callbacks for the whole session.
                    // A previous locale's submit filter must not intercept this gamepad.
                    var root = new VisualElement();
                    root.StretchToParentSize();
                    panel.Root.Add(root);
                    ui = new GameplayUiController(root, session, locale, () => { }, () => { }) { PresetServer = server };
                    int requests = 0;
                    session.Inventory.SetItemUser(null, (slot, ids) =>
                    {
                        Assert.That(slot, Is.Zero);
                        CollectionAssert.AreEqual(new[] { 3, 2, 1 }, ids);
                        requests++;
                        return System.Threading.Tasks.Task.CompletedTask;
                    });
                    Assert.That(ui.Windows.Open(GameplayWindow.Inventory), Is.True);
                    yield return null; yield return null;
                    var opener = FFView.Require<Button>(ui.Windows.View, "inventory-slot-0");
                    Submit(opener);
                    yield return null; yield return null;
                    SavePreview("summoner-item-" + locale);
                    var action = FFView.RequireClass<Button>(ui.ActiveInventoryDetail, "inventory-detail-action");
                    Assert.That(action.enabledInHierarchy, Is.True);
                    Submit(action);
                    yield return null; yield return null;
                    var choices = ui.ActiveInventoryDetail.Query<Button>(className: "nano-preset-slot").ToList();
                    CollectionAssert.AreEqual(new[] { true, false, false }, choices.Select(b => b.enabledSelf));
                    SavePreview("summoner-choose-" + locale);
                    var title = FFView.RequireClass<Label>(ui.ActiveInventoryDetail, "nano-preset-choose");
                    var cost = FFView.RequireClass<Label>(ui.ActiveInventoryDetail, "nano-preset-price");
                    Assert.That(cost.text, Is.EqualTo(locale == "ru" ? "(−1 призыватель)" : "(−1 Summoner)"));
                    Assert.That(cost.worldBound.yMin, Is.GreaterThanOrEqualTo(title.worldBound.yMax - 1));
                    Assert.That(cost.worldBound.yMax, Is.LessThan(choices[0].worldBound.yMin));
                    Assert.That(choices[1].ClassListContains("nano-preset-current"), Is.True);
                    var icons = choices[0].Query<Image>(className: "nano-preset-portrait").ToList();
                    Assert.That(icons.Count, Is.EqualTo(3));
                    for (int i = 0; i < icons.Count; i++)
                    {
                        var portrait = FFWidgets.Texture(GameplayUiCatalog.Load().Nano(3 - i, locale).IconAddress);
                        Assert.That(icons[i].image, Is.Not.Null.And.SameAs(portrait));
                        Assert.That(icons[i].panel.Pick(icons[i].worldBound.center), Is.SameAs(choices[0]));
                    }
                    Assert.That(choices[2].Query<Image>(className: "nano-preset-portrait").ToList().All(icon => !icon.image), Is.True);
                    Submit(FFView.RequireClass<Button>(ui.ActiveInventoryDetail, "nano-preset-cancel"));
                    Assert.That(ui.ActiveInventoryDetail, Is.Null);
                    Assert.That(requests, Is.Zero);
                    opener.AddToClassList("ff-pad-default");
                    using (var navigation = new GamepadNavigation(root, ui))
                    {
                        yield return navigation.Press(new GamepadState { leftTrigger = 1 });
                        Assert.That(ui.ActiveInventoryDetail, Is.Not.Null);
                        yield return navigation.Press(new GamepadState(GamepadButton.DpadDown));
                        var selected = FFView.RequireClass<Button>(ui.ActiveInventoryDetail, "nano-preset-slot");
                        AssertPadFocus(panel.Root.Q("gamepad-focus-frame"), selected);
                        SavePreview("summoner-pad-" + locale);
                        yield return navigation.Press(new GamepadState(GamepadButton.South));
                    }
                    Assert.That(requests, Is.EqualTo(1));
                    Assert.That(session.Snapshot.Inventory[0].Quantity, Is.EqualTo(10));
                    ui.QuickUsePadItem(opener);
                    Assert.That(ui.ActiveInventoryDetail, Is.Null);
                    var reply = ProtocolTravel.Words(0, 7 | (183 << 16), 9, 0, 3, 2, 1, -1);
                    var frame = new ProtocolFrame(ProtocolItemUse.PresetApplied, reply);
                    Assert.That(session.ApplyFrame(frame), Is.True);
                    yield return null; yield return null;
                    CollectionAssert.AreEqual(new[] { 3, 2, 1 }, session.Snapshot.NanoSlots);
                    Assert.That(session.Snapshot.Inventory[0].Quantity, Is.EqualTo(9));
                    SavePreview("summoner-applied-" + locale);
                    ui.Windows.Close();
                    ui.Dispose();
                    ui = null;
                    root.RemoveFromHierarchy();
                }
            }
            finally
            {
                PlayerPrefs.DeleteKey(Key(0));
                PlayerPrefs.DeleteKey(Key(1));
            }
        }

        [UnityTest]
        public IEnumerator NanoConverterRequiresASummonAndWaitsForTheShard()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            foreach (string locale in new[] { "ru", "en" })
            {
                var entry = GameplayUiValidationData.Entry();
                Protocol0104.Write16(entry.RawLoadData, 244, 7);
                Protocol0104.Write16(entry.RawLoadData, 246, 184);
                Protocol0104.Write32(entry.RawLoadData, 248, 3);
                var session = GameplayUiValidationData.Session();
                session.SetWorld(entry);
                var root = new VisualElement();
                root.StretchToParentSize();
                panel.Root.Add(root);
                ui = new GameplayUiController(root, session, locale, () => { }, () => { });
                string message = null;
                ui.Error += text => message = text;
                int requests = 0;
                session.Inventory.SetItemUser(null, convert: (slot, nano, style) =>
                {
                    Assert.AreEqual((0, 1, 2), (slot, nano, style));
                    requests++;
                    return System.Threading.Tasks.Task.CompletedTask;
                });
                Assert.True(ui.Windows.Open(GameplayWindow.Inventory));
                yield return null; yield return null;
                var opener = FFView.Require<Button>(ui.Windows.View, "inventory-slot-0");
                ui.QuickUsePadItem(opener);
                Assert.IsNull(ui.ActiveInventoryDetail);
                Assert.AreEqual(locale == "ru" ? "Пожалуйста, призовите нано, тип которого хотите поменять" :
                    "Please summon the Nano whose type you want to change.", message);
                Protocol0104.Write16(entry.RawLoadData, 1672, 0);
                session.SetWorld(entry);
                Submit(opener);
                yield return null; yield return null;
                SavePreview("converter-item-" + locale);
                Submit(FFView.RequireClass<Button>(ui.ActiveInventoryDetail, "inventory-detail-action"));
                yield return null; yield return null;
                var choices = ui.ActiveInventoryDetail.Query<Button>(className: "nano-converter-option").ToList();
                CollectionAssert.AreEqual(new[] { true, false, true }, choices.Select(option => option.enabledSelf));
                Assert.AreEqual(DisplayStyle.Flex, choices[0].resolvedStyle.display);
                SavePreview("converter-choose-" + locale);
                Submit(choices[2]);
                Assert.AreEqual(1, requests);
                Assert.AreEqual(1, session.Snapshot.NanoStyle(1));
                Assert.AreEqual(3, session.Snapshot.Inventory[0].Quantity);
                var reply = new ProtocolFrame(0x31000156, ProtocolTravel.Words(0, 7 | (184 << 16), 2, 0, 1, 2));
                Assert.True(session.ApplyFrame(reply));
                Assert.AreEqual(2, session.Snapshot.NanoStyle(1));
                Assert.AreEqual(2, session.Snapshot.Inventory[0].Quantity);
                Submit(FFView.RequireClass<Button>(ui.Windows.View, "inventory-nanos-tab"));
                var groups = ui.Windows.View.Query<VisualElement>(className: "nano-style-group").ToList();
                Assert.NotNull(groups[2].Q<Button>("inventory-nano-1"));
                ui.Dispose();
                ui = null;
                root.RemoveFromHierarchy();
            }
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
                session.Inventory.Connect(client, default);
                session.Inventory.DeleteItem = _ => System.Threading.Tasks.Task.CompletedTask;
                int movedTo = -1;
                session.Inventory.SetItemMover((from, source, to, destination) =>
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
                    var second = FFView.RequireClass<VisualElement>(detail, "inventory-detail-comparison");
                    Assert.That(second.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
                    Assert.That(second.childCount, Is.Zero);
                    Assert.That(detail.Query(className: "inventory-detail-window").ToList().Count, Is.EqualTo(1));
                    var art = FFView.RequireClass<VisualElement>(detail, "inventory-detail-art").resolvedStyle.backgroundImage;
                    Assert.That(AssetDatabase.GetAssetPath(art.texture ? (Object)art.texture : art.sprite), Does.EndWith("/" + frame + ".png"));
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
                Assert.That(popup.Query(className: "inventory-detail-window").ToList().Count, Is.EqualTo(2));
                var primary = FFView.RequireClass<VisualElement>(popup, "inventory-detail-primary");
                var comparison = FFView.RequireClass<VisualElement>(popup, "inventory-detail-comparison");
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
                Assert.That(nanos.childCount, Is.EqualTo(3));
                var order = GameplayUiCatalog.Load().Nanos(locale).ToArray();
                Assert.That(order[4].ItemId, Is.EqualTo(39));
                for (int type = 0; type < 3; type++)
                    CollectionAssert.AreEqual(order.Where(item => item.NanoStyle == type).Select(item => "inventory-nano-" + item.ItemId),
                        nanos[type].Query<Button>().ToList().Select(button => button.name));
                var filter = FFView.RequireClass<DropdownField>(root, "nano-power-filter");
                Assert.That(FFView.RequireClass<VisualElement>(root, "inventory-grid-shadow").resolvedStyle.display,
                    Is.EqualTo(DisplayStyle.None));
                SavePreview("nanos-filter-all-" + locale);
                filter.value = locale == "ru" ? "Возврат" : "Recall";
                yield return null;
                var filtered = nanos.Query<Button>().ToList().Where(b => b.resolvedStyle.display == DisplayStyle.Flex).ToList();
                CollectionAssert.AreEquivalent(order.Where(item => GameplayUiCatalog.Load().Tunes(item.ItemId)
                        .Any(tune => WorldSkillCatalog.Load().Find(tune.Skill).Type is 27 or 28)).Select(item => "inventory-nano-" + item.ItemId),
                    filtered.Select(b => b.name));
                SavePreview("nanos-filter-" + locale);
                filter.index = 0;
                yield return null;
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
        public IEnumerator TimeLabShortcutOnlyAppearsInTheFutureAndRequiresAPastCharacter()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            foreach (string locale in new[] { "ru", "en" })
            {
                using var client = new FusionClient();
                var session = GameplayUiValidationData.Session();
                session.Relocate(0, 632032, 187177, -5500);
                ui = new GameplayUiController(panel.Root, session, locale, null, null);
                ui.ConfigureTravel(client, default, GameplayUiValidationData.Entry());
                string error = null;
                ui.Error += message => { error = message; ui.ShowSystemChat(message); };
                Assert.True(ui.Windows.Open(GameplayWindow.NanoCom));
                yield return WaitForGameTime(.65f);
                var menu = ui.Windows.View;
                var button = GameplayNanoComView.Action(menu, "time-lab");
                Assert.That(button.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(button.worldBound.yMin, Is.GreaterThan(GameplayNanoComView.Action(menu, "vehicle").worldBound.yMax));
                Assert.That(button.panel.Pick(button.worldBound.center), Is.SameAs(button));
                AssertFits(button.Q<Label>());
                Submit(button);
                yield return null; yield return null;
                Assert.AreEqual(locale == "ru" ? "Доступно, если есть хотя бы один персонаж в прошлом" :
                    "Available if you have at least one character in the Past", error);
                Assert.False(ui.TravelBusy);
                Assert.AreEqual(1, session.Snapshot.Level);
                SavePreview("nanocom-time-lab-" + locale);
                ui.Windows.Close();
                session.Relocate(0, 373330, 442600, -5700);
                Assert.True(ui.Windows.Open(GameplayWindow.NanoCom));
                yield return null; yield return null;
                Assert.That(GameplayNanoComView.Action(ui.Windows.View, "time-lab").resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
                ui.Dispose();
                ui = null;
            }
        }

        [Test]
        public void RightStickQuantityAcceleratesAndResetsWithoutOverflow()
        {
            var field = new TextField { value = "0" };
            var amount = new PadQuantity(field, 0, int.MaxValue);
            void Check(float axis, float time, int expected)
            {
                amount.Tick(axis, time);
                Assert.That(field.value, Is.EqualTo(expected.ToString()));
            }
            Check(.2f, 0, 0);
            Check(1, .1f, 1);
            Check(1, .2f, 1);
            Check(1, .5f, 2);
            Check(1, 1, 7);
            Check(1, 1.6f, 17);
            Check(1, 2.2f, 42);
            Check(1, 2.8f, 92);
            Check(1, 3.4f, 192);
            Check(1, 5, 292);
            Check(-1, 5.01f, 291);
            Check(-1, 9, 191);
            Check(0, 9.1f, 191);
            Check(-1, 9.2f, 190);
            field.value = "0";
            Check(-1, 10, 0);
            field.value = (int.MaxValue - 1).ToString();
            Check(1, 11, int.MaxValue);
            Check(1, 15, int.MaxValue);
        }

        [Test]
        public void TradeDpadUsesPowersOfTenAndRestartsWhenChangingDirection()
        {
            var field = new TextField { value = "0" };
            var amount = new PadQuantity(field, 0, 999999999, decimalSteps: true);
            amount.Tick(1, 0);
            Assert.AreEqual("1", field.value);
            amount.Tick(1, .84f);
            Assert.AreEqual("2", field.value);
            amount.Tick(1, 1);
            Assert.AreEqual("12", field.value);
            amount.Tick(1, 2);
            Assert.AreEqual("112", field.value);
            amount.Tick(-1, 2.01f);
            Assert.AreEqual("111", field.value);
            amount.Tick(-1, 12);
            Assert.AreEqual("0", field.value);
            amount.Tick(1, 13);
            amount.Tick(1, 23);
            Assert.AreEqual("999999999", field.value);
        }

        [UnityTest]
        public IEnumerator GamepadAdjustsMailAndTradeAmounts()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            yield return ExerciseGamepadAmounts();
        }

        IEnumerator ExerciseGamepadAmounts()
        {
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var session = GameplayUiValidationData.Session();
            var entry = GameplayUiValidationData.Entry();
            Protocol0104.Write16(entry.RawLoadData, 244, 7);
            Protocol0104.Write32(entry.RawLoadData, 248, 2);
            session.SetWorld(entry);
            ui = new GameplayUiController(panel.Root, session, "ru", null, null);
            using var navigation = new GamepadNavigation(panel.Root, ui);
            var up = new GamepadState { rightStick = Vector2.up };
            var down = new GamepadState { rightStick = Vector2.down };
            Assert.True(ui.Windows.Open(GameplayWindow.Mail));
            yield return null; yield return null;
            yield return navigation.Press(new GamepadState(GamepadButton.RightShoulder));
            navigation.Tick();
            yield return null;
            Assert.True(FFView.RequireClass<Button>(ui.Windows.View, "mail-player-tab").ClassListContains("mail-tab-selected"));
            AssertPadFocus(panel.Root.Q("gamepad-focus-frame"), FFView.RequireClass<Button>(ui.Windows.View, "mail-player-tab"));
            SavePreview("gamepad-mail-player");
            yield return navigation.Press(new GamepadState(GamepadButton.RightShoulder));
            AssertPadFocus(panel.Root.Q("gamepad-focus-frame"), FFView.Require<Button>(ui.Windows.View, "inventory-slot-0"));
            SavePreview("gamepad-mail-inventory");
            yield return navigation.Press(new GamepadState(GamepadButton.RightShoulder));
            navigation.Tick();
            yield return null;
            Assert.True(FFView.RequireClass<Button>(ui.Windows.View, "mail-guide-tab").ClassListContains("mail-tab-selected"));
            AssertPadFocus(panel.Root.Q("gamepad-focus-frame"), FFView.RequireClass<Button>(ui.Windows.View, "mail-guide-tab"));
            SavePreview("gamepad-mail-guide");
            Submit(FFView.RequireClass<Button>(ui.Windows.View, "mail-compose"));
            yield return null; yield return null;
            var taros = FFView.RequireClass<TextField>(ui.Windows.View, "mail-taros");
            yield return navigation.Press(up);
            Assert.AreEqual("1", taros.value);
            SavePreview("gamepad-mail-taros");
            yield return navigation.Press(down);
            Assert.AreEqual("0", taros.value);
            Submit(FFView.Require<Button>(ui.Windows.View, "mail-inventory-0"));
            yield return null; yield return null;
            yield return navigation.Press(up);
            var count = FFView.RequireClass<TextField>(panel.Root, "gameplay-prompt-value");
            Assert.AreEqual("2", count.value);
            SavePreview("gamepad-mail-stack");
            yield return navigation.Press(down);
            Assert.AreEqual("1", count.value);
            Submit(FFView.RequireClass<Button>(panel.Root, "gameplay-prompt-cancel"));
            ui.Windows.Close();

            var trade = new GameplayTradeSession(90);
            trade.BeginOutgoingOffer(91);
            int offers = 0;
            TradeItem added = default, removed = default;
            ui.ConfigureTrade(trade, new GameplayTradeActions {
                AddItem = (_, _, item) => { added = item; return System.Threading.Tasks.Task.CompletedTask; },
                RemoveItem = (_, _, item) => { removed = item; return System.Threading.Tasks.Task.CompletedTask; },
                Cash = (_, _, _) => { offers++; return System.Threading.Tasks.Task.CompletedTask; }
            });
            ui.ReceiveTrade(new ProtocolFrame(ProtocolTrade.Accepted, ProtocolTrade.Participants(91, 90, 91)));
            yield return null; yield return null;
            var bagCell = FFView.Require<Button>(ui.Windows.View, "inventory-slot-0");
            bagCell.AddToClassList("ff-pad-default");
            yield return navigation.Press(new GamepadState(GamepadButton.West));
            Assert.That(added.Quantity, Is.EqualTo(2));
            Assert.That(added.TradeSlot, Is.Zero);
            Assert.False(bagCell.ClassListContains("inventory-trade-offered"));
            void Reply(uint type)
            {
                var frame = GameplayTradeTests.Header(type, 90, 90, 91, 44);
                GameplayTradeTests.Item(frame.Payload, 12, 7, 1, 2, 0, 0);
                GameplayTradeTests.Item(frame.Payload, 28, 7, 1, 0, 0, 0);
                ui.ReceiveTrade(frame);
            }
            Reply(ProtocolTrade.ItemRegistered);
            Assert.True(bagCell.ClassListContains("inventory-trade-offered"));
            Submit(FFView.Require<Button>(ui.Windows.View, "trade-own-slot-0"));
            Assert.That(removed.Quantity, Is.EqualTo(2));
            Reply(ProtocolTrade.ItemUnregistered);
            Assert.False(bagCell.ClassListContains("inventory-trade-offered"));
            Submit(FFView.Require<Button>(ui.Windows.View, "trade-add-taros"));
            yield return null; yield return null;
            var offer = FFView.RequireClass<TextField>(panel.Root, "gameplay-prompt-value");
            var keypad = FFView.RequireClass<VisualElement>(panel.Root, "vendor-keypad");
            Assert.That(keypad.worldBound.xMin, Is.GreaterThan(offer.worldBound.xMax));
            Assert.That(keypad.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            Submit(FFView.RequireClass<Button>(keypad, "vendor-digit"));
            Assert.AreEqual("1", offer.value);
            yield return navigation.Press(new GamepadState(GamepadButton.DpadRight));
            Assert.AreEqual("2", offer.value);
            yield return navigation.Press(new GamepadState(GamepadButton.DpadLeft));
            Assert.AreEqual("1", offer.value);
            navigation.Tick();
            Submit(FFView.RequireClass<Button>(keypad, "vendor-clear"));
            yield return navigation.Press(down);
            Assert.AreEqual("0", offer.value);
            yield return navigation.Press(up);
            Assert.AreEqual("1", offer.value);
            SavePreview("gamepad-trade-taros");
            Assert.Zero(offers);
            Submit(FFView.RequireClass<Button>(panel.Root, "gameplay-prompt-confirm"));
            Assert.AreEqual(1, offers);
            var receipt = GameplayTradeTests.Header(ProtocolTrade.Completed, 91, 90, 91, 400);
            Protocol0104.Write32(receipt.Payload, 204, session.Snapshot.Taros - 1);
            ui.ReceiveTrade(receipt);
            Assert.False(ui.Windows.IsOpen);
            Assert.That(FFView.RequireClass<Label>(panel.Root, "gameplay-prompt-body").text,
                Is.EqualTo("Ваша сделка прошла успешно."));
            yield return null;
            SavePreview("trade-success-ru");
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
                const int vendorId = 651;
                using var client = new FusionClient();
                ui.ConfigureTravel(client, default, GameplayUiValidationData.Entry());
                var vendor = new WorldEntity
                {
                    Kind = WorldEntityKind.Npc, Id = 1, NpcType = vendorId, Hp = 1
                };
                var definition = WorldNpcCatalog.Load().Find(vendorId);
                Assert.That(ui.OpenNpcTravel(vendor, definition), Is.True);
                yield return new WaitForSecondsRealtime(.8f);
                Assert.That(ui.Windows.Current, Is.EqualTo(GameplayWindow.NpcServices));
                Assert.That(ui.Windows.View.Q<Button>("npc-store"), Is.Not.Null);
                Assert.That(root.Q(className: "world-speech--ordinary"), Is.Null, "Vendor greeting");
                SavePreview("vendor-dialogue-" + locale);
                ui.Windows.Close();
                var dexbot = new WorldEntity { Kind = WorldEntityKind.Npc, Id = 4, NpcType = 3283, Hp = 1 };
                Assert.True(ui.OpenNpcTravel(dexbot, WorldNpcCatalog.Load().Find(dexbot.NpcType)));
                yield return new WaitForSecondsRealtime(.8f);
                var originalRoute = ui.Windows.View.Q<Button>("npc-warp-291");
                var alternate = ui.Windows.View.Q<Button>("npc-warp-322");
                Assert.AreNotEqual(originalRoute.text, alternate.text);
                AssertFits(originalRoute);
                AssertFits(alternate);
                SavePreview("dexbot-dialogue-" + locale);
                ui.Windows.Close();
                var portal = new WorldEntity { Kind = WorldEntityKind.Npc, Id = 2, NpcType = 681, Hp = 1 };
                Assert.That(ui.OpenNpcTravel(portal, WorldNpcCatalog.Load().Find(portal.NpcType)), Is.True);
                yield return new WaitForSecondsRealtime(.8f);
                Assert.That(ui.Windows.View.Q<Button>("npc-warp-5").text, Is.EqualTo(ui.Windows.View.Q<Button>("npc-warp-321").text));
                Assert.That(root.Q(className: "world-speech--ordinary"), Is.Null, "Portal greeting");
                SavePreview("portal-dialogue-" + locale);
                ui.Windows.Close();
                var machine = new WorldEntity { Kind = WorldEntityKind.Npc, Id = 3, NpcType = 3035, Hp = 1 };
                Assert.That(ui.OpenNpcTravel(machine, WorldNpcCatalog.Load().Find(machine.NpcType)), Is.True);
                yield return new WaitForSecondsRealtime(.8f);
                Assert.That(ui.Windows.View.Q<Button>("npc-mentor"), Is.Not.Null);
                Assert.That(ui.Windows.View.Q<Button>("travel-missions"), Is.Null);
                SavePreview("guide-changer-" + locale);
                ui.Windows.Close();
                // Install a received listing without opening a socket or issuing a purchase.
                SetServiceField("serviceNpc", vendor);
                SetServiceField("serviceDefinition", definition);
                SetServiceField("vendorListings", new[]
                {
                    new FFOne.Network.VendorListing
                    {
                        VendorId = vendorId, SourceSlot = 0, Price = 100,
                        Item = new FFOne.Network.EquipmentItem { ItemType = 0, ItemId = 366, Option = 1 }
                    },
                    new FFOne.Network.VendorListing
                    {
                        VendorId = vendorId, SourceSlot = 1, Price = 100,
                        Item = new FFOne.Network.EquipmentItem { ItemType = 7, ItemId = 3, Option = 1 }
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
                var row = FFView.RequireClass<Button>(shop, "vendor-row");
                SavePreview("vendor-buy-" + locale);
                using var navigation = new GamepadNavigation(root, ui);
                yield return navigation.Press(new GamepadState(GamepadButton.RightShoulder));
                var focus = root.Q("gamepad-focus-frame");
                Assert.That(shop.ClassListContains("vendor-panel--buyback"), Is.True);
                AssertPadFocus(focus, restore);
                Assert.That(root.panel.focusController.focusedElement, Is.SameAs(restore));
                Assert.That(ui.Windows.Current, Is.EqualTo(GameplayWindow.Service));
                SavePreview("vendor-gamepad-rb-" + locale);
                yield return navigation.Press(new GamepadState(GamepadButton.LeftShoulder));
                Assert.That(shop.ClassListContains("vendor-panel--buyback"), Is.False);
                row = FFView.RequireClass<Button>(shop, "vendor-row");
                AssertPadFocus(focus, row);
                Assert.That(root.panel.focusController.focusedElement, Is.SameAs(row));
                Assert.That(root.Q(className: "vendor-item-card"), Is.Null);
                SavePreview("vendor-gamepad-lb-" + locale);
                if (locale == "ru")
                {
                    yield return navigation.Press(new GamepadState { leftTrigger = 1 });
                    SavePreview("vendor-gamepad-lt");
                }
                else
                {
                    Submit(row);
                    yield return null; yield return null;
                }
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
                yield return navigation.Press(new GamepadState(GamepadButton.DpadDown));
                Assert.That(focus.parent, Is.SameAs(shop.Q<Button>("vendor-row-1")));
                if (locale == "en") yield return navigation.Press(new GamepadState(GamepadButton.LeftStick));
                yield return navigation.Press(new GamepadState(GamepadButton.West));
                var quantity = FFView.RequireClass<TextField>(root, "vendor-quantity");
                var price = FFView.RequireClass<Label>(root, "vendor-total");
                string original = price.text;
                Assert.AreEqual("1", quantity.value);
                SavePreview("vendor-gamepad-x-" + locale);
                yield return navigation.Press(new GamepadState { rightStick = Vector2.up });
                Assert.AreEqual("2", quantity.value);
                Assert.AreNotEqual(original, price.text);
                SavePreview("vendor-gamepad-stick-" + locale);
                yield return navigation.Press(new GamepadState { rightStick = Vector2.down });
                Assert.AreEqual("1", quantity.value);
                Assert.AreEqual(original, price.text);
                Submit(FFView.RequireClass<Button>(root, "vendor-cancel"));
                yield return null;
                Submit(restore);
                yield return null; yield return null;
                Assert.That(shop.ClassListContains("vendor-panel--buyback"), Is.True);
                Assert.That(shop.Q<Button>(className: "vendor-row"), Is.Null);
                SavePreview("vendor-buyback-" + locale);
                yield return navigation.Press(new GamepadState(GamepadButton.RightShoulder));
                Assert.That(shop.ClassListContains("vendor-panel--buyback"), Is.True);
                var bagTarget = GameplayUiController.EmbeddedBagTarget(ui.Windows.View, out var cabinet);
                Assert.That(cabinet.Contains(bagTarget), Is.True);
                AssertPadFocus(focus, bagTarget);
                Assert.That(root.Q(className: "vendor-item-card"), Is.Null);
                SavePreview("vendor-gamepad-inventory-" + locale);
                yield return navigation.Press(new GamepadState(GamepadButton.LeftShoulder));
                AssertPadFocus(focus, restore);
                yield return navigation.Press(new GamepadState(GamepadButton.RightShoulder));
                AssertPadFocus(focus, bagTarget);
                yield return navigation.Press(new GamepadState(GamepadButton.RightShoulder));
                Assert.That(shop.ClassListContains("vendor-panel--buyback"), Is.False);
                Assert.That(root.Q("gamepad-focus-frame")?.parent, Is.SameAs(shop.Q<Button>(className: "vendor-row")));
                SavePreview("vendor-gamepad-first-" + locale);
                yield return navigation.Press(new GamepadState(GamepadButton.LeftShoulder));
                Assert.That(root.Q("gamepad-focus-frame")?.parent, Is.SameAs(restore));
                Assert.That(shop.ClassListContains("vendor-panel--buyback"), Is.True);
                SavePreview("vendor-gamepad-buyback-" + locale);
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
        }

        void SetServiceField(string field, object data)
        {
            typeof(GameplayUiController).GetField(field, System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic).SetValue(ui, data);
        }

        [UnityTest]
        public IEnumerator NpcMissionListScrollsInsideTheFrame()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var offers = WorldMissionCatalog.Load().Tasks.Where(task => task.GiverNpc > 0 && task.IsFirst && !task.IsTechnical)
                .GroupBy(task => task.GiverNpc).First(group => group.Count() >= 7).Take(7).ToArray();
            foreach (string locale in new[] { "ru", "en" })
            {
                panel.Root.style.width = locale == "ru" ? 1280 : 1920;
                panel.Root.style.height = locale == "ru" ? 720 : 1080;
                var name = GameplayWorldAnnotations.NpcName(offers[0].GiverNpc, locale);
                var menu = GameplayNpcMissionView.Instantiate();
                int selected = 0;
                GameplayNpcMissionView.Bind(menu, name, locale, System.Array.Empty<WorldMissionDefinition>(), offers,
                    id => selected = id, menu.RemoveFromHierarchy);
                UiLayers.For(panel.Root).Add(menu, UiLayer.Window);
                yield return null;
                yield return null;
                yield return null;
                var body = FFView.RequireClass<ScrollView>(menu, "npc-mission-body");
                var bar = body.verticalScroller;
                var last = body.Query<Button>(className: "npc-mission-option").ToList().Last();
                Assert.That(bar.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(body.worldBound.xMax - bar.worldBound.xMax, Is.GreaterThanOrEqualTo(6));
                Assert.That(last.worldBound.xMax, Is.LessThan(bar.worldBound.xMin));
                SavePreview("mission-scroll-start-" + locale);
                body.ScrollTo(last);
                yield return null;
                yield return null;
                Assert.That(body.scrollOffset.y, Is.Positive);
                Assert.That(body.contentViewport.worldBound.Contains(last.worldBound.center), Is.True);
                SavePreview("mission-scroll-end-" + locale);
                Submit(last);
                Assert.That(selected, Is.EqualTo(offers[^1].TaskId));
                Submit(FFView.RequireClass<Button>(menu, "npc-mission-close"));
                Assert.That(menu.parent, Is.Null);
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
                    Assert.AreSame(sight, layers.Host(UiLayer.Window).Query<VisualElement>(className: "world-launcher").ToList().Single());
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
            var reopened = FFView.RequireClass<VisualElement>(layers.Host(UiLayer.Window), "world-launcher");
            Assert.AreNotSame(sight, reopened);
            Assert.That(FFView.RequireClass<Label>(reopened, "world-launcher-title").text, Is.EqualTo("МОЩНОСТЬ"));
            ui.Dispose();
            ui = null;
            Assert.That(hud.ClassListContains("ff-hud--launcher"), Is.False);
            Assert.That(root.Q(className: "world-launcher"), Is.Null);
        }

        [Test]
        public void DistrictCaptionIgnoresSameDistrictAndResetsBetweenCharacters()
        {
            var session = GameplayUiValidationData.Session();
            session.Relocate(0, 385000, 410000, 0);
            using var controller = new GameplayUiController(new VisualElement(), session, "en", null, null);
            var hud = controller.Hud.View;
            var district = FFView.RequireClass<Label>(hud, "ff-minimap-district");
            Assert.IsNull(hud.Q(className: "world-location-caption"));

            // The past and future versions of Sector V occupy different cells.
            string sector = district.text;
            session.Relocate(0, 632032, 187177, -5500);
            Assert.AreEqual(sector, district.text);
            Assert.IsNull(hud.Q(className: "world-location-caption"));

            session.Relocate(0, 220000, 220000, 0);
            var caption = FFView.RequireClass<Label>(hud, "world-location-caption");
            Assert.AreEqual(DisplayStyle.Flex, caption.style.display.value);
            Assert.AreNotEqual(sector, district.text);
            var next = GameplayUiValidationData.Entry();
            next.CharacterUid++;
            Protocol0104.Write64(next.RawLoadData, 4, next.CharacterUid);
            next.X = 385000;
            next.Y = 410000;
            session.SetWorld(next);
            Assert.AreEqual(DisplayStyle.None, caption.style.display.value);
            Assert.AreEqual(sector, district.text);
        }

        [UnityTest]
        public IEnumerator DistrictCaptionSwingsOnExitAndRestartsForTheNextArea()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var session = GameplayUiValidationData.Session();
            ui = new GameplayUiController(panel.Root, session, "ru", null, null);
            session.Relocate(0, 385000, 410000, 0);
            yield return null;
            session.Relocate(0, 220000, 220000, 0);
            yield return null;
            var caption = FFView.RequireClass<Label>(panel.Root, "world-location-caption");
            Assert.That(caption.pickingMode, Is.EqualTo(PickingMode.Ignore));
            Assert.That(caption.text, Is.EqualTo(CharacterLocations.District(CharacterLocations.Resolve(220000, 220000), "ru")));
            ui.Tick(1, null, false);
            yield return null;
            yield return null;
            AssertDistrictCaption(caption, 1920, 1080);
            var center = caption.worldBound.center;
            SavePreview("district-center-ru");
            ui.Tick(.44f, null, false);
            yield return null;
            yield return null;
            var first = caption.worldBound.center - center;
            SavePreview("district-swing-ru");
            ui.Tick(.3f, null, false);
            yield return null;
            yield return null;
            var second = caption.worldBound.center - center;
            Assert.That(first.x * second.x < 0 || first.y * second.y < 0, "The title must change direction as it leaves.");
            Assert.That(caption.resolvedStyle.opacity, Is.InRange(.1f, .8f));
            SavePreview("district-exit-ru");
            session.Relocate(0, 385000, 410000, 0);
            ui.Tick(.5f, null, false);
            ui.SetLanguage("en");
            ui.Tick(.5f, null, false);
            yield return null;
            yield return null;
            Assert.That(caption.text, Is.EqualTo(CharacterLocations.District(CharacterLocations.Resolve(385000, 410000), "en")));
            AssertDistrictCaption(caption, 1920, 1080);
            Assert.That(caption.resolvedStyle.opacity, Is.EqualTo(1).Within(.01f));
            SavePreview("district-center-en");
            panel.Root.style.width = 1280;
            panel.Root.style.height = 720;
            yield return null;
            ui.Tick(0, null, false);
            yield return null;
            AssertDistrictCaption(caption, 1280, 720);
            ui.Tick(1.01f, null, false);
            yield return null;
            Assert.That(caption.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            ui.SetInteractionSuspended(true);
            session.Relocate(0, 220000, 220000, 0);
            ui.Tick(5, null, true);
            Assert.That(caption.style.display.value, Is.EqualTo(DisplayStyle.None));
            ui.SetInteractionSuspended(false);
            ui.ShowArrivalCaption();
            ui.Tick(1, null, false);
            yield return null;
            yield return null;
            AssertDistrictCaption(caption, 1280, 720);
            Assert.That(caption.text, Is.EqualTo(CharacterLocations.District(CharacterLocations.Resolve(220000, 220000), "en")));
            SavePreview("district-arrival-en");
            session.Relocate(1, 220000, 220000, 0);
            ui.ShowArrivalCaption();
            Assert.That(caption.style.display.value, Is.EqualTo(DisplayStyle.None));
        }

        static void AssertDistrictCaption(Label caption, int width, int height)
        {
            var style = caption.resolvedStyle;
            Assert.That(style.fontSize * style.scale.value.x, Is.EqualTo(16f * height / 681).Within(.1f));
            Assert.That(caption.worldBound.center.x, Is.EqualTo(width * .5f).Within(1));
            Assert.That(caption.worldBound.center.y, Is.EqualTo(height * .25f + 20).Within(1));
        }

        [UnityTest]
        public IEnumerator TutorialExitKeepsTheWrittenWelcomeWithoutVoicingIt()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            yield return ExerciseTutorialExit();
        }

        IEnumerator ExerciseTutorialExit()
        {
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            ui = new GameplayUiController(panel.Root, GameplayUiValidationData.Session(), "ru", null, null);
            var recorded = new System.Collections.Generic.List<int>();
            var voices = new System.Collections.Generic.List<string>();
            ui.FirstUseVoice = cue => { if (cue != null) voices.Add(cue); };
            ui.ConfigureFirstUse(GameplayUiValidationData.Entry(), id =>
            {
                recorded.Add(id);
                return System.Threading.Tasks.Task.CompletedTask;
            });
            ui.WelcomeToWorld(fromTutorial: true);
            ui.Tick(0, null, false);
            Assert.That(recorded, Is.EqualTo(new[] { 46 }));
            Assert.That(voices, Is.Empty);
            var hint = FFView.RequireClass<Label>(panel.Root, "ff-world-welcome-body");
            Assert.That(hint.text, Is.EqualTo(GameplayUiCatalog.Load().FirstUseMessage(46, "ru").message));

            ui.CheckFirstUse(2);
            ui.Tick(16, null, false);
            Assert.That(voices, Is.EqualTo(new[] { GameplayUiCatalog.Load().FirstUseMessage(2, "ru").cue }));
            ui.ConfigureFirstUse(GameplayUiValidationData.Entry(), _ => System.Threading.Tasks.Task.CompletedTask);
            ui.WelcomeToWorld(fromTutorial: false);
            ui.Tick(0, null, false);
            Assert.That(voices.Last(), Is.EqualTo("Computress_FirstUse13"));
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
        public IEnumerator JournalCategoriesAndPrimaryActionFollowServerSelection()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            yield return ExerciseJournalCategories();
        }

        IEnumerator ExerciseJournalCategories()
        {
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var session = GameplayUiValidationData.Session();
            var entry = GameplayUiValidationData.Entry();
            var kinds = new[] { WorldMissionDefinition.WorldEvent, WorldMissionDefinition.Temporary,
                WorldMissionDefinition.Temporary, WorldMissionDefinition.Secret, WorldMissionDefinition.Technical };
            // Exercise the new categories even before their first missions are published in XDT.
            var tasks = WorldMissionCatalog.Load().Tasks
                .Where(rule => rule.MissionType == WorldMissionDefinition.World && rule.IsFirst)
                .GroupBy(rule => rule.MissionId).Select(group => group.First()).Take(kinds.Length).ToArray();
            Assert.That(tasks.Length, Is.EqualTo(kinds.Length));
            try
            {
                for (int i = 0; i < tasks.Length; i++)
                {
                    tasks[i].MissionType = kinds[i];
                    Protocol0104.Write32(entry.RawLoadData, 2032 + i * 52, tasks[i].TaskId);
                }
                Protocol0104.Write32(entry.RawLoadData, 2500, tasks[0].MissionId);
                session.SetWorld(entry);
                ui = new GameplayUiController(panel.Root, session, "ru", null, null);
                var requests = new System.Collections.Generic.List<int>();
                ui.ConfigureMissions(null, null, null, id =>
                {
                    requests.Add(id);
                    return System.Threading.Tasks.Task.CompletedTask;
                });
                Assert.That(ui.Windows.Open(GameplayWindow.Journal), Is.True);
                yield return null;
                var journal = ui.Windows.View;
                VisualElement Group(string role) => FFView.RequireClass<VisualElement>(journal, "ff-tutorial-mission-category--" + role);
                var groups = journal.Query(className: "ff-tutorial-mission-category").ToList();
                CollectionAssert.AreEqual(new[] { "nano", "guide", "world", "event", "temporary", "secret" }.Select(Group), groups);
                CollectionAssert.AreEqual(new[] { "0/1", "0/1", "0/4", "1/12", "2/4", "1/4" },
                    groups.Select(group => FFView.RequireClass<Label>(group, "ff-tutorial-mission-category-count").text));
                foreach (var group in groups)
                    Assert.That(group.Query(className: "ff-journal-empty-slot").ToList().Count,
                        Is.EqualTo(group.Q(className: "ff-mission-row") == null ? 1 : 0));
                Assert.That(journal.Q(className: "ff-tutorial-mission-category--technical"), Is.Null);
                var primary = FFView.RequireClass<Button>(journal, "mission-primary");
                Assert.That(primary.style.display.value, Is.EqualTo(DisplayStyle.None));
                var secret = FFView.RequireClass<Button>(Group("secret"), "ff-select-mission");
                FFView.RequireClass<ScrollView>(journal, "ff-journal-list").ScrollTo(secret);
                Submit(secret);
                yield return null; yield return null;
                Assert.That(requests, Is.Empty);
                Assert.That(primary.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(FFView.RequireClass<Label>(primary, "mission-primary-copy").text, Is.EqualTo("СДЕЛАТЬ ОСНОВНОЙ"));
                SavePreview("journal-types-primary");
                Submit(primary);
                CollectionAssert.AreEqual(new[] { tasks[3].MissionId }, requests);
                Assert.That(session.Snapshot.CurrentMissionId, Is.EqualTo(tasks[0].MissionId));
                Assert.That(session.ApplyFrame(new ProtocolFrame(0x310000ef, ProtocolTravel.Words(tasks[3].MissionId))), Is.True);
                yield return null;
                Assert.That(Group("secret").Q(className: "ff-mission-row--current"), Is.Not.Null);
                Assert.That(primary.style.display.value, Is.EqualTo(DisplayStyle.None));

                ui.CloseWindow();
                ui.ConfigureChatCommands(0, null);
                Assert.That(ui.Windows.Open(GameplayWindow.Journal), Is.True);
                journal = ui.Windows.View;
                yield return null; yield return null;
                var technical = Group("technical");
                Assert.That(FFView.RequireClass<Label>(technical, "ff-tutorial-mission-category-count").text, Is.EqualTo("1"));
                var select = FFView.RequireClass<Button>(technical, "ff-select-mission");
                FFView.RequireClass<ScrollView>(journal, "ff-journal-list").ScrollTo(select);
                Submit(select);
                yield return null; yield return null;
                Assert.That(FFView.RequireClass<Button>(journal, "mission-primary").style.display.value, Is.EqualTo(DisplayStyle.None));
                SavePreview("journal-types-admin");
            }
            finally
            {
                foreach (var task in tasks) task.MissionType = WorldMissionDefinition.World;
            }
        }

        [UnityTest]
        public IEnumerator GamepadCyclesJournalMissionsOnlyInGameplay()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            yield return ExerciseGamepadMissionCycle();
        }

        GameplayUiSession CreateMissionCycleSession(VisualElement root, System.Collections.Generic.List<int> requests)
        {
            var session = GameplayUiValidationData.Session();
            var entry = GameplayUiValidationData.Entry();
            Protocol0104.Write32(entry.RawLoadData, 2032, 586);
            Protocol0104.Write32(entry.RawLoadData, 2032 + 52, 587);
            Protocol0104.Write32(entry.RawLoadData, 2500, 517);
            session.SetWorld(entry);
            ui = new GameplayUiController(root, session, "ru", null, null);
            ui.ConfigureMissions(null, null, null, id =>
            {
                requests.Add(id);
                return System.Threading.Tasks.Task.CompletedTask;
            });
            return session;
        }

        [UnityTest]
        public IEnumerator KeyboardCyclesJournalMissionsOnlyWhenTIsFree()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            yield return ExerciseKeyboardMissionCycle();
        }

        IEnumerator ExerciseKeyboardMissionCycle()
        {
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var requests = new System.Collections.Generic.List<int>();
            var session = CreateMissionCycleSession(panel.Root, requests);
            var keyboard = InputSystem.AddDevice<Keyboard>();

            IEnumerator PressT()
            {
                int frames = 0;
                void AfterInput()
                {
                    if (InputState.currentUpdateType != InputUpdateType.Dynamic || frames >= 2) return;
                    if (frames++ == 0) InputState.Change(keyboard, new KeyboardState(Key.T));
                    ui.Tick(Time.unscaledDeltaTime, null, false);
                    if (frames == 2) InputState.Change(keyboard, new KeyboardState());
                }
                InputSystem.onAfterUpdate += AfterInput;
                try
                {
                    for (int i = 0; i < 30 && frames < 2; i++) yield return null;
                    Assert.That(frames, Is.EqualTo(2));
                }
                finally { InputSystem.onAfterUpdate -= AfterInput; }
                yield return null;
            }

            try
            {
                ui.PresentMap(0);
                yield return null; yield return null;
                Assert.That(ui.TrackedTask.TaskId, Is.EqualTo(586));
                SavePreview("journal-keyboard-before");
                yield return PressT();
                Assert.That(ui.Windows.IsOpen, Is.False);
                CollectionAssert.AreEqual(new[] { 518 }, requests);
                Assert.That(session.Snapshot.CurrentMissionId, Is.EqualTo(517));
                Assert.That(session.ApplyFrame(new ProtocolFrame(0x310000ef, ProtocolTravel.Words(518))), Is.True);
                ui.PresentMap(0);
                yield return null; yield return null;
                Assert.That(ui.TrackedTask.TaskId, Is.EqualTo(587));
                SavePreview("journal-keyboard-after");

                var journal = GameplayInput.Map.FindAction("Journal", true);
                int alternate = journal.GetBindingIndex(new InputBinding { name = "alternate" });
                try
                {
                    journal.ApplyBindingOverride(alternate, "<Keyboard>/t");
                    yield return PressT();
                    Assert.That(ui.Windows.Current, Is.EqualTo(GameplayWindow.Journal));
                }
                finally { journal.RemoveBindingOverride(alternate); }
                yield return PressT();
                Assert.That(ui.Windows.Current, Is.EqualTo(GameplayWindow.Journal));
                CollectionAssert.AreEqual(new[] { 518 }, requests);
                SavePreview("journal-keyboard-open");

                ui.CloseWindow();
                yield return null;
                yield return PressT();
                CollectionAssert.AreEqual(new[] { 518, 517 }, requests);
            }
            finally { InputSystem.RemoveDevice(keyboard); }
        }

        IEnumerator ExerciseGamepadMissionCycle()
        {
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var requests = new System.Collections.Generic.List<int>();
            var session = CreateMissionCycleSession(panel.Root, requests);
            using var navigation = new GamepadNavigation(panel.Root, ui);
            var cycle = new GamepadState(GamepadButton.DpadDown);
            ui.PresentMap(0);
            yield return navigation.Press(new GamepadState(GamepadButton.LeftShoulder));
            Assert.That(requests, Is.Empty);
            Assert.That(ui.TrackedTask.TaskId, Is.EqualTo(586));
            SavePreview("journal-cycle-before");
            yield return navigation.Press(cycle);
            Assert.That(ui.Windows.IsOpen, Is.False);
            CollectionAssert.AreEqual(new[] { 518 }, requests);
            Assert.That(session.Snapshot.CurrentMissionId, Is.EqualTo(517));
            Assert.That(session.ApplyFrame(new ProtocolFrame(0x310000ef, ProtocolTravel.Words(518))), Is.True);
            ui.PresentMap(0);
            yield return null;
            yield return null;
            Assert.That(ui.TrackedTask.TaskId, Is.EqualTo(587));
            SavePreview("journal-cycle-after");
            yield return navigation.Press(new GamepadState(GamepadButton.DpadLeft));
            Assert.That(ui.Windows.Current, Is.EqualTo(GameplayWindow.Journal));
            SavePreview("journal-cycle-open");
            yield return navigation.Press(cycle);
            Assert.That(ui.Windows.Current, Is.EqualTo(GameplayWindow.Journal));
            CollectionAssert.AreEqual(new[] { 518 }, requests);
            ui.CloseWindow();
            yield return null;
            var journal = GameplayInput.Map.FindAction("Journal", true);
            int slot = journal.GetBindingIndex(new InputBinding { name = "pad" });
            try
            {
                journal.ApplyBindingOverride(slot, "<Gamepad>/dpad/down");
                yield return navigation.Press(new GamepadState(GamepadButton.LeftShoulder, GamepadButton.DpadDown));
                Assert.That(ui.Windows.IsOpen, Is.False, "LB + down is reserved for zoom.");
                yield return navigation.Press(cycle);
                Assert.That(ui.Windows.Current, Is.EqualTo(GameplayWindow.Journal));
                CollectionAssert.AreEqual(new[] { 518 }, requests);
            }
            finally { journal.RemoveBindingOverride(slot); }
        }

        [UnityTest]
        public IEnumerator JournalGamepadDoubleSubmitTracksOnlyTheSameActiveMission()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            yield return ExerciseJournalDoubleSubmit();
        }

        [UnityTest]
        public IEnumerator JournalMouseDoubleClickTracksOnlyTheSameActiveMission()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            yield return ExerciseJournalDoubleSubmit(mouse: true);
        }

        IEnumerator ExerciseJournalDoubleSubmit(bool mouse = false)
        {
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var session = GameplayUiValidationData.Session();
            var entry = GameplayUiValidationData.Entry();
            var rules = WorldMissionCatalog.Load();
            int current = rules.Find(467).MissionId, other = rules.Find(613).MissionId;
            Protocol0104.Write32(entry.RawLoadData, 2032, 467);
            Protocol0104.Write32(entry.RawLoadData, 2032 + 52, 613);
            Protocol0104.Write32(entry.RawLoadData, 2500, current);
            session.SetWorld(entry);
            ui = new GameplayUiController(panel.Root, session, "ru", null, null);
            var requests = new System.Collections.Generic.List<int>();
            ui.ConfigureMissions(null, null, null, id =>
            {
                requests.Add(id);
                return System.Threading.Tasks.Task.CompletedTask;
            });
            Assert.That(ui.Windows.Open(GameplayWindow.Journal), Is.True);
            yield return null;
            var journal = ui.Windows.View;
            var first = FFView.RequireClass<VisualElement>(journal, "ff-mission-row--current");
            var second = journal.Query<VisualElement>(className: "ff-mission-row").ToList().Single(row => row != first);
            var host = new GameObject("Journal gamepad input");
            host.SetActive(false);
            try
            {
                var frontend = host.AddComponent<FrontendController>();
                var submit = typeof(FrontendController).GetMethod("SubmitPadControl",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                void Press(VisualElement row, int count = 1)
                {
                    var button = FFView.RequireClass<Button>(row, "ff-select-mission");
                    if (!mouse)
                    {
                        submit.Invoke(frontend, new object[] { button });
                        return;
                    }
                    var point = button.worldBound.center;
                    var input = new Event { button = 0, mousePosition = point, clickCount = count, type = EventType.MouseDown };
                    using (var down = PointerDownEvent.GetPooled(input))
                    {
                        down.target = button;
                        button.SendEvent(down);
                    }
                    input.type = EventType.MouseUp;
                    using var up = PointerUpEvent.GetPooled(input);
                    up.target = button;
                    button.SendEvent(up);
                }
                Press(second);
                Press(first);
                Press(second, 2);
                Assert.That(second.ClassListContains("ff-mission-row--selected"), Is.True);
                Assert.That(requests, Is.Empty);
                if (mouse)
                {
                    Press(second);
                    yield return null;
                    Assert.That(requests, Is.Empty);
                }
                Press(second, 2);
                CollectionAssert.AreEqual(new[] { other }, requests);
                Assert.That(session.Snapshot.CurrentMissionId, Is.EqualTo(current));
                Assert.That(session.ApplyFrame(new ProtocolFrame(0x310000ef, ProtocolTravel.Words(other))), Is.True);
                Assert.That(session.Snapshot.CurrentMissionId, Is.EqualTo(other));
                yield return null;
                var tracked = FFView.RequireClass<VisualElement>(journal, "ff-mission-row--current");
                Press(tracked);
                Press(tracked, 2);
                Assert.That(requests.Count, Is.EqualTo(1));
                SavePreview(mouse ? "journal-mouse-tracked" : "journal-gamepad-tracked");
            }
            finally { Object.DestroyImmediate(host); }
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
        public IEnumerator NanoComGamepadOpensOnMapAndSwitchesColumns()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var session = GameplayUiValidationData.Session();
            using var client = new FusionClient();
            ui = new GameplayUiController(panel.Root, session, "ru", null, null);
            ui.ConfigureTravel(client, default, GameplayUiValidationData.Entry());
            session.SetLocalPosition(new Vector3(4096, 0, 4096));
            using var navigation = new GamepadNavigation(panel.Root, ui);
            yield return null;
            yield return navigation.Press(new GamepadState(GamepadButton.Start));
            Assert.AreEqual(GameplayWindow.NanoCom, ui.Windows.Current);
            yield return WaitForGameTime(.7f);
            navigation.Tick();
            yield return null;
            yield return null;
            var map = GameplayNanoComView.Action(ui.Windows.View, "map");
            var frame = panel.Root.Q("gamepad-focus-frame");
            AssertPadFocus(frame, map);
            SavePreview("nanocom-gamepad-map");
            yield return navigation.Press(new GamepadState(GamepadButton.LeftShoulder));
            Assert.True(panel.Root.Q("gamepad-focus-frame").parent.parent.ClassListContains("nanocom-shortcuts"));
            SavePreview("nanocom-gamepad-left");
            yield return navigation.Press(new GamepadState(GamepadButton.RightShoulder));
            Assert.That(frame.parent, Is.SameAs(map));
            SavePreview("nanocom-gamepad-right");
        }

        static void AssertPadFocus(VisualElement frame, VisualElement control)
        {
            Assert.That(frame?.parent, Is.SameAs(control));
            Assert.That(frame.pickingMode, Is.EqualTo(PickingMode.Ignore));
            Assert.That(frame.resolvedStyle.position, Is.EqualTo(Position.Absolute));
            Assert.That(frame.resolvedStyle.borderTopWidth, Is.EqualTo(2));
            Assert.That(frame.resolvedStyle.borderTopLeftRadius, Is.EqualTo(6));
            Assert.That((Color32)frame.resolvedStyle.borderTopColor, Is.EqualTo(new Color32(255, 235, 65, 255)));
            Assert.That(frame.resolvedStyle.backgroundColor.a, Is.EqualTo(.1f).Within(.005f));
        }

        sealed class GamepadNavigation : System.IDisposable
        {
            readonly GameObject host = new("Gamepad navigation test");
            readonly Gamepad pad;
            readonly FrontendController controller;
            readonly GameplayUiController ui;
            readonly System.Reflection.MethodInfo navigate;

            public GamepadNavigation(VisualElement root, GameplayUiController ui)
            {
                this.ui = ui;
                host.SetActive(false);
                controller = host.AddComponent<FrontendController>();
                const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                typeof(FrontendController).GetProperty("Root").SetValue(controller, root);
                typeof(FrontendController).GetField("gameplayUi", flags).SetValue(controller, ui);
                navigate = typeof(FrontendController).GetMethod("TickGamepadNavigation", flags);
                pad = InputSystem.AddDevice<Gamepad>();
            }

            public void Tick()
            {
                ui.Tick(Time.unscaledDeltaTime, null, false);
                navigate.Invoke(controller, null);
            }

            public IEnumerator Press(GamepadState state)
            {
                bool handled = false;
                void AfterInput()
                {
                    if (handled || InputState.currentUpdateType != InputUpdateType.Dynamic || !pad.wasUpdatedThisFrame) return;
                    handled = true;
                    Tick();
                }
                InputSystem.onAfterUpdate += AfterInput;
                try
                {
                    InputSystem.QueueStateEvent(pad, state);
                    for (int i = 0; i < 30 && !handled; i++) yield return null;
                    Assert.That(handled, Is.True);
                }
                finally
                {
                    InputSystem.onAfterUpdate -= AfterInput;
                    InputSystem.QueueStateEvent(pad, new GamepadState());
                }
                yield return null;
                yield return null;
            }

            public void Dispose()
            {
                InputSystem.RemoveDevice(pad);
                Object.DestroyImmediate(host);
            }
        }

        [UnityTest]
        public IEnumerator RecallPointReportsMissingPowerAndConfirmedRegistration()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            foreach (uint reply in new[] { 0u, ProtocolRecall.Success, ProtocolRecall.Fail })
            {
                using var client = new FusionClient();
                var session = GameplayUiValidationData.Session();
                var entry = GameplayUiValidationData.Entry();
                entry.MapNumber = 75;
                var bytes = entry.RawLoadData;
                Protocol0104.Write16(bytes, 1444 + 9 * 6, 9);
                Protocol0104.Write16(bytes, 1446 + 9 * 6, 25);
                if (reply != 0) Protocol0104.Write16(bytes, 1666 + 2, 9);
                session.SetWorld(entry);
                ui = new GameplayUiController(panel.Root, session, "ru", null, null);
                ui.ConfigureTravel(client, default, entry);
                var npc = new WorldEntity { Kind = WorldEntityKind.Npc, Id = 569, Hp = 1, NpcType = 1386 };
                var definition = WorldNpcCatalog.Load().Find(npc.NpcType);
                if (reply == 0) Assert.True(ui.OpenNpcTravel(npc, definition));
                else
                {
                    // Simulate an in-flight registration without opening a network connection.
                    const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                    typeof(GameplayUiController).GetField("travelNpc", flags).SetValue(ui, npc);
                    var request = ui.BeginTravel(ProtocolRecall.Success, () => System.Threading.Tasks.Task.CompletedTask);
                    Assert.True(request.IsCompletedSuccessfully);
                    Assert.True(ui.OpenNpcTravel(npc, definition));
                    Assert.True(ui.TravelBusy);
                    Assert.False(ui.Windows.IsOpen);
                    ui.ReceiveTravel(new ProtocolFrame(reply, reply == ProtocolRecall.Success
                        ? ProtocolTravel.Words(npc.Id, 0, 0, 0) : ProtocolTravel.Words(1)));
                }
                Assert.False(ui.TravelBusy);
                Assert.False(ui.Windows.IsOpen);
                yield return WaitForGameTime(.75f);
                var card = panel.Root.Q<NanoComMessageCard>();
                Assert.NotNull(card);
                var (key, preview) = reply switch
                {
                    ProtocolRecall.Success => ("ui.nano.recall.registered", "recall-registered"),
                    ProtocolRecall.Fail => ("ui.nano.recall.registration_failed", "recall-refused"),
                    _ => ("ui.nano.recall.no_nano", "recall-no-nano")
                };
                Assert.AreEqual(LocalizationCatalog.Lookup(key, "ru"), card.Body.text);
                SavePreview(preview);
                if (reply == ProtocolRecall.Success)
                {
                    Assert.True(ui.OpenNpcTravel(npc, definition));
                    Assert.False(ui.TravelBusy);
                    Assert.False(ui.Windows.IsOpen);
                }
                ui.Dispose();
                ui = null;
            }
        }

        [UnityTest]
        public IEnumerator TechSquareMapsFollowTheChapterAtTheSameCoordinates()
        {
            yield return new EnterPlayMode();
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var preload = GameplayMinimap.PreloadTilesAsync(Tutorial.TutorialController.StartPosition, default);
            while (!preload.IsCompleted) yield return null;
            preload.GetAwaiter().GetResult();
            var entry = GameplayUiValidationData.Entry();
            var session = GameplayUiValidationData.Session();
            var position = Tutorial.TutorialController.StartPosition;
            entry.RawLoadData[81] = 0;
            session.SetWorld(entry);
            session.SetLocalPosition(position);
            ui = new GameplayUiController(panel.Root, session, "ru", null, null);
            var disk = new GameplayMinimap(panel.Root, "tutorial", "Сквер технологий", tutorial: true);
            GameplayMinimap.Layout(disk.View, target.width, target.height);
            disk.Update(position, 8, 0, 270, 270);
            foreach (bool tutorial in new[] { true, false })
            {
                if (!tutorial)
                {
                    disk.View.RemoveFromHierarchy();
                    entry.RawLoadData[81] = 1;
                    session.SetWorld(entry);
                    session.SetLocalPosition(position);
                }
                Assert.AreEqual(tutorial, session.Snapshot.IsTutorial);
                ui.PresentMap(270);
                Assert.True(ui.Windows.Open(GameplayWindow.Map));
                var map = FFView.RequireClass<Image>(ui.Windows.View, "ff-world-map-image");
                yield return WaitForGameTime(.5f);
                Assert.True(map.uv.Contains(new Vector2(position.x, position.z) / 8192));
                SavePreview(tutorial ? "tech-square-tutorial" : "tech-square-flooded");
                if (tutorial)
                {
                    var south = Tutorial.TutorialController.ToWorld(768, 0, 1024);
                    Assert.True(map.uv.Contains(new Vector2(south.x, south.z) / 8192));
                    var closeCenter = map.uv.center;
                    Submit(FFView.RequireClass<Button>(ui.Windows.View, "ff-world-map-world-view"));
                    yield return WaitForGameTime(.5f);
                    Assert.That(Vector2.Distance(closeCenter, map.uv.center) * 8192, Is.LessThan(1),
                        "Switching scale should not move the district under the player pin.");
                    SavePreview("tech-square-approach");
                }
                else
                {
                    var overview = map.image;
                    Submit(FFView.RequireClass<Button>(ui.Windows.View, "ff-world-map-my-view"));
                    yield return WaitForGameTime(.5f);
                    Assert.AreNotSame(overview, map.image);
                    var hull = new Vector2(5658, 336) / 8192;
                    Assert.True(map.uv.Contains(hull));
                    SavePreview("tech-square-detail");
                }
                ui.Windows.Close();
                yield return null;
            }
            session.SetLocalPosition(new Vector3(5730, -96, 305));
            ui.PresentMap(270);
            yield return WaitForGameTime(.5f);
            SavePreview("tech-square-minimap");
        }

        [UnityTest]
        public IEnumerator WorldMapWooshFilterUsesTheSameSymbolForAllOperators()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            foreach (string locale in new[] { "ru", "en" })
            {
                var session = GameplayUiValidationData.Session();
                session.SetLocalPosition(new Vector3(4096, 0, 4096));
                ui = new GameplayUiController(panel.Root, session, locale, null, null);
                ui.ReceiveMapPresence(new ProtocolFrame(0x31000137, ProtocolTravel.Words(1, 4, 973, 974, 975, 976)));
                ui.ReceiveMapPresence(new ProtocolFrame(0x3100013b, ProtocolTravel.Words(3, 4,
                    1, 973, 450632, 346414, -5200, 2, 974, 213003, 107143, -5695,
                    3, 975, 634236, 552730, -7982, 4, 976, 491439, 726842, -8394)));
                ui.PresentMap(0);
                Assert.True(ui.Windows.Open(GameplayWindow.Map));
                yield return null; yield return null;
                var texture = FFWidgets.Texture("ui/en/world-map/markers/map_icon_woosh");
                Assert.True(texture);
                var filter = ui.Windows.View.Query<Button>(className: "ff-world-map-filter").ToList()
                    .Single(b => b.Q<Image>(className: "ff-world-map-filter-icon").image == texture);
                static int Visible(VisualElement view, Texture2D icon) =>
                    view.Query<Image>(className: "ff-world-map-npc-marker").ToList()
                        .Count(m => m.image == icon && m.resolvedStyle.display != DisplayStyle.None);
                Assert.AreEqual(4, Visible(ui.Windows.View, texture));
                SavePreview("woosh-" + locale);
                Submit(filter);
                yield return null; yield return null;
                Assert.AreEqual(0, Visible(ui.Windows.View, texture));
                SavePreview("woosh-hidden-" + locale);
                Submit(filter);
                yield return null; yield return null;
                Assert.AreEqual(4, Visible(ui.Windows.View, texture));
                ui.Windows.Close();
                Assert.True(ui.Windows.Open(GameplayWindow.Map));
                yield return null; yield return null;
                Assert.AreEqual(4, Visible(ui.Windows.View, texture));
                SavePreview("woosh-reopened-" + locale);
                ui.Dispose();
                ui = null;
            }
        }

        [UnityTest]
        public IEnumerator WorldMapUpdatesTheNumberWhenOneObjectiveRemains()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var session = GameplayUiValidationData.Session();
            var task = WorldMissionCatalog.Load().Find(5143);
            var entry = GameplayUiValidationData.Entry();
            Protocol0104.Write32(entry.RawLoadData, 2032, task.TaskId);
            Protocol0104.Write32(entry.RawLoadData, 2500, task.MissionId);
            for (int i = 0; i < 3; i++)
            {
                Protocol0104.Write32(entry.RawLoadData, 2036 + i * 4, task.KillTypes[i]);
                Protocol0104.Write32(entry.RawLoadData, 2048 + i * 4, i < 2 ? 1 : 0);
            }
            session.SetWorld(entry);
            session.SetLocalPosition(WorldCoordinates.FromServer(220000, 640000, 0));
            ui = new GameplayUiController(panel.Root, session, "ru", null, null);
            ui.ReceiveMapPresence(new ProtocolFrame(0x3100013b, ProtocolTravel.Words(3, 2,
                1, task.KillTypes[0], 255000, 650000, 0,
                2, task.KillTypes[1], 270000, 650000, 0)));
            ui.PresentMap(0);
            Assert.True(ui.Windows.Open(GameplayWindow.Map));
            yield return null; yield return null;
            var marker = ui.Windows.View.Query<Image>(className: "ff-world-map-marker").ToList()
                .Single(m => m.userData is -2);
            Assert.AreSame(FFWidgets.Texture("ui/en/world-map/markers/map_icon_02"), marker.image);
            SavePreview("map-two-objectives");
            Assert.True(session.ApplyFrame(new ProtocolFrame(0x31000034, ProtocolTravel.Words(task.KillTypes[0]))));
            ui.PresentMap(0);
            yield return null; yield return null;
            Assert.AreSame(FFWidgets.Texture(GameplayMinimap.Art + "map_icon_02"), marker.image);
            SavePreview("map-single-objective");
        }

        [UnityTest]
        public IEnumerator WorldMapGamepadControlsCursorPanZoomAndWaypoints()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            yield return ExerciseWorldMapGamepad();
        }

        IEnumerator ExerciseWorldMapGamepad()
        {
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
                var tooltip = FFView.RequireClass<VisualElement>(root, "ff-world-map-tooltip");
                var caption = FFView.RequireClass<Label>(tooltip, "ff-world-map-tooltip-caption");
                Assert.That(tooltip.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(caption.text, Is.Not.Empty.And.EqualTo(waypoint.tooltip));
                SavePreview("gamepad-map-waypoint");
                ui.HidePadMapCursor();
                yield return null;
                Assert.That(tooltip.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
                yield return Navigate(new GamepadState { leftStick = Vector2.left }, .1f);
                yield return Navigate(new GamepadState { leftStick = Vector2.right }, .1f);
                Assert.That(tooltip.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(caption.text, Is.EqualTo(waypoint.tooltip));
                yield return Navigate(new GamepadState(GamepadButton.South));
                Assert.That(waypoint.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
                SavePreview("gamepad-map-removed");
                yield return Navigate(new GamepadState(GamepadButton.West));
                Assert.That(waypoint.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
                SavePreview("gamepad-map-x-waypoint");
                yield return Navigate(new GamepadState(GamepadButton.West));
                Assert.That(waypoint.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));

                var filter = root.Query<Button>(className: "ff-world-map-filter").ToList()[3];
                bool enabled = filter.ClassListContains("ff-world-map-filter-enabled");
                var viewport = map.parent;
                var travel = viewport.WorldToLocal(filter.worldBound.center) - viewport.WorldToLocal(cursor.worldBound.center);
                yield return Navigate(new GamepadState { leftStick = Vector2.up }, -travel.y / 360);
                yield return Navigate(new GamepadState { leftStick = travel.x > 0 ? Vector2.right : Vector2.left }, Mathf.Abs(travel.x) / 360);
                Assert.That(root.panel.Pick(cursor.worldBound.center), Is.SameAs(filter));
                yield return Navigate(new GamepadState(GamepadButton.West));
                Assert.That(filter.ClassListContains("ff-world-map-filter-enabled"), Is.EqualTo(enabled));
                yield return Navigate(new GamepadState(GamepadButton.South));
                Assert.That(filter.ClassListContains("ff-world-map-filter-enabled"), Is.EqualTo(!enabled));
                Assert.That(waypoint.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
                SavePreview("gamepad-map-filter");
                yield return Navigate(new GamepadState(GamepadButton.South));
                yield return Navigate(new GamepadState { leftStick = Vector2.down }, -travel.y / 360);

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
                // Read button edges in the same player update that processed the event.
                bool? handled = null;
                void AfterInput()
                {
                    if (handled.HasValue || InputState.currentUpdateType != InputUpdateType.Dynamic || !pad.wasUpdatedThisFrame) return;
                    handled = ui.NavigateMap(pad, dt, Submit);
                }
                InputSystem.onAfterUpdate += AfterInput;
                try
                {
                    InputSystem.QueueStateEvent(pad, state);
                    for (int i = 0; i < 30 && !handled.HasValue; i++) yield return null;
                    Assert.That(handled.HasValue, Is.True, "No gamepad event in the player input update.");
                    Assert.That(handled.Value, Is.True);
                }
                finally
                {
                    InputSystem.onAfterUpdate -= AfterInput;
                    InputSystem.QueueStateEvent(pad, new GamepadState());
                }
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
                var clock = FFView.RequireClass<Label>(ui.Windows.View, "ff-world-map-clock");
                var viewport = FFView.RequireClass<VisualElement>(ui.Windows.View, "ff-world-map-viewport");
                Assert.That(clock.text, Does.Match(@"^12:[0-5][0-9]$"));
                Assert.That(clock.worldBound.xMin, Is.GreaterThan(viewport.worldBound.center.x));
                Assert.That(clock.worldBound.yMin, Is.GreaterThan(viewport.worldBound.center.y));
                Assert.That(viewport.worldBound.Contains(clock.worldBound.max), Is.True);
                Assert.That(clock.pickingMode, Is.EqualTo(PickingMode.Ignore));
                AssertFits(clock);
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
            map.SetFaceVisible(false);
            yield return null; yield return null;
            void ExpectFrame(string kind, string file)
            {
                var art = message.Q(className: "nanocom-message-frame-" + kind).resolvedStyle.backgroundImage;
                Assert.That(AssetDatabase.GetAssetPath(art.texture ? (Object)art.texture : art.sprite), Does.EndWith("/" + file + ".png"));
            }
            ExpectFrame("npc", "nanocom_message_npc_nominimap");
            SavePreview("nanocom-npc-no-map");
            message.RemoveFromHierarchy();
            message = GameplayNanoComMessage.Create(map, "Миссия Нано", "Время получить нового Нано!",
                GameplayNanoComMessage.NanoFrame, GameplayUiCatalog.Load().Nano(1).IconAddress);
            GameplayNanoComMessage.Place(message, GameplayNanoComMessage.RevealSeconds);
            yield return null; yield return null;
            ExpectFrame("nano", "nanocom_message_nano_nominimap");
            SavePreview("nanocom-nano-no-map");
            map.SetFaceVisible(true);
            yield return null; yield return null;
            ExpectFrame("nano", "nanocom_message_nano");
            SavePreview("nanocom-nano-map");
            message.RemoveFromHierarchy();
            yield return null;
            yield return null;
            var background = clock.resolvedStyle.backgroundImage;
            Assert.AreEqual(FFWidgets.Texture(GameplayMinimap.Art + "pingbar_bg"),
                background.sprite ? background.sprite.texture : background.texture);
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
        public IEnumerator PortalConfirmationCanBeDeclinedAndRetriedDuringARace()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            yield return ExerciseRacePortalConfirmation();
        }

        IEnumerator ExerciseRacePortalConfirmation()
        {
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var root = panel.Root;
            using var client = new FusionClient();
            var session = GameplayUiValidationData.Session();
            session.Relocate(75, 129579, 236387, -13902);
            ui = new GameplayUiController(root, session, "ru", null, null);
            ui.ConfigureTravel(client, default, GameplayUiValidationData.Entry());
            typeof(GameplayUiController).GetField("racePending", System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.Instance).SetValue(ui, 0x310000a4u);
            ui.ReceiveRace(new ProtocolFrame(0x310000a4, ProtocolTravel.Words(0, 0, 120)));
            int attempts = 0;
            var portal = new WorldEntity { Kind = WorldEntityKind.Npc, NpcType = 1735, Id = 34, Hp = 1 };
            ui.SyncWarpPosition = (npc, _) =>
            {
                Assert.That(npc, Is.SameAs(portal));
                attempts++;
                return System.Threading.Tasks.Task.FromResult(false);
            };
            Assert.That(ui.OpenNpcTravel(portal, WorldNpcCatalog.Load().Find(portal.NpcType)), Is.True);
            yield return new WaitForSecondsRealtime(.8f);
            var warp = ui.Windows.View.Q<Button>("npc-warp-152");
            Assert.That(warp.enabledInHierarchy, Is.True);
            Assert.That(root.Q(className: "world-speech--ordinary"), Is.Null);
            SavePreview("race-portal-ru");
            Submit(warp);
            yield return null;
            yield return null;
            var confirm = FFView.RequireClass<Button>(root, "gameplay-prompt-confirm");
            Assert.That(root.panel.Pick(confirm.worldBound.center), Is.SameAs(confirm));
            SavePreview("race-exit-ru");
            Submit(FFView.RequireClass<Button>(root, "gameplay-prompt-cancel"));
            Assert.That(attempts, Is.Zero);
            foreach (var key in new[] { KeyCode.Return, KeyCode.KeypadEnter, KeyCode.None })
            {
                Submit(warp);
                yield return null;
                var dialog = FFView.RequireClass<VisualElement>(root, "gameplay-prompt");
                Assert.That(root.focusController.focusedElement, Is.SameAs(dialog));
                int before = attempts;
                using EventBase evt = key == KeyCode.None ? NavigationSubmitEvent.GetPooled() :
                    KeyDownEvent.GetPooled(new Event { type = EventType.KeyDown, keyCode = key });
                evt.target = dialog;
                dialog.SendEvent(evt);
                Assert.That(attempts, Is.EqualTo(before + 1));
                Assert.That(ui.TravelBusy, Is.False);
                Assert.That(ui.Windows.Current, Is.EqualTo(GameplayWindow.Travel));
                Assert.That(root.Q(className: "ff-race-hud"), Is.Not.Null);
            }
            ui.ReceiveTravel(new ProtocolFrame(ProtocolTravel.WarpOk, ProtocolTravel.Words(129979, 242349, -4604, 4, -1, 0, 0, 0, 0)));
            Assert.That(root.Q(className: "ff-race-hud"), Is.Null);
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

            var timer = FFView.InstantiateRoot("ui/views/Retrobution/RaceHud");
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
                    map.SetFaceVisible(false);
                    yield return null; yield return null;
                    Assert.That(objective.worldBound.yMin, Is.GreaterThan(message.worldBound.yMax));
                    Assert.That(timer.worldBound.yMin, Is.GreaterThan(objective.worldBound.yMax));
                    SavePreview("nanocom-objective-no-minimap-" + locale + "-" + size.x);
                    map.SetFaceVisible(true);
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
            var badge = FFView.RequireClass<Label>(ui.Windows.View, "nanocom-mail-alert");
            Assert.That(badge.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            ui.ReceiveSocial(new ProtocolFrame(ProtocolMail.New, ProtocolTravel.Words(1)));
            ui.Tick(0, null, false);
            yield return null; yield return null;
            Assert.That(badge.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            SavePreview("nanocom-unread-ru");
            var pixels = ReadTargetPixels();
            var rect = badge.worldBound;
            int pixelRow = target.height - 1 - Mathf.FloorToInt(rect.center.y);
            var pixel = pixels[pixelRow * target.width + Mathf.FloorToInt(rect.xMin + rect.width * .25f)];
            Assert.Greater(pixel.r, pixel.b + 30, "The NanoCom drawer must not clip the unread badge.");
            ui.ReceiveSocial(new ProtocolFrame(ProtocolMail.New, ProtocolTravel.Words(0)));
            ui.Tick(0, null, false);
            yield return null; yield return null;
            Assert.That(badge.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            var guide = FFView.RequireClass<Button>(ui.Windows.View, "nanocom-action-guide");
            Submit(guide);
            Assert.That(root.Q(className: "game-guide"), Is.Not.Null);
            var database = root.Query<Button>(className: "database-tab").ToList();
            Assert.AreEqual(6, database.Count);
            yield return null; yield return null;
            using (var navigation = new GamepadNavigation(root, ui))
            {
                yield return navigation.Press(new GamepadState(GamepadButton.RightShoulder));
                Assert.True(database[0].ClassListContains("selected"));
                yield return navigation.Press(new GamepadState(GamepadButton.LeftShoulder));
                Assert.True(database[5].ClassListContains("selected"));
            }
            for (int index = 0; index < database.Count; index++)
            {
                Submit(database[index]);
                yield return null; yield return null;
                Assert.True(database[index].ClassListContains("selected"));
                Assert.That(root.Q(className: "database-lessons").resolvedStyle.display,
                    Is.EqualTo(index == 5 ? DisplayStyle.Flex : DisplayStyle.None));
                if (index == 0 || index == 5) SavePreview("database-ru-" + index);
            }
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
            session.Inventory.SetItemMover((from, source, to, destination) =>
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
            session.ApplyFrame(GameplayUiValidationData.MoveAcknowledgement());
            yield return null; yield return null;
            Assert.That(session.Snapshot.Inventory[0].IsEmpty, Is.True);
            Assert.That(session.Snapshot.Inventory[1].ItemId, Is.EqualTo(1));
            SavePreview("drag-released");
        }

        [TestCase("ru")]
        [TestCase("en")]
        public void TutorialFusionDeathUsesThePublishedTake(string language)
        {
            var fusion = WorldNpcCatalog.Load().Find(2678);
            Assert.AreEqual("audio/voice/en/fusionbuttercup/death",
                RetrobutionAudioController.VoiceAddress(fusion.VoiceOwner, "Death", language, false));
        }

        [Test]
        public void CompassAndEggUseWorldAndServerUnits()
        {
            Assert.That(GameplayCompass.InRange(150 * 150, true, offer: true), Is.True);
            Assert.That(GameplayCompass.InRange(150 * 150 + 1, true, offer: true), Is.False);
            Assert.That(GameplayCompass.InRange(150 * 150, true), Is.True);
            Assert.That(GameplayCompass.InRange(150 * 150 + 1, true), Is.True);
            Assert.That(GameplayCompass.InRange(8000 * 8000, true), Is.True);
            Assert.That(GameplayCompass.InRange(70 * 70, false), Is.True);
            Assert.That(GameplayCompass.InRange(70 * 70 + 1, false), Is.False);
            Assert.That(GameplayCompass.Project(359, 1), Is.GreaterThan(GameplayCompass.Project(359, 359)));
            Assert.That(GameplayCompass.Project(45, 0), Is.EqualTo(1).Within(.01f));
            Assert.That(GameplayCompass.Project(45, 90), Is.EqualTo(229).Within(.01f));
            Assert.That(GameplayMinimap.WrapDistrict("Сектор В"), Is.EqualTo("Сектор В"));
            Assert.That(GameplayMinimap.WrapDistrict("СЕКТОР В"), Is.EqualTo("СЕКТОР В"));
            Assert.That(GameplayMinimap.WrapDistrict("Sector V"), Is.EqualTo("Sector V"));
            Assert.That(GameplayMinimap.WrapDistrict("Peach Creek"), Is.EqualTo("Peach\nCreek"));
            Assert.That(GameplayMinimap.WrapDistrict("Peach Creek Commons"), Is.EqualTo("Peach Creek Commons"));
            var buffs = new BuffState();
            buffs.Apply(new BuffUpdate { Id = 3, Operation = 1, Condition = 4, Source = BuffState.EggSource,
                DurationMilliseconds = 60000, RemainingMilliseconds = 45000 }, 2);
            Assert.That(buffs.EggFraction(3, 17), Is.EqualTo(.5f));
            Assert.That(buffs.EggFraction(3, 49), Is.Zero);
            buffs.Apply(new BuffUpdate { Id = 3, Operation = 3, Condition = 4, Source = 1,
                DurationMilliseconds = 60000, RemainingMilliseconds = 60000 }, 49);
            Assert.That(buffs.EggFraction(3, 49), Is.Null);
        }

        [UnityTest]
        public IEnumerator AutomaticHudFadesIndependentlyAndHonoursChatPrivacy()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            yield return ExerciseAutomaticHud();
        }

        IEnumerator ExerciseAutomaticHud()
        {
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var root = panel.Root;
            var session = GameplayUiValidationData.Session();
            var entry = GameplayUiValidationData.Entry();
            var mission = WorldMissionCatalog.Load().Tasks.First(rule => rule.MissionId > 0 &&
                rule.MissionType == WorldMissionDefinition.World && rule.KillTypes[0] > 0 && rule.KillCounts[0] > 1);
            Protocol0104.Write32(entry.RawLoadData, 2032, mission.TaskId);
            Protocol0104.Write32(entry.RawLoadData, 2036, mission.KillTypes[0]);
            Protocol0104.Write32(entry.RawLoadData, 2048, mission.KillCounts[0]);
            Protocol0104.Write32(entry.RawLoadData, 2500, mission.MissionId);
            entry.Hp = 750;
            session.SetWorld(entry);
            ui = new GameplayUiController(root, session, "ru", () => { }, () => { });
            GameplayUiValidationData.PopulateContacts(ui);
            var options = SettingsPreferences.Defaults();
            foreach (string key in new[] { "objective_auto", "nano_hud_auto", "player_status_auto" })
                options["display"][key] = true;
            options["chat"]["show_in_game"] = false;
            ui.ApplyDisplayPreferences(options);
            var card = root.Q(className: "ff-status-details");
            var objective = root.Q(className: "ff-current-objective");
            var nano = ui.NanoHud.View;
            var chat = root.Q(className: "ff-chat-window");
            void Step(float time, float? metres = null, bool talking = false) =>
                ui.TickHudVisibility(time, metres.HasValue ? Vector3.forward * metres.Value : null, talking);

            Step(6);
            Step(6, talking: true);
            Assert.That(card.style.opacity.value, Is.Zero, "Exactly 75% is healthy.");
            Assert.That(nano.style.opacity.value, Is.Zero);
            Assert.That(objective.style.opacity.value, Is.EqualTo(1));
            session.ApplyFrame(new ProtocolFrame(0x31000034, ProtocolTravel.Words(-1)));
            Step(4.1f);
            Assert.That(objective.style.opacity.value, Is.EqualTo(.5f).Within(.01f), "Unrelated kills do not reset the timer.");
            Step(.2f);
            Assert.That(objective.style.display.value, Is.EqualTo(DisplayStyle.None));
            Step(.2f, 30);
            Assert.That(objective.style.opacity.value, Is.EqualTo(1));
            Step(.2f, 30.01f);
            Assert.That(objective.style.opacity.value, Is.Zero);
            yield return null; yield return null;
            SavePreview("hud-auto-idle");

            ui.WelcomeToWorld(false);
            Step(4.99f, talking: true);
            Assert.AreEqual(1f, objective.style.opacity.value);
            yield return null; yield return null;
            SavePreview("hud-login-objective");
            Step(.11f, talking: true);
            Assert.That(objective.style.opacity.value, Is.EqualTo(.5f).Within(.01f));
            Step(.2f, talking: true);
            Assert.AreEqual(DisplayStyle.None, objective.style.display.value);
            yield return null; yield return null;
            SavePreview("hud-login-objective-hidden");

            session.ApplyFrame(new ProtocolFrame(0x31000034, ProtocolTravel.Words(mission.KillTypes[0])));
            session.SetTutorialHealth(749, 1000);
            ui.ShowNanoCooldown(2, .4f);
            Step(.1f);
            foreach (var view in new[] { objective, card, nano })
                Assert.That(view.style.opacity.value, Is.EqualTo(.5f).Within(.01f), view.name);
            Step(.2f);
            yield return null; yield return null;
            Assert.That(root.Q("hud-hp").resolvedStyle.width, Is.EqualTo(186 * .749f).Within(1));
            SavePreview("hud-auto-active");
            Step(11);
            Assert.That(objective.style.opacity.value, Is.Zero);
            Assert.That(card.style.opacity.value, Is.EqualTo(1));
            Assert.That(nano.style.opacity.value, Is.EqualTo(1));
            session.SetTutorialHealth(750, 1000);
            ui.ShowNanoCooldown(2, 0);
            Step(9.9f);
            Assert.That(card.style.opacity.value, Is.EqualTo(1));
            ui.NanoPotionConsumed();
            Step(.5f);
            Assert.That(card.style.opacity.value, Is.Zero);
            Assert.That(nano.style.opacity.value, Is.EqualTo(1));
            Step(10);
            Assert.That(nano.style.opacity.value, Is.Zero);

            void Tell(long sender)
            {
                var packet = new byte[276];
                Protocol0104.Write64(packet, 0, sender);
                Protocol0104.Write64(packet, 8, sender == 9001 ? 9002 : 9001);
                Protocol0104.WriteUtf16(packet, 16, 128, "Meet me in Peach Creek!");
                ui.ReceiveSocial(new ProtocolFrame(ProtocolSocial.WhisperOk, packet));
            }
            var chatRoot = root.Q(className: "ff-chat-root");
            ui.Windows.Open(GameplayWindow.NanoCom);
            Submit(chatRoot.Q<Button>(className: "ff-chat-friend"));
            Assert.That(chatRoot.ClassListContains("ff-chat-channel-friend"), Is.True);
            ui.CloseWindow();
            yield return null; yield return null;
            Tell(9001);
            Tell(9004);
            ui.ShowSystemChat("Welcome");
            Step(.3f);
            Assert.That(chat.style.visibility.value, Is.EqualTo(Visibility.Hidden));
            Tell(9002);
            Step(.1f);
            Assert.That(chat.style.opacity.value, Is.EqualTo(.5f).Within(.01f));
            Step(9);
            var group = new byte[264];
            Protocol0104.Write32(group, 0, 91);
            Protocol0104.WriteUtf16(group, 4, 128, "Ready?");
            ui.ReceiveSocial(new ProtocolFrame(ProtocolSocial.GroupMenuOk, group));
            Step(9);
            yield return null; yield return null;
            Assert.That(chat.resolvedStyle.visibility, Is.EqualTo(Visibility.Visible));
            Assert.That(chat.Query<Label>().ToList().Any(line => line.text.Contains("Ready?")), Is.True);
            Assert.That(chatRoot.ClassListContains("ff-chat-channel-all"), Is.True);
            SavePreview("hud-auto-social");
            Step(1.1f);
            Assert.That(chat.style.opacity.value, Is.EqualTo(.5f).Within(.01f));
            Step(.2f);
            Assert.That(chat.style.visibility.value, Is.EqualTo(Visibility.Hidden));
            Assert.That((bool)options["chat"]["show_in_game"], Is.False);
            Assert.That(chatRoot.ClassListContains("ff-chat-channel-friend"), Is.True);
            options["display"]["objective"] = false;
            ui.ApplyDisplayPreferences(options);
            Step(.3f, 1);
            Assert.That(objective.style.display.value, Is.EqualTo(DisplayStyle.None));
        }

        [UnityTest]
        public IEnumerator ConversationShowsCurrencyAndItemRewards()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var session = GameplayUiValidationData.Session();
            var preferences = SettingsPreferences.Defaults();
            ui = new GameplayUiController(panel.Root, session, "ru", null, null);
            var npc = new WorldEntity { Kind = WorldEntityKind.Npc, Id = 1001, NpcType = 795, Hp = 100 };
            ui.OpenNpcConversation(npc);
            yield return new WaitForSecondsRealtime(.8f);
            Assert.AreEqual(npc.Id, ui.ConversationNpcId);
            var before = session.Snapshot;
            var packet = new byte[56];
            Protocol0104.Write32(packet, 0, before.Taros + 12);
            Protocol0104.Write32(packet, 4, before.FusionMatter + 8);
            Protocol0104.Write32(packet, 8, before.NanoBattery);
            Protocol0104.Write32(packet, 12, before.WeaponBattery);
            packet[16] = 1;
            Protocol0104.Write16(packet, 36, 185);
            Protocol0104.Write16(packet, 38, 7);
            Protocol0104.Write32(packet, 40, 1);
            Protocol0104.Write32(packet, 48, 1);
            Protocol0104.Write32(packet, 52, before.Inventory.First(item => item.IsEmpty).Slot);
            Assert.True(session.ApplyFrame(new ProtocolFrame(ProtocolGameplay.Reward, packet)));
            ui.Tick(.2f, preferences, false);
            yield return null;
            yield return null;
            var lane = FFView.RequireClass<VisualElement>(panel.Root, "reward-drop--crate");
            Assert.True(lane.ClassListContains("reward-drop--visible"));
            Assert.AreEqual("+1 Предмет", FFView.RequireClass<Label>(lane, "reward-drop-text").text);
            Assert.True(lane.resolvedStyle.backgroundImage.texture || lane.resolvedStyle.backgroundImage.sprite);
            foreach (string role in new[] { "taros", "fusion" })
                Assert.True(panel.Root.Q(className: "reward-counter--" + role).ClassListContains("reward-counter--visible"));
            SavePreview("conversation-item-ru");
            ui.SetLanguage("en");
            ui.Tick(.1f, preferences, false);
            yield return null;
            yield return null;
            Assert.AreEqual("+1 Item", FFView.RequireClass<Label>(lane, "reward-drop-text").text);
            SavePreview("conversation-item-en");
        }

        static Image[] VisibleMarkers(VisualElement parent, Texture2D texture) =>
            parent.Query<Image>().ToList()
                .Where(mark => mark.image == texture && mark.resolvedStyle.display == DisplayStyle.Flex).ToArray();

        [UnityTest]
        public IEnumerator FindersKeeperTracksPrivateEggOnMinimapAndCompass()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var replicas = owner.AddComponent<NetworkWorldEntities>();
            var session = GameplayUiValidationData.Session();
            ui = new GameplayUiController(panel.Root, session, "ru", null, null);
            var options = SettingsPreferences.Defaults();
            options["display"]["compass"] = true;
            options["display"]["minimap"] = true;
            ui.ApplyDisplayPreferences(options);
            var icon = FFWidgets.Texture("ui/en/world-map/markers/map_icon_26");
            Assert.IsNotNull(icon);
            var compass = panel.Root.Q(className: "ff-compass");
            var minimap = panel.Root.Q(className: "ff-minimap-face");

            void Draw(uint packet, int x)
            {
                var frame = new ProtocolFrame(packet, ProtocolTravel.Words(101, 141, 0, x, 0, 0));
                Assert.True(ProtocolShiny.TryDecode(frame, out var values));
                bool visible = GameplayUiController.TryShinyMarker(values[0], 0, Vector3.zero, out var delta);
                ui.Hud.Compass.Begin(0, "ru");
                ui.FinishMapMarkers(replicas, null, null, visible ? delta : null);
            }

            Draw(ProtocolShiny.New, 15000);
            yield return null; yield return null;
            var egg = VisibleMarkers(compass, icon).Single();
            Assert.That(egg.worldBound.center.x, Is.GreaterThan(compass.worldBound.center.x));
            Assert.That(compass.worldBound.Contains(egg.worldBound.center), Is.True);
            Assert.That(VisibleMarkers(minimap, icon).Single().worldBound.center.x, Is.GreaterThan(minimap.worldBound.center.x));
            SavePreview("hud-finders-edge-ru");
            Draw(ProtocolShiny.New, 15001);
            yield return null; yield return null;
            Assert.IsEmpty(VisibleMarkers(compass, icon));
            Assert.IsEmpty(VisibleMarkers(minimap, icon));
            Draw(ProtocolShiny.Enter, 1500);
            yield return null; yield return null;
            Assert.IsEmpty(VisibleMarkers(compass, icon));
            Assert.IsEmpty(VisibleMarkers(minimap, icon));
            SavePreview("hud-finders-manual-ru");
        }

        [UnityTest]
        public IEnumerator RadarTracksOneTargetOnMinimapAndCompass()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var root = panel.Root;
            var replicas = owner.AddComponent<NetworkWorldEntities>();
            var session = GameplayUiValidationData.Session();
            ui = new GameplayUiController(root, session, "ru", null, null);
            var options = SettingsPreferences.Defaults();
            options["display"]["compass"] = true;
            options["display"]["minimap"] = true;
            ui.ApplyDisplayPreferences(options);
            var radar = FFWidgets.Texture("ui/en/world-map/markers/map_icon_20");
            var objective = FFWidgets.Texture(GameplayMinimap.Art + "map_icon_02");
            var compass = root.Q(className: "ff-compass");
            var minimap = root.Q(className: "ff-minimap-face");

            var goal = session.Snapshot.WorldPosition + Vector3.forward * 90;
            void Draw(int id, Vector3 position)
            {
                var p = WorldCoordinates.ToServer(position);
                Assert.That(session.ApplyFrame(new ProtocolFrame(ProtocolBuff.RadarTarget,
                    ProtocolTravel.Words(id, p.x, p.y, p.z))), Is.True);
                ui.Hud.Compass.Begin(0, "ru");
                ui.FinishMapMarkers(replicas, goal, goal);
            }

            // The marker is outside service compass range and shares a bearing
            // with both a tracked quest and the nearest recall point.
            Draw(73, goal);
            yield return null; yield return null;
            foreach (var panelPart in new[] { compass, minimap })
            {
                var mark = VisibleMarkers(panelPart, radar).Single();
                var quest = VisibleMarkers(panelPart, objective).Single();
                if (panelPart == compass)
                {
                    Assert.That(mark.worldBound.center.x, Is.EqualTo(quest.worldBound.center.x).Within(.1f));
                    Assert.That(mark.parent.IndexOf(mark), Is.LessThan(quest.parent.IndexOf(quest)));
                }
                else Assert.That(mark.worldBound.Overlaps(quest.worldBound), Is.False);
            }
            SavePreview("hud-radar-ru");

            Draw(74, session.Snapshot.WorldPosition + Vector3.right * 90);
            yield return null; yield return null;
            var edge = VisibleMarkers(compass, radar).Single();
            Assert.That(edge.worldBound.center.x, Is.GreaterThan(compass.worldBound.center.x));
            Assert.That(compass.worldBound.Contains(edge.worldBound.center), Is.True);
            Assert.That(VisibleMarkers(minimap, radar).Single().worldBound.center.x, Is.GreaterThan(minimap.worldBound.center.x));

            Draw(0, Vector3.zero);
            yield return null; yield return null;
            foreach (var panelPart in new[] { compass, minimap })
            {
                Assert.That(VisibleMarkers(panelPart, radar), Is.Empty);
                Assert.That(VisibleMarkers(panelPart, objective), Has.Length.EqualTo(1));
            }
            SavePreview("hud-radar-cleared-ru");
        }

        [UnityTest]
        public IEnumerator CompassAndObjectiveFollowHudPreferences()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var root = panel.Root;
            var session = GameplayUiValidationData.Session();
            var entry = GameplayUiValidationData.Entry();
            var mission = WorldMissionCatalog.Load().Tasks.First(rule =>
                rule.MissionId > 0 && rule.MissionType == WorldMissionDefinition.World && rule.IsFirst);
            Protocol0104.Write32(entry.RawLoadData, 2032, mission.TaskId);
            Protocol0104.Write32(entry.RawLoadData, 2500, mission.MissionId);
            session.SetWorld(entry);
            ui = new GameplayUiController(root, session, "ru", () => { }, () => { });
            var options = SettingsPreferences.Defaults();
            options["display"]["compass"] = true;
            ui.ApplyDisplayPreferences(options);
            var compass = ui.Hud.Compass;
            compass.Begin(45, "ru");
            Texture2D Icon(int i) => FFWidgets.Texture(GameplayMinimap.Art + "map_icon_" + i.ToString("00"));
            compass.Add(Vector3.left * 120, 15, Icon(15));
            compass.Finish(Vector3.forward, Icon(2), Vector3.right,
                FFWidgets.Texture("ui/en/world-map/markers/map_icon_27"));
            var buffs = new BuffState();
            buffs.Apply(new BuffUpdate { Id = 3, Operation = 1, Condition = 5, Source = BuffState.EggSource,
                DurationMilliseconds = 60000, RemainingMilliseconds = 30000 }, Time.unscaledTimeAsDouble);
            ui.Hud.ShowConditions(5, buffs);
            yield return null; yield return null;
            var strip = root.Q(className: "gameplay-buffs");
            var status = root.Q(className: "ff-status-card");
            var bar = root.Q(className: "ff-compass");
            Assert.That(strip.childCount, Is.EqualTo(2));
            Assert.That(bar.worldBound.yMin, Is.GreaterThanOrEqualTo(status.worldBound.yMax));
            var letters = bar.Query<Label>(className: "ff-compass-cardinal").ToList().Where(label => label.parent.worldBound.Contains(label.worldBound.center)).ToList();
            CollectionAssert.AreEqual(new[] { "С", "В" }, letters.Select(label => label.text));
            Assert.That(bar.contentRect.height, Is.EqualTo(letters[0].layout.height).Within(.1f));
            var icons = bar.Query<Image>(className: "ff-compass-icon").ToList().Where(icon => icon.resolvedStyle.display == DisplayStyle.Flex).ToList();
            Assert.That(icons.Count, Is.EqualTo(2));
            Assert.That(bar.IndexOf(icons[0].parent), Is.GreaterThan(bar.IndexOf(letters[1])));
            Assert.That(icons[0].worldBound.center.y, Is.EqualTo(letters[0].worldBound.center.y).Within(1));
            Assert.That(root.Q("buff-3").Q<Label>().resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            var objective = FFView.RequireClass<VisualElement>(root, "ff-current-objective");
            Assert.That(objective.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(objective.worldBound.yMin, Is.GreaterThan(150));
            float expandedTop = objective.worldBound.yMin;
            SavePreview("hud-compass-status");
            options["display"]["minimap"] = false;
            options["display"]["nano_hud"] = false;
            options["display"]["player_status"] = false;
            ui.ApplyDisplayPreferences(options);
            yield return null; yield return null;
            Assert.That(status.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            Assert.That(bar.worldBound.yMin, Is.LessThan(15));
            Assert.That(strip.parent, Is.SameAs(bar.parent));
            Assert.That(strip[0].worldBound.yMin, Is.GreaterThanOrEqualTo(bar.worldBound.yMax));
            Assert.That(strip[0].worldBound.xMin, Is.EqualTo(bar.worldBound.xMin).Within(1));
            Assert.That(strip[1].worldBound.yMin, Is.EqualTo(strip[0].worldBound.yMin).Within(1));
            Assert.That(root.Q(className: "ff-minimap-face").resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            Assert.That(ui.NanoHud.View.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            Assert.That(objective.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(objective.worldBound.yMin, Is.LessThan(expandedTop));
            Assert.That(objective.worldBound.yMin, Is.GreaterThan(122 * RetrobutionLayout.HudScale(root.resolvedStyle.height)));
            SavePreview("hud-compass-only");

            foreach (float angle in new[] { -93f, 93f, 179f, -179f })
            {
                compass.Begin(359, "ru");
                Vector3 Point(float bearing) => Quaternion.Euler(0, 359 + bearing, 0) * Vector3.forward * 2800;
                compass.Add(Point(-18) * .04f, 15, Icon(15));
                compass.Add(Point(18), 16, Icon(16));
                compass.Add(Point(Mathf.Sign(angle) * 44), 16, Icon(16), secondary: true);
                compass.Finish(Point(angle), Icon(2), null, null);
                yield return null; yield return null;
                icons = bar.Query<Image>(className: "ff-compass-icon").ToList()
                    .Where(icon => icon.resolvedStyle.display == DisplayStyle.Flex).ToList();
                Assert.That(icons.Count, Is.EqualTo(4));
                var tracked = icons.Last();
                Assert.That(bar.Query<Image>(className: "ff-compass-active").ToList().Single(), Is.SameAs(tracked));
                var secondary = icons.Single(icon => icon.ClassListContains("ff-compass-secondary"));
                Assert.That(tracked.image, Is.SameAs(Icon(2)));
                Assert.That(secondary.image, Is.SameAs(Icon(16)));
                Assert.That(icons.Count(icon => icon.image == Icon(2)), Is.EqualTo(1));
                Assert.That(tracked.worldBound.Overlaps(secondary.worldBound), Is.True);
                Assert.That(bar.worldBound.Contains(tracked.worldBound.center), Is.True);
                Assert.That(Mathf.Sign(tracked.worldBound.center.x - bar.worldBound.center.x), Is.EqualTo(Mathf.Sign(angle)));
                SavePreview("hud-compass-edge-" + (angle < 0 ? "left" : "right"));
            }

            // Peach Creek has the same district name in both timelines.
            var market = new Vector3(4320, 0, 3810);
            compass.RecordVendor(4, market + Vector3.left * 10);
            compass.RecordVendor(4, market + Vector3.left * 10);
            compass.RecordVendor(5, market);
            compass.RecordVendor(6, market + Vector3.right * 5);
            compass.RecordVendor(8, market);
            compass.RecordVendor(7, new Vector3(6910, 0, 1216));
            Assert.That(compass.GroupedVendor(4, market), Is.False, "Duplicates and other districts cannot complete a set.");
            compass.RecordVendor(7, market + Vector3.right * 15);
            Assert.That(compass.GroupedVendor(4, market), Is.True);
            Assert.That(compass.GroupedVendor(8, market), Is.False);
            Assert.That(compass.GroupedVendor(7, new Vector3(6910, 0, 1216)), Is.False);
            var cart = FFWidgets.Texture("ui/en/world-map/markers/map_icon_10");
            compass.Begin(0, "ru");
            compass.AddCarts(market - Vector3.forward * 68, cart);
            compass.Finish(null, null, null, null);
            yield return null; yield return null;
            var carts = bar.Query<Image>(className: "ff-compass-icon").ToList()
                .Where(icon => icon.resolvedStyle.display == DisplayStyle.Flex).ToList();
            Assert.That(carts.Count, Is.EqualTo(1));
            Assert.That(carts[0].image, Is.SameAs(cart));
            Assert.That(carts[0].worldBound.center.x, Is.EqualTo(bar.worldBound.center.x).Within(1));
            SavePreview("hud-compass-cart");
            compass.ClearShops();
            Assert.That(compass.GroupedVendor(4, market), Is.False);
            options["display"]["compass"] = false;
            ui.ApplyDisplayPreferences(options);
            yield return null; yield return null;
            Assert.That(strip[0].worldBound.yMin, Is.LessThan(15));
            Assert.That(strip[0].worldBound.xMin, Is.LessThan(15));
            SavePreview("hud-effects-only");
            options["display"]["player_status"] = true;
            ui.ApplyDisplayPreferences(options);
            yield return null; yield return null;
            Assert.That(strip.parent, Is.SameAs(status));
            Assert.That(strip.childCount, Is.EqualTo(2));
        }

        [Test]
        public void StoredVoiceMustMatchCurrentGender()
        {
            Assert.That(CharacterChoices.CompatibleVoice(1, AvatarVoice.Male), Is.EqualTo(AvatarVoice.Male));
            Assert.That(CharacterChoices.CompatibleVoice(2, AvatarVoice.Female), Is.EqualTo(AvatarVoice.Female));
            Assert.That(CharacterChoices.CompatibleVoice(1, AvatarVoice.Female), Is.EqualTo(AvatarVoice.Auto));
            Assert.That(CharacterChoices.CompatibleVoice(2, AvatarVoice.Male), Is.EqualTo(AvatarVoice.Auto));
            Assert.That(CharacterChoices.CompatibleVoice(1, (AvatarVoice)42), Is.EqualTo(AvatarVoice.Auto));
        }

        [UnityTest]
        public IEnumerator CreationPaletteRebuildsTheAppearanceAndPresentsTheNewEyes()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            yield return ExerciseCreationColors();
        }

        IEnumerator ExerciseCreationColors()
        {
            var panel = CreateOffscreenPanel();
            var frontend = owner.AddComponent<FrontendController>();
            frontend.enabled = false;
            var stage = owner.AddComponent<FFOne.Integration.PreviewStage>();
            var creator = owner.AddComponent<CharacterCreationController>();
            yield return panel.WaitForRoot();
            yield return null;
            frontend.Root.StretchToParentSize();
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var draft = new CharacterCreation { Style = new CharacterStyle { Gender = 1 } };
            var overlay = FFView.InstantiateClass("ui/views/CharacterCreation", "creator-bind-character-creation");
            frontend.Root.Add(overlay);
            // Bind the appearance step directly, without registering a name or playing the intro.
            void Set(string key, object data) => typeof(CharacterCreationController).GetField(key, flags).SetValue(creator, data);
            Set("draft", draft);
            var assets = new ContentAssets.Scope();
            Set("creationAssets", assets);
            Set("view", assets.Load<VisualTreeAsset>("ui/views/CharacterCreation"));
            Set("overlay", overlay);
            Set("catalog", new CreationCatalog());
            Set("panelHost", FFView.RequireClass<VisualElement>(overlay, "creator-bind-creation-panel-host"));
            Set("background", FFView.RequireClass<VisualElement>(overlay, "creator-bind-creation-background"));
            Set("fullscreen", FFView.RequireClass<Button>(overlay, "creator-bind-creator-fullscreen"));
            yield return null;
            typeof(CharacterCreationController).GetMethod("SetChoices", flags).Invoke(creator, null);
            foreach (string locale in new[] { "en", "ru" })
            {
                typeof(FrontendController).GetField("language", flags).SetValue(frontend, locale);
                typeof(CharacterCreationController).GetMethod("Appearance", flags).Invoke(creator, null);
                yield return WaitForDraft(stage);
                var submit = FFView.RequireClass<Button>(overlay, "creator-bind-save-character");
                var avatar = FFView.RequireClass<Image>(overlay, "creator-bind-creation-avatar");
                Assert.That(FFView.RequireClass<DropdownField>(overlay, "ff-character-voice").choices,
                    Is.EqualTo(locale == "ru" ? new[] { "Авто", "Мужской" } : new[] { "Auto", "Male" }));
                SavePreview("creation-traits-" + locale);
                foreach (string role in new[] { "ff-character-class", "ff-character-personality" })
                {
                    var choice = FFView.RequireClass<DropdownField>(overlay, role);
                    Assert.That(choice.choices, Is.EqualTo(new[] { locale == "ru" ? "Герой" : "Hero" }));
                    Assert.AreEqual(0, choice.index);
                    Assert.That(choice.worldBound.yMin, Is.GreaterThanOrEqualTo(avatar.worldBound.yMax));
                    Assert.That(choice.worldBound.yMax, Is.LessThanOrEqualTo(submit.worldBound.yMin));
                    var input = choice.Q(className: "unity-base-field__input");
                    var hit = overlay.panel.Pick(input.worldBound.center);
                    Assert.That(hit == choice || choice.Contains(hit), Is.True, $"{role} was covered by {hit}.");
                    Assert.That(input.resolvedStyle.unitySliceRight, Is.EqualTo(27));
                    Press(hit, (input.worldBound.center.x - hit.worldBound.xMin) / hit.worldBound.width);
                    yield return null; yield return null;
                    var menu = FFView.RequireClass<VisualElement>(overlay.panel.visualTree, GenericDropdownMenu.containerOuterUssClassName);
                    var item = menu.Query<VisualElement>(className: GenericDropdownMenu.itemUssClassName).ToList().Single();
                    SavePreview($"creation-{role}-{locale}");
                    AssertMenuSize(input, item);
                    Press(item.panel.Pick(item.worldBound.center));
                    yield return null; yield return null;
                    Assert.IsNull(menu.panel);
                    Assert.AreEqual(0, choice.index);
                }
            }
            SavePreview("creation-default");
            var voice = FFView.RequireClass<DropdownField>(overlay, "ff-character-voice");
            Assert.That(voice.index, Is.Zero);
            voice.Focus();
            using (var submit = NavigationSubmitEvent.GetPooled())
            {
                submit.target = voice;
                voice.SendEvent(submit);
            }
            yield return null; yield return null;
            var popup = FFView.RequireClass<VisualElement>(overlay.panel.visualTree, "unity-base-dropdown__container-outer");
            var items = popup.Query<VisualElement>(className: "unity-base-dropdown__item").ToList();
            Assert.AreEqual(2, items.Count);
            SavePreview("creation-dropdown-open");
            Assert.AreEqual(10, popup.resolvedStyle.unitySliceLeft);
            foreach (var item in items) AssertMenuSize(voice.Q(className: "unity-base-field__input"), item);
            var option = items[1];
            Press(option.panel.Pick(option.worldBound.center));
            yield return null; yield return null;
            Assert.IsNull(popup.panel);
            Assert.That(typeof(CharacterCreationController).GetField("draftVoice", flags).GetValue(creator),
                Is.EqualTo(AvatarVoice.Male));
            SavePreview("creation-voice");
            foreach (var (field, rgb) in new[] { ("hair", "#1287CD"), ("eye", "2bec77") })
            {
                var button = FFView.RequireClass<Button>(overlay, "ff-picker-" + field);
                Assert.That(button.panel.Pick(button.worldBound.center), Is.SameAs(button));
                Submit(button);
                yield return null; yield return null;
                var palette = FFView.RequireClass<VisualElement>(overlay, "ff-palette-open");
                Assert.That(creator.GamepadView, Is.SameAs(palette));
                var hex = FFView.RequireClass<TextField>(palette, "ff-rgb-hex");
                var apply = FFView.RequireClass<Button>(palette, "ff-rgb-apply");
                if (field == "hair")
                {
                    hex.value = "#FF0000";
                    var spectrum = FFView.RequireClass<VisualElement>(palette, "ff-rgb-spectrum");
                    Press(FFView.RequireClass<VisualElement>(palette, "ff-rgb-saturation"));
                    var channels = palette.Query<TextField>(className: "ff-rgb-value").ToList();
                    Assert.That(int.Parse(channels[0].value), Is.EqualTo(191).Within(1));
                    int previousRed = int.Parse(channels[0].value);
                    var red = (PadQuantity)channels[0].userData;
                    red.Tick(1, 0);
                    Assert.AreEqual(previousRed + 1, int.Parse(channels[0].value));
                    red.Tick(-1, .1f);
                    Assert.AreEqual(previousRed, int.Parse(channels[0].value));
                    Assert.That(int.Parse(channels[1].value), Is.EqualTo(64).Within(1));
                    Press(spectrum);
                    Assert.That(int.Parse(channels[0].value), Is.EqualTo(64).Within(1));
                    Assert.That(int.Parse(channels[1].value), Is.EqualTo(191).Within(1));
                    Assert.That(int.Parse(channels[2].value), Is.EqualTo(191).Within(1));
                    Press(spectrum, .25f);
                    Assert.That(int.Parse(channels[0].value), Is.EqualTo(159).Within(1));
                    Press(spectrum, .75f);
                    Assert.That(int.Parse(channels[0].value), Is.EqualTo(32).Within(1));
                    channels[2].value = "254";
                    Submit(palette.Query<Button>(className: "ff-rgb-more").ToList()[2]);
                    Assert.That(hex.value, Does.EndWith("FF"));
                }
                hex.value = "#xy1234";
                Assert.That(apply.enabledSelf, Is.False);
                hex.value = rgb;
                Assert.That(apply.enabledSelf, Is.True);
                yield return WaitForDraft(stage);
                AssertDraftTint(stage, field, field == "hair" ? 0x11287CD : 0x12BEC77);
                Assert.That(field == "hair" ? draft.Style.HairColor : draft.Style.EyeColor, Is.EqualTo(1));
                SavePreview("creation-palette-" + field);
                Submit(apply);
                yield return WaitForDraft(stage);
                Assert.That(creator.GamepadView, Is.SameAs(overlay));
            }
            Assert.That(draft.Style.HairColor, Is.EqualTo(0x11287CD));
            Assert.That(draft.Style.EyeColor, Is.EqualTo(0x12BEC77));
            Assert.That(FFView.RequireClass<DropdownField>(overlay, "ff-character-voice").index,
                Is.EqualTo(1), "Rebuilding the creator must keep the voice choice.");
            SavePreview("creation-custom");

            Submit(FFView.RequireClass<Button>(overlay, "creator-bind-gender-girl"));
            yield return WaitForDraft(stage);
            voice = FFView.RequireClass<DropdownField>(overlay, "ff-character-voice");
            Assert.That(voice.choices, Is.EqualTo(new[] { "Авто", "Женский" }));
            Assert.That(voice.index, Is.Zero);
            Assert.That(typeof(CharacterCreationController).GetField("draftVoice", flags).GetValue(creator), Is.EqualTo(AvatarVoice.Auto));
            typeof(FrontendController).GetMethod("SelectPadControl", flags).Invoke(frontend, new object[] { voice });
            typeof(FrontendController).GetMethod("SubmitPadControl", flags).Invoke(frontend, new object[] { voice });
            Assert.That(typeof(CharacterCreationController).GetField("draftVoice", flags).GetValue(creator), Is.EqualTo(AvatarVoice.Female));
            yield return null; yield return null;
            AssertPadFocus(overlay.Q("gamepad-focus-frame"), voice);
            SavePreview("creation-voice-female");

            static void AssertMenuSize(VisualElement input, VisualElement item)
            {
                var label = FFView.RequireClass<TextElement>(item, GenericDropdownMenu.labelUssClassName);
                var fieldText = FFView.RequireClass<TextElement>(input, "unity-base-popup-field__text");
                float textSize = fieldText.resolvedStyle.fontSize * fieldText.worldBound.height / fieldText.layout.height;
                Assert.That(label.resolvedStyle.fontSize, Is.EqualTo(textSize).Within(1), label.text);
                var size = label.MeasureTextSize(label.text, 0, VisualElement.MeasureMode.Undefined, 0, VisualElement.MeasureMode.Undefined);
                Assert.That(size.y, Is.LessThanOrEqualTo(item.contentRect.height + 1), label.text);
                Assert.That(label.worldBound.xMin + size.x, Is.LessThanOrEqualTo(item.worldBound.xMax + 1), label.text);
            }

        }

        static void Press(VisualElement area, float x = .5f)
        {
            var position = area.worldBound.center + Vector2.right * ((x - .5f) * area.worldBound.width);
            var input = new Event { type = EventType.MouseDown, button = 0, mousePosition = position };
            Assert.That(area.panel.Pick(input.mousePosition), Is.SameAs(area));
            using (var down = PointerDownEvent.GetPooled(input))
            {
                down.target = area;
                area.SendEvent(down);
            }
            input.type = EventType.MouseUp;
            using var up = PointerUpEvent.GetPooled(input);
            up.target = area;
            area.SendEvent(up);
        }

        static void AssertDraftTint(FFOne.Integration.PreviewStage stage, string field, int code)
        {
            var materials = stage.DraftCamera.transform.parent.GetComponentsInChildren<Renderer>()
                .SelectMany(renderer => renderer.sharedMaterials).Where(material => material);
            Color expected = ColorPalette.Tint(code);
            if (field == "hair")
            {
                var hair = materials.First(material => material.name.Contains("hair", System.StringComparison.OrdinalIgnoreCase));
                Assert.That(hair.GetColor("_Color"), Is.EqualTo(new Color(expected.r * .5f, expected.g * .5f, expected.b * .5f, 1)));
            }
            else
                Assert.That(materials.Any(material => material.HasProperty("_IrisTint") &&
                    material.GetVector("_IrisTint") == (Vector4)expected), Is.True);
        }

        static IEnumerator WaitForDraft(FFOne.Integration.PreviewStage stage)
        {
            float deadline = Time.realtimeSinceStartup + 90;
            while (!stage.DraftReady && string.IsNullOrEmpty(stage.DraftError) && Time.realtimeSinceStartup < deadline)
                yield return null;
            Assert.That(stage.DraftReady, Is.True, stage.DraftError);
            yield return null; yield return null;
        }

        [Test]
        public void SpectrumPreservesPreciseRgbAndSaturationAcrossBlackAndWhite()
        {
            float hue = .5f, saturation = .75f;
            foreach (var color in new[] { Color.white, Color.black })
            {
                ColorPalette.ToHsl(color, ref hue, ref saturation, out float lightness);
                Assert.That(hue, Is.EqualTo(.5f));
                Assert.That(saturation, Is.EqualTo(.75f));
                Assert.That(ColorPalette.FromHsl(hue, saturation, lightness), Is.EqualTo(color));
            }
            Assert.That(ColorPalette.FromHsl(0, 1, .5f), Is.EqualTo(Color.red));
            Assert.That(ColorPalette.FromHsl(.5f, 1, .5f), Is.EqualTo(new Color(0, 1, 1)));
            Assert.That(ColorPalette.FromHsl(1, 1, .5f), Is.EqualTo(Color.red));
            for (int i = 0; i < 256; i++)
            {
                var color = new Color32((byte)i, (byte)(255 - i), (byte)((i * 17) & 255), 255);
                ColorPalette.ToHsl(color, ref hue, ref saturation, out float lightness);
                Assert.That((Color32)ColorPalette.FromHsl(hue, saturation, lightness), Is.EqualTo(color));
            }
        }

        [Test]
        public void BrowsingNumberedFacesPreservesCustomEyes()
        {
            int saved = 0;
            Assert.That(ColorPalette.EyeColorForFace(13, 55, ref saved), Is.EqualTo(1));
            Assert.That(ColorPalette.EyeColorForFace(14, 8, ref saved), Is.EqualTo(8));
            Assert.That(ColorPalette.EyeColorForFace(6, 8, ref saved), Is.EqualTo(55));
            Assert.That(ColorPalette.EyeColorForFace(6, 4, ref saved), Is.EqualTo(4));
            Assert.That(ColorPalette.EyeColorForFace(14, 0x1000000, ref saved), Is.EqualTo(1));
            Assert.That(ColorPalette.EyeColorForFace(6, 4, ref saved), Is.EqualTo(0x1000000));
            for (int i = 0; i < ColorPalette.Count; i++)
                Assert.That(ColorPalette.Tint(ColorPalette.FirstCustom + i), Is.EqualTo(ColorPalette.Shade(i)));
        }

        [UnityTest]
        public IEnumerator GameplayPortraitResumesWithoutASelectedRosterCharacter()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var panel = CreateOffscreenPanel();
            var frontend = owner.AddComponent<FrontendController>();
            frontend.enabled = false;
            var stage = owner.AddComponent<FFOne.Integration.PreviewStage>();
            yield return panel.WaitForRoot();
            var portrait = new Image { style = { width = 144, height = 144 } };
            frontend.Root.Add(portrait);
            var character = PreviewCharacter();
            character.Slot = 1;
            stage.RefreshGameplayAppearance(character);
            stage.SetGameplayPortrait(portrait);
            Assert.That(frontend.SelectedCharacter, Is.Null);
            owner.SetActive(false);
            owner.SetActive(true);
            float deadline = Time.realtimeSinceStartup + 45;
            while ((!portrait.image || !stage.GameplayPortraitReady) && Time.realtimeSinceStartup < deadline)
                yield return null;
            var texture = portrait.image as RenderTexture;
            Assert.True(texture && texture.IsCreated(), stage.SelectionError);
            Assert.True(stage.GameplayPortraitReady);
            var camera = stage.GetComponentsInChildren<Camera>().Single(c => c.isActiveAndEnabled);
            Assert.AreSame(texture, camera.targetTexture);

            stage.enabled = false;
            Assert.False(camera.enabled);
            Assert.False(stage.GameplayPortraitReady);
            camera.targetTexture = null;
            texture.Release();
            stage.enabled = true;
            yield return null;
            yield return null;
            Assert.AreSame(texture, camera.targetTexture);
            Assert.True(texture.IsCreated() && stage.GameplayPortraitReady);
            Object.Destroy(stage);
            yield return null;
            yield return null;
            Assert.False(camera);
            Assert.False(texture);
            Assert.IsNull(portrait.image);
        }

        [UnityTest]
        public IEnumerator BarberPaletteChangesOnlyTheDraftAndSurvivesAvatarPreload()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            yield return ExerciseBarberColors();
        }

        IEnumerator ExerciseBarberColors()
        {
            var panel = CreateOffscreenPanel();
            var frontend = owner.AddComponent<FrontendController>();
            frontend.enabled = false;
            var stage = owner.AddComponent<FFOne.Integration.PreviewStage>();
            yield return panel.WaitForRoot();
            yield return null;
            var session = GameplayUiValidationData.Session();
            ui = new GameplayUiController(panel.Root, session, "ru", () => { }, () => { });
            var catalog = new CreationCatalog();
            int First(string key) => (int)catalog.Choices(key, 1)[0]["value"];
            var original = CreationCatalog.Preview(new CharacterCreation
            {
                FirstName = "Preview", LastName = "Player",
                Style = new CharacterStyle { Gender = 1, FaceStyle = First("face"), HairStyle = First("hair") },
                UpperBodyId = First("shirt"), LowerBodyId = First("pants"), FootId = First("shoes")
            });
            ui.ConfigureAppearancePreview(original, stage, null);
            var draft = NativeAvatarPreview.Snapshot(original);
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            void Set(string key, object data) => typeof(GameplayUiController).GetField(key, flags).SetValue(ui, data);
            Set("barberDraft", draft);
            Set("barberCatalog", catalog);
            Set("barberPrices", new[] { 1, 200, 190, 180, 170, 160, 150, 140 });
            Assert.That(ui.Windows.Open(GameplayWindow.Barber), Is.True);
            yield return new WaitForSecondsRealtime(.8f);
            var view = ui.Windows.View;
            yield return WaitForDraft(stage);
            SavePreview("barber-default");
            var camera = stage.DraftCamera;
            var texture = stage.Texture;
            stage.enabled = false;
            Assert.That(stage.DraftReady, Is.False);
            Assert.That(camera.enabled, Is.False);
            Assert.That(camera.gameObject.activeInHierarchy, Is.False);
            Assert.That(camera.targetTexture, Is.Null);
            Assert.That(stage.Texture, Is.Null);
            Assert.False(texture.IsCreated());
            yield return null;
            Assert.True(texture == null);
            stage.enabled = true;
            Assert.That(stage.DraftReady, Is.False, "Wait for a new frame after reactivation.");
            yield return WaitForDraft(stage);
            Assert.That(stage.DraftCamera, Is.SameAs(camera));
            Assert.That(stage.Texture, Is.Not.SameAs(texture));
            Assert.True(stage.Texture && stage.Texture.IsCreated());
            Assert.That(camera.targetTexture, Is.SameAs(stage.Texture));
            SavePreview("barber-reactivated");
            var voice = FFView.RequireClass<DropdownField>(view, "ff-character-voice");
            var personality = FFView.RequireClass<DropdownField>(view, "ff-character-personality");
            Assert.That(personality.choices, Is.EqualTo(new[] { "Герой" }));
            Assert.That(personality.index, Is.Zero);
            Assert.That(voice.choices, Is.EqualTo(new[] { "Авто", "Мужской" }));
            voice.index = 1;
            Assert.That(draft.Voice, Is.EqualTo(AvatarVoice.Male));
            Assert.That(original.Voice, Is.EqualTo(AvatarVoice.Auto));
            Assert.That(FFView.RequireClass<Label>(view, "barber-total").text, Is.EqualTo("0"));
            yield return null; yield return null;
            Assert.That(personality.value, Is.EqualTo("Герой"));
            SavePreview("barber-voice");
            foreach (var (field, rgb) in new[] { ("hair", "#123456"), ("eye", "#ABCDEF") })
            {
                var button = FFView.RequireClass<Button>(view, "ff-picker-" + field);
                Assert.That(button.panel.Pick(button.worldBound.center), Is.SameAs(button));
                Submit(button);
                yield return null; yield return null;
                var palette = FFView.RequireClass<VisualElement>(view, "ff-palette-open");
                var hex = FFView.RequireClass<TextField>(palette, "ff-rgb-hex");
                var apply = FFView.RequireClass<Button>(palette, "ff-rgb-apply");
                var channels = palette.Query<TextField>(className: "ff-rgb-value").ToList();
                Assert.That(channels.Count, Is.EqualTo(3));
                channels[2].value = "256";
                Assert.That(apply.enabledSelf, Is.False);
                hex.value = rgb;
                Assert.That(apply.enabledSelf, Is.True);
                Assert.That(channels[2].value, Is.EqualTo(field == "hair" ? "86" : "239"));
                yield return WaitForDraft(stage);
                AssertDraftTint(stage, field, field == "hair" ? 0x1123456 : 0x1ABCDEF);
                Assert.That(field == "hair" ? draft.Style.HairColor : draft.Style.EyeColor, Is.EqualTo(1));
                SavePreview("barber-palette-" + field);
                Submit(apply);
                yield return WaitForDraft(stage);
                Assert.That(view.Q(className: "ff-palette-open"), Is.Null);
            }
            Submit(FFView.RequireClass<Button>(view, "ff-picker-hair"));
            yield return null;
            Assert.That(ui.ActiveBarberPalette, Is.Not.Null);
            var edit = FFView.RequireClass<TextField>(ui.ActiveBarberPalette, "ff-rgb-hex");
            Assert.That(edit.value, Is.EqualTo("#123456"));
            edit.value = "000000";
            yield return WaitForDraft(stage);
            AssertDraftTint(stage, "hair", 0x1000000);
            SavePreview("barber-before-cancel");
            Assert.That(ui.CloseWindow(), Is.True);
            yield return WaitForDraft(stage);
            AssertDraftTint(stage, "hair", 0x1123456);
            SavePreview("barber-after-cancel");
            Assert.That(ui.ActiveBarberPalette, Is.Null);
            Assert.That(ui.Windows.Current, Is.EqualTo(GameplayWindow.Barber));
            Assert.That(draft.Style.HairColor, Is.EqualTo(0x1123456));
            Assert.That(draft.Style.EyeColor, Is.EqualTo(0x1ABCDEF));
            Assert.That(original.Style.HairColor, Is.EqualTo(1));
            Assert.That(original.Style.EyeColor, Is.EqualTo(1));
            Assert.That(FFView.RequireClass<Label>(view, "barber-total").text, Is.EqualTo("300"));
            var data = ProtocolBarber.Appearance(draft);
            var decoded = Protocol0104.ReadAppearance(data, 0);
            Assert.That(decoded.HairColor, Is.EqualTo(draft.Style.HairColor));
            Assert.That(decoded.EyeColor, Is.EqualTo(draft.Style.EyeColor));
            var renderers = stage.DraftCamera.transform.parent.GetComponentsInChildren<Renderer>(true);
            Assert.That(renderers.SelectMany(r => r.sharedMaterials)
                .Any(m => m && m.HasProperty("_IrisTint") && m.GetVector("_IrisTint").w > 0), Is.True);
            yield return null;
            yield return null;
            SavePreview("barber-custom");
            Submit(FFView.RequireClass<Button>(view, "barber-girl"));
            yield return WaitForDraft(stage);
            Assert.That(voice.choices, Is.EqualTo(new[] { "Авто", "Женский" }));
            Assert.That(voice.index, Is.Zero);
            Assert.That(draft.Voice, Is.EqualTo(AvatarVoice.Auto));
            voice.index = 1;
            Assert.That(draft.Voice, Is.EqualTo(AvatarVoice.Female));
            Submit(FFView.RequireClass<Button>(view, "barber-reset"));
            yield return WaitForDraft(stage);
            Assert.That(voice.choices, Is.EqualTo(new[] { "Авто", "Мужской" }));
            Assert.That(voice.index, Is.Zero);
            voice.index = 1;
            var confirm = FFView.RequireClass<Button>(view, "barber-continue");
            Assert.That(confirm.enabledInHierarchy, Is.True);
            Submit(confirm);
            Assert.That(original.Voice, Is.EqualTo(AvatarVoice.Male));
            Assert.That(original.Style.Gender, Is.EqualTo(1));
            Assert.That(ui.Windows.Current, Is.Not.EqualTo(GameplayWindow.Barber));
        }

        [UnityTest]
        public IEnumerator TravelVoucherPrices()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var session = GameplayUiValidationData.Session();
            ui = new GameplayUiController(panel.Root, session, "ru", () => { }, () => { });
            using var client = new FusionClient();
            var travel = WorldTravelCatalog.Load();
            foreach (var language in new[] { "ru", "en" })
            foreach (var (id, mask) in new[] { (5, 1), (78, 2), (89, 4) })
            {
                ui.SetLanguage(language);
                var trip = travel.Trips.Single(t => t.Id == id);
                var hub = travel.Locations.Single(l => l.Type == trip.Type && l.Id == trip.From);
                var entry = GameplayUiValidationData.Entry();
                entry.X = hub.X; entry.Y = hub.Y; entry.Z = hub.Z;
                Protocol0104.Write32(entry.RawLoadData, 104, trip.Cost * 4 / 5);
                if (trip.Type == 1) Protocol0104.Write32(entry.RawLoadData, 2504, -1);
                else Protocol0104.Write64(entry.RawLoadData, 2508, -1);
                session.SetWorld(entry);
                ui.ConfigureTravel(client, default, entry);
                var npc = new WorldEntity { Kind = WorldEntityKind.Npc, Id = 10, NpcType = trip.Npc, Hp = 1 };
                Assert.True(ui.OpenNpcTravel(npc, WorldNpcCatalog.Load().Find(trip.Npc)));
                yield return new WaitForSecondsRealtime(.8f);
                Submit(ui.Windows.View.Q<Button>("npc-use-service"));
                yield return null;
                yield return null;
                var view = ui.Windows.View;
                var row = view.Q<Button>("transport-trip-" + id);
                FFView.RequireClass<ScrollView>(view, "transport-routes").ScrollTo(row);
                Submit(row);
                yield return new WaitForSecondsRealtime(.65f);
                var go = FFView.RequireClass<Button>(view, "transport-go");
                var original = FFView.RequireClass<Label>(row, "transport-original-fare");
                var price = FFView.RequireClass<Label>(row, "transport-route-fare");
                Assert.False(go.enabledInHierarchy);
                Assert.AreEqual(trip.Cost.ToString(), price.text);
                Assert.AreEqual(DisplayStyle.None, original.parent.resolvedStyle.display);
                string capture = $"voucher-{language}-{id}";
                SavePreview(capture + "-original");
                Assert.True(session.ApplyFrame(new ProtocolFrame(ProtocolItemUse.TravelVouchers,
                    ProtocolTravel.Words(mask, -1, 0, 0, 0))));
                yield return null;
                yield return null;
                Assert.True(go.enabledInHierarchy, capture);
                Assert.AreEqual(trip.Cost.ToString(), original.text);
                Assert.AreEqual((trip.Cost * 4 / 5).ToString(), price.text);
                Assert.Greater(original.worldBound.width, 0);
                Assert.Less(original.worldBound.xMax, price.worldBound.xMin);
                Assert.AreEqual(Color.white, price.resolvedStyle.color);
                SavePreview(capture + "-discount");
                if (trip.Type == 2)
                {
                    Submit(FFView.RequireClass<Button>(view, "transport-turbo"));
                    yield return null;
                    yield return null;
                    Assert.AreEqual((trip.Cost * 2).ToString(), original.text);
                    Assert.AreEqual((trip.Cost * 8 / 5).ToString(), price.text);
                    Assert.False(go.enabledInHierarchy);
                    SavePreview(capture + "-turbo");
                }
                Submit(FFView.RequireClass<Button>(view, "transport-close"));
                Assert.False(ui.Windows.IsOpen);
            }
            foreach (var language in new[] { "ru", "en" })
            {
                ui.SetLanguage(language);
                var entry = GameplayUiValidationData.Entry();
                for (int slot = 0; slot < 3; slot++)
                    GameplayInventoryTests.Item(entry.RawLoadData, 244 + slot * 12, 7, 185 + slot, 5);
                session.SetWorld(entry);
                int requests = 0;
                session.Inventory.SetItemUser((slot, target) =>
                {
                    Assert.AreEqual((0, 0), (slot, target));
                    requests++;
                    return System.Threading.Tasks.Task.CompletedTask;
                });
                Assert.True(ui.Windows.Open(GameplayWindow.Inventory));
                yield return null;
                yield return null;
                var slots = Enumerable.Range(0, 3).Select(i => ui.Windows.View.Q<Button>("inventory-slot-" + i)).ToArray();
                var icons = slots.Select(s => FFView.RequireClass<Image>(s, "inventory-item-image").image).ToArray();
                Assert.True(icons.All(icon => icon != null));
                Assert.AreEqual(3, icons.Distinct().Count());
                Submit(slots[0]);
                yield return null;
                yield return null;
                var action = FFView.RequireClass<Button>(ui.ActiveInventoryDetail, "inventory-detail-action");
                Assert.True(action.enabledInHierarchy);
                SavePreview($"voucher-{language}-inventory");
                Submit(action);
                Assert.AreEqual(1, requests);
                session.ApplyFrame(new ProtocolFrame(ProtocolItemUse.TravelVouchers,
                    ProtocolTravel.Words(1, 0, 7 | (185 << 16), 4, 0)));
                Submit(slots[0]);
                yield return null;
                yield return null;
                Assert.False(FFView.RequireClass<Button>(ui.ActiveInventoryDetail, "inventory-detail-action").enabledInHierarchy);
                SavePreview($"voucher-{language}-active");
                ui.Windows.Close();
            }
        }

        [UnityTest]
        public IEnumerator BankAndTransportShowServicesAndPanMap()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var session = GameplayUiValidationData.Session();
            ui = new GameplayUiController(panel.Root, session, "ru", () => { }, () => { });
            using var client = new FusionClient();
            ui.ConfigureTravel(client, default, GameplayUiValidationData.Entry());
            var bank = new WorldEntity { Kind = WorldEntityKind.Npc, Id = 9, NpcType = 686, Hp = 1 };
            Assert.That(ui.OpenNpcTravel(bank, WorldNpcCatalog.Load().Find(bank.NpcType)), Is.True);
            yield return new WaitForSecondsRealtime(.8f);
            Assert.That(ui.Windows.View.Q<Button>("npc-bank"), Is.Not.Null);
            SavePreview("bank-choices");
            ui.Windows.Close();
            var travel = WorldTravelCatalog.Load();
            foreach (int id in new[] { 5, 78, 63 })
            {
                var trip = travel.Trips.Single(t => t.Id == id);
                var hub = travel.Locations.Single(l => l.Type == trip.Type && l.Id == trip.From);
                var entry = GameplayUiValidationData.Entry();
                entry.X = hub.X; entry.Y = hub.Y; entry.Z = hub.Z;
                long flags = (1L << (trip.From - 1)) | (1L << (trip.To - 1));
                if (trip.Type == 1) Protocol0104.Write32(entry.RawLoadData, 2504, checked((int)flags));
                else Protocol0104.Write64(entry.RawLoadData, 2508, flags);
                session.SetWorld(entry);
                ui.ConfigureTravel(client, default, entry);
                var npc = new WorldEntity { Kind = WorldEntityKind.Npc, Id = 10, NpcType = trip.Npc, Hp = 1 };
                Assert.That(ui.OpenNpcTravel(npc, WorldNpcCatalog.Load().Find(trip.Npc)), Is.True);
                yield return new WaitForSecondsRealtime(.8f);
                Submit(ui.Windows.View.Q<Button>("npc-use-service"));
                yield return null; yield return null;
                var view = ui.Windows.View;
                var map = FFView.RequireClass<Image>(view, "transport-map");
                var before = map.uv;
                var startAtlas = map.image;
                SavePreview("route-" + id + "-start");
                Submit(view.Q<Button>("transport-trip-" + id));
                yield return new WaitForSecondsRealtime(.65f);
                Assert.That(map.uv, Is.Not.EqualTo(before), $"route {id}");
                if (id == 63) Assert.That(map.image, Is.Not.SameAs(startAtlas));
                var pin = view.Q<Image>("marker-" + trip.To);
                Assert.That(pin, Is.Not.Null);
                Assert.That(pin.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
                SavePreview("route-" + id + "-selected");
                var request = ui.BeginTravel(ProtocolTravel.TripOk, () => System.Threading.Tasks.Task.CompletedTask);
                ui.Windows.Close();
                Assert.That(request.IsCompletedSuccessfully, Is.True);
                Assert.That(ui.InputBlocked, Is.True);
                ui.ReceiveTravel(new ProtocolFrame(ProtocolTravel.TripFail, ProtocolTravel.Words(id, 1)));
                Assert.That(ui.InputBlocked, Is.False);
            }
            yield return CheckBoardingDelay();
        }

        IEnumerator CheckBoardingDelay()
        {
            var audio = new System.Threading.Tasks.TaskCompletionSource<bool>();
            double sent = 0;
            var boarding = ui.BeginTravel(ProtocolTravel.TripOk, () =>
            {
                sent = Time.realtimeSinceStartupAsDouble;
                return System.Threading.Tasks.Task.CompletedTask;
            }, audio.Task);
            yield return new WaitForSecondsRealtime(.6f);
            Assert.That(ui.InputBlocked, Is.True);
            Assert.That(sent, Is.Zero);
            double finished = Time.realtimeSinceStartupAsDouble;
            audio.SetResult(true);
            yield return new WaitForSecondsRealtime(.2f);
            Assert.That(sent, Is.Zero);
            yield return new WaitForSecondsRealtime(.5f);
            Assert.That(boarding.IsCompletedSuccessfully, Is.True);
            Assert.That(sent - finished, Is.GreaterThanOrEqualTo(.49));
            Assert.That(ui.InputBlocked, Is.True);
            ui.ReceiveTravel(new ProtocolFrame(ProtocolTravel.TripFail, ProtocolTravel.Words(78, 1)));
            Assert.That(ui.InputBlocked, Is.False);
        }

        [UnityTest]
        public IEnumerator NanoComReopensDuringSlideAndKeepsChatAndRosterBindings()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            yield return CheckNanoComReuse(panel.Root);
        }

        IEnumerator CheckNanoComReuse(VisualElement root)
        {
            int requests = 0;
            ui = new GameplayUiController(root, GameplayUiValidationData.Session(), "ru", () => requests++, null);
            ui.NanoHud.SetAnimated(false);
            using var client = new FusionClient();
            ui.ConfigureSocial(client, new System.Threading.CancellationToken(true), null, null);
            var list = FFView.RequireClass<ScrollView>(root, "ff-chat-history");
            var history = list.contentContainer;
            for (int i = 1; i <= 50; i++) ui.ShowSystemChat("Message " + i);
            var rows = history.Children().ToArray();
            Assert.AreEqual(50, rows.Length);
            for (int i = 1; i <= 50; i++) ui.ShowSystemChat("Сообщение " + i);
            CollectionAssert.AreEqual(rows, history.Children());
            Assert.That(history[49].Q<Label>().text, Does.EndWith("Сообщение 50"));
            ui.Windows.Open(GameplayWindow.NanoCom);
            var menu = ui.Windows.View;
            var settingsButton = GameplayNanoComView.Action(menu, "settings");
            yield return WaitForGameTime(.65f);
            Assert.True(ui.NanoComDrawerReady);
            Assert.That(list.verticalScroller.highValue, Is.GreaterThan(0));
            Assert.That(list.verticalScroller.value, Is.EqualTo(list.verticalScroller.highValue).Within(1));
            SavePreview("reuse-nanocom-ru");
            Submit(GameplayNanoComView.Action(menu, "close"));
            Assert.False(ui.Windows.IsOpen);
            Assert.AreEqual(PickingMode.Ignore, settingsButton.pickingMode);
            ui.Windows.Open(GameplayWindow.NanoCom);
            Assert.AreSame(menu, ui.Windows.View);
            yield return WaitForGameTime(.65f);
            Assert.AreSame(settingsButton, root.panel.Pick(settingsButton.worldBound.center));
            Assert.IsTrue(ui.NanoComDrawerReady);
            GameplayUiValidationData.PopulateContacts(ui);
            Submit(FFView.RequireClass<Button>(root, "ff-chat-friend"));
            yield return null;
            var buddy = FFView.RequireClass<Button>(root, "social-buddy-row");
            var member = FFView.RequireClass<Label>(root, "party-name");
            GameplayUiValidationData.PopulateContacts(ui);
            Assert.AreSame(buddy, FFView.RequireClass<Button>(root, "social-buddy-row"));
            Assert.AreSame(member, FFView.RequireClass<Label>(root, "party-name"));
            Submit(buddy);
            Assert.True(buddy.ClassListContains("social-buddy-row--selected"));
            yield return null; yield return null;
            SavePreview("reuse-buddy-ru");
            Submit(FFView.RequireClass<Button>(root, "ff-chat-all"));
            Assert.AreSame(rows[0], history[0]);
            Submit(settingsButton);
            Assert.AreEqual(1, requests);
            Assert.False(ui.Windows.IsOpen);
            yield return WaitForGameTime(.65f);
            SavePreview("reuse-closed-ru");
            settings.scale = 1.5f;
            ui.SetLanguage("en");
            ui.Windows.Open(GameplayWindow.NanoCom);
            Assert.AreSame(menu, ui.Windows.View);
            yield return WaitForGameTime(.65f);
            Assert.That(root.resolvedStyle.width, Is.EqualTo(1280).Within(1));
            Assert.AreSame(settingsButton, root.panel.Pick(settingsButton.worldBound.center));
            SavePreview("reuse-reopen-en");
        }

        [UnityTest]
        public IEnumerator ChatVisibilityRestoresTheGameplayChoiceAfterNanoComCloses()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var root = panel.Root;
            var session = GameplayUiValidationData.Session();
            ui = new GameplayUiController(root, session, "en", () => { }, () => { });
            var options = new SettingsPreferences();
            ui.ChatVisibilityChanged += options.SaveChatVisibility;
            var toggle = FFView.RequireClass<Button>(root, "ff-chat-toggle");
            var history = FFView.RequireClass<ScrollView>(root, "ff-chat-history");
            var hint = FFView.RequireClass<VisualElement>(root, "ff-chat-inactive-input");
            var input = FFView.RequireClass<TextField>(root, "ff-chat-input");
            var danger = FFView.RequireClass<Image>(root, "ff-combat-danger");
            var status = root.Q("hud-player-background");
            foreach (string locale in new[] { "ru", "en" })
            {
                root.style.width = locale == "ru" ? 1280 : 1920;
                root.style.height = locale == "ru" ? 720 : 1080;
                ui.SetLanguage(locale);
                session.Combat.Record(Time.realtimeSinceStartup, damaged: true);
                ui.UpdateTarget(null, null, null, false);
                FFView.RequireClass<Image>(root, "ff-combat-frame").style.display = DisplayStyle.None;
                yield return null; yield return null;
                Assert.That(root.Q(className: "ff-time-machine"), Is.Null);
                Assert.That(status.resolvedStyle.backgroundImage.texture,
                    Is.EqualTo(FFWidgets.Texture("ui/" + locale + "/gameplay/player/character_info")));
                Assert.That(danger.image, Is.EqualTo(FFWidgets.Texture("ui/" + locale + "/gameplay/shared/danger")));
                var rect = danger.worldBound;
                var pixels = ReadTargetPixels();
                int row = target.height - 1 - Mathf.FloorToInt(rect.yMin + rect.height * .25f);
                int index = row * target.width;
                Assert.That(pixels[index + Mathf.FloorToInt(rect.center.x)].a, Is.GreaterThan(35));
                Assert.That(pixels[index + Mathf.FloorToInt(rect.xMin + 1)].a, Is.LessThan(5));
                SavePreview("hud-danger-" + locale);
                Assert.That(root.panel.Pick(toggle.worldBound.center), Is.SameAs(toggle));
                Submit(toggle);
                ui.ShowSystemChat(locale == "ru" ? "Всем привет!" : "Hello everyone!");
                yield return null; yield return null;
                Assert.That(options.Get<bool>("chat.show_in_game"), Is.False);
                Assert.That(history.resolvedStyle.visibility, Is.EqualTo(Visibility.Hidden));
                Assert.That(hint.resolvedStyle.visibility, Is.EqualTo(Visibility.Hidden));
                Assert.That(toggle.resolvedStyle.visibility, Is.EqualTo(Visibility.Hidden));
                Assert.That(root.panel.Pick(toggle.worldBound.center), Is.Not.SameAs(toggle));
                SavePreview("chat-folded-" + locale);
                ui.Windows.Open(GameplayWindow.NanoCom);
                ui.UpdateTarget(null, null, null, true);
                yield return null; yield return null;
                Assert.That(history.resolvedStyle.visibility, Is.EqualTo(Visibility.Visible));
                Assert.That(history.contentContainer.childCount, Is.GreaterThan(0));
                Assert.That(input.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(input.customStyle.TryGetValue(new CustomStyleProperty<Color>("--unity-cursor-color"), out var caret), Is.True);
                Assert.That(caret, Is.EqualTo(Color.white));
                SavePreview("chat-open-" + locale);
                ui.CloseWindow();
                yield return null; yield return null;
                Assert.That(history.resolvedStyle.visibility, Is.EqualTo(Visibility.Hidden));
                ui.Windows.Open(GameplayWindow.NanoCom);
                yield return null; yield return null;
                Submit(toggle);
                Assert.That(options.Get<bool>("chat.show_in_game"), Is.True);
                ui.CloseWindow();
                yield return null; yield return null;
                Assert.That(history.resolvedStyle.visibility, Is.EqualTo(Visibility.Visible));
                Assert.That(hint.resolvedStyle.visibility, Is.EqualTo(Visibility.Visible));
                SavePreview("chat-restored-" + locale);
            }
        }

        [UnityTest]
        public IEnumerator TutorialMenuReleasesTheRunningPose()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            owner = new GameObject("Tutorial menu input");
            var tutorial = owner.AddComponent<Tutorial.TutorialController>();
            tutorial.enabled = false;
            var avatar = owner.AddComponent<NativeAvatarPreview>();
            avatar.Apply(PreviewCharacter());
            Assert.That(avatar.IsReady, Is.True, avatar.LastError);
            var motion = avatar.PlayerAnimation;
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var type = typeof(Tutorial.TutorialController);
            type.GetField("avatar", flags).SetValue(tutorial, avatar);
            type.GetProperty(nameof(tutorial.Stage)).SetValue(tutorial, Tutorial.TutorialStages.Get(3, 13));
            foreach (string window in new[] { "mainMenu", "journal" })
            {
                motion.UpdateLocomotion(1, 1, true, false, false, .1f);
                Assert.That(motion.Animator.GetBool("Moving"), Is.True);
                type.GetField(window, flags).SetValue(tutorial, true);
                type.GetMethod("HandleInput", flags).Invoke(tutorial, new object[] { .1f });
                Assert.That(motion.Animator.GetBool("Moving"), Is.False, window);
                Assert.That(motion.Animator.GetInteger("Forward"), Is.Zero, window);
                Assert.That(motion.Animator.GetInteger("Side"), Is.Zero, window);
                type.GetField(window, flags).SetValue(tutorial, false);
            }
        }

        [UnityTest]
        public IEnumerator ChatCaretBlinksAndACommandUsesOneEnter()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            yield return ExerciseChatCaretAndSubmit();
        }

        IEnumerator ExerciseChatCaretAndSubmit()
        {
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var root = panel.Root;
            ui = new GameplayUiController(root, GameplayUiValidationData.Session(), "ru", null, null);
            var input = FFView.RequireClass<TextField>(root, "ff-chat-input");
            var sent = new System.Collections.Generic.List<string>();
            var cursor = new CustomStyleProperty<Color>("--unity-cursor-color");
            float CaretAlpha() => input.customStyle.TryGetValue(cursor, out var color) ? color.a : -1;
            ui.SetChatSender(text => { sent.Add(text); return System.Threading.Tasks.Task.CompletedTask; });
            foreach (var key in new[] { KeyCode.Return, KeyCode.KeypadEnter })
            {
                ui.Windows.Open(GameplayWindow.NanoCom);
                yield return null;
                yield return null;
                input.value = "/help";
                input.SelectRange(input.value.Length, input.value.Length);
                foreach (float alpha in new[] { 0f, 1f })
                {
                    float deadline = Time.realtimeSinceStartup + 2;
                    while (CaretAlpha() != alpha && Time.realtimeSinceStartup < deadline)
                        yield return null;
                    Assert.That(CaretAlpha(), Is.EqualTo(alpha));
                    SavePreview($"chat-{key}-caret-{alpha}");
                }
                // Target the embedded text editor so its own Return handling participates.
                var editor = (VisualElement)input.textSelection;
                using var evt = KeyDownEvent.GetPooled(new Event { type = EventType.KeyDown, keyCode = key });
                evt.target = editor;
                editor.SendEvent(evt);
                Assert.That(sent, Is.EqualTo(new[] { "/help" }));
                Assert.That(input.value, Is.Empty);
                Assert.That(ui.Windows.IsOpen, Is.False);
                sent.Clear();
            }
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
                Assert.That(root.Q("hud-free-chat"), Is.Null);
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
                // Quick chat uses the original district, before the minimap wraps its label.
                const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                var minimap = (GameplayMinimap)typeof(GameplayUiController).GetField("minimap", flags).GetValue(ui);
                minimap.SetDistrict(place);
                Assert.That(root.Q<Label>("hud-minimap-name").text, Is.EqualTo(place));

                foreach (var (control, category) in new[] { ("chat-quick", 12), ("chat-emotes", 16), ("chat-emotes", 18) })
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
                    Assert.That(clip.resolvedStyle.height, Is.EqualTo(72).Within(.1), "Keep the tutorial pointer on the original frame.");
                    Assert.That(clip.resolvedStyle.overflow, Is.EqualTo(Overflow.Visible));
                    Assert.That(portrait.worldBound.width, Is.EqualTo(72 * scale).Within(.8));
                    Assert.That(portrait.worldBound.height, Is.EqualTo(160 * scale).Within(.8));
                    Assert.That(portrait.worldBound.yMax, Is.EqualTo(clip.worldBound.yMax).Within(.8));
                    Assert.That(clip.worldBound.height, Is.GreaterThan(0), "A bound texture inside a zero-height clip is still invisible.");
                }
                if (size.x == 1264) yield return VerifyNanoPortraitPixels(root);
                Assert.That(ui.Windows.Open(GameplayWindow.NanoCom), Is.True);
                yield return WaitForGameTime(.6f);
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
                Assert.That(root.Q("nano-inventory-slots").Query<Button>().ToList().Count, Is.EqualTo(GameplayUiCatalog.Load().NanoIds.Count()));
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
            yield return WaitForGameTime(.6f);
            Submit(FFView.Require<Button>(root, "settings"));
            Assert.That(settingsRequests, Is.EqualTo(1)); Assert.That(ui.InputBlocked, Is.False);
            ui.Windows.Open(GameplayWindow.NanoCom);
            yield return WaitForGameTime(.6f);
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

        [UnityTest]
        public IEnumerator NanoPortraitPausesAndRecoversItsRenderTarget()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var panel = CreateOffscreenPanel();
            yield return panel.WaitForRoot();
            var portrait = new Image { style = { width = 72, height = 160 } };
            panel.Root.Add(portrait);
            var stageOwner = new GameObject("Nano portrait lifecycle");
            stageOwner.transform.SetParent(owner.transform, false);
            var stage = stageOwner.AddComponent<GameplayNanoRenderStage>();
            stage.Bind(0, portrait, GameplayUiCatalog.Load().Nano(1).NanoModelResource, 0);
            float deadline = Time.realtimeSinceStartup + 20;
            while (!portrait.image && Time.realtimeSinceStartup < deadline) yield return null;
            var camera = stage.GetComponentInChildren<Camera>();
            var animation = stage.GetComponentInChildren<Animation>();
            var original = portrait.image as RenderTexture;
            Assert.True(original && original.IsCreated());
            Assert.True(camera && camera.enabled && camera.targetTexture == original);
            Assert.True(animation && animation.enabled);

            stage.enabled = false;
            Assert.False(camera.enabled);
            Assert.False(animation.enabled);
            yield return null;
            stage.enabled = true;
            yield return null;
            Assert.True(camera.enabled && animation.enabled);
            Assert.AreSame(original, camera.targetTexture, "A normal pause must keep the allocated portrait.");

            stageOwner.SetActive(false);
            Assert.False(camera.enabled);
            Assert.False(animation.enabled);
            camera.targetTexture = null;
            portrait.image = null;
            original.Release();
            stageOwner.SetActive(true);
            Assert.False(camera.enabled, "Never render to the game window before a target is ready.");
            yield return null;
            var restored = portrait.image as RenderTexture;
            Assert.True(restored && restored.IsCreated());
            Assert.AreSame(restored, camera.targetTexture);
            Assert.True(camera.enabled && animation.enabled);
            Assert.That(stage.GetComponentsInChildren<Camera>().Length, Is.EqualTo(1));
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

        void SavePreview(string name) => SavePreview(name, target.width, target.height);

        void SavePreview(string name, int width, int height)
        {
            var previous = RenderTexture.active;
            var image = new Texture2D(width, height, TextureFormat.RGBA32, false);
            try
            {
                RenderTexture.active = target; image.ReadPixels(new Rect(0,target.height-height,width,height),0,0); image.Apply();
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
