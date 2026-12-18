//#define DEBUG_RENDER_MOVEMENT

using System;
using System.Runtime.CompilerServices;
using Unity.Collections;
using Unity.Entities;
using Unity.MP_FPS;
using Unity.Mathematics;
using Unity.NetCode;
using Unity.Transforms;
using UnityEngine;
using UnityEngine.Serialization;

[RequireComponent(typeof(CharacterController))]
public class FirstPersonController : MonoBehaviour
{
    public const int SmallSizeState = -1;
    public const int NormalSizeState = 0;
    public const int LargeSizeState = 1;
    public const float DefaultNormalMaxHealth = 100f;

    public SoundDef PlayerHitSFX;

    [Header("Reflect")]
    [SerializeField, Min(0.01f), Tooltip("Seconds that incoming weapon hits are reflected after activating the ability.")]
    private float m_ReflectDuration = 2f;
    [SerializeField, Min(0.1f), Tooltip("Seconds before the reflect ability can be activated again.")]
    private float m_ReflectCooldown = 15f;

    public float ReflectDuration => Mathf.Max(0.01f, m_ReflectDuration);
    public float ReflectCooldown => Mathf.Max(0.1f, m_ReflectCooldown);

    [Header("Overshield")]
    [SerializeField, Min(0f), Tooltip("Maximum rechargeable overshield capacity.")]
    private float m_OvershieldMaximum = 80f;
    [SerializeField, Min(0f), Tooltip("Seconds after taking damage before the overshield begins recharging.")]
    private float m_OvershieldRechargeDelay = 3f;
    [SerializeField, Min(0.01f), Tooltip("Seconds required to recharge the overshield from empty to full.")]
    private float m_OvershieldRechargeDuration = 3f;

    public float OvershieldMaximum => Mathf.Max(0f, m_OvershieldMaximum);
    public float OvershieldRechargeDelay => Mathf.Max(0f, m_OvershieldRechargeDelay);
    public float OvershieldRechargeDuration => Mathf.Max(0.01f,
        m_OvershieldRechargeDuration);
    public float OvershieldRechargePerSecond => OvershieldMaximum /
        OvershieldRechargeDuration;

    [Header("Size Stances")]
    [SerializeField, Min(1f)] private float m_SmallMaxHealth = 30f;
    [SerializeField, Min(1f)] private float m_NormalMaxHealth = DefaultNormalMaxHealth;
    [SerializeField, Min(1f)] private float m_LargeMaxHealth = 150f;
    [SerializeField, Range(0f, 1f), Tooltip("Fraction of additional incoming damage taken while in the small stance. 1 doubles incoming damage.")]
    private float m_SmallIncomingDamageIncrease;
    [SerializeField, Range(0f, 1f), Tooltip("Fraction of all incoming damage prevented while in the large stance.")]
    private float m_LargeIncomingDamageReduction = 0.25f;
    [SerializeField, Range(0f, 3f), Tooltip("Outgoing weapon-damage multiplier while in the small stance. Set to 1 for normal-size damage.")]
    private float m_SmallWeaponDamageMultiplier = 0.2f;
    [SerializeField, Range(0f, 3f), Tooltip("Outgoing weapon-damage multiplier while in the large stance. Set to 1 for normal-size damage.")]
    private float m_LargeWeaponDamageMultiplier = 2f;
    [SerializeField, Min(0f), Tooltip("Movement multiplier while using the small stance.")]
    private float m_SmallMovementSpeedMultiplier = 1.5f;
    [SerializeField, Min(0f), Tooltip("Movement multiplier while using the large stance.")]
    private float m_LargeMovementSpeedMultiplier = 0.5f;
    [SerializeField, Range(0f, 3f), Tooltip("Jump-height multiplier while using the small stance. Set to 1 for normal jump height.")]
    private float m_SmallJumpHeightMultiplier = 1f;
    [SerializeField, Range(0f, 3f), Tooltip("Jump-height multiplier while using the large stance. Set to 1 for normal jump height.")]
    private float m_LargeJumpHeightMultiplier = 1f;
    [Header("Weapon Input")]
    [SerializeField, Min(0f),
     Tooltip("Seconds after firing one hand before the opposite hand may fire. Continued fire from the same hand is unaffected.")]
    private float m_SharedWeaponCooldown = 0.5f;
    [SerializeField, Min(0f), Tooltip("Downward speed applied when shrinking while already airborne.")]
    private float m_AirShrinkPushSpeed = 7f;

    [Header("Small-to-Normal Air Pop")]
    [SerializeField, Min(0f), Tooltip("Time after returning from small to normal size in which Space can trigger an upward pop.")]
    private float m_ResizeBounceInputWindow = 0.2f;
    [SerializeField, Min(0f), Tooltip("Upward speed applied by the small-to-normal air pop.")]
    private float m_ResizeBounceSpeed = 7.5f;
    [SerializeField, Min(0), Tooltip("Maximum small-to-normal air pops before the player must touch the ground. Set to 0 to disable air pops.")]
    private int m_MaxConsecutiveResizePops = 1;

    public float LargeIncomingDamageReduction =>
        Mathf.Clamp01(m_LargeIncomingDamageReduction);
    public float SmallIncomingDamageIncrease =>
        Mathf.Clamp01(m_SmallIncomingDamageIncrease);

    public float GetWeaponDamageMultiplier(
        in PredictedPlayerGhost predictedPlayer)
    {
        return predictedPlayer.SizeState switch
        {
            SmallSizeState => Mathf.Max(0f, m_SmallWeaponDamageMultiplier),
            LargeSizeState => Mathf.Max(0f, m_LargeWeaponDamageMultiplier),
            _ => 1f
        };
    }

    public bool CanUseWeapon(in PredictedPlayerGhost predictedPlayer,
        uint weaponId)
    {
        return predictedPlayer.CrossWeaponCooldownRemaining <= 0f ||
               predictedPlayer.CrossWeaponCooldownOwner == weaponId;
    }

    public void StartCrossWeaponCooldown(ref PredictedPlayerGhost predictedPlayer,
        uint weaponId)
    {
        predictedPlayer.CrossWeaponCooldownOwner = weaponId;
        predictedPlayer.CrossWeaponCooldownRemaining = Mathf.Max(0f,
            m_SharedWeaponCooldown);
    }

    /// <summary>
    /// Returns the player's actual world-scale multiplier for projectile dimensions
    /// and other physical outputs created at this moment.
    /// </summary>
    public float GetSizeOutputMultiplier(in PredictedPlayerGhost predictedPlayer)
    {
        if (m_PlayerGhost == null)
        {
            TryGetComponent(out m_PlayerGhost);
        }

        if (m_PlayerGhost != null)
        {
            return Mathf.Max(0.01f,
                m_PlayerGhost.GetTargetScaleMultiplier(in predictedPlayer));
        }

        return predictedPlayer.SizeState switch
        {
            SmallSizeState => 0.2f,
            LargeSizeState => 2f,
            _ => 1f
        };
    }

    public float GetExplosionOutputMultiplier(
        in PredictedPlayerGhost predictedPlayer)
    {
        float sizeMultiplier = GetSizeOutputMultiplier(in predictedPlayer);
        if (predictedPlayer.SizeState == NormalSizeState)
        {
            return sizeMultiplier;
        }

        if (m_PlayerGhost == null)
        {
            TryGetComponent(out m_PlayerGhost);
        }

        if (m_PlayerGhost == null)
        {
            return sizeMultiplier;
        }

        float formAoeScale = predictedPlayer.SizeState == SmallSizeState
            ? m_PlayerGhost.SmallAoeScale
            : m_PlayerGhost.EnlargedAoeScale;
        return sizeMultiplier * formAoeScale;
    }

    [Header("Self Resize Camera Pulse")]
    [SerializeField, Range(0f, 1f), Tooltip("Peak lens distortion used by a self-resize pulse. Grow and shrink use opposite distortion directions.")]
    private float m_SelfResizeLensDistortion = 0.35f;
    [SerializeField, Tooltip("Swaps the lens directions so shrinking pushes outward and growing pulls inward.")]
    private bool m_InvertSelfResizeLensDirection;
    [SerializeField, Min(0.01f), Tooltip("Duration in seconds of the self-resize lens distortion pulse.")]
    private float m_SelfResizeLensPulseDuration = 0.35f;
    [SerializeField, Range(0f, 1f), Tooltip("Vertical center of the shrink pinch. Lower values move the distortion toward the bottom of the screen.")]
    private float m_SelfShrinkLensCenterY = 0.15f;
    [SerializeField, Range(0f, 1f), Tooltip("Vertical center of the grow distortion. Higher values move it toward the top of the screen.")]
    private float m_SelfGrowLensCenterY = 0.85f;
    [SerializeField, Tooltip("Lens pulse strength over its duration. Time 0 is the key press and time 1 is the end of the pulse.")]
    private AnimationCurve m_SelfResizeLensPulseCurve = new(
        new Keyframe(0f, 0f),
        new Keyframe(0.12f, 1f),
        new Keyframe(1f, 0f));

    [Header("Airborne Weapon Thruster")]
    [SerializeField, Min(0f), Tooltip("Thrust velocity added opposite the firing direction for every shot while airborne. This does not depend on the shot hitting anything.")]
    private float m_AirborneRecoilImpulse = 4f;
    [SerializeField, Tooltip("Thrust multiplier by player size. X is 0 at full size and 1 at minimum size; Y is the thrust multiplier.")]
    private AnimationCurve m_RecoilIntensityBySize = new(
        new Keyframe(0f, 0.15f),
        new Keyframe(0.7f, 0.5f),
        new Keyframe(1f, 3f));
    [SerializeField, Min(0f), Tooltip("Air resistance applied to airborne thrust momentum. Lower values allow the player to coast and fling farther.")]
    private float m_AirborneRecoilDamping = 0.35f;
    [SerializeField, Min(0.1f), Tooltip("Maximum thrust speed that can be accumulated by repeatedly firing while airborne.")]
    private float m_MaxAirborneRecoilSpeed = 60f;

    [Header("Forced Resize Clearance")]
    [SerializeField, Tooltip("Map layers that can crush a player when they are forced to full size.")]
    private LayerMask m_ResizeObstructionLayers = 129;
    [SerializeField, Range(0.8f, 1f), Tooltip("Slightly narrows the clearance probe to avoid false positives from touching walls. Vertical head clearance remains full size.")]
    private float m_FullSizeClearanceProbeScale = 0.9f;
    [SerializeField, Min(0f), Tooltip("How far the server may nudge a growing player sideways to find valid full-size space before gibbing them.")]
    private float m_FullSizeClearanceSearchDistance = 0.75f;
    [SerializeField, Range(1, 5), Tooltip("Number of distance steps tested in each horizontal direction.")]
    private int m_FullSizeClearanceSearchSteps = 3;

    private static readonly Vector3[] s_ClearanceSearchDirections =
    {
        Vector3.forward,
        Vector3.back,
        Vector3.left,
        Vector3.right,
        new Vector3(1f, 0f, 1f).normalized,
        new Vector3(1f, 0f, -1f).normalized,
        new Vector3(-1f, 0f, 1f).normalized,
        new Vector3(-1f, 0f, -1f).normalized
    };

    private static class AnimationParameters
    {
        //Speed, Strafe, Turn: float values
        //Verbs: triggers
        //Is-X: boolean values
        public static readonly int IsMoving = Animator.StringToHash("IsMoving"); //1P
        public static readonly int Speed = Animator.StringToHash("Speed"); //3P
        public static readonly int StrafeSpeed = Animator.StringToHash("SpeedStrafe"); //3P
        public static readonly int MovementPlaybackSpeed = Animator.StringToHash("MovementPlaybackSpeed"); //3P
        public static readonly int TurnSpeed = Animator.StringToHash("Turn"); //3P
        public static readonly int Shoot = Animator.StringToHash("Shoot");
        public static readonly int ShootGrenade = Animator.StringToHash("ShootGrenade");
        public static readonly int ShrinkCastHeld = Animator.StringToHash("ShrinkCastHeld");
        public static readonly int IsShooting = Animator.StringToHash("IsShooting");
        public static readonly int Reload = Animator.StringToHash("Reload");
        public static readonly int Jump = Animator.StringToHash("Jump");
        public static readonly int Fall = Animator.StringToHash("Fall");
        public static readonly int IsInAir = Animator.StringToHash("IsInAir");
        public static readonly int Land = Animator.StringToHash("Land");
        public static readonly int IsHit = Animator.StringToHash("IsHit");
        public static readonly int IsDead = Animator.StringToHash("IsDead"); //3P
    }

