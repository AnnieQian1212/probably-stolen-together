# 检查界面文字：代码里用到的每个键，在 zh.csv 和 en.csv 里是否都有；有没有多余或重复的键；占位符数量是否一致。
# 用法（在仓库根目录）：powershell -ExecutionPolicy Bypass -File tools\check-localization.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$src = Join-Path $root 'src\ProbablyStolenTogether'
$locDir = Join-Path $src 'Localization'

$files = Get-ChildItem $src -Recurse -Filter *.cs | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' }
$used = $files | ForEach-Object { [regex]::Matches((Get-Content $_.FullName -Raw -Encoding UTF8), 'L\.T\("([^"]+)"') | ForEach-Object { $_.Groups[1].Value } } | Sort-Object -Unique
$inline = $files | Select-String -Pattern 'L\.T\(\$?"[^a-z_]'

function Read-Csv([string]$path) {
    $map = [ordered]@{}
    $dups = @()
    foreach ($line in Get-Content $path -Encoding UTF8) {
        if ([string]::IsNullOrWhiteSpace($line) -or $line.TrimStart().StartsWith('#')) { continue }
        $i = $line.IndexOf(',')
        if ($i -lt 0) { Write-Host "  [警告] 没有逗号的行被忽略: $line" -ForegroundColor Yellow; continue }
        $k = $line.Substring(0, $i).Trim()
        if ($map.Contains($k)) { $dups += $k }
        $map[$k] = $line.Substring($i + 1).Trim()
    }
    return @{ Map = $map; Dups = $dups }
}

function Placeholders([string]$s) { ([regex]::Matches($s, '\{(\d+)\}') | ForEach-Object { [int]$_.Groups[1].Value } | Sort-Object -Unique) -join ',' }

$ok = $true
Write-Host "代码里用到的键: $($used.Count)"
if ($inline) { $ok = $false; Write-Host "代码里还有写死的文字:" -ForegroundColor Red; $inline | ForEach-Object { "  $($_.Filename):$($_.LineNumber)" } }

$tables = @{}
foreach ($lang in 'zh', 'en') {
    $t = Read-Csv (Join-Path $locDir "$lang.csv")
    $tables[$lang] = $t.Map
    $keys = @($t.Map.Keys)
    $missing = $used | Where-Object { $keys -notcontains $_ }
    $unused = $keys | Where-Object { $used -notcontains $_ }
    Write-Host "[$lang] 条目 $($keys.Count)"
    if ($missing) { $ok = $false; Write-Host "  缺少: $($missing -join ', ')" -ForegroundColor Red }
    if ($unused) { Write-Host "  多余（代码里没用到）: $($unused -join ', ')" -ForegroundColor Yellow }
    if ($t.Dups) { $ok = $false; Write-Host "  重复: $($t.Dups -join ', ')" -ForegroundColor Red }
}

foreach ($k in $tables['en'].Keys) {
    if (-not $tables['zh'].Contains($k)) { continue }
    $a = Placeholders $tables['zh'][$k]; $b = Placeholders $tables['en'][$k]
    if ($a -ne $b) { $ok = $false; Write-Host "  占位符不一致: $k  中文 {$a}  英文 {$b}" -ForegroundColor Red }
}

if ($ok) { Write-Host "检查通过" -ForegroundColor Green; exit 0 } else { Write-Host "有问题，见上面" -ForegroundColor Red; exit 1 }
