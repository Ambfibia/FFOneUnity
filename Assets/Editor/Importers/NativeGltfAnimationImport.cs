using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Unity.Collections;
using FFOne.Content;
using GLTFast;
using GLTFast.Addons;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEngine;

namespace FFOne.Editor
{
    // Legacy addresses and Animator states consume the same glTF channels. The
    // sub-asset names must be unique even when both play the same action once.
    public sealed class NativeGltfAnimationImport : AssetPostprocessor
    {
        const string Prefix = "FFOne.LegacyAnimations=";
        static AnimationAddon addon;

        // glTFast clears its registry here, including when domain reload is disabled.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetRegistration() => addon = null;

        void OnPreprocessAsset()
        {
            if (!assetPath.EndsWith(".glb", StringComparison.OrdinalIgnoreCase)) return;
            // Register before GltfImporter constructs this import. A worker can
            // start importing before editor initialization callbacks have run.
            if (addon == null)
            {
                addon = new AnimationAddon();
                ImportAddonRegistry.RegisterImportAddon(addon);
            }
            addon.CharacterTextures = assetPath.StartsWith("Assets/Characters/", StringComparison.Ordinal);
            var data = assetImporter.userData;
            addon.Pending = data != null && data.StartsWith(Prefix, StringComparison.Ordinal)
                ? new AnimationInstance(context, JsonUtility.FromJson<Playback>(data.Substring(Prefix.Length)))
                : null;
        }

        [Serializable]
        sealed class Playback
        {
            public float frameRate = 30;
            public string[] loop = Array.Empty<string>();
            public string[] hold = Array.Empty<string>();
            public string[] actorLoop = Array.Empty<string>();
            public string[] actorOnce = Array.Empty<string>();
            public bool playerRig = false;
            public float standEnd = 0, angryEnd = 0;
            public bool corrections = false;
            public bool faceEvents = false;
        }

        sealed class AnimationAddon : ImportAddon
        {
            public AnimationInstance Pending;
            public bool CharacterTextures;

            public override void CreateImportInstance(GltfImportBase gltfImport)
            {
                var instance = Pending;
                Pending = null;
                if (CharacterTextures)
                {
                    CharacterTextures = false;
                    new CharacterPngLoader().Inject(gltfImport);
                }
                instance?.Inject(gltfImport);
            }
        }

        // Unity 6.6 can assert on kTextureUploadUninitialized when LoadImage
        // resizes a texture created with DontUploadUponCreate during a batch import.
        // Use an initialized texture for embedded character PNGs only.
        sealed class CharacterPngLoader : ImportAddonInstance, IDefaultImageFormatLoader
        {
            public override void Inject(GltfImportBase importer) => importer.AddImportAddonInstance(this);
            public override void Inject(IInstantiator instantiator) { }
            public override bool SupportsGltfExtension(string name) => false;
            public override void Dispose() { }

            public bool IsAbleToLoad(ImageFormat format) => format == ImageFormat.Png;
            public bool IsAbleToLoad(ReadOnlySpan<byte> bytes) => ImageFormatDetection.IsPng(bytes);

            public Task<ImageResult> LoadImageAsync(NativeArray<byte>.ReadOnly data, ImageLoadSettings settings,
                CancellationToken cancellationToken) =>
                LoadImage(data, settings.Linear, settings.Readable, settings.GenerateMipMaps, cancellationToken);

            public Task<ImageResult> LoadImage(NativeArray<byte>.ReadOnly data, bool linear, bool readable,
                bool generateMipMaps, CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var texture = new Texture2D(2, 2, TextureFormat.RGBA32, generateMipMaps, linear);
                try
                {
                    if (!texture.LoadImage(data.AsReadOnlySpan(), !readable))
                        throw new InvalidDataException("Invalid embedded character PNG.");
                    return Task.FromResult(new ImageResult(texture));
                }
                catch
                {
                    UnityEngine.Object.DestroyImmediate(texture);
                    throw;
                }
            }
        }

        sealed class AnimationInstance : ImportAddonInstance
        {
            readonly AssetImportContext context;
            readonly Playback playback;
            GltfImportBase gltf;

            public AnimationInstance(AssetImportContext context, Playback playback)
            {
                this.context = context;
                this.playback = playback;
            }

            public override void Inject(GltfImportBase gltfImport)
            {
                gltf = gltfImport;
                gltf.AddImportAddonInstance(this);
            }

