#requires -Version 5.1
# DayZ Ultimate Manager V4 - consolidated local engine module.
# Combines Hybrid AI review, dependency intelligence and inventory conflict analysis.
Set-StrictMode -Version 2.0

# -----------------------------------------------------------------------------
# Imported from DayZUM.HybridAI.psm1
# -----------------------------------------------------------------------------
#requires -Version 5.1
# Host app discovers recent server/client RPTs plus script_*.log, CrashReporter.log and crash_*.log.
Set-StrictMode -Version 2.0

function Get-DayZUMRPTRuleSet {
    @(
        [pscustomobject]@{ Id='MISSION_SCRIPTED_VARIABLE_PERSISTENCE_CORRUPTION'; Pattern='(?i)Scripted variables corrupted upon'; Severity='BLOCKER'; Confidence=0.93; Title='Mission entity saved variables could not be restored'; Cause='The engine repeatedly reports that scripted variables on a persisted entity could not be restored. This points to a persistence/serialization compatibility problem during entity loading, but it does not identify the exact damaged file or prove storage corruption by itself.'; Impact='Mission initialization can fail while previously saved entities are being loaded, potentially terminating the server even without Workshop mods.'; Recommendation='Stop the server and make a complete offline copy of the active mission storage folder before testing. Test a duplicated server instance with a fresh test storage directory while retaining the original untouched. If the clean test works, investigate persisted entity data and mission/mod version changes. Never delete the live storage_1 automatically.'; Scope='Server mission persistence'; CandidateWorkshopId=''; CanPauseCandidate=$false },
        [pscustomobject]@{ Id='MEMORY_ALLOCATION_FAILURE'; Pattern='(?i)\bOut of memory\b|\bCannot allocate memory\b|VirtualAlloc.*failed'; Severity='BLOCKER'; Confidence=0.97; Title='Memory allocation failure'; Cause='DayZ or Windows could not allocate the memory requested by the process.'; Impact='The server or client may terminate or become unstable.'; Recommendation='Check free RAM, page-file usage and the log lines immediately before this event. Do not change page-file settings automatically.'; Scope='Server or client'; CandidateWorkshopId=''; CanPauseCandidate=$false },
        [pscustomobject]@{ Id='NATIVE_CRASH_FAULT'; Pattern='(?i)Fault address:\s*[0-9A-F]{6,}|Exception code:\s*0xC0000005|Access violation'; Severity='BLOCKER'; Confidence=0.92; Title='DayZ recorded a native crash fault'; Cause='The diagnostic log records a native fault or access violation. The adjacent stack trace is needed to identify the code path.'; Impact='The DayZ client or server process may terminate immediately.'; Recommendation='Open the source log and inspect the following stack trace. Keep the matching MDMP for deeper analysis; this local text scanner cannot decode binary MDMP files.'; Scope='Native client or server crash'; CandidateWorkshopId=''; CanPauseCandidate=$false },
        [pscustomobject]@{ Id='CLIENT_DATA_VERIFICATION_KICK'; Pattern='(?i)Warning\s*\(0x00040073\)|Data verification error|Client is missing a mod which is on the server'; Severity='WARNING'; Confidence=0.99; Title='Client was kicked during mod data verification'; Cause='The client reports that a mod or one of its PBO files required by the server was not present in the loaded client mod set.'; Impact='The player can reach the loading screen and then be kicked before entering the world.'; Recommendation='In DayZ Launcher use SETUP DLCs AND MODS AND JOIN. Confirm Steam Workshop has finished downloading and compare the exact mod version and PBO on client and server. A file existing on disk does not prove the launcher loaded that same copy.'; Scope='Client/server mod parity'; CandidateWorkshopId=''; CanPauseCandidate=$false },
        [pscustomobject]@{ Id='MISSING_PBO'; Pattern='(?i)Missing PBO[^\r\n]*\((?<path>[^)]+\.pbo)\)'; Severity='WARNING'; Confidence=0.99; Title='Required mod file is missing on the client'; Cause='The server requested a PBO file that the client did not verify in the loaded mod set.'; Impact='DayZ may kick the player during data verification before joining the server.'; Recommendation='Check that the same Workshop item is installed and loaded on client and server. Close DayZ, let Steam finish the Workshop download, then use the launcher option to set up DLCs and mods and join. Do not copy a random PBO from another source.'; Scope='Client / server mod parity'; CandidateWorkshopId=''; CanPauseCandidate=$false },
        [pscustomobject]@{ Id='MISSING_REQUIRED_ADDON'; Pattern='(?i)Addon\s+[\x27\"](?<addon>[^\x27\"]+)[\x27\"]\s+requires addon\s+[\x27\"](?<required>[^\x27\"]+)[\x27\"]'; Severity='WARNING'; Confidence=0.99; Title='A required addon dependency is missing'; Cause='The log identifies a specific addon dependency, but does not by itself identify the Workshop item that provides it.'; Impact='The dependent addon may fail to load or may be rejected during client/server startup.'; Recommendation='Use the required addon class name and the dependent addon context to identify the provider from verified mod metadata and load order. Do not guess a Workshop ID or pause/delete a mod from this line alone.'; Scope='Client and server loadout'; CandidateWorkshopId=''; CandidateModName=''; CanPauseCandidate=$false },
        [pscustomobject]@{ Id='UNSUPPORTED_ANIMATION_GRAPH'; Pattern='(?i)Potentially unsupported modded animation graph/instance.*?(?<path>CAO[/\\]anims[/\\][^\s]+\.agr)'; Severity='WARNING'; Confidence=0.91; Title='An animation graph may not be compatible'; Cause='Expansion AI logged an unsupported custom animation graph, with a path that points to Combat Animations Overhaul.'; Impact='AI characters may get stuck in poses or behave incorrectly. This warning alone does not prove it caused a crash.'; Recommendation='Check that Combat Animations Overhaul and Expansion AI are updated for the same DayZ build. Test with the animation mod paused on both client and server before considering removal.'; Scope='Client and server animation compatibility'; CandidateWorkshopId='3852633914'; CanPauseCandidate=$false },
        [pscustomobject]@{ Id='SCRIPT_ERROR'; Pattern='(?i)\bScript Error\b|\bError in (?:expression|script)\b'; Severity='WARNING'; Confidence=0.86; Title='A game script reported an error'; Cause='The log records a script execution error.'; Impact='A feature, mission or mod script may not behave as intended; repeated errors can affect stability.'; Recommendation='Select the finding and inspect the source file and surrounding stack trace. Attribute it to a mod only when the stack trace names that mod.'; Scope='Server or client'; CandidateWorkshopId=''; CanPauseCandidate=$false },
        [pscustomobject]@{ Id='MISSING_CONFIG_ENTRY'; Pattern='(?i)\bNo entry\s+[\x27\"]|\bMissing configuration entry\b'; Severity='WARNING'; Confidence=0.79; Title='Missing configuration entries (grouped)'; Cause='The engine repeatedly tried to read configuration properties that were not present.'; Impact='One configuration or version mismatch may generate many messages; this grouped result avoids presenting each line as a separate broken mod.'; Recommendation='Review the exact missing entry and nearby config context. Do not generate or overwrite config values automatically.'; Scope='Server or client'; CandidateWorkshopId=''; CanPauseCandidate=$false },
        [pscustomobject]@{ Id='FILE_OPEN_FAILURE'; Pattern='(?i)\bCannot open file\b|\bFailed to open file\b'; Severity='WARNING'; Confidence=0.82; Title='A required file could not be opened'; Cause='The engine attempted to access a file that was missing, inaccessible or referenced using an incorrect path.'; Impact='The affected resource or the feature that needs it may fail to load.'; Recommendation='Verify the exact path, file existence and permissions. If it belongs to a Workshop mod, use Steam to verify/update that item rather than downloading an isolated file.'; Scope='Server or client'; CandidateWorkshopId=''; CanPauseCandidate=$false },
        [pscustomobject]@{ Id='RESOURCE_LOAD_FAILURE'; Pattern='(?i)\bFailed to load\b|\bCannot load\b'; Severity='WARNING'; Confidence=0.76; Title='A game resource failed to load'; Cause='The engine logged a resource-loading failure.'; Impact='The affected resource or dependent feature may not load.'; Recommendation='Inspect the named resource and adjacent lines. This signal alone does not identify a responsible mod.'; Scope='Server or client'; CandidateWorkshopId=''; CanPauseCandidate=$false },
        [pscustomobject]@{ Id='ADDON_CONFLICT_SIGNAL'; Pattern='(?i)\bConflicting addon\b|\bAddon\b.*\balready exists\b'; Severity='WARNING'; Confidence=0.74; Title='Two addon definitions may conflict'; Cause='The log contains an explicit addon-conflict phrase.'; Impact='Addon definitions may collide or be duplicated.'; Recommendation='Compare the named addon and loaded mod list. Do not disable or remove a mod based on this phrase alone.'; Scope='Server or client'; CandidateWorkshopId=''; CanPauseCandidate=$false },
        [pscustomobject]@{ Id='BATTLEYE_SIGNAL'; Pattern='(?i)\bBattlEye\b.*\b(kick|blocked|failed|timeout)\b'; Severity='INFO'; Confidence=0.72; Title='BattlEye reported a connection or restriction event'; Cause='The log contains a BattlEye-related event.'; Impact='A client connection may be affected. This is not by itself evidence of a server crash.'; Recommendation='Compare the BattlEye log and event timestamp before changing server or client settings.'; Scope='Client connection'; CandidateWorkshopId=''; CanPauseCandidate=$false }
    )
}

