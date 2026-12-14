using UnityEngine;

namespace Unity.MP_FPS.Cards
{
    public struct DeployableShieldValues
    {
        public float Health, Height, Width, Lifetime, Cooldown, ReflectReduction;

        internal void Add(in WorkshopEffect effect, int count)
        {
            Health += Mathf.Max(1f, effect.ShieldHealth) * (1f + 0.25f * (count - 1));
            Width = Mathf.Max(Width, Mathf.Max(effect.ShieldWidth, 0.25f));
            Height = Mathf.Max(Height, Mathf.Max(effect.ShieldHeight, 0.25f));
            Lifetime = Mathf.Max(Lifetime, Mathf.Max(effect.DurationSeconds, 0.1f));
            Cooldown = Mathf.Max(Cooldown, effect.CooldownSeconds);
            ReflectReduction = Mathf.Max(ReflectReduction, Mathf.Clamp01(effect.ReflectDurationReductionPercent / 100f));
        }
    }

    public struct PlayerEffectValues
    {
        public float HealthBonus;
        public int ExtraReflectCharges;
        public DeployableShieldValues BubbleShield, ShieldWall;
        public bool HasDeployableShield => BubbleShield.Health > 0f || ShieldWall.Health > 0f;
        public int LethalHitUses;
        public float LethalHitProtectionSeconds;
        public float ShieldSpeedBonus;
        public float ReflectHealing;
        public bool SwapOnReflect;
        public float DefenderFreeze;
        public float AttackerFreeze;
        public int ShieldDecoys;
        public float DecoyDuration;
        public bool AbsorbsProjectiles;
        public float AbsorptionRadius;
        public float AbsorptionDurationBonus;
        public float ReflectSlow;
        public float ReflectSlowDuration;
        public float LargeHealthBonus, SmallHealthBonus, LargeDamageReduction, SmallDamageReduction;
        public float SmallMobilityBonus, LargeStompSpeedPenalty;
        public float SmallOutgoingBonus, SmallIncomingBonus;
        public int ShockwaveStacks, StompStacks;
        public float ShockwaveRadius, ShockwaveForce, ShockwaveDamage, ShockwaveCooldown;
        public float StompRadius, StompDamageRadius, StompDamage;
    }

