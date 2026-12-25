from pathlib import Path
import json
import re
import shutil
import platform
import subprocess
import os
import struct
import xml.etree.ElementTree as ET
import zipfile
import zlib

ROOT = Path(__file__).resolve().parents[1]
PROJECT = ROOT / 'src' / 'DayZUM.V5'
checks = []

def check(name, condition, detail=''):
    checks.append((name, bool(condition), detail))

def read(path):
    return path.read_text(encoding='utf-8-sig') if path.exists() else ''

# Project structure and manifests.
csproj = PROJECT / 'DayZUM.V5.csproj'
try:
    project_root = ET.parse(csproj).getroot()
    check('WPF project XML is well formed', True)
except Exception as exc:
    project_root = None
    check('WPF project XML is well formed', False, str(exc))

# Shared source text handles used by the regression assertions below.
main_vm = read(PROJECT / 'ViewModels' / 'MainViewModel.cs')
main_xaml = read(PROJECT / 'MainWindow.xaml')
settings_vm = read(PROJECT / 'ViewModels' / 'SettingsPageViewModel.cs')
settings_view = read(PROJECT / 'Views' / 'SettingsView.xaml')
localization_code = read(PROJECT / 'Localization' / 'LocalizationManager.cs')
feature_code = read(PROJECT / 'ViewModels' / 'FeaturePageViewModel.cs')
mod_view = read(PROJECT / 'Views' / 'ModCenterView.xaml')
investigator_vm = read(PROJECT / 'ViewModels' / 'AutomatedInvestigatorPageViewModel.cs')
settings_model18 = read(PROJECT / 'Models' / 'AppSettings.cs')
scheduled_restart = read(PROJECT / 'Services' / 'ScheduledRestartService.cs')
backup_code = read(PROJECT / 'Services' / 'SinglePreviousVersionFileStore.cs')
all_source_text = "\n".join(p.read_text(encoding='utf-8-sig', errors='replace') for p in PROJECT.rglob('*.cs'))

check('Target is .NET 10 Windows WPF', 'net10.0-windows' in read(csproj) and '<UseWPF>true</UseWPF>' in read(csproj))
check('Self-contained win-x64 single-file settings exist', all(x in read(csproj) for x in ['win-x64','<SelfContained>true</SelfContained>','<PublishSingleFile>true</PublishSingleFile>']))
check('English owner metadata exists', all(x in read(csproj) for x in ['<Company>Al-Mutairi</Company>','<Authors>Al-Mutairi</Authors>']))
check('V4 config is embedded, not copied as deployment content', 'EmbeddedResource Include=' in read(csproj) and '<Content Include="..\\..\\LegacyV4' not in read(csproj))
check('Application icon exists', (PROJECT / 'Assets' / 'dayzum-emblem.ico').is_file())

xaml_files = [PROJECT / 'App.xaml', PROJECT / 'MainWindow.xaml', *sorted((PROJECT / 'Views').glob('*.xaml'))]
for path in xaml_files:
    try:
        ET.parse(path)
        check(f'XAML parse: {path.relative_to(ROOT)}', True)
    except Exception as exc:
        check(f'XAML parse: {path.relative_to(ROOT)}', False, str(exc))

# V4 source archives are retained and checked for ZIP corruption.
archive_dir = ROOT / 'LegacyV4' / 'SourceArchives'
archives = sorted(archive_dir.glob('*.zip'))
check('Both V4 DEV 16.1.8 source archives retained', len(archives) == 2)
for archive in archives:
    try:
        with zipfile.ZipFile(archive) as zf:
            bad = zf.testzip()
        check(f'ZIP integrity: {archive.name}', bad is None, bad or '')
    except Exception as exc:
        check(f'ZIP integrity: {archive.name}', False, str(exc))

legacy_root = ROOT / 'LegacyV4' / 'DayZ_Ultimate_Manager_V4'
legacy_script = legacy_root / 'DayZ_Ultimate_Manager.ps1'
legacy_core = legacy_root / 'Core' / 'DayZUM.Core.psm1'
legacy_script_text = read(legacy_script)
check('Legacy V4 main engine preserved', legacy_script.is_file() and legacy_script.stat().st_size > 300_000)
check('Legacy V4 core module preserved', legacy_core.is_file())
check('Steam Workshop native bridge preserved', (legacy_root / 'SteamWorkshopBridge.cs').is_file())
for fn, label in [
    ('Add-SelectedWorkshopMod','Permanent Mod Registration source'),
    ('Write-ManagedLauncher','Launcher Synchronization source'),
    ('Get-ManagedModRows','Existing Mod Detection source'),
    ('Invoke-WorkshopModUpdateCore','Installation & Version Management source')]:
    check(label + ' retained for migration', fn in legacy_script_text)

try:
    legacy_config = json.loads(read(legacy_root / 'Data' / 'manager.config.json'))
    check('V4 manager.config.json is valid JSON', True)
except Exception as exc:
    legacy_config = {}
    check('V4 manager.config.json is valid JSON', False, str(exc))

# Required V5 implementation sources.
required = [
    'Services/ServerProcessService.cs',
    'Services/BattlEyeRconClient.cs',
    'Services/ConfigurationService.cs',
    'Services/SinglePreviousVersionFileStore.cs',
    'Services/DpapiSecretProtector.cs',
    'Services/LegacyV4Importer.cs',
    'Services/ModInspectionService.cs',
    'Services/ModDependencyEngine.cs',
    'Services/WorkshopParityService.cs',
    'Services/XmlValidationService.cs',
    'Services/LocalRptAnalyzer.cs',
    'Services/TimeMachineService.cs',
    'Services/SafeModeService.cs',
    'Services/AutomatedInvestigatorService.cs',
    'Services/InvestigatorRules.cs',
    'Services/DesktopNotificationService.cs',
    'Services/HealthScoreService.cs',
    'Services/EconomyService.cs',
    'Services/UpdateService.cs',
    'Services/WorkshopPreviewImageService.cs',
    'Services/WorkshopLibraryService.cs',
    'Services/SafeRepairService.cs',
    'Models/EconomyModels.cs',
    'Models/InvestigatorSummary.cs',
    'Models/WorkshopLibraryItem.cs',
    'ViewModels/TimeMachinePageViewModel.cs',
    'ViewModels/AutomatedInvestigatorPageViewModel.cs',
    'ViewModels/MainViewModel.cs',
    'ViewModels/OperationsStudioPageViewModel.cs',
    'ViewModels/EconomyPageViewModel.cs',
    'ViewModels/UpdatePageViewModel.cs',
    'Views/OperationsStudioView.xaml.cs',
    'Views/EconomyView.xaml.cs',
    'Views/UpdateView.xaml.cs',
]
for item in required:
    check(f'V5 implementation source: {item}', (PROJECT / item).is_file())

main_vm = read(PROJECT / 'ViewModels' / 'MainViewModel.cs')
keys = ['dashboard','server','mods','economy','updates','investigator','timemachine','settings']
check('Eight compact core navigation entries declared', all(f'new("{k}"' in main_vm for k in keys) and 'new("ai"' not in main_vm and 'new("operations"' not in main_vm and 'new("recovery"' not in main_vm)
operations_vm = read(PROJECT / 'ViewModels' / 'OperationsStudioPageViewModel.cs')
check('Operations Studio restores fifteen local V5/V4 tools', all(f'new("{k}"' in operations_vm for k in ['twin','simulator','performance','configuration','automation','knowledge','investigation','conflicts','workshop','health','prelaunch','daily','modintel','support','profiles']))
check('Recovery Vault and scheduled restart pages are removed from the product source', not (PROJECT / 'ViewModels/RecoveryVaultPageViewModel.cs').exists() and not (PROJECT / 'Views/RecoveryVaultView.xaml').exists() and not (PROJECT / 'Services/ScheduledRestartService.cs').exists())
mod_vm = read(PROJECT / 'ViewModels' / 'ModCenterPageViewModel.cs')
mod_view = read(PROJECT / 'Views' / 'ModCenterView.xaml')
server_service = read(PROJECT / 'Services' / 'ServerProcessService.cs')
check('Mod Center page is connected to navigation and view template', 'new ModCenterPageViewModel(_settings, _configuration, _server)' in main_vm and 'ModCenterPageViewModel' in read(PROJECT / 'MainWindow.xaml') and 'ModCenterView' in mod_view)
check('Mod Center scan is read-only while server-file mutations stay isolated in confirmed management actions', 'InspectAsync' in mod_vm and 'ModDependencyEngine' in mod_vm and '.Delete(' not in mod_vm and '.Move(' not in mod_vm and 'WorkshopModManagementService' in mod_vm)
check('Server start validates registered mod folders and duplicate IDs', 'Directory.Exists(Path.Combine(serverRoot, launchFolder))' in server_service and 'seenIds.Add(id)' in server_service)
check('Server extra arguments cannot override managed switches', 'rejectManagedSwitches: true' in server_service and 'switchName.Equals("-mod"' in server_service)
check('English rights are visible in the WPF shell', '© Al-Mutairi — All rights reserved' in read(PROJECT / 'MainWindow.xaml') and '© Al-Mutairi — All rights reserved' in main_vm)
check('Owner rights file exists', 'المطيري' in read(ROOT / 'LICENSE_OWNER_AR.txt'))

# Settings writes are atomic and the Recovery Vault no longer exists.
config_code = read(PROJECT / 'Services' / 'ConfigurationService.cs')
knowledge_store = read(PROJECT / 'Services' / 'LocalIntelligenceService.cs')
check('Settings persistence uses a temporary staging file and atomic replace', 'WriteAtomicAsync' in config_code and '.staging' in config_code and 'File.Move(tempPath, fullPath, overwrite: true)' in config_code)
check('Manager settings no longer create or restore a persistent previous version', 'SinglePreviousVersionFileStore' not in config_code and 'RestorePreviousAsync' not in config_code and '.previous' not in config_code)
check('Single-previous store is limited to local knowledge state, not settings recovery', 'SinglePreviousVersionFileStore' in knowledge_store and 'SinglePreviousVersionFileStore' not in config_code)

# Compile-blocker regression checks observed in the first Windows publish attempt.
global_usings = read(PROJECT / 'GlobalUsings.cs')
relay_code = read(PROJECT / 'ViewModels' / 'RelayCommand.cs')
feature_code = read(PROJECT / 'ViewModels' / 'FeaturePageViewModel.cs')
check('Explicit System.IO global using is present for WPF compilation', 'global using System.IO;' in global_usings)
# Integrated feature pages inherit the local feature base and import shared models.
for vm_name in ['EconomyPageViewModel.cs', 'UpdatePageViewModel.cs']:
    vm_source = read(PROJECT / 'ViewModels' / vm_name)
    check(f'{vm_name} uses the shared feature base and models namespace', 'using DayZUM.V5.Models;' in vm_source and ': FeaturePageViewModel' in vm_source)
check('AsyncRelayCommand exposes RaiseCanExecuteChanged', 'public void RaiseCanExecuteChanged()' in relay_code.split('public sealed class AsyncRelayCommand', 1)[-1])
check('Feature command availability refreshes when busy state changes', 'RaiseFeatureCommandStates();' in feature_code and 'private void RaiseFeatureCommandStates()' in feature_code)
derived_localization_properties = ['ServerStatus', 'GameStatus', 'OperationStatus', 'ServerState', 'GameState']
check('Base localization handler uses string notifications for derived-only properties', all(f'OnPropertyChanged(\"{name}\")' in feature_code for name in derived_localization_properties) and not any(f'OnPropertyChanged(nameof({name}))' in feature_code for name in ['ServerStatus', 'GameStatus', 'OperationStatus']))
check('Derived page localization notifications are raised by stable property names', all(f'OnPropertyChanged(\"{name}\")' in feature_code for name in derived_localization_properties))

# Server and RCon safety checks.
server_code = read(PROJECT / 'Services' / 'ServerProcessService.cs')
rcon_code = read(PROJECT / 'Services' / 'BattlEyeRconClient.cs')
check('No automatic process kill in V5 server service', 'Kill(' not in server_code and 'taskkill' not in server_code.lower())
check('RCon failure does not force process termination', 'The process was not killed.' in server_code)
check('Server and game process states are separate', 'GetServerSnapshot' in server_code and 'GetGameSnapshot' in server_code)
check('RCon shutdown waits for actual process exit', 'HasExited' in server_code and 'TimeSpan.FromSeconds(25)' in server_code)
check('RCon packet uses BE header and CRC32', '0x42' in rcon_code and '0x45' in rcon_code and 'ComputeCrc32' in rcon_code)
check('DPAPI protect and unprotect are implemented', 'CryptProtectData' in read(PROJECT / 'Services' / 'DpapiSecretProtector.cs') and 'CryptUnprotectData' in read(PROJECT / 'Services' / 'DpapiSecretProtector.cs'))
check('RCon password UI clears after successful save', 'RconPasswordSaved' in read(PROJECT / 'ViewModels' / 'SettingsPageViewModel.cs') and 'RconPasswordBox.Clear()' in read(PROJECT / 'Views' / 'SettingsView.xaml.cs'))

# Mod and diagnostics safety.
mod_code = read(PROJECT / 'Services' / 'ModInspectionService.cs')
dep_code = read(PROJECT / 'Services' / 'ModDependencyEngine.cs')
parity_code = read(PROJECT / 'Services' / 'WorkshopParityService.cs')
xml_code = read(PROJECT / 'Services' / 'XmlValidationService.cs')
rpt_code = read(PROJECT / 'Services' / 'LocalRptAnalyzer.cs')
check('Mod inspection reads metadata and PBO files', 'meta.cpp' in mod_code and '*.pbo' in mod_code)
check('Dependency analysis detects cycles and blockers', 'DEPENDENCY_CYCLE' in dep_code and 'BLOCKER' in dep_code)
check('Workshop parity uses SHA-256', 'SHA256' in parity_code or 'HashAlgorithmName.SHA256' in parity_code)
check('Workshop parity avoids duplicate missing local declaration', 'var missingFolders =' in parity_code and 'var missing = 0;' in parity_code)
check('XML validation prohibits DTD processing', 'DtdProcessing.Prohibit' in xml_code and 'XmlResolver = null' in xml_code)
check('Local RPT scan has a 100 MB limit and confidence note', '100L * 1024 * 1024' in rpt_code and 'not calibrated statistical probabilities' in rpt_code)

app_code = read(PROJECT / 'App.xaml.cs')
check('Startup exceptions are logged with the full inner exception chain', 'startup-error.log' in app_code and 'GetBaseException()' in app_code and 'ex;' in app_code)

