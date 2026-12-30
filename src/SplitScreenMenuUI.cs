using System;
using System.Collections.Generic;
using HarmonyLib;
using InControl;
using UnityEngine;

namespace SevenDaysSplitScreen
{
    public static class SplitScreenMenuUI
    {
        private static Rect _windowRect = new Rect(60f, 50f, 580f, 680f);
        private static Vector2 _scrollPos = Vector2.zero;
        private static GUIStyle _titleStyle;
        private static GUIStyle _headerStyle;
        private static GUIStyle _subStyle;
        private static GUIStyle _readyStyle;
        private static GUIStyle _warnStyle;
        private static GUIStyle _btnActiveStyle;
        private static GUIStyle _bannerStyle;
        private static GUIStyle _boxStyle;
        private static Texture2D _darkBgTex;
        private static Texture2D _accentBgTex;
        private static bool _stylesReady = false;

        private static float _comboHoldTime = 0f;
        private static bool _comboFired = false;
        private static float _bannerEndTime = 0f;
        private static bool _strippedVanillaF7 = false;

        // Track native Main Menu button for live language updates
        private static XUiC_Button _mainMenuBtn;

        // Controller D-Pad quick-navigation index inside the F7 menu (0..6)
        private static int _padFocusIndex = 0;
        private static float _padNavCooldown = 0f;
        private static readonly string[] PadNavIds = new string[]
        {
            "1J", "2J", "3J", "4J", "mode", "layout", "close"
        };

        public static void RegisterMainMenuButton(XUiC_Button btn)
        {
            _mainMenuBtn = btn;
            UpdateMainMenuButtonText();
        }

        public static void UpdateMainMenuButtonText()
        {
            try
            {
                if (_mainMenuBtn == null) return;
                if (_mainMenuBtn.ViewComponent is XUiV_Label lbl)
                {
                    lbl.Text = SplitScreenState.T("main_menu_btn");
                }
            }
            catch { }
        }

        public static void TriggerDropInBanner(float seconds = 14f)
        {
            _bannerEndTime = Time.realtimeSinceStartup + seconds;
        }

        public static void OpenMenu()
        {
            if (!SplitScreenState.MenuOpen)
            {
                ToggleMenu();
            }
        }

        public static void StripF7FromVanillaSwitchHUD(PlayerActionsGlobal pag = null)
        {
            try
            {
                if (pag == null) pag = PlayerActionsGlobal.Instance;
                if (pag == null || pag.SwitchHUD == null || pag.SwitchHUD.Bindings == null) return;

                List<BindingSource> toRemove = null;
                for (int i = 0; i < pag.SwitchHUD.Bindings.Count; i++)
                {
                    if (pag.SwitchHUD.Bindings[i] is KeyBindingSource kbs && kbs.Control == new KeyCombo(Key.F7))
                    {
                        if (toRemove == null) toRemove = new List<BindingSource>();
                        toRemove.Add(kbs);
                    }
                }
                if (toRemove != null)
                {
                    for (int i = 0; i < toRemove.Count; i++)
                    {
                        pag.SwitchHUD.RemoveBinding(toRemove[i]);
                    }
                }
                _strippedVanillaF7 = true;
            }
            catch { }
        }

        public static void EnsureAllPlayerHUDsEnabled()
        {
            try
            {
                if (LocalPlayerUI.primaryUI != null && LocalPlayerUI.primaryUI.windowManager != null)
                {
                    if (LocalPlayerUI.primaryUI.windowManager.IsFullHUDDisabled() || LocalPlayerUI.primaryUI.windowManager.IsHUDPartialHidden())
                    {
                        LocalPlayerUI.primaryUI.windowManager.ReEnableHUD();
                    }
                }
                for (int s = 0; s < SplitScreenState.MaxPlayers; s++)
                {
                    var slot = SplitScreenInput.GetSlot(s);
                    var pui = slot != null ? slot.PlayerUI : null;
                    if (pui != null && pui.windowManager != null)
                    {
                        if (pui.windowManager.IsFullHUDDisabled() || pui.windowManager.IsHUDPartialHidden())
                        {
                            pui.windowManager.ReEnableHUD();
                        }
                    }
                }
                var gm = GameManager.Instance;
                var p1 = (gm != null && gm.World != null) ? (gm.myEntityPlayerLocal ?? gm.World.GetPrimaryPlayer()) : null;
                if (p1 != null && p1.playerUI != null && p1.playerUI.windowManager != null)
                {
                    if (p1.playerUI.windowManager.IsFullHUDDisabled() || p1.playerUI.windowManager.IsHUDPartialHidden())
                    {
                        p1.playerUI.windowManager.ReEnableHUD();
                    }
                }
            }
            catch { }
        }

