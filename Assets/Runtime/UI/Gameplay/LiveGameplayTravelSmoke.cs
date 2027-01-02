#if UNITY_EDITOR || DEBUG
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
        async Task CaptureRaceSpore(WorldRaceRing pod)
        {
            var world = frontend.LiveWorld;
            var camera = world.View;
            var plane = pod.Renderers.Single(renderer => renderer && renderer.sharedMaterial.GetFloat("_DstBlend") == (float)BlendMode.One);
            // The race begins while the camera is still returning from the starter.
            var follow = Quaternion.Euler(LegacyGameplayCameraInput.DefaultPitch, world.Heading, 0);
            await Wait(() => Quaternion.Angle(camera.transform.rotation, follow) < .1f, "race camera returned to the player");
            var direction = Vector3.ProjectOnPlane(camera.transform.forward, Vector3.up).normalized;
            var approach = pod.WorldCenter - direction * Mathf.Max(3.4f, pod.Volume.bounds.extents.x + 1.5f) - camera.transform.right * 1.5f;
            var point = WorldCoordinates.ToServer(approach - Vector3.up * .7f);
            await frontend.LiveMoveTo(point.x, point.y, point.z);
            await Frames(10);
            var visible = camera.WorldToViewportPoint(plane.bounds.center);
            Check(visible.z > 0 && visible.x > 0 && visible.x < 1 && visible.y > 0 && visible.y < 1 &&
                plane.enabled && !plane.forceRenderingOff && plane.isVisible, "race spore glow is visible on approach before pickup");
            Capture(worldTexture, "race-approach");
            var position = camera.transform.position;
            var sample = new Texture2D(256, 256, TextureFormat.RGBA32, false);
            var previous = RenderTexture.active;
            try
            {
                // Use the world camera so the billboard, culling and lighting match the race.
                camera.transform.position = plane.bounds.center - camera.transform.forward * 4.5f;
                Color32[] Sample(string name)
                {
                    var request = new UniversalRenderPipeline.SingleCameraRequest { destination = worldTexture };
                    RenderPipeline.SubmitRenderRequest(camera, request);
                    Capture(worldTexture, name);
                    RenderTexture.active = worldTexture;
                    sample.ReadPixels(new Rect((worldTexture.width - sample.width) / 2, (worldTexture.height - sample.height) / 2,
                        sample.width, sample.height), 0, 0);
                    return sample.GetPixels32();
                }
                var lit = Sample("race-spore");
                plane.enabled = false;
                var plain = Sample("race-spore-base");
                int glowPixels = 0;
                for (int i = 0; i < lit.Length; i++)
                    if (lit[i].g > plain[i].g + 10 && lit[i].b > plain[i].b + 10) glowPixels++;
                Check(glowPixels > lit.Length / 100, $"race spore adds a visible cyan halo ({glowPixels} pixels)");
            }
            finally
            {
                RenderTexture.active = previous;
                Destroy(sample);
                plane.enabled = true;
                camera.transform.position = position;
            }
            await Frames(2);
        }

        async Task NanoReward(int slot)
        {
            var world = frontend.LiveWorld;
            var initial = frontend.LiveState.Snapshot;
            var expected = initial.NanoSlots.ToArray();
            Check(System.Array.IndexOf(expected, 0) == slot && initial.Nanos.Any(n => n.Id == 2 && n.SkillId == 0),
                "an interrupted Nano reward has an empty slot and no chosen power");
            expected[slot] = 2;
            await Wait(() => world.RewardSubject && world.RewardSubject.GetComponent<WorldNanoCompanion>().Model,
                "the restored reward loads Numbuh Two into the world camera");
            var nano = world.RewardSubject.GetComponent<WorldNanoCompanion>();
            var animation = nano.Model.GetComponentInChildren<Animation>();
            if (slot == 1)
            {
                Check(animation && animation.IsPlaying("call"), "the acquired Nano plays its entrance motion");
                await Frames(3);
                Capture(worldTexture, "nano-reward-call");
            }
            var view = frontend.Root.Q(className: "nano-reward-screen");
            var choices = view.Query<Button>(className: "nano-reward-select").ToList();
            await Wait(() => choices.Count == 3 && choices.All(b => b.worldBound.width > 0 && b.enabledInHierarchy),
                "all three Nano powers are selectable");
            await Frames(6);
            var bounds = view.worldBound;
            var rect = view.Q(className: "nano-reward-panel").worldBound;
            Check(Mathf.Abs(rect.center.x - (bounds.x + bounds.width * .75f)) < 2 &&
                choices.All(b => bounds.Contains(b.worldBound.min) && bounds.Contains(b.worldBound.max) &&
                    b.panel.Pick(b.worldBound.center) == b),
                "the tuning panel is centered at three quarters and every button receives pointer input");
            var projected = world.View.WorldToViewportPoint(nano.Model.transform.position);
            Check(projected.z > 0 && projected.x > 0 && projected.x < .5f && projected.y > .157f && projected.y < .843f,
                "the reward is framed to the left of the powers and between the black bars");
            Check(Vector3.Dot(nano.Model.transform.forward, world.View.transform.forward) < -.99f &&
                projected.z <= 2.01f && world.Player.GetComponentsInChildren<Renderer>().All(r => r.forceRenderingOff),
                "the selection close-up faces the new Nano and hides the player");
            Capture(worldTexture, "nano-reward-world");
            Capture(uiTexture, "nano-reward-powers");
            Submit(choices[0]);
            await Wait(() => frontend.LiveState.Snapshot.Nanos.Any(n => n.Id == 2 && n.SkillId == 4) &&
                frontend.LiveState.Snapshot.NanoSlots.SequenceEqual(expected), "the server fills the first free slot and confirms the power");
            Check(frontend.LiveState.Snapshot.FusionMatter == initial.FusionMatter && received.Contains(0x31000029) &&
                received.Contains(ProtocolGameplay.NanoEquipSuccess), "initial tuning is free and both server replies arrived");
            await Wait(() => !world.RewardSubject && view.parent == null, "the skill presentation releases the camera and HUD");
            await Frames(5);
            Check(world.Player.GetComponentsInChildren<Renderer>().Any(r => r.enabled && !r.forceRenderingOff),
                "the normal player model is visible after selection");
            Capture(uiTexture, "nano-reward-hud");
        }

        async Task VerifyRaceVoice(int npcType, string takePrefix, System.Func<Task> interact, string description)
        {
            // Clip filenames changed between publications. The localized service
            // address and the actor playing it identify the same take in both.
            var audio = frontend.GetComponent<RetrobutionAudioController>();
            string prefix = $"audio/voice/{frontend.VoiceLanguage}/{takePrefix}";
            string address = null;
            AudioSource source = null;
            AudioClip clip = null;
            void ObserveVoice(Transform speaker, string key, AudioSource playing)
            {
                if (!speaker || !speaker.TryGetComponent<NetworkEntityView>(out var actor) || actor.Entity.NpcType != npcType) return;
                if (key != prefix + "01" && key != prefix + "02" && key != prefix + "03") return;
                address = key;
                source = playing;
                clip = playing.clip;
            }

            audio.NpcVoicePlayed += ObserveVoice;
            try
            {
                await interact();
                await Wait(() => source && clip && source.clip == clip && source.isPlaying &&
                    !source.mute && source.volume > 0 && source.timeSamples > 0, description);
                Debug.Log($"RACE VOICE: NPC {npcType} played {address} ({clip.name}, sample {source.timeSamples})");
            }
            finally
            {
                audio.NpcVoicePlayed -= ObserveVoice;
            }
        }

        async Task VerifyWarpDeparture(string capture)
        {
            await Wait(() => frontend.Root.Q(className: "world-warp-bars") != null ||
                frontend.LoadingPhase != FrontendLoadingPhase.Hidden, "the portal starts its departure sequence");
            await Frames(2);
            var world = frontend.LiveWorld;
            var player = world.Player;
            var center = world.View.WorldToViewportPoint(player.position + Vector3.up);
            Check(!world.MovementEnabled && frontend.LoadingPhase == FrontendLoadingPhase.Hidden &&
                !world.ConversationNpcId.HasValue && center.z > 0 && center.x > .2f && center.x < .8f &&
                center.y > .1f && center.y < .9f &&
                player.GetComponentsInChildren<SkinnedMeshRenderer>().Any(r => r.enabled && !r.forceRenderingOff),
                "the player is visible between the bars before the destination loads");
            Check(player.GetComponentsInChildren<ParticleSystemRenderer>().Any(r => r.enabled && !r.forceRenderingOff &&
                r.sharedMaterial && r.sharedMaterial.renderQueue == (int)UnityEngine.Rendering.RenderQueue.Overlay &&
                r.GetComponent<ParticleSystem>().particleCount > 0), "the tutorial departure flash is emitting over the player");
            Capture(worldTexture, capture);
        }

        async Task Travel()
        {
            NetworkEntityView Npc(int type) => frontend.LiveWorld.Replicas.Actors.First(a => a.Entity.Kind == WorldEntityKind.Npc && a.Entity.NpcType == type);
            async Task Open(int type)
            {
                var npc = Npc(type); await frontend.LiveMoveTo(npc.Entity.X, npc.Entity.Y, npc.Entity.Z);
                await Wait(() => frontend.LiveWorld.IsReady, "travel NPC scenery is ready");
                var location = WorldTravelCatalog.Load().Locations.SingleOrDefault(stop => stop.Npc == type);
                bool firstVisit = location != null && !frontend.LiveUi.Unlocked(location.Type, location.Id);
                Check(frontend.LiveUi.OpenNpcTravel(npc.Entity, npc.Definition), "native NPC travel window opens for type " + type);
                await Frames(4);
                await Wait(() => !frontend.LiveUi.TravelBusy, "automatic transport registration settled");
                if (location != null)
                {
                    await Frames(2);
                    var status = FFView.RequireClass<Label>(frontend.LiveUi.Windows.View, "npc-service-status");
                    string key = location.Type == 1 ? "ui.transportation.registered.warp" : "ui.transportation.registered.hub";
                    string notice = FFOne.Content.LocalizationCatalog.Lookup(key, frontend.Language);
                    Check(firstVisit ? status.text == notice && !string.IsNullOrWhiteSpace(notice) &&
                        status.resolvedStyle.display == DisplayStyle.Flex && status.worldBound.height > 0 :
                        string.IsNullOrEmpty(status.text), $"registration status matches first visit ({firstVisit}) for {type}");
                    Capture(uiTexture, "registration-" + type + (firstVisit ? "-first" : "-repeat"));
                }
                var service=frontend.LiveUi.Windows.View?.Q<Button>("npc-use-service");
                if(service!=null){Submit(service);await Frames(4);}
                if (location != null)
                    Check(FFView.RequireClass<Label>(frontend.LiveUi.Windows.View, "transport-subtitle").text ==
                        FFStyle.Caption(GameplayUiController.TransportLocationName(location, frontend.Language)),
                        "route list shows the station name without repeating the registration notice");
            }
            await Open(640);
            int nano = frontend.LiveState.Snapshot.NanoSlots.First(id=>id>0);
            Submit(frontend.LiveUi.Windows.View.Q<Button>("inventory-nano-"+nano));
            await Frames(4); Capture(uiTexture,"nano-station");
            Check(frontend.LiveUi.Windows.View.Q<Button>("station-slot-"+System.Array.IndexOf(frontend.LiveState.Snapshot.NanoSlots.ToArray(),nano))!=null,
                "equipped Nano card exposes its station action");
            Submit(frontend.LiveUi.Windows.View.Q<Button>("close-nano-card"));
            Submit(frontend.LiveUi.Windows.View.Q<Button>("inventory-nano-2"));
            Check(frontend.LiveState.Snapshot.Nanos.Any(n => n.Id == 2 && n.SkillId == 4) &&
                frontend.LiveState.Snapshot.NanoSlots[2] == 2, "station displays the first power and auto-equipped Nano");
            Submit(frontend.LiveUi.Windows.View.Q<Button>("station-slot-2"));
            await Wait(() => frontend.LiveState.Snapshot.NanoSlots[2] <= 0, "station can unequip the awarded Nano");
            int fm=frontend.LiveState.Snapshot.FusionMatter;
            Submit(frontend.LiveUi.Windows.View.Q<Button>("tune-5"));
            await Wait(()=>frontend.LiveState.Snapshot.Nanos.Any(n=>n.Id==2 && n.SkillId==5) && frontend.LiveState.Snapshot.FusionMatter<fm && frontend.LiveState.Snapshot.Inventory[46].IsEmpty,
                "station retune consumes the catalyst stack and level-based FM");
            Submit(frontend.LiveUi.Windows.View.Q<Button>("station-slot-2"));
            await Wait(()=>frontend.LiveState.Snapshot.NanoSlots[2]==2,"station equips Nano in chosen slot");
            Submit(frontend.LiveUi.Windows.View.Q<Button>("station-slot-2"));
            await Wait(()=>frontend.LiveState.Snapshot.NanoSlots[2]<=0,"station unequips selected Nano");
            frontend.LiveUi.Windows.Close();
            await Open(3133);
            await Wait(()=>Npc(3133).GetComponentsInChildren<SkinnedMeshRenderer>().Any(r=>r.enabled) ||
                Npc(3133).GetComponentsInChildren<MeshRenderer>().Any(r=>r.enabled), "Croc Pot NPC model is ready");
            await Wait(() => frontend.LiveUi.Windows.View.Q<Image>("croc-npc").image is RenderTexture,
                "Croc Pot portrait loaded independently of the service NPC");
            await Frames(3);
            Capture((RenderTexture)frontend.LiveUi.Windows.View.Q<Image>("croc-npc").image, "croc-npc-portrait");
            void SelectCroc(int slot, string side)
            {
                var view = frontend.LiveUi.Windows.View;
                Submit(view.Q<Button>("inventory-slot-" + slot)); Submit(view.Q<Button>("croc-" + side));
            }
            SelectCroc(40, "looks"); SelectCroc(41, "stats"); await Frames(4);
            var workshop = frontend.LiveUi.Windows.View;
            int balance = frontend.LiveState.Snapshot.Taros;
            Check(balance < 2463 && workshop.Q<Label>("croc-cost").text == "2463" && workshop.Q<Button>("croc-combine").enabledSelf,
                "Croc Pot shows the exact price and accepts a valid recipe");
            Capture(uiTexture, "croc-pot");
            Submit(workshop.Q<Button>("croc-combine"));
            await Frames(3);
            Check(frontend.Root.Q<Button>("prompt-confirm") != null && !frontend.LiveUi.TravelBusy,
                "Croc Pot warns about insufficient Taros before sending a request");
            Capture(uiTexture, "croc-insufficient-taros");
            Submit(frontend.Root.Q<Button>("prompt-confirm"));
            Check(frontend.LiveState.Snapshot.Taros == balance && !frontend.LiveUi.TravelBusy,
                "Dismissing the warning does not charge or start a combination");
            frontend.LiveUi.Windows.Close();
            // Fund a successful UI attempt through normal player mail. This leaves the
            // preceding low-wallet check meaningful and exercises the same production path.
            using (var donor = new FusionClient())
            {
                var endpoint = LoginServer.Parse(System.Environment.GetEnvironmentVariable(FFOne.Integration.DevelopmentConnection.ServerVariable)).Endpoint;
                var roster = await donor.LoginAsync("127.0.0.1", endpoint.Port, "unitytrava", "test-only-password");
                await donor.EnterWorldAsync(roster.Single().Uid); await donor.CompleteLoadingAsync();
                await donor.SendMailAsync(frontend.LiveState.Snapshot.CharacterUid, "Croc Pot", "Acceptance Taros", 15000, System.Array.Empty<MailAttachment>());
                await Wait(() => frontend.LiveUi.UnreadMail > 0, "normal donor sends Croc Pot funds through production mail");
                frontend.LiveUi.OpenMail(); await Wait(() => !frontend.LiveUi.MailBusy && frontend.LiveUi.Windows.View.Query<Button>().ToList().Any(b => b.name.StartsWith("mail-row-")), "Croc Pot funding letter appears in the native inbox");
                Submit(frontend.LiveUi.Windows.View.Query<Button>().ToList().Single(b => b.name.StartsWith("mail-row-")));
                await Wait(() => !frontend.LiveUi.MailBusy && frontend.LiveUi.Windows.View.Q<Button>("mail-take-taros").enabledSelf, "native funding letter opens");
                int before = frontend.LiveState.Snapshot.Taros; Submit(frontend.LiveUi.Windows.View.Q<Button>("mail-take-taros"));
                await Wait(() => !frontend.LiveUi.MailBusy && frontend.LiveState.Snapshot.Taros == before + 15000, "native wallet claims the real Croc Pot funding");
                Submit(frontend.LiveUi.Windows.View.Q<Button>("mail-delete")); Submit(frontend.Root.Q<Button>("prompt-confirm"));
                await Wait(() => !frontend.LiveUi.MailBusy && !frontend.LiveUi.Windows.View.Query<Button>().ToList().Any(b => b.name.StartsWith("mail-row-")), "funding message is deleted after the claim");
                frontend.LiveUi.Windows.Close(); await donor.LeaveWorldAsync();
            }
            for (int attempt = 0; attempt < 10 && !frontend.LiveState.Snapshot.Inventory[1].IsEmpty; attempt++)
            {
                await Open(3133); SelectCroc(40, "looks"); SelectCroc(1, "stats");
                int before = frontend.LiveState.Snapshot.Taros; Submit(frontend.LiveUi.Windows.View.Q<Button>("croc-combine")); Submit(frontend.Root.Q<Button>("prompt-confirm"));
                await Wait(() => frontend.LiveUi.Windows.View.Q<Image>("croc-waiting-npc").image is RenderTexture,
                    "Croc Pot cooking animation loaded");
                await Frames(4);
                Capture((RenderTexture)frontend.LiveUi.Windows.View.Q<Image>("croc-waiting-npc").image, "croc-waiting-portrait");
                await Wait(() => !frontend.LiveUi.TravelBusy && frontend.LiveState.Snapshot.Taros == before - 948, "native Croc Pot confirms an attempt and applies exactly one charge");
                await Frames(4); Capture(uiTexture, "croc-result");
                if (!frontend.LiveState.Snapshot.Inventory[1].IsEmpty)
                    Submit(frontend.Root.Q<Button>("prompt-confirm"));
                frontend.LiveUi.Windows.Close();
            }
            Check(frontend.LiveState.Snapshot.Inventory[1].IsEmpty && frontend.LiveState.Snapshot.Inventory[40].Option == (67 << 16), "native Croc Pot success consumes only the stats slot and preserves exact appearance metadata");
            foreach (var pair in new[] { (967, 4), (968, 5) })
            {
                await Open(pair.Item1);
                Check(frontend.LiveUi.Unlocked(1, pair.Item2), "SCAMPER registered at first contact");
                await Wait(() => !frontend.LiveUi.TravelBusy, "native SCAMPER registration acknowledged"); frontend.LiveUi.Windows.Close();
            }
            var welcome = frontend.Root.Q(className: "ff-world-welcome");
            Check(welcome?.resolvedStyle.display == DisplayStyle.Flex, "the world welcome is visible before opening the route");
            await Open(967); await Frames(4);
            var route = frontend.LiveUi.Windows.View.Q<Button>("transport-trip-5");
            var hit = route?.panel?.Pick(route.worldBound.center);
            Check(welcome.resolvedStyle.display == DisplayStyle.None && hit != null && (hit == route || route.Contains(hit)),
                "the welcome leaves the transport row accessible to the pointer");
            Capture(uiTexture, "transport");
            int wallet = frontend.LiveState.Snapshot.Taros; Submit(route);
            Submit(frontend.LiveUi.Windows.View.Q<Button>("transport-go"));
            await Wait(() => frontend.LiveState.Snapshot.Taros == wallet - 93 && !frontend.LiveUi.Windows.IsOpen, "native SCAMPER trip applies its fare and closes the route window");
            await VerifyWarpDeparture("transport-departure");
            await Wait(() => frontend.LoadingPhase != FrontendLoadingPhase.Hidden, "SCAMPER shows the destination loading screen");
            double opened = Time.realtimeSinceStartupAsDouble;
            await Frames(2);
            Capture(uiTexture, "transport-loading");
            await Wait(() => frontend.LoadingPhase == FrontendLoadingPhase.Hidden && frontend.LiveWorld.MovementEnabled,
                "SCAMPER restores input after loading the destination");
            Check(Time.realtimeSinceStartupAsDouble - opened >= 1 && frontend.LiveWorld.Stream.DestinationReady &&
                !frontend.LiveWorld.Replicas.ModelsPending && !frontend.LiveWorld.LocalNano.ModelPending,
                "The loading screen stayed up for at least one second and covered all destination actors and cells");
            await Frames(4);
            Check(welcome.panel != null && welcome.resolvedStyle.display == DisplayStyle.Flex,
                "the original welcome returns after the transport window closes");
            var stop = WorldTravelCatalog.Load().Locations.Single(l => l.Type == 1 && l.Id == 5);
            Check(Vector3.Distance(frontend.LiveWorld.Player.position, WorldCoordinates.FromServer(stop.X, stop.Y, stop.Z)) < .2f, "native route reaches its exact authored destination");
            await frontend.LiveMoveTo(632032, 187177, -5500); await Wait(() => frontend.LiveWorld.IsReady, "overworld returns to the acceptance NPC area");
            await Wait(() => frontend.LiveWorld.Replicas.Actors.Any(a => a.Entity.NpcType == 2591), "Skyway destination registrar enters native interest");
            await Open(2591);
            Check(frontend.LiveUi.Unlocked(2, 11), "Skyway destination registered at first contact");
            await Wait(() => !frontend.LiveUi.TravelBusy, "native Skyway destination registers");
            int farewells = 0;
            var destinationUi = frontend.LiveUi;
            var playVoice = destinationUi.ServiceVoice;
            destinationUi.ServiceVoice = (npc, cue) =>
            {
                if (npc.NpcType == 2591 && cue == "Farewell") farewells++;
                return playVoice(npc, cue);
            };
            try
            {
                Submit(FFView.RequireClass<Button>(destinationUi.Windows.View, "transport-close"));
                Check(!destinationUi.Windows.IsOpen && farewells == 1, "Manual Skyway close requests exactly one farewell");
            }
            finally { destinationUi.ServiceVoice = playVoice; }
            await frontend.LiveMoveTo(444813, 346594, -5264);
            await Wait(() => frontend.LiveWorld.IsReady && frontend.LiveWorld.Replicas.Actors.Any(a => a.Entity.NpcType == 995), "native world admits the actual Skyway source cell");
            await Open(995);
            Check(frontend.LiveUi.Unlocked(2, 33), "Skyway source registered at first contact");
            await Wait(() => !frontend.LiveUi.TravelBusy, "native Skyway source registers");
            int carriedSlot = System.Array.FindIndex(frontend.LiveState.Snapshot.NanoSlots.ToArray(), id =>
                frontend.LiveState.Snapshot.Nanos.Any(n => n.Id == id && n.Stamina > 0));
            Check(carriedSlot >= 0, "Skyway fixture has a Nano with stamina");
            await frontend.Session.ActivateNanoAsync(carriedSlot);
            await Wait(() =>
            {
                if (frontend.LiveState.Snapshot.ActiveNanoSlot != carriedSlot) return false;
                var nano = frontend.LiveWorld.LocalNano;
                return nano && nano.Model;
            }, "Nano is visibly carried before boarding Skyway");
            Capture(worldTexture, "skyway-before-boarding");
            wallet = frontend.LiveState.Snapshot.Taros;
            var departures = new System.Collections.Generic.List<string>();
            var boardingUi = frontend.LiveUi;
            var playDeparture = boardingUi.ServiceVoice;
            double finished = double.PositiveInfinity;
            boardingUi.ServiceVoice = async (npc, cue) =>
            {
                if (npc.NpcType == 995) departures.Add(cue);
                await playDeparture(npc, cue);
                if (cue == "ClickMove") finished = Time.realtimeSinceStartupAsDouble;
            };
            try
            {
                Submit(boardingUi.Windows.View.Q<Button>("transport-trip-78"));
                Submit(boardingUi.Windows.View.Q<Button>("transport-go"));
                Check(!boardingUi.Windows.IsOpen && boardingUi.TravelBusy, "Skyway closes the route window on departure input");
                await Wait(() => frontend.LiveWorld.Riding && boardingUi.TravelBusy && !boardingUi.Windows.IsOpen,
                    "native Skyway flight locks ground movement and financial actions");
                Check(Time.realtimeSinceStartupAsDouble >= finished + .5, "Boarding waited for voice and effect plus half a second");
                Check(departures.SequenceEqual(new[] { "ClickMove" }), "Skyway departure plays one take without a farewell");
            }
            finally { boardingUi.ServiceVoice = playDeparture; }
            await Wait(() =>
            {
                if (!frontend.LiveWorld.Riding || frontend.LiveState.Snapshot.ActiveNanoSlot >= 0) return false;
                var nano = frontend.LiveWorld.LocalNano;
                return nano && nano.NanoId == 0 && !nano.Model;
            }, "Skyway boarding recalls the visible Nano in the client and on the server");
            await Frames(2); Capture(worldTexture, "skyway-nano-recalled");
            var rider = frontend.LiveWorld;
            var departurePoint = rider.Player.position;
            bool followedFlight = false;
            void ObserveSkyway(GameplayUiState state)
            {
                if (rider.Riding && state.WorldPosition == rider.Player.position &&
                    Vector3.Distance(state.WorldPosition, departurePoint) > 1)
                    followedFlight = true;
            }
            frontend.LiveState.Changed += ObserveSkyway;
            try
            {
                await Wait(() => !rider.Riding || followedFlight, "Skyway advances after boarding");
                Check(followedFlight && !rider.InputBlocked,
                    "Skyway updates the map from the interpolated rider position and releases camera input before arrival");
            }
            finally { frontend.LiveState.Changed -= ObserveSkyway; }
            await Wait(() => !frontend.LiveWorld.Riding && !frontend.LiveUi.TravelBusy && frontend.LiveWorld.IsReady, "native Skyway finishes its unchanged authored route and restores the world motor");
            Check(frontend.LiveState.Snapshot.Taros == wallet - 141, "native Skyway applies its exact fare");
            await Frames(8); Capture(worldTexture, "skyway-arrival");
            await frontend.LiveMoveTo(632032, 187177, -5500); await Wait(() => frontend.LiveWorld.IsReady, "native world returns from the Skyway route");
            await Wait(() => frontend.LiveWorld.Replicas.Actors.Any(a => a.Entity.NpcType == 680), "portal appears in the refreshed native interest set");
            // Build a two-player party through the real social action and server acknowledgement.
            peerFrames.Clear(); await frontend.Session.InviteGroupAsync(peer.World.PlayerId);
            await Wait(() => peerFrames.Any(f => f.PacketType == ProtocolSocial.Invite), "native travel invitation reaches the peer"); await peer.AnswerGroupAsync(frontend.LiveState.Snapshot.PlayerId, true);
            await Wait(() => frontend.LiveUi.Social.Members.Count == 2, "native travel party is authoritative");
            await Open(2567);
            await Wait(() => Npc(2567).GetComponentsInChildren<Renderer>().Length > 0, "native NPC companion renders its accepted Ice King model through the source alias");
            Submit(frontend.LiveUi.Windows.View.Q<Button>("npc-group-action"));
            await Wait(() => frontend.LiveUi.Social.Npcs.Count == 1, "native NPC group action applies its counted roster");
            string removeNpc = frontend.Language == "ru" ? "УБРАТЬ" : "REMOVE";
            Check(frontend.LiveUi.Windows.View.Q<Button>("npc-group-action").text == removeNpc, "NPC interaction switches to removal after the acknowledged invitation");
            frontend.LiveUi.Windows.Close(); frontend.LiveUi.OpenSocial(); await Frames(4); Capture(uiTexture, "group-npc");
            var companion = frontend.LiveUi.Social.Npcs.Single(); Submit(frontend.LiveUi.Windows.View.Q<Button>("group-npc-kick-" + companion.Id));
            await Wait(() => frontend.LiveUi.Social.Npcs.Count == 0, "native group roster removes the selected NPC"); frontend.LiveUi.Windows.Close();
            var gate = Npc(680).Entity; await peer.SendMovementAsync(gate.X, gate.Y, gate.Z, 0, 0, 0, 0, 0, 0, true);
            await Open(680); peerFrames.Clear(); Submit(frontend.LiveUi.Windows.View.Q<Button>("npc-warp-4")); Submit(frontend.Root.Q<Button>("prompt-confirm"));
            await VerifyWarpDeparture("portal-entry-departure");
            await Wait(() => peerFrames.Any(f => f.PacketType == ProtocolTravel.WarpOk), "group warp reaches the native client's passenger");
            ProtocolTravel.TryDecode(peerFrames.Last(f => f.PacketType == ProtocolTravel.WarpOk), out var destination);
            await peer.CompleteWarpAsync(destination, true);
            await Wait(() => frontend.LiveWorld.MapNumber == 75 && frontend.LiveWorld.IsReady && frontend.LiveWorld.MovementEnabled, "native instance cell and colliders become ready after the loading handshake");
            await Wait(() => frontend.LiveWorld.Replicas.Actors.Any(a => a.Entity.Kind == WorldEntityKind.Player && a.Entity.Id == peer.World.PlayerId), "native instance renders the group passenger in the same copy");
            Check(frontend.LiveWorld.Stream.LoadedSceneTileIds.SequenceEqual(new[] { "map_02_04" }) && frontend.LiveWorld.Stream.ColliderCount > 0, "instance 75 uses its exact published scene with authored colliders");
            await Frames(12); Capture(worldTexture, "instance-75"); Capture(uiTexture, "instance-hud");
            async Task Locate(int type,int x,int y,int z)
            {
                await frontend.LiveMoveTo(x,y,z);
                await Wait(()=>frontend.LiveWorld.Replicas.Actors.Any(a=>a.Entity.NpcType==type),"race ECom appears in interest");
                await Open(type);
            }
            async Task WaitForRankingLayout()
            {
                var view = frontend.LiveUi.Windows.View;
                await Wait(() => Mathf.Approximately(view.Q("rank-left").resolvedStyle.left, 8) &&
                    Mathf.Approximately(view.Q("rank-right").resolvedStyle.left, 511),
                    "ranking panels settle at their authored positions");
            }
            await Locate(1750,129579,236387,-13902);
            Submit(frontend.LiveUi.Windows.View.Q<Button>("race-rank"));
            await WaitForRankingLayout();
            var initialRank = frontend.LiveUi.Windows.View.Q<Button>(className: "ff-rank-location--selected");
            Check(initialRank?.name == "rank-location-19", "rankings open on the active race in instance 75");
            Submit(frontend.LiveUi.Windows.View.Q<Button>("rank-next"));
            Submit(frontend.LiveUi.Windows.View.Q<Button>(className: "ff-rank-location"));
            Submit(frontend.LiveUi.Windows.View.Q<Button>("rank-period-3")); await Frames(4); Capture(uiTexture,"race-rankings");
            Submit(frontend.LiveUi.Windows.View.Q<Button>("rank-close")); await Open(1750);
            await VerifyRaceVoice(1750, "m_sactrace2/sactrace2_clickstart", async () =>
            {
                Submit(frontend.LiveUi.Windows.View.Q<Button>("race-start"));
                await Wait(() => frontend.Root.Q<Label>("race-pods") != null, "race start acknowledged on the original instance");
            }, "race starter plays a localized ClickStart take from its own voice bank");
            var pod = WorldRaceRing.Loaded.OrderBy(r => (r.WorldCenter - frontend.LiveWorld.Player.position).sqrMagnitude).First();
            await CaptureRaceSpore(pod);
            var pick = WorldCoordinates.ToServer(pod.WorldCenter - Vector3.up * .7f);
            await frontend.LiveMoveTo(pick.x,pick.y,pick.z);
            await Wait(()=>frontend.Root.Q<Label>("race-pods")?.text.Contains("001")==true,"authored ring triggers an acknowledged pickup");
            await Wait(() => pod.Renderers.All(renderer => !renderer || !renderer.enabled), "collected spore and glow disappear together");
            var timer = frontend.Root.Q(className: "ff-race-hud");
            var objective = frontend.Root.Q("hud-current-objective");
            Check(timer.worldBound.width > 0 && objective.resolvedStyle.display == DisplayStyle.Flex &&
                !timer.worldBound.Overlaps(objective.worldBound), "race timer and tracked mission occupy separate HUD areas");
            await Frames(4); Capture(uiTexture,"race-hud");
            CaptureRacePod(frontend.Root.Q<Image>("race-pod"));
            await VerifyRaceVoice(1751, "m_sactrace1/sactrace1_racefinished", async () =>
            {
                await Locate(1751, 129340, 212962, -11797);
                await Wait(() => frontend.LiveUi.Windows.View?.Q<Button>("race-accept") != null, "race finish receives score and rewards");
            }, "finish agent plays its own localized RaceFinished voice");
            await Frames(4);
            var result = frontend.LiveUi.Windows.View;
            var captions = result.Query<Label>(className: "ff-race-key").ToList();
            Check(captions.Count == 6 && captions.All(label =>
                    Mathf.Approximately(label.resolvedStyle.fontSize, captions[0].resolvedStyle.fontSize)),
                "current race and personal record use one caption size");
            Capture(uiTexture,"race-result");
            Submit(result.Q<Button>("race-accept"));
            await Open(1751);Submit(frontend.LiveUi.Windows.View.Q<Button>("race-rank"));
            await WaitForRankingLayout();
            var rankings=frontend.LiveUi.Windows.View;
            Check(rankings.Q<Button>(className: "ff-rank-location--selected")?.name == "rank-location-19",
                "finish agent reopens the completed race without manual navigation");
            await Wait(()=>rankings.Q<Label>("score-0-0-1")?.text==frontend.LiveState.Snapshot.DisplayName,"OFAPI personal ranking names the actual finisher");
            Submit(rankings.Q<Button>("rank-period-3")); await Frames(4);Capture(uiTexture,"race-personal-ranking");
            Submit(rankings.Q<Button>("rank-close"));
            await RecallPoint();
            async Task StartAnotherRace()
            {
                await Locate(1750, 129579, 236387, -13902);
                Submit(frontend.LiveUi.Windows.View.Q<Button>("race-start"));
                await Wait(() => frontend.Root.Q("race-hud") != null, "new race acknowledged after previous run");
            }
            await StartAnotherRace();
            var ui = frontend.LiveUi;
            Check(ui.Windows.Open(GameplayWindow.NanoCom), "open NanoCom during a race");
            await Wait(() => GameplayNanoComView.Action(ui.Windows.View, "inventory").enabledInHierarchy,
                "NanoCom drawer is open");
            await Frames(4);
            var cancel = GameplayNanoComView.Action(ui.Windows.View, "race-cancel");
            Check(cancel.resolvedStyle.display == DisplayStyle.Flex && cancel.enabledInHierarchy &&
                cancel.panel.Pick(cancel.worldBound.center) == cancel,
                "NanoCom offers manual cancellation during a run");
            Capture(uiTexture, "race-cancel-menu");
            Submit(cancel);
            await Frames(6);
            Capture(uiTexture, "race-cancel-prompt");
            Submit(frontend.Root.Q<Button>("prompt-cancel"));
            await Frames(2);
            Check(ui.Windows.Current == GameplayWindow.NanoCom && frontend.Root.Q("race-hud") != null,
                "declining manual cancellation keeps the menu and race");
            received.Remove(0x310000a8);
            Submit(cancel);
            Submit(frontend.Root.Q<Button>("prompt-confirm"));
            await Wait(() => received.Contains(0x310000a8) && frontend.Root.Q("race-hud") == null,
                "manual cancellation waits for the shard and removes the timer");
            Check(frontend.LiveWorld.MapNumber == 75 && !ui.Windows.IsOpen,
                "manual cancellation stays in the instance");
            await StartAnotherRace();
            var exit = Npc(1735).Entity;
            await Open(1735);
            var portal = ui.Windows.View.Q<Button>("npc-warp-152");
            Submit(portal);
            await Frames(6);
            Check(frontend.Root.Q<Label>(className: "gameplay-prompt-body").text.Contains(
                frontend.Language == "ru" ? "Прервать гонку и выйти?" : "Quit the race and leave?"),
                "instance exit warns about losing the race");
            Capture(uiTexture, "race-exit-prompt");
            Submit(frontend.Root.Q<Button>("prompt-cancel"));
            await Frames(4);
            Check(frontend.Root.Q("race-hud") != null && ui.Windows.Current == GameplayWindow.Travel && !ui.TravelBusy,
                "declining the exit preserves the race and portal");
            received.Remove(0x310000a8);
            Submit(portal);
            Submit(frontend.Root.Q<Button>("prompt-confirm"));
            await VerifyWarpDeparture("portal-exit-departure");
            await Wait(() => frontend.Root.Q("race-hud") == null, "successful portal retires the race");
            await Wait(() => frontend.LiveWorld.MapNumber == 0 && frontend.LiveWorld.IsReady && frontend.LiveWorld.MovementEnabled, "native authored exit returns to the overworld");
            Check(!received.Contains(0x310000a8), "a portal never triggers a separate manual cancellation");
            Check(frontend.LiveWorld.Replicas.SelectedRecallPointId == 0, "successful authored exit clears the native Recall registration");
            peerFrames.Clear(); await peer.SendMovementAsync(exit.X, exit.Y, exit.Z, 0, 0, 0, 0, 0, 0, true); await peer.WarpNpcAsync(exit.Id, 152);
            await Wait(() => peerFrames.Any(f => f.PacketType == ProtocolTravel.WarpOk), "passenger independently uses the authored exit");
            ProtocolTravel.TryDecode(peerFrames.Last(f => f.PacketType == ProtocolTravel.WarpOk), out destination); await peer.CompleteWarpAsync(destination, false);
            await frontend.Session.LeaveGroupAsync(); await Wait(() => frontend.LiveUi.Social.Members.Count == 0, "travel party disbands after the return");
            await frontend.LiveMoveTo(632032, 187177, -5500); await peer.SendMovementAsync(632132, 187177, -5500, 0, 0, 0, 0, 0, 0, true);
            await Wait(() => frontend.LiveWorld.IsReady && frontend.LiveWorld.Replicas.Actors.Any(a => a.Entity.NpcType == 1), "world and combat interest recover after the round trip");
        }
        void CaptureRacePod(Image icon)
        {
            var background = icon.resolvedStyle.backgroundImage;
            var art = background.texture ? background.texture : background.sprite ? background.sprite.texture : null;
            Check(art && art.width > 1 && art.height > 1, "race HUD binds the original pod artwork");
            var previous = RenderTexture.active;
            var target = RenderTexture.GetTemporary(art.width, art.height, 0);
            try { Graphics.Blit(art, target); Capture(target, "race-hud-pod"); }
            finally { RenderTexture.active = previous; RenderTexture.ReleaseTemporary(target); }
        }
    }
}
#endif
