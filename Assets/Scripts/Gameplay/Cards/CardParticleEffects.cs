using UnityEngine;

namespace Unity.MP_FPS.Cards
{
    public struct CardParticleStacks
    {
        public ulong Low;
        public ulong High;
        public byte EmissionPercent;
        public ulong Mask => Low | High;
        public float EmissionMultiplier => EmissionPercent == 0 ? 1f : EmissionPercent * 0.01f;

        public int CountAt(int index) => (int)((Low >> index) & 1UL) +
            2 * (int)((High >> index) & 1UL);
    }

    public static class CardParticleEffects
    {
        public const int CatalogCapacity = 64;
        private const float EmissionBonusPerStack = 0.1f;

        public static CardParticleStacks ResolveStacks(CardModifierCatalog catalog,
            in PlayerModifierStacks stacks, ModifierTarget hand, bool finalRound = true)
        {
            var result = new CardParticleStacks();
            if (catalog == null) return result;
            for (int i = 0; i < catalog.Cards.Count && i < CatalogCapacity; i++)
            {
                var card = catalog.Cards[i];
                // Keep cards without particle prefabs in the shot snapshot for the ribbon colour.
                if (card == null || (!finalRound && !card.IsWorkshopCard && card.Kind == CardModifierKind.LastWord))
                    continue;
                int count = Mathf.Min(3, stacks.GetCardStacks(card, hand) + stacks.GetCardStacks(card, ModifierTarget.Self));
                if ((count & 1) != 0) result.Low |= 1UL << i;
                if ((count & 2) != 0) result.High |= 1UL << i;
            }
            return result;
        }

        public static void Play(CardParticleStacks stacks, CardParticleTrigger trigger,
            Vector3 position, Quaternion rotation, Transform parent = null, float areaRadius = 0f)
        {
            var catalog = WeaponManager.Instance?.CardModifierCatalog;
            if (stacks.Mask == 0 || catalog == null) return;
            for (int i = 0; i < catalog.Cards.Count && i < CatalogCapacity; i++)
            {
                int count = stacks.CountAt(i);
                if (count == 0) continue;
                var card = catalog.Cards[i];
                if (card == null) continue;
                foreach (var layer in card.ParticleLayers)
                {
                    if (layer.Trigger != trigger || layer.Prefab == null) continue;
                    var particles = Object.Instantiate(layer.Prefab, position + rotation * layer.Offset, rotation, parent);
                    float scale = Mathf.Max(0.01f, layer.Scale);
                    if (layer.MatchAreaRadius)
                    {
                        if (areaRadius > 0f)
                            scale *= areaRadius / Mathf.Max(0.01f, layer.AuthoredRadius);
                    }
                    else
                        scale *= count switch
                        {
                            1 => 3f,
                            2 => 4.5f,
                            _ => 6f
                        };
                    particles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                    particles.transform.localScale *= scale;
                    foreach (var system in particles.GetComponentsInChildren<ParticleSystem>(true))
                    {
                        var main = system.main;
                        main.cullingMode = ParticleSystemCullingMode.AlwaysSimulate;
                    }
                    float emissionMultiplier = stacks.EmissionMultiplier * (1f + EmissionBonusPerStack * (count - 1));
                    if (!Mathf.Approximately(emissionMultiplier, 1f))
                        ScaleEmission(particles.transform, emissionMultiplier);
                    particles.Play(true);
                    if (trigger == CardParticleTrigger.ProjectileTrail && emissionMultiplier < 1f &&
                        particles.emission.enabled && particles.emission.burstCount == 0 &&
                        particles.emission.rateOverTimeMultiplier > 0f)
                        particles.Emit(1);
                    if (parent == null)
                        Object.Destroy(particles.gameObject, Mathf.Max(0.1f, layer.CleanupSeconds));
                }
            }
        }

        internal static void ScaleEmission(Transform root, float multiplier, bool scaleBursts = true)
        {
            foreach (var system in root.GetComponentsInChildren<ParticleSystem>(true))
            {
                var emission = system.emission;
                if (!emission.enabled) continue;
                emission.rateOverTimeMultiplier *= multiplier;
                emission.rateOverDistanceMultiplier *= multiplier;
                for (int i = 0; scaleBursts && i < emission.burstCount; i++)
                {
                    var burst = emission.GetBurst(i);
                    var count = burst.count;
                    if (count.mode == ParticleSystemCurveMode.Constant)
                        count.constant = ScaleBurstCount(count.constant, multiplier);
                    else if (count.mode == ParticleSystemCurveMode.TwoConstants)
                    {
                        count.constantMin = ScaleBurstCount(count.constantMin, multiplier);
                        count.constantMax = ScaleBurstCount(count.constantMax, multiplier);
                    }
                    else
                        count.curveMultiplier *= multiplier;
                    burst.count = count;
                    emission.SetBurst(i, burst);
                }
            }
        }

        private static float ScaleBurstCount(float count, float multiplier) => count > 0f
            ? Mathf.Max(1f, Mathf.Round(count * multiplier)) : 0f;

        public static bool HasLayers(ulong mask, CardParticleTrigger trigger)
        {
            var catalog = WeaponManager.Instance?.CardModifierCatalog;
            if (mask == 0 || catalog == null) return false;
            for (int i = 0; i < catalog.Cards.Count && i < CatalogCapacity; i++)
            {
                if ((mask & (1UL << i)) == 0 || catalog.Cards[i] == null) continue;
                foreach (var layer in catalog.Cards[i].ParticleLayers)
                    if (layer.Trigger == trigger && layer.Prefab != null) return true;
            }
            return false;
        }
    }
}