        public static void ToggleMenu()
        {
            StripF7FromVanillaSwitchHUD();
            EnsureAllPlayerHUDsEnabled();
            SplitScreenState.MenuOpen = !SplitScreenState.MenuOpen;
            if (SplitScreenState.MenuOpen)
            {
                Cursor.visible = true;
                Cursor.lockState = CursorLockMode.None;
                CenterWindow();
            }
            else
            {
                SplitScreenState.SaveConfig();
                UpdateMainMenuButtonText();
                EnsureAllPlayerHUDsEnabled();
            }
        }

        private static void CenterWindow()
        {
            float w = Mathf.Min(600f, Screen.width - 40f);
            float h = Mathf.Min(700f, Screen.height - 40f);
            _windowRect = new Rect((Screen.width - w) * 0.5f, (Screen.height - h) * 0.5f, w, h);
        }

        public static void PollShortcuts()
        {
            if (!_strippedVanillaF7 && PlayerActionsGlobal.Instance != null)
            {
                StripF7FromVanillaSwitchHUD(PlayerActionsGlobal.Instance);
            }

            if (Input.GetKeyDown(KeyCode.F7) && !Input.GetKey(KeyCode.LeftAlt) && !Input.GetKey(KeyCode.RightAlt))
            {
                ToggleMenu();
                return;
            }

            if (_padNavCooldown > 0f)
            {
                _padNavCooldown -= Time.unscaledDeltaTime;
            }

            var devices = SplitScreenInput.GetConnectedDevices();
            bool anyCombo = false;

            for (int i = 0; i < devices.Count; i++)
            {
                var d = devices[i];
                if (d == null || !d.IsAttached) continue;

                // Open/Close shortcut: Hold Select/View/LB + Start/Menu for 0.45s
                bool start = d.Command != null && d.Command.IsPressed;
                bool viewOrLB = (d.LeftBumper != null && d.LeftBumper.IsPressed)
                    || d.GetControl(InputControlType.Select).IsPressed
                    || d.GetControl(InputControlType.Back).IsPressed
                    || d.GetControl(InputControlType.View).IsPressed
                    || d.GetControl(InputControlType.Share).IsPressed;
                if (start && viewOrLB)
                {
                    anyCombo = true;
                }

                // Controller navigation when Split-Screen Menu is open
                if (SplitScreenState.MenuOpen && _padNavCooldown <= 0f)
                {
                    if (d.Action2 != null && d.Action2.WasPressed) // B / Circle closes menu
                    {
                        _padNavCooldown = 0.25f;
                        ToggleMenu();
                        return;
                    }
                    if ((d.DPadLeft != null && d.DPadLeft.WasPressed) || (d.DPadUp != null && d.DPadUp.WasPressed))
                    {
                        _padFocusIndex = (_padFocusIndex - 1 + PadNavIds.Length) % PadNavIds.Length;
                        _padNavCooldown = 0.16f;
                    }
                    else if ((d.DPadRight != null && d.DPadRight.WasPressed) || (d.DPadDown != null && d.DPadDown.WasPressed))
                    {
                        _padFocusIndex = (_padFocusIndex + 1) % PadNavIds.Length;
                        _padNavCooldown = 0.16f;
                    }
                    else if (d.Action1 != null && d.Action1.WasPressed) // A / Cross activates focused item
                    {
                        _padNavCooldown = 0.22f;
                        ActivatePadFocusItem();
                        return;
                    }
                }
            }

            if (anyCombo)
            {
                _comboHoldTime += Time.unscaledDeltaTime;
                if (_comboHoldTime >= 0.45f && !_comboFired)
                {
                    _comboFired = true;
                    ToggleMenu();
                }
            }
            else
            {
                _comboHoldTime = 0f;
                _comboFired = false;
            }
        }

