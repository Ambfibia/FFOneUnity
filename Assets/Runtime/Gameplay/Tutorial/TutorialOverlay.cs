using FFOne.Content;
using FFOne.UI;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace FFOne.Tutorial
{
    public sealed partial class TutorialController
    {
        bool locationCaption;
        TutorialOverlayView tutorialOverlay;

        void AttachTutorialOverlay(VisualElement parent)
        {
            tutorialOverlay = new TutorialOverlayView(this);
            UiLayers.For(parent).Add(tutorialOverlay.Root, UiLayer.Guide);
            tutorialOverlay.Refresh();
        }

        void DetachTutorialOverlay()
        {
            tutorialOverlay?.Root.RemoveFromHierarchy();
            tutorialOverlay = null;
        }

        void LateUpdate()
        {
            try { tutorialOverlay?.Refresh(); }
            catch (System.Exception error) { LastError = error.Message; Debug.LogException(error, this); Cleanup(); }
        }

        sealed class TutorialOverlayView
        {
            const int InstructionFontSize = 10;
            const string TutorialArt = "ui/en/gameplay/tutorial/";
            const string ViewAddress = "ui/views/Retrobution/GameplayHud";
            readonly TutorialController owner;
            internal VisualElement Root { get; }
            readonly VisualElement instructions, topBar, bottomBar, blackout, jumpKey;
            readonly Image hint, arrow, scenePicture, auxiliaryPicture, auxiliaryPointer;
            readonly Label instruction, instructionShadow, secondary, secondaryShadow;
            readonly Label location, locationShadow;
            readonly Dialogue scripted, voice;
            readonly Button skip;
            int hintChapter = -1, hintStep = -1;
            int conversationSpeaker;
            float conversationStart = float.NegativeInfinity;
            JToken displayedPicture;

            public TutorialOverlayView(TutorialController owner)
            {
                this.owner = owner;
                Root = FFView.InstantiateClass(ViewAddress, "tutorial-overlay");
                instructions = Role<VisualElement>("tutorial-instructions");
                hint = Role<Image>("tutorial-hint-image");
                arrow = Role<Image>("tutorial-hint-arrow");
                jumpKey = Role<VisualElement>("tutorial-localized-jump-key");
                var jumpArtwork = Texture("tut_jump");
                SetJumpStrip(jumpArtwork, 0, 0, 0, 298, 30);
                SetJumpStrip(jumpArtwork, 1, 0, 55, 298, 36);
                SetJumpStrip(jumpArtwork, 2, 0, 30, 30, 25);
                SetJumpStrip(jumpArtwork, 3, 265, 30, 33, 25);
                SetJumpStrip(jumpArtwork, 4, 140, 30, 1, 25);
                instructionShadow = Role<Label>("tutorial-instruction-shadow");
                instruction = Role<Label>("tutorial-instruction");
                topBar = Role<VisualElement>("tutorial-top-bar");
                bottomBar = Role<VisualElement>("tutorial-bottom-bar");
                if (owner.PanPlayer != null) Role<VisualElement>("tutorial-pan-host").Add(owner.PanPlayer.View);
                scenePicture = Role<Image>("tutorial-scene-picture");
                auxiliaryPicture = Role<Image>("tutorial-auxiliary-picture");
                auxiliaryPointer = Role<Image>("tutorial-auxiliary-pointer");
                secondaryShadow = Role<Label>("tutorial-secondary-instruction-shadow");
                secondary = Role<Label>("tutorial-secondary-instruction");
                locationShadow = Role<Label>("tutorial-location-shadow");
                location = Role<Label>("tutorial-location");
                scripted = new Dialogue(Role<VisualElement>("tutorial-scripted"));
                voice = new Dialogue(Role<VisualElement>("tutorial-voice"));
                blackout = Role<VisualElement>("tutorial-fade");
                skip = Role<Button>("tutorial-cinematic-skip");
                skip.clicked += () =>
                {
                    if (owner.IsCinematic && !owner.ExternalInputBlocked) owner.SkipScene();
                };
            }

            T Role<T>(string name) where T : VisualElement => FFView.RequireClass<T>(Root, name);

            void SetJumpStrip(Texture2D artwork, int index, float x, float y, float width, float height)
            {
                // Sample the original strips around the baked English label.
                var strip = Role<Image>("tutorial-jump-strip-" + index);
                strip.image = artwork;
                strip.uv = new Rect(x / 298, 1 - (y + height) / 91, width / 298, height / 91);
            }

            internal void Refresh()
            {
                bool ready = owner.IsReady && !owner.ending && Root.parent != null;
                Show(Root, ready);
                if (!ready) return;
                float width = Root.parent.resolvedStyle.width;
                float height = Root.parent.resolvedStyle.height;
                if (!float.IsFinite(width) || width <= 0) width = Screen.width;
                if (!float.IsFinite(height) || height <= 0) height = Screen.height;
                float scale = RetrobutionLayout.Scale(height);
                bool cinematic = owner.IsCinematic;
                bool showHints = !cinematic && owner.hiddenHud == 0 && owner.showComputressHints;
                Show(instructions, showHints);
                if (showHints) UpdateInstructions(width, height, scale);

                Show(topBar, owner.bars > 0);
                Show(bottomBar, owner.bars > 0);
                topBar.style.backgroundColor = bottomBar.style.backgroundColor = new Color(0, 0, 0, owner.bars);

                owner.PanPlayer?.Present(width, height);
                UpdatePicture(width, height, scale);
                UpdateAuxiliary(width, height, scale);
                UpdateSubtitles(width, height, scale);
                // Briefing and mission pages share a speaker. Only the camera
                // cut needs a reveal, and the warp sequence owns its own fade.
                int speaker = owner.TutorialWarpOpen ? 0 : owner.interacting;
                if (speaker != conversationSpeaker)
                {
                    conversationSpeaker = speaker;
                    conversationStart = Time.unscaledTime;
                }
                if (cinematic) conversationStart = float.NegativeInfinity;
                float opacity = Mathf.Max(owner.fade, ConversationCamera.FadeOpacity(Time.unscaledTime - conversationStart));
                Show(blackout, opacity > 0);
                blackout.style.opacity = opacity;
                Show(skip, cinematic);
                if (cinematic)
                {
                    float skipScale = FrontendLayout.CharacterScale(width, height);
                    skip.text = owner.Russian ? "Нажмите ПРОБЕЛ, чтобы пропустить." : "Press SPACE BAR to skip.";
                    skip.style.fontSize = Mathf.RoundToInt(12 * skipScale);
                    FFWidgets.Rect(skip, width / 2 - 250 * skipScale, 5 * skipScale, 500 * skipScale, 25 * skipScale);
                }
            }

            void UpdateInstructions(float width, float height, float scale)
            {
                var stage = owner.Stage;
                if (hintChapter != stage.Chapter || hintStep != stage.Step)
                {
                    hintChapter = stage.Chapter;
                    hintStep = stage.Step;
                    string name = stage.Chapter == 0 ? stage.Step switch
                    {
                        >= 3 and <= 6 => "tut_mouse",
                        7 or 9 or 10 => "tut_move_w",
                        8 => "tut_move_s",
                        11 => "tut_jump",
                        _ => null
                    } : stage.Chapter == 1 && stage.Step >= 2 && stage.Step <= 7 ? "tut_lmouse"
                        : stage.Chapter == 5 && stage.Step == 4 ? "tut_one"
                        : stage.Chapter == 5 && stage.Step == 6 ? "tut_rmouse" : null;
                    hint.image = Texture(name);
                    arrow.image = stage.Chapter == 0 ? Texture(stage.Step switch
                    {
                        3 => "tut_right", 4 => "tut_left", 5 => "tut_up", 6 => "tut_down", _ => null
                    }) : null;
                }
                bool showHint = hint.image && !owner.AuxiliaryOwnsHint;
                bool localizedJump = showHint && owner.Russian && hint.image.name == "tut_jump";
                Show(hint, showHint && !localizedJump);
                Show(jumpKey, localizedJump);
                Show(arrow, showHint && arrow.image);
                if (showHint)
                {
                    var rect = TutorialInstructionLayout.Illustration(hint.image.name, Size(hint.image), height, scale);
                    if (localizedJump) LayoutJumpKey(rect, scale);
                    else FFWidgets.Rect(hint, rect);
                    if (arrow.image) FFWidgets.Rect(arrow, TutorialInstructionLayout.Arrow(stage.Step, Size(arrow.image), rect, Time.time, scale));
                }
                string text = owner.instruction;
                if (stage.Chapter == 3 && stage.Step == 1 && Gamepad.current != null)
                    text = owner.Russian ? "Нажмите A или щёлкните по Номеру Два, чтобы поговорить."
                        : "Press A or click Numbuh Two to talk.";
                Caption(instruction, instructionShadow, text?.ToUpperInvariant(),
                    TutorialInstructionLayout.Text(width, height, owner.interacting != 0, scale), scale, InstructionFontSize);
            }

            void LayoutJumpKey(Rect rect, float scale)
            {
                jumpKey.style.left = rect.x;
                jumpKey.style.top = rect.y;
                jumpKey.style.scale = new Scale(new Vector3(scale, scale, 1));
            }

            void UpdatePicture(float width, float height, float scale)
            {
                var picture = owner.picture;
                if (!ReferenceEquals(displayedPicture, picture))
                {
                    displayedPicture = picture;
                    scenePicture.image = Texture((string)picture?["resource"]);
                }
                bool visible = scenePicture.image && owner.hiddenHud == 0 && owner.showComputressHints;
                Show(scenePicture, visible);
                if (!visible) return;

                // Both scripted cursors point at HUD elements which scale around a screen corner.
                if (owner.Stage.Scene == TutorialScene.BasicCombatB)
                {
                    FFWidgets.Rect(scenePicture, TutorialAuxiliaryGeometry.Rect(TutorialPointerAnchor.FusionMatter,
                        true, new Vector2(88, 69), (int)width, (int)height, Time.time, scale));
                    return;
                }
                if (owner.Stage.Scene == TutorialScene.InfectionC && owner.tutorialNanoHud != null)
                {
                    var portrait = owner.tutorialNanoHud.FirstPortrait;
                    var bounds = portrait.ChangeCoordinatesTo(scenePicture.parent, portrait.contentRect);
                    if (bounds.width <= 0 || !float.IsFinite(bounds.center.x)) { Show(scenePicture, false); return; }
                    var arrowSize = new Vector2(69, 88) * scale;
                    float gap = (15 - Mathf.Sin(Time.time * Mathf.PI * 4) * 10) * scale;
                    FFWidgets.Rect(scenePicture, new Rect(bounds.center.x - arrowSize.x / 2,
                        bounds.yMin - gap - arrowSize.y, arrowSize.x, arrowSize.y));
                    return;
                }
                var position = picture["position"]["args"];
                float x = Coordinate(position[0], width, height, scale);
                float y = Coordinate(position[1], width, height, scale);
                var size = Size(scenePicture.image) * scale;
                if ((int?)picture["legacy_pivot"] == 2) x -= size.x / 2;
                FFWidgets.Rect(scenePicture, new Rect(new Vector2(x, y), size));
            }

            void UpdateAuxiliary(float width, float height, float scale)
            {
                bool visible = owner.AuxiliaryPresentationVisible;
                auxiliaryPicture.image = owner.auxiliaryPicture;
                Show(auxiliaryPicture, visible && auxiliaryPicture.image);
                if (visible && auxiliaryPicture.image)
                    FFWidgets.Rect(auxiliaryPicture, TutorialAuxiliaryGeometry.Rect(owner.auxiliaryPictureAnchor, false,
                        PictureSize(auxiliaryPicture.image.name), (int)width, (int)height, Time.time, scale));
                UpdatePointer(visible, width, height, scale);
                Caption(secondary, secondaryShadow, visible ? owner.auxiliarySecondary?.ToUpperInvariant() : null,
                    TutorialInstructionLayout.Text(width, height, true, scale), scale, InstructionFontSize);
            }

            void UpdatePointer(bool auxiliaryVisible, float width, float height, float scale)
            {
                bool explainSymbol = owner.Stage.Chapter == 3 && owner.Stage.Step is 3 or 16 &&
                    owner.auxiliaryPointer && owner.auxiliaryPointerAnchor == TutorialPointerAnchor.Talk;
                // TalkNumTwo first points at the quest symbol, then switches to the
                // animated mission cursor anchored to the NPC window.
                bool missionPointer = auxiliaryVisible && owner.auxiliaryPointer && owner.auxiliaryPointerAnchor == TutorialPointerAnchor.Mission;
                var target = explainSymbol || missionPointer ? null : owner.tutorialWindowHintTarget ?? owner.TutorialTrackerHint;
                var direction = owner.tutorialWindowHintDirection;
                bool health = owner.Stage.Chapter == 1 && owner.Stage.Step is 4 or 7;
                if (health)
                {
                    target = owner.Stage.Step == 4 ? owner.tutorialTargetHud?.HealthHint : owner.tutorialHud?.HealthHint;
                    direction = TutorialPointerDirection.Up;
                }
                if (owner.Stage.Chapter == 5 && owner.Stage.Step == 4 && !owner.nanoActive &&
                    !owner.mainMenu && !owner.journal && owner.interacting == 0)
                {
                    target = owner.tutorialNanoHud?.FirstPortrait;
                    direction = TutorialPointerDirection.Down;
                }
                bool hasTarget = target?.panel != null && target.resolvedStyle.display != DisplayStyle.None;
                auxiliaryPointer.image = null;
                if (!owner.IsCinematic && owner.hiddenHud == 0 && owner.showComputressHints)
                {
                    Rect bounds;
                    if (hasTarget && target.worldBound.width > 0 && target.worldBound.height > 0)
                    {
                        var topLeft = Root.WorldToLocal(target.worldBound.min);
                        var bottomRight = Root.WorldToLocal(target.worldBound.max);
                        float gap = (10 + 4 * Mathf.Sin(Time.unscaledTime * Mathf.PI * 4)) * scale;
                        // Wide glyphs in localized labels can extend beyond the measured text box.
                        if (target is Label && direction == TutorialPointerDirection.Left)
                            bottomRight.x += Mathf.Min(bottomRight.y - topLeft.y, 24 * scale);
                        if (health && owner.Stage.Step == 4) bottomRight.y = topLeft.y + 38 * scale;
                        if (health && owner.Stage.Step == 7) bottomRight.y += 15 * scale;
                        // Choose the side using the full excursion, so the pointer cannot
                        // alternate sides as its gap oscillates near a screen edge.
                        var extent = TargetPointerRect(direction, topLeft, bottomRight, 14 * scale, scale);
                        bool clipped = direction is TutorialPointerDirection.Left or TutorialPointerDirection.Right
                            ? extent.xMin < 0 || extent.xMax > width : extent.yMin < 0 || extent.yMax > height;
                        if (clipped)
                        {
                            direction = direction switch
                            {
                                TutorialPointerDirection.Left => TutorialPointerDirection.Right,
                                TutorialPointerDirection.Up => TutorialPointerDirection.Down,
                                TutorialPointerDirection.Down => TutorialPointerDirection.Up,
                                _ => TutorialPointerDirection.Left
                            };
                        }
                        bounds = TargetPointerRect(direction, topLeft, bottomRight, gap, scale);
                        auxiliaryPointer.image = Texture(direction switch
                        {
                            TutorialPointerDirection.Left => "tut_left",
                            TutorialPointerDirection.Up => "tut_up",
                            TutorialPointerDirection.Down => "tut_down",
                            _ => "tut_right"
                        });
                    }
                    else if ((explainSymbol || owner.Stage.Chapter == 3 && owner.Stage.Step is 1 or 14 && owner.interacting == 0) &&
                        !owner.mainMenu && !owner.journal && owner.missionSymbol && owner.ViewCamera)
                    {
                        var point = owner.ViewCamera.WorldToViewportPoint(owner.MissionSymbolCenter);
                        bounds = default;
                        if (point.z > 0 && point.x is > 0 and < 1 && point.y is > 0 and < 1)
                        {
                            var center = new Vector2(point.x * width, (1 - point.y) * height);
                            direction = center.x < 118 * scale ? TutorialPointerDirection.Left : TutorialPointerDirection.Right;
                            var extent = new Vector2(8, 8) * scale;
                            bounds = TargetPointerRect(direction, center - extent, center + extent, 14 * scale, scale);
                            auxiliaryPointer.image = Texture(direction == TutorialPointerDirection.Left ? "tut_left" : "tut_right");
                        }
                    }
                    else
                    {
                        auxiliaryPointer.image = auxiliaryVisible ? owner.auxiliaryPointer : null;
                        if (missionPointer)
                            scale = RetrobutionLayout.TutorialMenuScale(width, height, RetrobutionLayout.MissionPanelWidth);
                        bounds = auxiliaryPointer.image
                            ? TutorialAuxiliaryGeometry.Rect(owner.auxiliaryPointerAnchor, true, new Vector2(88, 69), (int)width, (int)height, Time.time, scale)
                            : default;
                    }
                    bounds.x = Mathf.Clamp(bounds.x, 0, Mathf.Max(0, width - bounds.width));
                    bounds.y = Mathf.Clamp(bounds.y, 0, Mathf.Max(0, height - bounds.height));
                    if (auxiliaryPointer.image) FFWidgets.Rect(auxiliaryPointer, bounds);
                }
                Show(auxiliaryPointer, auxiliaryPointer.image);
            }

            static Rect TargetPointerRect(TutorialPointerDirection direction, Vector2 topLeft, Vector2 bottomRight, float gap, float scale)
            {
                var size = (direction is TutorialPointerDirection.Up or TutorialPointerDirection.Down
                    ? new Vector2(69, 88) : new Vector2(88, 69)) * scale;
                var center = (topLeft + bottomRight - size) / 2;
                var position = direction switch
                {
                    TutorialPointerDirection.Left => new Vector2(bottomRight.x + gap, center.y),
                    TutorialPointerDirection.Up => new Vector2(center.x, bottomRight.y + gap),
                    TutorialPointerDirection.Down => new Vector2(center.x, topLeft.y - gap - size.y),
                    _ => new Vector2(topLeft.x - gap - size.x, center.y)
                };
                return new Rect(position, size);
            }

            void UpdateSubtitles(float width, float height, float scale)
            {
                string text = null;
                if (owner.IsCinematic && !string.IsNullOrEmpty(owner.subtitle) && (owner.locationCaption || owner.bars > .9f))
                {
                    text = DexterShipTimeline.NormalizeSubtitle(owner.subtitle);
                    if (owner.subtitleCharacters < text.Length) text = text.Substring(0, owner.subtitleCharacters);
                }
                float barTop = height * (1 - DexterShipTimeline.BlackBarRatio);
                var locationRect = new Rect(50 * scale, barTop - 100 * scale, 200 * scale, 100 * scale);
                Caption(location, locationShadow, owner.locationCaption ? text : null, locationRect, scale, 14, owner.subtitleOpacity > .9f);
                location.style.opacity = owner.subtitleOpacity;
                FFWidgets.Padding(location, 10 * scale, 6 * scale, 4 * scale, 6 * scale);
                FFWidgets.Padding(locationShadow, 10 * scale, 6 * scale, 4 * scale, 6 * scale);

                Rect bounds = TutorialInstructionLayout.Dialogue(width, height, scale);
                scripted.Present(owner.locationCaption ? null : text, bounds, scale, owner.subtitleOpacity);
                voice.Present(owner.VoiceSubtitleVisible ? DexterShipTimeline.NormalizeSubtitle(owner.VoiceSubtitleText) : null, bounds, scale, 1);
            }

            static float Coordinate(JToken value, float width, float height, float scale)
            {
                float amount = (float)value["args"][0] * scale;
                return (string)value["type"] switch { "WidthMinus" => width - amount, "HeightMinus" => height - amount, _ => amount };
            }

            static void Caption(Label label, Label shadow, string text, Rect rect, float scale, int size, bool drawShadow = true)
            {
                bool visible = !string.IsNullOrEmpty(text);
                Show(label, visible);
                Show(shadow, visible && drawShadow);
                if (!visible) return;
                label.text = shadow.text = text;
                label.style.fontSize = shadow.style.fontSize = Mathf.RoundToInt(size * scale);
                FFWidgets.Rect(label, rect);
                rect.position += Vector2.one * scale;
                FFWidgets.Rect(shadow, rect);
            }

            static Texture2D Texture(string name) => name == null ? null : ContentAssets.Load<Texture2D>(TutorialArt + name);
            static Vector2 Size(Texture texture) => new(texture.width, texture.height);
            static void Show(VisualElement element, bool show) => element.EnableInClassList("ui-suppressed", !show);

            sealed class Dialogue
            {
                readonly VisualElement area;
                readonly Label speaker, body;
                string previousText;
                bool hasSpeaker;

                internal Dialogue(VisualElement area)
                {
                    this.area = area;
                    speaker = FFView.RequireClass<Label>(area, "tutorial-dialogue-speaker");
                    body = FFView.RequireClass<Label>(area, "tutorial-dialogue-body");
                }

                internal void Present(string text, Rect bounds, float scale, float alpha)
                {
                    Show(area, !string.IsNullOrEmpty(text));
                    if (string.IsNullOrEmpty(text)) return;
                    if (text != previousText)
                    {
                        previousText = text;
                        int separator = text.IndexOf(':');
                        hasSpeaker = separator >= 0 && separator < 40;
                        speaker.text = hasSpeaker ? text.Substring(0, separator + 1) : "";
                        body.text = hasSpeaker ? text.Substring(separator + 1).TrimStart() : text;
                    }
                    float offset = hasSpeaker ? 22 * scale : 0;
                    Show(speaker, hasSpeaker);
                    speaker.style.fontSize = Mathf.RoundToInt(12 * scale);
                    body.style.fontSize = Mathf.RoundToInt(14 * scale);
                    area.style.opacity = alpha;
                    FFWidgets.Rect(area, bounds);
                    FFWidgets.Rect(speaker, 0, 0, bounds.width, offset);
                    FFWidgets.Rect(body, 0, offset, bounds.width, Mathf.Max(0, bounds.height - offset));
                }
            }
        }
    }

    public static class TutorialInstructionLayout
    {
        public static Rect Dialogue(float width, float height, float scale)
        {
            // Same accepted screen-space dialogue width as the ship scene; keep
            // the text scale independent so wide/high-resolution views still wrap.
            float margin = width * .1977848f;
            float barHeight = height * DexterShipTimeline.BlackBarRatio;
            return new Rect(margin, height - barHeight, width - margin * 2, barHeight);
        }
        public static Rect Text(float width, float height, bool secondary, float scale)
        {
            float y = secondary ? 0 : (int)height / 4;
            // Keep the top at the screen anchor. Only the line box is in logical pixels.
            return new Rect(0, y, width, 60 * scale);
        }

        public static Rect Illustration(string resource, Vector2 size, float height, float scale)
        {
            float x = resource == "tut_jump" ? 0 : resource == "tut_mouse" ? 112 : 80;
            float bottom = resource switch {
                "tut_one" => 250, "tut_jump" => 290, "tut_mouse" => 420,
                _ => resource.StartsWith("tut_move") ? 330 : 350
            };
            return Scaled(new Rect(new Vector2(x, height - bottom), size), new Vector2(0, height), scale);
        }

        public static Rect Arrow(int step, Vector2 size, Rect mouse, float time, float scale)
        {
            size *= scale;
            float gap = (11 + Mathf.Sin(time * Mathf.PI * 4) * 6) * scale;
            float sideY = mouse.yMax - size.y - 4 * scale;
            Vector2 position = step switch {
                3 => new Vector2(mouse.xMax + gap, sideY),
                4 => new Vector2(mouse.xMin - gap - size.x, sideY),
                5 => new Vector2(mouse.center.x - size.x / 2, mouse.yMin - gap - size.y),
                6 => new Vector2(mouse.center.x - size.x / 2, mouse.yMax + gap),
                _ => Vector2.zero
            };
            return new Rect(position, size);
        }

        static Rect Scaled(Rect rect, Vector2 pivot, float scale) => new(pivot + (rect.position - pivot) * scale, rect.size * scale);
    }
}
