using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.VFX;

namespace Unity.MP_FPS
{
    [System.Serializable]
    internal sealed class DefaultSpellTraceSettings
    {
        [Min(0.05f), Tooltip("Seconds for the trace to dissolve after the projectile disappears.")]
        public float FadeTime = 1.5f;

        [Tooltip("Width in world metres. The left end is the caster and the right end is the projectile.")]
        public AnimationCurve Width = new(new Keyframe(0f, 0.15f),
            new Keyframe(0.65f, 0.32f), new Keyframe(1f, 0.42f));

        [Tooltip("Colour and opacity along the ribbon, from the caster on the left to the projectile on the right.")]
        public Gradient Colours = CreateDefaultColours();

        [Range(0f, 3f), Tooltip("Strength of the halo, flickering strands, and HDR brightness around the core.")]
        public float Glow = 1f;

        private static Gradient CreateDefaultColours()
        {
            var gradient = new Gradient();
            gradient.SetKeys(
                new[] { new GradientColorKey(new Color(0.68f, 0.34f, 1f), 0f),
                    new GradientColorKey(new Color(0.22f, 0.84f, 1f), 0.68f),
                    new GradientColorKey(new Color(0.67f, 0.96f, 1f), 1f) },
                new[] { new GradientAlphaKey(0.70f, 0f), new GradientAlphaKey(1f, 1f) });
            return gradient;
        }
    }

    [DefaultExecutionOrder(200)]
    internal sealed class DefaultSpellTrace : MonoBehaviour
    {
        private const int MaxPoints = 160;
        private const int MaxIdleTraces = 48;
        private const float MinimumStep = 0.10f;
        private static readonly int FadeProperty = Shader.PropertyToID("_TraceOpacity");
        private static readonly int DissolveProperty = Shader.PropertyToID("_TailDissolve");
        private static readonly Stack<DefaultSpellTrace> Pool = new();
        private static readonly int GlowProperty = Shader.PropertyToID("_TraceGlow");
        private static readonly int ImpactEnergyProperty = Shader.PropertyToID("_ImpactEnergy");
        private static readonly int AccentAProperty = Shader.PropertyToID("_AccentA");
        private static readonly int AccentMixProperty = Shader.PropertyToID("_AccentMix");
        private static readonly int TraceShapeProperty = Shader.PropertyToID("_TraceShape");
        private static readonly int TraceDetailProperty = Shader.PropertyToID("_TraceDetail");
        private static readonly int AirburstFragmentsProperty = Shader.PropertyToID("_AirburstFragments");
        private static readonly int TraceSignatureProperty = Shader.PropertyToID("_TraceSignature");
        private static readonly Dictionary<Shader, Material> Materials = new();

        private static readonly Dictionary<Unity.Entities.Hash128, DefaultSpellTrace> TracesByProjectile = new();

        private Unity.Entities.Hash128 m_ProjectileGuid;
        private LineRenderer m_Line;
        private MaterialPropertyBlock m_Properties;
        private Transform m_Head;
        private Projectile m_Projectile;
        private Vector3 m_LastAnchor;
        private float m_StoppedAt;
        private float m_FadeTime;
        private float m_LaunchedAt;
        private float m_ImpactAt;
        private float m_BaseGlow;
        private float m_Glow;
        private bool m_FuseCue;
        private bool m_Following;
        private static int s_ActiveIonWakes;
        private VisualEffectAsset[] m_IonWakeAssets;
        private VisualEffect m_IonWake;
        private ParticleSystem[] m_ElementParticles;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetPool()
        {
            Pool.Clear();
            s_ActiveIonWakes = 0;
            TracesByProjectile.Clear();
            foreach (var material in Materials.Values)
                if (material) Destroy(material);
            Materials.Clear();
        }

        internal static DefaultSpellTrace Follow(Shader shader, DefaultSpellTraceSettings settings, VisualEffectAsset[] ionWakes,
            Projectile projectile, Transform head, Vector3 origin, in SpellTraceStyle style)
        {
            if (!Materials.TryGetValue(shader, out var material) || !material)
            {
                material = new Material(shader) { name = "Default Spell Ribbon" };
                Materials[shader] = material;
            }

            DefaultSpellTrace trace = null;
            while (Pool.Count > 0 && !trace)
                trace = Pool.Pop();
            if (!trace)
            {
                var instance = new GameObject("Default Spell Trace");
                trace = instance.AddComponent<DefaultSpellTrace>();
                trace.Initialize();
            }

            trace.m_Line.sharedMaterial = material;
            trace.m_Line.widthCurve = settings.Width;
            trace.m_Line.colorGradient = settings.Colours;
            trace.m_FadeTime = Mathf.Max(0.05f, settings.FadeTime);
            trace.m_BaseGlow = Mathf.Clamp(settings.Glow, 0f, 3f);
            trace.m_Glow = -1f;
            trace.m_LaunchedAt = Time.unscaledTime;
            trace.m_ImpactAt = float.NegativeInfinity;
            trace.m_Head = head;
            trace.m_IonWakeAssets = ionWakes;
            trace.m_Projectile = projectile;
            trace.m_Following = true;
            trace.m_LastAnchor = origin;
            trace.m_Line.positionCount = 2;
            trace.m_Line.SetPosition(0, origin);
            trace.m_Line.SetPosition(1, origin);
            trace.SampleHead();
            trace.ApplyStyle(in style);
            trace.UpdateFlightGlow(0f);
            trace.SetFade(0f);
            trace.gameObject.SetActive(true);
            trace.UpdateIonWake(in style);
            trace.UpdateElementParticles(style.ElementParticles);
            return trace;
        }

