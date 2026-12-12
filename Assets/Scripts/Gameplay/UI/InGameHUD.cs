using UnityEngine;
using UnityEngine.UIElements;
using Gameplay.Leaderboard;
using Unity.Entities;
using Unity.NetCode;

namespace Unity.MP_FPS
{
    [RequireComponent(typeof(UIDocument))]
    public class InGameHUD : MonoBehaviour
    {
        [Header("Reticle Configuration")] [SerializeField]
        private float reticleBaseSize = 80f;

        // UI Element references
        private VisualElement m_RootElement;
        private ProgressBar m_HealthBar;
        private VisualElement m_PlayerHealthBarFill;
        private Label m_ReflectChargeLabel;
        private Label m_HealthLabel;
        private VisualElement m_ShieldRow;
        private Label m_RoundLabel;
        private VisualElement m_CardsRow;
        private VisualElement m_ReloadRing;
        private float m_ReloadDuration;
        private float m_ReloadProgress;
        private float m_ReloadFlashUntil;
        private int m_PreviousAmmo;
        private float m_NextCardRefresh;
        private Label m_GraceShieldLabel;
        private ProgressBar m_GraceShieldBar;
        private VisualElement m_DamageIndicatorLeft;
        private Label m_CombatHitMarker;
        private Label m_CombatReflectConfirmation;
        private VisualElement m_DamageIndicatorRight;
        private VisualElement m_DamageIndicatorFront;
        private VisualElement m_DamageIndicatorRear;
        private VisualElement[] m_DamageIndicators;
        private bool[] m_ActiveDamageIndicators;
        private Label m_ShrinkAmmoLabel;
        private Label m_ResizeClearanceStatus;
        private VisualElement m_UtilityAbilityContainer;
        private Label m_UtilityAbilityLabel;
        private VisualElement m_UtilityCooldownDial;
        private VisualElement m_UtilityActiveRing;
        private Label m_UtilityReticleTime;
        private float m_UtilityCooldownProgress;
        private float m_UtilityActiveProgress;
        private float m_UtilityActiveDuration;
        private VisualElement m_ReflectReticle;
        private float m_DeflectPulseUntil;
        private const float k_DeflectPulseDuration = 0.23f;
        private Label m_UtilityStatusLabel;
        private VisualElement m_Reticle;
        private CardTestingPanelController m_CardTestingPanel;

        internal bool TryOpenCheatMenu() => m_CardTestingPanel?.TryOpen() == true;

        // UI-side timer to ensure shot feedback is visible for a minimum duration.
        private float m_shotFeedbackTimer = 0f;
        private uint m_LastProcessedHitTick;
        private float m_DamageIndicatorTimer;

        // The reticle will stay white for at least 100ms after a shot.
        private const float k_ShotFeedbackDuration = 0.1f;
        private const float k_DamageIndicatorDuration = 0.75f;
        private static readonly Color k_HealthBarColor = new Color(0.29f, 0.83f, 0.43f, 0.75f);
        private const string k_CrossReticleClass = "kits-reticle-cross";
        private const string k_TCrossReticleClass = "kits-reticle-tcross";
        private const string k_CircularCrossClass = "kits-reticle-circularcross";
        private const string k_OpenCircularReticleClass = "kits-reticle-opencircular";

        // ECS query fields
        private World m_ClientWorld;
        private EntityManager m_EntityManager;
        private EntityQuery m_LocalPlayerQuery;

