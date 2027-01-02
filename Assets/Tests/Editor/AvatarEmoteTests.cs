using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.Creation;
using FFOne.Network;
using FFOne.Tutorial;
using FFOne.UI;
using FFOne.World;
using NUnit.Framework;
using UnityEngine;

namespace FFOne.Tests
{
    public sealed class AvatarEmoteTests
    {
        const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        GameObject root;
        NativeAvatarPreview avatar;

        [SetUp]
        public void SetUp()
        {
            root = new GameObject("Avatar emote replies");
            avatar = root.AddComponent<NativeAvatarPreview>();
        }

        [TearDown]
        public void TearDown() => UnityEngine.Object.DestroyImmediate(root);

        [Test]
        public void OnlyCancelledRepeatsConsumeAnEchoInRequestOrder()
        {
            void Send(int code, bool repeat) =>
                avatar.SendEmoteAsync(code, repeat, _ => Task.CompletedTask).GetAwaiter().GetResult();

            Send(22, false);
            Send(22, true);
            Send(31, true);
            avatar.CancelEmote();
            Send(22, false);
            Assert.True(avatar.AcceptEmoteReply(6, out _));
            Assert.False(avatar.AcceptEmoteReply(31, out _));
            Assert.True(avatar.AcceptEmoteReply(22, out _));
            Assert.False(avatar.AcceptEmoteReply(22, out _));
            Assert.True(avatar.AcceptEmoteReply(22, out _));
            Assert.True(avatar.AcceptEmoteReply(31, out _));

            Send(17, true);
            avatar.CancelEmote();
            avatar.ResetEmotes();
            Assert.True(avatar.AcceptEmoteReply(17, out _));
        }

        [Test]
        public void FailedOrCancelledWritesLeaveNoSuppression()
        {
            Assert.Throws<InvalidOperationException>(() => avatar.SendEmoteAsync(6, true, _ =>
            {
                avatar.CancelEmote();
                return Task.FromException(new InvalidOperationException());
            }).GetAwaiter().GetResult());
            Assert.Throws<OperationCanceledException>(() => avatar.SendEmoteAsync(6, true, _ =>
                throw new OperationCanceledException()).GetAwaiter().GetResult());
            avatar.CancelEmote();
            Assert.True(avatar.AcceptEmoteReply(6, out _));
        }

        void ApplyAvatar(int gender, int pants = 0, int weapon = 0, int eyeColor = 1, int faceStyle = 0,
            int hairStyle = 0, AvatarVoice voice = AvatarVoice.Auto)
        {
            var catalog = new CreationCatalog();
            int Choice(string category) => (int)catalog.Choices(category, gender)[0]["value"];
            var character = CreationCatalog.Preview(new CharacterCreation
            {
                Style = new CharacterStyle { Gender = gender, FaceStyle = faceStyle == 0 ? Choice("face") : faceStyle,
                    HairStyle = hairStyle == 0 ? Choice("hair") : hairStyle, EyeColor = eyeColor },
                UpperBodyId = Choice("shirt"), LowerBodyId = pants > 0 ? pants : Choice("pants"), FootId = Choice("shoes")
            });
            character.Equipment[0] = new EquipmentItem { ItemType = 0, ItemId = weapon };
            character.Voice = voice;
            avatar.Apply(character);
            Assert.True(avatar.IsReady, avatar.LastError);
        }

        Material FaceDecal() => root.GetComponentsInChildren<SkinnedMeshRenderer>()
            .SelectMany(renderer => renderer.sharedMaterials)
            .Single(material => material.name.Contains("_face_") && material.renderQueue == 2901);

        [TestCase(1, 1, "m_face_008_i")]
        [TestCase(2, CharacterStyle.RgbTag | 0x3388cc, "f_face_008_i")]
        public void BlinkBrieflyUsesSleepingEyesAndRestoresTheSelectedFace(int gender, int eyeColor, string sleeping)
        {
            ApplyAvatar(gender, eyeColor: eyeColor);
            var face = FaceDecal();
            var original = face.GetTexture("_MainTex");
            var tint = face.GetVector("_IrisTint");
            if (ColorPalette.IsCustom(eyeColor)) Assert.That(tint.w, Is.EqualTo(1));
            avatar.TickBlink(14.99f);
            Assert.That(face.GetVector("_BlinkBrow"), Is.EqualTo(Vector4.zero));
            Assert.That(face.GetTexture("_MainTex"), Is.SameAs(original));
            avatar.TickBlink(17.01f);
            Assert.That(face.GetTexture("_BlinkEyes").name, Is.EqualTo(sleeping));
            Assert.That(face.GetVector("_BlinkBrow").x, Is.Positive);
            Assert.That(face.GetTexture("_MainTex"), Is.SameAs(original));
            Assert.That(face.GetVector("_IrisTint"), Is.EqualTo(tint));
            avatar.TickBlink(.05f);
            Assert.That(face.GetVector("_BlinkBrow").x, Is.Positive);
            avatar.TickBlink(.06f);
            Assert.That(face.GetVector("_BlinkBrow"), Is.EqualTo(Vector4.zero));
            Assert.That(face.GetTexture("_MainTex"), Is.SameAs(original));
            Assert.That(face.GetVector("_IrisTint"), Is.EqualTo(tint));

            avatar.TickBlink(32);
            LifecycleTest.Invoke(avatar, "OnDisable");
            Assert.That(face.GetVector("_BlinkBrow"), Is.EqualTo(Vector4.zero));
            Assert.That(face.GetTexture("_MainTex"), Is.SameAs(original));
            Assert.That(face.GetVector("_IrisTint"), Is.EqualTo(tint));
            avatar.TickBlink(32);
            Assert.That(face.GetVector("_BlinkBrow").x, Is.Positive);
            avatar.PlayEmote(4, "en", 0, null);
            avatar.TickBlink(.01f);
            Assert.That(face.GetVector("_BlinkBrow"), Is.EqualTo(Vector4.zero));
            Assert.That(face.GetTexture("_MainTex"), Is.SameAs(original));
            avatar.CancelEmote();
            avatar.PlayerAnimation.Play("die");
            avatar.TickBlink(32);
            Assert.That(face.GetVector("_BlinkBrow"), Is.EqualTo(Vector4.zero));
            Assert.That(face.GetTexture("_MainTex"), Is.SameAs(original));
        }

        [Test]
        public void EachBlinkChoosesANewDelayBetweenFifteenAndThirtyTwoSeconds()
        {
            var state = UnityEngine.Random.state;
            try
            {
                UnityEngine.Random.InitState(17);
                ApplyAvatar(1);
                var face = FaceDecal();
                var delays = new int[8];
                for (int i = 0; i < delays.Length; i++)
                {
                    for (int second = 1; second <= 32; second++)
                    {
                        avatar.TickBlink(1);
                        if (face.GetVector("_BlinkBrow").x == 0) continue;
                        delays[i] = second;
                        break;
                    }
                    Assert.That(delays[i], Is.InRange(15, 32));
                    avatar.TickBlink(.11f);
                }
                Assert.That(delays.Distinct().Count(), Is.GreaterThan(1));
            }
            finally { UnityEngine.Random.state = state; }
        }

