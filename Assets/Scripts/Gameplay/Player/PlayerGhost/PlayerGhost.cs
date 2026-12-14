using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Unity.Cinemachine;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.NetCode;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.Rendering.Universal;
using UnityEngine.Serialization;
using UnityEngine.VFX;
using static FirstPersonController;

namespace Unity.MP_FPS
{
    public partial class PlayerGhost : GhostMonoBehaviour, IUpdateClient, IUpdateServer
    {
        [field: SerializeField] public AssetReferenceGameObject ProjectilePrefabAR { get; private set; }
        [SerializeField] private Vector3 m_CameraRotation;
        [SerializeField] private GameObject m_OwnerVisuals;
        [SerializeField] private GameObject m_OtherPlayerVisuals;
        [SerializeField, Tooltip("Vertical offset that aligns the third-person model's feet with the bottom of the character capsule.")]
        private float m_ThirdPersonVisualGroundOffset = -0.25f;
        private SkinnedMeshRenderer m_WizardBoots;
        private Mesh m_WizardBootPose;
        private readonly List<Vector3> m_WizardBootVertices = new();
        private readonly RaycastHit[] m_WizardFloorHits = new RaycastHit[8];
        [SerializeField] private SoundDef m_SpawnSFX;
        [SerializeField, Range(0.1f, 1f)] private float m_MinimumPlayerScale = 0.5f;
        public float MinimumPlayerScale => m_MinimumPlayerScale;
        [SerializeField, Range(0.1f, 2f),
         Tooltip("Multiplier applied only to projectile AOE radius while this player is small. 1 keeps normal small-size scaling.")]
        private float m_SmallAoeScale = 1f;
        public float SmallAoeScale => m_SmallAoeScale;
        [SerializeField, Min(1f)] private float m_MaximumPlayerScale = 2f;
        public float MaximumPlayerScale => m_MaximumPlayerScale;
        [SerializeField, Range(0.1f, 1f),
         Tooltip("Multiplier applied only to projectile AOE radius while this player is enlarged. 1 keeps full size scaling; lower values reduce the enlarged AOE.")]
        private float m_EnlargedAoeScale = 0.85f;
        public float EnlargedAoeScale => m_EnlargedAoeScale;

        [Header("Utility Ability")]
        [SerializeField, Min(0.1f),
         Tooltip("Seconds before the utility ability can be used again.")]
        private float m_UtilityCooldown = 10f;
        [SerializeField, Min(0.1f),
         Tooltip("Seconds that Ping Scan reveals other players.")]
        private float m_UtilityEffectDuration = 3f;
        [SerializeField, Min(0.1f),
         Tooltip("Seconds that Active Camo hides a small player from opponents.")]
        private float m_ActiveCamoDuration = 4f;
        [SerializeField, Min(0.1f),
         Tooltip("Seconds that Forward Charge propels a large player.")]
        private float m_ForwardChargeDuration = 1f;
        [SerializeField, Min(0f),
         Tooltip("Forward movement speed in metres per second while charging.")]
        private float m_ForwardChargeSpeed = 18f;

        private const float ChargeGroundDamping = 4.5f;
        private const float ChargeStopSpeed = 0.25f;
        [SerializeField, Min(0f),
         Tooltip("Damage dealt once to each player struck by a charge.")]
        private float m_ForwardChargeDamage = 50f;
        [SerializeField, Min(0f),
         Tooltip("Horizontal launch velocity applied to players struck by a charge.")]
        private float m_ForwardChargePushForce = 12f;
        [SerializeField, Min(0f),
         Tooltip("Upward launch velocity applied to players struck by a charge.")]
        private float m_ForwardChargeUpForce = 8f;
        [SerializeField, Range(-1f, 1f),
         Tooltip("Minimum forward-facing dot product for charge collisions.")]
        private float m_ForwardChargeFrontDot = 0.35f;
        [SerializeField, Min(1f),
         Tooltip("Jump-height multiplier applied when a large player activates Mega Jump.")]
        private float m_MegaJumpHeightMultiplier = 3f;
        [SerializeField, Min(0.1f),
         Tooltip("Seconds that Small Dash increases a small player's movement speed.")]
        private float m_SmallDashDuration = 2f;
        [SerializeField, Min(1f),
         Tooltip("Movement-speed multiplier while Small Dash is active.")]
        private float m_SmallDashSpeedMultiplier = 2f;
        [SerializeField, ColorUsage(false, true),
         Tooltip("Edge tint used by the Active Camo heat-mirage effect.")]
        private Color m_ActiveCamoMirageTint = new(0.35f, 0.85f, 1f, 1f);
        [SerializeField, Range(0f, 0.04f),
         Tooltip("Screen-space refraction strength for Active Camo.")]
        private float m_ActiveCamoDistortion = 0.012f;
        [SerializeField, Range(0.05f, 1f),
         Tooltip("Visibility of the refracted Active Camo silhouette.")]
        private float m_ActiveCamoOpacity = 0.78f;
        [SerializeField, Range(0f, 0.04f),
         Tooltip("Animated surface wobble in metres for Active Camo.")]
        private float m_ActiveCamoWobble = 0.009f;
        [SerializeField] private Shader m_ActiveCamoMirageShader;
        [SerializeField] private UtilityAbility m_SmallUtilityAbility =
            UtilityAbility.PingScan;
        [SerializeField] private UtilityAbility m_NormalUtilityAbility =
            UtilityAbility.PingScan;
        [SerializeField] private UtilityAbility m_LargeUtilityAbility =
            UtilityAbility.PingScan;
        [SerializeField] private Color m_PingSilhouetteColour =
            new(0.1f, 0.9f, 1f, 0.85f);
        [SerializeField, Range(0.001f, 0.08f)]
        private float m_PingSilhouetteThickness = 0.026f;

        public float UtilityCooldown => Mathf.Max(0.1f, m_UtilityCooldown);
        public float UtilityEffectDuration =>
            Mathf.Max(0.1f, m_UtilityEffectDuration);
        public float ForwardChargeDamage => Mathf.Max(0f,
            GetUtilityCard(UtilityAbility.ForwardCharge)?.ValuePerStack ??
            m_ForwardChargeDamage);
        public float ForwardChargePushForce => Mathf.Max(0f,
            GetUtilityCard(UtilityAbility.ForwardCharge)?.UtilityPushForce ??
            m_ForwardChargePushForce);
        public float ForwardChargeUpForce => Mathf.Max(0f,
            GetUtilityCard(UtilityAbility.ForwardCharge)?.UtilityUpForce ??
            m_ForwardChargeUpForce);
        public float ForwardChargeFrontDot => Mathf.Clamp(
            GetUtilityCard(UtilityAbility.ForwardCharge)?.UtilityFrontDot ??
            m_ForwardChargeFrontDot, -1f, 1f);

        [Header("Reflect Shield Glow")]
        [SerializeField] private Color m_ReflectGlowColour = new(0.2f, 0.75f, 1f, 1f);
        [SerializeField, Min(0f)] private float m_ReflectGlowIntensity = 4f;
        [SerializeField, Min(0.1f)] private float m_ReflectGlowRange = 5f;
        [SerializeField] private Color m_ReflectShieldColour = new(0.12f, 0.68f, 1f, 0.42f);
        [SerializeField] private Color m_NullFieldShieldColour = new(0.62f, 0.22f, 1f, 0.5f);
        [SerializeField] private Color m_SecondChanceGlowColour = new(1f, 0.68f, 0.08f, 1f);
        [Header("Overshield Silhouette")]
        [SerializeField] private Color m_GraceShieldColour = new(1f, 0.68f, 0.08f, 0.68f);
        [SerializeField, Range(0.001f, 0.08f)]
        private float m_GraceShieldShellThickness = 0.018f;
        [SerializeField] private Vector3 m_ReflectShieldOffset = new(0f, 1f, 0f);
        [SerializeField] private Vector3 m_ReflectShieldScale = new(1.5f, 2.4f, 1.5f);
        [field: SerializeField] public Transform CameraTarget { get; private set; }
        [field: SerializeField] public Transform ReticlePoint { get; private set; }
        [field: SerializeField] public Transform ShotOrigin { get; private set; }
        [field: FormerlySerializedAs("<VisualShotOrigin>k__BackingField")] [field: SerializeField] 
        public Transform VisualShotOrigin1P { get; private set; }
        [field: SerializeField] public Transform VisualShotOrigin3P { get; private set; }

        [Header("First-Person Wizard Hands")]
        [SerializeField, Tooltip("Hides the gun meshes while retaining the first- and third-person arms.")]
        private bool m_HideWeaponVisuals = true;
        [SerializeField, Tooltip("Move this transform in the player prefab to set where left-click projectiles and muzzle effects originate.")]
        private Transform m_LeftHandProjectileOrigin;
        [SerializeField, Tooltip("Move this transform in the player prefab to set where right-click projectiles and muzzle effects originate.")]
        private Transform m_RightHandProjectileOrigin;
        [SerializeField, Tooltip("Fallback camera-local origin used when no left-hand projectile origin is assigned.")]
        private Vector3 m_LeftHandShotOffset = new(-0.39f, -0.47f, 0.35f);
        [SerializeField, Tooltip("Fallback camera-local origin used when no right-hand projectile origin is assigned.")]
        private Vector3 m_RightHandShotOffset = new(0.39f, -0.47f, 0.35f);
        [SerializeField, Min(0f),
         Tooltip("Minimum guided-projectile origin height above the player's feet. Keep this above the projectile's 0.2 radius so tiny players do not spawn it in the floor.")]
        private float m_MinimumGuidedProjectileSpawnHeight = 0.25f;

        [Header("First-Person Arm Motion")]
        [SerializeField, Min(0f), Tooltip("Maximum rightward lag when strafing left, in viewmodel metres.")]
        private float m_ArmLagWhenStrafingLeft = 0.065f;
        [SerializeField, Min(0f), Tooltip("Maximum leftward lag when strafing right, in viewmodel metres.")]
        private float m_ArmLagWhenStrafingRight = 0.065f;
        [SerializeField, Min(0f), Tooltip("Maximum backward lag when moving forward, in viewmodel metres.")]
        private float m_ArmLagWhenMovingForward = 0.075f;
        [SerializeField, Min(0f), Tooltip("Maximum forward lag when moving backward, in viewmodel metres.")]
        private float m_ArmLagWhenMovingBackward = 0.065f;
        [SerializeField, Min(0f), Tooltip("Maximum downward lag when rising during a jump, in viewmodel metres.")]
        private float m_ArmLagWhenRising = 0.11f;
        [SerializeField, Min(0f), Tooltip("Maximum upward float when falling, in viewmodel metres.")]
        private float m_ArmLagWhenFalling = 0.10f;

        [Header("Manual Aiming Setup")]
        [SerializeField] private Animator m_Animator3P;
        [SerializeField] private GameObject m_ThirdPersonOrb;
        [SerializeField] private VisualEffect m_FirstPersonOrbEffect;
        [SerializeField] private VisualEffect m_ThirdPersonOrbEffect;
        private static readonly int AimPitchHash = Animator.StringToHash("AimPitch");
        private static readonly int OrbLocomotionHash = Animator.StringToHash("Locomotion");
        private static readonly int OrbLegacyIdleHash = Animator.StringToHash("OrbHolding Idle");
        private static readonly int OrbPalmIdleHash = Animator.StringToHash("Standing Idle - Palm Up Orb");
        private static readonly int OrbReadyHash = Animator.StringToHash("Ready");
        private static readonly int OrbReloadHash = Animator.StringToHash("Standing Reload");
        private static readonly int OrbFireToggle = Shader.PropertyToID("FireToggle");
        private static readonly int OrbForwardSpeedHash = Animator.StringToHash("Speed");
        private static readonly int OrbStrafeSpeedHash = Animator.StringToHash("SpeedStrafe");
        
        public int PlayerIndex { get; private set; }
        public int InputUserId { get; set; } = -1;
        public PlayerInput ServerMovementInput { get; set; }
        public ControllerConsts ControllerConsts { get; private set; }

