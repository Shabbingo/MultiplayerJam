using System.Collections.Generic;
using Unity.MP_FPS.Cards;
using UnityEngine;

namespace Unity.MP_FPS.UI
{
    public static class HeldCardStatText
    {
        public static string Describe(CardModifierDefinition card)
        {
            var lines = new List<string>();
            foreach (var effect in card.WorkshopEffects)
            {
                if (!effect.Enabled) continue;
                string stat = Describe(effect);
                if (!string.IsNullOrEmpty(stat)) lines.Add(stat);
            }
            return string.Join("\n", lines);
        }

        public static string DescribeDraft(CardModifierDefinition card)
        {
            if (!string.IsNullOrWhiteSpace(card.DraftTextOverride))
                return card.DraftTextOverride.Trim();

            var lines = new List<string>();
            foreach (var effect in card.WorkshopEffects)
            {
                if (!effect.Enabled) continue;
                string stat = DescribeDraft(effect);
                if (!string.IsNullOrEmpty(stat)) lines.Add(stat);
            }

            return string.Join("\n", lines);
        }

        public static string GetDraftType(CardModifierDefinition card)
        {
            if (card.DraftTarget == ModifierTarget.LeftHand) return "SPELL";
            if (card.DraftTarget == ModifierTarget.None) return "NO TARGET";
            return card.TryGetUtilityEffect(out _) ? "UTILITY" : "SELF";
        }

        public static Color GetDraftTypeColor(string type) => type switch
        {
            "SPELL" => new Color32(139, 214, 255, 255),
            "UTILITY" => new Color32(226, 182, 255, 255),
            "SELF" => new Color32(164, 232, 188, 255),
            _ => new Color32(190, 197, 207, 255)
        };

        public static Color GetRarityAccent(CardRarity rarity) => rarity switch
        {
            CardRarity.Epic => new Color(1f, 0.74f, 0.29f),
            CardRarity.Rare => new Color(0.76f, 0.43f, 1f),
            _ => new Color(0.42f, 0.69f, 1f)
        };

