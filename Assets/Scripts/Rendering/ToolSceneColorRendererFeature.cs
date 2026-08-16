using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace Titania.Rendering
{
    /// <summary>
    /// Publishes the final camera color for screen-space tool UI.
    /// </summary>
    /// <remarks>
    /// The tool icon cannot use destination-color blending because VoxelisX presents its
    /// RenderGraph output through a custom render pass. Publishing the active camera color
    /// gives the UI shader the actual composed scene, including VoxelisX pixels.
    /// </remarks>
    public sealed class ToolSceneColorRendererFeature : ScriptableRendererFeature
    {
        private PublishSceneColorPass publishPass;

        public override void Create()
        {
            publishPass = new PublishSceneColorPass
            {
                renderPassEvent = RenderPassEvent.AfterRenderingPostProcessing,
            };
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            CameraData cameraData = renderingData.cameraData;
            if (cameraData.cameraType != CameraType.Game || !cameraData.resolveFinalTarget)
            {
                return;
            }

            renderer.EnqueuePass(publishPass);
        }

        private sealed class PublishSceneColorPass : ScriptableRenderPass
        {
            private static readonly int SceneColorId = Shader.PropertyToID("_TitaniaToolSceneColor");

            private sealed class PassData
            {
                public TextureHandle sceneColor;
            }

            public PublishSceneColorPass()
            {
                // The final color must remain sampleable when URP draws Screen Space - Overlay UI.
                requiresIntermediateTexture = true;
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                UniversalResourceData resources = frameData.Get<UniversalResourceData>();
                TextureHandle sceneColor = resources.activeColorTexture;

                using (IRasterRenderGraphBuilder builder =
                       renderGraph.AddRasterRenderPass<PassData>(
                           "Publish Titania Tool Scene Color",
                           out PassData passData))
                {
                    passData.sceneColor = sceneColor;
                    builder.UseTexture(sceneColor, AccessFlags.Read);
                    builder.AllowGlobalStateModification(true);
                    builder.SetGlobalTextureAfterPass(sceneColor, SceneColorId);
                    builder.SetRenderFunc(static (PassData data, RasterGraphContext context) => { });
                }
            }
        }
    }
}
