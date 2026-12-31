using System;
using System.Collections.Generic;
using System.Linq;
using FFOne.Content;
using FFOne.Network;
using FFOne.World;
using UnityEngine;

namespace FFOne.UI
{
    internal readonly struct ChatLocation
    {
        internal readonly string Subject, Format;
        internal readonly int? Id;

        internal readonly bool? Enabled;

        ChatLocation(string subject, int? id, string format, bool? enabled)
        {
            Subject = subject;
            Id = id;
            Format = format;
            Enabled = enabled;
        }

        internal static string Normalize(string word) => word.ToLowerInvariant() switch
        {
            "players" => "player",
            "mobs" => "mob",
            "npcs" => "npc",
            var name => name
        };

        internal static string ActorSubject(NetworkEntityView actor) => actor.Entity.Kind switch
        {
            WorldEntityKind.Npc => actor.Hostile ? "mob" : "npc",
            WorldEntityKind.Player => "pc",
            WorldEntityKind.Transportation => "transport",
            _ => null
        };

        internal static bool AcceptsId(string subject) => subject is "npc" or "mob" or "player" or "pc" or "transport" or "shiny";
        internal static bool IsFormat(string word) => word is "server" or "unity" or "tile";

        internal static bool TryParse(string[] args, out ChatLocation location)
        {
            location = default;
            int index = 0;
            string subject = args.Length == 0 ? "all" : Normalize(args[0]);
            if (IsFormat(subject) || subject is "on" or "off") subject = "all";
            else if (args.Length != 0) index++;
            if (subject is not ("all" or "self" or "camera" or "target" or "nano") && !AcceptsId(subject)) return false;

            bool? enabled = null;
            int? id = null;
            if (index < args.Length && args[index].Equals("off", StringComparison.OrdinalIgnoreCase))
            {
                if (index + 1 != args.Length) return false;
                enabled = false;
            }
            else
            {
                if (index < args.Length && args[index].Equals("on", StringComparison.OrdinalIgnoreCase))
                {
                    enabled = true;
                    index++;
                }
                if (AcceptsId(subject) && index < args.Length && int.TryParse(args[index], out int number))
                {
                    if (number <= 0) return false;
                    id = number;
                    enabled = true;
                    index++;
                }
                if (index < args.Length)
                {
                    string format = args[index++].ToLowerInvariant();
                    if (index != args.Length || !IsFormat(format)) return false;
                    location = new ChatLocation(subject, id, format, true);
                    return true;
                }
            }
            location = new ChatLocation(subject, id, "server", enabled);
            return true;
        }

        internal string Position(Vector3 point, float yaw, Vector3Int? server = null, int? heading = null)
        {
            if (Format == "tile") return $"tile  {Mathf.FloorToInt(point.x / 512)}  {Mathf.FloorToInt(point.z / 512)}";
            if (Format == "unity") return FormattableString.Invariant($"Unity  XYZ {point.x:F2}  {point.y:F2}  {point.z:F2}   {yaw:F0}°");
            var p = server ?? WorldCoordinates.ToServer(point);
            return $"XYZ {p.x}  {p.y}  {p.z}   {heading ?? WorldCoordinates.ToServerHeading(yaw)}°";
        }
    }

    // Each category retains its own coordinate system and optional ID filter.
    internal sealed class ChatLocations
    {
        static readonly string[] all = { "npc", "mob", "self", "pc", "nano", "shiny", "transport" };
        readonly Dictionary<string, ChatLocation> visible = new();
        internal bool Includes(string subject) => visible.ContainsKey(subject);
        internal bool HasLabels => visible.Count > (visible.ContainsKey("camera") ? 1 : 0);

        internal ChatLocation? For(string subject, int id = 0)
        {
            if (subject != null && visible.TryGetValue(subject, out var query) &&
                (!query.Id.HasValue || query.Id == id)) return query;
            return null;
        }

