using System;
using UnityEngine;

namespace Unity.MP_FPS.Cards
{
    [Flags]
    public enum ModifierTarget : byte
    {
        None = 0,
        LeftHand = 1 << 0,
        RightHand = 1 << 1,
        Self = 1 << 2
    }

    public enum WeaponHand : byte
    {
        Left,
        Right
    }

    public enum CardCategory : byte
    {
        Unclassified = 0,
        Foundational = 1,
        BuildAround = 2,
        Synergy = 3,
        Utility = 4,
        Wildcard = 5,
        [InspectorName("Shield Effects")] ShieldEffects = 6,
        [InspectorName("Self Effects")] SelfEffects = 7
    }

    public enum CardRarity : byte
    {
        Common = 1,
        Rare = 2,
        Epic = 3
    }

    public enum CardModifierKind : byte
    {
        DamagePercent,
        ExtraSelfShrinkCharge,
        ExtraSelfGrowCharge,
        ExtraReflectCharge,
        HomingProjectiles,
        SlowTarget,
        ExplosionRadius,
        ScatterWeapon,
        ReloadSpeed,
        MagazineCapacity,
        WireGuided,
        Bleed,
        Bounce,
        LifeSiphon,
        BulletSize,
        BulletSpeed,
        BulletGrowth,
        ExtraResizeCharge,
        SlowShield,
        SwapOnReflect,
        ReflectHealing,
        ShieldSpeed,
        BigHealthCapacity,
        SmallHealthCapacity,
        MirrorImage,
        SecondChance,
        NullField,
        ArmourPiercing,
        RapidFire,
        MoreHealth,
        SmallTarget,
        ConservationOfMass,
        HeavyFooted,
        TinyTerror,
        GravityWell,
        LastWord,
        BloodReload,
        GrenadeLauncher,
        ActiveCamoUtility,
        ForwardChargeUtility,
        MegaJumpUtility,
        SmallDashUtility,
        DeployableBubbleShield,
        DeployableShieldWall,
        OrbitalBarrage,
        ScorchedEarth
    }

    public enum WorkshopEffectKind
    {
        Scatter = 0,
        GravityPull = 1,
        RapidFire = 2,
        ReloadTime = 3,
        BulletSpeed = 4,
        BulletSize = 5,
        Ammo = 6,
        ShotsPerSecond = 7,
        BulletMass = 8,
        Explosive = 9,
        Damage = 10,
        PelletsPerShot = 11,
        Spread = 12,
        ScatterProfile = 13,
        BlastRadiusScale = 14,
        LinearReloadTime = 15,
        Ricochet = 16,
        GrowthOverDistance = 17,
        WallPenetration = 18,
        SlowOnHit = 19,
        DamageOverTime = 20,
        LifeSteal = 21,
        TrackPlayers = 22,
        FollowAim = 23,
        LastRoundDamage = 24,
        HealthCostReload = 25,
        MaximumHealth = 26,
        ReflectCharges = 27,
        SurviveLethalHit = 28,
        ShieldMovementSpeed = 29,
        HealOnReflect = 30,
        SwapOnReflect = 31,
        ShieldDecoys = 32,
        ProjectileAbsorption = 33,
        SlowOnReflect = 34,
        LargeSizeCapacity = 35,
        SmallSizeCapacity = 36,
        ShrinkShockwave = 37,
        LandingStomp = 38,
        SmallSizeMobility = 39,
        SmallSizeDamageTradeoff = 40,
        ActiveCamo = 41,
        ForwardCharge = 42,
        MegaJump = 43,
        SmallDash = 44,
        BulletLifetime = 45,
        DeployableBubble = 46,
        DeployableWall = 47,
        DamageFalloffOverDistance = 48
    }

