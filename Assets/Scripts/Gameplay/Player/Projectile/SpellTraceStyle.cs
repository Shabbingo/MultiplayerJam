using Unity.MP_FPS.Cards;
using UnityEngine;

namespace Unity.MP_FPS
{
    internal struct SpellTraceStyle
    {
        private static readonly Color s_WireColour = new(0.19f, 0.09f, 0.53f);
        internal Color Primary;
        internal bool HasAccent;
        internal float Intensity;
        internal int WakeCardId;
        // Shader channels for homing, explosive, ricochet and gravity, followed by scatter, bleed and wire.
        internal Vector4 Shape;
        internal Vector4 Detail;
        internal Vector2 Signature;
        internal CHATGPT_Trail_Accent_ ElementParticles;
        internal float Siphon;
        internal float Frost;
        internal bool FuseCue;
        internal bool AirburstFragments;

        internal static SpellTraceStyle Resolve(CardModifierCatalog catalog, in CardParticleStacks stacks,
            UnityEngine.VFX.VisualEffectAsset[] wakes)
        {
            var style = new SpellTraceStyle();
            if (catalog == null || stacks.Mask == 0)
                return style;

            int accentPriority = -1;
            int total = 0;
            int wakePriority = -1;
            for (int i = 0; i < catalog.Cards.Count && i < CardParticleEffects.CatalogCapacity; i++)
            {
                int count = stacks.CountAt(i);
                var card = catalog.Cards[i];
                if (count == 0 || card == null)
                    continue;

                if (card.CardId == 41 || (!card.IsWorkshopCard && card.Kind == CardModifierKind.GrenadeLauncher))
                    style.FuseCue = true;
                if (card.CardId == 41)
                    style.AirburstFragments = true;

                Color colour = GetCardColour(card);
                int priority = card.Kind switch
                {
                    CardModifierKind.OrbitalBarrage => 300 + count,
                    CardModifierKind.ScatterWeapon => 200 + count,
                    CardModifierKind.GrenadeLauncher => 100 + count,
                    _ => (colour.a > 0f ? 30 : 0) + count * 4 + (int)card.Rarity
                };
                if (card.CardId != 41 && priority > wakePriority && wakes != null &&
                    (uint)card.CardId < (uint)wakes.Length && wakes[card.CardId])
                {
                    style.WakeCardId = card.CardId;
                    wakePriority = priority;
                }

                if (colour.a <= 0f)
                    continue;

                total += count;
                style.AddShape(card, count);
                if (priority > accentPriority)
                {
                    style.Primary = colour;
                    style.HasAccent = true;
                    accentPriority = priority;
                }
            }

            style.Intensity = Mathf.Min(0.65f, 0.13f * total);
            return style;
        }

        private void AddShape(CardModifierDefinition card, int count)
        {
            float weight = Mathf.Min(1f, 0.58f + count * 0.14f);
            if (!card.IsWorkshopCard && card.Kind == CardModifierKind.ScorchedEarth)
                Signature.y = Mathf.Max(Signature.y, weight);

            if (!card.IsWorkshopCard)
            {
                switch (card.Kind)
                {
                    case CardModifierKind.GrenadeLauncher:
                        Detail.w = Mathf.Max(Detail.w, weight);
                        ElementParticles |= CHATGPT_Trail_Accent_.Smoke;
                        break;
                    case CardModifierKind.LifeSiphon: Siphon = Mathf.Max(Siphon, weight); break;
                    case CardModifierKind.SlowTarget: AddShapeEffect(WorkshopEffectKind.SlowOnHit, weight); break;
                }
                var legacy = card.Kind switch
                {
                    CardModifierKind.HomingProjectiles => WorkshopEffectKind.TrackPlayers,
                    CardModifierKind.ExplosionRadius or CardModifierKind.GrenadeLauncher => WorkshopEffectKind.Explosive,
                    CardModifierKind.Bounce => WorkshopEffectKind.Ricochet,
                    CardModifierKind.GravityWell => WorkshopEffectKind.GravityPull,
                    CardModifierKind.ScatterWeapon => WorkshopEffectKind.Scatter,
                    CardModifierKind.Bleed => WorkshopEffectKind.DamageOverTime,
                    CardModifierKind.WireGuided => WorkshopEffectKind.FollowAim,
                    CardModifierKind.ArmourPiercing => WorkshopEffectKind.WallPenetration,
                    _ => (WorkshopEffectKind)(-1)
                };
                AddShapeEffect(legacy, weight);
            }

            foreach (var effect in card.WorkshopEffects)
                if (effect.Enabled) AddShapeEffect(effect.Kind, weight);
        }

