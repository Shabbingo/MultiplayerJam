using Gameplay.Leaderboard;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace Unity.MP_FPS
{
    public partial class ServerPlayerMovementSystem
    {
        private const float OrbitalTargetRange = 1000f;
        private const float OrbitalPlacementSeconds = 2f;
        private const float OrbitalSurfaceClearance = 0.08f;

        private sealed class OrbitalBarrageCast
        {
            public readonly List<OrbitalPortalViewRpc> Portals = new();
            public bool TriggerHeld;
            public bool Opening;
            public int RoundsRemaining;
            public int PortalLimit;
            public int NextPortal;
            public double NextActionTime;
        }

        private readonly Dictionary<Entity, OrbitalBarrageCast> m_OrbitalBarrages = new();
        private readonly List<Entity> m_StaleOrbitalBarrages = new();
        private int m_NextOrbitalPortalId;
        private int m_OrbitalRound = -1;

        private OrbitalBarrageCast GetOrbitalCast(Entity entity)
        {
            if (!m_OrbitalBarrages.TryGetValue(entity, out var cast))
            {
                cast = new OrbitalBarrageCast();
                m_OrbitalBarrages.Add(entity, cast);
            }

            return cast;
        }

        private void UpdateOrbitalLifecycle()
        {
            int round = LeaderboardManager.ServerInstance?.CurrentRound ?? 0;
            foreach (var pair in m_OrbitalBarrages)
            {
                if (round != m_OrbitalRound ||
                    !m_PlayerGhostLookup.HasComponent(pair.Key) ||
                    m_PlayerGhostLookup[pair.Key].CurrentHealth <= 0f ||
                    (LeaderboardManager.ServerInstance != null &&
                     LeaderboardManager.ServerInstance.Phase != Cards.RoundPhase.Combat))
                {
                    CloseOrbitalCast(pair.Value);
                    m_StaleOrbitalBarrages.Add(pair.Key);
                }
            }

            foreach (Entity entity in m_StaleOrbitalBarrages)
                m_OrbitalBarrages.Remove(entity);
            m_StaleOrbitalBarrages.Clear();
            m_OrbitalRound = round;
        }

        private void CloseOrbitalCast(OrbitalBarrageCast cast)
        {
            foreach (var portal in cast.Portals)
            {
                VisualEffectManager.ServerInstance?.PublishOrbitalPortal(new OrbitalPortalViewRpc
                {
                    Id = portal.Id,
                    Phase = OrbitalPortalPhase.Closed
                });
            }

            cast.Portals.Clear();
            cast.RoundsRemaining = 0;
            cast.Opening = false;
        }

        private void ReadOrbitalInput(OrbitalBarrageCast cast, in global::PlayerInput input,
            PlayerGhost player, ref PredictedPlayerGhost state, in Cards.PlayerModifierStacks modifiers)
        {
            bool pressed = input.Shoot && !cast.TriggerHeld;
            cast.TriggerHeld = input.Shoot;
            if (input.Reload && player.Controller.TryReloadBothWeapons(ref state, in modifiers))
                state.LastReloadTick = s_PlayerMovementTick;

            if (!pressed || cast.Opening || modifiers.OrbitalBarrage == 0 ||
                (LeaderboardManager.ServerInstance != null &&
                 LeaderboardManager.ServerInstance.Phase != Cards.RoundPhase.Combat))
                return;

            var weapons = WeaponManager.Instance;
            var card = weapons.CardModifierCatalog?.FindByKind(Cards.CardModifierKind.OrbitalBarrage);
            var profile = weapons.ResolveRuntimeProfile(WeaponManager.PrimaryWeaponId, in modifiers);
            if (card == null || profile.SourceProfile == null ||
                profile.SourceProfile.Type != WeaponType.Projectile)
                return;

            bool firstPortal = cast.Portals.Count == 0;
            float2 aim = input.LookYawPitchDegrees;
            aim.x += state.LookYawOffsetDegrees;
            Vector3 strike, portal;
            if (firstPortal)
            {
                if (!TryReserveOrbitalRounds(player, ref state, in modifiers, in profile,
                        aim, out int rounds, out strike, out portal, card))
                    return;
                cast.RoundsRemaining = rounds;
                cast.PortalLimit = Mathf.Min(rounds, modifiers.OrbitalBarrage);
                cast.NextPortal = 0;
                cast.NextActionTime = World.Time.ElapsedTime + OrbitalPlacementSeconds;
            }
            else if (!TryFindOrbitalPlacement(player.CameraTarget.position, aim,
                    card.PortalOpenSkyHeight, out strike, out portal))
            {
                return;
            }

            var view = new OrbitalPortalViewRpc
            {
                Id = ++m_NextOrbitalPortalId,
                Center = portal,
                Strike = strike,
                Radius = card.PortalProjectileAoeRadius,
                Size = card.PortalSize,
                Phase = OrbitalPortalPhase.Placed
            };
            cast.Portals.Add(view);
            VisualEffectManager.ServerInstance?.PublishOrbitalPortal(view);
            if (cast.Portals.Count >= cast.PortalLimit)
                BeginOrbitalOpening(cast, card.PortalOpeningTime);
        }

        private bool TryReserveOrbitalRounds(PlayerGhost player, ref PredictedPlayerGhost state,
            in Cards.PlayerModifierStacks modifiers, in Cards.RuntimeWeaponProfile profile,
            float2 aim, out int rounds, out Vector3 strike, out Vector3 portal,
            Cards.CardModifierDefinition card)
        {
            strike = portal = default;
            var weapons = WeaponManager.Instance;
            bool switched = weapons.TryBeginTemporaryWeapon(ref state, WeaponManager.PrimaryWeaponId,
                out var previous);
            rounds = state.CurrentAmmo;
            bool accepted = rounds > 0 && !state.ControllerState.IsReloadingState &&
                state.WeaponCooldown >= profile.FireInterval &&
                player.Controller.CanUseWeapon(in state, WeaponManager.PrimaryWeaponId) &&
                TryFindOrbitalPlacement(player.CameraTarget.position, aim,
                    card.PortalOpenSkyHeight, out strike, out portal);
            if (accepted)
            {
                state.CurrentAmmo = 0;
                state.OrbitalBarrageActive = true;
            }

            if (switched)
                weapons.EndTemporaryWeapon(ref state, in previous);
            if (rounds <= 0 && player.Controller.TryReloadBothWeapons(ref state, in modifiers))
                state.LastReloadTick = s_PlayerMovementTick;
            return accepted;
        }

        private static bool TryFindOrbitalPlacement(Vector3 eyePosition, float2 view,
            float openSkyHeight, out Vector3 strike, out Vector3 portal)
        {
            strike = portal = default;
            if (!math.all(math.isfinite(view)))
                return false;

            Vector3 direction = Quaternion.Euler(Mathf.Clamp(view.y, -85f, 85f), view.x, 0f)
                * Vector3.forward;
            if (!UnityEngine.Physics.Raycast(eyePosition, direction, out var hit,
                    OrbitalTargetRange, s_ShootableLayerMask, QueryTriggerInteraction.Ignore))
                return false;

            strike = hit.point + hit.normal * OrbitalSurfaceClearance;
            if (UnityEngine.Physics.Raycast(strike, Vector3.up, out var ceiling,
                    OrbitalTargetRange, s_ShootableLayerMask, QueryTriggerInteraction.Ignore))
            {
                portal = ceiling.point - Vector3.up * OrbitalSurfaceClearance;
                return portal.y > strike.y;
            }

            portal = strike + Vector3.up * openSkyHeight;
            return true;
        }

        private void BeginOrbitalOpening(OrbitalBarrageCast cast, float duration)
        {
            cast.Opening = true;
            cast.NextActionTime = World.Time.ElapsedTime + duration;
            foreach (var portal in cast.Portals)
            {
                var opening = portal;
                opening.Phase = OrbitalPortalPhase.Opening;
                opening.OpeningTime = duration;
                VisualEffectManager.ServerInstance?.PublishOrbitalPortal(opening);
            }
        }

        private void TickOrbitalCast(Entity entity, int owner, PlayerGhost player,
            ref PredictedPlayerGhost state, in Cards.PlayerModifierStacks modifiers,
            OrbitalBarrageCast cast, uint serverTick, ref NativeList<ProjectileSpawnData> projectiles)
        {
            state.ShrinkCastHeld = false;
            if (cast.Portals.Count == 0)
            {
                state.OrbitalBarrageActive = false;
                return;
            }

            if (World.Time.ElapsedTime < cast.NextActionTime)
                return;

            var weapons = WeaponManager.Instance;
            if (!cast.Opening)
            {
                var card = weapons.CardModifierCatalog.FindByKind(Cards.CardModifierKind.OrbitalBarrage);
                BeginOrbitalOpening(cast, card.PortalOpeningTime);
                if (card.PortalOpeningTime > 0f)
                    return;
            }

            var profile = weapons.ResolveRuntimeProfile(WeaponManager.PrimaryWeaponId, in modifiers);
            bool finalRound = cast.RoundsRemaining == 1;
            bool emitted = EmitOrbitalRound(entity, owner, player, in state, in modifiers, in profile,
                    cast.Portals[cast.NextPortal], serverTick, finalRound, ref projectiles);
            if (emitted)
            {
                cast.RoundsRemaining--;
                cast.NextPortal = (cast.NextPortal + 1) % cast.Portals.Count;
                cast.NextActionTime = World.Time.ElapsedTime + profile.FireInterval;
                if (state.EquippedWeaponID == WeaponManager.PrimaryWeaponId)
                    state.WeaponCooldown = 0f;
                player.Controller.StartCrossWeaponCooldown(ref state, WeaponManager.PrimaryWeaponId);
            }
            else
            {
                // Give back rounds that the projectile pipeline could not emit.
                if (state.EquippedWeaponID == WeaponManager.PrimaryWeaponId)
                    state.CurrentAmmo = cast.RoundsRemaining;
                state.ControllerState.PrimaryWeaponAmmo = cast.RoundsRemaining;
                cast.RoundsRemaining = 0;
            }

            if (cast.RoundsRemaining != 0)
                return;

            CloseOrbitalCast(cast);
            state.OrbitalBarrageActive = false;
            if (emitted && player.Controller.TryReloadBothWeapons(ref state, in modifiers))
                state.LastReloadTick = serverTick;
        }

        private bool EmitOrbitalRound(Entity entity, int owner, PlayerGhost player,
            in PredictedPlayerGhost state, in Cards.PlayerModifierStacks modifiers,
            in Cards.RuntimeWeaponProfile profile, in OrbitalPortalViewRpc portal, uint shotTick,
            bool finalRound, ref NativeList<ProjectileSpawnData> projectiles)
        {
            var weapon = profile.SourceProfile;
            if (weapon == null || weapon.Type != WeaponType.Projectile)
                return false;

            Entity prefabEntity = GhostSpawner.FindGhostPrefabEntity(weapon.ProjectileGhostPrefab.GhostGuid);
            if (prefabEntity == Entity.Null)
                return false;

            var shotOutput = profile.CreateSizeScaledOutput(
                player.Controller.GetSizeOutputMultiplier(in state),
                player.Controller.GetExplosionOutputMultiplier(in state),
                player.Controller.GetWeaponDamageMultiplier(in state));
            float damage = shotOutput.SignedSizeDelta *
                (GameSettings.Instance?.HostRules.DamageMultiplier ?? 1f) *
                (finalRound ? profile.LastWordDamageMultiplier : 1f);

            var random = Unity.Mathematics.Random.CreateFromIndex(
                math.hash(new uint2(shotTick, (uint)owner)) & 0x7fffffffu);
            float2 offset = random.NextFloat2Direction() * (portal.Radius * math.sqrt(random.NextFloat()));
            float launchClearance = Projectile.GetCollisionRadius(shotOutput.ProjectileScale) +
                OrbitalSurfaceClearance;
            Vector3 shotOrigin = (Vector3)portal.Center + new Vector3(offset.x, -launchClearance, offset.y);
            Vector3 target = (Vector3)portal.Strike + new Vector3(offset.x, 0f, offset.y);

            int pellets = Mathf.Max(1, profile.PelletCount);
            uint weaponId = WeaponManager.Instance.GetWeaponId(weapon, WeaponManager.PrimaryWeaponId);
            var particles = Cards.CardParticleEffects.ResolveStacks(
                WeaponManager.Instance.CardModifierCatalog, in modifiers, Cards.ModifierTarget.LeftHand, finalRound);
            if (!m_ProjectileEmissionByPlayer.TryGetValue(owner, out var emission))
            {
                emission = new Cards.ProjectileEmissionBudget();
                m_ProjectileEmissionByPlayer.Add(owner, emission);
            }

            particles.EmissionPercent = emission.RecordShot(shotTick, UnityEngine.Time.unscaledTimeAsDouble, pellets);
            if (Cards.CardParticleEffects.HasLayers(particles.Mask, Cards.CardParticleTrigger.Launch))
                VisualEffectManager.ServerInstance?.Server_RequestCardParticles(particles,
                    Cards.CardParticleTrigger.Launch, shotOrigin, Vector3.down);

            for (int pelletIndex = 0; pelletIndex < pellets; pelletIndex++)
            {
                Vector3 direction = ProjectileShotBuilder.ResolvePelletDirection(in profile,
                    Vector3.down, shotTick, owner, pelletIndex);
                var spec = ProjectileShotBuilder.Build(direction, profile.ProjectileSpeed,
                    profile.ProjectileDownwardAcceleration, shotTick, owner, weaponId, pelletIndex);
                var shot = CreateProjectileSpawn(prefabEntity, shotOrigin,
                    Quaternion.LookRotation(spec.Direction, Vector3.forward), owner, shotTick,
                    weaponId, pelletIndex, target, damage, in profile, in shotOutput, particles, in spec);
                projectiles.Add(shot);
                CastMirrorProjectiles(entity, in shot, Vector3.down, direction, weapon, shotTick, ref projectiles);
            }

            return true;
        }

        private static ProjectileSpawnData CreateProjectileSpawn(Entity prefabEntity,
            float3 shotOriginPosition, Quaternion spawnRotation, int shooterNetworkId,
            uint shotTick, uint sourceWeaponId, int pelletIndex, float3 targetPoint,
            float shotSignedSizeDelta, in Cards.RuntimeWeaponProfile runtimeProfile,
            in Cards.SizeScaledWeaponOutput shotOutput, Cards.CardParticleStacks cardParticleStacks,
            in ProjectileShotSpec shotSpec)
        {
            return new ProjectileSpawnData
            {
                Prefab = prefabEntity,
                Position = shotOriginPosition,
                Rotation = spawnRotation,
                OwnerNetworkId = shooterNetworkId,
                SpawnTick = shotTick,
                WeaponId = sourceWeaponId,
                PelletIndex = pelletIndex,
                TargetPosition = targetPoint,
                SignedSizeDelta = shotSignedSizeDelta,
                IsHoming = runtimeProfile.IsHoming ? (byte)1 : (byte)0,
                HasHomingTarget = runtimeProfile.IsHoming &&
                    (runtimeProfile.TracksAim || !runtimeProfile.TracksPlayers) ? (byte)1 : (byte)0,
                TracksPlayers = runtimeProfile.TracksPlayers ? (byte)1 : (byte)0,
                TracksAim = runtimeProfile.TracksAim ? (byte)1 : (byte)0,
                HomingTurnSpeed = runtimeProfile.HomingTurnSpeed,
                HasExplosion = runtimeProfile.HasExplosion ? (byte)1 : (byte)0,
                ExplosionRadius = shotOutput.ExplosionRadius,
                AppliesSlow = runtimeProfile.AppliesSlow ? (byte)1 : (byte)0,
                SlowPercent = runtimeProfile.SlowPercent,
                SlowDuration = runtimeProfile.SlowDuration,
                ProjectileSpeed = runtimeProfile.ProjectileSpeed,
                ProjectileLifetime = runtimeProfile.ProjectileLifetime,
                CardParticleStacks = cardParticleStacks,
                MaxBounces = runtimeProfile.MaxBounces,
                ProjectileScale = shotOutput.ProjectileScale,
                GrowsOverDistance = runtimeProfile.GrowsOverDistance ? (byte)1 : (byte)0,
                BleedDamagePerSecond = shotOutput.BleedDamagePerSecond,
                BleedDuration = runtimeProfile.BleedDuration,
                LifeStealPercent = runtimeProfile.LifeStealPercent,
                GrowthPerMetre = runtimeProfile.GrowthPerMetre,
                DamageFalloff = runtimeProfile.DamageFalloff,
                BounceVelocityRetention = runtimeProfile.BounceVelocityRetention,
                WallPenetrations = runtimeProfile.WallPenetrations,
                WallDamageRetention = runtimeProfile.WallDamageRetention,
                GravityWellPullStrength = shotOutput.GravityWellPullStrength,
                UsesTrajectory = Projectile.SupportsTrajectory(
                    runtimeProfile.IsHoming,
                    runtimeProfile.WallPenetrations,
                    shotOutput.GravityWellPullStrength)
                    ? (byte)1
                    : (byte)0,
                TrajectoryOrigin = shotOriginPosition,
                TrajectoryInitialVelocity = shotSpec.InitialVelocity,
                TrajectoryAcceleration = shotSpec.Acceleration,
                TrajectoryStartTick = shotTick,
                TrajectoryAgeOffset = 0f,
                TrajectoryDistanceOffset = 0f
            };
        }
    }
}
