using UnityEngine;
using System;
using System.Collections.Generic;
using Gameplay.Leaderboard;
using Unity.Burst;
using Unity.CharacterController;
using Unity.Collections;
using Unity.Entities;
using Unity.NetCode;
using Unity.Physics;
using Random = Unity.Mathematics.Random;
using Unity.Transforms;
using Collider = UnityEngine.Collider;
using Unity.MP_FPS.Cards;

namespace Unity.MP_FPS
{
    /// <summary>
    /// Processes client join requests and spawns a character for each client.
    /// </summary>
    [WorldSystemFilter(WorldSystemFilterFlags.ServerSimulation)]
    //[UpdateInGroup(typeof(SimulationSystemGroup))]  //Default, no explicit declaration is needed;
    [BurstCompile]
    public partial struct ServerGameSystem : ISystem
    {
        private const float RespawnDelay = 5f;
        private const float DeathPresentationLifetime = 4.25f;
        private struct DeadPlayerPresentation : IComponentData
        {
            public float Remaining;
        }
        private struct LastDeathVariant : IComponentData
        {
            public byte Value;
        }
        private const float MinimumSpawnSeparation = 5f;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Init()
        {
            _overlapColliders = new Collider[16];
            _reservedSpawnPositions = new List<Vector3>();
        }
        
        private static Collider[] _overlapColliders = new Collider[16];
        private static List<Vector3> _reservedSpawnPositions = new();
        private ComponentLookup<JoinedClient> _joinedClientLookup;

        public void OnCreate(ref SystemState state)
        {
            state.RequireForUpdate<PlayerEntityPrefabs>();
            state.RequireForUpdate<PhysicsWorldSingleton>();
            state.RequireForUpdate<NetworkStreamDriver>();
            state.RequireForUpdate<ClientsMap>();

            Entity randomEntity = state.EntityManager.CreateEntity();
            state.EntityManager.AddComponentData(randomEntity, new FixedRandom
            {
                Random = Random.CreateFromIndex((uint)DateTime.Now.Millisecond),
            });

            var mapSingleton = state.EntityManager.CreateSingletonBuffer<ClientsMap>();
            state.EntityManager.GetBuffer<ClientsMap>(mapSingleton).Add(default); //The server NetworkId is 0
            _joinedClientLookup = state.GetComponentLookup<JoinedClient>();
        }

        [BurstDiscard]
        public void OnUpdate(ref SystemState state)
        {
            _joinedClientLookup.Update(ref state);

            var ecb = SystemAPI.GetSingletonRW<BeginSimulationEntityCommandBufferSystem.Singleton>()
                .ValueRW.CreateCommandBuffer(state.WorldUnmanaged);

            var clientsMap = SystemAPI.GetSingletonBuffer<ClientsMap>();
            var gameplayMapsEntity = SystemAPI.GetSingletonEntity<ClientsMap>();
            var connectionEventsForTick = SystemAPI.GetSingleton<NetworkStreamDriver>().ConnectionEventsForTick;
            RefreshClientsMap(ref state, ecb, clientsMap, connectionEventsForTick);

            if (!SystemAPI.TryGetSingleton(out PlayerEntityPrefabs playerEntityPrefabs))
            {
                return;
            }

            if (SystemAPI.HasSingleton<DisableCharacterDynamicContacts>())
            {
                state.EntityManager.DestroyEntity(SystemAPI.GetSingletonEntity<DisableCharacterDynamicContacts>());
            }

            // ECS instantiation is deferred, so physics cannot see another player
            // queued earlier in this same tick. Reserve every chosen point locally.
            _reservedSpawnPositions.Clear();
            HandleJoinRequests(ref state, gameplayMapsEntity, playerEntityPrefabs, ecb);
            HandleKickRequests(ref state, ecb);
            HandlePendingDisconnects(ref state, ecb);
            HandlePlayerDeathAndRespawn(ref state, ecb);
        }