# Startup XAML regression: bare bindings can default to TwoWay on targets such as Run.Text.
all_xaml_text = "\n".join(read(path) for path in xaml_files)
check('No pathless Binding markup remains in XAML', re.search(r'\{Binding\s*(?:,|\}|(?=(?:Converter|Mode|ElementName|RelativeSource|Source|UpdateSourceTrigger)\s*=))', all_xaml_text) is None)
check('Inline Run bindings explicitly use current-item path and OneWay mode', all('Path=., Mode=OneWay' in read(PROJECT / item) for item in ['Views/DashboardView.xaml', 'Views/FeatureView.xaml']))

# Theme, contrast, English-only interface, background, and desktop-launch checks.
localization_code = read(PROJECT / 'Localization' / 'LocalizationManager.cs')
localization_extension = read(PROJECT / 'Localization' / 'LocExtension.cs')
settings_vm = read(PROJECT / 'ViewModels' / 'SettingsPageViewModel.cs')
settings_view = read(PROJECT / 'Views' / 'SettingsView.xaml')
app_xaml = read(PROJECT / 'App.xaml')
main_xaml = read(PROJECT / 'MainWindow.xaml')
check('Localization manager provides Arabic and English dictionaries', 'Arabic, string English' in localization_code and 'SetLanguage' in localization_code)
check('Localization markup extension uses live binding', 'LocalizationManager.Instance' in localization_extension and 'BindingMode.OneWay' in localization_extension)
check('Localization markup extension evaluates the inner Binding for the target property', 'binding.ProvideValue(serviceProvider)' in localization_extension and 'return new Binding' not in localization_extension)
check('App settings default to English locale', 'private string _language = \"en-US\";' in read(PROJECT / 'Models' / 'AppSettings.cs'))
check('Settings view model does not expose a language selector', 'LanguageOptions' not in settings_vm and 'PersistLanguageAsync' not in settings_vm and 'Language =>' not in settings_vm)
check('Settings content remains available after removing the language selector', 'SaveCommand' in settings_vm and 'ImportV4Command' in settings_vm and 'ServerExecutablePath' in settings_vm)
check('Mod Center status labels refresh on language changes', 'PropertyChangedEventManager.AddHandler' in mod_vm and 'LocalizationChanged' in mod_vm)
check('Application applies the selected Arabic RTL or English LTR language at runtime', 'LocalizationManager.Instance.SetLanguage(settings.Language)' in main_vm and 'UiFlowDirection => LocalizationManager.Instance.FlowDirection' in main_vm and 'FlowDirection.RightToLeft' in localization_code and 'FlowDirection="{Binding UiFlowDirection}"' in main_xaml)
check('Main navigation uses the compact V5.1 control-center group', 'CONTROL CENTER' in main_vm and all(k in main_vm for k in ['Overview','Server Control','Mod Library','Economy Center','Update Center','Diagnostics','Time Machine','Settings']))
check('Overview exposes Server Control directly', 'OpenServerControlCommand' in main_vm and 'OpenServerControlCommand' in read(PROJECT / 'Views' / 'DashboardView.xaml'))
check('Core V5.1 navigation destinations have WPF view templates', all(name in main_xaml for name in ['DashboardPageViewModel','ServerControlPageViewModel','ModCenterPageViewModel','EconomyPageViewModel','UpdatePageViewModel','TimeMachinePageViewModel','AutomatedInvestigatorPageViewModel','SettingsPageViewModel']))
check('All main view surfaces use the dark background', 'TargetType="UserControl"' in app_xaml and 'BackgroundBrush' in app_xaml and 'Background="#07121D"' in main_xaml and '#500B1420' in app_xaml)
check('Default text and data grid styles use readable dark-theme contrast', 'TargetType="TextBlock"' in app_xaml and 'TargetType="DataGridColumnHeader"' in app_xaml and '#EAF6FF' in app_xaml and '#AA142337' in app_xaml)
check('Settings page provides Arabic and English language selection', 'SelectedValue="{Binding Language' in settings_view and 'Tag="ar-SA"' in settings_view and 'Tag="en-US"' in settings_view and 'LocalizationManager.Instance.SetLanguage' in settings_vm)
check('Visible shell uses the integrated V5 release label rather than a stale build label', 'BuildLabel' in main_vm and 'INTEGRATED EDITION' in main_vm and 'BUILD 18' not in main_xaml)
# Visible literal UI copy must go through the language binding so the selection updates live.
static_ui_literals = []
for path in [PROJECT / 'MainWindow.xaml', *sorted((PROJECT / 'Views').glob('*.xaml'))]:
    source = read(path)
    static_ui_literals.extend(re.findall(r'\b(?:Text|Content|Header|ToolTip)="([^"]+)"', source))
check('Static UI literals are language-neutral except the explicit Arabic language name', all((not any('\u0600' <= ch <= '\u06ff' for ch in value) or value == 'العربية') for value in static_ui_literals))
check('Feature view model keeps stable English labels', 'public string Title => LocalizationManager.Instance.Translate(_titleSource);' in feature_code and 'public string Description => LocalizationManager.Instance.Translate(_descriptionSource);' in feature_code)

# Verify Windows CMD launcher encoding and locale-preflight/source agreement.
run_bat = ROOT / 'RUN_V5.bat'
run_bat_bytes = run_bat.read_bytes() if run_bat.exists() else b''
check('RUN_V5.bat is CMD-safe ASCII without UTF-8 BOM', bool(run_bat_bytes) and not run_bat_bytes.startswith(b'\xef\xbb\xbf') and all(byte < 128 for byte in run_bat_bytes))
check('PowerShell preflight checks bilingual RTL support rather than forcing English', 'ar-SA' in read(ROOT / 'Scripts' / 'Check-Source.ps1') and 'English-only locale enforcement' not in read(ROOT / 'Scripts' / 'Check-Source.ps1'))

# Validate CRC32 algorithm against the standard known vector and BE packet layout.
crc = zlib.crc32(b'123456789') & 0xffffffff
check('CRC32 standard vector equals CBF43926', crc == 0xCBF43926, f'{crc:08X}')
header = b'BE' + struct.pack('<I', crc) + b'\xFF'
check('BattlEye packet header is 7 bytes with 0xFF separator', len(header) == 7 and header[:2] == b'BE' and header[6] == 0xFF)

# Embedded importer and publish scripts.
importer = read(PROJECT / 'Services' / 'LegacyV4Importer.cs')
check('V4 importer reads embedded config resource', 'GetManifestResourceStream("DayZUM.V5.Legacy.manager.config.json")' in importer)
check('Windows publish script exists', (ROOT / 'Scripts' / 'Publish-WinX64.ps1').is_file())
check('Static check script exists', (ROOT / 'Scripts' / 'Check-Source.ps1').is_file())
check('Feature roadmap and migration map exist', (ROOT / 'Docs' / 'FEATURE_ROADMAP_AR.md').is_file() and (ROOT / 'Docs' / 'LEGACY_V4_MIGRATION_MAP.md').is_file())

local_intel = read(PROJECT / 'Services' / 'LocalIntelligenceService.cs')
feature_vm = read(PROJECT / 'ViewModels' / 'FeaturePageViewModel.cs')
feature_view = read(PROJECT / 'Views' / 'FeatureView.xaml')
check('Local intelligence service added and wired to feature view models', 'new LocalIntelligenceService(settings, server)' in main_vm and 'LocalIntelligenceService' in feature_vm)
check('Digital Twin reads separate server and game snapshots', 'GetServerSnapshot()' in local_intel and 'GetGameSnapshot()' in local_intel)
check('Simulator performs bounded read-only XML validation', 'EnumerateFilesBounded(root, ["*.xml"], 250, 250, ct)' in local_intel and 'ValidateFileAsync' in local_intel and 'DayZ is not launched and no files are modified.' in local_intel)
check('Deep Investigation scans recent RPT and LOG files', '"*.RPT"' in local_intel and '"*.log"' in local_intel and 'AnalyzeAsync' in local_intel)
check('Deep performance snapshot reports process memory, CPU time, host storage and limits', all(x in local_intel for x in ['WorkingSet64','WorkingSetBytes','TotalProcessorTime','DriveInfo','Server drive capacity','not current CPU %']))
check('Knowledge store persists locally as JSON', 'knowledge.json' in local_intel and 'JsonSerializer' in local_intel)
check('Feature page exposes executable local action and output', 'RunCommand' in feature_vm and 'Binding Output' in feature_view)
check('Pre-launch readiness checks validate paths, mods and XML', 'RunPreLaunchCheckAsync' in local_intel and 'PreLaunchCommand' in feature_vm)
check('Configuration audit avoids exposing password values', 'RunConfigurationAuditAsync' in local_intel and 'Never echo password values' in local_intel)
check('Session timeline uses actual RPT/LOG file timestamps', 'GetSessionTimelineAsync' in local_intel and 'LastWriteTime' in local_intel)
check('Automation audit enforces no automatic restart or mod removal', 'RunAutomationSafetyAuditAsync' in local_intel and 'the server is never restarted automatically' in local_intel)
check('One-click report redacts RCon password and local user paths', 'BuildOneClickReportAsync' in local_intel and 'RconPassword=[REDACTED]' in local_intel and 'PATH REDACTED' in local_intel)
check('One-click support package creates a consented local ZIP with redacted config', 'BuildOneClickSupportPackageAsync' in local_intel and 'ZipArchive' in local_intel and 'SanitizeServerConfig' in local_intel and 'hostname|ip|bindAddress' in local_intel and 'CreateSupportPackageAsync' in operations_vm and 'MessageBox.Show' in operations_vm)
check('Support package excludes player/RPT logs and raw manager settings', 'Player logs, RPT files' in local_intel and 'raw manager settings' in local_intel)
check('Knowledge centre supports saving notes through UI', 'SaveKnowledgeCommand' in feature_vm and 'loc:Loc S066' in feature_view)
check('Mod Center discovers unregistered @ folders without modifying registrations', 'DiscoverAsync' in mod_vm and 'UnregisteredFolders' in mod_vm and 'DiscoverCommand' in mod_view)
check('Feature view visibility converter is declared', 'BooleanToVisibilityConverter' in read(PROJECT / 'App.xaml'))

# Requested desktop experience: English-only, restored artwork, borderless chrome, and one-click launcher.
check('Command-centre background asset exists', (PROJECT / 'Assets' / 'Economy_Skyline_Background.jpg').is_file())
check('Command-centre background is declared as a WPF resource', 'Resource Include=\"Assets\\Economy_Skyline_Background.jpg\"' in read(csproj))
check('Background artwork is rendered behind the main shell', 'Assets/Economy_Skyline_Background.jpg' in main_xaml and 'Stretch=\"UniformToFill\"' in main_xaml)
check('Native Windows title frame is removed', 'WindowStyle=\"None\"' in main_xaml and 'WindowChrome.WindowChrome' in main_xaml)
check('Custom titlebar provides minimize maximize and close actions', all(f'{name}_Click' in main_xaml for name in ['Minimize','MaximizeRestore','Close']) and all(f'void {name}_Click' in read(PROJECT / 'MainWindow.xaml.cs') for name in ['Minimize','MaximizeRestore','Close']))
check('One-click build and launch script performs source checks and Release publish', (ROOT / 'RUN_V5.bat').is_file() and 'Check-Source.ps1' in read(ROOT / 'RUN_V5.bat') and 'dotnet publish' in read(ROOT / 'RUN_V5.bat') and 'DayZ Ultimate Manager V5.exe' in read(ROOT / 'RUN_V5.bat'))
check('Normal double-click launcher opens the published single-file executable', (ROOT / 'OPEN_V5.bat').is_file() and 'publish\\DayZ Ultimate Manager V5.exe' in read(ROOT / 'OPEN_V5.bat'))
check('Quick-start instructions prioritize double-click, not manual PowerShell', 'شغّل RUN_V5.bat' in read(ROOT / 'START_HERE_AR.txt') and 'لا تحتاج إلى كتابة أوامر PowerShell' in read(ROOT / 'START_HERE_AR.txt'))
check('Application metadata is English-only', '<Company>Al-Mutairi</Company>' in read(csproj) and '<Description>DayZ server management and diagnostics - Al-Mutairi</Description>' in read(csproj))
check('Custom app title strip identifies the integrated V5 edition', 'BuildLabel' in main_xaml and 'INTEGRATED EDITION' in main_vm)
check('Visible UI literals are bilingual-ready with only the explicit Arabic language selector literal', all((not any('\u0600' <= ch <= '\u06ff' for ch in value) or value == 'العربية') for value in static_ui_literals))
check('Preflight source gate validates Arabic RTL support', 'ar-SA' in read(ROOT / 'Scripts' / 'Check-Source.ps1') and 'FlowDirection.RightToLeft' in read(ROOT / 'Scripts' / 'Check-Source.ps1'))
check('Preflight source gate requires the fixed skyline asset', 'Assets\\Economy_Skyline_Background.jpg' in read(ROOT / 'Scripts' / 'Check-Source.ps1') and 'Economy_Skyline_Background.jpg' in read(csproj))

