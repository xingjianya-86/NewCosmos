<#
  模板回灌脚本：把 export_templates.ps1 导出的目录按 **id 更新** 回 nc_biz_templates。

  为什么不用 import_templates.ps1：
    那个脚本按 name 先 DELETE 后 INSERT，id 会变；nc_biz_print_records（1000+ 条）、
    nc_biz_archive_files 等历史记录的 template_id 会挂空。本脚本只 UPDATE，id / created_at 不变。

  行为：
    - 读取导出目录的 manifest.json；按 SHA256 判断哪些模板文件/配置真的改过，未改的跳过。
    - 默认只写 file_data / file_type / file_hash / config_json；不碰 categories/doc_type/sort_order。
      （需要改分类/文档类型/排序时加 -SyncMeta，以 manifest.json 里的值为准）
    - 导出后若库中记录又被改过（updated_at 变化），默认中止；确认覆盖加 -Force。
    - 执行前建全列快照表 backup_<时间戳>_templates_apply；整批单事务，失败自动回滚。
    - 成功后回写 manifest.json 的 SHA256/updatedAt 基线（旧文件留 .bak_<时间戳>），便于重复执行。

  用法：
    $env:NEWCOSMOS_DB_PASSWORD='***'
    .\Scripts\apply_templates_by_id.ps1 -SourceDir .\backup\20261210_120000_templates_export -DryRun
    .\Scripts\apply_templates_by_id.ps1 -SourceDir .\backup\20261210_120000_templates_export
    .\Scripts\apply_templates_by_id.ps1 -SourceDir ... -SyncMeta      # 同时同步分类/文档类型/排序
    .\Scripts\apply_templates_by_id.ps1 -SourceDir ... -Force         # 忽略导出后库中被改过的漂移

  依赖：psql（默认 C:\pgsql\bin）。密码只读环境变量 NEWCOSMOS_DB_PASSWORD。
  ⚠ 回灌后请重启应用（模板有进程内缓存）。
#>
[CmdletBinding()]
param(
    [string]$SourceDir = "",
    [string]$DbHost = "",
    [int]$DbPort = 0,
    [string]$DbName = "",
    [string]$DbUser = "",
    [string]$PsqlPath = "",
    [string]$RepoRoot = "",
    [switch]$DryRun,
    [switch]$SyncMeta,
    [switch]$Force,
    [switch]$SkipBackup,
    [switch]$SkipMissing
)

$ErrorActionPreference = 'Stop'
$OutputEncoding = [System.Text.Encoding]::UTF8

$ScriptsDir = $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($RepoRoot)) { $RepoRoot = Split-Path -Parent $ScriptsDir }
$RepoRoot = (Resolve-Path -LiteralPath $RepoRoot).Path

# ── 本地部署配置（gitignored） ──
foreach ($p in @((Join-Path $ScriptsDir 'deploy.local.ps1'), (Join-Path $RepoRoot 'deploy\deploy.local.ps1'))) {
    if (Test-Path -LiteralPath $p) { . $p; break }
}

# ── config\database.ini：只取 Host/Port/DatabaseName/Username ──
$ini = @{}
$iniPath = Join-Path $RepoRoot 'config\database.ini'
if (Test-Path -LiteralPath $iniPath) {
    foreach ($line in Get-Content -LiteralPath $iniPath -Encoding UTF8) {
        if ($line -match '^\s*([^#;=\s][^=]*)=(.*)$') { $ini[$Matches[1].Trim()] = $Matches[2].Trim() }
    }
}