    [System.Serializable]
    public struct WorkshopEffect
    {
        public WorkshopEffectKind Kind;
        public bool Enabled;
        public int ExtraPellets;
        public float SpreadDegrees;
        public int MagazineDelta;
        public float PullStrength;
        public float DamageMultiplier;
        public float IntervalMultiplier;
        public float ReloadMultiplier;
        public float StatMultiplier;
        public float DownwardAcceleration;
        public float BlastRadius;
        public bool ApplyOnce;
        public bool LinearStacking;
        public float MinimumMultiplier;
        public int BounceCount;
        public float BounceRetention;
        public float GrowthPerMetre;
        [Min(0f)] public float DamageFalloffStart;
        [Min(0f)] public float DamageFalloffEnd;
        [Range(0f, 100f)] public float DamageFalloffMinimumPercent;
        public int PenetrationCount;
        public float WallDamageRetention;
        public float EffectStrength;
        public float DurationSeconds;
        [Min(0f)] public float BaseProjectileLifetime;
        public float SecondaryRadius;
        public float Force;
        public float CooldownSeconds;
        public float ForwardSpeed;
        public float PushForce;
        public float UpForce;
        public float FrontDot;
        public Color MirageTint;
        public float MirageDistortion;
        public float MirageOpacity;
        public float MirageWobble;
        [Min(0f)] public float ShieldHealth;
        [Min(0f)] public float ShieldHeight;
        [Min(0f)] public float ShieldWidth;
        [Range(0f, 100f)] public float ReflectDurationReductionPercent;
    }

    public enum CardParticleTrigger
    {
        ProjectileTrail, Impact, Expiry, Bounce, Launch
    }

    [System.Serializable]
    public struct CardParticleLayer
    {
        public CardParticleTrigger Trigger;
        public ParticleSystem Prefab;
        public Vector3 Offset;
        [Min(0.01f)] public float Scale;
        [Min(0.1f)] public float CleanupSeconds;
        public bool MatchAreaRadius;
        [Min(0.01f)] public float AuthoredRadius;
    }

    [CreateAssetMenu(fileName = "CardModifier", menuName = "Multiplayer Jam/Card Modifier")]
    public sealed class CardModifierDefinition : ScriptableObject
    {
        [SerializeField] private bool m_IsWorkshopCard;
        [SerializeField] private bool m_UsesEffectRecipe;
        [SerializeField] private WorkshopEffect[] m_WorkshopEffects = System.Array.Empty<WorkshopEffect>();
        [SerializeField] private CardParticleLayer[] m_ParticleLayers = System.Array.Empty<CardParticleLayer>();
        public System.Collections.Generic.IReadOnlyList<CardParticleLayer> ParticleLayers => m_ParticleLayers;
        public bool HasParticleLayers => System.Array.Exists(m_ParticleLayers, layer => layer.Prefab != null);

        public bool IsWorkshopCard => m_IsWorkshopCard;
        public bool UsesEffectRecipe => m_UsesEffectRecipe;
        public System.Collections.Generic.IReadOnlyList<WorkshopEffect> WorkshopEffects => m_WorkshopEffects;
        public bool HasEnabledWorkshopEffect => System.Array.Exists(m_WorkshopEffects, effect => effect.Enabled) || HasParticleLayers;

        public bool TryGetEffect(WorkshopEffectKind kind, out WorkshopEffect effect)
        {
            foreach (var candidate in m_WorkshopEffects)
            {
                if (candidate.Enabled && candidate.Kind == kind)
                {
                    effect = candidate;
                    return true;
                }
            }
            effect = default;
            return false;
        }

        public static WorkshopEffectKind? GetUtilityEffectKind(CardModifierKind kind) => kind switch
        {
            CardModifierKind.ActiveCamoUtility => WorkshopEffectKind.ActiveCamo,
            CardModifierKind.ForwardChargeUtility => WorkshopEffectKind.ForwardCharge,
            CardModifierKind.MegaJumpUtility => WorkshopEffectKind.MegaJump,
            CardModifierKind.SmallDashUtility => WorkshopEffectKind.SmallDash,
            _ => null
        };

        public bool TryGetUtilityEffect(out WorkshopEffect effect)
        {
            if (GetUtilityEffectKind(m_Kind) is WorkshopEffectKind kind && !m_IsWorkshopCard)
                return TryGetEffect(kind, out effect);
            if (m_IsWorkshopCard)
            {
                foreach (var candidate in m_WorkshopEffects)
                {
                    if (candidate.Enabled && UtilityForEffect(candidate.Kind) != UtilityAbility.None)
                    {
                        effect = candidate;
                        return true;
                    }
                }
            }
            effect = default;
            return false;
        }

