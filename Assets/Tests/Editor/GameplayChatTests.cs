using System;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FFOne.Network;
using FFOne.Content;
using FFOne.UI;
using NUnit.Framework;
using UnityEngine.TextCore.Text;
using UnityEngine.UIElements;

namespace FFOne.Tests
{
    public sealed partial class NetworkSessionTests
    {
        [Test]
        public async Task FreeChatUsesLoadedShardAndDisplaysOnlyAuthoritativeBroadcast()
        {
            using (var loginListener = new LoginFixture())
            using (var shardListener = new LoginFixture())
            using (var client = new FusionClient())
            {
                Assert.ThrowsAsync<InvalidOperationException>(async () => await client.SendFreeChatAsync("Hello"));
                var loggingIn = client.LoginAsync("127.0.0.1", loginListener.Port, "tester", "password");
                using (var loginSocket = await loginListener.Accept())
                {
                    var loginStream = loginSocket.GetStream();
                    await ReadFrame(loginStream); await SendLogin(loginStream, 1, false); await loggingIn;
                    var entering = client.EnterWorldAsync(1234);
                    await AssertSelection(loginStream, 1); await SendTicket(loginStream, shardListener.Port);
                    using (var shardSocket = await shardListener.Accept())
                    {
                        var stream = shardSocket.GetStream(); await AcceptShardEntry(stream, true); await entering;
                        Assert.ThrowsAsync<InvalidOperationException>(async () => await client.SendFreeChatAsync("Loading"));
                        var loading = client.CompleteLoadingAsync();
                        Assert.That(Protocol0104.DecodeFrame(await ReadFrame(stream), ShardKey, 1).PacketType, Is.EqualTo(0x1300008dU));
                        await WriteFrame(stream, 0x310000f9, new byte[4], Protocol0104.FrontendKey); await loading;
                        await client.SendFreeChatAsync("Привет, мир!");
                        var request = Protocol0104.DecodeFrame(await ReadFrame(stream), ShardKey, 2);
                        Assert.That(request.PacketType, Is.EqualTo(ProtocolChat.Request));
                        Assert.That(request.Payload.Length, Is.EqualTo(260));
                        Assert.That(Protocol0104.ReadUtf16(request.Payload, 0, 128), Is.EqualTo("Привет, мир!"));
                        Assert.That(Protocol0104.Read32(request.Payload, 256), Is.Zero);
                        Assert.That(client.TryDequeueEvent(out _), Is.False, "Sending does not fabricate a successful local echo.");
                        var response = new byte[264]; Protocol0104.Write32(response, 0, 42);
                        Protocol0104.WriteUtf16(response, 4, 128, "Привет, мир!");
                        await WriteFrame(stream, ProtocolChat.Success, response, Protocol0104.FrontendKey);
                        // A subsequent heartbeat is a deterministic barrier proving the receive pump has queued chat.
                        await WriteFrame(stream, 0x310000d0, new byte[4], Protocol0104.FrontendKey);
                        Assert.That(Protocol0104.DecodeFrame(await ReadFrame(stream), ShardKey, 3).PacketType, Is.EqualTo(0x13000075U));
                        Assert.That(client.TryDequeueEvent(out var received), Is.True);
                        Assert.That(ProtocolChat.TryDecode(received.Frame, out var message), Is.True);
                        Assert.That(message.PlayerId, Is.EqualTo(42)); Assert.That(message.Text, Is.EqualTo("Привет, мир!"));
                        Assert.That(message.Kind, Is.EqualTo(ChatMessageKind.Message));
                    }
                }
            }
        }
    }

