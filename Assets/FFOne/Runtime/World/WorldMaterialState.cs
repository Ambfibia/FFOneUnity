using UnityEngine;

namespace FFOne.World
{
    public static class WorldMaterialState
    {
        // Published fixed-function masks encode R/G/B/A as 1/2/4/8;
        // Unity render state encodes them as 8/4/2/1.
        public static int UnityColorMask(int source) => ((source & 1) << 3) | ((source & 2) << 1) | ((source & 4) >> 1) | ((source & 8) >> 3);

        public static void Prepare(GameObject instance)
        {
            foreach (var renderer in instance.GetComponentsInChildren<Renderer>(true))
                foreach (var material in renderer.sharedMaterials)
                {
                    if (material && material.shader.name == "FFOne/NativeWorld" && material.GetFloat("_ColorMask") == 7)
                        material.SetFloat("_ColorMask", 14);
                    if (FFOne.Runtime.World.WorldTerrainEnvironment.TutorialScope && material &&
                        material.shader.name == "FFOne/NativeWater" && material.GetFloat("_InfectionPulse") > 0)
                    {
                        // Streamed scenes and temporary neighbour surfaces share the overworld material.
                        var block = new MaterialPropertyBlock();
                        renderer.GetPropertyBlock(block);
                        block.SetVector("_AerialTint", new Vector4(.012f, .115f, .025f, 1));
                        renderer.SetPropertyBlock(block);
                    }
                }
        }
    }
}
