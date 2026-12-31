Shader "Hidden/FFOne/GroundBase"
{
    Properties
    {
        [HideInInspector] _MainTex("Base map", 2D) = "white" {}
        [HideInInspector] _MetallicTex("Metallic", 2D) = "black" {}
        [HideInInspector] _BaseColor("Base color", Color) = (1,1,1,1)
        [HideInInspector] _TerrainHolesTexture("Holes", 2D) = "white" {}
        [HideInInspector] _EnableInstancedPerPixelNormal("Instanced normals", Float) = 1
    }
    SubShader
    {
        Tags { "Queue"="Geometry-100" "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" "IgnoreProjector"="True" }
        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode"="UniversalForward" }
            Stencil { Ref 2 WriteMask 3 Comp Always Pass Replace }
            HLSLPROGRAM
            #define TERRAIN_SPLAT_BASEPASS 1
            #pragma target 4.5
            #pragma vertex SplatmapVert
            #pragma fragment GroundFragment
            #pragma multi_compile_instancing
            #pragma instancing_options assumeuniformscaling nomatrices nolightprobe nolightmap
            #include_with_pragmas "Ground.hlsl"
            ENDHLSL
        }
        UsePass "Universal Render Pipeline/Terrain/Lit/SHADOWCASTER"
        UsePass "Universal Render Pipeline/Terrain/Lit/DEPTHONLY"
        UsePass "Universal Render Pipeline/Terrain/Lit/DEPTHNORMALS"
        UsePass "Universal Render Pipeline/Terrain/Lit/SCENESELECTIONPASS"
        UsePass "Universal Render Pipeline/Terrain/Lit/META"
        UsePass "Hidden/Nature/Terrain/Utilities/PICKING"
    }
}
