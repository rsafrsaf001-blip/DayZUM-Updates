#requires -Version 5.1
[CmdletBinding()]
param(
    [string]$InstallPath
)

$ErrorActionPreference = 'Stop'
$BuildVersion = '4.0.0-dev.16.1.8'
$ProductId = 'DayZUltimateManager'

function Write-Info { param([string]$Message) Write-Host ('[INFO] ' + $Message) -ForegroundColor Cyan }
function Write-Pass { param([string]$Message) Write-Host ('[PASS] ' + $Message) -ForegroundColor Green }
function Write-Warn { param([string]$Message) Write-Host ('[WARN] ' + $Message) -ForegroundColor Yellow }

function Test-ManagerInstallation {
    param([string]$Path)
    if ([string]::IsNullOrWhiteSpace($Path) -or -not (Test-Path -LiteralPath $Path -PathType Container)) { return $false }
    $required = @(
        (Join-Path $Path 'DayZ_Ultimate_Manager.ps1'),
        (Join-Path $Path 'SteamWorkshopBridge.cs'),
        (Join-Path $Path 'Data\manager.config.json')
    )
    foreach ($file in $required) {
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { return $false }
    }
    $compactCore = Join-Path $Path 'Core\DayZUM.Core.psm1'
    $legacyCore = Join-Path $Path 'Modules\DayZUM.HybridAI.psm1'
    return ((Test-Path -LiteralPath $compactCore -PathType Leaf) -or (Test-Path -LiteralPath $legacyCore -PathType Leaf))
}

function Get-DesktopRoots {
    $roots = New-Object System.Collections.Generic.List[string]
    $known = @(
        [Environment]::GetFolderPath('Desktop'),
        (Join-Path $env:USERPROFILE 'Desktop')
    )
    if (-not [string]::IsNullOrWhiteSpace($env:OneDrive)) { $known += (Join-Path $env:OneDrive 'Desktop') }
    foreach ($root in $known) {
        if ([string]::IsNullOrWhiteSpace($root)) { continue }
        $full = [IO.Path]::GetFullPath($root)
        if ((Test-Path -LiteralPath $full -PathType Container) -and -not ($roots -contains $full)) { $roots.Add($full) }
    }
    return @($roots)
}

