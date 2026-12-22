[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$Msi,
    [switch]$TestOnly
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$path = (Get-Item -LiteralPath $Msi).FullName
if ([IO.Path]::GetExtension($path) -ine '.msi') { throw 'Expected a local .msi.' }
if (-not [Environment]::Is64BitProcess) { throw 'Use a 64-bit PowerShell process.' }

function Close-ProbeCom($Value) {
    if ($null -ne $Value) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($Value) }
}

function Read-ProbeColumn($Database, [string]$Query) {
    $view = $Database.GetType().InvokeMember('OpenView','InvokeMethod',$null,$Database,@($Query))
    try {
        [void]$view.GetType().InvokeMember('Execute','InvokeMethod',$null,$view,$null)
        while ($true) {
            $record = $view.GetType().InvokeMember('Fetch','InvokeMethod',$null,$view,$null)
            if ($null -eq $record) { break }
            try {
                [string]$record.GetType().InvokeMember('StringData','GetProperty',$null,$record,@(1))
            } finally { Close-ProbeCom $record }
        }
    } finally { Close-ProbeCom $view }
}

function Get-ProbeProperty([string]$Name) {
    [string]$session.GetType().InvokeMember('Property','GetProperty',$null,$session,@($Name))
}

function Set-ProbeLocation([string]$Name, [string]$Value) {
    if ($Name -cnotin 'ACEAPPDIR','ACEDATADIR') { throw 'Unexpected location input.' }
    [void]$session.GetType().InvokeMember('Property','SetProperty',$null,$session,@($Name,$Value))
}

function Assert-ProbeIdentity {
    if ((Get-ProbeProperty 'ProductCode') -cne $expectedCode -or
        (Get-ProbeProperty 'UpgradeCode') -cne '{D233BB31-FF60-4704-84DD-BE4F4FC63878}' -or
        (Get-ProbeProperty 'ProductVersion') -cne '4.32.0') { throw 'Unexpected package identity.' }
}

function Test-ProbeCondition([string]$Expression, [int]$Expected) {
    $result = $session.GetType().InvokeMember('EvaluateCondition','InvokeMethod',$null,$session,@($Expression))
    if ($result -ne $Expected) { throw "Condition returned $result instead of $Expected for $Expression" }
}

function Invoke-ProbeAction([string]$Action) {
    if ($Action -cnotin @('FindRelatedProducts','AppSearch','LaunchConditions','ResolveLocations','CostInitialize','FileCost','CostFinalize')) {
        throw 'Action not permitted in a read-only session.'
    }
    $result = $session.GetType().InvokeMember('DoAction','InvokeMethod',$null,$session,@($Action))
    if ($result -ne 1) { throw "$Action returned $result" }
    Write-Output "PASS $Action"
}

