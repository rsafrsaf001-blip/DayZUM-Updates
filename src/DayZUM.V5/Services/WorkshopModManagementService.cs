using System.Security.Cryptography;
using System.Text.RegularExpressions;
using DayZUM.V5.Models;

namespace DayZUM.V5.Services;

public sealed record ModManagementResult(bool Success, string Message, string? ServerFolder = null);

/// <summary>
/// Explicit, user-initiated server mod loadout operations. Workshop discovery remains read-only;
/// this service is the only path that adds, pauses, resumes, or removes a server registration.
/// Steam subscriptions and Workshop source files are never changed.
/// </summary>
public sealed class WorkshopModManagementService
{
    private const int MaxFilesPerMod = 100_000;
    private const long MaxModBytes = 150L * 1024 * 1024 * 1024;
    private const long MaxMetadataBytes = 2L * 1024 * 1024;
    private static readonly Regex PublishedIdRegex = new("(?is)\\bpublishedid\\s*=\\s*\\\"?(\\d{6,20})", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private readonly ModInspectionService _inspection = new();

    public async Task<ModManagementResult> AddToServerAsync(
        WorkshopLibraryItem item,
        AppSettings settings,
        ConfigurationService configuration,
        ServerProcessService server,
        string workshopRoot,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(server);
        EnsureServerStopped(server);

        var candidate = settings.Clone();
        EnsureNoRegistration(candidate, item.WorkshopId);
        var source = ValidateWorkshopSource(item, workshopRoot);
        var sourceInspection = await _inspection.InspectAsync(source, item.WorkshopId, false, cancellationToken);
        ValidateModInspection(sourceInspection, item.WorkshopId);
        EnsureDependenciesActive(sourceInspection, candidate.ActiveMods, item.WorkshopId);

        var serverRoot = GetServerRoot(candidate);
        var prepared = await Task.Run(() => PrepareAdd(item, source, serverRoot, sourceInspection, cancellationToken), cancellationToken);
        var copiedKeys = new List<string>();
        var registration = new ModRegistration { Id = item.WorkshopId, Name = sourceInspection.Name, Folder = prepared.ServerFolder };
        candidate.ActiveMods.Add(registration);

        try
        {
            foreach (var key in prepared.StagedKeyFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (File.Exists(key.TargetPath))
                {
                    if (!FilesMatch(key.StagedPath, key.TargetPath))
                        throw new InvalidOperationException(UserMessage("يوجد تعارض في أحد مفاتيح التوقيع؛ لم تتم إضافة المود.", "A signing-key conflict was found. The mod was not added."));
                    File.Delete(key.StagedPath);
                    continue;
                }
                File.Move(key.StagedPath, key.TargetPath);
                copiedKeys.Add(key.TargetPath);
            }

            EnsureServerStopped(server);
            await configuration.SaveAsync(candidate, cancellationToken);
            settings.CopyFrom(candidate);
            return new(true,
                UserMessage($"تمت إضافة {sourceInspection.Name} إلى السيرفر. ملفات Workshop واشتراك Steam لم تتغير.",
                    $"{sourceInspection.Name} was added to the server. Workshop files and the Steam subscription were left unchanged."),
                prepared.ServerFolder);
        }
        catch
        {
            foreach (var keyPath in copiedKeys)
            {
                try { if (File.Exists(keyPath)) File.Delete(keyPath); } catch { }
            }
            try { if (prepared.CreatedServerFolder && Directory.Exists(prepared.ServerPath)) Directory.Delete(prepared.ServerPath, recursive: true); } catch { }
            throw;
        }
        finally
        {
            try { if (Directory.Exists(prepared.KeyStagingDirectory)) Directory.Delete(prepared.KeyStagingDirectory, recursive: true); } catch { }
            if (prepared.CreatedKeysDirectory)
            {
                try { if (Directory.Exists(prepared.KeysDirectory) && !Directory.EnumerateFileSystemEntries(prepared.KeysDirectory).Any()) Directory.Delete(prepared.KeysDirectory); } catch { }
            }
        }
    }

    public async Task<ModManagementResult> PauseAsync(
        string workshopId,
        AppSettings settings,
        ConfigurationService configuration,
        ServerProcessService server,
        CancellationToken cancellationToken = default)
    {
        EnsureServerStopped(server);
        var candidate = settings.Clone();
        var registration = FindUniqueRegistration(candidate, workshopId, out var isActive);
        if (!isActive)
            throw new InvalidOperationException(UserMessage("هذا المود متوقف مؤقتاً بالفعل.", "This mod is already paused."));

        await EnsureNoActiveDependentsAsync(candidate, workshopId, cancellationToken);
        candidate.ActiveMods.RemoveAllById(workshopId);
        candidate.DisabledMods.Add(registration.Clone());
        EnsureServerStopped(server);
        await configuration.SaveAsync(candidate, cancellationToken);
        settings.CopyFrom(candidate);
        return new(true, UserMessage("تم إيقاف المود مؤقتاً. بقيت ملفاته على السيرفر واشتراك Steam كما هو.",
            "The mod is paused. Its server files and Steam subscription remain unchanged."), registration.Folder);
    }

    public async Task<ModManagementResult> ResumeAsync(
        string workshopId,
        AppSettings settings,
        ConfigurationService configuration,
        ServerProcessService server,
        CancellationToken cancellationToken = default)
    {
        EnsureServerStopped(server);
        var candidate = settings.Clone();
        var registration = FindUniqueRegistration(candidate, workshopId, out var isActive);
        if (isActive)
            throw new InvalidOperationException(UserMessage("هذا المود نشط بالفعل.", "This mod is already active."));

        var serverRoot = GetServerRoot(candidate);
        var folderPath = ResolveRegisteredFolder(serverRoot, registration.Folder);
        if (!Directory.Exists(folderPath))
            throw new InvalidOperationException(UserMessage("ملفات المود على السيرفر غير موجودة. أعد إضافته من مكتبة Workshop.",
                "The server copy is missing. Add it again from the Workshop library."));
        ValidateNoReparsePoints(folderPath);
        var inspection = await _inspection.InspectAsync(folderPath, workshopId, false, cancellationToken);
        ValidateModInspection(inspection, workshopId);
        EnsureDependenciesActive(inspection, candidate.ActiveMods, workshopId);

        candidate.DisabledMods.RemoveAllById(workshopId);
        candidate.ActiveMods.Add(registration.Clone());
        EnsureServerStopped(server);
        await configuration.SaveAsync(candidate, cancellationToken);
        settings.CopyFrom(candidate);
        return new(true, UserMessage("تم استئناف المود وإعادته إلى قائمة تشغيل السيرفر.",
            "The mod has been resumed and returned to the server launch list."), registration.Folder);
    }

    public async Task<ModManagementResult> RemoveFromServerAsync(
        string workshopId,
        AppSettings settings,
        ConfigurationService configuration,
        ServerProcessService server,
        CancellationToken cancellationToken = default)
    {
        EnsureServerStopped(server);
        var candidate = settings.Clone();
        var registration = FindUniqueRegistration(candidate, workshopId, out _);
        await EnsureNoActiveDependentsAsync(candidate, workshopId, cancellationToken);

        var serverRoot = GetServerRoot(candidate);
        var registeredPath = ResolveRegisteredFolder(serverRoot, registration.Folder);
        var quarantinePath = Path.Combine(serverRoot, ".dayzum-remove-" + workshopId + "-" + Guid.NewGuid().ToString("N"));
        var movedFolder = false;
        if (File.Exists(registeredPath))
            throw new InvalidOperationException(UserMessage("مسار نسخة المود على السيرفر ليس مجلداً. لم تتم إزالة التسجيل أو الملف.",
                "The registered server mod path is a file, not a folder. Neither the registration nor the file was removed."));

        if (Directory.Exists(registeredPath))
        {
            ValidateNoReparsePoints(registeredPath);
            var publishedId = ReadPublishedId(registeredPath);
            if (!string.Equals(publishedId, workshopId, StringComparison.Ordinal))
                throw new InvalidOperationException(UserMessage("تعذر تأكيد هوية مجلد السيرفر؛ لم تتم إزالة أي ملف.",
                    "The server folder identity could not be verified. No files were removed."));
            if (candidate.ActiveMods.Concat(candidate.DisabledMods).Any(x =>
                    !string.Equals(x.Id, workshopId, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(x.Folder, registration.Folder, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException(UserMessage("مجلد السيرفر مرتبط بأكثر من تسجيل. لم تتم إزالته.",
                    "The server folder is referenced by more than one registration. It was not removed."));

            EnsureServerStopped(server);
            Directory.Move(registeredPath, quarantinePath);
            movedFolder = true;
        }

        candidate.ActiveMods.RemoveAllById(workshopId);
        candidate.DisabledMods.RemoveAllById(workshopId);
        try
        {
            EnsureServerStopped(server);
            await configuration.SaveAsync(candidate, cancellationToken);
            settings.CopyFrom(candidate);
        }
        catch
        {
            if (movedFolder && Directory.Exists(quarantinePath) && !Directory.Exists(registeredPath))
            {
                try { Directory.Move(quarantinePath, registeredPath); } catch { }
            }
            throw;
        }

        var cleanupSucceeded = true;
        if (movedFolder)
        {
            try { Directory.Delete(quarantinePath, recursive: true); }
            catch { cleanupSucceeded = false; }
        }

        var message = cleanupSucceeded
            ? UserMessage("تمت إزالة المود من السيرفر. اشتراك Steam ونسخة Workshop ومفاتيح السيرفر العامة لم تتغير.",
                "The mod was removed from the server. Its Steam subscription, Workshop download, and shared server keys were left unchanged.")
            : UserMessage("أزيل تسجيل المود من السيرفر، لكن تعذر تنظيف نسخة السيرفر القديمة بالكامل. لم يتم حذف نسخة Workshop أو اشتراك Steam.",
                "The mod registration was removed, but the old server copy could not be fully cleaned up. The Workshop copy and Steam subscription remain untouched.");
        return new(true, message, registration.Folder);
    }

    private static PreparedAdd PrepareAdd(
        WorkshopLibraryItem item,
        string source,
        string serverRoot,
        ModInspection sourceInspection,
        CancellationToken cancellationToken)
    {
        var sourceFiles = EnumerateSafeFiles(source, cancellationToken);
        if (sourceFiles.Count == 0)
            throw new InvalidOperationException(UserMessage("مجلد Workshop فارغ؛ لم تتم إضافة المود.", "The Workshop folder is empty. The mod was not added."));

        var destinationMatches = new List<string>();
        foreach (var directory in Directory.EnumerateDirectories(serverRoot, "*", SearchOption.TopDirectoryOnly))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directoryName = Path.GetFileName(directory);
            if (directoryName.StartsWith(".dayzum-", StringComparison.OrdinalIgnoreCase)) continue;
            var attributes = File.GetAttributes(directory);
            if ((attributes & FileAttributes.ReparsePoint) != 0) continue;
            var id = TryReadPublishedId(directory);
            if (string.Equals(id, item.WorkshopId, StringComparison.Ordinal)) destinationMatches.Add(directory);
        }
        if (destinationMatches.Count > 1)
            throw new InvalidOperationException(UserMessage("وجدت أكثر من نسخة من هذا المود داخل مجلد السيرفر. لم يتغير شيء.",
                "More than one server folder matches this Workshop ID. Nothing was changed."));

        var folderName = destinationMatches.Count == 1
            ? Path.GetFileName(destinationMatches[0])
            : BuildServerFolderName(sourceInspection.Name, item.WorkshopId);
        var serverPath = ResolveRegisteredFolder(serverRoot, folderName);
        if (destinationMatches.Count == 1)
        {
            ValidateNoReparsePoints(serverPath);
            var existingFiles = EnumerateSafeFiles(serverPath, cancellationToken);
            EnsureFileTreesMatch(source, sourceFiles, serverPath, existingFiles, cancellationToken);
        }
        else
        {
            if (File.Exists(serverPath) || Directory.Exists(serverPath))
                throw new InvalidOperationException(UserMessage("يوجد مجلد بنفس اسم المود لكن هويته غير مؤكدة. لن يتم استبداله.",
                    "A folder with the target name already exists but its identity is unverified. It will not be overwritten."));
        }

        var keysDirectory = Path.Combine(serverRoot, "keys");
        var createdKeysDirectory = false;
        if (Directory.Exists(keysDirectory)) ValidateNoReparsePoints(keysDirectory);
        var keyFiles = sourceFiles.Where(x => string.Equals(Path.GetExtension(x), ".bikey", StringComparison.OrdinalIgnoreCase)).ToArray();
        foreach (var keyFile in keyFiles)
        {
            var target = Path.Combine(keysDirectory, Path.GetFileName(keyFile));
            if (File.Exists(target) && !FilesMatch(keyFile, target))
                throw new InvalidOperationException(UserMessage("يوجد تعارض في مفتاح توقيع داخل السيرفر. لم تتم إضافة المود.",
                    "A signing key with the same name but different contents already exists on the server. The mod was not added."));
        }

        var keyStaging = Path.Combine(serverRoot, ".dayzum-key-stage-" + Guid.NewGuid().ToString("N"));
        var createdServerFolder = false;
        Directory.CreateDirectory(keyStaging);
        try
        {
            foreach (var keyFile in keyFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var fileName = Path.GetFileName(keyFile);
                var target = Path.Combine(keysDirectory, fileName);
                if (File.Exists(target)) continue;
                var stagedKey = Path.Combine(keyStaging, fileName);
                if (File.Exists(stagedKey))
                {
                    if (!FilesMatch(keyFile, stagedKey))
                        throw new InvalidOperationException(UserMessage("يحتوي المود على مفتاحين بالاسم نفسه ومحتوى مختلف. لم تتم إضافته.",
                            "The mod contains different signing keys with the same filename. It was not added."));
                    continue;
                }
                File.Copy(keyFile, stagedKey, overwrite: false);
            }

            if (destinationMatches.Count == 0)
            {
                var staging = Path.Combine(serverRoot, ".dayzum-add-stage-" + item.WorkshopId + "-" + Guid.NewGuid().ToString("N"));
                try
                {
                    CopyFileTree(source, sourceFiles, staging, cancellationToken);
                    var stagedInspection = new ModInspectionService().InspectAsync(staging, item.WorkshopId, false, cancellationToken).GetAwaiter().GetResult();
                    ValidateModInspection(stagedInspection, item.WorkshopId);
                    var stagedFiles = EnumerateSafeFiles(staging, cancellationToken);
                    EnsureFileTreesMatch(source, sourceFiles, staging, stagedFiles, cancellationToken);
                    Directory.Move(staging, serverPath);
                    createdServerFolder = true;
                }
                catch
                {
                    try { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); } catch { }
                    throw;
                }
            }

            if (keyFiles.Length > 0 && !Directory.Exists(keysDirectory))
            {
                Directory.CreateDirectory(keysDirectory);
                createdKeysDirectory = true;
            }

            var stagedKeys = Directory.EnumerateFiles(keyStaging, "*", SearchOption.TopDirectoryOnly)
                .Select(path => new StagedKey(path, Path.Combine(keysDirectory, Path.GetFileName(path)))).ToArray();
            return new PreparedAdd(serverPath, folderName, createdServerFolder, keysDirectory, createdKeysDirectory, keyStaging, stagedKeys);
        }
        catch
        {
            if (createdServerFolder)
            {
                try { if (Directory.Exists(serverPath)) Directory.Delete(serverPath, recursive: true); } catch { }
            }
            try { if (Directory.Exists(keyStaging)) Directory.Delete(keyStaging, recursive: true); } catch { }
            if (createdKeysDirectory)
            {
                try { if (Directory.Exists(keysDirectory) && !Directory.EnumerateFileSystemEntries(keysDirectory).Any()) Directory.Delete(keysDirectory); } catch { }
            }
            throw;
        }
    }

    private async Task EnsureNoActiveDependentsAsync(AppSettings settings, string targetId, CancellationToken cancellationToken)
    {
        var serverRoot = GetServerRoot(settings);
        foreach (var dependent in settings.ActiveMods.Where(x => !string.Equals(x.Id, targetId, StringComparison.OrdinalIgnoreCase)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!PathSafety.IsSafeRelativeFolderName(dependent.Folder))
                throw new InvalidOperationException(UserMessage("تعذر التحقق من اعتماديات أحد المودات النشطة. لم يتم تغيير القائمة.",
                    "An active mod has an unsafe folder registration. No loadout change was made."));
            var path = ResolveRegisteredFolder(serverRoot, dependent.Folder);
            if (!Directory.Exists(path))
                throw new InvalidOperationException(UserMessage("أحد المودات النشطة ملفاته مفقودة؛ تعذر التأكد من الاعتماديات. لم يتم تغيير القائمة.",
                    "An active mod folder is missing, so dependencies cannot be verified. No loadout change was made."));
            var inspection = await _inspection.InspectAsync(path, dependent.Id, true, cancellationToken);
            if (!inspection.MetadataAvailable || !string.Equals(inspection.PublishedId, dependent.Id, StringComparison.Ordinal))
                throw new InvalidOperationException(UserMessage("بيانات أحد المودات النشطة غير مكتملة؛ تعذر التأكد من الاعتماديات بأمان.",
                    "An active mod has incomplete metadata. Dependencies could not be verified safely."));
            if (inspection.Dependencies.Contains(targetId, StringComparer.OrdinalIgnoreCase))
                throw new InvalidOperationException(UserMessage(
                    $"لا يمكن إيقاف أو إزالة هذا المود حالياً؛ المود النشط {dependent.Name} يعتمد عليه. تعامل مع المود التابع أولاً.",
                    $"This mod cannot be paused or removed yet. The active mod {dependent.Name} depends on it. Resolve the dependent mod first."));
        }
    }

    private static void EnsureDependenciesActive(ModInspection inspection, IEnumerable<ModRegistration> activeMods, string workshopId)
    {
        var active = activeMods.Select(x => x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = inspection.Dependencies.Where(x => !active.Contains(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (missing.Length > 0)
            throw new InvalidOperationException(UserMessage(
                "هذا المود يعتمد على مودات غير مضافة أو متوقفة. أضف الاعتماديات المطلوبة أو استأنفها أولاً.",
                "This mod depends on mods that are missing or paused. Add or resume its dependencies first."));
    }

    private static void ValidateModInspection(ModInspection inspection, string expectedId)
    {
        if (!inspection.FolderExists || !inspection.MetadataAvailable || !string.Equals(inspection.PublishedId, expectedId, StringComparison.Ordinal))
            throw new InvalidOperationException(UserMessage("تعذر تأكيد هوية المود من ملفات Workshop. لم تتم إضافته.",
                "The Workshop files do not contain a verified matching mod identity. The mod was not added."));
        if (inspection.PboCount <= 0 || inspection.ZeroBytePbos.Count > 0)
            throw new InvalidOperationException(UserMessage("ملفات المود غير مكتملة أو تحتوي ملفات PBO فارغة. انتظر اكتمال تنزيل Steam.",
                "The mod files are incomplete or contain empty PBOs. Wait for Steam to finish downloading."));
    }

    private static string ValidateWorkshopSource(WorkshopLibraryItem item, string workshopRoot)
    {
        if (!IsWorkshopId(item.WorkshopId)) throw new InvalidOperationException(UserMessage("رقم Workshop غير صالح.", "The Workshop ID is invalid."));
        if (!item.IsDownloaded || item.IsDownloading || item.IsDownloadPending || item.NeedsUpdate)
            throw new InvalidOperationException(UserMessage("يجب اكتمال تنزيل المود وتحديثه في Steam قبل إضافته للسيرفر.",
                "The Steam download and update must finish before this mod can be added to the server."));
        if (string.IsNullOrWhiteSpace(workshopRoot) || string.IsNullOrWhiteSpace(item.FolderPath) || !Directory.Exists(item.FolderPath))
            throw new InvalidOperationException(UserMessage("ملفات المود غير موجودة محلياً. دع Steam يكمل التنزيل ثم حدّث المكتبة.",
                "The local mod files are missing. Let Steam finish downloading, then refresh the library."));

        var root = Path.GetFullPath(workshopRoot);
        var source = Path.GetFullPath(item.FolderPath);
        if (!WorkshopPathResolver.IsWithin(root, source) || !string.Equals(Path.GetDirectoryName(source), root, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(Path.GetFileName(source), item.WorkshopId, StringComparison.Ordinal))
            throw new InvalidOperationException(UserMessage("مسار المود لا يطابق مجلد Workshop المتوقع. لم تتم قراءة الملفات.",
                "The mod path does not match the expected Workshop folder. No files were read."));
        ValidateNoReparsePoints(source);
        return source;
    }

    private static string GetServerRoot(AppSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.ServerExecutablePath) || !File.Exists(settings.ServerExecutablePath))
            throw new InvalidOperationException(UserMessage("حدد مسار DayZServer_x64.exe الصحيح في الإعدادات أولاً.",
                "Set a valid DayZServer_x64.exe path in Settings first."));
        var root = Path.GetDirectoryName(Path.GetFullPath(settings.ServerExecutablePath));
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            throw new InvalidOperationException(UserMessage("مجلد السيرفر غير موجود.", "The server folder does not exist."));
        return Path.GetFullPath(root);
    }

    private static string ResolveRegisteredFolder(string serverRoot, string folder)
    {
        if (!PathSafety.IsSafeRelativeFolderName(folder))
            throw new InvalidOperationException(UserMessage("اسم مجلد المود المسجل غير آمن. لم يتم إجراء أي تغيير.",
                "The registered mod folder name is unsafe. No changes were made."));
        var path = Path.GetFullPath(Path.Combine(serverRoot, folder));
        if (!WorkshopPathResolver.IsWithin(serverRoot, path) || !string.Equals(Path.GetDirectoryName(path), serverRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(UserMessage("مسار مجلد المود خارج مجلد السيرفر. تم منع العملية.",
                "The mod folder path is outside the server directory. The operation was blocked."));
        return path;
    }

    private static ModRegistration FindUniqueRegistration(AppSettings settings, string workshopId, out bool isActive)
    {
        if (!IsWorkshopId(workshopId)) throw new InvalidOperationException(UserMessage("رقم Workshop غير صالح.", "The Workshop ID is invalid."));
        var active = settings.ActiveMods.Where(x => string.Equals(x.Id, workshopId, StringComparison.OrdinalIgnoreCase)).ToArray();
        var paused = settings.DisabledMods.Where(x => string.Equals(x.Id, workshopId, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (active.Length + paused.Length != 1)
            throw new InvalidOperationException(UserMessage("لم يتم العثور على تسجيل واحد واضح لهذا المود. حدّث مكتبة المودات وافحص التسجيلات.",
                "A single, unambiguous registration was not found. Refresh the mod library and inspect registrations."));
        isActive = active.Length == 1;
        return (isActive ? active[0] : paused[0]).Clone();
    }

    private static void EnsureNoRegistration(AppSettings settings, string workshopId)
    {
        if (!IsWorkshopId(workshopId)) throw new InvalidOperationException(UserMessage("رقم Workshop غير صالح.", "The Workshop ID is invalid."));
        if (settings.ActiveMods.Concat(settings.DisabledMods).Any(x => string.Equals(x.Id, workshopId, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException(UserMessage("هذا المود مسجل بالفعل على السيرفر. استخدم استئناف إذا كان متوقفاً مؤقتاً.",
                "This mod is already registered on the server. Use Resume if it is paused."));
    }

    private static void EnsureServerStopped(ServerProcessService server)
    {
        if (server.IsConfiguredServerProcessRunning())
            throw new InvalidOperationException(UserMessage("أوقف السيرفر بشكل طبيعي قبل تغيير قائمة المودات.",
                "Stop the server normally before changing its mod loadout."));
    }

    private static string BuildServerFolderName(string name, string id)
    {
        var safe = Regex.Replace(name ?? string.Empty, "[^A-Za-z0-9]+", "_").Trim('_');
        if (string.IsNullOrWhiteSpace(safe)) safe = "WorkshopMod";
        if (safe.Length > 40) safe = safe[..40].Trim('_');
        return "@" + safe + "_" + id;
    }

    private static List<string> EnumerateSafeFiles(string root, CancellationToken cancellationToken)
    {
        var fullRoot = Path.GetFullPath(root);
        if ((File.GetAttributes(fullRoot) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException(UserMessage("مجلد المود يستخدم رابط نظام ملفات غير مسموح.", "The mod folder is a filesystem link."));
        var files = new List<string>();
        var pending = new Stack<string>();
        pending.Push(fullRoot);
        long totalBytes = 0;
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = pending.Pop();
            foreach (var directory in Directory.EnumerateDirectories(current, "*", SearchOption.TopDirectoryOnly))
            {
                var fullDirectory = Path.GetFullPath(directory);
                if (!WorkshopPathResolver.IsWithin(fullRoot, fullDirectory)) throw new InvalidOperationException("A mod folder contains an unsafe directory path.");
                if ((File.GetAttributes(fullDirectory) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException(UserMessage("يحتوي المود على رابط نظام ملفات غير آمن. لم تتم إضافته.", "The mod contains an unsafe filesystem link. It was not added."));
                pending.Push(fullDirectory);
            }
            foreach (var file in Directory.EnumerateFiles(current, "*", SearchOption.TopDirectoryOnly))
            {
                var fullFile = Path.GetFullPath(file);
                if (!WorkshopPathResolver.IsWithin(fullRoot, fullFile)) throw new InvalidOperationException("A mod file resolves outside its source folder.");
                if ((File.GetAttributes(fullFile) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException(UserMessage("يحتوي المود على رابط ملف غير آمن. لم تتم إضافته.", "The mod contains an unsafe file link. It was not added."));
                totalBytes = checked(totalBytes + new FileInfo(fullFile).Length);
                if (totalBytes > MaxModBytes || files.Count >= MaxFilesPerMod)
                    throw new InvalidOperationException(UserMessage("حجم أو عدد ملفات المود تجاوز حد الأمان. لم تتم إضافته.", "The mod exceeds the safe file-count or size limit. It was not added."));
                files.Add(fullFile);
            }
        }
        return files.OrderBy(x => Path.GetRelativePath(fullRoot, x), StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void CopyFileTree(string source, IReadOnlyList<string> sourceFiles, string staging, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(staging);
        foreach (var sourceFile in sourceFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(source, sourceFile);
            var target = Path.GetFullPath(Path.Combine(staging, relative));
            if (!WorkshopPathResolver.IsWithin(staging, target)) throw new InvalidOperationException("A mod file path escaped the staging folder.");
            var parent = Path.GetDirectoryName(target) ?? throw new IOException("A mod file has no destination folder.");
            Directory.CreateDirectory(parent);
            File.Copy(sourceFile, target, overwrite: false);
            File.SetLastWriteTimeUtc(target, File.GetLastWriteTimeUtc(sourceFile));
        }
    }

    private static void EnsureFileTreesMatch(string sourceRoot, IReadOnlyList<string> sourceFiles,
        string targetRoot, IReadOnlyList<string> targetFiles, CancellationToken cancellationToken)
    {
        if (sourceFiles.Count != targetFiles.Count)
            throw new InvalidOperationException(UserMessage("لم تتطابق قائمة ملفات نسخة السيرفر مع Workshop. لم تتم إضافة المود.",
                "The server copy file list did not match the Workshop source. The mod was not added."));
        var targetMap = targetFiles.ToDictionary(x => Path.GetRelativePath(targetRoot, x), StringComparer.OrdinalIgnoreCase);
        foreach (var sourceFile in sourceFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(sourceRoot, sourceFile);
            if (!targetMap.TryGetValue(relative, out var targetFile) || !FilesMatch(sourceFile, targetFile))
                throw new InvalidOperationException(UserMessage("فشل التحقق من تطابق ملفات المود. لم تتم إضافة المود.",
                    "The mod file integrity check failed. The mod was not added."));
        }
    }

    private static bool FilesMatch(string left, string right)
    {
        if (!File.Exists(left) || !File.Exists(right)) return false;
        var leftInfo = new FileInfo(left);
        var rightInfo = new FileInfo(right);
        if (leftInfo.Length != rightInfo.Length) return false;
        using var leftStream = new FileStream(left, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.SequentialScan);
        using var rightStream = new FileStream(right, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.SequentialScan);
        var leftHash = SHA256.HashData(leftStream);
        var rightHash = SHA256.HashData(rightStream);
        return CryptographicOperations.FixedTimeEquals(leftHash, rightHash);
    }

    private static string? TryReadPublishedId(string directory)
    {
        try { return ReadPublishedId(directory); }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        catch (InvalidDataException) { return null; }
    }

    private static string ReadPublishedId(string directory)
    {
        var metadata = Path.Combine(directory, "meta.cpp");
        if (!File.Exists(metadata)) return string.Empty;
        var info = new FileInfo(metadata);
        if (info.Length > MaxMetadataBytes) throw new InvalidDataException("Mod metadata exceeds the safe size limit.");
        var text = File.ReadAllText(metadata);
        var match = PublishedIdRegex.Match(text);
        return match.Success ? match.Groups[1].Value : string.Empty;
    }

    private static void ValidateNoReparsePoints(string root)
    {
        var fullRoot = Path.GetFullPath(root);
        if (!Directory.Exists(fullRoot)) return;
        if ((File.GetAttributes(fullRoot) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException(UserMessage("مجلد المود يستخدم رابط نظام ملفات غير مسموح. تم منع العملية.", "The mod folder is a filesystem link. The operation was blocked."));
        var pending = new Stack<string>();
        pending.Push(fullRoot);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            foreach (var entry in Directory.EnumerateFileSystemEntries(current, "*", SearchOption.TopDirectoryOnly))
            {
                if ((File.GetAttributes(entry) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException(UserMessage("تحتوي ملفات المود على روابط نظام ملفات غير مسموحة. تم منع العملية.", "The mod contains filesystem links. The operation was blocked."));
                if (Directory.Exists(entry)) pending.Push(entry);
            }
        }
    }

    private static bool IsWorkshopId(string? id) => !string.IsNullOrWhiteSpace(id) && id.Length is >= 6 and <= 20 && id.All(char.IsAsciiDigit);
    private static string UserMessage(string arabic, string english) => DayZUM.V5.Localization.LocalizationManager.Instance.IsEnglish ? english : arabic;

    private sealed record StagedKey(string StagedPath, string TargetPath);
    private sealed record PreparedAdd(string ServerPath, string ServerFolder, bool CreatedServerFolder,
        string KeysDirectory, bool CreatedKeysDirectory, string KeyStagingDirectory, IReadOnlyList<StagedKey> StagedKeyFiles);
}

internal static class ModRegistrationCollectionExtensions
{
    public static void RemoveAllById(this System.Collections.ObjectModel.ObservableCollection<ModRegistration> collection, string id)
    {
        for (var index = collection.Count - 1; index >= 0; index--)
            if (string.Equals(collection[index].Id, id, StringComparison.OrdinalIgnoreCase))
                collection.RemoveAt(index);
    }
}
