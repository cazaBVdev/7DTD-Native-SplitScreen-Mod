using System;
using System.IO;
using UnityEngine;

namespace SevenDaysSplitScreen
{
    public enum SplitLanguage
    {
        ES = 0,
        EN = 1,
        PT = 2
    }

    public enum ControlMode
    {
        AllControllers = 0,
        Mixed_P1KeyboardMouse = 1
    }

    public enum SplitLayout
    {
        Auto = 0,
        TwoP_Horizontal_TopBottom = 1,
        TwoP_Vertical_LeftRight = 2,
        ThreeP_TwoTop_OneBottom = 3,
        ThreeP_OneTop_TwoBottom = 4,
        Grid_2x2 = 5
    }

    public class PlayerSlotConfig
    {
        public int SlotIndex;
        /// <summary>
        /// -1 = Auto-assign connected device, -2 = Keyboard+Mouse (only valid for slot 0 in Mixed mode),
        /// 0..N = specific InControl.InputManager.Devices index.
        /// </summary>
        public int AssignedDeviceIndex = -1;
        public bool SpawnNearP1 = true;
    }

    public static class SplitScreenState
    {
        public const int MaxPlayers = 4;
        public const string ModVersion = "1.7.4";

        public static string ModFolderPath = "";
        public static string ConfigFilePath = "";

        public static SplitLanguage Language = SplitLanguage.ES;
        public static ControlMode ControlMode = ControlMode.AllControllers;
        public static SplitLayout Layout = SplitLayout.Auto;
        public static int TargetPlayerCount = 3;
        public static bool AutoJoinOnWorldLoad = false;
        public static bool ShowDropInBanner = true;
        public static bool ComfortWideFov = true;
        public static float HudScaleMultiplier = 0.85f;
        public static float WidePaneFov = 43f;
        public static bool PerformancePreset = false;
        public static bool SpawnNearP1 = true;
        public static bool SuppressAutoErrorConsole = true;

        public static bool MenuOpen = false;
        public static bool IsInWorld = false;
        public static int ActivePlayerCount = 1;

        public static readonly PlayerSlotConfig[] SlotConfigs = new PlayerSlotConfig[MaxPlayers]
        {
            new PlayerSlotConfig { SlotIndex = 0, AssignedDeviceIndex = -1 },
            new PlayerSlotConfig { SlotIndex = 1, AssignedDeviceIndex = -1 },
            new PlayerSlotConfig { SlotIndex = 2, AssignedDeviceIndex = -1 },
            new PlayerSlotConfig { SlotIndex = 3, AssignedDeviceIndex = -1 }
        };

        // Cached graphics settings for restoring after PerformancePreset is toggled off
        public static bool SavedGfxValid = false;
        public static float SavedShadowDistance = 80f;
        public static int SavedShadowCascades = 4;
        public static int SavedPixelLightCount = 4;
        public static float SavedLodBias = 1.5f;

        public static SplitLayout GetEffectiveLayout(int activeCount)
        {
            if (activeCount <= 1) return SplitLayout.Auto;
            if (activeCount == 2)
            {
                if (Layout == SplitLayout.TwoP_Vertical_LeftRight) return SplitLayout.TwoP_Vertical_LeftRight;
                return SplitLayout.TwoP_Horizontal_TopBottom;
            }
            if (activeCount == 3)
            {
                if (Layout == SplitLayout.ThreeP_OneTop_TwoBottom) return SplitLayout.ThreeP_OneTop_TwoBottom;
                if (Layout == SplitLayout.Grid_2x2) return SplitLayout.Grid_2x2;
                return SplitLayout.ThreeP_TwoTop_OneBottom;
            }
            return SplitLayout.Grid_2x2;
        }

        public static bool IsSlotGamepad(int slotIndex)
        {
            if (slotIndex < 0 || slotIndex >= MaxPlayers) return false;
            if (slotIndex == 0)
            {
                // Safety: only switch Player 1 off Keyboard+Mouse if Slot 0 actually has a connected gamepad assigned
                return ControlMode == ControlMode.AllControllers
                    && ActivePlayerCount > 1
                    && SplitScreenInput.GetDeviceForSlot(0) != null;
            }
            return true;
        }

