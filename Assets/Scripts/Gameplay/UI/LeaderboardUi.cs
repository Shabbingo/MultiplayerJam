using System.Collections.Generic;
using Gameplay.Leaderboard;
using Unity.Entities;
using Unity.NetCode;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;
using Unity.MP_FPS.Cards;

namespace Unity.MP_FPS.UI
{
    public class LeaderboardUi : MonoBehaviour
    {
        private const float OpenCardsHandleWidth = 24f;
        public VisualTreeAsset ScoreItemTemplate;
        public static bool IsInspectingCards { get; private set; }

        private World _currentClientWorld;
        private EntityQuery _inGameQuery;
        private VisualElement _rootElement;
        private VisualElement _scoreTable;
        private VisualElement _draftPanel;
        private ListView _listView;
        private Label _matchResultLabel;
        private Label _matchRestartLabel;
        private Button _restartMatchButton;
        private Label _matchTimerLabel;
        private Label _draftTitleLabel;
        private Label _draftPlayerLabel;
        private Label _draftTimerLabel;
        private Label _draftHelpLabel;
        private Label _draftCardDescription;
        private VisualElement _draftSelection;
        private VisualElement _draftReveal;
        private VisualElement _draftProgress;
        private VisualElement _draftRoundStart;
        private Label _draftKillHitMarker;
        private ScrollView _draftOpponents;
        private VisualElement _draftRevealGrid;
        private Button _draftLock;
        private float _nextDraftRosterRefresh;
        private bool _showingDraftReveal;
        private int _renderedRevealCount = -1;
        private readonly Dictionary<int, Label> _opponentStatuses = new();
        private readonly Label[] _draftCardNames = new Label[5];
        private readonly Label[] _draftCardTypes = new Label[5];
        private readonly VisualElement[] _draftCardIcons = new VisualElement[5];
        private readonly Label[] _draftCardDetails = new Label[5];
        private VisualElement _heldCardDetails;
        private Label _heldCardName;
        private Label _heldCardStacks;
        private Label _heldCardDescription;
        private VisualElement _heldCardStats;
        private Label _heldCardDetailIcon;
        private VisualElement _heldCardConnector;
        private VisualElement _heldCardEdge;
        private VisualElement _heldCardTab;
        private VisualElement _heldCardDrawer;
        private ListView _heldCardRows;
        private ScrollView _scoreScroll;
        private ScrollView _heldCardScroll;
        private VisualElement _hoveredIcon;
        private readonly Button[] _cardButtons =
            new Button[RoundCardRules.MaximumCardsPerOffer];
        private readonly List<ScoreUiPlayerInfo> _items = new();
        private readonly List<LeaderboardManager.PlayerScoreEntry> _lastScores = new();

        private float _timer;
        private bool _scoreboardHeld;
        private int _selectedCardId = -1;
        private uint _lastDraftRevision;
        private int _lastActiveDraftPlayerId = int.MinValue;
        private int _lastOfferHash;
        private bool _cursorReleasedForDraft;
        private bool _scoreboardOwnsCursor;
        private bool _heldCardDrawerOpen;
        private bool _scoreboardRestoreLock;