    public sealed class GameplayChatTests
    {
        [TestCase("en")]
        [TestCase("ru")]
        public void OnlyLocalTemplatesAreEditableWhenChatTextMatches(string language)
        {
            const string key = "ui.chat.command.nano.rejected";
            var root = new VisualElement();
            var session = GameplayUiValidationData.Session();
            using var ui = new GameplayUiController(root, session, language, null, null);
            ui.ReceiveChat(new ProtocolFrame(0x31000054, ProtocolTravel.Words(session.Snapshot.PlayerId, 73)));
            string text = LocalizationCatalog.Lookup(key, language).Replace("{error}", "73");
            var server = new byte[1026];
            Protocol0104.WriteUtf16(server, 2, 512, text);
            ui.ReceiveChat(new ProtocolFrame(ProtocolChat.ServerMessage, server));
            var player = new byte[264];
            Protocol0104.Write32(player, 0, session.Snapshot.PlayerId);
            Protocol0104.WriteUtf16(player, 4, 128, text);
            ui.ReceiveChat(new ProtocolFrame(ProtocolChat.Success, player));
            ui.ShowSystemChat(text);

            var rows = root.Query<Label>(className: "ff-chat-message").ToList();
            Assert.AreEqual(text, rows[^4].text);
            Assert.AreEqual(key, LocalizationTarget.Key(rows[^4]));
            foreach (var row in rows.Skip(rows.Count - 3))
            {
                StringAssert.EndsWith(text, row.text);
                Assert.That(LocalizationTarget.IsExcluded(row), Is.True);
                Assert.That(LocalizationTarget.Key(row), Is.Null);
            }
        }

        [Test]
        public void ChatPreviewReusesOriginalAmountAndTimestampAfterRebuild()
        {
            const string key = "ui.hud.chat.reward.taros";
            const string timestamp = "[15:31:45] ";
            var line = ChatLine.Localized(key, text => text.Replace("{amount}", "25").Replace("{total}", "405"));
            var root = new VisualElement();
            var label = new Label();
            root.Add(label);
            line.Present(label, "en", timestamp);
            var original = LocalizationCatalog.Preview;
            try
            {
                LocalizationCatalog.Preview = new LocalizationPatch(Guid.NewGuid().ToString("N"),
                    (id, locale) => id == key ? "Total {total} (+{amount})" : LocalizationCatalog.Original(id, locale));
                LocalizationTarget.Refresh(root, key, "en");
                Assert.AreEqual(timestamp + "Total 405 (+25)", label.text);
                var rebuilt = new Label();
                line.Present(rebuilt, "en", timestamp);
                Assert.AreEqual(label.text, rebuilt.text);
                Assert.AreEqual(key, LocalizationTarget.Key(rebuilt));
            }
            finally { LocalizationCatalog.Preview = original; }
        }

        [Test]
        public void CommandHintsCoverBothLocalesAndRespectFreeChatPermissions()
        {
            var english = ChatCommandCatalog.For("en");
            var russian = ChatCommandCatalog.For("ru");
            Assert.That(english.Select(c => c.Name), Is.Unique);
            Assert.That(russian.Select(c => c.Name), Is.EqualTo(english.Select(c => c.Name)));
            Assert.That(english.Where(c => c.Available('!', 1)).Select(c => c.Name), Is.EquivalentTo(
                "help ping about redeem refresh registerall unregisterall perms level levelx whois startquest deletequest timescale user followme unfollowme queryai changeai reload ban_a ban_i unban".Split(' ')));
            Assert.That(english.Where(c => c.Available('/', 99)).Select(c => c.Name), Is.EquivalentTo(
                "help ping about cashmall redeem refresh registerall unregisterall perms".Split(' ')));
            Assert.That(english.Where(c => c.Available('/', 50) && !c.Available('/', 51)).Select(c => c.Name), Is.EquivalentTo(
                ("level levelx whois startquest deletequest admin wind timescale viewloc viweloc viewid viewcol viewnetinfo hideui qinven tasklog rule " +
                 "fly speed jump batteryW batteryN taro taros fm fusionmatter hp health warp goto item itemN itemQ nano " +
                 "nanoArr nanoskill nano_active nano_equip nano_unequip task mission equipitem chnum chinfo chwarp").Split(' ')));
            Assert.That(english.Count(c => c.Kind == ChatCommandKind.Server && c.Available('/', 30) && !c.Available('/', 31)), Is.EqualTo(9));
            Assert.That(ChatCommandCatalog.Find("!nano", "en"), Is.Null);
            foreach (var language in new[] { "ru", "en" })
            foreach (var command in ChatCommandCatalog.For(language))
            {
                Assert.That(command.Description, Is.Not.Empty);
                Assert.That(command.Example.Split(' ')[0], Is.EqualTo(command.Name));
                Assert.That(ChatCommandCatalog.Find("/" + command.Name.ToUpperInvariant(), language), Is.SameAs(command));
                Assert.DoesNotThrow(() => ProtocolChat.FreeChatPayload("/" + command.Example));
            }
        }

