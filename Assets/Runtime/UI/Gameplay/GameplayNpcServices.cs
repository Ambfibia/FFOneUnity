using System;
using System.Collections.Generic;
using System.Linq;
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
        WorldEntity serviceMenuNpc;

        string ServiceText(string key) => FFOne.Content.LocalizationCatalog.Lookup("ui.mission.npc.service." + key,language);

        void AddCommerceAction(List<(string id, string label, string icon, Action run)> rows,
            WorldEntity npc, WorldNpcDefinition definition)
        {
            const string journal = "ui/en/gameplay/journal/";
            if (definition.IsBank)
                rows.Add(("npc-bank", ServiceText("bank"), journal + "npcicon_bank",
                    () => OpenNpcService(npc, definition)));
            else if (definition.IsVendor)
                rows.Add(("npc-store", ServiceText("store"), journal + "npcicon_vendor",
                    () => OpenNpcService(npc, definition)));
        }

        VisualElement BuildNpcServices()
        {
            const string quest="ui/en/gameplay/mission/npc/", journal="ui/en/gameplay/journal/";
            var npc=serviceMenuNpc;
            var definition=WorldNpcCatalog.Load().Find(npc.NpcType);
            var rows=new List<(string id,string label,string icon,Action run)>();
            AddCommerceAction(rows, npc, definition);
            switch(definition.Category)
            {
                case 7: case 8: case 9:
                    rows.Add(("npc-use-service",ServiceText("nano_station"),journal+"npcicon_nanotune",OpenNanoStation)); break;
                case 13: case 14:
                    if (definition.Category == 13)
                    {
                        if (raceRunning)
                            rows.Add(("race-start", ServiceText("race_cancel"), journal + "npcicon_ep", ConfirmRaceCancellation));
                        else
                            rows.Add(("race-start", ServiceText("race"), journal + "npcicon_ep", () =>
                            {
                                Windows.Close();
                                _ = SendRace(0x310000a4, () => travelClient.RaceStartAsync(npc.Id, true, 0, travelToken));
                            }));
                    }
                    rows.Add(("race-rank", ServiceText("race_rank"), journal + "npcicon_08", OpenRaceRankings));
                    break;
                case 28:
                    rows.Add(("npc-barber", ServiceText("barber"), "ui/en/gameplay/interaction/icons/auction", () => OpenBarber(npc))); break;
                case 26:
                    rows.Add(("npc-use-service",ServiceText("combine"),journal+"npcicon_20",()=>OpenCroc(npc)));break;
                default:
                    if (transportHub == null) break;
                    rows.Add(("npc-use-service",ServiceText("transportation"),journal+(transportHub.Type==2?"npcicon_10":"npcicon_11"),()=>{
                        travelNpc = npc;
                        crocView = false;
                        travelStatus = "";
                        Windows.Open(GameplayWindow.Travel);
                    }));break;
            }
            if (ShowServiceMissions(npc))
                rows.Add(("npc-missions",T("ui.npc_services.missions"),MissionServiceIcon,()=>OpenNpcConversation(npc)));
            rows.Add(("npc-dismiss",T("ui.npc_services.close"),quest+"npcicon_exit",()=>Windows.Close()));

            var root = BuildServiceRows(definition, rows);
            if (transportHub?.Npc == npc.NpcType)
            {
                var status = FFView.RequireClass<Label>(root, "npc-service-status");
                FFWidgets.AutoFit(status);
                void UpdateStatus()
                {
                    status.text = travelStatus;
                    status.EnableInClassList("npc-service-status--notice", !string.IsNullOrEmpty(travelStatus));
                }
                root.userData = (Action)UpdateStatus;
                UpdateStatus();
            }
            return root;
        }

        const string ServiceMenuView = "ui/views/Retrobution/MissionJournal";
        internal const string MissionServiceIcon = "npc-service-journal";
        VisualElement serviceMenuPanel;

        VisualElement BuildServiceRows(WorldNpcDefinition definition, List<(string id,string label,string icon,Action run)> rows, Dictionary<string, Button> actions = null)
        {
            var root = FFView.InstantiateClass(ServiceMenuView, "npc-service-root");
            root.EnableInClassList("npc-service-root--russian", language == "ru");
            var panel = FFView.RequireClass<VisualElement>(root, "npc-service-window");
            serviceMenuPanel = panel;
            panel.EnableInClassList("npc-service-window--compact", rows.Count <= 2);
            var title = FFView.RequireClass<Label>(panel, "npc-service-name");
            title.text = FFStyle.Caption(NpcSpeaker(definition.Type));
            AutoFit(title);
            var list = FFView.RequireClass<VisualElement>(panel, "npc-service-rows");
            foreach (var choice in rows)
            {
                var hit = (Button)FFView.InstantiateClass(ServiceMenuView, "npc-service-action");
                hit.name = choice.id;
                hit.text = FFStyle.Caption(choice.label).Trim();
                var icon = FFView.RequireClass<Image>(hit, "npc-service-icon");
                if (choice.icon == MissionServiceIcon)
                    icon.AddToClassList(MissionServiceIcon);
                else
                    icon.image = Texture(choice.icon);
                hit.clicked += () => {
                    if (!TravelAvailable) return;
                    playSound?.Invoke("button");
                    choice.run();
                };
                actions?.Add(choice.id, hit);
                list.Add(hit);
                AutoFit(hit);
            }
            FFView.RequireClass<Button>(panel, "npc-service-close").clicked += () => Windows.Close();
            root.RegisterCallback<GeometryChangedEvent>(_ => ScaleServiceMenu(panel, root.resolvedStyle.width, root.resolvedStyle.height));
            return root;
        }

        static void ScaleServiceMenu(VisualElement panel, float width, float height)
        {
            if (panel == null || !(width > 0 && height > 0)) return;
            float scale = RetrobutionLayout.MissionScale(width, height);
            panel.style.scale = new Scale(new Vector3(scale, scale, 1));
            panel.style.left = GameplayNpcMissionView.PanelCenter(width, scale);
        }
    }
}
