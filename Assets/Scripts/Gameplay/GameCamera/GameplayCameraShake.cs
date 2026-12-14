using UnityEngine;

namespace Unity.MP_FPS
{
    [DisallowMultipleComponent]
    internal sealed class GameplayCameraShake : MonoBehaviour
    {
        private const int MaxImpulses = 8;
        private const float MaxTravel = 0.15f;
        private const float MaxAngle = 2.4f;

        private struct Impulse
        {
            public Vector3 Direction;
            public float Strength;
            public float Duration;
            public float Age;
        }

        private static GameplayCameraShake s_Active;
        private readonly Impulse[] m_Impulses = new Impulse[MaxImpulses];

        private void OnEnable() => s_Active = this;

        private void OnDisable()
        {
            if (s_Active == this)
                s_Active = null;
            System.Array.Clear(m_Impulses, 0, m_Impulses.Length);
        }

        internal static void Blast(Vector3 origin, float range, float strength) =>
            s_Active?.AddImpulse(origin, range, strength, 0.32f, false);

        internal static void LargeFootstep(Vector3 origin) =>
            s_Active?.AddImpulse(origin, 8f, 0.17f, 0.17f, true);

        private void AddImpulse(Vector3 origin, float range, float strength, float duration, bool footstep)
        {
            var settings = GameSettings.Instance;
            if (settings == null || settings.MenuOwnsPointer || settings.CameraShakeIntensity <= 0f || range <= 0f)
                return;

            Transform anchor = transform.parent;
            Vector3 away = anchor.position - origin;
            float distance = away.magnitude;
            if (distance >= range)
                return;

            Vector3 direction = distance > 0.06f ? away / distance : Vector3.up;
            if (footstep)
                direction = (Vector3.up + direction * 0.28f).normalized;

            float falloff = 1f - Mathf.SmoothStep(0f, 1f, distance / range);
            float candidateStrength = strength * falloff;
            int weakest = 0;
            float weakestLevel = float.PositiveInfinity;
            for (int i = 0; i < m_Impulses.Length; i++)
            {
                ref var impulse = ref m_Impulses[i];
                float level = impulse.Duration > impulse.Age
                    ? impulse.Strength * (1f - impulse.Age / impulse.Duration)
                    : 0f;
                if (level >= weakestLevel)
                    continue;

                weakest = i;
                weakestLevel = level;
            }

            if (candidateStrength > weakestLevel)
            {
                m_Impulses[weakest] = new Impulse
                {
                    Direction = direction,
                    Strength = candidateStrength,
                    Duration = duration
                };
            }
        }

        internal void Sample(Transform anchor, float dt, out Vector3 offset, out Quaternion rotation)
        {
            offset = Vector3.zero;
            rotation = Quaternion.identity;
            var settings = GameSettings.Instance;
            if (settings == null || settings.MenuOwnsPointer || settings.CameraShakeIntensity <= 0f)
            {
                System.Array.Clear(m_Impulses, 0, m_Impulses.Length);
                return;
            }

            Vector3 motion = Vector3.zero;
            for (int i = 0; i < m_Impulses.Length; i++)
            {
                ref var impulse = ref m_Impulses[i];
                if (impulse.Age >= impulse.Duration)
                    continue;

                float t = impulse.Age / impulse.Duration;
                float decay = (1f - t) * (1f - t);
                float attack = Mathf.Lerp(0.76f, 1f, Mathf.Clamp01(t * 20f));
                float rebound = Mathf.Cos(t * Mathf.PI * 3.5f);
                motion += impulse.Direction * (impulse.Strength * attack * rebound * decay);
                impulse.Age += dt;
            }

            motion = Vector3.ClampMagnitude(motion, 1f) * settings.CameraShakeIntensity;
            offset = motion * MaxTravel;
            Vector3 local = anchor.InverseTransformDirection(motion);
            rotation = Quaternion.Euler(
                Mathf.Clamp(-local.y + local.z * 0.4f, -1f, 1f) * MaxAngle,
                local.x * MaxAngle,
                -local.x * MaxAngle * 0.56f);
        }
    }
}