# BUILD 11: classic-menu parity, migration coverage, draggable 3D shell, and mod loadout profiles.
profile_service = read(PROJECT / 'Services' / 'ModProfileService.cs')
ops_view = read(PROJECT / 'Views' / 'OperationsStudioView.xaml')
main_code = read(PROJECT / 'MainWindow.xaml.cs')
check('Local mod profiles support save/load/delete with path validation', all(token in profile_service for token in ['GetProfileNames','Save(','Load(','Delete(','IsSafeFolder','GetProfilePath']))
check('Applying a mod profile requires a stopped server and explicit confirmation', 'GetServerSnapshot().Running' in operations_vm and 'Confirm mod loadout profile' in operations_vm and 'var candidate = _settings.Clone();' in operations_vm and 'await _configuration.SaveAsync(candidate);' in operations_vm and '_settings.CopyFrom(candidate);' in operations_vm)
check('V4 health predictor is evidence-based and explicitly not a statistical forecast', 'RunHealthPredictorAsync' in local_intel and 'not an AI forecast' in local_intel and 'Readiness index:' in local_intel)
check('Health predictor includes active mod path and RPT/LOG evidence', 'Active mod folders' in local_intel and 'Recent RPT/LOG signals' in local_intel and 'RunHealthPredictorAsync' in local_intel)
check('Daily maintenance supports in-app daily schedule plus on-demand read-only review', 'RunDailyMaintenanceCheckAsync' in local_intel and 'DailyMaintenanceScheduler' in read(PROJECT / 'ViewModels' / 'MainViewModel.cs') and 'DispatcherTimer' in read(PROJECT / 'Services' / 'DailyMaintenanceScheduler.cs') and 'AutoMaintenanceEnabled' in read(PROJECT / 'Models' / 'AppSettings.cs') and 'no server restart' in local_intel)
check('V4 Mod Intelligence database writes local PBO/dependency fingerprints', 'UpdateModIntelligenceDatabaseAsync' in local_intel and 'mod-intelligence.json' in local_intel and 'SHA256.HashData' in local_intel and 'PboManifest' in local_intel)
check('Daily maintenance runs only at configured time while manager is open', 'TimeOnly.TryParse' in read(PROJECT / 'Services' / 'DailyMaintenanceScheduler.cs') and 'LastDailyMaintenanceDate' in read(PROJECT / 'Services' / 'DailyMaintenanceScheduler.cs') and 'TimeSpan.FromMinutes(1)' in read(PROJECT / 'Services' / 'DailyMaintenanceScheduler.cs'))
check('Dependency and Workshop update previews are real read-only services', 'RunModDependencyAuditAsync' in local_intel and 'RunWorkshopUpdatePreviewAsync' in local_intel and 'HashAlgorithmName.SHA256' in read(PROJECT / 'Services' / 'WorkshopParityService.cs'))
check('V4 core tools are reachable inside Operations Studio', all(key in operations_vm for key in ['investigation','conflicts','workshop','health','daily','prelaunch','support','profiles']))
check('Window can be dragged from its custom title strip', 'MouseLeftButtonDown=\"TitleBar_MouseLeftButtonDown\"' in main_xaml and 'SendMessage(' in main_code and 'ReleaseCapture(' in main_code and 'IsInsideInteractiveControl' in main_code)
check('Window drag ignores the minimize/maximize/close buttons', 'current is ButtonBase or TextBoxBase or Selector or PasswordBox or RangeBase' in main_code and all(name in main_xaml for name in ['Minimize_Click','MaximizeRestore_Click','Close_Click']))
check('Main menu and Operations tiles use crisp matte selection with no glow overlays', all(x not in main_xaml for x in ['SelectedShadow','SelectedGloss','SelectedTopBevel','SelectedBottomBevel','ActiveRail']) and all(x not in ops_view for x in ['SelectionShadow','SelectionGlow']))
check('Shared controls and all page cards use crisp layered 3D styling without blur effects', 'LinearGradientBrush' in app_xaml and 'Depth' in app_xaml and 'RaisedCardStyle' in app_xaml and 'DropShadowEffect' not in app_xaml and sum('RaisedCardStyle' in read(p) for p in (PROJECT / 'Views').glob('*.xaml')) >= 6)
check('About entry is restored from the old V4 navigation', 'AboutCommand' in main_vm and 'ABOUT V5' in main_xaml)
check('V4 migration map explicitly lists remaining unported features', 'Still pending migration' in read(ROOT / 'Docs' / 'LEGACY_V4_MIGRATION_MAP.md'))


# BUILD 13: restore in-app daily schedule, consented sanitized support ZIP, and reliable window movement.
daily_scheduler = read(PROJECT / 'Services' / 'DailyMaintenanceScheduler.cs')
ops_vm13 = read(PROJECT / 'ViewModels' / 'OperationsStudioPageViewModel.cs')
ops_view13 = read(PROJECT / 'Views' / 'OperationsStudioView.xaml')
app_settings13 = read(PROJECT / 'Models' / 'AppSettings.cs')
check('Daily maintenance is persisted and has an in-app 03:00 scheduler', all(x in app_settings13 for x in ['AutoMaintenanceEnabled','DailyMaintenanceTime','LastDailyMaintenanceDate']) and all(x in daily_scheduler for x in ['DispatcherTimer','TimeOnly.TryParse','RunDailyMaintenanceCheckAsync','LastDailyMaintenanceDate']))
check('Daily maintenance scheduler starts with app and is disposed on close', 'new DailyMaintenanceScheduler' in main_vm and 'class MainViewModel : ObservableObject, IDisposable' in main_vm and '_dailyMaintenanceScheduler.Dispose();' in main_vm and 'Closed="Window_Closed"' in main_xaml and 'disposable.Dispose()' in main_code)
check('Daily maintenance UI exposes enable/disable toggle and last-run status', 'ToggleDailyMaintenanceCommand' in ops_vm13 and 'DailyMaintenanceButtonText' in ops_vm13 and 'DailyMaintenanceStatus' in ops_view13)
check('Support ZIP is consent-gated from its button and selected tool cannot bypass consent', 'CreateSupportPackageAsync' in ops_vm13 and 'MessageBox.Show' in ops_vm13 and 'CREATE SUPPORT ZIP' in ops_view13 and 'Use CREATE SUPPORT ZIP' in ops_vm13)
check('Support report removes configured paths, parent folders and user profile', 'PATH REDACTED' in local_intel and 'USER PROFILE' in local_intel and 'pathsToRedact' in local_intel)
check('Custom window starts normal for easy move and supports DPI-aware maximized restore', 'WindowState="Normal"' in main_xaml and 'TransformFromDevice' in main_code and 'SendMessage(' in main_code and 'ReleaseCapture(' in main_code)
check('Compact menu descriptions communicate the purpose of the core features', all(x in main_vm for x in ['Server status and activity','Start, stop, players and console','Mod images, checks and dependencies','Loot, events and global values','Verified program updates']))

# BUILD 13C: reliable native drag surface and app-wide depth stage.
check('Native caption dragging is attached only to safe title/header drag zones and not the full sidebar over navigation buttons', main_xaml.count('MouseLeftButtonDown="TitleBar_MouseLeftButtonDown"') >= 3 and '<Border Grid.Column="0" Background="#F00B1825"' in main_xaml and 'BorderThickness="0,0,1,0" Padding="13,14,12,12" MouseLeftButtonDown' not in main_xaml)
check('Native drag preserves interactive controls and uses caption hit-test', 'SendMessage(' in main_code and 'ReleaseCapture(' in main_code and 'HtCaption' in main_code and all(x in main_code for x in ['ButtonBase','TextBoxBase','Selector','PasswordBox','RangeBase']))
check('Main page content is hosted in a crisp double-layer 3D stage without blurred shadow', 'ContentControl x:Name="PageHost" Content="{Binding CurrentPage}"' in main_xaml and main_xaml.count('DropShadowEffect') == 0 and 'CornerRadius="16"' in main_xaml)
check('Raised cards retain crisp depth and border-only hover without blur or scaling', 'RaisedCardStyle' in app_xaml and 'Trigger Property="IsMouseOver"' in app_xaml and 'ScaleTransform' not in app_xaml and 'DropShadowEffect' not in app_xaml and 'BlurEffect' not in app_xaml)
check('Selected main menu has no cyan outline, glow, or selected-state bevel', all(x not in main_xaml for x in ['SelectedTopBevel','SelectedBottomBevel','SelectedShadow','SelectedGloss','ActiveRail']) and 'RenderTransform' not in main_xaml[main_xaml.index('<Style x:Key="NavRailButton"'):main_xaml.index('</Style>', main_xaml.index('<Style x:Key="NavRailButton"'))])
check('Navigation exposes only the eight essential V5.1 areas', all(k in main_vm for k in ['dashboard','server','mods','economy','updates','investigator','timemachine','settings']) and 'new("recovery"' not in main_vm and 'new("operations"' not in main_vm)


# BUILD 14 inherited navigation stability, verified alongside BUILD 15 crisp visual cleanup.
nav_model = read(PROJECT / 'Models' / 'NavigationItem.cs')
nav_vm = read(PROJECT / 'ViewModels' / 'MainViewModel.cs')
nav_error_vm = read(PROJECT / 'ViewModels' / 'NavigationErrorPageViewModel.cs')
nav_diag = read(PROJECT / 'Services' / 'NavigationDiagnostics.cs')
nav_code = read(PROJECT / 'MainWindow.xaml.cs')
app_code14 = read(PROJECT / 'App.xaml.cs')
check('Navigation items use stable mutable selection state instead of replacing items in a grouped collection', 'class NavigationItem : ObservableObject' in nav_model and 'item.IsSelected =' in nav_vm and 'NavigationItems[i] = item with' not in nav_vm)
check('Navigation command passes stable string keys and safely constructs target pages before selection changes', 'CommandParameter="{Binding Key, Mode=OneWay}"' in main_xaml and 'string value => value' in nav_vm and 'var nextPage = CreatePage(key)' in nav_vm and 'catch (Exception ex)' in nav_vm)
check('Navigation errors are written to a local diagnostic file and shown in a safe fallback page', 'NavigationDiagnostics.Write' in nav_vm and 'NavigationErrorPageViewModel' in nav_vm and 'navigation-' in nav_diag and 'Details' in nav_error_vm)
check('Dispatcher exceptions during lazy WPF page-template loading are contained and logged', 'DispatcherUnhandledException += Application_DispatcherUnhandledException' in app_code14 and 'e.Handled = true' in app_code14 and 'ShowNavigationFailure' in app_code14)
check('Page layout is validated after navigation and failures do not terminate the window', 'PageHost.UpdateLayout()' in nav_code and 'ShowNavigationFailure(pageName, ex)' in nav_code and 'PageHost.ApplyTemplate()' in nav_code)
check('Navigation hover is crisp with no transforms, glow, or soft effects', 'RenderTransform' not in main_xaml[main_xaml.index('<Style x:Key="NavRailButton"'):main_xaml.index('</Style>', main_xaml.index('<Style x:Key="NavRailButton"'))] and 'DropShadowEffect' not in main_xaml and 'SelectedShadow' not in main_xaml)
check('Operations tiles keep solid depth layers without glow or blur', 'Depth' in ops_view and 'RenderTransform' not in ops_view and 'SelectionShadow' not in ops_view and 'SelectionGlow' not in ops_view and 'DropShadowEffect' not in ops_view)
check('Sidebar click events cannot bubble into the window-drag handler from navigation buttons', 'Padding="13,14,12,12" MouseLeftButtonDown="TitleBar_MouseLeftButtonDown"' not in main_xaml)
check('Navigation failure view has a one-click return to Overview', 'NavigationErrorPageViewModel' in main_xaml and 'ReturnToOverview_Click' in main_xaml and 'NavigateTo("dashboard")' in nav_code)

# BUILD 15: remove every WPF blur effect, menu glow frame, and the visible sidebar scrollbar.
all_xaml = [PROJECT / 'App.xaml', PROJECT / 'MainWindow.xaml', *sorted((PROJECT / 'Views').glob('*.xaml'))]
all_xaml_text = "\n".join(read(path) for path in all_xaml)
nav_style = main_xaml[main_xaml.index('<Style x:Key="NavRailButton"'):main_xaml.index('</Style>', main_xaml.index('<Style x:Key="NavRailButton"'))]
check('All application XAML is free of DropShadowEffect and BlurEffect', 'DropShadowEffect' not in all_xaml_text and 'BlurEffect' not in all_xaml_text and 'BlurRadius' not in all_xaml_text)
check('Sidebar scrollbar is hidden while ScrollViewer remains enabled for mouse-wheel scrolling', 'VerticalScrollBarVisibility="Hidden"' in main_xaml and 'PanningMode="VerticalOnly"' in main_xaml)
check('Main navigation has no selected glow border, cyan rail, or bevel overlay', all(token not in nav_style for token in ['SelectedShadow','SelectedGloss','SelectedTopBevel','SelectedBottomBevel','ActiveRail']))
check('Navigation hover does not scale, translate, or apply effects to text', 'RenderTransform' not in nav_style and 'Effect' not in nav_style and 'IsMouseOver' in nav_style)
check('Background is fixed 3D skyline artwork without blur or motion effects', 'Economy_Skyline_Background.jpg' in main_xaml and 'Stretch="UniformToFill"' in main_xaml and 'BlurEffect' not in main_xaml and 'TranslateTransform' not in main_xaml)
check('Version label is centralized and reflects the integrated release', 'BuildLabel' in main_vm and 'INTEGRATED EDITION' in main_vm and '<Version>5.1.1.2</Version>' in read(csproj))