        void RefreshClientsMap(ref SystemState state, EntityCommandBuffer ecb,
            DynamicBuffer<ClientsMap> clientsMap,
            NativeArray<NetCodeConnectionEvent>.ReadOnly connectionEventsForTick)
        {
            //Maintain the clients map size
            foreach (var evt in connectionEventsForTick)
            {
                if (evt.State == ConnectionState.State.Connected)
                {
                    var lengthNeeded = evt.Id.Value + 1;
                    if (clientsMap.Length < lengthNeeded)
                    {
                        clientsMap.Resize(lengthNeeded, NativeArrayOptions.ClearMemory);
                    }

                    clientsMap.ElementAt(evt.Id.Value).ConnectionEntity = evt.ConnectionEntity;
                }

                if (evt.State == ConnectionState.State.Disconnected)
                {
                    var networkId = evt.Id.Value;
                    string disconnectedPlayer = $"Client {networkId}";
                    if (_joinedClientLookup.HasComponent(evt.ConnectionEntity))
                    {
                        string joinedName = _joinedClientLookup[evt.ConnectionEntity].PlayerName.ToString();
                        if (!string.IsNullOrWhiteSpace(joinedName))
                        {
                            disconnectedPlayer = joinedName;
                        }
                    }

                    Debug.Log($"[Server] {disconnectedPlayer} Disconnected");

                    // Find and destroy the player character entity by querying for its GhostOwner.
                    foreach (var (ghostOwner, entity) in SystemAPI.Query<RefRO<GhostOwner>>().WithEntityAccess())
                    {
                        if (ghostOwner.ValueRO.NetworkId == networkId)
                        {
                            Debug.Log($"[Server] Found and destroying PlayerEntity {entity} for disconnected client {networkId}.");
                            ecb.DestroyEntity(entity);
                            break;
                        }
                    }

                    // Find and destroy the clientInputEntity by querying for its PlayerCommandTarget.
                    foreach (var (commandTarget, entity) in SystemAPI.Query<RefRO<PlayerCommandTarget>>().WithEntityAccess())
                    {
                        if (commandTarget.ValueRO.NetworkId == networkId)
                        {
                            Debug.Log($"[Server] Found and destroying ClientInputEntity {entity} for disconnected client {networkId}.");
                            ecb.DestroyEntity(entity);
                            break;
                        }
                    }

                    RemovePlayerFromLeaderboard(networkId);
                    state.World.GetExistingSystemManaged<ServerPlayerMovementSystem>()?.RemoveShelter(networkId);
                    state.World.GetExistingSystemManaged<PlayerRunModifierStoreSystem>()
                        ?.Remove(networkId);
                    // A connection can fail before its map entry has completed setup.
                    // Treat that as a normal disconnect instead of throwing while cleaning up.
                    if ((uint)networkId < (uint)clientsMap.Length)
                    {
                        clientsMap.ElementAt(networkId) = default;
                    }
                }
            }

            // Entities created via ECB have temporary Entity IDs. Need to refresh this index lookup. So patch them.
            for (var i = clientsMap.Length - 1; i >= 0; --i)
            {
                ref var map = ref clientsMap.ElementAt(i);
                if (map.OwnerNetworkId.Value == default)
                {
                    break;
                }

                ref var dest = ref clientsMap.ElementAt(map.OwnerNetworkId.Value);
                Patch(map.PlayerEntity, ref dest.PlayerEntity);
                Patch(map.CharacterControllerEntity, ref dest.CharacterControllerEntity);
                map = default;

                static void Patch(Entity possibleRemapValue, ref Entity destination)
                {
                    if (possibleRemapValue != Entity.Null)
                    {
                        destination = possibleRemapValue;
                    }
                }

                ;
            }
        }

        Entity GetChildWithComponent<T>(EntityManager em, Entity parentEntity)
            where T : unmanaged, IComponentData
        {
            if (!em.HasComponent<Child>(parentEntity))
            {
                return Entity.Null;
            }

            var children = em.GetBuffer<Child>(parentEntity);
            foreach (var child in children)
            {
                if (em.HasComponent<T>(child.Value))
                    return child.Value;
            }

            return Entity.Null;
        }
        
        [BurstDiscard]
        private void AddDeathToLeaderboard(int networkId)
        {
            LeaderboardManager.ServerInstance?.AddDeath(networkId);
        }
        
        // Add near the top of the struct/class:
        [BurstDiscard]
        private void AddPlayerToLeaderboard(int networkId, FixedString64Bytes playerName)
        {
            LeaderboardManager.AddPlayer(networkId, playerName);
        }
        
