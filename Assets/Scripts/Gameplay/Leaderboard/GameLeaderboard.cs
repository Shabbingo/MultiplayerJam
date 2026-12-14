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

        private const float PickRevealDuration = 5f;

        private RoundPhase _phase = RoundPhase.WaitingForPlayers;
        private int _currentRound;
        private int _syncedRoundsToWin;
        private byte _roundWinnerTeam;
        private readonly int[] _teamRoundWins = new int[3];
        private readonly Dictionary<int, int> _roundDeaths = new();
        private readonly HashSet<int> _reportedWeaponDeaths = new();
        private bool _matchEnded;
        private FixedString64Bytes _winnerName;
        private int _roundWinnerNetworkId = -1;

        private readonly HashSet<int> _eliminatedThisRound = new();
        private readonly List<int> _finishingOrder = new();
        private struct DraftTurnEntry
        {
            public int NetworkId;
            public int CatchUpPickNumber;
        }

        private readonly List<DraftTurnEntry> _draftOrder = new();
        private readonly Dictionary<int, int> _lateJoinersAwaitingCatchUp = new();
        private bool _isCatchUpDraft;
        private bool _regularDraftRevealed;
        private bool _catchUpOffersPending;
        private float _regularDraftSecondsRemaining;
        // Connected players who were not contestants when the current round began.
        // They may spectate and receive catch-up picks, but never participate in
        // survivor counting or winner selection until BeginNextRound clears this set.
        private readonly HashSet<int> _waitingForNextRound = new();
        private Dictionary<int, List<CardModifierDefinition>> _draftOffers = new();
        private Dictionary<int, (CardModifierDefinition Card, ModifierTarget Target)> _lockedPicks = new();
        private Dictionary<int, List<CardModifierDefinition>> _pausedDraftOffers = new();
        private Dictionary<int, (CardModifierDefinition Card, ModifierTarget Target)> _pausedLockedPicks = new();
        private readonly List<DraftCardRevealRpc> _revealedPicks = new();
        private readonly SortedDictionary<int, DraftCardRevealRpc> _clientRevealedPicks = new();
        private int _matchDraftSeed;
        private int _draftOfferSequence;
        private uint _draftTurnRevision;
        private uint _draftOfferSyncSequence;
        private bool _clientShowingReveal;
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
        private float _finalSyncTimer;
        private float _roundStateSyncTimer;

        // Client presentation state. RPCs update these even while the local player is dead.
        private int _localNetworkId = -1;
        private readonly int[] _offeredCardIds = { -1, -1, -1, -1, -1 };
        private readonly HashSet<int> _clientReadyPlayers = new();
        private readonly HashSet<int> _clientDraftParticipants = new();
        private DraftPickRequestRpc? _pendingClientPick;
        private bool _pendingLobbyStartRequest;
        private uint? _pendingMatchRestart;
        private int? _pendingSoloTestStart;
        private readonly Queue<CardTestChangeRequestRpc>
            _pendingCardTestChanges = new();

        public bool IsMatchEnded => _matchEnded;
        public bool IsDrafting => _phase == RoundPhase.Drafting;
        public bool IsPreparingRound => _phase == RoundPhase.PreparingRound;
        public bool IsLocalDraftTurn => IsDrafting && !IsRevealingPicks && !LocalPickLocked &&
                                        _localNetworkId >= 0 &&
                                        _activeDraftNetworkId == _localNetworkId;
        public RoundPhase Phase => _phase;
        public int CurrentRound => _currentRound;
        public int RoundWinsToWin
        {
            get
            {
                int configured = this == ServerInstance ? (GameSettings.Instance?.HostRules.RoundsToWin ?? 0)
                    : _syncedRoundsToWin;
                return configured > 0 ? configured : GetRules().RoundWinsToWin;
            }
        }

        internal bool AreTeammates(int first, int second)
        {
            if (first == second || GameSettings.Instance?.HostRules.Teams != true ||
                !GhostGameObject.IsGhostLinked())
                return false;

            var scores = GhostGameObject.GetGhostDynamicBuffer<PlayerScoreEntry>();
            byte team = FindTeam(scores, first);
            return team != 0 && team == FindTeam(scores, second);
        }

        private static byte FindTeam(DynamicBuffer<PlayerScoreEntry> scores, int id)
        {
            foreach (var entry in scores)
                if (entry.NetworkId == id)
                    return entry.Team;
            return 0;
        }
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
        public uint DraftRevision => _draftTurnRevision;
        public bool IsOpeningDraft => _isOpeningDraft;
        public bool IsCatchUpDraft => _isCatchUpDraft;
        public int LocalCatchUpPicksRemaining { get; private set; }
        public IReadOnlyCollection<DraftCardRevealRpc> RevealedPicks => _clientRevealedPicks.Values;
        public bool HasLockedDraftPick(int id) => _clientReadyPlayers.Contains(id);
        public bool IsDraftParticipant(int id) => _clientDraftParticipants.Contains(id);
        public float LastRoundStartedTime { get; private set; } = float.NegativeInfinity;
        public float LastLocalKillTime { get; private set; } = float.NegativeInfinity;
        public bool IsRevealingPicks => IsDrafting && _clientShowingReveal;
        public bool LocalPickLocked { get; private set; }
        public bool IsLocalRoundWinner { get; private set; }
        public int DraftReadyCount { get; private set; }
        public int DraftPlayerCount { get; private set; }
        public float RevealSecondsRemaining => _pickRevealTimer;
        public float DraftSecondsRemaining => _draftSecondsRemaining;
        public float RoundStartTimeRemaining => _roundStartTimer;
        public string WinnerName => _winnerName.ToString();
        public bool CanLocalPlayerRestartMatch => IsMatchEnded && _localNetworkId >= 0 &&
                                                  _localNetworkId == GetLobbyHostNetworkId();

        public void RequestMatchRestart()
        {
            if (CanLocalPlayerRestartMatch)
                _pendingMatchRestart = _draftTurnRevision;
        }
        public float MatchTimeRemaining => 0f;
        public int LocalNetworkId => _localNetworkId;
        public bool HasReceivedRoundState { get; private set; }
        public bool IsWaitingInLobby => _phase == RoundPhase.WaitingForPlayers;
        public bool BlocksGameplayInput => _phase is RoundPhase.WaitingForPlayers
            or RoundPhase.PreparingRound or RoundPhase.Drafting or RoundPhase.MatchEnded;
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
            [GhostField] public byte Team;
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
            return card != null && target != ModifierTarget.None && target == card.DraftTarget;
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
                target is not (ModifierTarget.LeftHand or ModifierTarget.Self) || delta == 0)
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
            _roundDeaths.Remove(networkId);
            _reportedWeaponDeaths.Remove(networkId);
            _finishingOrder.Remove(networkId);
            _draftOrder.RemoveAll(entry => entry.NetworkId == networkId);
            _draftOffers.Remove(networkId);
            _lockedPicks.Remove(networkId);
            _pausedDraftOffers.Remove(networkId);
            _pausedLockedPicks.Remove(networkId);
            _lateJoinersAwaitingCatchUp.Remove(networkId);
            bool wasWaiting = _waitingForNextRound.Remove(networkId);
            if (!wasWaiting && _phase == RoundPhase.Combat && buffer.Length > 0)
                TryFinishRound(buffer, -1);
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
            if (!_reportedWeaponDeaths.Add(victim)) return;
            IncrementKills(buffer, killer);
            IncrementDeaths(buffer, victim);
            AnnounceKillFeed(killer, victim);
            RecordElimination(victim, killer, buffer);
        }

        public void AddDeath(int networkId)
        {
            if (_reportedWeaponDeaths.Remove(networkId)) return;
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
                    TryLockDraftPick(requesterId, request.CardId, (ModifierTarget)request.Target);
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

            while (GhostGameObject.ConsumeDirectedRPC(out RematchRequestRpc request, out var restartConnection))
            {
                if (_phase == RoundPhase.MatchEnded && request.DraftTurnRevision == _draftTurnRevision &&
                    World.EntityManager.HasComponent<NetworkId>(restartConnection) &&
                    World.EntityManager.GetComponentData<NetworkId>(restartConnection).Value ==
                        GetLobbyHostNetworkId(buffer))
                {
                    RestartMatch(buffer);
                }
            }

            _roundStateSyncTimer -= deltaTime;
            if (_roundStateSyncTimer <= 0f)
            {
                if (_phase != RoundPhase.Drafting || _pickRevealTimer > 0f)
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

            if (_pendingMatchRestart is uint restartRevision)
            {
                if (CanLocalPlayerRestartMatch)
                    SendDirectedRPC(new RematchRequestRpc { DraftTurnRevision = restartRevision });
                _pendingMatchRestart = null;
            }

            while (ConsumeRPC(out RematchStartedRpc rematch))
            {
                if (rematch.DraftTurnRevision <= _draftTurnRevision)
                    continue;

                _draftTurnRevision = rematch.DraftTurnRevision;
                _draftOfferSyncSequence = 0;
                _matchEnded = false;
                _phase = RoundPhase.Drafting;
                _currentRound = 1;
                _winnerName = default;
                _pendingClientPick = null;
                _pendingCardTestChanges.Clear();
                LastLocalKillTime = float.NegativeInfinity;
                LastRoundStartedTime = float.NegativeInfinity;
                ActionFeed.Instance?.ClearMatchMessages();
                ClearDraftPresentation();
                _draftTurnClosed = false;
            }

            while (ConsumeRPC(out RoundStateSyncRpc stateRpc))
            {
                _serverAllowsCardTesting = stateRpc.CardTestingAllowed != 0;
                if (stateRpc.DraftTurnRevision < _draftTurnRevision)
                    continue;
                _phase = (RoundPhase)stateRpc.Phase;
                HasReceivedRoundState = true;
                _currentRound = stateRpc.RoundNumber;
                _syncedRoundsToWin = stateRpc.RoundsToWin;
                if (_phase == RoundPhase.PreparingRound)
                {
                    _roundStartTimer = stateRpc.SecondsRemaining;
                }
            }

            while (ConsumeRPC(out MageEliminationRpc killFeedRpc))
            {
                if (_localNetworkId >= 0 && killFeedRpc.KillerNetworkId == _localNetworkId)
                    LastLocalKillTime = Time.unscaledTime;
                ActionFeed.Instance?.AnnounceKill(killFeedRpc.KillerName.ToString(),
                    killFeedRpc.VictimName.ToString());
            }

            while (ConsumeRPC(out PlayerJoinedEntryRpc joinRpc))
            {
                ActionFeed.Instance?.AnnouncePlayerJoined(joinRpc.PlayerName.ToString());
            }

            while (ConsumeRPC(out DraftOfferForPlayerRpc draftRpc))
            {
                // Turn revisions keep increasing when round numbers reset for a rematch.
                if (draftRpc.TurnRevision < _draftTurnRevision ||
                    (draftRpc.TurnRevision == _draftTurnRevision &&
                     (_draftTurnClosed || draftRpc.SyncSequence <= _draftOfferSyncSequence)))
                    continue;

                bool isNewTurn = draftRpc.TurnRevision != _draftTurnRevision || _draftOfferSyncSequence == 0;
                _draftTurnRevision = draftRpc.TurnRevision;
                _draftOfferSyncSequence = draftRpc.SyncSequence;
                _draftTurnClosed = false;
                _phase = RoundPhase.Drafting;
                if (isNewTurn)
                {
                    _clientRevealedPicks.Clear();
                    _clientReadyPlayers.Clear();
                    _clientDraftParticipants.Clear();
                    _pickRevealTimer = 0f;
                    _clientShowingReveal = false;
                }
                _currentRound = draftRpc.RoundNumber;
                _activeDraftNetworkId = draftRpc.ActiveNetworkId;
                _isOpeningDraft = draftRpc.IsOpeningDraft != 0;
                _isCatchUpDraft = draftRpc.IsCatchUpDraft != 0;
                LocalCatchUpPicksRemaining = draftRpc.CatchUpPicksRemaining;
                LocalPickLocked = draftRpc.Locked != 0;
                IsLocalRoundWinner = draftRpc.IsRoundWinner != 0;
                DraftReadyCount = draftRpc.ReadyCount;
                DraftPlayerCount = draftRpc.PlayerCount;
                _draftSecondsRemaining = isNewTurn ? draftRpc.SecondsRemaining :
                    Mathf.Min(_draftSecondsRemaining, draftRpc.SecondsRemaining);
                _offeredCardIds[0] = draftRpc.CardId0;
                _offeredCardIds[1] = draftRpc.CardId1;
                _offeredCardIds[2] = draftRpc.CardId2;
                _offeredCardIds[3] = draftRpc.CardId3;
                _offeredCardIds[4] = draftRpc.CardId4;
            }

            while (ConsumeRPC(out DraftParticipantStatusRpc status))
            {
                if (status.TurnRevision != _draftTurnRevision || _draftTurnClosed)
                    continue;
                _clientDraftParticipants.Add(status.NetworkId);
                if (status.Locked != 0)
                    _clientReadyPlayers.Add(status.NetworkId);
            }

            while (ConsumeRPC(out DraftCardRevealRpc pickedRpc))
            {
                if (pickedRpc.TurnRevision < _draftTurnRevision ||
                    (pickedRpc.TurnRevision == _draftTurnRevision && _draftTurnClosed && !IsDrafting))
                    continue;
                if (pickedRpc.TurnRevision != _draftTurnRevision)
                {
                    _clientRevealedPicks.Clear();
                    _clientReadyPlayers.Clear();
                    _pickRevealTimer = 0f;
                }
                _draftTurnRevision = pickedRpc.TurnRevision;
                _draftTurnClosed = true;
                _phase = RoundPhase.Drafting;
                _activeDraftNetworkId = -1;
                _draftSecondsRemaining = 0f;
                _pickRevealTimer = _clientShowingReveal
                    ? Mathf.Min(_pickRevealTimer, pickedRpc.SecondsRemaining)
                    : pickedRpc.SecondsRemaining;
                _clientShowingReveal = true;
                if (pickedRpc.Index < 0)
                    continue;

                _clientRevealedPicks.TryAdd(pickedRpc.Index, pickedRpc);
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
                LastRoundStartedTime = Time.unscaledTime;
                _matchEnded = false;
                _winnerName = default;
                ClearDraftPresentation();
            }

            while (ConsumeRPC(out FinalMatchResultsRpc matchEndedRpc))
            {
                if (matchEndedRpc.DraftTurnRevision < _draftTurnRevision)
                    continue;

                _draftTurnRevision = matchEndedRpc.DraftTurnRevision;
                _phase = RoundPhase.MatchEnded;
                _matchEnded = true;
                _winnerName = matchEndedRpc.WinnerName;
                ClearDraftPresentation();
            }

            if (_phase == RoundPhase.Drafting)
            {
                _draftSecondsRemaining = Mathf.Max(0f,
                    _draftSecondsRemaining - deltaTime);
                _pickRevealTimer = Mathf.Max(0f, _pickRevealTimer - deltaTime);
            }
            else if (_phase == RoundPhase.PreparingRound)
            {
                _roundStartTimer = Mathf.Max(0f, _roundStartTimer - deltaTime);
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
            if (!CanApplyDraftCardToTarget(card, target))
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
                byte team = SelectTeam(buffer);
                buffer.Add(new PlayerScoreEntry
                {
                    NetworkId = networkId,
                    PlayerName = playerName,
                    Team = team,
                    RoundWins = _teamRoundWins[team]
                });
                if (_phase is RoundPhase.Combat or RoundPhase.Drafting)
                {
                    _waitingForNextRound.Add(networkId);
                    // One opening pick, plus one for each combat round the joiner missed.
                    _lateJoinersAwaitingCatchUp.Add(networkId, _isOpeningDraft ? 1 : _currentRound + 1);
                }
                else if (_phase == RoundPhase.PreparingRound)
                {
                    _lateJoinersAwaitingCatchUp.Add(networkId, _currentRound);
                }
                else if (_phase == RoundPhase.MatchEnded)
                {
                    _waitingForNextRound.Add(networkId);
                }
                AnnouncePlayerJoined(playerName);
                Debug.Log($"[Server] Added player {networkId} ({playerName}) to the round match.");
            }
        }

        private static byte SelectTeam(DynamicBuffer<PlayerScoreEntry> scores)
        {
            if (GameSettings.Instance?.HostRules.Teams != true)
                return 0;

            int red = 0, blue = 0;
            foreach (var player in scores)
            {
                if (player.Team == 1) red++;
                else if (player.Team == 2) blue++;
            }
            return red <= blue ? (byte)1 : (byte)2;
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
            Array.Clear(_teamRoundWins, 0, _teamRoundWins.Length);
            _roundWinnerTeam = 0;
            _phase = RoundPhase.Drafting;
            _matchEnded = false;
            _winnerName = default;
            _isOpeningDraft = true;
            _respawnAllAfterOpeningDraft = respawnAllAfterDraft;
            _activeDraftNetworkId = -1;
            _eliminatedThisRound.Clear();
            _roundDeaths.Clear();
            _reportedWeaponDeaths.Clear();
            _finishingOrder.Clear();
            _lateJoinersAwaitingCatchUp.Clear();
            _draftOffers.Clear();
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

            _beginDraftPending = true;
            BroadcastRoundState();
        }

        private void BroadcastRoundState()
        {
            float secondsRemaining = _phase switch
            {
                RoundPhase.PreparingRound => Mathf.Max(0f, _roundStartTimer),
                RoundPhase.Drafting => Mathf.Max(0f, _draftSecondsRemaining),

                _ => 0f
            };
            BroadcastRPC(new RoundStateSyncRpc
            {
                Phase = (byte)_phase,
                RoundNumber = _currentRound,
                SecondsRemaining = secondsRemaining,
                CardTestingAllowed = ServerAllowsCardTesting ? (byte)1 : (byte)0,
                RoundsToWin = RoundWinsToWin,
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
                BroadcastRPC(new MageEliminationRpc
                {
                    KillerNetworkId = kill.KillerId,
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
            _roundDeaths.TryGetValue(victim, out int deaths);
            _roundDeaths[victim] = ++deaths;
            if (deaths < (GameSettings.Instance?.HostRules.LivesPerRound ?? 1))
                return;
            if (!_eliminatedThisRound.Add(victim)) return;
            _finishingOrder.Add(victim);
            TryFinishRound(buffer, preferredWinner);
        }

        private void TryFinishRound(DynamicBuffer<PlayerScoreEntry> buffer, int preferredWinner)
        {
            int aliveCount = 0;
            int survivorId = -1;
            int survivingTeams = 0;
            for (int i = 0; i < buffer.Length; i++)
            {
                if (_waitingForNextRound.Contains(buffer[i].NetworkId)) continue;
                if (_eliminatedThisRound.Contains(buffer[i].NetworkId)) continue;
                aliveCount++;
                survivorId = buffer[i].NetworkId;
                if (buffer[i].Team != 0) survivingTeams |= 1 << buffer[i].Team;
            }

            if (aliveCount > 1 && survivingTeams != 2 && survivingTeams != 4) return;
            if (aliveCount == 0 && preferredWinner >= 0) survivorId = preferredWinner;
            EndRound(buffer, survivorId);
        }

        private void EndRound(DynamicBuffer<PlayerScoreEntry> buffer, int winnerId)
        {
            if (_phase != RoundPhase.Combat) return;

            if (winnerId >= 0 && !_finishingOrder.Contains(winnerId))
                _finishingOrder.Add(winnerId);

            _roundWinnerNetworkId = winnerId;
            _roundWinnerTeam = FindTeam(buffer, winnerId);
            _winnerName = _roundWinnerTeam == 1 ? new FixedString64Bytes("Red Team")
                : _roundWinnerTeam == 2 ? new FixedString64Bytes("Blue Team")
                : FindPlayerName(buffer, winnerId, "No winner");
            int winnerRoundWins = _roundWinnerTeam != 0 ? ++_teamRoundWins[_roundWinnerTeam] : 0;
            for (int i = 0; i < buffer.Length; i++)
            {
                var entry = buffer[i];
                if (_roundWinnerTeam != 0 ? entry.Team != _roundWinnerTeam : entry.NetworkId != winnerId)
                    continue;
                entry.RoundWins = _roundWinnerTeam != 0 ? winnerRoundWins : entry.RoundWins + 1;
                buffer[i] = entry;
                winnerRoundWins = entry.RoundWins;
            }

            _preparePlayersPending = true;
            if (winnerRoundWins >= RoundWinsToWin)
            {
                _phase = RoundPhase.MatchEnded;
                _matchEnded = true;
                _finalSyncTimer = 0f;
                _lateJoinersAwaitingCatchUp.Clear();
                return;
            }

            _phase = RoundPhase.Drafting;
            _draftOrder.Clear();
            foreach (int networkId in _finishingOrder)
            {
                if (networkId != winnerId && !_waitingForNextRound.Contains(networkId) &&
                    (_roundWinnerTeam == 0 || FindTeam(buffer, networkId) != _roundWinnerTeam))
                {
                    _draftOrder.Add(new DraftTurnEntry
                    {
                        NetworkId = networkId
                    });
                }
            }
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
                    BroadcastFinalResults(deltaTime);
                    break;
            }
        }

        private void UpdateDraft(float deltaTime, DynamicBuffer<PlayerScoreEntry> buffer)
        {
            if (_beginDraftPending)
            {
                _beginDraftPending = false;
                _draftOffers.Clear();
                _lockedPicks.Clear();
                _revealedPicks.Clear();
                _regularDraftRevealed = false;
                _isCatchUpDraft = false;
                _pausedDraftOffers.Clear();
                _pausedLockedPicks.Clear();
                _draftTurnRevision++;
                _draftSecondsRemaining = GetRules().SecondsPerDraftTurn;
                _draftSyncTimer = 0f;
                _pickRevealTimer = 0f;
            }

            _draftSyncTimer -= deltaTime;
            if (_pickRevealTimer > 0f)
            {
                _pickRevealTimer -= deltaTime;
                if (_pickRevealTimer <= 0f)
                {
                    if (_lateJoinersAwaitingCatchUp.Count > 0)
                    {
                        _revealedPicks.Clear();
                        StartCatchUpDraft();
                    }
                    else if (_isOpeningDraft)
                        BeginFirstRoundAfterOpeningDraft();
                    else
                        BeginNextRound();
                }
                else if (_draftSyncTimer <= 0f)
                    BroadcastDraftReveal();
                return;
            }

            if (!_isCatchUpDraft && _lateJoinersAwaitingCatchUp.Count > 0)
                StartCatchUpDraft();

            if (_isCatchUpDraft && _catchUpOffersPending)
            {
                _catchUpOffersPending = false;
                foreach (var debt in _lateJoinersAwaitingCatchUp)
                {
                    AddDraftOffer(new DraftTurnEntry
                    {
                        NetworkId = debt.Key,
                        CatchUpPickNumber = debt.Value
                    }, buffer);
                }
            }
            else if (!_isCatchUpDraft)
            {
                foreach (var entry in _draftOrder)
                    AddDraftOffer(entry, buffer);
            }

            // Send new offers before consuming any of their selection time.
            if (_draftSyncTimer <= 0f)
            {
                SendPrivateDraftOffers();
                _draftSyncTimer = 0.5f;
            }

            _draftSecondsRemaining = Mathf.Max(0f, _draftSecondsRemaining - deltaTime);
            if (_draftSecondsRemaining <= 0f || _lockedPicks.Count == _draftOffers.Count)
            {
                if (_isCatchUpDraft)
                    CompleteCatchUpDraftTurn(buffer);
                else
                    BeginDraftReveal(buffer);
            }
        }

        private void AddDraftOffer(DraftTurnEntry entry, DynamicBuffer<PlayerScoreEntry> buffer)
        {
            if (_draftOffers.ContainsKey(entry.NetworkId) || !ContainsPlayer(buffer, entry.NetworkId))
                return;

            var offers = GenerateDraftOffer(entry, buffer);
            _draftOffers.Add(entry.NetworkId, offers);
            if (offers.Count == 0)
                _lockedPicks[entry.NetworkId] = default;
            _draftSyncTimer = 0f;
        }

        private List<CardModifierDefinition> GenerateDraftOffer(DraftTurnEntry turn,
            DynamicBuffer<PlayerScoreEntry> buffer)
        {
            var store = World.GetExistingSystemManaged<PlayerRunModifierStoreSystem>();
            PlayerModifierStacks owned = store != null
                ? store.GetOrCreate(turn.NetworkId)
                : default;
            var catalog = WeaponManager.Instance?.CardModifierCatalog;
            int finishingPosition = _isOpeningDraft ? 0 :
                Mathf.Max(0, _finishingOrder.IndexOf(turn.NetworkId));
            int finishingPlayerCount = _isOpeningDraft ? 1 :
                Mathf.Max(1, _finishingOrder.Count);
            RoundCardRules rules = GetRules();
            int offerSequence = ++_draftOfferSequence;
            return new List<CardModifierDefinition>(CardOfferGenerator.Generate(catalog, in owned,
                finishingPosition, finishingPlayerCount, rules.CardsPerOffer,
                rules.OfferPointBudget,
                _matchDraftSeed ^ (_currentRound * 73856093) ^
                (turn.NetworkId * 19349663) ^
                (turn.CatchUpPickNumber * 83492791) ^
                (offerSequence * 1640531513),
                CardOfferGenerator.CalculateHandScore(catalog, in owned),
                CalculateAverageHandScore(buffer, store, catalog),
                _currentRound, rules.OpeningHandBiasRounds,
                rules.OpeningHandWeightMultiplier, rules.OpeningSelfWeightMultiplier));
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

        private void SendPrivateDraftOffers()
        {
            _draftOfferSyncSequence++;
            using var query = World.EntityManager.CreateEntityQuery(
                ComponentType.ReadOnly<NetworkId>(), ComponentType.ReadOnly<NetworkStreamInGame>());
            using var connections = query.ToEntityArray(Allocator.Temp);
            foreach (Entity connection in connections)
            {
                int id = World.EntityManager.GetComponentData<NetworkId>(connection).Value;
                _draftOffers.TryGetValue(id, out var offers);
                int OfferId(int index) => offers != null && index < offers.Count
                    ? offers[index].CardId : -1;

                GhostGameObject.SendServerRpc(new DraftOfferForPlayerRpc
                {
                    TurnRevision = _draftTurnRevision,
                    SyncSequence = _draftOfferSyncSequence,
                    RoundNumber = _currentRound,
                    ActiveNetworkId = offers != null ? id : -1,
                    IsOpeningDraft = _isOpeningDraft ? (byte)1 : (byte)0,
                    IsCatchUpDraft = _isCatchUpDraft ? (byte)1 : (byte)0,
                    CatchUpPicksRemaining = _isCatchUpDraft ? _lateJoinersAwaitingCatchUp.GetValueOrDefault(id) : 0,
                    IsRoundWinner = !_isOpeningDraft && (id == _roundWinnerNetworkId ||
                        (_roundWinnerTeam != 0 && AreTeammates(id, _roundWinnerNetworkId)))
                        ? (byte)1 : (byte)0,
                    Locked = _lockedPicks.ContainsKey(id) ? (byte)1 : (byte)0,
                    ReadyCount = _lockedPicks.Count,
                    PlayerCount = _draftOffers.Count,
                    SecondsRemaining = _draftSecondsRemaining,
                    CardId0 = OfferId(0),
                    CardId1 = OfferId(1),
                    CardId2 = OfferId(2),
                    CardId3 = OfferId(3),
                    CardId4 = OfferId(4)
                }, connection);
            }

            foreach (int id in _draftOffers.Keys)
                BroadcastRPC(new DraftParticipantStatusRpc
                {
                    TurnRevision = _draftTurnRevision,
                    NetworkId = id,
                    Locked = _lockedPicks.ContainsKey(id) ? (byte)1 : (byte)0
                });
        }

        private bool TryLockDraftPick(int requesterNetworkId, int cardId, ModifierTarget target)
        {
            if (_phase != RoundPhase.Drafting || _beginDraftPending || _pickRevealTimer > 0f ||
                _draftSecondsRemaining <= 0f || _lockedPicks.ContainsKey(requesterNetworkId) ||
                !_draftOffers.TryGetValue(requesterNetworkId, out var offers))
                return false;

            var card = offers.Find(offer => offer.CardId == cardId);
            var store = World.GetExistingSystemManaged<PlayerRunModifierStoreSystem>();
            if (!CanApplyDraftCardToTarget(card, target) || store == null)
                return false;

            var projected = store.GetOrCreate(requesterNetworkId);
            if (!projected.TryAdd(card, target))
                return false;

            _lockedPicks.Add(requesterNetworkId, (card, target));
            _draftSyncTimer = 0f;
            return true;
        }

        private void BeginDraftReveal(DynamicBuffer<PlayerScoreEntry> buffer)
        {
            var store = World.GetExistingSystemManaged<PlayerRunModifierStoreSystem>();
            foreach (var turn in _draftOrder)
                ApplyDraftPick(buffer, turn.NetworkId, store);

            _regularDraftRevealed = true;
            StartDraftReveal();
        }

        private void ApplyDraftPick(DynamicBuffer<PlayerScoreEntry> buffer, int id,
            PlayerRunModifierStoreSystem store)
        {
            if (store == null || !_draftOffers.TryGetValue(id, out var offers))
                return;

            if (_lockedPicks.TryGetValue(id, out var locked) && locked.Card != null &&
                store.TryApplyCard(id, locked.Card, locked.Target, out _))
            {
                RecordRevealedPick(buffer, id, locked.Card, locked.Target);
                return;
            }

            ApplyTimeoutPick(buffer, id, offers, store);
        }

        private void StartDraftReveal()
        {

            _draftSecondsRemaining = 0f;
            _pickRevealTimer = PickRevealDuration;
            BroadcastDraftReveal();
        }

        private void ApplyTimeoutPick(DynamicBuffer<PlayerScoreEntry> buffer, int id,
            List<CardModifierDefinition> offers, PlayerRunModifierStoreSystem store)
        {
            foreach (var card in offers)
            {
                ModifierTarget target = card?.DraftTarget ?? ModifierTarget.None;
                if (CanApplyDraftCardToTarget(card, target) &&
                    store.TryApplyCard(id, card, target, out _))
                {
                    RecordRevealedPick(buffer, id, card, target);
                    return;
                }
            }
        }

        private void RecordRevealedPick(DynamicBuffer<PlayerScoreEntry> buffer, int id,
            CardModifierDefinition card, ModifierTarget target)
        {
            _revealedPicks.Add(new DraftCardRevealRpc
            {
                TurnRevision = _draftTurnRevision,
                Index = _revealedPicks.Count,
                PlayerName = FindPlayerName(buffer, id, "Player"),
                NetworkId = id,
                CardId = card.CardId,
                Target = (byte)target
            });
        }

        private void BroadcastDraftReveal()
        {
            BroadcastRPC(new DraftCardRevealRpc
            {
                TurnRevision = _draftTurnRevision,
                Index = -1,
                SecondsRemaining = _pickRevealTimer
            });
            foreach (var revealed in _revealedPicks)
            {
                var result = revealed;
                result.TurnRevision = _draftTurnRevision;
                result.SecondsRemaining = _pickRevealTimer;
                BroadcastRPC(result);
            }
            _draftSyncTimer = 1f;
        }

        private void BeginNextRound()
        {
            _currentRound++;
            _phase = RoundPhase.PreparingRound;
            _matchEnded = false;
            _activeDraftNetworkId = -1;
            _draftOffers.Clear();
            _eliminatedThisRound.Clear();
            _roundDeaths.Clear();
            _reportedWeaponDeaths.Clear();
            _finishingOrder.Clear();
            _draftOrder.Clear();
            _waitingForNextRound.Clear();
            _roundStartTimer = 0f;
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
            _draftOffers.Clear();
            _draftOrder.Clear();
            _roundStartTimer = 0f;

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

        private void BroadcastFinalResults(float deltaTime)
        {
            _finalSyncTimer -= deltaTime;
            if (_finalSyncTimer > 0f) return;

            BroadcastRPC(new FinalMatchResultsRpc
            {
                DraftTurnRevision = _draftTurnRevision,
                WinnerName = _winnerName
            });
            _finalSyncTimer = 1f;
        }

        private void RestartMatch(DynamicBuffer<PlayerScoreEntry> buffer)
        {
            for (int i = 0; i < buffer.Length; i++)
            {
                var entry = buffer[i];
                entry.Kills = 0;
                entry.Deaths = 0;
                entry.RoundWins = 0;
                entry.HeldCards = default;
                buffer[i] = entry;
            }

            _roundWinnerNetworkId = -1;
            _killQueue.Clear();
            World.GetExistingSystemManaged<PlayerRunModifierStoreSystem>()?.ClearMatch();
            World.GetExistingSystemManaged<ServerPlayerMovementSystem>()?.ResetMatchCombatState();
            PickupNetworkSync.ResetMatch();
            using var projectiles = World.EntityManager.CreateEntityQuery(
                ComponentType.ReadOnly<Projectile.ProjectileData>());
            using var projectileEntities = projectiles.ToEntityArray(Allocator.Temp);
            foreach (var projectile in projectileEntities)
                GhostGameObject.UpdateEntityCommandBuffer.DestroyEntity(projectile);

            BroadcastRPC(new RematchStartedRpc { DraftTurnRevision = _draftTurnRevision + 1 });
            BeginOpeningDraft(buffer, true);
        }

        private void EliminateRemainingPlayerGhosts()
        {
            World.GetExistingSystemManaged<ServerPlayerMovementSystem>()?.ClearShelters();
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
            _isOpeningDraft = false;
            _draftSecondsRemaining = 0f;
            _clientReadyPlayers.Clear();
            _clientDraftParticipants.Clear();
            _clientRevealedPicks.Clear();
            _pickRevealTimer = 0f;
            _clientShowingReveal = false;
            LocalPickLocked = false;
            IsLocalRoundWinner = false;
            for (int i = 0; i < _offeredCardIds.Length; i++) _offeredCardIds[i] = -1;
        }

        private void AnnounceKillFeed(int killer, int victim)
        {
            _killQueue.Enqueue(new KillInfo { KillerId = killer, VictimId = victim });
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

        private void StartCatchUpDraft()
        {
            _isCatchUpDraft = true;
            _regularDraftSecondsRemaining = _draftSecondsRemaining;
            (_draftOffers, _pausedDraftOffers) = (_pausedDraftOffers, _draftOffers);
            (_lockedPicks, _pausedLockedPicks) = (_pausedLockedPicks, _lockedPicks);
            StartCatchUpTurn();
        }

        private void StartCatchUpTurn()
        {
            _catchUpOffersPending = true;
            _draftOffers.Clear();
            _lockedPicks.Clear();
            _draftTurnRevision++;
            _draftSecondsRemaining = GetRules().SecondsPerDraftTurn;
            _draftSyncTimer = 0f;
        }

        private void CompleteCatchUpDraftTurn(DynamicBuffer<PlayerScoreEntry> buffer)
        {
            var store = World.GetExistingSystemManaged<PlayerRunModifierStoreSystem>();
            foreach (int id in _draftOffers.Keys)
            {
                ApplyDraftPick(buffer, id, store);
                if (_lateJoinersAwaitingCatchUp[id] == 1)
                    _lateJoinersAwaitingCatchUp.Remove(id);
                else
                    _lateJoinersAwaitingCatchUp[id]--;
            }

            if (_lateJoinersAwaitingCatchUp.Count > 0)
            {
                StartCatchUpTurn();
                return;
            }

            _isCatchUpDraft = false;
            (_draftOffers, _pausedDraftOffers) = (_pausedDraftOffers, _draftOffers);
            (_lockedPicks, _pausedLockedPicks) = (_pausedLockedPicks, _lockedPicks);
            _draftTurnRevision++;
            _draftSecondsRemaining = _regularDraftSecondsRemaining;
            _draftSyncTimer = 0f;
            if (_regularDraftRevealed)
                StartDraftReveal();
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

    public struct MageEliminationRpc : IRpcCommand
    {
        public int KillerNetworkId;
        public FixedString64Bytes KillerName;
        public FixedString64Bytes VictimName;
    }

    public struct PlayerJoinedEntryRpc : IRpcCommand
    {
        public FixedString64Bytes PlayerName;
    }

    public struct DraftOfferForPlayerRpc : IRpcCommand
    {
        public uint TurnRevision;
        public uint SyncSequence;
        public int RoundNumber;
        public int ActiveNetworkId;
        public byte IsOpeningDraft;
        public byte IsRoundWinner;
        public byte IsCatchUpDraft;
        public int CatchUpPicksRemaining;
        public float SecondsRemaining;
        public byte Locked;
        public int ReadyCount;
        public int PlayerCount;
        public int CardId0;
        public int CardId1;
        public int CardId2;
        public int CardId3;
        public int CardId4;
    }

    public struct DraftParticipantStatusRpc : IRpcCommand
    {
        public uint TurnRevision;
        public int NetworkId;
        public byte Locked;
    }

    public struct DraftCardRevealRpc : IRpcCommand
    {
        public uint TurnRevision;
        public int Index;
        public float SecondsRemaining;
        public FixedString64Bytes PlayerName;
        public int NetworkId;
        public int CardId;
        public byte Target;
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
        public int RoundsToWin;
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

    public struct FinalMatchResultsRpc : IRpcCommand
    {
        public uint DraftTurnRevision;
        public FixedString64Bytes WinnerName;
    }

    public struct RematchRequestRpc : IRpcCommand, IGhostGameObjectDirectedRPC
    {
        public Unity.Entities.Hash128 TargetGuid;
        public uint DraftTurnRevision;
    }

    public struct RematchStartedRpc : IRpcCommand
    {
        public uint DraftTurnRevision;
    }
}