        public static bool IsSlotKeyboardMouse(int slotIndex)
        {
            if (slotIndex != 0) return false;
            if (ControlMode == ControlMode.Mixed_P1KeyboardMouse || ActivePlayerCount <= 1)
                return true;
            // Fallback to KB+M for Player 1 if fewer gamepads are connected than needed so P1 is NEVER locked out
            return SplitScreenInput.GetDeviceForSlot(0) == null;
        }

        public static void DetectDefaultLanguage()
        {
            try
            {
                switch (Application.systemLanguage)
                {
                    case SystemLanguage.Spanish:
                        Language = SplitLanguage.ES;
                        break;
                    case SystemLanguage.Portuguese:
                        Language = SplitLanguage.PT;
                        break;
                    default:
                        Language = SplitLanguage.EN;
                        break;
                }
            }
            catch
            {
                Language = SplitLanguage.ES;
            }
        }

        public static void LoadConfig(string modFolder)
        {
            ModFolderPath = modFolder ?? "";
            ConfigFilePath = string.IsNullOrEmpty(ModFolderPath)
                ? ""
                : Path.Combine(ModFolderPath, "config.ini");

            DetectDefaultLanguage();

            if (string.IsNullOrEmpty(ConfigFilePath) || !File.Exists(ConfigFilePath))
            {
                return;
            }

            try
            {
                string[] lines = File.ReadAllLines(ConfigFilePath);
                foreach (string raw in lines)
                {
                    string line = raw.Trim();
                    if (string.IsNullOrEmpty(line) || line.StartsWith("#") || line.StartsWith(";"))
                        continue;

                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;

                    string key = line.Substring(0, eq).Trim();
                    string val = line.Substring(eq + 1).Trim();

                    int iVal;
                    float fVal;
                    bool bVal;

                    switch (key)
                    {
                        case "Language":
                            if (Enum.TryParse(val, true, out SplitLanguage lang)) Language = lang;
                            break;
                        case "ControlMode":
                            if (Enum.TryParse(val, true, out ControlMode cm)) ControlMode = cm;
                            break;
                        case "Layout":
                            if (Enum.TryParse(val, true, out SplitLayout lay)) Layout = lay;
                            break;
                        case "TargetPlayerCount":
                            if (int.TryParse(val, out iVal)) TargetPlayerCount = Mathf.Clamp(iVal, 2, 4);
                            break;
                        case "AutoJoinOnWorldLoad":
                            if (bool.TryParse(val, out bVal)) AutoJoinOnWorldLoad = bVal;
                            break;
                        case "ShowDropInBanner":
                            if (bool.TryParse(val, out bVal)) ShowDropInBanner = bVal;
                            break;
                        case "ComfortWideFov":
                            if (bool.TryParse(val, out bVal)) ComfortWideFov = bVal;
                            break;
                        case "HudScaleMultiplier":
                            if (float.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out fVal))
                                HudScaleMultiplier = Mathf.Clamp(fVal, 0.55f, 1.25f);
                            break;
                        case "WidePaneFov":
                            if (float.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out fVal))
                                WidePaneFov = Mathf.Clamp(fVal, 35f, 75f);
                            break;
                        case "PerformancePreset":
                            if (bool.TryParse(val, out bVal)) PerformancePreset = bVal;
                            break;
                        case "SpawnNearP1":
                            if (bool.TryParse(val, out bVal)) SpawnNearP1 = bVal;
                            break;
                        case "SuppressAutoErrorConsole":
                            if (bool.TryParse(val, out bVal)) SuppressAutoErrorConsole = bVal;
                            break;
                        case "Slot0Device":
                            if (int.TryParse(val, out iVal)) SlotConfigs[0].AssignedDeviceIndex = iVal;
                            break;
                        case "Slot1Device":
                            if (int.TryParse(val, out iVal)) SlotConfigs[1].AssignedDeviceIndex = iVal;
                            break;
                        case "Slot2Device":
                            if (int.TryParse(val, out iVal)) SlotConfigs[2].AssignedDeviceIndex = iVal;
                            break;
                        case "Slot3Device":
                            if (int.TryParse(val, out iVal)) SlotConfigs[3].AssignedDeviceIndex = iVal;
                            break;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warning("[NativeSplitScreen] Failed to read config.ini: " + ex.Message);
            }
        }

