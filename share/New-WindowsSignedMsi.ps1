#requires -Version 7.4
[CmdletBinding(DefaultParameterSetName='Check')]
param(
    [Parameter(ParameterSetName='Check')][switch]$Check,
    [Parameter(ParameterSetName='Sign',Mandatory)][ValidatePattern('\A[0-9A-Fa-f]{40}\z')][string]$Thumbprint,
    [Parameter(ParameterSetName='Sign')][ValidateSet('CurrentUser','LocalMachine')][string]$Store='CurrentUser',
    [Parameter(ParameterSetName='Sign')][uri]$TimestampUrl='http://timestamp.digicert.com/'
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if (!$IsWindows -or ![Environment]::Is64BitProcess) { throw '请使用 Windows 64 位 PowerShell 7.4 或更高版本。' }
. (Join-Path $PSScriptRoot 'WindowsSigning.ps1')
$tool = Get-AceSignTool
$root = Split-Path -Parent $PSScriptRoot
$executables = @('AceModeSwitch.exe','ModeLogin.exe')
if ($PSCmdlet.ParameterSetName -eq 'Check') {
    $certs = @(Get-ChildItem -LiteralPath 'Cert:\CurrentUser\My','Cert:\LocalMachine\My' -CodeSigningCert |
        Where-Object { $_.HasPrivateKey -and $_.Subject -ne $_.Issuer -and $_.NotBefore -le (Get-Date) -and $_.NotAfter -gt (Get-Date) })
    [pscustomobject]@{
        SignTool = $tool
        CandidateCount = $certs.Count
        Result = if (!$certs.Count) {'缺少可用证书。只检查，不签名、不发布。'} else {'已发现候选证书。正式使用前请核对发布者、指纹及公开信任范围。'}
    }
    return
}

# Never sign the installed files, original build outputs or published packages in place.
$cert = Get-AceWindowsCert $Store $Thumbprint
$versions = foreach ($name in $executables) {
    $file = Get-Item -LiteralPath (Join-Path $root $name)
    if ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw '不能签名重解析点。' }
    if ($file.VersionInfo.ProductName -cne 'ACE 模式切换') { throw '待签名的程序与本项目不符。' }
    [version]$file.VersionInfo.FileVersion
}
if ($versions[0] -ne $versions[1] -or $versions[0].Revision -ne 0) { throw '两份 EXE 的版本不一致或版本格式无效。' }
$version = [version]$versions[0].ToString(3)
if ($version -le [version]'4.27.0') { throw '4.27 已经公开发布，请先为下一版递增版本和 MSI ProductCode。' }
$site = Join-Path $root 'ace-mode-updates'
if (Test-Path -LiteralPath (Join-Path $site '.sites-checkout\.openai\hosting.json')) { $site = Join-Path $site '.sites-checkout' }
$dist = Join-Path $site 'dist'
if (Test-Path -LiteralPath $dist) {
    foreach ($item in Get-ChildItem -LiteralPath $dist -File) {
        if ($item.Name -match '^ACE-Mode-Switch-(\d+\.\d+\.\d+)-x64\.msi$' -and [version]$Matches[1] -ge $version) {
            throw '该版本或更高版本已存在。请先递增正式版本号。'
        }
    }
}
$dir = Join-Path $PSScriptRoot ('signing-' + [guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $dir)
foreach ($name in ($executables + 'AceSwitch.ico')) {
    [IO.File]::Copy((Join-Path $root $name),(Join-Path $dir $name),$false)
}
foreach ($name in $executables) {
    Invoke-AceWindowsSignature $tool (Join-Path $dir $name) $cert.Thumbprint $Store $TimestampUrl
}
$pending = Join-Path $dir 'pending.msi'
& (Join-Path $PSScriptRoot 'BuildMsi.ps1') -Source $dir -Output $pending | Out-Null
& (Join-Path $PSScriptRoot 'Validate.ps1') -Source $dir -Msi $pending | Out-Null
Invoke-AceWindowsSignature $tool $pending $cert.Thumbprint $Store $TimestampUrl
& (Join-Path $PSScriptRoot 'Validate.ps1') -Source $dir -Msi $pending | Out-Null
& (Join-Path $PSScriptRoot 'Probe.ps1') -Msi $pending | Out-Null
foreach ($name in $executables) {
    Assert-AceWindowsSignature $tool (Join-Path $dir $name) $cert.Thumbprint
}
$final = Join-Path $dir "ACE-Mode-Switch-$version-x64.msi"
[IO.File]::Move($pending,$final,$false)
Assert-AceWindowsSignature $tool $final $cert.Thumbprint
[pscustomobject]@{ Msi=$final; Source=$dir; Version=$version; Thumbprint=$cert.Thumbprint; SHA256=(Get-FileHash -LiteralPath $final -Algorithm SHA256).Hash }