        [BurstDiscard]
        private void RemovePlayerFromLeaderboard(int networkId)
        {
            LeaderboardManager.ServerInstance?.RemovePlayer(networkId);
        }

        private void SpawnPlayerCharacter(ref SystemState state, EntityCommandBuffer ecb, Entity connectionEntity, FixedString64Bytes playerName, int characterIndex)
        {
            var playerEntityPrefabs = SystemAPI.GetSingleton<PlayerEntityPrefabs>();
            var ownerNetworkId = SystemAPI.GetComponent<NetworkId>(connectionEntity);
            
            // Instantiate the client input entity
            var clientInputEntity = ecb.Instantiate(playerEntityPrefabs.ClientInputEntityPrefab);
            ecb.SetComponent(clientInputEntity, new GhostOwner { NetworkId = ownerNetworkId.Value });
            ecb.SetComponent(connectionEntity, new CommandTarget { targetEntity = clientInputEntity });
            ecb.AddBuffer<ClientCommandInput>(clientInputEntity);
            ecb.SetComponent(clientInputEntity, new PlayerCommandTarget { NetworkId = ownerNetworkId.Value });

            // Instantiate the player entity
            var playerEntityPrefab = playerEntityPrefabs.PlayerRifleEntityPrefab;
            var playerEntity = ecb.Instantiate(playerEntityPrefab);
            var modifierStore = state.World.GetExistingSystemManaged<PlayerRunModifierStoreSystem>();
            PlayerModifierStacks modifiers = modifierStore != null
                ? modifierStore.GetOrCreate(ownerNetworkId.Value)
                : default;

            // Every player starts with the automatic rifle. Weapon selection is handled in-game.
            var weaponId = WeaponManager.PrimaryWeaponId;
            
            var primaryProfile = WeaponManager.Instance.ResolveRuntimeProfile(
                weaponId, in modifiers);
            var secondaryProfile = WeaponManager.Instance.ResolveRuntimeProfile(
                WeaponManager.SecondaryWeaponId, in modifiers);
            int magazineSize = primaryProfile.SourceProfile != null
                ? primaryProfile.MagazineSize
                : 30;
            var playerEffects = PlayerEffectResolver.Resolve(in modifiers,
                WeaponManager.Instance.CardModifierCatalog);
            var rules = GameSettings.Instance?.HostRules ?? CustomGameRules.Default;
            float shieldMaximum = GraceShieldState.DefaultMaximum * rules.ShieldHealthMultiplier;
            float normalMaximumHealth = FirstPersonController.DefaultNormalMaxHealth * rules.HealthMultiplier *
                (1f + playerEffects.HealthBonus);
            var initialControllerState = new FirstPersonController.ControllerState();
            initialControllerState.PrimaryWeaponAmmo = magazineSize;
            initialControllerState.SecondaryWeaponAmmo = secondaryProfile.SourceProfile != null
                ? secondaryProfile.MagazineSize
                : 0;

            ecb.SetComponent(playerEntity, new GhostOwner { NetworkId = ownerNetworkId.Value });
            ecb.SetComponent(playerEntity, modifiers);
            ecb.AddComponent(playerEntity, new PlayerClientCommandInputLookup { ClientCommandInputEntity = clientInputEntity });
            ecb.SetComponent(playerEntity, new PredictedPlayerGhost
            {
                InputIndex = 0,
                MaxHealth = normalMaximumHealth,
                NormalSizeHealth = normalMaximumHealth,
                BaseHealthMultiplier = rules.HealthMultiplier,
                CurrentHealth = normalMaximumHealth,
                SizeState = FirstPersonController.NormalSizeState,
                ControllerState = initialControllerState,
                EquippedWeaponID = weaponId,
                CurrentAmmo = magazineSize,
                SecondaryWeaponCooldown = secondaryProfile.SourceProfile != null
                    ? secondaryProfile.FireInterval
                    : 0f,
                MaxReflectCharges = 1 + playerEffects.ExtraReflectCharges,
                ReflectCharges = 1 + playerEffects.ExtraReflectCharges,
                GraceShieldAmount = shieldMaximum,
                GraceShieldMaximum = shieldMaximum,
                GraceShieldRechargeDelayRemaining = 0f
            });
            ecb.AddComponent(playerEntity, new GraceShieldState
            {
                Amount = shieldMaximum,
                Maximum = shieldMaximum,
                RechargeDelayRemaining = 0f
            });
            ecb.AddComponent(playerEntity, new PlayerCharacterInitialized());
            ecb.SetComponentEnabled<PlayerCharacterInitialized>(playerEntity, false);

            if (FindSpawnPoint(ref state, out var spawnPoint))
            {
                ecb.SetComponent(playerEntity, new LocalTransform { Position = spawnPoint.Position, Rotation = spawnPoint.Rotation, Scale = 1.0f });
            }

            ecb.SetComponent(playerEntity, new GhostGameObjectGuid { Guid = GhostGameObject.GenerateRandomHash() });
            ecb.SetComponent(playerEntity, new PlayerGhost.PlayerData { Name = playerName });

            // Update the clients map
            var clientsMap = SystemAPI.GetSingletonBuffer<ClientsMap>();
            clientsMap.ElementAt(ownerNetworkId.Value).PlayerEntity = playerEntity;

            var joinedClient = new JoinedClient
            {
                PlayerEntity = playerEntity,
                PlayerName = playerName,
                CharacterIndex = characterIndex
            };
            if (SystemAPI.HasComponent<JoinedClient>(connectionEntity))
            {
                // This also replaces the null PlayerEntity stored while a late
                // joiner was spectating the previous round.
                ecb.SetComponent(connectionEntity, joinedClient);
            }
            else
            {
                ecb.AddComponent(connectionEntity, joinedClient);
            }

            ecb.AppendToBuffer(connectionEntity, new LinkedEntityGroup { Value = playerEntity });
            if (!SystemAPI.HasComponent<NetworkStreamInGame>(connectionEntity))
                ecb.AddComponent(connectionEntity, new NetworkStreamInGame());
        }

