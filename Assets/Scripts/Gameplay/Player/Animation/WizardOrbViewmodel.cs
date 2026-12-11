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
        private bool m_PrimaryReleasePrepared;

        internal bool CanSampleRelease => m_Animator && m_Animator.isActiveAndEnabled &&
            m_ActionLayer >= 0 && m_Casts != null && m_Casts.Length > 0;

        private void Awake()
        {
            m_Animator = GetComponent<Animator>();
            m_ActionLayer = m_Animator.GetLayerIndex(ActionLayer);
        }

        public void PlayCast()
        {
            PlayReleasePose(false);
        }

        internal void PreparePrimaryRelease()
        {
            PlayReleasePose(true);
            m_PrimaryReleasePrepared = true;
        }

        internal void ConfirmPrimaryRelease()
        {
            if (!m_PrimaryReleasePrepared)
                PlayCast();
            m_PrimaryReleasePrepared = false;
        }

        private void PlayReleasePose(bool sampleImmediately)
        {
            if (!CanSampleRelease)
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

            var cast = m_Casts[index];
            m_Animator.Play(cast.State, m_ActionLayer, cast.Release);
            if (sampleImmediately)
                m_Animator.Update(0f);
            m_PreviousCast = index;
        }
    }
}
