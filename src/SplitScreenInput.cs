using System;
using System.Collections.Generic;
using HarmonyLib;
using InControl;
using Platform;
using UnityEngine;

namespace SevenDaysSplitScreen
{
    public class PlayerSlotInput
    {
        public int SlotIndex;
        public LocalPlayerUI PlayerUI;
        public EntityPlayerLocal Entity;
        public PlayerActionsLocal Actions;
        public ActionSetManager ActionSets;
        public InputDevice AssignedDevice;
        public bool IsKeyboardMouse;
    }

    public static class SplitScreenInput
    {
        private static readonly PlayerSlotInput[] Slots = new PlayerSlotInput[SplitScreenState.MaxPlayers];
        private static readonly Dictionary<LocalPlayerUI, PlayerSlotInput> ByUI = new Dictionary<LocalPlayerUI, PlayerSlotInput>();
        private static readonly Dictionary<EntityPlayerLocal, PlayerSlotInput> ByEntity = new Dictionary<EntityPlayerLocal, PlayerSlotInput>();
        private static readonly Dictionary<UICamera, PlayerSlotInput> ByUICamera = new Dictionary<UICamera, PlayerSlotInput>();

        // Snapshot of Player 1's mouse sensitivity so we restore it properly
        private static Vector2 _p1SavedMouseSens = Vector2.one;
        private static bool _hasSavedP1MouseSens = false;

        // Track last connected device count for live hot-plug updates
        private static int _lastDeviceCount = -1;

        // Per-UICamera isolated NGUI hover/click/drag state so P1 mouse and P2-P4 SoftCursors never hijack each other!
        private sealed class UICameraRuntimeState
        {
            public GameObject Hover;
            public GameObject RayHitObject;
            public GameObject Selected;
            public Vector2 LastPos;
            public UICamera.MouseOrTouch[] Mouse;
        }

        private static readonly Dictionary<UICamera, UICameraRuntimeState> UICamStates = new Dictionary<UICamera, UICameraRuntimeState>();
        private static readonly System.Reflection.FieldInfo Fi_UICam_mHover =
            HarmonyLib.AccessTools.Field(typeof(UICamera), "mHover");
        private static readonly System.Reflection.FieldInfo Fi_UICam_mRayHitObject =
            HarmonyLib.AccessTools.Field(typeof(UICamera), "mRayHitObject");
        private static readonly System.Reflection.FieldInfo Fi_UICam_mSelected =
            HarmonyLib.AccessTools.Field(typeof(UICamera), "mSelected");
        private static readonly System.Reflection.FieldInfo Fi_UICam_mMouse =
            HarmonyLib.AccessTools.Field(typeof(UICamera), "mMouse");
        private static readonly System.Reflection.FieldInfo Fi_UICam_mLastPos =
            HarmonyLib.AccessTools.Field(typeof(UICamera), "mLastPos");

        public struct UICameraContextToken
        {
            public UICamera Cam;
            public GameObject PrevHover;
            public GameObject PrevRayHit;
            public GameObject PrevSelected;
            public GameObject PrevFallThrough;
            public Vector2 PrevLastPos;
            public UICamera.MouseOrTouch[] PrevMouse;
            public UICamera.MouseOrTouch PrevCurrentTouch;
            public int PrevCurrentTouchID;
            public UICamera.GetMousePositionFunc PrevGetPos;
            public UICamera.GetMouseButtonFunc PrevGetBtn;
            public UICamera.GetMouseButtonFunc PrevGetBtnDown;
            public UICamera.GetMouseButtonFunc PrevGetBtnUp;
        }

        private static UICameraRuntimeState GetOrCreateUICamState(UICamera cam)
        {
            if (cam == null) return null;
            if (!UICamStates.TryGetValue(cam, out var st) || st == null)
            {
                st = new UICameraRuntimeState
                {
                    Mouse = new UICamera.MouseOrTouch[]
                    {
                        new UICamera.MouseOrTouch(),
                        new UICamera.MouseOrTouch(),
                        new UICamera.MouseOrTouch()
                    }
                };
                UICamStates[cam] = st;
            }
            return st;
        }

        public static LocalPlayerUI GetUIForUICamera(UICamera cam)
        {
            if (cam == null) return null;
            if (LocalPlayerUI.primaryUI != null && LocalPlayerUI.primaryUI.mUICamera == cam)
            {
                return LocalPlayerUI.primaryUI;
            }
            if (ByUICamera.TryGetValue(cam, out var slot) && slot != null && slot.PlayerUI != null)
            {
                return slot.PlayerUI;
            }
            return cam.GetComponentInChildren<LocalPlayerUI>(true);
        }

        public static void PushUICameraState(UICamera cam, bool swapDelegates, out UICameraContextToken token)
        {
            token = new UICameraContextToken
            {
                Cam = cam,
                PrevHover = Fi_UICam_mHover != null ? Fi_UICam_mHover.GetValue(null) as GameObject : null,
                PrevRayHit = Fi_UICam_mRayHitObject != null ? Fi_UICam_mRayHitObject.GetValue(null) as GameObject : null,
                PrevSelected = Fi_UICam_mSelected != null ? Fi_UICam_mSelected.GetValue(null) as GameObject : null,
                PrevFallThrough = UICamera.fallThrough,
                PrevLastPos = Fi_UICam_mLastPos != null ? (Vector2)Fi_UICam_mLastPos.GetValue(null) : Vector2.zero,
                PrevMouse = Fi_UICam_mMouse != null ? Fi_UICam_mMouse.GetValue(null) as UICamera.MouseOrTouch[] : null,
                PrevCurrentTouch = UICamera.currentTouch,
                PrevCurrentTouchID = UICamera.currentTouchID,
                PrevGetPos = UICamera.GetMousePosition,
                PrevGetBtn = UICamera.GetMouseButton,
                PrevGetBtnDown = UICamera.GetMouseButtonDown,
                PrevGetBtnUp = UICamera.GetMouseButtonUp
            };

            if (cam == null) return;
            var st = GetOrCreateUICamState(cam);
            if (Fi_UICam_mHover != null) Fi_UICam_mHover.SetValue(null, st.Hover);
            if (Fi_UICam_mRayHitObject != null) Fi_UICam_mRayHitObject.SetValue(null, st.RayHitObject);
            if (Fi_UICam_mSelected != null) Fi_UICam_mSelected.SetValue(null, st.Selected);
            if (Fi_UICam_mLastPos != null) Fi_UICam_mLastPos.SetValue(null, st.LastPos);
            if (Fi_UICam_mMouse != null && st.Mouse != null && st.Mouse.Length >= 3)
            {
                Fi_UICam_mMouse.SetValue(null, st.Mouse);
            }

            // CRITICAL: Isolate UICamera.fallThrough per player UI! Without this, spawning P2 overwrites
            // global UICamera.fallThrough with P2's xui.gameObject, AND un-swapped mHover causes XUi_FallThrough
            // to think every click on an inventory/toolbelt slot clicked outside the UI and drop the item on the ground!
            var activeUi = GetUIForUICamera(cam);
            if (activeUi == LocalPlayerUI.primaryUI && (activeUi.windowManager == null || !activeUi.windowManager.IsModalWindowOpen()))
            {
                if (Slots[0] != null && Slots[0].PlayerUI != null)
                {
                    activeUi = Slots[0].PlayerUI;
                }
            }
            if (activeUi != null && activeUi.mXUi != null)
            {
                UICamera.fallThrough = activeUi.mXUi.gameObject;
            }

            if (swapDelegates)
            {
                if (!IsUIGamepadControlled(cam))
                {
                    // Keyboard+Mouse Player 1: always read the real physical Windows mouse cursor & buttons directly
                    // so controller input on P2-P4 can NEVER freeze P1's SoftCursor or block P1 clicks!
                    UICamera.GetMousePosition = GetPhysicalMousePosition;
                    UICamera.GetMouseButton = GetPhysicalMouseButton;
                    UICamera.GetMouseButtonDown = GetPhysicalMouseButtonDown;
                    UICamera.GetMouseButtonUp = GetPhysicalMouseButtonUp;
                }
                else
                {
                    var ui = GetUIForUICamera(cam);
                    var cc = ui != null ? ui.mCursorController : null;
                    if (cc != null)
                    {
                        UICamera.GetMousePosition = cc.GetScreenPosition;
                        UICamera.GetMouseButton = cc.GetMouseButton;
                        UICamera.GetMouseButtonDown = cc.GetMouseButtonDown;
                        UICamera.GetMouseButtonUp = cc.GetMouseButtonUp;
                    }
                }
            }
        }

