using System.Collections.Generic;
using Unity.MP_FPS.Cards;

namespace Unity.MP_FPS.UI
{
    internal static class HeldCardStatText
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
