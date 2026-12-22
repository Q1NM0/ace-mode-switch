[CmdletBinding()]
param(
    [string]$Source = (Split-Path -Path $PSScriptRoot -Parent),
    [string]$Output,
    [switch]$TestOnly
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$sourceDir = (Get-Item -LiteralPath $Source).FullName
& (Join-Path $PSScriptRoot 'BuildLocations.ps1')
$fileName = 'ACE-Mode-Switch-4.31-x64.msi'
if ($TestOnly) { $fileName = 'TEST-ONLY-' + $fileName }
if (!$Output) { $Output = Join-Path $PSScriptRoot $fileName }
$outFile = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
if ([IO.Path]::GetExtension($outFile) -ine '.msi') { throw 'Expected a .msi output path.' }
if ($TestOnly -and [IO.Path]::GetFileName($outFile) -notlike 'TEST-ONLY-*') {
    throw 'Test output must start with TEST-ONLY-.'
}
$productCode = '{96F1841F-146D-4154-A717-8BBB8C4AC30B}'
$upgradeCode = '{D233BB31-FF60-4704-84DD-BE4F4FC63878}'
if ($TestOnly) { $productCode = '{E2544355-EE53-4A22-B340-C093C816A329}' }
$stage = Join-Path $PSScriptRoot ('msibuild-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($stage)
$msi = Join-Path $stage 'product.msi'
$payload = 'AceModeSwitch.exe','ModeLogin.exe'
foreach ($item in ($payload + 'AceSwitch.ico')) {
    [IO.File]::Copy((Join-Path $sourceDir $item), (Join-Path $stage $item))
}
$app = Get-Item -LiteralPath (Join-Path $stage $payload[0])
$helper = Get-Item -LiteralPath (Join-Path $stage $payload[1])
$version = $app.VersionInfo.FileVersion
if ($version -ne $helper.VersionInfo.FileVersion -or
    ($version -ne '4.31.0.0' -and !($TestOnly -and $version -eq '4.30.0.0'))) {
    throw "Expected matching 4.31.0.0 payloads. Got $version and $($helper.VersionInfo.FileVersion)."
}
if ($TestOnly) { Write-Warning 'TEST ONLY. This package has an installation block and a separate ProductCode.' }
# Work with bare ASCII file names to keep machine paths out of the cabinet.
$ddf = @'
.OPTION EXPLICIT
.Set CabinetNameTemplate=payload.cab
.Set DiskDirectoryTemplate=.
.Set Cabinet=on
.Set Compress=on
.Set CompressionType=MSZIP
.Set MaxDiskSize=0
.Set InfFileName=cab.inf
.Set RptFileName=cab.rpt
AceModeSwitch.exe
ModeLogin.exe
'@
[IO.File]::WriteAllText((Join-Path $stage 'payload.ddf'), $ddf, [Text.Encoding]::ASCII)
Push-Location -LiteralPath $stage
try {
    $result = & (Join-Path ([Environment]::SystemDirectory) 'makecab.exe') /F payload.ddf 2>&1
    if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath '.\payload.cab')) { throw "makecab failed. $result" }
} finally { Pop-Location }

