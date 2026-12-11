using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using Unity.NetCode;
using UnityEngine;
using Unity.MP_FPS;
using Unity.MP_FPS.Cards;
using Unity.MP_FPS.UI;

// The leaderboard ghost also owns the authoritative round and card-draft state.
// Keeping the state here means the draft remains available after a player's ghost
// has been destroyed for the rest of the round.
namespace Gameplay.Leaderboard
{
    [ResetOnPlayMode(resetMethod: "ResetStaticState")]
    public class LeaderboardManager : GhostMonoBehaviour, IUpdateServer, IUpdateClient
    {
        public static LeaderboardManager ServerInstance { get; private set; }
        public static LeaderboardManager ClientInstance { get; private set; }

        private const float FinalMatchRestartDelay = 8f;
        private const float PickRevealDuration = 1.15f;

        private RoundPhase _phase = RoundPhase.WaitingForPlayers;
        private int _currentRound;
        private bool _matchEnded;
        private float _matchRestartTimeRemaining;
        private FixedString64Bytes _winnerName;

        private readonly HashSet<int> _eliminatedThisRound = new();
        private readonly List<int> _finishingOrder = new();
        private struct DraftTurnEntry
        {
            public int NetworkId;
            public bool IsLateJoinCatchUp;
            public int CatchUpPickNumber;
            public int CatchUpPickTotal;
            public FixedString64Bytes ReferenceLoserName;
        }

        private readonly List<DraftTurnEntry> _draftOrder = new();
        private readonly HashSet<int> _lateJoinersAwaitingCatchUp = new();
        // Connected players who were not contestants when the current round began.
        // They may spectate and receive catch-up picks, but never participate in
        // survivor counting or winner selection until BeginNextRound clears this set.
        private readonly HashSet<int> _waitingForNextRound = new();
        private readonly List<CardModifierDefinition> _currentOffers = new();
        private int _draftIndex;
        private int _matchDraftSeed;
        private int _draftOfferSequence;
        private uint _draftTurnRevision;
        private bool _draftTurnClosed;
        private int _activeDraftNetworkId = -1;
        private float _draftSecondsRemaining;
        private float _draftSyncTimer;
        private float _pickRevealTimer;
        private bool _beginDraftPending;
        private bool _isOpeningDraft;
        private bool _respawnAllAfterOpeningDraft;
        private bool _preparePlayersPending;
        private float _roundStartTimer;
        private bool _finalAnnouncementPending;
        private float _finalSyncTimer;
        private float _roundStateSyncTimer;

        // Client presentation state. RPCs update these even while the local player is dead.
        private int _localNetworkId = -1;
        private readonly int[] _offeredCardIds = { -1, -1, -1, -1, -1 };
        private FixedString64Bytes _activeDraftPlayerName;
        private bool _activeDraftIsLateJoinCatchUp;
        private int _activeCatchUpPickNumber;
        private int _activeCatchUpPickTotal;
        private FixedString64Bytes _activeCatchUpReferenceLoserName;
        private FixedString128Bytes _lastPickMessage;
        private DraftPickRequestRpc? _pendingClientPick;
        private bool _pendingLobbyStartRequest;
        private int? _pendingSoloTestStart;
        private readonly Queue<CardTestChangeRequestRpc>
            _pendingCardTestChanges = new();

        public bool IsMatchEnded => _matchEnded;
        public bool IsDrafting => _phase == RoundPhase.Drafting;
        public bool IsPreparingRound => _phase == RoundPhase.PreparingRound;
        public bool IsLocalDraftTurn => IsDrafting && _localNetworkId >= 0 &&
                                        _activeDraftNetworkId == _localNetworkId;
        public RoundPhase Phase => _phase;
        public int CurrentRound => _currentRound;
        public int RoundWinsToWin => GetRules().RoundWinsToWin;
        public int OfferPointBudget => GetRules().OfferPointBudget;
        public int CurrentOfferPointTotal
        {
            get
            {
                int total = 0;
                for (int i = 0; i < _offeredCardIds.Length; i++)
                {
                    CardModifierDefinition card = GetCardDefinition(
                        _offeredCardIds[i]);
                    if (card != null) total += card.DraftPointCost;
                }

                return total;
            }
        }
        public int ActiveDraftNetworkId => _activeDraftNetworkId;
        public string ActiveDraftPlayerName => _activeDraftPlayerName.ToString();
        public bool IsOpeningDraft => _isOpeningDraft;
        public bool IsLateJoinCatchUpDraft => _activeDraftIsLateJoinCatchUp;
        public int CatchUpPickNumber => _activeCatchUpPickNumber;
        public int CatchUpPickTotal => _activeCatchUpPickTotal;
        public string CatchUpReferenceLoserName =>
            _activeCatchUpReferenceLoserName.ToString();
        public string LastPickMessage => _lastPickMessage.ToString();
        public float DraftSecondsRemaining => _draftSecondsRemaining;
        public float RoundStartTimeRemaining => _roundStartTimer;
        public string WinnerName => _winnerName.ToString();
        public float MatchRestartTimeRemaining => _matchRestartTimeRemaining;
        public float MatchTimeRemaining => 0f;
        public int LocalNetworkId => _localNetworkId;
        public bool IsWaitingInLobby => _phase == RoundPhase.WaitingForPlayers;
        public bool BlocksGameplayInput => _phase is RoundPhase.WaitingForPlayers
            or RoundPhase.PreparingRound or RoundPhase.Drafting;
        public int LobbyPlayerCount => GetLobbyPlayerCount();
        public bool IsLocalLobbyHost => IsWaitingInLobby &&
                                        _localNetworkId >= 0 &&
                                        _localNetworkId == GetLobbyHostNetworkId();
        public bool CanLocalPlayerStartLobby => IsLocalLobbyHost &&
                                                LobbyPlayerCount >= 2;
        private static readonly bool CardTestingRequested =
            System.Array.Exists(System.Environment.GetCommandLineArgs(), arg => arg == "-enableCardTesting");
        private bool _cardTestingEnabledByHost;
        private bool ServerAllowsCardTesting
        {
            get
            {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                return true;
#else
                return CardTestingRequested || _cardTestingEnabledByHost;
#endif
            }
        }
        private bool _serverAllowsCardTesting;
        public static bool CardTestingEnabled => ClientInstance != null &&
            (ClientInstance._serverAllowsCardTesting ||
             (ServerInstance != null && ServerInstance.ServerAllowsCardTesting));

        internal bool CanForceStartSoloTest => IsLocalLobbyHost &&
            LobbyPlayerCount == 1 && ServerInstance != null &&
            ServerInstance.ServerAllowsCardTesting;

        internal bool RequestSoloTestStart()
        {
            if (!CanForceStartSoloTest)
                return false;

            ServerInstance._pendingSoloTestStart = _localNetworkId;
            return true;
        }

