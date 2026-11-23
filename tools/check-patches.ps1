# 检查 mod 里所有 Harmony 补丁：目标方法是否存在且唯一、注入的参数名/字段名是否对得上。
# 游戏加载 mod 时只要有一个补丁写错，整个 mod 都会加载失败，所以每次编译后跑一遍。
# 用法（在仓库根目录）：powershell -ExecutionPolicy Bypass -File tools\check-patches.ps1 [-Config Debug]
param([string]$Config = "Debug")
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

# 从 Directory.Build.props.user 读游戏目录
[xml]$props = Get-Content (Join-Path $root 'Directory.Build.props.user')
$gameDir = $props.Project.PropertyGroup.GameDir
$managed = Join-Path $gameDir 'Probably Stolen_Data\Managed'
$modDll = Join-Path $root "src\ProbablyStolenTogether\bin\$Config\netstandard2.1\ProbablyStolenTogether.dll"

# 用游戏自带的 Cecil（复制到临时目录再加载，避免占用游戏文件）
$tmp = Join-Path ([IO.Path]::GetTempPath()) 'pst-check-patches'
New-Item -ItemType Directory -Force $tmp | Out-Null
$cecil = Join-Path $tmp 'Unity.Burst.Cecil.dll'
Copy-Item (Join-Path $managed 'Unity.Burst.Cecil.dll') $cecil -Force
[void][Reflection.Assembly]::LoadFrom($cecil)

$resolver = New-Object Mono.Cecil.DefaultAssemblyResolver
$resolver.AddSearchDirectory($managed)
$rp = New-Object Mono.Cecil.ReaderParameters
$rp.AssemblyResolver = $resolver
$rp.InMemory = $true
$mod = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($modDll, $rp).MainModule

$problems = 0
$checked = 0

function Get-AllFields($typeDef) {
    $names = @()
    $t = $typeDef
    while ($t -ne $null) {
        $names += $t.Fields | ForEach-Object { $_.Name }
        if ($t.BaseType -eq $null) { break }
        try { $t = $t.BaseType.Resolve() } catch { break }
    }
    return $names
}

foreach ($pt in $mod.GetTypes()) {
    $attr = $pt.CustomAttributes | Where-Object { $_.AttributeType.FullName -eq 'HarmonyLib.HarmonyPatch' } | Select-Object -First 1
    if ($attr -eq $null) { continue }
    $args = $attr.ConstructorArguments
    $targetRef = $args[0].Value
    $methodName = if ($args.Count -gt 1) { [string]$args[1].Value } else { $null }
    $hasArgTypes = $args.Count -gt 2
    $argTypes = @()
    if ($hasArgTypes) { $argTypes = @($args[2].Value | ForEach-Object { $_.Value.FullName }) }

    $label = "$($pt.Name) → $($targetRef.FullName).$methodName"
    try { $targetType = $targetRef.Resolve() } catch { $targetType = $null }
    if ($targetType -eq $null) { Write-Host "  [错] $label：找不到目标类型" -ForegroundColor Red; $problems++; continue }

    $candidates = @($targetType.Methods | Where-Object { $_.Name -eq $methodName })
    if ($hasArgTypes) {
        $candidates = @($candidates | Where-Object {
            $ps = @($_.Parameters | ForEach-Object { $_.ParameterType.FullName })
            ($ps.Count -eq $argTypes.Count) -and ($ps.Count -eq 0 -or -not (Compare-Object $ps $argTypes -SyncWindow 0))
        })
    }
    if ($candidates.Count -eq 0) { Write-Host "  [错] $label：目标方法不存在" -ForegroundColor Red; $problems++; continue }
    if ($candidates.Count -gt 1) { Write-Host "  [错] $label：有 $($candidates.Count) 个同名重载，需要在 HarmonyPatch 里写参数类型" -ForegroundColor Red; $problems++; continue }
    $target = $candidates[0]
    $paramNames = @($target.Parameters | ForEach-Object { $_.Name })
    $fieldNames = Get-AllFields $targetType
    $isVoid = $target.ReturnType.FullName -eq 'System.Void'

    foreach ($pm in $pt.Methods | Where-Object { $_.Name -in 'Prefix', 'Postfix', 'Finalizer' }) {
        $checked++
        foreach ($p in $pm.Parameters) {
            $n = $p.Name
            if ($n -eq '__instance') { if ($target.IsStatic) { Write-Host "  [错] $label.$($pm.Name)：静态方法没有 __instance" -ForegroundColor Red; $problems++ }; continue }
            if ($n -eq '__result') { if ($isVoid) { Write-Host "  [错] $label.$($pm.Name)：void 方法没有 __result" -ForegroundColor Red; $problems++ }; continue }
            if ($n -eq '__state' -or $n -eq '__originalMethod' -or $n -eq '__args' -or $n -eq '__exception' -or $n -eq '__runOriginal') { continue }
            if ($n.StartsWith('___')) {
                $f = $n.Substring(3)
                if ($fieldNames -notcontains $f) { Write-Host "  [错] $label.$($pm.Name)：$($targetType.Name) 没有字段 $f" -ForegroundColor Red; $problems++ }
                continue
            }
            if ($paramNames -notcontains $n) { Write-Host "  [错] $label.$($pm.Name)：原方法没有参数 '$n'（原方法参数：$($paramNames -join ', ')）" -ForegroundColor Red; $problems++ }
        }
        if ($pm.Name -eq 'Prefix' -and $pm.ReturnType.FullName -notin 'System.Void', 'System.Boolean') { Write-Host "  [错] $label.Prefix 的返回值只能是 void 或 bool" -ForegroundColor Red; $problems++ }
    }
}

Write-Host "检查了 $checked 个补丁方法"
if ($problems -eq 0) { Write-Host "补丁检查通过" -ForegroundColor Green; exit 0 } else { Write-Host "$problems 处问题" -ForegroundColor Red; exit 1 }