        void OnEnable()
        {
            m_RootElement = GetComponent<UIDocument>().rootVisualElement;
            m_CardTestingPanel = new CardTestingPanelController(m_RootElement);

            // Find the UI elements by name
            m_HealthBar = m_RootElement.Q<ProgressBar>("player-health-bar");
            m_ReflectChargeLabel = m_RootElement.Q<Label>("reflect-charge-label");
            m_GraceShieldLabel = m_RootElement.Q<Label>("grace-shield-label");
            m_GraceShieldBar = m_RootElement.Q<ProgressBar>("grace-shield-bar");
            m_DamageIndicatorLeft = m_RootElement.Q<VisualElement>(
                "damage-indicator-left");
            m_DamageIndicatorRight = m_RootElement.Q<VisualElement>(
                "damage-indicator-right");
            m_DamageIndicatorFront = m_RootElement.Q<VisualElement>(
                "damage-indicator-front");
            m_DamageIndicatorRear = m_RootElement.Q<VisualElement>(
                "damage-indicator-rear");
            m_DamageIndicators = new[]
            {
                m_DamageIndicatorLeft,
                m_DamageIndicatorRight,
                m_DamageIndicatorFront,
                m_DamageIndicatorRear
            };
            m_ActiveDamageIndicators = new bool[m_DamageIndicators.Length];
            if (m_HealthBar != null)
            {
                m_PlayerHealthBarFill = m_HealthBar.Q<VisualElement>(null, "unity-progress-bar__progress");
            }

            m_ShrinkAmmoLabel = m_RootElement.Q<Label>("shrink-ammo-label");
            m_UtilityAbilityContainer = m_RootElement.Q<VisualElement>(
                "utility-ability-container");
            m_UtilityAbilityLabel = m_RootElement.Q<Label>(
                "utility-ability-label");
            m_UtilityCooldownDial = m_RootElement.Q("utility-cooldown-dial");
            m_UtilityActiveRing = m_RootElement.Q("utility-active-ring");
            m_UtilityReticleTime = m_RootElement.Q<Label>("utility-reticle-time");
            m_UtilityCooldownDial.generateVisualContent += DrawUtilityCooldownDial;
            m_UtilityActiveRing.generateVisualContent += DrawUtilityActiveRing;
            m_ReflectReticle = m_RootElement.Q("reflect-reticle");
            m_CombatHitMarker = m_RootElement.Q<Label>("combat-hit-marker");
            m_CombatReflectConfirmation = m_RootElement.Q<Label>("combat-reflect-confirmation");
            m_ReflectReticle.generateVisualContent += DrawReflectReticle;
            m_UtilityStatusLabel = m_RootElement.Q<Label>(
                "utility-status-label");
            m_Reticle = m_RootElement.Q<VisualElement>("player-reticle");
            m_ResizeClearanceStatus = m_RootElement.Q<Label>("resize-clearance-status");
            m_HealthLabel = m_RootElement.Q<Label>("health-label");
            m_ShieldRow = m_RootElement.Q("shield-row");
            m_RoundLabel = m_RootElement.Q<Label>("hud-round");
            m_CardsRow = m_RootElement.Q("hud-cards");
            m_ReloadRing = m_RootElement.Q("reload-ring");
            m_ReloadRing.generateVisualContent += DrawReloadRing;
            ResetReloadRing();
            ResetUtilityActiveRing();
        }

        void OnDisable()
        {
            if (m_ReloadRing != null)
                m_ReloadRing.generateVisualContent -= DrawReloadRing;
            if (m_UtilityCooldownDial != null)
                m_UtilityCooldownDial.generateVisualContent -= DrawUtilityCooldownDial;
            if (m_UtilityActiveRing != null)
                m_UtilityActiveRing.generateVisualContent -= DrawUtilityActiveRing;
            if (m_ReflectReticle != null)
                m_ReflectReticle.generateVisualContent -= DrawReflectReticle;
            m_CardTestingPanel?.Dispose();
            m_CardTestingPanel = null;
        }

        private void InitializeEcs()
        {
            // Find the active client world
            foreach (var world in World.All)
            {
                if (world.IsClient())
                {
                    m_ClientWorld = world;
                    m_EntityManager = world.EntityManager;
                    break;
                }
            }

            if (m_EntityManager != null)
            {
                // This query finds the single entity that is both a predicted player ghost
                // and is owned by the local client.
                m_LocalPlayerQuery = m_EntityManager.CreateEntityQuery(
                    ComponentType.ReadOnly<PredictedPlayerGhost>(),
                    ComponentType.ReadOnly<Cards.PlayerModifierStacks>(),
                    ComponentType.ReadOnly<GhostOwnerIsLocal>()
                );
            }
        }