        public static UtilityAbility UtilityForEffect(WorkshopEffectKind kind) => kind switch
        {
            WorkshopEffectKind.ActiveCamo => UtilityAbility.ActiveCamo,
            WorkshopEffectKind.ForwardCharge => UtilityAbility.ForwardCharge,
            WorkshopEffectKind.MegaJump => UtilityAbility.MegaJump,
            WorkshopEffectKind.SmallDash => UtilityAbility.SmallDash,
            _ => UtilityAbility.None
        };

        public bool UtilityRecipeEnabled => !m_UsesEffectRecipe || TryGetUtilityEffect(out _);

        [Header("Identity")]
        [SerializeField, Min(1)] private int m_CardId = 1;
        [SerializeField] private string m_DisplayName = "New Modifier";
        [SerializeField, TextArea] private string m_Description;
        [SerializeField, TextArea(2, 4)] private string m_DraftTextOverride;
        [SerializeField] private Sprite m_Icon;

        [Header("Drafting")]
        [SerializeField] private CardRarity m_Rarity = CardRarity.Common;
        [SerializeField, Min(0.01f)] private float m_BaseOfferWeight = 1f;
        [SerializeField] private CardCategory m_Category = CardCategory.Unclassified;

        [Header("Effect")]
        [SerializeField] private CardModifierKind m_Kind;
        [SerializeField] private ModifierTarget m_AllowedTargets = ModifierTarget.LeftHand;
        [SerializeField, Tooltip("Meaning depends on the modifier: 0.10 is 10% damage, 1 is one charge or one metre.")]
        private float m_ValuePerStack = 1f;

        [Header("Advanced Effect Tuning")]
        [SerializeField, Min(0f)] private float m_EffectDurationSeconds;
        [SerializeField, Min(0f), Tooltip("World-space radius used by area-based card effects.")]
        private float m_EffectRadiusMetres;
        [SerializeField, Min(0f), Tooltip("Optional inner radius used by effects with two distance bands.")]
        private float m_SecondaryEffectRadiusMetres;
        [SerializeField, Min(0f), Tooltip("Additional base-damage percentage per stack. 0.10 means +10%.")]
        private float m_DamagePercentPerStack;
        [SerializeField, Min(0f), Tooltip("Flat area damage dealt per stack by card-triggered shockwaves.")]
        private float m_AreaDamagePerStack;
        [SerializeField, Min(0f), Tooltip("Multiplier applied to base damage while this card is active.")]
        private float m_BaseDamageMultiplier = 1f;
        [SerializeField, Min(0f), Tooltip("Fire-interval multiplier applied per stack. Values below one increase fire rate.")]
        private float m_FireIntervalMultiplierPerStack = 1f;
        [SerializeField, Min(0f), Tooltip("Movement-speed multiplier applied per stack while the card condition is active.")]
        private float m_MovementSpeedMultiplierPerStack = 1f;
        [SerializeField, Min(0f), Tooltip("Incoming-damage multiplier applied per stack while the card condition is active.")]
        private float m_IncomingDamageMultiplierPerStack = 1f;
        [SerializeField, Min(0f), Tooltip("Reload-time multiplier applied per stack. 1.15 means +15% per stack.")]
        private float m_ReloadTimeMultiplierPerStack = 1f;
        [SerializeField, Range(0.01f, 1f)] private float m_MinimumReloadMultiplier = 0.25f;
        [SerializeField, Tooltip("Magazine rounds added or removed per stack.")]
        private int m_MagazineDeltaPerStack;
        [SerializeField, Min(0f), Tooltip("Projectile scale added per stack. 0.5 means +50% of base scale.")]
        private float m_ProjectileScalePerStack;
        [SerializeField, Min(0f), Tooltip("Projectile-speed multiplier applied per stack. 1.3 is 30% faster, 0.7 is 30% slower, and 1 leaves speed unchanged.")]
        private float m_ProjectileSpeedMultiplierPerStack = 1f;
        [SerializeField, Min(0f), Tooltip("Downward acceleration added per Grenade Launcher stack.")]
        private float m_ProjectileGravityPerStack;
        [SerializeField, Min(0f), Tooltip("Projectile-scale multiplier per stack.")]
        private float m_ProjectileScaleMultiplierPerStack = 1f;
        [SerializeField, InspectorName("AOE Radius Adjustment Per Stack"),
         Tooltip("Metres added to the explosion radius per stack. Positive values increase AOE; negative values reduce it.")]
        private float m_AoeRadiusAdjustmentPerStack;
        [SerializeField, Min(0f), Tooltip("Explosion-radius multiplier per stack.")]
        private float m_ExplosionRadiusMultiplierPerStack = 1f;
        [SerializeField, Min(0f)] private float m_ScatterHalfAngleDegrees = 7.5f;
        [SerializeField, Range(0f, 1f)] private float m_BounceVelocityRetention = 1f;
        [SerializeField, Range(0f, 1f)] private float m_DamageReductionPercent;
        [SerializeField, Min(0f)] private float m_TeleportFreezeSeconds = 0.1f;

