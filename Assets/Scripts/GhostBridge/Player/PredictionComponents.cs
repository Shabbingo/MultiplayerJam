using Unity.Entities;
using Unity.Mathematics;
using Unity.NetCode;

using Unity.MP_FPS;

using static FirstPersonController;

public struct PredictedPlayerGhostState : IPredictedState
{
    public uint Tick { get; set; }

    public ControllerState PredictedControllerState;
    public float3 PredictedAccumulatedMovement;
}

public struct PredictedPlayerControllerConsts : IComponentData
{
    public ControllerConsts ControllerConsts;
}

public struct PredictedClientInput : IComponentData
{
    [GhostField]
    public bool SeenNewSnapshot;

    [GhostField]
    public uint LastProcessedServerTick;

    public int BeginInputIndex;
    public int InputCount;
}

public struct PredictedPlayerGhost : IComponentData
{
    public float2 LocalLookYawPitchDegrees;
    public float3 AccumulatedMovement;
    public float3 AppliedError;
    public float ErrorTimeout;
    public float RotationError;
    public float RotationErrorTimeout;
    public bool RequestApplyMovement;

    public float DisabledPredictionLerpFactor;

    public uint ClientPredictionEnabledTick;

    [GhostField] public bool ServerDisabledPrediction;

    [GhostField] public int InputIndex;

    // Persistent authoritative offset applied to absolute look input. Swap Position
    // changes this so the exchanged facing direction survives the next input tick.
    [GhostField] public float LookYawOffsetDegrees;

    [GhostField] public ControllerState ControllerState;
    [GhostField] public float CurrentHealth;
    [GhostField] public float MaxHealth;
    [GhostField] public float NormalSizeHealth;
    [GhostField] public float BaseHealthMultiplier;
    [GhostField] public int SizeState;

    // Replicated and predicted so each player owns an authoritative shrink resource
    // while the local HUD can respond immediately.
    [GhostField] public float CurrentShrinkResource;
    [GhostField] public float MaxShrinkResource;
    [GhostField] public float ResizeBounceWindowRemaining;
    [GhostField] public int ResizeAirPopsSinceGrounded;
    [GhostField] public float SelfResizeChargeAmount;
    [GhostField] public float SelfResizeMaxCharge;
    [GhostField] public int SelfResizeChargeDirection;
    [GhostField] public int SelfShrinkCharges;
    [GhostField] public int SelfGrowCharges;
    [GhostField] public int MaxSelfShrinkCharges;
    [GhostField] public int MaxSelfGrowCharges;
    [GhostField] public bool SelfResizeAmmoInitialized;
    [GhostField] public float SelfShrinkRechargeTimer;
    [GhostField] public float SelfGrowRechargeTimer;
    [GhostField] public float ReflectShieldTimeRemaining;
    [GhostField] public float ReflectCooldownTimeRemaining;
    [GhostField] public float ReflectCooldownDuration;
    [GhostField] public int ReflectCharges;
    [GhostField] public int MaxReflectCharges;
    [GhostField] public int ActiveUtilityAbility;
    [GhostField] public int PrimaryUtilityAbility;
    [GhostField] public int StackedUtilityAbility;
    [GhostField] public float PingScanCooldown;
    [GhostField] public float ActiveCamoCooldown;
    [GhostField] public float ForwardChargeCooldown;
    [GhostField] public float MegaJumpCooldown;
    [GhostField] public float SmallDashCooldown;
    [GhostField] public float SmallDashEffectTimeRemaining;
    [GhostField] public float UtilityCooldownDuration;

    public readonly float GetUtilityCooldown(UtilityAbility ability) => ability switch
    {
        UtilityAbility.PingScan => PingScanCooldown,
        UtilityAbility.ActiveCamo => ActiveCamoCooldown,
        UtilityAbility.ForwardCharge => ForwardChargeCooldown,
        UtilityAbility.MegaJump => MegaJumpCooldown,
        UtilityAbility.SmallDash => SmallDashCooldown,
        _ => 0f
    };