        private void AddShapeEffect(WorkshopEffectKind kind, float weight)
        {
            switch (kind)
            {
                case WorkshopEffectKind.TrackPlayers: Shape.x = Mathf.Max(Shape.x, weight); break;
                case WorkshopEffectKind.Explosive: Shape.y = Mathf.Max(Shape.y, weight); break;
                case WorkshopEffectKind.Ricochet: Shape.z = Mathf.Max(Shape.z, weight); break;
                case WorkshopEffectKind.GravityPull: Shape.w = Mathf.Max(Shape.w, weight); break;
                case WorkshopEffectKind.Scatter:
                case WorkshopEffectKind.ScatterProfile: Detail.x = Mathf.Max(Detail.x, weight); break;
                case WorkshopEffectKind.DamageOverTime:
                    Detail.y = Mathf.Max(Detail.y, weight);
                    ElementParticles |= CHATGPT_Trail_Accent_.Bleed;
                    break;
                case WorkshopEffectKind.FollowAim: Detail.z = Mathf.Max(Detail.z, weight); break;
                case WorkshopEffectKind.WallPenetration:
                    Signature.x = Mathf.Max(Signature.x, weight);
                    ElementParticles |= CHATGPT_Trail_Accent_.Heat;
                    break;
                case WorkshopEffectKind.SlowOnHit:
                    ElementParticles |= CHATGPT_Trail_Accent_.Ice;
                    Frost = Mathf.Max(Frost, weight);
                    break;
                case WorkshopEffectKind.LifeSteal: Siphon = Mathf.Max(Siphon, weight); break;
            }
        }

        internal static Color GetCardColour(CardModifierDefinition card)
        {
            Color colour = card.Kind switch
            {
                CardModifierKind.HomingProjectiles => new Color(0.73f, 0.28f, 1f),
                CardModifierKind.WireGuided => s_WireColour,
                CardModifierKind.ExplosionRadius or CardModifierKind.GrenadeLauncher => new Color(1f, 0.32f, 0.04f),
                CardModifierKind.Bounce => new Color(1f, 0.76f, 0.10f),
                CardModifierKind.ScatterWeapon => new Color(1f, 0.42f, 0.045f),
                CardModifierKind.GravityWell => new Color(0.64f, 0.17f, 1f),
                CardModifierKind.Bleed => new Color(1f, 0.014f, 0.065f),
                CardModifierKind.SlowTarget => new Color(0.18f, 0.72f, 0.98f),
                CardModifierKind.OrbitalBarrage => new Color(0.58f, 0.48f, 1f),
                CardModifierKind.ScorchedEarth => new Color(1f, 0.36f, 0.10f),
                CardModifierKind.ArmourPiercing => new Color(0.80f, 0.92f, 1f),
                CardModifierKind.BulletSize => new Color(0.30f, 0.55f, 1f),
                CardModifierKind.BulletGrowth => new Color(0.43f, 0.80f, 0.22f),
                CardModifierKind.BulletSpeed => new Color(0.10f, 1f, 0.76f),
                CardModifierKind.RapidFire => new Color(1f, 0.83f, 0.30f),
                CardModifierKind.LastWord => new Color(1f, 0.60f, 0.18f),
                CardModifierKind.LifeSiphon => new Color(0.10f, 0.85f, 0.50f),
                CardModifierKind.DamagePercent => new Color(1f, 0.30f, 0.38f),
                _ => Color.clear
            };
            if (!card.IsWorkshopCard && colour.a > 0f)
                return colour;

            foreach (var effect in card.WorkshopEffects)
            {
                if (!effect.Enabled)
                    continue;

                colour = effect.Kind switch
                {
                    WorkshopEffectKind.TrackPlayers => new Color(0.73f, 0.28f, 1f),
                    WorkshopEffectKind.FollowAim => s_WireColour,
                    WorkshopEffectKind.Explosive => new Color(1f, 0.32f, 0.04f),
                    WorkshopEffectKind.Ricochet => new Color(1f, 0.76f, 0.10f),
                    WorkshopEffectKind.Scatter or WorkshopEffectKind.ScatterProfile => new Color(1f, 0.42f, 0.045f),
                    WorkshopEffectKind.GravityPull => new Color(0.64f, 0.17f, 1f),
                    WorkshopEffectKind.DamageOverTime => new Color(1f, 0.014f, 0.065f),
                    WorkshopEffectKind.SlowOnHit => new Color(0.18f, 0.72f, 0.98f),
                    WorkshopEffectKind.LifeSteal => new Color(0.10f, 0.85f, 0.50f),
                    _ => Color.clear
                };
                if (colour.a > 0f)
                    return colour;
            }

            return Color.clear;
        }
    }
}
