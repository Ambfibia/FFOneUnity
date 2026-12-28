using UnityEngine.UIElements;

namespace FFOne.UI
{
    [UxmlElement]
    public sealed partial class SettingsLocalizedLabel : Label
    {
        [UxmlAttribute("localization-key")]
        public string LocalizationKey { get; set; }
    }

    [UxmlElement]
    public sealed partial class SettingsLocalizedButton : Button
    {
        [UxmlAttribute("localization-key")]
        public string LocalizationKey { get; set; }
    }
}
