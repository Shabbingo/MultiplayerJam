using Unity.MP_FPS;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Users;
using UnityEngine;

public class InputSystemManager : Singleton<InputSystemManager>
{
    private const string k_SelfShrinkBindingOverridesKey = "SelfShrinkBindingOverrides";
    private const string k_SelfGrowBindingOverridesKey = "SelfGrowBindingOverrides";
    private const string k_ReflectBindingOverridesKey = "ReflectBindingOverrides";
    private const string k_UtilityBindingOverridesKey = "UtilityBindingOverrides";
    private const string k_CardTestingBindingOverridesKey =
        "CardTestingBindingOverrides";

    public const string SelfShrinkActionName = "SelfShrink";
    public const string SelfGrowActionName = "SelfGrow";
    public const string ReflectActionName = "Reflect";
    public const string UtilityActionName = "Utility";
    public const string CardTestingActionName = "CardTesting";

    protected override bool Persistent => true;

    private bool m_HasPairedInitialUserDevices;

    public static InputUser GetUserByIndex(int index)
    {
        Debug.Assert(index >= 0 && index < InputUser.all.Count);
        return InputUser.all[index];
    }

    public static InputUser GetUserById(uint id)
    {
        foreach (var user in InputUser.all)
        {
            if (user.id == id)
            {
                return user;
            }
        }

        Debug.LogError($"[InputSystemManager] requested invalid user id: {id}");
        return default;
    }

    public static InputUser GetFirstInputUser()
    {
        var allPlayers = InputUser.all;
        return allPlayers[0];
    }

    public static bool TryGetFirstInputUser(out InputUser user)
    {
        if (InputUser.all.Count > 0)
        {
            user = InputUser.all[0];
            return user.valid;
        }

        user = default;
        return false;
    }

    public static bool TryGetUserById(int id, out InputUser user)
    {
        foreach (var u in InputUser.all)
        {
            if (u.id == id)
            {
                user = u;
                return true;
            }
        }

        user = default;
        return false;
    }

    public override void Awake()
    {
        base.Awake();

        InputSystem.onDeviceChange += OnDeviceChange;

        PairInitialUsers();
    }

    public override void OnDestroy()
    {
        InputSystem.onDeviceChange -= OnDeviceChange;

        foreach (var user in InputUser.all)
        {
            var controls = (InputSystem_Actions)user.actions;
            controls.Disable();
        }

        base.OnDestroy();
    }


    private void OnDeviceChange(InputDevice device, InputDeviceChange change)
    {
        if (!Application.isPlaying)
        {
            return;
        }

        if (change == InputDeviceChange.Disconnected)
        {
            // placeholder
        }
        else if (change == InputDeviceChange.Reconnected)
        {
            // placeholder
        }
        else if (change == InputDeviceChange.Added)
        {
            // placeholder
            EnsureDevicePaired(device);
        }
        else if (change == InputDeviceChange.ConfigurationChanged)
        {
            // placeholder
            EnsureDevicePaired(device);
        }
    }

    private void EnsureDevicePaired(InputDevice device)
    {
        if (m_HasPairedInitialUserDevices
            && InputUser.GetUnpairedInputDevices().Contains(device))
        {
            if (TryFindUserWithLostDevice(device, out InputUser user))
            {
                Debug.Log($"[InputSystemManager]: Re-pairing device {device.name} user index {user.index}");
            }
            else
            {
                PairDeviceWithUser(device);
            }
        }
    }

    private InputUser PairDeviceWithUser(InputDevice device)
    {
        var user = InputUser.PerformPairingWithDevice(device);
        Debug.Log($"[InputSystemManager]: Pairing device {device.name} user index {user.index} id {user.id}");

        var gameControls = new InputSystem_Actions();
        ConfigureGameplayBindings(gameControls);
        gameControls.Enable();
        user.AssociateActionsWithUser(gameControls);

        var scheme = InputControlScheme.FindControlSchemeForDevice(device, gameControls.asset.controlSchemes);
        if (scheme.HasValue)
        {
            user.ActivateControlScheme(scheme.Value);
        }
        else
        {
            Debug.Log($"[InputSystemManager]: No control scheme is paired with device {device.name}");
        }

        return user;
    }

    public static void ConfigureGameplayBindings(InputSystem_Actions controls)
    {
        var fpsMap = controls.asset.FindActionMap("FPS", true);
        EnsureAction(fpsMap, SelfShrinkActionName, "<Keyboard>/leftCtrl");
        EnsureAction(fpsMap, SelfGrowActionName, "<Keyboard>/leftShift");
        EnsureAction(fpsMap, ReflectActionName, "<Keyboard>/f");
        EnsureAction(fpsMap, UtilityActionName, "<Mouse>/rightButton");
        EnsureAction(fpsMap, CardTestingActionName, "<Keyboard>/f1");

        ApplySavedBinding(GetGameplayAction(controls, ReflectActionName),
            k_ReflectBindingOverridesKey);
        ApplySavedBinding(GetGameplayAction(controls, UtilityActionName),
            k_UtilityBindingOverridesKey);
        ApplySavedBinding(GetGameplayAction(controls, CardTestingActionName),
            k_CardTestingBindingOverridesKey);
        LoadMenuBindings(controls);
    }