        private void Awake()
        {
            var uiDocument = GetComponent<UIDocument>();
            _rootElement = uiDocument.rootVisualElement;
            _rootElement.style.display = DisplayStyle.None;

            _scoreTable = _rootElement.Q<VisualElement>("score-table");
            _draftPanel = _rootElement.Q<VisualElement>("draft-panel");
            _listView = _rootElement.Q<ListView>("score-items");
            _matchResultLabel = _rootElement.Q<Label>("match-result");
            _matchRestartLabel = _rootElement.Q<Label>("match-restart");
            _restartMatchButton = _rootElement.Q<Button>("restart-match");
            _restartMatchButton.clicked += () => LeaderboardManager.ClientInstance?.RequestMatchRestart();
            _matchTimerLabel = _rootElement.Q<Label>("match-timer");
            _draftTitleLabel = _rootElement.Q<Label>("draft-title");
            _draftPlayerLabel = _rootElement.Q<Label>("draft-player");
            _draftTimerLabel = _rootElement.Q<Label>("draft-timer");
            _draftHelpLabel = _rootElement.Q<Label>("draft-help");
            _draftCardDescription = _rootElement.Q<Label>("draft-card-description");
            _draftSelection = _rootElement.Q("draft-selection");
            _draftReveal = _rootElement.Q("draft-reveal");
            _draftProgress = _rootElement.Q("draft-progress");
            _draftRoundStart = _rootElement.Q("draft-round-start");
            _draftKillHitMarker = _rootElement.Q<Label>("draft-kill-hit-marker");
            _draftOpponents = _rootElement.Q<ScrollView>("draft-opponents");
            _draftLock = _rootElement.Q<Button>("draft-lock");
            _draftLock.clicked += SubmitDraftPick;
            _draftRevealGrid = _rootElement.Q("draft-reveal-grid");
            _heldCardDetails = _rootElement.Q<VisualElement>("held-card-details");
            _heldCardName = _rootElement.Q<Label>("held-card-name");
            _heldCardStacks = _rootElement.Q<Label>("held-card-stacks");
            _heldCardDescription = _rootElement.Q<Label>("held-card-description");
            _heldCardStats = _rootElement.Q<VisualElement>("held-card-stats");
            _heldCardDetailIcon = _rootElement.Q<Label>("held-card-detail-icon");
            _heldCardConnector = _rootElement.Q<VisualElement>("held-card-connector");
            _heldCardEdge = _rootElement.Q<VisualElement>("held-card-edge");
            _heldCardTab = _rootElement.Q<VisualElement>("held-card-tab");
            _heldCardDrawer = _rootElement.Q<VisualElement>("held-card-drawer");
            _heldCardRows = _rootElement.Q<ListView>("held-card-rows");

            for (int i = 0; i < _cardButtons.Length; i++)
            {
                int capturedIndex = i;
                _cardButtons[i] = _rootElement.Q<Button>($"card-{i}");
                _cardButtons[i].clicked += () => SelectCard(capturedIndex);
                _draftCardIcons[i] = new VisualElement { pickingMode = PickingMode.Ignore };
                _draftCardIcons[i].AddToClassList("draft-icon");
                _draftCardNames[i] = new Label { pickingMode = PickingMode.Ignore };
                _draftCardNames[i].AddToClassList("draft-card-name");
                _draftCardDetails[i] = new Label { pickingMode = PickingMode.Ignore };
                _draftCardDetails[i].AddToClassList("draft-card-stats");
                _draftCardTypes[i] = new Label { pickingMode = PickingMode.Ignore };
                _draftCardTypes[i].AddToClassList("draft-card-type");
                _cardButtons[i].Add(_draftCardTypes[i]);
                _cardButtons[i].Add(_draftCardIcons[i]);
                _cardButtons[i].Add(_draftCardNames[i]);
                _cardButtons[i].Add(_draftCardDetails[i]);
                var selectedLabel = new Label("✓ SELECTED") { pickingMode = PickingMode.Ignore };
                selectedLabel.AddToClassList("draft-selected-label");
                _cardButtons[i].Add(selectedLabel);
                var selectionOutline = new VisualElement { pickingMode = PickingMode.Ignore };
                selectionOutline.AddToClassList("draft-selection-outline");
                _cardButtons[i].Add(selectionOutline);
            }


            _listView.itemsSource = _items;
            _listView.makeItem = () => ScoreItemTemplate.Instantiate();
            _listView.bindItem = (element, i) =>
            {
                var player = _items[i];
                bool local = IsLocalPlayer(player);
                element.Q<VisualElement>("row").EnableInClassList("slim-score-row--local", local);
                element.Q<Label>("name").text = local ? "YOU" : player.PlayerName;
                element.Q<Label>("wins").text = player.RoundWins.ToString();
                element.Q<Label>("kills").text = player.Kills.ToString();
                element.Q<Label>("deaths").text = player.Deaths.ToString();
            };
            _listView.selectionType = SelectionType.None;
            _listView.RefreshItems();

            _heldCardRows.itemsSource = _items;
            _heldCardRows.selectionType = SelectionType.None;
            _heldCardRows.makeItem = () =>
            {
                var row = new ScrollView(ScrollViewMode.Horizontal)
                {
                    horizontalScrollerVisibility = ScrollerVisibility.Hidden,
                    verticalScrollerVisibility = ScrollerVisibility.Hidden
                };
                row.contentContainer.AddToClassList("held-card-icons");
                row.RegisterCallback<WheelEvent>(evt =>
                {
                    if (row.horizontalScroller.highValue <= 0f || Mathf.Approximately(evt.delta.y, 0f)) return;
                    row.horizontalScroller.value = Mathf.Clamp(row.horizontalScroller.value + evt.delta.y * 12f,
                        0f, row.horizontalScroller.highValue);
                    evt.StopPropagation();
                });
                return row;
            };
            _heldCardRows.bindItem = (element, i) => BindHeldCards(((ScrollView)element).contentContainer, _items[i]);
            _scoreScroll = _listView.Q<ScrollView>();
            _heldCardScroll = _heldCardRows.Q<ScrollView>();
            _heldCardScroll.verticalScrollerVisibility = ScrollerVisibility.Hidden;
            _scoreScroll.verticalScroller.valueChanged += y => _heldCardScroll.verticalScroller.value = y;
            _heldCardScroll.verticalScroller.valueChanged += y => _scoreScroll.verticalScroller.value = y;
            _listView.RegisterCallback<GeometryChangedEvent>(_ => AlignHeldCardDrawer());
            _scoreTable.RegisterCallback<GeometryChangedEvent>(_ => AlignHeldCardDrawer());
            _heldCardDetails.RegisterCallback<GeometryChangedEvent>(_ => AlignHeldCardDetails());
            _heldCardEdge.RegisterCallback<PointerEnterEvent>(evt =>
            {
                if (evt.target != _heldCardEdge || !_scoreboardHeld) return;
                _heldCardDrawerOpen = true;
                _heldCardDrawer.style.display = DisplayStyle.Flex;
                AlignHeldCardDrawer();
                _heldCardRows.schedule.Execute(() =>
                    _heldCardScroll.verticalScroller.value = _scoreScroll.verticalScroller.value);
            });
            _heldCardEdge.RegisterCallback<PointerLeaveEvent>(evt =>
            {
                if (evt.target == _heldCardEdge) CloseHeldCardDrawer();
            });
        }

