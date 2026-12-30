using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    internal sealed class GameplayHudStatus
    {
        readonly VisualElement activeNanoInfo;
        readonly Label activeNanoName;
        readonly Image activeNanoSkill, combatFrame, combatDanger;
        readonly VisualElement stamina;
        internal readonly NanoCooldownOverlay Cooldown;
        int nanoId, skillId;
        string language;

        internal GameplayHudStatus(VisualElement root, VisualElement frameLayer, string prefix, string language)
        {
            this.language = language;
            var template = FFView.InstantiateClass("ui/views/Retrobution/GameplayHud", "ff-combat-hud");
            combatFrame = Bind<Image>("combat-frame");
            combatFrame.image = FFWidgets.Texture(GameplayTargetHud.Art + "combat-frame");
            combatDanger = Bind<Image>("combat-danger");
            combatDanger.image = FFWidgets.Texture("ui/" + language + "/gameplay/shared/danger");
            combatDanger.generateVisualContent = PaintDanger;
            activeNanoInfo = Bind<VisualElement>("active-nano-info");
            activeNanoName = Bind<Label>("active-nano-name");
            stamina = Bind<VisualElement>("active-nano-stamina");
            activeNanoSkill = Bind<Image>("active-nano-skill");
            Cooldown = new NanoCooldownOverlay(template, "active");
            // Target panels cover the warning, but the pulsing edge covers the entire HUD.
            root.Insert(0, combatDanger);
            root.Add(template);
            frameLayer.Add(combatFrame);

            T Bind<T>(string role) where T : VisualElement
            {
                var control = FFView.RequireClass<T>(template, "ff-" + role);
                control.name = prefix + "-" + role;
                return control;
            }
        }

        internal void RemoveFrame() => combatFrame.RemoveFromHierarchy();

        // The localized 302 x 90 banners have different amounts of transparent
        // padding. Fade the border, leaving the full lettering at x=30..273, y=12..32.
        static readonly float[] dangerColumns = { 0, .025f, .05f, .075f, .1f, .9f, .925f, .95f, .975f, 1 };
        static readonly float[] dangerRows = { 0, .03f, .06f, .09f, .13f, .4f, .5f, .6f, .7f, .8f, .9f, 1 };

        void PaintDanger(MeshGenerationContext context)
        {
            if (!combatDanger.image) return;
            var rect = combatDanger.contentRect;
            int columns = dangerColumns.Length, rows = dangerRows.Length;
            var mesh = context.Allocate(columns * rows, (columns - 1) * (rows - 1) * 6, combatDanger.image);
            for (int row = 0; row < rows; row++)
            {
                float y = dangerRows[row];
                float vertical = Mathf.SmoothStep(0, 1, Mathf.Min(y / .13f, (1 - y) / .6f));
                for (int col = 0; col < columns; col++)
                {
                    float x = dangerColumns[col];
                    float alpha = vertical * Mathf.SmoothStep(0, 1, Mathf.Min(x, 1 - x) / .1f);
                    mesh.SetNextVertex(new Vertex
                    {
                        position = new Vector3(rect.x + rect.width * x, rect.y + rect.height * y, Vertex.nearZ),
                        uv = new Vector2(x, 1 - y), tint = new Color(1, 1, 1, alpha)
                    });
                    if (col == 0 || row == 0) continue;
                    int i = row * columns + col;
                    mesh.SetNextIndex((ushort)(i - columns - 1));
                    mesh.SetNextIndex((ushort)(i - columns));
                    mesh.SetNextIndex((ushort)i);
                    mesh.SetNextIndex((ushort)i);
                    mesh.SetNextIndex((ushort)(i - 1));
                    mesh.SetNextIndex((ushort)(i - columns - 1));
                }
            }
        }

        internal void ShowCombat(bool combat, bool suppressFrame = false)
        {
            combatFrame.style.display = combat && !suppressFrame ? DisplayStyle.Flex : DisplayStyle.None;
            combatFrame.tintColor = new Color(1, 1, 1, FrameAlpha(Time.realtimeSinceStartup));
            combatDanger.style.display = combat ? DisplayStyle.Flex : DisplayStyle.None;
        }

        internal void SetNanoOpacity(float opacity)
        {
            activeNanoInfo.style.opacity = opacity;
            activeNanoInfo.style.visibility = opacity > 0 ? StyleKeyword.Null : Visibility.Hidden;
        }

        internal void BindNano(int id, int skill, float fraction)
        {
            activeNanoInfo.style.display = id > 0 ? DisplayStyle.Flex : DisplayStyle.None;
            if (id <= 0) return;
            var catalog = GameplayUiCatalog.Load();
            if (nanoId != id || skillId != skill)
            {
                nanoId = id; skillId = skill;
                activeNanoName.text = catalog.Nano(id, language)?.Name ?? "";
                activeNanoSkill.image = FFWidgets.Texture(catalog.SkillIcon(skill));
            }
            stamina.style.width = Length.Percent(100 * Mathf.Clamp01(fraction));
        }

        internal void SetLanguage(string value)
        {
            if (language == value) return;
            language = value;
            nanoId = 0;
            combatDanger.image = FFWidgets.Texture("ui/" + language + "/gameplay/shared/danger");
        }

        bool stacked;
        internal void AttachToStatus(VisualElement target)
        {
            stacked = true;
            if (activeNanoInfo.parent != target) target.Add(activeNanoInfo);
        }

        internal void Layout(float width, float height)
        {
            if (!float.IsFinite(width) || !float.IsFinite(height) || width <= 0 || height <= 0) return;
            float scale = RetrobutionLayout.HudScale(height);
            if (combatDanger.image)
                FFWidgets.Rect(combatDanger, (width - combatDanger.image.width * scale) / 2, 0,
                    combatDanger.image.width * scale, combatDanger.image.height * scale);
            if (stacked) return;
            activeNanoInfo.style.left = 101 * scale; activeNanoInfo.style.top = 42 * scale;
            activeNanoInfo.style.scale = new Scale(new Vector3(scale, scale, 1));
        }

        internal static bool CombatActive(float lastResult, float now) => World.WorldCombatState.WithinTimeout(lastResult, now);

        internal static float FrameAlpha(float realtime) => float.IsFinite(realtime) ? (Mathf.Sin(realtime * Mathf.PI * 2) + 1) * .5f : 0;
    }
}