        internal bool Apply(ChatLocation query)
        {
            bool enabled = query.Enabled ?? (query.Subject switch
            {
                "all" => visible.Count == 0,
                "player" => !visible.ContainsKey("self") && !visible.ContainsKey("pc"),
                _ => !visible.ContainsKey(query.Subject)
            });
            void Set(string key)
            {
                if (enabled) visible[key] = query;
                else visible.Remove(key);
            }
            if (query.Subject == "all")
            {
                visible.Clear();
                if (enabled) foreach (string key in all) Set(key);
            }
            else if (query.Subject == "player")
            {
                Set("self");
                Set("pc");
            }
            else Set(query.Subject);
            return enabled;
        }
    }

    public sealed partial class GameplayUiController
    {
        readonly ChatLocations chatLocations = new();
        IReadOnlyCollection<ShinyInterest> nearbyShinies;
        bool showDebugIds, showCollider, showTraffic, showPacketHistory, showSpeedometer, hideHud;
        readonly Queue<uint> recentPackets = new();
        float trafficStart;
        int packetCount, payloadBytes;
        string trafficRate;

        bool SetLocationDebug(string[] args)
        {
            if (!ChatLocation.TryParse(args, out var query)) return false;
            bool enabled = chatLocations.Apply(query);
            RefreshLocationDebug();
            string key = enabled ? "ui.hud.chat.command.viewloc_on" : "ui.hud.chat.command.viewloc_off";
            AppendChat(ChatChannel.All, ChatLine.Localized(key, text => text.Replace("{subject}", query.Subject)));
            RefreshChat(chatView);
            return true;
        }

        IEnumerable<(int Id, string Name)> LocationChoices(string subject)
        {
            var world = locationDebugWorld;
            if (!world || !world.Player || !world.Replicas) yield break;
            var origin = world.Player.position;
            if (subject == "shiny")
            {
                if (nearbyShinies == null) yield break;
                foreach (var item in nearbyShinies.Where(s => !s.Removed && s.Map == world.MapNumber)
                    .OrderBy(s => (origin - WorldCoordinates.FromServer(s.X, s.Y, s.Z)).sqrMagnitude))
                    yield return (item.Id, $"Shiny #{item.Type}");
                yield break;
            }
            if (subject == "player")
            {
                yield return (session.Snapshot.PlayerId, session.Snapshot.DisplayName);
                subject = "pc";
            }
            foreach (var actor in world.Replicas.Actors.Where(a => GameplayWorldAnnotations.DiagnosticActor(a) &&
                    ChatLocation.ActorSubject(a) == subject)
                .OrderBy(a => (origin - a.transform.position).sqrMagnitude))
            {
                string name = GameplayWorldAnnotations.ActorName(actor.Entity, language, actor.Definition);
                yield return (actor.Entity.Id, string.IsNullOrEmpty(name) ? subject : name);
            }
        }

        bool SetChatDiagnostics(string name, string[] args)
        {
            if (name == "rule")
            {
                if (args.Length != 1 || args[0] is not ("1" or "2")) return false;
                string prefix = args[0] == "1" ? "ui.rule.vehicle." : "ui.rule.combining.";
                // Each paragraph has its own source. Show one timestamp for the whole command.
                ChatLine Rule(string part) => ChatLine.Localized(prefix + part, text => text.Trim());
                ShowSystemChat(Rule("title"));
                ShowSystemChat(Rule("description"), continuation: true);
                ShowSystemChat(Rule(args[0] == "1" ? "details" : "rules"), continuation: true);
                return true;
            }
            if (args.Length != 0 && (name != "viewnetinfo" || args.Length != 1 ||
                !args[0].Equals("history", StringComparison.OrdinalIgnoreCase))) return false;
            ChatLine Listing(IEnumerable<string> lines)
            {
                string text = string.Join(", ", lines);
                return text.Length == 0
                    ? ChatLine.Localized("ui.hud.chat.command.empty", template => template.Replace("{command}", name))
                    : new ChatLine("/" + name + "   " + text);
            }
            switch (name)
            {
                case "viewid": showDebugIds = !showDebugIds; break;
                case "viewcol": showCollider = !showCollider; break;
                case "speedometer": showSpeedometer = !showSpeedometer; break;
                case "viewnetinfo":
                    showTraffic = args.Length > 0 || !showTraffic;
                    showPacketHistory = args.Length > 0 && !showPacketHistory;
                    trafficStart = Time.unscaledTime;
                    trafficRate = "";
                    packetCount = payloadBytes = 0;
                    recentPackets.Clear();
                    break;
                case "hideui":
                    hideHud = !hideHud;
                    layers.Host(UiLayer.Hud).EnableInClassList("ff-hud--hidden", hideHud);
                    break;
                case "tasklog":
                    ShowSystemChat(Listing(session.Snapshot.RunningQuests.Select(q => q.TaskId.ToString())));
                    break;
                case "qinven":
                    ShowSystemChat(Listing(session.Snapshot.QuestInventory.Where(item => !item.IsEmpty)
                        .Select(item => $"[{item.Slot}] #{item.ItemId} ×{item.Quantity}")));
                    break;
                default: return false;
            }
            RefreshLocationDebug();
            return true;
        }

