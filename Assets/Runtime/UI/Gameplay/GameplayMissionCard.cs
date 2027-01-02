using FFOne.Content;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    internal sealed class GameplayMissionCard
    {
        VisualElement root, frame;
        string locale;
        float age;

        internal bool Visible => root != null && root.style.display.value != DisplayStyle.None;
        internal bool Bound(string language) => root != null && locale == language;

        internal void SetVisible(bool visible)
        {
            if (root != null) root.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
        }

        internal void Bind(VisualElement parent, string language, string sender, string text, Texture2D portrait,
            bool mail = false)
        {
            // Language and display preference changes keep the remaining reading time.
            locale = language;
            root?.RemoveFromHierarchy();
            root = FFView.InstantiateClass("ui/views/GameplayPrompt", "ff-journal-update");
            root.EnableInClassList("ff-mail-update", mail);
            frame = FFView.RequireClass<VisualElement>(root, "ff-journal-update-frame");
            var title = FFView.RequireClass<Label>(root, "ff-journal-update-title");
            var name = FFView.RequireClass<Label>(root, "ff-journal-update-name");
            var body = FFView.RequireClass<Label>(root, "ff-journal-update-body");
            title.SetCopy(LocalizationCatalog.Lookup(mail ? "ui.mail.caption.new" : "ui.journal.caption.updated", language));
            name.SetCopy(FFStyle.Caption(sender));
            body.SetCopy(text);
            FFWidgets.AutoFit(title);
            FFWidgets.AutoFit(name);
            FFView.RequireClass<Image>(root, "ff-journal-update-portrait").image = portrait;
            parent.Add(root);
        }

        internal bool Tick(float delta, VisualElement above, VisualElement below)
        {
            Place(root.parent, above, below);
            age += delta;
            float remaining = GameplayNanoComMessage.NpcLifetime - age;
            float reveal = GameplayNanoComMessage.Reveal(Mathf.Min(age, remaining));
            frame.style.translate = new Translate(Length.Percent(-105 * (1 - reveal)), 0);
            return remaining <= 0;
        }

        void Place(VisualElement parent, VisualElement above, VisualElement below)
        {
            float height = parent.layout.height;
            if (!float.IsFinite(height) || height <= 0) return;
            float origin = parent.worldBound.yMin;
            float scale = RetrobutionLayout.HudScale(height);
            float top = height * .3f;
            float bottom = height;
            if (above.visible && float.IsFinite(above.worldBound.yMax))
                top = Mathf.Max(top, above.worldBound.yMax - origin + 6 * scale);
            if (below.visible && below.resolvedStyle.opacity > 0 && float.IsFinite(below.worldBound.yMin))
                bottom = Mathf.Min(bottom, below.worldBound.yMin - origin - 6 * scale);

            // Leave room for the contact and one line even with a full party and expanded chat.
            float space = Mathf.Max(1, bottom - top);
            scale = Mathf.Min(scale, space / 120);
            root.style.scale = new Scale(new Vector3(scale, scale, 1));
            frame.style.maxHeight = Mathf.Floor(space / scale);
            // Once the top reaches 30%, extra lines only extend the bottom edge.
            float half = root.layout.height * scale * .5f;
            if (float.IsFinite(half)) root.style.top = Mathf.Clamp(height * .5f, top + half, bottom - half);
        }

        internal void Clear()
        {
            root?.RemoveFromHierarchy();
            root = frame = null;
            age = 0;
        }
    }
}
