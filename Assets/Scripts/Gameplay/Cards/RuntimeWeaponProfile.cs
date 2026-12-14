using UnityEngine;
using Unity.Mathematics;

namespace Unity.MP_FPS.Cards
{
    public enum WeaponFireMode : byte
    {
        Standard,
        Scatter
    }

    [System.Serializable]
    public struct ModifierGameplayTuning
    {
        [Min(0f)] public float DamagePerStack;
        public float ExplosionRadiusPerStack;
        [Min(1)] public int ScatterPelletCount;
        [Min(0f)] public float ScatterHalfAngleDegrees;
        [Range(0f, 1f)] public float SlowPercent;
        [Min(0f)] public float SlowDuration;
        [Min(0f)] public float AddedHomingTurnSpeed;
        [Min(0f)] public float HomingProjectileSpeedMultiplier;
        [Min(0f)] public float WireGuidedTurnSpeed;
        [Range(0f, 0.5f)] public float ReloadTimeReductionPerStack;
        [Min(0)] public int AmmoPerStack;
        [Min(0f)] public float BleedDamagePerSecond;
        [Min(0f)] public float BleedDuration;
        [Range(0f, 1f)] public float LifeStealPercent;
        [Min(0f)] public float SlowReloadMultiplier;
        [Min(0f)] public float AmmoReloadMultiplier;
        public int ScatterMagazineDelta;
        [Min(0f)] public float BulletSizeDamagePerStack;
        public float BulletSizeScalePerStack;
        [Min(0f)] public float BulletSpeedMultiplierPerStack;
        [Min(0f)] public float BulletSpeedScaleMultiplier;
        [Min(0f)] public float BulletSpeedExplosionMultiplier;
        [Min(0f)] public float LifeSiphonDamageMultiplier;
        [Min(0f)] public float BulletGrowthPerMetre;
        [Range(0f, 1f)] public float BounceVelocityRetention;
        [Min(0f)] public float BounceCountPerStack;
        [Range(0.01f, 1f)] public float MinimumReloadMultiplier;
        [Range(0f, 1f)] public float WallDamageRetention;
        [Min(0f)] public float RapidFireDamageMultiplier;
        [Min(0f)] public float RapidFireIntervalMultiplier;
        public int RapidFireMagazineDelta;
        [Min(0f)] public float GravityWellPullPerStack;
        [Min(0f)] public float LastWordDamagePerStack;
        [Min(0f)] public float GrenadeSpeedMultiplier;
        [Min(0f)] public float GrenadeExplosionRadius;
        [Min(0f)] public float ProjectileGravityPerStack;

        public static ModifierGameplayTuning Default => new()
        {
            DamagePerStack = 0.1f,
            ExplosionRadiusPerStack = 1.25f,
            ScatterPelletCount = 6,
            ScatterHalfAngleDegrees = 7.5f,
            SlowPercent = 0.35f,
            SlowDuration = 2f,
            AddedHomingTurnSpeed = 25f,
            HomingProjectileSpeedMultiplier = 0.5f,
            WireGuidedTurnSpeed = 90f,
            ReloadTimeReductionPerStack = 0.25f,
            AmmoPerStack = 2,
            BleedDamagePerSecond = 8f,
            BleedDuration = 3f,
            LifeStealPercent = 0.35f,
            SlowReloadMultiplier = 1.15f,
            AmmoReloadMultiplier = 1.15f,
            ScatterMagazineDelta = -1,
            BulletSizeDamagePerStack = 0.08f,
            BulletSizeScalePerStack = 0.35f,
            BulletSpeedMultiplierPerStack = 1.25f,
            BulletSpeedScaleMultiplier = 0.9f,
            BulletSpeedExplosionMultiplier = 0.75f,
            LifeSiphonDamageMultiplier = 0.8f,
            BulletGrowthPerMetre = 0.0075f,
            BounceVelocityRetention = 0.8f,
            BounceCountPerStack = 1f,
            MinimumReloadMultiplier = 0.25f,
            WallDamageRetention = 0.5f,
            RapidFireDamageMultiplier = 0.45f,
            RapidFireIntervalMultiplier = 0.5f,
            RapidFireMagazineDelta = 6,
            GravityWellPullPerStack = 6f,
            LastWordDamagePerStack = 0.2f,
            GrenadeSpeedMultiplier = 0.55f,
            GrenadeExplosionRadius = 1.5f,
            ProjectileGravityPerStack = 16f
        };
    }

