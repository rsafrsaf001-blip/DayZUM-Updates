#requires -Version 5.1
# DayZ Ultimate Manager V4 4.0.0-dev.16.1.8 - Interactive Command Center UI · Uninstall All Mods
# Uses the existing read-only Steamworks bridge. Windows PowerShell 5.1 x64 required.
[CmdletBinding()]
param(
    [string]$HeadlessAddWorkshopMod,
    [string]$HeadlessUpdateWorkshopMod,
    [switch]$HeadlessWorkshopScan,
    [switch]$HeadlessHybridAIReview
)

$ErrorActionPreference = 'Stop'
$script:AppRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$script:DataDir = Join-Path $script:AppRoot 'Data'
$script:ReportsDir = Join-Path $script:AppRoot 'Reports'
$script:BackupsDir = Join-Path $script:AppRoot 'Backups'
$script:ProfilesDir = Join-Path $script:DataDir 'ModProfiles'
$script:HistoryFile = Join-Path $script:DataDir 'history.jsonl'
$script:ConfigFile = Join-Path $script:DataDir 'manager.config.json'
$script:BridgeFile = Join-Path $script:AppRoot 'SteamWorkshopBridge.cs'
$script:AssetsDir = Join-Path $script:AppRoot 'Assets'
$script:BackgroundTaskDir = Join-Path $script:DataDir 'BackgroundTasks'
$script:ModAddLockFile = Join-Path $script:BackgroundTaskDir 'mod-add.lock'
$script:ModAddResultFile = Join-Path $script:BackgroundTaskDir 'mod-add-result.json'
$script:AIReviewLockFile = Join-Path $script:BackgroundTaskDir 'hybrid-ai.lock'
$script:AIReviewResultFile = Join-Path $script:BackgroundTaskDir 'hybrid-ai-result.json'
$script:OpsSettingsFile = Join-Path $script:DataDir 'operations.settings.json'
$script:ModIntelligenceFile = Join-Path $script:DataDir 'ModIntelligence.json'
$script:OpsCloneWorkerFile = Join-Path $script:AppRoot 'OpsCloneWorker.ps1'
$script:OpsCloneResultFile = Join-Path $script:BackgroundTaskDir 'ops-clone-result.json'
$script:OpsCloneProcess = $null
$script:OpsCloneActive = $false
$script:OpsTaskKind = ''
$script:OpsSupportStageDir = ''
$script:OpsLastMaintenanceCheck = (Get-Date).AddMinutes(1)
$script:WorkshopScanLockFile = Join-Path $script:BackgroundTaskDir 'workshop-scan.lock'
$script:WorkshopScanResultFile = Join-Path $script:BackgroundTaskDir 'workshop-scan-result.json'
$script:WorkshopUpdateLockFile = Join-Path $script:BackgroundTaskDir 'workshop-update.lock'
$script:WorkshopUpdateResultFile = Join-Path $script:BackgroundTaskDir 'workshop-update-result.json'
$script:AIReviewProcess = $null
$script:AIReviewActive = $false
$script:LastAIReviewResult = $null
$script:ModAddProcess = $null
$script:ModAddActiveId = $null
$script:ModAddQueue = New-Object System.Collections.Queue
$script:ModAddQueuedIds = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$script:WorkshopScanProcess = $null
$script:WorkshopScanActive = $false
$script:WorkshopUpdateProcess = $null
$script:WorkshopUpdateActive = $false
$script:PendingWorkshopUpdateId = $null
$script:DashboardRefreshDue = (Get-Date).AddSeconds(5)
$script:SystemTelemetryCache = $null
$script:SystemTelemetryDue = [datetime]::MinValue
$script:LauncherFile = Join-Path $script:AppRoot 'Start_DayZ_Managed_Server.bat'
$script:Config = $null
$script:LastWorkshopState = $null
$script:Controls = @{}
$script:CpuSamples = @{}
$script:AllManagedModRows = @()
$script:ModHealthPercent = -1.0
$script:ModHealthCaption = 'NO MOD DATA'
$script:WorkshopRowsCache = @()
$script:ModParityCache = @{}
$script:AmbientLayers = [System.Collections.Generic.List[object]]::new()
$script:IsWindowDragging = $false

foreach ($folder in @($script:DataDir, $script:ReportsDir, $script:BackupsDir, $script:BackgroundTaskDir, $script:ProfilesDir)) {
    if (-not (Test-Path -LiteralPath $folder)) { New-Item -ItemType Directory -Path $folder -Force | Out-Null }
}

$script:CoreModulePath = Join-Path (Join-Path $script:AppRoot 'Core') 'DayZUM.Core.psm1'
if (-not (Test-Path -LiteralPath $script:CoreModulePath -PathType Leaf)) { throw 'The V4 Core engine is missing.' }
Import-Module -Name $script:CoreModulePath -Force -ErrorAction Stop

function Write-History {
    param([string]$Action, [string]$Result, [string]$Details)
    try {
        $entry = [pscustomobject]@{
            Time = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss')
            Action = $Action
            Result = $Result
            Details = $Details
        }
        ($entry | ConvertTo-Json -Compress -Depth 8) | Add-Content -LiteralPath $script:HistoryFile -Encoding UTF8
    } catch { }
}

function Add-UiLog {
    param([string]$Message, [string]$Level = 'INFO')
    $line = '[{0}] [{1}] {2}' -f (Get-Date -Format 'HH:mm:ss'), $Level, $Message
    if ($script:Controls -and $script:Controls.LogBox) {
        $script:Controls.LogBox.AppendText($line + [Environment]::NewLine)
        $script:Controls.LogBox.ScrollToEnd()
    }
    if ($script:Controls -and $script:Controls.StatusText) { $script:Controls.StatusText.Text = $Message }
    if ($script:Controls -and $script:Controls.TopStatus) { $script:Controls.TopStatus.Text = $Level }
    if ($script:Controls -and $script:Controls.RightActivityText) { $script:Controls.RightActivityText.Text = $Message }
}

function Load-Config {
    if (-not (Test-Path -LiteralPath $script:ConfigFile)) {
        throw "manager.config.json was not found in the Data folder. Run the installer again."
    }
    $config = Get-Content -LiteralPath $script:ConfigFile -Raw -Encoding UTF8 | ConvertFrom-Json
    foreach ($required in @('ServerPath','WorkshopPath','WorkshopAppId','ServerConfig','ProfilesPath','Port','ActiveMods','DayZClientPath')) {
        if (-not ($config.PSObject.Properties.Name -contains $required)) { throw "A required configuration setting is missing: $required" }
    }
    if ([string]$config.WorkshopAppId -ne '221100') { throw 'Invalid Workshop App ID. DayZ must use App ID 221100.' }
    if ($null -eq $config.ActiveMods) { $config.ActiveMods = @() }
    if (-not ($config.PSObject.Properties.Name -contains 'DisabledMods')) { $config | Add-Member -MemberType NoteProperty -Name DisabledMods -Value @() }
    if ($null -eq $config.DisabledMods) { $config.DisabledMods = @() }
    # Backward-compatible appearance settings: add defaults in memory without
    # rewriting the user's configuration until they explicitly choose Save.
    if (-not ($config.PSObject.Properties.Name -contains 'UiBrightness')) { $config | Add-Member -MemberType NoteProperty -Name UiBrightness -Value 58 }
    if (-not ($config.PSObject.Properties.Name -contains 'AmbientAudioEnabled')) { $config | Add-Member -MemberType NoteProperty -Name AmbientAudioEnabled -Value $false }
    if (-not ($config.PSObject.Properties.Name -contains 'AmbientAudioVolume')) { $config | Add-Member -MemberType NoteProperty -Name AmbientAudioVolume -Value 10 }
    if (-not ($config.PSObject.Properties.Name -contains 'BackgroundMotionEnabled')) { $config | Add-Member -MemberType NoteProperty -Name BackgroundMotionEnabled -Value $false }
    $config.BackgroundMotionEnabled = $false
    if (-not ($config.PSObject.Properties.Name -contains 'SnowfallEnabled')) { $config | Add-Member -MemberType NoteProperty -Name 'SnowfallEnabled' -Value $false }
    if ($null -eq $config.SnowfallEnabled) { $config.SnowfallEnabled = $false }
    return $config
}

function Sync-ConfigFromDisk {
    # Reload persisted settings before actions that depend on the managed mod list.
    # This prevents the GUI from using stale in-memory data after an approved external change.
    $script:Config = Load-Config
    return $script:Config
}

function Save-Config {
    param($Object)
    $json = $Object | ConvertTo-Json -Depth 20
    $temp = $script:ConfigFile + '.tmp'
    Set-Content -LiteralPath $temp -Value $json -Encoding UTF8
    if (Test-Path -LiteralPath $script:ConfigFile) {
        try { [System.IO.File]::Replace($temp, $script:ConfigFile, $null) }
        catch { Move-Item -LiteralPath $temp -Destination $script:ConfigFile -Force }
    } else { Move-Item -LiteralPath $temp -Destination $script:ConfigFile -Force }
    $script:Config = $Object
}


function Get-DeclaredModDependencies {
    param([string]$ModId,[string[]]$MetadataDependencies=@())
    $result = New-Object System.Collections.Generic.List[string]
    foreach ($dep in @($MetadataDependencies)) {
        $value = [string]$dep
        if ($value -match '^\d{6,}$' -and $value -ne [string]$ModId -and -not $result.Contains($value)) { $result.Add($value) }
    }
    # Known prerequisites used by this server profile. Some Workshop metadata builds
    # omit these numeric relationships, so enforce the documented dependency chain.
    if ([string]$ModId -eq '1564026768' -and -not $result.Contains('1559212036')) { $result.Add('1559212036') } # COT -> CF
    if ([string]$ModId -eq '2507204412' -and -not $result.Contains('2614334381')) { $result.Add('2614334381') } # sGunplay -> sFramework
    if ([string]$ModId -eq '2863308792') {
        foreach ($requiredId in @('2507204412','2443122116')) { if (-not $result.Contains($requiredId)) { $result.Add($requiredId) } } # sGunplay_SNAFU -> sGunplay + SNAFU Weapons
    }
    return @($result.ToArray())
}

function Resolve-ManagedModLoadOrder {
    param([string[]]$Folders)
    $nodes = New-Object System.Collections.Generic.List[object]
    $byId = @{}
    $index = 0
    foreach ($rawFolder in @($Folders)) {
        $folder = ([string]$rawFolder).Trim().TrimStart('@')
        if ([string]::IsNullOrWhiteSpace($folder) -or $folder -match '[\\/]' -or $folder -in @('.','..')) { throw ('Unsafe mod folder in load order: ' + $rawFolder) }
        $path = Join-Path $script:Config.ServerPath $folder
        if (-not (Test-Path -LiteralPath $path -PathType Container)) { throw ('Mod folder is missing during dependency ordering: ' + $folder) }
        $info = Get-ModInfo -ModPath $path
        $id = [string]$info.PublishedId
        if ($id -notmatch '^\d{6,}$') { throw ('Cannot verify Workshop ID for load-order folder: ' + $folder) }
        if ($byId.ContainsKey($id)) { throw ('Duplicate Workshop ID in load-order folders: ' + $id) }
        $node = [pscustomobject]@{ Id=$id; Folder=$folder; Dependencies=@(Get-DeclaredModDependencies -ModId $id -MetadataDependencies @($info.Dependencies)); OriginalIndex=$index }
        $nodes.Add($node); $byId[$id]=$node; $index++
    }
    $incoming = @{}
    $outgoing = @{}
    foreach ($node in $nodes) { $incoming[$node.Id]=0; $outgoing[$node.Id]=New-Object System.Collections.Generic.List[string] }
    foreach ($node in $nodes) {
        foreach ($depId in @($node.Dependencies)) {
            if (-not $byId.ContainsKey([string]$depId)) {
                throw ('Dependency ' + $depId + ' required by mod ' + $node.Id + ' is not present in the active launcher list. Enable/register the required dependency before starting the server.')
            }
            $outgoing[[string]$depId].Add([string]$node.Id)
            $incoming[$node.Id] = [int]$incoming[$node.Id] + 1
        }
    }
    $ordered = New-Object System.Collections.Generic.List[string]
    $remaining = New-Object System.Collections.Generic.List[object]
    foreach ($node in $nodes) { if ([int]$incoming[$node.Id] -eq 0) { $remaining.Add($node) } }
    while ($remaining.Count -gt 0) {
        $next = @($remaining.ToArray() | Sort-Object OriginalIndex | Select-Object -First 1)[0]
        [void]$remaining.Remove($next)
        $ordered.Add('@' + $next.Folder)
        foreach ($dependentId in @($outgoing[$next.Id])) {
            $incoming[$dependentId] = [int]$incoming[$dependentId] - 1
            if ([int]$incoming[$dependentId] -eq 0) { $remaining.Add($byId[$dependentId]) }
        }
    }
    if ($ordered.Count -ne $nodes.Count) {
        $cycleIds = @($nodes | Where-Object { [int]$incoming[$_.Id] -gt 0 } | ForEach-Object { $_.Id })
        throw ('Dependency cycle detected among Workshop IDs: ' + ($cycleIds -join ', '))
    }
    return @($ordered.ToArray())
}

function Get-ExistingLauncherCustomArgs {
    if (-not (Test-Path -LiteralPath $script:LauncherFile -PathType Leaf)) { return @() }
    $text = Get-Content -LiteralPath $script:LauncherFile -Raw -ErrorAction Stop
    $exeLine = @($text -split "`r?`n" | Where-Object { $_ -match '(?i)DayZServer_x64\.exe' } | Select-Object -First 1)
    if ($exeLine.Count -eq 0) { return @() }
    $line = [string]$exeLine[0]
    $m = [regex]::Match($line,'(?i)DayZServer_x64\.exe"?\s*(?<args>.*)$')
    if (-not $m.Success) { return @() }
    $argsText = [string]$m.Groups['args'].Value
    $tokens = @([regex]::Matches($argsText,'"(?:[^"]|"")*"|\S+') | ForEach-Object { [string]$_.Value })
    $custom = New-Object System.Collections.Generic.List[string]
    $skipNext = $false
    foreach ($token in $tokens) {
        if ($skipNext) { $skipNext=$false; continue }
        $plain = $token.Trim('"')
        if ($plain -match '^(?i)-(config|port|profiles|mod)(=|$)') {
            if ($plain -notmatch '=') { $skipNext=$true }
            continue
        }
        if ($plain -match '^(?i)-(dologs|adminlog|netlog|freezecheck)$') { continue }
        $custom.Add($token)
    }
    return @($custom.ToArray())
}

function Get-ServerProcess {
    return @(Get-Process -Name 'DayZServer_x64' -ErrorAction SilentlyContinue)
}

function Get-TextValue {
    param([string]$Text, [string]$Pattern, [string]$Fallback)
    $match = [regex]::Match($Text, $Pattern, [System.Text.RegularExpressions.RegexOptions]::IgnoreCase)
    if ($match.Success) { return $match.Groups[1].Value.Trim() }
    return $Fallback
}

function Get-ModInfo {
    param([string]$ModPath)
    $folderLeaf = Split-Path -Leaf $ModPath
    $folderId = $folderLeaf
    if ($folderLeaf -match '(\d{6,})$') { $folderId = $matches[1] }
    $id = $folderId
    $metaPath = Join-Path $ModPath 'meta.cpp'
    $metaExists = Test-Path -LiteralPath $metaPath -PathType Leaf
    $meta = ''
    if ($metaExists) { try { $meta = Get-Content -LiteralPath $metaPath -Raw -ErrorAction Stop } catch { $metaExists = $false } }
    $name = Get-TextValue -Text $meta -Pattern '(?is)\bname\s*=\s*"([^"]+)"' -Fallback ('Workshop_' + $id)
    $publishedId = Get-TextValue -Text $meta -Pattern '(?is)\bpublishedid\s*=\s*"?(\d+)' -Fallback ''
    if ([string]$publishedId -match '^\d{6,}$') { $id = [string]$publishedId }
    $dependencies = @()
    $depMatch = [regex]::Match($meta, '(?is)\bdependencies\s*\[\s*\]\s*=\s*\{(?<body>.*?)\};')
    if ($depMatch.Success) {
        $dependencies = @([regex]::Matches($depMatch.Groups['body'].Value, '\b\d{6,}\b') | ForEach-Object { $_.Value } | Select-Object -Unique)
    }
    $addonsPath = Join-Path $ModPath 'Addons'
    if (Test-Path -LiteralPath $addonsPath) {
        $pbos = @(Get-ChildItem -LiteralPath $addonsPath -Filter '*.pbo' -File -Recurse -ErrorAction SilentlyContinue)
    } else {
        $pbos = @(Get-ChildItem -LiteralPath $ModPath -Filter '*.pbo' -File -Recurse -ErrorAction SilentlyContinue)
    }
    $keys = @(Get-ChildItem -LiteralPath $ModPath -Filter '*.bikey' -File -Recurse -ErrorAction SilentlyContinue)
    $signatures = @(Get-ChildItem -LiteralPath $ModPath -Filter '*.bisign' -File -Recurse -ErrorAction SilentlyContinue)
    $zero = @($pbos | Where-Object { $_.Length -eq 0 })
    return [pscustomobject]@{
        Id = [string]$id; FolderId = [string]$folderId; PublishedId = [string]$publishedId; MetaExists = [bool]$metaExists; Name = [string]$name; Path = $ModPath
        Dependencies = @($dependencies); PboFiles = @($pbos); KeyFiles = @($keys); BisignFiles = @($signatures)
        ZeroPbos = @($zero); PboCount = $pbos.Count
    }
}


function Get-WorkshopFolderForId {
    param([string]$WorkshopId)
    $root = [string]$script:Config.WorkshopPath
    if ([string]::IsNullOrWhiteSpace($root) -or -not (Test-Path -LiteralPath $root -PathType Container)) { return $null }
    $direct = Join-Path $root $WorkshopId
    if (Test-Path -LiteralPath $direct -PathType Container) { return $direct }
    foreach ($candidate in @(Get-ChildItem -LiteralPath $root -Directory -Force -ErrorAction SilentlyContinue)) {
        if ($candidate.Name -match ('_' + [regex]::Escape($WorkshopId) + '$')) { return $candidate.FullName }
        $metaPath = Join-Path $candidate.FullName 'meta.cpp'
        if (Test-Path -LiteralPath $metaPath -PathType Leaf) {
            try {
                $metaText = Get-Content -LiteralPath $metaPath -Raw -ErrorAction Stop
                $published = Get-TextValue -Text $metaText -Pattern '(?is)\bpublishedid\s*=\s*"?(\d+)' -Fallback ''
                if ($published -eq $WorkshopId) { return $candidate.FullName }
            } catch { }
        }
    }
    return $null
}

function Get-ManagedModParity {
    param([string]$WorkshopId,[string]$ServerFolder)
    if (-not $script:ModParityCache) { $script:ModParityCache = @{} }
    if (-not $script:ModParityCache.ContainsKey($WorkshopId)) { return 'Not checked' }
    return [string]$script:ModParityCache[$WorkshopId].Status
}

function Invoke-WorkshopServerParityCheck {
    Sync-ConfigFromDisk | Out-Null
    $groups = @(
        [pscustomobject]@{Items=@($script:Config.ActiveMods);State='Active'},
        [pscustomobject]@{Items=@($script:Config.DisabledMods);State='Paused'}
    )
    if (-not $script:ModParityCache) { $script:ModParityCache = @{} }
    $report = New-Object System.Collections.Generic.List[string]
    $report.Add('WORKSHOP / SERVER FILE PARITY CHECK')
    $report.Add('Created: ' + (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'))
    $report.Add('Method: relative paths, file lengths and SHA-256 for every file.')
    $matchCount=0; $differentCount=0; $missingCount=0; $errorCount=0
    foreach ($group in $groups) {
        foreach ($mod in @($group.Items)) {
            if ($null -eq $mod) { continue }
            $id=[string]$mod.Id; $folder=[string]$mod.Folder
            $server=Join-Path $script:Config.ServerPath $folder
            $workshop=Get-WorkshopFolderForId -WorkshopId $id
            if (-not (Test-Path -LiteralPath $server -PathType Container)) {
                $status='Server folder missing'; $missingCount++
            } elseif (-not $workshop) {
                $status='Workshop folder missing'; $missingCount++
            } else {
                $comparison=Compare-WorkshopAndServerFolder -SourcePath $workshop -ServerPath $server
                if ($comparison.Success) { $status='MATCH'; $matchCount++ }
                else {
                    if ($comparison.Differences.Count -gt 0 -and ($comparison.Message -match 'file difference|Missing on server|Size differs|SHA-256 differs|Extra on server')) { $status='DIFFERENT'; $differentCount++ }
                    else { $status='CHECK FAILED'; $errorCount++ }
                }
                $report.Add('['+$status+'] '+[string]$mod.Name+' ['+$id+'] ('+$group.State+')')
                if ($status -ne 'MATCH') {
                    $report.Add('  '+[string]$comparison.Message)
                    foreach ($difference in @($comparison.Differences)) { $report.Add('  - '+[string]$difference) }
                }
                $script:ModParityCache[$id]=[pscustomobject]@{Status=$status;WorkshopPath=$workshop;ServerPath=$server;Checked=(Get-Date).ToString('o')}
                continue
            }
            $report.Add('['+$status+'] '+[string]$mod.Name+' ['+$id+'] ('+$group.State+')')
            $script:ModParityCache[$id]=[pscustomobject]@{Status=$status;WorkshopPath=$workshop;ServerPath=$server;Checked=(Get-Date).ToString('o')}
        }
    }
    $report.Add('')
    $report.Add(('SUMMARY: MATCH={0} | DIFFERENT={1} | MISSING={2} | CHECK_FAILED={3}' -f $matchCount,$differentCount,$missingCount,$errorCount))
    $report.Add('A matching SHA-256 comparison confirms file equality at scan time, not runtime mod compatibility.')
    $path=Join-Path $script:ReportsDir ('Workshop_Server_Parity_'+(Get-Date -Format 'yyyyMMdd_HHmmss')+'.txt')
    Set-Content -LiteralPath $path -Value $report -Encoding UTF8
    if (Get-Command Refresh-ManagedMods -ErrorAction SilentlyContinue) { Refresh-ManagedMods }
    Write-History -Action 'Workshop/server parity check' -Result 'Completed' -Details $path
    Add-UiLog ('Workshop/server parity complete: MATCH='+$matchCount+' DIFFERENT='+$differentCount+' MISSING='+$missingCount+' CHECK_FAILED='+$errorCount) $(if ($differentCount+$missingCount+$errorCount -gt 0) {'WARN'} else {'SUCCESS'})
    [System.Windows.MessageBox]::Show(($report -join [Environment]::NewLine)+'`n`nReport: '+$path,'Workshop / Server Parity',[System.Windows.MessageBoxButton]::OK,$(if ($differentCount+$missingCount+$errorCount -gt 0) {[System.Windows.MessageBoxImage]::Warning} else {[System.Windows.MessageBoxImage]::Information})) | Out-Null
    return $path
}

function Get-ManagedModRows {
    $rows = [System.Collections.Generic.List[object]]::new()
    foreach ($group in @(
        [pscustomobject]@{ Items=@($script:Config.ActiveMods); State='Active' },
        [pscustomobject]@{ Items=@($script:Config.DisabledMods); State='Temporarily disabled' }
    )) {
        foreach ($mod in @($group.Items)) {
            if ($null -eq $mod) { continue }
            $folder = [string]$mod.Folder
            if ([string]::IsNullOrWhiteSpace($folder)) { continue }
            if ($folder -match '[\\/]' -or $folder -in @('.', '..')) {
                $rows.Add([pscustomobject]@{ Name=[string]$mod.Name; WorkshopID=[string]$mod.Id; State=$group.State; Status='Unsafe folder entry'; Parity='Not checked'; PBO=0; BIKEY=0; Folder=$folder; Dependencies=''; FullPath=''; MetadataAvailable=$false; PublishedId=''; PboNames=@(); ZeroPbos=@() })
                continue
            }
            $path = Join-Path $script:Config.ServerPath $folder
            if (Test-Path -LiteralPath $path -PathType Container) {
                $info = Get-ModInfo -ModPath $path
                if ($group.State -eq 'Temporarily disabled') { $status = 'Temporarily disabled' }
                elseif (-not $info.MetaExists) { $status = 'Metadata not verified' }
                elseif ([string]$info.Id -ne [string]$mod.Id -or [string]$info.PublishedId -ne [string]$mod.Id) { $status = 'Identity mismatch' }
                elseif ($info.PboCount -gt 0 -and $info.ZeroPbos.Count -eq 0) { $status = 'Basic check passed' }
                else { $status = 'Needs review' }
                $rows.Add([pscustomobject]@{
                    Name = $info.Name; WorkshopID = [string]$mod.Id; State = $group.State; Status = $status; Parity=(Get-ManagedModParity -WorkshopId ([string]$mod.Id) -ServerFolder $folder)
                    PBO = $info.PboCount; BIKEY = $info.KeyFiles.Count; Folder = $folder
                    Dependencies = ($info.Dependencies -join ', ')
                    FullPath = $path
                    MetadataAvailable = [bool]$info.MetaExists
                    PublishedId = [string]$info.PublishedId
                    PboNames = @($info.PboFiles | ForEach-Object { [string]$_.Name })
                    ZeroPbos = @($info.ZeroPbos | ForEach-Object { [string]$_.Name })
                })
            } else {
                $missingPath = Join-Path $script:Config.ServerPath $folder
                $rows.Add([pscustomobject]@{ Name = [string]$mod.Name; WorkshopID = [string]$mod.Id; State = $group.State; Status = $(if ($group.State -eq 'Temporarily disabled') { 'Disabled folder missing' } else { 'Folder missing' }); Parity='Server folder missing'; PBO = 0; BIKEY = 0; Folder = $folder; Dependencies = ''; FullPath=$missingPath; MetadataAvailable=$false; PublishedId=''; PboNames=@(); ZeroPbos=@() })
            }
        }
    }
    return $rows.ToArray()
}

function Get-ManagedModInfos {
    $infos = @()
    foreach ($entry in (@($script:Config.ActiveMods) + @($script:Config.DisabledMods))) {
        if ($null -eq $entry -or [string]::IsNullOrWhiteSpace([string]$entry.Folder)) { continue }
        $path = Join-Path $script:Config.ServerPath ([string]$entry.Folder)
        if (Test-Path -LiteralPath $path -PathType Container) { $infos += Get-ModInfo -ModPath $path }
    }
    return $infos
}

function Resolve-SteamApiDll {
    $dirs = @()
    if (-not [string]::IsNullOrWhiteSpace([string]$script:Config.DayZClientPath)) { $dirs += [string]$script:Config.DayZClientPath }
    foreach ($dir in $dirs) {
        foreach ($relative in @('steam_api64.dll','bin\steam_api64.dll')) {
            $candidate = Join-Path $dir $relative
            if (Test-Path -LiteralPath $candidate -PathType Leaf) { return [IO.Path]::GetFullPath($candidate) }
        }
    }
    return $null
}


function Get-ModFingerprint {
    param($Info)
    # Inventory every file by relative path and size. This is a quick inventory signal,
    # not a content-integrity proof; exact adoption still hashes every file below.
    $files = @(Get-ChildItem -LiteralPath $Info.Path -File -Recurse -Force -ErrorAction Stop)
    $root = [IO.Path]::GetFullPath([string]$Info.Path).TrimEnd('\') + '\'
    $rows = foreach ($file in @($files | Sort-Object FullName -Unique)) {
        $relative = $file.FullName.Substring($root.Length)
        '{0}|{1}' -f $relative, $file.Length
    }
    $bytes = [Text.Encoding]::UTF8.GetBytes(($rows -join "`n"))
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $hash = $sha.ComputeHash($bytes)
        return ([BitConverter]::ToString($hash)).Replace('-', '')
    } finally { $sha.Dispose() }
}

function Get-LiveWorkshopState {
    param([string]$OnlyWorkshopId)
    if ([string]$script:Config.WorkshopAppId -ne '221100') { throw 'Scan blocked: App ID is not 221100.' }
    if (-not (Get-Process -Name 'steam' -ErrorAction SilentlyContinue)) { throw 'Open Steam and sign in first.' }
    if (Get-Process -Name 'DayZ_x64' -ErrorAction SilentlyContinue) { throw 'Close the DayZ game client while reading Workshop subscriptions. Keep Steam open.' }
    if (-not (Test-Path -LiteralPath $script:BridgeFile)) { throw 'SteamWorkshopBridge.cs was not found.' }
    $dll = Resolve-SteamApiDll
    if (-not $dll) { throw 'steam_api64.dll was not found. Check the DayZ client path in Settings.' }
    if (-not ('DayZSteamWorkshopBridge' -as [type])) { Add-Type -Path $script:BridgeFile -ErrorAction Stop }
    $runtime = Join-Path $script:DataDir 'SteamBridgeRuntime'
    $snapshot = [DayZSteamWorkshopBridge]::ReadSubscriptions($dll, $runtime, [uint32]$script:Config.WorkshopAppId)
    if (-not $snapshot.Success) { throw ([string]$snapshot.Error) }
    if ([uint32]$snapshot.AppId -ne 221100) { throw 'Steam returned an unexpected App ID. The scan was cancelled.' }
    $items = @()
    foreach ($native in @($snapshot.Items)) {
        $id = [string]$native.Id
        # Membership in GetSubscribedItems(includeLocallyDisabled=true) is the list-level
        # source of truth. GetItemState can temporarily disagree (for example during a
        # Steam state refresh or for a locally disabled item); keep that row visible rather
        # than aborting the entire scan. The row can still be added from disk when local metadata/PBO checks pass; destructive
        # or update actions continue to require a confirmed active Steam state.
        if ($id -notmatch '^\d{6,}$' -or -not [bool]$native.IsListedInSubscribedItems) {
            throw 'Steam returned an invalid Workshop ID or an item not present in its subscribed-items list. The scan was stopped for safety.'
        }
        if (-not [string]::IsNullOrWhiteSpace($OnlyWorkshopId) -and $id -ne [string]$OnlyWorkshopId) { continue }
        $localPath = Join-Path $script:Config.WorkshopPath $id
        # Local content is assessed independently from Steam's item-level state. Steam may
        # list a locally-disabled subscription while GetItemState temporarily omits the
        # Subscribed flag; that must not hide readable local files or block safe adoption.
        $folderReady = (Test-Path -LiteralPath $localPath -PathType Container)
        $info = $null
        $name = 'Workshop_' + $id
        $pboCount = 0
        $deps = ''
        $pboNames = @()
        $zeroPboCount = 0
        $metaVerified = $false
        $localFilesReady = $false
        $keyCount = 0
        $signatureCount = 0
        if ($folderReady) {
            $info = Get-ModInfo -ModPath $localPath
            $name = $info.Name
            $pboCount = $info.PboCount
            $deps = $info.Dependencies -join ', '
            $pboNames = @($info.PboFiles | ForEach-Object { [string]$_.Name })
            $zeroPboCount = @($info.ZeroPbos).Count
            $metaVerified = ([bool]$info.MetaExists -and [string]$info.PublishedId -eq $id)
            $keyCount = @($info.KeyFiles).Count
            $signatureCount = @($info.BisignFiles).Count
            $localFilesReady = ($metaVerified -and $pboCount -gt 0 -and $zeroPboCount -eq 0)
        }
        $steamStateUncertain = [bool]$native.IsLocallyDisabledUnknown
        $status = 'Ready for review'
        if ($native.IsDownloading -or $native.IsDownloadPending) { $status = 'Downloading' }
        elseif ($native.NeedsUpdate) { $status = 'Steam update required' }
        elseif ($steamStateUncertain) {
            if ($localFilesReady) { $status = 'Steam state uncertain · local meta/PBO checks passed · ADD available with confirmation' }
            elseif (-not $folderReady) { $status = 'Steam state uncertain · local Workshop folder not found' }
            else { $status = 'Steam state uncertain · local files require review' }
        }
        elseif (-not $native.IsInstalled -and -not $folderReady) { $status = 'Subscribed, not installed' }
        elseif (-not $folderReady) { $status = 'Workshop folder not found' }
        elseif (-not $metaVerified) { $status = 'Workshop metadata missing or ID mismatch' }
        elseif ($pboCount -eq 0 -or $zeroPboCount -gt 0) { $status = 'PBO file check required' }
        $activeManagedEntry = @($script:Config.ActiveMods | Where-Object { [string]$_.Id -eq $id }) | Select-Object -First 1
        $pausedManagedEntry = @($script:Config.DisabledMods | Where-Object { [string]$_.Id -eq $id }) | Select-Object -First 1
        $managedEntry = if ($null -ne $activeManagedEntry) { $activeManagedEntry } else { $pausedManagedEntry }
        if (-not $steamStateUncertain -and $folderReady -and $null -ne $managedEntry -and -not $native.NeedsUpdate -and -not $native.IsDownloading -and -not $native.IsDownloadPending) {
            if ($null -ne $activeManagedEntry) {
                $serverModPath = Join-Path $script:Config.ServerPath ([string]$activeManagedEntry.Folder)
                if (Test-Path -LiteralPath $serverModPath -PathType Container) { $status = 'Registered active on server' }
                else { $status = 'Registered active · server folder missing' }
            } else {
                $status = 'Registered paused on server'
            }
        } elseif (-not $steamStateUncertain -and $folderReady -and $null -eq $managedEntry) {
            $existingFolders = @(Get-ServerFoldersForWorkshopId -WorkshopId $id)
            if ($existingFolders.Count -gt 1) { $status = 'Multiple existing copies - manual review required' }
            elseif ($existingFolders.Count -eq 1) {
                if ($existingFolders[0].MetadataMatches) { $status = 'Existing server copy - adoption available' }
                else { $status = 'Existing server folder - metadata review required' }
            }
        }
        if ($folderReady -and $null -ne $info -and -not $metaVerified) {
            if ($steamStateUncertain) { $status = 'Steam state uncertain · local meta.cpp missing or ID mismatch' }
            else { $status = 'Workshop meta.cpp missing or publishedid mismatch' }
        } elseif ($steamStateUncertain -and $localFilesReady) {
            $status = 'Steam state uncertain · local meta/PBO checks passed · ADD available with confirmation'
        }
        $items += [pscustomobject]@{
            Name = $name; WorkshopID = $id; Status = $status; PBO = $pboCount; Dependencies = $deps
            IsListedInSubscribedItems = [bool]$native.IsListedInSubscribedItems
            IsSubscribed = [bool]$native.IsSubscribed; IsLocallyDisabledUnknown = $steamStateUncertain
            IsInstalled = [bool]$native.IsInstalled
            NeedsUpdate = [bool]$native.NeedsUpdate; IsDownloading = [bool]$native.IsDownloading
            IsDownloadPending = [bool]$native.IsDownloadPending; FolderReady = $folderReady; SourcePath = $localPath; Info = $info; PboNames = @($pboNames)
            MetaVerified = $metaVerified; LocalFilesReady = $localFilesReady; ZeroPboCount = $zeroPboCount
            KeyCount = $keyCount; SignatureCount = $signatureCount
        }
    }
    $script:LastWorkshopState = [pscustomobject]@{ Items = @($items); AppId = [uint32]$snapshot.AppId; Count = [int]$snapshot.Count; Dll = $dll }
    return $script:LastWorkshopState
}

function Get-ModReview {
    param($Info, [object[]]$KnownInfos, [switch]$AllowInactiveDependencies)
    $blockers = New-Object System.Collections.Generic.List[string]
    $warnings = New-Object System.Collections.Generic.List[string]
    if ($Info.PboCount -eq 0) { $blockers.Add('No PBO files were found. Suggested fix: wait for Steam to finish downloading, scan the mod again, and verify the downloaded files before copying it to the server.') }
    if ($Info.ZeroPbos.Count -gt 0) { $blockers.Add('A zero-byte PBO file was found: ' + (($Info.ZeroPbos | ForEach-Object { $_.Name }) -join ', ') + '. Suggested fix: do not add this mod. Let Steam download it again, then repeat the scan.') }
    if (-not $Info.MetaExists) {
        $blockers.Add('meta.cpp is missing or could not be read. Suggested fix: wait for Steam to finish downloading and verify the Workshop folder. Do not copy or adopt this mod until its metadata can be checked.')
    } elseif ([string]$Info.PublishedId -notmatch '^\d{6,}$') {
        $blockers.Add('meta.cpp does not contain a valid publishedid. Suggested fix: verify the Workshop source folder and its metadata before adding this mod.')
    } elseif ([string]$Info.PublishedId -ne [string]$Info.Id) {
        $blockers.Add('The publishedid in meta.cpp does not match the detected Workshop ID. Suggested fix: verify that you scanned the correct mod folder. Do not copy or adopt this version until the IDs match.')
    }
    $activeIds = @($script:Config.ActiveMods | ForEach-Object { [string]$_.Id })
    foreach ($dep in @(Get-DeclaredModDependencies -ModId ([string]$Info.Id) -MetadataDependencies @($Info.Dependencies))) {
        if ($activeIds -notcontains [string]$dep -and [string]$dep -ne [string]$Info.Id) {
            if ($AllowInactiveDependencies) {
                $warnings.Add('Declared dependency is not active: ' + $dep + '. This update will keep the selected mod paused and will not activate or modify its dependencies.')
            } else {
                $blockers.Add('A declared dependency is not registered among the managed mods: ' + $dep + '. Suggested fix: check the mod page, subscribe to the required dependency, wait for its download to finish, add the dependency to the server first, and scan again.')
            }
        }
    }
    $serverKeys = Join-Path $script:Config.ServerPath 'keys'
    foreach ($key in @($Info.KeyFiles)) {
        $existing = Join-Path $serverKeys $key.Name
        if (Test-Path -LiteralPath $existing) {
            $oldHash = (Get-FileHash -LiteralPath $existing -Algorithm SHA256).Hash
            $newHash = (Get-FileHash -LiteralPath $key.FullName -Algorithm SHA256).Hash
            if ($oldHash -ne $newHash) { $blockers.Add('Signing-key conflict: a BIKEY with the same filename but different contents already exists: ' + $key.Name + '. Suggested fix: do not replace the key automatically. Compare the mods, their versions, and the key source before approving any change.') }
        }
    }
    if ($PSBoundParameters.ContainsKey('KnownInfos')) { $known = @($KnownInfos) } else { $known = @(Get-ManagedModInfos) }
    foreach ($existingInfo in $known) {
        if ($existingInfo.Id -eq $Info.Id) { continue }
        $oldPboNames = @($existingInfo.PboFiles | ForEach-Object { $_.Name.ToLowerInvariant() })
        foreach ($pbo in @($Info.PboFiles)) {
            if ($oldPboNames -contains $pbo.Name.ToLowerInvariant()) {
                $warnings.Add('Duplicate PBO filename with ' + $existingInfo.Name + ': ' + $pbo.Name + '; this does not prove a runtime conflict. Suggested fix: review the mod description and RPT logs, test the change on its own, and do not delete files based on a matching filename alone.')
            }
        }
    }
    if ($Info.KeyFiles.Count -eq 0 -and $Info.BisignFiles.Count -gt 0) { $warnings.Add('BISIGN files are present without a BIKEY in this mod. Verify how the signing key is provided.') }
    if ($Info.KeyFiles.Count -eq 0 -and $Info.BisignFiles.Count -eq 0) { $warnings.Add('No BIKEY or BISIGN files were found in this mod. The key may be supplied separately or signing may not be required. Check the mod author instructions.') }
    return [pscustomobject]@{ Blockers = @($blockers | Select-Object -Unique); Warnings = @($warnings | Select-Object -Unique) }
}

function Get-SafeModFolderName {
    param([string]$Name, [string]$Id)
    $clean = $Name -replace '[\\/:*?"<>|]', ''
    $clean = $clean -replace '[^A-Za-z0-9 _.-]', '_'
    $clean = $clean.Trim().Replace(' ', '_')
    if ([string]::IsNullOrWhiteSpace($clean)) { $clean = 'WorkshopMod' }
    if ($clean.Length -gt 44) { $clean = $clean.Substring(0,44).Trim('_') }
    return ('@' + $clean + '_' + $Id)
}

function Get-ServerFoldersForWorkshopId {
    param([string]$WorkshopId)
    $foundFolders = @()
    if (-not (Test-Path -LiteralPath $script:Config.ServerPath -PathType Container)) { return @() }
    foreach ($directory in @(Get-ChildItem -LiteralPath $script:Config.ServerPath -Directory -Force -ErrorAction SilentlyContinue)) {
        $metaPath = Join-Path $directory.FullName 'meta.cpp'
        $published = ''
        if (Test-Path -LiteralPath $metaPath -PathType Leaf) {
            try {
                $meta = Get-Content -LiteralPath $metaPath -Raw -ErrorAction Stop
                $published = Get-TextValue -Text $meta -Pattern '(?is)\bpublishedid\s*=\s*"?(\d+)' -Fallback ''
            } catch { $published = '' }
        }
        $nameId = ''
        if ($directory.Name -match '(\d{6,})$') { $nameId = [string]$matches[1] }
        $metadataMatches = ([string]$published -eq [string]$WorkshopId)
        $nameMatches = ($nameId -eq [string]$WorkshopId)
        if ($metadataMatches -or $nameMatches) {
            $foundFolders += [pscustomobject]@{
                Name = $directory.Name
                Path = $directory.FullName
                PublishedId = [string]$published
                MetadataMatches = [bool]$metadataMatches
                NameMatches = [bool]$nameMatches
            }
        }
    }
    return @($foundFolders)
}

function Compare-WorkshopAndServerFolder {
    param([string]$SourcePath, [string]$ServerPath)
    try {
        $trimChars = [char[]]@(92,47)
        $sourceRoot = [IO.Path]::GetFullPath($SourcePath).TrimEnd($trimChars)
        $serverRoot = [IO.Path]::GetFullPath($ServerPath).TrimEnd($trimChars)
        foreach ($rootPath in @($sourceRoot,$serverRoot)) {
            if (-not (Test-Path -LiteralPath $rootPath -PathType Container)) { throw ('Comparison folder is missing: ' + $rootPath) }
            $rootItem=Get-Item -LiteralPath $rootPath -Force -ErrorAction Stop
            if (($rootItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw ('Comparison folder is a reparse point: ' + $rootPath) }
        }
        $sourceTree = @(Get-ChildItem -LiteralPath $sourceRoot -Force -Recurse -ErrorAction Stop)
        $serverTree = @(Get-ChildItem -LiteralPath $serverRoot -Force -Recurse -ErrorAction Stop)
        $sourceReparse=@($sourceTree | Where-Object { ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0 })
        $serverReparse=@($serverTree | Where-Object { ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0 })
        if ($sourceReparse.Count -gt 0 -or $serverReparse.Count -gt 0) { throw 'A reparse point was found in one of the comparison trees. SHA-256 comparison was stopped to avoid following an external path.' }
        $sourceFiles = @($sourceTree | Where-Object { -not $_.PSIsContainer })
        $serverFiles = @($serverTree | Where-Object { -not $_.PSIsContainer })
        $sourceMap = @{}
        $serverMap = @{}
        foreach ($file in $sourceFiles) {
            $relative = $file.FullName.Substring($sourceRoot.Length).TrimStart($trimChars)
            $sourceMap[$relative] = $file
        }
        foreach ($file in $serverFiles) {
            $relative = $file.FullName.Substring($serverRoot.Length).TrimStart($trimChars)
            $serverMap[$relative] = $file
        }

        $differences = New-Object System.Collections.Generic.List[string]
        foreach ($relative in @($sourceMap.Keys | Sort-Object)) {
            if (-not $serverMap.ContainsKey($relative)) {
                $differences.Add('Missing on server: ' + $relative)
                continue
            }
            if ([long]$sourceMap[$relative].Length -ne [long]$serverMap[$relative].Length) {
                $differences.Add('Size differs: ' + $relative + ' (Workshop=' + $sourceMap[$relative].Length + ', server=' + $serverMap[$relative].Length + ')')
                continue
            }
            $sourceHash = (Get-FileHash -LiteralPath $sourceMap[$relative].FullName -Algorithm SHA256 -ErrorAction Stop).Hash
            $serverHash = (Get-FileHash -LiteralPath $serverMap[$relative].FullName -Algorithm SHA256 -ErrorAction Stop).Hash
            if ($sourceHash -ne $serverHash) { $differences.Add('SHA-256 differs: ' + $relative) }
        }
        foreach ($relative in @($serverMap.Keys | Sort-Object)) {
            if (-not $sourceMap.ContainsKey($relative)) { $differences.Add('Extra on server: ' + $relative) }
        }

        if ($differences.Count -gt 0) {
            $shown = @($differences | Select-Object -First 60)
            $message = 'Found ' + $differences.Count + ' file difference(s). No adoption was performed.' + "`n" + ($shown -join "`n")
            if ($differences.Count -gt $shown.Count) { $message += "`n... and " + ($differences.Count - $shown.Count) + ' more difference(s). See the activity log for details.' }
            return [pscustomobject]@{ Success=$false; Message=$message; Differences=@($differences); SourceFileCount=$sourceMap.Count; ServerFileCount=$serverMap.Count }
        }
        return [pscustomobject]@{ Success=$true; Message=('All ' + $sourceMap.Count + ' files match by relative path, size, and SHA-256.'); Differences=@(); SourceFileCount=$sourceMap.Count; ServerFileCount=$serverMap.Count }
    } catch {
        return [pscustomobject]@{ Success=$false; Message=('Folder comparison failed: ' + $_.Exception.Message); Differences=@($_.Exception.Message) }
    }
}

function Copy-DirectoryContentsSafe {
    param([Parameter(Mandatory=$true)][string]$Source,[Parameter(Mandatory=$true)][string]$Destination)
    if (-not (Test-Path -LiteralPath $Source -PathType Container)) { throw ('Directory copy source is missing: ' + $Source) }
    if (Test-Path -LiteralPath $Destination) { throw ('Directory copy destination already exists: ' + $Destination) }
    $sourceItem=Get-Item -LiteralPath $Source -Force -ErrorAction Stop
    if (($sourceItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw ('Directory copy source is a reparse point: ' + $Source) }
    $tree=@(Get-ChildItem -LiteralPath $Source -Force -Recurse -ErrorAction Stop)
    $reparse=@($tree | Where-Object { ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0 })
    if ($reparse.Count -gt 0) { throw ('Directory copy source contains a reparse point: ' + $reparse[0].FullName) }
    New-Item -ItemType Directory -Path $Destination -Force | Out-Null
    try {
        foreach ($child in @(Get-ChildItem -LiteralPath $Source -Force -ErrorAction Stop)) {
            Copy-Item -LiteralPath $child.FullName -Destination $Destination -Recurse -Force -ErrorAction Stop
        }
    } catch {
        $copyError=$_.Exception.Message
        try { if (Test-Path -LiteralPath $Destination -PathType Container) { Remove-Item -LiteralPath $Destination -Recurse -Force -ErrorAction Stop } }
        catch { $copyError += ' | Partial destination cleanup failed: ' + $_.Exception.Message }
        throw ('Directory contents copy failed: ' + $copyError)
    }
}

function Get-FolderHashManifest {
    param([string]$Path)
    if (-not (Test-Path -LiteralPath $Path -PathType Container)) { throw ('Folder is missing for SHA-256 inventory: ' + $Path) }
    $root = [IO.Path]::GetFullPath($Path).TrimEnd([char[]]@(92,47))
    $items = @(Get-ChildItem -LiteralPath $root -Force -Recurse -ErrorAction Stop)
    $reparseItems = @($items | Where-Object { ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0 })
    if ($reparseItems.Count -gt 0) { throw ('Reparse points are not allowed in a mod recovery folder: ' + (($reparseItems | Select-Object -First 8 | ForEach-Object { $_.FullName }) -join '; ')) }
    $files = @($items | Where-Object { -not $_.PSIsContainer } | Sort-Object FullName)
    $manifest = [System.Collections.Generic.List[object]]::new()
    foreach ($file in $files) {
        $relative = $file.FullName.Substring($root.Length).TrimStart([char[]]@(92,47))
        $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256 -ErrorAction Stop).Hash.ToUpperInvariant()
        $manifest.Add([pscustomobject]@{ Relative=$relative; Length=[long]$file.Length; SHA256=$hash })
    }
    return $manifest.ToArray()
}

function Test-FolderHashManifest {
    param([string]$Path, [object[]]$ExpectedFiles)
    try {
        if ($null -eq $ExpectedFiles -or $ExpectedFiles.Count -eq 0) { return [pscustomobject]@{ Success=$false; Message='The recovery manifest contains no per-file SHA-256 records.' } }
        $actualFiles = @(Get-FolderHashManifest -Path $Path)
        if ($actualFiles.Count -ne $ExpectedFiles.Count) { return [pscustomobject]@{ Success=$false; Message=('File count differs. Manifest=' + $ExpectedFiles.Count + ', recovery folder=' + $actualFiles.Count) } }
        $actualMap = @{}
        foreach ($actual in $actualFiles) { $actualMap[[string]$actual.Relative] = $actual }
        $expectedMap = @{}
        foreach ($expected in $ExpectedFiles) {
            $relative = [string]$expected.Relative
            $expectedHash = [string]$expected.SHA256
            if ([string]::IsNullOrWhiteSpace($relative) -or $relative -match '(^|[\\/])\.\.([\\/]|$)' -or [IO.Path]::IsPathRooted($relative)) { return [pscustomobject]@{ Success=$false; Message=('Unsafe relative path in recovery manifest: ' + $relative) } }
            if ($expectedHash -notmatch '^[A-Fa-f0-9]{64}$') { return [pscustomobject]@{ Success=$false; Message=('Invalid SHA-256 value in recovery manifest for: ' + $relative) } }
            if ($expectedMap.ContainsKey($relative)) { return [pscustomobject]@{ Success=$false; Message=('Duplicate relative path in recovery manifest: ' + $relative) } }
            $expectedMap[$relative] = $expected
        }
        if ($actualMap.Count -ne $expectedMap.Count) { return [pscustomobject]@{ Success=$false; Message='Recovery folder file set does not match the recorded file set.' } }
        foreach ($relative in $expectedMap.Keys) {
            if (-not $actualMap.ContainsKey($relative)) { return [pscustomobject]@{ Success=$false; Message=('Recovery file is missing: ' + $relative) } }
            if ([long]$actualMap[$relative].Length -ne [long]$expectedMap[$relative].Length) { return [pscustomobject]@{ Success=$false; Message=('Recovery file size differs: ' + $relative) } }
            if ([string]$actualMap[$relative].SHA256 -ne ([string]$expectedMap[$relative].SHA256).ToUpperInvariant()) { return [pscustomobject]@{ Success=$false; Message=('Recovery file SHA-256 differs: ' + $relative) } }
        }
        return [pscustomobject]@{ Success=$true; Message=('All ' + $actualFiles.Count + ' recovery files match their recorded SHA-256 hashes.') }
    } catch {
        return [pscustomobject]@{ Success=$false; Message=('Recovery integrity check failed: ' + $_.Exception.Message) }
    }
}

function New-PreChangeBackup {
    param([string]$Reason)
    $stamp = Get-Date -Format 'yyyyMMdd_HHmmss_fff'
    $dest = Join-Path $script:BackupsDir ($Reason + '_' + $stamp)
    New-Item -ItemType Directory -Path $dest -Force | Out-Null
    try {
        Copy-Item -LiteralPath $script:ConfigFile -Destination (Join-Path $dest 'manager.config.json') -Force -ErrorAction Stop
        $keys = Join-Path $script:Config.ServerPath 'keys'
        if (Test-Path -LiteralPath $keys -PathType Container) { Copy-DirectoryContentsSafe -Source $keys -Destination (Join-Path $dest 'keys') }
        if (Test-Path -LiteralPath $script:LauncherFile -PathType Leaf) { Copy-Item -LiteralPath $script:LauncherFile -Destination (Join-Path $dest 'Start_DayZ_Managed_Server.bat') -Force -ErrorAction Stop }
        $configCopy=Join-Path $dest 'manager.config.json'
        if ((Get-FileHash -LiteralPath $script:ConfigFile -Algorithm SHA256).Hash -ne (Get-FileHash -LiteralPath $configCopy -Algorithm SHA256).Hash) { throw 'The manager configuration snapshot did not pass SHA-256 verification.' }
        if (Test-Path -LiteralPath $script:LauncherFile -PathType Leaf) {
            $launcherCopy=Join-Path $dest 'Start_DayZ_Managed_Server.bat'
            if ((Get-FileHash -LiteralPath $script:LauncherFile -Algorithm SHA256).Hash -ne (Get-FileHash -LiteralPath $launcherCopy -Algorithm SHA256).Hash) { throw 'The launcher snapshot did not pass SHA-256 verification.' }
        }
        $keysCopy=Join-Path $dest 'keys'
        if (Test-Path -LiteralPath $keys -PathType Container) {
            $liveKeys=@(Get-FolderHashManifest -Path $keys)
            $savedKeys=@(Get-FolderHashManifest -Path $keysCopy)
            if (-not (Test-BackupContentEqual -Expected $liveKeys -Actual $savedKeys)) { throw 'The shared Keys snapshot did not pass SHA-256 verification.' }
        }
        return $dest
    } catch {
        $backupError=$_.Exception.Message
        try { if (Test-Path -LiteralPath $dest -PathType Container) { Remove-Item -LiteralPath $dest -Recurse -Force -ErrorAction Stop } }
        catch { $backupError += ' | Incomplete snapshot cleanup failed: ' + $_.Exception.Message }
        throw ('Pre-change safety backup failed; the requested operation was not started: ' + $backupError)
    }
}

function Write-ManagedLauncher {
    param([string[]]$IgnoreExistingWorkshopIds = @(),[switch]$PruneExistingModEntries)
    $serverExe = Join-Path $script:Config.ServerPath 'DayZServer_x64.exe'
    $cfg = Join-Path $script:Config.ServerPath ([string]$script:Config.ServerConfig)
    if (-not (Test-Path -LiteralPath $serverExe -PathType Leaf)) { throw "DayZServer_x64.exe was not found: $serverExe" }
    if (-not (Test-Path -LiteralPath $cfg -PathType Leaf)) { throw "Server configuration file was not found: $cfg" }
    $customArgs = @(Get-ExistingLauncherCustomArgs)
    $modFolders = New-Object System.Collections.Generic.List[string]
    $seenIds=@{}; $seenFolders=@{}; $activeIds=@{}; $disabledIds=@{}; $ignoreIds=@{}
    foreach ($id in @($IgnoreExistingWorkshopIds)) { $v=[string]$id; if ($v -match '^\d{6,}$') { $ignoreIds[$v]=$true } }
    foreach ($mod in @($script:Config.DisabledMods)) { if ($null -ne $mod -and [string]$mod.Id -match '^\d{6,}$') { $disabledIds[[string]$mod.Id]=$true } }
    foreach ($mod in @($script:Config.ActiveMods)) {
        if ($null -eq $mod) { continue }
        $id=[string]$mod.Id; $folder=[string]$mod.Folder
        if ($id -notmatch '^\d{6,}$') { throw "Invalid Workshop ID in the managed mod list: $id" }
        if ([string]::IsNullOrWhiteSpace($folder) -or $folder -match '[\\/]' -or $folder -in @('.','..')) { throw "Unsafe server mod folder entry: $folder" }
        if ($seenIds.ContainsKey($id)) { throw "Duplicate Workshop ID in the managed mod list: $id" }
        if ($seenFolders.ContainsKey($folder)) { throw "A server mod folder is registered more than once: $folder" }
        $modPath=Join-Path $script:Config.ServerPath $folder
        if (-not (Test-Path -LiteralPath $modPath -PathType Container)) { throw "A registered mod folder is missing: $folder" }
        $info=Get-ModInfo -ModPath $modPath
        if ($info.Id -ne $id -or [string]$info.PublishedId -ne $id) { throw "Workshop ID mismatch in server folder '$folder'. Expected $id but metadata reports $($info.PublishedId)." }
        if ($info.PboCount -eq 0 -or $info.ZeroPbos.Count -gt 0) { throw "Basic PBO integrity check failed for registered mod: $($mod.Name) [$id]" }
        $seenIds[$id]=$true; $activeIds[$id]=$true; $seenFolders[$folder]=$true
        $modFolders.Add('@'+$folder)
    }
    # Keep manually-added, verifiable -mod entries unless a historical backup restore
    # explicitly requests pruning. Never remove manual -serverMod or other custom args.
    if (-not $PruneExistingModEntries -and (Test-Path -LiteralPath $script:LauncherFile -PathType Leaf)) {
        $oldText=Get-Content -LiteralPath $script:LauncherFile -Raw -ErrorAction Stop
        $match=[regex]::Match($oldText,'(?im)(?:^|\s)"?-mod=(?:"(?<quoted>[^"]*)"|(?<plain>[^\s"]+))')
        if ($match.Success) {
            $value=if ($match.Groups['quoted'].Success) {$match.Groups['quoted'].Value} else {$match.Groups['plain'].Value}
            foreach ($raw in @($value -split ';')) {
                $token=([string]$raw).Trim().Trim('"').Trim()
                if ([string]::IsNullOrWhiteSpace($token)) { continue }
                if ($token -match '[\\/]|^[A-Za-z]:') { throw "An existing launcher mod entry is not a simple server folder name: $token. The BAT was not overwritten." }
                $folder=$token.TrimStart('@'); $idMatch=[regex]::Match($folder,'_(\d{6,})$')
                if (-not $idMatch.Success) { throw "An existing launcher entry has no verifiable Workshop ID suffix: $token. The BAT was not overwritten." }
                $id=$idMatch.Groups[1].Value
                if ($ignoreIds.ContainsKey($id) -or $activeIds.ContainsKey($id) -or $disabledIds.ContainsKey($id)) { continue }
                if ($seenIds.ContainsKey($id) -or $seenFolders.ContainsKey($folder)) { throw "Duplicate launcher mod identity/folder: $token" }
                $path=Join-Path $script:Config.ServerPath $folder
                if (-not (Test-Path -LiteralPath $path -PathType Container)) { throw "The existing BAT references an unregistered mod whose server folder is missing: $folder [$id]. Resolve this audit discrepancy before regenerating the BAT." }
                $info=Get-ModInfo -ModPath $path
                if (-not $info.MetaExists -or [string]$info.PublishedId -ne $id -or $info.PboCount -le 0 -or $info.ZeroPbos.Count -gt 0) { throw "The existing BAT entry could not be verified from meta.cpp/PBO files: $folder [$id]. The BAT was not overwritten." }
                $seenIds[$id]=$true; $seenFolders[$folder]=$true; $modFolders.Add('@'+$folder)
            }
        }
    }
    $orderedFolders=@(Resolve-ManagedModLoadOrder -Folders $modFolders.ToArray())
    $launchArgs=New-Object System.Collections.Generic.List[string]
    $launchArgs.Add('-config=' + [string]$script:Config.ServerConfig)
    $launchArgs.Add('-port=' + [string]$script:Config.Port)
    $launchArgs.Add('-profiles=' + [string]$script:Config.ProfilesPath)
    foreach ($flag in @('-dologs','-adminlog','-netlog','-freezecheck')) { $launchArgs.Add($flag) }
    foreach ($arg in $customArgs) { $launchArgs.Add([string]$arg) }
    if ($orderedFolders.Count -gt 0) { $launchArgs.Add(('"-mod=' + ($orderedFolders -join ';') + '"')) }
    $plain=($launchArgs.ToArray() -join ' ')
    $lines=@('@echo off','chcp 65001 >nul','title DayZ Private Server - Ultimate Manager',('cd /d "'+$script:Config.ServerPath+'"'),('"'+$serverExe+'" '+$plain),'echo.','echo DayZ server process ended. Review the newest RPT log.','pause')
    $temp=$script:LauncherFile+'.tmp'
    Set-Content -LiteralPath $temp -Value ($lines -join "`r`n") -Encoding ASCII
    if (Test-Path -LiteralPath $script:LauncherFile -PathType Leaf) {
        try { [IO.File]::Replace($temp,$script:LauncherFile,$null) } catch { Move-Item -LiteralPath $temp -Destination $script:LauncherFile -Force }
    } else { Move-Item -LiteralPath $temp -Destination $script:LauncherFile -Force }
    return $script:LauncherFile
}

function Add-SelectedWorkshopMod {
    param([string]$WorkshopId)
    if ((Get-ServerProcess).Count -gt 0) { throw 'Stop the server normally before adding a mod to its folders.' }
    Sync-ConfigFromDisk | Out-Null
    if ([string]::IsNullOrWhiteSpace($WorkshopId) -and $script:Controls -and $script:Controls.WorkshopGrid) {
        $selected = $script:Controls.WorkshopGrid.SelectedItem
        if ($null -ne $selected) { $WorkshopId = [string]$selected.WorkshopID }
    }
    if ([string]$WorkshopId -notmatch '^\d{6,}$') { throw 'Select a valid Workshop mod before adding it.' }
    if ($null -eq $script:LastWorkshopState) { throw 'Run a Steam Workshop scan first.' }
    $item = @($script:LastWorkshopState.Items | Where-Object { [string]$_.WorkshopID -eq [string]$WorkshopId }) | Select-Object -First 1
    if ($null -eq $item) { throw 'The selected mod is not present in the verified Steam scan. Scan subscriptions again.' }
    if (-not $item.IsListedInSubscribedItems) { throw 'The selected item is not present in the Steam subscribed-items list. No server files were changed.' }
    if (-not $item.FolderReady) { throw 'The local Workshop folder is missing. Let Steam finish downloading the item before adding it.' }
    if ($item.NeedsUpdate -or $item.IsDownloading -or $item.IsDownloadPending) { throw 'Steam reports that this item is updating or downloading. Wait for it to finish before adding the local copy.' }
    if ($item.IsLocallyDisabledUnknown -or -not $item.IsSubscribed) {
        # Fallback is intentionally limited to Add (not Update): require local metadata
        # identity, at least one non-empty PBO and a full dependency/key review below.
        $localFallbackInfo = Get-ModInfo -ModPath ([string]$item.SourcePath)
        if (-not $localFallbackInfo.MetaExists -or [string]$localFallbackInfo.PublishedId -ne [string]$item.WorkshopID -or $localFallbackInfo.PboCount -le 0 -or @($localFallbackInfo.ZeroPbos).Count -gt 0) {
            throw 'Steam state is uncertain and the local content did not pass metadata/PBO verification. No server files were changed.'
        }
        Add-UiLog ('Steam subscription state is uncertain for ' + $localFallbackInfo.Name + ', but the item is listed by Steam and its local meta.cpp identity plus non-empty PBO presence passed basic checks. Continuing through dependency, BIKEY and backup checks.') 'WARN'
    } elseif (-not $item.IsInstalled) {
        throw 'Steam does not report this item as installed, and no uncertain-state local fallback applies. Let Steam finish downloading it first.'
    }
    if (@($script:Config.ActiveMods | Where-Object { [string]$_.Id -eq [string]$item.WorkshopID }).Count -gt 0) { throw 'This mod is already registered on the server.' }
    if (@($script:Config.DisabledMods | Where-Object { [string]$_.Id -eq [string]$item.WorkshopID }).Count -gt 0) { throw 'This mod is temporarily disabled. Select it in Mod Operations and choose ENABLE DISABLED MODS to restore it without copying files again.' }

    Add-UiLog ("Preparing {0} in the background. You can keep browsing other mods." -f $item.Name) 'INFO'
    $info = Get-ModInfo -ModPath $item.SourcePath
    if ($info.Id -ne [string]$item.WorkshopID) { throw 'The mod folder ID does not match the Workshop ID.' }
    $review = Get-ModReview -Info $info
    if ($review.Blockers.Count -gt 0) {
        $blockerText = $review.Blockers -join ' | '
        Write-History -Action 'Add Workshop mod' -Result 'Blocked' -Details ($info.Name + ' [' + $info.Id + '] | ' + $blockerText)
        throw ('The mod failed its safety checks and was not added: ' + $blockerText)
    }
    if ($review.Warnings.Count -gt 0) { Add-UiLog ('Compatibility review warnings for ' + $info.Name + ': ' + ($review.Warnings -join ' | ')) 'WARN' }

    $expectedFolder = Get-SafeModFolderName -Name $info.Name -Id $info.Id
    $destinationFolder = $expectedFolder
    $destination = Join-Path $script:Config.ServerPath $expectedFolder
    $existingCandidates = @(Get-ServerFoldersForWorkshopId -WorkshopId $info.Id)
    $adoptExisting = $false
    if ($existingCandidates.Count -gt 1) {
        $candidateNames = ($existingCandidates | ForEach-Object { $_.Name + ' (publishedid=' + $_.PublishedId + ')' }) -join '; '
        throw "Multiple server folders may belong to this Workshop mod. Nothing was changed. Review these folders manually: $candidateNames"
    } elseif ($existingCandidates.Count -eq 1) {
        if (-not $existingCandidates[0].MetadataMatches) {
            throw ("A server folder name suggests this Workshop ID, but its meta.cpp does not confirm the ID: " + $existingCandidates[0].Name + '. No files were changed.')
        }
        $destinationFolder = [string]$existingCandidates[0].Name
        $destination = [string]$existingCandidates[0].Path
        $adoptExisting = $true
    } elseif (Test-Path -LiteralPath $destination -PathType Container) {
        throw 'A folder already exists at the expected destination, but its Workshop identity could not be confirmed. No files were changed.'
    }

    $serverKeys = Join-Path $script:Config.ServerPath 'keys'
    $keyIssues = @()
    foreach ($key in @($info.KeyFiles)) {
        $existing = Join-Path $serverKeys $key.Name
        if ((Test-Path -LiteralPath $existing) -and ((Get-FileHash -LiteralPath $existing -Algorithm SHA256).Hash -ne (Get-FileHash -LiteralPath $key.FullName -Algorithm SHA256).Hash)) { $keyIssues += $key.Name }
    }
    if ($keyIssues.Count -gt 0) { throw ('Conflicting signing keys: ' + ($keyIssues -join ', ')) }

    # Re-check the selected source locally without forcing a second full Steamworks scan.
    $freshInfo = Get-ModInfo -ModPath $info.Path
    if (-not $freshInfo.MetaExists -or [string]$freshInfo.PublishedId -ne [string]$info.Id -or $freshInfo.PboCount -eq 0 -or $freshInfo.ZeroPbos.Count -gt 0) {
        throw 'The Workshop files or meta.cpp changed after the scan. The mod was not added; scan again.'
    }
    $freshReview = Get-ModReview -Info $freshInfo
    if ($freshReview.Blockers.Count -gt 0) { throw ('The latest mod safety review failed: ' + ($freshReview.Blockers -join ' | ')) }
    $info = $freshInfo

    $recheckedCandidates = @(Get-ServerFoldersForWorkshopId -WorkshopId $info.Id)
    if ($adoptExisting) {
        if ($recheckedCandidates.Count -ne 1 -or -not $recheckedCandidates[0].MetadataMatches) {
            throw 'The existing server folder list changed or became ambiguous. No files were changed; scan again.'
        }
        if ([IO.Path]::GetFullPath([string]$recheckedCandidates[0].Path) -ne [IO.Path]::GetFullPath($destination)) {
            throw 'The selected existing server folder changed during validation. No files were changed.'
        }
        Add-UiLog ("Verifying existing server copy for {0}. SHA-256 checks are running in the background." -f $info.Name) 'INFO'
        $comparison = Compare-WorkshopAndServerFolder -SourcePath $info.Path -ServerPath $destination
        if (-not $comparison.Success) {
            Write-History -Action 'Adopt existing mod' -Result 'Blocked - file differences' -Details ($info.Name + ' [' + $info.Id + '] | ' + $comparison.Message)
            throw ('Existing server folder was NOT adopted. ' + $comparison.Message + ' No server files were changed.')
        }
        Add-UiLog ('Existing server folder verified: ' + $comparison.Message) 'SUCCESS'
    } elseif ($recheckedCandidates.Count -gt 0 -or (Test-Path -LiteralPath $destination)) {
        throw 'A possible existing server copy appeared during validation. No files were changed; scan again.'
    }

    $backup = New-PreChangeBackup -Reason ('BeforeAdd_' + $info.Id)
    $created = $false
    $copiedKeys = New-Object System.Collections.Generic.List[string]
    $originalConfigText = Get-Content -LiteralPath $script:ConfigFile -Raw -Encoding UTF8
    try {
        if (-not $adoptExisting) {
            Copy-DirectoryContentsSafe -Source $info.Path -Destination $destination
            $created = $true
            $copiedInfo = Get-ModInfo -ModPath $destination
            if (-not $copiedInfo.MetaExists -or [string]$copiedInfo.PublishedId -ne [string]$info.Id -or $copiedInfo.PboCount -eq 0 -or $copiedInfo.ZeroPbos.Count -gt 0) { throw 'The copied server folder failed its metadata or basic file-integrity check.' }
        }
        if (-not (Test-Path -LiteralPath $serverKeys -PathType Container)) { New-Item -ItemType Directory -Path $serverKeys -Force | Out-Null }
        foreach ($key in @($info.KeyFiles)) {
            $targetKey = Join-Path $serverKeys $key.Name
            if (-not (Test-Path -LiteralPath $targetKey)) { Copy-Item -LiteralPath $key.FullName -Destination $targetKey -Force; $copiedKeys.Add($targetKey) }
        }
        $script:Config.ActiveMods = @($script:Config.ActiveMods) + @([pscustomobject]@{ Id=$info.Id; Name=$info.Name; Folder=$destinationFolder; Added=(Get-Date).ToString('yyyy-MM-dd HH:mm:ss') })
        Save-Config -Object $script:Config
        Write-ManagedLauncher | Out-Null
        $result = if ($adoptExisting) { 'Adopted existing server copy' } else { 'Success' }
        Write-History -Action 'Add Workshop mod' -Result $result -Details ($info.Name + ' [' + $info.Id + '] | Folder: ' + $destinationFolder + ' | Backup: ' + $backup)
        if ($adoptExisting) { Add-UiLog ("Added {0} by adopting the verified server folder. No files were copied or overwritten." -f $info.Name) 'SUCCESS' }
        else { Add-UiLog ("Successfully added {0}. Backup: {1}" -f $info.Name,$backup) 'SUCCESS' }
        if ($script:Controls -and $script:Controls.ModsGrid) { Refresh-ManagedMods; Refresh-Dashboard; Refresh-LaunchPreview }
    } catch {
        $err = $_.Exception.Message
        if ($created -and (Test-Path -LiteralPath $destination)) { Remove-Item -LiteralPath $destination -Recurse -Force -ErrorAction SilentlyContinue }
        foreach ($keyPath in $copiedKeys) { if (Test-Path -LiteralPath $keyPath) { Remove-Item -LiteralPath $keyPath -Force -ErrorAction SilentlyContinue } }
        Set-Content -LiteralPath $script:ConfigFile -Value $originalConfigText -Encoding UTF8
        $script:Config = Get-Content -LiteralPath $script:ConfigFile -Raw -Encoding UTF8 | ConvertFrom-Json
        $savedLauncher = Join-Path $backup 'Start_DayZ_Managed_Server.bat'
        if (Test-Path -LiteralPath $savedLauncher) { Copy-Item -LiteralPath $savedLauncher -Destination $script:LauncherFile -Force } elseif (Test-Path -LiteralPath $script:LauncherFile) { Remove-Item -LiteralPath $script:LauncherFile -Force -ErrorAction SilentlyContinue }
        Write-History -Action 'Add Workshop mod' -Result 'Rolled back' -Details $err
        throw ('The add/adopt operation failed. Any newly created mod folder and key files were rolled back; existing folders were not removed: ' + $err)
    }
}

function Start-ModAddWorker {
    param([string]$WorkshopId)
    if (Test-HybridAIReviewLock) { throw 'A Hybrid AI review is running. The mod was not added; wait for the review to finish.' }
    if (Test-Path -LiteralPath $script:ModAddLockFile -PathType Leaf) {
        $existingWorkerIsActive = $false
        try {
            $oldLock = Get-Content -LiteralPath $script:ModAddLockFile -Raw -Encoding UTF8 | ConvertFrom-Json
            $oldPid = [int]$oldLock.ProcessId
            if ($oldPid -gt 0 -and (Get-Process -Id $oldPid -ErrorAction SilentlyContinue)) { $existingWorkerIsActive = $true }
        } catch { $existingWorkerIsActive = $false }
        if ($existingWorkerIsActive) { throw 'Another mod addition is already running.' }
        Remove-Item -LiteralPath $script:ModAddLockFile -Force -ErrorAction SilentlyContinue
    }
    if (Test-Path -LiteralPath $script:ModAddResultFile) { Remove-Item -LiteralPath $script:ModAddResultFile -Force -ErrorAction SilentlyContinue }
    $lockStream = $null
    try {
        $lockStream = [IO.File]::Open($script:ModAddLockFile,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
        $initialLock = [Text.Encoding]::UTF8.GetBytes((@{ WorkshopId=$WorkshopId; ProcessId=$PID; Started=(Get-Date).ToString('o') } | ConvertTo-Json -Compress))
        $lockStream.Write($initialLock,0,$initialLock.Length)
        $lockStream.Close(); $lockStream = $null
    } catch {
        if ($lockStream) { $lockStream.Dispose() }
        throw 'A mod addition is already starting. Keep browsing; the existing task is still running.'
    }
    try {
        $psExe = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
        if (-not (Test-Path -LiteralPath $psExe -PathType Leaf)) { $psExe = 'powershell.exe' }
        $scriptPath = Join-Path $script:AppRoot 'DayZ_Ultimate_Manager.ps1'
        $args = '-NoLogo -NoProfile -STA -ExecutionPolicy Bypass -WindowStyle Hidden -File "' + $scriptPath + '" -HeadlessAddWorkshopMod ' + $WorkshopId
        $process = Start-Process -FilePath $psExe -ArgumentList $args -WorkingDirectory $script:AppRoot -WindowStyle Hidden -PassThru
        try { $process.PriorityClass = [System.Diagnostics.ProcessPriorityClass]::BelowNormal } catch { }
        $script:ModAddProcess = $process
        $script:ModAddActiveId = $WorkshopId
        if (Test-Path -LiteralPath $script:ModAddLockFile -PathType Leaf) { @{ WorkshopId=$WorkshopId; ProcessId=$process.Id; Started=(Get-Date).ToString('o') } | ConvertTo-Json -Compress | Set-Content -LiteralPath $script:ModAddLockFile -Encoding UTF8 }
        if ($script:Controls.RightTaskText) { $script:Controls.RightTaskText.Text = 'ADDING MOD  ·  ' + $WorkshopId }
        Add-UiLog ('Started hidden mod-add worker for Workshop ID ' + $WorkshopId + '. The interface remains available.') 'INFO'
    } catch {
        Remove-Item -LiteralPath $script:ModAddLockFile -Force -ErrorAction SilentlyContinue
        throw
    }
}

function Start-WorkshopAddTask {
    if ((Get-ServerProcess).Count -gt 0) { throw 'Stop the DayZ server normally before adding a mod.' }
    $selected = $script:Controls.WorkshopGrid.SelectedItem
    if ($null -eq $selected) { Add-UiLog 'Select a Workshop item first.' 'WARN'; return }
    $id = [string]$selected.WorkshopID
    if ($id -notmatch '^\d{6,}$') { throw 'The selected item does not have a valid Workshop ID.' }
    $stateItem = if ($script:LastWorkshopState) { @($script:LastWorkshopState.Items | Where-Object { [string]$_.WorkshopID -eq $id }) | Select-Object -First 1 } else { $null }
    if ($null -eq $stateItem) { throw 'Run a fresh Workshop scan before adding this item.' }
    if (-not $stateItem.IsListedInSubscribedItems -or -not $stateItem.FolderReady -or -not $stateItem.LocalFilesReady) { throw 'The item is not present in the subscribed list with locally verified metadata and PBO files. Nothing was added.' }
    $localStateFallback = ($stateItem.IsLocallyDisabledUnknown -or -not $stateItem.IsSubscribed)
    if (-not $stateItem.IsInstalled -and -not $localStateFallback) { throw 'Steam does not confirm this item as installed. Let Steam finish downloading it before adding the local copy.' }
    if ($stateItem.NeedsUpdate -or $stateItem.IsDownloading -or $stateItem.IsDownloadPending) { throw 'Steam reports an active download or update. Wait for it to finish before adding this item.' }
    if ($stateItem.IsLocallyDisabledUnknown -or -not $stateItem.IsSubscribed) {
        $warning = "Steam's per-item state is uncertain for this Workshop item, but the item is in the subscribed-items list and its local meta.cpp identity and non-empty PBO inventory passed basic checks.`n`nThe manager will copy the local files only after a fresh meta.cpp/PBO check, then run dependency and BIKEY checks and create a backup. The Steam state may still be syncing and the newest remote revision cannot be confirmed. It will NOT change your Steam subscription.`n`nContinue with ADD TO SERVER?"
        $answer = [System.Windows.MessageBox]::Show($warning,'Local Workshop verification',[System.Windows.MessageBoxButton]::YesNo,[System.Windows.MessageBoxImage]::Warning)
        if ($answer -ne [System.Windows.MessageBoxResult]::Yes) { Add-UiLog 'Add cancelled by user because Steam state was uncertain. No files were changed.' 'INFO'; return }
    }
    if (($script:ModAddActiveId -eq $id) -or $script:ModAddQueuedIds.Contains($id)) { Add-UiLog 'This mod is already in the add queue.' 'INFO'; return }
    if ($script:ModAddActiveId) {
        $script:ModAddQueue.Enqueue($id)
        [void]$script:ModAddQueuedIds.Add($id)
        if ($script:Controls.RightTaskText) { $script:Controls.RightTaskText.Text = ('ADDING 1 · QUEUED {0}' -f $script:ModAddQueue.Count) }
        Add-UiLog ('Queued selected mod ' + $id + '. You can select and queue another mod without waiting.') 'INFO'
        return
    }
    Start-ModAddWorker -WorkshopId $id
}

function Poll-ModAddTask {
    if (-not $script:ModAddActiveId -and $script:ModAddQueue.Count -eq 0) { return }
    if ($script:ModAddActiveId) {
        if (Test-Path -LiteralPath $script:ModAddResultFile -PathType Leaf) {
            try {
                $result = Get-Content -LiteralPath $script:ModAddResultFile -Raw -Encoding UTF8 | ConvertFrom-Json
                Remove-Item -LiteralPath $script:ModAddResultFile -Force -ErrorAction SilentlyContinue
                if ($result.Success) {
                    Add-UiLog ([string]$result.Message) 'SUCCESS'
                    Refresh-ManagedMods
                    Refresh-Dashboard
                    Refresh-LaunchPreview
                    $currentRow = @($script:Controls.WorkshopGrid.ItemsSource | Where-Object { [string]$_.WorkshopID -eq [string]$result.WorkshopId }) | Select-Object -First 1
                    if ($null -ne $currentRow) { $currentRow.Status = 'Added to server' }
                } else {
                    Add-UiLog ([string]$result.Message) 'ERROR'
                }
            } catch { Add-UiLog ('Could not read the mod-add result: ' + $_.Exception.Message) 'ERROR' }
            $script:ModAddActiveId = $null
            $script:ModAddProcess = $null
        } elseif ($script:ModAddProcess -and $script:ModAddProcess.HasExited) {
            if (Test-Path -LiteralPath $script:ModAddLockFile -PathType Leaf) {
                try {
                    $stale = Get-Content -LiteralPath $script:ModAddLockFile -Raw -Encoding UTF8 | ConvertFrom-Json
                    if (-not (Get-Process -Id ([int]$stale.ProcessId) -ErrorAction SilentlyContinue)) {
                        Remove-Item -LiteralPath $script:ModAddLockFile -Force -ErrorAction SilentlyContinue
                    }
                } catch { Remove-Item -LiteralPath $script:ModAddLockFile -Force -ErrorAction SilentlyContinue }
            }
            if (-not (Test-Path -LiteralPath $script:ModAddLockFile)) {
                Add-UiLog 'The background mod-add process ended without a result file. Review the newest activity history entry.' 'ERROR'
                $script:ModAddActiveId = $null
                $script:ModAddProcess = $null
            }
        }
    }

    # Start queued jobs only after the prior worker has released the shared configuration lock.
    if (-not $script:ModAddActiveId -and $script:ModAddQueue.Count -gt 0 -and -not (Test-Path -LiteralPath $script:ModAddLockFile) -and -not (Test-HybridAIReviewLock)) {
        $nextId = [string]$script:ModAddQueue.Dequeue()
        [void]$script:ModAddQueuedIds.Remove($nextId)
        try { Start-ModAddWorker -WorkshopId $nextId }
        catch { Add-UiLog ('Could not start queued mod ' + $nextId + ': ' + $_.Exception.Message) 'ERROR' }
    }
    if (-not $script:ModAddActiveId -and $script:ModAddQueue.Count -eq 0 -and -not (Test-Path -LiteralPath $script:ModAddLockFile)) {
        if ($script:Controls.RightTaskText) { $script:Controls.RightTaskText.Text = 'READY  ·  NO ACTIVE JOB' }
    }
}

function Invoke-WorkshopModUpdateCore {
    param([Parameter(Mandatory=$true)][string]$WorkshopId)
    Sync-ConfigFromDisk | Out-Null
    if ((Get-ServerProcess).Count -gt 0) { throw 'Stop the DayZ server normally before updating mod files.' }
    if ($WorkshopId -notmatch '^\d{6,}$') { throw 'The update request does not contain a valid Workshop ID.' }
    if (Test-ActiveModAddTaskLock) { throw 'A mod-add operation is active. Update was not started.' }
    $freshState = Get-LiveWorkshopState -OnlyWorkshopId $WorkshopId
    $item = @($freshState.Items | Where-Object { [string]$_.WorkshopID -eq [string]$WorkshopId }) | Select-Object -First 1
    if ($null -eq $item) { throw 'The selected Workshop item is not currently present in this Steam subscription snapshot.' }
    if ($item.IsLocallyDisabledUnknown -or -not $item.IsSubscribed) { throw 'Steam listed this Workshop item, but its per-item subscription state is not confirmed. Confirm it is enabled and synchronized in Steam, then scan again. No server files were changed.' }
    $managed = @(@($script:Config.ActiveMods) + @($script:Config.DisabledMods) | Where-Object { [string]$_.Id -eq [string]$item.WorkshopID }) | Select-Object -First 1
    if ($null -eq $managed) { throw 'This Workshop item is not registered on the server.' }
    if (-not $item.IsInstalled -or -not $item.FolderReady -or $item.NeedsUpdate -or $item.IsDownloading -or $item.IsDownloadPending) { throw 'Steam does not confirm that the Workshop copy is ready. Wait for the download or update to finish, then scan again.' }
    $destination = Join-Path $script:Config.ServerPath ([string]$managed.Folder)
    if (-not (Test-Path -LiteralPath $destination -PathType Container)) { throw 'The registered mod folder is missing from the server.' }
    $newInfo = Get-ModInfo -ModPath $item.SourcePath
    if (-not $newInfo.MetaExists -or [string]$newInfo.PublishedId -ne [string]$item.WorkshopID) { throw 'The Workshop meta.cpp is missing or its publishedid does not match the subscription ID. The server copy was not changed.' }
    if ($newInfo.Id -ne [string]$item.WorkshopID) { throw 'The mod publishedid does not match the Steam subscription ID. This copy cannot be updated.' }
    if ($newInfo.PboCount -eq 0 -or $newInfo.ZeroPbos.Count -gt 0) { throw 'The new Workshop copy did not pass the basic PBO check.' }
    $isPausedRegistration = @($script:Config.DisabledMods | Where-Object { [string]$_.Id -eq [string]$newInfo.Id }).Count -gt 0
    $review = Get-ModReview -Info $newInfo -AllowInactiveDependencies:$isPausedRegistration
    if ($review.Blockers.Count -gt 0) { throw ("Update blocked:`n" + ($review.Blockers -join "`n")) }
    if ($review.Warnings.Count -gt 0) { Write-History -Action 'Update Workshop mod review' -Result 'Warnings' -Details ($newInfo.Name + ' [' + $newInfo.Id + '] | ' + ($review.Warnings -join ' | ')) }

    # Re-read Steam state and metadata after the user approved the update in the UI.
    $secondState = Get-LiveWorkshopState -OnlyWorkshopId $WorkshopId
    $freshItem = @($secondState.Items | Where-Object { [string]$_.WorkshopID -eq [string]$WorkshopId }) | Select-Object -First 1
    if ($null -eq $freshItem -or $freshItem.IsLocallyDisabledUnknown -or -not $freshItem.IsSubscribed -or -not $freshItem.IsInstalled -or -not $freshItem.FolderReady -or $freshItem.NeedsUpdate -or $freshItem.IsDownloading -or $freshItem.IsDownloadPending) { throw 'The Steam mod state is no longer confirmed as ready after approval. Server files were not changed.' }
    if ([IO.Path]::GetFullPath($freshItem.SourcePath) -ne [IO.Path]::GetFullPath($item.SourcePath)) { throw 'The Workshop source path changed. Scan again before updating.' }
    $freshInfo = Get-ModInfo -ModPath $freshItem.SourcePath
    if (-not $freshInfo.MetaExists -or [string]$freshInfo.PublishedId -ne [string]$WorkshopId -or $freshInfo.PboCount -eq 0 -or $freshInfo.ZeroPbos.Count -gt 0) { throw 'Workshop metadata or PBO integrity changed during review. The server copy was not changed.' }
    $freshReview = Get-ModReview -Info $freshInfo
    if ($freshReview.Blockers.Count -gt 0) { throw ("The Workshop review changed after approval:`n" + ($freshReview.Blockers -join "`n")) }
    $newInfo = $freshInfo

    $backup = New-PreChangeBackup -Reason ('BeforeUpdate_' + $newInfo.Id)
    $oldModBackup = Join-Path $backup 'mod_before_update'
    $stamp = Get-Date -Format 'yyyyMMdd_HHmmss'
    $stage = Join-Path $script:Config.ServerPath ('.DayZUM_Stage_' + $newInfo.Id + '_' + $stamp)
    $liveRollback = Join-Path $script:Config.ServerPath ('.DayZUM_Rollback_' + $newInfo.Id + '_' + $stamp)
    $destinationMoved = $false
    $newInstalled = $false
    $updateCommitted = $false
    $copiedKeys = New-Object System.Collections.Generic.List[string]
    try {
        if ((Test-Path -LiteralPath $stage) -or (Test-Path -LiteralPath $liveRollback)) { throw 'A staging or rollback folder with the same name already exists. No files were changed.' }
        Copy-DirectoryContentsSafe -Source $destination -Destination $oldModBackup
        $oldCheck = Compare-WorkshopAndServerFolder -SourcePath $destination -ServerPath $oldModBackup
        if (-not $oldCheck.Success) { throw ('The pre-update backup did not verify. The live folder was not changed: ' + $oldCheck.Message) }
        Copy-DirectoryContentsSafe -Source $item.SourcePath -Destination $stage
        $stagedInfo = Get-ModInfo -ModPath $stage
        if (-not $stagedInfo.MetaExists -or [string]$stagedInfo.PublishedId -ne [string]$newInfo.Id -or $stagedInfo.PboCount -eq 0 -or $stagedInfo.ZeroPbos.Count -gt 0) {
            throw 'The staged copy failed its metadata or basic PBO integrity check.'
        }

        Move-Item -LiteralPath $destination -Destination $liveRollback -ErrorAction Stop
        $destinationMoved = $true
        Move-Item -LiteralPath $stage -Destination $destination -ErrorAction Stop
        $newInstalled = $true

        $serverKeys = Join-Path $script:Config.ServerPath 'keys'
        if (-not (Test-Path -LiteralPath $serverKeys -PathType Container)) { New-Item -ItemType Directory -Path $serverKeys -Force | Out-Null }
        foreach ($key in @($newInfo.KeyFiles)) {
            $targetKey = Join-Path $serverKeys $key.Name
            if (-not (Test-Path -LiteralPath $targetKey)) { Copy-Item -LiteralPath $key.FullName -Destination $targetKey -Force -ErrorAction Stop; $copiedKeys.Add($targetKey) }
        }
        $managed.Name = $newInfo.Name
        Save-Config -Object $script:Config
        Write-ManagedLauncher | Out-Null
        Write-History -Action 'Update Workshop mod' -Result 'Success' -Details ($newInfo.Name + ' [' + $newInfo.Id + '] | Backup: ' + $backup)
        $updateCommitted = $true
        return [pscustomobject]@{ Success=$true; WorkshopId=$WorkshopId; Name=$newInfo.Name; PBO=[int]$newInfo.PboCount; Backup=$backup; Message=('Successfully updated ' + $newInfo.Name + '. The previous copy is saved in ' + $backup) }
    } catch {
        $err = $_.Exception.Message
        if (($newInstalled -or $destinationMoved) -and (Test-Path -LiteralPath $destination)) {
            $failedNewFolder = Join-Path $script:Config.ServerPath ('.DayZUM_Failed_' + $newInfo.Id + '_' + $stamp)
            try { Move-Item -LiteralPath $destination -Destination $failedNewFolder -ErrorAction Stop; $newInstalled = $false; $err += ' | Failed replacement preserved at: ' + $failedNewFolder }
            catch { $err += ' | Failed replacement could not be moved aside: ' + $_.Exception.Message }
        }
        if ($destinationMoved -and (Test-Path -LiteralPath $liveRollback) -and -not (Test-Path -LiteralPath $destination)) {
            try { Move-Item -LiteralPath $liveRollback -Destination $destination -ErrorAction Stop; $destinationMoved = $false }
            catch { $err += ' | Live rollback folder could not be renamed back: ' + $_.Exception.Message + ' | Original remains at: ' + $liveRollback }
        }
        if (-not (Test-Path -LiteralPath $destination) -and (Test-Path -LiteralPath $oldModBackup)) {
            try { Copy-DirectoryContentsSafe -Source $oldModBackup -Destination $destination }
            catch { $err += ' | Backup restore failed: ' + $_.Exception.Message + ' | Backup remains at: ' + $oldModBackup }
        }
        foreach ($keyPath in $copiedKeys) { if (Test-Path -LiteralPath $keyPath) { Remove-Item -LiteralPath $keyPath -Force -ErrorAction SilentlyContinue } }
        $savedConfig = Join-Path $backup 'manager.config.json'
        if (Test-Path -LiteralPath $savedConfig) {
            Copy-Item -LiteralPath $savedConfig -Destination $script:ConfigFile -Force
            $script:Config = Load-Config
        }
        $savedLauncher = Join-Path $backup 'Start_DayZ_Managed_Server.bat'
        if (Test-Path -LiteralPath $savedLauncher -PathType Leaf) { Copy-Item -LiteralPath $savedLauncher -Destination $script:LauncherFile -Force -ErrorAction Stop }
        elseif (Test-Path -LiteralPath $script:LauncherFile -PathType Leaf) { Remove-Item -LiteralPath $script:LauncherFile -Force -ErrorAction Stop }
        Write-History -Action 'Update Workshop mod' -Result 'Rolled back' -Details $err
        throw ('The update failed. The previous mod copy was restored where possible: ' + $err)
    } finally {
        if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue }
        if ($updateCommitted -and (Test-Path -LiteralPath $liveRollback)) { Remove-Item -LiteralPath $liveRollback -Recurse -Force -ErrorAction SilentlyContinue }
    }
}

function Start-WorkshopUpdateWorker {
    param([Parameter(Mandatory=$true)][string]$WorkshopId)
    if ($script:WorkshopUpdateActive) { Add-UiLog 'A Workshop update is already running.' 'INFO'; return }
    if ($script:WorkshopScanActive -or $script:ModAddActiveId -or (Test-ActiveModAddTaskLock) -or (Test-HybridAIReviewLock)) { throw 'Another Workshop/mod/AI task is running. Wait for it to finish before updating.' }
    if (Test-Path -LiteralPath $script:WorkshopUpdateLockFile) {
        try { $old = Get-Content -LiteralPath $script:WorkshopUpdateLockFile -Raw -Encoding UTF8 | ConvertFrom-Json; if (Get-Process -Id ([int]$old.ProcessId) -ErrorAction SilentlyContinue) { throw 'A Workshop update worker is already active.' } } catch { if ($_.Exception.Message -like '*already active*') { throw }; Remove-Item -LiteralPath $script:WorkshopUpdateLockFile -Force -ErrorAction SilentlyContinue }
    }
    Remove-Item -LiteralPath $script:WorkshopUpdateResultFile -Force -ErrorAction SilentlyContinue
    $lock = [IO.File]::Open($script:WorkshopUpdateLockFile,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
    try { $bytes = [Text.Encoding]::UTF8.GetBytes((@{ WorkshopId=$WorkshopId; ProcessId=$PID; Started=(Get-Date).ToString('o') } | ConvertTo-Json -Compress)); $lock.Write($bytes,0,$bytes.Length) } finally { $lock.Dispose() }
    try {
        $psExe = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
        if (-not (Test-Path -LiteralPath $psExe -PathType Leaf)) { $psExe = 'powershell.exe' }
        $scriptPath = Join-Path $script:AppRoot 'DayZ_Ultimate_Manager.ps1'
        $args = '-NoLogo -NoProfile -STA -ExecutionPolicy Bypass -WindowStyle Hidden -File "' + $scriptPath + '" -HeadlessUpdateWorkshopMod ' + $WorkshopId
        $script:WorkshopUpdateProcess = Start-Process -FilePath $psExe -ArgumentList $args -WorkingDirectory $script:AppRoot -WindowStyle Hidden -PassThru
        try { $script:WorkshopUpdateProcess.PriorityClass = [System.Diagnostics.ProcessPriorityClass]::BelowNormal } catch { }
        $script:WorkshopUpdateActive = $true
        $script:Controls.UpdateSelectedModButton.IsEnabled = $false
        if ($script:Controls.RightTaskText) { $script:Controls.RightTaskText.Text = 'UPDATING MOD  ·  ' + $WorkshopId }
        Add-UiLog ('Started background update for Workshop ID ' + $WorkshopId + '. You can continue using the manager.') 'INFO'
    } catch { Remove-Item -LiteralPath $script:WorkshopUpdateLockFile -Force -ErrorAction SilentlyContinue; throw }
}

function Poll-WorkshopUpdateTask {
    if (-not $script:WorkshopUpdateActive) { return }
    if (Test-Path -LiteralPath $script:WorkshopUpdateResultFile -PathType Leaf) {
        try {
            $result = Get-Content -LiteralPath $script:WorkshopUpdateResultFile -Raw -Encoding UTF8 | ConvertFrom-Json
            Remove-Item -LiteralPath $script:WorkshopUpdateResultFile -Force -ErrorAction SilentlyContinue
            Remove-Item -LiteralPath $script:WorkshopUpdateLockFile -Force -ErrorAction SilentlyContinue
            if ($result.Success) {
                Add-UiLog ([string]$result.Message) 'SUCCESS'
                Sync-ConfigFromDisk | Out-Null
                $script:AllManagedModRows = @(Get-ManagedModRows)
                $updated = @($script:AllManagedModRows | Where-Object { [string]$_.WorkshopID -eq [string]$result.WorkshopId }) | Select-Object -First 1
                if ($updated) { $updated.Name = [string]$result.Name; $updated.PBO = [int]$result.PBO; $updated.Status = 'Basic check passed' }
                Apply-ManagedModFilter
                Refresh-Dashboard
                if ($script:Controls.RightTaskText) { $script:Controls.RightTaskText.Text = 'READY  ·  NO ACTIVE JOB' }
            } else {
                Add-UiLog ('Workshop update failed: ' + [string]$result.Message) 'ERROR'
                if ($script:Controls.RightTaskText) { $script:Controls.RightTaskText.Text = 'UPDATE FAILED  ·  CHECK ACTIVITY' }
            }
        } catch { Add-UiLog ('Could not read Workshop update result: ' + $_.Exception.Message) 'ERROR' }
        finally { $script:WorkshopUpdateActive = $false; $script:WorkshopUpdateProcess = $null; $script:Controls.UpdateSelectedModButton.IsEnabled = $true }
    } elseif ($script:WorkshopUpdateProcess -and $script:WorkshopUpdateProcess.HasExited -and -not (Test-Path -LiteralPath $script:WorkshopUpdateLockFile)) {
        Add-UiLog 'Workshop update worker exited without a result. Check Logs and Recovery Vault before retrying.' 'ERROR'
        $script:WorkshopUpdateActive = $false; $script:WorkshopUpdateProcess = $null; $script:Controls.UpdateSelectedModButton.IsEnabled = $true
    }
}

function Update-SelectedWorkshopMod {
    Sync-ConfigFromDisk | Out-Null
    if ((Get-ServerProcess).Count -gt 0) { throw 'Stop the DayZ server normally before updating mod files.' }
    $selected = $script:Controls.WorkshopGrid.SelectedItem
    if ($null -eq $selected) { [System.Windows.MessageBox]::Show('Select a mod from the list first.','Update Mod') | Out-Null; return }
    $id = [string]$selected.WorkshopID
    if ($id -notmatch '^\d{6,}$') { throw 'The selected Workshop row does not contain a valid Workshop ID.' }
    if ($null -eq $script:LastWorkshopState) { throw 'Run a Workshop scan first. The scan now runs in the background.' }
    $item = @($script:LastWorkshopState.Items | Where-Object { [string]$_.WorkshopID -eq $id }) | Select-Object -First 1
    if ($null -eq $item) { throw 'The mod was not found in the latest Steam scan.' }
    if ($item.IsLocallyDisabledUnknown -or -not $item.IsSubscribed) { throw 'Steam listed this Workshop item, but its per-item subscription state is not confirmed. Confirm it is enabled and synchronized in Steam, then scan again. No server files were changed.' }
    $managed = @(@($script:Config.ActiveMods) + @($script:Config.DisabledMods) | Where-Object { [string]$_.Id -eq $id }) | Select-Object -First 1
    if ($null -eq $managed) { throw 'This mod is not registered on the server yet. Add or adopt it before updating.' }
    if (-not $item.IsInstalled -or -not $item.FolderReady -or $item.NeedsUpdate -or $item.IsDownloading -or $item.IsDownloadPending) { throw 'Steam does not confirm that this Workshop copy is ready. Wait for Steam, then scan again.' }
    $summary = "Mod: $($item.Name)`nWorkshop ID: $id`n`nA hidden background task will re-check Steam state, dependencies, signing keys and PBO integrity, then create and verify a backup before replacing the server copy. The Workshop download will not be modified. Continue?"
    $answer = [System.Windows.MessageBox]::Show($summary,'Update Registered Mod',[System.Windows.MessageBoxButton]::YesNo,[System.Windows.MessageBoxImage]::Warning)
    if ($answer -ne [System.Windows.MessageBoxResult]::Yes) { Add-UiLog 'Mod update was cancelled.' 'WARN'; return }
    Start-WorkshopUpdateWorker -WorkshopId $id
}

function Test-DayZUMSearchMatch {
    param([object]$Row, [string]$Query, [ValidateSet('Mods','Workshop')][string]$Mode)
    if ([string]::IsNullOrWhiteSpace($Query)) { return $true }
    $fields = @{}
    if ($Mode -eq 'Mods') {
        $fields = @{
            name=[string]$Row.Name; id=[string]$Row.WorkshopID; workshopid=[string]$Row.WorkshopID
            state=[string]$Row.State; status=[string]$Row.Status; folder=[string]$Row.Folder
            dep=[string]$Row.Dependencies; dependencies=[string]$Row.Dependencies
            pbo=([string]$Row.PBO + ' ' + (@($Row.PboNames) -join ' '))
        }
    } else {
        $fields = @{
            name=[string]$Row.Name; id=[string]$Row.WorkshopID; workshopid=[string]$Row.WorkshopID
            status=[string]$Row.Status; dep=[string]$Row.Dependencies; dependencies=[string]$Row.Dependencies
            pbo=([string]$Row.PBO + ' ' + (@($Row.PboNames) -join ' '))
        }
    }
    $tokens = [regex]::Matches($Query, '(?:[A-Za-z]+:)?"[^"]+"|\S+')
    foreach ($match in $tokens) {
        $token = [string]$match.Value
        $fieldName = ''
        $value = $token
        if ($token -match '^([A-Za-z]+):(.*)$') {
            $candidateField = $matches[1].ToLowerInvariant()
            $candidateValue = [string]$matches[2]
            if ($fields.ContainsKey($candidateField)) { $fieldName = $candidateField; $value = $candidateValue }
        }
        $value = $value.Trim('"').Trim()
        if ([string]::IsNullOrWhiteSpace($value)) { continue }
        if ($fieldName) {
            if ([string]$fields[$fieldName] -notmatch [regex]::Escape($value)) { return $false }
        } else {
            $found = $false
            foreach ($fieldValue in $fields.Values) {
                if ([string]$fieldValue -match [regex]::Escape($value)) { $found = $true; break }
            }
            if (-not $found) { return $false }
        }
    }
    return $true
}

function Apply-ManagedModFilter {
    $query = ''
    if ($script:Controls.ModsSearchBox) { $query = [string]$script:Controls.ModsSearchBox.Text }
    $selectedId = ''
    if ($script:Controls.ModsGrid.SelectedItem) { $selectedId = [string]$script:Controls.ModsGrid.SelectedItem.WorkshopID }
    $rows = @($script:AllManagedModRows | Where-Object { Test-DayZUMSearchMatch -Row $_ -Query $query -Mode 'Mods' })
    $script:Controls.ModsGrid.ItemsSource = $rows
    if ($selectedId) { $keep = @($rows | Where-Object { [string]$_.WorkshopID -eq $selectedId }) | Select-Object -First 1; if ($keep) { $script:Controls.ModsGrid.SelectedItem = $keep } }
    if ($script:Controls.ModSearchSummaryText) {
        $hint = if ([string]::IsNullOrWhiteSpace($query)) { 'Search: name · ID · state · folder · dep:ID' } else { 'Matches ' + $rows.Count + ' of ' + $script:AllManagedModRows.Count }
        $script:Controls.ModSearchSummaryText.Text = $hint
    }
    Update-SelectedModActionState
}

function Refresh-ManagedMods {
    Sync-ConfigFromDisk | Out-Null
    $script:AllManagedModRows = @(Get-ManagedModRows)
    $activeRowsForHealth = @($script:AllManagedModRows | Where-Object { [string]$_.State -eq 'Active' })
    if ($activeRowsForHealth.Count -gt 0) {
        $healthyRows = @($activeRowsForHealth | Where-Object { [string]$_.Status -eq 'Basic check passed' })
        $script:ModHealthPercent = [Math]::Round(($healthyRows.Count / [double]$activeRowsForHealth.Count) * 100,0)
        $script:ModHealthCaption = ('{0}/{1} PASS' -f $healthyRows.Count,$activeRowsForHealth.Count)
    } else {
        $script:ModHealthPercent = -1.0
        $script:ModHealthCaption = 'NO ACTIVE MODS'
    }
    Apply-ManagedModFilter
    $activeCount = @($script:Config.ActiveMods).Count
    $disabledCount = @($script:Config.DisabledMods).Count
    if ($script:Controls.ModCountText) { $script:Controls.ModCountText.Text = ('{0} active · {1} paused' -f $activeCount, $disabledCount) }
    if ($script:Controls.RightModCountText) { $script:Controls.RightModCountText.Text = ('{0} ACTIVE · {1} PAUSED' -f $activeCount, $disabledCount) }
}

function Apply-WorkshopFilter {
    $query = ''
    if ($script:Controls.WorkshopSearchBox) { $query = [string]$script:Controls.WorkshopSearchBox.Text }
    $selectedId = ''
    if ($script:Controls.WorkshopGrid.SelectedItem) { $selectedId = [string]$script:Controls.WorkshopGrid.SelectedItem.WorkshopID }
    $rows = @($script:WorkshopRowsCache | Where-Object { Test-DayZUMSearchMatch -Row $_ -Query $query -Mode 'Workshop' })
    $script:Controls.WorkshopGrid.ItemsSource = $rows
    if ($selectedId) { $keep = @($rows | Where-Object { [string]$_.WorkshopID -eq $selectedId }) | Select-Object -First 1; if ($keep) { $script:Controls.WorkshopGrid.SelectedItem = $keep } }
    if ($script:Controls.WorkshopSummaryText) {
        if ($script:WorkshopRowsCache.Count -gt 0) {
            $script:Controls.WorkshopSummaryText.Text = ('Showing {0} of {1} verified Workshop subscriptions · use id: or dep:' -f $rows.Count,$script:WorkshopRowsCache.Count)
        } elseif ([string]::IsNullOrWhiteSpace($query)) {
            $script:Controls.WorkshopSummaryText.Text = 'Steam status · scan required'
        }
    }
    Update-WorkshopSelectedActionState
}

function Get-SelectedManagedModRow {
    if (-not $script:Controls.ModsGrid) { return $null }
    return $script:Controls.ModsGrid.SelectedItem
}

function Update-SelectedModActionState {
    if (-not $script:Controls.ModActionNameText) { return }
    $row = Get-SelectedManagedModRow
    $hasSelection = ($null -ne $row)
    $script:Controls.ModActionNameText.Text = if ($hasSelection) { [string]$row.Name + '  ·  ' + [string]$row.WorkshopID } else { 'Select a mod to view its available actions' }
    $script:Controls.ModActionStateText.Text = if ($hasSelection) { [string]$row.State + '  ·  ' + [string]$row.Status + '  ·  PBO ' + [string]$row.PBO } else { 'Context actions appear here. Server file operations require the server to be stopped.' }
    if (-not $hasSelection -and $script:Controls.SelectedModPauseResumeButton) { $script:Controls.SelectedModPauseResumeButton.Content = 'PAUSE MOD' }
    foreach ($name in @('SelectedModOpenFolderButton','SelectedModUpdateButton','SelectedModPauseResumeButton','SelectedModDependencyButton','SelectedModUninstallButton','SelectedModDetailsButton')) {
        if ($script:Controls[$name]) { $script:Controls[$name].IsEnabled = $hasSelection }
    }
    if ($hasSelection) {
        $safeFolder = -not [string]::IsNullOrWhiteSpace([string]$row.Folder) -and [string]$row.Folder -notmatch '[\\/]' -and [string]$row.Folder -notin @('.','..')
        $script:Controls.SelectedModOpenFolderButton.IsEnabled = ($safeFolder -and (Test-Path -LiteralPath ([string]$row.FullPath) -PathType Container))
        $script:Controls.SelectedModUpdateButton.IsEnabled = ([string]$row.State -in @('Active','Temporarily disabled'))
        $script:Controls.SelectedModDependencyButton.IsEnabled = ([string]$row.WorkshopID -match '^\d{6,}$')
        $script:Controls.SelectedModPauseResumeButton.IsEnabled = ([string]$row.State -in @('Active','Temporarily disabled'))
    }
    if ($hasSelection -and $script:Controls.SelectedModPauseResumeButton) {
        $script:Controls.SelectedModPauseResumeButton.Content = if ([string]$row.State -eq 'Active') { 'PAUSE MOD' } else { 'RESUME MOD' }
    }
}

function Show-SelectedModDetails {
    $row = Get-SelectedManagedModRow
    if ($null -eq $row) { throw 'Select a mod first.' }
    $details = @(
        'MOD DETAILS',
        ('Name: ' + [string]$row.Name),
        ('Workshop ID: ' + [string]$row.WorkshopID),
        ('State: ' + [string]$row.State),
        ('Status: ' + [string]$row.Status),
        ('Folder: ' + [string]$row.Folder),
        ('Server path: ' + [string]$row.FullPath),
        ('PBO files: ' + [string]$row.PBO),
        ('Dependencies: ' + [string]$row.Dependencies),
        ('Metadata verified: ' + [string]$row.MetadataAvailable),
        '',
        'This view reads metadata only. It does not edit PBO files or mod scripts.'
    ) -join [Environment]::NewLine
    [System.Windows.MessageBox]::Show($details,'Selected Mod Details',[System.Windows.MessageBoxButton]::OK,[System.Windows.MessageBoxImage]::Information) | Out-Null
}

function Open-SelectedModFolder {
    $row = Get-SelectedManagedModRow
    if ($null -eq $row) { throw 'Select a mod first.' }
    $folder = [string]$row.Folder
    if ([string]::IsNullOrWhiteSpace($folder) -or $folder -match '[\\/]' -or $folder -in @('.','..')) { throw 'The selected mod has an unsafe folder registration. The folder was not opened.' }
    $path = Join-Path $script:Config.ServerPath $folder
    if (-not (Test-Path -LiteralPath $path -PathType Container)) { throw 'The registered server mod folder does not exist.' }
    Start-Process -FilePath explorer.exe -ArgumentList ('"' + $path + '"') -ErrorAction Stop
}

function Show-SelectedModDependencies {
    $row = Get-SelectedManagedModRow
    if ($null -eq $row) { throw 'Select a mod first.' }
    $impact = Get-SelectedModDependencyImpact -TargetIds @([string]$row.WorkshopID)
    $text = Format-ModRemovalImpact -Impact $impact
    [System.Windows.MessageBox]::Show($text,'Mod Dependencies & Impact',[System.Windows.MessageBoxButton]::OK,[System.Windows.MessageBoxImage]::Information) | Out-Null
}

function Invoke-SelectedModPauseResume {
    $row = Get-SelectedManagedModRow
    if ($null -eq $row) { throw 'Select a mod first.' }
    $script:Controls.ModsGrid.SelectedItems.Clear()
    $script:Controls.ModsGrid.SelectedItem = $row
    if ([string]$row.State -eq 'Active') { Remove-SelectedManagedMods -Mode Disable }
    elseif ([string]$row.State -eq 'Temporarily disabled') { Enable-SelectedDisabledMods }
    else { throw 'The selected row has an unknown state. Refresh the mod list before changing it.' }
    Refresh-ManagedMods
}

function Update-SelectedRegisteredMod {
    $row = Get-SelectedManagedModRow
    if ($null -eq $row) { throw 'Select a registered mod first.' }
    Invoke-PageNavigation 'WorkshopPanel'
    if ($null -eq $script:LastWorkshopState) {
        $script:PendingWorkshopUpdateId = [string]$row.WorkshopID
        Invoke-WorkshopScanUi
        Add-UiLog 'A live Workshop scan has started. The selected mod will open its update confirmation when the scan completes.' 'INFO'
        return
    }
    $workshopRow = @($script:WorkshopRowsCache | Where-Object { [string]$_.WorkshopID -eq [string]$row.WorkshopID }) | Select-Object -First 1
    if ($null -eq $workshopRow) { throw 'This registered mod is not in the latest live Steam subscriptions. Open Steam, subscribe to the same Workshop item, scan again, then update.' }
    if ($script:Controls.WorkshopSearchBox) { $script:Controls.WorkshopSearchBox.Clear() }
    Apply-WorkshopFilter
    $script:Controls.WorkshopGrid.SelectedItem = @($script:Controls.WorkshopGrid.ItemsSource | Where-Object { [string]$_.WorkshopID -eq [string]$row.WorkshopID }) | Select-Object -First 1
    if ($null -eq $script:Controls.WorkshopGrid.SelectedItem) { throw 'The subscribed Workshop item could not be selected after clearing the filter. Scan Workshop again.' }
    $script:Controls.WorkshopGrid.ScrollIntoView($script:Controls.WorkshopGrid.SelectedItem)
    Update-SelectedWorkshopMod
}

function Update-WorkshopSelectedActionState {
    if (-not $script:Controls.WorkshopSelectionText) { return }
    $selected = $script:Controls.WorkshopGrid.SelectedItem
    if ($null -eq $selected) {
        $script:Controls.WorkshopSelectionText.Text = 'Select a Workshop item to add, update or inspect it.'
        foreach ($name in @('AddSelectedModButton','UpdateSelectedModButton','OpenWorkshopFolderButton')) { if ($script:Controls[$name]) { $script:Controls[$name].IsEnabled = $false } }
        return
    }
    $id = [string]$selected.WorkshopID
    $item = if ($script:LastWorkshopState) { @($script:LastWorkshopState.Items | Where-Object { [string]$_.WorkshopID -eq $id }) | Select-Object -First 1 } else { $null }
    $registeredEntries = @($script:Config.ActiveMods) + @($script:Config.DisabledMods)
    $registered = (@($registeredEntries | Where-Object { [string]$_.Id -eq $id }).Count -gt 0)
    $registeredState = if (@($script:Config.ActiveMods | Where-Object { [string]$_.Id -eq $id }).Count -gt 0) { 'ACTIVE' } elseif (@($script:Config.DisabledMods | Where-Object { [string]$_.Id -eq $id }).Count -gt 0) { 'PAUSED' } else { 'NOT REGISTERED' }
    $script:Controls.WorkshopSelectionText.Text = ([string]$selected.Name + '  ·  ID ' + $id + '  ·  ' + [string]$selected.Status + '  ·  ' + $registeredState)
    $localStateFallback = ($null -ne $item -and ($item.IsLocallyDisabledUnknown -or -not $item.IsSubscribed))
    $localAddReady = ($null -ne $item -and $item.IsListedInSubscribedItems -and $item.FolderReady -and $item.LocalFilesReady -and ($item.IsInstalled -or $localStateFallback) -and -not $item.NeedsUpdate -and -not $item.IsDownloading -and -not $item.IsDownloadPending)
    $steamReady = ($null -ne $item -and $item.IsListedInSubscribedItems -and $item.IsSubscribed -and -not $item.IsLocallyDisabledUnknown -and $item.IsInstalled -and $item.FolderReady -and -not $item.NeedsUpdate -and -not $item.IsDownloading -and -not $item.IsDownloadPending)
    if ($script:Controls.AddSelectedModButton) { $script:Controls.AddSelectedModButton.IsEnabled = ($localAddReady -and -not $registered) }
    if ($script:Controls.UpdateSelectedModButton) { $script:Controls.UpdateSelectedModButton.IsEnabled = ($steamReady -and $registered) }
    if ($script:Controls.OpenWorkshopFolderButton) { $script:Controls.OpenWorkshopFolderButton.IsEnabled = ($null -ne $item -and $item.FolderReady -and (Test-Path -LiteralPath ([string]$item.SourcePath) -PathType Container)) }
}

function Open-SteamWorkshopSearch {
    $query = [string]$script:Controls.WorkshopSearchBox.Text
    if ([string]::IsNullOrWhiteSpace($query)) { throw 'Type a mod name or keyword before searching Steam Workshop.' }
    $encoded = [Uri]::EscapeDataString($query.Trim())
    $url = 'https://steamcommunity.com/workshop/browse/?appid=221100&searchtext=' + $encoded
    Start-Process $url -ErrorAction Stop
    Add-UiLog ('Opened Steam Workshop search for: ' + $query.Trim()) 'SUCCESS'
}

function Enable-SelectedDisabledMods {
    if ($script:ModAddActiveId -or $script:ModAddQueue.Count -gt 0 -or (Test-ActiveModAddTaskLock)) { throw 'Wait until all queued mod additions have finished before enabling paused mods.' }
    if ($script:AIReviewActive -or (Test-HybridAIReviewLock)) { throw 'Wait until the Hybrid AI review has finished before changing the mod loadout.' }
    if ((Get-ServerProcess).Count -gt 0) { throw 'Stop the DayZ server before enabling paused mods.' }
    Sync-ConfigFromDisk | Out-Null
    $selectedRows = @($script:Controls.ModsGrid.SelectedItems)
    if ($selectedRows.Count -eq 0) { throw 'Select one or more temporarily disabled mods first.' }
    $selectedIds = @($selectedRows | Where-Object { [string]$_.State -eq 'Temporarily disabled' } | ForEach-Object { [string]$_.WorkshopID } | Select-Object -Unique)
    if ($selectedIds.Count -eq 0) { throw 'The selection contains no temporarily disabled mods. Select paused rows only.' }
    if ($selectedIds.Count -ne $selectedRows.Count) { throw 'Select only temporarily disabled mods for this operation.' }

    $entries = @($script:Config.DisabledMods | Where-Object { $selectedIds -contains [string]$_.Id })
    if ($entries.Count -ne $selectedIds.Count) { throw 'The disabled-mod registration changed. Refresh the list and try again.' }
    $candidateEntries = @($script:Config.ActiveMods) + @($entries)
    $candidateIds = @($candidateEntries | ForEach-Object { [string]$_.Id })
    if (($candidateIds | Select-Object -Unique).Count -ne $candidateIds.Count) { throw 'The active and paused mod registrations contain a duplicate Workshop ID. Resolve the duplicate before enabling mods.' }
    $candidateById = @{}
    foreach ($candidateEntry in $candidateEntries) { $candidateById[[string]$candidateEntry.Id] = $candidateEntry }
    $toEnable = [System.Collections.Generic.List[object]]::new()
    foreach ($entry in $entries) {
        $info = $null
        $folder = [string]$entry.Folder
        if ([string]::IsNullOrWhiteSpace($folder) -or $folder -match '[\\/]' -or $folder -in @('.', '..')) { throw ('Unsafe disabled mod folder: ' + $folder) }
        $path = Join-Path $script:Config.ServerPath $folder
        if (-not (Test-Path -LiteralPath $path -PathType Container)) { throw ('Cannot enable ' + [string]$entry.Name + ': its server folder is missing.') }
        $info = Get-ModInfo -ModPath $path
        if ([string]$info.Id -ne [string]$entry.Id -or [string]$info.PublishedId -ne [string]$entry.Id -or -not $info.MetaExists) { throw ('Cannot enable ' + [string]$entry.Name + ': the folder identity or publishedid in meta.cpp could not be verified.') }
        if ($info.PboCount -le 0 -or $info.ZeroPbos.Count -gt 0) { throw ('Cannot enable ' + [string]$entry.Name + ': PBO files are missing or a zero-byte PBO was found.') }
        foreach ($dependencyId in @($info.Dependencies)) {
            $dependencyId = [string]$dependencyId
            if (-not $candidateById.ContainsKey($dependencyId)) {
                $dependencyFolders = @(Get-ServerFoldersForWorkshopId -WorkshopId $dependencyId)
                if ($dependencyFolders.Count -gt 0) {
                    throw ('Cannot enable ' + [string]$entry.Name + ': required dependency ' + $dependencyId + ' exists in the server directory but is not active. Enable/register it first.')
                }
                throw ('Cannot enable ' + [string]$entry.Name + ': required dependency ' + $dependencyId + ' is not active or selected for enabling.')
            }
            $dependencyEntry = $candidateById[$dependencyId]
            $dependencyFolder = [string]$dependencyEntry.Folder
            if ([string]::IsNullOrWhiteSpace($dependencyFolder) -or $dependencyFolder -match '[\\/]' -or $dependencyFolder -in @('.', '..')) { throw ('Cannot enable ' + [string]$entry.Name + ': dependency ' + $dependencyId + ' has an unsafe registered folder.') }
            $dependencyPath = Join-Path $script:Config.ServerPath $dependencyFolder
            if (-not (Test-Path -LiteralPath $dependencyPath -PathType Container)) { throw ('Cannot enable ' + [string]$entry.Name + ': dependency ' + $dependencyId + ' is registered but its server folder is missing.') }
            $dependencyInfo = Get-ModInfo -ModPath $dependencyPath
            if (-not $dependencyInfo.MetaExists -or [string]$dependencyInfo.Id -ne $dependencyId -or [string]$dependencyInfo.PublishedId -ne $dependencyId) { throw ('Cannot enable ' + [string]$entry.Name + ': dependency ' + $dependencyId + ' folder identity could not be verified from meta.cpp.') }
            if ($dependencyInfo.PboCount -le 0 -or $dependencyInfo.ZeroPbos.Count -gt 0) { throw ('Cannot enable ' + [string]$entry.Name + ': dependency ' + $dependencyId + ' has missing or zero-byte PBO files.') }
        }
        $toEnable.Add([pscustomobject]@{ Id=[string]$entry.Id; Name=[string]$info.Name; Folder=$folder; Added=(Get-Date).ToString('yyyy-MM-dd HH:mm:ss') })
    }

    $names = @($toEnable | ForEach-Object { [string]$_.Name + ' [' + [string]$_.Id + ']' })
    $summary = "ENABLE PAUSED MODS`n`n" + ($names -join "`n") + "`n`nThe existing server folders will be reused; no Workshop download or file copy is required. Dependency declarations and folder identity were checked. The server must remain stopped. Continue?"
    $choice = [System.Windows.MessageBox]::Show($summary, 'Confirm Enable Mods', [System.Windows.MessageBoxButton]::YesNo, [System.Windows.MessageBoxImage]::Question)
    if ($choice -ne [System.Windows.MessageBoxResult]::Yes) { Add-UiLog 'Enable paused mods cancelled.' 'INFO'; return }

    $backup = New-PreChangeBackup -Reason 'BeforeEnableDisabledMods'
    try {
        $script:Config.ActiveMods = @($script:Config.ActiveMods) + @($toEnable.ToArray())
        $script:Config.DisabledMods = @($script:Config.DisabledMods | Where-Object { $selectedIds -notcontains [string]$_.Id })
        Save-Config -Object $script:Config
        $null = Write-ManagedLauncher
        Write-History -Action 'Enable paused mods' -Result 'Success' -Details ('Mods=' + ($names -join '; ') + '; PreChangeBackup=' + $backup)
        Refresh-ManagedMods
        Refresh-LaunchPreview
        Add-UiLog ('Enabled ' + $toEnable.Count + ' paused mod(s) using the existing server folders. No files were copied.') 'SUCCESS'
    } catch {
        $failure = $_.Exception.Message
        try {
            $backupConfig = Join-Path $backup 'manager.config.json'
            if (Test-Path -LiteralPath $backupConfig -PathType Leaf) {
                Copy-Item -LiteralPath $backupConfig -Destination $script:ConfigFile -Force -ErrorAction Stop
                $script:Config = Load-Config
                $null = Write-ManagedLauncher
            }
        } catch { $failure += ' | Rollback needs attention: ' + $_.Exception.Message }
        Write-History -Action 'Enable paused mods rollback' -Result 'Failed' -Details $failure
        throw ('Could not enable paused mods. Previous configuration was restored where possible: ' + $failure)
    }
}

function Get-ManagedModDependents {
    param([string[]]$TargetIds, [string[]]$ExcludedIds)
    $results = [System.Collections.Generic.List[object]]::new()
    foreach ($entry in @($script:Config.ActiveMods)) {
        if ($null -eq $entry) { continue }
        $entryId = [string]$entry.Id
        if ($ExcludedIds -contains $entryId) { continue }
        if ([string]::IsNullOrWhiteSpace([string]$entry.Folder)) { continue }
        $path = Join-Path $script:Config.ServerPath ([string]$entry.Folder)
        if (-not (Test-Path -LiteralPath $path -PathType Container)) { continue }
        $info = Get-ModInfo -ModPath $path
        foreach ($dependencyId in @(Get-DeclaredModDependencies -ModId $entryId -MetadataDependencies @($info.Dependencies))) {
            if ($TargetIds -contains [string]$dependencyId) {
                $results.Add([pscustomobject]@{
                    Name = [string]$entry.Name
                    Id = $entryId
                    Folder = [string]$entry.Folder
                    DependsOn = [string]$dependencyId
                })
            }
        }
    }
    return $results.ToArray()
}

function Invoke-ModDependencyAudit {
    Sync-ConfigFromDisk | Out-Null
    $activeIds = @($script:Config.ActiveMods | ForEach-Object { [string]$_.Id })
    $findings = New-Object System.Collections.Generic.List[string]
    $blockers = 0
    $warnings = 0
    foreach ($entry in @($script:Config.ActiveMods)) {
        if ($null -eq $entry) { continue }
        $id = [string]$entry.Id
        $folder = [string]$entry.Folder
        if ([string]::IsNullOrWhiteSpace($folder)) { continue }
        $path = Join-Path $script:Config.ServerPath $folder
        if (-not (Test-Path -LiteralPath $path -PathType Container)) {
            $findings.Add('[BLOCKER] ' + [string]$entry.Name + ' [' + $id + ']: registered server folder is missing.')
            $blockers++
            continue
        }
        $info = Get-ModInfo -ModPath $path
        foreach ($dependencyId in @(Get-DeclaredModDependencies -ModId $id -MetadataDependencies @($info.Dependencies))) {
            if ($activeIds -contains [string]$dependencyId) {
                $dependencyEntry = @($script:Config.ActiveMods | Where-Object { [string]$_.Id -eq [string]$dependencyId }) | Select-Object -First 1
                $dependencyPath = Join-Path $script:Config.ServerPath ([string]$dependencyEntry.Folder)
                if (-not (Test-Path -LiteralPath $dependencyPath -PathType Container)) {
                    $findings.Add('[BLOCKER] ' + [string]$entry.Name + ' [' + $id + '] requires ' + [string]$dependencyId + ', but that registered dependency folder is missing.')
                    $blockers++
                }
            } else {
                $pausedEntry = @($script:Config.DisabledMods | Where-Object { [string]$_.Id -eq [string]$dependencyId }) | Select-Object -First 1
                if ($null -ne $pausedEntry) {
                    $findings.Add('[BLOCKER] ' + [string]$entry.Name + ' [' + $id + '] requires ' + [string]$dependencyId + ', but that dependency is paused and will not load.')
                    $blockers++
                    continue
                }
                $possibleFolders = @(Get-ServerFoldersForWorkshopId -WorkshopId ([string]$dependencyId))
                if ($possibleFolders.Count -gt 0) {
                    $findings.Add('[WARNING] ' + [string]$entry.Name + ' [' + $id + '] declares dependency ' + [string]$dependencyId + ', which exists in the server directory but is not in the active mod list.')
                    $warnings++
                } else {
                    $findings.Add('[BLOCKER] ' + [string]$entry.Name + ' [' + $id + '] declares dependency ' + [string]$dependencyId + ', but no matching server folder is registered or detected.')
                    $blockers++
                }
            }
        }
    }
    try {
        $currentFolders = @($script:Config.ActiveMods | ForEach-Object { [string]$_.Folder })
        $resolvedFolders = @(Resolve-ManagedModLoadOrder -Folders $currentFolders | ForEach-Object { ([string]$_).TrimStart('@') })
        if (($currentFolders -join ';') -ne ($resolvedFolders -join ';')) {
            $findings.Add('[WARNING] Current managed mod order does not satisfy the dependency graph. The next managed launcher rebuild will reorder dependencies before dependents.')
            $warnings++
        } else {
            $findings.Add('[PASSED] Active launcher order satisfies all declared dependencies and the enforced COT -> CF prerequisite.')
        }
    } catch {
        $findings.Add('[BLOCKER] Dependency/load-order validation failed: ' + $_.Exception.Message)
        $blockers++
    }
    if ($findings.Count -eq 0) { $findings.Add('[PASSED] No missing dependencies were found in the registered mods metadata.') }
    $stamp = Get-Date -Format 'yyyyMMdd_HHmmss'
    $report = Join-Path $script:ReportsDir ('Mod_Dependency_Audit_' + $stamp + '.txt')
    $header = @(
        'DAYZ ULTIMATE MANAGER - MOD DEPENDENCY AUDIT',
        'Created: ' + (Get-Date).ToString('yyyy-MM-dd HH:mm:ss'),
        'Scope: registered mods, numeric dependencies in meta.cpp, and enforced COT -> CF prerequisite.',
        'This audit does not inspect undeclared script dependencies or prove in-game compatibility.',
        'Registered mods: ' + @($script:Config.ActiveMods).Count,
        'Blockers: ' + $blockers,
        'Warnings: ' + $warnings,
        ''
    )
    @($header + @($findings)) | Set-Content -LiteralPath $report -Encoding UTF8
    $result = if ($blockers -gt 0) { 'Findings' } else { 'Completed' }
    Write-History -Action 'Mod dependency audit' -Result $result -Details ('Blockers=' + $blockers + '; Warnings=' + $warnings + '; Report=' + $report)
    $shown = @($findings | Select-Object -First 18)
    $message = ($header -join [Environment]::NewLine) + [Environment]::NewLine + ($shown -join [Environment]::NewLine)
    if ($findings.Count -gt $shown.Count) { $message += [Environment]::NewLine + '... See the full report: ' + $report }
    $icon = if ($blockers -gt 0) { [System.Windows.MessageBoxImage]::Warning } else { [System.Windows.MessageBoxImage]::Information }
    [System.Windows.MessageBox]::Show($message, 'Mod Dependency Intelligence', [System.Windows.MessageBoxButton]::OK, $icon) | Out-Null
    Add-UiLog ('Dependency audit complete. Blockers: ' + $blockers + '; warnings: ' + $warnings) $(if ($blockers -gt 0) { 'WARN' } else { 'SUCCESS' })
}

function Get-SelectedModDependencyImpact {
    param([string[]]$TargetIds)
    $records = [System.Collections.Generic.List[object]]::new()
    foreach ($group in @(
        [pscustomobject]@{ Items=@($script:Config.ActiveMods); IsActive=$true },
        [pscustomobject]@{ Items=@($script:Config.DisabledMods); IsActive=$false }
    )) {
        foreach ($entry in @($group.Items)) {
            if ($null -eq $entry) { continue }
            $id = [string]$entry.Id
            $folder = [string]$entry.Folder
            $folderSafe = -not [string]::IsNullOrWhiteSpace($folder) -and $folder -notmatch '[\\/]' -and $folder -notin @('.', '..')
            $path = if ($folderSafe) { Join-Path $script:Config.ServerPath $folder } else { '' }
            $info = $null
            if ($path -and (Test-Path -LiteralPath $path -PathType Container)) {
                try { $info = Get-ModInfo -ModPath $path } catch { $info = $null }
            }
            $displayName = if ($info -and -not [string]::IsNullOrWhiteSpace([string]$info.Name)) { [string]$info.Name } else { [string]$entry.Name }
            $records.Add([pscustomobject]@{
                Id = $id
                Name = $displayName
                Folder = $folder
                IsActive = [bool]$group.IsActive
                Dependencies = $(if ($info) { @(Get-DeclaredModDependencies -ModId $id -MetadataDependencies @($info.Dependencies)) } else { @() })
                MetadataAvailable = [bool]($info -and $info.MetaExists)
            })
        }
    }
    return (Get-DayZUMModDependencyImpact -ModRecords $records.ToArray() -TargetIds $TargetIds)
}

function Format-ModRemovalImpact {
    param($Impact)
    $lines = New-Object System.Collections.Generic.List[string]
    $lines.Add('MOD RELATIONSHIP CHECK')
    $lines.Add('')
    foreach ($target in @($Impact.Targets)) {
        $lines.Add(('SELECTED: {0} [{1}]' -f $target.Name, $target.Id))
        if (-not $target.MetadataAvailable) {
            $lines.Add('  Dependency metadata: NOT VERIFIED (meta.cpp is missing or unreadable).')
        }
        $required = @($Impact.RequiredDependencies | Where-Object { [string]$_.ModId -eq [string]$target.Id })
        if (-not $target.MetadataAvailable) {
            $lines.Add('  Requires: UNKNOWN — dependency information could not be read.')
        } elseif ($required.Count -eq 0) {
            $lines.Add('  Requires: no numeric dependencies declared in readable meta.cpp.')
        } else {
            foreach ($dependency in $required) {
                if ($dependency.IsRegistered) {
                    $dependencyState = if ($dependency.IsActive) { 'active' } else { 'temporarily disabled' }
                    $lines.Add(('  Requires: {0} [{1}] ({2})' -f $dependency.DependencyName, $dependency.DependencyId, $dependencyState))
                } else {
                    $detectedFolders = @(Get-ServerFoldersForWorkshopId -WorkshopId ([string]$dependency.DependencyId))
                    if ($detectedFolders.Count -gt 0) {
                        $folderNames = @($detectedFolders | ForEach-Object { [string]$_.Name }) -join ', '
                        $lines.Add(('  Requires: Workshop ID {0} (server folder detected: {1}; not registered in this manager).' -f $dependency.DependencyId, $folderNames))
                    } else {
                        $lines.Add(('  Requires: Workshop ID {0} (not registered and no matching server folder was detected).' -f $dependency.DependencyId))
                    }
                }
            }
        }
        $usedBy = @($Impact.ActiveDependents | Where-Object { [string]$_.RequiresId -eq [string]$target.Id })
        $pausedBy = @($Impact.PausedDependents | Where-Object { [string]$_.RequiresId -eq [string]$target.Id })
        if ($usedBy.Count -eq 0 -and $pausedBy.Count -eq 0) {
            if ($Impact.UnknownActiveMods.Count -gt 0) { $lines.Add('  Used by: UNKNOWN for one or more active mods with unreadable dependency metadata; the operation will be blocked.') }
            else { $lines.Add('  Used by: no other registered mod declares this dependency.') }
        } else {
            foreach ($dependent in $usedBy) {
                $lines.Add(('  USED BY [ACTIVE]: {0} [{1}] — this mod requires the selected mod.' -f $dependent.DependentName, $dependent.DependentId))
            }
            foreach ($dependent in $pausedBy) {
                $lines.Add(('  USED BY [PAUSED]: {0} [{1}] — currently disabled; it will need this mod when re-enabled.' -f $dependent.DependentName, $dependent.DependentId))
            }
        }
        $lines.Add('')
    }
    if ($Impact.UnknownActiveMods.Count -gt 0) {
        $lines.Add('')
        $lines.Add('DEPENDENCY CHECK INCOMPLETE — EXPLICIT APPROVAL REQUIRED')
        foreach ($unknown in @($Impact.UnknownActiveMods)) {
            $lines.Add(('  {0} [{1}] — active, but meta.cpp is missing or unreadable; its dependencies cannot be verified.' -f $unknown.Name, $unknown.Id))
        }
        $lines.Add('  Restore/verify these files where possible. If you continue, you must explicitly accept the unknown dependency risk.')
    }
    if ($Impact.MissingTargetIds.Count -gt 0) {
        $lines.Add('Could not find selected IDs in the current mod registration: ' + (@($Impact.MissingTargetIds) -join ', '))
    }
    $lines.Add('KEY PROTECTION')
    $globalKeys = Join-Path $script:Config.ServerPath 'keys'
    if (Test-Path -LiteralPath $globalKeys -PathType Container) {
        $lines.Add('  The server-wide keys folder will not be touched by this operation.')
    } else {
        $lines.Add('  No server-wide keys folder was found. Any mod-local Keys files stay inside the verified Recovery Vault copy on uninstall.')
    }
    $lines.Add('  Steam Workshop subscription and cache are separate and will not be removed.')
    $lines.Add('')
    $lines.Add('LIMIT')
    $lines.Add('  This check reads numeric dependencies declared in registered mods meta.cpp files only. Undeclared script/runtime dependencies cannot be proven here.')
    return ($lines -join [Environment]::NewLine)
}

function Remove-AllManagedMods {
    if ($script:ModAddActiveId -or $script:ModAddQueue.Count -gt 0 -or (Test-ActiveModAddTaskLock)) { throw 'Wait until all queued mod additions have finished before uninstalling all mods.' }
    if ($script:AIReviewActive -or (Test-HybridAIReviewLock)) { throw 'Wait until the Hybrid AI review has finished before changing the mod loadout.' }
    if ((Get-ServerProcess).Count -gt 0) { throw 'Stop the DayZ server before uninstalling all managed mods.' }
    Sync-ConfigFromDisk | Out-Null
    $registeredCount = @(@($script:Config.ActiveMods) + @($script:Config.DisabledMods)).Count
    if ($registeredCount -eq 0) {
        [System.Windows.MessageBox]::Show('There are no registered active or paused mods to uninstall.','Uninstall All Mods',[System.Windows.MessageBoxButton]::OK,[System.Windows.MessageBoxImage]::Information) | Out-Null
        return
    }
    # Clear search so the DataGrid exposes the complete managed inventory, not just filtered rows.
    if ($script:Controls.ModsSearchBox) { $script:Controls.ModsSearchBox.Clear() }
    Apply-ManagedModFilter
    $script:Controls.ModsGrid.SelectedItems.Clear()
    foreach ($row in @($script:Controls.ModsGrid.Items)) {
        if ($null -ne $row -and [string]$row.WorkshopID -match '^\d{6,}$') { [void]$script:Controls.ModsGrid.SelectedItems.Add($row) }
    }
    $selectedCount = $script:Controls.ModsGrid.SelectedItems.Count
    if ($selectedCount -ne $registeredCount) {
        $script:Controls.ModsGrid.SelectedItems.Clear()
        throw ('Safety stop: the manager could select only ' + $selectedCount + ' of ' + $registeredCount + ' registered mods. Refresh the mod list and try again; nothing was removed.')
    }
    Add-UiLog ('UNINSTALL ALL requested for ' + $registeredCount + ' registered mods. Running the standard dependency and Recovery Vault safety workflow.') 'WARN'
    Remove-SelectedManagedMods -Mode Uninstall
    Refresh-ManagedMods
    Refresh-Dashboard
}

function Remove-SelectedManagedMods {
    param([ValidateSet('Disable','Uninstall')][string]$Mode = 'Uninstall')
    if ($script:ModAddActiveId -or $script:ModAddQueue.Count -gt 0 -or (Test-ActiveModAddTaskLock)) { throw 'Wait until all queued mod additions have finished before disabling or uninstalling mods.' }
    if ($script:AIReviewActive -or (Test-HybridAIReviewLock)) { throw 'Wait until the Hybrid AI review has finished before changing the mod loadout.' }
    if ((Get-ServerProcess).Count -gt 0) { throw 'Stop the DayZ server before changing the active mod loadout.' }
    Sync-ConfigFromDisk | Out-Null
    $selectedRows = @($script:Controls.ModsGrid.SelectedItems)
    if ($selectedRows.Count -eq 0 -and $null -ne $script:Controls.ModsGrid.SelectedItem) { $selectedRows = @($script:Controls.ModsGrid.SelectedItem) }
    if ($selectedRows.Count -eq 0) { throw 'Select one or more registered mods from the list first.' }
    $selectedIds = @($selectedRows | ForEach-Object { [string]$_.WorkshopID } | Select-Object -Unique)
    if ($selectedIds.Count -eq 0) { throw 'The selected rows do not contain valid Workshop IDs.' }
    foreach ($id in $selectedIds) {
        if ($id -notmatch '^\d{6,}$') { throw ('Invalid Workshop ID selected for mod operation: ' + $id) }
    }
    if ($Mode -eq 'Disable') {
        if (@($selectedRows | Where-Object { [string]$_.State -ne 'Active' }).Count -gt 0) { throw 'Temporary disable applies only to active mods. Use ENABLE DISABLED MODS to restore paused entries, or UNINSTALL to remove one.' }
        $entries = @($script:Config.ActiveMods | Where-Object { $selectedIds -contains [string]$_.Id })
    } else {
        $allRegisteredMods = @($script:Config.ActiveMods) + @($script:Config.DisabledMods)
        $entries = @($allRegisteredMods | Where-Object { $selectedIds -contains [string]$_.Id })
    }
    if ($entries.Count -ne $selectedIds.Count) { throw 'The selected mod list changed, contains duplicate registrations, or includes an unregistered item. Refresh the list and try again.' }

    $impact = Get-SelectedModDependencyImpact -TargetIds $selectedIds
    $impactText = Format-ModRemovalImpact -Impact $impact
    $impactIcon = if ($impact.ActiveDependents.Count -gt 0 -or $impact.UnknownActiveMods.Count -gt 0 -or $impact.MissingTargetIds.Count -gt 0) { [System.Windows.MessageBoxImage]::Warning } else { [System.Windows.MessageBoxImage]::Information }
    [System.Windows.MessageBox]::Show($impactText, 'Mod Relationship & Safety Preview', [System.Windows.MessageBoxButton]::OK, $impactIcon) | Out-Null

    if ($impact.MissingTargetIds.Count -gt 0) {
        Add-UiLog 'Mod operation blocked because the selected registration changed during the dependency review.' 'WARN'
        return
    }
    if ($impact.ActiveDependents.Count -gt 0) {
        Add-UiLog ('Mod operation blocked: ' + $impact.ActiveDependents.Count + ' active dependency relationship(s) still use the selected mod(s).') 'WARN'
        [System.Windows.MessageBox]::Show('This operation is blocked to protect other active mods. The preview identifies each mod that still requires the selection. Select the complete dependent group, or keep the required mod enabled.','Dependency Protection',[System.Windows.MessageBoxButton]::OK,[System.Windows.MessageBoxImage]::Warning) | Out-Null
        return
    }
    if ($impact.UnknownActiveMods.Count -gt 0) {
        $unknownNames = @($impact.UnknownActiveMods | ForEach-Object { [string]$_.Name + ' [' + [string]$_.Id + ']' })
        Add-UiLog ('Dependency metadata is incomplete for ' + $impact.UnknownActiveMods.Count + ' active mod(s); asking for explicit approval before continuing.') 'WARN'
        $unknownPrompt = "DEPENDENCY CHECK INCOMPLETE`n`nThe following active mod(s) have missing or unreadable meta.cpp files:`n" + ($unknownNames -join "`n") + "`n`nThe manager cannot prove whether they depend on the selected mod. Continuing may make the server loadout fail. No mod files will be removed unless you explicitly approve this risk. A verified Recovery Vault copy will still be required.`n`nDo you want to continue?"
        $unknownChoice = [System.Windows.MessageBox]::Show($unknownPrompt, 'Explicit Approval Required', [System.Windows.MessageBoxButton]::YesNo, [System.Windows.MessageBoxImage]::Warning)
        if ($unknownChoice -ne [System.Windows.MessageBoxResult]::Yes) {
            Add-UiLog 'Mod uninstall cancelled because dependency metadata could not be verified.' 'INFO'
            return
        }
        Add-UiLog 'User explicitly approved proceeding despite incomplete dependency metadata.' 'WARN'
    }

    $names = @($entries | ForEach-Object { [string]$_.Name + ' [' + [string]$_.Id + ']' })
    if ($Mode -eq 'Disable') {
        $summary = "TEMPORARY DISABLE`n`n" + ($names -join "`n") + "`n`nThe selected mods will be removed from the active launch list. Their server folders and files will remain untouched. A settings snapshot will be created first. The server must remain stopped. Continue?"
        $title = 'Confirm Temporary Mod Disable'
        $actionName = 'Disable selected mods'
        $removeServerFolders = $false
    } else {
        $summary = "UNINSTALL FROM SERVER`n`n" + ($names -join "`n") + "`n`nA verified copy of each server mod folder will be stored in the Recovery Vault before the live server copy is removed. The server-wide keys folder is not touched. Steam Workshop subscriptions and cache remain unchanged. A settings snapshot will be created first. The server must remain stopped. Continue?"
        $title = 'Confirm Mod Uninstall'
        $actionName = 'Uninstall selected mods'
        $removeServerFolders = $true
    }
    $choice = [System.Windows.MessageBox]::Show($summary, $title, [System.Windows.MessageBoxButton]::YesNo, [System.Windows.MessageBoxImage]::Warning)
    if ($choice -ne [System.Windows.MessageBoxResult]::Yes) { Add-UiLog ('Mod operation cancelled: ' + $Mode) 'INFO'; return }

    $serverRoot = [IO.Path]::GetFullPath([string]$script:Config.ServerPath).TrimEnd([char[]]@('\','/'))
    $targets = [System.Collections.Generic.List[object]]::new()
    foreach ($entry in $entries) {
        $folder = [string]$entry.Folder
        if ([string]::IsNullOrWhiteSpace($folder) -or $folder -match '[\\/]' -or $folder -in @('.', '..')) { throw ('Unsafe server folder entry for mod ' + [string]$entry.Id + ': ' + $folder) }
        $path = [IO.Path]::GetFullPath((Join-Path $serverRoot $folder))
        $parent = [IO.Path]::GetDirectoryName($path).TrimEnd([char[]]@('\','/'))
        if (-not [string]::Equals($parent, $serverRoot, [StringComparison]::OrdinalIgnoreCase)) { throw ('The mod folder is not a direct child of the configured server directory: ' + $path) }
        $exists = Test-Path -LiteralPath $path -PathType Container
        if ($exists) {
            $item = Get-Item -LiteralPath $path -Force
            if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw ('The selected mod folder is a reparse point and will not be removed: ' + $path) }
            $info = Get-ModInfo -ModPath $path
            if ($info.MetaExists -and -not [string]::IsNullOrWhiteSpace([string]$info.PublishedId) -and [string]$info.PublishedId -ne [string]$entry.Id) {
                throw ('Mod identity mismatch. The folder is registered as ' + [string]$entry.Id + ' but meta.cpp declares ' + [string]$info.PublishedId + '. No change was made.')
            }
            $tree = @(Get-ChildItem -LiteralPath $path -Force -Recurse -ErrorAction Stop)
            $reparse = @($tree | Where-Object { ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0 })
            if ($reparse.Count -gt 0) { throw ('The selected mod folder contains a junction/symlink and will not be removed: ' + $reparse[0].FullName) }
        }
        $originalState = if (@($script:Config.DisabledMods | Where-Object { [string]$_.Id -eq [string]$entry.Id }).Count -gt 0) { 'Paused' } else { 'Active' }
        $targets.Add([pscustomobject]@{ Id=[string]$entry.Id; Name=[string]$entry.Name; Folder=$folder; Path=$path; State=$originalState; Exists=[bool]$exists; MetadataVerified=[bool]($info -and $info.MetaExists) })
        if ($exists -and -not ($info -and $info.MetaExists)) { Add-UiLog ('meta.cpp could not be verified for ' + [string]$entry.Name + '; removal remains limited to its exact registered folder and a verified Recovery Vault copy.') 'WARN' }
    }

    $preChangeBackup = New-PreChangeBackup -Reason 'BeforeModRemoval'
    $stamp = Get-Date -Format 'yyyyMMdd_HHmmss'
    $vaultRoot = Join-Path (Join-Path $script:BackupsDir 'RemovedMods') ('Removal_' + $stamp)
    $folderBackups = [System.Collections.Generic.List[object]]::new()
    $configBackup = Join-Path $preChangeBackup 'manager.config.json'
    $launcherBackup = Join-Path $preChangeBackup 'Start_DayZ_Managed_Server.bat'
    $launcherExisted = Test-Path -LiteralPath $launcherBackup -PathType Leaf
    try {
        if ($removeServerFolders) {
            New-Item -ItemType Directory -Path $vaultRoot -Force | Out-Null
            foreach ($target in $targets) {
                if (-not $target.Exists) { continue }
                $destination = Join-Path $vaultRoot $target.Folder
                if (Test-Path -LiteralPath $destination) { throw ('A recovery folder already exists; refusing to overwrite it: ' + $destination) }
                Copy-DirectoryContentsSafe -Source $target.Path -Destination $destination
                $verification = Compare-WorkshopAndServerFolder -SourcePath $target.Path -ServerPath $destination
                if (-not $verification.Success) {
                    Remove-Item -LiteralPath $destination -Recurse -Force -ErrorAction SilentlyContinue
                    throw ('Recovery copy verification failed for ' + $target.Name + ': ' + $verification.Message + '. The live folder has not been removed.')
                }
                $fileManifest = @(Get-FolderHashManifest -Path $destination)
                if ($fileManifest.Count -ne $verification.SourceFileCount) {
                    Remove-Item -LiteralPath $destination -Recurse -Force -ErrorAction SilentlyContinue
                    throw ('Recovery SHA-256 inventory count did not match the verified source for ' + $target.Name + '. The live folder has not been removed.')
                }
                $folderBackups.Add([pscustomobject]@{ Id=$target.Id; Name=$target.Name; Folder=$target.Folder; State=$target.State; LivePath=$target.Path; RecoveryPath=$destination; FileCount=$verification.SourceFileCount; Files=@($fileManifest) })
            }
            foreach ($saved in $folderBackups) {
                $removed = $false
                $lastRemovalError = ''
                for ($attempt = 1; $attempt -le 3 -and -not $removed; $attempt++) {
                    try {
                        foreach ($file in @(Get-ChildItem -LiteralPath $saved.LivePath -File -Recurse -Force -ErrorAction Stop)) {
                            if (($file.Attributes -band [IO.FileAttributes]::ReadOnly) -ne 0) { $file.Attributes = ($file.Attributes -band (-bnot [IO.FileAttributes]::ReadOnly)) }
                        }
                        Remove-Item -LiteralPath $saved.LivePath -Recurse -Force -ErrorAction Stop
                        $removed = -not (Test-Path -LiteralPath $saved.LivePath)
                        if (-not $removed) { throw 'The folder still exists after the removal attempt.' }
                    } catch {
                        $lastRemovalError = $_.Exception.Message
                        if ($attempt -lt 3) { Start-Sleep -Milliseconds (150 * $attempt) }
                    }
                }
                if (-not $removed) { throw ('Could not remove the verified mod folder after 3 attempts: ' + $saved.LivePath + ' | ' + $lastRemovalError) }
            }
        }

        if ($Mode -eq 'Disable') {
            $disabledNow = @($entries | ForEach-Object {
                [pscustomobject]@{ Id=[string]$_.Id; Name=[string]$_.Name; Folder=[string]$_.Folder; Added=[string]$_.Added; DisabledAt=(Get-Date).ToString('yyyy-MM-dd HH:mm:ss') }
            })
            $existingDisabledIds = @($script:Config.DisabledMods | ForEach-Object { [string]$_.Id })
            foreach ($disabledEntry in $disabledNow) {
                if ($existingDisabledIds -notcontains [string]$disabledEntry.Id) { $script:Config.DisabledMods = @($script:Config.DisabledMods) + @($disabledEntry) }
            }
        }
        $script:Config.ActiveMods = @($script:Config.ActiveMods | Where-Object { $selectedIds -notcontains [string]$_.Id })
        if ($Mode -eq 'Uninstall') {
            $script:Config.DisabledMods = @($script:Config.DisabledMods | Where-Object { $selectedIds -notcontains [string]$_.Id })
        }
        Save-Config -Object $script:Config
        $null = Write-ManagedLauncher -IgnoreExistingWorkshopIds $(if ($Mode -eq 'Uninstall') { $selectedIds } else { @() })

        if ($removeServerFolders) {
            $manifest = [pscustomobject]@{
                Product = 'DayZ Ultimate Manager'
                Operation = 'Mod removal to Recovery Vault'
                Created = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss')
                RemovedMods = @($folderBackups.ToArray())
                SharedServerKeysRetained = $true
                ConfigBackup = $configBackup
                PreChangeBackup = $preChangeBackup
            }
            $manifest | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $vaultRoot 'RemovalManifest.json') -Encoding UTF8
        }
        $recoveryText = if ($removeServerFolders) { $vaultRoot } else { 'Server folders retained' }
        Write-History -Action $actionName -Result 'Success' -Details ('Mods=' + ($names -join '; ') + '; RecoveryVault=' + $recoveryText + '; PreChangeBackup=' + $preChangeBackup)
        Refresh-ManagedMods
        Refresh-LaunchPreview
        Refresh-Backups
        if ($removeServerFolders) { Add-UiLog ('Uninstalled selected server mod folders and preserved verified recovery copies: ' + $vaultRoot) 'SUCCESS' }
        else { Add-UiLog 'Temporarily disabled selected mods. Their server folders and files were retained.' 'SUCCESS' }
    } catch {
        $failure = $_.Exception.Message
        $rollbackIssues = New-Object System.Collections.Generic.List[string]
        foreach ($saved in $folderBackups) {
            try {
                if (Test-Path -LiteralPath $saved.LivePath -PathType Container) { Remove-Item -LiteralPath $saved.LivePath -Recurse -Force -ErrorAction Stop }
                if (Test-Path -LiteralPath $saved.RecoveryPath -PathType Container) {
                    $restoreParent = Split-Path -Parent $saved.LivePath
                    if (-not (Test-Path -LiteralPath $restoreParent -PathType Container)) { New-Item -ItemType Directory -Path $restoreParent -Force | Out-Null }
                    Copy-DirectoryContentsSafe -Source $saved.RecoveryPath -Destination $saved.LivePath
                }
            } catch { $rollbackIssues.Add('Could not restore ' + $saved.Folder + ': ' + $_.Exception.Message) }
        }
        try {
            if (Test-Path -LiteralPath $configBackup -PathType Leaf) { Copy-Item -LiteralPath $configBackup -Destination $script:ConfigFile -Force -ErrorAction Stop }
            if ($launcherExisted) { Copy-Item -LiteralPath $launcherBackup -Destination $script:LauncherFile -Force -ErrorAction Stop }
            elseif (Test-Path -LiteralPath $script:LauncherFile -PathType Leaf) { Remove-Item -LiteralPath $script:LauncherFile -Force -ErrorAction Stop }
            $script:Config = Load-Config
        } catch { $rollbackIssues.Add('Configuration/launcher rollback failed: ' + $_.Exception.Message) }
        $rollbackResult = if ($rollbackIssues.Count -eq 0) { 'Recovered' } else { 'Needs review' }
        Write-History -Action 'Mod removal rollback' -Result $rollbackResult -Details ($failure + ' | ' + ($rollbackIssues -join ' | '))
        if ($rollbackIssues.Count -gt 0) { throw ('Mod operation failed: ' + $failure + '. Recovery needs attention: ' + ($rollbackIssues -join ' | ') + '. Keep the recovery and pre-change backup folders.') }
        throw ('Mod operation failed and the previous registration/folders were restored: ' + $failure)
    }
}

function Set-CircularGauge {
    param(
        [string]$PathName,
        [string]$ValueName,
        [string]$CaptionName,
        [double]$Percent,
        [string]$Caption,
        [switch]$HigherIsWorse
    )
    $path = $script:Controls[$PathName]
    $valueText = $script:Controls[$ValueName]
    $captionText = $script:Controls[$CaptionName]
    if ($null -eq $path -or $null -eq $valueText -or $null -eq $captionText) { return }
    $captionText.Text = $Caption
    if ($Percent -lt 0) {
        $path.Data = $null
        $valueText.Text = '—'
        $path.Stroke = [System.Windows.Media.Brushes]::Gray
        return
    }
    $clamped = [Math]::Max(0.0,[Math]::Min(100.0,$Percent))
    $drawPercent = if ($clamped -ge 99.9) { 99.8 } else { $clamped }
    if ($drawPercent -le 0) {
        $path.Data = $null
    } else {
        $center = 44.0; $radius = 38.0
        $startX = $center; $startY = $center - $radius
        $angle = (-90.0 + (3.6 * $drawPercent)) * [Math]::PI / 180.0
        $endX = $center + ($radius * [Math]::Cos($angle))
        $endY = $center + ($radius * [Math]::Sin($angle))
        $largeArc = if ($drawPercent -gt 50.0) { 1 } else { 0 }
        $culture = [System.Globalization.CultureInfo]::InvariantCulture
        $geometryText = 'M {0},{1} A {2},{2} 0 {3},1 {4},{5}' -f $startX.ToString('0.###',$culture),$startY.ToString('0.###',$culture),$radius,$largeArc,$endX.ToString('0.###',$culture),$endY.ToString('0.###',$culture)
        $path.Data = [System.Windows.Media.Geometry]::Parse($geometryText)
    }
    $color = '#53D7C7'
    if ($HigherIsWorse) {
        if ($clamped -ge 90) { $color = '#FF687A' }
        elseif ($clamped -ge 75) { $color = '#F2B85B' }
        else { $color = '#53D7C7' }
    }
    $path.Stroke = [System.Windows.Media.SolidColorBrush]::new([System.Windows.Media.ColorConverter]::ConvertFromString($color))
    $valueText.Text = [Math]::Round($clamped,0).ToString('0',$culture) + '%'
}

function Refresh-Dashboard {
    $serverCpuGauge = -1.0
    $server = @(Get-ServerProcess)
    if ($server.Count -gt 0) {
        $script:Controls.ServerStateText.Text = 'Running'
        $script:Controls.ServerStateText.Foreground = [System.Windows.Media.Brushes]::LightGreen
        $script:Controls.ServerPidText.Text = 'PROCESS ID  ' + (($server | ForEach-Object { $_.Id }) -join ', ')
        try {
            $primary = $server | Sort-Object StartTime | Select-Object -First 1
            $elapsed = (Get-Date) - $primary.StartTime
            $script:Controls.ServerUptimeText.Text = 'UPTIME  ' + $elapsed.ToString('d\d\  hh\:mm')
            $memoryGb = [math]::Round($primary.WorkingSet64 / 1GB, 2)
            $script:Controls.ServerMemoryText.Text = 'PROCESS RAM  ' + $memoryGb.ToString('0.00') + ' GB'
            $now = Get-Date
            $cpuNow = $primary.TotalProcessorTime.TotalSeconds
            $pidKey = [string]$primary.Id
            $sample = $script:CpuSamples[$pidKey]
            if ($null -ne $sample) {
                $seconds = ($now - $sample.Time).TotalSeconds
                if ($seconds -gt 0) { $cpuPct = [math]::Max(0, [math]::Min(100,[math]::Round((($cpuNow - $sample.Cpu) / $seconds / [Environment]::ProcessorCount) * 100, 1))); $serverCpuGauge = $cpuPct; $script:Controls.ServerCpuText.Text = 'PROCESS CPU  ' + $cpuPct.ToString('0.0') + '%'; if ($script:Controls.TopCpuText) { $script:Controls.TopCpuText.Text = 'CPU  ' + $cpuPct.ToString('0.0') + '%' } }
            } else { $script:Controls.ServerCpuText.Text = 'PROCESS CPU  sampling'; if ($script:Controls.TopCpuText) { $script:Controls.TopCpuText.Text = 'CPU  sampling' } }
            $script:CpuSamples[$pidKey] = [pscustomobject]@{ Time=$now; Cpu=$cpuNow }
        } catch { $script:Controls.ServerUptimeText.Text = 'UPTIME  —'; $script:Controls.ServerMemoryText.Text = 'PROCESS RAM  —'; $script:Controls.ServerCpuText.Text = 'PROCESS CPU  —'; if ($script:Controls.TopCpuText) { $script:Controls.TopCpuText.Text = 'CPU  —' } }
    } else {
        $script:Controls.ServerStateText.Text = 'Stopped'
        $script:Controls.ServerStateText.Foreground = [System.Windows.Media.Brushes]::Orange
        $script:Controls.ServerPidText.Text = 'SERVER PROCESS IS STOPPED'
        $script:Controls.ServerUptimeText.Text = 'UPTIME  —'
        $script:Controls.ServerMemoryText.Text = 'PROCESS RAM  —'
        $script:Controls.ServerCpuText.Text = 'PROCESS CPU  —'
        if ($script:Controls.TopCpuText) { $script:Controls.TopCpuText.Text = 'CPU  —' }
        $script:CpuSamples.Clear()
    }
    $nowTelemetry = Get-Date
    if ($null -eq $script:SystemTelemetryCache -or $nowTelemetry -ge $script:SystemTelemetryDue) {
        $memText = 'Unavailable'
        $pageText = 'Page file status unknown'
        $diskText = 'Unavailable'
        $ramPercent = -1.0
        $diskPercent = -1.0
        try {
            $os = Get-CimInstance Win32_OperatingSystem -ErrorAction Stop
            $total = [math]::Round($os.TotalVisibleMemorySize / 1MB, 1)
            $free = [math]::Round($os.FreePhysicalMemory / 1MB, 1)
            $used = [math]::Max(0, $total - $free)
            if ($total -gt 0) { $ramPercent = [Math]::Max(0,[Math]::Min(100,[Math]::Round(($used / $total) * 100,0))) }
            $memText = "$used / $total GB"
            $page = @(Get-CimInstance Win32_PageFileUsage -ErrorAction SilentlyContinue)
            if ($page.Count -gt 0) { $pageText = 'Page file active' } else { $pageText = 'No active page file detected' }
        } catch { }
        try {
            $driveRoot = [IO.Path]::GetPathRoot([string]$script:Config.ServerPath)
            $logical = Get-CimInstance Win32_LogicalDisk -Filter ("DeviceID='" + $driveRoot.TrimEnd('\') + "'") -ErrorAction Stop
            if ($logical) { $diskText = [math]::Round($logical.FreeSpace / 1GB, 1).ToString() + ' GB free'; if ([double]$logical.Size -gt 0) { $diskPercent = [Math]::Max(0,[Math]::Min(100,[Math]::Round(((1.0 - ([double]$logical.FreeSpace / [double]$logical.Size)) * 100),0))) } }
        } catch { }
        $script:SystemTelemetryCache = [pscustomobject]@{ Ram=$memText; PageFile=$pageText; Disk=$diskText; RamPercent=$ramPercent; DiskPercent=$diskPercent }
        $script:SystemTelemetryDue = $nowTelemetry.AddSeconds(10)
    }
    $script:Controls.RamText.Text = [string]$script:SystemTelemetryCache.Ram
    if ($script:Controls.TopRamText) { $script:Controls.TopRamText.Text = 'RAM  ' + [string]$script:SystemTelemetryCache.Ram }
    if ($script:Controls.TopDiskText) { $script:Controls.TopDiskText.Text = 'DISK  ' + [string]$script:SystemTelemetryCache.Disk }
    $script:Controls.PageFileText.Text = [string]$script:SystemTelemetryCache.PageFile
    $script:Controls.DiskText.Text = [string]$script:SystemTelemetryCache.Disk
    $activeModCount = @($script:Config.ActiveMods).Count
    $pausedModCount = @($script:Config.DisabledMods).Count
    $script:Controls.ModCountText.Text = ('{0} active · {1} paused' -f $activeModCount, $pausedModCount)
    if ($script:Controls.RightServerStatusText) { $script:Controls.RightServerStatusText.Text = if ($server.Count -gt 0) { 'RUNNING' } else { 'OFFLINE' } }
    if ($script:Controls.RightModCountText) { $script:Controls.RightModCountText.Text = ('{0} ACTIVE · {1} PAUSED' -f $activeModCount, $pausedModCount) }
    if ($script:Controls.RightMemoryText) { $script:Controls.RightMemoryText.Text = 'MEMORY  ' + [string]$script:Controls.RamText.Text }
    $script:Controls.PortText.Text = 'PORT  ' + [string]$script:Config.Port
    Set-CircularGauge -PathName 'GaugeServerArc' -ValueName 'GaugeServerValue' -CaptionName 'GaugeServerCaption' -Percent ([double]$script:ModHealthPercent) -Caption ([string]$script:ModHealthCaption) -HigherIsWorse:$false
    Set-CircularGauge -PathName 'GaugeCpuArc' -ValueName 'GaugeCpuValue' -CaptionName 'GaugeCpuCaption' -Percent $serverCpuGauge -Caption $(if ($serverCpuGauge -ge 0) { 'SERVER PROCESS' } else { 'NO SAMPLE' }) -HigherIsWorse
    $ramGauge = if ($script:SystemTelemetryCache.PSObject.Properties.Name -contains 'RamPercent') { [double]$script:SystemTelemetryCache.RamPercent } else { -1.0 }
    $diskGauge = if ($script:SystemTelemetryCache.PSObject.Properties.Name -contains 'DiskPercent') { [double]$script:SystemTelemetryCache.DiskPercent } else { -1.0 }
    Set-CircularGauge -PathName 'GaugeRamArc' -ValueName 'GaugeRamValue' -CaptionName 'GaugeRamCaption' -Percent $ramGauge -Caption $(if ($ramGauge -ge 0) { 'USED MEMORY' } else { 'UNAVAILABLE' }) -HigherIsWorse
    Set-CircularGauge -PathName 'GaugeDiskArc' -ValueName 'GaugeDiskValue' -CaptionName 'GaugeDiskCaption' -Percent $diskGauge -Caption $(if ($diskGauge -ge 0) { 'USED SPACE' } else { 'UNAVAILABLE' }) -HigherIsWorse
    try {
        $latest = @(Get-LatestRpts | Select-Object -First 1)
        if ($latest.Count -gt 0) { $script:Controls.LatestRptText.Text = $latest[0].LastWriteTime.ToString('MM-dd HH:mm') } else { $script:Controls.LatestRptText.Text = 'Not found' }
    } catch { $script:Controls.LatestRptText.Text = 'Unavailable' }
}

function Get-LaunchPreview {
    Sync-ConfigFromDisk | Out-Null
    $mods = @($script:Config.ActiveMods | ForEach-Object {
        $folder = [string]$_.Folder
        if ($folder.StartsWith('@')) { $folder } else { '@' + $folder }
    })
    $launchArgs = @(
        ('-config=' + [string]$script:Config.ServerConfig),
        ('-port=' + [string]$script:Config.Port),
        ('-profiles=' + [string]$script:Config.ProfilesPath),
        '-dologs', '-adminlog', '-netlog', '-freezecheck'
    )
    $command = 'DayZServer_x64.exe ' + ($launchArgs -join ' ')
    if ($mods.Count -gt 0) { $command += ' "-mod=' + ($mods -join ';') + '"' }
    return ('cd /d "' + [string]$script:Config.ServerPath + '"' + [Environment]::NewLine + $command)
}

function Refresh-LaunchPreview {
    if ($script:Controls.LaunchPreviewBox) {
        try { $script:Controls.LaunchPreviewBox.Text = Get-LaunchPreview }
        catch { $script:Controls.LaunchPreviewBox.Text = 'Launch preview unavailable: ' + $_.Exception.Message }
    }
}

function Get-SystemHealthSnapshot {
    Sync-ConfigFromDisk | Out-Null
    $items = [System.Collections.Generic.List[object]]::new()
    $add = {
        param([string]$Severity, [string]$Check, [string]$Detail)
        $items.Add([pscustomobject]@{ Severity=$Severity; Check=$Check; Detail=$Detail })
    }

    $server = [string]$script:Config.ServerPath
    $serverExe = Join-Path $server 'DayZServer_x64.exe'
    $cfgPath = Join-Path $server ([string]$script:Config.ServerConfig)
    $profilesPath = if ([IO.Path]::IsPathRooted([string]$script:Config.ProfilesPath)) { [string]$script:Config.ProfilesPath } else { Join-Path $server ([string]$script:Config.ProfilesPath) }
    $workshop = [string]$script:Config.WorkshopPath
    $client = [string]$script:Config.DayZClientPath

    if (Test-Path -LiteralPath $server -PathType Container) { & $add 'PASSED' 'Server directory' $server }
    else { & $add 'BLOCKER' 'Server directory' ('Directory not found: ' + $server) }
    if (Test-Path -LiteralPath $serverExe -PathType Leaf) { & $add 'PASSED' 'Dedicated server binary' 'DayZServer_x64.exe is present.' }
    else { & $add 'BLOCKER' 'Dedicated server binary' ('Missing: ' + $serverExe) }
    if (Test-Path -LiteralPath $cfgPath -PathType Leaf) { & $add 'PASSED' 'Server configuration' ([string]$script:Config.ServerConfig + ' is present.') }
    else { & $add 'BLOCKER' 'Server configuration' ('Missing: ' + $cfgPath) }
    if (Test-Path -LiteralPath $workshop -PathType Container) { & $add 'PASSED' 'Workshop content path' 'DayZ Workshop content folder is accessible.' }
    else { & $add 'WARNING' 'Workshop content path' ('Not found: ' + $workshop) }
    if (Test-Path -LiteralPath $client -PathType Container) {
        $steamDllCandidates = @((Join-Path $client 'steam_api64.dll'), (Join-Path $client 'bin\steam_api64.dll'))
        $steamDll = $steamDllCandidates | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
        if ($steamDll) { & $add 'PASSED' 'Steamworks bridge dependency' 'steam_api64.dll is present in the configured DayZ client folder.' }
        else { & $add 'WARNING' 'Steamworks bridge dependency' 'DayZ client folder exists, but steam_api64.dll was not found.' }
    } else { & $add 'WARNING' 'DayZ client path' ('Not found: ' + $client) }
    if (Test-Path -LiteralPath $profilesPath -PathType Container) { & $add 'PASSED' 'Profiles directory' $profilesPath }
    else { & $add 'INFO' 'Profiles directory' 'The configured profiles directory will be created by the server when required, if its path is valid.' }

    $missingMods = @()
    $metadataIssues = @()
    foreach ($mod in @($script:Config.ActiveMods)) {
        $folder = [string]$mod.Folder
        $path = Join-Path $server $folder
        if (-not (Test-Path -LiteralPath $path -PathType Container)) { $missingMods += ($folder + ' [' + [string]$mod.Id + ']'); continue }
        try {
            $metaPath = Join-Path $path 'meta.cpp'
            if (Test-Path -LiteralPath $metaPath -PathType Leaf) {
                $metaText = Get-Content -LiteralPath $metaPath -Raw -ErrorAction Stop
                $published = Get-TextValue -Text $metaText -Pattern '(?is)\bpublishedid\s*=\s*"?(\d+)' -Fallback ''
                if ($published -and $published -ne [string]$mod.Id) { $metadataIssues += ($folder + ': expected ' + [string]$mod.Id + ', found ' + $published) }
            } else { $metadataIssues += ($folder + ': meta.cpp not present for quick metadata check') }
        } catch { $metadataIssues += ($folder + ': metadata could not be read') }
    }
    if ($missingMods.Count -eq 0) { & $add 'PASSED' 'Registered mod folders' ((@($script:Config.ActiveMods).Count).ToString() + ' registered folder(s) are present.') }
    else { & $add 'BLOCKER' 'Registered mod folders' ('Missing: ' + ($missingMods -join '; ')) }
    if ($metadataIssues.Count -eq 0) { & $add 'PASSED' 'Mod identity metadata' 'Quick metadata check found no mismatched published IDs.' }
    else { & $add 'WARNING' 'Mod identity metadata' ($metadataIssues -join '; ') }

    $serverProcesses = @(Get-ServerProcess)
    if ($serverProcesses.Count -eq 0) { & $add 'INFO' 'Server process' 'Server is currently stopped.' }
    elseif ($serverProcesses.Count -eq 1) { & $add 'PASSED' 'Server process' ('One server process is running (PID ' + $serverProcesses[0].Id + ').') }
    else { & $add 'BLOCKER' 'Server process' ('Multiple server processes detected: ' + (($serverProcesses | ForEach-Object { $_.Id }) -join ', ')) }

    try {
        $os = Get-CimInstance Win32_OperatingSystem -ErrorAction Stop
        $freeGb = [math]::Round(($os.FreePhysicalMemory * 1KB) / 1GB, 1)
        if ($freeGb -lt 2) { & $add 'WARNING' 'Available physical memory' ($freeGb.ToString() + ' GB available; close other applications before a server launch.') }
        else { & $add 'PASSED' 'Available physical memory' ($freeGb.ToString() + ' GB currently available.') }
        $pageFiles = @(Get-CimInstance Win32_PageFileUsage -ErrorAction SilentlyContinue)
        if ($pageFiles.Count -gt 0) { & $add 'PASSED' 'Windows page file' 'Windows reports active page-file usage.' }
        else { & $add 'WARNING' 'Windows page file' 'No active page-file usage was reported by Windows.' }
    } catch { & $add 'INFO' 'System memory' 'Windows memory counters were unavailable for this check.' }

    try {
        $driveRoot = [IO.Path]::GetPathRoot($server)
        $drive = Get-CimInstance Win32_LogicalDisk -Filter ("DeviceID='" + $driveRoot.TrimEnd('\') + "'") -ErrorAction Stop
        if ($drive) {
            $freeDisk = [math]::Round($drive.FreeSpace / 1GB, 1)
            if ($freeDisk -lt 10) { & $add 'WARNING' 'Server drive space' ($freeDisk.ToString() + ' GB free; consider freeing space before large mod updates or backups.') }
            else { & $add 'PASSED' 'Server drive space' ($freeDisk.ToString() + ' GB free.') }
        }
    } catch { & $add 'INFO' 'Server drive space' 'Drive capacity could not be read.' }

    if (Get-Process -Name 'steam' -ErrorAction SilentlyContinue) { & $add 'PASSED' 'Steam client' 'Steam is running; Workshop subscription scans can be attempted.' }
    else { & $add 'INFO' 'Steam client' 'Steam is closed. This is only required for live Workshop scans, not local server monitoring.' }

    $rpt = @(Get-LatestRpts | Select-Object -First 1)
    if ($rpt.Count -gt 0) { & $add 'PASSED' 'Latest RPT log' ($rpt[0].Name + ' · ' + $rpt[0].LastWriteTime.ToString('yyyy-MM-dd HH:mm')) }
    else { & $add 'INFO' 'Latest RPT log' 'No RPT log has been found yet. A log normally appears after the server runs.' }

    return $items.ToArray()
}

function Invoke-SystemHealthCheck {
    $items = @(Get-SystemHealthSnapshot)
    if ($script:Controls.HealthItemsGrid) {
        $script:Controls.HealthItemsGrid.ItemsSource = $items
    }
    if ($script:Controls.HealthEmptyText) {
        $script:Controls.HealthEmptyText.Visibility = if ($items.Count -gt 0) { [System.Windows.Visibility]::Collapsed } else { [System.Windows.Visibility]::Visible }
    }
    $blockers = @($items | Where-Object { $_.Severity -eq 'BLOCKER' }).Count
    $warnings = @($items | Where-Object { $_.Severity -eq 'WARNING' }).Count
    $passed = @($items | Where-Object { $_.Severity -eq 'PASSED' }).Count
    if ($blockers -gt 0) {
        $script:Controls.HealthScoreText.Text = 'ACTION REQUIRED'
        $script:Controls.HealthScoreText.Foreground = [System.Windows.Media.Brushes]::OrangeRed
        $script:Controls.HealthSummaryText.Text = "$blockers blocker(s) · $warnings warning(s) · $passed passed"
    } elseif ($warnings -gt 0) {
        $script:Controls.HealthScoreText.Text = 'NEEDS ATTENTION'
        $script:Controls.HealthScoreText.Foreground = [System.Windows.Media.Brushes]::Gold
        $script:Controls.HealthSummaryText.Text = "$warnings warning(s) · $passed passed · no blockers"
    } else {
        $script:Controls.HealthScoreText.Text = 'OPERATIONAL'
        $script:Controls.HealthScoreText.Foreground = [System.Windows.Media.Brushes]::LightGreen
        $script:Controls.HealthSummaryText.Text = "$passed passed · no blockers or warnings"
    }
    $report = Join-Path $script:ReportsDir ('System_Health_' + (Get-Date -Format 'yyyyMMdd_HHmmss') + '.txt')
    $lines = @('DAYZ ULTIMATE MANAGER - SYSTEM HEALTH CHECK','Created: ' + (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'),'Scope: local file paths, registered mod presence/metadata, Windows resources, Steam process and RPT discovery.','This report is not a guarantee of runtime or in-game compatibility.','')
    foreach ($item in $items) { $lines += ('[{0}] {1} - {2}' -f $item.Severity,$item.Check,$item.Detail) }
    Set-Content -LiteralPath $report -Value $lines -Encoding UTF8
    Write-History -Action 'System health check' -Result ($(if ($blockers) {'Action required'} elseif ($warnings) {'Needs attention'} else {'Operational'})) -Details $report
    Add-UiLog "System health check complete: $blockers blocker(s), $warnings warning(s), $passed passed." $(if ($blockers) {'WARN'} elseif ($warnings) {'WARN'} else {'SUCCESS'})
}

function Start-WorkshopScanTask {
    if ($script:WorkshopScanActive) { Add-UiLog 'A Workshop scan is already running.' 'INFO'; return }
    if ($script:WorkshopUpdateActive -or $script:ModAddActiveId -or (Test-ActiveModAddTaskLock) -or (Test-HybridAIReviewLock)) { throw 'Another Workshop/mod/AI task is running. Wait for it to finish before scanning.' }
    if (Test-Path -LiteralPath $script:WorkshopScanLockFile) {
        try { $old = Get-Content -LiteralPath $script:WorkshopScanLockFile -Raw -Encoding UTF8 | ConvertFrom-Json; if (Get-Process -Id ([int]$old.ProcessId) -ErrorAction SilentlyContinue) { throw 'A Workshop scan worker is already active.' } } catch { if ($_.Exception.Message -like '*already active*') { throw }; Remove-Item -LiteralPath $script:WorkshopScanLockFile -Force -ErrorAction SilentlyContinue }
    }
    Remove-Item -LiteralPath $script:WorkshopScanResultFile -Force -ErrorAction SilentlyContinue
    $lock = [IO.File]::Open($script:WorkshopScanLockFile,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
    try { $bytes = [Text.Encoding]::UTF8.GetBytes((@{ ProcessId=$PID; Started=(Get-Date).ToString('o') } | ConvertTo-Json -Compress)); $lock.Write($bytes,0,$bytes.Length) } finally { $lock.Dispose() }
    try {
        $psExe = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
        if (-not (Test-Path -LiteralPath $psExe -PathType Leaf)) { $psExe = 'powershell.exe' }
        $scriptPath = Join-Path $script:AppRoot 'DayZ_Ultimate_Manager.ps1'
        $args = '-NoLogo -NoProfile -STA -ExecutionPolicy Bypass -WindowStyle Hidden -File "' + $scriptPath + '" -HeadlessWorkshopScan'
        $script:WorkshopScanProcess = Start-Process -FilePath $psExe -ArgumentList $args -WorkingDirectory $script:AppRoot -WindowStyle Hidden -PassThru
        try { $script:WorkshopScanProcess.PriorityClass = [System.Diagnostics.ProcessPriorityClass]::BelowNormal } catch { }
        $script:WorkshopScanActive = $true
        $script:Controls.ScanWorkshopButton.IsEnabled = $false
        $script:Controls.WorkshopSummaryText.Text = 'Scanning Steam subscriptions in the background… the interface remains responsive.'
        if ($script:Controls.RightTaskText) { $script:Controls.RightTaskText.Text = 'SCANNING WORKSHOP' }
        Add-UiLog 'Started Workshop subscription scan in a separate background process.' 'INFO'
    } catch { Remove-Item -LiteralPath $script:WorkshopScanLockFile -Force -ErrorAction SilentlyContinue; throw }
}

function Poll-WorkshopScanTask {
    if (-not $script:WorkshopScanActive) { return }
    if (Test-Path -LiteralPath $script:WorkshopScanResultFile -PathType Leaf) {
        try {
            $result = Get-Content -LiteralPath $script:WorkshopScanResultFile -Raw -Encoding UTF8 | ConvertFrom-Json
            Remove-Item -LiteralPath $script:WorkshopScanResultFile -Force -ErrorAction SilentlyContinue
            Remove-Item -LiteralPath $script:WorkshopScanLockFile -Force -ErrorAction SilentlyContinue
            if (-not $result.Success) { throw ([string]$result.Message) }
            $items = @($result.Items)
            $stateUncertainCount = if ($result.PSObject.Properties['StateUncertainCount']) { [int]$result.StateUncertainCount } else { @($items | Where-Object { $_.IsLocallyDisabledUnknown }).Count }
            $script:LastWorkshopState = [pscustomobject]@{ Items=$items; AppId=[uint32]$result.AppId; Count=[int]$result.Count; StateUncertainCount=$stateUncertainCount; Dll=[string]$result.Dll }
            $script:WorkshopRowsCache = @($items | ForEach-Object { [pscustomobject]@{ Name=$_.Name; WorkshopID=$_.WorkshopID; Status=$_.Status; PBO=$_.PBO; Dependencies=$_.Dependencies } })
            Apply-WorkshopFilter
            Update-WorkshopSelectedActionState
            if ($stateUncertainCount -gt 0) {
                $script:Controls.WorkshopSummaryText.Text = "Steam entries: $($result.Count) | $stateUncertainCount item(s) have uncertain Steam state. ADD is allowed only after local metadata/PBO verification and your confirmation; UPDATE remains blocked."
                Add-UiLog "Workshop scan complete: $($result.Count) entries; $stateUncertainCount item(s) require Steam state confirmation. Existing mod registrations were not changed." 'WARN'
                Write-History -Action 'Live Steam Workshop scan' -Result 'Connected with state warnings' -Details ($result.Count.ToString() + ' entries; ' + $stateUncertainCount.ToString() + ' uncertain states')
            } else {
                $script:Controls.WorkshopSummaryText.Text = "Verified Steam subscriptions: $($result.Count) | App ID: $($result.AppId)"
                Add-UiLog "Workshop scan complete: $($result.Count) verified subscriptions." 'SUCCESS'
                Write-History -Action 'Live Steam Workshop scan' -Result 'Connected' -Details ($result.Count.ToString() + ' current subscriptions')
            }
            if ($script:Controls.RightTaskText) { $script:Controls.RightTaskText.Text = 'READY  ·  NO ACTIVE JOB' }
            if ($script:PendingWorkshopUpdateId) {
                $pending = [string]$script:PendingWorkshopUpdateId; $script:PendingWorkshopUpdateId = $null
                $selectedRow = @($script:Controls.WorkshopGrid.ItemsSource | Where-Object { [string]$_.WorkshopID -eq $pending }) | Select-Object -First 1
                if ($selectedRow) { $script:Controls.WorkshopGrid.SelectedItem = $selectedRow; $script:Controls.WorkshopGrid.ScrollIntoView($selectedRow); Update-SelectedWorkshopMod }
                else { Add-UiLog ('Cannot update ' + $pending + ': it was not found in the live subscription scan.') 'WARN' }
            }
        } catch {
            Add-UiLog ('Workshop scan failed: ' + $_.Exception.Message) 'ERROR'
            $script:Controls.WorkshopSummaryText.Text = 'Scan failed · open Activity for details.'
            if ($script:Controls.RightTaskText) { $script:Controls.RightTaskText.Text = 'SCAN FAILED  ·  CHECK ACTIVITY' }
        } finally {
            $script:WorkshopScanActive = $false; $script:WorkshopScanProcess = $null
            $script:Controls.ScanWorkshopButton.IsEnabled = $true
        }
    } elseif ($script:WorkshopScanProcess -and $script:WorkshopScanProcess.HasExited -and -not (Test-Path -LiteralPath $script:WorkshopScanLockFile)) {
        Add-UiLog 'Workshop scan worker exited without a result. Check Logs and try again.' 'ERROR'
        $script:WorkshopScanActive = $false; $script:WorkshopScanProcess = $null; $script:Controls.ScanWorkshopButton.IsEnabled = $true
        $script:Controls.WorkshopSummaryText.Text = 'Scan did not return a result.'
    }
}

function Invoke-WorkshopScanUi {
    Sync-ConfigFromDisk | Out-Null
    Add-UiLog 'Connecting to Steamworks in the background…' 'INFO'
    Start-WorkshopScanTask
}

function Start-PrivateServer {
    Sync-ConfigFromDisk | Out-Null
    Refresh-ManagedMods
    Refresh-Dashboard
    if ((Get-ServerProcess).Count -gt 0) { [System.Windows.MessageBox]::Show('The server is already running. A second instance will not be started.','Server',[System.Windows.MessageBoxButton]::OK,[System.Windows.MessageBoxImage]::Information) | Out-Null; return }
    $exe = Join-Path $script:Config.ServerPath 'DayZServer_x64.exe'
    $cfg = Join-Path $script:Config.ServerPath ([string]$script:Config.ServerConfig)
    if (-not (Test-Path -LiteralPath $exe)) { throw "DayZServer_x64.exe was not found: $exe" }
    if (-not (Test-Path -LiteralPath $cfg)) { throw "Server configuration file was not found: $cfg" }
    foreach ($mod in @($script:Config.ActiveMods)) {
        if (-not (Test-Path -LiteralPath (Join-Path $script:Config.ServerPath ([string]$mod.Folder)) -PathType Container)) { throw "A registered mod folder is missing: $($mod.Folder)" }
    }
    $launcher = Write-ManagedLauncher
    $names = @($script:Config.ActiveMods | ForEach-Object { $_.Name })
    $message = "The server will start with $($names.Count) mod(s).`n`n$($names -join "`n")`n`nMake sure sufficient memory is available and the DayZ client is closed before starting the server. Continue?"
    $answer = [System.Windows.MessageBox]::Show($message,'Start Server',[System.Windows.MessageBoxButton]::YesNo,[System.Windows.MessageBoxImage]::Question)
    if ($answer -ne [System.Windows.MessageBoxResult]::Yes) { return }
    Start-Process -FilePath $env:ComSpec -ArgumentList ('/c "' + $launcher + '"') -WorkingDirectory $script:AppRoot
    Write-History -Action 'Start server' -Result 'Launcher started' -Details $launcher
    Add-UiLog 'The server launcher was opened. Wait for the server to finish starting before launching DayZ.' 'SUCCESS'
    Start-Sleep -Milliseconds 800
    Refresh-Dashboard
}


function Invoke-CurrentModCompatibilityScan {
    Sync-ConfigFromDisk | Out-Null
    $managed = @($script:Config.ActiveMods) + @($script:Config.DisabledMods)
    $allInfos = @(Get-ManagedModInfos)
    $lines = New-Object System.Collections.Generic.List[string]
    $lines.Add('DAYZ CURRENT MOD COMPATIBILITY REVIEW')
    $lines.Add('Created: ' + (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'))
    $lines.Add('Scope: active and paused mods; declared dependencies; PBO/key checks; Workshop/server SHA-256 parity.')
    $lines.Add('This is not proof of full script/runtime compatibility.')
    $blockerCount = 0
    $warningCount = 0
    foreach ($entry in $managed) {
        $lines.Add('')
        $lines.Add('=== ' + [string]$entry.Name + ' [' + [string]$entry.Id + '] ===')
        $serverFolderMissingPath = Join-Path $script:Config.ServerPath ([string]$entry.Folder)
        if (-not (Test-Path -LiteralPath $serverFolderMissingPath -PathType Container)) {
            if (-not $script:ModParityCache) { $script:ModParityCache=@{} }
            $script:ModParityCache[[string]$entry.Id]=[pscustomobject]@{Status='Server folder missing';WorkshopPath='';ServerPath=$serverFolderMissingPath;Checked=(Get-Date).ToString('o')}
            $lines.Add('[BLOCKER] Registered server folder is missing: ' + $entry.Folder)
            $lines.Add('[BLOCKER] [Server folder missing] Workshop/server SHA-256 parity cannot be checked without the server copy.')
            $blockerCount++
            continue
        }
        try { $info = Get-ModInfo -ModPath $serverFolderMissingPath }
        catch {
            if (-not $script:ModParityCache) { $script:ModParityCache=@{} }
            $script:ModParityCache[[string]$entry.Id]=[pscustomobject]@{Status='Server folder unreadable';WorkshopPath='';ServerPath=$serverFolderMissingPath;Checked=(Get-Date).ToString('o')}
            $lines.Add('[BLOCKER] Registered server folder could not be read: ' + $_.Exception.Message)
            $blockerCount++
            continue
        }
        $review = Get-ModReview -Info $info -KnownInfos $allInfos
        if (-not [string]::IsNullOrWhiteSpace([string]$info.PublishedId) -and [string]$info.PublishedId -ne [string]$entry.Id) {
            $review.Blockers = @($review.Blockers) + @('Registered Workshop ID ' + [string]$entry.Id + ' does not match server meta.cpp publishedid ' + [string]$info.PublishedId + '.')
        }
        $workshopFolder = Get-WorkshopFolderForId -WorkshopId ([string]$entry.Id)
        $serverFolder = Join-Path $script:Config.ServerPath ([string]$entry.Folder)
        if ($workshopFolder) {
            $parityResult = Compare-WorkshopAndServerFolder -SourcePath $workshopFolder -ServerPath $serverFolder
            if ($parityResult.Success) { $parityStatus='MATCH' }
            elseif ($parityResult.Differences.Count -gt 0 -and $parityResult.Message -match 'file difference|Missing on server|Size differs|SHA-256 differs|Extra on server') { $parityStatus='DIFFERENT' }
            else { $parityStatus='CHECK FAILED' }
            if (-not $script:ModParityCache) { $script:ModParityCache=@{} }
            $script:ModParityCache[[string]$entry.Id]=[pscustomobject]@{Status=$parityStatus;WorkshopPath=$workshopFolder;ServerPath=$serverFolder;Checked=(Get-Date).ToString('o')}
            $lines.Add('['+$parityStatus+'] Workshop/server files: '+$parityResult.Message)
            if ($parityStatus -ne 'MATCH') {
                $warningCount++
                foreach ($difference in @($parityResult.Differences)) { $lines.Add('  - ' + [string]$difference) }
            }
        } else {
            if (-not $script:ModParityCache) { $script:ModParityCache=@{} }
            $script:ModParityCache[[string]$entry.Id]=[pscustomobject]@{Status='Workshop folder missing';WorkshopPath='';ServerPath=$serverFolder;Checked=(Get-Date).ToString('o')}
            $lines.Add('[WARNING] Workshop source folder was not found for this registered mod.')
            $warningCount++
        }
        foreach ($issue in @($review.Blockers)) { $lines.Add('[BLOCKER] ' + $issue); $blockerCount++ }
        foreach ($issue in @($review.Warnings)) { $lines.Add('[WARNING] ' + $issue); $warningCount++ }
        if ($review.Blockers.Count -eq 0 -and $review.Warnings.Count -eq 0) { $lines.Add('[BASIC CHECK] No configured file-level issues found.') }
        $lines.Add(('PBO={0} | BIKEY={1} | BISIGN={2} | Dependencies={3}' -f $info.PboCount,$info.KeyFiles.Count,$info.BisignFiles.Count,($info.Dependencies -join ',')))
    }
    $lines.Add('')
    $lines.Add(('Summary: Blockers={0} | Warnings={1} | Managed mods={2}' -f $blockerCount,$warningCount,$managed.Count))
    $lines.Add('Important: a clean file-level scan cannot guarantee compatibility during game runtime.')
    $path = Join-Path $script:ReportsDir ('Current_Mod_Review_' + (Get-Date -Format 'yyyyMMdd_HHmmss') + '.txt')
    Set-Content -LiteralPath $path -Value $lines -Encoding UTF8
    $script:Controls.ReportBox.Text = $lines -join [Environment]::NewLine
    Refresh-ManagedMods
    Write-History -Action 'Current mod compatibility review' -Result 'Completed' -Details $path
    Add-UiLog "Current mod review completed: Blockers=$blockerCount, Warnings=$warningCount" 'SUCCESS'
    [System.Windows.MessageBox]::Show("Initial review completed.`nBlockers: $blockerCount`nWarnings: $warningCount`n`nReport: $path",'Mod Review Results',[System.Windows.MessageBoxButton]::OK,[System.Windows.MessageBoxImage]::Information) | Out-Null
}

function Get-DiagnosticRoots {
    $profilesRoot = if ([IO.Path]::IsPathRooted([string]$script:Config.ProfilesPath)) { [string]$script:Config.ProfilesPath } else { Join-Path $script:Config.ServerPath ([string]$script:Config.ProfilesPath) }
    return @($script:Config.ServerPath,$profilesRoot,(Join-Path $env:LOCALAPPDATA 'DayZ')) | Select-Object -Unique
}

function Get-LatestRpts {
    # Dashboard health and Latest RPT display stay RPT-only.
    $files = [System.Collections.Generic.List[object]]::new()
    foreach ($root in @(Get-DiagnosticRoots)) {
        if (Test-Path -LiteralPath $root -PathType Container) {
            foreach ($file in @(Get-ChildItem -LiteralPath $root -Filter '*.RPT' -File -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 3)) {
                $files.Add($file)
            }
        }
    }
    return @($files | Sort-Object LastWriteTime -Descending | Select-Object -First 5)
}

function Get-LatestDiagnosticFiles {
    # Add client/server script and crash-reporter text logs without changing the
    # dashboard's meaning of "Latest RPT".
    $files = [System.Collections.Generic.List[object]]::new()
    foreach ($file in @(Get-LatestRpts)) { $files.Add($file) }
    foreach ($root in @(Get-DiagnosticRoots)) {
        if (-not (Test-Path -LiteralPath $root -PathType Container)) { continue }
        foreach ($pattern in @('script_*.log','CrashReporter.log','crash_*.log')) {
            foreach ($file in @(Get-ChildItem -LiteralPath $root -Filter $pattern -File -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1)) {
                $alreadyAdded = $false
                foreach ($existing in $files) {
                    if ([string]::Equals([string]$existing.FullName,[string]$file.FullName,[StringComparison]::OrdinalIgnoreCase)) { $alreadyAdded = $true; break }
                }
                if (-not $alreadyAdded) { $files.Add($file) }
            }
        }
    }
    return @($files | Sort-Object LastWriteTime -Descending | Select-Object -First 12)
}


function Test-ActiveModAddTaskLock {
    if (-not (Test-Path -LiteralPath $script:ModAddLockFile -PathType Leaf)) { return $false }
    try {
        $lock = Get-Content -LiteralPath $script:ModAddLockFile -Raw -Encoding UTF8 | ConvertFrom-Json
        $lockPid = [int]$lock.ProcessId
        if ($lockPid -gt 0 -and (Get-Process -Id $lockPid -ErrorAction SilentlyContinue)) { return $true }
    } catch {
        # An unreadable lock is treated as active. This fails closed rather than risking overlap.
        return $true
    }
    Remove-Item -LiteralPath $script:ModAddLockFile -Force -ErrorAction Stop
    return $false
}

function Test-HybridAIReviewLock {
    if (-not (Test-Path -LiteralPath $script:AIReviewLockFile -PathType Leaf)) { return $false }
    try {
        $lock = Get-Content -LiteralPath $script:AIReviewLockFile -Raw -Encoding UTF8 | ConvertFrom-Json
        $lockPid = [int]$lock.ProcessId
        if ($lockPid -le 0) { throw 'The Hybrid AI lock has no valid process ID.' }
    } catch {
        return $true
    }
    if (Get-Process -Id $lockPid -ErrorAction SilentlyContinue) { return $true }
    Remove-Item -LiteralPath $script:AIReviewLockFile -Force -ErrorAction Stop
    return $false
}

function Start-HybridAIReview {
    if ($script:AIReviewActive) { Add-UiLog 'A Hybrid AI review is already running.' 'INFO'; return }
    $script:LastAIReviewResult = $null
    if ($script:Controls.RunSafeRepairsButton) { $script:Controls.RunSafeRepairsButton.IsEnabled = $false }
    if ($script:ModAddActiveId -or $script:ModAddQueue.Count -gt 0 -or (Test-ActiveModAddTaskLock)) { throw 'Wait until the active and queued mod-add tasks have finished before running the AI review.' }
    if (Test-HybridAIReviewLock) { throw 'Another Hybrid AI review process is already running.' }
    if (Test-Path -LiteralPath $script:AIReviewResultFile) { Remove-Item -LiteralPath $script:AIReviewResultFile -Force -ErrorAction SilentlyContinue }
    $lockStream = $null
    try {
        $lockStream = [IO.File]::Open($script:AIReviewLockFile,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
        $lockBytes = [Text.Encoding]::UTF8.GetBytes((@{ ProcessId=$PID; Started=(Get-Date).ToString('o') } | ConvertTo-Json -Compress))
        $lockStream.Write($lockBytes,0,$lockBytes.Length)
        $lockStream.Close(); $lockStream = $null
    } catch {
        if ($lockStream) { $lockStream.Dispose() }
        throw 'A Hybrid AI review is already starting. No second review was launched.'
    }
    try {
        $psExe = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
        if (-not (Test-Path -LiteralPath $psExe -PathType Leaf)) { $psExe = 'powershell.exe' }
        $scriptPath = Join-Path $script:AppRoot 'DayZ_Ultimate_Manager.ps1'
        $args = '-NoLogo -NoProfile -STA -ExecutionPolicy Bypass -WindowStyle Hidden -File "' + $scriptPath + '" -HeadlessHybridAIReview'
        $process = Start-Process -FilePath $psExe -ArgumentList $args -WorkingDirectory $script:AppRoot -WindowStyle Hidden -PassThru
        try { $process.PriorityClass = [System.Diagnostics.ProcessPriorityClass]::BelowNormal } catch { }
        $script:AIReviewProcess = $process
        $script:AIReviewActive = $true
        if ($script:Controls.AIStatusText) { $script:Controls.AIStatusText.Text = 'REVIEW RUNNING · Scanning server/client diagnostic logs.' }
        if ($script:Controls.RightAIStatusText) { $script:Controls.RightAIStatusText.Text = 'Review running…' }
        
        if ($script:Controls.AIDetailText) { $script:Controls.AIDetailText.Text = 'Review running. The local engine is reading recent server/client RPT and script logs.' }
        if ($script:Controls.AIPauseCandidateButton) { $script:Controls.AIPauseCandidateButton.IsEnabled = $false }
        if ($script:Controls.AIOpenSourceButton) { $script:Controls.AIOpenSourceButton.IsEnabled = $false }
        Add-UiLog 'Started local Hybrid AI review in a background worker. The interface remains available.' 'INFO'
    } catch {
        Remove-Item -LiteralPath $script:AIReviewLockFile -Force -ErrorAction SilentlyContinue
        throw
    }
}

function Poll-HybridAIReview {
    if (-not $script:AIReviewActive) { return }
    if (Test-Path -LiteralPath $script:AIReviewResultFile -PathType Leaf) {
        try {
            $result = Get-Content -LiteralPath $script:AIReviewResultFile -Raw -Encoding UTF8 | ConvertFrom-Json
            Remove-Item -LiteralPath $script:AIReviewResultFile -Force -ErrorAction SilentlyContinue
            Remove-Item -LiteralPath $script:AIReviewLockFile -Force -ErrorAction SilentlyContinue
            if (-not $result.Success) { throw ([string]$result.Message) }

            $script:LastAIReviewResult = $result
            $safeRepairPlan = @(Get-AISafeRepairPlan -Result $result)
            if ($script:Controls.RunSafeRepairsButton) { $script:Controls.RunSafeRepairsButton.IsEnabled = ($safeRepairPlan.Count -gt 0) }
            $display = New-Object System.Collections.Generic.List[string]
            $display.Add('DAYZ ULTIMATE MANAGER V4 - HYBRID AI REVIEW')
            $display.Add('Engine: RPT evidence correlation + registered-mod inventory audit | No cloud upload | No loadout changes without approval')
            $display.Add(('Diagnostic text files: {0} | Inventory findings: {1} | Active/paused mods: {2}/{3} | Blockers: {4} | Warnings: {5} | Info: {6}' -f $result.Summary.Files,$result.Summary.InventoryFindings,$result.Summary.ActiveMods,$result.Summary.PausedMods,$result.Summary.Blockers,$result.Summary.Warnings,$result.Summary.Info))
            foreach ($skipped in @($result.SkippedFiles)) { $display.Add(('Skipped diagnostic file: ' + $skipped.File + ' | ' + $skipped.Reason)) }
            $display.Add('')
            $findings = @($result.Findings)
            foreach ($finding in $findings) {
                $linkedId = [string]$finding.CandidateWorkshopId
                $linkedRow = $null
                if ($linkedId -match '^\d{6,}$') {
                    $linkedRow = @($script:AllManagedModRows | Where-Object { [string]$_.WorkshopID -eq $linkedId } | Select-Object -First 1)
                    if ($linkedRow.Count -gt 0) { $linkedRow = $linkedRow[0] } else { $linkedRow = $null }
                }
                $displayMod = if ($linkedRow) { [string]$linkedRow.Name } elseif (-not [string]::IsNullOrWhiteSpace([string]$finding.CandidateModName) -and $linkedId) { [string]$finding.CandidateModName + ' · not registered' } else { 'Unlinked / server-level' }
                if ($finding.PSObject.Properties.Name -contains 'ModDisplayName') { $finding.ModDisplayName = $displayMod } else { $finding | Add-Member -NotePropertyName ModDisplayName -NotePropertyValue $displayMod }
            }
            if ($findings.Count -eq 0) {
                $display.Add('No configured evidence rules matched the scanned diagnostic text files.')
                $display.Add('This is not proof that the server is error-free.')
            }
            foreach ($finding in @($findings | Select-Object -First 30)) {
                $display.Add(('[' + $finding.Severity + '] ' + $finding.Title + ' (heuristic evidence score ' + ([math]::Round([double]$finding.Confidence * 100)) + '%)'))
                $display.Add(('Evidence: ' + $finding.Evidence))
                $display.Add(('Location: ' + $finding.File + ':' + $finding.LineNumber))
                $display.Add(('Impact: ' + $finding.Impact))
                $display.Add(('Next step: ' + $finding.Recommendation))
                $attributionText = if ($finding.CandidateWorkshopId -and $finding.CandidateModName) { 'Stack trace points to ' + $finding.CandidateModName + ' [' + $finding.CandidateWorkshopId + ']; a mod interaction is not ruled out.' } else { [string]$finding.Attribution }
                $display.Add('Attribution: ' + $attributionText)
                $display.Add('')
            }
            $maintenanceItems = @($result.Maintenance.Items)
            $wouldRemove = @($maintenanceItems | Where-Object { $_.Action -eq 'WouldRemove' })
            $display.Add(('Safe repair candidates: ' + $safeRepairPlan.Count + ' | Obsolete app temp files: ' + $wouldRemove.Count))
            foreach ($item in $wouldRemove) { $display.Add(('Preview only — eligible stale app temp file: ' + $item.Path)) }
            if (@($safeRepairPlan | Where-Object { $_.Id -eq 'REBUILD_MISSING_MANAGED_LAUNCHER' }).Count -gt 0) { $display.Add('Preview only — manager-generated server launcher is missing and can be rebuilt after validation and backup.') }
            $display.Add('Nothing is changed during AI review. Select RUN SAFE REPAIRS to approve these limited repairs.')
            $display.Add('Maintenance scope: files older than 1 day, only *.tmp directly inside this app copy Data\BackgroundTasks, only when no mod-add lock exists.')
            $display.Add('')
            $display.Add('Reports:')
            $display.Add([string]$result.ReportText)
            $display.Add([string]$result.ReportJson)
            $script:Controls.ReportBox.Text = $display -join [Environment]::NewLine
            if ($script:Controls.AIResultsGrid) {
                $script:Controls.AIResultsGrid.ItemsSource = @($findings)
                if ($findings.Count -gt 0) { $script:Controls.AIResultsGrid.SelectedIndex = 0; Update-AIFindingDetails }
                else { $script:Controls.AIDetailText.Text = 'No configured diagnostic signatures were found in the scanned text logs. This does not prove that the client or server is error-free.'
                    if ($script:Controls.AIPauseCandidateButton) { $script:Controls.AIPauseCandidateButton.IsEnabled = $false }
                    if ($script:Controls.AIOpenSourceButton) { $script:Controls.AIOpenSourceButton.IsEnabled = $false } }
            }
            if ($script:Controls.RightAIStatusText) { $script:Controls.RightAIStatusText.Text = ('{0} blocker · {1} warning · {2} info' -f $result.Summary.Blockers,$result.Summary.Warnings,$result.Summary.Info) }
            if ($script:Controls.AIStatusText) {
                $script:Controls.AIStatusText.Text = ('DONE · {0} critical · {1} warnings · {2} info' -f $result.Summary.Blockers,$result.Summary.Warnings,$result.Summary.Info)
            }
            Write-History -Action 'V4 Hybrid AI review' -Result 'Completed' -Details ('Files=' + $result.Summary.Files + '; Blockers=' + $result.Summary.Blockers + '; Warnings=' + $result.Summary.Warnings + '; SafeRepairCandidates=' + $safeRepairPlan.Count)
            Add-UiLog ('Hybrid AI review complete. Blockers: ' + $result.Summary.Blockers + '; warnings: ' + $result.Summary.Warnings + '; safe repair candidates: ' + $safeRepairPlan.Count + '. No changes were made during review.') $(if ([int]$result.Summary.Blockers -gt 0) { 'WARN' } else { 'SUCCESS' })
        } catch {
            Write-History -Action 'V4 Hybrid AI review' -Result 'Failed' -Details $_.Exception.Message
            if ($script:Controls.AIStatusText) { $script:Controls.AIStatusText.Text = 'FAILED · Open technical details.' }
            $script:LastAIReviewResult = $null
            if ($script:Controls.RunSafeRepairsButton) { $script:Controls.RunSafeRepairsButton.IsEnabled = $false }
            if ($script:Controls.AIPauseCandidateButton) { $script:Controls.AIPauseCandidateButton.IsEnabled = $false }
            if ($script:Controls.AIOpenSourceButton) { $script:Controls.AIOpenSourceButton.IsEnabled = $false }
            if ($script:Controls.RightAIStatusText) { $script:Controls.RightAIStatusText.Text = 'Review failed · needs attention' }
            Add-UiLog ('Hybrid AI review failed: ' + $_.Exception.Message) 'ERROR'
        } finally {
            $script:AIReviewActive = $false
            $script:AIReviewProcess = $null
        }
    } elseif ($script:AIReviewProcess -and $script:AIReviewProcess.HasExited) {
        $workerStillActive = $false
        if (Test-Path -LiteralPath $script:AIReviewLockFile -PathType Leaf) {
            try {
                $lock = Get-Content -LiteralPath $script:AIReviewLockFile -Raw -Encoding UTF8 | ConvertFrom-Json
                $workerPid = [int]$lock.ProcessId
                if ($workerPid -gt 0 -and (Get-Process -Id $workerPid -ErrorAction SilentlyContinue)) { $workerStillActive = $true }
            } catch { $workerStillActive = $false }
        }
        if (-not $workerStillActive) {
            Remove-Item -LiteralPath $script:AIReviewLockFile -Force -ErrorAction SilentlyContinue
            $script:AIReviewActive = $false
            $script:AIReviewProcess = $null
            Write-History -Action 'V4 Hybrid AI review' -Result 'Failed' -Details 'The background worker ended without writing a result file.'
            if ($script:Controls.AIStatusText) { $script:Controls.AIStatusText.Text = 'REVIEW STOPPED · No result was returned.' }
            if ($script:Controls.RightAIStatusText) { $script:Controls.RightAIStatusText.Text = 'Review stopped · no result' }
            Add-UiLog 'The Hybrid AI worker ended without writing a result file. No server or mod changes were performed.' 'ERROR'
        }
    }
}

function Get-AISafeRepairPlan {
    param([object]$Result)
    $actions = New-Object System.Collections.Generic.List[object]
    if ($null -eq $Result) { return @() }

    # The maintenance engine only considers app-owned *.tmp files directly under
    # this copy's Data\BackgroundTasks, older than one day, without a task lock.
    $staleTempItems = @($Result.Maintenance.Items | Where-Object { [string]$_.Action -eq 'WouldRemove' })
    if ($staleTempItems.Count -gt 0) {
        $actions.Add([pscustomobject]@{
            Id='CLEAN_STALE_APP_TEMP'; Title='Clean obsolete app task temp files'
            Count=$staleTempItems.Count; Risk='LOW'; Description=($staleTempItems.Count.ToString() + ' app-owned temporary file(s) older than one day; task lock was absent during preview.')
        })
    }

    # Only offer launcher regeneration when the manager-generated launcher is
    # missing. Never overwrite an existing launcher as an automatic repair.
    if (-not (Test-Path -LiteralPath $script:LauncherFile -PathType Leaf)) {
        $serverExe = Join-Path ([string]$script:Config.ServerPath) 'DayZServer_x64.exe'
        $serverCfg = Join-Path ([string]$script:Config.ServerPath) ([string]$script:Config.ServerConfig)
        if ((Test-Path -LiteralPath $serverExe -PathType Leaf) -and (Test-Path -LiteralPath $serverCfg -PathType Leaf)) {
            $actions.Add([pscustomobject]@{
                Id='REBUILD_MISSING_MANAGED_LAUNCHER'; Title='Rebuild the missing manager-generated server launcher'
                Path=$script:LauncherFile; Risk='LOW_WITH_BACKUP'; Description='Launcher is absent. Server executable and configured server config are present; each registered mod will be validated before writing.'
            })
        }
    }
    return @($actions.ToArray())
}

function Invoke-AISafeAutoRepair {
    if ($script:AIReviewActive -or (Test-HybridAIReviewLock)) { throw 'Wait for the AI review to finish before running repairs.' }
    if ($script:ModAddActiveId -or $script:ModAddQueue.Count -gt 0 -or (Test-ActiveModAddTaskLock)) { throw 'A mod-add task is active. Safe repairs were not started.' }
    if ($null -eq $script:LastAIReviewResult) { throw 'Run AI Review first so the repair engine has a current diagnostic preview.' }

    $plan = @(Get-AISafeRepairPlan -Result $script:LastAIReviewResult)
    if ($plan.Count -eq 0) {
        if ($script:Controls.RunSafeRepairsButton) { $script:Controls.RunSafeRepairsButton.IsEnabled = $false }
        [System.Windows.MessageBox]::Show('No eligible safe repair is currently available. The manager will not guess or make a risky change.','AI Auto Repair',[System.Windows.MessageBoxButton]::OK,[System.Windows.MessageBoxImage]::Information) | Out-Null
        return
    }

    $lines = New-Object System.Collections.Generic.List[string]
    $lines.Add('The following narrowly-scoped repairs are available:')
    foreach ($action in $plan) { $lines.Add('• ' + $action.Title + ' — ' + $action.Description) }
    $lines.Add('')
    $lines.Add('No mod will be deleted, disabled, moved, or unsubscribed. The server launcher will only be created if it is currently missing, after a verified pre-change backup.')
    $choice = [System.Windows.MessageBox]::Show(($lines -join [Environment]::NewLine),'Confirm AI Safe Auto Repair',[System.Windows.MessageBoxButton]::YesNo,[System.Windows.MessageBoxImage]::Question)
    if ($choice -ne [System.Windows.MessageBoxResult]::Yes) { Add-UiLog 'AI safe repair was cancelled. No files were changed.' 'INFO'; return }

    $applied = New-Object System.Collections.Generic.List[string]
    $report = New-Object System.Collections.Generic.List[string]
    $report.Add('DAYZ ULTIMATE MANAGER V4 - AI SAFE AUTO REPAIR')
    $report.Add(('Created: ' + (Get-Date -Format 'yyyy-MM-dd HH:mm:ss')))
    $report.Add('Scope: app-owned stale temp files and a missing manager-generated launcher only.')
    $report.Add('')

    foreach ($action in $plan) {
        try {
        switch ([string]$action.Id) {
            'CLEAN_STALE_APP_TEMP' {
                # Re-evaluate safety at execution time; the preview may be stale.
                $maintenance = Invoke-DayZUMSafeMaintenance -AppRoot $script:AppRoot -Apply -MinimumAgeDays 1
                foreach ($item in @($maintenance.Items)) {
                    if ([string]$item.Action -eq 'Removed') {
                        $applied.Add('Removed obsolete app temp file: ' + [string]$item.Path)
                        $report.Add('[APPLIED] Removed ' + [string]$item.Path)
                    }
                }
                if ([string]$maintenance.Status -eq 'Blocked' -or [string]$maintenance.Status -eq 'SkippedActiveTask') {
                    $report.Add('[SKIPPED] Temp cleanup was blocked: ' + [string]$maintenance.Message)
                }
            }
            'REBUILD_MISSING_MANAGED_LAUNCHER' {
                if (Test-Path -LiteralPath $script:LauncherFile -PathType Leaf) {
                    $report.Add('[SKIPPED] Launcher appeared after preview; existing file was not overwritten.')
                } else {
                    if ((Get-ServerProcess).Count -gt 0) { throw 'Stop the DayZ server before repairing its missing launcher. No launcher was written.' }
                    $serverExe = Join-Path ([string]$script:Config.ServerPath) 'DayZServer_x64.exe'
                    $serverCfg = Join-Path ([string]$script:Config.ServerPath) ([string]$script:Config.ServerConfig)
                    if (-not (Test-Path -LiteralPath $serverExe -PathType Leaf) -or -not (Test-Path -LiteralPath $serverCfg -PathType Leaf)) {
                        throw 'The server executable or configured server config is no longer present. Launcher repair was cancelled.'
                    }
                    $backup = New-PreChangeBackup -Reason 'BeforeAISafeLauncherRepair'
                    $createdLauncher = Write-ManagedLauncher
                    if (-not (Test-Path -LiteralPath $createdLauncher -PathType Leaf)) { throw 'Launcher write did not produce a file. Keep the pre-change backup: ' + $backup }
                    $launcherText = Get-Content -LiteralPath $createdLauncher -Raw -ErrorAction Stop
                    if (-not $launcherText.Contains([string]$serverExe) -or -not $launcherText.Contains('-config=' + [string]$script:Config.ServerConfig)) {
                        Remove-Item -LiteralPath $createdLauncher -Force -ErrorAction SilentlyContinue
                        throw 'The generated launcher did not pass content verification. The unverified file was removed; backup: ' + $backup
                    }
                    $applied.Add('Rebuilt missing managed server launcher. Backup: ' + $backup)
                    $report.Add('[APPLIED] Rebuilt and verified ' + $createdLauncher)
                    $report.Add('Backup: ' + $backup)
                }
            }
        }
        } catch {
            $failureText = [string]$_.Exception.Message
            $report.Add('[FAILED] ' + [string]$action.Title + ' — ' + $failureText)
            Add-UiLog ('AI safe repair action failed: ' + [string]$action.Title + ' | ' + $failureText) 'ERROR'
        }
    }

    $report.Add('')
    if ($applied.Count -eq 0) { $report.Add('No repairs were applied. The current filesystem state no longer matched the preview or all eligible items were blocked.') }
    else { foreach ($entry in $applied) { $report.Add($entry) } }
    $reportPath = Join-Path $script:ReportsDir ('AI_Safe_Repair_' + (Get-Date -Format 'yyyyMMdd_HHmmss') + '.txt')
    Set-Content -LiteralPath $reportPath -Value $report -Encoding UTF8
    Write-History -Action 'AI Safe Auto Repair' -Result $(if ($applied.Count -gt 0) { 'Applied' } else { 'NoChange' }) -Details (($applied -join '; ') + ' | Report=' + $reportPath)
    Add-UiLog ('AI safe repair finished. Applied actions: ' + $applied.Count + '. Report: ' + $reportPath) $(if ($applied.Count -gt 0) { 'SUCCESS' } else { 'INFO' })
    $script:Controls.AIDetailText.Text = (($report -join [Environment]::NewLine) + [Environment]::NewLine + [Environment]::NewLine + 'AI repair actions are limited to app-owned temporary files and a missing manager-generated launcher. Mod removal, pausing, key changes and loadout changes still require their existing explicit approval workflows.')
    $script:LastAIReviewResult = $null
    if ($script:Controls.RunSafeRepairsButton) { $script:Controls.RunSafeRepairsButton.IsEnabled = $false }
    if ($applied.Count -gt 0) {
        try { Start-HybridAIReview } catch { Add-UiLog ('Repair verification scan could not be started automatically: ' + $_.Exception.Message) 'WARN' }
    }
}

function Get-RptSignalSeverity {
    param([string]$Line)
    if ($Line -match '(?i)Out of memory|\bFatal\b|Unhandled exception|VirtualAlloc.*failed|cannot allocate.*memory|Fault address|Access violation|Exception code:\s*0xC0000005') { return 'BLOCKER' }
    if ($Line -match '(?i)Script Error|Exception|Crash|swap file|Failed to load|Cannot load|Conflicting addon|No entry|Unknown entity|Warning Message|Login timed out|BattlEye|kicked|Missing PBO|requires addon|Data verification error|0x00040073') { return 'WARNING' }
    return 'INFO'
}

function Invoke-LogReport {
    $patterns = 'Out of memory|swap file|VirtualAlloc|Exception|Fatal|Crash|Cannot load|Failed to load|No entry|Unknown entity|Conflicting addon|Script Error|Warning Message|Login timed out|kicked|BattlEye|Missing PBO|requires addon|Data verification error|0x00040073|Fault address|Access violation|Missing configuration entry|SpawnInhabitant|SpawnNPC|CharacterLoad|unsupported modded animation graph'
    $lines = New-Object System.Collections.Generic.List[string]
    $findings = [System.Collections.Generic.List[object]]::new()
    $files = @(Get-LatestDiagnosticFiles)
    $created = Get-Date
    $lines.Add('DAYZ ULTIMATE MANAGER - DIAGNOSTIC LOG SIGNAL ANALYSIS')
    $lines.Add('Created: ' + $created.ToString('yyyy-MM-dd HH:mm:ss'))
    $lines.Add('Method: keyword and evidence signals from RPT and text logs with line numbers and nearby context; not a full game-script debugger.')
    $lines.Add('Important: a matching line is an investigation lead, not proof of root cause or proof that a named mod is responsible.')

    if ($files.Count -eq 0) { $lines.Add('No diagnostic text files were found in the configured log folders.') }
    foreach ($file in $files) {
        $lines.Add('')
        $lines.Add('=== ' + $file.FullName + ' | ' + $file.LastWriteTime.ToString('yyyy-MM-dd HH:mm:ss') + ' ===')
        $matches = @(Select-String -LiteralPath $file.FullName -Pattern $patterns -Context 2,2 -ErrorAction SilentlyContinue | Select-Object -Last 60)
        if ($matches.Count -eq 0) { $lines.Add('No configured diagnostic signals were found in this file.') }
        foreach ($match in $matches) {
            $severity = Get-RptSignalSeverity -Line ([string]$match.Line)
            $pre = @($match.Context.PreContext)
            $post = @($match.Context.PostContext)
            $context = (@($pre) + @([string]$match.Line) + @($post)) -join [Environment]::NewLine
            $finding = [pscustomobject]@{
                Severity = $severity
                File = [string]$file.FullName
                LastWriteTime = $file.LastWriteTime.ToString('yyyy-MM-dd HH:mm:ss')
                LineNumber = [int]$match.LineNumber
                Signal = ([string]$match.Line).Trim()
                Context = $context
            }
            $findings.Add($finding)
            $lines.Add(('[' + $severity + '] Line ' + $match.LineNumber + ': ' + ([string]$match.Line).Trim()))
            foreach ($contextLine in $pre) { $lines.Add('    | ' + [string]$contextLine) }
            $lines.Add('    > ' + ([string]$match.Line).Trim())
            foreach ($contextLine in $post) { $lines.Add('    | ' + [string]$contextLine) }
        }
    }

    try {
        $os = Get-CimInstance Win32_OperatingSystem
        $lines.Add('')
        $lines.Add(('RAM total: {0:N1} GB | RAM free: {1:N1} GB' -f ($os.TotalVisibleMemorySize / 1MB), ($os.FreePhysicalMemory / 1MB)))
        $pf = @(Get-CimInstance Win32_PageFileUsage -ErrorAction SilentlyContinue)
        foreach ($p in $pf) { $lines.Add(('Pagefile: {0} | Allocated MB={1} | Current MB={2} | Peak MB={3}' -f $p.Name,$p.AllocatedBaseSize,$p.CurrentUsage,$p.PeakUsage)) }
    } catch { $lines.Add('Windows memory counters were unavailable during this report.') }

    $blockerCount = @($findings | Where-Object { $_.Severity -eq 'BLOCKER' }).Count
    $warningCount = @($findings | Where-Object { $_.Severity -eq 'WARNING' }).Count
    $infoCount = @($findings | Where-Object { $_.Severity -eq 'INFO' }).Count
    $lines.Add('')
    $lines.Add(('SUMMARY: BLOCKER={0} | WARNING={1} | INFO={2} | DIAGNOSTIC FILES={3}' -f $blockerCount,$warningCount,$infoCount,$files.Count))
    $lines.Add('A clean keyword scan does not certify runtime or in-game compatibility.')

    $stamp = Get-Date -Format 'yyyyMMdd_HHmmss'
    $report = Join-Path $script:ReportsDir ('Diagnostics_Analysis_' + $stamp + '.txt')
    $jsonReport = Join-Path $script:ReportsDir ('Diagnostics_Analysis_' + $stamp + '.json')
    Set-Content -LiteralPath $report -Value $lines -Encoding UTF8
    $payload = [pscustomobject]@{
        Product = 'DayZ Ultimate Manager NEXT GEN'
        Created = $created.ToString('o')
        Scope = 'Heuristic RPT keyword signal analysis with nearby context.'
        Summary = [pscustomobject]@{ Blockers=$blockerCount; Warnings=$warningCount; Info=$infoCount; Files=$files.Count }
        Findings = $findings.ToArray()
        Limitations = @('Signals are heuristic and require human review.','A signal does not identify a responsible mod unless supported by additional evidence.','No RPT scan proves full in-game compatibility.')
    }
    $payload | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $jsonReport -Encoding UTF8
    $script:Controls.ReportBox.Text = $lines -join [Environment]::NewLine
    Write-History -Action 'Diagnostic log signal analysis' -Result 'Completed' -Details ($report + ' | ' + $jsonReport)
    Add-UiLog "RPT analysis complete: $blockerCount blocker signal(s), $warningCount warning(s), $infoCount info signal(s)." 'SUCCESS'
}

function Get-BackupEntries {
    param([string]$Type)
    $entries = @()
    $server = [string]$script:Config.ServerPath
    $cfgPath = Join-Path $server ([string]$script:Config.ServerConfig)
    if (Test-Path -LiteralPath $cfgPath -PathType Leaf) { $entries += [pscustomobject]@{ Source=$cfgPath; Relative='ServerConfig'; Destination=$cfgPath; IsDirectory=$false } }
    $keys = Join-Path $server 'keys'
    if (Test-Path -LiteralPath $keys -PathType Container) { $entries += [pscustomobject]@{ Source=$keys; Relative='ServerKeys'; Destination=$keys; IsDirectory=$true } }
    $profiles = Join-Path $server ([string]$script:Config.ProfilesPath)
    if (Test-Path -LiteralPath $profiles -PathType Container) { $entries += [pscustomobject]@{ Source=$profiles; Relative='Profiles'; Destination=$profiles; IsDirectory=$true } }
    if ($Type -eq 'Full') {
        $missions = Join-Path $server 'mpmissions'
        if (Test-Path -LiteralPath $missions -PathType Container) { $entries += [pscustomobject]@{ Source=$missions; Relative='Missions'; Destination=$missions; IsDirectory=$true } }
        foreach ($mod in @($script:Config.ActiveMods) + @($script:Config.DisabledMods)) {
            if ($null -eq $mod -or [string]::IsNullOrWhiteSpace([string]$mod.Folder) -or [string]$mod.Folder -match '[\\/]' -or [string]$mod.Folder -in @('.','..')) { continue }
            $modPath = Join-Path $server ([string]$mod.Folder)
            if (Test-Path -LiteralPath $modPath -PathType Container) { $entries += [pscustomobject]@{ Source=$modPath; Relative=('Mods\' + [string]$mod.Folder); Destination=$modPath; IsDirectory=$true } }
        }
    }
    if (Test-Path -LiteralPath $script:LauncherFile -PathType Leaf) { $entries += [pscustomobject]@{ Source=$script:LauncherFile; Relative='Manager\Start_DayZ_Managed_Server.bat'; Destination=$script:LauncherFile; IsDirectory=$false } }
    $entries += [pscustomobject]@{ Source=$script:ConfigFile; Relative='Manager\manager.config.json'; Destination=$script:ConfigFile; IsDirectory=$false }
    return $entries
}

function Get-BackupContentManifest {
    param([string]$Path,[bool]$IsDirectory)
    if ($IsDirectory) {
        if (-not (Test-Path -LiteralPath $Path -PathType Container)) { throw ('Backup directory missing: ' + $Path) }
        $root=[IO.Path]::GetFullPath($Path).TrimEnd([char[]]@(92,47))
        $result=New-Object System.Collections.Generic.List[object]
        foreach ($file in @(Get-ChildItem -LiteralPath $root -File -Recurse -Force -ErrorAction Stop | Sort-Object FullName)) {
            if (($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw ('Backup contains a reparse point: ' + $file.FullName) }
            $relative=$file.FullName.Substring($root.Length).TrimStart([char[]]@(92,47))
            $result.Add([pscustomobject]@{Relative=$relative;Length=[long]$file.Length;SHA256=(Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256 -ErrorAction Stop).Hash})
        }
        return @($result.ToArray())
    }
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw ('Backup file missing: ' + $Path) }
    $file=Get-Item -LiteralPath $Path -Force
    if (($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw ('Backup file is a reparse point: ' + $Path) }
    return @([pscustomobject]@{Relative='__file__';Length=[long]$file.Length;SHA256=(Get-FileHash -LiteralPath $Path -Algorithm SHA256 -ErrorAction Stop).Hash})
}

function Test-BackupContentEqual {
    param([object[]]$Expected,[object[]]$Actual)
    if (@($Expected).Count -ne @($Actual).Count) { return $false }
    $expectedMap=@{}; foreach ($item in @($Expected)) { $expectedMap[[string]$item.Relative]=([string]$item.Length+'|'+[string]$item.SHA256) }
    foreach ($item in @($Actual)) {
        $key=[string]$item.Relative
        if (-not $expectedMap.ContainsKey($key)) { return $false }
        if ($expectedMap[$key] -ne ([string]$item.Length+'|'+[string]$item.SHA256)) { return $false }
    }
    return $true
}

function New-Backup {
    param([string]$Type)
    if ((Get-ServerProcess).Count -gt 0) { throw 'Stop the server normally from its own window before creating a backup. Do not back up world files while the server is running.' }
    $entries=@(Get-BackupEntries -Type $Type)
    if ($entries.Count -eq 0) { throw 'No valid files were found to back up.' }
    $stamp=Get-Date -Format 'yyyyMMdd_HHmmss'
    $dest=Join-Path $script:BackupsDir (($Type+'_Backup_')+$stamp)
    if (Test-Path -LiteralPath $dest) { throw ('Backup destination already exists: '+$dest) }
    $stage=$dest+'.staging-'+[guid]::NewGuid().ToString('N')
    New-Item -ItemType Directory -Path $stage -Force | Out-Null
    try {
        $manifestEntries=New-Object System.Collections.Generic.List[object]
        foreach ($entry in $entries) {
            if (-not (Test-Path -LiteralPath $entry.Source)) { throw ('Backup source disappeared: '+$entry.Source) }
            $relative=[string]$entry.Relative
            if ([string]::IsNullOrWhiteSpace($relative) -or [IO.Path]::IsPathRooted($relative) -or $relative -match '(^|[\\/])\.\.([\\/]|$)') { throw ('Unsafe backup relative path: '+$relative) }
            $target=Join-Path $stage $relative
            $parent=Split-Path -Parent $target
            if (-not (Test-Path -LiteralPath $parent)) { New-Item -ItemType Directory -Path $parent -Force | Out-Null }
            if ($entry.IsDirectory) { Copy-DirectoryContentsSafe -Source $entry.Source -Destination $target }
            else { Copy-Item -LiteralPath $entry.Source -Destination $target -Force -ErrorAction Stop }
            $sourceManifest=@(Get-BackupContentManifest -Path $entry.Source -IsDirectory ([bool]$entry.IsDirectory))
            $targetManifest=@(Get-BackupContentManifest -Path $target -IsDirectory ([bool]$entry.IsDirectory))
            if (-not (Test-BackupContentEqual -Expected $sourceManifest -Actual $targetManifest)) { throw ('Backup copy verification failed: '+$relative) }
            $manifestEntries.Add([pscustomobject]@{Relative=$relative;Destination=[string]$entry.Destination;IsDirectory=[bool]$entry.IsDirectory;Files=@($sourceManifest)})
        }
        $manifest=[pscustomobject]@{Version='1.1';Type=$Type;Created=(Get-Date).ToString('yyyy-MM-dd HH:mm:ss');ServerPath=$script:Config.ServerPath;ConfigSnapshot=[string]$script:ConfigFile;Entries=@($manifestEntries.ToArray());Note='SHA-256 verified backup. Full includes mission, active and paused registered mod folders; neither type backs up the entire Steam Workshop cache.'}
        $manifest | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $stage 'backup_manifest.json') -Encoding UTF8
        Move-Item -LiteralPath $stage -Destination $dest -ErrorAction Stop
    } catch {
        if (Test-Path -LiteralPath $stage -PathType Container) { Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue }
        throw ('Backup was not published because a copy or verification step failed: '+$_.Exception.Message)
    }
    Write-History -Action 'Create backup' -Result $Type -Details $dest
    Add-UiLog "$Type backup completed and verified: $dest" 'SUCCESS'
    Refresh-Backups
    return $dest
}

function Get-BackupRows {
    $rows = @()
    foreach ($dir in @(Get-ChildItem -LiteralPath $script:BackupsDir -Directory -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending)) {
        if ($dir.Name -eq 'RemovedMods') { continue }
        $manifestPath = Join-Path $dir.FullName 'backup_manifest.json'
        $type = 'Unknown'
        if (Test-Path -LiteralPath $manifestPath) { try { $m = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json; $type = [string]$m.Type } catch { $type = 'Safety snapshot' } } else { $type = 'Pre-change safety snapshot' }
        $rows += [pscustomobject]@{ Name=$dir.Name; Type=$type; Created=$dir.LastWriteTime.ToString('yyyy-MM-dd HH:mm:ss'); Path=$dir.FullName }
    }
    $removedRoot = Join-Path $script:BackupsDir 'RemovedMods'
    if (Test-Path -LiteralPath $removedRoot -PathType Container) {
        foreach ($dir in @(Get-ChildItem -LiteralPath $removedRoot -Directory -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending)) {
            $manifestPath = Join-Path $dir.FullName 'RemovalManifest.json'
            if (Test-Path -LiteralPath $manifestPath -PathType Leaf) {
                $rows += [pscustomobject]@{ Name=$dir.Name; Type='Removed Mod Set'; Created=$dir.LastWriteTime.ToString('yyyy-MM-dd HH:mm:ss'); Path=$dir.FullName }
            }
        }
    }
    return @($rows | Sort-Object Created -Descending)
}

function Refresh-Backups {
    if ($script:Controls.BackupsGrid) { $script:Controls.BackupsGrid.ItemsSource = @(Get-BackupRows) }
}

function Restore-SelectedBackup {
    if ((Get-ServerProcess).Count -gt 0) { throw 'Stop the server normally before restoring a backup.' }
    $selected = $script:Controls.BackupsGrid.SelectedItem
    if ($null -eq $selected) { [System.Windows.MessageBox]::Show('Select a backup first.','Restore') | Out-Null; return }
    $removedManifestPath = Join-Path $selected.Path 'RemovalManifest.json'
    if (Test-Path -LiteralPath $removedManifestPath -PathType Leaf) {
        $removedManifest = Get-Content -LiteralPath $removedManifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
        $removedMods = @($removedManifest.RemovedMods)
        if ($removedMods.Count -eq 0) { throw 'The selected mod-recovery set contains no mod records.' }
        $restorePrompt = "Restore $($removedMods.Count) mod folder(s) from this Recovery Vault set?`n`nThe target folders must not already exist. Mod registrations and the launcher will be restored after file verification. The recovery copy will remain untouched."
        $confirmRemoved = [System.Windows.MessageBox]::Show($restorePrompt, 'Restore Removed Mods', [System.Windows.MessageBoxButton]::YesNo, [System.Windows.MessageBoxImage]::Warning)
        if ($confirmRemoved -ne [System.Windows.MessageBoxResult]::Yes) { return }
        $safetyBackup = New-PreChangeBackup -Reason 'BeforeModRecovery'
        $configBackup = Join-Path $safetyBackup 'manager.config.json'
        $launcherBackup = Join-Path $safetyBackup 'Start_DayZ_Managed_Server.bat'
        $launcherExisted = Test-Path -LiteralPath $launcherBackup -PathType Leaf
        $restoredPaths = New-Object System.Collections.Generic.List[string]
        try {
            $serverRoot = [IO.Path]::GetFullPath([string]$script:Config.ServerPath).TrimEnd([char[]]@('\','/'))
            foreach ($modRecord in $removedMods) {
                $folder = [string]$modRecord.Folder
                $id = [string]$modRecord.Id
                if ($id -notmatch '^\d{6,}$' -or [string]::IsNullOrWhiteSpace($folder) -or $folder -match '[\\/]' -or $folder -in @('.', '..')) { throw ('Unsafe recovery manifest entry: ' + $id + ' / ' + $folder) }
                $source = Join-Path $selected.Path $folder
                $destination = [IO.Path]::GetFullPath((Join-Path $serverRoot $folder))
                $parent = [IO.Path]::GetDirectoryName($destination).TrimEnd([char[]]@('\','/'))
                if (-not [string]::Equals($parent, $serverRoot, [StringComparison]::OrdinalIgnoreCase)) { throw ('Recovered mod target escaped the server directory: ' + $destination) }
                if (-not (Test-Path -LiteralPath $source -PathType Container)) { throw ('Recovery source folder is missing: ' + $source) }
                $vaultIntegrity = Test-FolderHashManifest -Path $source -ExpectedFiles @($modRecord.Files)
                if (-not $vaultIntegrity.Success) { throw ('Recovery Vault integrity check failed for ' + $folder + ': ' + $vaultIntegrity.Message + '. No server files were changed.') }
                if (Test-Path -LiteralPath $destination) { throw ('A folder already exists at the restore destination. No files were overwritten: ' + $destination) }
                Copy-DirectoryContentsSafe -Source $source -Destination $destination
                $restoredPaths.Add($destination)
                $verification = Compare-WorkshopAndServerFolder -SourcePath $source -ServerPath $destination
                if (-not $verification.Success) { throw ('Restored folder verification failed for ' + $folder + ': ' + $verification.Message) }
                $sameActive = @($script:Config.ActiveMods | Where-Object { [string]$_.Id -eq $id })
                $samePaused = @($script:Config.DisabledMods | Where-Object { [string]$_.Id -eq $id })
                foreach ($existing in @($sameActive) + @($samePaused)) {
                    if ([string]$existing.Folder -ne $folder) { throw ('Workshop ID ' + $id + ' is already registered to a different folder. Manual review is required.') }
                }
                $savedState = [string]$modRecord.State
                if ($savedState -notin @('Active','Paused')) { $savedState='Active' } # compatibility with old Recovery Vault manifests
                $newEntry = if ($sameActive.Count -gt 0) { $sameActive[0] } elseif ($samePaused.Count -gt 0) { $samePaused[0] } else { [pscustomobject]@{ Id=$id; Name=[string]$modRecord.Name; Folder=$folder; Added=(Get-Date).ToString('yyyy-MM-dd HH:mm:ss') } }
                $script:Config.ActiveMods = @($script:Config.ActiveMods | Where-Object { [string]$_.Id -ne $id })
                $script:Config.DisabledMods = @($script:Config.DisabledMods | Where-Object { [string]$_.Id -ne $id })
                if ($savedState -eq 'Paused') { $script:Config.DisabledMods = @($script:Config.DisabledMods) + @($newEntry) }
                else { $script:Config.ActiveMods = @($script:Config.ActiveMods) + @($newEntry) }
            }
            Save-Config -Object $script:Config
            $null = Write-ManagedLauncher
            Write-History -Action 'Restore removed mods' -Result 'Success' -Details ('RecoverySet=' + $selected.Path + '; SafetyBackup=' + $safetyBackup)
            Add-UiLog ('Restored ' + $removedMods.Count + ' mod folder(s) from Recovery Vault. The recovery copy was retained.') 'SUCCESS'
            Refresh-ManagedMods
            Refresh-LaunchPreview
            Refresh-Backups
        } catch {
            $restoreFailure = $_.Exception.Message
            $rollbackIssues = New-Object System.Collections.Generic.List[string]
            foreach ($restoredPath in $restoredPaths) {
                try { if (Test-Path -LiteralPath $restoredPath -PathType Container) { Remove-Item -LiteralPath $restoredPath -Recurse -Force -ErrorAction Stop } }
                catch { $rollbackIssues.Add('Could not remove incomplete restore folder ' + $restoredPath + ': ' + $_.Exception.Message) }
            }
            try {
                if (Test-Path -LiteralPath $configBackup -PathType Leaf) { Copy-Item -LiteralPath $configBackup -Destination $script:ConfigFile -Force -ErrorAction Stop }
                if ($launcherExisted) { Copy-Item -LiteralPath $launcherBackup -Destination $script:LauncherFile -Force -ErrorAction Stop }
                elseif (Test-Path -LiteralPath $script:LauncherFile -PathType Leaf) { Remove-Item -LiteralPath $script:LauncherFile -Force -ErrorAction Stop }
                $script:Config = Load-Config
            } catch { $rollbackIssues.Add('Settings/launcher rollback failed: ' + $_.Exception.Message) }
            if ($rollbackIssues.Count -gt 0) { throw ('Mod recovery failed: ' + $restoreFailure + '. Rollback needs attention: ' + ($rollbackIssues -join ' | ')) }
            throw ('Mod recovery failed; the original Recovery Vault copy is still available: ' + $restoreFailure)
        }
        return
    }

    $manifestPath = Join-Path $selected.Path 'backup_manifest.json'
    if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf)) { throw 'This is an automatic safety snapshot created before a change. It does not contain a Quick/Full manifest.' }
    $manifest=Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $confirm=[System.Windows.MessageBox]::Show("The following backup will be restored:`n$($selected.Name)`n`nEvery destination will be staged and hash-verified before the existing path is moved aside. A rollback copy is retained if commit succeeds. Continue?",'Confirm Transactional Restore',[System.Windows.MessageBoxButton]::YesNo,[System.Windows.MessageBoxImage]::Warning)
    if ($confirm -ne [System.Windows.MessageBoxResult]::Yes) { return }
    $safetyBackup=New-Backup -Type 'Quick'
    $serverRoot=[IO.Path]::GetFullPath([string]$script:Config.ServerPath).TrimEnd([char[]]@(92,47))
    $configExact=[IO.Path]::GetFullPath($script:ConfigFile)
    $launcherExact=[IO.Path]::GetFullPath($script:LauncherFile)
    $backupRoot=[IO.Path]::GetFullPath($selected.Path).TrimEnd([char[]]@(92,47))
    $transaction=New-Object System.Collections.Generic.List[object]
    $stamp=Get-Date -Format 'yyyyMMdd_HHmmss_fff'
    try {
        foreach ($entry in @($manifest.Entries)) {
            $relative=[string]$entry.Relative
            if ([string]::IsNullOrWhiteSpace($relative) -or [IO.Path]::IsPathRooted($relative) -or $relative -match '(^|[\\/])\.\.([\\/]|$)') { throw ('Unsafe backup entry path: '+$relative) }
            $source=[IO.Path]::GetFullPath((Join-Path $backupRoot $relative))
            if (-not $source.StartsWith($backupRoot+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) { throw ('Backup entry escaped its root: '+$relative) }
            $destination=[IO.Path]::GetFullPath([string]$entry.Destination)
            $insideServer=$destination.StartsWith($serverRoot+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)
            $isExactAllowed=($destination -eq $configExact -or $destination -eq $launcherExact)
            if (-not $insideServer -and -not $isExactAllowed) { throw ('Restore path outside approved server/manager locations was rejected: '+$destination) }
            if (-not (Test-Path -LiteralPath $source)) { throw ('Backup content is missing: '+$source) }
            $parent=Split-Path -Parent $destination
            if (-not (Test-Path -LiteralPath $parent -PathType Container)) { New-Item -ItemType Directory -Path $parent -Force | Out-Null }
            $stage=$destination+'.dayzum-stage-'+[guid]::NewGuid().ToString('N')
            $rollback=$destination+'.pre-restore-'+$stamp
            if (Test-Path -LiteralPath $stage) { throw ('Temporary staging path already exists: '+$stage) }
            if (Test-Path -LiteralPath $rollback) { throw ('Rollback path already exists: '+$rollback) }
            $transaction.Add([pscustomobject]@{Destination=$destination;Stage=$stage;Rollback=$rollback;HadOriginal=[bool](Test-Path -LiteralPath $destination);OriginalMoved=$false;NewPlaced=$false;IsDirectory=[bool]$entry.IsDirectory})
            if ([bool]$entry.IsDirectory) { Copy-DirectoryContentsSafe -Source $source -Destination $stage }
            else { Copy-Item -LiteralPath $source -Destination $stage -Force -ErrorAction Stop }
            $actual=@(Get-BackupContentManifest -Path $stage -IsDirectory ([bool]$entry.IsDirectory))
            if ($entry.PSObject.Properties.Name -contains 'Files' -and @($entry.Files).Count -gt 0) {
                if (-not (Test-BackupContentEqual -Expected @($entry.Files) -Actual $actual)) { throw ('SHA-256 verification failed for staged restore entry: '+$relative) }
            } else {
                # Legacy backups have no manifest hashes; compare backup source with staged copy.
                $sourceManifest=@(Get-BackupContentManifest -Path $source -IsDirectory ([bool]$entry.IsDirectory))
                if (-not (Test-BackupContentEqual -Expected $sourceManifest -Actual $actual)) { throw ('Legacy backup staged-copy verification failed: '+$relative) }
            }
        }
        # Commit each item only after all items have been copied and verified.
        foreach ($item in $transaction) {
            if ($item.HadOriginal) { Move-Item -LiteralPath $item.Destination -Destination $item.Rollback -ErrorAction Stop; $item.OriginalMoved=$true }
            Move-Item -LiteralPath $item.Stage -Destination $item.Destination -ErrorAction Stop
            $item.NewPlaced=$true
        }
        $script:Config=Load-Config
        # Strict pruning makes the restored config authoritative; preserve all custom BAT args.
        $null=Write-ManagedLauncher -PruneExistingModEntries
        Write-History -Action 'Restore backup' -Result 'Success' -Details ($selected.Path+'; retained rollback copies='+@($transaction|Where-Object {$_.OriginalMoved}).Count)
        Add-UiLog ('Backup restored and verified. Pre-restore rollback paths were retained alongside destinations. '+$selected.Name) 'SUCCESS'
        Refresh-ManagedMods; Refresh-LaunchPreview; Refresh-Dashboard
    } catch {
        $failure=$_.Exception.Message
        $rollbackErrors=New-Object System.Collections.Generic.List[string]
        for ($i=$transaction.Count-1; $i -ge 0; $i--) {
            $item=$transaction[$i]
            try {
                if ($item.NewPlaced -and (Test-Path -LiteralPath $item.Destination)) { Remove-Item -LiteralPath $item.Destination -Recurse -Force -ErrorAction Stop }
                if ($item.OriginalMoved -and (Test-Path -LiteralPath $item.Rollback)) { Move-Item -LiteralPath $item.Rollback -Destination $item.Destination -ErrorAction Stop }
                if (Test-Path -LiteralPath $item.Stage) { Remove-Item -LiteralPath $item.Stage -Recurse -Force -ErrorAction Stop }
            } catch { $rollbackErrors.Add($item.Destination+': '+$_.Exception.Message) }
        }
        try {
            $safetyLauncher=Join-Path (Join-Path $safetyBackup 'Manager') 'Start_DayZ_Managed_Server.bat'
            if (Test-Path -LiteralPath $safetyLauncher -PathType Leaf) { Copy-Item -LiteralPath $safetyLauncher -Destination $script:LauncherFile -Force -ErrorAction Stop }
            elseif (Test-Path -LiteralPath $script:LauncherFile -PathType Leaf) { Remove-Item -LiteralPath $script:LauncherFile -Force -ErrorAction Stop }
            $script:Config=Load-Config
        } catch { $rollbackErrors.Add('Config/launcher reload after rollback failed: '+$_.Exception.Message) }
        if ($rollbackErrors.Count -gt 0) { throw ('Backup restore failed: '+$failure+'. Rollback requires attention: '+($rollbackErrors -join ' | ')) }
        throw ('Backup restore failed and original destinations were rolled back: '+$failure)
    }

}

function Refresh-History {
    if (Test-Path -LiteralPath $script:HistoryFile) {
        $lines = @(Get-Content -LiteralPath $script:HistoryFile -Tail 250 -ErrorAction SilentlyContinue)
        $script:Controls.HistoryBox.Text = ($lines -join [Environment]::NewLine)
    } else { $script:Controls.HistoryBox.Text = 'No activity has been recorded yet.' }
}

function Set-NavVisualState {
    param(
        [System.Windows.Controls.Button]$Button,
        [bool]$IsActive
    )
    if ($null -eq $Button) { return }

    $targetColor = [System.Windows.Media.Color]::FromArgb(40, 55, 146, 134)
    $targetBorder = [System.Windows.Media.Color]::FromArgb(82, 103, 157, 150)
    if ($IsActive) {
        $targetColor = [System.Windows.Media.Color]::FromArgb(205, 24, 73, 70)
        $targetBorder = [System.Windows.Media.Color]::FromArgb(235, 101, 218, 197)
    }

    # A WPF Button.Background may be a SolidColorBrush OR a GradientBrush.
    # Only SolidColorBrush exposes ColorProperty. Do not call .Color on a
    # GradientBrush (the old code passed $null to SolidColorBrush::.new()).
    $Button.Opacity = if ($IsActive) { 1.0 } else { 0.90 }
    $Button.FontWeight = if ($IsActive) { [System.Windows.FontWeights]::Bold } else { [System.Windows.FontWeights]::SemiBold }

    $Button.Background = [System.Windows.Media.SolidColorBrush]::new($targetColor)
    $Button.BorderBrush = [System.Windows.Media.SolidColorBrush]::new($targetBorder)
}

function Set-ActivePage {
    param([string]$Page)
    foreach ($name in @('DashboardPanel','ModsPanel','WorkshopPanel','ReportsPanel','OperationsPanel','BackupsPanel','SettingsPanel')) {
        $script:Controls[$name].Visibility = [System.Windows.Visibility]::Collapsed
    }
    $activePagePanel = $script:Controls[$Page]
    $activePagePanel.Visibility = [System.Windows.Visibility]::Visible
    # Immediate page switch: no opacity/translate animations that can add layout work on slower systems.
    $activePagePanel.BeginAnimation([System.Windows.UIElement]::OpacityProperty, $null)
    $activePagePanel.Opacity = 1.0
    $activePagePanel.RenderTransform = [System.Windows.Media.Transform]::Identity
    $titles = @{ DashboardPanel='Overview'; ModsPanel='Mod Library'; WorkshopPanel='Workshop'; ReportsPanel='AI Advisor'; OperationsPanel='Operations Studio'; BackupsPanel='Recovery Vault'; SettingsPanel='Settings' }
    $script:Controls.PageTitle.Text = $titles[$Page]
    $nav = @{ DashboardPanel='NavDashboard'; ModsPanel='NavMods'; WorkshopPanel='NavWorkshop'; ReportsPanel='NavReports'; OperationsPanel='NavOperations'; BackupsPanel='NavBackups'; SettingsPanel='NavSettings' }
    $allNavNames = @($nav.Values) + @('NavServerControl','RightNavMods','RightNavWorkshop','RightNavDiagnostics','RightNavVault','RightNavSettings','TopDashboardButton','TopModsButton','TopServersButton','TopWorkshopButton','TopSettingsButton')
    $rightNavMap = @{ ModsPanel='RightNavMods'; WorkshopPanel='RightNavWorkshop'; ReportsPanel='RightNavDiagnostics'; BackupsPanel='RightNavVault'; SettingsPanel='RightNavSettings' }
    $activeNavNames = @($nav[$Page])
    $topNavMap = @{ DashboardPanel=@('TopDashboardButton'); ModsPanel=@('TopModsButton'); WorkshopPanel=@('TopWorkshopButton'); SettingsPanel=@('TopSettingsButton') }
    if ($topNavMap.ContainsKey($Page)) { $activeNavNames += $topNavMap[$Page] }
    if ($rightNavMap.ContainsKey($Page)) { $activeNavNames += $rightNavMap[$Page] }
    foreach ($navName in $allNavNames) {
        $button = $script:Controls[$navName]
        if ($null -eq $button) { continue }
        Set-NavVisualState -Button $button -IsActive ($activeNavNames -contains $navName)
    }
    if ($Page -eq 'ModsPanel') { Refresh-ManagedMods }
    if ($Page -eq 'BackupsPanel') { Refresh-Backups }
    if ($Page -eq 'ReportsPanel') { Refresh-History }
}

function Invoke-PageNavigation {
    param([string]$Page)
    try {
        Set-ActivePage -Page $Page
    } catch {
        $detail = 'Could not open ' + $Page + ': ' + $_.Exception.Message
        Add-UiLog $detail 'ERROR'
        try { Write-History -Action 'Page navigation' -Result 'Failed' -Details ($detail + ' | ' + $_.ScriptStackTrace) } catch { }
        try { [System.Windows.MessageBox]::Show($detail, 'DayZ Ultimate Manager - Navigation Error', [System.Windows.MessageBoxButton]::OK, [System.Windows.MessageBoxImage]::Error) | Out-Null } catch { }
    }
}

function Show-Error {
    param([string]$Message)
    Add-UiLog $Message 'ERROR'
    [System.Windows.MessageBox]::Show($Message,'Error',[System.Windows.MessageBoxButton]::OK,[System.Windows.MessageBoxImage]::Error) | Out-Null
}

function Set-FrozenVideoPlayback {
    param([bool]$Enabled)
    # DEV.12.6: the background is deliberately static. The parameter is retained
    # for compatibility with older settings handlers; it no longer enables motion.
    if (-not $script:BackgroundImage) { return }
    if (-not $script:BackgroundImageReady) {
        $imagePath = Join-Path $script:AssetsDir 'Economy_Skyline_Background.jpg'
        if (-not (Test-Path -LiteralPath $imagePath -PathType Leaf)) { Add-UiLog 'The Command Center background asset is missing.' 'WARN'; return }
        try {
            $bitmap = New-Object System.Windows.Media.Imaging.BitmapImage
            $bitmap.BeginInit()
            $bitmap.CacheOption = [System.Windows.Media.Imaging.BitmapCacheOption]::OnLoad
            $bitmap.CreateOptions = [System.Windows.Media.Imaging.BitmapCreateOptions]::IgnoreImageCache
            $bitmap.UriSource = [Uri]::new([IO.Path]::GetFullPath($imagePath))
            $bitmap.EndInit()
            $bitmap.Freeze()
            $script:BackgroundImage.Source = $bitmap
            $script:BackgroundImage.CacheMode = New-Object System.Windows.Media.BitmapCache
            [System.Windows.Media.RenderOptions]::SetBitmapScalingMode($script:BackgroundImage,[System.Windows.Media.BitmapScalingMode]::HighQuality)
            $script:BackgroundImageReady = $true
        } catch { Add-UiLog ('Could not load the static Command Center background: ' + $_.Exception.Message) 'WARN' }
    }
    $script:BackgroundImage.Opacity = 0.78
}

function Initialize-CinematicBackground {
    # Static background only. Animated aurora, floating particles, pulsing mist,
    # and all WPF animation clocks are intentionally removed for responsiveness.
    if ($script:SnowCanvas) { $script:SnowCanvas.Children.Clear(); $script:SnowCanvas.Visibility = [System.Windows.Visibility]::Collapsed }
    if ($script:SnowMist) { $script:SnowMist.BeginAnimation([System.Windows.UIElement]::OpacityProperty,$null); $script:SnowMist.Visibility = [System.Windows.Visibility]::Collapsed }
    $glow = $script:Window.FindName('PointerGlow')
    if ($glow) { $glow.Visibility = [System.Windows.Visibility]::Collapsed }
    $script:Snowflakes = New-Object System.Collections.ArrayList
    $script:AmbientLayers = New-Object System.Collections.ArrayList
}
function Set-BackgroundMotionState {
    # Legacy setting is pinned off so older configs cannot re-enable animation.
    $script:Controls.SnowEnabledCheck.IsChecked = $true
    $script:Controls.SnowEnabledCheck.IsEnabled = $false
    $script:Config | Add-Member -MemberType NoteProperty -Name 'BackgroundMotionEnabled' -Value $false -Force
    $script:Config | Add-Member -MemberType NoteProperty -Name 'SnowfallEnabled' -Value $false -Force
    Save-Config -Object $script:Config
    Set-FrozenVideoPlayback -Enabled $false
    Initialize-CinematicBackground
    Add-UiLog 'Static Command Center background enabled; background animation and pointer tracking remain disabled.' 'SUCCESS'
}


# Load configuration before showing the window.
try { $script:Config = Load-Config }
catch {
    throw ('Unable to load application configuration: ' + $_.Exception.Message)
}

if (-not [Environment]::Is64BitProcess) {
    throw 'The application requires 64-bit Windows PowerShell. The launcher should select the native 64-bit executable.'
}

if ($HeadlessWorkshopScan) {
    $workerExitCode = 0; $workerMessage = ''; $payload = $null
    try {
        if (-not (Test-Path -LiteralPath $script:WorkshopScanLockFile -PathType Leaf)) { throw 'The Workshop scan request was cancelled before the worker started.' }
        @{ ProcessId=$PID; Started=(Get-Date).ToString('o') } | ConvertTo-Json -Compress | Set-Content -LiteralPath $script:WorkshopScanLockFile -Encoding UTF8
        $state = Get-LiveWorkshopState
        $safeItems = @($state.Items | ForEach-Object {
            [pscustomobject]@{
                Name=[string]$_.Name; WorkshopID=[string]$_.WorkshopID; Status=[string]$_.Status; PBO=[int]$_.PBO
                Dependencies=[string]$_.Dependencies; IsListedInSubscribedItems=[bool]$_.IsListedInSubscribedItems
                IsSubscribed=[bool]$_.IsSubscribed; IsLocallyDisabledUnknown=[bool]$_.IsLocallyDisabledUnknown
                IsInstalled=[bool]$_.IsInstalled; NeedsUpdate=[bool]$_.NeedsUpdate
                IsDownloading=[bool]$_.IsDownloading; IsDownloadPending=[bool]$_.IsDownloadPending
                FolderReady=[bool]$_.FolderReady; SourcePath=[string]$_.SourcePath; PboNames=@($_.PboNames)
                MetaVerified=[bool]$_.MetaVerified; LocalFilesReady=[bool]$_.LocalFilesReady; ZeroPboCount=[int]$_.ZeroPboCount
                KeyCount=[int]$_.KeyCount; SignatureCount=[int]$_.SignatureCount
            }
        })
        $stateUncertainCount = @($safeItems | Where-Object { $_.IsLocallyDisabledUnknown }).Count
        $payload = [pscustomobject]@{ Success=$true; AppId=[uint32]$state.AppId; Count=[int]$state.Count; StateUncertainCount=[int]$stateUncertainCount; Dll=[string]$state.Dll; Items=$safeItems; Message='Scan complete'; Completed=(Get-Date).ToString('o') }
        $scanResult = if ($stateUncertainCount -gt 0) { 'Connected with state warnings' } else { 'Connected' }
        Write-History -Action 'Background Workshop scan' -Result $scanResult -Details ('Listed entries=' + $state.Count + '; state uncertain=' + $stateUncertainCount)
        $reportPath = Join-Path $script:ReportsDir ('Steam_Workshop_' + (Get-Date -Format 'yyyyMMdd_HHmmss') + '.txt')
        $lines = @('DAYZ LIVE STEAM WORKSHOP SCAN','Created: ' + (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'),'App ID: ' + $state.AppId,'Entries returned by Steam: ' + $state.Count,'Items with uncertain per-item state: ' + $stateUncertainCount,'')
        foreach ($row in $safeItems) { $lines += ('{0} | {1} | {2} | PBO={3} | Dependencies={4}' -f $row.Name,$row.WorkshopID,$row.Status,$row.PBO,$row.Dependencies) }
        Set-Content -LiteralPath $reportPath -Value $lines -Encoding UTF8
    } catch { $workerExitCode = 1; $workerMessage = $_.Exception.Message; Write-History -Action 'Background Workshop scan' -Result 'Failed' -Details $workerMessage; $payload = [pscustomobject]@{ Success=$false; Message=$workerMessage; Completed=(Get-Date).ToString('o') } }
    finally {
        if (-not $payload) { $payload = [pscustomobject]@{ Success=$false; Message='The scan worker ended without a result.'; Completed=(Get-Date).ToString('o') } }
        $temp = $script:WorkshopScanResultFile + '.tmp'
        try { $payload | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $temp -Encoding UTF8; Remove-Item -LiteralPath $script:WorkshopScanLockFile -Force -ErrorAction SilentlyContinue; Move-Item -LiteralPath $temp -Destination $script:WorkshopScanResultFile -Force }
        catch { Remove-Item -LiteralPath $script:WorkshopScanLockFile -Force -ErrorAction SilentlyContinue; try { $payload | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $script:WorkshopScanResultFile -Encoding UTF8 } catch { } }
    }
    exit $workerExitCode
}

if (-not [string]::IsNullOrWhiteSpace($HeadlessUpdateWorkshopMod)) {
    $workerExitCode = 0; $payload = $null
    try {
        if (-not (Test-Path -LiteralPath $script:WorkshopUpdateLockFile -PathType Leaf)) { throw 'The Workshop update request was cancelled before the worker started.' }
        @{ WorkshopId=$HeadlessUpdateWorkshopMod; ProcessId=$PID; Started=(Get-Date).ToString('o') } | ConvertTo-Json -Compress | Set-Content -LiteralPath $script:WorkshopUpdateLockFile -Encoding UTF8
        if (Test-ActiveModAddTaskLock -or (Test-HybridAIReviewLock)) { throw 'Another mod operation or Hybrid AI review is active. The update was not started.' }
        $payload = Invoke-WorkshopModUpdateCore -WorkshopId $HeadlessUpdateWorkshopMod
    } catch {
        $workerExitCode = 1; $message = $_.Exception.Message
        Write-History -Action 'Background Workshop update' -Result 'Failed' -Details ($HeadlessUpdateWorkshopMod + ' | ' + $message)
        $payload = [pscustomobject]@{ Success=$false; WorkshopId=$HeadlessUpdateWorkshopMod; Message=$message; Completed=(Get-Date).ToString('o') }
    } finally {
        if (-not $payload) { $payload = [pscustomobject]@{ Success=$false; WorkshopId=$HeadlessUpdateWorkshopMod; Message='The update worker ended without a result.'; Completed=(Get-Date).ToString('o') } }
        $temp = $script:WorkshopUpdateResultFile + '.tmp'
        try { $payload | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $temp -Encoding UTF8; Remove-Item -LiteralPath $script:WorkshopUpdateLockFile -Force -ErrorAction SilentlyContinue; Move-Item -LiteralPath $temp -Destination $script:WorkshopUpdateResultFile -Force }
        catch { Remove-Item -LiteralPath $script:WorkshopUpdateLockFile -Force -ErrorAction SilentlyContinue; try { $payload | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $script:WorkshopUpdateResultFile -Encoding UTF8 } catch { } }
    }
    exit $workerExitCode
}

if (-not [string]::IsNullOrWhiteSpace($HeadlessAddWorkshopMod)) {
    $workerExitCode = 0
    $workerMessage = ''
    try {
        if (-not (Test-Path -LiteralPath $script:ModAddLockFile -PathType Leaf)) { throw 'The mod-add request was cancelled before the worker started.' }
        $null = Get-LiveWorkshopState -OnlyWorkshopId $HeadlessAddWorkshopMod
        Add-SelectedWorkshopMod -WorkshopId $HeadlessAddWorkshopMod
        $workerMessage = 'Workshop mod ' + $HeadlessAddWorkshopMod + ' was added and registered successfully.'
    } catch {
        $workerExitCode = 1
        $workerMessage = $_.Exception.Message
        Write-History -Action 'Background mod add' -Result 'Failed' -Details ($HeadlessAddWorkshopMod + ' | ' + $workerMessage)
    } finally {
        $workerResult = [pscustomobject]@{ Success=($workerExitCode -eq 0); WorkshopId=$HeadlessAddWorkshopMod; Message=$workerMessage; Completed=(Get-Date).ToString('o') }
        try {
            $tempResult = $script:ModAddResultFile + '.tmp'
            $workerResult | ConvertTo-Json -Compress | Set-Content -LiteralPath $tempResult -Encoding UTF8
            Remove-Item -LiteralPath $script:ModAddLockFile -Force -ErrorAction SilentlyContinue
            Move-Item -LiteralPath $tempResult -Destination $script:ModAddResultFile -Force
        } catch {
            Remove-Item -LiteralPath $script:ModAddLockFile -Force -ErrorAction SilentlyContinue
            try { $workerResult | ConvertTo-Json -Compress | Set-Content -LiteralPath $script:ModAddResultFile -Encoding UTF8 } catch { }
        }
    }
    exit $workerExitCode
}

function Get-DayZUMModInventoryForAI {
    $records = [System.Collections.Generic.List[object]]::new()
    foreach ($group in @(
        [pscustomobject]@{ Items=@($script:Config.ActiveMods); IsActive=$true },
        [pscustomobject]@{ Items=@($script:Config.DisabledMods); IsActive=$false }
    )) {
        foreach ($entry in @($group.Items)) {
            if ($null -eq $entry) { continue }
            $id = [string]$entry.Id
            $folder = [string]$entry.Folder
            $safeFolder = -not [string]::IsNullOrWhiteSpace($folder) -and $folder -notmatch '[\\/]' -and $folder -notin @('.','..')
            $path = if ($safeFolder) { Join-Path $script:Config.ServerPath $folder } else { '' }
            $folderExists = ($path -and (Test-Path -LiteralPath $path -PathType Container))
            $info = $null
            if ($folderExists) { try { $info = Get-ModInfo -ModPath $path } catch { $info = $null } }
            $records.Add([pscustomobject]@{
                Id=$id; Name=$(if ($info -and $info.Name) { [string]$info.Name } else { [string]$entry.Name })
                Folder=$folder; Path=$path; IsActive=[bool]$group.IsActive; FolderExists=[bool]$folderExists
                MetadataAvailable=[bool]($info -and $info.MetaExists); PublishedId=$(if ($info) { [string]$info.PublishedId } else { '' })
                Dependencies=$(if ($info) { @($info.Dependencies) } else { @() })
                PboCount=$(if ($info) { [int]$info.PboCount } else { 0 })
                PboNames=$(if ($info) { @($info.PboFiles | ForEach-Object { [string]$_.Name }) } else { @() })
                ZeroPbos=$(if ($info) { @($info.ZeroPbos | ForEach-Object { [string]$_.Name }) } else { @() })
            })
        }
    }
    return $records.ToArray()
}

if ($HeadlessHybridAIReview) {
    $workerExitCode = 0
    $workerMessage = ''
    $workerPayload = $null
    try {
        if (-not (Test-Path -LiteralPath $script:AIReviewLockFile -PathType Leaf)) { throw 'The Hybrid AI review request was cancelled before the worker started.' }
        $workerLockTemp = $script:AIReviewLockFile + '.worker.tmp'
        @{ ProcessId=$PID; Started=(Get-Date).ToString('o') } | ConvertTo-Json -Compress | Set-Content -LiteralPath $workerLockTemp -Encoding UTF8
        Move-Item -LiteralPath $workerLockTemp -Destination $script:AIReviewLockFile -Force
        if (Test-ActiveModAddTaskLock) { throw 'A mod-add task is active. Hybrid AI review was not started.' }
        $paths = @(Get-LatestDiagnosticFiles | ForEach-Object { [string]$_.FullName })
        $analysis = Invoke-DayZUMRPTAnalysis -Paths $paths -OutputDirectory $script:ReportsDir -MaxFiles 12 -MaxFindings 240 -MaxFileSizeMB 64
        $inventoryRecords = @(Get-DayZUMModInventoryForAI)
        $conflictAudit = Invoke-DayZUMModConflictAnalysis -ModRecords $inventoryRecords
        $combinedFindings = @($analysis.Findings) + @($conflictAudit.Findings)
        $combinedSummary = [pscustomobject]@{
            Files=[int]$analysis.Summary.Files; FilesSkipped=[int]$analysis.Summary.FilesSkipped
            Blockers=([int]$analysis.Summary.Blockers + [int]$conflictAudit.Summary.Blockers)
            Warnings=([int]$analysis.Summary.Warnings + [int]$conflictAudit.Summary.Warnings)
            Info=([int]$analysis.Summary.Info + [int]$conflictAudit.Summary.Info)
            Findings=$combinedFindings.Count; InventoryFindings=[int]$conflictAudit.Summary.Findings
            ActiveMods=[int]$conflictAudit.Summary.ActiveMods; PausedMods=[int]$conflictAudit.Summary.PausedMods
        }
        foreach ($finding in @($analysis.Findings)) {
            if ($finding.RuleId -eq 'MISSING_PBO' -and -not [string]::IsNullOrWhiteSpace([string]$finding.EvidencePath)) {
                if (Test-Path -LiteralPath ([string]$finding.EvidencePath) -PathType Leaf) {
                    $finding | Add-Member -MemberType NoteProperty -Name CurrentEvidenceStatus -Value 'The referenced PBO exists now. The earlier kick may have happened before Workshop finished updating, or the launcher may have loaded a different mod copy.' -Force
                    $finding.Recommendation = 'The exact PBO path exists at the time of this review. Close DayZ, make sure Steam has completed all Workshop downloads, then launch through DayZ Launcher and use SETUP DLCs AND MODS AND JOIN. Do not copy or overwrite files manually.'
                } else {
                    $finding | Add-Member -MemberType NoteProperty -Name CurrentEvidenceStatus -Value 'The referenced PBO is still missing at the path recorded by the log.' -Force
                }
            }
        }
        $inventoryReportLines = @(
            ''; '=== REGISTERED MOD INVENTORY & CONFLICT REVIEW ==='
            ('Active mods: ' + $conflictAudit.Summary.ActiveMods + ' | Paused mods: ' + $conflictAudit.Summary.PausedMods)
            'Scope: local folders, meta.cpp numeric dependencies, PBO presence/size and duplicate PBO filenames.'
            'A shared PBO filename is only a low-confidence warning; it does not prove a runtime addon conflict.'
            $conflictAudit.Scope
        )
        foreach ($finding in @($conflictAudit.Findings)) {
            $inventoryReportLines += ('[' + $finding.Severity + '] ' + $finding.Title)
            $inventoryReportLines += ('Evidence: ' + $finding.Evidence)
            $inventoryReportLines += ('Recommendation: ' + $finding.Recommendation)
            $inventoryReportLines += ''
        }
        if ($analysis.ReportText -and (Test-Path -LiteralPath $analysis.ReportText -PathType Leaf)) { Add-Content -LiteralPath $analysis.ReportText -Value $inventoryReportLines -Encoding UTF8 }
        if ($analysis.ReportJson -and (Test-Path -LiteralPath $analysis.ReportJson -PathType Leaf)) {
            $reportObject = Get-Content -LiteralPath $analysis.ReportJson -Raw -Encoding UTF8 | ConvertFrom-Json
            $reportObject.Findings = @($combinedFindings)
            $reportObject.Summary = $combinedSummary
            $reportObject | ConvertTo-Json -Depth 18 | Set-Content -LiteralPath $analysis.ReportJson -Encoding UTF8
        }
        $maintenance = Invoke-DayZUMSafeMaintenance -AppRoot $script:AppRoot -MinimumAgeDays 1
        $workerPayload = [pscustomobject]@{
            Summary = $combinedSummary
            Findings = @($combinedFindings)
            SkippedFiles = @($analysis.SkippedFiles)
            ReportJson = $analysis.ReportJson
            ReportText = $analysis.ReportText
            Maintenance = $maintenance
        }
        $workerMessage = 'Local Hybrid AI review completed.'
    } catch {
        $workerExitCode = 1
        $workerMessage = $_.Exception.Message
    } finally {
        $result = [pscustomobject]@{
            Success = ($workerExitCode -eq 0)
            Message = $workerMessage
            Summary = $(if ($workerPayload) { $workerPayload.Summary } else { [pscustomobject]@{ Files=0; FilesSkipped=0; Blockers=0; Warnings=0; Info=0; Findings=0; InventoryFindings=0; ActiveMods=0; PausedMods=0 } })
            Findings = $(if ($workerPayload) { $workerPayload.Findings } else { @() })
            SkippedFiles = $(if ($workerPayload) { $workerPayload.SkippedFiles } else { @() })
            ReportJson = $(if ($workerPayload) { $workerPayload.ReportJson } else { '' })
            ReportText = $(if ($workerPayload) { $workerPayload.ReportText } else { '' })
            Maintenance = $(if ($workerPayload) { $workerPayload.Maintenance } else { [pscustomobject]@{ Status='NotRun'; Items=@() } })
            Completed = (Get-Date).ToString('o')
        }
        try {
            $resultTemp = $script:AIReviewResultFile + '.tmp'
            $result | ConvertTo-Json -Depth 14 | Set-Content -LiteralPath $resultTemp -Encoding UTF8
            Move-Item -LiteralPath $resultTemp -Destination $script:AIReviewResultFile -Force
        } catch {
            Remove-Item -LiteralPath ($script:AIReviewResultFile + '.tmp') -Force -ErrorAction SilentlyContinue
        }
        Remove-Item -LiteralPath $script:AIReviewLockFile -Force -ErrorAction SilentlyContinue
    }
    exit $workerExitCode
}

Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase, System.Xaml

[xml]$xaml = @'
<Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        xmlns:shell="clr-namespace:System.Windows.Shell;assembly=PresentationFramework"
        Title="DayZ Ultimate Manager | V4" Height="724" Width="1348" MinHeight="680" MinWidth="1180" WindowState="Maximized"
        WindowStyle="None" ResizeMode="CanResize" AllowsTransparency="False"
        WindowStartupLocation="CenterScreen" Background="#080F14" FlowDirection="LeftToRight" FontFamily="Segoe UI" UseLayoutRounding="True" SnapsToDevicePixels="True">
  <shell:WindowChrome.WindowChrome>
    <shell:WindowChrome CaptionHeight="0" ResizeBorderThickness="7" GlassFrameThickness="0" CornerRadius="0" UseAeroCaptionButtons="False"/>
  </shell:WindowChrome.WindowChrome>
  <Window.Resources>
    <SolidColorBrush x:Key="AccentBrush" Color="#62E4D5"/>
    <SolidColorBrush x:Key="AccentSoftBrush" Color="#183C43"/>
    <SolidColorBrush x:Key="TextBrush" Color="#F4F7F8"/>
    <SolidColorBrush x:Key="MutedBrush" Color="#A5B6BE"/>
    <SolidColorBrush x:Key="PanelBrush" Color="#D0101B26"/>
    <SolidColorBrush x:Key="PanelAltBrush" Color="#C0182A36"/>
    <SolidColorBrush x:Key="FrostEdgeBrush" Color="#6B75828A"/>
    <DropShadowEffect x:Key="CommandCenterAccentGlow" Color="#42D8CF" BlurRadius="12" ShadowDepth="0" Opacity="0.32"/>
    <LinearGradientBrush x:Key="FrostEdgeGradient" StartPoint="0,0" EndPoint="1,1"><GradientStop Color="#9BF6E9" Offset="0"/><GradientStop Color="#438F91" Offset="0.48"/><GradientStop Color="#304653" Offset="1"/></LinearGradientBrush>
    <LinearGradientBrush x:Key="FrostPanelBrush" StartPoint="0,0" EndPoint="1,1">
      <GradientStop Color="#D41B2D3A" Offset="0"/><GradientStop Color="#D113222D" Offset="0.52"/><GradientStop Color="#D00C1720" Offset="1"/>
    </LinearGradientBrush>
    <LinearGradientBrush x:Key="FrostRailBrush" StartPoint="0,0" EndPoint="1,1">
      <GradientStop Color="#E51A2B35" Offset="0"/><GradientStop Color="#E50B151D" Offset="1"/>
    </LinearGradientBrush>
    <LinearGradientBrush x:Key="FrostButtonBrush" StartPoint="0,0" EndPoint="0,1">
      <GradientStop Color="#344B55" Offset="0"/><GradientStop Color="#1D3038" Offset="0.48"/><GradientStop Color="#14232B" Offset="1"/>
    </LinearGradientBrush>
    <LinearGradientBrush x:Key="FrostPrimaryBrush" StartPoint="0,0" EndPoint="0,1">
      <GradientStop Color="#C7FFF3" Offset="0"/><GradientStop Color="#67DED0" Offset="0.45"/><GradientStop Color="#267F82" Offset="1"/>
    </LinearGradientBrush>
    <Style x:Key="FrostCard" TargetType="Border">
      <Setter Property="SnapsToDevicePixels" Value="True"/>
      <Setter Property="Effect"><Setter.Value><DropShadowEffect Color="#02080C" BlurRadius="9" ShadowDepth="2" Opacity="0.20"/></Setter.Value></Setter>
    </Style>
    <Style TargetType="TextBlock">
      <Setter Property="Foreground" Value="{StaticResource TextBrush}"/>
      <Setter Property="TextTrimming" Value="CharacterEllipsis"/>
    </Style>
    <Style TargetType="Button">
      <Setter Property="Foreground" Value="#F2FAFF"/><Setter Property="Background" Value="{StaticResource FrostButtonBrush}"/>
      <Setter Property="BorderBrush" Value="#587B7D"/><Setter Property="BorderThickness" Value="1"/>
      <Setter Property="Padding" Value="12,8"/><Setter Property="Margin" Value="3"/>
      <Setter Property="FontSize" Value="11"/><Setter Property="FontWeight" Value="SemiBold"/>
      <Setter Property="Cursor" Value="Hand"/><Setter Property="HorizontalContentAlignment" Value="Center"/>
      <Setter Property="VerticalContentAlignment" Value="Center"/>
      <Setter Property="Template"><Setter.Value>
        <ControlTemplate TargetType="Button">
          <Border x:Name="ButtonSurface" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="10" Padding="{TemplateBinding Padding}">
            <ContentPresenter HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}" VerticalAlignment="{TemplateBinding VerticalContentAlignment}" RecognizesAccessKey="True"/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="ButtonSurface" Property="BorderBrush" Value="#78E6D6"/><Setter TargetName="ButtonSurface" Property="Background" Value="#29464A"/></Trigger>
            <Trigger Property="IsPressed" Value="True"><Setter TargetName="ButtonSurface" Property="Opacity" Value="0.82"/></Trigger>
            <Trigger Property="IsEnabled" Value="False"><Setter TargetName="ButtonSurface" Property="Opacity" Value="0.42"/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value></Setter>
    </Style>
    <Style x:Key="NavButton" TargetType="Button" BasedOn="{StaticResource {x:Type Button}}">
      <Setter Property="HorizontalContentAlignment" Value="Left"/><Setter Property="Padding" Value="15,11"/>
      <Setter Property="Margin" Value="2,4"/><Setter Property="Background" Value="#C014242D"/>
      <Setter Property="BorderBrush" Value="#526672"/><Setter Property="FontSize" Value="12"/>
      <Setter Property="Height" Value="46"/>
    </Style>
    <Style x:Key="GaugeCardButton" TargetType="Button">
      <Setter Property="Background" Value="#A8172831"/><Setter Property="BorderBrush" Value="#405D65"/><Setter Property="BorderThickness" Value="1"/>
      <Setter Property="Padding" Value="7"/><Setter Property="Margin" Value="3"/><Setter Property="Cursor" Value="Hand"/>
      <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Button"><Border x:Name="GaugeSurface" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="11" Padding="{TemplateBinding Padding}"><ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/></Border><ControlTemplate.Triggers><Trigger Property="IsMouseOver" Value="True"><Setter TargetName="GaugeSurface" Property="Background" Value="#D01D393C"/><Setter TargetName="GaugeSurface" Property="BorderBrush" Value="#65DCCB"/></Trigger><Trigger Property="IsPressed" Value="True"><Setter TargetName="GaugeSurface" Property="Opacity" Value="0.82"/></Trigger><Trigger Property="IsEnabled" Value="False"><Setter TargetName="GaugeSurface" Property="Opacity" Value="0.42"/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter>
    </Style>
    <Style x:Key="PrimaryButton" TargetType="Button" BasedOn="{StaticResource {x:Type Button}}">
      <Setter Property="Background" Value="{StaticResource FrostPrimaryBrush}"/><Setter Property="Foreground" Value="#0A233A"/>
      <Setter Property="BorderBrush" Value="#D5F4FF"/><Setter Property="FontWeight" Value="Bold"/>
    </Style>
    <Style x:Key="DangerButton" TargetType="Button" BasedOn="{StaticResource {x:Type Button}}">
      <Setter Property="Background" Value="#412522"/><Setter Property="BorderBrush" Value="#87504A"/><Setter Property="Foreground" Value="#FFDCD4"/>
    </Style>
    <Style TargetType="TextBox">
      <Setter Property="Foreground" Value="#F1F7F5"/><Setter Property="Background" Value="#C60B171C"/>
      <Setter Property="BorderBrush" Value="#496166"/><Setter Property="BorderThickness" Value="1"/>
      <Setter Property="Padding" Value="9,7"/><Setter Property="Margin" Value="2,4"/>
      <Setter Property="CaretBrush" Value="#79E4D7"/><Setter Property="FontSize" Value="11"/>
    </Style>
    <Style TargetType="DataGrid">
      <Setter Property="Background" Value="#C10A141B"/><Setter Property="Foreground" Value="#EEF5F3"/>
      <Setter Property="BorderBrush" Value="#40565C"/><Setter Property="BorderThickness" Value="1"/>
      <Setter Property="RowBackground" Value="#162A31"/><Setter Property="AlternatingRowBackground" Value="#1B343A"/>
      <Setter Property="GridLinesVisibility" Value="Horizontal"/><Setter Property="HorizontalGridLinesBrush" Value="#334D54"/>
      <Setter Property="HeadersVisibility" Value="Column"/><Setter Property="CanUserAddRows" Value="False"/>
      <Setter Property="IsReadOnly" Value="True"/><Setter Property="AutoGenerateColumns" Value="True"/>
      <Setter Property="RowHeaderWidth" Value="0"/><Setter Property="Margin" Value="0,8,0,0"/>
      <Setter Property="AlternationCount" Value="2"/><Setter Property="EnableRowVirtualization" Value="True"/><Setter Property="EnableColumnVirtualization" Value="True"/><Setter Property="VirtualizingPanel.IsVirtualizing" Value="True"/><Setter Property="VirtualizingPanel.VirtualizationMode" Value="Recycling"/><Setter Property="ScrollViewer.CanContentScroll" Value="True"/><Setter Property="RowHeight" Value="36"/>
      <Setter Property="ColumnHeaderHeight" Value="34"/><Setter Property="FontSize" Value="11"/>
    </Style>
    <Style x:Key="ModNameCellText" TargetType="TextBlock">
      <Setter Property="FontSize" Value="13"/><Setter Property="FontWeight" Value="SemiBold"/><Setter Property="Foreground" Value="#F4FBFA"/><Setter Property="VerticalAlignment" Value="Center"/><Setter Property="TextTrimming" Value="CharacterEllipsis"/>
    </Style>
    <Style x:Key="WorkshopIdCellText" TargetType="TextBlock">
      <Setter Property="FontSize" Value="12"/><Setter Property="FontWeight" Value="SemiBold"/><Setter Property="Foreground" Value="#BFEDE5"/><Setter Property="VerticalAlignment" Value="Center"/>
    </Style>
    <Style TargetType="TabItem">
      <Setter Property="Foreground" Value="#EAF7F5"/><Setter Property="Background" Value="#172C34"/><Setter Property="Padding" Value="15,9"/><Setter Property="Margin" Value="2,0,2,0"/>
      <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="TabItem"><Border x:Name="TabSurface" Background="{TemplateBinding Background}" BorderBrush="#42636B" BorderThickness="1" CornerRadius="8,8,0,0" Padding="{TemplateBinding Padding}"><ContentPresenter ContentSource="Header" HorizontalAlignment="Center" VerticalAlignment="Center"/></Border><ControlTemplate.Triggers><Trigger Property="IsSelected" Value="True"><Setter TargetName="TabSurface" Property="Background" Value="#26504F"/><Setter TargetName="TabSurface" Property="BorderBrush" Value="#69D9CB"/></Trigger><Trigger Property="IsMouseOver" Value="True"><Setter TargetName="TabSurface" Property="BorderBrush" Value="#7EE7DA"/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter>
    </Style>
    <Style x:Key="ProfileCardItem" TargetType="ListBoxItem">
      <Setter Property="Padding" Value="0"/><Setter Property="Margin" Value="3,0,5,0"/><Setter Property="HorizontalContentAlignment" Value="Stretch"/><Setter Property="VerticalContentAlignment" Value="Center"/>
      <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ListBoxItem"><Border x:Name="ProfileCardSurface" Background="#1A303A" BorderBrush="#496670" BorderThickness="1" CornerRadius="9" Padding="14,9"><ContentPresenter HorizontalAlignment="Stretch" VerticalAlignment="Center"/></Border><ControlTemplate.Triggers><Trigger Property="IsSelected" Value="True"><Setter TargetName="ProfileCardSurface" Property="Background" Value="#26504F"/><Setter TargetName="ProfileCardSurface" Property="BorderBrush" Value="#6BDACB"/></Trigger><Trigger Property="IsMouseOver" Value="True"><Setter TargetName="ProfileCardSurface" Property="BorderBrush" Value="#78CDBF"/></Trigger><Trigger Property="IsEnabled" Value="False"><Setter TargetName="ProfileCardSurface" Property="Opacity" Value="0.55"/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter>
    </Style>
    <DataTemplate x:Key="ProfileCardTemplate"><StackPanel><TextBlock Text="{Binding}" FontSize="12" FontWeight="Bold" Foreground="#F1FBF8"/><TextBlock Text="SAVED LOADOUT" FontSize="8" FontWeight="SemiBold" Foreground="#8FCFC4" Margin="0,4,0,0"/></StackPanel></DataTemplate>
    <ItemsPanelTemplate x:Key="HorizontalProfileItemsPanel"><StackPanel Orientation="Horizontal"/></ItemsPanelTemplate>
    <Style TargetType="DataGridColumnHeader">
      <Setter Property="Background" Value="#243D43"/><Setter Property="Foreground" Value="#D8F2EC"/>
      <Setter Property="FontWeight" Value="SemiBold"/><Setter Property="Padding" Value="10,7"/>
      <Setter Property="BorderThickness" Value="0,0,0,1"/><Setter Property="BorderBrush" Value="#526B70"/>
    </Style>
    <Style TargetType="DataGridRow">
      <Setter Property="Foreground" Value="#EEF5F3"/><Setter Property="Background" Value="#172D33"/>
      <Setter Property="BorderBrush" Value="#344D53"/><Setter Property="BorderThickness" Value="0,0,0,1"/>
      <Style.Triggers>
        <Trigger Property="IsMouseOver" Value="True"><Setter Property="Background" Value="#24484A"/></Trigger>
        <Trigger Property="IsSelected" Value="True"><Setter Property="Background" Value="#23645D"/><Setter Property="Foreground" Value="#FFFFFF"/></Trigger>
      </Style.Triggers>
    </Style>
    <Style TargetType="DataGridCell"><Setter Property="BorderThickness" Value="0"/><Setter Property="Padding" Value="9,5"/></Style>
    <Style TargetType="CheckBox"><Setter Property="Foreground" Value="#D5ECFA"/><Setter Property="FontSize" Value="11"/><Setter Property="Margin" Value="3,7"/></Style>
    <Style TargetType="Slider"><Setter Property="Margin" Value="4,8"/><Setter Property="VerticalAlignment" Value="Center"/></Style>
    <Style x:Key="Eyebrow" TargetType="TextBlock"><Setter Property="Foreground" Value="#72D8CA"/><Setter Property="FontSize" Value="9"/><Setter Property="FontWeight" Value="Bold"/></Style>
    <Style x:Key="MutedText" TargetType="TextBlock"><Setter Property="Foreground" Value="#9DB0B5"/><Setter Property="FontSize" Value="10"/></Style>
    <Style x:Key="MetricValue" TargetType="TextBlock"><Setter Property="Foreground" Value="#F5FAF8"/><Setter Property="FontSize" Value="23"/><Setter Property="FontWeight" Value="Bold"/></Style>
  </Window.Resources>

  <Grid x:Name="AppShell" Margin="0" ClipToBounds="True">
    <Grid.ColumnDefinitions><ColumnDefinition Width="0.13*"/><ColumnDefinition Width="0.71*"/><ColumnDefinition Width="0.16*"/></Grid.ColumnDefinitions>
    <Grid.RowDefinitions><RowDefinition Height="58"/><RowDefinition Height="*"/></Grid.RowDefinitions>
    <Border x:Name="AppBackground" Grid.ColumnSpan="3" Grid.RowSpan="2" Background="#080F14" BorderThickness="0" CornerRadius="0"/>
    <Image x:Name="BackgroundImage" Grid.ColumnSpan="3" Grid.RowSpan="2" Stretch="UniformToFill" Opacity="0.78" IsHitTestVisible="False" RenderOptions.BitmapScalingMode="HighQuality"/>
    <Rectangle x:Name="BackgroundShade" Grid.ColumnSpan="3" Grid.RowSpan="2" Fill="#76030A10" IsHitTestVisible="False"/>
    <Rectangle Grid.ColumnSpan="3" Grid.RowSpan="2" Fill="#18050B0F" IsHitTestVisible="False"/>

    <!-- CUSTOM BORDERLESS TITLE BAR / GLOBAL NAVIGATION -->
    <Border x:Name="CustomTitleBar" Grid.Row="0" Grid.ColumnSpan="3" Background="#D0101D25" BorderBrush="#547879" BorderThickness="1" CornerRadius="0" Padding="9,5" Margin="0" Panel.ZIndex="20" shell:WindowChrome.IsHitTestVisibleInChrome="True">
      <Grid Background="Transparent">
        <Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
        <StackPanel x:Name="TitleBarDragRegion" Orientation="Horizontal" VerticalAlignment="Center" Margin="2,0,12,0" Cursor="SizeAll">
          <Border Width="32" Height="32" CornerRadius="9" Background="#24547A" BorderBrush="#8BE5D8" BorderThickness="1"><TextBlock Text="D" FontSize="22" FontWeight="Black" Foreground="#A1EDE2" HorizontalAlignment="Center" VerticalAlignment="Center"/></Border>
          <StackPanel VerticalAlignment="Center" Margin="8,0,0,0"><TextBlock Text="DayZ Ultimate Manager | V4" FontSize="12" FontWeight="Bold"/><TextBlock Text="ULTIMATE DAYZ MOD &amp; SERVER MANAGER" FontSize="8" Foreground="#A5B9BA" Margin="0,2,0,0"/></StackPanel>
        </StackPanel>
        <StackPanel Grid.Column="1" Orientation="Horizontal" HorizontalAlignment="Left" VerticalAlignment="Center">
          <TextBlock Text="DAYZ COMMAND CENTER  ·  MOD / SERVER CONTROL" Foreground="#9BCEC7" FontSize="9" FontWeight="SemiBold" VerticalAlignment="Center"/>
        </StackPanel>
        <StackPanel Visibility="Collapsed">
          <Button x:Name="TopDashboardButton"/><Button x:Name="TopModsButton"/><Button x:Name="TopServersButton"/><Button x:Name="TopWorkshopButton"/><Button x:Name="TopSettingsButton"/>
          <TextBlock x:Name="TopCpuText"/><TextBlock x:Name="TopRamText"/><TextBlock x:Name="TopDiskText"/>
        </StackPanel>
        <StackPanel Grid.Column="2" Orientation="Horizontal" VerticalAlignment="Center" Margin="6,0,0,0">
          <Button x:Name="MinimizeWindowButton" Content="—" Width="28" Height="26" Padding="0" Margin="2,0" ToolTip="Minimize" FontSize="12"/>
          <Button x:Name="MaximizeWindowButton" Content="❐" Width="28" Height="26" Padding="0" Margin="2,0" ToolTip="Maximize / Restore" FontSize="12"/>
          <Button x:Name="CloseWindowButton" Content="×" Width="28" Height="26" Padding="0" Margin="2,0" Background="#753D55" BorderBrush="#B98198" ToolTip="Close" FontSize="16"/>
        </StackPanel>
      </Grid>
    </Border>

    <!-- LEFT NAVIGATION -->
    <Border Grid.Column="0" Grid.Row="1" Background="{StaticResource FrostRailBrush}" BorderBrush="#557C7D" Style="{StaticResource FrostCard}" BorderThickness="1" CornerRadius="12" Padding="8" Margin="0,0,7,0">
      <Grid>
        <Grid.RowDefinitions><RowDefinition Height="*"/><RowDefinition Height="Auto"/></Grid.RowDefinitions>
        <StackPanel Grid.Row="0" Margin="0,5,0,0">
          <TextBlock Text="COMMAND CENTER" Foreground="#6FE5D6" FontSize="9" FontWeight="Bold" Margin="8,2,0,7"/>
          <Button x:Name="NavDashboard" Content="◈   Overview" Style="{StaticResource NavButton}" Background="#21413F" BorderBrush="#62D7C8"/>
          <TextBlock Text="SERVER MANAGEMENT" Foreground="#8299A3" FontSize="8" FontWeight="Bold" Margin="9,13,0,3"/>
          <Button x:Name="NavMods" Content="▦   Mod Library" Style="{StaticResource NavButton}"/>
          <Button x:Name="NavWorkshop" Content="◎   Workshop" Style="{StaticResource NavButton}"/>
          <TextBlock Text="INTELLIGENCE" Foreground="#8299A3" FontSize="8" FontWeight="Bold" Margin="9,13,0,3"/>
          <Button x:Name="NavReports" Content="✧   AI Advisor" Style="{StaticResource NavButton}"/>
          <Button x:Name="NavOperations" Content="⌘   Operations Studio" Style="{StaticResource NavButton}"/>
          <TextBlock Text="SYSTEM" Foreground="#8299A3" FontSize="8" FontWeight="Bold" Margin="9,13,0,3"/>
          <Button x:Name="NavBackups" Content="⬡   Recovery Vault" Style="{StaticResource NavButton}"/>
          <Button x:Name="NavSettings" Content="⚙   Settings" Style="{StaticResource NavButton}"/>
          <Button x:Name="AboutButton" Content="ⓘ   About" Style="{StaticResource NavButton}"/>
        </StackPanel>
        <Border Grid.Row="1" Background="#C0182A32" BorderBrush="#49636A" BorderThickness="1" CornerRadius="9" Padding="9" Margin="1,9,1,2">
          <StackPanel>
            <TextBlock Text="V4.0.0 · DEV.16.1.8" Foreground="#D8F2FF" FontSize="10" FontWeight="Bold"/>
            <TextBlock Text="Compact build · local control" Foreground="#9DBBCD" FontSize="8" Margin="0,3,0,0"/>
            <StackPanel Orientation="Horizontal" Margin="0,5,0,0"><Ellipse Width="6" Height="6" Fill="#36E7A2" VerticalAlignment="Center"/><TextBlock Text="  Ready for Windows QA" Foreground="#9DEBCB" FontSize="8"/></StackPanel>
          </StackPanel>
        </Border>
      </Grid>
    </Border>

    <!-- MAIN WORK AREA -->
    <Grid Grid.Column="1" Grid.Row="1" Margin="2,0,7,0">
      <Grid.RowDefinitions><RowDefinition Height="46"/><RowDefinition Height="*"/><RowDefinition Height="30"/></Grid.RowDefinitions>
      <Border Grid.Row="0" Background="#D014242D" BorderBrush="#3D6785" BorderThickness="1" CornerRadius="10" Padding="11,4" Margin="0,0,0,5">
        <Grid><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
          <StackPanel VerticalAlignment="Center">
            <TextBlock Text="DAYZ SERVER  /  CONTROL DESK" Style="{StaticResource Eyebrow}"/>
            <TextBlock x:Name="PageTitle" Text="Overview" FontSize="16" FontWeight="Bold" Margin="0,0,0,0"/>
          </StackPanel>
          <StackPanel Grid.Column="1" Orientation="Horizontal" VerticalAlignment="Center">
            <Border Background="#273C40" BorderBrush="#5B91B3" BorderThickness="1" CornerRadius="8" Padding="10,7">
              <StackPanel Orientation="Horizontal"><Ellipse Width="7" Height="7" Fill="#9DE4FF" Margin="0,0,7,0"/><TextBlock x:Name="TopStatus" Text="READY" Foreground="#D8F2FF" FontSize="9" FontWeight="Bold"/></StackPanel>
            </Border>
            <Button x:Name="RefreshButton" Content="↻  Refresh" Padding="12,7" Margin="7,0,0,0"/>
          </StackPanel>
        </Grid>
      </Border>

      <Grid Grid.Row="1">
        <!-- OVERVIEW -->
        <ScrollViewer x:Name="DashboardPanel" VerticalScrollBarVisibility="Auto" HorizontalScrollBarVisibility="Disabled">
          <StackPanel Margin="1,1,2,4">
            <Border Background="{StaticResource FrostPanelBrush}" BorderBrush="{StaticResource FrostEdgeGradient}" BorderThickness="1" CornerRadius="15" Padding="15" Margin="0,0,0,10" Style="{StaticResource FrostCard}">
              <Grid>
                <Grid.ColumnDefinitions><ColumnDefinition Width="1.04*"/><ColumnDefinition Width="1.96*"/></Grid.ColumnDefinitions>
                <StackPanel Grid.Column="0" VerticalAlignment="Center" Margin="2,0,12,0">
                  <TextBlock Text="COMMAND CONTROL" Foreground="#6FE5D6" FontSize="9" FontWeight="Bold"/>
                  <TextBlock x:Name="ServerStateText" Text="CHECKING" FontSize="28" FontWeight="Bold" Margin="0,8,0,0"/>
                  <TextBlock x:Name="ServerPidText" Text="Server process state" Foreground="#A8BAC2" FontSize="10" Margin="0,2,0,0" TextWrapping="Wrap"/>
                  <WrapPanel Margin="0,10,0,0">
                    <Border Background="#253A3F" CornerRadius="6" Padding="8,5" Margin="0,0,5,0"><TextBlock x:Name="PortText" Text="PORT 2302" Foreground="#D5F4EC" FontSize="9" FontWeight="Bold"/></Border>
                    <Border Background="#253A3F" CornerRadius="6" Padding="8,5" Margin="0,0,5,0"><TextBlock x:Name="ServerUptimeText" Text="UPTIME —" Foreground="#D5F4EC" FontSize="9"/></Border>
                    <Border Background="#253A3F" CornerRadius="6" Padding="8,5" Margin="0,0,5,0"><TextBlock x:Name="ServerMemoryText" Text="PROCESS RAM —" Foreground="#D5F4EC" FontSize="9"/></Border>
                    <Border Background="#253A3F" CornerRadius="6" Padding="8,5"><TextBlock x:Name="ServerCpuText" Text="PROCESS CPU —" Foreground="#D5F4EC" FontSize="9"/></Border>
                  </WrapPanel>
                  <WrapPanel Margin="0,10,0,0">
                    <Button x:Name="StartServerButton" Content="▶  START SERVER" Style="{StaticResource PrimaryButton}" Padding="12,8"/>
                    <Button x:Name="ScanQuickButton" Content="SCAN WORKSHOP" Padding="10,8"/>
                    <Button x:Name="OpenServerFolderButton" Content="SERVER FILES" Padding="9,8"/>
                    <Button x:Name="OpenReportsFolderButton" Content="REPORTS" Padding="9,8"/>
                  </WrapPanel>
                  <StackPanel Orientation="Horizontal" Margin="2,11,0,0" VerticalAlignment="Center">
                    <TextBlock Text="SYSTEM CHECK" Foreground="#91A8B2" FontSize="8" FontWeight="Bold" VerticalAlignment="Center"/>
                    <TextBlock x:Name="HealthScoreText" Text="NOT CHECKED" Foreground="#F5C46B" FontSize="9" FontWeight="Bold" Margin="8,0,7,0" VerticalAlignment="Center"/>
                    <Button x:Name="RunHealthCheckButton" Content="CHECK" Padding="8,4" Margin="0" FontSize="9"/>
                  </StackPanel>
                  <TextBlock x:Name="HealthSummaryText" Text="Run a quick local health check." Foreground="#91A6AE" FontSize="9" TextWrapping="Wrap" Margin="2,5,0,0"/>
                </StackPanel>
                <UniformGrid Grid.Column="1" Columns="4" Rows="1" VerticalAlignment="Center">
                  <Button x:Name="GaugeServerButton" Style="{StaticResource GaugeCardButton}" ToolTip="Basic local validation pass rate for active registered mods; not a guarantee of in-game compatibility.">
                    <StackPanel HorizontalAlignment="Center"><TextBlock Text="MOD HEALTH" Foreground="#9CB2BB" FontSize="9" FontWeight="Bold" HorizontalAlignment="Center"/><Grid Width="88" Height="88" Margin="0,5" UseLayoutRounding="True" SnapsToDevicePixels="True"><Ellipse Stroke="#3A4A51" StrokeThickness="7" Margin="6"/><Path x:Name="GaugeServerArc" Width="88" Height="88" Stretch="None" HorizontalAlignment="Center" VerticalAlignment="Center" Stroke="#53D7C7" StrokeThickness="7" StrokeStartLineCap="Round" StrokeEndLineCap="Round"/><TextBlock x:Name="GaugeServerValue" Text="—" FontSize="19" FontWeight="Bold" HorizontalAlignment="Center" VerticalAlignment="Center"/></Grid><TextBlock x:Name="GaugeServerCaption" Text="NO MOD DATA" Foreground="#8FA6AF" FontSize="8" FontWeight="Bold" HorizontalAlignment="Center"/></StackPanel>
                  </Button>
                  <Button x:Name="GaugeCpuButton" Style="{StaticResource GaugeCardButton}" ToolTip="Open performance analysis">
                    <StackPanel HorizontalAlignment="Center"><TextBlock Text="SERVER CPU" Foreground="#9CB2BB" FontSize="9" FontWeight="Bold" HorizontalAlignment="Center"/><Grid Width="88" Height="88" Margin="0,5" UseLayoutRounding="True" SnapsToDevicePixels="True"><Ellipse Stroke="#3A4A51" StrokeThickness="7" Margin="6"/><Path x:Name="GaugeCpuArc" Width="88" Height="88" Stretch="None" HorizontalAlignment="Center" VerticalAlignment="Center" Stroke="#53D7C7" StrokeThickness="7" StrokeStartLineCap="Round" StrokeEndLineCap="Round"/><TextBlock x:Name="GaugeCpuValue" Text="—" FontSize="19" FontWeight="Bold" HorizontalAlignment="Center" VerticalAlignment="Center"/></Grid><TextBlock x:Name="GaugeCpuCaption" Text="NO SAMPLE" Foreground="#8FA6AF" FontSize="8" FontWeight="Bold" HorizontalAlignment="Center"/></StackPanel>
                  </Button>
                  <Button x:Name="GaugeRamButton" Style="{StaticResource GaugeCardButton}" ToolTip="Open system performance details">
                    <StackPanel HorizontalAlignment="Center"><TextBlock Text="SYSTEM RAM" Foreground="#9CB2BB" FontSize="9" FontWeight="Bold" HorizontalAlignment="Center"/><Grid Width="88" Height="88" Margin="0,5" UseLayoutRounding="True" SnapsToDevicePixels="True"><Ellipse Stroke="#3A4A51" StrokeThickness="7" Margin="6"/><Path x:Name="GaugeRamArc" Width="88" Height="88" Stretch="None" HorizontalAlignment="Center" VerticalAlignment="Center" Stroke="#53D7C7" StrokeThickness="7" StrokeStartLineCap="Round" StrokeEndLineCap="Round"/><TextBlock x:Name="GaugeRamValue" Text="—" FontSize="19" FontWeight="Bold" HorizontalAlignment="Center" VerticalAlignment="Center"/></Grid><TextBlock x:Name="GaugeRamCaption" Text="USED MEMORY" Foreground="#8FA6AF" FontSize="8" FontWeight="Bold" HorizontalAlignment="Center"/></StackPanel>
                  </Button>
                  <Button x:Name="GaugeDiskButton" Style="{StaticResource GaugeCardButton}" ToolTip="Open server storage and configuration">
                    <StackPanel HorizontalAlignment="Center"><TextBlock Text="SERVER DISK" Foreground="#9CB2BB" FontSize="9" FontWeight="Bold" HorizontalAlignment="Center"/><Grid Width="88" Height="88" Margin="0,5" UseLayoutRounding="True" SnapsToDevicePixels="True"><Ellipse Stroke="#3A4A51" StrokeThickness="7" Margin="6"/><Path x:Name="GaugeDiskArc" Width="88" Height="88" Stretch="None" HorizontalAlignment="Center" VerticalAlignment="Center" Stroke="#53D7C7" StrokeThickness="7" StrokeStartLineCap="Round" StrokeEndLineCap="Round"/><TextBlock x:Name="GaugeDiskValue" Text="—" FontSize="19" FontWeight="Bold" HorizontalAlignment="Center" VerticalAlignment="Center"/></Grid><TextBlock x:Name="GaugeDiskCaption" Text="USED SPACE" Foreground="#8FA6AF" FontSize="8" FontWeight="Bold" HorizontalAlignment="Center"/></StackPanel>
                  </Button>
                </UniformGrid>
              </Grid>
            </Border>

            <UniformGrid Columns="4" Rows="1" Margin="0,0,0,10">
              <Border Background="{StaticResource FrostPanelBrush}" BorderBrush="{StaticResource FrostEdgeGradient}" BorderThickness="1" CornerRadius="10" Padding="13" Margin="2" Style="{StaticResource FrostCard}"><StackPanel><TextBlock Text="MOD LOADOUT" Style="{StaticResource Eyebrow}"/><TextBlock x:Name="ModCountText" Text="0 active · 0 paused" FontSize="19" FontWeight="Bold" Margin="0,7,0,1"/><TextBlock Text="Active / paused" Style="{StaticResource MutedText}"/></StackPanel></Border>
              <Border Background="{StaticResource FrostPanelBrush}" BorderBrush="{StaticResource FrostEdgeGradient}" BorderThickness="1" CornerRadius="10" Padding="13" Margin="2" Style="{StaticResource FrostCard}"><StackPanel><TextBlock Text="SYSTEM MEMORY" Style="{StaticResource Eyebrow}"/><TextBlock x:Name="RamText" Text="—" Style="{StaticResource MetricValue}" Margin="0,7,0,1"/><TextBlock x:Name="PageFileText" Text="Page file" Style="{StaticResource MutedText}"/></StackPanel></Border>
              <Border Background="{StaticResource FrostPanelBrush}" BorderBrush="{StaticResource FrostEdgeGradient}" BorderThickness="1" CornerRadius="10" Padding="13" Margin="2" Style="{StaticResource FrostCard}"><StackPanel><TextBlock Text="SERVER STORAGE" Style="{StaticResource Eyebrow}"/><TextBlock x:Name="DiskText" Text="—" Style="{StaticResource MetricValue}" Margin="0,7,0,1"/><TextBlock Text="Free space" Style="{StaticResource MutedText}"/></StackPanel></Border>
              <Border Background="{StaticResource FrostPanelBrush}" BorderBrush="{StaticResource FrostEdgeGradient}" BorderThickness="1" CornerRadius="10" Padding="13" Margin="2" Style="{StaticResource FrostCard}"><StackPanel><TextBlock Text="LATEST RPT" Style="{StaticResource Eyebrow}"/><TextBlock x:Name="LatestRptText" Text="Not found" FontSize="16" FontWeight="Bold" Margin="0,7,0,1"/><TextBlock Text="Most recent server log" Style="{StaticResource MutedText}"/></StackPanel></Border>
            </UniformGrid>

            <Grid Margin="0,0,0,10">
              <Grid.ColumnDefinitions><ColumnDefinition Width="1.06*"/><ColumnDefinition Width="0.94*"/></Grid.ColumnDefinitions>
              <Border Grid.Column="0" Background="{StaticResource FrostPanelBrush}" BorderBrush="{StaticResource FrostEdgeGradient}" BorderThickness="1" CornerRadius="12" Padding="13" Margin="0,0,5,0" Style="{StaticResource FrostCard}">
                <Grid><Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="*"/></Grid.RowDefinitions>
                  <TextBlock Text="HEALTH CHECKS" Style="{StaticResource Eyebrow}"/>
                  <Grid Grid.Row="1" Margin="0,8,0,0">
                    <DataGrid x:Name="HealthItemsGrid" AutoGenerateColumns="False" MinHeight="150" Margin="0">
                      <DataGrid.Columns><DataGridTextColumn Header="LEVEL" Binding="{Binding Severity}" Width="85"/><DataGridTextColumn Header="CHECK" Binding="{Binding Title}" Width="150"/><DataGridTextColumn Header="WHAT IT MEANS" Binding="{Binding Detail}" Width="*"/></DataGrid.Columns>
                    </DataGrid>
                    <TextBlock x:Name="HealthEmptyText" Text="NO HEALTH CHECK RUN YET  ·  Select CHECK to inspect server paths, Steam, memory, disk and logs." Foreground="#8FAEB8" FontSize="10" FontWeight="SemiBold" TextWrapping="Wrap" TextAlignment="Center" HorizontalAlignment="Center" VerticalAlignment="Center" Margin="25" IsHitTestVisible="False"/>
                  </Grid>
                </Grid>
              </Border>
              <Border Grid.Column="1" Background="{StaticResource FrostPanelBrush}" BorderBrush="{StaticResource FrostEdgeGradient}" BorderThickness="1" CornerRadius="12" Padding="13" Margin="5,0,0,0" Style="{StaticResource FrostCard}">
                <Grid><Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="*"/><RowDefinition Height="Auto"/></Grid.RowDefinitions>
                  <Grid><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions><TextBlock Text="SERVER START" Style="{StaticResource Eyebrow}"/><StackPanel Grid.Column="1" Orientation="Horizontal"><Button x:Name="RefreshLaunchPreviewButton" Content="REFRESH" Padding="8,5"/><Button x:Name="CopyLaunchPreviewButton" Content="COPY" Padding="8,5"/></StackPanel></Grid>
                  <Expander Grid.Row="1" Header="ADVANCED · LAUNCH COMMAND" Foreground="#A5B8BA" FontSize="9" Margin="0,8,0,8" IsExpanded="False"><TextBox x:Name="LaunchPreviewBox" IsReadOnly="True" AcceptsReturn="True" TextWrapping="Wrap" VerticalScrollBarVisibility="Auto" FontFamily="Consolas" FontSize="9" Height="125"/></Expander>
                  <TextBlock Grid.Row="2" Text="Ready · command is generated from the active loadout" Style="{StaticResource MutedText}"/>
                </Grid>
              </Border>
            </Grid>
            <Border Background="{StaticResource FrostPanelBrush}" BorderBrush="{StaticResource FrostEdgeGradient}" BorderThickness="1" CornerRadius="12" Padding="13" Style="{StaticResource FrostCard}">
              <Grid><Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="*"/></Grid.RowDefinitions>
                <TextBlock Text="RECENT ACTIVITY" Style="{StaticResource Eyebrow}"/>
                <TextBox x:Name="LogBox" Grid.Row="1" IsReadOnly="True" AcceptsReturn="True" TextWrapping="Wrap" VerticalScrollBarVisibility="Auto" FontFamily="Segoe UI" FontSize="10" MinHeight="82" MaxHeight="125" Margin="0,8,0,0"/>
              </Grid>
            </Border>
          </StackPanel>
        </ScrollViewer>

        <!-- MOD LIBRARY -->
        <Grid x:Name="ModsPanel" Visibility="Collapsed" Margin="1,1,2,3">
          <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="*"/></Grid.RowDefinitions>
          <Grid Grid.Row="0" Margin="2,2,2,10"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
            <StackPanel><TextBlock Text="MOD LIBRARY" Style="{StaticResource Eyebrow}"/><TextBlock Text="Find, inspect and manage your server mods" FontSize="21" FontWeight="Bold" Margin="0,3,0,0"/></StackPanel>
            <Button x:Name="RefreshModsButton" Grid.Column="1" Content="↻  REFRESH" VerticalAlignment="Center"/>
          </Grid>
          <Border Grid.Row="1" Background="{StaticResource FrostPanelBrush}" BorderBrush="#526B70" BorderThickness="1" CornerRadius="10" Padding="9" Margin="0,0,0,8" Style="{StaticResource FrostCard}">
            <Grid><Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
              <TextBlock Text="SEARCH MODS" Style="{StaticResource Eyebrow}" VerticalAlignment="Center" Margin="2,0,12,0"/>
              <TextBox x:Name="ModsSearchBox" Grid.Column="1" MinWidth="180" Height="32" VerticalContentAlignment="Center" ToolTip="Search words or use name:, id:, state:, status:, folder:, dep: or pbo:"/>
              <Button x:Name="ClearModsSearchButton" Grid.Column="2" Content="CLEAR" Padding="10,6" Margin="7,0,0,0"/>
            </Grid>
          </Border>
          <Border Grid.Row="2" Background="{StaticResource FrostPanelBrush}" BorderBrush="{StaticResource FrostEdgeGradient}" BorderThickness="1" CornerRadius="10" Padding="8" Margin="0,0,0,8" Style="{StaticResource FrostCard}">
            <WrapPanel>
              <Button x:Name="AddModFromLibraryButton" Content="＋  ADD FROM WORKSHOP" Style="{StaticResource PrimaryButton}"/>
              <Button x:Name="CheckCurrentModsButton" Content="CHECK MODS"/>
              <Button x:Name="AuditDependenciesButton" Content="DEPENDENCIES"/>
              <Button x:Name="EnableDisabledModsButton" Content="RESUME PAUSED" Background="#2A5051" BorderBrush="#6ACAB9"/>
              <Button x:Name="DisableSelectedModsButton" Content="PAUSE SELECTED"/>
              <Button x:Name="RemoveSelectedModsButton" Content="UNINSTALL" Style="{StaticResource DangerButton}"/>
              <Button x:Name="RemoveAllModsButton" Content="UNINSTALL ALL MODS" Style="{StaticResource DangerButton}" ToolTip="Uninstall every active and paused mod managed by this manager, after dependency review and verified Recovery Vault backups."/>
              <Button x:Name="OpenWorkshopFromModsButton" Content="OPEN WORKSHOP"/>
            </WrapPanel>
          </Border>
          <Border Grid.Row="3" Background="#C017303A" BorderBrush="#5A8C87" BorderThickness="1" CornerRadius="10" Padding="11" Margin="0,0,0,8" Style="{StaticResource FrostCard}">
            <Grid><Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/></Grid.RowDefinitions>
              <Grid><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions><StackPanel><TextBlock Text="MOD PROFILES" Style="{StaticResource Eyebrow}"/><TextBlock Text="Save and switch complete server loadouts safely" Style="{StaticResource MutedText}" Margin="0,3,0,0"/></StackPanel><TextBlock Grid.Column="1" Text="PVE  ·  PVP  ·  HARDCORE  ·  CUSTOM" Foreground="#B8DCD7" FontSize="9" FontWeight="SemiBold" VerticalAlignment="Center"/></Grid>
              <StackPanel Grid.Row="1" Margin="0,8,0,0">
                <ListBox x:Name="ModProfileCombo" Height="68" Background="Transparent" BorderThickness="0" ScrollViewer.HorizontalScrollBarVisibility="Auto" ScrollViewer.VerticalScrollBarVisibility="Disabled" ItemsPanel="{StaticResource HorizontalProfileItemsPanel}" ItemTemplate="{StaticResource ProfileCardTemplate}" ItemContainerStyle="{StaticResource ProfileCardItem}" ToolTip="Choose a saved server loadout profile"/>
                <Grid Margin="0,7,0,0"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="Auto"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
                  <TextBox x:Name="ModProfileNameBox" Height="36" FontSize="12" VerticalContentAlignment="Center" Margin="2,3" ToolTip="Enter a name for the new profile"/>
                  <Button x:Name="SaveModProfileButton" Grid.Column="1" Content="SAVE NEW" Padding="12,8"/>
                  <Button x:Name="ApplyModProfileButton" Grid.Column="2" Content="APPLY SELECTED" Padding="12,8" Style="{StaticResource PrimaryButton}"/>
                  <Button x:Name="DeleteModProfileButton" Grid.Column="3" Content="DELETE PROFILE" Padding="12,8" Style="{StaticResource DangerButton}" ToolTip="Delete the selected saved profile only; installed mods are not removed."/>
                </Grid>
              </StackPanel>
            </Grid>
          </Border>
          <Border Grid.Row="4" Background="{StaticResource FrostPanelBrush}" BorderBrush="{StaticResource FrostEdgeGradient}" BorderThickness="1" CornerRadius="11" Padding="12" Style="{StaticResource FrostCard}">
            <Grid><Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="*"/><RowDefinition Height="Auto"/></Grid.RowDefinitions>
              <Grid><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions><TextBlock Text="REGISTERED MODS · ACTIVE / PAUSED MODS" Style="{StaticResource Eyebrow}"/><TextBlock x:Name="ModSearchSummaryText" Grid.Column="1" Text="Search: name · ID · state · folder · dep:ID" Style="{StaticResource MutedText}"/></Grid>
              <DataGrid x:Name="ModsGrid" Grid.Row="1" SelectionMode="Extended" SelectionUnit="FullRow" AutoGenerateColumns="False" FontSize="12" RowHeight="54">
                <DataGrid.Columns>
                  <DataGridTemplateColumn Header="MOD / WORKSHOP ID" Width="2.15*">
                    <DataGridTemplateColumn.CellTemplate>
                      <DataTemplate>
                        <StackPanel VerticalAlignment="Center" Margin="2,2,2,2">
                          <TextBlock Text="{Binding Name}" FontSize="14" FontWeight="Bold" Foreground="#F4FBFA" TextTrimming="CharacterEllipsis"/>
                          <StackPanel Orientation="Horizontal" Margin="0,3,0,0">
                            <TextBlock Text="WORKSHOP ID  " FontSize="9" FontWeight="SemiBold" Foreground="#8EAEB7"/>
                            <TextBlock Text="{Binding WorkshopID}" FontSize="10" FontWeight="SemiBold" Foreground="#BFEDE5"/>
                          </StackPanel>
                        </StackPanel>
                      </DataTemplate>
                    </DataGridTemplateColumn.CellTemplate>
                  </DataGridTemplateColumn>
                  <DataGridTextColumn Header="STATE" Binding="{Binding State}" Width="135"/>
                  <DataGridTextColumn Header="HEALTH" Binding="{Binding Status}" Width="150"/>
                  <DataGridTextColumn Header="WORKSHOP PARITY" Binding="{Binding Parity}" Width="140"/>
                  <DataGridTextColumn Header="PBO" Binding="{Binding PBO}" Width="55"/>
                  <DataGridTextColumn Header="DEPENDENCIES" Binding="{Binding Dependencies}" Width="1.6*"/>
                  <DataGridTemplateColumn Header="ACTIONS" Width="290">
                    <DataGridTemplateColumn.CellTemplate>
                      <DataTemplate>
                        <StackPanel Orientation="Horizontal" HorizontalAlignment="Center" VerticalAlignment="Center">
                          <Button Content="UPDATE" Uid="UPDATE" Tag="{Binding}" Padding="8,5" Margin="2" FontSize="9" ToolTip="Update this registered mod from its verified Workshop copy"/>
                          <Button Uid="PAUSE" Tag="{Binding}" Padding="8,5" Margin="2" FontSize="9" ToolTip="Temporarily pause or resume this mod">
                            <Button.Style>
                              <Style TargetType="{x:Type Button}" BasedOn="{StaticResource {x:Type Button}}">
                                <Setter Property="Content" Value="PAUSE"/>
                                <Style.Triggers>
                                  <DataTrigger Binding="{Binding State}" Value="Temporarily disabled"><Setter Property="Content" Value="RESUME"/></DataTrigger>
                                </Style.Triggers>
                              </Style>
                            </Button.Style>
                          </Button>
                          <Button Content="UNINSTALL" Uid="UNINSTALL" Tag="{Binding}" Padding="8,5" Margin="2" FontSize="9" Style="{StaticResource DangerButton}" ToolTip="Remove the selected mod from the server after dependency review and backup"/>
                        </StackPanel>
                      </DataTemplate>
                    </DataGridTemplateColumn.CellTemplate>
                  </DataGridTemplateColumn>
                </DataGrid.Columns>
              </DataGrid>
              <Border Grid.Row="2" Background="#C51A3554" BorderBrush="{StaticResource FrostEdgeGradient}" BorderThickness="1" CornerRadius="10" Padding="9" Margin="0,9,0,0" Style="{StaticResource FrostCard}">
                <Grid><Grid.ColumnDefinitions><ColumnDefinition Width="1.15*"/><ColumnDefinition Width="2.85*"/></Grid.ColumnDefinitions>
                  <StackPanel VerticalAlignment="Center"><TextBlock Text="SELECTED MOD · QUICK ACTIONS" Style="{StaticResource Eyebrow}"/><TextBlock x:Name="ModActionNameText" Text="Select a mod to view its available actions" FontWeight="Bold" FontSize="15" Margin="0,5,0,2"/><TextBlock x:Name="ModActionStateText" Text="Context actions appear here." Style="{StaticResource MutedText}" TextWrapping="Wrap"/></StackPanel>
                  <WrapPanel Grid.Column="1" HorizontalAlignment="Right" VerticalAlignment="Center">
                    <Button x:Name="SelectedModDependencyButton" Content="DEPENDENCIES" IsEnabled="False"/>
                    <Button x:Name="SelectedModOpenFolderButton" Content="OPEN FOLDER" IsEnabled="False"/>
                    <Button x:Name="SelectedModDetailsButton" Content="DETAILS" IsEnabled="False"/>
                  </WrapPanel>
                  <StackPanel Visibility="Collapsed">
                    <Button x:Name="SelectedModUpdateButton" Content="UPDATE MOD" IsEnabled="False"/>
                    <Button x:Name="SelectedModPauseResumeButton" Content="PAUSE MOD" IsEnabled="False"/>
                    <Button x:Name="SelectedModUninstallButton" Content="UNINSTALL" IsEnabled="False" Style="{StaticResource DangerButton}"/>
                  </StackPanel>
                </Grid>
              </Border>
            </Grid>
          </Border>
        </Grid>

        <!-- WORKSHOP -->
        <Grid x:Name="WorkshopPanel" Visibility="Collapsed" Margin="1,1,2,3">
          <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="*"/><RowDefinition Height="Auto"/></Grid.RowDefinitions>
          <Grid Grid.Row="0" Margin="2,2,2,10"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions><StackPanel><TextBlock Text="STEAM WORKSHOP" Style="{StaticResource Eyebrow}"/><TextBlock Text="Discover, verify and add mods" FontSize="21" FontWeight="Bold" Margin="0,3,0,0"/></StackPanel><Button x:Name="ScanWorkshopButton" Grid.Column="1" Content="◎  SCAN WORKSHOP" Style="{StaticResource PrimaryButton}" VerticalAlignment="Center"/></Grid>
          <Border Grid.Row="1" Background="{StaticResource FrostPanelBrush}" BorderBrush="#526B70" BorderThickness="1" CornerRadius="10" Padding="9" Margin="0,0,0,8" Style="{StaticResource FrostCard}">
            <Grid><Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
              <TextBlock Text="FIND A MOD" Style="{StaticResource Eyebrow}" VerticalAlignment="Center" Margin="2,0,12,0"/>
              <TextBox x:Name="WorkshopSearchBox" Grid.Column="1" MinWidth="180" Height="32" VerticalContentAlignment="Center" ToolTip="Search local subscriptions with name:, id:, status: or dep:, or open Steam Workshop search"/>
              <Button x:Name="SearchWorkshopButton" Grid.Column="2" Content="SEARCH STEAM WORKSHOP" Style="{StaticResource PrimaryButton}" Padding="12,6" Margin="7,0,0,0"/>
            </Grid>
          </Border>
          <Border Grid.Row="2" Background="#C016303A" BorderBrush="{StaticResource FrostEdgeGradient}" BorderThickness="1" CornerRadius="10" Padding="10" Margin="0,0,0,8" Style="{StaticResource FrostCard}">
            <Grid>
              <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/></Grid.RowDefinitions>
              <Grid Grid.Row="0" Margin="2,0,2,7">
                <Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
                <TextBlock Text="SELECTED WORKSHOP MOD" Style="{StaticResource Eyebrow}" VerticalAlignment="Center" Margin="0,0,12,0"/>
                <TextBlock x:Name="WorkshopSelectionText" Grid.Column="1" Text="Select a Workshop item to add, update or inspect it." Style="{StaticResource MutedText}" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
              </Grid>
              <Grid Grid.Row="1">
                <Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="*"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
                <Button x:Name="AddSelectedModButton" Grid.Column="0" Content="＋  ADD TO SERVER" Height="40" IsEnabled="False" HorizontalAlignment="Stretch" Style="{StaticResource PrimaryButton}"/>
                <Button x:Name="UpdateSelectedModButton" Grid.Column="1" Content="↻  UPDATE SERVER COPY" Height="40" IsEnabled="False" HorizontalAlignment="Stretch"/>
                <Button x:Name="OpenWorkshopFolderButton" Grid.Column="2" Content="OPEN WORKSHOP FOLDER" Height="40" IsEnabled="False" HorizontalAlignment="Stretch"/>
              </Grid>
            </Grid>
          </Border>
          <Border Grid.Row="3" Background="{StaticResource FrostPanelBrush}" BorderBrush="{StaticResource FrostEdgeGradient}" BorderThickness="1" CornerRadius="11" Padding="12" Style="{StaticResource FrostCard}"><Grid><Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="*"/></Grid.RowDefinitions><TextBlock x:Name="WorkshopSummaryText" Text="Steam status · scan required" Foreground="#A9C5D8" FontSize="10"/><DataGrid x:Name="WorkshopGrid" Grid.Row="1" SelectionMode="Single" SelectionUnit="FullRow" AutoGenerateColumns="False" FontSize="13" RowHeight="48"><DataGrid.Columns><DataGridTextColumn Header="MOD NAME" Binding="{Binding Name}" Width="2.5*" ElementStyle="{StaticResource ModNameCellText}"/><DataGridTextColumn Header="WORKSHOP ID" Binding="{Binding WorkshopID}" Width="145" ElementStyle="{StaticResource WorkshopIdCellText}"/><DataGridTextColumn Header="STATUS" Binding="{Binding Status}" Width="190"/><DataGridTextColumn Header="PBO" Binding="{Binding PBO}" Width="60"/><DataGridTextColumn Header="DEPENDENCIES" Binding="{Binding Dependencies}" Width="2*"/></DataGrid.Columns></DataGrid></Grid></Border>
          <TextBlock Grid.Row="4" Text="Live Workshop results depend on Steam connectivity · subscribed items appear after SCAN" Style="{StaticResource MutedText}" Margin="4,9,0,0"/>
        </Grid>

        <!-- OPERATIONS STUDIO / DEV.14 ALL-IN-ONE -->
        <ScrollViewer x:Name="OperationsPanel" Visibility="Collapsed" VerticalScrollBarVisibility="Auto" HorizontalScrollBarVisibility="Disabled">
          <StackPanel Margin="1,1,2,4">
            <Grid Margin="2,2,2,9"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions><StackPanel><TextBlock Text="V4 OPERATIONS INTELLIGENCE" Style="{StaticResource Eyebrow}"/><TextBlock Text="Operations Studio" FontSize="22" FontWeight="Bold" Margin="0,3,0,0"/><TextBlock Text="Conflict intelligence · update safety · recovery · performance" Style="{StaticResource MutedText}" Margin="0,3,0,0"/></StackPanel><Border Grid.Column="1" Background="#243D43" BorderBrush="#547A77" BorderThickness="1" CornerRadius="8" Padding="11,7" VerticalAlignment="Center"><TextBlock Text="LOCAL · READ-FIRST" Foreground="#79E4D7" FontSize="9" FontWeight="Bold"/></Border></Grid>
            <Border Background="{StaticResource FrostPanelBrush}" BorderBrush="{StaticResource FrostEdgeGradient}" BorderThickness="1" CornerRadius="11" Padding="10" Margin="0,0,0,8" Style="{StaticResource FrostCard}">
              <StackPanel>
                <TextBlock Text="INTELLIGENCE TOOLS" Style="{StaticResource Eyebrow}" Margin="2,0,0,7"/>
                <WrapPanel>
                  <Button x:Name="OpsConflictMapButton" Content="MOD CONFLICT MAP" Style="{StaticResource PrimaryButton}"/>
                  <Button x:Name="OpsHealthPredictorButton" Content="HEALTH PREDICTOR"/>
                  <Button x:Name="OpsUpdateControlButton" Content="SMART UPDATE CONTROL"/>
                  <Button x:Name="OpsUpdateSimulatorButton" Content="SIMULATE SELECTED UPDATE"/>
                  <Button x:Name="OpsPerformanceButton" Content="DEEP PERFORMANCE"/>
                  <Button x:Name="OpsConfigStudioButton" Content="CONFIGURATION STUDIO"/>
                  <Button x:Name="OpsTimeMachineButton" Content="CREATE TIME-MACHINE POINT"/>
                  <Button x:Name="OpsAutoMaintenanceButton" Content="ENABLE DAILY MAINTENANCE"/>
                  <Button x:Name="OpsSupportPackageButton" Content="ONE-CLICK SUPPORT PACKAGE"/>
                  <Button x:Name="OpsCloneButton" Content="CREATE SERVER CLONE" Style="{StaticResource PrimaryButton}"/>
                  <Button x:Name="OpsIntelligenceDbButton" Content="UPDATE MOD INTELLIGENCE DB"/>
                </WrapPanel>
              </StackPanel>
            </Border>
            <Border Background="{StaticResource FrostPanelBrush}" BorderBrush="{StaticResource FrostEdgeGradient}" BorderThickness="1" CornerRadius="11" Padding="11" Style="{StaticResource FrostCard}">
              <Grid><Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="*"/></Grid.RowDefinitions><Grid><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions><StackPanel><TextBlock Text="LIVE ANALYSIS / ACTION OUTPUT" Style="{StaticResource Eyebrow}"/><TextBlock x:Name="OpsSummaryText" Text="Choose an Operations Studio tool to begin." Foreground="#D8F2FF" FontSize="11" FontWeight="SemiBold" Margin="0,4,0,0"/></StackPanel><Button x:Name="OpsOpenReportsButton" Grid.Column="1" Content="OPEN REPORTS" Padding="10,6" VerticalAlignment="Center"/></Grid><TextBox x:Name="OpsResultText" Grid.Row="1" Margin="0,9,0,0" Height="315" IsReadOnly="True" AcceptsReturn="True" TextWrapping="Wrap" VerticalScrollBarVisibility="Auto" HorizontalScrollBarVisibility="Auto" FontFamily="Consolas" FontSize="10" Background="#C9142B40" Foreground="#DDEFFC" BorderBrush="#557F9D" Padding="9" Text="Results from each tool will appear here. The tools are local-first. Destructive changes remain approval-gated."/>
              </Grid>
            </Border>
            <TextBlock Text="Scope note: health prediction is heuristic, update simulation compares local metadata/PBO manifests, and a server clone copies the full configured server folder plus a separate manager copy. Steam subscriptions are not changed." Style="{StaticResource MutedText}" TextWrapping="Wrap" Margin="5,8,5,2"/>
          </StackPanel>
        </ScrollViewer>

        <!-- AI ADVISOR / CLICKABLE FINDINGS -->
        <Grid x:Name="ReportsPanel" Visibility="Collapsed" Margin="1,1,2,3">
          <Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="*"/><RowDefinition Height="Auto"/></Grid.RowDefinitions>
          <Grid Grid.Row="0" Margin="2,2,2,10"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions><StackPanel><TextBlock Text="V4 INTELLIGENCE" Style="{StaticResource Eyebrow}"/><TextBlock Text="AI Advisor" FontSize="22" FontWeight="Bold" Margin="0,3,0,0"/></StackPanel><Border Grid.Column="1" Background="#243D43" BorderBrush="#547A77" BorderThickness="1" CornerRadius="8" Padding="11,7" VerticalAlignment="Center"><TextBlock Text="LOCAL ENGINE · PRIVATE" Foreground="#79E4D7" FontSize="9" FontWeight="Bold"/></Border></Grid>
          <Border Grid.Row="1" Background="{StaticResource FrostPanelBrush}" BorderBrush="#3C6B65" BorderThickness="1" CornerRadius="10" Padding="10" Margin="0,0,0,8" Style="{StaticResource FrostCard}"><Grid><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions><StackPanel VerticalAlignment="Center"><TextBlock x:Name="AIStatusText" Text="READY · No review has been run" Foreground="#C5E7F7" FontSize="10" FontWeight="SemiBold"/><TextBlock Text="RPT + client/server script logs · local only" Style="{StaticResource MutedText}" Margin="0,3,0,0"/></StackPanel><WrapPanel Grid.Column="1" VerticalAlignment="Center"><Button x:Name="RunHybridAIButton" Content="✧  RUN AI REVIEW" Style="{StaticResource PrimaryButton}"/><Button x:Name="RunSafeRepairsButton" Content="RUN SAFE REPAIRS" IsEnabled="False"/><Button x:Name="RunDiagnosticsButton" Content="SCAN LOGS"/><Button x:Name="OpenReportsButton" Content="REPORTS"/></WrapPanel></Grid></Border>
          <Grid Grid.Row="2"><Grid.ColumnDefinitions><ColumnDefinition Width="1.16*"/><ColumnDefinition Width="0.84*"/></Grid.ColumnDefinitions>
            <Border Grid.Column="0" Background="{StaticResource FrostPanelBrush}" BorderBrush="{StaticResource FrostEdgeGradient}" BorderThickness="1" CornerRadius="11" Padding="11" Margin="0,0,5,0" Style="{StaticResource FrostCard}"><Grid><Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="*"/></Grid.RowDefinitions><Grid><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions><TextBlock Text="FINDINGS" Style="{StaticResource Eyebrow}"/><TextBlock Grid.Column="1" Text="Select any item for the explanation" Style="{StaticResource MutedText}"/></Grid><DataGrid x:Name="AIResultsGrid" Grid.Row="1" AutoGenerateColumns="False" SelectionMode="Single" SelectionUnit="FullRow" FontSize="12" RowHeight="43"><DataGrid.Columns><DataGridTextColumn Header="LEVEL" Binding="{Binding Severity}" Width="86"/><DataGridTextColumn Header="AFFECTED MOD" Binding="{Binding ModDisplayName}" Width="1.25*" ElementStyle="{StaticResource ModNameCellText}"/><DataGridTextColumn Header="PROBLEM" Binding="{Binding Title}" Width="2*"/><DataGridTextColumn Header="REPEATS" Binding="{Binding Occurrences}" Width="74"/></DataGrid.Columns></DataGrid></Grid></Border>
            <Border Grid.Column="1" Background="{StaticResource FrostPanelBrush}" BorderBrush="#3C6B65" BorderThickness="1" CornerRadius="11" Padding="14" Margin="5,0,0,0" Style="{StaticResource FrostCard}"><Grid><Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="*"/><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/></Grid.RowDefinitions><TextBlock Text="PROBLEM SUMMARY" Style="{StaticResource Eyebrow}"/><ScrollViewer Grid.Row="1" VerticalScrollBarVisibility="Auto"><TextBlock x:Name="AIDetailText" Text="Run AI Review to inspect RPT, client script logs and crash text logs. Select a finding to see the evidence and safest next step." TextWrapping="Wrap" Foreground="#E7F5FF" FontSize="12" Margin="0,12,0,8"/></ScrollViewer><WrapPanel Grid.Row="2" Margin="0,5,0,2"><Button x:Name="AIOpenSourceButton" Content="OPEN SOURCE LOG" Padding="9,6"/><Button x:Name="AIPauseCandidateButton" Content="PAUSE MOD" Padding="9,6" IsEnabled="False" Style="{StaticResource DangerButton}"/><Button x:Name="AIUpdateCandidateButton" Content="UPDATE MOD" Padding="9,6" IsEnabled="False"/><Button x:Name="AIDeleteCandidateButton" Content="DELETE MOD" Padding="9,6" IsEnabled="False" Style="{StaticResource DangerButton}"/><Button x:Name="AIEnableDependencyButton" Content="ENABLE REQUIRED MOD" Padding="9,6" IsEnabled="False" Style="{StaticResource PrimaryButton}"/><Button x:Name="AICopyStepsButton" Content="COPY FIX STEPS" Padding="9,6"/></WrapPanel><TextBlock Grid.Row="3" Text="Safe steps are explained. Pausing a mod requires your approval; uninstall is never automatic." Foreground="#9ACCE6" FontSize="9" TextWrapping="Wrap" Margin="0,8,0,0"/></Grid></Border>
          </Grid>
          <Grid Grid.Row="3" Margin="0,8,0,0"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions><Button x:Name="RefreshHistoryButton" Content="REFRESH ACTIVITY" Grid.Column="1" Padding="9,6"/><Expander Header="TECHNICAL DETAILS &amp; RAW LOGS (OPTIONAL)" Foreground="#A5B8BA" FontSize="10" Grid.ColumnSpan="2" Margin="0,1,0,0" IsExpanded="False"><Grid Margin="0,6,0,0"><Grid.RowDefinitions><RowDefinition Height="*"/><RowDefinition Height="*"/></Grid.RowDefinitions><TextBox x:Name="ReportBox" Grid.Row="0" IsReadOnly="True" AcceptsReturn="True" TextWrapping="Wrap" VerticalScrollBarVisibility="Auto" FontFamily="Consolas" FontSize="9" Height="130"/><TextBox x:Name="HistoryBox" Grid.Row="1" IsReadOnly="True" AcceptsReturn="True" TextWrapping="Wrap" VerticalScrollBarVisibility="Auto" FontFamily="Consolas" FontSize="9" Height="90"/></Grid></Expander></Grid>
        </Grid>

        <!-- RECOVERY -->
        <Grid x:Name="BackupsPanel" Visibility="Collapsed" Margin="1,1,2,3"><Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="*"/></Grid.RowDefinitions>
          <Grid Grid.Row="0" Margin="2,2,2,10"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions><StackPanel><TextBlock Text="RECOVERY" Style="{StaticResource Eyebrow}"/><TextBlock Text="Backup Vault" FontSize="21" FontWeight="Bold" Margin="0,3,0,0"/></StackPanel><Button x:Name="RefreshBackupsButton" Grid.Column="1" Content="↻  REFRESH" VerticalAlignment="Center"/></Grid>
          <Border Grid.Row="1" Background="{StaticResource FrostPanelBrush}" BorderBrush="{StaticResource FrostEdgeGradient}" BorderThickness="1" CornerRadius="10" Padding="8" Margin="0,0,0,8" Style="{StaticResource FrostCard}"><WrapPanel><Button x:Name="QuickBackupButton" Content="QUICK BACKUP" Style="{StaticResource PrimaryButton}"/><Button x:Name="FullBackupButton" Content="FULL BACKUP"/><Button x:Name="RestoreBackupButton" Content="RESTORE SELECTED" Style="{StaticResource DangerButton}"/></WrapPanel></Border>
          <Border Grid.Row="2" Background="{StaticResource FrostPanelBrush}" BorderBrush="{StaticResource FrostEdgeGradient}" BorderThickness="1" CornerRadius="11" Padding="12" Style="{StaticResource FrostCard}"><Grid><Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="*"/></Grid.RowDefinitions><TextBlock Text="RECOVERY POINTS" Style="{StaticResource Eyebrow}"/><DataGrid x:Name="BackupsGrid" Grid.Row="1" AutoGenerateColumns="False"><DataGrid.Columns><DataGridTextColumn Header="BACKUP" Binding="{Binding Name}" Width="*"/><DataGridTextColumn Header="TYPE" Binding="{Binding Type}" Width="100"/><DataGridTextColumn Header="CREATED" Binding="{Binding Created}" Width="160"/><DataGridTextColumn Header="LOCATION" Binding="{Binding Path}" Width="*"/></DataGrid.Columns></DataGrid></Grid></Border>
        </Grid>

        <!-- SETTINGS / ORGANIZED CATEGORIES -->
        <ScrollViewer x:Name="SettingsPanel" Visibility="Collapsed" VerticalScrollBarVisibility="Auto" HorizontalScrollBarVisibility="Disabled">
          <StackPanel Margin="1,1,2,4">
            <Grid Margin="2,2,2,10"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions><StackPanel><TextBlock Text="SYSTEM CONTROL" Style="{StaticResource Eyebrow}"/><TextBlock Text="Settings &amp; Preferences" FontSize="22" FontWeight="Bold" Margin="0,3,0,0"/><TextBlock Text="Workspace, server connection, automation and safety" Style="{StaticResource MutedText}" Margin="0,3,0,0"/></StackPanel><Button x:Name="SaveSettingsButton" Grid.Column="1" Content="SAVE SETTINGS" Style="{StaticResource PrimaryButton}" VerticalAlignment="Center"/></Grid>
            <TabControl x:Name="SettingsTabs" Background="#111F28" Foreground="#EAF7F5" BorderBrush="#42636B" BorderThickness="1" Padding="8" MinHeight="430">
              <TabItem Header="APPEARANCE">
                <Grid Margin="5,12,5,5"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
                  <Border Grid.Column="0" Background="{StaticResource FrostPanelBrush}" BorderBrush="{StaticResource FrostEdgeGradient}" BorderThickness="1" CornerRadius="11" Padding="16" Margin="0,0,6,0" Style="{StaticResource FrostCard}">
                    <StackPanel><TextBlock Text="WORKSPACE APPEARANCE" Style="{StaticResource Eyebrow}"/><CheckBox x:Name="SnowEnabledCheck" Content="Static Command Center background · animations disabled" IsChecked="True" IsEnabled="False"/><TextBlock Text="A still Command Center image is used. Mouse tracking, parallax, particles and background frame timers remain disabled to keep the interface responsive." Style="{StaticResource MutedText}" TextWrapping="Wrap" Margin="4,0,0,6"/><TextBlock Text="INTERFACE BRIGHTNESS" Foreground="#D8F4EE" FontSize="10" Margin="3,14,3,0"/><Slider x:Name="BrightnessSlider" Minimum="35" Maximum="100" Value="58" TickFrequency="5" IsSnapToTickEnabled="False"/><TextBlock Text="Adjusts the static background brightness only." Style="{StaticResource MutedText}" Margin="4,0,0,0"/><Button x:Name="ResetAppearanceButton" Content="RESET APPEARANCE" HorizontalAlignment="Left" Margin="2,14,0,0" Padding="10,7"/></StackPanel>
                  </Border>
                  <Border Grid.Column="1" Background="{StaticResource FrostPanelBrush}" BorderBrush="{StaticResource FrostEdgeGradient}" BorderThickness="1" CornerRadius="11" Padding="16" Margin="6,0,0,0" Style="{StaticResource FrostCard}">
                    <StackPanel><TextBlock Text="AMBIENT AUDIO" Style="{StaticResource Eyebrow}"/><CheckBox x:Name="AmbientAudioCheck" Content="Enable soft background ambience" IsChecked="False"/><TextBlock Text="Optional original ambient loop · off by default" Style="{StaticResource MutedText}" TextWrapping="Wrap" Margin="4,0,0,6"/><TextBlock Text="VOLUME" Foreground="#D8F4EE" FontSize="10" Margin="3,14,3,0"/><Slider x:Name="AudioVolumeSlider" Minimum="0" Maximum="35" Value="10" TickFrequency="5"/><TextBlock Text="Audio is optional and never starts unless enabled." Style="{StaticResource MutedText}" Margin="4,0,0,0"/></StackPanel>
                  </Border>
                </Grid>
              </TabItem>
              <TabItem Header="SERVER &amp; PATHS">
                <Border Background="{StaticResource FrostPanelBrush}" BorderBrush="{StaticResource FrostEdgeGradient}" BorderThickness="1" CornerRadius="11" Padding="16" Margin="5,12,5,5" Style="{StaticResource FrostCard}">
                  <StackPanel><TextBlock Text="SERVER CONNECTION" Style="{StaticResource Eyebrow}"/><TextBlock Text="DayZ Server directory" Foreground="#D5ECE7" FontSize="10" Margin="3,12,0,0"/><TextBox x:Name="ServerPathBox"/><TextBlock Text="Steam Workshop content · App ID 221100" Foreground="#D5ECE7" FontSize="10" Margin="3,8,0,0"/><TextBox x:Name="WorkshopPathBox"/><Grid Margin="0,4,0,0"><Grid.ColumnDefinitions><ColumnDefinition Width="1.6*"/><ColumnDefinition Width="0.7*"/></Grid.ColumnDefinitions><StackPanel><TextBlock Text="DayZ Client directory" Foreground="#D5ECE7" FontSize="10" Margin="3,6,0,0"/><TextBox x:Name="ClientPathBox"/></StackPanel><StackPanel Grid.Column="1" Margin="8,0,0,0"><TextBlock Text="Server port" Foreground="#D5ECE7" FontSize="10" Margin="3,6,0,0"/><TextBox x:Name="PortBox" Width="140" HorizontalAlignment="Left"/></StackPanel></Grid><Grid Margin="0,4,0,0"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions><StackPanel><TextBlock Text="Server config file" Foreground="#D5ECE7" FontSize="10" Margin="3,6,0,0"/><TextBox x:Name="ServerConfigBox"/></StackPanel><StackPanel Grid.Column="1" Margin="8,0,0,0"><TextBlock Text="Profiles directory" Foreground="#D5ECE7" FontSize="10" Margin="3,6,0,0"/><TextBox x:Name="ProfilesPathBox"/></StackPanel></Grid><TextBlock Text="Save validates the server and Workshop folders before applying path changes." Style="{StaticResource MutedText}" Margin="4,10,0,0"/></StackPanel>
                </Border>
              </TabItem>
              <TabItem Header="AI &amp; SAFETY">
                <Grid Margin="5,12,5,5"><Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/></Grid.RowDefinitions>
                  <Border Background="{StaticResource FrostPanelBrush}" BorderBrush="{StaticResource FrostEdgeGradient}" BorderThickness="1" CornerRadius="11" Padding="16" Margin="0,0,0,8"><StackPanel><TextBlock Text="LOCAL AI DIAGNOSTICS" Style="{StaticResource Eyebrow}"/><TextBlock Text="AI Advisor reads local RPT and script log files. Findings show the linked mod only when the evidence identifies a registered Workshop ID; otherwise the item remains marked as unlinked." Foreground="#DCEFEB" FontSize="12" TextWrapping="Wrap" Margin="0,8,0,10"/><Button x:Name="SettingsOpenAIButton" Content="OPEN AI ADVISOR" Style="{StaticResource PrimaryButton}" HorizontalAlignment="Left"/></StackPanel></Border>
                  <Border Grid.Row="1" Background="#1A3035" BorderBrush="#4A7797" BorderThickness="1" CornerRadius="11" Padding="16"><StackPanel><TextBlock Text="HYBRID SAFETY POLICY" Foreground="#79E4D7" FontSize="9" FontWeight="Bold"/><TextBlock Text="Safe, narrowly scoped repairs may run after preview. Mod deletion, pause/resume, loadout changes, key changes and recovery restores require explicit confirmation. A diagnostic recommendation never performs a destructive action by itself." Foreground="#DCEFEB" FontSize="12" TextWrapping="Wrap" Margin="0,8,0,0"/></StackPanel></Border>
                </Grid>
              </TabItem>
              <TabItem Header="MAINTENANCE">
                <Grid Margin="5,12,5,5"><Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/></Grid.RowDefinitions>
                  <Border Background="{StaticResource FrostPanelBrush}" BorderBrush="{StaticResource FrostEdgeGradient}" BorderThickness="1" CornerRadius="11" Padding="16" Margin="0,0,0,8"><StackPanel><TextBlock Text="DAILY INTEGRITY CHECK" Style="{StaticResource Eyebrow}"/><TextBlock Text="Runs a local, non-destructive configuration and system health check at 03:00 while the manager is open. It does not stop the server, update mods, delete files or change Workshop subscriptions." Foreground="#DCEFEB" FontSize="12" TextWrapping="Wrap" Margin="0,8,0,10"/><Button x:Name="SettingsAutoMaintenanceButton" Content="ENABLE DAILY MAINTENANCE" HorizontalAlignment="Left"/></StackPanel></Border>
                  <Border Grid.Row="1" Background="{StaticResource FrostPanelBrush}" BorderBrush="{StaticResource FrostEdgeGradient}" BorderThickness="1" CornerRadius="11" Padding="16"><StackPanel><TextBlock Text="REPORTS &amp; RECOVERY" Style="{StaticResource Eyebrow}"/><TextBlock Text="Use the Operations Studio for Time Machine recovery points, support packages and background server clones. Full restores remain approval-gated." Foreground="#DCEFEB" FontSize="12" TextWrapping="Wrap" Margin="0,8,0,10"/><Button x:Name="SettingsOpenOperationsButton" Content="OPEN OPERATIONS STUDIO" HorizontalAlignment="Left"/></StackPanel></Border>
                </Grid>
              </TabItem>
            </TabControl>
          </StackPanel>
        </ScrollViewer>
      </Grid>
      <Border Grid.Row="2" Background="#0A2135" BorderBrush="#365D78" BorderThickness="1" CornerRadius="7" Padding="8,3" Margin="0,2,0,1" ClipToBounds="True"><Grid><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions><TextBlock x:Name="StatusText" Text="Ready" Foreground="#A1BED1" FontSize="9" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/><TextBlock Grid.Column="1" Text="LOCAL MODE  ·  V4 DEV.16.1.8" Foreground="#A0E4FF" FontSize="8" VerticalAlignment="Center" Margin="8,0,0,0"/></Grid></Border>
    </Grid>

    <!-- RIGHT AI CONTEXT RAIL -->
    <Border Grid.Column="2" Grid.Row="1" Background="{StaticResource FrostRailBrush}" BorderBrush="#557C7D" Style="{StaticResource FrostCard}" BorderThickness="1" CornerRadius="14" Padding="12" Margin="0,0,0,0">
      <Grid><Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="*"/><RowDefinition Height="Auto"/></Grid.RowDefinitions>
        <StackPanel Grid.Row="0" Margin="2,4,2,14"><TextBlock Text="FIELD ASSISTANT" Style="{StaticResource Eyebrow}"/><TextBlock Text="AI Copilot" FontSize="19" FontWeight="Bold" Margin="0,3,0,0"/><TextBlock Text="Your server, explained." Style="{StaticResource MutedText}" Margin="0,3,0,0"/></StackPanel>
        <Border Grid.Row="1" Background="#C21B2D37" BorderBrush="#5F9B91" BorderThickness="1" CornerRadius="11" Padding="12" Margin="1,0,1,10">
          <StackPanel><Grid><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions><TextBlock Text="LOCAL INTELLIGENCE" Foreground="#79E4D7" FontSize="9" FontWeight="Bold"/><Border Grid.Column="1" Background="#245C80" CornerRadius="5" Padding="6,3"><TextBlock Text="READY" Foreground="#D6F4FF" FontSize="8" FontWeight="Bold"/></Border></Grid>
            <TextBlock x:Name="RightAIStatusText" Text="No review yet" Foreground="#EFF8FF" FontSize="12" FontWeight="SemiBold" TextWrapping="Wrap" Margin="0,9,0,0"/>
            <Button x:Name="AIQuickRunButton" Content="✧  RUN AI REVIEW" Style="{StaticResource PrimaryButton}" HorizontalAlignment="Stretch" Margin="0,12,0,0" Padding="10,8"/>
            <Button x:Name="AIQuickOpenButton" Content="VIEW FINDINGS" HorizontalAlignment="Stretch" Margin="0,4,0,0" Padding="10,7"/>
          </StackPanel>
        </Border>
        <Border Grid.Row="2" Background="{StaticResource FrostPanelBrush}" BorderBrush="{StaticResource FrostEdgeGradient}" BorderThickness="1" CornerRadius="10" Padding="11" Margin="1,0,1,9" Style="{StaticResource FrostCard}">
          <StackPanel><TextBlock Text="SERVER STATUS" Style="{StaticResource Eyebrow}"/><TextBlock x:Name="RightServerStatusText" Text="CHECKING" FontSize="20" FontWeight="Bold" Margin="0,5,0,0"/><TextBlock x:Name="RightModCountText" Text="0 ACTIVE · 0 PAUSED" Foreground="#D5ECE7" FontSize="9" Margin="0,5,0,0"/><TextBlock x:Name="RightMemoryText" Text="MEMORY —" Foreground="#98B5C9" FontSize="9" Margin="0,3,0,0"/></StackPanel>
        </Border>
        <StackPanel Grid.Row="3">
          <Border Background="{StaticResource FrostPanelBrush}" BorderBrush="{StaticResource FrostEdgeGradient}" BorderThickness="1" CornerRadius="10" Padding="11" Margin="1,0,1,9" Style="{StaticResource FrostCard}"><StackPanel><TextBlock Text="MOD TASKS" Style="{StaticResource Eyebrow}"/><TextBlock x:Name="RightTaskText" Text="READY · NO ACTIVE JOB" Foreground="#EDF8FF" FontSize="10" FontWeight="SemiBold" TextWrapping="Wrap" Margin="0,7,0,0"/></StackPanel></Border>
          <Border Background="{StaticResource FrostPanelBrush}" BorderBrush="{StaticResource FrostEdgeGradient}" BorderThickness="1" CornerRadius="10" Padding="11" Margin="1,0,1,9" Style="{StaticResource FrostCard}"><StackPanel><TextBlock Text="LATEST EVENT" Style="{StaticResource Eyebrow}"/><TextBlock x:Name="RightActivityText" Text="Manager is ready." Foreground="#C2DDF0" FontSize="10" TextWrapping="Wrap" Margin="0,7,0,0"/></StackPanel></Border>
          <Border Background="#1A3035" BorderBrush="#4A7797" BorderThickness="1" CornerRadius="10" Padding="11" Margin="1,0,1,0"><StackPanel><TextBlock Text="SAFETY MODE" Foreground="#79E4D7" FontSize="9" FontWeight="Bold"/><TextBlock Text="Safe fixes may run automatically. Destructive changes always require your approval." Foreground="#9CB9CA" FontSize="9" TextWrapping="Wrap" Margin="0,6,0,0"/></StackPanel></Border>
        </StackPanel>
        <StackPanel Grid.Row="4" Margin="2,12,2,2"><Border Height="1" Background="#3F6685" Margin="0,0,0,9"/><TextBlock Text="DAYZ ULTIMATE MANAGER" Foreground="#9AE2FF" FontSize="8" FontWeight="Bold"/><TextBlock Text="V4 · Local control plane" Foreground="#85A5B9" FontSize="8" Margin="0,3,0,0"/></StackPanel>
      </Grid>
    </Border>
    <!-- Hidden compatibility shortcuts retained for existing navigation handlers. -->
    <StackPanel Grid.Column="2" Grid.Row="1" Visibility="Collapsed"><Button x:Name="NavServerControl"/><Button x:Name="RightNavMods"/><Button x:Name="RightNavWorkshop"/><Button x:Name="RightNavDiagnostics"/><Button x:Name="RightNavVault"/><Button x:Name="RightNavSettings"/></StackPanel>
  </Grid>
</Window>

'@

try {
    $reader = New-Object System.Xml.XmlNodeReader $xaml
    $script:Window = [Windows.Markup.XamlReader]::Load($reader)
} catch {
    throw ('Unable to create the WPF interface: ' + $_.Exception.Message)
}

$names = @('PageTitle','TopStatus','RefreshButton','TopDashboardButton','TopModsButton','TopServersButton','TopWorkshopButton','TopSettingsButton','TopCpuText','TopRamText','TopDiskText','NavServerControl','AboutButton','MinimizeWindowButton','MaximizeWindowButton','CloseWindowButton','TitleBarDragRegion','NavDashboard','NavMods','NavWorkshop','NavReports','NavBackups','NavSettings','DashboardPanel','ModsPanel','WorkshopPanel','ReportsPanel','BackupsPanel','SettingsPanel','ServerStateText','ServerPidText','ServerUptimeText','ServerMemoryText','ServerCpuText','LatestRptText','HealthScoreText','HealthSummaryText','HealthItemsGrid','RunHealthCheckButton','LaunchPreviewBox','RefreshLaunchPreviewButton','CopyLaunchPreviewButton','ModCountText','RamText','PageFileText','DiskText','PortText','StartServerButton','ScanQuickButton','OpenServerFolderButton','OpenReportsFolderButton','LogBox','RefreshModsButton','CheckCurrentModsButton','AuditDependenciesButton','EnableDisabledModsButton','DisableSelectedModsButton','RemoveSelectedModsButton','RemoveAllModsButton','OpenWorkshopFromModsButton','ModsGrid','ModsSearchBox','ClearModsSearchButton','ModSearchSummaryText','ScanWorkshopButton','AddSelectedModButton','UpdateSelectedModButton','OpenWorkshopFolderButton','WorkshopSummaryText','WorkshopGrid','WorkshopSearchBox','SearchWorkshopButton','RunDiagnosticsButton','RunHybridAIButton','RunSafeRepairsButton','AIStatusText','AIResultsGrid','AIDetailText','AICopyStepsButton','AIOpenSourceButton','AIPauseCandidateButton','AIEnableDependencyButton','ModActionNameText','ModActionStateText','SelectedModOpenFolderButton','SelectedModUpdateButton','SelectedModPauseResumeButton','SelectedModDependencyButton','SelectedModUninstallButton','SelectedModDetailsButton','WorkshopSelectionText','OpenReportsButton','RefreshHistoryButton','ReportBox','HistoryBox','QuickBackupButton','FullBackupButton','RestoreBackupButton','RefreshBackupsButton','BackupsGrid','ServerPathBox','WorkshopPathBox','ClientPathBox','ServerConfigBox','ProfilesPathBox','PortBox','SnowEnabledCheck','BrightnessSlider','AmbientAudioCheck','AudioVolumeSlider','ResetAppearanceButton','SaveSettingsButton','StatusText','RightNavMods','RightNavWorkshop','RightNavDiagnostics','RightNavVault','RightNavSettings','RightServerStatusText','RightModCountText','RightMemoryText','RightTaskText','RightActivityText','RightAIStatusText','AIQuickRunButton','AIQuickOpenButton','ModProfileCombo','ModProfileNameBox','SaveModProfileButton','ApplyModProfileButton','DeleteModProfileButton','NavOperations','OperationsPanel','OpsConflictMapButton','OpsHealthPredictorButton','OpsUpdateControlButton','OpsUpdateSimulatorButton','OpsPerformanceButton','OpsConfigStudioButton','OpsTimeMachineButton','OpsAutoMaintenanceButton','OpsSupportPackageButton','OpsCloneButton','OpsIntelligenceDbButton','OpsOpenReportsButton','OpsSummaryText','OpsResultText','GaugeServerButton','GaugeCpuButton','GaugeRamButton','GaugeDiskButton','GaugeServerArc','GaugeCpuArc','GaugeRamArc','GaugeDiskArc','GaugeServerValue','GaugeCpuValue','GaugeRamValue','GaugeDiskValue','GaugeServerCaption','GaugeCpuCaption','GaugeRamCaption','GaugeDiskCaption','AddModFromLibraryButton','AIUpdateCandidateButton','AIDeleteCandidateButton','SettingsOpenAIButton','SettingsAutoMaintenanceButton','SettingsOpenOperationsButton','HealthEmptyText')
foreach ($name in $names) { $script:Controls[$name] = $script:Window.FindName($name) }
$script:SnowCanvas = $script:Window.FindName('SnowCanvas')
$script:SnowMist = $script:Window.FindName('SnowMist')
$script:AppBackground = $script:Window.FindName('AppBackground')
$script:BackgroundImage = $script:Window.FindName('BackgroundImage')
$script:BackgroundVideo = $null
$script:BackgroundShade = $script:Window.FindName('BackgroundShade')
$script:BackgroundVideoReady = $false
$script:BackgroundImageReady = $false
$script:AmbientPlayer = $null
$script:Snowflakes = New-Object System.Collections.ArrayList
$script:ParallaxState = $null
$iconPath = Join-Path $script:AssetsDir 'dayzum-emblem.ico'
if (Test-Path -LiteralPath $iconPath -PathType Leaf) {
    try {
        $iconImage = New-Object System.Windows.Media.Imaging.BitmapImage
        $iconImage.BeginInit()
        $iconImage.CacheOption = [System.Windows.Media.Imaging.BitmapCacheOption]::OnLoad
        $iconImage.UriSource = [Uri]::new([IO.Path]::GetFullPath($iconPath))
        $iconImage.EndInit()
        $iconImage.Freeze()
        $script:Window.Icon = $iconImage
    } catch { }
}
# DEV.10 high-resolution frozen command-center video is loaded by the background controller below.


function Set-UiBrightness {
    param([double]$Value)
    if ($null -eq $script:AppBackground) { return }
    $clamped = [Math]::Max(35.0,[Math]::Min(100.0,$Value))
    $normalized = ($clamped - 35.0) / 65.0
    $r = [byte][Math]::Min(18,[Math]::Max(5,[Math]::Round(6 + (5 * $normalized))))
    $g = [byte][Math]::Min(31,[Math]::Max(12,[Math]::Round(17 + (7 * $normalized))))
    $b = [byte][Math]::Min(48,[Math]::Max(24,[Math]::Round(31 + (12 * $normalized))))
    $script:AppBackground.Background = [System.Windows.Media.SolidColorBrush]::new([System.Windows.Media.Color]::FromRgb($r,$g,$b))
    if ($script:BackgroundImage) { $script:BackgroundImage.Opacity = 0.58 + (0.18 * $normalized) }
    if ($script:BackgroundShade) { $script:BackgroundShade.Opacity = 0.74 - (0.12 * $normalized) }
}

function Set-AmbientAudioState {
    $enabled = ($script:Controls.AmbientAudioCheck.IsChecked -eq $true)
    $audioPath = Join-Path $script:AssetsDir 'ambient-loop.wav'
    if (-not $enabled) {
        if ($script:AmbientPlayer) { try { $script:AmbientPlayer.Stop(); $script:AmbientPlayer.Close() } catch { }; $script:AmbientPlayer = $null }
        if ($script:Controls.StatusText) { $script:Controls.StatusText.Text = 'Ambient audio is off.' }
        return
    }
    if (-not (Test-Path -LiteralPath $audioPath -PathType Leaf)) {
        $script:Controls.AmbientAudioCheck.IsChecked = $false
        throw 'The optional ambient audio file is missing from Assets. Audio remains disabled.'
    }
    try {
        if ($null -eq $script:AmbientPlayer) {
            $script:AmbientPlayer = New-Object System.Windows.Media.MediaPlayer
            $script:AmbientPlayer.Add_MediaEnded({
                if ($script:Controls.AmbientAudioCheck -and $script:Controls.AmbientAudioCheck.IsChecked -eq $true -and $script:AmbientPlayer) {
                    $script:AmbientPlayer.Position = [TimeSpan]::Zero
                    $script:AmbientPlayer.Play()
                }
            })
            $script:AmbientPlayer.Add_MediaOpened({
                if ($script:AmbientPlayer -and $script:Controls.AmbientAudioCheck.IsChecked -eq $true) {
                    $script:AmbientPlayer.Volume = [Math]::Max(0.0,[Math]::Min(0.35,([double]$script:Controls.AudioVolumeSlider.Value / 100.0)))
                    $script:AmbientPlayer.Play()
                }
            })
            $script:AmbientPlayer.Add_MediaFailed({ if ($script:Controls.StatusText) { $script:Controls.StatusText.Text = 'Ambient audio could not be played.' } })
        }
        $script:AmbientPlayer.Volume = [Math]::Max(0.0,[Math]::Min(0.35,([double]$script:Controls.AudioVolumeSlider.Value / 100.0)))
        $script:AmbientPlayer.Open([Uri]::new([IO.Path]::GetFullPath($audioPath)))
        if ($script:Controls.StatusText) { $script:Controls.StatusText.Text = 'Soft ambient audio enabled.' }
    } catch {
        $script:Controls.AmbientAudioCheck.IsChecked = $false
        if ($script:AmbientPlayer) { try { $script:AmbientPlayer.Close() } catch { }; $script:AmbientPlayer = $null }
        throw ('Unable to start ambient audio: ' + $_.Exception.Message)
    }
}

function Update-AIFindingDetails {
    $finding = $script:Controls.AIResultsGrid.SelectedItem
    if ($null -eq $finding) {
        foreach ($name in @('AIPauseCandidateButton','AIUpdateCandidateButton','AIDeleteCandidateButton','AIEnableDependencyButton')) { if ($script:Controls[$name]) { $script:Controls[$name].IsEnabled = $false } }
        return
    }
    $confidence = 'Not scored'
    if ($finding.PSObject.Properties.Name -contains 'Confidence') { $confidence = [string][Math]::Round(([double]$finding.Confidence * 100),0) + '% heuristic evidence score (not a probability)' }
    $modDisplay = if (-not [string]::IsNullOrWhiteSpace([string]$finding.ModDisplayName)) { [string]$finding.ModDisplayName } else { 'Unlinked / server-level' }
    $occurrences = if ($finding.PSObject.Properties.Name -contains 'Occurrences') { [string]$finding.Occurrences } else { '1' }
    $sourceName = if ($finding.PSObject.Properties.Name -contains 'File' -and $finding.File) { [IO.Path]::GetFileName([string]$finding.File) } else { 'Not available' }
    $sourceLine = if ($finding.PSObject.Properties.Name -contains 'LineNumber' -and $finding.LineNumber) { [string]$finding.LineNumber } else { '—' }
    $detail = @(
        'AFFECTED MOD', $modDisplay, '',
        'PROBLEM', [string]$finding.Title, '',
        'SEVERITY', [string]$finding.Severity, '',
        'CAUSE', [string]$finding.Cause, '',
        'POTENTIAL IMPACT', [string]$finding.Impact, '',
        'RECOMMENDED NEXT STEP', [string]$finding.Recommendation, '',
        ('REPEATS: ' + $occurrences), ('EVIDENCE SCORE: ' + $confidence),
        ('SOURCE: ' + $sourceName + ' · line ' + $sourceLine), '',
        'Exact log excerpts and technical traces are kept under TECHNICAL DETAILS & RAW LOGS. A mod is only action-linked when its Workshop ID is verified against the registered loadout.'
    )
    $script:Controls.AIDetailText.Text = $detail -join [Environment]::NewLine
    $candidateId = [string]$finding.CandidateWorkshopId
    $linkedManaged = $false
    if ($candidateId -match '^\d{6,}$') {
        $linkedManaged = (@($script:AllManagedModRows | Where-Object { [string]$_.WorkshopID -eq $candidateId }).Count -gt 0)
    }
    if ($script:Controls.AIPauseCandidateButton) {
        $canPause = ($finding.PSObject.Properties.Name -contains 'CanPauseCandidate') -and [bool]$finding.CanPauseCandidate -and $linkedManaged
        $script:Controls.AIPauseCandidateButton.IsEnabled = [bool]$canPause
        $script:Controls.AIPauseCandidateButton.Content = if ($canPause) { 'PAUSE ' + [string]$finding.CandidateModName } else { 'PAUSE MOD' }
    }
    if ($script:Controls.AIUpdateCandidateButton) { $script:Controls.AIUpdateCandidateButton.IsEnabled = $linkedManaged }
    if ($script:Controls.AIDeleteCandidateButton) { $script:Controls.AIDeleteCandidateButton.IsEnabled = $linkedManaged }
    if ($script:Controls.AIEnableDependencyButton) {
        $canEnable = ($finding.PSObject.Properties.Name -contains 'CanEnableCandidate') -and [bool]$finding.CanEnableCandidate -and [string]$finding.CandidateAction -eq 'ENABLE_PAUSED_DEPENDENCY' -and $linkedManaged
        $script:Controls.AIEnableDependencyButton.IsEnabled = [bool]$canEnable
        $script:Controls.AIEnableDependencyButton.Content = if ($canEnable) { 'ENABLE ' + [string]$finding.CandidateModName } else { 'ENABLE REQUIRED MOD' }
    }
    if ($script:Controls.AIOpenSourceButton) { $script:Controls.AIOpenSourceButton.IsEnabled = -not [string]::IsNullOrWhiteSpace([string]$finding.File) -and (Test-Path -LiteralPath ([string]$finding.File) -PathType Leaf) }
}

function Copy-AIFixSteps {
    $finding = $script:Controls.AIResultsGrid.SelectedItem
    if ($null -eq $finding) { throw 'Select a finding first.' }
    $text = @('DAYZ ULTIMATE MANAGER V4 - RECOMMENDED FIX STEPS',[string]$finding.Title,'',([string]$finding.Cause),'',([string]$finding.Impact),'',([string]$finding.Recommendation),'','Evidence: ' + [string]$finding.Evidence,'Source: ' + [string]$finding.File + ' | line ' + [string]$finding.LineNumber) -join [Environment]::NewLine
    [System.Windows.Clipboard]::SetText($text)
    Add-UiLog 'The selected diagnostic explanation and recommended steps were copied.' 'SUCCESS'
}

function Open-AIFindingSource {
    $finding = $script:Controls.AIResultsGrid.SelectedItem
    if ($null -eq $finding -or -not (Test-Path -LiteralPath ([string]$finding.File) -PathType Leaf)) { throw 'The source log for the selected finding is not available.' }
    Start-Process notepad.exe -ArgumentList ('"' + [string]$finding.File + '"') -ErrorAction Stop
}

function Invoke-AIEnablePausedDependency {
    $finding = $script:Controls.AIResultsGrid.SelectedItem
    if ($null -eq $finding) { throw 'Select a dependency finding first.' }
    if (-not ($finding.PSObject.Properties.Name -contains 'CanEnableCandidate') -or -not [bool]$finding.CanEnableCandidate -or [string]$finding.CandidateAction -ne 'ENABLE_PAUSED_DEPENDENCY') {
        throw 'The selected finding does not identify a locally verified paused dependency that can be enabled safely.'
    }
    if ((Get-ServerProcess).Count -gt 0) { throw 'Stop the DayZ server before enabling a dependency. No changes were made.' }
    $candidateId = [string]$finding.CandidateWorkshopId
    $candidateName = [string]$finding.CandidateModName
    Invoke-PageNavigation 'ModsPanel'
    if ($script:Controls.ModsSearchBox) { $script:Controls.ModsSearchBox.Clear() }
    Refresh-ManagedMods
    $row = @($script:AllManagedModRows | Where-Object { [string]$_.WorkshopID -eq $candidateId -and [string]$_.State -eq 'Temporarily disabled' }) | Select-Object -First 1
    if ($null -eq $row) { throw ('The required dependency is no longer registered as a paused mod: ' + $candidateName + '. Refresh AI review before proceeding.') }
    if (-not $row.MetadataAvailable -or [string]$row.PublishedId -ne $candidateId -or [int]$row.PBO -le 0 -or @($row.ZeroPbos).Count -gt 0) {
        throw 'The paused dependency no longer passes metadata and PBO checks. The loadout was not changed.'
    }
    $script:Controls.ModsGrid.SelectedItems.Clear()
    $script:Controls.ModsGrid.SelectedItem = $row
    $script:Controls.ModsGrid.ScrollIntoView($row)
    # This existing workflow shows the dependency impact and asks for approval before config changes.
    Enable-SelectedDisabledMods
    Sync-ConfigFromDisk | Out-Null
    if (@($script:Config.ActiveMods | Where-Object { [string]$_.Id -eq $candidateId }).Count -gt 0) {
        Add-UiLog ('AI-assisted dependency repair completed for ' + $candidateName + ' [' + $candidateId + ']. Verify the resulting loadout before starting the server.') 'SUCCESS'
    } else {
        Add-UiLog ('No loadout change was made for ' + $candidateName + '; the approval dialog was cancelled.') 'INFO'
    }
}

function Resolve-AISelectedManagedMod {
    $finding = $script:Controls.AIResultsGrid.SelectedItem
    if ($null -eq $finding) { throw 'Select a diagnostic finding first.' }
    $id = [string]$finding.CandidateWorkshopId
    if ($id -notmatch '^\d{6,}$') { throw 'The finding does not identify a registered Workshop mod. No mod action is available.' }
    Invoke-PageNavigation 'ModsPanel'
    Refresh-ManagedMods
    $row = @($script:AllManagedModRows | Where-Object { [string]$_.WorkshopID -eq $id } | Select-Object -First 1)
    if ($row.Count -eq 0) { throw ('The identified Workshop ID ' + $id + ' is not registered in this server loadout. No change was made.') }
    $script:Controls.ModsGrid.SelectedItems.Clear()
    $script:Controls.ModsGrid.SelectedItem = $row[0]
    $script:Controls.ModsGrid.ScrollIntoView($row[0])
    Update-SelectedModActionState
    return $row[0]
}

function Invoke-AIUpdateCandidateMod {
    $row = Resolve-AISelectedManagedMod
    if ((Get-ServerProcess).Count -gt 0) { throw 'Stop the DayZ server before updating a registered mod. No change was made.' }
    Update-SelectedRegisteredMod
}

function Invoke-AIDeleteCandidateMod {
    $row = Resolve-AISelectedManagedMod
    if ((Get-ServerProcess).Count -gt 0) { throw 'Stop the DayZ server before uninstalling a registered mod. No change was made.' }
    $confirmation = [System.Windows.MessageBox]::Show(('AI finding is linked to: ' + [string]$row.Name + ' [' + [string]$row.WorkshopID + '].' + [Environment]::NewLine + [Environment]::NewLine + 'The existing uninstall workflow will run its dependency preview, Recovery Vault backup verification and final confirmation. Steam subscription and shared server keys are preserved.' + [Environment]::NewLine + [Environment]::NewLine + 'Continue to the uninstall safety review?'),'AI Linked Mod · Uninstall',[System.Windows.MessageBoxButton]::YesNo,[System.Windows.MessageBoxImage]::Warning)
    if ($confirmation -ne [System.Windows.MessageBoxResult]::Yes) { Add-UiLog 'AI linked-mod uninstall cancelled.' 'INFO'; return }
    Remove-SelectedManagedMods -Mode Uninstall
    Refresh-ManagedMods
    Refresh-Dashboard
}

function Invoke-AIRecommendedPause {
    $finding = $script:Controls.AIResultsGrid.SelectedItem
    if ($null -eq $finding) { throw 'Select a crash finding first.' }
    if (-not [bool]$finding.CanPauseCandidate -or [string]::IsNullOrWhiteSpace([string]$finding.CandidateWorkshopId)) { throw 'This finding does not identify a managed mod that can be safely proposed for pause.' }
    if ((Get-ServerProcess).Count -gt 0) { throw 'Stop the DayZ server before applying a mod pause. No changes were made.' }
    $candidateId = [string]$finding.CandidateWorkshopId
    $candidateName = [string]$finding.CandidateModName
    $choice = [System.Windows.MessageBox]::Show(('The crash stack points to: ' + $candidateName + ' [' + $candidateId + '].' + [Environment]::NewLine + [Environment]::NewLine + 'The manager will only offer a temporary pause. It will not delete mod files, keys or Steam Workshop subscriptions.' + [Environment]::NewLine + [Environment]::NewLine + 'Continue to the dependency and safety preview?'),'AI Recommended Action',[System.Windows.MessageBoxButton]::YesNo,[System.Windows.MessageBoxImage]::Warning)
    if ($choice -ne [System.Windows.MessageBoxResult]::Yes) { Add-UiLog 'AI suggested pause cancelled by user.' 'INFO'; return }
    Invoke-PageNavigation 'ModsPanel'
    if ($script:Controls.ModsSearchBox) { $script:Controls.ModsSearchBox.Clear() }
    Refresh-ManagedMods
    $row = @($script:AllManagedModRows | Where-Object { [string]$_.WorkshopID -eq $candidateId -and [string]$_.State -eq 'Active' }) | Select-Object -First 1
    if ($null -eq $row) { throw ('The suspected mod is not registered as an active server mod: ' + $candidateName + '. No change was made.') }
    $script:Controls.ModsGrid.SelectedItems.Clear()
    $script:Controls.ModsGrid.SelectedItem = $row
    $script:Controls.ModsGrid.ScrollIntoView($row)
    Remove-SelectedManagedMods -Mode Disable
}

$script:Controls.ServerPathBox.Text = [string]$script:Config.ServerPath
$script:Controls.WorkshopPathBox.Text = [string]$script:Config.WorkshopPath
$script:Controls.ClientPathBox.Text = [string]$script:Config.DayZClientPath
$script:Controls.ServerConfigBox.Text = [string]$script:Config.ServerConfig
$script:Controls.ProfilesPathBox.Text = [string]$script:Config.ProfilesPath
$script:Controls.PortBox.Text = [string]$script:Config.Port
$motionEnabled = $false
$script:Controls.SnowEnabledCheck.IsChecked = $true
$script:Controls.SnowEnabledCheck.IsEnabled = $false
$brightness = 58.0
if ($script:Config.PSObject.Properties.Name -contains 'UiBrightness') { try { $brightness = [double]$script:Config.UiBrightness } catch { $brightness = 58.0 } }
$script:Controls.BrightnessSlider.Value = [Math]::Max(35.0,[Math]::Min(100.0,$brightness))
Set-UiBrightness -Value $script:Controls.BrightnessSlider.Value
$audioVolume = 10.0
if ($script:Config.PSObject.Properties.Name -contains 'AmbientAudioVolume') { try { $audioVolume = [double]$script:Config.AmbientAudioVolume } catch { $audioVolume = 10.0 } }
$script:Controls.AudioVolumeSlider.Value = [Math]::Max(0.0,[Math]::Min(35.0,$audioVolume))
$audioEnabled = $false
if ($script:Config.PSObject.Properties.Name -contains 'AmbientAudioEnabled') { $audioEnabled = [bool]$script:Config.AmbientAudioEnabled }
$script:Controls.AmbientAudioCheck.IsChecked = $audioEnabled
if ($audioEnabled) { try { Set-AmbientAudioState } catch { Add-UiLog $_.Exception.Message 'WARN' } }

# -----------------------------------------------------------------------------
# DEV.14 Operations Studio — local intelligence, recovery, performance and tools.
# No operation changes a live loadout or Steam subscription without explicit consent.
# -----------------------------------------------------------------------------
function Set-OpsOutput {
    param([string]$Title,[string[]]$Lines)
    if ($script:Controls.OpsSummaryText) { $script:Controls.OpsSummaryText.Text = $Title }
    if ($script:Controls.OpsResultText) { $script:Controls.OpsResultText.Text = ($Lines -join [Environment]::NewLine) }
    Add-UiLog $Title 'SUCCESS'
}

function Get-OpsSettings {
    if (Test-Path -LiteralPath $script:OpsSettingsFile -PathType Leaf) {
        try { return (Get-Content -LiteralPath $script:OpsSettingsFile -Raw -Encoding UTF8 | ConvertFrom-Json) } catch { Add-UiLog 'Operations settings file is unreadable; defaults are used.' 'WARN' }
    }
    return [pscustomobject]@{ AutoMaintenanceEnabled=$false; DailyTime='03:00'; LastRunDate='' }
}

function Save-OpsSettings {
    param([object]$Settings)
    $tmp = $script:OpsSettingsFile + '.tmp'
    $Settings | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $tmp -Encoding UTF8
    Move-Item -LiteralPath $tmp -Destination $script:OpsSettingsFile -Force
}

function Get-OpsPboManifest {
    param([string]$ModPath)
    $pboRoot = Join-Path $ModPath 'Addons'
    if (-not (Test-Path -LiteralPath $pboRoot -PathType Container)) { $pboRoot = $ModPath }
    $manifest = New-Object System.Collections.Generic.List[object]
    foreach ($file in @(Get-ChildItem -LiteralPath $pboRoot -Filter '*.pbo' -File -ErrorAction SilentlyContinue)) {
        $manifest.Add([pscustomobject]@{ Path=[string]$file.Name; Bytes=[long]$file.Length; ZeroByte=([long]$file.Length -eq 0) })
    }
    return $manifest.ToArray()
}

function Get-OpsModRecords {
    Sync-ConfigFromDisk | Out-Null
    $records = New-Object System.Collections.Generic.List[object]
    foreach ($group in @([pscustomobject]@{ Items=@($script:Config.ActiveMods); IsActive=$true },[pscustomobject]@{ Items=@($script:Config.DisabledMods); IsActive=$false })) {
        foreach ($entry in @($group.Items)) {
            if ($null -eq $entry) { continue }
            $id = [string]$entry.Id; $folder = [string]$entry.Folder
            $safe = -not [string]::IsNullOrWhiteSpace($folder) -and $folder -notmatch '[\\/]' -and $folder -notin @('.','..')
            $path = if ($safe) { Join-Path ([string]$script:Config.ServerPath) $folder } else { '' }
            $exists = ($path -and (Test-Path -LiteralPath $path -PathType Container))
            $metaPath = if ($exists) { Join-Path $path 'meta.cpp' } else { '' }
            $metaExists = ($metaPath -and (Test-Path -LiteralPath $metaPath -PathType Leaf))
            $meta = ''
            if ($metaExists) { try { $meta = Get-Content -LiteralPath $metaPath -Raw -ErrorAction Stop } catch { $metaExists = $false } }
            $name = if ($meta) { Get-TextValue -Text $meta -Pattern '(?is)\bname\s*=\s*"([^"]+)"' -Fallback ([string]$entry.Name) } else { [string]$entry.Name }
            $published = if ($meta) { Get-TextValue -Text $meta -Pattern '(?is)\bpublishedid\s*=\s*"?(\d+)' -Fallback '' } else { '' }
            $depMatch = if ($meta) { [regex]::Match($meta,'(?is)\bdependencies\s*\[\s*\]\s*=\s*\{(?<body>.*?)\};') } else { $null }
            $deps = if ($depMatch -and $depMatch.Success) { @([regex]::Matches($depMatch.Groups['body'].Value,'\b\d{6,}\b') | ForEach-Object { $_.Value } | Select-Object -Unique) } else { @() }
            $pboManifest = if ($exists) { @(Get-OpsPboManifest -ModPath $path) } else { @() }
            $zeroPbos = @($pboManifest | Where-Object { $_.ZeroByte } | ForEach-Object { [string]$_.Path })
            $records.Add([pscustomobject]@{ Id=$id; Name=$name; Folder=$folder; Path=$path; IsActive=[bool]$group.IsActive; FolderExists=[bool]$exists; MetadataAvailable=[bool]$metaExists; PublishedId=[string]$published; Dependencies=@($deps); PboCount=$pboManifest.Count; PboNames=@($pboManifest | ForEach-Object { [string]$_.Path }); PboManifest=@($pboManifest); ZeroPbos=@($zeroPbos) })
        }
    }
    return $records.ToArray()
}

function Invoke-OpsConflictMap {
    $records = @(Get-OpsModRecords)
    $audit = Invoke-DayZUMModConflictAnalysis -ModRecords $records
    $byId = @{}
    foreach ($record in $records) { $byId[[string]$record.Id] = $record }
    $lines = New-Object System.Collections.Generic.List[string]
    $lines.Add('MOD CONFLICT MAP — REGISTERED INVENTORY')
    $lines.Add(('Active: {0} | Paused: {1} | Inventory findings: {2}' -f $audit.Summary.ActiveMods,$audit.Summary.PausedMods,$audit.Summary.Findings))
    $lines.Add('Dependency arrows mean "MOD requires DEPENDENCY" and come only from readable numeric meta.cpp declarations.')
    $lines.Add('')
    foreach ($record in @($records | Sort-Object Name)) {
        $state = if ($record.IsActive) { 'ACTIVE' } else { 'PAUSED' }
        $deps = @($record.Dependencies)
        if ($deps.Count -eq 0) { $lines.Add(('[{0}] {1} [{2}] — no numeric dependencies declared' -f $state,$record.Name,$record.Id)); continue }
        foreach ($depId in $deps) {
            $dep = @($records | Where-Object { [string]$_.Id -eq [string]$depId } | Select-Object -First 1)
            if ($dep.Count -eq 0) { $lines.Add(('[{0}] {1} [{2}]  -->  MISSING / NOT REGISTERED [{3}]' -f $state,$record.Name,$record.Id,$depId)) }
            else { $depState = if ($dep[0].IsActive) { 'ACTIVE' } else { 'PAUSED' }; $lines.Add(('[{0}] {1} [{2}]  -->  [{3}] {4} [{5}]' -f $state,$record.Name,$record.Id,$depState,$dep[0].Name,$depId)) }
        }
    }
    $lines.Add('')
    $lines.Add('CONFLICT FINDINGS')
    if (@($audit.Findings).Count -eq 0) { $lines.Add('No configured inventory conflict rule matched. This does not prove runtime compatibility.') }
    foreach ($finding in @($audit.Findings)) { $lines.Add(('[{0}] {1} — {2}' -f $finding.Severity,$finding.Title,$finding.Evidence)); $lines.Add('  Recommendation: ' + $finding.Recommendation) }
    $path = Join-Path $script:ReportsDir ('Mod_Conflict_Map_' + (Get-Date -Format 'yyyyMMdd_HHmmss') + '.txt')
    Set-Content -LiteralPath $path -Value $lines -Encoding UTF8
    Write-History -Action 'Operations Mod Conflict Map' -Result 'Completed' -Details $path
    Set-OpsOutput -Title 'Conflict map generated from registered mod metadata.' -Lines @($lines.ToArray() + @('',('Report: ' + $path)))
}

function Invoke-OpsHealthPredictor {
    $health = @(Get-SystemHealthSnapshot)
    $blockers = @($health | Where-Object { $_.Severity -eq 'BLOCKER' }).Count
    $warnings = @($health | Where-Object { $_.Severity -eq 'WARNING' }).Count
    $aiBlockers = 0; $aiWarnings = 0
    if ($script:LastAIReviewResult -and $script:LastAIReviewResult.Summary) { $aiBlockers = [int]$script:LastAIReviewResult.Summary.Blockers; $aiWarnings = [int]$script:LastAIReviewResult.Summary.Warnings }
    $risk = [Math]::Min(100,($blockers * 35) + ($warnings * 12) + ($aiBlockers * 30) + ($aiWarnings * 6))
    $level = if ($risk -ge 65) { 'HIGH RISK SIGNAL' } elseif ($risk -ge 30) { 'ELEVATED SIGNAL' } else { 'LOW CURRENT SIGNAL' }
    $lines = @('SERVER HEALTH PREDICTOR — RULE-BASED INDICATORS',('Indicator score: {0}/100 · {1}' -f $risk,$level),'This is a heuristic triage score, not a statistical forecast or guarantee. Run AI Review for current RPT evidence.','',('System blockers: {0} | system warnings: {1} | latest AI blockers: {2} | AI warnings: {3}' -f $blockers,$warnings,$aiBlockers,$aiWarnings),'')
    foreach ($item in $health) { $lines += ('[{0}] {1}: {2}' -f $item.Severity,$item.Check,$item.Detail) }
    if (-not $script:LastAIReviewResult) { $lines += ''; $lines += 'No completed AI review is loaded in this session. The score currently uses system checks only.' }
    $path = Join-Path $script:ReportsDir ('Health_Predictor_' + (Get-Date -Format 'yyyyMMdd_HHmmss') + '.txt')
    Set-Content -LiteralPath $path -Value $lines -Encoding UTF8
    Write-History -Action 'Operations health predictor' -Result $level -Details $path
    Set-OpsOutput -Title ('Health signal: ' + $level + ' · ' + $risk + '/100') -Lines @($lines + @('',('Report: ' + $path)))
}

function Invoke-OpsUpdateControl {
    Sync-ConfigFromDisk | Out-Null
    if ($null -eq $script:LastWorkshopState) {
        Set-OpsOutput -Title 'Live Workshop scan started.' -Lines @('No current Steam Workshop snapshot is available.','Starting the existing background Workshop scan now.','After it completes, return here and click SMART UPDATE CONTROL again. No mod will be updated automatically.')
        Invoke-WorkshopScanUi
        return
    }
    $lines = New-Object System.Collections.Generic.List[string]
    $lines.Add(('SMART UPDATE CONTROL — {0} verified subscriptions' -f $script:LastWorkshopState.Count))
    $updateCount = 0
    foreach ($item in @($script:LastWorkshopState.Items | Sort-Object Name)) {
        $managed = @(@($script:Config.ActiveMods) + @($script:Config.DisabledMods) | Where-Object { [string]$_.Id -eq [string]$item.WorkshopID } | Select-Object -First 1)
        $state = if ($managed.Count -eq 0) { 'SUBSCRIBED · NOT REGISTERED' } elseif ($item.NeedsUpdate) { 'UPDATE AVAILABLE' } elseif ($item.IsDownloading -or $item.IsDownloadPending) { 'DOWNLOAD IN PROGRESS' } else { 'CURRENT / STATUS VERIFIED' }
        if ($item.NeedsUpdate) { $updateCount++ }
        $lines.Add(('[{0}] {1} [{2}] · {3}' -f $state,$item.Name,$item.WorkshopID,$item.Status))
    }
    $lines.Add('')
    $lines.Add(('Updates reported by Steam: ' + $updateCount))
    $lines.Add('No update was applied. Select an item in Workshop and use UPDATE MOD to run the existing backup/validation/update workflow.')
    Set-OpsOutput -Title ('Smart Update Control · ' + $updateCount + ' update(s) reported by Steam') -Lines @($lines.ToArray())
}

function Invoke-OpsUpdateSimulator {
    $selected = $script:Controls.WorkshopGrid.SelectedItem
    if ($null -eq $selected) { throw 'Open Workshop, run SCAN, and select a subscribed mod before simulating its update.' }
    if ($null -eq $script:LastWorkshopState) { throw 'Run a live Workshop scan first.' }
    $id = [string]$selected.WorkshopID
    $item = @($script:LastWorkshopState.Items | Where-Object { [string]$_.WorkshopID -eq $id } | Select-Object -First 1)
    if ($item.Count -eq 0) { throw 'The selected Workshop item is not in the latest verified Steam snapshot.' }
    $managed = @(@($script:Config.ActiveMods) + @($script:Config.DisabledMods) | Where-Object { [string]$_.Id -eq $id } | Select-Object -First 1)
    if ($managed.Count -eq 0) { throw 'The selected Workshop item is not registered in this server manager.' }
    $source = [string]$item[0].SourcePath
    $serverPath = Join-Path $script:Config.ServerPath ([string]$managed[0].Folder)
    if (-not (Test-Path -LiteralPath $source -PathType Container) -or -not (Test-Path -LiteralPath $serverPath -PathType Container)) { throw 'Both Workshop and server mod folders must exist before simulation.' }
    $sourcePbos = @(Get-OpsPboManifest -ModPath $source)
    $serverPbos = @(Get-OpsPboManifest -ModPath $serverPath)
    $sourceMap = @{}; $serverMap = @{}
    foreach ($f in $sourcePbos) { $sourceMap[[string]$f.Path] = [long]$f.Bytes }
    foreach ($f in $serverPbos) { $serverMap[[string]$f.Path] = [long]$f.Bytes }
    $missing = @($sourceMap.Keys | Where-Object { -not $serverMap.ContainsKey($_) })
    $extra = @($serverMap.Keys | Where-Object { -not $sourceMap.ContainsKey($_) })
    $changed = @($sourceMap.Keys | Where-Object { $serverMap.ContainsKey($_) -and $sourceMap[$_] -ne $serverMap[$_] })
    $lines = @('MOD UPDATE SIMULATOR — READ ONLY',('Mod: {0} [{1}]' -f $selected.Name,$id),('Workshop PBOs: {0} | Server PBOs: {1}' -f $sourceMap.Count,$serverMap.Count),('Missing on server: {0} | Extra on server: {1} | Different size: {2}' -f $missing.Count,$extra.Count,$changed.Count),'Comparison uses PBO relative paths and byte sizes only; it is a preview, not a content-hash or compatibility proof.','')
    foreach ($v in @($missing | Select-Object -First 20)) { $lines += 'WOULD ADD: ' + $v }
    foreach ($v in @($extra | Select-Object -First 20)) { $lines += 'WOULD REMOVE/REVIEW: ' + $v }
    foreach ($v in @($changed | Select-Object -First 20)) { $lines += 'SIZE CHANGED: ' + $v }
    if (($missing.Count + $extra.Count + $changed.Count) -eq 0) { $lines += 'PBO path/size manifests match. Other files and runtime compatibility were not compared.' }
    $lines += ''; $lines += 'No files were copied, overwritten, deleted or updated.'
    $path = Join-Path $script:ReportsDir ('Mod_Update_Simulation_' + (Get-Date -Format 'yyyyMMdd_HHmmss') + '.txt')
    Set-Content -LiteralPath $path -Value $lines -Encoding UTF8
    Write-History -Action 'Mod update simulation' -Result 'Preview only' -Details $path
    Set-OpsOutput -Title ('Update simulation complete · {0} PBO difference(s)' -f ($missing.Count+$extra.Count+$changed.Count)) -Lines @($lines + @('',('Report: ' + $path)))
}

function Invoke-OpsDeepPerformance {
    $lines = New-Object System.Collections.Generic.List[string]
    $lines.Add('DEEP PERFORMANCE ANALYZER — CURRENT PROCESS SNAPSHOT')
    try {
        $os = Get-CimInstance Win32_OperatingSystem -ErrorAction Stop
        $total = [Math]::Round(($os.TotalVisibleMemorySize * 1KB) / 1GB,2)
        $free = [Math]::Round(($os.FreePhysicalMemory * 1KB) / 1GB,2)
        $used = [Math]::Round($total-$free,2)
        $lines.Add(('Physical memory: {0} GB used / {1} GB total · {2} GB free' -f $used,$total,$free))
    } catch { $lines.Add('Physical memory counters unavailable: ' + $_.Exception.Message) }
    foreach ($processName in @('DayZServer_x64','DayZ_x64','powershell','wscript')) {
        foreach ($proc in @(Get-Process -Name $processName -ErrorAction SilentlyContinue)) {
            $ws = [Math]::Round($proc.WorkingSet64/1GB,2)
            $cpu = if ($proc.CPU) { [Math]::Round([double]$proc.CPU,1) } else { 0 }
            $lines.Add(('{0} PID {1}: Working Set {2} GB · cumulative CPU {3}s · Threads {4} · Handles {5}' -f $proc.ProcessName,$proc.Id,$ws,$cpu,$proc.Threads.Count,$proc.HandleCount))
        }
    }
    try {
        $driveRoot = [IO.Path]::GetPathRoot([string]$script:Config.ServerPath)
        $driveInfo = New-Object System.IO.DriveInfo -ArgumentList $driveRoot
        $lines.Add(('Server drive {0}: {1} GB free / {2} GB total' -f $driveRoot,[Math]::Round($driveInfo.AvailableFreeSpace/1GB,1),[Math]::Round($driveInfo.TotalSize/1GB,1)))
    } catch { $lines.Add('Server drive counters unavailable.') }
    $lines.Add('')
    $lines.Add('Limitations: this snapshot measures processes and host resources. Windows does not expose reliable per-mod CPU/RAM attribution for DayZ mods, so no individual mod is labelled as the cause from these counters.')
    $lines.Add('Use Task Manager / Performance Monitor for interval-based CPU utilization; cumulative process CPU seconds are not a current CPU percentage.')
    $path = Join-Path $script:ReportsDir ('Deep_Performance_' + (Get-Date -Format 'yyyyMMdd_HHmmss') + '.txt')
    Set-Content -LiteralPath $path -Value $lines -Encoding UTF8
    Write-History -Action 'Deep performance snapshot' -Result 'Completed' -Details $path
    Set-OpsOutput -Title 'Performance snapshot captured.' -Lines @($lines.ToArray() + @('',('Report: ' + $path)))
}

function Invoke-OpsConfigurationStudio {
    Sync-ConfigFromDisk | Out-Null
    $issues = New-Object System.Collections.Generic.List[string]
    $ok = New-Object System.Collections.Generic.List[string]
    if ([string]$script:Config.WorkshopAppId -ne '221100') { $issues.Add('Workshop App ID must be 221100.') } else { $ok.Add('Workshop App ID: 221100') }
    if ([int]$script:Config.Port -lt 1 -or [int]$script:Config.Port -gt 65535) { $issues.Add('Server port is outside 1–65535.') } else { $ok.Add('Server port: ' + $script:Config.Port) }
    foreach ($field in @(@{Name='ServerPath';Path=[string]$script:Config.ServerPath},@{Name='WorkshopPath';Path=[string]$script:Config.WorkshopPath})) {
        if (Test-Path -LiteralPath $field.Path -PathType Container) { $ok.Add($field.Name + ': path exists') } else { $issues.Add($field.Name + ': directory not found — ' + $field.Path) }
    }
    $serverCfg = Join-Path ([string]$script:Config.ServerPath) ([string]$script:Config.ServerConfig)
    if (Test-Path -LiteralPath $serverCfg -PathType Leaf) { $ok.Add('Server config file: exists') } else { $issues.Add('Server config file missing: ' + $serverCfg) }
    $all = @(@($script:Config.ActiveMods) + @($script:Config.DisabledMods))
    $ids = @($all | ForEach-Object { [string]$_.Id })
    $dupes = @($ids | Group-Object | Where-Object { $_.Count -gt 1 })
    if ($dupes.Count -gt 0) { foreach ($d in $dupes) { $issues.Add('Duplicate Workshop ID registration: ' + $d.Name) } } else { $ok.Add('No duplicate registered Workshop IDs') }
    foreach ($entry in $all) { if ([string]$entry.Id -notmatch '^\d{6,}$') { $issues.Add('Invalid Workshop ID in registration: ' + [string]$entry.Id) } }
    $lines = @('CONFIGURATION STUDIO — VALIDATION ONLY',('Configuration file: ' + $script:ConfigFile),'No configuration values were changed.','',('Passed checks: ' + $ok.Count),$ok.ToArray(),'',('Issues: ' + $issues.Count),$issues.ToArray(),'')
    $lines += 'Current non-secret configuration summary:'
    $lines += ('Server path: ' + [string]$script:Config.ServerPath)
    $lines += ('Workshop path: ' + [string]$script:Config.WorkshopPath)
    $lines += ('Server config: ' + [string]$script:Config.ServerConfig)
    $activeCount = @($script:Config.ActiveMods).Count; $pausedCount = @($script:Config.DisabledMods).Count
    $lines += ('Active/paused mods: ' + $activeCount + '/' + $pausedCount)
    $path = Join-Path $script:ReportsDir ('Configuration_Studio_' + (Get-Date -Format 'yyyyMMdd_HHmmss') + '.txt')
    Set-Content -LiteralPath $path -Value $lines -Encoding UTF8
    Write-History -Action 'Configuration Studio validation' -Result $(if ($issues.Count -eq 0) {'Passed'} else {'Issues'}) -Details $path
    Set-OpsOutput -Title ('Configuration validation · {0} issue(s)' -f $issues.Count) -Lines @($lines + @('',('Report: ' + $path)))
}

function Invoke-OpsTimeMachinePoint {
    if ((Get-ServerProcess).Count -gt 0) { throw 'Stop the server before creating a full Time Machine recovery point. No files were copied.' }
    if ($script:OpsCloneActive) { throw 'Another Operations Studio background task is active. Wait for it to finish.' }
    $choice = [System.Windows.MessageBox]::Show('Create a FULL recovery point now? It includes the server config, keys, profiles, missions, registered active mod folders and manager config. This may require substantial disk space. The copy runs in the background.','Time Machine Recovery',[System.Windows.MessageBoxButton]::YesNo,[System.Windows.MessageBoxImage]::Question)
    if ($choice -ne [System.Windows.MessageBoxResult]::Yes) { Add-UiLog 'Time Machine snapshot cancelled.' 'INFO'; return }
    $entries = @(Get-BackupEntries -Type 'Full')
    if ($entries.Count -eq 0) { throw 'No valid files were found for the Time Machine recovery point.' }
    $stamp = Get-Date -Format 'yyyyMMdd_HHmmss'
    $dest = Join-Path $script:BackupsDir ('Full_Backup_' + $stamp)
    $request = [pscustomobject]@{ Action='Backup'; Destination=$dest; ResultPath=$script:OpsCloneResultFile; Entries=@($entries); ServerPath=[string]$script:Config.ServerPath; ConfigFile=[string]$script:ConfigFile }
    Start-OpsBackgroundTask -Request $request -TaskKind 'TimeMachine'
    Set-OpsOutput -Title 'Time Machine recovery point is being created in the background.' -Lines @('Destination: ' + $dest,'The server must remain stopped until the copy finishes.','Included: server config, keys, profiles, missions, active registered mod folders and manager config.','Steam Workshop cache is not included. The manager remains responsive while files are copied.')
}

function Toggle-OpsDailyMaintenance {
    $settings = Get-OpsSettings
    if ($settings.AutoMaintenanceEnabled) {
        $settings.AutoMaintenanceEnabled = $false
        Save-OpsSettings $settings
        $script:Controls.OpsAutoMaintenanceButton.Content = 'ENABLE DAILY MAINTENANCE'
        if ($script:Controls.SettingsAutoMaintenanceButton) { $script:Controls.SettingsAutoMaintenanceButton.Content = 'ENABLE DAILY MAINTENANCE' }
        Set-OpsOutput -Title 'Daily maintenance disabled.' -Lines @('The in-app schedule has been disabled.','No scheduled task remains active.')
        return
    }
    $choice = [System.Windows.MessageBox]::Show('Enable a daily, non-destructive integrity check at 03:00 while DayZ Ultimate Manager is running? It checks configuration, paths and Windows resource status and writes a report. It does not stop the server, delete files or perform mod updates.','Auto Maintenance',[System.Windows.MessageBoxButton]::YesNo,[System.Windows.MessageBoxImage]::Question)
    if ($choice -ne [System.Windows.MessageBoxResult]::Yes) { return }
    $settings.AutoMaintenanceEnabled = $true; $settings.DailyTime = '03:00'
    Save-OpsSettings $settings
    $script:Controls.OpsAutoMaintenanceButton.Content = 'DISABLE DAILY MAINTENANCE'
    if ($script:Controls.SettingsAutoMaintenanceButton) { $script:Controls.SettingsAutoMaintenanceButton.Content = 'DISABLE DAILY MAINTENANCE' }
    Set-OpsOutput -Title 'Daily integrity check enabled for 03:00.' -Lines @('Schedule type: in-app daily schedule.','It runs only while this manager is open.','Action: read-only server/workshop paths, server executable/config, registered mod folders, manager JSON, memory and disk checks.','No mod, server, Workshop or key files are modified.','Use the Recovery Vault or Time Machine button when you explicitly want a backup.')
}

function Invoke-OpsScheduledMaintenanceIfDue {
    $settings = Get-OpsSettings
    if (-not $settings.AutoMaintenanceEnabled) { return }
    if ($script:OpsCloneActive) { return }
    $today = (Get-Date).ToString('yyyy-MM-dd')
    if ([string]$settings.LastRunDate -eq $today) { return }
    $parts = ([string]$settings.DailyTime).Split(':')
    if ($parts.Count -ne 2) { return }
    $scheduled = (Get-Date).Date.AddHours([int]$parts[0]).AddMinutes([int]$parts[1])
    if ((Get-Date) -lt $scheduled) { return }
    $mods = @($script:Config.ActiveMods | ForEach-Object { [pscustomobject]@{ Id=[string]$_.Id; Folder=[string]$_.Folder } })
    $request = [pscustomobject]@{ Action='Maintenance'; ServerPath=[string]$script:Config.ServerPath; WorkshopPath=[string]$script:Config.WorkshopPath; ServerConfig=[string]$script:Config.ServerConfig; ManagerConfig=[string]$script:ConfigFile; ReportsDirectory=[string]$script:ReportsDir; Mods=@($mods); ResultPath=$script:OpsCloneResultFile }
    Start-OpsBackgroundTask -Request $request -TaskKind 'Maintenance'
    $settings.LastRunDate = $today; Save-OpsSettings $settings
    Write-History -Action 'Scheduled daily maintenance' -Result 'Started' -Details 'Background non-destructive integrity check.'
    Add-UiLog 'Scheduled daily integrity check started in the background.' 'INFO'
    if ($script:Controls.OpsSummaryText) { $script:Controls.OpsSummaryText.Text = 'Daily maintenance running in background.' }
}

function New-OpsSupportPackage {
    if ($script:OpsCloneActive) { throw 'Another Operations Studio background task is active. Wait for it to finish.' }
    $choice = [System.Windows.MessageBox]::Show('Create a ZIP support package containing a sanitized manager config, recent reports and up to 6 recent diagnostic logs (up to 32 MB each)? Logs may contain server names, player identifiers, file paths or other private details. Review the ZIP before sharing it. Compression and copying will run in the background.','One-Click Support Package',[System.Windows.MessageBoxButton]::YesNo,[System.Windows.MessageBoxImage]::Warning)
    if ($choice -ne [System.Windows.MessageBoxResult]::Yes) { return }
    $stamp = Get-Date -Format 'yyyyMMdd_HHmmss'
    $stage = Join-Path $script:BackgroundTaskDir ('support-stage-' + $stamp)
    $dest = Join-Path $script:ReportsDir ('DayZUM_Support_' + $stamp + '.zip')
    New-Item -ItemType Directory -Path $stage -Force | Out-Null
    try {
        $cfg = Get-Content -LiteralPath $script:ConfigFile -Raw -Encoding UTF8 | ConvertFrom-Json
        foreach ($field in @('ServerPath','WorkshopPath','DayZClientPath','ProfilesPath')) { if ($cfg.PSObject.Properties.Name -contains $field) { $cfg.$field = '[REDACTED PATH]' } }
        $cfg | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $stage 'manager.config.sanitized.json') -Encoding UTF8
        if (Test-Path -LiteralPath $script:HistoryFile -PathType Leaf) { Get-Content -LiteralPath $script:HistoryFile -Tail 300 | Set-Content -LiteralPath (Join-Path $stage 'history-tail.jsonl') -Encoding UTF8 }
        @('DayZ Ultimate Manager V4 support package',('Created: ' + (Get-Date -Format 'yyyy-MM-dd HH:mm:ss')),'Paths in manager.config were redacted. Diagnostic logs may still contain personal/server data; review before sharing.','No passwords or Steam credentials are intentionally collected.') | Set-Content -LiteralPath (Join-Path $stage 'README.txt') -Encoding UTF8
        $files = New-Object System.Collections.Generic.List[object]
        foreach ($file in @(Get-LatestDiagnosticFiles | Select-Object -First 6)) { $files.Add([pscustomobject]@{ Source=[string]$file.FullName; Relative=('DiagnosticLogs\' + [regex]::Replace([string]$file.Name,'[^A-Za-z0-9_.-]','_')); MaxBytes=32MB }) }
        foreach ($file in @(Get-ChildItem -LiteralPath $script:ReportsDir -File -ErrorAction SilentlyContinue | Where-Object { $_.Extension -in @('.txt','.json') } | Sort-Object LastWriteTime -Descending | Select-Object -First 8)) { $files.Add([pscustomobject]@{ Source=[string]$file.FullName; Relative=('RecentReports\' + [regex]::Replace([string]$file.Name,'[^A-Za-z0-9_.-]','_')); MaxBytes=16MB }) }
        $request = [pscustomobject]@{ Action='SupportPackage'; StageDirectory=$stage; Destination=$dest; ResultPath=$script:OpsCloneResultFile; Files=@($files.ToArray()) }
        $script:OpsSupportStageDir = $stage
        Start-OpsBackgroundTask -Request $request -TaskKind 'SupportPackage'
    } catch {
        Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
        throw
    }
    Set-OpsOutput -Title 'Support package is being prepared in the background.' -Lines @('Destination: ' + $dest,'Manager config paths are redacted.','Recent RPT/script logs and reports may still include private server/player data. Review the archive before sending it to anyone.','The manager remains responsive while the ZIP is assembled.')
}

function Update-OpsModIntelligenceDatabase {
    $records = @(Get-OpsModRecords)
    $existing = @{}
    if (Test-Path -LiteralPath $script:ModIntelligenceFile -PathType Leaf) { try { $old = Get-Content -LiteralPath $script:ModIntelligenceFile -Raw -Encoding UTF8 | ConvertFrom-Json; foreach ($r in @($old.Mods)) { $existing[[string]$r.Id] = $r } } catch { Add-UiLog 'Previous mod intelligence database could not be read; a new database will be created.' 'WARN' } }
    $db = New-Object System.Collections.Generic.List[object]
    foreach ($r in $records) {
        $prev = $existing[[string]$r.Id]
        $pboManifest = @($r.PboManifest | Sort-Object Path | ForEach-Object { [string]$_.Path + '|' + [string]$_.Bytes })
        $pboNames = @($r.PboNames | ForEach-Object { [string]$_ } | Sort-Object -Unique)
        $fingerprintText = (($pboManifest) -join "`n") + '|' + (@($r.Dependencies) -join ',') + '|' + [string]$r.PboCount
        $sha = [Security.Cryptography.SHA256]::Create(); try { $bytes = [Text.Encoding]::UTF8.GetBytes($fingerprintText); $fingerprint = ([BitConverter]::ToString($sha.ComputeHash($bytes))).Replace('-','') } finally { $sha.Dispose() }
        $db.Add([pscustomobject]@{ Id=[string]$r.Id; Name=[string]$r.Name; Folder=[string]$r.Folder; IsActive=[bool]$r.IsActive; Dependencies=@($r.Dependencies); PboCount=[int]$r.PboCount; PboNames=$pboNames; Fingerprint=$fingerprint; FirstSeen=$(if ($prev -and $prev.FirstSeen) { [string]$prev.FirstSeen } else { (Get-Date).ToString('o') }); LastSeen=(Get-Date).ToString('o'); PreviousFingerprint=$(if ($prev) { [string]$prev.Fingerprint } else { '' }); ChangedSinceLastScan=[bool]($prev -and [string]$prev.Fingerprint -ne $fingerprint) })
    }
    $payload = [pscustomobject]@{ SchemaVersion=1; Updated=(Get-Date).ToString('o'); Scope='Registered server mods only; metadata and PBO path/size fingerprints, not a runtime compatibility database.'; Mods=@($db.ToArray()) }
    $tmp = $script:ModIntelligenceFile + '.tmp'; $payload | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $tmp -Encoding UTF8; Move-Item -LiteralPath $tmp -Destination $script:ModIntelligenceFile -Force
    $changed = @($db | Where-Object { $_.ChangedSinceLastScan }).Count
    $path = Join-Path $script:ReportsDir ('Mod_Intelligence_' + (Get-Date -Format 'yyyyMMdd_HHmmss') + '.txt')
    @('MOD INTELLIGENCE DATABASE',('Records: ' + $db.Count),('Changed fingerprints since previous scan: ' + $changed),'Fingerprints use relative PBO names and sizes plus declared numeric dependencies; this is not a cryptographic verification of every file.') | Set-Content -LiteralPath $path -Encoding UTF8
    Write-History -Action 'Update Mod Intelligence Database' -Result 'Success' -Details ($script:ModIntelligenceFile + ' | Changed=' + $changed)
    Set-OpsOutput -Title ('Mod Intelligence database updated · {0} mod record(s) · {1} changed' -f $db.Count,$changed) -Lines @('Database: ' + $script:ModIntelligenceFile,'Report: ' + $path,'The next scan can compare the recorded metadata fingerprint. The database does not claim runtime stability or mod safety.')
}

function Start-OpsBackgroundTask {
    param([object]$Request,[ValidateSet('Clone','TimeMachine','SupportPackage','Maintenance')][string]$TaskKind)
    if ($script:OpsCloneActive) { throw 'An Operations Studio background task is already active.' }
    if (-not (Test-Path -LiteralPath $script:OpsCloneWorkerFile -PathType Leaf)) { throw 'Operations background worker script is missing from this build.' }
    $requestPath = Join-Path $script:BackgroundTaskDir 'operations-task-request.json'
    $Request.ResultPath = $script:OpsCloneResultFile
    $Request | ConvertTo-Json -Depth 14 | Set-Content -LiteralPath $requestPath -Encoding UTF8
    Remove-Item -LiteralPath $script:OpsCloneResultFile -Force -ErrorAction SilentlyContinue
    $psExe = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    if (-not (Test-Path -LiteralPath $psExe -PathType Leaf)) { $psExe = 'powershell.exe' }
    $workerArguments = '-NoLogo -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "' + $script:OpsCloneWorkerFile + '" -RequestFile "' + $requestPath + '"'
    $script:OpsCloneProcess = Start-Process -FilePath $psExe -ArgumentList $workerArguments -WorkingDirectory $script:AppRoot -WindowStyle Hidden -PassThru
    try { $script:OpsCloneProcess.PriorityClass = [System.Diagnostics.ProcessPriorityClass]::BelowNormal } catch { }
    $script:OpsCloneActive = $true
    $script:OpsTaskKind = $TaskKind
}

function Start-OpsServerClone {
    if ($script:OpsCloneActive) { throw 'An Operations Studio background task is already running.' }
    if ((Get-ServerProcess).Count -gt 0) { throw 'Stop the DayZ server before cloning its files. No copy was started.' }
    if (-not (Test-Path -LiteralPath $script:Config.ServerPath -PathType Container)) { throw 'The configured server directory is unavailable.' }
    Add-Type -AssemblyName System.Windows.Forms
    $dialog = New-Object System.Windows.Forms.FolderBrowserDialog
    $dialog.Description = 'Choose a destination parent folder for the isolated DayZ test clone.'
    $dialog.ShowNewFolderButton = $true
    if ($dialog.ShowDialog() -ne [System.Windows.Forms.DialogResult]::OK) { return }
    $parent = [IO.Path]::GetFullPath($dialog.SelectedPath)
    $source = [IO.Path]::GetFullPath([string]$script:Config.ServerPath).TrimEnd('\')
    $sourceApp = [IO.Path]::GetFullPath([string]$script:AppRoot).TrimEnd('\')
    $dest = Join-Path $parent ('DayZUM_TestClone_' + (Get-Date -Format 'yyyyMMdd_HHmmss'))
    foreach ($sourceRoot in @($source,$sourceApp)) {
        if ($dest.StartsWith($sourceRoot + '\',[StringComparison]::OrdinalIgnoreCase) -or $sourceRoot.StartsWith($dest.TrimEnd('\') + '\',[StringComparison]::OrdinalIgnoreCase)) { throw ('Choose a destination that does not overlap source data: ' + $sourceRoot) }
    }
    $choice = [System.Windows.MessageBox]::Show(('Create a separate test clone?`n`nSource: ' + $source + '`nDestination: ' + $dest + '`n`nThe complete server folder and a separate manager copy will be copied. This may require substantial disk space. Steam Workshop subscription state is shared and will not be changed.'),'Create Server Clone',[System.Windows.MessageBoxButton]::YesNo,[System.Windows.MessageBoxImage]::Warning)
    if ($choice -ne [System.Windows.MessageBoxResult]::Yes) { return }
    $request = [pscustomobject]@{ Action='Clone'; SourceServer=$source; SourceApp=$script:AppRoot; Destination=$dest; ResultPath=$script:OpsCloneResultFile; ConfigFile=$script:ConfigFile }
    Start-OpsBackgroundTask -Request $request -TaskKind 'Clone'
    Set-OpsOutput -Title 'Server clone is running in the background.' -Lines @('The manager remains responsive while Robocopy copies the server and manager files.','Destination: ' + $dest,'The clone uses the same Workshop cache path but does not subscribe/unsubscribe to items.','Wait for the completion event in Activity before opening the cloned manager.')
    Add-UiLog ('Started background server clone to ' + $dest) 'INFO'
}

function Poll-OpsServerClone {
    if (-not $script:OpsCloneActive) { return }
    if (Test-Path -LiteralPath $script:OpsCloneResultFile -PathType Leaf) {
        $result = Get-Content -LiteralPath $script:OpsCloneResultFile -Raw -Encoding UTF8 | ConvertFrom-Json
        Remove-Item -LiteralPath $script:OpsCloneResultFile -Force -ErrorAction SilentlyContinue
        $kind = [string]$script:OpsTaskKind
        $script:OpsCloneActive = $false; $script:OpsCloneProcess = $null; $script:OpsTaskKind = ''
        if ($result.Success) {
            switch ($kind) {
                'Clone' {
                    Write-History -Action 'Create server clone' -Result 'Success' -Details ([string]$result.Destination)
                    Set-OpsOutput -Title 'Server test clone completed.' -Lines @('Clone root: ' + [string]$result.Destination,'Server: ' + [string]$result.ServerPath,'Manager: ' + [string]$result.ManagerPath,'The cloned manager configuration points to the cloned server folder. Steam Workshop cache path remains shared.','Review CLONE_README.txt before using the clone.')
                    Add-UiLog 'Server clone completed successfully.' 'SUCCESS'
                }
                'TimeMachine' {
                    Write-History -Action 'Create Time Machine recovery point' -Result 'Success' -Details ([string]$result.Destination)
                    Refresh-Backups
                    Set-OpsOutput -Title 'Time Machine recovery point created.' -Lines @('Full recovery point: ' + [string]$result.Destination,'Entries copied: ' + [string]$result.EntryCount,'Review backup_manifest.json. The full Steam Workshop cache is not included.','Restore requires the server to be stopped and explicit confirmation.')
                    Add-UiLog 'Full Time Machine recovery point created in the background.' 'SUCCESS'
                }
                'SupportPackage' {
                    Write-History -Action 'Create support package' -Result 'Success' -Details ([string]$result.Destination)
                    Set-OpsOutput -Title 'Support package created. Review it before sharing.' -Lines @('ZIP: ' + [string]$result.Destination,'Files copied: ' + [string]$result.FilesCopied,'Files skipped: ' + [string]$result.FilesSkipped,'Manager config paths were redacted. Diagnostic logs may still contain private server/player data.')
                    Add-UiLog 'Support package ZIP created.' 'SUCCESS'
                }
                'Maintenance' {
                    Write-History -Action 'Scheduled daily maintenance' -Result 'Completed' -Details ([string]$result.ReportPath)
                    Set-OpsOutput -Title 'Daily maintenance completed in the background.' -Lines @('Report: ' + [string]$result.ReportPath,'Registered active mod folders checked: ' + [string]$result.CheckedMods,'This was a read-only integrity check. No files or loadouts were changed.')
                    Add-UiLog 'Scheduled daily integrity check completed.' 'SUCCESS'
                }
            }
        } else {
            Write-History -Action ('Operations Studio ' + $kind) -Result 'Failed' -Details ([string]$result.Message)
            Set-OpsOutput -Title ($kind + ' task failed.') -Lines @([string]$result.Message,'Destination: ' + [string]$result.Destination,'No success was reported. Inspect any partial destination before retrying.')
            Add-UiLog ($kind + ' task failed: ' + [string]$result.Message) 'ERROR'
            if ($kind -eq 'SupportPackage' -and $script:OpsSupportStageDir) { Remove-Item -LiteralPath $script:OpsSupportStageDir -Recurse -Force -ErrorAction SilentlyContinue; $script:OpsSupportStageDir = '' }
            if ($kind -eq 'Maintenance') { $settings = Get-OpsSettings; $settings.LastRunDate = ''; Save-OpsSettings $settings }
        }
        if ($kind -eq 'SupportPackage') { $script:OpsSupportStageDir = '' }
    } elseif ($script:OpsCloneProcess -and $script:OpsCloneProcess.HasExited) {
        $kind = [string]$script:OpsTaskKind
        $script:OpsCloneActive = $false; $script:OpsCloneProcess = $null; $script:OpsTaskKind = ''
        if ($kind -eq 'SupportPackage' -and $script:OpsSupportStageDir) { Remove-Item -LiteralPath $script:OpsSupportStageDir -Recurse -Force -ErrorAction SilentlyContinue; $script:OpsSupportStageDir = '' }
        Set-OpsOutput -Title ($kind + ' worker exited without a result.') -Lines @('No completion record was returned. Check the destination and task logs before retrying.')
        if ($kind -eq 'Maintenance') { $settings = Get-OpsSettings; $settings.LastRunDate = ''; Save-OpsSettings $settings }
        Add-UiLog ($kind + ' worker exited without writing a result.') 'ERROR'
    }
}

# -----------------------------------------------------------------------------
# Smart Mod Profiles — validated snapshots of the active/paused server loadout.
# Profiles never copy or delete mod files. Applying one requires the server to
# be stopped, a verified pre-change backup, and explicit user confirmation.
# -----------------------------------------------------------------------------
function Get-ModProfileFiles {
    if (-not (Test-Path -LiteralPath $script:ProfilesDir -PathType Container)) {
        New-Item -ItemType Directory -Path $script:ProfilesDir -Force | Out-Null
    }
    return @(Get-ChildItem -LiteralPath $script:ProfilesDir -Filter '*.json' -File -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending)
}

function Refresh-ModProfiles {
    if (-not $script:Controls.ModProfileCombo) { return }
    $selected = [string]$script:Controls.ModProfileCombo.SelectedItem
    $script:Controls.ModProfileCombo.Items.Clear()
    foreach ($file in @(Get-ModProfileFiles)) {
        try {
            $profile = Get-Content -LiteralPath $file.FullName -Raw -Encoding UTF8 | ConvertFrom-Json
            if (-not [string]::IsNullOrWhiteSpace([string]$profile.Name)) { [void]$script:Controls.ModProfileCombo.Items.Add([string]$profile.Name) }
        } catch { Add-UiLog ('Skipped unreadable mod profile: ' + $file.Name) 'WARN' }
    }
    if ($selected -and $script:Controls.ModProfileCombo.Items.Contains($selected)) { $script:Controls.ModProfileCombo.SelectedItem = $selected }
    elseif ($script:Controls.ModProfileCombo.Items.Count -gt 0) { $script:Controls.ModProfileCombo.SelectedIndex = 0 }
}

function Save-CurrentModProfile {
    Sync-ConfigFromDisk | Out-Null
    $name = ([string]$script:Controls.ModProfileNameBox.Text).Trim()
    if ([string]::IsNullOrWhiteSpace($name)) { throw 'Enter a profile name first.' }
    if ($name.Length -gt 40 -or $name -match '[\\/:*?"<>|]') { throw 'Profile name must be 1–40 characters and cannot contain \\ / : * ? " < > |.' }
    $active = @($script:Config.ActiveMods | ForEach-Object { [string]$_.Id } | Where-Object { $_ -match '^\d{6,}$' } | Select-Object -Unique)
    $paused = @($script:Config.DisabledMods | ForEach-Object { [string]$_.Id } | Where-Object { $_ -match '^\d{6,}$' } | Select-Object -Unique)
    $profile = [pscustomobject]@{
        SchemaVersion = 1
        Name = $name
        Created = (Get-Date).ToString('o')
        ActiveIds = $active
        DisabledIds = $paused
        ActiveCount = $active.Count
        PausedCount = $paused.Count
    }
    $safeName = [regex]::Replace($name, '[\x00-\x1F\\/:*?"<>|]', '').Trim()
    if ([string]::IsNullOrWhiteSpace($safeName)) { throw 'Choose a profile name containing letters or numbers.' }
    $path = Join-Path $script:ProfilesDir ($safeName + '.json')
    $temp = $path + '.tmp'
    $profile | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $temp -Encoding UTF8
    Move-Item -LiteralPath $temp -Destination $path -Force
    Refresh-ModProfiles
    $script:Controls.ModProfileCombo.SelectedItem = $name
    Write-History -Action 'Save mod profile' -Result 'Success' -Details ('Profile=' + $name + '; Active=' + $active.Count + '; Paused=' + $paused.Count)
    Add-UiLog ('Saved mod profile "' + $name + '" (' + $active.Count + ' active, ' + $paused.Count + ' paused).') 'SUCCESS'
}

function Remove-SelectedModProfile {
    $name = [string]$script:Controls.ModProfileCombo.SelectedItem
    if ([string]::IsNullOrWhiteSpace($name)) { throw 'Select a saved profile to delete.' }
    $file = @(Get-ModProfileFiles | Where-Object {
        try { ([string](Get-Content -LiteralPath $_.FullName -Raw -Encoding UTF8 | ConvertFrom-Json).Name) -ceq $name } catch { $false }
    } | Select-Object -First 1)
    if ($file.Count -eq 0) { throw 'The selected profile file could not be found. Refresh profiles and try again.' }
    $root = [IO.Path]::GetFullPath($script:ProfilesDir).TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    $target = [IO.Path]::GetFullPath($file[0].FullName)
    if (-not $target.StartsWith($root, [StringComparison]::OrdinalIgnoreCase) -or [IO.Path]::GetExtension($target) -ne '.json') {
        throw 'Profile deletion was blocked because the target is outside the profile directory.'
    }
    $choice = [System.Windows.MessageBox]::Show(
        ("Delete saved profile '{0}'?`n`nThis removes only its profile JSON. Installed mods, Workshop subscriptions and the current active loadout will not be changed." -f $name),
        'Delete Mod Profile', [System.Windows.MessageBoxButton]::YesNo, [System.Windows.MessageBoxImage]::Warning)
    if ($choice -ne [System.Windows.MessageBoxResult]::Yes) { Add-UiLog 'Profile deletion cancelled.' 'INFO'; return }
    Remove-Item -LiteralPath $target -Force -ErrorAction Stop
    Refresh-ModProfiles
    Write-History -Action 'Delete mod profile' -Result 'Success' -Details ('Profile=' + $name)
    Add-UiLog ('Deleted saved mod profile "' + $name + '". Installed mods were not changed.') 'SUCCESS'
}

function Apply-SelectedModProfile {
    if ((Get-ServerProcess).Count -gt 0) { throw 'Stop the DayZ server before applying a mod profile. No changes were made.' }
    if ($script:ModAddActiveId -or $script:ModAddQueue.Count -gt 0 -or (Test-ActiveModAddTaskLock)) { throw 'Wait for all Workshop add tasks to finish before applying a profile.' }
    if ($script:AIReviewActive -or (Test-HybridAIReviewLock)) { throw 'Wait for the AI review to finish before applying a profile.' }
    $name = [string]$script:Controls.ModProfileCombo.SelectedItem
    if ([string]::IsNullOrWhiteSpace($name)) { throw 'Select a saved mod profile first.' }
    $file = @(Get-ModProfileFiles | Where-Object { try { ([string](Get-Content -LiteralPath $_.FullName -Raw -Encoding UTF8 | ConvertFrom-Json).Name) -eq $name } catch { $false } } | Select-Object -First 1)
    if ($file.Count -eq 0) { throw 'The selected profile file could not be found. Refresh profiles and try again.' }
    $profile = Get-Content -LiteralPath $file[0].FullName -Raw -Encoding UTF8 | ConvertFrom-Json
    if ([int]$profile.SchemaVersion -ne 1) { throw 'This profile uses an unsupported schema version.' }
    $activeIds = @($profile.ActiveIds | ForEach-Object { [string]$_ } | Select-Object -Unique)
    $pausedIds = @($profile.DisabledIds | ForEach-Object { [string]$_ } | Select-Object -Unique)
    if (($activeIds + $pausedIds | Where-Object { $_ -notmatch '^\d{6,}$' }).Count -gt 0) { throw 'The profile contains an invalid Workshop ID.' }
    if (@($activeIds | Where-Object { $pausedIds -contains $_ }).Count -gt 0) { throw 'The profile lists the same mod as both active and paused.' }
    Sync-ConfigFromDisk | Out-Null
    $registered = @($script:Config.ActiveMods) + @($script:Config.DisabledMods)
    $byId = @{}
    foreach ($entry in $registered) {
        $id=[string]$entry.Id
        if ($id -and $byId.ContainsKey($id)) { throw ('The current registration contains duplicate Workshop ID ' + $id + '. Resolve the duplicate before applying a profile.') }
        if ($id) { $byId[$id]=$entry }
    }
    # Preserve mods registered after this profile was saved by placing them in paused state.
    $profileIds = @($activeIds) + @($pausedIds)
    $newlyRegisteredIds = @($registered | ForEach-Object { [string]$_.Id } | Where-Object { $_ -match '^\d{6,}$' -and $profileIds -notcontains $_ } | Select-Object -Unique)
    if ($newlyRegisteredIds.Count -gt 0) { $pausedIds = @($pausedIds) + @($newlyRegisteredIds) }
    $targetIds = @($activeIds) + @($pausedIds)
    foreach ($id in $targetIds) {
        if (-not $byId.ContainsKey($id)) { throw ('Profile requires mod ' + $id + ', which is not registered. Add/restore it first; no changes were made.') }
        $entry = $byId[$id]
        $folder = [string]$entry.Folder
        if ([string]::IsNullOrWhiteSpace($folder) -or $folder -match '[\\/]' -or $folder -in @('.', '..')) { throw ('Unsafe registered folder for Workshop ID ' + $id + '.') }
        $modPath = Join-Path $script:Config.ServerPath $folder
        if (-not (Test-Path -LiteralPath $modPath -PathType Container)) { throw ('Required profile folder is missing: ' + $folder + '.') }
        $info = Get-ModInfo -ModPath $modPath
        if ([string]$info.Id -ne $id -or [string]$info.PublishedId -ne $id -or -not $info.MetaExists -or [int]$info.PboCount -le 0 -or @($info.ZeroPbos).Count -gt 0) { throw ('Mod identity or PBO integrity check failed for ' + [string]$entry.Name + ' [' + $id + '].') }
    }
    # Every dependency of a target-active mod must also be target-active.
    foreach ($id in $activeIds) {
        $entry = $byId[$id]
        $modPath = Join-Path $script:Config.ServerPath ([string]$entry.Folder)
        $info = Get-ModInfo -ModPath $modPath
        foreach ($dep in @($info.Dependencies)) {
            $depId = [string]$dep
            if ($depId -match '^\d{6,}$' -and $activeIds -notcontains $depId) { throw ('Profile dependency check failed: ' + [string]$entry.Name + ' requires active mod ' + $depId + '. No changes were made.') }
        }
    }
    $activeNames = @($activeIds | ForEach-Object { [string]$byId[$_].Name })
    $pausedNames = @($pausedIds | ForEach-Object { [string]$byId[$_].Name })
    $summary = "APPLY MOD PROFILE: $name`n`nACTIVE ($($activeIds.Count))`n$($activeNames -join "`n")`n`nPAUSED ($($pausedIds.Count))`n$($pausedNames -join "`n")`n`nAll target folders, Workshop identities, PBOs and active dependencies passed local checks. A pre-change backup will be created. No mod files or Workshop subscriptions will be deleted. Apply this loadout?"
    $choice = [System.Windows.MessageBox]::Show($summary, 'Confirm Mod Profile', [System.Windows.MessageBoxButton]::YesNo, [System.Windows.MessageBoxImage]::Warning)
    if ($choice -ne [System.Windows.MessageBoxResult]::Yes) { Add-UiLog 'Mod profile application cancelled.' 'INFO'; return }
    $backup = New-PreChangeBackup -Reason ('BeforeApplyProfile_' + [regex]::Replace($name,'[^A-Za-z0-9_-]','_'))
    $oldActive = @($script:Config.ActiveMods)
    $oldPaused = @($script:Config.DisabledMods)
    try {
        $script:Config.ActiveMods = @($activeIds | ForEach-Object { $byId[$_] })
        $script:Config.DisabledMods = @($pausedIds | ForEach-Object { $byId[$_] })
        Save-Config -Object $script:Config
        $null = Write-ManagedLauncher
        Write-History -Action 'Apply mod profile' -Result 'Success' -Details ('Profile=' + $name + '; Active=' + $activeIds.Count + '; Paused=' + $pausedIds.Count + '; Backup=' + $backup)
        Refresh-ManagedMods; Refresh-Dashboard; Refresh-LaunchPreview
        Add-UiLog ('Applied mod profile "' + $name + '" after validation and backup. Review the launch preview before starting the server.') 'SUCCESS'
    } catch {
        $failure = $_.Exception.Message
        try {
            $script:Config.ActiveMods = $oldActive
            $script:Config.DisabledMods = $oldPaused
            Save-Config -Object $script:Config
            $null = Write-ManagedLauncher
        } catch { $failure += ' | Rollback needs attention: ' + $_.Exception.Message }
        Write-History -Action 'Apply mod profile rollback' -Result 'Failed' -Details $failure
        throw ('Profile was not applied successfully. Previous registrations were restored where possible: ' + $failure)
    }
}

# Navigation
# Custom borderless window controls. The shell remains resizable through WPF WindowChrome.
$script:Controls.MinimizeWindowButton.Add_Click({ $script:Window.WindowState = [System.Windows.WindowState]::Minimized })
$script:Controls.MaximizeWindowButton.Add_Click({
    if ($script:Window.WindowState -eq [System.Windows.WindowState]::Maximized) {
        $script:Window.WindowState = [System.Windows.WindowState]::Normal
        $script:Controls.MaximizeWindowButton.Content = '□'
    } else {
        $script:Window.WindowState = [System.Windows.WindowState]::Maximized
        $script:Controls.MaximizeWindowButton.Content = '❐'
    }
})
$script:Controls.CloseWindowButton.Add_Click({ $script:Window.Close() })
$script:Controls.CustomTitleBar = $script:Window.FindName('CustomTitleBar')
$script:Controls.CustomTitleBar.Add_PreviewMouseLeftButtonDown({
    param($sender,$e)
    if ($e.ButtonState -ne [System.Windows.Input.MouseButtonState]::Pressed) { return }
    $node = $e.OriginalSource
    while ($null -ne $node) {
        if ($node -is [System.Windows.Controls.Primitives.ButtonBase]) { return }
        try { $node = [System.Windows.Media.VisualTreeHelper]::GetParent($node) } catch { $node = $null }
    }
    if ($e.ClickCount -ge 2) {
        if ($script:Window.WindowState -eq [System.Windows.WindowState]::Maximized) { $script:Window.WindowState = [System.Windows.WindowState]::Normal; $script:Controls.MaximizeWindowButton.Content = '□' }
        else { $script:Window.WindowState = [System.Windows.WindowState]::Maximized; $script:Controls.MaximizeWindowButton.Content = '❐' }
        $e.Handled = $true
    } else {
        # No background timers, mouse hooks or quality switching run in the
        # native move loop. Let Windows handle window movement directly.
        $script:IsWindowDragging = $true
        try {
            $script:Window.DragMove()
            $e.Handled = $true
        } catch { }
        finally { $script:IsWindowDragging = $false }
    }
})
$script:Controls.TopDashboardButton.Add_Click({ Invoke-PageNavigation 'DashboardPanel' })
$script:Controls.TopModsButton.Add_Click({ Invoke-PageNavigation 'ModsPanel' })
$script:Controls.TopServersButton.Add_Click({ Invoke-PageNavigation 'DashboardPanel' })
$script:Controls.TopWorkshopButton.Add_Click({ Invoke-PageNavigation 'WorkshopPanel' })
$script:Controls.TopSettingsButton.Add_Click({ Invoke-PageNavigation 'SettingsPanel' })

$script:Controls.NavDashboard.Add_Click({ Invoke-PageNavigation 'DashboardPanel' })
$script:Controls.NavServerControl.Add_Click({ Invoke-PageNavigation 'DashboardPanel' })
$script:Controls.AboutButton.Add_Click({ [System.Windows.MessageBox]::Show("DayZ Ultimate Manager V4`nBuild 4.0.0-dev.16.1.8`nLocal-first DayZ server management with interactive Command Center gauges, Operations Studio and guarded Uninstall All Mods. High-risk changes require your approval.",'About DayZ Ultimate Manager',[System.Windows.MessageBoxButton]::OK,[System.Windows.MessageBoxImage]::Information) | Out-Null })
$script:Controls.NavMods.Add_Click({ Invoke-PageNavigation 'ModsPanel' })
$script:Controls.NavWorkshop.Add_Click({ Invoke-PageNavigation 'WorkshopPanel' })
$script:Controls.NavReports.Add_Click({ Invoke-PageNavigation 'ReportsPanel' })
$script:Controls.NavOperations.Add_Click({ Invoke-PageNavigation 'OperationsPanel' })
$script:Controls.NavBackups.Add_Click({ Invoke-PageNavigation 'BackupsPanel' })
$script:Controls.NavSettings.Add_Click({ Invoke-PageNavigation 'SettingsPanel' })
$script:Controls.GaugeServerButton.Add_Click({ Invoke-PageNavigation 'ModsPanel' })
$script:Controls.GaugeCpuButton.Add_Click({ Invoke-PageNavigation 'OperationsPanel'; try { Invoke-OpsDeepPerformance } catch { Show-Error $_.Exception.Message } })
$script:Controls.GaugeRamButton.Add_Click({ Invoke-PageNavigation 'OperationsPanel'; try { Invoke-OpsDeepPerformance } catch { Show-Error $_.Exception.Message } })
$script:Controls.GaugeDiskButton.Add_Click({ Invoke-PageNavigation 'OperationsPanel'; try { Invoke-OpsConfigurationStudio } catch { Show-Error $_.Exception.Message } })
$script:Controls.OpsConflictMapButton.Add_Click({ try { Invoke-OpsConflictMap } catch { Show-Error $_.Exception.Message } })
$script:Controls.OpsHealthPredictorButton.Add_Click({ try { Invoke-OpsHealthPredictor } catch { Show-Error $_.Exception.Message } })
$script:Controls.OpsUpdateControlButton.Add_Click({ try { Invoke-OpsUpdateControl } catch { Show-Error $_.Exception.Message } })
$script:Controls.OpsUpdateSimulatorButton.Add_Click({ try { Invoke-OpsUpdateSimulator } catch { Show-Error $_.Exception.Message } })
$script:Controls.OpsPerformanceButton.Add_Click({ try { Invoke-OpsDeepPerformance } catch { Show-Error $_.Exception.Message } })
$script:Controls.OpsConfigStudioButton.Add_Click({ try { Invoke-OpsConfigurationStudio } catch { Show-Error $_.Exception.Message } })
$script:Controls.OpsTimeMachineButton.Add_Click({ try { Invoke-OpsTimeMachinePoint } catch { Show-Error $_.Exception.Message } })
$script:Controls.OpsAutoMaintenanceButton.Add_Click({ try { Toggle-OpsDailyMaintenance } catch { Show-Error $_.Exception.Message } })
$script:Controls.SettingsAutoMaintenanceButton.Add_Click({ try { Toggle-OpsDailyMaintenance } catch { Show-Error $_.Exception.Message } })
$script:Controls.SettingsOpenAIButton.Add_Click({ Invoke-PageNavigation 'ReportsPanel' })
$script:Controls.SettingsOpenOperationsButton.Add_Click({ Invoke-PageNavigation 'OperationsPanel' })
$script:Controls.OpsSupportPackageButton.Add_Click({ try { New-OpsSupportPackage } catch { Show-Error $_.Exception.Message } })
$script:Controls.OpsCloneButton.Add_Click({ try { Start-OpsServerClone } catch { Show-Error $_.Exception.Message } })
$script:Controls.OpsIntelligenceDbButton.Add_Click({ try { Update-OpsModIntelligenceDatabase } catch { Show-Error $_.Exception.Message } })
$script:Controls.OpsOpenReportsButton.Add_Click({ try { Start-Process explorer.exe -ArgumentList ('"' + $script:ReportsDir + '"') } catch { Show-Error $_.Exception.Message } })

$script:Controls.RightNavMods.Add_Click({ Invoke-PageNavigation 'ModsPanel' })
$script:Controls.RightNavWorkshop.Add_Click({ Invoke-PageNavigation 'WorkshopPanel' })
$script:Controls.RightNavDiagnostics.Add_Click({ Invoke-PageNavigation 'ReportsPanel' })
$script:Controls.RightNavVault.Add_Click({ Invoke-PageNavigation 'BackupsPanel' })
$script:Controls.RightNavSettings.Add_Click({ Invoke-PageNavigation 'SettingsPanel' })
$script:Controls.RefreshButton.Add_Click({ try { Refresh-ManagedMods; Refresh-Dashboard; Refresh-LaunchPreview; Add-UiLog 'Command Center refreshed from local configuration and process state.' 'SUCCESS' } catch { Show-Error $_.Exception.Message } })
$script:Controls.RunHealthCheckButton.Add_Click({ try { Invoke-SystemHealthCheck } catch { Show-Error $_.Exception.Message } })
$script:Controls.RefreshLaunchPreviewButton.Add_Click({ try { Refresh-LaunchPreview; Add-UiLog 'Launch command preview refreshed. No files were written.' 'INFO' } catch { Show-Error $_.Exception.Message } })
$script:Controls.CopyLaunchPreviewButton.Add_Click({ try { [System.Windows.Clipboard]::SetText([string]$script:Controls.LaunchPreviewBox.Text); Add-UiLog 'Launch command preview copied to clipboard.' 'SUCCESS' } catch { Show-Error $_.Exception.Message } })
$script:Controls.StartServerButton.Add_Click({ try { Start-PrivateServer } catch { Show-Error $_.Exception.Message } })
$script:Controls.ScanQuickButton.Add_Click({ Invoke-PageNavigation 'WorkshopPanel'; try { Invoke-WorkshopScanUi } catch { Show-Error $_.Exception.Message } })
$script:Controls.OpenServerFolderButton.Add_Click({ try { Start-Process explorer.exe -ArgumentList ('"' + $script:Config.ServerPath + '"') } catch { Show-Error $_.Exception.Message } })
$script:Controls.OpenReportsFolderButton.Add_Click({ try { Start-Process explorer.exe -ArgumentList ('"' + $script:ReportsDir + '"') } catch { Show-Error $_.Exception.Message } })
$script:Controls.RefreshModsButton.Add_Click({ try { Refresh-ManagedMods; Add-UiLog 'Mod list refreshed.' } catch { Show-Error $_.Exception.Message } })
$script:Controls.SaveModProfileButton.Add_Click({ try { Save-CurrentModProfile } catch { Show-Error $_.Exception.Message } })
$script:Controls.ApplyModProfileButton.Add_Click({ try { Apply-SelectedModProfile } catch { Show-Error $_.Exception.Message } })
$script:Controls.DeleteModProfileButton.Add_Click({ try { Remove-SelectedModProfile } catch { Show-Error $_.Exception.Message } })
$script:Controls.CheckCurrentModsButton.Add_Click({ try { Invoke-CurrentModCompatibilityScan; Refresh-ManagedMods } catch { Show-Error $_.Exception.Message } })
$script:Controls.AuditDependenciesButton.Add_Click({ try { Invoke-ModDependencyAudit } catch { Show-Error $_.Exception.Message } })
$script:Controls.EnableDisabledModsButton.Add_Click({ try { Enable-SelectedDisabledMods } catch { Show-Error $_.Exception.Message } })
$script:Controls.DisableSelectedModsButton.Add_Click({ try { Remove-SelectedManagedMods -Mode Disable } catch { Show-Error $_.Exception.Message } })
$script:Controls.RemoveSelectedModsButton.Add_Click({ try { Remove-SelectedManagedMods -Mode Uninstall } catch { Show-Error $_.Exception.Message } })
$script:Controls.RemoveAllModsButton.Add_Click({ try { Remove-AllManagedMods } catch { Show-Error $_.Exception.Message } })
$script:Controls.BrightnessSlider.Add_ValueChanged({ try { Set-UiBrightness -Value $script:Controls.BrightnessSlider.Value } catch { } })
$script:Controls.AmbientAudioCheck.Add_Click({ try { Set-AmbientAudioState } catch { Show-Error $_.Exception.Message } })
$script:Controls.AudioVolumeSlider.Add_ValueChanged({ if ($script:AmbientPlayer) { try { $script:AmbientPlayer.Volume = [Math]::Max(0.0,[Math]::Min(0.35,([double]$script:Controls.AudioVolumeSlider.Value / 100.0))) } catch { } } })
$script:Controls.ResetAppearanceButton.Add_Click({
    $script:Controls.BrightnessSlider.Value = 58
    $script:Controls.SnowEnabledCheck.IsChecked = $true
    $script:Controls.AmbientAudioCheck.IsChecked = $false
    $script:Controls.AudioVolumeSlider.Value = 10
    Set-UiBrightness -Value 58
    Set-BackgroundMotionState
    Set-AmbientAudioState
    Add-UiLog 'Appearance and audio preferences reset to defaults.' 'INFO'
})
$script:Controls.AIQuickRunButton.Add_Click({ Invoke-PageNavigation 'ReportsPanel'; try { Start-HybridAIReview } catch { Show-Error $_.Exception.Message } })
$script:Controls.AIQuickOpenButton.Add_Click({ Invoke-PageNavigation 'ReportsPanel' })
$script:Controls.RunSafeRepairsButton.IsEnabled = $false
$script:Controls.AIResultsGrid.Add_SelectionChanged({ Update-AIFindingDetails })
$script:Controls.AICopyStepsButton.Add_Click({ try { Copy-AIFixSteps } catch { Show-Error $_.Exception.Message } })
$script:Controls.AIOpenSourceButton.Add_Click({ try { Open-AIFindingSource } catch { Show-Error $_.Exception.Message } })
$script:Controls.AIPauseCandidateButton.Add_Click({ try { Invoke-AIRecommendedPause } catch { Show-Error $_.Exception.Message } })
$script:Controls.AIUpdateCandidateButton.Add_Click({ try { Invoke-AIUpdateCandidateMod } catch { Show-Error $_.Exception.Message } })
$script:Controls.AIDeleteCandidateButton.Add_Click({ try { Invoke-AIDeleteCandidateMod } catch { Show-Error $_.Exception.Message } })
$script:Controls.AIEnableDependencyButton.Add_Click({ try { Invoke-AIEnablePausedDependency } catch { Show-Error $_.Exception.Message } })
$script:Controls.ModsSearchBox.Add_TextChanged({ try { Apply-ManagedModFilter } catch { Show-Error $_.Exception.Message } })
$script:Controls.ModsGrid.Add_SelectionChanged({ try { Update-SelectedModActionState } catch { Add-UiLog $_.Exception.Message 'WARN' } })
$modGridInlineActionHandler = [System.Windows.RoutedEventHandler]{
    param([object]$sender,[System.Windows.RoutedEventArgs]$eventArgs)
    $actionButton = $eventArgs.OriginalSource
    if ($actionButton -isnot [System.Windows.Controls.Button]) { return }
    $action = [string]$actionButton.Uid
    if ($action -notin @('UPDATE','PAUSE','UNINSTALL')) { return }
    $row = $actionButton.Tag
    if ($null -eq $row) { return }
    try {
        $script:Controls.ModsGrid.SelectedItems.Clear()
        $script:Controls.ModsGrid.SelectedItem = $row
        $script:Controls.ModsGrid.ScrollIntoView($row)
        switch ($action) {
            'UPDATE' { Update-SelectedRegisteredMod }
            'PAUSE' { Invoke-SelectedModPauseResume }
            'UNINSTALL' { Remove-SelectedManagedMods -Mode Uninstall; Refresh-ManagedMods; Refresh-Dashboard }
        }
        $eventArgs.Handled = $true
    } catch { Show-Error $_.Exception.Message }
}
$script:Controls.ModsGrid.AddHandler([System.Windows.Controls.Primitives.ButtonBase]::ClickEvent,$modGridInlineActionHandler)
$script:Controls.SelectedModOpenFolderButton.Add_Click({ try { Open-SelectedModFolder } catch { Show-Error $_.Exception.Message } })
$script:Controls.SelectedModUpdateButton.Add_Click({ try { Update-SelectedRegisteredMod } catch { Show-Error $_.Exception.Message } })
$script:Controls.SelectedModPauseResumeButton.Add_Click({ try { Invoke-SelectedModPauseResume } catch { Show-Error $_.Exception.Message } })
$script:Controls.SelectedModDependencyButton.Add_Click({ try { Show-SelectedModDependencies } catch { Show-Error $_.Exception.Message } })
$script:Controls.SelectedModDetailsButton.Add_Click({ try { Show-SelectedModDetails } catch { Show-Error $_.Exception.Message } })
$script:Controls.SelectedModUninstallButton.Add_Click({ try { Remove-SelectedManagedMods -Mode Uninstall; Refresh-ManagedMods } catch { Show-Error $_.Exception.Message } })
$script:Controls.ClearModsSearchButton.Add_Click({ $script:Controls.ModsSearchBox.Clear(); Apply-ManagedModFilter })
$script:Controls.WorkshopSearchBox.Add_TextChanged({ try { Apply-WorkshopFilter } catch { } })
$script:Controls.WorkshopGrid.Add_SelectionChanged({ try { Update-WorkshopSelectedActionState } catch { Add-UiLog $_.Exception.Message 'WARN' } })
$script:Controls.SearchWorkshopButton.Add_Click({ try { Open-SteamWorkshopSearch } catch { Show-Error $_.Exception.Message } })
$script:Controls.OpenWorkshopFromModsButton.Add_Click({ Invoke-PageNavigation 'WorkshopPanel'; try { Invoke-WorkshopScanUi } catch { Show-Error $_.Exception.Message } })
$script:Controls.AddModFromLibraryButton.Add_Click({ Invoke-PageNavigation 'WorkshopPanel'; try { Invoke-WorkshopScanUi } catch { Show-Error $_.Exception.Message } })
$script:Controls.ScanWorkshopButton.Add_Click({ try { Invoke-WorkshopScanUi } catch { Show-Error $_.Exception.Message } })
$script:Controls.AddSelectedModButton.Add_Click({ try { Start-WorkshopAddTask } catch { Add-UiLog $_.Exception.Message 'ERROR' } })
$script:Controls.UpdateSelectedModButton.Add_Click({ try { Update-SelectedWorkshopMod } catch { Show-Error $_.Exception.Message } })
$script:Controls.OpenWorkshopFolderButton.Add_Click({ try { $selected = $script:Controls.WorkshopGrid.SelectedItem; if ($null -eq $selected) { throw 'Select a Workshop item first.' }; $item = @($script:LastWorkshopState.Items | Where-Object { [string]$_.WorkshopID -eq [string]$selected.WorkshopID }) | Select-Object -First 1; if ($null -eq $item -or -not $item.FolderReady -or -not (Test-Path -LiteralPath ([string]$item.SourcePath) -PathType Container)) { throw 'The selected Workshop folder is not present locally.' }; Start-Process explorer.exe -ArgumentList ('"' + [string]$item.SourcePath + '"') -ErrorAction Stop } catch { Show-Error $_.Exception.Message } })
$script:Controls.RunDiagnosticsButton.Add_Click({ try { Invoke-LogReport } catch { Show-Error $_.Exception.Message } })
$script:Controls.RunHybridAIButton.Add_Click({ try { Start-HybridAIReview } catch { Show-Error $_.Exception.Message } })
$script:Controls.RunSafeRepairsButton.Add_Click({ try { Invoke-AISafeAutoRepair } catch { Show-Error $_.Exception.Message } })
$script:Controls.OpenReportsButton.Add_Click({ try { Start-Process explorer.exe -ArgumentList ('"' + $script:ReportsDir + '"') } catch { Show-Error $_.Exception.Message } })
$script:Controls.RefreshHistoryButton.Add_Click({ Refresh-History; Add-UiLog 'Activity history refreshed.' })
$script:Controls.QuickBackupButton.Add_Click({ try { $null = New-Backup -Type 'Quick' } catch { Show-Error $_.Exception.Message } })
$script:Controls.FullBackupButton.Add_Click({
    $answer = [System.Windows.MessageBox]::Show('The Full backup may be large. It includes world files and registered mod folders. The server must be stopped first. Continue?','Confirm Full Backup',[System.Windows.MessageBoxButton]::YesNo,[System.Windows.MessageBoxImage]::Warning)
    if ($answer -eq [System.Windows.MessageBoxResult]::Yes) { try { $null = New-Backup -Type 'Full' } catch { Show-Error $_.Exception.Message } }
})
$script:Controls.RestoreBackupButton.Add_Click({ try { Restore-SelectedBackup } catch { Show-Error $_.Exception.Message } })
$script:Controls.RefreshBackupsButton.Add_Click({ Refresh-Backups })
$script:Controls.SaveSettingsButton.Add_Click({
    try {
        Sync-ConfigFromDisk | Out-Null
        $serverPath = $script:Controls.ServerPathBox.Text.Trim()
        $workshopPath = $script:Controls.WorkshopPathBox.Text.Trim()
        $clientPath = $script:Controls.ClientPathBox.Text.Trim()
        $serverCfg = $script:Controls.ServerConfigBox.Text.Trim()
        $profiles = $script:Controls.ProfilesPathBox.Text.Trim()
        $port = 0
        if (-not [int]::TryParse($script:Controls.PortBox.Text.Trim(), [ref]$port) -or $port -lt 1 -or $port -gt 65535) { throw 'Invalid port number.' }
        if (-not (Test-Path -LiteralPath $serverPath -PathType Container)) { throw 'DayZServer path does not exist.' }
        if (-not (Test-Path -LiteralPath $workshopPath -PathType Container)) { throw 'Workshop path does not exist.' }
        if ([string]::IsNullOrWhiteSpace($clientPath) -or [string]::IsNullOrWhiteSpace($serverCfg) -or [string]::IsNullOrWhiteSpace($profiles)) { throw 'Do not leave any path or file name empty.' }
        $script:Config.ServerPath = $serverPath
        $script:Config.WorkshopPath = $workshopPath
        $script:Config.DayZClientPath = $clientPath
        $script:Config.ServerConfig = $serverCfg
        $script:Config.ProfilesPath = $profiles
        $script:Config.Port = $port
        $script:Config.BackgroundMotionEnabled = $false
        $script:Config.SnowfallEnabled = $false # legacy compatibility; animation is permanently disabled
        $script:Config.UiBrightness = [Math]::Round([double]$script:Controls.BrightnessSlider.Value,0)
        $script:Config.AmbientAudioEnabled = ($script:Controls.AmbientAudioCheck.IsChecked -eq $true)
        $script:Config.AmbientAudioVolume = [Math]::Round([double]$script:Controls.AudioVolumeSlider.Value,0)
        Save-Config -Object $script:Config
        Write-History -Action 'Save settings' -Result 'Success' -Details 'Server, Workshop and client paths updated'
        Add-UiLog 'Settings saved to this application copy.' 'SUCCESS'
        Refresh-Dashboard
    } catch { Show-Error $_.Exception.Message }
})

# Initial refresh and light periodic monitoring.
Refresh-Dashboard
Refresh-ManagedMods
Refresh-ModProfiles
$opsSettingsOnStart = Get-OpsSettings
if ($opsSettingsOnStart.AutoMaintenanceEnabled) { $script:Controls.OpsAutoMaintenanceButton.Content = 'DISABLE DAILY MAINTENANCE'; $script:Controls.SettingsAutoMaintenanceButton.Content = 'DISABLE DAILY MAINTENANCE' }
Update-WorkshopSelectedActionState
Refresh-Backups
Refresh-LaunchPreview
if ($script:Controls.RightAIStatusText) { $script:Controls.RightAIStatusText.Text = 'Ready · run a local review to inspect RPT findings.' }
Add-UiLog 'DayZ Ultimate Manager V4 4.0.0-dev.16.1.8 started. Static Command Center background; all background motion remains disabled. Uninstall All Mods is available with dependency and Recovery Vault safeguards.' 'SUCCESS'
$timer = New-Object System.Windows.Threading.DispatcherTimer
$timer.Interval = [TimeSpan]::FromMilliseconds(750)
$timer.Add_Tick({
    try { Poll-ModAddTask } catch { Add-UiLog ('Mod-add task monitor: ' + $_.Exception.Message) 'WARN' }
    try { Poll-WorkshopScanTask } catch { Add-UiLog ('Workshop scan monitor: ' + $_.Exception.Message) 'WARN' }
    try { Poll-WorkshopUpdateTask } catch { Add-UiLog ('Workshop update monitor: ' + $_.Exception.Message) 'WARN' }
    try { Poll-HybridAIReview } catch { Add-UiLog ('Hybrid AI task monitor: ' + $_.Exception.Message) 'WARN' }
    try { Poll-OpsServerClone } catch { Add-UiLog ('Operations clone monitor: ' + $_.Exception.Message) 'WARN' }
    if ((Get-Date) -ge $script:OpsLastMaintenanceCheck) { try { Invoke-OpsScheduledMaintenanceIfDue } catch { Add-UiLog ('Scheduled maintenance: ' + $_.Exception.Message) 'WARN' }; $script:OpsLastMaintenanceCheck = (Get-Date).AddMinutes(1) }
    if ((Get-Date) -ge $script:DashboardRefreshDue) {
        try { Refresh-Dashboard } catch { Add-UiLog ('Telemetry refresh: ' + $_.Exception.Message) 'WARN' }
        $script:DashboardRefreshDue = (Get-Date).AddSeconds(5)
    }
})
$timer.Start()
$script:Window.Add_ContentRendered({
    try { Set-FrozenVideoPlayback -Enabled $false } catch { Add-UiLog $_.Exception.Message 'WARN' }
    try { Initialize-CinematicBackground } catch { Add-UiLog ('Static background setup: ' + $_.Exception.Message) 'WARN' }
})
$script:Window.Add_Closed({ $timer.Stop(); if ($script:AmbientPlayer) { try { $script:AmbientPlayer.Stop(); $script:AmbientPlayer.Close() } catch { } } })
[void]$script:Window.ShowDialog()
