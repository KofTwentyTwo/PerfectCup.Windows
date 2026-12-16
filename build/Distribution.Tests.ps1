#Requires -Version 7.4
# Copyright (c) 2026 James Maes (KofTwentyTwo)
# SPDX-License-Identifier: MIT

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

BeforeAll `
{
   $script:Generator = Join-Path $PSScriptRoot 'New-DistributionManifests.ps1'
   <#
   .SYNOPSIS
   Registers the package-manager API for a test double without network or installs.
   #>
   function Install-ChocolateyZipPackage
   {
      param($PackageName, $UnzipLocation, $Url64bit, $Checksum64, $ChecksumType64)
      throw "Missing Chocolatey test double: $PackageName at $UnzipLocation from $Url64bit ($ChecksumType64 $Checksum64)."
   }
}

Describe 'PerfectCup distribution manifest generation' `
{
   BeforeEach `
   {
      $script:Root = Join-Path $TestDrive ([guid]::NewGuid().ToString('N'))
      New-Item -ItemType Directory -Path $script:Root | Out-Null
      $script:Output = Join-Path $script:Root 'output'
      $script:Artifact = Join-Path $script:Root 'perfectcup-windows-cli-win-x64-1.2.3.zip'
      $archive = [IO.Compression.ZipFile]::Open($script:Artifact, [IO.Compression.ZipArchiveMode]::Create)
      try
      {
         $entry = $archive.CreateEntry('perfectcup-windows.exe')
         $writer = [IO.StreamWriter]::new($entry.Open())
         $writer.Write('fixture bytes, never executed')
         $writer.Dispose()
      }
      finally { $archive.Dispose() }
   }

   It 'generates CLI Scoop and Chocolatey manifests with Gitea homepage and verified release hash' `
   {
      & $script:Generator -Version 1.2.3 -ArtifactPath $script:Artifact -ArtifactKind Cli -DisplayName 'PerfectCup & Mug' -OutputDirectory $script:Output
      $manifest = Get-Content "$script:Output/bucket/perfectcup-windows-cli.json" -Raw | ConvertFrom-Json
      $manifest.homepage | Should -Be 'https://git.kof22.com/KofTwentyTwo/PerfectCup.Windows'
      $manifest.architecture.'64bit'.hash | Should -Be (Get-FileHash $script:Artifact -Algorithm SHA256).Hash.ToLowerInvariant()
      $manifest.architecture.'64bit'.url | Should -Be 'https://git.kof22.com/KofTwentyTwo/PerfectCup.Windows/releases/download/v1.2.3/perfectcup-windows-cli-win-x64-1.2.3.zip'
      $manifest.checkver.url | Should -Be 'https://git.kof22.com/api/v1/repos/KofTwentyTwo/PerfectCup.Windows/releases/latest'
      $manifest.bin | Should -Be 'perfectcup-windows.exe'
      $spec = [xml](Get-Content "$script:Output/chocolatey/perfectcup-windows-cli/perfectcup-windows-cli.nuspec" -Raw)
      $spec.package.metadata.title | Should -Be 'PerfectCup & Mug CLI'
      $spec.package.metadata.id | Should -Be 'perfectcup-windows-cli'
      $spec.package.metadata.bugTrackerUrl | Should -Be 'https://git.kof22.com/KofTwentyTwo/PerfectCup.Windows/issues'
      Test-Path "$script:Output/chocolatey/perfectcup-windows-cli/tools/LICENSE.txt" | Should -BeTrue
   }

   It 'refuses prerelease versions before writing any manifests' `
   {
      { & $script:Generator -Version '1.2.3-beta.1' -ArtifactPath $script:Artifact -OutputDirectory $script:Output } | Should -Throw
      Test-Path $script:Output | Should -BeFalse
   }

   It 'refuses mismatched version or app identity' `
   {
      { & $script:Generator -Version 1.2.4 -ArtifactPath $script:Artifact -ArtifactKind Cli -OutputDirectory $script:Output } | Should -Throw '*does not match*'
      Test-Path $script:Output | Should -BeFalse
   }

   It 'rejects path traversal inside an archive before writing' `
   {
      $archive = [IO.Compression.ZipFile]::Open($script:Artifact, [IO.Compression.ZipArchiveMode]::Update)
      try { $null = $archive.CreateEntry('../outside.exe') } finally { $archive.Dispose() }
      { & $script:Generator -Version 1.2.3 -ArtifactPath $script:Artifact -ArtifactKind Cli -OutputDirectory $script:Output } | Should -Throw '*unsafe path*'
      Test-Path $script:Output | Should -BeFalse
   }

   It 'binds each dependency inventory to the final archive and distinguishes CLI from desktop' `
   {
      $generator = Join-Path $PSScriptRoot 'New-ReleaseInventory.ps1'
      $deps = Join-Path $script:Root 'test.deps.json'
      Set-Content -LiteralPath $deps -Value '{"libraries":{"Example/1.2.3":{"type":"package"}}}'
      & $generator -Artifact $script:Artifact -Dependencies $deps -Version 1.2.3
      $bom = Get-Content "$script:Artifact.cdx.json" -Raw | ConvertFrom-Json
      $bom.specVersion | Should -Be '1.6'
      $bom.metadata.component.hashes[0].content | Should -Be (Get-FileHash $script:Artifact).Hash
      $bom.components.Count | Should -Be 1
      $bom.components[0].purl | Should -BeExactly 'pkg:nuget/Example@1.2.3'
      & $generator -Artifact $script:Artifact -Dependencies $deps -Version 1.2.3 -IncludeVelopack
      (Get-Content "$script:Artifact.cdx.json" -Raw | ConvertFrom-Json).components.Count | Should -Be 2
      Set-Content -LiteralPath $deps -Value '{"libraries":{}}'
      { & $generator -Artifact $script:Artifact -Dependencies $deps -Version 1.2.3 } | Should -Throw '*Missing runtime dependency graph*'
   }

   It 'does not write during WhatIf' `
   {
      & $script:Generator -Version 1.2.3 -ArtifactPath $script:Artifact -ArtifactKind Cli -OutputDirectory $script:Output -WhatIf
      Test-Path $script:Output | Should -BeFalse
   }

   It 'supports GUI portable archives with Start Menu shortcut' `
   {
      $portable = Join-Path $script:Root 'perfectcup-windows-stable-Portable.zip'
      $archive = [IO.Compression.ZipFile]::Open($portable, [IO.Compression.ZipArchiveMode]::Create)
      try
      {
         $null = $archive.CreateEntry('perfectcup-windows.exe')
         $null = $archive.CreateEntry('current/PerfectCup.Windows.exe')
         $null = $archive.CreateEntry('current/App.xbf')
         $null = $archive.CreateEntry('current/PerfectCup.Windows.pri')
      }
      finally { $archive.Dispose() }
      { & $script:Generator -Version 1.2.3 -ArtifactPath $portable -ArtifactKind Portable -OutputDirectory $script:Output } |
         Should -Throw '*current/MainWindow.xbf*'
      $archive = [IO.Compression.ZipFile]::Open($portable, [IO.Compression.ZipArchiveMode]::Update)
      try { $null = $archive.CreateEntry('current/MainWindow.xbf') } finally { $archive.Dispose() }
      & $script:Generator -Version 1.2.3 -ArtifactPath $portable -ArtifactKind Portable -OutputDirectory $script:Output
      $manifest = Get-Content "$script:Output/bucket/perfectcup-windows.json" -Raw | ConvertFrom-Json
      $manifest.shortcuts[0][0] | Should -BeExactly 'perfectcup-windows.exe'
      $manifest.shortcuts[0][1] | Should -Be 'PerfectCup'
      $manifest.PSObject.Properties.Name | Should -Not -Contain 'bin'
   }

   It 'creates a shim only for the selected executable and passes the verified checksum' `
   {
      $archive = [IO.Compression.ZipFile]::Open($script:Artifact, [IO.Compression.ZipArchiveMode]::Update)
      try { $null = $archive.CreateEntry('helpers/Update.exe') } finally { $archive.Dispose() }
      & $script:Generator -Version 1.2.3 -ArtifactPath $script:Artifact -ArtifactKind Cli -OutputDirectory $script:Output
      $fixtureArchive = $script:Artifact
      Mock Install-ChocolateyZipPackage -MockWith (
         {
            param($PackageName, $UnzipLocation, $Url64bit, $Checksum64, $ChecksumType64)
            $PackageName | Should -Be 'perfectcup-windows-cli'
            $Url64bit | Should -Match '/releases/download/v1.2.3/'
            $ChecksumType64 | Should -Be 'sha256'
            $Checksum64 | Should -Be (Get-FileHash $fixtureArchive -Algorithm SHA256).Hash.ToLowerInvariant()
            [IO.Compression.ZipFile]::ExtractToDirectory($fixtureArchive, $UnzipLocation)
         }.GetNewClosure())
      $toolsDirectory = "$script:Output/chocolatey/perfectcup-windows-cli/tools"
      & "$toolsDirectory/chocolateyinstall.ps1"
      Test-Path "$toolsDirectory/app/perfectcup-windows.exe.ignore" | Should -BeFalse
      Test-Path "$toolsDirectory/app/helpers/Update.exe.ignore" | Should -BeTrue
      Should -Invoke Install-ChocolateyZipPackage -Times 1 -Exactly
   }
}
