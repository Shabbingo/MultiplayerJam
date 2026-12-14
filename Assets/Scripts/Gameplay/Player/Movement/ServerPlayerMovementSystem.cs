using Gameplay.Leaderboard;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.NetCode;
using Unity.Transforms;
using UnityEngine;

namespace Unity.MP_FPS
{
    public class PlayerControllerLink : IComponentData
    {
        public FirstPersonController Controller;
    }

    struct ProjectileSpawnData
    {
        public Entity Prefab;
        public float3 Position;
        public quaternion Rotation;
        public int OwnerNetworkId;
        public uint SpawnTick;
        public uint WeaponId;
        public int PelletIndex;
        public float3 TargetPosition;
        public float SignedSizeDelta;
        public byte IsHoming;
        public byte HasHomingTarget;
        public byte TracksPlayers;
        public byte TracksAim;
        public float HomingTurnSpeed;
        public byte HasExplosion;
        public float ExplosionRadius;
        public byte AppliesSlow;
        public float SlowPercent;
        public float SlowDuration;
        public float ProjectileSpeed;
        public float ProjectileLifetime;
        public Cards.CardParticleStacks CardParticleStacks;
        public int MaxBounces;
        public float ProjectileScale;
        public byte GrowsOverDistance;
        public float BleedDamagePerSecond;
        public float BleedDuration;
        public float LifeStealPercent;
        public float GrowthPerMetre;
        public float3 DamageFalloff;
        public float BounceVelocityRetention;
        public int WallPenetrations;
        public float WallDamageRetention;
        public float GravityWellPullStrength;
        public byte UsesTrajectory;
        public float3 TrajectoryOrigin;
        public float3 TrajectoryInitialVelocity;
        public float3 TrajectoryAcceleration;
        public uint TrajectoryStartTick;
        public float TrajectoryAgeOffset;
        public float TrajectoryDistanceOffset;
    }

    struct VfxSpawnData
    {
        public Entity Prefab;
        public float3 Position;
        public quaternion Rotation;
    }

    struct ShotCollision
    {
        public Entity PlayerEntity;
        public Collider Collider;
        public Vector3 Point;
        public Vector3 Normal;
        public int WallsPenetrated;
        public bool HitShelter;
    }

    [WorldSystemFilter(WorldSystemFilterFlags.ServerSimulation)]
    [UpdateInGroup(typeof(PredictedSimulationSystemGroup))]
    public partial class ServerPlayerMovementSystem : SingletonSystem<ServerPlayerMovementSystem>
    {
        private const int k_NumHistoryTicks = 20;
        private const float k_MaxClientLaunchPositionError = 1.5f;
        private const float k_MinClientLaunchDirectionDot = 0.70710678f;
        private const float k_MaxClientProjectileSpeed = 250f;
        private const float k_MaxClientProjectileDownwardAcceleration = 200f;
        private static readonly int s_ShootableLayerMask = LayerMask.GetMask(
            "Ground", "Default");
        private NativeList<ClientCommandInput> m_ProcessedClientInputCommands;
        private ComponentLookup<PredictedClientInput> m_PredictedClientInputComponentLookup;
        private ComponentLookup<PredictedPlayerGhost> m_PlayerGhostLookup;
        private readonly RaycastHit[] m_HitscanCastResults = new RaycastHit[32];
        private readonly Dictionary<Entity, LagCompensatedHitboxHistory> m_LagCompensatedHitboxes = new();
        private readonly Dictionary<int, GuidedAimRay> m_GuidedAimRays = new();
        private readonly Dictionary<Entity, float> m_ForcedFullSizeTimers = new();
        private readonly List<Entity> m_ForcedFullSizeEntitiesScratch = new();
        private readonly Dictionary<int, HitscanBloomState> m_HitscanBloomByPlayer = new();
        private readonly List<int> m_HitscanBloomPlayersScratch = new();
        private const int MaxMirrorImages = 8;
        private readonly List<MirrorImage> m_MirrorImages = new();

        private struct MirrorImage
        {
            public Entity Owner;
            public int NetworkId;
            public int Slot;
            public Vector3 Centre;
            public Vector3 OwnerPosition;
            public Vector3 LastPublishedCentre;
            public float Height;
            public float Radius;
            public float ExpiresAt;
            public float NextPublish;
        }

        internal readonly DeployableShields Shelters = new();
        private static void PublishShelter(DeployableShieldStateRpc state) =>
            VisualEffectManager.ServerInstance?.PublishShield(state);

        internal void DamageShelter(in DeployableShields.Contact hit, float damage, bool penetrated) =>
            Shelters.Damage(in hit, Mathf.Abs(damage), penetrated, PublishShelter);

        internal void ClearShelters() => Shelters.Clear(PublishShelter);
        internal void RemoveShelter(int owner) => Shelters.RemoveOwner(owner, PublishShelter);

        private readonly Dictionary<int, float> m_ReflectActiveTimers = new();
        private readonly Dictionary<int, float> m_ReflectSizeMultipliers = new();
        private readonly List<int> m_ReflectPlayersScratch = new();
        private readonly Dictionary<int, int> m_SecondChanceUsesConsumed = new();
        private readonly Dictionary<int, Cards.ProjectileEmissionBudget> m_ProjectileEmissionByPlayer = new();
        private readonly Dictionary<int, float> m_SecondChanceInvulnerabilityTimers = new();
        private readonly Dictionary<int, float> m_ConservationCooldownTimers = new();
        private readonly HashSet<Entity> m_HeavyFootedTriggeredThisAirborne = new();
        private readonly Dictionary<int, uint> m_ChargeActivationTicks = new();
        private readonly Dictionary<int, HashSet<int>> m_ChargeHitTargets = new();
        private int m_SecondChanceRound = -1;
        private readonly Dictionary<int, Entity> m_PlayerEntitiesByNetworkId = new();
        private readonly HashSet<Entity> m_RuntimeAreaHitEntities = new();
        private readonly List<BleedEffect> m_BleedEffects = new();

        private struct BleedEffect
        {
            public Entity Target;
            public int SourceNetworkId;
            public float DamagePerSecond;
            public float Remaining;
        }

        private struct HitscanBloomState
        {
            public float AdditionalSpreadDegrees;
            public float RecoveryDegreesPerSecond;
        }

        private struct GuidedAimRay
        {
            public Vector3 Origin;
            public Vector3 Direction;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Init()
        {
            s_PlayerMovementActive = false;
            s_PlayerMovementTick = 0;
        }

        // logging and diagnostics
        private static bool s_PlayerMovementActive = false;
        private static uint s_PlayerMovementTick;
        public static bool PlayerMovementActive => s_PlayerMovementActive;
        public static uint PlayerMovementTick => s_PlayerMovementTick;

        private ComponentLookup<GhostOwner> ghostOwnerLookup;

        public PlayerMovementHistory MovementHistory { get; private set; } =
            new PlayerMovementHistory(k_NumHistoryTicks);

        private struct LagCompensatedHitbox
        {
            public uint Tick;
            public Vector3 Point0;
            public Vector3 Point1;
            public float Radius;
        }

        private sealed class LagCompensatedHitboxHistory
        {
            private readonly LagCompensatedHitbox[] m_Buffer =
                new LagCompensatedHitbox[k_NumHistoryTicks];
            private int m_WriteIndex;
            private int m_Count;

            public void Add(in LagCompensatedHitbox hitbox)
            {
                for (int i = 0; i < m_Count; i++)
                {
                    if (m_Buffer[i].Tick == hitbox.Tick)
                    {
                        m_Buffer[i] = hitbox;
                        return;
                    }
                }

                m_Buffer[m_WriteIndex] = hitbox;
                m_WriteIndex = (m_WriteIndex + 1) % m_Buffer.Length;
                m_Count = Mathf.Min(m_Count + 1, m_Buffer.Length);
            }

            public bool TryGetAtOrBefore(uint tick, out LagCompensatedHitbox hitbox)
            {
                hitbox = default;
                bool foundAtOrBefore = false;
                bool foundAny = false;
                uint newestTickAtOrBefore = 0;
                uint oldestTick = uint.MaxValue;
                LagCompensatedHitbox oldest = default;

                for (int i = 0; i < m_Count; i++)
                {
                    var candidate = m_Buffer[i];
                    if (!foundAny || candidate.Tick < oldestTick)
                    {
                        foundAny = true;
                        oldestTick = candidate.Tick;
                        oldest = candidate;
                    }

                    if (candidate.Tick <= tick &&
                        (!foundAtOrBefore || candidate.Tick > newestTickAtOrBefore))
                    {
                        foundAtOrBefore = true;
                        newestTickAtOrBefore = candidate.Tick;
                        hitbox = candidate;
                    }
                }

                if (!foundAtOrBefore && foundAny)
                {
                    hitbox = oldest;
                }

                return foundAtOrBefore || foundAny;
            }
        }

        protected override void OnCreate()
        {
            base.OnCreate();

            RequireForUpdate<NetworkStreamInGame>();
            RequireForUpdate<NetworkTime>();

            m_PredictedClientInputComponentLookup = GetComponentLookup<PredictedClientInput>(true);
            m_PlayerGhostLookup = GetComponentLookup<PredictedPlayerGhost>();

            const int maxLocalPlayers = 4; //PlayerGhostManager.k_MaxLocalPlayers
            m_ProcessedClientInputCommands =
                new NativeList<ClientCommandInput>(maxLocalPlayers * 32, Allocator.Persistent);

            ghostOwnerLookup = GetComponentLookup<GhostOwner>(true);
        }

        protected override void OnDestroy()
        {
            m_ProcessedClientInputCommands.Dispose();
            ResetMatchCombatState();

            var query = GetEntityQuery(typeof(PlayerControllerLink));
            foreach (var entity in query.ToEntityArray(Allocator.Temp))
            {
                var controllerLink = SystemAPI.ManagedAPI.GetComponent<PlayerControllerLink>(entity);
                controllerLink.Controller = null;
                EntityManager.SetComponentData(entity, controllerLink);
            }

            Shelters.Dispose();
            base.OnDestroy();
        }

        internal void ResetMatchCombatState()
        {
            m_LagCompensatedHitboxes.Clear();
            m_GuidedAimRays.Clear();
            m_ForcedFullSizeTimers.Clear();
            m_ForcedFullSizeEntitiesScratch.Clear();
            m_HitscanBloomByPlayer.Clear();
            m_ProjectileEmissionByPlayer.Clear();
            m_HitscanBloomPlayersScratch.Clear();
            ClearShelters();
            m_ReflectActiveTimers.Clear();
            m_MirrorImages.Clear();
            m_ReflectSizeMultipliers.Clear();
            m_ReflectPlayersScratch.Clear();
            m_SecondChanceUsesConsumed.Clear();
            m_SecondChanceInvulnerabilityTimers.Clear();
            m_SecondChanceRound = -1;
            m_ConservationCooldownTimers.Clear();
            m_HeavyFootedTriggeredThisAirborne.Clear();
            m_ChargeActivationTicks.Clear();
            m_ChargeHitTargets.Clear();
            m_PlayerEntitiesByNetworkId.Clear();
            m_RuntimeAreaHitEntities.Clear();
            m_BleedEffects.Clear();
        }

