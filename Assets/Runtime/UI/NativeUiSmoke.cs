#if UNITY_EDITOR || DEBUG
using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using FFOne.Creation;
using FFOne.Network;
using FFOne.Integration;
using FFOne.Tutorial;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.UIElements;
using CharacterInfo = FFOne.Network.CharacterInfo;

namespace FFOne.UI
{
    /// <summary>Opt-in validation of shipped UI bundles and local actions; never logs into an account.</summary>
    [DefaultExecutionOrder(1000)]
    public sealed class NativeUiSmoke : MonoBehaviour
    {
        FrontendController frontend;
        VisualElement root;
        RenderTexture target;
        PanelSettings panel;

        void LateUpdate()
        {
            // Hidden Windows swapchains can skip automatic camera rendering. Keep
            // the real preview cameras and their render textures in the capture.
            foreach (var camera in FindObjectsByType<Camera>())
            {
                if (!camera.enabled || !camera.targetTexture) continue;
                var request = new UniversalRenderPipeline.SingleCameraRequest { destination = camera.targetTexture };
                if (RenderPipeline.SupportsRenderRequest(camera, request)) RenderPipeline.SubmitRenderRequest(camera, request);
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Run()
        {
            if (!Debug.isDebugBuild) return;
            if (Environment.GetCommandLineArgs().Contains("--native-ui-smoke"))
                new GameObject("Native UI player validation").AddComponent<NativeUiSmoke>();
        }

        void Awake()
        {
            // Hidden Windows players may not present their swapchain. Render the actual
            // runtime panel offscreen so validation does not depend on window visibility.
            frontend = FindAnyObjectByType<FrontendController>();
            if (!frontend) return;
            target = new RenderTexture(UiSmokeLaunch.Dimension("-screen-width", Screen.width),
                UiSmokeLaunch.Dimension("-screen-height", Screen.height), 0, RenderTextureFormat.ARGB32);
            target.Create();
            panel = frontend.CreateCapturePanel(target, transparent: false);
        }

        IEnumerator Start()
        {
            float deadline = Time.realtimeSinceStartup + 30;
            while (Time.realtimeSinceStartup < deadline)
            {
                frontend = FindAnyObjectByType<FrontendController>();
                if (frontend && frontend.Root?.Q<Button>("create-character") != null) break;
                yield return null;
            }
            if (!Step(() => {
                if (!frontend || frontend.Root == null) throw new InvalidOperationException("Frontend did not initialize.");
                root = frontend.Root;
                FFView.Require<Button>(root, "login-submit");
                Debug.Log("NATIVE UI PLAYER SMOKE STARTED");
                UiSmokeLaunch.VerifyLocale(frontend, target);
            })) yield break;
            yield return new WaitForEndOfFrame();
            if (!Step(() => {
                if (root.focusController.focusedElement == FFView.Require<Button>(root, "login-submit"))
                    throw new InvalidOperationException("Login must not start with its action highlighted.");
                Capture("login");
            })) yield break;
            if (UiSmokeLaunch.Locale != null)
            {
                if (!Step(() => {
                    AssertAutoLogin("VisualExisting");
                    FrontendAvatarSmokeEvidence.PointerClick(FFView.Require<Button>(root, "saved-account-VisualSecond"));
                })) yield break;
                yield return null; yield return new WaitForEndOfFrame();
                if (!Step(() => {
                    AssertAutoLogin("VisualSecond");
                    Capture("login-selected-account");
                    AssertHit("edit-account-VisualExisting");
                    Submit(FFView.Require<Button>(root, "edit-account-VisualExisting"));
                })) yield break;
                yield return null; yield return new WaitForEndOfFrame();
                if (!Step(() => {
                    Capture("login-edit-account");
                    AssertHit("show-password");
                    AssertHit("remember-account");
                    AssertPassword("", true);
                    FFView.RequireClass<TextField>(root, "ff-login-password").value = "DemoPass42";
                })) yield break;
                yield return null; yield return new WaitForEndOfFrame();
                if (!Step(() => {
                    Capture("login-password-masked");
                    FrontendAvatarSmokeEvidence.PointerClick(FFView.Require<Button>(root, "show-password"));
                })) yield break;
                yield return null; yield return new WaitForEndOfFrame();
                if (!Step(() => {
                    AssertPassword("DemoPass42", false);
                    Capture("login-password-visible");
                    Submit(FFView.Require<Button>(root, "show-password"));
                })) yield break;
                yield return null; yield return new WaitForEndOfFrame();
                if (!Step(() => {
                    AssertPassword("DemoPass42", true);
                    Capture("login-password-hidden");
                    AssertHit("back-to-accounts");
                    Submit(FFView.Require<Button>(root, "back-to-accounts"));
                })) yield break;
                yield return null; yield return new WaitForEndOfFrame();
                if (!Step(() => {
                    AssertAutoLogin("VisualSecond");
                    Capture("login-back-to-accounts");
                    Submit(FFView.Require<Button>(root, "add-server-page"));
                })) yield break;
                yield return null; yield return new WaitForEndOfFrame();
                if (!Step(() => {
                    Capture("login-add-server"); AssertHit("add-server");
                    Submit(FFView.Require<Button>(root, "add-server"));
                })) yield break;
                yield return null; yield return new WaitForEndOfFrame();
                if (!Step(() => {
                    Capture("login-invalid-server"); Submit(FFView.Require<Button>(root, "add-server-page"));
                    Submit(FFView.Require<Button>(root, "registration-help"));
                })) yield break;
                yield return null; yield return new WaitForEndOfFrame();
                if (!Step(() => {
                    Capture("registration"); AssertHit("close-registration");
                    Submit(FFView.Require<Button>(root, "close-registration"));
                    frontend.OpenSettings();
                })) yield break;
                foreach (string page in new[] { "graphics", "audio", "game-ui", "gameplay", "social", "controls" })
                {
                    yield return null; yield return new WaitForEndOfFrame();
                    if (!Step(() => {
                        string tab = "tab-" + page;
                        AssertHit(tab);
                        Submit(FFView.Require<Button>(root, tab));
                    })) yield break;
                    yield return null; yield return new WaitForEndOfFrame();
                    if (!Step(() => {
                        if (FFView.Require<VisualElement>(root, "page-" + page).resolvedStyle.display != DisplayStyle.Flex)
                            throw new InvalidOperationException("Settings page did not open: " + page);
                        if (FFView.Require<Button>(root, "tab-admin").resolvedStyle.display != DisplayStyle.None)
                            throw new InvalidOperationException("Admin settings are visible before login.");
                        Capture("settings-" + page);
                    })) yield break;
                    if (page == "game-ui")
                    {
                        if (!Step(() =>
                        {
                            var slider = FFView.RequireClass<Slider>(root, "option-scale-factor");
                            if (!slider.Contains(root.panel.Pick(slider.worldBound.center)))
                                throw new InvalidOperationException("UI scale slider is occluded.");
                            slider.value = .375f;
                            AssertHit("display.nanocom_clock-off");
                            Submit(FFView.Require<Button>(root, "display.nanocom_clock-off"));
                            AssertHit("display.chat_timestamp-on");
                            Submit(FFView.Require<Button>(root, "display.chat_timestamp-on"));
                        })) yield break;
                        yield return null; yield return new WaitForEndOfFrame();
                        if (!Step(() =>
                        {
                            if (FFView.RequireClass<Slider>(root, "option-scale-factor").value != .375f ||
                                !FFView.Require<Button>(root, "display.nanocom_clock-off").ClassListContains("selected") ||
                                !FFView.Require<Button>(root, "display.chat_timestamp-on").ClassListContains("selected"))
                                throw new InvalidOperationException("Game UI preferences lost their draft values.");
                            Capture("settings-clock-timestamp-scale");
                        })) yield break;
                        // Apply writes to disk. Only exercise it with a separate test profile.
                        bool apply = DevelopmentConnection.Enabled && UiSmokeLaunch.Locale != null;
                        if (apply)
                        {
                            if (!Step(() => {
                                AssertHit("settings-apply");
                                Submit(FFView.Require<Button>(root, "settings-apply"));
                            })) yield break;
                            yield return null; yield return new WaitForEndOfFrame();
                            if (!Step(() => {
                                var window = FFView.RequireClass<VisualElement>(root, "option-window");
                                float expected = Mathf.Min(Mathf.Lerp(1, root.layout.height / 681, .375f),
                                    root.layout.width / 1020, root.layout.height / 638);
                                if (RetrobutionLayout.ScaleFactor != .375f || Mathf.Abs(window.resolvedStyle.scale.value.x - expected) > .001f)
                                    throw new InvalidOperationException("The applied UI scale did not reach the open settings window.");
                                Capture("settings-scale-applied");
                            })) yield break;
                        }
                        if (!Step(() =>
                        {
                            AssertHit("default-display");
                            Submit(FFView.Require<Button>(root, "default-display"));
                            if (apply) Submit(FFView.Require<Button>(root, "settings-apply"));
                        })) yield break;
                        yield return null; yield return new WaitForEndOfFrame();
                        if (!Step(() =>
                        {
                            if ((apply && RetrobutionLayout.ScaleFactor != 1) ||
                                FFView.RequireClass<Slider>(root, "option-scale-factor").value != 1 ||
                                !FFView.Require<Button>(root, "display.nanocom_clock-on").ClassListContains("selected") ||
                                !FFView.Require<Button>(root, "display.chat_timestamp-off").ClassListContains("selected"))
                                throw new InvalidOperationException("Display reset did not restore the NanoCom defaults.");
                            Capture("settings-display-reset");
                        })) yield break;
                    }
                    if (page == "gameplay")
                    {
                        foreach (var (action, selected, capture) in new[]
                        {
                            ("display.face_movement-off", "off", "settings-gameplay-off"),
                            ("display.face_movement-on", "on", "settings-gameplay-on"),
                            ("display.face_movement-off", "off", "settings-gameplay-before-reset"),
                            ("default-gameplay", "on", "settings-gameplay-reset")
                        })
                        {
                            if (!Step(() => {
                                AssertHit(action);
                                Submit(FFView.Require<Button>(root, action));
                            })) yield break;
                            yield return null; yield return new WaitForEndOfFrame();
                            if (!Step(() => {
                                if (!FFView.Require<Button>(root, "display.face_movement-" + selected).ClassListContains("selected"))
                                    throw new InvalidOperationException("Unexpected facing preference after " + action);
                                Capture(capture);
                            })) yield break;
                        }
                    }
                    if (page == "social")
                    {
                        if (!Step(() =>
                        {
                            var general = FFView.RequireClass<Button>(root, "option-role-palette-general");
                            var picked = root.panel.Pick(general.worldBound.center);
                            if (picked != general && !general.Contains(picked))
                                throw new InvalidOperationException("The general chat color button is occluded.");
                            Submit(general);
                        })) yield break;
                        yield return null; yield return new WaitForEndOfFrame();
                        if (!Step(() =>
                        {
                            Capture("settings-chat-palette");
                            var palette = FFView.RequireClass<VisualElement>(root, "ff-palette-open");
                            var cyan = palette.Query<Button>(className: "option-swatch").ToList()[12];
                            var picked = root.panel.Pick(cyan.worldBound.center);
                            if (picked != cyan && !cyan.Contains(picked))
                                throw new InvalidOperationException("The general chat palette is occluded.");
                            Submit(cyan);
                        })) yield break;
                        yield return null; yield return new WaitForEndOfFrame();
                        if (!Step(() =>
                        {
                            var general = FFView.RequireClass<Button>(root, "option-role-palette-general");
                            if (FFView.RequireClass<VisualElement>(general, "ff-color-sample").style.backgroundColor.value != GameplayChatPresentation.PaletteColor(12))
                                throw new InvalidOperationException("The general chat palette ignored selection.");
                            Capture("settings-chat-color");
                            AssertHit("default-colors");
                            Submit(FFView.Require<Button>(root, "default-colors"));
                        })) yield break;
                        yield return null; yield return new WaitForEndOfFrame();
                        if (!Step(() =>
                        {
                            var general = FFView.RequireClass<Button>(root, "option-role-palette-general");
                            if (FFView.RequireClass<VisualElement>(general, "ff-color-sample").style.backgroundColor.value != GameplayChatPresentation.PaletteColor(1))
                                throw new InvalidOperationException("Chat color reset did not restore the default.");
                            Capture("settings-chat-color-reset");
                        })) yield break;
                    }
                    string dropdown = page switch
                    {
                        "graphics" => "resolution",
                        "audio" => "voice-locale",
                        "game-ui" => "text-locale",
                        _ => null
                    };
                    if (dropdown == null) continue;
                    if (!Step(() => {
                        AssertHit(dropdown);
                        Submit(FFView.Require<Button>(root, dropdown));
                    })) yield break;
                    yield return null; yield return new WaitForEndOfFrame();
                    if (!Step(() => {
                        Capture("settings-" + dropdown);
                        var options = root.Query<Button>(className: "option-choice").ToList();
                        // Voice and text can have different current languages. Preserve each selection.
                        var current = FFView.Require<Button>(root, dropdown).text;
                        var option = dropdown == "resolution" ? options[0] : options.Single(choice => choice.text == current);
                        var pick = root.panel.Pick(option.worldBound.center);
                        if (pick != option && !option.Contains(pick))
                            throw new InvalidOperationException("Settings dropdown is covered: " + dropdown);
                        Submit(option);
                    })) yield break;
                }
                if (!Step(() => Submit(FFView.Require<Button>(root, "settings-close")))) yield break;
            }
            Task loading = null;
            if (!Step(() => loading = frontend.ShowLoadingAsync(FrontendLoadingStage.CharacterSelection))) yield break;
            deadline = Time.realtimeSinceStartup + 180;
            while (!loading.IsCompleted && Time.realtimeSinceStartup < deadline) yield return null;
            if (!Step(() => FinishTask(loading, "loaded loading artwork"))) yield break;
            yield return null; yield return new WaitForEndOfFrame();
            if (!Step(() => {
                AssertLoadingPresentation(true); Capture("loading-resources");
                frontend.SetLoadingResourceProgressVisible(false);
            })) yield break;
            yield return null; yield return new WaitForEndOfFrame();
            if (!Step(() => { AssertLoadingPresentation(false); Capture("loading-scene"); frontend.HideLoading(); })) yield break;
            Task selection = null;
            if (!Step(() => selection = frontend.ShowSelectionAsync())) yield break;
            deadline = Time.realtimeSinceStartup + 180;
            while (!selection.IsCompleted && Time.realtimeSinceStartup < deadline) yield return null;
            if (!Step(() => { FinishTask(selection, "empty character selection"); RequireSelectionReady(); })) yield break;
            yield return null; yield return new WaitForEndOfFrame();
            if (!Step(() => {
                var create = FFView.Require<Button>(root, "create-character");
                if (root.panel.Pick(create.worldBound.center) != create) throw new InvalidOperationException("Create button is covered or outside its visual bounds.");
                if (root.Q<Button>("enter-world").resolvedStyle.display != DisplayStyle.None)
                    throw new InvalidOperationException("An empty roster must not show Enter Game.");
                Capture("selection"); Submit(create);
            })) yield break;
            deadline = Time.realtimeSinceStartup + 120;
            while (root.Q<Button>("name-continue")?.enabledInHierarchy != true && Time.realtimeSinceStartup < deadline)
            {
                var cutscene = FindAnyObjectByType<DexterShipCutscene>();
                if (cutscene && cutscene.IsPlaying) cutscene.Skip();
                yield return null;
            }
            yield return null; yield return new WaitForEndOfFrame();
            Label[] wheelRows = null;
            string originalName = null, nextName = null;
            if (!Step(() => {
                var creator = FFView.Require<VisualElement>(root, "character-creation");
                FFView.Require<Button>(creator, "name-continue");
                var wheel = FFView.Require<VisualElement>(creator, "name-wheel-0");
                if (creator.Q<Button>("generated-name") != null) throw new InvalidOperationException("Selected name tab is still interactive.");
                Capture("generated-name");
                wheelRows = wheel.Query<Label>(className: "creation-label").ToList().ToArray();
                originalName = wheelRows[3].text;
                nextName = wheelRows[4].text;
                FrontendAvatarSmokeEvidence.PointerClick(FFView.RequireClass<Button>(wheel, "creation-wheel-down"));
            })) yield break;
            yield return new WaitForSecondsRealtime(.1f); yield return new WaitForEndOfFrame();
            if (!Step(() => Capture("name-wheel-moving"))) yield break;
            yield return new WaitForSecondsRealtime(.15f); yield return new WaitForEndOfFrame();
            if (!Step(() => {
                if (wheelRows[3].text != nextName || Mathf.Abs(wheelRows[3].resolvedStyle.translate.y) > .01f)
                    throw new InvalidOperationException("A name wheel click did not settle on the next row.");
                Capture("name-wheel-next");
                Submit(FFView.RequireClass<Button>(root, "creation-wheel-up"));
            })) yield break;
            yield return new WaitForSecondsRealtime(.25f); yield return new WaitForEndOfFrame();
            if (!Step(() => {
                if (wheelRows[3].text != originalName) throw new InvalidOperationException("Name wheel navigation did not restore the selection.");
                Capture("name-wheel-previous");
                var creator = FFView.Require<VisualElement>(root, "character-creation");
                FrontendAvatarSmokeEvidence.PointerClick(FFView.RequireClass<Button>(creator, "creator-bind-custom-name"));
            })) yield break;
            yield return null; yield return new WaitForEndOfFrame();
            if (!Step(() => {
                var creator = FFView.Require<VisualElement>(root, "character-creation");
                var field = FFView.Require<TextField>(creator, "custom-character-name");
                field.value = "Test Hero";
                if (creator.Q<Button>("custom-name") != null) throw new InvalidOperationException("Selected custom tab is still interactive.");
                Capture("custom-name"); Submit(FFView.Require<Button>(creator, "creation-exit"));
                if (root.Q("character-creation") != null) throw new InvalidOperationException("Creation Exit did not close the view.");
            })) yield break;
            deadline = Time.realtimeSinceStartup + 120;
            while (!frontend.SelectionReady && Time.realtimeSinceStartup < deadline) yield return null;
            if (!Step(() => { RequireSelectionReady(); SetPreviewRoster(); selection = frontend.ShowSelectionAsync(); })) yield break;
            deadline = Time.realtimeSinceStartup + 180;
            while (!selection.IsCompleted && Time.realtimeSinceStartup < deadline) yield return null;
            if (!Step(() => { FinishTask(selection, "occupied character selection"); RequireSelectionReady(); })) yield break;
            for (int frame = 0; frame < 3; frame++) yield return null;
            yield return new WaitForEndOfFrame();
            if (!Step(() => {
                // Both preview characters are in the same district. Highlighting must preserve the separator.
                var locations = root.Query<Label>(className: "selection-slot-location").ToList();
                if (!locations[0].text.Contains(" - ") || locations[0].text != locations[1].text)
                    throw new InvalidOperationException("Selected and unselected slots must show the same district - region label.");
                Capture("selection-occupied");
                FrontendAvatarSmokeEvidence.AssertSelection(frontend, OutputDirectory(), "selection-occupied", "NATIVE UI");
            })) yield break;
            var controls = FrontendAvatarSmokeEvidence.VerifyPreviewControls(frontend, true, Capture);
            while (!controls.IsCompleted) yield return null;
            if (!Step(() => {
                FinishTask(controls, "preview controls");
                Submit(FFView.Require<Button>(root, "delete-character"));
            })) yield break;
            yield return null; yield return new WaitForEndOfFrame();
            if (!Step(() => {
                var field = FFView.Require<TextField>(root, "delete-first-name");
                field.value = "Wrong";
                if (root.Q<Button>("confirm-delete").enabledSelf) throw new InvalidOperationException("Delete accepted a different name.");
                field.value = frontend.SelectedCharacter.FirstName;
                if (!root.Q<Button>("confirm-delete").enabledSelf) throw new InvalidOperationException("Delete rejected the matching first name.");
            })) yield break;
            yield return null; yield return new WaitForEndOfFrame();
            if (!Step(() => {
                Capture("delete-character");
                AssertHit("cancel-delete"); AssertHit("confirm-delete");
                Submit(FFView.Require<Button>(root, "cancel-delete"));
                RequireSelectionReady();
                frontend.SelectedCharacter.Style.AppearanceComplete = false;
                Submit(FFView.Require<Button>(root, "enter-world"));
            })) yield break;
            deadline = Time.realtimeSinceStartup + 120;
            while ((!frontend.GetComponent<PreviewStage>().DraftReady || root.Q<Button>("save-character")?.enabledInHierarchy != true) && Time.realtimeSinceStartup < deadline) yield return null;
            yield return new WaitForEndOfFrame();
            if (!Step(() => {
                Capture("appearance");
                Submit(FFView.RequireClass<Button>(root, "ff-picker-hair"));
            })) yield break;
            yield return null; yield return new WaitForEndOfFrame();
            if (!Step(() =>
            {
                var palette = FFView.RequireClass<VisualElement>(root, "ff-palette-open");
                var input = FFView.RequireClass<TextField>(palette, "ff-rgb-hex");
                input.value = "#47BF2D";
                Capture("appearance-palette");
                Submit(FFView.RequireClass<Button>(palette, "ff-rgb-apply"));
            })) yield break;
            deadline = Time.realtimeSinceStartup + 120;
            yield return null;
            while (!frontend.GetComponent<PreviewStage>().DraftReady && Time.realtimeSinceStartup < deadline) yield return null;
            yield return new WaitForEndOfFrame();
            if (!Step(() =>
            {
                var picker = FFView.RequireClass<Button>(root, "ff-picker-hair");
                var sample = FFView.RequireClass<VisualElement>(picker, "ff-color-sample");
                if (ColorUtility.ToHtmlStringRGB(sample.style.backgroundColor.value) != "47BF2D")
                    throw new InvalidOperationException("Creation did not retain the chosen hair color.");
                Capture("appearance-color");
                foreach (string name in new[] { "save-character", "appearance-exit", "gender-boy", "gender-girl", "height-next", "hair-next" }) AssertHit(name);
                var arrow = FFView.RequireClass<Button>(root, "creator-bind-shoes-previous");
                Vector2 center = arrow.worldBound.center;
                arrow.Focus();
                FrontendAvatarSmokeEvidence.PointerClick(arrow);
                if (arrow.panel != null) throw new InvalidOperationException("The shoe selector did not rebuild the appearance panel.");
                Vector2 away = root.worldBound.min + Vector2.one;
                using var move = PointerMoveEvent.GetPooled(new Event { type = EventType.MouseMove, mousePosition = away, delta = away - center });
                root.SendEvent(move);
            })) yield break;
            deadline = Time.realtimeSinceStartup + 120;
            yield return null;
            var previewStage = frontend.GetComponent<PreviewStage>();
            while (!previewStage.DraftReady && Time.realtimeSinceStartup < deadline) yield return null;
            yield return null; yield return new WaitForEndOfFrame();
            if (!Step(() => {
                if (!previewStage.DraftReady) throw new TimeoutException("The shoe preview did not finish loading.");
                var creator = FFView.RequireClass<VisualElement>(root, "creator-bind-character-creation");
                if (root.focusController.focusedElement != creator)
                    throw new InvalidOperationException("A pointer click must keep the creator's keyboard shortcuts active.");
                var background = FFView.RequireClass<Button>(creator, "creator-bind-shoes-previous").resolvedStyle.backgroundImage;
                var art = background.sprite ? background.sprite.texture : background.texture;
                if (!art || !art.name.Equals("CCClothesLeftBottomButtonNormal", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The shoe selector kept a highlight after pointer leave.");
                Capture("appearance-shoes-previous");
            })) yield break;
            controls = FrontendAvatarSmokeEvidence.VerifyPreviewControls(frontend, false, Capture);
            while (!controls.IsCompleted) yield return null;
            if (!Step(() => {
                FinishTask(controls, "preview controls");
                Submit(FFView.Require<Button>(root, "gender-girl"));
            })) yield break;
            deadline = Time.realtimeSinceStartup + 120;
            while ((!frontend.GetComponent<PreviewStage>().DraftReady || frontend.GetComponent<PreviewStage>().DraftGender != 2) && Time.realtimeSinceStartup < deadline) yield return null;
            yield return new WaitForEndOfFrame();
            if (!Step(() => {
                Capture("appearance-girl");
                Submit(FFView.Require<Button>(root, "appearance-exit"));
                // This offline fixture has no logged-in session. Restore selection
                // explicitly, as the real authenticated close path does automatically.
                selection = frontend.ShowSelectionAsync();
            })) yield break;
            deadline = Time.realtimeSinceStartup + 120;
            while (!selection.IsCompleted && Time.realtimeSinceStartup < deadline) yield return null;
            if (!Step(() => {
                FinishTask(selection, "selection after offline appearance");
                RequireSelectionReady();
                Capture("selection-after-appearance");
                FrontendAvatarSmokeEvidence.AssertSelection(frontend, OutputDirectory(), "selection-after-appearance", "NATIVE UI");
                typeof(FusionClient).GetField("characters", BindingFlags.Instance | BindingFlags.NonPublic)
                    .SetValue(frontend.Session, Array.Empty<CharacterInfo>());
                frontend.SendMessage("ToggleWorldMenu", SendMessageOptions.RequireReceiver);
            })) yield break;
            yield return null; yield return new WaitForEndOfFrame();
            if (!Step(() => {
                var menu = FFView.Require<VisualElement>(root, "quit-root");
                var cancel = FFView.Require<Button>(menu, "cancel");
                if (root.panel.Pick(cancel.worldBound.center) != cancel) throw new InvalidOperationException("Quit menu hit target does not match its geometry.");
                var background = cancel.Q(className:"retro-background").resolvedStyle.backgroundImage;
                if (background.texture == null && background.sprite == null) throw new InvalidOperationException("Missing source skin texture in player bundle.");
                Capture("quit"); Submit(cancel);
                if (root.Q("quit-root") != null) throw new InvalidOperationException("Quit menu Cancel did not close the view.");
                Debug.Log($"NATIVE UI PLAYER SMOKE PASSED at {target.width}x{target.height}: login, empty/occupied selection, delete confirmation, generated/custom name, male/female appearance, quit menu, bounds and hit targets. Offline preview roster only; no login, deletion or character-save requests performed.");
            })) yield break;
            Application.Quit(0);
        }

        void SetPreviewRoster()
        {
            var catalog = new CreationCatalog();
            CharacterInfo Sample(int slot, int gender, string first, string last)
            {
                int First(string category) => (int)catalog.Choices(category, gender)[0]["value"];
                var info = CreationCatalog.Preview(new CharacterCreation {
                    Slot = slot, FirstName = first, LastName = last,
                    Style = new CharacterStyle { Gender = gender, Height = 2, Body = 1, FaceStyle = First("face"), HairStyle = First("hair"), AppearanceComplete = true },
                    UpperBodyId = First("shirt"), LowerBodyId = First("pants"), FootId = First("shoes")
                });
                info.Uid = slot; info.Level = 4 - slot; info.X = 614400; info.Y = 153600;
                return info;
            }
            typeof(FusionClient).GetField("characters", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(frontend.Session, new[] { Sample(1, 1, "Amfibi", "Omnik"), Sample(2, 2, "Clancy", "Galactichammer") });
        }

        void AssertAutoLogin(string username)
        {
            var caption = FFView.RequireClass<Label>(root, "ff-auto-login");
            var selected = root.Query<Button>(className: "ff-profile-button--selected").ToList();
            if (caption.resolvedStyle.display == DisplayStyle.None || !caption.text.Contains(username) ||
                selected.Count != 1 || selected[0].text != username ||
                FFView.RequireClass<Button>(root, "ff-show-password").resolvedStyle.display != DisplayStyle.None)
                throw new InvalidOperationException("The selected saved account must match the auto-login caption.");
        }

        void AssertPassword(string expected, bool masked)
        {
            var field = FFView.RequireClass<TextField>(root, "ff-login-password");
            var toggle = FFView.RequireClass<Button>(root, "ff-show-password");
            if (field.value != expected || field.isPasswordField != masked ||
                toggle.ClassListContains("ff-login-option--checked") == masked ||
                FFView.RequireClass<Label>(root, "ff-auto-login").resolvedStyle.display != DisplayStyle.None)
                throw new InvalidOperationException("Incorrect password visibility or input value in the login form.");
        }

        void AssertHit(string name)
        {
            var button = FFView.Require<Button>(root, name);
            var bounds = button.worldBound;
            if (bounds.xMin < 0 || bounds.yMin < 0 || bounds.xMax > target.width + 1 || bounds.yMax > target.height + 1)
                throw new InvalidOperationException("Control is outside the viewport: " + name + " " + bounds);
            var picked = root.panel.Pick(bounds.center);
            if (picked != button && !button.Contains(picked)) throw new InvalidOperationException("Control is covered: " + name);
            var label = button.Q<Label>(name + "-label");
            if (label != null && label.MeasureTextSize(label.text, 0, VisualElement.MeasureMode.Undefined,
                0, VisualElement.MeasureMode.Undefined).x > label.contentRect.width + 1)
                throw new InvalidOperationException("Control caption is clipped: " + name);
        }

        static bool Step(Action action)
        {
            try { action(); return true; }
            catch (Exception error) { Debug.LogException(error); Application.Quit(1); return false; }
        }

        void RequireSelectionReady()
        {
            if (!frontend.SelectionReady || !frontend.GetComponent<PreviewStage>().SelectionReady)
                throw new InvalidOperationException("Character selection is not ready; rendered avatar frames are required before continuing.");
        }

        static void FinishTask(Task operation, string name)
        {
            if (operation == null || !operation.IsCompleted) throw new TimeoutException("Native UI validation timed out: " + name);
            operation.GetAwaiter().GetResult();
        }

        void AssertLoadingPresentation(bool resources)
        {
            var loading = FFView.Require<VisualElement>(root, "world-loading");
            var background = FFView.Require<Image>(loading, "loading-background");
            var window = FFView.Require<VisualElement>(loading, "loading-window");
            if (loading.resolvedStyle.display != DisplayStyle.Flex || !background.image)
                throw new InvalidOperationException("The loaded loading background is missing.");
            var phase = resources ? FrontendLoadingPhase.Resources : FrontendLoadingPhase.Scene;
            if (frontend.LoadingPhase != phase || window.resolvedStyle.display != DisplayStyle.Flex ||
                FFView.Require<VisualElement>(window, "loading-overall-fill").resolvedStyle.width <= 0)
                throw new InvalidOperationException("Loading resource dialog visibility does not match its phase.");
            if (!window.resolvedStyle.backgroundImage.texture && !window.resolvedStyle.backgroundImage.sprite)
                throw new InvalidOperationException("The loading resource dialog has no source artwork.");
        }

        static string OutputDirectory() => UiSmokeLaunch.OutputDirectory("UiValidation");

        static void Submit(Button button)
        {
            if (!button.enabledInHierarchy) throw new InvalidOperationException("Disabled action: " + button.name);
            button.Focus();
            using var evt = NavigationSubmitEvent.GetPooled(); evt.target = button; button.SendEvent(evt);
        }

        void Capture(string name)
        {
            if (!target) throw new InvalidOperationException("UI render target was not initialized.");
            var image = new Texture2D(target.width, target.height, TextureFormat.RGBA32, false);
            var previous = RenderTexture.active;
            try
            {
                RenderTexture.active = target;
                image.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0); image.Apply();
                if (image.GetPixels32().Where((_, i) => i % 64 == 0).Select(c => (c.r,c.g,c.b,c.a)).Distinct().Count() < 20)
                    throw new InvalidOperationException("The UI panel capture is empty: " + name);
                string directory = OutputDirectory();
                Directory.CreateDirectory(directory);
                File.WriteAllBytes(Path.Combine(directory, name + ".png"), image.EncodeToPNG());
                Debug.Log("NATIVE UI CAPTURE: " + name);
            }
            finally { RenderTexture.active = previous; Destroy(image); }
        }

        void OnDestroy()
        {
            if (panel) Destroy(panel);
            if (target) { target.Release(); Destroy(target); }
        }
    }

    static class UiSmokeLaunch
    {
        static readonly string[] Args = Environment.GetCommandLineArgs();
        static string Argument(string name)
        {
            int index = Array.IndexOf(Args, name);
            return index >= 0 && index + 1 < Args.Length ? Args[index + 1] : null;
        }

        internal static string Locale => (Args.Contains("--native-ui-smoke") || Args.Contains("--gameplay-ui-smoke") ||
            Args.Contains("--live-gameplay-smoke") || Args.Contains("--live-mentor-smoke") ||
            Args.Contains("--frontend-recovery-smoke")) ? Argument("--ui-locale") : null;
        internal static int Dimension(string name, int fallback) =>
            int.TryParse(Argument(name), out int value) && value > 0 ? value : fallback;
        internal static string OutputDirectory(string fallback) =>
            Path.GetFullPath(Argument("--ui-output-dir") ?? Path.Combine(Path.GetDirectoryName(Application.dataPath), fallback));

        internal static void VerifyLocale(FrontendController frontend, RenderTexture target)
        {
            if (Locale != null && (Locale != "en" && Locale != "ru" || frontend.Language != Locale))
                throw new InvalidOperationException($"Requested UI locale {Locale} resolved to {frontend.Language}.");
            Debug.Log($"UI MATRIX LOCALE: {frontend.Language} at {target.width}x{target.height}");
        }
    }

    /// <summary>Development validation shared by the offline and local-account frontend flows.</summary>
    static class FrontendAvatarSmokeEvidence
    {
        internal static void PointerClick(Button button)
        {
            Vector2 center = button.worldBound.center;
            if (!button.enabledInHierarchy || button.panel.Pick(center) != button)
                throw new InvalidOperationException("Inactive or covered pointer target: " + button.name);
            using (var down = PointerDownEvent.GetPooled(new Event { type = EventType.MouseDown, button = 0, mousePosition = center }))
            { down.target = button; button.SendEvent(down); }
            using (var up = PointerUpEvent.GetPooled(new Event { type = EventType.MouseUp, button = 0, mousePosition = center }))
            { up.target = button; button.SendEvent(up); }
        }

        public static async Task VerifyPreviewControls(FrontendController frontend, bool selection, Action<string> capture)
        {
            static void Require(bool value, string failure)
            {
                if (!value) throw new InvalidOperationException(failure);
            }
            var preview = frontend.GetComponent<PreviewStage>();
            var camera = preview.DraftCamera;
            var position = camera.transform.position;
            var avatar = camera.transform.parent.GetComponentInChildren<FFOne.Content.NativeAvatarPreview>();
            Require(avatar && avatar.IsReady, "Avatar was missing before checking camera controls.");
            string prefix = selection ? "selection-" : "appearance-";
            string motion = "";
            async Task Tap(string role, bool pointer)
            {
                // Both views stay attached while creating a character. Exercise the visible controls.
                var button = FFView.RequireClass<Button>(frontend.Root, (selection ? "roster-" : "creator-bind-") + role);
                Require(button.panel.Pick(button.worldBound.center) == button, "Preview button is covered: " + role);
                float startYaw = avatar.transform.localEulerAngles.y;
                Vector3 startPosition = camera.transform.position;
                button.Focus();
                if (pointer) PointerClick(button);
                else
                {
                    using var evt = NavigationSubmitEvent.GetPooled();
                    evt.target = button;
                    button.SendEvent(evt);
                }
                Require(Mathf.Abs(Mathf.DeltaAngle(startYaw, avatar.transform.localEulerAngles.y)) < .01f &&
                    Vector3.Distance(startPosition, camera.transform.position) < .0001f, "Preview jumped on press: " + role);
                // Encoding the previous screenshots can take longer than a tap. Wait for actual
                // animation steps, so a single slow frame cannot consume the entire interval.
                int frames = 0;
                float firstTurn = 0, elapsed = 0;
                while (elapsed < .2f)
                {
                    await Task.Yield();
                    frames++;
                    elapsed += Mathf.Min(Time.unscaledDeltaTime, 1f / 30);
                    if (firstTurn == 0) firstTurn = Mathf.DeltaAngle(startYaw, avatar.transform.localEulerAngles.y);
                }
                float turn = Mathf.DeltaAngle(startYaw, avatar.transform.localEulerAngles.y);
                Require((button.focusController.focusedElement == button) == !pointer,
                    "Only navigation should retain focus on " + role);
                motion = $"{prefix}{role}: frames={frames}, firstTurn={firstTurn:F4}, turn={turn:F4}, cameraDelta={camera.transform.position - startPosition:F5}";
                Debug.Log("PREVIEW MOTION " + motion);
                capture(prefix + role);
            }
            float yaw = avatar.transform.localEulerAngles.y;
            await Tap("rotate-left", true);
            Require(Mathf.Abs(Mathf.DeltaAngle(yaw, avatar.transform.localEulerAngles.y) - 10) < .01f,
                "Rotate Left did not complete a ten-degree tap. " + motion);
            await Tap("rotate-right", false);
            Require(Mathf.Abs(Mathf.DeltaAngle(yaw, avatar.transform.localEulerAngles.y)) < .01f,
                "Rotate Right did not return the model. " + motion);
            if (selection)
            {
                var group = FFView.RequireClass<VisualElement>(frontend.Root, "roster-avatar-group");
                Require(group.Q<Button>(className: "roster-zoom-in") == null && group.Q<Button>(className: "roster-zoom-out") == null,
                    "Character selection should expose rotation only.");
                preview.Zoom(-2);
                for (int frame = 0; frame < 3; frame++) await Task.Yield();
                Require(Vector3.Distance(position, camera.transform.position) < .0001f,
                    "Character selection lost its full-body framing.");
                return;
            }
            await Tap("zoom-in", true);
            Require(Vector3.Distance(position, camera.transform.position) > .001f && camera.transform.position.y > position.y,
                "Zoom In did not move the preview camera toward the head. " + motion);
            await Tap("zoom-out", false);
            Require(Vector3.Distance(position, camera.transform.position) < .0001f, "Zoom Out did not return the preview camera. " + motion);
            preview.Zoom(-2);
            for (int frame = 0; frame < 3; frame++) await Task.Yield();
            var head = avatar.GetComponentsInChildren<Transform>().First(t => t.name == "Bip01 Head");
            var face = camera.WorldToViewportPoint(head.position + Vector3.up * .12f);
            Require(face.z > 0 && Mathf.Abs(face.x - .5f) < .05f && Mathf.Abs(face.y - .5f) < .05f,
                "Maximum zoom did not center the face.");
            capture(prefix + "zoom-face");
            preview.Zoom(2);
            for (int frame = 0; frame < 3; frame++) await Task.Yield();
        }

        public static void AssertSelection(FrontendController frontend, string directory, string name, string logPrefix)
        {
            if (!frontend.SelectionReady || frontend.SelectedCharacter == null)
                throw new InvalidOperationException("An occupied, rendered roster is required for avatar pixel validation.");
            Directory.CreateDirectory(directory);
            AssertAvatar(frontend.PreviewImage, frontend.GetComponent<PreviewStage>(), directory, name + "-main-avatar", logPrefix);
            foreach (var character in frontend.Session.Characters)
            {
                int index = character.Slot - 1;
                if (index < 0 || index >= frontend.SlotPreviewImages.Length)
                    throw new InvalidOperationException("Occupied roster character has no preview slot: " + character.Slot);
                AssertAvatar(frontend.SlotPreviewImages[index], frontend.GetComponent<PreviewStage>(), directory,
                    name + "-slot-" + character.Slot + "-avatar", logPrefix);
            }
        }

        static void AssertAvatar(Image binding, PreviewStage preview, string directory, string name, string logPrefix)
        {
            var source = binding?.image as RenderTexture;
            if (!source || !source.IsCreated()) throw new InvalidOperationException("Avatar has no live render target: " + name);
            if (binding.panel == null || binding.resolvedStyle.display == DisplayStyle.None || binding.worldBound.width <= 0 || binding.worldBound.height <= 0)
                throw new InvalidOperationException("Avatar is not displayed in the selection panel: " + name);
            var resolved = RenderTexture.GetTemporary(source.width, source.height, 0, RenderTextureFormat.ARGB32);
            var image = new Texture2D(source.width, source.height, TextureFormat.RGBA32, false);
            var previous = RenderTexture.active;
            Color32[] pixels;
            try
            {
                // Read a resolved target so MSAA does not conceal an empty or stale camera frame.
                Graphics.Blit(source, resolved); RenderTexture.active = resolved;
                image.ReadPixels(new Rect(0, 0, source.width, source.height), 0, 0); image.Apply();
                pixels = image.GetPixels32();
                // Preserve failed camera targets as well as successful ones for framing QA.
                File.WriteAllBytes(Path.Combine(directory, name + ".png"), image.EncodeToPNG());
            }
            finally { RenderTexture.active = previous; UnityEngine.Object.Destroy(image); RenderTexture.ReleaseTemporary(resolved); }
            int foreground = 0, transparent = 0, left = source.width, right = -1, bottom = source.height, top = -1;
            var colors = new System.Collections.Generic.HashSet<int>();
            for (int i = 0; i < pixels.Length; i++)
            {
                var pixel = pixels[i];
                if (pixel.a < 16) transparent++;
                if (pixel.a <= 32 || pixel.r >= 240 && pixel.g >= 240 && pixel.b >= 240) continue;
                foreground++;
                int x = i % source.width, y = i / source.width;
                left = Mathf.Min(left, x); right = Mathf.Max(right, x); bottom = Mathf.Min(bottom, y); top = Mathf.Max(top, y);
                colors.Add((pixel.r / 8 << 10) | (pixel.g / 8 << 5) | pixel.b / 8);
            }
            float coverage = (float)foreground / pixels.Length;
            float width = right < left ? 0 : (float)(right - left + 1) / source.width;
            float height = top < bottom ? 0 : (float)(top - bottom + 1) / source.height;
            string evidence = $"{logPrefix} AVATAR PIXELS {name}: {source.width}x{source.height}, coverage={coverage:P2}, foreground={foreground}, transparent={transparent}, colors={colors.Count}, bounds=({left},{bottom})-({right},{top}), display={binding.worldBound}";
            Debug.Log(evidence);
            var cameraEvidence = new System.Text.StringBuilder(evidence);
            foreach (var camera in preview.GetComponentsInChildren<Camera>(true))
            {
                if (camera.targetTexture != source) continue;
                string details = $"{logPrefix} AVATAR CAMERA {name}: enabled={camera.enabled}, active={camera.gameObject.activeInHierarchy}, position={camera.transform.position}, rotation={camera.transform.eulerAngles}, fieldOfView={camera.fieldOfView}, near={camera.nearClipPlane}, far={camera.farClipPlane}, mask={camera.cullingMask}, target={source.name}, msaa={source.antiAliasing}";
                Debug.Log(details); cameraEvidence.AppendLine().Append(details);
            }
            File.WriteAllText(Path.Combine(directory, name + ".txt"), cameraEvidence.ToString());
            if (coverage < .01f || transparent < pixels.Length / 100 || colors.Count < 12 || width < .10f || height < .15f)
                throw new InvalidOperationException("Selection avatar is blank, white or too small to represent a rendered character: " + evidence);
        }
    }
}
#endif
