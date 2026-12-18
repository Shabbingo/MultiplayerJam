using UnityEngine;

namespace Unity.MP_FPS
{
    internal enum ParticleCullingMode
    {
        Off,
        Less,
        Default
    }

    internal static class ParticleCullingSettings
    {
        private const string PreferenceKey = "LobbyParticleCulling";
        internal static ParticleCullingMode Mode { get; private set; } = ParticleCullingMode.Default;

        internal static (int Bursts, int Smoke, int TrailWakes) Limits => Mode switch
        {
            ParticleCullingMode.Off => (int.MaxValue, int.MaxValue, int.MaxValue),
            ParticleCullingMode.Less => (80, 64, 24),
            _ => (40, 31, 12)
        };

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Restore()
        {
            Mode = ReadMode(PlayerPrefs.GetInt(PreferenceKey, (int)ParticleCullingMode.Default));
        }

        internal static void Set(int index)
        {
            Mode = ReadMode(index);
            PlayerPrefs.SetInt(PreferenceKey, (int)Mode);
        }

        private static ParticleCullingMode ReadMode(int index) => index switch
        {
            (int)ParticleCullingMode.Off => ParticleCullingMode.Off,
            (int)ParticleCullingMode.Less => ParticleCullingMode.Less,
            _ => ParticleCullingMode.Default
        };
    }
}