        #region Cached Player Components
        private FirstPersonController m_Controller;
        public FirstPersonController Controller => m_Controller;

        #endregion

        [field: SerializeField] public GameObject MainCameraPrefab { get; private set; }

        private Camera m_PlayerCamera;
        private GameplayCameraShake m_CameraShake;
        private Vector3 m_LastFootstepPosition;
        private float m_FootstepTravel;
        private bool m_TrackingLargeFootsteps;
        private Camera m_ViewmodelCamera;
        private bool m_DeathPresentationStarted;
        private static readonly int DeathVariantHash = Animator.StringToHash("DeathVariant");
        private static readonly int IsDeadHash = Animator.StringToHash("IsDead");
        private static readonly int DeathForwardHash = Animator.StringToHash("Standing React Death Forward");
        private static readonly int DeathRightHash = Animator.StringToHash("Standing React Death Right");

        internal bool DeathAnimationFinished
        {
            get
            {
                if (!m_Animator3P || !m_DeathPresentationStarted) return false;
                var state = m_Animator3P.GetCurrentAnimatorStateInfo(0);
                return (state.shortNameHash == DeathForwardHash || state.shortNameHash == DeathRightHash) &&
                       state.normalizedTime >= 1f;
            }
        }

        internal void BeginDeathPresentation(byte variant)
        {
            if (m_DeathPresentationStarted) return;
            m_DeathPresentationStarted = true;
            m_OwnerVisuals.SetActive(false);
            m_OtherPlayerVisuals.SetActive(true);
            Controller.CharacterController.enabled = false;
            if (m_PlayerCamera) m_PlayerCamera.enabled = false;
            if (!m_Animator3P) return;

            m_Animator3P.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            if (m_Animator3P.GetLayerIndex("Upper Body Cast") >= 0)
            {
                m_Animator3P.SetInteger(DeathVariantHash, variant);
                m_Animator3P.SetBool("WizardReloadActive", false);
            }
            m_Animator3P.SetBool(IsDeadHash, true);
        }
        private Animator _animatorCharacter;
        private Vector3 m_InitialScale;
        private float m_ManualScaleMultiplier = 1f;
        private const float VisualSizeUnitsPerSecond = 3.5f;
        private float m_VisualScaleMultiplier = 1f;
        private WizardResizeEffects m_ResizeEffects;
        private bool m_ShowResizeEchoes;
        private Vector3 m_ThirdPersonBaseScale;
        private Vector3 m_FirstPersonBaseScale;
        private Vector3 m_ReticleVector;
        private Transform m_LeftHandShotOrigin;
        private Transform m_RightHandShotOrigin;
        private Transform m_ThirdPersonLeftHandShotOrigin;
        private Transform m_ThirdPersonRightHandShotOrigin;
        private Transform m_FirstPersonLeftHandShotOrigin;
        private Transform m_FirstPersonRightHandShotOrigin;
        private bool m_UsesOrbViewmodel;
        private WizardOrbViewmodel m_OrbViewmodel;
        private uint m_PreparedOrbAfterShotTick;
        private float m_PreparedOrbReleaseTime = float.NegativeInfinity;
        private Vector3 m_PreparedOrbReleasePoint;
        private Vector3 m_FirstPersonViewmodelBasePosition;
        private Quaternion m_FirstPersonViewmodelBaseRotation;
        private Vector3 m_FirstPersonMotionLag;
        private Vector3 m_FirstPersonMotionDamping;
        private FirstPersonResizeMotion m_FirstPersonResizeMotion;
        private Vector3 m_ResizeHandOffset;
        private float m_ResizeViewmodelHeightOffset;
        private readonly Dictionary<uint, Task<FirstPersonLaunchPose>> m_FirstPersonLaunches = new();
        private readonly Queue<uint> m_FirstPersonLaunchTicks = new();
        private readonly List<(Transform Hand, TaskCompletionSource<FirstPersonLaunchPose> Completion)>
            m_PendingFirstPersonLaunches = new();

        public readonly struct FirstPersonLaunchPose
        {
            public readonly Vector3 HandPosition;
            public readonly Quaternion HandRotation;
            public readonly Vector3 ProjectilePosition;
            public readonly bool UseViewmodelLayer;

            public FirstPersonLaunchPose(Vector3 handPosition, Quaternion handRotation,
                Vector3 projectilePosition, bool useViewmodelLayer)
            {
                HandPosition = handPosition;
                HandRotation = handRotation;
                ProjectilePosition = projectilePosition;
                UseViewmodelLayer = useViewmodelLayer;
            }
        }
        private Light m_ReflectGlow;
        private MeshRenderer m_ReflectShieldRenderer;
        private Material m_ReflectShieldMaterial;
        private Material m_GraceShieldMaterial;
        private Material m_PingSilhouetteMaterial;
        private Material m_ActiveCamoMirageMaterial;
        private readonly List<OvershieldRendererPair> m_GraceShieldRenderers = new();
        private readonly List<OvershieldRendererPair> m_PingSilhouetteRenderers = new();
        private readonly List<OvershieldRendererPair> m_ActiveCamoRenderers = new();
        private readonly List<FirstPersonCamoRenderer> m_FirstPersonCamoRenderers = new();
        private readonly List<MirrorDecoy> m_MirrorDecoys = new();
        private bool m_WasActiveCamoActive;

        private sealed class MirrorDecoy
        {
            public GameObject Instance;
            public Animator Animator;
            public int Slot;
            public Vector3 Position;
            public float FootOffset;
            public float ExpiresAt;
        }

        private sealed class FirstPersonCamoRenderer
        {
            public Renderer Renderer;
            public Material[] OriginalMaterials;
            public Material[] MirageMaterials;
        }

        private sealed class OvershieldRendererPair
        {
            public Renderer Source;
            public Renderer Shell;
            public bool SourceEnabledBeforeCamo;
        }

        private CinemachineTargetGroup m_TargetGroup;
        private CinemachinePositionComposer m_PositionComposer;
        private CinemachineCamera m_CinemachineCamera;

        private static readonly int s_BaseColorProperty = Shader.PropertyToID("_BaseColor");
        private static readonly int s_ColorProperty = Shader.PropertyToID("_Color");
        private const float GoldenRatioConjugate = 0.61803398875f;
        private static bool s_LocalPingScanActive;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Init()
        {
            s_NextPredictionId = 1;
            s_LocalPingScanActive = false;
        }
        
        private static uint s_NextPredictionId = 1;

        public static uint GetNextPredictionID()
        {
            return s_NextPredictionId++;
        }

        public UtilityAbility ResolveUtilityAbility(int sizeState,
            in Cards.PlayerModifierStacks modifiers)
        {
            var custom = FindWorkshopUtility(in modifiers, sizeState);
            if (custom != null && custom.TryGetUtilityEffect(out var customEffect))
                return Cards.CardModifierDefinition.UtilityForEffect(customEffect.Kind);

            if (sizeState == FirstPersonController.SmallSizeState)
            {
                UtilityAbility selected =
                    (UtilityAbility)modifiers.SmallUtilitySelection;
                if (selected == UtilityAbility.SmallDash &&
                    modifiers.SmallDashUtility > 0 && IsRosterUtilityEnabled(UtilityAbility.SmallDash))
                {
                    return selected;
                }
                if (selected == UtilityAbility.ActiveCamo &&
                    modifiers.ActiveCamoUtility > 0 && IsRosterUtilityEnabled(UtilityAbility.ActiveCamo))
                {
                    return selected;
                }

                // Compatibility for runs started before explicit utility
                // selection was stored.
                if (modifiers.SmallDashUtility > 0 && IsRosterUtilityEnabled(UtilityAbility.SmallDash))
                {
                    return UtilityAbility.SmallDash;
                }
                if (modifiers.ActiveCamoUtility > 0 && IsRosterUtilityEnabled(UtilityAbility.ActiveCamo))
                {
                    return UtilityAbility.ActiveCamo;
                }
            }

            if (sizeState == FirstPersonController.LargeSizeState)
            {
                UtilityAbility selected =
                    (UtilityAbility)modifiers.LargeUtilitySelection;
                if (selected == UtilityAbility.MegaJump &&
                    modifiers.MegaJumpUtility > 0 && IsRosterUtilityEnabled(UtilityAbility.MegaJump))
                {
                    return selected;
                }
                if (selected == UtilityAbility.ForwardCharge &&
                    modifiers.ForwardChargeUtility > 0 && IsRosterUtilityEnabled(UtilityAbility.ForwardCharge))
                {
                    return selected;
                }

                if (modifiers.MegaJumpUtility > 0 && IsRosterUtilityEnabled(UtilityAbility.MegaJump))
                {
                    return UtilityAbility.MegaJump;
                }
                if (modifiers.ForwardChargeUtility > 0 && IsRosterUtilityEnabled(UtilityAbility.ForwardCharge))
                {
                    return UtilityAbility.ForwardCharge;
                }
            }

            return sizeState switch
            {
                FirstPersonController.SmallSizeState => m_SmallUtilityAbility,
                FirstPersonController.LargeSizeState => m_LargeUtilityAbility,
                _ => m_NormalUtilityAbility
            };
        }

        public float ResolveUtilityEffectDuration(UtilityAbility ability)
        {
            Cards.CardModifierDefinition card = GetUtilityCard(ability);
            if (card != null && card.EffectDurationSeconds > 0f)
            {
                return card.EffectDurationSeconds;
            }

            return ability switch
            {
                UtilityAbility.PingScan => Mathf.Max(0.1f,
                    m_UtilityEffectDuration),
                UtilityAbility.ActiveCamo => Mathf.Max(0.1f,
                    m_ActiveCamoDuration),
                UtilityAbility.ForwardCharge => Mathf.Max(0.1f,
                    m_ForwardChargeDuration),
                UtilityAbility.SmallDash => Mathf.Max(0.1f,
                    m_SmallDashDuration),
                _ => 0f
            };
        }

        public void UpdateUtilityLoadout(ref PredictedPlayerGhost player,
            in Cards.PlayerModifierStacks modifiers)
        {
            UtilityAbility primary = ResolveUtilityAbility(player.SizeState, in modifiers);
            UtilityAbility alternate = UtilityAbility.None;
            if (player.SizeState == FirstPersonController.LargeSizeState &&
                modifiers.MegaJumpUtility > 0 && modifiers.ForwardChargeUtility > 0 &&
                IsRosterUtilityEnabled(UtilityAbility.MegaJump) &&
                IsRosterUtilityEnabled(UtilityAbility.ForwardCharge))
            {
                alternate = primary == UtilityAbility.MegaJump
                    ? UtilityAbility.ForwardCharge : UtilityAbility.MegaJump;
            }
            else if (player.SizeState == FirstPersonController.SmallSizeState &&
                modifiers.SmallDashUtility > 0 && modifiers.ActiveCamoUtility > 0 &&
                IsRosterUtilityEnabled(UtilityAbility.SmallDash) &&
                IsRosterUtilityEnabled(UtilityAbility.ActiveCamo))
            {
                alternate = primary == UtilityAbility.SmallDash
                    ? UtilityAbility.ActiveCamo : UtilityAbility.SmallDash;
            }

            player.PrimaryUtilityAbility = (int)primary;
            player.StackedUtilityAbility = (int)alternate;
            player.UtilityCooldownDuration = UtilityCooldown;

            UtilityAbility active = (UtilityAbility)player.ActiveUtilityAbility;
            if (active != primary && active != alternate)
                player.UtilityEffectTimeRemaining = 0f;
            if (primary != UtilityAbility.SmallDash && alternate != UtilityAbility.SmallDash)
                player.SmallDashEffectTimeRemaining = 0f;
        }