        [TestCase(1, true)]
        [TestCase(2, true)]
        [TestCase(163, true)]
        [TestCase(54, false)]
        [TestCase(191, false)]
        public void GeneratedNpcsBlinkOnlyOnCompatibleFaceDecals(int appearance, bool compatible)
        {
            avatar.ApplyHnpc(appearance);
            Assert.That(avatar.IsReady, Is.True, avatar.LastError);
            var face = FaceDecal();
            var original = face.mainTexture;
            avatar.TickBlink(14.99f);
            Assert.That(face.GetVector("_BlinkBrow"), Is.EqualTo(Vector4.zero));
            avatar.TickBlink(17.01f);
            Assert.That(face.GetVector("_BlinkBrow").x > 0, Is.EqualTo(compatible));
            Assert.That(face.mainTexture, Is.SameAs(original));
            avatar.TickBlink(.11f);
            Assert.That(face.GetVector("_BlinkBrow"), Is.EqualTo(Vector4.zero));
        }

        [TestCase(1, 13, 8, "m_face_008_h")]
        [TestCase(2, 14, 10, "f_face_008_j")]
        public void ChangingToAClosedExpressionDuringABlinkKeepsIt(int gender, int faceStyle, int eyeColor, string expression)
        {
            ApplyAvatar(gender);
            avatar.TickBlink(32);
            ApplyAvatar(gender, eyeColor: eyeColor, faceStyle: faceStyle);
            var face = FaceDecal();
            avatar.TickBlink(32);
            Assert.That(face.GetVector("_BlinkBrow"), Is.EqualTo(Vector4.zero));
            Assert.That(face.GetTexture("_MainTex").name, Is.EqualTo(expression));
            avatar.Clear();
            avatar.TickBlink(32);
        }

        [Test]
        public void VoiceChoiceSurvivesPreviewSnapshotsAndChangesBankIndependentlyOfBody()
        {
            var source = new FFOne.Network.CharacterInfo { Voice = AvatarVoice.Female };
            var copy = NativeAvatarPreview.Snapshot(source);
            Assert.That(copy.MaleVoice, Is.False);
            source.Voice = AvatarVoice.Auto;
            Assert.That(source.MaleVoice, Is.True);
            Assert.That(copy.Voice, Is.EqualTo(AvatarVoice.Female));
            string path = null;
            avatar.VoicePlayed += (key, _) => path = key;
            ApplyAvatar(1, voice: AvatarVoice.Female);
            avatar.PlayDamageVoice(AvatarDamage.Hit, "en", 1);
            Assert.That(path, Does.StartWith("audio/voice/en/f_avatar/avatar_hurt"));
            ApplyAvatar(1, voice: AvatarVoice.Auto);
            avatar.PlayDamageVoice(AvatarDamage.Hit, "en", 1);
            Assert.That(path, Does.StartWith("audio/voice/en/m_avatar/avatar_hurt"));
        }

        [Test]
        public void RestingSidePonyFollowsWindFromEveryHeading()
        {
            ApplyAvatar(2, hairStyle: 27);
            var motion = avatar.PlayerAnimation;
            motion.Play("stand1", true);
            motion.Animator.Update(.25f);
            avatar.FinishPose();
            var joints = motion.GetComponentsInChildren<SkinnedMeshRenderer>()
                .SelectMany(renderer => renderer.bones).Distinct().ToArray();
            var anchor = joints.Single(b => b.name == "Twinhair[L]00");
            var tip = joints.Single(b => b.name == "Twinhair[L]01");
            var wind = new WorldWind();
            try
            {
                for (int yaw = 0; yaw < 360; yaw += 45)
                {
                    root.transform.rotation = Quaternion.Euler(0, yaw, 0);
                    wind.Advance(yaw, .016f, 0, 0);
                    for (int frame = 0; frame < 24; frame++) avatar.TickHair(.016f);
                    var rest = tip.position - anchor.position;
                    wind.Advance(yaw + 1, .016f, 0, 8);
                    avatar.TickHair(.016f);
                    var blown = tip.position - anchor.position;
                    var offset = Vector3.ProjectOnPlane(blown - rest, Vector3.up);
                    Assert.That(Vector3.Dot(offset.normalized, wind.Flow.normalized), Is.GreaterThan(.85f), $"yaw {yaw}");
                    Assert.That(blown.magnitude, Is.EqualTo(rest.magnitude).Within(.0001f));
                }
            }
            finally { wind.Stop(); }
        }

        [Test]
        public void TwinTailsLagBehindTheHeadButResetAfterATeleport()
        {
            ApplyAvatar(2, hairStyle: 28);
            var bones = avatar.PlayerAnimation.GetComponentsInChildren<SkinnedMeshRenderer>()
                .SelectMany(renderer => renderer.bones)
                .Where(b => b.name.StartsWith("Twinhair") && b.name.EndsWith("00")).Distinct().ToArray();
            Assert.That(bones.Length, Is.EqualTo(2));
            avatar.TickHair(.016f);
            var first = bones.Select(b => b.localRotation).ToArray();
            root.transform.position += Vector3.forward * .08f;
            avatar.TickHair(.016f);
            for (int i = 0; i < bones.Length; i++)
                Assert.That(Quaternion.Angle(first[i], bones[i].localRotation), Is.InRange(2f, 38f));
            root.transform.position += Vector3.forward * 20;
            avatar.TickHair(.016f);
            for (int i = 0; i < bones.Length; i++)
                Assert.That(Quaternion.Angle(first[i], bones[i].localRotation), Is.LessThan(.1f));
        }

        [Test]
        public void TwinTailsSettleDuringIdleAndResumeOnMovementFarFromWorldOrigin()
        {
            root.transform.position = new Vector3(6320, -55, 1871);
            ApplyAvatar(2, hairStyle: 28);
            var motion = avatar.PlayerAnimation;
            motion.Play("stand1", true);
            var joints = motion.GetComponentsInChildren<SkinnedMeshRenderer>()
                .SelectMany(renderer => renderer.bones)
                .Where(b => b.name.StartsWith("Twinhair")).Distinct().ToArray();
            Assert.That(joints.Length, Is.GreaterThanOrEqualTo(2));
            Quaternion[] settled = null;
            for (int frame = 0; frame < 150; frame++)
            {
                float delta = frame % 2 == 0 ? 1f / 30 : 1f / 120;
                motion.Animator.Update(delta);
                avatar.FinishPose();
                avatar.TickHair(delta);
                if (frame == 50) settled = joints.Select(b => b.localRotation).ToArray();
                if (frame <= 50) continue;
                for (int i = 0; i < joints.Length; i++)
                    Assert.That(Quaternion.Angle(settled[i], joints[i].localRotation), Is.LessThan(.1f), joints[i].name);
            }
            root.transform.position += Vector3.forward * .08f;
            avatar.TickHair(.016f);
            Assert.True(joints.Where((joint, i) => Quaternion.Angle(settled[i], joint.localRotation) > 2).Any());
        }

