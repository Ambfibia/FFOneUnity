Shader "Hidden/FFOne/StationPortraitComposite"
{
    Properties { _MainTex ("Station portrait", 2D) = "black" {} }
    SubShader
    {
        Pass
        {
            Cull Off
            ZWrite Off
            ZTest Always
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment Compose
            #include "UnityCG.cginc"

            sampler2D _MainTex;

            half4 Compose(v2f_img input) : SV_Target
            {
                half4 frame = tex2D(_MainTex, input.uv);
                // Additive station materials write light to RGB, leaving alpha clear.
                half coverage = saturate(max(frame.a, max(frame.r, max(frame.g, frame.b))));
                return half4(frame.rgb / max(coverage, 0.0001h), coverage);
            }
            ENDCG
        }
    }
}
