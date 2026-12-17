using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace VmmPatches.Runtime
{
    public static class AntiAliasEnforcer
    {
        private static int styleSamples;

        public static void OnStyle(int style)
        {
            styleSamples = 1 << Math.Max(0, Math.Min(3, style));
            Apply(null);
        }

        public static void OnQuality() { Apply(null); }

        private static int Supported(RenderTexture texture, int requested)
        {
            if (requested == 1) return 1;
            var desc = texture ? texture.descriptor : new RenderTextureDescriptor(
                Math.Max(64, Screen.width), Math.Max(64, Screen.height), RenderTextureFormat.ARGB32, 32);
            desc.msaaSamples = requested;
            return Math.Max(1, Math.Min(requested, SystemInfo.GetRenderTextureSupportedMSAASampleCount(desc)));
        }

        private static void Configure(RenderTexture texture, int requested)
        {
            int samples = Supported(texture, requested);
            if (texture.antiAliasing != samples)
            {
                if (RenderTexture.active == texture) RenderTexture.active = null;
                if (texture.IsCreated()) texture.Release();
                texture.antiAliasing = samples;
            }
            if (!texture.IsCreated()) texture.Create();
        }

        public static void Apply(RenderTexture spout)
        {
            var options = PatchConfig.Instance.antiAlias;
            if (!options.enabled) return;
            try
            {
                int desired = options.followAppStyle && styleSamples != 0 ? styleSamples : options.msaa;
                int samples = Supported(null, desired);
                if (spout) Configure(spout, desired);
                QualitySettings.antiAliasing = samples == 1 ? 0 : samples;
                var pipeline = QualitySettings.renderPipeline as UniversalRenderPipelineAsset
                    ?? GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset
                    ?? GraphicsSettings.defaultRenderPipeline as UniversalRenderPipelineAsset;
                if (pipeline)
                {
                    pipeline.msaaSampleCount = samples;
                    pipeline.renderScale = options.renderScale;
                }
                foreach (Camera camera in Camera.allCameras)
                {
                    if (!camera || (!camera.CompareTag("MainCamera") && !camera.targetTexture)) continue;
                    camera.allowMSAA = samples > 1;
                    if (camera.targetTexture) Configure(camera.targetTexture, desired);
                }
                PatchConfig.Log("MSAA: " + samples + ", render scale: " + options.renderScale);
            }
            catch (Exception e) { PatchConfig.Log("Anti-alias: " + e.Message); }
        }
    }
}