# Keep the verified package open without sharing write/delete access until the session ends.
$lock = [IO.File]::Open($path,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
$installer = $db = $session = $null
$previousUi = $null
try {
    # Check the table allowlist, both exports and the complete embedded DLL
    # against the local build under this lock. Never open a session on failure.
    & (Join-Path $PSScriptRoot 'Validate.ps1') -Msi $path -CheckLocationsOnly
    $installer = New-Object -ComObject WindowsInstaller.Installer
    $db = $installer.GetType().InvokeMember('OpenDatabase','InvokeMethod',$null,$installer,@($path,0))
    $conditions = @(Read-ProbeColumn $db 'SELECT `Condition` FROM `LaunchCondition`')
    $desktop = @(Read-ProbeColumn $db 'SELECT `Condition` FROM `Component` WHERE `Component`=''DesktopLink''')
    if ($desktop.Count -ne 1 -or $desktop[0] -cne 'ACEDESKTOP = "1"') { throw 'Unexpected desktop shortcut condition.' }
    $remove = @(Read-ProbeColumn $db 'SELECT `Condition` FROM `InstallExecuteSequence` WHERE `Action`=''RemoveExistingProducts''')
    if ($remove.Count -ne 1 -or $remove[0] -cne 'ACE_OLDER AND NOT Installed') {
        throw 'Unexpected major upgrade removal condition.'
    }
    $windows = @($conditions | Where-Object { $_ -cmatch '\bOSMAJOR\b' })
    $framework = @($conditions | Where-Object { $_ -cmatch '\bNETRELEASE\b' })
    $downgrade = 'Installed OR NOT ACE_SAME_OR_NEWER'
    $expectedCode = '{41000FAC-0D28-4C1D-A4FE-50F30D25A1BB}'
    if ($TestOnly) { $expectedCode = '{15744590-2863-4C6F-9531-063DC756609E}' }
    if ($conditions.Count -ne (3 + [int]$TestOnly.IsPresent) -or $windows.Count -ne 1 -or $framework.Count -ne 1 -or
        $conditions -cnotcontains $downgrade -or ($conditions -ccontains '1 = 0') -ne $TestOnly.IsPresent) {
        throw 'Unexpected Windows, .NET Framework, downgrade or test-package condition.'
    }
    foreach ($table in 'InstallUISequence','InstallExecuteSequence') {
        $query = 'SELECT `Action` FROM `' + $table + '` WHERE `Sequence` > 0 AND `Sequence` <= 1000 ORDER BY `Sequence`'
        $sequence = @(Read-ProbeColumn $db $query)
        $expectedSequence = 'FindRelatedProducts,AppSearch,LaunchConditions,'
        if ($table -ceq 'InstallUISequence') { $expectedSequence += 'ChooseLocations,' }
        $expectedSequence += 'ResolveLocations,CostInitialize,FileCost,CostFinalize'
        if (($sequence -join ',') -cne $expectedSequence) {
            throw "Unexpected preliminary sequence in $table."
        }
    }
    Write-Output 'PASS Both preliminary sequences match. Location picker will not be invoked.'
    # Option 1 opens a safe session, ignoring installed product state. Do not run any sequence.
    $previousUi = $installer.GetType().InvokeMember('UILevel','GetProperty',$null,$installer,$null)
    [void]$installer.GetType().InvokeMember('UILevel','SetProperty',$null,$installer,@(2))
    $session = $installer.GetType().InvokeMember('OpenPackage','InvokeMethod',$null,$installer,@($path,1))
    Assert-ProbeIdentity
    Invoke-ProbeAction 'FindRelatedProducts'
    $old = Get-ProbeProperty 'ACE_OLDER'
    $new = Get-ProbeProperty 'ACE_SAME_OR_NEWER'
    $previous = [ordered]@{
        '3.2.0' = '{D468A621-F790-4475-A84F-DC8EEE652BA3}'
        '4.0.0' = '{7B9AA103-5CA2-4C51-8257-7A68F2CDC4C2}'
        '4.1.0' = '{3E2C68E0-BEB2-4BCD-9632-D108BF53EE58}'
        '4.2.0' = '{E815C9A4-C4C9-4F52-BD5B-2B97B52805B1}'
        '4.3.0' = '{C4693703-C4CA-420C-A9C3-959E56888470}'
        '4.4.0' = '{E0DCDC43-107D-4A2D-901F-F668A7F51A0F}'
        '4.5.0' = '{A333624D-21A3-41C3-ADDD-F19DD8455540}'
        '4.6.0' = '{1EEAE4BA-F59B-49CE-A939-82BA75E80E6C}'
        '4.7.0' = '{FE3F6A90-7615-405D-841A-538285F85D04}'
        '4.8.0' = '{9DDF9822-8100-4725-83FB-40FE825A0B7B}'
        '4.9.0' = '{C62AA823-260E-4AEF-A2C5-BB613C329D6B}'
        '4.10.0' = '{581F4086-D79E-4E2C-AC56-7663F544A053}'
        '4.11.0' = '{859C1A17-9D89-48AC-AA15-4512E1D4DBC3}'
        '4.12.0' = '{692CBB08-2551-4BB3-BE10-14A96DC9EE0A}'
        '4.13.0' = '{578CADC0-B072-4B68-BEBF-413F6134F8D0}'
        '4.14.0' = '{2DD2998E-351E-42F8-8B4B-07C4572CA338}'
        '4.15.0' = '{7EDE3135-1F8F-43D3-BFA0-295AD66C55F0}'
        '4.16.0' = '{1FA3BBFD-EF4C-4E4A-B87C-4867532E461B}'
        '4.17.0' = '{9C8C3366-B2A6-4A86-8534-3B3A12E13524}'
        '4.18.0' = '{BDFC4FA9-B2C8-4342-827E-B2327BFCD244}'
        '4.19.0' = '{D0CA83D7-73A3-40DB-8130-989081DFC6AD}'
        '4.20.0' = '{1733D45C-6E27-4325-8088-65B0067DDC4D}'
        '4.21.0' = '{C0DEED60-6794-4432-8BDC-474362C22721}'
        '4.22.0' = '{6E9B5A1F-12F8-4FAE-AA79-DE8E5172945B}'
        '4.23.0' = '{C732C763-B6D5-418F-A523-BDE73F9EE140}'
        '4.24.0' = '{20774F19-473D-4E1A-A301-1DF842D86481}'
        '4.25.0' = '{28506035-0447-45FA-B8D4-E5815608314B}'
        '4.26.0' = '{4C34EB84-0ADC-41DF-82C8-1C87D7B6BEB7}'
        '4.27.0' = '{1A3CDA5B-85D7-4B89-8D71-84E140D1CA68}'
        '4.28.0' = '{8B77DF24-11FC-4813-AA42-1EA1A506CB3C}'
        '4.29.0' = '{A8C80F85-6442-4B59-B1D8-396AA663D2AC}'
        '4.30.0' = '{5F7D3CE6-4582-4B56-9E51-B01F2C22A3BE}'
        '4.31.0' = '{96F1841F-146D-4154-A717-8BBB8C4AC30B}'
    }
    foreach ($version in $previous.Keys) {
        $prev = $previous[$version]
        if ((Test-Path -LiteralPath ('HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\' + $prev)) -and
            $old.Split(';') -notcontains $prev) { throw "Installed $version package was not detected." }
        if ($new.Split(';') -contains $prev) { throw "$version was incorrectly detected as a newer version." }
    }
    Write-Output "PASS Related products. Upgrade candidates [$old]. Equal or newer [$new]."
    Invoke-ProbeAction 'AppSearch'
    $major = Get-ProbeProperty 'OSMAJOR'
    $release = Get-ProbeProperty 'NETRELEASE'
    $nt64 = Get-ProbeProperty 'VersionNT64'
    Write-Output "OSMAJOR=$major NETRELEASE=$release VersionNT64=$nt64"
    if ($major -cne '#10' -or -not $nt64 -or $release -notmatch '^#[0-9]+$' -or
        [int]$release.Substring(1) -lt 528040 -or (Get-ProbeProperty 'Installed')) {
        throw 'Unexpected environment values or installed product state.'
    }
    Test-ProbeCondition $windows[0] 1
    Test-ProbeCondition $framework[0] 1
    Test-ProbeCondition $downgrade ([int][string]::IsNullOrEmpty($new))
    Test-ProbeCondition ($downgrade.Replace('ACE_SAME_OR_NEWER','ACE_MISSING_PRODUCT')) 1
    Test-ProbeCondition ($downgrade.Replace('ACE_SAME_OR_NEWER','1')) 0
    Test-ProbeCondition ($downgrade.Replace('ACE_SAME_OR_NEWER','1').Replace('Installed','1')) 1
    Test-ProbeCondition $remove[0] ([int]![string]::IsNullOrEmpty($old))
    Test-ProbeCondition ($remove[0].Replace('ACE_OLDER','ACE_MISSING_PRODUCT')) 0
    Test-ProbeCondition ($remove[0].Replace('ACE_OLDER','1')) 1
    Test-ProbeCondition ($remove[0].Replace('ACE_OLDER','1').Replace('Installed','1')) 0
    Write-Output 'PASS Downgrade blocked for new installs. Maintenance and removal allowed.'
    # Substitute literals for boundary tests without changing system properties.
    Test-ProbeCondition ($windows[0].Replace('OSMAJOR','"#6"')) 0
    Test-ProbeCondition ($windows[0].Replace('VersionNT64','ACE_MISSING_NT64')) 0
    Test-ProbeCondition ($framework[0].Replace('NETRELEASE','ACE_MISSING_RELEASE')) 0
    Test-ProbeCondition ($framework[0].Replace('NETRELEASE','"#528039"')) 0
    Test-ProbeCondition ($framework[0].Replace('NETRELEASE','"#528040"')) 1
    Test-ProbeCondition ($desktop[0].Replace('ACEDESKTOP','"1"')) 1
    Test-ProbeCondition ($desktop[0].Replace('ACEDESKTOP','"0"')) 0
    Write-Output 'PASS Desktop shortcut condition accepts on and rejects off.'
    Write-Output 'PASS Current machine and simulated x86, older Windows, absent .NET and .NET 4.8 threshold conditions.'
    if ($TestOnly) {
        Test-ProbeCondition '1 = 0' 0
        Write-Output 'PASS TEST-ONLY package blocks installation. LaunchConditions action skipped.'
    } elseif (!$new) {
        Invoke-ProbeAction 'LaunchConditions'
    } else {
        Write-Output 'PASS Equal or newer install detected. LaunchConditions dialog suppressed in read-only check.'
    }
    # Restricted sessions refuse all custom actions. Open the same locked
    # package in quiet mode for the verified resolver and costing only.
    Close-ProbeCom $session
    $session = $null
    $session = $installer.GetType().InvokeMember('OpenPackage','InvokeMethod',$null,$installer,@($path,0))
    Assert-ProbeIdentity
    # Resolve fresh, non-existent paths. Prefer separate fixed NTFS volumes.
    # These property changes are confined to the current MSI session.
    $osRoot = [IO.Path]::GetPathRoot([Environment]::SystemDirectory)
    $appRoot = $osRoot
    foreach ($drive in [IO.DriveInfo]::GetDrives()) {
        if ($drive.DriveType -eq 'Fixed' -and $drive.IsReady -and
            $drive.Name -ine $osRoot -and $drive.DriveFormat -ieq 'NTFS') {
            $appRoot = $drive.Name
            break
        }
    }
    $id = [guid]::NewGuid().ToString('N').Substring(0,12)
    $paths = @{
        AppFolder = Join-Path $appRoot ("ACE App " + [char]0x7A0B + [char]0x5E8F + " $id")
        DataFolder = Join-Path $osRoot ("ACE Data " + [char]0x6570 + [char]0x636E + " $id")
        ProgramMenuFolder = [Environment]::GetFolderPath('CommonPrograms')
        DesktopFolder = [Environment]::GetFolderPath('CommonDesktopDirectory')
    }
    $testPaths = @($paths.AppFolder, $paths.DataFolder)
    foreach ($candidate in $testPaths) {
        if (Test-Path -LiteralPath $candidate) { throw 'Unexpected existing test path.' }
    }
    Set-ProbeLocation 'ACEAPPDIR' $paths.AppFolder
    Set-ProbeLocation 'ACEDATADIR' $paths.DataFolder
    if (Get-ProbeProperty 'Installed') {
        $registered = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\LocalAceSwitch\Install'
        $paths.AppFolder = $registered.ProgramPath.TrimEnd('\')
        $paths.DataFolder = $registered.DataPath.TrimEnd('\')
        Write-Output 'Maintenance session must keep registered locations despite new inputs.'
    }
    Invoke-ProbeAction 'ResolveLocations'
    foreach ($key in 'AppFolder','DataFolder') {
        if ((Get-ProbeProperty $key).TrimEnd('\') -ine $paths[$key]) { throw "Unexpected resolved $key." }
    }
    Invoke-ProbeAction 'CostInitialize'
    Invoke-ProbeAction 'FileCost'
    Invoke-ProbeAction 'CostFinalize'
    foreach ($key in $paths.Keys) {
        $target = [string]$session.GetType().InvokeMember('TargetPath','GetProperty',$null,$session,@($key))
        if ($target.TrimEnd('\') -ine $paths[$key].TrimEnd('\')) { throw "$key resolved to $target instead of $($paths[$key])" }
        Write-Output "PASS $key=$target"
    }
    foreach ($candidate in $testPaths) {
        if (Test-Path -LiteralPath $candidate) { throw 'Read-only probe unexpectedly created a test path.' }
    }
    Write-Output "PASS Safe MSI session ended at CostFinalize. $path"
} finally {
    Close-ProbeCom $session
    Close-ProbeCom $db
    try {
        if ($null -ne $previousUi) {
            [void]$installer.GetType().InvokeMember('UILevel','SetProperty',$null,$installer,@([int]$previousUi))
        }
    } finally {
        Close-ProbeCom $installer
        $lock.Dispose()
    }
}