        void LateUpdate()
        {
            m_CardTestingPanel?.Update();
            // Toggle HUD visibility based on the overall game state
            bool isInGame = GameSettings.Instance.GameState == GlobalGameState.InGame;
            if (m_RootElement.style.display != (isInGame ? DisplayStyle.Flex : DisplayStyle.None))
            {
                m_RootElement.style.display = isInGame ? DisplayStyle.Flex : DisplayStyle.None;
            }

            if (!isInGame)
            {
                ResetReloadRing();
                ResetUtilityActiveRing();
                ResetReflectReticle();
                return;
            }

            // If the world was destroyed (e.g., returned to main menu), try to re-initialize
            if (m_ClientWorld == null || !m_ClientWorld.IsCreated)
            {
                InitializeEcs();
            }

            // Ensure the ECS systems are ready
            if (m_EntityManager == null || !m_LocalPlayerQuery.HasSingleton<PredictedPlayerGhost>())
            {
                // No local player entity found, hide the HUD. This occurs when the player is dead.
                m_RootElement.style.display = DisplayStyle.None;
                ResetReloadRing();
                ResetUtilityActiveRing();
                ResetReflectReticle();
                return;
            }

            // Get the player's data directly from the ECS component
            PredictedPlayerGhost playerData = m_LocalPlayerQuery.GetSingleton<PredictedPlayerGhost>();
            Cards.PlayerModifierStacks modifiers =
                m_LocalPlayerQuery.GetSingleton<Cards.PlayerModifierStacks>();

            bool hasShield = playerData.GraceShieldMaximum > 0f;
            m_ShieldRow.style.display = hasShield ? DisplayStyle.Flex : DisplayStyle.None;
            if (hasShield)
            {
                m_GraceShieldBar.highValue = playerData.GraceShieldMaximum;
                m_GraceShieldBar.value = playerData.GraceShieldAmount;
                float recharge = playerData.GraceShieldRechargeDelayRemaining;
                m_GraceShieldLabel.text = playerData.GraceShieldAmount <= 0f && recharge > 0f
                    ? $"SHIELD {recharge:0.0}s"
                    : $"SHIELD {Mathf.CeilToInt(playerData.GraceShieldAmount)}";
            }
            UpdateReflectStatus(in playerData, in modifiers);
            UpdateReflectReticle(in playerData);
            UpdateCombatConfirmation();
            UpdateMatchReadouts(in modifiers);
            UpdateUtilityAbilitySlot(in playerData);
            UpdateDamageIndicator(in playerData);

            var resizeState = playerData.ControllerState;
            bool growQueued = resizeState.PendingGrowCommands > 0;
            bool stayingSmall = resizeState.PendingNormalResize;
            if (m_ResizeClearanceStatus != null)
            {
                m_ResizeClearanceStatus.style.display =
                    growQueued || stayingSmall ? DisplayStyle.Flex : DisplayStyle.None;
                m_ResizeClearanceStatus.text = growQueued ? "Grow queued · Need more room" : "Staying small · Low clearance";
            }

            // Update Health Bar
            if (m_HealthBar != null)
            {
                m_HealthBar.highValue = playerData.MaxHealth > 0 ? playerData.MaxHealth : 100;
                m_HealthBar.value = playerData.CurrentHealth;
                m_HealthLabel.text = $"HEALTH {Mathf.CeilToInt(playerData.CurrentHealth)}";

                float healthRatio = playerData.MaxHealth > 0f
                    ? Mathf.Clamp01(playerData.CurrentHealth / playerData.MaxHealth)
                    : 0f;
                Color healthColor = Color.Lerp(Color.red, k_HealthBarColor,
                    healthRatio);

                // Apply the calculated color to the fill element's background
                m_PlayerHealthBarFill.style.backgroundColor = healthColor;
            }

            var weapon = WeaponManager.Instance.ResolveRuntimeProfile(
                WeaponManager.PrimaryWeaponId, in modifiers);
            int ammo = playerData.EquippedWeaponID == WeaponManager.PrimaryWeaponId
                ? playerData.CurrentAmmo : playerData.ControllerState.PrimaryWeaponAmmo;
            int capacity = weapon.SourceProfile != null ? weapon.MagazineSize : 0;
            m_ShrinkAmmoLabel.text = $"{ammo} / {capacity}";
            m_ShrinkAmmoLabel.style.color = ammo <= 0 ? new Color(1f, 0.49f, 0.43f) :
                ammo <= capacity * 0.3f ? new Color(1f, 0.82f, 0.53f) : Color.white;
            UpdateReloadRing(in playerData, in modifiers, weapon.ReloadTime, ammo);
            // Update Reticle
            UpdateReticleVisual(playerData, in modifiers);
        }

