using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using FFOne.Content;
using FFOne.Network;
using FFOne.Tutorial;
using FFOne.UI;
using FFOne.World;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.LowLevel;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace FFOne.Tests
{
    public sealed class LegacyGameplayCameraInputTests
    {
        [Test]
        public void SharedCameraProfileHonoursCurrentWorldPermissions()
        {
            var settings = new SettingsPreferences();
            settings.Set("camera.dialogue", 1);
            settings.Set("camera.shoulder_x", -50);
            settings.Set("camera.secret", true);
            settings.Set("camera.fov", 75);
            settings.Set("camera.combat_focus", true);
            settings.Apply();
            var input = new LegacyGameplayCameraInput();
            input.Configure(settings, ChatCommandCatalog.Developer);
            Assert.That(input.Secret, Is.True);
            Assert.That(input.NpcDialogueLook, Is.False);
            Assert.That(input.Fov, Is.EqualTo(45));
            Assert.That(input.CombatFocus, Is.False);
            Assert.That(input.Dialogue, Is.EqualTo(DialogueCameraMode.Stationary));
            Assert.That(input.Shoulder.x, Is.EqualTo(-.5f));
            input.Configure(settings, ChatCommandCatalog.Developer + 1);
            Assert.That(input.Secret, Is.False);
            Assert.That(input.NpcDialogueLook, Is.True);
            Assert.That(input.Fov, Is.EqualTo(75));
            Assert.That(input.CombatFocus, Is.True);
            Assert.That(input.Dialogue, Is.EqualTo(DialogueCameraMode.Shoulder));
            Assert.That(input.Shoulder.x, Is.EqualTo(.45f));
            input.Configure(settings, -1);
            Assert.That(input.Secret, Is.False);
            input.Configure(settings);
            Assert.That(input.Secret, Is.False);
        }

        [Test]
        public void EitherShiftReleasesOnlyTheAdminCameraAndIgnoresMouseZoom()
        {
            var camera = new LegacyGameplayCameraInput();
            var prefs = new SettingsPreferences();
            var keys = InputSystem.AddDevice<Keyboard>();
            var mouse = InputSystem.AddDevice<Mouse>();
            var zoom = GameplayInput.Map.FindAction("ZoomIn", true);
            bool enabled = zoom.enabled;
            try
            {
                zoom.Enable();
                foreach (var key in new[] { Key.LeftShift, Key.RightShift })
                {
                    camera.Configure(prefs, ChatCommandCatalog.Developer);
                    InputState.Change(keys, new KeyboardState(key));
                    InputState.Change(mouse.scroll, Vector2.up);
                    Assert.True(camera.AdminCursor);
                    Assert.False(camera.Capture(true));
                    Assert.That(camera.UpdateDistance(5, 1), Is.EqualTo(5));
                    InputState.Change(keys, new KeyboardState());
                    Assert.False(camera.AdminCursor);
                    InputState.Change(keys, new KeyboardState(key));
                    camera.Configure(prefs, ChatCommandCatalog.Developer + 1);
                    Assert.False(camera.AdminCursor);
                    camera.Configure(prefs);
                    Assert.False(camera.AdminCursor);
                }
            }
            finally
            {
                if (!enabled) zoom.Disable();
                InputSystem.RemoveDevice(mouse);
                InputSystem.RemoveDevice(keys);
            }
        }

        [Test]
        public void IsometricViewTurnsOncePerFlickAndConversationPreservesHeading()
        {
            var player = new GameObject("Character");
            var view = new GameObject("Isometric view").AddComponent<Camera>();
            try
            {
                var iso = new IsometricCamera();
                iso.Turn(0, .8f);
                iso.Turn(0, .8f);
                Assert.That(iso.TargetYaw, Is.EqualTo(75));
                Assert.That(iso.TurnYaw(0), Is.EqualTo(45));
                Assert.That(iso.TurnYaw(.08f), Is.EqualTo(60).Within(.001f));
                Assert.That(iso.TurnYaw(.16f), Is.EqualTo(75));
                iso.Turn(0, 0);
                iso.Turn(0, .8f);
                iso.Turn(-1, 0);
                Assert.That(iso.TargetYaw, Is.EqualTo(75));
                WorldCameraProjection.Apply(view);
                IsometricCamera.SetProjection(view, true);
                iso.Frame(view, player.transform, false, 1);
                Assert.That(view.orthographic, Is.True);
                var from = view.transform.position;
                var rotation = view.transform.rotation;
                float size = view.orthographicSize;
                iso.Frame(view, player.transform, true, .01f);
                Assert.That(Vector3.Distance(from, view.transform.position), Is.InRange(.01f, 1.99f));
                iso.Frame(view, player.transform, true, 1);
                Assert.That(Vector3.Distance(from, view.transform.position), Is.EqualTo(2).Within(.0001f));
                Assert.That(view.orthographicSize, Is.LessThan(size));
                Assert.That(view.transform.rotation, Is.EqualTo(rotation));
                iso.Frame(view, player.transform, false, 1);
                Assert.That(Vector3.Distance(from, view.transform.position), Is.LessThan(.0001f));
                IsometricCamera.SetProjection(view, false);
                Assert.That(view.orthographic, Is.False);
                iso.Reset();
                iso.Turn(-1, 0);
                iso.Turn(-1, 0);
                Assert.That(iso.TargetYaw, Is.EqualTo(345));
                Assert.That(iso.TurnYaw(.08f), Is.EqualTo(15).Within(.001f));
                Assert.That(iso.TurnYaw(.16f), Is.EqualTo(345));
            }
            finally
            {
                Object.DestroyImmediate(view.gameObject);
                Object.DestroyImmediate(player);
            }
        }

        [Test]
        public void IsometricInputFollowsTheCursorOnEntryAndReservesModifiedSticksForTurning()
        {
            var map = GameplayInput.Map;
            bool wasEnabled = map.enabled;
            var mouse = InputSystem.AddDevice<Mouse>();
            var pad = InputSystem.AddDevice<Gamepad>();
            var keys = InputSystem.AddDevice<Keyboard>();
            var player = new GameObject("Character").transform;
            var view = new GameObject("Camera").AddComponent<Camera>();
            try
            {
                map.Enable();
                var iso = new IsometricCamera();
                view.pixelRect = new Rect(30, 20, 800, 600);
                view.transform.rotation = Quaternion.Euler(0, 180, 0);
                void Read()
                {
                    var move = GameplayInput.Movement(isometric: true);
                    iso.ReadInput(view, player, .016f, true, true, false, new Vector2(move.side, move.forward));
                }
                void Pad(GamepadState state)
                {
                    InputSystem.QueueStateEvent(pad, state);
                    InputSystem.Update();
                }
                Pad(default);
                InputState.Change(mouse.position, view.pixelRect.center + new Vector2(180, 100));
                Read();
                IsometricCamera.SetProjection(view, true);
                iso.Frame(view, player, false, 1);
                var projected = (Vector2)view.WorldToScreenPoint(player.position + .85f * Vector3.up + player.forward);
                Assert.That(Vector2.Angle(projected - view.pixelRect.center, new Vector2(180, 100)), Is.LessThan(.1f));

                Pad(new GamepadState { rightStick = Vector2.left, leftStick = Vector2.up });
                Read();
                Assert.False(iso.UsesCursor);
                Assert.That(Mathf.DeltaAngle(player.eulerAngles.y, -45), Is.EqualTo(0).Within(.01f));
                Assert.AreEqual(1, GameplayInput.Movement(isometric: true).forward);
                Pad(new GamepadState { leftStick = new Vector2(.5f, -.5f) });
                Read();
                Assert.False(iso.UsesCursor);
                Assert.That(Mathf.DeltaAngle(player.eulerAngles.y, 180), Is.EqualTo(0).Within(.01f));
                Pad(default);
                Read();
                Assert.That(Mathf.DeltaAngle(player.eulerAngles.y, 180), Is.EqualTo(0).Within(.01f));
                Pad(new GamepadState(GamepadButton.LeftShoulder) { leftStick = new Vector2(.9f, .4f) });
                Read();
                Read();
                Assert.AreEqual(75, iso.TargetYaw);
                Assert.That(Mathf.DeltaAngle(player.eulerAngles.y, 180), Is.EqualTo(0).Within(.01f));
                Assert.AreEqual((0f, 0f, false), GameplayInput.Movement(isometric: true));
                InputState.Change(keys, new KeyboardState(Key.A));
                Assert.AreEqual((-1f, 0f, false), GameplayInput.Movement(isometric: true));
                Read();
                Assert.That(Mathf.DeltaAngle(player.eulerAngles.y, iso.Yaw - 90), Is.EqualTo(0).Within(.01f));
                Pad(default);
                InputState.Change(mouse.delta, Vector2.right);
                InputState.Change(mouse.position, view.pixelRect.center + Vector2.right * 100);
                InputState.Change(mouse.scroll, Vector2.up * 2400);
                Read();
                Assert.True(iso.UsesCursor);
                Assert.That(Mathf.DeltaAngle(player.eulerAngles.y, iso.Yaw + 90), Is.EqualTo(0).Within(.01f));
                InputState.Change(mouse.delta, Vector2.zero);
                Read();
                Assert.False(iso.UsesCursor);
                Assert.That(Mathf.DeltaAngle(player.eulerAngles.y, iso.Yaw - 90), Is.EqualTo(0).Within(.01f));
                iso.Frame(view, player, false, 1);
                var origin = player.position + Vector3.up * .85f;
                Assert.That(Vector3.Distance(origin, view.transform.position),
                    Is.EqualTo(LegacyGameplayCameraInput.InitialDistance).Within(.001f));
            }
            finally
            {
                if (!wasEnabled) map.Disable();
                InputSystem.RemoveDevice(keys);
                InputSystem.RemoveDevice(pad);
                InputSystem.RemoveDevice(mouse);
                Object.DestroyImmediate(view.gameObject);
                Object.DestroyImmediate(player.gameObject);
            }
        }

        [Test]
        public void IsometricTalkUsesOneMetreInAnyDirectionAndManualLockOnlyChangesTheShot()
        {
            var root = new GameObject("Isometric targets");
            try
            {
                root.transform.position = new Vector3(-8000, 8000, -8000);
                var world = root.AddComponent<NetworkWorldController>();
                var replicas = root.AddComponent<NetworkWorldEntities>();
                var player = root.transform;
                var view = new GameObject("Camera").AddComponent<Camera>();
                view.transform.SetParent(player, false);
                var type = typeof(NetworkWorldController);
                type.GetProperty(nameof(world.Player)).SetValue(world, player);
                type.GetProperty(nameof(world.View)).SetValue(world, view);
                type.GetProperty(nameof(world.Replicas)).SetValue(world, replicas);
                var preferences = new SettingsPreferences();
                preferences.Set("camera.secret", true);
                preferences.Apply();
                world.ConfigureCamera(preferences, ChatCommandCatalog.Developer);
                world.ResolveCameraFrame();
                var rotation = view.transform.rotation;
                var actors = (Dictionary<(WorldEntityKind, int), NetworkEntityView>)typeof(NetworkWorldEntities)
                    .GetField("views", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(replicas);
                NetworkEntityView Actor(int id, int team, Vector3 offset)
                {
                    var actor = new GameObject("Actor").AddComponent<NetworkEntityView>();
                    actor.transform.SetParent(player, false);
                    actor.transform.localPosition = offset;
                    actor.Entity = new WorldEntity { Kind = WorldEntityKind.Npc, Id = id, Hp = 1 };
                    actor.Definition = new WorldNpcDefinition { Team = team, Height = 2, Radius = .3f };
                    actors.Add((WorldEntityKind.Npc, id), actor);
                    return actor;
                }
                var npc = Actor(1, 1, Vector3.back);
                Assert.AreSame(npc, world.Target());
                npc.transform.localPosition = Vector3.back * 1.01f;
                Assert.IsNull(world.Target());
                var enemy = Actor(2, 2, Vector3.left * 2);
                Assert.AreSame(enemy, world.Target(out _, out var selection));
                Assert.AreSame(enemy, selection.Primary);
                world.ToggleCameraFocus(enemy);
                npc.transform.localPosition = Vector3.back * .5f;
                Assert.AreSame(enemy, world.Target());
                Assert.AreEqual(rotation, view.transform.rotation);
                Assert.AreEqual(Quaternion.identity, player.rotation);
                world.ToggleCameraFocus(enemy);
                Assert.AreSame(npc, world.Target());
                npc.Entity.Interactable = false;
                Assert.AreSame(enemy, world.Target());
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void DetachedFlightUsesHorizontalHeadingAndBoostWithoutTurningThePlayer()
        {
            var root = new GameObject("Camera flight");
            try
            {
                var world = root.AddComponent<NetworkWorldController>();
                var player = root.transform;
                player.rotation = Quaternion.Euler(0, 25, 0);
                var view = new GameObject("Eye").AddComponent<Camera>();
                view.transform.SetParent(player, false);
                view.transform.rotation = Quaternion.identity;
                typeof(NetworkWorldController).GetProperty(nameof(world.View)).SetValue(world, view);
                typeof(NetworkWorldController).GetProperty(nameof(world.Player)).SetValue(world, player);
                world.MovementEnabled = true;
                world.ConfigureCamera(new SettingsPreferences(), ChatCommandCatalog.Developer);
                float timeScale = Time.timeScale;
                Assert.True(world.TryEnterDetachedCamera(false));
                Assert.False(world.TryEnterDetachedCamera(true));
                int moves = 0;
                world.Moved += (_, _) => moves++;
                NetworkWorldController.FlyCamera(view.transform, new Vector2(90, 45), Vector3.forward, false, .1f);
                world.ResolveCameraFrame();
                Assert.That(Vector3.Distance(view.transform.position, Vector3.right * .8f), Is.LessThan(.001f));
                NetworkWorldController.FlyCamera(view.transform, Vector2.zero, Vector3.down, true, .1f);
                Assert.That(view.transform.position.y, Is.EqualTo(-3.2f).Within(.001f));
                Assert.That(player.eulerAngles.y, Is.EqualTo(25).Within(.001f));
                Assert.AreEqual(Vector3.zero, player.position);
                Assert.AreEqual(0, moves);
                Assert.AreEqual(timeScale, Time.timeScale);
                world.ExitDetachedCamera();
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void PhotoFreezesPresentationWhileInterestAdvancesAndRestoresTimeOnDeath()
        {
            var root = new GameObject("Photo");
            float scale = Time.timeScale;
            try
            {
                var world = root.AddComponent<NetworkWorldController>();
                var eye = root.AddComponent<Camera>();
                var replicas = root.AddComponent<NetworkWorldEntities>();
                typeof(NetworkWorldController).GetProperty(nameof(world.View)).SetValue(world, eye);
                typeof(NetworkWorldController).GetProperty(nameof(world.Player)).SetValue(world, root.transform);
                typeof(NetworkWorldController).GetProperty(nameof(world.Replicas)).SetValue(world, replicas);
                world.MovementEnabled = true;
                world.ConfigureCamera(new SettingsPreferences(), 100);
                Assert.False(world.TryEnterDetachedCamera(false));
                replicas.Begin(7, null);
                // A location marker uses the same movement session without loading a model.
                void Enter(int id) => replicas.Receive(new ProtocolFrame(ProtocolWorld.NpcEnter,
                    ProtocolTravel.Words(id, 686, 1, 0, 100, 200, 300, 0, 0)));
                Enter(1);
                Enter(2);
                var actor = replicas.FindNpc(1);
                var start = actor.transform.position;
                Time.timeScale = .5f;
                Assert.True(world.TryEnterDetachedCamera(true));
                Assert.AreEqual(0, Time.timeScale);
                for (int i = 1; i <= 100; i++)
                    replicas.Receive(new ProtocolFrame(ProtocolWorld.NpcMove, ProtocolTravel.Words(1, i * 10, 222, 333, 800, 0)));
                replicas.Receive(new ProtocolFrame(ProtocolWorld.NpcLeave, ProtocolTravel.Words(2)));
                Enter(3);
                LifecycleTest.Invoke(replicas, "Update");
                Assert.True(replicas.Session.TryGet(WorldEntityKind.Npc, 1, out var latest));
                Assert.AreEqual(1000, latest.X);
                Assert.AreEqual(start, actor.transform.position);
                Assert.AreEqual(start, actor.Destination);
                Assert.IsTrue(replicas.FindNpc(2));
                Assert.IsNull(replicas.FindNpc(3));
                world.ExitDetachedCamera();
                Assert.AreEqual(WorldCoordinates.FromServer(1000, 222, 333), actor.transform.position);
                Assert.IsNull(replicas.FindNpc(2));
                Assert.IsTrue(replicas.FindNpc(3));
                Assert.AreEqual(.5f, Time.timeScale);
                Assert.True(world.TryEnterDetachedCamera(true));
                world.SetPlayerDead(true);
                Assert.False(world.PhotoMode);
                Assert.AreEqual(.5f, Time.timeScale);
            }
            finally
            {
                Object.DestroyImmediate(root);
                Time.timeScale = scale;
            }
        }

        [Test]
        public void AutoRunKeepsTheInitialFacingWhileAimingAndStopsOnNewMovement()
        {
            var input = new LegacyGameplayCameraInput();
            Assert.That(input.UpdateAutoRun(false, true, true, 110), Is.True);
            Assert.That(input.UpdateAutoRun(true, false, true, 130), Is.True);
            Assert.That(input.UpdateAutoRun(true, false, false, 150), Is.True);
            Assert.That(input.RunYaw, Is.EqualTo(110));
            Assert.That(input.UpdateAutoRun(true, false, true, 150), Is.False);
            Assert.That(input.UpdateAutoRun(false, true, false, 160), Is.True);
            Assert.That(input.RunYaw, Is.EqualTo(160));
            Assert.That(input.UpdateAutoRun(true, true, false, 167), Is.False);
        }

        [Test]
        public void IsometricAimChoosesCursorOrStickAndFollowsTheSlopeWithinWeaponRange()
        {
            var player = new GameObject("Character").transform;
            var view = new GameObject("Isometric view").AddComponent<Camera>();
            try
            {
                var iso = new IsometricCamera();
                player.position = new Vector3(-300, 700, -300);
                view.pixelRect = new Rect(0, 0, 800, 600);
                IsometricCamera.SetProjection(view, true);
                iso.Frame(view, player, false, 1);
                var rifle = new WorldWeaponDefinition { Range = 8, Angle = 2 };
                var forward = player.position + Vector3.forward * 3;
                var side = player.position + new Vector3(3, 2, 0);
                var point = view.WorldToScreenPoint(side + Vector3.up);
                var mouse = new IsometricCamera.TargetSearch(view, player, (Vector2)point, rifle, 50);
                Assert.That(mouse.Consider(forward, 2, .5f, 2, false), Is.True);
                Assert.That(mouse.Consider(side, 2, .5f, 2, false), Is.True);
                var pad = new IsometricCamera.TargetSearch(view, player, null, rifle, 50);
                Assert.That(pad.Consider(forward, 2, .5f, 2, false), Is.True);
                Assert.That(pad.Consider(side, 2, .5f, 2, false), Is.False);
                var aim = WeaponTargetCone.NearestOffset(player.position, side, 2);
                var cone = new WeaponTargetCone(player.position, aim, rifle, assisted: true);
                Assert.That(cone.TryDistance(side, 2, .5f, out _), Is.True);
                Assert.That(cone.TryDistance(side + 10 * Vector3.right, 2, .5f, out _), Is.False);
            }
            finally
            {
                Object.DestroyImmediate(view.gameObject);
                Object.DestroyImmediate(player.gameObject);
            }
        }

        [Test]
        public void IsometricProjectilesUseTheSelectedTargetForBothRocketAndGrenade()
        {
            var weapon = new WorldWeaponDefinition { Mode = 5, Range = 20, GrenadeVerticalSpeed = 5, Duration = 2 };
            var delta = new Vector3(6, 1, 8);
            var rocket = NetworkProjectileMotor.AssistedDirection(delta, weapon);
            Assert.That((rocket * weapon.Range - delta).magnitude, Is.LessThan(.0001f));
            weapon.Mode = 6;
            var aim = NetworkProjectileMotor.AssistedDirection(delta, weapon);
            var velocity = NetworkProjectileMotor.InitialVelocity(Vector3.zero, aim, weapon.Mode, weapon);
            float t = 10 / Vector3.ProjectOnPlane(velocity, Vector3.up).magnitude;
            var hit = NetworkProjectileMotor.GrenadePosition(Vector3.zero, velocity, t);
            Assert.That((hit - delta).magnitude, Is.LessThan(.002f));
        }

        [Test]
        public void DialogueShotLeavesMotorAndStaticCameraUntouchedAndReleasesStagedRig()
        {
            var player = new GameObject("Character").transform;
            var model = new GameObject("Rig").transform;
            var npc = new GameObject("NPC").transform;
            var view = new GameObject("Dialogue camera").AddComponent<Camera>();
            var shot = new ConversationCamera();
            try
            {
                player.position = new Vector3(-500, 1400, -800);
                model.SetParent(player, false);
                npc.position = player.position + Vector3.forward * 6;
                npc.rotation = Quaternion.Euler(0, 112, 0);
                var heading = npc.rotation;
                var original = player.position;
                shot.Frame(view, player, npc, 2, .5f, shot: DialogueCameraMode.Stationary);
                Assert.That(view.transform.position, Is.EqualTo(Vector3.zero));
                Assert.That(view.transform.rotation, Is.EqualTo(Quaternion.identity));
                Assert.That(npc.rotation, Is.EqualTo(heading));
                Assert.That(shot.HeadTop, Is.EqualTo(npc.position.y + 2));
                shot.Frame(view, player, npc, 2, .5f, shot: DialogueCameraMode.Shoulder,
                    model: model, shoulder: new Vector3(.45f, .15f, 1.2f));
                Assert.That(player.position, Is.EqualTo(original));
                Assert.That(Vector3.Distance(model.position, npc.position), Is.EqualTo(2).Within(.001f));
                Assert.That(model.position.x, Is.LessThan(npc.position.x));
                Assert.That(view.transform.position.x, Is.GreaterThan(model.position.x));
                shot.Frame(view, player, npc, 2, .5f, shot: DialogueCameraMode.Shoulder,
                    model: model, shoulder: new Vector3(.45f, .15f, 1.2f), distanceScale: 3);
                Assert.That(Vector3.Distance(model.position, npc.position), Is.EqualTo(6).Within(.001f));
                Assert.That(player.position, Is.EqualTo(original));
                shot.Restore();
                Assert.That(model.parent, Is.SameAs(player));
                Assert.That(model.position, Is.EqualTo(original));
            }
            finally
            {
                shot.Restore();
                Object.DestroyImmediate(player.gameObject);
                Object.DestroyImmediate(view.gameObject);
                Object.DestroyImmediate(npc.gameObject);
            }
        }

        [Test]
        public void SmallSpeakersUseThreeTimesTheShoulderDistance()
        {
            var catalog = WorldNpcCatalog.Load();
            foreach (int type in new[] { 984, 2848, 3109, 3036, 707, 774, 708, 2552 })
            {
                var model = NativeModelAssets.Load(catalog.Find(type).Model);
                var actor = model.GetComponentInChildren<NativeNpcAnimator>(true);
                // Future Eddy (runtime 1625) and the two other Eddys share a rig.
                Assert.That(actor.DialogueDistanceScale(type), Is.EqualTo(type is 707 or 708 or 2552 ? 1f : 3f), "NPC " + type);
            }
        }

        [Test]
        public void NanoStationShoulderShotHoldsTheStagedWaistHeight()
        {
            var root = new GameObject("Nano station shot");
            var camera = new ConversationCamera();
            try
            {
                var player = root.transform;
                player.position = new Vector3(-7010, 4000, -3200);
                var model = new GameObject("Rig").transform;
                model.SetParent(player, false);
                var waist = new GameObject("Waist").transform;
                waist.SetParent(model, false);
                waist.localPosition = Vector3.up * .74f;
                var npc = new GameObject("Station").transform;
                npc.SetParent(player, false);
                npc.localPosition = new Vector3(0, .3f, 4);
                var view = new GameObject("Eye");
                view.transform.SetParent(player, false);
                var eye = view.AddComponent<Camera>();
                void Frame() => camera.Frame(eye, player, npc, 3.7f, 1.1f, turnSpeaker: false, shot: DialogueCameraMode.Shoulder,
                    model: model, shoulder: new Vector3(.45f, .15f, 1.2f), waist: waist);
                Frame();
                float height = waist.position.y;
                Assert.That(eye.transform.position.y, Is.EqualTo(height).Within(.001f));
                waist.localPosition += Vector3.up * .05f;
                Frame();
                Assert.That(eye.transform.position.y, Is.EqualTo(height).Within(.001f));
                Assert.That(npc.rotation, Is.EqualTo(Quaternion.identity));
            }
            finally
            {
                camera.Restore();
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void ConversationMeasuresEddsHatWithTheRigScaleAppliedOnce()
        {
            var npc = WorldNpcCatalog.Load().Find(707);
            var edd = Object.Instantiate(NativeModelAssets.Load(npc.Model));
            var player = new GameObject("Player");
            var view = new GameObject("Dialogue camera").AddComponent<Camera>();
            var shot = new ConversationCamera();
            try
            {
                edd.transform.localScale = Vector3.one * npc.Scale;
                var actor = edd.GetComponent<NativeNpcAnimator>();
                actor.Animator.Rebind();
                Assert.That(actor.PlayWorldIdle(0, false), Is.True);
                actor.Animator.Update(0);
                player.transform.position = edd.transform.position + Vector3.forward * 3;
                shot.Frame(view, player.transform, edd.transform, npc.Height, npc.Radius);

                // With the centimetre rig scaled twice the measured top is near
                // the pelvis (0.58 m), well below the hat in every idle pose.
                Assert.That(shot.HeadTop - edd.transform.position.y, Is.InRange(1.1f, 1.35f));
            }
            finally
            {
                shot.Restore();
                Object.DestroyImmediate(view.gameObject);
                Object.DestroyImmediate(player);
                Object.DestroyImmediate(edd);
            }
        }

        [Test]
        public void PhotoRadiusIncludesAltitudeAndNeverMovesThePlayer()
        {
            var camera = new GameObject("Photo test");
            try
            {
                var anchor = new Vector3(123, 44, -987);
                camera.transform.position = anchor + new Vector3(0, 60, 80);
                NetworkWorldController.LimitPhotoPosition(camera.transform, anchor);
                Assert.AreEqual(anchor + new Vector3(0, 15, 20), camera.transform.position);
                camera.transform.position = anchor + Vector3.right;
                NetworkWorldController.LimitPhotoPosition(camera.transform, anchor);
                Assert.AreEqual(anchor + Vector3.right, camera.transform.position);
            }
            finally { Object.DestroyImmediate(camera); }
        }

        [TestCase("Wall")]
        [TestCase("NPC body")]
        [TestCase("NPC trigger")]
        public void PhotoSweepStopsBeforeThinObstaclesAndIgnoresServiceTriggers(string obstacle)
        {
            var root = new GameObject("Photo sweep");
            try
            {
                root.transform.position = new Vector3(-7010, 4000, -3200);
                Transform Child(string name, float z)
                {
                    var node = new GameObject(name).transform;
                    node.SetParent(root.transform, false);
                    node.localPosition = Vector3.forward * z;
                    return node;
                }
                var eye = Child("Eye", 0).gameObject.AddComponent<Camera>();
                eye.nearClipPlane = .1f;
                eye.fieldOfView = 45;
                eye.aspect = 16f / 9;
                var player = Child("Player", 1);
                player.gameObject.AddComponent<BoxCollider>();
                Child("World volume", 2).gameObject.AddComponent<BoxCollider>().isTrigger = true;
                var barrier = Child(obstacle, 3);
                var wall = barrier.gameObject.AddComponent<BoxCollider>();
                wall.size = new Vector3(3, 3, .02f);
                if (obstacle == "NPC body") barrier.gameObject.layer = WorldNpcDefinition.BodyLayer;
                if (obstacle == "NPC trigger")
                {
                    wall.isTrigger = true;
                    var actor = barrier.gameObject.AddComponent<NetworkEntityView>();
                    actor.Entity = new WorldEntity { Kind = WorldEntityKind.Npc, Hp = 100 };
                    actor.Definition = new WorldNpcDefinition { Team = 2 };
                }
                Physics.SyncTransforms();
                var start = eye.transform.position;
                var move = Vector3.forward * 6;
                if (obstacle != "Wall") Assert.AreEqual(move, NativePlayerCamera.ResolveOffset(eye, player, start, move));
                for (int i = 0; i < 10; ++i)
                    eye.transform.position += NativePlayerCamera.ResolveOffset(eye, player, eye.transform.position, move, photo: true);
                Assert.That(eye.transform.localPosition.z, Is.InRange(2.7f, 2.8f));
                Assert.That(NativePlayerCamera.ResolveOffset(eye, player, eye.transform.position, -move, photo: true), Is.EqualTo(-move));
                wall.enabled = false;
                Assert.That(NativePlayerCamera.ResolveOffset(eye, player, start, move, photo: true), Is.EqualTo(move));
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void ShoulderShotSearchesClockwiseThenInwardAndUsesGroundBelowSpeaker()
        {
            var root = new GameObject("Staging test");
            try
            {
                root.transform.position = new Vector3(-8000, 4100, -8000);
                Transform Child(string name, Vector3 position)
                {
                    var node = new GameObject(name).transform;
                    node.SetParent(root.transform, false);
                    node.localPosition = position;
                    return node;
                }
                var npc = Child("Speaker", Vector3.zero);
                npc.gameObject.AddComponent<BoxCollider>().size = Vector3.one * 8;
                var avatar = Child("Hero", Vector3.forward * 3);
                var ground = Child("Ground", Vector3.down * 2.5f).gameObject.AddComponent<BoxCollider>();
                ground.size = new Vector3(20, 1, 20);
                var wall = Child("Wall", Vector3.forward * 2 + Vector3.down).gameObject.AddComponent<BoxCollider>();
                wall.size = new Vector3(.7f, 4, .7f);
                Physics.SyncTransforms();
                var stage = new ConversationCamera();
                var position = stage.ShoulderFooting(npc, avatar, Vector3.forward * 2) - npc.position;
                Assert.Greater(position.x, 0);
                Assert.AreEqual(-2, position.y, .01f);
                Assert.AreEqual(2, new Vector2(position.x, position.z).magnitude, .01f);
                for (int i = 0; i < 12; i++)
                {
                    var along = Quaternion.Euler(0, 30 * i, 0) * Vector3.forward;
                    var post = Child("Post", along * 2 + Vector3.down).gameObject.AddComponent<CapsuleCollider>();
                    post.radius = .39f;
                    post.height = 6;
                }
                Physics.SyncTransforms();
                position = stage.ShoulderFooting(npc, avatar, Vector3.forward * 2) - npc.position;
                Assert.AreEqual(1, new Vector2(position.x, position.z).magnitude, .01f);
                Assert.AreEqual(Vector3.forward * 3, avatar.localPosition);
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void PortalShotFindsNearbySupportAndLiftsTheRigOntoObstructions()
        {
            var root = new GameObject("Portal staging test");
            try
            {
                var gate = root.transform;
                gate.position = new Vector3(-8000, 4000, -8000);
                var player = new GameObject("Player").transform;
                var ground = new GameObject("Ground").AddComponent<BoxCollider>();
                var platform = new GameObject("Plinth").AddComponent<BoxCollider>();
                try
                {
                    player.position = gate.position + Vector3.back * 2;
                    ground.size = new Vector3(8, 1, 4);
                    ground.transform.position = gate.position + Vector3.down * .5f;
                    platform.size = new Vector3(1, .6f, .9f);
                    platform.transform.position = gate.position + Vector3.up * .3f + Vector3.back;
                    Physics.SyncTransforms();
                    var camera = new ConversationCamera();
                    var acrossGap = camera.PortalFooting(gate.position + Vector3.back * 4, gate, player);
                    Assert.That((acrossGap - gate.position).z, Is.InRange(-2.01f, -1.5f));
                    Assert.AreEqual(gate.position.y, acrossGap.y, .01f);
                    var onPlinth = camera.PortalFooting(gate.position + Vector3.back, gate, player);
                    Assert.AreEqual(gate.position.y + .6f, onPlinth.y, .01f);
                    Assert.AreEqual(gate.position + Vector3.back * 2, player.position);
                }
                finally
                {
                    Object.DestroyImmediate(player.gameObject);
                    Object.DestroyImmediate(ground.gameObject);
                    Object.DestroyImmediate(platform.gameObject);
                }
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void ConversationCutRevealsBlackInHalfASecondAndSkipsThePortalExit()
        {
            Assert.That(ConversationCamera.FadeOpacity(0), Is.EqualTo(1));
            Assert.That(ConversationCamera.FadeOpacity(.25f), Is.EqualTo(.5f));
            Assert.That(ConversationCamera.FadeOpacity(.5f), Is.Zero);
            Assert.That(ConversationCamera.FadeOpacity(1), Is.Zero);
            Assert.That(ConversationCamera.FadeOnExit(3), Is.True);
            foreach (int category in new[] { 5, 101, 15, 16 })
                Assert.That(ConversationCamera.FadeOnExit(category), Is.False);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void WarpReleasesTheNpcCloseupBeforeMovementStops(bool wallBehind)
        {
            var root = new GameObject("Portal camera");
            var camera = new ConversationCamera();
            try
            {
                root.transform.position = new Vector3(-8000, 8000, -8000);
                Transform Child(string name)
                {
                    var child = new GameObject(name).transform;
                    child.SetParent(root.transform, false);
                    return child;
                }
                var player = Child("Player");
                var body = player.gameObject.AddComponent<MeshRenderer>();
                var speaker = Child("Portal");
                speaker.localPosition = Vector3.forward * 2;
                var view = Child("Camera").gameObject.AddComponent<Camera>();
                view.fieldOfView = 45;
                view.nearClipPlane = .1f;
                if (wallBehind)
                {
                    var wall = Child("Wall").gameObject.AddComponent<BoxCollider>();
                    wall.transform.localPosition = new Vector3(0, 2, -1);
                    wall.size = new Vector3(8, 5, .3f);
                    Physics.SyncTransforms();
                }
                camera.Frame(view, player, speaker, 2, 1);
                Assert.True(body.forceRenderingOff);
                camera.FrameWarp(view, player, 0);
                Assert.False(body.forceRenderingOff);
                Assert.True(float.IsNegativeInfinity(camera.HeadTop));
                foreach (float height in new[] { 0, 2f })
                {
                    var point = view.WorldToViewportPoint(player.position + Vector3.up * height);
                    Assert.Greater(point.z, 0);
                    Assert.That(point.y, Is.InRange(.1f, .9f));
                }
            }
            finally
            {
                camera.Restore();
                Object.DestroyImmediate(root);
            }
        }

        [TestCase(4f / 3f, 60)]
        [TestCase(16f / 9f, 60)]
        [TestCase(4f / 3f, 45)]
        [TestCase(16f / 9f, 45)]
        [TestCase(21f / 9f, 45)]
        public void NanoRewardClearsTheWallAndRestoresThePlayer(float aspect, float fieldOfView)
        {
            var root = new GameObject("Reward in a lair");
            var camera = new ConversationCamera();
            try
            {
                root.transform.position = new Vector3(-8000, 8000, -8000);
                var player = Child("Player");
                var body = player.gameObject.AddComponent<MeshRenderer>();
                var companion = Child("Active Nano").gameObject.AddComponent<MeshRenderer>();
                var reward = Child("New Nano");
                var view = Child("Camera").gameObject.AddComponent<Camera>();
                view.aspect = aspect;
                view.fieldOfView = fieldOfView;
                view.nearClipPlane = .1f;
                var wall = Child("Wall").gameObject.AddComponent<BoxCollider>();
                wall.transform.localPosition = new Vector3(0, 2, 1.2f);
                wall.size = new Vector3(12, 5, .3f);
                Physics.SyncTransforms();
                var offset = GameplayUiController.ResolveRewardOffset(view, player);
                Assert.That(offset.z, Is.LessThan(1));
                Assert.That(offset.y, Is.EqualTo(3).Within(.01f));
                reward.position = player.position + offset;
                reward.rotation = Quaternion.LookRotation(Vector3.ProjectOnPlane(-offset, Vector3.up));
                var nearby = Child("NPC between camera and player").gameObject.AddComponent<NetworkEntityView>();
                nearby.Entity = new Network.WorldEntity { Kind = Network.WorldEntityKind.Npc, Id = 1, Hp = 100 };
                nearby.transform.position = player.position + reward.forward * 3;
                var obstruction = nearby.gameObject.AddComponent<MeshRenderer>();
                var distant = Child("Bystander outside shot").gameObject.AddComponent<NetworkEntityView>();
                distant.Entity = new Network.WorldEntity { Kind = Network.WorldEntityKind.Player, Id = 2, Hp = 100 };
                distant.transform.position = player.position + reward.right * 8;
                var background = distant.gameObject.AddComponent<MeshRenderer>();
                var actors = new[] { nearby, distant };
                camera.FrameReward(view, player, reward, companion.gameObject, 0, actors);
                Assert.IsTrue(companion.forceRenderingOff);
                Assert.IsFalse(body.forceRenderingOff);
                Assert.IsTrue(obstruction.forceRenderingOff);
                Assert.IsFalse(background.forceRenderingOff);
                camera.FrameReward(view, player, reward, companion.gameObject, 3, actors);
                Assert.That(view.WorldToViewportPoint(reward.position).x, Is.EqualTo(.5f).Within(.001f));
                camera.FrameReward(view, player, reward, companion.gameObject, 5, actors);
                var point = view.WorldToViewportPoint(reward.position);
                var toCamera = Vector3.ProjectOnPlane(view.transform.position - reward.position, Vector3.up);
                Assert.That(Vector3.Angle(reward.forward, toCamera), Is.LessThan(7));
                Assert.That(Vector3.Dot(reward.forward, view.transform.forward), Is.LessThan(-.99f));
                Assert.That(point.x, Is.InRange(.2f, .48f));
                Assert.That(point.y, Is.InRange(.16f, .84f));
                Assert.That(point.z, Is.GreaterThan(0));
                Assert.IsTrue(body.forceRenderingOff);
                camera.Restore();
                Assert.IsFalse(obstruction.forceRenderingOff);
                Assert.IsFalse(body.forceRenderingOff);
                Assert.IsFalse(companion.forceRenderingOff);

                Transform Child(string name)
                {
                    var child = new GameObject(name).transform;
                    child.SetParent(root.transform, false);
                    return child;
                }
            }
            finally
            {
                camera.Restore();
                Object.DestroyImmediate(root);
            }
        }

        [TestCase(true, 769)]
        [TestCase(false, 637)]
        [TestCase(false, 2446)]
        [TestCase(false, 639)]
        [TestCase(false, 640)]
        [TestCase(false, 690)]
        [TestCase(false, 1386)]
        [TestCase(false, 3134)]
        [TestCase(false, 3193)]
        public void TutorialAndFixedStationsCutToThePlayerSideWithoutTurningTheSpeaker(bool tutorial, int npcType)
        {
            var definition = WorldNpcCatalog.Load().Find(npcType);
            var player = new GameObject("Player");
            var speaker = new GameObject("Speaker");
            var camera = new GameObject("Conversation camera");
            var conversation = new ConversationCamera();
            try
            {
                var view = camera.AddComponent<Camera>();
                view.enabled = false;
                speaker.transform.position = Vector3.one * 1000;
                player.transform.position = speaker.transform.position + Vector3.right * 4;
                view.transform.position = player.transform.position + Vector3.back * 3 + Vector3.up;
                var heading = speaker.transform.rotation = Quaternion.Euler(0, 37, 0);
                var target = speaker.transform.position + Vector3.up * (.6f * definition.Height);
                var expected = target + Vector3.right * (3 * definition.Radius);
                for (int frame = 0; frame < 2; frame++)
                {
                    conversation.Frame(view, player.transform, speaker.transform, definition.Height, definition.Radius,
                        turnSpeaker: !tutorial && !definition.FixedConversationHeading);
                    Assert.That(Quaternion.Angle(speaker.transform.rotation, heading), Is.LessThan(.01f));
                    Assert.That(Vector3.Distance(view.transform.position, expected), Is.LessThan(.001f));
                    Assert.That(Vector3.Dot(view.transform.forward, Vector3.left), Is.GreaterThan(.999f));
                }
            }
            finally
            {
                conversation.Restore();
                Object.DestroyImmediate(camera);
                Object.DestroyImmediate(speaker);
                Object.DestroyImmediate(player);
            }
        }

        [TestCase(670)]  // Dexbot warp agent
        [TestCase(681)]  // Human warp agent
        [TestCase(769)]  // Mission giver
        [TestCase(1029)] // Vendor
        [TestCase(3206)] // Item combination agent
        public void ServiceCharactersStillTurnDuringConversations(int npcType)
        {
            Assert.That(WorldNpcCatalog.Load().Find(npcType).FixedConversationHeading, Is.False);
        }

        [Test]
        public void ClosingASideConversationRestoresTheOriginalViewOnTheFirstFrame()
        {
            var player = new GameObject("Player");
            var speaker = new GameObject("Speaker");
            var camera = new GameObject("Camera");
            var conversation = new ConversationCamera();
            try
            {
                var view = camera.AddComponent<Camera>();
                player.transform.position = Vector3.one * 1000;
                speaker.transform.position = player.transform.position + Vector3.right * 6;
                var focus = player.transform.position + Vector3.up;
                var offset = Vector3.back * 5;
                conversation.Frame(view, player.transform, speaker.transform, 1.8f, 1.2f);
                Assert.That(Vector3.Dot(speaker.transform.forward, Vector3.left), Is.GreaterThan(.999f));
                Assert.That(Vector3.Dot(view.transform.forward, Vector3.right), Is.GreaterThan(.999f));
                conversation.FollowPlayer(view, player.transform, focus, offset, Quaternion.identity);
                Assert.That(view.transform.position, Is.EqualTo(focus + offset));
                Assert.That(view.transform.rotation, Is.EqualTo(Quaternion.identity));
            }
            finally
            {
                conversation.Restore();
                Object.DestroyImmediate(camera);
                Object.DestroyImmediate(speaker);
                Object.DestroyImmediate(player);
            }
        }

        [TestCase(16f / 9)]
        [TestCase(4f / 3)]
        public void ConversationFramesTheSpeakerWithoutChangingZoomAndRestoresOnlyItsOwnOverrides(float aspect)
        {
            var player = new GameObject("Local avatar");
            var speaker = new GameObject("Speaker");
            var companion = new GameObject("Nano");
            var cameraObject = new GameObject("Conversation view");
            var conversation = new ConversationCamera();
            try
            {
                var view = cameraObject.AddComponent<Camera>();
                view.enabled = false;
                view.fieldOfView = 45;
                view.aspect = aspect;
                var body = player.AddComponent<MeshRenderer>();
                var equipment = new GameObject("Hidden equipment");
                equipment.transform.SetParent(player.transform);
                var hidden = equipment.AddComponent<MeshRenderer>();
                hidden.forceRenderingOff = true;
                var nano = companion.AddComponent<MeshRenderer>();
                speaker.transform.position = new Vector3(0, 10000, 0);
                speaker.transform.rotation = Quaternion.Euler(0, 57, 0);
                foreach (float height in new[] { 1f, 1.8f, 3f })
                {
                    conversation.Frame(view, player.transform, speaker.transform, height, 1.2f, companion);
                    var center = view.WorldToViewportPoint(speaker.transform.position + Vector3.up * (.6f * height));
                    Assert.That(center.x, Is.EqualTo(.5f).Within(.002));
                    Assert.That(center.y, Is.EqualTo(.5f).Within(.002));
                    Assert.That(center.z, Is.EqualTo(3.6f).Within(.002));
                    Assert.That(view.fieldOfView, Is.EqualTo(45));
                    Assert.That(body.forceRenderingOff && nano.forceRenderingOff, Is.True);
                    conversation.Restore();
                    Assert.That(body.forceRenderingOff || nano.forceRenderingOff, Is.False);
                    Assert.That(hidden.forceRenderingOff, Is.True);
                }
            }
            finally
            {
                conversation.Restore();
                Object.DestroyImmediate(cameraObject);
                Object.DestroyImmediate(player);
                Object.DestroyImmediate(speaker);
                Object.DestroyImmediate(companion);
            }
        }

        [Test]
        public void SwitchingSpeakersCutsDirectlyBetweenViewsAndClosingRevealsThePlayer()
        {
            var player = new GameObject("Player");
            var speaker = new GameObject("Speaker");
            var cameraObject = new GameObject("Camera");
            var conversation = new ConversationCamera();
            try
            {
                var view = cameraObject.AddComponent<Camera>();
                var body = player.AddComponent<MeshRenderer>();
                player.transform.position = new Vector3(1000, 1000, 1000);
                speaker.transform.position = player.transform.position + Vector3.forward * 3;
                Vector3 focus = player.transform.position + Vector3.up;
                Vector3 offset = Vector3.back * 5;
                view.transform.position = focus + offset;
                conversation.Frame(view, player.transform, speaker.transform, 1.8f, 1.2f);
                Assert.That(Vector3.Distance(view.transform.position,
                    speaker.transform.position + Vector3.up * 1.08f + Vector3.back * 3.6f), Is.LessThan(.001f));
                var second = new GameObject("Second speaker").transform;
                second.SetParent(speaker.transform);
                second.position = player.transform.position + Vector3.left * 3;
                conversation.Frame(view, player.transform, second, 2, 2);
                Assert.That(Vector3.Distance(view.transform.position,
                    second.position + Vector3.up * 1.2f + Vector3.right * 6), Is.LessThan(.001f));
                Assert.That(body.forceRenderingOff, Is.True);
                conversation.FollowPlayer(view, player.transform, focus, offset, Quaternion.identity);
                Assert.That(body.forceRenderingOff, Is.False);
                Assert.That(view.transform.position, Is.EqualTo(focus + offset));
                Assert.That(float.IsFinite(conversation.HeadTop), Is.False);
            }
            finally
            {
                conversation.Restore();
                Object.DestroyImmediate(cameraObject);
                Object.DestroyImmediate(speaker);
                Object.DestroyImmediate(player);
            }
        }

        [TestCase(1, 1.02f, .3f)]
        [TestCase(3, 1.265f, .428f)]
        [TestCase(5, 2, .5f)]
        [TestCase(15, 2, .5f)]
        public void ZoomMovesOverTheRightShoulderWithoutTurningTheReticle(float distance, float height, float screenX)
        {
            var view = new GameObject("Orbit").AddComponent<Camera>();
            try
            {
                view.fieldOfView = 45;
                var rotation = Quaternion.Euler(LegacyGameplayCameraInput.DefaultPitch, 73, 0);
                var focus = Vector3.up * LegacyGameplayCameraInput.FocusAtDistance(distance);
                Assert.That(focus.y, Is.EqualTo(height).Within(.001f));
                foreach (float aspect in new[] { 16f / 9, 4f / 3 })
                {
                    view.aspect = aspect;
                    var offset = rotation * LegacyGameplayCameraInput.OffsetAtDistance(view, distance);
                    view.transform.SetPositionAndRotation(focus + offset, rotation);
                    var projected = view.WorldToViewportPoint(focus);
                    Assert.That(projected.x, Is.EqualTo(screenX).Within(.001f));
                    Assert.That(projected.y, Is.EqualTo(.5f).Within(.001f));
                    Assert.That(projected.z, Is.EqualTo(distance == 1 ? 1.4f : distance).Within(.001f));
                    if (distance == 1)
                        Assert.That(view.transform.position.y, Is.LessThan(1.31f));
                    if (distance == 3)
                        Assert.That(view.WorldToViewportPoint(Vector3.zero).y, Is.GreaterThan(0), "Feet should be visible at medium zoom.");
                    var ray = view.ViewportPointToRay(new Vector3(.5f, .5f));
                    Assert.That(Vector3.Angle(ray.direction, rotation * Vector3.forward), Is.LessThan(.1f));
                }
            }
            finally { Object.DestroyImmediate(view.gameObject); }
        }

        [TestCase(1f)]
        [TestCase(5f)]
        public void TutorialShotsTurnTheAvatarWithoutPullingTheCameraTowardsTheTarget(float distance)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var type = typeof(TutorialController);
            var player = new GameObject("Tutorial shooter");
            var camera = new GameObject("Orbit").AddComponent<Camera>();
            var enemy = new GameObject("Off-centre target").AddComponent<TutorialActor>();
            try
            {
                var tutorial = player.AddComponent<TutorialController>();
                type.GetProperty(nameof(TutorialController.Player)).SetValue(tutorial, player.transform);
                type.GetProperty(nameof(TutorialController.ViewCamera)).SetValue(tutorial, camera);
                type.GetField("cameraDistance", flags).SetValue(tutorial, distance);
                type.GetField("tutorialWeapon", flags).SetValue(tutorial, new WorldWeaponDefinition());
                player.transform.position = new Vector3(-8000, 8000, -8000);
                enemy.Hp = 1000;
                enemy.Animations = System.Array.Empty<TutorialAnimationEffectReceiver>();
                var update = type.GetMethod("UpdateCamera", flags);
                var attack = type.GetMethod("Attack", flags);
                tutorial.FacePlayer(Quaternion.Euler(0, 90, 0));
                update.Invoke(tutorial, null);
                var position = camera.transform.position;
                var rotation = camera.transform.rotation;
                foreach (float side in new[] { -1f, 1f })
                {
                    var direction = new Vector3(8, 0, side);
                    enemy.transform.position = player.transform.position + direction;
                    attack.Invoke(tutorial, new object[] { enemy });
                    update.Invoke(tutorial, null);
                    Assert.That(Vector3.Angle(player.transform.forward, direction), Is.LessThan(.1f));
                    Assert.That(Vector3.Distance(camera.transform.position, position), Is.LessThan(.001f));
                    Assert.That(Quaternion.Angle(camera.transform.rotation, rotation), Is.LessThan(.1f));
                }
            }
            finally
            {
                Object.DestroyImmediate(player);
                Object.DestroyImmediate(camera.gameObject);
                Object.DestroyImmediate(enemy.gameObject);
            }
        }

        [UnityTest]
        public IEnumerator MovementAndAttackInterruptWarpAway()
        {
            // InputAction.IsPressed tracks player updates, not editor device state.
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
                UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            var keys = InputSystem.AddDevice<Keyboard>();
            var mouse = InputSystem.AddDevice<Mouse>();
            var forward = GameplayInput.Map.FindAction("Up", true);
            var fire = GameplayInput.Map.FindAction("Fire1", true);
            bool moving = forward.enabled, firing = fire.enabled;
            try
            {
                forward.Enable();
                fire.Enable();
                yield return CheckWarpInterruption(mouse.leftButton, GameplayAction.Fire1, new MouseState().WithButton(MouseButton.Left));
                yield return null;
                yield return CheckWarpInterruption(keys.wKey, GameplayAction.Up, new KeyboardState(Key.W));
            }
            finally
            {
                if (!moving) forward.Disable();
                if (!firing) fire.Disable();
                InputSystem.RemoveDevice(mouse);
                InputSystem.RemoveDevice(keys);
            }
            yield return new ExitPlayMode();
        }

        static IEnumerator CheckWarpInterruption<T>(ButtonControl button, GameplayAction action, T state)
            where T : struct, IInputStateTypeInfo
        {
            bool sampled = false, pressed = false, held = false, interrupted = false;
            void AfterInput()
            {
                if (sampled || InputState.currentUpdateType != InputUpdateType.Dynamic) return;
                sampled = true;
                // In batch mode the Editor can route queued mouse and keyboard events away from the Game view.
                InputState.Change(button.device, state);
                pressed = button.isPressed;
                held = GameplayInput.Held(action);
                interrupted = GameplayUiController.WarpInputInterrupted();
                InputState.Change(button.device, default(T));
            }
            InputSystem.onAfterUpdate += AfterInput;
            try
            {
                for (int i = 0; i < 30 && !sampled; i++) yield return null;
                Assert.That(sampled, Is.True, "No player input update.");
                Assert.That(pressed, Is.True, $"No {action} press in the player input update.");
                Assert.That(held, Is.True);
                Assert.That(interrupted, Is.True);
            }
            finally { InputSystem.onAfterUpdate -= AfterInput; }
        }

        [Test]
        public void ShoulderSeparatesMapAndMailFromZoomAndVehicleFromAutorun()
        {
            var pad = InputSystem.AddDevice<Gamepad>();
            try
            {
                foreach (bool held in new[] { false, true })
                {
                    InputState.Change(pad, held ? new GamepadState(GamepadButton.LeftShoulder) : new GamepadState());
                    Assert.That(GameplayInput.PadShortcutAllowed(GameplayAction.WorldMap, pad, pad.dpad.up), Is.EqualTo(!held));
                    Assert.That(GameplayInput.PadShortcutAllowed(GameplayAction.Email, pad, pad.dpad.down), Is.EqualTo(!held));
                    Assert.That(GameplayInput.PadShortcutAllowed(GameplayAction.ZoomIn, pad, pad.dpad.up), Is.EqualTo(held));
                    Assert.That(GameplayInput.PadShortcutAllowed(GameplayAction.ZoomOut, pad, pad.dpad.down), Is.EqualTo(held));
                    Assert.That(GameplayInput.PadShortcutAllowed(GameplayAction.AutoRun, pad, pad.leftStickButton), Is.EqualTo(held));
                    Assert.That(GameplayInput.PadShortcutAllowed(GameplayAction.VehicleToggle, pad, pad.leftStickButton), Is.EqualTo(!held));
                    Assert.That(GameplayInput.PadShortcutAllowed(GameplayAction.AutoRun, pad, pad.buttonNorth), Is.True);
                }
            }
            finally { InputSystem.RemoveDevice(pad); }
        }

        [Test]
        public void CameraLockIgnoresAutoFocusOptionAndNeedsTwoContinuousStickSecondsToRelease()
        {
            var prefs = new SettingsPreferences();
            var camera = new LegacyGameplayCameraInput();
            camera.Configure(prefs);
            float yaw = 0, pitch = 0;
            bool Focus(bool locked, Vector2 mouse, Vector2 stick, float elapsed) =>
                camera.UpdateAngles(ref yaw, ref pitch, Vector3.right, locked, mouse, stick, 0, .016f, elapsed);
            Assert.IsFalse(Focus(false, Vector2.zero, Vector2.zero, 0));
            Assert.IsTrue(Focus(true, Vector2.right, Vector2.zero, 0));
            Assert.That(yaw, Is.InRange(.1f, 89.9f));
            Assert.IsTrue(Focus(true, Vector2.zero, Vector2.left, 1.75f));
            Assert.IsTrue(Focus(true, Vector2.zero, Vector2.zero, .1f));
            Assert.IsTrue(Focus(true, Vector2.zero, Vector2.left, 1.75f));
            Assert.IsFalse(Focus(true, Vector2.zero, Vector2.left, .25f));
            prefs.Set("camera.combat_focus", true);
            prefs.Apply();
            camera.Configure(prefs);
            Assert.IsTrue(Focus(false, Vector2.zero, Vector2.zero, 0));
            Assert.IsFalse(Focus(false, Vector2.right, Vector2.zero, 0));
            Assert.IsFalse(Focus(false, Vector2.zero, Vector2.right, 0));
        }

        [Test]
        public void TargetFlickSelectsOneNeighbourUntilTheStickReturnsOrReverses()
        {
            var camera = new LegacyGameplayCameraInput();
            Assert.That(camera.FocusStep(.3f), Is.Zero);
            Assert.That(camera.FocusStep(.8f), Is.EqualTo(1));
            Assert.That(camera.FocusStep(.4f), Is.Zero);
            Assert.That(camera.FocusStep(1), Is.Zero);
            Assert.That(camera.FocusStep(-.9f), Is.EqualTo(-1));
            Assert.That(camera.FocusStep(-.1f), Is.Zero);
            Assert.That(camera.FocusStep(-.9f), Is.EqualTo(-1));
            camera.ResetStickTimer();
            Assert.That(camera.FocusStep(-.9f), Is.EqualTo(-1));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void WheelCyclesVisibleEnemiesOnlyDuringManualLock(bool isometric)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var root = new GameObject("Wheel focus");
            var mouse = InputSystem.AddDevice<Mouse>();
            var zoomIn = GameplayInput.Map.FindAction("ZoomIn", true);
            var zoomOut = GameplayInput.Map.FindAction("ZoomOut", true);
            bool wasIn = zoomIn.enabled, wasOut = zoomOut.enabled;
            try
            {
                zoomIn.Enable();
                zoomOut.Enable();
                root.transform.position = new Vector3(-8000, 8000, -8000);
                var world = root.AddComponent<NetworkWorldController>();
                var replicas = root.AddComponent<NetworkWorldEntities>();
                var player = new GameObject("Player").transform;
                player.SetParent(root.transform, false);
                var view = new GameObject("Camera").AddComponent<Camera>();
                view.transform.SetParent(root.transform, false);
                view.transform.localPosition = new Vector3(0, 1, -5);
                view.aspect = 1.5f;
                var type = typeof(NetworkWorldController);
                type.GetProperty(nameof(world.Player)).SetValue(world, player);
                type.GetProperty(nameof(world.View)).SetValue(world, view);
                type.GetProperty(nameof(world.Replicas)).SetValue(world, replicas);
                var iso = (IsometricCamera)type.GetField("isometric", flags).GetValue(world);
                if (isometric)
                {
                    var prefs = new SettingsPreferences();
                    prefs.Set("camera.secret", true);
                    prefs.Apply();
                    world.ConfigureCamera(prefs, ChatCommandCatalog.Developer);
                    IsometricCamera.SetProjection(view, true);
                    iso.Frame(view, player, false, 1);
                }
                var actors = (Dictionary<(WorldEntityKind, int), NetworkEntityView>)
                    typeof(NetworkWorldEntities).GetField("views", flags).GetValue(replicas);
                NetworkEntityView Enemy(int id, float x)
                {
                    var actor = new GameObject("Enemy " + id).AddComponent<NetworkEntityView>();
                    actor.transform.SetParent(root.transform, false);
                    actor.transform.localPosition = Vector3.forward * (isometric ? -4 : 8) + view.transform.right * x;
                    actor.Entity = new WorldEntity { Kind = WorldEntityKind.Npc, Id = id, Hp = 1 };
                    actor.Definition = new WorldNpcDefinition { Team = 2, Height = 2, Radius = .5f };
                    actors.Add((WorldEntityKind.Npc, id), actor);
                    return actor;
                }
                var right = Enemy(1, 3);
                var left = Enemy(2, -3);
                var center = Enemy(3, 0);
                Enemy(4, -1).Entity.Hidden = true;
                Enemy(5, 1).Entity.Hp = 0;
                var update = type.GetMethod("UpdateLook", flags);
                var focus = type.GetField("focusedEnemy", flags);
                void Scroll(float amount, NetworkEntityView expected)
                {
                    InputState.Change(mouse.scroll, Vector2.up * amount);
                    update.Invoke(world, new object[] { false, .016f, Vector2.zero });
                    Assert.That(focus.GetValue(world), Is.SameAs(expected));
                }
                world.ToggleCameraFocus(center);
                float size = view.orthographicSize;
                Scroll(120, left);
                if (isometric)
                {
                    iso.Frame(view, player, false, 1);
                    Assert.That(view.orthographicSize, Is.EqualTo(size));
                }
                Scroll(1, right);
                Scroll(-1, left);
                Scroll(-120, center);
                right.gameObject.SetActive(false);
                left.Entity.Hp = 0;
                Scroll(-1, center);
                world.ToggleCameraFocus(center);
                Scroll(1, null);
            }
            finally
            {
                if (!wasIn) zoomIn.Disable();
                if (!wasOut) zoomOut.Disable();
                InputSystem.RemoveDevice(mouse);
                Object.DestroyImmediate(root);
            }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void TutorialCombatKeepsWalkingWithPartialStickOrAlt(bool stick)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var player = new GameObject("Tutorial combat gait");
            var pad = InputSystem.AddDevice<Gamepad>();
            var keys = InputSystem.AddDevice<Keyboard>();
            var move = GameplayInput.Map.FindAction("Up", true);
            bool enabled = move.enabled;
            try
            {
                player.transform.position = new Vector3(-8000, 8000, -8000);
                var motor = player.AddComponent<CharacterController>();
                NativePlayerMotor.Configure(motor);
                var tutorial = player.AddComponent<TutorialController>();
                var type = typeof(TutorialController);
                type.GetProperty(nameof(tutorial.Player)).SetValue(tutorial, player.transform);
                type.GetProperty(nameof(tutorial.Stage)).SetValue(tutorial, TutorialStages.Get(1, 2));
                type.GetField("motor", flags).SetValue(tutorial, motor);
                tutorial.FacePlayer(Quaternion.identity);
                move.Enable();
                InputSystem.QueueStateEvent(pad, new GamepadState());
                InputSystem.Update();
                if (stick)
                {
                    InputSystem.QueueStateEvent(pad, new GamepadState { leftStick = Vector2.up * .5f });
                    InputSystem.Update();
                }
                else InputState.Change(keys, new KeyboardState(Key.W, Key.LeftAlt));

                void ExpectSpeed(float speed)
                {
                    const float dt = .05f;
                    var start = player.transform.position;
                    type.GetMethod("HandleInput", flags).Invoke(tutorial, new object[] { dt });
                    Assert.That(player.transform.position.z - start.z, Is.EqualTo(speed * dt).Within(.002f));
                }
                ExpectSpeed(NativePlayerMotor.WalkSpeed);
                LifecycleTest.Invoke(tutorial, "RecordTutorialCombatResult");
                ExpectSpeed(NativePlayerMotor.WalkSpeed);
                if (stick)
                {
                    InputSystem.QueueStateEvent(pad, new GamepadState { leftStick = Vector2.up });
                    InputSystem.Update();
                }
                else InputState.Change(keys, new KeyboardState(Key.W));
                ExpectSpeed(NativePlayerMotor.RunSpeed);
                if (stick)
                {
                    InputSystem.QueueStateEvent(pad, new GamepadState { leftStick = Vector2.up * .5f });
                    InputSystem.Update();
                }
                else InputState.Change(keys, new KeyboardState(Key.W, Key.LeftAlt));
                type.GetField("tutorialLastCombatResult", flags).SetValue(tutorial, Time.realtimeSinceStartup - 6);
                ExpectSpeed(NativePlayerMotor.WalkSpeed);
            }
            finally
            {
                if (!enabled) move.Disable();
                InputSystem.RemoveDevice(pad);
                InputSystem.RemoveDevice(keys);
                Object.DestroyImmediate(player);
            }
        }

        [TestCase(Key.S, 180f)]
        [TestCase(Key.D, 90f)]
        public void TutorialLockKeepsFacingBeforeFirstAttackAndReleasesWhenEnemyDies(Key key, float freeHeading)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var player = new GameObject("Tutorial player");
            var camera = new GameObject("View").AddComponent<Camera>();
            var enemy = new GameObject("Target").AddComponent<TutorialActor>();
            var keyboard = InputSystem.AddDevice<Keyboard>();
            var move = GameplayInput.Map.FindAction(key == Key.S ? "Down" : "Right", true);
            bool enabled = move.enabled;
            try
            {
                player.transform.position = new Vector3(-8000, 8000, -8000);
                camera.transform.position = player.transform.position + new Vector3(0, 1, -5);
                enemy.transform.position = player.transform.position + Vector3.forward * 8;
                enemy.Hostile = true;
                enemy.Height = 2;
                enemy.Hp = 1;
                var motor = player.AddComponent<CharacterController>();
                NativePlayerMotor.Configure(motor);
                var tutorial = player.AddComponent<TutorialController>();
                var type = typeof(TutorialController);
                type.GetProperty(nameof(tutorial.Player)).SetValue(tutorial, player.transform);
                type.GetProperty(nameof(tutorial.ViewCamera)).SetValue(tutorial, camera);
                type.GetProperty(nameof(tutorial.Stage)).SetValue(tutorial,
                    new TutorialStage(1, 0, "", "", "", TutorialScene.None, (1 << 17) | (1 << 1) | (1 << 2)));
                type.GetField("motor", flags).SetValue(tutorial, motor);
                type.GetField("forcedFocus", flags).SetValue(tutorial, true);
                type.GetField("focusedEnemy", flags).SetValue(tutorial, enemy);
                tutorial.FacePlayer(Quaternion.identity);
                move.Enable();
                InputState.Change(keyboard, new KeyboardState(key));
                var update = type.GetMethod("HandleInput", flags);
                var start = player.transform.position;
                update.Invoke(tutorial, new object[] { .05f });
                Assert.That(Vector3.Dot(player.transform.position - start, key == Key.S ? Vector3.back : Vector3.right),
                    Is.GreaterThan(.1f));
                Assert.That(Vector3.Angle(player.transform.forward, Vector3.forward), Is.LessThan(.1f));
                enemy.Hp = 0;
                update.Invoke(tutorial, new object[] { .05f });
                Assert.That(Mathf.DeltaAngle(player.transform.eulerAngles.y, freeHeading), Is.EqualTo(0).Within(.1f));
            }
            finally
            {
                if (!enabled) move.Disable();
                InputSystem.RemoveDevice(keyboard);
                Object.DestroyImmediate(player);
                Object.DestroyImmediate(camera.gameObject);
                Object.DestroyImmediate(enemy.gameObject);
            }
        }

        [Test]
        public void TargetFlickStaysOnTheRequestedSideAndSkipsHiddenOrDistantTargets()
        {
            var root = new GameObject("Camera focus");
            try
            {
                root.transform.position = new Vector3(-8000, 8000, -8000);
                Transform Child(string name, Vector3 offset)
                {
                    var obj = new GameObject(name).transform;
                    obj.SetParent(root.transform, false);
                    obj.localPosition = offset;
                    return obj;
                }
                var player = Child("Player", Vector3.zero);
                var camera = Child("View", new Vector3(0, 1, -5)).gameObject.AddComponent<Camera>();
                camera.aspect = 1.5f;
                var current = Child("Current", new Vector3(2, 0, 8));
                var left = Child("Left of current", new Vector3(1, 0, 8));
                var right = Child("Right of current", new Vector3(3, 0, 8));
                var far = Child("Beyond focus range", new Vector3(6, 0, 20));
                var hidden = Child("Behind wall", new Vector3(2.5f, 0, 8));
                var wall = Child("Wall", new Vector3(1.25f, 1, 1.5f)).gameObject.AddComponent<BoxCollider>();
                wall.size = new Vector3(.2f, 3, .2f);
                Physics.SyncTransforms();
                var center = current.position + Vector3.up;
                var search = new LegacyGameplayCameraInput.FocusSearch(camera, player, new WorldCastBuffer(), 1, center);
                Assert.False(search.Consider(current, 2, .5f));
                Assert.False(search.Consider(left, 2, .5f));
                Assert.False(search.Consider(far, 2, .5f));
                Assert.False(search.Consider(hidden, 2, .5f));
                Assert.True(search.Consider(right, 2, .5f));
                search = new LegacyGameplayCameraInput.FocusSearch(camera, player, new WorldCastBuffer(), -1, center);
                Assert.False(search.Consider(right, 2, .5f));
                Assert.True(search.Consider(left, 2, .5f), "Left is relative to the selected target, even during a pan.");
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void FocusEndsBeyondTwoThousandServerUnitsFromThePlayer()
        {
            var player = new Vector3(42, -7, 83);
            Assert.True(LegacyGameplayCameraInput.InFocusRange(player, player + new Vector3(12, 0, 16)));
            Assert.False(LegacyGameplayCameraInput.InFocusRange(player, player + Vector3.forward * 20.01f));
            Assert.False(LegacyGameplayCameraInput.InFocusRange(player, player + new Vector3(12, 1, 16)));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void MountingPreventsAutomaticTurns(bool stick)
        {
            var prefs = new SettingsPreferences();
            prefs.Set("camera.follow", true);
            prefs.Apply();
            var camera = new LegacyGameplayCameraInput();
            camera.Configure(prefs);
            float yaw = 0;
            camera.Follow(ref yaw, 1, 0, .1f, true, stick: true);
            Assert.That(yaw, Is.GreaterThan(0));
            float before = yaw;
            camera.Follow(ref yaw, 1, 0, .1f, true, stick, mounted: true);
            Assert.That(yaw, Is.EqualTo(before));
            camera.Follow(ref yaw, 1, 0, .1f, true, stick, mounted: false);
            if (stick) Assert.That(yaw, Is.GreaterThan(before));
            else Assert.That(yaw, Is.EqualTo(before));
        }

        [Test]
        public void VehicleFollowUsesTheStickResponseImmediatelyAndYieldsToManualLook()
        {
            var prefs = new SettingsPreferences();
            prefs.Set("camera.follow", true);
            prefs.Apply();
            var camera = new LegacyGameplayCameraInput();
            camera.Configure(prefs);
            float yaw = 350, foot = yaw;
            camera.FollowVehicle(ref yaw, 5, .1f);
            camera.Follow(ref foot, Mathf.Sin(15 * Mathf.Deg2Rad), Mathf.Cos(15 * Mathf.Deg2Rad), .1f, true, true);
            Assert.That(yaw, Is.InRange(350.1f, 354.9f));
            Assert.That(yaw, Is.EqualTo(foot).Within(.0001f));
            camera.FollowVehicle(ref yaw, 90, .1f);
            Assert.That(yaw - foot, Is.EqualTo(7.5f).Within(.0001f));
            float pitch = 0;
            camera.UpdateAngles(ref yaw, ref pitch, null, false, Vector2.right, default, 0, .1f, .1f);
            float manual = yaw;
            camera.FollowVehicle(ref yaw, 60, .1f);
            Assert.AreEqual(manual, yaw);
            camera.UpdateAngles(ref yaw, ref pitch, null, false, default, default, 0, .1f, .1f);
            camera.FollowVehicle(ref yaw, 60, .1f);
            Assert.Greater(yaw, manual);
            prefs.Set("camera.vehicle_follow", false);
            prefs.Apply();
            camera.Configure(prefs);
            manual = yaw;
            camera.FollowVehicle(ref yaw, 60, .1f);
            Assert.AreEqual(manual, yaw);
        }

        [Test]
        public void FollowingAStickUsesTheTurningCameraAsItsMovementBasis()
        {
            var prefs = new SettingsPreferences();
            prefs.Set("camera.follow", true);
            prefs.Apply();
            var camera = new LegacyGameplayCameraInput();
            camera.Configure(prefs);
            float yaw = 0;
            camera.Follow(ref yaw, 1, 0, .1f, true, stick: false);
            Assert.That(yaw, Is.Zero);
            camera.Follow(ref yaw, 1, 0, .1f, true, stick: true);
            Assert.That(yaw, Is.GreaterThan(0));
            float previous = yaw;
            camera.Follow(ref yaw, 1, 0, .1f, true, stick: true);
            Assert.That(yaw, Is.GreaterThan(previous));
            previous = yaw;
            camera.Follow(ref yaw, 0, 1, .1f, true, stick: true);
            Assert.That(yaw, Is.EqualTo(previous));
        }

        [Test]
        public void KeyboardStrafeAndBackpedalNeverTurnTheCameraAfterGamepadInput()
        {
            var prefs = new SettingsPreferences();
            prefs.Set("camera.follow", true);
            prefs.Apply();
            var camera = new LegacyGameplayCameraInput();
            camera.Configure(prefs);
            float yaw = 0;
            camera.Follow(ref yaw, 1, 0, .1f, true, stick: true);
            float previous = yaw;
            for (int i = 0; i < 360; i++) camera.Follow(ref yaw, 1, 0, 1f / 60, true, stick: false);
            camera.Follow(ref yaw, 0, -1, 1f / 60, true, stick: false);
            Assert.That(yaw, Is.EqualTo(previous));
        }

        [Test]
        public void CameraProfilesBlendOffsetsAndHoldTheFarPresetThroughMaximumZoom()
        {
            var prefs = new SettingsPreferences();
            prefs.Set("camera.foot.near_x", -100);
            prefs.Set("camera.foot.mid_x", 0);
            prefs.Set("camera.foot.far_x", 100);
            prefs.Set("camera.vehicle.far_y", 100);
            prefs.Set("camera.vehicle.distance", 10);
            prefs.Apply();
            var camera = new LegacyGameplayCameraInput();
            float distance = camera.Configure(prefs);
            Assert.That(distance, Is.EqualTo(5));
            Assert.That(camera.Shift(1).x, Is.EqualTo(-1));
            Assert.That(camera.Shift(3).x, Is.EqualTo(-.5f));
            Assert.That(camera.Shift(7).x, Is.EqualTo(.5f));
            Assert.That(camera.Shift(9), Is.EqualTo(camera.Shift(15)));
            distance = camera.UpdateDistance(distance, 1f / 60, true, false);
            Assert.That(distance, Is.InRange(5.1f, 9.9f));
            Assert.That(camera.Shift(10).y, Is.InRange(.01f, .99f));
            for (int i = 0; i < 60; i++) distance = camera.UpdateDistance(distance, 1f / 60, true, false);
            Assert.That(camera.Shift(10), Is.EqualTo(Vector3.up));
            Assert.That(distance, Is.EqualTo(10));
            for (int i = 0; i < 60; i++) distance = camera.UpdateDistance(distance, 1f / 60, false, false);
            Assert.That(distance, Is.EqualTo(5));
        }

        [Test]
        public void CameraReadsOnlyEnabledBindingsAndSeparatesPixelMotionFromHeldButtons()
        {
            var map = GameplayInput.Map;
            bool enabled = map.enabled;
            var mouse = InputSystem.AddDevice<Mouse>();
            var keys = InputSystem.AddDevice<Keyboard>();
            var pad = InputSystem.AddDevice<Gamepad>();
            var right = map.FindAction("CameraRight", true);
            var up = map.FindAction("CameraUp", true);
            var zoom = map.FindAction("ZoomIn", true);
            try
            {
                map.Enable();
                InputState.Change(mouse.delta, new Vector2(30, -10));
                Assert.AreEqual(new Vector2(30, -10), GameplayInput.CameraAxes(true).pixels);
                right.ApplyBindingOverride(0, "<Keyboard>/f");
                right.ApplyBindingOverride(1, "<Mouse>/backButton");
                up.ApplyBindingOverride(2, "<Gamepad>/buttonNorth");
                InputState.Change(pad, new GamepadState(GamepadButton.North));
                InputState.Change(keys, new KeyboardState(Key.F));
                var (pixels, held) = GameplayInput.CameraAxes(true);
                Assert.AreEqual(new Vector2(0, -10), pixels);
                Assert.AreEqual(Vector2.one, held);
                InputState.Change(keys, new KeyboardState());
                InputState.Change(mouse, new MouseState().WithButton(MouseButton.Back));
                var (motion, turn) = GameplayInput.Look(false, .1f, 1, false, 5, false, out float horizontal);
                Assert.AreEqual(Vector2.zero, motion);
                Assert.AreEqual(1, horizontal);
                Assert.AreEqual(new Vector2(9, -6), turn);
                right.Disable();
                Assert.AreEqual(0, GameplayInput.CameraAxes(true).held.x);
                InputState.Change(mouse.scroll, Vector2.up);
                Assert.AreEqual(-1, GameplayInput.FocusWheelStep());
                zoom.ApplyBindingOverride(0, "");
                Assert.AreEqual(0, GameplayInput.FocusWheelStep());
            }
            finally
            {
                right.RemoveBindingOverride(0);
                right.RemoveBindingOverride(1);
                up.RemoveBindingOverride(2);
                zoom.RemoveBindingOverride(0);
                if (!enabled) map.Disable();
                else right.Enable();
                InputSystem.RemoveDevice(pad);
                InputSystem.RemoveDevice(keys);
                InputSystem.RemoveDevice(mouse);
            }
        }

        [Test]
        public void ScrollAxesMoveTheCameraThroughTheGameplayBindings()
        {
            var mouse = InputSystem.AddDevice<Mouse>();
            var pad = InputSystem.AddDevice<Gamepad>();
            var zoomIn = GameplayInput.Map.FindAction("ZoomIn", true);
            var zoomOut = GameplayInput.Map.FindAction("ZoomOut", true);
            bool wasIn = zoomIn.enabled, wasOut = zoomOut.enabled;
            try
            {
                zoomIn.Enable();
                zoomOut.Enable();
                InputState.Change(mouse.scroll, Vector2.up * 120);
                Assert.That(GameplayInput.CameraDistance(5, .01f), Is.EqualTo(4.4f).Within(.0001));
                InputState.Change(mouse.scroll, Vector2.down);
                Assert.That(GameplayInput.CameraDistance(5, .01f), Is.EqualTo(5.6f).Within(.0001));
                InputState.Change(mouse.scroll, Vector2.up * 30);
                Assert.That(GameplayInput.CameraDistance(5, .01f), Is.EqualTo(4.85f).Within(.0001));
                InputState.Change(mouse.scroll, Vector2.down * 240);
                Assert.That(GameplayInput.CameraDistance(5, .01f), Is.EqualTo(6.2f).Within(.0001));

                var camera = new LegacyGameplayCameraInput();
                Assert.That(camera.UpdateDistance(5, .01f, focusLocked: true), Is.EqualTo(5));
                InputState.Change(pad, new GamepadState(GamepadButton.LeftShoulder, GamepadButton.DpadUp));
                Assert.That(GameplayInput.CameraDistance(5, .1f, focusLocked: true), Is.EqualTo(4.64f).Within(.0001f));
                InputState.Change(pad, new GamepadState());
                float distance = camera.UpdateDistance(5, 1f / 60);
                Assert.That(distance, Is.InRange(5.01f, 6.19f));
                InputState.Change(mouse.scroll, Vector2.up);
                distance = camera.UpdateDistance(distance, 1f / 60);
                InputState.Change(mouse.scroll, Vector2.zero);
                for (int i = 0; i < 30; i++) distance = camera.UpdateDistance(distance, 1f / 60);
                Assert.That(distance, Is.EqualTo(5.6f).Within(.001f), "Consecutive ticks must accumulate on the desired distance.");
            }
            finally
            {
                if (!wasIn) zoomIn.Disable();
                if (!wasOut) zoomOut.Disable();
                InputSystem.RemoveDevice(pad);
                InputSystem.RemoveDevice(mouse);
            }
        }

        [Test]
        public void ZoomUsesDetentsAndClampsBothControlsAtCameraLimits()
        {
            Assert.That(LegacyGameplayCameraInput.InitialDistance, Is.EqualTo(5));
            Assert.That(LegacyGameplayCameraInput.Zoom(5, -1, -1, 0), Is.EqualTo(4.4f).Within(.0001));
            Assert.That(LegacyGameplayCameraInput.Zoom(5, 2, 0, .2f), Is.EqualTo(6.2f).Within(.0001));
            Assert.That(LegacyGameplayCameraInput.Zoom(5, 0, 1, 1f / 60), Is.EqualTo(5.06f).Within(.0001));
            Assert.That(LegacyGameplayCameraInput.Zoom(1, -1, 0, .02f), Is.EqualTo(1));
            Assert.That(LegacyGameplayCameraInput.Zoom(15, 1, 0, .02f), Is.EqualTo(15));
        }

        [Test]
        public void CameraAdaptsPixelMotionThroughTheOriginalMouseAxesAndSensitivity()
        {
            var look = LegacyGameplayCameraInput.Look(new Vector2(100, 50));
            Assert.That(look.x, Is.EqualTo(36).Within(.0001));
            Assert.That(look.y, Is.EqualTo(-9).Within(.0001));
            var configured = LegacyGameplayCameraInput.Look(new Vector2(100, 50), .5f, true);
            Assert.That(configured.x, Is.EqualTo(18).Within(.0001));
            Assert.That(configured.y, Is.EqualTo(4.5f).Within(.0001));
        }
    }
}
