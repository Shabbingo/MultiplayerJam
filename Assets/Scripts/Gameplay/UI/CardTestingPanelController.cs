using System;
using System.Collections.Generic;
using System.Linq;
using Gameplay.Leaderboard;
using Unity.Entities;
using Unity.MP_FPS.Cards;
using Unity.NetCode;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace Unity.MP_FPS
{
    public sealed class CardTestingPanelController : IDisposable
    {
        public static bool IsOpen { get; private set; }

        private readonly VisualElement m_Host;
        private readonly VisualElement m_Overlay;
        private readonly ScrollView m_List;
        private readonly TextField m_Search;
        private readonly Label m_Status;
        private readonly Button m_Close;
        private readonly Button m_ForceStartSolo;
        private readonly Slider m_HandOffsetX;
        private readonly Slider m_HandOffsetY;
        private readonly Slider m_HandOffsetZ;
        private readonly Button m_ResetHandPosition;
        private InputAction m_ToggleAction;
        private float m_RefreshTimer;
        private string m_LastFilter = string.Empty;
        private string m_BuiltFilter;
        private CardModifierCatalog m_BuiltCatalog;
        private readonly List<(CardModifierDefinition Card, ModifierTarget Target,
            Button Remove, Label Stack)> m_StackControls = new();
        private bool m_Disposed;

        public CardTestingPanelController(VisualElement hudRoot)
        {
            if (hudRoot == null)
            {
                return;
            }

            VisualTreeAsset template = Resources.Load<VisualTreeAsset>(
                "UI/CardTestingPanel");
            if (template == null)
            {
                Debug.LogError("CardTestingPanel.uxml could not be loaded.");
                return;
            }

            TemplateContainer view = template.Instantiate();
            view.AddToClassList("card-test-host");
            view.pickingMode = PickingMode.Ignore;
            hudRoot.Add(view);
            m_Host = view;
            m_Overlay = view.Q<VisualElement>("cardTestingOverlay");
            m_Overlay.pickingMode = PickingMode.Ignore;
            m_List = view.Q<ScrollView>("cardTestingList");
            m_Search = view.Q<TextField>("cardTestingSearch");
            m_Status = view.Q<Label>("cardTestingStatus");
            m_Close = view.Q<Button>("cardTestingClose");
            m_Close.clicked += Close;
            m_ForceStartSolo = view.Q<Button>("forceStartSolo");
            m_ForceStartSolo.clicked += ForceStartSolo;
            m_Search.RegisterValueChangedCallback(OnSearchChanged);
            m_HandOffsetX = view.Q<Slider>("handOffsetX");
            m_HandOffsetY = view.Q<Slider>("handOffsetY");
            m_HandOffsetZ = view.Q<Slider>("handOffsetZ");
            m_ResetHandPosition = view.Q<Button>("resetHandPosition");
            m_HandOffsetX.RegisterValueChangedCallback(OnHandPositionChanged);
            m_HandOffsetY.RegisterValueChangedCallback(OnHandPositionChanged);
            m_HandOffsetZ.RegisterValueChangedCallback(OnHandPositionChanged);
            m_ResetHandPosition.clicked += ResetHandPosition;

            EnsureToggleBinding();
        }

        public void Update()
        {
            EnsureToggleBinding();
            if (!IsOpen || m_Overlay == null)
            {
                return;
            }

            m_RefreshTimer -= Time.unscaledDeltaTime;
            m_ForceStartSolo.style.display =
                LeaderboardManager.ClientInstance?.CanForceStartSoloTest == true
                    ? DisplayStyle.Flex : DisplayStyle.None;
            if (m_RefreshTimer <= 0f)
            {
                Rebuild();
                m_RefreshTimer = 0.2f;
            }
        }

        private void EnsureToggleBinding()
        {
            if (m_Disposed || m_ToggleAction != null ||
                !InputSystemManager.TryGetFirstInputUser(out var user) ||
                user.actions is not InputSystem_Actions controls)
            {
                return;
            }

            m_ToggleAction = InputSystemManager.GetGameplayAction(controls,
                InputSystemManager.CardTestingActionName);
            if (m_ToggleAction != null)
            {
                m_ToggleAction.performed += OnTogglePerformed;
            }
        }

        private void ForceStartSolo()
        {
            if (LeaderboardManager.ClientInstance?.RequestSoloTestStart() == true)
                Close();
        }

        public void Dispose()
        {
            if (m_Disposed)
            {
                return;
            }

            m_Disposed = true;
            if (m_ToggleAction != null)
            {
                m_ToggleAction.performed -= OnTogglePerformed;
            }
            if (m_Close != null)
            {
                m_Close.clicked -= Close;
            }
            if (m_ForceStartSolo != null)
                m_ForceStartSolo.clicked -= ForceStartSolo;
            if (m_Search != null)
            {
                m_Search.UnregisterValueChangedCallback(OnSearchChanged);
            }
            m_HandOffsetX?.UnregisterValueChangedCallback(OnHandPositionChanged);
            m_HandOffsetY?.UnregisterValueChangedCallback(OnHandPositionChanged);
            m_HandOffsetZ?.UnregisterValueChangedCallback(OnHandPositionChanged);
            if (m_ResetHandPosition != null)
                m_ResetHandPosition.clicked -= ResetHandPosition;
            if (IsOpen)
            {
                Close();
            }
            m_Host?.RemoveFromHierarchy();
        }

        private void OnTogglePerformed(InputAction.CallbackContext context)
        {
            if (IsOpen)
            {
                Close();
            }
            else
            {
                TryOpen();
            }
        }

        internal bool TryOpen()
        {
            if (m_Disposed || !LeaderboardManager.CardTestingEnabled || m_Overlay == null ||
                GameSettings.Instance.GameState != GlobalGameState.InGame)
            {
                return false;
            }

            IsOpen = true;
            m_Overlay.pickingMode = PickingMode.Position;
            m_Overlay.AddToClassList("card-test-open");
            Utils.SetCursorVisible(true);
            RefreshHandPosition();
            m_RefreshTimer = 0f;
            Rebuild();
            m_Search?.Focus();
            return true;
        }

        private void Close()
        {
            IsOpen = false;
            if (m_Overlay != null)
            {
                m_Overlay.pickingMode = PickingMode.Ignore;
            }
            m_Overlay?.RemoveFromClassList("card-test-open");
            if (GameSettings.Instance.GameState == GlobalGameState.InGame &&
                !GameSettings.Instance.IsPauseMenuOpen)
            {
                Utils.SetCursorVisible(false);
            }
        }

        private void OnSearchChanged(ChangeEvent<string> evt)
        {
            m_LastFilter = evt.newValue?.Trim() ?? string.Empty;
            m_RefreshTimer = 0f;
        }

        private void OnHandPositionChanged(ChangeEvent<float> evt)
        {
            GameSettings.Instance.FirstPersonHandOffset =
                new Vector3(m_HandOffsetX.value, m_HandOffsetY.value, m_HandOffsetZ.value);
        }

        private void ResetHandPosition()
        {
            GameSettings.Instance.FirstPersonHandOffset = Vector3.zero;
            RefreshHandPosition();
        }

        private void RefreshHandPosition()
        {
            var offset = GameSettings.Instance.FirstPersonHandOffset;
            m_HandOffsetX.SetValueWithoutNotify(offset.x);
            m_HandOffsetY.SetValueWithoutNotify(offset.y);
            m_HandOffsetZ.SetValueWithoutNotify(offset.z);
        }

        private void Rebuild()
        {
            if (m_List == null || m_Status == null)
            {
                return;
            }

            CardModifierCatalog catalog = WeaponManager.Instance?
                .CardModifierCatalog;
            if (catalog == null || !TryGetLocalModifiers(out var modifiers))
            {
                m_Status.text = "Waiting for local player card state...";
                m_List.Clear();
                m_StackControls.Clear();
                m_BuiltCatalog = null;
                return;
            }

            m_Status.text =
                "Use − and + to remove or add one stack. Server confirmation updates the counts.";
            if (m_BuiltCatalog == catalog && m_BuiltFilter == m_LastFilter)
            {
                foreach (var control in m_StackControls)
                {
                    int count = modifiers.GetCardStacks(control.Card, control.Target);
                    control.Stack.text = count.ToString();
                    control.Remove.SetEnabled(count > 0);
                }
                return;
            }

            m_BuiltCatalog = catalog;
            m_BuiltFilter = m_LastFilter;
            m_List.Clear();
            m_StackControls.Clear();
            var cards = catalog.Cards.Where(card => card != null &&
                MatchesFilter(card, m_LastFilter))
                .OrderBy(card => card.Category)
                .ThenBy(card => card.DisplayName);
            foreach (CardModifierDefinition card in cards)
            {
                m_List.Add(BuildCardRow(card, in modifiers));
            }
        }

        private static bool MatchesFilter(CardModifierDefinition card,
            string filter)
        {
            if (string.IsNullOrEmpty(filter))
            {
                return true;
            }

            return card.DisplayName.IndexOf(filter,
                       StringComparison.OrdinalIgnoreCase) >= 0 ||
                   card.Description.IndexOf(filter,
                       StringComparison.OrdinalIgnoreCase) >= 0 ||
                   card.CategoryDisplayName.IndexOf(filter,
                       StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private VisualElement BuildCardRow(CardModifierDefinition card,
            in PlayerModifierStacks modifiers)
        {
            var row = new VisualElement();
            row.AddToClassList("card-test-row");
            if (card.Rarity == CardRarity.Rare)
            {
                row.AddToClassList("card-rarity-rare");
            }
            else if (card.Rarity == CardRarity.Epic)
            {
                row.AddToClassList("card-rarity-epic");
            }

            var details = new VisualElement();
            details.AddToClassList("card-test-details");
            var name = new Label(
                $"{card.DisplayName}  •  {card.CategoryDisplayName}  •  {card.Rarity}");
            name.AddToClassList("card-test-name");
            details.Add(name);
            var description = new Label(card.Description);
            description.AddToClassList("card-test-description");
            details.Add(description);
            row.Add(details);

            var targets = new VisualElement();
            targets.AddToClassList("card-test-targets");
            AddTargetControls(targets, card, ModifierTarget.LeftHand,
                "LEFT", in modifiers);
            AddTargetControls(targets, card, ModifierTarget.RightHand,
                "RIGHT", in modifiers);
            AddTargetControls(targets, card, ModifierTarget.Self,
                "SELF", in modifiers);
            row.Add(targets);
            return row;
        }

        private void AddTargetControls(VisualElement parent,
            CardModifierDefinition card, ModifierTarget target, string label,
            in PlayerModifierStacks modifiers)
        {
            if (!card.Allows(target))
            {
                return;
            }

            var group = new VisualElement();
            group.AddToClassList("card-test-target");
            var targetLabel = new Label(label);
            targetLabel.AddToClassList("card-test-target-label");
            group.Add(targetLabel);

            var remove = new Button(() => RequestChange(card, target, -1))
                { text = "−" };
            remove.AddToClassList("card-test-step");
            remove.SetEnabled(modifiers.GetCardStacks(card, target) > 0);
            group.Add(remove);

            var stack = new Label(
                modifiers.GetCardStacks(card, target).ToString());
            stack.AddToClassList("card-test-stack");
            group.Add(stack);
            m_StackControls.Add((card, target, remove, stack));

            var add = new Button(() => RequestChange(card, target, 1))
                { text = "+" };
            add.AddToClassList("card-test-step");
            group.Add(add);
            parent.Add(group);
        }

        private static void RequestChange(CardModifierDefinition card,
            ModifierTarget target, int delta)
        {
            LeaderboardManager.ClientInstance?.RequestCardTestChange(
                card.CardId, target, delta);
        }

        private static bool TryGetLocalModifiers(
            out PlayerModifierStacks modifiers)
        {
            foreach (World world in World.All)
            {
                if (!world.IsCreated || !world.IsClient())
                {
                    continue;
                }

                using EntityQuery query = world.EntityManager.CreateEntityQuery(
                    ComponentType.ReadOnly<PlayerModifierStacks>(),
                    ComponentType.ReadOnly<GhostOwnerIsLocal>());
                if (query.TryGetSingleton(out modifiers))
                {
                    return true;
                }
            }

            modifiers = default;
            return false;
        }
    }
}
