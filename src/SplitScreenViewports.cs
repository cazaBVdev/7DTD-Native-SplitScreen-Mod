using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering.PostProcessing;

namespace SevenDaysSplitScreen
{
    public static class SplitScreenViewports
    {
        private static Camera _bgClearCam;
        private static Texture2D _dividerTex;
        private static bool _savedDynamicResValid = false;
        private static bool _savedDynamicResEnabled = false;
        private static bool _savedQualityValid = false;
        private static AnisotropicFiltering _savedAniso;
        private static int _savedMipLimit = 0;
        private static int _savedVSyncCount = 1;
        private static int _savedTargetFrameRate = -1;
        private static int _savedAutoCascades = 4;
        private static float _savedAutoShadowDist = 80f;
        private static int _savedAutoPixelLights = 4;
        private static bool _mipmapBiasApplied = false;
        private static bool _wasSplitActive = false;
        private static int _lastScreenW = -1;
        private static int _lastScreenH = -1;
        private static readonly Dictionary<GameObject, Renderer[]> RigVisibilityCache = new Dictionary<GameObject, Renderer[]>();

        private struct CachedCamInfo
        {
            public bool IsUI;
            public bool IsMainWorldCam;
            public EntityPlayerLocal Owner;
        }
        private static readonly Dictionary<Camera, CachedCamInfo> CamOwnerCache = new Dictionary<Camera, CachedCamInfo>();
        internal static readonly Dictionary<PostProcessLayer, ScreenEffects> PostProcessEffectCache = new Dictionary<PostProcessLayer, ScreenEffects>();

        private struct SavedHeldPose
        {
            public Vector3 LocalPos;
            public Quaternion LocalRot;
            public bool OverriddenInWorld;
        }
        private static readonly Dictionary<Transform, SavedHeldPose> HeldPoseCache = new Dictionary<Transform, SavedHeldPose>();

        public static void InvalidateRigCache(GameObject rig = null)
        {
            if (rig == null)
            {
                RigVisibilityCache.Clear();
                HeldPoseCache.Clear();
                CamOwnerCache.Clear();
                PostProcessEffectCache.Clear();
            }
            else
            {
                RigVisibilityCache.Remove(rig);
            }
        }

        private static void SetRigRenderersEnabled(GameObject rig, bool enabled)
        {
            if (rig == null) return;
            if (enabled && !rig.activeSelf) rig.SetActive(true);

            Renderer[] rends;
            if (!RigVisibilityCache.TryGetValue(rig, out rends) || rends == null)
            {
                rends = rig.GetComponentsInChildren<Renderer>(true);
                RigVisibilityCache[rig] = rends;
            }
            else
            {
                for (int i = 0; i < rends.Length; i++)
                {
                    if (rends[i] == null)
                    {
                        rends = rig.GetComponentsInChildren<Renderer>(true);
                        RigVisibilityCache[rig] = rends;
                        break;
                    }
                }
            }

            for (int i = 0; i < rends.Length; i++)
            {
                var r = rends[i];
                if (r == null) continue;
                if (r.enabled != enabled) r.enabled = enabled;
                if (enabled && r.forceRenderingOff) r.forceRenderingOff = false;
            }
        }