        private static Vector2 GetPhysicalMousePosition() => (Vector2)Input.mousePosition;
        private static bool GetPhysicalMouseButton(UICamera.MouseButton btn) => Input.GetMouseButton((int)btn);
        private static bool GetPhysicalMouseButtonDown(UICamera.MouseButton btn) => Input.GetMouseButtonDown((int)btn);
        private static bool GetPhysicalMouseButtonUp(UICamera.MouseButton btn) => Input.GetMouseButtonUp((int)btn);

        public static void PopUICameraState(UICameraContextToken token, bool restoreDelegates)
        {
            if (token.Cam != null && UICamStates.TryGetValue(token.Cam, out var st) && st != null)
            {
                if (Fi_UICam_mHover != null) st.Hover = Fi_UICam_mHover.GetValue(null) as GameObject;
                if (Fi_UICam_mRayHitObject != null) st.RayHitObject = Fi_UICam_mRayHitObject.GetValue(null) as GameObject;
                if (Fi_UICam_mSelected != null) st.Selected = Fi_UICam_mSelected.GetValue(null) as GameObject;
                if (Fi_UICam_mLastPos != null) st.LastPos = (Vector2)Fi_UICam_mLastPos.GetValue(null);
            }

            if (Fi_UICam_mHover != null) Fi_UICam_mHover.SetValue(null, token.PrevHover);
            if (Fi_UICam_mRayHitObject != null) Fi_UICam_mRayHitObject.SetValue(null, token.PrevRayHit);
            if (Fi_UICam_mSelected != null) Fi_UICam_mSelected.SetValue(null, token.PrevSelected);
            UICamera.fallThrough = token.PrevFallThrough;
            if (Fi_UICam_mLastPos != null) Fi_UICam_mLastPos.SetValue(null, token.PrevLastPos);
            if (Fi_UICam_mMouse != null && token.PrevMouse != null) Fi_UICam_mMouse.SetValue(null, token.PrevMouse);
            UICamera.currentTouch = token.PrevCurrentTouch;
            UICamera.currentTouchID = token.PrevCurrentTouchID;

            if (restoreDelegates)
            {
                UICamera.GetMousePosition = token.PrevGetPos;
                UICamera.GetMouseButton = token.PrevGetBtn;
                UICamera.GetMouseButtonDown = token.PrevGetBtnDown;
                UICamera.GetMouseButtonUp = token.PrevGetBtnUp;
            }
        }

        public static void EnsurePrimaryRegistered()
        {
            try
            {
                var menuUi = LocalPlayerUI.primaryUI;
                var gm = GameManager.Instance;
                var p1 = (gm != null && gm.World != null)
                    ? (gm.myEntityPlayerLocal ?? gm.World.GetPrimaryPlayer())
                    : null;

                // CRITICAL: In 7DTD, LocalPlayerUI.primaryUI ("GUI(Menu)") is ONLY the menu/loading UI (mEntityPlayer == null)!
                // Player 1's actual In-Game HUD & XUi is p1.playerUI ("GUI(Player1)", where mIsPrimaryUI == false)!
                LocalPlayerUI inGameP1Ui = (p1 != null && p1.playerUI != null)
                    ? p1.playerUI
                    : null;
                if (inGameP1Ui == null && menuUi != null)
                {
                    var cand = LocalPlayerUI.GetUIForPrimaryPlayer();
                    if (cand != null && !IsSecondaryUI(cand))
                    {
                        inGameP1Ui = cand;
                    }
                }

                LocalPlayerUI activeUi = inGameP1Ui ?? menuUi;
                if (activeUi == null) return;

                if (Slots[0] == null)
                {
                    Slots[0] = new PlayerSlotInput { SlotIndex = 0 };
                }

                Slots[0].PlayerUI = activeUi;
                Slots[0].Entity = p1 ?? activeUi.mEntityPlayer;

                if (PlatformManager.NativePlatform != null && PlatformManager.NativePlatform.Input != null)
                {
                    Slots[0].Actions = PlatformManager.NativePlatform.Input.PrimaryPlayer;
                    Slots[0].ActionSets = PlatformManager.NativePlatform.Input.ActionSetManager;
                }

                if (menuUi != null)
                {
                    ByUI[menuUi] = Slots[0];
                    if (menuUi.uiCamera != null) ByUICamera[menuUi.uiCamera] = Slots[0];
                }
                if (inGameP1Ui != null)
                {
                    ByUI[inGameP1Ui] = Slots[0];
                    if (inGameP1Ui.uiCamera != null) ByUICamera[inGameP1Ui.uiCamera] = Slots[0];
                }
                if (Slots[0].Entity != null)
                {
                    ByEntity[Slots[0].Entity] = Slots[0];
                }
            }
            catch (Exception ex)
            {
                Log.Warning("[NativeSplitScreen] EnsurePrimaryRegistered error: " + ex.Message);
            }
        }

        public static PlayerSlotInput GetOrCreateSecondarySlotInput(int slotIndex)
        {
            if (slotIndex <= 0 || slotIndex >= SplitScreenState.MaxPlayers) return null;

            if (Slots[slotIndex] != null && Slots[slotIndex].Actions != null)
            {
                return Slots[slotIndex];
            }

            PlayerActionsLocal actions = new PlayerActionsLocal();
            StripKeyboardAndMouseBindings(actions);
            if (actions.GUIActions != null) StripKeyboardAndMouseBindings(actions.GUIActions);
            if (actions.VehicleActions != null) StripKeyboardAndMouseBindings(actions.VehicleActions);
            if (actions.PermanentActions != null) StripKeyboardAndMouseBindings(actions.PermanentActions);

            ActionSetManager asm = new ActionSetManager();
            asm.Push(actions);
            actions.Enabled = true;

            var slot = new PlayerSlotInput
            {
                SlotIndex = slotIndex,
                Actions = actions,
                ActionSets = asm,
                IsKeyboardMouse = false
            };

            Slots[slotIndex] = slot;
            return slot;
        }

