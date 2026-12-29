using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace CanopyRain
{
    // What a pass draws with: the camera's picture and depth buffer (valid only while the pass runs), and the camera.
    internal readonly struct Frame
    {
        internal readonly RTHandle Color, Depth;
        internal readonly Camera Camera;
        internal readonly RenderTextureDescriptor Descriptor;

        internal Frame(RTHandle color, RTHandle depth, Camera camera, RenderTextureDescriptor descriptor)
        {
            Color = color; Depth = depth; Camera = camera; Descriptor = descriptor;
        }
    }

    // A render pass for Unity 6's render graph (game 0.35 on; URP no longer calls Execute). It is recorded as one
    // "unsafe" pass, which may set its own targets and use a plain command buffer, as the passes did before.
    internal abstract class GraphPass : ScriptableRenderPass
    {
        private sealed class Data
        {
            internal GraphPass Pass;
            internal TextureHandle Color, Depth;
            internal Camera Camera;
            internal RenderTextureDescriptor Descriptor;
        }

        private readonly string label;
        private readonly bool readsDepthTexture, readsGlobals;
        private bool reported;

        protected GraphPass(string label, RenderPassEvent when, bool readsDepthTexture = false, bool readsGlobals = false)
        {
            this.label = label;
            this.readsDepthTexture = readsDepthTexture;
            this.readsGlobals = readsGlobals;
            renderPassEvent = when;
            requiresIntermediateTexture = true;   // these passes read the picture back, which the screen itself does not allow
            if (readsDepthTexture) ConfigureInput(ScriptableRenderPassInput.Depth);
        }

        protected abstract void Draw(CommandBuffer cmd, in Frame f);

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
        {
            UniversalResourceData resources = frameData.Get<UniversalResourceData>();
            UniversalCameraData camera = frameData.Get<UniversalCameraData>();
            if (resources.isActiveTargetBackBuffer)
            {
                Report("the camera draws straight to the screen, so there is no picture to work on.");
                return;
            }
            TextureHandle color = resources.activeColorTexture, depth = resources.activeDepthTexture;
            if (!color.IsValid() || !depth.IsValid()) { Report("no colour or depth buffer."); return; }

            using (IUnsafeRenderGraphBuilder builder = graph.AddUnsafePass<Data>(label, out Data data))
            {
                data.Pass = this;
                data.Color = color;
                data.Depth = depth;
                data.Camera = camera.camera;
                data.Descriptor = camera.cameraTargetDescriptor;
                builder.UseTexture(color, AccessFlags.ReadWrite);
                builder.UseTexture(depth, AccessFlags.ReadWrite);
                if (readsDepthTexture && resources.cameraDepthTexture.IsValid()) builder.UseTexture(resources.cameraDepthTexture);
                if (readsGlobals) builder.UseAllGlobalTextures(true);        // the game's clouds, by their global name: kept until this has run
                builder.AllowPassCulling(false);
                builder.AllowGlobalStateModification(true);
                builder.SetRenderFunc<Data>(static (d, context) => d.Pass.Run(d, context));
            }
        }

        private void Run(Data d, UnsafeGraphContext context)
        {
            try { Draw(CommandBufferHelpers.GetNativeCommandBuffer(context.cmd), new Frame(d.Color, d.Depth, d.Camera, d.Descriptor)); }
            catch (System.Exception e) { Report(e.ToString()); }
        }

        private void Report(string problem)
        {
            if (reported) return;
            reported = true;
            Plugin.Log?.LogWarning(label + " failed: " + problem);
        }
    }
}