        private void RegisterSpectatingClient(EntityCommandBuffer ecb,
            Entity connectionEntity, FixedString64Bytes playerName,
            int characterIndex)
        {
            // A player joining after combat has started belongs to the match, but
            // must not create a combatant part-way through the current round. The
            // round director will include this connection when it queues everyone
            // for the next round's respawn.
            ecb.AddComponent(connectionEntity, new JoinedClient
            {
                PlayerEntity = Entity.Null,
                PlayerName = playerName,
                CharacterIndex = characterIndex
            });
            ecb.AddComponent(connectionEntity, new NetworkStreamInGame());
            SendRespawnState(ecb, connectionEntity, false, 0f, joinedAsSpectator: true);
        }

        [BurstDiscard]
        private static bool MustSpectateUntilNextRound()
        {
            RoundPhase phase = LeaderboardManager.ServerInstance?.Phase ??
                               RoundPhase.WaitingForPlayers;
            return phase is RoundPhase.Combat or RoundPhase.Drafting or
                RoundPhase.MatchEnded;
        }

        void HandlePlayerDeathAndRespawn(ref SystemState state, EntityCommandBuffer ecb)
        {
            var clientsMap = SystemAPI.GetSingletonBuffer<ClientsMap>();

            // Account for death immediately and retain the ghost for presentation.
            foreach (var (playerGhost, ghostOwner, transform, entity) in
                     SystemAPI.Query<RefRW<PredictedPlayerGhost>, RefRO<GhostOwner>, RefRO<LocalTransform>>()
                         .WithEntityAccess())
            {
                if (playerGhost.ValueRO.CurrentHealth <= 0f)
                {
                    if (SystemAPI.HasComponent<DeadPlayerPresentation>(entity))
                        continue;

                    var networkId = ghostOwner.ValueRO.NetworkId;
                    var connectionEntity = clientsMap[ghostOwner.ValueRO.NetworkId].ConnectionEntity;
                    // Weapon kills have already been reported by the damage system.
                    // This also captures environmental and self-inflicted deaths.
                    LeaderboardManager.ServerInstance?.AddDeath(networkId);

                    // In the round-card mode a death eliminates the player until every
                    // draft pick is complete. The round director queues all players at
                    // once when the next round is ready to begin.
                    bool shouldRespawnNow =
                        LeaderboardManager.ShouldScheduleImmediateRespawn(networkId);
                    if (shouldRespawnNow &&
                        !SystemAPI.HasComponent<PendingRespawn>(connectionEntity))
                    {
                        Debug.Log($"[Server] Player {entity} has died. Starting respawn timer for connection {connectionEntity}.");
                        ecb.AddComponent(connectionEntity, new PendingRespawn
                        {
                            RespawnTimer = RespawnDelay
                        });
                        SendRespawnState(ecb, connectionEntity, true, RespawnDelay);

                    }
                    else if (!shouldRespawnNow)
                    {
                        Debug.Log($"[Server] Player {networkId} is eliminated until the next round.");
                    }

                    if (!playerGhost.ValueRO.WasKilledByOpponent(networkId))
                    {
                        DespawnPlayer(ref state, ecb, entity);
                        continue;
                    }

                    byte variant;
                    if (SystemAPI.HasComponent<LastDeathVariant>(connectionEntity))
                    {
                        var last = SystemAPI.GetComponentRW<LastDeathVariant>(connectionEntity);
                        variant = (byte)(1 - last.ValueRO.Value);
                        last.ValueRW.Value = variant;
                    }
                    else
                    {
                        variant = (byte)(Unity.Mathematics.math.hash(new Unity.Mathematics.uint2(
                            playerGhost.ValueRO.LastHitTick, unchecked((uint)networkId))) & 1u);
                        ecb.AddComponent(connectionEntity, new LastDeathVariant { Value = variant });
                    }
                    playerGhost.ValueRW.DeathVariant = variant;
                    ecb.AddComponent(entity, new DeadPlayerPresentation { Remaining = DeathPresentationLifetime });
                }
            }

            foreach (var (presentation, entity) in SystemAPI.Query<RefRW<DeadPlayerPresentation>>()
                         .WithEntityAccess())
            {
                presentation.ValueRW.Remaining -= SystemAPI.Time.DeltaTime;
                if (presentation.ValueRO.Remaining > 0f)
                    continue;

                DespawnPlayer(ref state, ecb, entity);
            }

            // --- Part 2: Countdown Timers and Respawn Players ---
            foreach (var (pendingRespawn, connection, entity) in
                     SystemAPI.Query<RefRW<PendingRespawn>, RefRO<NetworkId>>().WithEntityAccess())
            {
                if (LeaderboardManager.ServerInstance?.Phase is RoundPhase.Drafting or RoundPhase.MatchEnded)
                    continue;

                pendingRespawn.ValueRW.RespawnTimer -= SystemAPI.Time.DeltaTime;

                if (pendingRespawn.ValueRO.RespawnTimer <= 0f)
                {
                    Debug.Log($"[Server] Respawning player for connection {entity}.");
                    SendRespawnState(ecb, entity, false, RespawnDelay);

                    if (_joinedClientLookup.HasComponent(entity))
                    {
                        var joinedClientData = _joinedClientLookup[entity];

                        // Call the spawn function again
                        SpawnPlayerCharacter(ref state, ecb, entity, joinedClientData.PlayerName, joinedClientData.CharacterIndex);

                        // Remove the timer component
                        ecb.RemoveComponent<PendingRespawn>(entity);
                    }
                    else
                    {
                        // This would indicate a problem, but we handle it safely.
                        Debug.LogError($"Connection entity {entity} is pending respawn but has no JoinedClient data!");
                        ecb.RemoveComponent<PendingRespawn>(entity);
                    }
                }
            }
        }