        private static void ActivatePadFocusItem()
        {
            switch (PadNavIds[_padFocusIndex])
            {
                case "1J":
                    SetQuickPlayerMode(1);
                    break;
                case "2J":
                    SetQuickPlayerMode(2);
                    break;
                case "3J":
                    SetQuickPlayerMode(3);
                    break;
                case "4J":
                    SetQuickPlayerMode(4);
                    break;
                case "mode":
                    SplitScreenState.ControlMode = SplitScreenState.ControlMode == ControlMode.AllControllers
                        ? ControlMode.Mixed_P1KeyboardMouse
                        : ControlMode.AllControllers;
                    SplitScreenInput.RefreshDeviceBindings(true);
                    SplitScreenState.SaveConfig();
                    break;
                case "layout":
                    int next = ((int)SplitScreenState.Layout + 1) % 6;
                    SplitScreenState.Layout = (SplitLayout)next;
                    SplitScreenViewports.RefreshAllViewportsAndUIs();
                    SplitScreenState.SaveConfig();
                    break;
                case "close":
                    ToggleMenu();
                    break;
            }
        }

        private static void SetQuickPlayerMode(int count)
        {
            if (count <= 1)
            {
                SplitScreenState.AutoJoinOnWorldLoad = false;
                if (SplitScreenState.IsInWorld && SplitScreenState.ActivePlayerCount > 1)
                {
                    SplitScreenSpawner.CleanupAllSecondaryPlayers(true);
                }
            }
            else
            {
                SplitScreenState.TargetPlayerCount = Mathf.Clamp(count, 2, 4);
                SplitScreenState.AutoJoinOnWorldLoad = true;
                if (SplitScreenState.IsInWorld)
                {
                    for (int s = 1; s < SplitScreenState.TargetPlayerCount; s++)
                    {
                        if (!SplitScreenSpawner.IsSlotActive(s))
                        {
                            SplitScreenSpawner.SpawnSecondaryPlayer(s);
                        }
                    }
                    for (int s = SplitScreenState.TargetPlayerCount; s < SplitScreenState.MaxPlayers; s++)
                    {
                        if (SplitScreenSpawner.IsSlotActive(s))
                        {
                            SplitScreenSpawner.RemoveSecondaryPlayer(s, true);
                        }
                    }
                }
            }
            SplitScreenInput.RefreshDeviceBindings(true);
            SplitScreenState.SaveConfig();
        }

        private static void EnsureStyles()
        {
            if (_stylesReady) return;

            _darkBgTex = MakeSolidTex(new Color(0.08f, 0.09f, 0.12f, 0.95f));
            _accentBgTex = MakeSolidTex(new Color(0.85f, 0.32f, 0.12f, 1f));

            _boxStyle = new GUIStyle(GUI.skin.box);
            _boxStyle.normal.background = _darkBgTex;
            _boxStyle.padding = new RectOffset(14, 14, 12, 12);

            _titleStyle = new GUIStyle(GUI.skin.label);
            _titleStyle.fontSize = 18;
            _titleStyle.fontStyle = FontStyle.Bold;
            _titleStyle.normal.textColor = new Color(1f, 0.78f, 0.35f, 1f);
            _titleStyle.alignment = TextAnchor.MiddleCenter;

            _subStyle = new GUIStyle(GUI.skin.label);
            _subStyle.fontSize = 11;
            _subStyle.normal.textColor = new Color(0.75f, 0.80f, 0.86f, 1f);
            _subStyle.alignment = TextAnchor.MiddleCenter;
            _subStyle.wordWrap = true;

            _readyStyle = new GUIStyle(GUI.skin.label);
            _readyStyle.fontSize = 12;
            _readyStyle.fontStyle = FontStyle.Bold;
            _readyStyle.normal.textColor = new Color(0.45f, 0.95f, 0.55f, 1f);
            _readyStyle.alignment = TextAnchor.MiddleCenter;
            _readyStyle.wordWrap = true;

            _warnStyle = new GUIStyle(GUI.skin.label);
            _warnStyle.fontSize = 11;
            _warnStyle.normal.textColor = new Color(1f, 0.82f, 0.38f, 1f);
            _warnStyle.wordWrap = true;

            _headerStyle = new GUIStyle(GUI.skin.label);
            _headerStyle.fontSize = 13;
            _headerStyle.fontStyle = FontStyle.Bold;
            _headerStyle.normal.textColor = new Color(0.95f, 0.95f, 0.98f, 1f);

            _btnActiveStyle = new GUIStyle(GUI.skin.button);
            _btnActiveStyle.normal.background = _accentBgTex;
            _btnActiveStyle.hover.background = _accentBgTex;
            _btnActiveStyle.normal.textColor = Color.white;
            _btnActiveStyle.fontStyle = FontStyle.Bold;

            _bannerStyle = new GUIStyle(GUI.skin.box);
            _bannerStyle.normal.background = _darkBgTex;
            _bannerStyle.normal.textColor = new Color(1f, 0.90f, 0.55f, 1f);
            _bannerStyle.fontSize = 12;
            _bannerStyle.fontStyle = FontStyle.Bold;
            _bannerStyle.alignment = TextAnchor.MiddleCenter;

            _stylesReady = true;
        }