$cp = [Text.Encoding]::GetEncoding(936)
function Invoke-MsiMethod($Instance, [string]$Name, [object[]]$Parameters = $null) {
    if ($null -ne $Parameters) {
        for ($p = 0; $p -lt $Parameters.Length; $p++) {
            $Parameters[$p] = $Parameters[$p].PSObject.BaseObject
        }
    }
    $Instance.GetType().InvokeMember($Name, 'InvokeMethod', $null, $Instance, $Parameters)
}
function Close-MsiCom($Instance) {
    if ($null -ne $Instance) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($Instance) }
}
function Write-MsiTable([string]$Name, [string]$Columns, [string]$Types, [string]$Keys, [string[]]$Rows) {
    $cols = $Columns.Split(' ')
    $headers = @($Columns, $Types, "$Name $Keys")
    $data = foreach ($row in $Rows) {
        $parts = $row.Split('~')
        if ($parts.Length -ne $cols.Length) { throw "$Name wrong column count ($($parts.Length) vs $($cols.Length)) in $row" }
        $parts -join [char]9
    }
    $lines = @($headers | ForEach-Object { $_.Replace(' ',[string][char]9) }) + @($data)
    [IO.File]::WriteAllText((Join-Path $stage "$Name.idt"), ($lines -join "`r`n") + "`r`n", $cp)
    try { [void](Invoke-MsiMethod $db 'Import' @($stage, "$Name.idt")) }
    catch { throw "Failed to import $Name.idt. $_" }
}
function Add-MsiStream([string]$Table, [string]$Name, [string]$Path) {
    $view = $record = $null
    try {
        $sql = 'INSERT INTO ' + $Table + ' (Name, Data) VALUES (?, ?)'
        $view = Invoke-MsiMethod $db 'OpenView' @($sql)
        $record = Invoke-MsiMethod $installer 'CreateRecord' @(2)
        [void]$record.GetType().InvokeMember('StringData','SetProperty',$null,$record,@(1,$Name))
        [void](Invoke-MsiMethod $record 'SetStream' @(2,$Path))
        [void](Invoke-MsiMethod $view 'Execute' @($record))
    } finally { Close-MsiCom $record; Close-MsiCom $view }
}
$installer = New-Object -ComObject WindowsInstaller.Installer
$db = $summary = $null
try {
    $db = Invoke-MsiMethod $installer 'OpenDatabase' @($msi, 3)
    [IO.File]::WriteAllText((Join-Path $stage 'cp.idt'), "`r`n`r`n936`t_ForceCodepage`r`n", [Text.Encoding]::ASCII)
    [void](Invoke-MsiMethod $db 'Import' @($stage,'cp.idt'))
    $summary = $db.GetType().InvokeMember('SummaryInformation','GetProperty',$null,$db,@(16))
    $meta = @{
        1 = 936; 2 = 'Installation Database'; 3 = 'ACE 模式切换 4.31'; 4 = 'Local ACE Mode Switch'
        5 = 'Installer,Windows,x64'; 6 = 'ACE 模式切换 4.31 安装包'; 7 = 'x64;2052'
        9 = [guid]::NewGuid().ToString('B').ToUpperInvariant(); 14 = 500; 15 = 2
        18 = 'Windows Installer'; 19 = 2
    }
    foreach ($id in $meta.Keys) {
        [void]$summary.GetType().InvokeMember('Property','SetProperty',$null,$summary,@($id,$meta[$id]))
    }
    [void](Invoke-MsiMethod $summary 'Persist')
    Write-MsiTable Property 'Property Value' 's72 l0' Property @(
        'ProductName~ACE 模式切换'
        'Manufacturer~Local ACE Mode Switch'
        'ProductVersion~4.31.0'
        "ProductCode~$productCode"
        "UpgradeCode~$upgradeCode"
        'ProductLanguage~2052'
        'ALLUSERS~1'
        'REBOOT~ReallySuppress'
        'MsiLogging~iweamo!'
        'ErrorDialog~InstallerError'
        "AceMainDigest~$((Get-FileHash -LiteralPath $app.FullName -Algorithm SHA256).Hash)"
        'SecureCustomProperties~OSMAJOR;NETRELEASE;ACE_OLDER;ACE_SAME_OR_NEWER;ACEAPPDIR;ACEDATADIR;ACEDESKTOP'
        'INSTALLLEVEL~1'
        'ARPPRODUCTICON~AceSwitch.ico'
        'ARPCOMMENTS~卸载不会撤销已应用的启动设置。有备份且需要还原时，请先在程序中选择「恢复原设置…」。'
        'ARPNOMODIFY~1'
        'ARPNOREPAIR~1'
        'DefaultUIFont~ChineseUI'
    )
    # Keep the component identities introduced with the configurable paths in 4.3.
    # An empty Remove field means ALL. 258 = OnlyDetect + VersionMinInclusive.
    Write-MsiTable Upgrade 'UpgradeCode VersionMin VersionMax Language Attributes Remove ActionProperty' 's38 S20 S20 S255 i4 S255 s72' 'UpgradeCode VersionMin VersionMax Language Attributes' @(
        "$upgradeCode~~4.31.0~~0~~ACE_OLDER"
        "$upgradeCode~4.31.0~~~258~~ACE_SAME_OR_NEWER"
    )
    Write-MsiTable Directory 'Directory Directory_Parent DefaultDir' 's72 S72 l255' Directory @(
        'TARGETDIR~~SourceDir'
        'ProgramFiles64Folder~TARGETDIR~.'
        'AppFolder~ProgramFiles64Folder~ACELOCAL|Local ACE Mode Switch'
        'CommonAppDataFolder~TARGETDIR~.'
        'DataFolder~CommonAppDataFolder~ACEDATA|Local ACE Mode Switch Data'
        'ProgramMenuFolder~TARGETDIR~.'
        'DesktopFolder~TARGETDIR~.'
    )
    Write-MsiTable Component 'Component ComponentId Directory_ Attributes Condition KeyPath' 's72 S38 s72 i2 S255 S72' Component @(
        'Application~{E01C9DD1-3AAA-4611-904D-4C16304F996C}~AppFolder~256~~AceModeSwitch.exe'
        'LoginHelper~{82B851C3-C4FA-4FEA-843D-D1DDC31DAACA}~AppFolder~256~~ModeLogin.exe'
        'DesktopLink~{9039A7D6-C27F-4BBB-82A1-BDBA65C7B422}~AppFolder~260~ACEDESKTOP = "1"~DesktopSetting'
    )
    Write-MsiTable Feature 'Feature Feature_Parent Title Description Display Level Directory_ Attributes' 's38 S38 L64 L255 I2 i2 S72 i2' Feature @(
        'Complete~~ACE 模式切换~主程序和登录检查助手~1~1~AppFolder~0'
    )
    Write-MsiTable FeatureComponents 'Feature_ Component_' 's38 s72' 'Feature_ Component_' @(
        'Complete~Application'
        'Complete~LoginHelper'
        'Complete~DesktopLink'
    )
    Write-MsiTable File 'File Component_ FileName FileSize Version Language Attributes Sequence' 's72 s72 l255 i4 S72 S20 I2 i4' File @(
        "AceModeSwitch.exe~Application~ACESWIT.EXE|AceModeSwitch.exe~$($app.Length)~$($app.VersionInfo.FileVersion)~~16384~1"
        "ModeLogin.exe~LoginHelper~MODELOG.EXE|ModeLogin.exe~$($helper.Length)~$($helper.VersionInfo.FileVersion)~~16384~2"
    )
    Write-MsiTable Media 'DiskId LastSequence DiskPrompt Cabinet VolumeLabel Source' 'i2 i4 L64 S255 S32 S72' DiskId @(
        '1~2~~#payload.cab~~'
    )
    Write-MsiTable Icon 'Name Data' 's72 v0' Name @()
    Add-MsiStream Icon 'AceSwitch.ico' (Join-Path $stage 'AceSwitch.ico')
    Add-MsiStream _Streams 'payload.cab' (Join-Path $stage 'payload.cab')
    Write-MsiTable Binary 'Name Data' 's72 v0' Name @()
    Add-MsiStream Binary 'Locations' (Join-Path $PSScriptRoot 'SelectFolders.CA.dll')
    Write-MsiTable CustomAction 'Action Type Source Target' 's72 i2 S72 S255' Action @(
        'ChooseLocations~1~Locations~ChooseLocations'
        'ResolveLocations~1~Locations~ResolveLocations'
        'OpenInstalledApp~1~Locations~OpenInstalledApp'
        'ExplainFailure~1~Locations~ExplainFailure'
    )
    Write-MsiTable Registry 'Registry Root Key Name Value Component_' 's72 i2 l255 L255 L0 s72' Registry @(
        'InstallProgram~2~SOFTWARE\LocalAceSwitch\Install~ProgramPath~[AppFolder]~Application'
        'InstallData~2~SOFTWARE\LocalAceSwitch\Install~DataPath~[DataFolder]~Application'
        'FormerData~2~SOFTWARE\LocalAceSwitch\Install~PreviousData~[PreviousData]~Application'
        'FormerApps~2~SOFTWARE\LocalAceSwitch\Install~PreviousApps~[PreviousApps]~Application'
        'DesktopSetting~2~SOFTWARE\LocalAceSwitch\Install~DesktopShortcut~1~DesktopLink'
    )
    Write-MsiTable CreateFolder 'Directory_ Component_' 's72 s72' 'Directory_ Component_' @(
        'AppFolder~Application'
        'DataFolder~Application'
    )
    $acl = 'D:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;0x1200a9;;;BU)'
    Write-MsiTable MsiLockPermissionsEx 'MsiLockPermissionsEx LockObject Table SDDLText Condition' 's72 s72 s32 s0 S255' MsiLockPermissionsEx @(
        "ProgramAcl~AppFolder~CreateFolder~$acl~"
        "DataAcl~DataFolder~CreateFolder~$acl~"
    )
    Write-MsiTable Shortcut 'Shortcut Directory_ Name Component_ Target Arguments Description Hotkey Icon_ IconIndex ShowCmd WkDir DisplayResourceDLL DisplayResourceId DescriptionResourceDLL DescriptionResourceId' 's72 s72 l128 s72 s72 S255 L255 I2 S72 I2 I2 S72 S255 I2 S255 I2' Shortcut @(
        'AceStart~ProgramMenuFolder~ACEMODE|ACE 模式切换~Application~[#AceModeSwitch.exe]~~切换日常模式和 ACE 模式~~AceSwitch.ico~0~1~AppFolder~~~~'
        'AceRestoreDisplay~ProgramMenuFolder~ACERECOV|恢复显示设置~Application~[#AceModeSwitch.exe]~--restore-display~恢复 ACE 模式切换保存的显示设置~~AceSwitch.ico~0~1~AppFolder~~~~'
        'AceDesktop~DesktopFolder~ACEMODE|ACE 模式切换~DesktopLink~[#AceModeSwitch.exe]~~打开 ACE 模式切换~~AceSwitch.ico~0~1~AppFolder~~~~'
    )
    # NT 10 and 11 both expose CurrentMajorVersionNumber = 10. RegLocator type 18 returns a # prefixed DWORD.
    Write-MsiTable Signature 'Signature FileName MinVersion MaxVersion MinSize MaxSize MinDate MaxDate Languages' 's72 s255 S20 S20 I4 I4 I4 I4 S255' Signature @()
    Write-MsiTable RegLocator 'Signature_ Root Key Name Type' 's72 i2 s255 S255 I2' Signature_ @(
        'WindowsMajor~2~SOFTWARE\Microsoft\Windows NT\CurrentVersion~CurrentMajorVersionNumber~18'
        'Framework48~2~SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full~Release~18'
    )
    Write-MsiTable AppSearch 'Property Signature_' 's72 s72' 'Property Signature_' @(
        'OSMAJOR~WindowsMajor'
        'NETRELEASE~Framework48'
    )
    $checks = @(
        'Installed OR NOT ACE_SAME_OR_NEWER~电脑上已安装相同或更高版本的 ACE 模式切换。请保留现有版本。'
        'Installed OR (VersionNT64 AND OSMAJOR = "#10")~请在 64 位 Windows 10 或 Windows 11 上安装。'
        'Installed OR (NETRELEASE AND NETRELEASE >= "#528040")~需要 Microsoft .NET Framework 4.8 或更高版本。请通过 Windows 更新安装后重试。'
    )
    if ($TestOnly) { $checks += '1 = 0~仅供只读打包检查，测试包无法安装。' }
    Write-MsiTable LaunchCondition 'Condition Description' 's255 l255' Condition $checks
    Write-MsiTable TextStyle 'TextStyle FaceName Size Color StyleBits' 's72 s32 i2 I4 I2' TextStyle @(
        'ChineseUI~Microsoft YaHei UI~9~~0'
        'Heading~Microsoft YaHei UI~12~~1'
    )
    Write-MsiTable Dialog 'Dialog HCentering VCentering Width Height Attributes Title Control_First Control_Default Control_Cancel' 's72 i2 i2 i2 i2 I4 L128 s50 S50 S50' Dialog @(
        'Maintenance~50~50~360~183~3~ACE 模式切换 4.31 卸载~Cancel~Cancel~Cancel'
        'Progress~50~50~380~154~1~ACE 模式切换 4.31~Cancel~~Cancel'
        'ConfirmCancel~50~50~315~111~3~ACE 模式切换 4.31~Continue~Continue~Continue'
        'Finish~50~50~380~163~3~ACE 模式切换 4.31~OK~OK~OK'
        'Canceled~50~50~380~154~3~ACE 模式切换 4.31~OK~OK~OK'
        'Failed~50~50~380~196~3~ACE 模式切换 4.31~OK~OK~OK'
        'InstallerError~50~50~380~163~65539~ACE 模式切换 4.31~ErrorText~~'
    )
    Write-MsiTable Control 'Dialog_ Control Type X Y Width Height Attributes Property Text Control_Next Help' 's72 s50 s20 i2 i2 i2 i2 I4 S50 L0 S50 L50' 'Dialog_ Control' @(
        'Maintenance~Title~Text~16~12~326~23~3~~{\Heading}确定卸载 ACE 模式切换吗？~~'
        'Maintenance~Desc~Text~16~43~326~37~3~~直接卸载不会撤销已应用的启动设置，日常模式暂停的组件可能仍无法启动。~~'
        'Maintenance~Restore~Text~16~83~326~48~3~~请先点「取消」，在主程序中选择「恢复原设置…」。没有备份时切回 ACE 模式。核对组件已恢复后再卸载。~~'
        'Maintenance~Line~Line~0~138~360~1~3~~~~'
        'Maintenance~Remove~PushButton~188~148~73~23~3~~卸载(&U)~Cancel~'
        'Maintenance~Cancel~PushButton~270~148~73~23~3~~取消(&C)~Remove~'
        'Progress~Title~Text~18~13~343~22~3~~{\Heading}安装中~~'
        'Progress~Stage~Text~18~42~343~16~3~~正在准备安装，请留意 Windows 的授权提示。~~'
        'Progress~Bar~ProgressBar~18~62~343~12~1~~~~'
        'Progress~Hint~Text~18~84~343~20~3~~请等待安装结果。安装完成后可选择打开软件。~~'
        'Progress~Line~Line~0~111~380~1~3~~~~'
        'Progress~Cancel~PushButton~284~121~78~23~3~~取消(&C)~~'
        'ConfirmCancel~Title~Text~17~13~281~22~3~~{\Heading}要取消安装吗？~~'
        'ConfirmCancel~Desc~Text~17~40~281~24~3~~取消后，请等待 Windows 结束本次安装。~~'
        'ConfirmCancel~Continue~PushButton~125~76~82~23~3~~继续安装(&C)~Stop~'
        'ConfirmCancel~Stop~PushButton~215~76~82~23~3~~取消安装(&X)~Continue~'
        'Finish~Title~Text~18~13~343~22~3~~{\Heading}安装完成~~'
        'Finish~Entry~Text~18~42~343~30~3~~可以立即打开软件，也可以稍后在开始菜单搜索「ACE 模式切换」。~~'
        'Finish~Desc~Text~18~78~343~37~3~~更换位置后，每个账户首次打开时会迁移自己的设置。只有在你确认后才会安装更新。~~'
        'Finish~Line~Line~0~120~380~1~3~~~~'
        'Finish~OpenApp~PushButton~181~130~94~23~3~~打开软件(&O)~OK~'
        'Finish~OK~PushButton~284~130~78~23~3~~完成(&F)~OpenApp~'
        'Canceled~Title~Text~18~13~343~22~3~~{\Heading}安装已取消~~'
        'Canceled~Desc~Text~18~43~343~54~3~~本次安装没有完成。如果取消了 Windows 授权，也可能看到此提示。准备好后可重新打开安装包。~~'
        'Canceled~Line~Line~0~111~380~1~3~~~~'
        'Canceled~OK~PushButton~284~121~78~23~3~~关闭(&C)~~'
        'Failed~Title~Text~18~13~343~22~3~~{\Heading}安装未完成~~'
        'Failed~Desc~Text~18~41~343~34~3~~请点「查看原因」并记下错误码。若直接运行 MSI 失败，请关闭向导，改用更新站的 EXE 并确认 Windows 管理员授权。~~'
        'Failed~LogLabel~Text~18~79~343~16~3~~本机安装日志（可能包含个人路径，请勿公开）~~'
        'Failed~Log~Text~18~97~343~51~3~~[MsiLogFileLocation]~~'
        'Failed~Line~Line~0~153~380~1~3~~~~'
        'Failed~Explain~PushButton~181~163~94~23~3~~查看原因(&D)~OK~'
        'Failed~OK~PushButton~284~163~78~23~3~~关闭(&C)~Explain~'
        'InstallerError~ErrorText~Text~18~15~343~95~131075~~~~'
        'InstallerError~Line~Line~0~120~380~1~3~~~~'
        'InstallerError~Abort~PushButton~146~130~88~23~3~~中止(&A)~~'
        'InstallerError~Cancel~PushButton~146~130~88~23~3~~取消(&C)~~'
        'InstallerError~Ignore~PushButton~146~130~88~23~3~~忽略(&I)~~'
        'InstallerError~No~PushButton~146~130~88~23~3~~否(&N)~~'
        'InstallerError~OK~PushButton~146~130~88~23~3~~确定(&O)~~'
        'InstallerError~Retry~PushButton~146~130~88~23~3~~重试(&R)~~'
        'InstallerError~Yes~PushButton~146~130~88~23~3~~是(&Y)~~'
    )
    Write-MsiTable ControlEvent 'Dialog_ Control_ Event Argument Condition Ordering' 's72 s50 s50 s255 S255 I2' 'Dialog_ Control_ Event Argument Condition' @(
        'Maintenance~Remove~Remove~ALL~1~1'
        'Maintenance~Remove~EndDialog~Return~1~2'
        'Maintenance~Cancel~EndDialog~Exit~1~1'
        'Progress~Cancel~SpawnDialog~ConfirmCancel~1~1'
        'ConfirmCancel~Continue~EndDialog~Return~1~1'
        'ConfirmCancel~Stop~EndDialog~Exit~1~1'
        'Finish~OpenApp~DoAction~OpenInstalledApp~1~1'
        'Finish~OpenApp~EndDialog~Return~1~2'
        'Finish~OK~EndDialog~Return~1~1'
        'Canceled~OK~EndDialog~Return~1~1'
        'Failed~Explain~DoAction~ExplainFailure~1~1'
        'Failed~OK~EndDialog~Return~1~1'
        'InstallerError~Abort~EndDialog~ErrorAbort~1~1'
        'InstallerError~Cancel~EndDialog~ErrorCancel~1~1'
        'InstallerError~Ignore~EndDialog~ErrorIgnore~1~1'
        'InstallerError~No~EndDialog~ErrorNo~1~1'
        'InstallerError~OK~EndDialog~ErrorOk~1~1'
        'InstallerError~Retry~EndDialog~ErrorRetry~1~1'
        'InstallerError~Yes~EndDialog~ErrorYes~1~1'
    )
    Write-MsiTable EventMapping 'Dialog_ Control_ Event Attribute' 's72 s50 s50 s50' 'Dialog_ Control_ Event' @(
        'Progress~Bar~SetProgress~Progress'
        'Progress~Stage~ActionText~Text'
    )
    Write-MsiTable ActionText 'Action Description Template' 's72 L0 L0' Action @(
        'InstallValidate~正在检查安装条件~'
        'InstallInitialize~正在准备安装~'
        'RemoveExistingProducts~正在升级已安装的版本~'
        'CreateFolders~正在创建程序和数据目录~'
        'InstallFiles~正在安装主程序和登录助手~'
        'CreateShortcuts~正在创建快捷方式~'
        'WriteRegistryValues~正在保存安装位置~'
        'RegisterProduct~正在登记版本信息~'
        'InstallFinalize~正在完成安装~'
        'Rollback~正在撤销本次安装~'
    )
    $initial = @(
        'FindRelatedProducts~~25'
        'AppSearch~~50'
        'LaunchConditions~~100'
        'ResolveLocations~~650'
        'CostInitialize~~800'
        'FileCost~~900'
        'CostFinalize~~1000'
    )
    Write-MsiTable InstallUISequence 'Action Condition Sequence' 's72 S255 I2' Action ($initial + @(
        'ChooseLocations~NOT Installed~500'
        'Maintenance~Installed AND NOT REINSTALL AND NOT UPGRADINGPRODUCTCODE~1210'
        'Progress~NOT Installed AND NOT REMOVE~1250'
        'ExecuteAction~~1300'
        'Finish~NOT Installed AND NOT REMOVE~-1'
        'Canceled~NOT Installed AND NOT REMOVE~-2'
        'Failed~NOT Installed AND NOT REMOVE~-3'
    ))
    Write-MsiTable InstallExecuteSequence 'Action Condition Sequence' 's72 S255 I2' Action ($initial + @(
        'InstallValidate~~1400'
        'InstallInitialize~~1500'
        'RemoveExistingProducts~ACE_OLDER AND NOT Installed~1510'
        'ProcessComponents~~1600'
        'UnpublishFeatures~~1800'
        'RemoveRegistryValues~~2600'
        'RemoveShortcuts~~3200'
        'RemoveFiles~~3500'
        'RemoveFolders~~3600'
        'CreateFolders~~3700'
        'InstallFiles~~4000'
        'CreateShortcuts~~4500'
        'WriteRegistryValues~~5000'
        'RegisterUser~~6000'
        'RegisterProduct~~6100'
        'PublishFeatures~~6300'
        'PublishProduct~~6400'
        'InstallFinalize~~6600'
    ))
    [void](Invoke-MsiMethod $db 'Commit')
} finally {
    Close-MsiCom $summary
    Close-MsiCom $db
    Close-MsiCom $installer
}
[IO.File]::Copy($msi, $outFile, $true)
Get-Item -LiteralPath $outFile | Select-Object FullName, Length