        internal static void EnableCardTestingForLocalHost()
        {
            if (ServerInstance == null || ClientInstance == null)
                return;

            ServerInstance._cardTestingEnabledByHost = true;
            ServerInstance._roundStateSyncTimer = 0f;
        }

        private struct KillInfo
        {
            public int KillerId;
            public int VictimId;
        }

        private readonly Queue<KillInfo> _killQueue = new();
        private readonly Queue<FixedString64Bytes> _joinedQueue = new();
#pragma warning disable UDR0001
        private static Queue<(int networkId, FixedString64Bytes playerName)> _pendingPlayers =
            new();
#pragma warning restore UDR0001

        protected static void ResetStaticState()
        {
            ServerInstance = null;
            ClientInstance = null;
            _pendingPlayers = new Queue<(int, FixedString64Bytes)>();
        }

        public struct PlayerScoreEntry : IBufferElementData
        {
            [GhostField] public int NetworkId;
            [GhostField] public FixedString64Bytes PlayerName;
            [GhostField] public int Kills;
            [GhostField] public int Deaths;
            [GhostField] public int RoundWins;
            [GhostField] public PlayerModifierStacks HeldCards;
        }

        public override void OnGhostLinked()
        {
            if (Role == MultiplayerRole.Server)
            {
                ServerInstance = this;
            }
            else
            {
                ClientInstance = this;
                RefreshLocalNetworkId();
            }
        }

        private void OnDestroy()
        {
            if (ServerInstance == this) ServerInstance = null;
            if (ClientInstance == this) ClientInstance = null;
        }

        public static void AddPlayer(int networkId, FixedString64Bytes playerName)
        {
            _pendingPlayers.Enqueue((networkId, playerName));
        }

        public static bool ShouldScheduleImmediateRespawn(int networkId)
        {
            return ServerInstance == null ||
                   ServerInstance._phase == RoundPhase.WaitingForPlayers ||
                   ServerInstance._phase == RoundPhase.Combat &&
                   !ServerInstance._eliminatedThisRound.Contains(networkId) &&
                   !ServerInstance._waitingForNextRound.Contains(networkId);
        }

        public int GetOfferedCardId(int index)
        {
            return index >= 0 && index < _offeredCardIds.Length
                ? _offeredCardIds[index]
                : -1;
        }

        public CardModifierDefinition GetCardDefinition(int cardId)
        {
            return WeaponManager.Instance != null
                ? WeaponManager.Instance.CardModifierCatalog?.FindById(cardId)
                : null;
        }

        public bool CanApplyDraftCardToTarget(CardModifierDefinition card,
            ModifierTarget target)
        {
            return card != null && card.Allows(target);
        }

        public void RequestDraftPick(int cardId, ModifierTarget target)
        {
            if (Role == MultiplayerRole.Server || !IsLocalDraftTurn ||
                cardId <= 0 || target == ModifierTarget.None)
            {
                return;
            }

            _pendingClientPick = new DraftPickRequestRpc
            {
                TurnRevision = _draftTurnRevision,
                CardId = cardId,
                Target = (byte)target
            };
        }

        public void RequestLobbyStart()
        {
            if (Role == MultiplayerRole.Server || !CanLocalPlayerStartLobby)
            {
                return;
            }

            _pendingLobbyStartRequest = true;
        }

        public void RequestCardTestChange(int cardId, ModifierTarget target,
            int delta)
        {
            if (!CardTestingEnabled || Role == MultiplayerRole.Server ||
                _localNetworkId < 0 || cardId <= 0 ||
                target == ModifierTarget.None || delta == 0)
            {
                return;
            }

            _pendingCardTestChanges.Enqueue(new CardTestChangeRequestRpc
            {
                CardId = cardId,
                Target = (byte)target,
                Delta = (sbyte)Mathf.Clamp(delta, -1, 1)
            });
        }

        public void RemovePlayer(int networkId)
        {
            if (Role != MultiplayerRole.Server || GhostGameObject == null ||
                !GhostGameObject.IsGhostLinked() || !GhostGameObject.World.IsCreated)
            {
                return;
            }

            var buffer = GhostGameObject.GetGhostDynamicBuffer<PlayerScoreEntry>();
            for (int i = 0; i < buffer.Length; i++)
            {
                if (buffer[i].NetworkId != networkId) continue;
                buffer.RemoveAt(i);
                break;
            }

            _eliminatedThisRound.Remove(networkId);
            _finishingOrder.Remove(networkId);
            _draftOrder.RemoveAll(entry => entry.NetworkId == networkId);
            _lateJoinersAwaitingCatchUp.Remove(networkId);
            _waitingForNextRound.Remove(networkId);
        }

        public void AddKill(int killer, int victim)
        {
            if (Role != MultiplayerRole.Server || GhostGameObject == null ||
                !GhostGameObject.IsGhostLinked() || !GhostGameObject.World.IsCreated ||
                _phase != RoundPhase.Combat)
            {
                return;
            }

            var buffer = GhostGameObject.GetGhostDynamicBuffer<PlayerScoreEntry>();
            IncrementKills(buffer, killer);
            IncrementDeaths(buffer, victim);
            AnnounceKillFeed(killer, victim);
            RecordElimination(victim, killer, buffer);
        }

        public void AddDeath(int networkId)
        {
            if (Role != MultiplayerRole.Server || GhostGameObject == null ||
                !GhostGameObject.IsGhostLinked() || _phase != RoundPhase.Combat ||
                _eliminatedThisRound.Contains(networkId))
            {
                return;
            }

            var buffer = GhostGameObject.GetGhostDynamicBuffer<PlayerScoreEntry>();
            IncrementDeaths(buffer, networkId);
            RecordElimination(networkId, -1, buffer);
        }

        public void AnnouncePlayerJoined(FixedString64Bytes playerName)
        {
            _joinedQueue.Enqueue(playerName);
        }

        public List<PlayerScoreEntry> GetScores()
        {
            var scores = new List<PlayerScoreEntry>();
            if (GhostGameObject != null && GhostGameObject.IsGhostLinked())
            {
                var buffer = GhostGameObject.GetGhostDynamicBuffer<PlayerScoreEntry>();
                foreach (var entry in buffer) scores.Add(entry);
            }

            return scores;
        }