        protected override void OnUpdate()
        {
            float deltaTime = World.Time.DeltaTime;

            var networkTime = SystemAPI.GetSingleton<NetworkTime>();
            if (!networkTime.ServerTick.IsValid)
            {
                return;
            }

            uint serverTick = networkTime.ServerTick.TickIndexForValidTick;
            // Refresh cached lookups before any tick work. Structural changes made
            // after the previous update invalidate their safety handles.
            ghostOwnerLookup.Update(this);
            m_PlayerGhostLookup.Update(this);
            m_PredictedClientInputComponentLookup.Update(this);

            UpdateForcedFullSizeEffects(deltaTime);
            UpdateHitscanBloom(deltaTime);
            UpdateSecondChanceRoundState();
            UpdateReflectTimerDictionary(m_ReflectActiveTimers, deltaTime);
            Shelters.Tick(deltaTime, PublishShelter);
            RemoveInactiveReflectSizeSnapshots();
            UpdateReflectTimerDictionary(m_SecondChanceInvulnerabilityTimers,
                deltaTime);
            UpdateReflectTimerDictionary(m_ConservationCooldownTimers, deltaTime);
            UpdateBleedEffects(deltaTime, serverTick);

            s_PlayerMovementActive = true;
            s_PlayerMovementTick = serverTick;

            var ecb = new EntityCommandBuffer(Unity.Collections.Allocator.Temp);

            foreach (var (predictedPlayer, localTransform, entity) in
                     SystemAPI.Query<RefRW<PredictedPlayerGhost>, RefRO<LocalTransform>>()
                         .WithEntityAccess()
                         .WithAll<PlayerInputComponent, GhostGameObjectLink>()
                         .WithNone<PlayerControllerLink>())
            {
                var gameObjectLink = SystemAPI.ManagedAPI.GetComponent<GhostGameObjectLink>(entity);
                if (gameObjectLink.LinkedInstance != null)
                {
                    if (gameObjectLink.LinkedInstance.TryGetComponent<FirstPersonController>(out var controller))
                    {
                        ecb.AddComponent(entity, new PlayerControllerLink { Controller = controller });
                        predictedPlayer.ValueRW.ControllerState.Init(localTransform.ValueRO.Position,
                            localTransform.ValueRO.Rotation);
                    }
                }
            }

            // for each client
            // we process the input and create a list of commandInputs that need to be processed by the movement code
            // the movement code processes the inputs in order
            m_ProcessedClientInputCommands.Clear();
            var commands = m_ProcessedClientInputCommands;
            var unityFrameCount = UnityEngine.Time.frameCount;

            var logPredictionWarnings = PlayerPredictionSystem.CheckForPredictionErrors.IsEnabled;
            var clientCommandInputBufferLookup = SystemAPI.GetBufferLookup<ClientCommandInput>(true);

            foreach (var (predictedClient, entity)
                     in SystemAPI.Query<RefRW<PredictedClientInput>>()
                         .WithEntityAccess()
                         .WithAll<GhostOwner, Simulate>())
            {
                if (!clientCommandInputBufferLookup.TryGetBuffer(entity, out var buffer) || buffer.Length == 0)
                {
                    continue;
                }

                predictedClient.ValueRW.BeginInputIndex = commands.Length;

                if (predictedClient.ValueRO.LastProcessedServerTick == 0)
                {
                    // first frame, let's just get the latest data and set it
                    if (buffer.GetDataAtTick(new NetworkTick(serverTick), out var commandInput))
                    {
                        ClientCommandInput input = commandInput;
                        commands.Add(input);
                        predictedClient.ValueRW.LastProcessedServerTick = commandInput.Tick.TickIndexForValidTick;
                    }
                }
                else
                {
                    if (logPredictionWarnings && serverTick - predictedClient.ValueRO.LastProcessedServerTick > 1)
                    {
                        Debug.LogWarning($"[{unityFrameCount.ToString()}] " +
                                         $"[ServerPlayerMovementSystem] Server tick has skipped a frame of input. " +
                                         $"Current server tick {serverTick.ToString()}, last processed tick {predictedClient.ValueRO.LastProcessedServerTick.ToString()}");
                    }

                    // we need to check we aren't missing data
                    // so let's check for any data from the ticks in between
                    for (uint tick = predictedClient.ValueRO.LastProcessedServerTick + 1; tick <= serverTick; tick++)
                    {
                        if (buffer.GetDataAtTick(new NetworkTick(tick), out var commandInput)
                            && commandInput.Tick.TickIndexForValidTick !=
                            predictedClient.ValueRO.LastProcessedServerTick)
                        {
                            ClientCommandInput input = commandInput;
                            commands.Add(input);

                            if (commandInput.Tick.TickIndexForValidTick >
                                predictedClient.ValueRO.LastProcessedServerTick + 1)
                            {
                                // we are missing input from the client which means we might mispredict
                                for (uint i = predictedClient.ValueRO.LastProcessedServerTick + 1;
                                     i < commandInput.Tick.TickIndexForValidTick;
                                     i++)
                                {
                                    // if we have missing ticks here, it means the server did not (and will not) receive it.
                                    // So the best we can do is assume the input is the same and accumulate our movement based on that
                                    if (logPredictionWarnings)
                                    {
                                        Debug.LogWarning($"[{unityFrameCount.ToString()}] " +
                                                         $"[ServerPlayerMovementSystem] Missing client input for tick {i.ToString()} - " +
                                                         $"using the input from tick {commandInput.Tick.TickIndexForValidTick.ToString()}");
                                    }

                                    commands.Add(commandInput);
                                }
                            }

                            predictedClient.ValueRW.LastProcessedServerTick = commandInput.Tick.TickIndexForValidTick;
                        }
                    }
                }

                predictedClient.ValueRW.InputCount = commands.Length - predictedClient.ValueRO.BeginInputIndex;

                if (logPredictionWarnings)
                {
                    var unityFrameCountString = unityFrameCount.ToString();
                    var serverTickString = serverTick.ToString();
                    if (predictedClient.ValueRO.InputCount == 0)
                    {
                        Debug.LogWarning(
                            $"[{unityFrameCountString}] [ServerPlayerMovementSystem] No input to process for tick {serverTickString}.");
                    }
                    else if (predictedClient.ValueRO.LastProcessedServerTick != serverTick)
                    {
                        Debug.LogWarning(
                            $"[{unityFrameCountString}] [ServerPlayerMovementSystem] Last processed tick not set to current. Current server tick {serverTickString}, last processed tick {predictedClient.ValueRO.LastProcessedServerTick.ToString()}");
                    }
                }
            }

            // Treat the lobby as an authoritative no-gameplay phase. This also
            // protects against buffered input from the previous match and clients
            // that have not yet presented their lobby UI.
            if (LeaderboardManager.ServerInstance?.BlocksGameplayInput == true)
            {
                for (int commandIndex = 0; commandIndex < commands.Length;
                     commandIndex++)
                {
                    ClientCommandInput commandInput = commands[commandIndex];
                    commandInput.SuppressGameplayInput();
                    commands[commandIndex] = commandInput;
                }
            }

            var predictedClientInputComponentLookup = m_PredictedClientInputComponentLookup;
            var playerGhostLookup = m_PlayerGhostLookup;

            m_PlayerEntitiesByNetworkId.Clear();
            foreach (var (owner, entity) in SystemAPI.Query<RefRO<GhostOwner>>()
                         .WithAll<PredictedPlayerGhost>()
                         .WithEntityAccess())
            {
                m_PlayerEntitiesByNetworkId[owner.ValueRO.NetworkId] = entity;
            }

            UpdateReflectChargeTimers(deltaTime);
            m_MirrorImages.RemoveAll(image => !IsMirrorImageActive(in image));

            // Resolve every shield press before processing any player's attack this
            // tick, so protection never depends on ECS entity iteration order.
            foreach (var (predictedPlayer, inputLookup, modifiers,
                         controllerConsts, entity) in
                     SystemAPI.Query<RefRW<PredictedPlayerGhost>,
                             RefRO<PlayerClientCommandInputLookup>,
                             RefRO<Cards.PlayerModifierStacks>,
                             RefRO<PredictedPlayerControllerConsts>>()
                         .WithAll<Simulate, GhostGameObjectLink>()
                         .WithEntityAccess())
            {
                if (predictedPlayer.ValueRO.CurrentHealth <= 0f) continue;
                var predictedClient = predictedClientInputComponentLookup[
                    inputLookup.ValueRO.ClientCommandInputEntity];
                var ghostLink = SystemAPI.ManagedAPI
                    .GetComponent<GhostGameObjectLink>(entity);
                var playerGhost = ghostLink.LinkedInstance
                    .GetComponent<PlayerGhost>();
                playerGhost.UpdateUtilityLoadout(ref predictedPlayer.ValueRW,
                    in modifiers.ValueRO);
                for (int inputIndex = 0; inputIndex < predictedClient.InputCount; inputIndex++)
                {
                    var abilityInput = commands[
                        predictedClient.BeginInputIndex + inputIndex];
                    if (abilityInput.PlayerInput.ReflectPressed)
                    {
                        TryActivateReflect(entity, ref predictedPlayer.ValueRW);
                    }
                    if (abilityInput.PlayerInput.UtilityPressed)
                    {
                        playerGhost.ActivateUtilityLoadout(ref predictedPlayer.ValueRW,
                            in modifiers.ValueRO,
                            in controllerConsts.ValueRO.ControllerConsts,
                            abilityInput.Tick.TickIndexForValidTick);
                    }
                }
            }

            var projectileSpawnList = new NativeList<ProjectileSpawnData>(Allocator.Temp);
            var vfxSpawnList = new NativeList<VfxSpawnData>(Allocator.Temp);

            foreach (var (predictedPlayer, owner, modifiers, entity) in
                     SystemAPI.Query<RefRW<PredictedPlayerGhost>, RefRO<GhostOwner>,
                         RefRO<Cards.PlayerModifierStacks>>()
                         .WithAll<Simulate>()
                         .WithEntityAccess())
            {
                predictedPlayer.ValueRW.ReflectShieldTimeRemaining =
                    m_ReflectActiveTimers.TryGetValue(
                        owner.ValueRO.NetworkId, out float shieldTimeRemaining)
                        ? shieldTimeRemaining
                        : 0f;
                var playerEffects = Cards.PlayerEffectResolver.Resolve(in modifiers.ValueRO,
                    WeaponManager.Instance?.CardModifierCatalog);
                int secondChanceMaximum = playerEffects.LethalHitUses;
                int secondChanceConsumed = m_SecondChanceUsesConsumed.TryGetValue(
                    owner.ValueRO.NetworkId, out int consumedUses)
                    ? consumedUses
                    : 0;
                predictedPlayer.ValueRW.SecondChanceUsesRemaining = Mathf.Max(0,
                    secondChanceMaximum - secondChanceConsumed);
                predictedPlayer.ValueRW.SecondChanceInvulnerabilityTimeRemaining =
                    m_SecondChanceInvulnerabilityTimers.TryGetValue(
                        owner.ValueRO.NetworkId, out float invulnerabilityRemaining)
                        ? invulnerabilityRemaining
                        : 0f;
                if (EntityManager.HasComponent<GraceShieldState>(entity))
                {
                    GraceShieldState graceShield = EntityManager
                        .GetComponentData<GraceShieldState>(entity);
                    GetOvershieldTuning(entity, out float configuredMaximum,
                        out _, out float rechargePerSecond);
                    float previousMaximum = Mathf.Max(0f, graceShield.Maximum);
                    if (!Mathf.Approximately(previousMaximum, configuredMaximum))
                    {
                        float fillFraction = previousMaximum > 0f
                            ? Mathf.Clamp01(graceShield.Amount / previousMaximum)
                            : 0f;
                        graceShield.Maximum = configuredMaximum;
                        graceShield.Amount = configuredMaximum * fillFraction;
                    }
                    else
                    {
                        graceShield.Maximum = configuredMaximum;
                    }
                    graceShield.Amount = Mathf.Clamp(graceShield.Amount, 0f,
                        graceShield.Maximum);
                    graceShield.RechargeDelayRemaining = Mathf.Max(0f,
                        graceShield.RechargeDelayRemaining - deltaTime);
                    if (graceShield.RechargeDelayRemaining <= 0f &&
                        graceShield.Amount < graceShield.Maximum)
                    {
                        graceShield.Amount = Mathf.MoveTowards(
                            graceShield.Amount, graceShield.Maximum,
                            rechargePerSecond * deltaTime);
                    }
                    EntityManager.SetComponentData(entity, graceShield);
                    predictedPlayer.ValueRW.GraceShieldAmount =
                        graceShield.Amount;
                    predictedPlayer.ValueRW.GraceShieldMaximum =
                        graceShield.Maximum;
                    predictedPlayer.ValueRW.GraceShieldRechargeDelayRemaining =
                        graceShield.RechargeDelayRemaining;
                }
                if (predictedPlayer.ValueRO.WeaponCooldown < float.MaxValue)
                {
                    predictedPlayer.ValueRW.WeaponCooldown += deltaTime;
                }

                predictedPlayer.ValueRW.CrossWeaponCooldownRemaining = Mathf.Max(
                    0f, predictedPlayer.ValueRO.CrossWeaponCooldownRemaining -
                        deltaTime);
                predictedPlayer.ValueRW.TickUtilityCooldowns(deltaTime);
                predictedPlayer.ValueRW.UtilityEffectTimeRemaining = Mathf.Max(
                    0f, predictedPlayer.ValueRO.UtilityEffectTimeRemaining -
                        deltaTime);


                if (predictedPlayer.ValueRO.EquippedWeaponID != WeaponManager.SecondaryWeaponId &&
                    predictedPlayer.ValueRO.SecondaryWeaponCooldown < float.MaxValue)
                {
                    predictedPlayer.ValueRW.SecondaryWeaponCooldown += deltaTime;
                }

                if (predictedPlayer.ValueRO.SecondaryIsReloading)
                {
                    predictedPlayer.ValueRW.SecondaryReloadTimer -= deltaTime;
                    if (predictedPlayer.ValueRO.SecondaryReloadTimer <= 0f)
                    {
                        var secondaryWeapon = WeaponManager.Instance.ResolveRuntimeProfile(
                            WeaponManager.SecondaryWeaponId, in modifiers.ValueRO);
                        predictedPlayer.ValueRW.ControllerState.SecondaryWeaponAmmo =
                            secondaryWeapon.SourceProfile != null
                                ? secondaryWeapon.MagazineSize
                                : 0;
                        predictedPlayer.ValueRW.SecondaryReloadTimer = 0f;
                        predictedPlayer.ValueRW.SecondaryIsReloading = false;
                    }
                }

                if (predictedPlayer.ValueRO.ControllerState.IsReloadingState)
                {
                    predictedPlayer.ValueRW.ReloadTimer -= deltaTime;
                    if (predictedPlayer.ValueRO.ReloadTimer <= 0f)
                    {
                        predictedPlayer.ValueRW.ControllerState.IsReloadingState = false;
                        var weaponProfile = WeaponManager.Instance.ResolveRuntimeProfile(
                            predictedPlayer.ValueRO.EquippedWeaponID,
                            in modifiers.ValueRO);
                        if (weaponProfile.SourceProfile != null)
                        {
                            predictedPlayer.ValueRW.CurrentAmmo = weaponProfile.MagazineSize;
                        }
                    }
                }
            }

            foreach (var (predictedPlayer, inputLookup, modifiers,
                         entity)
                     in SystemAPI.Query<RefRW<PredictedPlayerGhost>,
                             RefRO<PlayerClientCommandInputLookup>,
                             RefRO<Cards.PlayerModifierStacks>>()
                         .WithEntityAccess()
                         .WithAll<Simulate, GhostGameObjectLink>())
            {
                if (predictedPlayer.ValueRO.CurrentHealth <= 0f) continue;
                var ghostLink = SystemAPI.ManagedAPI.GetComponent<GhostGameObjectLink>(entity);
                var playerGhost = ghostLink.LinkedInstance.GetComponent<PlayerGhost>();
                int playerNetworkId = ghostOwnerLookup[entity].NetworkId;
                var liveControllerState = predictedPlayer.ValueRO.ControllerState;
                quaternion liveAimRotation = quaternion.Euler(
                    math.radians(liveControllerState.PitchDegrees),
                    math.radians(liveControllerState.YawDegrees),
                    0f);
                m_GuidedAimRays[playerNetworkId] = new GuidedAimRay
                {
                    Origin = playerGhost.CameraTarget.position,
                    Direction = math.mul(liveAimRotation, new float3(0f, 0f, 1f))
                };
                var predictedClient = predictedClientInputComponentLookup[inputLookup.ValueRO.ClientCommandInputEntity];
                if (predictedClient.InputCount > 0)
                {
                    // get movement index for the last frame we are going to process
                    var commandInput = commands[predictedClient.BeginInputIndex + predictedClient.InputCount - 1];
                    if (commandInput.TryGetPlayerMovementInput(predictedPlayer.ValueRO.InputIndex, out var input))
                    {
                        playerGhost.ServerMovementInput = input;
                    }

                    predictedPlayer.ValueRW.ControllerState.Shoot = false;

                    if (commandInput.PlayerInput.Reload &&
                        playerGhost.Controller.TryReloadBothWeapons(
                            ref predictedPlayer.ValueRW, in modifiers.ValueRO))
                    {
                        predictedPlayer.ValueRW.LastReloadTick = serverTick;
                    }
                    // Clear obsolete secondary-fire state retained for snapshot compatibility.
                    predictedPlayer.ValueRW.GrowShotPending = false;
                    predictedPlayer.ValueRW.GrowShotReleaseTimer = 0f;

                    predictedPlayer.ValueRW.ShrinkCastHeld = commandInput.PlayerInput.Shoot &&
                        playerGhost.Controller.CanUseWeapon(
                            in predictedPlayer.ValueRO,
                            WeaponManager.PrimaryWeaponId) &&
                        predictedPlayer.ValueRO.CurrentAmmo > 0 &&
                        !predictedPlayer.ValueRO.ControllerState.IsReloadingState;
                    var weaponBeforeAbility = default(WeaponManager.TemporaryWeaponState);
                    uint abilityWeaponId = WeaponManager.PrimaryWeaponId;
                    bool wantsToShoot = commandInput.PlayerInput.Shoot;
                    bool restoreWeaponAfterAbility = wantsToShoot &&
                        WeaponManager.Instance.TryBeginTemporaryWeapon(
                            ref predictedPlayer.ValueRW,
                            abilityWeaponId,
                            out weaponBeforeAbility);

                    // Weapon fire is now primary/left-hand only. The right hand is
                    // reserved for the utility ability.
                    var runtimeProfile = WeaponManager.Instance.ResolveRuntimeProfile(
                        abilityWeaponId, in modifiers.ValueRO);
                    var weaponData = runtimeProfile.SourceProfile;
                    bool autoReloadRequested = false;
                    if (weaponData != null)
                    {
                        // Reload from the canonical weapon state after the temporary
                        // weapon state is restored.
                        autoReloadRequested = wantsToShoot &&
                            predictedPlayer.ValueRO.CurrentAmmo <= 0;

                        if (wantsToShoot &&
                            playerGhost.Controller.CanUseWeapon(
                                in predictedPlayer.ValueRO, abilityWeaponId) &&
                            !predictedPlayer.ValueRO.ControllerState.IsReloadingState &&
                            predictedPlayer.ValueRO.CurrentAmmo > 0 &&
                            predictedPlayer.ValueRO.WeaponCooldown >= runtimeProfile.FireInterval)
                        {
                            bool isFinalMagazineRound =
                                predictedPlayer.ValueRO.CurrentAmmo == 1;
                            float sizeOutputMultiplier = playerGhost.Controller
                                .GetSizeOutputMultiplier(in predictedPlayer.ValueRO);
                            float explosionOutputMultiplier = playerGhost.Controller
                                .GetExplosionOutputMultiplier(in predictedPlayer.ValueRO);
                            float weaponDamageMultiplier = playerGhost.Controller
                                .GetWeaponDamageMultiplier(in predictedPlayer.ValueRO);
                            Cards.SizeScaledWeaponOutput shotOutput = runtimeProfile
                                .CreateSizeScaledOutput(sizeOutputMultiplier,
                                    explosionOutputMultiplier,
                                    weaponDamageMultiplier);
                            float shotSignedSizeDelta = shotOutput.SignedSizeDelta *
                                (GameSettings.Instance?.HostRules.DamageMultiplier ?? 1f) *
                                (isFinalMagazineRound
                                    ? runtimeProfile.LastWordDamageMultiplier
                                    : 1f);
                            predictedPlayer.ValueRW.WeaponCooldown = 0f;
                            predictedPlayer.ValueRW.CurrentAmmo--;
                            autoReloadRequested =
                                predictedPlayer.ValueRO.CurrentAmmo <= 0;
                            playerGhost.Controller.StartCrossWeaponCooldown(
                                ref predictedPlayer.ValueRW,
                                abilityWeaponId);
                            predictedPlayer.ValueRW.LastShotTick = serverTick;

                            var shooterNetworkId = ghostOwnerLookup[entity].NetworkId;
                            var controllerState = predictedPlayer.ValueRO.ControllerState;
                            quaternion aimRotation = quaternion.Euler(
                                math.radians(controllerState.PitchDegrees),
                                math.radians(controllerState.YawDegrees),
                                0f);

                            float3 eyePosition = playerGhost.CameraTarget.position;
                            float3 aimDirection = math.mul(aimRotation, new float3(0, 0, 1));
                            float3 shotOriginPosition = playerGhost.ResolveProjectileLaunchOrigin(
                                eyePosition, aimRotation, abilityWeaponId);
                            float launchSpeed = runtimeProfile.ProjectileSpeed;
                            float downwardAcceleration =
                                runtimeProfile.ProjectileDownwardAcceleration;
                            bool acceptedClientLaunchMotion = false;
#if UNITY_EDITOR && ENABLE_SCATTER_DIAGNOSTICS
                            float3 serverComputedOrigin = shotOriginPosition;
                            bool acceptedClientLaunchPose = false;
#endif
                            // Accept the exact predicting-client launch pose when it
                            // is plausible for this authoritative player state. Card
                            // stats, pellet count, damage and acceleration remain
                            // server-owned below.
                            if (commandInput.PlayerInput.HasProjectileLaunchRequest != 0)
                            {
                                float3 requestedPosition = commandInput.PlayerInput
                                    .ProjectileLaunchPosition;
                                float3 requestedDirection = commandInput.PlayerInput
                                    .ProjectileAimDirection;
                                bool finiteRequest = math.all(math.isfinite(
                                    requestedPosition)) && math.all(math.isfinite(
                                    requestedDirection));
                                float requestedDirectionLengthSq = math.lengthsq(
                                    requestedDirection);
                                if (finiteRequest &&
                                    requestedDirectionLengthSq > 0.000001f)
                                {
                                    requestedDirection = math.normalize(
                                        requestedDirection);
                                    bool positionIsPlausible = math.distancesq(
                                        requestedPosition, shotOriginPosition) <=
                                        k_MaxClientLaunchPositionError *
                                        k_MaxClientLaunchPositionError;
                                    bool directionIsPlausible = math.dot(
                                        requestedDirection,
                                        math.normalizesafe(aimDirection)) >=
                                        k_MinClientLaunchDirectionDot;
                                    if (positionIsPlausible && directionIsPlausible)
                                    {
#if UNITY_EDITOR && ENABLE_SCATTER_DIAGNOSTICS
                                        acceptedClientLaunchPose = true;
#endif
                                        shotOriginPosition = requestedPosition;
                                        aimDirection = requestedDirection;
                                        float requestedSpeed = commandInput.PlayerInput
                                            .ProjectileLaunchSpeed;
                                        float requestedAcceleration = commandInput.PlayerInput
                                            .ProjectileDownwardAcceleration;
                                        if (math.isfinite(requestedSpeed) &&
                                            math.isfinite(requestedAcceleration) &&
                                            requestedSpeed >= 0f &&
                                            requestedSpeed <= k_MaxClientProjectileSpeed &&
                                            requestedAcceleration >= 0f &&
                                            requestedAcceleration <=
                                            k_MaxClientProjectileDownwardAcceleration)
                                        {
                                            launchSpeed = requestedSpeed;
                                            downwardAcceleration = requestedAcceleration;
                                            acceptedClientLaunchMotion = true;
                                        }
                                    }
                                }
                            }
                            playerGhost.Controller.ApplyAirborneShotThrust(
                                ref predictedPlayer.ValueRW, aimDirection);

                            if (VisualEffectManager.ServerInstance != null)
                            {
                                VisualEffectManager.ServerInstance.Server_RequestVfx(shooterNetworkId,
                                    abilityWeaponId);
                            }

                            int pelletCount = Mathf.Max(1, runtimeProfile.PelletCount);
                            uint shotTick = commandInput.Tick.TickIndexForValidTick;
                            var cardParticleStacks = Cards.CardParticleEffects.ResolveStacks(
                                WeaponManager.Instance.CardModifierCatalog, in modifiers.ValueRO,
                                runtimeProfile.Hand == Cards.WeaponHand.Right ? Cards.ModifierTarget.RightHand : Cards.ModifierTarget.LeftHand);
                            uint sourceWeaponId = WeaponManager.Instance.GetWeaponId(
                                runtimeProfile.SourceProfile,
                                abilityWeaponId);
                            for (int pelletIndex = 0; pelletIndex < pelletCount; pelletIndex++)
                            {
                                Vector3 shotDirection = ProjectileShotBuilder.ResolvePelletDirection(
                                    in runtimeProfile, aimDirection, shotTick,
                                    shooterNetworkId, pelletIndex);

                                if (weaponData.Type == WeaponType.Hitscan)
                                {
                                    CastMirrorHitscan(entity, shooterNetworkId, sourceWeaponId, weaponData,
                                        shotSignedSizeDelta, aimDirection, shotDirection, pelletIndex, serverTick, runtimeProfile.DamageFalloff);
                                    Vector3 hitscanDirection = pelletCount > 1
                                        ? shotDirection
                                        : ApplyHitscanBloom(shotDirection, weaponData,
                                            shooterNetworkId, serverTick);
                                    uint rewindTick = commandInput.ClientInterpolationTick.IsValid
                                        ? commandInput.ClientInterpolationTick.TickIndexForValidTick
                                        : serverTick;
                                    if (TryGetClosestHitscanCollision(eyePosition, hitscanDirection,
                                            weaponData.HitscanRange, shooterNetworkId, rewindTick,
                                            runtimeProfile.WallPenetrations,
                                            out var hit, shotSignedSizeDelta, runtimeProfile.WallDamageRetention, runtimeProfile.DamageFalloff))
                                    {
                                        float distanceMultiplier = runtimeProfile.GrowsOverDistance
                                            ? 1f + Vector3.Distance((Vector3)eyePosition,
                                                hit.Point) * runtimeProfile.GrowthPerMetre
                                            : 1f;
                                        float distanceScaledDelta =
                                            shotSignedSizeDelta * distanceMultiplier *
                                            Cards.WeaponModifierResolver.EvaluateDamageFalloff(runtimeProfile.DamageFalloff,
                                                Vector3.Distance((Vector3)eyePosition, hit.Point)) *
                                            Mathf.Pow(runtimeProfile.WallDamageRetention,
                                                hit.WallsPenetrated);
                                        if (runtimeProfile.HasExplosion && !hit.HitShelter)
                                        {
                                            ApplyRuntimeAreaDamage(hit.Point,
                                                shotOutput.ExplosionRadius,
                                                shooterNetworkId,
                                                distanceScaledDelta,
                                                Mathf.Abs(shotOutput.BleedDamagePerSecond) > 0f
                                                    ? PlayerResizeEffect.None
                                                    : weaponData.ResizeEffect,
                                                weaponData.ResizeEffectDuration,
                                                runtimeProfile.SlowPercent,
                                                runtimeProfile.SlowDuration,
                                                shotOutput.BleedDamagePerSecond,
                                                runtimeProfile.BleedDuration,
                                                runtimeProfile.LifeStealPercent,
                                                shotOutput.GravityWellPullStrength,
                                                serverTick,
                                                playerGhostLookup,
                                                ghostOwnerLookup,
                                                hit.PlayerEntity == Entity.Null ? hit.Normal : Vector3.zero);
                                        }
                                        else if (hit.PlayerEntity != Entity.Null &&
                                            playerGhostLookup.HasComponent(hit.PlayerEntity))
                                        {
                                            var targetNetworkId = ghostOwnerLookup[hit.PlayerEntity].NetworkId;

                                            if (shooterNetworkId != targetNetworkId)
                                            {
                                                ApplyIncomingWeaponDamage(hit.PlayerEntity,
                                                    shooterNetworkId,
                                                    distanceScaledDelta,
                                                    Mathf.Abs(shotOutput.BleedDamagePerSecond) > 0f
                                                        ? PlayerResizeEffect.None
                                                        : weaponData.ResizeEffect,
                                                    weaponData.ResizeEffectDuration,
                                                    runtimeProfile.SlowPercent,
                                                    runtimeProfile.SlowDuration,
                                                    shotOutput.BleedDamagePerSecond,
                                                    runtimeProfile.BleedDuration,
                                                    runtimeProfile.LifeStealPercent,
                                                    serverTick,
                                                    playerGhostLookup,
                                                    ghostOwnerLookup);
                                            }
                                        }

                                        if (weaponData.ProjectileHitVfxPrefab != null)
                                        {
                                            vfxSpawnList.Add(new VfxSpawnData()
                                            {
                                                Position = hit.Point,
                                                Rotation = Quaternion.LookRotation(hit.Normal),
                                                Prefab = GhostSpawner.FindGhostPrefabEntity(weaponData
                                                    .ProjectileHitVfxPrefab.GhostGuid)
                                            });
                                        }
                                    }

                                }
                                else if (weaponData.Type == WeaponType.Projectile)
                                {
                                    var prefabEntity =
                                        GhostSpawner.FindGhostPrefabEntity(weaponData.ProjectileGhostPrefab.GhostGuid);
                                    if (prefabEntity != Entity.Null)
                                    {
                                        if (!m_ProjectileEmissionByPlayer.TryGetValue(shooterNetworkId, out var emissionBudget))
                                        {
                                            emissionBudget = new Cards.ProjectileEmissionBudget();
                                            m_ProjectileEmissionByPlayer.Add(shooterNetworkId, emissionBudget);
                                        }
                                        cardParticleStacks.EmissionPercent = emissionBudget.RecordShot(shotTick,
                                            UnityEngine.Time.unscaledTimeAsDouble, pelletCount);
                                        // Determine target point
                                        Vector3 targetPoint;
                                        // Use calculated eyePosition and aimDirection for the raycast
                                        float targetRange = runtimeProfile.IsHoming
                                            ? weaponData.GuidedTargetRange
                                            : 1000f;
                                        if (ShieldWallCollider.TryCast(eyePosition, shotDirection, targetRange,
                                                s_ShootableLayerMask, m_HitscanCastResults, out RaycastHit aimHit))
                                        {
                                            targetPoint = aimHit.point;
                                        }
                                        else
                                        {
                                            targetPoint = eyePosition + (float3)shotDirection * targetRange;
                                        }

                                        Vector3 directionToTarget = ProjectileShotBuilder.ResolveLaunchDirection(
                                            shotOriginPosition, targetPoint, shotDirection, downwardAcceleration);
                                        ProjectileShotSpec shotSpec = ProjectileShotBuilder.Build(
                                            directionToTarget, launchSpeed,
                                            downwardAcceleration, shotTick, shooterNetworkId,
                                            sourceWeaponId, pelletIndex);
                                        if (pelletIndex == 0 &&
                                            (runtimeProfile.HasExplosion ||
                                             downwardAcceleration > 0f))
                                        {
                                            // Projectile trajectory launch diagnostic disabled.
                                        }
                                        Quaternion spawnRotation = Quaternion.LookRotation(
                                            shotSpec.Direction);
                                        if (pelletIndex == 0 && Cards.CardParticleEffects.HasLayers(
                                                cardParticleStacks.Mask, Cards.CardParticleTrigger.Launch))
                                        {
                                            VisualEffectManager.ServerInstance?.Server_RequestCardParticles(
                                                cardParticleStacks, Cards.CardParticleTrigger.Launch,
                                                shotOriginPosition, shotSpec.Direction);
                                        }

#if UNITY_EDITOR && ENABLE_SCATTER_DIAGNOSTICS
                                        if (pelletIndex == 0 && sourceWeaponId == WeaponManager.ScatterWeaponId)
                                        {
                                            var request = commandInput.PlayerInput;
                                            uint firstShootTick = 0;
                                            for (int index = 0; index < predictedClient.InputCount; index++)
                                            {
                                                var bufferedCommand = commands[predictedClient.BeginInputIndex + index];
                                                if (bufferedCommand.PlayerInput.Shoot)
                                                {
                                                    firstShootTick = bufferedCommand.Tick.TickIndexForValidTick;
                                                    break;
                                                }
                                            }
                                            Debug.Log($"[ScatterPellet] serverLaunch tick={shotTick} owner={shooterNetworkId} " +
                                                $"startTick={commandInput.Tick.TickIndexForValidTick} gravityPull={shotOutput.GravityWellPullStrength:F2} " +
                                                $"hasRequest={request.HasProjectileLaunchRequest != 0} poseAccepted={acceptedClientLaunchPose} " +
                                                $"motionAccepted={acceptedClientLaunchMotion} requestedOrigin={request.ProjectileLaunchPosition} " +
                                                $"computedOrigin={serverComputedOrigin} origin={shotOriginPosition} " +
                                                $"velocity={shotSpec.InitialVelocity} acceleration={shotSpec.Acceleration}");
                                            Debug.Log($"[ScatterPellet] serverCommand tick={shotTick} owner={shooterNetworkId} " +
                                                $"simulationTick={serverTick} batchCount={predictedClient.InputCount} " +
                                                $"firstCommandTick={commands[predictedClient.BeginInputIndex].Tick.TickIndexForValidTick} " +
                                                $"firstShootTick={firstShootTick}");
                                        }
#endif
                                        var shot = new ProjectileSpawnData
                                        {
                                            Prefab = prefabEntity,
                                            Position = shotOriginPosition,
                                            Rotation = spawnRotation,
                                            OwnerNetworkId = ghostOwnerLookup[entity].NetworkId,
                                            SpawnTick = commandInput.Tick.TickIndexForValidTick,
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
                                            TrajectoryStartTick =
                                                commandInput.Tick.TickIndexForValidTick,
                                            TrajectoryAgeOffset = 0f,
                                            TrajectoryDistanceOffset = 0f
                                        };
                                        projectileSpawnList.Add(shot);
                                        CastMirrorProjectiles(entity, in shot, aimDirection, shotDirection,
                                            weaponData, serverTick, ref projectileSpawnList);
                                    }
                                    else
                                    {
                                        Debug.LogError(
                                            $"[Server] Projectile ghost for weapon '{weaponData.WeaponName}' is not registered in GhostPrefabsAuthoring.");
                                    }

                                }
                            }
                        }
                    }

                    if (restoreWeaponAfterAbility)
                    {
                        WeaponManager.Instance.EndTemporaryWeapon(
                            ref predictedPlayer.ValueRW,
                            in weaponBeforeAbility);
                    }

                    if (autoReloadRequested &&
                        playerGhost.Controller.TryReloadBothWeapons(
                            ref predictedPlayer.ValueRW, in modifiers.ValueRO))
                    {
                        predictedPlayer.ValueRW.LastReloadTick = serverTick;
                    }
                }
            }

            foreach (var spawnData in projectileSpawnList)
            {
                GhostSpawner.SpawnGhostPrefab(
                    spawnData.Prefab,
                    spawnData.Position,
                    spawnData.Rotation,
                    GhostGameObject.GenerateRandomHash(),
                    1.0f,
                    (spawnedEntity, ecb2) =>
                    {
                        ecb2.SetComponent(spawnedEntity, new Projectile.ProjectileData
                        {
                            OwnerNetworkId = spawnData.OwnerNetworkId,
                            SpawnTick = spawnData.SpawnTick,
                            WeaponID = spawnData.WeaponId,
                            PelletIndex = spawnData.PelletIndex,
                            TargetPosition = spawnData.TargetPosition,
                            SignedSizeDelta = spawnData.SignedSizeDelta,
                            IsHoming = spawnData.IsHoming,
                            HasHomingTarget = spawnData.HasHomingTarget,
                            TracksPlayers = spawnData.TracksPlayers,
                            TracksAim = spawnData.TracksAim,
                            HomingTurnSpeed = spawnData.HomingTurnSpeed,
                            HasExplosion = spawnData.HasExplosion,
                            ExplosionRadius = spawnData.ExplosionRadius,
                            AppliesSlow = spawnData.AppliesSlow,
                            SlowPercent = spawnData.SlowPercent,
                            SlowDuration = spawnData.SlowDuration,
                            ProjectileSpeed = spawnData.ProjectileSpeed,
                            ProjectileLifetime = spawnData.ProjectileLifetime,
                            CardParticleStackLow = spawnData.CardParticleStacks.Low,
                            CardParticleStackHigh = spawnData.CardParticleStacks.High,
                            CardParticleEmissionPercent = spawnData.CardParticleStacks.EmissionPercent,
                            MaxBounces = spawnData.MaxBounces,
                            ProjectileScale = spawnData.ProjectileScale,
                            GrowsOverDistance = spawnData.GrowsOverDistance,
                            BleedDamagePerSecond = spawnData.BleedDamagePerSecond,
                            BleedDuration = spawnData.BleedDuration,
                            LifeStealPercent = spawnData.LifeStealPercent,
                            GrowthPerMetre = spawnData.GrowthPerMetre,
                            DamageFalloff = spawnData.DamageFalloff,
                            BounceVelocityRetention = spawnData.BounceVelocityRetention,
                            WallPenetrations = spawnData.WallPenetrations,
                            WallDamageRetention = spawnData.WallDamageRetention,
                            GravityWellPullStrength = spawnData.GravityWellPullStrength,
                            UsesTrajectory = spawnData.UsesTrajectory,
                            TrajectoryOrigin = spawnData.TrajectoryOrigin,
                            TrajectoryInitialVelocity =
                                spawnData.TrajectoryInitialVelocity,
                            TrajectoryAcceleration =
                                spawnData.TrajectoryAcceleration,
                            TrajectoryStartTick = spawnData.TrajectoryStartTick,
                            TrajectoryAgeOffset = spawnData.TrajectoryAgeOffset,
                            TrajectoryDistanceOffset =
                                spawnData.TrajectoryDistanceOffset
                        });
                    });
            }

            foreach (var vfxData in vfxSpawnList)
            {
                GhostSpawner.SpawnGhostPrefab(
                    vfxData.Prefab,
                    vfxData.Position,
                    vfxData.Rotation,
                    GhostGameObject.GenerateRandomHash());
            }

            // Spawning can play back an ECB immediately. Refresh the lookups used
            // by movement, Forward Charge, and stomp before reading them again.
            ghostOwnerLookup.Update(this);
            m_PlayerGhostLookup.Update(this);
            predictedClientInputComponentLookup.Update(this);

            foreach (var (predictedPlayer, inputLookup, controllerConsts, modifiers, entity)
                     in SystemAPI
                         .Query<RefRW<PredictedPlayerGhost>, RefRO<PlayerClientCommandInputLookup>,
                             RefRO<PredictedPlayerControllerConsts>, RefRO<Cards.PlayerModifierStacks>>()
                         .WithAll<Simulate, PlayerControllerLink>()
                         .WithEntityAccess())
            {
                if (predictedPlayer.ValueRO.CurrentHealth <= 0f) continue;
                var controllerLink = SystemAPI.ManagedAPI.GetComponent<PlayerControllerLink>(entity);
                var playerGhost = controllerLink.Controller.GetComponent<PlayerGhost>();
                var playerEffects = Cards.PlayerEffectResolver.Resolve(in modifiers.ValueRO,
                    WeaponManager.Instance?.CardModifierCatalog);
                predictedPlayer.ValueRW.MoveSlowTimeRemaining = Mathf.Max(0f,
                    predictedPlayer.ValueRO.MoveSlowTimeRemaining - deltaTime);
                if (predictedPlayer.ValueRW.MoveSlowTimeRemaining <= 0f)
                    predictedPlayer.ValueRW.MoveSlowPercent = 0f;
                var predictedClient = predictedClientInputComponentLookup[inputLookup.ValueRO.ClientCommandInputEntity];
                if (predictedClient.InputCount > 0)
                {
                    float movementDt = deltaTime / predictedClient.InputCount;
                    for (int i = 0; i < predictedClient.InputCount; i++)
                    {
                        var commandInput = commands[i + predictedClient.BeginInputIndex];
                        if (commandInput.TryGetPlayerMovementInput(predictedPlayer.ValueRO.InputIndex, out var input))
                        {
                            int previousSizeState = predictedPlayer.ValueRO.SizeState;
                            controllerLink.Controller.ProcessSelfResize(
                                ref predictedPlayer.ValueRW, input, movementDt,
                                in modifiers.ValueRO);
                            if (previousSizeState != FirstPersonController.SmallSizeState &&
                                predictedPlayer.ValueRO.SizeState ==
                                    FirstPersonController.SmallSizeState &&
                                playerEffects.ShockwaveStacks > 0)
                            {
                                TryTriggerConservationOfMass(entity,
                                    ghostOwnerLookup[entity].NetworkId,
                                    in playerEffects,
                                    serverTick);
                            }
                            controllerLink.Controller.ProcessResizeBounce(
                                ref predictedPlayer.ValueRW, input, movementDt);
                            controllerLink.Controller.GetSizeMovementMultipliers(
                                in predictedPlayer.ValueRO,
                                in modifiers.ValueRO,
                                out float speedMultiplier,
                                out float jumpHeightMultiplier);
                            if (predictedPlayer.ValueRO.ReflectShieldTimeRemaining > 0f)
                            {
                                speedMultiplier *= 1f + playerEffects.ShieldSpeedBonus;
                            }
                            speedMultiplier *= playerGhost
                                .GetUtilityMovementSpeedMultiplier(
                                    in predictedPlayer.ValueRO);
                            FirstPersonController.AccumulateMovement(ref predictedPlayer.ValueRW.ControllerState,
                                ref predictedPlayer.ValueRW.AccumulatedMovement,
                                input,
                                controllerConsts.ValueRO.ControllerConsts,
                                predictedPlayer.ValueRO.LookYawOffsetDegrees,
                                speedMultiplier,
                                jumpHeightMultiplier,
                                movementDt);
                            playerGhost.AccumulateUtilityMovement(
                                ref predictedPlayer.ValueRW, movementDt);
                            controllerLink.Controller.AccumulateAirborneThrust(
                                ref predictedPlayer.ValueRW, movementDt);
                        }

                    }

                    if (predictedPlayer.ValueRW.ControllerState.JumpTriggered)
                    {
                        predictedPlayer.ValueRW.LastJumpTick = serverTick;
                        predictedPlayer.ValueRW.ControllerState.JumpTriggered = false;
                    }

                    if (predictedPlayer.ValueRW.ControllerState.LandTriggered)
                    {
                        predictedPlayer.ValueRW.LastLandTick = serverTick;
                        predictedPlayer.ValueRW.ControllerState.LandTriggered = false;
                    }
                }
            }

            foreach (var (transform,
                         predictedPlayer,
                         controllerConsts, modifiers, entity)
                     in SystemAPI
                         .Query<RefRO<LocalTransform>, RefRW<PredictedPlayerGhost>,
                             RefRO<PredictedPlayerControllerConsts>,
                             RefRO<Cards.PlayerModifierStacks>>()
                         .WithAll<Simulate, PlayerControllerLink, GhostGameObjectLink>()
                         .WithNone<GhostGameObjectDeferredActivation>()
                         .WithEntityAccess())
            {
                if (predictedPlayer.ValueRO.CurrentHealth <= 0f) continue;
                var controllerLink = SystemAPI.ManagedAPI.GetComponent<PlayerControllerLink>(entity);
                var playerGhost = controllerLink.Controller.GetComponent<PlayerGhost>();
                var playerEffects = Cards.PlayerEffectResolver.Resolve(in modifiers.ValueRO,
                    WeaponManager.Instance?.CardModifierCatalog);
                bool wasFalling = predictedPlayer.ValueRO.ControllerState.MovementType ==
                                  FirstPersonController.MovementType.Falling;
                controllerLink.Controller.ApplySimulationSize(in predictedPlayer.ValueRO);
                if (math.lengthsq(predictedPlayer.ValueRO.AccumulatedMovement) > 0f)
                {
                    controllerLink.Controller.ApplyMovementUpdate(ref predictedPlayer.ValueRW.ControllerState,
                        controllerConsts.ValueRO.ControllerConsts,
                        predictedPlayer.ValueRO.AccumulatedMovement,
                        deltaTime);
                }

                predictedPlayer.ValueRW.AccumulatedMovement = float3.zero;

                TryApplyForwardChargeHit(entity, playerGhost,
                    ref predictedPlayer.ValueRW, serverTick);

                bool isStanding = predictedPlayer.ValueRO.ControllerState.MovementType ==
                                  FirstPersonController.MovementType.Standing;
                bool landedThisUpdate = wasFalling && isStanding;
                bool isLargeWithHeavyFooted = playerEffects.StompStacks > 0 &&
                    predictedPlayer.ValueRO.SizeState == FirstPersonController.LargeSizeState;
                bool canStomp = isLargeWithHeavyFooted &&
                    predictedPlayer.ValueRO.ControllerState.FallHeight > 3f;

                if (landedThisUpdate)
                {
                    // A direct hit can already have dealt stomp damage during this descent.
                    // Forget it immediately on landing so the very next drop can stomp again.
                    bool stompedInAir = m_HeavyFootedTriggeredThisAirborne.Remove(entity);
                    if (canStomp && !stompedInAir)
                    {
                        TryFindHeavyFootedStompTarget(entity, out Entity groundedStompTarget);
                        TriggerHeavyFooted(entity, ghostOwnerLookup[entity].NetworkId,
                            in playerEffects, serverTick, groundedStompTarget);
                    }

                    if (canStomp || (isLargeWithHeavyFooted && stompedInAir))
                        PlayHeavyFootedLanding(controllerLink.Controller,
                            predictedPlayer.ValueRO.ControllerState.GroundNormal,
                            playerEffects.StompRadius * GetSizeOutputMultiplier(entity));
                }
                else if (isStanding)
                {
                    m_HeavyFootedTriggeredThisAirborne.Remove(entity);
                }
                else if (wasFalling && canStomp && !m_HeavyFootedTriggeredThisAirborne.Contains(entity) &&
                         TryFindHeavyFootedStompTarget(entity, out Entity stompTarget))
                {
                    TriggerHeavyFooted(entity, ghostOwnerLookup[entity].NetworkId,
                        in playerEffects, serverTick, stompTarget);
                    m_HeavyFootedTriggeredThisAirborne.Add(entity);
                }
            }

            bool checkForPredictionErrors = PlayerPredictionSystem.CheckForPredictionErrors.IsEnabled;

            foreach (var (transform, predictedPlayer, controllerConsts, entity)
                     in SystemAPI
                         .Query<RefRW<LocalTransform>, RefRW<PredictedPlayerGhost>,
                             RefRO<PredictedPlayerControllerConsts>>()
                         .WithAll<Simulate, PlayerControllerLink, GhostGameObjectLink>()
                         .WithEntityAccess())
            {
                if (predictedPlayer.ValueRO.CurrentHealth <= 0f) continue;
                transform.ValueRW.Position = predictedPlayer.ValueRO.ControllerState.CurrentPosition;
                transform.ValueRW.Rotation = predictedPlayer.ValueRO.ControllerState.CurrentRotation;
                MoveMirrorImages(entity, transform.ValueRO.Position);

                var controllerLink = SystemAPI.ManagedAPI.GetComponent<PlayerControllerLink>(entity);
                controllerLink.Controller.GetCurrentHitboxCapsule(
                    (Vector3)predictedPlayer.ValueRO.ControllerState.CurrentPosition,
                    (Quaternion)predictedPlayer.ValueRO.ControllerState.CurrentRotation,
                    out Vector3 hitboxPoint0,
                    out Vector3 hitboxPoint1,
                    out float hitboxRadius);
                if (!m_LagCompensatedHitboxes.TryGetValue(entity, out var hitboxHistory))
                {
                    hitboxHistory = new LagCompensatedHitboxHistory();
                    m_LagCompensatedHitboxes.Add(entity, hitboxHistory);
                }

                hitboxHistory.Add(new LagCompensatedHitbox
                {
                    Tick = serverTick,
                    Point0 = hitboxPoint0,
                    Point1 = hitboxPoint1,
                    Radius = hitboxRadius
                });

                if (checkForPredictionErrors)
                {
                    if (MovementHistory.TryGetTick(serverTick, out var pos, out var rot))
                    {
                        // compare our calculation with the recorded
                        Debug.Assert(PlayerMovementHistory.HistoryMatches(pos,
                                rot,
                                predictedPlayer.ValueRO.ControllerState.CurrentPosition,
                                predictedPlayer.ValueRO.ControllerState.CurrentRotation),
                            $"[ServerPlayerMovementSystem] Mispredict detected at tick {serverTick} predicted pos {predictedPlayer.ValueRO.ControllerState.CurrentPosition} recorded {(float3)pos}");
                    }
                    else
                    {
                        // this is the first time we've processed this tick
                        // let's add our result
                        MovementHistory.Add(serverTick, predictedPlayer.ValueRO.ControllerState.CurrentPosition,
                            predictedPlayer.ValueRO.ControllerState.CurrentRotation);
                    }
                }
            }

            ecb.Playback(EntityManager);
            ecb.Dispose();

            s_PlayerMovementActive = false;
        }

