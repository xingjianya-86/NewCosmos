<#
  模板导出脚本：把 nc_biz_templates 里的全部模板导出到同一目录，供大范围修改。

  输出（默认 backup\<yyyyMMdd_HHmmss>_templates_export\）：
    <id>_<模板名>.xlsx|docx        模板原始字节（文件名带 id 前缀，回灌定位用）
    <id>_<模板名>.config.json      字段配置（config_json 原样文本；无配置的模板不生成）
    manifest.json                  清单（id/name/file/categories/docType/sortOrder + SHA256 基线）
    nc_biz_templates_full_<ts>.sql pg_dump 整表备份（整体回滚兜底，-SkipDump 可跳过）
    README.md                      目录说明、编辑与回灌方法

  用法：
    $env:NEWCOSMOS_DB_PASSWORD='***'
    .\Scripts\export_templates.ps1
    .\Scripts\export_templates.ps1 -OutDir D:\Projects\Templates_WORK
    .\Scripts\export_templates.ps1 -SkipDump

  依赖：psql / pg_dump（默认 C:\pgsql\bin）。密码只读环境变量 NEWCOSMOS_DB_PASSWORD。
  ⚠ 文件名里的 <id> 前缀与 manifest.json 的 file 字段一一对应：改完文件请勿再改名，
    回灌走 Scripts\apply_templates_by_id.ps1（按 id UPDATE，保住历史打印/档案记录的 template_id 关联）。
#>
[CmdletBinding()]
param(
    [string]$OutDir = "",
    [string]$DbHost = "",
    [int]$DbPort = 0,
    [string]$DbName = "",
    [string]$DbUser = "",
    [string]$PsqlPath = "",
    [string]$PgDumpPath = "",
    [string]$RepoRoot = "",
    [switch]$SkipDump
)

$ErrorActionPreference = 'Stop'
$OutputEncoding = [System.Text.Encoding]::UTF8

$ScriptsDir = $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($RepoRoot)) { $RepoRoot = Split-Path -Parent $ScriptsDir }
$RepoRoot = (Resolve-Path -LiteralPath $RepoRoot).Path

# ── 本地部署配置（gitignored）：优先 Scripts\deploy.local.ps1，其次 deploy\deploy.local.ps1 ──
foreach ($p in @((Join-Path $ScriptsDir 'deploy.local.ps1'), (Join-Path $RepoRoot 'deploy\deploy.local.ps1'))) {
    if (Test-Path -LiteralPath $p) { . $p; break }
}

# ── config\database.ini：只取 Host/Port/DatabaseName/Username（Password 可能是 DPAPI 密文，不用） ──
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
if ([string]::IsNullOrWhiteSpace($PgDumpPath)) {
    $cand = Join-Path (Split-Path -Parent $PsqlPath) 'pg_dump.exe'
    if (Test-Path -LiteralPath $cand) { $PgDumpPath = $cand } else { $PgDumpPath = 'pg_dump' }
}

# ── 密码：只读环境变量（AGENTS §12） ──
$password = $env:NEWCOSMOS_DB_PASSWORD
if ([string]::IsNullOrEmpty($password)) {
    $secure = Read-Host "请输入数据库密码（NEWCOSMOS_DB_PASSWORD 未设置）" -AsSecureString
    $password = (New-Object System.Net.NetworkCredential('', $secure)).Password
}
if ([string]::IsNullOrEmpty($password)) { throw "数据库密码为空" }

# ── 输出目录 ──
$stamp = Get-Date -Format 'yyyyMMdd_HHmmss'
$explicitOutDir = -not [string]::IsNullOrWhiteSpace($OutDir)
if (-not $explicitOutDir) { $OutDir = Join-Path $RepoRoot ("backup\{0}_templates_export" -f $stamp) }
if (-not (Test-Path -LiteralPath $OutDir)) { New-Item -ItemType Directory -Path $OutDir -Force | Out-Null }
$OutDir = (Resolve-Path -LiteralPath $OutDir).Path
if (Test-Path -LiteralPath (Join-Path $OutDir 'manifest.json')) {
    throw "目标目录已有导出结果（manifest.json 已存在）：$OutDir`n请换一个 -OutDir，或先清空该目录"
}

$tmpDir = Join-Path ([System.IO.Path]::GetTempPath()) ("nctpl_export_" + [guid]::NewGuid().ToString('N'))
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

function ConvertTo-SqlLiteral([string]$s) {
    if ($null -eq $s) { return "''" }
    return "'" + $s.Replace("'", "''") + "'"
}

function Get-Sha256Hex([byte[]]$b) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try { return (($sha.ComputeHash($b) | ForEach-Object { $_.ToString('x2') }) -join '') }
    finally { $sha.Dispose() }
}