        public void ActivateUtilityLoadout(ref PredictedPlayerGhost player,
            in Cards.PlayerModifierStacks modifiers, in ControllerConsts controllerConsts,
            uint tick)
        {
            if (player.CurrentHealth <= 0f)
                return;

            TryActivateUtility(ref player, (UtilityAbility)player.PrimaryUtilityAbility,
                in modifiers, in controllerConsts, tick);
            TryActivateUtility(ref player, (UtilityAbility)player.StackedUtilityAbility,
                in modifiers, in controllerConsts, tick);
        }

        private void TryActivateUtility(ref PredictedPlayerGhost player, UtilityAbility ability,
            in Cards.PlayerModifierStacks modifiers, in ControllerConsts controllerConsts,
            uint tick)
        {
            if (ability == UtilityAbility.None || player.GetUtilityCooldown(ability) > 0f ||
                !CanActivateUtility(ability, in player))
                return;

            player.StartUtilityCooldown(ability, UtilityCooldown);
            if (ability == UtilityAbility.SmallDash)
                player.SmallDashEffectTimeRemaining = ResolveUtilityEffectDuration(ability);
            else if (ability != UtilityAbility.MegaJump)
            {
                player.ActiveUtilityAbility = (int)ability;
                player.UtilityEffectTimeRemaining = ResolveUtilityEffectDuration(ability);
                player.LastUtilityAbilityTick = tick;
                if (ability == UtilityAbility.ForwardCharge)
                {
                    float3 forward = math.mul(player.ControllerState.CurrentRotation,
                        new float3(0f, 0f, 1f));
                    forward.y = 0f;
                    player.ControllerState.ChargeVelocity = math.normalizesafe(forward) *
                        Mathf.Max(0f, GetUtilityCard(ability)?.UtilityForwardSpeed ??
                            m_ForwardChargeSpeed);
                }
            }

            ApplyUtilityActivation(ref player, ability, in modifiers, in controllerConsts);
        }

        public bool CanActivateUtility(UtilityAbility ability,
            in PredictedPlayerGhost player)
        {
            return ability != UtilityAbility.MegaJump ||
                   (player.SizeState == FirstPersonController.LargeSizeState &&
                    (player.ControllerState.MovementType is
                        FirstPersonController.MovementType.Standing or
                        FirstPersonController.MovementType.Jumping or
                        FirstPersonController.MovementType.Falling) &&
                    player.ControllerState.JumpTimeoutDelta <= 0f);
        }

        public void ApplyUtilityActivation(ref PredictedPlayerGhost player,
            UtilityAbility ability, in Cards.PlayerModifierStacks modifiers,
            in ControllerConsts controllerConsts)
        {
            if (ability != UtilityAbility.MegaJump)
            {
                return;
            }

            m_Controller.GetSizeMovementMultipliers(in player, in modifiers,
                out _, out float sizeJumpHeightMultiplier);
            float jumpHeight = Mathf.Max(0f, controllerConsts.JumpHeight) *
                Mathf.Max(0f, sizeJumpHeightMultiplier) *
                Mathf.Max(1f,
                    GetUtilityCard(UtilityAbility.MegaJump)?.ValuePerStack ??
                    m_MegaJumpHeightMultiplier);
            player.ControllerState.JumpFallSpeed = math.sqrt(
                jumpHeight * Mathf.Max(0f, -2f * controllerConsts.Gravity));
            player.ControllerState.PreviousMovementType =
                player.ControllerState.MovementType;
            player.ControllerState.MovementType =
                FirstPersonController.MovementType.Jumping;
            player.ControllerState.TimeInState = 0f;
            player.ControllerState.Jump = true;
            player.ControllerState.Fall = false;
            player.ControllerState.JumpTriggered = true;
            player.ControllerState.JumpTimeoutDelta =
                Mathf.Max(0f, controllerConsts.JumpTimeout);
        }

        public float GetUtilityMovementSpeedMultiplier(
            in PredictedPlayerGhost player)
        {
            return player.SmallDashEffectTimeRemaining > 0f &&
                   player.SizeState == FirstPersonController.SmallSizeState
                ? Mathf.Max(1f,
                    GetUtilityCard(UtilityAbility.SmallDash)?.ValuePerStack ??
                    m_SmallDashSpeedMultiplier)
                : 1f;
        }

        public void AccumulateUtilityMovement(ref PredictedPlayerGhost player,
            float deltaTime)
        {
            bool charging = (UtilityAbility)player.ActiveUtilityAbility ==
                UtilityAbility.ForwardCharge && player.UtilityEffectTimeRemaining > 0f &&
                player.SizeState == FirstPersonController.LargeSizeState;
            ref float3 chargeVelocity = ref player.ControllerState.ChargeVelocity;
            if (player.ControllerState.TeleportFreeze > 0f)
            {
                chargeVelocity = float3.zero;
                return;
            }

            if (!charging && player.ControllerState.MovementType ==
                FirstPersonController.MovementType.Standing)
            {
                if (math.lengthsq(chargeVelocity) <= ChargeStopSpeed * ChargeStopSpeed)
                {
                    chargeVelocity = float3.zero;
                    return;
                }

                float3 slowedVelocity = chargeVelocity * math.exp(-ChargeGroundDamping * deltaTime);
                player.AccumulatedMovement += (chargeVelocity + slowedVelocity) * (0.5f * deltaTime);
                chargeVelocity = slowedVelocity;
                return;
            }

            player.AccumulatedMovement += chargeVelocity * deltaTime;
        }

        private Cards.CardModifierDefinition GetUtilityCard(UtilityAbility ability)
        {
            int size = ability is UtilityAbility.ActiveCamo or UtilityAbility.SmallDash
                ? FirstPersonController.SmallSizeState : FirstPersonController.LargeSizeState;
            if (TryReadGhostComponentData<Cards.PlayerModifierStacks>(out var modifiers))
            {
                var card = FindWorkshopUtility(in modifiers, size);
                if (card != null && card.TryGetUtilityEffect(out var effect) &&
                    Cards.CardModifierDefinition.UtilityForEffect(effect.Kind) == ability)
                    return card;
            }
            var rosterCard = GetRosterUtilityCard(ability);
            return rosterCard?.UtilityRecipeEnabled == true ? rosterCard : null;
        }

        private static Cards.CardModifierDefinition FindWorkshopUtility(
            in Cards.PlayerModifierStacks modifiers, int sizeState)
        {
            if (sizeState != FirstPersonController.SmallSizeState && sizeState != FirstPersonController.LargeSizeState)
                return null;
            var catalog = WeaponManager.Instance?.CardModifierCatalog;
            if (catalog == null)
                return null;
            for (int index = Cards.PlayerModifierStacks.WorkshopCardCapacity - 1; index >= 0; index--)
            {
                ulong ownership = modifiers.GetWorkshopCard(index);
                if ((ownership >> 32) == 0)
                    continue;
                var card = catalog.FindById((int)(uint)ownership);
                if (card == null || !card.TryGetUtilityEffect(out var effect))
                    continue;
                bool small = effect.Kind is Cards.WorkshopEffectKind.ActiveCamo or Cards.WorkshopEffectKind.SmallDash;
                if (small == (sizeState == FirstPersonController.SmallSizeState))
                    return card;
            }
            return null;
        }

        private static bool IsRosterUtilityEnabled(UtilityAbility ability) =>
            GetRosterUtilityCard(ability)?.UtilityRecipeEnabled != false;

        private static Cards.CardModifierDefinition GetRosterUtilityCard(
            UtilityAbility ability)
        {
            Cards.CardModifierKind? kind = ability switch
            {
                UtilityAbility.ActiveCamo =>
                    Cards.CardModifierKind.ActiveCamoUtility,
                UtilityAbility.ForwardCharge =>
                    Cards.CardModifierKind.ForwardChargeUtility,
                UtilityAbility.MegaJump =>
                    Cards.CardModifierKind.MegaJumpUtility,
                UtilityAbility.SmallDash =>
                    Cards.CardModifierKind.SmallDashUtility,
                _ => null
            };
            return kind.HasValue
                ? WeaponManager.Instance?.CardModifierCatalog?.FindByKind(
                    kind.Value)
                : null;
        }

        public Camera GetPlayerCamera()
        {
            return m_PlayerCamera;
        }

        public CinemachineCamera GetPlayerCinemachineCamera()
        {
            return m_CinemachineCamera;
        }

        public CinemachinePositionComposer GetPositionComposer()
        {
            return m_PositionComposer;
        }

        public struct PlayerData : IComponentData
        {
            [GhostField] public FixedString128Bytes Name;
            public Entity ViewEntity;
            public Entity ControlledEntity;
        }

        public void Awake()
        {
            GetRequiredComponent(out m_Controller);
            m_ReticleVector = ReticlePoint.localPosition;
            m_InitialScale = transform.localScale;
            m_ThirdPersonBaseScale = m_OtherPlayerVisuals.transform.localScale;
            m_FirstPersonBaseScale = m_OwnerVisuals.transform.localScale;
            m_LeftHandShotOrigin = CreateHandShotOrigin("LeftHandShotOrigin",
                GetHandShotOffset(WeaponManager.PrimaryWeaponId));
            m_RightHandShotOrigin = CreateHandShotOrigin("RightHandShotOrigin",
                GetHandShotOffset(WeaponManager.SecondaryWeaponId));
        }

        private Transform CreateHandShotOrigin(string originName, Vector3 localPosition)
        {
            if (CameraTarget == null)
            {
                return null;
            }

            var origin = new GameObject(originName).transform;
            origin.SetParent(CameraTarget, false);
            origin.localPosition = localPosition;
            origin.localRotation = Quaternion.identity;
            return origin;
        }

        public Vector3 GetHandShotOffset(uint weaponId)
        {
            bool useRightHand = weaponId == WeaponManager.SecondaryWeaponId;
            Transform authoredOrigin = useRightHand
                ? m_RightHandProjectileOrigin
                : m_LeftHandProjectileOrigin;
            if (authoredOrigin != null)
            {
                return CameraTarget != null
                    ? CameraTarget.InverseTransformPoint(authoredOrigin.position)
                    : authoredOrigin.localPosition;
            }

            return useRightHand ? m_RightHandShotOffset : m_LeftHandShotOffset;
        }

        public Vector3 GetScaledHandShotOffset(uint weaponId)
        {
            float playerScale = Mathf.Max(0.01f, Mathf.Abs(transform.lossyScale.x));
            return GetHandShotOffset(weaponId) * playerScale;
        }

        public Vector3 ResolveProjectileLaunchOrigin(Vector3 eyePosition,
            quaternion aimRotation, uint weaponId)
        {
            float3 offset = GetScaledHandShotOffset(WeaponManager.SecondaryWeaponId);
            return ApplyShotOriginClearance((float3)eyePosition + math.mul(aimRotation, offset), weaponId);
        }

        internal bool CanSampleOrbRelease => m_OrbViewmodel != null &&
            m_OrbViewmodel.CanSampleRelease && m_FirstPersonRightHandShotOrigin != null;

        internal Vector3 CaptureOrbProjectileLaunchOrigin(Vector3 eyePosition, quaternion aimRotation,
            uint lastShotTick)
        {
            if (!CanSampleOrbRelease)
                return ResolveProjectileLaunchOrigin(eyePosition, aimRotation, WeaponManager.PrimaryWeaponId);

            float now = Time.unscaledTime;
            if (m_PreparedOrbAfterShotTick == lastShotTick && now - m_PreparedOrbReleaseTime < 0.25f)
                return m_PreparedOrbReleasePoint;

            m_OrbViewmodel.PreparePrimaryRelease();
            Vector3 releasePoint = ProjectViewmodelEffectToWorld(m_FirstPersonRightHandShotOrigin.position);
            m_PreparedOrbReleasePoint = ApplyShotOriginClearance(releasePoint, WeaponManager.PrimaryWeaponId);
            m_PreparedOrbAfterShotTick = lastShotTick;
            m_PreparedOrbReleaseTime = now;
            return m_PreparedOrbReleasePoint;
        }

        internal static bool UsesOrbProjectileLaunch(uint weaponId) =>
            weaponId != WeaponManager.SecondaryWeaponId;

