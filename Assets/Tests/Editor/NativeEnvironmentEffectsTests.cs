using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using FFOne.Editor;
using FFOne.Content;
using FFOne.World;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace FFOne.Tests
{
    public sealed class NativeEnvironmentEffectsTests
    {
        [Test]
        public void WarpSmokeEncirclesTheHorizontalSpiralAtSeventyPercentOpacity()
        {
            foreach (var name in new[] { "x_com_apm", "x_com_dpm" })
            {
                var shape = ParticlePrefab(name).shape;
                Assert.That(shape.shapeType, Is.EqualTo(ParticleSystemShapeType.Circle));
                var normal = Quaternion.Euler(shape.rotation) * Vector3.forward;
                Assert.That(Mathf.Abs(normal.y), Is.GreaterThan(.999f));
                Assert.That(shape.radius, Is.EqualTo(4));
            }
            var material = ParticlePrefab("x_com_bpm").GetComponent<ParticleSystemRenderer>().sharedMaterial;
            Assert.That(material.GetFloat("_SrcBlend"), Is.EqualTo((float)UnityEngine.Rendering.BlendMode.SrcAlpha));
            Assert.That(material.GetFloat("_DstBlend"), Is.EqualTo((float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha));
            Assert.That(2 * material.GetColor("_TintColor").a, Is.EqualTo(.7f).Within(.001f));
        }

        [TestCase(63)]
        [TestCase(368)]
        public void RunParticlesRetainEncodedNeutralTint(int id)
        {
            var root = new GameObject("Run effect");
            try
            {
                var spawned = NativeCombatEffect.Spawn(root.transform, id, 1, false, null, -1);
                var block = new MaterialPropertyBlock();
                spawned.GetComponentInChildren<ParticleSystemRenderer>().GetPropertyBlock(block);
                Assert.That(block.GetVector("_TintColor"), Is.EqualTo(Vector4.one * .5f));
            }
            finally { Object.DestroyImmediate(root); }
        }

        [TestCase(6, 10f / 3)]
        [TestCase(7, 5f)]
        [TestCase(4, 20f / 3)]
        [TestCase(5, 25f / 3)]
        public void GuideChangerProjectsTheFourPortraitsInSequence(int part, float peak)
        {
            const string folder = "Assets/Environment/StreetFurniture/Signs/BillboardSign/Prefabs/";
            var root = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(
                folder + $"BillboardSign_Part{part:00}.prefab"));
            try
            {
                var motion = root.GetComponentInChildren<WorldSceneAnimation>();
                var board = motion.GetComponent<WorldBillboard>();
                var renderer = root.GetComponentInChildren<MeshRenderer>();
                Assert.True(motion.PlayAutomatically && motion.Clip.Looped);
                Assert.False(motion.AnimateOnlyIfVisible, "All four portraits must share the same clock.");
                Assert.That(board.Mode, Is.Zero);
                Assert.AreSame(renderer.transform, board.Models.Single());
                Assert.AreSame(renderer.transform, motion.Visibility.Single());
                var normal = renderer.GetComponent<MeshFilter>().sharedMesh.normals[0];
                Assert.Less(Vector3.Dot(board.transform.forward, renderer.transform.TransformDirection(normal)), -.99f);

                // Sample the actual material without requiring a Game view repaint in edit mode.
                motion.Visibility = System.Array.Empty<Transform>();
                var player = new WorldAnimationPlayer(motion, null);
                var material = renderer.sharedMaterial;
                player.Update(peak);
                float brightness = material.GetVector("_Emission").z;
                Assert.That(brightness, Is.GreaterThan(1.25f));
                player.Update(motion.Clip.Duration * .5f);
                Assert.That(material.GetVector("_Emission").z, Is.LessThan(.05f));
                player.Update(motion.Clip.Duration * .5f);
                Assert.That(material.GetVector("_Emission").z, Is.EqualTo(brightness).Within(.001f));
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void PersistentHologramUsesEncodedTintBeforeParticleMultiplication()
        {
            // Exercise the non-graph fallback without changing the saved portrait.
            var published = Object.Instantiate(AssetDatabase.LoadAssetAtPath<NativeWorldParticleDefinition>(
                "Assets/VFX/Particles/dexter_hologram/dexter_hologram.asset"));
            published.Billboard = null;
            var atlas = published.WorldMaterial.mainTexture;
            Assert.That((atlas.width, atlas.height), Is.EqualTo((1024, 512)));
            var sheet = published.Prefab.textureSheetAnimation;
            Assert.True(sheet.enabled);
            Assert.That((sheet.numTilesX, sheet.numTilesY, sheet.cycleCount), Is.EqualTo((4, 2, 600)));
            var root = new GameObject("Hologram fixture");
            var effect = root.AddComponent<WorldSceneEffect>();
            try
            {
                effect.Particles = new[]
                {
                    new WorldSceneEffect.Particle
                    {
                        Definition = published,
                        Keys = new[] { new NativeEffectKey { Emit = true } }
                    }
                };
                LifecycleTest.Invoke(effect, "Awake");
                LifecycleTest.Invoke(effect, "OnEnable");
                Assert.True(effect.Ready);
                Assert.AreEqual(1, effect.ParticleEmitterBindings);
                var properties = new MaterialPropertyBlock();
                root.GetComponentInChildren<ParticleSystemRenderer>().GetPropertyBlock(properties);
                Assert.That(properties.GetVector("_TintColor"), Is.EqualTo(Vector4.one * .5f));
                Assert.That(properties.GetFloat("_FFLateGlow"), Is.EqualTo(1));
                Assert.That(properties.GetFloat("_FFSteppedPalette"), Is.EqualTo(1));
                Assert.True(published.Prefab.emission.enabled);
                Assert.False(root.GetComponentInChildren<ParticleSystem>().emission.enabled);
            }
            finally
            {
                LifecycleTest.Invoke(effect, "OnDisable");
                LifecycleTest.Invoke(effect, "OnDestroy");
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(published);
            }
        }

        [TestCase(true, .5f, 0f)]
        [TestCase(false, 0f, .5f)]
        public void TextureSheetsKeepTheirRowOrderAcrossCycles(bool hologram, float firstRow, float middleRow)
        {
            var prefab = hologram ? ParticlePrefab("dexter_hologram") :
                EffectPrefabs.Load(EffectPrefabs.Resource(490)).Emitters[0].System;
            var system = Object.Instantiate(prefab);
            var camera = new GameObject("Atlas camera").AddComponent<Camera>();
            camera.transform.position = Vector3.back * 10;
            var mesh = new Mesh();
            try
            {
                var renderer = system.GetComponent<ParticleSystemRenderer>();
                float RowAt(float seconds)
                {
                    system.Simulate(seconds, false, true, false);
                    renderer.BakeMesh(mesh, camera, ParticleSystemBakeMeshOptions.BakeRotationAndScale);
                    Assert.That(mesh.vertexCount, Is.EqualTo(4));
                    return mesh.uv.Min(uv => uv.y);
                }
                Assert.That(RowAt(.05f), Is.EqualTo(firstRow).Within(.0001f));
                Assert.That(RowAt(1.55f), Is.EqualTo(middleRow).Within(.0001f));
            }
            finally
            {
                Object.DestroyImmediate(system.gameObject);
                Object.DestroyImmediate(camera.gameObject);
                Object.DestroyImmediate(mesh);
            }
        }

        [Test]
        public void RotatingSignSamplesItsOwnClipAndRestoresTheAuthoredOrientation()
        {
            var root = new GameObject("Rotating sign");
            var effect = root.AddComponent<WorldSceneEffect>();
            var sign = new GameObject("Sign model").transform;
            var initial = Quaternion.Euler(25, 30, -12);
            sign.rotation = initial;
            var clip = new AnimationClip { legacy = true };
            clip.SetCurve("", typeof(Transform), "localEulerAnglesRaw.y", AnimationCurve.Constant(0, 4, 90));
            effect.SpinClip = clip;
            effect.SpinTargets = new[] { sign };
            try
            {
                LifecycleTest.Invoke(effect, "Awake");
                LifecycleTest.Invoke(effect, "OnEnable");
                LifecycleTest.Invoke(effect, "Update");
                LifecycleTest.Invoke(effect, "Update");
                Assert.That(Quaternion.Angle(Quaternion.AngleAxis(90, Vector3.up) * initial, sign.rotation),
                    Is.LessThan(.06f));
                LifecycleTest.Invoke(effect, "OnDisable");
                Assert.That(Quaternion.Angle(initial, sign.rotation), Is.LessThan(.06f));
            }
            finally
            {
                LifecycleTest.Invoke(effect, "OnDestroy");
                Object.DestroyImmediate(clip);
                Object.DestroyImmediate(sign.gameObject);
                Object.DestroyImmediate(root);
            }
        }

        [TestCase("leaf_down_e01")]
        [TestCase("leaf_down_e02")]
        public void WindParticlesFinishFallingDuringCalm(string name)
        {
            var root = new GameObject("Falling leaves");
            var wind = new WorldWind();
            var particles = new WorldEffectParticles();
            try
            {
                var camera = root.AddComponent<Camera>();
                var effect = root.AddComponent<WorldSceneEffect>();
                effect.Particles = new[]
                {
                    new WorldSceneEffect.Particle
                    {
                        Definition = AssetDatabase.LoadAssetAtPath<NativeWorldParticleDefinition>(
                            $"Assets/VFX/Particles/{name}/{name}.asset"),
                        Keys = new[] { new NativeEffectKey { Emit = true } }
                    }
                };
                particles.Bind(effect, root.transform, camera);
                var system = root.GetComponentInChildren<ParticleSystem>();
                int frame = 0;
                void Step(float delta)
                {
                    particles.Advance(delta, ++frame, camera, 2);
                    particles.Emit();
                }

                wind.Advance(0, .1f, 0, 3);
                Step(.1f);
                int count = particles.ParticleCount;
                Assert.Positive(count);
                var leaves = new ParticleSystem.Particle[count];
                system.GetParticles(leaves);
                float height = leaves[0].position.y;
                wind.Advance(.1f, .1f, 0, 0);
                for (int i = 0; i < 25; i++) Step(.1f);
                Assert.AreEqual(count, particles.ParticleCount);
                system.GetParticles(leaves);
                Assert.Less(leaves[0].position.y, height);
                for (int i = 0; i < 30; i++) Step(.1f);
                Assert.Zero(particles.ParticleCount);
                wind.Advance(6, .1f, 0, 2);
                Step(1);
                Assert.AreEqual(count, particles.ParticleCount);
            }
            finally
            {
                wind.Stop();
                particles.Stop();
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void WorldBudgetIsSharedAndRetainsBoundedExpiryCleanup()
        {
            var fixture = ScriptableObject.CreateInstance<NativeWorldParticleDefinition>();
            fixture.Id = "particle-budget-fixture";
            fixture.Prefab = Object.Instantiate(ParticlePrefab("campfire"));
            var main = fixture.Prefab.main;
            main.startLifetime = .1f;
            main.duration = 1;
            var emission = fixture.Prefab.emission;
            emission.SetBursts(new[] { new ParticleSystem.Burst(0, 1500) });
            var near = new GameObject("Near cell");
            var far = new GameObject("Far cell");
            far.transform.position = Vector3.right * 10;
            var camera = new GameObject("Budget camera").AddComponent<Camera>();
            camera.farClipPlane = 10000;
            var controller = typeof(WorldSceneEffect).GetField("particles", BindingFlags.Instance | BindingFlags.NonPublic);
            int retainedDefinitions = 0;
            WorldSceneEffect Initialize(GameObject root)
            {
                var effect = root.AddComponent<WorldSceneEffect>();
                effect.MaximumTimer = 1;
                effect.Particles = new[]
                {
                    new WorldSceneEffect.Particle
                    {
                        Definition = fixture,
                        Keys = new[] { new NativeEffectKey { Emit = true }, new NativeEffectKey { Time = .05f } }
                    }
                };
                LifecycleTest.Invoke(effect, "Awake");
                LifecycleTest.Invoke(effect, "OnEnable");
                Assert.True(effect.Ready);
                return effect;
            }
            try
            {
                var a = Initialize(near);
                var b = Initialize(far);
                Assert.AreEqual(1, a.Definitions.Concat(b.Definitions).Distinct().Count());
                var first = (WorldEffectParticles)controller.GetValue(a);
                var second = (WorldEffectParticles)controller.GetValue(b);
                int frame = 0;
                void Step(float dt)
                {
                    // The distant burst asks first. Proximity must still win admission.
                    second.Advance(dt, ++frame, camera, 2);
                    first.Advance(dt, frame, camera, 2);
                    LifecycleTest.Invoke(b, "LateUpdate");
                    LifecycleTest.Invoke(a, "LateUpdate");
                }
                Step(.02f);
                Assert.AreEqual(1500, a.ActiveParticles);
                Assert.AreEqual(548, b.ActiveParticles);
                Assert.AreEqual(2048, WorldEffectParticles.BudgetParticles);
                Step(.2f);
                Assert.AreEqual(0, a.ActiveParticles + b.ActiveParticles);
                Assert.AreEqual(2016, a.RetainedExpiredParticles + b.RetainedExpiredParticles);
                Step(.02f);
                Assert.AreEqual(1984, a.RetainedExpiredParticles + b.RetainedExpiredParticles);
                var system = a.GetComponentInChildren<ParticleSystem>();
                LifecycleTest.Invoke(a, "OnDisable");
                Assert.AreEqual(b.RetainedExpiredParticles, WorldEffectParticles.BudgetParticles);
                LifecycleTest.Invoke(a, "OnEnable");
                Assert.AreSame(system, a.GetComponentInChildren<ParticleSystem>());
                Step(.02f);
                Assert.AreEqual(1500, a.ActiveParticles);
            }
            finally
            {
                foreach (var root in new[] { near, far })
                {
                    if (root.TryGetComponent<WorldSceneEffect>(out var effect))
                    {
                        LifecycleTest.Invoke(effect, "OnDisable");
                        LifecycleTest.Invoke(effect, "OnDestroy");
                        retainedDefinitions += effect.Definitions.Count();
                    }
                    Object.DestroyImmediate(root);
                }
                Object.DestroyImmediate(fixture.Prefab.gameObject);
                Object.DestroyImmediate(camera.gameObject);
                Object.DestroyImmediate(fixture);
            }
            Assert.AreEqual(0, WorldEffectParticles.BudgetParticles);
            Assert.AreEqual(0, retainedDefinitions);
        }

        [TestCase(0,false)] [TestCase(4,false)] [TestCase(5,false)]
        [TestCase(0,true)] [TestCase(4,true)] [TestCase(5,true)]
        public void NativeParticlesPreserveIntegrationSizeRollAndLifetime(int mode, bool transformed)
        {
            var root = new GameObject("Particle fixture"); var camera = new GameObject("View").AddComponent<Camera>();
            camera.transform.position=new Vector3(5,2,7);
            if(transformed)
            {
                root.transform.position=new Vector3(100,-30,250);
                root.transform.rotation=Quaternion.Euler(23,71,-13);
                root.transform.localScale=new Vector3(-2,3,4);
            }
            var mesh = new Mesh();
            string name = mode switch { 4 => "x_com_bpm", 5 => "dexter_hologram", _ => "NanoHealProjectile" };
            var prefab = Object.Instantiate(ParticlePrefab(name));
            var dimensions = prefab.main;
            dimensions.startSize3D = true;
            dimensions.startSizeX = dimensions.startSizeY = dimensions.startSizeZ = 1;
            try
            {
                var force = new Vector3(.2f,-1,.3f); var velocity = new Vector3(2,3,4); var position = Vector3.one;
                var system = NativeParticleEmitter.Spawn(prefab, root.transform, 2);
                var main = system.main;
                main.startLifetime = 2;
                main.startRotationZ = prefab.main.startRotationZ.constant - 30 * Mathf.Deg2Rad;
                var rotation = system.rotationOverLifetime;
                rotation.enabled = false;
                var size = system.sizeOverLifetime;
                size.enabled = size.separateAxes = true;
                size.x = new ParticleSystem.MinMaxCurve(1, AnimationCurve.Linear(0, 2, 1, 4));
                size.y = new ParticleSystem.MinMaxCurve(1, AnimationCurve.Constant(0, 1, 3));
                var acceleration = system.forceOverLifetime;
                acceleration.enabled = true;
                acceleration.x = force.x;
                acceleration.y = force.y;
                acceleration.z = force.z;
                var emission = system.emission;
                emission.enabled = false;
                system.Simulate(0, false, true, false);
                system.Emit(new ParticleSystem.EmitParams { position = position, velocity = velocity }, 1);
                foreach (float dt in new[]{.02f,.04f,.01f,.03f})
                {
                    velocity += force*dt; position += velocity*dt;
                    Assert.AreEqual(0, WorldEffectParticles.Step(system, dt));
                }
                Assert.AreEqual(1, prefab.main.startSizeXMultiplier);
                Assert.AreEqual(1, prefab.main.startSizeYMultiplier);
                Assert.True(prefab.emission.enabled);
                if (mode == 5)
                {
                    var forward = position - camera.transform.position;
                    forward.y = 0;
                    camera.transform.rotation = Quaternion.LookRotation(forward);
                }
                var p = new ParticleSystem.Particle[1]; system.GetParticles(p);
                Assert.That(Vector3.Distance(position,p[0].position),Is.LessThan(.0001f),"Source uses semi-implicit Euler integration");
                Assert.That(p[0].remainingLifetime,Is.EqualTo(1.9f).Within(.00001f));
                Assert.That(p[0].GetCurrentSize3D(system).x,Is.EqualTo(4.2f).Within(.002f));
                Assert.That(p[0].GetCurrentSize3D(system).y,Is.EqualTo(6).Within(.002f));
                system.GetComponent<ParticleSystemRenderer>().BakeMesh(mesh, camera, ParticleSystemBakeMeshOptions.BakeRotationAndScale);
                Assert.AreEqual(4,mesh.vertexCount);
                var uv=new List<Vector4>();mesh.GetUVs(0,uv);
                Assert.That(uv[0].z,Is.EqualTo(.05f).Within(.00001f),"Source palette must receive normalized native age");
                var edge = (mesh.vertices[1]-mesh.vertices[0]).normalized;
                var right=Vector3.right;var up=Vector3.up;
                if(mode==4){right=Vector3.left;up=Vector3.back;}
                else if (mode == 5)
                {
                    var direction = camera.transform.position - position;
                    direction.y = 0;
                    right = -(Quaternion.LookRotation(direction) * Vector3.right);
                    // Unity stretches a vertical billboard after rotating it. Recover the
                    // rotation in the original square before checking the roll angle.
                    edge = (right * (Vector3.Dot(edge, right) / 4.2f) + up * (edge.y / 6)).normalized;
                }
                Assert.That(Vector3.Distance(edge,right*Mathf.Cos(Mathf.PI/6)+up*Mathf.Sin(Mathf.PI/6)),Is.LessThan(.001f));
                Assert.AreEqual(1, WorldEffectParticles.Step(system, 2)); Assert.AreEqual(0, system.particleCount);
            }
            finally { Object.DestroyImmediate(prefab.gameObject); Object.DestroyImmediate(root); Object.DestroyImmediate(camera.gameObject); Object.DestroyImmediate(mesh); }
        }

        [TestCase(0)] [TestCase(1)] [TestCase(2)] [TestCase(3)] [TestCase(4)] [TestCase(5)]
        [TestCase(6)] [TestCase(7)] [TestCase(8)] [TestCase(9)] [TestCase(10)]
        public void NativePlatformClipPreservesTravelPathSpinAndTurnaround(int mode)
        {
            var source=JObject.FromObject(new { moveType=mode, from=new[]{0,0,0}, to=new[]{512,128,256}, spinVelocity=.37f });
            var path=new[]{Vector3.zero,new Vector3(20,30,50),new Vector3(-10,40,30),Vector3.right*100};
            var clip=WorldMotionPublication.CompilePlatform(source,path);var root=new GameObject("Platform fixture");
            try
            {
                foreach(float phase in new[]{0,.193f,.731f,.99995f,1,1.381f,1.93f})
                {
                    if(mode>=8 && phase>=1)continue;
                    root.transform.localRotation=Quaternion.identity;clip.SampleAnimation(root,phase);
                    bool returning=mode<8 && phase>=1;float t=returning?2-phase:phase;
                    float eased=Mathf.Clamp01(t-Mathf.Sin(t*Mathf.PI*2)*.15f),angle=phase*Mathf.PI+Mathf.PI/2;
                    var delta=new Vector3(512,128,256);float radius=delta.magnitude*.5f;Vector3 point=Vector3.zero;
                    switch(mode)
                    {
                        case 0: case 6: case 7:point=delta*eased;break;
                        case 1:point=delta*.5f+new Vector3(0,Mathf.Sin(angle),Mathf.Cos(angle))*radius;break;
                        case 2:point=delta*.5f+new Vector3(-Mathf.Sin(angle),Mathf.Cos(angle),0)*radius;break;
                        case 3:point=delta*.5f+new Vector3(-Mathf.Sin(angle),0,Mathf.Cos(angle))*radius;break;
                        case 8: case 9: case 10:float p=t*(path.Length-1);int i=Mathf.Min((int)p,path.Length-2);point=Vector3.Lerp(path[i],path[i+1],p-i);break;
                    }
                    Assert.That(Vector3.Distance(point,root.transform.localPosition),Is.LessThan(.001f),"phase="+phase);
                    float degrees=(mode>=8?t*360:(returning?-1:1)*eased*180)*.37f;
                    var rotation=mode is 4 or 6 or 9?Quaternion.AngleAxis(degrees,Vector3.right):mode is 5 or 7 or 10?Quaternion.AngleAxis(degrees,Vector3.forward):Quaternion.identity;
                    Assert.That(Quaternion.Angle(root.transform.localRotation,rotation),Is.LessThan(.06f),"phase="+phase);
                }
            }
            finally {Object.DestroyImmediate(clip);Object.DestroyImmediate(root);}
        }

        [Test]
        public void PersistentNativeParticlesKeepSimulatingAndAcceptLaterBirths()
        {
            var root = new GameObject("Persistent particle fixture");
            try
            {
                var system = NativeParticleEmitter.Spawn(ParticlePrefab("dexter_hologram"), root.transform, 1);
                var emission = system.emission;
                emission.enabled = false;
                system.Simulate(0, false, true, false);
                system.Emit(new ParticleSystem.EmitParams { position = Vector3.zero, velocity = Vector3.right * 2 }, 1);
                WorldEffectParticles.Step(system, 10);
                system.Emit(new ParticleSystem.EmitParams { position = Vector3.zero, velocity = Vector3.right }, 1);
                WorldEffectParticles.Step(system, .25f);
                var particles=new ParticleSystem.Particle[2];Assert.AreEqual(2,system.GetParticles(particles));
                Assert.That(particles.Select(p=>p.remainingLifetime).OrderBy(v=>v),Is.EqualTo(new[]{589.75f,599.75f}).Within(.001f));
                Assert.That(particles.Select(p=>p.position.x).OrderBy(v=>v),Is.EqualTo(new[]{.25f,20.5f}).Within(.001f));
            }
            finally { Object.DestroyImmediate(root); }
        }

        static ParticleSystem ParticlePrefab(string name) =>
            AssetDatabase.LoadAssetAtPath<ParticleSystem>($"Assets/VFX/Particles/{name}/Prefabs/{name}.prefab");

        [Test]
        public void PublishedTrsCurvesMatchSourceHermiteAtKeysAndBetweenKeys()
        {
            var root = new GameObject("Native curve fixture"); int channels = 0;
            try
            {
                EnvironmentCellBinding.ReadAll(scene =>
                {
                    var data = NativeData.Load("map/tiles/" + scene.name + "/behaviour");
                    var motions = scene.GetComponentsInChildren<WorldSceneAnimation>(true)
                        .Select(component => component.Clip).Distinct().ToDictionary(clip => clip.SourceId);
                    foreach (var source in data.ToToken()["animationClips"] ?? new JArray())
                    {
                        string id = (string)source["id"];
                        Assert.True(motions.TryGetValue(id, out var motion), scene.name + " " + id);
                        var published = motion.Channels;
                        var sourceChannels = (source["channels"] ?? new JArray()).ToArray();
                        Assert.AreEqual(sourceChannels.Length, published.Length, scene.name);
                        for (int i = 0; i < sourceChannels.Length; i++)
                        {
                            var channel = sourceChannels[i];
                            var track = published[i];
                            var clip = track.Clip;
                            string property = (string)channel["property"]; var times = channel["times"].Select(t=>(float)t).ToArray();
                            string path = (string)channel["targetPath"];
                            Assert.AreEqual(string.IsNullOrEmpty(path) ? "." : path, motion.TargetPaths[track.Target], id);
                            Assert.AreEqual(property, track.Property, id);
                            Assert.AreEqual((int?)channel["preInfinity"] ?? 1, track.Pre, id);
                            Assert.AreEqual((int?)channel["postInfinity"] ?? 1, track.Post, id);
                            var samples = times.Concat(times.Zip(times.Skip(1),(a,b)=>(a+b)*.5f));
                            var scalar = Enumerable.Range(0,property=="rotation"?4:3).Select(a=>WorldAnimationClip.CompileScalar(channel,a)).ToArray();
                            foreach(float time in samples)
                            {
                                clip.SampleAnimation(root,time);
                                var expected = scalar.Select(s=>s.Evaluate(time,time,false)).ToArray();
                                if(property=="rotation") Assert.That(Quaternion.Angle(root.transform.localRotation,new Quaternion(expected[0],-expected[1],-expected[2],expected[3]).normalized),Is.LessThan(.08f));
                                else
                                {
                                    var v = new Vector3(expected[0]*(property=="translation"?-1:1),expected[1],expected[2]);
                                    var actual = property=="translation"?root.transform.localPosition:root.transform.localScale;
                                    Assert.That(Vector3.Distance(actual,v),Is.LessThan(Mathf.Max(1,v.magnitude)*.00002f),scene.name+" "+property+" "+time);
                                }
                            }
                            channels++;
                        }
                    }
                });
                Assert.Greater(channels,2000);
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void EveryAuthoredCellReferencesPersistentMotionClips()
        {
            int channels = 0, platforms = 0, signs = 0;
            EnvironmentCellBinding.ReadAll(scene =>
            {
                var animations = scene.GetComponentsInChildren<WorldSceneAnimation>(true);
                foreach (var animation in animations)
                {
                    var clip = animation.Clip;
                    string context = scene.name + " " + animation.name;
                    Assert.True(clip && AssetDatabase.Contains(clip), context);
                    if (animation.Rig || clip.Channels.Length > 0)
                    {
                        Assert.True(animation.Rig && AssetDatabase.Contains(animation.Rig), context);
                        Assert.AreEqual(clip.TargetPaths.Length, animation.Rig.Pivots.Length, context);
                        Assert.True(animation.Rig.Pivots.All(pivot => pivot), context);
                    }
                    foreach (var target in animation.Targets)
                    {
                        Assert.AreEqual(target.Path, clip.TargetPaths[target.Slot], context);
                        Assert.True(target.Models.All(model => model), context);
                    }
                    Assert.That(animation.Visibility, Is.Not.Empty, context);
                    Assert.True(animation.Visibility.All(model => model), context);
                }
                foreach (var clip in animations.Select(animation => animation.Clip).Distinct())
                {
                    Assert.That(clip.SourceId, Is.Not.Empty, scene.name);
                    foreach (var channel in clip.Channels)
                    {
                        Assert.True(channel.Clip && AssetDatabase.Contains(channel.Clip), scene.name + " " + clip.SourceId);
                        channels++;
                    }
                }
                foreach (var platform in scene.GetComponentsInChildren<MovingWorldPlatform>(true))
                {
                    Assert.True(platform.Clip && AssetDatabase.Contains(platform.Clip), scene.name + " " + platform.name);
                    platforms++;
                }
                foreach (var effect in scene.GetComponentsInChildren<WorldSceneEffect>(true))
                {
                    if (!effect.SpinClip && effect.SpinTargets.Length == 0) continue;
                    Assert.True(effect.SpinClip && AssetDatabase.Contains(effect.SpinClip), scene.name + " " + effect.name);
                    Assert.That(effect.SpinTargets, Is.Not.Empty, scene.name);
                    Assert.True(effect.SpinTargets.All(target => target), scene.name);
                    signs++;
                }
            });
            Assert.Greater(channels, 2000);
            Assert.Greater(platforms, 0);
            Assert.Greater(signs, 0);
        }
    }
}