        private static void DespawnPlayer(ref SystemState state, EntityCommandBuffer ecb, Entity entity)
        {
            var manager = state.EntityManager;
            if (manager.HasComponent<PlayerClientCommandInputLookup>(entity))
            {
                var input = manager.GetComponentData<PlayerClientCommandInputLookup>(entity).ClientCommandInputEntity;
                if (manager.Exists(input))
                    ecb.DestroyEntity(input);
            }
            ecb.DestroyEntity(entity);
        }

        private static void SendRespawnState(EntityCommandBuffer ecb,
            Entity connectionEntity, bool isRespawning, float duration, bool joinedAsSpectator = false)
        {
            var rpcEntity = ecb.CreateEntity();
            ecb.AddComponent(rpcEntity, new PlayerRespawnStateRpc
            {
                IsRespawning = isRespawning ? (byte)1 : (byte)0,
                Duration = duration,
                JoinedAsSpectator = joinedAsSpectator ? (byte)1 : (byte)0
            });
            ecb.AddComponent(rpcEntity, new SendRpcCommandRequest
            {
                TargetConnection = connectionEntity
            });
        }

        void HandleJoinRequests(ref SystemState state, Entity gameplayMapsEntity, PlayerEntityPrefabs playerEntityPrefabs, EntityCommandBuffer ecb)
        {
            int joinedPlayerCount = 0;
            var activeNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var joinedClient in SystemAPI.Query<RefRO<JoinedClient>>())
            {
                joinedPlayerCount++;
                string activeName = joinedClient.ValueRO.PlayerName.ToString().Trim();
                if (!string.IsNullOrWhiteSpace(activeName))
                    activeNames.Add(activeName);
            }