        private void AlignHeldCardDrawer()
        {
            float rowsTop = _scoreTable.WorldToLocal(_listView.worldBound.min).y;
            float rowsHeight = _listView.layout.height;
            float rowsCenter = rowsTop + rowsHeight * 0.5f;
            _heldCardTab.style.top = rowsCenter;
            _heldCardEdge.style.height = Mathf.Max(rowsTop + rowsHeight,
                rowsCenter + _heldCardTab.resolvedStyle.height * 0.5f);
            if (!_heldCardDrawerOpen) return;
            float space = _scoreTable.worldBound.xMin - _rootElement.worldBound.xMin - OpenCardsHandleWidth;
            float drawerWidth = Mathf.Clamp(space, 60f, 164f);
            _heldCardDrawer.style.width = drawerWidth;
            _heldCardDrawer.style.top = rowsTop;
            _heldCardEdge.style.width = drawerWidth + OpenCardsHandleWidth;
            AlignHeldCardDetails();
        }

        private void AlignHeldCardDetails()
        {
            if (_hoveredIcon == null || _heldCardDrawer.panel == null) return;
            Rect drawer = _heldCardDrawer.worldBound;
            Rect root = _rootElement.worldBound;
            float leftSpace = drawer.xMin - root.xMin - OpenCardsHandleWidth;
            bool fitsLeft = leftSpace >= 188f;
            float right = fitsLeft ? drawer.width + OpenCardsHandleWidth + 8f : 0f;
            float width = fitsLeft ? Mathf.Min(224f, leftSpace - 8f) :
                Mathf.Clamp(drawer.xMax - root.xMin, 60f, 224f);
            float iconY = _hoveredIcon.worldBound.center.y - drawer.yMin;
            float defaultTop = fitsLeft ? iconY - 32f : drawer.height + 6f;
            float maxTop = root.yMax - drawer.yMin - _heldCardDetails.layout.height - 6f;
            _heldCardDetails.style.top = Mathf.Clamp(defaultTop, root.yMin - drawer.yMin, Mathf.Max(root.yMin - drawer.yMin, maxTop));
            _heldCardDetails.style.right = right;
            _heldCardDetails.style.width = width;
            _heldCardConnector.style.top = iconY;
            _heldCardConnector.style.right = drawer.width + OpenCardsHandleWidth;
            _heldCardConnector.style.visibility = fitsLeft ? Visibility.Visible : Visibility.Hidden;
        }

        private void CloseHeldCardDrawer()
        {
            _heldCardDrawerOpen = false;
            if (_heldCardEdge != null)
            {
                _heldCardEdge.style.width = StyleKeyword.Null;
            }
            if (_heldCardDrawer != null) _heldCardDrawer.style.display = DisplayStyle.None;
            HideHeldCardDetails();
        }

        private void OnEnable()
        {
            GameInput.Actions.UI.ShowLeaderboard.started += OnShowLeaderboard;
            GameInput.Actions.UI.ShowLeaderboard.canceled += OnHideLeaderboard;
        }

