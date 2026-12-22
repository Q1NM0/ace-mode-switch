#requires -Version 7.4
[CmdletBinding()]
param([switch]$Package)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if (!$IsWindows -or ![Environment]::Is64BitProcess) {
    throw '请在 Windows 上使用 64 位 PowerShell 7.4 或更高版本。'
}

Push-Location -LiteralPath $PSScriptRoot
try {
    & .\Build.ps1
    $checks = @('RecoveryLinkTests','GameTests','DisplayRecordTests','RetainedDisplayTests','VerifyModes',
        'LoginBridgeTests','StretchLoginTests','UserDataTests',
        'NvidiaTrialTests','NvidiaScaleTests','ScreenModeTests',
        'DisplayLaunchTests','DesktopGameTests','MonitorDeviceTests',
        'SetupResultTests','UpdateTests','RuleTests','BackupCatalogTests','SingleInstanceTests',
        'TrayFlowTests','PauseTests','LoginPathTests','ComponentReportTests','ExitAssistTests','ExitWindowsTests','LauncherTrayTests','WeGameTests','DiagnosticsTests','RecoveryTests')
    foreach ($check in $checks) {
        if ($check -eq 'TrayFlowTests') { & .\TrayFlowTests.exe .\AceModeSwitch.exe } else { & ".\$check.exe" }
        if ($LASTEXITCODE -ne 0) { throw "$check failed ($LASTEXITCODE)" }
    }
    & .\GameListTests.exe .\AceModeSwitch.exe
    if ($LASTEXITCODE -ne 0) { throw "GameListTests failed ($LASTEXITCODE)" }
    "PASS $($checks.Count + 1) test suites"
    if (!$Package) { return }
    $out = Join-Path $PSScriptRoot ('artifacts\' + [guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($out)
    $msi = Join-Path $out 'ACE-Mode-Switch-x64.msi'
    $setup = Join-Path $out 'ACE-Mode-Switch-x64.exe'
    & .\share\BuildMsi.ps1 -Output $msi
    & .\share\Validate.ps1 -Msi $msi
    & .\SetupPackageTests.exe $msi
    if ($LASTEXITCODE -ne 0) { throw 'SetupPackageTests failed' }
    & .\share\BuildSetup.ps1 -Msi $msi -Output $setup
    $verified = & .\share\Test-SetupExe.ps1 -Msi $msi -Setup $setup
    "PASS offline installer $($verified.Version) SHA-256 $($verified.SHA256)"
    "Build directory $out"
} finally { Pop-Location }
