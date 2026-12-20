using ContentPaths = FFOne.Content.ContentPaths;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FFOne.Content;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace FFOne.Editor
{
    public static class PlayerAnimatorSetup
    {
        public const string Directory = "Assets/Resources/characters/player/shared/animation";
        // Retrobution CharacterSelection.resourceFile: male 34404 and female
        // 34533 end events, dispatched through cnAvatarAnimation.EndAnimation.
        const float StandupEndSeconds = 2.0833335f;
        const float TutorialReturnBlend = .3f;

        const string Root = "Assets/FFOne/Content/Characters/Humanoids/Animation/";
        internal const string GraphPath = Root + "Player.controller";

        [MenuItem("FFOne/Animation/Rebuild Player Controllers")]
        public static void Rebuild()
        {
            var catalog = JObject.Parse(ContentAssets.Load<TextAsset>("characters/player/shared/player_rig_contract").text);
            var rigs = catalog["genders"].ToArray();
            var models = rigs.Select(r => AssetDatabase.LoadAssetAtPath<GameObject>(
                ContentPaths.Resolve("Assets/Resources/" + (string)r["skeletonGlb"]))).ToArray();
            var rows = Rows(rigs[0], models[0].GetComponent<Animation>());
            string[] names = rows.Select(row => (string)row["name"]).ToArray();
            var clips = models.Select(model => AssetDatabase.LoadAllAssetsAtPath(AssetDatabase.GetAssetPath(model))
                .OfType<AnimationClip>().Where(c => !c.legacy).ToDictionary(NativePlayerAnimator.MotionName)).ToArray();
            for (int i = 0; i < rigs.Length; i++)
            {
                var motions = Rows(rigs[i], models[i].GetComponent<Animation>());
                if (!motions.Select(row => (string)row["name"]).SequenceEqual(names))
                    throw new InvalidDataException("Player motion index differs between rigs.");
                foreach (var row in rows)
                {
                    string name = (string)row["name"];
                    if (!clips[i].TryGetValue(name, out var clip) || clip.isLooping != ((string)row["playback"] == "loop"))
                        throw new InvalidDataException("Missing player GLB motion or playback mismatch: " + name);
                    if ((NativeVehicleAnimation.EndSeconds(name) > 0 || name == "standup") &&
                        Mathf.Abs(clip.length - clips[0][name].length) > .00001f)
                        throw new InvalidDataException("Player exit time differs between rigs: " + name);
                }
            }
            var controller = Build(rows, models, clips[0]);
            for (int i = 0; i < rigs.Length; i++)
            {
                string gender = (string)rigs[i]["gender"];
                string path = Root + gender + ".overrideController";
                var overrides = AssetDatabase.LoadAssetAtPath<AnimatorOverrideController>(path);
                if (!overrides)
                {
                    overrides = new AnimatorOverrideController(controller);
                    AssetDatabase.CreateAsset(overrides, path);
                }
                overrides.runtimeAnimatorController = controller;
                overrides.ApplyOverrides(controller.animationClips.Select(slot =>
                    new KeyValuePair<AnimationClip, AnimationClip>(slot, clips[i][slot.name])).ToList());
                EditorUtility.SetDirty(overrides);
                var profile = AssetDatabase.LoadAssetAtPath<NativePlayerAnimationProfile>(Root + "Profiles/" + gender + "-profile.asset");
                profile.Controller = overrides;
                profile.ClipNames = names;
                EditorUtility.SetDirty(profile);
                AssetDatabase.SaveAssetIfDirty(overrides);
                AssetDatabase.SaveAssetIfDirty(profile);
            }
        }

        static IEnumerable<string> HnpcClips(Animation source) => FFOne.World.WorldNpcCatalog.Load().Definitions
            .Where(npc => npc.IdleClips != null).SelectMany(npc => npc.IdleClips)
            .Distinct(StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal)
            .Where(name => name.Length > 0 && source.GetClip(name));

        static readonly string[] DodgeClips = { "stickdash", "rifledash", "rifletumbling", "rocketsomersault", "rifledodgeupper", "stickdodgeupper" };

        static IEnumerable<(string name, bool loop)> SupplementalMotions(Animation source)
        {
            if (source.GetClip("stand4")) yield return ("stand4", true);
            foreach (string name in HnpcClips(source).Where(name => name != "stand4")) yield return (name, true);
            foreach (string name in DodgeClips)
            {
                if (!source.GetClip(name)) throw new InvalidDataException("Missing accepted dodge clip: " + name);
                yield return (name, false);
            }
        }

        public static void PublishHnpcIdleMotions() => Rebuild();

        public static void PublishTutorialMotionTransitions() => Rebuild();

        static bool IsTutorialRest(string name) => name is "staying" or "standup";
        static float TutorialExitTime(string name, AnimationClip clip)
        {
            if (!clip || clip.length < (name == "standup" ? StandupEndSeconds : Mathf.Epsilon))
                throw new InvalidDataException("Accepted tutorial motion has no valid end sample: " + name);
            // The accepted FFOneClient rig holds staying to clip completion when
            // the script has not yet issued standup.
            return name == "standup" ? StandupEndSeconds / clip.length : 1;
        }

        static JToken[] Rows(JToken rig, Animation source)
        {
            string gender = (string)rig["gender"];
            var vehicle = NativeData.Object("characters/player/shared/vehicle_animations")["genders"].Single(g => (string)g["gender"] == gender);
            var locomotion = NativeData.Object("characters/player/shared/locomotion_animations")["genders"].Single(g => (string)g["gender"] == gender);
            var damage = NativeData.Object("characters/player/shared/damage_animations")["genders"].Single(g => (string)g["gender"] == gender);
            var rows = rig["clips"].Concat(vehicle["clips"]).Concat(locomotion["clips"]).Concat(damage["clips"])
                .OrderBy(c => (int)c["gltfAnimationIndex"]).ToArray();
            // The XDT stores each human NPC's three ambient choices in its mesh row.
            // Keep the existing motion indices and append only clips present on this rig.
            var currentNames = new HashSet<string>(rows.Select(row => (string)row["name"]), StringComparer.Ordinal);
            var ambientClips = SupplementalMotions(source).Where(clip => !currentNames.Contains(clip.name))
                .Select(clip => (JToken)new JObject { ["name"] = clip.name, ["playback"] = clip.loop ? "loop" : "once" });
            rows = rows.Concat(ambientClips).ToArray();
            return rows;
        }

        internal static void ImportMotions(UnityEditor.AssetImporters.AssetImportContext context,
            GameObject prefab, AnimationClip[] sources, string[] loop, string[] once, float standEnd, float angryEnd, HashSet<string> corrected)
        {
            var reference = BindPose(prefab);
            context.AddObjectToAsset("FFOne/Player/bind-pose", reference);
            var byName = sources.ToDictionary(c => c.name);
            foreach (string name in loop.Concat(once))
            {
                var clip = UnityEngine.Object.Instantiate(byName[name]);
                clip.name = name + NativePlayerAnimator.MotionSuffix;
                clip.hideFlags = HideFlags.None;
                clip.legacy = false;
                clip.frameRate = 30;
                bool repeat = loop.Contains(name);
                clip.wrapMode = repeat ? WrapMode.Loop : WrapMode.ClampForever;
                var settings = AnimationUtility.GetAnimationClipSettings(clip);
                settings.loopTime = repeat; settings.loopBlend = repeat;
                settings.keepOriginalOrientation = true;
                settings.keepOriginalPositionY = true; settings.keepOriginalPositionXZ = true;
                AnimationUtility.SetAnimationClipSettings(clip, settings);
                if (name is not ("height" or "height_Add" or "shape" or "shape_Add") && !NativePlayerAnimator.IsDirectionalPose(name) && !name.EndsWith("upper", StringComparison.Ordinal))
                    CompleteBasePose(clip, prefab);
                if (name.EndsWith("_Add", StringComparison.Ordinal) || NativePlayerAnimator.IsDirectionalPose(name)) BakeDeltaOntoBindPose(clip, prefab);
                if (name is "height" or "height_Add" or "shape" or "shape_Add" || NativePlayerAnimator.IsDirectionalPose(name))
                    SetReference(clip, reference);
                if (name == NativePlayerAnimator.DamageClip) SetReference(clip, clip);
                if (corrected == null || !corrected.Contains(name)) clip.EnsureQuaternionContinuity();
                if (name == "angry" && angryEnd > 0) NpcMotionRepair.HoldPoseThrough(clip, angryEnd);
                if (name == "stand4" && standEnd > 0)
                    AnimationUtility.SetAnimationEvents(clip, new[] { new AnimationEvent
                    {
                        functionName = "FFOneAnimationEnd", time = standEnd, messageOptions = SendMessageOptions.DontRequireReceiver
                    } });
                context.AddObjectToAsset("FFOne/Player/" + name, clip);
            }
        }

        static void SetReference(AnimationClip clip, AnimationClip reference)
        {
            var settings = AnimationUtility.GetAnimationClipSettings(clip);
            settings.hasAdditiveReferencePose = true;
            settings.additiveReferencePoseClip = reference;
            settings.additiveReferencePoseTime = 0;
            AnimationUtility.SetAnimationClipSettings(clip, settings);
        }

        static AnimatorController Build(JToken[] rows, GameObject[] models, Dictionary<string, AnimationClip> clips)
        {
            const string controllerPath = GraphPath;
            var slots = new Dictionary<string, AnimationClip>();
            var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(ContentPaths.Resolve(controllerPath));
            if (!controller) { controller = new AnimatorController(); AssetDatabase.CreateAsset(controller, ContentPaths.Resolve(controllerPath)); }
            controller.name = "Player"; controller.layers = Array.Empty<AnimatorControllerLayer>();
            controller.parameters = Array.Empty<AnimatorControllerParameter>();
            foreach (var old in AssetDatabase.LoadAllAssetsAtPath(ContentPaths.Resolve(controllerPath)).Where(o => o != controller)) UnityEngine.Object.DestroyImmediate(old, true);
            foreach (var row in rows)
            {
                string name = (string)row["name"];
                var slot = new AnimationClip { name = name, hideFlags = HideFlags.HideInHierarchy };
                // AnimatorStateInfo.loop is read from the slot on the base controller.
                var playback = AnimationUtility.GetAnimationClipSettings(slot);
                playback.loopTime = clips[name].isLooping;
                AnimationUtility.SetAnimationClipSettings(slot, playback);
                Persist(slot, controllerPath);
                slots.Add(name, slot);
            }
            controller.AddParameter("Motion", AnimatorControllerParameterType.Int);
            controller.AddParameter("PlayMotion", AnimatorControllerParameterType.Trigger);
            controller.AddParameter("UpperMotion", AnimatorControllerParameterType.Int);
            controller.AddParameter("PlayUpperMotion", AnimatorControllerParameterType.Trigger);
            controller.AddParameter("TakeDamage", AnimatorControllerParameterType.Trigger);
            controller.AddParameter("Height", AnimatorControllerParameterType.Float);
            controller.AddParameter("BodyShape", AnimatorControllerParameterType.Float);
            controller.AddParameter("LeftTurn", AnimatorControllerParameterType.Float);
            controller.AddParameter("RightTurn", AnimatorControllerParameterType.Float);
            controller.AddParameter("RifleTurn", AnimatorControllerParameterType.Bool);
            var layers = new List<AnimatorControllerLayer>();
            var baseMachine = Machine(NativePlayerAnimator.BaseLayer, controllerPath);
            var upperMachine = Machine(NativePlayerAnimator.UpperLayer, controllerPath);
            var baseStates = new Dictionary<string, AnimatorState>();
            var upperStates = new Dictionary<string, AnimatorState>();
            var empty = State(upperMachine, "Empty", null, 0, controllerPath);
            upperMachine.defaultState = empty;
            for (int i = 0; i < rows.Length; i++)
            {
                string name = (string)rows[i]["name"];
                if (name is "height" or "height_Add" or "shape" or "shape_Add" || NativePlayerAnimator.IsDirectionalPose(name)) continue;
                bool upper = name.EndsWith("upper", StringComparison.Ordinal);
                if (name == NativePlayerAnimator.DamageClip) continue;
                var machine = upper ? upperMachine : baseMachine;
                var state = State(machine, name, slots[name], i, controllerPath);
                (upper ? upperStates : baseStates).Add(name, state);
                var request = machine.AddAnyStateTransition(state);
                request.hasExitTime = false;
                request.duration = NativeVehicleAnimation.EndSeconds(name) > 0 ? NativeVehicleAnimation.EntryBlendSeconds : .15f;
                request.hasFixedDuration = true;
                request.canTransitionToSelf = true;
                request.interruptionSource = TransitionInterruptionSource.SourceThenDestination;
                request.orderedInterruption = false;
                request.AddCondition(AnimatorConditionMode.Equals, i, upper ? "UpperMotion" : "Motion");
                request.AddCondition(AnimatorConditionMode.If, 0, upper ? "PlayUpperMotion" : "PlayMotion");
                Persist(request, controllerPath);
            }
            baseMachine.defaultState = baseStates["stand1"];
            foreach (var row in rows)
            {
                string name = (string)row["name"];
                if (name is "height" or "height_Add" or "shape" or "shape_Add" || NativePlayerAnimator.IsDirectionalPose(name)) continue;
                if (name == NativePlayerAnimator.DamageClip) continue;
                float vehicleEnd = NativeVehicleAnimation.EndSeconds(name);
                // MakeUperLayer assigns Loop to vehicle run/back/jump/idle. Their
                // end callbacks do not authorize a transition that resets playback.
                if ((string)row["playback"] == "loop") continue;
                if (upperStates.TryGetValue(name, out var upper)) Return(upper, empty, controllerPath);
                else if (IsTutorialRest(name)) Return(baseStates[name], baseStates[Next(name)], controllerPath,
                    TutorialExitTime(name, clips[name]), TutorialReturnBlend);
                else Return(baseStates[name], baseStates[Next(name)], controllerPath, vehicleEnd > 0 ? vehicleEnd / clips[name].length : 1,
                    NativeVehicleAnimation.NextClip(name) != null ? NativeVehicleAnimation.ReturnBlendSeconds : .15f);
            }
            layers.Add(new AnimatorControllerLayer { name = NativePlayerAnimator.BaseLayer, stateMachine = baseMachine, defaultWeight = 1 });
            var mask = new AvatarMask { name = "Upper Body" };
            var paths = models.SelectMany(model => model.GetComponentsInChildren<Transform>(true)
                .Select(t => AnimationUtility.CalculateTransformPath(t, model.transform))).Distinct().ToArray();
            mask.transformCount = paths.Length;
            for (int i = 0; i < paths.Length; i++) { mask.SetTransformPath(i, paths[i]); mask.SetTransformActive(i, paths[i].Contains("/Bip01 Spine", StringComparison.Ordinal)); }
            Persist(mask, controllerPath);
            layers.Add(new AnimatorControllerLayer { name = NativePlayerAnimator.UpperLayer, stateMachine = upperMachine, defaultWeight = 1, avatarMask = mask });
            foreach (var turn in new[] { (NativePlayerAnimator.LeftTurnLayer, "turnleft", "LeftTurn"), (NativePlayerAnimator.RightTurnLayer, "turnright", "RightTurn") })
            {
                var machine = Machine(turn.Item1, controllerPath);
                foreach (string prefix in new[] { "", "rifle" })
                {
                    var state = State(machine, prefix + turn.Item2, slots[prefix + turn.Item2], 0, controllerPath);
                    state.timeParameter = turn.Item3; state.timeParameterActive = true; state.speed = 0;
                    if (prefix.Length == 0) machine.defaultState = state;
                    var transition = machine.AddAnyStateTransition(state);
                    transition.hasExitTime = false; transition.duration = 0; transition.canTransitionToSelf = false;
                    transition.AddCondition(prefix.Length == 0 ? AnimatorConditionMode.IfNot : AnimatorConditionMode.If, 0, "RifleTurn");
                    Persist(transition, controllerPath);
                }
                layers.Add(new AnimatorControllerLayer { name = turn.Item1, stateMachine = machine, defaultWeight = 1, blendingMode = AnimatorLayerBlendingMode.Additive });
            }
            foreach (var pose in new[] { "height_Add", "height", "shape_Add", "shape" })
            {
                var machine = Machine(pose, controllerPath);
                var state = State(machine, pose, slots[pose], 0, controllerPath);
                state.timeParameter = pose.StartsWith("height", StringComparison.Ordinal) ? "Height" : "BodyShape";
                state.timeParameterActive = true; state.speed = 0; machine.defaultState = state;
                layers.Add(new AnimatorControllerLayer { name = pose, stateMachine = machine, defaultWeight = 1, blendingMode = AnimatorLayerBlendingMode.Additive });
            }
            // The authored hit reaction is relative to its first frame, on top of the attack.
            var damageMachine = Machine(NativePlayerAnimator.DamageLayer, controllerPath);
            var neutral = State(damageMachine, "Empty", null, 0, controllerPath);
            damageMachine.defaultState = neutral;
            var wound = State(damageMachine, NativePlayerAnimator.DamageClip, slots[NativePlayerAnimator.DamageClip], 1, controllerPath);
            var hit = damageMachine.AddAnyStateTransition(wound);
            hit.hasExitTime = false;
            hit.duration = 0;
            hit.canTransitionToSelf = false;
            hit.AddCondition(AnimatorConditionMode.If, 0, "TakeDamage");
            Persist(hit, controllerPath);
            Return(wound, neutral, controllerPath, 1, .08f);
            layers.Add(new AnimatorControllerLayer
            {
                name = NativePlayerAnimator.DamageLayer, stateMachine = damageMachine, defaultWeight = 1,
                avatarMask = mask, blendingMode = AnimatorLayerBlendingMode.Additive
            });
            controller.layers = layers.ToArray();
            Arrange(controller);
            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssetIfDirty(controller);
            return controller;
        }

        // Keep the same movement in the same column on every equipment row.
        // This only changes the editor layout, never the wire or motion indices.
        internal static void Arrange(AnimatorController controller)
        {
            string[] prefixes = { "", "rifle", "stick", "pistol", "bomb", "rocket", "board_", "scooter_" };
            string[] moves = { "stand1", "ready", "run", "runback", "jumpstart", "jump", "jumpend", "jumplandrun", "attack1" };
            foreach (var layer in controller.layers)
            {
                var machine = layer.stateMachine;
                machine.entryPosition = new Vector3(10, 70);
                machine.anyStatePosition = new Vector3(10, 230);
                machine.exitPosition = new Vector3(10, 390);
                var children = machine.states;
                int next = 0;
                for (int i = 0; i < children.Length; i++)
                {
                    string name = children[i].state.name;
                    if (layer.name != NativePlayerAnimator.BaseLayer)
                    {
                        children[i].position = new Vector3(290 + i % 3 * 280, 70 + i / 3 * 105);
                        continue;
                    }
                    int row = Array.FindIndex(prefixes, prefix =>
                        name.StartsWith(prefix, StringComparison.Ordinal) && Array.IndexOf(moves, name[prefix.Length..]) >= 0);
                    if (row >= 0)
                    {
                        int column = Array.IndexOf(moves, name[prefixes[row].Length..]);
                        children[i].position = new Vector3(290 + column * 260, 70 + row * 100);
                    }
                    else
                    {
                        children[i].position = new Vector3(290 + next % 9 * 260, 980 + next / 9 * 100);
                        next++;
                    }
                }
                machine.states = children;
                EditorUtility.SetDirty(machine);
            }
        }

        static string Next(string name)
        {
            foreach (string weapon in new[] { "board_", "scooter_", "rifle", "stick", "pistol", "bomb", "rocket", "" })
            {
                if (name == weapon + "jumpstart") return weapon + "jump";
                if (name == weapon + "jumplandrun") return weapon + "run";
                if (weapon.Length > 0 && name.StartsWith(weapon, StringComparison.Ordinal)) return weapon + "stand1";
            }
            return name == "die" ? "death" : "stand1";
        }
        static AnimatorStateMachine Machine(string name, string path)
        {
            var machine = new AnimatorStateMachine { name = name }; Persist(machine, path); return machine;
        }
        static AnimatorState State(AnimatorStateMachine machine, string name, Motion clip, int index, string path)
        {
            var state = machine.AddState(name, new Vector3(250 + index % 8 * 230, 80 + index / 8 * 80));
            state.motion = clip; state.writeDefaultValues = false; Persist(state, path); return state;
        }
        static void Return(AnimatorState source, AnimatorState destination, string path, float exitTime = 1, float duration = .15f)
        {
            var transition = source.AddTransition(destination);
            transition.hasExitTime = true; transition.exitTime = exitTime;
            transition.hasFixedDuration = true; transition.duration = duration;
            transition.interruptionSource = TransitionInterruptionSource.SourceThenDestination;
            transition.orderedInterruption = false; Persist(transition, path);
        }
        static void Persist(UnityEngine.Object value, string path)
        {
            if (!AssetDatabase.Contains(value)) AssetDatabase.AddObjectToAsset(value, ContentPaths.Resolve(path));
        }
        static AnimationClip BindPose(GameObject root)
        {
            var clip = new AnimationClip { name = "bind-pose" };
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
            {
                string target = AnimationUtility.CalculateTransformPath(t, root.transform);
                for (int i = 0; i < 3; i++)
                {
                    clip.SetCurve(target, typeof(Transform), "localPosition." + "xyz"[i], AnimationCurve.Constant(0, 1, t.localPosition[i]));
                    clip.SetCurve(target, typeof(Transform), "localScale." + "xyz"[i], AnimationCurve.Constant(0, 1, t.localScale[i]));
                }
                for (int i = 0; i < 4; i++) clip.SetCurve(target, typeof(Transform), "localRotation." + "xyzw"[i], AnimationCurve.Constant(0, 1, t.localRotation[i]));
            }
            return clip;
        }
        static void CompleteBasePose(AnimationClip clip, GameObject root)
        {
            // Additive layers need a fresh base value on every frame. Source motions
            // often omit static scale/helper tracks; leaving them unwritten would
            // repeatedly add body deformation to the previous frame's result.
            var bindings = new HashSet<string>(AnimationUtility.GetCurveBindings(clip).Select(b => b.path + "/" + b.propertyName));
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
            {
                string path = AnimationUtility.CalculateTransformPath(t, root.transform);
                for (int axis = 0; axis < 3; axis++)
                {
                    Add("m_LocalPosition.", "localPosition.", "xyz"[axis], t.localPosition[axis]);
                    Add("m_LocalScale.", "localScale.", "xyz"[axis], t.localScale[axis]);
                }
                for (int axis = 0; axis < 4; axis++) Add("m_LocalRotation.", "localRotation.", "xyzw"[axis], t.localRotation[axis]);
                void Add(string serialized, string property, char component, float value)
                {
                    if (!bindings.Contains(path + "/" + serialized + component))
                        clip.SetCurve(path, typeof(Transform), property + component, AnimationCurve.Constant(0, clip.length, value));
                }
            }
        }
        internal static void BakeDeltaOntoBindPose(AnimationClip clip, GameObject root, bool parentSpaceRotation = false)
        {
            var bindings = AnimationUtility.GetCurveBindings(clip);
            foreach (var group in bindings.GroupBy(b => b.path))
            {
                var target = group.Key.Length == 0 ? root.transform : root.transform.Find(group.Key);
                if (!target) throw new InvalidDataException("Additive pose target missing: " + group.Key);
                foreach (var binding in group.Where(b => b.propertyName.StartsWith("m_LocalPosition.", StringComparison.Ordinal)
                    || b.propertyName.StartsWith("m_LocalScale.", StringComparison.Ordinal)))
                {
                    int axis = "xyz".IndexOf(binding.propertyName[^1]);
                    var curve = AnimationUtility.GetEditorCurve(clip, binding);
                    var keys = curve.keys;
                    // Native additive translation and scale tracks both encode zero deltas.
                    // Mecanim needs their absolute reference value before subtracting the bind pose.
                    float reference = binding.propertyName.StartsWith("m_LocalScale.", StringComparison.Ordinal) ? target.localScale[axis] : target.localPosition[axis];
                    for (int i = 0; i < keys.Length; i++) keys[i].value += reference;
                    curve.keys = keys; AnimationUtility.SetEditorCurve(clip, binding, curve);
                }
                var rotations = group.Where(b => b.propertyName.StartsWith("m_LocalRotation.", StringComparison.Ordinal)).OrderBy(b => "xyzw".IndexOf(b.propertyName[^1])).ToArray();
                if (rotations.Length == 0) continue;
                if (rotations.Length != 4) throw new InvalidDataException("Incomplete additive quaternion: " + group.Key);
                var curves = rotations.Select(b => AnimationUtility.GetEditorCurve(clip, b)).ToArray();
                var output = curves.Select(c => c.keys).ToArray();
                var basis = target.localRotation;
                Quaternion Compose(Quaternion delta) => parentSpaceRotation ? delta * basis : basis * delta;
                for (int k = 0; k < output[0].Length; k++)
                {
                    var value = Compose(new Quaternion(output[0][k].value, output[1][k].value, output[2][k].value, output[3][k].value));
                    var incoming = Compose(new Quaternion(output[0][k].inTangent, output[1][k].inTangent, output[2][k].inTangent, output[3][k].inTangent));
                    var outgoing = Compose(new Quaternion(output[0][k].outTangent, output[1][k].outTangent, output[2][k].outTangent, output[3][k].outTangent));
                    for (int axis = 0; axis < 4; axis++) { output[axis][k].value = value[axis]; output[axis][k].inTangent = incoming[axis]; output[axis][k].outTangent = outgoing[axis]; }
                }
                for (int axis = 0; axis < 4; axis++) { curves[axis].keys = output[axis]; AnimationUtility.SetEditorCurve(clip, rotations[axis], curves[axis]); }
            }
        }
    }
}
