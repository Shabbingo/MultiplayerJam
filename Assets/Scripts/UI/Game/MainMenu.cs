using System;
using System.Collections.Generic;
using System.Globalization;
using Unity.Properties;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.UIElements;

namespace Unity.MP_FPS.Client
{
    [RequireComponent(typeof(UIDocument))]
    public class MainMenu : MonoBehaviour
    {
        static readonly string[] MenuPages = { "Browse", "JoinCode", "Host", "Direct" };
        static readonly string[] SettingsPages = { "Controls", "Audio", "Video", "Accessibility" };
        static readonly List<string> DisplayModes = new() { "Borderless fullscreen", "Windowed" };

        VisualElement m_Root;
        string m_ContinuationToken;
        int m_BrowseRequest;
        bool m_Refreshing;
        Button m_SettingsReturnFocus;
        InputSystem_Actions m_BindingDraft;
        InputActionRebindingExtensions.RebindingOperation m_Rebind;
        int m_RebindCancelledFrame = -1;

        T Element<T>(string name) where T : VisualElement => m_Root.Q<T>(name);
        void Action(string name, Action callback) => Element<Button>(name).clicked += callback;

        void OnEnable()
        {
            var root = GetComponent<UIDocument>().rootVisualElement;
            if (m_Root != root)
            {
                m_Root = root;
                SetUpMenu();
            }
            SelectPage(MenuPages, "Browse");
            RefreshMatches();
        }

        void OnDisable()
        {
            ++m_BrowseRequest;
            m_Refreshing = false;
            if (m_Root != null)
                ShowSettings(false);
        }

