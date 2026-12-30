using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.Tutorial;
using FFOne.Network;
using FFOne.World;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        internal NetworkWorldController NanoRewardWorld { private get; set; }
        WorldNanoCompanion rewardPreview;
        readonly Queue<int> upcomingRewards = new();
        VisualElement rewardView, rewardPanel;
        Label rewardError;
        internal VisualElement NanoRewardActions => rewardPanel;
        StyleEnum<DisplayStyle> savedRewardHud, savedRewardNotices;
        Vector3 rewardCameraPosition, rewardOffset;
        Quaternion rewardCameraRotation;
        int rewardNano, pendingRewardSkill;
        float rewardStartedAt, revealedAt, rewardAckAt, rewardRequestedAt, rewardVoiceEndedAt;
        bool creationEffectShown, creationTrailsShown, rewardRecoveryChecked;

        void RecoverUntunedNanos()
        {
            // Creation and tuning are separate shard transactions. The bank in
            // a fresh world entry can already contain an unconfigured reward.
            var state = session.Snapshot;
            if (!state.IsActive || state.IsTutorial || !TravelAvailable || InputBlocked ||
                !NanoRewardWorld || !NanoRewardWorld.IsReady) return;
            rewardRecoveryChecked = true;
            foreach (var nano in state.Nanos)
                if (nano.IsOwned && nano.SkillId == 0) StartNanoReward(nano.Id);
        }

        void StartNanoReward(int id)
        {
            if (!NanoRewardWorld || !NanoRewardWorld.Player || !NanoRewardWorld.View ||
                !session.Snapshot.Nanos.Any(n => n.Id == id && n.SkillId == 0)) return;
            if (rewardPreview)
            {
                if (rewardNano != id && !upcomingRewards.Contains(id)) upcomingRewards.Enqueue(id);
                return;
            }
            var catalog = GameplayUiCatalog.Load();
            var powers = catalog.Tunes(id);
            if (powers.Count != 3) return;
            rewardView = FFView.OptionalClass("ui/views/Retrobution/MissionJournal", "nano-reward-screen");
            if (rewardView == null) return;
            if (Windows.IsOpen) Windows.Close();
            rewardNano = id;
            pendingRewardSkill = 0;
            rewardStartedAt = Time.unscaledTime;
            creationEffectShown = creationTrailsShown = false;
            revealedAt = rewardAckAt = -1;
            var world = NanoRewardWorld;
            rewardCameraPosition = world.View.transform.position;
            rewardCameraRotation = world.View.transform.rotation;
            var anchor = new GameObject("Acquired Nano preview");
            anchor.transform.SetParent(world.Player.parent, false);
            rewardOffset = ResolveRewardOffset(world.View, world.Player);
            anchor.transform.SetPositionAndRotation(world.Player.position + rewardOffset,
                Quaternion.LookRotation(Vector3.ProjectOnPlane(-rewardOffset, Vector3.up)));
            rewardPreview = anchor.AddComponent<WorldNanoCompanion>();
            rewardPreview.Initialize(world.Replicas, world.View, false);
            rewardPreview.RewardPreview = true;
            rewardPanel = BindRewardPanel(rewardView, id, powers);
            rewardPanel.style.display = DisplayStyle.None;
            var hud = layers.Host(UiLayer.Hud);
            var notices = layers.Host(UiLayer.Notification);
            savedRewardHud = hud.style.display;
            savedRewardNotices = notices.style.display;
            hud.style.display = notices.style.display = DisplayStyle.None;
            layers.Add(rewardView, UiLayer.Cinematic);
            world.SetRewardSubject(anchor.transform);
            InputGateChanged?.Invoke();
        }

        // The source places the Nano three units ahead and three up. In a
        // confined lair pick the closest clear direction before launching FX.
        internal static Vector3 ResolveRewardOffset(Camera view, Transform player)
        {
            var origin = player.position + Vector3.up;
            var offset = player.forward * 3 + Vector3.up * 2;
            var best = Vector3.zero;
            for (int i = 0; i < 8; i++)
            {
                int turn = i % 2 == 0 ? -i / 2 : (i + 1) / 2;
                var candidate = Quaternion.Euler(0, turn * 45, 0) * offset;
                var clear = NativePlayerCamera.ResolveOffset(view, player, origin, candidate);
                if (clear.sqrMagnitude > best.sqrMagnitude) best = clear;
                if (clear.sqrMagnitude >= offset.sqrMagnitude - .001f) break;
            }
            return Vector3.up + (best.sqrMagnitude > .001f ? best : player.forward * .1f);
        }

        VisualElement BindRewardPanel(VisualElement view, int id, IReadOnlyList<GameplayUiCatalog.NanoTune> powers)
        {
            var catalog = GameplayUiCatalog.Load();
            var panel = FFView.RequireClass<VisualElement>(view, "nano-reward-panel");
            // CnGuiNanoFreeTuning.OnGUI centers its own 356 x 460 rectangle at
            // (3W/4, H/2), independent of the NPC greeting and mission panels.
            view.RegisterCallback<GeometryChangedEvent>(evt =>
            {
                var size = evt.newRect.size;
                if (size.x <= 0 || size.y <= 0) return;
                float scale = Mathf.Min(RetrobutionLayout.TutorialMenuScale(size.x, size.y, 356), size.y / 681f);
                panel.style.scale = new Scale(new Vector3(scale, scale, 1));
            });
            rewardError = FFView.RequireClass<Label>(panel, "nano-reward-error");
            var title = FFView.RequireClass<Label>(panel, "nano-reward-title");
            title.text = catalog.Nano(id, language).Name;
            FFWidgets.AutoFit(title);
            var rows = panel.Query<VisualElement>(className: "nano-reward-power").ToList();
            for (int i = 0; i < powers.Count; i++)
            {
                var power = powers[i];
                var row = rows[i];
                FFView.RequireClass<Image>(row, "nano-reward-icon").image = FFWidgets.Texture(catalog.SkillIcon(power.Skill));
                var name = FFView.RequireClass<Label>(row, "nano-reward-name");
                var copy = catalog.JournalNanoPower(id, power, language);
                name.text = copy.name;
                FFWidgets.AutoFit(name);
                var description = FFView.RequireClass<Label>(row, "nano-reward-description");
                description.text = copy.description;
                FFWidgets.AutoFit(description);
                var button = FFView.RequireClass<Button>(row, "nano-reward-select");
                button.text = T("SELECT", "ВЫБРАТЬ");
                FFWidgets.AutoFit(button);
                button.clicked += () => _ = SelectRewardPower(power);
            }
            return panel;
        }

        async Task SelectRewardPower(GameplayUiCatalog.NanoTune power)
        {
            if (!rewardPreview || pendingRewardSkill != 0 || disposed || interactionSuspended) return;
            int id = rewardNano;
            rewardError.text = "";
            pendingRewardSkill = power.Skill;
            rewardRequestedAt = Time.unscaledTime;
            rewardPanel.SetEnabled(false);
            playSound?.Invoke("add_attribute");
            try { await travelClient.TuneNanoAsync(id, power.Id, Array.Empty<int>(), travelToken); }
            catch (OperationCanceledException) when (travelToken.IsCancellationRequested) { }
            catch (Exception error)
            {
                if (!disposed && rewardPreview && rewardNano == id && pendingRewardSkill == power.Skill && rewardAckAt < 0)
                    ResetRewardSelection(error.Message);
            }
        }

        void ReceiveNanoReward(ProtocolFrame frame)
        {
            if (!rewardPreview || rewardAckAt >= 0) return;
            if (frame.PacketType == 0x31000055 && pendingRewardSkill != 0)
            {
                ResetRewardSelection(T("Tuning failed.", "Настройка не удалась."));
                return;
            }
            // ApplyNanoTune has already published the authoritative power. A
            // delayed acknowledgement can arrive after the retry button returns.
            if (frame.PacketType != 0x31000029 || Protocol0104.Read16(frame.Payload, 0) != rewardNano) return;
            pendingRewardSkill = Protocol0104.Read16(frame.Payload, 2);
            rewardAckAt = Time.unscaledTime;
            rewardVoiceEndedAt = rewardAckAt;
            rewardPanel.SetEnabled(false);
            rewardPreview.ShowSkill(rewardNano, pendingRewardSkill);
        }

        void ResetRewardSelection(string message)
        {
            pendingRewardSkill = 0;
            rewardPanel.SetEnabled(true);
            rewardError.text = message + T(" Retry or press Esc to defer.", " Повторите или нажмите Esc, чтобы отложить.");
            FFWidgets.AutoFit(rewardError);
            FFWidgets.FocusWindow(rewardView);
            Error?.Invoke(message);
        }

        void TickNanoReward()
        {
            if (!rewardRecoveryChecked) RecoverUntunedNanos();
            if (rewardView == null) return;
            var world = NanoRewardWorld;
            if (!rewardPreview || !world || !world.Player || !world.View || session.Snapshot.Hp <= 0)
            {
                upcomingRewards.Clear();
                rewardRecoveryChecked = false;
                EndNanoReward();
                return;
            }
            rewardPreview.transform.position = world.Player.position + rewardOffset;
            float now = Time.unscaledTime;
            float intro = now - rewardStartedAt;
            if (!creationEffectShown && intro >= .5f)
            {
                creationEffectShown = true;
                var at = world.Player.position + Vector3.ProjectOnPlane(rewardOffset, Vector3.up) * (2f / 3);
                NativeCombatEffect.Spawn(rewardPreview.transform,705,1,false,world.View,4,at);
            }
            if (!creationTrailsShown && intro >= 1.7f)
            {
                creationTrailsShown = true;
                var source = world.Player.position + Vector3.up;
                var rewardTarget = rewardPreview.transform.position;
                foreach (int type in new[] { 76, 77 })
                {
                    var bullet = WorldWeaponCatalog.Load().Bullet(type);
                    var trail = NativeCombatEffect.Spawn(rewardPreview.transform,bullet.Particle,bullet.Scale,true,world.View,6,source);
                    trail.AddComponent<TutorialOniProjectile>().Initialize(() => rewardTarget,true);
                }
            }
            if (intro >= 2.5f && rewardPreview.NanoId == 0) rewardPreview.SetNano(rewardNano);
            if (revealedAt < 0 && rewardPreview.Model) revealedAt = now;
            // A missing or delayed visual asset must not lock the player out of
            // the power selection, or trap them after the choice was accepted.
            bool ready = (revealedAt >= 0 && now - revealedAt >= 2) || intro >= 8;
            if (pendingRewardSkill == 0 && ready && rewardPanel.style.display.value == DisplayStyle.None)
            {
                rewardPanel.style.display = DisplayStyle.Flex;
                FFWidgets.FocusWindow(rewardView);
            }
            if (rewardAckAt >= 0)
            {
                if (rewardPreview.VoicePending) rewardVoiceEndedAt = -1;
                else if (rewardVoiceEndedAt < 0) rewardVoiceEndedAt = now;
                bool finished = rewardPreview.SkillPresentationFinished ||
                    !rewardPreview.Model && !rewardPreview.ModelPending || now - rewardAckAt > 8;
                if (finished && now - rewardAckAt >= 1 && rewardVoiceEndedAt >= 0 && now - rewardVoiceEndedAt >= .5f)
                    EndNanoReward();
            }
            else if (pendingRewardSkill != 0 && rewardAckAt < 0 && now-rewardRequestedAt > 12)
                ResetRewardSelection(T("No tuning response.","Нет ответа на настройку."));
        }

        void EndNanoReward()
        {
            if (rewardPreview)
            {
                rewardPreview.Clear();
                UnityEngine.Object.Destroy(rewardPreview.gameObject);
            }
            if (rewardView != null)
            {
                if (NanoRewardWorld)
                {
                    NanoRewardWorld.SetRewardSubject(null);
                    if (NanoRewardWorld.View)
                        NanoRewardWorld.View.transform.SetPositionAndRotation(rewardCameraPosition, rewardCameraRotation);
                }
                rewardView.RemoveFromHierarchy();
                layers.Host(UiLayer.Hud).style.display = savedRewardHud;
                layers.Host(UiLayer.Notification).style.display = savedRewardNotices;
            }
            rewardPanel = rewardView = null;
            rewardError = null;
            rewardPreview = null;
            pendingRewardSkill = 0;
            if (disposed) { upcomingRewards.Clear(); return; }
            InputGateChanged?.Invoke();
            while (upcomingRewards.Count > 0 && !rewardPreview) StartNanoReward(upcomingRewards.Dequeue());
            if (!rewardPreview) ShowMissionLine();
        }
    }
}