    public void StartUtilityCooldown(UtilityAbility ability, float duration)
    {
        UtilityCooldownDuration = duration;
        switch (ability)
        {
            case UtilityAbility.PingScan: PingScanCooldown = duration; break;
            case UtilityAbility.ActiveCamo: ActiveCamoCooldown = duration; break;
            case UtilityAbility.ForwardCharge: ForwardChargeCooldown = duration; break;
            case UtilityAbility.MegaJump: MegaJumpCooldown = duration; break;
            case UtilityAbility.SmallDash: SmallDashCooldown = duration; break;
        }
    }

    public void TickUtilityCooldowns(float deltaTime)
    {
        PingScanCooldown = math.max(0f, PingScanCooldown - deltaTime);
        ActiveCamoCooldown = math.max(0f, ActiveCamoCooldown - deltaTime);
        ForwardChargeCooldown = math.max(0f, ForwardChargeCooldown - deltaTime);
        MegaJumpCooldown = math.max(0f, MegaJumpCooldown - deltaTime);
        SmallDashCooldown = math.max(0f, SmallDashCooldown - deltaTime);
        SmallDashEffectTimeRemaining = math.max(0f, SmallDashEffectTimeRemaining - deltaTime);
    }
    [GhostField] public float UtilityEffectTimeRemaining;
    [GhostField] public uint LastUtilityAbilityTick;
    [GhostField] public int SecondChanceUsesRemaining;
    [GhostField] public float SecondChanceInvulnerabilityTimeRemaining;
    [GhostField] public float GraceShieldAmount;
    [GhostField] public float GraceShieldMaximum;
    [GhostField] public float GraceShieldRechargeDelayRemaining;
    [GhostField] public float MoveSlowPercent;
    [GhostField] public float MoveSlowTimeRemaining;
    [GhostField] public float3 RecoilVelocity;
    
    [GhostField] public uint EquippedWeaponID;
    [GhostField] public float WeaponCooldown;   // Timer to control rate of fire
    [GhostField] public float SecondaryWeaponCooldown;
    [GhostField] public float CrossWeaponCooldownRemaining;
    [GhostField] public uint CrossWeaponCooldownOwner;
    [GhostField] public float SecondaryReloadTimer;
    [GhostField] public bool SecondaryIsReloading;
    
    [GhostField] public int CurrentAmmo;
    // Directional hit marker: +/-1 left, +/-2 right, +/-3 front,
    // +/-4 rear, +/-5 unknown. Negative values mean the hit was blocked.
    public const int DamageDirectionCount = 12;
    [GhostField] public float LastDamageAmount;
    [GhostField] public uint LastHitTick;
    [GhostField] public int KillerNetworkId;
    [GhostField] public byte DeathVariant;
    [GhostField] public uint LastShotTick;
    [GhostField] public bool ShrinkCastHeld;
    [GhostField] public bool OrbitalBarrageActive;
    [GhostField] public bool GrowShotPending;
    [GhostField] public float GrowShotReleaseTimer;
    [GhostField] public uint LastJumpTick;
    [GhostField] public uint LastLandTick;
    [GhostField] public uint LastReloadTick;
    [GhostField] public uint LastGrenadeShotTick;
    [GhostField] public float ReloadTimer;

    public bool WasKilledByOpponent(int victimNetworkId) =>
        CurrentHealth <= 0f && KillerNetworkId > 0 && KillerNetworkId != victimNetworkId;
}

// Server-authoritative rechargeable overshield. Only the current and maximum
// amounts above are replicated for presentation; recharge timing stays private.
public struct GraceShieldState : IComponentData
{
    // Two baseline 40-damage hits exhaust a full shield.
    public const float DefaultMaximum = 80f;
    public const float DefaultRechargeDelay = 3f;
    public const float DefaultRechargeDuration = 3f;
    public const float DefaultRechargePerSecond =
        DefaultMaximum / DefaultRechargeDuration;

    public float Amount;
    public float Maximum;
    public float RechargeDelayRemaining;
}