        private void UpdateDamageIndicator(in PredictedPlayerGhost playerData)
        {
            if (m_DamageIndicators == null)
            {
                return;
            }

            if (playerData.LastHitTick != 0 &&
                playerData.LastHitTick != m_LastProcessedHitTick)
            {
                m_LastProcessedHitTick = playerData.LastHitTick;
                HideDamageIndicators();

                bool damageWasBlocked = playerData.LastDamageAmount < 0f;
                int directionMarker = Mathf.RoundToInt(
                    Mathf.Abs(playerData.LastDamageAmount));
                if (directionMarker >= 1 && directionMarker <= 4)
                {
                    ShowDamageIndicator(directionMarker - 1, damageWasBlocked);
                }
                else
                {
                    ShowAllDamageIndicators(damageWasBlocked);
                }

                m_DamageIndicatorTimer = k_DamageIndicatorDuration;
            }

            if (m_DamageIndicatorTimer <= 0f)
            {
                HideDamageIndicators();
                return;
            }

            m_DamageIndicatorTimer = Mathf.Max(0f,
                m_DamageIndicatorTimer - Time.unscaledDeltaTime);
            float opacity = Mathf.Clamp01(m_DamageIndicatorTimer / 0.45f);
            for (int i = 0; i < m_DamageIndicators.Length; i++)
            {
                if (m_ActiveDamageIndicators[i] && m_DamageIndicators[i] != null)
                {
                    m_DamageIndicators[i].style.opacity = opacity;
                }
            }
        }

        private void ShowDamageIndicator(int index, bool damageWasBlocked)
        {
            if (index < 0 || index >= m_DamageIndicators.Length ||
                m_DamageIndicators[index] == null)
            {
                return;
            }

            VisualElement indicator = m_DamageIndicators[index];
            m_ActiveDamageIndicators[index] = true;
            indicator.EnableInClassList("damage-blocked", damageWasBlocked);
            indicator.style.display = DisplayStyle.Flex;
            indicator.style.opacity = 1f;
        }

        private void ShowAllDamageIndicators(bool damageWasBlocked)
        {
            for (int i = 0; i < m_DamageIndicators.Length; i++)
            {
                ShowDamageIndicator(i, damageWasBlocked);
            }
        }

        private void HideDamageIndicators()
        {
            if (m_DamageIndicators == null)
            {
                return;
            }

            for (int i = 0; i < m_DamageIndicators.Length; i++)
            {
                m_ActiveDamageIndicators[i] = false;
                if (m_DamageIndicators[i] != null)
                {
                    m_DamageIndicators[i].style.display = DisplayStyle.None;
                }
            }
        }

