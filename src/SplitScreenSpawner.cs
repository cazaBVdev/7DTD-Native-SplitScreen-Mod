using System;
using System.Collections.Generic;
using System.IO;
using HarmonyLib;
using UnityEngine;

namespace SevenDaysSplitScreen
{
    public static class SplitScreenSpawner
    {
        private static readonly LocalPlayerUI[] SecondaryUIs = new LocalPlayerUI[SplitScreenState.MaxPlayers];
        private static readonly GameObject[] SecondaryUICamRoots = new GameObject[SplitScreenState.MaxPlayers];
        private static readonly EntityPlayerLocal[] SecondaryEntities = new EntityPlayerLocal[SplitScreenState.MaxPlayers];
        private static bool _isSpawning = false;
        private static bool _isCleaningUp = false;

        // Context-aware XUi player & UI pointers so XUiM_Player.GetPlayer(), GameManager.isAnyCursorWindowOpen(),
        // and PlayerInputManager.CurrentInputStyle resolve to the specific split-screen player currently updating!
        [ThreadStatic]
        public static EntityPlayer CurrentXUiPlayer;
        [ThreadStatic]
        public static LocalPlayerUI CurrentPlayerUI;
        [ThreadStatic]
        public static int PrimaryContextOverrideDepth;

        internal static EntityPlayerLocal _pendingLockRequester;
        internal static LocalPlayerUI _pendingLockRequesterUI;

