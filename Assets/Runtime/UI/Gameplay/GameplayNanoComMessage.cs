using System;
using FFOne.Content;
using FFOne.World;
using UnityEngine;
using UnityEngine.UIElements;
using static FFOne.UI.FFWidgets;

namespace FFOne.UI
{
    [UxmlElement]
    public sealed partial class NanoComMessageCard : VisualElement
    {
        internal Label Body { get; private set; }

        internal void Bind(string title, string body, string frame, string icon, Action click)
        {
            var heading = this.Q<Label>(className: "nanocom-message-heading");
            heading.SetCopy(FFStyle.Caption(title));
            heading.enableRichText = false;
            AutoFit(heading);
            Body = this.Q<Label>(className: "nanocom-message-body");
            Body.SetCopy(body);
            Body.enableRichText = false;
            AutoFit(Body);
            this.Q<Image>(className: "nanocom-message-icon").image = Texture(icon);
            EnableInClassList("nanocom-message-card--nano", frame == GameplayNanoComMessage.NanoFrame);
            EnableInClassList("nanocom-message-card--mission", frame != GameplayNanoComMessage.InvitationFrame);
            if (frame == GameplayNanoComMessage.InvitationFrame || frame == GameplayNanoComMessage.NanoFrame)
            {
                var alternate = this.Q(className: frame == GameplayNanoComMessage.NanoFrame
                    ? "nanocom-message-frame-nano" : "nanocom-message-frame-invitation");
                if (alternate != null)
                {
                    this.Q(className: "nanocom-message-frame-npc").style.display = DisplayStyle.None;
                    alternate.style.display = DisplayStyle.Flex;
                }
            }
            var open = this.Q<Button>(className: "nanocom-message-open");
            if (click != null)
            {
                open.style.display = DisplayStyle.Flex;
                open.clicked += click;
            }
        }
    }

    // Capture the same localized text for the chat event and the later NanoCom presentation.
    internal sealed class MissionCall
    {
        internal readonly int Npc;
        internal readonly string Title, Message, Icon;
        internal readonly bool NanoMission;

        internal MissionCall(string title, string message, string icon)
        {
            Title = title;
            Message = message;
            Icon = icon;
        }

        internal MissionCall(int npc, string message, string language, int? nano = null)
        {
            Npc = npc;
            Message = message;
            NanoMission = nano.HasValue;
            var catalog = GameplayUiCatalog.Load();
            Title = NanoMission ? LocalizationCatalog.Lookup("ui.nanocom.nano_mission.title", language)
                : GameplayWorldAnnotations.NpcName(npc, language);
            Icon = NanoMission ? catalog.Nano(nano.Value, language)?.IconAddress : catalog.NpcPortrait(npc, language);
        }

        internal static MissionCall FromTask(WorldMissionDefinition task, GameplayMissionEdge edge, string language, bool tutorial = false)
        {
            var row = GameplayMissionProgression.Dialogue(task, edge);
            // cnMissionManager.SetMissionMessage checks the mission name ID, not the sender.
            if (row == null || task.MissionNameString <= 0 || row.MessageString <= 0 || (row.MessageType & 2) == 0) return null;
            string message = GameplayUiCatalog.Load().DialogueLine(task, edge, false, language);
            if (message.Length <= 1) return null;
            bool nano = edge == GameplayMissionEdge.Start && task.MissionType == 2 && task.IsFirst;
            return new MissionCall(row.MessageNpc, message, language, nano ? (tutorial ? 1 : task.GrantedNanoId) : null);
        }

        internal NanoComMessageCard Show(GameplayMinimap map) => GameplayNanoComMessage.Create(map, Title, Message,
            NanoMission ? GameplayNanoComMessage.NanoFrame : GameplayNanoComMessage.NpcFrame, Icon);
    }

    internal static class GameplayNanoComMessage
    {
        const string Art = "ui/en/gameplay/nanocom/";
        internal const string NpcFrame = Art + "nanocom_message_npc";
        internal const string NanoFrame = Art + "nanocom_message_nano";
        internal const string InvitationFrame = Art + "nanocom_message_etc";
        internal const float NpcLifetime = 10;
        internal const float RevealSeconds = .5f;

        internal static NanoComMessageCard Create(GameplayMinimap minimap, string title, string body, string frame, string icon, Action click = null)
        {
            var asset = ContentAssets.Load<VisualTreeAsset>("ui/views/Retrobution/NanoCom");
            if (!asset) throw new InvalidOperationException("Missing NanoCom UXML.");
            var tree = asset.Instantiate();
            var card = tree.Q<NanoComMessageCard>() ?? throw new InvalidOperationException("Missing NanoCom message card.");
            for (int i = 0; i < tree.styleSheets.count; i++)
                card.styleSheets.Add(tree.styleSheets[i]);
            card.Bind(title, body, frame, icon, click);
            // Draw the sliding frame underneath both the clock and the rim of the disk.
            minimap.View.Insert(0, card);
            return card;
        }

        internal static float Reveal(float age)
        {
            float remaining = Mathf.Clamp01(1 - age / RevealSeconds);
            return 1 - Mathf.Pow(Mathf.Sin(remaining * remaining * Mathf.PI / 2), 2);
        }

        internal static void Place(VisualElement card, float age) => card.style.width = 372 * Reveal(age);
    }
}
