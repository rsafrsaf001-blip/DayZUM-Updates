Option Explicit
On Error Resume Next

Dim shell, fso, appDir, psExe, launcherPath, logDir, logPath, logFile, commandLine, errText, runErrorNumber, runErrorDescription
Set shell = CreateObject("WScript.Shell")
Set fso = CreateObject("Scripting.FileSystemObject")
appDir = fso.GetParentFolderName(WScript.ScriptFullName)
logDir = fso.BuildPath(appDir, "Logs")
logPath = fso.BuildPath(logDir, "startup.log")
launcherPath = fso.BuildPath(appDir, "Start_DayZ_Ultimate_Manager_Launcher.ps1")

Err.Clear
If Not fso.FolderExists(logDir) Then
    Err.Clear
    fso.CreateFolder logDir
End If
If Err.Number <> 0 Then
    MsgBox "Cannot create the application Logs folder: " & Err.Description, vbCritical, "DayZ Ultimate Manager"
    WScript.Quit 1
End If

Err.Clear
Set logFile = fso.OpenTextFile(logPath, 8, True, 0)
If Err.Number = 0 Then
    logFile.WriteLine Now & " | VBS launch requested"
    logFile.Close
Else
    errText = "Cannot open the startup log: " & Err.Description
    Err.Clear
    MsgBox errText, vbCritical, "DayZ Ultimate Manager"
    WScript.Quit 1
End If
Err.Clear

' Sysnative bypasses WOW64 redirection when this VBS host is 32-bit.
psExe = shell.ExpandEnvironmentStrings("%SystemRoot%") & "\Sysnative\WindowsPowerShell\v1.0\powershell.exe"
If Not fso.FileExists(psExe) Then
    psExe = shell.ExpandEnvironmentStrings("%SystemRoot%") & "\System32\WindowsPowerShell\v1.0\powershell.exe"
End If

If Not fso.FileExists(psExe) Then
    errText = "64-bit Windows PowerShell 5.1 was not found."
    Call LogError(errText)
    MsgBox errText & vbCrLf & vbCrLf & "See: " & logPath, vbCritical, "DayZ Ultimate Manager"
    WScript.Quit 1
End If
If Not fso.FileExists(launcherPath) Then
    errText = "The diagnostic startup launcher is missing: " & launcherPath
    Call LogError(errText)
    MsgBox errText & vbCrLf & vbCrLf & "See: " & logPath, vbCritical, "DayZ Ultimate Manager"
    WScript.Quit 1
End If
If Not fso.FileExists(fso.BuildPath(appDir, "DayZ_Ultimate_Manager.ps1")) Then
    errText = "The main application script was not found in this folder."
    Call LogError(errText)
    MsgBox errText & vbCrLf & vbCrLf & "See: " & logPath, vbCritical, "DayZ Ultimate Manager"
    WScript.Quit 1
End If

Err.Clear
shell.CurrentDirectory = appDir
If Err.Number <> 0 Then
    errText = "Cannot set the application working directory: " & Err.Description
    Err.Clear
    Call LogError(errText)
    MsgBox errText & vbCrLf & vbCrLf & "See: " & logPath, vbCritical, "DayZ Ultimate Manager"
    WScript.Quit 1
End If
commandLine = Chr(34) & psExe & Chr(34) & " -NoLogo -NoProfile -STA -ExecutionPolicy Bypass -WindowStyle Hidden -File " & Chr(34) & launcherPath & Chr(34)
Err.Clear
shell.Run commandLine, 0, False
runErrorNumber = Err.Number
runErrorDescription = Err.Description
Err.Clear
If runErrorNumber <> 0 Then
    errText = "Windows could not start PowerShell (VBS error " & runErrorNumber & "): " & runErrorDescription
    Call LogError(errText)
    MsgBox errText & vbCrLf & vbCrLf & "See: " & logPath, vbCritical, "DayZ Ultimate Manager"
    WScript.Quit 1
End If

Sub LogError(message)
    On Error Resume Next
    Err.Clear
    Set logFile = fso.OpenTextFile(logPath, 8, True, 0)
    If Err.Number = 0 Then
        logFile.WriteLine Now & " | STARTUP ERROR | " & message
        logFile.Close
    End If
    Err.Clear
End Sub