        public Vector3 ApplyShotOriginClearance(Vector3 shotOrigin, uint weaponId)
        {
            // Both hands now fire physical projectiles. Keep either hand's muzzle
            // above the collision floor, especially while the player is small.
            float minimumY = transform.position.y + m_MinimumGuidedProjectileSpawnHeight;
            shotOrigin.y = Mathf.Max(shotOrigin.y, minimumY);
            return shotOrigin;
        }

        public Transform GetVisualShotOrigin(uint weaponId, bool isFirstPerson)
        {
            if (!isFirstPerson)
            {
                bool useThirdPersonRightHand = m_UsesOrbViewmodel ||
                    weaponId == WeaponManager.SecondaryWeaponId;
                var thirdPersonOrigin = useThirdPersonRightHand
                    ? m_ThirdPersonRightHandShotOrigin
                    : m_ThirdPersonLeftHandShotOrigin;
                return thirdPersonOrigin != null ? thirdPersonOrigin : VisualShotOrigin3P;
            }

            bool useRightHand = weaponId == WeaponManager.SecondaryWeaponId;
            var animatedOrigin = useRightHand || m_UsesOrbViewmodel
                ? m_FirstPersonRightHandShotOrigin : m_FirstPersonLeftHandShotOrigin;
            if (animatedOrigin != null)
                return animatedOrigin;

            var origin = useRightHand ? m_RightHandShotOrigin : m_LeftHandShotOrigin;
            if (origin != null)
            {
                // Keep projectile-origin marker changes live while playing.
                origin.localPosition = GetHandShotOffset(weaponId);
                origin.position = ApplyShotOriginClearance(origin.position, weaponId);
                return origin;
            }

            return VisualShotOrigin1P;
        }

        internal Vector3 ProjectViewmodelEffectToWorld(Vector3 position)
        {
            if (!m_ViewmodelCamera || !m_PlayerCamera)
                return position;

            return m_PlayerCamera.ViewportToWorldPoint(m_ViewmodelCamera.WorldToViewportPoint(position));
        }

        internal bool UsesViewmodelCamera => m_ViewmodelCamera != null;

        internal Task<FirstPersonLaunchPose> CaptureFirstPersonLaunch(uint tick, bool rightHand,
            Vector3? sampledProjectilePosition = null)
        {
            if (m_FirstPersonLaunches.TryGetValue(tick, out var existing))
                return existing;

            var hand = GetVisualShotOrigin(rightHand ? WeaponManager.SecondaryWeaponId
                : WeaponManager.PrimaryWeaponId, true);
            var completion = new TaskCompletionSource<FirstPersonLaunchPose>();
            m_FirstPersonLaunches.Add(tick, completion.Task);
            m_FirstPersonLaunchTicks.Enqueue(tick);
            if (m_FirstPersonLaunchTicks.Count > 16)
                m_FirstPersonLaunches.Remove(m_FirstPersonLaunchTicks.Dequeue());
            if (sampledProjectilePosition is Vector3 projectilePosition && hand)
            {
                Vector3 flashPosition = UsesViewmodelCamera && m_PlayerCamera != null
                    ? m_ViewmodelCamera.ViewportToWorldPoint(m_PlayerCamera.WorldToViewportPoint(projectilePosition))
                    : projectilePosition;
                completion.SetResult(new FirstPersonLaunchPose(flashPosition, hand.rotation,
                    projectilePosition, UsesViewmodelCamera));
            }
            else
            {
                m_PendingFirstPersonLaunches.Add((hand, completion));
            }
            return completion.Task;
        }

        internal bool TryGetFirstPersonLaunch(uint tick, out Task<FirstPersonLaunchPose> launch) =>
            m_FirstPersonLaunches.TryGetValue(tick, out launch);

        private void CompleteFirstPersonLaunches()
        {
            foreach (var pending in m_PendingFirstPersonLaunches)
            {
                var origin = pending.Hand ? pending.Hand : transform;
                var position = origin.position;
                pending.Completion.TrySetResult(new FirstPersonLaunchPose(position, origin.rotation,
                    ProjectViewmodelEffectToWorld(position), UsesViewmodelCamera));
            }
            m_PendingFirstPersonLaunches.Clear();
        }

        private void OnDrawGizmosSelected()
        {
            DrawProjectileOriginGizmo(m_LeftHandProjectileOrigin,
                new Color(0.2f, 0.8f, 1f, 1f));
            DrawProjectileOriginGizmo(m_RightHandProjectileOrigin,
                new Color(1f, 0.55f, 0.15f, 1f));
        }

        private static void DrawProjectileOriginGizmo(Transform origin, Color colour)
        {
            if (origin == null) return;
            Gizmos.color = colour;
            Gizmos.DrawSphere(origin.position, 0.035f);
            Gizmos.DrawLine(origin.position, origin.position + origin.forward * 0.3f);
        }
        
        private void LateUpdate()
        {
            if (Role == MultiplayerRole.ClientOwned && m_PlayerCamera && CameraTarget && m_Controller)
            {
                float near = m_PlayerCamera.nearClipPlane;
                float halfHeight = near * Mathf.Tan(m_PlayerCamera.fieldOfView * Mathf.Deg2Rad * 0.5f);
                float halfWidth = halfHeight * m_PlayerCamera.aspect;
                float clearanceRadius = Mathf.Sqrt(near * near + halfHeight * halfHeight + halfWidth * halfWidth);
                Vector3 desired = CameraTarget.position;
                m_ResizeViewmodelHeightOffset = 0f;
                if (GameSettings.Instance?.MenuOwnsPointer == false)
                {
                    float eyeHeight = desired.y - m_Controller.CharacterController.bounds.min.y;
                    float resizeOffset = m_FirstPersonResizeMotion.Advance(m_ManualScaleMultiplier,
                        eyeHeight, Time.deltaTime, out m_ResizeHandOffset);
                    if (!Mathf.Approximately(resizeOffset, 0f))
                    {
                        Vector3 safeEye = m_Controller.GetClearCameraPosition(
                            desired + Vector3.up * resizeOffset, clearanceRadius);
                        m_ResizeViewmodelHeightOffset = Mathf.Clamp(safeEye.y - desired.y,
                            Mathf.Min(0f, resizeOffset), Mathf.Max(0f, resizeOffset));
                        desired = safeEye;
                    }
                }
                else
                {
                    m_FirstPersonResizeMotion = default;
                    m_ResizeHandOffset = Vector3.zero;
                }
                if (m_CameraShake != null)
                {
                    m_CameraShake.Sample(CameraTarget, Time.unscaledDeltaTime, out var shakeOffset, out var shakeRotation);
                    desired += shakeOffset;
                    m_PlayerCamera.transform.localRotation = shakeRotation;
                }
                m_PlayerCamera.transform.position = m_Controller.GetClearCameraPosition(desired, clearanceRadius);
            }

            if (Role == MultiplayerRole.ClientOwned && m_ViewmodelCamera && m_OwnerVisuals.activeSelf)
            {
                if (TryReadGhostComponentData<PredictedPlayerGhost>(out var viewmodelPlayer))
                    UpdateFirstPersonMotion(in viewmodelPlayer, Time.deltaTime);
                ApplyFirstPersonHandOffset();
            }
            CompleteFirstPersonLaunches();

            // This logic is for visual clients only
            if ((Role != MultiplayerRole.ClientProxy && Role != MultiplayerRole.ClientOwned) || m_Animator3P == null)
            {
                return;
            }

            var predictedPlayerGhost = ReadGhostComponentData<PredictedPlayerGhost>();
            var controllerState = predictedPlayerGhost.ControllerState;
            UpdateLargeFootsteps(in predictedPlayerGhost);
            
            // matches vertical angle value in ClientInputReaderSystem
            float normalizedPitch = controllerState.PitchDegrees / 85f;
            
            if (m_Animator3P.isActiveAndEnabled && m_Animator3P.isInitialized)
            {
                m_Animator3P.SetFloat(AimPitchHash, normalizedPitch);
                UpdateThirdPersonOrb();
            }
            UpdateOrbFire(in predictedPlayerGhost);

            // Animator root curves are evaluated after the GhostBridge client
            // update. Correct the visual root here so shoot/jump clips cannot
            // rotate or offset the whole remote character for the rendered frame.
            if (m_OtherPlayerVisuals != null)
            {
                ResetThirdPersonVisualRoot();
                if (predictedPlayerGhost.CurrentHealth > 0f && m_WizardBoots &&
                    m_OtherPlayerVisuals.activeInHierarchy)
                    GroundWizardVisual(in controllerState);
            }
            if (m_ResizeEffects)
                m_ResizeEffects.Tick(Time.deltaTime, m_ShowResizeEchoes);
        }

        private void UpdateLargeFootsteps(in PredictedPlayerGhost player)
        {
            if (Role != MultiplayerRole.ClientProxy || player.CurrentHealth <= 0f ||
                player.SizeState != LargeSizeState || player.ControllerState.MovementType != MovementType.Standing)
            {
                m_TrackingLargeFootsteps = false;
                return;
            }

            Vector3 position = transform.position;
            Vector3 delta = position - m_LastFootstepPosition;
            m_LastFootstepPosition = position;
            delta.y = 0f;
            const float stride = 2.35f;
            if (!m_TrackingLargeFootsteps || delta.sqrMagnitude > stride * stride)
            {
                m_TrackingLargeFootsteps = true;
                m_FootstepTravel = stride * 0.56f;
                return;
            }

            m_FootstepTravel += delta.magnitude;
            if (m_FootstepTravel >= stride)
            {
                m_FootstepTravel -= stride;
                GameplayCameraShake.LargeFootstep(position);
            }
        }

        private void GroundWizardVisual(in ControllerState state)
        {
            bool resizing = !Mathf.Approximately(m_VisualScaleMultiplier, m_ManualScaleMultiplier);
            bool standing = state.MovementType == MovementType.Standing;
            bool justLostContact = resizing && state.MovementType == MovementType.Falling &&
                state.PreviousMovementType == MovementType.Standing;
            if ((!standing && !justLostContact) || (!m_WizardBoots.isVisible && !resizing))
                return;

            float groundHeight = GetWizardCapsuleBottom();
            if (TryReadGhostComponentData<PredictedPlayerControllerConsts>(out var config) &&
                TryGetWizardFloorHeight(config.ControllerConsts.GroundLayers, out float floorHeight))
                groundHeight = floorHeight;
            else if (!standing)
                return;

            AlignWizardBootsToGround(groundHeight);
        }

        private void UpdateThirdPersonOrb()
        {
            if (!m_ThirdPersonOrb)
                return;

            int upperLayer = m_Animator3P.GetLayerIndex("Upper Body Cast");
            if (upperLayer < 0)
                return;

            int action = (m_Animator3P.IsInTransition(upperLayer)
                ? m_Animator3P.GetNextAnimatorStateInfo(upperLayer)
                : m_Animator3P.GetCurrentAnimatorStateInfo(upperLayer)).shortNameHash;
            int body = (m_Animator3P.IsInTransition(0)
                ? m_Animator3P.GetNextAnimatorStateInfo(0)
                : m_Animator3P.GetCurrentAnimatorStateInfo(0)).shortNameHash;
            bool idle = body == OrbLegacyIdleHash || body == OrbPalmIdleHash ||
                (body == OrbLocomotionHash && Mathf.Abs(m_Animator3P.GetFloat(OrbForwardSpeedHash)) < 0.08f &&
                 Mathf.Abs(m_Animator3P.GetFloat(OrbStrafeSpeedHash)) < 0.08f);
            bool showOrb = action == OrbReloadHash || (action == OrbReadyHash && idle);
            if (m_ThirdPersonOrb.activeSelf != showOrb)
                m_ThirdPersonOrb.SetActive(showOrb);
        }

        private void UpdateOrbFire(in PredictedPlayerGhost state)
        {
            bool reloading = GetWizardReloadTimeRemaining(in state) > 0f;
            SetOrbFire(m_FirstPersonOrbEffect, reloading);
            SetOrbFire(m_ThirdPersonOrbEffect, reloading);
        }

