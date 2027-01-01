using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace FFOne.Editor
{
    public sealed class DecalClearShaderVariants : IShaderVariantStripper
    {
        public bool active => UniversalRenderPipeline.asset != null;

        public bool CanRemoveVariant(Shader shader, ShaderSnippetData snippet, ShaderCompilerData data)
        {
            // URP creates the DBuffer clear material even for screen-space decals.
            // Its own stripper otherwise removes every fragment variant of this pass.
            return snippet.passName != "DBufferClear" || shader.name != "Hidden/Universal Render Pipeline/DBufferClear";
        }
    }
}