if ([string]::IsNullOrWhiteSpace($DbHost)) {
    $localHost_ = Get-Variable -Name LocalDbHost -ValueOnly -ErrorAction SilentlyContinue
    if (-not [string]::IsNullOrWhiteSpace([string]$localHost_)) { $DbHost = [string]$localHost_ }
}
if ([string]::IsNullOrWhiteSpace($DbHost)) { $DbHost = [string]$ini['Host'] }
if ([string]::IsNullOrWhiteSpace($DbName)) {
    $localName_ = Get-Variable -Name LocalDbName -ValueOnly -ErrorAction SilentlyContinue
    if (-not [string]::IsNullOrWhiteSpace([string]$localName_)) { $DbName = [string]$localName_ }
}
if ([string]::IsNullOrWhiteSpace($DbName)) { $DbName = [string]$ini['DatabaseName'] }
if ([string]::IsNullOrWhiteSpace($DbUser)) {
    $localUser_ = Get-Variable -Name LocalDbUser -ValueOnly -ErrorAction SilentlyContinue
    if (-not [string]::IsNullOrWhiteSpace([string]$localUser_)) { $DbUser = [string]$localUser_ }
}
if ([string]::IsNullOrWhiteSpace($DbUser)) { $DbUser = [string]$ini['Username'] }
if ($DbPort -le 0) {
    if (-not [string]::IsNullOrWhiteSpace([string]$ini['Port'])) { $DbPort = [int]$ini['Port'] } else { $DbPort = 5432 }
}
if ([string]::IsNullOrWhiteSpace($DbHost)) { throw "未配置数据库地址：请用 -DbHost 传入，或设置 Scripts\deploy.local.ps1 / config\database.ini" }
if ([string]::IsNullOrWhiteSpace($DbName)) { $DbName = 'new_cosmos' }
if ([string]::IsNullOrWhiteSpace($DbUser)) { $DbUser = 'new_cosmos' }

if ([string]::IsNullOrWhiteSpace($PsqlPath)) {
    $localPsql_ = Get-Variable -Name LocalPsqlPath -ValueOnly -ErrorAction SilentlyContinue
    if (-not [string]::IsNullOrWhiteSpace([string]$localPsql_)) { $PsqlPath = [string]$localPsql_ }
    elseif (Test-Path -LiteralPath 'C:\pgsql\bin\psql.exe') { $PsqlPath = 'C:\pgsql\bin\psql.exe' }
    else { $PsqlPath = 'psql' }
}

# ── 定位导出目录 ──
if ([string]::IsNullOrWhiteSpace($SourceDir)) {
    $backupRoot = Join-Path $RepoRoot 'backup'
    $cand = @()
    if (Test-Path -LiteralPath $backupRoot) {
        $cand = @(Get-ChildItem -LiteralPath $backupRoot -Directory -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -like '*_templates_export' -and (Test-Path -LiteralPath (Join-Path $_.FullName 'manifest.json')) } |
            Sort-Object LastWriteTime -Descending)
    }
    if ($cand.Count -eq 0) { throw "未指定 -SourceDir，且 backup\ 下找不到 *_templates_export 导出目录" }
    $SourceDir = $cand[0].FullName
    Write-Host ("未指定 -SourceDir，使用最新导出目录：{0}" -f $SourceDir) -ForegroundColor Yellow
}
$SourceDir = (Resolve-Path -LiteralPath $SourceDir).Path
$manifestPath = Join-Path $SourceDir 'manifest.json'
if (-not (Test-Path -LiteralPath $manifestPath)) { throw "找不到清单：$manifestPath" }

# ── 密码：只读环境变量（AGENTS §12） ──
$password = $env:NEWCOSMOS_DB_PASSWORD
if ([string]::IsNullOrEmpty($password)) {
    $secure = Read-Host "请输入数据库密码（NEWCOSMOS_DB_PASSWORD 未设置）" -AsSecureString
    $password = (New-Object System.Net.NetworkCredential('', $secure)).Password
}
if ([string]::IsNullOrEmpty($password)) { throw "数据库密码为空" }