        public static void SaveConfig()
        {
            if (string.IsNullOrEmpty(ConfigFilePath)) return;
            try
            {
                var inv = System.Globalization.CultureInfo.InvariantCulture;
                string content =
                    "# 7 Days to Die Native Split-Screen Configuration\n" +
                    "Language=" + Language + "\n" +
                    "ControlMode=" + ControlMode + "\n" +
                    "Layout=" + Layout + "\n" +
                    "TargetPlayerCount=" + TargetPlayerCount + "\n" +
                    "AutoJoinOnWorldLoad=" + AutoJoinOnWorldLoad + "\n" +
                    "ShowDropInBanner=" + ShowDropInBanner + "\n" +
                    "ComfortWideFov=" + ComfortWideFov + "\n" +
                    "HudScaleMultiplier=" + HudScaleMultiplier.ToString("0.00", inv) + "\n" +
                    "WidePaneFov=" + WidePaneFov.ToString("0.0", inv) + "\n" +
                    "PerformancePreset=" + PerformancePreset + "\n" +
                    "SpawnNearP1=" + SpawnNearP1 + "\n" +
                    "SuppressAutoErrorConsole=" + SuppressAutoErrorConsole + "\n" +
                    "Slot0Device=" + SlotConfigs[0].AssignedDeviceIndex + "\n" +
                    "Slot1Device=" + SlotConfigs[1].AssignedDeviceIndex + "\n" +
                    "Slot2Device=" + SlotConfigs[2].AssignedDeviceIndex + "\n" +
                    "Slot3Device=" + SlotConfigs[3].AssignedDeviceIndex + "\n";

                File.WriteAllText(ConfigFilePath, content);
            }
            catch (Exception ex)
            {
                Log.Warning("[NativeSplitScreen] Failed to save config.ini: " + ex.Message);
            }
        }

        public static void ApplyPerformancePreset(bool enable)
        {
            try
            {
                if (enable)
                {
                    if (!SavedGfxValid)
                    {
                        SavedShadowDistance = QualitySettings.shadowDistance;
                        SavedShadowCascades = QualitySettings.shadowCascades;
                        SavedPixelLightCount = QualitySettings.pixelLightCount;
                        SavedLodBias = QualitySettings.lodBias;
                        SavedGfxValid = true;
                    }
                    // Smart multi-camera GPU optimization: reduce expensive per-camera shadow cascades & pixel lights
                    // while keeping crisp textures and geometry!
                    float maxShadow = ActivePlayerCount >= 3 ? 25f : 35f;
                    QualitySettings.shadowDistance = Mathf.Min(SavedShadowDistance, maxShadow);
                    QualitySettings.shadowCascades = Mathf.Min(SavedShadowCascades, 2);
                    QualitySettings.pixelLightCount = Mathf.Min(SavedPixelLightCount, 2);
                    QualitySettings.lodBias = Mathf.Min(SavedLodBias, ActivePlayerCount >= 3 ? 0.9f : 1.15f);
                }
                else if (SavedGfxValid)
                {
                    QualitySettings.shadowDistance = SavedShadowDistance;
                    QualitySettings.shadowCascades = SavedShadowCascades;
                    QualitySettings.pixelLightCount = SavedPixelLightCount;
                    QualitySettings.lodBias = SavedLodBias;
                    SavedGfxValid = false;
                }
            }
            catch (Exception ex)
            {
                Log.Warning("[NativeSplitScreen] ApplyPerformancePreset error: " + ex.Message);
            }
        }

        public static string T(string key)
        {
            switch (Language)
            {
                case SplitLanguage.EN: return LocEN(key);
                case SplitLanguage.PT: return LocPT(key);
                default: return LocES(key);
            }
        }