        private static void SetOrbFire(VisualEffect effect, bool enabled)
        {
            if (effect && effect.HasBool(OrbFireToggle) && effect.GetBool(OrbFireToggle) != enabled)
                effect.SetBool(OrbFireToggle, enabled);
        }

        private bool TryGetWizardFloorHeight(LayerMask groundLayers, out float floorHeight)
        {
            floorHeight = 0f;
            var capsule = Controller.CharacterController;
            var bottom = transform.TransformPoint(new Vector3(capsule.center.x,
                GetWizardCapsuleBottom(), capsule.center.z));
            float range = 0.22f * Mathf.Abs(transform.lossyScale.y / m_ManualScaleMultiplier);
            int count = UnityEngine.Physics.RaycastNonAlloc(bottom + Vector3.up * range, Vector3.down,
                m_WizardFloorHits, range * 2f, groundLayers, QueryTriggerInteraction.Ignore);
            float nearest = float.PositiveInfinity;
            for (int i = 0; i < count; i++)
            {
                var hit = m_WizardFloorHits[i];
                if (hit.normal.y < 0.5f || hit.collider.transform.IsChildOf(transform))
                    continue;
                if (GhostGameObject.TryFindGhostGameObject(hit.collider.gameObject, out var ghost) &&
                    !GhostGameObject.BroadClientServerRolesMatch(ghost.Role, Role))
                    continue;

                float distance = Mathf.Abs(hit.point.y - bottom.y);
                if (distance >= nearest)
                    continue;
                nearest = distance;
                floorHeight = transform.InverseTransformPoint(hit.point).y;
            }
            return nearest < float.PositiveInfinity;
        }

        private void AlignWizardBootsToGround(float groundHeight)
        {
            if (!m_WizardBootPose)
                m_WizardBootPose = new Mesh { name = "Wizard boot pose" };

            // BakeMesh includes the renderer scale by default.
            m_WizardBoots.BakeMesh(m_WizardBootPose);
            m_WizardBootPose.GetVertices(m_WizardBootVertices);
            if (m_WizardBootVertices.Count == 0)
                return;

            var boots = m_WizardBoots.transform;
            var bootsToPlayer = transform.worldToLocalMatrix *
                Matrix4x4.TRS(boots.position, boots.rotation, Vector3.one);
            float soleHeight = float.PositiveInfinity;
            foreach (Vector3 vertex in m_WizardBootVertices)
                soleHeight = Mathf.Min(soleHeight, bootsToPlayer.MultiplyPoint3x4(vertex).y);

            var visual = m_OtherPlayerVisuals.transform;
            visual.localPosition += Vector3.up * (groundHeight - soleHeight);
        }

        private float GetWizardCapsuleBottom()
        {
            var capsule = Controller.CharacterController;
            return capsule.center.y - capsule.height * 0.5f;
        }

        public override void OnGhostLinked()
        {
            bool isClientOwned = (Role == MultiplayerRole.ClientOwned);
            if (Role != MultiplayerRole.Server)
                m_VisualScaleMultiplier = GetTargetScaleMultiplier(ReadGhostComponentData<PredictedPlayerGhost>());
            m_OwnerVisuals.SetActive(isClientOwned);
            m_OtherPlayerVisuals.SetActive(!isClientOwned);

            if (Role != MultiplayerRole.Server)
            {
                ConfigureWizardVisuals();
                ConfigureResizeEffects(isClientOwned);
                CreateReflectGlow();
                CreateGraceShieldSilhouette();
                CreatePingSilhouette();
                CreateActiveCamoMirage(isClientOwned, GetUtilityCard(UtilityAbility.ActiveCamo));
            }

            if (Role != MultiplayerRole.Server &&
                TryReadGhostComponentData<GhostOwner>(out var ghostOwner))
            {
                ApplyPlayerColor(GetPlayerColor(ghostOwner.NetworkId));
                ApplyWizardAppearance(WizardAppearance.ForPlayer(ghostOwner.NetworkId));
            }

            if (Role != MultiplayerRole.Server)
            {
                _animatorCharacter = GetComponent<Animator>();
                // spawn SFX
                if (m_SpawnSFX != null)
                {
                    GameManager.Instance.SoundSystem.CreateEmitter(m_SpawnSFX, transform.position);
                }
            }

            if (isClientOwned)
            {
                var predictedPlayer = ReadGhostComponentData<PredictedPlayerGhost>();
                PlayerIndex = predictedPlayer.InputIndex;
                // create camera
                CreateClientCamera();

                // Add AudioListener to client position and ensure all other AudioListeners are disabled
                var audioListeners = Resources.FindObjectsOfTypeAll<AudioListener>();
                foreach (var a in audioListeners)
                {
                    a.enabled = false;
                }
                m_OwnerVisuals.AddComponent<AudioListener>();
                
                // Attach the listener to the player model rather than the camera
                GameManager.Instance.SoundSystem.SetListenerTransform(m_OwnerVisuals.transform);    
            }
            else if (Role == MultiplayerRole.ClientProxy)
            {
                // no physics required
                Controller.CharacterController.enabled = false;
            }

            gameObject.layer = (Role == MultiplayerRole.Server)
                ? (int)LayerIndex.ServerPlayer
                : (int)LayerIndex.ClientPlayer;

            // Host mode creates authoritative server and predicted client copies
            // in the same Unity physics scene. They occupy the same position and
            // must not collide with one another.
            if (Role == MultiplayerRole.Server)
            {
                Controller.SetExcludeLayers(LayerMask.GetMask("ClientPlayer"));
            }
            else if (Role == MultiplayerRole.ClientOwned)
            {
                Controller.SetExcludeLayers(LayerMask.GetMask("ServerPlayer"));
            }

            PlayerGhostManager.TryGetInstanceByRole(Role, out var playerManager);
            playerManager.Register(this);
        }

        private void ConfigureResizeEffects(bool isClientOwned)
        {
            if (m_Animator3P)
            {
                foreach (var renderer in m_Animator3P.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    if (renderer.name.StartsWith("Boots", StringComparison.Ordinal))
                    {
                        m_WizardBoots = renderer;
                        break;
                    }
                }
            }

            var visual = isClientOwned ? m_OwnerVisuals : m_OtherPlayerVisuals;
            var echoSources = new List<SkinnedMeshRenderer>();
            foreach (var renderer in visual.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                string meshName = renderer.name;
                if (meshName.StartsWith("BaseMesh", StringComparison.Ordinal) ||
                    meshName.StartsWith("Boots", StringComparison.Ordinal) ||
                    meshName.StartsWith("Robe", StringComparison.Ordinal) ||
                    meshName.StartsWith("Hat", StringComparison.Ordinal))
                    echoSources.Add(renderer);
            }

            m_ResizeEffects = gameObject.AddComponent<WizardResizeEffects>();
            int layer = isClientOwned ? (int)LayerIndex.FirstPersonOverlay : visual.layer;
            m_ResizeEffects.Configure(echoSources.ToArray(), layer);
        }

        private void ConfigureWizardVisuals()
        {
            m_UsesOrbViewmodel = m_OwnerVisuals.TryGetComponent(out m_OrbViewmodel);
            m_FirstPersonLeftHandShotOrigin = FindDescendant(m_OwnerVisuals, "WizardLeftHandEffectOrigin");
            m_FirstPersonRightHandShotOrigin = FindDescendant(m_OwnerVisuals, "WizardRightHandEffectOrigin");
            m_ThirdPersonLeftHandShotOrigin = FindDescendant(
                m_OtherPlayerVisuals, "Left_Hand_End");
            m_ThirdPersonRightHandShotOrigin = FindDescendant(
                m_OtherPlayerVisuals, "Right_Hand_End");

            if (!m_HideWeaponVisuals)
            {
                return;
            }

            HideWeaponRoots(m_OwnerVisuals);
            HideWeaponRoots(m_OtherPlayerVisuals);
        }

        private void CreateReflectGlow()
        {
            var glowObject = new GameObject("Reflect Shield Glow");
            glowObject.transform.SetParent(transform, false);
            glowObject.transform.localPosition = Vector3.up;
            m_ReflectGlow = glowObject.AddComponent<Light>();
            m_ReflectGlow.type = LightType.Point;
            m_ReflectGlow.color = m_ReflectGlowColour;
            m_ReflectGlow.intensity = m_ReflectGlowIntensity;
            m_ReflectGlow.range = m_ReflectGlowRange;
            m_ReflectGlow.shadows = LightShadows.None;
            m_ReflectGlow.enabled = false;

            Shader shieldShader = Shader.Find("MultiplayerJam/Reflect Energy Shield");
            if (shieldShader == null)
            {
                Debug.LogWarning("Reflect energy shield shader could not be found.");
                return;
            }

            var shieldObject = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            shieldObject.name = "Reflect Energy Shield";
            shieldObject.transform.SetParent(transform, false);
            shieldObject.transform.localPosition = m_ReflectShieldOffset;
            shieldObject.transform.localScale = m_ReflectShieldScale;

            var shieldCollider = shieldObject.GetComponent<Collider>();
            if (shieldCollider != null)
            {
                shieldCollider.enabled = false;
                Destroy(shieldCollider);
            }

            m_ReflectShieldRenderer = shieldObject.GetComponent<MeshRenderer>();
            m_ReflectShieldRenderer.shadowCastingMode =
                UnityEngine.Rendering.ShadowCastingMode.Off;
            m_ReflectShieldRenderer.receiveShadows = false;
            m_ReflectShieldMaterial = new Material(shieldShader)
            {
                name = "Runtime Reflect Energy Shield Material"
            };
            m_ReflectShieldMaterial.SetColor("_ShieldColor", m_ReflectShieldColour);
            m_ReflectShieldRenderer.sharedMaterial = m_ReflectShieldMaterial;
            m_ReflectShieldRenderer.enabled = false;
        }

        private void CreateGraceShieldSilhouette()
        {
            Shader shieldShader = Shader.Find("MultiplayerJam/Reflect Energy Shield");
            if (shieldShader == null)
            {
                Debug.LogWarning("Overshield silhouette shader could not be found.");
                return;
            }

            m_GraceShieldMaterial = new Material(shieldShader)
            {
                name = "Runtime Yellow Overshield Silhouette Material"
            };
            m_GraceShieldMaterial.SetColor("_ShieldColor", m_GraceShieldColour);
            m_GraceShieldMaterial.SetFloat("_RimPower", 1.65f);
            m_GraceShieldMaterial.SetFloat("_PulseSpeed", 5f);
            m_GraceShieldMaterial.SetFloat("_WaveScale", 5f);
            m_GraceShieldMaterial.SetFloat("_ShellThickness",
                m_GraceShieldShellThickness);

            CreateGraceShieldSilhouette(m_OwnerVisuals);
            CreateGraceShieldSilhouette(m_OtherPlayerVisuals);
        }

        private void CreateGraceShieldSilhouette(GameObject visualRoot)
        {
            if (visualRoot == null || m_GraceShieldMaterial == null)
            {
                return;
            }

            // Take a snapshot before adding shells so they cannot be cloned again.
            Renderer[] sourceRenderers =
                visualRoot.GetComponentsInChildren<Renderer>(true);
            foreach (Renderer sourceRenderer in sourceRenderers)
            {
                Renderer shellRenderer = sourceRenderer switch
                {
                    SkinnedMeshRenderer skinnedRenderer =>
                        CreateSkinnedOvershieldShell(skinnedRenderer),
                    MeshRenderer meshRenderer =>
                        CreateMeshOvershieldShell(meshRenderer),
                    _ => null
                };

                if (shellRenderer == null)
                {
                    continue;
                }

                ConfigureOvershieldShell(sourceRenderer, shellRenderer);
                m_GraceShieldRenderers.Add(new OvershieldRendererPair
                {
                    Source = sourceRenderer,
                    Shell = shellRenderer
                });
            }
        }