            public override void Inject(IInstantiator instantiator)
            {
                if (gltf == null) return;
                var modes = new Dictionary<string, WrapMode>(StringComparer.Ordinal);
                foreach (string name in playback.loop) modes.Add(name, WrapMode.Loop);
                foreach (string name in playback.hold) modes.Add(name, WrapMode.ClampForever);
                var loop = new HashSet<string>(playback.actorLoop ?? Array.Empty<string>());
                var once = new HashSet<string>(playback.actorOnce ?? Array.Empty<string>());
                var sources = gltf.GetAnimationClips() ?? Array.Empty<AnimationClip>();
                var document = playback.corrections || playback.faceEvents ? ReadDocument(context.assetPath) : null;
                var edits = playback.corrections ? ReadCorrections(document) : null;
                if (playback.playerRig)
                {
                    // Bind-pose and additive curves need the instantiated transform hierarchy.
                    var scene = (GameObjectInstantiator)instantiator;
                    var corrected = edits?.Keys.ToHashSet();
                    scene.EndSceneCompleted += () => PlayerAnimatorSetup.ImportMotions(context,
                        scene.SceneTransform.gameObject, sources, playback.actorLoop, playback.actorOnce,
                        playback.standEnd, playback.angryEnd, corrected);
                    loop.Clear();
                    once.Clear();
                }
                foreach (var clip in sources)
                {
                    if (!clip || !clip.legacy || !modes.Remove(clip.name, out var mode)) continue;
                    clip.frameRate = playback.frameRate;
                    clip.wrapMode = mode;
                    clip.EnsureQuaternionContinuity();
                    // Make both variants before applying edits specific to legacy playback.
                    if (loop.Remove(clip.name)) AddMotion(clip, true, edits);
                    if (once.Remove(clip.name)) AddMotion(clip, false, edits);
                    Apply(clip, edits);
                }
                if (playback.faceEvents) BindFaces(context, document, sources);
                var missing = modes.Keys.Concat(loop).Concat(once).Concat(edits?.Keys.AsEnumerable() ?? Enumerable.Empty<string>());
                if (missing.Any())
                    throw new InvalidDataException("Missing GLB animations: " + string.Join(", ", missing));
                gltf = null;
            }

            void AddMotion(AnimationClip source, bool loop, Dictionary<string, Correction> edits)
            {
                var clip = UnityEngine.Object.Instantiate(source);
                clip.name = source.name + (loop ? NativeNpcAnimator.LoopSuffix : " (Once)");
                clip.hideFlags = HideFlags.None;
                clip.legacy = false;
                clip.wrapMode = loop ? WrapMode.Loop : WrapMode.ClampForever;
                var settings = AnimationUtility.GetAnimationClipSettings(clip);
                settings.loopTime = loop;
                if (!loop) settings.loopBlend = false;
                AnimationUtility.SetAnimationClipSettings(clip, settings);
                Apply(clip, edits);
                context.AddObjectToAsset("FFOne/Motion/" + clip.name, clip);
            }

            public override bool SupportsGltfExtension(string extensionName) => false;
            public override void Dispose() => gltf = null;
        }

        // glTF has no Unity events, renderer bindings or playback tails. Keep
        // only authored differences from the imported channels in GLB extras.
        [Serializable] sealed class Document { public Extras extras = null; public Motion[] animations = null; }
        [Serializable] sealed class Motion { public string name = null; public MotionExtras extras = null; }
        [Serializable] sealed class MotionExtras { public NonTrs nonTrs = null; }
        [Serializable] sealed class NonTrs { public Cue[] events = null; }
        [Serializable] sealed class Extras { public Correction[] ffonePlayback = null; }
        [Serializable] sealed class Correction
        {
            public string[] clips = null;
            public float duration = 0;
            public bool once = false;
            public Cue[] events = null;
            public Track[] curves = null;
        }
        [Serializable] sealed class Cue
        {
            public string functionName = null, stringParameter = null;
            public float time = 0;
        }
        [Serializable] sealed class Track
        {
            public string path = null, property = null;
            public float[] keys = null;
        }

        static Document ReadDocument(string path)
        {
            using var reader = new BinaryReader(File.OpenRead(path));
            reader.BaseStream.Position = 12;
            int size = reader.ReadInt32();
            if (reader.ReadUInt32() != 0x4E4F534A) throw new InvalidDataException("Missing GLB JSON: " + path);
            return JsonUtility.FromJson<Document>(Encoding.UTF8.GetString(reader.ReadBytes(size)));
        }

        static Dictionary<string, Correction> ReadCorrections(Document data)
        {
            var result = new Dictionary<string, Correction>(StringComparer.Ordinal);
            foreach (var edit in data.extras.ffonePlayback)
                foreach (string name in edit.clips) result.Add(name, edit);
            return result;
        }