        public static void RegisterUI(int slotIndex, LocalPlayerUI ui)
        {
            if (ui == null || slotIndex < 0 || slotIndex >= SplitScreenState.MaxPlayers) return;
            PlayerSlotInput slot = slotIndex == 0 ? Slots[0] : GetOrCreateSecondarySlotInput(slotIndex);
            if (slot == null)
            {
                EnsurePrimaryRegistered();
                slot = Slots[0];
            }
            if (slot == null) return;

            slot.PlayerUI = ui;
            ByUI[ui] = slot;
            if (ui.mUICamera != null) ByUICamera[ui.mUICamera] = slot;
        }

        public static void RegisterEntity(int slotIndex, EntityPlayerLocal entity, LocalPlayerUI ui)
        {
            if (slotIndex < 0 || slotIndex >= SplitScreenState.MaxPlayers) return;
            PlayerSlotInput slot = slotIndex == 0 ? Slots[0] : GetOrCreateSecondarySlotInput(slotIndex);
            if (slot == null) return;

            if (ui != null)
            {
                slot.PlayerUI = ui;
                ByUI[ui] = slot;
                if (ui.mUICamera != null) ByUICamera[ui.mUICamera] = slot;
            }
            if (entity != null)
            {
                slot.Entity = entity;
                ByEntity[entity] = slot;
            }
        }

        public static void UnregisterSlot(int slotIndex)
        {
            if (slotIndex <= 0 || slotIndex >= SplitScreenState.MaxPlayers) return;
            var slot = Slots[slotIndex];
            if (slot == null) return;

            if (slot.PlayerUI != null)
            {
                ByUI.Remove(slot.PlayerUI);
                if (slot.PlayerUI.mUICamera != null) ByUICamera.Remove(slot.PlayerUI.mUICamera);
            }
            if (slot.Entity != null)
            {
                ByEntity.Remove(slot.Entity);
            }

            try
            {
                if (slot.Actions != null)
                {
                    slot.Actions.Enabled = false;
                    slot.Actions.Destroy();
                }
            }
            catch { }

            Slots[slotIndex] = null;
        }

        public static PlayerSlotInput GetSlot(int slotIndex)
        {
            if (slotIndex < 0 || slotIndex >= SplitScreenState.MaxPlayers) return null;
            return Slots[slotIndex];
        }

        public static int GetSlotIndexForUI(LocalPlayerUI ui)
        {
            if (ui == null) return -1;
            if (ByUI.TryGetValue(ui, out var slot)) return slot.SlotIndex;
            if (ui.mIsPrimaryUI) return 0;
            if (GameManager.Instance != null && GameManager.Instance.myEntityPlayerLocal != null && ui.entityPlayer == GameManager.Instance.myEntityPlayerLocal)
                return 0;
            return -1;
        }

        public static int GetSlotIndexForEntity(EntityPlayerLocal ent)
        {
            if (ent == null) return -1;
            if (ByEntity.TryGetValue(ent, out var slot)) return slot.SlotIndex;
            if (GameManager.Instance != null && ent == GameManager.Instance.myEntityPlayerLocal) return 0;
            return -1;
        }

        public static bool IsSecondaryUI(LocalPlayerUI ui)
        {
            if (ui == null || ui.mIsPrimaryUI) return false;
            if (ByUI.TryGetValue(ui, out var slot)) return slot.SlotIndex > 0;
            return false;
        }

        public static bool IsSecondaryPlayer(EntityPlayerLocal ent)
        {
            if (ent == null) return false;
            if (ByEntity.TryGetValue(ent, out var slot)) return slot.SlotIndex > 0;
            if (ent.playerUI != null && IsSecondaryUI(ent.playerUI)) return true;
            var gm = GameManager.Instance;
            if (gm != null && gm.myEntityPlayerLocal != null)
            {
                return ent != gm.myEntityPlayerLocal;
            }
            return false;
        }

        public static bool IsUIGamepadControlled(UICamera cam)
        {
            if (cam == null) return false;
            if (ByUICamera.TryGetValue(cam, out var slot))
            {
                return SplitScreenState.IsSlotGamepad(slot.SlotIndex);
            }
            var pui = cam.GetComponentInParent<LocalPlayerUI>();
            if (pui != null)
            {
                int idx = GetSlotIndexForUI(pui);
                if (idx >= 0) return SplitScreenState.IsSlotGamepad(idx);
            }
            return false;
        }

        public static bool TryGetActionsForUI(LocalPlayerUI ui, out PlayerActionsLocal actions)
        {
            actions = null;
            if (ui == null || ui.mIsPrimaryUI) return false;
            if (ByUI.TryGetValue(ui, out var slot) && slot.SlotIndex > 0 && slot.Actions != null)
            {
                actions = slot.Actions;
                return true;
            }
            return false;
        }

        public static bool TryGetASMForUI(LocalPlayerUI ui, out ActionSetManager asm)
        {
            asm = null;
            if (ui == null || ui.mIsPrimaryUI) return false;
            if (ByUI.TryGetValue(ui, out var slot) && slot.SlotIndex > 0 && slot.ActionSets != null)
            {
                asm = slot.ActionSets;
                return true;
            }
            return false;
        }

        public static bool TryGetActionsForEntity(EntityPlayerLocal ent, out PlayerActionsLocal actions)
        {
            actions = null;
            if (ent == null) return false;
            if (ByEntity.TryGetValue(ent, out var slot) && slot.SlotIndex > 0 && slot.Actions != null)
            {
                actions = slot.Actions;
                return true;
            }
            if (ent.playerUI != null && IsSecondaryUI(ent.playerUI))
            {
                return TryGetActionsForUI(ent.playerUI, out actions);
            }
            return false;
        }

        private static void StripKeyboardAndMouseBindings(PlayerActionSet set)
        {
            if (set == null || set.Actions == null) return;
            foreach (PlayerAction action in set.Actions)
            {
                if (action == null || action.Bindings == null) continue;
                List<BindingSource> toRemove = null;
                for (int i = 0; i < action.Bindings.Count; i++)
                {
                    var b = action.Bindings[i];
                    if (b is KeyBindingSource || b is MouseBindingSource)
                    {
                        if (toRemove == null) toRemove = new List<BindingSource>();
                        toRemove.Add(b);
                    }
                }
                if (toRemove != null)
                {
                    for (int i = 0; i < toRemove.Count; i++)
                    {
                        action.RemoveBinding(toRemove[i]);
                    }
                }
            }
        }

        public static IList<InputDevice> GetConnectedDevices()
        {
            try
            {
                return InputManager.Devices;
            }
            catch
            {
                return new InputDevice[0];
            }
        }