        private void UpdateUtilityAbilitySlot(
            in PredictedPlayerGhost playerData)
        {
            if (m_UtilityAbilityContainer == null)
            {
                return;
            }

            UtilityAbility ability =
                (UtilityAbility)playerData.PrimaryUtilityAbility;
            UtilityAbility stackedAbility =
                (UtilityAbility)playerData.StackedUtilityAbility;
            string binding = "RMB";
            if (InputSystemManager.TryGetFirstInputUser(out var inputUser))
            {
                var controls = (InputSystem_Actions)inputUser.actions;
                var action = InputSystemManager.GetGameplayAction(controls,
                    InputSystemManager.UtilityActionName);
                if (!string.Equals(action.bindings[0].effectivePath, "<Mouse>/rightButton",
                        System.StringComparison.OrdinalIgnoreCase))
                    binding = InputSystemManager.GetBindingDisplayName(action).ToUpperInvariant();
            }

            if (m_UtilityAbilityLabel != null)
            {
                string abilityName = UtilityAbilityCatalog.GetDisplayName(ability);
                if (stackedAbility == UtilityAbility.MegaJump ||
                    (stackedAbility == UtilityAbility.ForwardCharge &&
                     ability == UtilityAbility.MegaJump))
                    abilityName = "FORWARD LEAP";
                else if (stackedAbility != UtilityAbility.None)
                    abilityName = "CAMO + DASH";
                m_UtilityAbilityLabel.text =
                    ability == UtilityAbility.None ? "UTILITY" :
                        $"{binding} · {abilityName}";
            }

            float duration = Mathf.Max(0.1f,
                playerData.UtilityCooldownDuration > 0f
                    ? playerData.UtilityCooldownDuration
                    : 10f);
            float remaining = Mathf.Max(0f,
                playerData.GetUtilityCooldown(ability));
            if (stackedAbility != UtilityAbility.None)
                remaining = Mathf.Min(remaining, playerData.GetUtilityCooldown(stackedAbility));
            m_UtilityCooldownDial.style.display = ability == UtilityAbility.None
                ? DisplayStyle.None : DisplayStyle.Flex;
            float cooldownProgress = 1f - Mathf.Clamp01(remaining / duration);
            if (m_UtilityCooldownProgress != cooldownProgress)
            {
                m_UtilityCooldownProgress = cooldownProgress;
                m_UtilityCooldownDial.MarkDirtyRepaint();
            }

            float active = Mathf.Max(playerData.SmallDashEffectTimeRemaining,
                playerData.UtilityEffectTimeRemaining);
            if (active > 0f)
            {
                m_UtilityActiveDuration = Mathf.Max(m_UtilityActiveDuration, active);
                m_UtilityActiveProgress = Mathf.Clamp01(active / m_UtilityActiveDuration);
                m_UtilityActiveRing.style.display = DisplayStyle.Flex;
                m_UtilityReticleTime.style.display = DisplayStyle.Flex;
                m_UtilityReticleTime.text = $"{Mathf.Ceil(active * 10f) / 10f:0.0} s";
                m_UtilityActiveRing.MarkDirtyRepaint();
            }
            else
            {
                ResetUtilityActiveRing();
            }
            m_UtilityStatusLabel.text = ability == UtilityAbility.None ? "—" :
                remaining > 0f ? $"READY IN {Mathf.Ceil(remaining * 10f) / 10f:0.0} s" : "READY";
        }

        private void UpdateReflectStatus(in PredictedPlayerGhost playerData,
            in Cards.PlayerModifierStacks modifiers)
        {
            int charges = playerData.ReflectCharges;
            string status = playerData.ReflectShieldTimeRemaining > 0f
                ? $"REFLECT ACTIVE  {playerData.ReflectShieldTimeRemaining:0.0}s"
                : charges > 0
                    ? $"REFLECT READY  {charges}/{Mathf.Max(1, playerData.MaxReflectCharges)}"
                    : $"REFLECT  {playerData.ReflectCooldownTimeRemaining:0.0}s";
            if (modifiers.SecondChance > 0 && playerData.SecondChanceUsesRemaining >= 0)
                status += $"  ·  SECOND CHANCE {playerData.SecondChanceUsesRemaining}";
            m_ReflectChargeLabel.text = status;
        }

        private void ResetReflectReticle()
        {
            m_ReflectReticle.style.display = DisplayStyle.None;
            ShowCombatConfirmation(m_CombatHitMarker, 0f);
            ShowCombatConfirmation(m_CombatReflectConfirmation, 0f);
            m_DeflectPulseUntil = 0f;
        }

        private void UpdateCombatConfirmation()
        {
            var effects = VisualEffectManager.ClientInstance;
            float now = Time.unscaledTime;
            float hitAge = now - (effects?.LastLocalHitTime ?? float.NegativeInfinity);
            float reflectAge = now - (effects?.LastLocalDeflectTime ?? float.NegativeInfinity);
            var leaderboard = LeaderboardManager.ClientInstance;
            bool showKill = leaderboard != null && !leaderboard.IsDrafting && !leaderboard.IsMatchEnded &&
                UpdateKillHitMarker(m_CombatHitMarker, leaderboard.LastLocalKillTime);
            if (!showKill)
            {
                m_CombatHitMarker.RemoveFromClassList("kill-hit-marker");
                m_CombatHitMarker.style.scale = StyleKeyword.Null;
                ShowCombatConfirmation(m_CombatHitMarker, Mathf.Clamp01((0.22f - hitAge) / 0.12f));
            }
            ShowCombatConfirmation(m_CombatReflectConfirmation,
                Mathf.Clamp01((0.8f - reflectAge) / 0.3f));
        }