function Get-SafeFileName([string]$n) {
    $s = $n -replace '[\\/:*?"<>|]', '_'
    $s = $s.TrimEnd('.', ' ')
    if ([string]::IsNullOrWhiteSpace($s)) { $s = 'template' }
    return $s
}

function Test-OfficeZip([byte[]]$b, [string]$fileType, [string]$label) {
    if ($b.Length -lt 4 -or $b[0] -ne 0x50 -or $b[1] -ne 0x4B) {
        throw ("{0} 不是合法的 xlsx/docx（缺少 zip 头 PK）" -f $label)
    }
    $need = if ($fileType -eq 'docx') { 'word/document.xml' } else { 'xl/workbook.xml' }
    $ms = New-Object System.IO.MemoryStream
    $ms.Write($b, 0, $b.Length)
    $ms.Position = 0
    $zip = $null
    try {
        $zip = New-Object System.IO.Compression.ZipArchive($ms, [System.IO.Compression.ZipArchiveMode]::Read)
        if ($null -eq $zip.GetEntry($need)) {
            throw ("{0} 缺少必要条目 {1}（可能已被改坏）" -f $label, $need)
        }
    }
    finally {
        if ($null -ne $zip) { $zip.Dispose() }
        $ms.Dispose()
    }
}

Add-Type -AssemblyName System.IO.Compression -ErrorAction SilentlyContinue
Add-Type -AssemblyName System.IO.Compression.FileSystem -ErrorAction SilentlyContinue

$oldPwd = $env:PGPASSWORD
$oldEnc = $env:PGCLIENTENCODING
$env:PGPASSWORD = $password
$env:PGCLIENTENCODING = 'UTF8'