        /// <summary>
        /// Fires right before EVERY Unity Camera renders (after LateUpdate / BodyAnimator / OcclusionManager).
        /// Hides each player's own 3rd-person head/eyeballs/teeth in their own 1st-person view (even in 1P!)
        /// while showing full 3rd-person body + head + clothes in other split-screen players' cameras.
        /// </summary>
        public static void OnUnityCameraPreCull(Camera cam)
        {
            if (cam == null || GameManager.Instance == null || GameManager.Instance.World == null) return;

            CachedCamInfo info;
            if (!CamOwnerCache.TryGetValue(cam, out info) || ( !info.IsUI && info.Owner == null ))
            {
                LocalPlayerCamera lpc = cam.GetComponent<LocalPlayerCamera>();
                bool isUi = (lpc != null && lpc.cameraType == LocalPlayerCamera.CameraType.UI) || cam.GetComponent<UICamera>() != null;
                EntityPlayerLocal owner = null;
                if (!isUi)
                {
                    if (lpc != null)
                    {
                        owner = lpc.entityPlayerLocal ?? (lpc.playerUI != null ? lpc.playerUI.entityPlayer : null);
                    }
                    if (owner == null)
                    {
                        owner = cam.GetComponentInParent<EntityPlayerLocal>();
                    }
                }
                info = new CachedCamInfo
                {
                    IsUI = isUi,
                    IsMainWorldCam = (lpc == null || lpc.cameraType == LocalPlayerCamera.CameraType.Main),
                    Owner = owner
                };
                if (isUi || owner != null)
                {
                    CamOwnerCache[cam] = info;
                }
            }

            if (info.IsUI || info.Owner == null) return;

            EntityPlayerLocal camOwner = info.Owner;
            bool isMainWorldCam = info.IsMainWorldCam;
            var localPlayers = GameManager.Instance.World.GetLocalPlayers();
            if (localPlayers == null) return;

            for (int i = 0; i < localPlayers.Count; i++)
            {
                var p = localPlayers[i];
                if (p == null) continue;
                var sdcs = p.emodel as EModelSDCS;
                if (sdcs == null) continue;

                var alpc = p.emodel != null ? p.emodel.avatarController as AvatarLocalPlayerController : null;
                GameObject fpsArmsObj = (alpc != null && alpc.FPSArms != null && alpc.FPSArms.Parts != null)
                    ? alpc.FPSArms.Parts.BodyObj
                    : null;
                Transform heldItem = alpc != null ? alpc.HeldItemTransform : null;
                Transform tpRightHand = (alpc != null && alpc.CharacterBody != null && alpc.CharacterBody.Parts != null)
                    ? alpc.CharacterBody.Parts.RightHandT
                    : null;

                if (p == camOwner)
                {
                    // Own camera: strictly hide own 3rd-person head/eyeballs/teeth in 1st-person, show 1st-person arms
                    SetRigRenderersEnabled(sdcs.baseRig, !p.bFirstPersonView);
                    SetRigRenderersEnabled(sdcs.baseRigFP, p.bFirstPersonView);
                    if (fpsArmsObj != null && fpsArmsObj != sdcs.baseRigFP)
                    {
                        SetRigRenderersEnabled(fpsArmsObj, p.bFirstPersonView);
                    }
                    if (heldItem != null)
                    {
                        RestoreFirstPersonHeldItemPose(heldItem);
                        SetRigRenderersEnabled(heldItem.gameObject, true);
                    }
                }
                else
                {
                    // Another split-screen player: show FULL 3rd-person character (head, face, eyes, hair, clothes)
                    SetRigRenderersEnabled(sdcs.baseRig, isMainWorldCam);
                    SetRigRenderersEnabled(sdcs.baseRigFP, false);
                    if (fpsArmsObj != null && fpsArmsObj != sdcs.baseRigFP)
                    {
                        SetRigRenderersEnabled(fpsArmsObj, false);
                    }
                    // Fix floating water jar/torch above crouched player's head: place held item in 3rd-person hand!
                    if (heldItem != null)
                    {
                        if (isMainWorldCam && tpRightHand != null)
                        {
                            SnapHeldItemToThirdPersonHand(heldItem, tpRightHand);
                            SetRigRenderersEnabled(heldItem.gameObject, true);
                        }
                        else
                        {
                            SetRigRenderersEnabled(heldItem.gameObject, false);
                        }
                    }
                }
            }
        }

        private static void SnapHeldItemToThirdPersonHand(Transform heldItem, Transform tpRightHand)
        {
            SavedHeldPose pose;
            if (!HeldPoseCache.TryGetValue(heldItem, out pose) || !pose.OverriddenInWorld)
            {
                pose = new SavedHeldPose
                {
                    LocalPos = heldItem.localPosition,
                    LocalRot = heldItem.localRotation,
                    OverriddenInWorld = true
                };
                HeldPoseCache[heldItem] = pose;
            }
            heldItem.position = tpRightHand.position;
            heldItem.rotation = tpRightHand.rotation;
        }

        private static void RestoreFirstPersonHeldItemPose(Transform heldItem)
        {
            SavedHeldPose pose;
            if (HeldPoseCache.TryGetValue(heldItem, out pose) && pose.OverriddenInWorld)
            {
                heldItem.localPosition = pose.LocalPos;
                heldItem.localRotation = pose.LocalRot;
                pose.OverriddenInWorld = false;
                HeldPoseCache[heldItem] = pose;
            }
        }

        /// <summary>
        /// Returns normalized Unity Camera.rect (x, y, width, height) where y=0 is BOTTOM of screen.
        /// </summary>
        public static Rect GetViewport(int slotIndex, int activeCount, SplitLayout layout)
        {
            if (activeCount <= 1)
                return new Rect(0f, 0f, 1f, 1f);

            SplitLayout eff = SplitScreenState.GetEffectiveLayout(activeCount);

            if (activeCount == 2)
            {
                if (eff == SplitLayout.TwoP_Vertical_LeftRight)
                {
                    return slotIndex == 0
                        ? new Rect(0f, 0f, 0.5f, 1f)
                        : new Rect(0.5f, 0f, 0.5f, 1f);
                }
                // Horizontal Top/Bottom
                return slotIndex == 0
                    ? new Rect(0f, 0.5f, 1f, 0.5f)
                    : new Rect(0f, 0f, 1f, 0.5f);
            }

            if (activeCount == 3)
            {
                if (eff == SplitLayout.ThreeP_OneTop_TwoBottom)
                {
                    if (slotIndex == 0) return new Rect(0f, 0.5f, 1f, 0.5f);   // Top wide
                    if (slotIndex == 1) return new Rect(0f, 0f, 0.5f, 0.5f);   // Bottom left
                    return new Rect(0.5f, 0f, 0.5f, 0.5f);                     // Bottom right
                }
                if (eff == SplitLayout.Grid_2x2)
                {
                    if (slotIndex == 0) return new Rect(0f, 0.5f, 0.5f, 0.5f);   // Top left
                    if (slotIndex == 1) return new Rect(0.5f, 0.5f, 0.5f, 0.5f); // Top right
                    return new Rect(0f, 0f, 0.5f, 0.5f);                         // Bottom left (bottom right cleared)
                }
                // Default 3P: 2 Top + 1 Wide Bottom (100% screen coverage)
                if (slotIndex == 0) return new Rect(0f, 0.5f, 0.5f, 0.5f);     // Top left
                if (slotIndex == 1) return new Rect(0.5f, 0.5f, 0.5f, 0.5f);   // Top right
                return new Rect(0f, 0f, 1f, 0.5f);                             // Bottom wide
            }

            // 4 Players: 2x2 Grid
            switch (slotIndex)
            {
                case 0: return new Rect(0f, 0.5f, 0.5f, 0.5f);   // Top left
                case 1: return new Rect(0.5f, 0.5f, 0.5f, 0.5f); // Top right
                case 2: return new Rect(0f, 0f, 0.5f, 0.5f);     // Bottom left
                default: return new Rect(0.5f, 0f, 0.5f, 0.5f);  // Bottom right
            }
        }