        private SkinnedMeshRenderer CreateSkinnedOvershieldShell(
            SkinnedMeshRenderer source)
        {
            if (source.sharedMesh == null)
            {
                return null;
            }

            GameObject shellObject = CreateOvershieldShellObject(source);
            var shell = shellObject.AddComponent<SkinnedMeshRenderer>();
            shell.sharedMesh = source.sharedMesh;
            shell.rootBone = source.rootBone;
            shell.bones = source.bones;
            shell.quality = source.quality;
            shell.updateWhenOffscreen = source.updateWhenOffscreen;
            Bounds shellBounds = source.localBounds;
            shellBounds.Expand(m_GraceShieldShellThickness * 2f + 0.04f);
            shell.localBounds = shellBounds;
            return shell;
        }

        private MeshRenderer CreateMeshOvershieldShell(MeshRenderer source)
        {
            if (!source.TryGetComponent(out MeshFilter sourceFilter) ||
                sourceFilter.sharedMesh == null)
            {
                return null;
            }

            GameObject shellObject = CreateOvershieldShellObject(source);
            var shellFilter = shellObject.AddComponent<MeshFilter>();
            shellFilter.sharedMesh = sourceFilter.sharedMesh;
            return shellObject.AddComponent<MeshRenderer>();
        }

        private static GameObject CreateOvershieldShellObject(Renderer source)
        {
            var shellObject = new GameObject(
                $"{source.gameObject.name} Overshield Silhouette");
            shellObject.layer = source.gameObject.layer;
            shellObject.transform.SetParent(source.transform, false);
            shellObject.transform.localPosition = Vector3.zero;
            shellObject.transform.localRotation = Quaternion.identity;
            shellObject.transform.localScale = Vector3.one;
            return shellObject;
        }

        private void ConfigureOvershieldShell(Renderer source, Renderer shell)
        {
            int materialCount = Mathf.Max(1, source.sharedMaterials.Length);
            var shellMaterials = new Material[materialCount];
            for (int i = 0; i < shellMaterials.Length; i++)
            {
                shellMaterials[i] = m_GraceShieldMaterial;
            }

            shell.sharedMaterials = shellMaterials;
            shell.shadowCastingMode =
                UnityEngine.Rendering.ShadowCastingMode.Off;
            shell.receiveShadows = false;
            shell.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
            shell.reflectionProbeUsage =
                UnityEngine.Rendering.ReflectionProbeUsage.Off;
            shell.allowOcclusionWhenDynamic = false;
            shell.sortingLayerID = source.sortingLayerID;
            shell.sortingOrder = source.sortingOrder + 1;
            shell.enabled = false;
        }

        private void UpdateGraceShieldSilhouette(bool active,
            float shieldAmount, float shieldMaximum)
        {
            if (m_GraceShieldMaterial != null)
            {
                float strength = shieldMaximum > 0f
                    ? Mathf.Clamp01(shieldAmount / shieldMaximum)
                    : 1f;
                Color colour = m_GraceShieldColour;
                colour.a *= Mathf.Lerp(0.72f, 1f, strength);
                m_GraceShieldMaterial.SetColor("_ShieldColor", colour);
            }

            foreach (OvershieldRendererPair pair in m_GraceShieldRenderers)
            {
                if (pair.Shell == null)
                {
                    continue;
                }

                pair.Shell.enabled = active && pair.Source != null &&
                                     pair.Source.enabled &&
                                     pair.Source.gameObject.activeInHierarchy;
            }
        }

        private void CreatePingSilhouette()
        {
            Shader pingShader = Shader.Find("MultiplayerJam/Ping Silhouette");
            if (pingShader == null)
            {
                Debug.LogWarning("Ping silhouette shader could not be found.");
                return;
            }

            m_PingSilhouetteMaterial = new Material(pingShader)
            {
                name = "Runtime Ping Silhouette Material"
            };
            m_PingSilhouetteMaterial.SetColor("_PingColor",
                m_PingSilhouetteColour);
            m_PingSilhouetteMaterial.SetFloat("_ShellThickness",
                m_PingSilhouetteThickness);

            if (m_OtherPlayerVisuals == null)
            {
                return;
            }

            Renderer[] sourceRenderers =
                m_OtherPlayerVisuals.GetComponentsInChildren<Renderer>(true);
            foreach (Renderer sourceRenderer in sourceRenderers)
            {
                if (IsGraceShieldShell(sourceRenderer))
                {
                    continue;
                }

                Renderer shellRenderer = sourceRenderer switch
                {
                    SkinnedMeshRenderer skinnedRenderer =>
                        CreateSkinnedOvershieldShell(skinnedRenderer),
                    MeshRenderer meshRenderer =>
                        CreateMeshOvershieldShell(meshRenderer),
                    _ => null
                };

                if (shellRenderer == null)
                {
                    continue;
                }

                shellRenderer.gameObject.name =
                    $"{sourceRenderer.gameObject.name} Ping Silhouette";
                ConfigurePingShell(sourceRenderer, shellRenderer);
                m_PingSilhouetteRenderers.Add(new OvershieldRendererPair
                {
                    Source = sourceRenderer,
                    Shell = shellRenderer
                });
            }
        }

        private void CreateActiveCamoMirage(bool firstPerson, Cards.CardModifierDefinition activeCamoCard)
        {
            Shader camoShader = m_ActiveCamoMirageShader != null
                ? m_ActiveCamoMirageShader
                : Shader.Find("MultiplayerJam/Active Camo Mirage");
            if (camoShader == null)
            {
                Debug.LogWarning("Active Camo mirage shader could not be found.");
                return;
            }

            m_ActiveCamoMirageMaterial = new Material(camoShader)
            {
                name = "Runtime Active Camo Mirage Material"
            };
            m_ActiveCamoMirageMaterial.SetColor("_MirageTint",
                activeCamoCard?.UtilityMirageTint ?? m_ActiveCamoMirageTint);
            m_ActiveCamoMirageMaterial.SetFloat("_DistortionStrength",
                activeCamoCard?.UtilityMirageDistortion ??
                m_ActiveCamoDistortion);
            m_ActiveCamoMirageMaterial.SetFloat("_MirageOpacity",
                activeCamoCard?.UtilityMirageOpacity ?? m_ActiveCamoOpacity);
            m_ActiveCamoMirageMaterial.SetFloat("_WobbleStrength",
                activeCamoCard?.UtilityMirageWobble ?? m_ActiveCamoWobble);
            var pipelineAsset = UnityEngine.Rendering.GraphicsSettings
                .currentRenderPipeline as
                UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset;
            m_ActiveCamoMirageMaterial.SetFloat("_UseSceneColor",
                !firstPerson && pipelineAsset != null && pipelineAsset.supportsCameraOpaqueTexture
                    ? 1f
                    : 0f);
            m_ActiveCamoMirageMaterial.SetFloat("_FirstPerson", firstPerson ? 1f : 0f);

            if (firstPerson)
            {
                // URP overlay cameras do not copy opaque colour. Use the same animated
                // mirage material with its scene-colour-independent shimmer in this pass.
                foreach (var renderer in m_OwnerVisuals.GetComponentsInChildren<Renderer>(true))
                {
                    if (renderer is not (MeshRenderer or SkinnedMeshRenderer) ||
                        IsGraceShieldShell(renderer) || IsPingSilhouetteShell(renderer))
                        continue;

                    m_FirstPersonCamoRenderers.Add(new FirstPersonCamoRenderer { Renderer = renderer });
                }
                return;
            }

            if (m_OtherPlayerVisuals == null)
            {
                return;
            }

            Renderer[] sourceRenderers =
                m_OtherPlayerVisuals.GetComponentsInChildren<Renderer>(true);
            foreach (Renderer sourceRenderer in sourceRenderers)
            {
                if (IsGraceShieldShell(sourceRenderer) ||
                    IsPingSilhouetteShell(sourceRenderer))
                {
                    continue;
                }

                Renderer shellRenderer = sourceRenderer switch
                {
                    SkinnedMeshRenderer skinnedRenderer =>
                        CreateSkinnedOvershieldShell(skinnedRenderer),
                    MeshRenderer meshRenderer =>
                        CreateMeshOvershieldShell(meshRenderer),
                    _ => null
                };
                if (shellRenderer == null)
                {
                    continue;
                }

                shellRenderer.gameObject.name =
                    $"{sourceRenderer.gameObject.name} Active Camo Mirage";
                int materialCount = Mathf.Max(1,
                    sourceRenderer.sharedMaterials.Length);
                var shellMaterials = new Material[materialCount];
                for (int i = 0; i < materialCount; i++)
                {
                    shellMaterials[i] = m_ActiveCamoMirageMaterial;
                }
                shellRenderer.sharedMaterials = shellMaterials;
                shellRenderer.shadowCastingMode =
                    UnityEngine.Rendering.ShadowCastingMode.Off;
                shellRenderer.receiveShadows = false;
                shellRenderer.lightProbeUsage =
                    UnityEngine.Rendering.LightProbeUsage.Off;
                shellRenderer.reflectionProbeUsage =
                    UnityEngine.Rendering.ReflectionProbeUsage.Off;
                shellRenderer.allowOcclusionWhenDynamic = false;
                shellRenderer.sortingLayerID = sourceRenderer.sortingLayerID;
                shellRenderer.sortingOrder = sourceRenderer.sortingOrder + 3;
                shellRenderer.enabled = false;
                m_ActiveCamoRenderers.Add(new OvershieldRendererPair
                {
                    Source = sourceRenderer,
                    Shell = shellRenderer
                });
            }
        }

        private void UpdateActiveCamoMirage(bool active)
        {
            bool stateChanged = active != m_WasActiveCamoActive;
            if (stateChanged)
                UpdateFirstPersonCamoMaterials(active);

            foreach (OvershieldRendererPair pair in m_ActiveCamoRenderers)
            {
                if (pair.Source == null || pair.Shell == null)
                {
                    continue;
                }

                if (stateChanged && active)
                {
                    pair.SourceEnabledBeforeCamo = pair.Source.enabled;
                }

                if (active)
                {
                    pair.Source.enabled = false;
                    pair.Shell.enabled = pair.SourceEnabledBeforeCamo &&
                        pair.Source.gameObject.activeInHierarchy;
                }
                else
                {
                    pair.Shell.enabled = false;
                    if (stateChanged)
                    {
                        pair.Source.enabled = pair.SourceEnabledBeforeCamo;
                    }
                }
            }

            m_WasActiveCamoActive = active;
        }

        private void UpdateFirstPersonCamoMaterials(bool active)
        {
            foreach (var entry in m_FirstPersonCamoRenderers)
            {
                if (!entry.Renderer)
                    continue;

                if (active)
                {
                    entry.OriginalMaterials = entry.Renderer.sharedMaterials;
                    if (entry.MirageMaterials == null || entry.MirageMaterials.Length != entry.OriginalMaterials.Length)
                    {
                        entry.MirageMaterials = new Material[entry.OriginalMaterials.Length];
                        for (int i = 0; i < entry.MirageMaterials.Length; i++)
                            entry.MirageMaterials[i] = m_ActiveCamoMirageMaterial;
                    }
                    entry.Renderer.sharedMaterials = entry.MirageMaterials;
                }
                else if (entry.OriginalMaterials != null)
                {
                    entry.Renderer.sharedMaterials = entry.OriginalMaterials;
                    entry.OriginalMaterials = null;
                }
            }
        }

        private bool IsGraceShieldShell(Renderer candidate)
        {
            foreach (OvershieldRendererPair pair in m_GraceShieldRenderers)
            {
                if (pair.Shell == candidate)
                {
                    return true;
                }
            }

            return false;
        }

        private bool IsPingSilhouetteShell(Renderer candidate)
        {
            foreach (OvershieldRendererPair pair in m_PingSilhouetteRenderers)
            {
                if (pair.Shell == candidate)
                {
                    return true;
                }
            }

            return false;
        }