function New-DayZUMFinding {
    param(
        [string]$RuleId,[string]$Severity,[double]$Confidence,[string]$Title,[string]$Cause,[string]$Impact,
        [string]$Recommendation,[string]$File,[int]$LineNumber,[string]$Evidence,[string]$Scope,
        [string]$CandidateWorkshopId='', [string]$CandidateModName='', [bool]$CanPauseCandidate=$false,
        [string]$EvidencePath='', [string]$RequiredAddon='', [string]$DependentAddon='', [int]$LastLineNumber=0
    )
    [pscustomobject]@{
        RuleId=$RuleId; Severity=$Severity; Confidence=$Confidence; Title=$Title; Cause=$Cause; Impact=$Impact
        Recommendation=$Recommendation; File=$File; LineNumber=$LineNumber; Evidence=$Evidence; Scope=$Scope
        CandidateWorkshopId=$CandidateWorkshopId; CandidateModName=$CandidateModName; CanPauseCandidate=$CanPauseCandidate
        EvidencePath=$EvidencePath; RequiredAddon=$RequiredAddon; DependentAddon=$DependentAddon; Occurrences=1; UniqueEvidenceCount=1; EvidenceSamples=@($Evidence); LastLineNumber=$(if ($LastLineNumber -gt 0) {$LastLineNumber} else {$LineNumber})
        Attribution='Evidence-linked lead. A stack trace identifies the crash site, not necessarily a unique root cause.'
        AutoAction='No destructive or loadout change is performed automatically. The user must approve a proposed pause.'
    }
}

