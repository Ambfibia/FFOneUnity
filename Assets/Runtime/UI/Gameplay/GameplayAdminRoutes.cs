using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FFOne.World;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        [Serializable]
        sealed class AdminEditorRow : AdminPlacement
        {
            public string name = "";
            public int count = 0, speed = 0, stop = 0;
            public bool cycle = false, fast = false;
        }

        [Serializable]
        struct AdminPoint
        {
            public int x, y, z;
        }

        [Serializable]
        sealed class AdminRoute
        {
            public string key = "", name = "";
            public int map;
            public bool cycle, fast;
            public List<AdminPoint> points = new();
        }

        [Serializable]
        sealed class RouteRequest : AdminRequest
        {
            public AdminRoute route;
        }

        // A complete edit fits in one 4092-byte request, including UTF-8 names.
        const int RoutePointLimit = 80;
        AdminRoute routeDraft;
        AdminRouteMarkers routeMarkers;
        Button menuMarkPoint;
        Label routeShortcutLabel;

        void RefreshRouteShortcut()
        {
            bool recording = AdminAvailable && routeDraft != null && locationDebugWorld && locationDebugWorld.Player;
            menuMarkPoint.parent.EnableInClassList("nanocom-shortcuts--recording", recording);
            routeShortcutLabel.SetCopy(T("ui.routes.mark"));
            menuMarkPoint.SetEnabled(recording && routeDraft.points.Count < RoutePointLimit);
        }

        void ClearRouteDraft()
        {
            routeDraft = null;
            if (routeMarkers) UnityEngine.Object.Destroy(routeMarkers.gameObject);
            routeMarkers = null;
        }

        void MarkRoutePoint()
        {
            if (!AdminAvailable || routeDraft == null || !locationDebugWorld || !locationDebugWorld.Player ||
                routeDraft.map != locationDebugWorld.MapNumber || routeDraft.points.Count >= RoutePointLimit) return;
            var point = WorldCoordinates.ToServer(locationDebugWorld.Player.position);
            var points = routeDraft.points;
            if (points.Count > 0)
            {
                var last = points[^1];
                if (last.x == point.x && last.y == point.y && last.z == point.z)
                {
                    ShowSystemChat(T("ui.routes.duplicate"));
                    return;
                }
            }
            if (!routeMarkers)
            {
                var root = new GameObject("Admin route");
                root.transform.SetParent(locationDebugWorld.transform, false);
                routeMarkers = root.AddComponent<AdminRouteMarkers>();
            }
            points.Add(new AdminPoint { x = point.x, y = point.y, z = point.z });
            routeMarkers.AddPoint(WorldCoordinates.FromServer(point.x, point.y, point.z), locationDebugWorld.View);
            Windows.Close();
        }

        Action BindAdminRoutes(VisualElement panel, Func<Func<Task<string>>, Task> execute, Action<string, bool> status)
        {
            TElement Find<TElement>(string role) where TElement : VisualElement =>
                FFView.RequireClass<TElement>(panel, "ff-route-" + role);
            string Text(string key) => T("ui.routes." + key);
            Button ButtonFor(string key, Action action)
            {
                var button = Find<Button>(key);
                button.text = Text(key);
                button.clicked += () =>
                {
                    if (!AdminAvailable || chatPending || Windows.Current != GameplayWindow.Admin) return;
                    playSound?.Invoke("button");
                    action();
                };
                return button;
            }

            var list = Find<ListView>("list");
            var actors = Find<ListView>("actors");
            var search = Find<TextField>("search");
            var name = Find<TextField>("name");
            var title = Find<Label>("title");
            var info = Find<Label>("info");
            var browser = Find<VisualElement>("browser");
            var actions = Find<VisualElement>("actions");
            var record = Find<VisualElement>("record");
            var shape = Find<VisualElement>("shape");
            var speed = Find<VisualElement>("speed");
            var naming = Find<VisualElement>("naming");
            var npcs = Find<VisualElement>("npcs");
            var screens = new[] { actions, record, shape, speed, naming, npcs };
            var entries = Array.Empty<AdminEditorRow>();
            AdminEditorRow selected = null, actor = null;
            string selectedKey = "";
            search.textEdition.placeholder = Text("search");
            name.textEdition.placeholder = Text("name");
            Button back = null, create = null, finish = null, play = null, save = null, apply = null;
            back = ButtonFor("back", Refresh);
            create = ButtonFor("create", () =>
            {
                if (!locationDebugWorld || !locationDebugWorld.Player) return;
                locationDebugWorld.CancelAdminRoute();
                routeDraft = new AdminRoute { map = locationDebugWorld.MapNumber };
                Windows.Open(GameplayWindow.NanoCom);
            });
            finish = ButtonFor("finish", () => Show(shape, Text("finish"), Text("shape")));
            ButtonFor("resume", () => Windows.Close());
            ButtonFor("discard", () => { ClearRouteDraft(); Refresh(); });
            ButtonFor("cycle", () => SetShape(true));
            ButtonFor("linear", () => SetShape(false));
            ButtonFor("fast", () => SetSpeed(true));
            ButtonFor("slow", () => SetSpeed(false));
            ButtonFor("rename", () => NameRoute(selected.name));
            play = ButtonFor("play", () => _ = execute(Play));
            var assign = ButtonFor("assign", () => _ = execute(ChooseActor));
            assign.EnableInClassList("ff-admin-hidden", !CanSummonNpc);
            apply = ButtonFor("apply", () => _ = execute(Assign));
            save = ButtonFor("save", () => _ = execute(Save));
            name.RegisterValueChangedCallback(e => save.SetEnabled(!string.IsNullOrWhiteSpace(e.newValue)));
            search.RegisterValueChangedCallback(_ => Filter());
            ConfigureEditorList<AdminEditorRow>(list, row => row.name, Select);
            ConfigureEditorList<AdminEditorRow>(actors, row => $"{AdminPlacementName(row)}    {row.x}, {row.y}", SelectActor);
            actions.SetEnabled(false);
            return Refresh;

            void SelectActor(AdminEditorRow row)
            {
                actor = row;
                apply.SetEnabled(row != null);
            }

            void Refresh()
            {
                if (routeDraft == null)
                {
                    _ = execute(Load);
                    return;
                }
                int count = routeDraft.points.Count;
                if (routeMarkers) routeMarkers.SetCyclic(false);
                finish.SetEnabled(count >= 2);
                Show(record, Text("create"), $"{Text("points")}  {count} / {RoutePointLimit}");
                status(Text("record_hint"), false);
            }

            void Show(VisualElement screen, string caption, string details)
            {
                foreach (var section in screens) section.EnableInClassList("ff-admin-hidden", screen != section);
                browser.SetEnabled(screen == actions);
                actions.SetEnabled(selected != null);
                back.EnableInClassList("ff-admin-hidden", screen == actions || screen == record);
                title.text = caption;
                info.text = details;
            }

            async Task<string> Load()
            {
                var reply = await EditWorld(new AdminRequest { action = "routes" });
                if (disposed || panel.panel == null) return "";
                entries = reply.rows;
                Filter();
                return Text("play_hint");
            }

            void Filter()
            {
                string query = search.value?.Trim() ?? "";
                var rows = entries.Where(r => r.name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                    .OrderBy(r => r.name.StartsWith("#", StringComparison.Ordinal))
                    .ThenBy(r => int.TryParse(r.name.TrimStart('#'), out int id) ? id : int.MaxValue)
                    .ThenBy(r => r.name).ToList();
                ShowEditorRows(list, rows, rows.FindIndex(r => r.key == selectedKey), Select);
            }

            void Select(AdminEditorRow row)
            {
                selected = row;
                selectedKey = row?.key;
                create.SetEnabled(locationDebugWorld && locationDebugWorld.Player);
                play.SetEnabled(row != null && locationDebugWorld && locationDebugWorld.CanFly);
                Show(actions, row?.name ?? Text("empty"), row == null ? "" :
                    $"{Text(row.cycle ? "cycle" : "linear")}    ·    {Text(row.fast ? "fast" : "slow")}\n" +
                    $"{Text("points")}  {row.count}\nX {row.x}    Y {row.y}    Z {row.z}");
            }

            void SetShape(bool cycle)
            {
                routeDraft.cycle = cycle;
                routeMarkers.SetCyclic(cycle);
                Show(speed, Text(cycle ? "cycle" : "linear"), Text("speed"));
            }

            void SetSpeed(bool fast)
            {
                routeDraft.fast = fast;
                NameRoute(routeDraft.name);
            }

            void NameRoute(string initial)
            {
                Show(naming, Text("name"), "");
                name.SetValueWithoutNotify(initial);
                save.SetEnabled(!string.IsNullOrWhiteSpace(initial));
                name.Focus();
                name.SelectAll();
            }

            async Task<string> Save()
            {
                var draft = routeDraft;
                var route = draft ?? new AdminRoute { key = selected.key };
                route.name = name.value.Trim();
                var reply = await EditWorld(new RouteRequest
                {
                    action = draft == null ? "renameRoute" : "saveRoute",
                    route = route
                });
                if (disposed) return "";
                if (draft != null && draft == routeDraft) ClearRouteDraft();
                if (panel.panel == null) return "";
                selectedKey = reply.rows[0].key;
                search.SetValueWithoutNotify("");
                await Load();
                return Text("saved");
            }

            async Task<string> ChooseActor()
            {
                var reply = await EditWorld(new AdminRequest { action = "nearby" });
                if (disposed || panel.panel == null) return "";
                var rows = reply.rows.Where(row => row.kind == 0 && !row.temporary).ToList();
                ShowEditorRows(actors, rows, 0, SelectActor);
                Show(npcs, selected.name, Text("assign_hint"));
                return rows.Count == 0 ? Text("no_actors") : "";
            }

            async Task<string> Assign()
            {
                await EditWorld(new RouteRequest
                {
                    action = "assignRoute",
                    row = new AdminPlacement { key = actor.key, revision = actor.revision },
                    route = new AdminRoute { key = selected.key }
                });
                if (!disposed && panel.panel != null) Select(selected);
                return Text("assigned");
            }

            async Task<string> Play()
            {
                var world = locationDebugWorld;
                var route = selected;
                var first = WorldCoordinates.FromServer(route.x, route.y, route.z);
                if (!world || !world.Player || !world.CanFly || !NetworkWorldController.HasCoverage(world.MapNumber, first))
                    throw new InvalidOperationException(Text("unavailable"));
                var reply = await EditWorld(new RouteRequest
                {
                    action = "playRoute", route = new AdminRoute { key = route.key }
                });
                // The GOTO closes the menu before the multipart editor reply arrives.
                if (disposed || !world || world != locationDebugWorld) return "";
                if (!reply.warped || reply.rows.Length != route.count || route.count < 2)
                    throw new InvalidOperationException(Text("unavailable"));
                var points = reply.rows.Select(r => new AdminRoutePlayback.Point(
                    WorldCoordinates.FromServer(r.x, r.y, r.z), r.speed * .01f, r.stop)).ToArray();
                if (!world.PlayAdminRoute(new AdminRoutePlayback(points, route.cycle, route.fast)))
                    throw new InvalidOperationException(Text("unavailable"));
                return null;
            }
        }
    }
}