        internal static bool UpdateKillHitMarker(Label marker, float killTime)
        {
            float age = Time.unscaledTime - killTime;
            if (age >= 0.42f)
            {
                ShowCombatConfirmation(marker, 0f);
                return false;
            }

            float pulse = Mathf.Sin(Mathf.Clamp01(age / 0.24f) * Mathf.PI);
            float size = 1.05f + pulse * 0.45f;
            marker.AddToClassList("kill-hit-marker");
            marker.style.scale = new Scale(new Vector3(size, size, 1f));
            ShowCombatConfirmation(marker, Mathf.Clamp01((0.42f - age) / 0.19f));
            return true;
        }

        private static void ShowCombatConfirmation(Label label, float opacity)
        {
            if (label == null)
                return;

            label.style.display = opacity > 0f ? DisplayStyle.Flex : DisplayStyle.None;
            label.style.opacity = opacity;
        }

        private void UpdateReflectReticle(in PredictedPlayerGhost playerData)
        {
            float remaining = playerData.ReflectShieldTimeRemaining;
            bool active = remaining > 0f;
            if (active && VisualEffectManager.ClientInstance is { } effects)
                m_DeflectPulseUntil = effects.LastLocalDeflectTime + k_DeflectPulseDuration;
            m_ReflectReticle.style.display = active ? DisplayStyle.Flex : DisplayStyle.None;
            if (!active)
            {
                m_DeflectPulseUntil = 0f;
                return;
            }

            m_ReflectReticle.style.opacity = Mathf.Clamp01(remaining / 0.12f);
            m_ReflectReticle.MarkDirtyRepaint();
        }

        private void DrawReflectReticle(MeshGenerationContext context)
        {
            float x = m_ReflectReticle.contentRect.center.x;
            float pulse = Mathf.Clamp01((m_DeflectPulseUntil - Time.unscaledTime) / k_DeflectPulseDuration);
            var painter = context.painter2D;
            var ice = new Color(0.71f, 0.91f, 1f);
            painter.lineCap = LineCap.Round;
            for (int i = 0; i < 2; i++)
            {
                float spread = 21f - i * 4f;
                float y = 28f + i * 8f;
                if (pulse > 0f)
                {
                    DrawReflectArc(painter, x, y, spread, 9f,
                        new Color(0.30f, 0.75f, 1f, pulse * 0.22f));
                    DrawReflectArc(painter, x, y, spread, 5f,
                        new Color(ice.r, ice.g, ice.b, pulse * 0.48f));
                }

                Color line = Color.Lerp(ice, Color.white, pulse);
                line.a = Mathf.Lerp(i == 0 ? 0.9f : 0.65f, 1f, pulse);
                DrawReflectArc(painter, x, y, spread, 1.6f, line);
            }
        }

        private static void DrawReflectArc(Painter2D painter, float x, float y,
            float spread, float width, Color color)
        {
            painter.lineWidth = width;
            painter.strokeColor = color;
            painter.BeginPath();
            painter.MoveTo(new Vector2(x - spread, y));
            painter.QuadraticCurveTo(new Vector2(x, y - 10f), new Vector2(x + spread, y));
            painter.Stroke();
        }

