<#
  模板占位符体检脚本：nc_biz_templates 文件占位符 vs config_json 字段映射

  解决缺口：模板文件（xlsx/docx）里写了 {xxx}，但 config_json 没有对应映射 → 打印时原样残留；
  反之配置里有、文件里已删的键 → 陈旧映射（无害但易误导）。

  判定口径：
    Unmapped  文件有、配置无（且不属于复合占位符）→ 会原样打印，发版前应为 0
    Stale     配置有、文件无（复合占位符除外）        → 陈旧映射，仅提示
  跳过：
    - 无 config_json 的模板（按无配置构建）
    - config 的 fields/compositeFields 均为空（证明类按占位符直传，如 223 低收入证明）
    - 复合占位符（如 {发放时间}{发放单位}{发放分类}新增人员明细表）与其内部子占位符

  用法：
    $env:NEWCOSMOS_DB_PASSWORD='***'
    .\Scripts\check_template_placeholders.ps1
    .\Scripts\check_template_placeholders.ps1 -FailOn Unmapped
    .\Scripts\check_template_placeholders.ps1 -ReportPath .\docs\模板占位符体检.md

  依赖：本机 psql（默认 C:\pgsql\bin\psql.exe）；密码只读环境变量 NEWCOSMOS_DB_PASSWORD。
#>
[CmdletBinding()]
param(
    [string]$DbHost = "",
    [int]$DbPort = 0,
    [string]$DbName = "",
    [string]$DbUser = "",
    [string]$PsqlPath = "",
    [string]$RepoRoot = "",
    [ValidateSet("Unmapped", "Stale")]
    [string[]]$FailOn = @(),
    [string]$ReportPath = ""
)

$ErrorActionPreference = "Stop"
$OutputEncoding = [System.Text.Encoding]::UTF8

$ScriptsDir = $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($RepoRoot)) { $RepoRoot = Split-Path -Parent $ScriptsDir }
$RepoRoot = (Resolve-Path -LiteralPath $RepoRoot).Path

# ── 本地部署配置（gitignored） ──
foreach ($p in @((Join-Path $ScriptsDir 'deploy.local.ps1'), (Join-Path $RepoRoot 'deploy\deploy.local.ps1'))) {
    if (Test-Path -LiteralPath $p) { . $p; break }
}

# ── config\database.ini ──
$ini = @{}
$iniPath = Join-Path $RepoRoot 'config\database.ini'
if (Test-Path -LiteralPath $iniPath) {
    foreach ($line in Get-Content -LiteralPath $iniPath -Encoding UTF8) {
        if ($line -match '^\s*([^#;=\s][^=]*)=(.*)$') { $ini[$Matches[1].Trim()] = $Matches[2].Trim() }
    }
}
if ([string]::IsNullOrWhiteSpace($DbHost)) {
    $local_ = Get-Variable -Name LocalDbHost -ValueOnly -ErrorAction SilentlyContinue
    if (-not [string]::IsNullOrWhiteSpace([string]$local_)) { $DbHost = [string]$local_ }
}
if ([string]::IsNullOrWhiteSpace($DbHost)) { $DbHost = [string]$ini['Host'] }
if ([string]::IsNullOrWhiteSpace($DbName)) {
    $local_ = Get-Variable -Name LocalDbName -ValueOnly -ErrorAction SilentlyContinue
    if (-not [string]::IsNullOrWhiteSpace([string]$local_)) { $DbName = [string]$local_ }
}
if ([string]::IsNullOrWhiteSpace($DbName)) { $DbName = [string]$ini['DatabaseName'] }
if ([string]::IsNullOrWhiteSpace($DbUser)) {
    $local_ = Get-Variable -Name LocalDbUser -ValueOnly -ErrorAction SilentlyContinue
    if (-not [string]::IsNullOrWhiteSpace([string]$local_)) { $DbUser = [string]$local_ }
}
if ([string]::IsNullOrWhiteSpace($DbUser)) { $DbUser = [string]$ini['Username'] }
if ($DbPort -le 0) {
    if (-not [string]::IsNullOrWhiteSpace([string]$ini['Port'])) { $DbPort = [int]$ini['Port'] } else { $DbPort = 5432 }
}
if ([string]::IsNullOrWhiteSpace($DbHost)) { throw "未配置数据库地址：请用 -DbHost 传入，或设置 Scripts\deploy.local.ps1 / config\database.ini" }
if ([string]::IsNullOrWhiteSpace($DbName)) { $DbName = 'new_cosmos' }
if ([string]::IsNullOrWhiteSpace($DbUser)) { $DbUser = 'new_cosmos' }