    public static class PlayerEffectResolver
    {
        public static PlayerEffectValues Resolve(in PlayerModifierStacks stacks,
            CardModifierCatalog catalog, CardModifierDefinition previewCard = null)
        {
            var health = catalog?.FindByKind(CardModifierKind.MoreHealth);
            var reflect = catalog?.FindByKind(CardModifierKind.ExtraReflectCharge);
            var secondChance = catalog?.FindByKind(CardModifierKind.SecondChance);
            var values = new PlayerEffectValues
            {
                HealthBonus = health?.UsesEffectRecipe == true ? 0f :
                    stacks.MoreHealth * Mathf.Max(0f, health?.ValuePerStack ?? 0f),
                ExtraReflectCharges = reflect?.UsesEffectRecipe == true ? 0 : stacks.ExtraReflectCharges,
                LethalHitUses = secondChance?.UsesEffectRecipe == true ? 0 : stacks.SecondChance,
                LethalHitProtectionSeconds = secondChance?.UsesEffectRecipe == true || stacks.SecondChance == 0
                    ? 0f : Mathf.Max(0f, secondChance?.EffectDurationSeconds ?? 0f)
            };
            int LegacyCount(CardModifierKind kind, int count, out CardModifierDefinition definition)
            {
                definition = count > 0 ? catalog?.FindByKind(kind) : null;
                return definition?.UsesEffectRecipe == true ? 0 : count;
            }
            int speed = LegacyCount(CardModifierKind.ShieldSpeed, stacks.ShieldSpeed, out var speedCard);
            int heal = LegacyCount(CardModifierKind.ReflectHealing, stacks.ReflectHealing, out var healCard);
            int swap = LegacyCount(CardModifierKind.SwapOnReflect, stacks.SwapOnReflect, out var swapCard);
            int decoys = LegacyCount(CardModifierKind.MirrorImage, stacks.MirrorImage, out var decoyCard);
            int absorption = LegacyCount(CardModifierKind.NullField, stacks.NullField, out var absorbCard);
            int slow = LegacyCount(CardModifierKind.SlowShield, stacks.SlowShield, out var slowCard);
            values.ShieldSpeedBonus = speed * Mathf.Max(0f, speedCard?.ValuePerStack ?? 0.5f);
            values.ReflectHealing = CombineFraction(0f, healCard?.ValuePerStack ?? 0f, heal);
            values.SwapOnReflect = swap > 0;
            values.DefenderFreeze = swap > 0 ? swapCard?.TeleportFreezeSeconds ?? 0f : 0f;
            values.AttackerFreeze = values.DefenderFreeze * swap;
            values.ShieldDecoys = decoys;
            values.DecoyDuration = decoys > 0 ? Mathf.Max(0.1f, decoyCard?.EffectDurationSeconds ?? 2f) : 0f;
            values.AbsorbsProjectiles = absorption > 0;
            values.AbsorptionRadius = absorption > 0 ? Mathf.Max(0f, absorbCard?.EffectRadiusMetres ?? 0f) : 0f;
            values.AbsorptionDurationBonus = absorption * Mathf.Max(0f, absorbCard?.ValuePerStack ?? 0f);
            values.ReflectSlow = CombineFraction(0f, slowCard?.ValuePerStack ?? 0f, slow);
            values.ReflectSlowDuration = slow > 0 ? Mathf.Max(0f, slowCard?.EffectDurationSeconds ?? 0f) * (1f + 0.5f * (slow - 1)) : 0f;
            int large = LegacyCount(CardModifierKind.BigHealthCapacity, stacks.BigHealthCapacity, out var largeCard);
            int small = LegacyCount(CardModifierKind.SmallHealthCapacity, stacks.SmallHealthCapacity, out var smallCard);
            int mobility = LegacyCount(CardModifierKind.SmallTarget, stacks.SmallTarget, out var mobilityCard);
            int tiny = LegacyCount(CardModifierKind.TinyTerror, stacks.TinyTerror, out var tinyCard);
            int shockwave = LegacyCount(CardModifierKind.ConservationOfMass, stacks.ConservationOfMass, out var shockwaveCard);
            int stomp = LegacyCount(CardModifierKind.HeavyFooted, stacks.HeavyFooted, out var stompCard);
            values.LargeHealthBonus = large * Mathf.Max(0f, largeCard?.ValuePerStack ?? 0f);
            values.SmallHealthBonus = small * Mathf.Max(0f, smallCard?.ValuePerStack ?? 0f);
            values.LargeDamageReduction = large * (largeCard?.DamageReductionPercent ?? 0f);
            values.SmallDamageReduction = small * (smallCard?.DamageReductionPercent ?? 0f);
            values.SmallMobilityBonus = mobility * Mathf.Max(0f, mobilityCard?.ValuePerStack ?? 0.1f);
            values.SmallOutgoingBonus = tiny * Mathf.Max(0f, tinyCard?.ValuePerStack ?? 0.2f);
            values.SmallIncomingBonus = tiny == 0 ? 0f : Mathf.Pow(Mathf.Max(0f, tinyCard?.IncomingDamageMultiplierPerStack ?? 1.2f), tiny) - 1f;
            values.ShockwaveStacks = shockwave;
            values.StompStacks = stomp;
            if (shockwave > 0)
            {
                values.ShockwaveRadius = Mathf.Max(0f, shockwaveCard?.EffectRadiusMetres ?? 4f);
                values.ShockwaveForce = shockwave * Mathf.Max(0f, shockwaveCard?.ValuePerStack ?? 8f);
                values.ShockwaveDamage = shockwave * Mathf.Max(0f, shockwaveCard?.AreaDamagePerStack ?? 10f);
                values.ShockwaveCooldown = Mathf.Max(0.01f, shockwaveCard?.EffectDurationSeconds ?? 10f);
            }
            if (stomp > 0)
            {
                values.StompRadius = Mathf.Max(0f, stompCard?.EffectRadiusMetres ?? 4f);
                values.StompDamageRadius = Mathf.Max(0f, stompCard?.SecondaryEffectRadiusMetres ?? 1f);
                values.StompDamage = stomp * Mathf.Max(0f, stompCard?.ValuePerStack ?? 50f);
                values.LargeStompSpeedPenalty = 1f - Mathf.Pow(Mathf.Max(0f, stompCard?.MovementSpeedMultiplierPerStack ?? 0.5f), stomp);
            }

            if (catalog != null)
            {
                foreach (var card in catalog.Cards)
                {
                    if (card == null || card.IsWorkshopCard || card.WorkshopEffects.Count == 0)
                        continue;
                    Apply(card, stacks.GetCardStacks(card, ModifierTarget.Self) +
                        stacks.GetCardStacks(card, ModifierTarget.LeftHand) +
                        stacks.GetCardStacks(card, ModifierTarget.RightHand), ref values);
                }
            }

            for (int i = 0; i < PlayerModifierStacks.WorkshopCardCapacity; i++)
            {
                ulong entry = stacks.GetWorkshopCard(i);
                int count = (byte)(entry >> 32) + (byte)(entry >> 40) + (byte)(entry >> 48);
                if (count == 0)
                    continue;
                int id = (int)(uint)entry;
                var card = previewCard != null && previewCard.CardId == id
                    ? previewCard : catalog?.FindById(id);
                if (card != null && card.IsWorkshopCard)
                    Apply(card, count, ref values);
            }
            return values;
        }

