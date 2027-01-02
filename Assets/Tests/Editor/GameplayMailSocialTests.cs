using System;
using System.IO;
using System.Linq;
using FFOne.Network;
using FFOne.UI;
using FFOne.World;
using NUnit.Framework;
using UnityEngine;
using UnityEditor;
using FFOne.Content;
using UnityEngine.UIElements;

namespace FFOne.Tests
{
    public sealed class GameplayMailSocialTests
    {
        static ProtocolFrame Frame(uint type, byte[] p) => new ProtocolFrame(type, p);
        static GameplayUiSession Session()
        {
            var p = new byte[2700]; Protocol0104.Write32(p, 0, 51); Protocol0104.Write64(p, 8, 1234); Protocol0104.Write16(p, 1676, -1);
            var s = new GameplayUiSession(_ => null); s.SetWorld(Protocol0104.DecodeWorldEntry(p, 1234)); return s;
        }
        static byte[] Friend(long uid)
        { var p = new byte[76]; p[0] = 7; Protocol0104.Write64(p, 8, uid); Protocol0104.WriteUtf16(p, 20, 9, "Alice"); Protocol0104.WriteUtf16(p, 38, 17, "Unity"); return p; }

        static GameplayUiState GuideState(int level, short guide, int active, params int[] completed)
        {
            var entry = GameplayUiValidationData.Entry();
            entry.Level = level;
            Protocol0104.Write16(entry.RawLoadData, 86, guide);
            Protocol0104.Write32(entry.RawLoadData, 2032, active);
            foreach (int mission in completed)
                entry.RawLoadData[1712 + (mission - 1) / 8] |= (byte)(1 << ((mission - 1) % 8));
            var session = new GameplayUiSession(_ => null);
            session.SetWorld(entry);
            return session.Snapshot;
        }

        [TestCase("en")]
        [TestCase("ru")]
        public void SectorVGuideLettersFollowNormalLevelsAndNumbuhTwoCompletion(string language)
        {
            var first = GameplayUiController.GuideLetters(GuideState(1, 5, 0), language).Single();
            Assert.AreEqual(-613, first.Index);
            Assert.AreEqual(1171, first.Npc);
            Assert.AreEqual(GameplayUiCatalog.Load().MissionLine(252, language), first.Body);
            Assert.IsNotEmpty(first.Sender);
            Assert.IsNotEmpty(first.Body);
            Assert.IsEmpty(GameplayUiController.GuideLetters(GuideState(1, 5, 0, 522), language));
            var before = GameplayUiController.GuideLetters(GuideState(2, 5, 462, 522), language);
            Assert.False(before.Any(m => m.Index == -558));
            Assert.AreEqual(3755, before.Single(m => m.Index == -462).BodyId);
            var after = GameplayUiController.GuideLetters(GuideState(2, 5, 0, 504, 522), language);
            Assert.AreEqual(14100, after.Single(m => m.Index == -558).BodyId);
            Assert.AreEqual(7578, after.Single(m => m.Index == -657).BodyId);
            Assert.That(after.Single(m => m.Index == -657).Body, Does.Contain("1337"));
            Assert.AreEqual(1, after.Count(m => m.Mission == 924));
            var jim = after.Single(m => m.Mission == 924);
            Assert.That(jim.Body, Does.Contain(language == "ru" ? "Джим" : "Jim"));
            Assert.AreNotEqual(FFOne.World.WorldMissionCatalog.Load().Find(617).MentorEmailIds[4], jim.BodyId);
            Assert.AreEqual(after.Count, after.Select(m => (m.Npc, m.BodyId)).Distinct().Count());
            Assert.False(GameplayUiController.GuideLetters(GuideState(2, 1, 0, 504), language).Any(m => m.Index == -558));
        }

        [Test]
        public void HandInLetterOnlyBelongsToTheAcceptedBranch()
        {
            var active = GuideState(6, 1, 271, 68);
            var predecessor = FFOne.World.WorldMissionCatalog.Load().Find(270);
            var actual = new System.Collections.Generic.Dictionary<int, FFOne.World.WorldMissionDefinition>
                { [271] = predecessor };
            var delivered = GameplayUiController.GuideLetters(active, "en", actual).Single(m => m.Mission == 69);
            Assert.AreEqual(712, delivered.Npc);
            Assert.AreEqual(1538, delivered.BodyId);
            Assert.False(GameplayUiController.GuideLetters(active, "en").Any(m => m.Mission == 69));
            var reconnected = GameplayUiController.GuideLetters(GuideState(20, 4, 1492), "en").Single(m => m.Mission == 562);
            Assert.AreEqual(732, reconnected.Npc);
            Assert.AreEqual(7687, reconnected.BodyId);
            Assert.False(GameplayUiController.GuideLetters(GuideState(6, 1, 0, 68, 69), "en", actual)
                .Any(m => m.Mission == 69));
        }