$tmpDir = Join-Path ([System.IO.Path]::GetTempPath()) ("nctpl_apply_" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $tmpDir | Out-Null

function Write-Step([string]$t) { Write-Host ""; Write-Host ("== " + $t + " ==") -ForegroundColor Cyan }

function Invoke-PsqlText([string]$sql) {
    $out = Join-Path $script:tmpDir ("q_" + [guid]::NewGuid().ToString('N') + ".txt")
    $err = & $script:PsqlPath -X -w -h $script:DbHost -p $script:DbPort -U $script:DbUser -d $script:DbName `
        -A -t -v ON_ERROR_STOP=1 -o $out -c $sql 2>&1
    if ($LASTEXITCODE -ne 0) { throw ("psql 执行失败（退出码 " + $LASTEXITCODE + "）：`n" + ($err -join "`n")) }
    $text = [System.IO.File]::ReadAllText($out, [System.Text.Encoding]::UTF8)
    Remove-Item -LiteralPath $out -Force -ErrorAction SilentlyContinue
    return $text
}

function Invoke-PsqlFile([string]$path) {
    $err = & $script:PsqlPath -X -w -h $script:DbHost -p $script:DbPort -U $script:DbUser -d $script:DbName `
        -v ON_ERROR_STOP=1 -f $path 2>&1
    if ($LASTEXITCODE -ne 0) { throw ("psql 执行失败（退出码 " + $LASTEXITCODE + "）：`n" + ($err -join "`n")) }
    return ($err -join "`n")
}

function ConvertTo-SqlLiteral([string]$s) {
    if ($null -eq $s) { return "''" }
    return "'" + $s.Replace("'", "''") + "'"
}

function Get-Sha256Hex([byte[]]$b) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try { return (($sha.ComputeHash($b) | ForEach-Object { $_.ToString('x2') }) -join '') }
    finally { $sha.Dispose() }
}

function Get-Hex([byte[]]$b) {
    return ([BitConverter]::ToString($b) -replace '-', '').ToLowerInvariant()
}

$oldPwd = $env:PGPASSWORD
$oldEnc = $env:PGCLIENTENCODING
$env:PGPASSWORD = $password
$env:PGCLIENTENCODING = 'UTF8'

$stamp = Get-Date -Format 'yyyyMMdd_HHmmss'