        public void UpdateServer(float deltaTime)
        {
            if (!GhostGameObject.IsGhostLinked()) return;

            var buffer = GhostGameObject.GetGhostDynamicBuffer<PlayerScoreEntry>();
            ProcessPendingPlayers(buffer);
            ProcessAnnouncements(buffer);

            if (_pendingSoloTestStart is int soloHostId)
            {
                _pendingSoloTestStart = null;
                if (ServerAllowsCardTesting && _phase == RoundPhase.WaitingForPlayers &&
                    buffer.Length == 1 && soloHostId == GetLobbyHostNetworkId(buffer))
                {
                    BeginOpeningDraft(buffer, false);
                }
            }

            while (GhostGameObject.ConsumeDirectedRPC(out DraftPickRequestRpc request, out var draftConnection))
            {
                if (request.TurnRevision == _draftTurnRevision &&
                    World.EntityManager.HasComponent<NetworkId>(draftConnection))
                {
                    int requesterId = World.EntityManager.GetComponentData<NetworkId>(draftConnection).Value;
                    TryApplyDraftPick(requesterId, request.CardId, (ModifierTarget)request.Target);
                }
            }

            while (ConsumeDirectedRPC(out LobbyStartRequestRpc request))
            {
                TryStartLobbyMatch(request.RequesterNetworkId, buffer);
            }

            while (GhostGameObject.ConsumeDirectedRPC(out CardTestChangeRequestRpc request, out var sourceConnection))
            {
                TryApplyCardTestChange(request, sourceConnection);
            }

            _roundStateSyncTimer -= deltaTime;
            if (_roundStateSyncTimer <= 0f)
            {
                RefreshScoreboardCards(buffer);
                BroadcastRoundState();
                _roundStateSyncTimer = 0.5f;
            }

            UpdateRoundState(deltaTime, buffer);
        }

        private void RefreshScoreboardCards(DynamicBuffer<PlayerScoreEntry> scores)
        {
            var store = World.GetExistingSystemManaged<PlayerRunModifierStoreSystem>();
            if (store == null) return;
            for (int i = 0; i < scores.Length; i++)
            {
                var entry = scores[i];
                var held = store.GetOrCreate(entry.NetworkId);
                if (held.Equals(entry.HeldCards)) continue;
                entry.HeldCards = held;
                scores[i] = entry;
            }
        }

        public void UpdateClient(float deltaTime)
        {
            if (!GhostGameObject.IsGhostLinked()) return;
            if (_localNetworkId < 0) RefreshLocalNetworkId();

            if (_pendingClientPick.HasValue)
            {
                SendDirectedRPC(_pendingClientPick.Value);
                _pendingClientPick = null;
            }

            if (_pendingLobbyStartRequest)
            {
                SendDirectedRPC(new LobbyStartRequestRpc
                {
                    RequesterNetworkId = _localNetworkId
                });
                _pendingLobbyStartRequest = false;
            }

            while (_pendingCardTestChanges.Count > 0)
            {
                SendDirectedRPC(_pendingCardTestChanges.Dequeue());
            }

            while (ConsumeRPC(out RoundStateSyncRpc stateRpc))
            {
                _serverAllowsCardTesting = stateRpc.CardTestingAllowed != 0;
                if (stateRpc.DraftTurnRevision < _draftTurnRevision)
                    continue;
                _phase = (RoundPhase)stateRpc.Phase;
                _currentRound = stateRpc.RoundNumber;
                if (_phase == RoundPhase.PreparingRound)
                {
                    _roundStartTimer = stateRpc.SecondsRemaining;
                }
            }

            while (ConsumeRPC(out KillFeedEntryRpc killFeedRpc))
            {
                ActionFeed.Instance?.AnnounceKill(killFeedRpc.KillerName.ToString(),
                    killFeedRpc.VictimName.ToString());
            }

            while (ConsumeRPC(out PlayerJoinedEntryRpc joinRpc))
            {
                ActionFeed.Instance?.AnnouncePlayerJoined(joinRpc.PlayerName.ToString());
            }

            while (ConsumeRPC(out DraftTurnRpc draftRpc))
            {
                // Turn revisions keep increasing when round numbers reset for a rematch.
                if (draftRpc.TurnRevision < _draftTurnRevision ||
                    (draftRpc.TurnRevision == _draftTurnRevision && _draftTurnClosed))
                    continue;

                bool isNewTurn = draftRpc.TurnRevision != _draftTurnRevision;
                _draftTurnRevision = draftRpc.TurnRevision;
                _draftTurnClosed = false;
                _phase = RoundPhase.Drafting;
                _lastPickMessage = default;
                _currentRound = draftRpc.RoundNumber;
                _activeDraftNetworkId = draftRpc.ActiveNetworkId;
                _activeDraftPlayerName = draftRpc.ActivePlayerName;
                _isOpeningDraft = draftRpc.IsOpeningDraft != 0;
                _activeDraftIsLateJoinCatchUp = draftRpc.IsLateJoinCatchUp != 0;
                _activeCatchUpPickNumber = draftRpc.CatchUpPickNumber;
                _activeCatchUpPickTotal = draftRpc.CatchUpPickTotal;
                _activeCatchUpReferenceLoserName =
                    draftRpc.ReferenceLoserName;
                _draftSecondsRemaining = isNewTurn ? draftRpc.SecondsRemaining :
                    Mathf.Min(_draftSecondsRemaining, draftRpc.SecondsRemaining);
                _offeredCardIds[0] = draftRpc.CardId0;
                _offeredCardIds[1] = draftRpc.CardId1;
                _offeredCardIds[2] = draftRpc.CardId2;
                _offeredCardIds[3] = draftRpc.CardId3;
                _offeredCardIds[4] = draftRpc.CardId4;
            }

            while (ConsumeRPC(out CardPickedRpc pickedRpc))
            {
                if (pickedRpc.TurnRevision < _draftTurnRevision)
                    continue;
                _draftTurnRevision = pickedRpc.TurnRevision;
                _draftTurnClosed = true;
                _lastPickMessage = pickedRpc.Message;
                _activeDraftNetworkId = -1;
                _draftSecondsRemaining = 0f;
            }

            while (ConsumeRPC(out RoundPreparingRpc preparingRpc))
            {
                _phase = RoundPhase.PreparingRound;
                _currentRound = preparingRpc.RoundNumber;
                _roundStartTimer = preparingRpc.Delay;
                ClearDraftPresentation();
            }

            while (ConsumeRPC(out RoundStartedRpc startedRpc))
            {
                _phase = RoundPhase.Combat;
                _currentRound = startedRpc.RoundNumber;
                _matchEnded = false;
                _winnerName = default;
                ClearDraftPresentation();
            }

            while (ConsumeRPC(out MatchEndedRpc matchEndedRpc))
            {
                if (matchEndedRpc.DraftTurnRevision < _draftTurnRevision)
                    continue;

                _phase = RoundPhase.MatchEnded;
                _matchEnded = true;
                _winnerName = matchEndedRpc.WinnerName;
                _matchRestartTimeRemaining = matchEndedRpc.RestartDelay;
                ClearDraftPresentation();
            }

            while (ConsumeRPC(out MatchRestartedRpc _))
            {
                _matchEnded = false;
                _winnerName = default;
            }

            if (_phase == RoundPhase.Drafting && _activeDraftNetworkId >= 0)
            {
                _draftSecondsRemaining = Mathf.Max(0f,
                    _draftSecondsRemaining - deltaTime);
            }
            else if (_phase == RoundPhase.PreparingRound)
            {
                _roundStartTimer = Mathf.Max(0f, _roundStartTimer - deltaTime);
            }
            else if (_matchEnded)
            {
                _matchRestartTimeRemaining = Mathf.Max(0f,
                    _matchRestartTimeRemaining - deltaTime);
            }
        }