        [Test]
        public void ActiveTaskLettersAndOffersAreIndependentAndDoNotDuplicate()
        {
            var letters = GameplayUiController.GuideLetters(GuideState(2, 5, 613, 504), "en");
            Assert.True(letters.Any(m => m.Index == -558));
            Assert.False(letters.Any(m => m.Index == -613));
            var active = GameplayUiController.GuideLetters(GuideState(2, 5, 657, 504), "en");
            var letter = active.Single(m => m.Mission == 533);
            Assert.False(letter.Offer);
            Assert.AreEqual(730, letter.Npc);
            Assert.AreEqual(3428, letter.BodyId);
            Assert.AreEqual(10825, GameplayUiController.GuideLetters(GuideState(2, 5, 548, 504), "en")
                .Single(m => m.Mission == 512).BodyId);
            Assert.False(GameplayUiController.GuideLetters(GuideState(2, 5, 0, 504, 514, 533, 924), "en")
                .Any(m => m.Index is -558 or -657 or -5271));
        }
        [Test] public void ComposePreserves64BitRecipientUtf16AndSparseInventorySlots()
        {
            var p = ProtocolMail.Compose(9876543210, "Привет", "Первая\nВторая", 20, new[] { new MailAttachment(49, new EquipmentItem { ItemType = 1, ItemId = 67, Option = 3 }) });
            Assert.AreEqual(1164, p.Length); Assert.AreEqual(9876543210, Protocol0104.Read64(p, 0)); Assert.AreEqual("Привет", Protocol0104.ReadUtf16(p, 8, 32));
            Assert.AreEqual("Первая\nВторая", Protocol0104.ReadUtf16(p, 72, 512)); Assert.AreEqual(49, Protocol0104.Read32(p, 1096)); Assert.AreEqual(20, Protocol0104.Read32(p, 1160));
            Assert.AreEqual(90, ProtocolMail.Cost(20, 1));
        }
        [Test] public void MailIntentRejectsDuplicatesOverlongTextAndZeroBasedAttachmentSlot()
        {
            var a = new MailAttachment(4, new EquipmentItem { ItemType = 1, ItemId = 67, Option = 1 });
            Assert.Throws<ArgumentException>(() => ProtocolMail.Compose(2, "", "", 0, new[] { a, a }));
            Assert.Throws<ArgumentException>(() => ProtocolMail.Compose(2, new string('x', 32), "", 0, Array.Empty<MailAttachment>()));
            Assert.Throws<ArgumentOutOfRangeException>(() => ProtocolMail.ItemPayload(1, 0, 0));
            Assert.AreEqual(4, Protocol0104.Read32(ProtocolMail.ItemPayload(1, 49, 4), 12));
            Assert.Throws<ArgumentOutOfRangeException>(() => ProtocolMail.Page(0));
        }
        [Test] public void InboxHeaderIsAlignedAndSummaryRetainsItsServerIndex()
        {
            var p = new byte[1024]; p[0] = 2; Protocol0104.Write64(p, 4, 123); Protocol0104.Write64(p, 12, 777);
            Protocol0104.WriteUtf16(p, 20, 9, "Alice"); Protocol0104.WriteUtf16(p, 38, 17, "Unity"); Protocol0104.WriteUtf16(p, 72, 32, "Тема"); Protocol0104.Write32(p, 204, 1);
            ProtocolMail.TryDecode(Frame(ProtocolMail.ListOk, p), out var u); Assert.AreEqual(2, u.Page); var m = u.Summaries.Single();
            Assert.AreEqual(123, m.Index); Assert.AreEqual(777, m.SenderUid); Assert.AreEqual("Alice Unity", m.Sender); Assert.AreEqual("Тема", m.Subject); Assert.True(m.HasAttachments);
            Protocol0104.Write64(p, 208, 123); Assert.Throws<ProtocolException>(() => ProtocolMail.TryDecode(Frame(ProtocolMail.ListOk, p), out _));
        }
        [Test] public void MailFinancialFailureDoesNotPublishAndReadDoesNotChangeWallet()
        {
            var s = Session(); var old = s.Snapshot; var fail = new byte[12]; Protocol0104.Write64(fail, 0, 44);
            s.ApplyFrame(Frame(ProtocolMail.SendOk + 1, fail)); Assert.AreSame(old, s.Snapshot);
            var read = new byte[1084]; Protocol0104.Write64(read, 0, 44); Protocol0104.Write32(read, 1080, 999);
            s.ApplyFrame(Frame(ProtocolMail.ReadOk, read)); Assert.AreSame(old, s.Snapshot);
            var take = new byte[12]; Protocol0104.Write64(take, 0, 44); Protocol0104.Write32(take, 8, 50);
            s.ApplyFrame(Frame(ProtocolMail.TarosOk, take)); Assert.AreEqual(50, s.Snapshot.Taros);
        }
        [Test] public void GiveItemIsAnAuthoritativePostStateIncludingEmptySlotAndExpiry()
        {
            var s = Session(); var p = new byte[20]; Protocol0104.Write32(p, 0, 1); Protocol0104.Write32(p, 4, 49); GameplayInventoryTests.Item(p, 8, 1, 67, 1); Protocol0104.Write32(p, 16, 1800000000);
            s.ApplyFrame(Frame(0x31000061, p)); Assert.AreEqual(67, s.Snapshot.Inventory[49].ItemId); Assert.AreEqual(1800000000, s.Snapshot.Inventory[49].TimeLimit);
            var before = s.Snapshot; Protocol0104.Write32(p, 4, 50); Assert.Throws<ProtocolException>(() => s.ApplyFrame(Frame(0x31000061, p))); Assert.AreSame(before, s.Snapshot);
            Array.Clear(p, 8, 12); Protocol0104.Write32(p, 4, 49); s.ApplyFrame(Frame(0x31000061, p)); Assert.True(s.Snapshot.Inventory[49].IsEmpty); Assert.AreEqual(67, before.Inventory[49].ItemId);
        }
        [Test] public void FriendSlotsAndPackedPresenceSurviveHolesWithoutInventingUidFromPlayerId()
        {
            var s = new SocialSession(); ProtocolSocial.TryDecode(Frame(ProtocolSocial.Added, Friend(777)), out var added); s.Apply(added);
            var p = new byte[252]; Protocol0104.Write32(p, 0, 25); p[200] = 1; ProtocolSocial.TryDecode(Frame(ProtocolSocial.States, p), out var states); s.Apply(states);
            Assert.AreEqual(777, s.Friends[7].Uid); Assert.AreEqual(25, s.Friends[7].PlayerId); Assert.AreEqual(1, s.Friends[7].State); Assert.Null(s.Friends[0]);
            var remove = ProtocolSocial.Slot(7, 778); ProtocolSocial.TryDecode(Frame(ProtocolSocial.Removed, remove), out var removed); s.Apply(removed); Assert.NotNull(s.Friends[7]);
            Protocol0104.Write64(remove, 0, 777); ProtocolSocial.TryDecode(Frame(ProtocolSocial.Removed, remove), out removed); s.Apply(removed); Assert.Null(s.Friends[7]);
        }
        [Test]
        public void StoredWhispersUseCharacterIdentitiesAndRequireAValidReceiptNumber()
        {
            long id = 0x0102030405060708;
            var bytes = new byte[280];
            Protocol0104.Write64(bytes, 0, id);
            Protocol0104.Write64(bytes, 8, 9876543210);
            Protocol0104.Write64(bytes, 16, 1234);
            Protocol0104.WriteUtf16(bytes, 24, 128, "Привет!");
            Assert.True(ProtocolSocial.TryDecode(Frame(0x31000170, bytes), out var update));
            Assert.AreEqual(id, update.MessageId);
            Assert.AreEqual(9876543210, update.Uid);
            Assert.AreEqual(1234, update.ToUid);
            Assert.AreEqual("Привет!", update.Text);
            CollectionAssert.AreEqual(new byte[] { 8, 7, 6, 5, 4, 3, 2, 1 }, ProtocolSocial.Receipt(update.MessageId));
            Assert.Throws<ProtocolException>(() => ProtocolSocial.TryDecode(Frame(0x31000170, new byte[279]), out _));
            Protocol0104.Write64(bytes, 0, 0);
            Assert.Throws<ProtocolException>(() => ProtocolSocial.TryDecode(Frame(0x31000170, bytes), out _));
            Assert.Throws<ArgumentOutOfRangeException>(() => ProtocolSocial.Receipt(0));
            Assert.True(ProtocolSocial.TryDecode(Frame(ProtocolSocial.WhisperFailed, new byte[272]), out var failure));
            Assert.True(failure.Failed);
        }

