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
using ClipOverride = System.Collections.Generic.KeyValuePair<UnityEngine.AnimationClip, UnityEngine.AnimationClip>;

namespace FFOne.Editor
{
    public static class PlayerAnimatorSetup
    {
        internal const string GraphPath = "Assets/Characters/Player/Animation/Player.controller";
        static readonly string[] ScooterTurns = { "scooter_turnleft", "scooter_turnright" };

        public static void Validate()
        {
            foreach (var (controller, missing) in CheckRigs(GraphPath))
                if (missing.Count != 0)
                    throw new InvalidDataException($"{controller.name} has no override for '{missing[0].Key.name}'. " +
                        "Assign the clip or run FFOne/Animation/Fill Missing Player Overrides.");
        }

        // Keep the batch entry point. Only an explicit command may fill empty bindings.
        [MenuItem("FFOne/Animation/Fill Missing Player Overrides")]
        public static void Rebuild() => FillMissingOverrides(GraphPath);

        internal static void FillMissingOverrides(string graphPath)
        {
            // Validate both rigs before modifying either of them.
            foreach (var (controller, missing) in CheckRigs(graphPath).ToArray())
            {
                if (missing.Count == 0) continue;
                Undo.RecordObject(controller, "Fill missing player overrides");
                controller.ApplyOverrides(missing);
                EditorUtility.SetDirty(controller);
                AssetDatabase.SaveAssetIfDirty(controller);
            }
        }

        static IEnumerable<(AnimatorOverrideController controller, List<ClipOverride> missing)> CheckRigs(string graphPath)
        {
            var graph = AnimatorGraphLayout.Load(graphPath);
            ValidateGraph(graph);
            string profiles = Path.GetDirectoryName(graphPath).Replace('\\', '/') + "/Profiles/";
            var controllers = new HashSet<AnimatorOverrideController>();
            var catalog = NativeData.Load("characters/player/shared/player_rig_contract");
            if (!catalog || catalog.ToToken()["genders"] is not JArray rigs || rigs.Count == 0)
                throw new InvalidDataException("Missing player rigs in player_rig_contract.");
            string[] names = null;
            Dictionary<string, AnimationClip> reference = null;
            foreach (var rig in rigs)
            {
                string gender = (string)rig["gender"];
                string path = ContentPaths.Resolve("Assets/Resources/" + (string)rig["skeletonGlb"]);
                var model = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (!model || !model.TryGetComponent<Animation>(out var source))
                    throw new InvalidDataException("Missing player animation source: " + path);
                var rows = Rows(rig, source);
                var rigNames = rows.Select(row => (string)row["name"]).ToArray();
                names ??= rigNames;
                if (!rigNames.SequenceEqual(names))
                    throw new InvalidDataException("Player motion index differs between rigs.");

                var clips = AssetDatabase.LoadAllAssetsAtPath(path).OfType<AnimationClip>()
                    .Where(clip => !clip.legacy).ToDictionary(NativePlayerAnimator.MotionName);
                reference ??= clips;
                foreach (var row in rows)
                {
                    string name = (string)row["name"];
                    if (!clips.TryGetValue(name, out var clip) || clip.isLooping != ((string)row["playback"] == "loop"))
                        throw new InvalidDataException($"Missing player GLB motion or playback mismatch: {path} / {name}");
                    if ((NativeVehicleAnimation.EndSeconds(name) > 0 || name == "standup" || name.EndsWith("jumpstart", StringComparison.Ordinal)) &&
                        Mathf.Abs(clip.length - reference[name].length) > .00001f)
                        throw new InvalidDataException("Player exit time differs between rigs: " + name);
                }

                string profilePath = profiles + gender + "-profile.asset";
                var profile = AssetDatabase.LoadAssetAtPath<NativePlayerAnimationProfile>(profilePath);
                if (!profile || !profile.Avatar || profile.Controller is not AnimatorOverrideController controller ||
                    controller.runtimeAnimatorController != graph)
                    throw new InvalidDataException("Invalid player avatar or controller reference: " + profilePath);
                if (!controllers.Add(controller))
                    throw new InvalidDataException("Player rigs must have separate overrides: " + profilePath);
                // Motion and UpperMotion transitions use the indices in the saved profile.
                if (profile.ClipNames == null || !profile.ClipNames.Take(names.Length).SequenceEqual(names))
                    throw new InvalidDataException("Player motion IDs differ from the rig contract: " + profilePath);
                yield return (controller, MissingOverrides(controller, names, clips));
            }
        }

        static List<ClipOverride> MissingOverrides(AnimatorOverrideController controller, string[] names, Dictionary<string, AnimationClip> clips)
        {
            var missing = new List<ClipOverride>();
            foreach (var pair in AnimatorGraphLayout.RequiredBindings(controller, names))
            {
                string name = pair.Key.name;
                var clip = clips[name];
                if (pair.Key.isLooping != clip.isLooping)
                    throw new InvalidDataException($"Player slot '{name}' has incompatible loop settings.");
                if (!pair.Value) missing.Add(new ClipOverride(pair.Key, clip));
                else if (pair.Value.legacy || NativePlayerAnimator.MotionName(pair.Value) != name || pair.Value.isLooping != clip.isLooping)
                    throw new InvalidDataException($"Incompatible player override: {controller.name} / {name}");
            }
            return missing;
        }

        static void ValidateGraph(AnimatorController graph)
        {
            // Gameplay addresses the two motion layers by index and the other layers by name.
            AnimatorGraphLayout.RequireLayer(graph, NativePlayerAnimator.BaseLayer, 0);
            AnimatorGraphLayout.RequireLayer(graph, NativePlayerAnimator.UpperLayer, 1);
            foreach (string layer in new[] { NativePlayerAnimator.WalkingShotLayer, NativePlayerAnimator.CombatWalkLayer, NativePlayerAnimator.DamageLayer,
                NativePlayerAnimator.LeftTurnLayer, NativePlayerAnimator.RightTurnLayer, "height_Add", "height", "shape_Add", "shape" })
                AnimatorGraphLayout.RequireLayer(graph, layer);
            AnimatorGraphLayout.RequireParameters(graph, AnimatorControllerParameterType.Bool, "Locomotion", "Moving", "Ready", "Airborne");
            AnimatorGraphLayout.RequireParameters(graph, AnimatorControllerParameterType.Int, "Stance", "Forward", "Side", "Motion", "UpperMotion");
            AnimatorGraphLayout.RequireParameters(graph, AnimatorControllerParameterType.Trigger,
                "PlayMotion", "RestartMotion", "PlayUpperMotion", "RestartUpperMotion", "TakeDamage", "ClearDamage");
            AnimatorGraphLayout.RequireParameters(graph, AnimatorControllerParameterType.Float,
                "Height", "BodyShape", "LeftTurn", "RightTurn", "WalkDirection");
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
