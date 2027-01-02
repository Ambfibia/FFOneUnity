using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.Integration;
using FFOne.Network;
using FFOne.UI;
using FFOne.Tutorial;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace FFOne.Creation
{
    [RequireComponent(typeof(FrontendController), typeof(PreviewStage))]
    public sealed class CharacterCreationController : MonoBehaviour
    {
        const string BindingPrefix = "creator-bind-";
        [SerializeField] FrontendController frontend;
        [SerializeField] PreviewStage preview;
        DexterShipCutscene cutscene;
        CreationCatalog catalog;
        CharacterCreation draft;
        AvatarVoice draftVoice;
        VisualElement overlay, panelHost, body, background;
        VisualTreeAsset view;
        ColorPalette colorPalette;
        int savedCustomEyeColor;
        Label error;
        Button fullscreen;
        Label generatedName;
        readonly VisualElement[] nameWheels = new VisualElement[3];
        readonly Label[][] nameRows = new Label[3][];
        readonly NameWheelScroll[] nameScrolls = new NameWheelScroll[3];
        int heldPadWheel = -1;
        readonly int[] nameIndices = { 1, 2, 2 };
        readonly Dictionary<string, int> choiceIndices = new Dictionary<string, int>();
        readonly Dictionary<string, int> colorPages = new Dictionary<string, int>();
        bool custom, busy, appearanceOpen;
        string customNameText = "";
        CancellationTokenSource creationLifetime;
        ContentAssets.Scope creationAssets;
        public bool IsOpen => overlay != null;
        internal VisualElement GamepadView => colorPalette?.ActiveView ?? overlay;
        internal void GoBack()
        {
            if (colorPalette?.Close() != true && !busy) Close();
        }
        internal bool EditingAppearance => IsOpen && appearanceOpen && colorPalette?.ActiveView == null;

        void Awake()
        {
            if (!frontend) TryGetComponent(out frontend);
            if (!preview) TryGetComponent(out preview);
        }

        void OnEnable()
        {
            frontend.CreateCharacterRequested += Open;
            frontend.NetworkEventReceived += OnNetworkEvent;
            frontend.Root.RegisterCallback<GeometryChangedEvent>(ViewportChanged);
        }

        void OnDisable()
        {
            if (frontend)
            {
                frontend.CreateCharacterRequested -= Open;
                frontend.NetworkEventReceived -= OnNetworkEvent;
                frontend.Root.UnregisterCallback<GeometryChangedEvent>(ViewportChanged);
            }
            if (creationLifetime == null && !IsOpen) return;
            EndCreation(returnToSelection: true);
            // Do not start a new loading operation while the frontend is shutting down.
            if (frontend && frontend.Session.IsLoggedIn && !frontend.Session.IsInWorld)
            {
                frontend.SetCreationPresentationActive(false);
                if (frontend.isActiveAndEnabled) frontend.ResumeSelectionMusic();
            }
        }

        bool Current(CancellationToken cancellation) =>
            !cancellation.IsCancellationRequested && this && isActiveAndEnabled && frontend && preview &&
            creationLifetime != null && creationLifetime.Token == cancellation;

        string T(string key, string fallback) => frontend.Text(key, fallback);
        void OnNetworkEvent(NetworkEvent value)
        {
            if (value.Kind != NetworkEventKind.Disconnected || creationLifetime == null) return;
            busy = false;
            Close();
        }
        async void Open(int slot, bool playerOnly)
        {
            if (!this || !isActiveAndEnabled || !frontend || !preview || creationLifetime != null || IsOpen || busy) return;
            busy = true;
            creationLifetime = new CancellationTokenSource();
            creationAssets = new ContentAssets.Scope();
            var cancellation = creationLifetime.Token;
            try
            {
                await frontend.ShowLoadingAsync(FrontendLoadingStage.CharacterCreation);
                if (!Current(cancellation)) return;
                custom = false; customNameText = ""; appearanceOpen = false;
                draft = new CharacterCreation { Slot = slot, PlayerOnly = playerOnly, Style = new CharacterStyle { Height = 2, Body = 1 } };
                draftVoice = AvatarVoice.Auto;
                foreach (var character in frontend.Session.Characters)
                    if (character.Slot == slot && !character.Style.AppearanceComplete)
                    {
                        draft.ExistingUid = character.Uid;
                        draft.FirstName = character.FirstName;
                        draft.LastName = character.LastName;
                    }
                if (draft.ExistingUid == 0)
                {
                    cutscene = DexterShipCutscene.For(gameObject);
                    cutscene.VoiceLanguage = frontend.VoiceLanguage;
                    await cutscene.PreloadBeforeCreationAsync(frontend.Language, cancellation);
                    if (!Current(cancellation)) return;
                    if (!cutscene) throw new OperationCanceledException();
                    frontend.SetCreationPresentationActive(true);
                    frontend.HideLoading();
                    var performance = cutscene.PlayBeforeCreationAsync(frontend.Root, frontend.Language, cancellation);
                    var creatorResources = PreloadCreatorAsync(cancellation);
                    await Task.WhenAll(creatorResources, CompleteIntroAsync());
                    async Task CompleteIntroAsync()
                    {
                        await performance;
                        if (!creatorResources.IsCompleted && Current(cancellation))
                            await frontend.ShowLoadingAsync(FrontendLoadingStage.CharacterCreation);
                    }
                }
                else await PreloadCreatorAsync(cancellation);
                if (!Current(cancellation)) return;
                choiceIndices.Clear(); colorPages.Clear();
                SetChoices();
                RandomName();
                view = creationAssets.Load<VisualTreeAsset>("ui/views/CharacterCreation");
                if (!view) throw new InvalidOperationException("Missing CharacterCreation.uxml.");
                var shell = view.CloneTree();
                overlay = Required<VisualElement>(shell, "character-creation");
                for (int i = 0; i < shell.styleSheets.count; i++)
                    if (!overlay.styleSheets.Contains(shell.styleSheets[i])) overlay.styleSheets.Add(shell.styleSheets[i]);
                overlay.RemoveFromHierarchy();
                overlay.RegisterCallback<KeyDownEvent>(OnKey, TrickleDown.TrickleDown);
                frontend.Root.Insert(0, overlay);
                frontend.SetCreationPresentationActive(true);
                frontend.PlayCreationMusic();
                background = Required<VisualElement>(overlay, "creation-background");
                panelHost = Required<VisualElement>(overlay, "creation-panel-host");
                fullscreen = Required<Button>(overlay, "creator-fullscreen");
                fullscreen.clicked += () => { if (appearanceOpen) PlayButtonSound(); frontend.ToggleFullscreen(); UpdateViewport(); };
                if (draft.ExistingUid != 0)
                {
                    RollAppearance(true);
                    await NativeAvatarPreview.PreloadAsync(CreationCatalog.Preview(draft), cancellation, scope: creationAssets);
                    if (!Current(cancellation)) return;
                    Appearance();
                    body.SetEnabled(false);
                    frontend.SetLoadingResourceProgressVisible(false);
                    await WaitForDraftAsync(cancellation);
                }
                else
                {
                    NameScreen();
                    frontend.PlayUiSound("hologramoff");
                }
                if (Current(cancellation)) _ = WarmTutorialIntroAsync(cancellation);
            }
            catch (OperationCanceledException)
            {
                // The introduction can be disabled while the creator is still active.
                if (Current(cancellation)) { busy = false; Close(); }
            }
            catch (Exception ex)
            {
                if (!Current(cancellation)) return;
                busy = false;
                Close();
                frontend.ShowError(ex.Message);
            }
            finally
            {
                if (Current(cancellation)) { busy = false; body?.SetEnabled(true); frontend.HideLoading(); }
            }
        }
        async Task PreloadCreatorAsync(CancellationToken cancellation)
        {
            var assets = creationAssets;
            var requests = new List<Task> {
                LoadCatalog(), assets.GetAsync<AudioClip>("audio/sfx/character_creation/hologramoff", cancellation),
                assets.GetAsync<VisualTreeAsset>("ui/views/CharacterCreation", cancellation)
            };
            foreach (string gender in new[] { "male", "female" })
                requests.Add(ContentAssets.GetAsync<NativePlayerAnimationProfile>("characters/player/shared/animation/" + gender + "-profile", cancellation));
            foreach (string sound in new[] { "randomize", "continue_01", "select_color", "height_down", "height_up", "girth_narrow", "girth_wide", "mouse_click01", "mouse_click02", "mouse_click03", "mouse_click04", "mouse_click05" })
                requests.Add(assets.GetAsync<AudioClip>("audio/sfx/ui/" + sound, cancellation));
            int completed = 0, total = requests.Count;
            await Task.WhenAll(requests.Select(async request => {
                await request;
                if (Current(cancellation)) frontend.SetLoadingProgress(.65f * ++completed / total, 1);
            }));
            if (!Current(cancellation)) return;
            var icons = new[] { 1, 2 }.SelectMany(gender => new[] { "shirt", "pants", "shoes" }
                .SelectMany(category => catalog.Choices(category, gender))).Select(CreationCatalog.Icon)
                .Where(path => path != null).Distinct().ToArray();
            for (int offset = 0; offset < icons.Length; offset += 16)
            {
                await Task.WhenAll(icons.Skip(offset).Take(16).Select(icon => assets.GetAsync<Texture2D>(icon, cancellation)));
                if (!Current(cancellation)) return;
                frontend.SetLoadingProgress(.65f + .35f * Mathf.Min(offset + 16, icons.Length) / Mathf.Max(1, icons.Length), 1);
            }
            async Task LoadCatalog()
            {
                if (catalog != null) return;
                var loaded = await CreationCatalog.LoadAsync(cancellation);
                if (Current(cancellation)) catalog = loaded;
            }
        }
        async Task WarmTutorialIntroAsync(CancellationToken cancellation)
        {
            try
            {
                // The next scene's effect must not compete with the first ship
                // frame. Prepare it while the player edits their character.
                await Task.Yield();
                if (!Current(cancellation)) return;
                cutscene = DexterShipCutscene.For(gameObject);
                cutscene.VoiceLanguage = frontend.VoiceLanguage;
                await cutscene.PreloadBeforeTutorialAsync(frontend.Language, cancellation);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (Current(cancellation)) Debug.LogWarning("Dexter ship background preload: " + ex.Message, this); }
        }
        void ClearBody(string panel)
        {
            var focusedControl = frontend.Root.panel?.focusController.focusedElement as VisualElement;
            string focusedBinding = focusedControl?.GetClasses().FirstOrDefault(role => role.StartsWith(BindingPrefix, StringComparison.Ordinal));
            heldPadWheel = -1;
            Array.Clear(nameScrolls, 0, nameScrolls.Length);
            body?.RemoveFromHierarchy();
            var tree = view.CloneTree();
            body = Required<VisualElement>(tree, panel);
            body.RemoveFromHierarchy();
            panelHost.Add(body);
            UpdateViewport();
            FFWidgets.FitTree(body);
            var scheduledBody = body;
            body.schedule.Execute(() => {
                if (!this || !isActiveAndEnabled || !frontend || body != scheduledBody) return;
                var focused = frontend.Root.panel?.focusController.focusedElement as VisualElement;
                if (focused != null && overlay.Contains(focused)) return;
                var replacement = focusedBinding == null ? null : body.Q(className: focusedBinding);
                if (replacement != null && replacement.focusable && replacement.enabledInHierarchy) replacement.Focus();
                else overlay.Focus();
            });
        }
        void OnKey(KeyDownEvent evt)
        {
            if (evt.keyCode == KeyCode.Escape) { GoBack(); evt.StopImmediatePropagation(); }
            else if (!appearanceOpen && (evt.keyCode == KeyCode.Return || evt.keyCode == KeyCode.KeypadEnter) &&
                (evt.target is not VisualElement target || target.GetFirstAncestorOfType<Button>() == null && target is not Button))
            { if (!busy) ContinueName(); evt.StopImmediatePropagation(); }
        }
        void ViewportChanged(GeometryChangedEvent _) => UpdateViewport();
        void UpdateViewport()
        {
            if (overlay == null || body == null) return;
            float width = frontend.Root.resolvedStyle.width, height = frontend.Root.resolvedStyle.height;
            if (!(width > 0 && height > 0)) return;
            float scale = FrontendLayout.CharacterScale(width, height);
            body.style.scale = background.style.scale = new Scale(new Vector3(scale, scale, 1));
            // UXML inline dimensions are resolved after the first layout pass.
            // Keep its percentage anchor and negative half-size margins rather than
            // reading style.width here, which can still be Auto immediately after CloneTree.
            fullscreen.style.translate = new Translate(-45 * scale, -35 * scale);
            fullscreen.style.scale = new Scale(new Vector3(scale, scale, 1));
            fullscreen.EnableInClassList("creation-windowed", !Screen.fullScreen);
        }
        static TElement Required<TElement>(VisualElement parent, string role) where TElement : VisualElement =>
            FFView.RequireClass<TElement>(parent, BindingPrefix + role);

        Label Label(string role, string text)
        {
            var label = Required<Label>(body, role);
            label.text = FFStyle.Caption(text);
            FFWidgets.AutoFit(label);
            return label;
        }

        void Action(string role, string caption, System.Action action)
        {
            var button = Required<Button>(body, role);
            button.text = FFStyle.Caption(caption);
            button.clicked += action;
            FFWidgets.AutoFit(button);
        }

        void BindButton(string role, System.Action action)
        {
            var button = Required<Button>(body, role);
            if (role.EndsWith("-previous", StringComparison.Ordinal) || role.EndsWith("-next", StringComparison.Ordinal))
                button.AddToClassList("ff-pad-repeat");
            button.clicked += action;
        }

        void NameTab(string name, string title, bool ownName)
        {
            var tab = Required<Button>(body, name);
            // The selected tab is part of the panel artwork, with a separate caption.
            if (custom == ownName)
            {
                tab.RemoveFromHierarchy();
                return;
            }
            tab.text = FFStyle.Caption(title);
            FFWidgets.AutoFit(tab);
            tab.clicked += () => {
                PlaySound("tab_click01"); custom = ownName; NameScreen();
            };
        }

        void NameScreen()
        {
            appearanceOpen = false;
            ClearBody(custom ? "custom-name-panel" : "generated-name-panel");

            Label("creation-title", T("ui.character_create.title", "CHARACTER CREATION"));
            NameTab("generated-name", T("ui.character_create.generate_name", "GENERATE A NAME"), false);
            NameTab("custom-name", T("ui.character_create.custom_name", "CREATE YOUR OWN"), true);
            Label("name-or", T("ui.common.or", "-OR-"));

            Label("selected-name-tab", T(custom ? "ui.character_create.custom_name" : "ui.character_create.generate_name", custom ? "CREATE YOUR OWN" : "GENERATE A NAME"));

            if (custom)
            {
                Label("name-question", T("ui.character_create.custom_name_question", "WANT TO CREATE YOUR OWN NAME?"));

                Required<Label>(body, "name-help").text = T("ui.character_create.custom_name_help",
                    "Type in the name you wish to use and\nclick 'CONTINUE'. Your custom name\nwill be submitted for review.");
                var customName = Required<TextField>(body, "custom-character-name");
                customName.value = customNameText;
                customName.RegisterValueChangedCallback(e => { customNameText = e.newValue; SaveCustomName(e.newValue); });
                customName.Focus();
            }
            else
            {
                UpdateGeneratedName();

                generatedName = Label("name-display", draft.FirstName + " " + draft.LastName);

                var columns = body.Query<TemplateContainer>(className: "creation-wheel").ToList();
                if (columns.Count != nameWheels.Length) throw new InvalidOperationException("Character creation UXML requires three name wheels.");
                for (int part = 0; part < 3; part++)
                {
                    var column = columns[part];
                    NameScrollButton(column, part, -1);
                    var wheel = nameWheels[part] = column.Q(className: "creation-wheel-rows");
                    nameRows[part] = wheel.Query<Label>(className: "creation-label").ToList().ToArray();
                    if (nameRows[part].Length != 7) throw new InvalidOperationException("A name wheel requires seven rows.");
                    foreach (var label in nameRows[part]) FFWidgets.AutoFit(label);
                    RefreshNameWheel(part);
                    NameScrollButton(column, part, 1);
                }
                body.schedule.Execute(TickNameWheels).Every(1);

                Action("random-name", T("ui.character_create.random", "RANDOM"), () => {
                    PlaySound("randomize"); RandomName();
                    heldPadWheel = -1;
                    for (int part = 0; part < 3; part++)
                    {
                        nameScrolls[part] = default;
                        RefreshNameWheel(part);
                        foreach (var row in nameRows[part]) row.style.translate = StyleKeyword.Null;
                    }
                });
            }
            error = Required<Label>(body, "creation-error");
            error.text = custom ? T("ui.character_create.custom_name_rules", "Names must have at least two parts.\nFirst name: up to 8 characters. Last name: up to 16.") :
                T("ui.character_create.generated_name_rules", "Names must have at least two parts.\nSingle-word names will not be accepted.");
            Action("creation-exit", T("ui.common.exit", "EXIT"), Close);
            Action("name-continue", T("ui.common.continue", "CONTINUE"), ContinueName);
            FFWidgets.FitTree(body);
        }
        void NameScrollButton(VisualElement column, int part, int direction)
        {
            var button = column.Q<Button>(className: direction < 0 ? "creation-wheel-up" : "creation-wheel-down");
            button.RegisterCallback<PointerDownEvent>(evt => {
                if (evt.button != 0 || busy || !button.enabledInHierarchy) return;
                if (nameScrolls[part].Start(direction, Time.unscaledTimeAsDouble, true))
                    button.CapturePointer(evt.pointerId);
            }, TrickleDown.TrickleDown);
            button.RegisterCallback<PointerUpEvent>(evt => {
                if (evt.button != 0) return;
                nameScrolls[part].Release(Time.unscaledTimeAsDouble);
                button.ReleasePointer(evt.pointerId);
            }, TrickleDown.TrickleDown);
            button.RegisterCallback<PointerCaptureOutEvent>(_ => nameScrolls[part].Release(Time.unscaledTimeAsDouble));
            button.RegisterCallback<NavigationSubmitEvent>(_ => {
                if (busy) return;
                bool held = Gamepad.current?.buttonSouth.wasPressedThisFrame == true;
                if (!nameScrolls[part].Start(direction, Time.unscaledTimeAsDouble, held)) return;
                if (held) heldPadWheel = part;
            }, TrickleDown.TrickleDown);
            button.RegisterCallback<BlurEvent>(_ => {
                if (heldPadWheel == part) ReleasePadWheel();
            });
        }

        void ReleasePadWheel()
        {
            nameScrolls[heldPadWheel].Release(Time.unscaledTimeAsDouble);
            heldPadWheel = -1;
        }

        internal struct NameWheelScroll
        {
            const double InitialSpeed = 5;
            const double MaximumSpeed = 100;
            const double FirstStep = 1 / InitialSpeed;
            const double FullSpeedTime = 3;
            static readonly double Growth = Math.Log(MaximumSpeed / InitialSpeed) / (FullSpeedTime - FirstStep);

            double started;
            int direction, completed, stopAt;
            public bool Active => direction != 0;

            public bool Start(int step, double now, bool held)
            {
                if (Active && direction != step) return false;
                if (!Active)
                {
                    direction = step;
                    started = now;
                    completed = 0;
                }
                stopAt = held ? int.MaxValue : completed + 1;
                return true;
            }

            // Keep the first tap predictable. Integrate the exponential speed curve
            // so that even a frame spanning several rows lands on the right name.
            double Rows(double now)
            {
                double elapsed = now - started;
                if (elapsed <= FirstStep) return InitialSpeed * elapsed;
                double ramp = Math.Min(elapsed, FullSpeedTime) - FirstStep;
                return 1 + InitialSpeed * (Math.Exp(Growth * ramp) - 1) / Growth
                    + MaximumSpeed * Math.Max(0, elapsed - FullSpeedTime);
            }

            public void Release(double now)
            {
                if (stopAt == int.MaxValue) stopAt = Math.Max(1, (int)Math.Ceiling(Rows(now)));
            }

            public int Advance(double now, out float offset)
            {
                double rows = Math.Min(stopAt, Rows(now));
                int whole = (int)rows;
                int delta = direction * (whole - completed);
                completed = whole;
                offset = -direction * (float)(rows - whole);
                if (completed == stopAt) direction = 0;
                return delta;
            }
        }
        void RefreshNameWheel(int part)
        {
            var names = catalog.Names(part);
            for (int row = 0; row < 7; row++)
            {
                string word = (string)names[Cycle(nameIndices[part], row - 3, names.Count)]["value"];
                nameRows[part][row].text = string.IsNullOrWhiteSpace(word) ? T("ui.character_create.name.blank_option", "<BLANK>") : FFStyle.Caption(word);
            }
            UpdateGeneratedName();
            generatedName.text = FFStyle.Caption(draft.FirstName + " " + draft.LastName);
            FFWidgets.FitTree(nameWheels[part]);
        }
        void TickNameWheels()
        {
            if (busy || appearanceOpen || custom || !IsOpen) return;
            if (heldPadWheel >= 0 && Gamepad.current?.buttonSouth.isPressed != true) ReleasePadWheel();
            for (int part = 0; part < 3; part++)
            {
                if (!nameScrolls[part].Active) continue;
                int steps = nameScrolls[part].Advance(Time.unscaledTimeAsDouble, out float fraction);
                if (steps != 0)
                {
                    nameIndices[part] = Cycle(nameIndices[part], steps, catalog.Names(part).Count);
                    RefreshNameWheel(part);
                }
                var offset = new Translate(0, Length.Percent(100 * fraction));
                foreach (var row in nameRows[part]) row.style.translate = offset;
            }
        }
        static int Cycle(int index, int delta, int count) => CharacterCreationRules.CycleName(index, delta, count);
        void RandomName()
        {
            for (int part = 0; part < 3; part++)
                nameIndices[part] = UnityEngine.Random.Range(part == 0 ? 1 : 2, catalog.Names(part).Count - 1);
        }
        void SaveCustomName(string text)
        {
            CharacterCreationRules.SplitCustomName(text, out draft.FirstName, out draft.LastName);
            draft.FirstNameCode = draft.MiddleNameCode = draft.LastNameCode = 0;
        }
        void UpdateGeneratedName()
        {
            var first = catalog.Names(0)[nameIndices[0]];
            var middle = catalog.Names(1)[nameIndices[1]];
            var last = catalog.Names(2)[nameIndices[2]];
            draft.FirstName = (string)first["value"];
            draft.LastName = CharacterCreationRules.ComposeLastName((string)middle["value"], (string)last["value"]);
            draft.FirstNameCode = (int)first["code"];
            draft.MiddleNameCode = (int)middle["code"];
            draft.LastNameCode = (int)last["code"];
        }
        void SetChoices()
        {
            foreach (string category in new[] { "face", "hair", "shirt", "pants", "shoes" })
            {
                var choices = catalog.Choices(category, draft.Style.Gender);
                if (!choiceIndices.TryGetValue(category, out var index)) index = 0;
                index = (index % choices.Count + choices.Count) % choices.Count;
                choiceIndices[category] = index;
                var value = (int)choices[index]["value"];
                var creationIndex = (int)choices[index]["creationIndex"];
                switch (category)
                {
                    case "face": draft.Style.FaceStyle = value; draft.FaceStyleIndex = creationIndex; break;
                    case "hair": draft.Style.HairStyle = value; draft.HairStyleIndex = creationIndex; break;
                    case "shirt": draft.UpperBodyId = value; draft.UpperBodyIndex = creationIndex; break;
                    case "pants": draft.LowerBodyId = value; draft.LowerBodyIndex = creationIndex; break;
                    case "shoes": draft.FootId = value; draft.FootIndex = creationIndex; break;
                }
            }
        }
        void Step(string category, int delta)
        {
            if (delta == 0) return;
            PlayButtonSound();
            choiceIndices[category] += delta;
            SetChoices(); Appearance();
        }
        void Appearance()
        {
            appearanceOpen = true;
            ClearBody("appearance-panel");

            Label("creation-title", T("ui.character_create.title", "CHARACTER CREATION"));
            Label("choose-body", T("ui.character_create.step.body", "1. CHOOSE BODY"));

            GenderButton("gender-boy", T("ui.character_create.boy", "BOY"), 1);
            GenderButton("gender-girl", T("ui.character_create.girl", "GIRL"), 2);
            CharacterChoices.Voice(body, () => draft.Style.Gender, draftVoice, T, voice =>
            {
                draftVoice = voice;
                _ = preview.PreviewVoiceAsync(voice, draft.Style.Gender);
            });
            CharacterChoices.Hero(Required<DropdownField>(body, "personality"), T("ui.character_select.personality", "Personality"), T);
            CharacterChoices.Hero(Required<DropdownField>(body, "class"), T("ui.character_select.class", "Class"), T);
            Stepper("height", SizeLabel(draft.Style.Height, true), delta => { PlaySound(delta < 0 ? "height_down" : "height_up"); draft.Style.Height = (draft.Style.Height + delta + 5) % 5; Appearance(); });
            Stepper("body", SizeLabel(draft.Style.Body, false), delta => { PlaySound(delta < 0 ? "girth_narrow" : "girth_wide"); draft.Style.Body = (draft.Style.Body + delta + 3) % 3; Appearance(); });
            Label("skin-label", T("ui.character_create.skin", "SKIN"));

            Palette("skin", 12);
            Label("choose-features", T("ui.character_create.step.features", "2. CHOOSE FEATURES"));

            Stepper("hair", ChoiceLabel("hair"), delta => Step("hair", delta));
            Label("face-label", T("ui.character_create.face_label", "FACE"));
            Stepper("face", ChoiceLabel("face"), delta => Step("face", delta));

            colorPalette = new ColorPalette(body);
            draft.Style.EyeColor = ColorPalette.EyeColorForFace(draft.Style.FaceStyle, draft.Style.EyeColor, ref savedCustomEyeColor);
            Palette("hair", 18);
            Label("eye-label", CreationCatalog.UsesEyeVariants(draft.Style.FaceStyle)
                ? T("ui.character_create.eye_variant", "EYE VARIANT")
                : T("ui.character_create.eye_color", "EYE COLOR"));

            Palette("eye", 5);
            Label("choose-clothes", T("ui.character_create.step.clothes", "3. CHOOSE CLOTHES"));

            Clothes("shirt"); Clothes("pants"); Clothes("shoes");
            var avatarImage = Required<Image>(body, "creation-avatar");
            const float cameraTapDuration = .1f;
            FFWidgets.Hold(Required<Button>(body, "rotate-left"), dt => preview.Rotate(100 * dt), cameraTapDuration);
            FFWidgets.Hold(Required<Button>(body, "rotate-right"), dt => preview.Rotate(-100 * dt), cameraTapDuration);
            FFWidgets.Hold(Required<Button>(body, "zoom-in"), dt => preview.Zoom(-.4f * dt), cameraTapDuration);
            FFWidgets.Hold(Required<Button>(body, "zoom-out"), dt => preview.Zoom(.4f * dt), cameraTapDuration);
            Action("random-appearance", T("ui.character_create.random", "RANDOM"), Randomize);
            Action("save-character", T("ui.common.continue", "CONTINUE"), Submit);
            Action("appearance-exit", T("ui.common.exit", "EXIT"), () => { PlayButtonSound(); Close(); });
            error = Required<Label>(body, "creation-error");
            preview.ShowDraft(CreationCatalog.Preview(draft), avatarImage);
            FFWidgets.FitTree(body);
        }
        string ChoiceLabel(string category) =>
            catalog.ChoiceLabel(category, draft.Style.Gender, choiceIndices[category], T);
        string SizeLabel(int value, bool height) => CreationCatalog.SizeLabel(value, height, T);
        void Gender(int gender)
        {
            if (draft.Style.Gender == gender) return;
            PlayButtonSound(); draft.Style.Gender = gender;
            draftVoice = AvatarVoice.Auto;
            foreach (string category in new[] { "face", "hair", "shirt", "pants", "shoes" })
                choiceIndices[category] = Mathf.Min(choiceIndices[category], catalog.Choices(category, gender).Count - 1);
            SetChoices(); Appearance();
        }
        void GenderButton(string name, string text, int gender)
        {
            var button = Required<Button>(body, name);
            button.clicked += () => Gender(gender);
            button.EnableInClassList("creation-gender-selected", draft.Style.Gender == gender);
            var label = FFView.RequireClass<Label>(button, "creation-gender-caption");
            label.text = FFStyle.Caption(text);
            // Cyrillic glyphs can occupy the last pixel after panel scaling.
            FFWidgets.AutoFit(label, width: 71);
        }
        void Stepper(string name, string value, Action<int> action)
        {
            BindButton(name + "-previous", () => action(-1));
            BindButton(name + "-next", () => action(1));
            Label(name + "-value", value);
        }
        void Palette(string category, int count)
        {
            var colors = catalog.Palette(category);
            if (!colorPages.TryGetValue(category, out var page)) page = 0;
            var swatches = body.Query<TemplateContainer>(className: "creation-swatch-" + category).ToList();
            if (swatches.Count != count) throw new InvalidOperationException($"Character creation UXML requires {count} {category} swatches.");
            for (int i = 0; i < count; i++)
            {
                int selected = page * count + i;
                var swatch = swatches[i];
                bool available = selected < colors.Length;
                int current = category == "skin" ? draft.Style.SkinColor : category == "hair" ? draft.Style.HairColor : draft.Style.EyeColor;
                swatch.EnableInClassList("creation-swatch-unavailable", !available);
                swatch.EnableInClassList("creation-swatch-active", available && current == selected + 1);
                if (!available) continue;
                var outline = FFView.RequireClass<VisualElement>(swatch, "creation-swatch-outline");
                var marker = FFView.RequireClass<VisualElement>(swatch, "creation-swatch-selected");
                var button = FFView.RequireClass<Button>(swatch, "creation-swatch-color");
                outline.name = category + "-outline-" + selected;
                marker.name = category + "-selected-" + selected;
                button.name = category + "-color-" + selected;
                FFWidgets.AppearanceSwatch(button, colors[selected], selected,
                    category == "eye" && CreationCatalog.UsesEyeVariants(draft.Style.FaceStyle));
                button.clicked += () => {
                    PlaySound("select_color");
                    if (category == "skin") draft.Style.SkinColor = selected + 1;
                    else if (category == "hair") draft.Style.HairColor = selected + 1;
                    else draft.Style.EyeColor = selected + 1;
                    Appearance();
                };
            }
            if (category != "skin")
            {
                bool hair = category == "hair";
                var picker = FFView.RequireClass<Button>(body, "ff-picker-" + category);
                int code = hair ? draft.Style.HairColor : draft.Style.EyeColor;
                picker.SetEnabled(hair || !CreationCatalog.UsesEyeVariants(draft.Style.FaceStyle));
                ColorPalette.Preview(picker, T("ui.common.palette", "PALETTE"), ColorPalette.Resolve(code, colors));
                string title = hair ? T("ui.barber.hair_color", "HAIR COLOR") : T("ui.character_create.eye_color", "EYE COLOR");
                picker.clicked += () => colorPalette.Open(picker, title, code, value =>
                {
                    if (hair) draft.Style.HairColor = value;
                    else draft.Style.EyeColor = value;
                    PlaySound("select_color");
                    Appearance();
                }, colors, value => preview.PreviewDraftColor(hair, value));
            }
            int pages = (colors.Length + count - 1) / count;
            var left = Required<Button>(body, category + "-page-left");
            var right = Required<Button>(body, category + "-page-right");
            left.EnableInClassList("creation-page-unavailable", pages <= 1);
            right.EnableInClassList("creation-page-unavailable", pages <= 1);
            if (pages <= 1) return;
            left.clicked += () => TurnPage(-1);
            right.clicked += () => TurnPage(1);

            void TurnPage(int delta)
            {
                PlaySound("select_color");
                colorPages[category] = (page + delta + pages) % pages;
                Appearance();
            }
        }
        void Clothes(string category)
        {
            var choices = catalog.Choices(category, draft.Style.Gender);
            BindButton(category + "-previous", () => Step(category, -1));
            BindButton(category + "-next", () => Step(category, 1));
            for (int i = 0; i < 5; i++)
            {
                int delta = i - 2;
                int index = (choiceIndices[category] + delta + choices.Count) % choices.Count;
                var button = Required<VisualElement>(body, category + "-item-" + i);
                if (delta != 0) ((Button)button).clicked += () => Step(category, delta);
                var icon = CreationCatalog.Icon(choices[index]);
                button.style.backgroundImage = icon == null ? new StyleBackground(StyleKeyword.None) : new StyleBackground(creationAssets.Load<Texture2D>(icon));
                button.tooltip = (string)choices[index]["label"];
            }
        }
        void Randomize()
        {
            PlaySound("randomize"); RollAppearance(false); Appearance();
        }
        void RollAppearance(bool initial)
        {
            savedCustomEyeColor = 0;
            foreach (string category in new[] { "face", "hair", "shirt", "pants", "shoes" })
                choiceIndices[category] = UnityEngine.Random.Range(0, catalog.Choices(category, draft.Style.Gender).Count);
            draft.Style.SkinColor = UnityEngine.Random.Range(1, (initial ? Mathf.Min(12, catalog.Palette("skin").Length) : catalog.Palette("skin").Length) + 1);
            draft.Style.HairColor = UnityEngine.Random.Range(1, catalog.Palette("hair").Length + 1);
            draft.Style.EyeColor = UnityEngine.Random.Range(1, catalog.Palette("eye").Length + 1);
            draft.Style.Body = UnityEngine.Random.Range(0, 3);
            draft.Style.Height = UnityEngine.Random.Range(0, 5);
            colorPages["skin"] = (draft.Style.SkinColor - 1) / 12;
            colorPages["hair"] = (draft.Style.HairColor - 1) / 18;
            colorPages["eye"] = (draft.Style.EyeColor - 1) / 5;
            SetChoices();
        }
        void PlaySound(string name)
        {
            if (IsOpen && !busy) frontend.PlayUiSound(name);
        }
        void PlayButtonSound() => PlaySound("button");
        async void ContinueName()
        {
            if (!isActiveAndEnabled || busy || !IsOpen || creationLifetime == null) return;
            PlaySound("continue_01");
            if (custom) SaveCustomName(customNameText); else UpdateGeneratedName();
            if (!CharacterCreationRules.ValidName(draft.FirstName, draft.LastName))
            { error.text = T("ui.character_create.custom_name_rules", "Use a first name (up to 8 characters) and a last name (up to 16)."); return; }
            var cancellation = creationLifetime.Token;
            var session = frontend.Session;
            busy = true; body.SetEnabled(false);
            error.text = T("ui.login.connecting", "CONNECTING...");
            try
            {
                var reserved = await session.ReserveCharacterNameAsync(draft, cancellation);
                if (!Current(cancellation)) return;
                draft.ExistingUid = reserved.Uid;
                draft.FirstName = reserved.FirstName; draft.LastName = reserved.LastName;
                await frontend.ShowLoadingAsync(FrontendLoadingStage.CharacterCreation);
                if (!Current(cancellation)) return;
                RollAppearance(true);
                await NativeAvatarPreview.PreloadAsync(CreationCatalog.Preview(draft), cancellation,
                    value => { if (Current(cancellation)) frontend.SetLoadingProgress(value, value); }, creationAssets);
                if (!Current(cancellation)) return;
                Appearance();
                body.SetEnabled(false);
                frontend.SetLoadingResourceProgressVisible(false);
                await WaitForDraftAsync(cancellation);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (Current(cancellation) && error != null) error.text = ex.Message;
            }
            finally
            {
                if (Current(cancellation)) { frontend.HideLoading(); busy = false; body?.SetEnabled(true); }
            }
        }
        async Task WaitForDraftAsync(CancellationToken cancellation)
        {
            float deadline = Time.realtimeSinceStartup + 120;
            while (Current(cancellation) && !preview.DraftReady)
            {
                if (!string.IsNullOrEmpty(preview.DraftError)) throw new InvalidOperationException(preview.DraftError);
                if (Time.realtimeSinceStartup > deadline) throw new TimeoutException("Character creator did not render its avatar.");
                await Task.Yield();
            }
        }
        async void Submit()
        {
            if (!isActiveAndEnabled || busy || !IsOpen || creationLifetime == null) return;
            PlaySound("continue_01");
            var cancellation = creationLifetime.Token;
            var session = frontend.Session;
            busy = true; body.SetEnabled(false);
            try
            {
                var accepted = await session.CreateCharacterAsync(draft, cancellation);
                if (!Current(cancellation)) return;
                int createdSlot = draft.Slot;
                frontend.SaveCharacterVoice(accepted.Uid, draftVoice);
                busy = false; Close(false);
                await frontend.EnterCreatedCharacterAsync(createdSlot);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!Current(cancellation)) return;
                if (error != null) error.text = ex.Message;
                // SaveName may already have assigned this slot. Preserve it on a retry.
                foreach (var entry in session.Characters)
                    if (entry.Slot == draft.Slot && !entry.Style.AppearanceComplete) draft.ExistingUid = entry.Uid;
            }
            finally { if (Current(cancellation)) { busy = false; body?.SetEnabled(true); } }
        }
        public void Close() => Close(true);
        void Close(bool returnToSelection)
        {
            if (busy || creationLifetime == null && !IsOpen) return;
            EndCreation(returnToSelection);
            if (returnToSelection && frontend && frontend.Session.IsLoggedIn)
                frontend.ShowSelection();
        }

        void EndCreation(bool returnToSelection)
        {
            var operation = creationLifetime;
            creationLifetime = null;
            operation?.Cancel();
            operation?.Dispose();
            busy = appearanceOpen = false;
            if (overlay != null)
            {
                overlay.UnregisterCallback<KeyDownEvent>(OnKey, TrickleDown.TrickleDown);
                overlay.RemoveFromHierarchy();
            }
            overlay = panelHost = body = background = null;
            colorPalette = null;
            error = generatedName = null;
            fullscreen = null;
            heldPadWheel = -1;
            Array.Clear(nameWheels, 0, nameWheels.Length);
            Array.Clear(nameRows, 0, nameRows.Length);
            Array.Clear(nameScrolls, 0, nameScrolls.Length);
            draft = null;
            if (frontend)
            {
                frontend.StopCreationMusic();
                if (frontend.LoadingStage == FrontendLoadingStage.CharacterCreation) frontend.HideLoading();
                if (!returnToSelection && frontend.Session.IsLoggedIn) frontend.RefreshRoster();
            }
            if (preview) preview.EndDraft();
            ReleaseCreationAssets();
            if (returnToSelection && cutscene) cutscene.ReleasePreparedAssets();
        }
        void ReleaseCreationAssets()
        {
            view = null;
            creationAssets?.Dispose();
            creationAssets = null;
        }
        void OnDestroy() => ReleaseCreationAssets();
    }
}