    private const float k_ResetMovementAdjustEpsilon = 1e-06f;

    public enum MovementType
    {
        Standing = 0,
        Jumping,
        Falling,
    }

    public struct ControllerState
    {
        public enum StateFlag
        {
            Jump = 1 << 0,
            Fall = 1 << 1,
            Land = 1 << 2,
            Shoot = 1 << 3,
            IsReloading = 1 << 4,
            IsHit = 1 << 5,
            JumpTrigger = 1 << 6,
            LandTrigger = 1 << 7,
            IsManualShrinkActive = 1 << 8,
            ShrinkTogglePressed = 1 << 9,
            IsForcedFullSize = 1 << 10,
            PendingNormalResize = 1 << 11
        }

        //WARNING WARNING: Adding more members to this struct might break network serialisation speak to Claire/Andy B

        // booleans
        public uint StateFlags;

        // Ammo for both weapon slots is packed into unused portions of StateFlags so adding
        // a secondary magazine does not change the existing NetCode ghost component layout.
        private const int PrimaryAmmoShift = 16;
        private const int SecondaryAmmoShift = 24;
        private const uint PackedAmmoMask = 0xffu;

        // Keep resize intent in the predicted state so reconciliation can replay it.
        private const int GrowBufferShift = 12;
        private const uint GrowBufferMask = 0xfu;

        public int PendingGrowCommands
        {
            get => (int)((StateFlags >> GrowBufferShift) & GrowBufferMask);
            set => StateFlags = (StateFlags & ~(GrowBufferMask << GrowBufferShift)) |
                                (((uint)value & GrowBufferMask) << GrowBufferShift);
        }

        public bool PendingNormalResize
        {
            get => (StateFlags & (uint)StateFlag.PendingNormalResize) != 0;
            set => SetFlag(StateFlag.PendingNormalResize, value);
        }

        public int PrimaryWeaponAmmo
        {
            get => (int)((StateFlags >> PrimaryAmmoShift) & PackedAmmoMask);
            set => SetPackedAmmo(PrimaryAmmoShift, value);
        }

        public int SecondaryWeaponAmmo
        {
            get => (int)((StateFlags >> SecondaryAmmoShift) & PackedAmmoMask);
            set => SetPackedAmmo(SecondaryAmmoShift, value);
        }

        [GhostField(SendData = false)]
        public bool Jump
        {
            get => (StateFlags & (uint)StateFlag.Jump) != 0;
            set => SetFlag(StateFlag.Jump, value);
        }

        [GhostField(SendData = false)]
        public bool Fall
        {
            get => (StateFlags & (uint)StateFlag.Fall) != 0;
            set => SetFlag(StateFlag.Fall, value);
        }

        [GhostField(SendData = false)]
        public bool Land
        {
            get => (StateFlags & (uint)StateFlag.Land) != 0;
            set => SetFlag(StateFlag.Land, value);
        }

        [GhostField(SendData = false)]
        public bool Shoot
        {
            get => (StateFlags & (uint)StateFlag.Shoot) != 0;
            set => SetFlag(StateFlag.Shoot, value);
        }

        [GhostField(SendData = false)]
        public bool IsReloadingState
        {
            get => (StateFlags & (uint)StateFlag.IsReloading) != 0;
            set => SetFlag(StateFlag.IsReloading, value);
        }

        [GhostField(SendData = false)]
        public bool IsHit
        {
            get => (StateFlags & (uint)StateFlag.IsHit) != 0;
            set => SetFlag(StateFlag.IsHit, value);
        }

        [GhostField(SendData = false)]
        public bool JumpTriggered
        {
            get => (StateFlags & (uint)StateFlag.JumpTrigger) != 0;
            set => SetFlag(StateFlag.JumpTrigger, value);
        }

        [GhostField(SendData = false)]
        public bool LandTriggered
        {
            get => (StateFlags & (uint)StateFlag.LandTrigger) != 0;
            set => SetFlag(StateFlag.LandTrigger, value);
        }

        [GhostField(SendData = false)]
        public bool IsManualShrinkActive
        {
            get => (StateFlags & (uint)StateFlag.IsManualShrinkActive) != 0;
            set => SetFlag(StateFlag.IsManualShrinkActive, value);
        }

        [GhostField(SendData = false)]
        public bool ShrinkTogglePressed
        {
            get => (StateFlags & (uint)StateFlag.ShrinkTogglePressed) != 0;
            set => SetFlag(StateFlag.ShrinkTogglePressed, value);
        }

        [GhostField(SendData = false)]
        public bool IsForcedFullSize
        {
            get => (StateFlags & (uint)StateFlag.IsForcedFullSize) != 0;
            set => SetFlag(StateFlag.IsForcedFullSize, value);
        }

        public quaternion CurrentRotation;
        public float3 CurrentPosition;
        public float3 GroundNormal;

        public float3 MovementRequest;
        public float3 HorizontalVelocity;
        public float3 ChargeVelocity;
        public MovementType MovementType;
        public MovementType PreviousMovementType;
        public float TimeInState;

        public float YawDegrees;
        public float PitchDegrees;
        public float MovementSpeed;
        public float JumpFallSpeed;
        public float AnimatorTargetSpeed; // _animIDSpeed
        public float AnimatorTargetSpeedChangeRate;
        public float JumpTimeoutDelta;
        public float FallTimeoutDelta;
        public float FallHeight;

        public float RotationVelocity;

        public float3 AnimatorMotion;
        public float AnimatorMotionChangeRate;
        public float AnimatorSmoothedMotionX;
        public float AnimatorMotionSpeed; // _animIDMotionSpeed

        public float TeleportFreeze;

        //WARNING WARNING: Adding more members to this struct might break network serialisation speak to Claire/Andy B

        private void SetFlag(StateFlag flag, bool set)
        {
            if (set)
            {
                StateFlags |= (uint)flag;
            }
            else
            {
                StateFlags &= ~(uint)flag;
            }
        }

        private void SetPackedAmmo(int shift, int value)
        {
            uint shiftedMask = PackedAmmoMask << shift;
            uint packedValue = (uint)Math.Clamp(value, 0, (int)PackedAmmoMask) << shift;
            StateFlags = (StateFlags & ~shiftedMask) | packedValue;
        }

        public void Init(in float3 worldPosition, in quaternion worldRotation)
        {
            CurrentPosition = worldPosition;
            CurrentRotation = worldRotation;
            HorizontalVelocity = float3.zero;
            ChargeVelocity = float3.zero;

            Quaternion rot = worldRotation;
            PitchDegrees = rot.eulerAngles.y;
        }
    }

    public struct ControllerConsts
    {
        public struct StateConsts
        {
            public float Speed;
            public float SpeedChangeRate;
            public float RotationSmoothTime;
            public float LandingSpeedMult;
            public float AnimationMotionScale;
        }

        public StateConsts Walk;
        public StateConsts Sprint;

        public float JumpHeight;
        public float Gravity;
        public float StandingFallSpeed;
        public float JumpTimeout;
        public float FallTimeout;
        public float LandingTimeout;
        public float LandingAnimTimeout;
        public float StateChangeSafetyTimeout;
        public float GroundedOffset;
        public LayerMask GroundLayers;
        public float TerminalVelocity;
    }

    [field: Header("Cinemachine")]
    [field: SerializeField,
            Tooltip("The follow target set in the Cinemachine Virtual Camera that the camera will follow")]
    public GameObject CinemachineCameraTarget { get; private set; }

    [SerializeField, Tooltip("A small offset for the grounded spherecast. Should be a small positive value.")]
    private float GroundedOffset = 0.2f;

    public PhysicsMaterial GroundPhysicsMaterial { get; private set; }

    [field: SerializeField] public Vector3 ControllerOffset { get; private set; } = new Vector3(0f, 0f, 0f);

    [SerializeField] private Animator m_Animator_1P;
    [SerializeField] private Animator m_Animator_3P;
    private WizardOrbViewmodel m_OrbViewmodel;
    [SerializeField] private bool m_EnableAnimationLogging = false;
    private DamageVisualsController m_DamageVisualsController;
    private uint _lastProcessedHitTick = 0;
    private uint _lastAnimatedShotTick = 0;
    private static readonly int WizardAttackVariant = Animator.StringToHash("AttackVariant");
    private int _lastWizardAttackVariant = -1;
    private int _lastWizardHitVariant = -1;
    private static readonly int WizardHitVariant = Animator.StringToHash("HitVariant");
    private uint _lastAnimatedGrenadeShotTick = 0;
    private uint _lastAnimatedJumpTick = 0;
    private uint _lastAnimatedLandTick = 0;
    private uint _lastAnimatedReloadTick = 0;
    private uint _wizardReloadTick;
    private float _wizardReloadDuration;
    private static readonly int WizardReloadActive = Animator.StringToHash("WizardReloadActive");
    private static readonly int WizardReloadProgress = Animator.StringToHash("WizardReloadProgress");

    private CharacterController m_Controller;
    public CharacterController CharacterController => m_Controller;
    private Vector3 m_InitialLossyScale;

    private PlayerGhost m_PlayerGhost;
    private PlayerGhost PlayerGhost => m_PlayerGhost;

    private const int k_NumPhysicsResults = 8;
    private readonly RaycastHit[] m_GroundCheckRaycastResults = new RaycastHit[k_NumPhysicsResults];
    private const int k_NumResizePhysicsResults = 32;
    private readonly Collider[] m_ResizeOverlapResults = new Collider[k_NumResizePhysicsResults];
    private readonly RaycastHit[] m_ResizeCastResults = new RaycastHit[k_NumResizePhysicsResults];

    private const float k_DefaultSpeedChange = 20f;
    private const float k_AirSteeringAcceleration = 12f;

#if DEBUG_RENDER_MOVEMENT || DEBUG_RENDER_CLIMBING_MOVEMENT
    private const float k_DebugRenderingTimeout = 5f;
#endif

    private static readonly float3 k_UpVector = math.up();
    private static readonly float3 k_ForwardVector = math.forward();

    public float CachedJumpFallSpeed { get; private set; }
    public float CachedFallHeight { get; private set; }

#if UNITY_EDITOR || DEBUG
    private MovementType m_PrevMovementType;
#endif

    private float footstepTriggerTimer = 0;
    private float footstepStartTimer = 0;

    private void Awake()
    {
        CameraResizePulseEffect.Configure(
            m_SelfResizeLensDistortion,
            m_SelfResizeLensPulseDuration,
            m_SelfResizeLensPulseCurve,
            m_SelfShrinkLensCenterY,
            m_SelfGrowLensCenterY,
            m_InvertSelfResizeLensDirection);

        TryGetComponent(out m_Controller);
        Debug.Assert(m_Controller, "[THIRDPERSONCONTROLLER] Player has no CharacterController component");
        m_InitialLossyScale = transform.lossyScale;

        TryGetComponent(out m_PlayerGhost);
        Debug.Assert(m_PlayerGhost, "[THIRDPERSONCONTROLLER] Player has no PlayerGhost component");

        TryGetComponent(out m_DamageVisualsController);
        if (m_Animator_1P)
            m_Animator_1P.TryGetComponent(out m_OrbViewmodel);
        Debug.Assert(m_DamageVisualsController,
            "[FIRSTPERSONCONTROLLER] Player has no DamageVisualsController component");
    }

    public void SetExcludeLayers(LayerMask excludeLayers)
    {
        m_Controller.excludeLayers = excludeLayers;
    }

    public void GetCurrentHitboxCapsule(Vector3 playerPosition, Quaternion playerRotation,
        out Vector3 point0, out Vector3 point1, out float radius)
    {
        var currentScale = new Vector3(
            Mathf.Abs(transform.lossyScale.x),
            Mathf.Abs(transform.lossyScale.y),
            Mathf.Abs(transform.lossyScale.z));
        var capsuleUp = playerRotation * Vector3.up;
        var worldCenter = playerPosition + playerRotation *
            Vector3.Scale(m_Controller.center, currentScale);
        radius = m_Controller.radius * Mathf.Max(currentScale.x, currentScale.z);
        float height = Mathf.Max(m_Controller.height * currentScale.y, radius * 2f);
        var capsuleAxis = capsuleUp * Mathf.Max(0f, height * 0.5f - radius);
        point0 = worldCenter - capsuleAxis;
        point1 = worldCenter + capsuleAxis;
    }