        [Header("Utility Ability Tuning")]
        [SerializeField, Min(0f), Tooltip("Optional cooldown override in seconds. Zero uses the player utility cooldown.")]
        private float m_UtilityCooldownSeconds;
        [SerializeField, Min(0f), Tooltip("Forward movement speed in metres per second while a charge utility is active.")]
        private float m_UtilityForwardSpeed = 18f;
        [SerializeField, Min(0f), Tooltip("Horizontal launch force applied to players hit by a charge utility.")]
        private float m_UtilityPushForce = 12f;
        [SerializeField, Min(0f), Tooltip("Upward launch force applied to players hit by a charge utility.")]
        private float m_UtilityUpForce = 8f;
        [SerializeField, Range(-1f, 1f), Tooltip("Minimum forward dot product for a charge collision to count as a frontal hit.")]
        private float m_UtilityFrontDot = 0.35f;
        [SerializeField, ColorUsage(false, true), Tooltip("Edge tint used by the Active Camo heat-mirage effect.")]
        private Color m_UtilityMirageTint = new(0.35f, 0.85f, 1f, 1f);
        [SerializeField, Range(0f, 0.04f), Tooltip("Screen-space refraction strength used by Active Camo.")]
        private float m_UtilityMirageDistortion = 0.012f;
        [SerializeField, Range(0.05f, 1f), Tooltip("Visibility of the Active Camo refracted silhouette.")]
        private float m_UtilityMirageOpacity = 0.78f;
        [SerializeField, Range(0f, 0.04f), Tooltip("Animated surface wobble in metres used by Active Camo.")]
        private float m_UtilityMirageWobble = 0.009f;

        [SerializeField, Min(0.1f)] private float m_PortalSize = 5f;
        [SerializeField, Min(0f)] private float m_PortalProjectileAoeRadius = 3f;
        [SerializeField, Min(0f)] private float m_PortalOpeningTime = 0.5f;
        [SerializeField, Min(0.01f)] private float m_ScorchedEarthTickInterval = 0.25f;
        [SerializeField, Min(0.25f)] private float m_PortalOpenSkyHeight = 15f;