        private void UpdateMatchReadouts(in Cards.PlayerModifierStacks modifiers)
        {
            var manager = LeaderboardManager.ClientInstance;
            int countdown = manager == null ? 0 : Mathf.CeilToInt(manager.RoundStartTimeRemaining);
            string round = manager == null || manager.CurrentRound <= 0 ? string.Empty :
                countdown > 0 ? $"ROUND {manager.CurrentRound}  /  {countdown}s" :
                    $"ROUND {manager.CurrentRound}";
            m_RoundLabel.text = round;
            m_RoundLabel.style.display = round.Length == 0 ? DisplayStyle.None : DisplayStyle.Flex;

            if (Time.unscaledTime < m_NextCardRefresh) return;
            m_NextCardRefresh = Time.unscaledTime + 0.15f;
            var catalog = WeaponManager.Instance?.CardModifierCatalog;
            int shown = 0;
            int overflow = 0;
            if (catalog != null)
            {
                foreach (var card in catalog.Cards)
                {
                    if (card == null) continue;
                    int count = modifiers.GetCardStacks(card, Cards.ModifierTarget.LeftHand) +
                        modifiers.GetCardStacks(card, Cards.ModifierTarget.RightHand) +
                        modifiers.GetCardStacks(card, Cards.ModifierTarget.Self);
                    if (count == 0) continue;
                    if (shown == 5)
                    {
                        overflow++;
                        continue;
                    }

                    VisualElement icon = GetCardSlot(shown++);
                    var label = (Label)icon[0];
                    if (ReferenceEquals(icon.userData, card) && label.userData is int oldCount &&
                        oldCount == count) continue;
                    icon.userData = card;
                    icon.style.backgroundImage = card.Icon != null
                        ? new StyleBackground(card.Icon) : StyleKeyword.Null;
                    string name = card.DisplayName.Trim();
                    string badge = name.Substring(0, Mathf.Min(2, name.Length)).ToUpperInvariant();
                    label.text = card.Icon == null ? $"{badge} ×{count}" : $"×{count}";
                    label.userData = count;
                }
            }
            if (overflow > 0)
            {
                var slot = GetCardSlot(shown++);
                slot.userData = null;
                slot.style.backgroundImage = StyleKeyword.Null;
                ((Label)slot[0]).text = $"+{overflow}";
            }
            while (m_CardsRow.childCount > shown)
                m_CardsRow.RemoveAt(m_CardsRow.childCount - 1);
        }

        private VisualElement GetCardSlot(int index)
        {
            if (index < m_CardsRow.childCount) return m_CardsRow[index];
            var slot = new VisualElement { pickingMode = PickingMode.Ignore };
            slot.AddToClassList("dock-card");
            slot.Add(new Label { pickingMode = PickingMode.Ignore });
            m_CardsRow.Add(slot);
            return slot;
        }

        private void ResetReloadRing()
        {
            m_ReloadDuration = 0f;
            m_ReloadFlashUntil = 0f;
            m_ReloadRing.style.display = DisplayStyle.None;
        }

        private void UpdateReloadRing(in PredictedPlayerGhost playerData,
            in Cards.PlayerModifierStacks modifiers, float baseDuration, int ammo)
        {
            bool reloading = playerData.ControllerState.IsReloadingState &&
                playerData.EquippedWeaponID == WeaponManager.PrimaryWeaponId;
            float now = Time.unscaledTime;
            if (reloading)
            {
                if (m_ReloadDuration <= 0f)
                    m_ReloadDuration = Mathf.Max(0.001f, Mathf.Max(playerData.ReloadTimer,
                        FirstPersonController.GetModifiedReloadTime(baseDuration, in playerData, in modifiers)));
                m_ReloadFlashUntil = 0f;
                m_ReloadProgress = Mathf.Clamp01(1f - playerData.ReloadTimer / m_ReloadDuration);
            }
            else if (m_ReloadDuration > 0f)
            {
                m_ReloadDuration = 0f;
                m_ReloadProgress = 1f;
                m_ReloadFlashUntil = ammo > m_PreviousAmmo ? now + 0.18f : 0f;
            }
            m_PreviousAmmo = ammo;
            bool visible = reloading || now < m_ReloadFlashUntil;
            m_ReloadRing.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
            if (visible) m_ReloadRing.MarkDirtyRepaint();
        }

        private void ResetUtilityActiveRing()
        {
            m_UtilityActiveDuration = 0f;
            m_UtilityActiveRing.style.display = DisplayStyle.None;
            m_UtilityReticleTime.style.display = DisplayStyle.None;
        }

        private void DrawUtilityCooldownDial(MeshGenerationContext context) =>
            DrawTimerRing(context, m_UtilityCooldownDial, m_UtilityCooldownProgress,
                new Color(0.74f, 0.51f, 1f));

        private void DrawUtilityActiveRing(MeshGenerationContext context) =>
            DrawTimerRing(context, m_UtilityActiveRing, m_UtilityActiveProgress,
                new Color(1f, 0.76f, 0.29f));

        private void DrawReloadRing(MeshGenerationContext context)
        {
            float alpha = m_ReloadFlashUntil > 0f
                ? Mathf.Clamp01((m_ReloadFlashUntil - Time.unscaledTime) / 0.18f) : 1f;
            DrawTimerRing(context, m_ReloadRing, m_ReloadProgress,
                new Color(0.30f, 0.91f, 1f, alpha));
        }