    /// <summary>
    /// A resolved snapshot. Base ScriptableObjects remain immutable and can be shared
    /// by every player; gameplay consumes this per-player result instead.
    /// </summary>
    public readonly struct SizeScaledWeaponOutput
    {
        public readonly float SignedSizeDelta;
        public readonly float ExplosionRadius;
        public readonly float BleedDamagePerSecond;
        public readonly float ProjectileScale;
        public readonly float GravityWellPullStrength;

        public SizeScaledWeaponOutput(float signedSizeDelta,
            float explosionRadius, float bleedDamagePerSecond,
            float projectileScale, float gravityWellPullStrength)
        {
            SignedSizeDelta = signedSizeDelta;
            ExplosionRadius = explosionRadius;
            BleedDamagePerSecond = bleedDamagePerSecond;
            ProjectileScale = projectileScale;
            GravityWellPullStrength = gravityWellPullStrength;
        }
    }

    public readonly struct RuntimeWeaponProfile
    {
        public readonly WeaponData SourceProfile;
        public readonly WeaponHand Hand;
        public readonly WeaponFireMode FireMode;
        public readonly float Damage;
        public readonly float FireInterval;
        public readonly float ProjectileReleaseDelay;
        public readonly float ProjectileLifetime;
        public readonly int MagazineSize;
        public readonly float ReloadTime;
        public readonly float ProjectileSpeed;
        public readonly int PelletCount;
        public readonly float ScatterHalfAngleDegrees;
        public readonly bool IsHoming;
        public readonly bool TracksPlayers;
        public readonly bool TracksAim;
        public readonly float HomingTurnSpeed;
        public readonly bool HasExplosion;
        public readonly float ExplosionRadius;
        public readonly bool AppliesSlow;
        public readonly float SlowPercent;
        public readonly float SlowDuration;
        public readonly int MaxBounces;
        public readonly float BleedDamagePerSecond;
        public readonly float BleedDuration;
        public readonly float LifeStealPercent;
        public readonly float ProjectileScale;
        public readonly bool GrowsOverDistance;
        public readonly float GrowthPerMetre;
        public readonly float3 DamageFalloff;
        public readonly float BounceVelocityRetention;
        public readonly int WallPenetrations;
        public readonly float WallDamageRetention;
        public readonly float GravityWellPullStrength;
        public readonly float LastWordDamageMultiplier;
        public readonly float HealthCostReloadFraction;
        public readonly float ProjectileDownwardAcceleration;

        public float SignedSizeDelta => Hand == WeaponHand.Right
            ? Mathf.Abs(Damage)
            : -Mathf.Abs(Damage);

        /// <summary>
        /// Snapshots the physical output and damage of a shot at the shooter's
        /// current size. Card modifiers are already resolved into this profile, so
        /// later resizing cannot alter the shot.
        /// Timing values such as speed, fire interval, reload and duration are not
        /// physical output and intentionally remain unchanged.
        /// </summary>
        public SizeScaledWeaponOutput CreateSizeScaledOutput(
            float playerSizeMultiplier, float explosionSizeMultiplier,
            float weaponDamageMultiplier)
        {
            float sizeMultiplier = Mathf.Max(0.01f, playerSizeMultiplier);
            float aoeMultiplier = Mathf.Max(0.01f, explosionSizeMultiplier);
            float damageMultiplier = Mathf.Max(0f, weaponDamageMultiplier);
            return new SizeScaledWeaponOutput(
                SignedSizeDelta * damageMultiplier,
                ExplosionRadius * aoeMultiplier,
                BleedDamagePerSecond * damageMultiplier,
                ProjectileScale * sizeMultiplier,
                GravityWellPullStrength * sizeMultiplier);
        }

        public RuntimeWeaponProfile(WeaponData sourceProfile, WeaponHand hand,
            WeaponFireMode fireMode, float damage, float fireInterval,
            float projectileReleaseDelay, int magazineSize, float reloadTime,
            float projectileSpeed, int pelletCount, float scatterHalfAngleDegrees,
            bool isHoming, bool tracksPlayers, bool tracksAim, float homingTurnSpeed,
            bool hasExplosion,
            float explosionRadius, bool appliesSlow, float slowPercent,
            float slowDuration, int maxBounces, float bleedDamagePerSecond,
            float bleedDuration, float lifeStealPercent, float projectileScale,
            bool growsOverDistance, float growthPerMetre,
            float bounceVelocityRetention, int wallPenetrations,
            float wallDamageRetention, float gravityWellPullStrength,
            float lastWordDamageMultiplier,
            float projectileDownwardAcceleration, float healthCostReloadFraction = -1f,
            float projectileLifetime = 0f, float3 damageFalloff = default)
        {
            SourceProfile = sourceProfile;
            Hand = hand;
            FireMode = fireMode;
            Damage = damage;
            FireInterval = fireInterval;
            ProjectileReleaseDelay = projectileReleaseDelay;
            ProjectileLifetime = projectileLifetime;
            MagazineSize = magazineSize;
            ReloadTime = reloadTime;
            ProjectileSpeed = projectileSpeed;
            PelletCount = pelletCount;
            ScatterHalfAngleDegrees = scatterHalfAngleDegrees;
            IsHoming = isHoming;
            TracksPlayers = tracksPlayers;
            TracksAim = tracksAim;
            HomingTurnSpeed = homingTurnSpeed;
            HasExplosion = hasExplosion;
            ExplosionRadius = explosionRadius;
            AppliesSlow = appliesSlow;
            SlowPercent = slowPercent;
            SlowDuration = slowDuration;
            MaxBounces = maxBounces;
            BleedDamagePerSecond = bleedDamagePerSecond;
            BleedDuration = bleedDuration;
            LifeStealPercent = lifeStealPercent;
            ProjectileScale = projectileScale;
            GrowsOverDistance = growsOverDistance;
            GrowthPerMetre = growthPerMetre;
            DamageFalloff = damageFalloff;
            BounceVelocityRetention = bounceVelocityRetention;
            WallPenetrations = wallPenetrations;
            WallDamageRetention = wallDamageRetention;
            GravityWellPullStrength = gravityWellPullStrength;
            LastWordDamageMultiplier = lastWordDamageMultiplier;
            HealthCostReloadFraction = healthCostReloadFraction;
            ProjectileDownwardAcceleration =
                Mathf.Max(0f, projectileDownwardAcceleration);
        }
    }