        private void OnDisable()
        {
            _scoreboardHeld = false;
            UpdateScoreboardCursor(false);
            CloseHeldCardDrawer();
            GameInput.Actions.UI.ShowLeaderboard.started -= OnShowLeaderboard;
            GameInput.Actions.UI.ShowLeaderboard.canceled -= OnHideLeaderboard;
            if (_cursorReleasedForDraft)
            {
                Utils.SetCursorVisible(false);
                _cursorReleasedForDraft = false;
            }
        }

        private void OnShowLeaderboard(InputAction.CallbackContext context)
        {
            _scoreboardHeld = true;
            _rootElement.style.display = DisplayStyle.Flex;
            _timer = 0.5f;
        }

        private void OnDestroy()
        {
            if (_currentClientWorld != null && _currentClientWorld.IsCreated)
                _inGameQuery.Dispose();
        }

        private void OnHideLeaderboard(InputAction.CallbackContext context)
        {
            _scoreboardHeld = false;
            UpdateScoreboardCursor(false);
            CloseHeldCardDrawer();
            var manager = LeaderboardManager.ClientInstance;
            if (manager == null ||
                (!manager.IsMatchEnded && !manager.IsDrafting && !manager.IsPreparingRound))
            {
                _rootElement.style.display = DisplayStyle.None;
            }
        }

        private void InitializeClientWorld(World clientWorld)
        {
            if (_currentClientWorld != null && _currentClientWorld.IsCreated)
                _inGameQuery.Dispose();
            _lastScores.Clear();
            _lastActiveDraftPlayerId = int.MinValue;
            _draftOpponents.Clear();
            _opponentStatuses.Clear();
            _showingDraftReveal = false;
            _items.Clear();
            _listView.RefreshItems();
            _heldCardRows.RefreshItems();
            CloseHeldCardDrawer();
            if (clientWorld != null)
            {
                _inGameQuery = clientWorld.EntityManager.CreateEntityQuery(
                    ComponentType.ReadOnly<NetworkStreamInGame>(),
                    ComponentType.ReadOnly<NetworkStreamConnection>());
                _rootElement.style.display = DisplayStyle.None;
            }
            _currentClientWorld = clientWorld;
        }

        private void Update()
        {
            var manager = LeaderboardManager.ClientInstance;
            var clientWorld = manager != null && manager.GhostGameObject != null ? manager.World : null;
            if (clientWorld != null && !clientWorld.IsCreated) clientWorld = null;
            if (clientWorld != _currentClientWorld) InitializeClientWorld(clientWorld);
            if (_currentClientWorld == null ||
                (!manager.IsDrafting && !manager.IsMatchEnded && _inGameQuery.CalculateEntityCount() == 0))
            {
                UpdateScoreboardCursor(false);
                CloseHeldCardDrawer();
                _rootElement.style.display = DisplayStyle.None;
                return;
            }

            _matchTimerLabel.text =
                $"ROUND {manager.CurrentRound} — FIRST TO {manager.RoundWinsToWin} WINS";
            _restartMatchButton.style.display = manager.CanLocalPlayerRestartMatch
                ? DisplayStyle.Flex : DisplayStyle.None;
            bool showRoundStart = manager.Phase == RoundPhase.Combat &&
                Time.unscaledTime - manager.LastRoundStartedTime < 1.15f && !_scoreboardHeld;
            _draftRoundStart.style.display = showRoundStart ? DisplayStyle.Flex : DisplayStyle.None;
            if (manager.IsDrafting || manager.IsMatchEnded)
                InGameHUD.UpdateKillHitMarker(_draftKillHitMarker, manager.LastLocalKillTime);
            else
                _draftKillHitMarker.style.display = DisplayStyle.None;
            if (manager.IsDrafting)
            {
                UpdateScoreboardCursor(false);
                CloseHeldCardDrawer();
                ReleaseGameplayCursor();
                ShowDraft(manager);
            }
            else if (manager.IsPreparingRound)
            {
                RestoreGameplayCursor();
                ShowRoundPreparing(manager);
            }
            else if (manager.IsMatchEnded)
            {
                if (manager.CanLocalPlayerRestartMatch)
                {
                    UpdateScoreboardCursor(false);
                    ReleaseGameplayCursor();
                }
                else
                    RestoreGameplayCursor();
                ShowMatchEnded(manager);
            }
            else
            {
                RestoreGameplayCursor();
                ShowCombat(showRoundStart);
            }

            bool visible = _rootElement.style.display != DisplayStyle.None;
            UpdateScoreboardCursor(visible && _scoreboardHeld && !manager.IsDrafting &&
                !manager.CanLocalPlayerRestartMatch &&
                GameSettings.Instance != null && !GameSettings.Instance.IsPauseMenuOpen &&
                !CardTestingPanelController.IsOpen);
            if (!visible) return;
            _timer += Time.deltaTime;
            if (_timer < 0.5f) return;
            _timer = 0f;
            UpdateLeaderboardUI();
        }