        public static void EnsureBackgroundClearCamera(bool active)
        {
            if (active)
            {
                if (_bgClearCam == null)
                {
                    GameObject go = new GameObject("SplitScreen_BackgroundClearCam");
                    UnityEngine.Object.DontDestroyOnLoad(go);
                    _bgClearCam = go.AddComponent<Camera>();
                    _bgClearCam.depth = -100f;
                    _bgClearCam.clearFlags = CameraClearFlags.SolidColor;
                    _bgClearCam.backgroundColor = new Color(0.03f, 0.03f, 0.04f, 1f);
                    _bgClearCam.cullingMask = 0;
                    _bgClearCam.rect = new Rect(0f, 0f, 1f, 1f);
                    _bgClearCam.allowHDR = false;
                    _bgClearCam.allowMSAA = false;
                }
                _bgClearCam.enabled = true;
            }
            else if (_bgClearCam != null)
            {
                _bgClearCam.enabled = false;
            }
        }

        /// <summary>
        /// Fast O(1) render & quality reset used when exiting a match to Main Menu (skips expensive
        /// Resources.FindObjectsOfTypeAll&lt;Texture&gt;() inside SetMipmapBias(0f) that froze USB HDD installs on exit!).
        /// </summary>
        public static void ResetQualityForWorldExit()
        {
            if (_savedDynamicResValid)
            {
                GameRenderManager.dynamicIsEnabled = _savedDynamicResEnabled;
                _savedDynamicResValid = false;
            }
            if (_savedQualityValid)
            {
                QualitySettings.anisotropicFiltering = _savedAniso;
                GameRenderManager.TextureMipmapLimit = _savedMipLimit;
                QualitySettings.vSyncCount = _savedVSyncCount;
                Application.targetFrameRate = _savedTargetFrameRate;
                if (!SplitScreenState.PerformancePreset)
                {
                    QualitySettings.shadowCascades = _savedAutoCascades;
                    QualitySettings.shadowDistance = _savedAutoShadowDist;
                    QualitySettings.pixelLightCount = _savedAutoPixelLights;
                }
                _savedQualityValid = false;
            }
            _mipmapBiasApplied = false;
            _wasSplitActive = false;
            if (OcclusionManager.Instance != null)
            {
                try { OcclusionManager.Instance.SetMultipleCameras(false); } catch { }
            }
            EnsureBackgroundClearCamera(false);
            InvalidateRigCache();
        }