        private static string DescribeDraft(WorkshopEffect e) => e.Kind switch
        {
            WorkshopEffectKind.DeployableBubble or WorkshopEffectKind.DeployableWall =>
                $"{e.ShieldHealth:0.#} shield HP\n{e.DurationSeconds:0.#}s active",
            WorkshopEffectKind.Scatter =>
                $"+{e.ExtraPellets} pellets\nWider spread" + AmmoTradeoff(e.MagazineDelta),
            WorkshopEffectKind.GravityPull => "Blasts pull enemies in",
            WorkshopEffectKind.RapidFire =>
                StatChange(e.DamageMultiplier, "dmg") + AmmoTradeoff(e.MagazineDelta),
            WorkshopEffectKind.ReloadTime => StatChange(e.ReloadMultiplier, "reload time"),
            WorkshopEffectKind.BulletSpeed => StatChange(e.StatMultiplier, "bullet speed"),
            WorkshopEffectKind.BulletSize => StatChange(e.StatMultiplier, "bullet size"),
            WorkshopEffectKind.Ammo => $"{Signed(e.MagazineDelta)} bullets",
            WorkshopEffectKind.ShotsPerSecond => "",
            WorkshopEffectKind.BulletMass => "Arcing shots",
            WorkshopEffectKind.Explosive => e.ApplyOnce
                ? $"{e.BlastRadius:0.##} m blast radius minimum"
                : $"{Signed(e.BlastRadius)} m blast radius",
            WorkshopEffectKind.Damage => StatChange(e.StatMultiplier, "dmg"),
            WorkshopEffectKind.PelletsPerShot => $"+{e.ExtraPellets} pellets",
            WorkshopEffectKind.Spread => "Wider spread",
            WorkshopEffectKind.BlastRadiusScale => StatChange(e.StatMultiplier, "blast radius"),
            WorkshopEffectKind.LinearReloadTime => $"-{Percent(e.StatMultiplier)} reload time",
            WorkshopEffectKind.Ricochet => $"+{e.BounceCount} bounce",
            WorkshopEffectKind.GrowthOverDistance => "Shots grow with distance",
            WorkshopEffectKind.WallPenetration =>
                $"+{e.PenetrationCount} wall pierced\n{Percent(e.WallDamageRetention)} dmg retained",
            WorkshopEffectKind.SlowOnHit =>
                $"{Percent(e.EffectStrength)} slow on hit for {e.DurationSeconds:0.##} s",
            WorkshopEffectKind.DamageOverTime =>
                $"{e.EffectStrength:0.##} bleed dmg/s for {e.DurationSeconds:0.##} s",
            WorkshopEffectKind.LifeSteal => $"{Percent(e.EffectStrength)} life steal",
            WorkshopEffectKind.TrackPlayers => "Shots track players",
            WorkshopEffectKind.FollowAim => "Shots follow aim",
            WorkshopEffectKind.LastRoundDamage => $"+{Percent(e.EffectStrength)} last-shot dmg",
            WorkshopEffectKind.HealthCostReload => $"Instant reload\nCosts {Percent(e.EffectStrength)} max HP",
            WorkshopEffectKind.MaximumHealth => $"+{Percent(e.EffectStrength)} max HP",
            WorkshopEffectKind.ReflectCharges => $"+{e.EffectStrength:0.#} reflect charge",
            WorkshopEffectKind.SurviveLethalHit => $"+{e.EffectStrength:0.#} lethal-hit save / round",
            WorkshopEffectKind.ShieldMovementSpeed => $"+{Percent(e.EffectStrength)} speed while shielding",
            WorkshopEffectKind.HealOnReflect => $"Heal {Percent(e.EffectStrength)} of reflected dmg",
            WorkshopEffectKind.SwapOnReflect => "Swap with attacker on reflect",
            WorkshopEffectKind.ShieldDecoys => $"+{e.EffectStrength:0.#} decoy on shield",
            WorkshopEffectKind.ProjectileAbsorption =>
                $"Absorb shots within {e.BlastRadius:0.##} m\n+{e.DurationSeconds:0.##} s shield",
            WorkshopEffectKind.SlowOnReflect =>
                $"{Percent(e.EffectStrength)} slow on reflect for {e.DurationSeconds:0.##} s",
            WorkshopEffectKind.LargeSizeCapacity => SizeCapacity("Large", e),
            WorkshopEffectKind.SmallSizeCapacity => SizeCapacity("Small", e),
            WorkshopEffectKind.ShrinkShockwave =>
                $"Shrink blast\n{e.EffectStrength:0.##} dmg within {e.BlastRadius:0.##} m",
            WorkshopEffectKind.LandingStomp =>
                $"Large landing stomp\n{e.EffectStrength:0.##} dmg within {e.SecondaryRadius:0.##} m\n" +
                StatChange(e.StatMultiplier, "large speed"),
            WorkshopEffectKind.SmallSizeMobility => $"+{Percent(e.EffectStrength)} small move & reload speed",
            WorkshopEffectKind.SmallSizeDamageTradeoff =>
                $"+{Percent(e.EffectStrength)} dmg vs larger players\n" +
                StatChange(e.StatMultiplier, "dmg taken"),
            WorkshopEffectKind.ActiveCamo => $"Small form\n{e.DurationSeconds:0.##} s camo",
            WorkshopEffectKind.ForwardCharge => $"Large form\n{e.EffectStrength:0.##} impact dmg",
            WorkshopEffectKind.MegaJump => $"Large form · works in air\n{e.EffectStrength:0.##}× jump height",
            WorkshopEffectKind.SmallDash => $"Small form\n{e.EffectStrength:0.##}× speed for {e.DurationSeconds:0.##} s",
            WorkshopEffectKind.DamageFalloffOverDistance =>
                $"Damage falls off after {e.DamageFalloffStart:0.#} m\n{e.DamageFalloffMinimumPercent:0.#}% at {Mathf.Max(e.DamageFalloffStart + 0.01f, e.DamageFalloffEnd):0.##} m",
            WorkshopEffectKind.BulletLifetime when e.BaseProjectileLifetime > 0f =>
                $"Airburst after {e.BaseProjectileLifetime:0.##} s",
            WorkshopEffectKind.BulletLifetime => StatChange(e.StatMultiplier, "shot lifetime"),
            _ => ""
        };

