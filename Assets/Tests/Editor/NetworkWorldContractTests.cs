using ContentPaths = FFOne.Content.ContentPaths;
using FFOne.Content;
using FFOne.Editor;
using FFOne.Network;
using FFOne.World;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace FFOne.Tests
{
    public sealed class NetworkWorldContractTests
    {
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

        [Test]
        public void StandingSpeakerSettlesOnGeniusGroveTerrainWithoutChangingThePacket()
        {
            var host = new GameObject("Overworld");
            host.SetActive(false);
            var terrain = new GameObject("Genius Grove terrain");
            try
            {
                var world = host.AddComponent<NetworkWorldController>();
                var stream = host.AddComponent<WorldStreamer>();
                typeof(NetworkWorldController).GetProperty(nameof(world.Stream)).SetValue(world, stream);
                var npc = new GameObject("Mandark");
                npc.transform.SetParent(host.transform);
                var view = npc.AddComponent<NetworkEntityView>();
                view.Definition = WorldNpcCatalog.Load().Find(771);
                view.Entity = new WorldEntity { Kind = WorldEntityKind.Npc, NpcType = 771, Hp = 1, X = 596200, Y = 80900, Z = -5600 };
                view.Destination = npc.transform.position = WorldCoordinates.FromServer(596200, 80900, -5600);
                Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(
                    "Assets/Characters/NPCs/npc_mandark/Prefabs/npc_mandark.prefab"), npc.transform, false);
                view.BindNpcRig(world);
                Assert.That(view.FollowsFloor, Is.True);
                Assert.That(npc.transform.position.y, Is.EqualTo(-56f), "Before admission the packet owns the height.");

                terrain.transform.position = new Vector3(5632, -300, 512);
                terrain.AddComponent<MeshCollider>().sharedMesh = AssetDatabase.LoadAssetAtPath<Mesh>(
                    EnvironmentWorldWorkspace.Folder("map_11_01") + "/Terrain/Surface.asset");
                Physics.SyncTransforms();
                const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
                var tiles = (System.Collections.IDictionary)typeof(WorldStreamer).GetField("tiles", fields).GetValue(stream);
                var tileType = typeof(WorldStreamer).GetNestedType("Tile", BindingFlags.NonPublic);
                var tile = Activator.CreateInstance(tileType, true);
                tileType.GetField("Root", fields).SetValue(tile, terrain);
                tileType.GetField("Ready", fields).SetValue(tile, true);
                tiles.Add("map_11_01", tile);
                var position = npc.transform.position;
                position.y = view.FloorHeight(stream, position);
                npc.transform.position = position;
                Assert.That(position.y, Is.EqualTo(-56.70f).Within(.02f));
                Assert.That(view.HasPath, Is.False);
                Assert.That(view.Destination.y, Is.EqualTo(-56f));
                Assert.That(view.Entity.Z, Is.EqualTo(-5600));
                foreach (float offset in new[] { 1f, -3f })
                {
                    terrain.transform.position = new Vector3(5632, -300 + offset, 512);
                    Physics.SyncTransforms();
                    Assert.That(view.FloorHeight(stream, position), Is.EqualTo(-56f), "Do not move a speaker to another storey.");
                }
            }
            finally { Object.DestroyImmediate(terrain); Object.DestroyImmediate(host); }
        }

        [TestCase(771, "npc_mandark", 0, true)]
        [TestCase(771, "npc_mandark", 12, false)]
        [TestCase(730, "npc_computress", 0, false)]
        [TestCase(773, "npc_buttercup", 0, false)]
        [TestCase(1046, "npc_mandark", 0, false)]
        public void SpeakerGroundingRespectsRigMapAndWarpCategory(int type, string rig, int map, bool expected)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/Characters/NPCs/{rig}/Prefabs/{rig}.prefab");
            var definition = WorldNpcCatalog.Load().Find(type);
            var bones = prefab.GetComponentsInChildren<Transform>(true);
            Assert.That(NetworkEntityView.IsStandingSpeaker(definition, map, prefab.transform, bones), Is.EqualTo(expected));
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
        public void WeaponAimChoosesNearestVisibleEnemiesAndKeepsManualNanoAim()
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

                Assert.AreSame(close, world.Target(out var contact, out var direct, out var selection));
                Assert.IsNull(contact, "Do not send the camera ray's hit point on a different mob to the attack effect.");
                Assert.AreSame(far, direct);
                Assert.True(world.InWeaponReach(close, rifle), "The player capsule and the ground do not obstruct the weapon.");
                Assert.False(world.InWeaponReach(outside, rifle));
                var sword = new WorldWeaponDefinition { EquipType = 1, Range = 2, Angle = 90 };
                bool Reticle(WorldWeaponDefinition weapon) => UI.GameplayUiController.InWeaponReticleRange(
                    player.transform.position, camera.transform.forward, far, weapon);
                Assert.False(Reticle(sword), "The distant camera target is still available for Nano skills, but not the sword.");
                Assert.True(Reticle(rifle));
                far.transform.localPosition = Vector3.forward * 3;
                Assert.True(Reticle(sword), "The target extent is included at the server's exact reach boundary.");
                far.transform.localPosition = Vector3.forward * 3.01f;
                Assert.False(Reticle(sword));
                far.transform.localPosition = Vector3.forward * 12;
                Physics.SyncTransforms();
                CollectionAssert.AreEqual(new[] { 1, 2, 3 }, selection.Ids());
                Assert.AreSame(left, selection.Secondary);
                Assert.AreSame(right, selection.Tertiary);
                hand.SetValue(world, 564);
                Assert.AreSame(close, world.Target(out _, out _, out selection));
                CollectionAssert.AreEqual(new[] { 1, 2, 3 }, selection.Ids(), "The scattergun keeps the nearest three in the cone.");
                hand.SetValue(world, 621);
                Assert.AreSame(close, world.Target(out _, out _, out selection));
                CollectionAssert.AreEqual(new[] { 1 }, selection.Ids(), "Switching to a pistol clears the extra locks.");
                var skill = new WorldSkillDefinition { TargetType = 1, TargetingType = 1, Range = 15 };
                Assert.AreSame(far, UI.FrontendController.NanoEnemy(skill, direct, close, player.transform.position));
                skill.Range = 6;
                Assert.AreSame(close, UI.FrontendController.NanoEnemy(skill, direct, close, player.transform.position));
                hand.SetValue(world, 365);
                Assert.AreSame(far, world.Target(out _, out _, out selection), "Projectile aim stays on the camera ray.");
                CollectionAssert.IsEmpty(selection.Ids());
                hand.SetValue(world, 43);
                Assert.AreSame(far, world.Target(out _, out _, out selection), "The distant ray still supports Nano aim.");
                CollectionAssert.IsEmpty(selection.Ids(), "A sword does not mark distant targets.");
                left.transform.localPosition = new Vector3(-2, 0, 2);
                right.transform.localPosition = new Vector3(2, 0, 2);
                close.transform.localPosition = Vector3.forward * 2;
                Physics.SyncTransforms();
                Assert.AreSame(close, world.Target(out _, out _, out selection));
                CollectionAssert.AreEqual(new[] { 1, 2, 3 }, selection.Ids(), "The sword covers both flanks and breaks distance ties by ID.");
                hand.SetValue(world, 420);
                right.transform.localPosition = new Vector3(2, 0, 9);
                close.Entity.Hidden = true;
                left.Entity.Hp = 0;
                far.gameObject.SetActive(false);
                Physics.SyncTransforms();
                Assert.AreSame(right, world.Target(out contact, out _, out selection));
                CollectionAssert.AreEqual(new[] { 3 }, selection.Ids(), "Hidden, dead, inactive and out-of-cone mobs drop out immediately.");
                Assert.IsNull(contact);

                right.transform.localPosition = new Vector3(0, 0, -2);
                Physics.SyncTransforms();
                Assert.IsNull(world.Target(), "A mob between the camera and the player is behind the weapon.");
                Assert.False(world.InWeaponReach(right, rifle));
                right.transform.localPosition = new Vector3(0, 0, 4);
                Child("Low wall", new Vector3(0, .6f, 2)).AddComponent<BoxCollider>().size = new Vector3(6, 1.2f, .2f);
                Physics.SyncTransforms();
                Assert.IsNull(world.Target(out _, out _, out selection), "The camera can see over this wall but the weapon cannot.");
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

        [Test]
        public void PublishedKndZiplineUsesItsNativeVolumeAndLeavesTheActiveCell()
        {
            string path = EnvironmentWorldWorkspace.DefinitionPath("map_12_15");
            var asset = AssetDatabase.LoadAssetAtPath<WorldCellDefinition>(path);
            Assert.IsNotNull(asset);
            Assert.IsNotNull(asset.Effects);
            var data = JObject.Parse(asset.Effects.Behaviour);
            var trigger = data["triggers"].First(t => (string)t["kind"] == "zipline" && (bool)t["enabled"]);
            var volume = data["triggerVolumes"].First(v => (string)v["node"] == (string)trigger["node"] && (bool)v["isTrigger"]);
            var root = new GameObject("KND zipline contract");
            var camera = root.AddComponent<Camera>();
            var fixture = new JObject { ["triggers"] = new JArray(trigger), ["triggerVolumes"] = new JArray(volume) };
            try
            {
                var owner = WorldBehaviour.Attach(root, fixture.ToString(), new(), new(), camera);
                var matrix = WorldBehaviour.NativeMatrix(trigger["worldMatrix"]);
                var center = matrix.MultiplyPoint3x4(WorldBehaviour.Vector(volume["center"]));
                var route = WorldZipline.Find(camera, center);
                Assert.IsNotNull(route, "The original volume admits a player at its local center.");
                Assert.AreSame(owner, route.Owner);
                Assert.That(Vector3.Distance(route.Start, route.End), Is.GreaterThan(.01f));
                Assert.That(route.Speed, Is.EqualTo((float)trigger["velocity"]));
                Assert.IsNull(WorldZipline.Find(camera, center + Vector3.up * 100));
                root.SetActive(false);
                Assert.IsNull(WorldZipline.Find(camera, center), "An unloading cell must never admit a ride.");
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void JumpPadRequiresEntryAndContactWithItsOwnSurfaceWithinThreeSeconds()
        {
            var asset = AssetDatabase.LoadAssetAtPath<WorldCellDefinition>(
                EnvironmentWorldWorkspace.DefinitionPath("map_11_01"));
            var data = JObject.Parse(asset.Effects.Behaviour);
            var trigger = data["triggers"].Single(t => (int?)t["objectId"] == 27000012);
            var volume = data["triggerVolumes"].First(v => (string)v["node"] == (string)trigger["node"] && (bool)v["isTrigger"]);
            var fixture = new JObject { ["triggers"] = new JArray(trigger), ["triggerVolumes"] = new JArray(volume) };
            var root = new GameObject("Jump pad test");
            var player = new GameObject("Jump pad probe");
            var camera = player.AddComponent<Camera>();
            try
            {
                var surface = root.AddComponent<BoxCollider>();
                var owner = WorldBehaviour.Attach(root, fixture.ToString(), new(),
                    new() { [(string)trigger["node"]] = new() { root.transform } }, camera);
                var motor = player.AddComponent<CharacterController>();
                var pad = owner.JumpPads.Single();
                var center = new Vector3(5970, -55.57f, 861.98f);
                Assert.That(pad.DistanceSquared(center, .5f, .3f), Is.LessThan(.01f));
                Assert.IsTrue(float.IsPositiveInfinity(pad.DistanceSquared(center + 4 * Vector3.right, .5f, .3f)));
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
                owner.enabled = false;
                Assert.AreEqual(0, contact.Consume(surface));
            }
            finally
            {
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
                velocity = NativePlayerMotor.AdvanceJump(velocity, held, age, delta, !WorldJumpPad.KeepImpulse(age, held));
                rise += velocity * delta;
            }
            Assert.That(rise, Is.EqualTo(height).Within(.5f));
        }

        [TestCase(762, 7822.79f, -15.65f, 4893.49f)]
        [TestCase(827, 7777.12f, 2.69f, 5017.47f)]
        public void LairZiplinesReachTheirPublishedLandings(int id, float x, float y, float z)
        {
            var asset = AssetDatabase.LoadAssetAtPath<WorldCellDefinition>(
                EnvironmentWorldWorkspace.DefinitionPath("map_15_09"));
            var data = JObject.Parse(asset.Effects.Behaviour);
            var trigger = data["triggers"].Single(t => (int?)t["cneId"] == id && (string)t["kind"] == "zipline");
            var volume = data["triggerVolumes"].First(v => (string)v["node"] == (string)trigger["node"] && (bool)v["isTrigger"]);
            var root = new GameObject("Lair route");
            try
            {
                var owner = root.AddComponent<WorldBehaviour>();
                var route = new WorldZipline(owner, null, trigger, volume);
                Assert.That(Vector3.Distance(route.End, new Vector3(x, y, z)), Is.LessThan(.02f));
            }
            finally { Object.DestroyImmediate(root); }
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
        public void LauncherUsesThePlayerCapsuleAndAimsFromTheModelPivot()
        {
            var cell = AssetDatabase.LoadAssetAtPath<WorldCellDefinition>(
                EnvironmentWorldWorkspace.DefinitionPath("map_02_12"));
            var source = JObject.Parse(cell.Effects.Behaviour);
            var trigger = source["triggers"].Single(t => (int?)t["objectId"] == 194000126);
            var sign = source["effectEmitters"].Single(e => (string)e["node"] == (string)trigger["node"]);
            var fixture = new JObject { ["triggers"] = new JArray(trigger), ["effectEmitters"] = new JArray(sign) };
            var root = new GameObject("Launcher test");
            var player = new GameObject("Launcher probe");
            try
            {
                var view = player.AddComponent<Camera>();
                var model = new GameObject("Barrel").AddComponent<MeshRenderer>();
                model.transform.SetParent(root.transform, false);
                var owner = WorldBehaviour.Attach(root, fixture.ToString(), new(),
                    new() { [(string)trigger["node"]] = new() { model.transform } }, view, effects: cell.Effects);
                var origin = new Vector3(1305.14465f, -62.25094f, 6340.82373f);
                player.transform.position = origin;
                var motor = player.AddComponent<CharacterController>();
                NativePlayerMotor.Configure(motor);
                var cannon = WorldLauncher.Find(view, motor);
                Assert.IsNotNull(cannon);
                Assert.AreEqual(1, owner.ElementEffectBindings, string.Join(", ", owner.Errors));
                Assert.That(cannon.Models, Does.Contain(model));
                Assert.That(cannon.Models.Length, Is.GreaterThan(1), "The ES461 marker must hide with the barrel.");
                CollectionAssert.AreEquivalent(root.GetComponentsInChildren<Renderer>(true), cannon.Models);
                Assert.That(Vector3.Distance(cannon.Center, new Vector3(1305.1663f, -58.27944f, 6340.3869f)), Is.LessThan(.002f));
                Assert.That(Vector3.Distance(cannon.CameraPosition, origin + 1.4f * Vector3.up), Is.LessThan(.002f));
                Assert.Greater(Vector3.Distance(origin, cannon.Center), cannon.Radius);
                Assert.That(Vector2.Distance(cannon.Aim(Vector2.zero, 1, 1, .0334f), new Vector2(-1.6f, 1.6f)), Is.LessThan(.0001f));
                Assert.AreEqual(new Vector2(-45, 50), cannon.Aim(Vector2.zero, 1, 1, 3));
                Assert.AreEqual(new Vector2(0, -50), cannon.Aim(Vector2.zero, -1, -1, 3));
                owner.enabled = false;
                Assert.IsNull(WorldLauncher.Find(view, motor));
                owner.enabled = true;
                player.transform.position = origin + 4 * Vector3.right;
                Assert.IsNull(WorldLauncher.Find(view, motor));
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(player);
            }
        }

        [TestCase(-1f)]
        [TestCase(0f)]
        [TestCase(1f)]
        public void LauncherSteeringChangesOnlyTheLateralComponent(float side)
        {
            var velocity = new Vector3(20, -7, 0);
            var result = NetworkWorldController.SteerLauncher(velocity, 90, side);
            Assert.AreEqual(velocity.x, result.x, .0001f);
            Assert.AreEqual(velocity.y, result.y);
            Assert.AreEqual(-NativePlayerMotor.RunSpeed * side, result.z, .0001f);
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
        public void DirectionUsesLegacyCompassKeys(float side, float forward, byte expected)
            => Assert.AreEqual(expected, WorldCoordinates.Direction(side, forward));

        [Test]
        public void CoverageRequiresOverworldAndActualImportedTileInterior()
        {
            var catalog = ScriptableObject.CreateInstance<WorldCatalog>();
            try
            {
                Assert.IsFalse(NetworkWorldController.HasCoverage(null, 0, Vector3.zero));
                Assert.IsFalse(NetworkWorldController.HasCoverage(catalog, 0, Vector3.zero));
                catalog.Tiles = new[]
                {
                    new WorldTileReference { Id = "a", Minimum = new Vector3(-100, -10, -200), Maximum = new Vector3(0, 10, -100),
                        OverflowCenters = new[] { new Vector2(500, 500) } },
                    new WorldTileReference { Id = "b", Minimum = new Vector3(0, -10, -200), Maximum = new Vector3(100, 10, -100) }
                };
                Assert.IsTrue(NetworkWorldController.HasCoverage(catalog, 0, new Vector3(-100, 9000, -200)), "Minimum edges included; elevation does not select the tile.");
                Assert.IsTrue(NetworkWorldController.HasCoverage(catalog, 0, new Vector3(0, 0, -150)), "Shared boundary belongs to the next tile.");
                Assert.IsFalse(NetworkWorldController.HasCoverage(catalog, 0, new Vector3(100, 0, -150)), "Maximum X is excluded.");
                Assert.IsFalse(NetworkWorldController.HasCoverage(catalog, 0, new Vector3(-50, 0, -100)), "Maximum Z is excluded.");
                Assert.IsFalse(NetworkWorldController.HasCoverage(catalog, 0, new Vector3(-100.01f, 0, -150)), "Nearby is not covered.");
                Assert.IsFalse(NetworkWorldController.HasCoverage(catalog, 0, new Vector3(500, 0, 500)), "Distant visual overflow does not establish playable map coverage.");
                Assert.IsFalse(NetworkWorldController.HasCoverage(catalog, 1, new Vector3(-50, 0, -150)), "Overworld geometry cannot stand in for an instance.");
            }
            finally { Object.DestroyImmediate(catalog); }
        }
    }
}
