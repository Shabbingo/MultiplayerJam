using System.Collections.Generic;
using Unity.Mathematics;
using Unity.NetCode;
using UnityEngine;

namespace Unity.MP_FPS
{
    public enum OrbitalPortalPhase : byte { Placed, Opening, Closed, ScorchedEarth }

    public struct OrbitalPortalViewRpc : IRpcCommand
    {
        public int Id;
        public float3 Center;
        public float3 Strike;
        public float Radius;
        public float Size;
        public float OpeningTime;
        public OrbitalPortalPhase Phase;
        public bool Frost;
    }

    internal sealed class OrbitalPortalVisuals
    {
        private sealed class Portal
        {
            public LineRenderer OpeningRing;
            public LineRenderer StrikeRing;
            public MeshRenderer Seal;
            public ParticleSystem EdgeParticles;
            public float Size;
            public float Duration;
            public float Age;
            public bool Shrinking;
        }

        private const int RingSegments = 48;
        private static readonly int StageEnergy = Shader.PropertyToID("_StageEnergy");
        private static readonly Color s_PortalColor = new(0.79f, 0.56f, 1f);
        private static readonly Color s_WarningColor = new(0.47f, 0.19f, 0.83f);
        private readonly Dictionary<int, Portal> m_Portals = new();
        private Material m_LineMaterial;
        private Mesh m_SealMesh;
        private MaterialPropertyBlock m_SealProperties;

        public void Apply(in OrbitalPortalViewRpc message, Material orbitalRune, Material scorchedRing,
            Material edgeMaterial)
        {
            if (message.Phase == OrbitalPortalPhase.Closed)
            {
                if (m_Portals.Remove(message.Id, out var closed))
                    DestroyPortal(closed);
                return;
            }

            if (m_LineMaterial == null)
            {
                var shader = Shader.Find("Sprites/Default");
                if (shader == null)
                    return;
                m_LineMaterial = new Material(shader) { name = "Orbital Barrage Rings" };
            }

            if (!m_Portals.TryGetValue(message.Id, out var portal))
            {
                portal = new Portal
                {
                    OpeningRing = message.Phase == OrbitalPortalPhase.ScorchedEarth ? null :
                        CreateRing("Orbital Portal", message.Center, s_PortalColor, 0.12f),
                    StrikeRing = message.Phase == OrbitalPortalPhase.ScorchedEarth
                        ? CreateRing("Scorched Earth", message.Strike, message.Frost
                            ? new Color(.20f, .73f, 1f, .40f) : new Color(1f, .36f, .08f, .40f), .06f)
                        : CreateRing("Orbital Warning", message.Strike, s_WarningColor, 0.13f),
                    Size = message.Size
                };
                bool scorched = message.Phase == OrbitalPortalPhase.ScorchedEarth;
                portal.Seal = CreateSeal(scorched ? portal.StrikeRing.transform : portal.OpeningRing.transform,
                    scorched ? scorchedRing : orbitalRune);
                if (edgeMaterial)
                    portal.EdgeParticles = CHATGPT_Element_Particles_.CreateEdge(
                        portal.StrikeRing.transform, edgeMaterial, message.Radius, scorched);
                m_Portals.Add(message.Id, portal);
                SetRadius(portal.StrikeRing, message.Radius);
                if (message.Phase == OrbitalPortalPhase.ScorchedEarth)
                {
                    portal.Shrinking = true;
                    portal.Duration = message.OpeningTime;
                    portal.Size = message.Radius;
                    SizeSeal(portal, message.Radius);
                    SetSealEnergy(portal, 0.55f);
                }
                else
                {
                    SetRadius(portal.OpeningRing, message.Size * 0.075f);
                    SizeSeal(portal, message.Size * 0.075f);
                    SetSealEnergy(portal, 0.55f);
                }
            }

            if (message.Phase == OrbitalPortalPhase.Opening)
            {
                portal.Duration = message.OpeningTime;
                portal.Age = 0f;
                UpdateOpening(portal, portal.Duration <= 0f ? 1f : 0f);
            }
        }

