# 7 Days to Die — Native Split-Screen Mod (`v1.7.4`) | 2–4 Players • 100% Offline

Pantalla dividida **100 % nativa en una sola ventana y un solo proceso** para **7 Days to Die** (sin servidores externos, sin abrir múltiples copias del juego, compatible con Steam y carpeta directa).

> **📥 Descarga directa lista para jugar:** Ve a la sección [**Releases**](../../releases/latest) a la derecha y descarga **`7DTD_NativeSplitScreen_v1.7.4.zip`**.
>
> **🛠️ Proyecto en Desarrollo Activo:** Este mod recibe actualizaciones frecuentes de compatibilidad y rendimiento. Si encuentras algún error o detalle con tus mandos o tu PC, repórtalo en la pestaña [**Issues**](../../issues) para corregirlo en las próximas versiones.

---

## Características Principales
- **1 sola instancia de `7DaysToDie.exe`**: verdadero split-screen local en tiempo real sin multiplicar el consumo de RAM por 4.
- **2 a 4 jugadores en 1 PC**: incluye vistas *2J Horizontal (Arriba/Abajo)*, *2J Vertical (Izquierda/Derecha)*, *3J (2+1 o 1+2)* y *4J Cuadrícula 2×2*.
- **Controles independientes aislados**:
  - **Modo Mixto**: Jugador 1 con **Teclado + Ratón** y Jugadores 2–4 con **Mandos** (Xbox, DualShock/DualSense, XInput/genéricos).
  - **Todos con Mando**: 2 a 4 mandos independientes desde el sofá.
  - Conexión en caliente (*hot-plug*) y unión rápida en mitad de partida pulsando **`Start + A`** en cualquier mando libre.
- **Inventarios, mochilas, saqueo, comerciantes y guardado independientes**:
  - Cada jugador tiene su propia cámara, HUD, barra rápida, mochila, menú de reaparición por panel y progreso guardado automáticamente (`SplitScreen_P2.ttp` .. `SplitScreen_P4.ttp`).
- **Carga independiente de biomas (`ChunkObserver`)**: los jugadores pueden separarse kilómetros o explorar biomas distintos sin correa invisible *(se recomienda instalar el juego en un SSD si se separan a biomas muy lejanos)*.
- **Menú integrado en el juego (`Español` / `English` / `Português`)**: botón **`PANTALLA DIVIDIDA (2-4J)`** en el Menú Principal o tecla **`F7`** (o **`Select + Start`** en mando) en cualquier momento.

---

## Instalación Rápida (100 % limpia — Sin `.bat` ni ventanas negras)

1. Descarga **`7DTD_NativeSplitScreen_v1.7.4.zip`** desde [**Releases**](../../releases/latest) y copia la carpeta **`Mods`** dentro de la carpeta raíz de *7 Days to Die* (donde está `7DaysToDie.exe`).
   - *(Requiere que esté presente la carpeta `Mods\0_TFP_Harmony`, que ya viene incluida de fábrica con el juego).*
2. **Desactiva EasyAntiCheat (EAC) una sola vez** para permitir que el juego cargue mods C#/Harmony:
   - **En Steam:** Pulsa **Jugar** → elige **"Mostrar lanzador del juego (Show Game Launcher)"** → desmarca **"Use EasyAntiCheat (EAC)"** → pulsa **"Run & Save as default"**.
   - **Sin Steam / Carpeta directa:** Abre **`7dLauncher.exe`** en la carpeta del juego → desmarca **"Use EasyAntiCheat (EAC)"** → pulsa **"Run & Save as default"** *(o crea un acceso directo a `7DaysToDie.exe` añadiendo el parámetro `-noeac`)*.

---

## Uso en Partida
1. En el Menú Principal haz clic en **`PANTALLA DIVIDIDA (2-4J)`** (o pulsa **`F7`** dentro de tu partida).
2. Elige idioma, modo de control (**J1 Teclado+Ratón + Mandos** o **Todos con Mando**), cantidad de jugadores (`2J`, `3J`, `4J`) y distribución de pantalla.
3. También puedes entrar jugando solo y unir compañeros en vivo pulsando **`F7` → `+ Añadir`** o **`Start + A`** en el mando.

---

## Compilar desde Código Fuente
No requiere Visual Studio completo. Con PowerShell y el compilador C# Roslyn (`csc.exe`):
```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1 -GameDir "C:\Program Files (x86)\Steam\steamapps\common\7 Days To Die"
```
El script compila `SevenDaysSplitScreen.dll`, verifica automáticamente todos los parches Harmony contra `Assembly-CSharp.dll` mediante `verify_patches.ps1` y empaqueta el ZIP limpio en `dist/`.

---

## English Quick Guide (Clean Install — No `.bat` or CMD Windows)
1. Download **`7DTD_NativeSplitScreen_v1.7.4.zip`** from [**Releases**](../../releases/latest) and extract the **`Mods`** folder into your `7 Days to Die` root directory (requires the built-in `Mods/0_TFP_Harmony` folder).
2. Disable **EasyAntiCheat (EAC)** once so `0_TFP_Harmony` loads C# mods:
   - **On Steam:** Click **Play** → select **"Show Game Launcher"** → uncheck **"Use EasyAntiCheat (EAC)"** → click **"Run & Save as default"**.
   - **Standalone / Direct folder:** Open **`7dLauncher.exe`**, uncheck **"Use EasyAntiCheat (EAC)"**, and click **"Run & Save as default"** (or launch `7DaysToDie.exe -noeac`).
3. Click **`SPLIT-SCREEN (2-4P)`** on the Main Menu or press **`F7`** in-game (or hold **`Select/View + Start`** on a gamepad) to configure 2–4 players, control mode, layout, FOV, and performance options.
4. **Active Development:** Found a bug or controller issue? Please open a report in the [**Issues**](../../issues) tab!
