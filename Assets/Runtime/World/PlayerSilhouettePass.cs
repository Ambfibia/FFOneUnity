using System;
using System.Collections.Generic;
using FFOne.Content;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace FFOne.World
{
    internal sealed class PlayerSilhouettePass : ScriptableRenderPass, IDisposable
    {
        readonly Material material;
        readonly List<(Renderer renderer, int count)> parts = new();
        readonly List<(Renderer renderer, int count)> equipment = new();
        NativeAvatarPreview avatar;
        WorldNanoCompanion companion;
        GameObject vehicle, nano;

        internal PlayerSilhouettePass()
        {
            material = CoreUtils.CreateEngineMaterial(Resources.Load<Shader>("PlayerSilhouette"));
            renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing + 2;
            requiresIntermediateTexture = true;
        }

        internal void Bind(Transform rig)
        {
            parts.Clear();
            equipment.Clear();
            vehicle = nano = null;
            avatar = null;
            companion = null;
            if (!rig) return;
            // Mounts and temporary effects also attach to bones. Only the avatar's
            // equipped parts should enter the mask, regardless of when we bind it.
            avatar = rig.GetComponentInParent<NativeAvatarPreview>();
            if (avatar)
            {
                companion = avatar.GetComponent<WorldNanoCompanion>();
                foreach (var part in avatar.DisplayedParts) AddPart(part, parts);
            }
            else AddPart(rig.gameObject, parts);
        }

        void RefreshEquipment()
        {
            var mount = avatar ? avatar.PersonalVehicleObject : null;
            var pet = companion ? companion.Model : null;
            if (ReferenceEquals(mount, vehicle) && ReferenceEquals(pet, nano)) return;
            equipment.Clear();
            vehicle = mount;
            nano = pet;
            if (vehicle) AddPart(vehicle, equipment);
            if (nano) AddPart(nano, equipment);
        }

        static void AddPart(GameObject part, List<(Renderer renderer, int count)> target)
        {
            foreach (var renderer in part.GetComponentsInChildren<Renderer>(true))
            {
                if (renderer is not (SkinnedMeshRenderer or MeshRenderer)) continue;
                target.Add((renderer, renderer.sharedMaterials.Length));
            }
        }

        sealed class MaskData
        {
            internal Material Material;
            internal List<(Renderer renderer, int count)> Parts, Equipment;
        }

        sealed class CompositeData
        {
            internal Material Material;
            internal TextureHandle Mask;
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
        {
            var resources = frame.Get<UniversalResourceData>();
            if (!material || parts.Count == 0 || !resources.activeDepthTexture.IsValid()) return;
            // The opaque depth copy misses late depth writers such as cutout foliage.
            // Test against the final attachment, matching its MSAA coverage sample for sample.
            var desc = graph.GetTextureDesc(resources.activeDepthTexture);
            desc.name = "FF avatar visibility";
            desc.bindTextureMS = false;
            desc.format = GraphicsFormat.R8G8_UNorm;
            desc.clearBuffer = true;
            desc.clearColor = Color.clear;
            var mask = graph.CreateTexture(desc);
            using (var builder = graph.AddRasterRenderPass<MaskData>(desc.name, out var data))
            {
                data.Material = material;
                data.Parts = parts;
                RefreshEquipment();
                data.Equipment = equipment;
                builder.SetRenderAttachmentDepth(resources.activeDepthTexture, AccessFlags.Read);
                builder.SetRenderAttachment(mask, 0);
                builder.SetRenderFunc(static (MaskData pass, RasterGraphContext context) =>
                {
                    // A visible vehicle or Nano also counts as visible player
                    // coverage (G), without contributing to the hidden outline (R).
                    for (int draw = 0; draw < 3; ++draw)
                    foreach (var (renderer, count) in draw == 2 ? pass.Equipment : pass.Parts)
                    {
                        if (!renderer || !renderer.enabled || renderer.forceRenderingOff ||
                            !renderer.gameObject.activeInHierarchy) continue;
                        for (int submesh = 0; submesh < count; ++submesh)
                            context.cmd.DrawRenderer(renderer, pass.Material, submesh, draw == 0 ? 0 : 1);
                    }
                });
            }
            using (var builder = graph.AddRasterRenderPass<CompositeData>("FF occluded avatar", out var data))
            {
                data.Material = material;
                data.Mask = mask;
                builder.UseTexture(mask);
                builder.SetRenderAttachment(resources.activeColorTexture, 0, AccessFlags.ReadWrite);
                builder.SetRenderFunc(static (CompositeData pass, RasterGraphContext context) =>
                    Blitter.BlitTexture(context.cmd, pass.Mask, new Vector4(1, 1, 0, 0), pass.Material, 2));
            }
        }

        public void Dispose() => CoreUtils.Destroy(material);
    }
}
