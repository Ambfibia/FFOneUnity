using ContentPaths = FFOne.Content.ContentPaths;
using FFOne.Content;
using FFOne.Editor;
using FFOne.Network;
using FFOne.UI;
using FFOne.World;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace FFOne.Tests
{
    public sealed class NetworkWorldContractTests
    {
        [TestCase(12, true, false)]
        [TestCase(4, false, false)]
        [TestCase(2, false, true)]
        public void ZoneSceneryDoesNotBecomeAWeaponTarget(int flags, bool scenery, bool interactive)
        {
            var data = ProtocolTravel.Words(71, flags, BitConverter.SingleToInt32Bits(1));
            Assert.True(ProtocolWorld.TryDecode(new ProtocolFrame(0x3100013c, data), out var updates));
            var actor = new GameObject("Projected mob").AddComponent<NetworkEntityView>();
            try
            {
                actor.Entity = updates.Single().Entity;
                actor.Definition = new WorldNpcDefinition { Team = 2 };
                Assert.AreEqual(scenery, actor.Entity.Scenery);
                Assert.AreEqual(!scenery, actor.Hostile);
                Assert.AreEqual(interactive, actor.CanInteract);
            }
            finally { Object.DestroyImmediate(actor.gameObject); }
        }

        [Test]
        public void RadarCoversAnimatedMaterialSlotsAndClearsWithoutChangingOtherEffects()
        {
            var owner = GameObject.CreatePrimitive(PrimitiveType.Cube);
            try
            {
                var surface = owner.GetComponent<Renderer>();
                var properties = new MaterialPropertyBlock();
                properties.SetFloat("_FusionBoss", 1);
                surface.SetPropertyBlock(properties);
                properties.SetTexture("_MainTex", Texture2D.whiteTexture);
                surface.SetPropertyBlock(properties, 0);
                foreach (bool marked in new[] { true, false })
                {
                    WorldNpcSkins.SetRadarMark(new[] { surface }, marked);
                    surface.GetPropertyBlock(properties);
                    Assert.AreEqual(marked ? 1 : 0, properties.GetFloat("_RadarMark"));
                    Assert.AreEqual(1, properties.GetFloat("_FusionBoss"));
                    surface.GetPropertyBlock(properties, 0);
                    Assert.AreEqual(marked ? 1 : 0, properties.GetFloat("_RadarMark"));
                    Assert.AreSame(Texture2D.whiteTexture, properties.GetTexture("_MainTex"));
                }
            }
            finally { Object.DestroyImmediate(owner); }
        }

        [TestCase(0f)]
        [TestCase(.05f)]
        public void SoleProfileMeasuresHeelHeightRelativeToBothContacts(float gap)
        {
            var points = new List<Vector3>();
            var triangles = new List<int>();
            foreach (var (z, y) in new[] { (0f, 0f), (.04f, 0f), (.04f, gap), (.1f, gap), (.14f, 0f), (.2f, 0f) })
            {
                int n = points.Count;
                points.Add(new Vector3(0, y, z));
                points.Add(new Vector3(.1f, y, z));
                if (n > 0) triangles.AddRange(new[] { n - 2, n - 1, n, n - 1, n, n + 1 });
            }
            Assert.AreEqual(gap, GroundLegPose.ArchHeight(points, triangles), .001f);
        }

        [TestCase(1, true)]     // Fusion Eduardo
        [TestCase(18, true)]    // Fusion Buttercup
        [TestCase(2678, true)]  // Tutorial Buttercup
        [TestCase(3256, true)]  // Instance boss with a normal map icon
        [TestCase(36, false)]   // Overcharged Megawatt uses a Fusion rig
        [TestCase(3169, false)] // Mini Fusion Echo Echo
        [TestCase(249, false)]  // Fusion Spawn
        [TestCase(1134, false)] // Travel agent
        public void OnlyFusionBossModelsReceiveCaveHighlight(int type, bool boss)
        {
            var npc = WorldNpcCatalog.Load().Find(type);
            Assert.AreEqual(boss, npc.IsFusionBoss);
            var model = Object.Instantiate(NativeModelAssets.Load(npc.Model));
            var camera = new GameObject("Cave camera", typeof(Camera), typeof(WorldCameraProjection));
            try
            {
                var body = model.GetComponentInChildren<SkinnedMeshRenderer>(true);
                Assert.IsNotNull(body);
                var properties = new MaterialPropertyBlock();
                properties.SetFloat("_AvatarVisibility", .4f);
                body.SetPropertyBlock(properties);
                WorldNpcSkins.Apply(model, npc, camera.GetComponent<Camera>());
                Assert.AreEqual(boss ? 1 : 0, model.GetComponentsInChildren<WorldLightRange>(true).Length);
                body.GetPropertyBlock(properties);
                Assert.AreEqual(boss ? 1f : 0f, properties.GetFloat("_FusionBoss"));
                Assert.AreEqual(.4f, properties.GetFloat("_AvatarVisibility"));
                Assert.AreEqual(0f, body.sharedMaterial.GetFloat("_FusionBoss"));
            }
            finally { Object.DestroyImmediate(model); Object.DestroyImmediate(camera); }
        }

        [Test]
        public void GroundedEscortCompletesTurnsWhenPacketHeightsDifferFromTerrain()
        {
            var host = new GameObject("Escort world");
            host.SetActive(false);
            var actor = new GameObject("Escort");
            try
            {
                var world = host.AddComponent<NetworkWorldController>();
                var view = actor.AddComponent<NetworkEntityView>();
                view.Entity = new WorldEntity { Kind = WorldEntityKind.Npc, NpcType = 2567, Hp = 100, Interactable = false };
                view.Definition = WorldNpcCatalog.Load().Find(view.Entity.NpcType);
                var model = Object.Instantiate(NativeModelAssets.Load(view.Definition.Model), actor.transform, false);
                view.NpcAnimator = model.GetComponentInChildren<NativeNpcAnimator>();
                view.BindNpcRig(world, model.transform);
                Assert.That(view.FollowsFloor, Is.True);
                view.Speed = 4;
                view.Destination = new Vector3(1, 2, 0);
                view.RecordNpcWaypoint(0);
                view.Destination = new Vector3(1, -3, 1);
                view.RecordNpcWaypoint(0);
                actor.transform.position = view.StepPath(Vector3.zero, .25f, out _);
                Assert.That(actor.transform.position, Is.EqualTo(Vector3.right));
                actor.transform.position = view.StepPath(new Vector3(1, .5f, 0), .25f, out _);
                Assert.That(actor.transform.position, Is.EqualTo(new Vector3(1, .5f, 1)));
                Assert.That(view.HasPath, Is.False);
                Assert.That(view.Destination.y, Is.EqualTo(-3));
            }
            finally
            {
                Object.DestroyImmediate(actor);
                Object.DestroyImmediate(host);
            }
        }

        [TestCase(1007)]
        [TestCase(2567)]
        [TestCase(3338)]
        [TestCase(3342)]
        public void EscortKeepsTurnsAndGaitsThroughCombatAndDropsItsPathOnDeath(int type)
        {
            var root = new GameObject("Mission escort");
            var random = UnityEngine.Random.state;
            try
            {
                var view = root.AddComponent<NetworkEntityView>();
                view.Entity = new WorldEntity { Kind = WorldEntityKind.Npc, NpcType = type, Hp = 100, Interactable = false };
                view.Definition = WorldNpcCatalog.Load().Find(type);
                var model = Object.Instantiate(NativeModelAssets.Load(view.Definition.Model), root.transform, false);
                WorldNpcSkins.Apply(model, type);
                var renderers = model.GetComponentsInChildren<SkinnedMeshRenderer>();
                Assert.That(renderers, Is.Not.Empty);
                foreach (var material in renderers.SelectMany(renderer => renderer.sharedMaterials))
                {
                    Assert.That(material, Is.Not.Null, model.name);
                    Assert.That(material.GetTexture("_MainTex"), Is.Not.Null, material.name);
                }
                var actor = view.NpcAnimator = model.GetComponentInChildren<NativeNpcAnimator>();
                actor.Animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                actor.Animator.Rebind();
                actor.Animator.Update(0);

                Move(Vector3.right, 8, true);
                Move(Vector3.right + .25f * Vector3.forward, 2, false);
                view.RefreshNpcAnimation(0);
                Assert.That(actor.CurrentClip, Is.EqualTo("run"));
                root.transform.position = view.StepPath(Vector3.zero, .125f, out var direction);
                Assert.That(root.transform.position, Is.EqualTo(Vector3.right));
                Assert.That(direction.normalized, Is.EqualTo(Vector3.right));
                view.RefreshNpcAnimation(.125f);
                Assert.That(actor.CurrentClip, Is.EqualTo("walk"));

                view.PlayNpcAction(false, .125f);
                view.PlayNpcAction(true, .125f);
                Assert.That(actor.CurrentClip, Does.StartWith("melee"));
                view.RefreshNpcAnimation(.125f);
                Assert.That(view.StepPath(root.transform.position, .125f, out direction), Is.EqualTo(Vector3.right));
                Assert.That(direction, Is.EqualTo(Vector3.zero));
                for (int frame = 0; frame < 90; frame++) actor.Animator.Update(1f / 60);
                view.RefreshNpcAnimation(1.625f);
                Assert.That(actor.CurrentClip, Is.EqualTo("walk"));
                root.transform.position = view.StepPath(root.transform.position, .125f, out direction);
                Assert.That(root.transform.position, Is.EqualTo(view.Destination));
                Assert.That(direction.normalized, Is.EqualTo(Vector3.forward));

                foreach (bool released in new[] { false, true })
                {
                    float start = released ? 4 : 2;
                    view.PlayNpcAction(true, start);
                    view.RefreshNpcAnimation(start);
                    view.Entity.Interactable = released;
                    view.RefreshNpcAnimation(start);
                    Assert.That(view.HoldNpcMovement, Is.True, "Releasing an escort must not interrupt its last strike.");
                    for (int frame = 0; frame < 60; frame++) actor.Animator.Update(1f / 60);
                    view.RefreshNpcAnimation(start + 1);
                    if (!released)
                    {
                        Assert.That(actor.CurrentClip, Is.EqualTo("ready"));
                        view.RefreshNpcAnimation(start + 2);
                    }
                    Assert.That(actor.CurrentClip, Does.StartWith("stand"));
                }

                view.Entity.Interactable = false;
                Move(Vector3.forward, 8, true);
                view.Entity.Hp = 0;
                view.RefreshNpcAnimation(6);
                Assert.That(actor.CurrentClip, Is.EqualTo("death"));
                Assert.That(actor.CurrentMotion.isLooping, Is.False);
                Assert.That(view.HasPath, Is.False);
                Assert.That(view.HoldNpcMovement, Is.True);

                void Move(Vector3 point, float speed, bool running)
                {
                    view.Destination = point;
                    view.Speed = speed;
                    view.Entity.NpcRunning = running;
                    view.RecordNpcWaypoint(0);
                }
            }
            finally
            {
                UnityEngine.Random.state = random;
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void ComputressKeepsEyesOpenOutsideTheTalkExpression()
        {
            var model = Object.Instantiate(NativeModelAssets.Load(WorldNpcCatalog.Load().Find(730).Model));
            try
            {
                var actor = model.GetComponentInChildren<NativeNpcAnimator>();
                var head = model.GetComponentsInChildren<Transform>().Single(bone => bone.name == "Bip01 Head");
                var lids = Enumerable.Range(1, 4).Select(i => head.Find("Box0" + i)).ToArray();
                var open = lids.Select(lid => lid.localPosition).ToArray();
                actor.Animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                actor.Animator.Rebind();
                actor.Animator.Update(0);
                foreach (string motion in new[] { "stand1", "stand2", "stand3", "run", "walk", "event1", "event2", "talk" })
                {
                    Assert.True(actor.Play(motion, true, fade: 0, restart: true), motion);
                    var clip = actor.CurrentMotion;
                    for (int frame = 0; frame < clip.length * 30; frame++)
                    {
                        float time = frame / 30f;
                        // The talk expression lifts the lower lids slightly. Interpolation between
                        // keys must not bring the two lids together and close the eyes.
                        float limit = motion == "talk" && time > 1 && time < 2 ? .0065f : .0001f;
                        clip.SampleAnimation(actor.gameObject, time);
                        for (int lid = 0; lid < lids.Length; lid++)
                            Assert.That(Vector3.Distance(lids[lid].localPosition, open[lid]), Is.LessThan(limit), motion);
                    }
                }
                actor.CurrentMotion.SampleAnimation(actor.gameObject, 1.33f);
                Assert.That(Vector3.Distance(lids[0].localPosition, open[0]), Is.GreaterThan(.003f));
            }
            finally { Object.DestroyImmediate(model); }
        }

        [TestCase("walk")]
        [TestCase("run")]
        public void ButtercupReopensBothEyesDuringLocomotion(string gait)
        {
            var definition = WorldNpcCatalog.Load().Find(3338);
            var model = Object.Instantiate(NativeModelAssets.Load(definition.Model));
            try
            {
                var actor = model.GetComponentInChildren<NativeNpcAnimator>();
                var head = model.GetComponentsInChildren<Transform>().Single(bone => bone.name == "Bip01 Head");
                var lids = new[] { head.Find("Box01"), head.Find("Box02") };
                var open = lids.Select(lid => lid.localPosition).ToArray();
                actor.Animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                actor.Animator.Rebind();
                actor.Animator.Update(0);
                Assert.That(actor.Play(gait, true, fade: 0, restart: true), Is.True);

                // Both clips blink at 0.4 seconds. Check the surrounding poses
                // as well, since a single frame cannot distinguish a stuck lid.
                for (int sample = 1; sample <= 3; sample++)
                {
                    for (int frame = 0; frame < 12; frame++) actor.Animator.Update(1f / 60);
                    for (int eye = 0; eye < lids.Length; eye++)
                    {
                        float travel = Vector3.Distance(lids[eye].localPosition, open[eye]);
                        if (sample == 2) Assert.That(travel, Is.GreaterThan(.04f));
                        else Assert.That(travel, Is.LessThan(.001f));
                    }
                }
            }
            finally
            {
                Object.DestroyImmediate(model);
            }
        }

        [TestCase("audio/sfx/creatures/almonster/walk", true, true)]
        [TestCase("audio/sfx/characters/fusionace/run", true, true)]
        [TestCase("audio/sfx/creatures/ghost_s/run_1_1", true, true)]
        [TestCase("OilMonster_OO_Walk_LOOP.wav", true, true)]
        [TestCase("Spawn_CS_Run1_(RAND:1-2).wav", true, true)]
        [TestCase("audio/sfx/creatures/doomboiler/run", false, false)]
        [TestCase("audio/sfx/creatures/bicyclegoral_r/melee1", true, false)]
        [TestCase("audio/voice/en/cabinester/vc_walk", true, false)]
        public void MobFootstepsOnlyMatchGaitEffects(string cue, bool moving, bool expected)
        {
            Assert.That(NativeNpcAnimator.IsMobFootstep(cue, moving), Is.EqualTo(expected));
        }

        [TestCase("melee1 (Once)", true)]
        [TestCase("melee2upper", true)]
        [TestCase("attack1", true)]
        [TestCase("range1", true)]
        [TestCase("corruptak", true)]
        [TestCase("megatak_readyspell (Loop)", true)]
        [TestCase("skill1", true)]
        [TestCase("stand3 (Loop)", false)]
        [TestCase("ready (Loop)", false)]
        [TestCase("walk (Loop)", false)]
        [TestCase("death", false)]
        [TestCase("woundupper", false)]
        public void MobAttackExemptionFollowsTheFiringClip(string motion, bool attack)
        {
            Assert.AreEqual(attack, NativeNpcAnimator.IsMobAttack(motion));
        }

        [Test]
        public void MobSoundsShareThirtySecondsPerTypeOnlyAfterAudiblePlayback()
        {
            var sounds = new MobSoundCooldown();
            // Both actors can begin loading, but only one can play after the awaits.
            Assert.True(sounds.CanPlay(59, 1));
            Assert.True(sounds.CanPlay(59, 1));
            Assert.True(sounds.TryPlay(59, 2));
            Assert.False(sounds.TryPlay(59, 2));
            Assert.True(sounds.TryPlay(60, 2));
            Assert.True(sounds.TryPlay(0, 3));
            Assert.True(sounds.TryPlay(0, 3));
            Assert.False(sounds.CanPlay(59, 31.999));
            Assert.True(sounds.TryPlay(59, 32));
            Assert.False(sounds.TryPlay(59, 33));
            sounds.Clear();
            Assert.True(sounds.TryPlay(59, 33));
        }

        [Test]
        public void HeadTrackingSelectsTheNearestReachableNpcAndOnlyTalkMarkers()
        {
            var root = new GameObject("NPC head tracking");
            try
            {
                var replicas = root.AddComponent<NetworkWorldEntities>();
                var actors = (Dictionary<(WorldEntityKind, int), NetworkEntityView>)
                    typeof(NetworkWorldEntities).GetField("views", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(replicas);
                var player = root.transform;
                var far = Npc(1, WorldCoordinates.FromServer(0, 301, 0));
                Assert.That(replicas.NearestLookNpc(player, 0), Is.Null);
                far.transform.position = WorldCoordinates.FromServer(0, 300, 0);
                Assert.That(replicas.NearestLookNpc(player, 0), Is.SameAs(far));
                var other = Npc(2, Quaternion.Euler(0, 85, 0) * Vector3.forward);
                Assert.That(replicas.NearestLookNpc(player, 0), Is.SameAs(far));
                other.transform.position = Quaternion.Euler(0, -84, 0) * Vector3.forward;
                Assert.That(replicas.NearestLookNpc(player, 0), Is.SameAs(other));
                other.Entity.Hidden = true;
                Assert.That(replicas.NearestLookNpc(player, 0), Is.SameAs(far));
                other.Entity.Hidden = false;
                other.Entity.Hp = 0;
                var marker = Npc(3492, Vector3.forward * 2);
                marker.Definition = WorldNpcCatalog.Load().Find(3492);
                var rules = WorldMissionCatalog.Load();
                Assert.That(replicas.NearestLookNpc(player, 0), Is.SameAs(far));
                Assert.That(replicas.NearestLookNpc(player, rules.Find(5257).TalkNpc), Is.SameAs(marker));
                Assert.That(replicas.NearestLookNpc(player, rules.Find(5258).TalkNpc), Is.SameAs(far));
                Assert.That(replicas.NearestLookNpc(player, rules.Find(5259).TalkNpc), Is.SameAs(marker));
                foreach (int type in new[] { 2, 3, 4, 5, 6, 7 })
                {
                    var task = new WorldMissionDefinition { Type = type, EndNpc = 3492, WaypointNpc = 3492 };
                    Assert.That(replicas.NearestLookNpc(player, task.TalkNpc), Is.SameAs(far));
                }

                NetworkEntityView Npc(int id, Vector3 position)
                {
                    var actor = new GameObject("Look target").AddComponent<NetworkEntityView>();
                    actor.transform.SetParent(player, false);
                    actor.transform.position = position;
                    actor.Entity = new WorldEntity { Kind = WorldEntityKind.Npc, Id = id, NpcType = id, Hp = 100 };
                    actor.Definition = new WorldNpcDefinition { Team = 1 };
                    actors.Add((WorldEntityKind.Npc, id), actor);
                    return actor;
                }
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void NearbyMovingMobsShareOneFootstep()
        {
            var root = new GameObject("Roaming pack");
            try
            {
                var replicas = root.AddComponent<NetworkWorldEntities>();
                var actors = (Dictionary<(WorldEntityKind, int), NetworkEntityView>)
                    typeof(NetworkWorldEntities).GetField("views", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(replicas);
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Characters/Mobs/mob_almonster/Prefabs/mob_almonster.prefab");
                var source = Mob(1, Vector3.zero, "walk");
                Assert.That(replicas.MobFootstepGain(source), Is.EqualTo(1f));
                var left = Mob(2, 5 * Vector3.left, "walk");
                var back = Mob(3, 5 * Vector3.back, "run");
                Assert.That(replicas.MobFootstepGain(source), Is.EqualTo(1f / 3));
                Assert.That(NativeNpcAnimator.SoundGain(source.Hostile, replicas.MobFootstepGain(source)), Is.EqualTo(1f / 3));
                Assert.That(NativeNpcAnimator.SoundGain(source.Hostile, 1), Is.EqualTo(.7f));
                Assert.That(NativeNpcAnimator.SoundGain(false, 1), Is.EqualTo(1f));
                source.Definition.Team = 1;
                Assert.That(replicas.MobFootstepGain(source), Is.EqualTo(1f));
                source.Definition.Team = 2;
                left.transform.position = 15 * Vector3.left;
                Assert.That(replicas.MobFootstepGain(source), Is.EqualTo(.5f));
                back.Entity.Hp = 0;
                Assert.That(replicas.MobFootstepGain(source), Is.EqualTo(1f));

                NetworkEntityView Mob(int id, Vector3 position, string gait)
                {
                    var model = Object.Instantiate(prefab, root.transform, false);
                    model.transform.position = position;
                    var view = model.AddComponent<NetworkEntityView>();
                    view.Entity = new WorldEntity { Kind = WorldEntityKind.Npc, Id = id, Hp = 100 };
                    view.Definition = new WorldNpcDefinition { Team = 2 };
                    var rig = view.NpcAnimator = model.GetComponentInChildren<NativeNpcAnimator>();
                    rig.Animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                    rig.Animator.Rebind();
                    Assert.True(rig.Play(gait, true, fade: 0));
                    actors.Add((WorldEntityKind.Npc, id), view);
                    return view;
                }
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void StationaryMobsFaceTheVictimOrThePinnedSpellPoint()
        {
            var root = new GameObject("Stationary attacks");
            try
            {
                var observer = Child("Observer", Vector3.zero);
                var world = observer.AddComponent<NetworkWorldController>();
                world.enabled = false;
                var local = Child("Player", new Vector3(5, 8, 0));
                typeof(NetworkWorldController).GetProperty(nameof(world.Player)).SetValue(world, local.transform);
                var replicas = Child("Server entities", Vector3.zero).AddComponent<NetworkWorldEntities>();
                replicas.transform.SetParent(observer.transform, false);
                replicas.Begin(7, null);
                var actors = (Dictionary<(WorldEntityKind, int), NetworkEntityView>)
                    typeof(NetworkWorldEntities).GetField("views", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(replicas);
                var mob = Actor(WorldEntityKind.Npc, 1, Vector3.zero);
                Actor(WorldEntityKind.Npc, 7, Vector3.left);
                var peer = Actor(WorldEntityKind.Player, 8, Vector3.back);
                var attack = new byte[32];
                ProtocolGameplay.I(attack, 0, 1);
                ProtocolGameplay.I(attack, 4, 1);
                ProtocolGameplay.I(attack, 8, 1);
                ProtocolGameplay.I(attack, 12, 7);
                replicas.Receive(new ProtocolFrame(ProtocolGameplay.NpcAttack, attack));
                CheckFacing(Vector3.right);
                ProtocolGameplay.I(attack, 8, 4);
                replicas.Receive(new ProtocolFrame(0x31000104, attack));
                CheckFacing(Vector3.left);
                ProtocolGameplay.I(attack, 8, 1);
                ProtocolGameplay.I(attack, 12, 8);
                replicas.Receive(new ProtocolFrame(0x31000104, attack));
                CheckFacing(Vector3.back);
                peer.Entity.Hidden = true;
                peer.transform.position = Vector3.right;
                replicas.Receive(new ProtocolFrame(ProtocolGameplay.NpcAttack, attack));
                CheckFacing(Vector3.back);

                var ready = ProtocolTravel.Words(1, 4, 0, 300, 450);
                replicas.Receive(new ProtocolFrame(0x31000023, ready));
                CheckFacing(Vector3.forward);
                mob.Entity.Hp = 0;
                replicas.Receive(new ProtocolFrame(0x31000020, ProtocolTravel.Words(1, 4, 500, 0, 0)));
                CheckFacing(Vector3.forward);

                void CheckFacing(Vector3 expected)
                {
                    Assert.That(Vector3.Dot(mob.transform.forward, expected), Is.GreaterThan(.999f));
                    Assert.That(mob.transform.position, Is.EqualTo(Vector3.zero));
                }
                NetworkEntityView Actor(WorldEntityKind kind, int id, Vector3 position)
                {
                    var view = Child(kind.ToString(), position).AddComponent<NetworkEntityView>();
                    view.Entity = new WorldEntity { Kind = kind, Id = id, Hp = 100 };
                    actors.Add((kind, id), view);
                    return view;
                }
                GameObject Child(string name, Vector3 position)
                {
                    var child = new GameObject(name);
                    child.transform.SetParent(root.transform);
                    child.transform.position = position;
                    return child;
                }
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void GroundHeightIsNotASecondWaypointForMobsAndNanoStations()
        {
            var root = new GameObject("Ground contact");
            try
            {
                var actor = root.AddComponent<NetworkEntityView>();
                actor.Destination = new Vector3(12, 3, 14);
                root.transform.position = new Vector3(12, 2, 14);
                foreach (var npc in new[] { new WorldNpcDefinition { Height = 2, Team = 2 },
                    WorldNpcCatalog.Load().Find(639), WorldNpcCatalog.Load().Find(640) })
                {
                    actor.Definition = npc;
                    Assert.That(actor.HasPath, Is.False);
                    Assert.That(actor.Destination.y, Is.EqualTo(3));
                    root.transform.position += Vector3.right;
                    Assert.That(actor.HasPath, Is.True);
                    root.transform.position -= Vector3.right;
                }
                actor.Definition = null;
                Assert.That(actor.HasPath, Is.True, "Other replicas retain their full 3D path.");
            }
            finally { Object.DestroyImmediate(root); }
        }

        [TestCase(2501, 729916, 106206, -5365, -53.013f)]
        [TestCase(2501, 729243, 106240, -5356, -53.059f)]
        [TestCase(717, 433785, 379489, -5228, -52.727f)]
        public void BridgeGuardsAndWiltStandOnTheirTerrain(int type, int x, int y, int z, float floor)
            => AssertNpcGrounding(type, x, y, z, floor, "npc_wilt_idle");

        [TestCase(2586, 423698, 379472, -5269, -52.740f, null)]
        [TestCase(2573, 423680, 380517, -5263, -52.727f, null)]
        [TestCase(965, 422514, 378582, -5270, -52.727f, null)]
        [TestCase(983, 428726, 381339, -5262, -52.679f, null)]
        [TestCase(1183, 742514, 743581, -4965, -50.163f, "npc_numbuh_two_future")]
        [TestCase(746, 633483, 498847, -7979, -79.809f, "npc_courage")]
        [TestCase(2920, 352163, 339812, -5715, -57.199f, "npc_passenger_car")]
        [TestCase(2921, 312536, 339408, -5715, -57.176f, "npc_passenger_car")]
        [TestCase(2923, 307729, 326679, -5724, -57.250f, "npc_pickup_truck")]
        public void BankersSpeakersAndParkedVehiclesUseTheirAuthoredTerrain(int type, int x, int y, int z, float floor, string rig)
            => AssertNpcGrounding(type, x, y, z, floor, rig);

        // Route 70 crosses a nearly level road with waypoints up to two metres above it.
        [TestCase(329396, 339370, -5534, -57.213f)]
        [TestCase(334990, 332962, -5524, -57.231f)]
        [TestCase(335000, 329687, -5528, -57.250f)]
        public void TrafficStaysOnTheRoadAtRaisedWaypoints(int x, int y, int z, float floor)
            => AssertNpcGrounding(2921, x, y, z, floor, "npc_passenger_car");

        [Test]
        public void TrafficFollowsTheOrchidBaySlope()
            => AssertNpcGrounding(2923, 219346, 121200, -5407, -54.06f, "npc_pickup_truck", checkSlope: true);

        [Test]
        public void MentorRoomSpeakerUsesTheActualInstanceFloor()
            => AssertNpcGrounding(1183, 742514, 743581, -4965, -50.163f, "npc_numbuh_two_future", 14);

        [TestCase(3107, 148563, 624133, -6472, -63.070f, null, 0)]
        [TestCase(3270, 683700, 122900, -5684, -52.518f, null, 0)]
        [TestCase(3128, 749808, 653852, -7500, -77.713f, "npc_schnitzel", 130)]
        [TestCase(691, 298900, 404500, -1700, -17.744f, "npc_dog", 0)]
        [TestCase(3054, 501406, 627427, -4287, -42.392f, "npc_bear", 0)]
        [TestCase(3049, 554565, 587861, -5109, -51.668f, "npc_turtle_blue", 0)]
        [TestCase(2842, 288311, 267851, -2602, -26.158f, "npc_mutant_eggplant", 0)]
        public void GroundedCharactersUseTheTerrainRegardlessOfTheirService(
            int type, int x, int y, int z, float floor, string rig, int map)
            => AssertNpcGrounding(type, x, y, z, floor, rig, map);

        [TestCase(2863, 332807, 195392, -5045, -50.441f, null, 0)]
        [TestCase(3029, 567600, 70857, -5736, -57.101f, null, 0)]
        [TestCase(1932, 529917, 480035, -5702, -56.296f, "npc_dexbot_tracks", 77)]
        [TestCase(1929, 518619, 546629, -4877, -47.960f, "npc_dexbot_tracks", 0)]
        [TestCase(1934, 735925, 384036, 14636, 146.929f, "npc_dexbot_tracks", 78)]
        [TestCase(3274, 731577, 128703, -5221, -51.825f, "npc_mandroid_spring", 0)]
        [TestCase(2133, 286011, 642735, 1255, 12.555f, "npc_dexbot_tracks", 117)]
        [TestCase(1933, 603467, 451754, 6458, 64.788f, "npc_dexbot_tracks", 0)]
        [TestCase(3095, 326261, 162505, -1944, -20.206f, "npc_space_chicken_variant", 74)]
        public void SpeakerStandsOnTheSidewalkOrPlatformAboveTheLowerSurface(
            int type, int x, int y, int z, float floor, string rig, int map)
            => AssertNpcGrounding(type, x, y, z, floor, rig, map, fullCell: true);

        [TestCase(610, 468100, 582100, -2394, -46.878f)]
        [TestCase(264, 672500, 128600, -3400, -47.391f)]
        [TestCase(249, 637665, 118787, -5900, -57.139f)]
        [TestCase(55, 640761, 188983, -5600, -56.937f)]
        [TestCase(64, 627579, 68708, -5800, -57.659f)]
        public void HostilesSettleOnTheFirstFrameEvenAtExtremeHeightsAndBesideTrees(
            int type, int x, int y, int z, float floor)
            => AssertNpcGrounding(type, x, y, z, floor, null, fullCell: true);

        // Channel 1 entities 820 and 2017 are placements 1735 and 2812.
        // Both belong on the ship's lower deck, well above the terrain.
        [TestCase(3281, 324513, 531288, 719, 1.869f, null)]
        [TestCase(981, 323500, 532400, 100, 1.876f, "npc_mandroid_disguise")]
        public void MandarkShipVendorsUseTheDeckWhenSpawningAboveOrBelowIt(
            int type, int x, int y, int z, float floor, string rig)
            => AssertNpcGrounding(type, x, y, z, floor, rig, fullCell: true);

        [Test]
        public void NpcScalePreservesWorldSizeAfterRigConversion()
        {
            var catalog = WorldNpcCatalog.Load();
            var courage = catalog.Find(746);
            var alternate = catalog.Find(3391);
            Assert.AreEqual(courage.Model, alternate.Model);
            Assert.AreEqual(1f, courage.Scale);
            Assert.AreEqual(1f, alternate.Scale);
            Assert.AreEqual(.01f, catalog.Find(1175).Scale, "Object NPC");
            Assert.AreEqual(.01f, catalog.Find(2568).Scale, "Mob");
            Assert.AreEqual(1.5f, catalog.Find(981).Scale, "Mandroid");
            Assert.AreEqual(.95f, catalog.Find(3398).Scale, "Kiva");
        }

        static void AssertNpcGrounding(int type, int x, int y, int z, float floor, string rig, int map = 0,
            bool checkSlope = false, bool fullCell = false)
        {
            var host = new GameObject("Overworld");
            host.SetActive(false);
            var npc = new GameObject("Speaker");
            var random = UnityEngine.Random.state;
            try
            {
                var world = host.AddComponent<NetworkWorldController>();
                var stream = host.AddComponent<WorldStreamer>();
                typeof(NetworkWorldController).GetProperty(nameof(world.Stream)).SetValue(world, stream);
                typeof(NetworkWorldController).GetProperty(nameof(world.MapNumber)).SetValue(world, map);
                stream.MapNumber = map;
                var view = npc.AddComponent<NetworkEntityView>();
                view.Definition = WorldNpcCatalog.Load().Find(type);
                view.Entity = new WorldEntity { Kind = WorldEntityKind.Npc, NpcType = type, Hp = 1, X = x, Y = y, Z = z };
                view.Destination = npc.transform.position = WorldCoordinates.FromServer(x, y, z);
                GameObject model = null;
                if (view.Definition.HnpcAppearance >= 0)
                {
                    view.Avatar = npc.AddComponent<NativeAvatarPreview>();
                    view.Avatar.ApplyHnpc(view.Definition.HnpcAppearance);
                    Assert.That(view.Avatar.LastError, Is.Null);
                }
                else
                {
                    var prefab = view.Definition.Hostile ? NativeModelAssets.Load(view.Definition.Model) :
                        AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/Characters/NPCs/{rig}/Prefabs/{rig}.prefab");
                    model = Object.Instantiate(prefab, npc.transform, false);
                    view.NpcAnimator = model.GetComponent<NativeNpcAnimator>();
                }
                string tile = $"map_{x / 51200:00}_{y / 51200:00}";
                using var cell = fullCell ? new GroundingTestCell(EnvironmentWorldWorkspace.ScenePath(tile)) : new GroundingTestCell();
                if (!fullCell) cell.AddTerrain(tile);
                cell.Present(stream);
                view.BindNpcRig(world, model ? model.transform : null);
                if (model) Assert.That(model.transform.localScale.x, Is.EqualTo(view.Definition.Scale));
                Assert.That(view.FollowsFloor, Is.True);
                Assert.That(npc.transform.position.y, Is.EqualTo(floor).Within(.02f));
                Assert.That(view.FloorHeight(stream, npc.transform.position), Is.EqualTo(floor).Within(.02f));
                Assert.That(view.HasPath, Is.False);
                Assert.That(view.Destination, Is.EqualTo(WorldCoordinates.FromServer(x, y, z)));
                Assert.That(view.Entity.Z, Is.EqualTo(z));
                if (checkSlope)
                {
                    var animator = view.NpcAnimator;
                    animator.EventWorld = world;
                    animator.EventActor = view;
                    LifecycleTest.Invoke(animator, "LateUpdate");
                    Assert.That(model.transform.forward.y, Is.GreaterThan(.12f));
                    using var data = new SerializedObject(animator);
                    var wheels = data.FindProperty("wheels");
                    Assert.AreEqual(4, wheels.arraySize);
                    for (int i = 0; i < wheels.arraySize; i++)
                    {
                        var wheel = wheels.GetArrayElementAtIndex(i);
                        var hub = (Transform)wheel.FindPropertyRelative("Hub").objectReferenceValue;
                        float radius = wheel.FindPropertyRelative("Radius").floatValue * model.transform.lossyScale.y;
                        float? road = stream.StandingNpcFloor(hub.position, 2f);
                        Assert.That(road, Is.EqualTo(hub.position.y - radius).Within(.08f), hub.name);
                    }
                }
                if (view.NpcAnimator && view.NpcAnimator.HasGroundAnchor)
                    AssertTrafficClearance(view, world);
                else if (view.Definition.BlocksPlayer)
                    Assert.That(view.Body && view.Body.enabled, Is.True, rig);
            }
            finally
            {
                UnityEngine.Random.state = random;
                Object.DestroyImmediate(npc);
                Object.DestroyImmediate(host);
            }
        }

        static void AssertTrafficClearance(NetworkEntityView view, NetworkWorldController world)
        {
            var animator = view.NpcAnimator;
            Assert.That(view.Body, Is.Null);
            var chassis = animator.GetComponentsInChildren<MeshCollider>(true).Single();
            Assert.That(chassis.sharedMesh, Is.Not.Null);
            animator.EventWorld = world;
            animator.EventActor = view;
            animator.Animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            animator.Animator.Rebind();
            animator.Animator.Update(0);
            using var data = new SerializedObject(animator);
            var wheels = data.FindProperty("wheels");
            var hubs = Enumerable.Range(0, wheels.arraySize).Select(i =>
                (Transform)wheels.GetArrayElementAtIndex(i).FindPropertyRelative("Hub").objectReferenceValue).ToArray();
            Assert.AreEqual(4, hubs.Length);
            LifecycleTest.Invoke(animator, "LateUpdate");
            var parked = hubs.Select(hub => hub.position.y).ToArray();
            var origin = view.transform.position;
            view.Destination += Vector3.forward;
            foreach (float speed in new[] { 4f, 4f, 0f })
            {
                view.Speed = speed;
                view.RecordNpcWaypoint(0);
                view.RefreshNpcAnimation(0);
                LifecycleTest.Invoke(animator, "LateUpdate");
                var solids = view.GetComponentsInChildren<Collider>().Where(c => c.enabled && !c.isTrigger);
                Assert.That(solids, Is.EqualTo(new[] { chassis }), $"Traffic speed {speed}");
                float lift = speed > 0 ? .08f : 0;
                Assert.That(view.transform.position, Is.EqualTo(origin));
                Assert.That(animator.transform.position.y, Is.EqualTo(origin.y + lift).Within(.001f));
                for (int i = 0; i < hubs.Length; i++)
                    Assert.That(hubs[i].position.y, Is.EqualTo(parked[i] + lift).Within(.001f), hubs[i].name);
            }
        }

        [Test]
        public void StandingSpeakerSettlesOnGeniusGroveTerrainWithoutChangingThePacket()
        {
            var host = new GameObject("Overworld");
            host.SetActive(false);
            try
            {
                var world = host.AddComponent<NetworkWorldController>();
                var stream = host.AddComponent<WorldStreamer>();
                typeof(NetworkWorldController).GetProperty(nameof(world.Stream)).SetValue(world, stream);
                var npc = new GameObject("Mandark");
                npc.transform.SetParent(host.transform);
                var view = npc.AddComponent<NetworkEntityView>();
                view.Definition = WorldNpcCatalog.Load().Find(771);
                var session = new WorldEntitySession(1);
                Assert.True(session.Apply(new ProtocolFrame(ProtocolWorld.NpcEnter,
                    ProtocolTravel.Words(71, 771, 1, 0, 596200, 80900, -5600, 0, 0))));
                view.Entity = session.Entities.Single();
                view.Destination = npc.transform.position = WorldCoordinates.FromServer(596200, 80900, -5600);
                Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(
                    "Assets/Characters/NPCs/npc_mandark/Prefabs/npc_mandark.prefab"), npc.transform, false);
                view.BindNpcRig(world);
                Assert.That(view.FollowsFloor, Is.True);
                Assert.That(npc.transform.position.y, Is.EqualTo(-56f), "Before admission the packet owns the height.");

                using var cell = new GroundingTestCell();
                var terrain = cell.AddTerrain("map_11_01");
                var origin = terrain.position;
                cell.Present(stream);
                var position = npc.transform.position;
                position.y = view.FloorHeight(stream, position);
                npc.transform.position = position;
                Assert.That(position.y, Is.EqualTo(-56.70f).Within(.02f));
                Assert.That(view.HasPath, Is.False);
                Assert.That(view.Destination.y, Is.EqualTo(-56f));
                Assert.That(view.Entity.Z, Is.EqualTo(-5600));
                var canopy = GameObject.CreatePrimitive(PrimitiveType.Plane);
                canopy.name = "Low canopy";
                cell.AddRoot(canopy);
                canopy.transform.position = position + Vector3.up;
                Physics.SyncTransforms();
                Assert.IsTrue(stream.Owns(canopy.GetComponent<MeshCollider>()));
                Assert.That(view.FloorHeight(stream, position), Is.EqualTo(-56.70f).Within(.02f));
                var raised = position + Vector3.up * 20;
                Assert.That(stream.NpcFloor(raised, 2), Is.Null, "A long probe cannot cross a deck.");
                canopy.layer = SurfaceInfection.WaterLayer;
                Assert.That(stream.NpcFloor(raised, 2), Is.Null, "A long probe cannot cross water.");
                canopy.SetActive(false);
                Physics.SyncTransforms();
                Assert.That(stream.NpcFloor(raised, 2), Is.EqualTo(position.y).Within(.02f));
                terrain.position = origin + Vector3.down;
                Physics.SyncTransforms();
                Assert.That(view.FloorHeight(stream, position), Is.EqualTo(-57.70f).Within(.02f),
                    "A missing nearby surface can leave a speaker more than half a body height above terrain.");
                foreach (float offset in new[] { 2f, -3f })
                {
                    terrain.position = origin + Vector3.up * offset;
                    Physics.SyncTransforms();
                    position.y = view.FloorHeight(stream, position);
                    Assert.That(position.y, Is.EqualTo(-56f), "Do not move a speaker to another storey.");
                    Assert.That(view.FloorHeight(stream, position), Is.EqualTo(-56f), "The next check must keep the same floor.");
                }
                foreach (bool temporary in new[] { true, false })
                {
                    var data = ProtocolTravel.Words(71, temporary ? 18 : 2, BitConverter.SingleToInt32Bits(1));
                    Assert.True(session.Apply(new ProtocolFrame(0x3100013c, data)));
                    view.Entity = session.Entities.Single();
                    Assert.AreEqual(temporary, view.Entity.Summoned);
                    Assert.True(view.Entity.Interactable && view.Entity.MapIcon);
                    Assert.That(view.FloorHeight(stream, position), Is.EqualTo(temporary ? -59.70f : -56f).Within(.02f));
                    Assert.AreEqual(-5600, view.Entity.Z);
                }
            }
            finally { Object.DestroyImmediate(host); }
        }

        [TestCase(true, false, false)]
        [TestCase(false, true, false)]
        [TestCase(false, false, true)]
        public void NpcAndPlayerFootPlacementHaveIndependentAdminSwitches(bool player, bool moving, bool npc)
        {
            var host = new GameObject("Foot placement switches");
            try
            {
                var world = host.AddComponent<NetworkWorldController>();
                var avatar = host.AddComponent<NativeAvatarPreview>();
                var settings = new SettingsPreferences();
                settings.Set("display.foot_ik", player);
                settings.Set("display.moving_foot_ik", moving);
                settings.Set("display.npc_foot_ik", npc);
                settings.Apply();
                world.Preferences = settings.Committed;
                world.ConfigureCamera(settings, ChatCommandCatalog.Developer);
                world.ConfigureAvatarPose(avatar);
                Assert.AreEqual(player, avatar.AdaptFeet);
                Assert.AreEqual(moving, avatar.AdaptMovingFeet);
                world.ConfigureAvatarPose(avatar, new WorldNpcDefinition { Team = 1 });
                Assert.AreEqual(npc, avatar.AdaptFeet);
                Assert.AreEqual(npc, avatar.AdaptMovingFeet);
                world.ConfigureAvatarPose(avatar, new WorldNpcDefinition { Team = 2 });
                Assert.False(avatar.AdaptFeet);
                Assert.False(avatar.AdaptMovingFeet);
                world.ConfigureCamera(settings, 100);
                Assert.False(world.UseFootIk);
                Assert.False(world.UseMovingFootIk);
                Assert.False(world.UseNpcFootIk);
            }
            finally { Object.DestroyImmediate(host); }
        }

        [TestCase("npc_numbuh_two", true)]
        [TestCase("npc_numbuh_two_future", true)]
        [TestCase("npc_big_chill", false)]
        [TestCase("npc_mandark", true)]
        [TestCase("npc_dexter", true)]
        [TestCase("npc_bubbles", true)]
        [TestCase("npc_bubbles_tutorial", false)]
        [TestCase("npc_numbuh_one", false)]
        [TestCase("npc_blossom", false)]
        [TestCase("npc_buttercup", false)]
        [TestCase("npc_computress", false)]
        [TestCase("npc_demongo", false)]
        public void FootPlacementUsesTheAnimatedFeetInsteadOfTheGroundHelper(string rig, bool supported)
        {
            string folder = $"Assets/Characters/NPCs/{rig}";
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>($"{folder}/Prefabs/{rig}.prefab");
            var model = Object.Instantiate(prefab);
            try
            {
                var pose = GroundLegPose.Bind(model.transform, model.GetComponentsInChildren<Transform>(true));
                Assert.NotNull(pose);
                var clip = AssetDatabase.LoadAllAssetsAtPath($"{folder}/Models/{rig}.glb").OfType<AnimationClip>()
                    .First(c => c.name.StartsWith("stand1", StringComparison.Ordinal));
                foreach (float time in new[] { 0f, .25f, .5f, .75f })
                {
                    clip.SampleAnimation(model, time * clip.length);
                    Assert.AreEqual(supported, pose.HasGroundSupport, $"{rig} at {time}");
                }
            }
            finally { Object.DestroyImmediate(model); }
        }

        [TestCase("Player/Base/Female/Skeleton", "female_skeleton")]
        [TestCase("NPCs/npc_numbuh_two", "npc_numbuh_two")]
        [TestCase("NPCs/npc_mandark", "npc_mandark")]
        public void FootPlacementAlignsWithASlopeAndRestoresThePose(string folder, string rig)
        {
            string path = $"Assets/Characters/{folder}";
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>($"{path}/Prefabs/{rig}.prefab");
            var model = Object.Instantiate(prefab);
            var floor = new GameObject("Inclined floor").AddComponent<BoxCollider>();
            try
            {
                var clip = AssetDatabase.LoadAllAssetsAtPath($"{path}/Models/{rig}.glb").OfType<AnimationClip>()
                    .First(c => c.name.StartsWith("stand1", StringComparison.Ordinal));
                clip.SampleAnimation(model, 0);
                var origin = new Vector3(6100, 1000, 6100);
                model.transform.position = origin;
                var bones = model.GetComponentsInChildren<Transform>(true);
                var pose = GroundLegPose.Bind(model.transform, bones);
                Assert.NotNull(pose);
                var left = bones.First(b => b.name == "Bip01 L Foot");
                var right = bones.First(b => b.name == "Bip01 R Foot");
                var originalLeft = left.rotation;
                var originalRight = right.rotation;
                floor.size = new Vector3(8, .2f, 8);
                foreach (float bank in new[] { 12f, -12f })
                {
                    var tilt = Quaternion.Euler(0, 0, bank);
                    floor.transform.SetPositionAndRotation(origin - tilt * Vector3.up * .1f, tilt);
                    Physics.SyncTransforms();
                    pose.Apply(true, 0, 1);
                    Assert.That(Quaternion.Angle(left.rotation, bank > 0 ? originalLeft : tilt * originalLeft), Is.LessThan(.1f));
                    Assert.That(Quaternion.Angle(right.rotation, bank < 0 ? originalRight : tilt * originalRight), Is.LessThan(.1f));
                    Assert.AreEqual(origin, model.transform.position);
                    pose.Restore();
                    Assert.That(Quaternion.Angle(left.rotation, originalLeft), Is.LessThan(.1f));
                    Assert.That(Quaternion.Angle(right.rotation, originalRight), Is.LessThan(.1f));
                    pose.Apply(false, 0, .016f);
                    pose.Apply(true, 0, 0);
                    Assert.That(Quaternion.Angle(left.rotation, originalLeft), Is.LessThan(.1f));
                    Assert.That(Quaternion.Angle(right.rotation, originalRight), Is.LessThan(.1f));
                    pose.Restore();
                }
            }
            finally
            {
                Object.DestroyImmediate(floor.gameObject);
                Object.DestroyImmediate(model);
            }
        }

        [TestCase(1046, "npc_dexbot_tracks", 0, true)]
        [TestCase(2617, "npc_monkey_skyway_agent_purple", 0, true)]
        [TestCase(3111, "npc_monkey_skyway_agent_black", 0, false)]
        [TestCase(714, "npc_frankie", 0, true)]
        [TestCase(726, "npc_bloo", 0, true)]
        [TestCase(3298, "npc_jeff", 0, true)]
        [TestCase(1598, "npc_penguin", 0, true)]
        [TestCase(3274, "npc_mandroid_spring", 0, true)]
        [TestCase(3339, "npc_mandroid_tracks", 0, true)]
        [TestCase(771, "npc_mandark", 0, true)]
        [TestCase(728, "npc_dexter", 0, true)]
        [TestCase(1004, "npc_dexbot_spring", 0, true)]
        [TestCase(1005, "npc_mandroid_tracks", 0, true)]
        [TestCase(1773, "npc_mandroid_wheel", 0, true)]
        [TestCase(3206, "npc_mandroid_chef", 0, true)]
        [TestCase(981, "npc_mandroid_disguise", 0, true)]
        [TestCase(704, "npc_numbuh_two", 0, true)]
        [TestCase(715, "npc_mr_herriman", 0, true)]
        [TestCase(769, "npc_numbuh_two_future", 0, true)]
        [TestCase(1183, "npc_numbuh_two_future", 14, true)]
        [TestCase(771, "npc_mandark", 12, false)]
        [TestCase(730, "npc_computress", 0, false)]
        [TestCase(773, "npc_buttercup", 0, false)]
        [TestCase(1046, "npc_mandark", 0, false)]
        public void SpeakerGroundingRespectsRigMapAndWarpCategory(int type, string rig, int map, bool expected)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/Characters/NPCs/{rig}/Prefabs/{rig}.prefab");
            var definition = WorldNpcCatalog.Load().Find(type);
            var bones = prefab.GetComponentsInChildren<Transform>(true);
            var animator = prefab.GetComponentInChildren<NativeNpcAnimator>(true);
            Assert.That(NetworkEntityView.IsStandingSpeaker(definition, map, prefab.transform, bones, animator), Is.EqualTo(expected));
        }

        [TestCase("npc_passenger_car")]
        [TestCase("npc_pickup_truck")]
        public void ParkedVehicleKeepsItsTyresNearTheRoadDuringIdle(string rig)
        {
            string folder = $"Assets/Characters/NPCs/{rig}";
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>($"{folder}/Prefabs/{rig}.prefab");
            var model = Object.Instantiate(prefab);
            var mesh = new Mesh();
            try
            {
                var animator = model.GetComponent<NativeNpcAnimator>();
                var renderer = model.GetComponentInChildren<SkinnedMeshRenderer>();
                var clip = AssetDatabase.LoadAllAssetsAtPath($"{folder}/Models/{rig}.glb").OfType<AnimationClip>()
                    .First(c => c.name.StartsWith("stand1", StringComparison.Ordinal));
                Assert.That(animator.HasGroundAnchor, Is.True);
                model.transform.SetPositionAndRotation(new Vector3(3521.63f, -57.2f, 3398.12f), Quaternion.Euler(0, 125, 0));
                model.transform.localScale = Vector3.one * .95f;
                foreach (float time in new[] { 0f, .5f, 1.5f, 2.5f, 3f })
                {
                    clip.SampleAnimation(model, time);
                    LifecycleTest.Invoke(animator, "LateUpdate");
                    renderer.BakeMesh(mesh);
                    float bottom = mesh.vertices.Min(v => renderer.transform.TransformPoint(v).y);
                    Assert.That(bottom, Is.EqualTo(model.transform.position.y).Within(.06f), $"time {time}");
                    // BakeMesh already includes the actor's 0.95 scale in the
                    // displacement from the chassis pivot. Applying that scale
                    // twice lifts the tyre contact by about five centimetres.
                    var chassis = renderer.transform;
                    var vertices = mesh.vertices.Select(v =>
                        model.transform.InverseTransformPoint(chassis.position + chassis.rotation * v)).ToArray();
                    foreach (int side in new[] { -1, 1 })
                    foreach (int end in new[] { -1, 1 })
                        Assert.That(vertices.Where(v => v.x * side > .35f && v.z * end > .35f).Min(v => v.y),
                            Is.EqualTo(0f).Within(.035f), $"wheel {side}/{end} at {time}");
                    LifecycleTest.Invoke(animator, "LateUpdate");
                    renderer.BakeMesh(mesh);
                    Assert.That(mesh.vertices.Min(v => renderer.transform.TransformPoint(v).y), Is.EqualTo(bottom).Within(.001f));
                }
            }
            finally
            {
                Object.DestroyImmediate(mesh);
                Object.DestroyImmediate(model);
            }
        }

        [Test]
        public void HumanIdleSelectionNeverStartsTravelFromAStandTable()
        {
            var travel = new[] { "run", "walk", "stand1" };
            for (int roll = 0; roll < 100; roll++)
                Assert.That(NetworkEntityView.SelectHumanIdle(travel, roll, "stand1"), Is.EqualTo("stand1"));
            var gestures = new[] { "stand1", "report", "scratch" };
            Assert.That(NetworkEntityView.SelectHumanIdle(gestures, 40, "stand1"), Is.EqualTo("report"));
            Assert.That(NetworkEntityView.SelectHumanIdle(gestures, 40, "report"), Is.EqualTo("stand1"));
        }

        [TestCase(2517, "rifleguard")]
        [TestCase(2473, "rifleguard")]
        [TestCase(2537, "swordguard")]
        [TestCase(2504, "rocketstand1")]
        [TestCase(681, "pistolstand1")]
        public void ArmedHumanIdleKeepsItsWeaponPoseAcrossLoopBoundaries(int type, string idle)
        {
            var root = new GameObject("Armed human NPC");
            var random = UnityEngine.Random.state;
            try
            {
                var view = root.AddComponent<NetworkEntityView>();
                view.Entity = new WorldEntity { Kind = WorldEntityKind.Npc, NpcType = type, Hp = 100 };
                view.Definition = WorldNpcCatalog.Load().Find(type);
                view.Avatar = root.AddComponent<NativeAvatarPreview>();
                view.Avatar.ApplyHnpc(view.Definition.HnpcAppearance);
                Assert.That(view.Avatar.LastError, Is.Null);
                Assert.That(view.Avatar.HnpcWeaponIdle, Is.EqualTo(idle));
                for (int roll = 0; roll < 100; roll++)
                    Assert.That(NetworkEntityView.SelectHumanIdle(view.Definition.IdleClips, roll, idle, idle), Is.EqualTo(idle));

                var animator = view.Avatar.PlayerAnimation;
                view.RefreshNpcAnimation(Time.time);
                float elapsed = animator.Duration(idle) + .1f;
                animator.Animator.Update(elapsed);
                view.RefreshNpcAnimation(Time.time + elapsed);
                animator.Animator.Update(0);
                var state = animator.Animator.GetCurrentAnimatorStateInfo(0);
                Assert.That(state.shortNameHash, Is.EqualTo(Animator.StringToHash(idle)));
                Assert.That(state.loop, Is.True);
                Assert.That(state.normalizedTime, Is.GreaterThan(1), "The same loop was rewound.");
            }
            finally
            {
                UnityEngine.Random.state = random;
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void LauncherNpcKeepsItsAuthoredIdleVariants()
        {
            string[] variants = WorldNpcCatalog.Load().Find(3476).IdleClips;
            Assert.That(NetworkEntityView.SelectHumanIdle(variants, 0, null, "rocketstand1"), Is.EqualTo("rocketstand4"));
            Assert.That(NetworkEntityView.SelectHumanIdle(variants, 80, null, "rocketstand1"), Is.EqualTo("rocketstand3"));
        }

        [Test]
        public void AimSkipsDefeatedEnemiesEvenWhenTheirCapsulesCoincide()
        {
            var root = new GameObject("Aim test");
            try
            {
                root.transform.position = new Vector3(-10000, 8000, -10000);
                var observer = Child("Observer", 0);
                observer.SetActive(false);
                var world = observer.AddComponent<NetworkWorldController>();
                var camera = observer.AddComponent<Camera>();
                camera.enabled = false;
                var replicas = observer.AddComponent<NetworkWorldEntities>();
                typeof(NetworkWorldController).GetProperty(nameof(world.Player)).SetValue(world, observer.transform);
                typeof(NetworkWorldController).GetProperty(nameof(world.View)).SetValue(world, camera);
                typeof(NetworkWorldController).GetProperty(nameof(world.Replicas)).SetValue(world, replicas);

                var front = Enemy(1, 3);
                var first = Enemy(2, 5);
                var second = Enemy(3, 5);
                Physics.SyncTransforms();
                Assert.AreSame(front, world.Target());

                // Check both orders without assuming how PhysX sorts hits at an identical distance.
                front.Entity.Hp = first.Entity.Hp = 0;
                Assert.AreSame(second, world.Target(out var contact));
                Assert.That(contact.Value.z - root.transform.position.z, Is.EqualTo(4.5f).Within(.01f));
                first.Entity.Hp = 1;
                second.Entity.Hp = 0;
                Assert.AreSame(first, world.Target());
                first.Entity.Hp = 0;
                Assert.IsNull(world.Target(out contact));
                Assert.IsNull(contact);

                first.Entity.Hp = 1;
                var player = Child("Player", 3.25f);
                typeof(NetworkWorldController).GetProperty(nameof(world.Player)).SetValue(world, player.transform);
                front.Definition.Team = 1;
                Assert.AreSame(first, world.Target(out contact), "A speaker behind the player must not block an enemy ahead.");
                Assert.That(contact.Value.z - root.transform.position.z, Is.EqualTo(4.5f).Within(.01f));
                first.Entity.Hp = 0;
                Assert.AreSame(front, world.Target(), "A nearby speaker remains available when the enemy dies.");
                first.Entity.Hp = 1;
                player.transform.localPosition = Vector3.forward * 2;
                Assert.AreSame(front, world.Target(), "A speaker in front of the player retains priority.");
                front.Definition.Team = 2;
                Child("Wall", 4).AddComponent<BoxCollider>();
                Physics.SyncTransforms();
                Assert.IsNull(world.Target(out contact));
                Assert.That(contact.Value.z - root.transform.position.z, Is.EqualTo(3.5f).Within(.01f));

                front.Definition.Team = 1;
                Assert.AreSame(front, world.Target(), "A non-hostile speaker remains selectable at zero HP.");
                front.Entity = new WorldEntity { Kind = WorldEntityKind.Player, Id = 4, Hp = 0 };
                front.Definition = null;
                Assert.AreSame(front, world.Target(), "A fallen player can still be targeted for revival.");

                GameObject Child(string name, float distance)
                {
                    var child = new GameObject(name);
                    child.transform.SetParent(root.transform, false);
                    child.transform.localPosition = Vector3.forward * distance;
                    return child;
                }

                NetworkEntityView Enemy(int id, float distance)
                {
                    var actor = Child("Enemy " + id, distance).AddComponent<NetworkEntityView>();
                    actor.Entity = new WorldEntity { Kind = WorldEntityKind.Npc, Id = id, Hp = 1 };
                    actor.Definition = new WorldNpcDefinition { Team = 2 };
                    var capsule = actor.gameObject.AddComponent<CapsuleCollider>();
                    capsule.radius = .5f;
                    capsule.isTrigger = true;
                    return actor;
                }
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void WeaponConeUsesCameraYawNpcHeightAndServerRange()
        {
            var player = new Vector3(-10000, 8000, -10000);
            var rifle = new WorldWeaponDefinition { Range = 15, Angle = 20 };
            var cone = new WeaponTargetCone(player, new Vector3(0, -1, 1), rifle);
            Assert.True(cone.TryDistance(player + new Vector3(3, 0, 10), 5, .5f, out var distance),
                "The XDT angle is measured from the camera heading and must not be halved again.");
            Assert.That(distance, Is.EqualTo(Mathf.Sqrt(109)).Within(.001f));
            Assert.False(cone.TryDistance(player + new Vector3(4, 0, 10), 5, .5f, out _));
            Assert.True(cone.TryDistance(player + Vector3.forward * 16, 2, .5f, out _));
            Assert.False(cone.TryDistance(player + new Vector3(0, -2, 16), 2, .5f, out _),
                "The shard checks the roots even when closer points on the target are in range.");
            Assert.False(cone.TryDistance(player + Vector3.back, 2, .5f, out _));
            Assert.True(cone.TryDistance(player + Vector3.back * .25f, 2, .5f, out _),
                "Inside the target radius the original client skips the angle check.");
        }

        [Test]
        public void WeaponAimRequiresDirectHitBeforeSelectingExtraEnemies()
        {
            var root = new GameObject("Weapon cone");
            try
            {
                root.transform.position = new Vector3(-10000, 8000, -10000);
                var observer = Child("Camera", new Vector3(0, 1.7f, -4));
                observer.SetActive(false);
                var world = observer.AddComponent<NetworkWorldController>();
                var camera = observer.AddComponent<Camera>();
                var replicas = observer.AddComponent<NetworkWorldEntities>();
                var player = Child("Player", Vector3.zero);
                NativePlayerMotor.Configure(player.AddComponent<CharacterController>());
                Child("Ground", Vector3.down * .5f).AddComponent<BoxCollider>().size = new Vector3(30, 1, 40);
                typeof(NetworkWorldController).GetProperty(nameof(world.Player)).SetValue(world, player.transform);
                typeof(NetworkWorldController).GetProperty(nameof(world.View)).SetValue(world, camera);
                typeof(NetworkWorldController).GetProperty(nameof(world.Replicas)).SetValue(world, replicas);
                const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
                var hand = typeof(NetworkWorldController).GetField("equippedWeaponId", fields);
                hand.SetValue(world, 420);
                var rifle = WorldWeaponCatalog.Load().Find(420);
                var actors = (Dictionary<(WorldEntityKind, int), NetworkEntityView>)
                    typeof(NetworkWorldEntities).GetField("views", fields).GetValue(replicas);
                var far = Enemy(4, 0, 12);
                var right = Enemy(3, 2, 9);
                var left = Enemy(2, -2, 7);
                var close = Enemy(1, 1.5f, 5);
                var outside = Enemy(5, 2, 4);
                Physics.SyncTransforms();

                Assert.AreSame(far, world.Target(out var contact, out var selection));
                Assert.That(contact.Value.z - root.transform.position.z, Is.InRange(11.5f, 12f));
                Assert.AreSame(far, selection.Primary);
                Assert.True(world.InWeaponReach(close, rifle), "The player capsule and the ground do not obstruct the weapon.");
                Assert.False(world.InWeaponReach(outside, rifle));
                var sword = new WorldWeaponDefinition { EquipType = 1, Range = 2, Angle = 90 };
                bool Reticle(WorldWeaponDefinition weapon) => UI.GameplayUiController.InWeaponReticleRange(
                    player.transform.position, camera.transform.forward, far, weapon);
                Assert.False(Reticle(sword), "The distant camera target is still available for Nano skills, but not the sword.");
                Assert.True(Reticle(rifle));
                foreach (int mode in new[] { 5, 6 })
                    Assert.False(Reticle(new WorldWeaponDefinition { Mode = mode, Range = 100, Angle = 90 }));
                far.transform.localPosition = Vector3.forward * 3;
                Assert.True(Reticle(sword), "The target extent is included at the server's exact reach boundary.");
                far.transform.localPosition = Vector3.forward * 3.01f;
                Assert.False(Reticle(sword));
                far.transform.localPosition = Vector3.forward * 12;
                Physics.SyncTransforms();
                CollectionAssert.AreEqual(new[] { 4, 1, 2 }, selection.Ids());
                Assert.AreSame(close, selection.Secondary);
                Assert.AreSame(left, selection.Tertiary);
                hand.SetValue(world, 564);
                Assert.AreSame(far, world.Target(out _, out selection));
                CollectionAssert.AreEqual(new[] { 4, 1, 2 }, selection.Ids(), "The scattergun keeps the direct hit plus two nearby enemies.");
                hand.SetValue(world, 621);
                Assert.AreSame(far, world.Target(out _, out selection));
                CollectionAssert.AreEqual(new[] { 4 }, selection.Ids(), "Switching to a pistol clears the extra locks.");
                var skill = new WorldSkillDefinition { TargetType = 1, TargetingType = 1, Range = 15 };
                Assert.True(Gameplay.NanoActions.CanTargetEnemy(skill, world.Target(), player.transform.position));
                skill.Range = 6;
                Assert.False(Gameplay.NanoActions.CanTargetEnemy(skill, world.Target(), player.transform.position));
                hand.SetValue(world, 365);
                Assert.AreSame(far, world.Target(out _, out selection), "Projectile aim stays on the camera ray.");
                CollectionAssert.IsEmpty(selection.Ids());
                hand.SetValue(world, 43);
                Assert.AreSame(far, world.Target(out _, out selection), "The distant ray still supports Nano aim.");
                CollectionAssert.IsEmpty(selection.Ids(), "A sword does not mark distant targets.");
                left.transform.localPosition = new Vector3(-2, 0, 2);
                right.transform.localPosition = new Vector3(2, 0, 2);
                Physics.SyncTransforms();
                Assert.AreSame(far, world.Target(out _, out selection));
                CollectionAssert.IsEmpty(selection.Ids(), "The sword cannot substitute a closer target to the side.");
                close.transform.localPosition = Vector3.forward * 2;
                Physics.SyncTransforms();
                Assert.AreSame(close, world.Target(out _, out selection));
                CollectionAssert.AreEqual(new[] { 1, 2, 3 }, selection.Ids(), "The sword covers both flanks and breaks distance ties by ID.");
                hand.SetValue(world, 420);
                right.transform.localPosition = new Vector3(2, 0, 9);
                close.Entity.Hidden = true;
                left.Entity.Hp = 0;
                far.gameObject.SetActive(false);
                Physics.SyncTransforms();
                Assert.IsNull(world.Target(out contact, out selection), "A miss cannot select an enemy in the cone.");
                CollectionAssert.IsEmpty(selection.Ids());
                Assert.IsNull(contact);
                right.transform.localPosition = Vector3.forward * 9;
                Physics.SyncTransforms();
                Assert.AreSame(right, world.Target(out contact, out selection));
                CollectionAssert.AreEqual(new[] { 3 }, selection.Ids(), "Hidden, dead, inactive and out-of-cone mobs drop out immediately.");
                Assert.IsNotNull(contact);

                right.transform.localPosition = new Vector3(0, 0, -2);
                Physics.SyncTransforms();
                Assert.IsNull(world.Target(), "A mob between the camera and the player is behind the weapon.");
                Assert.False(world.InWeaponReach(right, rifle));
                right.transform.localPosition = new Vector3(0, 0, 4);
                Child("Low wall", new Vector3(0, .6f, 2)).AddComponent<BoxCollider>().size = new Vector3(6, 1.2f, .2f);
                Physics.SyncTransforms();
                Assert.IsNull(world.Target(out _, out selection), "The camera can see over this wall but the weapon cannot.");
                CollectionAssert.IsEmpty(selection.Ids());
                Assert.False(world.InWeaponReach(right, rifle));

                GameObject Child(string name, Vector3 position)
                {
                    var child = new GameObject(name);
                    child.transform.SetParent(root.transform, false);
                    child.transform.localPosition = position;
                    return child;
                }

                NetworkEntityView Enemy(int id, float x, float z)
                {
                    var actor = Child("Mob " + id, new Vector3(x, 0, z)).AddComponent<NetworkEntityView>();
                    actor.Entity = new WorldEntity { Kind = WorldEntityKind.Npc, Id = id, Hp = 1 };
                    actor.Definition = new WorldNpcDefinition { Team = 2, Height = 2, Radius = .5f };
                    var capsule = actor.gameObject.AddComponent<CapsuleCollider>();
                    capsule.center = Vector3.up;
                    capsule.height = 2;
                    capsule.radius = .5f;
                    capsule.isTrigger = true;
                    actors.Add((WorldEntityKind.Npc, id), actor);
                    return actor;
                }
            }
            finally { Object.DestroyImmediate(root); }
        }

        static T CopySceneComponent<T>(Transform parent, T source) where T : MonoBehaviour
        {
            var host = new GameObject(source.name);
            host.transform.SetParent(parent, false);
            host.transform.SetPositionAndRotation(source.transform.position, source.transform.rotation);
            host.transform.localScale = source.transform.lossyScale;
            var copy = host.AddComponent<T>();
            EditorUtility.CopySerialized(source, copy);
            if (source is WorldTrigger original && copy is WorldTrigger trigger)
            {
                Assert.IsInstanceOf<SphereCollider>(original.Volume);
                Assert.True(original.Volume.isTrigger && original.Volume.gameObject == source.gameObject);
                if (!host.TryGetComponent<SphereCollider>(out var volume)) volume = host.AddComponent<SphereCollider>();
                EditorUtility.CopySerialized(original.Volume, volume);
                trigger.Volume = volume;
            }
            return copy;
        }

        [Test]
        public void PublishedKndZiplineUsesItsNativeVolumeAndLeavesTheActiveCell()
        {
            var root = new GameObject("KND zipline contract");
            WorldSceneZipline trigger = null;
            try
            {
                trigger = EnvironmentCellBinding.Read("map_12_15", cell =>
                    CopySceneComponent(root.transform, cell.GetComponentsInChildren<WorldSceneZipline>()
                        .Single(t => t.ObjectId == 402000002)));
                LifecycleTest.Invoke(trigger, "OnEnable");
                Physics.SyncTransforms();
                var volume = (SphereCollider)trigger.Volume;
                var center = trigger.transform.TransformPoint(volume.center);
                var route = trigger.Route;
                Assert.IsTrue(route.Active);
                Assert.AreSame(trigger, route.Owner);
                Assert.That(Vector3.Distance(route.Start, route.End), Is.GreaterThan(.01f));
                Assert.That(route.Speed, Is.EqualTo(6f));
                Assert.That(Physics.OverlapSphere(center, .01f, ~0, QueryTriggerInteraction.Collide), Does.Contain(volume));
                Assert.That(Physics.OverlapSphere(center + Vector3.up * 100, .01f, ~0, QueryTriggerInteraction.Collide),
                    Has.No.Member(volume));
                root.SetActive(false);
                Assert.IsFalse(route.Active, "An unloading cell must never admit a ride.");
                LifecycleTest.Invoke(trigger, "OnDisable");
                Assert.IsNull(trigger.Route);
                root.SetActive(true);
                LifecycleTest.Invoke(trigger, "OnEnable");
                Assert.IsFalse(route.Active, "Re-enabling must not resume a stale ride.");
                Assert.IsTrue(trigger.Route.Active);
            }
            finally
            {
                if (trigger) LifecycleTest.Invoke(trigger, "OnDisable");
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void JumpPadRequiresEntryAndContactWithItsOwnSurfaceWithinThreeSeconds()
        {
            var root = new GameObject("Jump pad test");
            var player = new GameObject("Jump pad probe");
            WorldSceneJumpPad trigger = null;
            try
            {
                var surface = root.AddComponent<BoxCollider>();
                trigger = EnvironmentCellBinding.Read("map_11_01", cell =>
                {
                    var source = cell.GetComponentsInChildren<WorldSceneJumpPad>().Single(t => t.ObjectId == 27000012);
                    Assert.That(source.Models.Any(m => m.GetComponentInChildren<Collider>(true)), Is.True);
                    var copy = CopySceneComponent(root.transform, source);
                    copy.Models = new[] { surface.transform };
                    return copy;
                });
                LifecycleTest.Invoke(trigger, "OnEnable");
                var motor = player.AddComponent<CharacterController>();
                var pad = trigger.Pad;
                Physics.SyncTransforms();
                var center = new Vector3(5970, -55.57f, 861.98f);
                Assert.That(Vector3.Distance(trigger.Volume.ClosestPoint(center), center), Is.LessThan(.01f));
                Assert.That(Physics.OverlapSphere(center + 4 * Vector3.right, .3f, ~0, QueryTriggerInteraction.Collide),
                    Has.No.Member(trigger.Volume));
                var contact = new JumpPadContact();
                Assert.AreEqual(0, contact.Consume(surface));
                contact.Update(pad, 1);
                Assert.AreEqual(0, contact.Consume(null));
                Assert.AreEqual(0, contact.Consume(motor));
                contact.Update(pad, 2);
                Assert.AreEqual(10, contact.Consume(surface));
                contact.Update(pad, 3);
                Assert.AreEqual(0, contact.Consume(surface));
                contact.Update(null, 4);
                contact.Update(pad, 5);
                contact.Update(pad, 8.1f);
                Assert.AreEqual(0, contact.Consume(surface));
                contact.Update(null, 9);
                contact.Update(pad, 10);
                trigger.enabled = false;
                LifecycleTest.Invoke(trigger, "OnDisable");
                Assert.AreEqual(0, contact.Consume(surface));
                Assert.IsNull(trigger.Pad);
                trigger.enabled = true;
                LifecycleTest.Invoke(trigger, "OnEnable");
                Assert.AreEqual(0, contact.Consume(surface), "A stale contact must not launch after reactivation.");
                contact.Update(trigger.Pad, 11);
                Assert.AreEqual(10, contact.Consume(surface));
            }
            finally
            {
                if (trigger) LifecycleTest.Invoke(trigger, "OnDisable");
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(player);
            }
        }

        [TestCase(13f, false, 8.45f)]
        [TestCase(13f, true, 8.45f)]
        [TestCase(40f, false, 69.31f)]
        [TestCase(40f, true, 80f)]
        public void JumpPadHeightRespectsImpulseAndHeldJump(float power, bool held, float height)
        {
            const float delta = 1f / 60;
            // Step moves at the full launch velocity on the first sweep.
            float velocity = power, rise = power * delta;
            for (int frame = 1; frame < 360 && velocity > 0; frame++)
            {
                float age = frame * delta;
                velocity = WorldJumpPad.Advance(velocity, age, held, delta);
                rise += velocity * delta;
            }
            Assert.That(rise, Is.EqualTo(height).Within(.5f));
        }

        [TestCase(762, 7822.79f, -15.65f, 4893.49f)]
        [TestCase(827, 7777.12f, 2.69f, 5017.47f)]
        public void LairZiplinesReachTheirPublishedLandings(int id, float x, float y, float z)
        {
            EnvironmentCellBinding.Read("map_15_09", owner =>
            {
                var trigger = owner.GetComponentsInChildren<WorldSceneZipline>().Single(t => t.CneId == id);
                var route = new WorldZipline(trigger);
                Assert.That(Vector3.Distance(route.End, new Vector3(x, y, z)), Is.LessThan(.02f));
                return true;
            });
        }

        [TestCase(5f, false, true)]
        [TestCase(5f, true, false)]
        [TestCase(20f, false, false)]
        public void ZiplineMovementReplicatesAttachmentOnlyDuringTheRide(float moved, bool detached, bool attached)
        {
            var request = ProtocolZipline.Movement((100, 200, 300), (400, 500, 600),
                (.25f, -.5f, .75f), moved, 20f, -24, 600, detached);
            Assert.AreEqual(76, request.Length);
            Assert.AreEqual(100, Protocol0104.Read32(request, 8));
            Assert.AreEqual(.75f, BitConverter.Int32BitsToSingle(Protocol0104.Read32(request, 52)));
            Assert.AreEqual(detached ? 1 : 0, Protocol0104.Read32(request, 56));
            var response = new byte[88];
            Array.Copy(request, response, request.Length);
            Protocol0104.Write32(response, 76, 12);
            Protocol0104.Write64(response, 80, 99L);
            Assert.IsTrue(ProtocolWorld.TryDecode(new ProtocolFrame(ProtocolZipline.Broadcast, response), out var updates));
            var entity = updates.Single().Entity;
            Assert.AreEqual((12, 400, 500, 600, -24, 600), (entity.Id, entity.X, entity.Y, entity.Z, entity.Angle, entity.Speed));
            Assert.AreEqual(99UL, entity.ServerTime);
            Assert.AreEqual(attached, entity.Ziplining);
            Assert.AreEqual(!attached, entity.Jumping);
        }

        [Test]
        public void LauncherRequiresANewPressAndChargesThroughTheReleaseFrame()
        {
            var charge = new LauncherCharge();
            Assert.AreEqual(LauncherSignal.None, charge.Step(false, true, .1f), "Releasing the board button must not fire.");
            Assert.AreEqual(0, charge.Gauge);
            Assert.AreEqual(LauncherSignal.Started | LauncherSignal.Pulse, charge.Step(true, false, .25f));
            Assert.AreEqual(LauncherSignal.None, charge.Step(false, false, .75f));
            Assert.AreEqual(1f, charge.Gauge);
            Assert.AreEqual(LauncherSignal.Pulse, charge.Step(false, false, .01f));
            Assert.AreEqual(1f, charge.Gauge);
            Assert.AreEqual(LauncherSignal.None, charge.Step(false, false, .75f));
            Assert.AreEqual(.25f, charge.Gauge);
            Assert.AreEqual(LauncherSignal.Pulse, charge.Step(false, false, .3f));
            Assert.AreEqual(0, charge.Gauge);
            Assert.AreEqual(LauncherSignal.Fired, charge.Step(false, true, .125f));
            Assert.AreEqual(.125f, charge.Gauge);
            Assert.AreEqual(LauncherSignal.None, charge.Step(false, true, .1f));
        }

        [Test]
        public void AuthoredLauncherKeepsItsPlacementAndAllSixSceneModels()
        {
            EnvironmentCellBinding.Read("map_13_02", cell =>
            {
                var launcher = cell.GetComponentsInChildren<WorldSceneLauncher>().Single(p => p.ObjectId == 45000004);
                var volume = (SphereCollider)launcher.Volume;
                var center = launcher.transform.TransformPoint(volume.center);
                Assert.Less(Vector3.Distance(center, new Vector3(6781.84766f, -45.67168f, 1216.69980f)), .002f);
                var offset = launcher.transform.position - center;
                Assert.Less(Vector3.Distance(offset, new Vector3(-.02002328f, -2.673634f, -.05636738f)), .002f);
                Assert.AreEqual(225.74537f, launcher.transform.eulerAngles.y, .001f);
                Assert.AreEqual(3.99f, volume.radius * launcher.transform.lossyScale.x, .001f);
                Assert.AreEqual((10f, 20f), (launcher.MinimumPower, launcher.MaximumPower));
                Assert.AreEqual(new Vector2(50, 40), launcher.AimLimits);
                Assert.That(launcher.Models, Has.Length.EqualTo(6));
                var parts = new[] { "Part03", "Part11", "Part02", "Part16", "Part07", "Part14" };
                var upper = new Vector3(6781.895f, -45.31368f, 1216.751f);
                var lower = new Vector3(6781.795f, -48.019993f, 1216.6161f);
                var orientation = new Quaternion(.69098073f, -.25336683f, -.29557195f, -.60908794f);
                for (int i = 0; i < parts.Length; i++)
                {
                    var target = launcher.Models[i];
                    Assert.True(target && target.gameObject.scene == cell, parts[i]);
                    string path = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(target.gameObject);
                    Assert.That(path, Does.EndWith("/LaunchersA_Suburbs_01_" + parts[i] + ".prefab"));
                    Assert.IsNotNull(target.GetComponentInChildren<MeshRenderer>(true), parts[i]);
                    Assert.Less(Vector3.Distance(target.position, i < 2 ? upper : lower), .002f, parts[i]);
                    Assert.Less(Quaternion.Angle(target.rotation, orientation), .05f, parts[i]);
                    Assert.Less(Vector3.Distance(target.lossyScale, Vector3.one * 2.14f), .001f, parts[i]);
                }
                return true;
            });
        }

        [Test]
        public void LauncherUsesThePlayerCapsuleAndAimsFromTheModelPivot()
        {
            var root = new GameObject("Launcher test");
            var player = new GameObject("Launcher probe");
            WorldSceneLauncher launcher = null;
            WorldSceneEffect symbol = null;
            try
            {
                var model = new GameObject("Barrel").AddComponent<MeshRenderer>();
                model.transform.SetParent(root.transform, false);
                EnvironmentCellBinding.Read("map_02_12", cell =>
                {
                    var source = cell.GetComponentsInChildren<WorldSceneLauncher>().Single(t => t.ObjectId == 194000126);
                    var sign = source.Models.Last().GetComponent<WorldSceneEffect>();
                    Assert.True(sign);
                    Assert.AreEqual(461, sign.Elements.Single().Definition.Id);
                    symbol = CopySceneComponent(root.transform, sign);
                    launcher = CopySceneComponent(root.transform, source);
                    launcher.Models = new[] { model.transform, symbol.transform };
                    return true;
                });
                LifecycleTest.Invoke(symbol, "Awake");
                LifecycleTest.Invoke(symbol, "OnEnable");
                LifecycleTest.Invoke(symbol.GetComponentInChildren<FFOne.Tutorial.TutorialEffectPlayback>(), "Start");
                LifecycleTest.Invoke(launcher, "OnEnable");
                var origin = new Vector3(1305.14465f, -62.25094f, 6340.82373f);
                player.transform.position = origin;
                var motor = player.AddComponent<CharacterController>();
                NativePlayerMotor.Configure(motor);
                Physics.SyncTransforms();
                var cannon = launcher.Launcher;
                var volume = launcher.Volume;
                bool OverlapsBarrel() => Physics.OverlapCapsule(player.transform.position + .3f * Vector3.up,
                    player.transform.position + 1.3f * Vector3.up, motor.radius, ~0, QueryTriggerInteraction.Collide).Contains(volume);
                Assert.IsTrue(OverlapsBarrel());
                Assert.IsTrue(cannon.Active);
                Assert.True(symbol.Ready);
                Assert.AreEqual(1, symbol.ElementEffectBindings);
                Assert.That(cannon.Models, Does.Contain(model));
                Assert.That(cannon.Models.Length, Is.GreaterThan(1), "The ES461 marker must hide with the barrel.");
                CollectionAssert.AreEquivalent(root.GetComponentsInChildren<Renderer>(true), cannon.Models);
                Assert.That(Vector3.Distance(volume.bounds.center, new Vector3(1305.1663f, -58.27944f, 6340.3869f)), Is.LessThan(.002f));
                Assert.That(Vector3.Distance(cannon.CameraPosition, origin + 1.4f * Vector3.up), Is.LessThan(.002f));
                Assert.Greater(Vector3.Distance(origin, volume.bounds.center), volume.bounds.extents.x);
                Assert.That(Vector2.Distance(cannon.Aim(Vector2.zero, 1, 1, .0334f), new Vector2(-1.6f, 1.6f)), Is.LessThan(.0001f));
                Assert.AreEqual(new Vector2(-45, 50), cannon.Aim(Vector2.zero, 1, 1, 3));
                Assert.AreEqual(new Vector2(0, -50), cannon.Aim(Vector2.zero, -1, -1, 3));
                launcher.enabled = false;
                LifecycleTest.Invoke(launcher, "OnDisable");
                Assert.IsNull(launcher.Launcher);
                Assert.False(cannon.Active);
                LifecycleTest.Invoke(symbol, "OnDisable");
                LifecycleTest.Invoke(symbol, "OnEnable");
                launcher.enabled = true;
                LifecycleTest.Invoke(launcher, "OnEnable");
                Assert.IsFalse(cannon.Active);
                CollectionAssert.AreEquivalent(cannon.Models, launcher.Launcher.Models);
                player.transform.position = origin + 4 * Vector3.right;
                Assert.False(OverlapsBarrel());
            }
            finally
            {
                if (launcher) LifecycleTest.Invoke(launcher, "OnDisable");
                if (symbol)
                {
                    LifecycleTest.Invoke(symbol, "OnDisable");
                    LifecycleTest.Invoke(symbol, "OnDestroy");
                }
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(player);
            }
        }

        [TestCase(-7f)]
        [TestCase(0f)]
        [TestCase(12f)]
        public void LauncherFlightOnlyChangesVerticalSpeed(float vertical)
        {
            var velocity = new Vector3(20, vertical, -13);
            var result = NetworkWorldController.AdvanceLauncherFlight(velocity, .1f);
            Assert.AreEqual(velocity.x, result.x);
            Assert.AreEqual(NativePlayerMotor.AdvanceJump(vertical, .1f), result.y);
            Assert.AreEqual(velocity.z, result.z);
        }

        [Test]
        public void SkywayTurnsWithTheRouteAndKeepsFacingOnVerticalSegments()
        {
            var right = new Vector3(12, 4, 0);
            var turn = NetworkWorldController.SkywayRotation(Quaternion.identity, right, .1f);
            Assert.AreEqual(36, turn.eulerAngles.y, .01f);
            turn = NetworkWorldController.SkywayRotation(turn, right, .3f);
            Assert.Less(Vector3.Angle(Vector3.right, turn * Vector3.forward), .1f);
            Assert.AreEqual(turn, NetworkWorldController.SkywayRotation(turn, Vector3.up, .1f));
            Assert.AreEqual(turn, NetworkWorldController.SkywayRotation(turn, Vector3.zero, .1f));
        }

        [TestCase(3f, 4f, 12f, 1300)]
        [TestCase(-3f, 4f, -12f, 1300)]
        [TestCase(0f, 0f, 0f, 0)]
        public void LauncherPreservesVelocitySpeedAndLanding(float x, float y, float z, int speed)
        {
            var request = ProtocolLauncher.Movement((150, 420, -300), x, y, z, 45);
            Assert.AreEqual(40, request.Length);
            Assert.AreEqual((x * 100, y * 100, z * 100), ((float)Protocol0104.Read32(request, 20),
                (float)Protocol0104.Read32(request, 24), (float)Protocol0104.Read32(request, 28)));
            Assert.AreEqual(speed, Protocol0104.Read32(request, 36));
            var response = new byte[52];
            Array.Copy(request, response, request.Length);
            Protocol0104.Write32(response, 40, 15);
            Protocol0104.Write64(response, 44, 9876543210L);
            Assert.True(ProtocolWorld.TryDecode(new ProtocolFrame(0x31000076, response), out var updates));
            var update = updates.Single();
            Assert.True(update.HasHeading);
            var entity = update.Entity;
            Assert.AreEqual((15, 150, 420, -300, 45, speed), (entity.Id, entity.X, entity.Y, entity.Z, entity.Angle, entity.Speed));
            Assert.AreEqual(speed > 0, entity.Jumping);
            Assert.AreEqual(9876543210UL, entity.ServerTime);
            Assert.Throws<ProtocolException>(() => ProtocolWorld.TryDecode(new ProtocolFrame(0x31000076, request), out _));
            Protocol0104.Write32(response, 40, 0);
            Assert.Throws<ProtocolException>(() => ProtocolWorld.TryDecode(new ProtocolFrame(0x31000076, response), out _));
        }

        [Test]
        public void ProtocolPositionUsesCentimetresAndZUpWithoutBevyReflection()
        {
            var unity = WorldCoordinates.FromServer(125, 375, -250);
            Assert.AreEqual(new Vector3(1.25f, -2.5f, 3.75f), unity);
            Assert.AreEqual(new Vector3Int(125, 375, -250), WorldCoordinates.ToServer(unity));
            // Legacy casts truncate toward zero; rounding negative coordinates changes tile-boundary behavior.
            Assert.AreEqual(new Vector3Int(-125, 375, -250), WorldCoordinates.ToServer(new Vector3(-1.259f, -2.509f, 3.759f)));
        }

        [TestCase(-180, 0f)]
        [TestCase(-90, 90f)]
        [TestCase(0, 180f)]
        [TestCase(90, 270f)]
        [TestCase(179, 359f)]
        public void EntryHeadingAndOutgoingHeadingAreInverse(int protocol, float unity)
        {
            Assert.AreEqual(unity, WorldCoordinates.FromServerHeading(protocol));
            Assert.AreEqual(protocol, WorldCoordinates.ToServerHeading(unity));
        }

        [Test]
        public void HeadingWrapsAndTruncatesBeforeTheProtocolHalfTurn()
        {
            Assert.AreEqual(-90, WorldCoordinates.ToServerHeading(450.9f));
            Assert.AreEqual(90, WorldCoordinates.ToServerHeading(-89.1f));
            Assert.AreEqual(0, WorldCoordinates.FromServerHeading(180));
        }

        [TestCase(0, 0, 0)]
        [TestCase(0, 1, 1)]
        [TestCase(1, 1, 2)]
        [TestCase(1, 0, 3)]
        [TestCase(1, -1, 4)]
        [TestCase(0, -1, 5)]
        [TestCase(-1, -1, 6)]
        [TestCase(-1, 0, 7)]
        [TestCase(-1, 1, 8)]
        [TestCase(.05f, .97f, 1)]
        [TestCase(-.05f, .97f, 1)]
        [TestCase(.2f, .4f, 2)]
        [TestCase(-.9f, .07f, 7)]
        [TestCase(-.1f, -.6f, 5)]
        public void DirectionUsesLegacyCompassKeys(float side, float forward, byte expected)
            => Assert.AreEqual(expected, WorldCoordinates.Direction(side, forward));

        [Test]
        public void CoverageRequiresOverworldAndActualImportedTileInterior()
        {
            Assert.IsFalse(NetworkWorldController.HasCoverage(0, new Vector3(float.NaN, 0, 0)));
            Assert.IsFalse(NetworkWorldController.HasCoverage(0, new Vector3(0, 0, float.PositiveInfinity)));
            // map_00_09 has no direct neighbor to its east or north.
            var minimum = new Vector3(0, 9000, 4608);
            Assert.IsTrue(NetworkWorldController.HasCoverage(0, minimum), "Minimum edges included; elevation does not select the tile.");
            Assert.IsFalse(NetworkWorldController.HasCoverage(0, new Vector3(512, 0, 4700)), "Maximum X is excluded.");
            Assert.IsFalse(NetworkWorldController.HasCoverage(0, new Vector3(100, 0, 5120)), "Maximum Z is excluded.");
            Assert.IsFalse(NetworkWorldController.HasCoverage(0, minimum - Vector3.right * .01f), "Nearby is not covered.");
            Assert.IsFalse(NetworkWorldController.HasCoverage(0, minimum - Vector3.forward * .01f));
            Assert.IsFalse(NetworkWorldController.HasCoverage(0, new Vector3(2044.5577f, 0, 3709.442f)),
                "Visual overflow from map_04_07 does not establish playable map coverage.");
            Assert.IsFalse(NetworkWorldController.HasCoverage(1, minimum), "Overworld geometry cannot stand in for an instance.");
            Assert.IsFalse(NetworkWorldController.HasCoverage(int.MaxValue, Vector3.zero), "Unknown instances cannot use the default tile coordinates.");

            var boundary = new Vector3(1024, 0, 2200);
            Assert.IsTrue(NetworkWorldController.HasCoverage(75, boundary), "The shared edge belongs to map_02_04.");
            Assert.IsFalse(NetworkWorldController.HasCoverage(75, boundary - Vector3.right * .01f));
            Assert.IsTrue(NetworkWorldController.HasCoverage(0, boundary - Vector3.right * .01f));
        }
    }
}
