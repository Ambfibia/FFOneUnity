using FFOne.UI;
using FFOne.Content;
using NUnit.Framework;
using UnityEngine.TextCore.Text;
using UnityEngine.UIElements;

namespace FFOne.Tests
{
    public sealed class GameplayHudBindingTests
    {
        [TestCase(1024, 768)]
        [TestCase(800, 450)]
        [TestCase(1280, 720)]
        [TestCase(1920, 1080)]
        [TestCase(1280, 800)]
        [TestCase(1920, 1200)]
        [TestCase(3840, 2160)]
        public void ConversationFitsTheGreetingMenuAndLetterbox(int width, int height)
        {
            float scale = RetrobutionLayout.MissionScale(width, height);
            if (width * 9 >= height * 16)
                Assert.That(scale, Is.EqualTo(RetrobutionLayout.HudScale(height)).Within(.001f));
            float menuLeft = GameplayNpcMissionView.PanelCenter(width, scale) - 166 * scale;
            Assert.That(menuLeft, Is.GreaterThanOrEqualTo(width * .5f + (180 + 8) * scale - .01f));
            Assert.That(menuLeft + 332 * scale, Is.LessThanOrEqualTo(width - 8 * scale + .01f));
            Assert.That(471 * scale, Is.LessThan(height * .686f));
        }

        [Test]
        public void PlayerFrameUsesLocalizedLevelArtworkAndRestoresTheAcceptedEnglishFrame()
        {
            using var hud = new GameplayHudController(new VisualElement());
            var frame = hud.View.Q("hud-player-background");
            var english = frame.style.backgroundImage;
            Assert.That(english.value.texture, Is.Not.Null);
            Assert.That(english.value.texture, Is.EqualTo(ContentAssets.Load<UnityEngine.Texture2D>("ui/en/gameplay/player/character_info")));
            hud.SetLanguage("ru");
            Assert.That(frame.style.backgroundImage.value.texture,
                Is.EqualTo(ContentAssets.Load<UnityEngine.Texture2D>("ui/ru/gameplay/player/character_info")));
            hud.SetLanguage("en");
            Assert.That(frame.style.backgroundImage, Is.EqualTo(english));
        }

        [Test]
        public void NanoStaminaFillsOnlyTheTrackInsideItsFrame()
        {
            var root = new VisualElement();
            var status = new GameplayHudStatus(root, root, "test", "en");
            var fill = root.Q(className: "ff-active-nano-stamina");
            Assert.True(fill.parent.ClassListContains("ff-active-nano-track"));
            foreach (float fraction in new[] { -.1f, 0f, .35f, 1f, 1.1f })
            {
                status.BindNano(1, 1, fraction);
                Assert.That(fill.style.width.value.unit, Is.EqualTo(LengthUnit.Percent));
                Assert.That(fill.style.width.value.value, Is.EqualTo(100 * UnityEngine.Mathf.Clamp01(fraction)).Within(.01f));
            }
        }

        [Test]
        public void ExperienceBindingBeforePanelLayoutKeepsFiniteGeometryAndRejectsUnknownRatios()
        {
            var parent = new VisualElement();
            using var hud = new GameplayHudController(parent);
            hud.SetExperience(.75f);
            var fill = hud.View.Q("hud-exp-fill");
            Assert.That(fill.style.width.value.value, Is.EqualTo(0), "An unattached parent has no usable viewport width.");
            Assert.That(fill.style.visibility.value, Is.EqualTo(Visibility.Visible));
            hud.SetExperience(float.NaN);
            Assert.That(fill.style.visibility.value, Is.EqualTo(Visibility.Hidden));
            Assert.That(float.IsFinite(fill.style.width.value.value), Is.True);
            hud.SetExperience(float.PositiveInfinity);
            Assert.That(fill.style.visibility.value, Is.EqualTo(Visibility.Hidden));
        }

        [Test]
        public void PlayerLevelRetainsOriginalTwoDigitFormatAndNamesArePlainText()
        {
            var parent = new VisualElement();
            using var hud = new GameplayHudController(parent);
            hud.Bind(GameplayUiState.Empty);
            Assert.That(hud.View.Q<Label>("hud-level").text, Is.EqualTo("00"));
            Assert.That(hud.View.Q<Label>("hud-name").enableRichText, Is.False);
        }

        [Test]
        public void PlayerNameAndLevelUseTheSourceChaletLabelFont()
        {
            var parent = new VisualElement();
            using var hud = new GameplayHudController(parent);
            var chalet = ContentAssets.Load<FontAsset>("fonts/chaletbook-regular-sdf");
            Assert.That(chalet, Is.Not.Null, "The accepted HUD replacement font must be available before rendering.");
            foreach (string id in new[] { "hud-name", "hud-level" })
                Assert.That(hud.View.Q<Label>(id).style.unityFontDefinition.value.fontAsset, Is.EqualTo(chalet), id);
        }
    }
}