        [Test]
        public void CommandCompletionKeepsArgumentsAndOnlyInsertsExplicitChoices()
        {
            var root = FFView.InstantiateClass("ui/views/Retrobution/Chat", "ff-chat-root");
            GameplayChatPresentation.Configure(root);
            var input = root.Q<TextField>(className: "ff-chat-input");
            var panel = root.Q(className: "ff-chat-hints");
            var hints = new ChatCommandHints(panel, input, subject =>
                subject == "npc" ? new[] { (42, "Computress") } : Array.Empty<(int, string)>());
            void Type(string text, int access = 1)
            {
                input.value = text;
                hints.Refresh("ru", access);
            }
            foreach (string text in new[] { "", "ordinary /item", "!item", "/unknown" })
            {
                Type(text);
                Assert.False(hints.Visible);
                Assert.False(hints.HandleKey(UnityEngine.KeyCode.UpArrow));
            }
            Type("/perms ", 99);
            Assert.That(panel.Q<Label>(className: "ff-chat-description").text, Does.Not.Contain("изменения"));
            Type("/ban", 31);
            Assert.False(hints.Visible);
            Type("/IT");
            Assert.True(hints.HandleKey(UnityEngine.KeyCode.Tab));
            Assert.AreEqual("/item ", input.value);
            Type("/item 0 1 ");
            Assert.That(panel.Q<Label>(className: "ff-chat-hints-keys").text, Does.Contain("кол-во"));
            Assert.That(panel.Q<Label>(className: "ff-chat-example").text, Does.Contain("/item 0 1 1"));
            hints.HandleKey(UnityEngine.KeyCode.Tab);
            Assert.AreEqual("/item 0 1 ", input.value);
            Type("!user ");
            hints.HandleKey(UnityEngine.KeyCode.DownArrow);
            hints.HandleKey(UnityEngine.KeyCode.Tab);
            Assert.AreEqual("!user off", input.value);
            Type("/viewloc mob of");
            hints.HandleKey(UnityEngine.KeyCode.Tab);
            Assert.AreEqual("/viewloc mob off", input.value);
            Type("/viewloc player on u");
            hints.HandleKey(UnityEngine.KeyCode.Tab);
            Assert.AreEqual("/viewloc player on unity", input.value);
            Type("/viewloc npc comp");
            hints.HandleKey(UnityEngine.KeyCode.Tab);
            Assert.AreEqual("/viewloc npc 42", input.value);
            Type("/viewloc npc 15 u");
            hints.HandleKey(UnityEngine.KeyCode.Tab);
            Assert.AreEqual("/viewloc npc 15 unity", input.value);
            Type("/viewloc cam");
            hints.HandleKey(UnityEngine.KeyCode.Tab);
            Assert.AreEqual("/viewloc camera", input.value);
            Type("/changeai mob a");
            hints.HandleKey(UnityEngine.KeyCode.Tab);
            Assert.AreEqual("/changeai mob always", input.value);
            Assert.False(hints.HandleKey(UnityEngine.KeyCode.Return));
            hints.Hide();
            Assert.False(hints.Visible);
        }