        void SetUpMenu()
        {
            Bind(m_Root, "style.display", GameSettings.Instance, GameSettings.MainMenuStylePropertyName);
            Bind(Element<VisualElement>("HidingBackground"), "style.display", GameSettings.Instance,
                GameSettings.MainMenuSceneLoadedPropertyName);
            var disconnect = Element<Label>("Disconnect");
            Bind(disconnect, "text", ConnectionSettings.Instance, nameof(ConnectionSettings.DisconnectMessage));
            Bind(disconnect, "style.display", ConnectionSettings.Instance, ConnectionSettings.DisconnectMessageStylePropertyName);

            var player = Element<TextField>("PlayerName");
            player.SetValueWithoutNotify(GameSettings.Instance.PlayerName);
            player.RegisterValueChangedCallback(evt => GameSettings.Instance.PlayerName = evt.newValue);
            Element<TextField>("SessionName").value = GameSettings.Instance.SessionName;
            var visibility = Element<DropdownField>("Visibility");
            visibility.choices = new List<string> { "Public", "Private (code only)" };
            visibility.index = 0;

            Action("Browse", () => { SelectPage(MenuPages, "Browse"); RefreshMatches(); });
            Action("JoinCode", () => SelectPage(MenuPages, "JoinCode"));
            Action("Host", OpenHostSetup);
            Action("HostBack", () => SelectPage(MenuPages, "Browse"));
            Action("BrowseHost", OpenHostSetup);
            Action("Direct", () => SelectPage(MenuPages, "Direct"));
            Action("Refresh", () => RefreshMatches());
            Action("More", () => RefreshMatches(true));
            Action("JoinSubmit", JoinByCode);
            Action("HostSubmit", CreateLobby);
            Action("DirectHost", () =>
            {
                SaveHostRules();
                EnterSession(CreationType.Host);
            });
            Action("DirectJoin", () => EnterSession(CreationType.ConnectAndJoin));
            Action("Quit", () => GameManager.Instance.QuitAsync());
            Action("Settings", () => ShowSettings(true));
            Action("CloseSettings", () => ShowSettings(false));
            Action("Cancel", () => ShowSettings(false));
            Action("Apply", ApplySettings);
            Action("ResetControls", () =>
            {
                Element<Slider>("Sensitivity").value = 1.5f;
                Element<Toggle>("InvertY").value = false;
                Element<Toggle>("Resize").value = true;
                foreach (var (action, index, _) in InputSystemManager.MenuBindings(m_BindingDraft))
                    action.RemoveBindingOverride(index);
                RefreshKeybinds();
            });
            foreach (string tab in SettingsPages)
                Action(tab, () => SelectPage(SettingsPages, tab));
            Element<VisualElement>("SettingsOverlay").RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode != KeyCode.Escape) return;
                if (m_Rebind != null)
                    m_Rebind.Cancel();
                else if (m_RebindCancelledFrame != Time.frameCount)
                    ShowSettings(false);
                evt.StopPropagation();
            });
        }

        static void Bind(VisualElement target, string property, object source, string path)
        {
            target.SetBinding(property, new DataBinding
            {
                dataSource = source,
                dataSourcePath = new PropertyPath(path),
                bindingMode = BindingMode.ToTarget
            });
        }

        void SelectPage(string[] pages, string active)
        {
            foreach (string page in pages)
            {
                Element<VisualElement>(page + "Page").EnableInClassList("lf-hidden", page != active);
                Element<Button>(page).EnableInClassList("lf-selected", page == active);
            }
            if (pages == SettingsPages)
            {
                m_Rebind?.Cancel();
                Element<Button>("ResetControls").EnableInClassList("lf-hidden", active != "Controls");
            }
        }

        async void RefreshMatches(bool append = false)
        {
            if (m_Refreshing) return;
            m_Refreshing = true;
            int request = ++m_BrowseRequest;
            var refresh = Element<Button>("Refresh");
            var more = Element<Button>("More");
            var results = Element<ScrollView>("Matches");
            var status = Element<Label>("BrowseStatus");
            refresh.SetEnabled(false);
            more.AddToClassList("lf-hidden");
            if (!append)
            {
                results.Clear();
                m_ContinuationToken = null;
            }
            status.text = "Finding matches…";
            try
            {
                var page = await GameConnection.BrowseSessionsAsync(m_ContinuationToken);
                if (request != m_BrowseRequest) return;
                foreach (var session in page.Sessions)
                {
                    var row = new VisualElement();
                    row.AddToClassList("lf-match-row");
                    AddCell(row, session.Name, "lf-match-name");
                    AddCell(row, $"{session.MaxPlayers - session.AvailableSlots} / {session.MaxPlayers}", "lf-player-count");
                    string arena = session.Properties != null &&
                        session.Properties.TryGetValue(GameConnection.ArenaProperty, out var map)
                        ? map.Value : "Unknown";
                    AddCell(row, arena, "lf-arena");
                    string label = session.AvailableSlots <= 0 ? "Full" :
                        session.IsLocked ? "Locked" : session.HasPassword ? "Protected" : "Join";
                    var join = new Button(() => EnterSession(CreationType.JoinRelay, session.Id)) { text = label };
                    join.AddToClassList("lf-join");
                    join.AddToClassList("lf-primary");
                    join.SetEnabled(label == "Join");
                    row.Add(join);
                    results.Add(row);
                }
                m_ContinuationToken = page.ContinuationToken;
                status.text = results.contentContainer.childCount == 0 ? "No public matches found." : "";
            }
            catch (Exception ex)
            {
                if (request != m_BrowseRequest) return;
                Debug.LogWarning($"Match browser: {ex.Message}");
                status.text = "Could not refresh matches. Try again or join by code.";
            }
            finally
            {
                if (request == m_BrowseRequest)
                {
                    m_Refreshing = false;
                    refresh.SetEnabled(true);
                    more.EnableInClassList("lf-hidden", string.IsNullOrEmpty(m_ContinuationToken));
                }
            }
        }

        static void AddCell(VisualElement row, string value, string style)
        {
            var cell = new Label(value) { tooltip = value, enableRichText = false };
            cell.AddToClassList(style);
            row.Add(cell);
        }

        void OpenHostSetup()
        {
            var arena = Element<DropdownField>("Arena");
            var manager = GameManager.Instance;
            arena.choices = new List<string>(manager.AvailableMapScenes);
            if (arena.choices.Count == 0)
                arena.choices.Add(GameManager.GameSceneName);
            arena.value = manager.GetValidatedMapScene(GameSettings.Instance.SelectedMapScene);
            SelectPage(MenuPages, "Host");
        }

        void SaveHostRules()
        {
            var settings = GameSettings.Instance;
            var arena = Element<DropdownField>("Arena");
            if (!string.IsNullOrEmpty(arena.value))
                settings.SelectedMapScene = arena.value;
        }

        void CreateLobby()
        {
            string name = Element<TextField>("SessionName").value.Trim();
            Element<Label>("HostStatus").text = "";
            if (string.IsNullOrWhiteSpace(name))
            {
                Element<Label>("HostStatus").text = "Enter a session name.";
                return;
            }
            GameSettings.Instance.SessionName = name;
            SaveHostRules();
            EnterSession(CreationType.CreateRelay, privateSession: Element<DropdownField>("Visibility").index == 1);
        }

        void JoinByCode()
        {
            ConnectionSettings.Instance.SessionCode = Element<TextField>("Code").value.Trim().ToUpperInvariant();
            bool valid = ConnectionSettings.Instance.IsSessionCodeFormatValid;
            Element<Label>("CodeStatus").text = valid ? "" : "Enter a valid session code.";
            if (valid) EnterSession(CreationType.JoinRelay);
        }

        void EnterSession(CreationType mode, string id = null, bool privateSession = false)
        {
            if (GameSettings.Instance.GameState != GlobalGameState.MainMenu) return;
            ConnectionSettings.Instance.ClearDisconnectMessage();
            if (mode == CreationType.CreateRelay || mode == CreationType.JoinRelay)
                SelectPage(MenuPages, "Browse");
            GameManager.Instance.StartGameAsync(mode, id, privateSession);
        }

        void ShowSettings(bool show)
        {
            Element<VisualElement>("SettingsOverlay").EnableInClassList("lf-hidden", !show);
            Element<VisualElement>("MenuShell").SetEnabled(!show);
            if (!show)
            {
                m_Rebind?.Cancel();
                m_BindingDraft?.Dispose();
                m_BindingDraft = null;
                m_SettingsReturnFocus?.Focus();
                m_SettingsReturnFocus = null;
                return;
            }
            m_SettingsReturnFocus = Element<Button>("Settings");
            var settings = GameSettings.Instance;
            Element<Slider>("Sensitivity").value = settings.MouseSensitivity;
            Element<Toggle>("InvertY").value = settings.InvertLookY;
            Element<Toggle>("Resize").value = settings.ToggleSelfResize;
            Element<Slider>("Fov").value = settings.CameraFov;
            Element<Slider>("Master").value = SoundMixer.soundMasterVol.FloatValue;
            Element<Slider>("Music").value = SoundMixer.soundMusicVol.FloatValue;
            Element<Slider>("Effects").value = SoundMixer.soundSFXVol.FloatValue;

            m_BindingDraft = new InputSystem_Actions();
            InputSystemManager.ConfigureGameplayBindings(m_BindingDraft);
            RefreshKeybinds();

            var display = Element<DropdownField>("DisplayMode");
            display.choices = DisplayModes;
            display.index = Screen.fullScreen ? 0 : 1;
            var quality = Element<DropdownField>("Quality");
            quality.choices = new List<string>(QualitySettings.names);
            quality.index = QualitySettings.GetQualityLevel();
            Element<SliderInt>("FrameLimit").value = Mathf.Max(0, Application.targetFrameRate);
            SelectPage(SettingsPages, "Controls");
            Element<Button>("Controls").Focus();
        }

        void ApplySettings()
        {
            if (m_Rebind != null) return;
            var settings = GameSettings.Instance;
            InputSystemManager.SaveMenuBindings(m_BindingDraft);
            settings.MouseSensitivity = Element<Slider>("Sensitivity").value;
            settings.InvertLookY = Element<Toggle>("InvertY").value;
            settings.ToggleSelfResize = Element<Toggle>("Resize").value;
            settings.CameraFov = Element<Slider>("Fov").value;
            SoundMixer.soundMasterVol.Value = Element<Slider>("Master").value.ToString(CultureInfo.InvariantCulture);
            SoundMixer.soundMusicVol.Value = Element<Slider>("Music").value.ToString(CultureInfo.InvariantCulture);
            SoundMixer.soundSFXVol.Value = Element<Slider>("Effects").value.ToString(CultureInfo.InvariantCulture);
            var quality = Element<DropdownField>("Quality").index;
            var display = Element<DropdownField>("DisplayMode").index;
            QualitySettings.SetQualityLevel(quality);
            Screen.fullScreenMode = display == 0 ? FullScreenMode.FullScreenWindow : FullScreenMode.Windowed;
            int cap = Element<SliderInt>("FrameLimit").value;
            if (cap > 0) QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = cap > 0 ? cap : -1;
            PlayerPrefs.SetInt("LobbyQuality", quality);
            PlayerPrefs.SetInt("LobbyDisplay", display);
            PlayerPrefs.SetInt("LobbyFrameLimit", cap);
            PlayerPrefs.Save();
            ShowSettings(false);
        }

        void RefreshKeybinds()
        {
            var bindings = Element<VisualElement>("Keybinds");
            bindings.Clear();
            foreach (var (action, index, label) in InputSystemManager.MenuBindings(m_BindingDraft))
            {
                var row = new VisualElement();
                row.AddToClassList("lf-match-row");
                var name = new Label(label);
                name.AddToClassList("lf-spacer");
                var button = new Button { text = action.GetBindingDisplayString(index) };
                button.tooltip = $"Rebind {label}";
                button.clicked += () => StartRebind(action, index, button);
                row.Add(name);
                row.Add(button);
                bindings.Add(row);
            }
        }

        void StartRebind(InputAction action, int index, Button button)
        {
            if (m_Rebind != null) return;
            button.text = "Press a key or button · Esc cancels";
            Element<Button>("Apply").SetEnabled(false);
            Element<Button>("ResetControls").SetEnabled(false);
            m_Rebind = action.PerformInteractiveRebinding(index)
                .WithExpectedControlType<ButtonControl>()
                .WithControlsHavingToMatchPath("<Keyboard>/*")
                .WithControlsHavingToMatchPath("<Mouse>/*")
                .OnMatchWaitForAnother(0)
                .WithCancelingThrough("<Keyboard>/escape")
                .OnCancel(_ =>
                {
                    m_RebindCancelledFrame = Time.frameCount;
                    FinishRebind(action, index, button);
                })
                .OnComplete(_ => FinishRebind(action, index, button));
            m_Rebind.Start();
        }

        void FinishRebind(InputAction action, int index, Button button)
        {
            m_Rebind.Dispose();
            m_Rebind = null;
            button.text = action.GetBindingDisplayString(index);
            Element<Button>("Apply").SetEnabled(true);
            Element<Button>("ResetControls").SetEnabled(true);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void RestoreVideoSettings()
        {
            if (Application.isBatchMode) return;
            if (PlayerPrefs.HasKey("LobbyQuality"))
                QualitySettings.SetQualityLevel(Mathf.Clamp(PlayerPrefs.GetInt("LobbyQuality"), 0, QualitySettings.names.Length - 1));
            if (PlayerPrefs.HasKey("LobbyDisplay"))
                Screen.fullScreenMode = PlayerPrefs.GetInt("LobbyDisplay") == 0
                    ? FullScreenMode.FullScreenWindow : FullScreenMode.Windowed;
            if (!PlayerPrefs.HasKey("LobbyFrameLimit")) return;
            int cap = PlayerPrefs.GetInt("LobbyFrameLimit");
            if (cap > 0) QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = cap > 0 ? cap : -1;
        }
    }
}