        private static void DrawTimerRing(MeshGenerationContext context,
            VisualElement ring, float progress, Color color)
        {
            Vector2 center = ring.contentRect.center;
            float radius = Mathf.Min(center.x, center.y) - 3f;
            if (radius <= 0f) return;
            var painter = context.painter2D;
            painter.lineWidth = 2f;
            painter.strokeColor = new Color(0.75f, 0.83f, 0.9f, 0.28f * color.a);
            painter.BeginPath();
            painter.Arc(center, radius, 0f, 360f);
            painter.Stroke();
            if (progress <= 0f) return;
            painter.lineCap = LineCap.Round;
            painter.strokeColor = color;
            painter.BeginPath();
            painter.Arc(center, radius, -90f, -90f + 360f * progress, ArcDirection.Clockwise);
            painter.Stroke();
        }

        private void UpdateReticleVisual(PredictedPlayerGhost playerData,
            in Cards.PlayerModifierStacks modifiers)
        {
            if (m_Reticle == null)
                return;

            if (m_shotFeedbackTimer > 0)
            {
                m_shotFeedbackTimer -= Time.deltaTime;
            }

            var weaponData = WeaponManager.Instance.ResolveRuntimeProfile(
                playerData.EquippedWeaponID, in modifiers).SourceProfile;

            if (weaponData == null)
            {
                m_Reticle.style.display = DisplayStyle.None;
                return;
            }

            // Update Reticle Type
            string desiredClass = GetReticleClassName(weaponData.ReticleType);

            // Remove all reticle classes that are NOT the desired one.
            if (desiredClass != k_CrossReticleClass) m_Reticle.RemoveFromClassList(k_CrossReticleClass);
            if (desiredClass != k_TCrossReticleClass) m_Reticle.RemoveFromClassList(k_TCrossReticleClass);
            if (desiredClass != k_OpenCircularReticleClass) m_Reticle.RemoveFromClassList(k_OpenCircularReticleClass);
            if (desiredClass != k_CircularCrossClass) m_Reticle.RemoveFromClassList(k_CircularCrossClass);

            // Now, add the correct class if it's not already present.
            if (!m_Reticle.ClassListContains(desiredClass))
            {
                m_Reticle.AddToClassList(desiredClass);
            }

            // Update Reticle Visibility
            if (m_Reticle.style.display == DisplayStyle.None)
            {
                if (m_Reticle.style.position != StyleKeyword.Initial)
                {
                    m_Reticle.style.position = StyleKeyword.Initial;
                    m_Reticle.style.left = StyleKeyword.Initial;
                    m_Reticle.style.top = StyleKeyword.Initial;
                }

                m_Reticle.style.display = DisplayStyle.Flex;
            }

            m_Reticle.style.width = reticleBaseSize;
            m_Reticle.style.height = reticleBaseSize;

            // Determine if the player can shoot
            bool isReloading = playerData.ControllerState.IsReloadingState;
            bool justFired = playerData.ControllerState.Shoot;
            bool isWeaponOnCooldown = playerData.WeaponCooldown < weaponData.CooldownInMs;

            if (justFired)
            {
                m_shotFeedbackTimer = k_ShotFeedbackDuration;
            }

            bool greyReticleVisual = false;

            // Weapon reloading
            if (isReloading)
            {
                m_shotFeedbackTimer = 0f;
            }
            // Weapon is on cooldown AND we are not in the shot feedback window.
            else if (isWeaponOnCooldown && m_shotFeedbackTimer <= 0)
            {
                greyReticleVisual = true;
            }

            // Update Reticle Color
            m_Reticle.style.unityBackgroundImageTintColor = greyReticleVisual
                ? new StyleColor(Color.grey)
                : new StyleColor(Color.white);
        }

        private string GetReticleClassName(ReticleType reticleType)
        {
            switch (reticleType)
            {
                case ReticleType.Cross: return k_CrossReticleClass;
                case ReticleType.TCross: return k_TCrossReticleClass;
                case ReticleType.OpenCircular: return k_OpenCircularReticleClass;
                case ReticleType.CircularCross: return k_CircularCrossClass;
                default: return "";
            }
        }
    }
}