        internal void ApplyStyle(in SpellTraceStyle style)
        {
            m_FuseCue = style.FuseCue;
            m_Properties.SetColor(AccentAProperty, style.Primary);
            m_Properties.SetVector(AccentMixProperty, new Vector4(style.HasAccent ? 1f : 0f, style.Intensity, 0f, 0f));
            m_Properties.SetVector(TraceShapeProperty, style.Shape);
            m_Properties.SetVector(TraceDetailProperty, style.Detail);
            m_Properties.SetFloat(AirburstFragmentsProperty, style.AirburstFragments ? 1f : 0f);
            m_Properties.SetVector(TraceSignatureProperty,
                new Vector4(style.Signature.x, style.Signature.y, style.Siphon, style.Frost));
            // Wider patterns share the same ribbon. Stacking does not enlarge it beyond this cap.
            float spread = Mathf.Max(Mathf.Max(style.Shape.x, style.Shape.y, style.Detail.x),
                Mathf.Max(style.Detail.z, style.Signature.x, style.Signature.y));
            m_Line.widthMultiplier = 1f + spread * 0.42f + style.Detail.w * 0.48f;
            m_Line.SetPropertyBlock(m_Properties);
            if (isActiveAndEnabled && m_Following)
            {
                UpdateIonWake(in style);
                UpdateElementParticles(style.ElementParticles);
            }
        }

        private void UpdateElementParticles(CHATGPT_Trail_Accent_ selected)
        {
            if (!m_IonWake || !m_IonWake.enabled)
                selected = CHATGPT_Trail_Accent_.None;
            if (m_ElementParticles == null && selected == CHATGPT_Trail_Accent_.None)
                return;
            m_ElementParticles ??= new ParticleSystem[4];
            for (int i = 0; i < m_ElementParticles.Length; i++)
            {
                var accent = (CHATGPT_Trail_Accent_)(1 << i);
                var system = m_ElementParticles[i];
                if ((selected & accent) == 0)
                {
                    if (system) system.Stop(true, ParticleSystemStopBehavior.StopEmitting);
                    continue;
                }
                if (!system)
                {
                    var material = VisualEffectManager.ClientInstance?.TrailAccentMaterial(accent);
                    if (!material) continue;
                    system = m_ElementParticles[i] = CHATGPT_Element_Particles_.CreateTrail(transform, material, accent);
                }
                if (!system.isPlaying) system.Play();
            }
        }

        private void UpdateIonWake(in SpellTraceStyle style)
        {
            if (m_IonWakeAssets == null || m_IonWakeAssets.Length == 0)
            {
                DisableIonWake();
                return;
            }

            var asset = style.WakeCardId < m_IonWakeAssets.Length
                ? m_IonWakeAssets[style.WakeCardId] : null;
            if (!asset)
                asset = m_IonWakeAssets[0];
            if (!asset || (m_IonWake && m_IonWake.enabled && m_IonWake.visualEffectAsset == asset))
                return;

            DisableIonWake();
            if (s_ActiveIonWakes >= ParticleCullingSettings.Limits.TrailWakes)
                return;

            if (!m_IonWake)
                m_IonWake = gameObject.AddComponent<VisualEffect>();
            transform.position = m_Line.GetPosition(m_Line.positionCount - 1);
            m_IonWake.visualEffectAsset = asset;
            m_IonWake.enabled = true;
            m_IonWake.Reinit();
            s_ActiveIonWakes++;
        }

        private void DisableIonWake()
        {
            if (!m_IonWake || !m_IonWake.enabled)
                return;

            m_IonWake.enabled = false;
            s_ActiveIonWakes = Mathf.Max(0, s_ActiveIonWakes - 1);
        }

        private void OnDisable()
        {
            DisableIonWake();
            if (m_ElementParticles == null) return;
            foreach (var system in m_ElementParticles)
                if (system) system.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        }

        private void Initialize()
        {
            m_Line = gameObject.AddComponent<LineRenderer>();
            m_Line.useWorldSpace = true;
            m_Line.alignment = LineAlignment.View;
            m_Line.textureMode = LineTextureMode.Stretch;
            m_Line.shadowCastingMode = ShadowCastingMode.Off;
            m_Line.receiveShadows = false;
            m_Line.allowOcclusionWhenDynamic = false;
            m_Line.motionVectorGenerationMode = MotionVectorGenerationMode.ForceNoMotion;
            m_Line.numCapVertices = 2;
            m_Line.numCornerVertices = 2;
            m_Properties = new MaterialPropertyBlock();
        }