        public static int GetAssignedDeviceIndex(int slotIndex)
        {
            var devices = GetConnectedDevices();
            if (slotIndex < 0 || slotIndex >= SplitScreenState.MaxPlayers) return -1;

            if (slotIndex == 0 && SplitScreenState.ControlMode == ControlMode.Mixed_P1KeyboardMouse)
            {
                return -2; // KB+M
            }

            int cfg = SplitScreenState.SlotConfigs[slotIndex].AssignedDeviceIndex;
            if (cfg >= 0 && cfg < devices.Count)
            {
                return cfg;
            }

            // Auto-assign: skip devices explicitly claimed by other slots
            var used = new HashSet<int>();
            for (int s = 0; s < SplitScreenState.MaxPlayers; s++)
            {
                if (s == slotIndex) continue;
                if (s == 0 && SplitScreenState.ControlMode == ControlMode.Mixed_P1KeyboardMouse) continue;
                int otherCfg = SplitScreenState.SlotConfigs[s].AssignedDeviceIndex;
                if (otherCfg >= 0 && otherCfg < devices.Count) used.Add(otherCfg);
            }

            int autoRank = 0;
            for (int s = 0; s < slotIndex; s++)
            {
                if (s == 0 && SplitScreenState.ControlMode == ControlMode.Mixed_P1KeyboardMouse) continue;
                int otherCfg = SplitScreenState.SlotConfigs[s].AssignedDeviceIndex;
                if (otherCfg < 0 || otherCfg >= devices.Count) autoRank++;
            }

            int seenFree = 0;
            for (int d = 0; d < devices.Count; d++)
            {
                if (used.Contains(d)) continue;
                if (seenFree == autoRank) return d;
                seenFree++;
            }
            return -1;
        }

        public static InputDevice GetDeviceForSlot(int slotIndex)
        {
            var devices = GetConnectedDevices();
            int idx = GetAssignedDeviceIndex(slotIndex);
            if (idx >= 0 && idx < devices.Count) return devices[idx];
            return null;
        }

        public static void RefreshDeviceBindings(bool force = false)
        {
            EnsurePrimaryRegistered();
            var devices = GetConnectedDevices();
            if (!force && devices.Count == _lastDeviceCount && SplitScreenState.ActivePlayerCount <= 1)
            {
                return;
            }
            _lastDeviceCount = devices.Count;

            for (int s = 0; s < SplitScreenState.MaxPlayers; s++)
            {
                var slot = Slots[s];
                if (slot == null || slot.Actions == null) continue;

                bool isKbM = SplitScreenState.IsSlotKeyboardMouse(s);
                slot.IsKeyboardMouse = isKbM;

                if (isKbM)
                {
                    slot.AssignedDevice = null;
                    // In Mixed mode, exclude all connected gamepads from P1 so controllers never bleed into P1
                    ApplyDeviceLock(slot.Actions, null, true, devices);
                }
                else
                {
                    InputDevice dev = GetDeviceForSlot(s);
                    slot.AssignedDevice = dev;
                    ApplyDeviceLock(slot.Actions, dev, false, devices);
                }
            }
        }

        private static void ApplyDeviceLock(PlayerActionsLocal actions, InputDevice targetDevice, bool isKbM, IList<InputDevice> allDevices)
        {
            PlayerActionSet[] sets = new PlayerActionSet[]
            {
                actions,
                actions.GUIActions,
                actions.VehicleActions,
                actions.PermanentActions
            };

            for (int i = 0; i < sets.Length; i++)
            {
                var set = sets[i];
                if (set == null) continue;

                set.IncludeDevices.Clear();
                set.ExcludeDevices.Clear();

                if (isKbM)
                {
                    set.Device = null;
                    // CRITICAL: Exclude ALL connected gamepads from a Keyboard+Mouse Player 1 regardless of
                    // whether ControlMode is Mixed OR AllControllers auto-fallback! Prevents 1 gamepad from
                    // simultaneously controlling P1 and P2 (crouching/opening inventory on both)!
                    if (SplitScreenState.ActivePlayerCount > 1)
                    {
                        for (int d = 0; d < allDevices.Count; d++)
                        {
                            set.ExcludeDevices.Add(allDevices[d]);
                        }
                        if (set.LastInputType == BindingSourceType.DeviceBindingSource)
                        {
                            set.LastInputType = BindingSourceType.MouseBindingSource;
                        }
                    }
                }
                else if (targetDevice != null)
                {
                    set.Device = targetDevice;
                    set.IncludeDevices.Add(targetDevice);
                    set.LastInputType = BindingSourceType.DeviceBindingSource;
                }
                else
                {
                    // No controller currently connected for this slot: exclude all devices so it doesn't hijack others
                    set.Device = null;
                    for (int d = 0; d < allDevices.Count; d++)
                    {
                        set.ExcludeDevices.Add(allDevices[d]);
                    }
                }
            }
        }

        public static bool IsDeviceAssignedToActiveSlot(InputDevice dev)
        {
            if (dev == null) return false;
            for (int s = 0; s < SplitScreenState.MaxPlayers; s++)
            {
                var slot = Slots[s];
                if (slot == null || slot.Entity == null) continue;
                if (slot.AssignedDevice == dev) return true;
            }
            return false;
        }

        public static int FindDeviceIndex(InputDevice dev)
        {
            if (dev == null) return -1;
            var devices = GetConnectedDevices();
            for (int i = 0; i < devices.Count; i++)
            {
                if (devices[i] == dev) return i;
            }
            return -1;
        }

        /// <summary>
        /// Checks connected unassigned controllers for Start/Menu + A/Action1 drop-in trigger.
        /// Returns the device index if triggered, or -1.
        /// </summary>
        public static int PollDropInDeviceIndex()
        {
            if (!SplitScreenState.IsInWorld || SplitScreenState.ActivePlayerCount >= SplitScreenState.MaxPlayers)
                return -1;

            var devices = GetConnectedDevices();
            for (int i = 0; i < devices.Count; i++)
            {
                var dev = devices[i];
                if (dev == null || !dev.IsAttached) continue;
                if (IsDeviceAssignedToActiveSlot(dev)) continue;

                // Allow drop-in via Menu/Command/Start + Action1 (A / Cross)
                bool startHeld = (dev.Command != null && dev.Command.IsPressed) || dev.CommandWasPressed;
                bool aTriggered = dev.Action1 != null && (dev.Action1.WasPressed || dev.Action1.IsPressed);
                if (startHeld && aTriggered)
                {
                    return i;
                }
            }
            return -1;
        }

        public static void ClearAllSecondary()
        {
            for (int s = 1; s < SplitScreenState.MaxPlayers; s++)
            {
                UnregisterSlot(s);
            }
            UICamStates.Clear();
            ByUICamera.Clear();
            ByEntity.Clear();
            ByUI.Clear();
            Slots[0] = null;
            EnsurePrimaryRegistered();
            RefreshDeviceBindings(true);
            RestorePrimaryUICameraAndCursor();
        }

