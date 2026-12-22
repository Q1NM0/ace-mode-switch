[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Msi,
    [string]$Source = (Split-Path -Parent $PSScriptRoot),
    [switch]$TestOnly,
    [switch]$CheckLocationsOnly,
    [switch]$PassIdentity
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$package = (Get-Item -LiteralPath $Msi -ErrorAction Stop).FullName
$build = (Get-Item -LiteralPath $Source -ErrorAction Stop).FullName
$expected = @('AceModeSwitch.exe', 'ModeLogin.exe')
$upgradeCode = '{D233BB31-FF60-4704-84DD-BE4F4FC63878}'
$productCode = '{41000FAC-0D28-4C1D-A4FE-50F30D25A1BB}'
if ($TestOnly) { $productCode = '{15744590-2863-4C6F-9531-063DC756609E}' }
$componentIds = @{
    'AceModeSwitch.exe' = '{E01C9DD1-3AAA-4611-904D-4C16304F996C}'
    'ModeLogin.exe' = '{82B851C3-C4FA-4FEA-843D-D1DDC31DAACA}'
}
$method = [Reflection.BindingFlags]::InvokeMethod
$property = [Reflection.BindingFlags]::GetProperty

function Assert-Package([bool]$Result, [string]$Reason) {
    if (-not $Result) { throw "MSI validation failed. $Reason" }
}

function Close-InstallerObject($Instance) {
    if ($null -ne $Instance) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($Instance) }
}

function Read-PackageTable([string]$TableName, [string[]]$Columns) {
    $quote = [string][char]96
    $fields = ($Columns | ForEach-Object { $quote + $_ + $quote }) -join ','
    $sql = 'SELECT ' + $fields + ' FROM ' + $quote + $TableName + $quote
    $view = $database.GetType().InvokeMember('OpenView', $method, $null, $database, @($sql))
    try {
        [void]$view.GetType().InvokeMember('Execute', $method, $null, $view, $null)
        while ($true) {
            $record = $view.GetType().InvokeMember('Fetch', $method, $null, $view, $null)
            if ($null -eq $record) { break }
            try {
                $row = [ordered]@{}
                for ($index = 1; $index -le $Columns.Count; $index++) {
                    $row[$Columns[$index - 1]] = [string]$record.GetType().InvokeMember(
                        'StringData', $property, $null, $record, @($index))
                }
                [pscustomobject]$row
            } finally { Close-InstallerObject $record }
        }
    } finally { Close-InstallerObject $view }
}

function Read-PackageBytes([string]$sql) {
    $view = $database.GetType().InvokeMember('OpenView', $method, $null, $database, @($sql))
    try {
        [void]$view.GetType().InvokeMember('Execute', $method, $null, $view, $null)
        $record = $view.GetType().InvokeMember('Fetch', $method, $null, $view, $null)
        Assert-Package ($null -ne $record) "Missing embedded stream for $sql."
        try {
            $size = [int]$record.GetType().InvokeMember('DataSize', $property, $null, $record, @(1))
            Assert-Package ($size -gt 36 -and $size -le 16MB) "Unexpected stream size $size."
            $stream = New-Object IO.MemoryStream
            try {
                while ($stream.Position -lt $size) {
                    $count = [Math]::Min(16384, [int]($size - $stream.Position))
                    # msiReadStreamBytes returns a BSTR with exactly one character per byte.
                    $raw = $record.GetType().InvokeMember('ReadStream', $method, $null, $record, @(1, $count, 1))
                    $bytes = [byte[]][char[]]$raw
                    Assert-Package ($bytes.Length -eq $count) 'Truncated MSI stream.'
                    $stream.Write($bytes, 0, $bytes.Length)
                }
                return ,$stream.ToArray()
            } finally { $stream.Dispose() }
        } finally { Close-InstallerObject $record }
    } finally { Close-InstallerObject $view }
}