        static void BindFaces(AssetImportContext context, Document data, AnimationClip[] clips)
        {
            // Legacy Animation does not sample object-reference curves. Store the texture
            // itself on the event so playback never opens a file or resolves a name.
            string owner = Path.GetDirectoryName(Path.GetDirectoryName(context.assetPath)).Replace('\\', '/');
            Texture2D Load(string source)
            {
                string path = $"{owner}/Textures/{Path.GetFileNameWithoutExtension(source)}.png";
                context.DependsOnArtifact(path);
                var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
                if (!texture) throw new InvalidDataException($"Missing face texture for {context.assetPath}: {path}");
                return texture;
            }

            var motions = data.animations.ToDictionary(motion => motion.name, StringComparer.Ordinal);
            foreach (var clip in clips)
            {
                // Discharge has no off event. Every destination clip must restore the resting face.
                var keys = new SortedDictionary<float, Texture2D> { [0] = null };
                var events = motions[clip.name].extras?.nonTrs?.events;
                foreach (var cue in events ?? Array.Empty<Cue>())
                {
                    // A reset and a new expression may share one timestamp. Preserve source order.
                    if (cue.functionName == "emote_face_off") keys[cue.time] = null;
                    if (cue.functionName == "emote_face_on") keys[cue.time] = Load(cue.stringParameter);
                }
                AnimationUtility.SetAnimationEvents(clip, clip.events.Concat(keys.Select(key => new AnimationEvent
                {
                    time = key.Key,
                    functionName = nameof(World.NativeNanoFaceTrack.SetNanoFace),
                    objectReferenceParameter = key.Value,
                    messageOptions = SendMessageOptions.DontRequireReceiver
                })).OrderBy(item => item.time).ToArray());
            }
        }

        internal static bool HoldPoseThrough(AnimationClip clip, float seconds)
        {
            if (seconds <= clip.length + .0005f) return false;
            // Extend a position or scale component. Extending only one quaternion component
            // would allow Unity to re-key the other three across a previously held pose.
            var binding = AnimationUtility.GetCurveBindings(clip).First(b => b.type == typeof(Transform)
                && (b.propertyName.StartsWith("m_LocalPosition.", StringComparison.Ordinal)
                    || b.propertyName.StartsWith("m_LocalScale.", StringComparison.Ordinal)));
            var curve = AnimationUtility.GetEditorCurve(clip, binding);
            var last = curve.keys[^1];
            last.outTangent = 0;
            curve.MoveKey(curve.length - 1, last);
            curve.AddKey(new Keyframe(seconds, last.value, 0, 0));
            AnimationUtility.SetEditorCurve(clip, binding, curve);
            var settings = AnimationUtility.GetAnimationClipSettings(clip);
            settings.stopTime = seconds;
            AnimationUtility.SetAnimationClipSettings(clip, settings);
            return true;
        }

        static void Apply(AnimationClip clip, Dictionary<string, Correction> edits)
        {
            if (edits == null || !edits.Remove(clip.name, out var edit)) return;
            if (edit.once) clip.wrapMode = WrapMode.Once;
            if (edit.duration > 0) HoldPoseThrough(clip, edit.duration);
            if (edit.events is { Length: > 0 })
                AnimationUtility.SetAnimationEvents(clip, edit.events.Select(cue => new AnimationEvent
                {
                    functionName = cue.functionName, stringParameter = cue.stringParameter,
                    time = cue.time, messageOptions = SendMessageOptions.DontRequireReceiver
                }).ToArray());
            if (edit.curves == null || edit.curves.Length == 0) return;
            var bindings = new EditorCurveBinding[edit.curves.Length];
            var curves = new AnimationCurve[bindings.Length];
            for (int i = 0; i < bindings.Length; i++)
            {
                var track = edit.curves[i];
                var type = track.property.StartsWith("material.", StringComparison.Ordinal) ? typeof(MeshRenderer) : typeof(Transform);
                bindings[i] = EditorCurveBinding.FloatCurve(track.path, type, track.property);
                var values = track.keys;
                if (values == null || values.Length == 0) continue; // Remove an unwanted imported channel.
                var keys = new Keyframe[values.Length / 4];
                for (int k = 0, j = 0; k < keys.Length; k++, j += 4)
                    keys[k] = new Keyframe(values[j], values[j + 1], values[j + 2], values[j + 3]);
                curves[i] = new AnimationCurve(keys);
            }
            AnimationUtility.SetEditorCurves(clip, bindings, curves);
        }
    }
}
