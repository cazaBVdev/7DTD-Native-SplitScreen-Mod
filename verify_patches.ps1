param(
    [string]$GameDir = "d:\7 Days to Die",
    [string]$ModDll = "d:\7 Days to Die\Mods\7DTD_NativeSplitScreen\SevenDaysSplitScreen.dll"
)

$ErrorActionPreference = "Stop"

$CecilPath = Join-Path $GameDir "Mods\0_TFP_Harmony\Mono.Cecil.dll"
$GameAsmPath = Join-Path $GameDir "7DaysToDie_Data\Managed\Assembly-CSharp.dll"
$NguiAsmPath = Join-Path $GameDir "7DaysToDie_Data\Managed\NGUI.dll"
$PpAsmPath = Join-Path $GameDir "7DaysToDie_Data\Managed\Unity.Postprocessing.Runtime.dll"

Add-Type -Path $CecilPath

$gameAsm = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($GameAsmPath)
$nguiAsm = if (Test-Path $NguiAsmPath) { [Mono.Cecil.AssemblyDefinition]::ReadAssembly($NguiAsmPath) } else { $null }
$ppAsm = if (Test-Path $PpAsmPath) { [Mono.Cecil.AssemblyDefinition]::ReadAssembly($PpAsmPath) } else { $null }
$modAsm = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($ModDll)

$errors = New-Object System.Collections.Generic.List[string]
$foundModApi = $false
$patchCount = 0

