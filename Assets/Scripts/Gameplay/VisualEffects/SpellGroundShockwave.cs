using UnityEngine;

namespace Unity.MP_FPS
{
    [RequireComponent(typeof(ParticleSystem))]
    internal sealed class SpellGroundShockwave : MonoBehaviour
    {
        [SerializeField] private ParticleSystem m_Shell;

        private readonly ParticleSystem.Particle[] m_Particles = new ParticleSystem.Particle[1];
        private ParticleSystem m_Dust;
        private static readonly float[] ContactBands = { 0.14f, 0.42f, 0.70f, 0.94f };
        private int m_NextBand;
        private Vector3 m_FloorPoint;
        private Vector3 m_FloorNormal;
        private bool m_ProbedGround;

        private void Awake()
        {
            m_Dust = GetComponent<ParticleSystem>();
            if (m_Shell == null)
                enabled = false;
        }

        private void LateUpdate()
        {
            if (m_Shell.GetParticles(m_Particles) == 0)
                return;

            Vector3 centre = m_Shell.transform.position;
            float scale = Mathf.Abs(m_Shell.transform.lossyScale.x);
            float maximumRadius = m_Shell.main.startSize.constant * scale * 0.5f;
            if (!m_ProbedGround)
            {
                m_ProbedGround = true;
                const float ProbeHeight = 0.12f;
                if (!UnityEngine.Physics.Raycast(centre + Vector3.up * ProbeHeight, Vector3.down,
                        out var hit, maximumRadius + ProbeHeight,
                        LayerMask.GetMask("Ground", "Default"), QueryTriggerInteraction.Ignore))
                {
                    enabled = false;
                    return;
                }

                m_FloorNormal = hit.normal;
                m_FloorPoint = centre - m_FloorNormal * Vector3.Dot(centre - hit.point, m_FloorNormal);
            }

            var particle = m_Particles[0];
            float radius = particle.GetCurrentSize(m_Shell) * scale * 0.5f;
            float height = Vector3.Dot(centre - m_FloorPoint, m_FloorNormal);
            float groundRadius = RadiusOnGround(radius, height);
            float maxGroundRadius = RadiusOnGround(maximumRadius, height);
            if (maxGroundRadius <= 0.035f)
                return;

            while (m_NextBand < ContactBands.Length &&
                groundRadius >= maxGroundRadius * ContactBands[m_NextBand])
            {
                EmitDustBand(maxGroundRadius * ContactBands[m_NextBand], maximumRadius, m_NextBand);
                m_NextBand++;
            }
        }

        private void EmitDustBand(float radius, float blastRadius, int band)
        {
            if (!m_Dust.isPlaying)
                m_Dust.Play(false);
            Vector3 tangent = Vector3.ProjectOnPlane(Vector3.forward, m_FloorNormal).normalized;
            if (tangent.sqrMagnitude < 0.01f)
                tangent = Vector3.Cross(m_FloorNormal, Vector3.right).normalized;
            Vector3 bitangent = Vector3.Cross(m_FloorNormal, tangent);
            int count = 7 + band * 3;
            float scale = Mathf.Min(blastRadius, 3.5f);
            for (int i = 0; i < count; i++)
            {
                float variation = Mathf.PerlinNoise(i * 0.59f, band * 0.81f);
                float angle = (i + variation * 0.8f + band * 0.43f) * Mathf.PI * 2f / count;
                Vector3 outward = tangent * Mathf.Cos(angle) + bitangent * Mathf.Sin(angle);
                m_Dust.Emit(new ParticleSystem.EmitParams
                {
                    position = m_FloorPoint + outward * radius + m_FloorNormal * (0.04f + 0.025f * variation),
                    velocity = outward * (scale * (0.21f + variation * 0.24f)) +
                        m_FloorNormal * (scale * (0.07f + variation * 0.11f)),
                    startSize = scale * (0.11f + variation * 0.15f),
                    startLifetime = 0.28f + variation * 0.24f,
                    rotation = variation * 360f,
                    applyShapeToPosition = false
                }, 1);
            }
        }

        internal static float RadiusOnGround(float sphereRadius, float height) =>
            Mathf.Sqrt(Mathf.Max(0f, sphereRadius * sphereRadius - height * height));
    }
}