    public static System.Collections.Generic.IEnumerable<(InputAction Action, int Index, string Label)>
        MenuBindings(InputSystem_Actions controls)
    {
        foreach (var (action, label) in new[]
        {
            (GetGameplayAction(controls, SelfGrowActionName), "Grow"),
            (GetGameplayAction(controls, SelfShrinkActionName), "Shrink"),
            (controls.Player.Move, "Move"),
            (controls.Player.Jump, "Jump"),
            (controls.FPS.ShootSingle, "Fire"),
            (controls.FPS.Reload, "Reload"),
            (controls.UI.ShowLeaderboard, "Scoreboard")
        })
        {
            var labels = new System.Collections.Generic.HashSet<string>();
            for (int index = 0; index < action.bindings.Count; index++)
            {
                var binding = action.bindings[index];
                if (string.IsNullOrEmpty(binding.path) ||
                    (!binding.path.StartsWith("<Keyboard>/", System.StringComparison.OrdinalIgnoreCase) &&
                     !binding.path.StartsWith("<Mouse>/", System.StringComparison.OrdinalIgnoreCase)))
                    continue;

                string name = binding.isPartOfComposite ? $"{label} {binding.name}" : label;
                if (!labels.Add(name))
                    name += " (alternate)";
                yield return (action, index, name);
            }
        }
    }

    public static void SaveMenuBindings(InputSystem_Actions draft)
    {
        foreach (var (action, index, _) in MenuBindings(draft))
        {
            var binding = action.bindings[index];
            string key = MenuBindingKey(action, binding);
            if (binding.overridePath == null)
                PlayerPrefs.DeleteKey(key);
            else
                PlayerPrefs.SetString(key, binding.overridePath);
        }

        LoadMenuBindings(GameInput.Actions);
        foreach (var user in InputUser.all)
        {
            if (user.actions is InputSystem_Actions controls)
                LoadMenuBindings(controls);
        }
    }

    static void LoadMenuBindings(InputSystem_Actions controls)
    {
        foreach (var (action, index, _) in MenuBindings(controls))
        {
            string key = MenuBindingKey(action, action.bindings[index]);
            if (PlayerPrefs.HasKey(key))
                action.ApplyBindingOverride(index, PlayerPrefs.GetString(key));
            else if (action.bindings[index].overridePath != null)
                action.RemoveBindingOverride(index);
        }
    }

    static string MenuBindingKey(InputAction action, InputBinding binding) => action.name switch
    {
        SelfGrowActionName => k_SelfGrowBindingOverridesKey,
        SelfShrinkActionName => k_SelfShrinkBindingOverridesKey,
        _ => $"Controls.Binding.{binding.id:N}"
    };

    public static InputAction GetGameplayAction(InputSystem_Actions controls,
        string actionName)
    {
        return controls.asset.FindAction($"FPS/{actionName}", true);
    }

    public static void SaveGameplayBinding(InputAction action)
    {
        string preferencesKey = GetPreferencesKey(action.name);
        PlayerPrefs.SetString(preferencesKey,
            action.bindings[0].effectivePath);
        PlayerPrefs.Save();
    }

    public static string GetBindingDisplayName(InputAction action)
    {
        if (action == null || action.bindings.Count == 0)
        {
            return "Unavailable";
        }

        return InputControlPath.ToHumanReadableString(
            action.bindings[0].effectivePath,
            InputControlPath.HumanReadableStringOptions.OmitDevice);
    }

    private static void EnsureAction(InputActionMap map, string actionName,
        string defaultBinding)
    {
        if (map.FindAction(actionName, false) != null)
        {
            return;
        }

        map.AddAction(actionName, InputActionType.Button)
            .AddBinding(defaultBinding, groups: "Keyboard&Mouse");
    }

    private static void ApplySavedBinding(InputAction action, string preferencesKey)
    {
        string bindingPath = PlayerPrefs.GetString(preferencesKey, string.Empty);
        if (!string.IsNullOrEmpty(bindingPath))
        {
            action.ApplyBindingOverride(0, bindingPath);
        }
    }

    private static string GetPreferencesKey(string actionName)
    {
        return actionName switch
        {
            SelfShrinkActionName => k_SelfShrinkBindingOverridesKey,
            SelfGrowActionName => k_SelfGrowBindingOverridesKey,
            ReflectActionName => k_ReflectBindingOverridesKey,
            UtilityActionName => k_UtilityBindingOverridesKey,
            CardTestingActionName => k_CardTestingBindingOverridesKey,
            _ => throw new System.ArgumentOutOfRangeException(nameof(actionName), actionName,
                "No saved binding key is registered for this action.")
        };
    }

    private bool TryFindUserWithLostDevice(InputDevice desiredDevice, out InputUser existingUser)
    {
        foreach (var user in InputUser.all)
        {
            foreach (var device in user.lostDevices)
            {
                if (device == desiredDevice)
                {
                    existingUser = user;
                    return true;
                }
            }
        }

        existingUser = default;
        return false;
    }

    private void PairInitialUsers()
    {
        if (Keyboard.current != null)
        {
            var newUser = PairDeviceWithUser(Keyboard.current);

            if (Mouse.current != null)
            {
                InputUser.PerformPairingWithDevice(Mouse.current, newUser);
            }
        }

        m_HasPairedInitialUserDevices = true;
    }
}
