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
        // Retrobution CharacterSelection.resourceFile: male 34404 and female
        // 34533 end events, dispatched through cnAvatarAnimation.EndAnimation.
        const float StandupEndSeconds = 2.0833335f;
        // Both player rigs mark the end of the takeoff before the last blend keys.
        const float JumpStartEndSeconds = .816666722f;
        // CharacterSelection sheath clips 34243 and 34449 share the same end event.
        const float SheathEndSeconds = .416666687f;
        const float TutorialReturnBlend = .3f;

        const string Root = "Assets/Characters/Player/Animation/";
        internal const string GraphPath = Root + "Player.controller";
        static readonly string[] ScooterTurns = { "scooter_turnleft", "scooter_turnright" };

        public static void Rebuild()
        {
            var catalog = NativeData.Load("characters/player/shared/player_rig_contract").ToToken();
            var rigs = catalog["genders"].ToArray();
            var paths = rigs.Select(r => ContentPaths.Resolve("Assets/Resources/" + (string)r["skeletonGlb"])).ToArray();
            var clips = paths.Select(LoadMotions).ToArray();
            var models = paths.Select(AssetDatabase.LoadAssetAtPath<GameObject>).ToArray();
            var rows = Rows(rigs[0], models[0].GetComponent<Animation>());
            string[] names = rows.Select(row => (string)row["name"]).ToArray();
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
                    if ((NativeVehicleAnimation.EndSeconds(name) > 0 || name == "standup" || name.EndsWith("jumpstart", StringComparison.Ordinal)) &&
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

        static Dictionary<string, AnimationClip> LoadMotions(string path)
        {
            Dictionary<string, AnimationClip> Read() => AssetDatabase.LoadAllAssetsAtPath(path)
                .OfType<AnimationClip>().Where(c => !c.legacy).ToDictionary(NativePlayerAnimator.MotionName);
            var clips = Read();
            if (ScooterTurns.All(clips.ContainsKey) && clips.ContainsKey(NativePlayerAnimator.WeaponChangeClip)) return clips;
            // Existing GLBs have the legacy curves, but their cached imports predate the additive poses.
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
            return Read();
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
            var launcher = NativeData.Object("characters/player/shared/launcher_animations")["genders"].Single(g => (string)g["gender"] == gender);
            var rows = rig["clips"].Concat(vehicle["clips"]).Concat(locomotion["clips"]).Concat(damage["clips"])
                .OrderBy(c => (int)c["gltfAnimationIndex"]).ToArray();
            // The XDT stores each human NPC's three ambient choices in its mesh row.
            // Keep the existing motion indices and append only clips present on this rig.
            var currentNames = new HashSet<string>(rows.Select(row => (string)row["name"]), StringComparer.Ordinal);
            var ambientClips = SupplementalMotions(source).Where(clip => !currentNames.Contains(clip.name))
                .Select(clip => (JToken)new JObject { ["name"] = clip.name, ["playback"] = clip.loop ? "loop" : "once" });
            var turns = ScooterTurns.Select(name => (JToken)new JObject { ["name"] = name, ["playback"] = "clamp" });
            var sheath = new JObject { ["name"] = NativePlayerAnimator.WeaponChangeClip, ["playback"] = "clamp" };
            return rows.Concat(ambientClips).Concat(launcher["clips"]).Concat(turns).Append(sheath).ToArray();
        }

        internal static void ImportMotions(UnityEditor.AssetImporters.AssetImportContext context,
            GameObject prefab, AnimationClip[] sources, string[] loop, string[] once, float standEnd, float angryEnd, HashSet<string> corrected)
        {
            var reference = BindPose(prefab);
            context.AddObjectToAsset("FFOne/Player/bind-pose", reference);
            var byName = sources.ToDictionary(c => c.name);
            foreach (string name in loop.Concat(once).Union(ScooterTurns))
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
                if (name is not ("height" or "height_Add" or "shape" or "shape_Add") && !NativePlayerAnimator.IsDirectionalPose(name) && !NativePlayerAnimator.IsUpperMotion(name))
                    CompleteBasePose(clip, prefab);
                if (name.EndsWith("_Add", StringComparison.Ordinal) || NativePlayerAnimator.IsDirectionalPose(name)) BakeDeltaOntoBindPose(clip, prefab);
                if (name is "height" or "height_Add" or "shape" or "shape_Add" || NativePlayerAnimator.IsDirectionalPose(name))
                    SetReference(clip, reference);
                if (name == NativePlayerAnimator.DamageClip) SetReference(clip, clip);
                if (corrected == null || !corrected.Contains(name)) clip.EnsureQuaternionContinuity();
                if (name == "angry" && angryEnd > 0) NativeGltfAnimationImport.HoldPoseThrough(clip, angryEnd);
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
            var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(controllerPath);
            if (!controller)
            {
                controller = new AnimatorController { name = "Player" };
                AssetDatabase.CreateAsset(controller, controllerPath);
            }
            // Both published overrides use the local IDs of these clips as their keys.
            var assets = AssetDatabase.LoadAllAssetsAtPath(controllerPath);
            var slots = assets.OfType<AnimationClip>().ToDictionary(clip => clip.name, StringComparer.Ordinal);
            controller.layers = Array.Empty<AnimatorControllerLayer>();
            controller.parameters = Array.Empty<AnimatorControllerParameter>();
            foreach (var old in assets)
                if (old && old != controller && old is not AnimationClip) UnityEngine.Object.DestroyImmediate(old, true);
            foreach (var row in rows)
            {
                string name = (string)row["name"];
                if (!slots.TryGetValue(name, out var slot))
                {
                    slot = new AnimationClip { name = name, hideFlags = HideFlags.HideInHierarchy };
                    slots.Add(name, slot);
                    Persist(slot, controllerPath);
                }
                // AnimatorStateInfo.loop is read from the slot on the base controller.
                var playback = AnimationUtility.GetAnimationClipSettings(slot);
                if (playback.loopTime == clips[name].isLooping) continue;
                playback.loopTime = clips[name].isLooping;
                AnimationUtility.SetAnimationClipSettings(slot, playback);
                EditorUtility.SetDirty(slot);
            }
            controller.AddParameter("Locomotion", AnimatorControllerParameterType.Bool);
            controller.AddParameter("Stance", AnimatorControllerParameterType.Int);
            controller.AddParameter("Moving", AnimatorControllerParameterType.Bool);
            controller.AddParameter("Forward", AnimatorControllerParameterType.Int);
            controller.AddParameter("Side", AnimatorControllerParameterType.Int);
            controller.AddParameter("Ready", AnimatorControllerParameterType.Bool);
            controller.AddParameter("Airborne", AnimatorControllerParameterType.Bool);
            controller.AddParameter("Motion", AnimatorControllerParameterType.Int);
            controller.AddParameter("PlayMotion", AnimatorControllerParameterType.Trigger);
            controller.AddParameter("RestartMotion", AnimatorControllerParameterType.Trigger);
            controller.AddParameter("UpperMotion", AnimatorControllerParameterType.Int);
            controller.AddParameter("PlayUpperMotion", AnimatorControllerParameterType.Trigger);
            controller.AddParameter("RestartUpperMotion", AnimatorControllerParameterType.Trigger);
            controller.AddParameter("TakeDamage", AnimatorControllerParameterType.Trigger);
            controller.AddParameter("ClearDamage", AnimatorControllerParameterType.Trigger);
            controller.AddParameter("Height", AnimatorControllerParameterType.Float);
            controller.AddParameter("BodyShape", AnimatorControllerParameterType.Float);
            controller.AddParameter("LeftTurn", AnimatorControllerParameterType.Float);
            controller.AddParameter("RightTurn", AnimatorControllerParameterType.Float);
            controller.AddParameter("WalkDirection", AnimatorControllerParameterType.Float);
            var layers = new List<AnimatorControllerLayer>();
            var baseMachine = Machine(NativePlayerAnimator.BaseLayer, controllerPath);
            var upperMachine = Machine(NativePlayerAnimator.UpperLayer, controllerPath);
            var baseStates = new Dictionary<string, AnimatorState>();
            var upperStates = new Dictionary<string, AnimatorState>();
            var empty = State(upperMachine, "Empty", null);
            upperMachine.defaultState = empty;
            var clear = Request(upperMachine.AddAnyStateTransition(empty), "Clear upper motion", true);
            clear.AddCondition(AnimatorConditionMode.If, 0, "RestartUpperMotion");
            clear.AddCondition(AnimatorConditionMode.Equals, -1, "UpperMotion");
            var groups = MovementGroups(baseMachine, slots, baseStates);
            var actions = new Dictionary<string, AnimatorStateMachine>();
            for (int i = 0; i < rows.Length; i++)
            {
                string name = (string)rows[i]["name"];
                if (name is "height" or "height_Add" or "shape" or "shape_Add" or NativePlayerAnimator.DamageClip ||
                    NativePlayerAnimator.IsDirectionalPose(name)) continue;
                if (NativePlayerAnimator.IsUpperMotion(name))
                {
                    var state = State(upperMachine, name, slots[name]);
                    upperStates.Add(name, state);
                    foreach (bool restart in new[] { false, true })
                    {
                        var request = Request(upperMachine.AddAnyStateTransition(state), name, restart);
                        request.AddCondition(AnimatorConditionMode.If, 0, restart ? "RestartUpperMotion" : "PlayUpperMotion");
                        request.AddCondition(AnimatorConditionMode.Equals, i, "UpperMotion");
                    }
                    continue;
                }
                if (!groups.TryGetValue(name, out var group))
                {
                    string category = Category(name);
                    if (!actions.TryGetValue(category, out group))
                    {
                        group = Group(baseMachine, category, 440, actions.Count);
                        actions.Add(category, group);
                    }
                    var state = State(group, name, slots[name]);
                    baseStates.Add(name, state);
                    groups.Add(name, group);
                }
            }
            foreach (var group in actions.Values)
            {
                group.defaultState = group.states[0].state;
                AnimatorGraphLayout.ArrangeActions(group);
            }
            ScriptedMotions(baseMachine, groups, baseStates, rows);
            baseMachine.defaultState = baseStates["stand1"];
            foreach (var row in rows)
            {
                string name = (string)row["name"];
                if (name is "height" or "height_Add" or "shape" or "shape_Add" || NativePlayerAnimator.IsDirectionalPose(name)) continue;
                if (name == NativePlayerAnimator.DamageClip) continue;
                float vehicleEnd = NativeVehicleAnimation.EndSeconds(name);
                float eventEnd = vehicleEnd == 0 && name.EndsWith("jumpstart", StringComparison.Ordinal)
                    ? JumpStartEndSeconds : vehicleEnd;
                // MakeUperLayer assigns Loop to vehicle run/back/jump/idle. Their
                // end callbacks do not authorize a transition that resets playback.
                if ((string)row["playback"] == "loop") continue;
                // Launcher flight ends on collision. Hold the final pose even on a long arc.
                if (name == "luncher") continue;
                if (upperStates.TryGetValue(name, out var upper))
                    Return(upper, empty, controllerPath, name == NativePlayerAnimator.WeaponChangeClip ? SheathEndSeconds / clips[name].length : 1);
                else if (IsTutorialRest(name)) Return(baseStates[name], baseStates[Next(name)], controllerPath,
                    TutorialExitTime(name, clips[name]), TutorialReturnBlend);
                else Return(baseStates[name], baseStates[Next(name)], controllerPath, eventEnd > 0 ? eventEnd / clips[name].length : 1,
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
            // Apply the gait before additive turning, body shape and damage.
            var legs = new AvatarMask { name = "Legs", transformCount = paths.Length };
            for (int i = 0; i < paths.Length; i++)
            {
                legs.SetTransformPath(i, paths[i]);
                legs.SetTransformActive(i, paths[i].Contains("/Bip01 L Thigh", StringComparison.Ordinal) ||
                    paths[i].Contains("/Bip01 R Thigh", StringComparison.Ordinal));
            }
            Persist(legs, controllerPath);
            var walk = Machine(NativePlayerAnimator.CombatWalkLayer, controllerPath);
            var step = State(walk, "walk", slots["walk"]);
            step.speedParameter = "WalkDirection";
            step.speedParameterActive = true;
            walk.defaultState = step;
            layers.Add(new AnimatorControllerLayer { name = NativePlayerAnimator.CombatWalkLayer, stateMachine = walk, defaultWeight = 0, avatarMask = legs });
            foreach (var turn in new[] { (NativePlayerAnimator.LeftTurnLayer, "turnleft", "LeftTurn"), (NativePlayerAnimator.RightTurnLayer, "turnright", "RightTurn") })
            {
                var machine = Machine(turn.Item1, controllerPath);
                foreach (string prefix in NativePlayerAnimator.TurnStances.Prepend(""))
                {
                    var state = State(machine, prefix + turn.Item2, slots[prefix + turn.Item2]);
                    state.timeParameter = turn.Item3; state.timeParameterActive = true; state.speed = 0;
                    if (prefix.Length == 0) machine.defaultState = state;
                    var transition = machine.AddAnyStateTransition(state);
                    transition.name = "Turn - " + state.name;
                    transition.hasExitTime = false; transition.duration = 0; transition.canTransitionToSelf = false;
                    if (prefix.Length == 0)
                    {
                        foreach (string other in NativePlayerAnimator.TurnStances)
                            transition.AddCondition(AnimatorConditionMode.NotEqual, Array.IndexOf(NativePlayerAnimator.Stances, other), "Stance");
                    }
                    else transition.AddCondition(AnimatorConditionMode.Equals, Array.IndexOf(NativePlayerAnimator.Stances, prefix), "Stance");
                    Persist(transition, controllerPath);
                }
                layers.Add(new AnimatorControllerLayer { name = turn.Item1, stateMachine = machine, defaultWeight = 1, blendingMode = AnimatorLayerBlendingMode.Additive });
            }
            foreach (var pose in new[] { "height_Add", "height", "shape_Add", "shape" })
            {
                var machine = Machine(pose, controllerPath);
                var state = State(machine, pose, slots[pose]);
                state.timeParameter = pose.StartsWith("height", StringComparison.Ordinal) ? "Height" : "BodyShape";
                state.timeParameterActive = true; state.speed = 0; machine.defaultState = state;
                layers.Add(new AnimatorControllerLayer { name = pose, stateMachine = machine, defaultWeight = 1, blendingMode = AnimatorLayerBlendingMode.Additive });
            }
            // The authored hit reaction is relative to its first frame, on top of the attack.
            var damageMachine = Machine(NativePlayerAnimator.DamageLayer, controllerPath);
            var neutral = State(damageMachine, "Empty", null);
            damageMachine.defaultState = neutral;
            var wound = State(damageMachine, NativePlayerAnimator.DamageClip, slots[NativePlayerAnimator.DamageClip]);
            var reset = Request(damageMachine.AddAnyStateTransition(neutral), "Clear damage", true);
            reset.AddCondition(AnimatorConditionMode.If, 0, "ClearDamage");
            var hit = Request(damageMachine.AddAnyStateTransition(wound), "Take damage", true);
            hit.canTransitionToSelf = false;
            hit.AddCondition(AnimatorConditionMode.If, 0, "TakeDamage");
            Return(wound, neutral, controllerPath, 1, .08f);
            layers.Add(new AnimatorControllerLayer
            {
                name = NativePlayerAnimator.DamageLayer, stateMachine = damageMachine, defaultWeight = 1,
                avatarMask = mask, blendingMode = AnimatorLayerBlendingMode.Additive
            });
            controller.layers = layers.ToArray();
            AnimatorGraphLayout.ArrangePlayerLayers(controller);
            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssetIfDirty(controller);
            return controller;
        }

        static AnimatorStateMachine Group(AnimatorStateMachine root, string name, int x, int row)
        {
            var group = root.AddStateMachine(name, new Vector3(x, row * 90));
            Persist(group, GraphPath);
            group.entryPosition = new Vector3(0, 150);
            group.anyStatePosition = new Vector3(0, -75);
            group.parentStateMachinePosition = new Vector3(1200, 150);
            group.exitPosition = new Vector3(1200, -75);
            return group;
        }

        static Dictionary<string, AnimatorStateMachine> MovementGroups(AnimatorStateMachine root,
            Dictionary<string, AnimationClip> slots, Dictionary<string, AnimatorState> states)
        {
            var groups = new Dictionary<string, AnimatorStateMachine>();
            var movement = Group(root, "Locomotion", 880, 4);
            movement.entryPosition = new Vector3(0, 0);
            movement.anyStatePosition = new Vector3(0, 360);
            movement.parentStateMachinePosition = new Vector3(880, 360);
            movement.exitPosition = new Vector3(880, 0);
            for (int stance = 0; stance <= NativePlayerAnimator.Swimming; stance++)
            {
                bool water = stance == NativePlayerAnimator.Swimming;
                string prefix = water ? "swim" : NativePlayerAnimator.Stances[stance];
                string title = water ? "Swimming" : prefix.Length == 0 ? "Unarmed" :
                    char.ToUpperInvariant(prefix[0]) + prefix[1..].TrimEnd('_');
                var group = Group(movement, title, 440, stance);
                var route = Request(root.AddAnyStateTransition(group), $"Move - {title} ({stance})");
                if (prefix is "scooter_" or "board_") route.duration = NativeVehicleAnimation.EntryBlendSeconds;
                route.AddCondition(AnimatorConditionMode.If, 0, "PlayMotion");
                route.AddCondition(AnimatorConditionMode.If, 0, "Locomotion");
                route.AddCondition(AnimatorConditionMode.Equals, stance, "Stance");

                AnimatorState Add(string suffix, int x, int y)
                {
                    string name = prefix + suffix;
                    var state = State(group, name, slots[name], x, y);
                    states.Add(name, state);
                    groups.Add(name, group);
                    return state;
                }

                AnimatorTransition Enter(AnimatorState state)
                {
                    var entry = group.AddEntryTransition(state);
                    entry.name = "Move - " + state.name;
                    entry.AddCondition(AnimatorConditionMode.If, 0, "Locomotion");
                    Persist(entry, GraphPath);
                    return entry;
                }

                if (water)
                {
                    group.defaultState = Add("idle", 410, 150);
                    Enter(Add("", 410, 0)).AddCondition(AnimatorConditionMode.Greater, 0, "Forward");
                    Enter(Add("back", 410, 300)).AddCondition(AnimatorConditionMode.Less, 0, "Forward");
                    Enter(Add("left", 410, 75)).AddCondition(AnimatorConditionMode.Less, 0, "Side");
                    Enter(Add("right", 410, 225)).AddCondition(AnimatorConditionMode.Greater, 0, "Side");
                    continue;
                }

                group.entryPosition = new Vector3(570, -210);
                var idle = Add("stand1", 245, 125);
                group.defaultState = idle;
                var ready = slots.ContainsKey(prefix + "ready") ? Add("ready", 245, -45) : null;
                var run = Add("run", 900, 125);
                var back = Add("runback", 900, -45);
                var launch = Add("jumpstart", 570, 310);
                var jump = Add("jump", 570, 595);
                var land = Add("jumpend", 245, 450);
                var roll = Add("jumplandrun", 900, 450);

                Enter(launch).AddCondition(AnimatorConditionMode.If, 0, "Airborne");
                Enter(back).AddCondition(AnimatorConditionMode.Less, 0, "Forward");
                Enter(run).AddCondition(AnimatorConditionMode.If, 0, "Moving");
                if (ready) Enter(ready).AddCondition(AnimatorConditionMode.If, 0, "Ready");

                foreach (var pose in new[] { idle, ready, run, back })
                {
                    if (!pose) continue;
                    pose.tag = NativePlayerAnimator.GroundTag(stance);
                    Move(pose, launch).AddCondition(AnimatorConditionMode.If, 0, "Airborne");
                    if (pose != back) Move(pose, back).AddCondition(AnimatorConditionMode.Less, 0, "Forward");
                    if (pose != run)
                    {
                        var start = Move(pose, run);
                        start.AddCondition(AnimatorConditionMode.If, 0, "Moving");
                        start.AddCondition(AnimatorConditionMode.Greater, -1, "Forward");
                    }
                    if (ready && pose != ready)
                    {
                        var aim = Move(pose, ready);
                        aim.AddCondition(AnimatorConditionMode.IfNot, 0, "Moving");
                        aim.AddCondition(AnimatorConditionMode.If, 0, "Ready");
                    }
                    if (pose != idle)
                    {
                        var stop = Move(pose, idle);
                        stop.AddCondition(AnimatorConditionMode.IfNot, 0, "Moving");
                        if (ready) stop.AddCondition(AnimatorConditionMode.IfNot, 0, "Ready");
                    }
                }
                foreach (var pose in new[] { launch, jump })
                {
                    foreach (var target in new[] { roll, land })
                    {
                        var touch = Move(pose, target);
                        touch.AddCondition(AnimatorConditionMode.IfNot, 0, "Airborne");
                        touch.AddCondition(target == roll ? AnimatorConditionMode.If : AnimatorConditionMode.IfNot, 0, "Moving");
                    }
                }
                if (NativeVehicleAnimation.EndSeconds(land.name) == 0)
                    Move(land, roll).AddCondition(AnimatorConditionMode.If, 0, "Moving");
            }
            movement.defaultState = states["stand1"];
            return groups;
        }

        static AnimatorStateTransition Move(AnimatorState source, AnimatorState target)
        {
            var move = Request(source.AddTransition(target), source.name + " to " + target.name);
            move.AddCondition(AnimatorConditionMode.If, 0, "Locomotion");
            return move;
        }

        static AnimatorStateTransition Request(AnimatorStateTransition transition, string name, bool immediate = false)
        {
            transition.name = immediate ? "Cut - " + name : name;
            transition.hasExitTime = false;
            transition.duration = immediate ? 0 : .15f;
            transition.hasFixedDuration = true;
            transition.canTransitionToSelf = true;
            transition.interruptionSource = TransitionInterruptionSource.Destination;
            transition.orderedInterruption = false;
            Persist(transition, GraphPath);
            return transition;
        }

        // Keep exact requests available for XDT poses, scripted actions and previews.
        // Adjacent motion IDs can share one entrance without reindexing the profiles.
        static void ScriptedMotions(AnimatorStateMachine root, Dictionary<string, AnimatorStateMachine> groups,
            Dictionary<string, AnimatorState> states, JToken[] rows)
        {
            for (int first = 0; first < rows.Length; first++)
            {
                if (!groups.TryGetValue((string)rows[first]["name"], out var group)) continue;
                int last = first;
                bool computer = IsComputerPose((string)rows[first]["name"]);
                while (last + 1 < rows.Length && groups.GetValueOrDefault((string)rows[last + 1]["name"]) == group &&
                    IsComputerPose((string)rows[last + 1]["name"]) == computer) last++;
                string range = first == last ? first.ToString() : $"{first}-{last}";
                foreach (bool restart in new[] { false, true })
                {
                    var route = Request(root.AddAnyStateTransition(group), $"Action - {group.name} ({range})", restart);
                    if (computer && !restart) route.duration = .1f; // cnAvatarAnimation.SetInvenMotion
                    route.AddCondition(AnimatorConditionMode.If, 0, restart ? "RestartMotion" : "PlayMotion");
                    route.AddCondition(AnimatorConditionMode.IfNot, 0, "Locomotion");
                    if (first == last) route.AddCondition(AnimatorConditionMode.Equals, first, "Motion");
                    else
                    {
                        route.AddCondition(AnimatorConditionMode.Greater, first - 1, "Motion");
                        route.AddCondition(AnimatorConditionMode.Less, last + 1, "Motion");
                    }
                }
                for (int id = first; id <= last; id++)
                {
                    var state = states[(string)rows[id]["name"]];
                    if (state == group.defaultState) continue;
                    var enter = group.AddEntryTransition(state);
                    enter.name = $"Action - {state.name} ({id})";
                    enter.AddCondition(AnimatorConditionMode.IfNot, 0, "Locomotion");
                    enter.AddCondition(AnimatorConditionMode.Equals, id, "Motion");
                    Persist(enter, GraphPath);
                }
                first = last;
            }
        }

        static bool IsComputerPose(string name) => name is "inven" or "board_inven" or "scooter_inven";

        static string Category(string name)
        {
            if (name.StartsWith("rope", StringComparison.Ordinal) || name is "slide" or "luncher" or "mount1" or "mount2") return "Traversal";
            if (name.StartsWith("ffr_dance", StringComparison.Ordinal)) return "Special Dances";
            if (name.StartsWith("dance", StringComparison.Ordinal)) return "Dances";
            if (name.EndsWith("attack1", StringComparison.Ordinal) ||
                name is "stickdash" or "rifledash" or "rifletumbling" or "rocketsomersault") return "Combat";
            if (name is "staying" or "standup" or "die" or "death" or "stun") return "Conditions";
            if (IsComputerPose(name) || name is "beach1" or "beach2" or "beach3") return "Poses";
            if (name is "stand2" or "stand3" or "stand4" or "walk" or "rocketstand3" or "rocketstand4" or "rifleguard" or "swordguard") return "Idle Variants";
            if (name is "foldedarms" or "observe" or "report" or "scratch" or "talk" or "talkexclamation" or "talkquestion" or "usestanding") return "Conversation";
            return "Gestures";
        }

        static string Next(string name)
        {
            foreach (string weapon in NativePlayerAnimator.Stances)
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
        static AnimatorState State(AnimatorStateMachine machine, string name, Motion clip, int x = 0, int y = 0)
        {
            var state = machine.AddState(name, new Vector3(x, y));
            state.motion = clip;
            state.writeDefaultValues = false;
            Persist(state, GraphPath);
            return state;
        }
        static void Return(AnimatorState source, AnimatorState destination, string path, float exitTime = 1, float duration = .15f)
        {
            var transition = source.AddTransition(destination);
            transition.name = source.name + " to " + destination.name;
            transition.hasExitTime = true; transition.exitTime = exitTime;
            transition.hasFixedDuration = true; transition.duration = duration;
            // The board and scooter must finish their authored landing blend even when
            // the next movement packet already reports a different ground speed.
            bool landing = NativeVehicleAnimation.EndSeconds(source.name) > 0 &&
                (source.name.EndsWith("jumpend", StringComparison.Ordinal) || source.name.EndsWith("jumplandrun", StringComparison.Ordinal));
            transition.interruptionSource = landing ? TransitionInterruptionSource.None : TransitionInterruptionSource.SourceThenDestination;
            transition.orderedInterruption = false;
            Persist(transition, path);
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