        private void TryApplyCardTestChange(
            in CardTestChangeRequestRpc request, Entity sourceConnection)
        {
            if (!ServerAllowsCardTesting || request.Delta is not (-1 or 1) ||
                !GhostGameObject.World.EntityManager.HasComponent<NetworkId>(sourceConnection))
            {
                return;
            }

            int requesterId = GhostGameObject.World.EntityManager.GetComponentData<NetworkId>(sourceConnection).Value;

            CardModifierDefinition card = GetCardDefinition(request.CardId);
            ModifierTarget target = (ModifierTarget)request.Target;
            if (card == null || !card.Allows(target))
            {
                return;
            }

            PlayerRunModifierStoreSystem store = GhostGameObject.World
                .GetExistingSystemManaged<PlayerRunModifierStoreSystem>();
            if (store == null)
            {
                return;
            }

            if (request.Delta > 0)
            {
                store.TryApplyCard(requesterId, card, target,
                    out _);
            }
            else
            {
                store.TryRemoveCard(requesterId, card, target,
                    out _);
            }
        }

        private void ProcessPendingPlayers(DynamicBuffer<PlayerScoreEntry> buffer)
        {
            while (_pendingPlayers.Count > 0)
            {
                var (networkId, playerName) = _pendingPlayers.Dequeue();
                bool exists = false;
                for (int i = 0; i < buffer.Length; i++)
                {
                    if (buffer[i].NetworkId == networkId) exists = true;
                }

                if (exists) continue;
                buffer.Add(new PlayerScoreEntry
                {
                    NetworkId = networkId,
                    PlayerName = playerName
                });
                if (_phase == RoundPhase.Combat)
                {
                    _waitingForNextRound.Add(networkId);
                    _lateJoinersAwaitingCatchUp.Add(networkId);
                    Debug.Log($"[Server] Player {networkId} ({playerName}) joined " +
                              "in progress, is waiting for the next round, and will " +
                              "receive catch-up card picks after this round.");
                }
                else if (_phase == RoundPhase.PreparingRound)
                {
                    // The combat round has not started yet, so this player may enter
                    // it normally. They still need catch-up cards after the round.
                    _lateJoinersAwaitingCatchUp.Add(networkId);
                }
                else if (_phase == RoundPhase.Drafting)
                {
                    _waitingForNextRound.Add(networkId);
                    if (_isOpeningDraft)
                    {
                        // The first combat round has not begun. Give this player an
                        // opening pick at the end of the current draft, then spawn
                        // only the players who joined after the lobby closed.
                        _draftOrder.Add(new DraftTurnEntry
                        {
                            NetworkId = networkId
                        });
                    }
                    else
                    {
                        // A late joiner observes the in-progress draft and enters
                        // with everyone else when the following round starts. Append
                        // their catch-up event to the end of this draft.
                        _lateJoinersAwaitingCatchUp.Add(networkId);
                        QueueLateJoinCatchUpTurns(buffer);
                        _preparePlayersPending = true;
                    }
                }
                else if (_phase == RoundPhase.MatchEnded)
                {
                    _waitingForNextRound.Add(networkId);
                }
                AnnouncePlayerJoined(playerName);
                Debug.Log($"[Server] Added player {networkId} ({playerName}) to the round match.");
            }
        }

        private bool TryStartLobbyMatch(int requesterNetworkId,
            DynamicBuffer<PlayerScoreEntry> buffer)
        {
            if (_phase != RoundPhase.WaitingForPlayers || buffer.Length < 2 ||
                requesterNetworkId != GetLobbyHostNetworkId(buffer))
            {
                return false;
            }

            BeginOpeningDraft(buffer, false);
            Debug.Log($"[Server] Lobby host {requesterNetworkId} started the " +
                      $"opening draft with {buffer.Length} players.");
            return true;
        }

        private void BeginOpeningDraft(
            DynamicBuffer<PlayerScoreEntry> buffer, bool respawnAllAfterDraft)
        {
            _matchDraftSeed = Guid.NewGuid().GetHashCode();
            if (_matchDraftSeed == 0) _matchDraftSeed = 1;
            _draftOfferSequence = 0;
            _currentRound = 1;
            _phase = RoundPhase.Drafting;
            _matchEnded = false;
            _winnerName = default;
            _isOpeningDraft = true;
            _respawnAllAfterOpeningDraft = respawnAllAfterDraft;
            _activeDraftNetworkId = -1;
            _eliminatedThisRound.Clear();
            _finishingOrder.Clear();
            _lateJoinersAwaitingCatchUp.Clear();
            _currentOffers.Clear();
            _draftOrder.Clear();
            _waitingForNextRound.Clear();

            var openingOrder = new List<int>(buffer.Length);
            for (int i = 0; i < buffer.Length; i++)
            {
                openingOrder.Add(buffer[i].NetworkId);
            }
            openingOrder.Sort();
            foreach (int networkId in openingOrder)
            {
                _draftOrder.Add(new DraftTurnEntry
                {
                    NetworkId = networkId
                });
            }

            _draftIndex = 0;
            _beginDraftPending = true;
            BroadcastRoundState();
        }

        private void BroadcastRoundState()
        {
            float secondsRemaining = _phase switch
            {
                RoundPhase.PreparingRound => Mathf.Max(0f, _roundStartTimer),
                RoundPhase.Drafting => Mathf.Max(0f, _draftSecondsRemaining),
                RoundPhase.MatchEnded => Mathf.Max(0f,
                    _matchRestartTimeRemaining),
                _ => 0f
            };
            BroadcastRPC(new RoundStateSyncRpc
            {
                Phase = (byte)_phase,
                RoundNumber = _currentRound,
                SecondsRemaining = secondsRemaining,
                CardTestingAllowed = ServerAllowsCardTesting ? (byte)1 : (byte)0,
                DraftTurnRevision = _draftTurnRevision
            });
        }