        /// <summary>
        /// Restores global UICamera delegates, primary UI camera viewport, primary input sets, and OS mouse cursor
        /// when leaving split-screen or returning to the Main Menu so the Main Menu NEVER freezes!
        /// </summary>
        public static void RestorePrimaryUICameraAndCursor()
        {
            try
            {
                UICamStates.Clear();

                if (CursorControllerAbs.softCursors != null)
                {
                    for (int i = CursorControllerAbs.softCursors.Count - 1; i >= 0; i--)
                    {
                        if (CursorControllerAbs.softCursors[i] == null)
                        {
                            CursorControllerAbs.softCursors.RemoveAt(i);
                        }
                    }
                }

                var menuUi = LocalPlayerUI.primaryUI;
                var primaryCc = menuUi != null ? menuUi.mCursorController : null;
                if (primaryCc != null)
                {
                    UICamera.GetMousePosition = primaryCc.GetScreenPosition;
                    UICamera.GetMouseButton = primaryCc.GetMouseButton;
                    UICamera.GetMouseButtonDown = primaryCc.GetMouseButtonDown;
                    UICamera.GetMouseButtonUp = primaryCc.GetMouseButtonUp;
                }
                else
                {
                    UICamera.GetMousePosition = GetPhysicalMousePosition;
                    UICamera.GetMouseButton = GetPhysicalMouseButton;
                    UICamera.GetMouseButtonDown = GetPhysicalMouseButtonDown;
                    UICamera.GetMouseButtonUp = GetPhysicalMouseButtonUp;
                }

                if (menuUi != null)
                {
                    if (menuUi.camera != null)
                    {
                        menuUi.camera.rect = new Rect(0f, 0f, 1f, 1f);
                        menuUi.camera.depth = 1.02f;
                        menuUi.camera.enabled = true;
                    }
                    if (menuUi.mUICamera != null)
                    {
                        menuUi.mUICamera.enabled = true;
                        menuUi.mUICamera.useMouse = true;
                        menuUi.mUICamera.useKeyboard = true;
                        menuUi.mUICamera.useController = true;
                    }
                    if (menuUi.mXUi != null)
                    {
                        menuUi.mXUi.SetScale(-1f);
                        menuUi.mXUi.updateAnchors();
                    }
                    if (primaryCc != null)
                    {
                        primaryCc.RefreshBounds();
                    }
                }

                if (PlatformManager.NativePlatform != null && PlatformManager.NativePlatform.Input != null)
                {
                    var p1Act = PlatformManager.NativePlatform.Input.PrimaryPlayer;
                    if (p1Act != null)
                    {
                        PlayerActionSet[] sets = new PlayerActionSet[]
                        {
                            p1Act,
                            p1Act.GUIActions,
                            p1Act.VehicleActions,
                            p1Act.PermanentActions
                        };
                        for (int i = 0; i < sets.Length; i++)
                        {
                            if (sets[i] == null) continue;
                            sets[i].IncludeDevices.Clear();
                            sets[i].ExcludeDevices.Clear();
                            sets[i].Device = null;
                        }
                        p1Act.Enabled = true;
                        if (p1Act.GUIActions != null) p1Act.GUIActions.Enabled = true;
                        if (p1Act.PermanentActions != null) p1Act.PermanentActions.Enabled = true;
                    }
                }

                if (SplitScreenState.ActivePlayerCount <= 1 && (GameManager.Instance == null || GameManager.Instance.World == null))
                {
                    Cursor.lockState = CursorLockMode.None;
                    Cursor.visible = true;
                    if (Time.timeScale == 0f)
                    {
                        Time.timeScale = 1f;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warning("[NativeSplitScreen] RestorePrimaryUICameraAndCursor warning: " + ex.Message);
            }
        }

        public static bool IsCursorWindowOpenForPlayer1()
        {
            if (SplitScreenState.MenuOpen || GUIWindowConsole.IsOpen())
                return true;

            var p1Slot = Slots[0];
            var p1Ui = p1Slot != null ? p1Slot.PlayerUI : null;
            if (p1Ui != null && p1Ui.windowManager != null &&
                (p1Ui.windowManager.IsModalWindowOpen() || p1Ui.windowManager.IsCursorWindowOpen()))
            {
                return true;
            }

            var menuUi = LocalPlayerUI.primaryUI;
            if (menuUi != null && menuUi.windowManager != null &&
                (menuUi.windowManager.IsModalWindowOpen() || menuUi.windowManager.IsCursorWindowOpen()))
            {
                return true;
            }

            return false;
        }

        public static void EnforcePlayer1HardwareCursorState()
        {
            if (SplitScreenState.ActivePlayerCount <= 1 || SplitScreenState.IsSlotGamepad(0))
                return;

            if (IsCursorWindowOpenForPlayer1())
            {
                if (Cursor.lockState == CursorLockMode.Locked)
                    Cursor.lockState = CursorLockMode.None;
                if (!Cursor.visible)
                    Cursor.visible = true;
                if (GameManager.Instance != null)
                    GameManager.Instance.bCursorVisible = true;
            }
        }

        public static void OnPlayerMoveControllerUpdatePrefix(PlayerMoveController pmc)
        {
            if (pmc == null || pmc.entityPlayerLocal == null) return;

            int slotIdx = -1;
            if (ByEntity.TryGetValue(pmc.entityPlayerLocal, out var slot))
            {
                slotIdx = slot.SlotIndex;
            }
            else if (pmc.playerUI != null)
            {
                slotIdx = GetSlotIndexForUI(pmc.playerUI);
            }

            if (slotIdx < 0) return;

            if (SplitScreenState.IsSlotGamepad(slotIdx))
            {
                if (slotIdx == 0 && !_hasSavedP1MouseSens && pmc.mouseLookSensitivity.sqrMagnitude > 0.0001f)
                {
                    _p1SavedMouseSens = pmc.mouseLookSensitivity;
                    _hasSavedP1MouseSens = true;
                }
                pmc.mouseLookSensitivity = Vector2.zero;
                pmc.skipMouseLookNextFrame = 2;
            }
            else if (slotIdx == 0 && _hasSavedP1MouseSens && pmc.mouseLookSensitivity.sqrMagnitude < 0.0001f)
            {
                pmc.mouseLookSensitivity = _p1SavedMouseSens;
            }

            // Ensure player input, PermanentActions (Inventory/Map/Menu/Cancel), and GUIActions (when modal/cursor window open) stay active
            if (!SplitScreenState.MenuOpen && pmc.playerUI != null && pmc.playerUI.windowManager != null)
            {
                bool modalOpen = pmc.playerUI.windowManager.IsModalWindowOpen() || pmc.playerUI.windowManager.IsCursorWindowOpen();
                var pi = pmc.playerInput;
                if (pi != null)
                {
                    if (pi.PermanentActions != null && !pi.PermanentActions.Enabled)
                    {
                        pi.PermanentActions.Enabled = true;
                    }
                    if (!modalOpen)
                    {
                        pmc.bAllowPlayerInput = true;
                        if (!pi.Enabled) pi.Enabled = true;
                        if (slotIdx > 0 && pi.GUIActions != null && pi.GUIActions.Enabled)
                        {
                            pi.GUIActions.Enabled = false;
                        }
                    }
                    else
                    {
                        if (pi.GUIActions != null && !pi.GUIActions.Enabled)
                        {
                            pi.GUIActions.Enabled = true;
                        }
                    }
                }
            }

            if (slotIdx == 0)
            {
                EnforcePlayer1HardwareCursorState();
            }

            // Temporarily prevent players from moving while the F7 split-screen menu is open
            if (SplitScreenState.MenuOpen)
            {
                pmc.skipMouseLookNextFrame = 2;
            }
        }
    }

    // ==================== HARMONY PATCHES ====================

    [HarmonyPatch(typeof(LocalPlayerUI), "get_playerInput")]
    public static class Patch_LocalPlayerUI_GetPlayerInput
    {
        public static bool Prefix(LocalPlayerUI __instance, ref PlayerActionsLocal __result)
        {
            if (SplitScreenInput.TryGetActionsForUI(__instance, out var act))
            {
                __result = act;
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(LocalPlayerUI), "get_ActionSetManager")]
    public static class Patch_LocalPlayerUI_GetActionSetManager
    {
        public static bool Prefix(LocalPlayerUI __instance, ref ActionSetManager __result)
        {
            if (SplitScreenInput.TryGetASMForUI(__instance, out var asm))
            {
                __result = asm;
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(EntityPlayerLocal), "get_playerInput")]
    public static class Patch_EntityPlayerLocal_GetPlayerInput
    {
        public static bool Prefix(EntityPlayerLocal __instance, ref PlayerActionsLocal __result)
        {
            if (SplitScreenInput.TryGetActionsForEntity(__instance, out var act))
            {
                __result = act;
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(PlayerMoveController), "get_playerInput")]
    public static class Patch_PlayerMoveController_GetPlayerInput
    {
        public static bool Prefix(PlayerMoveController __instance, ref PlayerActionsLocal __result)
        {
            if (__instance.playerUI != null && SplitScreenInput.TryGetActionsForUI(__instance.playerUI, out var uiAct))
            {
                __result = uiAct;
                return false;
            }
            if (__instance.entityPlayerLocal != null && SplitScreenInput.TryGetActionsForEntity(__instance.entityPlayerLocal, out var entAct))
            {
                __result = entAct;
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(LocalPlayerUI), nameof(LocalPlayerUI.SetupMenuSoftCursor))]
    public static class Patch_LocalPlayerUI_SetupMenuSoftCursor
    {
        public static bool Prefix(LocalPlayerUI __instance)
        {
            if (__instance == null || !SplitScreenInput.IsSecondaryUI(__instance)) return true;
            if (__instance.mCursorController == null && __instance.mUICamera != null && __instance.playerInput != null && __instance.playerInput.GUIActions != null)
            {
                // Preserve global UICamera delegates so secondary AddSoftCursor NEVER hijacks GUI(Menu) on exit!
                var prevPos = UICamera.GetMousePosition;
                var prevBtn = UICamera.GetMouseButton;
                var prevDown = UICamera.GetMouseButtonDown;
                var prevUp = UICamera.GetMouseButtonUp;

                __instance.mCursorController = CursorControllerAbs.AddSoftCursor(
                    __instance.mUICamera,
                    __instance.playerInput.GUIActions,
                    __instance.windowManager);

                if (prevPos != null) UICamera.GetMousePosition = prevPos;
                if (prevBtn != null) UICamera.GetMouseButton = prevBtn;
                if (prevDown != null) UICamera.GetMouseButtonDown = prevDown;
                if (prevUp != null) UICamera.GetMouseButtonUp = prevUp;

                if (__instance.mCursorController is SoftCursor sc)
                {
                    sc.cursorModeActive = true;
                }
            }
            return false;
        }
    }

    [HarmonyPatch(typeof(PlayerMoveController), nameof(PlayerMoveController.Respawn))]
    public static class Patch_PlayerMoveController_Respawn
    {
        public static bool Prefix(PlayerMoveController __instance, RespawnType _type)
        {
            if (__instance == null || __instance.entityPlayerLocal == null) return true;
            // Secondary players MUST NOT run stock PlayerMoveController.Respawn because it sets
            // world.GetPrimaryPlayer().Spawned = false, which freezes Player 1!
            if (SplitScreenInput.IsSecondaryPlayer(__instance.entityPlayerLocal))
            {
                if (_type == RespawnType.Died && SplitScreenState.ActivePlayerCount > 1)
                {
                    SplitScreenSpawner.OpenMultiplayerRespawnMenu(__instance.entityPlayerLocal);
                    return false;
                }
                __instance.entityPlayerLocal.Spawned = true;
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(PlayerMoveController), "Update")]
    public static class Patch_PlayerMoveController_Update
    {
        public static bool Prefix(PlayerMoveController __instance, out LocalPlayerUI __state)
        {
            __state = SplitScreenSpawner.CurrentPlayerUI;
            if (__instance == null || __instance.entityPlayerLocal == null || __instance.playerUI == null || __instance.gameManager == null)
            {
                // Disable orphaned/half-initialized PlayerMoveController so it can never spam NullReferenceException
                if (__instance != null) __instance.enabled = false;
                return false;
            }
            SplitScreenSpawner.CurrentPlayerUI = __instance.playerUI;
            SplitScreenInput.OnPlayerMoveControllerUpdatePrefix(__instance);
            return true;
        }

        public static void Finalizer(LocalPlayerUI __state)
        {
            SplitScreenSpawner.CurrentPlayerUI = __state;
        }
    }

    [HarmonyPatch(typeof(PlayerInputManager), "get_CurrentInputStyle")]
    public static class Patch_PlayerInputManager_GetCurrentInputStyle
    {
        public static bool Prefix(ref PlayerInputManager.InputStyle __result)
        {
            if (SplitScreenState.ActivePlayerCount <= 1) return true;

            int slotIdx = SplitScreenSpawner.CurrentPlayerUI != null
                ? SplitScreenInput.GetSlotIndexForUI(SplitScreenSpawner.CurrentPlayerUI)
                : 0;

            if (slotIdx > 0 || (slotIdx == 0 && SplitScreenState.IsSlotGamepad(0)))
            {
                __result = PlayerInputManager.InputStyle.XB1;
                return false;
            }

            // Lock Player 1's UI/SoftCursor to Keyboard+Mouse when Slot 0 is KB+M so P2's controller never hijacks P1's mouse!
            if (!SplitScreenState.IsSlotGamepad(0))
            {
                __result = PlayerInputManager.InputStyle.Keyboard;
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(SoftCursor), "Update")]
    public static class Patch_SoftCursor_Update
    {
        public static void Prefix(SoftCursor __instance, out LocalPlayerUI __state)
        {
            __state = SplitScreenSpawner.CurrentPlayerUI;
            if (__instance != null && SplitScreenState.ActivePlayerCount > 1 && __instance.uiCamera != null)
            {
                var ui = SplitScreenInput.GetUIForUICamera(__instance.uiCamera);
                if (ui != null)
                {
                    SplitScreenSpawner.CurrentPlayerUI = ui;
                }
            }
        }

        public static void Finalizer(LocalPlayerUI __state)
        {
            SplitScreenSpawner.CurrentPlayerUI = __state;
        }
    }

    [HarmonyPatch(typeof(SoftCursor), nameof(SoftCursor.GetScreenPosition))]
    public static class Patch_SoftCursor_GetScreenPosition
    {
        public static bool Prefix(SoftCursor __instance, ref Vector2 __result)
        {
            if (__instance != null && SplitScreenState.ActivePlayerCount > 1 && !SplitScreenInput.IsUIGamepadControlled(__instance.uiCamera))
            {
                __result = (Vector2)Input.mousePosition;
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(CursorControllerAbs), nameof(CursorControllerAbs.GetMouseButtonDown))]
    public static class Patch_CursorControllerAbs_GetMouseButtonDown
    {
        public static bool Prefix(CursorControllerAbs __instance, [HarmonyArgument(0)] UICamera.MouseButton _mouseButton, ref bool __result)
        {
            if (__instance != null && SplitScreenState.ActivePlayerCount > 1 && !SplitScreenInput.IsUIGamepadControlled(__instance.uiCamera))
            {
                __result = Input.GetMouseButtonDown((int)_mouseButton);
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(CursorControllerAbs), nameof(CursorControllerAbs.GetMouseButton))]
    public static class Patch_CursorControllerAbs_GetMouseButton
    {
        public static bool Prefix(CursorControllerAbs __instance, [HarmonyArgument(0)] UICamera.MouseButton _mouseButton, ref bool __result)
        {
            if (__instance != null && SplitScreenState.ActivePlayerCount > 1 && !SplitScreenInput.IsUIGamepadControlled(__instance.uiCamera))
            {
                __result = Input.GetMouseButton((int)_mouseButton);
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(CursorControllerAbs), nameof(CursorControllerAbs.GetMouseButtonUp))]
    public static class Patch_CursorControllerAbs_GetMouseButtonUp
    {
        public static bool Prefix(CursorControllerAbs __instance, [HarmonyArgument(0)] UICamera.MouseButton _mouseButton, ref bool __result)
        {
            if (__instance != null && SplitScreenState.ActivePlayerCount > 1 && !SplitScreenInput.IsUIGamepadControlled(__instance.uiCamera))
            {
                __result = Input.GetMouseButtonUp((int)_mouseButton);
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(SoftCursor), nameof(SoftCursor.HandleMovement))]
    public static class Patch_SoftCursor_HandleMovement
    {
        public static void Prefix(SoftCursor __instance)
        {
            if (__instance == null || SplitScreenState.ActivePlayerCount <= 1) return;
            if (SplitScreenInput.IsUIGamepadControlled(__instance.uiCamera))
            {
                // Prevents physical mouse delta from hijacking gamepad player's virtual cursor
                __instance.lastMousePosition = (Vector2)Input.mousePosition;
            }
        }
    }

    [HarmonyPatch(typeof(SoftCursor), "get_LastInputStyle")]
    public static class Patch_SoftCursor_GetLastInputStyle
    {
        public static bool Prefix(SoftCursor __instance, ref PlayerInputManager.InputStyle __result)
        {
            if (__instance == null || SplitScreenState.ActivePlayerCount <= 1) return true;
            if (SplitScreenInput.IsUIGamepadControlled(__instance.uiCamera))
            {
                __result = PlayerInputManager.InputStyle.XB1;
                return false;
            }
            if (!SplitScreenState.IsSlotGamepad(0))
            {
                __result = PlayerInputManager.InputStyle.Keyboard;
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(SoftCursor), "get_SoftcursorAllowed")]
    public static class Patch_SoftCursor_GetSoftcursorAllowed
    {
        public static bool Prefix(SoftCursor __instance, ref bool __result)
        {
            if (__instance == null || SplitScreenState.ActivePlayerCount <= 1) return true;

            var ui = SplitScreenInput.GetUIForUICamera(__instance.uiCamera);
            if (SplitScreenInput.IsSecondaryUI(ui))
            {
                bool ownOpen = ui != null && ui.windowManager != null &&
                    (ui.windowManager.IsModalWindowOpen() || ui.windowManager.IsCursorWindowOpen());
                if (ownOpen && __instance.guiActions != null && !__instance.guiActions.Enabled)
                {
                    __instance.guiActions.Enabled = true;
                }
                __result = (__instance.guiActions != null && __instance.guiActions.Enabled) && ownOpen;
                return false;
            }

            bool p1Open = SplitScreenInput.IsCursorWindowOpenForPlayer1();
            __result = (__instance.guiActions != null && __instance.guiActions.Enabled) && p1Open;
            return false;
        }
    }

    public struct SavedHardwareCursorState
    {
        public bool Saved;
        public CursorLockMode LockState;
        public bool Visible;
        public bool GmCursorVisible;
    }

    [HarmonyPatch(typeof(SoftCursor), nameof(SoftCursor.SetVisible))]
    public static class Patch_SoftCursor_SetVisible
    {
        public static void Prefix(SoftCursor __instance, bool _visible, out SavedHardwareCursorState __state)
        {
            __state = default;
            if (__instance == null || SplitScreenState.ActivePlayerCount <= 1) return;

            if (_visible && SplitScreenInput.IsUIGamepadControlled(__instance.uiCamera))
            {
                // Keep virtual controller arrow visible inside Trader Dialog / Quest Offer windows!
                __instance.cursorModeActive = true;
            }

            var ui = SplitScreenInput.GetUIForUICamera(__instance.uiCamera);
            if (SplitScreenInput.IsSecondaryUI(ui))
            {
                // Prevent secondary gamepad SoftCursor from ever locking or hiding Player 1's Windows mouse cursor!
                __state = new SavedHardwareCursorState
                {
                    Saved = true,
                    LockState = Cursor.lockState,
                    Visible = Cursor.visible,
                    GmCursorVisible = GameManager.Instance != null && GameManager.Instance.bCursorVisible
                };
            }
        }

        public static void Postfix(SavedHardwareCursorState __state)
        {
            if (__state.Saved)
            {
                Cursor.lockState = __state.LockState;
                Cursor.visible = __state.Visible;
                if (GameManager.Instance != null)
                {
                    GameManager.Instance.bCursorVisible = __state.GmCursorVisible;
                }
            }
            SplitScreenInput.EnforcePlayer1HardwareCursorState();
        }
    }

    [HarmonyPatch(typeof(SoftCursor), nameof(SoftCursor.SetCursorHidden))]
    public static class Patch_SoftCursor_SetCursorHidden
    {
        public static void Prefix(SoftCursor __instance, out SavedHardwareCursorState __state)
        {
            __state = default;
            if (__instance == null || SplitScreenState.ActivePlayerCount <= 1) return;

            var ui = SplitScreenInput.GetUIForUICamera(__instance.uiCamera);
            if (SplitScreenInput.IsSecondaryUI(ui))
            {
                __state = new SavedHardwareCursorState
                {
                    Saved = true,
                    LockState = Cursor.lockState,
                    Visible = Cursor.visible,
                    GmCursorVisible = GameManager.Instance != null && GameManager.Instance.bCursorVisible
                };
            }
        }

        public static void Postfix(SavedHardwareCursorState __state)
        {
            if (__state.Saved)
            {
                Cursor.lockState = __state.LockState;
                Cursor.visible = __state.Visible;
                if (GameManager.Instance != null)
                {
                    GameManager.Instance.bCursorVisible = __state.GmCursorVisible;
                }
            }
            SplitScreenInput.EnforcePlayer1HardwareCursorState();
        }
    }

    [HarmonyPatch(typeof(SoftCursor), nameof(SoftCursor.SetNavigationTarget))]
    public static class Patch_SoftCursor_SetNavigationTarget
    {
        public static void Postfix(SoftCursor __instance)
        {
            if (__instance == null || SplitScreenState.ActivePlayerCount <= 1) return;
            if (SplitScreenInput.IsUIGamepadControlled(__instance.uiCamera))
            {
                // XUiC_DialogResponseList calls SetNavigationTarget which sets cursorModeActive=false
                // and hides the gamepad arrow. Restore free-cursor mode so the gamepad arrow never disappears!
                var ui = SplitScreenInput.GetUIForUICamera(__instance.uiCamera);
                bool ownOpen = ui != null && ui.windowManager != null &&
                    (ui.windowManager.IsModalWindowOpen() || ui.windowManager.IsCursorWindowOpen());
                __instance.cursorModeActive = true;
                if (ownOpen && !__instance.hidden)
                {
                    __instance.SetVisible(true);
                }
            }
            SplitScreenInput.EnforcePlayer1HardwareCursorState();
        }
    }

    [HarmonyPatch(typeof(CursorControllerAbs), nameof(CursorControllerAbs.RefreshBounds))]
    public static class Patch_CursorControllerAbs_RefreshBounds
    {
        public static void Postfix(CursorControllerAbs __instance)
        {
            if (__instance == null || SplitScreenState.ActivePlayerCount <= 1) return;
            if (__instance.activeBounds != null && __instance.activeBounds.Count > 0) return;
            if (__instance.uiCamera == null) return;

            Camera cam = __instance.uiCamera.GetComponent<Camera>();
            if (cam == null) return;

            Rect pr = cam.pixelRect;
            __instance.currentBounds.SetMinMax(
                new Vector3(pr.xMin, pr.yMin, 0f),
                new Vector3(pr.xMax, pr.yMax, 0f));
        }
    }

    [HarmonyPatch(typeof(UICamera), "get_handlesEvents")]
    public static class Patch_UICamera_GetHandlesEvents
    {
        public static void Postfix(UICamera __instance, ref bool __result)
        {
            if (__result || __instance == null || SplitScreenState.ActivePlayerCount <= 1) return;
            if (!__instance.enabled || !__instance.gameObject.activeInHierarchy) return;

            var ui = SplitScreenInput.GetUIForUICamera(__instance);
            if (ui == null) return;

            if (ui == LocalPlayerUI.primaryUI)
            {
                // LocalPlayerUI.primaryUI ("GUI(Menu)") shares its UICamera with "GUI(Player1)"!
                // Always allow it to process events in split-screen so Player 1's mouse & menus work!
                __result = true;
                return;
            }

            // Allow all active secondary players' UICameras to process events too!
            if (SplitScreenInput.GetSlotIndexForUI(ui) >= 0)
            {
                __result = true;
            }
        }
    }

    [HarmonyPatch(typeof(UICamera), "ProcessEvents")]
    public static class Patch_UICamera_ProcessEvents
    {
        public struct ProcessEventsState
        {
            public SplitScreenInput.UICameraContextToken CamToken;
            public LocalPlayerUI PrevUI;
            public EntityPlayer PrevPlayer;
            public int PrevOverrideDepth;
            public bool Swapped;
        }

        public static void Prefix(UICamera __instance, out ProcessEventsState __state)
        {
            __state = new ProcessEventsState
            {
                PrevUI = SplitScreenSpawner.CurrentPlayerUI,
                PrevPlayer = SplitScreenSpawner.CurrentXUiPlayer,
                PrevOverrideDepth = SplitScreenSpawner.PrimaryContextOverrideDepth
            };

            if (__instance == null || SplitScreenState.ActivePlayerCount <= 1) return;

            SplitScreenInput.PushUICameraState(__instance, true, out __state.CamToken);
            __state.Swapped = true;

            var ui = SplitScreenInput.GetUIForUICamera(__instance);
            if (ui != null)
            {
                // If GUI(Menu) has no modal open, route XUiM_Player context to Player 1's in-game UI
                if (ui == LocalPlayerUI.primaryUI && (ui.windowManager == null || !ui.windowManager.IsModalWindowOpen()))
                {
                    var p1Slot = SplitScreenInput.GetSlot(0);
                    if (p1Slot != null && p1Slot.PlayerUI != null)
                    {
                        ui = p1Slot.PlayerUI;
                    }
                }
                SplitScreenSpawner.CurrentPlayerUI = ui;
                if (ui.entityPlayer != null)
                {
                    SplitScreenSpawner.CurrentXUiPlayer = ui.entityPlayer;
                    SplitScreenSpawner.PrimaryContextOverrideDepth++;
                }
            }
        }

        public static void Finalizer(ProcessEventsState __state)
        {
            if (__state.Swapped)
            {
                SplitScreenInput.PopUICameraState(__state.CamToken, true);
            }
            SplitScreenSpawner.CurrentPlayerUI = __state.PrevUI;
            SplitScreenSpawner.CurrentXUiPlayer = __state.PrevPlayer;
            SplitScreenSpawner.PrimaryContextOverrideDepth = __state.PrevOverrideDepth;
        }
    }

    [HarmonyPatch(typeof(XUi_FallThrough), "Start")]
    public static class Patch_XUi_FallThrough_Start
    {
        public static bool Prefix(XUi_FallThrough __instance)
        {
            // Prevent secondary players' XUi_FallThrough.Start() from clobbering global UICamera.fallThrough!
            if (__instance != null && __instance.xui != null && SplitScreenInput.IsSecondaryUI(__instance.xui.playerUI))
            {
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(XUi_FallThrough), "Update")]
    public static class Patch_XUi_FallThrough_Update
    {
        public static void Prefix(XUi_FallThrough __instance, out Patch_UICamera_ProcessEvents.ProcessEventsState __state)
        {
            __state = new Patch_UICamera_ProcessEvents.ProcessEventsState
            {
                PrevUI = SplitScreenSpawner.CurrentPlayerUI,
                PrevPlayer = SplitScreenSpawner.CurrentXUiPlayer,
                PrevOverrideDepth = SplitScreenSpawner.PrimaryContextOverrideDepth
            };

            if (__instance == null || __instance.xui == null || __instance.xui.playerUI == null || SplitScreenState.ActivePlayerCount <= 1)
                return;

            var pui = __instance.xui.playerUI;
            var uiCam = pui.uiCamera;
            if (uiCam != null)
            {
                SplitScreenInput.PushUICameraState(uiCam, true, out __state.CamToken);
                __state.Swapped = true;
            }

            SplitScreenSpawner.CurrentPlayerUI = pui;
            if (pui.entityPlayer != null)
            {
                SplitScreenSpawner.CurrentXUiPlayer = pui.entityPlayer;
                SplitScreenSpawner.PrimaryContextOverrideDepth++;
            }
        }

        public static void Finalizer(Patch_UICamera_ProcessEvents.ProcessEventsState __state)
        {
            if (__state.Swapped)
            {
                SplitScreenInput.PopUICameraState(__state.CamToken, true);
            }
            SplitScreenSpawner.CurrentPlayerUI = __state.PrevUI;
            SplitScreenSpawner.CurrentXUiPlayer = __state.PrevPlayer;
            SplitScreenSpawner.PrimaryContextOverrideDepth = __state.PrevOverrideDepth;
        }
    }
}
