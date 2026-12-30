using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Callbacks;
using UnityEngine.Rendering;

namespace FFOne.Editor.Integration
{
    static class WindowsPlayerLaunch
    {
        // Graphics API selection happens before the first managed callback. Keep the
        // alternative launch next to the player so it also works on the first run.
        [PostProcessBuild]
        static void CopyVulkanLauncher(BuildTarget target, string path)
        {
            if (target != BuildTarget.StandaloneWindows64 || Path.GetFileName(path) != "FFOne.exe" ||
                !PlayerSettings.GetGraphicsAPIs(target).Contains(GraphicsDeviceType.Vulkan)) return;

            const string launcher = "FFOne-Vulkan.cmd";
            File.Copy(Path.Combine("Tools", "Windows", launcher), Path.Combine(Path.GetDirectoryName(path), launcher), true);
        }
    }
}
