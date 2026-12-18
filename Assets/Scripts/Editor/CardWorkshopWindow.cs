using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Unity.MP_FPS.UI;

namespace Unity.MP_FPS.Cards.EditorTools
{
    public sealed class CardWorkshopWindow : EditorWindow
    {
        private const string DefaultCardFolder = "Assets/Data/Cards";
        // Explicit labels keep this static initializer free of Unity API calls.
        private static readonly string[] CategoryOptions =
        {
            "All", "General", "Foundational", "Build Around", "Synergy",
            "Utility", "Wildcard", "Shield Effects", "Self Effects"
        };
        private static readonly string[] RarityOptions = BuildEnumOptions<
            CardRarity>();

        private readonly List<CardModifierDefinition> m_AllCards = new();
        private readonly List<CardModifierDefinition> m_FilteredCards = new();
        private List<CardWorkshopIssue> m_Issues = new();
        private CardModifierCatalog m_Catalog;
        private CardModifierDefinition m_SelectedCard;
        private SerializedObject m_SelectedSerializedObject;
        private Vector2 m_ListScroll;
        private Vector2 m_DetailScroll;
        private Vector2 m_IssueScroll;
        private string m_Search = string.Empty;
        private int m_CategoryFilter;
        private int m_RarityFilter;
        private bool m_UtilityOnly;
        private bool m_ShowAllTuning;
        private Scene m_PreviewScene;
        private WeaponManager m_PreviewWeaponManager;
        private static readonly string[] DraftTargets = { "Orb", "Caster" };
        private int m_NewEffect;
        private int m_NewPlayerEffect;
        private int m_NewUtilityEffect;
        private static readonly WorkshopEffectKind[] UtilityEffectLibrary =
        {
            WorkshopEffectKind.ActiveCamo, WorkshopEffectKind.ForwardCharge,
            WorkshopEffectKind.MegaJump, WorkshopEffectKind.SmallDash
        };
        private static readonly string[] UtilityEffectLibraryLabels =
            { "Active Camo", "Forward Charge", "Mega Jump", "Small Dash" };
        private static readonly WorkshopEffectKind[] PlayerEffectLibrary =
        {
            WorkshopEffectKind.MaximumHealth, WorkshopEffectKind.ReflectCharges,
            WorkshopEffectKind.SurviveLethalHit, WorkshopEffectKind.ShieldMovementSpeed,
            WorkshopEffectKind.HealOnReflect, WorkshopEffectKind.SwapOnReflect,
            WorkshopEffectKind.ShieldDecoys, WorkshopEffectKind.ProjectileAbsorption,
            WorkshopEffectKind.SlowOnReflect, WorkshopEffectKind.LargeSizeCapacity,
            WorkshopEffectKind.SmallSizeCapacity, WorkshopEffectKind.ShrinkShockwave,
            WorkshopEffectKind.LandingStomp, WorkshopEffectKind.SmallSizeMobility,
            WorkshopEffectKind.SmallSizeDamageTradeoff
        };
        private static readonly string[] PlayerEffectLibraryLabels =
            { "Maximum Health", "Reflect Charges", "Survive Lethal Hit", "Shield Movement Speed",
              "Heal On Reflect", "Swap On Reflect", "Shield Decoys", "Projectile Absorption", "Slow On Reflect",
              "Large Size Capacity", "Small Size Capacity", "Shrink Shockwave", "Landing Stomp",
              "Small Size Mobility", "Small Size Damage Tradeoff" };
        private static readonly WorkshopEffectKind[] EffectLibrary =
        {
            WorkshopEffectKind.BulletSpeed, WorkshopEffectKind.BulletSize, WorkshopEffectKind.BulletLifetime,
            WorkshopEffectKind.DamageFalloffOverDistance,
            WorkshopEffectKind.Ammo, WorkshopEffectKind.ShotsPerSecond,
            WorkshopEffectKind.BulletMass, WorkshopEffectKind.Explosive,
            WorkshopEffectKind.Damage, WorkshopEffectKind.PelletsPerShot,
            WorkshopEffectKind.Spread, WorkshopEffectKind.ReloadTime,
            WorkshopEffectKind.GravityPull,
            WorkshopEffectKind.BlastRadiusScale, WorkshopEffectKind.LinearReloadTime,
            WorkshopEffectKind.Ricochet, WorkshopEffectKind.GrowthOverDistance,
            WorkshopEffectKind.WallPenetration, WorkshopEffectKind.SlowOnHit,
            WorkshopEffectKind.DamageOverTime, WorkshopEffectKind.LifeSteal,
            WorkshopEffectKind.TrackPlayers, WorkshopEffectKind.FollowAim,
            WorkshopEffectKind.LastRoundDamage, WorkshopEffectKind.HealthCostReload
        };
        private static readonly string[] EffectLibraryLabels = EffectLibrary.Select(effect =>
            effect == WorkshopEffectKind.DamageFalloffOverDistance ? "Damage Falloff Over Distance" :
            effect == WorkshopEffectKind.ShotsPerSecond ? "Shots Per Second" :
            System.Text.RegularExpressions.Regex.Replace(effect.ToString(), "(?<!^)[A-Z]", " $0")).ToArray();
        private GUIStyle m_TitleStyle;
        private GUIStyle m_CardNameStyle;
        private GUIStyle m_MutedStyle;
        private GUIStyle m_RarityStyle;

        [MenuItem("Tools/Multiplayer Jam/Card Workshop")]
        public static void Open()
        {
            CardWorkshopWindow window = GetWindow<CardWorkshopWindow>();
            window.titleContent = new GUIContent("Card Workshop");
            window.minSize = new Vector2(760f, 520f);
            window.Show();
        }

        private void OnEnable()
        {
            wantsMouseMove = true;
            titleContent = new GUIContent("Card Workshop");
            minSize = new Vector2(760f, 520f);
            EditorApplication.projectChanged += HandleProjectChanged;
            FindCatalog();
            ReloadCards();
        }

        private void OnDisable()
        {
            EditorApplication.projectChanged -= HandleProjectChanged;
            if (m_PreviewScene.IsValid())
                EditorSceneManager.ClosePreviewScene(m_PreviewScene);
        }

        private void HandleProjectChanged()
        {
            ReloadCards();
            Repaint();
        }

        private void OnGUI()
        {
            EnsureStyles();
            DrawHeader();
            DrawFilters();

            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUILayout.VerticalScope(
                           GUILayout.Width(Mathf.Clamp(position.width * 0.34f,
                               250f, 340f))))
                {
                    DrawCardList();
                }

                DrawVerticalSeparator();