        [Test]
        public void LocationAcceptsOnlyMatchingSubjectsIdsAndCoordinateSystems()
        {
            Assert.True(ChatLocation.TryParse(Array.Empty<string>(), out var player));
            Assert.AreEqual("all", player.Subject);
            var position = new UnityEngine.Vector3(-3, 5, 800);
            Assert.That(player.Position(position, 180), Does.Contain("-300  80000  500"));
            Assert.True(ChatLocation.TryParse(new[] { "Npc", "42", "unITY" }, out var npc));
            Assert.AreEqual(42, npc.Id);
            Assert.AreEqual("npc", npc.Subject);
            Assert.That(npc.Position(position, 180), Does.Contain("-3.00  5.00  800.00"));
            Assert.True(ChatLocation.TryParse(new[] { "tile" }, out var tile));
            Assert.That(tile.Position(position, 180), Does.Contain("-1  1"));
            foreach (string value in new[] { "npc", "mob", "pc", "target", "nano", "shiny", "transport", "camera", "player" })
                Assert.True(ChatLocation.TryParse(new[] { value, "server" }, out _), value);
            Assert.True(ChatLocation.TryParse(new[] { "off" }, out var off));
            Assert.AreEqual("all", off.Subject);
            Assert.False(off.Enabled.Value);
            foreach (string bad in new[] { "mob -1", "camera 5", "off server", "npc wrong", "npc 1 2", "tile foo", "abc", "npc off 3", "pc on -1", "mob on off", "self 2" })
                Assert.False(ChatLocation.TryParse(bad.Split(' '), out _), bad);
        }

        [Test]
        public void LocationGroupsToggleIndependentlyAndRetainTheirOwnFormatsAndIds()
        {
            var groups = new ChatLocations();
            bool Apply(string args)
            {
                Assert.True(ChatLocation.TryParse(args.Split(' ', StringSplitOptions.RemoveEmptyEntries), out var query), args);
                return groups.Apply(query);
            }
            Assert.False(groups.HasLabels);
            Assert.True(Apply("npc"));
            Assert.True(Apply("MOBS on unity"));
            Assert.True(Apply("players tile"));
            Assert.AreEqual("tile", groups.For("self", 4)?.Format);
            Assert.AreEqual("tile", groups.For("pc", 5)?.Format);
            Assert.True(Apply("npc on 42 server"));
            Assert.IsNull(groups.For("npc", 41));
            Assert.AreEqual("server", groups.For("npc", 42)?.Format);
            Assert.False(Apply("npc off"));
            Assert.IsNull(groups.For("npc", 42));
            Assert.AreEqual("unity", groups.For("mob", 42)?.Format);
            Assert.False(Apply("mob"));
            Assert.True(groups.HasLabels);
            Assert.False(Apply("player off"));
            Assert.False(groups.HasLabels);
            Assert.True(Apply("camera unity"));
            Assert.False(groups.HasLabels);
            Assert.True(Apply("self"));
            Assert.IsNull(groups.For("pc", 2));
            Assert.False(Apply("off"));
            Assert.IsNull(groups.For("camera"));
            Assert.True(Apply(""));
            foreach (string key in new[] { "npc", "mob", "self", "pc", "shiny", "nano", "transport" })
                Assert.IsTrue(groups.For(key, 1).HasValue, key);
            Assert.False(Apply(""));
            Assert.False(groups.HasLabels);
        }

