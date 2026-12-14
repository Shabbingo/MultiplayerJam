using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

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
        private static readonly int CasterTintProperty = Shader.PropertyToID("_CasterTint");
        private static readonly int AccentAProperty = Shader.PropertyToID("_AccentA");
        private static readonly int AccentBProperty = Shader.PropertyToID("_AccentB");
        private static readonly int AccentCProperty = Shader.PropertyToID("_AccentC");
        private static readonly int AccentMixProperty = Shader.PropertyToID("_AccentMix");
        private static readonly int TraceShapeProperty = Shader.PropertyToID("_TraceShape");
        private static readonly int TraceDetailProperty = Shader.PropertyToID("_TraceDetail");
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
        private bool m_Following;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetPool()
        {
            Pool.Clear();
            TracesByProjectile.Clear();
            foreach (var material in Materials.Values)
                if (material) Destroy(material);
            Materials.Clear();
        }

        internal static DefaultSpellTrace Follow(Shader shader, DefaultSpellTraceSettings settings,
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
            trace.m_Properties.SetFloat(GlowProperty, Mathf.Clamp(settings.Glow, 0f, 3f));
            trace.m_Head = head;
            trace.m_Projectile = projectile;
            trace.m_Following = true;
            trace.m_LastAnchor = origin;
            trace.m_Line.positionCount = 2;
            trace.m_Line.SetPosition(0, origin);
            trace.m_Line.SetPosition(1, origin);
            trace.SampleHead();
            trace.ApplyStyle(in style);
            trace.SetFade(0f);
            trace.gameObject.SetActive(true);
            return trace;
        }

        internal void ApplyStyle(in SpellTraceStyle style)
        {
            m_Properties.SetColor(CasterTintProperty, style.Caster);
            m_Properties.SetColor(AccentAProperty, style.Primary);
            m_Properties.SetColor(AccentBProperty, style.Secondary);
            m_Properties.SetColor(AccentCProperty, style.Tertiary);
            m_Properties.SetVector(AccentMixProperty, new Vector4(style.ColourCount, style.Intensity, 0f, 0f));
            m_Properties.SetVector(TraceShapeProperty, style.Shape);
            m_Properties.SetVector(TraceDetailProperty, style.Detail);
            // Wider patterns share the same ribbon. Stacking does not enlarge it beyond this cap.
            float spread = Mathf.Max(style.Shape.x, style.Shape.y, style.Detail.x);
            m_Line.widthMultiplier = 1f + spread * 0.24f;
            m_Line.SetPropertyBlock(m_Properties);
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
            m_Projectile = null;
            m_Head = null;
            m_Following = false;
            m_StoppedAt = Time.unscaledTime;
        }

        private void LateUpdate()
        {
            if (m_Following && m_Head && m_Head.gameObject.activeInHierarchy)
            {
                SampleHead();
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
            Sample(m_Projectile.ClampTraceHead(previous, m_Head.position));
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
            m_Properties.SetFloat(DissolveProperty, progress);
            m_Properties.SetFloat(FadeProperty, 1f - 0.58f * Mathf.SmoothStep(0f, 1f, progress));
            m_Line.SetPropertyBlock(m_Properties);
        }
    }
}
