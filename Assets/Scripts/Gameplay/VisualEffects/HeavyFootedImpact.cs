using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Unity.MP_FPS
{
    internal sealed class HeavyFootedImpact : MonoBehaviour
    {
        private const float WaveDuration = 0.42f;
        private const float ImpactDuration = 1.65f;
        private const int RingSegments = 48;
        internal static int GroundMask => LayerMask.GetMask("Ground", "Default");

        private static readonly Color Ember = new(1f, 0.34f, 0.10f, 0.84f);
        private static readonly Color Crest = new(1f, 0.72f, 0.39f, 0.86f);
        private int m_FadeProperty;
        private int m_SeedProperty;

        private readonly List<Vector3> m_Vertices = new(768);
        private readonly List<Color> m_Colors = new(768);
        private readonly List<int> m_Triangles = new(1152);
        private readonly Vector3[] m_RingDirections = new Vector3[RingSegments + 1];
        private Material m_Surface;
        private Material m_Decal;
        private Mesh m_Cracks;
        private Mesh m_Wave;
        private MeshRenderer m_CrackRenderer;
        private MaterialPropertyBlock m_Properties;
        private ParticleSystem m_Dust;
        private float m_Age;
        private float m_Radius;

        internal void Initialize(Shader surface, Shader decal, Material dust)
        {
            m_FadeProperty = Shader.PropertyToID("_Fade");
            m_SeedProperty = Shader.PropertyToID("_Seed");
            m_Surface = new Material(surface);
            m_Decal = new Material(decal);
            m_Cracks = CreateSurface("Projected fissures", m_Decal, out m_CrackRenderer);
            BuildProjectionVolume(m_Cracks);
            m_Wave = CreateSurface("Ground shockwave", m_Surface, out _);
            m_Wave.MarkDynamic();
            m_Properties = new MaterialPropertyBlock();
            m_Dust = CreateDust(dust);
            for (int i = 0; i <= RingSegments; i++)
            {
                float angle = i * (2f * Mathf.PI / RingSegments);
                m_RingDirections[i] = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
            }

            gameObject.SetActive(false);
        }

        internal void Play(Vector3 position, Vector3 normal, float radius)
        {
            transform.SetPositionAndRotation(position,
                Quaternion.FromToRotation(Vector3.up, normal));
            m_Radius = Mathf.Max(0.5f, radius);
            m_Age = 0f;
            gameObject.SetActive(true);

            m_CrackRenderer.transform.localScale = Vector3.one * m_Radius;
            m_Properties.SetFloat(m_SeedProperty, Mathf.Repeat(position.x * 1.91f + position.z * 2.31f, Mathf.PI * 2f));
            UpdateWave();
            UpdateCrackFade();
            EmitDust();
        }

        private void Update()
        {
            m_Age += Time.deltaTime;
            if (m_Age >= ImpactDuration)
            {
                gameObject.SetActive(false);
                return;
            }

            if (m_Age < WaveDuration)
                UpdateWave();
            else if (m_Wave.vertexCount > 0)
                m_Wave.Clear();

            UpdateCrackFade();
        }

        private void UpdateCrackFade()
        {
            m_Properties.SetFloat(m_FadeProperty, 1f - Mathf.InverseLerp(0.80f, ImpactDuration, m_Age));
            m_CrackRenderer.SetPropertyBlock(m_Properties);
        }

        private static void BuildProjectionVolume(Mesh mesh)
        {
            mesh.vertices = new Vector3[]
            {
                new(-1, -1, -1), new(1, -1, -1), new(1, 1, -1), new(-1, 1, -1),
                new(-1, -1, 1), new(1, -1, 1), new(1, 1, 1), new(-1, 1, 1)
            };
            mesh.triangles = new[]
            {
                0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7,
                0, 4, 7, 0, 7, 3, 1, 2, 6, 1, 6, 5,
                0, 1, 5, 0, 5, 4, 3, 7, 6, 3, 6, 2
            };
        }

        private void UpdateWave()
        {
            ClearGeometry();
            float progress = Mathf.Clamp01(m_Age / WaveDuration);
            float expansion = 1f - Mathf.Pow(1f - progress, 2f);
            float range = Mathf.Lerp(0.2f, m_Radius, expansion);
            AddRing(range, Mathf.Lerp(0.27f, 0.13f, progress), 0.08f, 1f - progress);
            AddRing(range * 0.78f, 0.16f, 0.12f, (1f - progress) * 0.36f);
            ApplyGeometry(m_Wave);
        }

        private void AddRing(float radius, float width, float height, float opacity)
        {
            Color crest = Crest;
            crest.a *= opacity;
            Color edge = new(Ember.r, Ember.g, Ember.b, 0f);
            Vector3 lift = Vector3.up * height;
            for (int i = 0; i < RingSegments; i++)
            {
                Vector3 a = m_RingDirections[i];
                Vector3 b = m_RingDirections[i + 1];
                float inner = Mathf.Max(0f, radius - width);
                float outer = radius + width * 0.45f;
                AddQuad(a * inner + lift, b * inner + lift, b * radius + lift, a * radius + lift,
                    edge, edge, crest, crest);
                AddQuad(a * radius + lift, b * radius + lift, b * outer + lift, a * outer + lift,
                    crest, crest, edge, edge);
            }
        }

        private void EmitDust()
        {
            if (!m_Dust)
                return;

            m_Dust.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
            m_Dust.Play(false);
            var variation = new System.Random(transform.position.GetHashCode());
            for (int i = 0; i < 42; i++)
            {
                float angle = (float)variation.NextDouble() * Mathf.PI * 2f;
                float weight = (float)variation.NextDouble();
                Vector3 outward = transform.TransformDirection(
                    new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)));
                bool grit = i < 18;
                float speed = Mathf.Min(m_Radius, 6f);
                m_Dust.Emit(new ParticleSystem.EmitParams
                {
                    position = transform.position + outward * (weight * 0.52f) + transform.up * 0.09f,
                    velocity = outward * (speed * (0.55f + weight)) +
                               transform.up * (grit ? 2.5f + weight * 2.4f : 0.5f + weight),
                    startLifetime = grit ? 0.29f + weight * 0.22f : 0.45f + weight * 0.39f,
                    startSize = grit ? 0.085f + weight * 0.07f : 0.39f + weight * 0.62f,
                    startColor = grit ? new Color(1f, 0.47f, 0.16f, 0.93f) :
                        new Color(0.65f, 0.41f, 0.29f, 0.63f),
                    rotation = weight * 360f
                }, 1);
            }
        }

        private ParticleSystem CreateDust(Material dust)
        {
            if (!dust)
                return null;

            var particles = new GameObject("Dust and airborne embers");
            particles.transform.SetParent(transform, false);
            var system = particles.AddComponent<ParticleSystem>();
            system.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            var main = system.main;
            main.loop = false;
            main.playOnAwake = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.gravityModifier = 0.61f;
            main.maxParticles = 48;
            var emission = system.emission;
            emission.enabled = false;
            var shape = system.shape;
            shape.enabled = false;
            var fade = system.colorOverLifetime;
            fade.enabled = true;
            var gradient = new Gradient();
            gradient.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[] { new GradientAlphaKey(0.83f, 0f), new GradientAlphaKey(1f, 0.18f), new GradientAlphaKey(0f, 1f) });
            fade.color = gradient;

            var renderer = particles.GetComponent<ParticleSystemRenderer>();
            renderer.sharedMaterial = dust;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            return system;
        }

        private Mesh CreateSurface(string label, Material material, out MeshRenderer renderer)
        {
            var surface = new GameObject(label);
            surface.transform.SetParent(transform, false);
            var mesh = new Mesh { name = label };
            surface.AddComponent<MeshFilter>().sharedMesh = mesh;
            renderer = surface.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return mesh;
        }

        private void ClearGeometry()
        {
            m_Vertices.Clear();
            m_Colors.Clear();
            m_Triangles.Clear();
        }

        private void AddQuad(Vector3 a, Vector3 b, Vector3 c, Vector3 d,
            Color colorA, Color colorB, Color colorC, Color colorD)
        {
            int first = m_Vertices.Count;
            m_Vertices.Add(a); m_Vertices.Add(b); m_Vertices.Add(c); m_Vertices.Add(d);
            m_Colors.Add(colorA); m_Colors.Add(colorB); m_Colors.Add(colorC); m_Colors.Add(colorD);
            m_Triangles.Add(first); m_Triangles.Add(first + 1); m_Triangles.Add(first + 2);
            m_Triangles.Add(first); m_Triangles.Add(first + 2); m_Triangles.Add(first + 3);
        }

        private void ApplyGeometry(Mesh mesh)
        {
            mesh.Clear();
            mesh.SetVertices(m_Vertices);
            mesh.SetColors(m_Colors);
            mesh.SetTriangles(m_Triangles, 0);
        }

        private void OnDestroy()
        {
            Destroy(m_Surface);
            Destroy(m_Decal);
            Destroy(m_Cracks);
            Destroy(m_Wave);
        }
    }
}
