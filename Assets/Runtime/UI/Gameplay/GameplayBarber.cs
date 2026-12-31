using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.Creation;
using FFOne.Network;
using UnityEngine;
using UnityEngine.UIElements;
using CharacterInfo = FFOne.Network.CharacterInfo;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        CharacterInfo barberDraft;
        int barberSavedCustomEyeColor;
        WorldEntity barberNpc;
        Action barberCommitted;
        CreationCatalog barberCatalog;
        int[] barberPrices;
        BarberView barberView;
        internal VisualElement ActiveBarberPalette => barberView?.Colors.ActiveView;
        uint barberPending;
        float barberDeadline;
        string barberStatus;

        void ResetBarberDraft()
        {
            barberDraft = NativeAvatarPreview.Snapshot(previewCharacter);
            barberSavedCustomEyeColor = 0;
        }

        void OpenBarber(WorldEntity npc)
        {
            if (previewCharacter == null || barberPending != 0) return;
            barberNpc = npc;
            ResetBarberDraft();
            barberPrices = null;
            barberStatus = BarberText("waiting");
            barberCatalog ??= new CreationCatalog();
            if (Windows.Open(GameplayWindow.Barber))
                _ = SendBarber(ProtocolBarber.Quote, () => travelClient.OpenBarberAsync(npc.Id, travelToken));
        }

        async Task SendBarber(uint expected, Func<Task> request)
        {
            barberPending = expected;
            barberDeadline = Time.unscaledTime + 12;
            barberView?.RefreshQuote();
            try
            {
                await request();
            }
            catch (Exception ex)
            {
                if (disposed || barberPending != expected) return;
                barberPending = 0;
                barberStatus = ex.Message;
                barberView?.RefreshQuote();
            }
        }

        void TickBarber()
        {
            if (barberPending != 0 && Time.unscaledTime >= barberDeadline)
            {
                barberDeadline = float.PositiveInfinity;
                barberStatus = BarberText(barberPending == ProtocolBarber.Result ? "pending" : "unavailable");
                // The server may already have accepted the purchase. Keep the draft locked until its receipt.
                if (barberPending == ProtocolBarber.Quote) barberPending = 0;
                barberView?.RefreshQuote();
            }
            barberView?.CheckPayment();
        }

        internal void ReceiveBarber(ProtocolFrame frame)
        {
            if (frame.PacketType != barberPending || barberPending == 0) return;
            if (frame.PacketType == ProtocolBarber.Quote)
            {
                var prices = ProtocolBarber.Prices(frame.Payload);
                barberPending = 0;
                if (Windows.Current != GameplayWindow.Barber) return;
                barberPrices = prices;
                barberStatus = "";
                barberView?.RefreshQuote();
                return;
            }
            var data = frame.Payload;
            if (data.Length != 56) throw new ProtocolException("Invalid barber receipt length.");
            int error = Protocol0104.Read32(data, 0);
            barberPending = 0;
            if (error != 0)
            {
                if (Windows.Current == GameplayWindow.Barber)
                {
                    Windows.Close();
                    ShowPrompt(BarberText("title"), BarberText(error == 1 ? "inventory_full" : "failed"),
                        null, _ => Task.CompletedTask, null, acknowledgementOnly: true);
                }
                return;
            }
            var state = session.Snapshot.WithBarber(barberDraft.Style.Gender, data);
            previewCharacter.Style = barberDraft.Style;
            previewCharacter.Voice = barberDraft.Voice;
            GameplayEquipmentAppearance.Apply(previewCharacter, state);
            session.AcceptBarber(state);
            barberCommitted?.Invoke();
            if (Windows.Current == GameplayWindow.Barber) Windows.Close();
        }

        string BarberText(string key) => LocalizationCatalog.Lookup("ui.barber." + key, language);

        // Quote fields 1..7 follow the server's receipt order. Height and build share one fee.
        IEnumerable<(string field, int price)> Charges()
        {
            var a = previewCharacter.Style;
            var b = barberDraft.Style;
            bool gender = a.Gender != b.Gender;
            if (gender) yield return ("gender", barberPrices[1]);
            if (a.Height != b.Height || a.Body != b.Body) yield return ("body", barberPrices[2]);
            if (a.SkinColor != b.SkinColor) yield return ("skin", barberPrices[3]);
            if (gender || a.HairStyle != b.HairStyle) yield return ("hair", barberPrices[4]);
            if (a.HairColor != b.HairColor) yield return ("hair_color", barberPrices[5]);
            if (gender || a.FaceStyle != b.FaceStyle) yield return ("face", barberPrices[6]);
            if (a.EyeColor != b.EyeColor) yield return ("eye", barberPrices[7]);
        }

        internal static CharacterInfo BarberPreview(CharacterInfo draft)
        {
            var visible = NativeAvatarPreview.Snapshot(draft);
            // Hide headgear and glasses only on the model in the mirror.
            visible.Equipment[4] = default;
            visible.Equipment[5] = default;
            for (int slot = 1; slot <= 3; slot++)
            {
                var item = visible.Equipment[slot];
                if (item.ItemId <= 0) continue;
                int required = GameplayUiCatalog.Load().Item(item.ItemType, item.ItemId)?.RequiredGender ?? 0;
                if (required > 0 && required != visible.Style.Gender) visible.Equipment[slot] = default;
            }
            return visible;
        }

        VisualElement BuildBarber()
        {
            var root = FFView.InstantiateClass("ui/views/Barber", "ff-barber-screen");
            var view = new BarberView(this, root);
            barberView = view;
            root.RegisterCallback<DetachFromPanelEvent>(_ =>
            {
                if (barberView == view) barberView = null;
            });
            return root;
        }

        sealed class BarberView
        {
            readonly GameplayUiController owner;
            readonly VisualElement options, shape, mirror, totalRow;
            readonly Image avatar;
            readonly Button boy, girl, reset, close, pay;
            readonly DropdownField voice;
            bool VoiceChanged => owner.previewCharacter.Voice != owner.barberDraft.Voice;
            readonly Label height, body, hair, face, eyeHeading, eyeCharge, status, totalPrice;
            readonly Dictionary<string, (VisualElement row, Label price)> costs = new();
            readonly Palette skinColors, hairColors, eyeColors;
            internal ColorPalette Colors { get; }
            long total;
            CharacterStyle Style => owner.barberDraft.Style;
            CreationCatalog Catalog => owner.barberCatalog;

            public BarberView(GameplayUiController owner, VisualElement root)
            {
                this.owner = owner;
                var panel = FFView.RequireClass<VisualElement>(root, "barber-panel");
                root.RegisterCallback<GeometryChangedEvent>(evt =>
                {
                    float scale = Mathf.Min(FrontendLayout.CharacterScale(evt.newRect.width, evt.newRect.height),
                        evt.newRect.height / 654f);
                    panel.style.scale = new Scale(new Vector3(scale, scale, 1));
                });

                Colors = new ColorPalette(panel);
                options = FFView.RequireClass<VisualElement>(root, "barber-options");
                shape = FFView.RequireClass<VisualElement>(root, "barber-shape");
                mirror = FFView.RequireClass<VisualElement>(root, "barber-mirror");
                avatar = FFView.RequireClass<Image>(mirror, "barber-avatar");
                status = FFView.RequireClass<Label>(root, "barber-status");
                Caption(root, "barber-title", owner.BarberText("title"));
                Caption(root, "barber-body-heading", owner.BarberText("choose_body"));
                Caption(root, "barber-features-heading", owner.BarberText("choose_features"));
                Caption(root, "barber-review-heading", owner.BarberText("review"));
                Caption(root, "barber-skin-heading", Text("ui.character_create.skin", "SKIN"));
                Caption(root, "barber-face-heading", Text("ui.character_create.face_label", "FACE"));
                eyeHeading = FFView.RequireClass<Label>(root, "barber-eye-heading");
                FFWidgets.AutoFit(eyeHeading);
                boy = GenderButton("boy", 1);
                girl = GenderButton("girl", 2);
                CharacterChoices.Hero(FFView.RequireClass<DropdownField>(root, "ff-character-personality"),
                    Text("ui.character_select.personality", "Personality"), Text);
                voice = CharacterChoices.Voice(options, () => Style.Gender, owner.barberDraft.Voice, Text, selection =>
                {
                    owner.barberDraft.Voice = selection;
                    if (owner.appearancePreview) _ = owner.appearancePreview.PreviewVoiceAsync(selection, Style.Gender);
                    RefreshQuote();
                });

                height = Stepper("height", delta => Style.Height = (Style.Height + delta + 5) % 5, "height_down", "height_up");
                body = Stepper("body", delta => Style.Body = (Style.Body + delta + 3) % 3, "girth_narrow", "girth_wide");
                hair = Stepper("hair", delta => Style.HairStyle = StepChoice("hair", Style.HairStyle, delta));
                face = Stepper("face", delta => Style.FaceStyle = StepChoice("face", Style.FaceStyle, delta));
                skinColors = new Palette(this, "skin", "skin", () => Style.SkinColor, value => Style.SkinColor = value);
                hairColors = new Palette(this, "hair_color", "hair", () => Style.HairColor, value => Style.HairColor = value);
                eyeColors = new Palette(this, "eye", "eye", () => Style.EyeColor, value => Style.EyeColor = value);

                foreach (string field in new[] { "gender", "body", "skin", "hair", "hair_color", "face", "eye" })
                {
                    var row = FFView.RequireClass<VisualElement>(root, "barber-cost-" + field);
                    var caption = Caption(row, "barber-item", owner.BarberText(field));
                    if (field == "eye") eyeCharge = caption;
                    costs.Add(field, (row, FFView.RequireClass<Label>(row, "barber-price")));
                }
                totalRow = FFView.RequireClass<VisualElement>(root, "barber-cost-total");
                totalPrice = FFView.RequireClass<Label>(totalRow, "barber-total");
                Caption(totalRow, "barber-item", owner.BarberText("total").Split('{')[0].TrimEnd());

                close = FFView.RequireClass<Button>(root, "barber-close");
                close.clicked += () =>
                {
                    owner.playSound?.Invoke("button");
                    owner.CloseWindow();
                };
                reset = FFView.RequireClass<Button>(root, "barber-reset");
                reset.text = FFStyle.Caption(owner.BarberText("reset"));
                FFWidgets.AutoFit(reset);
                reset.clicked += () =>
                {
                    owner.ResetBarberDraft();
                    CharacterChoices.SetVoiceChoices(voice, Style.Gender, owner.barberDraft.Voice, Text);
                    Present("button", true);
                };
                pay = FFView.RequireClass<Button>(root, "barber-continue");
                pay.text = FFStyle.Caption(owner.BarberText("continue"));
                FFWidgets.AutoFit(pay);
                pay.clicked += Pay;

                var preview = owner.appearancePreview;
                if (preview)
                {
                    FFWidgets.Hold(FFView.RequireClass<Button>(mirror, "barber-rotate-left"), dt => preview.Rotate(100 * dt), .1f);
                    FFWidgets.Hold(FFView.RequireClass<Button>(mirror, "barber-rotate-right"), dt => preview.Rotate(-100 * dt), .1f);
                    FFWidgets.Hold(FFView.RequireClass<Button>(mirror, "barber-zoom-in"), dt => preview.Zoom(-.4f * dt), .1f);
                    FFWidgets.Hold(FFView.RequireClass<Button>(mirror, "barber-zoom-out"), dt => preview.Zoom(.4f * dt), .1f);
                }
                Present(null, true);
            }

            string Text(string key, string fallback)
            {
                string text = LocalizationCatalog.Lookup(key, owner.language);
                return text == key ? fallback : text;
            }

            static Label Caption(VisualElement parent, string role, string text)
            {
                var label = FFView.RequireClass<Label>(parent, role);
                label.text = FFStyle.Caption(text);
                FFWidgets.AutoFit(label);
                return label;
            }

            Button GenderButton(string key, int gender)
            {
                var button = FFView.RequireClass<Button>(shape, "barber-" + key);
                Caption(button, "creation-gender-caption", Text("ui.character_create." + key, key));
                button.clicked += () =>
                {
                    if (Style.Gender == gender) return;
                    Style.HairStyle = Corresponding("hair", Style.HairStyle, gender);
                    Style.FaceStyle = Corresponding("face", Style.FaceStyle, gender);
                    Style.Gender = gender;
                    owner.barberDraft.Voice = AvatarVoice.Auto;
                    CharacterChoices.SetVoiceChoices(voice, gender, owner.barberDraft.Voice, Text);
                    Present("button", true);
                };
                return button;
            }

            int Index(string field, int value) =>
                Math.Max(0, Catalog.Choices(field, Style.Gender).FindIndex(choice => (int)choice["value"] == value));

            int Corresponding(string field, int value, int gender)
            {
                var choices = Catalog.Choices(field, gender);
                return (int)choices[Math.Min(Index(field, value), choices.Count - 1)]["value"];
            }

            int StepChoice(string field, int value, int delta)
            {
                var choices = Catalog.Choices(field, Style.Gender);
                return (int)choices[(Index(field, value) + delta + choices.Count) % choices.Count]["value"];
            }

            Label Stepper(string field, Action<int> change, string down = "button", string up = "button")
            {
                var row = FFView.RequireClass<VisualElement>(options, "barber-" + field);
                FFView.RequireClass<Button>(row, "barber-prev").clicked += () => { change(-1); Present(down); };
                FFView.RequireClass<Button>(row, "barber-next").clicked += () => { change(1); Present(up); };
                var label = FFView.RequireClass<Label>(row, "barber-value");
                FFWidgets.AutoFit(label);
                return label;
            }

            void Present(string sound, bool revealSelection = false)
            {
                if (sound != null)
                {
                    owner.playSound?.Invoke(sound);
                    owner.barberStatus = "";
                }
                boy.EnableInClassList("creation-gender-selected", Style.Gender == 1);
                girl.EnableInClassList("creation-gender-selected", Style.Gender == 2);
                height.text = FFStyle.Caption(CreationCatalog.SizeLabel(Style.Height, true, Text));
                body.text = FFStyle.Caption(CreationCatalog.SizeLabel(Style.Body, false, Text));
                hair.text = FFStyle.Caption(Catalog.ChoiceLabel("hair", Style.Gender, Index("hair", Style.HairStyle), Text));
                face.text = FFStyle.Caption(Catalog.ChoiceLabel("face", Style.Gender, Index("face", Style.FaceStyle), Text));
                Style.EyeColor = ColorPalette.EyeColorForFace(Style.FaceStyle, Style.EyeColor, ref owner.barberSavedCustomEyeColor);
                eyeHeading.text = FFStyle.Caption(CreationCatalog.UsesEyeVariants(Style.FaceStyle)
                    ? Text("ui.character_create.eye_variant", "EYE VARIANT") : owner.BarberText("eye"));
                eyeCharge.text = eyeHeading.text;
                skinColors.Refresh(revealSelection);
                hairColors.Refresh(revealSelection);
                eyeColors.Refresh(revealSelection);
                if (owner.appearancePreview) owner.appearancePreview.ShowDraft(BarberPreview(owner.barberDraft), avatar);
                RefreshQuote();
                FFWidgets.FitTree(options);
            }

            public void RefreshQuote()
            {
                bool pending = owner.barberPending == ProtocolBarber.Result;
                bool editing = owner.barberPrices != null && !pending;
                shape.EnableInClassList("barber-hidden", owner.barberPrices?[0] == 0);
                options.SetEnabled(editing);
                mirror.SetEnabled(owner.appearancePreview && !pending);
                close.SetEnabled(!pending);
                total = 0;
                foreach (var item in costs.Values) item.row.AddToClassList("barber-hidden");
                if (owner.barberPrices != null)
                {
                    foreach (var charge in owner.Charges())
                    {
                        var item = costs[charge.field];
                        item.row.RemoveFromClassList("barber-hidden");
                        item.price.text = charge.price.ToString();
                        total += charge.price;
                    }
                }
                totalPrice.text = total.ToString();
                reset.SetEnabled(editing && (total > 0 || VoiceChanged));
                CheckPayment();
            }

            public void CheckPayment()
            {
                bool affordable = total <= owner.session.Snapshot.Taros;
                totalRow.EnableInClassList("barber-insufficient", !affordable);
                var preview = owner.appearancePreview;
                bool ready = preview && preview.DraftReady;
                bool enabled = (total > 0 || VoiceChanged) && affordable && ready &&
                    owner.barberPrices != null && owner.barberPending == 0;
                if (pay.enabledSelf != enabled) pay.SetEnabled(enabled);
                bool failed = !preview || !string.IsNullOrEmpty(preview.DraftError);
                status.text = failed && owner.barberPending == 0 ? owner.BarberText("unavailable") : owner.barberStatus;
            }

            void Pay()
            {
                CheckPayment();
                if (!pay.enabledInHierarchy || owner.barberView != this) return;
                owner.playSound?.Invoke("continue_01");
                if (VoiceChanged && !owner.Charges().Any())
                {
                    // This local-only edit has no receipt. Combined edits wait for the real one.
                    owner.previewCharacter.Voice = owner.barberDraft.Voice;
                    owner.barberCommitted?.Invoke();
                    owner.Windows.Close();
                    return;
                }
                owner.barberStatus = owner.BarberText("waiting");
                _ = owner.SendBarber(ProtocolBarber.Result, () => owner.travelClient.ConfirmBarberAsync(owner.barberDraft, owner.travelToken));
            }

            sealed class Palette
            {
                readonly BarberView view;
                readonly Func<int> selected;
                readonly Color[] colors;
                readonly List<TemplateContainer> cells;
                readonly Button[] swatches;
                readonly Button picker;
                readonly int pages;
                int page;

                public Palette(BarberView view, string field, string palette, Func<int> selected, Action<int> select)
                {
                    this.view = view;
                    this.selected = selected;
                    colors = view.Catalog.Palette(palette);
                    if (palette != "skin")
                    {
                        picker = FFView.RequireClass<Button>(view.options, "ff-picker-" + palette);
                        picker.clicked += () => view.Colors.Open(picker, view.owner.BarberText(field), selected(), value =>
                        {
                            select(value);
                            view.Present("select_color");
                        }, colors, value =>
                        {
                            var preview = view.owner.appearancePreview;
                            if (preview) preview.PreviewDraftColor(palette == "hair", value);
                        });
                    }
                    var root = FFView.RequireClass<VisualElement>(view.options, "barber-" + field);
                    cells = root.Query<TemplateContainer>(className: "barber-cell").ToList();
                    swatches = new Button[cells.Count];
                    pages = (colors.Length + cells.Count - 1) / cells.Count;
                    for (int i = 0; i < cells.Count; i++)
                    {
                        int offset = i;
                        var swatch = FFView.RequireClass<Button>(cells[i], "creation-swatch-color");
                        swatches[i] = swatch;
                        swatch.AddToClassList("barber-swatch");
                        swatch.clicked += () =>
                        {
                            select(page * cells.Count + offset + 1);
                            view.Present("select_color");
                        };
                    }
                    var previous = FFView.RequireClass<Button>(root, "barber-prev");
                    var next = FFView.RequireClass<Button>(root, "barber-next");
                    previous.EnableInClassList("creation-page-unavailable", pages <= 1);
                    next.EnableInClassList("creation-page-unavailable", pages <= 1);
                    previous.clicked += () => Turn(-1);
                    next.clicked += () => Turn(1);
                }

                void Turn(int delta)
                {
                    view.owner.playSound?.Invoke("button");
                    page = (page + pages + delta) % pages;
                    Refresh(false);
                }

                public void Refresh(bool revealSelection)
                {
                    int current = selected() - 1;
                    bool numbered = this == view.eyeColors && CreationCatalog.UsesEyeVariants(view.Style.FaceStyle);
                    if (picker != null)
                    {
                        picker.SetEnabled(!numbered);
                        var color = ColorPalette.Resolve(current + 1, colors);
                        ColorPalette.Preview(picker, view.Text("ui.common.palette", "PALETTE"), color);
                    }
                    if (revealSelection) page = Mathf.Clamp(current / cells.Count, 0, pages - 1);
                    for (int i = 0; i < cells.Count; i++)
                    {
                        int index = page * cells.Count + i;
                        cells[i].EnableInClassList("creation-swatch-unavailable", index >= colors.Length);
                        cells[i].EnableInClassList("creation-swatch-active", index == current);
                        if (index < colors.Length) FFWidgets.AppearanceSwatch(swatches[i], colors[index], index, numbered);
                    }
                }
            }
        }
    }

    public sealed partial class GameplayUiState
    {
        internal GameplayUiState WithBarber(int gender, byte[] data)
        {
            var equip = Equipment.ToArray();
            var items = Inventory.ToArray();
            int balance = Protocol0104.Read32(data, 4);
            if (balance < 0) throw new ProtocolException("Invalid barber balance.");
            for (int i = 0; i < 3; i++)
            {
                int slot = Protocol0104.Read32(data, 8 + 4 * i);
                if (slot == -1) continue;
                var item = ProtocolServices.Item(data, 20 + i * 12);
                if (slot < 0 || slot >= items.Length || items[slot].ItemId != 0 || item.ItemId <= 0 || equip[i+1].ItemId != item.ItemId || equip[i+1].ItemType != item.ItemType)
                    throw new ProtocolException("Invalid barber wardrobe destination.");
                items[slot] = new GameplayItemState(slot, item.ItemType, item.ItemId, item.Option, item.TimeLimit);
                equip[i + 1] = new GameplayItemState(i + 1, 0, 0, 0, 0);
            }
            var next = (GameplayUiState)MemberwiseClone();
            next.Gender = gender; next.Taros = balance;
            next.Equipment = Array.AsReadOnly(equip); next.Inventory = Array.AsReadOnly(items);
            return next;
        }
    }
    public sealed partial class GameplayUiSession
    {
        internal void AcceptBarber(GameplayUiState next) => Publish(next);
    }
}