    public bool TryFindFullSizeClearance(Vector3 playerPosition,
        Quaternion playerRotation, out Vector3 positionAdjustment)
    {
        positionAdjustment = Vector3.zero;
        if (m_Controller == null)
        {
            return true;
        }

        var fullScale = new Vector3(
            Mathf.Abs(m_InitialLossyScale.x),
            Mathf.Abs(m_InitialLossyScale.y),
            Mathf.Abs(m_InitialLossyScale.z));
        var scaledCenter = Vector3.Scale(m_Controller.center, fullScale);
        float fullSizeSkin = m_Controller.skinWidth * fullScale.y;
        var capsuleUp = playerRotation * Vector3.up;
        var worldCenter = playerPosition + playerRotation * scaledCenter +
                          capsuleUp * (fullSizeSkin * 0.5f);

        float radius = m_Controller.radius * Mathf.Max(fullScale.x, fullScale.z) *
                       m_FullSizeClearanceProbeScale;
        float height = Mathf.Max(
            m_Controller.height * fullScale.y - fullSizeSkin,
            radius * 2f);
        float capsuleOffset = Mathf.Max(0f, height * 0.5f - radius);
        var capsuleAxis = capsuleUp * capsuleOffset;

        var currentScale = new Vector3(
            Mathf.Abs(transform.lossyScale.x),
            Mathf.Abs(transform.lossyScale.y),
            Mathf.Abs(transform.lossyScale.z));
        float currentSkin = m_Controller.skinWidth * currentScale.y;
        var currentCenter = playerPosition + playerRotation *
            Vector3.Scale(m_Controller.center, currentScale) +
            capsuleUp * (currentSkin * 0.5f);
        float currentRadius = m_Controller.radius *
                              Mathf.Max(currentScale.x, currentScale.z) *
                              m_FullSizeClearanceProbeScale;
        float currentHeight = Mathf.Max(
            m_Controller.height * currentScale.y - currentSkin,
            currentRadius * 2f);
        var currentCapsuleAxis = capsuleUp *
                                 Mathf.Max(0f, currentHeight * 0.5f - currentRadius);

        var currentTop = currentCenter + currentCapsuleAxis + capsuleUp * currentRadius;
        var fullSizeTop = worldCenter + capsuleAxis + capsuleUp * radius;
        float headProbeRadius = Mathf.Max(0.02f,
            Mathf.Min(currentRadius, radius) * 0.75f);

        // A low ceiling or window frame directly above the player's current head
        // must crush them rather than letting the horizontal clearance search push
        // them out. Keep this probe vertical so a wall in front is not mistaken for
        // an overhead obstruction as the scaled capsule center moves forward.
        float verticalHeadExpansion = Mathf.Max(0f,
            Vector3.Dot(fullSizeTop - currentTop, capsuleUp));
        var verticalFullSizeTop = currentTop + capsuleUp * verticalHeadExpansion;
        if (IsHeadExpansionBlocked(
                currentTop,
                verticalFullSizeTop,
                capsuleUp,
                headProbeRadius))
        {
            return false;
        }

        if (IsFullSizeCapsuleClear(worldCenter, capsuleAxis, radius) &&
            !IsHeadExpansionBlocked(currentTop, fullSizeTop, capsuleUp, headProbeRadius))
        {
            return true;
        }

        int searchSteps = Mathf.Max(1, m_FullSizeClearanceSearchSteps);
        for (int step = 1; step <= searchSteps; step++)
        {
            float distance = m_FullSizeClearanceSearchDistance * step / searchSteps;
            foreach (var localDirection in s_ClearanceSearchDirections)
            {
                var worldDirection = playerRotation * localDirection;
                worldDirection.y = 0f;
                worldDirection.Normalize();
                var candidateAdjustment = worldDirection * distance;

                if (CanMoveCapsuleToAdjustment(currentCenter, currentCapsuleAxis,
                        currentRadius, candidateAdjustment) &&
                    IsFullSizeCapsuleClear(
                        worldCenter + candidateAdjustment, capsuleAxis, radius) &&
                    !IsHeadExpansionBlocked(
                        currentTop,
                        fullSizeTop + candidateAdjustment,
                        capsuleUp,
                        headProbeRadius))
                {
                    positionAdjustment = candidateAdjustment;
                    return true;
                }
            }
        }

        return false;
    }

    private bool IsHeadExpansionBlocked(Vector3 currentTop, Vector3 fullSizeTop,
        Vector3 capsuleUp, float probeRadius)
    {
        var start = currentTop - capsuleUp * probeRadius;
        var end = fullSizeTop - capsuleUp * probeRadius;

        return HasExternalCapsuleOverlap(
            start,
            end,
            probeRadius);
    }

    private bool CanMoveCapsuleToAdjustment(Vector3 worldCenter, Vector3 capsuleAxis,
        float radius, Vector3 adjustment, bool requireCompleteResults = false)
    {
        float distance = adjustment.magnitude;
        if (distance <= Mathf.Epsilon)
        {
            return true;
        }

        int hitCount = Physics.CapsuleCastNonAlloc(
            worldCenter - capsuleAxis,
            worldCenter + capsuleAxis,
            radius,
            adjustment / distance,
            m_ResizeCastResults,
            distance,
            m_ResizeObstructionLayers,
            QueryTriggerInteraction.Ignore);

        if (requireCompleteResults && hitCount == m_ResizeCastResults.Length)
        {
            return false;
        }

        for (int i = 0; i < hitCount; i++)
        {
            if (!IsOwnResizeCollider(m_ResizeCastResults[i].collider))
            {
                return false;
            }
        }

        return true;
    }

    private bool IsFullSizeCapsuleClear(Vector3 worldCenter, Vector3 capsuleAxis,
        float radius)
    {
        return !HasExternalCapsuleOverlap(
            worldCenter - capsuleAxis,
            worldCenter + capsuleAxis,
            radius);
    }

    private bool HasExternalCapsuleOverlap(Vector3 point0, Vector3 point1, float radius,
        bool requireCompleteResults = false)
    {
        int overlapCount = Physics.OverlapCapsuleNonAlloc(
            point0,
            point1,
            radius,
            m_ResizeOverlapResults,
            m_ResizeObstructionLayers,
            QueryTriggerInteraction.Ignore);

        if (requireCompleteResults && overlapCount == m_ResizeOverlapResults.Length)
        {
            return true;
        }

        for (int i = 0; i < overlapCount; i++)
        {
            if (!IsOwnResizeCollider(m_ResizeOverlapResults[i]))
            {
                return true;
            }
        }

        return false;
    }

    private bool IsOwnResizeCollider(Collider candidate)
    {
        return candidate != null &&
               (candidate.transform == transform || candidate.transform.IsChildOf(transform));
    }

    private const int HeldGrowRequest = 15;
    private const int ToggleGrowBufferCommands = 14;
    private const float ResizeHeadMargin = 0.025f;
    private const float ResizeEyeRadius = 0.12f;
    private const float ResizeNudgeDistance = 0.3f;

    private bool TryGetVoluntaryResizePosition(in ControllerState state, int currentSize,
        int targetSize, out Vector3 position)
    {
        position = state.CurrentPosition;
        if (m_Controller == null || m_PlayerGhost == null)
        {
            return false;
        }

        Quaternion rotation = state.CurrentRotation;
        Vector3 currentScale = m_InitialLossyScale * m_PlayerGhost.GetScaleMultiplierForSize(currentSize);
        Vector3 targetScale = m_InitialLossyScale * m_PlayerGhost.GetScaleMultiplierForSize(targetSize);
        float localFeet = m_Controller.center.y - m_Controller.height * 0.5f;
        Vector3 anchoredRoot = position + rotation * (Vector3.up *
            (localFeet * (currentScale.y - targetScale.y)));

        if (targetSize < currentSize)
        {
            position = anchoredRoot;
            return true;
        }

        Vector3 targetCenter = anchoredRoot + rotation * Vector3.Scale(m_Controller.center, targetScale);
        GetResizeCapsule(targetCenter, targetScale, out var targetBottom, out var targetTop,
            out float targetRadius);
        Vector3 targetEye = m_PlayerGhost.CameraTarget != null
            ? anchoredRoot + rotation * Vector3.Scale(
                transform.InverseTransformPoint(m_PlayerGhost.CameraTarget.position), targetScale)
            : targetTop;
        if (IsVoluntaryResizeClear(targetBottom, targetTop, targetEye, targetRadius, Vector3.zero))
        {
            position = anchoredRoot;
            return true;
        }

        // Only assist a standing player and only over a short, supported path.
        if (state.MovementType != MovementType.Standing)
        {
            return false;
        }

        Vector3 currentCenter = position + rotation * Vector3.Scale(m_Controller.center, currentScale);
        GetResizeCapsule(currentCenter, currentScale, out var currentBottom, out var currentTop,
            out float currentRadius);
        Vector3 currentFeet = currentCenter - Vector3.up * (m_Controller.height * currentScale.y * 0.5f);
        Vector3 center = (currentBottom + currentTop) * 0.5f;
        for (int step = 1; step <= 2; step++)
        {
            foreach (var localDirection in s_ClearanceSearchDirections)
            {
                Vector3 offset = rotation * localDirection * (ResizeNudgeDistance * step / 2f);
                if (IsVoluntaryResizeClear(targetBottom, targetTop, targetEye, targetRadius, offset) &&
                    CanMoveCapsuleToAdjustment(center, currentTop - center, currentRadius, offset, true) &&
                    HasResizeFloor(currentFeet + offset * 0.5f) &&
                    HasResizeFloor(currentFeet + offset) &&
                    HasResizeFloor(targetCenter - Vector3.up *
                        (m_Controller.height * targetScale.y * 0.5f) + offset))
                {
                    position = anchoredRoot + offset;
                    return true;
                }
            }
        }

        return false;
    }

