// Unlit vertex-colour overlay for the voxel interaction cursor.
//
// Two passes, so a stamp buried in terrain is still readable:
//   Occluded - drawn where the preview is behind solid geometry, at a reduced alpha (x-ray).
//   Visible  - drawn where the preview is in front of solid geometry, at full alpha.
//
// URP renders both because one pass is tagged SRPDefaultUnlit and the other UniversalForward.
// Culling is off on purpose: the mesh is a hollow hull built with arbitrary winding, and the
// caller wants it to read the same from inside and outside.
Shader "Titania/Voxel Cursor Preview"
{
    Properties
    {
        _Tint ("Tint", Color) = (1, 1, 1, 1)
        _OccludedAlpha ("Occluded Alpha", Range(0, 1)) = 0.3
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "RenderType" = "Transparent"
            "Queue" = "Transparent"
            "IgnoreProjector" = "True"
        }

        Cull Off
        ZWrite Off
        Blend SrcAlpha OneMinusSrcAlpha

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        struct Attributes
        {
            float4 positionOS : POSITION;
            float4 color : COLOR;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        struct Varyings
        {
            float4 positionHCS : SV_POSITION;
            float4 color : COLOR;
            UNITY_VERTEX_OUTPUT_STEREO
        };

        CBUFFER_START(UnityPerMaterial)
            float4 _Tint;
            float _OccludedAlpha;
        CBUFFER_END

        Varyings PreviewVertex(Attributes input)
        {
            Varyings output = (Varyings)0;
            UNITY_SETUP_INSTANCE_ID(input);
            UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
            output.positionHCS = TransformObjectToHClip(input.positionOS.xyz);
            output.color = input.color * _Tint;
            return output;
        }

        float4 PreviewFragment(Varyings input, float alphaScale)
        {
            float4 color = input.color;
            color.a = saturate(color.a * alphaScale);
            return color;
        }
        ENDHLSL

        Pass
        {
            Name "Occluded"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            ZTest Greater

            HLSLPROGRAM
            #pragma vertex PreviewVertex
            #pragma fragment frag

            float4 frag(Varyings input) : SV_Target
            {
                return PreviewFragment(input, _OccludedAlpha);
            }
            ENDHLSL
        }

        Pass
        {
            Name "Visible"
            Tags { "LightMode" = "UniversalForward" }
            ZTest LEqual

            HLSLPROGRAM
            #pragma vertex PreviewVertex
            #pragma fragment frag

            float4 frag(Varyings input) : SV_Target
            {
                return PreviewFragment(input, 1.0);
            }
            ENDHLSL
        }
    }

    Fallback Off
}
