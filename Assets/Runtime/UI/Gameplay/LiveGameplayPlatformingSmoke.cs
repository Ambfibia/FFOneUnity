#if UNITY_EDITOR || DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FFOne.Content;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    public sealed partial class LiveGameplayPlayerSmoke
    {
        // Run in a focused standalone window so the capture includes the real UI Toolkit panel.
        async Task Platforming()
        {
            var world = frontend.LiveWorld;
            bool Ready() => Application.isFocused && world.IsReady && world.MovementEnabled && !world.InputBlocked;
            await Wait(Ready, "platforming client has focus and accepts gameplay input");
            await Frames(8);
            var animator = world.Player.GetComponentInChildren<NativePlayerAnimator>().Animator;
            var chat = FFView.RequireClass<VisualElement>(frontend.Root, "ff-chat-window");
            var hud = UiLayers.For(frontend.Root).Host(UiLayer.Hud);
            bool Sight() => frontend.Root.Q(className: "world-launcher") != null;
            bool HudVisible() => hud.resolvedStyle.display == DisplayStyle.Flex && hud.Contains(chat);
            var failures = new List<string>();
            var sounds = new List<string>();
            var audioController = FindAnyObjectByType<RetrobutionAudioController>();
            void Sound(string address)
            {
                string cue = Path.GetFileName(address);
                if (!cue.StartsWith("launcher_", StringComparison.Ordinal)) return;
                sounds.Add(cue);
                Debug.Log($"PLATFORMING played={address} t={Time.time:F2}");
            }
            void Verify(bool valid, string description)
            {
                if (valid) Check(true, description);
                else
                {
                    failures.Add(description);
                    Debug.LogWarning("PLATFORMING FAILED " + description);
                }
            }
            string[] Clips() => animator.GetCurrentAnimatorClipInfo(0).Concat(animator.GetNextAnimatorClipInfo(0))
                .Where(info => info.weight > .001f)
                .Select(info => NativePlayerAnimator.MotionName(info.clip)).ToArray();
            bool Playing(string motion) => Clips().Any(name => name.EndsWith(motion, StringComparison.OrdinalIgnoreCase));
            async Task Snap(string name)
            {
                await Awaitable.EndOfFrameAsync();
                var playing = FindObjectsByType<AudioSource>(FindObjectsInactive.Exclude)
                    .Where(source => source.isPlaying && source.clip).Select(source => source.clip.name).Distinct();
                Debug.Log($"PLATFORMING {name} p={world.Player.position:F3} v={world.Velocity:F2} aim={world.AimingLauncher} " +
                    $"gauge={world.LauncherGauge:F2} hud={HudVisible()} route={world.CurrentSlope.Route?.ObjectId ?? 0} " +
                    $"jump={world.Jumping} clips={string.Join(",", Clips())} sounds={string.Join(",", playing)}");
                var frame = ScreenCapture.CaptureScreenshotAsTexture();
                try { File.WriteAllBytes(Path.Combine(directory, name + ".png"), frame.EncodeToPNG()); }
                finally { Destroy(frame); }
            }
            async Task<bool> Until(Func<bool> condition, float seconds = 2)
            {
                float deadline = Time.realtimeSinceStartup + seconds;
                while (!condition() && Time.realtimeSinceStartup < deadline) await Task.Yield();
                return condition();
            }
            async Task Go(int x, int y, int z)
            {
                await frontend.LiveMoveTo(x, y, z);
                await Frames(4);
                await Wait(Ready, $"streamed world ready at {x}, {y}, {z}");
            }
            async Task Slide(string name, int x, int y, int z, int route)
            {
                world.SetServerPosition(x, y, z);
                bool entered = await Until(() => world.Sliding, 4);
                Verify(entered && world.CurrentSlope.Route.ObjectId == route, name + " lands on the intended slide");
                await Snap(name);
            }

            var keyboard = InputSystem.AddDevice<Keyboard>();
            var pad = InputSystem.AddDevice<Gamepad>();
            void Keys(params Key[] keys) => InputSystem.QueueStateEvent(keyboard, new KeyboardState(keys));
            async Task Tap(Key key)
            {
                Keys(key); await Frames(3); Keys(); await Frames(3);
            }
            async Task Button(GamepadButton button)
            {
                InputSystem.QueueStateEvent(pad, new GamepadState().WithButton(button));
                await Frames(3);
                InputSystem.QueueStateEvent(pad, new GamepadState());
                await Frames(3);
            }
            audioController.UiCuePlayed += Sound;
            try
            {
                InputSystem.QueueStateEvent(pad, new GamepadState());
                await Frames(4);
                await Snap("01-chat");
                Debug.Log($"PLATFORMING {Screen.width}x{Screen.height} chat={chat.worldBound} hud={hud.worldBound}");
                Verify(HudVisible() && chat.worldBound.height > 0 && Mathf.Abs(chat.worldBound.yMax - hud.worldBound.yMax) < 2,
                    "ordinary chat is aligned with the bottom of the HUD");
                await Go(733618, 132263, -5030);
                Check(await Until(() => world.HasLauncherTarget), "launcher in range");
                await Button(GamepadButton.South);
                Verify(world.AimingLauncher && world.LauncherGauge == 0, "releasing the boarding button does not fire");
                await Button(GamepadButton.East);
                Verify(!world.UsingLauncher && Ready() && HudVisible(), "gamepad cancel returns to gameplay");
                await Tap(Key.Z);
                await Snap("02-aim");
                Verify(world.AimingLauncher && world.LauncherGauge == 0 && Sight() && !HudVisible(),
                    "Z enters aim with an empty gauge and hides the whole HUD");
                await Tap(Key.Escape);
                await Snap("03-cancel");
                Verify(!world.UsingLauncher && !Sight() && HudVisible() && Ready(), "Esc restores HUD without opening a menu");
                sounds.Clear();
                await Tap(Key.Z);
                Keys(Key.Space, Key.W);
                bool charged = await Until(() => world.LauncherGauge >= 1, 5);
                await Snap("04-charge");
                Verify(charged && world.AimingLauncher && world.View.transform.forward.y > 0, "Space charges while W raises the barrel");
                Keys();
                await Until(() => !world.AimingLauncher);
                await Snap("05-fired");
                Verify(world.UsingLauncher && !world.AimingLauncher && world.Jumping && HudVisible() && !Sight(),
                    "Space release fires and restores HUD on the first flight frame");
                Verify(await Until(() => world.UsingLauncher && Playing("luncher")), "flight plays luncher");
                float launchSpeed = world.Velocity.y;
                await Until(() => !world.UsingLauncher || world.Velocity.y < launchSpeed - 4);
                Verify(world.UsingLauncher && Playing("luncher"), "launcher pose continues on the arc");
                await Snap("06-flight");
                Verify(sounds.SequenceEqual(new[] { "launcher_clickon", "launcher_startpower", "launcher_powerpulse",
                    "launcher_powerpulse", "launcher_stoppower", "launcher_firing" }),
                    "launcher pulses on start and reversal before the stop and firing cues");
                Verify(await Until(() => !world.UsingLauncher && !world.Jumping && !Playing("luncher"), 15),
                    "launcher returns to ground locomotion after flight");
                await Go(739240, 132565, -2959);
                foreach (int offset in new[] { -240, -200, 200, 240 })
                {
                    world.SetServerPosition(739240 + offset, 132565, -2959);
                    bool entered = await Until(() => world.Sliding, .85f);
                    await Snap("07-edge-" + offset);
                    Verify(!entered, $"Peach Creek side at {offset} cm does not start a slide");
                }
                await Slide("07-left", 739120, 132565, -2959, 46000000);
                await Slide("07-right", 739360, 132565, -2959, 46000000);
                await Slide("08-center", 739240, 132565, -2959, 46000000);
                Verify(await Until(() => Playing("slide") && world.Velocity.z > 5), "slide gains downhill speed");
                Keys(Key.Space);
                Verify(await Until(() => world.Jumping && !world.Sliding && Playing("jumpstart")), "Space alone starts the slide jump");
                await Until(() => !Playing("slide"));
                await Snap("09-jumpstart");
                Verify(await Until(() => world.Jumping && Playing("jump") && !Playing("jumpstart")), "airborne animation advances to jump");
                await Snap("10-jump");
                Keys();
                Verify(await Until(() => !world.Jumping && world.Sliding && Playing("slide") && !Playing("jump")), "landing resumes sliding");
                await Snap("11-landed");
                await Slide("12-lower", 739236, 134895, -3600, 46000000);
                await Go(749127, 81908, -3764);
                await Slide("13-curve-entry", 749127, 81908, -3764, 30000023);
                await Slide("14-curve-turn", 748605, 80580, -4126, 30000023);
                await Slide("14-bend-joint", 748663, 80597, -4115, 30000023);
                await Slide("14-lower-joint", 746390, 81086, -4564, 30000023);
                await Go(732011, 72522, -2350);
                await Slide("14-short-turn", 732011, 72522, -2350, 30000008);
                Verify(await Until(() => world.Sliding && world.Player.position.y < -26, 4),
                    "a neutral landing follows the turn down to the next section");
                await Slide("14-drop", 729392, 73344, -3110, 30000008);
                Verify(await Until(() => world.Sliding && world.Player.position.y < -34, 4),
                    "sliding continues across the downhill lip");
                await Slide("14-last-turn", 728987, 72501, -3450, 30000008);
                Verify(await Until(() => world.Sliding && world.Player.position.y < -37.5f, 4),
                    "a landing before the last sharp turn reaches the lower section");
                await Go(294182, 112239, -2318);
                await Slide("15-seam", 294182, 112239, -2318, 37000034);
                Check(failures.Count == 0, failures.Count == 0 ? "all platforming checks passed" : string.Join(", ", failures));
            }
            finally
            {
                audioController.UiCuePlayed -= Sound;
                InputSystem.RemoveDevice(pad);
                InputSystem.RemoveDevice(keyboard);
            }
        }
    }
}
#endif