        private bool TryGetClosestHitscanCollision(Vector3 origin, Vector3 direction, float range,
            int shooterNetworkId, uint rewindTick, int wallPenetrations,
            out ShotCollision collision, float shieldDamage, float wallDamageRetention = 1f,
            float3 damageFalloff = default)
        {
            int hitCount = UnityEngine.Physics.RaycastNonAlloc(
                origin,
                direction,
                m_HitscanCastResults,
                range,
                s_ShootableLayerMask,
                QueryTriggerInteraction.Ignore);

            float closestPlayerDistance = float.MaxValue;
            collision = default;
            bool foundPlayer = false;

            foreach (var pair in m_LagCompensatedHitboxes)
            {
                Entity targetEntity = pair.Key;
                if (!EntityManager.Exists(targetEntity) ||
                    !ghostOwnerLookup.HasComponent(targetEntity) ||
                    !m_PlayerGhostLookup.HasComponent(targetEntity) ||
                    ghostOwnerLookup[targetEntity].NetworkId == shooterNetworkId ||
                    m_PlayerGhostLookup[targetEntity].CurrentHealth <= 0f ||
                    !pair.Value.TryGetAtOrBefore(rewindTick, out var hitbox) ||
                    !RayIntersectsCapsule(origin, direction, hitbox.Point0, hitbox.Point1,
                        hitbox.Radius, out float distance, out Vector3 normal) ||
                    distance > range || distance >= closestPlayerDistance)
                {
                    continue;
                }

                closestPlayerDistance = distance;
                collision = new ShotCollision
                {
                    PlayerEntity = targetEntity,
                    Collider = null,
                    Point = origin + direction * distance,
                    Normal = normal
                };
                foundPlayer = true;
            }

            int passed = 0;
            float afterDistance = -1f;
            float rangeToTarget = Mathf.Min(range, closestPlayerDistance);
            while (true)
            {
                RaycastHit geometry = default;
                float limit = rangeToTarget;
                for (int i = 0; i < hitCount; i++)
                {
                    var candidate = m_HitscanCastResults[i];
                    if (!candidate.collider || candidate.distance <= afterDistance || candidate.distance > limit ||
                        candidate.collider.GetComponentInParent<PlayerGhost>() != null ||
                        candidate.collider.TryGetComponent<ShieldWallCollider>(out _))
                        continue;

                    geometry = candidate;
                    limit = candidate.distance;
                }

                if (Shelters.Cast(origin, direction, limit, 0f, out var shelter, afterDistance))
                {
                    bool penetrated = passed < wallPenetrations;
                    DamageShelter(in shelter, shieldDamage * Mathf.Pow(wallDamageRetention, passed) *
                        Cards.WeaponModifierResolver.EvaluateDamageFalloff(damageFalloff, shelter.Distance), penetrated);
                    if (penetrated)
                    {
                        passed++;
                        afterDistance = shelter.Distance;
                        continue;
                    }

                    collision = new ShotCollision
                    {
                        Point = shelter.Point, Normal = shelter.Normal,
                        WallsPenetrated = passed, HitShelter = true
                    };
                    return true;
                }

                if (!geometry.collider)
                {
                    collision.WallsPenetrated = passed;
                    return foundPlayer;
                }

                if (passed >= wallPenetrations || !Projectile.IsPierceableMapSurface(geometry.collider, geometry.normal))
                {
                    collision = new ShotCollision
                    {
                        Collider = geometry.collider, Point = geometry.point, Normal = geometry.normal,
                        WallsPenetrated = passed
                    };
                    return true;
                }

                passed++;
                afterDistance = geometry.distance;
            }
        }

