Shader "Titania/UI/Invert Icon"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _LuminanceThreshold ("Background Threshold", Range(0,1)) = 0.5
        _ContrastTransition ("Black-White Transition", Range(0.001,0.25)) = 0.025
        _DarkLevel ("Dark Level", Range(0,0.25)) = 0.025
        _LightLevel ("Light Level", Range(0.75,1)) = 0.975
        [HideInInspector] _StencilComp ("Stencil Comparison", Float) = 8
        [HideInInspector] _Stencil ("Stencil ID", Float) = 0
        [HideInInspector] _StencilOp ("Stencil Operation", Float) = 0
        [HideInInspector] _StencilWriteMask ("Stencil Write Mask", Float) = 255
        [HideInInspector] _StencilReadMask ("Stencil Read Mask", Float) = 255
        [HideInInspector] _ColorMask ("Color Mask", Float) = 15
        [Toggle(UNITY_UI_ALPHACLIP)] _UseUIAlphaClip ("Use Alpha Clip", Float) = 0
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Transparent"
            "IgnoreProjector" = "True"
            "RenderType" = "Transparent"
            "PreviewType" = "Plane"
            "CanUseSpriteAtlas" = "True"
        }

        Stencil
        {
            Ref [_Stencil]
            Comp [_StencilComp]
            Pass [_StencilOp]
            ReadMask [_StencilReadMask]
            WriteMask [_StencilWriteMask]
        }

        Cull Off
        Lighting Off
        ZWrite Off
        ZTest [unity_GUIZTestMode]
        Blend SrcAlpha OneMinusSrcAlpha
        ColorMask [_ColorMask]

        Pass
        {
            Name "Invert"

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 2.0
            #include "UnityCG.cginc"
            #include "UnityUI.cginc"

            #pragma multi_compile_local _ UNITY_UI_CLIP_RECT
            #pragma multi_compile_local _ UNITY_UI_ALPHACLIP

            struct appdata_t
            {
                float4 vertex : POSITION;
                float4 color : COLOR;
                float2 texcoord : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 vertex : SV_POSITION;
                fixed4 color : COLOR;
                float2 texcoord : TEXCOORD0;
                float4 worldPosition : TEXCOORD1;
                float4 screenPosition : TEXCOORD2;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            sampler2D _MainTex;
            sampler2D _TitaniaToolSceneColor;
            fixed4 _Color;
            fixed4 _TextureSampleAdd;
            float4 _ClipRect;
            float _LuminanceThreshold;
            float _ContrastTransition;
            float _DarkLevel;
            float _LightLevel;
            v2f vert(appdata_t input)
            {
                v2f output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.worldPosition = input.vertex;
                output.vertex = UnityObjectToClipPos(input.vertex);
                output.screenPosition = ComputeScreenPos(output.vertex);
                output.texcoord = input.texcoord;
                output.color = input.color * _Color;
                return output;
            }

            fixed4 frag(v2f input) : SV_Target
            {
                fixed alpha = (tex2D(_MainTex, input.texcoord) + _TextureSampleAdd).a * input.color.a;

                #ifdef UNITY_UI_CLIP_RECT
                alpha *= UnityGet2DClipping(input.worldPosition.xy, _ClipRect);
                #endif

                #ifdef UNITY_UI_ALPHACLIP
                clip(alpha - 0.001);
                #endif

                float2 screenUv = input.screenPosition.xy / input.screenPosition.w;
                screenUv = UnityStereoTransformScreenSpaceTex(screenUv);
                float3 sceneColor = tex2D(_TitaniaToolSceneColor, screenUv).rgb;

                // Choose near-white over dark pixels and near-black over light pixels.
                // A narrow transition prevents noisy flicker near the threshold while keeping
                // the icon almost entirely neutral black and white.
                float linearLuminance = dot(sceneColor, float3(0.2126, 0.7152, 0.0722));
                float luminance = sqrt(saturate(linearLuminance));
                float transition = max(_ContrastTransition, 0.0001);
                float lightBackground = smoothstep(
                    _LuminanceThreshold - transition,
                    _LuminanceThreshold + transition,
                    luminance);
                float iconLevel = lerp(_LightLevel, _DarkLevel, lightBackground);

                return fixed4(iconLevel.xxx, alpha);
            }
            ENDCG
        }
    }
}