foreach ($t in $modAsm.MainModule.Types) {
    # 1. Verify IModApi entry point
    foreach ($iface in $t.Interfaces) {
        if ($iface.InterfaceType.FullName -eq "IModApi") {
            if (-not $t.IsPublic -or $t.IsAbstract) {
                $errors.Add("IModApi class '$($t.FullName)' must be public and non-abstract.")
            }
            $hasDefaultCtor = $t.Methods | Where-Object { $_.IsConstructor -and -not $_.IsStatic -and $_.Parameters.Count -eq 0 -and $_.IsPublic }
            if (-not $hasDefaultCtor) {
                $errors.Add("IModApi class '$($t.FullName)' lacks a public parameterless constructor.")
            }
            $hasInitMod = $t.Methods | Where-Object { $_.Name -eq "InitMod" -and $_.Parameters.Count -eq 1 }
            if (-not $hasInitMod) {
                $errors.Add("IModApi class '$($t.FullName)' lacks InitMod(Mod).")
            }
            $foundModApi = $true
            Write-Host "[OK] IModApi entry point: $($t.FullName)" -ForegroundColor Green
        }
    }

    # 2. Verify all [HarmonyPatch] attributes resolve against Assembly-CSharp.dll
    foreach ($attr in $t.CustomAttributes) {
        if ($attr.AttributeType.FullName -ne "HarmonyLib.HarmonyPatch") { continue }
        if ($attr.ConstructorArguments.Count -lt 2) { continue }

        $targetTypeArg = $attr.ConstructorArguments[0].Value
        $methodNameArg = $attr.ConstructorArguments[1].Value

        if ($null -eq $targetTypeArg -or $null -eq $methodNameArg) { continue }
        $targetFullName = $targetTypeArg.FullName
        $methodName = $methodNameArg.ToString()

        $gameType = $gameAsm.MainModule.GetType($targetFullName)
        if ($null -eq $gameType -and $null -ne $nguiAsm) {
            $gameType = $nguiAsm.MainModule.GetType($targetFullName)
        }
        if ($null -eq $gameType -and $null -ne $ppAsm) {
            $gameType = $ppAsm.MainModule.GetType($targetFullName)
        }
        if ($null -eq $gameType) {
            # Check nested types
            foreach ($gt in $gameAsm.MainModule.Types) {
                if ($gt.FullName -eq $targetFullName) { $gameType = $gt; break }
                foreach ($nt in $gt.NestedTypes) {
                    if ($nt.FullName -eq $targetFullName) { $gameType = $nt; break }
                }
            }
        }

        if ($null -eq $gameType) {
            $errors.Add("[$($t.Name)] Target type NOT FOUND in Assembly-CSharp.dll: $targetFullName")
            continue
        }

        $candidates = @($gameType.Methods | Where-Object { $_.Name -eq $methodName })
        $targetMethod = $null
        if ($attr.ConstructorArguments.Count -ge 3 -and $null -ne $attr.ConstructorArguments[2].Value) {
            $argArr = @($attr.ConstructorArguments[2].Value)
            $targetMethod = $candidates | Where-Object { $_.Parameters.Count -eq $argArr.Count } | Select-Object -First 1
        } else {
            $targetMethod = $candidates | Select-Object -First 1
        }
        if ($null -eq $targetMethod) {
            $errors.Add("[$($t.Name)] Target method NOT FOUND: $targetFullName.$methodName")
            continue
        }

        # Check Prefix / Postfix / Finalizer parameter compatibility (__instance, __result, and exact parameter names!)
        foreach ($pm in $t.Methods) {
            if ($pm.Name -ne "Prefix" -and $pm.Name -ne "Postfix" -and $pm.Name -ne "Finalizer") { continue }
            foreach ($p in $pm.Parameters) {
                if ($p.Name -eq "__instance") {
                    if ($targetMethod.IsStatic) {
                        $errors.Add("[$($t.Name).$($pm.Name)] Declares __instance on static method $targetFullName.$methodName")
                    }
                    continue
                }
                if ($p.Name -eq "__result") {
                    if ($targetMethod.ReturnType.FullName -eq "System.Void") {
                        $errors.Add("[$($t.Name).$($pm.Name)] Declares __result on void method $targetFullName.$methodName")
                    }
                    continue
                }
                if ($p.Name -match "^(__state|__exception|__originalMethod|__args|__runOriginal|___)") {
                    continue
                }
                $harmArg = $p.CustomAttributes | Where-Object { $_.AttributeType.FullName -eq "HarmonyLib.HarmonyArgument" } | Select-Object -First 1
                if ($null -ne $harmArg -and $harmArg.ConstructorArguments.Count -ge 1) {
                    $argVal = $harmArg.ConstructorArguments[0].Value
                    if ($argVal -is [int]) {
                        if ($argVal -lt 0 -or $argVal -ge $targetMethod.Parameters.Count) {
                            $errors.Add("[$($t.Name).$($pm.Name)] [HarmonyArgument($argVal)] out of range for $targetFullName.$methodName ($($targetMethod.Parameters.Count) params)")
                        }
                    } else {
                        $matched = $targetMethod.Parameters | Where-Object { $_.Name -eq $argVal.ToString() }
                        if (-not $matched) {
                            $errors.Add("[$($t.Name).$($pm.Name)] [HarmonyArgument('$argVal')] not found in $targetFullName.$methodName")
                        }
                    }
                    continue
                }
                $matchedByName = $targetMethod.Parameters | Where-Object { $_.Name -eq $p.Name }
                if (-not $matchedByName) {
                    $validNames = ($targetMethod.Parameters | ForEach-Object { $_.Name }) -join ", "
                    $errors.Add("[$($t.Name).$($pm.Name)] Parameter '$($p.Name)' NOT FOUND in $targetFullName.$methodName (valid: [$validNames])")
                }
            }
        }

        $patchCount++
        Write-Host "[OK] Patch [$($t.Name)] -> $targetFullName.$methodName ($($targetMethod.ReturnType.Name))" -ForegroundColor Green
    }
}

if (-not $foundModApi) {
    $errors.Add("No class implementing IModApi found in $ModDll")
}

$gameAsm.Dispose()
$modAsm.Dispose()

if ($errors.Count -gt 0) {
    Write-Host "`nVERIFICATION FAILED ($($errors.Count) errors):" -ForegroundColor Red
    foreach ($e in $errors) { Write-Host "  - $e" -ForegroundColor Red }
    exit 1
}

Write-Host "`n[PASS] Verified IModApi + $patchCount Harmony patches against Assembly-CSharp.dll with 0 errors." -ForegroundColor Green