        public static void SyncRenderPipelineState()
        {
            int count = SplitScreenState.ActivePlayerCount;
            bool splitActive = count > 1;

            // Zero interference with normal 1P full-screen rendering when not transitioning out of split-screen
            if (!splitActive && !_wasSplitActive)
            {
                return;
            }

            if (splitActive)
            {
                if (!_savedDynamicResValid)
                {
                    _savedDynamicResEnabled = GameRenderManager.dynamicIsEnabled;
                    _savedDynamicResValid = true;
                }
                GameRenderManager.dynamicIsEnabled = false;

                if (!_savedQualityValid)
                {
                    _savedAniso = QualitySettings.anisotropicFiltering;
                    _savedMipLimit = GameRenderManager.TextureMipmapLimit;
                    _savedVSyncCount = QualitySettings.vSyncCount;
                    _savedTargetFrameRate = Application.targetFrameRate;
                    _savedAutoCascades = QualitySettings.shadowCascades;
                    _savedAutoShadowDist = QualitySettings.shadowDistance;
                    _savedAutoPixelLights = QualitySettings.pixelLightCount;
                    _savedQualityValid = true;
                }
                QualitySettings.anisotropicFiltering = AnisotropicFiltering.ForceEnable;
                GameRenderManager.TextureMipmapLimit = 0;

                // Prevent VSync step-down sleep stalls AND do NOT artificially cap targetFrameRate to 60/75 Hz
                // when user has FPS Limit set to Disabled (-1)! Lets full CPU/GPU headroom push maximum FPS.
                QualitySettings.vSyncCount = 0;
                int userFpsLimit = GamePrefs.GetInt(EnumGamePrefs.OptionsGfxLimitFpsInGame);
                Application.targetFrameRate = userFpsLimit > 0 ? userFpsLimit : -1;

                // Automatic smart multi-camera CPU draw-call scaling (cuts 16 shadow passes/frame in 4P down to 4 without removing any geometry or textures!)
                if (!SplitScreenState.PerformancePreset)
                {
                    if (count >= 3)
                    {
                        QualitySettings.shadowCascades = 1;
                        QualitySettings.shadowDistance = Mathf.Min(_savedAutoShadowDist, count >= 4 ? 42f : 52f);
                        QualitySettings.pixelLightCount = Mathf.Min(_savedAutoPixelLights, 2);
                    }
                    else
                    {
                        QualitySettings.shadowCascades = Mathf.Min(_savedAutoCascades, 2);
                        QualitySettings.shadowDistance = _savedAutoShadowDist;
                        QualitySettings.pixelLightCount = _savedAutoPixelLights;
                    }
                }

                // Use TFP's native multi-camera switch: properly updates _ChunkTransparentOcclusionDisabled
                // shader float AND calls SetRenderersEnabled(true) so houses/POIs/textures never disappear!
                if (OcclusionManager.Instance != null)
                {
                    OcclusionManager.Instance.SetMultipleCameras(true);
                }
                _wasSplitActive = true;
            }
            else
            {
                // Transitioning from split-screen back to 1P
                if (_savedDynamicResValid)
                {
                    GameRenderManager.dynamicIsEnabled = _savedDynamicResEnabled;
                    _savedDynamicResValid = false;
                }
                if (_savedQualityValid)
                {
                    QualitySettings.anisotropicFiltering = _savedAniso;
                    GameRenderManager.TextureMipmapLimit = _savedMipLimit;
                    QualitySettings.vSyncCount = _savedVSyncCount;
                    Application.targetFrameRate = _savedTargetFrameRate;
                    if (!SplitScreenState.PerformancePreset)
                    {
                        QualitySettings.shadowCascades = _savedAutoCascades;
                        QualitySettings.shadowDistance = _savedAutoShadowDist;
                        QualitySettings.pixelLightCount = _savedAutoPixelLights;
                    }
                    _savedQualityValid = false;
                }
                _mipmapBiasApplied = false;
                if (OcclusionManager.Instance != null)
                {
                    OcclusionManager.Instance.SetMultipleCameras(false);
                }
                // Restore Player 1 rig visibility & original user AA/Upscaling settings when returning to 1P
                var p1Slot = SplitScreenInput.GetSlot(0);
                if (p1Slot != null && p1Slot.Entity != null)
                {
                    if (p1Slot.Entity.emodel is EModelSDCS p1Sdcs)
                    {
                        SetRigRenderersEnabled(p1Sdcs.baseRig, !p1Slot.Entity.bFirstPersonView);
                        SetRigRenderersEnabled(p1Sdcs.baseRigFP, p1Slot.Entity.bFirstPersonView);
                    }
                    if (p1Slot.Entity.renderManager != null)
                    {
                        try
                        {
                            p1Slot.Entity.renderManager.SetMipmapBias(0f);
                            p1Slot.Entity.renderManager.ApplyCameraOptions();
                        }
                        catch { }
                    }
                }
                InvalidateRigCache();
                _wasSplitActive = false;
            }

            // Ensure background clear camera is enabled for split-screen (especially 3P 2x2 unused quadrant)
            EnsureBackgroundClearCamera(splitActive);

            // Toggle FinalCamera & enforce 100% identical crisp 1:1 native resolution (no FSR/DLSS half-res blur!) on all players
            bool applyMipNow = splitActive && !_mipmapBiasApplied;
            for (int s = 0; s < SplitScreenState.MaxPlayers; s++)
            {
                var slot = SplitScreenInput.GetSlot(s);
                if (slot == null || slot.Entity == null) continue;

                var ent = slot.Entity;
                if (splitActive && ent.renderManager != null)
                {
                    EnforceCrispNativeAntialiasing(ent.renderManager, applyMipNow);
                    if (applyMipNow)
                    {
                        _mipmapBiasApplied = true;
                        applyMipNow = false;
                    }
                }
                if (ent.playerCamera != null && splitActive && ent.playerCamera.targetTexture != null)
                {
                    ent.playerCamera.targetTexture = null;
                }
                if (ent.finalCamera != null && ent.finalCamera != ent.playerCamera)
                {
                    ent.finalCamera.enabled = !splitActive;
                }
            }
        }