        [TestCase(false)]
        [TestCase(true)]
        public void VehicleTrailsReleaseBothGraphicsBuffersWhenRemoved(bool destroyAvatar)
        {
            ApplyAvatar(1);
            Assert.True(avatar.SetPersonalVehicle(1), avatar.LastError);
            var effects = avatar.PersonalVehicleObject.GetComponentsInChildren<TutorialEffectPlayback>(true);
            Assert.That(effects, Has.Length.EqualTo(2));
            var field = typeof(NativeWoundTrail).GetField("history", PrivateInstance);
            var buffers = effects.Select(effect => (GraphicsBuffer)field.GetValue(effect.Trail)).ToArray();
            var materials = effects.Select(effect => effect.Trail.Renderer.sharedMaterial).ToArray();
            Assert.AreNotSame(buffers[0], buffers[1]);
            foreach (var buffer in buffers) Assert.True(buffer.IsValid());

            if (destroyAvatar) UnityEngine.Object.DestroyImmediate(root);
            else Assert.True(avatar.SetPersonalVehicle(0), avatar.LastError);

            foreach (var buffer in buffers) Assert.False(buffer.IsValid());
            foreach (var material in materials) Assert.False(material);
        }

        [TestCase(1, 18f)]
        [TestCase(2, -18f)]
        public void BoardSlopeKeepsBothToeContactsAndReleasesLegsWhenAirborne(int gender, float degrees)
        {
            ApplyAvatar(gender);
            Assert.True(avatar.SetPersonalVehicle(1), avatar.LastError);
            avatar.PlayerAnimation.Animator.Update(.25f);
            avatar.FinishPose();
            var board = avatar.PersonalVehicleObject.transform;
            var toes = new[] { "leftFoot", "rightFoot" }.Select(name =>
                (Transform)typeof(NativeAvatarPreview).GetField(name, PrivateInstance).GetValue(avatar)).ToArray();
            var contact = toes.Select(t => board.InverseTransformPoint(t.position)).ToArray();
            var rest = toes.Select(t => t.parent.rotation).ToArray();
            var normal = Quaternion.Euler(degrees, 0, 0) * Vector3.up;
            avatar.UpdateVehicleTilt(normal, Vector3.zero, false, .25f);
            for (int frame = 0; frame < 2; frame++)
            {
                avatar.FinishPose();
                for (int i = 0; i < toes.Length; i++)
                {
                    Assert.That(Vector3.Distance(contact[i], board.InverseTransformPoint(toes[i].position)), Is.LessThan(.005f));
                    Assert.That(Quaternion.Angle(rest[i], toes[i].parent.rotation), Is.EqualTo(Mathf.Abs(degrees)).Within(.1f));
                }
            }
            avatar.UpdateVehicleTilt(normal, Vector3.zero, true, .016f);
            avatar.FinishPose();
            for (int i = 0; i < toes.Length; i++)
                Assert.That(Quaternion.Angle(rest[i], toes[i].parent.rotation), Is.LessThan(.1f));
        }

        [TestCase(300, 24, 53, 84, 30)]
        [TestCase(20, 296, -46, -84, -30)]
        [TestCase(300, 25, 30, 0, 0)]
        [TestCase(20, 295, -30, 0, 0)]
        [TestCase(0, 181, 20, 0, 0)]
        [TestCase(350, 5, -12, 15, -12)]
        public void HeadTrackingLimitsPitchAndReturnsForwardBeyondEitherShoulder(
            float actorYaw, float yaw, float pitch, float expectedYaw, float expectedPitch)
        {
            var camera = Quaternion.Euler(pitch, yaw, 0) * Vector3.forward;
            var angles = NativeAvatarPreview.HeadAngles(Quaternion.Euler(0, -actorYaw, 0) * camera);
            Assert.That(angles.y, Is.EqualTo(expectedYaw).Within(.001f));
            Assert.That(angles.x, Is.EqualTo(expectedPitch).Within(.001f));
        }

        [Test]
        public void HeadTurnsHaveLimitedSpeedAndEaseIntoTheTargetWithoutOvershooting()
        {
            var from = new Vector2(0, 84);
            Assert.That(NativeAvatarPreview.TurnHead(from, default, .1f).y, Is.EqualTo(30).Within(.001f));
            var to = new Vector2(-30, -84);
            var first = NativeAvatarPreview.TurnHead(from, to, .016f);
            Assert.That(Vector2.Distance(from, first), Is.EqualTo(8.64f).Within(.001f));
            Assert.That(NativeAvatarPreview.TurnHead(default, Vector2.right, .016f).x, Is.InRange(.2f, .4f));
            Assert.That(NativeAvatarPreview.TurnHead(from, to, 1), Is.EqualTo(to));
        }

        [TestCase(1)]
        [TestCase(2)]
        public void HeadTrackingUsesTheRigGazeAndReleasesTheClipPose(int gender)
        {
            ApplyAvatar(gender);
            var head = (Transform)typeof(NativeAvatarPreview).GetField("head", PrivateInstance).GetValue(avatar);
            var gaze = (Vector3)typeof(NativeAvatarPreview).GetField("headForward", PrivateInstance).GetValue(avatar);
            var animated = head.localRotation;
            var npc = new GameObject("Tall speaker").transform;
            npc.SetParent(root.transform, false);
            npc.localPosition = new Vector3(1, 0, 1);
            avatar.SetLookTarget(npc, head.position.y + 4);
            avatar.TickHeadTracking(1);
            var expected = Quaternion.Euler(-30, 45, 0) * Vector3.forward;
            Assert.That(Vector3.Angle(expected, head.TransformDirection(gaze)), Is.LessThan(.1f));
            LifecycleTest.Invoke(avatar, "Update");
            Assert.That(Quaternion.Angle(animated, head.localRotation), Is.LessThan(.1f));
            avatar.SetLookTarget(null);
            avatar.TickHeadTracking(.016f);
            Assert.That(Vector3.Angle(expected, head.TransformDirection(gaze)), Is.InRange(.1f, 10f));
            LifecycleTest.Invoke(avatar, "Update");
            avatar.TickHeadTracking(1);
            Assert.That(Quaternion.Angle(animated, head.localRotation), Is.LessThan(.1f));

            npc.rotation = Quaternion.Euler(50, -60, 0);
            avatar.SetLookTarget(npc);
            avatar.TickHeadTracking(1);
            expected = Quaternion.Euler(30, -60, 0) * Vector3.forward;
            Assert.That(Vector3.Angle(expected, head.TransformDirection(gaze)), Is.LessThan(.1f));
            LifecycleTest.Invoke(avatar, "OnDisable");
            Assert.That(Quaternion.Angle(animated, head.localRotation), Is.LessThan(.1f));
        }