        private static void Apply(CardModifierDefinition card, int count, ref PlayerEffectValues values)
        {
            if (count <= 0)
                return;
            foreach (var effect in card.WorkshopEffects)
            {
                if (!effect.Enabled)
                    continue;
                switch (effect.Kind)
                {
                    case WorkshopEffectKind.DeployableBubble:
                        values.BubbleShield.Add(in effect, count);
                        break;
                    case WorkshopEffectKind.DeployableWall:
                        values.ShieldWall.Add(in effect, count);
                        break;
                    case WorkshopEffectKind.MaximumHealth:
                        values.HealthBonus += count * Mathf.Max(0f, effect.EffectStrength);
                        break;
                    case WorkshopEffectKind.ReflectCharges:
                        values.ExtraReflectCharges += count * Mathf.Clamp(Mathf.RoundToInt(effect.EffectStrength), 0, 32);
                        break;
                    case WorkshopEffectKind.SurviveLethalHit:
                        int uses = Mathf.Clamp(Mathf.RoundToInt(effect.EffectStrength), 0, 32);
                        values.LethalHitUses += count * uses;
                        if (uses > 0)
                            values.LethalHitProtectionSeconds = Mathf.Max(values.LethalHitProtectionSeconds, effect.DurationSeconds);
                        break;
                    case WorkshopEffectKind.ShieldMovementSpeed:
                        values.ShieldSpeedBonus += count * Mathf.Max(0f, effect.EffectStrength);
                        break;
                    case WorkshopEffectKind.HealOnReflect:
                        values.ReflectHealing = CombineFraction(values.ReflectHealing, effect.EffectStrength, count);
                        break;
                    case WorkshopEffectKind.SwapOnReflect:
                        values.SwapOnReflect = true;
                        values.DefenderFreeze = Mathf.Max(values.DefenderFreeze, effect.DurationSeconds);
                        values.AttackerFreeze = Mathf.Max(values.AttackerFreeze, effect.DurationSeconds * count);
                        break;
                    case WorkshopEffectKind.ShieldDecoys:
                        values.ShieldDecoys = Mathf.Min(255, values.ShieldDecoys + count * Mathf.Clamp(Mathf.RoundToInt(effect.EffectStrength), 0, 32));
                        values.DecoyDuration = Mathf.Max(values.DecoyDuration, Mathf.Max(0.1f, effect.DurationSeconds));
                        break;
                    case WorkshopEffectKind.ProjectileAbsorption:
                        values.AbsorbsProjectiles = true;
                        values.AbsorptionRadius = Mathf.Max(values.AbsorptionRadius, effect.BlastRadius);
                        values.AbsorptionDurationBonus += count * Mathf.Max(0f, effect.DurationSeconds);
                        break;
                    case WorkshopEffectKind.SlowOnReflect:
                        values.ReflectSlow = CombineFraction(values.ReflectSlow, effect.EffectStrength, count);
                        values.ReflectSlowDuration = Mathf.Max(values.ReflectSlowDuration,
                            effect.DurationSeconds * (1f + 0.5f * (count - 1)));
                        break;
                    case WorkshopEffectKind.LargeSizeCapacity:
                        values.LargeHealthBonus += count * Mathf.Max(0f, effect.EffectStrength);
                        values.LargeDamageReduction += count * Mathf.Clamp01(effect.StatMultiplier);
                        break;
                    case WorkshopEffectKind.SmallSizeCapacity:
                        values.SmallHealthBonus += count * Mathf.Max(0f, effect.EffectStrength);
                        values.SmallDamageReduction += count * Mathf.Clamp01(effect.StatMultiplier);
                        break;
                    case WorkshopEffectKind.ShrinkShockwave:
                        values.ShockwaveStacks += count;
                        values.ShockwaveRadius = Mathf.Max(values.ShockwaveRadius, effect.BlastRadius);
                        values.ShockwaveForce += count * Mathf.Max(0f, effect.Force);
                        values.ShockwaveDamage += count * Mathf.Max(0f, effect.EffectStrength);
                        values.ShockwaveCooldown = Mathf.Max(values.ShockwaveCooldown, effect.CooldownSeconds);
                        break;
                    case WorkshopEffectKind.LandingStomp:
                        values.StompStacks += count;
                        values.StompRadius = Mathf.Max(values.StompRadius, effect.BlastRadius);
                        values.StompDamageRadius = Mathf.Max(values.StompDamageRadius, effect.SecondaryRadius);
                        values.StompDamage += count * Mathf.Max(0f, effect.EffectStrength);
                        values.LargeStompSpeedPenalty = 1f - (1f - values.LargeStompSpeedPenalty) * Mathf.Pow(Mathf.Max(0f, effect.StatMultiplier), count);
                        break;
                    case WorkshopEffectKind.SmallSizeMobility:
                        values.SmallMobilityBonus += count * Mathf.Max(0f, effect.EffectStrength);
                        break;
                    case WorkshopEffectKind.SmallSizeDamageTradeoff:
                        values.SmallOutgoingBonus += count * Mathf.Max(0f, effect.EffectStrength);
                        values.SmallIncomingBonus = (1f + values.SmallIncomingBonus) * Mathf.Pow(Mathf.Max(0f, effect.StatMultiplier), count) - 1f;
                        break;
                }
            }
        }

        private static float CombineFraction(float current, float perStack, int count) =>
            count == 0 ? current : 1f - (1f - current) * Mathf.Pow(1f - Mathf.Clamp01(perStack), count);
    }
}