        private void UpdateHitscanBloom(float deltaTime)
        {
            if (m_HitscanBloomByPlayer.Count == 0)
            {
                return;
            }

            m_HitscanBloomPlayersScratch.Clear();
            m_HitscanBloomPlayersScratch.AddRange(m_HitscanBloomByPlayer.Keys);
            foreach (int playerId in m_HitscanBloomPlayersScratch)
            {
                var bloom = m_HitscanBloomByPlayer[playerId];
                bloom.AdditionalSpreadDegrees = Mathf.MoveTowards(
                    bloom.AdditionalSpreadDegrees,
                    0f,
                    bloom.RecoveryDegreesPerSecond * deltaTime);

                if (bloom.AdditionalSpreadDegrees <= 0f)
                {
                    m_HitscanBloomByPlayer.Remove(playerId);
                }
                else
                {
                    m_HitscanBloomByPlayer[playerId] = bloom;
                }
            }
        }

        private Vector3 ApplyHitscanBloom(Vector3 forward, WeaponData weaponData,
            int shooterNetworkId, uint serverTick)
        {
            m_HitscanBloomByPlayer.TryGetValue(shooterNetworkId, out var bloom);

            float baseSpread = Mathf.Max(0f, weaponData.HitscanBaseSpreadDegrees);
            float maximumSpread = Mathf.Max(baseSpread,
                weaponData.HitscanMaxSpreadDegrees);
            float spreadDegrees = Mathf.Min(maximumSpread,
                baseSpread + bloom.AdditionalSpreadDegrees);

            bloom.AdditionalSpreadDegrees = Mathf.Min(
                maximumSpread - baseSpread,
                bloom.AdditionalSpreadDegrees +
                Mathf.Max(0f, weaponData.HitscanSpreadPerShotDegrees));
            bloom.RecoveryDegreesPerSecond = Mathf.Max(0f,
                weaponData.HitscanSpreadRecoveryDegreesPerSecond);
            m_HitscanBloomByPlayer[shooterNetworkId] = bloom;

            if (spreadDegrees <= 0f)
            {
                return forward.normalized;
            }

            uint seed = math.hash(new uint2(serverTick,
                unchecked((uint)shooterNetworkId))) | 1u;
            var random = Unity.Mathematics.Random.CreateFromIndex(seed);
            float coneRadius = Mathf.Sqrt(random.NextFloat());
            float angle = Mathf.Deg2Rad * spreadDegrees * coneRadius;
            float azimuth = random.NextFloat(0f, Mathf.PI * 2f);

            Vector3 normalizedForward = forward.normalized;
            Vector3 referenceUp = Mathf.Abs(Vector3.Dot(normalizedForward, Vector3.up)) > 0.99f
                ? Vector3.right
                : Vector3.up;
            Vector3 right = Vector3.Cross(referenceUp, normalizedForward).normalized;
            Vector3 up = Vector3.Cross(normalizedForward, right).normalized;
            Vector3 radialDirection = right * Mathf.Cos(azimuth) + up * Mathf.Sin(azimuth);

            return (normalizedForward * Mathf.Cos(angle) +
                    radialDirection * Mathf.Sin(angle)).normalized;
        }

        private static bool RayIntersectsCapsule(Vector3 origin, Vector3 direction,
            Vector3 point0, Vector3 point1, float radius, out float distance, out Vector3 normal)
        {
            direction.Normalize();
            var capsuleAxis = point1 - point0;
            float axisLengthSq = Vector3.Dot(capsuleAxis, capsuleAxis);
            Vector3 closestAtOrigin = axisLengthSq > Mathf.Epsilon
                ? point0 + capsuleAxis * Mathf.Clamp01(
                    Vector3.Dot(origin - point0, capsuleAxis) / axisLengthSq)
                : point0;

            if ((origin - closestAtOrigin).sqrMagnitude <= radius * radius)
            {
                distance = 0f;
                normal = -direction;
                return true;
            }

            distance = float.MaxValue;
            bool found = false;

            if (axisLengthSq > Mathf.Epsilon)
            {
                var originFromPoint0 = origin - point0;
                float axisDotDirection = Vector3.Dot(capsuleAxis, direction);
                float axisDotOrigin = Vector3.Dot(capsuleAxis, originFromPoint0);
                float directionDotOrigin = Vector3.Dot(direction, originFromPoint0);
                float originLengthSq = Vector3.Dot(originFromPoint0, originFromPoint0);
                float a = axisLengthSq - axisDotDirection * axisDotDirection;
                float b = axisLengthSq * directionDotOrigin -
                          axisDotOrigin * axisDotDirection;
                float c = axisLengthSq * originLengthSq -
                          axisDotOrigin * axisDotOrigin - radius * radius * axisLengthSq;
                float discriminant = b * b - a * c;

                if (Mathf.Abs(a) > Mathf.Epsilon && discriminant >= 0f)
                {
                    float cylinderDistance = (-b - Mathf.Sqrt(discriminant)) / a;
                    float axisPosition = axisDotOrigin + cylinderDistance * axisDotDirection;
                    if (cylinderDistance >= 0f && axisPosition >= 0f &&
                        axisPosition <= axisLengthSq)
                    {
                        distance = cylinderDistance;
                        found = true;
                    }
                }
            }

            if (TryRaySphere(origin, direction, point0, radius, out float capDistance0) &&
                capDistance0 < distance)
            {
                distance = capDistance0;
                found = true;
            }

            if (TryRaySphere(origin, direction, point1, radius, out float capDistance1) &&
                capDistance1 < distance)
            {
                distance = capDistance1;
                found = true;
            }

            if (!found)
            {
                normal = Vector3.zero;
                return false;
            }

            var hitPoint = origin + direction * distance;
            Vector3 closestOnAxis = axisLengthSq > Mathf.Epsilon
                ? point0 + capsuleAxis * Mathf.Clamp01(
                    Vector3.Dot(hitPoint - point0, capsuleAxis) / axisLengthSq)
                : point0;
            normal = (hitPoint - closestOnAxis).normalized;
            if (normal.sqrMagnitude <= Mathf.Epsilon)
            {
                normal = -direction;
            }

            return true;
        }

        private static bool TryRaySphere(Vector3 origin, Vector3 direction, Vector3 center,
            float radius, out float distance)
        {
            var offset = origin - center;
            float projected = Vector3.Dot(offset, direction);
            float discriminant = projected * projected -
                                 (Vector3.Dot(offset, offset) - radius * radius);
            if (discriminant < 0f)
            {
                distance = 0f;
                return false;
            }

            distance = -projected - Mathf.Sqrt(discriminant);
            return distance >= 0f;
        }

        private static bool IsHealthLethal(float previous, float current)
        {
            return previous > 0f && current <= 0f;
        }

        private void UpdateSecondChanceRoundState()
        {
            int currentRound = LeaderboardManager.ServerInstance?.CurrentRound ?? 0;
            if (currentRound == m_SecondChanceRound)
            {
                return;
            }

            m_SecondChanceRound = currentRound;
            m_SecondChanceUsesConsumed.Clear();
            m_SecondChanceInvulnerabilityTimers.Clear();
        }

        private void TryTriggerConservationOfMass(Entity sourceEntity,
            int sourceNetworkId, in Cards.PlayerEffectValues effects, uint hitTick)
        {
            if (effects.ShockwaveStacks <= 0 ||
                m_ConservationCooldownTimers.ContainsKey(sourceNetworkId) ||
                !m_PlayerGhostLookup.HasComponent(sourceEntity))
            {
                return;
            }

            // The trigger already requires shrinking. Applying the small-form output
            // multiplier here would shrink the configured radius, force, and damage too.
            float radius = effects.ShockwaveRadius;
            float force = effects.ShockwaveForce;
            float damage = effects.ShockwaveDamage;
            float cooldown = Mathf.Max(0.01f, effects.ShockwaveCooldown);
            m_ConservationCooldownTimers[sourceNetworkId] = cooldown;
            var origin = m_PlayerGhostLookup[sourceEntity].ControllerState.CurrentPosition;
            VisualEffectManager.ServerInstance?.Server_RequestCameraBlast(origin, radius);
            ApplyRadialCardImpulse(sourceEntity, sourceNetworkId,
                origin, radius, force, radius, damage, hitTick);
        }