        private void ProcessAnnouncements(DynamicBuffer<PlayerScoreEntry> buffer)
        {
            while (_killQueue.Count > 0)
            {
                KillInfo kill = _killQueue.Dequeue();
                var killerName = FindPlayerName(buffer, kill.KillerId, "[Unknown]");
                var victimName = FindPlayerName(buffer, kill.VictimId, "[Unknown]");
                BroadcastRPC(new KillFeedEntryRpc
                {
                    KillerName = killerName,
                    VictimName = victimName
                });
                ActionFeed.Instance?.AnnounceKill(killerName.ToString(), victimName.ToString());
            }

            while (_joinedQueue.Count > 0)
            {
                var playerName = _joinedQueue.Dequeue();
                BroadcastRPC(new PlayerJoinedEntryRpc { PlayerName = playerName });
                ActionFeed.Instance?.AnnouncePlayerJoined(playerName.ToString());
            }
        }

        private void RecordElimination(int victim, int preferredWinner,
            DynamicBuffer<PlayerScoreEntry> buffer)
        {
            // A join-in-progress spectator was never a contestant in this round.
            if (_waitingForNextRound.Contains(victim)) return;

            // Keep solo development/testing usable; last-man-standing only begins
            // once at least two current-round contestants are present. Spectators
            // waiting for the next round do not count toward this threshold.
            int contestantCount = 0;
            for (int i = 0; i < buffer.Length; i++)
            {
                if (!_waitingForNextRound.Contains(buffer[i].NetworkId))
                    contestantCount++;
            }
            if (contestantCount < 2) return;
            if (!_eliminatedThisRound.Add(victim)) return;
            _finishingOrder.Add(victim);
            int aliveCount = 0;
            int survivorId = -1;
            for (int i = 0; i < buffer.Length; i++)
            {
                if (_waitingForNextRound.Contains(buffer[i].NetworkId)) continue;
                if (_eliminatedThisRound.Contains(buffer[i].NetworkId)) continue;
                aliveCount++;
                survivorId = buffer[i].NetworkId;
            }

            if (aliveCount > 1) return;
            if (aliveCount == 0 && preferredWinner >= 0) survivorId = preferredWinner;
            EndRound(buffer, survivorId);
        }

        private void EndRound(DynamicBuffer<PlayerScoreEntry> buffer, int winnerId)
        {
            if (_phase != RoundPhase.Combat) return;

            if (winnerId >= 0 && !_finishingOrder.Contains(winnerId))
                _finishingOrder.Add(winnerId);

            _winnerName = FindPlayerName(buffer, winnerId, "No winner");
            int winnerRoundWins = 0;
            for (int i = 0; i < buffer.Length; i++)
            {
                if (buffer[i].NetworkId != winnerId) continue;
                var entry = buffer[i];
                entry.RoundWins++;
                buffer[i] = entry;
                winnerRoundWins = entry.RoundWins;
                break;
            }

            _preparePlayersPending = true;
            if (winnerRoundWins >= GetRules().RoundWinsToWin)
            {
                _phase = RoundPhase.MatchEnded;
                _matchEnded = true;
                _matchRestartTimeRemaining = FinalMatchRestartDelay;
                _finalAnnouncementPending = true;
                _lateJoinersAwaitingCatchUp.Clear();
                return;
            }

            _phase = RoundPhase.Drafting;
            _draftOrder.Clear();
            foreach (int networkId in _finishingOrder)
            {
                // Only the winner of this round sits out. Overall score and kills
                // never influence draft eligibility.
                if (networkId != winnerId)
                {
                    _draftOrder.Add(new DraftTurnEntry
                    {
                        NetworkId = networkId
                    });
                }
            }
            _draftIndex = 0;
            QueueLateJoinCatchUpTurns(buffer);
            _beginDraftPending = true;
        }

        private void UpdateRoundState(float deltaTime,
            DynamicBuffer<PlayerScoreEntry> buffer)
        {
            if (_preparePlayersPending)
            {
                EliminateRemainingPlayerGhosts();
                _preparePlayersPending = false;
            }

            switch (_phase)
            {
                case RoundPhase.Drafting:
                    UpdateDraft(deltaTime, buffer);
                    break;
                case RoundPhase.PreparingRound:
                    _roundStartTimer -= deltaTime;
                    if (_roundStartTimer <= 0f)
                    {
                        _phase = RoundPhase.Combat;
                        BroadcastRPC(new RoundStartedRpc { RoundNumber = _currentRound });
                    }
                    break;
                case RoundPhase.MatchEnded:
                    UpdateFinalMatch(deltaTime, buffer);
                    break;
            }
        }

        private void UpdateDraft(float deltaTime, DynamicBuffer<PlayerScoreEntry> buffer)
        {
            if (_beginDraftPending)
            {
                _beginDraftPending = false;
                BeginNextDraftTurn(buffer);
                return;
            }

            if (_pickRevealTimer > 0f)
            {
                _pickRevealTimer -= deltaTime;
                if (_pickRevealTimer <= 0f)
                {
                    _draftIndex++;
                    BeginNextDraftTurn(buffer);
                }
                return;
            }

            if (_activeDraftNetworkId < 0) return;
            _draftSecondsRemaining -= deltaTime;
            _draftSyncTimer -= deltaTime;
            if (_draftSyncTimer <= 0f)
            {
                BroadcastCurrentDraftTurn(buffer);
                _draftSyncTimer = 1f;
            }

            if (_draftSecondsRemaining <= 0f) AutoPickCurrentOffer();
        }

        private void BeginNextDraftTurn(DynamicBuffer<PlayerScoreEntry> buffer)
        {
            while (_draftIndex < _draftOrder.Count &&
                   !ContainsPlayer(buffer, _draftOrder[_draftIndex].NetworkId))
            {
                _draftIndex++;
            }

            if (_draftIndex >= _draftOrder.Count)
            {
                if (_isOpeningDraft)
                {
                    BeginFirstRoundAfterOpeningDraft();
                }
                else
                {
                    BeginNextRound();
                }
                return;
            }

            DraftTurnEntry turn = _draftOrder[_draftIndex];
            _activeDraftNetworkId = turn.NetworkId;
            _activeDraftIsLateJoinCatchUp = turn.IsLateJoinCatchUp;
            _activeCatchUpPickNumber = turn.CatchUpPickNumber;
            _activeCatchUpPickTotal = turn.CatchUpPickTotal;
            _activeCatchUpReferenceLoserName = turn.ReferenceLoserName;
            var store = World.GetExistingSystemManaged<PlayerRunModifierStoreSystem>();
            PlayerModifierStacks owned = store != null
                ? store.GetOrCreate(_activeDraftNetworkId)
                : default;
            var catalog = WeaponManager.Instance?.CardModifierCatalog;
            int finishingPosition = _isOpeningDraft
                ? 0
                : _finishingOrder.IndexOf(_activeDraftNetworkId);
            if (finishingPosition < 0) finishingPosition = _draftIndex;
            int finishingPlayerCount = _isOpeningDraft
                ? 1
                : Mathf.Max(1, _finishingOrder.Count);
            RoundCardRules rules = GetRules();
            int ownedHandScore = CardOfferGenerator.CalculateHandScore(catalog,
                in owned);
            float averageHandScore = CalculateAverageHandScore(buffer, store,
                catalog);
            int offerSequence = ++_draftOfferSequence;
            var generated = CardOfferGenerator.Generate(catalog, in owned,
                finishingPosition, finishingPlayerCount,
                rules.CardsPerOffer,
                rules.OfferPointBudget,
                _matchDraftSeed ^ (_currentRound * 73856093) ^
                (_activeDraftNetworkId * 19349663) ^
                (_activeCatchUpPickNumber * 83492791) ^
                (offerSequence * 1640531513),
                ownedHandScore, averageHandScore,
                _currentRound, rules.OpeningHandBiasRounds,
                rules.OpeningHandWeightMultiplier,
                rules.OpeningSelfWeightMultiplier);

            _currentOffers.Clear();
            _currentOffers.AddRange(generated);
            if (_currentOffers.Count == 0)
            {
                _draftIndex++;
                BeginNextDraftTurn(buffer);
                return;
            }

            _draftSecondsRemaining = GetRules().SecondsPerDraftTurn;
            _draftTurnRevision++;
            _draftSyncTimer = 1f;
            _pickRevealTimer = 0f;
            BroadcastCurrentDraftTurn(buffer);
        }

