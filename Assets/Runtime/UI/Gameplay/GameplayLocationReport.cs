using System;
using System.IO;
using System.Text;
using FFOne.World;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        const string LastReport = "FFOne.Admin.LastLocationReport";

        void BindLocationReport(VisualElement root, Action<string, bool> status)
        {
            TElement Find<TElement>(string role) where TElement : VisualElement =>
                FFView.RequireClass<TElement>(root, "ff-report-" + role);
            var open = Find<Button>("open");
            var here = Find<Button>("here");
            var back = Find<Button>("back");
            var save = Find<Button>("save");
            var text = Find<TextField>("text");
            var x = Find<TextField>("x");
            var y = Find<TextField>("y");
            var z = Find<TextField>("z");
            open.text = Find<Label>("title").text = T("ui.report.title");
            Find<Label>("description").text = T("ui.report.description");
            here.text = T("ui.report.here");
            save.text = T("ui.report.save");
            back.text = T("ui.prompt.cancel");
            text.SetValueWithoutNotify(PlayerPrefs.GetString(LastReport, ""));
            text.RegisterValueChangedCallback(evt => PlayerPrefs.SetString(LastReport, evt.newValue));
            open.clicked += () =>
            {
                if (!AdminAvailable) return;
                UseCurrentPosition();
                root.AddToClassList("ff-report-active");
                status("ToFix.txt", false);
                text.Focus();
            };
            here.clicked += UseCurrentPosition;
            back.clicked += Close;
            save.clicked += () =>
            {
                if (!AdminAvailable || Windows.Current != GameplayWindow.Admin) return;
                if (!int.TryParse(x.value, out int a) || !int.TryParse(y.value, out int b) ||
                    !int.TryParse(z.value, out int c) || string.IsNullOrWhiteSpace(text.value))
                {
                    status(T("ui.report.invalid"), true);
                    return;
                }
                try
                {
                    string path = Path.Combine(AdminOutputDirectory, "ToFix.txt");
                    string entry = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] map={session.Snapshot.MapNumber} X={a} Y={b} Z={c}" +
                        Environment.NewLine + text.value.Trim() + Environment.NewLine + Environment.NewLine;
                    File.AppendAllText(path, entry, Encoding.UTF8);
                    Close();
                    status(T("ui.report.saved"), false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    status(ex.Message, true);
                }
            };

            void Close()
            {
                root.RemoveFromClassList("ff-report-active");
                status("", false);
                open.Focus();
            }

            void UseCurrentPosition()
            {
                var point = WorldCoordinates.ToServer(locationDebugWorld && locationDebugWorld.Player
                    ? locationDebugWorld.Player.position : session.Snapshot.WorldPosition);
                x.value = point.x.ToString();
                y.value = point.y.ToString();
                z.value = point.z.ToString();
            }
        }
    }
}