    public static class WeaponModifierResolver
    {
        public static RuntimeWeaponProfile Resolve(WeaponData baseProfile,
            WeaponData scatterProfile, WeaponHand hand,
            in PlayerModifierStacks modifiers,
            in ModifierGameplayTuning tuning, CardModifierCatalog catalog = null,
            CardModifierDefinition previewCard = null)
        {
            if (baseProfile == null)
            {
                return default;
            }

            ModifierTarget target = hand == WeaponHand.Left
                ? ModifierTarget.LeftHand
                : ModifierTarget.RightHand;
            int scatterStacks = modifiers.GetStacks(CardModifierKind.ScatterWeapon, target);
            bool UsesRecipe(CardModifierKind kind) => catalog?.FindByKind(kind)?.UsesEffectRecipe == true;
            if (UsesRecipe(CardModifierKind.ScatterWeapon))
                scatterStacks = 0;
            int extraPellets = 0;
            int extraMagazine = 0;
            int baseMagazineBonus = 0;
            float spreadSquared = 0f;
            float extraPull = 0f;
            float extraDamageMultiplier = 1f;
            float extraIntervalMultiplier = 1f;
            float extraReloadMultiplier = 1f;
            float extraSpeedMultiplier = 1f;
            float lifetimeMultiplier = 1f;
            float baseLifetimeOverride = float.PositiveInfinity;
            float extraSizeMultiplier = 1f;
            float extraDownwardAcceleration = 0f;
            int extraBounces = 0;
            float bounceRetention = 1f;
            float extraBlastRadius = 0f;
            float baseBlastBonus = 0f;
            bool workshopGrowth = false;
            float extraGrowth = 0f;
            float3 damageFalloff = default;
            int extraPenetrations = 0;
            float wallRetention = 1f;
            bool workshopSlow = false;
            float remainingMoveSpeed = 1f;
            float slowDuration = 0f;
            float extraBleed = 0f;
            float bleedDuration = 0f;
            float remainingLifeSteal = 1f;
            bool workshopTracksPlayers = false;
            bool workshopTracksAim = false;
            float playerTurnSpeed = 0f;
            float aimTurnSpeed = 0f;
            float lastRoundDamageBonus = 0f;
            float healthCostReload = float.PositiveInfinity;
            float minimumBlastRadius = 0f;
            float extraBlastMultiplier = 1f;
            for (int i = 0; i < PlayerModifierStacks.WorkshopCardCapacity; i++)
            {
                ulong entry = modifiers.GetWorkshopCard(i);
                int count = (byte)(entry >> (hand == WeaponHand.Left ? 32 : 40)) +
                    (byte)(entry >> 48);
                if (count == 0)
                    continue;
                int id = (int)(uint)entry;
                var card = previewCard != null && previewCard.CardId == id
                    ? previewCard : catalog?.FindById(id);
                if (card == null || !card.IsWorkshopCard)
                    continue;
                ApplyWorkshopEffects(card, count);
            }

            if (catalog != null)
            {
                foreach (var card in catalog.Cards)
                {
                    if (card == null || card.IsWorkshopCard || card.WorkshopEffects.Count == 0)
                        continue;
                    int count = modifiers.GetCardStacks(card, target) +
                        modifiers.GetCardStacks(card, ModifierTarget.Self);
                    if (count > 0)
                        ApplyWorkshopEffects(card, count);
                }
            }

            void ApplyWorkshopEffects(CardModifierDefinition card, int count)
            {
                foreach (var effect in card.WorkshopEffects)
                {
                    if (!effect.Enabled)
                        continue;
                    int applications = effect.ApplyOnce ? 1 : count;
                    switch (effect.Kind)
                    {
                        case WorkshopEffectKind.Scatter:
                            extraPellets += count * Mathf.Clamp(effect.ExtraPellets, 0, 64);
                            float spread = Mathf.Clamp(effect.SpreadDegrees, 0f, 90f);
                            spreadSquared += count * spread * spread;
                            extraMagazine += count * Mathf.Clamp(effect.MagazineDelta, -100, 100);
                            break;
                        case WorkshopEffectKind.GravityPull:
                            extraPull += count * Mathf.Clamp(effect.PullStrength, 0f, 100f);
                            break;
                        case WorkshopEffectKind.RapidFire:
                            extraDamageMultiplier *= Mathf.Pow(Mathf.Clamp(effect.DamageMultiplier, 0f, 4f), count);
                            extraIntervalMultiplier *= Mathf.Pow(Mathf.Clamp(effect.IntervalMultiplier, 0.05f, 4f), count);
                            extraMagazine += count * Mathf.Clamp(effect.MagazineDelta, -100, 100);
                            break;
                        case WorkshopEffectKind.ReloadTime:
                            extraReloadMultiplier *= Mathf.Pow(Mathf.Clamp(effect.ReloadMultiplier, 0.05f, 4f), count);
                            break;
                        case WorkshopEffectKind.BulletSpeed:
                            extraSpeedMultiplier *= Mathf.Pow(Mathf.Clamp(effect.StatMultiplier, 0.05f, 4f), applications);
                            break;
                        case WorkshopEffectKind.BulletLifetime:
                            if (effect.BaseProjectileLifetime > 0f && !float.IsInfinity(effect.BaseProjectileLifetime))
                                baseLifetimeOverride = Mathf.Min(baseLifetimeOverride, effect.BaseProjectileLifetime);
                            lifetimeMultiplier = Mathf.Clamp(lifetimeMultiplier *
                                Mathf.Pow(Mathf.Clamp(effect.StatMultiplier, 0.05f, 4f), count), 0.01f, 20f);
                            break;
                        case WorkshopEffectKind.BulletSize:
                            extraSizeMultiplier *= ResolveWorkshopMultiplier(effect, count, 0.05f);
                            break;
                        case WorkshopEffectKind.Ammo:
                            int rounds = count * Mathf.Clamp(effect.MagazineDelta, -100, 100);
                            if (card.UsesEffectRecipe && card.Kind == CardModifierKind.MagazineCapacity)
                                baseMagazineBonus += rounds;
                            else
                                extraMagazine += rounds;
                            break;
                        case WorkshopEffectKind.ShotsPerSecond:
                            extraIntervalMultiplier /= Mathf.Pow(Mathf.Clamp(effect.StatMultiplier, 0.05f, 4f), count);
                            break;
                        case WorkshopEffectKind.BulletMass:
                            extraDownwardAcceleration += count * Mathf.Clamp(effect.DownwardAcceleration, 0f, 100f);
                            break;
                        case WorkshopEffectKind.Explosive:
                            if (effect.ApplyOnce)
                                minimumBlastRadius = Mathf.Max(minimumBlastRadius, effect.BlastRadius);
                            else if (card.UsesEffectRecipe && card.Kind == CardModifierKind.ExplosionRadius)
                                baseBlastBonus += count * effect.BlastRadius;
                            else
                                extraBlastRadius += count * Mathf.Clamp(effect.BlastRadius, 0f, 100f);
                            break;
                        case WorkshopEffectKind.Damage:
                            extraDamageMultiplier *= ResolveWorkshopMultiplier(effect, count, 0f);
                            break;
                        case WorkshopEffectKind.BlastRadiusScale:
                            extraBlastMultiplier *= ResolveWorkshopMultiplier(effect, count, 0f);
                            break;
                        case WorkshopEffectKind.LinearReloadTime:
                            extraReloadMultiplier *= Mathf.Max(Mathf.Clamp(effect.MinimumMultiplier, 0.01f, 1f),
                                1f - count * Mathf.Clamp(effect.StatMultiplier, 0f, 0.5f));
                            break;
                        case WorkshopEffectKind.Ricochet:
                            extraBounces += count * Mathf.Clamp(effect.BounceCount, 0, 32);
                            bounceRetention = Mathf.Min(bounceRetention, Mathf.Clamp01(effect.BounceRetention));
                            break;
                        case WorkshopEffectKind.DamageFalloffOverDistance:
                        {
                            float start = Mathf.Max(0f, effect.DamageFalloffStart);
                            float end = Mathf.Max(start + 0.01f, effect.DamageFalloffEnd);
                            float minimum = Mathf.Pow(Mathf.Clamp01(effect.DamageFalloffMinimumPercent / 100f), applications);
                            damageFalloff = damageFalloff.y <= 0f
                                ? new float3(start, end, minimum)
                                : new float3(Mathf.Min(damageFalloff.x, start),
                                    Mathf.Min(damageFalloff.y, end), damageFalloff.z * minimum);
                            break;
                        }
                        case WorkshopEffectKind.GrowthOverDistance:
                            workshopGrowth = true;
                            extraGrowth += count * Mathf.Max(0f, effect.GrowthPerMetre);
                            break;
                        case WorkshopEffectKind.WallPenetration:
                            extraPenetrations += count * Mathf.Clamp(effect.PenetrationCount, 0, 32);
                            wallRetention = Mathf.Min(wallRetention, Mathf.Clamp01(effect.WallDamageRetention));
                            break;
                        case WorkshopEffectKind.SlowOnHit:
                            workshopSlow = true;
                            remainingMoveSpeed *= Mathf.Pow(1f - Mathf.Clamp01(effect.EffectStrength), count);
                            slowDuration = Mathf.Max(slowDuration, effect.DurationSeconds);
                            break;
                        case WorkshopEffectKind.DamageOverTime:
                            extraBleed += count * Mathf.Max(0f, effect.EffectStrength);
                            bleedDuration = Mathf.Max(bleedDuration, effect.DurationSeconds);
                            break;
                        case WorkshopEffectKind.LifeSteal:
                            remainingLifeSteal *= Mathf.Pow(1f - Mathf.Clamp01(effect.EffectStrength), count);
                            break;
                        case WorkshopEffectKind.TrackPlayers:
                            workshopTracksPlayers = true;
                            playerTurnSpeed += count * Mathf.Max(0f, effect.EffectStrength);
                            break;
                        case WorkshopEffectKind.FollowAim:
                            workshopTracksAim = true;
                            aimTurnSpeed += count * Mathf.Max(0f, effect.EffectStrength);
                            break;
                        case WorkshopEffectKind.LastRoundDamage:
                            lastRoundDamageBonus += count * Mathf.Max(0f, effect.EffectStrength);
                            break;
                        case WorkshopEffectKind.HealthCostReload:
                            healthCostReload = Mathf.Min(healthCostReload, Mathf.Clamp01(effect.EffectStrength) / count);
                            break;
                        case WorkshopEffectKind.PelletsPerShot:
                            extraPellets += count * Mathf.Clamp(effect.ExtraPellets, 0, 64);
                            break;
                        case WorkshopEffectKind.Spread:
                            float extraSpread = Mathf.Clamp(effect.SpreadDegrees, 0f, 90f);
                            spreadSquared += count * extraSpread * extraSpread;
                            break;
                    }
                }
            }

            bool scatter = scatterStacks > 0;
            WeaponData source = scatter && scatterProfile != null
                ? scatterProfile
                : baseProfile;
            int damageStacks = modifiers.GetStacks(CardModifierKind.DamagePercent, target);
            int explosionStacks = modifiers.GetStacks(CardModifierKind.ExplosionRadius, target);
            if (UsesRecipe(CardModifierKind.ExplosionRadius)) explosionStacks = 0;
            int homingStacks = modifiers.GetStacks(CardModifierKind.HomingProjectiles, target);
            int wireGuidedStacks = modifiers.GetStacks(CardModifierKind.WireGuided, target);
            if (UsesRecipe(CardModifierKind.HomingProjectiles)) homingStacks = 0;
            if (UsesRecipe(CardModifierKind.WireGuided)) wireGuidedStacks = 0;
            int reloadStacks = modifiers.GetStacks(CardModifierKind.ReloadSpeed, target);
            int ammoStacks = modifiers.GetStacks(CardModifierKind.MagazineCapacity, target);
            if (UsesRecipe(CardModifierKind.DamagePercent)) damageStacks = 0;
            if (UsesRecipe(CardModifierKind.ReloadSpeed)) reloadStacks = 0;
            if (UsesRecipe(CardModifierKind.MagazineCapacity)) ammoStacks = 0;
            int bleedStacks = modifiers.GetStacks(CardModifierKind.Bleed, target);
            if (UsesRecipe(CardModifierKind.Bleed)) bleedStacks = 0;
            int bounceStacks = modifiers.GetStacks(CardModifierKind.Bounce, target);
            int siphonStacks = modifiers.GetStacks(CardModifierKind.LifeSiphon, target);
            if (UsesRecipe(CardModifierKind.LifeSiphon)) siphonStacks = 0;
            int armourPiercingStacks = modifiers.GetStacks(
                CardModifierKind.ArmourPiercing, target);
            if (UsesRecipe(CardModifierKind.ArmourPiercing)) armourPiercingStacks = 0;
            int rapidFireStacks = modifiers.GetStacks(CardModifierKind.RapidFire,
                target);
            int gravityWellStacks = modifiers.GetStacks(CardModifierKind.GravityWell,
                target);
            if (UsesRecipe(CardModifierKind.RapidFire))
                rapidFireStacks = 0;
            if (UsesRecipe(CardModifierKind.GravityWell))
                gravityWellStacks = 0;
            int lastWordStacks = modifiers.GetStacks(CardModifierKind.LastWord,
                target);
            if (UsesRecipe(CardModifierKind.LastWord)) lastWordStacks = 0;
            int bloodReloadStacks = modifiers.GetStacks(CardModifierKind.BloodReload, target);
            if (bloodReloadStacks > 0 && !UsesRecipe(CardModifierKind.BloodReload))
            {
                float cost = catalog?.FindByKind(CardModifierKind.BloodReload)?.ValuePerStack ?? 0.05f;
                healthCostReload = Mathf.Min(healthCostReload, Mathf.Max(0f, cost) / bloodReloadStacks);
            }
            int grenadeLauncherStacks = modifiers.GetStacks(
                CardModifierKind.GrenadeLauncher, target);
            if (UsesRecipe(CardModifierKind.GrenadeLauncher))
                grenadeLauncherStacks = 0;
            int bulletSizeStacks = modifiers.GetStacks(CardModifierKind.BulletSize,
                target);
            int bulletSpeedStacks = modifiers.GetStacks(CardModifierKind.BulletSpeed,
                target);
            if (UsesRecipe(CardModifierKind.BulletSize)) bulletSizeStacks = 0;
            if (UsesRecipe(CardModifierKind.BulletSpeed)) bulletSpeedStacks = 0;
            int growthStacks = modifiers.GetStacks(CardModifierKind.BulletGrowth,
                target);
            if (UsesRecipe(CardModifierKind.BulletGrowth)) growthStacks = 0;
            bool growsOverDistance = growthStacks > 0 || workshopGrowth;
            float damage = bleedStacks > 0
                ? 0f
                : source.Damage * (1f + damageStacks * Mathf.Max(0f, tuning.DamagePerStack));
            damage *= 1f + bulletSizeStacks * Mathf.Max(0f,
                tuning.BulletSizeDamagePerStack);
            if (siphonStacks > 0)
            {
                // Every Siphon stack increases the healing ceiling, but its damage
                // drawback compounds so the weapon becomes a dedicated sustain tool.
                damage *= Mathf.Pow(Mathf.Max(0f,
                    tuning.LifeSiphonDamageMultiplier), siphonStacks);
            }
            if (rapidFireStacks > 0)
            {
                damage *= Mathf.Pow(Mathf.Max(0f,
                    tuning.RapidFireDamageMultiplier), rapidFireStacks);
            }
            float baseExplosionRadius = source.Behavior == ProjectileBehavior.AreaOfEffect
                ? Mathf.Max(0f, source.AoeRadius)
                : 0f;
            float explosionRadius = Mathf.Max(0f,
                baseExplosionRadius + baseBlastBonus + explosionStacks *
                tuning.ExplosionRadiusPerStack);
            bool tracksPlayers = homingStacks > 0 || workshopTracksPlayers;
            bool tracksAim = wireGuidedStacks > 0 || workshopTracksAim;
            bool isHoming = source.IsGuidedProjectile || tracksPlayers || tracksAim;
            float playerTrackingSpeed = playerTurnSpeed +
                homingStacks * Mathf.Max(0f, tuning.AddedHomingTurnSpeed);
            float liveAimSpeed = aimTurnSpeed +
                wireGuidedStacks * Mathf.Max(0f, tuning.WireGuidedTurnSpeed);
            // Wire Guided supplies the steering rate on a combined shot;
            // Homing's main contribution is a small bias to the target direction.
            float homingTurnSpeed = tracksAim
                ? liveAimSpeed + (tracksPlayers ? playerTrackingSpeed * 0.15f : 0f)
                : tracksPlayers ? playerTrackingSpeed : source.IsGuidedProjectile
                    ? Mathf.Max(0f, source.GuidedTurnSpeed)
                    : 0f;
            int slowStacks = modifiers.GetStacks(CardModifierKind.SlowTarget, target);
            if (UsesRecipe(CardModifierKind.SlowTarget)) slowStacks = 0;
            bool appliesSlow = slowStacks > 0 || workshopSlow;
            float slowPercent = 1f - remainingMoveSpeed *
                Mathf.Pow(1f - Mathf.Clamp01(tuning.SlowPercent), slowStacks);
            float reloadMultiplier = Mathf.Max(tuning.MinimumReloadMultiplier,
                1f - reloadStacks * Mathf.Clamp(tuning.ReloadTimeReductionPerStack, 0f, 0.5f));
            if (appliesSlow)
            {
                reloadMultiplier *= Mathf.Pow(
                    Mathf.Max(0f, tuning.SlowReloadMultiplier), slowStacks);
            }
            reloadMultiplier *= Mathf.Pow(Mathf.Max(0f, tuning.AmmoReloadMultiplier),
                ammoStacks);
            int magazineSize = Mathf.Max(1, source.MagazineSize + baseMagazineBonus +
                ammoStacks * Mathf.Max(0, tuning.AmmoPerStack));
            if (scatter) magazineSize = Mathf.Max(1,
                magazineSize + scatterStacks * tuning.ScatterMagazineDelta);
            magazineSize = Mathf.Max(1, magazineSize +
                rapidFireStacks * tuning.RapidFireMagazineDelta);
            int pelletCount = scatter
                ? 1 + scatterStacks * Mathf.Max(0, tuning.ScatterPelletCount - 1)
                : 1;
            float scatterHalfAngle = scatter
                ? Mathf.Max(0f, tuning.ScatterHalfAngleDegrees) *
                  Mathf.Sqrt(scatterStacks)
                : 0f;
            float projectileScale = (1f + bulletSizeStacks *
                                    tuning.BulletSizeScalePerStack) *
                                    Mathf.Pow(tuning.BulletSpeedScaleMultiplier,
                                        bulletSpeedStacks);
            float projectileSpeed = source.ProjectileSpeed *
                                    Mathf.Pow(tuning.BulletSpeedMultiplierPerStack,
                                        bulletSpeedStacks);
            if (homingStacks > 0)
            {
                projectileSpeed *= Mathf.Pow(Mathf.Max(0f,
                    tuning.HomingProjectileSpeedMultiplier), homingStacks);
            }
            if (grenadeLauncherStacks > 0)
            {
                // The conversion happens once; additional stacks shape the arc
                // without making the projectile exponentially slower.
                projectileSpeed *= Mathf.Max(0f,
                    tuning.GrenadeSpeedMultiplier);
                // Preserve grenade behaviour when combined with a source-changing
                // card such as Scatter, whose base projectiles are not explosive.
                explosionRadius = Mathf.Max(explosionRadius,
                    tuning.GrenadeExplosionRadius);
            }
            explosionRadius = Mathf.Max(explosionRadius, minimumBlastRadius);
            explosionRadius *= Mathf.Pow(tuning.BulletSpeedExplosionMultiplier,
                bulletSpeedStacks) * extraBlastMultiplier;

            // Grenade motion belongs to the card, never the source weapon.
            // It preserves the shot's forward launch direction and contributes
            // only downward acceleration; there is no artificial upward kick.
            float projectileDownwardAcceleration = grenadeLauncherStacks *
                Mathf.Max(0f, tuning.ProjectileGravityPerStack);
            explosionRadius += extraBlastRadius;
            bool hasSpread = scatter || extraPellets > 0 || spreadSquared > 0f;

            return new RuntimeWeaponProfile(
                source,
                hand,
                hasSpread ? WeaponFireMode.Scatter : WeaponFireMode.Standard,
                damage * Mathf.Clamp(extraDamageMultiplier, 0f, 100f),
                Mathf.Max(0.001f, source.CooldownInMs *
                    Mathf.Pow(Mathf.Max(0f,
                        tuning.RapidFireIntervalMultiplier), rapidFireStacks) *
                    Mathf.Clamp(extraIntervalMultiplier, 0.01f, 100f)),
                Mathf.Max(0f, source.ProjectileReleaseDelay),
                Mathf.Max(1, magazineSize + extraMagazine),
                Mathf.Max(0f, source.ReloadTime * reloadMultiplier *
                    Mathf.Clamp(extraReloadMultiplier, 0.01f, 100f)),
                Mathf.Max(0f, projectileSpeed * Mathf.Clamp(extraSpeedMultiplier, 0.01f, 100f)),
                extraPellets > 0 ? Mathf.Clamp(pelletCount + extraPellets, 1, 128) : Mathf.Max(1, pelletCount),
                Mathf.Sqrt(scatterHalfAngle * scatterHalfAngle + spreadSquared),
                isHoming,
                tracksPlayers,
                tracksAim,
                homingTurnSpeed,
                explosionRadius > 0f,
                explosionRadius,
                appliesSlow,
                slowPercent,
                Mathf.Max(slowDuration, slowStacks > 0 ? tuning.SlowDuration : 0f),
                extraBounces + (UsesRecipe(CardModifierKind.Bounce) ? 0 :
                    Mathf.Max(0, Mathf.RoundToInt(bounceStacks * tuning.BounceCountPerStack))),
                (hand == WeaponHand.Right ? 1f : -1f) *
                    (extraBleed + bleedStacks * Mathf.Max(0f, tuning.BleedDamagePerSecond)),
                Mathf.Max(bleedDuration, bleedStacks > 0 ? tuning.BleedDuration : 0f),
                1f - remainingLifeSteal * Mathf.Pow(1f - Mathf.Clamp01(tuning.LifeStealPercent), siphonStacks),
                Mathf.Max(0.1f, projectileScale * Mathf.Clamp(extraSizeMultiplier, 0.01f, 100f)), growsOverDistance,
                growsOverDistance
                    ? extraGrowth + growthStacks * Mathf.Max(0f, tuning.BulletGrowthPerMetre)
                    : 0f,
                extraBounces > 0 ? bounceRetention : Mathf.Clamp01(tuning.BounceVelocityRetention),
                armourPiercingStacks + extraPenetrations,
                extraPenetrations > 0 ? wallRetention : Mathf.Clamp01(tuning.WallDamageRetention),
                gravityWellStacks * Mathf.Max(0f,
                    tuning.GravityWellPullPerStack) + extraPull,
                1f + lastWordStacks * Mathf.Max(0f,
                    tuning.LastWordDamagePerStack) + lastRoundDamageBonus,
                projectileDownwardAcceleration + extraDownwardAcceleration,
                float.IsPositiveInfinity(healthCostReload) ? -1f : healthCostReload,
                (float.IsPositiveInfinity(baseLifetimeOverride) ? source.ProjectileFuseTime : baseLifetimeOverride) * lifetimeMultiplier, damageFalloff);
        }

