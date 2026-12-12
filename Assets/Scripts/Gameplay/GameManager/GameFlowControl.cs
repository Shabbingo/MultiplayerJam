using System;
using System.Threading.Tasks;
using Unity.Collections;
using Unity.Entities;
using Unity.NetCode;
using UnityEngine;

namespace Unity.MP_FPS
{
    public partial class GameManager : MonoBehaviour
    {
        /// <summary>
        /// Safe return to main menu, can be called by the pause menu button.
        /// </summary>
        public void ReturnToMainMenuAsync() => ReturnToMainMenuAsync(false);

        internal void ReturnToMenuAfterDisconnect() => ReturnToMainMenuAsync(true);

        private bool m_ReturningToMainMenu;
        private bool m_Quitting;

        internal static void TraceLeave(string message) =>
            Debug.Log($"[LeaveGame] t={Time.realtimeSinceStartup:F2}s frame={Time.frameCount} {message}");

        private async void ReturnToMainMenuAsync(bool connectionLost)
        {
            TraceLeave($"Return requested. Remote disconnect={connectionLost}, returning={m_ReturningToMainMenu}, quitting={m_Quitting}, game state={GameSettings.Instance.GameState}.");
            if (m_ReturningToMainMenu || m_Quitting) return;
            m_ReturningToMainMenu = true;
            try
            {
                await ReturnToMainMenuInternalAsync(connectionLost);
            }
            catch (OperationCanceledException)
            {
                TraceLeave("Return canceled while waiting for Unity.");
            }
            catch (Exception exception)
            {
                TraceLeave($"Return failed: {exception.GetType().Name}: {exception.Message}");
                throw;
            }
            finally
            {
                m_ReturningToMainMenu = false;
            }
        }

        private async Task ReturnToMainMenuInternalAsync(bool connectionLost)
        {
            TraceLeave($"Active scene={UnityEngine.SceneManagement.SceneManager.GetActiveScene().name}, menu scene available={CanUseMainMenu}.");
            if (!CanUseMainMenu)
            {
                QuitAsync();
                return;
            }

            if (m_LoadingGameCancel != null)
            {
                TraceLeave($"Canceling match startup and waiting for it to finish. Task status={m_LoadingGame?.Status}.");
                m_LoadingGameCancel.Cancel();
                try
                {
                    await m_LoadingGame;
                }
                catch (OperationCanceledException)
                {
                    // Discarding this exception because we're the one asking for it.
                }
                TraceLeave("Match startup finished.");
            }

            LoadingData.Instance.UpdateLoading(LoadingData.LoadingSteps.UnloadingGame);
            GameSettings.Instance.GameState = GlobalGameState.Loading;

            GameSettings.Instance.IsPauseMenuOpen = false;
            RestoreMenuCamera();
            TraceLeave("Leaving gameplay screen shown. Starting world and scene cleanup.");
            await DisconnectAndUnloadWorlds(connectionLost);
            TraceLeave("World and scene cleanup finished.");

            if (connectionLost)
            {
                // The title screen and lobby live in MainMenu, which stays loaded.
                // They can render without reopening the gameplay map or creating a client world.
                GameSettings.Instance.MainMenuSceneLoaded = false;
                RestoreMenuCamera();
            }
            else
            {
                Start();
            }

            LoadingData.Instance.UpdateLoading(LoadingData.LoadingSteps.BackToMainMenu);
            GameSettings.Instance.MainMenuState = MainMenuState.MainMenuScreen;
            GameSettings.Instance.GameState = GlobalGameState.MainMenu;
            TraceLeave("Game state changed to MainMenu.");
        }