        [Test] public void MalformedFriendPageCannotPartiallyReplaceTheProjection()
        {
            var s = new SocialSession(); ProtocolSocial.TryDecode(Frame(ProtocolSocial.Added, Friend(777)), out var added); s.Apply(added);
            var p = new byte[16]; p[13] = 2; Assert.Throws<ProtocolException>(() => ProtocolSocial.TryDecode(Frame(ProtocolSocial.List, p), out _)); Assert.AreEqual(777, s.Friends[7].Uid);
            p[12] = 49; p[13] = 2; Assert.Throws<ProtocolException>(() => ProtocolSocial.TryDecode(Frame(ProtocolSocial.List, p), out _));
        }
        [Test] public void GroupRosterChecksBothCountsAndAllRecordsBeforePublishing()
        {
            var p = new byte[12 + 112]; Protocol0104.Write32(p, 4, 1); Protocol0104.Write32(p, 12, 51); Protocol0104.Write64(p, 16, 1234);
            Protocol0104.WriteUtf16(p, 26, 9, "Alice"); Protocol0104.WriteUtf16(p, 44, 17, "Unity"); Protocol0104.Write16(p, 80, 7); Protocol0104.Write32(p, 84, 300); Protocol0104.Write32(p, 88, 700);
            ProtocolSocial.TryDecode(Frame(ProtocolSocial.Join, p), out var u); var s = new SocialSession(); s.Apply(u); var before = s.Members;
            Assert.AreEqual("Alice Unity", before[0].Name); Assert.AreEqual(7, before[0].Level); Assert.AreEqual(300, before[0].Hp); Assert.AreEqual(700, before[0].MaxHp);
            Protocol0104.Write32(p, 8, 1); Assert.Throws<ProtocolException>(() => ProtocolSocial.TryDecode(Frame(ProtocolSocial.Join, p), out _)); Assert.AreSame(before, s.Members);
            ProtocolSocial.TryDecode(Frame(ProtocolSocial.Left, new byte[1]), out u); s.Apply(u); Assert.IsEmpty(s.Members);
        }
        [Test] public void SocialIntentLayoutsKeepFullUidsAndRequiredPadding()
        {
            var identity = ProtocolSocial.Identity(25, 9876543210); Assert.AreEqual(12, identity.Length); Assert.AreEqual(9876543210, Protocol0104.Read64(identity, 4));
            var accept = ProtocolSocial.Accept(25, true); Assert.AreEqual(16, accept.Length); Assert.AreEqual(1, accept[0]); Assert.AreEqual(25, Protocol0104.Read32(accept, 4));
            var whisper = ProtocolSocial.Whisper(49, 9876543210, "Привет"); Assert.AreEqual(272, whisper.Length); Assert.AreEqual(9876543210, Protocol0104.Read64(whisper, 260)); Assert.AreEqual(49, whisper[268]);
        }
        static System.Collections.IEnumerator VerifyGroupChatEntry(VisualElement root)
        {
            using var client = new FusionClient();
            using var ui = new GameplayUiController(root, GameplayUiValidationData.Session(), "en", null, null);
            // Exercise the normal UI route without a live shard or a refresh request.
            ui.ConfigureSocial(client, new System.Threading.CancellationToken(true), null, null);
            var chat = FFView.RequireClass<VisualElement>(root, "ff-chat-window");
            var list = FFView.RequireClass<VisualElement>(root, "buddy-list-window");
            var manage = FFView.RequireClass<Button>(list, "ff-chat-social");
            var tab = FFView.RequireClass<Button>(chat, "ff-chat-friend");
            ProtocolSocial.TryDecode(Frame(ProtocolSocial.Added, Friend(777)), out var friend);
            ui.Social.Apply(friend);
            var queued = new byte[280];
            Protocol0104.Write64(queued, 0, 101);
            Protocol0104.Write64(queued, 8, 777);
            Protocol0104.Write64(queued, 16, 9001);
            Protocol0104.WriteUtf16(queued, 24, 128, "offline-test");
            ui.ReceiveSocial(Frame(ProtocolSocial.QueuedWhisper, queued));
            ui.ReceiveSocial(Frame(ProtocolSocial.QueuedWhisper, queued));
            Assert.True(tab.ClassListContains("ff-chat-unread"));
            foreach (var (locale, width, caption) in new[] { ("en", 440, "FRIENDS AND GROUP"), ("ru", 325, "ДРУЗЬЯ И ГРУППА") })
            {
                ui.SetLanguage(locale);
                chat.style.width = width;
                Assert.True(ui.Windows.Open(GameplayWindow.NanoCom));
                Submit(FFView.RequireClass<Button>(chat, "ff-chat-all"));
                yield return null; yield return null;
                Assert.AreEqual(DisplayStyle.None, list.resolvedStyle.display);
                var send = FFView.RequireClass<Button>(chat, "ff-chat-send");
                Assert.AreEqual(locale == "ru" ? "ПОСЛАТЬ" : "SEND", FFView.RequireClass<Label>(send, "retro-text").text);
                Submit(FFView.RequireClass<Button>(chat, "ff-chat-group"));
                yield return null; yield return null;
                Assert.AreEqual(DisplayStyle.None, list.resolvedStyle.display);
                Assert.IsNull(chat.Q<Button>(className: "ff-chat-social"));
                Submit(FFView.RequireClass<Button>(chat, "ff-chat-friend"));
                yield return null; yield return null;
                Assert.False(tab.ClassListContains("ff-chat-unread"));
                Assert.AreEqual(1, FFView.RequireClass<ScrollView>(chat, "ff-chat-history")
                    .Query<Label>().ToList().Count(row => row.text?.Contains("offline-test") == true));
                Submit(FFView.RequireClass<Button>(list, "social-buddy-row"));
                var input = FFView.RequireClass<TextField>(chat, "ff-chat-input");
                input.value = "Reply";
                Assert.True(send.enabledSelf, "An offline buddy can receive a message");
                input.value = "";
                Assert.AreEqual(DisplayStyle.Flex, list.resolvedStyle.display);
                Assert.AreEqual(locale == "ru" ? "ЕЩЁ" : "MORE", manage.text);
                Assert.AreEqual(caption, manage.tooltip);
                Assert.That(manage.worldBound.xMin, Is.GreaterThanOrEqualTo(chat.worldBound.xMax));
                Assert.That(manage.worldBound.xMax, Is.LessThanOrEqualTo(root.worldBound.xMax));
                Assert.That(list.worldBound.Contains(manage.worldBound.center));
                Assert.That(root.panel.Pick(manage.worldBound.center), Is.SameAs(manage));
                manage.Focus();
                Assert.That(root.panel.focusController.focusedElement, Is.SameAs(manage));
                Submit(manage);
                yield return null;
                Assert.AreEqual(GameplayWindow.Contacts, ui.Windows.Current);
                var heading = FFView.RequireClass<Label>(ui.Windows.View, "social-title");
                Assert.AreEqual(caption, heading.text);
                Assert.That(heading.resolvedStyle.color.g, Is.GreaterThan(.8f));
                Assert.That(FFView.RequireClass<VisualElement>(ui.Windows.View, "social-window").worldBound.height,
                    Is.LessThan(root.worldBound.height / 2));
                Assert.IsFalse(FFView.RequireClass<Button>(ui.Windows.View, "group-leave").enabledSelf);
                Submit(FFView.RequireClass<Button>(ui.Windows.View, "social-close"));
                Assert.IsFalse(ui.InputBlocked);
                ui.ReceiveSocial(Frame(ProtocolSocial.QueuedWhisper, queued));
                Assert.False(tab.ClassListContains("ff-chat-unread"), "A retry after reading must not raise another alert");
            }

        }