        public static float EvaluateDamageFalloff(float3 falloff, float distance) =>
            falloff.y > falloff.x
                ? Mathf.Lerp(1f, falloff.z, Mathf.InverseLerp(falloff.x, falloff.y, distance))
                : 1f;

        private static float ResolveWorkshopMultiplier(WorkshopEffect effect, int count, float minimum)
        {
            float multiplier = Mathf.Clamp(effect.StatMultiplier, minimum, 4f);
            return effect.LinearStacking ? Mathf.Max(minimum, 1f + (multiplier - 1f) * count)
                : Mathf.Pow(multiplier, count);
        }

        public static Vector3 ApplyScatterDirection(Vector3 forward,
            float halfAngleDegrees, uint shotTick, int shooterNetworkId,
            int pelletIndex)
        {
            Vector3 normalizedForward = forward.sqrMagnitude > 0.0001f
                ? forward.normalized
                : Vector3.forward;
            float maximumAngle = Mathf.Max(0f, halfAngleDegrees);
            if (maximumAngle <= 0f)
            {
                return normalizedForward;
            }

            uint seed = math.hash(new uint4(
                shotTick,
                unchecked((uint)shooterNetworkId),
                unchecked((uint)pelletIndex),
                0x9E3779B9u)) | 1u;
            var random = Unity.Mathematics.Random.CreateFromIndex(seed);
            float coneRadius = Mathf.Sqrt(random.NextFloat());
            float angle = Mathf.Deg2Rad * maximumAngle * coneRadius;
            float azimuth = random.NextFloat(0f, Mathf.PI * 2f);
            Vector3 referenceUp = Mathf.Abs(Vector3.Dot(normalizedForward, Vector3.up)) > 0.99f
                ? Vector3.right
                : Vector3.up;
            Vector3 right = Vector3.Cross(referenceUp, normalizedForward).normalized;
            Vector3 up = Vector3.Cross(normalizedForward, right).normalized;
            Vector3 radial = right * Mathf.Cos(azimuth) + up * Mathf.Sin(azimuth);
            return (normalizedForward * Mathf.Cos(angle) + radial * Mathf.Sin(angle)).normalized;
        }
    }
}
