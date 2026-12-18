using System;
using System.Globalization;
using Unity.Properties;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace Unity.MP_FPS
{
    [RequireComponent(typeof(UIDocument))]
    public class PauseMenu : MonoBehaviour
    {
        static class UIElementNames
        {
            public const string ResumeButton = "ResumeButton";
            public const string MainMenuButton = "MainMenuButton";
            public const string QuitButton = "QuitButton";
            public const string SensitivitySlider = "MouseSensitivitySlider";
            public const string CameraFovSlider = "CameraFovSlider";
            public const string ToggleSelfResize = "ToggleSelfResize";
            public const string SelfShrinkBindingButton = "SelfShrinkBindingButton";
            public const string SelfGrowBindingButton = "SelfGrowBindingButton";
            public const string ReflectBindingButton = "ReflectBindingButton";
            public const string UtilityBindingButton = "UtilityBindingButton";
            public const string CardTestingBindingButton =
                "CardTestingBindingButton";
        }

        Button m_ResumeButton;
        Button m_MainMenuButton;
        Button m_QuitButton;
        Slider m_SensitivitySlider;
        Slider m_CameraFovSlider;
        DropdownField m_ParticleCulling;
        SliderInt m_CameraShakeSlider;
        Toggle m_ToggleSelfResize;
        Button m_SelfShrinkBindingButton;
        Button m_SelfGrowBindingButton;
        Button m_ReflectBindingButton;
        Button m_UtilityBindingButton;
        Button m_CardTestingBindingButton;
        InputActionRebindingExtensions.RebindingOperation m_RebindOperation;
        int m_IgnorePauseToggleFrame = -1;
        static readonly string[] SettingsTabs = { "Controls", "Audio", "Video", "Accessibility" };
        VisualElement m_Root;
        VisualElement m_PauseActions;
        VisualElement m_SettingsPanel;
        Button m_SettingsButton;
        Button m_SettingsBack;
        Toggle m_InvertY;
        Slider[] m_VolumeSliders;
        readonly Action[] m_SelectTab = new Action[SettingsTabs.Length];
        bool m_SettingsOpen;
        ControlsGuide m_ControlsGuide;

        void OnEnable()
        {
            var root = GetComponent<UIDocument>().rootVisualElement;
            m_Root = root;
            GameInput.Actions.UI.TogglePauseMenu.performed += TogglePauseMenuVisibility;

            root.SetBinding("style.display", new DataBinding
            {
                dataSource = GameSettings.Instance,
                dataSourcePath = new PropertyPath(GameSettings.PauseMenuStylePropertyName),
                bindingMode = BindingMode.ToTarget,
            });
          
            m_ResumeButton = root.Q<Button>(UIElementNames.ResumeButton);
            m_ResumeButton.clicked += OnResumePressed;

            m_MainMenuButton = root.Q<Button>(UIElementNames.MainMenuButton);
            m_MainMenuButton.clicked += OnMainMenuPressed;
            m_MainMenuButton.SetEnabled(GameManager.CanUseMainMenu);

            m_QuitButton = root.Q<Button>(UIElementNames.QuitButton);
            m_QuitButton.clicked += OnQuitPressed;

            m_SensitivitySlider = root.Q<Slider>(UIElementNames.SensitivitySlider);
            RefreshSensitivitySlider();
            m_SensitivitySlider.RegisterValueChangedCallback(OnSensitivityChanged);

            m_CameraFovSlider = root.Q<Slider>(UIElementNames.CameraFovSlider);
            RefreshCameraFovSlider();
            m_CameraFovSlider.RegisterValueChangedCallback(OnCameraFovChanged);
            m_ParticleCulling = root.Q<DropdownField>("ParticleCulling");
            RefreshParticleCulling();
            m_ParticleCulling.RegisterValueChangedCallback(OnParticleCullingChanged);

            m_CameraShakeSlider = root.Q<SliderInt>("PauseCameraShake");
            RefreshCameraShakeSlider();
            m_CameraShakeSlider.RegisterValueChangedCallback(OnCameraShakeChanged);

            m_ToggleSelfResize = root.Q<Toggle>(UIElementNames.ToggleSelfResize);
            RefreshToggleSelfResize();
            m_ToggleSelfResize.RegisterValueChangedCallback(OnToggleSelfResizeChanged);

            m_SelfShrinkBindingButton = root.Q<Button>(UIElementNames.SelfShrinkBindingButton);
            m_SelfGrowBindingButton = root.Q<Button>(UIElementNames.SelfGrowBindingButton);
            m_ReflectBindingButton = root.Q<Button>(UIElementNames.ReflectBindingButton);
            m_UtilityBindingButton = root.Q<Button>(UIElementNames.UtilityBindingButton);
            m_CardTestingBindingButton = root.Q<Button>(
                UIElementNames.CardTestingBindingButton);
            m_SelfShrinkBindingButton.clicked += StartSelfShrinkRebind;
            m_SelfGrowBindingButton.clicked += StartSelfGrowRebind;
            m_ReflectBindingButton.clicked += StartReflectRebind;
            m_UtilityBindingButton.clicked += StartUtilityRebind;
            m_CardTestingBindingButton.clicked += StartCardTestingRebind;
            RefreshBindings();

            m_PauseActions = root.Q("PauseActions");
            m_ControlsGuide = new ControlsGuide(m_PauseActions, root.Q<Button>("ControlsGuideButton"));
            m_SettingsPanel = root.Q("PauseSettings");
            m_SettingsButton = root.Q<Button>("PauseSettingsButton");
            m_SettingsBack = root.Q<Button>("PauseSettingsBack");
            m_SettingsButton.clicked += OpenSettings;
            m_SettingsBack.clicked += CloseSettings;
            m_InvertY = root.Q<Toggle>("PauseInvertY");
            m_InvertY.RegisterValueChangedCallback(OnInvertYChanged);
            m_VolumeSliders = new[]
            {
                root.Q<Slider>("PauseMasterVolume"),
                root.Q<Slider>("PauseMusicVolume"),
                root.Q<Slider>("PauseEffectsVolume")
            };
            foreach (var slider in m_VolumeSliders)
                slider.RegisterValueChangedCallback(OnVolumeChanged);

            for (int i = 0; i < SettingsTabs.Length; i++)
            {
                string tab = SettingsTabs[i];
                m_SelectTab[i] = () => SelectSettingsTab(tab);
                root.Q<Button>("Pause" + tab).clicked += m_SelectTab[i];
            }
            ShowSettings(false);
        }

        void OnDisable()
        {
            m_ControlsGuide?.Dispose();
            m_ControlsGuide = null;
            GameInput.Actions.UI.TogglePauseMenu.performed -= TogglePauseMenuVisibility;
            m_ResumeButton.clicked -= OnResumePressed;
            m_MainMenuButton.clicked -= OnMainMenuPressed;
            m_QuitButton.clicked -= OnQuitPressed;
            m_SensitivitySlider.UnregisterValueChangedCallback(OnSensitivityChanged);
            m_CameraFovSlider.UnregisterValueChangedCallback(OnCameraFovChanged);
            m_ParticleCulling.UnregisterValueChangedCallback(OnParticleCullingChanged);
            m_CameraShakeSlider.UnregisterValueChangedCallback(OnCameraShakeChanged);
            m_ToggleSelfResize.UnregisterValueChangedCallback(OnToggleSelfResizeChanged);
            m_SelfShrinkBindingButton.clicked -= StartSelfShrinkRebind;
            m_SelfGrowBindingButton.clicked -= StartSelfGrowRebind;
            m_ReflectBindingButton.clicked -= StartReflectRebind;
            m_UtilityBindingButton.clicked -= StartUtilityRebind;
            m_CardTestingBindingButton.clicked -= StartCardTestingRebind;
            m_SettingsButton.clicked -= OpenSettings;
            m_SettingsBack.clicked -= CloseSettings;
            m_InvertY.UnregisterValueChangedCallback(OnInvertYChanged);
            foreach (var slider in m_VolumeSliders)
                slider.UnregisterValueChangedCallback(OnVolumeChanged);
            for (int i = 0; i < SettingsTabs.Length; i++)
                m_Root.Q<Button>("Pause" + SettingsTabs[i]).clicked -= m_SelectTab[i];

            if (m_RebindOperation != null)
            {
                m_RebindOperation.Cancel();
            }
        }

        void TogglePauseMenuVisibility(InputAction.CallbackContext obj)
        {
            if (GameSettings.Instance.GameState != GlobalGameState.InGame ||
                m_RebindOperation != null ||
                m_IgnorePauseToggleFrame == Time.frameCount)
            {
                return;
            }

            if (GameSettings.Instance.IsPauseMenuOpen && m_ControlsGuide.IsOpen)
            {
                m_ControlsGuide.Close();
                return;
            }

            if (GameSettings.Instance.IsPauseMenuOpen && m_SettingsOpen)
            {
                CloseSettings();
                return;
            }

            var raycaster = transform.parent?.GetComponentInChildren<PanelRaycaster>();
            if (raycaster != null)
                EventSystem.current?.SetSelectedGameObject(raycaster.gameObject);
            if (!GameSettings.Instance.IsPauseMenuOpen)
                ShowSettings(false);
            GameSettings.Instance.IsPauseMenuOpen = !GameSettings.Instance.IsPauseMenuOpen;
        }

        void OpenSettings()
        {
            RefreshSensitivitySlider();
            RefreshCameraFovSlider();
            RefreshParticleCulling();
            RefreshCameraShakeSlider();
            RefreshToggleSelfResize();
            RefreshBindings();
            m_InvertY.SetValueWithoutNotify(GameSettings.Instance.InvertLookY);
            m_VolumeSliders[0].SetValueWithoutNotify(SoundMixer.soundMasterVol.FloatValue);
            m_VolumeSliders[1].SetValueWithoutNotify(SoundMixer.soundMusicVol.FloatValue);
            m_VolumeSliders[2].SetValueWithoutNotify(SoundMixer.soundSFXVol.FloatValue);
            SelectSettingsTab("Controls");
            ShowSettings(true);
            m_Root.Q<Button>("PauseControls").Focus();
        }

        void CloseSettings()
        {
            m_RebindOperation?.Cancel();
            ShowSettings(false);
            m_SettingsButton.Focus();
        }

        void ShowSettings(bool open)
        {
            m_SettingsOpen = open;
            m_PauseActions.EnableInClassList("lf-hidden", open);
            m_SettingsPanel.EnableInClassList("lf-hidden", !open);
        }

        void SelectSettingsTab(string selected)
        {
            m_RebindOperation?.Cancel();
            foreach (string tab in SettingsTabs)
            {
                m_Root.Q("Pause" + tab + "Page").EnableInClassList("lf-hidden", tab != selected);
                m_Root.Q<Button>("Pause" + tab).EnableInClassList("lf-selected", tab == selected);
            }
        }

        static void OnInvertYChanged(ChangeEvent<bool> evt) =>
            GameSettings.Instance.InvertLookY = evt.newValue;

        static void OnVolumeChanged(ChangeEvent<float> evt)
        {
            ConfigVar volume = ((Slider)evt.currentTarget).name switch
            {
                "PauseMasterVolume" => SoundMixer.soundMasterVol,
                "PauseMusicVolume" => SoundMixer.soundMusicVol,
                _ => SoundMixer.soundSFXVol
            };
            volume.Value = evt.newValue.ToString(CultureInfo.InvariantCulture);
        }

        void RefreshSensitivitySlider()
        {
            float sensitivity = GameSettings.Instance.MouseSensitivity;
            m_SensitivitySlider.SetValueWithoutNotify(sensitivity);
            m_SensitivitySlider.label = $"Mouse Sensitivity: {sensitivity:0.00}";
        }

        void OnSensitivityChanged(ChangeEvent<float> evt)
        {
            GameSettings.Instance.MouseSensitivity = evt.newValue;
            m_SensitivitySlider.label = $"Mouse Sensitivity: {GameSettings.Instance.MouseSensitivity:0.00}";
        }

        void RefreshCameraFovSlider()
        {
            float fov = GameSettings.Instance.CameraFov;
            m_CameraFovSlider.SetValueWithoutNotify(fov);
            m_CameraFovSlider.label = $"Camera FOV: {fov:0}";
        }

        void OnCameraFovChanged(ChangeEvent<float> evt)
        {
            GameSettings.Instance.CameraFov = evt.newValue;
            m_CameraFovSlider.label = $"Camera FOV: {GameSettings.Instance.CameraFov:0}";
        }

        void RefreshParticleCulling() => m_ParticleCulling.SetValueWithoutNotify(
            m_ParticleCulling.choices[(int)ParticleCullingSettings.Mode]);

        void OnParticleCullingChanged(ChangeEvent<string> evt)
        {
            ParticleCullingSettings.Set(m_ParticleCulling.index);
            PlayerPrefs.Save();
        }

        void RefreshCameraShakeSlider()
        {
            m_CameraShakeSlider.SetValueWithoutNotify(Mathf.RoundToInt(GameSettings.Instance.CameraShakeIntensity * 100f));
        }

        void OnCameraShakeChanged(ChangeEvent<int> evt)
        {
            GameSettings.Instance.CameraShakeIntensity = evt.newValue / 100f;
        }

        void RefreshToggleSelfResize()
        {
            m_ToggleSelfResize.SetValueWithoutNotify(
                GameSettings.Instance.ToggleSelfResize);
        }

        void OnToggleSelfResizeChanged(ChangeEvent<bool> evt)
        {
            GameSettings.Instance.ToggleSelfResize = evt.newValue;
        }

        void StartSelfShrinkRebind() => StartRebind(
            InputSystemManager.SelfShrinkActionName, m_SelfShrinkBindingButton);

        void StartSelfGrowRebind() => StartRebind(
            InputSystemManager.SelfGrowActionName, m_SelfGrowBindingButton);

        void StartReflectRebind() => StartRebind(
            InputSystemManager.ReflectActionName, m_ReflectBindingButton);

        void StartUtilityRebind() => StartRebind(
            InputSystemManager.UtilityActionName, m_UtilityBindingButton);

        void StartCardTestingRebind() => StartRebind(
            InputSystemManager.CardTestingActionName,
            m_CardTestingBindingButton);

        void StartRebind(string actionName, Button bindingButton)
        {
            if (m_RebindOperation != null)
            {
                return;
            }

            if (!InputSystemManager.TryGetFirstInputUser(out var user))
            {
                return;
            }

            var controls = (InputSystem_Actions)user.actions;
            var action = GetAction(controls, actionName);
            action.Disable();
            bindingButton.text = "Press a key or mouse button...";

            m_RebindOperation = action.PerformInteractiveRebinding(0)
                .WithControlsExcluding("<Mouse>/position")
                .WithControlsExcluding("<Mouse>/delta")
                .WithControlsExcluding("<Mouse>/scroll")
                .WithCancelingThrough("<Keyboard>/escape")
                .OnCancel(_ => FinishRebind(false))
                .OnComplete(_ => FinishRebind(true))
                .Start();
        }

        void FinishRebind(bool saveBinding)
        {
            if (m_RebindOperation == null)
            {
                return;
            }

            var action = m_RebindOperation.action;
            if (!saveBinding)
            {
                m_IgnorePauseToggleFrame = Time.frameCount;
            }

            m_RebindOperation.Dispose();
            m_RebindOperation = null;
            action.Enable();

            if (saveBinding)
            {
                InputSystemManager.SaveGameplayBinding(action);
            }

            RefreshBindings();
        }

        void RefreshBindings()
        {
            if (!InputSystemManager.TryGetFirstInputUser(out var user))
            {
                m_SelfShrinkBindingButton.text = "Self Shrink Binding: Unavailable";
                m_SelfGrowBindingButton.text = "Self Grow Binding: Unavailable";
                m_ReflectBindingButton.text = "Reflect Shield Binding: Unavailable";
                m_UtilityBindingButton.text = "Utility Ability Binding: Unavailable";
                m_CardTestingBindingButton.text =
                    "Card Testing Binding: Unavailable";
                return;
            }

            var controls = (InputSystem_Actions)user.actions;
            SetBindingButtonText(m_SelfShrinkBindingButton, "Self Shrink Binding",
                InputSystemManager.GetGameplayAction(controls,
                    InputSystemManager.SelfShrinkActionName));
            SetBindingButtonText(m_SelfGrowBindingButton, "Self Grow Binding",
                InputSystemManager.GetGameplayAction(controls,
                    InputSystemManager.SelfGrowActionName));
            SetBindingButtonText(m_ReflectBindingButton, "Reflect Shield Binding",
                InputSystemManager.GetGameplayAction(controls,
                    InputSystemManager.ReflectActionName));
            SetBindingButtonText(m_UtilityBindingButton, "Utility Ability Binding",
                InputSystemManager.GetGameplayAction(controls,
                    InputSystemManager.UtilityActionName));
            SetBindingButtonText(m_CardTestingBindingButton,
                "Card Testing Binding",
                InputSystemManager.GetGameplayAction(controls,
                    InputSystemManager.CardTestingActionName));
        }

        static InputAction GetAction(InputSystem_Actions controls, string actionName)
        {
            return InputSystemManager.GetGameplayAction(controls, actionName);
        }

        static void SetBindingButtonText(Button button, string label, InputAction action)
        {
            button.text = $"{label}: {InputSystemManager.GetBindingDisplayName(action)}";
        }

        static void OnResumePressed() => GameSettings.Instance.IsPauseMenuOpen = false;

        static void OnMainMenuPressed()
        {
            GameManager.Instance.ReturnToMainMenuAsync();
        }

        static void OnQuitPressed() => GameManager.Instance.QuitAsync();
    }
}