try {
    Write-Step "读取清理清单"
    $manifestRaw = [System.IO.File]::ReadAllText($manifestPath, [System.Text.Encoding]::UTF8)
    $manifestObj = $manifestRaw | ConvertFrom-Json
    $entries = @($manifestObj)
    if ($entries.Count -eq 0) { throw "manifest.json 为空：$manifestPath" }
    Write-Host ("  导出目录：{0}" -f $SourceDir)
    Write-Host ("  清单条目：{0}" -f $entries.Count)

    # ── 扫描文件，判断实际改动 ──
    Write-Step "比对文件（SHA256）"
    $changes = New-Object System.Collections.Generic.List[object]
    foreach ($e in $entries) {
        $id = [long]$e.id
        $name = [string]$e.name
        $filePath = Join-Path $SourceDir ([string]$e.file)
        if (-not (Test-Path -LiteralPath $filePath)) {
            if ($SkipMissing) { Write-Host ("  ⚠ 缺少文件，跳过：{0}" -f $e.file) -ForegroundColor Yellow; continue }
            throw ("模板 {0}（{1}）文件不存在：{2}（确认要忽略请加 -SkipMissing）" -f $id, $name, $filePath)
        }
        $bytes = [System.IO.File]::ReadAllBytes($filePath)
        $sha = Get-Sha256Hex $bytes
        $fileChanged = ([string]$e.sha256 -ne $sha)

        $configChanged = $false
        $cfgText = ''
        $cfgBytes = $null
        $cfgSha = ''
        if (-not [string]::IsNullOrWhiteSpace([string]$e.configFile)) {
            $cfgPath = Join-Path $SourceDir ([string]$e.configFile)
            if (-not (Test-Path -LiteralPath $cfgPath)) {
                if ($SkipMissing) { Write-Host ("  ⚠ 缺少配置，跳过配置：{0}" -f $e.configFile) -ForegroundColor Yellow }
                else { throw ("模板 {0}（{1}）配置不存在：{2}" -f $id, $name, $cfgPath) }
            }
            else {
                $cfgBytes = [System.IO.File]::ReadAllBytes($cfgPath)
                $cfgSha = Get-Sha256Hex $cfgBytes
                $configChanged = ([string]$e.configSha256 -ne $cfgSha)
                $cfgText = [System.IO.File]::ReadAllText($cfgPath, [System.Text.Encoding]::UTF8)
                try { $null = $cfgText | ConvertFrom-Json }
                catch { throw ("模板 {0}（{1}）配置不是合法 JSON：{2} - {3}" -f $id, $name, $e.configFile, $_.Exception.Message) }
            }
        }

        if ($fileChanged -or $configChanged -or $SyncMeta) {
            $changes.Add([pscustomobject]@{
                entry         = $e
                id            = $id
                name          = $name
                bytes         = $bytes
                sha           = $sha
                fileChanged   = $fileChanged
                configChanged = $configChanged
                cfgText       = $cfgText
                cfgSha        = $cfgSha
            })
        }
    }

    if ($changes.Count -eq 0) {
        Write-Step "无需回灌"
        Write-Host "  所有模板文件与清单基线一致，未发现改动。" -ForegroundColor Green
        return
    }

    # ── 库中漂移检查（导出后被应用改过的模板） ──
    Write-Step "检查库中漂移"
    $dbSql = "select coalesce(json_agg(row_to_json(x) order by x.id), '[]'::json) from (select id, name, updated_at from nc_biz_templates) x;"
    $dbObj = (Invoke-PsqlText $dbSql).Trim() | ConvertFrom-Json
    $db = @($dbObj)
    $dbMap = @{}
    foreach ($d in $db) { $dbMap[[long]$d.id] = $d }

    $missing = New-Object System.Collections.Generic.List[string]
    $renamed = New-Object System.Collections.Generic.List[string]
    $drifted = New-Object System.Collections.Generic.List[string]
    foreach ($c in $changes) {
        $d = $dbMap[$c.id]
        if ($null -eq $d) { $missing.Add(("{0} {1}" -f $c.id, $c.name)); continue }
        if ([string]$d.name -ne $c.name) { $renamed.Add(("{0}：清单「{1}」/ 库中「{2}」" -f $c.id, $c.name, $d.name)) }
        if ([string]$d.updated_at -ne [string]$c.entry.updatedAt) {
            $drifted.Add(("{0} {1}（库 {2} / 导出 {3}）" -f $c.id, $c.name, $d.updated_at, $c.entry.updatedAt))
        }
    }
    if ($missing.Count -gt 0) { throw ("以下模板在库中已不存在，中止：`n" + ($missing -join "`n")) }
    if ($renamed.Count -gt 0) { throw ("以下模板名称与清单不符，中止（避免改错模板）：`n" + ($renamed -join "`n")) }
    if ($drifted.Count -gt 0) {
        if (-not $Force) {
            throw ("以下模板在导出后被改过（updated_at 变化），可能有人在应用里改过：`n" + ($drifted -join "`n") +
                "`n确认要覆盖请加 -Force；或重新执行 export_templates.ps1 再改。")
        }
        Write-Host ("  ⚠ -Force：仍将覆盖 {0} 个导出后被改过的模板" -f $drifted.Count) -ForegroundColor Yellow
    }

    # ── 差异报告 ──
    Write-Step ("待回灌 " + $changes.Count + " 个模板")
    foreach ($c in $changes) {
        $what = @()
        if ($c.fileChanged) { $what += '文件' }
        if ($c.configChanged) { $what += '配置' }
        if ($SyncMeta) { $what += '分类/类型/排序' }
        Write-Host ("  {0,-4} {1}  {2}" -f $c.id, $c.name, ($what -join '+'))
    }

    if ($DryRun) {
        Write-Step "DRY RUN（未写库）"
        Write-Host ("  将更新 {0} 个模板；去掉 -DryRun 即执行（会先建备份表）。" -f $changes.Count) -ForegroundColor Yellow
        return
    }

    # ── 备份表 ──
    $applyDir = Join-Path $RepoRoot ("backup\{0}_templates_apply" -f $stamp)
    New-Item -ItemType Directory -Path $applyDir -Force | Out-Null
    $tableName = ("backup_{0}_templates_apply" -f $stamp)
    $ids = ($changes | ForEach-Object { $_.id }) -join ','
    if ($SkipBackup) {
        Write-Host "  -SkipBackup：未建快照表" -ForegroundColor Yellow
    }
    else {
        Write-Step ("建快照表 " + $tableName)
        $bakSqlPath = Join-Path $applyDir 'backup_snapshot.sql'
        $bakSql = "CREATE TABLE $tableName AS SELECT * FROM nc_biz_templates WHERE id IN ($ids);"
        [System.IO.File]::WriteAllText($bakSqlPath, $bakSql, (New-Object System.Text.UTF8Encoding($false)))
        Invoke-PsqlFile $bakSqlPath | Out-Null
        $bakCount = [int]((Invoke-PsqlText ("select count(*) from $tableName;")).Trim())
        if ($bakCount -ne $changes.Count) { throw ("快照行数不符：{0} <> {1}" -f $bakCount, $changes.Count) }
        Write-Host ("  已备份 {0} 行 → {1}" -f $bakCount, $tableName) -ForegroundColor Green
    }

    # ── 生成回灌 SQL ──
    Write-Step "生成回灌 SQL"
    $sb = New-Object System.Text.StringBuilder
    [void]$sb.AppendLine('\set ON_ERROR_STOP on')
    [void]$sb.AppendLine('BEGIN;')
    foreach ($c in $changes) {
        $sets = New-Object System.Collections.Generic.List[string]
        if ($c.fileChanged) {
            $sets.Add("file_data = decode('" + (Get-Hex $c.bytes) + "', 'hex')")
            $sets.Add("file_hash = '" + $c.sha + "'")
            $sets.Add("file_type = " + (ConvertTo-SqlLiteral ([string]$c.entry.fileType).ToLowerInvariant()))
        }
        if ($c.configChanged) {
            $sets.Add("config_json = " + (ConvertTo-SqlLiteral $c.cfgText) + "::jsonb")
        }
        if ($SyncMeta) {
            $cats = @($c.entry.categories)
            if ($cats.Count -gt 0) {
                $catList = ($cats | ForEach-Object { ConvertTo-SqlLiteral ([string]$_) }) -join ','
                $sets.Add("categories = ARRAY[$catList]::text[]")
            }
            else {
                $sets.Add("categories = ARRAY[]::text[]")
            }
            $docType = [string]$c.entry.docType
            if ([string]::IsNullOrWhiteSpace($docType)) { $sets.Add("doc_type = NULL") }
            else { $sets.Add("doc_type = " + (ConvertTo-SqlLiteral $docType)) }
            $sort = if ($null -ne $c.entry.sortOrder) { [int]$c.entry.sortOrder } else { 0 }
            $sets.Add("sort_order = $sort")
        }
        $sets.Add('updated_at = now()')
        [void]$sb.AppendLine(("UPDATE nc_biz_templates SET {0} WHERE id = {1} AND name = {2};" -f ($sets -join ', '), $c.id, (ConvertTo-SqlLiteral $c.name)))
    }

    # 回读校验：文件哈希/长度、配置 jsonb 语义一致，不一致整批回滚
    [void]$sb.AppendLine('DO $$')
    [void]$sb.AppendLine('BEGIN')
    foreach ($c in $changes) {
        if ($c.fileChanged) {
            [void]$sb.AppendLine(("    IF NOT EXISTS (SELECT 1 FROM nc_biz_templates WHERE id = {0} AND file_hash = '{1}' AND octet_length(file_data) = {2}) THEN RAISE EXCEPTION '回写校验失败：模板 {0}（{3}）file_data/file_hash 与导出不一致'; END IF;" -f $c.id, $c.sha, $c.bytes.Length, ($c.name -replace "'", "''")))
        }
        if ($c.configChanged) {
            [void]$sb.AppendLine(("    IF NOT EXISTS (SELECT 1 FROM nc_biz_templates WHERE id = {0} AND config_json IS NOT DISTINCT FROM {1}::jsonb) THEN RAISE EXCEPTION '回写校验失败：模板 {0}（{2}）config_json 与文件不一致'; END IF;" -f $c.id, (ConvertTo-SqlLiteral $c.cfgText), ($c.name -replace "'", "''")))
        }
    }
    [void]$sb.AppendLine('END $$;')
    [void]$sb.AppendLine('COMMIT;')

    $applySqlPath = Join-Path $applyDir 'apply_templates_by_id.sql'
    [System.IO.File]::WriteAllText($applySqlPath, $sb.ToString(), (New-Object System.Text.UTF8Encoding($false)))
    Write-Host ("  SQL：{0}" -f $applySqlPath)

    Write-Step ("执行回灌（单事务，{0} 个模板）" -f $changes.Count)
    Invoke-PsqlFile $applySqlPath | Out-Null
    Write-Host "  回灌成功" -ForegroundColor Green

    # ── 回写 manifest 基线，便于重复执行 ──
    Write-Step "更新 manifest.json 基线"
    $bakManifest = $manifestPath + ('.bak_' + $stamp)
    Copy-Item -LiteralPath $manifestPath -Destination $bakManifest -Force
    $newDbObj = (Invoke-PsqlText $dbSql).Trim() | ConvertFrom-Json
    $newDb = @($newDbObj)
    $newMap = @{}
    foreach ($d in $newDb) { $newMap[[long]$d.id] = $d }
    foreach ($c in $changes) {
        $e = $c.entry
        $e.sha256 = $c.sha
        if ($c.configChanged) { $e.configSha256 = $c.cfgSha }
        $e.bytes = $c.bytes.Length
        if ($c.fileChanged) { $e.dbFileHash = $c.sha }
        $d = $newMap[$c.id]
        if ($null -ne $d) { $e.updatedAt = [string]$d.updated_at }
    }
    $manifestOut = $entries | ConvertTo-Json -Depth 100
    [System.IO.File]::WriteAllText($manifestPath, $manifestOut, (New-Object System.Text.UTF8Encoding($false)))
    Write-Host ("  旧清单备份：{0}" -f $bakManifest)

    Write-Step "完成"
    Write-Host ("  更新 {0} 个模板；备份表 {1}；SQL 与快照在 {2}" -f $changes.Count, $(if ($SkipBackup) { '(未建)' } else { $tableName }), $applyDir)
    Write-Host ""
    Write-Host "  ⚠ 请重启应用：模板文件有进程内缓存，不重启可能仍用旧模板。" -ForegroundColor Yellow
    if (-not $SkipBackup) {
        Write-Host ""
        Write-Host "  回滚（确认要回滚时执行）：" -ForegroundColor Yellow
        Write-Host ("    UPDATE nc_biz_templates t SET file_data=b.file_data, file_type=b.file_type, file_hash=b.file_hash, config_json=b.config_json, categories=b.categories, doc_type=b.doc_type, sort_order=b.sort_order, updated_at=b.updated_at FROM {0} b WHERE t.id=b.id;" -f $tableName)
    }
}
finally {
    if ($null -eq $oldPwd) { Remove-Item Env:\PGPASSWORD -ErrorAction SilentlyContinue } else { $env:PGPASSWORD = $oldPwd }
    if ($null -eq $oldEnc) { Remove-Item Env:\PGCLIENTENCODING -ErrorAction SilentlyContinue } else { $env:PGCLIENTENCODING = $oldEnc }
    Remove-Item -LiteralPath $tmpDir -Recurse -Force -ErrorAction SilentlyContinue
}
