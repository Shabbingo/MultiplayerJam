using Gameplay.Leaderboard;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

namespace Unity.MP_FPS
{
    public partial class ServerPlayerMovementSystem
    {
        private struct ScorchedZone
        {
            public int Id;
            public int Owner;
            public int Round;
            public Vector3 Center;
            public double Expires;
            public float Duration;
            public float Radius;
            public float Damage;
        }

        private readonly List<ScorchedZone> m_ScorchedZones = new();
        private readonly HashSet<(int Owner, int Target)> m_ScorchedHits = new();
        private double m_NextScorchedTick;

        internal void TryPlaceScorchedEarth(int owner, Vector3 point, bool frost)
        {
            var match = LeaderboardManager.ServerInstance;
            if ((match != null && match.Phase != Cards.RoundPhase.Combat) ||
                !m_PlayerEntitiesByNetworkId.TryGetValue(owner, out var player) ||
                !EntityManager.Exists(player) ||
                !EntityManager.HasComponent<Cards.PlayerModifierStacks>(player))
                return;

            int stacks = EntityManager.GetComponentData<Cards.PlayerModifierStacks>(player).ScorchedEarth;
            if (stacks == 0)
                return;

            var card = WeaponManager.Instance?.CardModifierCatalog?.FindByKind(Cards.CardModifierKind.ScorchedEarth);
            if (card == null || card.EffectDurationSeconds <= 0f || card.EffectRadiusMetres <= 0f)
                return;

            var zone = new ScorchedZone
            {
                Id = ++m_NextOrbitalPortalId,
                Owner = owner,
                Round = match?.CurrentRound ?? 0,
                Center = point,
                Expires = World.Time.ElapsedTime + card.EffectDurationSeconds,
                Duration = card.EffectDurationSeconds,
                Radius = card.EffectRadiusMetres,
                Damage = card.AreaDamagePerStack * stacks
            };
            m_ScorchedZones.Add(zone);
            VisualEffectManager.ServerInstance?.PublishOrbitalPortal(new OrbitalPortalViewRpc
            {
                Id = zone.Id,
                Strike = point + Vector3.up * 0.06f,
                Radius = zone.Radius,
                OpeningTime = zone.Duration,
                Phase = OrbitalPortalPhase.ScorchedEarth,
                Frost = frost
            });
        }

        private void TickScorchedEarth(uint serverTick)
        {
            if (m_ScorchedZones.Count == 0)
                return;

            double now = World.Time.ElapsedTime;
            bool dealDamage = now >= m_NextScorchedTick;
            if (dealDamage)
            {
                var card = WeaponManager.Instance?.CardModifierCatalog?.FindByKind(Cards.CardModifierKind.ScorchedEarth);
                m_NextScorchedTick = now + (card?.ScorchedEarthTickInterval ?? 0.25f);
                m_ScorchedHits.Clear();
            }

            var match = LeaderboardManager.ServerInstance;
            for (int index = m_ScorchedZones.Count - 1; index >= 0; index--)
            {
                var zone = m_ScorchedZones[index];
                if (now >= zone.Expires || (match != null &&
                    (match.Phase != Cards.RoundPhase.Combat || match.CurrentRound != zone.Round)))
                {
                    VisualEffectManager.ServerInstance?.PublishOrbitalPortal(new OrbitalPortalViewRpc
                    {
                        Id = zone.Id,
                        Phase = OrbitalPortalPhase.Closed
                    });
                    m_ScorchedZones.RemoveAt(index);
                    continue;
                }

                if (!dealDamage || zone.Damage <= 0f)
                    continue;
                float radius = zone.Radius * (float)((zone.Expires - now) / zone.Duration);
                foreach (var target in m_PlayerEntitiesByNetworkId)
                {
                    if (target.Key == zone.Owner || !m_PlayerGhostLookup.HasComponent(target.Value))
                        continue;

                    var player = m_PlayerGhostLookup[target.Value];
                    float3 offset = player.ControllerState.CurrentPosition - (float3)zone.Center;
                    if (player.CurrentHealth > 0f && offset.y >= -0.35f && offset.y <= 1.25f &&
                        math.lengthsq(offset.xz) <= radius * radius &&
                        m_ScorchedHits.Add((zone.Owner, target.Key)))
                    {
                        ApplyIncomingWeaponDamage(target.Value, zone.Owner,
                            -zone.Damage * (GameSettings.Instance?.HostRules.DamageMultiplier ?? 1f),
                            PlayerResizeEffect.None, 0f, 0f, 0f, 0f, 0f, 0f, serverTick,
                            m_PlayerGhostLookup, ghostOwnerLookup);
                    }
                }
            }
        }
    }
}