        [Test]
        public void CommandLevelBroadcastUpdatesOnlyTheNamedPlayerAndKeepsNanos()
        {
            var session = new GameplayUiSession(level => new GameplayLevelLimits(level * 100, level * 1000));
            session.SetWorld(GameplayUiValidationData.Entry());
            var original = session.Snapshot;
            var bytes = new byte[8];
            var frame = new ProtocolFrame(ProtocolWorld.PlayerLevelChanged, bytes);
            Protocol0104.Write32(bytes, 0, original.PlayerId + 1);
            Protocol0104.Write16(bytes, 4, 10);
            Assert.False(session.ApplyFrame(frame));
            Assert.That(session.Snapshot, Is.SameAs(original));
            var peers = new WorldEntitySession(original.PlayerId);
            var enter = new byte[232];
            Protocol0104.Write32(enter, 0, original.PlayerId + 1);
            Assert.True(peers.Apply(new ProtocolFrame(ProtocolWorld.PlayerEnter, enter)));
            Assert.True(peers.Apply(frame));
            Assert.True(peers.TryGet(WorldEntityKind.Player, original.PlayerId + 1, out var peer));
            Assert.AreEqual(10, peer.Character.Level);
            Protocol0104.Write32(bytes, 0, original.PlayerId);
            Assert.True(session.ApplyFrame(frame));
            Assert.AreEqual(10, session.Snapshot.Level);
            Assert.AreEqual(1000, session.Snapshot.MaxHp);
            Assert.AreEqual(10000, session.Snapshot.MaxFusionMatter);
            Assert.AreEqual(original.FusionMatter, session.Snapshot.FusionMatter);
            Assert.That(session.Snapshot.Nanos, Is.SameAs(original.Nanos));
            Protocol0104.Write16(bytes, 4, 37);
            Assert.Throws<ProtocolException>(() => session.ApplyFrame(frame));
            Assert.Throws<ProtocolException>(() => session.ApplyFrame(new ProtocolFrame(ProtocolWorld.PlayerLevelChanged, new byte[6])));
            Assert.AreEqual(10, session.Snapshot.Level);
        }

        [Test]
        public void AutomaticMenuActionsUseOnlyControllerBindings()
        {
            var asset = UnityEditor.AssetDatabase.LoadAssetAtPath<UnityEngine.InputSystem.InputActionAsset>(
                "Assets/InputSystem_Actions.inputactions");
            Assert.IsNull(asset.FindActionMap("Player"));
            foreach (string action in new[] { "Navigate", "Submit", "Cancel" })
            {
                var input = asset.FindAction("UI/" + action, true);
                Assert.That(input.bindings.Count, Is.Positive);
                foreach (var binding in input.bindings)
                {
                    if (binding.isComposite) continue;
                    Assert.That(binding.path, Does.StartWith("<Joystick>/"), action);
                }
            }
        }

        [Test]
        public void SectorWelcomeHasLocalizedTextAndAnExactVoiceTake()
        {
            var catalog = GameplayUiCatalog.Load();
            var english = catalog.FirstUseMessage(46, "en");
            var russian = catalog.FirstUseMessage(46, "ru");
            Assert.That(russian.message, Is.Not.Empty.And.Not.EqualTo(english.message));
            Assert.That(russian.duration, Is.EqualTo(15));
            Assert.That(russian.cue, Is.EqualTo("Computress_FirstUse13"));
            var clip = ContentAssets.Load<UnityEngine.AudioClip>("audio/voice/en/computress/firstuse13");
            Assert.That(clip, Is.Not.Null);
            Assert.That(clip.length, Is.GreaterThan(0));
            var view = FFView.InstantiateClass("ui/views/GameplayPrompt", "ff-world-welcome");
            Assert.That(view.Q<Label>(className: "ff-world-welcome-body").enableRichText, Is.False);
            Assert.That(view.Q<Button>(className: "ff-world-welcome-dismiss"), Is.Not.Null);
            Assert.That(view.pickingMode, Is.EqualTo(PickingMode.Ignore));
            var speech = FFView.InstantiateRoot("ui/views/Retrobution/WorldSpeech");
            foreach (var label in new[] { speech.Q<Label>(), view.Q<Label>(className: "ff-world-welcome-body") })
            {
                Assert.That(label.ClassListContains("ff-label"), Is.True);
                Assert.That(label.ClassListContains("ff-bubble-copy"), Is.True);
            }
        }