function Invoke-DayZUMRPTAnalysis {
    [CmdletBinding()]
    param(
        [string[]]$Paths = @(),
        [Parameter(Mandatory=$true)][string]$OutputDirectory,
        [ValidateRange(1,30)][int]$MaxFiles = 12,
        [ValidateRange(1,1000)][int]$MaxFindings = 240,
        [ValidateRange(1,512)][int]$MaxFileSizeMB = 64
    )

    if (-not (Test-Path -LiteralPath $OutputDirectory -PathType Container)) { New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null }
    $rules = @(Get-DayZUMRPTRuleSet)
    $rawFindings = [System.Collections.Generic.List[object]]::new()
    $readFiles = [System.Collections.Generic.List[string]]::new()
    $skippedFiles = [System.Collections.Generic.List[object]]::new()
    $allowedExtensions = @('.rpt','.log','.txt')
    $fileList = @($Paths | Where-Object { -not [string]::IsNullOrWhiteSpace($_) -and $allowedExtensions -contains [IO.Path]::GetExtension([string]$_).ToLowerInvariant() -and (Test-Path -LiteralPath $_ -PathType Leaf) } | ForEach-Object { Get-Item -LiteralPath $_ -ErrorAction Stop } | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First $MaxFiles)
    $maxFileBytes = [long]$MaxFileSizeMB * 1MB

    foreach ($file in $fileList) {
        if ([long]$file.Length -gt $maxFileBytes) {
            $skippedFiles.Add([pscustomobject]@{ File=[string]$file.FullName; SizeBytes=[long]$file.Length; Reason=('File exceeds the configured ' + $MaxFileSizeMB + ' MB analysis limit.') })
            continue
        }
        $readFiles.Add([string]$file.FullName)
        $stream = $null; $reader = $null
        $lines = [System.Collections.Generic.List[string]]::new()
        try {
            $snapshotLength = [long]$file.Length
            $stream = [IO.File]::Open($file.FullName,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::ReadWrite)
            $reader = New-Object System.IO.StreamReader($stream,[Text.Encoding]::Default,$true)
            while (-not $reader.EndOfStream) {
                $line = $reader.ReadLine()
                if ($line.Length -gt 8000) { $line = $line.Substring(0,8000) + ' [line truncated]' }
                $lines.Add([string]$line)
            }
        } catch {
            $skippedFiles.Add([pscustomobject]@{ File=[string]$file.FullName; SizeBytes=[long]$file.Length; Reason=('Read failed: ' + $_.Exception.Message) })
            continue
        } finally {
            if ($null -ne $reader) { $reader.Dispose() } elseif ($null -ne $stream) { $stream.Dispose() }
        }

        # Aggregate the persistence error once per log file with an exact count and line range.
        if ($rawFindings.Count -lt $MaxFindings) {
            $persistFirstLine = 0
            $persistLastLine = 0
            $persistCount = 0
            for ($pi=0; $pi -lt $lines.Count; $pi++) {
                if ([regex]::IsMatch([string]$lines[$pi],'(?i)Scripted variables corrupted upon')) {
                    $persistCount++
                    if ($persistFirstLine -eq 0) { $persistFirstLine = $pi + 1 }
                    $persistLastLine = $pi + 1
                }
            }
            if ($persistCount -gt 0) {
                $persistRule = @($rules | Where-Object { $_.Id -eq 'MISSION_SCRIPTED_VARIABLE_PERSISTENCE_CORRUPTION' } | Select-Object -First 1)[0]
                $persistEvidence = [string]$lines[$persistFirstLine-1]
                $persistFinding = New-DayZUMFinding -RuleId $persistRule.Id -Severity $persistRule.Severity -Confidence $persistRule.Confidence -Title $persistRule.Title -Cause $persistRule.Cause -Impact $persistRule.Impact -Recommendation $persistRule.Recommendation -File $file.FullName -LineNumber $persistFirstLine -Evidence $persistEvidence -Scope $persistRule.Scope -LastLineNumber $persistLastLine
                $persistFinding.Occurrences = $persistCount
                $persistFinding.UniqueEvidenceCount = 1
                $rawFindings.Add($persistFinding)
            }
        }


        for ($i=0; $i -lt $lines.Count -and $rawFindings.Count -lt $MaxFindings; $i++) {
            $line = [string]$lines[$i]
            if ([string]::IsNullOrWhiteSpace($line)) { continue }
            foreach ($rule in $rules) {
                # This high-volume signature is counted once per file below. Do not let
                # thousands of identical persistence lines exhaust MaxFindings.
                if ($rule.Id -eq 'MISSION_SCRIPTED_VARIABLE_PERSISTENCE_CORRUPTION') { continue }
                $match = [regex]::Match($line,[string]$rule.Pattern)
                if (-not $match.Success) { continue }
                $evidencePath = ''; $requiredAddon = ''; $dependentAddon = ''; $candidateName=''
                $findingTitle = [string]$rule.Title
                $findingCause = [string]$rule.Cause
                $findingRecommendation = [string]$rule.Recommendation
                $candidateWorkshopId = [string]$rule.CandidateWorkshopId
                if ($rule.PSObject.Properties.Name -contains 'CandidateModName') { $candidateName = [string]$rule.CandidateModName }
                if ($rule.Id -eq 'MISSING_PBO' -and $match.Groups['path'].Success) { $evidencePath = [string]$match.Groups['path'].Value }
                if ($rule.Id -eq 'MISSING_REQUIRED_ADDON') {
                    if ($match.Groups['required'].Success) { $requiredAddon = [string]$match.Groups['required'].Value }
                    if ($match.Groups['addon'].Success) { $dependentAddon = [string]$match.Groups['addon'].Value }
                    $candidateWorkshopId = ''
                    $candidateName = ''
                    if ($requiredAddon) {
                        $findingTitle = 'Required addon missing: ' + $requiredAddon
                        $findingCause = "Addon '$dependentAddon' declares a dependency on '$requiredAddon'. The log does not prove which Workshop item supplies that class or whether this is a load-order issue."
                        $findingRecommendation = "Inspect metadata and the active load order for the provider of '$requiredAddon'. Confirm that provider is installed and loaded before '$dependentAddon'. Do not remove or pause a mod based on this line alone."
                    }
                }
                if ($rule.Id -eq 'UNSUPPORTED_ANIMATION_GRAPH') { $candidateName = 'Combat Animations Overhaul' }
                $rawFindings.Add((New-DayZUMFinding -RuleId $rule.Id -Severity $rule.Severity -Confidence $rule.Confidence -Title $findingTitle -Cause $findingCause -Impact $rule.Impact -Recommendation $findingRecommendation -File $file.FullName -LineNumber ($i+1) -Evidence $line -Scope $rule.Scope -CandidateWorkshopId $candidateWorkshopId -CandidateModName $candidateName -CanPauseCandidate ([bool]$rule.CanPauseCandidate) -EvidencePath $evidencePath -RequiredAddon $requiredAddon -DependentAddon $dependentAddon))
                break
            }
        }

        # Multi-line crash signatures correlate class + function + source path.
        $joined = [string]::Join("`n",$lines.ToArray())
        $contextRules = @(
            [pscustomobject]@{ Id='AIRAIDS_SPAWN_CRASH'; Pattern='(?is)Class:\s*[\x27\"]AIR_Camp[\x27\"].{0,900}?Function:\s*[\x27\"]SpawnInhabitant[\x27\"].{0,3000}?AIRaids[/\\]Scripts[/\\]4_World[/\\]airaids[/\\]server[/\\]air_camps\.c'; Severity='BLOCKER'; Confidence=0.94; Title='Server crash occurred inside AI Raids camp spawning'; Cause='The crash stack identifies AIR_Camp.SpawnInhabitant in the AIRaids server script.'; Impact='AI Raids camp inhabitants were being spawned when the server crashed.'; Recommendation='Keep AI Raids & AI Camps paused while testing. Update it from its official Workshop page if an update is available, then test with a backup. The stack identifies the crash site but cannot rule out an interaction with another AI or framework mod.'; IdMod='3582501680'; ModName='AI Raids & AI Camps' },
            [pscustomobject]@{ Id='NPCCOMMUNITIES_SPAWN_CRASH'; Pattern='(?is)Class:\s*[\x27\"]NPCC_Manager[\x27\"].{0,900}?Function:\s*[\x27\"]SpawnNPC[\x27\"].{0,3000}?NPCComunidades_Server'; Severity='BLOCKER'; Confidence=0.94; Title='Server crash occurred while NPC Communities spawned an NPC'; Cause='The crash stack identifies NPCC_Manager.SpawnNPC in NPCComunidades_Server.'; Impact='The server crashed while the NPC Communities population system was creating an NPC.'; Recommendation='Keep NPC Communities paused while testing. Check its update and configuration, then compare a test run with the mod disabled. This identifies the crash site, not proof that no other mod interaction contributed.'; IdMod='3840689441'; ModName='NPC Communities' },
            [pscustomobject]@{ Id='CLIENT_INTRO_SCENE_CRASH'; Pattern='(?is)Class:\s*[\x27\"]IntroSceneCharacter[\x27\"].{0,900}?Function:\s*[\x27\"]CharacterLoad[\x27\"].{0,2500}?dayzintroscene\.c'; Severity='BLOCKER'; Confidence=0.91; Title='DayZ client crashed while loading the intro character'; Cause='The client crash stack points to IntroSceneCharacter.CharacterLoad during main-menu intro scene creation.'; Impact='The client may close before joining a server, even when the server itself remains online.'; Recommendation='Test the client with optional animation and character-appearance mods disabled on the client only, then restore them one at a time. Preserve the crash RPT and MDMP. This stack does not name a single responsible mod.'; IdMod=''; ModName='' }
        )
        $specificCrashFound = $false
        foreach ($contextRule in $contextRules) {
            $contextMatch = [regex]::Match($joined,[string]$contextRule.Pattern)
            if ($contextMatch.Success -and $rawFindings.Count -lt $MaxFindings) {
                $specificCrashFound = $true
                $lineNo = 1 + ([regex]::Matches($joined.Substring(0,$contextMatch.Index),"`n")).Count
                $evidence = $contextMatch.Value
                if ($evidence.Length -gt 1800) { $evidence = $evidence.Substring(0,1800) + ' [stack excerpt truncated]' }
                $rawFindings.Add((New-DayZUMFinding -RuleId $contextRule.Id -Severity $contextRule.Severity -Confidence $contextRule.Confidence -Title $contextRule.Title -Cause $contextRule.Cause -Impact $contextRule.Impact -Recommendation $contextRule.Recommendation -File $file.FullName -LineNumber $lineNo -Evidence $evidence -Scope 'Crash stack trace' -CandidateWorkshopId $contextRule.IdMod -CandidateModName $contextRule.ModName -CanPauseCandidate ([bool](-not [string]::IsNullOrWhiteSpace([string]$contextRule.IdMod)))))
            }
        }
        if ($specificCrashFound) {
            $keptFindings = @($rawFindings.ToArray() | Where-Object { -not ([string]::Equals([string]$_.File,[string]$file.FullName,[StringComparison]::OrdinalIgnoreCase) -and $_.RuleId -eq 'NATIVE_CRASH_FAULT') })
            $rawFindings.Clear()
            foreach ($keptFinding in $keptFindings) { $rawFindings.Add($keptFinding) }
        }
    }

    # Collapse identical repeated log lines so one repeated warning does not flood the UI.
    $findings = [System.Collections.Generic.List[object]]::new()
    $indexByKey = @{}
    foreach ($finding in $rawFindings) {
        $normalized = ([string]$finding.Evidence -replace '^\s*\d{1,2}:\d{2}:\d{2}(?:[.,]\d+)?\s+(?:SCRIPT\s+[^:]+:\s*)?','' -replace '\s+',' ').Trim().ToLowerInvariant()
        if ($finding.RuleId -eq 'MISSING_CONFIG_ENTRY') { $key = ([string]$finding.RuleId + '|' + [string]$finding.File) }
        else { $key = ([string]$finding.RuleId + '|' + [string]$finding.File + '|' + $normalized) }
        if ($indexByKey.ContainsKey($key)) {
            $existing = $findings[[int]$indexByKey[$key]]
            $existing.Occurrences = [int]$existing.Occurrences + 1
            $sampleExists = @($existing.EvidenceSamples | Where-Object { [string]$_ -eq [string]$finding.Evidence }).Count -gt 0
            if (-not $sampleExists) {
                $existing.UniqueEvidenceCount = [int]$existing.UniqueEvidenceCount + 1
                if (@($existing.EvidenceSamples).Count -lt 8) { $existing.EvidenceSamples = @($existing.EvidenceSamples) + @([string]$finding.Evidence) }
            }
            if ([int]$finding.LineNumber -gt [int]$existing.LastLineNumber) { $existing.LastLineNumber = [int]$finding.LineNumber }
        } else {
            if (-not ($finding.PSObject.Properties.Name -contains 'LastLineNumber')) {
                $finding | Add-Member -MemberType NoteProperty -Name LastLineNumber -Value ([int]$finding.LineNumber)
            }
            $indexByKey[$key] = $findings.Count
            $findings.Add($finding)
        }
    }

    $blockers = @($findings | Where-Object { $_.Severity -eq 'BLOCKER' }).Count
    $warnings = @($findings | Where-Object { $_.Severity -eq 'WARNING' }).Count
    $infos = @($findings | Where-Object { $_.Severity -eq 'INFO' }).Count
    $stamp = Get-Date -Format 'yyyyMMdd_HHmmss_fff'
    $jsonPath = Join-Path $OutputDirectory ('HybridAI_Diagnostics_' + $stamp + '.json')
    $textPath = Join-Path $OutputDirectory ('HybridAI_Diagnostics_' + $stamp + '.txt')
    $result = [pscustomobject]@{
        Product='DayZ Ultimate Manager V4'; Engine='Local evidence and cross-line crash signature rules'
        ConfidenceMethod='Heuristic rule score; not a statistically calibrated probability.'; Created=(Get-Date).ToString('o')
        FilesScanned=@($readFiles.ToArray()); Summary=[pscustomobject]@{ Blockers=$blockers; Warnings=$warnings; Info=$infos; Findings=$findings.Count; Files=$readFiles.Count; FilesSkipped=$skippedFiles.Count; RawMatches=$rawFindings.Count }
        Findings=@($findings.ToArray()); SkippedFiles=@($skippedFiles.ToArray())
        Limitations=@(
            'The engine scans selected RPT, script log and text diagnostic files. It does not decode binary MDMP files.',
            'A stack trace identifies the code path at the crash site, not necessarily the only causal mod or interaction.',
            'Confidence values are heuristic rule scores, not statistically calibrated probabilities.',
            'Repeated identical warnings are grouped; Occurrences and LastLineNumber preserve the repetition count and range.',
            ('Files larger than ' + $MaxFileSizeMB + ' MB are skipped and listed in the report.'),
            'The analyzer never deletes mods, copies PBOs, edits server files, changes load order or alters BIKEY files.',
            'No log data is uploaded. Review and reports remain local to this computer.'
        )
        ReportJson=$jsonPath; ReportText=$textPath
    }
    $result | ConvertTo-Json -Depth 14 | Set-Content -LiteralPath $jsonPath -Encoding UTF8

    $text = [System.Collections.Generic.List[string]]::new()
    $text.Add('DAYZ ULTIMATE MANAGER V4 - LOCAL DIAGNOSTIC REPORT')
    $text.Add('Created: ' + $result.Created)
    $text.Add('Engine: ' + $result.Engine)
    $text.Add(('Files scanned: {0} | Skipped: {1} | Blockers: {2} | Warnings: {3} | Info: {4} | Raw matches grouped: {5}' -f $readFiles.Count,$skippedFiles.Count,$blockers,$warnings,$infos,$rawFindings.Count))
    foreach ($skipped in $skippedFiles) { $text.Add(('Skipped: ' + $skipped.File + ' | ' + $skipped.Reason)) }
    $text.Add('')
    if ($findings.Count -eq 0) { $text.Add('No configured diagnostic signatures matched. This does not prove the game or server is error-free.') }
    foreach ($finding in $findings) {
        $text.Add(('[' + $finding.Severity + '] ' + $finding.Title + ' | rule score ' + ([math]::Round($finding.Confidence*100)) + '% | occurrences=' + $finding.Occurrences))
        $text.Add(('File: ' + $finding.File + ' | line: ' + $finding.LineNumber + ' | last line: ' + $finding.LastLineNumber))
        $text.Add(('Evidence: ' + $finding.Evidence))
        if ([int]$finding.UniqueEvidenceCount -gt 1) { $text.Add(('Grouped unique evidence samples (' + $finding.UniqueEvidenceCount + ' unique, up to 8 shown): ' + (@($finding.EvidenceSamples) -join ' | '))) }
        $text.Add(('Cause: ' + $finding.Cause))
        $text.Add(('Impact: ' + $finding.Impact))
        $text.Add(('Next step: ' + $finding.Recommendation))
        if ($finding.CandidateWorkshopId) { $text.Add(('Candidate mod: ' + $finding.CandidateModName + ' [' + $finding.CandidateWorkshopId + ']')) }
        if ($finding.EvidencePath) { $text.Add(('Referenced file path: ' + $finding.EvidencePath)) }
        $text.Add('Attribution: ' + $finding.Attribution)
        $text.Add('')
    }
    $text.Add('SAFETY: No server or mod changes were performed by this diagnostic.')
    Set-Content -LiteralPath $textPath -Value $text.ToArray() -Encoding UTF8
    return $result
}

