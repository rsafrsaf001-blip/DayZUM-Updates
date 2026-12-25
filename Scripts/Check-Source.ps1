[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $PSScriptRoot
$Project = Join-Path $Root 'src\DayZUM.V5'
$ManifestPath = Join-Path $Root 'SOURCE_MANIFEST.json'
$Failures = New-Object System.Collections.Generic.List[string]
$Passes = 0

function Pass([string]$Message) {
    $script:Passes++
    Write-Host "PASS: $Message" -ForegroundColor Green
}
function Fail([string]$Message) {
    $script:Failures.Add($Message)
    Write-Host "FAIL: $Message" -ForegroundColor Red
}

$LocalizationFile = Join-Path $Project 'Localization\LocalizationManager.cs'
$LocalizationText = Get-Content -LiteralPath $LocalizationFile -Raw -Encoding UTF8
if ($LocalizationText.Contains('ar-SA') -and $LocalizationText.Contains('FlowDirection.RightToLeft')) { Pass 'Arabic/English localization and RTL flow are present' }
else { Fail 'Arabic/English localization or RTL flow is missing' }

$RequiredFiles = @(
    'DayZUM.V5.csproj', 'MainWindow.xaml', 'App.xaml.cs',
    'Services\EconomyService.cs', 'Services\UpdateService.cs',
    'Services\WorkshopPreviewImageService.cs', 'Services\WorkshopLibraryService.cs', 'Services\SteamSubscriptionService.cs', 'Services\SafeRepairService.cs',
    'Services\WorkshopModManagementService.cs',
    'Models\WorkshopLibraryItem.cs', 'ViewModels\EconomyPageViewModel.cs', 'ViewModels\UpdatePageViewModel.cs',
    'Views\EconomyView.xaml', 'Views\UpdateView.xaml',
    'Assets\Economy_Skyline_Background.jpg'
)
foreach ($Relative in $RequiredFiles) {
    if (Test-Path -LiteralPath (Join-Path $Project $Relative) -PathType Leaf) { Pass "Required source exists: $Relative" }
    else { Fail "Required source is missing: $Relative" }
}

$ForbiddenFiles = @(
    'Services\ScheduledRestartService.cs',
    'ViewModels\RecoveryVaultPageViewModel.cs',
    'Views\RecoveryVaultView.xaml',
    'Views\RecoveryVaultView.xaml.cs'
)
foreach ($Relative in $ForbiddenFiles) {
    if (-not (Test-Path -LiteralPath (Join-Path $Project $Relative))) { Pass "Removed feature is absent: $Relative" }
    else { Fail "Removed feature is still present: $Relative" }
}

$ProjectText = Get-Content -LiteralPath (Join-Path $Project 'DayZUM.V5.csproj') -Raw -Encoding UTF8
if ($ProjectText.Contains('<Version>5.1.1.2</Version>') -and $ProjectText.Contains('<AssemblyName>DayZ Ultimate Manager V5</AssemblyName>')) { Pass 'Project version and single-file EXE name are aligned' }
else { Fail 'Project version or EXE name is not aligned with the updater' }

$ForbiddenPatterns = @(
    @{ Pattern = 'Process\.Kill\s*\('; Name = 'forced process termination' },
    @{ Pattern = '(?i)taskkill\s+/'; Name = 'taskkill command' },
    @{ Pattern = 'AutoRestartOnCrashEnabled|ScheduledRestartService|ScheduleRestartCommand'; Name = 'automatic or scheduled restart feature' },
    @{ Pattern = 'RConPassword\s*=\s*"(?!REDACTED)[^"]+"'; Name = 'hard-coded RCon secret' },
    @{ Pattern = 'ApiKey\s*=\s*"[^"]+"'; Name = 'hard-coded API key' }
)
$SourceFiles = Get-ChildItem -LiteralPath $Project -Recurse -File -Include '*.cs','*.xaml','*.csproj' | Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' }
foreach ($Rule in $ForbiddenPatterns) {
    $Found = @($SourceFiles | Select-String -Pattern $Rule.Pattern -AllMatches)
    if ($Found.Count -eq 0) { Pass "No $($Rule.Name) found in application source" }
    else { Fail "Found $($Rule.Name): $($Found[0].Path):$($Found[0].LineNumber)" }
}

if (Test-Path -LiteralPath $ManifestPath -PathType Leaf) {
    try {
        $Manifest = Get-Content -LiteralPath $ManifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($Manifest.schemaVersion -ne 1 -or $Manifest.projectVersion -ne '5.1.1.2') {
            Fail 'Source manifest schema or project version is invalid.'
        } else { Pass 'Source manifest schema and version are valid' }

        $ManifestPaths = @{}
        if (@($Manifest.files | Select-Object -Unique).Count -ne @($Manifest.files).Count) { Fail 'Source manifest contains duplicate file entries.' }
        foreach ($Relative in $Manifest.files) {
            $Relative = [string]$Relative
            if ([string]::IsNullOrWhiteSpace($Relative) -or $Relative.Contains('..')) { Fail "Unsafe manifest path: $Relative"; continue }
            $ManifestPaths[$Relative.Replace('/','\')] = $true
            $FullPath = Join-Path $Root $Relative.Replace('/','\')
            if (-not (Test-Path -LiteralPath $FullPath -PathType Leaf)) { Fail "Manifest file is missing: $Relative"; continue }
            $Entry = $Manifest.hashes | Where-Object { $_.path -eq $Relative } | Select-Object -First 1
            if ($null -eq $Entry) { Fail "Manifest hash is missing: $Relative"; continue }
            $ActualHash = (Get-FileHash -LiteralPath $FullPath -Algorithm SHA256).Hash.ToLowerInvariant()
            if ($ActualHash -ne ([string]$Entry.sha256).ToLowerInvariant()) { Fail "Manifest hash mismatch: $Relative" }
            else { Pass "Manifest hash verified: $Relative" }
        }

        $TrackedFiles = @()
        foreach ($RelativeRoot in @('src\DayZUM.V5','Tests','Scripts','Docs','.github')) {
            $FullRoot = Join-Path $Root $RelativeRoot
            if (Test-Path -LiteralPath $FullRoot -PathType Container) {
                $TrackedFiles += Get-ChildItem -LiteralPath $FullRoot -Recurse -File | Where-Object { $_.FullName -notmatch '[\\/](bin|obj|__pycache__|\.git)[\\/]' }
            }
        }
        foreach ($Name in @('README.md','RUN_V5.bat','OPEN_V5.bat')) {
            $Full = Join-Path $Root $Name
            if (Test-Path -LiteralPath $Full -PathType Leaf) { $TrackedFiles += Get-Item -LiteralPath $Full }
        }
        foreach ($File in $TrackedFiles) {
            $Relative = $File.FullName.Substring($Root.Length).TrimStart('\').Replace('\','/')
            if (-not $ManifestPaths.ContainsKey($Relative.Replace('/','\'))) { Fail "File is not recorded in source manifest: $Relative" }
        }
    }
    catch { Fail "Source manifest validation failed: $($_.Exception.Message)" }
} else { Fail 'SOURCE_MANIFEST.json is missing.' }

$Python = Get-Command python -ErrorAction SilentlyContinue
if ($null -eq $Python) {
    Fail 'Python 3 is required to run the source verification suite.'
} else {
    & $Python.Source (Join-Path $Root 'Tests\verify_source.py')
    if ($LASTEXITCODE -eq 0) { Pass 'Python source verification suite passed' }
    else { Fail "Python source verification suite failed with exit code $LASTEXITCODE" }
}

Write-Host "`nSource checks: $Passes passed, $($Failures.Count) failed." -ForegroundColor Cyan
if ($Failures.Count -gt 0) { exit 1 }
exit 0