        private static float CalculateAverageHandScore(
            DynamicBuffer<PlayerScoreEntry> buffer,
            PlayerRunModifierStoreSystem store,
            CardModifierCatalog catalog)
        {
            if (store == null || catalog == null || buffer.Length == 0)
            {
                return 0f;
            }

            int totalScore = 0;
            for (int i = 0; i < buffer.Length; i++)
            {
                PlayerModifierStacks playerCards =
                    store.GetOrCreate(buffer[i].NetworkId);
                totalScore += CardOfferGenerator.CalculateHandScore(catalog,
                    in playerCards);
            }

            return totalScore / (float)buffer.Length;
        }

        private void BroadcastCurrentDraftTurn(DynamicBuffer<PlayerScoreEntry> buffer)
        {
            BroadcastRPC(new DraftTurnRpc
            {
                TurnRevision = _draftTurnRevision,
                RoundNumber = _currentRound,
                ActiveNetworkId = _activeDraftNetworkId,
                ActivePlayerName = FindPlayerName(buffer, _activeDraftNetworkId, "Player"),
                IsOpeningDraft = _isOpeningDraft ? (byte)1 : (byte)0,
                IsLateJoinCatchUp = _activeDraftIsLateJoinCatchUp ? (byte)1 : (byte)0,
                CatchUpPickNumber = _activeCatchUpPickNumber,
                CatchUpPickTotal = _activeCatchUpPickTotal,
                ReferenceLoserName = _activeCatchUpReferenceLoserName,
                SecondsRemaining = Mathf.Max(0f, _draftSecondsRemaining),
                CardId0 = GetServerOfferId(0),
                CardId1 = GetServerOfferId(1),
                CardId2 = GetServerOfferId(2),
                CardId3 = GetServerOfferId(3),
                CardId4 = GetServerOfferId(4)
            });
        }

        private bool TryApplyDraftPick(int requesterNetworkId, int cardId,
            ModifierTarget target)
        {
            if (_phase != RoundPhase.Drafting || _pickRevealTimer > 0f ||
                requesterNetworkId != _activeDraftNetworkId)
            {
                return false;
            }

            CardModifierDefinition card = null;
            foreach (var offered in _currentOffers)
            {
                if (offered != null && offered.CardId == cardId) card = offered;
            }

            if (!CanApplyDraftCardToTarget(card, target)) return false;
            var store = World.GetExistingSystemManaged<PlayerRunModifierStoreSystem>();
            if (store == null || !store.TryApplyCard(requesterNetworkId, card,
                    target, out _))
            {
                return false;
            }

            var buffer = GhostGameObject.GetGhostDynamicBuffer<PlayerScoreEntry>();
            string playerName = FindPlayerName(buffer, requesterNetworkId,
                $"Player {requesterNetworkId}").ToString();
            string targetName = target switch
            {
                ModifierTarget.LeftHand => "LEFT HAND",
                ModifierTarget.RightHand => "RIGHT HAND",
                _ => "SELF"
            };
            var message = new FixedString128Bytes(
                $"{playerName} PICKED {card.DisplayName.ToUpperInvariant()} → {targetName}");
            BroadcastRPC(new CardPickedRpc { TurnRevision = _draftTurnRevision, Message = message });
            _activeDraftPlayerName = new FixedString64Bytes(playerName);
            _activeDraftNetworkId = -1;
            _draftSecondsRemaining = 0f;
            _pickRevealTimer = PickRevealDuration;
            return true;
        }

        private void AutoPickCurrentOffer()
        {
            ModifierTarget preferredHand = GetAutoPickPreferredHand(_currentRound);
            ModifierTarget otherHand = preferredHand == ModifierTarget.LeftHand
                ? ModifierTarget.RightHand
                : ModifierTarget.LeftHand;
            for (int cardIndex = 0; cardIndex < _currentOffers.Count; cardIndex++)
            {
                var card = _currentOffers[cardIndex];
                foreach (var target in new[]
                         {
                             preferredHand,
                             otherHand,
                             ModifierTarget.Self
                         })
                {
                    if (TryApplyDraftPick(_activeDraftNetworkId, card.CardId, target))
                        return;
                }
            }

            // The offers can only become invalid if state changed unexpectedly. Do not
            // leave the round stuck if that happens.
            _activeDraftNetworkId = -1;
            _pickRevealTimer = 0.05f;
        }

        private void BeginNextRound()
        {
            _currentRound++;
            _phase = RoundPhase.PreparingRound;
            _matchEnded = false;
            _activeDraftNetworkId = -1;
            _currentOffers.Clear();
            _eliminatedThisRound.Clear();
            _finishingOrder.Clear();
            _draftOrder.Clear();
            _waitingForNextRound.Clear();
            _roundStartTimer = GetRules().RoundStartDelay;
            QueueAllPlayersForRespawn(_roundStartTimer);
            BroadcastRPC(new RoundPreparingRpc
            {
                RoundNumber = _currentRound,
                Delay = _roundStartTimer
            });
        }

        private void BeginFirstRoundAfterOpeningDraft()
        {
            bool respawnAll = _respawnAllAfterOpeningDraft;
            _isOpeningDraft = false;
            _respawnAllAfterOpeningDraft = false;
            _phase = RoundPhase.PreparingRound;
            _matchEnded = false;
            _activeDraftNetworkId = -1;
            _currentOffers.Clear();
            _draftOrder.Clear();
            _roundStartTimer = GetRules().RoundStartDelay;

            if (respawnAll)
            {
                QueueAllPlayersForRespawn(_roundStartTimer);
            }
            else
            {
                QueueWaitingPlayersForRespawn(_roundStartTimer);
            }
            _waitingForNextRound.Clear();

            BroadcastRPC(new RoundPreparingRpc
            {
                RoundNumber = _currentRound,
                Delay = _roundStartTimer
            });
            BroadcastRoundState();
        }

