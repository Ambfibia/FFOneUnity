using UnityEngine;

namespace FFOne.UI
{
    public static class RetrobutionLayout
    {
        // Primary 20260821 FFGUIUtility.GetUiScale; the source default uiScaleFactor is 1.
        internal static float ScaleFactor { get; set; } = 1;
        public static float Scale(float height) => Scale(height, ScaleFactor);
        public static float Scale(float height, float factor) => Mathf.Lerp(1, height / 681f, factor);

        // In-game chrome uses a separate reference height from frontend windows.
        // At 16:9 this keeps the map at 14% of the width and chat near 26%.
        const float HudReferenceHeight = 704;
        internal static float HudScale(float height) => Mathf.Lerp(1, height / HudReferenceHeight, ScaleFactor);

        // Match .world-speech and .npc-mission-panel. Reserve a gap on each side of the panel.
        internal const float GreetingWidth = 360;
        internal const float MissionPanelWidth = 332;
        internal const float ConversationGap = 8;
        const float ConversationWidth = GreetingWidth + 2 * (MissionPanelWidth + 2 * ConversationGap);

        // In the tutorial the NPC window and its pointer share a pivot at (3W/4, H/2).
        internal static float TutorialMenuScale(float width, float height, float panelWidth) =>
            Mathf.Min(Scale(height), width * .5f / (panelWidth + ConversationGap));

        // Keep the menu beside the greeting and inside the letterbox at fixed UI scale.
        internal static float MissionScale(float width, float height) =>
            Mathf.Min(Mathf.Min(HudScale(height), width / ConversationWidth), height / HudReferenceHeight);

        // cnQuit.ScrollWindow truncates before integer division; GUI.matrix then scales around
        // the integer screen-center pivot. Rounding after scaling shifts odd-sized viewports.
        public static Rect QuitDialog(int width, int height)
        {
            float scale = Scale(height);
            var pivot = new Vector2(width / 2, height / 2);
            var position = new Vector2((width - 206) / 2, (height - 188) / 2);
            position = pivot + (position - pivot) * scale;
            return new Rect(position.x, position.y, 206, 188);
        }

        public static Rect QuitBackdrop(int width, int height)
        {
            float scale = Scale(height);
            return new Rect((width / 2) * (1 - scale), (height / 2) * (1 - scale), width, height);
        }
    }
}
