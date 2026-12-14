using System;
using System.Globalization;
using System.Text;
using Unity.Collections;
using Gameplay.Leaderboard;
using Unity.MP_FPS.UI;
using System.Runtime.CompilerServices;
using Unity.Properties;
using UnityEngine;
using UnityEngine.UIElements;

namespace Unity.MP_FPS
{
    public enum GlobalGameState
    {
        MainMenu,
        InGame,
        Loading,
    }

    public enum MainMenuState
    {
        MainMenuScreen,
        StartHostPopup,
        DirectConnectPopUp,
        JoinCodePopUp,
    }

    public enum PlayerState
    {
        IsPlaying,
        IsDead,
    }
   
    public struct CustomGameRules
    {
        public int LivesPerRound;
        public int RoundsToWin;
        public float HealthMultiplier;
        public float DamageMultiplier;
        public float ShieldHealthMultiplier;
        public bool Teams;

        public static CustomGameRules Default => new CustomGameRules
        {
            LivesPerRound = 1, HealthMultiplier = 1f, DamageMultiplier = 1f, ShieldHealthMultiplier = 1f
        };
    }

    public class GameSettings : INotifyBindablePropertyChanged
    {
        public static GameSettings Instance { get; private set; } = null!;

        /// <summary>
        /// This INitialOnloadMethod instantiate the singletone instance 
        /// </summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void RuntimeInitializeOnLoad() => Instance = new GameSettings();

        public const int MaxPlayerNameCharacters = 16;
        public CustomGameRules HostRules { get; set; } = CustomGameRules.Default;

        const string k_PlayerNameKey = "PlayerName";
        const string k_PlayerCharacterKey = "PlayerCharacer";
        const string k_ConnectionModeKey = "ConnectionMode";
        const string k_SessionNameKey = "SessionName";
        const string k_MouseSensitivityKey = "MouseSensitivity";
        // V2 lowers the supported minimum and intentionally starts existing
        // installs from the new 40-degree baseline once.
        const string k_CameraFovKey = "CameraFovV2";
        const string k_CameraShakeIntensityKey = "CameraShakeIntensity";
        const float k_MaximumFirstPersonHandOffset = 0.3f;
        Vector3 m_FirstPersonHandOffset;
        const string k_ToggleSelfResizeKey = "ToggleSelfResize";
        const string k_SelectedMapSceneKey = "SelectedMapScene";

        GameSettings()
        {
            m_PlayerName = LimitPlayerName(PlayerPrefs.GetString(k_PlayerNameKey, Environment.UserName));
            // There is currently one loadout: rifle primary and resize-gun secondary.
            m_PlayerCharacter = 0;
            m_ConnectionMode = PlayerPrefs.GetInt(k_ConnectionModeKey, 0);
            m_SessionName = PlayerPrefs.GetString(k_SessionNameKey, "default-session");
            m_MouseSensitivity = Mathf.Clamp(
                PlayerPrefs.GetFloat(k_MouseSensitivityKey, 1.5f), 0.1f, 5f);
            m_CameraFov = Mathf.Clamp(
                PlayerPrefs.GetFloat(k_CameraFovKey, 40f), 40f, 110f);
            m_CameraShakeIntensity = Mathf.Clamp01(PlayerPrefs.GetFloat(k_CameraShakeIntensityKey, 1f));
            m_ToggleSelfResize = PlayerPrefs.GetInt(k_ToggleSelfResizeKey, 1) != 0;
            m_SelectedMapScene = PlayerPrefs.GetString(
                k_SelectedMapSceneKey, GameManager.GameSceneName);
        }

        public event EventHandler<BindablePropertyChangedEventArgs> propertyChanged;

        public Vector3 FirstPersonHandOffset
        {
            get => m_FirstPersonHandOffset;
            set => m_FirstPersonHandOffset = ClampHandOffset(value);
        }

        private static Vector3 ClampHandOffset(Vector3 value)
        {
            for (int axis = 0; axis < 3; axis++)
                value[axis] = float.IsNaN(value[axis]) ? 0f
                    : Mathf.Clamp(value[axis], -k_MaximumFirstPersonHandOffset, k_MaximumFirstPersonHandOffset);
            return value;
        }

        void Notify([CallerMemberName] string property = "") =>
            propertyChanged?.Invoke(this, new BindablePropertyChangedEventArgs(property));

        public AwaitableCompletionSource CancellableUserInputPopUp;
        
        GlobalGameState m_GameState;
        public GlobalGameState GameState
        {
            get => m_GameState;
            set
            {
                if (m_GameState == value)
                {
                    return;
                }

                m_GameState = value;
                if (value != GlobalGameState.InGame)
                    IsPauseMenuOpen = false;
                RefreshCursor();

                Notify(MainMenuStylePropertyName);
                Notify(LoadingScreenStylePropertyName);
                Notify(InGameUIPropertyName);
            }
        }
        