                using (new EditorGUILayout.VerticalScope())
                {
                    DrawSelectedCard();
                }
            }
        }

        private void DrawHeader()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                GUILayout.Label("CARD WORKSHOP", m_TitleStyle,
                    GUILayout.Width(180f));
                GUILayout.FlexibleSpace();

                CardModifierCatalog nextCatalog =
                    (CardModifierCatalog)EditorGUILayout.ObjectField(
                        m_Catalog, typeof(CardModifierCatalog), false,
                        GUILayout.Width(220f));
                if (nextCatalog != m_Catalog)
                {
                    m_Catalog = nextCatalog;
                    ReloadCards();
                }

                if (GUILayout.Button("Refresh", EditorStyles.toolbarButton,
                        GUILayout.Width(64f)))
                {
                    ReloadCards();
                }

                if (GUILayout.Button("New Card", EditorStyles.toolbarButton,
                        GUILayout.Width(72f)))
                {
                    CreateCardTemplate();
                }
            }

            if (m_Catalog == null)
            {
                EditorGUILayout.HelpBox(
                    "Select or create a Card Modifier Catalog before adding " +
                    "cards to a draft pool.", MessageType.Warning);
            }
        }

        private void DrawFilters()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
            {
                GUILayout.Label("Search", GUILayout.Width(42f));
                string nextSearch = EditorGUILayout.TextField(m_Search,
                    GUILayout.MinWidth(118f));
                if (!string.Equals(nextSearch, m_Search,
                        StringComparison.Ordinal))
                {
                    m_Search = nextSearch;
                    ApplyFilters();
                }

                GUILayout.Label("Category", GUILayout.Width(55f));
                int nextCategory = EditorGUILayout.Popup(m_CategoryFilter,
                    CategoryOptions, GUILayout.Width(105f));
                GUILayout.Label("Rarity", GUILayout.Width(38f));
                int nextRarity = EditorGUILayout.Popup(m_RarityFilter,
                    RarityOptions, GUILayout.Width(90f));
                bool nextUtilityOnly = GUILayout.Toggle(m_UtilityOnly,
                    "Utilities only", GUILayout.Width(95f));

                if (nextCategory != m_CategoryFilter ||
                    nextRarity != m_RarityFilter ||
                    nextUtilityOnly != m_UtilityOnly)
                {
                    m_CategoryFilter = nextCategory;
                    m_RarityFilter = nextRarity;
                    m_UtilityOnly = nextUtilityOnly;
                    ApplyFilters();
                }
            }
        }

        private void DrawCardList()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label($"{m_FilteredCards.Count} of " +
                                $"{m_AllCards.Count} cards",
                    EditorStyles.boldLabel);
                GUILayout.FlexibleSpace();
                if (m_Catalog != null && GUILayout.Button("Add safe missing",
                        GUILayout.Width(110f)))
                {
                    AddSafeMissingCards();
                }
            }

            m_ListScroll = EditorGUILayout.BeginScrollView(m_ListScroll,
                EditorStyles.helpBox);
            foreach (CardModifierDefinition card in m_FilteredCards)
            {
                bool isSelected = card == m_SelectedCard;
                GUIStyle rowStyle = isSelected
                    ? GUI.skin.FindStyle("SelectionRect") ?? GUIStyle.none
                    : GUIStyle.none;
                using (new EditorGUILayout.HorizontalScope(
                           rowStyle,
                           GUILayout.Height(42f)))
                {
                    DrawRarityBadge(card.Rarity);

                    using (new EditorGUILayout.VerticalScope())
                    {
                        GUILayout.Label(card.DisplayName, m_CardNameStyle);
                        GUILayout.Label(
                            $"ID {card.CardId}  •  " +
                            card.CategoryDisplayName, m_MutedStyle);
                    }

                    Rect rowRect = GUILayoutUtility.GetLastRect();
                    if (Event.current.type == EventType.MouseDown &&
                        Event.current.button == 0 &&
                        rowRect.Contains(Event.current.mousePosition))
                    {
                        SelectCard(card);
                        Event.current.Use();
                    }

                    if (GUILayout.Button("Edit", GUILayout.Width(44f),
                            GUILayout.Height(30f)))
                    {
                        SelectCard(card);
                    }
                }
            }
            EditorGUILayout.EndScrollView();

            DrawValidationSummary();
        }

        private void DrawSelectedCard()
        {
            if (m_SelectedCard == null)
            {
                GUILayout.FlexibleSpace();
                GUILayout.Label("Select a card to tune it.",
                    EditorStyles.centeredGreyMiniLabel);
                GUILayout.FlexibleSpace();
                return;
            }

            if (m_SelectedSerializedObject == null ||
                m_SelectedSerializedObject.targetObject != m_SelectedCard)
            {
                m_SelectedSerializedObject = new SerializedObject(
                    m_SelectedCard);
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(m_SelectedCard.DisplayName, m_TitleStyle);
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("Ping", GUILayout.Width(48f)))
                {
                    EditorGUIUtility.PingObject(m_SelectedCard);
                }
                if (GUILayout.Button("Inspector", GUILayout.Width(70f)))
                {
                    Selection.activeObject = m_SelectedCard;
                }
                if (m_SelectedCard.IsWorkshopCard && !IsInCatalog(m_SelectedCard))
                {
                    using (new EditorGUI.DisabledScope(m_Catalog == null ||
                               !m_SelectedCard.HasEnabledWorkshopEffect ||
                               m_Catalog.FindById(m_SelectedCard.CardId) != null))
                    {
                        if (GUILayout.Button("Add to draft"))
                            AddCardsToCatalog(new[] { m_SelectedCard });
                    }
                }
                using (new EditorGUI.DisabledGroupScope(
                           !IsInCatalog(m_SelectedCard)))
                {
                    if (GUILayout.Button("Remove from draft",
                            GUILayout.Width(116f)))
                    {
                        RemoveFromCatalog(m_SelectedCard);
                    }
                }
            }

            m_DetailScroll = EditorGUILayout.BeginScrollView(m_DetailScroll);
            m_SelectedSerializedObject.Update();

            DrawSection("Identity", "m_CardId", "m_DisplayName",
                "m_Description", "m_Icon");
            DrawSection("Drafting", "m_Rarity", "m_BaseOfferWeight",
                "m_Category");
            DrawDraftTarget();
            DrawProperty("m_DraftTextOverride", "Short Text Override");
            EditorGUILayout.LabelField("Leave blank to generate stat lines from the card’s effects.",
                EditorStyles.wordWrappedMiniLabel);

            EditorGUILayout.Space(4f);
            if (m_SelectedCard.IsWorkshopCard || m_SelectedCard.UsesEffectRecipe)
            {
                DrawWorkshopEffects();
            }
            else
            {
                GUILayout.Label("Built-in Effect", EditorStyles.boldLabel);
                DrawProperty("m_Kind", "Modifier Kind");
                DrawEffectSummary(m_SelectedCard.Kind);
                DrawProperty("m_ValuePerStack", GetValueLabel(m_SelectedCard.Kind));
                DrawRelevantTuning(m_SelectedCard.Kind);

                EditorGUILayout.Space(4f);
                m_ShowAllTuning = EditorGUILayout.Foldout(m_ShowAllTuning,
                    "Raw serialized tuning (includes unused fields)", true);
                if (m_ShowAllTuning)
                {
                    using (new EditorGUI.IndentLevelScope())
                    {
                        DrawAllAdvancedTuning();
                    }
                }
                DrawWorkshopEffects();
            }

            DrawParticleLayers();
            bool changed = m_SelectedSerializedObject.ApplyModifiedProperties();
            DrawDraftPreview();
            DrawWeaponPreview();
            EditorGUILayout.EndScrollView();

            if (changed)
            {
                EditorUtility.SetDirty(m_SelectedCard);
                ApplyFilters();
                RefreshValidation();
            }

            DrawSelectedCardIssues();
        }

        private void DrawParticleLayers()
        {
            EditorGUILayout.Space(8f);
            GUILayout.Label("Projectile Particle Layers", EditorStyles.boldLabel);
            EditorGUILayout.LabelField("Non-AOE particles use 3×, 4.5×, and 6× scale at one, two, and three stacks. Emission increases by 10% per extra stack within the prefab's particle limit. AOE-matched layers follow the gameplay radius.",
                EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.LabelField("High projectile rates reduce particles per layer. All configured layers still play.", EditorStyles.wordWrappedMiniLabel);
            if (m_Catalog != null && m_Catalog.Cards.Count > CardParticleEffects.CatalogCapacity)
                EditorGUILayout.HelpBox("Projectile particle layers are supported on the first 64 catalog entries.", MessageType.Warning);

            var layers = m_SelectedSerializedObject.FindProperty("m_ParticleLayers");
            for (int i = 0; i < layers.arraySize; i++)
            {
                var layer = layers.GetArrayElementAtIndex(i);
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    var trigger = layer.FindPropertyRelative("Trigger");
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        EditorGUILayout.PropertyField(trigger, new GUIContent("Play on"));
                        if (GUILayout.Button("Remove", GUILayout.Width(65f)))
                        {
                            layers.DeleteArrayElementAtIndex(i);
                            break;
                        }
                    }
                    var prefab = layer.FindPropertyRelative("Prefab");
                    prefab.objectReferenceValue = EditorGUILayout.ObjectField("Particle prefab",
                        prefab.objectReferenceValue, typeof(ParticleSystem), false);
                    EditorGUILayout.PropertyField(layer.FindPropertyRelative("Offset"), new GUIContent("Local offset"));
                    EditorGUILayout.PropertyField(layer.FindPropertyRelative("Scale"));
                    if ((CardParticleTrigger)trigger.intValue != CardParticleTrigger.ProjectileTrail)
                        EditorGUILayout.PropertyField(layer.FindPropertyRelative("CleanupSeconds"), new GUIContent("Cleanup after (s)"));
                    if ((CardParticleTrigger)trigger.intValue is CardParticleTrigger.Impact or CardParticleTrigger.Expiry)
                    {
                        var matchRadius = layer.FindPropertyRelative("MatchAreaRadius");
                        EditorGUILayout.PropertyField(matchRadius, new GUIContent("Match AOE radius"));
                        if (matchRadius.boolValue)
                            EditorGUILayout.PropertyField(layer.FindPropertyRelative("AuthoredRadius"),
                                new GUIContent("Prefab radius at scale 1 (m)", "Set this to the particle effect's intended radius before scaling. Use Scale 1 to match the gameplay radius."));
                    }
                }
            }

            if (GUILayout.Button("Add particle layer"))
            {
                int index = layers.arraySize;
                layers.InsertArrayElementAtIndex(index);
                var layer = layers.GetArrayElementAtIndex(index);
                layer.FindPropertyRelative("Trigger").intValue = (int)CardParticleTrigger.ProjectileTrail;
                layer.FindPropertyRelative("Prefab").objectReferenceValue = null;
                layer.FindPropertyRelative("Offset").vector3Value = Vector3.zero;
                layer.FindPropertyRelative("Scale").floatValue = 1f;
                layer.FindPropertyRelative("CleanupSeconds").floatValue = 3f;
                layer.FindPropertyRelative("MatchAreaRadius").boolValue = false;
                layer.FindPropertyRelative("AuthoredRadius").floatValue = 1f;
            }
        }

        private void DrawWorkshopEffects()
        {
            GUILayout.Label("Card Effects", EditorStyles.boldLabel);
            EditorGUILayout.LabelField("Weapon effects apply to the chosen hand, or both hands on Self. Player effects apply to you regardless of target.", EditorStyles.wordWrappedMiniLabel);
            var effects = m_SelectedSerializedObject.FindProperty("m_WorkshopEffects");
            for (int i = 0; i < effects.arraySize; i++)
            {
                var effect = effects.GetArrayElementAtIndex(i);
                var kind = (WorkshopEffectKind)effect.FindPropertyRelative("Kind").enumValueIndex;
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        GUILayout.Label(ObjectNames.NicifyVariableName(kind.ToString()), EditorStyles.boldLabel);
                        if (GUILayout.Button("Reset", GUILayout.Width(54)))
                            SetEffectDefaults(effect, kind, effect.FindPropertyRelative("Enabled").boolValue);
                        if (GUILayout.Button("Remove", GUILayout.Width(64)))
                        {
                            effects.DeleteArrayElementAtIndex(i);
                            break;
                        }
                    }
                    EditorGUILayout.PropertyField(effect.FindPropertyRelative("Enabled"));
                    string behavior = kind switch
                    {
                        WorkshopEffectKind.Scatter => "Adds pellets and spread to the equipped weapon, with an optional magazine adjustment.",
                        WorkshopEffectKind.GravityPull => "In flight, projectiles pull nearby players. Pull strength adds per stack.",
                        WorkshopEffectKind.RapidFire => "On fire, damage and shot interval multipliers compound per stack.",
                        WorkshopEffectKind.ReloadTime => "On reload, the reload time multiplier compounds per stack.",
                        WorkshopEffectKind.BulletSpeed => "Scales projectile launch speed. 0.55 means 55% of normal speed.",
                        WorkshopEffectKind.BulletLifetime => "Set a base lifetime in seconds. Zero keeps the weapon default. If multiple effects set a base, the shortest wins. Multipliers apply after that.",
                        WorkshopEffectKind.BulletSize => "Scales projectile size. 1.5 means 50% larger.",
                        WorkshopEffectKind.Ammo => "Adds or removes rounds from the magazine per stack.",
                        WorkshopEffectKind.ShotsPerSecond => "Scales fire rate. 2 means twice as many shots per second.",
                        WorkshopEffectKind.BulletMass => "Adds downward acceleration to make projectiles arc. Uses projectile gravity.",
                        WorkshopEffectKind.Explosive => "Adds an impact blast. Blast radius increases per stack.",
                        WorkshopEffectKind.Damage => "Scales damage per stack.",
                        WorkshopEffectKind.PelletsPerShot => "Adds pellets per shot. Add Spread to fan them out.",
                        WorkshopEffectKind.Spread => "Adds an angular spread around the aim direction.",
                        WorkshopEffectKind.BlastRadiusScale => "Scales an existing blast radius.",
                        WorkshopEffectKind.LinearReloadTime => "Subtracts a fixed fraction of base reload time per stack, down to a minimum.",
                        WorkshopEffectKind.Ricochet => "Lets a projectile bounce off geometry. The speed retained applies on each bounce.",
                        WorkshopEffectKind.GrowthOverDistance => "In flight, the projectile gets larger as it travels.",
                        WorkshopEffectKind.WallPenetration => "Lets projectiles pass through eligible walls. Each penetration reduces damage.",
                        WorkshopEffectKind.SlowOnHit => "Slows players hit by the projectile. Each stack reduces their remaining movement speed.",
                        WorkshopEffectKind.DamageOverTime => "Applies the firing hand's size change over time. Add a Damage effect at zero to remove the immediate hit.",
                        WorkshopEffectKind.LifeSteal => "Restores health based on the damage dealt. Stacks increase the fraction restored.",
                        WorkshopEffectKind.TrackPlayers => "Projectiles steer toward opponents. Each stack increases turn speed.",
                        WorkshopEffectKind.FollowAim => "Projectiles steer toward your live aim point. Each stack increases turn speed.",
                        WorkshopEffectKind.LastRoundDamage => "The final round in the magazine deals extra damage. Bonuses add per stack.",
                        WorkshopEffectKind.HealthCostReload => "Reloads instantly for a fraction of maximum health. Extra stacks reduce the cost, and the reload leaves at least 1 health.",
                        WorkshopEffectKind.MaximumHealth => "Increases your maximum health at all sizes.",
                        WorkshopEffectKind.ReflectCharges => "Increases the maximum number of reflect charges you can hold.",
                        WorkshopEffectKind.SurviveLethalHit => "On lethal damage, survive at 1 health in small size. Uses refresh each round.",
                        WorkshopEffectKind.ScatterProfile => "Retired effect. Use Pellets Per Shot, Spread, and Ammo to tune the equipped weapon.",
                        _ => string.Empty
                    };
                    EditorGUILayout.LabelField(behavior, EditorStyles.wordWrappedMiniLabel);
                    if (kind is WorkshopEffectKind.BulletSpeed or WorkshopEffectKind.Explosive)
                        DrawEffectField(effect, "ApplyOnce", kind == WorkshopEffectKind.Explosive
                            ? "Use as minimum blast radius" : "Apply once regardless of stacks");
                    switch (kind)
                    {
                        case WorkshopEffectKind.Scatter:
                            DrawEffectField(effect, "ExtraPellets", "Extra pellets per stack");
                            DrawEffectField(effect, "SpreadDegrees", "Spread half-angle (°)");
                            DrawEffectField(effect, "MagazineDelta", "Magazine rounds per stack");
                            break;
                        case WorkshopEffectKind.GravityPull:
                            DrawEffectField(effect, "PullStrength", "Projectile pull per stack");
                            break;
                        case WorkshopEffectKind.RapidFire:
                            DrawEffectField(effect, "DamageMultiplier", "Damage multiplier per stack");
                            DrawEffectField(effect, "IntervalMultiplier", "Shot interval multiplier per stack");
                            DrawEffectField(effect, "MagazineDelta", "Magazine rounds per stack");
                            break;
                        case WorkshopEffectKind.ReloadTime:
                            DrawEffectField(effect, "ReloadMultiplier", "Reload multiplier per stack (1.2 = 20% longer)");
                            break;
                        case WorkshopEffectKind.BulletLifetime:
                            DrawEffectField(effect, "BaseProjectileLifetime", "Base lifetime (s, 0 = weapon default)");
                            DrawEffectField(effect, "StatMultiplier", "Lifetime multiplier per stack");
                            break;
                        case WorkshopEffectKind.BulletSpeed:
                        case WorkshopEffectKind.BulletSize:
                        case WorkshopEffectKind.ShotsPerSecond:
                        case WorkshopEffectKind.Damage:
                            DrawEffectField(effect, "StatMultiplier", "Multiplier per stack");
                            if (kind is WorkshopEffectKind.BulletSize or WorkshopEffectKind.Damage)
                                DrawEffectField(effect, "LinearStacking", "Add bonuses instead of compounding");
                            break;
                        case WorkshopEffectKind.BlastRadiusScale:
                            DrawEffectField(effect, "StatMultiplier", "Radius multiplier per stack");
                            break;
                        case WorkshopEffectKind.LinearReloadTime:
                            DrawEffectField(effect, "StatMultiplier", "Reduction fraction per stack");
                            DrawEffectField(effect, "MinimumMultiplier", "Minimum reload multiplier");
                            break;
                        case WorkshopEffectKind.Ricochet:
                            DrawEffectField(effect, "BounceCount", "Bounces per stack");
                            DrawEffectField(effect, "BounceRetention", "Speed retained after bouncing");
                            break;
                        case WorkshopEffectKind.DamageFalloffOverDistance:
                            DrawEffectField(effect, "DamageFalloffStart", "Falloff starts at (m)");
                            DrawEffectField(effect, "DamageFalloffEnd", "Minimum damage reached at (m)");
                            DrawEffectField(effect, "DamageFalloffMinimumPercent", "Minimum damage (%) per stack");
                            break;
                        case WorkshopEffectKind.GrowthOverDistance:
                            DrawEffectField(effect, "GrowthPerMetre", "Size growth per metre per stack");
                            break;
                        case WorkshopEffectKind.WallPenetration:
                            DrawEffectField(effect, "PenetrationCount", "Walls per stack");
                            DrawEffectField(effect, "WallDamageRetention", "Damage retained per wall");
                            break;
                        case WorkshopEffectKind.SlowOnHit:
                            DrawEffectField(effect, "EffectStrength", "Slow fraction per stack");
                            DrawEffectField(effect, "DurationSeconds", "Slow duration (s)");
                            break;
                        case WorkshopEffectKind.DamageOverTime:
                            DrawEffectField(effect, "EffectStrength", "Size change per second per stack");
                            DrawEffectField(effect, "DurationSeconds", "Effect duration (s)");
                            break;
                        case WorkshopEffectKind.LifeSteal:
                            DrawEffectField(effect, "EffectStrength", "Life steal fraction per stack");
                            break;
                        case WorkshopEffectKind.TrackPlayers:
                        case WorkshopEffectKind.FollowAim:
                            DrawEffectField(effect, "EffectStrength", "Turn speed contribution per stack");
                            break;
                        case WorkshopEffectKind.LastRoundDamage:
                            DrawEffectField(effect, "EffectStrength", "Bonus damage fraction per stack");
                            break;
                        case WorkshopEffectKind.HealthCostReload:
                            DrawEffectField(effect, "EffectStrength", "Base cost (fraction of max health)");
                            break;
                        case WorkshopEffectKind.MaximumHealth:
                            DrawEffectField(effect, "EffectStrength", "Maximum health bonus per stack");
                            break;
                        case WorkshopEffectKind.ReflectCharges:
                            DrawEffectField(effect, "EffectStrength", "Extra charges per stack (whole number)");
                            break;
                        case WorkshopEffectKind.SurviveLethalHit:
                            DrawEffectField(effect, "EffectStrength", "Uses per round per stack (whole number)");
                            DrawEffectField(effect, "DurationSeconds", "Protection duration (s)");
                            break;
                        case WorkshopEffectKind.ShieldMovementSpeed:
                            DrawEffectField(effect, "EffectStrength", "Speed bonus while shield is active");
                            break;
                        case WorkshopEffectKind.HealOnReflect:
                            DrawEffectField(effect, "EffectStrength", "Reflected damage healed per stack (fraction)");
                            break;
                        case WorkshopEffectKind.SwapOnReflect:
                            DrawEffectField(effect, "DurationSeconds", "Teleport freeze on reflect (s)");
                            break;
                        case WorkshopEffectKind.DeployableBubble:
                        case WorkshopEffectKind.DeployableWall:
                            DrawEffectField(effect, "CooldownSeconds", "Cooldown (s)");
                            DrawEffectField(effect, "DurationSeconds", "Active time (s)");
                            DrawEffectField(effect, "ShieldHealth", "Shield HP");
                            DrawEffectField(effect, "ShieldHeight", "Vertical size (m)");
                            DrawEffectField(effect, "ShieldWidth", "Horizontal size (m)");
                            DrawEffectField(effect, "ReflectDurationReductionPercent", "Reflect duration reduction (%)");
                            break;
                        case WorkshopEffectKind.ShieldDecoys:
                            DrawEffectField(effect, "EffectStrength", "Decoys per stack (whole number)");
                            DrawEffectField(effect, "DurationSeconds", "Decoy lifetime (s)");
                            break;
                        case WorkshopEffectKind.ProjectileAbsorption:
                            DrawEffectField(effect, "BlastRadius", "Base absorption radius (m)");
                            DrawEffectField(effect, "DurationSeconds", "Shield extension per stack (s)");
                            break;
                        case WorkshopEffectKind.SlowOnReflect:
                            DrawEffectField(effect, "EffectStrength", "Slow fraction per stack");
                            DrawEffectField(effect, "DurationSeconds", "Base slow duration (s)");
                            break;
                        case WorkshopEffectKind.LargeSizeCapacity:
                        case WorkshopEffectKind.SmallSizeCapacity:
                            DrawEffectField(effect, "EffectStrength", "Size health bonus fraction per stack");
                            DrawEffectField(effect, "StatMultiplier", "Damage reduction fraction per stack");
                            break;
                        case WorkshopEffectKind.ShrinkShockwave:
                            DrawEffectField(effect, "EffectStrength", "Shockwave damage per stack");
                            DrawEffectField(effect, "Force", "Knockback force per stack");
                            DrawEffectField(effect, "BlastRadius", "Radius (m)");
                            DrawEffectField(effect, "CooldownSeconds", "Cooldown (s)");
                            break;
                        case WorkshopEffectKind.LandingStomp:
                            DrawEffectField(effect, "EffectStrength", "Stomp damage per stack");
                            DrawEffectField(effect, "BlastRadius", "Knockback radius (m)");
                            DrawEffectField(effect, "SecondaryRadius", "Damage radius (m)");
                            DrawEffectField(effect, "StatMultiplier", "Large movement multiplier per stack");
                            break;
                        case WorkshopEffectKind.SmallSizeMobility:
                            DrawEffectField(effect, "EffectStrength", "Small movement and reload speed bonus");
                            break;
                        case WorkshopEffectKind.SmallSizeDamageTradeoff:
                            DrawEffectField(effect, "EffectStrength", "Damage bonus against larger players");
                            DrawEffectField(effect, "StatMultiplier", "Incoming damage multiplier per stack");
                            break;
                        case WorkshopEffectKind.ActiveCamo:
                            DrawEffectField(effect, "DurationSeconds", "Camo duration (s)");
                            DrawEffectField(effect, "CooldownSeconds", "Cooldown override (s)");
                            DrawEffectField(effect, "MirageTint", "Mirage tint");
                            DrawEffectField(effect, "MirageDistortion", "Mirage distortion");
                            DrawEffectField(effect, "MirageOpacity", "Mirage opacity");
                            DrawEffectField(effect, "MirageWobble", "Mirage wobble");
                            break;
                        case WorkshopEffectKind.ForwardCharge:
                            DrawEffectField(effect, "EffectStrength", "Impact damage");
                            DrawEffectField(effect, "DurationSeconds", "Charge duration (s)");
                            DrawEffectField(effect, "CooldownSeconds", "Cooldown override (s)");
                            DrawEffectField(effect, "ForwardSpeed", "Forward speed (m/s)");
                            DrawEffectField(effect, "PushForce", "Push force");
                            DrawEffectField(effect, "UpForce", "Upward force");
                            DrawEffectField(effect, "FrontDot", "Minimum forward dot");
                            break;
                        case WorkshopEffectKind.MegaJump:
                            DrawEffectField(effect, "EffectStrength", "Jump height multiplier");
                            DrawEffectField(effect, "CooldownSeconds", "Cooldown override (s)");
                            break;
                        case WorkshopEffectKind.SmallDash:
                            DrawEffectField(effect, "EffectStrength", "Movement speed multiplier");
                            DrawEffectField(effect, "DurationSeconds", "Dash duration (s)");
                            DrawEffectField(effect, "CooldownSeconds", "Cooldown override (s)");
                            break;
                        case WorkshopEffectKind.Ammo:
                            DrawEffectField(effect, "MagazineDelta", "Magazine rounds per stack");
                            break;
                        case WorkshopEffectKind.BulletMass:
                            DrawEffectField(effect, "DownwardAcceleration", "Downward acceleration (m/s²) per stack");
                            break;
                        case WorkshopEffectKind.Explosive:
                            DrawEffectField(effect, "BlastRadius", "Blast radius (m) per stack");
                            break;
                        case WorkshopEffectKind.PelletsPerShot:
                            DrawEffectField(effect, "ExtraPellets", "Extra pellets per stack");
                            break;
                        case WorkshopEffectKind.Spread:
                            DrawEffectField(effect, "SpreadDegrees", "Spread half-angle (°)");
                            break;
                    }
                }
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                m_NewEffect = EditorGUILayout.Popup("Weapon Effect Library", m_NewEffect, EffectLibraryLabels);
                if (GUILayout.Button("Add effect", GUILayout.Width(90)))
                {
                    int index = effects.arraySize;
                    effects.InsertArrayElementAtIndex(index);
                    SetEffectDefaults(effects.GetArrayElementAtIndex(index), EffectLibrary[m_NewEffect], true);
                }
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                m_NewPlayerEffect = EditorGUILayout.Popup("Player, Shield & Respawn Library", m_NewPlayerEffect, PlayerEffectLibraryLabels);
                if (GUILayout.Button("Add effect", GUILayout.Width(90)))
                {
                    int index = effects.arraySize;
                    effects.InsertArrayElementAtIndex(index);
                    SetEffectDefaults(effects.GetArrayElementAtIndex(index), PlayerEffectLibrary[m_NewPlayerEffect], true);
                }
            }
            if (m_SelectedCard.IsWorkshopCard || CardModifierDefinition.GetUtilityEffectKind(m_SelectedCard.Kind).HasValue)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    m_NewUtilityEffect = EditorGUILayout.Popup("Utility Effect Library", m_NewUtilityEffect, UtilityEffectLibraryLabels);
                    var kind = UtilityEffectLibrary[m_NewUtilityEffect];
                    bool hasUtility = false;
                    for (int i = 0; i < effects.arraySize; i++)
                    {
                        var existing = (WorkshopEffectKind)effects.GetArrayElementAtIndex(i).FindPropertyRelative("Kind").intValue;
                        hasUtility |= CardModifierDefinition.UtilityForEffect(existing) != UtilityAbility.None;
                    }
                    var rosterAbility = CardModifierDefinition.GetUtilityEffectKind(m_SelectedCard.Kind);
                    using (new EditorGUI.DisabledScope(hasUtility || (!m_SelectedCard.IsWorkshopCard && rosterAbility != kind)))
                    {
                        if (GUILayout.Button("Add effect", GUILayout.Width(90)))
                        {
                            int index = effects.arraySize;
                            effects.InsertArrayElementAtIndex(index);
                            SetEffectDefaults(effects.GetArrayElementAtIndex(index), kind, true);
                        }
                    }
                }
                EditorGUILayout.LabelField("One utility per card. Camo and Dash use the small slot; Charge and Jump use the large slot.", EditorStyles.wordWrappedMiniLabel);
            }
        }

        private static void DrawEffectField(SerializedProperty effect, string field, string label)
        {
            EditorGUILayout.PropertyField(effect.FindPropertyRelative(field), new GUIContent(label));
        }

        private static void SetEffectDefaults(SerializedProperty effect, WorkshopEffectKind kind, bool enabled)
        {
            effect.FindPropertyRelative("Kind").enumValueIndex = (int)kind;
            effect.FindPropertyRelative("Enabled").boolValue = enabled;
            effect.FindPropertyRelative("ExtraPellets").intValue = 5;
            effect.FindPropertyRelative("SpreadDegrees").floatValue = 7.5f;
            effect.FindPropertyRelative("MagazineDelta").intValue = kind == WorkshopEffectKind.Scatter ? -1 : 6;
            effect.FindPropertyRelative("PullStrength").floatValue = 6f;
            effect.FindPropertyRelative("DamageMultiplier").floatValue = 0.45f;
            effect.FindPropertyRelative("IntervalMultiplier").floatValue = 0.5f;
            effect.FindPropertyRelative("ReloadMultiplier").floatValue = 1.2f;
            effect.FindPropertyRelative("StatMultiplier").floatValue = kind switch
            {
                WorkshopEffectKind.BulletSpeed => 0.55f,
                WorkshopEffectKind.LinearReloadTime => 0.25f,
                WorkshopEffectKind.LargeSizeCapacity or WorkshopEffectKind.SmallSizeCapacity => 0.05f,
                WorkshopEffectKind.LandingStomp => 0.75f,
                WorkshopEffectKind.SmallSizeDamageTradeoff => 1.15f,
                _ => 1.2f
            };
            effect.FindPropertyRelative("MinimumMultiplier").floatValue = 0.25f;
            effect.FindPropertyRelative("BaseProjectileLifetime").floatValue = 0f;
            effect.FindPropertyRelative("LinearStacking").boolValue = false;
            effect.FindPropertyRelative("BounceCount").intValue = 1;
            effect.FindPropertyRelative("BounceRetention").floatValue = 0.8f;
            effect.FindPropertyRelative("GrowthPerMetre").floatValue = 0.0075f;
            effect.FindPropertyRelative("DamageFalloffStart").floatValue = 10f;
            effect.FindPropertyRelative("DamageFalloffEnd").floatValue = 30f;
            effect.FindPropertyRelative("DamageFalloffMinimumPercent").floatValue = 50f;
            effect.FindPropertyRelative("PenetrationCount").intValue = 1;
            effect.FindPropertyRelative("WallDamageRetention").floatValue = 0.5f;
            effect.FindPropertyRelative("EffectStrength").floatValue = kind switch
            {
                WorkshopEffectKind.DamageOverTime => 8f,
                WorkshopEffectKind.TrackPlayers => 25f,
                WorkshopEffectKind.FollowAim => 90f,
                WorkshopEffectKind.LastRoundDamage => 0.2f,
                WorkshopEffectKind.HealthCostReload => 0.08f,
                WorkshopEffectKind.MaximumHealth => 0.15f,
                WorkshopEffectKind.LargeSizeCapacity or WorkshopEffectKind.SmallSizeCapacity => 0.25f,
                WorkshopEffectKind.ShrinkShockwave => 10f,
                WorkshopEffectKind.LandingStomp or WorkshopEffectKind.ForwardCharge => 50f,
                WorkshopEffectKind.SmallSizeMobility => 0.1f,
                WorkshopEffectKind.SmallSizeDamageTradeoff => 0.15f,
                WorkshopEffectKind.ActiveCamo => 1f,
                WorkshopEffectKind.MegaJump => 3f,
                WorkshopEffectKind.SmallDash => 2f,
                WorkshopEffectKind.ShieldMovementSpeed => 0.3f,
                WorkshopEffectKind.ShieldDecoys => 1f,
                WorkshopEffectKind.ReflectCharges or WorkshopEffectKind.SurviveLethalHit => 1f,
                _ => 0.35f
            };
            effect.FindPropertyRelative("DurationSeconds").floatValue = kind switch
            {
                WorkshopEffectKind.DamageOverTime => 3f,
                WorkshopEffectKind.SurviveLethalHit => 0.75f,
                WorkshopEffectKind.SwapOnReflect => 0.15f,
                WorkshopEffectKind.ShieldDecoys => 2.5f,
                WorkshopEffectKind.ProjectileAbsorption => 0.25f,
                WorkshopEffectKind.ActiveCamo => 4f,
                WorkshopEffectKind.ForwardCharge => 1f,
                WorkshopEffectKind.MegaJump => 0f,
                WorkshopEffectKind.SlowOnReflect => 2.5f,
                _ => 2f
            };
            effect.FindPropertyRelative("DownwardAcceleration").floatValue = 16f;
            effect.FindPropertyRelative("BlastRadius").floatValue = kind switch
            {
                WorkshopEffectKind.ProjectileAbsorption => 2.25f,
                WorkshopEffectKind.ShrinkShockwave or WorkshopEffectKind.LandingStomp => 4f,
                _ => 1.5f
            };
            effect.FindPropertyRelative("SecondaryRadius").floatValue = 1f;
            effect.FindPropertyRelative("Force").floatValue = 30f;
            effect.FindPropertyRelative("CooldownSeconds").floatValue = kind == WorkshopEffectKind.ShrinkShockwave ? 10f : 0f;
            effect.FindPropertyRelative("ForwardSpeed").floatValue = 18f;
            effect.FindPropertyRelative("PushForce").floatValue = 12f;
            effect.FindPropertyRelative("UpForce").floatValue = 8f;
            effect.FindPropertyRelative("FrontDot").floatValue = 0.35f;
            effect.FindPropertyRelative("MirageTint").colorValue = new Color(0.35f, 0.85f, 1f, 1f);
            effect.FindPropertyRelative("MirageDistortion").floatValue = 0.012f;
            effect.FindPropertyRelative("MirageOpacity").floatValue = 0.78f;
            effect.FindPropertyRelative("MirageWobble").floatValue = 0.009f;
            effect.FindPropertyRelative("ApplyOnce").boolValue = false;
        }

        private static void DrawEffectSummary(CardModifierKind kind)
        {
            string summary = kind switch
            {
                CardModifierKind.ScatterWeapon => "When the selected hand fires, it uses the Scatter weapon profile. Tune the pellet count, spread, and magazine size below.",
                CardModifierKind.GravityWell => "Projectiles from the selected hand pull nearby players. Each stack increases pull strength.",
                CardModifierKind.RapidFire => "When the selected hand fires, this effect changes the interval between shots, damage, and magazine size. An interval multiplier below 1 makes it fire faster.",
                _ => null
            };
            if (summary != null)
                EditorGUILayout.HelpBox(summary, MessageType.Info);
        }

        private void DrawDraftTarget()
        {
            var target = m_SelectedSerializedObject.FindProperty("m_AllowedTargets");
            var allowed = (ModifierTarget)target.intValue;
            int current = (allowed & ModifierTarget.Self) != 0 ? 1 :
                (allowed & ModifierTarget.LeftHand) != 0 ? 0 : -1;
            int next = EditorGUILayout.Popup("Draft Target", current, DraftTargets);
            if (next != current && next >= 0)
                target.intValue = (int)(next == 0 ? ModifierTarget.LeftHand : ModifierTarget.Self);
        }

        private void DrawDraftPreview()
        {
            GUILayout.Label("In-game draft preview", EditorStyles.boldLabel);
            string type = HeldCardStatText.GetDraftType(m_SelectedCard);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                Color original = GUI.contentColor;
                GUI.contentColor = HeldCardStatText.GetDraftTypeColor(type);
                GUILayout.Label(type, EditorStyles.boldLabel);
                GUI.contentColor = original;
                Sprite icon = m_SelectedCard.Icon;
                if (icon != null && icon.texture != null)
                {
                    Rect preview = GUILayoutUtility.GetRect(56f, 56f, GUILayout.ExpandWidth(false));
                    Rect source = icon.rect;
                    GUI.DrawTextureWithTexCoords(preview, icon.texture, new Rect(
                        source.x / icon.texture.width, source.y / icon.texture.height,
                        source.width / icon.texture.width, source.height / icon.texture.height));
                }
                else
                {
                    GUILayout.Label("No sprite assigned", EditorStyles.miniLabel);
                }

                GUILayout.Label(m_SelectedCard.DisplayName, EditorStyles.boldLabel);
                string stats = HeldCardStatText.DescribeDraft(m_SelectedCard);
                if (!string.IsNullOrEmpty(stats))
                    GUILayout.Label(stats, EditorStyles.wordWrappedLabel);
                GUI.contentColor = HeldCardStatText.GetRarityAccent(m_SelectedCard.Rarity);
                GUILayout.Label(m_SelectedCard.Rarity.ToString().ToUpperInvariant(), EditorStyles.boldLabel);
                GUI.contentColor = original;
            }
        }

        private void DrawDamageFalloffChart(RuntimeWeaponProfile baseline, RuntimeWeaponProfile one,
            RuntimeWeaponProfile two)
        {
            float start = one.DamageFalloff.x;
            float end = one.DamageFalloff.y;
            float range = Mathf.Max(5f, Mathf.Ceil(end * 1.15f / 5f) * 5f);
            float topDamage = Mathf.Max(1f, Mathf.Max(baseline.Damage, Mathf.Max(one.Damage, two.Damage)));
            Color baseColor = EditorGUIUtility.isProSkin ? new Color(0.72f, 0.76f, 0.82f) : new Color(0.31f, 0.36f, 0.44f);
            Color oneColor = EditorGUIUtility.isProSkin ? new Color(0.32f, 0.82f, 1f) : new Color(0.01f, 0.38f, 0.58f);
            Color twoColor = EditorGUIUtility.isProSkin ? new Color(1f, 0.72f, 0.34f) : new Color(0.62f, 0.32f, 0.04f);

            EditorGUILayout.Space(6f);
            EditorGUILayout.LabelField("Damage vs. Distance", EditorStyles.boldLabel);
            Rect area = GUILayoutUtility.GetRect(140f, 150f, GUILayout.ExpandWidth(true));
            Rect plot = new Rect(area.x + 42f, area.y + 10f, Mathf.Max(1f, area.width - 56f), area.height - 32f);
            EditorGUI.DrawRect(plot, EditorGUIUtility.isProSkin ? new Color(0.12f, 0.14f, 0.18f) : new Color(0.84f, 0.86f, 0.89f));

            float hoverDistance = Mathf.Clamp01((Event.current.mousePosition.x - plot.x) / plot.width) * range;
            bool hovering = plot.Contains(Event.current.mousePosition) && Event.current.type != EventType.MouseLeaveWindow;
            if (Event.current.type is EventType.MouseMove or EventType.MouseLeaveWindow)
                Repaint();

            Vector2 PlotPoint(float distance, float damage) => new(
                Mathf.Lerp(plot.xMin, plot.xMax, distance / range),
                Mathf.Lerp(plot.yMax, plot.yMin, damage / topDamage * 0.93f));

            float DamageAt(RuntimeWeaponProfile profile, float distance) =>
                profile.Damage * WeaponModifierResolver.EvaluateDamageFalloff(profile.DamageFalloff, distance);

            void DrawSeries(RuntimeWeaponProfile profile, Color tint, float thickness)
            {
                float first = profile.DamageFalloff.x;
                float last = profile.DamageFalloff.y;
                Handles.color = tint;
                Handles.DrawAAPolyLine(thickness,
                    PlotPoint(0f, DamageAt(profile, 0f)),
                    PlotPoint(first, DamageAt(profile, first)),
                    PlotPoint(last, DamageAt(profile, last)),
                    PlotPoint(range, DamageAt(profile, range)));
            }

            if (Event.current.type == EventType.Repaint)
            {
                Handles.BeginGUI();
                Color previous = Handles.color;
                Handles.color = new Color(baseColor.r, baseColor.g, baseColor.b, 0.38f);
                Handles.DrawDottedLine(PlotPoint(start, 0f), PlotPoint(start, topDamage), 3f);
                Handles.DrawDottedLine(PlotPoint(end, 0f), PlotPoint(end, topDamage), 3f);
                DrawSeries(baseline, baseColor, 5f);
                DrawSeries(one, oneColor, 3.5f);
                DrawSeries(two, twoColor, 2f);
                if (hovering)
                {
                    Handles.color = new Color(baseColor.r, baseColor.g, baseColor.b, 0.65f);
                    Handles.DrawLine(PlotPoint(hoverDistance, 0f), PlotPoint(hoverDistance, topDamage));
                }
                Handles.color = previous;
                Handles.EndGUI();
            }

            GUI.Label(new Rect(area.x, plot.yMin, 42f, 18f), topDamage.ToString("0.##"), EditorStyles.miniLabel);
            GUI.Label(new Rect(area.x, plot.yMax - 14f, 42f, 18f), "0", EditorStyles.miniLabel);
            GUI.Label(new Rect(plot.xMin, plot.yMax + 1f, 42f, 18f), "0 m", EditorStyles.miniLabel);
            GUI.Label(new Rect(plot.xMax - 48f, plot.yMax + 1f, 48f, 18f), $"{range:0.#} m", EditorStyles.miniLabel);
            EditorGUILayout.LabelField($"Falloff starts at {start:0.##} m · Minimum at {end:0.##} m", EditorStyles.miniLabel);

            float sample = hovering ? hoverDistance : end;
            EditorGUILayout.LabelField($"{sample:0.##} m", EditorStyles.miniBoldLabel);
            using (new EditorGUILayout.HorizontalScope())
            {
                Color previous = GUI.contentColor;
                GUI.contentColor = baseColor;
                GUILayout.Label($"Base  {DamageAt(baseline, sample):0.##}", EditorStyles.miniBoldLabel);
                GUI.contentColor = oneColor;
                GUILayout.Label($"1 stack  {DamageAt(one, sample):0.##}", EditorStyles.miniBoldLabel);
                GUI.contentColor = twoColor;
                GUILayout.Label($"2 stacks  {DamageAt(two, sample):0.##}", EditorStyles.miniBoldLabel);
                GUI.contentColor = previous;
            }
        }

        private void DrawWeaponPreview()
        {
            var kind = m_SelectedCard.Kind;
            bool workshop = m_SelectedCard.IsWorkshopCard;

            EditorGUILayout.Space(8f);
            GUILayout.Label("Orb & caster tuning", EditorStyles.boldLabel);
            if (kind == CardModifierKind.ScorchedEarth)
            {
                EditorGUILayout.LabelField("Scorched Earth", "1 stack   →   2 stacks");
                float radius = m_SelectedCard.EffectRadiusMetres;
                float damage = m_SelectedCard.AreaDamagePerStack;
                float duration = m_SelectedCard.EffectDurationSeconds;
                float interval = m_SelectedCard.ScorchedEarthTickInterval;
                EditorGUILayout.LabelField("Starting radius (m)", $"{radius:0.###}   →   {radius:0.###}");
                EditorGUILayout.LabelField("Damage per tick", $"{damage:0.###}   →   {2f * damage:0.###}");
                EditorGUILayout.LabelField("Duration (s)", $"{duration:0.###}   →   {duration:0.###}");
                EditorGUILayout.LabelField("Damage tick interval (s)", $"{interval:0.###}   →   {interval:0.###}");
                EditorGUILayout.Space(4f);
            }
            if (m_PreviewWeaponManager == null && !m_PreviewScene.IsValid())
            {
                m_PreviewScene = EditorSceneManager.OpenPreviewScene("Assets/Scenes/Persistents.unity");
                m_PreviewWeaponManager = m_PreviewScene.GetRootGameObjects()
                    .Select(root => root.GetComponentInChildren<WeaponManager>(true))
                    .FirstOrDefault(manager => manager != null);
            }

            if (m_PreviewWeaponManager == null || m_PreviewWeaponManager.WeaponRegistry == null ||
                m_PreviewWeaponManager.CardModifierCatalog == null ||
                (!workshop && m_PreviewWeaponManager.CardModifierCatalog.FindByKind(kind) != m_SelectedCard))
            {
                EditorGUILayout.HelpBox("Preview requires this card to supply its modifier tuning in the game's catalog.", MessageType.Info);
                return;
            }

            ModifierTarget target = m_SelectedCard.DraftTarget;
            if (target == ModifierTarget.None) return;
            uint weaponId = WeaponManager.PrimaryWeaponId;
            var stacks = default(PlayerModifierStacks);
            var catalog = m_PreviewWeaponManager.CardModifierCatalog;
            var basePlayer = PlayerEffectResolver.Resolve(in stacks, catalog, m_SelectedCard);
            var baseline = m_PreviewWeaponManager.ResolveRuntimeProfile(weaponId, in stacks);
            stacks.TryAdd(m_SelectedCard, target);
            var one = m_PreviewWeaponManager.ResolveRuntimeProfile(weaponId, in stacks, m_SelectedCard);
            var onePlayer = PlayerEffectResolver.Resolve(in stacks, catalog, m_SelectedCard);
            stacks.TryAdd(m_SelectedCard, target);
            var two = m_PreviewWeaponManager.ResolveRuntimeProfile(weaponId, in stacks, m_SelectedCard);
            var twoPlayer = PlayerEffectResolver.Resolve(in stacks, catalog, m_SelectedCard);

            EditorGUILayout.LabelField("Stat", "Base   →   1 stack   →   2 stacks");
            if (workshop || m_SelectedCard.HasEnabledWorkshopEffect || kind == CardModifierKind.ScatterWeapon)
            {
                DrawPreviewStat("Pellets per shot", baseline.PelletCount, one.PelletCount, two.PelletCount);
                DrawPreviewStat("Spread half-angle (°)", baseline.ScatterHalfAngleDegrees, one.ScatterHalfAngleDegrees, two.ScatterHalfAngleDegrees);
            }
            if (workshop || m_SelectedCard.HasEnabledWorkshopEffect || kind == CardModifierKind.GravityWell)
                DrawPreviewStat("Pull strength", baseline.GravityWellPullStrength, one.GravityWellPullStrength, two.GravityWellPullStrength);
            DrawPreviewStat("Magazine (rounds)", baseline.MagazineSize, one.MagazineSize, two.MagazineSize);
            DrawPreviewStat("Shot interval (s)", baseline.FireInterval, one.FireInterval, two.FireInterval);
            DrawPreviewStat("Resolved damage", baseline.Damage, one.Damage, two.Damage);
            if (one.DamageFalloff.y > one.DamageFalloff.x || two.DamageFalloff.y > two.DamageFalloff.x)
                DrawDamageFalloffChart(baseline, one, two);
            if (workshop || m_SelectedCard.HasEnabledWorkshopEffect)
            {
                DrawPreviewStat("Reload time (s)", baseline.ReloadTime, one.ReloadTime, two.ReloadTime);
                DrawPreviewStat("Bullet speed (m/s)", baseline.ProjectileSpeed, one.ProjectileSpeed, two.ProjectileSpeed);
                if (m_SelectedCard.WorkshopEffects.Any(effect => effect.Kind == WorkshopEffectKind.BulletLifetime))
                    DrawPreviewStat("Bullet lifetime (s)", baseline.ProjectileLifetime, one.ProjectileLifetime, two.ProjectileLifetime);
                DrawPreviewStat("Bullet size (scale)", baseline.ProjectileScale, one.ProjectileScale, two.ProjectileScale);
                DrawPreviewStat("Shots per second", 1f / Mathf.Max(0.001f, baseline.FireInterval),
                    1f / Mathf.Max(0.001f, one.FireInterval), 1f / Mathf.Max(0.001f, two.FireInterval));
                DrawPreviewStat("Downward acceleration (m/s²)", baseline.ProjectileDownwardAcceleration,
                    one.ProjectileDownwardAcceleration, two.ProjectileDownwardAcceleration);
                DrawPreviewStat("Blast radius (m)", baseline.ExplosionRadius, one.ExplosionRadius, two.ExplosionRadius);
                DrawPreviewStat("Size growth per metre", baseline.GrowthPerMetre, one.GrowthPerMetre, two.GrowthPerMetre);
                DrawPreviewStat("Wall penetrations", baseline.WallPenetrations, one.WallPenetrations, two.WallPenetrations);
                if (m_SelectedCard.WorkshopEffects.Any(effect => effect.Kind == WorkshopEffectKind.SlowOnHit))
                    DrawPreviewStat("Movement slow (%)", baseline.SlowPercent * 100f, one.SlowPercent * 100f, two.SlowPercent * 100f);
                if (m_SelectedCard.WorkshopEffects.Any(effect => effect.Kind == WorkshopEffectKind.DamageOverTime))
                    DrawPreviewStat("Size change per second", baseline.BleedDamagePerSecond, one.BleedDamagePerSecond, two.BleedDamagePerSecond);
                if (m_SelectedCard.WorkshopEffects.Any(effect => effect.Kind == WorkshopEffectKind.LifeSteal))
                    DrawPreviewStat("Life steal (%)", baseline.LifeStealPercent * 100f, one.LifeStealPercent * 100f, two.LifeStealPercent * 100f);
                if (m_SelectedCard.WorkshopEffects.Any(effect => effect.Kind is WorkshopEffectKind.TrackPlayers or WorkshopEffectKind.FollowAim))
                    DrawPreviewStat("Guidance turn speed", baseline.HomingTurnSpeed, one.HomingTurnSpeed, two.HomingTurnSpeed);
                if (m_SelectedCard.WorkshopEffects.Any(effect => effect.Kind == WorkshopEffectKind.LastRoundDamage))
                    DrawPreviewStat("Last-round damage multiplier", baseline.LastWordDamageMultiplier, one.LastWordDamageMultiplier, two.LastWordDamageMultiplier);
                if (m_SelectedCard.WorkshopEffects.Any(effect => effect.Kind == WorkshopEffectKind.HealthCostReload))
                    EditorGUILayout.LabelField("Instant reload cost (% max health)",
                        $"{FormatReloadCost(baseline)}   →   {FormatReloadCost(one)}   →   {FormatReloadCost(two)}");
                if (m_SelectedCard.WorkshopEffects.Any(effect => effect.Kind == WorkshopEffectKind.MaximumHealth))
                    DrawPreviewStat("Max health bonus (%)", basePlayer.HealthBonus * 100f, onePlayer.HealthBonus * 100f, twoPlayer.HealthBonus * 100f);
                if (m_SelectedCard.WorkshopEffects.Any(effect => effect.Kind == WorkshopEffectKind.ReflectCharges))
                    DrawPreviewStat("Maximum reflect charges", 1 + basePlayer.ExtraReflectCharges, 1 + onePlayer.ExtraReflectCharges, 1 + twoPlayer.ExtraReflectCharges);
                if (m_SelectedCard.WorkshopEffects.Any(effect => effect.Kind == WorkshopEffectKind.SurviveLethalHit))
                {
                    DrawPreviewStat("Lethal hits survived per round", basePlayer.LethalHitUses, onePlayer.LethalHitUses, twoPlayer.LethalHitUses);
                    DrawPreviewStat("Protection duration (s)", basePlayer.LethalHitProtectionSeconds, onePlayer.LethalHitProtectionSeconds, twoPlayer.LethalHitProtectionSeconds);
                }
                if (m_SelectedCard.WorkshopEffects.Any(effect => effect.Kind == WorkshopEffectKind.ShieldMovementSpeed))
                    DrawPreviewStat("Shield movement bonus (%)", basePlayer.ShieldSpeedBonus * 100f, onePlayer.ShieldSpeedBonus * 100f, twoPlayer.ShieldSpeedBonus * 100f);
                if (m_SelectedCard.WorkshopEffects.Any(effect => effect.Kind == WorkshopEffectKind.HealOnReflect))
                    DrawPreviewStat("Reflected damage healed (%)", basePlayer.ReflectHealing * 100f, onePlayer.ReflectHealing * 100f, twoPlayer.ReflectHealing * 100f);
                if (m_SelectedCard.WorkshopEffects.Any(effect => effect.Kind == WorkshopEffectKind.SwapOnReflect))
                    DrawPreviewStat("Attacker teleport freeze (s)", basePlayer.AttackerFreeze, onePlayer.AttackerFreeze, twoPlayer.AttackerFreeze);
                if (m_SelectedCard.WorkshopEffects.Any(effect => effect.Kind == WorkshopEffectKind.ShieldDecoys))
                    DrawPreviewStat("Decoys per activation", basePlayer.ShieldDecoys, onePlayer.ShieldDecoys, twoPlayer.ShieldDecoys);
                if (m_SelectedCard.WorkshopEffects.Any(effect => effect.Kind == WorkshopEffectKind.ProjectileAbsorption))
                {
                    DrawPreviewStat("Absorption radius (m)", basePlayer.AbsorptionRadius, onePlayer.AbsorptionRadius, twoPlayer.AbsorptionRadius);
                    DrawPreviewStat("Shield extension (s)", basePlayer.AbsorptionDurationBonus, onePlayer.AbsorptionDurationBonus, twoPlayer.AbsorptionDurationBonus);
                }
                if (m_SelectedCard.WorkshopEffects.Any(effect => effect.Kind == WorkshopEffectKind.SlowOnReflect))
                    DrawPreviewStat("Reflect slow (%)", basePlayer.ReflectSlow * 100f, onePlayer.ReflectSlow * 100f, twoPlayer.ReflectSlow * 100f);
            }
        }

        private static string FormatReloadCost(RuntimeWeaponProfile profile) => profile.HealthCostReloadFraction < 0f
            ? "—" : $"{profile.HealthCostReloadFraction * 100f:0.###}%";

        private static void DrawPreviewStat(string label, float baseline, float one, float two)
        {
            EditorGUILayout.LabelField(label, $"{baseline:0.###}   →   {one:0.###}   →   {two:0.###}");
        }

        private void DrawRelevantTuning(CardModifierKind kind)
        {
            switch (kind)
            {
                case CardModifierKind.SlowTarget:
                    DrawProperty("m_EffectDurationSeconds", "Slow Duration");
                    DrawProperty("m_ReloadTimeMultiplierPerStack",
                        "Target Reload Multiplier");
                    break;
                case CardModifierKind.ExplosionRadius:
                    DrawProperty("m_AoeRadiusAdjustmentPerStack",
                        "Explosion Radius / Stack");
                    break;
                case CardModifierKind.ScatterWeapon:
                    DrawProperty("m_ScatterHalfAngleDegrees",
                        "Scatter Half Angle");
                    DrawProperty("m_MagazineDeltaPerStack",
                        "Magazine Delta / Stack");
                    break;
                case CardModifierKind.HomingProjectiles:
                    DrawProperty("m_ProjectileSpeedMultiplierPerStack",
                        "Projectile Speed Multiplier");
                    break;
                case CardModifierKind.ReloadSpeed:
                    DrawProperty("m_MinimumReloadMultiplier",
                        "Minimum Reload Multiplier");
                    break;
                case CardModifierKind.MagazineCapacity:
                    DrawProperty("m_ReloadTimeMultiplierPerStack",
                        "Reload Time Multiplier");
                    break;
                case CardModifierKind.Bleed:
                    DrawProperty("m_EffectDurationSeconds", "Bleed Duration");
                    break;
                case CardModifierKind.LifeSiphon:
                case CardModifierKind.ArmourPiercing:
                    DrawProperty("m_BaseDamageMultiplier",
                        "Base Damage Multiplier");
                    break;
                case CardModifierKind.BulletSize:
                    DrawProperty("m_DamagePercentPerStack",
                        "Damage Percent / Stack");
                    DrawProperty("m_ProjectileScalePerStack",
                        "Projectile Scale / Stack");
                    break;
                case CardModifierKind.BulletSpeed:
                    DrawProperty("m_ProjectileSpeedMultiplierPerStack",
                        "Projectile Speed Multiplier");
                    DrawProperty("m_ProjectileScaleMultiplierPerStack",
                        "Projectile Scale Multiplier");
                    DrawProperty("m_ExplosionRadiusMultiplierPerStack",
                        "Explosion Radius Multiplier");
                    break;
                case CardModifierKind.Bounce:
                    DrawProperty("m_BounceVelocityRetention",
                        "Bounce Velocity Retention");
                    break;
                case CardModifierKind.RapidFire:
                    DrawProperty("m_BaseDamageMultiplier",
                        "Base Damage Multiplier");
                    DrawProperty("m_FireIntervalMultiplierPerStack",
                        "Fire Interval Multiplier");
                    DrawProperty("m_MagazineDeltaPerStack",
                        "Magazine Delta / Stack");
                    break;
                case CardModifierKind.ScorchedEarth:
                    DrawProperty("m_ScorchedEarthTickInterval", "Damage Tick Interval (seconds)");
                    DrawProperty("m_EffectRadiusMetres", "Starting Radius (m)");
                    DrawProperty("m_AreaDamagePerStack", "Damage per Tick / Stack");
                    DrawProperty("m_EffectDurationSeconds", "Duration (seconds)");
                    break;
                case CardModifierKind.OrbitalBarrage:
                    DrawProperty("m_PortalSize", "Portal Size");
                    DrawProperty("m_PortalProjectileAoeRadius", "Portal Projectile AOE Radius");
                    DrawProperty("m_PortalOpeningTime", "Portal Opening Time");
                    DrawProperty("m_PortalOpenSkyHeight", "Open-Sky Portal Height");
                    break;
                case CardModifierKind.GrenadeLauncher:
                    DrawProperty("m_ProjectileSpeedMultiplierPerStack",
                        "Projectile Speed Multiplier");
                    DrawProperty("m_EffectRadiusMetres", "Blast Radius");
                    DrawProperty("m_ProjectileGravityPerStack",
                        "Downward Acceleration");
                    break;
                case CardModifierKind.ConservationOfMass:
                    DrawProperty("m_EffectRadiusMetres", "Shockwave Radius");
                    DrawProperty("m_AreaDamagePerStack",
                        "Area Damage / Stack");
                    DrawProperty("m_EffectDurationSeconds", "Cooldown");
                    break;
                case CardModifierKind.HeavyFooted:
                    DrawProperty("m_EffectRadiusMetres", "Outer Radius");
                    DrawProperty("m_SecondaryEffectRadiusMetres",
                        "Inner Radius");
                    break;
                case CardModifierKind.TinyTerror:
                    DrawProperty("m_IncomingDamageMultiplierPerStack",
                        "Incoming Damage Multiplier");
                    break;
                case CardModifierKind.SlowShield:
                    DrawProperty("m_EffectDurationSeconds", "Slow Duration");
                    break;
                case CardModifierKind.SwapOnReflect:
                    DrawProperty("m_TeleportFreezeSeconds",
                        "Teleport Freeze");
                    break;
                case CardModifierKind.BigHealthCapacity:
                case CardModifierKind.SmallHealthCapacity:
                    DrawProperty("m_DamageReductionPercent",
                        "Damage Reduction");
                    break;
                case CardModifierKind.ActiveCamoUtility:
                    DrawUtilityCommon();
                    DrawProperty("m_EffectDurationSeconds", "Camo Duration");
                    DrawProperty("m_UtilityMirageTint", "Mirage Tint");
                    DrawProperty("m_UtilityMirageDistortion", "Distortion");
                    DrawProperty("m_UtilityMirageOpacity", "Opacity");
                    DrawProperty("m_UtilityMirageWobble", "Wobble");
                    break;
                case CardModifierKind.ForwardChargeUtility:
                    DrawUtilityCommon();
                    DrawProperty("m_EffectDurationSeconds", "Charge Duration");
                    DrawProperty("m_UtilityForwardSpeed", "Forward Speed");
                    DrawProperty("m_UtilityPushForce", "Push Force");
                    DrawProperty("m_UtilityUpForce", "Up Force");
                    DrawProperty("m_UtilityFrontDot", "Front Hit Dot");
                    break;
                case CardModifierKind.MegaJumpUtility:
                    DrawUtilityCommon();
                    break;
                case CardModifierKind.SmallDashUtility:
                    DrawUtilityCommon();
                    DrawProperty("m_EffectDurationSeconds", "Dash Duration");
                    break;
            }
        }

        private void DrawUtilityCommon()
        {
            DrawProperty("m_UtilityCooldownSeconds",
                "Cooldown Override (0 = default)");
        }

        private void DrawAllAdvancedTuning()
        {
            string[] names =
            {
                "m_EffectDurationSeconds", "m_EffectRadiusMetres",
                "m_SecondaryEffectRadiusMetres", "m_DamagePercentPerStack",
                "m_AreaDamagePerStack", "m_BaseDamageMultiplier",
                "m_FireIntervalMultiplierPerStack",
                "m_MovementSpeedMultiplierPerStack",
                "m_IncomingDamageMultiplierPerStack",
                "m_ReloadTimeMultiplierPerStack",
                "m_MinimumReloadMultiplier", "m_MagazineDeltaPerStack",
                "m_ProjectileScalePerStack",
                "m_ProjectileSpeedMultiplierPerStack",
                "m_ProjectileGravityPerStack",
                "m_ProjectileScaleMultiplierPerStack",
                "m_AoeRadiusAdjustmentPerStack",
                "m_ExplosionRadiusMultiplierPerStack",
                "m_ScatterHalfAngleDegrees", "m_BounceVelocityRetention",
                "m_DamageReductionPercent", "m_TeleportFreezeSeconds",
                "m_UtilityCooldownSeconds", "m_UtilityForwardSpeed",
                "m_UtilityPushForce", "m_UtilityUpForce",
                "m_UtilityFrontDot", "m_UtilityMirageTint",
                "m_UtilityMirageDistortion", "m_UtilityMirageOpacity",
                "m_UtilityMirageWobble"
            };
            foreach (string name in names)
            {
                DrawProperty(name, null);
            }
        }

        private void DrawSection(string title, params string[] propertyNames)
        {
            EditorGUILayout.Space(4f);
            GUILayout.Label(title, EditorStyles.boldLabel);
            foreach (string propertyName in propertyNames)
            {
                DrawProperty(propertyName, null);
            }
        }

        private void DrawProperty(string propertyName, string label)
        {
            SerializedProperty property = m_SelectedSerializedObject
                .FindProperty(propertyName);
            if (property == null)
            {
                EditorGUILayout.HelpBox(
                    $"Missing serialized field '{propertyName}'.",
                    MessageType.Error);
                return;
            }

            if (string.IsNullOrEmpty(label))
            {
                EditorGUILayout.PropertyField(property, true);
            }
            else
            {
                EditorGUILayout.PropertyField(property, new GUIContent(label),
                    true);
            }
        }

        private void DrawValidationSummary()
        {
            int errors = m_Issues.Count(issue =>
                issue.Severity == CardWorkshopIssueSeverity.Error);
            int warnings = m_Issues.Count(issue =>
                issue.Severity == CardWorkshopIssueSeverity.Warning);
            MessageType type = errors > 0
                ? MessageType.Error
                : warnings > 0
                    ? MessageType.Warning
                    : MessageType.Info;
            EditorGUILayout.HelpBox(
                errors > 0 || warnings > 0
                    ? $"Validation: {errors} error(s), {warnings} warning(s)."
                    : "Validation passed.", type);

            m_IssueScroll = EditorGUILayout.BeginScrollView(m_IssueScroll,
                GUILayout.MaxHeight(118f));
            foreach (CardWorkshopIssue issue in m_Issues.Take(6))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label(GetIssueGlyph(issue.Severity),
                        GUILayout.Width(18f));
                    GUILayout.Label(issue.Message, EditorStyles.wordWrappedMiniLabel);
                    if (issue.Card != null && GUILayout.Button("Open",
                            GUILayout.Width(42f)))
                    {
                        SelectCard(issue.Card);
                    }
                }
            }
            EditorGUILayout.EndScrollView();
        }

        private void DrawSelectedCardIssues()
        {
            CardWorkshopIssue[] selectedIssues = m_Issues
                .Where(issue => issue.Card == m_SelectedCard).ToArray();
            foreach (CardWorkshopIssue issue in selectedIssues)
            {
                EditorGUILayout.HelpBox(issue.Message,
                    ToMessageType(issue.Severity));
            }
        }

        private void FindCatalog()
        {
            string guid = AssetDatabase.FindAssets("t:CardModifierCatalog")
                .FirstOrDefault();
            if (!string.IsNullOrEmpty(guid))
            {
                m_Catalog = AssetDatabase.LoadAssetAtPath<
                    CardModifierCatalog>(AssetDatabase.GUIDToAssetPath(guid));
            }
        }

        private void ReloadCards()
        {
            m_AllCards.Clear();
            foreach (string guid in AssetDatabase.FindAssets(
                         "t:CardModifierDefinition", new[] { "Assets" }))
            {
                CardModifierDefinition card = AssetDatabase.LoadAssetAtPath<
                    CardModifierDefinition>(AssetDatabase.GUIDToAssetPath(guid));
                if (card != null)
                {
                    m_AllCards.Add(card);
                }
            }

            m_AllCards.Sort(CompareCards);
            ApplyFilters();
            RefreshValidation();

            if (m_SelectedCard == null && m_FilteredCards.Count > 0)
            {
                SelectCard(m_FilteredCards[0]);
            }
        }

        private void ApplyFilters()
        {
            m_FilteredCards.Clear();
            foreach (CardModifierDefinition card in m_AllCards)
            {
                if (!MatchesSearch(card) ||
                    m_CategoryFilter > 0 &&
                    card.Category != (CardCategory)(m_CategoryFilter - 1) ||
                    m_RarityFilter > 0 &&
                    card.Rarity != (CardRarity)m_RarityFilter ||
                    m_UtilityOnly && !CardWorkshopValidator.IsUtility(card.Kind))
                {
                    continue;
                }

                m_FilteredCards.Add(card);
            }
        }

        private bool MatchesSearch(CardModifierDefinition card)
        {
            if (string.IsNullOrWhiteSpace(m_Search)) return true;
            return card.DisplayName.IndexOf(m_Search,
                       StringComparison.OrdinalIgnoreCase) >= 0 ||
                   (card.Description ?? string.Empty).IndexOf(m_Search,
                       StringComparison.OrdinalIgnoreCase) >= 0 ||
                   card.Kind.ToString().IndexOf(m_Search,
                       StringComparison.OrdinalIgnoreCase) >= 0 ||
                   card.CardId.ToString().Contains(m_Search);
        }

        private void SelectCard(CardModifierDefinition card)
        {
            m_SelectedCard = card;
            m_SelectedSerializedObject = card != null
                ? new SerializedObject(card)
                : null;
            m_DetailScroll = Vector2.zero;
            Repaint();
        }

        private void CreateCardTemplate()
        {
            if (m_Catalog == null)
            {
                FindCatalog();
                if (m_Catalog == null)
                {
                    EditorUtility.DisplayDialog("Card Catalog Missing",
                        "Assign a card catalog before creating a Workshop card.", "OK");
                    return;
                }
            }

            if (!AssetDatabase.IsValidFolder(DefaultCardFolder))
            {
                Debug.LogError($"Card folder '{DefaultCardFolder}' does not " +
                               "exist.");
                return;
            }

            var card = CreateInstance<CardModifierDefinition>();
            var serializedCard = new SerializedObject(card);
            serializedCard.FindProperty("m_CardId").intValue = NextCardId();
            serializedCard.FindProperty("m_IsWorkshopCard").boolValue = true;
            serializedCard.FindProperty("m_AllowedTargets").intValue = (int)ModifierTarget.LeftHand;
            serializedCard.FindProperty("m_DisplayName").stringValue =
                "New Card";
            serializedCard.ApplyModifiedPropertiesWithoutUndo();

            string path = AssetDatabase.GenerateUniqueAssetPath(
                $"{DefaultCardFolder}/New Card.asset");
            AssetDatabase.CreateAsset(card, path);
            AddCardsToCatalog(new[] { card });
            ReloadCards();
            SelectCard(card);
            Selection.activeObject = card;
        }

        private int NextCardId()
        {
            return m_AllCards.Concat(m_Catalog.Cards)
                .Where(card => card != null)
                .Select(card => card.CardId)
                .DefaultIfEmpty(0).Max() + 1;
        }

        private void AddSafeMissingCards()
        {
            if (m_Catalog == null) return;

            var usedIds = new HashSet<int>(m_Catalog.Cards
                .Where(card => card != null).Select(card => card.CardId));
            var usedKinds = new HashSet<CardModifierKind>(m_Catalog.Cards
                .Where(card => card != null).Select(card => card.Kind));
            var existing = new HashSet<CardModifierDefinition>(m_Catalog.Cards);
            List<CardModifierDefinition> safe = m_AllCards.Where(card =>
                !existing.Contains(card) && !usedIds.Contains(card.CardId) &&
                (card.IsWorkshopCard ? card.HasEnabledWorkshopEffect : !usedKinds.Contains(card.Kind))).ToList();
            if (safe.Count == 0) return;
            AddCardsToCatalog(safe);
        }

        private void AddCardsToCatalog(IEnumerable<CardModifierDefinition> cards)
        {
            Undo.RecordObject(m_Catalog, "Add Cards To Draft Catalog");
            var serializedCatalog = new SerializedObject(m_Catalog);
            SerializedProperty cardsProperty = serializedCatalog.FindProperty(
                "m_Cards");
            foreach (CardModifierDefinition card in cards)
            {
                int index = cardsProperty.arraySize;
                cardsProperty.InsertArrayElementAtIndex(index);
                cardsProperty.GetArrayElementAtIndex(index)
                    .objectReferenceValue = card;
            }
            serializedCatalog.ApplyModifiedProperties();
            EditorUtility.SetDirty(m_Catalog);
            AssetDatabase.SaveAssets();
            RefreshValidation();
        }

        private void RemoveFromCatalog(CardModifierDefinition card)
        {
            if (m_Catalog == null || card == null) return;
            Undo.RecordObject(m_Catalog, "Remove Card From Draft Catalog");
            var serializedCatalog = new SerializedObject(m_Catalog);
            SerializedProperty cardsProperty = serializedCatalog.FindProperty(
                "m_Cards");
            for (int i = cardsProperty.arraySize - 1; i >= 0; i--)
            {
                if (cardsProperty.GetArrayElementAtIndex(i)
                        .objectReferenceValue == card)
                {
                    cardsProperty.DeleteArrayElementAtIndex(i);
                }
            }
            serializedCatalog.ApplyModifiedProperties();
            EditorUtility.SetDirty(m_Catalog);
            AssetDatabase.SaveAssets();
            RefreshValidation();
        }

        private bool IsInCatalog(CardModifierDefinition card)
        {
            return m_Catalog != null && m_Catalog.Cards.Contains(card);
        }

        private void RefreshValidation()
        {
            m_Issues = CardWorkshopValidator.Validate(m_Catalog, m_AllCards);
        }

        private void EnsureStyles()
        {
            m_TitleStyle ??= new GUIStyle(EditorStyles.boldLabel)
            {
                fontSize = 14
            };
            m_CardNameStyle ??= new GUIStyle(EditorStyles.boldLabel)
            {
                clipping = TextClipping.Clip
            };
            m_MutedStyle ??= new GUIStyle(EditorStyles.miniLabel)
            {
                normal = { textColor = EditorGUIUtility.isProSkin
                    ? new Color(0.62f, 0.65f, 0.7f)
                    : new Color(0.35f, 0.38f, 0.42f) }
            };
            m_RarityStyle ??= new GUIStyle(EditorStyles.miniBoldLabel)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 9
            };
        }

        private void DrawRarityBadge(CardRarity rarity)
        {
            Color previousContentColor = GUI.contentColor;
            try
            {
                GUI.contentColor = GetRarityColor(rarity);
                GUILayout.Label($"● {rarity.ToString().ToUpperInvariant()}",
                    m_RarityStyle, GUILayout.Width(62f),
                    GUILayout.Height(30f));
            }
            finally
            {
                GUI.contentColor = previousContentColor;
            }
        }

        private static Color GetRarityColor(CardRarity rarity)
        {
            return HeldCardStatText.GetRarityAccent(rarity);
        }

        private static string GetValueLabel(CardModifierKind kind)
        {
            return kind switch
            {
                CardModifierKind.ForwardChargeUtility => "Impact Damage",
                CardModifierKind.MegaJumpUtility => "Jump Height Multiplier",
                CardModifierKind.SmallDashUtility => "Speed Multiplier",
                CardModifierKind.DamagePercent => "Damage Percent / Stack",
                CardModifierKind.MagazineCapacity => "Rounds / Stack",
                CardModifierKind.ScatterWeapon => "Projectile Count / Stack",
                CardModifierKind.GravityWell => "Pull Strength / Stack",
                _ => "Primary Value / Stack"
            };
        }

        private static int CompareCards(CardModifierDefinition left,
            CardModifierDefinition right)
        {
            int category = left.Category.CompareTo(right.Category);
            return category != 0
                ? category
                : string.Compare(left.DisplayName, right.DisplayName,
                    StringComparison.OrdinalIgnoreCase);
        }

        private static string[] BuildEnumOptions<T>() where T : Enum
        {
            return new[] { "All" }.Concat(Enum.GetNames(typeof(T))).ToArray();
        }

        private static string GetIssueGlyph(CardWorkshopIssueSeverity severity)
        {
            return severity switch
            {
                CardWorkshopIssueSeverity.Error => "●",
                CardWorkshopIssueSeverity.Warning => "▲",
                _ => "✓"
            };
        }

        private static MessageType ToMessageType(
            CardWorkshopIssueSeverity severity)
        {
            return severity switch
            {
                CardWorkshopIssueSeverity.Error => MessageType.Error,
                CardWorkshopIssueSeverity.Warning => MessageType.Warning,
                _ => MessageType.Info
            };
        }

        private static void DrawVerticalSeparator()
        {
            Rect rect = EditorGUILayout.GetControlRect(false, 1f,
                GUILayout.Width(1f), GUILayout.ExpandHeight(true));
            EditorGUI.DrawRect(rect, new Color(0f, 0f, 0f, 0.25f));
        }
    }
}