function Test-LocationActions {
    $binary = @(Read-PackageTable 'Binary' @('Name'))
    Assert-Package ($binary.Count -eq 1 -and $binary[0].Name -ceq 'Locations') 'Unexpected Binary table.'
    $actions = @(Read-PackageTable 'CustomAction' @('Action','Type','Source','Target'))
    Assert-Package ($actions.Count -eq 4) 'Expected two location actions and two explicit result buttons.'
    foreach ($name in 'ChooseLocations','ResolveLocations','OpenInstalledApp','ExplainFailure') {
        $row = @($actions | Where-Object { $_.Action -ceq $name })
        Assert-Package ($row.Count -eq 1 -and $row[0].Type -ceq '1' -and
            $row[0].Source -ceq 'Locations' -and $row[0].Target -ceq $name) "Incorrect $name action."
    }
    # Only the local build output is a trusted reference. Never load the
    # embedded library while verifying the package.
    $reference = (Get-FileHash -LiteralPath (Join-Path $PSScriptRoot 'SelectFolders.CA.dll') -Algorithm SHA256).Hash
    $bytes = Read-PackageBytes 'SELECT `Data` FROM `Binary` WHERE `Name`=''Locations'''
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $actual = [BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-','') }
    finally { $sha.Dispose() }
    Assert-Package ($actual -ceq $reference) 'Embedded location DLL does not match SelectFolders.CA.dll.'
    Write-Output "PASS CustomAction / Binary  SelectFolders.CA.dll  SHA-256 $actual"
}

function Get-LongName([string]$Name) {
    return (($Name.Split(':')[0]).Split('|')[-1])
}

function Test-LocationTables {
    $locations = @(Read-PackageTable 'Registry' @('Registry','Root','Key','Name','Value','Component_'))
    $expectedLocations = @{
        ProgramPath = '[AppFolder]'
        DataPath = '[DataFolder]'
        PreviousData = '[PreviousData]'
        PreviousApps = '[PreviousApps]'
        DesktopShortcut = '1'
    }
    Assert-Package ($locations.Count -eq $expectedLocations.Count) 'Unexpected location registry values.'
    foreach ($name in $expectedLocations.Keys) {
        $row = @($locations | Where-Object { $_.Name -ceq $name })
        $component = if ($name -ceq 'DesktopShortcut') { 'DesktopLink' } else { 'Application' }
        Assert-Package ($row.Count -eq 1 -and $row[0].Root -ceq '2' -and
            $row[0].Key -ceq 'SOFTWARE\LocalAceSwitch\Install' -and $row[0].Component_ -ceq $component -and
            $row[0].Value -ceq $expectedLocations[$name]) "Unexpected registry mapping for $name."
        if ($name -ceq 'DesktopShortcut') {
            Assert-Package ($row[0].Registry -ceq 'DesktopSetting') 'Unexpected desktop shortcut key path.'
        }
    }
    $folders = @(Read-PackageTable 'CreateFolder' @('Directory_','Component_'))
    $permissions = @(Read-PackageTable 'MsiLockPermissionsEx' @('LockObject','Table','SDDLText','Condition'))
    Assert-Package ($folders.Count -eq 2 -and $permissions.Count -eq 2) 'Unexpected folder or permission rows.'
    foreach ($name in 'AppFolder','DataFolder') {
        $folder = @($folders | Where-Object { $_.Directory_ -ceq $name })
        $acl = @($permissions | Where-Object { $_.LockObject -ceq $name })
        Assert-Package ($folder.Count -eq 1 -and $folder[0].Component_ -ceq 'Application' -and
            $acl.Count -eq 1 -and $acl[0].Table -ceq 'CreateFolder' -and !$acl[0].Condition -and
            $acl[0].SDDLText -ceq 'D:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;0x1200a9;;;BU)') "Incorrect access control for $name."
    }
    Write-Output 'PASS Application and data directories, permissions and stored locations'
}

# No installer session is created. OpenDatabase mode 0 is read-only.
$scratch = Join-Path $PSScriptRoot ('verify-' + [guid]::NewGuid().ToString('N'))
$cab = Join-Path $scratch 'payload.cab'
$unpacked = Join-Path $scratch 'extracted'
$installer = New-Object -ComObject WindowsInstaller.Installer
$database = $null
try {
    $database = $installer.GetType().InvokeMember('OpenDatabase', $method, $null, $installer, @($package, 0))
    $summary = $database.GetType().InvokeMember('SummaryInformation', $property, $null, $database, @(0))
    try {
        Assert-Package ($summary.GetType().InvokeMember('Property',$property,$null,$summary,@(7)) -ceq 'x64;2052') 'Wrong platform or language.'
        Assert-Package ([int]$summary.GetType().InvokeMember('Property',$property,$null,$summary,@(15)) -eq 2) 'Expected a compressed package.'
    } finally { Close-InstallerObject $summary }
    $tables = @(Read-PackageTable '_Tables' @('Name') | ForEach-Object { $_.Name })
    $allowedTables = 'Property','Directory','Component','Feature','FeatureComponents','File','Media',
        'Icon','Shortcut','Signature','RegLocator','AppSearch','LaunchCondition','Upgrade',
        'Binary','CustomAction','Registry','CreateFolder','MsiLockPermissionsEx',
        'TextStyle','Dialog','Control','ControlEvent','InstallUISequence','InstallExecuteSequence','EventMapping','ActionText'
    Assert-Package (@(Compare-Object $allowedTables $tables -CaseSensitive).Count -eq 0) 'Unexpected or missing tables.'
    Test-LocationActions
    Test-LocationTables
    if ($CheckLocationsOnly) { return }
    $productName = (Get-Item -LiteralPath (Join-Path $build $expected[0])).VersionInfo.ProductName
    $files = @(Read-PackageTable 'File' @('File','Component_','FileName','FileSize','Version','Attributes','Sequence') |
        Sort-Object { [int]$_.Sequence })
    $media = @(Read-PackageTable 'Media' @('DiskId','LastSequence','Cabinet'))
    $directories = @(Read-PackageTable 'Directory' @('Directory','Directory_Parent','DefaultDir'))
    $components = @(Read-PackageTable 'Component' @('Component','ComponentId','Directory_','Attributes','Condition','KeyPath'))
    $featureComponents = @(Read-PackageTable 'FeatureComponents' @('Feature_','Component_'))
    $shortcuts = @(Read-PackageTable 'Shortcut' @('Shortcut','Directory_','Name','Component_','Target','WkDir','Description','Arguments'))
    $upgrade = @(Read-PackageTable 'Upgrade' @('UpgradeCode','VersionMin','VersionMax','Language','Attributes','Remove','ActionProperty'))
    $launch = @(Read-PackageTable 'LaunchCondition' @('Condition') | ForEach-Object { $_.Condition })
    $ui = @(Read-PackageTable 'InstallUISequence' @('Action','Condition','Sequence') | Sort-Object { [int]$_.Sequence })
    $execute = @(Read-PackageTable 'InstallExecuteSequence' @('Action','Condition','Sequence') | Sort-Object { [int]$_.Sequence })
    $controls = @(Read-PackageTable 'Control' @('Dialog_','Control','Text'))
    $uiDialogs = @(Read-PackageTable 'Dialog' @('Dialog','Attributes','Control_First','Control_Default','Control_Cancel'))
    $mappings = @(Read-PackageTable 'EventMapping' @('Dialog_','Control_','Event','Attribute'))
    $descriptions = @(Read-PackageTable 'ActionText' @('Action','Description'))
    $events = @(Read-PackageTable 'ControlEvent' @('Dialog_','Control_','Event','Argument','Condition','Ordering'))
    $properties = @{}
    Read-PackageTable 'Property' @('Property','Value') | ForEach-Object { $properties[$_.Property] = $_.Value }
    $blob = Read-PackageBytes 'SELECT `Data` FROM `_Streams` WHERE `Name`=''payload.cab'''
} finally {
    Close-InstallerObject $database
    Close-InstallerObject $installer
}

Assert-Package ($productName -and $properties['ProductName'].StartsWith($productName) -and $properties['ALLUSERS'] -eq '1') 'ProductName or ALLUSERS.'
Write-Output "PASS Property  $($properties['ProductName'])  ALLUSERS=1"
Assert-Package ($properties['ProductCode'] -ceq $productCode -and $properties['UpgradeCode'] -ceq $upgradeCode -and
    $properties['ProductVersion'] -ceq '4.32.0' -and $properties['ProductLanguage'] -ceq '2052' -and
    $properties['REBOOT'] -ceq 'ReallySuppress' -and !$properties['ARPNOREMOVE'] -and !$properties['ARPSYSTEMCOMPONENT']) 'Product identity, reboot or removal policy.'
Assert-Package (($launch -ccontains '1 = 0') -eq $TestOnly.IsPresent) 'Test-only build mismatch.'
Assert-Package (($launch -ccontains 'Installed OR NOT ACE_SAME_OR_NEWER') -and
    $launch.Count -eq (3 + [int]$TestOnly.IsPresent)) 'Downgrade check or extra launch condition.'
$older = @($upgrade | Where-Object ActionProperty -CEQ 'ACE_OLDER')
$newer = @($upgrade | Where-Object ActionProperty -CEQ 'ACE_SAME_OR_NEWER')
Assert-Package ($upgrade.Count -eq 2 -and $older.Count -eq 1 -and $newer.Count -eq 1) 'Upgrade rows.'
foreach ($row in $upgrade) {
    Assert-Package ($row.UpgradeCode -ceq $upgradeCode -and !$row.Language -and !$row.Remove -and
        $properties['SecureCustomProperties'].Split(';') -ccontains $row.ActionProperty) 'UpgradeCode, language, REMOVE or secure properties.'
}
Assert-Package (!$older[0].VersionMin -and $older[0].VersionMax -ceq '4.32.0' -and $older[0].Attributes -ceq '0' -and
    $newer[0].VersionMin -ceq '4.32.0' -and !$newer[0].VersionMax -and $newer[0].Attributes -ceq '258') 'Unexpected related-version boundaries or flags.'
foreach ($supported in '3.2.0','4.0.0','4.1.0','4.2.0','4.3.0','4.4.0','4.5.0','4.6.0','4.7.0','4.8.0','4.9.0','4.10.0','4.11.0','4.12.0','4.13.0','4.14.0','4.15.0','4.16.0','4.17.0','4.18.0','4.19.0','4.20.0','4.21.0','4.22.0','4.23.0','4.24.0','4.25.0','4.26.0','4.27.0','4.28.0','4.29.0','4.30.0','4.31.0') {
    Assert-Package ([version]$supported -lt [version]$older[0].VersionMax) "Unsupported upgrade source $supported."
}
Assert-Package ($properties['SecureCustomProperties'] -ceq 'OSMAJOR;NETRELEASE;ACE_OLDER;ACE_SAME_OR_NEWER;ACEAPPDIR;ACEDATADIR;ACEDESKTOP') 'Unexpected secure properties.'
$preflight = 'FindRelatedProducts,AppSearch,LaunchConditions'
$cost = 'ResolveLocations,CostInitialize,FileCost,CostFinalize'
Assert-Package (($ui.Action -join ',') -ceq "Failed,Canceled,Finish,$preflight,ChooseLocations,$cost,Maintenance,Progress,ExecuteAction") 'UI sequence unexpectedly changed.'
foreach ($end in @{Failed=-3; Canceled=-2; Finish=-1}.GetEnumerator()) {
    $row = $ui | Where-Object Action -CEQ $end.Key
    Assert-Package ([int]$row.Sequence -eq $end.Value -and $row.Condition -ceq 'NOT Installed AND NOT REMOVE') "Exit page $($end.Key)"
}
Assert-Package (($uiDialogs | Where-Object Dialog -ceq 'Progress').Attributes -eq '1' -and
    ($ui | Where-Object Action -ceq 'Progress').Condition -ceq 'NOT Installed AND NOT REMOVE' -and
    ($uiDialogs | Where-Object Dialog -ceq 'Finish').Control_Default -ceq 'OK' -and
    ($uiDialogs | Where-Object Dialog -ceq 'ConfirmCancel').Control_Default -ceq 'Continue') 'Invalid defaults or modal progress.'
Assert-Package ($mappings.Count -eq 2 -and
    @($mappings | Where-Object { $_.Dialog_ -ceq 'Progress' -and $_.Control_ -ceq 'Bar' -and $_.Event -ceq 'SetProgress' -and $_.Attribute -ceq 'Progress' }).Count -eq 1 -and
    @($mappings | Where-Object { $_.Dialog_ -ceq 'Progress' -and $_.Control_ -ceq 'Stage' -and $_.Event -ceq 'ActionText' -and $_.Attribute -ceq 'Text' }).Count -eq 1 -and
    $descriptions.Action -ccontains 'InstallFiles' -and $descriptions.Action -ccontains 'CreateShortcuts') 'Missing live progress.'
Assert-Package ($properties['AceMainDigest'] -ceq (Get-FileHash -LiteralPath (Join-Path $build 'AceModeSwitch.exe')).Hash -and
    $properties['MsiLogging'] -ceq 'iweamo!') 'Wrong launch digest or logging configuration.'
Assert-Package (($execute.Action -join ',') -ceq "$preflight,$cost,InstallValidate,InstallInitialize,RemoveExistingProducts,ProcessComponents,UnpublishFeatures,RemoveRegistryValues,RemoveShortcuts,RemoveFiles,RemoveFolders,CreateFolders,InstallFiles,CreateShortcuts,WriteRegistryValues,RegisterUser,RegisterProduct,PublishFeatures,PublishProduct,InstallFinalize") 'Execute sequence unexpectedly changed.'
$choose = $ui | Where-Object Action -CEQ 'ChooseLocations'
Assert-Package ($choose.Sequence -ceq '500' -and $choose.Condition -ceq 'NOT Installed') 'Unexpected location picker condition.'
foreach ($resolve in (($ui + $execute) | Where-Object Action -CEQ 'ResolveLocations')) {
    Assert-Package ($resolve.Sequence -ceq '650' -and !$resolve.Condition) 'Unexpected location resolution sequence.'
}
$removal = $execute | Where-Object Action -CEQ 'RemoveExistingProducts'
Assert-Package ($removal.Condition -ceq 'ACE_OLDER AND NOT Installed' -and
    [int]$removal.Sequence -gt [int]($execute | Where-Object Action -CEQ 'InstallInitialize').Sequence -and
    [int]$removal.Sequence -lt [int]($execute | Where-Object Action -CEQ 'ProcessComponents').Sequence) 'Removal is not inside the transaction.'
Assert-Package (@($events | Where-Object { $_.Event -cnotin 'Remove','EndDialog','DoAction','SpawnDialog' }).Count -eq 0) 'Unexpected dialog event.'
$actions = @($events | Where-Object Event -ceq 'DoAction')
Assert-Package ($actions.Count -eq 2 -and
    @($actions | Where-Object { $_.Dialog_ -ceq 'Finish' -and $_.Control_ -ceq 'OpenApp' -and $_.Argument -ceq 'OpenInstalledApp' -and $_.Ordering -eq '1' }).Count -eq 1 -and
    @($actions | Where-Object { $_.Dialog_ -ceq 'Failed' -and $_.Control_ -ceq 'Explain' -and $_.Argument -ceq 'ExplainFailure' }).Count -eq 1 -and
    @($events | Where-Object { $_.Dialog_ -ceq 'Finish' -and $_.Control_ -ceq 'OpenApp' -and $_.Event -ceq 'EndDialog' -and $_.Ordering -eq '2' }).Count -eq 1 -and
    @($events | Where-Object { $_.Dialog_ -ceq 'Progress' -and $_.Event -ceq 'SpawnDialog' -and $_.Argument -ceq 'ConfirmCancel' }).Count -eq 1) 'Unexpected interactive actions.'
Assert-Package ((($controls | Where-Object Dialog_ -ceq 'Failed').Text -join '').Contains('[MsiLogFileLocation]')) 'Missing failure log location.'
Assert-Package ((($controls | Where-Object Dialog_ -ceq 'Failed').Text -join '').Contains('更新站的 EXE')) 'Missing standalone installer guidance.'
Write-Output 'PASS live MSI progress, explicit launch and diagnostic buttons, cancel and failure routes'
$errDialog = $uiDialogs | Where-Object Dialog -ceq 'InstallerError'
$errAnswers = @($events | Where-Object { $_.Dialog_ -ceq 'InstallerError' -and $_.Event -ceq 'EndDialog' })
Assert-Package ($properties['ErrorDialog'] -ceq 'InstallerError' -and
    $errDialog.Attributes -eq '65539' -and $errDialog.Control_First -ceq 'ErrorText' -and
    $errAnswers.Count -eq 7 -and
    !(Compare-Object @('ErrorAbort','ErrorCancel','ErrorIgnore','ErrorNo','ErrorOk','ErrorRetry','ErrorYes') $errAnswers.Argument -CaseSensitive)) 'Incomplete Windows Installer error dialog.'
$advice = ($controls | Where-Object Dialog_ -CEQ 'Maintenance').Text -join ''
Assert-Package ($advice.Contains('恢复原设置…') -and $advice.Contains('不会撤销') -and
    $properties['ARPCOMMENTS'].Contains('恢复原设置…') -and
    @($events | Where-Object { $_.Dialog_ -ceq 'Maintenance' -and $_.Event -ceq 'Remove' -and $_.Argument -ceq 'ALL' -and $_.Condition -eq '1' }).Count -eq 1) 'Uninstall reminder or removal command.'
$finish = ($controls | Where-Object Dialog_ -CEQ 'Finish').Text -join ''
Assert-Package ($finish.Contains('确认后才会安装更新') -and $finish.Contains('首次打开时会迁移')) 'Missing migration or update notice.'
Write-Output 'PASS Version 4.32.0, upgrade range includes 3.2, 4.0, 4.1, 4.2, 4.3, 4.4, 4.5, 4.6, 4.7, 4.8, 4.9, 4.10, 4.11, 4.12, 4.13, 4.14, 4.15, 4.16, 4.17, 4.18, 4.19, 4.20, 4.21, 4.22, 4.23, 4.24, 4.25, 4.26, 4.27, 4.28, 4.29, 4.30 and 4.31, downgrade protection and consent notices'
Assert-Package ($media.Count -eq 1 -and $media[0].DiskId -eq '1' -and
    $media[0].LastSequence -eq '2' -and $media[0].Cabinet -ceq '#payload.cab') 'Incorrect media mapping.'
Assert-Package ($files.Count -eq 2 -and $files[0].Sequence -eq '1' -and $files[1].Sequence -eq '2' -and
    $files.File -ccontains $expected[0] -and $files.File -ccontains $expected[1]) 'File IDs or sequence.'
Write-Output 'PASS Media / File  #payload.cab  2 members'

$dirs = @{}
foreach ($entry in $directories) { $dirs[$entry.Directory] = $entry }
Assert-Package ($dirs.Count -eq 7 -and $dirs.ContainsKey('TARGETDIR') -and $dirs['ProgramFiles64Folder'].Directory_Parent -ceq 'TARGETDIR' -and
    $dirs['DesktopFolder'].Directory_Parent -ceq 'TARGETDIR' -and $dirs['DesktopFolder'].DefaultDir -ceq '.' -and
    $dirs['CommonAppDataFolder'].Directory_Parent -ceq 'TARGETDIR' -and
    $dirs['DataFolder'].Directory_Parent -ceq 'CommonAppDataFolder' -and
    (Get-LongName $dirs['DataFolder'].DefaultDir) -ceq 'Local ACE Mode Switch Data' -and
    $dirs['ProgramMenuFolder'].Directory_Parent -ceq 'TARGETDIR') 'Missing standard directory.'
$app = @($directories | Where-Object {
    $_.Directory_Parent -ceq 'ProgramFiles64Folder' -and (Get-LongName $_.DefaultDir) -eq 'Local ACE Mode Switch'
})
Assert-Package ($app.Count -eq 1 -and $app[0].Directory -ceq 'AppFolder') 'Incorrect application folder.'
$appId = $app[0].Directory
$mainComponent = $null
foreach ($file in $files) {
    $sourceFile = Get-Item -LiteralPath (Join-Path $build $file.File)
    Assert-Package ((Get-LongName $file.FileName) -ceq $file.File -and
        [long]$file.FileSize -eq $sourceFile.Length -and [int]$file.Attributes -eq 16384 -and
        $file.Version -eq $sourceFile.VersionInfo.FileVersion -and
          ($file.Version -eq '4.32.0.0' -or ($TestOnly -and $file.Version -eq '4.31.0.0'))) "Incorrect file metadata for $($file.File)."
    $component = @($components | Where-Object { $_.Component -ceq $file.Component_ })
    Assert-Package ($component.Count -eq 1 -and $component[0].Directory_ -ceq $appId -and
        $component[0].Attributes -ceq '256' -and !$component[0].Condition -and
        $component[0].ComponentId -ceq $componentIds[$file.File] -and
        $component[0].KeyPath -ceq $file.File) "Invalid x64 component for $($file.File)."
    if ($file.File -ceq $expected[0]) { $mainComponent = $file.Component_ }
}
Assert-Package ($components.Count -eq 3 -and @($components.ComponentId | Sort-Object -Unique).Count -eq 3) 'Unexpected components.'
$desktop = @($components | Where-Object Component -CEQ 'DesktopLink')
Assert-Package ($desktop.Count -eq 1 -and $desktop[0].ComponentId -ceq '{9039A7D6-C27F-4BBB-82A1-BDBA65C7B422}' -and
    $desktop[0].Directory_ -ceq $appId -and $desktop[0].Attributes -ceq '260' -and
    $desktop[0].Condition -ceq 'ACEDESKTOP = "1"' -and $desktop[0].KeyPath -ceq 'DesktopSetting') 'Unexpected desktop shortcut component.'
Assert-Package ($featureComponents.Count -eq 3 -and @($featureComponents | Where-Object Feature_ -CNE 'Complete').Count -eq 0 -and
    @(Compare-Object $featureComponents.Component_ @('Application','LoginHelper','DesktopLink') -CaseSensitive).Count -eq 0) 'Incomplete feature mapping.'
Write-Output 'PASS Directory / Component  AppFolder + DataFolder  x64'
Assert-Package ($shortcuts.Count -eq 3 -and $shortcuts.Shortcut -ccontains 'AceStart' -and
    $shortcuts.Shortcut -ccontains 'AceRestoreDisplay' -and $shortcuts.Shortcut -ccontains 'AceDesktop') 'Expected application and restore links plus optional desktop link.'
$link = $shortcuts | Where-Object Shortcut -CEQ 'AceStart'
Assert-Package (($link.Directory_ -ceq 'ProgramMenuFolder' -or $dirs[$link.Directory_].Directory_Parent -ceq 'ProgramMenuFolder') -and
    $link.Component_ -ceq $mainComponent -and $link.WkDir -ceq $appId -and
    $link.Target -cin @('[#AceModeSwitch.exe]', ('[' + $appId + ']AceModeSwitch.exe')) -and
    !$link.Arguments -and $link.Description -ceq '切换日常模式和 ACE 模式' -and
    (Get-LongName $link.Name).StartsWith($productName)) 'Incorrect shortcut, target or working folder.'
Write-Output "PASS Shortcut  $($link.Name) -> $($link.Target)"
$link = $shortcuts | Where-Object Shortcut -CEQ 'AceRestoreDisplay'
Assert-Package ($link.Directory_ -ceq 'ProgramMenuFolder' -and $link.Component_ -ceq $mainComponent -and
    $link.WkDir -ceq $appId -and $link.Target -ceq '[#AceModeSwitch.exe]' -and
    $link.Arguments -ceq '--restore-display' -and $link.Description -ceq '恢复 ACE 模式切换保存的显示设置' -and
    (Get-LongName $link.Name) -ceq '恢复显示设置') 'Unexpected display recovery shortcut.'
Write-Output "PASS Restore display shortcut  $($link.Name) -> $($link.Target) $($link.Arguments)"
$link = $shortcuts | Where-Object Shortcut -CEQ 'AceDesktop'
Assert-Package ($link.Directory_ -ceq 'DesktopFolder' -and $link.Component_ -ceq 'DesktopLink' -and
    $link.WkDir -ceq $appId -and $link.Target -ceq '[#AceModeSwitch.exe]' -and !$link.Arguments -and
    $link.Description -ceq '打开 ACE 模式切换' -and (Get-LongName $link.Name) -ceq $productName) 'Unexpected desktop shortcut.'
Write-Output "PASS Optional desktop shortcut  $($link.Name) -> $($link.Target)"

# Parse the member list first. Reject paths, extra members or a sequence mismatch before invoking expand.
Assert-Package ([Text.Encoding]::ASCII.GetString($blob, 0, 4) -ceq 'MSCF' -and
    [BitConverter]::ToUInt32($blob, 8) -eq $blob.Length -and
    [BitConverter]::ToUInt16($blob, 28) -eq 2 -and
    ([BitConverter]::ToUInt16($blob, 30) -band 3) -eq 0) 'Unexpected cabinet header.'
$position = [int][BitConverter]::ToUInt32($blob, 16)
foreach ($file in $files) {
    Assert-Package ([BitConverter]::ToUInt32($blob, $position) -eq [long]$file.FileSize) 'Cabinet member size.'
    $position += 16
    $end = [Array]::IndexOf($blob, [byte]0, $position)
    Assert-Package ($end -gt $position -and
        [Text.Encoding]::ASCII.GetString($blob, $position, $end - $position) -ceq $file.File) 'Cabinet member name or order.'
    $position = $end + 1
}
[void](New-Item -ItemType Directory -Path $scratch)
[void](New-Item -ItemType Directory -Path $unpacked)
[IO.File]::WriteAllBytes($cab, $blob)
$expand = Join-Path ([Environment]::SystemDirectory) 'expand.exe'
$result = & $expand $cab '-F:*' $unpacked 2>&1
Assert-Package ($LASTEXITCODE -eq 0) "expand.exe failed. $result"
$members = @(Get-ChildItem -LiteralPath $unpacked -Force)
Assert-Package ($members.Count -eq 2 -and $members.Name -ccontains $expected[0] -and
    $members.Name -ccontains $expected[1]) 'Unexpected extracted files.'
foreach ($name in $expected) {
    $actual = (Get-FileHash -LiteralPath (Join-Path $unpacked $name) -Algorithm SHA256).Hash
    $reference = (Get-FileHash -LiteralPath (Join-Path $build $name) -Algorithm SHA256).Hash
    Assert-Package ($actual -eq $reference) "SHA-256 mismatch for $name."
    Write-Output "PASS SHA-256  $name  $actual"
}
Write-Output "PASS Read-only package check  $package"
Write-Output "Extracted under $unpacked"
if ($PassIdentity) {
    [pscustomobject]@{ ProductCode=$properties['ProductCode'];Version=$properties['ProductVersion'] }
}