        public void Tick(float deltaTime)
        {
            foreach (Portal portal in m_Portals.Values)
            {
                if (portal.Seal != null && !portal.Shrinking)
                    portal.Seal.transform.Rotate(Vector3.up, 38f * deltaTime, Space.Self);
                if (portal.Age >= portal.Duration)
                    continue;
                portal.Age = Mathf.Min(portal.Age + deltaTime, portal.Duration);
                if (portal.Shrinking)
                {
                    float radius = portal.Size * (1f - portal.Age / portal.Duration);
                    SetRadius(portal.StrikeRing, radius);
                    SizeSeal(portal, radius);
                    // Keep the complete damage footprint visible while the fissures charge and flare.
                    if (portal.Age <= 0.3f + deltaTime)
                    {
                        float charge = Mathf.InverseLerp(0f, 0.09f, portal.Age);
                        float settle = Mathf.InverseLerp(0.09f, 0.3f, portal.Age);
                        SetSealEnergy(portal, Mathf.Lerp(0.55f + charge * 1.2f, 1f, settle));
                    }
                    if (portal.EdgeParticles)
                    {
                        var shape = portal.EdgeParticles.shape;
                        shape.radius = Mathf.Max(0.01f, radius);
                        var emission = portal.EdgeParticles.emission;
                        emission.rateOverTime = Mathf.Min(26f, radius * 8f);
                    }
                    portal.StrikeRing.enabled = portal.Age < portal.Duration;
                    continue;
                }

                UpdateOpening(portal, portal.Age / portal.Duration);
            }
        }

        public void Dispose()
        {
            foreach (Portal portal in m_Portals.Values)
                DestroyPortal(portal);
            m_Portals.Clear();
            if (m_LineMaterial != null)
                Object.Destroy(m_LineMaterial);
            if (m_SealMesh != null)
                Object.Destroy(m_SealMesh);
        }

        private void UpdateOpening(Portal portal, float progress)
        {
            float open = Mathf.SmoothStep(0.15f, 0.72f, Mathf.InverseLerp(0f, 0.78f, progress));
            open += 0.28f * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.78f, 1f, progress));
            float radius = portal.Size * 0.5f * open;
            SetRadius(portal.OpeningRing, radius);
            SizeSeal(portal, radius);
            float charge = Mathf.SmoothStep(0f, 1f, progress);
            Color warning = Color.Lerp(s_WarningColor, s_PortalColor, charge * 0.45f);
            portal.StrikeRing.startColor = portal.StrikeRing.endColor = warning;
            SetSealEnergy(portal, Mathf.Lerp(0.55f, 1.6f, charge));
        }

        private void SetSealEnergy(Portal portal, float energy)
        {
            if (!portal.Seal)
                return;
            m_SealProperties ??= new MaterialPropertyBlock();
            portal.Seal.GetPropertyBlock(m_SealProperties);
            m_SealProperties.SetFloat(StageEnergy, energy);
            portal.Seal.SetPropertyBlock(m_SealProperties);
        }

        private MeshRenderer CreateSeal(Transform parent, Material material)
        {
            if (material == null)
                return null;

            if (m_SealMesh == null)
            {
                m_SealMesh = new Mesh { name = "CHATGPT_Spell_Seal_" };
                m_SealMesh.vertices = new[]
                {
                    new Vector3(-0.5f, 0f, -0.5f), new Vector3(0.5f, 0f, -0.5f),
                    new Vector3(0.5f, 0f, 0.5f), new Vector3(-0.5f, 0f, 0.5f)
                };
                m_SealMesh.uv = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up };
                m_SealMesh.colors = new[] { Color.white, Color.white, Color.white, Color.white };
                m_SealMesh.triangles = new[] { 0, 2, 1, 0, 3, 2 };
                m_SealMesh.RecalculateBounds();
            }

            var seal = new GameObject("CHATGPT_Spell_Seal_");
            seal.transform.SetParent(parent, false);
            seal.AddComponent<MeshFilter>().sharedMesh = m_SealMesh;
            var renderer = seal.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            return renderer;
        }

        private static void SizeSeal(Portal portal, float radius)
        {
            if (portal.Seal != null)
                portal.Seal.transform.localScale = Vector3.one * (radius * 2.6f);
        }

        private static void DestroyPortal(Portal portal)
        {
            if (portal.OpeningRing != null)
                Object.Destroy(portal.OpeningRing.gameObject);
            Object.Destroy(portal.StrikeRing.gameObject);
        }

        private LineRenderer CreateRing(string name, Vector3 center, Color color, float width)
        {
            var ring = new GameObject(name).AddComponent<LineRenderer>();
            ring.transform.position = center;
            ring.sharedMaterial = m_LineMaterial;
            ring.useWorldSpace = false;
            ring.loop = true;
            ring.positionCount = RingSegments;
            ring.widthMultiplier = width;
            ring.startColor = ring.endColor = color;
            ring.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            ring.receiveShadows = false;
            return ring;
        }

        private static void SetRadius(LineRenderer ring, float radius)
        {
            for (int index = 0; index < RingSegments; index++)
            {
                float angle = index * (Mathf.PI * 2f / RingSegments);
                ring.SetPosition(index, new Vector3(Mathf.Cos(angle) * radius, 0f, Mathf.Sin(angle) * radius));
            }
        }
    }
}