            foreach (var (request, rpcReceive, entity) in
                     SystemAPI.Query<RefRO<ClientJoinRequestRpc>, RefRW<ReceiveRpcCommandRequest>>().WithEntityAccess())
            {
                Entity connection = rpcReceive.ValueRW.SourceConnection;
                string requestedName = GameSettings.LimitPlayerName(
                    request.ValueRO.PlayerName.ToString().Trim()).TrimEnd();
                string clientBuildVersion = request.ValueRO.BuildVersion.ToString();

                if (request.ValueRO.GameProtocolVersion != NetworkCompatibility.GameProtocolVersion ||
                    !string.Equals(clientBuildVersion, Application.version, StringComparison.Ordinal))
                {
                    RejectConnection(ref state, ecb, connection,
                        $"Client/server version mismatch (client {clientBuildVersion}, server {Application.version})");
                }
                else if (joinedPlayerCount >= GameManager.MaxPlayer)
                {
                    RejectConnection(ref state, ecb, connection, "Server Full");
                }
                else if (string.IsNullOrWhiteSpace(requestedName))
                {
                    RejectConnection(ref state, ecb, connection, "Player name cannot be empty");
                }
                else if (activeNames.Contains(requestedName))
                {
                    RejectConnection(ref state, ecb, connection,
                        $"Player name '{requestedName}' is already in use");
                }
                else if (SystemAPI.HasComponent<NetworkId>(connection) &&
                         !SystemAPI.HasComponent<NetworkStreamInGame>(connection))
                {
                    var acceptedName = new FixedString64Bytes();
                    acceptedName.CopyFromTruncated(requestedName);
                    var ownerNetworkId = SystemAPI.GetComponent<NetworkId>(connection);
                    if (MustSpectateUntilNextRound())
                    {
                        RegisterSpectatingClient(ecb, connection, acceptedName,
                            request.ValueRO.CharacterIndex);
                        Debug.Log($"[Server] {acceptedName} joined during an active " +
                                  "round and will spectate until the next round.");
                    }
                    else
                    {
                        SpawnPlayerCharacter(ref state, ecb, connection, acceptedName,
                            request.ValueRO.CharacterIndex);
                    }

                    AddPlayerToLeaderboard(ownerNetworkId.Value, acceptedName);
                    activeNames.Add(requestedName);
                    joinedPlayerCount++;
                }

                ecb.DestroyEntity(entity);
            }
        }

        static void RejectConnection(ref SystemState state, EntityCommandBuffer ecb,
            Entity connection,
            string reason)
        {
            var rpcEntity = ecb.CreateEntity();
            var notice = new ServerDisconnectNoticeRpc();
            notice.Reason.CopyFromTruncated(reason);
            ecb.AddComponent(rpcEntity, notice);
            ecb.AddComponent(rpcEntity, new SendRpcCommandRequest
            {
                TargetConnection = connection
            });
            var pendingDisconnect = new PendingServerDisconnect
            {
                SecondsRemaining = 0.5f
            };
            if (state.EntityManager.HasComponent<PendingServerDisconnect>(connection))
                ecb.SetComponent(connection, pendingDisconnect);
            else
                ecb.AddComponent(connection, pendingDisconnect);
            Debug.LogWarning($"[Server] Rejected connection: {reason}");
        }