        private static Texture2D MakeSolidTex(Color c)
        {
            var tex = new Texture2D(1, 1);
            tex.SetPixel(0, 0, c);
            tex.Apply();
            return tex;
        }

        public static void DrawGUI()
        {
            EnsureStyles();

            SplitScreenViewports.DrawDividerLinesAndLabels();

            if (!SplitScreenState.MenuOpen && SplitScreenState.IsInWorld && SplitScreenState.ShowDropInBanner && Time.realtimeSinceStartup < _bannerEndTime)
            {
                float bw = Mathf.Min(560f, Screen.width - 40f);
                GUI.Box(new Rect((Screen.width - bw) * 0.5f, 12f, bw, 30f), SplitScreenState.T("banner"), _bannerStyle);
            }

            if (!SplitScreenState.MenuOpen) return;

            _windowRect = GUI.Window(77007, _windowRect, DrawWindowContents, "", _boxStyle);
        }

        private static void DrawWindowContents(int id)
        {
            GUILayout.Label(SplitScreenState.T("title"), _titleStyle);
            GUILayout.Label(SplitScreenState.T("subtitle") + "  •  " + SplitScreenState.T("open_combo"), _subStyle);
            GUILayout.Space(8f);

            _scrollPos = GUILayout.BeginScrollView(_scrollPos, GUILayout.ExpandHeight(true));

            // Language selector
            GUILayout.BeginHorizontal();
            GUILayout.Label(SplitScreenState.T("lang"), _headerStyle, GUILayout.Width(95f));
            if (GUILayout.Button("Español", SplitScreenState.Language == SplitLanguage.ES ? _btnActiveStyle : GUI.skin.button))
            { SplitScreenState.Language = SplitLanguage.ES; SplitScreenState.SaveConfig(); UpdateMainMenuButtonText(); }
            if (GUILayout.Button("English", SplitScreenState.Language == SplitLanguage.EN ? _btnActiveStyle : GUI.skin.button))
            { SplitScreenState.Language = SplitLanguage.EN; SplitScreenState.SaveConfig(); UpdateMainMenuButtonText(); }
            if (GUILayout.Button("Português", SplitScreenState.Language == SplitLanguage.PT ? _btnActiveStyle : GUI.skin.button))
            { SplitScreenState.Language = SplitLanguage.PT; SplitScreenState.SaveConfig(); UpdateMainMenuButtonText(); }
            GUILayout.EndHorizontal();

            GUILayout.Space(8f);

            // One-click quick player count preset (like Peak / Console)
            GUILayout.Label(SplitScreenState.T("quick_mode"), _headerStyle);
            GUILayout.BeginHorizontal();
            bool soloActive = !SplitScreenState.AutoJoinOnWorldLoad && SplitScreenState.ActivePlayerCount <= 1;
            if (GUILayout.Button((_padFocusIndex == 0 ? "▸ " : "") + SplitScreenState.T("solo_1p"), soloActive ? _btnActiveStyle : GUI.skin.button, GUILayout.Height(30f)))
            {
                SetQuickPlayerMode(1);
            }
            for (int n = 2; n <= 4; n++)
            {
                bool sel = SplitScreenState.AutoJoinOnWorldLoad && SplitScreenState.TargetPlayerCount == n;
                string prefix = (_padFocusIndex == n - 1 ? "▸ " : "");
                if (GUILayout.Button(prefix + n + " J", sel ? _btnActiveStyle : GUI.skin.button, GUILayout.Height(30f)))
                {
                    SetQuickPlayerMode(n);
                }
            }
            GUILayout.EndHorizontal();

            GUILayout.Space(4f);
            if (SplitScreenState.AutoJoinOnWorldLoad)
            {
                GUILayout.Label(string.Format(SplitScreenState.T("auto_ready"), SplitScreenState.TargetPlayerCount), _readyStyle);
            }
            else
            {
                GUILayout.Label(SplitScreenState.T("solo_ready"), _subStyle);
            }

            GUILayout.Space(8f);

            // Control Mode
            GUILayout.Label((_padFocusIndex == 4 ? "▸ " : "") + SplitScreenState.T("mode"), _headerStyle);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(SplitScreenState.T("mode_all_pads"), SplitScreenState.ControlMode == ControlMode.AllControllers ? _btnActiveStyle : GUI.skin.button, GUILayout.Height(28f)))
            {
                SplitScreenState.ControlMode = ControlMode.AllControllers;
                SplitScreenInput.RefreshDeviceBindings(true);
                SplitScreenState.SaveConfig();
            }
            if (GUILayout.Button(SplitScreenState.T("mode_mixed"), SplitScreenState.ControlMode == ControlMode.Mixed_P1KeyboardMouse ? _btnActiveStyle : GUI.skin.button, GUILayout.Height(28f)))
            {
                SplitScreenState.ControlMode = ControlMode.Mixed_P1KeyboardMouse;
                SplitScreenInput.RefreshDeviceBindings(true);
                SplitScreenState.SaveConfig();
            }
            GUILayout.EndHorizontal();

