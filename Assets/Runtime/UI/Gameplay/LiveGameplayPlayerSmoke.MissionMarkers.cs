#if UNITY_EDITOR || DEBUG
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FFOne.Network;
using FFOne.World;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    public sealed partial class LiveGameplayPlayerSmoke
    {
        async Task RadarHunt()
        {
            var world = frontend.LiveWorld;
            var session = frontend.LiveState;
            var ui = frontend.LiveUi;
            var options = SettingsPreferences.Defaults();
            options["display"]["compass"] = true;
            options["display"]["minimap"] = true;
            ui.ApplyDisplayPreferences(options);
            world.MovementEnabled = false;
            var icon = FFWidgets.Texture("ui/en/world-map/markers/map_icon_20");
            int Count(string part) => ui.Hud.View.Q(className: part).Query<Image>().ToList()
                .Count(i => i.image == icon && i.resolvedStyle.display == DisplayStyle.Flex);
            async Task Show(string phase, int count)
            {
                await Frames(8);
                RenderPipeline.SubmitRenderRequest(world.View,
                    new UniversalRenderPipeline.SingleCameraRequest { destination = worldTexture });
                Capture(uiTexture, "radar-" + phase, worldTexture);
                Check(icon && Count("ff-minimap-face") == count && Count("ff-compass") == count,
                    $"Radar {phase} has {count} target(s) on each display");
            }

            await Wait(() => world.IsReady && world.Replicas.Actors.Count(a => a.IsNpc && a.Entity.NpcType == 249) >= 12,
                "twelve live Fusion Spawns in Radar range");
            await Show("before", 0);
            await frontend.Session.ActivateNanoAsync(2);
            await Wait(() => session.Snapshot.HasBuff(13) && session.Snapshot.RadarTarget.HasValue, "Radar activated");
            var first = session.Snapshot.RadarTarget.Value;
            await Show("marked", 1);
            var mob = world.Replicas.FindNpc(first.Id).Entity;
            await frontend.LiveMoveTo(mob.X - 100, mob.Y, mob.Z);
            var before = session.Snapshot;
            received.Clear();
            float fired = Time.realtimeSinceStartup;
            await frontend.Session.AttackNpcsAsync(new[] { first.Id });
            await Wait(() => received.Contains(ProtocolGameplay.Reward) && !session.Snapshot.RadarTarget.HasValue,
                "marked enemy defeated and both reward and reset received");
            var after = session.Snapshot;
            int taros = after.Taros - before.Taros, fm = after.FusionMatter - before.FusionMatter;
            int crates = after.Inventory.Count(i => i.ItemType == 9) - before.Inventory.Count(i => i.ItemType == 9);
            Check((taros, fm, crates) is (310, 16, 0) or (31, 80, 0) or (31, 16, 1),
                $"one guaranteed bonus with {taros} taros, {fm} FM and {crates} chest(s)");
            await Show("waiting", 0);
            await Wait(() => session.Snapshot.RadarTarget.HasValue, "new Radar target selected");
            float elapsed = Time.realtimeSinceStartup - fired;
            Check(elapsed >= 7 && elapsed < 10 && session.Snapshot.RadarTarget.Value.Id != first.Id,
                $"Radar chose another spawn after {elapsed:F2} s from the fatal shot");
            await Show("next", 1);
            await frontend.Session.ActivateNanoAsync(-1);
            await Wait(() => !session.Snapshot.HasBuff(13) && !session.Snapshot.RadarTarget.HasValue, "Radar dismissed");
            await Show("off", 0);
        }

        async Task MissionMarkers()
        {
            var world = frontend.LiveWorld;
            var state = frontend.LiveState;
            NetworkEntityView Actor(int type) => world.Replicas.Actors.FirstOrDefault(a => a.IsNpc && a.Entity.NpcType == type);
            bool HasService(int type, int effect) => Actor(type) is { } actor &&
                actor.GetComponentsInChildren<Transform>().Any(t =>
                    t.name == "NPC service icon ES" + effect && t.GetComponentInChildren<Renderer>());

            await Wait(() => world.IsReady && Actor(771) && Actor(959) && Actor(55) && Actor(249) &&
                HasService(1042, 681) && HasService(1043, 681) && HasService(3202, 825) && Actor(3219),
                "both infected-zone warp agents and the Crocpot attendant have their own overhead icons");
            Check(!state.Snapshot.HasBuff(13), "no enemy radar buff masks the tracked mission");
            var red = FFWidgets.Texture(GameplayMinimap.Art + "map_icon_02");
            var question = FFWidgets.Texture(GameplayMinimap.Art + "map_icon_16");
            Check(red && question && red != question, "mission dot and question mark use distinct minimap textures");
            bool HasMarker(NetworkEntityView actor, Texture2D icon)
            {
                var offset = GameplayMinimap.Project(actor.transform.position - state.Snapshot.WorldPosition, GameplayMinimap.DefaultRatio);
                return frontend.LiveUi.Hud.View.Query<Image>().ToList().Any(image =>
                {
                    if (image.image != icon || image.resolvedStyle.display == DisplayStyle.None) return false;
                    var position = image.style.translate.value;
                    return Mathf.Abs(position.x.value - 91.5f - offset.x) < 1 &&
                           Mathf.Abs(position.y.value - 82.5f - offset.y) < 1;
                });
            }

            async Task Select(int mission, int destination)
            {
                if (state.Snapshot.CurrentMissionId != mission)
                    await state.SelectMissionAsync(mission, id => frontend.Session.TrackMissionAsync(id), false);
                await Wait(() => state.Snapshot.CurrentMissionId == mission, "server selected mission " + mission);
                await Frames(8);
                var group = world.Replicas.Actors.Where(a => a.IsNpc && a.Entity.NpcType == destination);
                var target = group.OrderBy(a => (a.transform.position - state.Snapshot.WorldPosition).sqrMagnitude).First();
                var markers = frontend.LiveUi.Hud.View.Query<Image>().ToList();
                Check(markers.Count(i => i.image == red && i.resolvedStyle.display != DisplayStyle.None) == 1 &&
                    HasMarker(target, red), $"mission {mission} has just one red marker at NPC type {destination}");
                Check(HasMarker(Actor(771), question) == (destination != 771),
                    "Mandark keeps his question mark unless he is the tracked destination");
                RenderPipeline.SubmitRenderRequest(world.View,
                    new UniversalRenderPipeline.SingleCameraRequest { destination = worldTexture });
                Capture(uiTexture, "markers-" + mission, worldTexture);
            }

            Check(world.Replicas.Actors.Count(a => a.IsNpc && a.Entity.NpcType == 249) >= 2,
                "multiple live Fusion Spawns are present during Eddy's mission");
            await Select(501, 55);
            await Select(512, 959);
            await MissionJournalRows();
            await Select(502, 771);
            await MissionMapZoom();
            var center = (Actor(1042).transform.position + Actor(1043).transform.position) * .5f + Vector3.up * 1.5f;
            var camera = world.View;
            camera.transform.position = center + new Vector3(0, .6f, -5);
            camera.transform.LookAt(center);
            RenderPipeline.SubmitRenderRequest(camera, new UniversalRenderPipeline.SingleCameraRequest { destination = worldTexture });
            Capture(worldTexture, "markers-services");
        }

        async Task MissionJournalRows()
        {
            var windows = frontend.LiveUi.Windows;
            Check(windows.Open(GameplayWindow.Journal), "open the mission journal with Eddy tracked");
            await Frames(8);
            var row = FFView.RequireClass<VisualElement>(windows.View, "ff-mission-row--current");
            var button = FFView.RequireClass<Button>(row, "ff-select-mission");
            var tag = FFView.RequireClass<VisualElement>(row, "ff-mission-row-current");
            var frame = FFView.RequireClass<VisualElement>(row, "ff-mission-row-frame");
            var title = FFView.RequireClass<Label>(row, "ff-row-title-label");
            var objective = FFView.RequireClass<Label>(row, "ff-row-objective-label");
            Check(row.ClassListContains("ff-mission-row--selected") && button.layout.height >= 85 &&
                tag.worldBound.yMax <= frame.worldBound.yMin + 1, "selected mission keeps its full expanded background and caption");
            Capture(uiTexture, "markers-journal");
            var other = windows.View.Query<VisualElement>(className: "ff-mission-row").ToList().First(r => r != row);
            Submit(FFView.RequireClass<Button>(other, "ff-select-mission"));
            await Frames(8);
            Check(!row.ClassListContains("ff-mission-row--selected") && button.layout.height >= 55 &&
                tag.worldBound.yMax <= frame.worldBound.yMin + 1 && objective.worldBound.yMax <= frame.worldBound.yMax + 1 &&
                title.resolvedStyle.fontSize == FFView.RequireClass<Label>(other, "ff-row-title-label").resolvedStyle.fontSize &&
                objective.resolvedStyle.fontSize == FFView.RequireClass<Label>(other, "ff-row-objective-label").resolvedStyle.fontSize,
                "viewing another mission preserves the tracked row's full size and both text styles");
            Capture(uiTexture, "markers-journal-current");
            windows.Close();
            await Frames(3);
        }

        async Task MissionMapZoom()
        {
            var windows = frontend.LiveUi.Windows;
            Check(windows.Open(GameplayWindow.Map), "open the Future map");
            await Frames(8);
            var viewport = FFView.RequireClass<VisualElement>(windows.View, "ff-world-map-viewport");
            var closer = FFView.RequireClass<Button>(windows.View, "ff-world-map-zoom-in");
            var farther = FFView.RequireClass<Button>(windows.View, "ff-world-map-zoom-out");
            var audio = FindAnyObjectByType<RetrobutionAudioController>();
            var cues = new List<string>();
            void Wheel(float delta, string cue)
            {
                cues.Clear();
                using var wheel = WheelEvent.GetPooled(new Event { type = EventType.ScrollWheel,
                    mousePosition = viewport.worldBound.center, delta = new Vector2(0, delta) });
                wheel.target = viewport;
                viewport.SendEvent(wheel);
                Check(cue == null ? cues.Count == 0 : cues.Count == 1 && cues[0] == "audio/sfx/ui/" + cue,
                    cue == null ? $"no sound beyond the {(delta < 0 ? "maximum" : "minimum")} zoom" : "map wheel plays " + cue);
            }
            audio.UiCuePlayed += cues.Add;
            try
            {
                Wheel(1, null);
                Wheel(-1, "height_up");
                Wheel(-1, null);
                Check(!closer.enabledSelf && farther.enabledSelf, "maximum zoom stays selected");
                await Task.Delay(500);
                Capture(uiTexture, "markers-zoom-in");
                Wheel(1, "height_down");
                Wheel(1, null);
                Check(closer.enabledSelf && !farther.enabledSelf, "minimum zoom stays selected");
                await Task.Delay(500);
                Capture(uiTexture, "markers-zoom-out");
            }
            finally
            {
                audio.UiCuePlayed -= cues.Add;
                windows.Close();
            }
        }
    }
}
#endif
