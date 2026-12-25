#requires -Version 5.1
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$appRoot = [IO.Path]::GetFullPath($PSScriptRoot)
$logDirectory = Join-Path $appRoot 'Logs'
$logFile = Join-Path $logDirectory 'startup.log'
$appScript = Join-Path $appRoot 'DayZ_Ultimate_Manager.ps1'

try {
    if (-not (Test-Path -LiteralPath $logDirectory -PathType Container)) {
        New-Item -ItemType Directory -Path $logDirectory -Force | Out-Null
    }
    Set-Location -LiteralPath $appRoot
    Add-Content -LiteralPath $logFile -Encoding UTF8 -Value (('[{0}] Launch requested. PowerShell={1}; Is64Bit={2}; AppRoot={3}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $PSVersionTable.PSVersion, [Environment]::Is64BitProcess, $appRoot))

    if (-not [Environment]::Is64BitProcess) {
        throw '32-bit PowerShell was selected. Start the application through the supplied VBS launcher, which prefers the native 64-bit PowerShell path.'
    }
    if ($PSVersionTable.PSVersion.Major -ne 5 -or $PSVersionTable.PSVersion.Minor -lt 1) {
        throw ('Windows PowerShell 5.1 is required. Detected: ' + $PSVersionTable.PSVersion)
    }
    foreach ($requiredPath in @(
        $appScript,
        (Join-Path $appRoot 'Data\manager.config.json'),
        (Join-Path $appRoot 'Core\DayZUM.Core.psm1'),
        (Join-Path $appRoot 'Assets\Economy_Skyline_Background.jpg'),
        (Join-Path $appRoot 'Assets\dayzum-emblem.ico')
    )) {
        if (-not (Test-Path -LiteralPath $requiredPath -PathType Leaf)) {
            throw ('A required application file is missing: ' + $requiredPath)
        }
    }

    Add-Content -LiteralPath $logFile -Encoding UTF8 -Value ('[{0}] Startup checks passed; entering WPF application.' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'))
    # Redirect all PowerShell streams directly to the log; avoid a pipeline around the WPF message loop.
    & $appScript *>> $logFile
    Add-Content -LiteralPath $logFile -Encoding UTF8 -Value ('[{0}] Application process ended.' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'))
}
catch {
    $errorMessage = $_.Exception.Message
    $detail = ($_ | Format-List * -Force | Out-String)
    try {
        if (-not (Test-Path -LiteralPath $logDirectory -PathType Container)) { New-Item -ItemType Directory -Path $logDirectory -Force | Out-Null }
        Add-Content -LiteralPath $logFile -Encoding UTF8 -Value ('[{0}] STARTUP ERROR{1}{2}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), [Environment]::NewLine, $detail)
    } catch { }
    try {
        Add-Type -AssemblyName PresentationFramework -ErrorAction Stop
        [System.Windows.MessageBox]::Show(('DayZ Ultimate Manager could not start.' + [Environment]::NewLine + [Environment]::NewLine + $errorMessage + [Environment]::NewLine + [Environment]::NewLine + 'Diagnostic log:' + [Environment]::NewLine + $logFile), 'DayZ Ultimate Manager - Startup Error', [System.Windows.MessageBoxButton]::OK, [System.Windows.MessageBoxImage]::Error) | Out-Null
    } catch {
        try { [Console]::Error.WriteLine($detail) } catch { }
    }
    exit 1
}
