#requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Msi,
    [Parameter(Mandatory)][string]$Output,
    [ValidatePattern('\A[0-9A-Fa-f]{40}\z')][string]$WindowsThumbprint,
    [ValidateSet('CurrentUser','LocalMachine')][string]$Store='CurrentUser',
    [uri]$TimestampUrl='http://timestamp.digicert.com/'
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
$root = Split-Path -Parent $PSScriptRoot
$package = Get-Item -LiteralPath $Msi
$destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
if ($package.Extension -ine '.msi' -or $package.Name -like 'TEST-ONLY-*' -or
    $package.Attributes -band [IO.FileAttributes]::ReparsePoint -or $package.Length -gt 32MB -or
    [IO.Path]::GetExtension($destination) -ine '.exe') { throw '请选择正式 MSI 和 EXE 输出路径。' }
if (Test-Path -LiteralPath $destination) { throw '已存在此安装程序，请先核对版本，不要重写已发布的文件。' }
$signed = $PSBoundParameters.ContainsKey('WindowsThumbprint')
$source = if ($signed) { $package.DirectoryName } else { $root }
$locks = @()
try {
    foreach ($file in ($package.FullName,(Join-Path $source 'AceModeSwitch.exe'),(Join-Path $source 'ModeLogin.exe'))) {
        $locks += [IO.File]::Open($file,'Open','Read','Read')
    }
    if ($signed) {
        . (Join-Path $PSScriptRoot 'WindowsSigning.ps1')
        $tool = Get-AceSignTool
        $cert = Get-AceWindowsCert $Store $WindowsThumbprint
        foreach ($file in $package.FullName,(Join-Path $source 'AceModeSwitch.exe'),(Join-Path $source 'ModeLogin.exe')) {
            Assert-AceWindowsSignature $tool $file $cert.Thumbprint
        }
    } elseif ((Get-AuthenticodeSignature -LiteralPath $package.FullName).Status -ne 'NotSigned') {
        throw '已签名安装包需指定 -WindowsThumbprint 复核。'
    }
    $identity = & (Join-Path $PSScriptRoot 'Validate.ps1') -Source $source -Msi $package.FullName -PassIdentity |
        Where-Object { $_ -isnot [string] }
    if ($identity.Version -cnotmatch '^\d+\.\d+\.\d+$' -or $identity.ProductCode -cnotmatch '^\{[0-9A-F-]{36}\}$') {
        throw '安装包标识或版本无效。'
    }
    # ProductCode identifies a release version. The per-build package code distinguishes
    # the installed MSI from another build made from the same published source.
    $installer=$database=$summary=$null
    try {
        $installer=New-Object -ComObject WindowsInstaller.Installer
        $database=$installer.OpenDatabase($package.FullName,0)
        $summary=$database.SummaryInformation(0)
        $packageCode=$summary.Property(9)
        if ($packageCode -cnotmatch '^\{[0-9A-F-]{36}\}$') { throw 'MSI package identifier is missing.' }
    } finally {
        foreach ($obj in $summary,$database,$installer) {
            if ($null -ne $obj) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($obj) }
        }
    }
    $mainDigest=(Get-FileHash -LiteralPath (Join-Path $source 'AceModeSwitch.exe') -Algorithm SHA256).Hash
    $helperDigest=(Get-FileHash -LiteralPath (Join-Path $source 'ModeLogin.exe') -Algorithm SHA256).Hash
    $digest=(Get-FileHash -LiteralPath $package.FullName -Algorithm SHA256).Hash
    $stage = Join-Path $PSScriptRoot ('setupbuild-' + [guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($stage)
    $metadata = Join-Path $stage 'PackageInfo.cs'
    $pending = Join-Path $stage 'Setup.exe'
    $sourceText = @"
using System.Reflection;
[assembly:AssemblyTitle("ACE 模式切换安装程序")]
[assembly:AssemblyProduct("ACE 模式切换")]
[assembly:AssemblyVersion("$($identity.Version).0")]
[assembly:AssemblyFileVersion("$($identity.Version).0")]
internal static class PackageInfo {
    internal const string ProductCode = "$($identity.ProductCode)";
    internal const string Version = "$($identity.Version)";
    internal const string PackageCode = "$packageCode";
    internal const string MainDigest = "$mainDigest";
    internal const string HelperDigest = "$helperDigest";
    internal const string Digest = "$digest";
}
"@
    [IO.File]::WriteAllText($metadata,$sourceText,[Text.UTF8Encoding]::new($false))
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $options = @('/nologo','/target:winexe','/platform:x64','/optimize+','/warnaserror+','/codepage:65001',
        '/r:System.Windows.Forms.dll','/r:System.Drawing.dll',"/win32icon:$root\AceSwitch.ico","/win32manifest:$PSScriptRoot\SetupLauncher.manifest",
        "/out:$pending","/resource:$($package.FullName),Setup.msi",$metadata,
        "$PSScriptRoot\SetupLauncher.cs","$PSScriptRoot\SetupPackage.cs","$PSScriptRoot\SetupResult.cs","$PSScriptRoot\LocationRules.cs")
    & $compiler @options
    if ($LASTEXITCODE) { throw '安装程序编译失败。' }
    if ($signed) {
        Invoke-AceWindowsSignature $tool $pending $cert.Thumbprint $Store $TimestampUrl
        Assert-AceWindowsSignature $tool $pending $cert.Thumbprint
    }
    $info = & (Join-Path $PSScriptRoot 'Test-SetupExe.ps1') -Msi $package.FullName -Setup $pending
    if ($info.MsiSHA256 -cne $digest) { throw '内嵌 MSI 校验失败。' }
    [IO.File]::Move($pending,$destination,$false)
    $info
} finally { foreach ($item in $locks) { $item.Dispose() } }