        private void TryApplyForwardChargeHit(Entity sourceEntity,
            PlayerGhost sourceGhost, ref PredictedPlayerGhost sourcePlayer,
            uint hitTick)
        {
            if (sourceGhost == null ||
                (UtilityAbility)sourcePlayer.ActiveUtilityAbility !=
                    UtilityAbility.ForwardCharge ||
                sourcePlayer.UtilityEffectTimeRemaining <= 0f ||
                sourcePlayer.SizeState != FirstPersonController.LargeSizeState ||
                !ghostOwnerLookup.HasComponent(sourceEntity) ||
                !EntityManager.HasComponent<PlayerControllerLink>(sourceEntity))
            {
                return;
            }

            int sourceNetworkId = ghostOwnerLookup[sourceEntity].NetworkId;
            if (!m_ChargeActivationTicks.TryGetValue(sourceNetworkId,
                    out uint activationTick) ||
                activationTick != sourcePlayer.LastUtilityAbilityTick)
            {
                m_ChargeActivationTicks[sourceNetworkId] =
                    sourcePlayer.LastUtilityAbilityTick;
                if (!m_ChargeHitTargets.TryGetValue(sourceNetworkId,
                        out var resetTargets))
                {
                    resetTargets = new HashSet<int>();
                    m_ChargeHitTargets[sourceNetworkId] = resetTargets;
                }
                resetTargets.Clear();
            }

            HashSet<int> hitTargets = m_ChargeHitTargets[sourceNetworkId];
            var sourceController = EntityManager
                .GetComponentObject<PlayerControllerLink>(sourceEntity)?.Controller;
            if (sourceController == null)
            {
                return;
            }

            sourceController.GetCurrentHitboxCapsule(
                sourcePlayer.ControllerState.CurrentPosition,
                sourcePlayer.ControllerState.CurrentRotation,
                out Vector3 sourcePoint0, out Vector3 sourcePoint1,
                out float sourceRadius);
            Vector3 sourceCentre = (sourcePoint0 + sourcePoint1) * 0.5f;
            float3 forward = math.mul(sourcePlayer.ControllerState.CurrentRotation,
                new float3(0f, 0f, 1f));
            forward.y = 0f;
            forward = math.normalizesafe(forward, new float3(0f, 0f, 1f));

            foreach (var pair in m_PlayerEntitiesByNetworkId)
            {
                int targetNetworkId = pair.Key;
                Entity targetEntity = pair.Value;
                if (targetEntity == sourceEntity ||
                    hitTargets.Contains(targetNetworkId) ||
                    !m_PlayerGhostLookup.HasComponent(targetEntity) ||
                    m_PlayerGhostLookup[targetEntity].CurrentHealth <= 0f ||
                    !EntityManager.HasComponent<PlayerControllerLink>(targetEntity))
                {
                    continue;
                }

                var targetController = EntityManager
                    .GetComponentObject<PlayerControllerLink>(targetEntity)?.Controller;
                if (targetController == null)
                {
                    continue;
                }

                PredictedPlayerGhost targetPlayer = m_PlayerGhostLookup[targetEntity];
                targetController.GetCurrentHitboxCapsule(
                    targetPlayer.ControllerState.CurrentPosition,
                    targetPlayer.ControllerState.CurrentRotation,
                    out Vector3 targetPoint0, out Vector3 targetPoint1,
                    out float targetRadius);
                Vector3 targetCentre = (targetPoint0 + targetPoint1) * 0.5f;
                Vector3 horizontalOffset = targetCentre - sourceCentre;
                horizontalOffset.y = 0f;
                float horizontalDistance = horizontalOffset.magnitude;
                float contactDistance = sourceRadius + targetRadius + 0.15f;
                float sourceBottom = Mathf.Min(sourcePoint0.y, sourcePoint1.y) -
                                     sourceRadius;
                float sourceTop = Mathf.Max(sourcePoint0.y, sourcePoint1.y) +
                                  sourceRadius;
                float targetBottom = Mathf.Min(targetPoint0.y, targetPoint1.y) -
                                     targetRadius;
                float targetTop = Mathf.Max(targetPoint0.y, targetPoint1.y) +
                                  targetRadius;
                if (horizontalDistance > contactDistance ||
                    sourceTop < targetBottom || targetTop < sourceBottom)
                {
                    continue;
                }

                float3 away = horizontalDistance > 0.001f
                    ? (float3)(horizontalOffset / horizontalDistance)
                    : forward;
                if (math.dot(forward, away) < sourceGhost.ForwardChargeFrontDot)
                {
                    continue;
                }

                hitTargets.Add(targetNetworkId);
                ApplyIncomingWeaponDamage(targetEntity, sourceNetworkId,
                    -sourceGhost.ForwardChargeDamage, PlayerResizeEffect.None, 0f,
                    0f, 0f, 0f, 0f, 0f, hitTick,
                    m_PlayerGhostLookup, ghostOwnerLookup);

                var target = m_PlayerGhostLookup.GetRefRW(targetEntity);
                target.ValueRW.RecoilVelocity += away *
                    sourceGhost.ForwardChargePushForce +
                    new float3(0f, sourceGhost.ForwardChargeUpForce, 0f);
                target.ValueRW.ControllerState.PreviousMovementType =
                    target.ValueRO.ControllerState.MovementType;
                target.ValueRW.ControllerState.MovementType =
                    FirstPersonController.MovementType.Jumping;
                target.ValueRW.ControllerState.JumpFallSpeed = Mathf.Max(
                    target.ValueRO.ControllerState.JumpFallSpeed,
                    sourceGhost.ForwardChargeUpForce);
                target.ValueRW.AccumulatedMovement += away * 0.2f +
                    new float3(0f, 0.2f, 0f);
            }
        }

        private static void PlayHeavyFootedLanding(FirstPersonController controller, Vector3 normal,
            float radius)
        {
            var vfxManager = VisualEffectManager.ServerInstance;
            if (vfxManager == null)
                return;

            var bounds = controller.CharacterController.bounds;
            Vector3 feet = new(bounds.center.x, bounds.min.y, bounds.center.z);
            if (UnityEngine.Physics.Raycast(feet + Vector3.up * 0.25f, Vector3.down, out var ground,
                    0.85f, HeavyFootedImpact.GroundMask, QueryTriggerInteraction.Ignore))
            {
                feet = ground.point;
                normal = ground.normal;
            }

            vfxManager.Server_RequestHeavyFootedImpact(feet, normal, radius);
        }

        private void TriggerHeavyFooted(Entity sourceEntity, int sourceNetworkId,
            in Cards.PlayerEffectValues effects, uint hitTick, Entity directStompTarget)
        {
            if (effects.StompStacks <= 0 || !m_PlayerGhostLookup.HasComponent(sourceEntity))
            {
                return;
            }

            float sizeOutputMultiplier = GetSizeOutputMultiplier(sourceEntity);
            float radius = effects.StompRadius * sizeOutputMultiplier;
            float damageRadius = effects.StompDamageRadius * sizeOutputMultiplier;
            float damage = effects.StompDamage * sizeOutputMultiplier;
            float force = 8f * effects.StompStacks * sizeOutputMultiplier;
            ApplyRadialCardImpulse(sourceEntity, sourceNetworkId,
                m_PlayerGhostLookup[sourceEntity].ControllerState.CurrentPosition,
                radius, force, damageRadius, damage, hitTick);

            // Vertically stacked player centres can be farther apart than the
            // one-metre damage radius even when their capsules are touching.
            // Guarantee that the player directly landed on receives the stomp.
            if (directStompTarget != Entity.Null &&
                m_PlayerGhostLookup.HasComponent(directStompTarget) &&
                ghostOwnerLookup.HasComponent(directStompTarget))
            {
                float3 offset = m_PlayerGhostLookup[directStompTarget]
                    .ControllerState.CurrentPosition -
                    m_PlayerGhostLookup[sourceEntity]
                        .ControllerState.CurrentPosition;
                if (math.length(offset) > damageRadius)
                {
                    ApplyIncomingWeaponDamage(directStompTarget, sourceNetworkId,
                        -damage, PlayerResizeEffect.None, 0f,
                        0f, 0f, 0f, 0f, 0f, hitTick,
                        m_PlayerGhostLookup, ghostOwnerLookup);
                }
            }
        }

        private bool TryFindHeavyFootedStompTarget(Entity sourceEntity,
            out Entity stompTarget)
        {
            stompTarget = Entity.Null;
            if (!m_PlayerGhostLookup.HasComponent(sourceEntity) ||
                !EntityManager.HasComponent<PlayerControllerLink>(sourceEntity))
            {
                return false;
            }

            var sourcePlayer = m_PlayerGhostLookup[sourceEntity];
            var sourceController = EntityManager
                .GetComponentObject<PlayerControllerLink>(sourceEntity)?.Controller;
            if (sourceController == null)
            {
                return false;
            }

            sourceController.GetCurrentHitboxCapsule(
                sourcePlayer.ControllerState.CurrentPosition,
                sourcePlayer.ControllerState.CurrentRotation,
                out Vector3 sourcePoint0, out Vector3 sourcePoint1,
                out float sourceRadius);
            Vector3 sourceCentre = (sourcePoint0 + sourcePoint1) * 0.5f;
            float sourceBottom = Mathf.Min(sourcePoint0.y, sourcePoint1.y) -
                                 sourceRadius;
            float closestHorizontalDistanceSq = float.MaxValue;

            foreach (var pair in m_PlayerEntitiesByNetworkId)
            {
                Entity targetEntity = pair.Value;
                if (targetEntity == sourceEntity ||
                    !m_PlayerGhostLookup.HasComponent(targetEntity) ||
                    m_PlayerGhostLookup[targetEntity].CurrentHealth <= 0f ||
                    !EntityManager.HasComponent<PlayerControllerLink>(targetEntity))
                {
                    continue;
                }

                var targetPlayer = m_PlayerGhostLookup[targetEntity];
                var targetController = EntityManager
                    .GetComponentObject<PlayerControllerLink>(targetEntity)?.Controller;
                if (targetController == null)
                {
                    continue;
                }

                targetController.GetCurrentHitboxCapsule(
                    targetPlayer.ControllerState.CurrentPosition,
                    targetPlayer.ControllerState.CurrentRotation,
                    out Vector3 targetPoint0, out Vector3 targetPoint1,
                    out float targetRadius);
                Vector3 targetCentre = (targetPoint0 + targetPoint1) * 0.5f;
                float targetTop = Mathf.Max(targetPoint0.y, targetPoint1.y) +
                                  targetRadius;
                float verticalGap = sourceBottom - targetTop;
                float maximumPenetration = sourceRadius + targetRadius;
                if (verticalGap < -maximumPenetration || verticalGap > 0.45f)
                {
                    continue;
                }

                Vector2 horizontalOffset = new(
                    sourceCentre.x - targetCentre.x,
                    sourceCentre.z - targetCentre.z);
                float horizontalDistanceSq = horizontalOffset.sqrMagnitude;
                float contactRadius = sourceRadius + targetRadius;
                if (horizontalDistanceSq > contactRadius * contactRadius ||
                    horizontalDistanceSq >= closestHorizontalDistanceSq)
                {
                    continue;
                }

                closestHorizontalDistanceSq = horizontalDistanceSq;
                stompTarget = targetEntity;
            }

            return stompTarget != Entity.Null;
        }

        private float GetSizeOutputMultiplier(Entity sourceEntity)
        {
            if (!m_PlayerGhostLookup.HasComponent(sourceEntity))
            {
                return 1f;
            }

            PredictedPlayerGhost sourcePlayer = m_PlayerGhostLookup[sourceEntity];
            if (EntityManager.HasComponent<PlayerControllerLink>(sourceEntity))
            {
                var controllerLink = EntityManager
                    .GetComponentObject<PlayerControllerLink>(sourceEntity);
                if (controllerLink?.Controller != null)
                {
                    return controllerLink.Controller.GetSizeOutputMultiplier(
                        in sourcePlayer);
                }
            }

            return sourcePlayer.SizeState switch
            {
                FirstPersonController.SmallSizeState => 0.2f,
                FirstPersonController.LargeSizeState => 2f,
                _ => 1f
            };
        }

        private void ApplyRadialCardImpulse(Entity sourceEntity, int sourceNetworkId,
            float3 origin, float radius, float force, float damageRadius,
            float damage, uint hitTick)
        {
            foreach (var pair in m_PlayerEntitiesByNetworkId)
            {
                Entity targetEntity = pair.Value;
                if (targetEntity == sourceEntity ||
                    !m_PlayerGhostLookup.HasComponent(targetEntity) ||
                    !ghostOwnerLookup.HasComponent(targetEntity))
                {
                    continue;
                }

                var target = m_PlayerGhostLookup.GetRefRW(targetEntity);
                if (target.ValueRO.CurrentHealth <= 0f)
                {
                    continue;
                }
                float3 offset = target.ValueRO.ControllerState.CurrentPosition - origin;
                float distance = math.length(offset);
                if (distance > radius)
                {
                    continue;
                }

                float3 direction = math.normalizesafe(offset,
                    new float3(0f, 1f, 0f));
                direction.y = Mathf.Max(0.35f, direction.y);
                direction = math.normalize(direction);
                target.ValueRW.RecoilVelocity += direction * force;
                if (target.ValueRO.ControllerState.MovementType ==
                    FirstPersonController.MovementType.Standing)
                {
                    target.ValueRW.ControllerState.PreviousMovementType =
                        FirstPersonController.MovementType.Standing;
                    target.ValueRW.ControllerState.MovementType =
                        FirstPersonController.MovementType.Jumping;
                    target.ValueRW.ControllerState.JumpFallSpeed =
                        Mathf.Max(2f, direction.y * force);
                }

                // Apply a small immediate pop so a grounded capsule clears the
                // ground probe before the remaining recoil is integrated.
                target.ValueRW.AccumulatedMovement += direction *
                    Mathf.Min(0.35f, force * 0.04f);

                if (damage > 0f && distance <= damageRadius)
                {
                    ApplyIncomingWeaponDamage(targetEntity, sourceNetworkId,
                        -damage, PlayerResizeEffect.None, 0f,
                        0f, 0f, 0f, 0f, 0f, hitTick,
                        m_PlayerGhostLookup, ghostOwnerLookup);
                }
            }
        }

        private bool TryActivateSecondChance(Entity playerEntity, int playerNetworkId,
            ref PredictedPlayerGhost player)
        {
            Cards.PlayerModifierStacks modifiers =
                EntityManager.HasComponent<Cards.PlayerModifierStacks>(playerEntity)
                    ? EntityManager.GetComponentData<Cards.PlayerModifierStacks>(playerEntity)
                    : default;
            var playerEffects = Cards.PlayerEffectResolver.Resolve(in modifiers,
                WeaponManager.Instance?.CardModifierCatalog);
            int maximumUses = playerEffects.LethalHitUses;
            int consumedUses = m_SecondChanceUsesConsumed.TryGetValue(
                playerNetworkId, out int existingUses)
                ? existingUses
                : 0;
            if (maximumUses <= consumedUses)
            {
                return false;
            }

            m_SecondChanceUsesConsumed[playerNetworkId] = consumedUses + 1;
            float protectionDuration = playerEffects.LethalHitProtectionSeconds;
            if (protectionDuration > 0f)
            {
                m_SecondChanceInvulnerabilityTimers[playerNetworkId] =
                    protectionDuration;
            }

            float baseMultiplier = player.BaseHealthMultiplier > 0f ? player.BaseHealthMultiplier : 1f;
            float smallMaximumHealth = 30f * baseMultiplier;
            if (EntityManager.HasComponent<PlayerControllerLink>(playerEntity))
            {
                var controllerLink =
                    EntityManager.GetComponentObject<PlayerControllerLink>(playerEntity);
                if (controllerLink?.Controller != null)
                {
                    smallMaximumHealth = controllerLink.Controller
                        .GetMaximumHealthForSizeState(
                            FirstPersonController.SmallSizeState, in modifiers, baseMultiplier);
                }
            }

            player.SizeState = FirstPersonController.SmallSizeState;
            player.MaxHealth = Mathf.Max(1f, smallMaximumHealth);
            player.CurrentHealth = 1f;
            player.ControllerState.IsManualShrinkActive = true;
            player.ControllerState.IsForcedFullSize = false;
            Debug.Log($"[Server] Second Chance saved player {playerNetworkId}; " +
                      $"{maximumUses - consumedUses - 1} use(s) remain this round.");
            return true;
        }

        private void RemoveBleedEffects(Entity target)
        {
            for (int i = m_BleedEffects.Count - 1; i >= 0; i--)
            {
                if (m_BleedEffects[i].Target == target)
                {
                    m_BleedEffects.RemoveAt(i);
                }
            }
        }


        private void TryActivateReflect(Entity playerEntity,
            ref PredictedPlayerGhost predictedPlayer)
        {
            if (predictedPlayer.CurrentHealth <= 0f ||
                !ghostOwnerLookup.HasComponent(playerEntity))
            {
                return;
            }

            int playerNetworkId = ghostOwnerLookup[playerEntity].NetworkId;
            if (m_ReflectActiveTimers.ContainsKey(playerNetworkId) ||
                predictedPlayer.ReflectCharges <= 0)
            {
                return;
            }

            float reflectDuration = 0.25f;
            float reflectCooldown = 15f;
            if (EntityManager.HasComponent<PlayerControllerLink>(playerEntity))
            {
                var controllerLink = EntityManager.GetComponentObject<PlayerControllerLink>(playerEntity);
                if (controllerLink?.Controller != null)
                {
                    reflectDuration = controllerLink.Controller.ReflectDuration;
                    reflectCooldown = controllerLink.Controller.ReflectCooldown;
                }
            }

            var effects = EntityManager.HasComponent<Cards.PlayerModifierStacks>(playerEntity)
                ? Cards.PlayerEffectResolver.Resolve(EntityManager.GetComponentData<Cards.PlayerModifierStacks>(playerEntity),
                    WeaponManager.Instance?.CardModifierCatalog)
                : default;

            reflectCooldown = Mathf.Max(reflectCooldown, effects.BubbleShield.Cooldown, effects.ShieldWall.Cooldown);
            reflectDuration *= Mathf.Max(0.1f, 1f - effects.BubbleShield.ReflectReduction - effects.ShieldWall.ReflectReduction);

            if (effects.HasDeployableShield)
            {
                Vector3 feet = predictedPlayer.ControllerState.CurrentPosition;
                if (EntityManager.HasComponent<PlayerControllerLink>(playerEntity))
                {
                    var controller = EntityManager.GetComponentObject<PlayerControllerLink>(playerEntity)?.Controller;
                    if (controller?.CharacterController != null)
                    {
                        var bounds = controller.CharacterController.bounds;
                        feet = new Vector3(bounds.center.x, bounds.min.y, bounds.center.z);
                    }
                }

                Vector3 forward = math.mul(predictedPlayer.ControllerState.CurrentRotation, new float3(0f, 0f, 1f));
                forward.y = 0f;
                Shelters.Deploy(playerNetworkId, feet,
                    forward.sqrMagnitude > 0.001f ? forward.normalized : Vector3.forward, in effects, PublishShelter);
            }

            m_ReflectActiveTimers[playerNetworkId] = reflectDuration;
            m_ReflectSizeMultipliers[playerNetworkId] =
                GetSizeOutputMultiplier(playerEntity);
            predictedPlayer.ReflectCharges = Mathf.Max(0,
                predictedPlayer.ReflectCharges - 1);
            if (predictedPlayer.ReflectCharges < predictedPlayer.MaxReflectCharges &&
                predictedPlayer.ReflectCooldownTimeRemaining <= 0f)
            {
                predictedPlayer.ReflectCooldownTimeRemaining = reflectCooldown;
            }
            predictedPlayer.ReflectShieldTimeRemaining = reflectDuration;
            predictedPlayer.ReflectCooldownDuration = reflectCooldown;
            SpawnMirrorImages(playerEntity, playerNetworkId);
        }

