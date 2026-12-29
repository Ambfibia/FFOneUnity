#if UNITY_EDITOR || DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.Network;
using FFOne.World;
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
            var spawn = WorldCoordinates.ToServer(world.Player.position);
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
            async Task InfectedGround()
            {
                // map_09_06 uses a non-standard terrain mesh name. Cells (64,44)
                // and (65,44) have the same floor height and meet at X=4868 m.
                const int protection = 7, invulnerability = 20, landEffect = 4;
                var state = frontend.LiveState;
                var motor = world.Player.GetComponent<CharacterController>();
                int activeSlot = state.Snapshot.ActiveNanoSlot;
                bool added = false, removed = false;
                int ticks = 0;
                ProtocolFrame firstHit = null;
                void ObserveGround(NetworkEvent e)
                {
                    if (!e.IsShard || e.Kind != NetworkEventKind.Packet) return;
                    if (ProtocolBuff.TryUpdate(e.Frame, out var buff) && buff.Id == ProtocolBuff.Infection)
                    {
                        if (buff.Operation == 1 && buff.Source == landEffect) added = true;
                        if (buff.Operation == 2 && added) removed = true;
                    }
                    if (!ProtocolBuff.IsInfectionTick(e.Frame, state.Snapshot.PlayerId)) return;
                    ticks++;
                    firstHit ??= e.Frame;
                }
                async Task CrossBoundary(bool enter)
                {
                    var direction = Quaternion.Euler(0, -world.Heading, 0) * (enter ? Vector3.right : Vector3.left);
                    var stick = new Vector2(direction.x, direction.z);
                    InputSystem.QueueStateEvent(pad, new GamepadState { leftStick = stick });
                    bool crossed = await Until(() => enter ? world.Player.position.x >= 4869.2f : world.Player.position.x <= 4866.8f);
                    InputSystem.QueueStateEvent(pad, new GamepadState());
                    await Frames(2);
                    Check(crossed && NativePlayerMotor.IsGrounded(motor, world.Velocity.y) &&
                        Mathf.Abs(world.Player.position.y + 52.75f) < .5f,
                        enter ? "walked onto the infected terrain" : "walked back onto clean terrain");
                }
                try
                {
                    Check((frontend.Session.World.RawLoadData[112] & 4) == 0, "test account has GM invulnerability off");
                    await Go(486600, 325000, -5225);
                    if (activeSlot >= 0) await frontend.Session.ActivateNanoAsync(-1);
                    Check(await Until(() => state.Snapshot.ActiveNanoSlot < 0 && !world.Buffs.Has(protection) &&
                        !world.Buffs.Has(invulnerability) && state.Snapshot.Hp == state.Snapshot.MaxHp, 110),
                        "player is at full health without Nano, infection protection or temporary invulnerability");
                    Check(await Until(() => NativePlayerMotor.IsGrounded(motor, world.Velocity.y) &&
                        !world.PoisonContact && !world.Buffs.Has(ProtocolBuff.Infection), 5),
                        "safe approach has no local or server infection");
                    frontend.NetworkEventReceived += ObserveGround;
                    int hp = state.Snapshot.Hp;
                    await CrossBoundary(true);
                    Check(await Until(() => world.PoisonContact && added && firstHit != null, 5),
                        "ground contact caused a server LandEffect and infection tick for this player");
                    var payload = firstHit.Payload;
                    int damage = Protocol0104.Read32(payload, 24), after = Protocol0104.Read32(payload, 28);
                    Check(Protocol0104.Read32(payload, 20) == 0 && damage > 0 && after == hp - damage &&
                        state.Snapshot.Hp == after && world.Buffs.Has(ProtocolBuff.Infection),
                        $"unprotected infection damage {damage} reduced HUD health from {hp} to {after}");
                    await Snap("16-infected-ground");
                    await CrossBoundary(false);
                    Check(await Until(() => !world.PoisonContact && removed && !world.Buffs.Has(ProtocolBuff.Infection), 5),
                        "leaving the infected ground clears contact and the server removes infection");
                    int exitTicks = ticks, exitHp = state.Snapshot.Hp;
                    // Outlast a complete two-second server damage interval. Regeneration is allowed.
                    Check(!await Until(() => ticks != exitTicks || world.PoisonContact || state.Snapshot.Hp < exitHp, 2.5f),
                        "no further infection tick or HP loss on safe terrain");
                    await Snap("17-clean-ground");
                }
                finally
                {
                    frontend.NetworkEventReceived -= ObserveGround;
                    InputSystem.QueueStateEvent(pad, new GamepadState());
                    await Go(spawn.x, spawn.y, spawn.z);
                    if (activeSlot >= 0 && state.Snapshot.ActiveNanoSlot < 0)
                        await frontend.Session.ActivateNanoAsync(activeSlot);
                }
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
                var heading = Quaternion.Euler(0, world.Heading, 0);
                InputSystem.QueueStateEvent(pad, new GamepadState { leftStick = Vector2.down * .4f });
                Verify(await Until(() => Playing("walk") && Vector3.Dot(world.Player.forward, heading * Vector3.back) > .99f),
                    "a light backward stick tilt walks toward the camera outside combat");
                await Snap("01-walk");
                InputSystem.QueueStateEvent(pad, new GamepadState { leftStick = Vector2.up });
                Verify(await Until(() => Playing("run") && !Playing("walk")), "full tilt changes walk to run");
                InputSystem.QueueStateEvent(pad, new GamepadState());
                Keys(Key.LeftAlt, Key.W);
                Verify(await Until(() => Playing("walk") && !Playing("run")), "Alt and W select the walking motion");
                Keys();
                await Frames(3);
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
                var launchVelocity = world.Velocity;
                var launchFacing = world.Player.rotation;
                float launchHeading = world.Heading;
                Keys(Key.D);
                InputSystem.QueueStateEvent(pad, new GamepadState { rightStick = Vector2.right });
                await Frames(3);
                Keys();
                InputSystem.QueueStateEvent(pad, new GamepadState());
                Verify(world.UsingLauncher && Mathf.Abs(Mathf.DeltaAngle(launchHeading, world.Heading)) > .01f &&
                    Quaternion.Angle(launchFacing, world.Player.rotation) < .1f &&
                    world.Velocity.x == launchVelocity.x && world.Velocity.z == launchVelocity.z,
                    "right stick turns the camera and D cannot steer the shot or rotate the rider");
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
                await InfectedGround();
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