        [Test]
        public void HeadTrackingWakesIdleHairAndReleasesItAtTheNewGaze()
        {
            ApplyAvatar(2, hairStyle: 28);
            avatar.PlayerAnimation.Play("stand1", true);
            var joints = avatar.PlayerAnimation.GetComponentsInChildren<SkinnedMeshRenderer>()
                .SelectMany(renderer => renderer.bones)
                .Where(b => b.name.StartsWith("Twinhair")).Distinct().ToArray();
            Assert.IsNotEmpty(joints);
            const float delta = 1f / 60;
            void Tick()
            {
                LifecycleTest.Invoke(avatar, "Update");
                avatar.FinishPose();
                avatar.TickHeadTracking(delta);
                avatar.TickHair(delta);
            }
            for (int i = 0; i < 40; ++i) Tick();
            var rest = joints.Select(b => b.localRotation).ToArray();
            var target = new GameObject("Tracking target").transform;
            target.SetParent(root.transform, false);
            target.localPosition = new Vector3(3, 0, 1);
            avatar.SetLookTarget(target, avatar.Head.position.y + 2);
            for (int i = 0; i < 6; ++i) Tick();
            Assert.True(joints.Where((joint, i) => Quaternion.Angle(rest[i], joint.localRotation) > 1).Any());
            for (int i = 0; i < 120; ++i) Tick();
            for (int i = 0; i < joints.Length; ++i)
                Assert.That(Quaternion.Angle(rest[i], joints[i].localRotation), Is.LessThan(.1f));
        }

