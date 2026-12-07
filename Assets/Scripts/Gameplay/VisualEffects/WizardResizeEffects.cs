using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Unity.MP_FPS
{
    internal sealed class WizardResizeEffects : MonoBehaviour
    {
        private const int EchoCount = 3;
        private const float EchoSpacing = 0.05f;
        private const float EchoLifetime = 0.32f;
        private static readonly int Tint = Shader.PropertyToID("_Tint");
        private static readonly Color Gold = new(1f, 0.64f, 0.18f, 0.47f);
        private static readonly SoundDef[] Chimes = new SoundDef[4];

        private sealed class Echo
        {
            public MeshRenderer Renderer;
            public Mesh Mesh;
            public float Remaining;
        }

        private readonly Echo[] m_Echoes = new Echo[EchoCount];
        private readonly List<CombineInstance> m_CombinedParts = new();
        private SkinnedMeshRenderer[] m_Sources;
        private Mesh[] m_Samples;
        private int m_Layer;
        private Material m_Material;
        private MaterialPropertyBlock m_Properties;
        private int m_EchoIndex;
        private int m_PendingEchoes;
        private float m_TimeToNextEcho;
        private float m_LastChimeAt = float.NegativeInfinity;

        internal void Configure(SkinnedMeshRenderer[] sources, int layer)
        {
            m_Sources = sources;
            m_Layer = layer;
        }

        internal void Begin(bool growing, bool showBody, bool isLocal)
        {
            m_PendingEchoes = showBody ? EchoCount : 0;
            m_TimeToNextEcho = 0f;
            if (Time.unscaledTime - m_LastChimeAt < 0.16f || GameManager.Instance?.SoundSystem == null)
                return;

            m_LastChimeAt = Time.unscaledTime;
            GameManager.Instance.SoundSystem.CreateEmitter(GetChime(growing, isLocal), transform.position);
        }

        internal void Tick(float deltaTime, bool showBody)
        {
            if (!showBody)
                m_PendingEchoes = 0;
            foreach (var echo in m_Echoes)
            {
                if (echo == null || echo.Remaining <= 0f)
                    continue;
                echo.Remaining -= deltaTime;
                echo.Renderer.enabled = showBody && echo.Remaining > 0f;
                if (echo.Renderer.enabled)
                    SetOpacity(echo, Mathf.Clamp01(echo.Remaining / EchoLifetime));
            }

            if (!showBody || m_PendingEchoes == 0)
                return;
            m_TimeToNextEcho -= deltaTime;
            if (m_TimeToNextEcho > 0f)
                return;

            Capture();
            m_PendingEchoes--;
            m_TimeToNextEcho = EchoSpacing;
        }

        private void Capture()
        {
            if (m_Sources == null || m_Sources.Length == 0)
                return;
            if (!m_Material)
            {
                var shader = Resources.Load<Shader>("WizardResizeAfterimage");
                if (!shader)
                    return;
                m_Material = new Material(shader);
                m_Properties = new MaterialPropertyBlock();
                m_Samples = new Mesh[m_Sources.Length];
            }

            var echo = m_Echoes[m_EchoIndex] ??= CreateEcho();
            m_EchoIndex = (m_EchoIndex + 1) % EchoCount;
            var anchor = transform.position;
            m_CombinedParts.Clear();
            for (int i = 0; i < m_Sources.Length; i++)
            {
                var source = m_Sources[i];
                if (!source || !source.enabled || !source.gameObject.activeInHierarchy)
                    continue;

                m_Samples[i] ??= new Mesh();
                var sample = m_Samples[i];
                source.BakeMesh(sample);
                var matrix = Matrix4x4.TRS(source.transform.position - anchor,
                    source.transform.rotation, Vector3.one);
                for (int submesh = 0; submesh < sample.subMeshCount; submesh++)
                    m_CombinedParts.Add(new CombineInstance { mesh = sample, subMeshIndex = submesh, transform = matrix });
            }

            if (m_CombinedParts.Count == 0)
                return;
            echo.Mesh.Clear();
            echo.Mesh.CombineMeshes(m_CombinedParts.ToArray());
            echo.Renderer.transform.position = anchor;
            echo.Remaining = EchoLifetime;
            SetOpacity(echo, 1f);
            echo.Renderer.enabled = true;
        }

        private Echo CreateEcho()
        {
            var instance = new GameObject("Wizard Resize Echo");
            instance.layer = m_Layer;
            if (gameObject.scene.IsValid())
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(instance, gameObject.scene);
            var mesh = new Mesh { indexFormat = IndexFormat.UInt32 };
            instance.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = instance.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = m_Material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.enabled = false;
            return new Echo { Mesh = mesh, Renderer = renderer };
        }

        private void SetOpacity(Echo echo, float fraction)
        {
            var tint = Gold;
            tint.a *= fraction * fraction;
            m_Properties.SetColor(Tint, tint);
            echo.Renderer.SetPropertyBlock(m_Properties);
        }

        private static SoundDef GetChime(bool growing, bool isLocal)
        {
            int index = (growing ? 1 : 0) + (isLocal ? 2 : 0);
            if (Chimes[index])
                return Chimes[index];

            const int sampleRate = 24000;
            const float duration = 0.20f;
            var samples = new float[(int)(sampleRate * duration)];
            float phase = 0f;
            for (int i = 0; i < samples.Length; i++)
            {
                float t = i / (float)sampleRate;
                float fraction = t / duration;
                float frequency = growing ? Mathf.Lerp(450f, 930f, fraction) : Mathf.Lerp(930f, 450f, fraction);
                phase += 2f * Mathf.PI * frequency / sampleRate;
                float fade = Mathf.Min(1f, Mathf.Min(t, duration - t) / .005f) * Mathf.Exp(-4f * fraction);
                samples[i] = fade * (.38f * Mathf.Sin(phase) + .12f * Mathf.Sin(phase * 2.01f));
            }
            var clip = AudioClip.Create(growing ? "Wizard Grow Chime" : "Wizard Shrink Chime",
                samples.Length, 1, sampleRate, false);
            clip.SetData(samples, 0);
            var sound = ScriptableObject.CreateInstance<SoundDef>();
            sound.name = clip.name;
            sound.MixerGroup = SoundMixer.SoundMixerGroup.SFX;
            sound.Clips = new List<AudioClip> { clip };
            sound.RepeatInfo = new SoundDef.Repeat();
            sound.StartStopInfo = new SoundDef.StartStop();
            sound.PitchAndVolumeInfo = new SoundDef.PitchAndVolume { VolumeMin = -3f, VolumeMax = -3f };
            sound.DistanceInfo = new SoundDef.Distance { SpatialBlend = isLocal ? 0f : 1f, VolumeDistMax = 18f };
            sound.LowPassFilter = new SoundDef.Filter();
            sound.HighPassFilter = new SoundDef.Filter();
            sound.DistortionFilter = new SoundDef.Distortion();
            Chimes[index] = sound;
            return sound;
        }

        private void OnDestroy()
        {
            foreach (var echo in m_Echoes)
            {
                if (echo == null) continue;
                if (echo.Renderer) Destroy(echo.Renderer.gameObject);
                Destroy(echo.Mesh);
            }
            if (m_Samples != null)
                foreach (var sample in m_Samples)
                    if (sample) Destroy(sample);
            if (m_Material) Destroy(m_Material);
        }
    }
}