        private static string AmmoTradeoff(int bullets) => bullets == 0 ? "" : $"\n{Signed(bullets)} bullets";

        private static string StatChange(float multiplier, string label) =>
            $"{Signed((multiplier - 1f) * 100f)}% {label}";

        private static string SizeCapacity(string size, WorkshopEffect e) =>
            $"{size} form\n+{Percent(e.EffectStrength)} HP\n{Percent(e.StatMultiplier)} dmg reduction";

        private static string Describe(WorkshopEffect e) => e.Kind switch
        {
            WorkshopEffectKind.Scatter => $"+{e.ExtraPellets} pellets · {e.SpreadDegrees:0.##}° spread · {Signed(e.MagazineDelta)} rounds",
            WorkshopEffectKind.GravityPull => $"Projectile pull strength {e.PullStrength:0.##}",
            WorkshopEffectKind.RapidFire => $"Shot interval ×{e.IntervalMultiplier:0.##} · damage ×{e.DamageMultiplier:0.##} · {Signed(e.MagazineDelta)} rounds",
            WorkshopEffectKind.ReloadTime => $"Reload time ×{e.ReloadMultiplier:0.##}",
            WorkshopEffectKind.BulletSpeed => Multiplier("Projectile speed", e),
            WorkshopEffectKind.BulletSize => Multiplier("Projectile size", e),
            WorkshopEffectKind.Ammo => $"Magazine {Signed(e.MagazineDelta)} rounds",
            WorkshopEffectKind.ShotsPerSecond => Multiplier("Fire rate", e),
            WorkshopEffectKind.BulletMass => $"+{e.DownwardAcceleration:0.##} m/s² projectile gravity",
            WorkshopEffectKind.Explosive => e.ApplyOnce ? $"Minimum blast radius {e.BlastRadius:0.##} m" : $"Blast radius {Signed(e.BlastRadius)} m",
            WorkshopEffectKind.Damage => Multiplier("Damage", e),
            WorkshopEffectKind.PelletsPerShot => $"+{e.ExtraPellets} pellets per shot",
            WorkshopEffectKind.Spread => $"{e.SpreadDegrees:0.##}° spread half-angle",
            WorkshopEffectKind.BlastRadiusScale => Multiplier("Blast radius", e),
            WorkshopEffectKind.LinearReloadTime => $"{Percent(e.StatMultiplier)} shorter reload · minimum ×{e.MinimumMultiplier:0.##}",
            WorkshopEffectKind.Ricochet => $"+{e.BounceCount} bounces · {Percent(e.BounceRetention)} speed retained",
            WorkshopEffectKind.GrowthOverDistance => $"Projectile growth +{Percent(e.GrowthPerMetre)} per metre",
            WorkshopEffectKind.WallPenetration => $"+{e.PenetrationCount} wall penetrations · {Percent(e.WallDamageRetention)} damage retained",
            WorkshopEffectKind.SlowOnHit => $"On hit: {Percent(e.EffectStrength)} slow for {e.DurationSeconds:0.##} s",
            WorkshopEffectKind.DamageOverTime => $"On hit: {e.EffectStrength:0.##} size change/s for {e.DurationSeconds:0.##} s",
            WorkshopEffectKind.LifeSteal => $"{Percent(e.EffectStrength)} life steal",
            WorkshopEffectKind.TrackPlayers => $"Tracks players · +{e.EffectStrength:0.##} turn speed",
            WorkshopEffectKind.FollowAim => $"Follows aim · +{e.EffectStrength:0.##} turn speed",
            WorkshopEffectKind.LastRoundDamage => $"Last round damage +{Percent(e.EffectStrength)}",
            WorkshopEffectKind.HealthCostReload => $"Instant reload · base cost {Percent(e.EffectStrength)} max health",
            WorkshopEffectKind.MaximumHealth => $"Max health +{Percent(e.EffectStrength)}",
            WorkshopEffectKind.ReflectCharges => $"+{e.EffectStrength:0.#} reflect charges",
            WorkshopEffectKind.SurviveLethalHit => $"{e.EffectStrength:0.#} lethal hit saves per round · {e.DurationSeconds:0.##} s protection",
            WorkshopEffectKind.ShieldMovementSpeed => $"Shield movement speed +{Percent(e.EffectStrength)}",
            WorkshopEffectKind.HealOnReflect => $"Heal {Percent(e.EffectStrength)} of reflected damage",
            WorkshopEffectKind.SwapOnReflect => $"Swap with attacker · {e.DurationSeconds:0.##} s base freeze",
            WorkshopEffectKind.ShieldDecoys => $"+{e.EffectStrength:0.#} decoys · {e.DurationSeconds:0.##} s lifetime",
            WorkshopEffectKind.ProjectileAbsorption => $"Absorb within {e.BlastRadius:0.##} m · +{e.DurationSeconds:0.##} s shield per absorb",
            WorkshopEffectKind.SlowOnReflect => $"On reflect: {Percent(e.EffectStrength)} slow for {e.DurationSeconds:0.##} s base",
            WorkshopEffectKind.LargeSizeCapacity => $"Large health +{Percent(e.EffectStrength)} · damage reduction +{Percent(e.StatMultiplier)}",
            WorkshopEffectKind.SmallSizeCapacity => $"Small health +{Percent(e.EffectStrength)} · damage reduction +{Percent(e.StatMultiplier)}",
            WorkshopEffectKind.ShrinkShockwave => $"Shrink blast: {e.BlastRadius:0.##} m · {e.EffectStrength:0.##} damage · {e.Force:0.##} force · {e.CooldownSeconds:0.##} s cooldown",
            WorkshopEffectKind.LandingStomp => $"Stomp: {e.EffectStrength:0.##} damage within {e.SecondaryRadius:0.##} m · large speed ×{e.StatMultiplier:0.##}",
            WorkshopEffectKind.SmallSizeMobility => $"Small movement and reload speed +{Percent(e.EffectStrength)}",
            WorkshopEffectKind.SmallSizeDamageTradeoff => $"Small damage vs. larger players +{Percent(e.EffectStrength)} · incoming ×{e.StatMultiplier:0.##}",
            WorkshopEffectKind.ActiveCamo => $"Active Camo · {e.DurationSeconds:0.##} s" + Cooldown(e),
            WorkshopEffectKind.ForwardCharge => $"Charge: {e.ForwardSpeed:0.##} m/s · {e.EffectStrength:0.##} impact damage · {e.DurationSeconds:0.##} s" + Cooldown(e),
            WorkshopEffectKind.MegaJump => $"Jump height ×{e.EffectStrength:0.##}" + Cooldown(e),
            WorkshopEffectKind.SmallDash => $"Dash speed ×{e.EffectStrength:0.##} for {e.DurationSeconds:0.##} s" + Cooldown(e),
            WorkshopEffectKind.BulletLifetime => (e.BaseProjectileLifetime > 0f ? $"Base lifetime {e.BaseProjectileLifetime:0.##} s · " : "") + Multiplier("Projectile lifetime", e),
            _ => string.Empty
        };

        private static string Multiplier(string label, WorkshopEffect e) => $"{label} ×{e.StatMultiplier:0.##}" +
            (e.ApplyOnce ? " once" : e.LinearStacking ? " (additive)" : "");
        private static string Percent(float value) => $"{value * 100f:0.##}%";
        private static string Signed(float value) => value.ToString("+0.##;-0.##;0");
        private static string Cooldown(WorkshopEffect e) => e.CooldownSeconds > 0f ? $" · {e.CooldownSeconds:0.##} s cooldown" : "";
    }
}