            var devices = SplitScreenInput.GetConnectedDevices();
            if (SplitScreenState.ControlMode == ControlMode.AllControllers && devices.Count < SplitScreenState.TargetPlayerCount)
            {
                GUILayout.Label("• " + SplitScreenState.T("p1_kbm_fallback"), _warnStyle);
            }

            GUILayout.Space(6f);

            bool spawnNear = GUILayout.Toggle(SplitScreenState.SpawnNearP1, " " + SplitScreenState.T("spawn_near"));
            if (spawnNear != SplitScreenState.SpawnNearP1) { SplitScreenState.SpawnNearP1 = spawnNear; SplitScreenState.SaveConfig(); }

            bool showBanner = GUILayout.Toggle(SplitScreenState.ShowDropInBanner, " " + SplitScreenState.T("show_banner"));
            if (showBanner != SplitScreenState.ShowDropInBanner) { SplitScreenState.ShowDropInBanner = showBanner; SplitScreenState.SaveConfig(); }

            GUILayout.Space(8f);

            // Screen Layout
            GUILayout.Label((_padFocusIndex == 5 ? "▸ " : "") + SplitScreenState.T("layout"), _headerStyle);
            GUILayout.BeginHorizontal();
            LayoutButton(SplitLayout.Auto, "lay_auto");
            LayoutButton(SplitLayout.TwoP_Horizontal_TopBottom, "lay_2h");
            LayoutButton(SplitLayout.TwoP_Vertical_LeftRight, "lay_2v");
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            LayoutButton(SplitLayout.ThreeP_TwoTop_OneBottom, "lay_3tb");
            LayoutButton(SplitLayout.ThreeP_OneTop_TwoBottom, "lay_3bt");
            LayoutButton(SplitLayout.Grid_2x2, "lay_grid");
            GUILayout.EndHorizontal();

            GUILayout.Space(8f);

            // Player Slots & Live Controller Assignment
            GUILayout.Label(SplitScreenState.T("controllers"), _headerStyle);
            if (devices.Count == 0)
            {
                GUILayout.Label("  • " + SplitScreenState.T("no_pads"));
            }
            else
            {
                for (int i = 0; i < devices.Count; i++)
                {
                    GUILayout.Label("  [" + i + "] " + devices[i].Name + (string.IsNullOrEmpty(devices[i].Meta) ? "" : " (" + devices[i].Meta + ")"));
                }
            }

            GUILayout.Space(6f);
            GUILayout.Label(SplitScreenState.T("status_players") + " " + SplitScreenState.ActivePlayerCount + " / 4", _headerStyle);