        public static void EnforceCrispNativeAntialiasing(GameRenderManager rm, bool forceMipBias = false)
        {
            if (rm == null || SplitScreenState.ActivePlayerCount <= 1) return;
            try
            {
                // Disable half-res dynamic RTs and FSR/DLSS upscalers (which assume a full-screen 0..1 rect
                // and make split-screen panes blurry!) and apply crisp native 1:1 sharpening to EVERY player.
                rm.DynamicResolutionDestroyRT();
                rm.upscalingEnabled = false;

                if (forceMipBias)
                {
                    rm.SetMipmapBias(-0.5f);
                }

                if (rm.layer != null)
                {
                    int userAa = GamePrefs.GetInt(EnumGamePrefs.OptionsGfxAA);
                    // 0=Off, 1=FXAA, 2=SMAA Med, 3=SMAA High, 4=TAA (keep 0..4 crisp; replace 5+ FSR/DLSS/XeSS with SMAA High)
                    int crispAa = (userAa >= 0 && userAa <= 4) ? userAa : 3;
                    rm.SetAntialiasing(crispAa, 0.85f, rm.layer);
                    if (crispAa == 4 && rm.layer.temporalAntialiasing != null)
                    {
                        rm.layer.temporalAntialiasing.sharpness = 0.85f;
                    }
                }

                if (rm.player != null && rm.player.playerCamera != null)
                {
                    var vol = rm.player.playerCamera.GetComponent<PostProcessVolume>();
                    if (vol != null && vol.profile != null)
                    {
                        MotionBlur mb;
                        if (vol.profile.TryGetSettings(out mb) && mb != null)
                        {
                            mb.enabled.Override(false);
                        }
                        DepthOfField dof;
                        if (vol.profile.TryGetSettings(out dof) && dof != null)
                        {
                            dof.enabled.Override(false);
                        }
                        ScreenSpaceReflections ssr;
                        if (vol.profile.TryGetSettings(out ssr) && ssr != null)
                        {
                            if (SplitScreenState.ActivePlayerCount >= 3)
                            {
                                // Skip 4x raymarched SSR on 960x540 quarter-panes for huge FPS boost
                                ssr.enabled.Override(false);
                            }
                            else if (ssr.enabled.value)
                            {
                                ssr.resolution.Override(ScreenSpaceReflectionResolution.Downsampled);
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warning("[NativeSplitScreen] EnforceCrispNativeAntialiasing warning: " + ex.Message);
            }
        }

        public static void RefreshAllViewportsAndUIs()
        {
            SplitScreenInput.EnsurePrimaryRegistered();
            SyncRenderPipelineState();

            int activeCount = SplitScreenState.ActivePlayerCount;
            _lastScreenW = Screen.width;
            _lastScreenH = Screen.height;

            // GUI(Menu) shares its Camera with GUI(Player1)! Keep it at Player 1's viewport & depth 1.02f
            // during gameplay, and expand to full-screen (depth 5f) ONLY when a GUI(Menu) modal (e.g. Options) is open!
            if (LocalPlayerUI.primaryUI != null && LocalPlayerUI.primaryUI.camera != null)
            {
                bool menuModal = LocalPlayerUI.primaryUI.windowManager != null
                    && LocalPlayerUI.primaryUI.windowManager.IsModalWindowOpen();
                Rect p1Vp = GetViewport(0, activeCount, SplitScreenState.Layout);
                LocalPlayerUI.primaryUI.camera.rect = menuModal ? new Rect(0f, 0f, 1f, 1f) : p1Vp;
                LocalPlayerUI.primaryUI.camera.depth = menuModal ? 5f : 1.02f;
                SplitScreenSpawner.BindAllAnchorsToOwnCamera(LocalPlayerUI.primaryUI);
            }

            for (int s = 0; s < SplitScreenState.MaxPlayers; s++)
            {
                var slot = SplitScreenInput.GetSlot(s);
                if (slot == null) continue;

                Rect vp = GetViewport(s, activeCount, SplitScreenState.Layout);

                if (slot.PlayerUI != null)
                {
                    Camera uiCam = slot.PlayerUI.camera;
                    if (uiCam != null)
                    {
                        uiCam.rect = vp;
                        // Guarantee secondary UI cameras never sit at (0,0,0) overlapping Player 1's UI!
                        if (s > 0 && LocalPlayerUI.primaryUI != null && LocalPlayerUI.primaryUI.camera != null)
                        {
                            uiCam.transform.position = LocalPlayerUI.primaryUI.camera.transform.position + new Vector3(s * 250f, 0f, 0f);
                        }
                    }

                    if (slot.PlayerUI.mXUi != null)
                    {
                        SplitScreenSpawner.BindAllAnchorsToOwnCamera(slot.PlayerUI);

                        float targetScale = activeCount <= 1
                            ? -1f
                            : ComputeXUiScale(vp, SplitScreenState.HudScaleMultiplier);
                        slot.PlayerUI.mXUi.SetScale(targetScale);
                        slot.PlayerUI.mXUi.updateAnchors();
                        SplitScreenSpawner.BindAllAnchorsToOwnCamera(slot.PlayerUI);
                        slot.PlayerUI.mXUi.RecenterWindowGroup(null, true);
                    }

                    // Keep NGUI UIRect anchors tight inside each viewport
                    if (slot.PlayerUI.mCursorController != null)
                    {
                        slot.PlayerUI.mCursorController.RefreshBounds();
                    }
                }

                if (slot.Entity != null)
                {
                    ApplyCameraRectsOnHierarchy(slot.Entity.transform, vp, activeCount);
                }
            }
        }

        public static float GetTargetXUiScale(XUi xui)
        {
            if (xui == null || xui.playerUI == null)
                return -1f;
            bool isSecondary = SplitScreenInput.IsSecondaryUI(xui.playerUI);
            if (SplitScreenState.ActivePlayerCount <= 1 && !isSecondary)
                return -1f;
            int effCount = isSecondary ? Mathf.Max(2, SplitScreenState.ActivePlayerCount) : SplitScreenState.ActivePlayerCount;
            int slotIdx = SplitScreenInput.GetSlotIndexForUI(xui.playerUI);
            if (slotIdx < 0) slotIdx = isSecondary ? 1 : 0;
            Rect vp = GetViewport(slotIdx, effCount, SplitScreenState.Layout);
            return ComputeXUiScale(vp, SplitScreenState.HudScaleMultiplier);
        }

        private static float ComputeXUiScale(Rect vp, float userMultiplier)
        {
            // NGUI's orthographic UI camera (orthographicSize=1) ALREADY scales 1080 vertical NGUI units
            // proportionally to vp.height (so vp.height=0.5 renders at 0.5x screen pixels with 1:1 square icons!).
            // Therefore half-height panes (Top/Bottom & 2x2) need ~1.0x XUi local scale (never tiny 0.58x!),
            // whereas tall narrow Left/Right panes (vp.width=0.5, vp.height=1.0 -> 960 NGUI units wide) need ~0.62x!
            float normMult = userMultiplier / 0.85f; // 0.85 default config -> 1.0 normalized
            float baseScale;
            if (vp.height <= 0.55f)
            {
                baseScale = vp.width <= 0.55f ? 0.92f : 0.98f;
            }
            else if (vp.width <= 0.55f)
            {
                baseScale = 0.60f;
            }
            else
            {
                baseScale = 1.0f;
            }
            return Mathf.Clamp(baseScale * normMult, 0.50f, 1.25f);
        }

        private static void ApplyCameraRectsOnHierarchy(Transform root, Rect vp, int activeCount)
        {
            if (root == null) return;
            Camera[] cams = root.GetComponentsInChildren<Camera>(true);
            for (int i = 0; i < cams.Length; i++)
            {
                Camera cam = cams[i];
                if (cam == null) continue;
                bool isFinalCam = cam.gameObject.name == "FinalCamera";
                if (!isFinalCam && activeCount > 1 && cam.targetTexture != null)
                {
                    cam.targetTexture = null;
                }
                // Always apply rect to FinalCamera too so EntityPlayerLocal.GetCrosshairPosition2D()
                // centers each player's crosshair inside their own split-screen pane!
                cam.rect = vp;
            }
        }

        public static void CheckResolutionChanged()
        {
            if (SplitScreenState.ActivePlayerCount <= 1) return;
            if (Screen.width != _lastScreenW || Screen.height != _lastScreenH)
            {
                RefreshAllViewportsAndUIs();
            }
        }

        public static void ApplyCameraPatch(LocalPlayerCamera lpc)
        {
            if (lpc == null) return;
            int activeCount = SplitScreenState.ActivePlayerCount;
            if (activeCount <= 1) return;

            LocalPlayerUI pui = lpc.playerUI;
            if (pui == null && lpc.entityPlayerLocal != null)
            {
                pui = lpc.entityPlayerLocal.playerUI;
            }
            if (pui == null) return;

            int slotIdx = SplitScreenInput.GetSlotIndexForUI(pui);
            if (slotIdx < 0) return;

            Camera cam = lpc.camera != null ? lpc.camera : (lpc.camera = lpc.GetComponent<Camera>());
            if (cam == null) return;

            Rect vp = GetViewport(slotIdx, activeCount, SplitScreenState.Layout);
            if (lpc.cameraType != LocalPlayerCamera.CameraType.UI && cam.targetTexture != null)
            {
                cam.targetTexture = null;
            }
            cam.rect = vp;

            // Keep both wide panes (32:9 Top/Bottom) and tall narrow panes (960x1080 Left/Right) proportional
            // without 125-degree fish-eye shrinkage on doors/objects, while preserving weapon ADS & scope zoom!
            if (lpc.cameraType == LocalPlayerCamera.CameraType.Main && SplitScreenState.ComfortWideFov)
            {
                float pixelW = Screen.width * vp.width;
                float pixelH = Screen.height * vp.height;
                if (pixelH > 1f)
                {
                    float aspect = pixelW / pixelH;
                    EntityPlayerLocal owner = lpc.entityPlayerLocal ?? pui.entityPlayer;
                    bool isZoomOrOverride = owner != null && (owner.AimingGun || owner.bLerpCameraFlag || owner.OverrideFOV != -1f);

                    if (aspect >= 2.2f)
                    {
                        float targetFov = Mathf.Clamp(SplitScreenState.WidePaneFov, 35f, 75f);
                        if (isZoomOrOverride)
                        {
                            // Keep scopes (e.g. 15-25 deg) untouched; ensure iron-sights still zoom in smoothly below targetFov
                            if (owner.AimingGun && !owner.bLerpCameraFlag && owner.OverrideFOV == -1f && cam.fieldOfView > targetFov * 0.90f)
                            {
                                cam.fieldOfView = targetFov * 0.86f;
                            }
                        }
                        else
                        {
                            float baseFov = owner != null ? Mathf.Max(45f, (float)owner.GetCameraFOV()) : 65f;
                            float sprintRatio = cam.fieldOfView >= baseFov - 1f
                                ? Mathf.Clamp(cam.fieldOfView / baseFov, 1f, 1.15f)
                                : 1f;
                            cam.fieldOfView = Mathf.Clamp(targetFov * sprintRatio, 35f, 80f);
                        }
                    }
                    else if (aspect <= 1.05f && !isZoomOrOverride)
                    {
                        cam.fieldOfView = Mathf.Max(cam.fieldOfView, 74f);
                    }
                }
            }
        }

        public static void DrawDividerLinesAndLabels()
        {
            int count = SplitScreenState.ActivePlayerCount;
            if (count <= 1) return;

            if (_dividerTex == null)
            {
                _dividerTex = new Texture2D(1, 1);
                _dividerTex.SetPixel(0, 0, new Color(0.06f, 0.06f, 0.08f, 0.95f));
                _dividerTex.Apply();
            }

            float w = Screen.width;
            float h = Screen.height;
            float t = 3f;
            SplitLayout eff = SplitScreenState.GetEffectiveLayout(count);

            if (count == 2)
            {
                if (eff == SplitLayout.TwoP_Vertical_LeftRight)
                    GUI.DrawTexture(new Rect(w * 0.5f - t * 0.5f, 0f, t, h), _dividerTex);
                else
                    GUI.DrawTexture(new Rect(0f, h * 0.5f - t * 0.5f, w, t), _dividerTex);
            }
            else if (count == 3)
            {
                // Horizontal center line for all 3P layouts
                GUI.DrawTexture(new Rect(0f, h * 0.5f - t * 0.5f, w, t), _dividerTex);
                if (eff == SplitLayout.ThreeP_OneTop_TwoBottom)
                {
                    GUI.DrawTexture(new Rect(w * 0.5f - t * 0.5f, h * 0.5f, t, h * 0.5f), _dividerTex);
                }
                else if (eff == SplitLayout.Grid_2x2)
                {
                    GUI.DrawTexture(new Rect(w * 0.5f - t * 0.5f, 0f, t, h), _dividerTex);
                }
                else
                {
                    // 2 Top + 1 Wide Bottom (vertical divider only on top half)
                    GUI.DrawTexture(new Rect(w * 0.5f - t * 0.5f, 0f, t, h * 0.5f), _dividerTex);
                }
            }
            else
            {
                GUI.DrawTexture(new Rect(0f, h * 0.5f - t * 0.5f, w, t), _dividerTex);
                GUI.DrawTexture(new Rect(w * 0.5f - t * 0.5f, 0f, t, h), _dividerTex);
            }

            // Small player badge in top-left corner of each pane (convert Unity bottom-origin Y to GUI top-origin Y)
            GUIStyle badgeStyle = new GUIStyle(GUI.skin.label);
            badgeStyle.fontSize = 11;
            badgeStyle.fontStyle = FontStyle.Bold;
            badgeStyle.normal.textColor = new Color(1f, 0.92f, 0.55f, 0.85f);

            for (int s = 0; s < SplitScreenState.MaxPlayers; s++)
            {
                var slot = SplitScreenInput.GetSlot(s);
                if (slot == null || slot.Entity == null) continue;

                Rect vp = GetViewport(s, count, SplitScreenState.Layout);
                float gx = vp.x * w + 8f;
                float gy = (1f - (vp.y + vp.height)) * h + 6f;
                GUI.Label(new Rect(gx, gy, 56f, 20f), "J" + (s + 1), badgeStyle);
            }
        }
    }

    // ==================== HARMONY PATCHES ====================

    [HarmonyPatch(typeof(GameRenderManager), nameof(GameRenderManager.DynamicResolutionRender))]
    public static class Patch_GameRenderManager_DynamicResolutionRender
    {
        public static bool Prefix()
        {
            // Skip full-screen Graphics.Blit when multiple split-screen cameras render directly to screen rects
            return SplitScreenState.ActivePlayerCount <= 1;
        }
    }

    [HarmonyPatch(typeof(GameManager), "UpdateFPSCap")]
    public static class Patch_GameManager_UpdateFPSCap
    {
        public static void Postfix()
        {
            if (SplitScreenState.ActivePlayerCount > 1)
            {
                QualitySettings.vSyncCount = 0;
                int userFpsLimit = GamePrefs.GetInt(EnumGamePrefs.OptionsGfxLimitFpsInGame);
                int want = userFpsLimit > 0 ? userFpsLimit : -1;
                if (Application.targetFrameRate != want)
                {
                    Application.targetFrameRate = want;
                }
            }
        }
    }

    [HarmonyPatch(typeof(GameRenderManager), nameof(GameRenderManager.ApplyCameraOptions), new Type[0])]
    public static class Patch_GameRenderManager_ApplyCameraOptions
    {
        public static void Postfix(GameRenderManager __instance)
        {
            if (SplitScreenState.ActivePlayerCount > 1 && __instance != null)
            {
                // Avoid re-running expensive SetMipmapBias (FindObjectsOfTypeAll<Texture>) on every camera option update
                SplitScreenViewports.EnforceCrispNativeAntialiasing(__instance, false);
                if (__instance.player != null && __instance.player.playerCamera != null)
                {
                    var lpc = __instance.player.playerCamera.GetComponent<LocalPlayerCamera>();
                    if (lpc != null)
                    {
                        SplitScreenViewports.ApplyCameraPatch(lpc);
                    }
                }
            }
        }
    }

    [HarmonyPatch(typeof(PostProcessLayer), nameof(PostProcessLayer.Render))]
    public static class Patch_PostProcessLayer_Render
    {
        public static void Prefix(PostProcessLayer __instance, out ScreenEffects __state)
        {
            __state = ScreenEffects.Instance;
            if (SplitScreenState.ActivePlayerCount > 1 && __instance != null)
            {
                ScreenEffects sem;
                if (!SplitScreenViewports.PostProcessEffectCache.TryGetValue(__instance, out sem) || sem == null)
                {
                    var owner = __instance.GetComponentInParent<EntityPlayerLocal>();
                    sem = owner != null ? owner.ScreenEffectManager : null;
                    if (sem != null)
                    {
                        SplitScreenViewports.PostProcessEffectCache[__instance] = sem;
                    }
                }
                if (sem != null)
                {
                    ScreenEffects.Instance = sem;
                }
            }
        }

        public static void Finalizer(ScreenEffects __state)
        {
            if (__state != null)
            {
                ScreenEffects.Instance = __state;
            }
        }
    }

    [HarmonyPatch(typeof(ScreenEffects), nameof(ScreenEffects.SetScreenEffect))]
    public static class Patch_ScreenEffects_SetScreenEffect
    {
        public static void Prefix(ScreenEffects __instance, string _name, ref float _intensity)
        {
            if (SplitScreenState.ActivePlayerCount <= 1) return;

            // Prevent full-screen black death fade ("Dead") and black-and-white spawn-in filter ("VibrantDeSat")
            // from sticking on split-screen players!
            if (_name == "Dead" || _name == "VibrantDeSat")
            {
                _intensity = 0f;
                return;
            }

            // Note: ScreenEffects lives on cameraTransform.gameObject (a child of EntityPlayerLocal), so use GetComponentInParent!
            if (_name == "Dying" && __instance != null)
            {
                var owner = __instance.GetComponentInParent<EntityPlayerLocal>();
                if (owner != null && !owner.IsDead() && owner.Health >= 45)
                {
                    _intensity = 0f;
                }
            }
        }
    }

    [HarmonyPatch(typeof(LocalPlayerCamera), nameof(LocalPlayerCamera.ModifyCameraProperties))]
    public static class Patch_LocalPlayerCamera_ModifyCameraProperties
    {
        public static bool Prefix(LocalPlayerCamera __instance)
        {
            if (__instance == null) return false;
            if (__instance.camera == null)
            {
                __instance.camera = __instance.GetComponent<Camera>();
                if (__instance.camera == null) return false;
            }
            return true;
        }

        public static void Postfix(LocalPlayerCamera __instance)
        {
            SplitScreenViewports.ApplyCameraPatch(__instance);
        }
    }

    [HarmonyPatch(typeof(LocalPlayerCamera), nameof(LocalPlayerCamera.OnPreCull))]
    public static class Patch_LocalPlayerCamera_OnPreCull
    {
        public static void Postfix(LocalPlayerCamera __instance)
        {
            SplitScreenViewports.ApplyCameraPatch(__instance);
        }
    }

    // ==================== FULL 3RD-PERSON RIGS BETWEEN SPLIT-SCREEN PLAYERS ====================

    [HarmonyPatch(typeof(SDCSUtils), nameof(SDCSUtils.CreateVizTP))]
    public static class Patch_SDCSUtils_CreateVizTP
    {
        public static void Prefix([HarmonyArgument(3)] EntityAlive entity, [HarmonyArgument(4)] ref bool isFPV)
        {
            if (entity is EntityPlayerLocal)
            {
                // Always build full 3rd-person rig (head, face, eyes, hair, clothes/armor) so other
                // split-screen cameras never see a headless/naked body!
                isFPV = false;
            }
        }
    }

    [HarmonyPatch(typeof(AvatarLocalPlayerController), "LateUpdate")]
    public static class Patch_AvatarLocalPlayerController_LateUpdate
    {
        public static void Postfix(AvatarLocalPlayerController __instance)
        {
            if (SplitScreenState.ActivePlayerCount > 1 && __instance != null && __instance.CharacterBody != null)
            {
                // NEVER override ragdoll physics on a dead/downed player (prevents standing corpse bug on death!)
                if (__instance.CharacterBody.RagdollActive) return;
                var ent = __instance.GetComponentInParent<EntityAlive>();
                if (ent != null && (ent.IsDead() || ent.bDead || (ent.emodel != null && ent.emodel.IsRagdollActive)))
                {
                    return;
                }

                // Keep 3rd-person Animator running smoothly at all angles for other living split-screen cameras
                var anim = __instance.CharacterBody.Animator;
                if (anim != null)
                {
                    if (!anim.enabled) anim.enabled = true;
                    if (anim.cullingMode != AnimatorCullingMode.AlwaysAnimate)
                    {
                        anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                    }
                }
            }
        }
    }

    [HarmonyPatch(typeof(XUi), nameof(XUi.SetScale))]
    public static class Patch_XUi_SetScale
    {
        public static void Prefix(XUi __instance, ref float _scale)
        {
            bool isSecondary = __instance != null && SplitScreenInput.IsSecondaryUI(__instance.playerUI);
            if ((SplitScreenState.ActivePlayerCount > 1 || isSecondary) && _scale <= 0f)
            {
                // Intercept delayedScaleUpdate() / XUi.Instantiate(-1f) so secondary & primary XUi scales
                // NEVER jump back to full-screen 1.22x size and push the toolbelt off-screen!
                float target = SplitScreenViewports.GetTargetXUiScale(__instance);
                if (target > 0f)
                {
                    _scale = target;
                }
            }
        }
    }

    [HarmonyPatch(typeof(EModelSDCS), nameof(EModelSDCS.GenerateMeshes))]
    public static class Patch_EModelSDCS_GenerateMeshes
    {
        public static void Postfix(EModelSDCS __instance)
        {
            if (__instance != null)
            {
                SplitScreenViewports.InvalidateRigCache(__instance.baseRig);
                SplitScreenViewports.InvalidateRigCache(__instance.baseRigFP);
            }
        }
    }

    [HarmonyPatch(typeof(EModelSDCS), nameof(EModelSDCS.UpdateEquipment))]
    public static class Patch_EModelSDCS_UpdateEquipment
    {
        public static void Postfix(EModelSDCS __instance)
        {
            if (__instance != null)
            {
                SplitScreenViewports.InvalidateRigCache(__instance.baseRig);
                SplitScreenViewports.InvalidateRigCache(__instance.baseRigFP);
            }
        }
    }
}
