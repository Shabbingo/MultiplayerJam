using System.Collections.Generic;
using UnityEngine;
using UnityEngine.VFX;

namespace Unity.MP_FPS
{
    internal sealed class CHATGPT_Spell_Bursts_
    {
        private const int MaxIdleEffects = 40;
        private const float RecycleAfter = 0.85f;
        private static readonly int SmokeGradient = Shader.PropertyToID("Smoke Gradient");
        private static readonly AnimationCurve s_BlastScale = new(
            new Keyframe(0f, .36f, 0f, 4.2f),
            new Keyframe(.18f, .85f, 1.25f, 1.25f),
            new Keyframe(.52f, 1f, 0f, 0f),
            new Keyframe(1f, .94f, -.12f, -.12f));
        private readonly List<(VisualEffect Effect, float Expires, float Spin, Vector3 Origin, Vector3 Drift, float Scale)> m_Active = new();
        private readonly List<(VisualEffectAsset Asset, float StartsAt, Vector3 Position, float Scale,
            float Spin, Vector3 Drift, Gradient Gradient)> m_Pending = new();
        private readonly Stack<VisualEffect> m_Idle = new();
        internal int ActiveCount => m_Active.Count + m_Pending.Count;

        internal void Play(VisualEffectAsset asset, Vector3 position, float scale, float spin = 0f,
            Vector3 drift = default, Gradient smokeGradient = null, float delay = 0f)
        {
            if (!asset || ActiveCount >= ParticleCullingSettings.Limits.Bursts)
                return;

            if (delay > 0f)
            {
                m_Pending.Add((asset, Time.unscaledTime + delay, position, scale, spin, drift, smokeGradient));
                return;
            }

            Spawn(asset, position, scale, spin, drift, smokeGradient);
        }

        private void Spawn(VisualEffectAsset asset, Vector3 position, float scale, float spin, Vector3 drift,
            Gradient smokeGradient)
        {
            var effect = m_Idle.Count > 0 ? m_Idle.Pop() :
                new GameObject("CHATGPT_Spell_Burst_").AddComponent<VisualEffect>();
            effect.transform.SetPositionAndRotation(position, Quaternion.identity);
            effect.transform.localScale = Vector3.one * (drift.sqrMagnitude > 0f ? scale * s_BlastScale.Evaluate(0f) : scale);
            effect.visualEffectAsset = asset;
            if (effect.HasGradient(SmokeGradient))
            {
                if (smokeGradient != null)
                    effect.SetGradient(SmokeGradient, smokeGradient);
                else
                    effect.ResetOverride(SmokeGradient);
            }
            effect.gameObject.SetActive(true);
            effect.Reinit();
            m_Active.Add((effect, Time.unscaledTime + RecycleAfter, spin, position, drift, scale));
        }

        internal void Tick()
        {
            float now = Time.unscaledTime;
            for (int index = m_Active.Count - 1; index >= 0; index--)
            {
                var current = m_Active[index];
                if (current.Expires > now)
                {
                    if (current.Drift.sqrMagnitude > 0f)
                    {
                        float age = now - (current.Expires - RecycleAfter);
                        float progress = Mathf.Clamp01(age / .72f);
                        float amount = 1f - (1f - progress) * (1f - progress) * (1f - progress);
                        current.Effect.transform.position = current.Origin + current.Drift * amount;
                        current.Effect.transform.localScale = Vector3.one *
                            (current.Scale * s_BlastScale.Evaluate(progress));
                    }
                    if (current.Spin != 0f && Camera.main is { } camera)
                        current.Effect.transform.Rotate(camera.transform.forward,
                            current.Spin * Time.unscaledDeltaTime, Space.World);
                    continue;
                }

                if (m_Idle.Count < MaxIdleEffects)
                {
                    current.Effect.gameObject.SetActive(false);
                    m_Idle.Push(current.Effect);
                }
                else
                {
                    Object.Destroy(current.Effect.gameObject);
                }
                m_Active.RemoveAt(index);
            }

            for (int index = m_Pending.Count - 1; index >= 0; index--)
            {
                var pending = m_Pending[index];
                if (pending.StartsAt > now)
                    continue;
                m_Pending.RemoveAt(index);
                // Reserved layers finish even if the player lowers the budget in the meantime.
                Spawn(pending.Asset, pending.Position, pending.Scale, pending.Spin, pending.Drift, pending.Gradient);
            }
        }

        internal void Dispose()
        {
            foreach (var current in m_Active)
                if (current.Effect) Object.Destroy(current.Effect.gameObject);
            foreach (var effect in m_Idle)
                if (effect) Object.Destroy(effect.gameObject);
            m_Active.Clear();
            m_Pending.Clear();
            m_Idle.Clear();
        }
    }
}