if ([string]::IsNullOrWhiteSpace($PsqlPath)) {
    $local_ = Get-Variable -Name LocalPsqlPath -ValueOnly -ErrorAction SilentlyContinue
    if (-not [string]::IsNullOrWhiteSpace([string]$local_)) { $PsqlPath = [string]$local_ }
    elseif (Test-Path -LiteralPath 'C:\pgsql\bin\psql.exe') { $PsqlPath = 'C:\pgsql\bin\psql.exe' }
    else { $PsqlPath = 'psql' }
}

$password = $env:NEWCOSMOS_DB_PASSWORD
if ([string]::IsNullOrEmpty($password)) {
    $secure = Read-Host "请输入数据库密码（NEWCOSMOS_DB_PASSWORD 未设置）" -AsSecureString
    $password = (New-Object System.Net.NetworkCredential('', $secure)).Password
}
if ([string]::IsNullOrEmpty($password)) { throw "数据库密码为空" }

Add-Type -AssemblyName System.IO.Compression -ErrorAction SilentlyContinue
Add-Type -AssemblyName System.IO.Compression.FileSystem -ErrorAction SilentlyContinue

$tmpDir = Join-Path ([System.IO.Path]::GetTempPath()) ("nctpl_ph_" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tmpDir | Out-Null

function Write-Step([string]$t) { Write-Host ""; Write-Host ("== " + $t + " ==") -ForegroundColor Cyan }

function Get-ZipPlaceholders([byte[]]$bytes, [string]$fileType) {
    $set = New-Object 'System.Collections.Generic.HashSet[string]'
    $ms = New-Object System.IO.MemoryStream(, $bytes)
    $zip = $null
    try {
        $zip = New-Object System.IO.Compression.ZipArchive($ms, [System.IO.Compression.ZipArchiveMode]::Read)
        $sb = New-Object System.Text.StringBuilder
        foreach ($e in $zip.Entries) {
            $ok = if ($fileType -eq 'docx') { $e.FullName -match '^word/.*\.xml$' }
                  else { ($e.FullName -match '^xl/.*\.xml$') -or ($e.FullName -match '^docProps/.*\.xml$') }
            if (-not $ok) { continue }
            $sr = New-Object System.IO.StreamReader($e.Open(), [System.Text.Encoding]::UTF8)
            try { [void]$sb.Append($sr.ReadToEnd()) } finally { $sr.Close() }
        }
        $txt = $sb.ToString() -replace '</t>', '' -replace '<[^>]+>', ''
        $txt = [System.Net.WebUtility]::HtmlDecode($txt)
        foreach ($m in [regex]::Matches($txt, '\{[^{}\r\n]+\}')) { [void]$set.Add($m.Value) }
    } finally {
        if ($null -ne $zip) { $zip.Dispose() }
        $ms.Dispose()
    }
    return $set
}

$oldPwd = $env:PGPASSWORD
$oldEnc = $env:PGCLIENTENCODING
$env:PGPASSWORD = $password
$env:PGCLIENTENCODING = 'UTF8'

try {
    Write-Step ("读取模板 " + $DbHost + ":" + $DbPort + "/" + $DbName)
    $rawFile = Join-Path $tmpDir 'templates.tsv'
    # 一行一个模板：id \t name \t file_type \t base64 \t config_json::text
    $sql = "select id, name, file_type, replace(encode(file_data,'base64'), chr(10), ''), coalesce(config_json::text, '') from nc_biz_templates order by id;"
    $err = & $PsqlPath -X -w -h $DbHost -p $DbPort -U $DbUser -d $DbName -A -t -F "`t" -v ON_ERROR_STOP=1 -o $rawFile -c $sql 2>&1
    if ($LASTEXITCODE -ne 0) { throw ("psql 执行失败：" + ($err -join "`n")) }

    $rows = [System.IO.File]::ReadAllLines($rawFile, [System.Text.Encoding]::UTF8) | Where-Object { $_.Length -gt 0 }
    Write-Host ("  模板 {0} 个" -f $rows.Count)

    $unmapped = New-Object System.Collections.Generic.List[object]
    $stale = New-Object System.Collections.Generic.List[object]
    $checked = 0
    $skippedNoCfg = 0
    $skippedDirect = 0

    foreach ($row in $rows) {
        $parts = $row -split "`t", 5
        if ($parts.Count -lt 5) { continue }
        $id = [long]$parts[0]
        $name = [string]$parts[1]
        $fileType = ([string]$parts[2]).Trim().ToLowerInvariant()
        $b64 = [string]$parts[3]
        $cfgText = [string]$parts[4]

        if ([string]::IsNullOrWhiteSpace($cfgText)) { $skippedNoCfg++; continue }
        $cfg = $cfgText | ConvertFrom-Json
        $fields = @()
        if ($null -ne $cfg.PSObject.Properties['fields'] -and $null -ne $cfg.fields) { $fields = @($cfg.fields) }
        $composites = @()
        if ($null -ne $cfg.PSObject.Properties['compositeFields'] -and $null -ne $cfg.compositeFields) { $composites = @($cfg.compositeFields) }
        if ($fields.Count -eq 0 -and $composites.Count -eq 0) { $skippedDirect++; continue }

        $cfgSet = New-Object 'System.Collections.Generic.HashSet[string]'
        $compositeSet = New-Object 'System.Collections.Generic.HashSet[string]'
        foreach ($f in $fields) {
            $ph = [string]$f.placeholder
            if ([string]::IsNullOrWhiteSpace($ph)) { continue }
            [void]$cfgSet.Add($ph)
            # fields 里也可以写复合占位符（如 {发放时间}{发放单位}{发放分类}新增人员明细表）
            if (([regex]::Matches($ph, '\{[^{}]+\}').Count) -ge 2) {
                foreach ($m in [regex]::Matches($ph, '\{[^{}]+\}')) { [void]$compositeSet.Add($m.Value) }
            }
        }
        foreach ($c in $composites) {
            $ph = [string]$c.placeholder
            if ([string]::IsNullOrWhiteSpace($ph)) { continue }
            [void]$compositeSet.Add($ph)
            foreach ($m in [regex]::Matches($ph, '\{[^{}]+\}')) { [void]$compositeSet.Add($m.Value) }
        }

        $bytes = [Convert]::FromBase64String($b64)
        $fileSet = Get-ZipPlaceholders $bytes $fileType
        $checked++

        foreach ($ph in $fileSet) {
            if ($cfgSet.Contains($ph)) { continue }
            if ($compositeSet.Contains($ph)) { continue }
            $unmapped.Add([pscustomobject]@{ Id = $id; Name = $name; Placeholder = $ph })
        }
        foreach ($ph in $cfgSet) {
            if ($fileSet.Contains($ph)) { continue }
            if (([regex]::Matches($ph, '\{[^{}]+\}').Count) -ge 2) { continue }  # 复合占位符本身不在文件里
            $stale.Add([pscustomobject]@{ Id = $id; Name = $name; Placeholder = $ph })
        }
    }

    Write-Step "体检摘要"
    Write-Host ("  参与检查（有配置且非直传）: {0}" -f $checked)
    Write-Host ("  跳过（无 config）          : {0}" -f $skippedNoCfg)
    Write-Host ("  跳过（配置为空/直传）      : {0}" -f $skippedDirect)
    Write-Host ("  Unmapped（会原样打印）     : {0}" -f $unmapped.Count) -ForegroundColor $(if ($unmapped.Count -gt 0) { 'Red' } else { 'Green' })
    Write-Host ("  Stale（陈旧映射）          : {0}" -f $stale.Count) -ForegroundColor Yellow

    if ($unmapped.Count -gt 0) {
        Write-Step "Unmapped 明细"
        foreach ($g in ($unmapped | Group-Object Id, Name)) {
            $first = $g.Group[0]
            Write-Host ("  {0} {1}: {2}" -f $first.Id, $first.Name, (($g.Group | ForEach-Object { $_.Placeholder }) -join '  '))
        }
    }
    if ($stale.Count -gt 0) {
        Write-Step "Stale 明细"
        foreach ($g in ($stale | Group-Object Id, Name)) {
            $first = $g.Group[0]
            Write-Host ("  {0} {1}: {2}" -f $first.Id, $first.Name, (($g.Group | ForEach-Object { $_.Placeholder }) -join '  '))
        }
    }

    if (-not [string]::IsNullOrWhiteSpace($ReportPath)) {
        $L = New-Object System.Collections.Generic.List[string]
        $L.Add('# 模板占位符体检报告')
        $L.Add('')
        $L.Add(('> 生成时间：{0}　生成脚本：`Scripts\check_template_placeholders.ps1`' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss')))
        $L.Add('')
        $L.Add('## 摘要')
        $L.Add('')
        $L.Add('| 指标 | 数值 |')
        $L.Add('|---|---|')
        $L.Add(('| 参与检查 | {0} |' -f $checked))
        $L.Add(('| Unmapped（会原样打印） | {0} |' -f $unmapped.Count))
        $L.Add(('| Stale（陈旧映射） | {0} |' -f $stale.Count))
        $L.Add('')
        $L.Add('## Unmapped')
        $L.Add('')
        if ($unmapped.Count -eq 0) { $L.Add('_无_') }
        else {
            $L.Add('| 模板ID | 模板名 | 占位符 |')
            $L.Add('|---|---|---|')
            foreach ($x in $unmapped) { $L.Add(('| {0} | {1} | `{2}` |' -f $x.Id, $x.Name, $x.Placeholder)) }
        }
        $L.Add('')
        $L.Add('## Stale')
        $L.Add('')
        if ($stale.Count -eq 0) { $L.Add('_无_') }
        else {
            $L.Add('| 模板ID | 模板名 | 占位符 |')
            $L.Add('|---|---|---|')
            foreach ($x in $stale) { $L.Add(('| {0} | {1} | `{2}` |' -f $x.Id, $x.Name, $x.Placeholder)) }
        }
        $dir = Split-Path -Parent $ReportPath
        if ($dir -and -not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir | Out-Null }
        [System.IO.File]::WriteAllText($ReportPath, (($L -join "`r`n") + "`r`n"), (New-Object System.Text.UTF8Encoding($false)))
        Write-Host ("  报告已生成: {0}" -f $ReportPath) -ForegroundColor Green
    }

    $hit = @()
    if ($FailOn -contains 'Unmapped' -and $unmapped.Count -gt 0) { $hit += ("Unmapped={0}" -f $unmapped.Count) }
    if ($FailOn -contains 'Stale' -and $stale.Count -gt 0) { $hit += ("Stale={0}" -f $stale.Count) }
    if ($hit.Count -gt 0) {
        Write-Host ""
        Write-Host ("体检未通过（-FailOn 命中）: " + ($hit -join ", ")) -ForegroundColor Red
        exit 1
    }
    Write-Host ""
    Write-Host "体检通过" -ForegroundColor Green
    exit 0
}
finally {
    if ($null -eq $oldPwd) { Remove-Item Env:\PGPASSWORD -ErrorAction SilentlyContinue } else { $env:PGPASSWORD = $oldPwd }
    if ($null -eq $oldEnc) { Remove-Item Env:\PGCLIENTENCODING -ErrorAction SilentlyContinue } else { $env:PGCLIENTENCODING = $oldEnc }
    Remove-Item -LiteralPath $tmpDir -Recurse -Force -ErrorAction SilentlyContinue
}