        private void ShowDraft(LeaderboardManager manager)
        {
            _rootElement.style.display = DisplayStyle.Flex;
            _scoreTable.style.display = DisplayStyle.None;
            _draftPanel.style.display = DisplayStyle.Flex;

            bool reveal = manager.IsRevealingPicks;
            _draftPanel.EnableInClassList("draft-screen-revealing", reveal);
            _draftSelection.style.display = reveal ? DisplayStyle.None : DisplayStyle.Flex;
            _draftReveal.style.display = reveal ? DisplayStyle.Flex : DisplayStyle.None;
            bool canPick = manager.ActiveDraftNetworkId == manager.LocalNetworkId &&
                manager.LocalNetworkId >= 0;
            _draftTitleLabel.text = reveal ? "UPGRADES REVEALED" :
                canPick ? "CHOOSE YOUR UPGRADE" :
                manager.IsLocalRoundWinner ? "YOU ARE MAGUS SUPREME" : "WAITING FOR PICKS";
            int remaining = Mathf.CeilToInt(reveal ? manager.RevealSecondsRemaining : manager.DraftSecondsRemaining);
            _draftTimerLabel.text = $"{remaining / 60:00}:{remaining % 60:00}";
            _draftPlayerLabel.text = reveal ? $"Next round begins in {remaining}s" :
                manager.IsLocalRoundWinner ? "Allow the lesser mages to choose their spells." :
                manager.LocalPickLocked ? "Pick locked in" :
                manager.IsOpeningDraft ? "All players are choosing simultaneously" :
                "Players who lost the round are choosing";

            if (reveal)
            {
                _draftProgress.style.width = Length.Percent(Mathf.Clamp01(manager.RevealSecondsRemaining / 5f) * 100f);
                if (!_showingDraftReveal || _renderedRevealCount != manager.RevealedPicks.Count)
                    RenderRevealedPicks(manager);
                _showingDraftReveal = true;
                return;
            }

            _showingDraftReveal = false;
            int offerHash = 17;
            for (int i = 0; i < _cardButtons.Length; i++)
                offerHash = offerHash * 31 + manager.GetOfferedCardId(i);
            bool newOffer = _lastDraftRevision != manager.DraftRevision ||
                _lastActiveDraftPlayerId != manager.ActiveDraftNetworkId || _lastOfferHash != offerHash;
            if (newOffer)
            {
                _selectedCardId = -1;
                SetSelectedCardDescription(null);
                _lastActiveDraftPlayerId = manager.ActiveDraftNetworkId;
                _lastDraftRevision = manager.DraftRevision;
                _lastOfferHash = offerHash;
                _nextDraftRosterRefresh = 0f;
            }

            for (int i = 0; i < _cardButtons.Length; i++)
            {
                int id = manager.GetOfferedCardId(i);
                var card = manager.GetCardDefinition(id);
                var button = _cardButtons[i];
                button.style.display = card != null ? DisplayStyle.Flex : DisplayStyle.None;
                if (card == null) continue;
                if (newOffer)
                {
                    _draftCardNames[i].text = card.DisplayName;
                    StyleDraftCard(button, card, _draftCardTypes[i]);
                    _draftCardDetails[i].text = HeldCardStatText.DescribeDraft(card);
                    _draftCardIcons[i].style.backgroundImage =
                        new StyleBackground(CardPlaceholderSprites.Resolve(card));
                }
                button.SetEnabled(manager.IsLocalDraftTurn);
                button.EnableInClassList("draft-selected", id == _selectedCardId);
            }

            if (Time.unscaledTime >= _nextDraftRosterRefresh)
                RefreshDraftOpponents(manager);
            _draftHelpLabel.text = manager.LocalPickLocked || !canPick
                ? "Picks stay hidden until the reveal."
                : "Choose a card, then lock in your selection.";
            _draftLock.style.display = canPick ? DisplayStyle.Flex : DisplayStyle.None;
            RefreshDraftLock(manager);
        }