        MainMenuState m_MainMenuState;
        public MainMenuState MainMenuState
        {
            get => m_MainMenuState;
            set
            {
                if (m_MainMenuState == value)
                {
                    return;
                }

                m_MainMenuState = value;
                Notify(MainMenuStylePropertyName);
                Notify(JoinSessionStylePropertyName);
                Notify(StartHostStylePropertyName);
                Notify(DirectConnectStylePropertyName);
            }
        }
        
        PlayerState m_PlayerState;
        public PlayerState PlayerState
        {
            get => m_PlayerState;
            set
            {
                if (m_PlayerState == value)
                    return;

                m_PlayerState = value;
                //Notify(RespawnScreenStylePropertyName); //TODO: Define the respawn screen style
            }
        }

        public static readonly string MainMenuStylePropertyName = nameof(MainMenuStyle);
        [CreateProperty]
        DisplayStyle MainMenuStyle => m_GameState == GlobalGameState.MainMenu && 
                                      MainMenuState == MainMenuState.MainMenuScreen ? 
                                      DisplayStyle.Flex : DisplayStyle.None;

        public static readonly string JoinSessionStylePropertyName = nameof(JoinSessionStyle);
        [CreateProperty]
        DisplayStyle JoinSessionStyle => m_GameState == GlobalGameState.MainMenu && 
                                         MainMenuState == MainMenuState.JoinCodePopUp ? 
                                         DisplayStyle.Flex : DisplayStyle.None;

        public static readonly string StartHostStylePropertyName = nameof(StartHostStyle);
        [CreateProperty]
        DisplayStyle StartHostStyle => m_GameState == GlobalGameState.MainMenu && 
                                       MainMenuState == MainMenuState.StartHostPopup ? 
                                       DisplayStyle.Flex : DisplayStyle.None;

        public static readonly string DirectConnectStylePropertyName = nameof(DirectConnectStyle);
        [CreateProperty]
        DisplayStyle DirectConnectStyle => m_GameState == GlobalGameState.MainMenu && 
                                           MainMenuState == MainMenuState.DirectConnectPopUp ? 
                                           DisplayStyle.Flex : DisplayStyle.None;

        public static readonly string LoadingScreenStylePropertyName = nameof(LoadingScreenStyle);
        [CreateProperty]
        DisplayStyle LoadingScreenStyle
        {
            get
            {
                if (m_GameState == GlobalGameState.Loading)
                {
                    return DisplayStyle.Flex;
                }

                LoadingData.Instance.UpdateLoading(LoadingData.LoadingSteps.NotLoading,  0.0f);
                return DisplayStyle.None;
            }
        }

        public static readonly string InGameUIPropertyName = nameof(InGameUI);
        [CreateProperty]
        DisplayStyle InGameUI => m_GameState == GlobalGameState.InGame ? DisplayStyle.Flex : DisplayStyle.None;

        internal bool MenuOwnsPointer =>
            GameState != GlobalGameState.InGame ||
            IsPauseMenuOpen ||
            LeaderboardManager.ClientInstance?.BlocksGameplayInput == true ||
            LeaderboardUi.IsInspectingCards ||
            CardTestingPanelController.IsOpen ||
            InGameLogConsole.IsVisible;

        internal void RefreshCursor()
        {
            if (!Application.isFocused)
                return;

            bool showCursor = MenuOwnsPointer;
            CursorLockMode lockMode = showCursor ? CursorLockMode.None : CursorLockMode.Locked;
            if (UnityEngine.Cursor.lockState != lockMode || UnityEngine.Cursor.visible != showCursor)
                Utils.SetCursorVisible(showCursor);
        }

        bool m_IsPauseMenuOpen = false;
        public bool IsPauseMenuOpen
        {
            get => m_IsPauseMenuOpen;
            set
            {
                if (m_IsPauseMenuOpen == value)
                {
                    return;
                }

                m_IsPauseMenuOpen = value;
                RefreshCursor();
                Notify(PauseMenuStylePropertyName);
                Notify(MobileControlsOpacityPropertyName);
            }
        }
        public static readonly string PauseMenuStylePropertyName = nameof(PauseMenuStyle);
        [CreateProperty]
        public DisplayStyle PauseMenuStyle => IsPauseMenuOpen ? DisplayStyle.Flex : DisplayStyle.None;

        public static readonly string MobileControlsOpacityPropertyName = nameof(MobileControlsPauseMenuOpacity);
        [CreateProperty]
        public StyleFloat MobileControlsPauseMenuOpacity => IsPauseMenuOpen ? 0.5f : 1f;

        string m_PlayerName;
        [CreateProperty]
        public string PlayerName
        {
            get => m_PlayerName;
            set
            {
                value = LimitPlayerName(value);
                if (m_PlayerName == value)
                {
                    return;
                }

                m_PlayerName = value;
                PlayerPrefs.SetString(k_PlayerNameKey, value);
            }
        }

