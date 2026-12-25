# خريطة ترحيل V4 إلى V5

**المصدر المرجعي:** `LegacyV4/DayZ_Ultimate_Manager_V4` من DEV 16.1.8.

الملفات الأساسية في المصدر:
- `DayZ_Ultimate_Manager.ps1` — واجهة WPF ومنطق التطبيق، نحو 4,800 سطر.
- `Core/DayZUM.Core.psm1` — تحليل RPT، الصيانة الآمنة، تدقيق اعتماديات المودات وتحليل التعارضات.
- `SteamWorkshopBridge.cs` — جسر Steam Workshop.
- `OpsCloneWorker.ps1` — عامل مهام العمليات الخلفية.
- ملفات التثبيت والتشغيل والتوثيق.

## الوظائف الأربع التي يجب عدم التراجع عنها

| وظيفة V4 | نقاط التنفيذ المرجعية في V4 | وجهة النقل المقصودة في V5 | الحالة |
|---|---|---|---|
| Permanent Mod Registration | `Add-SelectedWorkshopMod`, `Save-Config`, `Get-ManagedModRows` | Mod Catalog / Registration Service | مصدر V4 محفوظ؛ فحص التسجيلات المحلي فقط نُقل كبداية، ولم يكتمل تسجيل/تبني المود الدائم |
| Launcher Synchronization | `Write-ManagedLauncher`, `Get-ExistingLauncherCustomArgs`, `Resolve-ManagedModLoadOrder` | Launch Configuration Service | مصدر V4 محفوظ؛ بناء وسائط التشغيل موجود، ولم تكتمل مزامنة ملف Launcher من V4 |
| Existing Mod Detection | `Get-ManagedModRows`, `Get-ModInfo`, `Refresh-ManagedMods`, `Invoke-WorkshopServerParityCheck` | Workshop Discovery / Inventory Service | فحص التسجيلات المحلي الأساسي موجود؛ لم يكتمل اكتشاف Steam subscriptions ومطابقتها |
| Installation & Version Management | `Invoke-WorkshopModUpdateCore`, `Start-WorkshopUpdateWorker`, `Get-LiveWorkshopState`, `SteamWorkshopBridge.cs` | Workshop Install / Update Service | جسر Steam القديم محفوظ؛ التحديث والتثبيت الفعليان لم يُنقلا بعد |

## منطق إضافي مهم في V4 للنقل

- تحليل ترتيب الاعتماديات: `Get-DeclaredModDependencies`, `Resolve-ManagedModLoadOrder`.
- تدقيق أثر إزالة المودات: `Get-ManagedModDependents`, `Invoke-ModDependencyAudit`, `Get-SelectedModDependencyImpact`.
- إيقاف/استئناف المود: `Invoke-SelectedModPauseResume`, `Enable-SelectedDisabledMods`.
- مقارنة Workshop والسيرفر عبر SHA-256: `Compare-WorkshopAndServerFolder`, `Invoke-WorkshopServerParityCheck`.
- مراجعة RPT: `Invoke-LogReport` و`Invoke-DayZUMRPTAnalysis` في Core.
- تحليل التعارضات: `Invoke-DayZUMModConflictAnalysis`.
- صيانة آمنة: `Invoke-DayZUMSafeMaintenance`.
- إعدادات Profiles: `Get-ModProfileFiles`, `Save-CurrentModProfile`, `Apply-SelectedModProfile`.
- AI review وإصلاحات مقيدة: `Start-HybridAIReview`, `Get-AISafeRepairPlan`, `Invoke-AISafeAutoRepair`.
- وظائف Operations Studio: خريطة التعارضات، health prediction، update simulation، deep performance، configuration studio، time machine، support package.

## قرار الترحيل

لا يُعاد اختراع السلوك المثبت لمجرد نقله إلى C#. كل وظيفة تُوثق مدخلاتها ومخرجاتها وقيودها، ثم تُنقل إلى خدمة مستقلة، ويُكتب لها اختبار عدم تراجع قبل إيقاف مسار V4 المقابل.

الترتيب المقترح داخل المرحلة الأولى:
1. قراءة ملف الإعدادات القديم مع حفظ جميع الحقول غير المعروفة.
2. نقل نموذج المودات النشطة والموقوفة وحالتها.
3. نقل توليد وسيط `-mod` والمحافظة على الوسائط اليدوية.
4. نقل كشف العمليات ومنع النسخ المكررة.
5. إنشاء اختبارات عدم تراجع مستقلة للوظائف الأربع.

**تنبيه:** وجود هذه الوظائف في مصدر V4 لا يعني أنها أصبحت جاهزة في V5. ما لم يُنقل ويُختبر داخل V5 يظل موسوماً بأنه غير مكتمل.


## BUILD 11 UI and tool restoration note