        void RecordChatTraffic(ProtocolFrame frame)
        {
            if (!showTraffic) return;
            packetCount++;
            payloadBytes += frame.Payload.Length;
            if (!showPacketHistory) return;
            if (recentPackets.Count >= 4) recentPackets.Dequeue();
            recentPackets.Enqueue(frame.PacketType);
        }

        string TrafficLine()
        {
            float elapsed = Time.unscaledTime - trafficStart;
            if (elapsed >= 1)
            {
                trafficRate = T("ui.chat_diagnostics.packetcount_packets_s_payloadbytes_b_s").Substitute("{packetCount}", (packetCount / elapsed).ToString("F0")).Substitute("{payloadBytes}", (payloadBytes / elapsed).ToString("F0"));
                trafficStart = Time.unscaledTime;
                packetCount = payloadBytes = 0;
            }
            string line = T("ui.chat_diagnostics.incoming") + trafficRate;
            if (showPacketHistory) line += "\n" + string.Join("   ", recentPackets.Select(p => $"{p:X8}"));
            return line;
        }

        internal string SpeedLine(Vector3 velocity)
        {
            // Compare actual ground speed with the admin run speed, even while jumping.
            float speed = new Vector2(velocity.x, velocity.z).magnitude;
            return T("ui.chat_diagnostics.speed").Substitute("{speed}", speed.ToString("F2"))
                .Substitute("{units}", Mathf.RoundToInt(speed * 100).ToString());
        }

        void RefreshLocationDebug()
        {
            var cameraLocation = chatLocations.For("camera");
            bool visible = (cameraLocation.HasValue || showCollider || showTraffic || showSpeedometer) && locationDebugWorld &&
                locationDebugWorld.IsReady && locationDebugWorld.Player;
            locationDebug.EnableInClassList("ff-location-debug--visible", visible);
            if (!visible) return;
            locationDebug.EnableInClassList("ff-location-debug--beside-hint", worldWelcome != null && CanShowWorldWelcome);
            var lines = new List<string>(4);
            if (showSpeedometer) lines.Add(SpeedLine(locationDebugWorld.Velocity));
            if (cameraLocation.HasValue && locationDebugWorld.View)
            {
                var camera = locationDebugWorld.View.transform;
                lines.Add(T("ui.chat_diagnostics.camera") + "   " + T("ui.chat_diagnostics.map") + locationDebugWorld.MapNumber +
                    "   " + cameraLocation.Value.Position(camera.position, camera.eulerAngles.y));
            }
            if (showCollider && locationDebugWorld.View)
            {
                var ray = locationDebugWorld.View.ViewportPointToRay(new Vector3(.5f, .5f));
                lines.Add(Physics.Raycast(ray, out var hit, 1000, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)
                    ? $"{hit.collider.name}   {WorldCoordinates.ToServer(hit.point)}" : T("ui.chat_diagnostics.no_collider"));
            }
            if (showTraffic) lines.Add(TrafficLine());
            locationDebug.text = string.Join("\n", lines);
        }
    }
}
