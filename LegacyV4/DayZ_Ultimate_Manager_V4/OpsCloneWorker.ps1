#requires -Version 5.1
# Background worker for large Operations Studio file tasks. No WPF or UI thread.
[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$RequestFile)
$ErrorActionPreference = 'Stop'
$request = $null
$result = $null
$script:CreatedCloneDestination = $null
$script:CloneOperationSucceeded = $false
function Invoke-VerifiedRobocopy {
    param([string]$Source,[string]$Destination,[string]$LogPath,[string[]]$ExtraArgs=@())
    $argsList = @($Source,$Destination,'/E','/COPY:DAT','/DCOPY:DAT','/R:1','/W:1','/MT:2','/XJ','/NP',('/LOG:' + $LogPath)) + $ExtraArgs
    & robocopy.exe @argsList | Out-Null
    $code = [int]$LASTEXITCODE
    if ($code -ge 8) { throw ('Robocopy failed with exit code ' + $code + '. See ' + $LogPath) }
    return $code
}
try {
    if (-not (Test-Path -LiteralPath $RequestFile -PathType Leaf)) { throw 'Operations request file was not found.' }
    $request = Get-Content -LiteralPath $RequestFile -Raw -Encoding UTF8 | ConvertFrom-Json
    $action = [string]$request.Action
    $resultPath = [string]$request.ResultPath
    switch ($action) {
        'Clone' {
            $sourceServer = [IO.Path]::GetFullPath([string]$request.SourceServer).TrimEnd('\')
            $sourceApp = [IO.Path]::GetFullPath([string]$request.SourceApp).TrimEnd('\')
            $destination = [IO.Path]::GetFullPath([string]$request.Destination).TrimEnd('\')
            if (-not (Test-Path -LiteralPath $sourceServer -PathType Container)) { throw 'Source server directory does not exist.' }
            if (-not (Test-Path -LiteralPath $sourceApp -PathType Container)) { throw 'Source manager directory does not exist.' }
            if (Test-Path -LiteralPath $destination) { throw 'Clone destination already exists; no files were overwritten.' }
            foreach ($source in @($sourceServer,$sourceApp)) {
                if ($destination.StartsWith($source + '\',[StringComparison]::OrdinalIgnoreCase) -or $source.StartsWith($destination + '\',[StringComparison]::OrdinalIgnoreCase)) { throw ('Clone destination overlaps source directory: ' + $source) }
            }
            $serverTarget = Join-Path $destination 'Server'
            $managerTarget = Join-Path $destination 'Manager'
            New-Item -ItemType Directory -Path $destination -Force | Out-Null
            $script:CreatedCloneDestination = $destination
            $logServer = Join-Path $destination 'robocopy-server.log'
            $logManager = Join-Path $destination 'robocopy-manager.log'
            $serverCode = Invoke-VerifiedRobocopy -Source $sourceServer -Destination $serverTarget -LogPath $logServer
            $excludeBackups = Join-Path $sourceApp 'Backups'
            $excludeReports = Join-Path $sourceApp 'Reports'
            $excludeTasks = Join-Path (Join-Path $sourceApp 'Data') 'BackgroundTasks'
            $managerCode = Invoke-VerifiedRobocopy -Source $sourceApp -Destination $managerTarget -LogPath $logManager -ExtraArgs @('/XD',$excludeBackups,$excludeReports,$excludeTasks)
            $managerConfig = Join-Path (Join-Path $managerTarget 'Data') 'manager.config.json'
            if (-not (Test-Path -LiteralPath $managerConfig -PathType Leaf)) { throw 'The cloned manager configuration file is missing.' }
            $config = Get-Content -LiteralPath $managerConfig -Raw -Encoding UTF8 | ConvertFrom-Json
            $config.ServerPath = $serverTarget
            if ([IO.Path]::IsPathRooted([string]$config.ProfilesPath)) { $config.ProfilesPath = 'config' }
            $config | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath ($managerConfig + '.tmp') -Encoding UTF8
            Move-Item -LiteralPath ($managerConfig + '.tmp') -Destination $managerConfig -Force
            @('DAYZ ULTIMATE MANAGER V4 — TEST CLONE',('Created: ' + (Get-Date -Format 'yyyy-MM-dd HH:mm:ss')),('Server folder: ' + $serverTarget),('Manager folder: ' + $managerTarget),'The cloned manager configuration points to the cloned server folder.','Steam Workshop cache path remains shared with the source configuration. No Steam subscriptions were changed.','The clone is separate on disk. Configure a separate server port before starting the clone.','Review the cloned manager settings before starting it.') | Set-Content -LiteralPath (Join-Path $destination 'CLONE_README.txt') -Encoding UTF8
            $result = [pscustomobject]@{ Success=$true; Action=$action; Message='Server and manager clone completed.'; Destination=$destination; ServerPath=$serverTarget; ManagerPath=$managerTarget; RobocopyExitCodes=@($serverCode,$managerCode) }
            $script:CloneOperationSucceeded = $true
        }
        'Backup' {
            $destination = [IO.Path]::GetFullPath([string]$request.Destination)
            if (Test-Path -LiteralPath $destination) { throw 'Recovery point destination already exists; no files were overwritten.' }
            New-Item -ItemType Directory -Path $destination -Force | Out-Null
            $manifestEntries = New-Object System.Collections.Generic.List[object]
            $index = 0
            foreach ($entry in @($request.Entries)) {
                $index++
                $source = [string]$entry.Source
                if (-not (Test-Path -LiteralPath $source)) { throw ('Backup source disappeared: ' + $source) }
                $relative = [string]$entry.Relative
                if ([string]::IsNullOrWhiteSpace($relative) -or $relative -match '(^|[\\/])\.\.([\\/]|$)') { throw ('Unsafe backup relative path: ' + $relative) }
                $target = Join-Path $destination $relative
                $parent = Split-Path -Parent $target
                if (-not (Test-Path -LiteralPath $parent)) { New-Item -ItemType Directory -Path $parent -Force | Out-Null }
                if ([bool]$entry.IsDirectory) {
                    $copyLog = Join-Path $destination ('robocopy-backup-' + $index + '.log')
                    $null = Invoke-VerifiedRobocopy -Source $source -Destination $target -LogPath $copyLog
                    Remove-Item -LiteralPath $copyLog -Force -ErrorAction SilentlyContinue
                } else {
                    Copy-Item -LiteralPath $source -Destination $target -Force
                }
                $manifestEntries.Add([pscustomobject]@{ Relative=$relative; Destination=[string]$entry.Destination; IsDirectory=[bool]$entry.IsDirectory })
            }
            $manifest = [pscustomobject]@{ Version='1.0'; Type='Full'; Created=(Get-Date).ToString('yyyy-MM-dd HH:mm:ss'); ServerPath=[string]$request.ServerPath; ConfigSnapshot=[string]$request.ConfigFile; Entries=@($manifestEntries.ToArray()); Note='Full file-level recovery point created by Operations Studio. Restore requires the server to be stopped. The full Steam Workshop cache is not included.' }
            $manifest | ConvertTo-Json -Depth 15 | Set-Content -LiteralPath (Join-Path $destination 'backup_manifest.json') -Encoding UTF8
            $result = [pscustomobject]@{ Success=$true; Action=$action; Message='Full Time Machine recovery point created.'; Destination=$destination; EntryCount=$manifestEntries.Count }
        }
        'Maintenance' {
            $server = [string]$request.ServerPath
            $workshop = [string]$request.WorkshopPath
            $serverConfig = [string]$request.ServerConfig
            $reportDir = [string]$request.ReportsDirectory
            if (-not (Test-Path -LiteralPath $reportDir -PathType Container)) { New-Item -ItemType Directory -Path $reportDir -Force | Out-Null }
            $lines = New-Object System.Collections.Generic.List[string]
            $lines.Add('AUTOMATED DAILY INTEGRITY CHECK — BACKGROUND WORKER')
            $lines.Add(('Run: ' + (Get-Date -Format 'yyyy-MM-dd HH:mm:ss')))
            $lines.Add('Read-only checks. No mod, server, Workshop, key or configuration files were changed.')
            $serverExe = Join-Path $server 'DayZServer_x64.exe'
            $configPath = Join-Path $server $serverConfig
            foreach ($check in @(@{Name='Server directory';Path=$server},@{Name='Server executable';Path=$serverExe},@{Name='Server configuration';Path=$configPath},@{Name='Workshop directory';Path=$workshop},@{Name='Manager configuration';Path=[string]$request.ManagerConfig})) {
                if (Test-Path -LiteralPath $check.Path) { $lines.Add(('[PASS] {0}: present' -f $check.Name)) }
                else { $lines.Add(('[WARN] {0}: missing — {1}' -f $check.Name,$check.Path)) }
            }
            try {
                Get-Content -LiteralPath ([string]$request.ManagerConfig) -Raw -Encoding UTF8 | ConvertFrom-Json -ErrorAction Stop | Out-Null
                $lines.Add('[PASS] Manager configuration JSON: parses successfully')
            } catch { $lines.Add(('[WARN] Manager configuration JSON could not be parsed: ' + $_.Exception.Message)) }
            foreach ($mod in @($request.Mods)) {
                $modPath = Join-Path $server ([string]$mod.Folder)
                if (Test-Path -LiteralPath $modPath -PathType Container) { $lines.Add(('[PASS] Registered mod folder {0} [{1}]' -f $mod.Folder,$mod.Id)) }
                else { $lines.Add(('[BLOCKER] Registered mod folder missing {0} [{1}]' -f $mod.Folder,$mod.Id)) }
            }
            try {
                $os = Get-CimInstance Win32_OperatingSystem -ErrorAction Stop
                $freeGb = [Math]::Round(($os.FreePhysicalMemory * 1KB) / 1GB,1)
                $lines.Add(('Physical memory available: ' + $freeGb + ' GB'))
            } catch { $lines.Add('Windows memory counters unavailable: ' + $_.Exception.Message) }
            try {
                $driveRoot = [IO.Path]::GetPathRoot($server)
                $drive = Get-CimInstance Win32_LogicalDisk -Filter ("DeviceID='" + $driveRoot.TrimEnd('\') + "'") -ErrorAction Stop
                if ($drive) { $lines.Add(('Server volume free space: ' + [Math]::Round($drive.FreeSpace / 1GB,1) + ' GB')) }
            } catch { $lines.Add('Server volume counters unavailable.') }
            $report = Join-Path $reportDir ('Daily_Maintenance_' + (Get-Date -Format 'yyyyMMdd_HHmmss') + '.txt')
            Set-Content -LiteralPath $report -Value $lines.ToArray() -Encoding UTF8
            $result = [pscustomobject]@{ Success=$true; Action=$action; Message='Daily integrity check completed.'; Destination=$report; ReportPath=$report; CheckedMods=@($request.Mods).Count }
        }
        'SupportPackage' {
            $stage = [IO.Path]::GetFullPath([string]$request.StageDirectory)
            $destination = [IO.Path]::GetFullPath([string]$request.Destination)
            if (-not (Test-Path -LiteralPath $stage -PathType Container)) { throw 'Support package staging directory does not exist.' }
            $copied = New-Object System.Collections.Generic.List[string]
            $skipped = New-Object System.Collections.Generic.List[string]
            foreach ($file in @($request.Files)) {
                $source = [string]$file.Source
                $relative = [string]$file.Relative
                if (-not (Test-Path -LiteralPath $source -PathType Leaf)) { $skipped.Add('Missing: ' + $source); continue }
                $fi = Get-Item -LiteralPath $source
                if ([long]$fi.Length -gt [long]$file.MaxBytes) { $skipped.Add('Over size limit: ' + $fi.Name); continue }
                $target = Join-Path $stage $relative
                $parent = Split-Path -Parent $target
                if (-not (Test-Path -LiteralPath $parent)) { New-Item -ItemType Directory -Path $parent -Force | Out-Null }
                Copy-Item -LiteralPath $source -Destination $target -Force
                $copied.Add($relative)
            }
            @('Support package content manifest','',('Files copied: ' + $copied.Count),$copied.ToArray(),'','Skipped: ' + $skipped.Count,$skipped.ToArray()) | Set-Content -LiteralPath (Join-Path $stage 'PACKAGE_CONTENTS.txt') -Encoding UTF8
            if (Test-Path -LiteralPath $destination) { throw 'Support package ZIP already exists.' }
            Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $destination -CompressionLevel Optimal
            Remove-Item -LiteralPath $stage -Recurse -Force
            $result = [pscustomobject]@{ Success=$true; Action=$action; Message='Support package ZIP created.'; Destination=$destination; FilesCopied=$copied.Count; FilesSkipped=$skipped.Count }
        }
        default { throw ('Unknown Operations worker action: ' + $action) }
    }
} catch {
    $failureMessage = $_.Exception.Message
    if ($script:CreatedCloneDestination -and $request -and [string]$request.Action -eq 'Clone' -and -not $script:CloneOperationSucceeded) {
        try { if (Test-Path -LiteralPath $script:CreatedCloneDestination -PathType Container) { Remove-Item -LiteralPath $script:CreatedCloneDestination -Recurse -Force -ErrorAction Stop } }
        catch { $failureMessage += ' | Partial clone cleanup failed: ' + $_.Exception.Message }
    }
    $result = [pscustomobject]@{ Success=$false; Action=$(if ($request) { [string]$request.Action } else { 'Unknown' }); Message=$failureMessage; Destination=$(if ($request) { [string]$request.Destination } else { '' }); ServerPath=''; ManagerPath='' }
}
try {
    $tmp = [string]$request.ResultPath + '.tmp'
    $result | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $tmp -Encoding UTF8
    Move-Item -LiteralPath $tmp -Destination ([string]$request.ResultPath) -Force
} catch { }