The classic V4 top-level navigation remains: Overview, Mod Library, Workshop, AI Advisor, Operations Studio, Recovery Vault, Settings, plus About. The advanced functions are grouped within Operations Studio rather than exposed as twelve separate top-level menu entries.

Implemented in this build: local Deep Investigation, Digital Twin snapshot, static Smart Simulator, Performance/Session file timeline, Configuration audit, Automation safety review, local Knowledge notes, Mod Dependency/Conflict audit, local Workshop/server SHA-256 preview, Pre-Launch readiness checks, sanitized one-click report, and local Mod Loadout Profiles (save/apply/delete with explicit confirmation and server-stopped validation). The application window is draggable from the custom title bar, and the selected navigation/tool tile has a raised gradient/shadow treatment.

Still pending migration and not exposed as working actions: live Steam subscription/install/update workflow, automatic permanent mod registration and Launcher synchronization, scheduled background maintenance/alerts, full server cloning, external mod-intelligence database refresh, and cloud AI.


## BUILD 12 status for V4 Operations Studio functions

| V4 operation | V5 BUILD 12 mapping | Actual scope |
|---|---|---|
| Mod Conflict Map | Operations Studio → Mod Conflict Map | Local metadata/dependency/cycle audit; no runtime compatibility guarantee |
| Health Predictor | Operations Studio → Health Predictor | Fixed-penalty evidence index from configured paths, active mod folders and known RPT/LOG signatures; not an uptime probability |
| Smart Update Control / Simulate Selected Update | Operations Studio → Smart Update Control | Read-only Workshop/server SHA-256 preview; Steam download/install/update is not migrated |
| Deep Performance | Operations Studio → Performance & Sessions | Process memory/PID snapshot and local log timeline; no network/FPS average |
| Configuration Studio | Operations Studio → Configuration Studio | Read-only serverDZ.cfg and XML audit |
| Time Machine Point | Recovery Vault | Intentionally limited to one rolling previous settings file per user policy; no full server backup |
| Daily Maintenance | Operations Studio → Daily Maintenance | In-app once-daily read-only review at 03:00 while the manager is open; no run while closed |
| One-Click Support Package | Operations Studio → One-Click Support Package | Local ZIP with diagnostic report and redacted serverDZ.cfg; RPT/player logs/raw settings excluded; explicit consent |
| Server Clone | Not exposed in BUILD 12 | Not carried into the single-server workflow; old source remains archived |
| Update Mod Intelligence Database | Operations Studio → Mod Intelligence Database | Local JSON fingerprints of registered mod PBO relative paths/sizes and declared dependencies; external feed remains pending |
| Mod Loadout Profiles | Operations Studio → Mod Loadout Profiles | Local save/apply/delete with server-stopped confirmation and dependency validation |


BUILD 12 additional local parity:
- `Invoke-OpsUpdateSimulator`: selected Workshop item can now be simulated from the Workshop page using per-file SHA-256 parity. The simulation is read-only; it does not write or apply updates.
- `Update-OpsModIntelligenceDatabase`: implemented as a local JSON database of registered mod identities, declared dependencies and PBO relative-path/size SHA-256 fingerprints. This does not fetch an external intelligence feed or prove runtime compatibility.
- Live Steam scan, download/install/update, server clone and persistent daily schedule remain pending or excluded as stated above.


## BUILD 13 — Restored V4 utility scope

The classic top-level V4 menu remains compact (Overview, Mod Library, Workshop, AI Advisor, Operations Studio, Recovery Vault, Settings, with About in the footer). The fifteen practical tools are grouped inside Operations Studio. The in-app daily schedule is 03:00 and runs only while V5 remains open; it is read-only. The Support Package is a local ZIP generated only after explicit confirmation and excludes player/RPT logs and raw manager settings.

Still not a V4-complete port: the four core workflows Permanent Mod Registration, Launcher Synchronization, complete Existing Mod Detection from live Steam subscriptions, and Steam Installation & Version Management require dedicated C# migration and Windows/Steam integration tests. AI cloud provider integration remains unconfigured. Full server cloning is excluded for the single-server requirement; full server Time Machine is excluded by the one-previous-settings-version recovery policy.


## BUILD 13C — Current classic menu usefulness and 3D movement
The seven V4 menu destinations remain available with visible purpose descriptions and hover tooltips. The advanced functions remain reachable through Operations Studio rather than being removed. The selected menu is rendered as a raised face with upper/lower bevel, cyan shadow and a small perspective skew; content cards lift on hover inside a raised two-layer page stage. The borderless window now uses native caption dragging from the title bar, sidebar heading/empty background, and workspace header, while input controls are excluded.

The following four V4 workflow ports remain explicitly pending: permanent registration, Launcher synchronization, full live existing-mod/Steam subscription detection, and Steam install/update management. The V4 source is preserved as reference only; its presence in LegacyV4 does not mean the corresponding features have been migrated into V5.