        public static EntityPlayerLocal FindLocalPlayerById(int entityId)
        {
            if (entityId <= 0 || GameManager.Instance == null || GameManager.Instance.World == null) return null;
            var list = GameManager.Instance.World.GetLocalPlayers();
            if (list != null)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    var p = list[i];
                    if (p != null && p.entityId == entityId) return p;
                }
            }
            for (int s = 1; s < SplitScreenState.MaxPlayers; s++)
            {
                var sec = SecondaryEntities[s];
                if (sec != null && sec.entityId == entityId) return sec;
            }
            return null;
        }

        // Official 7DTD Multiplayer Server Per-Player Respawn Menu state (100% isolated inside each dead player's pane!)
        public enum MpRespawnChoice
        {
            OnBedroll = 0,
            NearBackpack = 1,
            NearTeammate = 2,
            RandomSafePoint = 3
        }

        private static readonly float[] _downedTimestamps = new float[SplitScreenState.MaxPlayers];
        private static readonly bool[] _respawnMenuOpen = new bool[SplitScreenState.MaxPlayers];
        private static readonly int[] _respawnSelectedIdx = new int[SplitScreenState.MaxPlayers];
        private static readonly float[] _respawnNavCooldown = new float[SplitScreenState.MaxPlayers];
        private static readonly float[] _spawnProtectionUntil = new float[SplitScreenState.MaxPlayers];
        private static Texture2D _reviveBgTex;
        private static Texture2D _reviveSelTex;
        private static Texture2D _reviveBtnTex;
        internal static LocalPlayerUI _optionsSourceUI;

        public static void ClearAllPlayerScreenEffects(EntityPlayerLocal player)
        {
            if (player == null) return;
            player.bPlayingSpawnIn = false;
            player.spawnInIntensity = 0f;
            player.dyingEffectCur = 0f;
            player.dyingEffectLast = 0f;
            player.dyingEffectHealthLast = player.Health;
            try
            {
                player.ClearScreenEffects();
            }
            catch { }
            try
            {
                var sem = player.ScreenEffectManager;
                if (sem != null)
                {
                    // EntityPlayerLocal.Awake sets "VibrantDeSat" = 1f (100% black & white) which never clears
                    // when bPlayingSpawnIn = false unless explicitly disabled here!
                    sem.SetScreenEffect("VibrantDeSat", 0f, 0f);
                    sem.SetScreenEffect("Dying", 0f, 0f);
                    sem.SetScreenEffect("Dead", 0f, 0f);
                    sem.DisableScreenEffects();
                    if (sem.activeEffects != null)
                    {
                        sem.activeEffects.Clear();
                    }
                }
            }
            catch { }
        }

        public static PersistentPlayerData EnsurePersistentPlayerDataForEntity(PersistentPlayerList ppl, EntityPlayerLocal player, int slotIndex)
        {
            if (ppl == null || player == null || player.entityId <= 0) return null;
            try
            {
                var uid = new Platform.Local.UserIdentifierLocal("SplitScreen_P" + (slotIndex + 1));
                var ppd = ppl.GetPlayerData(uid) ?? ppl.CreatePlayerData(uid, uid, "J" + (slotIndex + 1), Platform.EPlayGroup.Standalone);
                if (ppd != null)
                {
                    ppd.EntityId = player.entityId;
                    ppd.Position = new Vector3i(player.GetPosition());
                    ppl.MapPlayer(ppd);
                    if (ppl.EntityToPlayerMap != null) ppl.EntityToPlayerMap[player.entityId] = ppd;
                    if (ppl.PlayerToEntityMap != null) ppl.PlayerToEntityMap[uid] = player.entityId;

                    var gm = GameManager.Instance;
                    var p1 = (gm != null && gm.World != null) ? (gm.myEntityPlayerLocal ?? gm.World.GetPrimaryPlayer()) : null;
                    if (p1 != null && p1 != player && ppl.Allies != null && ppl.EntityToPlayerMap != null
                        && ppl.EntityToPlayerMap.TryGetValue(p1.entityId, out var p1Ppd) && p1Ppd != null && p1Ppd != ppd && p1Ppd.PrimaryId != null)
                    {
                        ppl.Allies.ApplyTransition(p1Ppd.PrimaryId, uid, true);
                        ppl.Allies.ApplyTransition(uid, p1Ppd.PrimaryId, true);
                    }
                }
                return ppd;
            }
            catch (Exception ex)
            {
                Log.Warning("[NativeSplitScreen] EnsurePersistentPlayerDataForEntity warning: " + ex.Message);
                return null;
            }
        }

        public static void InitializeFirstPersonArmsImmediate(EntityPlayerLocal player)
        {
            if (player == null) return;
            try
            {
                if (player.inventory != null)
                {
                    player.inventory.SetHoldingItemIdx(player.inventory.holdingItemIdx);
                    player.inventory.CallOnToolbeltChangedInternal();
                }
                player.ShowHoldingItemLayer(true);
                player.OnAvatarRebuilt();
                player.OnHoldingItemChanged();

                var alpc = player.emodel != null ? player.emodel.avatarController as AvatarLocalPlayerController : null;
                if (alpc != null && alpc.FPSArms != null && player.bFirstPersonView)
                {
                    alpc.FPSArms.State = BodyAnimator.EnumState.Visible;
                    if (alpc.FPSArms.Animator != null)
                    {
                        alpc.FPSArms.Animator.enabled = true;
                        alpc.FPSArms.Animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                    }
                }
                SplitScreenViewports.InvalidateRigCache();
            }
            catch { }
        }

        public static bool IsOfflineSplitScreen()
        {
            if (SplitScreenState.ActivePlayerCount <= 1) return false;
            var cm = SingletonMonoBehaviour<ConnectionManager>.Instance;
            return cm == null || cm.ClientCount() == 0;
        }

        public static bool IsSlotActive(int slotIndex)
        {
            if (slotIndex == 0)
            {
                return GameManager.Instance != null
                    && GameManager.Instance.World != null
                    && GameManager.Instance.myEntityPlayerLocal != null;
            }
            if (slotIndex < 0 || slotIndex >= SplitScreenState.MaxPlayers) return false;
            return SecondaryEntities[slotIndex] != null && SecondaryUIs[slotIndex] != null;
        }

        public static int RecountActivePlayers()
        {
            int count = 1;
            for (int s = 1; s < SplitScreenState.MaxPlayers; s++)
            {
                if (SecondaryEntities[s] != null) count++;
            }
            SplitScreenState.ActivePlayerCount = count;
            return count;
        }

        public static int FindFirstEmptySlot()
        {
            for (int s = 1; s < SplitScreenState.MaxPlayers; s++)
            {
                if (SecondaryEntities[s] == null) return s;
            }
            return -1;
        }

        private static string GetSecondarySaveKey(int slotIndex)
        {
            return "SplitScreen_P" + (slotIndex + 1);
        }

        private static string GetPlayerDataDirectory()
        {
            // Store secondary player saves in a dedicated folder OUTSIDE <SaveGameDir>\Player\
            // so 7DTD's PersistentPlayerList never logs an ERR about missing nativeid metadata!
            try
            {
                string saveDir = GameIO.GetSaveGameDir();
                if (!string.IsNullOrEmpty(saveDir))
                    return Path.Combine(saveDir, "SplitScreenPlayers");
            }
            catch { }

            return "";
        }

        public static void MigrateStraySaveFiles()
        {
            try
            {
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                if (string.IsNullOrEmpty(appData)) return;
                string savesRoot = Path.Combine(appData, "7DaysToDie", "Saves");
                if (!Directory.Exists(savesRoot)) return;

                string[] strayFiles = Directory.GetFiles(savesRoot, "SplitScreen_P*.ttp*", SearchOption.AllDirectories);
                for (int i = 0; i < strayFiles.Length; i++)
                {
                    string src = strayFiles[i];
                    string dir = Path.GetDirectoryName(src);
                    if (string.IsNullOrEmpty(dir)) continue;

                    if (string.Equals(Path.GetFileName(dir), "Player", StringComparison.OrdinalIgnoreCase))
                    {
                        string saveRoot = Path.GetDirectoryName(dir);
                        string targetDir = Path.Combine(saveRoot, "SplitScreenPlayers");
                        if (!Directory.Exists(targetDir)) Directory.CreateDirectory(targetDir);

                        string fileName = Path.GetFileName(src);
                        if (fileName.EndsWith(".ttp", StringComparison.OrdinalIgnoreCase))
                        {
                            string dst = Path.Combine(targetDir, fileName);
                            if (!File.Exists(dst))
                            {
                                File.Move(src, dst);
                                Log.Out("[NativeSplitScreen] Migrated stray save -> " + dst);
                            }
                            else
                            {
                                File.Delete(src);
                            }
                        }
                        else
                        {
                            // Remove .ttp.meta / .ttp.bak leftovers from Player\
                            File.Delete(src);
                            Log.Out("[NativeSplitScreen] Removed stray metadata from Player folder: " + src);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warning("[NativeSplitScreen] MigrateStraySaveFiles warning: " + ex.Message);
            }
        }

        public static bool SpawnSecondaryPlayer(int slotIndex, int explicitDeviceIndex = -1)
        {
            if (_isSpawning || slotIndex <= 0 || slotIndex >= SplitScreenState.MaxPlayers) return false;
            if (SecondaryEntities[slotIndex] != null) return true;

            if (GameManager.Instance == null || GameManager.Instance.World == null)
            {
                Log.Warning("[NativeSplitScreen] Cannot spawn P" + (slotIndex + 1) + ": no active world.");
                return false;
            }
            if (LocalPlayerUI.primaryUI == null || LocalPlayerUI.mCleanCopy == null)
            {
                Log.Warning("[NativeSplitScreen] Cannot spawn P" + (slotIndex + 1) + ": primaryUI or mCleanCopy is null.");
                return false;
            }

            World world = GameManager.Instance.World;
            EntityPlayerLocal p1 = GameManager.Instance.myEntityPlayerLocal ?? world.GetPrimaryPlayer();
            if (p1 == null)
            {
                Log.Warning("[NativeSplitScreen] Cannot spawn P" + (slotIndex + 1) + ": primary player not ready yet.");
                return false;
            }

            // CRITICAL: Never spawn secondary players while Player 1 is still on the loading screen
            // ("Creando el jugador..."). Setting p1.Spawned = true early aborts PlayerMoveController.updateRespawn()
            // before it closes Player 1's loading screen and triggers an Origin ray-fail loop!
            bool p1Loading = p1.playerUI != null && (
                (p1.playerUI.nguiWindowManager != null && p1.playerUI.nguiWindowManager.IsShowing(EnumNGUIWindow.Loading)) ||
                (p1.playerUI.windowManager != null && (
                    p1.playerUI.windowManager.IsWindowOpen("progress") ||
                    p1.playerUI.windowManager.IsWindowOpen("loadingScreen")))
            );
            if (!p1.Spawned
                || p1.bPlayingSpawnIn
                || GameManager.Instance.gameStateManager == null
                || !GameManager.Instance.gameStateManager.IsGameStarted()
                || XUiC_ProgressWindow.IsWindowOpen()
                || p1Loading)
            {
                Log.Out("[NativeSplitScreen] Deferring P" + (slotIndex + 1) + " spawn until Player 1 finishes loading screen.");
                return false;
            }

            PlayerMoveController p1Move = PlayerMoveController.Instance;
            _isSpawning = true;

            LocalPlayerUI newUI = null;
            GameObject camObj = null;
            EntityPlayerLocal secPlayer = null;
            int allocatedEntityId = -1;

            try
            {
                if (explicitDeviceIndex >= 0)
                {
                    SplitScreenState.SlotConfigs[slotIndex].AssignedDeviceIndex = explicitDeviceIndex;
                    SplitScreenState.SaveConfig();
                }

                // 1. Pre-create & lock dedicated input for this player slot
                SplitScreenInput.EnsurePrimaryRegistered();
                SplitScreenInput.GetOrCreateSecondarySlotInput(slotIndex);

                // 2. Create a DEDICATED Camera + UICamera parent under UIRoot so this player's
                // HUD, health bars, toolbelt, compass, and backpack render into their OWN viewport!
                Camera p1UiCam = LocalPlayerUI.primaryUI.camera;
                UICamera p1NgCam = LocalPlayerUI.primaryUI.uiCamera;
                if (p1UiCam == null)
                {
                    throw new Exception("Primary LocalPlayerUI has no parent Camera.");
                }
                Transform uiRoot = p1UiCam.transform.parent;

                int nextCount = RecountActivePlayers() + 1;
                Rect vp = SplitScreenViewports.GetViewport(slotIndex, nextCount, SplitScreenState.Layout);

                camObj = new GameObject("SplitScreen_UICamera_P" + (slotIndex + 1));
                camObj.layer = p1UiCam.gameObject.layer;
                camObj.transform.SetParent(uiRoot, false);

                Camera secCam = camObj.AddComponent<Camera>();
                secCam.CopyFrom(p1UiCam);
                // CRITICAL: Camera.CopyFrom(p1UiCam) overwrites camObj.transform.position with p1UiCam's (0,0,0)!
                // Set camObj's +250m world offset AFTER CopyFrom so secondary & primary UI cameras NEVER overlap!
                camObj.transform.position = p1UiCam.transform.position + new Vector3(slotIndex * 250f, 0f, 0f);
                camObj.transform.localRotation = p1UiCam.transform.localRotation;
                camObj.transform.localScale = p1UiCam.transform.localScale;
                secCam.clearFlags = CameraClearFlags.Depth;
                secCam.rect = vp;
                secCam.depth = p1UiCam.depth + slotIndex * 0.05f;

                UICamera secNgCam = camObj.AddComponent<UICamera>();
                if (p1NgCam != null)
                {
                    secNgCam.eventType = p1NgCam.eventType;
                    secNgCam.eventsGoToColliders = p1NgCam.eventsGoToColliders;
                    secNgCam.eventReceiverMask = p1NgCam.eventReceiverMask;
                    secNgCam.processEventsIn = p1NgCam.processEventsIn;
                }
                // Enable ProcessMouse on secondary UICamera so our isolated SoftCursor + GUIActions drives hover/clicks
                secNgCam.useMouse = true;
                secNgCam.useTouch = false;
                secNgCam.useKeyboard = false;
                secNgCam.useController = false;
                secNgCam.allowMultiTouch = false;

                // Clone full LocalPlayerUI from mCleanCopy and parent it to the dedicated camObj!
                GameObject uiObj = UnityEngine.Object.Instantiate(
                    LocalPlayerUI.mCleanCopy.gameObject,
                    camObj.transform,
                    false);

                uiObj.transform.localPosition = Vector3.zero;
                uiObj.transform.localRotation = Quaternion.identity;
                uiObj.transform.localScale = Vector3.one;
                uiObj.name = "GUI(SplitScreen_P" + (slotIndex + 1) + ")";

                MainMenuMono mm = uiObj.GetComponent<MainMenuMono>();
                if (mm != null) UnityEngine.Object.Destroy(mm);

                AudioListener[] uiListeners = uiObj.GetComponentsInChildren<AudioListener>(true);
                for (int i = 0; i < uiListeners.Length; i++)
                {
                    uiListeners[i].enabled = false;
                }

                newUI = uiObj.GetComponent<LocalPlayerUI>();
                newUI.mIsPrimaryUI = false;
                newUI.mIsCleanCopy = false;
                newUI.mCamera = secCam;
                newUI.mUICamera = secNgCam;

                LocalPlayerCamera uiLpc = LocalPlayerCamera.AddToCamera(secCam, LocalPlayerCamera.CameraType.UI);
                // CRITICAL: vanilla AddToCamera skips Init() when camType == CameraType.UI, leaving uiLpc.camera null!
                uiLpc.Init(LocalPlayerCamera.CameraType.UI);
                uiLpc.SetUI(newUI);

                // Register UI & dedicated UICamera BEFORE SetActive(true) so Awake/Start see this player's input
                SplitScreenInput.RegisterUI(slotIndex, newUI);
                SplitScreenInput.RefreshDeviceBindings(true);

                uiObj.SetActive(true);
                newUI.mIsPrimaryUI = false;
                newUI.mIsCleanCopy = false;
                newUI.mCamera = secCam;
                newUI.mUICamera = secNgCam;
                SplitScreenInput.RegisterUI(slotIndex, newUI);

                newUI.nguiWindowManager.Show(EnumNGUIWindow.Loading, false);
                newUI.nguiWindowManager.Show(EnumNGUIWindow.MainMenuBackground, false);
                newUI.nguiWindowManager.Show(EnumNGUIWindow.InGameHUD, true);
                GameManager.Instance.AddWindows(newUI.windowManager);

                // CRITICAL: create SoftCursor BEFORE XUi.Instantiate / xui.Load because XUiView.set_IsVisible
                // accesses xui.playerUI.CursorController.navigationTarget during XML parsing!
                newUI.SetupMenuSoftCursor();

                // Step A (BEFORE EntityFactory.CreateEntity!): instantiate & load XUi so that
                // EntityPlayer.Awake -> EffectManager.GetValue sees a valid newUI.xui!
                // Do NOT open any HUD windows yet until secPlayer is spawned and SetDataConnections() runs.
                if (newUI.mXUi == null)
                {
                    XUi.SetXmlsForUi(false);
                    XUi xui = XUi.Instantiate(newUI);
                    if (xui != null)
                    {
                        xui.transform.localPosition = Vector3.zero;
                        xui.transform.localRotation = Quaternion.identity;
                        xui.transform.localScale = Vector3.one;
                        newUI.mXUi = xui;
                        xui.Load(null, false);
                    }
                }

                // Re-target every UIAnchor & UIRect under camObj to the dedicated secondary Camera
                BindAllAnchorsToOwnCamera(newUI);
                LocalPlayerUI.PrepareUIForSplitScreen(camObj.transform);
                UIRect[] uiRects = camObj.GetComponentsInChildren<UIRect>(true);
                for (int i = 0; i < uiRects.Length; i++)
                {
                    if (uiRects[i] != null) uiRects[i].UpdateAnchors();
                }

                LocalPlayerUI.QueueUIForNewPlayerEntity(newUI);

                // 3. Load saved PlayerDataFile from dedicated SplitScreenPlayers folder if present
                string saveDir = GetPlayerDataDirectory();
                string saveKey = GetSecondarySaveKey(slotIndex);
                PlayerDataFile pdf = new PlayerDataFile();
                bool hasSave = false;
                if (!string.IsNullOrEmpty(saveDir))
                {
                    string ttpPath = Path.Combine(saveDir, saveKey + ".ttp");
                    if (File.Exists(ttpPath))
                    {
                        pdf.Load(saveDir, saveKey);
                        hasSave = pdf.bLoaded;
                    }
                }

                // 4. Allocate unique entity ID & build EntityCreationData
                int entityId = EntityFactory.nextEntityID++;
                while (world.Entities != null && world.Entities.dict.ContainsKey(entityId))
                {
                    entityId = EntityFactory.nextEntityID++;
                }
                allocatedEntityId = entityId;

                PlayerProfile profile = PlayerProfile.LoadLocalProfile();
                int eClass = hasSave && pdf.ecd.entityClass != 0
                    ? pdf.ecd.entityClass
                    : EntityClass.FromString(profile != null && !profile.IsMale ? "playerFemale" : "playerMale");
                if (eClass == 0) eClass = p1.entityClass;

                Vector3 right = p1.transform != null ? p1.transform.right : Vector3.right;
                Vector3 spawnOffset = right * (2.2f * slotIndex) + new Vector3(0f, 0.35f, 0f);
                Vector3 spawnPos = p1.GetPosition() + spawnOffset;
                if (hasSave && !SplitScreenState.SpawnNearP1 && pdf.ecd.pos.y > 1f)
                {
                    spawnPos = pdf.ecd.pos;
                }
                // Ensure spawnPos is safely above terrain height so secondary player never clips under a slope
                try
                {
                    float groundY = world.GetHeightAt(spawnPos.x, spawnPos.z);
                    if (groundY > 1f && spawnPos.y < groundY + 0.85f)
                    {
                        spawnPos.y = groundY + 1.15f;
                    }
                }
                catch { }

                EntityCreationData ecd = new EntityCreationData
                {
                    entityClass = eClass,
                    id = entityId,
                    belongsPlayerId = entityId, // CRITICAL: makes EntityFactory treat entity as local player
                    pos = spawnPos,
                    rot = p1.rotation,
                    entityName = "J" + (slotIndex + 1),
                    playerProfile = profile,
                    teamNumber = p1.TeamNumber
                };

                // 5. Create EntityPlayerLocal FIRST (before instantiating XUi, matching GameManager.PlayerId!)
                Entity created = EntityFactory.CreateEntity(ecd);
                secPlayer = created as EntityPlayerLocal;
                if (secPlayer == null)
                {
                    throw new Exception("EntityFactory.CreateEntity did not return an EntityPlayerLocal.");
                }

                SplitScreenInput.RegisterEntity(slotIndex, secPlayer, newUI);

                // Ensure UI <-> Entity link is fully established
                if (secPlayer.playerUI == null) secPlayer.playerUI = newUI;
                newUI.entityPlayer = secPlayer;
                LocalPlayerUI.DispatchNewPlayerForUI(secPlayer);

                // Rebind LocalPlayerCamera instances under secondary player
                LocalPlayerCamera[] lpCams = secPlayer.GetComponentsInChildren<LocalPlayerCamera>(true);
                for (int i = 0; i < lpCams.Length; i++)
                {
                    lpCams[i].SetUI(newUI);
                }
                newUI.UpdateChildCameraIndices();

                // Disable duplicate AudioListeners so only Player 1 captures audio
                AudioListener[] entListeners = secPlayer.GetComponentsInChildren<AudioListener>(true);
                for (int i = 0; i < entListeners.Length; i++)
                {
                    entListeners[i].enabled = false;
                }

                // 6. Spawn into world & register in local players list
                world.SpawnEntityInWorld(secPlayer);
                world.AddLocalPlayer(secPlayer);

                // Attach ChunkObserver with balanced radius (3..5) so separating kilometers apart doesn't overload VRAM/CPU,
                // and share Player 1's mapDatabase so opening the Map tab on P2-P4 never throws NullReferenceException!
                int baseView = GamePrefs.GetInt(EnumGamePrefs.OptionsGfxViewDistance);
                int viewDim = Mathf.Clamp(baseView - 2, 3, 5);
                secPlayer.ChunkObserver = world.m_ChunkManager.AddChunkObserver(
                    secPlayer.GetPosition(), true, viewDim, secPlayer.entityId);
                if (secPlayer.ChunkObserver != null && p1.ChunkObserver != null && secPlayer.ChunkObserver.mapDatabase == null)
                {
                    secPlayer.ChunkObserver.mapDatabase = p1.ChunkObserver.mapDatabase;
                }

                // 7. Apply saved player inventory/stats OR fresh alive state
                // IMPORTANT: Do NOT call secPlayer.Respawn() here because vanilla PlayerMoveController.Respawn
                // hardcodes world.GetPrimaryPlayer().Spawned = false, freezing Player 1!
                if (hasSave)
                {
                    try
                    {
                        pdf.ToPlayer(secPlayer, StreamModeRead.Persistency);
                    }
                    catch (Exception ex)
                    {
                        Log.Warning("[NativeSplitScreen] Failed applying PlayerDataFile for P" + (slotIndex + 1) + ": " + ex.Message);
                    }
                    // CRITICAL: PlayerDataFile.ToPlayer overwrites entityId with the old saved entityId and clears entityName,
                    // breaking world.Entities.dict[secPlayer.entityId] (ragdoll death animations, loot, respawn)! Restore both:
                    secPlayer.entityId = allocatedEntityId;
                    secPlayer.belongsPlayerId = allocatedEntityId;
                    secPlayer.SetEntityName("J" + (slotIndex + 1));
                }

                secPlayer.SetAlive();
                secPlayer.bIntroAnimActive = false;
                secPlayer.SetControllable(true);
                secPlayer.Spawned = true;
                secPlayer.wasSpawned = true;
                ClearAllPlayerScreenEffects(secPlayer);

                try
                {
                    secPlayer.SetFirstPersonView(true, false);
                }
                catch { }

                // Apply identical post-processing & graphics profile as Player 1 so all screens look identical & crisp!
                try
                {
                    if (secPlayer.renderManager != null)
                    {
                        secPlayer.renderManager.ApplyCameraOptions();
                    }
                }
                catch { }

                // Ensure vp_FPController is synced to the exact spawn position (safe null checks)
                var fp = secPlayer.vp_FPController;
                if (fp != null)
                {
                    fp.SetPosition(spawnPos - Origin.position);
                    fp.Stop();
                }

                // Give brand-new secondary players (or empty legacy v1.1 saves at Level 1 / 0 deaths) their starter loadout!
                EnsureStarterItemsIfFresh(secPlayer, hasSave, slotIndex);
                InitializeFirstPersonArmsImmediate(secPlayer);
                EnsurePersistentPlayerDataForEntity(GameManager.Instance.persistentPlayers, secPlayer, slotIndex);

                // 8. Step C (AFTER secPlayer & inventory exist): strictly bind XUi PlayerInventory & PlayerEquipment
                // to secPlayer (never Player 1!) BEFORE OnHUD opens toolbelt/backpack!
                if (newUI.mXUi != null)
                {
                    newUI.mXUi.PlayerInventory = new XUiM_PlayerInventory(newUI.mXUi, secPlayer);
                    newUI.mXUi.PlayerEquipment = new XUiM_PlayerEquipment(newUI.mXUi, secPlayer);
                    newUI.mXUi.SetDataConnections();
                    newUI.mXUi.SetCraftingData(hasSave && pdf.craftingData != null ? pdf.craftingData : new CraftingData());
                }
                try
                {
                    if (secPlayer.inventory != null)
                    {
                        secPlayer.inventory.CallOnToolbeltChangedInternal();
                    }
                }
                catch { }

                BindAllAnchorsToOwnCamera(newUI);
                if (p1.playerUI != null)
                {
                    BindAllAnchorsToOwnCamera(p1.playerUI);
                }
                if (LocalPlayerUI.primaryUI != null)
                {
                    BindAllAnchorsToOwnCamera(LocalPlayerUI.primaryUI);
                }

                // Re-enable HUD cleanly and ensure no cloned loading/progress screens remain open
                if (newUI.nguiWindowManager != null)
                {
                    newUI.nguiWindowManager.Show(EnumNGUIWindow.Loading, false);
                    newUI.nguiWindowManager.Show(EnumNGUIWindow.MainMenuBackground, false);
                    newUI.nguiWindowManager.Show(EnumNGUIWindow.InGameHUD, true);
                }
                if (newUI.windowManager != null)
                {
                    newUI.windowManager.Close("progress");
                    newUI.windowManager.Close("loadingScreen");
                    newUI.windowManager.ReEnableHUD();
                }

                // Ensure Player 1 remains spawned, controllable, and with HUD active
                p1.Spawned = true;
                p1.bIntroAnimActive = false;
                p1.SetControllable(true);
                if (p1.playerUI != null)
                {
                    if (p1.playerUI.nguiWindowManager != null)
                        p1.playerUI.nguiWindowManager.Show(EnumNGUIWindow.InGameHUD, true);
                    if (p1.playerUI.windowManager != null)
                        p1.playerUI.windowManager.ReEnableHUD();
                }

                SecondaryUIs[slotIndex] = newUI;
                SecondaryUICamRoots[slotIndex] = camObj;
                SecondaryEntities[slotIndex] = secPlayer;

                // 9. Immediately restore Player 1 singletons so world logic/host saves stay intact
                GameManager.Instance.myEntityPlayerLocal = p1;
                world.m_LocalPlayerEntity = p1;
                if (p1Move != null) PlayerMoveController.Instance = p1Move;

                // 10. Refresh counts, device isolation, and viewports
                RecountActivePlayers();
                SplitScreenInput.RefreshDeviceBindings(true);
                SplitScreenViewports.RefreshAllViewportsAndUIs();

                if (SplitScreenState.PerformancePreset)
                {
                    SplitScreenState.ApplyPerformancePreset(true);
                }

                Log.Out("[NativeSplitScreen] Spawned Player " + (slotIndex + 1) + " (entityId=" + secPlayer.entityId + ", active=" + SplitScreenState.ActivePlayerCount + ")");
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("[NativeSplitScreen] Error spawning Player " + (slotIndex + 1) + ": " + ex);
                // Clean up partial artifacts on failure
                try
                {
                    if (secPlayer != null)
                    {
                        if (secPlayer.ChunkObserver != null && world.m_ChunkManager != null)
                            world.m_ChunkManager.RemoveChunkObserver(secPlayer.ChunkObserver);
                        world.RemoveLocalPlayer(secPlayer);
                        world.RemoveEntity(secPlayer.entityId, EnumRemoveEntityReason.Unloaded);
                    }
                    else if (allocatedEntityId > 0)
                    {
                        // Destroy any half-constructed orphan EntityPlayerLocal left by a failed CreateEntity()
                        var allLocalPlayers = UnityEngine.Object.FindObjectsByType<EntityPlayerLocal>(FindObjectsSortMode.None);
                        for (int i = 0; i < allLocalPlayers.Length; i++)
                        {
                            var cand = allLocalPlayers[i];
                            if (cand == null || cand == p1) continue;
                            bool isTracked = false;
                            for (int s = 1; s < SplitScreenState.MaxPlayers; s++)
                            {
                                if (SecondaryEntities[s] == cand) { isTracked = true; break; }
                            }
                            if (!isTracked && (cand.entityId == allocatedEntityId || cand.entityId == 0))
                            {
                                world.RemoveLocalPlayer(cand);
                                UnityEngine.Object.DestroyImmediate(cand.gameObject);
                            }
                        }
                    }
                    if (newUI != null)
                    {
                        LocalPlayerUI.playerUIs.Remove(newUI);
                        UnityEngine.Object.Destroy(newUI.gameObject);
                    }
                    if (camObj != null)
                    {
                        UnityEngine.Object.Destroy(camObj);
                    }
                    SplitScreenInput.UnregisterSlot(slotIndex);
                    GameManager.Instance.myEntityPlayerLocal = p1;
                    world.m_LocalPlayerEntity = p1;
                    if (p1Move != null) PlayerMoveController.Instance = p1Move;
                }
                catch { }
                return false;
            }
            finally
            {
                _isSpawning = false;
            }
        }

        private static bool IsToolbeltAndBackpackEmpty(EntityPlayerLocal player)
        {
            if (player == null) return true;
            if (player.inventory != null)
            {
                int count = player.inventory.SlotCount;
                for (int i = 0; i < count; i++)
                {
                    ItemStack st = player.inventory.GetItem(i);
                    if (st != null && !st.IsEmpty() && st.itemValue != null && st.itemValue.type > 0)
                        return false;
                }
            }
            if (player.bag != null && player.bag.GetUsedSlotCount() > 0)
            {
                return false;
            }
            return true;
        }

        public static void EnsureStarterItemsIfFresh(EntityPlayerLocal player, bool hadSave, int slotIndex)
        {
            if (player == null) return;
            try
            {
                bool completelyEmpty = IsToolbeltAndBackpackEmpty(player);
                bool isLegacyEmptySave = hadSave
                    && completelyEmpty
                    && (player.Progression == null || player.Progression.Level <= 1)
                    && player.totalItemsCrafted == 0;

                if (!hadSave || isLegacyEmptySave)
                {
                    if (player.itemsOnEnterGame != null && player.itemsOnEnterGame.Count > 0 && player.inventory != null)
                    {
                        for (int i = 0; i < player.itemsOnEnterGame.Count; i++)
                        {
                            ItemStack src = player.itemsOnEnterGame[i];
                            if (src == null || src.IsEmpty()) continue;
                            ItemStack clone = src.Clone();
                            ItemClass forId = ItemClass.GetForId(clone.itemValue.type);
                            if (forId != null)
                            {
                                clone.itemValue.Meta = forId.GetInitialMetadata(clone.itemValue);
                            }
                            player.inventory.SetItem(i, clone);
                        }
                        player.inventory.SetHoldingItemIdx(0);
                    }
                    else
                    {
                        player.SetupStartingItems();
                    }
                    Log.Out("[NativeSplitScreen] Granted starter items to Player " + (slotIndex + 1));
                }
            }
            catch (Exception ex)
            {
                Log.Warning("[NativeSplitScreen] EnsureStarterItemsIfFresh warning for P" + (slotIndex + 1) + ": " + ex.Message);
            }
        }

        public static void BindAllAnchorsToOwnCamera(LocalPlayerUI ui)
        {
            if (ui == null || ui.camera == null || ui.mIsCleanCopy) return;
            Camera ownCam = ui.camera;
            Transform root = ownCam.transform;

            // Update NGUI UIRect anchors under this camera hierarchy first
            LocalPlayerUI.PrepareUIForSplitScreen(root);

            UIAnchor[] anchors = root.GetComponentsInChildren<UIAnchor>(true);
            for (int i = 0; i < anchors.Length; i++)
            {
                UIAnchor a = anchors[i];
                if (a == null) continue;
                LocalPlayerUI owner = a.GetComponentInParent<LocalPlayerUI>();
                if (owner != null && owner.mIsCleanCopy) continue;
                if (owner != null && owner != ui) continue;

                // CRITICAL: UIAnchor.Update() COMPLETELY IGNORES uiCamera.pixelRect whenever container != null
                // and points to an unclipped UIPanel (forcing full-screen 1920x1080 around (0,0,0)!).
                // Clearing container & widgetContainer forces UIAnchor to anchor strictly to ownCam.pixelRect!
                a.uiCamera = ownCam;
                a.container = null;
                a.runOnlyOnce = false;
                if (!a.enabled) a.enabled = true;
                a.SendMessage("Update", SendMessageOptions.DontRequireReceiver);
            }
        }

        // ==================== OFFICIAL 7DTD MULTIPLAYER SERVER PER-PLAYER RESPAWN MENU ====================

        public static bool HasSpawnProtection(EntityPlayerLocal player)
        {
            if (player == null || SplitScreenState.ActivePlayerCount <= 1) return false;
            int slotIdx = SplitScreenInput.GetSlotIndexForEntity(player);
            if (slotIdx < 0 || slotIdx >= SplitScreenState.MaxPlayers) return false;
            return Time.unscaledTime < _spawnProtectionUntil[slotIdx];
        }

        private static bool PlayerHasBedroll(EntityPlayerLocal player)
        {
            if (player == null) return false;
            try
            {
                SpawnPosition bed = player.GetSpawnPoint();
                return !bed.IsUndef() && bed.position.y > 1f;
            }
            catch { return false; }
        }

        private static bool PlayerHasDroppedBackpack(EntityPlayerLocal player)
        {
            if (player == null) return false;
            try
            {
                Vector3i bp = player.GetLastDroppedBackpackPosition();
                return bp != Vector3i.zero && bp.y > 0;
            }
            catch { return false; }
        }

        private static bool AnyLivingTeammateExists(EntityPlayerLocal deadPlayer)
        {
            if (GameManager.Instance == null || GameManager.Instance.World == null) return false;
            var locals = GameManager.Instance.World.GetLocalPlayers();
            if (locals == null) return false;
            for (int i = 0; i < locals.Count; i++)
            {
                var mate = locals[i];
                if (mate != null && mate != deadPlayer && mate.IsAlive()) return true;
            }
            return false;
        }

        private static List<MpRespawnChoice> GetAvailableRespawnChoices(EntityPlayerLocal player)
        {
            var list = new List<MpRespawnChoice>(4);
            if (PlayerHasBedroll(player)) list.Add(MpRespawnChoice.OnBedroll);
            if (PlayerHasDroppedBackpack(player)) list.Add(MpRespawnChoice.NearBackpack);
            if (AnyLivingTeammateExists(player)) list.Add(MpRespawnChoice.NearTeammate);
            list.Add(MpRespawnChoice.RandomSafePoint);
            return list;
        }

        public static void OpenMultiplayerRespawnMenu(EntityPlayerLocal player)
        {
            if (player == null) return;
            int slotIdx = SplitScreenInput.GetSlotIndexForEntity(player);
            if (slotIdx < 0 || slotIdx >= SplitScreenState.MaxPlayers) return;

            if (!_respawnMenuOpen[slotIdx])
            {
                _respawnMenuOpen[slotIdx] = true;
                _respawnSelectedIdx[slotIdx] = 0;
                _respawnNavCooldown[slotIdx] = 0.25f;
            }

            // Keep vanilla global loading/spawn windows closed so living players continue uninterrupted
            if (player.moveController != null)
            {
                player.moveController.spawnWindowOpened = false;
                player.moveController.waitingForSpawnPointSelection = false;
            }
            if (LocalPlayerUI.primaryUI != null && LocalPlayerUI.primaryUI.windowManager != null)
            {
                LocalPlayerUI.primaryUI.windowManager.Close("spawnselection");
                LocalPlayerUI.primaryUI.windowManager.Close("loadingScreen");
                LocalPlayerUI.primaryUI.windowManager.Close("progress");
            }
        }

        private static Vector3 ComputeSafeRespawnPosition(World world, EntityPlayerLocal player, MpRespawnChoice choice)
        {
            Vector3 targetPos = player.GetPosition() + new Vector3(18f, 1f, 18f);

            if (choice == MpRespawnChoice.OnBedroll && PlayerHasBedroll(player))
            {
                SpawnPosition bed = player.GetSpawnPoint();
                targetPos = bed.position + new Vector3(0f, 0.5f, 0f);
            }
            else if (choice == MpRespawnChoice.NearBackpack && PlayerHasDroppedBackpack(player))
            {
                Vector3i bp = player.GetLastDroppedBackpackPosition();
                // Spawn ~28m away from the dropped backpack (matching 7DTD multiplayer "Spawn Near Backpack")
                float angle = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
                targetPos = new Vector3(bp.x + Mathf.Cos(angle) * 28f, bp.y + 1f, bp.z + Mathf.Sin(angle) * 28f);
            }
            else if (choice == MpRespawnChoice.NearTeammate)
            {
                var locals = world.GetLocalPlayers();
                if (locals != null)
                {
                    for (int i = 0; i < locals.Count; i++)
                    {
                        var mate = locals[i];
                        if (mate != null && mate != player && mate.IsAlive())
                        {
                            Vector3 back = mate.transform != null ? -mate.transform.forward : Vector3.back;
                            Vector3 right = mate.transform != null ? mate.transform.right : Vector3.right;
                            targetPos = mate.GetPosition() + back * 6f + right * 3f + new Vector3(0f, 0.5f, 0f);
                            break;
                        }
                    }
                }
            }
            else
            {
                // Official world SpawnPointList random spawn point (safe distance from current zombies!)
                bool gotOfficial = false;
                try
                {
                    var spList = GameManager.Instance.GetSpawnPointList();
                    if (spList != null && spList.Count > 0)
                    {
                        SpawnPosition rnd = spList.GetRandomSpawnPosition(world, null, 0, 0);
                        if (!rnd.IsUndef() && rnd.position.y > 1f)
                        {
                            targetPos = rnd.position + new Vector3(0f, 0.5f, 0f);
                            gotOfficial = true;
                        }
                    }
                }
                catch { }

                if (!gotOfficial)
                {
                    float angle = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
                    targetPos = player.GetPosition() + new Vector3(Mathf.Cos(angle) * 45f, 1f, Mathf.Sin(angle) * 45f);
                }
            }

            try
            {
                targetPos = world.ClampToValidWorldPos(targetPos);
                float groundY = world.GetHeightAt(targetPos.x, targetPos.z);
                if (groundY > 1f)
                {
                    targetPos.y = Mathf.Max(targetPos.y, groundY + 1.15f);
                    // Only snap down to terrain if not spawning on an elevated indoor bedroll
                    if (choice != MpRespawnChoice.OnBedroll)
                    {
                        targetPos.y = groundY + 1.15f;
                    }
                }
            }
            catch { }

            return targetPos;
        }

        public static void RespawnSplitScreenPlayerWithChoice(EntityPlayerLocal player, MpRespawnChoice choice)
        {
            if (player == null || GameManager.Instance == null || GameManager.Instance.World == null) return;
            World world = GameManager.Instance.World;
            int slotIdx = SplitScreenInput.GetSlotIndexForEntity(player);

            try
            {
                Vector3 targetPos = ComputeSafeRespawnPosition(world, player, choice);

                player.SetPosition(targetPos, true);
                player.ResetLastTickPos(targetPos);
                if (player.transform != null)
                {
                    player.transform.position = targetPos - Origin.position;
                }
                if (player.vp_FPController != null)
                {
                    player.vp_FPController.ResetState();
                    player.vp_FPController.SetPosition(targetPos - Origin.position);
                    player.vp_FPController.Stop();
                }
                if (player.ChunkObserver != null)
                {
                    player.ChunkObserver.SetPosition(targetPos);
                }

                // Restore alive state, disable ragdoll, play built-in 1st-person stand-up animation, and restore camera!
                player.SetAlive();
                player.bDead = false;
                player.deathTime = 0f;
                player.Spawned = true;
                player.wasSpawned = true;
                player.bPlayingSpawnIn = false;
                player.bIntroAnimActive = false;

                try
                {
                    player.AfterPlayerRespawn(RespawnType.Died);
                }
                catch
                {
                    try { player.SetFirstPersonView(true, false); } catch { }
                }

                player.Health = player.GetMaxHealth();
                ClearAllPlayerScreenEffects(player);
                player.SetControllable(true);
                InitializeFirstPersonArmsImmediate(player);

                if (player.moveController != null)
                {
                    player.moveController.spawnWindowOpened = false;
                    player.moveController.waitingForSpawnPointSelection = false;
                    player.moveController.bLastRespawnActive = false;
                }

                if (player.windowManager != null)
                {
                    player.windowManager.Close("death");
                    player.windowManager.Close("spawnselection");
                    player.windowManager.Close("loadingScreen");
                    player.windowManager.Close("progress");
                    player.windowManager.ReEnableHUD();
                }
                if (player.nguiWindowManager != null)
                {
                    player.nguiWindowManager.Show(EnumNGUIWindow.Loading, false);
                    player.nguiWindowManager.Show(EnumNGUIWindow.InGameHUD, true);
                }

                if (LocalPlayerUI.primaryUI != null && LocalPlayerUI.primaryUI.windowManager != null)
                {
                    LocalPlayerUI.primaryUI.windowManager.Close("spawnselection");
                    LocalPlayerUI.primaryUI.windowManager.Close("loadingScreen");
                    LocalPlayerUI.primaryUI.windowManager.Close("progress");
                }

                if (slotIdx >= 0 && slotIdx < SplitScreenState.MaxPlayers)
                {
                    _downedTimestamps[slotIdx] = 0f;
                    _respawnMenuOpen[slotIdx] = false;
                    _spawnProtectionUntil[slotIdx] = Time.unscaledTime + 5.0f; // 5s post-spawn protection
                }

                SplitScreenViewports.InvalidateRigCache();
                SplitScreenViewports.RefreshAllViewportsAndUIs();

                Log.Out("[NativeSplitScreen] Player J" + (slotIdx + 1) + " respawned (" + choice + ") at " + targetPos);
            }
            catch (Exception ex)
            {
                Log.Warning("[NativeSplitScreen] RespawnSplitScreenPlayerWithChoice warning: " + ex.Message);
            }
        }

        public static void UpdateCoopRevive()
        {
            if (SplitScreenState.ActivePlayerCount <= 1 || GameManager.Instance == null || GameManager.Instance.World == null)
                return;

            SplitScreenInput.EnsurePrimaryRegistered();

            for (int s = 0; s < SplitScreenState.MaxPlayers; s++)
            {
                if (_respawnNavCooldown[s] > 0f)
                {
                    _respawnNavCooldown[s] -= Time.unscaledDeltaTime;
                }

                var slot = SplitScreenInput.GetSlot(s);
                var ent = slot != null ? slot.Entity : null;
                if (ent == null || !ent.IsDead())
                {
                    _downedTimestamps[s] = 0f;
                    _respawnMenuOpen[s] = false;
                    continue;
                }

                if (_downedTimestamps[s] <= 0f)
                {
                    _downedTimestamps[s] = Time.unscaledTime;
                }

                float deadElapsed = Time.unscaledTime - _downedTimestamps[s];
                // Let the 3rd-person death ragdoll animation play for 4.0s, then open the per-player Multiplayer Respawn Menu!
                if (deadElapsed >= 4.0f && !_respawnMenuOpen[s])
                {
                    OpenMultiplayerRespawnMenu(ent);
                }

                if (!_respawnMenuOpen[s]) continue;

                var choices = GetAvailableRespawnChoices(ent);
                if (choices.Count == 0) continue;
                if (_respawnSelectedIdx[s] >= choices.Count) _respawnSelectedIdx[s] = 0;
                if (_respawnSelectedIdx[s] < 0) _respawnSelectedIdx[s] = choices.Count - 1;

                // Read navigation ONLY from THIS dead player's assigned controller (or KB if slot 0 is KB+M)
                int navDir = 0;
                bool confirm = false;

                var dev = SplitScreenInput.GetDeviceForSlot(s);
                if (dev != null && dev.IsAttached)
                {
                    if (_respawnNavCooldown[s] <= 0f)
                    {
                        if (dev.DPadUp.IsPressed || dev.LeftStick.Y > 0.55f) navDir = -1;
                        else if (dev.DPadDown.IsPressed || dev.LeftStick.Y < -0.55f) navDir = 1;
                    }
                    if (dev.Action1.WasPressed) confirm = true;
                }
                else if (s == 0 && SplitScreenState.IsSlotKeyboardMouse(0))
                {
                    if (Input.GetKeyDown(KeyCode.UpArrow) || Input.GetKeyDown(KeyCode.W)) navDir = -1;
                    else if (Input.GetKeyDown(KeyCode.DownArrow) || Input.GetKeyDown(KeyCode.S)) navDir = 1;
                    if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter) || Input.GetKeyDown(KeyCode.Space))
                        confirm = true;
                }

                if (navDir != 0)
                {
                    _respawnSelectedIdx[s] = (_respawnSelectedIdx[s] + navDir + choices.Count) % choices.Count;
                    _respawnNavCooldown[s] = 0.22f;
                }

                if (confirm && _respawnNavCooldown[s] <= 0.15f)
                {
                    RespawnSplitScreenPlayerWithChoice(ent, choices[_respawnSelectedIdx[s]]);
                }
            }
        }

        private static string GetChoiceLabel(MpRespawnChoice choice)
        {
            if (SplitScreenState.Language == SplitLanguage.EN)
            {
                switch (choice)
                {
                    case MpRespawnChoice.OnBedroll: return "Spawn On My Bedroll";
                    case MpRespawnChoice.NearBackpack: return "Spawn Near My Backpack";
                    case MpRespawnChoice.NearTeammate: return "Spawn Near Teammate";
                    default: return "New Safe Spawn Point";
                }
            }
            if (SplitScreenState.Language == SplitLanguage.PT)
            {
                switch (choice)
                {
                    case MpRespawnChoice.OnBedroll: return "Renascer na Minha Cama";
                    case MpRespawnChoice.NearBackpack: return "Renascer Perto da Mochila";
                    case MpRespawnChoice.NearTeammate: return "Renascer Perto de Aliado";
                    default: return "Novo Ponto Seguro";
                }
            }
            switch (choice)
            {
                case MpRespawnChoice.OnBedroll: return "Reaparecer en mi Cama / Saco";
                case MpRespawnChoice.NearBackpack: return "Reaparecer cerca de mi Mochila";
                case MpRespawnChoice.NearTeammate: return "Reaparecer cerca de Compañero";
                default: return "Nuevo Punto de Aparición (Seguro)";
            }
        }

        public static void DrawCoopReviveGUI()
        {
            int count = SplitScreenState.ActivePlayerCount;
            if (count <= 1 || !SplitScreenState.IsInWorld || SplitScreenState.MenuOpen) return;

            if (_reviveBgTex == null)
            {
                _reviveBgTex = new Texture2D(1, 1);
                _reviveBgTex.SetPixel(0, 0, new Color(0.07f, 0.08f, 0.10f, 0.92f));
                _reviveBgTex.Apply();

                _reviveSelTex = new Texture2D(1, 1);
                _reviveSelTex.SetPixel(0, 0, new Color(0.82f, 0.30f, 0.10f, 0.98f));
                _reviveSelTex.Apply();

                _reviveBtnTex = new Texture2D(1, 1);
                _reviveBtnTex.SetPixel(0, 0, new Color(0.16f, 0.18f, 0.22f, 0.95f));
                _reviveBtnTex.Apply();
            }

            GUIStyle boxStyle = new GUIStyle(GUI.skin.box);
            boxStyle.normal.background = _reviveBgTex;

            GUIStyle headerStyle = new GUIStyle(GUI.skin.label);
            headerStyle.alignment = TextAnchor.MiddleCenter;
            headerStyle.fontSize = 15;
            headerStyle.fontStyle = FontStyle.Bold;
            headerStyle.normal.textColor = new Color(1f, 0.80f, 0.36f, 1f);

            GUIStyle subStyle = new GUIStyle(GUI.skin.label);
            subStyle.alignment = TextAnchor.MiddleCenter;
            subStyle.fontSize = 11;
            subStyle.normal.textColor = new Color(0.78f, 0.82f, 0.88f, 1f);

            GUIStyle btnNormal = new GUIStyle(GUI.skin.button);
            btnNormal.normal.background = _reviveBtnTex;
            btnNormal.hover.background = _reviveBtnTex;
            btnNormal.fontSize = 13;
            btnNormal.fontStyle = FontStyle.Bold;
            btnNormal.normal.textColor = new Color(0.88f, 0.90f, 0.94f, 1f);

            GUIStyle btnSelected = new GUIStyle(btnNormal);
            btnSelected.normal.background = _reviveSelTex;
            btnSelected.hover.background = _reviveSelTex;
            btnSelected.normal.textColor = Color.white;

            float sw = Screen.width;
            float sh = Screen.height;

            for (int s = 0; s < SplitScreenState.MaxPlayers; s++)
            {
                if (!_respawnMenuOpen[s]) continue;

                var slot = SplitScreenInput.GetSlot(s);
                var ent = slot != null ? slot.Entity : null;
                if (ent == null || !ent.IsDead()) continue;

                var choices = GetAvailableRespawnChoices(ent);
                if (choices.Count == 0) continue;
                if (_respawnSelectedIdx[s] >= choices.Count) _respawnSelectedIdx[s] = 0;

                Rect vp = SplitScreenViewports.GetViewport(s, count, SplitScreenState.Layout);
                float paneX = vp.x * sw;
                float paneY = (1f - (vp.y + vp.height)) * sh;
                float paneW = vp.width * sw;
                float paneH = vp.height * sh;

                float cardW = Mathf.Min(360f, paneW - 24f);
                float cardH = 74f + choices.Count * 36f;
                Rect card = new Rect(paneX + (paneW - cardW) * 0.5f, paneY + (paneH - cardH) * 0.5f, cardW, cardH);

                GUI.Box(card, GUIContent.none, boxStyle);

                string title = SplitScreenState.Language == SplitLanguage.EN
                    ? "J" + (s + 1) + " — SELECT RESPAWN"
                    : (SplitScreenState.Language == SplitLanguage.PT
                        ? "J" + (s + 1) + " — ESCOLHER RENASCIMENTO"
                        : "J" + (s + 1) + " — ELEGIR REAPARICIÓN");

                string hint = SplitScreenState.IsSlotKeyboardMouse(s)
                    ? (SplitScreenState.Language == SplitLanguage.EN ? "W/S or Click + Enter/Space" : "W/S o Clic + Enter/Espacio")
                    : (SplitScreenState.Language == SplitLanguage.EN ? "D-Pad / Stick + [A] to Respawn" : "Cruceta / Stick + [A] para Reaparecer");

                GUI.Label(new Rect(card.x + 10f, card.y + 8f, card.width - 20f, 24f), title, headerStyle);
                GUI.Label(new Rect(card.x + 10f, card.y + 30f, card.width - 20f, 18f), hint, subStyle);

                for (int i = 0; i < choices.Count; i++)
                {
                    bool sel = (i == _respawnSelectedIdx[s]);
                    string label = (sel ? "►  " : "") + GetChoiceLabel(choices[i]);
                    Rect br = new Rect(card.x + 18f, card.y + 56f + i * 34f, card.width - 36f, 29f);
                    // Only allow physical mouse click on KB+M Player 1's own respawn menu
                    if (GUI.Button(br, label, sel ? btnSelected : btnNormal) && s == 0 && SplitScreenState.IsSlotKeyboardMouse(0))
                    {
                        _respawnSelectedIdx[s] = i;
                        RespawnSplitScreenPlayerWithChoice(ent, choices[i]);
                        break;
                    }
                }
            }
        }

        public static void SaveSecondaryPlayer(int slotIndex)
        {
            if (slotIndex <= 0 || slotIndex >= SplitScreenState.MaxPlayers) return;
            EntityPlayerLocal ent = SecondaryEntities[slotIndex];
            if (ent == null) return;

            try
            {
                string saveDir = GetPlayerDataDirectory();
                if (string.IsNullOrEmpty(saveDir)) return;
                if (!Directory.Exists(saveDir)) Directory.CreateDirectory(saveDir);

                PlayerDataFile pdf = new PlayerDataFile();
                pdf.FromPlayer(ent, StreamModeWrite.Persistency);
                pdf.Save(saveDir, GetSecondarySaveKey(slotIndex));
                Log.Out("[NativeSplitScreen] Saved Player " + (slotIndex + 1) + " data.");
            }
            catch (Exception ex)
            {
                Log.Warning("[NativeSplitScreen] SaveSecondaryPlayer P" + (slotIndex + 1) + " error: " + ex.Message);
            }
        }

        public static void SaveAllSecondaryPlayers()
        {
            for (int s = 1; s < SplitScreenState.MaxPlayers; s++)
            {
                SaveSecondaryPlayer(s);
            }
        }

        public static void RemoveSecondaryPlayer(int slotIndex, bool saveFirst = true, bool isExitingWorld = false)
        {
            if (slotIndex <= 0 || slotIndex >= SplitScreenState.MaxPlayers) return;
            EntityPlayerLocal ent = SecondaryEntities[slotIndex];
            LocalPlayerUI ui = SecondaryUIs[slotIndex];
            GameObject camRoot = SecondaryUICamRoots[slotIndex];

            if (ent == null && ui == null && camRoot == null) return;

            if (saveFirst && ent != null)
            {
                SaveSecondaryPlayer(slotIndex);
            }

            SecondaryEntities[slotIndex] = null;
            SecondaryUIs[slotIndex] = null;
            SecondaryUICamRoots[slotIndex] = null;

            World world = GameManager.Instance != null ? GameManager.Instance.World : null;

            try
            {
                if (ent != null)
                {
                    if (world != null)
                    {
                        if (ent.ChunkObserver != null && world.m_ChunkManager != null)
                        {
                            world.m_ChunkManager.RemoveChunkObserver(ent.ChunkObserver);
                            ent.ChunkObserver = null;
                        }
                        world.RemoveLocalPlayer(ent);
                        world.RemoveEntity(ent.entityId, EnumRemoveEntityReason.Unloaded);
                    }
                    // Explicitly destroy the secondary EntityPlayerLocal GameObject so it NEVER survives World.Cleanup()!
                    GameObject entGo = ent.RootTransform != null ? ent.RootTransform.gameObject : ent.gameObject;
                    if (entGo != null)
                    {
                        UnityEngine.Object.Destroy(entGo);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warning("[NativeSplitScreen] RemoveSecondaryPlayer entity error: " + ex.Message);
            }

            try
            {
                if (ui != null)
                {
                    if (ui.mCursorController is SoftCursor secSc)
                    {
                        try
                        {
                            if (Platform.PlatformManager.NativePlatform != null && Platform.PlatformManager.NativePlatform.Input != null)
                            {
                                Platform.PlatformManager.NativePlatform.Input.OnLastInputStyleChanged -= secSc.OnLastInputStyleChanged;
                            }
                            if (CursorControllerAbs.softCursors != null)
                            {
                                CursorControllerAbs.softCursors.Remove(secSc);
                            }
                        }
                        catch { }
                    }
                    if (ui.windowManager != null)
                    {
                        ui.windowManager.CloseAllOpenModalWindows((GUIWindow)null, false);
                    }
                    LocalPlayerUI.playerUIs.Remove(ui);
                    UnityEngine.Object.Destroy(ui.gameObject);
                }
                if (camRoot != null)
                {
                    UnityEngine.Object.Destroy(camRoot);
                }
            }
            catch (Exception ex)
            {
                Log.Warning("[NativeSplitScreen] RemoveSecondaryPlayer UI error: " + ex.Message);
            }

            SplitScreenInput.UnregisterSlot(slotIndex);
            SplitScreenViewports.InvalidateRigCache();
            RecountActivePlayers();
            SplitScreenInput.RefreshDeviceBindings(true);

            if (!isExitingWorld)
            {
                SplitScreenViewports.RefreshAllViewportsAndUIs();

                if (SplitScreenState.ActivePlayerCount <= 1)
                {
                    if (SplitScreenState.PerformancePreset)
                    {
                        SplitScreenState.ApplyPerformancePreset(false);
                    }
                    SplitScreenInput.RestorePrimaryUICameraAndCursor();
                }
            }
        }

        public static void CleanupAllSecondaryPlayers(bool saveFirst, bool isExitingWorld = false)
        {
            if (_isCleaningUp) return;
            _isCleaningUp = true;
            try
            {
                for (int s = SplitScreenState.MaxPlayers - 1; s >= 1; s--)
                {
                    if (SecondaryEntities[s] != null || SecondaryUIs[s] != null || SecondaryUICamRoots[s] != null)
                    {
                        RemoveSecondaryPlayer(s, saveFirst, isExitingWorld);
                    }
                }
                SplitScreenState.ActivePlayerCount = 1;
                if (isExitingWorld)
                {
                    if (SplitScreenState.PerformancePreset)
                    {
                        SplitScreenState.ApplyPerformancePreset(false);
                    }
                    SplitScreenViewports.ResetQualityForWorldExit();
                }
                else
                {
                    SplitScreenViewports.SyncRenderPipelineState();
                    SplitScreenViewports.RefreshAllViewportsAndUIs();
                    SplitScreenInput.RestorePrimaryUICameraAndCursor();
                }
            }
            finally
            {
                _isCleaningUp = false;
            }
        }

        public static void UpdateChunkObservers()
        {
            for (int s = 1; s < SplitScreenState.MaxPlayers; s++)
            {
                var ent = SecondaryEntities[s];
                if (ent != null && ent.ChunkObserver != null)
                {
                    ent.ChunkObserver.SetPosition(ent.GetPosition());
                }
            }
        }

        public static void TeleportAllToPrimary()
        {
            if (GameManager.Instance == null || GameManager.Instance.World == null) return;
            EntityPlayerLocal p1 = GameManager.Instance.myEntityPlayerLocal ?? GameManager.Instance.World.GetPrimaryPlayer();
            if (p1 == null) return;

            Vector3 basePos = p1.GetPosition();
            for (int s = 1; s < SplitScreenState.MaxPlayers; s++)
            {
                var ent = SecondaryEntities[s];
                if (ent != null)
                {
                    Vector3 offset = new Vector3(1.5f * s, 0.35f, 1.5f);
                    ent.TeleportToPosition(basePos + offset, false, null);
                    if (ent.ChunkObserver != null)
                    {
                        ent.ChunkObserver.SetPosition(ent.GetPosition());
                    }
                }
            }
        }
    }

    // ==================== HARMONY PATCHES ====================

    [HarmonyPatch(typeof(GameManager), nameof(GameManager.SaveLocalPlayerData))]
    public static class Patch_GameManager_SaveLocalPlayerData
    {
        public static void Postfix()
        {
            if (SplitScreenState.ActivePlayerCount > 1)
            {
                SplitScreenSpawner.SaveAllSecondaryPlayers();
            }
        }
    }

    [HarmonyPatch(typeof(GameManager), nameof(GameManager.SaveAndCleanupWorld))]
    public static class Patch_GameManager_SaveAndCleanupWorld
    {
        public static void Prefix()
        {
            if (SplitScreenState.ActivePlayerCount > 1)
            {
                SplitScreenSpawner.CleanupAllSecondaryPlayers(true, true);
            }
        }
    }

    [HarmonyPatch(typeof(GameManager), nameof(GameManager.Cleanup))]
    public static class Patch_GameManager_Cleanup
    {
        public static void Prefix()
        {
            if (SplitScreenState.ActivePlayerCount > 1)
            {
                SplitScreenSpawner.CleanupAllSecondaryPlayers(false, true);
            }
        }
    }

    [HarmonyPatch(typeof(World), nameof(World.Cleanup))]
    public static class Patch_World_Cleanup
    {
        public static void Postfix()
        {
            try
            {
                // Destroy any orphaned EntityAlive objects (e.g. secondary players or distant biome entities)
                // so EntityAlive.Update() never runs when GameManager.Instance.World == null on the Main Menu!
                var leftover = UnityEngine.Object.FindObjectsByType<EntityAlive>(FindObjectsSortMode.None);
                for (int i = 0; i < leftover.Length; i++)
                {
                    var ea = leftover[i];
                    if (ea != null)
                    {
                        GameObject go = ea.RootTransform != null ? ea.RootTransform.gameObject : ea.gameObject;
                        if (go != null) UnityEngine.Object.Destroy(go);
                    }
                }
            }
            catch { }
            SplitScreenInput.RestorePrimaryUICameraAndCursor();
        }
    }

    [HarmonyPatch(typeof(EntityAlive), nameof(EntityAlive.Update))]
    public static class Patch_EntityAlive_Update
    {
        public static bool Prefix(EntityAlive __instance)
        {
            if (GameManager.Instance == null || GameManager.Instance.World == null)
            {
                if (__instance != null) __instance.enabled = false;
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(GameManager), nameof(GameManager.StartGame))]
    public static class Patch_GameManager_StartGame
    {
        public static void Prefix()
        {
            SplitScreenSpawner.MigrateStraySaveFiles();
        }
    }

    // ==================== DEFENSIVE HUD NULL-REFERENCE GUARDS ====================

    [HarmonyPatch(typeof(XUiC_ToolbeltWindow), nameof(XUiC_ToolbeltWindow.OnOpen))]
    public static class Patch_XUiC_ToolbeltWindow_OnOpen
    {
        public static bool Prefix(XUiC_ToolbeltWindow __instance)
        {
            if (__instance == null || __instance.xui == null || __instance.xui.playerUI == null || __instance.xui.playerUI.entityPlayer == null)
            {
                return false;
            }
            __instance.xui.SetDataConnections();
            __instance.localPlayer = __instance.xui.playerUI.entityPlayer;
            return true;
        }
    }

    [HarmonyPatch(typeof(XUiC_ToolbeltWindow), nameof(XUiC_ToolbeltWindow.Update))]
    public static class Patch_XUiC_ToolbeltWindow_Update
    {
        public static bool Prefix(XUiC_ToolbeltWindow __instance)
        {
            if (__instance == null || __instance.xui == null || __instance.xui.playerUI == null) return false;
            var ownerPlayer = __instance.xui.playerUI.entityPlayer;
            if (ownerPlayer == null) return false;

            if (__instance.localPlayer != ownerPlayer)
            {
                __instance.xui.SetDataConnections();
                __instance.localPlayer = ownerPlayer;
                __instance.IsDirty = true;
            }
            if (__instance.xui.DragAndDropWindow == null)
            {
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(XUiC_CompassWindow), nameof(XUiC_CompassWindow.Update))]
    public static class Patch_XUiC_CompassWindow_Update
    {
        public static bool Prefix(XUiC_CompassWindow __instance)
        {
            if (__instance == null || __instance.xui == null || __instance.xui.playerUI == null || __instance.xui.playerUI.entityPlayer == null)
                return false;
            return true;
        }
    }

    [HarmonyPatch(typeof(XUiC_HUDStatBar), nameof(XUiC_HUDStatBar.Update))]
    public static class Patch_XUiC_HUDStatBar_Update
    {
        public static bool Prefix(XUiC_HUDStatBar __instance)
        {
            if (__instance == null || __instance.xui == null || __instance.xui.playerUI == null)
                return false;
            var ownerPlayer = __instance.xui.playerUI.entityPlayer;
            if (ownerPlayer == null)
                return false;

            bool changedOwner = false;
            if (__instance.localPlayer != ownerPlayer)
            {
                __instance.localPlayer = ownerPlayer;
                changedOwner = true;
            }
            if (__instance.xui.PlayerInventory == null || __instance.xui.PlayerInventory.localPlayer != ownerPlayer)
            {
                __instance.xui.PlayerInventory = new XUiM_PlayerInventory(__instance.xui, ownerPlayer);
                __instance.xui.PlayerEquipment = new XUiM_PlayerEquipment(__instance.xui, ownerPlayer);
                __instance.xui.SetDataConnections();
                changedOwner = true;
            }

            // CRITICAL: XUiC_HUDStatBar.currentSlotIndex starts at -1 in .ctor() until setupActiveItemEntry() runs!
            // If IsDirty is true before currentSlotIndex >= 0, base.Update() -> GetBindingValueInternal("statcurrentwithmax")
            // calls inventory.GetItem(-1), throwing IndexOutOfRangeException and aborting windowgroup('toolbelt')!
            if (__instance.currentSlotIndex < 0)
            {
                int slotCount = ownerPlayer.inventory != null ? ownerPlayer.inventory.SlotCount : 0;
                int heldIdx = (ownerPlayer.inventory != null && ownerPlayer.inventory.holdingItemIdx >= 0 && ownerPlayer.inventory.holdingItemIdx < slotCount)
                    ? ownerPlayer.inventory.holdingItemIdx
                    : 0;
                __instance.currentSlotIndex = heldIdx;
                if (__instance.statType == HUDStatTypes.ActiveItem)
                {
                    try { __instance.setupActiveItemEntry(); } catch { }
                    if (__instance.currentSlotIndex < 0) __instance.currentSlotIndex = 0;
                }
            }

            if (changedOwner && __instance.currentSlotIndex >= 0)
            {
                __instance.IsDirty = true;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(XUiC_ContainerStandardControls), "get_LockedSlots")]
    public static class Patch_XUiC_ContainerStandardControls_GetLockedSlots
    {
        public static bool Prefix(XUiC_ContainerStandardControls __instance, ref PackedBoolArray __result)
        {
            try
            {
                __result = (__instance != null && __instance.GetLockedSlotsFromStorage != null)
                    ? __instance.GetLockedSlotsFromStorage()
                    : null;
            }
            catch
            {
                __result = null;
            }
            return false;
        }
    }

    // ==================== OFFLINE SPLIT-SCREEN NETWORK & HUD ISOLATION ====================

    [HarmonyPatch(typeof(NetEntityDistribution), nameof(NetEntityDistribution.OnUpdateEntities))]
    public static class Patch_NetEntityDistribution_OnUpdateEntities
    {
        public static bool Prefix()
        {
            return !SplitScreenSpawner.IsOfflineSplitScreen();
        }
    }

    [HarmonyPatch(typeof(NetEntityDistribution), nameof(NetEntityDistribution.SendPacketToTrackedPlayers))]
    public static class Patch_NetEntityDistribution_SendPacketToTrackedPlayers
    {
        public static bool Prefix()
        {
            return !SplitScreenSpawner.IsOfflineSplitScreen();
        }
    }

    [HarmonyPatch(typeof(NetEntityDistribution), nameof(NetEntityDistribution.SendPacketToTrackedPlayersAndTrackedEntity))]
    public static class Patch_NetEntityDistribution_SendPacketToTrackedPlayersAndTrackedEntity
    {
        public static bool Prefix()
        {
            return !SplitScreenSpawner.IsOfflineSplitScreen();
        }
    }

    [HarmonyPatch(typeof(NetEntityDistribution), nameof(NetEntityDistribution.SyncEntity))]
    public static class Patch_NetEntityDistribution_SyncEntity
    {
        public static bool Prefix()
        {
            return !SplitScreenSpawner.IsOfflineSplitScreen();
        }
    }

    [HarmonyPatch(typeof(NetEntityDistribution), nameof(NetEntityDistribution.SendFullUpdateNextTick))]
    public static class Patch_NetEntityDistribution_SendFullUpdateNextTick
    {
        public static bool Prefix()
        {
            return !SplitScreenSpawner.IsOfflineSplitScreen();
        }
    }

    [HarmonyPatch(typeof(EntityPlayerLocal), nameof(EntityPlayerLocal.OnHUD))]
    public static class Patch_EntityPlayerLocal_OnHUD
    {
        public static void Postfix(EntityPlayerLocal __instance)
        {
            if (__instance == null || !__instance.Spawned || __instance.IsDead() || !SplitScreenInput.IsSecondaryPlayer(__instance))
                return;
            if (__instance.windowManager == null)
                return;

            // Keep secondary players' toolbelt & compass independent of Player 1's modal windows!
            if (!__instance.windowManager.IsModalWindowOpen() && !__instance.windowManager.IsFullHUDDisabled())
            {
                if (!__instance.windowManager.IsWindowOpen("toolbelt"))
                {
                    __instance.windowManager.Open("toolbelt", false);
                }
                if (!__instance.windowManager.IsWindowOpen(XUiC_CompassWindow.ID))
                {
                    __instance.windowManager.Open(XUiC_CompassWindow.ID, false);
                }
                if (__instance.nguiWindowManager != null && !__instance.nguiWindowManager.IsShowing(EnumNGUIWindow.InGameHUD))
                {
                    __instance.nguiWindowManager.Show(EnumNGUIWindow.InGameHUD, true);
                }
            }
        }
    }

    // ==================== PER-PLAYER XUi INVENTORY, CVAR, CURSOR & DEATH CONTEXT ====================

    public struct PlayerUIContextState
    {
        public EntityPlayer PrevPlayer;
        public LocalPlayerUI PrevUI;
        public int PrevOverrideDepth;
        public SplitScreenInput.UICameraContextToken CamToken;
        public bool SwappedCam;
    }

    [HarmonyPatch(typeof(XUi), nameof(XUi.OnUpdateDeltaTime))]
    public static class Patch_XUi_OnUpdateDeltaTime
    {
        public static void Prefix(XUi __instance, out PlayerUIContextState __state)
        {
            __state = new PlayerUIContextState
            {
                PrevPlayer = SplitScreenSpawner.CurrentXUiPlayer,
                PrevUI = SplitScreenSpawner.CurrentPlayerUI,
                PrevOverrideDepth = SplitScreenSpawner.PrimaryContextOverrideDepth
            };
            if (__instance != null && __instance.playerUI != null)
            {
                SplitScreenSpawner.CurrentPlayerUI = __instance.playerUI;
                if (__instance.playerUI.entityPlayer != null)
                {
                    SplitScreenSpawner.CurrentXUiPlayer = __instance.playerUI.entityPlayer;
                    if (SplitScreenState.ActivePlayerCount > 1)
                    {
                        SplitScreenSpawner.PrimaryContextOverrideDepth++;
                    }
                }
                var uiCam = __instance.playerUI.uiCamera;
                if (SplitScreenState.ActivePlayerCount > 1 && uiCam != null)
                {
                    SplitScreenInput.PushUICameraState(uiCam, true, out __state.CamToken);
                    __state.SwappedCam = true;
                }
            }
        }

        public static void Finalizer(PlayerUIContextState __state)
        {
            if (__state.SwappedCam)
            {
                SplitScreenInput.PopUICameraState(__state.CamToken, true);
            }
            SplitScreenSpawner.CurrentXUiPlayer = __state.PrevPlayer;
            SplitScreenSpawner.CurrentPlayerUI = __state.PrevUI;
            SplitScreenSpawner.PrimaryContextOverrideDepth = __state.PrevOverrideDepth;
        }
    }

    [HarmonyPatch(typeof(GUIWindowManager), "Update")]
    public static class Patch_GUIWindowManager_Update
    {
        public static void Prefix(GUIWindowManager __instance, out PlayerUIContextState __state)
        {
            __state = new PlayerUIContextState
            {
                PrevPlayer = SplitScreenSpawner.CurrentXUiPlayer,
                PrevUI = SplitScreenSpawner.CurrentPlayerUI,
                PrevOverrideDepth = SplitScreenSpawner.PrimaryContextOverrideDepth
            };
            if (__instance != null && __instance.playerUI != null)
            {
                SplitScreenSpawner.CurrentPlayerUI = __instance.playerUI;
                if (__instance.playerUI.entityPlayer != null)
                {
                    SplitScreenSpawner.CurrentXUiPlayer = __instance.playerUI.entityPlayer;
                    if (SplitScreenState.ActivePlayerCount > 1)
                    {
                        SplitScreenSpawner.PrimaryContextOverrideDepth++;
                    }
                }
                var uiCam = __instance.playerUI.uiCamera;
                if (SplitScreenState.ActivePlayerCount > 1 && uiCam != null)
                {
                    SplitScreenInput.PushUICameraState(uiCam, true, out __state.CamToken);
                    __state.SwappedCam = true;
                }
                if (SplitScreenState.ActivePlayerCount > 1 && __instance.playerUI == LocalPlayerUI.primaryUI && __instance.playerUI.camera != null)
                {
                    bool menuModal = __instance.IsModalWindowOpen();
                    Rect wantRect = menuModal
                        ? new Rect(0f, 0f, 1f, 1f)
                        : SplitScreenViewports.GetViewport(0, SplitScreenState.ActivePlayerCount, SplitScreenState.Layout);
                    if (__instance.playerUI.camera.rect != wantRect) __instance.playerUI.camera.rect = wantRect;
                    float wantDepth = menuModal ? 5f : 1.02f;
                    if (Mathf.Abs(__instance.playerUI.camera.depth - wantDepth) > 0.001f) __instance.playerUI.camera.depth = wantDepth;
                }
            }
        }

        public static void Finalizer(PlayerUIContextState __state)
        {
            if (__state.SwappedCam)
            {
                SplitScreenInput.PopUICameraState(__state.CamToken, true);
            }
            SplitScreenSpawner.CurrentXUiPlayer = __state.PrevPlayer;
            SplitScreenSpawner.CurrentPlayerUI = __state.PrevUI;
            SplitScreenSpawner.PrimaryContextOverrideDepth = __state.PrevOverrideDepth;
        }
    }

    [HarmonyPatch(typeof(GameManager), nameof(GameManager.isAnyCursorWindowOpen))]
    public static class Patch_GameManager_IsAnyCursorWindowOpen
    {
        public static bool Prefix(LocalPlayerUI _ui, ref bool __result)
        {
            // When _ui == null, vanilla checks ALL LocalPlayerUIs globally, which causes Player 1 opening
            // their backpack to block Player 2-4 from opening their own backpack or fighting zombies!
            if (_ui == null && SplitScreenState.ActivePlayerCount > 1 && SplitScreenSpawner.CurrentPlayerUI != null)
            {
                var pui = SplitScreenSpawner.CurrentPlayerUI;
                bool ownOpen = pui.windowManager != null && (pui.windowManager.IsModalWindowOpen() || pui.windowManager.IsCursorWindowOpen());
                bool globalMenuOpen = LocalPlayerUI.primaryUI != null
                    && LocalPlayerUI.primaryUI != pui
                    && LocalPlayerUI.primaryUI.windowManager != null
                    && LocalPlayerUI.primaryUI.windowManager.IsModalWindowOpen();
                __result = ownOpen || globalMenuOpen;
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(XUiM_Player), nameof(XUiM_Player.GetPlayer), new Type[0])]
    public static class Patch_XUiM_Player_GetPlayer
    {
        public static bool Prefix(ref EntityPlayer __result)
        {
            if (SplitScreenSpawner.CurrentXUiPlayer != null)
            {
                __result = SplitScreenSpawner.CurrentXUiPlayer;
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(XUiWindowGroup), nameof(XUiWindowGroup.OnOpen))]
    public static class Patch_XUiWindowGroup_OnOpen
    {
        public static void Prefix(XUiWindowGroup __instance, out PlayerUIContextState __state)
        {
            __state = new PlayerUIContextState
            {
                PrevPlayer = SplitScreenSpawner.CurrentXUiPlayer,
                PrevUI = SplitScreenSpawner.CurrentPlayerUI,
                PrevOverrideDepth = SplitScreenSpawner.PrimaryContextOverrideDepth
            };
            if (__instance != null && __instance.xui != null && __instance.xui.playerUI != null)
            {
                var pui = __instance.xui.playerUI;
                SplitScreenSpawner.CurrentPlayerUI = pui;
                if (pui.entityPlayer != null)
                {
                    SplitScreenSpawner.CurrentXUiPlayer = pui.entityPlayer;
                    if (SplitScreenState.ActivePlayerCount > 1)
                    {
                        SplitScreenSpawner.PrimaryContextOverrideDepth++;
                    }
                    if (__instance.xui.PlayerInventory == null || __instance.xui.PlayerInventory.localPlayer != pui.entityPlayer)
                    {
                        __instance.xui.PlayerInventory = new XUiM_PlayerInventory(__instance.xui, pui.entityPlayer);
                        __instance.xui.PlayerEquipment = new XUiM_PlayerEquipment(__instance.xui, pui.entityPlayer);
                        __instance.xui.SetDataConnections();
                    }
                }
            }
        }

        public static void Postfix(XUiWindowGroup __instance)
        {
            if (SplitScreenState.ActivePlayerCount > 1 && __instance != null && __instance.xui != null && __instance.xui.playerUI != null)
            {
                // Keep newly opened windows (compass, toolbelt, backpack, crafting) strictly anchored to their OWN player's UI camera!
                SplitScreenSpawner.BindAllAnchorsToOwnCamera(__instance.xui.playerUI);
            }
        }

        public static void Finalizer(PlayerUIContextState __state)
        {
            SplitScreenSpawner.CurrentXUiPlayer = __state.PrevPlayer;
            SplitScreenSpawner.CurrentPlayerUI = __state.PrevUI;
            SplitScreenSpawner.PrimaryContextOverrideDepth = __state.PrevOverrideDepth;
        }
    }

    [HarmonyPatch(typeof(Origin), nameof(Origin.UpdateLocalPlayer))]
    public static class Patch_Origin_UpdateLocalPlayer
    {
        public static bool Prefix(EntityPlayerLocal player)
        {
            if (SplitScreenState.ActivePlayerCount <= 1) return true;
            // Only let Player 1 drive floating-origin shifts so P1 & P2-P4 walking apart
            // never ping-pong Origin.Reposition back and forth every FixedUpdate!
            return player != null && !SplitScreenInput.IsSecondaryPlayer(player);
        }
    }

    [HarmonyPatch(typeof(Origin), "DoReposition")]
    public static class Patch_Origin_DoReposition
    {
        public static void Prefix(out Vector3 __state)
        {
            __state = Origin.position;
        }

        public static void Postfix(Vector3 __state)
        {
            // Vanilla Origin.DoReposition ONLY calls vp_FPController.Reposition(delta) on GetPrimaryPlayer() (J1)!
            // Without calling Reposition(delta) on J2-J4, J1 dying & respawning far away shifts Origin.position
            // while J2's vp_FPController.m_SmoothPosition stays kilometers off in empty beige space!
            if (SplitScreenState.ActivePlayerCount <= 1 || GameManager.Instance == null || GameManager.Instance.World == null)
                return;

            Vector3 delta = __state - Origin.position;
            if (delta.sqrMagnitude < 0.01f) return;

            var locals = GameManager.Instance.World.GetLocalPlayers();
            if (locals == null) return;
            var p1 = GameManager.Instance.World.GetPrimaryPlayer();

            for (int i = 0; i < locals.Count; i++)
            {
                var sec = locals[i];
                if (sec == null || sec == p1) continue;
                try
                {
                    var fp = sec.vp_FPController != null ? sec.vp_FPController : sec.GetComponent<vp_FPController>();
                    if (fp != null)
                    {
                        fp.Reposition(delta);
                    }
                    if (sec.emodel != null)
                    {
                        sec.emodel.ClearClothMotion();
                    }
                }
                catch { }
            }
        }
    }

    [HarmonyPatch(typeof(EntityPlayerLocal), nameof(EntityPlayerLocal.Respawn))]
    public static class Patch_EntityPlayerLocal_Respawn
    {
        public static bool Prefix(EntityPlayerLocal __instance, RespawnType _reason)
        {
            // When any player dies in split-screen (2-4P), open ONLY their own in-pane Multiplayer Respawn Menu
            // (Bedroll / Near Backpack / Near Teammate / Safe Random Point) without interrupting living players!
            if (SplitScreenState.ActivePlayerCount > 1 && __instance != null && _reason == RespawnType.Died)
            {
                SplitScreenSpawner.OpenMultiplayerRespawnMenu(__instance);
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(PlayerMoveController), "openSpawnWindow")]
    public static class Patch_PlayerMoveController_OpenSpawnWindow
    {
        public static bool Prefix(PlayerMoveController __instance, RespawnType _respawnReason)
        {
            // Never allow secondary players (or died split-screen players) to open XUiC_LoadingScreen / XUiC_SpawnSelectionWindow
            // on LocalPlayerUI.primaryUI and kick/block the co-op session!
            if (SplitScreenState.ActivePlayerCount > 1 && __instance != null && __instance.entityPlayerLocal != null)
            {
                if (_respawnReason == RespawnType.Died || SplitScreenInput.IsSecondaryPlayer(__instance.entityPlayerLocal))
                {
                    SplitScreenSpawner.OpenMultiplayerRespawnMenu(__instance.entityPlayerLocal);
                    return false;
                }
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(EntityPlayerLocal), nameof(EntityPlayerLocal.DamageEntity))]
    public static class Patch_EntityPlayerLocal_DamageEntity
    {
        public static bool Prefix(EntityPlayerLocal __instance, ref int __result)
        {
            // 5s spawn protection right after respawning so zombies cannot hit a player mid-get-up animation
            if (__instance != null && SplitScreenSpawner.HasSpawnProtection(__instance))
            {
                __result = 0;
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(XUiC_InGameMenuWindow), nameof(XUiC_InGameMenuWindow.BtnOptions_OnPressed))]
    public static class Patch_XUiC_InGameMenuWindow_BtnOptions_OnPressed
    {
        public static void Prefix(XUiC_InGameMenuWindow __instance)
        {
            if (__instance != null && __instance.xui != null && __instance.xui.playerUI != null)
            {
                SplitScreenSpawner._optionsSourceUI = __instance.xui.playerUI;
            }
            if (LocalPlayerUI.primaryUI != null && LocalPlayerUI.primaryUI.camera != null)
            {
                LocalPlayerUI.primaryUI.camera.rect = new Rect(0f, 0f, 1f, 1f);
                LocalPlayerUI.primaryUI.camera.depth = 5f;
            }
        }
    }

    [HarmonyPatch(typeof(XUiC_InGameMenuWindow), nameof(XUiC_InGameMenuWindow.BtnExit_OnPressed))]
    public static class Patch_XUiC_InGameMenuWindow_BtnExit_OnPressed
    {
        public static void Prefix()
        {
            if (SplitScreenState.ActivePlayerCount > 1)
            {
                Log.Out("[NativeSplitScreen] Exit button pressed from pause menu; saving & cleaning up secondary players.");
                SplitScreenSpawner.CleanupAllSecondaryPlayers(true, true);
            }
        }
    }

    [HarmonyPatch(typeof(XUiC_OptionsMenuNew), nameof(XUiC_OptionsMenuNew.OnClose))]
    public static class Patch_XUiC_OptionsMenuNew_OnClose
    {
        public static void Postfix()
        {
            if (LocalPlayerUI.primaryUI != null && LocalPlayerUI.primaryUI.camera != null)
            {
                LocalPlayerUI.primaryUI.camera.depth = 1.02f;
                if (SplitScreenState.ActivePlayerCount > 1)
                {
                    LocalPlayerUI.primaryUI.camera.rect = SplitScreenViewports.GetViewport(0, SplitScreenState.ActivePlayerCount, SplitScreenState.Layout);
                }
            }
            if (GameStats.GetInt(EnumGameStats.GameState) == 0)
            {
                SplitScreenSpawner._optionsSourceUI = null;
                return;
            }

            LocalPlayerUI targetUI = SplitScreenSpawner._optionsSourceUI;
            SplitScreenSpawner._optionsSourceUI = null;

            if (targetUI == null && GameManager.Instance != null && GameManager.Instance.World != null)
            {
                var p1 = GameManager.Instance.World.GetPrimaryPlayer();
                if (p1 != null) targetUI = p1.playerUI;
            }

            if (targetUI != null && targetUI.windowManager != null && !targetUI.windowManager.IsWindowOpen(XUiC_InGameMenuWindow.ID))
            {
                targetUI.windowManager.Open(XUiC_InGameMenuWindow.ID, true);
            }
        }
    }

    [HarmonyPatch(typeof(XUiC_OptionsDialogBase), "Update", new Type[] { typeof(float) })]
    public static class Patch_XUiC_OptionsDialogBase_Update
    {
        public static void Postfix(XUiC_OptionsDialogBase __instance)
        {
            if (SplitScreenState.ActivePlayerCount <= 1 || __instance == null) return;
            var srcUi = SplitScreenSpawner._optionsSourceUI;
            if (srcUi != null && srcUi != LocalPlayerUI.primaryUI && srcUi.playerInput != null)
            {
                if (srcUi.playerInput.PermanentActions != null && srcUi.playerInput.PermanentActions.Cancel.WasReleased)
                {
                    __instance.TryClose(null, null);
                }
            }
        }
    }

    // ==================== PER-PLAYER LOOT, BACKPACK, WORKSTATION & INTERACTION LOCKS ====================

    [HarmonyPatch(typeof(World), nameof(World.GetPrimaryPlayer))]
    public static class Patch_World_GetPrimaryPlayer
    {
        public static bool Prefix(ref EntityPlayerLocal __result)
        {
            if (SplitScreenSpawner.PrimaryContextOverrideDepth > 0 && SplitScreenState.ActivePlayerCount > 1)
            {
                if (SplitScreenSpawner.CurrentXUiPlayer is EntityPlayerLocal epl)
                {
                    __result = epl;
                    return false;
                }
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(World), nameof(World.GetPrimaryPlayerId))]
    public static class Patch_World_GetPrimaryPlayerId
    {
        public static bool Prefix(ref int __result)
        {
            if (SplitScreenSpawner.PrimaryContextOverrideDepth > 0 && SplitScreenState.ActivePlayerCount > 1)
            {
                if (SplitScreenSpawner.CurrentXUiPlayer != null)
                {
                    __result = SplitScreenSpawner.CurrentXUiPlayer.entityId;
                    return false;
                }
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(LocalPlayerUI), nameof(LocalPlayerUI.GetUIForPrimaryPlayer))]
    public static class Patch_LocalPlayerUI_GetUIForPrimaryPlayer
    {
        public static bool Prefix(ref LocalPlayerUI __result)
        {
            if (SplitScreenSpawner.PrimaryContextOverrideDepth > 0 && SplitScreenState.ActivePlayerCount > 1)
            {
                var ui = SplitScreenSpawner.CurrentPlayerUI;
                if (ui != null && !ui.mIsCleanCopy)
                {
                    __result = ui;
                    return false;
                }
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(PlayerMoveController), nameof(PlayerMoveController.HandleInteraction))]
    public static class Patch_PlayerMoveController_HandleInteraction
    {
        public static void Prefix(PlayerMoveController __instance, out PlayerUIContextState __state)
        {
            __state = new PlayerUIContextState
            {
                PrevPlayer = SplitScreenSpawner.CurrentXUiPlayer,
                PrevUI = SplitScreenSpawner.CurrentPlayerUI,
                PrevOverrideDepth = SplitScreenSpawner.PrimaryContextOverrideDepth
            };
            if (SplitScreenState.ActivePlayerCount > 1 && __instance != null && __instance.entityPlayerLocal != null)
            {
                SplitScreenSpawner.CurrentXUiPlayer = __instance.entityPlayerLocal;
                SplitScreenSpawner.CurrentPlayerUI = __instance.playerUI ?? __instance.entityPlayerLocal.playerUI;
                SplitScreenSpawner.PrimaryContextOverrideDepth++;
            }
        }

        public static void Finalizer(PlayerUIContextState __state)
        {
            SplitScreenSpawner.CurrentXUiPlayer = __state.PrevPlayer;
            SplitScreenSpawner.CurrentPlayerUI = __state.PrevUI;
            SplitScreenSpawner.PrimaryContextOverrideDepth = __state.PrevOverrideDepth;
        }
    }

    [HarmonyPatch(typeof(LockManager), nameof(LockManager.DispatchRequest))]
    public static class Patch_LockManager_DispatchRequest
    {
        public static void Prefix(out PlayerUIContextState __state)
        {
            __state = new PlayerUIContextState
            {
                PrevPlayer = SplitScreenSpawner.CurrentXUiPlayer,
                PrevUI = SplitScreenSpawner.CurrentPlayerUI,
                PrevOverrideDepth = SplitScreenSpawner.PrimaryContextOverrideDepth
            };
            if (SplitScreenState.ActivePlayerCount > 1 && SplitScreenSpawner.CurrentXUiPlayer is EntityPlayerLocal epl)
            {
                SplitScreenSpawner._pendingLockRequester = epl;
                SplitScreenSpawner._pendingLockRequesterUI = SplitScreenSpawner.CurrentPlayerUI ?? epl.playerUI;
                SplitScreenSpawner.CurrentPlayerUI = SplitScreenSpawner._pendingLockRequesterUI;
                SplitScreenSpawner.PrimaryContextOverrideDepth++;
            }
        }

        public static void Finalizer(PlayerUIContextState __state)
        {
            SplitScreenSpawner.CurrentXUiPlayer = __state.PrevPlayer;
            SplitScreenSpawner.CurrentPlayerUI = __state.PrevUI;
            SplitScreenSpawner.PrimaryContextOverrideDepth = __state.PrevOverrideDepth;
        }
    }

    [HarmonyPatch(typeof(LockManager), nameof(LockManager.DispatchResponse))]
    public static class Patch_LockManager_DispatchResponse
    {
        public static void Prefix(int _playerId, out PlayerUIContextState __state)
        {
            __state = new PlayerUIContextState
            {
                PrevPlayer = SplitScreenSpawner.CurrentXUiPlayer,
                PrevUI = SplitScreenSpawner.CurrentPlayerUI,
                PrevOverrideDepth = SplitScreenSpawner.PrimaryContextOverrideDepth
            };
            if (SplitScreenState.ActivePlayerCount > 1)
            {
                var targetPlayer = SplitScreenSpawner.FindLocalPlayerById(_playerId);
                if (targetPlayer != null)
                {
                    SplitScreenSpawner.CurrentXUiPlayer = targetPlayer;
                    SplitScreenSpawner.CurrentPlayerUI = targetPlayer.playerUI;
                    SplitScreenSpawner.PrimaryContextOverrideDepth++;
                }
            }
        }

        public static void Finalizer(PlayerUIContextState __state)
        {
            SplitScreenSpawner.CurrentXUiPlayer = __state.PrevPlayer;
            SplitScreenSpawner.CurrentPlayerUI = __state.PrevUI;
            SplitScreenSpawner.PrimaryContextOverrideDepth = __state.PrevOverrideDepth;
        }
    }

    [HarmonyPatch(typeof(LockManager), nameof(LockManager.UnlockRequestLocal))]
    public static class Patch_LockManager_UnlockRequestLocal
    {
        public static void Prefix(out PlayerUIContextState __state)
        {
            __state = new PlayerUIContextState
            {
                PrevPlayer = SplitScreenSpawner.CurrentXUiPlayer,
                PrevUI = SplitScreenSpawner.CurrentPlayerUI,
                PrevOverrideDepth = SplitScreenSpawner.PrimaryContextOverrideDepth
            };
            if (SplitScreenState.ActivePlayerCount > 1 && SplitScreenSpawner.CurrentXUiPlayer != null)
            {
                if (SplitScreenSpawner.CurrentPlayerUI == null && SplitScreenSpawner.CurrentXUiPlayer is EntityPlayerLocal epl)
                {
                    SplitScreenSpawner.CurrentPlayerUI = epl.playerUI;
                }
                SplitScreenSpawner.PrimaryContextOverrideDepth++;
            }
        }

        public static void Finalizer(PlayerUIContextState __state)
        {
            SplitScreenSpawner.CurrentXUiPlayer = __state.PrevPlayer;
            SplitScreenSpawner.CurrentPlayerUI = __state.PrevUI;
            SplitScreenSpawner.PrimaryContextOverrideDepth = __state.PrevOverrideDepth;
        }
    }

    [HarmonyPatch(typeof(XUiWindowGroup), nameof(XUiWindowGroup.OnClose))]
    public static class Patch_XUiWindowGroup_OnClose
    {
        public static void Prefix(XUiWindowGroup __instance, out PlayerUIContextState __state)
        {
            __state = new PlayerUIContextState
            {
                PrevPlayer = SplitScreenSpawner.CurrentXUiPlayer,
                PrevUI = SplitScreenSpawner.CurrentPlayerUI,
                PrevOverrideDepth = SplitScreenSpawner.PrimaryContextOverrideDepth
            };
            if (SplitScreenState.ActivePlayerCount > 1 && __instance != null && __instance.xui != null && __instance.xui.playerUI != null)
            {
                var pui = __instance.xui.playerUI;
                SplitScreenSpawner.CurrentPlayerUI = pui;
                if (pui.entityPlayer != null)
                {
                    SplitScreenSpawner.CurrentXUiPlayer = pui.entityPlayer;
                }
                SplitScreenSpawner.PrimaryContextOverrideDepth++;
            }
        }

        public static void Finalizer(PlayerUIContextState __state)
        {
            SplitScreenSpawner.CurrentXUiPlayer = __state.PrevPlayer;
            SplitScreenSpawner.CurrentPlayerUI = __state.PrevUI;
            SplitScreenSpawner.PrimaryContextOverrideDepth = __state.PrevOverrideDepth;
        }
    }

    [HarmonyPatch(typeof(XUiC_TraderWindow), nameof(XUiC_TraderWindow.TakeAll_OnPress))]
    public static class Patch_XUiC_TraderWindow_TakeAll_OnPress
    {
        public static void Prefix(XUiC_TraderWindow __instance, out PlayerUIContextState __state)
        {
            __state = new PlayerUIContextState
            {
                PrevPlayer = SplitScreenSpawner.CurrentXUiPlayer,
                PrevUI = SplitScreenSpawner.CurrentPlayerUI,
                PrevOverrideDepth = SplitScreenSpawner.PrimaryContextOverrideDepth
            };
            if (SplitScreenState.ActivePlayerCount > 1 && __instance != null && __instance.xui != null && __instance.xui.playerUI != null)
            {
                SplitScreenSpawner.CurrentPlayerUI = __instance.xui.playerUI;
                if (__instance.xui.playerUI.entityPlayer != null)
                {
                    SplitScreenSpawner.CurrentXUiPlayer = __instance.xui.playerUI.entityPlayer;
                    SplitScreenSpawner.PrimaryContextOverrideDepth++;
                }
            }
        }

        public static void Finalizer(PlayerUIContextState __state)
        {
            SplitScreenSpawner.CurrentXUiPlayer = __state.PrevPlayer;
            SplitScreenSpawner.CurrentPlayerUI = __state.PrevUI;
            SplitScreenSpawner.PrimaryContextOverrideDepth = __state.PrevOverrideDepth;
        }
    }

    [HarmonyPatch(typeof(XUiC_MapArea), nameof(XUiC_MapArea.onMapPressedLeft))]
    public static class Patch_XUiC_MapArea_OnMapPressedLeft
    {
        public static void Prefix(XUiC_MapArea __instance, out PlayerUIContextState __state)
        {
            __state = new PlayerUIContextState
            {
                PrevPlayer = SplitScreenSpawner.CurrentXUiPlayer,
                PrevUI = SplitScreenSpawner.CurrentPlayerUI,
                PrevOverrideDepth = SplitScreenSpawner.PrimaryContextOverrideDepth
            };
            if (SplitScreenState.ActivePlayerCount > 1 && __instance != null && __instance.xui != null && __instance.xui.playerUI != null)
            {
                SplitScreenSpawner.CurrentPlayerUI = __instance.xui.playerUI;
                if (__instance.xui.playerUI.entityPlayer != null)
                {
                    SplitScreenSpawner.CurrentXUiPlayer = __instance.xui.playerUI.entityPlayer;
                    SplitScreenSpawner.PrimaryContextOverrideDepth++;
                }
            }
        }

        public static void Finalizer(PlayerUIContextState __state)
        {
            SplitScreenSpawner.CurrentXUiPlayer = __state.PrevPlayer;
            SplitScreenSpawner.CurrentPlayerUI = __state.PrevUI;
            SplitScreenSpawner.PrimaryContextOverrideDepth = __state.PrevOverrideDepth;
        }
    }

    [HarmonyPatch(typeof(XUiC_MapArea), nameof(XUiC_MapArea.updateMapSection))]
    public static class Patch_XUiC_MapArea_UpdateMapSection
    {
        public static bool Prefix(XUiC_MapArea __instance)
        {
            if (__instance == null || __instance.localPlayer == null || __instance.localPlayer.ChunkObserver == null)
                return false;

            if (__instance.localPlayer.ChunkObserver.mapDatabase == null)
            {
                var gm = GameManager.Instance;
                var p1 = (gm != null && gm.World != null) ? (gm.myEntityPlayerLocal ?? gm.World.GetPrimaryPlayer()) : null;
                if (p1 != null && p1.ChunkObserver != null && p1.ChunkObserver.mapDatabase != null)
                {
                    __instance.localPlayer.ChunkObserver.mapDatabase = p1.ChunkObserver.mapDatabase;
                }
                else
                {
                    return false;
                }
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(Inventory), nameof(Inventory.Execute))]
    public static class Patch_Inventory_Execute
    {
        public static void Prefix(Inventory __instance, out PlayerUIContextState __state)
        {
            __state = new PlayerUIContextState
            {
                PrevPlayer = SplitScreenSpawner.CurrentXUiPlayer,
                PrevUI = SplitScreenSpawner.CurrentPlayerUI,
                PrevOverrideDepth = SplitScreenSpawner.PrimaryContextOverrideDepth
            };
            if (SplitScreenState.ActivePlayerCount > 1 && __instance != null && __instance.entity is EntityPlayerLocal epl)
            {
                SplitScreenSpawner.CurrentXUiPlayer = epl;
                SplitScreenSpawner.CurrentPlayerUI = epl.playerUI;
                SplitScreenSpawner.PrimaryContextOverrideDepth++;
            }
        }

        public static void Finalizer(PlayerUIContextState __state)
        {
            SplitScreenSpawner.CurrentXUiPlayer = __state.PrevPlayer;
            SplitScreenSpawner.CurrentPlayerUI = __state.PrevUI;
            SplitScreenSpawner.PrimaryContextOverrideDepth = __state.PrevOverrideDepth;
        }
    }

    [HarmonyPatch(typeof(LocalPlayerUI), "get_CursorController")]
    public static class Patch_LocalPlayerUI_GetCursorController
    {
        public static void Postfix(LocalPlayerUI __instance, ref CursorControllerAbs __result)
        {
            // GUI(Player1) is instantiated from mCleanCopy and has mCursorController == null!
            // Fall back to GUI(Menu)'s SoftCursor so XUiC_ItemStack.Update() never throws NullReferenceException for P1!
            if (__result == null && __instance != null && !__instance.mIsCleanCopy && !SplitScreenInput.IsSecondaryUI(__instance))
            {
                if (LocalPlayerUI.primaryUI != null && LocalPlayerUI.primaryUI != __instance)
                {
                    __result = LocalPlayerUI.primaryUI.mCursorController;
                }
            }
        }
    }

    [HarmonyPatch(typeof(PersistentPlayerList), nameof(PersistentPlayerList.GetPlayerDataFromEntityID))]
    public static class Patch_PersistentPlayerList_GetPlayerDataFromEntityID
    {
        public static void Postfix(PersistentPlayerList __instance, int _entityId, ref PersistentPlayerData __result)
        {
            if (__result != null || _entityId <= 0 || __instance == null || SplitScreenState.ActivePlayerCount <= 1) return;

            var player = SplitScreenSpawner.FindLocalPlayerById(_entityId);
            if (player != null)
            {
                int slotIdx = SplitScreenInput.GetSlotIndexForEntity(player);
                if (slotIdx > 0)
                {
                    __result = SplitScreenSpawner.EnsurePersistentPlayerDataForEntity(__instance, player, slotIdx);
                }
                if (__result == null && GameManager.Instance != null)
                {
                    __result = GameManager.Instance.GetPersistentLocalPlayer();
                }
            }
        }
    }
}