        static System.Collections.IEnumerator VerifyBuddyWarp(VisualElement root, RenderTexture target)
        {
            using var client = new FusionClient();
            using var ui = new GameplayUiController(root, GameplayUiValidationData.Session(), "ru", null, null);
            ui.ConfigureSocial(client, default, null, null);
            const long uid = 9876543210;
            ProtocolSocial.TryDecode(Frame(ProtocolSocial.Added, Friend(uid)), out var friend);
            ui.Social.Apply(friend);
            int calls = 0;
            ui.RequestBuddyWarp = (slot, buddy) =>
            {
                Assert.AreEqual(7, slot);
                Assert.AreEqual(uid, buddy);
                calls++;
                return System.Threading.Tasks.Task.CompletedTask;
            };
            Assert.True(ui.Windows.Open(GameplayWindow.NanoCom));
            Submit(FFView.RequireClass<Button>(root, "ff-chat-friend"));
            yield return null;
            yield return new WaitForSeconds(.6f);
            Submit(FFView.RequireClass<Button>(root, "social-buddy-row"));
            yield return null;
            var warp = FFView.RequireClass<Button>(root, "buddy-warp");
            Assert.True(warp.enabledInHierarchy);
            Assert.That(root.panel.Pick(warp.worldBound.center), Is.SameAs(warp));
            Submit(warp);
            yield return null;
            Assert.Zero(calls);
            SavePreview(target, "buddy-warp-confirm-ru");
            Submit(FFView.RequireClass<Button>(root, "gameplay-prompt-confirm"));
            Assert.AreEqual(1, calls);
            Assert.True(ui.AwaitingTransport);
            var failure = new byte[12];
            Protocol0104.Write64(failure, 0, uid);
            Protocol0104.Write32(failure, 8, 7);
            ui.ReceiveSocial(Frame(0x310000c9, failure));
            yield return null;
            Assert.False(ui.AwaitingTransport);
            Assert.True(warp.enabledInHierarchy);
            Assert.True(FFView.RequireClass<ScrollView>(root, "ff-chat-history").Query<Label>().ToList()
                .Any(label => label.text?.Contains(LocalizationCatalog.Lookup("ui.buddy.warp_timeline", "ru")) == true));
            SavePreview(target, "buddy-warp-timeline-ru");
            Submit(warp);
            yield return null;
            Submit(FFView.RequireClass<Button>(root, "gameplay-prompt-confirm"));
            Assert.AreEqual(2, calls);
            ui.ReceiveSocial(Frame(0x31000101, new byte[1]));
            yield return null;
            Assert.True(ui.AwaitingTransport, "Do not send movement from the origin before the destination arrives.");
            ui.ReceiveSocial(Frame(PacketId.GotoSuccess, ProtocolTravel.Words(101, 202, 303)));
            Assert.False(ui.AwaitingTransport);
            Assert.False(ui.Windows.IsOpen);
            Assert.False(warp.enabledSelf);
        }