        private void SpawnMirrorImages(Entity owner, int networkId)
        {
            if (!EntityManager.HasComponent<Cards.PlayerModifierStacks>(owner) ||
                !EntityManager.HasComponent<PlayerControllerLink>(owner))
                return;

            var modifiers = EntityManager.GetComponentData<Cards.PlayerModifierStacks>(owner);
            var effects = Cards.PlayerEffectResolver.Resolve(in modifiers, WeaponManager.Instance?.CardModifierCatalog);
            var vfx = VisualEffectManager.ServerInstance;
            var capsule = EntityManager.GetComponentObject<PlayerControllerLink>(owner)?.Controller?.CharacterController;
            int count = Mathf.Min(MaxMirrorImages, effects.ShieldDecoys);
            if (count <= 0 || effects.DecoyDuration <= 0f || !capsule || vfx == null)
                return;

            var bounds = capsule.bounds;
            Vector3 centre = bounds.center;
            Vector3 feet = new(centre.x, bounds.min.y, centre.z);
            float radius = Mathf.Max(0.16f, Mathf.Min(bounds.extents.x, bounds.extents.z));
            int groundMask = HeavyFootedImpact.GroundMask;
            int occupiedSlots = 0;
            foreach (var live in m_MirrorImages)
                if (live.Owner == owner) occupiedSlots |= 1 << live.Slot;

            // Search alternate angles so a wall on one side does not suppress a replica.
            const float goldenAngle = 2.399963f;
            for (int i = 0, spawned = 0; i < 16 && spawned < count && occupiedSlots != 0xff; i++)
            {
                float angle = 1.05f + i * goldenAngle;
                Vector3 direction = new(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
                float spacing = Mathf.Max(0.85f, radius * 3f);
                if (UnityEngine.Physics.Raycast(centre, direction, spacing + radius, groundMask,
                        QueryTriggerInteraction.Ignore))
                    continue;

                Vector3 spawnFeet = feet + direction * spacing;
                if (!UnityEngine.Physics.Raycast(spawnFeet + Vector3.up * 0.5f, Vector3.down,
                        out var surface, 1.15f, groundMask, QueryTriggerInteraction.Ignore) || surface.normal.y < 0.55f)
                    continue;

                float height = bounds.size.y;
                Vector3 bottom = surface.point + Vector3.up * (radius + 0.06f);
                Vector3 top = surface.point + Vector3.up * Mathf.Max(radius + 0.06f, height - radius);
                if (UnityEngine.Physics.CheckCapsule(bottom, top, radius, groundMask, QueryTriggerInteraction.Ignore))
                    continue;

                Vector3 target = surface.point + Vector3.up * bounds.extents.y;
                if (m_MirrorImages.Exists(other => (other.Centre - target).sqrMagnitude < radius * radius * 4f))
                    continue;

                int slot = 0;
                while ((occupiedSlots & (1 << slot)) != 0) slot++;
                occupiedSlots |= 1 << slot;
                spawned++;
                m_MirrorImages.Add(new MirrorImage { Owner = owner, NetworkId = networkId, Slot = slot,
                    Centre = target, LastPublishedCentre = target,
                    OwnerPosition = EntityManager.GetComponentData<PredictedPlayerGhost>(owner).ControllerState.CurrentPosition,
                    Height = height, Radius = radius, ExpiresAt = UnityEngine.Time.time + effects.DecoyDuration });
                vfx.Server_RequestMirrorImage(new ClientMirrorImageRpc { OwnerNetworkId = networkId,
                    Slot = slot, Position = surface.point, Duration = effects.DecoyDuration });
            }
        }

        private void MoveMirrorImages(Entity owner, Vector3 position)
        {
            int mask = HeavyFootedImpact.GroundMask;
            float now = UnityEngine.Time.time;
            for (int i = 0; i < m_MirrorImages.Count; i++)
            {
                var image = m_MirrorImages[i];
                if (image.Owner != owner)
                    continue;

                Vector3 displacement = position - image.OwnerPosition;
                image.OwnerPosition = position;
                displacement.y = 0f;
                if (displacement.sqrMagnitude < 1f && displacement.sqrMagnitude > 0.000001f)
                {
                    Vector3 feet = image.Centre - Vector3.up * (image.Height * 0.5f);
                    Vector3 bottom = feet + Vector3.up * (image.Radius + 0.06f);
                    Vector3 top = feet + Vector3.up * Mathf.Max(image.Radius + 0.06f, image.Height - image.Radius);
                    float distance = displacement.magnitude;
                    Vector3 direction = displacement / distance;
                    if (UnityEngine.Physics.CapsuleCast(bottom, top, image.Radius, direction, out var hit,
                            distance, mask, QueryTriggerInteraction.Ignore))
                        distance = Mathf.Max(0f, hit.distance - 0.02f);

                    Vector3 nextFeet = feet + direction * distance;
                    if (UnityEngine.Physics.Raycast(nextFeet + Vector3.up * 0.35f, Vector3.down,
                            out var ground, 0.85f, mask, QueryTriggerInteraction.Ignore) && ground.normal.y >= 0.55f)
                        image.Centre = ground.point + Vector3.up * (image.Height * 0.5f);
                }

                if (now >= image.NextPublish && (image.Centre - image.LastPublishedCentre).sqrMagnitude > 0.0001f)
                {
                    image.NextPublish = now + 0.1f;
                    image.LastPublishedCentre = image.Centre;
                    VisualEffectManager.ServerInstance?.Server_RequestMirrorImage(new ClientMirrorImageRpc
                    {
                        OwnerNetworkId = image.NetworkId, Slot = image.Slot,
                        Position = image.Centre - Vector3.up * (image.Height * 0.5f),
                        Duration = -1f
                    });
                }
                m_MirrorImages[i] = image;
            }
        }

        private bool IsMirrorImageActive(in MirrorImage image) => UnityEngine.Time.time < image.ExpiresAt &&
            EntityManager.Exists(image.Owner) && EntityManager.HasComponent<PredictedPlayerGhost>(image.Owner) &&
            EntityManager.GetComponentData<PredictedPlayerGhost>(image.Owner).CurrentHealth > 0f;

        private void CastMirrorProjectiles(Entity owner, in ProjectileSpawnData shot,
            Vector3 ownerAim, Vector3 ownerPelletDirection, WeaponData weapon,
            uint tick, ref NativeList<ProjectileSpawnData> projectiles)
        {
            foreach (var image in m_MirrorImages)
            {
                if (image.Owner != owner || !IsMirrorImageActive(in image) ||
                    !TryFindOpponentAimPoint(image.NetworkId, image.Centre,
                        Mathf.Max(100f, weapon.GuidedTargetRange), null, out var target, out _))
                    continue;

                Vector3 direction = (target - image.Centre).normalized;
                if (direction.sqrMagnitude < 0.001f)
                    continue;

                var replica = shot;
                replica.Position = image.Centre + direction * Mathf.Min(image.Radius, 0.32f);
                Vector3 launchDirection = ProjectileShotBuilder.ResolveLaunchDirection(replica.Position, target,
                    direction, Mathf.Max(0f, -shot.TrajectoryAcceleration.y));
                launchDirection = Quaternion.FromToRotation(ownerAim, launchDirection) * ownerPelletDirection;
                replica.Rotation = Quaternion.LookRotation(launchDirection);
                replica.TargetPosition = target;
                replica.PelletIndex += (image.Slot + 1) * 1024;
                replica.TracksAim = 0;
                replica.HasHomingTarget = replica.IsHoming;
                replica.TrajectoryOrigin = replica.Position;
                replica.TrajectoryInitialVelocity = (float3)launchDirection * math.length(shot.TrajectoryInitialVelocity);
                replica.TrajectoryStartTick = tick;
                projectiles.Add(replica);
                if (shot.PelletIndex == 0)
                    RequestMirrorCast(in image, target, shot.WeaponId);
            }
        }

        private void CastMirrorHitscan(Entity owner, int networkId, uint weaponId, WeaponData weapon,
            float damage, Vector3 ownerAim, Vector3 ownerPelletDirection, int pelletIndex, uint tick, float3 damageFalloff)
        {
            foreach (var image in m_MirrorImages)
            {
                if (image.Owner != owner || !IsMirrorImageActive(in image) ||
                    !TryFindOpponentAimPoint(networkId, image.Centre, weapon.HitscanRange,
                        null, out var target, out _))
                    continue;

                if (pelletIndex == 0)
                    RequestMirrorCast(in image, target, weaponId);
                Vector3 direction = Quaternion.FromToRotation(ownerAim, (target - image.Centre).normalized) * ownerPelletDirection;
                if (TryGetClosestHitscanCollision(image.Centre, direction, weapon.HitscanRange, networkId, tick,
                        0, out var hit, damage, damageFalloff: damageFalloff) && hit.PlayerEntity != Entity.Null)
                    ApplyIncomingWeaponDamage(hit.PlayerEntity, networkId,
                        damage * Cards.WeaponModifierResolver.EvaluateDamageFalloff(damageFalloff, Vector3.Distance(image.Centre, hit.Point)), weapon.ResizeEffect,
                        weapon.ResizeEffectDuration, 0f, 0f, 0f, 0f, 0f, tick, m_PlayerGhostLookup, ghostOwnerLookup);
            }
        }

        private static void RequestMirrorCast(in MirrorImage image, Vector3 target, uint weaponId) =>
            VisualEffectManager.ServerInstance?.Server_RequestMirrorImage(new ClientMirrorImageRpc
            { OwnerNetworkId = image.NetworkId, Slot = image.Slot, Position = target, WeaponId = weaponId });

        private void UpdateReflectChargeTimers(float deltaTime)
        {
            foreach (var (player, modifiers) in
                     SystemAPI.Query<RefRW<PredictedPlayerGhost>,
                         RefRO<Cards.PlayerModifierStacks>>().WithAll<Simulate>())
            {
                int desiredMaximum = 1 + Cards.PlayerEffectResolver.Resolve(in modifiers.ValueRO,
                    WeaponManager.Instance?.CardModifierCatalog).ExtraReflectCharges;
                if (player.ValueRO.MaxReflectCharges <= 0)
                {
                    player.ValueRW.MaxReflectCharges = desiredMaximum;
                    player.ValueRW.ReflectCharges = desiredMaximum;
                }

                int maximum = Mathf.Max(1, desiredMaximum);
                int charges = Mathf.Clamp(player.ValueRO.ReflectCharges, 0, maximum);
                player.ValueRW.MaxReflectCharges = maximum;
                if (charges >= maximum)
                {
                    player.ValueRW.ReflectCharges = maximum;
                    player.ValueRW.ReflectCooldownTimeRemaining = 0f;
                    continue;
                }

                float duration = Mathf.Max(0.01f,
                    player.ValueRO.ReflectCooldownDuration > 0f
                        ? player.ValueRO.ReflectCooldownDuration
                        : 15f);
                float remaining = player.ValueRO.ReflectCooldownTimeRemaining - deltaTime;
                while (remaining <= 0f && charges < maximum)
                {
                    charges++;
                    remaining += duration;
                }

                player.ValueRW.ReflectCharges = charges;
                player.ValueRW.ReflectCooldownTimeRemaining =
                    charges >= maximum
                        ? 0f
                        : remaining;
            }
        }

        private void UpdateReflectTimerDictionary(Dictionary<int, float> timers,
            float deltaTime)
        {
            m_ReflectPlayersScratch.Clear();
            foreach (var pair in timers)
            {
                m_ReflectPlayersScratch.Add(pair.Key);
            }

            foreach (int playerNetworkId in m_ReflectPlayersScratch)
            {
                float remaining = timers[playerNetworkId] - deltaTime;
                if (remaining <= 0f)
                {
                    timers.Remove(playerNetworkId);
                }
                else
                {
                    timers[playerNetworkId] = remaining;
                }
            }
        }

        private void RemoveInactiveReflectSizeSnapshots()
        {
            m_ReflectPlayersScratch.Clear();
            foreach (var pair in m_ReflectSizeMultipliers)
            {
                if (!m_ReflectActiveTimers.ContainsKey(pair.Key))
                {
                    m_ReflectPlayersScratch.Add(pair.Key);
                }
            }

            foreach (int playerNetworkId in m_ReflectPlayersScratch)
            {
                m_ReflectSizeMultipliers.Remove(playerNetworkId);
            }
        }

        public bool TryAbsorbProjectile(Vector3 segmentStart, Vector3 segmentEnd,
            int projectileOwnerNetworkId, out Vector3 absorptionPosition)
        {
            absorptionPosition = segmentEnd;
            if (m_ReflectActiveTimers.Count == 0)
            {
                return false;
            }

            Vector3 travel = segmentEnd - segmentStart;
            float distance = travel.magnitude;
            if (distance > 0.001f && Shelters.Cast(segmentStart, travel / distance, distance, 0f, out var shelter))
                segmentEnd = segmentStart + travel / distance * Mathf.Max(0f, shelter.Distance - 0.01f);

            int selectedNetworkId = -1;
            float selectedDurationBonus = 0f;
            float closestDistanceSq = float.MaxValue;
            Vector3 selectedPoint = segmentEnd;
            foreach (var activeShield in m_ReflectActiveTimers)
            {
                int playerNetworkId = activeShield.Key;
                if (playerNetworkId == projectileOwnerNetworkId ||
                    LeaderboardManager.ServerInstance?.AreTeammates(projectileOwnerNetworkId, playerNetworkId) == true ||
                    !m_PlayerEntitiesByNetworkId.TryGetValue(
                        playerNetworkId, out Entity playerEntity) ||
                    !EntityManager.Exists(playerEntity) ||
                    !EntityManager.HasComponent<PredictedPlayerGhost>(playerEntity) ||
                    !EntityManager.HasComponent<Cards.PlayerModifierStacks>(playerEntity))
                {
                    continue;
                }

                var player = EntityManager.GetComponentData<PredictedPlayerGhost>(
                    playerEntity);
                var modifiers = EntityManager.GetComponentData<Cards.PlayerModifierStacks>(
                    playerEntity);
                var effects = Cards.PlayerEffectResolver.Resolve(in modifiers,
                    WeaponManager.Instance?.CardModifierCatalog);
                if (player.CurrentHealth <= 0f || effects.AbsorptionRadius <= 0f)
                {
                    continue;
                }

                float sizeOutputMultiplier = m_ReflectSizeMultipliers.TryGetValue(
                    playerNetworkId, out float snapshotMultiplier)
                    ? snapshotMultiplier
                    : GetSizeOutputMultiplier(playerEntity);
                float fieldRadius = effects.AbsorptionRadius * sizeOutputMultiplier;
                Vector3 fieldCentre = (Vector3)player.ControllerState.CurrentPosition +
                                      Vector3.up * sizeOutputMultiplier;
                Vector3 closestPoint = ClosestPointOnSegment(segmentStart,
                    segmentEnd, fieldCentre);
                float distanceSq = (closestPoint - fieldCentre).sqrMagnitude;
                if (distanceSq > fieldRadius * fieldRadius ||
                    distanceSq >= closestDistanceSq)
                {
                    continue;
                }

                selectedNetworkId = playerNetworkId;
                selectedDurationBonus = effects.AbsorptionDurationBonus;
                closestDistanceSq = distanceSq;
                selectedPoint = closestPoint;
            }

            if (selectedNetworkId < 0)
            {
                return false;
            }

            absorptionPosition = selectedPoint;
            ExtendNullFieldShield(selectedNetworkId, selectedDurationBonus);
            Debug.Log($"[Server] Null Field absorbed player " +
                      $"{projectileOwnerNetworkId}'s projectile for player " +
                      $"{selectedNetworkId}.");
            return true;
        }

        private void ExtendNullFieldShield(int playerNetworkId, float addedDuration)
        {
            if (addedDuration <= 0f ||
                !m_ReflectActiveTimers.TryGetValue(playerNetworkId,
                    out float remaining))
            {
                return;
            }

            float extendedDuration = remaining + addedDuration;
            m_ReflectActiveTimers[playerNetworkId] = extendedDuration;
            if (m_PlayerEntitiesByNetworkId.TryGetValue(playerNetworkId,
                    out Entity playerEntity) &&
                EntityManager.Exists(playerEntity) &&
                EntityManager.HasComponent<PredictedPlayerGhost>(playerEntity))
            {
                var player = EntityManager.GetComponentData<PredictedPlayerGhost>(
                    playerEntity);
                player.ReflectShieldTimeRemaining = extendedDuration;
                EntityManager.SetComponentData(playerEntity, player);
            }
        }

        private static Vector3 ClosestPointOnSegment(Vector3 start, Vector3 end,
            Vector3 point)
        {
            Vector3 segment = end - start;
            float lengthSq = segment.sqrMagnitude;
            if (lengthSq <= 0.000001f)
            {
                return start;
            }

            float t = Mathf.Clamp01(Vector3.Dot(point - start, segment) / lengthSq);
            return start + segment * t;
        }

        /// <summary>
        /// Applies ordinary weapon damage to the intended target, or redirects it to
        /// the attacker when the intended target's reflect shield is active.
        /// </summary>
        public bool ApplyIncomingWeaponDamage(Entity intendedTargetEntity,
            int attackerNetworkId, WeaponData weaponData, uint hitTick,
            ComponentLookup<PredictedPlayerGhost> playerGhostLookup,
            ComponentLookup<GhostOwner> ownerLookup)
        {
            return weaponData != null && ApplyIncomingWeaponDamage(
                intendedTargetEntity,
                attackerNetworkId,
                weaponData.PlayerSizeDelta,
                weaponData.ResizeEffect,
                weaponData.ResizeEffectDuration,
                0f,
                0f,
                0f,
                0f,
                0f,
                hitTick,
                playerGhostLookup,
                ownerLookup);
        }

        public bool ApplyIncomingWeaponDamage(Entity intendedTargetEntity,
            int attackerNetworkId, float signedSizeDelta,
            PlayerResizeEffect resizeEffect, float resizeEffectDuration,
            float slowPercent, float slowDuration,
            float bleedDamagePerSecond, float bleedDuration,
            float lifeStealPercent, uint hitTick,
            ComponentLookup<PredictedPlayerGhost> playerGhostLookup,
            ComponentLookup<GhostOwner> ownerLookup)
        {
            if (LeaderboardManager.ServerInstance != null &&
                LeaderboardManager.ServerInstance.Phase !=
                Cards.RoundPhase.Combat)
            {
                return false;
            }

            if (!ownerLookup.HasComponent(intendedTargetEntity) ||
                !playerGhostLookup.HasComponent(intendedTargetEntity))
            {
                return false;
            }

            if (playerGhostLookup[intendedTargetEntity].CurrentHealth <= 0f)
            {
                return false;
            }

            int intendedTargetNetworkId = ownerLookup[intendedTargetEntity].NetworkId;
            if (LeaderboardManager.ServerInstance?.AreTeammates(attackerNetworkId, intendedTargetNetworkId) == true)
                return false;
            Entity damageTargetEntity = intendedTargetEntity;
            int damageSourceNetworkId = attackerNetworkId;
            bool reflected = m_ReflectActiveTimers.ContainsKey(intendedTargetNetworkId);
            Cards.PlayerModifierStacks defenderModifiers =
                EntityManager.HasComponent<Cards.PlayerModifierStacks>(intendedTargetEntity)
                    ? EntityManager.GetComponentData<Cards.PlayerModifierStacks>(intendedTargetEntity)
                    : default;

            var defenderEffects = reflected ? Cards.PlayerEffectResolver.Resolve(in defenderModifiers,
                WeaponManager.Instance?.CardModifierCatalog) : default;
            if (reflected && defenderEffects.AbsorbsProjectiles)
            {
                ExtendNullFieldShield(intendedTargetNetworkId,
                    defenderEffects.AbsorptionDurationBonus);
                return true;
            }

            if (reflected)
            {
                // The shield still blocks the hit if its original attacker has already
                // disappeared and there is no valid player to receive the reflection.
                if (!m_PlayerEntitiesByNetworkId.TryGetValue(
                        attackerNetworkId, out damageTargetEntity) ||
                    !playerGhostLookup.HasComponent(damageTargetEntity) ||
                    !ownerLookup.HasComponent(damageTargetEntity))
                {
                    return false;
                }

                damageSourceNetworkId = intendedTargetNetworkId;
            }

            var damagedPlayer = playerGhostLookup.GetRefRW(damageTargetEntity);
            if (damagedPlayer.ValueRO.CurrentHealth <= 0f)
            {
                return false;
            }

            int damagedPlayerNetworkId = ownerLookup[damageTargetEntity].NetworkId;
            if (m_SecondChanceInvulnerabilityTimers.ContainsKey(
                    damagedPlayerNetworkId))
            {
                return true;
            }

            if (m_PlayerEntitiesByNetworkId.TryGetValue(damageSourceNetworkId,
                    out Entity damageSourceEntity) &&
                playerGhostLookup.HasComponent(damageSourceEntity) &&
                damageSourceEntity != damageTargetEntity)
            {
                var sourcePlayer = playerGhostLookup[damageSourceEntity];
                Cards.PlayerModifierStacks sourceModifiers =
                    EntityManager.HasComponent<Cards.PlayerModifierStacks>(
                        damageSourceEntity)
                        ? EntityManager.GetComponentData<Cards.PlayerModifierStacks>(
                            damageSourceEntity)
                        : default;
                Cards.PlayerModifierStacks targetModifiers =
                    EntityManager.HasComponent<Cards.PlayerModifierStacks>(
                        damageTargetEntity)
                        ? EntityManager.GetComponentData<Cards.PlayerModifierStacks>(
                            damageTargetEntity)
                        : default;
                var sizeEffectCatalog = WeaponManager.Instance?.CardModifierCatalog;
                if (sourcePlayer.SizeState == FirstPersonController.SmallSizeState &&
                    sourcePlayer.SizeState < damagedPlayer.ValueRO.SizeState)
                {
                    signedSizeDelta *= 1f + Cards.PlayerEffectResolver.Resolve(in sourceModifiers,
                        sizeEffectCatalog).SmallOutgoingBonus;
                }
                if (damagedPlayer.ValueRO.SizeState ==
                        FirstPersonController.SmallSizeState &&
                    damagedPlayer.ValueRO.SizeState < sourcePlayer.SizeState)
                {
                    signedSizeDelta *= 1f + Cards.PlayerEffectResolver.Resolve(in targetModifiers,
                        sizeEffectCatalog).SmallIncomingBonus;
                }
            }

            float healthBeforeDamage = damagedPlayer.ValueRO.CurrentHealth;
            float incomingDamage = Mathf.Abs(signedSizeDelta);
            float healthDamage = ApplyGraceShieldDamage(damageTargetEntity,
                incomingDamage);
            bool damageFullyAbsorbed = incomingDamage > 0f &&
                                       healthDamage <= 0f;
            if (healthDamage > 0f)
            {
                float incomingDamageMultiplier = GetIncomingDamageMultiplier(
                    damageTargetEntity, in damagedPlayer.ValueRO);
                healthDamage *= incomingDamageMultiplier;
            }
            float appliedDelta = -healthDamage;
            damagedPlayer.ValueRW.CurrentHealth = Mathf.Clamp(
                damagedPlayer.ValueRO.CurrentHealth + appliedDelta,
                0f,
                damagedPlayer.ValueRO.MaxHealth);
            if (slowPercent > 0f && slowDuration > 0f &&
                damagedPlayer.ValueRO.CurrentHealth > 0f)
            {
                damagedPlayer.ValueRW.MoveSlowPercent = Mathf.Max(
                    damagedPlayer.ValueRO.MoveSlowPercent,
                    Mathf.Clamp01(slowPercent));
                damagedPlayer.ValueRW.MoveSlowTimeRemaining = Mathf.Max(
                    damagedPlayer.ValueRO.MoveSlowTimeRemaining,
                    slowDuration);
            }
            damagedPlayer.ValueRW.ControllerState.IsHit = true;
            damagedPlayer.ValueRW.LastDamageAmount = EncodeDamageDirection(
                in damagedPlayer.ValueRO, damageSourceNetworkId,
                damageFullyAbsorbed);
            damagedPlayer.ValueRW.LastHitTick = hitTick;

            if (damageSourceNetworkId != damagedPlayerNetworkId &&
                VisualEffectManager.ServerInstance != null)
            {
                VisualEffectManager.ServerInstance.Server_RequestHitConfirmation(
                    damageSourceNetworkId, hitTick);
            }

            if (Mathf.Abs(bleedDamagePerSecond) > 0f && bleedDuration > 0f &&
                damagedPlayer.ValueRO.CurrentHealth > 0f)
            {
                m_BleedEffects.Add(new BleedEffect
                {
                    Target = damageTargetEntity,
                    SourceNetworkId = damageSourceNetworkId,
                    DamagePerSecond = -Mathf.Abs(bleedDamagePerSecond),
                    Remaining = bleedDuration
                });
            }

            bool lethalDamage = IsHealthLethal(healthBeforeDamage,
                damagedPlayer.ValueRO.CurrentHealth);
            bool secondChanceActivated = false;
            if (lethalDamage)
            {
                var rescuedPlayer = damagedPlayer.ValueRO;
                secondChanceActivated = TryActivateSecondChance(
                    damageTargetEntity, damagedPlayerNetworkId,
                    ref rescuedPlayer);
                if (secondChanceActivated)
                {
                    rescuedPlayer.LastDamageAmount = EncodeDamageDirection(
                        in rescuedPlayer, damageSourceNetworkId, false);
                    damagedPlayer.ValueRW = rescuedPlayer;
                    RemoveBleedEffects(damageTargetEntity);
                }
            }

            if (lifeStealPercent > 0f &&
                m_PlayerEntitiesByNetworkId.TryGetValue(damageSourceNetworkId,
                    out Entity sourceEntity) &&
                playerGhostLookup.HasComponent(sourceEntity))
            {
                var sourcePlayer = playerGhostLookup.GetRefRW(sourceEntity);
                float restored = Mathf.Abs(damagedPlayer.ValueRO.CurrentHealth -
                                            healthBeforeDamage) *
                                 Mathf.Clamp01(lifeStealPercent);
                sourcePlayer.ValueRW.CurrentHealth = Mathf.MoveTowards(
                    sourcePlayer.ValueRO.CurrentHealth,
                    sourcePlayer.ValueRO.MaxHealth,
                    restored);
            }

            if (lethalDamage && !secondChanceActivated)
            {
                damagedPlayer.ValueRW.KillerNetworkId = damageSourceNetworkId;
                if (LeaderboardManager.ServerInstance != null)
                {
                    LeaderboardManager.ServerInstance.AddKill(
                        damageSourceNetworkId, damagedPlayerNetworkId);
                }
                else
                {
                    Debug.LogWarning(
                        "[Server] LeaderboardManager instance not found. Cannot add kill.");
                }
            }

            if (reflected)
            {
                VisualEffectManager.ServerInstance?.Server_RequestDeflectConfirmation(
                    intendedTargetNetworkId, hitTick);
                if (defenderEffects.ReflectSlow > 0f || defenderEffects.ReflectSlowDuration > 0f)
                {
                    damagedPlayer.ValueRW.MoveSlowPercent = Mathf.Max(
                        damagedPlayer.ValueRO.MoveSlowPercent,
                        defenderEffects.ReflectSlow);
                    damagedPlayer.ValueRW.MoveSlowTimeRemaining = Mathf.Max(
                        damagedPlayer.ValueRO.MoveSlowTimeRemaining,
                        defenderEffects.ReflectSlowDuration);
                }
                if (defenderEffects.ReflectHealing > 0f)
                {
                    var defender = playerGhostLookup.GetRefRW(intendedTargetEntity);
                    float reflectedDamage = Mathf.Abs(signedSizeDelta) +
                        Mathf.Abs(bleedDamagePerSecond) * Mathf.Max(0f, bleedDuration);
                    defender.ValueRW.CurrentHealth = Mathf.Min(defender.ValueRO.MaxHealth,
                        defender.ValueRO.CurrentHealth + reflectedDamage * defenderEffects.ReflectHealing);
                }
                if (defenderEffects.SwapOnReflect &&
                    playerGhostLookup.HasComponent(intendedTargetEntity) &&
                    EntityManager.HasComponent<LocalTransform>(intendedTargetEntity) &&
                    EntityManager.HasComponent<LocalTransform>(damageTargetEntity))
                {
                    var defenderPlayer = playerGhostLookup.GetRefRW(intendedTargetEntity);
                    var defenderState = defenderPlayer.ValueRO.ControllerState;
                    var attackerState = damagedPlayer.ValueRO.ControllerState;
                    float3 defenderPosition = defenderState.CurrentPosition;
                    quaternion defenderRotation = defenderState.CurrentRotation;
                    float defenderYaw = defenderState.YawDegrees;
                    quaternion attackerRotation = attackerState.CurrentRotation;
                    float attackerYaw = attackerState.YawDegrees;

                    defenderState.CurrentPosition = attackerState.CurrentPosition;
                    attackerState.CurrentPosition = defenderPosition;
                    defenderState.CurrentRotation = attackerRotation;
                    attackerState.CurrentRotation = defenderRotation;
                    defenderState.YawDegrees = attackerYaw;
                    attackerState.YawDegrees = defenderYaw;
                    defenderState.TeleportFreeze = defenderEffects.DefenderFreeze;
                    attackerState.TeleportFreeze = defenderEffects.AttackerFreeze;

                    // Look input contains an absolute yaw, so exchanging only the
                    // transforms would be undone on the next prediction tick. Shift
                    // each player's replicated look offset by the same yaw delta.
                    float defenderYawDelta = Mathf.DeltaAngle(defenderYaw, attackerYaw);
                    float attackerYawDelta = Mathf.DeltaAngle(attackerYaw, defenderYaw);
                    defenderPlayer.ValueRW.LookYawOffsetDegrees = Mathf.DeltaAngle(
                        0f,
                        defenderPlayer.ValueRO.LookYawOffsetDegrees + defenderYawDelta);
                    damagedPlayer.ValueRW.LookYawOffsetDegrees = Mathf.DeltaAngle(
                        0f,
                        damagedPlayer.ValueRO.LookYawOffsetDegrees + attackerYawDelta);
                    defenderPlayer.ValueRW.ControllerState = defenderState;
                    damagedPlayer.ValueRW.ControllerState = attackerState;
                    defenderPlayer.ValueRW.AccumulatedMovement = float3.zero;
                    damagedPlayer.ValueRW.AccumulatedMovement = float3.zero;

                    var defenderTransform = EntityManager.GetComponentData<LocalTransform>(
                        intendedTargetEntity);
                    var attackerTransform = EntityManager.GetComponentData<LocalTransform>(
                        damageTargetEntity);
                    defenderTransform.Position = defenderState.CurrentPosition;
                    defenderTransform.Rotation = defenderState.CurrentRotation;
                    attackerTransform.Position = attackerState.CurrentPosition;
                    attackerTransform.Rotation = attackerState.CurrentRotation;
                    EntityManager.SetComponentData(intendedTargetEntity, defenderTransform);
                    EntityManager.SetComponentData(damageTargetEntity, attackerTransform);

                    if (EntityManager.HasComponent<PlayerControllerLink>(intendedTargetEntity))
                    {
                        var link = EntityManager.GetComponentObject<PlayerControllerLink>(
                            intendedTargetEntity);
                        link?.Controller?.ApplyPosRotImmediate(defenderState);
                    }
                    if (EntityManager.HasComponent<PlayerControllerLink>(damageTargetEntity))
                    {
                        var link = EntityManager.GetComponentObject<PlayerControllerLink>(
                            damageTargetEntity);
                        link?.Controller?.ApplyPosRotImmediate(attackerState);
                    }
                }
                Debug.Log($"[Server] Player {intendedTargetNetworkId} reflected " +
                          $"player {attackerNetworkId}'s hit.");
            }

            return true;
        }

        private float EncodeDamageDirection(in PredictedPlayerGhost damagedPlayer,
            int sourceNetworkId, bool blocked)
        {
            if (!m_PlayerEntitiesByNetworkId.TryGetValue(sourceNetworkId,
                    out Entity sourceEntity) ||
                !EntityManager.Exists(sourceEntity) ||
                !EntityManager.HasComponent<PredictedPlayerGhost>(sourceEntity))
            {
                return blocked ? -(PredictedPlayerGhost.DamageDirectionCount + 1) : PredictedPlayerGhost.DamageDirectionCount + 1;
            }

            PredictedPlayerGhost sourcePlayer = EntityManager
                .GetComponentData<PredictedPlayerGhost>(sourceEntity);
            float3 direction = sourcePlayer.ControllerState.CurrentPosition -
                               damagedPlayer.ControllerState.CurrentPosition;
            direction.y = 0f;
            direction = math.normalizesafe(direction);
            if (math.lengthsq(direction) <= 0.001f)
            {
                return blocked ? -(PredictedPlayerGhost.DamageDirectionCount + 1) : PredictedPlayerGhost.DamageDirectionCount + 1;
            }

            quaternion rotation = damagedPlayer.ControllerState.CurrentRotation;
            float3 right = math.mul(rotation, new float3(1f, 0f, 0f));
            float3 forward = math.mul(rotation, new float3(0f, 0f, 1f));
            right.y = 0f;
            forward.y = 0f;
            right = math.normalizesafe(right, new float3(1f, 0f, 0f));
            forward = math.normalizesafe(forward, new float3(0f, 0f, 1f));
            float sideAmount = math.dot(direction, right);
            float forwardAmount = math.dot(direction, forward);
            const int sectorCount = PredictedPlayerGhost.DamageDirectionCount;
            float turns = math.atan2(sideAmount, forwardAmount) / (2f * math.PI);
            int sector = (int)math.floor(turns * sectorCount + 0.5f);
            int marker = (sector + sectorCount) % sectorCount + 1;
            return blocked ? -marker : marker;
        }

        public void ApplyRuntimeAreaDamage(Vector3 impactPosition, float radius,
            int attackerNetworkId, float signedSizeDelta,
            PlayerResizeEffect resizeEffect, float resizeEffectDuration,
            float slowPercent, float slowDuration,
            float bleedDamagePerSecond, float bleedDuration,
            float lifeStealPercent, float gravityWellPullStrength, uint hitTick,
            ComponentLookup<PredictedPlayerGhost> playerGhostLookup,
            ComponentLookup<GhostOwner> ownerLookup, Vector3 surfaceNormal = default)
        {
            if (radius <= 0f) return;
            Vector3 sightOrigin = impactPosition + surfaceNormal.normalized * 0.01f;
            int coverMask = LayerMask.GetMask("Ground", "Default");
            var colliders = UnityEngine.Physics.OverlapSphere(
                impactPosition,
                radius,
                LayerMask.GetMask("ServerPlayer"),
                QueryTriggerInteraction.Ignore);
            m_RuntimeAreaHitEntities.Clear();
            foreach (var collider in colliders)
            {
                if (!GhostGameObject.TryFindGhostGameObject(collider.gameObject,
                        out var hitGhost) ||
                    !ownerLookup.HasComponent(hitGhost.LinkedEntity) ||
                    ownerLookup[hitGhost.LinkedEntity].NetworkId == attackerNetworkId ||
                    LeaderboardManager.ServerInstance?.AreTeammates(attackerNetworkId,
                        ownerLookup[hitGhost.LinkedEntity].NetworkId) == true ||
                    m_RuntimeAreaHitEntities.Contains(hitGhost.LinkedEntity) ||
                    HasShotObstruction(sightOrigin, collider.bounds.center, coverMask) ||
                    Shelters.BlocksBlast(sightOrigin, collider.bounds.center))
                {
                    continue;
                }
                m_RuntimeAreaHitEntities.Add(hitGhost.LinkedEntity);

                if (gravityWellPullStrength > 0f &&
                    playerGhostLookup.HasComponent(hitGhost.LinkedEntity))
                {
                    var pulledPlayer = playerGhostLookup.GetRefRW(
                        hitGhost.LinkedEntity);
                    float3 pullDirection = (float3)impactPosition -
                                           pulledPlayer.ValueRO.ControllerState.CurrentPosition;
                    pullDirection.y = Mathf.Max(0.75f, pullDirection.y);
                    pullDirection = math.normalizesafe(pullDirection,
                        new float3(0f, 1f, 0f));
                    pulledPlayer.ValueRW.RecoilVelocity += pullDirection *
                        gravityWellPullStrength;
                    if (pulledPlayer.ValueRO.ControllerState.MovementType ==
                        FirstPersonController.MovementType.Standing)
                    {
                        pulledPlayer.ValueRW.ControllerState.PreviousMovementType =
                            FirstPersonController.MovementType.Standing;
                        pulledPlayer.ValueRW.ControllerState.MovementType =
                            FirstPersonController.MovementType.Falling;
                        pulledPlayer.ValueRW.ControllerState.JumpFallSpeed =
                            Mathf.Max(2f,
                                pulledPlayer.ValueRO.ControllerState.JumpFallSpeed);
                    }
                }

                ApplyIncomingWeaponDamage(hitGhost.LinkedEntity,
                    attackerNetworkId,
                    signedSizeDelta,
                    resizeEffect,
                    resizeEffectDuration,
                    slowPercent,
                    slowDuration,
                    bleedDamagePerSecond,
                    bleedDuration,
                    lifeStealPercent,
                    hitTick,
                    playerGhostLookup,
                    ownerLookup);
            }
        }

        private float ApplyGraceShieldDamage(Entity targetEntity,
            float incomingDamage)
        {
            incomingDamage = Mathf.Max(0f, incomingDamage);
            if (incomingDamage <= 0f ||
                !EntityManager.HasComponent<GraceShieldState>(targetEntity))
            {
                return incomingDamage;
            }

            GraceShieldState graceShield = EntityManager
                .GetComponentData<GraceShieldState>(targetEntity);
            GetOvershieldTuning(targetEntity, out _,
                out float rechargeDelay, out _);
            // Taking any damage keeps the shield out of recharge, including hits
            // received while the shield is already empty.
            graceShield.RechargeDelayRemaining = rechargeDelay;
            float absorbedDamage = Mathf.Min(
                Mathf.Max(0f, graceShield.Amount), incomingDamage);
            if (absorbedDamage <= 0f)
            {
                EntityManager.SetComponentData(targetEntity, graceShield);
                return incomingDamage;
            }

            graceShield.Amount = Mathf.Max(0f,
                graceShield.Amount - absorbedDamage);
            EntityManager.SetComponentData(targetEntity, graceShield);
            return incomingDamage - absorbedDamage;
        }

        private void GetOvershieldTuning(Entity playerEntity,
            out float maximum, out float rechargeDelay,
            out float rechargePerSecond)
        {
            float multiplier = GameSettings.Instance?.HostRules.ShieldHealthMultiplier ?? 1f;
            maximum = GraceShieldState.DefaultMaximum * multiplier;
            rechargeDelay = GraceShieldState.DefaultRechargeDelay;
            rechargePerSecond = GraceShieldState.DefaultRechargePerSecond * multiplier;

            if (!EntityManager.HasComponent<PlayerControllerLink>(playerEntity))
            {
                return;
            }

            var controllerLink = EntityManager
                .GetComponentObject<PlayerControllerLink>(playerEntity);
            if (controllerLink?.Controller == null)
            {
                return;
            }

            maximum = controllerLink.Controller.OvershieldMaximum * multiplier;
            rechargeDelay = controllerLink.Controller.OvershieldRechargeDelay;
            rechargePerSecond = controllerLink.Controller.OvershieldRechargePerSecond * multiplier;
        }

        private void UpdateBleedEffects(float deltaTime, uint hitTick)
        {
            for (int i = m_BleedEffects.Count - 1; i >= 0; i--)
            {
                BleedEffect effect = m_BleedEffects[i];
                if (!EntityManager.Exists(effect.Target) ||
                    !EntityManager.HasComponent<PredictedPlayerGhost>(effect.Target))
                {
                    m_BleedEffects.RemoveAt(i);
                    continue;
                }

                var player = EntityManager.GetComponentData<PredictedPlayerGhost>(effect.Target);
                if (player.CurrentHealth <= 0f || effect.Remaining <= 0f)
                {
                    m_BleedEffects.RemoveAt(i);
                    continue;
                }

                float previous = player.CurrentHealth;
                float incomingDamage = Mathf.Abs(effect.DamagePerSecond) *
                                       deltaTime;
                float healthDamage = ApplyGraceShieldDamage(effect.Target,
                    incomingDamage);
                bool damageFullyAbsorbed = incomingDamage > 0f &&
                                           healthDamage <= 0f;
                if (healthDamage > 0f)
                {
                    healthDamage *= GetIncomingDamageMultiplier(
                        effect.Target, in player);
                }
                player.CurrentHealth = Mathf.Clamp(
                    player.CurrentHealth - healthDamage,
                    0f, player.MaxHealth);
                player.LastDamageAmount = EncodeDamageDirection(in player,
                    effect.SourceNetworkId, damageFullyAbsorbed);
                player.LastHitTick = hitTick;
                effect.Remaining -= deltaTime;

                if (IsHealthLethal(previous, player.CurrentHealth))
                {
                    int victimId = EntityManager.HasComponent<GhostOwner>(effect.Target)
                        ? EntityManager.GetComponentData<GhostOwner>(effect.Target).NetworkId
                        : -1;
                    if (victimId >= 0 && TryActivateSecondChance(effect.Target,
                            victimId, ref player))
                    {
                        player.LastDamageAmount = EncodeDamageDirection(in player,
                            effect.SourceNetworkId, false);
                        EntityManager.SetComponentData(effect.Target, player);
                        RemoveBleedEffects(effect.Target);
                        i = Mathf.Min(i, m_BleedEffects.Count);
                        continue;
                    }

                    player.KillerNetworkId = effect.SourceNetworkId;
                    EntityManager.SetComponentData(effect.Target, player);
                    if (victimId >= 0)
                        LeaderboardManager.ServerInstance?.AddKill(
                            effect.SourceNetworkId, victimId);
                    for (int j = m_BleedEffects.Count - 1; j >= 0; j--)
                        if (m_BleedEffects[j].Target == effect.Target)
                            m_BleedEffects.RemoveAt(j);
                    i = Mathf.Min(i, m_BleedEffects.Count);
                    continue;
                }

                EntityManager.SetComponentData(effect.Target, player);

                if (effect.Remaining <= 0f) m_BleedEffects.RemoveAt(i);
                else m_BleedEffects[i] = effect;
            }
        }

        private float GetIncomingDamageMultiplier(Entity targetEntity,
            in PredictedPlayerGhost player)
        {
            Cards.PlayerModifierStacks modifiers =
                EntityManager.HasComponent<Cards.PlayerModifierStacks>(targetEntity)
                    ? EntityManager.GetComponentData<Cards.PlayerModifierStacks>(targetEntity)
                    : default;
            var catalog = WeaponManager.Instance?.CardModifierCatalog;

            float reduction = 0f;
            float increase = 0f;
            var sizeEffects = Cards.PlayerEffectResolver.Resolve(in modifiers, catalog);
            if (player.SizeState == FirstPersonController.LargeSizeState)
            {
                reduction = 0.25f;
                if (EntityManager.HasComponent<PlayerControllerLink>(targetEntity))
                {
                    var controllerLink =
                        EntityManager.GetComponentObject<PlayerControllerLink>(targetEntity);
                    if (controllerLink?.Controller != null)
                    {
                        reduction = controllerLink.Controller.LargeIncomingDamageReduction;
                    }
                }

                reduction += sizeEffects.LargeDamageReduction;
            }
            else if (player.SizeState == FirstPersonController.SmallSizeState)
            {
                if (EntityManager.HasComponent<PlayerControllerLink>(targetEntity))
                {
                    var controllerLink =
                        EntityManager.GetComponentObject<PlayerControllerLink>(targetEntity);
                    if (controllerLink?.Controller != null)
                    {
                        increase = controllerLink.Controller.SmallIncomingDamageIncrease;
                    }
                }

                reduction = sizeEffects.SmallDamageReduction;
            }

            return (1f + Mathf.Clamp01(increase)) *
                   (1f - Mathf.Clamp01(reduction));
        }

        public bool TryGetGuidedAimPoint(int ownerNetworkId, Vector3 projectilePosition,
            float range, bool applyHomingAssist, out Vector3 targetPoint)
        {
            if (!m_GuidedAimRays.TryGetValue(ownerNetworkId, out var aimRay))
            {
                targetPoint = default;
                return false;
            }

            if (ShieldWallCollider.TryCast(aimRay.Origin, aimRay.Direction, range,
                    s_ShootableLayerMask, m_HitscanCastResults, out RaycastHit aimHit))
            {
                targetPoint = aimHit.point;
            }
            else
            {
                targetPoint = aimRay.Origin + aimRay.Direction * range;
            }

            if (applyHomingAssist && (TryGetMirrorAimPoint(ownerNetworkId, projectilePosition, range,
                    aimRay, out Vector3 mage, out float assistWeight) ||
                TryFindOpponentAimPoint(ownerNetworkId, projectilePosition, range, aimRay, out mage, out assistWeight)))
            {
                Vector3 toAim = targetPoint - projectilePosition;
                Vector3 toMage = mage - projectilePosition;
                if (toAim.sqrMagnitude > 0.0001f && toMage.sqrMagnitude > 0.0001f &&
                    Vector3.Dot(toAim, toMage) > 0f)
                {
                    Vector3 fromProjectile = Vector3.Slerp(toAim.normalized, toMage.normalized, assistWeight);
                    targetPoint = projectilePosition + fromProjectile *
                        Mathf.Min(toAim.magnitude, toMage.magnitude);
                }
            }

            return true;
        }

        public bool TryGetNearestOpponentAimPoint(int ownerNetworkId,
            Vector3 projectilePosition, float range, out Vector3 targetPoint)
            => TryGetMirrorAimPoint(ownerNetworkId, projectilePosition, range, null, out targetPoint, out _) ||
                TryFindOpponentAimPoint(ownerNetworkId, projectilePosition, range, null, out targetPoint, out _);

        private bool TryGetMirrorAimPoint(int networkId, Vector3 origin, float range, GuidedAimRay? aim,
            out Vector3 target, out float weight)
        {
            target = default;
            weight = 0f;
            bool found = false;
            float best = range * range;
            foreach (var image in m_MirrorImages)
            {
                Vector3 offset = image.Centre - origin;
                float distanceSq = offset.sqrMagnitude;
                if (image.NetworkId == networkId || distanceSq >= best || !IsMirrorImageActive(in image) ||
                    LeaderboardManager.ServerInstance?.AreTeammates(networkId, image.NetworkId) == true)
                    continue;

                float candidateWeight = aim.HasValue
                    ? GetGuidedAssistWeight(aim.Value.Direction, image.Centre - aim.Value.Origin) : 1f;
                if (candidateWeight <= 0f || HasShotObstruction(origin, image.Centre, s_ShootableLayerMask))
                    continue;

                weight = candidateWeight;
                target = image.Centre;
                best = distanceSq;
                found = true;
            }
            return found;
        }

        internal bool TryHitMirrorImage(int networkId, Vector3 start, Vector3 direction, float maxDistance,
            float projectileRadius, out Vector3 hit)
        {
            hit = default;
            bool found = false;
            foreach (var image in m_MirrorImages)
            {
                if (image.NetworkId == networkId || !IsMirrorImageActive(in image))
                    continue;

                Vector3 offset = image.Centre - start;
                float travel = Vector3.Dot(offset, direction);
                float radius = image.Radius + projectileRadius;
                float chord = radius * radius - (offset.sqrMagnitude - travel * travel);
                if (chord < 0f || travel + Mathf.Sqrt(chord) < 0f)
                    continue;

                float contact = Mathf.Max(0f, travel - Mathf.Sqrt(chord));
                if (contact >= maxDistance)
                    continue;

                maxDistance = contact;
                hit = start + direction * contact;
                found = true;
            }
            return found;
        }

        private bool TryFindOpponentAimPoint(int ownerNetworkId, Vector3 projectilePosition,
            float range, GuidedAimRay? assistAim, out Vector3 targetPoint, out float assistWeight)
        {
            float rangeSquared = Mathf.Max(1f, range) * Mathf.Max(1f, range);
            float bestDistanceSq = rangeSquared;
            assistWeight = 0f;
            bool found = false;
            targetPoint = default;
            foreach (var pair in m_PlayerEntitiesByNetworkId)
            {
                if (pair.Key == ownerNetworkId ||
                    LeaderboardManager.ServerInstance?.AreTeammates(ownerNetworkId, pair.Key) == true ||
                    !EntityManager.Exists(pair.Value) ||
                    !EntityManager.HasComponent<LocalTransform>(pair.Value) ||
                    !EntityManager.HasComponent<PredictedPlayerGhost>(pair.Value) ||
                    EntityManager.GetComponentData<PredictedPlayerGhost>(pair.Value)
                        .CurrentHealth <= 0f)
                {
                    continue;
                }

                Vector3 candidate;
                if (EntityManager.HasComponent<GhostGameObjectLink>(pair.Value))
                {
                    var link = EntityManager.GetComponentObject<GhostGameObjectLink>(pair.Value);
                    var targetGhost = link?.LinkedInstance != null
                        ? link.LinkedInstance.GetComponent<PlayerGhost>()
                        : null;
                    if (targetGhost?.Controller?.CharacterController != null)
                    {
                        // Aim at the live collider centre. Its bounds update with the
                        // player's size, unlike the old fixed one-metre height offset.
                        candidate = targetGhost.Controller.CharacterController.bounds.center;
                    }
                    else if (targetGhost?.CameraTarget != null)
                    {
                        candidate = targetGhost.CameraTarget.position;
                    }
                    else
                    {
                        candidate = EntityManager.GetComponentData<LocalTransform>(pair.Value)
                            .Position + new float3(0f, 0.5f, 0f);
                    }
                }
                else
                {
                    candidate = EntityManager.GetComponentData<LocalTransform>(pair.Value)
                        .Position + new float3(0f, 0.5f, 0f);
                }
                float distanceSq = (candidate - projectilePosition).sqrMagnitude;
                if (distanceSq >= rangeSquared) continue;
                float weight = 0f;
                if (assistAim is GuidedAimRay aim)
                {
                    Vector3 toMage = candidate - aim.Origin;
                    weight = GetGuidedAssistWeight(aim.Direction, toMage);
                    if (weight <= 0f || weight < assistWeight ||
                        (weight == assistWeight && distanceSq >= bestDistanceSq))
                        continue;
                    if (HasShotObstruction(aim.Origin, candidate, s_ShootableLayerMask, 0.025f))
                        continue;
                }
                else if (distanceSq >= bestDistanceSq)
                {
                    continue;
                }

                if (HasShotObstruction(projectilePosition, candidate, s_ShootableLayerMask, 0.025f))
                {
                    continue;
                }
                bestDistanceSq = distanceSq;
                assistWeight = weight;
                targetPoint = candidate;
                found = true;
            }

            return found;
        }

        private bool HasShotObstruction(Vector3 origin, Vector3 target, int mask, float tolerance = 0f)
        {
            Vector3 offset = target - origin;
            float distance = offset.magnitude;
            return distance > tolerance && ShieldWallCollider.TryCast(origin, offset / distance,
                distance - tolerance, mask, m_HitscanCastResults, out _);
        }

        internal static float GetGuidedAssistWeight(Vector3 aimDirection, Vector3 toMage)
        {
            const float AssistConeDot = 0.97815f; // 12 degrees off the crosshair
            const float PeakAssist = 0.28f;
            float alignment = Vector3.Dot(aimDirection.normalized, toMage.normalized);
            float closeness = Mathf.InverseLerp(AssistConeDot, 1f, alignment);
            return Mathf.SmoothStep(0f, PeakAssist, closeness);
        }

        public void ApplyWeaponResizeEffect(Entity targetEntity, WeaponData weaponData,
            ref PredictedPlayerGhost player)
        {
            if (weaponData == null) return;
            ApplyWeaponResizeEffect(targetEntity, weaponData.ResizeEffect,
                weaponData.ResizeEffectDuration, ref player);
        }

        private void ApplyWeaponResizeEffect(Entity targetEntity,
            PlayerResizeEffect resizeEffect, float resizeEffectDuration,
            ref PredictedPlayerGhost player)
        {
            if (resizeEffect != PlayerResizeEffect.RestoreFullSize ||
                player.CurrentHealth <= 0f)
            {
                return;
            }

            if (TryInstagibBlockedGrowth(targetEntity, ref player))
            {
                return;
            }

            player.ControllerState.IsManualShrinkActive = false;
            player.ControllerState.IsForcedFullSize = true;
            m_ForcedFullSizeTimers[targetEntity] = Mathf.Max(0.1f,
                resizeEffectDuration);
        }

        private bool TryInstagibBlockedGrowth(Entity playerEntity,
            ref PredictedPlayerGhost player)
        {
            if (player.CurrentHealth <= 0f ||
                !EntityManager.HasComponent<PlayerControllerLink>(playerEntity))
            {
                return false;
            }

            var controllerLink = EntityManager.GetComponentObject<PlayerControllerLink>(playerEntity);
            if (controllerLink?.Controller == null)
            {
                return false;
            }

            if (controllerLink.Controller.TryFindFullSizeClearance(
                    (Vector3)player.ControllerState.CurrentPosition,
                    (Quaternion)player.ControllerState.CurrentRotation,
                    out var positionAdjustment))
            {
                if (positionAdjustment.sqrMagnitude > 0f)
                {
                    controllerLink.Controller.transform.position += positionAdjustment;
                    player.ControllerState.CurrentPosition += (float3)positionAdjustment;
                }

                return false;
            }

            player.CurrentHealth = 0f;
            player.ControllerState.IsManualShrinkActive = false;
            player.ControllerState.IsForcedFullSize = false;
            player.ControllerState.IsHit = true;
            m_ForcedFullSizeTimers.Remove(playerEntity);

            if (VisualEffectManager.ServerInstance != null)
            {
                var explosionPosition = controllerLink.Controller.transform.position +
                                        controllerLink.Controller.transform.up;
                VisualEffectManager.ServerInstance.Server_RequestPlayerExplosion(
                    explosionPosition);
            }

            return true;
        }

        private void UpdateForcedFullSizeEffects(float deltaTime)
        {
            if (m_ForcedFullSizeTimers.Count == 0)
            {
                return;
            }

            m_ForcedFullSizeEntitiesScratch.Clear();
            m_ForcedFullSizeEntitiesScratch.AddRange(m_ForcedFullSizeTimers.Keys);
            foreach (var entity in m_ForcedFullSizeEntitiesScratch)
            {
                float remainingTime = m_ForcedFullSizeTimers[entity] - deltaTime;
                if (remainingTime > 0f)
                {
                    m_ForcedFullSizeTimers[entity] = remainingTime;

                    // Reassert the authoritative flag every server tick so prediction replay
                    // cannot cancel the effect while the timer is active.
                    if (EntityManager.Exists(entity) && EntityManager.HasComponent<PredictedPlayerGhost>(entity))
                    {
                        var activePlayer = EntityManager.GetComponentData<PredictedPlayerGhost>(entity);
                        activePlayer.ControllerState.IsManualShrinkActive = false;
                        activePlayer.ControllerState.IsForcedFullSize = true;
                        EntityManager.SetComponentData(entity, activePlayer);
                    }

                    continue;
                }

                if (EntityManager.Exists(entity) && EntityManager.HasComponent<PredictedPlayerGhost>(entity))
                {
                    var player = EntityManager.GetComponentData<PredictedPlayerGhost>(entity);
                    player.ControllerState.IsForcedFullSize = false;
                    EntityManager.SetComponentData(entity, player);
                }

                m_ForcedFullSizeTimers.Remove(entity);
            }
        }

    }
}