    private void GetResizeCapsule(Vector3 center, Vector3 scale, out Vector3 bottom,
        out Vector3 top, out float radius)
    {
        radius = m_Controller.radius * Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.z));
        float halfAxis = Mathf.Max(0f, m_Controller.height * Mathf.Abs(scale.y) * 0.5f - radius);
        // The controller may rest slightly inside the floor within its skin width.
        float floorAllowance = Mathf.Min(2f * halfAxis,
            m_Controller.skinWidth * Mathf.Abs(scale.y) + ResizeHeadMargin);
        bottom = center + Vector3.up * (-halfAxis + floorAllowance);
        top = center + Vector3.up * halfAxis;
    }

    private bool IsVoluntaryResizeClear(Vector3 bottom, Vector3 top, Vector3 eye, float radius,
        Vector3 offset)
    {
        return !HasExternalCapsuleOverlap(bottom + offset,
                   top + offset + Vector3.up * ResizeHeadMargin, radius, true) &&
               !HasExternalCapsuleOverlap(top + offset, eye + offset, ResizeEyeRadius, true);
    }

    internal Vector3 GetClearCameraPosition(Vector3 desired, float radius)
    {
        if (m_Controller == null || !m_Controller.enabled)
        {
            return desired;
        }

        Vector3 center = transform.TransformPoint(m_Controller.center);
        Vector3 delta = desired - center;
        float distance = delta.magnitude;
        if (distance <= Mathf.Epsilon)
        {
            return center;
        }

        int hits = Physics.SphereCastNonAlloc(center, radius, delta / distance,
            m_ResizeCastResults, distance, m_ResizeObstructionLayers,
            QueryTriggerInteraction.Ignore);
        if (hits == m_ResizeCastResults.Length)
        {
            return center;
        }

        float clearDistance = distance;
        for (int i = 0; i < hits; i++)
        {
            if (!IsOwnResizeCollider(m_ResizeCastResults[i].collider))
            {
                clearDistance = Mathf.Min(clearDistance,
                    Mathf.Max(0f, m_ResizeCastResults[i].distance - ResizeHeadMargin));
            }
        }

        Vector3 eye = center + delta * (clearDistance / distance);
        return HasExternalCapsuleOverlap(eye, eye, radius, true) ? center : eye;
    }

    private bool HasResizeFloor(Vector3 feet)
    {
        const float floorTolerance = 0.12f;
        int hits = Physics.RaycastNonAlloc(feet + Vector3.up * floorTolerance, Vector3.down,
            m_ResizeCastResults, floorTolerance * 2f, m_ResizeObstructionLayers,
            QueryTriggerInteraction.Ignore);
        if (hits == m_ResizeCastResults.Length)
        {
            return false;
        }

        float minGroundDot = Mathf.Cos(m_Controller.slopeLimit * Mathf.Deg2Rad);
        for (int i = 0; i < hits; i++)
        {
            if (!IsOwnResizeCollider(m_ResizeCastResults[i].collider) &&
                m_ResizeCastResults[i].normal.y >= minGroundDot)
            {
                return true;
            }
        }

        return false;
    }

    public bool CanRestoreHealth(in PredictedPlayerGhost predictedPlayer)
    {
        if (predictedPlayer.MaxHealth <= 0f || predictedPlayer.CurrentHealth <= 0f ||
            predictedPlayer.CurrentHealth >= predictedPlayer.MaxHealth)
        {
            return false;
        }

        return true;
    }

    public void ProcessSelfResize(ref PredictedPlayerGhost predictedPlayer,
        in PlayerInput input, float deltaTime,
        in Unity.MP_FPS.Cards.PlayerModifierStacks modifiers)
    {
        if (predictedPlayer.CurrentHealth <= 0f || deltaTime <= 0f)
        {
            return;
        }

        int previousSizeState = predictedPlayer.SizeState;
        int requestedSizeState = previousSizeState;
        ref var state = ref predictedPlayer.ControllerState;

        // Toggle mode is carried in the network command so client prediction and
        // the authoritative server always interpret the press the same way.
        if (state.IsForcedFullSize)
        {
            state.PendingGrowCommands = 0;
            state.PendingNormalResize = false;
        }

        bool newRequest = input.SelfGrowPressed != input.SelfShrinkPressed;
        if (newRequest)
        {
            state.PendingGrowCommands = 0;
            if (input.SelfShrinkPressed)
            {
                state.PendingNormalResize = false;
            }
            requestedSizeState = ResolveSelfResizeTarget(previousSizeState,
                input.SelfGrowPressed, input.SelfShrinkPressed, input.ToggleSelfResizeMode);
            if (requestedSizeState == LargeSizeState && previousSizeState != LargeSizeState)
            {
                state.PendingGrowCommands = input.ToggleSelfResizeMode
                    ? ToggleGrowBufferCommands
                    : HeldGrowRequest;
            }
        }

        if (!input.ToggleSelfResizeMode && input.SelfGrowReleased)
        {
            state.PendingGrowCommands = 0;
            if (requestedSizeState == LargeSizeState)
            {
                requestedSizeState = NormalSizeState;
            }
        }

        if (!input.ToggleSelfResizeMode && input.SelfShrinkReleased &&
            (previousSizeState == SmallSizeState || requestedSizeState == SmallSizeState))
        {
            state.PendingNormalResize = true;
            if (requestedSizeState == SmallSizeState)
            {
                requestedSizeState = NormalSizeState;
            }
        }

        if (!newRequest && requestedSizeState == previousSizeState)
        {
            if (state.PendingGrowCommands > 0)
            {
                requestedSizeState = LargeSizeState;
            }
            else if (state.PendingNormalResize)
            {
                requestedSizeState = NormalSizeState;
            }
        }

        if (requestedSizeState == previousSizeState)
        {
            return;
        }

        if (!TryGetVoluntaryResizePosition(in state, previousSizeState, requestedSizeState,
                out var resizedPosition))
        {
            if (requestedSizeState == NormalSizeState && previousSizeState == SmallSizeState)
            {
                state.PendingNormalResize = true;
            }
            if (state.PendingGrowCommands > 0 && state.PendingGrowCommands != HeldGrowRequest)
            {
                state.PendingGrowCommands--;
            }
            return;
        }

        state.CurrentPosition = resizedPosition;
        state.PendingGrowCommands = 0;
        state.PendingNormalResize = false;

        float previousMaximum = Mathf.Max(1f, predictedPlayer.MaxHealth);
        float healthFraction = Mathf.Clamp01(
            predictedPlayer.CurrentHealth / previousMaximum);
        float newMaximum = GetMaximumHealthForSizeState(
            requestedSizeState, in modifiers, predictedPlayer.BaseHealthMultiplier);

        predictedPlayer.SizeState = requestedSizeState;
        predictedPlayer.NormalSizeHealth = Mathf.Max(1f, m_NormalMaxHealth) *
            (predictedPlayer.BaseHealthMultiplier > 0f ? predictedPlayer.BaseHealthMultiplier : 1f);
        predictedPlayer.MaxHealth = newMaximum;
        // Preserve health percentage across stances. A damaged player can safely
        // enter the 30-health small stance, while repeated resizing cannot improve
        // their relative health or erase damage.
        predictedPlayer.CurrentHealth = newMaximum * healthFraction;
        predictedPlayer.ControllerState.IsManualShrinkActive =
            requestedSizeState == SmallSizeState;
        predictedPlayer.ControllerState.IsForcedFullSize = false;

        if (previousSizeState == SmallSizeState &&
            requestedSizeState == NormalSizeState)
        {
            ArmResizeBounce(ref predictedPlayer);
        }
        else if (requestedSizeState != NormalSizeState)
        {
            predictedPlayer.ResizeBounceWindowRemaining = 0f;
        }

        if (requestedSizeState == SmallSizeState)
        {
            ApplyAirShrinkPull(ref predictedPlayer);
        }
    }

    public bool CanSelfResize(in PredictedPlayerGhost predictedPlayer, int resizeDirection)
    {
        if (predictedPlayer.CurrentHealth <= 0f)
        {
            return false;
        }

        int requestedSizeState = resizeDirection > 0
            ? LargeSizeState
            : resizeDirection < 0
                ? SmallSizeState
                : NormalSizeState;
        return predictedPlayer.SizeState != requestedSizeState;
    }

    public int GetSelfResizeDirection(in PredictedPlayerGhost predictedPlayer,
        bool growPressed, bool shrinkPressed, bool toggleMode)
    {
        if (predictedPlayer.CurrentHealth <= 0f || growPressed == shrinkPressed)
        {
            return 0;
        }

        int targetState = ResolveSelfResizeTarget(predictedPlayer.SizeState,
            growPressed, shrinkPressed, toggleMode);
        return Math.Sign(targetState - predictedPlayer.SizeState);
    }

    private static int ResolveSelfResizeTarget(int currentSizeState,
        bool growPressed, bool shrinkPressed, bool toggleMode)
    {
        if (growPressed == shrinkPressed)
        {
            return currentSizeState;
        }

        if (!toggleMode)
        {
            return growPressed ? LargeSizeState : SmallSizeState;
        }

        if (growPressed)
        {
            return currentSizeState == LargeSizeState
                ? NormalSizeState
                : LargeSizeState;
        }

        return currentSizeState == SmallSizeState
            ? NormalSizeState
            : SmallSizeState;
    }

    public float GetMaximumHealthForSizeState(int sizeState,
        in Unity.MP_FPS.Cards.PlayerModifierStacks modifiers, float baseMultiplier = 1f)
    {
        float baseMaximum = sizeState switch
        {
            SmallSizeState => Mathf.Max(1f, m_SmallMaxHealth),
            LargeSizeState => Mathf.Max(1f, m_LargeMaxHealth),
            _ => Mathf.Max(1f, m_NormalMaxHealth)
        };
        var catalog = WeaponManager.Instance?.CardModifierCatalog;
        var effects = Unity.MP_FPS.Cards.PlayerEffectResolver.Resolve(in modifiers, catalog);
        float capacityBonus = sizeState switch
        {
            SmallSizeState => effects.SmallHealthBonus,
            LargeSizeState => effects.LargeHealthBonus,
            _ => 0f
        };
        return baseMaximum * (baseMultiplier > 0f ? baseMultiplier : 1f) *
            (1f + capacityBonus) * (1f + effects.HealthBonus);
    }

    private void ApplyAirShrinkPull(ref PredictedPlayerGhost predictedPlayer)
    {
        ref var state = ref predictedPlayer.ControllerState;
        if (state.MovementType == MovementType.Standing)
        {
            return;
        }

        state.JumpFallSpeed = Mathf.Min(
            state.JumpFallSpeed, -Mathf.Max(0f, m_AirShrinkPushSpeed));
        SetMovementType(ref state, MovementType.Falling);
        state.Jump = true;
        state.Fall = true;
    }

    private void ArmResizeBounce(ref PredictedPlayerGhost predictedPlayer)
    {
        predictedPlayer.ResizeBounceWindowRemaining =
            Mathf.Max(0f, m_ResizeBounceInputWindow);
    }

    public void ProcessResizeBounce(ref PredictedPlayerGhost predictedPlayer,
        in PlayerInput input, float deltaTime)
    {
        ref var state = ref predictedPlayer.ControllerState;
        if (state.MovementType == MovementType.Standing)
        {
            predictedPlayer.ResizeAirPopsSinceGrounded = 0;
        }

        if (predictedPlayer.ResizeBounceWindowRemaining <= 0f)
        {
            return;
        }

        if (input.Jump)
        {
            // Consume the window even when the chain limit rejects the pop, so a
            // held/replayed jump cannot keep retrying until it succeeds.
            predictedPlayer.ResizeBounceWindowRemaining = 0f;
            int maximumPops = Mathf.Max(0, m_MaxConsecutiveResizePops);
            if (predictedPlayer.ResizeAirPopsSinceGrounded >= maximumPops)
            {
                return;
            }

            state.JumpFallSpeed = Mathf.Max(0f, m_ResizeBounceSpeed);
            SetMovementType(ref state, MovementType.Jumping);
            state.Jump = true;
            state.Fall = false;
            state.JumpTriggered = true;
            predictedPlayer.ResizeAirPopsSinceGrounded++;

            // Each small-to-normal transition can produce only one pop.
            return;
        }

        predictedPlayer.ResizeBounceWindowRemaining = Mathf.Max(0f,
            predictedPlayer.ResizeBounceWindowRemaining - deltaTime);
    }

    public void TriggerSelfResizeCameraPulse(int resizeDirection)
    {
        if (resizeDirection == 0)
        {
            return;
        }

        CameraResizePulseEffect.Trigger(
            Mathf.Sign(resizeDirection) * m_SelfResizeLensDistortion,
            m_SelfResizeLensPulseDuration,
            m_SelfResizeLensPulseCurve);
    }

    public bool TryRestoreHealth(ref PredictedPlayerGhost predictedPlayer, float fullSizeHealAmount)
    {
        if (!CanRestoreHealth(in predictedPlayer) || fullSizeHealAmount <= 0f)
        {
            return false;
        }

        predictedPlayer.CurrentHealth = Mathf.MoveTowards(
            predictedPlayer.CurrentHealth, predictedPlayer.MaxHealth,
            fullSizeHealAmount);
        return true;
    }

    public void GetSizeMovementMultipliers(in PredictedPlayerGhost predictedPlayer,
        in Unity.MP_FPS.Cards.PlayerModifierStacks modifiers,
        out float speedMultiplier, out float jumpHeightMultiplier)
    {
        speedMultiplier = predictedPlayer.SizeState switch
        {
            SmallSizeState => Mathf.Max(0f, m_SmallMovementSpeedMultiplier),
            LargeSizeState => Mathf.Max(0f, m_LargeMovementSpeedMultiplier),
            _ => 1f
        };
        var effects = Unity.MP_FPS.Cards.PlayerEffectResolver.Resolve(in modifiers,
            WeaponManager.Instance?.CardModifierCatalog);
        if (predictedPlayer.SizeState == SmallSizeState)
            speedMultiplier *= 1f + effects.SmallMobilityBonus;
        if (predictedPlayer.SizeState == LargeSizeState)
            speedMultiplier *= 1f - effects.LargeStompSpeedPenalty;
        if (predictedPlayer.MoveSlowTimeRemaining > 0f)
        {
            speedMultiplier *= 1f - Mathf.Clamp01(predictedPlayer.MoveSlowPercent);
        }
        jumpHeightMultiplier = predictedPlayer.SizeState switch
        {
            SmallSizeState => Mathf.Max(0f, m_SmallJumpHeightMultiplier),
            LargeSizeState => Mathf.Max(0f, m_LargeJumpHeightMultiplier),
            _ => 1f
        };
    }

    public static float GetModifiedReloadTime(float baseReloadTime,
        in PredictedPlayerGhost predictedPlayer,
        in Unity.MP_FPS.Cards.PlayerModifierStacks modifiers)
    {
        if (predictedPlayer.SizeState != SmallSizeState)
            return Mathf.Max(0f, baseReloadTime);

        var effects = Unity.MP_FPS.Cards.PlayerEffectResolver.Resolve(in modifiers,
            WeaponManager.Instance?.CardModifierCatalog);
        return Mathf.Max(0f, baseReloadTime) / (1f + effects.SmallMobilityBonus);
    }

    public bool TryApplyBloodReload(ref PredictedPlayerGhost predictedPlayer,
        uint weaponId, in Unity.MP_FPS.Cards.RuntimeWeaponProfile profile)
    {
        if (profile.SourceProfile == null || profile.HealthCostReloadFraction < 0f)
        {
            return false;
        }

        int magazineSize = profile.MagazineSize;
        float healthCost = predictedPlayer.MaxHealth * profile.HealthCostReloadFraction;
        predictedPlayer.CurrentHealth = Mathf.Max(1f,
            predictedPlayer.CurrentHealth - healthCost);
        if (predictedPlayer.EquippedWeaponID == weaponId)
        {
            predictedPlayer.CurrentAmmo = Mathf.Max(1, magazineSize);
        }
        if (weaponId == WeaponManager.SecondaryWeaponId)
        {
            predictedPlayer.ControllerState.SecondaryWeaponAmmo =
                Mathf.Max(1, magazineSize);
            predictedPlayer.SecondaryIsReloading = false;
            predictedPlayer.SecondaryReloadTimer = 0f;
        }
        else
        {
            predictedPlayer.ControllerState.PrimaryWeaponAmmo =
                Mathf.Max(1, magazineSize);
            predictedPlayer.ControllerState.IsReloadingState = false;
            predictedPlayer.ReloadTimer = 0f;
        }
        return true;
    }

    public bool TryReloadBothWeapons(ref PredictedPlayerGhost predictedPlayer,
        in Unity.MP_FPS.Cards.PlayerModifierStacks modifiers)
    {
        if (WeaponManager.Instance == null)
        {
            return false;
        }

        bool reloadStarted = false;
        var primaryProfile = WeaponManager.Instance.ResolveRuntimeProfile(
            WeaponManager.PrimaryWeaponId, in modifiers);
        int primaryAmmo = predictedPlayer.EquippedWeaponID ==
                          WeaponManager.PrimaryWeaponId
            ? predictedPlayer.CurrentAmmo
            : predictedPlayer.ControllerState.PrimaryWeaponAmmo;
        if (!predictedPlayer.OrbitalBarrageActive && primaryProfile.SourceProfile != null &&
            primaryAmmo < primaryProfile.MagazineSize &&
            !predictedPlayer.ControllerState.IsReloadingState)
        {
            if (!TryApplyBloodReload(ref predictedPlayer,
                    WeaponManager.PrimaryWeaponId, in primaryProfile))
            {
                predictedPlayer.ControllerState.IsReloadingState = true;
                predictedPlayer.ReloadTimer = GetModifiedReloadTime(
                    primaryProfile.ReloadTime, in predictedPlayer, in modifiers);
            }
            reloadStarted = true;
        }

        var secondaryProfile = WeaponManager.Instance.ResolveRuntimeProfile(
            WeaponManager.SecondaryWeaponId, in modifiers);
        int secondaryAmmo = predictedPlayer.EquippedWeaponID ==
                            WeaponManager.SecondaryWeaponId
            ? predictedPlayer.CurrentAmmo
            : predictedPlayer.ControllerState.SecondaryWeaponAmmo;
        if (secondaryProfile.SourceProfile != null &&
            secondaryAmmo < secondaryProfile.MagazineSize &&
            !predictedPlayer.SecondaryIsReloading)
        {
            if (!TryApplyBloodReload(ref predictedPlayer,
                    WeaponManager.SecondaryWeaponId,
                    in secondaryProfile))
            {
                predictedPlayer.SecondaryIsReloading = true;
                predictedPlayer.SecondaryReloadTimer = GetModifiedReloadTime(
                    secondaryProfile.ReloadTime, in predictedPlayer, in modifiers);
            }
            reloadStarted = true;
        }

        return reloadStarted;
    }

    public void ApplyAirborneShotThrust(ref PredictedPlayerGhost predictedPlayer,
        float3 firingDirection)
    {
        float sizeMultiplier = m_PlayerGhost != null
            ? m_PlayerGhost.GetTargetScaleMultiplier(in predictedPlayer)
            : 1f;
        float minimumScale = m_PlayerGhost != null ? m_PlayerGhost.MinimumPlayerScale : 0.2f;
        float smallness = Mathf.InverseLerp(1f, minimumScale, sizeMultiplier);
        float recoilMultiplier = m_RecoilIntensityBySize != null
            ? Mathf.Max(0f, m_RecoilIntensityBySize.Evaluate(smallness))
            : 1f;
        float3 recoilDirection = -math.normalizesafe(firingDirection);

        predictedPlayer.RecoilVelocity += recoilDirection *
                                          (m_AirborneRecoilImpulse * recoilMultiplier);
        float recoilSpeed = math.length(predictedPlayer.RecoilVelocity);
        if (recoilSpeed > m_MaxAirborneRecoilSpeed)
        {
            predictedPlayer.RecoilVelocity = predictedPlayer.RecoilVelocity / recoilSpeed *
                                             m_MaxAirborneRecoilSpeed;
        }
    }

    public void AccumulateAirborneThrust(ref PredictedPlayerGhost predictedPlayer, float deltaTime)
    {
        if (predictedPlayer.ControllerState.MovementType == MovementType.Standing)
        {
            predictedPlayer.RecoilVelocity = float3.zero;
            return;
        }

        predictedPlayer.AccumulatedMovement += predictedPlayer.RecoilVelocity * deltaTime;
        predictedPlayer.RecoilVelocity *= math.exp(-m_AirborneRecoilDamping * deltaTime);
        if (math.lengthsq(predictedPlayer.RecoilVelocity) < 0.0001f)
        {
            predictedPlayer.RecoilVelocity = float3.zero;
        }
    }

    public void ApplySimulationSize(in PredictedPlayerGhost player)
    {
        m_PlayerGhost.ApplySimulationScale(in player);
        if (m_Controller.enabled &&
            ((Vector3)player.ControllerState.CurrentPosition - transform.position).sqrMagnitude >
            k_ResetMovementAdjustEpsilon)
        {
            ApplyPosImmediate(player.ControllerState);
        }
    }

    public void ApplyMovementUpdate(ref ControllerState state, in ControllerConsts consts,
        in float3 accumulatedMovement, float deltaTime)
    {
        float heightBeforeMove = state.CurrentPosition.y;
        MovementType movementBeforeMove = state.MovementType;
        ApplyMove(ref state, consts, accumulatedMovement, deltaTime);
        GroundedCheck(ref state, consts);
        UpdateFallHeight(ref state, movementBeforeMove, heightBeforeMove);

        // cache latest values for access outside of entity data
        CachedJumpFallSpeed = state.JumpFallSpeed;
        CachedFallHeight = state.FallHeight;
    }

    private static void SetMovementType(ref ControllerState state, MovementType type)
    {
        if (state.MovementType != type)
        {
#if ENABLE_MOVEMENT_DIAGNOSTICS
            Debug.Log($"SetMovementType to {(int)type} (from {(int)state.MovementType})");
#endif

            bool wasAirborne = IsAirborne(state.MovementType);
            bool wasFalling = state.MovementType == MovementType.Falling;

            state.PreviousMovementType = state.MovementType;
            state.MovementType = type;
            state.TimeInState = 0;

            if (!wasAirborne && IsAirborne(type))
                state.FallHeight = 0f;

            if (!wasFalling && type == MovementType.Falling)
            {
                state.FallTimeoutDelta = float.MaxValue;
                state.Fall = true;
            }

#if DEBUG_RENDER_MOVEMENT
            Debug.DrawLine(state.CurrentPosition - new float3(0.2f, 0f, 0f), 
                    state.CurrentPosition + new float3(0.2f, 0f, 0f), 
                    GetDebugColour(state.MovementType), k_DebugRenderingTimeout);
            Debug.DrawLine(state.CurrentPosition - new float3(0f, 0.2f, 0f), 
                    state.CurrentPosition + new float3(0f, 0.2f, 0f), 
                    GetDebugColour(state.PreviousMovementType), k_DebugRenderingTimeout);
#endif
        }
    }

    private static bool IsAirborne(MovementType movementType) =>
        movementType is MovementType.Jumping or MovementType.Falling;

    private static void UpdateFallHeight(ref ControllerState state, MovementType movementBeforeMove,
        float heightBeforeMove)
    {
        // Use actual travel, including the step off a ledge and the final landing step.
        // Clamping at zero measures descent from the highest point of the jump.
        state.FallHeight = IsAirborne(movementBeforeMove) || IsAirborne(state.MovementType)
            ? Mathf.Max(0f, state.FallHeight + heightBeforeMove - state.CurrentPosition.y)
            : 0f;
    }

    private struct GroundCollisionVariables
    {
        private RaycastHit m_ClosestHit;
        private RaycastHit m_FlattestHit;

        private readonly float m_FlattestHitDot;

        public Vector3 FlattestHitPoint => m_FlattestHit.point;
        public Vector3 FlattestHitNormal => m_FlattestHit.normal;
        public PhysicsMaterial ClosestHitSurfaceType => m_ClosestHit.collider.sharedMaterial;

        public GroundCollisionVariables(RaycastHit closestHit, RaycastHit flattestHit, float flattestHitDot)
        {
            m_ClosestHit = closestHit;
            m_FlattestHit = flattestHit;
            m_FlattestHitDot = flattestHitDot;
        }
    }

    private bool ShouldUpdateGround(MovementType movementType)
    {
        return movementType != MovementType.Jumping;
    }

    private static Vector3 GetGroundRaycastOrigin(in ControllerState state, in CharacterController controller)
    {
        var origin = state.CurrentPosition;
        var delta = origin - (float3)controller.bounds.center;
        delta.y = 0f;

        origin -= delta;

        return origin;
    }

    private bool UpdateGround(in ControllerState state, in ControllerConsts consts,
        out GroundCollisionVariables groundCollision)
    {
        if (ShouldUpdateGround(state.MovementType))
        {
            var currentPos = GetGroundRaycastOrigin(state, m_Controller);
            // set sphere position, with offset
            var lossyScale = transform.lossyScale;
            var scaledControllerOffset = Vector3.Scale(ControllerOffset, lossyScale);
            var controllerCentre = transform.rotation * scaledControllerOffset;
            var testRadius = m_Controller.radius * Mathf.Max(Mathf.Abs(lossyScale.x), Mathf.Abs(lossyScale.z));
            var scaledGroundedOffset = GroundedOffset * Mathf.Abs(lossyScale.y);
            var testStart = new Vector3(currentPos.x + controllerCentre.x, currentPos.y + +controllerCentre.y,
                currentPos.z + controllerCentre.z);
            var numHits = Physics.SphereCastNonAlloc(testStart, testRadius, Vector3.down,
                m_GroundCheckRaycastResults, scaledGroundedOffset, consts.GroundLayers,
                QueryTriggerInteraction.Ignore);


            // Choose the best hit
            float largestDot = float.MinValue;
            float closestDistSq = float.MaxValue;
            int flattestHitIndex = -1;
            int closestHitIndex = -1;

            for (int i = 0; i < numHits; ++i)
            {
                var raycastResult = m_GroundCheckRaycastResults[i];

                if (GhostGameObject.TryFindGhostGameObject(raycastResult.collider.gameObject, out var ghost) &&
                    !GhostGameObject.BroadClientServerRolesMatch(ghost.Role, PlayerGhost.Role))
                {
                    // not a valid ground for this player (server hitting client object, or vice versa)
                    continue;
                }
#if DEBUG_RENDER_MOVEMENT
                    Debug.DrawLine(raycastResult.point, raycastResult.point + raycastResult.normal, Color.red, k_DebugRenderingTimeout);
#endif

                float dot = math.dot(raycastResult.normal, k_UpVector);

                if (dot > largestDot) //select the most upright normal to avoid issues with corner collisions looking like a slope
                {
                    largestDot = dot;
                    flattestHitIndex = i;
                }

                float distSq = raycastResult.point.sqrMagnitude > 0f
                    ? math.distancesq(raycastResult.point, currentPos)
                    : 0f; //point will be (0,0,0) if the spherecast starts inside the collider

                if (distSq < closestDistSq)
                {
                    closestDistSq = distSq;
                    closestHitIndex = i;
                }
            }

            // Did we discard all of the collisions?
            if (flattestHitIndex >= 0)
            {
                Debug.Assert(closestHitIndex >= 0,
                    "[THIRDPERSONCONTROLLER] flattest hit is valid but closest hit isn't, this shouldn't be possible!");

                RaycastHit flattest = m_GroundCheckRaycastResults[flattestHitIndex];
                RaycastHit closest = m_GroundCheckRaycastResults[closestHitIndex];

                groundCollision = new GroundCollisionVariables(closestHit: closest, flattestHit: flattest,
                    flattestHitDot: largestDot);
                return true;
            }
        }

        groundCollision = new GroundCollisionVariables();
        return false;
    }

    public void UpdateGround(ref ControllerState state, in ControllerConsts consts)
    {
        if (UpdateGround(state, consts, out var groundCollision))
        {
            GroundPhysicsMaterial = groundCollision.ClosestHitSurfaceType;
            state.GroundNormal = groundCollision.FlattestHitNormal;
        }
        else
        {
            GroundPhysicsMaterial = null;
            state.GroundNormal = k_UpVector;
        }
    }

    public void GroundedCheck(ref ControllerState state, in ControllerConsts consts)
    {
        bool isGrounded = UpdateGround(state, consts, out var groundCollision);

        if (isGrounded && state.MovementType == MovementType.Falling)
        {
            state.JumpTimeoutDelta = consts.LandingTimeout;
            state.Land = true;
            state.LandTriggered = true;
            state.Jump = false;
            SetMovementType(ref state, MovementType.Standing);

            bool isClientOwned = (m_PlayerGhost.Role == MultiplayerRole.ClientOwned);
            if (isClientOwned)
            {
                Unity.MP_FPS.EventHandler eventHandler = m_Animator_1P.GetComponent<Unity.MP_FPS.EventHandler>();
                eventHandler.onFootDown = true;
            }
        }
        else if (!isGrounded && state.MovementType == MovementType.Standing)
        {
            SetMovementType(ref state, MovementType.Falling);
        }
        else if (isGrounded && state.MovementType == MovementType.Standing)
        {
            state.Land = false;
        }

        if (isGrounded)
        {
            state.GroundNormal = groundCollision.FlattestHitNormal;
            GroundPhysicsMaterial = groundCollision.ClosestHitSurfaceType;
        }
        else
        {
            state.GroundNormal = k_UpVector;
            GroundPhysicsMaterial = null;
        }
    }

    public void ApplyInterpolatedClientState(ref ControllerState state,
        in ControllerConsts consts, in LocalTransform localTransform, float deltaTime, bool applyAnimation = false)
    {
        // apply smoothed rotation
        state.CurrentPosition = localTransform.Position;
        state.CurrentRotation = localTransform.Rotation;

        transform.SetPositionAndRotation(state.CurrentPosition, state.CurrentRotation);
    }

    public void ApplyAnimatorState(in ControllerState state, in ControllerConsts consts, float deltaTime)
    {
        if (m_PlayerGhost == null || m_PlayerGhost.GhostGameObject == null)
        {
            return; //Return if the ghost has not been linked
        }

        var predictedPlayerGhost = m_PlayerGhost.GhostGameObject.ReadGhostComponentData<PredictedPlayerGhost>();
        if (predictedPlayerGhost.CurrentHealth <= 0f)
            return;
        bool isClientOwned = (m_PlayerGhost.Role == MultiplayerRole.ClientOwned);
        var animator = isClientOwned ? m_Animator_1P : m_Animator_3P;

        if (animator == null)
            return;

        // Handle one-shot events first
        var orbViewmodel = isClientOwned ? m_OrbViewmodel : null;
        HandleAnimationEvents(animator, predictedPlayerGhost, orbViewmodel);

        // Then handle continuous state parameters
        if (orbViewmodel)
        {
            ApplyThirdPersonMovementAnimation(animator, state, consts, predictedPlayerGhost.CurrentHealth, deltaTime);
            UpdateWizardReloadAnimation(animator, in predictedPlayerGhost);
        }
        else if (isClientOwned && animator.GetLayerIndex("Upper Body Cast") < 0)
        {
            // ShrinkCastHeld only exists on the first-person wizard-hands
            // controller. Sending it to remote players' third-person
            // controllers causes an Animator warning every prediction frame.
            animator.SetBool(AnimationParameters.ShrinkCastHeld,
                predictedPlayerGhost.ShrinkCastHeld);

            ApplyFirstPersonMovementAnimation(animator, state);
        }
        else
        {
            ApplyThirdPersonMovementAnimation(animator, state, consts, predictedPlayerGhost.CurrentHealth, deltaTime);
            UpdateWizardReloadAnimation(animator, in predictedPlayerGhost);
            if (isClientOwned)
                animator.SetBool("IsBlocking", predictedPlayerGhost.ShrinkCastHeld);
        }
    }

    private void UpdateWizardReloadAnimation(Animator animator, in PredictedPlayerGhost ghostState)
    {
        if (animator.GetLayerIndex("Upper Body Cast") < 0 &&
            animator.GetLayerIndex(WizardOrbViewmodel.ActionLayer) < 0)
            return;

        float remaining = GetWizardReloadTimeRemaining(in ghostState);
        bool reloading = remaining > 0f;
        if (!reloading || _wizardReloadTick != ghostState.LastReloadTick)
        {
            _wizardReloadTick = ghostState.LastReloadTick;
            _wizardReloadDuration = 0f;
        }

        _wizardReloadDuration = Mathf.Max(_wizardReloadDuration, remaining);
        animator.SetFloat(WizardReloadProgress, reloading
            ? Mathf.Clamp01(1f - remaining / _wizardReloadDuration) : 1f);
        animator.SetBool(WizardReloadActive, reloading);
    }

    internal static float GetWizardReloadTimeRemaining(in PredictedPlayerGhost ghostState)
    {
        if (ghostState.CurrentHealth <= 0f)
            return 0f;

        float primary = ghostState.ControllerState.IsReloadingState ? ghostState.ReloadTimer : 0f;
        float secondary = ghostState.SecondaryIsReloading ? ghostState.SecondaryReloadTimer : 0f;
        return Mathf.Max(primary, secondary);
    }

    private void HandleAnimationEvents(Animator animator, in PredictedPlayerGhost ghostState,
        WizardOrbViewmodel orbViewmodel)
    {
        // The last accepted shot can start auto-reload on the same tick.
        if (ghostState.LastShotTick > _lastAnimatedShotTick)
        {
            if (m_EnableAnimationLogging)
            {
                Debug.Log($"[ANIMATION] Firing SHOOT trigger at Tick: {ghostState.LastShotTick.ToString()}");
            }

            if (orbViewmodel)
            {
                orbViewmodel.ConfirmPrimaryRelease();
            }
            else
            {
                if (animator.GetLayerIndex("Upper Body Cast") >= 0)
                {
                    int variant = _lastWizardAttackVariant < 0
                        ? UnityEngine.Random.Range(0, 2)
                        : 1 - _lastWizardAttackVariant;

                    animator.SetInteger(WizardAttackVariant, variant);
                    _lastWizardAttackVariant = variant;
                }

                animator.ResetTrigger(AnimationParameters.Shoot);
                animator.SetTrigger(AnimationParameters.Shoot);
            }

            _lastAnimatedShotTick = ghostState.LastShotTick;
        }

        // The grow-cast animation begins at windup start. Its projectile is released
        // later by the predicted/server timer at the weapon's configured hand pose.
        if (ghostState.LastGrenadeShotTick > _lastAnimatedGrenadeShotTick)
        {
            if (!ghostState.SecondaryIsReloading)
            {
                if (orbViewmodel)
                    orbViewmodel.PlayCast();
                else
                    animator.SetTrigger(AnimationParameters.ShootGrenade);

            }

            _lastAnimatedGrenadeShotTick = ghostState.LastGrenadeShotTick;
        }

        // Reloading
        if (ghostState.LastReloadTick > _lastAnimatedReloadTick)
        {
            if (orbViewmodel && m_PlayerGhost != null && m_PlayerGhost.CameraTarget != null)
            {
                var view = m_PlayerGhost.CameraTarget;
                Vector3 glyphPosition = view.position + view.forward * 0.85f - view.up * 0.28f - view.right * 0.22f;
                VisualEffectManager.ClientInstance?.PlayReloadGlyphs(glyphPosition);
            }

            if (m_EnableAnimationLogging)
            {
                Debug.Log($"[ANIMATION] Firing RELOAD trigger at Tick: {ghostState.LastReloadTick.ToString()}");
            }

            if (!orbViewmodel)
                animator.SetTrigger(AnimationParameters.Reload);


            var weaponData = WeaponManager.Instance.WeaponRegistry.GetWeaponData(ghostState.EquippedWeaponID);
            if (weaponData != null && weaponData.WeaponReloadSfx != null)
            {
                Unity.MP_FPS.EventHandler eventHandler = animator.GetComponent<Unity.MP_FPS.EventHandler>();
                if (eventHandler)
                {
                    eventHandler.reloadSFX = weaponData.WeaponReloadSfx;
                    if (orbViewmodel)
                        eventHandler.ReloadAnimationSFXTrigger(null);
                }
            }

            _lastAnimatedReloadTick = ghostState.LastReloadTick;
        }

        // Jumping
        if (ghostState.LastJumpTick > _lastAnimatedJumpTick)
        {
            if (m_EnableAnimationLogging)
            {
                Debug.Log($"[ANIMATION] Firing JUMP trigger at Tick: {ghostState.LastJumpTick.ToString()}");
            }

            animator.SetTrigger(AnimationParameters.Jump);
            _lastAnimatedJumpTick = ghostState.LastJumpTick;
        }

        // Landing
        if (ghostState.LastLandTick > _lastAnimatedLandTick)
        {
            if (m_EnableAnimationLogging)
            {
                Debug.Log($"[ANIMATION] Firing LAND trigger at Tick: {ghostState.LastLandTick.ToString()}");
            }

            animator.SetTrigger(AnimationParameters.Land);
            _lastAnimatedLandTick = ghostState.LastLandTick;
        }

        // Hit Reaction
        if (ghostState.LastHitTick > _lastProcessedHitTick)
        {
            if (m_DamageVisualsController != null)
            {
                m_DamageVisualsController.SpawnBloodHitEffect();
            }

            if (m_PlayerGhost.Role == MultiplayerRole.ClientOwned)
            {
                if (m_EnableAnimationLogging)
                {
                    Debug.Log($"[ANIMATION] Firing 1P HIT trigger at Tick: {ghostState.LastHitTick.ToString()}");
                }

                // Handle the 1P visual-only damage vignette
                if (m_DamageVisualsController != null)
                {
                    m_DamageVisualsController.TriggerDamageEffect();
                }
            }
            else
            {
                if (m_EnableAnimationLogging)
                {
                    Debug.Log($"[ANIMATION] Firing 3P HIT trigger at Tick: {ghostState.LastHitTick.ToString()}");
                }

                if (animator.GetLayerIndex("Upper Body Cast") >= 0)
                {
                    _lastWizardHitVariant = _lastWizardHitVariant < 0
                        ? UnityEngine.Random.Range(0, 2) : 1 - _lastWizardHitVariant;
                    animator.SetInteger(WizardHitVariant, _lastWizardHitVariant);
                }
                animator.ResetTrigger(AnimationParameters.IsHit);
                animator.SetTrigger(AnimationParameters.IsHit);
            }

            if (PlayerHitSFX != null)
            {
                GameManager.Instance.SoundSystem.CreateEmitter(PlayerHitSFX, transform.position);
            }

            _lastProcessedHitTick = ghostState.LastHitTick;
        }
    }

    private void ApplyFirstPersonMovementAnimation(Animator animator, in ControllerState state)
    {
        float targetIsMovingValue = (state.AnimatorTargetSpeed != 0.0f) ? 1.0f : 0.0f;
        animator.SetFloat(AnimationParameters.IsMoving, targetIsMovingValue);
    }

    private void ApplyThirdPersonMovementAnimation(Animator animator, in ControllerState state,
        in ControllerConsts consts, float currentHealth, float deltaTime)
    {
        float3 relativeSpeed = math.mul(math.inverse(state.CurrentRotation), state.MovementRequest);

        float speedZ = (math.abs(relativeSpeed.z) < 0.01f) ? 0.0f : math.sign(relativeSpeed.z);
        float speedX = (math.abs(relativeSpeed.x) < 0.01f) ? 0.0f : math.sign(relativeSpeed.x);
        if (animator.GetLayerIndex("Upper Body Cast") >= 0 ||
            animator.GetLayerIndex(WizardOrbViewmodel.ActionLayer) >= 0)
        {
            const float directionBlendTime = 0.10f;
            animator.SetFloat(AnimationParameters.Speed, speedZ, directionBlendTime, deltaTime);
            animator.SetFloat(AnimationParameters.StrafeSpeed, speedX, directionBlendTime, deltaTime);
        }
        else
        {
            animator.SetFloat(AnimationParameters.Speed, speedZ);
            animator.SetFloat(AnimationParameters.StrafeSpeed, speedX);
        }

        // The blend tree parameters select a movement direction, while this parameter controls
        // the cadence of only the locomotion state. This keeps footsteps matched to the actual
        // walk/sprint/shrink-adjusted movement speed without accelerating weapon or hit animations.
        float playbackSpeed = state.MovementSpeed > 0.01f
            ? state.MovementSpeed / math.max(consts.Walk.Speed, 0.01f)
            : 1f;
        animator.SetFloat(AnimationParameters.MovementPlaybackSpeed, playbackSpeed);

        bool isDead = (currentHealth <= 0);
        animator.SetBool(AnimationParameters.IsDead, isDead);
    }

    private void ApplyPosImmediate(in ControllerState state)
    {
        if (m_Controller.enabled)
        {
            m_Controller.enabled = false;
            transform.position = state.CurrentPosition;
            m_Controller.enabled = true;

#if UNITY_EDITOR || DEBUG
            float deltaSqrd = math.distancesq(state.CurrentPosition, transform.position);
            Debug.Assert(deltaSqrd <= k_ResetMovementAdjustEpsilon,
                $"ApplyPosImmediate has failed to move the controller to the correct location (target {state.CurrentPosition} actual {(float3)transform.position} delta {math.sqrt(deltaSqrd)} {state.CurrentPosition - (float3)transform.position} state {state.MovementType} prev {m_PrevMovementType})");
#endif
        }
        else
        {
            // set directly, no physics required
            transform.position = state.CurrentPosition;
        }
    }

    public void ApplyPosRotImmediate(in ControllerState state)
    {
        ApplyPosImmediate(state);
        transform.rotation = state.CurrentRotation;
    }

    private static void GetStateConsts(out ControllerConsts.StateConsts stateConsts, ref ControllerState state,
        in PlayerInput input, in ControllerConsts consts, float deltaTime)
    {
        stateConsts.Speed = 0f;
        stateConsts.RotationSmoothTime = 0f;
        stateConsts.SpeedChangeRate = k_DefaultSpeedChange; //just a large number to make it snap to the 0 speed
        stateConsts.LandingSpeedMult = 1f;
        stateConsts.AnimationMotionScale = 0.4f;

        // Freeze after teleport for a second
        if (state.TeleportFreeze > 0f)
        {
            state.TeleportFreeze -= deltaTime;
        }
        else
        {
            switch (state.MovementType)
            {
                case MovementType.Standing:
                case MovementType.Jumping:
                case MovementType.Falling:
                    stateConsts = consts.Walk;
                    break;
                default:
                    Debug.LogError(
                        $"[THIRDPERSONCONTROLLER] GetStateConsts : Unhandled state {state.MovementType.ToString()}");
                    break;
            }
        }
    }

    private static float3 CalculateMovementFromInput(ref ControllerState state, in ControllerConsts consts,
        in ControllerConsts.StateConsts stateConsts, in PlayerInput input,
        float lookYawOffsetDegrees, bool updateRotation, float deltaTime)
    {
        if (updateRotation)
        {
            state.YawDegrees = input.LookYawPitchDegrees.x + lookYawOffsetDegrees;
            state.PitchDegrees = input.LookYawPitchDegrees.y;
            state.CurrentRotation = quaternion.RotateY(math.radians(state.YawDegrees));
        }

        var rotQuat = state.CurrentRotation; // Use the rotation already calculated above
        var localMove = new float3(input.MoveInput.x, 0f, input.MoveInput.y);

        // Normalize it to get a pure direction vector with a length of 1.
        // This is the crucial step.
        var localDir = math.normalizesafe(localMove);

        // Rotate the pure direction by the character's facing rotation.
        var worldDir = math.mul(rotQuat, localDir);

        // Multiply the pure direction by the final speed calculated in AccumulateMovement.
        return worldDir * state.MovementSpeed;
    }

    private static void AddMovementFromJumpFall(ref float3 moveDelta, in ControllerState state)
    {
        moveDelta.y += state.JumpFallSpeed;
    }

    public static void ProcessInputs(ref ControllerState state, in PlayerInput input, float deltaTime)
    {
    }

    public static void AccumulateMovement(ref ControllerState state,
        ref float3 accumulatedMovement, in PlayerInput input, in ControllerConsts consts,
        float lookYawOffsetDegrees, float speedMultiplier,
        float jumpHeightMultiplier, float deltaTime)
    {
        state.TimeInState += deltaTime;

        bool movementFrozen = state.TeleportFreeze > 0f;
        AccumulateJumpAndGravity(ref state, input, consts, jumpHeightMultiplier, deltaTime);

        GetStateConsts(out var stateConsts, ref state, in input, in consts, deltaTime);

        float modifiedTargetMoveSpeed = stateConsts.Speed * Mathf.Max(0f, speedMultiplier);

        float inputMagnitude = math.length(input.MoveInput);

        // apply analog deadzone
        inputMagnitude = inputMagnitude >= 0.4f ? 1f : 0f;

        float applyTargetSpeed = modifiedTargetMoveSpeed * inputMagnitude;

        state.MovementSpeed = applyTargetSpeed;
        state.AnimatorTargetSpeedChangeRate = stateConsts.SpeedChangeRate;
        state.AnimatorTargetSpeed = modifiedTargetMoveSpeed * inputMagnitude;
        state.AnimatorMotionSpeed = inputMagnitude > 0f ? state.MovementSpeed : 1f; //play the idle at 1x

        state.AnimatorMotion = float3.zero;
        state.AnimatorMotionChangeRate = 0f;

        var moveDelta = float3.zero;
        switch (state.MovementType)
        {
            case MovementType.Standing:
                {
                    moveDelta = CalculateMovementFromInput(ref state, consts,
                        stateConsts, input, lookYawOffsetDegrees, true, deltaTime);
                    state.HorizontalVelocity = moveDelta;
                    AddMovementFromJumpFall(ref moveDelta, state);
                }
                break;

            case MovementType.Jumping:
            case MovementType.Falling:
                {
                    float3 desiredVelocity = CalculateMovementFromInput(ref state, consts,
                        stateConsts, input, lookYawOffsetDegrees, true, deltaTime);
                    if (movementFrozen)
                        state.HorizontalVelocity = float3.zero;
                    else if (inputMagnitude > 0f)
                    {
                        float targetSpeed = math.max(applyTargetSpeed,
                            math.length(state.HorizontalVelocity));
                        float3 targetVelocity = math.normalizesafe(desiredVelocity) * targetSpeed;
                        float3 steering = targetVelocity - state.HorizontalVelocity;
                        float maxChange = k_AirSteeringAcceleration * deltaTime;
                        state.HorizontalVelocity += math.lengthsq(steering) <= maxChange * maxChange
                            ? steering : math.normalizesafe(steering) * maxChange;
                    }
                    moveDelta = state.HorizontalVelocity;
                    AddMovementFromJumpFall(ref moveDelta, state);
                }
                break;

            default:
                {
                    Debug.LogError(
                        $"[THIRDPERSONCONTROLLER] AccumulateMovement : Unhandled state {state.MovementType.ToString()}");
                }
                break;
        }

        accumulatedMovement += moveDelta * deltaTime;
        state.MovementRequest = accumulatedMovement;

#if DEBUG_RENDER_MOVEMENT
        Debug.DrawLine(state.CurrentPosition, state.CurrentPosition + accumulatedMovement, GetDebugColour(state.MovementType), k_DebugRenderingTimeout);
#endif
    }

    private void ApplyMove(ref ControllerState state, in ControllerConsts consts, in float3 accumulatedMovement,
        float deltaTime)
    {
        var posDelta = (Vector3)state.CurrentPosition - transform.position;
        if (posDelta.sqrMagnitude > 0f)
        {
            MovementLog($"{name} - Reset Teleport to {state.CurrentPosition} (from {(float3)transform.position})");
            ApplyPosImmediate(state);
        }

        bool allowMove = math.lengthsq(accumulatedMovement) > 0f;
        if (allowMove)
        {
            // apply movement
            var movementToApply = accumulatedMovement;

            // This can be called before the controller is enabled (e.g. on spawn)
            // prevents errors of moving when controller is disabled or GameObject inactive
            if (m_Controller != null && m_Controller.enabled && gameObject.activeInHierarchy)
            {
                // just apply our move as normal
                m_Controller.Move(movementToApply);
            }
        }

        // apply rotation
        transform.rotation = state.CurrentRotation;

        HandleFirstPersonFootstepSFX(state);

        // store position
        state.CurrentPosition = transform.position;

#if UNITY_EDITOR || DEBUG
        m_PrevMovementType = state.MovementType;
#endif

#if ENABLE_MOVEMENT_DIAGNOSTICS
        if (ServerPlayerMovementSystem.PlayerMovementActive)
        {
            MovementLog($"{name} - server tick {ServerPlayerMovementSystem.PlayerMovementTick} with position {state.CurrentPosition}");
        }
        else
        {
            MovementLog($"{name} - prediction tick {PlayerPredictionSystem.PlayerMovementTick} with position {state.CurrentPosition}");
        }
#endif
    }