        void HandleKickRequests(ref SystemState state, EntityCommandBuffer ecb)
        {
            foreach (var (request, entity) in
                     SystemAPI.Query<RefRO<ServerKickRequest>>().WithEntityAccess())
            {
                string reason = request.ValueRO.Reason.ToString();
                if (string.IsNullOrWhiteSpace(reason))
                    reason = "Kicked by server";

                RejectConnection(ref state, ecb, entity, reason);
                ecb.RemoveComponent<ServerKickRequest>(entity);
            }
        }

        void HandlePendingDisconnects(ref SystemState state, EntityCommandBuffer ecb)
        {
            foreach (var (pending, entity) in
                     SystemAPI.Query<RefRW<PendingServerDisconnect>>().WithEntityAccess())
            {
                pending.ValueRW.SecondsRemaining -= SystemAPI.Time.DeltaTime;
                if (pending.ValueRO.SecondsRemaining <= 0f &&
                    !SystemAPI.HasComponent<NetworkStreamRequestDisconnect>(entity))
                {
                    ecb.AddComponent(entity, new NetworkStreamRequestDisconnect
                    {
                        Reason = NetworkStreamDisconnectReason.ConnectionClose
                    });
                    ecb.RemoveComponent<PendingServerDisconnect>(entity);
                }
            }
        }

        [BurstDiscard]
        private bool FindSpawnPoint(ref SystemState state, out LocalToWorld spawnPoint)
        {
            var spawnPointsQuery = SystemAPI.QueryBuilder().WithAll<SpawnPoint, LocalToWorld>().Build();
            var spawnPoints = spawnPointsQuery.ToComponentDataArray<LocalToWorld>(Allocator.Temp);
            var livingPlayersQuery = SystemAPI.QueryBuilder()
                .WithAll<PredictedPlayerGhost, LocalTransform>().Build();
            var livingPlayerTransforms = livingPlayersQuery
                .ToComponentDataArray<LocalTransform>(Allocator.Temp);
            ref FixedRandom random = ref SystemAPI.GetSingletonRW<FixedRandom>().ValueRW;

            if (spawnPoints.Length == 0)
            {
                spawnPoint = default;
                spawnPoints.Dispose();
                livingPlayerTransforms.Dispose();
                return false;
            }

            // Shuffle the list to ensure that if multiple points have the same low number
            // of players, the choice among them is still random.
            for (int i = spawnPoints.Length - 1; i > 0; i--)
            {
                int k = random.Random.NextInt(0, i + 1);
                (spawnPoints[k], spawnPoints[i]) = (spawnPoints[i], spawnPoints[k]);
            }

            int bestSpawnPointIndex = 0;
            float bestMinimumDistanceSq = float.NegativeInfinity;
            float requiredDistanceSq = MinimumSpawnSeparation * MinimumSpawnSeparation;

            for (int i = 0; i < spawnPoints.Length; i++)
            {
                Vector3 candidate = spawnPoints[i].Position;
                int numColliders = UnityEngine.Physics.OverlapSphereNonAlloc(candidate,
                    MinimumSpawnSeparation,
                    _overlapColliders, LayerMask.GetMask("ServerPlayer"));
                float minimumDistanceSq = float.MaxValue;
                foreach (var playerTransform in livingPlayerTransforms)
                {
                    minimumDistanceSq = Mathf.Min(minimumDistanceSq,
                        (candidate - (Vector3)playerTransform.Position).sqrMagnitude);
                }

                foreach (Vector3 reservedPosition in _reservedSpawnPositions)
                {
                    minimumDistanceSq = Mathf.Min(minimumDistanceSq,
                        (candidate - reservedPosition).sqrMagnitude);
                }

                bool hasReservedConflict = minimumDistanceSq < requiredDistanceSq;
                if (numColliders == 0 && !hasReservedConflict)
                {
                    bestSpawnPointIndex = i;
                    break;
                }

                // If every point is occupied, choose the one furthest from all live
                // and already-queued players instead of stacking at index zero.
                float score = minimumDistanceSq - numColliders * requiredDistanceSq;
                if (score > bestMinimumDistanceSq)
                {
                    bestMinimumDistanceSq = score;
                    bestSpawnPointIndex = i;
                }
            }

            spawnPoint = spawnPoints[bestSpawnPointIndex];
            _reservedSpawnPositions.Add(spawnPoint.Position);
            spawnPoints.Dispose();
            livingPlayerTransforms.Dispose();
            return true;
        }
    }
}