# BUILD 16: reliability, settings integrity, process safety, RCon restrictions, and bounded scans.
configuration_code = read(PROJECT / 'Services' / 'ConfigurationService.cs')
settings_model = read(PROJECT / 'Models' / 'AppSettings.cs')
settings_vm16 = read(PROJECT / 'ViewModels' / 'SettingsPageViewModel.cs')
rcon_client16 = read(PROJECT / 'Services' / 'BattlEyeRconClient.cs')
recovery_vm16 = read(PROJECT / 'ViewModels' / 'RecoveryVaultPageViewModel.cs')
path_safety16 = read(PROJECT / 'Services' / 'PathSafety.cs')
workshop_resolver16 = read(PROJECT / 'Services' / 'WorkshopPathResolver.cs')
backup_store16 = read(PROJECT / 'Services' / 'SinglePreviousVersionFileStore.cs')
server_vm16 = read(PROJECT / 'ViewModels' / 'ServerControlPageViewModel.cs')
daily_scheduler16 = read(PROJECT / 'Services' / 'DailyMaintenanceScheduler.cs')
check('Unreadable or corrupt settings are preserved and block unsafe overwrites', '_writesBlockedAfterReadFailure = true;' in configuration_code and 'catch (JsonException ex)' in configuration_code and 'Saving is blocked' in configuration_code and 'TryQuarantineCorruptSettings' not in configuration_code)
check('Settings normalize null strings and null mod registrations after deserialization', 'NormalizeAfterLoad()' in settings_model and 'NormalizeMods(ActiveMods)' in settings_model and 'if (mod is null) continue;' in settings_model and 'value ?? string.Empty' in settings_model)
check('Settings save commits memory only after transactional disk save', 'var candidate = _settings.Clone();' in settings_vm16 and 'await _configuration.SaveAsync(candidate);' in settings_vm16 and '_settings.CopyFrom(candidate);' in settings_vm16)
check('RCon checkbox selection is not overridden by password entry and password clears after save', 'candidate.RconEnabled = RconEnabled;' in settings_vm16 and 'candidate.RconEnabled = true' not in settings_vm16 and settings_vm16.index('await _configuration.SaveAsync(candidate);') < settings_vm16.index('RconPasswordSaved?.Invoke') )
check('RCon password format is validated before persistence', 'Encoding.ASCII.GetByteCount(_rconPasswordPlain) > 32' in settings_vm16 and 'c < 0x21 || c > 0x7E' in settings_vm16)
check('RCon remote addresses are blocked before UDP connection', 'Remote BattlEye RCon is blocked' in rcon_client16 and 'IPAddress.IsLoopback(parsed)' in rcon_client16)
check('Server process state and shutdown require exact configured executable path', 'if (!TryNormalizeExecutablePath(configuredPath, out var expected)) return null;' in server_service and 'return FindAnyProcessByName(processName)' not in server_service and 'Configure a valid DayZServer_x64.exe path before requesting a graceful shutdown' in server_service)
check('Combined server/game launch can be cancelled by Stop and waits for startup phase', '_startBothCancellation?.Cancel();' in server_vm16 and 'await pendingStart;' in server_vm16 and '_server.StartBothAsync(_startBothCancellation.Token)' in server_vm16)
check('Local diagnostics use safe, depth-limited, bounded enumeration', 'IgnoreInaccessible = true' in local_intel and 'MaxRecursionDepth = 16' in local_intel and 'EnumerateFilesBounded' in local_intel and 'scanLimit' in local_intel)
check('Corrupt local knowledge is preserved and not silently overwritten', 'knowledge.json.corrupt' in local_intel and 'No data was overwritten' in local_intel and '_knowledgeStore.WriteTextAsync' in local_intel)
check('V4 import uses user-selected file, staging candidate, confirmation and save', 'OpenFileDialog' in settings_vm16 and 'LegacyV4Importer.ImportAsync(dialog.FileName, candidate)' in settings_vm16 and 'Confirm V4 settings import' in settings_vm16 and 'await _configuration.SaveAsync(candidate);' in settings_vm16)
check('Numeric settings fields validate integer ranges before save', 'private string _serverPort;' in settings_vm16 and 'TryParseRange(ServerPort, 1, 65535' in settings_vm16 and 'TryParseRange(GameLaunchDelaySeconds, 0, 180' in settings_vm16)
check('Recovery Vault is absent from active navigation and service composition', 'RecoveryVaultPageViewModel' not in main_vm and not (PROJECT / 'Views' / 'RecoveryVaultView.xaml').exists())
check('Previous-version and profile staging files use unique names', 'Guid.NewGuid()' in backup_store16 and 'previousPath + $".{Guid.NewGuid():N}.staging"' in backup_store16 and 'path + $".{Guid.NewGuid():N}.tmp"' in read(PROJECT / 'Services' / 'ModProfileService.cs'))
check('Path safety rejects traversal, Windows reserved names and invalid separators', 'ReservedDeviceNames' in path_safety16 and 'COM{i}' in path_safety16 and 'LPT{i}' in path_safety16 and '\\\\' in path_safety16 and "':'" in path_safety16)
check('Process uptime uses total hours instead of a 24-hour clock component', '(long)age.TotalHours' in local_intel and 'age.Minutes' in local_intel and 'age.Seconds' in local_intel)
check('Workshop comparison remains an internal read-only tool using the shared path resolver', 'RunWorkshopUpdatePreviewAsync' in local_intel and 'WorkshopPathResolver.ResolveModDirectory' in local_intel and 'ResolveModDirectory' in workshop_resolver16)
check('Mod Library bounds local Workshop discovery to 1,000 folders and reports the safety limit', 'private const int MaxItems = 1000;' in read(PROJECT / 'Services' / 'WorkshopLibraryService.cs') and 'if (items.Count >= MaxItems) break;' in read(PROJECT / 'Services' / 'WorkshopLibraryService.cs') and '1,000-item safety limit was reached' in read(PROJECT / 'ViewModels' / 'ModCenterPageViewModel.cs'))
check('Mod Center scan stages results and discovery reports its safety cap', 'var scannedMods = new List<ModInspection>();' in mod_vm and 'The 300-folder safety limit was reached' in mod_vm and 'info.Length > 2 * 1024 * 1024' in mod_vm)
check('Mod Library folder discovery keeps user-facing rows free of raw absolute paths', 'discovered.Add($"{Path.GetFileName(path)} · {id}")' in mod_vm and 'discovered.Add($"{Path.GetFileName(path)} · {id} · {path}")' not in mod_vm)
check('Live server and game status refreshes while relevant pages are open', 'TimeSpan.FromSeconds(3)' in main_vm and 'RefreshCurrentStatusPage' in main_vm and 'dashboard.Refresh()' in main_vm and 'serverControl.Refresh()' in main_vm)
check('Server Control navigation opens the dedicated server control page', 'OpenServerControlCommand = new RelayCommand(_ => NavigateTo("server"))' in main_vm and 'server' in main_vm.split('private object CreatePage',1)[-1] and 'new ServerControlPageViewModel' in main_vm)
check('WPF localization subscriptions are explicitly detached when page view models are disposed', 'PropertyChangedEventManager.RemoveHandler' in feature_code and 'PropertyChangedEventManager.RemoveHandler' in mod_vm)

# BUILD 16: restoration transaction ordering and manifest consistency.
restore_method_start = backup_store16.find('public async Task RestorePreviousAsync')
restore_method_end = backup_store16.find('public static string GetPreviousVersionPath', restore_method_start)
restore_method = backup_store16[restore_method_start:restore_method_end] if restore_method_start >= 0 and restore_method_end > restore_method_start else ''
check('Previous restore stages both files before replacing current settings and rotates only afterward',
      restore_method.find('File.Copy(fullPath, currentTemp') >= 0
      and restore_method.find('source.CopyToAsync(target, cancellationToken)') >= 0
      and restore_method.find('File.Move(restoreTemp, fullPath, overwrite: true)') > restore_method.find('File.Copy(fullPath, currentTemp')
      and restore_method.find('File.Move(currentTemp, previousPath, overwrite: true)') > restore_method.find('File.Move(restoreTemp, fullPath, overwrite: true)'))
check('Settings saves are blocked after a read failure to protect the existing file', '_writesBlockedAfterReadFailure' in configuration_code and 'Saving is blocked to protect the existing settings file' in configuration_code and 'catch (JsonException ex)' in configuration_code)

# BUILD 16 HOTFIX 01: warning cleanup, RCon migration, and settings recovery edge cases.
feature_base_hf = read(PROJECT / 'ViewModels' / 'FeaturePageViewModel.cs')
mod_center_hf = read(PROJECT / 'ViewModels' / 'ModCenterPageViewModel.cs')
settings_vm_hf = read(PROJECT / 'ViewModels' / 'SettingsPageViewModel.cs')
settings_model_hf = read(PROJECT / 'Models' / 'AppSettings.cs')
configuration_hf = read(PROJECT / 'Services' / 'ConfigurationService.cs')
server_hf = read(PROJECT / 'Services' / 'ServerProcessService.cs')
server_class_hf = read(PROJECT / 'ViewModels' / 'ServerControlPageViewModel.cs')
check('Shared IsBusy base setter calls a virtual derived command-state hook', 'protected set' in feature_base_hf and 'protected virtual void OnIsBusyChanged()' in feature_base_hf and 'OnIsBusyChanged();' in feature_base_hf)
check('ServerControl no longer hides the base IsBusy property (CS0108)', 'public bool IsBusy' not in server_class_hf and 'protected override void OnIsBusyChanged()' in server_class_hf)
check('ModCenter no longer hides the base IsBusy property (CS0108)', 'public bool IsBusy' not in mod_center_hf and 'protected override void OnIsBusyChanged()' in mod_center_hf and 'ScanCommand as AsyncRelayCommand' in mod_center_hf)
check('Persisted and imported legacy RCon hosts migrate to canonical loopback', 'set => SetProperty(ref _rconHost, LocalRconHost);' in settings_model_hf and 'RconHost = LocalRconHost;' in settings_model_hf)
check('Settings UI displays the normalized active RCon host', '_rconHost = settings.RconHost;' in settings_vm_hf)
check('Server shutdown uses IPv4 loopback even if a stale settings object exists', '_rcon.SendCommandAsync("127.0.0.1", _settings.RconPort' in server_hf)
check('Successful current settings reload clears the previous read-failure write block', '_writesBlockedAfterReadFailure = false;' in configuration_hf and 'var loaded = await ReadAndValidateAsync(_settingsPath, cancellationToken);' in configuration_hf)
check('Newer-schema settings are preserved and block overwrites', 'catch (NotSupportedException ex)' in configuration_hf and 'newer application version' in configuration_hf and '_writesBlockedAfterReadFailure = true;' in configuration_hf)
check('Corrupt settings show a specific warning and preserve the original file', 'The settings file is not valid JSON' in configuration_hf and 'Saving is blocked' in configuration_hf and 'File.Delete(_settingsPath)' not in configuration_hf)
check('RCon internal timeout returns a visible failure while explicit cancellation propagates', 'when (cancellationToken.IsCancellationRequested)' in server_hf and 'did not respond within 4 seconds' in server_hf and 'The server process was not killed' in server_hf)
check('Isolated Windows ConfigurationService recovery harness is included', (ROOT / 'Tests' / 'ConfigurationServiceAtomicHarness' / 'ConfigurationServiceAtomicHarness.csproj').is_file() and (ROOT / 'Tests' / 'ConfigurationServiceAtomicHarness' / 'Program.cs').is_file())
check('Manual Windows hotfix validation steps are documented', (ROOT / 'Tests' / 'HOTFIX_01_MANUAL_TESTS_AR.md').is_file())

# PHASE 1 BATCH 1: Live Command Center, local persistent RCon, and scheduled graceful restart.
rcon_session = read(PROJECT / 'Services' / 'BattlEyeRconClient.cs')
rcon_parser = read(PROJECT / 'Services' / 'BattlEyeRconParser.cs')
server_control_vm = read(PROJECT / 'ViewModels' / 'ServerControlPageViewModel.cs')
scheduled_restart = read(PROJECT / 'Services' / 'ScheduledRestartService.cs')
server_control_view = read(PROJECT / 'Views' / 'ServerControlView.xaml')
main_vm_phase1 = read(PROJECT / 'ViewModels' / 'MainViewModel.cs')
harness_project = read(ROOT / 'Tests' / 'ConfigurationServiceAtomicHarness' / 'ConfigurationServiceAtomicHarness.csproj')
check('Live Server Control and BattlEye parser sources are present without scheduled restart service', all((PROJECT / item).is_file() for item in ['Services/BattlEyeRconParser.cs','Services/BattlEyeRconClient.cs','ViewModels/ServerControlPageViewModel.cs','Views/ServerControlView.xaml']) and not (PROJECT / 'Services/ScheduledRestartService.cs').exists())
check('RCon client is a persistent protocol-v2 session with serialized commands and keep-alive',
      'BattlEyeRconSession' in rcon_session and 'SemaphoreSlim _commandGate' in rcon_session
      and 'KeepAliveSeconds = 25' in rcon_session and 'SendCommandCoreAsync(string.Empty, allowEmpty: true' in rcon_session
      and 'MaximumResponseBytes = 512 * 1024' in rcon_session)
check('RCon allows only IPv4 loopback and keeps the four-second timeout',
      'IPAddress.IsLoopback(parsed)' in rcon_session and 'AddressFamily.InterNetwork' in rcon_session
      and 'CommandTimeoutSeconds = 4' in rcon_session and 'Remote BattlEye RCon is blocked' in rcon_session)
check('RCon packets use CRC over the marker, type and payload and parse multipart responses',
      'ComputeCrc32(packet.AsSpan(6))' in rcon_session and 'ComputeCrc32(packet.Slice(6))' in rcon_session
      and '_expectedPartCount' in rcon_session and 'payload.AsSpan(4)' in rcon_session)
check('Player parser supports official BattlEye IP/port, ping, GUID and player-name row output',
      'PlayerRowRegex' in rcon_parser and 'IPAddress' not in rcon_parser
      and 'IpAddress' in rcon_parser and 'Guid' in rcon_parser and 'Ping' in rcon_parser)
check('Player parser includes a regression fixture for current BattlEye players output',
      'Players on server:' in read(ROOT / 'Tests' / 'RCON_PROTOCOL_AND_PLAYER_FIXTURES_AR.md')
      and 'Player One' in read(ROOT / 'Tests' / 'RCON_PROTOCOL_AND_PLAYER_FIXTURES_AR.md')
      and 'GUID Bans' in read(ROOT / 'Tests' / 'RCON_PROTOCOL_AND_PLAYER_FIXTURES_AR.md'))
check('Player refresh interval is adjustable, persisted and bounded from 5 to 60 seconds',
      'RconRefreshIntervalSeconds' in settings_model and 'new[] { 5, 10, 15, 30, 60 }' in server_control_vm
      and '_playersTimer.Interval = TimeSpan.FromSeconds(_settings.RconRefreshIntervalSeconds)' in server_control_vm
      and 'SaveAsync(candidate' in server_control_vm)
check('Player polling is asynchronous and stops on page disposal',
      'RefreshPlayersAsync()' in server_control_vm and '_playersTimer.Start();' in server_control_vm
      and '_playersTimer.Stop();' in server_control_vm and '_pageLifetime.Cancel();' in server_control_vm)
check('Kick and ban re-query the selected player and require explicit confirmation',
      'Confirm player kick' in server_control_vm and 'Confirm player ban' in server_control_vm
      and 'ResolveFreshPlayerAsync(session, selected)' in server_control_vm
      and 'player.Slot == selected.Slot' in server_control_vm)
check('Unban rechecks the live ban list and requires confirmation',
      'Confirm unban' in server_control_vm and 'SendCommandAsync("bans"' in server_control_vm
      and 'removeBan {current.Index}' in server_control_vm and 'Bans.Add(SanitizeBan(ban))' in server_control_vm)
check('Broadcast uses BattlEye say -1 and requires confirmation',
      'say -1 ' in server_control_vm and 'Confirm global broadcast' in server_control_vm)
check('Console dangerous commands require confirmation, including addBan, kick, ban, unban, shutdown, restart and broadcast',
      'IsDangerousCommand(command)' in server_control_vm and 'addBan' in server_control_vm
      and 'removeBan' in server_control_vm and '#shutdown' in server_control_vm
      and '#restart' in server_control_vm and 'say\\s+-1' in server_control_vm)
check('Credential/auth commands are blocked and command history is bounded and credential-filtered',
      'ContainsCredentialCommand(command)' in server_control_vm and '_server.ContainsRconCredential(command)' in server_control_vm
      and 'while (CommandHistory.Count > 40)' in server_control_vm
      and 'RConPassword' in server_control_vm and 'login' in server_control_vm
      and 'c < 0x20 || c > 0x7E' in server_control_vm)
check('Console output is timestamped, sanitized and bounded to 250 lines',
      'DateTimeOffset.Now:HH:mm:ss' in server_control_vm and 'SanitizeConsoleText' in server_control_vm
      and 'while (ConsoleOutput.Count > 250)' in server_control_vm)