        [Test]
        public void ChatUsesSourceTypographyAndKeepsTheLeftScrollbarVisible()
        {
            var chat = FFView.Instantiate("ui/views/Retrobution/Chat", "chat-root");
            GameplayChatPresentation.Configure(chat);
            var history = chat.Q<ScrollView>("chat-history");
            Assert.That(history.horizontalScrollerVisibility, Is.EqualTo(ScrollerVisibility.Hidden));
            Assert.That(history.verticalScrollerVisibility, Is.EqualTo(ScrollerVisibility.AlwaysVisible));
            Assert.False(history.focusable);
            Assert.False(history.verticalScroller.slider.focusable);
            GameplayChatPresentation.SetActive(chat, true);
            Assert.True(history.verticalScroller.slider.focusable);
            GameplayChatPresentation.SetActive(chat, false);
            Assert.False(history.verticalScroller.lowButton.focusable);
            Assert.False(history.verticalScroller.highButton.focusable);
            var jeffe = ContentAssets.Load<FontAsset>("fonts/jeffe-sdf");
            var chalet = ContentAssets.Load<FontAsset>("fonts/chaletbook-regular-sdf");
            Assert.That(jeffe, Is.Not.Null); Assert.That(chalet, Is.Not.Null);
            foreach (string id in new[] { "chat-all-label", "chat-friend-label", "chat-group-label", "chat-active-tab-label" })
                Assert.That(chat.Q<Label>(id).style.unityFontDefinition.value.fontAsset, Is.EqualTo(jeffe), id);
            Assert.That(chat.Q<Label>("chat-inactive-hint").style.unityFontDefinition.value.fontAsset, Is.EqualTo(chalet));
        }

        [Test]
        public void FixedTextFieldRejectsOverflowNulEmptyAndInvalidSurrogatesWithoutTruncation()
        {
            Assert.That(ProtocolChat.FreeChatPayload(new string('я', 127)).Length, Is.EqualTo(260));
            Assert.Throws<ArgumentException>(() => ProtocolChat.FreeChatPayload(new string('я', 128)));
            Assert.Throws<ArgumentException>(() => ProtocolChat.FreeChatPayload("hidden\0suffix"));
            Assert.Throws<ArgumentException>(() => ProtocolChat.FreeChatPayload(" \t "));
            Assert.Throws<EncoderFallbackException>(() => ProtocolChat.FreeChatPayload("\ud800"));
            Assert.That(Protocol0104.ReadUtf16(ProtocolChat.FreeChatPayload("/help"), 0, 128), Is.EqualTo("/help"));
        }

        [Test]
        public void RepliesKeepRejectionsSeparateAndRejectMalformedTextAndSizes()
        {
            var payload = new byte[264]; Protocol0104.Write32(payload, 0, 17);
            Protocol0104.WriteUtf16(payload, 4, 128, "<b>text</b>");
            Assert.That(ProtocolChat.TryDecode(new ProtocolFrame(ProtocolChat.Failure, payload), out var failure), Is.True);
            Assert.That(failure.Kind, Is.EqualTo(ChatMessageKind.Rejected)); Assert.That(failure.ErrorCode, Is.EqualTo(17));
            Assert.That(failure.PlayerId, Is.Zero); Assert.That(failure.Text, Is.EqualTo("<b>text</b>"));
            Assert.That(ProtocolChat.TryDecode(new ProtocolFrame(0x31000031, new byte[12]), out _), Is.False);
            Assert.Throws<ProtocolException>(() => ProtocolChat.TryDecode(new ProtocolFrame(ProtocolChat.Success, new byte[263]), out _));
            for (int i = 0; i < 128; i++) Protocol0104.Write16(payload, 4 + i * 2, 'a');
            Assert.Throws<ProtocolException>(() => ProtocolChat.TryDecode(new ProtocolFrame(ProtocolChat.Success, payload), out _));
            Array.Clear(payload, 0, payload.Length); Protocol0104.Write16(payload, 4, 0xd800);
            Assert.Throws<ProtocolException>(() => ProtocolChat.TryDecode(new ProtocolFrame(ProtocolChat.Success, payload), out _));
        }
    }
}