        internal void BindProjectile(Unity.Entities.Hash128 guid)
        {
            if (!guid.IsValid)
                return;

            m_ProjectileGuid = guid;
            TracesByProjectile[guid] = this;
        }

        internal static void FinishDespawnedProjectile(Unity.Entities.Hash128 guid, Vector3 impact)
        {
            if (TracesByProjectile.TryGetValue(guid, out var trace) && trace)
                trace.StopFollowing(impact);
        }

        internal void StopFollowing(Vector3? impact = null)
        {
            if (!m_Following && !impact.HasValue)
                return;

            if (impact is Vector3 endpoint)
            {
                m_ImpactAt = Time.unscaledTime;
                int head = m_Line.positionCount - 1;
                Vector3 direction = m_Line.GetPosition(head) - m_Line.GetPosition(Mathf.Max(0, head - 2));
                while (head > 1 && Vector3.Dot(m_Line.GetPosition(head - 1) - endpoint, direction) > 0f)
                    head--;

                m_Line.positionCount = head + 1;
                m_Line.SetPosition(head, endpoint);
                TracesByProjectile.Remove(m_ProjectileGuid);
                m_ProjectileGuid = default;
            }
            if (!m_Following)
                return;
            SetGlow(m_BaseGlow);
            m_Projectile = null;
            m_Head = null;
            m_Following = false;
            if (m_IonWake && m_IonWake.enabled)
                m_IonWake.Stop();
            UpdateElementParticles(CHATGPT_Trail_Accent_.None);
            m_StoppedAt = Time.unscaledTime;
        }

        private void LateUpdate()
        {
            if (m_Following && m_Head && m_Head.gameObject.activeInHierarchy)
            {
                SampleHead();
                UpdateFlightGlow(Time.unscaledTime - m_LaunchedAt);
                return;
            }

            StopFollowing();
            float age = Time.unscaledTime - m_StoppedAt;
            if (age >= m_FadeTime || GameSettings.Instance?.GameState == GlobalGameState.MainMenu)
            {
                TracesByProjectile.Remove(m_ProjectileGuid);
                m_ProjectileGuid = default;
                m_Line.positionCount = 0;
                if (Pool.Count < MaxIdleTraces)
                {
                    gameObject.SetActive(false);
                    Pool.Push(this);
                }
                else
                {
                    Destroy(gameObject);
                }
                return;
            }

            SetFade(Mathf.Clamp01(age / m_FadeTime));
        }

        private void SampleHead()
        {
            Vector3 previous = m_Line.GetPosition(m_Line.positionCount - 1);
            Vector3 position = m_Projectile.ClampTraceHead(previous, m_Head.position);
            Sample(position);
            if (m_IonWake && m_IonWake.enabled)
                transform.position = position;
        }

        private void Sample(Vector3 position)
        {
            int headIndex = m_Line.positionCount - 1;
            m_Line.SetPosition(headIndex, position);
            if ((position - m_LastAnchor).sqrMagnitude < MinimumStep * MinimumStep)
                return;

            if (m_Line.positionCount >= MaxPoints)
            {
                // Keep the launch point while reclaiming samples from the older half.
                int write = 1;
                int midpoint = MaxPoints / 2;
                for (int read = 2; read < midpoint; read += 2)
                    m_Line.SetPosition(write++, m_Line.GetPosition(read));
                for (int read = midpoint; read <= headIndex; read++)
                    m_Line.SetPosition(write++, m_Line.GetPosition(read));
                m_Line.positionCount = write;
            }

            int next = m_Line.positionCount;
            m_Line.positionCount = next + 1;
            m_Line.SetPosition(next, position);
            m_LastAnchor = position;
        }

        private void SetFade(float progress)
        {
            float strike = 1f - Mathf.Clamp01((Time.unscaledTime - m_ImpactAt) / 0.105f);
            m_Properties.SetFloat(ImpactEnergyProperty, strike);
            m_Properties.SetFloat(DissolveProperty, progress);
            m_Properties.SetFloat(FadeProperty, 1f - 0.58f * Mathf.SmoothStep(0f, 1f, progress));
            m_Line.SetPropertyBlock(m_Properties);
        }

        private void UpdateFlightGlow(float age)
        {
            // A quick ignition settles into the card's sustained trail.
            float intensity = Mathf.Lerp(1.4f, 1f, Mathf.Clamp01(age / 0.095f));
            if (m_FuseCue && m_Projectile)
            {
                float charge = 1f - Mathf.Clamp01(m_Projectile.TraceFuseRemaining / 0.24f);
                intensity += charge * charge * (0.47f + 0.18f * Mathf.Sin(age * 45f));
            }
            SetGlow(Mathf.Min(3f, m_BaseGlow * intensity));
        }

        private void SetGlow(float glow)
        {
            if (Mathf.Approximately(m_Glow, glow))
                return;
            m_Glow = glow;
            m_Properties.SetFloat(GlowProperty, glow);
            m_Line.SetPropertyBlock(m_Properties);
        }
    }
}