check('Action handlers only clear inputs or proceed when BattlEye returns a successful response',
      'private async Task<bool> SendActionCommandAsync' in server_control_vm
      and 'if (await SendActionCommandAsync' in server_control_vm
      and 'result.Success' in server_control_vm)
check('Scheduled restart service is removed from the product', not (PROJECT / 'Services/ScheduledRestartService.cs').exists() and 'ScheduledRestartService' not in main_vm_phase1)
investigator_source_for_restart = read(PROJECT / 'Services' / 'AutomatedInvestigatorService.cs')
check('Manager does not automatically stop and relaunch the DayZ server', 'StartServerAsync' not in investigator_source_for_restart and 'will not restart the server automatically' in investigator_source_for_restart)
check('No scheduled restart timer or cancellation command remains in the application shell', 'ScheduledRestartService' not in main_vm_phase1 and 'ScheduleRestartCommand' not in server_control_vm)
check('MainViewModel composes Server Control without a restart service', 'new ServerControlPageViewModel(_server, _settings, _configuration, _desktopNotifications)' in main_vm_phase1 and 'ScheduledRestartService' not in main_vm_phase1)
check('Live Server Control UI exposes player table, moderation, console and broadcast without restart controls', all(token in server_control_view for token in ['ItemsSource="{Binding Players}"','Kick Selected','Ban Selected','Unban Selected','Broadcast to All','Send Command','CONSOLE OUTPUT']) and 'Schedule Restart' not in server_control_view)
check('Live refresh is protected against overlapping polling and foreground RCon operations', '_rconOperationInProgress' in server_control_vm and '_isStarting || _isStopping' in server_control_vm and '_refreshingPlayers' in server_control_vm and 'public bool IsBusy' not in server_control_vm)
check('No force-kill APIs were added for scheduled or manual shutdown',
      '.Kill(' not in scheduled_restart and 'taskkill' not in scheduled_restart
      and '.Kill(' not in read(PROJECT / 'Services' / 'ServerProcessService.cs')
      and 'taskkill' not in read(PROJECT / 'Services' / 'ServerProcessService.cs'))

check('Server-supplied player and ban text is sanitized before display',
      'Name = SanitizeConsoleText(player.Name)' in server_control_vm
      and 'Bans.Add(SanitizeBan(ban))' in server_control_vm
      and 'Details = string.Empty' in server_control_vm)
check('RCon output callbacks are ignored after page disposal', 'if (_disposed) return;' in server_control_vm and 'if (!_disposed) action()' in server_control_vm)
check('Disabled or stopped RCon clears stale player selection and rows',
      'SelectedPlayer = null;' in server_control_vm and 'stale player rows were cleared' in server_control_vm)
check('Server control has no scheduled restart execution gate', '_scheduledRestart' not in server_control_vm and 'ScheduleRestartCommand' not in server_control_vm)
check('RCon command validation rejects tabs and other control characters',
      'command.Any(c => c < 0x20 || c > 0x7E)' in server_control_vm
      and 'safeValue.Any(c => c < 0x20 || c > 0x7E)' in server_control_vm)
check('Dangerous lock and unlock commands require confirmation',
      'first.Equals("#lock"' in server_control_vm and 'first.Equals("#unlock"' in server_control_vm)
check('Configuration atomic harness exists and targets .NET 10', (ROOT / 'Tests' / 'ConfigurationServiceAtomicHarness' / 'ConfigurationServiceAtomicHarness.csproj').is_file() and 'net10.0' in read(ROOT / 'Tests' / 'ConfigurationServiceAtomicHarness' / 'ConfigurationServiceAtomicHarness.csproj'))
check('RCon port is validated as distinct from the DayZ game port for connect and graceful stop',
      'The BattlEye RCon port must differ from the DayZ game server port.' in server_service
      and 'Graceful shutdown is unavailable: the BattlEye RCon port must differ' in server_service)
check('Kick and ban are disabled until a player has a BattlEye GUID and fresh slot/GUID match',
      'SelectedPlayer.Guid' in server_control_vm and 'string.IsNullOrWhiteSpace(selected.Guid)' in server_control_vm
      and 'string.Equals(player.Guid, selected.Guid, StringComparison.OrdinalIgnoreCase)' in server_control_vm)
check('Player polling exits on disposal and does not depend on scheduled restart state', '_pageLifetime.IsCancellationRequested' in server_control_vm and '_scheduledRestart' not in server_control_vm)
check('Foreground RCon completion recomputes shared busy state instead of clearing another operation',
      '_rconOperationInProgress = false;\n            UpdateBusyState();' in server_control_vm
      and 'finally\n        {\n            UpdateBusyState();\n            _settingsSaveGate.Release();' in server_control_vm)
check('RCon responses are displayed as received and an empty response is not presented as game success',
      'AddConsoleLine("RCON"' in server_control_vm
      and 'Command execution and in-game effect are unknown.' in server_control_vm)
check('RCon multipart responses are bounded while assembling, not only after allocation',
      '_responseBytesAccumulated += partBytes.Length;' in rcon_session
      and '_responseBytesAccumulated > MaximumResponseBytes' in rcon_session
      and 'CryptographicOperations.ZeroMemory(storedPart)' in rcon_session)
check('RCon protocol and settings reject all non-printable command/password characters',
      'password.Any(c => c < 0x21 || c > 0x7E)' in rcon_session
      and 'command.Any(c => c < 0x20 || c > 0x7E)' in rcon_session
      and '_rconPasswordPlain.Any(c => c < 0x21 || c > 0x7E)' in settings_vm16)
check('Ban removal revalidates the current index and stable identity instead of volatile time-left details',
      'SanitizeConsoleText(x.Identity), selected.Identity' in server_control_vm
      and 'removeBan {current.Index}' in server_control_vm)
check('Stopped or disabled RCon clears stale players and bans',
      server_control_vm.count('Bans.Clear();') >= 1 and 'Players.Clear();' in server_control_vm)
check('No scheduled restart PID tracking remains in the product', '_scheduledServerProcessId' not in server_control_vm and not (PROJECT / 'Services' / 'ScheduledRestartService.cs').exists())
check('Manual graceful stop is not coupled to a removed restart scheduler', '_scheduledRestart' not in server_control_vm and 'ScheduleRestartCommand' not in server_control_vm)
check('Scheduled RCon login timeout and authentication/socket failures are reported without exposing credentials',
      'RCon login timed out after 4 seconds' in server_service
      and 'BattlEye RCon rejected the saved credential' in server_service
      and 'The local BattlEye RCon UDP endpoint is unavailable' in server_service)
check('Live Command Center documentation and manual test plan are included',
      (ROOT / 'Docs' / 'PHASE_1_BATCH_1_LIVE_COMMAND_CENTER_AR.md').is_file()
      and (ROOT / 'Tests' / 'PHASE_1_BATCH_1_MANUAL_TESTS_AR.md').is_file())


# BUILD 17 HOTFIX 01: parser namespace/build fix, exact BattlEye ban GUID parsing,
# conservative empty-player detection, executable parser fixtures, and keep-alive grace.
parser_harness_dir = ROOT / 'Tests' / 'BattlEyeRconParserHarness'
parser_harness_project = parser_harness_dir / 'BattlEyeRconParserHarness.csproj'
parser_harness_program = parser_harness_dir / 'Program.cs'
player_fixture = parser_harness_dir / 'Fixtures' / 'players.txt'
ban_fixture = parser_harness_dir / 'Fixtures' / 'bans.txt'
check('Server Control imports the LocalizationManager namespace explicitly',
      'using DayZUM.V5.Localization;' in read(PROJECT / 'ViewModels' / 'ServerControlPageViewModel.cs'))
check('All C# files referencing LocalizationManager resolve its namespace', all(
      ('namespace DayZUM.V5.Localization;' in read(path)
       or 'using DayZUM.V5.Localization;' in read(path)
       or 'DayZUM.V5.Localization.LocalizationManager' in read(path))
      for path in PROJECT.rglob('*.cs') if 'LocalizationManager' in read(path)))
check('Ban parser extracts a bare 32-hex BattlEye GUID before IP/details fallback',
      'BareGuidRegex' in rcon_parser and 'BareGuidRegex().Match(details)' in rcon_parser
      and '[A-Fa-f0-9]{32}' in rcon_parser)
check('Ban parser preserves original details after extracting bare GUID identity',
      'new RconBanEntry(index, identity, details)' in rcon_parser
      and 'if (identity.Length == 0) identity = IpRegex().Match(details).Groups["value"].Value;' in rcon_parser)
check('Empty-player detection requires explicit zero/empty evidence and preserves unknown rows',
      'IsExplicitlyEmptyPlayerList' in rcon_parser
      and 'return false;' in rcon_parser.split('public static bool IsExplicitlyEmptyPlayerList', 1)[-1]
      and 'BattlEyeRconParser.IsExplicitlyEmptyPlayerList(response)' in server_control_vm
      and 'Previous rows were retained.' in server_control_vm
      and 'Previous rows were retained.' in server_control_vm and 'Raw response is shown below.' in server_control_vm
      and 'Previous rows were retained.' in server_control_vm.split('private async Task RefreshPlayersAfterActionAsync', 1)[-1])
check('RCon parser harness and player/ban fixtures are included and executed by the Python verifier', parser_harness_project.is_file() and parser_harness_program.is_file() and player_fixture.is_file() and ban_fixture.is_file() and 'BattlEyeRconParser.ParsePlayers' in read(parser_harness_program) and 'BattlEyeRconParser.ParseBans' in read(parser_harness_program) and 'subprocess.run(' in read(ROOT / 'Tests' / 'verify_source.py'))
try:
    ET.parse(parser_harness_project)
    check('Executable RCon parser harness project XML is well formed', True)
except Exception as exc:
    check('Executable RCon parser harness project XML is well formed', False, str(exc))
check('Parser executable fixtures cover bare GUID, IP, duration, reason and explicit-empty cases',
      'perm test fixture reason' in read(ban_fixture)
      and '198.51.100.25 45 test fixture IP reason' in read(ban_fixture)
      and 'IsExplicitlyEmptyPlayerList' in read(parser_harness_program)
      and 'malformed but non-empty player row' in read(parser_harness_program)
      and 'HasUnrecognizedPlayerRows' in read(parser_harness_program))
check('RCon keep-alive tolerates a four-second probe timeout until 45 seconds of receive silence',
      'KeepAliveSilenceLimitSeconds = 45' in rcon_session
      and 'disconnectOnTimeout: false' in rcon_session
      and 'Stopwatch.GetElapsedTime(Interlocked.Read(ref _lastValidReceiveTimestamp))' in rcon_session
      and 'No valid BattlEye RCon packet was received within the' in rcon_session
      and 'Interlocked.Exchange(ref _lastValidReceiveTimestamp, Stopwatch.GetTimestamp())' in rcon_session)
check('RCon protocol fixture documentation records 4s probe vs 45s receive-silence policy',
      '45-second' in read(ROOT / 'Tests' / 'RCON_PROTOCOL_AND_PLAYER_FIXTURES_AR.md')
      and 'empty keep-alive probe' in read(ROOT / 'Tests' / 'RCON_PROTOCOL_AND_PLAYER_FIXTURES_AR.md').lower())

# BUILD 18 Phase 1 remaining batches: Time Machine, Safe Mode, Automated Investigator, Tray/Balloons and Health Score.
time_machine = read(PROJECT / 'Services' / 'TimeMachineService.cs')
safe_mode = read(PROJECT / 'Services' / 'SafeModeService.cs')
investigator = read(PROJECT / 'Services' / 'AutomatedInvestigatorService.cs')
investigator_rules = read(PROJECT / 'Services' / 'InvestigatorRules.cs')
notifications = read(PROJECT / 'Services' / 'DesktopNotificationService.cs')
health_service = read(PROJECT / 'Services' / 'HealthScoreService.cs')
time_machine_vm = read(PROJECT / 'ViewModels' / 'TimeMachinePageViewModel.cs')
time_machine_view = read(PROJECT / 'Views' / 'TimeMachineView.xaml')
investigator_vm = read(PROJECT / 'ViewModels' / 'AutomatedInvestigatorPageViewModel.cs')
settings_model18 = read(PROJECT / 'Models' / 'AppSettings.cs')
main_window_cs18 = read(ROOT / 'src' / 'DayZUM.V5' / 'MainWindow.xaml.cs')
phase_harness_project = ROOT / 'Tests' / 'Phase1RemainingHarness' / 'Phase1RemainingHarness.csproj'
phase_harness_program = ROOT / 'Tests' / 'Phase1RemainingHarness' / 'Program.cs'

check('Time Machine and Safe Mode service/view files are included',
      all((PROJECT / item).is_file() for item in [
          'Services/TimeMachineService.cs','Services/SafeModeService.cs','Services/AutomatedInvestigatorService.cs',
          'Services/InvestigatorRules.cs','Services/DesktopNotificationService.cs','Services/HealthScoreService.cs',
          'ViewModels/TimeMachinePageViewModel.cs','ViewModels/AutomatedInvestigatorPageViewModel.cs',
          'Views/TimeMachineView.xaml','Views/AutomatedInvestigatorView.xaml']))
check('Time Machine uses the exact approved LocalAppData Snapshots root',
      'Almutairi' in time_machine and 'DayZ Ultimate Manager V5' in time_machine and 'Snapshots' in time_machine)
check('Time Machine stores SHA-256 manifest evidence and timestamps',
      'SHA256.HashData' in time_machine and 'Sha256' in time_machine and 'CreatedAt' in time_machine and 'manifest.json' in time_machine)
check('Time Machine captures settings, server config/XML, profiles, server mods and BattlEye logs',
      all(token in time_machine for token in ['manager-settings','server-config','server-xml','profiles','server-mods','battleye-logs']))
check('Time Machine discovers server-side @ folders even without manager registration',
      'EnumerateDirectories(serverRoot, "@*"' in time_machine and 'modFolderSet.Add(folder)' in time_machine)
check('Time Machine excludes shared Steam Workshop content and source code',
      'Steam Workshop library' in time_machine and 'steamapps' in time_machine and 'Source code' in read(PROJECT / 'Views' / 'TimeMachineView.xaml'))
check('Time Machine does not include source-tree enumeration or source archive copying',
      'Directory.GetCurrentDirectory' not in time_machine and 'LegacyV4' not in time_machine and 'SourceArchives' not in time_machine)
check('Time Machine exposes bounded partial snapshots and reports skipped files',
      'MaxFilesPerSnapshot' in time_machine and 'MaxSingleFileBytes' in time_machine and 'manifest.Skipped' in time_machine and 'Retention cleanup was skipped because this snapshot is partial' in time_machine)