try {
    Write-Step ("读取模板清单 " + $DbHost + ":" + $DbPort + "/" + $DbName)
    $metaSql = "select coalesce(json_agg(row_to_json(x) order by x.id), '[]'::json) from (select t.id, t.name, t.file_type, t.categories, t.doc_type, t.sort_order, t.created_at, t.updated_at, t.file_hash, (t.config_json is not null) as has_config, octet_length(t.file_data) as bytes, md5(t.file_data) as md5 from nc_biz_templates t) x;"
    $metaJson = Invoke-PsqlText $metaSql
    $metaObj = $metaJson.Trim() | ConvertFrom-Json
    # 注意：PS5.1 的 ConvertFrom-Json 把 JSON 数组当成单个对象输出，@(管道) 不会展开；
    #       必须先落变量再 @()，否则 76 条会被当成 1 个 Object[]。
    $meta = @($metaObj)
    if ($meta.Count -eq 0) { throw "nc_biz_templates 没有任何模板，未导出" }
    Write-Host ("  模板 {0} 个" -f $meta.Count)

    Write-Step "导出模板文件与配置"
    $manifest = New-Object System.Collections.Generic.List[object]
    $rows = New-Object System.Collections.Generic.List[object]
    $totalBytes = [long]0
    $noConfig = New-Object System.Collections.Generic.List[string]
    $idx = 0

    foreach ($t in $meta) {
        $idx++
        $id = [long]$t.id
        $name = [string]$t.name
        $fileType = ([string]$t.file_type).Trim().ToLowerInvariant()
        if ($fileType -ne 'xlsx' -and $fileType -ne 'docx') {
            throw ("模板 {0}（{1}）file_type 非法：{2}" -f $id, $name, $fileType)
        }

        $safe = Get-SafeFileName $name
        $baseName = ("{0}_{1}" -f $id, $safe)
        $fileName = $baseName + '.' + $fileType
        $filePath = Join-Path $OutDir $fileName

        $b64 = (Invoke-PsqlText ("select encode(file_data, 'base64') from nc_biz_templates where id = {0};" -f $id)).Trim()
        if ([string]::IsNullOrEmpty($b64)) { throw ("模板 {0}（{1}）file_data 为空或读取失败" -f $id, $name) }
        $bytes = $null
        try { $bytes = [Convert]::FromBase64String(($b64 -replace '\s', '')) }
        catch { throw ("模板 {0}（{1}）file_data base64 解码失败：{2}" -f $id, $name, $_.Exception.Message) }

        $expectBytes = [long]$t.bytes
        if ($bytes.Length -ne $expectBytes) {
            throw ("模板 {0}（{1}）字节数不符：读到 {2}，库中记录 {3}" -f $id, $name, $bytes.Length, $expectBytes)
        }
        Test-OfficeZip $bytes $fileType ("模板 " + $id + "（" + $name + "）")
        [System.IO.File]::WriteAllBytes($filePath, $bytes)
        $sha = Get-Sha256Hex $bytes
        $totalBytes += $bytes.Length

        $configFile = ''
        $configSha = ''
        if ([bool]$t.has_config) {
            $configText = Invoke-PsqlText ("select config_json::text from nc_biz_templates where id = {0};" -f $id)
            $configText = $configText.TrimEnd("`r", "`n")
            if ([string]::IsNullOrWhiteSpace($configText)) {
                throw ("模板 {0}（{1}）标记有 config_json，但内容为空" -f $id, $name)
            }
            $configFile = $baseName + '.config.json'
            $cfgBytes = [System.Text.Encoding]::UTF8.GetBytes($configText)
            [System.IO.File]::WriteAllBytes((Join-Path $OutDir $configFile), $cfgBytes)
            $configSha = Get-Sha256Hex $cfgBytes
        }
        else {
            $noConfig.Add(("{0} {1}" -f $id, $name))
        }

        $manifest.Add([pscustomobject][ordered]@{
            id           = $id
            name         = $name
            file         = $fileName
            configFile   = $configFile
            fileType     = $fileType
            categories   = @($t.categories)
            docType      = [string]$t.doc_type
            sortOrder    = if ($null -ne $t.sort_order) { [int]$t.sort_order } else { 0 }
            sha256       = $sha
            configSha256 = $configSha
            bytes        = [int]$t.bytes
            hasConfig    = [bool]$t.has_config
            dbFileHash   = [string]$t.file_hash
            createdAt    = [string]$t.created_at
            updatedAt    = [string]$t.updated_at
        })

        $rows.Add([pscustomobject][ordered]@{
            id = $id; name = $name; fileType = $fileType; fileName = $fileName
            bytes = $bytes.Length; hasConfig = [bool]$t.has_config; configFile = $configFile
        })
        Write-Host ("  [{0}/{1}] {2}  {3}  {4:N0} bytes{5}" -f $idx, $meta.Count, $id, $fileType, $bytes.Length,
            $(if ([bool]$t.has_config) { '  +config' } else { '  (无config)' }))
    }

    Write-Step "写 manifest.json"
    $manifestJson = $manifest | ConvertTo-Json -Depth 100
    [System.IO.File]::WriteAllText((Join-Path $OutDir 'manifest.json'), $manifestJson,
        (New-Object System.Text.UTF8Encoding($false)))
    Write-Host ("  manifest.json：{0} 条" -f $manifest.Count)

    $dumpRel = ''
    if (-not $SkipDump) {
        Write-Step "pg_dump 整表备份"
        if (-not (Test-Path -LiteralPath $PgDumpPath) -and $PgDumpPath -ne 'pg_dump') {
            Write-Host ("  ⚠ 找不到 pg_dump：{0}，跳过整表备份（可用 -PgDumpPath 指定）" -f $PgDumpPath) -ForegroundColor Yellow
        }
        else {
            $dumpName = ("nc_biz_templates_full_{0}.sql" -f $stamp)
            $dumpPath = Join-Path $OutDir $dumpName
            $derr = & $PgDumpPath -h $DbHost -p $DbPort -U $DbUser -d $DbName -w `
                --no-owner --no-privileges -t nc_biz_templates -f $dumpPath 2>&1
            if ($LASTEXITCODE -ne 0) { throw ("pg_dump 失败（退出码 " + $LASTEXITCODE + "）：`n" + ($derr -join "`n")) }
            $dumpRel = $dumpName
            Write-Host ("  {0}（{1:N0} KB）" -f $dumpName, ((Get-Item -LiteralPath $dumpPath).Length / 1KB))
        }
    }
    else {
        Write-Host ""
        Write-Host "  -SkipDump：未生成整表 SQL 备份" -ForegroundColor Yellow
    }

    Write-Step "写 README.md"
    $sb = New-Object System.Text.StringBuilder
    [void]$sb.AppendLine('# 模板导出目录')
    [void]$sb.AppendLine('')
    [void]$sb.AppendLine(('> 导出时间：{0}　来源：`{1}:{2}/{3}`　模板数：{4}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $DbHost, $DbPort, $DbName, $manifest.Count))
    [void]$sb.AppendLine('')
    [void]$sb.AppendLine('## 目录内容')
    [void]$sb.AppendLine('')
    [void]$sb.AppendLine('| 文件 | 说明 |')
    [void]$sb.AppendLine('|---|---|')
    [void]$sb.AppendLine('| `<id>_<模板名>.xlsx\|docx` | 模板原始文件，直接用 Excel / Word / WPS 打开修改 |')
    [void]$sb.AppendLine('| `<id>_<模板名>.config.json` | 字段配置（占位符 → FieldKey 映射），文本编辑器改 |')
    [void]$sb.AppendLine('| `manifest.json` | 清单（id、名称、分类、文档类型、排序、SHA256 基线） |')
    if ($dumpRel) { [void]$sb.AppendLine(('| `{0}` | 导出时的整表 SQL 备份（整体回滚兜底） |' -f $dumpRel)) }
    [void]$sb.AppendLine('| `README.md` | 本说明 |')
    [void]$sb.AppendLine('')
    [void]$sb.AppendLine('## 修改注意')
    [void]$sb.AppendLine('')
    [void]$sb.AppendLine('1. **不要改文件名**：`<id>_` 前缀是回灌定位用的；`manifest.json` 的 `file` 字段与实际文件名必须一致。')
    [void]$sb.AppendLine('2. `config.json` 必须是合法 JSON（`fields` / `tables` / `compositeFields`），改完建议先在应用里预览一次。')
    [void]$sb.AppendLine('3. 占位符与 FieldKey 的规范见 `Constants\FieldKeys.cs`；改完可跑 `Scripts\check_template_fields.ps1` 体检。')
    [void]$sb.AppendLine('4. 只改你想改的文件即可，没动的文件回灌时会被跳过（按 SHA256 判断）。')
    [void]$sb.AppendLine('')
    [void]$sb.AppendLine('## 回灌（按 id 更新，保住历史打印/档案记录的 template_id 关联）')
    [void]$sb.AppendLine('')
    [void]$sb.AppendLine('```powershell')
    [void]$sb.AppendLine('$env:NEWCOSMOS_DB_PASSWORD = ''***''')
    [void]$sb.AppendLine(('.\Scripts\apply_templates_by_id.ps1 -SourceDir "{0}" -DryRun   # 先看差异' -f $OutDir))
    [void]$sb.AppendLine(('.\Scripts\apply_templates_by_id.ps1 -SourceDir "{0}"          # 确认后执行' -f $OutDir))
    [void]$sb.AppendLine('```')
    [void]$sb.AppendLine('')
    [void]$sb.AppendLine('- 回灌会先建 `backup_<时间戳>_templates_apply` 快照表，失败自动回滚整批。')
    [void]$sb.AppendLine('- **不要**用 `Scripts\import_templates.ps1` 回灌：它按 name 先删后插，id 会变，`nc_biz_print_records` 等历史记录的 template_id 会挂空。')
    [void]$sb.AppendLine('- 回灌后请**重启应用**（模板有进程内缓存）。')
    [void]$sb.AppendLine('')
    [void]$sb.AppendLine('## 模板清单')
    [void]$sb.AppendLine('')
    [void]$sb.AppendLine('| 模板ID | 名称 | 类型 | 大小 | 配置 |')
    [void]$sb.AppendLine('|---|---|---|---|---|')
    foreach ($r in $rows) {
        [void]$sb.AppendLine(('| {0} | {1} | {2} | {3:N0} B | {4} |' -f $r.id, $r.name, $r.fileType, $r.bytes, $(if ($r.hasConfig) { '有' } else { '**无**' })))
    }
    if ($noConfig.Count -gt 0) {
        [void]$sb.AppendLine('')
        [void]$sb.AppendLine('## 无 config_json 的模板')
        [void]$sb.AppendLine('')
        [void]$sb.AppendLine('以下模板库中本就没有字段配置（应用侧另有取数逻辑），只导出了模板文件：')
        [void]$sb.AppendLine('')
        foreach ($n in $noConfig) { [void]$sb.AppendLine(('- ' + $n)) }
    }
    [void]$sb.AppendLine('')
    [System.IO.File]::WriteAllText((Join-Path $OutDir 'README.md'), $sb.ToString(),
        (New-Object System.Text.UTF8Encoding($false)))
    Write-Host '  README.md 已生成'

    Write-Step "导出完成"
    Write-Host ("  目录：{0}" -f $OutDir)
    Write-Host ("  模板：{0} 个（xlsx {1} / docx {2}），合计 {3:N0} 字节" -f `
        $manifest.Count,
        (@($rows | Where-Object { $_.fileType -eq 'xlsx' }).Count),
        (@($rows | Where-Object { $_.fileType -eq 'docx' }).Count),
        $totalBytes)
    if ($noConfig.Count -gt 0) { Write-Host ("  无 config：{0} 个（{1}）" -f $noConfig.Count, ($noConfig -join '；')) -ForegroundColor Yellow }
}
finally {
    if ($null -eq $oldPwd) { Remove-Item Env:\PGPASSWORD -ErrorAction SilentlyContinue } else { $env:PGPASSWORD = $oldPwd }
    if ($null -eq $oldEnc) { Remove-Item Env:\PGCLIENTENCODING -ErrorAction SilentlyContinue } else { $env:PGCLIENTENCODING = $oldEnc }
    Remove-Item -LiteralPath $tmpDir -Recurse -Force -ErrorAction SilentlyContinue
}
