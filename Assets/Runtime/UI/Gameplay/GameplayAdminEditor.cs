using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FFOne.Network;
using FFOne.World;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        [Serializable]
        sealed class AdminPlacement
        {
            public string key = "";
            public int ty, kind, group, x, y, z, angle, revision;
            public bool boss = false, temporary = false;
        }

        [Serializable]
        sealed class AdminMissionEdit
        {
            public int task, waypoint;
            public string field = "", en = "", ru = "";
        }

        [Serializable]
        sealed class AdminRequest
        {
            public int id, count = 1, mission;
            public string action;
            public AdminPlacement row = new();
            public AdminMissionEdit edit = new();
        }

        [Serializable]
        sealed class AdminReply
        {
            public int id = 0;
            public bool more = false, warped = false;
            public string error = "";
            public AdminPlacement[] rows;
        }

        internal Func<byte[], Task> SendEditorCommand { private get; set; }
        int adminRequestId;
        AdminPlacement[] adminTemplates = Array.Empty<AdminPlacement>();
        bool adminTemplatesLoaded;

        async Task<AdminReply> EditWorld(AdminRequest request)
        {
            if (disposed || SendEditorCommand == null || chatUserLevel > ChatCommandCatalog.Developer)
                throw new InvalidOperationException(T("ui.admin_editor.editor_unavailable"));
            request.id = ++adminRequestId;
            var bytes = Encoding.UTF8.GetBytes(JsonUtility.ToJson(request));
            if (bytes.Length > 4092)
                throw new ArgumentException(T("ui.admin_editor.text_exceeds_the_message_limit"));
            var records = new List<AdminPlacement>();
            AdminReply reply = null;
            await AwaitChatReply(() => SendEditorCommand(bytes), ProtocolAdministration.EditReply, payload =>
            {
                var chunk = JsonUtility.FromJson<AdminReply>(Encoding.UTF8.GetString(payload));
                if (chunk == null || chunk.id != request.id) return false;
                if (chunk.rows != null) records.AddRange(chunk.rows);
                if (chunk.more) return false;
                reply = chunk;
                return true;
            });
            if (!string.IsNullOrEmpty(reply.error)) throw new InvalidOperationException(reply.error);
            reply.rows = records.ToArray();
            return reply;
        }

        static void ConfigureEditorList<TRecord>(ListView list, Func<TRecord, string> caption, Action<TRecord> select)
            where TRecord : class
        {
            list.makeItem = () =>
            {
                var label = new Label { enableRichText = false };
                label.AddToClassList("ff-admin-map-place");
                return label;
            };
            list.bindItem = (element, i) =>
            {
                string text = caption((TRecord)list.itemsSource[i]);
                ((Label)element).text = text;
                element.tooltip = text;
            };
            list.selectionChanged += rows => select(rows.OfType<TRecord>().FirstOrDefault());
        }

        static void ShowEditorRows<TRecord>(ListView list, List<TRecord> rows, int index, Action<TRecord> select)
            where TRecord : class
        {
            list.SetSelectionWithoutNotify(Array.Empty<int>());
            list.itemsSource = rows;
            if (rows.Count == 0) { select(null); return; }
            index = Mathf.Clamp(index, 0, rows.Count - 1);
            list.SetSelectionWithoutNotify(new[] { index });
            list.ScrollToItem(index);
            select(rows[index]);
        }

        string AdminPlacementName(AdminPlacement row)
        {
            if (row.kind == 1) return T("ui.admin_editor.egg") + $" #{row.ty}";
            var npc = WorldNpcCatalog.Load().Find(row.ty);
            string role = row.kind == 2 ? T("ui.admin_editor.group") : npc?.Hostile == true ? T("ui.admin_editor.mob") : "NPC";
            string name = npc == null ? "" : GameplayWorldAnnotations.NpcName(row.ty, language, npc);
            return $"{role} #{row.ty}   {name}";
        }

        Func<Task<string>> BindAdminNearby(VisualElement panel, Func<Func<Task<string>>, Task> execute,
            Action<string, bool> status, Func<int> waypointFilter, Action clearWaypoint)
        {
            TElement Find<TElement>(string role) where TElement : VisualElement =>
                FFView.RequireClass<TElement>(panel, "ff-admin-" + role);
            Button ButtonFor(string role, string caption, Action click)
            {
                var button = Find<Button>(role);
                button.SetCopy(caption);
                button.clicked += click;
                return button;
            }
            var list = Find<ListView>("records");
            var search = Find<TextField>("search");
            var title = Find<Label>("near-actor");
            var kind = Find<Button>("kind");
            var actor = Find<TextField>("actor-id");
            var x = Find<TextField>("x");
            var y = Find<TextField>("y");
            var z = Find<TextField>("z");
            var angle = Find<TextField>("angle");
            var confirm = Find<VisualElement>("confirm");
            var mutations = Find<VisualElement>("mutations");
            AdminPlacement selected = null;
            AdminPlacement[] entries = Array.Empty<AdminPlacement>();
            int category = 0;
            Button move = null, warp = null, remove = null;
            move = ButtonFor("save", T("ui.admin_editor.save_position"), () => Run("move"));
            warp = ButtonFor("goto", T("ui.admin_editor.teleport"), () => Run("goto"));
            remove = ButtonFor("remove", T("ui.admin_editor.delete"), () => Confirm(true));
            ButtonFor("add", T("ui.admin_editor.add"), () => Run("add"));
            ButtonFor("confirm-delete", T("ui.admin_editor.confirm_deletion"), () => Run("delete"));
            ButtonFor("cancel-delete", T("ui.admin_editor.cancel"), () => Confirm(false));
            ButtonFor("refresh", T("ui.admin_editor.refresh"), () =>
            {
                clearWaypoint();
                _ = execute(Refresh);
            });
            ButtonFor("at-player", T("ui.admin_editor.use_player_coordinates_and_heading"), PlayerPosition);
            kind.clicked += () => SetKind((category + 1) % 3);
            search.textEdition.placeholder = T("ui.admin_editor.name_or_id");
            search.SetValueWithoutNotify(PlayerPrefs.GetString("FFOne.Admin.Nearby.Search", ""));
            search.RegisterValueChangedCallback(e =>
            {
                if (waypointFilter() == 0) PlayerPrefs.SetString("FFOne.Admin.Nearby.Search", e.newValue);
                Filter();
            });
            ConfigureEditorList<AdminPlacement>(list,
                row => $"{(row.temporary ? "* " : "")}{AdminPlacementName(row)}    {row.x}, {row.y}", Select);
            return Refresh;

            async Task<string> Refresh()
            {
                int waypoint = waypointFilter();
                var reply = await EditWorld(new AdminRequest
                {
                    action = waypoint > 0 ? "waypoints" : "nearby", row = new AdminPlacement { ty = waypoint }
                });
                if (disposed || panel.panel == null) return "";
                entries = reply.rows;
                search.SetValueWithoutNotify(waypoint > 0 ? "" : PlayerPrefs.GetString("FFOne.Admin.Nearby.Search", ""));
                Filter();
                return waypoint > 0
                    ? T("ui.admin_editor.waypoint_waypoint_count_placements_refresh_to_see").Substitute("{waypoint}", waypoint.ToString()).Substitute("{count}", entries.Length.ToString())
                    : T("ui.admin_editor.count_placements_in_this_square_temporary").Substitute("{count}", entries.Length.ToString());
            }

            void Filter()
            {
                string query = search.value?.Trim().TrimStart('#') ?? "";
                var rows = entries.Where(r => query == "" || r.ty.ToString() == query ||
                    AdminPlacementName(r).IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                    .OrderBy(r => r.kind).ThenBy(r => r.ty).ThenBy(r => r.key).ToList();
                ShowEditorRows(list, rows, rows.FindIndex(r => r.key == selected?.key), Select);
            }

            void Select(AdminPlacement row)
            {
                selected = row;
                Confirm(false);
                move.SetEnabled(row != null && !row.temporary);
                remove.SetEnabled(row != null && waypointFilter() == 0);
                warp.SetEnabled(row != null);
                title.text = row == null ? T("ui.admin_editor.new_placement") : AdminPlacementName(row) +
                    (row.kind == 2 ? $"   ·   #{row.group}" : "");
                SetKind(row?.kind ?? 0);
                actor.value = row?.ty.ToString() ?? "";
                if (row == null) PlayerPosition();
                else SetPosition(row.x, row.y, row.z, row.angle);
            }

            void SetKind(int value)
            {
                category = value;
                kind.text = value switch
                {
                    1 => T("ui.admin_editor.egg"), 2 => T("ui.admin_editor.mob_group"), _ => T("ui.admin_editor.npc_mob")
                };
            }

            void SetPosition(int a, int b, int c, int heading)
            {
                x.value = a.ToString();
                y.value = b.ToString();
                z.value = c.ToString();
                angle.value = heading.ToString();
            }

            void PlayerPosition()
            {
                if (!locationDebugWorld || !locationDebugWorld.Player) return;
                var player = locationDebugWorld.Player;
                var pos = WorldCoordinates.ToServer(player.position);
                SetPosition(pos.x, pos.y, pos.z, WorldCoordinates.ToServerHeading(player.eulerAngles.y));
            }

            void Confirm(bool request)
            {
                confirm.EnableInClassList("ff-admin-hidden", !request);
                mutations.EnableInClassList("ff-admin-hidden", request);
                if (request && selected != null)
                    status(T("ui.admin_editor.delete_permanently") + AdminPlacementName(selected) +
                        $"   ({selected.x}, {selected.y}, {selected.z})", true);
                else status("", false);
            }

            void Run(string action)
            {
                var original = selected;
                if (action != "add" && original == null) return;
                if (action == "delete" && confirm.ClassListContains("ff-admin-hidden")) return;
                Confirm(false);
                _ = execute(async () =>
                {
                    var row = new AdminPlacement { key = original?.key ?? "", revision = original?.revision ?? 0 };
                    if (action is "add" or "move")
                    {
                        if (!int.TryParse(x.value, out row.x) || !int.TryParse(y.value, out row.y) ||
                            !int.TryParse(z.value, out row.z) || !int.TryParse(angle.value, out row.angle) ||
                            row.angle is < -360 or > 360 || !int.TryParse(actor.value, out row.ty) || row.ty <= 0)
                            throw new ArgumentException(T("ui.admin_editor.check_id_coordinates_and_heading"));
                        row.kind = category;
                        if (action == "move" && (row.ty != original.ty || category != original.kind))
                            throw new ArgumentException(T("ui.admin_editor.use_add_to_create_another_type"));
                        if (action == "add" && category == 2)
                        {
                            var templates = adminTemplatesLoaded ? adminTemplates : (await EditWorld(new AdminRequest { action = "catalog" })).rows;
                            var group = templates.FirstOrDefault(e => e.kind == 2 && e.ty == row.ty);
                            if (group == null) throw new ArgumentException(T("ui.admin_editor.no_group_for_that_leader"));
                            row.group = group.group;
                        }
                    }
                    int waypoint = waypointFilter();
                    var result = await EditWorld(new AdminRequest
                    {
                        action = waypoint > 0 && action == "move" ? "moveWaypoint" : action, row = row,
                        edit = new AdminMissionEdit { waypoint = waypoint }
                    });
                    if (result.warped) return null;
                    if (disposed || panel.panel == null) return "";
                    return await Refresh();
                });
            }
        }
    }
}