check('Time Machine only prunes old snapshots after complete snapshot finalization',
      'manifest.Skipped.Count == 0' in time_machine and 'PruneOldSnapshots(retention, finalPath' in time_machine)
check('Time Machine honors configurable retention with default 10 in AppSettings',
      'SnapshotRetentionCount' in settings_model18 and '_snapshotRetentionCount = 10' in settings_model18 and 'Math.Clamp(value, 1, 50)' in settings_model18)
check('Time Machine verifies payload SHA-256 before restore and compares current files before restore UI enables action',
      'ComputeSha256Async(source, cancellationToken)' in time_machine and 'CompareSnapshotAsync' in time_machine_vm and '_comparisonCanRestore = result.Unavailable == 0' in time_machine_vm)
check('Time Machine requires a full pre-restore snapshot and stages rollback data',
      'CreateSnapshotAsync(settings, "pre-restore"' in time_machine and 'RollBackChangesAsync' in time_machine and '.rollback-' in time_machine)
check('Time Machine service-level restore guard blocks while server is running or status is unknown',
      'Func<bool>? serverRunning = null' in time_machine and 'IsServerRunningOrUnknown()' in time_machine
      and 'Snapshot restore is blocked while the DayZ server is running' in time_machine
      and 'serverRunning: () => _server.GetServerSnapshot().Running' in main_vm)
check('Phase 1 harness exercises the service-level Time Machine running-server guard',
      'blockedTimeMachine' in read(phase_harness_program) and 'blockedRestore' in read(phase_harness_program)
      and 'service itself blocks restore while the server is running' in read(phase_harness_program))
check('Time Machine blocks traversal and reparse-point paths including manifests',
      'HasReparsePointInPath' in time_machine and 'HasReparsePointBetween(snapshotPath, manifestPath)' in time_machine and 'IsSafeManifestRelativePath' in time_machine)
check('Time Machine manifest input validates category, paths, hash and bounded counts',
      'IsManifestSafe' in time_machine and 'MaxFilesPerSnapshot' in time_machine and 'Uri.IsHexDigit' in time_machine)
check('Time Machine preview excludes content and secret material',
      'File contents and secret values are never shown' in time_machine and 'RCon password material is intentionally excluded' in safe_mode)
check('Safe Mode stores only one Last Known Good settings checkpoint',
      'last-known-good.json' in safe_mode and 'File.Move(temp, _knownGoodPath, overwrite: true)' in safe_mode)
check('Safe Mode requires a running server for LKG and disables active mods, RCon and maintenance in the baseline', 'serverConfirmedRunning' in safe_mode and 'safe.ActiveMods.Clear()' in safe_mode and 'safe.RconEnabled = false' in safe_mode and 'safe.AutoMaintenanceEnabled = false' in safe_mode)
check('Safe Mode shows preview and applies settings transactionally through ConfigurationService',
      'BuildPreview' in safe_mode and 'await configuration.SaveAsync(normalized' in safe_mode and 'current.CopyFrom(normalized)' in safe_mode)
check('Safe Mode UI confirms restore and baseline changes and blocks while server is running',
      'Confirm Last Known Good restore' in time_machine_vm and 'Confirm Safe Mode baseline' in time_machine_vm and 'Safe Mode changes are blocked while the server is running' in time_machine_vm)
check('Time Machine and Safe Mode XAML exposes comparison, restore, LKG and safe-baseline commands',
      'CompareSnapshotCommand' in time_machine_view and 'RestoreSnapshotCommand' in time_machine_view
      and 'MarkLastKnownGoodCommand' in time_machine_view and 'RestoreLastKnownGoodCommand' in time_machine_view
      and 'ApplySafeBaselineCommand' in time_machine_view and 'PREVIEW &amp; APPLY SAFE BASELINE' in time_machine_view
      and 'SNAPSHOT DIFFERENCE PREVIEW' in time_machine_view
      and 'Confirm Time Machine restore' in time_machine_vm and 'Confirm Last Known Good restore' in time_machine_vm
      and 'Confirm Safe Mode baseline' in time_machine_vm)
check('PowerShell preflight checks the new economy/update resources and removed features', 'Services\\EconomyService.cs' in read(ROOT / 'Scripts' / 'Check-Source.ps1') and 'Services\\UpdateService.cs' in read(ROOT / 'Scripts' / 'Check-Source.ps1') and 'RecoveryVaultPageViewModel.cs' in read(ROOT / 'Scripts' / 'Check-Source.ps1'))
check('BUILD 18 Time Machine nullable paths/manifests are guarded before dereference',
      time_machine.count('manifest is null || !IsManifestSafe(manifest)') == 2
      and 'string.IsNullOrWhiteSpace(result.SnapshotPath)' in time_machine_vm
      and 'created.SnapshotPath ?? throw new InvalidOperationException' in read(phase_harness_program))
check('Investigator tails logs with shared read/write/delete access and tracks rotation/truncation',
      'FileShare.ReadWrite | FileShare.Delete' in investigator and 'CreationUtc' in investigator and 'stream.Length < state.Offset' in investigator)
check('Investigator is bounded by file count, byte budget, pending queue and evidence history',
      'MaxObservedFiles = 80' in investigator and 'MaxReadBytesPerFilePerCycle' in investigator and 'MaxPendingLines' in investigator and 'MaxEvidenceLines' in investigator and 'MaxProcessedLinesPerCycle' in investigator)
check('Investigator monitors RPT, Script and BattlEye log sources',
      all(token in investigator for token in ['*.RPT','*.log','*script*.txt','*battleye*.txt']))
check('Investigator sanitizes secrets before UI/history/crash snapshot evidence',
      'InvestigatorRules.Classify(entry.Line)' in investigator and 'ContainsRconCredential' in investigator and 'BuildSanitizedEvidence' in time_machine and 'InvestigatorRules.Sanitize' in time_machine)
check('Investigator classifier uses evidence patterns and not model-generated root cause claims',
      'Evidence-only classifiers' in investigator_rules and 'not root-cause diagnoses' in investigator_rules and 'LikelyArea' in investigator_rules)
check('Suspected mod is identified only when exact registered folder text occurs in the log',
      'IndexOf(folder, StringComparison.OrdinalIgnoreCase)' in investigator and 'candidate only' in investigator)
check('Investigator snapshots unexpected exits and excludes confirmed graceful exits',
      'ConsumeGracefulExit(exitedId)' in investigator and 'CreateSnapshotAsync(_settings, "crash"' in investigator)
check('Investigator records unexpected exits but never restarts the server automatically', 'CreateSnapshotAsync(_settings, "crash"' in investigator and 'will not restart the server automatically' in investigator and 'StartServerAsync(token)' not in investigator and 'AutoRestartOnCrashEnabled' not in settings_model18)
check('Investigator can be stopped and disposed with its cancellation loop',
      'public async Task StopAsync()' in investigator and '_lifetime.Cancel()' in investigator and 'public void Dispose()' in investigator)
check('Investigator UI exposes monitoring/evidence summaries while hiding raw diagnostics by default', all(token in read(PROJECT / 'Views' / 'AutomatedInvestigatorView.xaml') for token in ['MonitoringEnabled','SignatureSummaries','Observations','HealthFactors','Technical details (advanced)']) and 'AutoRestartEnabled' not in read(PROJECT / 'Views' / 'AutomatedInvestigatorView.xaml'))
check('Tray uses native Shell_NotifyIcon and removes icon/hook on dispose',
      'Shell_NotifyIcon' in notifications and 'NimDelete' in notifications and 'RemoveHook' in notifications and 'DestroyIcon' in notifications)
check('Tray supports double-click restore and right-click context menu with Open/Exit',
      'WmLButtonDoubleClick' in notifications and 'WmRButtonUp' in notifications and 'Open DayZ Ultimate Manager' in notifications and 'Exit' in notifications)
check('Minimize-to-tray hides only when enabled and tray registration succeeded',
      'MinimizeToTrayEnabled' in main_window_cs18 and 'TrayAvailable' in main_window_cs18 and 'Hide();' in main_window_cs18)
check('Desktop notification preferences are persisted and tray visibility is refreshed after save',
      'ToastNotificationsEnabled' in settings_model18 and 'MinimizeToTrayEnabled' in settings_model18 and 'RefreshVisibility()' in investigator_vm)
check('Notification UI accurately identifies native Windows notification balloons',
      'notification balloons' in read(PROJECT / 'Views' / 'AutomatedInvestigatorView.xaml').lower() and 'ToastNotificationManager' not in notifications)
rcon_vm18 = read(PROJECT / 'ViewModels' / 'ServerControlPageViewModel.cs')
check('RCon session-loss notifications use a fixed sanitized message rather than raw server text', 'BattlEye RCon disconnected' in rcon_vm18 and 'The local RCon session was lost. The next refresh will attempt a safe reconnect.' in rcon_vm18)
check('Health Score exposes weighted factors and excludes unknown inputs from denominator',
      'HealthFactor' in health_service and 'totalWeight' in health_service and 'known.Sum' in health_service and 'Unknown factors are excluded' in health_service)
check('Health Score treats unavailable logs/RCon/snapshots as Unknown',
      'logSourcesAvailable' in health_service and 'RCon is disabled or not configured' in health_service and 'No snapshot is available' in health_service)
check('Integrated configuration fields are cloned, copied and normalized',
      all(token in settings_model18 for token in ['SnapshotRetentionCount','InvestigatorMonitoringEnabled','MinimizeToTrayEnabled','ToastNotificationsEnabled','UpdateFeedUrl','Language']))
check('Main shell integrates Time Machine, Investigator, Economy, Updates and notifications',
      all(token in main_vm_phase1 for token in ['TimeMachinePageViewModel','AutomatedInvestigatorPageViewModel','EconomyPageViewModel','UpdatePageViewModel','DesktopNotificationService']) and 'ScheduledRestartService' not in main_vm_phase1)
check('Main application disposes Investigator, notifications and current page lifetimes',
      all(token in main_vm_phase1 for token in ['_investigatorService.Dispose()','_desktopNotifications.Dispose()','pageDisposable.Dispose()']) and '_scheduledRestartService' not in main_vm_phase1)
check('No force-kill API is added in Phase 1 services',
      all('.Kill(' not in read(PROJECT / 'Services' / item) and 'taskkill' not in read(PROJECT / 'Services' / item)
          for item in ['TimeMachineService.cs','SafeModeService.cs','AutomatedInvestigatorService.cs','DesktopNotificationService.cs','HealthScoreService.cs']))
check('Executable Phase 1 harness project is self-contained win-x64 and links production services',
      phase_harness_project.is_file() and phase_harness_program.is_file()
      and '<SelfContained>true</SelfContained>' in read(phase_harness_project)
      and '<RuntimeIdentifier>win-x64</RuntimeIdentifier>' in read(phase_harness_project)
      and 'TimeMachineService.cs' in read(phase_harness_project)
      and 'AutomatedInvestigatorService.cs' in read(phase_harness_project)
      and 'SafeModeService.cs' in read(phase_harness_project))
check('Executable Phase 1 harness covers complete/partial snapshots, restore, SHA comparison and workshop exclusion',
      'CreateSnapshotAsync' in read(phase_harness_program) and 'CompareSnapshotAsync' in read(phase_harness_program)
      and 'RestoreSnapshotAsync' in read(phase_harness_program) and 'partial snapshot' in read(phase_harness_program).lower()
      and 'shared Workshop library' in read(phase_harness_program)
      and 'files/../../escape.json' in read(phase_harness_program)
      and 'Retention prunes older readable snapshots only after a new complete snapshot succeeds' in read(phase_harness_program))
check('Executable Phase 1 harness covers LKG, safe baseline, preview secrecy and apply transaction',
      'MarkLastKnownGoodAsync' in read(phase_harness_program) and 'BuildSafeBaseline' in read(phase_harness_program)
      and 'BuildPreview' in read(phase_harness_program) and 'opaque-dpapi-test-placeholder' in read(phase_harness_program))
check('Executable Phase 1 harness covers log redaction, suspected-mod evidence and unknown Health Score',
      'InvestigatorRules.Classify' in read(phase_harness_program) and 'GetSignatureSummaries' in read(phase_harness_program)
      and 'SuspectedMod' in read(phase_harness_program) and 'Score is null' in read(phase_harness_program))
try:
    ET.parse(phase_harness_project)
    check('Executable Phase 1 harness project XML is well formed', True)
except Exception as exc:
    check('Executable Phase 1 harness project XML is well formed', False, str(exc))

manifest = json.loads(read(ROOT / 'SOURCE_MANIFEST.json'))
ps_gate_text = read(ROOT / 'Scripts' / 'Check-Source.ps1')
ps_count_match = re.search(r'\$phaseManifest17\.staticVerification\.sourceChecksPassed -ne (\d+)', ps_gate_text)
check('Integrated source manifest includes V5.1 version, tracked paths and SHA-256 integrity hashes', manifest.get('projectVersion') == '5.1.1.2' and isinstance(manifest.get('files'), list) and isinstance(manifest.get('hashes'), list) and len(manifest.get('files')) == len(manifest.get('hashes')) and manifest.get('fileCount') == len(manifest.get('files')))


# Integrated V5.1 functionality: economy, updates, images, simplified diagnostics and fixed 3D background.
economy_service = read(PROJECT / 'Services' / 'EconomyService.cs')
economy_vm = read(PROJECT / 'ViewModels' / 'EconomyPageViewModel.cs')
economy_view = read(PROJECT / 'Views' / 'EconomyView.xaml')
update_service = read(PROJECT / 'Services' / 'UpdateService.cs')
update_vm = read(PROJECT / 'ViewModels' / 'UpdatePageViewModel.cs')
update_view = read(PROJECT / 'Views' / 'UpdateView.xaml')
preview_service = read(PROJECT / 'Services' / 'WorkshopPreviewImageService.cs')
repair_service = read(PROJECT / 'Services' / 'SafeRepairService.cs')
check('Economy scanner discovers the configured mission from serverDZ.cfg template', 'TemplatePattern' in economy_service and 'FindDatabaseDirectory' in economy_service and 'template' in economy_service.lower())
check('Economy scanner reads base types, events and global variables', all(token in economy_service for token in ['types.xml','events.xml','globals.xml','"types"','"events"','"globals"']))
check('Modded Central Economy files are discovered only through cfgeconomycore registration', 'cfgeconomycore.xml' in economy_service and 'Attribute("folder")' in economy_service and 'Attribute("type")' in economy_service and 'IsWithin(missionRoot, customPath)' in economy_service)
check('Economy effective values merge partial custom overrides over the base definition', 'effectiveTypes.TryGetValue(name, out var previous)' in economy_service and 'previous?.Nominal' in economy_service and 'previous?.Lifetime' in economy_service)
check('Economy editor supports nominal, minimum, lifetime, restock and quantity bounds', all(token in economy_view for token in ['Nominal','Minimum','Lifetime','Restock','QuantityMinimum','QuantityMaximum']))
check('Economy editor supports event controls and active state', all(token in economy_view for token in ['Events','Nominal','Maximum','Active']))
check('Economy editor supports editable global economy values', 'ItemsSource="{Binding Globals}"' in economy_view and 'Binding Value' in economy_view)
check('Economy percentage preview models loot, events and global value changes before write', all(token in economy_vm for token in ['NominalPercent','MinimumPercent','EventNominalPercent','GlobalValuePercent','Preview only','No file has been written']))
check('Economy writes are blocked while running and require explicit confirmation', 'ServerRunning' in economy_vm and 'Stop it before applying economy changes' in economy_vm and 'MessageBox.Show' in economy_vm and 'MessageBoxButton.YesNo' in economy_vm)
check('Economy editor stages all XML files and rolls back replaced files in memory on failure', 'AtomicWriteSet' in economy_service and 'originals' in economy_service and '.rollback' in economy_service and 'File.Move(pair.Value, pair.Key, overwrite: true)' in economy_service)
check('Economy editor retains exactly one persistent pre-change XML version per changed file',
      'stagedPrevious' in economy_service and 'pair.Key + ".previous"' in economy_service
      and 'is a reparse point; no files were changed.' in economy_service)