        private void UpdateFinalMatch(float deltaTime,
            DynamicBuffer<PlayerScoreEntry> buffer)
        {
            if (_finalAnnouncementPending)
            {
                BroadcastRPC(new MatchEndedRpc
                {
                    DraftTurnRevision = _draftTurnRevision,
                    WinnerName = _winnerName,
                    RestartDelay = _matchRestartTimeRemaining
                });
                _finalAnnouncementPending = false;
                _finalSyncTimer = 1f;
            }

            _matchRestartTimeRemaining -= deltaTime;
            _finalSyncTimer -= deltaTime;
            if (_finalSyncTimer <= 0f && _matchRestartTimeRemaining > 0f)
            {
                BroadcastRPC(new MatchEndedRpc
                {
                    DraftTurnRevision = _draftTurnRevision,
                    WinnerName = _winnerName,
                    RestartDelay = _matchRestartTimeRemaining
                });
                _finalSyncTimer = 1f;
            }

            if (_matchRestartTimeRemaining > 0f) return;
            for (int i = 0; i < buffer.Length; i++)
            {
                var entry = buffer[i];
                entry.Kills = 0;
                entry.Deaths = 0;
                entry.RoundWins = 0;
                buffer[i] = entry;
            }

            World.GetExistingSystemManaged<PlayerRunModifierStoreSystem>()?.ClearMatch();
            BroadcastRPC(new MatchRestartedRpc());
            BeginOpeningDraft(buffer, true);
        }

        private void EliminateRemainingPlayerGhosts()
        {
            var entityManager = World.EntityManager;
            using var query = entityManager.CreateEntityQuery(
                ComponentType.ReadWrite<PredictedPlayerGhost>());
            using var entities = query.ToEntityArray(Allocator.Temp);
            foreach (var entity in entities)
            {
                var player = entityManager.GetComponentData<PredictedPlayerGhost>(entity);
                if (player.CurrentHealth <= 0f) continue;
                player.KillerNetworkId = 0;
                player.CurrentHealth = 0f;
                entityManager.SetComponentData(entity, player);
            }
        }

        private void QueueAllPlayersForRespawn(float delay)
        {
            var entityManager = World.EntityManager;
            using var query = entityManager.CreateEntityQuery(
                ComponentType.ReadOnly<NetworkId>(),
                ComponentType.ReadOnly<JoinedClient>());
            using var entities = query.ToEntityArray(Allocator.Temp);
            foreach (var entity in entities)
            {
                if (entityManager.HasComponent<PendingRespawn>(entity))
                {
                    entityManager.SetComponentData(entity,
                        new PendingRespawn { RespawnTimer = delay });
                }
                else
                {
                    entityManager.AddComponentData(entity,
                        new PendingRespawn { RespawnTimer = delay });
                }
            }
        }

        private void QueueWaitingPlayersForRespawn(float delay)
        {
            if (_waitingForNextRound.Count == 0)
            {
                return;
            }

            var entityManager = World.EntityManager;
            using var query = entityManager.CreateEntityQuery(
                ComponentType.ReadOnly<NetworkId>(),
                ComponentType.ReadOnly<JoinedClient>());
            using var entities = query.ToEntityArray(Allocator.Temp);
            foreach (var entity in entities)
            {
                int networkId = entityManager.GetComponentData<NetworkId>(entity)
                    .Value;
                if (!_waitingForNextRound.Contains(networkId))
                {
                    continue;
                }

                if (entityManager.HasComponent<PendingRespawn>(entity))
                {
                    entityManager.SetComponentData(entity,
                        new PendingRespawn { RespawnTimer = delay });
                }
                else
                {
                    entityManager.AddComponentData(entity,
                        new PendingRespawn { RespawnTimer = delay });
                }
            }
        }

        private void RefreshLocalNetworkId()
        {
            if (World == null || !World.IsCreated) return;
            using var query = World.EntityManager.CreateEntityQuery(
                ComponentType.ReadOnly<NetworkId>(),
                ComponentType.ReadOnly<NetworkStreamConnection>());
            if (query.CalculateEntityCount() == 1)
                _localNetworkId = query.GetSingleton<NetworkId>().Value;
        }

        private void ClearDraftPresentation()
        {
            _draftTurnClosed = true;
            _activeDraftNetworkId = -1;
            _activeDraftPlayerName = default;
            _isOpeningDraft = false;
            _activeDraftIsLateJoinCatchUp = false;
            _activeCatchUpPickNumber = 0;
            _activeCatchUpPickTotal = 0;
            _activeCatchUpReferenceLoserName = default;
            _draftSecondsRemaining = 0f;
            _lastPickMessage = default;
            for (int i = 0; i < _offeredCardIds.Length; i++) _offeredCardIds[i] = -1;
        }

        private void AnnounceKillFeed(int killer, int victim)
        {
            _killQueue.Enqueue(new KillInfo { KillerId = killer, VictimId = victim });
        }

        private int GetServerOfferId(int index)
        {
            return index >= 0 && index < _currentOffers.Count &&
                   _currentOffers[index] != null
                ? _currentOffers[index].CardId
                : -1;
        }

        private static void IncrementKills(DynamicBuffer<PlayerScoreEntry> buffer,
            int networkId)
        {
            for (int i = 0; i < buffer.Length; i++)
            {
                if (buffer[i].NetworkId != networkId) continue;
                var entry = buffer[i];
                entry.Kills++;
                buffer[i] = entry;
                return;
            }
        }

        private static void IncrementDeaths(DynamicBuffer<PlayerScoreEntry> buffer,
            int networkId)
        {
            for (int i = 0; i < buffer.Length; i++)
            {
                if (buffer[i].NetworkId != networkId) continue;
                var entry = buffer[i];
                entry.Deaths++;
                buffer[i] = entry;
                return;
            }
        }

        private static bool ContainsPlayer(DynamicBuffer<PlayerScoreEntry> buffer,
            int networkId)
        {
            for (int i = 0; i < buffer.Length; i++)
                if (buffer[i].NetworkId == networkId) return true;
            return false;
        }

