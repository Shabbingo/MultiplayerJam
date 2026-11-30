using UnityEngine;

namespace Unity.MP_FPS.Cards
{
    public static class CardParticleEffects
    {
        public const int CatalogCapacity = 64;

        public static ulong ResolveMask(CardModifierCatalog catalog,
            in PlayerModifierStacks stacks, ModifierTarget hand)
        {
            ulong mask = 0;
            if (catalog == null) return mask;
            for (int i = 0; i < catalog.Cards.Count && i < CatalogCapacity; i++)
            {
                var card = catalog.Cards[i];
                if (card != null && card.ParticleLayers.Count > 0 &&
                    (stacks.GetCardStacks(card, hand) > 0 || stacks.GetCardStacks(card, ModifierTarget.Self) > 0))
                    mask |= 1UL << i;
            }
            return mask;
        }

        public static void Play(ulong mask, CardParticleTrigger trigger,
            Vector3 position, Quaternion rotation, Transform parent = null)
        {
            var catalog = WeaponManager.Instance?.CardModifierCatalog;
            if (mask == 0 || catalog == null) return;
            for (int i = 0; i < catalog.Cards.Count && i < CatalogCapacity; i++)
            {
                if ((mask & (1UL << i)) == 0) continue;
                var card = catalog.Cards[i];
                if (card == null) continue;
                foreach (var layer in card.ParticleLayers)
                {
                    if (layer.Trigger != trigger || layer.Prefab == null) continue;
                    var particles = Object.Instantiate(layer.Prefab, position + rotation * layer.Offset, rotation, parent);
                    particles.transform.localScale *= Mathf.Max(0.01f, layer.Scale);
                    particles.Play(true);
                    if (parent == null)
                        Object.Destroy(particles.gameObject, Mathf.Max(0.1f, layer.CleanupSeconds));
                }
            }
        }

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