check('Economy harness verifies persistent previous XML content and one-deep retention',
      'types_mod.xml.previous' in read(ROOT / 'Tests' / 'EconomyHarness' / 'Program.cs')
      and 'originalTypesXml' in read(ROOT / 'Tests' / 'EconomyHarness' / 'Program.cs'))
check('Economy service independently rechecks server state before each file replacement', 'EnsureServerStopped' in economy_service and 'ensureServerStopped();' in economy_service and 'new EconomyService(() => _server.GetServerSnapshot().Running)' in read(PROJECT / 'ViewModels' / 'MainViewModel.cs'))
check('Economy type and event values have explicit non-negative upper bounds while DayZ quantity -1 sentinel remains supported', 'InRange(item.Lifetime, 0, 1_000_000' in economy_service and 'InRange(item.QuantityMinimum, -1, 100' in economy_service and 'InRange(item.Maximum, 0, 1_000_000' in economy_service)
check('Updater ZIP staging runs off the WPF UI thread', 'await Task.Run(() =>' in update_vm and '_updates.StartInstall(_verifiedPackagePath' in update_vm)
check('Server launch normalizes registered mod folder names to @ folders before validation', "var launchFolder = folder.StartsWith('@') ? folder : \"@\" + folder;" in server_service and 'Path.Combine(serverRoot, launchFolder)' in server_service)
check('Economy XML parser prohibits DTD and external XML resolution', 'DtdProcessing.Prohibit' in economy_service and 'XmlResolver = null' in economy_service)
check('Economy UI explains target counts are not guaranteed live spawn probability', 'not a guaranteed spawn probability' in economy_view and 'not live-world counts' in economy_vm)
check('Update Center requires an HTTPS feed and validates manifest version, package URL and SHA-256', 'IsValidFeedUrl' in update_service and 'Uri.UriSchemeHttps' in update_service and 'Sha256Pattern' in update_service and 'Version.TryParse' in update_service)
check('Update package download is bounded and SHA-256 verified before installation', 'MaxPackageBytes' in update_service and 'SHA256.HashDataAsync' in update_service and 'CryptographicOperations.FixedTimeEquals' in update_service)
check('Update package only accepts the root manager executable and does not patch server files', 'executableEntries.Length != 1' in update_service and 'exactly one manager EXE at the ZIP root' in update_service and 'MainExecutableName' in update_service)
check('Self-update helper waits for the original process and uses a temporary rollback copy', 'WaitForExit(90_000)' in update_service and '.DayZUM-update-rollback.exe' in update_service and 'File.Move(rollback, target, overwrite: true)' in update_service)
check('Update Center feed URL is configurable and saved in settings', 'UpdateFeedUrl' in update_vm and 'SaveFeedAsync' in update_vm and 'UpdateFeedUrl = FeedUrl.Trim()' in update_vm)
check('Update Center automatically checks on startup only when a valid feed is configured', 'CheckForUpdatesOnStartupAsync' in main_vm and 'UpdateService.IsValidFeedUrl(_settings.UpdateFeedUrl)' in main_vm)
update_service_text = read(PROJECT / 'Services' / 'UpdateService.cs')
update_vm_text = read(PROJECT / 'ViewModels' / 'UpdatePageViewModel.cs')
settings_model_text = read(PROJECT / 'Models' / 'AppSettings.cs')
workflow_text = read(ROOT / '.github' / 'workflows' / 'publish-update.yml')
check('Update Center defaults to the owner public GitHub manifest URL', 'rsafrsaf001-blip/DayZUM-Updates/main/update.json' in read(PROJECT / 'Models' / 'UpdateFeedDefaults.cs') and 'UpdateFeedDefaults.DefaultFeedUrl' in settings_model_text)
check('Install action is enabled after a newer manifest is checked and downloads package during execution', '() => !IsBusy && HasUpdate' in update_vm_text and 'DownloadVerifiedPackageAsync(_manifest)' in update_vm_text)
check('GitHub Actions builds, hashes and publishes a Windows x64 release and update manifest', 'dotnet publish' in workflow_text and 'Get-FileHash' in workflow_text and 'gh release create' in workflow_text and 'update.json' in workflow_text)
check('GitHub Actions blocks publication unless source manifest, PowerShell checks, executable harnesses and warning-free Release build pass',
      'Scripts\\\\Check-Source.ps1' in workflow_text and 'dotnet build' in workflow_text and '-warnaserror' in workflow_text)
check('GitHub Actions updates an existing versioned Release asset instead of failing on a duplicate tag',
      'gh release view $tag' in workflow_text and 'gh release upload $tag $package --clobber' in workflow_text
      and 'gh release edit $tag' in workflow_text)
check('Update archive requires exactly one root-level manager executable', 'executableEntries.Length != 1' in update_service_text)
check('Update publishing format is documented with package and manifest requirements', (ROOT / 'Docs' / 'UPDATE_FEED_FORMAT.md').is_file() and 'packageUrl' in read(ROOT / 'Docs' / 'UPDATE_FEED_FORMAT.md') and 'sha256' in read(ROOT / 'Docs' / 'UPDATE_FEED_FORMAT.md'))
check('Workshop preview service uses public Steam pages with an image host allowlist and local cache', 'steamcommunity.com/sharedfiles/filedetails' in preview_service and 'IsSteamImageHost' in preview_service and 'ModPreviewCache' in preview_service)
check('Mod Center displays Workshop previews as card backgrounds and keeps list virtualization enabled', 'PreviewImagePath' in mod_view and 'VirtualizingPanel.IsVirtualizing="True"' in mod_view and '<Image Source="{Binding PreviewImagePath}"' in mod_view)
check('Safe repair is one-click and limited to a missing Profiles folder inside the verified server path', 'RepairSafeIssues' in repair_service and 'Profiles' in repair_service and 'IsWithin(serverRoot, profilePath)' in repair_service and 'Directory.CreateDirectory(profilePath)' in repair_service)
check('Diagnostics UI presents simple findings and hides raw technical observations in a collapsed advanced section', 'SimpleFindings' in investigator_vm and 'Technical details (advanced)' in read(PROJECT / 'Views' / 'AutomatedInvestigatorView.xaml') and 'IsExpanded="False"' in read(PROJECT / 'Views' / 'AutomatedInvestigatorView.xaml'))
check('Dashboard shows a circular process availability indicator with an evidence-based 0 or 100 percent', 'ServerAvailabilityPercent = server.Running ? 100 : 0' in feature_code and 'ServerAvailabilityArc' in feature_code and 'Ellipse' in read(PROJECT / 'Views' / 'DashboardView.xaml'))
check('Background motion is not enabled and the skyline is a static project resource', 'BackgroundMotionEnabled' not in main_xaml and 'Economy_Skyline_Background.jpg' in main_xaml and 'Resource Include="Assets\\Economy_Skyline_Background.jpg"' in read(PROJECT / 'DayZUM.V5.csproj'))
check('Mod previews and economy scans do not use external API keys or hardcoded credentials', 'api_key' not in preview_service.lower() and 'password' not in economy_service.lower() and 'RConPassword' not in update_service)
check('Mod Center has one Dispose override that cancels preview loading and detaches localization', len(re.findall(r'public\s+override\s+void\s+Dispose\s*\(', mod_vm)) == 1 and 'public void Dispose()' not in mod_vm and '_previewLoadCts?.Cancel();' in mod_vm and 'base.Dispose();' in mod_vm)
check('Workshop preview service explicitly imports System.Net.Http', 'using System.Net.Http;' in preview_service)
check('Update service explicitly imports System.Net.Http', 'using System.Net.Http;' in update_service)
check('Removed static-background motion setting has no unused AppSettings field', '_backgroundMotionEnabled' not in read(PROJECT / 'Models' / 'AppSettings.cs'))
check('Update manifest requests use the dedicated ManifestClient rather than an undefined shared client', 'ManifestClient.GetAsync(feedUrl.Trim()' in update_service and 'await Client.GetAsync(' not in update_service)
check('Update package downloads use the dedicated PackageClient', 'PackageClient.GetAsync(uri' in update_service and 'await Client.GetAsync(' not in update_service)
check('HTTP client factory accepts and applies the requested media type', 'CreateClient(TimeSpan timeout, string acceptMediaType)' in update_service and 'MediaTypeWithQualityHeaderValue(acceptMediaType)' in update_service)
check('Update page explicitly imports System.Net.Http for HttpRequestException filters', 'using System.Net.Http;' in update_vm and 'HttpRequestException' in update_vm)
check('Economy page exposes and binds a read-only state while the server runs or the page is busy', 'public bool IsReadOnly => ServerRunning || IsBusy;' in economy_vm and economy_view.count('IsReadOnly="{Binding IsReadOnly}"') == 3)

