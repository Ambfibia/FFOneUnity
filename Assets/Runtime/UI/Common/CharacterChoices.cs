using System;
using FFOne.Network;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    internal static class CharacterChoices
    {
        static AvatarVoice VoiceForGender(int gender) => gender == 1 ? AvatarVoice.Male : AvatarVoice.Female;

        internal static AvatarVoice CompatibleVoice(int gender, AvatarVoice selection) =>
            selection == VoiceForGender(gender) ? selection : AvatarVoice.Auto;

        internal static DropdownField Voice(VisualElement parent, Func<int> gender, AvatarVoice selection,
            Func<string, string, string> text, Action<AvatarVoice> changed)
        {
            var field = FFView.RequireClass<DropdownField>(parent, "ff-character-voice");
            BindMenuSize(field);
            field.label = FFStyle.Caption(text("ui.character_create.voice", "Voice"));
            SetVoiceChoices(field, gender(), selection, text);
            // Both genders use index 1 for the explicit voice, including when cycling with a gamepad.
            field.RegisterValueChangedCallback(_ => changed(field.index == 1 ? VoiceForGender(gender()) : AvatarVoice.Auto));
            return field;
        }

        internal static void SetVoiceChoices(DropdownField field, int gender, AvatarVoice selection,
            Func<string, string, string> text)
        {
            var voice = VoiceForGender(gender);
            field.choices = new()
            {
                text("ui.character_create.voice_auto", "Auto"),
                voice == AvatarVoice.Male ? text("ui.character_create.voice_male", "Male")
                    : text("ui.character_create.voice_female", "Female")
            };
            field.SetValueWithoutNotify(field.choices[selection == voice ? 1 : 0]);
        }

        // The current animation profile and the only available class are both Hero.
        internal static void Hero(DropdownField field, string caption, Func<string, string, string> text)
        {
            BindMenuSize(field);
            field.label = FFStyle.Caption(caption);
            field.choices = new() { text("ui.character_select.hero", "Hero") };
            field.SetValueWithoutNotify(field.choices[0]);
        }

        static void BindMenuSize(DropdownField field)
        {
            // Toolkit copies the field's font size to a panel-level menu, outside the scaled window.
            var input = FFView.RequireClass<VisualElement>(field, DropdownField.inputUssClassName);
            field.RegisterCallback<PointerDownEvent>(_ => SizeMenu(), TrickleDown.TrickleDown);
            field.RegisterCallback<NavigationSubmitEvent>(_ => SizeMenu(), TrickleDown.TrickleDown);

            void SizeMenu()
            {
                if (input.layout.height > 0)
                    field.style.fontSize = input.resolvedStyle.fontSize * input.worldBound.height / input.layout.height;
            }
        }
    }
}