        private static void StyleDraftCard(VisualElement tile, CardModifierDefinition card,
            Label badge = null)
        {
            string type = HeldCardStatText.GetDraftType(card);
            bool spell = type == "SPELL";
            bool utility = type == "UTILITY";
            tile.EnableInClassList("draft-type-spell", spell);
            tile.EnableInClassList("draft-type-utility", utility);
            tile.EnableInClassList("draft-type-self", !spell && !utility);
            if (badge != null)
                badge.text = spell ? "SPELL\nOrb upgrade" :
                    utility ? "UTILITY\nUtility ability" : "SELF\nCaster upgrade";

            var rim = tile.Q<DraftRarityGlow>();
            if (rim == null)
            {
                rim = new DraftRarityGlow();
                tile.Insert(0, rim);
            }
            rim.Rarity = card.Rarity;
        }

        private void RefreshDraftOpponents(LeaderboardManager manager)
        {
            _nextDraftRosterRefresh = Time.unscaledTime + 0.25f;
            var scores = manager.GetScores();
            var remaining = new HashSet<int>(_opponentStatuses.Keys);
            foreach (var score in scores)
            {
                if (score.NetworkId == manager.LocalNetworkId) continue;
                remaining.Remove(score.NetworkId);
                if (!_opponentStatuses.TryGetValue(score.NetworkId, out var status))
                {
                    var row = new VisualElement();
                    row.AddToClassList("draft-opponent");
                    row.Add(new Label(score.PlayerName.ToString()));
                    status = new Label();
                    status.AddToClassList("draft-status");
                    row.Add(status);
                    _draftOpponents.Add(row);
                    _opponentStatuses.Add(score.NetworkId, status);
                }
                bool ready = manager.HasLockedDraftPick(score.NetworkId);
                status.text = ready ? "Ready" :
                    manager.IsDraftParticipant(score.NetworkId) ? "Choosing" : "Sitting out";
                status.EnableInClassList("draft-ready", ready);
            }
            foreach (int id in remaining)
            {
                _opponentStatuses[id].parent.RemoveFromHierarchy();
                _opponentStatuses.Remove(id);
            }
        }

        private void RenderRevealedPicks(LeaderboardManager manager)
        {
            _renderedRevealCount = manager.RevealedPicks.Count;
            _draftRevealGrid.Clear();
            _draftRevealGrid.EnableInClassList("draft-reveal-dense", _renderedRevealCount > 12);
            foreach (var pick in manager.RevealedPicks)
            {
                bool isLocal = pick.NetworkId == manager.LocalNetworkId;
                var card = manager.GetCardDefinition(pick.CardId);
                var tile = new VisualElement();
                tile.AddToClassList("draft-reveal-card");
                tile.EnableInClassList("draft-selected", isLocal);
                if (card != null)
                    StyleDraftCard(tile, card);
                var player = new Label(isLocal ? "You" : pick.PlayerName.ToString());
                player.AddToClassList("draft-card-name");
                tile.Add(player);
                var icon = new VisualElement();
                icon.AddToClassList("draft-icon");
                if (card != null)
                    icon.style.backgroundImage = new StyleBackground(CardPlaceholderSprites.Resolve(card));
                tile.Add(icon);
                var title = new Label(card?.DisplayName ?? "Upgrade");
                title.AddToClassList("draft-card-name");
                tile.Add(title);
                if (isLocal)
                    _draftRevealGrid.Insert(0, tile);
                else
                    _draftRevealGrid.Add(tile);
            }
        }

        private static Color GetRarityColor(CardRarity rarity)
        {
            return rarity switch
            {
                CardRarity.Rare => new Color(0.38f, 0.16f, 0.52f, 0.98f),
                CardRarity.Epic => new Color(0.48f, 0.31f, 0.08f, 0.98f),
                _ => new Color(0.14f, 0.22f, 0.30f, 0.96f)
            };
        }

        private void ShowRoundPreparing(LeaderboardManager manager)
        {
            _rootElement.style.display = DisplayStyle.Flex;
            _scoreTable.style.display = DisplayStyle.Flex;
            _draftPanel.style.display = DisplayStyle.None;
            _matchResultLabel.style.display = DisplayStyle.Flex;
            _matchRestartLabel.style.display = DisplayStyle.Flex;
            _matchResultLabel.text = $"ROUND {manager.CurrentRound}";
            _matchRestartLabel.text =
                $"STARTING IN {Mathf.CeilToInt(manager.RoundStartTimeRemaining)}";
            UpdateLeaderboardUI();
        }

        private void ShowMatchEnded(LeaderboardManager manager)
        {
            _rootElement.style.display = DisplayStyle.Flex;
            _scoreTable.style.display = DisplayStyle.Flex;
            _draftPanel.style.display = DisplayStyle.None;
            _matchResultLabel.style.display = DisplayStyle.Flex;
            _matchRestartLabel.style.display = DisplayStyle.Flex;
            _matchResultLabel.text = $"MATCH WINNER: {manager.WinnerName}";
            _matchRestartLabel.text = manager.CanLocalPlayerRestartMatch
                ? "Start a fresh match when you’re ready."
                : "Waiting for the host to restart.";
            UpdateLeaderboardUI();
        }