        public float PortalSize => Mathf.Max(0.1f, m_PortalSize);
        public float PortalProjectileAoeRadius => Mathf.Max(0f, m_PortalProjectileAoeRadius);
        public float PortalOpeningTime => Mathf.Max(0f, m_PortalOpeningTime);
        public float ScorchedEarthTickInterval => Mathf.Max(0.01f, m_ScorchedEarthTickInterval);
        public float PortalOpenSkyHeight => Mathf.Max(0.25f, m_PortalOpenSkyHeight);
        public int CardId => m_CardId;
        public string DisplayName => m_DisplayName;
        public string Description => m_Description;
        public string DraftTextOverride => m_DraftTextOverride;
        public Sprite Icon => m_Icon;
        public CardRarity Rarity => m_Rarity;
        public int DraftPointCost => m_Rarity switch
        {
            CardRarity.Rare => 2,
            CardRarity.Epic => 3,
            _ => 1
        };
        public float BaseOfferWeight => m_BaseOfferWeight;
        public CardCategory Category => m_Category;
        public string CategoryDisplayName => m_Category switch
        {
            CardCategory.BuildAround => "Build Around",
            CardCategory.ShieldEffects => "Shield Effects",
            CardCategory.SelfEffects => "Self Effects",
            CardCategory.Unclassified => "General",
            _ => m_Category.ToString()
        };
        public CardModifierKind Kind => m_Kind;
        public ModifierTarget AllowedTargets => m_AllowedTargets;
        public ModifierTarget DraftTarget => Allows(ModifierTarget.Self)
            ? ModifierTarget.Self
            : Allows(ModifierTarget.LeftHand) ? ModifierTarget.LeftHand : ModifierTarget.None;
        public float ValuePerStack => TryGetUtilityEffect(out var effect) ? effect.EffectStrength : m_ValuePerStack;
        public float EffectDurationSeconds => TryGetUtilityEffect(out var effect) ? effect.DurationSeconds : m_EffectDurationSeconds;
        public float EffectRadiusMetres => m_EffectRadiusMetres;
        public float SecondaryEffectRadiusMetres => m_SecondaryEffectRadiusMetres;
        public float DamagePercentPerStack => m_DamagePercentPerStack;
        public float AreaDamagePerStack => m_AreaDamagePerStack;
        public float BaseDamageMultiplier => m_BaseDamageMultiplier;
        public float FireIntervalMultiplierPerStack =>
            m_FireIntervalMultiplierPerStack;
        public float MovementSpeedMultiplierPerStack =>
            m_MovementSpeedMultiplierPerStack;
        public float IncomingDamageMultiplierPerStack =>
            m_IncomingDamageMultiplierPerStack;
        public float ReloadTimeMultiplierPerStack => m_ReloadTimeMultiplierPerStack;
        public float MinimumReloadMultiplier => m_MinimumReloadMultiplier;
        public int MagazineDeltaPerStack => m_MagazineDeltaPerStack;
        public float ProjectileScalePerStack => m_ProjectileScalePerStack;
        public float ProjectileSpeedMultiplierPerStack =>
            m_ProjectileSpeedMultiplierPerStack;
        public float ProjectileGravityPerStack => m_ProjectileGravityPerStack;
        public float ProjectileScaleMultiplierPerStack =>
            m_ProjectileScaleMultiplierPerStack;
        public float AoeRadiusAdjustmentPerStack =>
            m_AoeRadiusAdjustmentPerStack;
        public float ExplosionRadiusMultiplierPerStack =>
            m_ExplosionRadiusMultiplierPerStack;
        public float ScatterHalfAngleDegrees => m_ScatterHalfAngleDegrees;
        public float BounceVelocityRetention => m_BounceVelocityRetention;
        public float DamageReductionPercent => m_DamageReductionPercent;
        public float TeleportFreezeSeconds => m_TeleportFreezeSeconds;
        public float UtilityCooldownSeconds => TryGetUtilityEffect(out var effect) ? effect.CooldownSeconds : m_UtilityCooldownSeconds;
        public float UtilityForwardSpeed => TryGetUtilityEffect(out var effect) ? effect.ForwardSpeed : m_UtilityForwardSpeed;
        public float UtilityPushForce => TryGetUtilityEffect(out var effect) ? effect.PushForce : m_UtilityPushForce;
        public float UtilityUpForce => TryGetUtilityEffect(out var effect) ? effect.UpForce : m_UtilityUpForce;
        public float UtilityFrontDot => TryGetUtilityEffect(out var effect) ? effect.FrontDot : m_UtilityFrontDot;
        public Color UtilityMirageTint => TryGetUtilityEffect(out var effect) ? effect.MirageTint : m_UtilityMirageTint;
        public float UtilityMirageDistortion => TryGetUtilityEffect(out var effect) ? effect.MirageDistortion : m_UtilityMirageDistortion;
        public float UtilityMirageOpacity => TryGetUtilityEffect(out var effect) ? effect.MirageOpacity : m_UtilityMirageOpacity;
        public float UtilityMirageWobble => TryGetUtilityEffect(out var effect) ? effect.MirageWobble : m_UtilityMirageWobble;