            for (int s = 0; s < SplitScreenState.MaxPlayers; s++)
            {
                GUILayout.BeginHorizontal(GUI.skin.box);
                bool active = SplitScreenSpawner.IsSlotActive(s);
                GUILayout.Label(SplitScreenState.T("slot") + " " + (s + 1), GUILayout.Width(76f));
                GUILayout.Label(active ? SplitScreenState.T("active") : SplitScreenState.T("waiting"), GUILayout.Width(64f));

                if (SplitScreenState.IsSlotKeyboardMouse(s))
                {
                    GUILayout.Label(SplitScreenState.T("kbm"));
                }
                else
                {
                    int assigned = SplitScreenInput.GetAssignedDeviceIndex(s);
                    string padLabel = assigned >= 0 && assigned < devices.Count
                        ? "[" + assigned + "] " + devices[assigned].Name
                        : SplitScreenState.T("none_pad");

                    if (SplitScreenState.SlotConfigs[s].AssignedDeviceIndex < 0)
                        padLabel = SplitScreenState.T("auto_pad") + " → " + padLabel;

                    if (GUILayout.Button(padLabel, GUILayout.ExpandWidth(true)))
                    {
                        int cur = SplitScreenState.SlotConfigs[s].AssignedDeviceIndex;
                        int next = cur + 1;
                        if (next >= devices.Count) next = -1;
                        SplitScreenState.SlotConfigs[s].AssignedDeviceIndex = next;
                        SplitScreenInput.RefreshDeviceBindings(true);
                        SplitScreenState.SaveConfig();
                    }
                }

                if (s > 0 && SplitScreenState.IsInWorld)
                {
                    if (!active)
                    {
                        if (GUILayout.Button(SplitScreenState.T("add_player"), GUILayout.Width(90f)))
                        {
                            SplitScreenSpawner.SpawnSecondaryPlayer(s);
                        }
                    }
                    else
                    {
                        if (GUILayout.Button(SplitScreenState.T("remove_player"), GUILayout.Width(90f)))
                        {
                            SplitScreenSpawner.RemoveSecondaryPlayer(s, true);
                        }
                    }
                }
                GUILayout.EndHorizontal();
            }

            GUILayout.Space(8f);

            // HUD & FOV Tuning
            GUILayout.BeginHorizontal();
            GUILayout.Label(SplitScreenState.T("hud_scale") + " " + SplitScreenState.HudScaleMultiplier.ToString("0.00") + "x", GUILayout.Width(175f));
            float newScale = GUILayout.HorizontalSlider(SplitScreenState.HudScaleMultiplier, 0.55f, 1.15f);
            if (Mathf.Abs(newScale - SplitScreenState.HudScaleMultiplier) > 0.01f)
            {
                SplitScreenState.HudScaleMultiplier = newScale;
                SplitScreenViewports.RefreshAllViewportsAndUIs();
            }
            GUILayout.EndHorizontal();

            bool wideFov = GUILayout.Toggle(SplitScreenState.ComfortWideFov, " " + SplitScreenState.T("wide_fov"));
            if (wideFov != SplitScreenState.ComfortWideFov)
            {
                SplitScreenState.ComfortWideFov = wideFov;
                SplitScreenState.SaveConfig();
            }
            if (SplitScreenState.ComfortWideFov)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label(SplitScreenState.T("fov_val") + " " + Mathf.RoundToInt(SplitScreenState.WidePaneFov), GUILayout.Width(175f));
                SplitScreenState.WidePaneFov = GUILayout.HorizontalSlider(SplitScreenState.WidePaneFov, 35f, 75f);
                GUILayout.EndHorizontal();
            }

            bool perf = GUILayout.Toggle(SplitScreenState.PerformancePreset, " " + SplitScreenState.T("perf_mode"));
            if (perf != SplitScreenState.PerformancePreset)
            {
                SplitScreenState.PerformancePreset = perf;
                SplitScreenState.ApplyPerformancePreset(perf);
                SplitScreenState.SaveConfig();
            }

            bool hideCons = GUILayout.Toggle(SplitScreenState.SuppressAutoErrorConsole, " " + SplitScreenState.T("hide_console"));
            if (hideCons != SplitScreenState.SuppressAutoErrorConsole)
            {
                SplitScreenState.SuppressAutoErrorConsole = hideCons;
                SplitScreenState.SaveConfig();
            }

            GUILayout.Space(8f);

            if (SplitScreenState.IsInWorld && SplitScreenState.ActivePlayerCount > 1)
            {
                GUILayout.BeginHorizontal();
                if (GUILayout.Button(SplitScreenState.T("teleport_all"), GUILayout.Height(30f)))
                {
                    SplitScreenSpawner.TeleportAllToPrimary();
                }
                if (GUILayout.Button(SplitScreenState.T("save_all"), GUILayout.Height(30f)))
                {
                    SplitScreenSpawner.SaveAllSecondaryPlayers();
                }
                GUILayout.EndHorizontal();

                GUILayout.Space(4f);
                if (GUILayout.Button(SplitScreenState.T("exit_match"), GUILayout.Height(30f)))
                {
                    ToggleMenu();
                    SplitScreenSpawner.CleanupAllSecondaryPlayers(true, true);
                    if (GameManager.Instance != null)
                    {
                        GameManager.Instance.Disconnect();
                    }
                }
            }
            else if (!SplitScreenState.IsInWorld)
            {
                GUILayout.Label(SplitScreenState.T("in_menu_hint"), _subStyle);
            }