        private void ConfigurePingShell(Renderer source, Renderer shell)
        {
            int materialCount = Mathf.Max(1, source.sharedMaterials.Length);
            var shellMaterials = new Material[materialCount];
            for (int i = 0; i < shellMaterials.Length; i++)
            {
                shellMaterials[i] = m_PingSilhouetteMaterial;
            }

            shell.sharedMaterials = shellMaterials;
            shell.shadowCastingMode =
                UnityEngine.Rendering.ShadowCastingMode.Off;
            shell.receiveShadows = false;
            shell.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
            shell.reflectionProbeUsage =
                UnityEngine.Rendering.ReflectionProbeUsage.Off;
            shell.allowOcclusionWhenDynamic = false;
            shell.sortingLayerID = source.sortingLayerID;
            shell.sortingOrder = source.sortingOrder + 2;
            shell.enabled = false;
        }

        private void UpdatePingSilhouette(bool active)
        {
            foreach (OvershieldRendererPair pair in m_PingSilhouetteRenderers)
            {
                if (pair.Shell == null)
                {
                    continue;
                }

                pair.Shell.enabled = active && pair.Source != null &&
                                     pair.Source.enabled &&
                                     pair.Source.gameObject.activeInHierarchy;
            }
        }

        private static Transform FindDescendant(GameObject root, string childName)
        {
            if (root == null)
            {
                return null;
            }

            foreach (var child in root.GetComponentsInChildren<Transform>(true))
            {
                if (child.name == childName)
                {
                    return child;
                }
            }

            return null;
        }

        private static void HideWeaponRoots(GameObject visualRoot)
        {
            if (visualRoot == null)
            {
                return;
            }

            // Keep the arm and hand meshes, hiding only the weapon roots.
            foreach (var child in visualRoot.GetComponentsInChildren<Transform>(true))
            {
                if (child.name == "Robot_Weapon_A" || child.name == "Pfb_assaultRifle")
                {
                    child.gameObject.SetActive(false);
                }
            }
        }

        private static Color GetPlayerColor(int networkId)
        {
            // A golden-ratio hue step remains deterministic on every client while
            // keeping adjacent network IDs visually distinct without a fixed palette limit.
            float hue = Mathf.Repeat((Mathf.Max(1, networkId) - 1) *
                                     GoldenRatioConjugate, 1f);
            return Color.HSVToRGB(hue, 0.7f, 1f);
        }

        private void ApplyPlayerColor(Color playerColor)
        {
            ApplyPlayerColor(m_OwnerVisuals, playerColor);
            ApplyPlayerColor(m_OtherPlayerVisuals, playerColor);
        }

        public void ApplyWizardAppearance(WizardAppearance appearance)
        {
            appearance.ApplyTo(m_OwnerVisuals);
            appearance.ApplyTo(m_OtherPlayerVisuals);
        }

