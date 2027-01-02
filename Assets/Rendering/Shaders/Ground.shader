Shader "FFOne/Ground"
{
    Properties
    {
        [HideInInspector] _RoadEdges("Road edges", 2D) = "black" {}
        [HideInInspector] _Control("Control", 2D) = "red" {}
        [HideInInspector] _Splat0("Layer 0", 2D) = "grey" {}
        [HideInInspector] _Splat1("Layer 1", 2D) = "grey" {}
        [HideInInspector] _Splat2("Layer 2", 2D) = "grey" {}
        [HideInInspector] _Splat3("Layer 3", 2D) = "grey" {}
        [HideInInspector] _Mask0("Mask 0", 2D) = "white" {}
        [HideInInspector] _Mask1("Mask 1", 2D) = "white" {}
        [HideInInspector] _Mask2("Mask 2", 2D) = "white" {}
        [HideInInspector] _Mask3("Mask 3", 2D) = "white" {}
        [HideInInspector] _Metallic0("Metallic 0", Float) = 0
        [HideInInspector] _Metallic1("Metallic 1", Float) = 0
        [HideInInspector] _Metallic2("Metallic 2", Float) = 0
        [HideInInspector] _Metallic3("Metallic 3", Float) = 0
        [HideInInspector] _Smoothness0("Smoothness 0", Float) = 0
        [HideInInspector] _Smoothness1("Smoothness 1", Float) = 0
        [HideInInspector] _Smoothness2("Smoothness 2", Float) = 0
        [HideInInspector] _Smoothness3("Smoothness 3", Float) = 0
        [HideInInspector] _TerrainHolesTexture("Holes", 2D) = "white" {}
        [HideInInspector] _MainTex("Base map", 2D) = "grey" {}
        [HideInInspector] _BaseColor("Base color", Color) = (1,1,1,1)
        [HideInInspector] _EnableInstancedPerPixelNormal("Instanced normals", Float) = 1
    }
    SubShader
    {
        Tags { "Queue"="Geometry-100" "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" "TerrainCompatible"="True" }
        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode"="UniversalForward" }
            Stencil { Ref 2 WriteMask 3 Comp Always Pass Replace }
            HLSLPROGRAM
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
    Dependency "AddPassShader" = "Hidden/FFOne/GroundAdd"
    Dependency "BaseMapShader" = "Hidden/FFOne/GroundBase"
    Dependency "BaseMapGenShader" = "Hidden/Universal Render Pipeline/Terrain/Lit (Basemap Gen)"
    // Terrain/Lit supplies the utility passes above. Its full fallback would
    // also bring a second terrain pass chain without the world stencil.
    Fallback Off
}
