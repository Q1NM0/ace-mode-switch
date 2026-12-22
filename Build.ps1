param([switch]$NoUI)
$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
$core = 'Plan.cs', 'LauncherPlan.cs', 'ClientInfo.cs','InstallLocation.cs','UserData.cs'
$backend = $core + @('Engine.cs', 'StartupAudit.cs', 'IntegrityRuntime.cs', 'Version.cs', 'Baseline.cs','GameStartup.cs','StartupSources.cs','GameCatalog.cs','GameEntry.cs','LoginBridge.cs','StretchChoice.cs','LoginStretchSession.cs','DuplicateCheck.cs','ComponentReport.cs','DriverResidue.cs','DiscoveryRules.cs','PausePlan.cs')
$common = '/nologo', '/codepage:65001', '/warn:4', '/warnaserror+', '/optimize+', '/platform:x64',
    '/r:System.Management.dll', '/r:System.ServiceProcess.dll', '/r:System.Security.dll','/r:System.Runtime.Serialization.dll'
$wpf = "/lib:$framework\WPF", '/r:WindowsBase.dll', '/r:PresentationCore.dll', '/r:PresentationFramework.dll', '/r:System.Xaml.dll'
Push-Location -LiteralPath $PSScriptRoot
try {
    & $compiler @common /r:System.Windows.Forms.dll /target:winexe /main:LocalAceSwitch.ModeLogin /out:ModeLogin.exe /win32icon:AceSwitch.ico Version.cs ModeLogin.cs LoginBridge.cs StretchChoice.cs ClientInfo.cs StartupAudit.cs GameEntry.cs GameCatalog.cs InstallLocation.cs UserData.cs ComponentReport.cs DriverResidue.cs DiscoveryRules.cs
    if ($LASTEXITCODE) { throw 'Sign-in helper compilation failed.' }
    & $compiler @common /target:exe /main:LocalAceSwitch.VerifyModes /out:VerifyModes.exe @backend VerifyModes.cs
    if ($LASTEXITCODE) { throw 'Verification build failed.' }
    foreach ($part in 'LoginBridgeTests','StretchLoginTests') {
        & $compiler @common /target:exe "/main:LocalAceSwitch.$part" "/out:$part.exe" @backend "$part.cs"
        if ($LASTEXITCODE) { throw "$part compilation failed." }
    }
    foreach ($part in 'DisplayLaunch','DesktopGame','MonitorDevice') {
        & $compiler @common /target:exe "/main:LocalAceSwitch.${part}Tests" "/out:${part}Tests.exe" @backend "$part.cs" "${part}Tests.cs"
        if ($LASTEXITCODE) { throw "$part test compilation failed." }
    }
    $display = 'NvidiaScale.cs','NvidiaTrial.cs','MonitorDevice.cs','ScreenMode.cs'
    foreach ($part in 'ScreenMode','NvidiaScale','NvidiaTrial') {
        & $compiler @common /target:exe "/main:LocalAceSwitch.${part}Tests" "/out:${part}Tests.exe" @display "${part}Tests.cs"
        if ($LASTEXITCODE) { throw "$part test compilation failed." }
    }
    & $compiler @common /target:exe /main:LocalAceSwitch.ComponentReportTests /out:ComponentReportTests.exe @backend ComponentReportTests.cs
    if ($LASTEXITCODE) { throw 'Component report test build failed.' }
    $exitSupport = '/r:UIAutomationClient.dll','/r:UIAutomationTypes.dll','LauncherTray.cs','ExitWindows.cs','WeGameRegistration.cs','LauncherRules.cs','LauncherProfiles.cs','DedicatedLaunchers.cs'
    & $compiler @common /target:exe /main:LocalAceSwitch.WeGameTests /out:WeGameTests.exe @backend WeGameRegistration.cs WeGameTests.cs
    if ($LASTEXITCODE) { throw 'WeGame tests build failed.' }
    & $compiler @common @wpf /target:exe /main:LocalAceSwitch.ExitAssistTests /out:ExitAssistTests.exe @backend @exitSupport Diagnostics.cs ExitAssist.cs ExitAssistTests.cs
    if ($LASTEXITCODE) { throw 'Exit assistant tests build failed.' }
    & $compiler @common @wpf /target:exe /main:LocalAceSwitch.ExitWindowsTests /out:ExitWindowsTests.exe @backend @exitSupport ExitWindowsTests.cs
    if ($LASTEXITCODE) { throw 'Exit window tests build failed.' }
    & $compiler @common @wpf /target:exe /main:LocalAceSwitch.LauncherTrayTests /out:LauncherTrayTests.exe @backend @exitSupport Diagnostics.cs ExitAssist.cs LauncherTrayTests.cs
    if ($LASTEXITCODE) { throw 'Launcher tray tests build failed.' }
    & $compiler @common /target:exe /main:LocalAceSwitch.PauseTests /out:PauseTests.exe @backend PauseTests.cs
    if ($LASTEXITCODE) { throw 'Pause test build failed.' }
    & $compiler @common /target:exe /main:LocalAceSwitch.LoginPathTests /out:LoginPathTests.exe @backend LoginPathTests.cs
    if ($LASTEXITCODE) { throw 'Login path test build failed.' }
    & $compiler @common /target:exe /main:LocalAceSwitch.UserDataTests /out:UserDataTests.exe InstallLocation.cs UserData.cs UserDataTests.cs Version.cs
    if ($LASTEXITCODE) { throw 'User data test build failed.' }
    & $compiler @common /target:exe /main:LocalAceSwitch.DataLocationTests /out:DataLocationTests.exe InstallLocation.cs UserData.cs UserDataTests.cs DataLocation.cs DataLocationTests.cs share\LocationRules.cs
    if ($LASTEXITCODE) { throw 'Data location test build failed.' }
    & $compiler @common /target:exe /r:System.Windows.Forms.dll /r:System.Drawing.dll /define:LOCATION_DIALOG_TESTS /out:LocationDialogTests.exe share\LocationDialog.cs share\LocationDialogTests.cs
    if ($LASTEXITCODE) { throw 'Location dialog test build failed.' }
    & $compiler @common /r:System.Windows.Forms.dll /r:System.Drawing.dll /target:exe /out:SetupResultTests.exe share\SetupResult.cs share\SetupResultTests.cs
    if ($LASTEXITCODE) { throw 'Setup result tests build failed.' }
    & $compiler @common /target:exe /out:SetupPackageTests.exe share\SetupPackage.cs share\SetupPackageTests.cs
    if ($LASTEXITCODE) { throw 'Setup package tests build failed.' }
    & $compiler @common /target:exe /out:LocationRulesTests.exe share\LocationRules.cs share\LocationRulesTests.cs
    if ($LASTEXITCODE) { throw 'Location rules test build failed.' }
    & $compiler @common /target:exe /main:LocalAceSwitch.RecoveryTests /out:RecoveryTests.exe @backend RecoveryTests.cs
    if ($LASTEXITCODE) { throw 'Recovery test build failed.' }
    & $compiler @common /target:exe /main:LocalAceSwitch.GameTests /out:GameTests.exe @backend GameTests.cs
    if ($LASTEXITCODE) { throw 'Game tests build failed.' }
    if (Test-Path -LiteralPath .\DuplicateTests.cs) {
        & $compiler @common /target:exe /main:LocalAceSwitch.DuplicateTests /out:DuplicateTests.exe DuplicateCheck.cs DuplicateTests.cs
        if ($LASTEXITCODE) { throw 'Duplicate check tests build failed.' }
    }
    & $compiler @common /target:exe /main:LocalAceSwitch.ClientTests /out:ClientTests.exe @backend ClientTests.cs
    if ($LASTEXITCODE) { throw 'Test build failed.' }
    $updater = 'UpdateFeed.cs','FeedKey.cs','UpdateClient.cs'
    & $compiler @common /target:exe /main:LocalAceSwitch.UpdateTests /out:UpdateTests.exe @updater InstallLocation.cs UpdateTests.cs
    if ($LASTEXITCODE) { throw 'Update tests build failed.' }
    & $compiler @common /target:exe /main:LocalAceSwitch.FeedProbe /out:FeedProbe.exe @updater InstallLocation.cs FeedProbe.cs Version.cs
    if ($LASTEXITCODE) { throw 'Feed probe build failed.' }
    & $compiler @common /target:exe /out:RecoveryLinkTests.exe RecoveryLink.cs RecoveryLinkTests.cs
    if ($LASTEXITCODE) { throw 'Desktop recovery link test build failed.' }
    & $compiler @common /target:exe /main:LocalAceSwitch.SingleInstanceTests /out:SingleInstanceTests.exe SingleInstance.cs SingleInstanceTests.cs
    if ($LASTEXITCODE) { throw 'Single instance tests build failed.' }
    & $compiler @common /target:exe /main:LocalAceSwitch.BackupCatalogTests /out:BackupCatalogTests.exe BackupCatalog.cs BackupCatalogTests.cs
    if ($LASTEXITCODE) { throw 'Backup catalog test build failed.' }
    $registration = 'BackupCatalog.cs','RegistrationArchive.cs','RegistrationRecovery.cs','RegistrationWindows.cs'
    & $compiler @common /target:exe /main:LocalAceSwitch.DisplayRecordTests /out:DisplayRecordTests.exe @backend @display @registration DisplayRecord.cs DisplayRecordTests.cs
    if ($LASTEXITCODE) { throw 'Display record tests build failed.' }
    & $compiler @common /target:exe /out:RetainedDisplayTests.exe RetainedDisplay.cs RetainedDisplayTests.cs
    if ($LASTEXITCODE) { throw 'Retained display test build failed.' }
    & $compiler @common /target:exe /main:LocalAceSwitch.RegistrationRecoveryTests /out:RegistrationRecoveryTests.exe @backend @registration RegistrationRecoveryTests.cs
    if ($LASTEXITCODE) { throw 'Registration recovery test build failed.' }
    & $compiler @common /r:System.Drawing.dll /target:exe /main:LocalAceSwitch.DiagnosticsTests /out:DiagnosticsTests.exe @backend Diagnostics.cs TrayArtwork.cs DiagnosticsTests.cs
    if ($LASTEXITCODE) { throw 'Diagnostic test build failed.' }
    & $compiler @common /target:exe /main:LocalAceSwitch.RuleProbe /out:RuleProbe.exe @updater InstallLocation.cs DiscoveryRules.cs LauncherRules.cs LauncherProfiles.cs RuleDocument.cs RuleProbe.cs SharePackage.cs /r:System.IO.Compression.dll
    if ($LASTEXITCODE) { throw 'Signed rule check tool build failed.' }
    & $compiler @common /target:exe /main:LocalAceSwitch.RuleTests /out:RuleTests.exe DiscoveryRules.cs LauncherRules.cs LauncherProfiles.cs RuleDocument.cs RuleCache.cs RuleTests.cs RuleBundle.cs UpdateFeed.cs /r:System.IO.Compression.dll
    if ($LASTEXITCODE) { throw 'Rule validation tests build failed.' }
    if (!$NoUI) {
        & $compiler @common @wpf /r:System.Windows.Forms.dll /r:System.Drawing.dll /target:winexe /main:LocalAceSwitch.ModeProgram /out:AceModeSwitch.exe /win32icon:AceSwitch.ico /win32manifest:Switch.manifest /resource:Main.xaml,Main.xaml @backend ModeUI.cs LoginStretchPanel.cs DisplayPanel.cs SwitchStretch.cs DisplayScheme.cs RecoveryLink.cs DisplayRecoveryPanel.cs DisplayRecord.cs RetainedDisplay.cs DesktopGame.cs DisplayLaunch.cs @display @exitSupport ExitAssist.cs ExitPanel.cs Theme.cs Extras.cs SingleInstance.cs @updater RuleDocument.cs RuleCache.cs RuleClient.cs RulePanel.cs UpdatePanel.cs SharePackage.cs RuleBundle.cs /r:System.IO.Compression.dll DataLocation.cs share\LocationRules.cs Diagnostics.cs TrayArtwork.cs @registration BackupCenter.cs
        if ($LASTEXITCODE) { throw 'Mode switch compilation failed.' }
        & $compiler @common @wpf /target:exe /out:CheckInstalledUI.exe CheckInstalledUI.cs
        if ($LASTEXITCODE) { throw 'UI tests build failed.' }
        & $compiler @common @wpf /target:exe /out:UpdateFlowTests.exe UpdateFlowTests.cs
        if ($LASTEXITCODE) { throw 'Update flow tests build failed.' }
        & $compiler @common @wpf /target:exe /out:PreviousClientTests.exe PreviousClientTests.cs
        if ($LASTEXITCODE) { throw 'Previous client tests build failed.' }
        & $compiler @common @wpf /target:exe /out:GameListTests.exe GameListTests.cs
        if ($LASTEXITCODE) { throw 'Game filter tests build failed.' }
        & $compiler @common @wpf /target:exe /out:TrayFlowTests.exe TrayFlowTests.cs
        if ($LASTEXITCODE) { throw 'Tray flow tests build failed.' }
    }
} finally { Pop-Location }