        static void Submit(Button button)
        {
            using var evt = NavigationSubmitEvent.GetPooled();
            evt.target = button;
            button.SendEvent(evt);
        }

        static void VerifyGuideReceipts(VisualElement root)
        {
            long uid = DateTime.UtcNow.Ticks;
            string key = "FFOne.GuideMail.Read." + uid;
            void Open(long character, bool unread)
            {
                var entry = GameplayUiValidationData.Entry();
                entry.CharacterUid = character;
                Protocol0104.Write64(entry.RawLoadData, 4, character);
                Protocol0104.Write32(entry.RawLoadData, 2032, 0);
                Protocol0104.Write32(entry.RawLoadData, 2500, 0);
                var session = new GameplayUiSession(_ => null);
                session.SetWorld(entry);
                using var ui = new GameplayUiController(root, session, "ru", null, null);
                ui.ConfigureSocial(null, default, null, null);
                Assert.True(ui.Windows.Open(GameplayWindow.NanoCom));
                var badge = FFView.RequireClass<Label>(ui.Windows.View, "nanocom-mail-alert");
                Assert.That(badge.ClassListContains("nanocom-mail-alert--visible"), Is.EqualTo(unread));
                if (!unread || character != uid) return;
                ui.Windows.Close();
                Assert.True(ui.Windows.Open(GameplayWindow.Mail));
                Assert.AreEqual("252", PlayerPrefs.GetString(key));
                var body = FFView.RequireClass<Label>(ui.Windows.View, "mail-detail-body");
                var title = FFView.RequireClass<Label>(ui.Windows.View, "mail-detail-subject");
                var row = FFView.RequireClass<Label>(ui.Windows.View, "mail-row-subject");
                Assert.AreEqual("content.tabledata.mission.mission_string.252.str_name_string", LocalizationTarget.Key(body));
                Assert.IsNotEmpty(LocalizationTarget.Key(title));
                Assert.AreEqual(LocalizationTarget.Key(title), LocalizationTarget.Key(row));
            }

            try
            {
                Open(uid, true);
                Open(uid, false);
                Open(uid + 1, true);
            }
            finally
            {
                PlayerPrefs.DeleteKey(key);
            }
        }