function Invoke-DayZUMSafeMaintenance {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory=$true)][string]$AppRoot,
        [switch]$Apply,
        [ValidateRange(1,365)][int]$MinimumAgeDays = 1
    )
    $appRootFull = [IO.Path]::GetFullPath($AppRoot).TrimEnd([char[]]@('\','/'))
    $taskRoot = Join-Path (Join-Path $appRootFull 'Data') 'BackgroundTasks'
    $outcomes = [System.Collections.Generic.List[object]]::new()
    $dataRoot = Join-Path $appRootFull 'Data'
    if (-not (Test-Path -LiteralPath $dataRoot -PathType Container) -or -not (Test-Path -LiteralPath $taskRoot -PathType Container)) { return [pscustomobject]@{ Applied=$false; Status='NothingToDo'; Items=@(); Message='No application task folder exists.' } }
    $dataItem = Get-Item -LiteralPath $dataRoot -Force
    if (($dataItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { return [pscustomobject]@{ Applied=$false; Status='Blocked'; Items=@(); Message='The application Data folder is a reparse point; maintenance was skipped.' } }
    $taskItem = Get-Item -LiteralPath $taskRoot -Force
    if (($taskItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { return [pscustomobject]@{ Applied=$false; Status='Blocked'; Items=@(); Message='The task folder is a reparse point; maintenance was skipped.' } }
    $taskLocks = @(Get-ChildItem -LiteralPath $taskRoot -File -Filter '*.lock' -Force -ErrorAction Stop)
    if ($taskLocks.Count -gt 0) {
        $lockNames = ($taskLocks | ForEach-Object { $_.Name }) -join ', '
        return [pscustomobject]@{ Applied=$false; Status='SkippedActiveTask'; Items=@(); Message=('A background task lock is present (' + $lockNames + '). No temporary files were touched; cleanup will retry after all tasks release their locks.') }
    }
    $cutoff = (Get-Date).ToUniversalTime().AddDays(-$MinimumAgeDays)
    $candidates = @(Get-ChildItem -LiteralPath $taskRoot -File -Filter '*.tmp' -ErrorAction Stop)
    foreach ($candidate in $candidates) {
        $isReparse = (($candidate.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0)
        $isOld = ($candidate.LastWriteTimeUtc -lt $cutoff)
        $isWithinRoot = $candidate.DirectoryName.Equals($taskRoot,[StringComparison]::OrdinalIgnoreCase)
        if ($isReparse -or -not $isOld -or -not $isWithinRoot) {
            $reason = if ($isReparse) { 'Reparse point skipped' } elseif (-not $isOld) { 'Younger than the safe cleanup age' } else { 'Outside the direct task folder' }
            $outcomes.Add([pscustomobject]@{ Path=$candidate.FullName; Action='Skipped'; Reason=$reason }); continue
        }
        if ($Apply) { Remove-Item -LiteralPath $candidate.FullName -Force -ErrorAction Stop; $outcomes.Add([pscustomobject]@{ Path=$candidate.FullName; Action='Removed'; Reason='App-owned temporary file older than the configured age; no task lock present.' }) }
        else { $outcomes.Add([pscustomobject]@{ Path=$candidate.FullName; Action='WouldRemove'; Reason='App-owned temporary file older than the configured age; no task lock present.' }) }
    }
    $removedCount = @($outcomes | Where-Object { $_.Action -eq 'Removed' }).Count
    $wouldRemoveCount = @($outcomes | Where-Object { $_.Action -eq 'WouldRemove' }).Count
    if ($removedCount -gt 0) { $status='Applied' } elseif (-not $Apply -and $wouldRemoveCount -gt 0) { $status='PreviewOnly' } elseif ($outcomes.Count -gt 0) { $status='SkippedItems' } else { $status='NothingToDo' }
    return [pscustomobject]@{ Applied=($removedCount -gt 0); Status=$status; Items=@($outcomes.ToArray()); Message='Maintenance is limited to old *.tmp files directly inside this application copy Data\BackgroundTasks folder.' }
}

# -----------------------------------------------------------------------------
# Imported from DayZUM.ModIntelligence.psm1
# -----------------------------------------------------------------------------
# DayZ Ultimate Manager - dependency graph primitives.
# This module only reasons over explicitly supplied mod metadata. It does not
# modify server files, Workshop subscriptions, keys, or the active loadout.

function Get-DayZUMModDependencyImpact {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory=$true)][object[]]$ModRecords,
        [Parameter(Mandatory=$true)][string[]]$TargetIds
    )

    $targetSet = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    $normalizedTargets = New-Object System.Collections.Generic.List[string]
    foreach ($id in @($TargetIds)) {
        $value = [string]$id
        if (-not [string]::IsNullOrWhiteSpace($value) -and $targetSet.Add($value)) { $normalizedTargets.Add($value) }
    }
    if ($targetSet.Count -eq 0) { throw 'At least one target mod ID is required.' }

    $recordById = @{}
    foreach ($record in @($ModRecords)) {
        if ($null -eq $record) { continue }
        $id = [string]$record.Id
        if ($id -match '^\d{6,}$' -and -not $recordById.ContainsKey($id)) { $recordById[$id] = $record }
    }

    $targets = [System.Collections.Generic.List[object]]::new()
    $required = [System.Collections.Generic.List[object]]::new()
    $dependents = [System.Collections.Generic.List[object]]::new()
    $pausedDependents = [System.Collections.Generic.List[object]]::new()
    $unknownActiveMods = [System.Collections.Generic.List[object]]::new()
    $missingTargets = New-Object System.Collections.Generic.List[string]

    foreach ($targetId in @($normalizedTargets)) {
        if (-not $recordById.ContainsKey($targetId)) {
            $missingTargets.Add($targetId)
            continue
        }
        $target = $recordById[$targetId]
        $targets.Add([pscustomobject]@{
            Id = $targetId
            Name = [string]$target.Name
            Folder = [string]$target.Folder
            MetadataAvailable = [bool]$target.MetadataAvailable
        })

        foreach ($dependencyId in @($target.Dependencies)) {
            $depId = [string]$dependencyId
            if ($depId -notmatch '^\d{6,}$') { continue }
            $dependency = $null
            if ($recordById.ContainsKey($depId)) { $dependency = $recordById[$depId] }
            $required.Add([pscustomobject]@{
                ModId = $targetId
                ModName = [string]$target.Name
                DependencyId = $depId
                DependencyName = $(if ($null -ne $dependency) { [string]$dependency.Name } else { '' })
                IsRegistered = ($null -ne $dependency)
                IsActive = $(if ($null -ne $dependency -and $dependency.PSObject.Properties.Name -contains 'IsActive') { [bool]$dependency.IsActive } elseif ($null -ne $dependency) { $true } else { $false })
                IsSelected = $targetSet.Contains($depId)
            })
        }
    }

    foreach ($record in @($ModRecords)) {
        if ($null -eq $record) { continue }
        $dependentId = [string]$record.Id
        if ([string]::IsNullOrWhiteSpace($dependentId) -or $targetSet.Contains($dependentId)) { continue }
        $recordIsActive = $true
        if ($record.PSObject.Properties.Name -contains 'IsActive') { $recordIsActive = [bool]$record.IsActive }
        $metadataAvailable = $true
        if ($record.PSObject.Properties.Name -contains 'MetadataAvailable') { $metadataAvailable = [bool]$record.MetadataAvailable }
        if ($recordIsActive -and -not $metadataAvailable) {
            $unknownActiveMods.Add([pscustomobject]@{ Id=$dependentId; Name=[string]$record.Name; Folder=[string]$record.Folder })
        }
        foreach ($dependencyId in @($record.Dependencies)) {
            $depId = [string]$dependencyId
            if ($targetSet.Contains($depId)) {
                $dependentInfo = [pscustomobject]@{
                    DependentId = $dependentId
                    DependentName = [string]$record.Name
                    DependentFolder = [string]$record.Folder
                    RequiresId = $depId
                    RequiresName = $(if ($recordById.ContainsKey($depId)) { [string]$recordById[$depId].Name } else { '' })
                }
                if ($recordIsActive) { $dependents.Add($dependentInfo) }
                else { $pausedDependents.Add($dependentInfo) }
            }
        }
    }

    return [pscustomobject]@{
        TargetIds = @($normalizedTargets)
        Targets = $targets.ToArray()
        RequiredDependencies = $required.ToArray()
        ActiveDependents = $dependents.ToArray()
        PausedDependents = $pausedDependents.ToArray()
        UnknownActiveMods = $unknownActiveMods.ToArray()
        MissingTargetIds = @($missingTargets)
        CanChangeLoadout = ($dependents.Count -eq 0 -and $unknownActiveMods.Count -eq 0 -and $missingTargets.Count -eq 0)
        Scope = 'Numeric dependencies explicitly declared in readable meta.cpp files for registered mods only.'
    }
}

# -----------------------------------------------------------------------------
# Imported from DayZUM.ConflictAnalysis.psm1
# -----------------------------------------------------------------------------
# DayZ Ultimate Manager V4 - local mod inventory conflict analysis.
# This module only evaluates supplied inventory metadata. It never edits mods,
# subscriptions, BIKEY files, launchers, server configuration or game data.

function New-DayZUMConflictFinding {
    param(
        [string]$RuleId,
        [ValidateSet('BLOCKER','WARNING','INFO')][string]$Severity,
        [string]$Title,
        [string]$Cause,
        [string]$Impact,
        [string]$Recommendation,
        [double]$Confidence,
        [string]$Evidence,
        [string]$File,
        [string]$WorkshopId = '',
        [string]$ModName = '',
        [string]$CandidateWorkshopId = '',
        [string]$CandidateModName = '',
        [string]$CandidateAction = '',
        [bool]$CanEnableCandidate = $false
    )
    [pscustomobject]@{
        RuleId = $RuleId
        Severity = $Severity
        Title = $Title
        Cause = $Cause
        Impact = $Impact
        Recommendation = $Recommendation
        Confidence = $Confidence
        ConfidenceMethod = 'Deterministic inventory rule; confidence is a heuristic evidence score, not a probability.'
        Evidence = $Evidence
        EvidenceSamples = @($Evidence)
        UniqueEvidenceCount = 1
        Occurrences = 1
        LineNumber = 0
        LastLineNumber = 0
        File = $File
        Scope = 'Registered server mod inventory and readable local meta.cpp declarations.'
        Attribution = 'The inventory condition is confirmed; runtime cause or in-game compatibility is not proven.'
        CandidateWorkshopId = $CandidateWorkshopId
        CandidateModName = $CandidateModName
        CandidateAction = $CandidateAction
        CanEnableCandidate = $CanEnableCandidate
        CanPauseCandidate = $false
        AutoAction = 'No destructive changes performed. Review the proposed action before changing the loadout.'
        WorkshopId = $WorkshopId
        ModName = $ModName
    }
}

function Invoke-DayZUMModConflictAnalysis {
    [CmdletBinding()]
    param([Parameter(Mandatory=$true)][AllowEmptyCollection()][object[]]$ModRecords)

    $findings = [System.Collections.Generic.List[object]]::new()
    $active = @($ModRecords | Where-Object { $_ -and $_.IsActive })
    $paused = @($ModRecords | Where-Object { $_ -and -not $_.IsActive })
    $byId = @{}

    foreach ($record in @($ModRecords)) {
        if ($null -eq $record) { continue }
        $id = [string]$record.Id
        if ($id -match '^\d{6,}$') {
            if (-not $byId.ContainsKey($id)) { $byId[$id] = New-Object System.Collections.ArrayList }
            [void]$byId[$id].Add($record)
        }
    }

    foreach ($id in @($byId.Keys)) {
        $recordsForId = @($byId[$id])
        $activeForId = @($recordsForId | Where-Object { $_.IsActive })
        if ($activeForId.Count -gt 1) {
            $names = @($activeForId | ForEach-Object { [string]$_.Name }) -join ', '
            $findings.Add((New-DayZUMConflictFinding -RuleId 'DUPLICATE_ACTIVE_WORKSHOP_ID' -Severity 'BLOCKER' -Title 'Duplicate active Workshop registration' -Cause 'More than one active registration uses the same Workshop ID.' -Impact 'The generated -mod loadout may contain an ambiguous duplicate registration.' -Recommendation 'Stop the server, inspect the registered mod folders and keep only the verified intended registration. Do not delete folders until each identity is confirmed.' -Confidence 0.99 -Evidence ('Workshop ID ' + $id + ' appears in active entries: ' + $names) -WorkshopId $id -ModName $names))
        }
    }

    $activeIds = @($active | ForEach-Object { [string]$_.Id })
    $allIds = @($ModRecords | ForEach-Object { [string]$_.Id })
    $pboOwners = @{}

    foreach ($record in @($ModRecords)) {
        if ($null -eq $record) { continue }
        $id = [string]$record.Id
        $name = [string]$record.Name
        $path = [string]$record.Path
        $isActive = [bool]$record.IsActive
        $stateLabel = if ($isActive) { 'active' } else { 'paused' }
        $severity = if ($isActive) { 'BLOCKER' } else { 'WARNING' }

        if (-not [bool]$record.FolderExists) {
            if ($isActive) {
                $findings.Add((New-DayZUMConflictFinding -RuleId 'ACTIVE_MOD_FOLDER_MISSING' -Severity 'BLOCKER' -Title 'Active mod folder is missing' -Cause ($name + ' is registered as active, but its server folder does not exist.') -Impact 'The mod cannot be loaded from the configured server directory.' -Recommendation 'Verify the configured server path and registered folder name. Restore the correct Workshop copy or repair the registration after making a backup.' -Confidence 0.99 -Evidence ('Expected server folder: ' + $path) -File $path -WorkshopId $id -ModName $name))
            } else {
                $findings.Add((New-DayZUMConflictFinding -RuleId 'PAUSED_MOD_FOLDER_MISSING' -Severity 'WARNING' -Title 'Paused mod folder is missing' -Cause ($name + ' is paused but the recorded folder is absent.') -Impact 'The paused registration cannot be resumed until its verified files are restored.' -Recommendation 'Keep it paused. Re-scan Steam Workshop and verify the folder identity before restoring it.' -Confidence 0.98 -Evidence ('Expected server folder: ' + $path) -File $path -WorkshopId $id -ModName $name))
            }
            continue
        }

        if (-not [bool]$record.MetadataAvailable) {
            $findings.Add((New-DayZUMConflictFinding -RuleId 'MOD_METADATA_UNREADABLE' -Severity $severity -Title 'Mod metadata is missing or unreadable' -Cause ($name + ' has no readable meta.cpp metadata.') -Impact 'The manager cannot verify Workshop identity or declared numeric dependencies for this mod.' -Recommendation 'Do not auto-repair or replace metadata. Verify the Workshop download and compare the mod folder with its official source.' -Confidence 0.98 -Evidence ('meta.cpp could not be read in: ' + $path) -File $path -WorkshopId $id -ModName $name))
        } elseif ([string]$record.PublishedId -ne $id) {
            $findings.Add((New-DayZUMConflictFinding -RuleId 'MOD_PUBLISHED_ID_MISMATCH' -Severity $severity -Title 'Mod Workshop identity mismatch' -Cause ('Registered ID ' + $id + ' differs from meta.cpp publishedid ' + [string]$record.PublishedId + '.') -Impact 'The registered folder may point to a different Workshop item or stale copy.' -Recommendation 'Stop the server and verify the folder against Steam Workshop. Do not rename or overwrite it until the source identity is confirmed.' -Confidence 0.99 -Evidence ('Registered ID=' + $id + '; meta.cpp publishedid=' + [string]$record.PublishedId) -File $path -WorkshopId $id -ModName $name))
        }

        if ([int]$record.PboCount -le 0) {
            $findings.Add((New-DayZUMConflictFinding -RuleId 'MOD_PBO_MISSING' -Severity $severity -Title 'No PBO files found in registered mod' -Cause ($name + ' has no PBO files in the inspected mod folder.') -Impact 'The server may fail to load the mod or required addon content.' -Recommendation 'Verify the Workshop download and scan it again. Do not copy individual PBO files from unknown sources.' -Confidence 0.98 -Evidence ('PBO count is ' + [string]$record.PboCount + ' for ' + $path) -File $path -WorkshopId $id -ModName $name))
        }
        foreach ($zeroPbo in @($record.ZeroPbos)) {
            $findings.Add((New-DayZUMConflictFinding -RuleId 'MOD_PBO_ZERO_BYTE' -Severity $severity -Title 'Zero-byte PBO detected' -Cause ($name + ' contains an empty PBO file: ' + [string]$zeroPbo + '.') -Impact 'The addon archive is incomplete and should not be considered healthy.' -Recommendation 'Keep the mod out of the active loadout until Steam finishes a verified re-download. Never substitute an isolated PBO from an unofficial source.' -Confidence 0.99 -Evidence ('Zero-byte PBO: ' + [string]$zeroPbo + ' | ' + $path) -File $path -WorkshopId $id -ModName $name))
        }

        if ($isActive -and [bool]$record.MetadataAvailable) {
            foreach ($dependencyIdRaw in @($record.Dependencies)) {
                $dependencyId = [string]$dependencyIdRaw
                if ($dependencyId -notmatch '^\d{6,}$' -or $dependencyId -eq $id) { continue }
                if ($activeIds -notcontains $dependencyId) {
                    $pausedDependency = @($paused | Where-Object { [string]$_.Id -eq $dependencyId }) | Select-Object -First 1
                    $isPaused = ($null -ne $pausedDependency)
                    $exists = (@($ModRecords | Where-Object { [string]$_.Id -eq $dependencyId -and [bool]$_.FolderExists }).Count -gt 0)
                    $state = if ($isPaused) { 'It is registered but paused.' } elseif ($exists) { 'A folder exists but the dependency is not registered as active.' } else { 'No matching registered folder was found.' }
                    $canEnablePaused = $isPaused -and [bool]$pausedDependency.FolderExists -and [bool]$pausedDependency.MetadataAvailable -and ([string]$pausedDependency.PublishedId -eq $dependencyId) -and ([int]$pausedDependency.PboCount -gt 0) -and (@($pausedDependency.ZeroPbos).Count -eq 0)
                    $candidateName = if ($canEnablePaused) { [string]$pausedDependency.Name } else { '' }
                    $candidateId = if ($canEnablePaused) { $dependencyId } else { '' }
                    $candidateAction = if ($canEnablePaused) { 'ENABLE_PAUSED_DEPENDENCY' } else { '' }
                    $recommendation = if ($canEnablePaused) { 'The required dependency is registered but paused, and its folder identity, meta.cpp publishedid and non-empty PBO inventory passed local checks. Use ENABLE REQUIRED MOD to open the dependency/safety preview; the server must be stopped and you must approve the existing enable workflow.' } else { 'Verify the required Workshop item and its exact ID, add or resume that dependency after verifying the folder identity, then run the dependency audit again. No loadout changes were made.' }
                    $findings.Add((New-DayZUMConflictFinding -RuleId 'ACTIVE_MOD_DEPENDENCY_NOT_ACTIVE' -Severity 'BLOCKER' -Title 'Required mod dependency is not active' -Cause ($name + ' declares numeric dependency ' + $dependencyId + '. ' + $state) -Impact 'The dependent mod may fail to initialize or produce script/addon errors.' -Recommendation $recommendation -Confidence 0.96 -Evidence ($name + ' [' + $id + '] requires ' + $dependencyId + '; dependency not present in active registrations.') -File $path -WorkshopId $id -ModName $name -CandidateWorkshopId $candidateId -CandidateModName $candidateName -CandidateAction $candidateAction -CanEnableCandidate $canEnablePaused))
                }
            }
        }

        if ($isActive) {
            foreach ($pboNameRaw in @($record.PboNames)) {
                $pboName = [string]$pboNameRaw
                if ([string]::IsNullOrWhiteSpace($pboName)) { continue }
                $key = $pboName.ToLowerInvariant()
                if (-not $pboOwners.ContainsKey($key)) { $pboOwners[$key] = New-Object System.Collections.ArrayList }
                [void]$pboOwners[$key].Add([pscustomobject]@{ Id=$id; Name=$name; Path=$path; Pbo=$pboName })
            }
        }
    }

    foreach ($pboKey in @($pboOwners.Keys)) {
        $owners = @($pboOwners[$pboKey] | Sort-Object Id -Unique)
        $ownerIds = @($owners | ForEach-Object { [string]$_.Id } | Select-Object -Unique)
        if ($ownerIds.Count -gt 1) {
            $details = @($owners | ForEach-Object { [string]$_.Name + ' [' + [string]$_.Id + ']' }) -join '; '
            $findings.Add((New-DayZUMConflictFinding -RuleId 'POSSIBLE_DUPLICATE_PBO_NAME' -Severity 'WARNING' -Title 'Possible PBO filename collision' -Cause ('The same PBO filename appears in multiple active mods: ' + [string]$owners[0].Pbo + '.') -Impact 'This can indicate overlapping addon names, but matching filenames alone do not prove a runtime conflict.' -Recommendation 'Compare addon config.cpp/script declarations and the exact server RPT around the load error. Do not rename or remove PBOs based on this signal alone.' -Confidence 0.45 -Evidence ('Shared PBO filename ' + [string]$owners[0].Pbo + ' found in: ' + $details) -File ([string]$owners[0].Path)))
        }
    }

    $severityCounts = [pscustomobject]@{
        Blockers = @($findings | Where-Object { $_.Severity -eq 'BLOCKER' }).Count
        Warnings = @($findings | Where-Object { $_.Severity -eq 'WARNING' }).Count
        Info = @($findings | Where-Object { $_.Severity -eq 'INFO' }).Count
        Findings = $findings.Count
        ActiveMods = $active.Count
        PausedMods = $paused.Count
    }
    [pscustomobject]@{
        Summary = $severityCounts
        Findings = $findings.ToArray()
        Scope = 'Readable registered mod metadata, configured server folders, PBO presence/size, numeric meta.cpp dependencies and duplicate PBO filenames. Does not prove runtime script conflicts or binary compatibility.'
        ChangesPerformed = $false
    }
}

Export-ModuleMember -Function Get-DayZUMRPTRuleSet, Invoke-DayZUMRPTAnalysis, Invoke-DayZUMSafeMaintenance, Get-DayZUMModDependencyImpact, Invoke-DayZUMModConflictAnalysis
