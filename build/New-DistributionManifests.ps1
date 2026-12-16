#Requires -Version 7.4
# Copyright (c) 2026 James Maes (KofTwentyTwo)
# SPDX-License-Identifier: MIT

<#
.SYNOPSIS
Generates stable Scoop and Chocolatey manifests from final signed release bytes.
.DESCRIPTION
Accepts a final x64 release ZIP (either the standalone CLI archive or the GUI portable ZIP),
verifies its layout and path safety, and hashes the actual bytes to emit Scoop bucket JSON
and Chocolatey nuspec/install files. Homepage links point to the project's public Gitea
repository while download URLs target the immutable signed release archive.
#>
[CmdletBinding(SupportsShouldProcess)]
param(
   [Parameter(Mandatory)] [ValidatePattern('^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$')] [string] $Version,
   [Parameter(Mandatory)] [string] $ArtifactPath,
   [ValidateSet('Cli', 'Portable')] [string] $ArtifactKind = 'Portable',
   [ValidatePattern('^[A-Za-z0-9][A-Za-z0-9-]*/[A-Za-z0-9_.-]+$')] [string] $Repository = 'KofTwentyTwo/PerfectCup.Windows',
   [ValidatePattern('^https://[A-Za-z0-9.-]+$')] [string] $HomepageHost = 'https://git.kof22.com',
   [ValidatePattern('^https://[A-Za-z0-9.-]+$')] [string] $DownloadHost = 'https://git.kof22.com',
   [ValidatePattern('^[a-z][a-z0-9-]*$')] [string] $AppId = 'perfectcup-windows',
   [ValidatePattern('^[A-Za-z0-9_.-]+\.exe$')] [string] $MainExe = 'PerfectCup.Windows.exe',
   [string] $DisplayName = 'PerfectCup',
   [string] $Description = 'Monitor and control your Ember Bluetooth coffee mug from the Windows desktop.',
   [string] $Author = 'James Maes',
   [string] $OutputDirectory = 'artifacts/distribution'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$artifact = Get-Item -LiteralPath $ArtifactPath
# Velopack names its root execution stub after --packTitle, not the package ID.
$executable = if($ArtifactKind -eq 'Cli') { "$AppId.exe" } else { 'PerfectCup.exe' }
$assetName = $artifact.Name
if($ArtifactKind -eq 'Cli' -and $assetName -cne "$AppId-cli-win-x64-$Version.zip")
{
   throw 'CLI asset name does not match the app identity and stable version.'
}
if($ArtifactKind -eq 'Portable' -and $assetName -cne "$AppId-stable-Portable.zip")
{
   throw 'Portable asset name does not match the stable Windows release asset.'
}
$archive = [IO.Compression.ZipFile]::OpenRead($artifact.FullName)
try
{
   $entries = @($archive.Entries | ForEach-Object { $_.FullName.Replace('\', '/') })
   if(@($entries | Where-Object { $_ -match '(^/|^[A-Za-z]:|(^|/)\.\.(/|$))' }).Count -gt 0)
   {
      throw 'Archive contains an unsafe path.'
   }
   if($ArtifactKind -eq 'Portable')
   {
      foreach($required in @($MainExe, 'App.xbf', 'MainWindow.xbf', 'PerfectCup.Windows.pri'))
      {
         if(@($entries | Where-Object { $_ -ceq "current/$required" }).Count -ne 1)
         {
            throw "Portable archive must contain exactly one current/$required."
         }
      }
   }
   if(@($entries | Where-Object { $_ -ceq $executable }).Count -ne 1)
   {
      throw "Release archive must contain exactly one root $executable."
   }
}
finally
{
   $archive.Dispose()
}

$sha256 = (Get-FileHash -LiteralPath $artifact.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
$homepage = "$HomepageHost/$Repository"
$releaseBase = "$DownloadHost/$Repository/releases/download/v$Version"
$url = "$releaseBase/$assetName"
$packageId = if($ArtifactKind -eq 'Cli') { "$AppId-cli" } else { $AppId }
$autoupdateAsset = if($ArtifactKind -eq 'Cli') { "$AppId-cli-win-x64-`$version.zip" } else { "$AppId-stable-Portable.zip" }

$scoop = [ordered]@{
   version      = $Version
   description  = if($ArtifactKind -eq 'Cli') { "$Description (command-line edition)" } else { $Description }
   homepage     = $homepage
   license      = 'MIT'
   architecture = @{
      '64bit' = @{
         url  = $url
         hash = $sha256
      }
   }
   notes        = if($ArtifactKind -eq 'Cli')
   {
      "Issues, comments, and support: $homepage/issues"
   }
   else
   {
      @(
         'Use Scoop to update this installation (avoid mixing Scoop updates with in-app self-updates).'
         "Issues, comments, and support: $homepage/issues"
      )
   }
}
if($ArtifactKind -eq 'Cli')
{
   $scoop.bin = $executable
}
else
{
   $scoop.shortcuts = , @($executable, $DisplayName)
}
$scoop.checkver = [ordered]@{
   url      = "$DownloadHost/api/v1/repos/$Repository/releases/latest"
   jsonpath = '$.tag_name'
   regex    = 'v([\d.]+)'
}
$scoop.autoupdate = [ordered]@{
   architecture = [ordered]@{
      '64bit' = [ordered]@{
         url  = "$DownloadHost/$Repository/releases/download/v`$version/$autoupdateAsset"
         hash = [ordered]@{
            url = '$baseurl/SHA256SUMS'
         }
      }
   }
}

# Serialize text as data for both XML and PowerShell; never interpolate raw metadata as code.
$xmlValues = @{}
foreach($pair in @{
      id          = $packageId
      version     = $Version
      title       = if($ArtifactKind -eq 'Cli') { "$DisplayName CLI" } else { $DisplayName }
      authors     = $Author
      description = $scoop.description
      homepage    = $homepage
      releaseUrl  = "$DownloadHost/$Repository/releases/tag/v$Version"
   }.GetEnumerator())
{
   $xmlValues[$pair.Key] = [Security.SecurityElement]::Escape($pair.Value)
}
$nuspec = @"
<?xml version="1.0" encoding="utf-8"?>
<package xmlns="http://schemas.microsoft.com/packaging/2015/06/nuspec.xsd">
  <metadata>
    <id>$($xmlValues.id)</id>
    <version>$($xmlValues.version)</version>
    <title>$($xmlValues.title)</title>
    <authors>$($xmlValues.authors)</authors>
    <description>$($xmlValues.description)</description>
    <projectUrl>$($xmlValues.homepage)</projectUrl>
    <projectSourceUrl>$($xmlValues.homepage)</projectSourceUrl>
    <bugTrackerUrl>$($xmlValues.homepage)/issues</bugTrackerUrl>
    <licenseUrl>$($xmlValues.homepage)/raw/branch/main/LICENSE</licenseUrl>
    <requireLicenseAcceptance>false</requireLicenseAcceptance>
    <releaseNotes>$($xmlValues.releaseUrl)</releaseNotes>
    <tags>windows ember bluetooth mug $ArtifactKind</tags>
  </metadata>
  <files><file src="tools\**" target="tools" /></files>
</package>
"@
$install = @'
# Copyright (c) 2026 James Maes (KofTwentyTwo)
# SPDX-License-Identifier: MIT
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$toolsDirectory = Split-Path -Parent $MyInvocation.MyCommand.Definition
$destination = Join-Path $toolsDirectory 'app'
$packageArguments = @{
   packageName    = '__PACKAGE__'
   unzipLocation  = $destination
   url64bit       = '__URL__'
   checksum64     = '__HASH__'
   checksumType64 = 'sha256'
}
Install-ChocolateyZipPackage @packageArguments
$mainExecutable = Join-Path $destination '__EXE__'
foreach($binary in Get-ChildItem -LiteralPath $destination -Recurse -Filter '*.exe')
{
   if($binary.FullName -ne $mainExecutable)
   {
      New-Item -ItemType File -Force -Path "$($binary.FullName).ignore" | Out-Null
   }
}
'@
$install = $install.Replace('__PACKAGE__', $packageId).Replace('__URL__', $url.Replace("'", "''")).Replace('__HASH__', $sha256).Replace('__EXE__', $executable)
$OutputDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
if($PSCmdlet.ShouldProcess($OutputDirectory, "Generate $packageId $Version manifests from SHA256 $sha256"))
{
   $bucket = Join-Path $OutputDirectory 'bucket'
   $chocolatey = Join-Path $OutputDirectory "chocolatey/$packageId"
   $toolsDirectory = Join-Path $chocolatey 'tools'
   New-Item -ItemType Directory -Force -Path $bucket, $toolsDirectory | Out-Null
   $scoopJson = (($scoop | ConvertTo-Json -Depth 10) -replace '\\u0026', '&') -replace "`r`n", "`n"
   [IO.File]::WriteAllText((Join-Path $bucket "$packageId.json"), $scoopJson + "`n", [Text.UTF8Encoding]::new($false))
   [IO.File]::WriteAllText((Join-Path $chocolatey "$packageId.nuspec"), ($nuspec -replace "`r`n", "`n") + "`n", [Text.UTF8Encoding]::new($false))
   [IO.File]::WriteAllText((Join-Path $toolsDirectory 'chocolateyinstall.ps1'), ($install -replace "`r`n", "`n") + "`n", [Text.UTF8Encoding]::new($false))
   Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../LICENSE') -Destination (Join-Path $toolsDirectory 'LICENSE.txt')
}