        static System.Collections.IEnumerator VerifyMailDraft(VisualElement root, RenderTexture target)
        {
            using var ui = new GameplayUiController(root, GameplayUiValidationData.Session(), "en", null, null);
            ui.Social.Apply(new SocialUpdate
            {
                Type = ProtocolSocial.List,
                Friends = new[]
                {
                    new FriendInfo { Slot = 7, Uid = 9002, First = "Luna", Last = "Aurora" },
                    new FriendInfo { Slot = 8, Uid = 9876543210, First = "Max", Last = "Stone" }
                }
            });
            TextField Field(string role) => FFView.RequireClass<TextField>(ui.Windows.View, role);
            DropdownField Friends() => FFView.RequireClass<DropdownField>(ui.Windows.View, "mail-friend");
            void Compose() => Submit(FFView.RequireClass<Button>(ui.Windows.View, "mail-compose"));
            int sendCount = 0;
            (long uid, string subject, string body, int amount, MailAttachment[] items) sent = default;
            ui.RequestSendMail = (uid, subject, body, amount, items) =>
            {
                sendCount++;
                sent = (uid, subject, body, amount, items.ToArray());
                return System.Threading.Tasks.Task.CompletedTask;
            };
            Assert.True(ui.Windows.Open(GameplayWindow.Mail));
            yield return null;
            Compose();
            Assert.AreEqual("9002", Field("mail-recipient").value);
            Friends().index = 1;
            Field("mail-subject").value = "Привет!";
            Field("mail-body").value = "Первая строка\nSecond line";
            Field("mail-taros").value = "20";
            Submit(FFView.Require<Button>(ui.Windows.View, "mail-inventory-0"));
            Submit(FFView.RequireClass<Button>(root, "gameplay-prompt-confirm"));

            foreach (var locale in new[] { "ru", "en" })
            {
                ui.SetLanguage(locale);
                yield return null;
                yield return null;
                Assert.AreEqual("9876543210", Field("mail-recipient").value);
                Assert.AreEqual("Max Stone", Friends().value);
                Assert.AreEqual("Привет!", Field("mail-subject").value);
                Assert.AreEqual("Первая строка\nSecond line", Field("mail-body").value);
                Assert.AreEqual("20", Field("mail-taros").value);
                Assert.True(FFView.Require<Button>(ui.Windows.View, "inventory-slot-0").ClassListContains("mail-item-attached"));
                Assert.That(FFView.RequireClass<Label>(ui.Windows.View, "mail-cost").text, Does.Contain("90"));
                SavePreview(target, "mail-draft-" + locale);
                Submit(FFView.RequireClass<Button>(ui.Windows.View, "mail-send"));
                yield return null;
                yield return null;
                var confirmation = FFView.RequireClass<Label>(root, "gameplay-prompt-body").text;
                Assert.That(confirmation, Does.Contain("Max Stone").And.Contain("9876543210"));
                Assert.That(confirmation, Does.Contain(LocalizationCatalog.Lookup("ui.mail_presentation.to_uid", locale)));
                Assert.That(confirmation, Does.Contain(LocalizationCatalog.Lookup("ui.mail.pay_postage", locale).Replace("{cost}", "90")));
                SavePreview(target, "mail-confirm-" + locale);
                Submit(FFView.RequireClass<Button>(root, "gameplay-prompt-cancel"));
            }

            Assert.AreEqual(0, sendCount);
            Submit(FFView.RequireClass<Button>(ui.Windows.View, "mail-send"));
            Submit(FFView.RequireClass<Button>(root, "gameplay-prompt-confirm"));
            Assert.True(ui.MailBusy);
            Assert.AreEqual(1, sendCount);
            Assert.AreEqual(9876543210L, sent.uid);
            Assert.AreEqual("Привет!", sent.subject);
            Assert.AreEqual("Первая строка\nSecond line", sent.body);
            Assert.AreEqual(20, sent.amount);
            Assert.AreEqual(0, sent.items.Single().InventorySlot);
            var failure = new byte[12];
            Protocol0104.Write64(failure, 0, 9876543210);
            Protocol0104.Write32(failure, 8, 9);
            ui.ReceiveSocial(Frame(ProtocolMail.SendOk + 1, failure));
            Assert.False(ui.MailBusy);
            Assert.AreEqual("9876543210", Field("mail-recipient").value);
            Assert.True(FFView.Require<Button>(ui.Windows.View, "inventory-slot-0").ClassListContains("mail-item-attached"));
            Field("mail-recipient").value = "12345678901";
            Field("mail-taros").value = "";
            ui.SetLanguage("ru");
            Assert.AreEqual("12345678901", Field("mail-recipient").value);
            Assert.IsEmpty(Friends().value);
            Assert.IsEmpty(Field("mail-taros").value);
            Assert.AreEqual("Первая строка\nSecond line", Field("mail-body").value);
            Assert.True(ui.CloseWindow());
            Assert.True(ui.Windows.Open(GameplayWindow.Mail));
            Compose();
            Assert.AreEqual("9002", Field("mail-recipient").value);
            Assert.IsEmpty(Field("mail-subject").value);
            Assert.IsEmpty(Field("mail-body").value);
            Assert.AreEqual("0", Field("mail-taros").value);
            Assert.False(FFView.Require<Button>(ui.Windows.View, "inventory-slot-0").ClassListContains("mail-item-attached"));
        }

