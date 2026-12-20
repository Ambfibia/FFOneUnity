using System;
using FFOne.Content;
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
            heading.text = FFStyle.Caption(title);
            heading.enableRichText = false;
            AutoFit(heading);
            Body = this.Q<Label>(className: "nanocom-message-body");
            Body.text = body;
            Body.enableRichText = false;
            AutoFit(Body);
            this.Q<Image>(className: "nanocom-message-icon").image = Texture(icon);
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

    // cnGUINanocom compact message frame as retained by FFOneClient's NanoCom presentation.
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

        internal static void Place(VisualElement card, float age)
        {
            float remaining = Mathf.Clamp01(1 - age / RevealSeconds);
            float reveal = Mathf.Pow(Mathf.Sin(remaining * remaining * Mathf.PI / 2), 2);
            card.style.width = 372 * (1 - reveal);
        }
    }
}
