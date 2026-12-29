using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.Network;
using FFOne.World;
using UnityEngine;
using UnityEngine.UIElements;
using static FFOne.UI.FFWidgets;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        enum RaceScreen { Rankings, Result }
        RaceScreen raceScreen;
        WorldEntity raceNpc;
        int raceLimit, raceMap, racePods;
        uint racePending;
        float raceStarted, raceDeadline;
        bool raceRunning, raceInventoryFull;
        GameplayPrompt racePrompt;
        byte[] raceResult;
        readonly Dictionary<string,int> raceRingIds = new();
        readonly HashSet<int> raceTaken = new();
        readonly HashSet<int> raceInFlight = new();

        void OpenRaceNpc(WorldEntity npc, int category)
        {
            if (racePending != 0) return;
            raceNpc = npc;
            if (category == 14 && raceRunning)
            {
                _ = SendRace(0x310000a6, () => travelClient.RaceEndAsync(npc.Id, 0, travelToken));
                return;
            }
            serviceMenuNpc=npc;
            Windows.Open(GameplayWindow.NpcServices);
        }

        VisualElement BuildRaceWindow()
        {
            if (raceScreen == RaceScreen.Result) return BuildRaceResult();
            var root = new VisualElement { name = "race-root" };
            root.StretchToParentSize();
            var shell = Group(root, "inventory-window");
            Rect(shell, 0, 0, 1036, 653);
            BuildRaceRankings(root, shell);
            return root;
        }

        int raceStartNpc;
        bool CanCancelRace => raceRunning && racePending == 0 && TravelAvailable && warpBuddyUid == 0 &&
            prompt == null && gameGuide == null && Time.unscaledTime - raceStarted < raceLimit;

        void ConfirmRaceCancellation()
        {
            if (!CanCancelRace) return;
            ShowPrompt(T("CANCEL RACE", "ОТМЕНА ГОНКИ"),
                T("Cancel the race and return to the nearest respawn point?", "Прервать гонку и вернуться к ближайшей точке возрождения?"),
                null, _ =>
                {
                    if (!raceRunning || racePending != 0 || !TravelAvailable || warpBuddyUid != 0) return Task.CompletedTask;
                    Windows.Close();
                    return CancelRace();
                }, null);
            racePrompt = prompt;
        }

        void ConfirmRaceExit(string detail, Func<Task> exit)
        {
            string question = T("Quit the race and leave?", "Прервать гонку и выйти?");
            if (!string.IsNullOrEmpty(detail)) question += "\n" + detail;
            // The warp itself retires the race. A separate cancellation would move the player
            // away from the portal and lose the run even if the warp failed.
            ShowPrompt(T("LEAVE INSTANCE", "ВЫХОД ИЗ ИНСТАНСА"), question, null,
                _ => raceRunning && racePending == 0 && !RaceExitPending ? exit() : Task.CompletedTask,
                null, confirmOnSubmit: true);
            racePrompt = prompt;
        }

        Task CancelRace() => SendRace(0x310000a8, () => travelClient.RaceCancelAsync(raceStartNpc, travelToken));

        async Task SendRace(uint expected, Func<Task> send)
        {
            if (racePending!=0 || disposed || travelClient==null) return;
            if (expected==0x310000a4) raceStartNpc=raceNpc.Id;
            racePending=expected; raceDeadline=Time.unscaledTime+12;
            try { await send(); }
            catch (Exception error)
            {
                if (disposed || racePending != expected) return;
                RejectRaceRequest(error.Message);
            }
        }

        void RejectRaceRequest(string message)
        {
            // A failed manual cancel leaves the run active. An expired run must never resume collecting.
            if (racePending == 0x310000a6 || (racePending == 0x310000a8 && Time.unscaledTime - raceStarted >= raceLimit))
                StopRace();
            racePending = 0;
            Error?.Invoke(message);
        }

        internal void ReceiveRace(ProtocolFrame frame)
        {
            uint type=frame.PacketType;
            if (type == 0x310000cf && racePending == 0x310000a6)
            {
                Protocol0104.RequireSize(frame.Payload, 8);
                raceInventoryFull = true;
                return;
            }
            if(type<0x310000a4 || type>0x310000ab) return;
            var p=frame.Payload;
            if(type==0x310000aa)
            {
                Protocol0104.RequireSize(p,8);
                int id=Protocol0104.Read32(p,0);
                if (raceRunning && raceInFlight.Remove(id))
                {
                    raceTaken.Add(id); racePods=Protocol0104.Read32(p,4);
                    lastPickup=Time.unscaledTime; playSound?.Invoke("ring");
                }
                return;
            }
            if(type==0x310000ab) { raceInFlight.Clear(); return; }
            if(racePending==0 || type!=racePending && type!=racePending+1) return;
            if ((type & 1) != 0)
            {
                RejectRaceRequest(T("The race request was declined.", "Сервер отклонил запрос гонки."));
                return;
            }
            racePending = 0;
            if(type==0x310000a4)
            {
                Protocol0104.RequireSize(p,12);
                raceLimit=Protocol0104.Read32(p,8); raceMap=session.Snapshot.MapNumber;
                raceStarted=Time.unscaledTime; racePods=0; raceRunning=true; raceInventoryFull=false;
                BuildRaceHud();
                playSound?.Invoke("racestart");
                ServiceVoice?.Invoke(raceNpc,"ClickStart");
            }
            else if(type==0x310000a6)
            {
                Protocol0104.RequireSize(p,72);
                raceInventoryFull |= GameplayUiSession.UnclaimedRaceItem(p);
                session.ApplyRaceReward(p);
                raceResult = (byte[])p.Clone();
                StopRace();
                raceScreen = RaceScreen.Result;
                playSound?.Invoke("racefinish");
                if (Windows.Current == GameplayWindow.Race) Windows.Refresh();
                else Windows.Open(GameplayWindow.Race);
                ServiceVoice?.Invoke(raceNpc,"RaceFinished");
            }
            else StopRace();
        }

        async Task CollectRing(int id)
        {
            raceInFlight.Add(id);
            try { await travelClient.RaceRingAsync(id,travelToken); }
            catch(Exception error) { raceInFlight.Remove(id); if(!disposed) Error?.Invoke(error.Message); }
        }

        void TickRace()
        {
            if (racePending != 0 && Time.unscaledTime >= raceDeadline)
                RejectRaceRequest(T("No race acknowledgement.", "Сервер не подтвердил действие гонки."));
            if (!raceRunning) return;
            var state = session.Snapshot;
            if (!state.IsActive || state.MapNumber != raceMap)
            {
                StopRace();
                return;
            }
            float elapsed = Time.unscaledTime - raceStarted;
            UpdateRaceHud(elapsed);
            if (elapsed >= raceLimit)
            {
                if (racePending == 0 && !RaceExitPending && prompt == null && !interactionSuspended)
                    ShowRaceTimeout();
                return;
            }
            foreach (var ring in WorldRaceRing.Loaded)
            {
                if (!raceRingIds.TryGetValue(ring.UniqueKey, out int id))
                    raceRingIds.Add(ring.UniqueKey, id = raceRingIds.Count + 1);
                bool available=!raceTaken.Contains(id) && !raceInFlight.Contains(id);
                ring.Show(available);
                if (!available || racePending != 0 || RaceExitPending) continue;
                var pos=state.WorldPosition;
                pos.y = Mathf.Clamp(ring.WorldCenter.y, pos.y + .35f, pos.y + 1.45f);
                if ((pos - ring.WorldCenter).sqrMagnitude <= Mathf.Pow(ring.Radius + .35f, 2)) _ = CollectRing(id);
            }
        }

        bool RaceExitPending => travelPending == ProtocolTravel.WarpOk || warpBuddyUid != 0;

        void ShowRaceTimeout()
        {
            string message = LocalizationCatalog.Lookup("content.tabledata.message.message.159.sz_string", language);
            ShowPrompt("", message, null, _ => CancelRace(), CancelRace, acknowledgementOnly: true);
            racePrompt = prompt;
        }

        void StopRace()
        {
            racePending = 0;
            raceRunning = false;
            racePrompt?.Dispose();
            racePrompt = null;
            ClearRaceHud();
            raceRingIds.Clear(); raceTaken.Clear(); raceInFlight.Clear();
            foreach (var ring in WorldRaceRing.Loaded) ring.Show(false);
        }

        void ReleaseRace() {StopRace();CancelRankRequest();}

        // OnEndGUI scales the full letterbox and the 398 x 434 panel around the right-center pivot.
        internal static void PlaceRaceResult(VisualElement view, float width, float height)
        {
            if (!(width > 0 && height > 0)) return;
            float scale = Mathf.Min(RetrobutionLayout.Scale(height), Mathf.Min(width / 398, height / 434));
            view.style.width = width / scale;
            view.style.height = height / scale;
            view.style.scale = new Scale(new Vector3(scale, scale, 1));
        }

        VisualElement BuildRaceResult()
        {
            var view = FFView.InstantiateClass(RaceHudView, "ff-race-finish");
            int Read(int offset) => Protocol0104.Read32(raceResult, offset);
            string Copy(string key) => LocalizationCatalog.Lookup("ui.race.mode." + key, language);
            void SetLabel(VisualElement owner, string role, string text)
            {
                var label = FFView.RequireClass<Label>(owner, role);
                label.text = FFStyle.Caption(text);
                AutoFit(label);
            }

            int rank = Read(16);
            int star = 0;
            view.Query(className: "ff-race-star").ForEach(element =>
            {
                element.EnableInClassList("ff-race-star--earned", rank >= 1 && star < 6 - rank);
                star++;
            });
            string rating = rank switch
            {
                1 => "genius", 2 => "awesome", 3 => "good", 4 => "not_bad", 5 => "bleh", _ => "none"
            };
            SetLabel(view, "ff-race-rating", Copy("rating." + rating));
            SetLabel(view, "ff-race-result-best", Copy("my_best_record"));
            SetLabel(view, "ff-race-result-reward", Copy("reward"));

            void Score(string role, int time, int pods, int points)
            {
                var stats = FFView.RequireClass<VisualElement>(view, role);
                SetLabel(stats, "ff-race-time", Copy("time"));
                SetLabel(stats, "ff-race-pods", Copy("pods"));
                SetLabel(stats, "ff-race-score", Copy("score"));
                string elapsed = $"{time / 3600}:{time / 60 % 60:00}:{time % 60:00}";
                SetLabel(stats, "ff-race-elapsed", Copy("time_value").Replace("{time}", elapsed));
                SetLabel(stats, "ff-race-collected", Copy("pods_value").Replace("{pods}", pods.ToString(CultureInfo.InvariantCulture)));
                SetLabel(stats, "ff-race-points", Copy("score_value").Replace("{score}", points.ToString("N", CultureInfo.InvariantCulture)));
            }
            Score("ff-race-current", Read(4), Read(8), Read(12));
            Score("ff-race-personal", Read(32), Read(36), Read(24));

            void SetIcon(VisualElement row, string path)
            {
                var icon = FFView.RequireClass<Image>(row, "ff-race-award-icon");
                icon.image = Texture(path);
                icon.tintColor = new Color32(204, 255, 255, 255);
            }

            var item = ProtocolServices.Item(raceResult, 44);
            var itemBar = FFView.RequireClass<VisualElement>(view, "ff-race-item");
            if (item.ItemId <= 0 && !raceInventoryFull) itemBar.style.display = DisplayStyle.None;
            else
            {
                var entry = item.ItemId > 0 ? GameplayUiCatalog.Load().Item(item.ItemType, item.ItemId, language) : null;
                if (entry != null)
                {
                    SetIcon(itemBar, entry.IconAddress);
                    SetLabel(itemBar, "ff-race-item-name", Copy("reward_item_name").Replace("{name}", entry.Name));
                    if (item.ItemType < 7)
                    {
                        itemBar.AddToClassList("ff-race-item--level");
                        SetLabel(itemBar, "ff-race-item-level", Copy("reward_item_level").Replace("{level}", entry.RequiredLevel.ToString()));
                    }
                }
                if (raceInventoryFull)
                {
                    itemBar.AddToClassList("ff-race-item--full");
                    SetLabel(itemBar, "ff-race-inventory-full", Copy("inventory_full"));
                }
            }

            var matter = FFView.RequireClass<VisualElement>(view, "ff-race-matter");
            SetIcon(matter, "ui/en/race/result/fusion_matter");
            SetLabel(matter, "ff-race-amount", Copy("fusion_matter_reward")
                .Replace("{amount}", Read(20).ToString("N", CultureInfo.InvariantCulture)));

            var accept = FFView.RequireClass<Button>(view, "ff-race-accept");
            accept.text = FFStyle.Caption(Copy("accept"));
            AutoFit(accept);
            accept.clicked += () =>
            {
                playSound?.Invoke("button");
                Windows.Close();
                raceResult = null;
            };
            return view;
        }
    }

    public sealed partial class GameplayUiSession
    {
        // 0104 can describe a reward for display without assigning an inventory destination.
        internal static bool UnclaimedRaceItem(byte[] payload) =>
            ProtocolServices.Item(payload, 44).ItemId > 0 &&
            (Protocol0104.Read32(payload, 56) == 4 || Protocol0104.Read32(payload, 60) < 0);

        internal void ApplyRaceReward(byte[] payload)
        {
            var next=Snapshot.WithReportedMatter(Protocol0104.Read32(payload,40));
            if (ProtocolServices.Item(payload, 44).ItemId > 0 && !UnclaimedRaceItem(payload))
            {
                var grant=ProtocolTravel.Words(Protocol0104.Read32(payload,56),Protocol0104.Read32(payload,60),0,0,0);
                Array.Copy(payload,44,grant,8,12); next=next.WithGivenItem(grant);
            }
            Publish(next);
        }
    }
}