        private static void ApplyPlayerColor(GameObject visualRoot, Color playerColor)
        {
            if (visualRoot == null)
            {
                return;
            }

            var propertyBlock = new MaterialPropertyBlock();
            foreach (var visualRenderer in
                     visualRoot.GetComponentsInChildren<Renderer>(true))
            {
                var materials = visualRenderer.sharedMaterials;
                for (int materialIndex = 0; materialIndex < materials.Length; materialIndex++)
                {
                    var material = materials[materialIndex];
                    if (material == null ||
                        !material.name.StartsWith("M_Armature_", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    visualRenderer.GetPropertyBlock(propertyBlock, materialIndex);
                    if (material.HasProperty(s_BaseColorProperty))
                    {
                        propertyBlock.SetColor(s_BaseColorProperty, playerColor);
                    }
                    if (material.HasProperty(s_ColorProperty))
                    {
                        propertyBlock.SetColor(s_ColorProperty, playerColor);
                    }
                    visualRenderer.SetPropertyBlock(propertyBlock, materialIndex);
                    propertyBlock.Clear();
                }
            }
        }

        public override void OnGhostPreDestroy()
        {
            foreach (var pending in m_PendingFirstPersonLaunches)
                pending.Completion.TrySetCanceled();
            m_PendingFirstPersonLaunches.Clear();
            if (m_WizardBootPose)
                Destroy(m_WizardBootPose);
            ClearMirrorDecoys();
            if (Role == MultiplayerRole.ClientOwned)
            {
                s_LocalPingScanActive = false;
            }
            if (m_ReflectShieldMaterial != null)
            {
                Destroy(m_ReflectShieldMaterial);
            }
            if (m_GraceShieldMaterial != null)
            {
                Destroy(m_GraceShieldMaterial);
            }
            if (m_PingSilhouetteMaterial != null)
            {
                Destroy(m_PingSilhouetteMaterial);
            }
            if (m_ActiveCamoMirageMaterial != null)
            {
                Destroy(m_ActiveCamoMirageMaterial);
            }

            if (PlayerGhostManager.TryGetInstanceByRole(Role, out var playerManager))
            {
                playerManager.Unregister(this);
            }
        }

        void AttachPlayerViewCamera()
        {
            var playerCamera = GameObject.FindAnyObjectByType<Camera>();
            if (playerCamera != null)
            {
                playerCamera.transform.parent = transform.Find("ViewPoint");
                playerCamera.transform.localPosition = Vector3.zero;
                playerCamera.transform.localRotation = Quaternion.identity;
            }
        }

        private void CreateClientCamera()
        {
            // Disable the persistent menu camera specifically. An arbitrary camera
            // lookup can select and disable the active spectator camera while the
            // next-round player ghost is being created.
            var existingCamera = MainCameraSingleton.Instance;
            if (existingCamera != null)
            {
                existingCamera.enabled = false;
            }

            // spawn the camera
            var mainCameraInstance = Instantiate(MainCameraPrefab, CameraTarget.transform);
            mainCameraInstance.transform.localPosition = Vector3.zero;
            mainCameraInstance.name = $"MainCamera_{PlayerIndex}";

            m_PlayerCamera = mainCameraInstance.GetComponent<Camera>();
            m_CameraShake = mainCameraInstance.AddComponent<GameplayCameraShake>();
            if (m_FirstPersonLeftHandShotOrigin && m_FirstPersonRightHandShotOrigin)
            {
                m_ViewmodelCamera = CreateViewmodelCamera(m_PlayerCamera);
                m_FirstPersonViewmodelBasePosition = m_OwnerVisuals.transform.localPosition;
                m_FirstPersonViewmodelBaseRotation = m_OwnerVisuals.transform.localRotation;
                ApplyFirstPersonHandOffset();
            }
            if (GameSettings.Instance != null)
                m_PlayerCamera.fieldOfView = GameSettings.Instance.CameraFov;

            var audioListener = mainCameraInstance.GetComponent<AudioListener>();
            if (audioListener != null)
            {
                GameManager.Instance.SoundSystem.SetListenerTransform(audioListener.transform);
            }

        }

        private static Camera CreateViewmodelCamera(Camera worldCamera)
        {
            var stack = worldCamera.GetUniversalAdditionalCameraData().cameraStack;
            if (stack == null)
                return null;

            int viewmodelMask = 1 << (int)LayerIndex.FirstPersonOverlay;
            var cameraObject = new GameObject("Wizard Viewmodel Camera");
            cameraObject.transform.SetParent(worldCamera.transform, false);
            var camera = cameraObject.AddComponent<Camera>();
            camera.fieldOfView = 70f;
            camera.nearClipPlane = 0.01f;
            camera.farClipPlane = 5f;
            camera.cullingMask = viewmodelMask;
            var data = camera.GetUniversalAdditionalCameraData();
            data.renderType = CameraRenderType.Overlay;
            data.renderShadows = false;
            worldCamera.cullingMask &= ~viewmodelMask;
            stack.Add(camera);
            return camera;
        }

        private void UpdateFirstPersonMotion(in PredictedPlayerGhost player, float deltaTime)
        {
            var state = player.ControllerState;
            bool airborne = state.MovementType is MovementType.Jumping or MovementType.Falling;
            Vector3 velocity = state.HorizontalVelocity + state.ChargeVelocity + player.RecoilVelocity;
            Vector3 localVelocity = Quaternion.Inverse(CameraTarget.rotation) * new Vector3(velocity.x, 0f, velocity.z);
            float verticalSpeed = airborne ? state.JumpFallSpeed : 0f;
            Vector3 target = new(
                GetArmLag(localVelocity.x * 0.009f, 0.065f, 0.065f,
                    m_ArmLagWhenStrafingLeft, m_ArmLagWhenStrafingRight),
                GetArmLag(verticalSpeed * 0.013f, 0.10f, 0.11f,
                    m_ArmLagWhenFalling, m_ArmLagWhenRising),
                GetArmLag(localVelocity.z * 0.009f, 0.065f, 0.075f,
                    m_ArmLagWhenMovingBackward, m_ArmLagWhenMovingForward));
            m_FirstPersonMotionLag = Vector3.SmoothDamp(m_FirstPersonMotionLag, target,
                ref m_FirstPersonMotionDamping, airborne ? 0.19f : 0.115f, Mathf.Infinity, deltaTime);
        }

        private static float GetArmLag(float movement, float backwardLimit, float forwardLimit,
            float backwardMotionLag, float forwardMotionLag)
        {
            return movement < 0f
                ? Mathf.Clamp01(-movement / backwardLimit) * backwardMotionLag
                : -Mathf.Clamp01(movement / forwardLimit) * forwardMotionLag;
        }

        private void ApplyFirstPersonHandOffset()
        {
            var visual = m_OwnerVisuals.transform;
            // The hands follow the camera height during the resize. The rig uses its authored
            // scale in first person so world-model interpolation cannot briefly magnify the hands.
            Vector3 position = m_FirstPersonViewmodelBasePosition + GameSettings.Instance.FirstPersonHandOffset;
            Vector3 scale = m_FirstPersonBaseScale;
            Quaternion viewToParent = Quaternion.Inverse(visual.parent.rotation) * CameraTarget.rotation;
            position += viewToParent * (m_FirstPersonMotionLag + m_ResizeHandOffset);
            if (!Mathf.Approximately(m_ResizeViewmodelHeightOffset, 0f))
                position += visual.parent.InverseTransformVector(Vector3.up * m_ResizeViewmodelHeightOffset);
            Quaternion tilt = Quaternion.Euler(m_FirstPersonMotionLag.y * 29f,
                m_FirstPersonMotionLag.x * 20f, -m_FirstPersonMotionLag.x * 36f);
            Quaternion rotation = viewToParent * tilt * Quaternion.Inverse(viewToParent) * m_FirstPersonViewmodelBaseRotation;
            if (visual.localRotation != rotation)
                visual.localRotation = rotation;
            if (visual.localPosition != position)
                visual.localPosition = position;
            if (visual.localScale != scale)
                visual.localScale = scale;
        }

        public void UpdateServer(float deltaTime)
        {
            var predictedPlayerGhost = ReadGhostComponentData<PredictedPlayerGhost>();
            if (predictedPlayerGhost.CurrentHealth <= 0f)
            {
                Controller.CharacterController.enabled = false;
                return;
            }
            ApplyPlayerScale(in predictedPlayerGhost);
        }

        public void UpdateClient(float deltaTime)
        {
            var predictedPlayerGhost = ReadGhostComponentData<PredictedPlayerGhost>();
            float previousTargetSize = m_ManualScaleMultiplier;
            ApplyPlayerScale(in predictedPlayerGhost);
            if (predictedPlayerGhost.WasKilledByOpponent(GhostGameObject.Owner))
                BeginDeathPresentation(predictedPlayerGhost.DeathVariant);
            bool activeCamo = predictedPlayerGhost.CurrentHealth > 0f &&
                predictedPlayerGhost.UtilityEffectTimeRemaining > 0f &&
                (UtilityAbility)predictedPlayerGhost.ActiveUtilityAbility ==
                    UtilityAbility.ActiveCamo;
            bool alive = predictedPlayerGhost.CurrentHealth > 0f;
            var visibleModel = Role == MultiplayerRole.ClientOwned ? m_OwnerVisuals : m_OtherPlayerVisuals;
            m_ShowResizeEchoes = alive && !activeCamo && visibleModel.activeInHierarchy;
            if (m_ResizeEffects && alive && !activeCamo &&
                !Mathf.Approximately(previousTargetSize, m_ManualScaleMultiplier) &&
                !Mathf.Approximately(m_VisualScaleMultiplier, m_ManualScaleMultiplier))
                m_ResizeEffects.Begin(m_ManualScaleMultiplier > m_VisualScaleMultiplier,
                    m_ShowResizeEchoes, Role == MultiplayerRole.ClientOwned);
            UpdateVisualScale(deltaTime);
            UpdateActiveCamoMirage(activeCamo);
            if (Role == MultiplayerRole.ClientOwned)
            {
                s_LocalPingScanActive = predictedPlayerGhost.CurrentHealth > 0f &&
                    predictedPlayerGhost.UtilityEffectTimeRemaining > 0f &&
                    (UtilityAbility)predictedPlayerGhost.ActiveUtilityAbility ==
                    UtilityAbility.PingScan;
            }
            UpdatePingSilhouette(Role == MultiplayerRole.ClientProxy &&
                                 s_LocalPingScanActive &&
                                 predictedPlayerGhost.CurrentHealth > 0f);
            bool reflectShieldActive = predictedPlayerGhost.ReflectShieldTimeRemaining > 0f;
            bool graceShieldActive = predictedPlayerGhost.GraceShieldAmount > 0f;
            bool secondChanceProtected = !graceShieldActive &&
                predictedPlayerGhost.SecondChanceInvulnerabilityTimeRemaining > 0f;
            UpdateGraceShieldSilhouette(graceShieldActive,
                predictedPlayerGhost.GraceShieldAmount,
                predictedPlayerGhost.GraceShieldMaximum);
            if (m_ReflectGlow != null)
            {
                m_ReflectGlow.enabled = reflectShieldActive || secondChanceProtected;
                m_ReflectGlow.color = secondChanceProtected
                    ? m_SecondChanceGlowColour
                    : m_ReflectGlowColour;
                if (m_ReflectGlow.enabled)
                {
                    m_ReflectGlow.intensity = m_ReflectGlowIntensity *
                        (0.85f + 0.15f * Mathf.Sin(Time.time * 12f));
                }
            }

            if (m_ReflectShieldRenderer != null)
            {
                m_ReflectShieldRenderer.enabled = reflectShieldActive;
            }

            Cards.PlayerModifierStacks modifiers =
                TryReadGhostComponentData<Cards.PlayerModifierStacks>(
                    out var replicatedModifiers)
                    ? replicatedModifiers
                    : default;
            var shieldEffects = Cards.PlayerEffectResolver.Resolve(in modifiers,
                WeaponManager.Instance?.CardModifierCatalog);
            if (m_ReflectShieldMaterial != null)
            {
                m_ReflectShieldMaterial.SetColor("_ShieldColor",
                    shieldEffects.AbsorbsProjectiles
                        ? m_NullFieldShieldColour
                        : m_ReflectShieldColour);
            }
            UpdateMirrorDecoys(predictedPlayerGhost.CurrentHealth > 0f);

            var controllerState = predictedPlayerGhost.ControllerState;
            if (Role == MultiplayerRole.ClientOwned && CameraTarget &&
                m_PlayerCamera && m_PlayerCamera.isActiveAndEnabled)
            {
                var cameraAngles = CameraTarget.eulerAngles;
                CameraTarget.rotation = Quaternion.Euler(controllerState.PitchDegrees,
                    cameraAngles.y, cameraAngles.z);
            }

            var rot = Quaternion.Euler(controllerState.PitchDegrees, 0.0f, 0.0f);
            ReticlePoint.localPosition = rot * m_ReticleVector;

            //TODO: The following is a temporary fix for animation root moves (Robot Jump for example)
            ResetThirdPersonVisualRoot();
        }

        private void ResetThirdPersonVisualRoot()
        {
            if (m_OtherPlayerVisuals == null)
            {
                return;
            }

            m_OtherPlayerVisuals.transform.localPosition =
                Vector3.up * (m_WizardBoots ? GetWizardCapsuleBottom() : m_ThirdPersonVisualGroundOffset);
            m_OtherPlayerVisuals.transform.localRotation = Quaternion.identity;
        }

        internal void PresentMirrorImage(in ClientMirrorImageRpc image)
        {
            if (image.Duration > 0f)
            {
                if (!m_OtherPlayerVisuals)
                    return;

                var source = m_OtherPlayerVisuals.transform;
                var clone = Instantiate(m_OtherPlayerVisuals);
                clone.name = $"Mirror Image {image.Slot + 1}";
                PrepareMirrorVisual(clone, m_OtherPlayerVisuals);
                clone.transform.localScale = source.lossyScale;
                Vector3 position = image.Position;
                position.y += source.position.y - Controller.CharacterController.bounds.min.y;
                clone.transform.SetPositionAndRotation(position, source.rotation);
                clone.SetActive(true);
                var animator = clone.GetComponentInChildren<Animator>();
                if (animator)
                {
                    animator.applyRootMotion = false;
                    animator.Rebind();
                }
                m_MirrorDecoys.Add(new MirrorDecoy { Instance = clone, Animator = animator,
                    Slot = image.Slot, Position = position, FootOffset = position.y - image.Position.y,
                    ExpiresAt = Time.time + image.Duration });
                return;
            }

            foreach (var decoy in m_MirrorDecoys)
            {
                if (decoy.Slot != image.Slot || !decoy.Instance || Time.time >= decoy.ExpiresAt)
                    continue;

                if (image.Duration < 0f)
                {
                    decoy.Position = (Vector3)image.Position + Vector3.up * decoy.FootOffset;
                    break;
                }

                Vector3 direction = (Vector3)image.Position - decoy.Instance.transform.position;
                Vector3 horizontal = Vector3.ProjectOnPlane(direction, Vector3.up);
                if (horizontal.sqrMagnitude > 0.001f)
                    decoy.Instance.transform.rotation = Quaternion.LookRotation(horizontal);
                if (decoy.Animator && decoy.Animator.isInitialized)
                {
                    decoy.Animator.SetFloat(AimPitchHash, -Vector3.SignedAngle(direction, horizontal,
                        decoy.Instance.transform.right) / 85f);
                    decoy.Animator.ResetTrigger("Shoot");
                    decoy.Animator.SetTrigger("Shoot");
                }
                VisualEffectManager.PlayWeaponFireSound(image.WeaponId, decoy.Position, 0.55f);
                break;
            }
        }

        private static void PrepareMirrorVisual(GameObject clone, GameObject source)
        {
            foreach (var behaviour in clone.GetComponentsInChildren<MonoBehaviour>(true))
            {
                behaviour.enabled = false;
            }
            foreach (var collider in clone.GetComponentsInChildren<Collider>(true))
            {
                collider.enabled = false;
            }
            foreach (var audioSource in clone.GetComponentsInChildren<AudioSource>(true))
            {
                audioSource.enabled = false;
            }

            var originals = source.GetComponentsInChildren<Renderer>(true);
            var replicas = clone.GetComponentsInChildren<Renderer>(true);
            var properties = new MaterialPropertyBlock();
            for (int i = 0; i < replicas.Length && i < originals.Length; i++)
            {
                originals[i].GetPropertyBlock(properties);
                replicas[i].SetPropertyBlock(properties);
                for (int slot = 0; slot < originals[i].sharedMaterials.Length; slot++)
                {
                    originals[i].GetPropertyBlock(properties, slot);
                    replicas[i].SetPropertyBlock(properties, slot);
                }
            }
        }

        private void UpdateMirrorDecoys(bool ownerAlive)
        {
            float now = Time.time;
            for (int i = m_MirrorDecoys.Count - 1; i >= 0; i--)
            {
                var decoy = m_MirrorDecoys[i];
                if (!ownerAlive || !decoy.Instance || now >= decoy.ExpiresAt)
                {
                    if (decoy.Instance) Destroy(decoy.Instance);
                    m_MirrorDecoys.RemoveAt(i);
                    continue;
                }

                Transform visual = decoy.Instance.transform;
                Vector3 previous = visual.position;
                visual.position = Vector3.Lerp(previous, decoy.Position, 1f - Mathf.Exp(-18f * Time.deltaTime));
                Vector3 horizontal = Vector3.ProjectOnPlane(visual.position - previous, Vector3.up);
                bool moving = horizontal.sqrMagnitude > 0.000004f;
                if (moving)
                    visual.rotation = Quaternion.Slerp(visual.rotation, Quaternion.LookRotation(horizontal),
                        1f - Mathf.Exp(-14f * Time.deltaTime));
                if (decoy.Animator && decoy.Animator.isInitialized)
                {
                    decoy.Animator.SetFloat("Speed", moving ? 1f : 0f, 0.12f, Time.deltaTime);
                    decoy.Animator.SetFloat("SpeedStrafe", 0f);
                    decoy.Animator.SetFloat("MovementPlaybackSpeed", 1f);
                }
            }
        }

        private void ClearMirrorDecoys()
        {
            foreach (MirrorDecoy decoy in m_MirrorDecoys)
            {
                if (decoy.Instance != null)
                {
                    Destroy(decoy.Instance);
                }
            }
            m_MirrorDecoys.Clear();
        }

        private void ApplyPlayerScale(in PredictedPlayerGhost predictedPlayerGhost)
        {
            var targetScaleMultiplier = GetTargetScaleMultiplier(in predictedPlayerGhost);
            m_ManualScaleMultiplier = targetScaleMultiplier;

            SetRootScale(targetScaleMultiplier);
        }

        internal void ApplySimulationScale(in PredictedPlayerGhost player)
        {
            SetRootScale(GetTargetScaleMultiplier(in player));
        }

        private void SetRootScale(float multiplier)
        {
            var targetScale = m_InitialScale * multiplier;

            // Avoid rebuilding the CharacterController's physics shape every frame.
            if ((transform.localScale - targetScale).sqrMagnitude > 0.000001f)
            {
                transform.localScale = targetScale;
            }
        }

        private float GetVisualScaleRatio() => m_VisualScaleMultiplier / m_ManualScaleMultiplier;

        private void UpdateVisualScale(float deltaTime)
        {
            m_VisualScaleMultiplier = Mathf.MoveTowards(m_VisualScaleMultiplier,
                m_ManualScaleMultiplier, VisualSizeUnitsPerSecond * deltaTime);

            // Cancel the collider root's instantaneous scale change on the rendered model.
            var visual = m_OtherPlayerVisuals.transform;
            var scale = m_ThirdPersonBaseScale * GetVisualScaleRatio();
            if (visual.localScale != scale)
                visual.localScale = scale;
        }

        public float GetTargetScaleMultiplier(in PredictedPlayerGhost predictedPlayerGhost) =>
            GetScaleMultiplierForSize(predictedPlayerGhost.SizeState);

        internal float GetScaleMultiplierForSize(int sizeState)
        {
            return sizeState switch
            {
                FirstPersonController.SmallSizeState => m_MinimumPlayerScale,
                FirstPersonController.LargeSizeState => m_MaximumPlayerScale,
                _ => 1f
            };
        }

        public bool SetPlayerPositionFromRPC(float3 rpcPosition, float positionErrorSq)
        {
            var predictedPlayerGhost = ReadGhostComponentData<PredictedPlayerGhost>();
            var controllerState = predictedPlayerGhost.ControllerState;

            float positionError = math.distancesq(controllerState.CurrentPosition, rpcPosition);

            //allow the current player position to be altered by the client but only within a certain tolerance
            //(this is to avoid sliding during some position locked animations caused by the player predicting ahead of the server)
            if (positionError <= (positionErrorSq))
            {
                controllerState.CurrentPosition = rpcPosition;
                predictedPlayerGhost.ControllerState = controllerState;
                WriteGhostComponentData(predictedPlayerGhost);

                return true;
            }

            return false;
        }
    }
}
