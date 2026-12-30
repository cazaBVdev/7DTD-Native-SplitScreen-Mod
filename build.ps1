param(
    [string]$GameDir = "d:\7 Days to Die",
    [string]$CscPath = "d:\REPO\RepoSplitScreenMod\libs\roslyn\tasks\net472\csc.exe"
)

$ErrorActionPreference = "Stop"

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$SrcDir = Join-Path $ScriptDir "src"
$OutModDir = Join-Path $GameDir "Mods\7DTD_NativeSplitScreen"
$ManagedDir = Join-Path $GameDir "7DaysToDie_Data\Managed"
$HarmonyDir = Join-Path $GameDir "Mods\0_TFP_Harmony"
$DistDir = Join-Path $ScriptDir "dist"
$BuiltDll = Join-Path $DistDir "SevenDaysSplitScreen.dll"
$OutDll = Join-Path $OutModDir "SevenDaysSplitScreen.dll"

if (-not (Test-Path $CscPath)) {
    throw "Roslyn compiler not found at: $CscPath"
}
if (-not (Test-Path $OutModDir)) {
    New-Item -ItemType Directory -Path $OutModDir -Force | Out-Null
}
if (-not (Test-Path $DistDir)) {
    New-Item -ItemType Directory -Path $DistDir -Force | Out-Null
}

# Collect all .cs sources
$Sources = Get-ChildItem -Path $SrcDir -Filter "*.cs" | Sort-Object Name | ForEach-Object { $_.FullName }
if ($Sources.Count -eq 0) {
    throw "No .cs files found in $SrcDir"
}

# Collect references from Managed + 0_TFP_Harmony
$RefNames = @(
    "Assembly-CSharp.dll",
    "Assembly-CSharp-firstpass.dll",
    "InControl.dll",
    "NGUI.dll",
    "LogLibrary.dll",
    "netstandard.dll",
    "mscorlib.dll",
    "System.dll",
    "System.Core.dll",
    "System.Xml.dll",
    "UnityEngine.dll",
    "UnityEngine.CoreModule.dll",
    "UnityEngine.IMGUIModule.dll",
    "UnityEngine.TextRenderingModule.dll",
    "UnityEngine.InputLegacyModule.dll",
    "UnityEngine.AudioModule.dll",
    "UnityEngine.AnimationModule.dll",
    "UnityEngine.PhysicsModule.dll",
    "UnityEngine.UI.dll",
    "UnityEngine.ImageConversionModule.dll",
    "Unity.Postprocessing.Runtime.dll"
)

$Refs = New-Object System.Collections.Generic.List[string]
foreach ($r in $RefNames) {
    $p = Join-Path $ManagedDir $r
    if (Test-Path $p) {
        $Refs.Add($p)
    }
}
$HarmonyDll = Join-Path $HarmonyDir "0Harmony.dll"
if (-not (Test-Path $HarmonyDll)) {
    throw "0Harmony.dll not found at: $HarmonyDll"
}
$Refs.Add($HarmonyDll)

# Build Roslyn response file for clean command line
$RspPath = Join-Path $ScriptDir "build.rsp"
$RspLines = New-Object System.Collections.Generic.List[string]
$RspLines.Add("/target:library")
$RspLines.Add("/optimize+")
$RspLines.Add("/deterministic+")
$RspLines.Add("/nostdlib+")
$RspLines.Add("/langversion:latest")
$RspLines.Add("/warn:4")
$RspLines.Add("/out:`"$BuiltDll`"")
foreach ($ref in $Refs) {
    $RspLines.Add("/reference:`"$ref`"")
}
foreach ($src in $Sources) {
    $RspLines.Add("`"$src`"")
}
Set-Content -Path $RspPath -Value $RspLines -Encoding UTF8

Write-Host "Compiling SevenDaysSplitScreen.dll ($($Sources.Count) files, $($Refs.Count) refs)..." -ForegroundColor Cyan
& $CscPath /noconfig "@$RspPath"
$ExitCode = $LASTEXITCODE
if (Test-Path $RspPath) { Remove-Item $RspPath -Force }

if ($ExitCode -ne 0) {
    throw "Compilation failed with exit code $ExitCode"
}

Write-Host "Compiled successfully -> $BuiltDll" -ForegroundColor Green

# Run Harmony patch target verification
$Verifier = Join-Path $ScriptDir "verify_patches.ps1"
if (Test-Path $Verifier) {
    Write-Host "Running automated Harmony patch & IModApi verification..." -ForegroundColor Cyan
    & $Verifier -GameDir $GameDir -ModDll $BuiltDll
    if ($LASTEXITCODE -ne 0) {
        throw "Harmony patch verification failed with exit code $LASTEXITCODE"
    }
}

# Deploy to Mods folder (or stage .pending if 7DaysToDie.exe is currently running)
try {
    Copy-Item $BuiltDll -Destination $OutDll -Force
    $PendingDll = "$OutDll.pending"
    if (Test-Path $PendingDll) { Remove-Item $PendingDll -Force }
    Write-Host "Deployed directly -> $OutDll" -ForegroundColor Green
} catch {
    $PendingDll = "$OutDll.pending"
    Copy-Item $BuiltDll -Destination $PendingDll -Force
    Write-Host "Game is currently open; staged update -> $PendingDll (PlaySplitScreen_NoEAC.bat will apply on next launch)" -ForegroundColor Yellow
}

# Package clean shareable ZIP
$StageDir = Join-Path $DistDir "stage"
if (Test-Path $StageDir) { Remove-Item $StageDir -Recurse -Force }
$StageModDir = Join-Path $StageDir "Mods\7DTD_NativeSplitScreen"
New-Item -ItemType Directory -Path $StageModDir -Force | Out-Null

Copy-Item (Join-Path $OutModDir "ModInfo.xml") -Destination $StageModDir -Force
Copy-Item $BuiltDll -Destination $StageModDir -Force
$ConfigDir = Join-Path $OutModDir "Config"
if (Test-Path $ConfigDir) {
    Copy-Item $ConfigDir -Destination $StageModDir -Recurse -Force
}
if (Test-Path (Join-Path $ScriptDir "README.md")) {
    Copy-Item (Join-Path $ScriptDir "README.md") -Destination $StageDir -Force
}

$ZipPath = Join-Path $DistDir "7DTD_NativeSplitScreen_v1.7.4.zip"
if (Test-Path $ZipPath) { Remove-Item $ZipPath -Force }
Compress-Archive -Path (Join-Path $StageDir "*") -DestinationPath $ZipPath -Force
Remove-Item $StageDir -Recurse -Force

Write-Host "Packaged shareable release -> $ZipPath" -ForegroundColor Green
