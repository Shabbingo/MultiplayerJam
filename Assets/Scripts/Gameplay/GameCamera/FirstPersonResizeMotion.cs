using UnityEngine;

namespace Unity.MP_FPS
{
    internal struct FirstPersonResizeMotion
    {
        private const float ShrinkDuration = 0.13f;
        private const float GrowDuration = 0.24f;
        private const float HandSettleTime = 0.07f;

        private bool m_Initialized;
        private float m_Size;
        private float m_EyeHeight;
        private float m_StartOffset;
        private float m_Elapsed;
        private float m_Duration;
        private bool m_Growing;

        internal float Advance(float size, float eyeHeight, float deltaTime, out Vector3 handOffset)
        {
            if (m_Initialized && !Mathf.Approximately(size, m_Size))
            {
                // Preserve the height already being shown if the player reverses a resize mid-transition.
                m_StartOffset = m_EyeHeight - eyeHeight + GetEyeOffset();
                m_Growing = size > m_Size;
                m_Duration = m_Growing ? GrowDuration : ShrinkDuration;
                m_Elapsed = 0f;
            }

            m_Initialized = true;
            m_Size = size;
            m_EyeHeight = eyeHeight;
            handOffset = Vector3.zero;

            if (m_Duration <= 0f)
                return 0f;

            float eyeOffset = GetEyeOffset();
            float handProgress = Mathf.Clamp01(m_Elapsed / (m_Duration + HandSettleTime));
            float handWeight = Mathf.Sin(Mathf.PI * handProgress);
            Vector3 handPose = m_Growing
                ? new Vector3(0f, -0.046f, -0.021f)
                : new Vector3(0f, -0.017f, -0.030f);
            handOffset = handPose * handWeight;
            m_Elapsed += deltaTime;
            if (m_Elapsed > m_Duration + HandSettleTime)
                m_Duration = 0f;

            return eyeOffset;
        }

        private float GetEyeOffset()
        {
            if (m_Duration <= 0f)
                return 0f;

            float progress = Mathf.Clamp01(m_Elapsed / m_Duration);
            float remaining = 1f - progress;
            float weight = m_Growing
                ? 1f - Mathf.SmoothStep(0f, 1f, progress)
                : remaining * remaining;
            return m_StartOffset * weight;
        }
    }
}