        private void QueueLateJoinCatchUpTurns(
            DynamicBuffer<PlayerScoreEntry> buffer)
        {
            if (_lateJoinersAwaitingCatchUp.Count == 0 ||
                _finishingOrder.Count == 0)
            {
                return;
            }

            int loserNetworkId = _finishingOrder[0];
            FixedString64Bytes loserName = FindPlayerName(buffer,
                loserNetworkId, "the loser");
            var store = World.GetExistingSystemManaged<PlayerRunModifierStoreSystem>();
            if (store == null) return;

            // During the result reveal, the current draft entry has already been
            // applied even though _draftIndex advances only after the reveal timer.
            int firstPendingDraftIndex = _pickRevealTimer > 0f
                ? _draftIndex + 1
                : _draftIndex;
            int loserProjectedCardCount = store.GetCardPickCount(loserNetworkId);
            for (int i = firstPendingDraftIndex; i < _draftOrder.Count; i++)
            {
                DraftTurnEntry pendingTurn = _draftOrder[i];
                if (pendingTurn.NetworkId == loserNetworkId &&
                    !pendingTurn.IsLateJoinCatchUp)
                {
                    loserProjectedCardCount++;
                }
            }

            foreach (int lateJoinerNetworkId in _lateJoinersAwaitingCatchUp)
            {
                if (!ContainsPlayer(buffer, lateJoinerNetworkId)) continue;

                int projectedJoinerCardCount =
                    store.GetCardPickCount(lateJoinerNetworkId);
                for (int i = firstPendingDraftIndex; i < _draftOrder.Count; i++)
                {
                    if (_draftOrder[i].NetworkId == lateJoinerNetworkId)
                        projectedJoinerCardCount++;
                }

                int catchUpPickTotal = Mathf.Max(0,
                    loserProjectedCardCount - projectedJoinerCardCount);
                for (int pick = 1; pick <= catchUpPickTotal; pick++)
                {
                    _draftOrder.Add(new DraftTurnEntry
                    {
                        NetworkId = lateJoinerNetworkId,
                        IsLateJoinCatchUp = true,
                        CatchUpPickNumber = pick,
                        CatchUpPickTotal = catchUpPickTotal,
                        ReferenceLoserName = loserName
                    });
                }

                if (catchUpPickTotal > 0)
                {
                    Debug.Log($"[Server] Queued {catchUpPickTotal} private " +
                              $"catch-up picks for late joiner {lateJoinerNetworkId} " +
                              $"to match {loserName}'s {loserProjectedCardCount} cards.");
                }
            }

            _lateJoinersAwaitingCatchUp.Clear();
        }

        private int GetLobbyPlayerCount()
        {
            if (GhostGameObject == null || !GhostGameObject.IsGhostLinked()) return 0;
            return GhostGameObject.GetGhostDynamicBuffer<PlayerScoreEntry>().Length;
        }

        private int GetLobbyHostNetworkId()
        {
            if (GhostGameObject == null || !GhostGameObject.IsGhostLinked()) return -1;
            return GetLobbyHostNetworkId(
                GhostGameObject.GetGhostDynamicBuffer<PlayerScoreEntry>());
        }

        private static int GetLobbyHostNetworkId(
            DynamicBuffer<PlayerScoreEntry> buffer)
        {
            if (buffer.Length == 0) return -1;
            int hostNetworkId = buffer[0].NetworkId;
            for (int i = 1; i < buffer.Length; i++)
            {
                hostNetworkId = Mathf.Min(hostNetworkId, buffer[i].NetworkId);
            }
            return hostNetworkId;
        }

        private static FixedString64Bytes FindPlayerName(
            DynamicBuffer<PlayerScoreEntry> buffer, int networkId, string fallback)
        {
            for (int i = 0; i < buffer.Length; i++)
                if (buffer[i].NetworkId == networkId) return buffer[i].PlayerName;
            return new FixedString64Bytes(fallback);
        }

        private static ModifierTarget GetAutoPickPreferredHand(int roundNumber)
        {
            return Mathf.Max(1, roundNumber) % 2 == 1
                ? ModifierTarget.LeftHand
                : ModifierTarget.RightHand;
        }

        private static RoundCardRules GetRules()
        {
            return WeaponManager.Instance != null && WeaponManager.Instance.RoundCardRules != null
                ? WeaponManager.Instance.RoundCardRules
                : FallbackRoundCardRules.Instance;
        }

        // ScriptableObject rules are preferred. This in-memory fallback keeps a scene
        // playable if the reference is accidentally removed.
        private static class FallbackRoundCardRules
        {
            private static RoundCardRules s_Instance;
            public static RoundCardRules Instance
            {
                get
                {
                    if (s_Instance != null) return s_Instance;
                    s_Instance = ScriptableObject.CreateInstance<RoundCardRules>();
                    s_Instance.hideFlags = HideFlags.HideAndDontSave;
                    return s_Instance;
                }
            }
        }
    }

    public struct KillFeedEntryRpc : IRpcCommand
    {
        public FixedString64Bytes KillerName;
        public FixedString64Bytes VictimName;
    }

    public struct PlayerJoinedEntryRpc : IRpcCommand
    {
        public FixedString64Bytes PlayerName;
    }

    public struct DraftTurnRpc : IRpcCommand
    {
        public uint TurnRevision;
        public int RoundNumber;
        public int ActiveNetworkId;
        public FixedString64Bytes ActivePlayerName;
        public byte IsOpeningDraft;
        public byte IsLateJoinCatchUp;
        public int CatchUpPickNumber;
        public int CatchUpPickTotal;
        public FixedString64Bytes ReferenceLoserName;
        public float SecondsRemaining;
        public int CardId0;
        public int CardId1;
        public int CardId2;
        public int CardId3;
        public int CardId4;
    }

    public struct CardPickedRpc : IRpcCommand
    {
        public uint TurnRevision;
        public FixedString128Bytes Message;
    }

    public struct DraftPickRequestRpc : IRpcCommand, IGhostGameObjectDirectedRPC
    {
        public Unity.Entities.Hash128 TargetGuid;
        public uint TurnRevision;
        public int CardId;
        public byte Target;
    }

    public struct LobbyStartRequestRpc : IRpcCommand, IGhostGameObjectDirectedRPC
    {
        public Unity.Entities.Hash128 TargetGuid;
        public int RequesterNetworkId;
    }

    public struct CardTestChangeRequestRpc : IRpcCommand,
        IGhostGameObjectDirectedRPC
    {
        public Unity.Entities.Hash128 TargetGuid;
        public int CardId;
        public byte Target;
        public sbyte Delta;
    }

    public struct RoundStateSyncRpc : IRpcCommand
    {
        public byte CardTestingAllowed;
        public uint DraftTurnRevision;
        public byte Phase;
        public int RoundNumber;
        public float SecondsRemaining;
    }

    public struct RoundPreparingRpc : IRpcCommand
    {
        public int RoundNumber;
        public float Delay;
    }

    public struct RoundStartedRpc : IRpcCommand
    {
        public int RoundNumber;
    }

    public struct MatchEndedRpc : IRpcCommand
    {
        public uint DraftTurnRevision;
        public FixedString64Bytes WinnerName;
        public float RestartDelay;
    }

    public struct MatchRestartedRpc : IRpcCommand { }
}
