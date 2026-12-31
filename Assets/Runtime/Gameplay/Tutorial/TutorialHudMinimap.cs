using System.Collections.Generic;
using FFOne.UI;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.Tutorial
{
    public sealed partial class TutorialController
    {
        const string TutorialMinimapArt = "ui/en/gameplay/minimap/";
        VisualElement tutorialMinimap, tutorialMinimapMenu;
        int tutorialObjectiveTask = -1;
        GameplayMissionPresentation tutorialObjective;
        string tutorialObjectiveLanguage, tutorialProgress;
        Texture2D waypointDot, waypointArrow;
        GameplayMinimap minimapDisk;
        internal int RoundTrip { get; set; } = -1;
        float tutorialMapRatio = GameplayMinimap.DefaultRatio;
        VisualElement TutorialTrackerHint => (Stage.Chapter == 3 && Stage.Step is 4 or 13 ||
            Stage.Chapter == 4 && Stage.Step is 0 or 4 && auxiliaryPointer == null) && currentTask > 0 &&
            !mainMenu && !journal && interacting == 0 ? minimapDisk?.ObjectiveHint : null;

        void CreateTutorialMinimap()
        {
            minimapDisk = new GameplayMinimap(tutorialHudRoot, "tutorial", Localized("content.location.tech_square"), tutorial: true);
            minimapDisk.SetClockEnabled(tutorialClock);
            tutorialMinimap = minimapDisk.View;
            waypointDot = FFWidgets.Texture(TutorialMinimapArt + "map_icon_02");
            waypointArrow = FFWidgets.Texture(TutorialMinimapArt + "map_icon_03");
            var menu = new VisualElement { name = "tutorial-minimap-menu" };
            tutorialMinimapMenu = menu;
            FFWidgets.Rect(menu, 151, 0, 36, 30); tutorialMinimap.Add(menu);
            menu.RegisterCallback<PointerDownEvent>(evt => {
                if (evt.button == 0 && Stage.Allows(8)) TutorialUiAction(() => mainMenu = !mainMenu);
            });
            tutorialObjectiveTask = -1;
        }

        void LayoutTutorialMinimap()
        {
            if (tutorialMinimap?.parent == tutorialHudRoot) GameplayMinimap.Layout(tutorialMinimap, tutorialHudRoot.resolvedStyle.width, tutorialHudRoot.resolvedStyle.height);
        }

        void TickTutorialMinimap()
        {
            if (tutorialMinimap == null) return;
            minimapDisk.SetRoundTrip(RoundTrip);
            if (TutorialHudCanInteract && !mainMenu && !journal && interacting == 0 && !eventScene && minimapDisk.UpdateClockInput())
                playHudSound?.Invoke("tab_click01");
            // The disk is part of the shared HUD. The lesson controls when its menu can open.
            tutorialMinimapMenu.style.display = mainMenu ? DisplayStyle.None : DisplayStyle.Flex;
            tutorialMinimapMenu.pickingMode = Stage.Allows(8) ? PickingMode.Position : PickingMode.Ignore;
            if (!Player) return;
            if (tutorialObjectiveTask != currentTask || tutorialObjectiveLanguage != Language)
            {
                tutorialObjectiveTask = currentTask;
                tutorialObjectiveLanguage = Language;
                minimapDisk.PlaceName.text = Localized("content.location.tech_square");
                tutorialObjective = GameplayUiCatalog.Load().Mission(currentTask, Language);
                tutorialProgress = GameplayMissionProgression.TrackerText(tutorialObjective, Language);
            }
            minimapDisk.SetObjective(tutorialObjective, currentTask > 0 && !mainMenu && !journal && interacting == 0, tutorialProgress);
            float fusion = auxiliarySequence == TutorialAuxiliarySequence.TalkButtercup1 ? auxiliaryFusionMatter / 220f
                : Stage.Chapter == 5 && Stage.Step >= 4 ? 0
                : Mathf.Clamp01(((tutorialHudEntry.FusionMatterFraction ?? 0) * 220 + tutorialEarnedFusionMatter) / 220);
            minimapDisk.Update(Player.position, tutorialMapRatio, fusion, Player.eulerAngles.y,
                ViewCamera ? ViewCamera.transform.eulerAngles.y : yaw, auxiliaryMyPoint ? Mathf.Abs(Mathf.Sin(Time.time * Mathf.PI)) : 1,
                Stage.Chapter == 4 && Stage.Step is >= 9 and <= 16 or 109 or 210);
            // The authored map point may be a hidden marker separate from the combat NPC.
            actors.TryGetValue(ObjectiveNpc, out var npc);
            var objective = missionGoal ? missionGoal.transform : npc && npc.Hp > 0 ? npc.transform : null;
            if (objective)
            {
                var point = GameplayMinimap.Waypoint(GameplayMinimap.Project(objective.position - Player.position, tutorialMapRatio));
                minimapDisk.AddMarker(point.offset, point.edge ? waypointArrow : waypointDot, point.angle);
            }
            minimapDisk.Overlay.style.opacity = auxiliaryWaypointFlash ? Mathf.Abs(Mathf.Sin(Time.time * Mathf.PI)) : 1;
            minimapDisk.FinishMarkers();
        }

        void ReleaseTutorialMinimap()
        {
            tutorialMinimap = tutorialMinimapMenu = null; minimapDisk = null; waypointDot = waypointArrow = null;
            tutorialObjective = null; tutorialObjectiveTask = -1;

        }
    }

    /// <summary>The original left/right FM ring textures, clipped at the source 87,88 pixel pivot.</summary>
    sealed class TutorialFusionMeter : VisualElement
    {
        const float RingRadius = 80.5f;
        const float CapRadius = 5f;
        const int CapSegments = 12;
        static readonly Vector2 Pivot = new(87, 88);

        readonly Texture2D left, right;
        float fraction;
        public TutorialFusionMeter(Texture2D left, Texture2D right)
        {
            name = "tutorial-fusion-matter-meter"; pickingMode = PickingMode.Ignore;
            this.left = left; this.right = right;
            generateVisualContent += context => { Draw(context, left); Draw(context, right); };
        }
        public void SetFraction(float value)
        {
            value = float.IsFinite(value) ? Mathf.Clamp01(value) : 0;
            if (Mathf.Approximately(value, fraction)) return;
            fraction = value; MarkDirtyRepaint();
        }
        void Draw(MeshGenerationContext context, Texture2D texture)
        {
            if (!texture || fraction <= 0) return;
            // Keep the tip at the earned angle, even for a fill shorter than one cap.
            float sweep = fraction * Mathf.PI * 2;
            float capLength = fraction < 1 ? Mathf.Min(CapRadius, sweep * RingRadius) : 0;
            float body = sweep - capLength / RingRadius;
            int segments = Mathf.Max(1, Mathf.CeilToInt(fraction * 128));
            var mesh = context.Allocate(segments + 2, segments * 3, texture);
            mesh.SetNextVertex(Point(Pivot));
            for (int i = 0; i <= segments; i++)
            {
                Vector2 direction = Direction(body * i / segments);
                float dx = Mathf.Abs(direction.x) < .000001f ? float.PositiveInfinity : (direction.x > 0 ? 176 - Pivot.x : Pivot.x) / Mathf.Abs(direction.x);
                float dy = Mathf.Abs(direction.y) < .000001f ? float.PositiveInfinity : (direction.y > 0 ? 176 - Pivot.y : Pivot.y) / Mathf.Abs(direction.y);
                mesh.SetNextVertex(Point(Pivot + direction * Mathf.Min(dx, dy)));
            }
            for (int i = 0; i < segments; i++)
                Triangle(mesh, 0, i + 1, i + 2);

            if (capLength > 0) DrawCap(context, texture, Direction(body), capLength);
        }

        static void DrawCap(MeshGenerationContext context, Texture2D texture, Vector2 radial, float length)
        {
            // The artwork is centered one pixel to the right of the source pivot.
            Vector2 center = Pivot + radial * (RingRadius + radial.x);
            Vector2 tangent = new(-radial.y, radial.x);
            var mesh = context.Allocate(1 + 2 * (CapSegments + 1), 9 * CapSegments, texture);
            mesh.SetNextVertex(Point(center));
            for (int i = 0; i <= CapSegments; i++)
            {
                float angle = Mathf.PI * i / CapSegments;
                Vector2 offset = radial * Mathf.Cos(angle) + tangent * (Mathf.Sin(angle) * length / CapRadius);
                // Fade the outer pixel of the semicircle to smooth the moving edge.
                mesh.SetNextVertex(Point(center + offset * (CapRadius - .5f)));
                mesh.SetNextVertex(Point(center + offset * (CapRadius + .5f), 0));
            }
            for (int i = 1; i <= 2 * CapSegments; i += 2)
            {
                Triangle(mesh, 0, i, i + 2);
                Triangle(mesh, i, i + 1, i + 2);
                Triangle(mesh, i + 2, i + 1, i + 3);
            }
        }

        static Vector2 Direction(float angle) => new(Mathf.Sin(angle), -Mathf.Cos(angle));

        static Vertex Point(Vector2 point, byte alpha = 255) => new()
        {
            position = new Vector3(point.x, point.y, Vertex.nearZ),
            tint = new Color32(255, 255, 255, alpha),
            uv = new Vector2(point.x / 176, 1 - point.y / 176)
        };

        static void Triangle(MeshWriteData mesh, int a, int b, int c)
        {
            mesh.SetNextIndex((ushort)a);
            mesh.SetNextIndex((ushort)b);
            mesh.SetNextIndex((ushort)c);
        }
    }

    /// <summary>Source cnGUINanocom.RenderMaps: four 2048m tiles per axis, 148px viewport.</summary>
    public static class TutorialMinimapLayout
    {
        public readonly struct Sample
        {
            public readonly int Tile;
            public readonly Rect Uv, Destination, FullTile;
            public Sample(int tile, Rect uv, Rect destination, Rect fullTile)
            {
                Tile = tile;
                Uv = uv;
                Destination = destination;
                FullTile = fullTile;
            }
        }

        public static void Tiles(Vector3 player, float ratio, List<Sample> result, bool tutorial = false)
        {
            result.Clear();
            if (!float.IsFinite(player.x) || !float.IsFinite(player.z) || !float.IsFinite(ratio)) return;
            ratio = Mathf.Clamp(ratio, GameplayMinimap.MinRatio, GameplayMinimap.MaxRatio);
            float x = Mathf.Clamp01(player.x / 8192), z = Mathf.Clamp01(player.z / 8192), half = ratio / 512;
            float left = Mathf.Clamp01(x - half), right = Mathf.Clamp01(x + half), bottom = Mathf.Clamp01(z - half), top = Mathf.Clamp01(z + half);
            // The rotated district extends beyond the southern atlas boundary.
            if (tutorial)
            {
                z = player.z / 8192;
                bottom = z - half;
                top = Mathf.Min(1, z + half);
            }
            // Clip the atlas at the world boundary without stretching it under the markers.
            float scale = 74 / half;
            int firstCol = Mathf.Clamp(Mathf.FloorToInt(left * 4), 0, 3), lastCol = Mathf.Clamp(Mathf.FloorToInt((right - 1e-7f) * 4), 0, 3);
            int firstRow = Mathf.Clamp(Mathf.FloorToInt(bottom * 4), 0, 3), lastRow = Mathf.Clamp(Mathf.FloorToInt((top - 1e-7f) * 4), 0, 3);
            for (int row = firstRow; row <= lastRow; row++)
                for (int col = firstCol; col <= lastCol; col++)
                {
                    float x0 = Mathf.Max(left, col / 4f), x1 = Mathf.Min(right, (col + 1) / 4f);
                    float z0 = tutorial && row == 0 ? bottom : Mathf.Max(bottom, row / 4f), z1 = Mathf.Min(top, (row + 1) / 4f);
                    if (x1 <= x0 || z1 <= z0) continue;
                    result.Add(new Sample((3 - row) * 4 + col + 1,
                        new Rect(x0 * 4 - col, z0 * 4 - row, (x1 - x0) * 4, (z1 - z0) * 4),
                        new Rect(74 + (x0 - x) * scale, 74 + (z - z1) * scale, (x1 - x0) * scale, (z1 - z0) * scale),
                        new Rect(74 + (col * .25f - x) * scale, 74 + (z - (row + 1) * .25f) * scale, scale * .25f, scale * .25f)));
                }
        }
    }
}