        internal static string LimitPlayerName(string name)
        {
            if (string.IsNullOrEmpty(name))
                return string.Empty;

            var characters = StringInfo.GetTextElementEnumerator(name);
            int bytes = 0;
            int end = 0;
            for (int count = 0; count < MaxPlayerNameCharacters && characters.MoveNext(); count++)
            {
                string character = characters.GetTextElement();
                bytes += Encoding.UTF8.GetByteCount(character);
                if (bytes > FixedString64Bytes.UTF8MaxLengthInBytes)
                    break;
                end += character.Length;
            }

            return name.Substring(0, end);
        }

        private int m_PlayerCharacter = 0;
        [CreateProperty]
        public int PlayerCharacter
        {
            get => m_PlayerCharacter;
            set
            {
                if (m_PlayerCharacter == value)
                {
                    return;
                }

                m_PlayerCharacter = value;
                PlayerPrefs.SetInt(k_PlayerCharacterKey, value);
            }
        }
        
        int m_ConnectionMode = 0;
        [CreateProperty]
        public int ConnectionMode
        {
            get => m_ConnectionMode;
            set
            {
                if (m_ConnectionMode == value)
                    return;

                m_ConnectionMode = value;
                PlayerPrefs.SetInt(k_ConnectionModeKey, value);
            }
        }

        string m_SessionName = "default-session";
        [CreateProperty]
        public string SessionName
        {
            get => m_SessionName;
            set
            {
                if (m_SessionName == value)
                    return;

                m_SessionName = value;
                PlayerPrefs.SetString(k_SessionNameKey, value);
            }
        }

        float m_MouseSensitivity = 1.5f;
        bool m_InvertLookY = PlayerPrefs.GetInt("InvertLookY", 0) != 0;

        public bool InvertLookY
        {
            get => m_InvertLookY;
            set
            {
                m_InvertLookY = value;
                PlayerPrefs.SetInt("InvertLookY", value ? 1 : 0);
            }
        }

        [CreateProperty]
        public float MouseSensitivity
        {
            get => m_MouseSensitivity;
            set
            {
                float clampedValue = Mathf.Clamp(value, 0.1f, 5f);
                if (Mathf.Approximately(m_MouseSensitivity, clampedValue))
                {
                    return;
                }

                m_MouseSensitivity = clampedValue;
                PlayerPrefs.SetFloat(k_MouseSensitivityKey, clampedValue);
                Notify();
            }
        }

        float m_CameraFov = 40f;
        [CreateProperty]
        public float CameraFov
        {
            get => m_CameraFov;
            set
            {
                float clampedValue = Mathf.Clamp(value, 40f, 110f);
                if (Mathf.Approximately(m_CameraFov, clampedValue))
                {
                    return;
                }

                m_CameraFov = clampedValue;
                PlayerPrefs.SetFloat(k_CameraFovKey, clampedValue);

                // Apply immediately while the pause menu owns focus. The ECS
                // presentation camera also reads this value every frame, but
                // its update can be delayed while pausing or changing worlds.
                // Writing the active GameObject camera here makes the slider
                // visibly responsive without changing temporary FOV effects.
                CameraFovSettings.ApplyToActiveCameras(clampedValue);

                Notify();
            }
        }

        private float m_CameraShakeIntensity;
        public float CameraShakeIntensity
        {
            get => m_CameraShakeIntensity;
            set
            {
                float intensity = Mathf.Clamp01(value);
                if (Mathf.Approximately(m_CameraShakeIntensity, intensity))
                    return;

                m_CameraShakeIntensity = intensity;
                PlayerPrefs.SetFloat(k_CameraShakeIntensityKey, intensity);
            }
        }

        bool m_ToggleSelfResize = true;
        [CreateProperty]
        public bool ToggleSelfResize
        {
            get => m_ToggleSelfResize;
            set
            {
                if (m_ToggleSelfResize == value)
                {
                    return;
                }

                m_ToggleSelfResize = value;
                PlayerPrefs.SetInt(k_ToggleSelfResizeKey, value ? 1 : 0);
                Notify();
            }
        }

        string m_SelectedMapScene = GameManager.GameSceneName;
        [CreateProperty]
        public string SelectedMapScene
        {
            get => m_SelectedMapScene;
            set
            {
                string selectedScene = string.IsNullOrWhiteSpace(value)
                    ? GameManager.GameSceneName
                    : value;
                if (m_SelectedMapScene == selectedScene)
                {
                    return;
                }

                m_SelectedMapScene = selectedScene;
                PlayerPrefs.SetString(k_SelectedMapSceneKey, selectedScene);
                Notify();
            }
        }

        public static readonly string MainMenuSceneLoadedPropertyName = nameof(MainMenuSceneLoadedStyle);
        [CreateProperty]
        DisplayStyle MainMenuSceneLoadedStyle => m_MainMenuSceneLoaded ? DisplayStyle.None : DisplayStyle.Flex;

        bool m_MainMenuSceneLoaded;
        public bool MainMenuSceneLoaded
        {
            get => m_MainMenuSceneLoaded;
            set
            {
                if (m_MainMenuSceneLoaded == value)
                    return;

                m_MainMenuSceneLoaded = value;
                Notify(MainMenuSceneLoadedPropertyName);
            }
        }
    }
}