        public bool Allows(ModifierTarget target)
        {
            byte targetValue = (byte)target;
            return targetValue != 0 &&
                   (targetValue & (targetValue - 1)) == 0 &&
                   (m_AllowedTargets & target) != 0;
        }

        private void OnValidate()
        {
            m_CardId = Mathf.Max(1, m_CardId);
            if (!System.Enum.IsDefined(typeof(CardRarity), m_Rarity))
                m_Rarity = CardRarity.Common;
            m_BaseOfferWeight = Mathf.Max(0.01f, m_BaseOfferWeight);
            m_EffectDurationSeconds = Mathf.Max(0f, m_EffectDurationSeconds);
            m_EffectRadiusMetres = Mathf.Max(0f, m_EffectRadiusMetres);
            m_SecondaryEffectRadiusMetres = Mathf.Max(0f,
                m_SecondaryEffectRadiusMetres);
            m_DamagePercentPerStack = Mathf.Max(0f, m_DamagePercentPerStack);
            m_AreaDamagePerStack = Mathf.Max(0f, m_AreaDamagePerStack);
            m_BaseDamageMultiplier = Mathf.Max(0f, m_BaseDamageMultiplier);
            m_FireIntervalMultiplierPerStack = Mathf.Max(0f,
                m_FireIntervalMultiplierPerStack);
            m_MovementSpeedMultiplierPerStack = Mathf.Max(0f,
                m_MovementSpeedMultiplierPerStack);
            m_IncomingDamageMultiplierPerStack = Mathf.Max(0f,
                m_IncomingDamageMultiplierPerStack);
            m_ReloadTimeMultiplierPerStack = Mathf.Max(0f,
                m_ReloadTimeMultiplierPerStack);
            m_MinimumReloadMultiplier = Mathf.Clamp(m_MinimumReloadMultiplier,
                0.01f, 1f);
            m_ProjectileScalePerStack = Mathf.Max(0f,
                m_ProjectileScalePerStack);
            m_ProjectileSpeedMultiplierPerStack = Mathf.Max(0f,
                m_ProjectileSpeedMultiplierPerStack);
            m_ProjectileGravityPerStack = Mathf.Max(0f,
                m_ProjectileGravityPerStack);
            m_ProjectileScaleMultiplierPerStack = Mathf.Max(0f,
                m_ProjectileScaleMultiplierPerStack);
            m_ExplosionRadiusMultiplierPerStack = Mathf.Max(0f,
                m_ExplosionRadiusMultiplierPerStack);
            m_ScatterHalfAngleDegrees = Mathf.Max(0f, m_ScatterHalfAngleDegrees);
            m_BounceVelocityRetention = Mathf.Clamp01(m_BounceVelocityRetention);
            m_DamageReductionPercent = Mathf.Clamp01(m_DamageReductionPercent);
            m_TeleportFreezeSeconds = Mathf.Max(0f, m_TeleportFreezeSeconds);
            m_UtilityCooldownSeconds = Mathf.Max(0f, m_UtilityCooldownSeconds);
            m_UtilityForwardSpeed = Mathf.Max(0f, m_UtilityForwardSpeed);
            m_UtilityPushForce = Mathf.Max(0f, m_UtilityPushForce);
            m_UtilityUpForce = Mathf.Max(0f, m_UtilityUpForce);
            m_UtilityFrontDot = Mathf.Clamp(m_UtilityFrontDot, -1f, 1f);
            m_UtilityMirageDistortion = Mathf.Clamp(m_UtilityMirageDistortion,
                0f, 0.04f);
            m_UtilityMirageOpacity = Mathf.Clamp(m_UtilityMirageOpacity,
                0.05f, 1f);
            m_UtilityMirageWobble = Mathf.Clamp(m_UtilityMirageWobble,
                0f, 0.04f);

            if (m_Kind is CardModifierKind.BulletSize or
                CardModifierKind.BulletSpeed or
                CardModifierKind.BulletGrowth)
            {
                m_AllowedTargets = ModifierTarget.LeftHand;
            }
            else if (m_Kind == CardModifierKind.ExtraResizeCharge)
            {
                m_AllowedTargets = ModifierTarget.Self;
            }
        }
    }
}