        /// <summary>
        /// Safe shutdown of the game. Saves everything that needs to be saved.
        /// </summary>
        public async void QuitAsync()
        {
            if (m_Quitting) return;
            m_Quitting = true;

            bool sentHostNotice = QueueHostClosedNotice();
            TraceLeave($"Quit requested. Host closure notice queued={sentHostNotice}.");
            if (sentHostNotice)
            {
                // Give the server a few network ticks to send the notice before shutdown.
                await Task.Delay(150);
            }
            await LeaveSessionAsync();

#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }

        static bool QueueHostClosedNotice()
        {
            foreach (var world in World.All)
            {
                if (!world.IsCreated || !world.IsServer()) continue;

                var manager = world.EntityManager;
                using var clients = manager.CreateEntityQuery(
                    ComponentType.ReadOnly<NetworkId>(), ComponentType.ReadOnly<NetworkStreamConnection>());
                if (clients.IsEmptyIgnoreFilter) continue;

                var rpc = manager.CreateEntity(typeof(ServerDisconnectNoticeRpc), typeof(SendRpcCommandRequest));
                manager.SetComponentData(rpc, new ServerDisconnectNoticeRpc
                {
                    Reason = new FixedString128Bytes(ConnectionSettings.HostClosedMessage)
                });
                return true;
            }

            return false;
        }

        async Task LeaveSessionAsync()
        {
            var session = GameConnection?.Session;
            GameConnection = null;
            if (session == null)
            {
                TraceLeave("Online session cleanup skipped. No session attached.");
                return;
            }

            session.RemovedFromSession -= OnSessionLeft;
            TraceLeave($"Online session cleanup started. Is host={session.IsHost}.");
            try
            {
                if (session.IsHost)
                    await session.AsHost().DeleteAsync();
                else
                    await session.LeaveAsync();
                TraceLeave("Online session cleanup finished.");
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[LeaveGame] Online session cleanup failed: {exception.GetType().Name}: {exception.Message}");
            }
        }

        void OnSessionLeft()
        {
            TraceLeave("Online service reported removal from the session.");
            var session = GameConnection?.Session;
            if (session != null)
                session.RemovedFromSession -= OnSessionLeft;
            GameConnection = null;
            // Preserve a more specific notice (kick, full server, duplicate name,
            // etc.) if the gameplay connection supplied one before the session event.
            if (string.IsNullOrWhiteSpace(ConnectionSettings.Instance.DisconnectMessage))
            {
                ConnectionSettings.Instance.ShowDisconnectMessage(ConnectionSettings.HostClosedMessage);
            }
            ReturnToMenuAfterDisconnect();
        }

        void RestoreMenuCamera()
        {
            var camera = MainCameraSingleton.Instance;
            if (camera == null)
            {
                TraceLeave($"Menu camera is missing. Detected displays={Display.displays.Length}.");
                return;
            }

            camera.enabled = true;
            TraceLeave($"Menu camera restored. Active={camera.isActiveAndEnabled}, target display={camera.targetDisplay}, detected displays={Display.displays.Length}.");
            if (camera.TryGetComponent<AudioListener>(out var listener))
                m_SoundSystem?.SetListenerTransform(listener.transform);
        }

        TaskCompletionSource<bool> m_TeardownFrameWait;
        int m_TeardownWaitRequestedFrame;

        Task WaitForTeardownFrame()
        {
            m_TeardownWaitRequestedFrame = Time.frameCount;
            m_TeardownFrameWait = new TaskCompletionSource<bool>();
            return m_TeardownFrameWait.Task;
        }

        void AdvanceTeardownFrame()
        {
            if (m_TeardownFrameWait == null || Time.frameCount == m_TeardownWaitRequestedFrame)
                return;

            var pending = m_TeardownFrameWait;
            m_TeardownFrameWait = null;
            pending.SetResult(true);
        }

        async Task DestroyGameSessionWorlds()
        {
            // Leave the ECS update before disposing. A next-frame wait also runs
            // when the Game View is hidden or no camera is rendering.
            TraceLeave("Waiting for GameManager.Update before disposing network worlds.");
            await WaitForTeardownFrame();
            TraceLeave("Next frame reached.");

            // Destroy netcode worlds:
            for (var i = World.All.Count - 1; i >= 0; i--)
            {
                var world = World.All[i];
                if (world.IsCreated && (world.IsServer() || world.IsClient()))
                {
                    string worldName = world.Name;
                    TraceLeave($"Disposing world {worldName}.");
                    if (ScriptBehaviourUpdateOrder.IsWorldInCurrentPlayerLoop(world))
                        ScriptBehaviourUpdateOrder.RemoveWorldFromCurrentPlayerLoop(world);
                    world.Dispose();
                    TraceLeave($"Disposed world {worldName}.");
                }
            }
        }

        private Task m_DisconnectAndUnloadTask;

        Task DisconnectAndUnloadWorlds(bool connectionLost = false)
        {
            // Relay/session callbacks and failed startup can request cleanup in the
            // same frame. All callers must await the same teardown operation.
            if (m_DisconnectAndUnloadTask != null)
                TraceLeave($"Waiting on existing teardown task. Status={m_DisconnectAndUnloadTask.Status}.");
            return m_DisconnectAndUnloadTask ??= DisconnectAndUnloadWorldsInternal(connectionLost);
        }

        async Task DisconnectAndUnloadWorldsInternal(bool connectionLost)
        {
            try
            {
                NetworkStreamReceiveSystem.DriverConstructor = null;
                ConnectionSettings.Instance.GameConnectionState = ConnectionState.State.Disconnected;

                bool requestedDisconnect = false;
                foreach (var world in World.All)
                {
                    if (!connectionLost && world.IsCreated && world.IsClient())
                    {
                        using var query = world.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<NetworkId>());
                        if (query.TryGetSingletonEntity<NetworkId>(out var networkId))
                        {
                            requestedDisconnect = true;
                            world.EntityManager.AddComponentData(networkId, new NetworkStreamRequestDisconnect());
                        }
                    }
                }

                if (requestedDisconnect)
                {
                    TraceLeave("Local disconnect queued. Waiting one frame for transport.");
                    await WaitForTeardownFrame();
                    TraceLeave("Transport frame wait finished.");
                }

                TraceLeave($"Dispatching online session cleanup. Awaited={!connectionLost}.");
                if (connectionLost)
                    _ = LeaveSessionAsync(); // A lost Relay session must not block local teardown.
                else
                    await LeaveSessionAsync();

                await DestroyGameSessionWorlds();

                if (GhostBridgeBootstrap.Instance != null)
                {
                    // Destroy all "Server" and "Client" GameObjects and all their children.
                    TraceLeave("Cleaning up multiplayer GameObjects and callbacks.");
                    GhostBridgeBootstrap.Instance.DestroyMultiplayerWorlds();
                }
                else
                {
                    // Fallback in case bootstrap instance is lost
                    TraceLeave("Cleaning up multiplayer callbacks without a GhostBridge bootstrap.");
                    GhostSingleton.InvokeAndClearStaticCallbacks();
                }

                TraceLeave("Multiplayer object cleanup finished. Starting arena unload.");
                await ScenesLoader.UnloadGameplayScenesAsync();
            }
            finally
            {
                m_DisconnectAndUnloadTask = null;
            }
        }
    }
}
