using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using Scalar = FFOne.World.WorldAnimationClip.Scalar;

namespace FFOne.World
{
    internal sealed class WorldAnimationPlayer
    {
        sealed class MaterialTrack
        {
            internal Material Material;
            internal int Id;
            internal Scalar[] Axes;
            internal Vector4 Base;
            internal bool Offset, Scale, Rotation;
        }

        readonly WorldSceneAnimation component;
        readonly WorldAnimationClip clip;
        readonly Renderer[] renderers;
        readonly Transform[] pivots;
        readonly List<MaterialTrack> materials = new();
        float elapsed;

        internal int TransformChannels => clip.Channels.Length;
        internal int MaterialCurves { get; private set; }

        internal WorldAnimationPlayer(WorldSceneAnimation component, WorldAnimationRig rig)
        {
            this.component = component;
            clip = component.Clip;
            renderers = WorldObjectRange.RenderersOf(component.Visibility);
            pivots = rig ? rig.Pivots : Array.Empty<Transform>();
            foreach (var channel in clip.Channels)
            {
                if ((uint)channel.Target >= pivots.Length || !pivots[channel.Target] || !channel.Clip)
                    throw new InvalidDataException("Missing animated transform or clip on " + component.name);
                WorldObjectRange.MarkDynamic(pivots[channel.Target]);
            }
            if (clip.Materials.Length > 0) BindMaterials();
        }

        internal void Update(float delta)
        {
            bool visible = renderers.Length == 0 || WorldObjectRange.AnyVisible(renderers);
            if (component.AnimateOnlyIfVisible && !visible) return;
            elapsed += delta * clip.PlaybackSpeed;
            if (!component.AnimatePhysics && !visible) return;

            bool repeat = clip.Looped || component.Loop || clip.ClosedMotion;
            float time = ClipTime(repeat);
            foreach (var channel in clip.Channels)
            {
                var target = pivots[channel.Target];
                if (!target) continue;
                // Individual tracks may repeat on a shorter interval than the clip.
                float sample = channel.Pre == 2 || channel.Post == 2 ? elapsed : time;
                float period = channel.Last - channel.First;
                if (period > .00000001f && (sample > channel.Last && channel.Post == 2 ||
                    sample < channel.First && channel.Pre == 2))
                    sample = channel.First + Mathf.Repeat(sample - channel.First, period);
                channel.Clip.SampleAnimation(target.gameObject, Mathf.Clamp(sample, channel.First, channel.Last));
                if (channel.Property == "rotation") target.localRotation = target.localRotation.normalized;
            }

            float materialTime = ClipTime(repeat || clip.ClipName == "nif-default");
            foreach (var track in materials)
            {
                if (!track.Material) continue;
                Vector4 value = track.Base;
                for (int i = 0; i < track.Axes.Length; i++)
                    if (track.Axes[i] != null) value[i] = track.Axes[i].Evaluate(elapsed, materialTime, true);
                if (track.Offset) track.Material.mainTextureOffset = new Vector2(value.x, value.y);
                else if (track.Scale) track.Material.mainTextureScale = new Vector2(value.x, value.y);
                else if (track.Rotation) track.Material.SetFloat(track.Id, value.x);
                else track.Material.SetVector(track.Id, value);
            }
        }

        float ClipTime(bool repeat)
        {
            if (clip.Duration <= .00000001f) return 0;
            return repeat ? Mathf.Repeat(elapsed, clip.Duration) : Mathf.Min(elapsed, clip.Duration);
        }

        void BindMaterials()
        {
            var slots = new Renderer[clip.TargetPaths.Length][];
            foreach (var target in component.Targets)
                slots[target.Slot] = WorldObjectRange.RenderersOf(target.Models);

            var tracks = new Dictionary<(Material, string), MaterialTrack>();
            foreach (var curve in clip.Materials)
            {
                // Both accepted fixed-function shaders omit the source specular term.
                if (curve.Attribute.StartsWith("_SpecColor.", StringComparison.Ordinal)) continue;
                var targets = slots[curve.Target];
                if (targets == null || targets.Length == 0)
                    throw new InvalidDataException("Missing material renderer on " + component.name + " / " + clip.TargetPaths[curve.Target]);

                string property;
                int axis;
                bool offset = curve.Attribute.StartsWith("_MainTex.offset.", StringComparison.Ordinal);
                bool scale = curve.Attribute.StartsWith("_MainTex.scale.", StringComparison.Ordinal);
                bool rotation = curve.Attribute == "_MainTex.rotation";
                if (offset || scale)
                {
                    property = offset ? "offset" : "scale";
                    axis = curve.Attribute.EndsWith("x", StringComparison.Ordinal) ? 0 : 1;
                }
                else if (rotation)
                {
                    property = "_MainTexRotation";
                    axis = 0;
                }
                else
                {
                    int separator = curve.Attribute.LastIndexOf('.');
                    if (separator < 0 || (axis = "rgba".IndexOf(curve.Attribute[^1])) < 0)
                        throw new InvalidDataException("Unsupported material curve " + curve.Attribute);
                    property = curve.Attribute.Substring(0, separator);
                }

                foreach (var renderer in targets)
                foreach (var material in WorldRendererMaterials.For(renderer))
                {
                    if (!material) continue;
                    if (!offset && !scale && !material.HasProperty(property))
                        throw new InvalidDataException("Shader lacks " + property + " on " + material.name);
                    var key = (material, property);
                    if (!tracks.TryGetValue(key, out var track))
                    {
                        Vector4 initial = offset ? (Vector4)material.mainTextureOffset
                            : scale ? (Vector4)material.mainTextureScale
                            : rotation ? new Vector4(material.GetFloat(property), 0, 0, 0) : material.GetVector(property);
                        track = new MaterialTrack
                        {
                            Material = material,
                            Id = Shader.PropertyToID(property),
                            Axes = new Scalar[rotation ? 1 : offset || scale ? 2 : 4],
                            Base = initial,
                            Offset = offset,
                            Scale = scale,
                            Rotation = rotation
                        };
                        tracks.Add(key, track);
                        materials.Add(track);
                    }
                    track.Axes[axis] = curve.Curve;
                    MaterialCurves++;
                }
            }
        }
    }
}
