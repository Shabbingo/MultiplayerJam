using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Unity.MP_FPS
{
    [RequireComponent(typeof(ParticleSystemRenderer))]
    internal sealed class SpellShockwaveRefraction : MonoBehaviour
    {
        private static readonly int UseSceneColor = Shader.PropertyToID("_UseSceneColor");

        private void Awake()
        {
            var renderer = GetComponent<ParticleSystemRenderer>();
            var properties = new MaterialPropertyBlock();
            renderer.GetPropertyBlock(properties);
            bool canRefract = GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset pipeline &&
                pipeline.supportsCameraOpaqueTexture;
            properties.SetFloat(UseSceneColor, canRefract ? 1f : 0f);
            renderer.SetPropertyBlock(properties);
        }
    }
}