        static System.Collections.IEnumerator VerifyStationPreset(VisualElement root, RenderTexture target)
        {
            using var client = new FusionClient();
            var session = GameplayUiValidationData.Session();
            var entry = GameplayUiValidationData.Entry();
            Protocol0104.Write16(entry.RawLoadData, 244, 7);
            Protocol0104.Write16(entry.RawLoadData, 246, ProtocolItemUse.NanoSummonerId);
            Protocol0104.Write32(entry.RawLoadData, 248, 10);
            session.SetWorld(entry);
            using var ui = new GameplayUiController(root, session, "en", null, null);
            ui.ConfigureTravel(client, default, entry);
            session.Inventory.SetItemUser(null, (_, _) => System.Threading.Tasks.Task.CompletedTask);
            ui.PresetServer = "test." + Guid.NewGuid().ToString("N");
            string key = $"FFOne.NanoPreset.{ui.PresetServer}.{session.Snapshot.CharacterUid}.0";
            var sent = new System.Collections.Generic.List<(int slot, int id)>();
            ui.RequestNanoSlot = (slot, id) =>
            {
                sent.Add((slot, id));
                return System.Threading.Tasks.Task.CompletedTask;
            };
            void Acknowledge(int slot, int id)
            {
                var payload = new byte[8];
                Protocol0104.Write16(payload, 0, id == 0 ? slot : id);
                if (id > 0) Protocol0104.Write16(payload, 2, slot);
                var reply = Frame(id == 0 ? ProtocolGameplay.NanoUnequipSuccess : ProtocolGameplay.NanoEquipSuccess, payload);
                Assert.True(session.ApplyFrame(reply));
                ui.ReceiveNanoStation(reply);
            }
            System.Collections.IEnumerator OpenStation()
            {
                var npc = new WorldEntity { Kind = WorldEntityKind.Npc, NpcType = 640, Id = 10640, Hp = 1 };
                Assert.True(ui.OpenNpcTravel(npc, WorldNpcCatalog.Load().Find(640)));
                yield return new WaitForSecondsRealtime(.65f);
                Submit(FFView.Require<Button>(ui.Windows.View, "npc-use-service"));
                yield return null;
                yield return null;
                Assert.True(ui.Windows.View.ClassListContains("inventory-at-nano-station"));
            }
            Button Load() => FFView.RequireClass<Button>(ui.Windows.View, "nano-preset-load");
            try
            {
                PlayerPrefs.SetString(key, "2,3,1");
                yield return OpenStation();
                Submit(FFView.Require<Button>(ui.Windows.View, "inventory-nano-1"));
                ui.SetLanguage("ru");
                yield return null;
                yield return null;
                Assert.NotNull(FFView.RequireClass<Button>(ui.ActiveInventoryDetail, "nano-station-unequip"));
                SavePreview(target, "station-card-ru");
                Assert.True(ui.CloseWindow());
                Assert.AreSame(Load(), Load().panel.Pick(Load().worldBound.center));
                Submit(Load());
                CollectionAssert.AreEqual(new[] { (0, 0) }, sent);
                ui.SetInteractionSuspended(true);
                ui.SetLanguage("en");
                Acknowledge(0, 0);
                ui.SetInteractionSuspended(false);
                Assert.False(ui.Windows.View.enabledInHierarchy);
                Assert.True(ui.CloseWindow());
                Assert.True(ui.InputBlocked, "Walking away from the station would invalidate remaining requests.");
                Acknowledge(0, 0); // Duplicate reply for the previous slot.
                Assert.AreEqual(2, sent.Count);
                Acknowledge(1, 0);
                Assert.True(ui.Windows.Open(GameplayWindow.Inventory));
                var otherWindow = ui.Windows.View;
                Submit(FFView.Require<Button>(otherWindow, "inventory-slot-0"));
                var summon = FFView.RequireClass<Button>(ui.ActiveInventoryDetail, "inventory-detail-action");
                Assert.False(summon.enabledSelf);
                Acknowledge(2, 0);
                Acknowledge(0, 2);
                Acknowledge(1, 3);
                Acknowledge(2, 1);
                CollectionAssert.AreEqual(new[] { (0, 0), (1, 0), (2, 0), (0, 2), (1, 3), (2, 1) }, sent);
                CollectionAssert.AreEqual(new[] { 2, 3, 1 }, session.Snapshot.NanoSlots);
                Assert.AreSame(otherWindow, ui.Windows.View);
                Assert.True(summon.enabledInHierarchy);
                Assert.True(ui.CloseWindow());
                Assert.True(ui.CloseWindow());
                Assert.False(ui.InputBlocked);
                Assert.True(ui.Windows.Open(GameplayWindow.Nanos));
                Assert.False(ui.Windows.View.ClassListContains("inventory-at-nano-station"));
                ui.Windows.Close();

                PlayerPrefs.SetString(key, "1,2,3");
                yield return OpenStation();
                SavePreview(target, "station-applied-en");
                int warnings = 0;
                ui.Error += _ => warnings++;
                Submit(Load());
                ui.TickNanoStation(float.MaxValue);
                ui.TickNanoStation(float.MaxValue);
                Assert.AreEqual(1, warnings);
                Assert.True(ui.Windows.View.enabledInHierarchy);
                Submit(Load());
                Assert.AreEqual(7, sent.Count, "A timed-out request still owns its late reply.");
                Acknowledge(0, 0);
                Assert.AreEqual(7, sent.Count, "A late reply must not resume an expired preset.");
                Submit(Load());
                Assert.AreEqual(8, sent.Count);
                session.Clear();
                ui.ReceiveNanoStation(Frame(ProtocolGameplay.NanoUnequipSuccess, ProtocolTravel.Words(1, 0)));
                Assert.AreEqual(8, sent.Count);
            }
            finally { PlayerPrefs.DeleteKey(key); }
        }

        static void SavePreview(RenderTexture target, string name)
        {
            var previous = RenderTexture.active;
            var image = new Texture2D(target.width, target.height, TextureFormat.RGBA32, false);
            try
            {
                RenderTexture.active = target;
                image.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
                image.Apply();
                Directory.CreateDirectory("Logs/MailNanoReview");
                File.WriteAllBytes("Logs/MailNanoReview/" + name + ".png", image.EncodeToPNG());
            }
            finally
            {
                RenderTexture.active = previous;
                UnityEngine.Object.Destroy(image);
            }
        }