#if ENABLE_MOVEMENT_DIAGNOSTICS
    public void OnControllerColliderHit(ControllerColliderHit hit)
    {
        Debug.Log($"[{UnityEngine.Time.frameCount}] OnControllerColliderHit hit {hit.collider.name} ghost = {(GhostGameObject.TryFindGhostGameObject(hit.gameObject, out var ghost) ? ghost.name : "null")}");
    }

#endif

    private void HandleFirstPersonFootstepSFX(ControllerState state)
    {
        if (state.MovementType == MovementType.Standing && m_Controller != null && m_Controller.enabled && gameObject.activeInHierarchy)
        {
            bool isClientOwned = (m_PlayerGhost.Role == MultiplayerRole.ClientOwned);
            if (isClientOwned)
            {
                if (transform.position.x == state.CurrentPosition.x && transform.position.z == state.CurrentPosition.z)
                {
                    footstepTriggerTimer = 0;
                }
                else
                {
                    if (footstepTriggerTimer == 0)
                    {
                        footstepTriggerTimer = Time.time;  // This is called multiple times per update. So I can't use Time.delta
                        footstepStartTimer = footstepTriggerTimer;
                    }
                    footstepTriggerTimer = Time.time;

                    float t = footstepTriggerTimer - footstepStartTimer;
                    if (t >= 0.5f)
                    {
                        footstepStartTimer += 0.5f;
                        Unity.MP_FPS.EventHandler eventHandler = m_Animator_1P.GetComponent<Unity.MP_FPS.EventHandler>();
                        eventHandler.onFootDown = true;
                    }
                }
            }
        }
    }



    private static void AccumulateJumpAndGravity(ref ControllerState state, in PlayerInput input,
        in ControllerConsts consts, float jumpHeightMultiplier, float deltaTime)
    {
        switch (state.MovementType)
        {
            case MovementType.Standing:
                {
                    ClearFallingState(ref state);

                    if (AccumulateJump(ref state, in input, in consts, jumpHeightMultiplier, deltaTime) ||
                        state.TimeInState < consts.LandingTimeout)
                    {
                        //we've just started jumping or we're in the process of landing so apply gravity
                        AccumulateGravity(ref state, in consts, deltaTime);
                    }
                    else
                    {
                        //fully in standing state reset gravity to a minimal fall speed to keep player aligned on ground (necessary for uneven terrain)
                        state.JumpFallSpeed = consts.StandingFallSpeed;
                    }
                }
                break;

            case MovementType.Falling:
            case MovementType.Jumping:
                {
                    state.Jump = true;
                    state.JumpTimeoutDelta = math.max(consts.JumpTimeout, state.JumpTimeoutDelta);

                    // fall timeout
                    if (state.FallTimeoutDelta < consts.FallTimeout)
                    {
                        state.FallTimeoutDelta += deltaTime;
                    }
                    else
                    {
                        state.Fall = true;
                    }

                    AccumulateGravity(ref state, in consts, deltaTime);

                    var newMovementState = state.JumpFallSpeed >= 0f ? MovementType.Jumping : MovementType.Falling;
                    SetMovementType(ref state, newMovementState);
                }
                break;

            default:
                {
                    Debug.LogError(
                        $"[THIRDPERSONCONTROLLER] AccumulateJumpAndGravity : Unhandled state {state.MovementType.ToString()}");
                }
                break;
        }
    }

    private static void ClearFallingState(ref ControllerState state)
    {
        // reset the fall timeout timer
        state.FallTimeoutDelta = 0f;

        // update animator if using character
        state.Jump = false;
        state.Fall = false;
    }

    private static void AccumulateGravity(ref ControllerState state, in ControllerConsts consts, float deltaTime)
    {
        // apply gravity over time if we haven't reached terminal (multiply by delta time twice to linearly speed up over time)
        var terminalVelocity = consts.TerminalVelocity;

        if (state.JumpFallSpeed > terminalVelocity)
        {
            state.JumpFallSpeed += consts.Gravity * deltaTime;
        }

        // Handle the terminal velocity becoming much smaller due to umbrella opening
        else if (state.JumpFallSpeed <= terminalVelocity)
        {
            state.JumpFallSpeed = Mathf.Lerp(state.JumpFallSpeed, terminalVelocity, deltaTime);
        }
    }

    public async void SpawnPredictedProjectile(uint spawnTick, uint weaponId, Vector3 spawnPosition,
        Quaternion spawnRotation, Vector3 targetPosition,
        float3 trajectoryInitialVelocity, float3 trajectoryAcceleration,
        int pelletIndex = 0,
        bool isHoming = false, float homingTurnSpeed = 0f,
        float projectileSpeed = 0f, float projectileScale = 1f,
        bool growsOverDistance = false, int maxBounces = 0,
        float growthPerMetre = 0f, float bounceVelocityRetention = 1f,
        int wallPenetrations = 0, float wallDamageRetention = 0.4f,
        bool hasHomingTarget = true,
        float gravityWellPullStrength = 0f, Unity.MP_FPS.Cards.CardParticleStacks cardParticleStacks = default,
        System.Threading.Tasks.Task<PlayerGhost.FirstPersonLaunchPose> firstPersonLaunch = null)
    {
        try
        {
            var alreadyExists = false;
            for (var i = 0; i < Projectile.PredictedProjectiles.Count; i++)
            {
                var proj = Projectile.PredictedProjectiles[i];
                if (proj.SpawnTick == spawnTick && proj.WeaponId == weaponId &&
                    proj.PelletIndex == pelletIndex)
                {
                    alreadyExists = true;
                    break;
                }
            }

            if (alreadyExists)
            {
                return;
            }

            var playerGhost = GetComponent<PlayerGhost>();
            var weaponData = WeaponManager.Instance.WeaponRegistry.GetWeaponData(weaponId);
            var projectilePrefabRef = weaponData?.ProjectileGhostPrefab?.GhostPrefab;

            if (projectilePrefabRef == null || !projectilePrefabRef.RuntimeKeyIsValid() ||
                playerGhost.CameraTarget == null)
            {
                Debug.LogWarning(
                    $"[CLIENT] Cannot spawn predicted projectile for weapon ID {weaponId.ToString()}: prefab ref or camera target is null");
                return;
            }

            // var spawnPosition = playerGhost.CameraTarget.position;
            // var spawnRotation = playerGhost.CameraTarget.rotation;
            //
            var predictedProjectile = await projectilePrefabRef.InstantiateAsync(spawnPosition, spawnRotation).Task;
            if (predictedProjectile == null)
            {
                Debug.LogWarning("[CLIENT] Failed to instantiate predicted projectile");
                return;
            }

            // Addressable instantiation is asynchronous. On a sufficiently fast
            // connection the authoritative ghost can already have its GameObject by
            // the time this predicted visual finishes loading. Keeping both produces
            // a double image/jitter immediately after firing.
            if (AuthoritativeProjectileAlreadyLinked(spawnTick, weaponId, pelletIndex))
            {
                predictedProjectile.SetActive(false);
                Destroy(predictedProjectile);
                return;
            }

#if UNITY_EDITOR && ENABLE_SCATTER_DIAGNOSTICS
            Vector3 positionAfterInstantiate = predictedProjectile.transform.position;
#endif
            predictedProjectile.transform.parent =
                GhostBridgeBootstrap.Instance.ClientGameObjectHierarchy.transform;
            // The instance can have moved before the Addressables continuation resumes.
            // Start prediction from the launch pose captured for this shot.
            predictedProjectile.transform.SetPositionAndRotation(spawnPosition, spawnRotation);

            var projectile = predictedProjectile.GetComponent<Projectile>();
            if (!PlayerGhost.UsesOrbProjectileLaunch(weaponId))
            {
                if (firstPersonLaunch != null)
                    projectile.SetFirstPersonLaunch(firstPersonLaunch);
                else
                    projectile.SetLaunchVisualOrigin(playerGhost.GetVisualShotOrigin(weaponId, true), playerGhost);
            }
            projectile.SetWeaponId(weaponId);
            projectile.SetDefaultTraceStyle(in cardParticleStacks);
            projectile.SetCardParticleTrails(cardParticleStacks);
            projectile.EnableDefaultTracer(projectileSpeed);
            projectile.SetDebugPelletIndex(pelletIndex);
            projectile.SetGuidedTarget(targetPosition, hasHomingTarget);
            projectile.SetRuntimeMotion(isHoming, homingTurnSpeed);
            projectile.SetRuntimeProjectileProperties(projectileSpeed, projectileScale,
                growsOverDistance, maxBounces, growthPerMetre,
                bounceVelocityRetention, wallPenetrations,
                wallDamageRetention, trajectoryAcceleration);
            projectile.SetPredictedTrajectory(spawnTick, spawnPosition,
                trajectoryInitialVelocity, trajectoryAcceleration,
                gravityWellPullStrength);

#if UNITY_EDITOR && ENABLE_SCATTER_DIAGNOSTICS
            if (pelletIndex == 0 && weaponId == WeaponManager.ScatterWeaponId)
            {
                Debug.Log($"[ScatterPellet] clientSpawn tick={spawnTick} frame={Time.frameCount} " +
                    $"spawnArgument={spawnPosition:F4} afterInstantiate={positionAfterInstantiate:F4} " +
                    $"afterSetup={predictedProjectile.transform.position:F4}");
                projectile.BeginScatterTrace(spawnTick, gravityWellPullStrength,
                    trajectoryInitialVelocity, trajectoryAcceleration);
            }
#endif
            var projectileInfo = new Projectile.PredictedProjectileInfo
            {
                Instance = predictedProjectile,
                SpawnTick = spawnTick,
                WeaponId = weaponId,
                PelletIndex = pelletIndex
            };

            Projectile.PredictedProjectiles.Add(projectileInfo);
        }
        catch (Exception e)
        {
            Debug.LogException(e);
        }
    }

    private static bool AuthoritativeProjectileAlreadyLinked(uint spawnTick, uint weaponId,
        int pelletIndex)
    {
        var clientWorld = GhostBridgeBootstrap.Instance?.ClientWorld;
        if (clientWorld == null || !clientWorld.IsCreated)
        {
            return false;
        }

        var entityManager = clientWorld.EntityManager;
        using var networkIdQuery = entityManager.CreateEntityQuery(
            ComponentType.ReadOnly<NetworkId>());
        if (networkIdQuery.IsEmptyIgnoreFilter)
        {
            return false;
        }

        int localNetworkId = networkIdQuery.GetSingleton<NetworkId>().Value;
        using var projectileQuery = entityManager.CreateEntityQuery(
            ComponentType.ReadOnly<Projectile.ProjectileData>(),
            ComponentType.ReadOnly<GhostGameObjectLink>());
        using var projectileData = projectileQuery.ToComponentDataArray<Projectile.ProjectileData>(
            Allocator.Temp);

        foreach (var data in projectileData)
        {
            if (data.SpawnTick == spawnTick && data.WeaponID == weaponId &&
                data.PelletIndex == pelletIndex &&
                data.OwnerNetworkId == localNetworkId)
            {
                return true;
            }
        }

        return false;
    }

    private static bool AccumulateJump(ref ControllerState state, in PlayerInput input, in ControllerConsts consts,
        float jumpHeightMultiplier, float deltaTime)
    {
        bool jumped = false;

        if (input.Jump
            && state.JumpTimeoutDelta <= 0f)
        {
            // the square root of H * -2 * G = how much velocity needed to reach desired height
            float scaledJumpHeight = consts.JumpHeight * Mathf.Max(0f, jumpHeightMultiplier);
            state.JumpFallSpeed = math.sqrt(scaledJumpHeight * -2f * consts.Gravity); // 6
            SetMovementType(ref state, MovementType.Jumping);
            state.Jump = true;
            state.JumpTriggered = true;
            jumped = true;

#if DEBUG_RENDER_MOVEMENT
            Debug.DrawLine(state.CurrentPosition - new float3(0.2f, 0f, 0f), state.CurrentPosition + new float3(0.2f, 0f, 0f), Color.black, k_DebugRenderingTimeout);
            Debug.DrawLine(state.CurrentPosition - new float3(0f, 0f, 0.2f), state.CurrentPosition + new float3(0f, 0f, 0.2f), Color.black, k_DebugRenderingTimeout);
#endif
        }

        if (state.JumpTimeoutDelta > 0f)
        {
            state.JumpTimeoutDelta -= deltaTime;
        }

        return jumped;
    }

