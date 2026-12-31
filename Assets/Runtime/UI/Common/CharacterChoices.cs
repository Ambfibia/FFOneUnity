using System;
using FFOne.Network;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    internal static class CharacterChoices
    {
        internal static DropdownField Voice(VisualElement parent, AvatarVoice selection,
            Func<string, string, string> text, Action<AvatarVoice> changed)
        {
            var field = FFView.RequireClass<DropdownField>(parent, "ff-character-voice");
            field.label = FFStyle.Caption(text("ui.character_create.voice", "Voice"));
            field.choices = new()
            {
                text("ui.character_create.voice_auto", "Auto"),
                text("ui.character_create.voice_male", "Male"),
                text("ui.character_create.voice_female", "Female")
            };
            field.SetValueWithoutNotify(field.choices[(int)selection]);
            field.RegisterValueChangedCallback(_ => changed((AvatarVoice)field.index));
            return field;
        }

        // The current animation profile and the only available class are both Hero.
        internal static void Hero(DropdownField field, string caption, Func<string, string, string> text)
        {
            field.label = FFStyle.Caption(caption);
            field.choices = new() { text("ui.character_select.hero", "Hero") };
            field.SetValueWithoutNotify(field.choices[0]);
        }
    }
}