        private void ShowCombat(bool showRoundStart)
        {
            _scoreTable.style.display = _scoreboardHeld ? DisplayStyle.Flex : DisplayStyle.None;
            _draftPanel.style.display = DisplayStyle.None;
            _matchResultLabel.style.display = DisplayStyle.None;
            _matchRestartLabel.style.display = DisplayStyle.None;
            _rootElement.style.display = _scoreboardHeld || showRoundStart ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private void ReleaseGameplayCursor()
        {
            if (UnityEngine.Cursor.lockState != CursorLockMode.None || !UnityEngine.Cursor.visible)
                Utils.SetCursorVisible(true);
            _cursorReleasedForDraft = true;
        }

        private void RestoreGameplayCursor()
        {
            if (!_cursorReleasedForDraft) return;
            Utils.SetCursorVisible(false);
            _cursorReleasedForDraft = false;
        }

        private void UpdateScoreboardCursor(bool inspecting)
        {
            IsInspectingCards = inspecting;
            if (inspecting)
            {
                if (!_scoreboardOwnsCursor)
                    _scoreboardRestoreLock = UnityEngine.Cursor.lockState == CursorLockMode.Locked;
                _scoreboardOwnsCursor = true;
                if (UnityEngine.Cursor.lockState != CursorLockMode.None || !UnityEngine.Cursor.visible)
                    Utils.SetCursorVisible(true);
            }
            else if (_scoreboardOwnsCursor)
            {
                _scoreboardOwnsCursor = false;
                if (_scoreboardRestoreLock && GameSettings.Instance != null &&
                    GameSettings.Instance.GameState == GlobalGameState.InGame &&
                    !GameSettings.Instance.IsPauseMenuOpen && !CardTestingPanelController.IsOpen)
                    Utils.SetCursorVisible(false);
            }
        }

        private void BindHeldCards(VisualElement icons, ScoreUiPlayerInfo player)
        {
            icons.Clear();
            icons.EnableInClassList("held-card-icons--local", IsLocalPlayer(player));
            var catalog = WeaponManager.Instance?.CardModifierCatalog;
            if (catalog == null) return;
            foreach (var card in catalog.Cards)
            {
                if (card == null) continue;
                int left = player.HeldCards.GetCardStacks(card, ModifierTarget.LeftHand);
                int right = player.HeldCards.GetCardStacks(card, ModifierTarget.RightHand);
                int self = player.HeldCards.GetCardStacks(card, ModifierTarget.Self);
                int total = left + right + self;
                if (total == 0) continue;

                var icon = new VisualElement();
                icon.AddToClassList("held-card-icon");
                icon.style.backgroundColor = GetRarityColor(card.Rarity);
                icon.style.backgroundImage = new StyleBackground(CardPlaceholderSprites.Resolve(card));
                if (total > 1)
                {
                    var count = new Label($"×{total}") { pickingMode = PickingMode.Ignore };
                    count.AddToClassList("held-card-count");
                    icon.Add(count);
                }
                icon.RegisterCallback<PointerEnterEvent>(_ => ShowHeldCardDetails(icon, card, left, right, self));
                icon.RegisterCallback<PointerLeaveEvent>(_ =>
                {
                    if (_hoveredIcon == icon) HideHeldCardDetails();
                });
                icons.Add(icon);
            }
            if (icons.childCount == 0)
                icons.Add(new Label("—") { pickingMode = PickingMode.Ignore });
        }

        private static bool IsLocalPlayer(ScoreUiPlayerInfo player) =>
            player.PlayerId == LeaderboardManager.ClientInstance?.LocalNetworkId;

        private void ShowHeldCardDetails(VisualElement icon, CardModifierDefinition card, int left, int right, int self)
        {
            _hoveredIcon = icon;
            _heldCardName.text = card.DisplayName.ToUpperInvariant();
            _heldCardDetailIcon.text = string.Empty;
            _heldCardDetailIcon.style.backgroundImage = new StyleBackground(CardPlaceholderSprites.Resolve(card));
            var targets = new List<string>(3);
            if (left > 0) targets.Add($"ORB ×{left}");
            if (right > 0) targets.Add($"RIGHT HAND ×{right}");
            if (self > 0) targets.Add($"CASTER ×{self}");
            _heldCardStacks.text = string.Join("  •  ", targets);
            _heldCardDescription.text = card.Description;
            _heldCardStats.Clear();
            string stats = HeldCardStatText.Describe(card);
            foreach (string stat in stats.Split('\n'))
            {
                if (string.IsNullOrEmpty(stat)) continue;
                var label = new Label(stat) { pickingMode = PickingMode.Ignore };
                label.AddToClassList("held-card-stat");
                _heldCardStats.Add(label);
            }
            _heldCardStats.style.display = _heldCardStats.childCount > 0 ? DisplayStyle.Flex : DisplayStyle.None;
            _heldCardDetails.style.visibility = Visibility.Visible;
            AlignHeldCardDetails();
        }

        private void HideHeldCardDetails()
        {
            _hoveredIcon = null;
            if (_heldCardDetails != null)
                _heldCardDetails.style.visibility = Visibility.Hidden;
            if (_heldCardConnector != null)
                _heldCardConnector.style.visibility = Visibility.Hidden;
        }

        private void SelectCard(int index)
        {
            var manager = LeaderboardManager.ClientInstance;
            if (manager == null || !manager.IsLocalDraftTurn) return;
            int cardId = manager.GetOfferedCardId(index);
            if (manager.GetCardDefinition(cardId) == null) return;
            _selectedCardId = cardId;
            SetSelectedCardDescription(manager.GetCardDefinition(cardId)?.Description);
            RefreshDraftLock(manager);
        }

        private void SetSelectedCardDescription(string description)
        {
            bool hasDescription = !string.IsNullOrWhiteSpace(description);
            _draftCardDescription.text = hasDescription ? description.Trim() : string.Empty;
            _draftCardDescription.style.display = hasDescription ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private void SubmitDraftPick()
        {
            var manager = LeaderboardManager.ClientInstance;
            if (manager == null || !manager.IsLocalDraftTurn || _selectedCardId <= 0)
                return;
            var card = manager.GetCardDefinition(_selectedCardId);
            ModifierTarget target = card?.DraftTarget ?? ModifierTarget.None;
            if (!manager.CanApplyDraftCardToTarget(card, target)) return;
            manager.RequestDraftPick(_selectedCardId, target);
            _draftHelpLabel.text = "SUBMITTING PICK...";
            _draftLock.SetEnabled(false);
        }

        private void RefreshDraftLock(LeaderboardManager manager)
        {
            var card = manager.GetCardDefinition(_selectedCardId);
            _draftLock.text = manager.LocalPickLocked ? "Locked In" : "Lock In";
            _draftLock.SetEnabled(manager.IsLocalDraftTurn &&
                manager.CanApplyDraftCardToTarget(card, card?.DraftTarget ?? ModifierTarget.None));
        }

        private void UpdateLeaderboardUI()
        {
            var manager = LeaderboardManager.ClientInstance;
            if (manager == null) return;
            var scores = manager.GetScores();
            scores.Sort((a, b) =>
            {
                int result = b.RoundWins.CompareTo(a.RoundWins);
                if (result != 0) return result;
                result = b.Kills.CompareTo(a.Kills);
                return result != 0 ? result : a.Deaths.CompareTo(b.Deaths);
            });

            bool changed = scores.Count != _lastScores.Count;
            for (int i = 0; !changed && i < scores.Count; i++)
                changed = !scores[i].Equals(_lastScores[i]);
            if (!changed) return;

            HideHeldCardDetails();
            _lastScores.Clear();
            _lastScores.AddRange(scores);
            _items.Clear();
            foreach (var score in scores)
            {
                _items.Add(new ScoreUiPlayerInfo(score.NetworkId,
                    score.PlayerName.ToString(), score.Kills, score.Deaths,
                    score.RoundWins, score.HeldCards));
            }
            float rowsHeight = Mathf.Clamp(_items.Count * _listView.fixedItemHeight, _listView.fixedItemHeight, 240f);
            _listView.style.height = rowsHeight;
            _heldCardRows.style.height = rowsHeight;
            _listView.RefreshItems();
            _heldCardRows.RefreshItems();
        }
    }

    public class ScoreUiPlayerInfo
    {
        public int PlayerId;
        public string PlayerName;
        public int Kills;
        public int Deaths;
        public int RoundWins;
        public PlayerModifierStacks HeldCards;

        public ScoreUiPlayerInfo(int id, string name, int kills, int deaths,
            int roundWins, PlayerModifierStacks heldCards)
        {
            PlayerId = id;
            PlayerName = name;
            Kills = kills;
            Deaths = deaths;
            RoundWins = roundWins;
            HeldCards = heldCards;
        }
    }
}