        private static string LocES(string k)
        {
            switch (k)
            {
                case "title": return "7DTD Pantalla Dividida Nativa v" + ModVersion;
                case "subtitle": return "1 ventana • 100% offline • 2-4 jugadores";
                case "lang": return "Idioma:";
                case "mode": return "Modo de Control:";
                case "mode_all_pads": return "Todos con Mando (2-4)";
                case "mode_mixed": return "J1 Teclado+Ratón + Mandos";
                case "players_preset": return "Jugadores objetivo:";
                case "auto_join": return "Auto-unir jugadores al cargar partida";
                case "spawn_near": return "Aparecer cerca de J1 al unirse";
                case "show_banner": return "Mostrar aviso de unión rápida";
                case "layout": return "Distribución de Pantalla:";
                case "lay_auto": return "Automática";
                case "lay_2h": return "2J Horizontal";
                case "lay_2v": return "2J Vertical";
                case "lay_3tb": return "3J: 2 Arriba + 1 Abajo";
                case "lay_3bt": return "3J: 1 Arriba + 2 Abajo";
                case "lay_grid": return "Cuadrícula 2×2";
                case "controllers": return "Controles Detectados (Conexión en vivo):";
                case "no_pads": return "Ningún mando detectado. Conecta uno y aparecerá aquí.";
                case "slot": return "Jugador";
                case "active": return "Activo";
                case "waiting": return "Inactivo";
                case "kbm": return "Teclado + Ratón";
                case "auto_pad": return "Auto";
                case "none_pad": return "Sin mando";
                case "hud_scale": return "Escala del HUD:";
                case "wide_fov": return "FOV cómodo en pantallas anchas";
                case "fov_val": return "FOV pantalla ancha:";
                case "perf_mode": return "Modo Rendimiento Split-Screen (sombras/luces)";
                case "add_player": return "+ Añadir";
                case "remove_player": return "- Quitar";
                case "teleport_all": return "Teletransportar J2-J4 hacia J1";
                case "save_all": return "Guardar progreso J2-J4";
                case "apply_layout": return "Aplicar vista";
                case "close": return "Cerrar (F7)";
                case "in_menu_hint": return "Configura antes de cargar un mundo offline o pulsa F7 en partida.";
                case "banner": return "Pantalla Dividida: [F7] Menú  |  Mando sin asignar: [Start + A] para unirse";
                case "status_players": return "Jugadores activos:";
                case "open_combo": return "Atajo mando: Mantén [Select + Start]";
                case "main_menu_btn": return "PANTALLA DIVIDIDA (2-4J)";
                case "quick_mode": return "Modo al cargar partida:";
                case "solo_1p": return "1 J (Solo)";
                case "auto_ready": return "Listo: {0} jugadores entrarán automáticamente al cargar el mundo.";
                case "solo_ready": return "Modo normal (1 jugador). Elige 2J, 3J o 4J para entrar todos a la vez.";
                case "p1_kbm_fallback": return "J1 usa Teclado+Ratón automáticamente (faltan mandos para todos).";
                case "audio_assert_tip": return "Si aparece 'psymodel.c' al iniciar el juego, es un aviso de audio FMOD: pulsa Omitir.";
                case "hide_console": return "Bloquear apertura automática de consola en J1 (F1 manual sigue activo)";
                case "exit_match": return "Salir al Menú Principal";
                default: return k;
            }
        }

        private static string LocEN(string k)
        {
            switch (k)
            {
                case "title": return "7DTD Native Split-Screen v" + ModVersion;
                case "subtitle": return "1 window • 100% offline • 2-4 players";
                case "lang": return "Language:";
                case "mode": return "Control Mode:";
                case "mode_all_pads": return "All Controllers (2-4)";
                case "mode_mixed": return "P1 KB+Mouse + Pads";
                case "players_preset": return "Target players:";
                case "auto_join": return "Auto-join players on world load";
                case "spawn_near": return "Spawn near P1 when joining";
                case "show_banner": return "Show quick drop-in banner";
                case "layout": return "Screen Layout:";
                case "lay_auto": return "Automatic";
                case "lay_2h": return "2P Horizontal";
                case "lay_2v": return "2P Vertical";
                case "lay_3tb": return "3P: 2 Top + 1 Bottom";
                case "lay_3bt": return "3P: 1 Top + 2 Bottom";
                case "lay_grid": return "2×2 Grid";
                case "controllers": return "Detected Controllers (Hot-plug ready):";
                case "no_pads": return "No controllers detected. Plug one in to see it here.";
                case "slot": return "Player";
                case "active": return "Active";
                case "waiting": return "Inactive";
                case "kbm": return "Keyboard + Mouse";
                case "auto_pad": return "Auto";
                case "none_pad": return "No pad";
                case "hud_scale": return "HUD Scale:";
                case "wide_fov": return "Comfort FOV on wide panes";
                case "fov_val": return "Wide pane FOV:";
                case "perf_mode": return "Split-Screen Performance Mode (shadows/lights)";
                case "add_player": return "+ Add";
                case "remove_player": return "- Remove";
                case "teleport_all": return "Teleport P2-P4 to P1";
                case "save_all": return "Save P2-P4 progress";
                case "apply_layout": return "Apply layout";
                case "close": return "Close (F7)";
                case "in_menu_hint": return "Configure before loading an offline world or press F7 in-game.";
                case "banner": return "Split-Screen: [F7] Menu  |  Unassigned pad: [Start + A] to drop in";
                case "status_players": return "Active players:";
                case "open_combo": return "Pad shortcut: Hold [Select + Start]";
                case "main_menu_btn": return "SPLIT-SCREEN (2-4P)";
                case "quick_mode": return "Mode on world load:";
                case "solo_1p": return "1 P (Solo)";
                case "auto_ready": return "Ready: {0} players will auto-join when the world loads.";
                case "solo_ready": return "Single-player mode (1P). Pick 2P, 3P, or 4P to spawn together.";
                case "p1_kbm_fallback": return "P1 stays on KB+Mouse automatically (not enough pads connected).";
                case "audio_assert_tip": return "If 'psymodel.c' pops up at boot, it's an FMOD audio assert: click Ignore.";
                case "hide_console": return "Block automatic error console popup on P1 (manual F1 still works)";
                case "exit_match": return "Exit to Main Menu";
                default: return k;
            }
        }

