using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.Network;
using FFOne.World;
using UnityEngine;
using UnityEngine.UIElements;
using static FFOne.UI.FFWidgets;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        const string TransportArt = "ui/en/transportation/", MapArtRoot = "ui/en/world-map/";
        TravelLocation transportHub;
        TravelTrip selectedTrip;
        bool turboTravel;
        Rect transportCamera, transportTarget;
        int transportZone;
        readonly List<(VisualElement image,Vector3 location,float offset)> transportPins=new();
        string TransportText(string key) => LocalizationCatalog.Lookup("ui.transportation." + key, language);

        internal static string TransportLocationName(TravelLocation location, string language)
        {
            string table = location.Type == 1 ? "transportation_warp_string" : "broomstick_string";
            string key = $"content.tabledata.transportation.{table}.{location.Id}.str_location_name";
            string name = LocalizationCatalog.Lookup(key, language);
            return name == key || string.IsNullOrWhiteSpace(name) ? location.Name : name.Trim();
        }

        internal static string TransportRegionName(TravelLocation location, string language)
        {
            // Future is explicit in the transportation table, even outside named district bounds.
            string zone = location.IsFuture ? "The Future" : CharacterLocations.Resolve(location.X, location.Y)?.Zone;
            string key = zone switch
            {
                "The Future" => "future",
                "The Suburbs" => "suburbs",
                "Downtown" => "downtown",
                "The Wilds" => "wilds",
                "The Darklands" => "darklands",
                _ => "unknown"
            };
            return LocalizationCatalog.Lookup("content.transportation.region." + key, language);
        }

        const string TransportViewAddress = "ui/views/Retrobution/WorldMap";

        static TElement TransportRole<TElement>(VisualElement view, string role) where TElement : VisualElement =>
            FFView.RequireClass<TElement>(view, role);

        VisualElement BuildTransportView()
        {
            transportCamera = default;
            var root = FFView.InstantiateClass(TransportViewAddress, "transport-root");
            var panel = TransportRole<VisualElement>(root, "transport-window");
            var map = TransportRole<Image>(panel, "transport-map");
            var detail = FFWidgets.Texture(WorldMapArt.Detail);
            map.generateVisualContent += context => WorldMapArt.WorldMap(context, map, detail, transportZone);
            var scan = TransportRole<VisualElement>(panel, "transport-scan");
            var large = TransportRole<VisualElement>(scan, "transport-scan-large");
            var small = TransportRole<VisualElement>(scan, "transport-scan-small");
            float opened = Time.time;
            scan.schedule.Execute(() =>
            {
                float age = Time.time - opened;
                large.style.top = Mathf.Repeat(age * .15f, 1 + 64f / 630) * 630 - 64;
                small.style.top = Mathf.Min(Mathf.Repeat(age * .5f, 1) * 630, 626);
                transportCamera = RetrobutionMapLayout.Advance(transportCamera, transportTarget, Time.unscaledDeltaTime);
                PlaceTransportMap(map);
            }).Every(16);
            void SetLabel(string role, string caption)
            {
                var label = TransportRole<Label>(panel, role);
                label.text = FFStyle.Caption(caption);
                AutoFit(label);
            }
            SetLabel("transport-title", TransportText("title"));
            SetLabel("transport-where", TransportText("where_to"));
            BindServicePortrait(TransportRole<Image>(panel, "transport-npc"), 90, 90, .5f, 1.2f, 0);
            TransportRole<Button>(panel, "transport-close").clicked += () =>
            {
                if (TravelBusy) return;
                playSound?.Invoke("button");
                Windows.Close();
            };
            var go = TransportRole<Button>(panel, "transport-go");
            go.text = FFStyle.Caption(TransportText("go_now"));
            go.clicked += () => _ = DepartTransport(root);
            AutoFit(go);
            var register = TransportRole<Button>(panel, "transport-register");
            register.AddToClassList("transport-hidden");
            var turbo = TransportRole<VisualElement>(panel, "transport-turbo-controls");
            turbo.EnableInClassList("transport-hidden", transportHub.Type != 2);
            if (transportHub.Type == 2)
            {
                SetLabel("transport-turbo-title", TransportText("turbo_travel"));
                var hint = TransportRole<Label>(turbo, "transport-turbo-hint");
                hint.text = T("ui.transportation.2_speed_2_fare");
                AutoFit(hint);
                TransportRole<Button>(turbo, "transport-turbo").clicked += () =>
                {
                    if (TravelBusy) return;
                    turboTravel = !turboTravel;
                    playSound?.Invoke("button");
                    FillTransport(root);
                };
            }
            else
                TransportRole<Button>(turbo, "transport-turbo").name = "";
            FillTransport(root);
            return root;
        }

        void FillTransport(VisualElement root)
        {
            var hub=transportHub; var panel=TransportRole<VisualElement>(root, "transport-window"); var list=TransportRole<ScrollView>(panel, "transport-routes");
            var markers=TransportRole<VisualElement>(panel, "transport-markers"); markers.Clear(); transportPins.Clear();
            var start=WorldCoordinates.FromServer(hub.X,hub.Y,hub.Z);
            var selected = travelCatalog.Locations.FirstOrDefault(l =>
                selectedTrip != null && l.Type == selectedTrip.Type && l.Id == selectedTrip.To);
            var focus = selected == null ? start : WorldCoordinates.FromServer(selected.X, selected.Y, selected.Z);
            int zone = RetrobutionMapLayout.Zone(0, focus);
            bool future = zone is RetrobutionMapLayout.Future or RetrobutionMapLayout.Tutorial;
            bool dark = zone == RetrobutionMapLayout.Dark;
            var map = TransportRole<Image>(panel, "transport-map");
            var texture = Texture(MapArtRoot + "maps/" + (future ? "freezone_002" : dark ? "darkland_002" : "payzone_004"));
            transportZone = zone;
            transportTarget = TransportViewport(zone, hub.Type, focus);
            // Cross-zone trips switch atlases. Interpolating through the other atlas shows unrelated terrain.
            if (transportCamera.width == 0 || map.image != texture) transportCamera = transportTarget;
            map.image = texture;
            bool ready=!TravelBusy;
            bool registered=Unlocked(hub.Type,hub.Id);
            var subtitle=TransportRole<Label>(panel, "transport-subtitle");
            string caption = string.IsNullOrEmpty(travelStatus)
                ? FFStyle.Caption(TransportLocationName(hub, language))
                : travelStatus;
            if (subtitle.text != caption)
            {
                subtitle.text = caption;
                AutoFit(subtitle);
                FitTree(subtitle.parent);
            }
            var go = TransportRole<Button>(panel, "transport-go");
            go.SetEnabled(ready && registered && selectedTrip != null && session.Snapshot.Taros >= Fare(selectedTrip));
            TransportRole<VisualElement>(panel, "transport-turbo-check").EnableInClassList("transport-hidden", !turboTravel);
            TransportRole<Button>(panel, "transport-turbo").SetEnabled(ready && hub.Type == 2);
            void Mark(TravelLocation loc, string sprite, float offset = 0)
            {
                var location = WorldCoordinates.FromServer(loc.X, loc.Y, loc.Z);
                if (RetrobutionMapLayout.Zone(0, location) != zone) return;
                var marker = (Image)FFView.InstantiateClass(TransportViewAddress, "transport-marker");
                marker.name = "marker-" + loc.Id;
                marker.image = Texture(TransportArt + "markers/" + sprite);
                markers.Add(marker);
                transportPins.Add((marker, location, offset));
            }
            string kind=hub.Type==1?"warp":"wyvern";
            // Trips are fixed for this hub. Keep the buttons attached while changing selection
            // or fare so focus, the gamepad frame and the scroll position survive the update.
            int index = 0;
            foreach(var trip in travelCatalog.Trips.Where(t=>t.Type==hub.Type && t.From==hub.Id && t.Npc==travelNpc.NpcType))
            {
                var dest=travelCatalog.Locations.FirstOrDefault(l=>l.Type==trip.Type && l.Id==trip.To);
                if(dest==null)continue;
                bool open=Unlocked(trip.Type,trip.To);
                bool isSelected=selectedTrip==trip;
                if (index == list.childCount)
                {
                    var button = (Button)FFView.InstantiateClass(TransportViewAddress, "transport-route-row");
                    button.name = "transport-trip-" + trip.Id;
                    button.clicked += () => { selectedTrip = trip; playSound?.Invoke("button"); FillTransport(root); };
                    list.Add(button);
                }
                var row = (Button)list[index++];
                TransportRole<VisualElement>(row, "transport-route-selection").EnableInClassList("transport-hidden", !isSelected);
                TransportRole<Image>(row, "transport-route-icon").image = Texture(dest.Icon is >= 0 and < 33
                    ? "icons/transport/transport_" + dest.Icon.ToString("00")
                    : TransportArt + "markers/fallback_route");
                var name = TransportRole<Label>(row, "transport-route-name");
                name.text = FFStyle.Caption(TransportLocationName(dest, language));
                AutoFit(name);
                var destination = WorldCoordinates.FromServer(dest.X, dest.Y, dest.Z);
                var region = TransportRole<Label>(row, "transport-route-region");
                region.text = FFStyle.Caption(TransportRegionName(dest, language));
                AutoFit(region);
                int original = TransportFare(trip, turboTravel);
                int price = Fare(trip);
                bool discounted = price < original;
                var previous = TransportRole<VisualElement>(row, "transport-original-price");
                previous.EnableInClassList("transport-hidden", !discounted);
                if (discounted) TransportRole<Label>(previous, "transport-original-fare").text = original.ToString();
                var fare = TransportRole<Label>(row, "transport-route-fare");
                fare.text = price.ToString();
                fare.EnableInClassList("transport-fare--turbo", !discounted && turboTravel);
                fare.EnableInClassList("transport-fare--unavailable", !discounted && price > session.Snapshot.Taros);
                bool covered = NetworkWorldController.HasCoverage(0, destination);
                row.SetEnabled(ready && registered && open && covered);
                Mark(dest,(open?"registered":"unregistered")+"_"+kind);
                if(isSelected && (hub.Type==2 || !future))Mark(dest,"selected_"+kind);
            }
            Mark(hub,"registered_"+kind); Mark(hub,"start_label",26);PlaceTransportMap(map);
        }

        void PlaceTransportMap(Image map)
        {
            RetrobutionMapLayout.SetUv(map, transportCamera);
            foreach(var pin in transportPins)
            {
                float x=(pin.location.x/8192-transportCamera.x)/transportCamera.width*590-18+pin.offset;
                float y=(1-(pin.location.z/8192-transportCamera.y)/transportCamera.height)*630-18;
                pin.image.style.left=x;pin.image.style.top=y;
                pin.image.EnableInClassList("transport-hidden", x < 0 || x + 36 > 590 || y < 0 || y + 36 > 630);
            }
        }

        internal static Rect TransportViewport(int zone, int transportType, Vector3 focus)
        {
            // The original 2360 x 2520 m view exceeds the entire Future zone.
            // Leave room to pan and keep the same aspect as the 590 x 630 panel.
            var bounds = RetrobutionMapLayout.Bounds(zone);
            float unitsPerPixel = transportType == 2 ? 4 : 8;
            float scale = Mathf.Min(unitsPerPixel / 8192, Mathf.Min(bounds.width / 590, bounds.height / 630) * .65f);
            var size = new Vector2(590, 630) * scale;
            var center = new Vector2(focus.x, focus.z) / 8192;
            return RetrobutionMapLayout.Clamp(zone, new Rect(center - size / 2, size));
        }

        internal static int TransportFare(TravelTrip trip, bool turbo, int activeVouchers = 0)
        {
            int price = trip.Cost * (turbo && trip.Type == 2 ? 2 : 1);
            // Woosh and SCAMPER share the Warp registration table and packet type.
            int voucher = trip.Type switch
            {
                1 when WorldNpcDefinition.IsWooshOperator(trip.Npc) => ProtocolItemUse.WooshVoucherId,
                1 => ProtocolItemUse.ScamperVoucherId,
                2 => ProtocolItemUse.SkywayVoucherId,
                _ => 0
            };
            return (activeVouchers & ProtocolItemUse.VoucherBit(voucher)) != 0 ? (int)(price * 4L / 5) : price;
        }

        int Fare(TravelTrip trip) => TransportFare(trip, turboTravel, session.Snapshot.ActiveTravelVouchers);
        async Task DepartTransport(VisualElement root)
        {
            var trip=selectedTrip;
            if (Windows.View != root || travelToken.IsCancellationRequested || !TravelAvailable || trip == null ||
                !Unlocked(trip.Type, trip.To) || session.Snapshot.Taros < Fare(trip)) return;
            var departure = ServiceVoice?.Invoke(travelNpc, "ClickMove") ?? Task.CompletedTask;
            // Capture the route before closing the operator. TripFail is reported outside the window.
            int npc = travelNpc.Id;
            bool turbo = turboTravel;
            var request = BeginTravel(ProtocolTravel.TripOk, () => travelClient.TravelAsync(npc, trip.Id, turbo, travelToken),
                trip.Type == 2 ? departure : null);
            ClearConversation();
            Windows.Close();
            await request;
        }
    }
}
