using System;
using UnityEngine;

namespace Unity.MP_FPS
{
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Animator))]
    public sealed class WizardOrbViewmodel : MonoBehaviour
    {
        public const string ActionLayer = "Orb Arm Action";

        [Serializable]
        private struct Cast
        {
            public string State;
            [Range(0f, 1f)] public float Release;
        }

        [SerializeField] private Cast[] m_Casts;

        private Animator m_Animator;
        private int m_ActionLayer;
        private int m_PreviousCast = -1;

        private void Awake()
        {
            m_Animator = GetComponent<Animator>();
            m_ActionLayer = m_Animator.GetLayerIndex(ActionLayer);
        }

        public void PlayCast()
        {
            if (!m_Animator || m_ActionLayer < 0 || m_Casts == null || m_Casts.Length == 0)
                return;

            int index;
            if (m_Casts.Length > 1 && m_PreviousCast >= 0)
            {
                index = UnityEngine.Random.Range(0, m_Casts.Length - 1);
                if (index >= m_PreviousCast)
                    index++;
            }
            else
            {
                index = UnityEngine.Random.Range(0, m_Casts.Length);
            }

            // The accepted shot launches immediately. Enter on the authored
            // release pose so the hand, muzzle flash and projectile agree.
            var cast = m_Casts[index];
            m_Animator.Play(cast.State, m_ActionLayer, cast.Release);
            m_PreviousCast = index;
        }
    }
}