        private static string LocPT(string k)
        {
            switch (k)
            {
                case "title": return "7DTD Tela Dividida Nativa v" + ModVersion;
                case "subtitle": return "1 janela • 100% offline • 2-4 jogadores";
                case "lang": return "Idioma:";
                case "mode": return "Modo de Controle:";
                case "mode_all_pads": return "Todos no Controle (2-4)";
                case "mode_mixed": return "J1 Teclado+Mouse + Controles";
                case "players_preset": return "Jogadores alvo:";
                case "auto_join": return "Entrar automaticamente ao carregar";
                case "spawn_near": return "Nascer perto do J1 ao entrar";
                case "show_banner": return "Mostrar aviso de entrada rápida";
                case "layout": return "Layout da Tela:";
                case "lay_auto": return "Automático";
                case "lay_2h": return "2J Horizontal";
                case "lay_2v": return "2J Vertical";
                case "lay_3tb": return "3J: 2 Cima + 1 Baixo";
                case "lay_3bt": return "3J: 1 Cima + 2 Baixo";
                case "lay_grid": return "Grade 2×2";
                case "controllers": return "Controles Detectados (Em tempo real):";
                case "no_pads": return "Nenhum controle detectado. Conecte um para aparecer aqui.";
                case "slot": return "Jogador";
                case "active": return "Ativo";
                case "waiting": return "Inativo";
                case "kbm": return "Teclado + Mouse";
                case "auto_pad": return "Auto";
                case "none_pad": return "Sem controle";
                case "hud_scale": return "Escala do HUD:";
                case "wide_fov": return "FOV confortável em telas largas";
                case "fov_val": return "FOV tela larga:";
                case "perf_mode": return "Modo Desempenho (sombras/luzes)";
                case "add_player": return "+ Adicionar";
                case "remove_player": return "- Remover";
                case "teleport_all": return "Teleportar J2-J4 para J1";
                case "save_all": return "Salvar progresso J2-J4";
                case "apply_layout": return "Aplicar vista";
                case "close": return "Fechar (F7)";
                case "in_menu_hint": return "Configure antes de carregar um mundo offline ou aperte F7 no jogo.";
                case "banner": return "Tela Dividida: [F7] Menu  |  Controle livre: [Start + A] para entrar";
                case "status_players": return "Jogadores ativos:";
                case "open_combo": return "Atalho controle: Segure [Select + Start]";
                case "main_menu_btn": return "TELA DIVIDIDA (2-4J)";
                case "quick_mode": return "Modo ao carregar mundo:";
                case "solo_1p": return "1 J (Solo)";
                case "auto_ready": return "Pronto: {0} jogadores entrarão automaticamente ao carregar o mundo.";
                case "solo_ready": return "Modo normal (1 jogador). Escolha 2J, 3J ou 4J para entrar juntos.";
                case "p1_kbm_fallback": return "J1 fica no Teclado+Mouse (faltam controles conectados).";
                case "audio_assert_tip": return "Se aparecer 'psymodel.c' ao abrir, é aviso de áudio FMOD: clique Ignorar.";
                case "hide_console": return "Bloquear abertura automática do console no J1 (F1 manual continua ativo)";
                case "exit_match": return "Sair para o Menu Principal";
                default: return k;
            }
        }
    }
}
