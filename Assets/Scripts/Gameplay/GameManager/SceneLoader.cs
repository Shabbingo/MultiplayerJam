using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Unity.Entities;
using Unity.Scenes;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Unity.MP_FPS
{
    /// <summary>
    /// This utility class is handling Unity Scenes and Subscenes loading/unloading for a gameplay session.
    /// </summary>
    static class ScenesLoader
    {
        private static string s_LoadedGameplayScene = GameManager.GameSceneName;

        public static async Task LoadGameplayAsync(World server, World client,
            string sceneName = GameManager.GameSceneName, CancellationToken cancellationToken = default)
        {
            await LoadGameplayScenesAsync(sceneName);
            cancellationToken.ThrowIfCancellationRequested();
            Scene arena = SceneManager.GetSceneByName(s_LoadedGameplayScene);
            if (server != null)
                await WaitForArenaSubScenesAsync(server, arena, LoadingData.LoadingSteps.LoadServer, cancellationToken);
            if (client != null)
                await WaitForArenaSubScenesAsync(client, arena, LoadingData.LoadingSteps.LoadClient, cancellationToken);
        }

        public static async Task UnloadGameplayScenesAsync()
        {
            LoadingData.Instance.UpdateLoading(LoadingData.LoadingSteps.UnloadingWorld);

            var gameplay = SceneManager.GetSceneByName(s_LoadedGameplayScene);
            var active = SceneManager.GetActiveScene();
            GameManager.TraceLeave($"Arena unload requested. Arena={s_LoadedGameplayScene}, valid={gameplay.IsValid()}, loaded={gameplay.isLoaded}, active scene={active.name}.");
            if (!gameplay.IsValid() || !gameplay.isLoaded || gameplay == active)
            {
                GameManager.TraceLeave("Arena unload skipped. Arena is missing, unloaded, or is the active scene.");
                return;
            }

            LoadingData.Instance.UpdateLoading(LoadingData.LoadingSteps.UnloadingGameScene);
            var unloadScene = SceneManager.UnloadSceneAsync(gameplay);
            GameManager.TraceLeave($"Waiting for arena unload callback. Operation created={unloadScene != null}.");
            if (unloadScene == null)
            {
                Debug.LogWarning("[LeaveGame] Unity did not start the arena unload.");
                return;
            }

            // Keep teardown independent of Unity's code-reload-scoped Awaitable wrapper.
            // The scene operation itself continues even if that wrapper is canceled.
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            unloadScene.completed += _ => completion.TrySetResult(true);
            await completion.Task;
            GameManager.TraceLeave("Arena unload completed.");
        }

        static async Task LoadGameplayScenesAsync(string sceneName)
        {
            s_LoadedGameplayScene = string.IsNullOrWhiteSpace(sceneName)
                ? GameManager.GameSceneName
                : sceneName;
            await LoadSceneAsync(s_LoadedGameplayScene,
                LoadingData.LoadingSteps.LoadGameScene);
        }

        static async Task LoadSceneAsync(string sceneName, LoadingData.LoadingSteps step)
        {
            if(SceneManager.GetSceneByName(sceneName).isLoaded)
                return;
            var sceneLoading = SceneManager.LoadSceneAsync(sceneName, LoadSceneMode.Additive);
            UpdateLoadingStateAsync(step, sceneLoading);
            await sceneLoading;
        }

        static async Task WaitForArenaSubScenesAsync(World world, Scene arena,
            LoadingData.LoadingSteps step, CancellationToken cancellationToken)
        {
            LoadingData.Instance.UpdateLoading(step);

            // Register the selected arena's SubScenes for this world explicitly. In the
            // Editor, a duplicate authoring reference can skip SubScene.OnEnable.
            var scenes = new List<Entity>();
            var sceneGuids = new HashSet<Unity.Entities.Hash128>();
            foreach (var root in arena.GetRootGameObjects())
            {
                foreach (var subScene in root.GetComponentsInChildren<SubScene>())
                {
                    if (!subScene.isActiveAndEnabled || !subScene.AutoLoadScene ||
                        !subScene.SceneGUID.IsValid || !sceneGuids.Add(subScene.SceneGUID))
                        continue;

                    scenes.Add(SceneSystem.LoadSceneAsync(world.Unmanaged, subScene.SceneGUID,
                        new SceneSystem.LoadParameters { Flags = SceneLoadFlags.BlockOnImport }));
                }
            }

            if (scenes.Count == 0)
                throw new InvalidOperationException($"Arena '{arena.name}' has no gameplay SubScenes.");

            float timeoutAt = Time.realtimeSinceStartup + 30f;
            int total = scenes.Count;
            while (scenes.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                for (int i = scenes.Count - 1; i >= 0; i--)
                {
                    if (SceneSystem.IsSceneLoaded(world.Unmanaged, scenes[i]))
                        scenes.RemoveAt(i);
                }

                LoadingData.Instance.UpdateLoading(step, 1f - scenes.Count / (float)total);
                if (scenes.Count == 0)
                    return;
                if (Time.realtimeSinceStartup >= timeoutAt)
                    throw new TimeoutException($"Gameplay SubScenes for '{arena.name}' did not load in {world.Name}.");

                await Awaitable.NextFrameAsync(cancellationToken);
            }
        }

        static async void UpdateLoadingStateAsync(LoadingData.LoadingSteps step, AsyncOperation loadingTask)
        {
            while (loadingTask != null && !loadingTask.isDone)
            {
                LoadingData.Instance.UpdateLoading(step, loadingTask.progress);
                await Awaitable.NextFrameAsync();
            }
        }
    }
}