function Get-ExistingInstallations {
    param([string]$ExcludePath)
    $found = New-Object System.Collections.Generic.List[string]
    $excludeFull = ''
    if (-not [string]::IsNullOrWhiteSpace($ExcludePath)) { $excludeFull = [IO.Path]::GetFullPath($ExcludePath).TrimEnd('\') }
    foreach ($desktopRoot in @(Get-DesktopRoots)) {
        foreach ($directory in @(Get-ChildItem -LiteralPath $desktopRoot -Directory -Force -ErrorAction SilentlyContinue)) {
            $full = [IO.Path]::GetFullPath($directory.FullName)
            if ($excludeFull -and $full.TrimEnd('\') -eq $excludeFull) { continue }
            # Detect a real installation by its executable script, bridge, and local Data config,
            # regardless of whether the user has renamed the enclosing folder.
            if (Test-ManagerInstallation -Path $full) {
                if (-not ($found -contains $full)) { $found.Add($full) }
            }
        }
    }
    return @($found)
}

function Copy-FolderContents {
    param([string]$Source, [string]$Destination)
    if (-not (Test-Path -LiteralPath $Source -PathType Container)) { return }
    if (-not (Test-Path -LiteralPath $Destination -PathType Container)) { New-Item -ItemType Directory -Path $Destination -Force | Out-Null }
    foreach ($item in @(Get-ChildItem -LiteralPath $Source -Force)) {
        Copy-Item -LiteralPath $item.FullName -Destination $Destination -Recurse -Force
    }
}

function Get-FolderTreeHash {
    param([Parameter(Mandatory=$true)][string]$Path)
    if (-not (Test-Path -LiteralPath $Path -PathType Container)) { return '' }
    $root = [IO.Path]::GetFullPath($Path).TrimEnd([char[]]@('\','/'))
    $builder = New-Object System.Text.StringBuilder
    $entries = @(Get-ChildItem -LiteralPath $root -Recurse -Force -ErrorAction Stop | Sort-Object FullName)
    foreach ($entry in $entries) {
        if (($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw ('A reparse point was found inside the preserved data tree: ' + $entry.FullName) }
        $relative = $entry.FullName.Substring($root.Length).TrimStart([char[]]@('\','/'))
        if ($entry.PSIsContainer) {
            [void]$builder.Append('DIR|').Append($relative).Append("`n")
        } else {
            $hash = (Get-FileHash -LiteralPath $entry.FullName -Algorithm SHA256 -ErrorAction Stop).Hash
            [void]$builder.Append('FILE|').Append($relative).Append('|').Append([string]$entry.Length).Append('|').Append($hash).Append("`n")
        }
    }
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $bytes = [Text.Encoding]::UTF8.GetBytes($builder.ToString())
        return ([BitConverter]::ToString($sha.ComputeHash($bytes))).Replace('-','')
    } finally { $sha.Dispose() }
}

if (-not [Environment]::Is64BitProcess) { throw 'Run the installer using 64-bit Windows PowerShell.' }
if ($PSVersionTable.PSVersion.Major -lt 5 -or ($PSVersionTable.PSVersion.Major -eq 5 -and $PSVersionTable.PSVersion.Minor -lt 1)) {
    throw 'Windows PowerShell 5.1 or later is required.'
}

$SourceRoot = [IO.Path]::GetFullPath((Split-Path -Parent $MyInvocation.MyCommand.Path))
$SourceApp = Join-Path $SourceRoot 'DayZ_Ultimate_Manager.ps1'
$SourceBridge = Join-Path $SourceRoot 'SteamWorkshopBridge.cs'
$SourceHiddenLauncher = Join-Path $SourceRoot 'Start_DayZ_Ultimate_Manager.vbs'
$SourceDiagnosticLauncher = Join-Path $SourceRoot 'Start_DayZ_Ultimate_Manager_Launcher.ps1'
$SourceConfig = Join-Path $SourceRoot 'Data\manager.config.json'
$SourceCore = Join-Path $SourceRoot 'Core\DayZUM.Core.psm1'
$SourceIcon = Join-Path $SourceRoot 'Assets\dayzum-emblem.ico'
$SourceAmbientAudio = Join-Path $SourceRoot 'Assets\ambient-loop.wav'
$SourceBackgroundImage = Join-Path $SourceRoot 'Assets\Economy_Skyline_Background.jpg'
foreach ($file in @($SourceApp, $SourceBridge, $SourceConfig, $SourceCore, $SourceIcon, $SourceAmbientAudio, $SourceBackgroundImage, $SourceHiddenLauncher, $SourceDiagnosticLauncher)) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Required package file is missing: $file" }
}

$configSourceObject = Get-Content -LiteralPath $SourceConfig -Raw -Encoding UTF8 | ConvertFrom-Json
if ([string]$configSourceObject.WorkshopAppId -ne '221100') { throw 'The package configuration does not target DayZ Workshop App ID 221100.' }

$desktop = [Environment]::GetFolderPath('Desktop')
if ([string]::IsNullOrWhiteSpace($desktop)) { $desktop = Join-Path $env:USERPROFILE 'Desktop' }

if ([string]::IsNullOrWhiteSpace($InstallPath)) {
    $candidates = @(Get-ExistingInstallations -ExcludePath $SourceRoot)
    if ($candidates.Count -gt 1) {
        $list = ($candidates | ForEach-Object { '  ' + $_ }) -join [Environment]::NewLine
        throw ('More than one existing installation was found. No folder was selected and no files were changed.' + [Environment]::NewLine + $list + [Environment]::NewLine + 'Run Install.ps1 again with -InstallPath and the exact folder to upgrade.')
    } elseif ($candidates.Count -eq 1) {
        $InstallPath = $candidates[0]
        Write-Info ('Existing installation selected for in-place upgrade: ' + $InstallPath)
    } else {
        $InstallPath = Join-Path $desktop 'DayZ Ultimate Manager V4 DEV 16.1.8'
        if (Test-Path -LiteralPath $InstallPath) {
            throw ('The fresh-install destination already exists and is not a recognized manager installation. Choose another folder or inspect it manually; no files were changed: ' + $InstallPath)
        }
        Write-Info ('No previous installation was found. A fresh installation will be created at: ' + $InstallPath)
    }
} else {
    $InstallPath = [IO.Path]::GetFullPath($InstallPath)
    if ((Test-Path -LiteralPath $InstallPath) -and -not (Test-ManagerInstallation -Path $InstallPath)) {
        throw ('The selected folder exists but is not a recognized DayZ Ultimate Manager installation. No files were changed: ' + $InstallPath)
    }
    if (Test-Path -LiteralPath $InstallPath) { Write-Info ('Explicit installation selected for in-place upgrade: ' + $InstallPath) }
    else { Write-Info ('Explicit installation folder selected for a clean install: ' + $InstallPath) }
}

$InstallPath = [IO.Path]::GetFullPath($InstallPath)
if ($InstallPath.TrimEnd('\') -eq $SourceRoot.TrimEnd('\')) {
    throw 'The install target cannot be the extracted package source folder. Choose a separate installation folder.'
}

$runningManagers = @()
try {
    $processes = @(Get-CimInstance -ClassName Win32_Process -ErrorAction Stop | Where-Object { $_.Name -in @('powershell.exe','pwsh.exe') -and $_.CommandLine -like '*DayZ_Ultimate_Manager.ps1*' })
    foreach ($process in $processes) {
        if ($process.CommandLine -like ('*' + [IO.Path]::GetFileName($InstallPath) + '*')) { $runningManagers += $process }
    }
} catch {
    throw 'Could not inspect running PowerShell processes. Close DayZ Ultimate Manager manually, then run the installer again. No files were changed.'
}
if ($runningManagers.Count -gt 0) { throw 'DayZ Ultimate Manager appears to be running. Close it before installing or upgrading.' }

$parent = Split-Path -Parent $InstallPath
if (-not (Test-Path -LiteralPath $parent -PathType Container)) { New-Item -ItemType Directory -Path $parent -Force | Out-Null }
$leaf = Split-Path -Leaf $InstallPath
$stamp = Get-Date -Format 'yyyyMMdd_HHmmss'
$stage = Join-Path $parent ('.' + $leaf + '.stage_' + $stamp)
$rollback = Join-Path $parent ('.' + $leaf + '.rollback_' + $stamp)
$targetExisted = Test-Path -LiteralPath $InstallPath -PathType Container
$preservedConfigHash = $null
$preservedDataTreeHash = $null
$preservedReportsTreeHash = $null
$preservedBackupsTreeHash = $null
$preservedServerLauncherHash = $null
if ($targetExisted) {
    $liveConfigPath = Join-Path $InstallPath 'Data\manager.config.json'
    if (-not (Test-Path -LiteralPath $liveConfigPath -PathType Leaf)) { throw ('The existing installation has no Data\manager.config.json. No files were changed: ' + $liveConfigPath) }
    $dataRoot = Join-Path $InstallPath 'Data'
    $dataAttributes = (Get-Item -LiteralPath $dataRoot -Force).Attributes
    if (($dataAttributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw 'The existing Data folder is a reparse point. Upgrade stopped without changing files.' }
    $preservedConfigHash = (Get-FileHash -LiteralPath $liveConfigPath -Algorithm SHA256 -ErrorAction Stop).Hash
    $preservedDataTreeHash = Get-FolderTreeHash -Path $dataRoot
    $liveReportsRoot = Join-Path $InstallPath 'Reports'
    $liveBackupsRoot = Join-Path $InstallPath 'Backups'
    if (Test-Path -LiteralPath $liveReportsRoot -PathType Container) { $preservedReportsTreeHash = Get-FolderTreeHash -Path $liveReportsRoot }
    if (Test-Path -LiteralPath $liveBackupsRoot -PathType Container) { $preservedBackupsTreeHash = Get-FolderTreeHash -Path $liveBackupsRoot }
    $liveServerLauncher = Join-Path $InstallPath 'Start_DayZ_Managed_Server.bat'
    if (Test-Path -LiteralPath $liveServerLauncher -PathType Leaf) { $preservedServerLauncherHash = (Get-FileHash -LiteralPath $liveServerLauncher -Algorithm SHA256 -ErrorAction Stop).Hash }
}
$oldMoved = $false
$newInstalled = $false
if ((Test-Path -LiteralPath $stage) -or (Test-Path -LiteralPath $rollback)) {
    throw 'A staging or rollback folder with the current timestamp already exists. No files were changed; run the installer again.'
}

try {
    New-Item -ItemType Directory -Path $stage -Force | Out-Null

    if ($targetExisted) {
        # Preserve all existing files and directories first, including custom items unknown to the installer.
        Copy-FolderContents -Source $InstallPath -Destination $stage
    }

    # Overlay application files, but never replace user runtime data during an upgrade.
    foreach ($item in @(Get-ChildItem -LiteralPath $SourceRoot -Force)) {
        if ($item.Name -in @('Data','Reports','Backups')) { continue }
        # The managed server launcher is generated/user state. Preserve it on upgrades;
        # the application regenerates it from the latest approved ActiveMods list at Start.
        if ($targetExisted -and $item.Name -eq 'Start_DayZ_Managed_Server.bat') { continue }
        Copy-Item -LiteralPath $item.FullName -Destination $stage -Recurse -Force
    }

    foreach ($runtimeFolder in @('Data','Reports','Backups')) {
        $stageFolder = Join-Path $stage $runtimeFolder
        if ($targetExisted -and (Test-Path -LiteralPath (Join-Path $InstallPath $runtimeFolder) -PathType Container)) {
            # Already copied from the previous installation; keep it byte-for-byte.
            continue
        }
        $packageRuntime = Join-Path $SourceRoot $runtimeFolder
        if (Test-Path -LiteralPath $packageRuntime -PathType Container) {
            Copy-FolderContents -Source $packageRuntime -Destination $stageFolder
        } elseif (-not (Test-Path -LiteralPath $stageFolder -PathType Container)) {
            New-Item -ItemType Directory -Path $stageFolder -Force | Out-Null
        }
    }

    $stageConfig = Join-Path $stage 'Data\manager.config.json'
    if (-not (Test-Path -LiteralPath $stageConfig -PathType Leaf)) { throw 'The staged installation has no Data\manager.config.json.' }
    $config = Get-Content -LiteralPath $stageConfig -Raw -Encoding UTF8 | ConvertFrom-Json
    foreach ($required in @('ServerPath','WorkshopPath','WorkshopAppId','ServerConfig','ProfilesPath','Port','ActiveMods','DayZClientPath')) {
        if (-not ($config.PSObject.Properties.Name -contains $required)) { throw ('A required configuration setting is missing: ' + $required + '. Upgrade stopped.') }
    }
    if ([string]$config.WorkshopAppId -ne '221100') { throw 'The preserved configuration does not target DayZ Workshop App ID 221100. Upgrade stopped.' }
    if ($null -eq $config.ActiveMods) { throw 'The preserved ActiveMods list is null. Upgrade stopped to protect mod registrations.' }
    $disabledMods = @()
    if ($config.PSObject.Properties.Name -contains 'DisabledMods' -and $null -ne $config.DisabledMods) { $disabledMods = @($config.DisabledMods) }
    $allManagedMods = @($config.ActiveMods) + @($disabledMods)
    $ids = @($allManagedMods | ForEach-Object { [string]$_.Id })
    $folders = @($allManagedMods | ForEach-Object { [string]$_.Folder })
    if (($ids | Select-Object -Unique).Count -ne $ids.Count) { throw 'Duplicate Workshop IDs exist across ActiveMods/DisabledMods. Upgrade stopped for manual review.' }
    if (($folders | Select-Object -Unique).Count -ne $folders.Count) { throw 'Duplicate server mod folders exist across ActiveMods/DisabledMods. Upgrade stopped for manual review.' }
    foreach ($id in $ids) { if ($id -notmatch '^\d{6,}$') { throw ('Invalid Workshop ID in the preserved configuration: ' + $id) } }
    foreach ($folder in $folders) { if ([string]::IsNullOrWhiteSpace($folder) -or $folder -match '[\\/]' -or $folder -in @('.','..')) { throw ('Unsafe server mod folder in the preserved configuration: ' + $folder) } }
    if ([int]$config.Port -lt 1 -or [int]$config.Port -gt 65535) { throw 'The configured server port is outside the valid TCP/UDP port range.' }

    # Make a compact rollback archive of the previous app code and Data settings.
    if ($targetExisted) {
        $snapshotTemp = Join-Path $stage ('.upgrade_snapshot_' + $stamp)
        New-Item -ItemType Directory -Path $snapshotTemp -Force | Out-Null
        foreach ($pattern in @('*.ps1','*.psm1','*.cs','*.bat','*.cmd','*.vbs','*.md','*.txt','*.json','*.ico','*.jpg','*.png','*.wav')) {
            foreach ($oldFile in @(Get-ChildItem -LiteralPath $InstallPath -Filter $pattern -File -ErrorAction SilentlyContinue)) {
                Copy-Item -LiteralPath $oldFile.FullName -Destination $snapshotTemp -Force
            }
        }
        $oldModules = Join-Path $InstallPath 'Modules'
        if (Test-Path -LiteralPath $oldModules -PathType Container) { Copy-Item -LiteralPath $oldModules -Destination $snapshotTemp -Recurse -Force }
        $oldCore = Join-Path $InstallPath 'Core'
        if (Test-Path -LiteralPath $oldCore -PathType Container) { Copy-Item -LiteralPath $oldCore -Destination $snapshotTemp -Recurse -Force }
        $oldAssets = Join-Path $InstallPath 'Assets'
        if (Test-Path -LiteralPath $oldAssets -PathType Container) { Copy-Item -LiteralPath $oldAssets -Destination $snapshotTemp -Recurse -Force }
        $oldData = Join-Path $InstallPath 'Data'
        if (Test-Path -LiteralPath $oldData -PathType Container) { Copy-Item -LiteralPath $oldData -Destination $snapshotTemp -Recurse -Force }
        # Keep the installer-generated rollback archive OUTSIDE the live Backups tree.
        # Backups is user data and is fingerprinted before/after the upgrade. Writing the
        # upgrade snapshot into stage\Backups would intentionally change that tree and
        # make the post-install preservation check fail every time.
        $upgradeSnapshotRoot = Join-Path $parent ($leaf + '_UpgradeSnapshots')
        if (-not (Test-Path -LiteralPath $upgradeSnapshotRoot -PathType Container)) {
            New-Item -ItemType Directory -Path $upgradeSnapshotRoot -Force | Out-Null
        }
        $rollbackZip = Join-Path $upgradeSnapshotRoot ('AppUpgradeRollback_' + $stamp + '.zip')
        Compress-Archive -Path (Join-Path $snapshotTemp '*') -DestinationPath $rollbackZip -CompressionLevel Optimal -Force
        if (-not (Test-Path -LiteralPath $rollbackZip -PathType Leaf) -or (Get-Item -LiteralPath $rollbackZip).Length -le 0) {
            throw 'The external upgrade rollback snapshot could not be created. Upgrade stopped before replacing the existing installation.'
        }
        Remove-Item -LiteralPath $snapshotTemp -Recurse -Force
    }

    $manifest = [pscustomobject]@{
        ProductId = $ProductId
        Version = $BuildVersion
        Installed = (Get-Date).ToString('yyyy-MM-dd HH:mm:ss')
        InstallPath = $InstallPath
        PreviousInstallPath = $(if ($targetExisted) { $InstallPath } else { $null })
        PreservedExistingData = [bool]$targetExisted
        PreservedActiveModCount = @($config.ActiveMods).Count
        PreservedDisabledModCount = @($disabledMods).Count
        PreservedRegisteredModCount = (@($config.ActiveMods).Count + @($disabledMods).Count)
        ConfigurationVersion = [string]$config.Version
        RollbackSnapshotPath = $(if ($targetExisted) { $rollbackZip } else { $null })
        Note = $(if ($targetExisted) { 'In-place maintenance install. Existing Data, Reports, Backups, and custom files were preserved. Upgrade rollback snapshot is stored beside the install folder, outside the preserved Backups tree. No DayZ server or mod files were modified.' } else { 'Fresh installation from the standalone package. A new default manager configuration was created. No previous manager data existed at the install destination. No DayZ server or mod files were modified.' })
    }
    $manifest | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $stage 'install_manifest.json') -Encoding UTF8

    # Preserve all legacy/custom files and folders. The installer only overlays current
    # application files and does not remove unknown Modules/QA folders or old assets.

    # Validate PowerShell syntax and compile the read-only bridge before touching the target.
    $tokens = $null
    $parseErrors = $null
    [System.Management.Automation.Language.Parser]::ParseFile((Join-Path $stage 'DayZ_Ultimate_Manager.ps1'), [ref]$tokens, [ref]$parseErrors) | Out-Null
    if ($parseErrors.Count -gt 0) {
        $details = ($parseErrors | ForEach-Object { 'Line ' + $_.Extent.StartLineNumber + ': ' + $_.Message }) -join [Environment]::NewLine
        throw ('PowerShell syntax validation failed:' + [Environment]::NewLine + $details)
    }
    $stagedCorePath = Join-Path $stage 'Core\DayZUM.Core.psm1'
    if (-not (Test-Path -LiteralPath $stagedCorePath -PathType Leaf)) { throw 'The staged V4 Core module is missing.' }
    $coreTokens = $null
    $coreParseErrors = $null
    [System.Management.Automation.Language.Parser]::ParseFile($stagedCorePath, [ref]$coreTokens, [ref]$coreParseErrors) | Out-Null
    if ($coreParseErrors.Count -gt 0) {
        $coreDetails = ($coreParseErrors | ForEach-Object { 'Line ' + $_.Extent.StartLineNumber + ': ' + $_.Message }) -join [Environment]::NewLine
        throw ('V4 Core module syntax validation failed:' + [Environment]::NewLine + $coreDetails)
    }
    $stagedImagePath = Join-Path $stage 'Assets\Economy_Skyline_Background.jpg'
    if (-not (Test-Path -LiteralPath $stagedImagePath -PathType Leaf) -or (Get-Item -LiteralPath $stagedImagePath).Length -lt 150000) { throw 'The staged Command Center background image is missing or unexpectedly small.' }
    $stagedOpsWorker = Join-Path $stage 'OpsCloneWorker.ps1'
    if (-not (Test-Path -LiteralPath $stagedOpsWorker -PathType Leaf)) { throw 'The Operations Studio clone worker is missing.' }
    $opsTokens = $null
    $opsParseErrors = $null
    [System.Management.Automation.Language.Parser]::ParseFile($stagedOpsWorker, [ref]$opsTokens, [ref]$opsParseErrors) | Out-Null
    if ($opsParseErrors.Count -gt 0) {
        $opsDetails = ($opsParseErrors | ForEach-Object { 'Line ' + $_.Extent.StartLineNumber + ': ' + $_.Message }) -join [Environment]::NewLine
        throw ('Operations clone worker syntax validation failed:' + [Environment]::NewLine + $opsDetails)
    }
    $stagedLauncherPath = Join-Path $stage 'Start_DayZ_Ultimate_Manager_Launcher.ps1'
    $launcherTokens = $null
    $launcherParseErrors = $null
    [System.Management.Automation.Language.Parser]::ParseFile($stagedLauncherPath, [ref]$launcherTokens, [ref]$launcherParseErrors) | Out-Null
    if ($launcherParseErrors.Count -gt 0) {
        $launcherDetails = ($launcherParseErrors | ForEach-Object { 'Line ' + $_.Extent.StartLineNumber + ': ' + $_.Message }) -join [Environment]::NewLine
        throw ('Startup diagnostic launcher syntax validation failed:' + [Environment]::NewLine + $launcherDetails)
    }
    if (-not ('DayZSteamWorkshopBridge' -as [type])) { Add-Type -Path (Join-Path $stage 'SteamWorkshopBridge.cs') -ErrorAction Stop }
    if (-not ('DayZSteamWorkshopBridge' -as [type])) { throw 'The Steam Workshop bridge did not compile.' }
    $bridgeItemType = 'DayZSteamWorkshopItem' -as [type]
    if ($null -eq $bridgeItemType -or $null -eq $bridgeItemType.GetProperty('IsListedInSubscribedItems')) {
        throw 'The staged Steam Workshop bridge does not expose the safe subscription-list membership property.'
    }
    if ($null -eq $bridgeItemType.GetProperty('IsLocallyDisabledUnknown')) {
        throw 'The staged Steam Workshop bridge does not expose the uncertain local-state property.'
    }

    # Validate the staged WPF markup before the existing installation is moved.
    Add-Type -AssemblyName PresentationFramework, PresentationCore, WindowsBase, System.Xaml
    $stagedAppText = Get-Content -LiteralPath (Join-Path $stage 'DayZ_Ultimate_Manager.ps1') -Raw -Encoding UTF8
    $xamlMatch = [regex]::Match($stagedAppText, '(?s)\[xml\]\$xaml\s*=\s*@''\r?\n(.*?)\r?\n''@')
    if (-not $xamlMatch.Success) { throw 'The staged application XAML block could not be located.' }
    try { [xml]$xamlDocument = $xamlMatch.Groups[1].Value } catch { throw ('The staged application XAML is invalid: ' + $_.Exception.Message) }
    if ($xamlDocument.DocumentElement.GetAttribute('WindowStyle') -ne 'None') { throw 'The staged window must remain borderless (WindowStyle=None).' }
    $xamlReader = New-Object System.Xml.XmlNodeReader $xamlDocument
    $stagedWindow = [Windows.Markup.XamlReader]::Load($xamlReader)
    foreach ($controlName in @('ServerStateText','ServerCpuText','HealthItemsGrid','RunHealthCheckButton','LaunchPreviewBox','RunHybridAIButton','AIStatusText','AIEnableDependencyButton','SelectedModUpdateButton','SelectedModPauseResumeButton','WorkshopSelectionText','EnableDisabledModsButton','DisableSelectedModsButton','RemoveSelectedModsButton','NavOperations','OperationsPanel','OpsConflictMapButton','OpsHealthPredictorButton','OpsUpdateControlButton','OpsUpdateSimulatorButton','OpsPerformanceButton','OpsConfigStudioButton','OpsTimeMachineButton','OpsAutoMaintenanceButton','OpsSupportPackageButton','OpsCloneButton','OpsIntelligenceDbButton','OpsResultText','OpsSummaryText','CustomTitleBar','TopDashboardButton','TopModsButton','TopServersButton','TopWorkshopButton','TopSettingsButton','MinimizeWindowButton','MaximizeWindowButton','CloseWindowButton','GaugeServerButton','GaugeCpuButton','GaugeRamButton','GaugeDiskButton','GaugeServerArc','GaugeCpuArc','GaugeRamArc','GaugeDiskArc','GaugeServerValue','GaugeCpuValue','GaugeRamValue','GaugeDiskValue','AddModFromLibraryButton','ModProfileCombo','AIUpdateCandidateButton','AIDeleteCandidateButton','SettingsTabs','SettingsOpenAIButton','SettingsAutoMaintenanceButton','SettingsOpenOperationsButton')) {
        if ($null -eq $stagedWindow.FindName($controlName)) { throw ('A required NEXT GEN control is missing: ' + $controlName) }
    }
    $stagedWindow = $null

    if ($targetExisted) {
        Rename-Item -LiteralPath $InstallPath -NewName (Split-Path -Leaf $rollback) -ErrorAction Stop
        $oldMoved = $true
    }
    Rename-Item -LiteralPath $stage -NewName $leaf -ErrorAction Stop
    $newInstalled = $true

    if ($targetExisted -and $preservedConfigHash) {
        $installedConfigPath = Join-Path $InstallPath 'Data\manager.config.json'
        if (-not (Test-Path -LiteralPath $installedConfigPath -PathType Leaf)) { throw 'Post-install check failed: manager.config.json is missing. Automatic rollback will be attempted.' }
        $installedConfigHash = (Get-FileHash -LiteralPath $installedConfigPath -Algorithm SHA256 -ErrorAction Stop).Hash
        if ($installedConfigHash -ne $preservedConfigHash) { throw 'Post-install check failed: the existing manager.config.json changed. Automatic rollback will be attempted.' }
        $installedDataTreeHash = Get-FolderTreeHash -Path (Join-Path $InstallPath 'Data')
        if ($installedDataTreeHash -ne $preservedDataTreeHash) { throw 'Post-install check failed: one or more existing Data files changed. Automatic rollback will be attempted.' }
        if ($null -ne $preservedReportsTreeHash) {
            $installedReportsTreeHash = Get-FolderTreeHash -Path (Join-Path $InstallPath 'Reports')
            if ($installedReportsTreeHash -ne $preservedReportsTreeHash) { throw 'Post-install check failed: existing Reports files changed. Automatic rollback will be attempted.' }
        }
        if ($null -ne $preservedBackupsTreeHash) {
            $installedBackupsTreeHash = Get-FolderTreeHash -Path (Join-Path $InstallPath 'Backups')
            if ($installedBackupsTreeHash -ne $preservedBackupsTreeHash) { throw 'Post-install check failed: existing Backups files changed. Automatic rollback will be attempted.' }
        }
        $installedServerLauncher = Join-Path $InstallPath 'Start_DayZ_Managed_Server.bat'
        if ($preservedServerLauncherHash) {
            if (-not (Test-Path -LiteralPath $installedServerLauncher -PathType Leaf)) { throw 'Post-install check failed: the existing server launcher BAT is missing. Automatic rollback will be attempted.' }
            $installedServerLauncherHash = (Get-FileHash -LiteralPath $installedServerLauncher -Algorithm SHA256 -ErrorAction Stop).Hash
            if ($installedServerLauncherHash -ne $preservedServerLauncherHash) { throw 'Post-install check failed: the existing server launcher BAT changed. Automatic rollback will be attempted.' }
        }
    }

    if ($oldMoved -and (Test-Path -LiteralPath $rollback -PathType Container)) {
        try {
            Remove-Item -LiteralPath $rollback -Recurse -Force -ErrorAction Stop
            $oldMoved = $false
        } catch {
            Write-Warn ('The upgrade completed, but the temporary rollback folder could not be cleaned up and was retained: ' + $rollback)
        }
    }
} catch {
    $failure = $_.Exception.Message
    if ($newInstalled -and (Test-Path -LiteralPath $InstallPath -PathType Container)) {
        $failed = Join-Path $parent ('.' + $leaf + '.failed_' + $stamp)
        try { Rename-Item -LiteralPath $InstallPath -NewName (Split-Path -Leaf $failed) -ErrorAction Stop } catch { }
    }
    if ($oldMoved -and (Test-Path -LiteralPath $rollback -PathType Container) -and -not (Test-Path -LiteralPath $InstallPath)) {
        try { Rename-Item -LiteralPath $rollback -NewName $leaf -ErrorAction Stop; $oldMoved = $false } catch { throw ('Installation failed: ' + $failure + '. Automatic rollback also failed. Original files remain at: ' + $rollback) }
    }
    throw ('Installation failed. The previous installation was not intentionally deleted. ' + $failure)
} finally {
    if (Test-Path -LiteralPath $stage -PathType Container) { Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue }
}

# Stable shortcut name: repeated upgrades replace this shortcut instead of creating timestamped copies.
try {
    $wscriptExe = Join-Path $env:SystemRoot 'System32\wscript.exe'
    if (-not (Test-Path -LiteralPath $wscriptExe)) { $wscriptExe = 'wscript.exe' }
    $shortcutPath = Join-Path $desktop 'DayZ Ultimate Manager V4 DEV.lnk'
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $shell.CreateShortcut($shortcutPath)
    $shortcut.TargetPath = $wscriptExe
    $shortcut.Arguments = '"' + (Join-Path $InstallPath 'Start_DayZ_Ultimate_Manager.vbs') + '"'
    $shortcut.WorkingDirectory = $InstallPath
    $shortcut.IconLocation = (Join-Path $InstallPath 'Assets\dayzum-emblem.ico')
    $shortcut.Save()
    Write-Pass ('Updated desktop shortcut: ' + $shortcutPath)
} catch { Write-Warn ('The application was installed, but the desktop shortcut could not be created: ' + $_.Exception.Message) }

Write-Host ''
Write-Pass ('DayZ Ultimate Manager ' + $BuildVersion + ' installed at: ' + $InstallPath)
if ($targetExisted) {
    Write-Pass ('Preserved ' + @($config.ActiveMods).Count + ' active and ' + @($disabledMods).Count + ' paused mod registration(s).')
    Write-Pass 'Verified the existing Data, Reports, Backups trees and server launcher BAT remained byte-identical.'
    Write-Pass 'Existing Reports, Backups, Data, and custom files were preserved.'
    if ($rollbackZip) { Write-Pass ('Upgrade rollback snapshot saved outside the installation: ' + $rollbackZip) }
} else {
    Write-Pass 'Fresh installation completed with the package default configuration.'
    Write-Pass 'No previous manager folders, settings, or mod registrations were required.'
}
Write-Pass 'No DayZ server folders, mod folders, server keys, or server configuration files were modified.'
Write-Host 'Start the application with Start_DayZ_Ultimate_Manager.vbs or the desktop shortcut (both run without a console window).'
