using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace SevenDaysSplitScreen
{
    public class SplitScreenMod : IModApi
    {
        private static bool _initialized = false;

        public void InitMod(Mod _modInstance)
        {
            if (_initialized) return;
            _initialized = true;

            try
            {
                string modFolder = _modInstance != null ? _modInstance.Path : "";
                SplitScreenState.LoadConfig(modFolder);
                SplitScreenSpawner.MigrateStraySaveFiles();

                var harmony = new Harmony("com.cazabvdev.7dtd.nativesplitscreen");
                harmony.PatchAll(Assembly.GetExecutingAssembly());

                GameObject host = new GameObject("NativeSplitScreenManager");
                UnityEngine.Object.DontDestroyOnLoad(host);
                host.AddComponent<SplitScreenManager>();

                Log.Out("[NativeSplitScreen] v" + SplitScreenState.ModVersion + " initialized successfully (1-window offline split-screen, 2-4 players).");
            }
            catch (Exception ex)
            {
                Log.Error("[NativeSplitScreen] Initialization failed: " + ex);
            }
        }
    }

    public class SplitScreenManager : MonoBehaviour
    {
        private float _chunkTimer = 0f;
        private float _deviceTimer = 0f;
        private bool _autoJoinPending = false;
        private float _autoJoinCountdown = 0f;
        private readonly int[] _autoJoinRetries = new int[SplitScreenState.MaxPlayers];
        private bool _wasWorldLoaded = false;
        private bool _hasEnteredReadyWorld = false;

        private void Awake()
        {
            Camera.onPreCull += SplitScreenViewports.OnUnityCameraPreCull;
        }

        private void OnDestroy()
        {
            Camera.onPreCull -= SplitScreenViewports.OnUnityCameraPreCull;
        }

        private void Update()
        {
            var gm = GameManager.Instance;
            var p1 = gm != null ? gm.myEntityPlayerLocal : null;

            // Keep secondary players alive even if Player 1 temporarily respawns after death;
            // only clean up when the world itself unloads.
            bool worldExists = gm != null
                && gm.World != null
                && p1 != null
                && !GameManager.IsDedicatedServer;

            if (!worldExists && _wasWorldLoaded)
            {
                OnExitedWorld();
                _hasEnteredReadyWorld = false;
            }
            _wasWorldLoaded = worldExists;

            bool p1LoadingOpen = p1 != null && p1.playerUI != null && (
                (p1.playerUI.nguiWindowManager != null && p1.playerUI.nguiWindowManager.IsShowing(EnumNGUIWindow.Loading)) ||
                (p1.playerUI.windowManager != null && (
                    p1.playerUI.windowManager.IsWindowOpen("progress") ||
                    p1.playerUI.windowManager.IsWindowOpen("loadingScreen")))
            );

            bool p1ReadyInWorld = worldExists
                && gm.gameStateManager != null
                && gm.gameStateManager.IsGameStarted()
                && p1.Spawned
                && !p1.bPlayingSpawnIn
                && !XUiC_ProgressWindow.IsWindowOpen()
                && !p1LoadingOpen;

            if (p1ReadyInWorld && !_hasEnteredReadyWorld)
            {
                _hasEnteredReadyWorld = true;
                OnEnteredWorld();
            }

            SplitScreenState.IsInWorld = _hasEnteredReadyWorld && worldExists;

            SplitScreenMenuUI.PollShortcuts();

            // Live hot-plug check every 0.5s
            _deviceTimer += Time.unscaledDeltaTime;
            if (_deviceTimer >= 0.5f)
            {
                _deviceTimer = 0f;
                SplitScreenInput.RefreshDeviceBindings(false);
            }

            if (!SplitScreenState.IsInWorld) return;

            // Deferred staggered auto-join ONLY once Player 1 is 100% spawned and out of loading screen
            if (_autoJoinPending && p1ReadyInWorld)
            {
                _autoJoinCountdown -= Time.unscaledDeltaTime;
                if (_autoJoinCountdown <= 0f)
                {
                    int target = Mathf.Clamp(SplitScreenState.TargetPlayerCount, 2, 4);
                    bool attemptedOne = false;
                    bool hasMoreToAttempt = false;
                    for (int s = 1; s < target; s++)
                    {
                        if (!SplitScreenSpawner.IsSlotActive(s) && _autoJoinRetries[s] < 8)
                        {
                            if (!attemptedOne)
                            {
                                _autoJoinRetries[s]++;
                                bool ok = SplitScreenSpawner.SpawnSecondaryPlayer(s);
                                attemptedOne = true;
                                if (!ok && _autoJoinRetries[s] < 8)
                                {
                                    hasMoreToAttempt = true;
                                }
                            }
                            else
                            {
                                hasMoreToAttempt = true;
                                break;
                            }
                        }
                    }
                    if (hasMoreToAttempt)
                    {
                        _autoJoinCountdown = 0.8f;
                    }
                    else
                    {
                        _autoJoinPending = false;
                    }
                }
            }

            // Drop-in detection on unassigned controllers (only after P1 finished loading)
            if (!SplitScreenState.MenuOpen && p1ReadyInWorld)
            {
                int dropInDevIdx = SplitScreenInput.PollDropInDeviceIndex();
                if (dropInDevIdx >= 0)
                {
                    int emptySlot = SplitScreenSpawner.FindFirstEmptySlot();
                    if (emptySlot > 0)
                    {
                        SplitScreenSpawner.SpawnSecondaryPlayer(emptySlot, dropInDevIdx);
                    }
                }
            }

            // Co-op downed / teammate revive & periodic chunk observer streaming
            if (SplitScreenState.ActivePlayerCount > 1)
            {
                SplitScreenSpawner.UpdateCoopRevive();

                _chunkTimer += Time.unscaledDeltaTime;
                if (_chunkTimer >= 0.5f)
                {
                    _chunkTimer = 0f;
                    SplitScreenSpawner.UpdateChunkObservers();
                    SplitScreenViewports.CheckResolutionChanged();
                }
            }
        }

        private void OnEnteredWorld()
        {
            SplitScreenSpawner.MigrateStraySaveFiles();
            SplitScreenInput.EnsurePrimaryRegistered();
            SplitScreenInput.RefreshDeviceBindings(true);
            SplitScreenMenuUI.TriggerDropInBanner(15f);

            // If Player 1 is at Level 1 with 0 crafted items and lost their starter kit in an earlier test death loop,
            // restore P1's starter items too so both P1 and P2 can immediately test separate toolbelts & inventories!
            if (GameManager.Instance != null && GameManager.Instance.myEntityPlayerLocal != null)
            {
                var p1 = GameManager.Instance.myEntityPlayerLocal;
                SplitScreenSpawner.EnsureStarterItemsIfFresh(p1, true, 0);
                try
                {
                    if (p1.inventory != null) p1.inventory.CallOnToolbeltChangedInternal();
                }
                catch { }
            }

            if (SplitScreenState.AutoJoinOnWorldLoad && SplitScreenState.TargetPlayerCount > 1)
            {
                for (int s = 0; s < _autoJoinRetries.Length; s++) _autoJoinRetries[s] = 0;
                _autoJoinPending = true;
                _autoJoinCountdown = 1.5f;
            }
        }

        private void OnExitedWorld()
        {
            _autoJoinPending = false;
            SplitScreenSpawner.CleanupAllSecondaryPlayers(false, true);
            SplitScreenInput.ClearAllSecondary();
            SplitScreenState.MenuOpen = false;
        }

        private void OnGUI()
        {
            SplitScreenSpawner.DrawCoopReviveGUI();
            SplitScreenMenuUI.DrawGUI();
        }
    }
}