#if DEBUG_RENDER_MOVEMENT
    private static Color GetDebugColour(MovementType movement)
    {
        var colour = Color.white;

        switch (movement)
        {
            case MovementType.Standing:
                colour = Color.green;
                break;
            case MovementType.Jumping:
                colour = Color.cyan;
                break;
            case MovementType.Falling:
                colour = Color.blue;
                break;
            case MovementType.Sliding:
                colour = Color.yellow;
                break;
            case MovementType.Stationary:
                colour = Color.red;
                break;
            case MovementType.Swimming:
                colour = Color.magenta;
                break;
        }

        return colour;
    }

#endif

    // taken from DOTSSample MathHelper
    // Collection of converted classic Unity (Mathf, Vector3 etc.) + some homegrown math functions using Unity.Mathematics
    // These are made/converted for production and unlike a proper library they are lacking any tests, so use at your own peril!
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float SmoothDampAngle(
        float current,
        float target,
        ref float currentVelocity,
        float smoothTime,
        float maxSpeed,
        float deltaTime)
    {
        target = current + DeltaAngle(current, target);
        float result = SmoothDamp(current, target, ref currentVelocity, smoothTime, maxSpeed, deltaTime);
        result = Repeat360(result);

        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float SmoothDamp(
        float current,
        float target,
        ref float currentVelocity,
        float smoothTime,
        float maxSpeed,
        float deltaTime)
    {
        // Based on Game Programming Gems 4 Chapter 1.10
        smoothTime = math.max(0.0001F, smoothTime);
        float omega = 2F / smoothTime;

        float x = omega * deltaTime;
        float exp = 1F / (1F + x + (0.48F * x * x) + (0.235F * x * x * x));
        float change = current - target;
        float originalTo = target;

        // Clamp maximum speed
        float maxChange = maxSpeed * smoothTime;
        change = math.clamp(change, -maxChange, maxChange);
        target = current - change;

        float temp = (currentVelocity + (omega * change)) * deltaTime;
        currentVelocity = (currentVelocity - (omega * temp)) * exp;
        float result = target + ((change + temp) * exp);

        // Prevent overshooting
        if ((originalTo - current > 0.0F) == (result > originalTo))
        {
            result = originalTo;
            currentVelocity = (result - originalTo) / deltaTime;
        }

        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float DeltaAngle(float current, float target)
    {
        float delta = Repeat360(target - current);

        if (delta > 180.0F)
        {
            delta -= 360.0F;
        }

        float result = delta;

        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Repeat360(float t)
    {
        const float repeat_length = 360f;
        const float inverse_length = 1 / repeat_length;

        return math.clamp(t - (math.floor(t * inverse_length) * repeat_length), 0.0f, repeat_length);
    }

    [System.Diagnostics.Conditional("ENABLE_MOVEMENT_DIAGNOSTICS")]
    public static void MovementLog(string message)
    {
        Debug.Log($"[{UnityEngine.Time.frameCount}] {message}");
    }
}