            GUILayout.Space(6f);
            GUILayout.Label(SplitScreenState.T("audio_assert_tip"), _subStyle);

            GUILayout.EndScrollView();

            GUILayout.Space(6f);
            if (GUILayout.Button((_padFocusIndex == 6 ? "▸ " : "") + SplitScreenState.T("close"), GUILayout.Height(32f)))
            {
                ToggleMenu();
            }

            GUI.DragWindow(new Rect(0f, 0f, 10000f, 28f));
        }

        private static void LayoutButton(SplitLayout layout, string labelKey)
        {
            bool selected = SplitScreenState.Layout == layout;
            if (GUILayout.Button(SplitScreenState.T(labelKey), selected ? _btnActiveStyle : GUI.skin.button, GUILayout.Height(26f)))
            {
                SplitScreenState.Layout = layout;
                SplitScreenViewports.RefreshAllViewportsAndUIs();
                SplitScreenState.SaveConfig();
            }
        }
    }

    // ==================== NATIVE MAIN MENU INTEGRATION ====================

    [HarmonyPatch(typeof(XUiC_MainMenuButtons), nameof(XUiC_MainMenuButtons.Init))]
    public static class Patch_XUiC_MainMenuButtons_Init
    {
        public static void Postfix(XUiC_MainMenuButtons __instance)
        {
            try
            {
                if (__instance == null) return;
                if (__instance.TryGetChildByIdAndType<XUiC_Button>("btnSplitScreen", out var btnSplit) && btnSplit != null)
                {
                    btnSplit.OnPress += (sender, mouseButton) =>
                    {
                        SplitScreenMenuUI.OpenMenu();
                    };
                    SplitScreenMenuUI.RegisterMainMenuButton(btnSplit);
                    Log.Out("[NativeSplitScreen] Native Main Menu button 'btnSplitScreen' hooked successfully.");
                }
            }
            catch (Exception ex)
            {
                Log.Warning("[NativeSplitScreen] Failed hooking Main Menu button: " + ex.Message);
            }
        }
    }

    [HarmonyPatch(typeof(GUIWindowConsole), "openConsole")]
    public static class Patch_GUIWindowConsole_OpenConsole
    {
        public static bool Prefix()
        {
            // Prevent non-fatal warnings/errors from auto-popping the modal console on Player 1 (manual F1 still works!)
            return !SplitScreenState.SuppressAutoErrorConsole;
        }
    }

    [HarmonyPatch(typeof(PlayerActionsGlobal), nameof(PlayerActionsGlobal.CreateDefaultKeyboardBindings))]
    public static class Patch_PlayerActionsGlobal_CreateDefaultKeyboardBindings
    {
        public static void Postfix(PlayerActionsGlobal __instance)
        {
            SplitScreenMenuUI.StripF7FromVanillaSwitchHUD(__instance);
        }
    }

    [HarmonyPatch(typeof(GUIWindowManager), nameof(GUIWindowManager.ToggleHUDEnabled))]
    public static class Patch_GUIWindowManager_ToggleHUDEnabled
    {
        public static bool Prefix(GUIWindowManager __instance)
        {
            // Vanilla binds F7 to PlayerActionsGlobal.SwitchHUD, cycling Enabled -> PartialHide -> FullHide!
            // In FullHide, XUi is deactivated (hiding the bottom toolbelt) AND GUIWindowManager.openInternal()
            // aborts immediately on IsFullHUDDisabled(), preventing Tab (Inventory) and ESC (Pause Menu / Exit) from opening!
            // Reserve bare F7 strictly for our Split-Screen Menu; only allow HUD toggle when holding Alt (Alt+F7).
            bool altHeld = Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt);
            if (!altHeld)
            {
                if (__instance != null && (__instance.IsFullHUDDisabled() || __instance.IsHUDPartialHidden()))
                {
                    __instance.ReEnableHUD();
                }
                return false;
            }
            return true;
        }
    }
}