        [Test]
        public void FusionPortalTrackingTurnsSidewaysWithoutLookingUp()
        {
            ApplyAvatar(1);
            var gate = new GameObject("Gate").transform;
            gate.SetParent(root.transform, false);
            gate.localPosition = new Vector3(1, 0, 1);
            var gaze = (Vector3)typeof(NativeAvatarPreview).GetField("headForward", PrivateInstance).GetValue(avatar);
            var camera = new ConversationCamera();
            camera.TrackSpeaker(avatar, gate, null, avatar.Head.position.y + 5, false, horizontalOnly: true);
            avatar.TickHeadTracking(1);
            Assert.That(Vector3.Angle(gate.localPosition, avatar.Head.TransformDirection(gaze)), Is.LessThan(.1f));
            LifecycleTest.Invoke(avatar, "Update");
            camera.TrackSpeaker(avatar, gate, null, avatar.Head.position.y + 5, false);
            avatar.TickHeadTracking(1);
            Assert.That(Vector3.Angle(gate.localPosition, avatar.Head.TransformDirection(gaze)), Is.EqualTo(30).Within(.1f));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void DialogueLooksAtTheSpeakerWithProximityTrackingOff(bool station)
        {
            ApplyAvatar(1);
            var world = root.AddComponent<NetworkWorldController>();
            var replicas = root.AddComponent<NetworkWorldEntities>();
            typeof(NetworkWorldController).GetField("avatar", PrivateInstance).SetValue(world, avatar);
            typeof(NetworkWorldController).GetProperty(nameof(world.Replicas)).SetValue(world, replicas);
            var views = (System.Collections.Generic.Dictionary<(WorldEntityKind, int), NetworkEntityView>)
                typeof(NetworkWorldEntities).GetField("views", PrivateInstance).GetValue(replicas);
            var speaker = new GameObject("Speaker").AddComponent<NetworkEntityView>();
            speaker.transform.SetParent(root.transform, false);
            speaker.transform.localPosition = new Vector3(4, 0, 4);
            speaker.Entity = new WorldEntity { Kind = WorldEntityKind.Npc, Id = 1, Hp = 100 };
            speaker.Definition = station ? WorldNpcCatalog.Load().Find(639) : new WorldNpcDefinition { Team = 1, Height = 2 };
            var head = new GameObject("Bip01 Head").transform;
            head.SetParent(speaker.transform, false);
            head.localPosition = Vector3.up * (avatar.Head.position.y + (station ? 3 : 0));
            speaker.BindNpcRig(null);
            views.Add((WorldEntityKind.Npc, 1), speaker);
            world.ConversationNpcId = 1;
            world.InputBlocked = true;
            LifecycleTest.Invoke(world, "LateUpdate");
            avatar.TickHeadTracking(1);
            var gaze = (Vector3)typeof(NativeAvatarPreview).GetField("headForward", PrivateInstance).GetValue(avatar);
            Assert.That(Vector3.Angle(new Vector3(1, 0, 1), avatar.Head.TransformDirection(gaze)), Is.LessThan(.1f));
            Assert.That(head.GetComponent<NpcDialogueLook>(), Is.Null);
            LifecycleTest.Invoke(avatar, "Update");
            world.ConversationNpcId = null;
            LifecycleTest.Invoke(world, "LateUpdate");
            Assert.That(typeof(NativeAvatarPreview).GetField("lookTarget", PrivateInstance).GetValue(avatar), Is.Null);
        }

        [TestCase(1)]
        [TestCase(-1)]
        public void ExperimentalNpcLookAddsOnlyPitchAndRestoresTheClip(int side)
        {
            var speaker = new GameObject("Speaker").transform;
            speaker.SetParent(root.transform, false);
            speaker.rotation = Quaternion.Euler(0, 67, 0);
            var head = new GameObject("Head").transform;
            head.SetParent(speaker, false);
            head.localRotation = Quaternion.Euler(10, -5, 3);
            var animated = head.rotation;
            var shot = new ConversationCamera();
            var view = new GameObject("Dialogue camera").AddComponent<Camera>();
            view.transform.SetParent(root.transform, false);
            shot.Frame(view, root.transform, speaker, 2, .5f, turnSpeaker: false, shot: DialogueCameraMode.Shoulder);
            shot.TrackSpeaker(avatar, speaker, head, head.position.y, true);
            var look = head.GetComponent<NpcDialogueLook>();
            look.Aim(head.position + speaker.forward + side * Vector3.up * 10, 1);
            var expected = Quaternion.AngleAxis(-side * 30, speaker.right) * animated;
            Assert.That(Quaternion.Angle(expected, head.rotation), Is.LessThan(.1f));
            LifecycleTest.Invoke(look, "Update");
            Assert.That(Quaternion.Angle(animated, head.rotation), Is.LessThan(.1f));
            shot.Restore();
            Assert.False(look.enabled);
        }

        [Test]
        public void NpcLookRequiresTheCurrentShoulderShotAndStopsOnCameraChange()
        {
            var view = new GameObject("Dialogue camera").AddComponent<Camera>();
            view.transform.SetParent(root.transform, false);
            var speaker = new GameObject("Speaker").transform;
            speaker.SetParent(root.transform, false);
            speaker.localPosition = Vector3.forward * 3;
            var head = new GameObject("Head").transform;
            head.SetParent(speaker, false);
            var shot = new ConversationCamera();
            void Track() => shot.TrackSpeaker(avatar, speaker, head, head.position.y, true);

            shot.Frame(view, root.transform, speaker, 2, .5f, shot: DialogueCameraMode.Normal);
            Track();
            Assert.IsNull(head.GetComponent<NpcDialogueLook>());
            shot.Frame(view, root.transform, speaker, 2, .5f, shot: DialogueCameraMode.Shoulder);
            Track();
            var look = head.GetComponent<NpcDialogueLook>();
            Assert.True(look.enabled);
            shot.Frame(view, root.transform, speaker, 2, .5f, shot: DialogueCameraMode.Stationary);
            Track();
            Assert.False(look.enabled);
            shot.Frame(view, root.transform, speaker, 2, .5f, shot: DialogueCameraMode.Shoulder);
            Track();
            Assert.True(look.enabled);
            shot.Restore();
            Track();
            Assert.False(look.enabled);
        }

        [Test]
        public void NanoComKeepsThePreviousGazeGoalUntilTrackingResumes()
        {
            ApplyAvatar(1);
            var head = (Transform)typeof(NativeAvatarPreview).GetField("head", PrivateInstance).GetValue(avatar);
            var gaze = (Vector3)typeof(NativeAvatarPreview).GetField("headForward", PrivateInstance).GetValue(avatar);
            var npc = new GameObject("Speaker").transform;
            npc.SetParent(root.transform, false);
            npc.localPosition = new Vector3(1, 0, 1);
            avatar.SetLookTarget(npc, head.position.y);
            avatar.TickHeadTracking(.001f);
            LifecycleTest.Invoke(avatar, "Update");

            var world = root.AddComponent<NetworkWorldController>();
            typeof(NetworkWorldController).GetField("avatar", PrivateInstance).SetValue(world, avatar);
            typeof(NetworkWorldController).GetProperty(nameof(world.View)).SetValue(world, root.AddComponent<Camera>());
            world.Preferences["display"]["head_tracking"] = true;
            world.InputBlocked = world.NanoComOpen = true;
            LifecycleTest.Invoke(world, "LateUpdate");
            UnityEngine.Object.DestroyImmediate(npc.gameObject);
            LifecycleTest.Invoke(world, "LateUpdate");
            avatar.TickHeadTracking(1);
            Assert.That(Vector3.Angle(new Vector3(1, 0, 1), head.TransformDirection(gaze)), Is.LessThan(.1f));

            LifecycleTest.Invoke(avatar, "Update");
            avatar.SetLookTarget(world.View.transform);
            avatar.TickHeadTracking(1);
            Assert.That(Vector3.Angle(Vector3.forward, head.TransformDirection(gaze)), Is.LessThan(.1f));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void SkirtProjectionReleasesItsBufferAndBakedMeshes(bool reactivate)
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null || SystemInfo.graphicsShaderLevel < 45)
                Assert.Ignore("The skirt projection needs structured buffers.");
            ApplyAvatar(2, pants: 160);
            avatar.FixSkirt = true;
            avatar.PlayEmote(22, "en", 0, null);
            avatar.PlayerAnimation.Animator.Update(.25f);
            LifecycleTest.Invoke(avatar, "LateUpdate");
            var skirt = typeof(NativeAvatarPreview).GetField("skirtPose", PrivateInstance).GetValue(avatar);
            T Get<T>(string name) => (T)skirt.GetType().GetField(name, PrivateInstance).GetValue(skirt);
            var buffer = Get<GraphicsBuffer>("clothBuffer");
            var fabric = Get<Mesh>("fabricBake");
            var legs = Get<Mesh>("legBake");
            Assert.True(buffer.IsValid());
            Assert.True(fabric && legs);
            if (reactivate)
            {
                root.SetActive(false);
                Assert.False(buffer.IsValid());
                root.SetActive(true);
                LifecycleTest.Invoke(avatar, "LateUpdate");
                buffer = Get<GraphicsBuffer>("clothBuffer");
                Assert.True(buffer.IsValid());

                ApplyAvatar(2, pants: 315);
                Assert.False(buffer.IsValid(), "Changing the fabric must detach its old projection.");
                LifecycleTest.Invoke(avatar, "LateUpdate");
                buffer = Get<GraphicsBuffer>("clothBuffer");
                Assert.True(buffer.IsValid());
            }

            UnityEngine.Object.DestroyImmediate(root);
            Assert.False(buffer.IsValid());
            Assert.False(fabric);
            Assert.False(legs);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void RigDestructionReleasesGeneratedMaterialsAndSwordMesh(bool replaceRig)
        {
            ApplyAvatar(1, weapon: 165);
            var sword = avatar.PlayerAnimation.transform.Find("Sword trail");
            var blade = sword.GetComponent<MeshFilter>().sharedMesh;
            var bladeMaterial = sword.GetComponent<MeshRenderer>().sharedMaterial;
            var face = FaceDecal();
            Assert.True(avatar.SetPersonalVehicle(1), avatar.LastError);
            var board = avatar.PersonalVehicleObject.GetComponentInChildren<MeshRenderer>().sharedMaterial;
            Assert.True(blade && bladeMaterial && face && board);

            if (replaceRig) ApplyAvatar(2);
            else UnityEngine.Object.DestroyImmediate(root);

            Assert.False(blade);
            Assert.False(bladeMaterial);
            Assert.False(face);
            Assert.False(board);
            if (replaceRig) Assert.True(FaceDecal());
        }

        [Test]
        public void NpcPreviewDestructionReleasesOnlyGeneratedMaterials()
        {
            avatar.ApplyHnpc(1);
            Assert.True(avatar.IsReady, avatar.LastError);
            var face = FaceDecal();
            var texture = face.mainTexture;
            UnityEngine.Object.DestroyImmediate(root);
            Assert.False(face);
            Assert.True(texture);
        }

        [TestCase(160)]
        [TestCase(180)]
        [TestCase(265)]
        [TestCase(660)]
        public void SittingMovesSkirtPanelsWithTheThighsAndReleasesThemOnExit(int pants)
        {
            ApplyAvatar(2, pants);
            var panel = avatar.PlayerAnimation.GetComponentsInChildren<Transform>()
                .First(t => t.name == "Bip01 Skirt front");
            var rest = panel.localRotation;
            avatar.PlayEmote(22, "en", 0, null);
            avatar.PlayerAnimation.Animator.Update(.25f);
            avatar.FinishPose();
            Assert.That(Quaternion.Angle(rest, panel.localRotation), Is.GreaterThan(60f));
            Assert.That(panel.localPosition.magnitude, Is.LessThan(.25f));
            avatar.CancelEmote();
            Assert.That(Quaternion.Angle(rest, panel.localRotation), Is.LessThan(.1f));
        }

        [TestCase(1, 0, false)]
        [TestCase(2, 1, false)]
        [TestCase(1, 4, true)]
        public void PlayerStunKeepsTheVehiclePoseAndPlaysOneContactSound(int gender, int vehicle, bool remote)
        {
            const int stun = 1 << 9;
            ApplyAvatar(gender);
            if (vehicle > 0) Assert.True(avatar.SetPersonalVehicle(vehicle), avatar.LastError);
            NetworkEntityView replica = null;
            if (remote)
            {
                replica = root.AddComponent<NetworkEntityView>();
                replica.Avatar = avatar;
                replica.Entity = new WorldEntity { Kind = WorldEntityKind.Player, Hp = 100, ConditionFlags = stun };
            }
            var presentation = root.AddComponent<NativeBuffPresentation>();
            typeof(NativeBuffPresentation).GetMethod("Awake", PrivateInstance).Invoke(presentation, null);
            var tick = typeof(NativeBuffPresentation).GetMethod("LateUpdate", PrivateInstance);
            avatar.MotionVoiceSettings = () => ("en", 0, .6f);
            int contacts = 0;
            avatar.VoicePlayed += (key, source) =>
            {
                if (key.EndsWith("stun_root_generic", StringComparison.Ordinal)) ++contacts;
            };
            presentation.SetCondition(stun, null);
            void Expect(string clip)
            {
                for (int i = 0; i < 10; ++i)
                {
                    if (replica) replica.PresentPlayerMovement();
                    tick.Invoke(presentation, null);
                    avatar.PlayerAnimation.Animator.Update(.05f);
                }
                var state = avatar.PlayerAnimation.Animator.GetCurrentAnimatorStateInfo(0);
                Assert.True(state.IsName(clip), clip);
                if (clip == "stun") Assert.That(state.normalizedTime, Is.GreaterThan(.1f));
                Assert.AreEqual(1, contacts);
                Assert.That(presentation.ActiveLoops[10].name, Is.EqualTo("Native combat ES366"));
            }
            Expect(vehicle == 0 ? "stun" : avatar.LocomotionClip("stand1"));
            if (vehicle == 0) return;
            var effect = presentation.ActiveLoops[10];
            if (replica) replica.Entity.MoveDirection = 1;
            else avatar.UpdateVehicleTravel(0, 1, true, false, .05f);
            Expect(avatar.LocomotionClip("run"));
            Assert.True(avatar.SetPersonalVehicle(0), avatar.LastError);
            Expect("stun");
            Assert.True(avatar.SetPersonalVehicle(vehicle), avatar.LastError);
            if (replica) replica.Entity.MoveDirection = 0;
            Expect(avatar.LocomotionClip("stand1"));
            Assert.That(presentation.ActiveLoops[10], Is.SameAs(effect));
        }

        void AssertWeaponVisible(bool expected)
        {
            Assert.IsNull(avatar.LastError);
            var weapon = avatar.WeaponModel;
            Assert.IsNotNull(weapon);
            var renderers = weapon.GetComponentsInChildren<Renderer>(true);
            Assert.IsNotEmpty(renderers);
            foreach (var renderer in renderers)
                Assert.AreEqual(expected, renderer.enabled, renderer.name);
        }

        [Test]
        public void ChangingWeaponsDuringAnEmoteKeepsTheReplacementHiddenUntilUnholstered()
        {
            ApplyAvatar(1, weapon: 165);
            AssertWeaponVisible(true);
            var original = avatar.WeaponModel;
            avatar.PlayEmote(22, "en", 0, null);
            AssertWeaponVisible(false);
            ApplyAvatar(1, weapon: 23);
            Assert.AreNotSame(original, avatar.WeaponModel);
            AssertWeaponVisible(false);
            avatar.SetWeaponHolstered(true);
            Assert.True(avatar.CancelEmote());
            AssertWeaponVisible(false);
            avatar.SetWeaponHolstered(false);
            AssertWeaponVisible(true);
        }

        [Test]
        public void SkywayZiplineAndLauncherKeepWeaponsHiddenAcrossTransfers()
        {
            ApplyAvatar(2, weapon: 165);
            avatar.SetSkywayPresentation(true);
            AssertWeaponVisible(false);
            ApplyAvatar(2, weapon: 23);
            AssertWeaponVisible(false);
            avatar.SetZiplinePresentation(true);
            avatar.SetSkywayPresentation(false);
            AssertWeaponVisible(false);
            avatar.SetLauncherPresentation(true);
            avatar.SetZiplinePresentation(false);
            AssertWeaponVisible(false);
            avatar.SetLauncherPresentation(false);
            AssertWeaponVisible(true);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void TraversalResumesAfterDisableWithoutKeepingThePreviousRequest(bool skyway)
        {
            ApplyAvatar(1, weapon: 165);
            var field = typeof(NativeAvatarPreview).GetField(skyway ? "skywayModel" : "ziplineModel", PrivateInstance);
            NativeModelAssets.Request Request() => (NativeModelAssets.Request)field.GetValue(avatar);
            void Ride(bool active)
            {
                if (skyway) avatar.SetSkywayPresentation(active);
                else avatar.SetZiplinePresentation(active);
            }

            root.SetActive(false);
            LifecycleTest.Invoke(avatar, "OnDisable");
            Ride(true);
            Assert.True(avatar.HasTransportPose);
            Assert.IsNull(Request());
            Assert.IsNull(avatar.PlayerAnimation.VoiceCue);

            root.SetActive(true);
            LifecycleTest.Invoke(avatar, "OnEnable");
            var first = Request();
            Assert.NotNull(first);
            AssertWeaponVisible(false);
            avatar.enabled = false;
            LifecycleTest.Invoke(avatar, "OnDisable");
            Assert.IsNull(Request());
            Assert.IsNull(first.asset);
            Assert.True(avatar.HasTransportPose);

            avatar.enabled = true;
            LifecycleTest.Invoke(avatar, "OnEnable");
            var second = Request();
            Assert.NotNull(second);
            Assert.AreNotSame(first, second);
            Ride(true);
            Assert.AreSame(second, Request());
            Assert.NotNull(avatar.PlayerAnimation.VoiceCue);
            var sound = (Delegate)typeof(NativePlayerAnimator).GetField(nameof(NativePlayerAnimator.SourceSound), PrivateInstance)
                .GetValue(avatar.PlayerAnimation);
            Assert.AreEqual(1, sound.GetInvocationList().Count(listener => listener.Target is NativeAvatarPreview owner && owner == avatar));

            Ride(false);
            Assert.IsNull(Request());
            Assert.IsNull(second.asset);
            Assert.False(avatar.HasTransportPose);
            AssertWeaponVisible(true);
            LifecycleTest.Invoke(avatar, "OnDisable");
            LifecycleTest.Invoke(avatar, "OnEnable");
            Assert.IsNull(Request());
        }

        [Test]
        public void DismountingWithTheComputerOpenKeepsTheWeaponHidden()
        {
            ApplyAvatar(1, weapon: 165);
            Assert.True(avatar.SetPersonalVehicle(31), avatar.LastError);
            AssertWeaponVisible(false);
            avatar.SetComputerPresentation(true, null);
            Assert.True(avatar.SetPersonalVehicle(0), avatar.LastError);
            AssertWeaponVisible(false);
            avatar.ClearComputer();
            AssertWeaponVisible(true);
        }

        [Test]
        public void HiddenReplicaAndHolsteredWeaponCanBeRevealedIndependently()
        {
            var replica = root.AddComponent<NetworkEntityView>();
            replica.Avatar = avatar;
            replica.Entity = new WorldEntity { Kind = WorldEntityKind.Player, Id = 7, Hp = 100 };
            var replicas = root.AddComponent<NetworkWorldEntities>();
            var views = (System.Collections.Generic.Dictionary<(WorldEntityKind, int), NetworkEntityView>)
                typeof(NetworkWorldEntities).GetField("views", PrivateInstance).GetValue(replicas);
            views.Add((replica.Entity.Kind, replica.Entity.Id), replica);
            var changed = typeof(NetworkWorldEntities).GetMethod("Changed", PrivateInstance);
            void SetHidden(bool hidden)
            {
                var entity = replica.Entity.Copy();
                entity.Hidden = hidden;
                changed.Invoke(replicas, new object[] { new WorldUpdate { Kind = WorldUpdateKind.Settings, Entity = entity } });
            }

            ApplyAvatar(1, weapon: 165);
            var body = root.GetComponentInChildren<SkinnedMeshRenderer>();
            avatar.SetWeaponHolstered(true);
            SetHidden(true);
            Assert.False(body.enabled);
            avatar.SetWeaponHolstered(false);
            AssertWeaponVisible(false);
            SetHidden(false);
            Assert.True(body.enabled);
            AssertWeaponVisible(true);

            avatar.SetWeaponHolstered(true);
            SetHidden(true);
            SetHidden(false);
            Assert.True(body.enabled);
            AssertWeaponVisible(false);
            avatar.SetWeaponHolstered(false);
            AssertWeaponVisible(true);
        }

        [Test]
        public void AThrownGrenadeKeepsItsMeshAndPaintAfterEquipmentChanges()
        {
            ApplyAvatar(1, weapon: 23);
            var item = avatar.WeaponModel;
            Assert.IsNotNull(item);
            var mesh = item.GetComponentInChildren<MeshFilter>().sharedMesh;
            var texture = item.GetComponentInChildren<Renderer>().sharedMaterial.mainTexture;
            Assert.IsNotNull(texture);
            var projectile = new GameObject("Thrown grenade");
            projectile.transform.SetParent(root.transform, false);
            var motor = projectile.AddComponent<NetworkProjectileMotor>();
            var weapon = WorldWeaponCatalog.Load().Find(23);
            motor.Initialize(Vector3.zero, Vector3.forward, 6, weapon, weapon.Bullet(false), null, null, null);
            motor.SetThrownModel(item);
            avatar.Clear();
            var thrown = projectile.GetComponentsInChildren<MeshFilter>().Single(m => m.sharedMesh == mesh);
            Assert.That(thrown.GetComponent<Renderer>().sharedMaterial.mainTexture, Is.SameAs(texture));
        }

        static readonly int[] DanceCodes = { 6, 17, 18, 19, 20, 31, 32, 33, 34, 35, 36, 37, 38, 39, 40, 41, 42 };

        [Test]
        public void AllDancesSendsEachRealCodeOncePerRoundAndManualSelectionEndsShuffle()
        {
            var menu = QuickChatItem.Emotes.Where(row => row.Parent == 16).ToArray();
            Assert.That(menu.Select(row => row.Emote), Is.EquivalentTo(DanceCodes.Append(NativeAvatarPreview.AllDances)));
            Assert.That(QuickChatItem.Emotes.Where(row => row.Parent == 18).Select(row => row.Emote), Is.EqualTo(new[] { 43, 44 }));
            ApplyAvatar(1);
            int sent = 0;
            void Send(int code, bool repeat) => avatar.SendEmoteAsync(code, repeat, value =>
            {
                sent = value;
                return Task.CompletedTask;
            }).GetAwaiter().GetResult();
            void ReplyAndAdvance()
            {
                Assert.True(avatar.AcceptEmoteReply(sent, out var shuffle));
                avatar.PlayEmote(sent, "en", 0, next => Send(next, true), shuffle);
                TickAfter(12);
            }

            Send(menu.Single(row => row.Id == 115).Emote, false);
            int last = 0;
            for (int round = 0; round < 3; round++)
            {
                var codes = new int[DanceCodes.Length];
                for (int i = 0; i < codes.Length; i++)
                {
                    Assert.AreNotEqual(last, sent);
                    codes[i] = last = sent;
                    ReplyAndAdvance();
                }
                Assert.That(codes, Is.EquivalentTo(DanceCodes));
            }
            int selected = sent;
            Send(selected, false);
            avatar.CancelEmote();
            Assert.False(avatar.AcceptEmoteReply(selected, out _));
            ReplyAndAdvance();
            Assert.AreEqual(selected, sent);
        }

        void TickAfter(float seconds)
        {
            typeof(NativeAvatarPreview).GetField("emoteStarted", PrivateInstance).SetValue(avatar, Time.time - seconds);
            typeof(NativeAvatarPreview).GetMethod("TickEmote", PrivateInstance).Invoke(avatar, null);
        }

        [TestCase(1)]
        [TestCase(2)]
        public void SelectedDancesKeepAnimationAndMusicAcrossDelayedEchoes(int gender)
        {
            ApplyAvatar(gender);
            var animator = avatar.PlayerAnimation.Animator;
            foreach (int code in DanceCodes)
            {
                int requests = 0;
                void Repeat(int next) { Assert.AreEqual(code, next); requests++; }
                avatar.PlayEmote(code, "ru", 0, Repeat);
                var initial = animator.GetCurrentAnimatorStateInfo(0);
                TickAfter(.3f);
                var audio = root.GetComponents<AudioSource>().Single(source => source.loop);
                var music = audio.clip;
                Assert.That(music && music.samples > 0, Is.True, code.ToString());
                string rig = gender == 1 ? "m_avatar" : "f_avatar";
                int track = code >= 31 ? (code - 31) % 5 + 1 : code == 6 ? 1 : code - 15;
                Assert.That(music.name, Does.StartWith($"voice_en_{rig}_sfx_dance_{track:00}_"));
                Assert.That(audio.volume, Is.Zero);
                avatar.SetEffectsGain(.25f);
                Assert.That(audio.volume, Is.EqualTo(.25f));
                int cycles = 0;
                float previous = 0;
                for (float time = 0; time < initial.length * 2.2f; time += 1f / 30)
                {
                    animator.Update(1f / 30);
                    TickAfter(time);
                    var state = animator.GetCurrentAnimatorStateInfo(0);
                    Assert.That(state.shortNameHash, Is.EqualTo(initial.shortNameHash), code.ToString());
                    if (state.normalizedTime < previous) cycles++;
                    previous = state.normalizedTime;
                }
                Assert.That(cycles, Is.GreaterThanOrEqualTo(2), code.ToString());
                Assert.AreEqual(1, requests);
                float phase = animator.GetCurrentAnimatorStateInfo(0).normalizedTime;
                avatar.PlayEmote(code, "ru", 0, Repeat);
                Assert.That(animator.GetCurrentAnimatorStateInfo(0).normalizedTime, Is.EqualTo(phase));
                Assert.That(audio.clip, Is.SameAs(music));
                avatar.CancelEmote();
                Assert.That(audio.clip, Is.Null);
            }
        }

        [Test]
        public void PlayerEmotesAndActiveDanceTracksFollowEffectsGain()
        {
            ApplyAvatar(1);
            var world = root.AddComponent<NetworkWorldController>();
            typeof(NetworkWorldController).GetField("avatar", PrivateInstance).SetValue(world, avatar);
            var sound = world.Preferences["sound"];
            sound["voice_enabled"] = false;
            sound["music_enabled"] = false;
            sound["effects"] = 7;

            AudioSource call = null;
            avatar.VoicePlayed += (_, source) => call = source;
            world.PlayAvatarEmote(7, 7, 2, null);
            TickAfter(.3f);
            Assert.That(call.volume, Is.EqualTo(.7f));

            call = null;
            world.PlayAvatarEmote(7, 7, 6, null);
            sound["effects"] = 3;
            world.ApplyAvatarEffectsGain();
            TickAfter(.3f);
            var loop = root.GetComponents<AudioSource>().Single(source => source.loop);
            Assert.That(call.volume, Is.EqualTo(.3f));
            Assert.That(loop.volume, Is.EqualTo(.3f));

            var track = loop.clip;
            sound["effects_enabled"] = false;
            sound["voice_enabled"] = true;
            sound["music_enabled"] = true;
            world.ApplyAvatarEffectsGain();
            Assert.That(call.volume, Is.Zero);
            Assert.That(loop.volume, Is.Zero);
            Assert.That(loop.clip, Is.SameAs(track));
            call = null;
            world.PlayAvatarEmote(7, 7, 2, null);
            TickAfter(.3f);
            Assert.That(call, Is.Null);
        }

        [TestCase(1)]
        [TestCase(2)]
        public void JumpsLandingsAndDamageFollowEffectsIndependentlyOfVoice(int gender)
        {
            ApplyAvatar(gender);
            var world = root.AddComponent<NetworkWorldController>();
            typeof(NetworkWorldController).GetField("avatar", PrivateInstance).SetValue(world, avatar);
            avatar.MotionVoiceSettings = world.MotionVoiceSettings;
            var sound = world.Preferences["sound"];
            sound["effects"] = 6;
            sound["voice"] = 4;
            sound["voice_enabled"] = false;

            AudioSource reaction = null;
            string address = null;
            avatar.VoicePlayed += (key, source) => { address = key; reaction = source; };
            void Check(Action play, string cue)
            {
                address = null;
                play();
                Assert.That(address, Does.Contain("avatar_" + cue));
                Assert.That(reaction.volume, Is.EqualTo(.6f));
            }

            var motion = avatar.PlayerAnimation.VoiceCue;
            Check(() => motion("jumpstart"), "jumpstart");
            Check(() => motion("riflejumpend"), gender == 1 ? "jumplnd" : "jmplnd");
            var landing = reaction;
            Check(() => world.PlayPlayerDamageReaction(AvatarDamage.Hit), "hurt");
            Assert.That(reaction, Is.Not.SameAs(landing));
            Assert.That(landing.spatialBlend, Is.EqualTo(1));
            Assert.That(reaction.spatialBlend, Is.Zero);
            Assert.That(reaction.dopplerLevel, Is.Zero);
            Assert.That(reaction.outputAudioMixerGroup.name, Is.EqualTo("SFX"));
            Check(() => world.PlayPlayerDamageReaction(AvatarDamage.Critical), "critical");
            Check(() => world.PlayPlayerDamageReaction(AvatarDamage.Infection), "goodmg");

            sound["effects_enabled"] = false;
            sound["voice_enabled"] = true;
            world.ApplyAvatarEffectsGain();
            Assert.That(reaction.volume, Is.Zero);
            Assert.That(landing.volume, Is.Zero);
            address = null;
            motion("riflejumpstart");
            motion("jumpend");
            world.PlayPlayerDamageReaction(AvatarDamage.Hit);
            Assert.That(address, Is.Null);
            motion("stun");
            Assert.That(address, Does.Contain("avatar_stun"));
            Assert.That(reaction.volume, Is.EqualTo(.4f));
        }

        [TestCase(1, "ru", "m_avatar")]
        [TestCase(2, "en", "f_avatar")]
        public void SwimmingUsesTheAvatarAndSharedSplashesWithEffectsGain(int gender, string locale, string bank)
        {
            ApplyAvatar(gender);
            float effects = .6f;
            avatar.MotionVoiceSettings = () => (locale, 0, effects);
            string address = null;
            avatar.VoicePlayed += (key, source) =>
            {
                address = key;
                Assert.That(source.volume, Is.EqualTo(effects));
                Assert.That(source.outputAudioMixerGroup.name, Is.EqualTo("SFX"));
            };
            void Expect(string motion, string expected)
            {
                address = null;
                avatar.PlayerAnimation.VoiceCue(motion);
                Assert.That(address, Is.EqualTo(expected), motion);
            }

            Expect("swim", $"audio/voice/en/{bank}/avatar_swimforward");
            Expect("swimleft", $"audio/voice/en/{bank}/avatar_swimturn");
            Expect("swimright", $"audio/voice/en/{bank}/avatar_swimturn");
            Expect("swimback", "audio/sfx/movement/avatar_swimback");
            Expect("swimidle", "audio/sfx/movement/avatar_swimidle");
            void Step(bool grounded, bool jump, string sound)
            {
                address = null;
                avatar.PlayerAnimation.UpdateLocomotion(0, 0, grounded, jump, "", false, .01f, inWater: true);
                Assert.That(address, Is.EqualTo(sound));
            }
            Step(false, false, null);
            Step(true, false, "audio/sfx/movement/sfx_landing_water");
            Step(true, false, null);
            Step(false, true, "audio/sfx/world_events/sfx_emergewater");
            Step(false, false, null);
            effects = 0;
            Expect("swim", null);
            Expect("swimidle", null);
        }

        [Test]
        public void RemoteDanceWaitsForTheNextEchoButStopsWithoutOne()
        {
            ApplyAvatar(1);
            avatar.PlayEmote(6, "en", 1, null);
            TickAfter(3.8f);
            var source = root.GetComponents<AudioSource>().Single(audio => audio.loop);
            var music = source.clip;
            Assert.True(avatar.HasActiveEmote);
            avatar.PlayEmote(6, "en", 1, null);
            Assert.That(source.clip, Is.SameAs(music));
            TickAfter(5);
            Assert.False(avatar.HasActiveEmote);
            Assert.That(source.clip, Is.Null);
        }

        [Test]
        public void AttackDuringBeachRepeatSuppressesOnlyTheLateLocalReply()
        {
            ApplyAvatar(1);
            var world = root.AddComponent<NetworkWorldController>();
            typeof(NetworkWorldController).GetField("avatar", PrivateInstance).SetValue(world, avatar);

            int sent = 0;
            world.PlayAvatarEmote(7, 7, 22, next => world.SendAvatarEmoteAsync(next, true, code =>
            {
                Assert.AreEqual(22, code);
                sent++;
                return Task.CompletedTask;
            }).GetAwaiter().GetResult());
            typeof(NativeAvatarPreview).GetField("emoteStarted", PrivateInstance).SetValue(avatar, Time.time - 4);
            var tick = typeof(NativeAvatarPreview).GetMethod("TickEmote", PrivateInstance);
            tick.Invoke(avatar, null);
            tick.Invoke(avatar, null);
            Assert.AreEqual(1, sent);
            Assert.True(avatar.HasActiveEmote, "Hold the pose until the server replies.");
            world.PlayAttack(3);
            Assert.False(avatar.HasActiveEmote);
            world.PlayAvatarEmote(8, 7, 22, null);
            world.PlayAvatarEmote(7, 7, 22, null, standalone: false);
            Assert.True(avatar.HasActiveEmote, "Menu chat must not consume a repeat.");
            avatar.CancelEmote();
            world.PlayAvatarEmote(7, 7, 22, null);
            Assert.False(avatar.HasActiveEmote);
            world.PlayAvatarEmote(7, 7, 22, null);
            Assert.True(avatar.HasActiveEmote);
        }
    }
}