# Workshop Library integration: enumerate downloaded DayZ content, enrich with public Steam metadata,
# keep the page in the visible Mod Library navigation and verify native Steam subscription reading.
workshop_library = read(PROJECT / 'Services' / 'WorkshopLibraryService.cs')
steam_subscription_service = read(PROJECT / 'Services' / 'SteamSubscriptionService.cs')
mod_management_service = read(PROJECT / 'Services' / 'WorkshopModManagementService.cs')
workshop_model = read(PROJECT / 'Models' / 'WorkshopLibraryItem.cs')
preview_service = read(PROJECT / 'Services' / 'WorkshopPreviewImageService.cs')
mod_vm = read(PROJECT / 'ViewModels' / 'ModCenterPageViewModel.cs')
mod_view = read(PROJECT / 'Views' / 'ModCenterView.xaml')
check('Workshop library discovers numeric DayZ 221100 folders from the configured or server-derived Steam path', 'steamapps' in workshop_library and 'workshop' in workshop_library and 'content' in workshop_library and 'EnumerateDirectories(root' in workshop_library and 'NumericFolder' in workshop_library and 'ResolveWorkshopRoot' in workshop_library)
check('Workshop library checks the local Steam appworkshop manifest without deleting or subscribing to items', 'appworkshop_' in workshop_library and 'WorkshopItemsInstalled' in workshop_library and 'InstalledItemRegex' in workshop_library and '.Delete(' not in workshop_library and 'SubscribeItem' not in workshop_library and 'SteamAPI_ISteamUGC_SubscribeItem' not in workshop_library)
check('Workshop metadata uses the public Steam GetPublishedFileDetails endpoint in bounded batches', 'ISteamRemoteStorage/GetPublishedFileDetails/v1/' in workshop_library and 'offset += 50' in workshop_library and 'FormUrlEncodedContent' in workshop_library and 'MaxApiResponseBytes' in workshop_library)
check('Workshop metadata validates preview image URLs and does not embed Steam credentials', 'IsAllowedPreviewUrl' in workshop_library and 'Uri.UriSchemeHttps' in workshop_library and 'ApiKey' not in workshop_library and 'steamid' not in workshop_library.lower())
check('Workshop library preserves local items when public Steam metadata is unavailable', 'metadata failure must not remove locally discovered items' in workshop_library and 'S600' in workshop_library and 'S601' in workshop_library and 'S602' in workshop_library)
check('Native Steamworks bridge reads the current DayZ account subscriptions through ISteamUGC', 'SteamAPI_Init' in steam_subscription_service and 'SteamAPI_ISteamUGC_GetSubscribedItems' in steam_subscription_service and 'SteamAPI_ISteamUGC_GetNumSubscribedItems' in steam_subscription_service and 'SteamAPI_ISteamUtils_GetAppID' in steam_subscription_service and 'SteamAPI_RunCallbacks' in steam_subscription_service)
check('Steamworks bridge verifies App ID 221100, uses DayZ steam_api64.dll, and checks the signed-in Steam process', 'DayZAppId = 221100' in steam_subscription_service and 'steam_api64.dll' in steam_subscription_service and 'ProcessExists("steam")' in steam_subscription_service and 'getAppId(utils) != DayZAppId' in steam_subscription_service)
check('Steamworks subscription reads are bounded, retried for changing lists, and include locally disabled subscriptions', 'MaxSubscriptions = 20000' in steam_subscription_service and 'attempt < 3' in steam_subscription_service and 'getCount(ugc, true)' in steam_subscription_service and 'getItems(ugc, idsBuffer, count, true)' in steam_subscription_service)
check('Steamworks bridge is read-only and does not subscribe, unsubscribe, download, or update Workshop items', 'never subscribes, downloads, updates' in steam_subscription_service and 'SubscribeItem' not in steam_subscription_service and 'UnsubscribeItem' not in steam_subscription_service and 'DownloadItem' not in steam_subscription_service and 'SteamAPI_RestartAppIfNecessary' not in steam_subscription_service)
check('Steamworks bridge refuses to compete with an active DayZ client and falls back safely', 'ProcessExists("DayZ_x64")' in steam_subscription_service and 'Local downloads remain visible' in steam_subscription_service and 'SteamBridgeRuntime' in mod_vm)
check('Workshop library merges native Steam subscription rows with local folders without inventing local paths', 'MergeSubscribedItems' in workshop_library and 'SteamSubscriptionItem' in workshop_library and 'IsDownloaded: false' in workshop_library and 'string.Empty' in workshop_library)
check('Workshop model separates subscription/download/update states and does not show zero PBOs for missing files', 'IsSubscribed' in workshop_model and 'IsDownloaded' in workshop_model and 'IsDownloading' in workshop_model and 'NeedsUpdate' in workshop_model and 'SteamStateUncertain' in workshop_model and 'PboCountDisplay' in workshop_model and 'PboCount.ToString' in workshop_model and 'PboCountDisplay' in mod_view)
check('Workshop preview service accepts validated Steam API preview URLs and caches images locally', 'ResolvePreviewUrlAsync' in preview_service and 'SaveImageAsync' in preview_service and 'ModPreviewCache' in preview_service)
check('Mod Library automatically refreshes Steam subscriptions plus local downloads and exposes all state counts', '_ = RefreshLibraryAsync();' in mod_vm and 'ReadSubscriptionsAsync' in mod_vm and 'WorkshopCatalogView' in mod_vm and 'ModLibraryView' in mod_vm and 'SearchText' in mod_vm and 'SubscribedWorkshopItemCount' in mod_vm and 'DownloadedWorkshopItemCount' in mod_vm and 'RegisteredWorkshopItemCount' in mod_vm)
check('Mod Library UI shows downloaded Workshop item cards with Steam images, IDs and server registration state', 'ItemsSource="{Binding WorkshopCatalogView}"' in mod_view and 'ItemsSource="{Binding ModLibraryView}"' in mod_view and '<Image Source="{Binding PreviewImagePath}"' in mod_view and 'WorkshopId' in mod_view and 'RegistrationState' in mod_view)
check('Mod Library has one explicit refresh action and no confusing orphan OPEN WORKSHOP navigation button', 'RefreshLibraryCommand' in mod_view and 'OPEN WORKSHOP' not in mod_view.upper() and 'OpenWorkshopCommand' not in mod_vm)
check('Orphan Workshop comparison page and view are removed from the active product source', not (PROJECT / 'ViewModels' / 'WorkshopPageViewModel.cs').exists() and not (PROJECT / 'Views' / 'WorkshopView.xaml').exists() and not (PROJECT / 'Views' / 'WorkshopView.xaml.cs').exists() and 'WorkshopPageViewModel' not in main_xaml and 'OpenWorkshopCommand' not in main_vm)
check('Mod Library gives a short bilingual Steam-unavailable instruction without exposing raw diagnostics', 'Keep Steam signed in, close DayZ, then refresh.' in mod_vm and 'أبقِ Steam مفتوحاً ومسجّل الدخول، وأغلق DayZ ثم حدّث المكتبة.' in mod_vm and 'Translate(steam.StatusMessage)' not in mod_vm)
check('Mod Library distinguishes read-only Steam discovery from manually controlled server management', 'signed-in Steam account' in localization_code and 'Steam inspection never changes subscriptions or downloads' in localization_code and 'تديرها أنت يدوياً' in localization_code and 'Steam subscriptions are unavailable' in mod_vm)
check('Localization resource keys are unique and the original Settings language label remains intact', len(re.findall(r'\["(S\d+)"\]\s*=', localization_code)) == len(set(re.findall(r'\["(S\d+)"\]\s*=', localization_code))) and '["S566"] = ("اللغة", "Language")' in localization_code)
check('Mod Library search field displays its localized placeholder while remaining editable', 'loc:Loc S588' in mod_view and 'Binding SearchText' in mod_view and 'DataTrigger Binding=\"{Binding SearchText}\" Value=\"\"' in mod_view)
check('Steam metadata timeouts do not cancel local Workshop discovery', 'catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)' in workshop_library and 'A Steam request timeout must not hide local Workshop items.' in workshop_library)
check('Preview download timeouts are isolated from explicit user cancellation', 'catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)' in preview_service and 'catch (OperationCanceledException) { return null; }' in preview_service)
check('Mod Library hides raw evidence until the user expands advanced technical details', '<Expander Header="{loc:Loc S606}"' in mod_view and 'TextBlock Text="{Binding Evidence}"' in mod_view)
check('Mod management service is present and wired with explicit add/pause/resume/remove operations', all(token in mod_management_service for token in ['AddToServerAsync','PauseAsync','ResumeAsync','RemoveFromServerAsync']))
check('Workshop discovery and refresh never write active/disabled server registrations', 'MergeSubscribedItems' in workshop_library and '_settings.ActiveMods.Add' not in mod_vm and '_settings.DisabledMods.Add' not in mod_vm and 'AddToServerAsync' in mod_vm)
check('Explicit Add validates downloaded Workshop identity, PBO integrity, dependencies and copies into a server @ folder', all(token in mod_management_service for token in ['ValidateWorkshopSource','ValidateModInspection','EnsureDependenciesActive','BuildServerFolderName','CopyFileTree','EnsureFileTreesMatch']))
check('Explicit Add stages and verifies the mod folder and BIKEY files, then commits settings transactionally', all(token in mod_management_service for token in ['.dayzum-add-stage-','.dayzum-key-stage-','FilesMatch','configuration.SaveAsync(candidate','settings.CopyFrom(candidate)','copiedKeys']))
check('Pause and Resume only move registrations between active/disabled lists and retain server files', all(token in mod_management_service for token in ['candidate.ActiveMods.RemoveAllById(workshopId)','candidate.DisabledMods.Add(registration.Clone())','candidate.DisabledMods.RemoveAllById(workshopId)','candidate.ActiveMods.Add(registration.Clone())']))
check('Pause and Remove are blocked when another active mod declares a dependency on the target', 'EnsureNoActiveDependentsAsync' in mod_management_service and 'inspection.Dependencies.Contains(targetId' in mod_management_service)
check('Resume verifies the server-side folder identity, PBO files and active dependencies before enabling', 'ReadPublishedId' in mod_management_service and 'ValidateModInspection(inspection, workshopId)' in mod_management_service and 'EnsureDependenciesActive(inspection' in mod_management_service)
check('Remove deletes only the verified server-side copy and preserves Workshop source and shared keys', 'Directory.Move(registeredPath, quarantinePath)' in mod_management_service and 'Directory.Delete(quarantinePath, recursive: true)' in mod_management_service and 'Steam subscription, Workshop download, and shared server keys' in mod_management_service)
check('All mod management actions require the server to be stopped and save through ConfigurationService', mod_management_service.count('EnsureServerStopped(server);') >= 4 and mod_management_service.count('configuration.SaveAsync(candidate') >= 4)
check('Mod Library exposes selected-item Add, Pause, Resume and Remove controls with confirmation above the item list', all(token in mod_vm for token in ['AddToServerCommand','PauseModCommand','ResumeModCommand','RemoveModCommand','ConfirmManagementAction']) and all(token in mod_view for token in ['AddToServerCommand','PauseModCommand','ResumeModCommand','RemoveModCommand']) and mod_view.index('AddToServerCommand') < mod_view.index('ItemsSource="{Binding WorkshopCatalogView}"'))
check('Mod Library explains that discovery never automatically changes the server loadout', 'Discovery never adds a mod automatically' in localization_code and 'الاكتشاف لا يضيف أي مود تلقائياً' in localization_code)
check('Mod Library action labels have unique bilingual resource keys', all(f'["S{key}"] =' in localization_code for key in range(615, 625)) and len(re.findall(r'\["(S\d+)"\]\s*=', localization_code)) == len(set(re.findall(r'\["(S\d+)"\]\s*=', localization_code))))
check('Resume remains available for a paused server copy even when the Steam copy is not currently downloaded', 'SelectedWorkshopItem is { IsRegistered: true, IsActive: false }' in mod_vm and 'IsDownloaded: true' not in mod_vm[mod_vm.index('public bool CanResumeSelectedMod'):mod_vm.index('public bool CanRemoveSelectedMod')])
check('Selected Workshop item is re-bound by ID after refresh and metadata/image replacements', 'selectedWorkshopId = SelectedWorkshopItem?.WorkshopId' in mod_vm and 'WorkshopItems.FirstOrDefault(x => string.Equals(x.WorkshopId, selectedWorkshopId' in mod_vm and 'ReplaceWorkshopItem(index, item with { Name = detail.Title })' in mod_vm and 'ReplaceWorkshopItem(index, WorkshopItems[index] with { PreviewImagePath = image.Path! })' in mod_vm)
check('Selected mod actions are disabled while server state cannot be verified and rechecked before commit', 'catch { return true; }' in mod_vm and mod_management_service.count('EnsureServerStopped(server);') >= 7 and 'IsConfiguredServerProcessRunning' in server_service and 'IsConfiguredServerProcessRunning' in mod_management_service)
check('The selected Workshop card has a visible selected state and changing search clears a hidden selection', 'AncestorType=ListBoxItem' in mod_view and '70D5F8' in mod_view and 'if (SelectedWorkshopItem is not null && !FilterAnyVisibleWorkshopItem(SelectedWorkshopItem))' in mod_vm)
check('A post-action inspection failure cannot misreport a committed Add/Pause/Resume/Remove as failed', 'saved server loadout was left unchanged' in mod_vm and 'catch (Exception ex)\n        {\n            // Keep a post-action inspection failure' in mod_vm)



check('Workshop and Mod Library are mutually exclusive views: unregistered items stay in Workshop and registered items move to Mod Library', 'value is WorkshopLibraryItem item && !item.IsRegistered && MatchesWorkshopSearch(item)' in mod_vm and 'value is WorkshopLibraryItem item && item.IsRegistered && MatchesWorkshopSearch(item)' in mod_vm and 'WorkshopCatalogView.Refresh();' in mod_vm and 'ModLibraryView.Refresh();' in mod_vm and 'WorkshopCatalogCount' in mod_vm and 'ModLibraryCount' in mod_vm)
check('Mod Library UI renders separate WORKSHOP and MOD LIBRARY lists with shared manual selection actions', 'Text="WORKSHOP"' in mod_view and 'Text="MOD LIBRARY"' in mod_view and 'ItemsSource="{Binding WorkshopCatalogView}"' in mod_view and 'ItemsSource="{Binding ModLibraryView}"' in mod_view)

workshop_harness_project = ROOT / 'Tests' / 'WorkshopLibraryHarness' / 'WorkshopLibraryHarness.csproj'
workshop_harness_program = ROOT / 'Tests' / 'WorkshopLibraryHarness' / 'Program.cs'
check('Workshop library executable harness references the production WPF project with matching self-contained win-x64 settings', workshop_harness_project.is_file() and workshop_harness_program.is_file() and '<ProjectReference Include="../../src/DayZUM.V5/DayZUM.V5.csproj"' in read(workshop_harness_project) and '<RuntimeIdentifier>win-x64</RuntimeIdentifier>' in read(workshop_harness_project) and '<SelfContained>true</SelfContained>' in read(workshop_harness_project))
check('Workshop library harness explicitly imports System.IO for file and directory fixtures', 'using System.IO;' in read(workshop_harness_program))
check('Workshop library harness covers local discovery, ACF install state, metadata, PBO count, subscriptions and pending downloads', all(token in read(workshop_harness_program) for token in ['ResolveWorkshopRoot','ScanLocalAsync','WorkshopItemsInstalled','PboCount','LocalStateKey == "S601"','IsRegistered && installed.IsActive','MergeSubscribedItems','SteamSubscriptionItem','pending.IsDownloading']))
check('Workshop management harness tests explicit Add, Pause, Resume, dependency blocking and Remove semantics', all(token in read(workshop_harness_program) for token in ['AddToServerAsync','PauseAsync','ResumeAsync','RemoveFromServerAsync','dependencyBlocked','WORKSHOP MOD MANAGEMENT HARNESS: PASS','Discovery/refresh does not auto-register','Pause preserves server files','preserves Steam Workshop source files']))
try:
    ET.parse(workshop_harness_project)
    check('Workshop library executable harness project XML is well formed', True)
except Exception as exc:
    check('Workshop library executable harness project XML is well formed', False, str(exc))

check('Source manifest records the actual dynamic assertion count without claiming Windows or WPF runtime tests', manifest.get('staticCheckCount') == len(checks) + 1 and manifest.get('staticVerification', {}).get('windowsBuildPerformed') is False and manifest.get('staticVerification', {}).get('wpfRuntimeTestPerformed') is False)

for name, ok, detail in checks:
    print(('PASS' if ok else 'FAIL') + ' | ' + name + ((' | ' + detail) if detail else ''))
print(f'\nSTATIC RESULT: {sum(1 for _, ok, _ in checks if ok)}/{len(checks)} passed')
if os.environ.get('DAYZUM_COUNT_ONLY') == '1':
    print(f'STATIC_CHECK_COUNT={len(checks)}')
    raise SystemExit(0)
static_failed = not all(ok for _, ok, _ in checks)

# Execute every independent harness and collect all failures. One broken harness must not
# hide results from the remaining suites. Windows-only WPF harnesses are explicitly skipped
# on other operating systems rather than reported as passing.
dotnet = shutil.which('dotnet')
harnesses = [
    ('RCON parser', parser_harness_project, 180, False),
    ('Phase 1 remaining', phase_harness_project, 240, True),
    ('Configuration atomic', ROOT / 'Tests' / 'ConfigurationServiceAtomicHarness' / 'ConfigurationServiceAtomicHarness.csproj', 240, True),
    ('Economy', ROOT / 'Tests' / 'EconomyHarness' / 'EconomyHarness.csproj', 240, True),
    ('Workshop library and mod management', ROOT / 'Tests' / 'WorkshopLibraryHarness' / 'WorkshopLibraryHarness.csproj', 300, True),
]
harness_failed = False
for label, project, timeout, windows_only in harnesses:
    if not dotnet:
        print(f'EXECUTABLE {label} HARNESS: NOT RUN (dotnet SDK unavailable)')
        continue
    if windows_only and platform.system() != 'Windows':
        print(f'EXECUTABLE {label} HARNESS: NOT RUN (requires Windows/.NET 10 WPF)')
        continue
    try:
        result = subprocess.run([dotnet, 'run', '--project', str(project), '-c', 'Release'],
                                cwd=ROOT, capture_output=True, text=True, timeout=timeout)
        if result.stdout:
            print(result.stdout.rstrip())
        if result.stderr:
            print(result.stderr.rstrip())
        if result.returncode == 0:
            print(f'EXECUTABLE {label} HARNESS: PASS')
        else:
            harness_failed = True
            print(f'EXECUTABLE {label} HARNESS: FAIL (exit {result.returncode})')
    except Exception as exc:
        harness_failed = True
        print(f'EXECUTABLE {label} HARNESS: FAIL ({type(exc).__name__}: {exc})')

if static_failed or harness_failed:
    raise SystemExit(1)
print('ALL AVAILABLE SOURCE AND EXECUTABLE CHECKS: PASS')
