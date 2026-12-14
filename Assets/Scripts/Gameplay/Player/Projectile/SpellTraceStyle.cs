using Unity.MP_FPS.Cards;
using UnityEngine;

namespace Unity.MP_FPS
{
    internal struct SpellTraceStyle
    {
        internal Color Caster;
        internal Color Primary;
        internal Color Secondary;
        internal Color Tertiary;
        internal int ColourCount;
        internal float Intensity;
        // Shader channels for homing, explosive, ricochet and gravity, followed by scatter, bleed and wire.
        internal Vector4 Shape;
        internal Vector3 Detail;

        internal static SpellTraceStyle Resolve(CardModifierCatalog catalog, int owner, in CardParticleStacks stacks)
        {
            var style = new SpellTraceStyle
            {
                Caster = owner > 0 ? WizardAppearance.ForPlayer(owner).TrimTint : Color.clear
            };
            if (catalog == null || stacks.Mask == 0)
                return style;

            (Color colour, int priority) first = default, second = default, third = default;
            int total = 0;
            for (int i = 0; i < catalog.Cards.Count && i < CardParticleEffects.CatalogCapacity; i++)
            {
                int count = stacks.CountAt(i);
                var card = catalog.Cards[i];
                if (count == 0 || card == null)
                    continue;

                total += count;
                style.AddShape(card, count);
                Color colour = GetCardColour(card);
                if ((first.priority > 0 && colour.Equals(first.colour)) ||
                    (second.priority > 0 && colour.Equals(second.colour)) ||
                    (third.priority > 0 && colour.Equals(third.colour)))
                    continue;

                var candidate = (colour, count * 4 + (int)card.Rarity);
                if (candidate.Item2 > first.priority)
                    (first, second, third) = (candidate, first, second);
                else if (candidate.Item2 > second.priority)
                    (second, third) = (candidate, second);
                else if (candidate.Item2 > third.priority)
                    third = candidate;
            }

            style.ColourCount = third.priority > 0 ? 3 : second.priority > 0 ? 2 : first.priority > 0 ? 1 : 0;
            style.Primary = first.colour;
            style.Secondary = second.colour;
            style.Tertiary = third.colour;
            style.Intensity = Mathf.Min(1f, 0.16f * total);
            return style;
        }

        private void AddShape(CardModifierDefinition card, int count)
        {
            float weight = Mathf.Min(1f, 0.58f + count * 0.14f);
            if (!card.IsWorkshopCard)
            {
                var legacy = card.Kind switch
                {
                    CardModifierKind.HomingProjectiles => WorkshopEffectKind.TrackPlayers,
                    CardModifierKind.ExplosionRadius or CardModifierKind.GrenadeLauncher => WorkshopEffectKind.Explosive,
                    CardModifierKind.Bounce => WorkshopEffectKind.Ricochet,
                    CardModifierKind.GravityWell => WorkshopEffectKind.GravityPull,
                    CardModifierKind.ScatterWeapon => WorkshopEffectKind.Scatter,
                    CardModifierKind.Bleed => WorkshopEffectKind.DamageOverTime,
                    CardModifierKind.WireGuided => WorkshopEffectKind.FollowAim,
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
                case WorkshopEffectKind.DamageOverTime: Detail.y = Mathf.Max(Detail.y, weight); break;
                case WorkshopEffectKind.FollowAim: Detail.z = Mathf.Max(Detail.z, weight); break;
            }
        }

        private static Color GetCardColour(CardModifierDefinition card)
        {
            Color colour = card.Kind switch
            {
                CardModifierKind.HomingProjectiles => new Color(0.45f, 1f, 0.08f),
                CardModifierKind.WireGuided => new Color(0.12f, 0.85f, 1f),
                CardModifierKind.ExplosionRadius or CardModifierKind.GrenadeLauncher => new Color(1f, 0.32f, 0.04f),
                CardModifierKind.Bounce => new Color(1f, 0.76f, 0.10f),
                CardModifierKind.ScatterWeapon => new Color(1f, 0.17f, 0.66f),
                CardModifierKind.GravityWell => new Color(0.64f, 0.17f, 1f),
                CardModifierKind.Bleed or CardModifierKind.BloodReload => new Color(1f, 0.08f, 0.21f),
                CardModifierKind.SlowTarget => new Color(0.18f, 0.72f, 0.98f),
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
                    WorkshopEffectKind.TrackPlayers => new Color(0.45f, 1f, 0.08f),
                    WorkshopEffectKind.FollowAim => new Color(0.12f, 0.85f, 1f),
                    WorkshopEffectKind.Explosive => new Color(1f, 0.32f, 0.04f),
                    WorkshopEffectKind.Ricochet => new Color(1f, 0.76f, 0.10f),
                    WorkshopEffectKind.Scatter or WorkshopEffectKind.ScatterProfile => new Color(1f, 0.17f, 0.66f),
                    WorkshopEffectKind.GravityPull => new Color(0.64f, 0.17f, 1f),
                    WorkshopEffectKind.DamageOverTime => new Color(1f, 0.08f, 0.21f),
                    _ => Color.clear
                };
                if (colour.a > 0f)
                    return colour;
            }

            return Color.HSVToRGB(Mathf.Repeat(card.CardId * 0.618034f, 1f), 0.82f, 1f);
        }
    }
}