        [UnityEngine.TestTools.UnityTest] public System.Collections.IEnumerator NewWindowsExposeConcreteActionsAndShareTheWindowLifetime()
        {
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new UnityEngine.TestTools.EnterPlayMode();
            var settings = UnityEngine.Object.Instantiate(AssetDatabase.LoadAssetAtPath<PanelSettings>(
                ContentPaths.Resolve("Assets/UI/MainPanel.asset")));
            var target = new RenderTexture(1280, 720, 24);
            target.Create();
            settings.targetTexture = target;
            settings.clearColor = true;
            settings.colorClearValue = Color.clear;
            settings.scaleMode = PanelScaleMode.ConstantPixelSize;
            settings.scale = 1;
            var owner = new GameObject("Mail acceptance");
            owner.SetActive(false);
            var panel = new PanelTestRig(owner, settings);
            yield return panel.WaitForRoot();
            var root = panel.Root;
            yield return VerifyGroupChatEntry(root);
            yield return VerifyBuddyWarp(root, target);
            VerifyGuideReceipts(root);
            yield return VerifyMailDraft(root, target);
            yield return VerifyStationPreset(root, target);
            var session = Session();
            using var ui = new GameplayUiController(root, session, "ru", null, null);
            Assert.True(ui.Windows.Open(GameplayWindow.Contacts)); Assert.NotNull(ui.Windows.View.Q<Button>("friend-add-name")); Assert.NotNull(ui.Windows.View.Q<Button>("group-leave"));
            yield return null; yield return null;
            var input = ui.Windows.View.Q<TextField>("friend-first").Q<VisualElement>(className: "unity-base-text-field__input");
            Assert.NotNull(input);
            Assert.That(input.resolvedStyle.backgroundColor, Is.EqualTo((Color)new Color32(6, 26, 41, 255)),
                "The contacts stylesheet must provide a contrasting input background.");
            Assert.True(ui.Windows.Open(GameplayWindow.Mail)); Assert.NotNull(ui.Windows.View.Q<Button>("mail-compose")); Assert.NotNull(ui.Windows.View.Q<Button>("mail-take-all"));
            Assert.NotNull(ui.Windows.View.Q<Button>("inventory-slot-49"), "Mail keeps the shared 50-slot equipment cabinet.");
            Assert.IsNull(ui.Windows.View.Q("inventory-avatar"), "Mail reserves the entire left panel for letters.");
            yield return null; yield return null;
            Assert.AreEqual(DisplayStyle.None, ui.Windows.View.Q("mail-message").resolvedStyle.display);
            Assert.AreEqual(DisplayStyle.Flex, ui.Windows.View.Q("mail-empty-folder").resolvedStyle.display);
            typeof(GameplayUiController).GetMethod("SelectMailFolder", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(ui, new object[] { false });
            var summary = new byte[1024]; summary[0] = 1;
            Protocol0104.Write64(summary, 4, 1); Protocol0104.Write64(summary, 12, 777);
            Protocol0104.WriteUtf16(summary, 20, 9, "Alice"); Protocol0104.WriteUtf16(summary, 72, 32, "Тема письма");
            ui.ReceiveSocial(Frame(ProtocolMail.ListOk, summary));
            Assert.AreEqual("Тема письма", ui.Windows.View.Q<Button>("mail-row-1").Q<Label>("mail-row-subject").text);
            typeof(GameplayUiController).GetField("mailSelected", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(ui, 1L);
            var letter = new byte[1084]; Protocol0104.Write64(letter, 0, 1); Protocol0104.WriteUtf16(letter, 8, 512, "Текст <b>письма</b>\nВторая строка.");
            ui.ReceiveSocial(Frame(ProtocolMail.ReadOk, letter));
            yield return null; yield return null;
            Assert.AreEqual(DisplayStyle.Flex, ui.Windows.View.Q("mail-message").resolvedStyle.display);
            Assert.False(ui.Windows.View.Q<Label>("mail-detail-body").enableRichText);
            Assert.AreEqual("Текст <b>письма</b>\nВторая строка.", ui.Windows.View.Q<Label>("mail-detail-body").text);
            Assert.AreEqual(DisplayStyle.None, ui.Windows.View.Q("mail-claims").resolvedStyle.display, "Letters without attachments keep the full reading area.");
            Assert.True(ui.Windows.Open(GameplayWindow.Nanos));
            int nanoCount = ui.Windows.View.Q("nano-inventory-slots").Query<Button>().ToList().Count;
            Assert.AreEqual(GameplayUiCatalog.Load().NanoIds.Count(), nanoCount);
            Assert.Greater(nanoCount, 36);
            Assert.NotNull(ui.Windows.View.Q<Image>("nano-slot-image").image, "Locked Nanos use their original silhouette artwork.");
            foreach (var image in ui.Windows.View.Q("nano-inventory-slots").Query<Image>().ToList())
                Assert.NotNull(image.image, "Every catalog Nano, including later atlas numbers, needs its silhouette.");
            Assert.NotNull(ui.Windows.View.Q<Label>("inventory-player-name"));
            Assert.AreEqual(session.Snapshot.Taros.ToString("D9"), ui.Windows.View.Q<Label>("inventory-taros").text);
            yield return null;
            var wallet = ui.Windows.View.Q(className: "inventory-taros-art");
            var digits = wallet.Query<Label>(className: "inventory-taros-digit").ToList();
            Assert.AreEqual(9, digits.Count);
            for (int i = 0; i < digits.Count; i++)
            {
                var cell = digits[i];
                Assert.AreEqual(TextAnchor.MiddleCenter, cell.resolvedStyle.unityTextAlign);
                var rect = cell.ChangeCoordinatesTo(wallet, cell.contentRect);
                Assert.That(rect.x, Is.EqualTo(3 + 12 * i).Within(0.01f));
                Assert.That(rect.y, Is.EqualTo(8).Within(0.01f));
                Assert.That(rect.width, Is.EqualTo(12).Within(0.01f));
                Assert.That(rect.height, Is.EqualTo(15).Within(0.01f));
            }
            var claim = new byte[12];
            Protocol0104.Write64(claim, 0, 1);
            Protocol0104.Write32(claim, 8, 123456789);
            session.ApplyFrame(Frame(ProtocolMail.TarosOk, claim));
            Assert.AreEqual("123456789", string.Concat(digits.Select(cell => cell.text)));
            Protocol0104.Write32(claim, 8, 42);
            session.ApplyFrame(Frame(ProtocolMail.TarosOk, claim));
            Assert.AreEqual("000000042", string.Concat(digits.Select(cell => cell.text)));
            Assert.True(ui.InputBlocked); ui.Windows.Close(); Assert.False(ui.InputBlocked);
            ui.Dispose();
            UnityEngine.Object.Destroy(owner);
            UnityEngine.Object.Destroy(settings);
            target.Release();
            UnityEngine.Object.Destroy(target);
            yield return new UnityEngine.TestTools.ExitPlayMode();
        }
    }
}
