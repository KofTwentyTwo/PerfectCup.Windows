#Requires -Version 7.4
# Copyright (c) 2026 James Maes (KofTwentyTwo)
# SPDX-License-Identifier: MIT

<#
.SYNOPSIS
Builds, tests, Authenticode-signs, verifies, and publishes a PerfectCup release on Gitea.
.DESCRIPTION
Runs on the kof-windows-amd64 Gitea host runner when a v* tag is pushed:
1. Validates strict SemVer 2.0 tag, main-branch ancestry, and Azure Artifact Signing settings.
2. Runs locked restore, Release zero-warning build, 100% Core + CLI coverage gate, BLE fuzz
   tests, and dotnet format verification.
3. Publishes unpackaged self-contained WinUI app and single-file CLI, signs the 7 owned
   binaries with Azure Artifact Signing (preserving third-party runtime signatures), and packs
   signed Setup.exe, per-user MSI, portable ZIP, update packages, and CLI ZIP via Velopack.
4. Verifies every shipped owned binary and installer with signtool verify /pa /all /v and
   Get-AuthenticodeSignature before publishing.
5. Creates a draft Gitea release, uploads all assets and SHA256SUMS, and publishes it.
6. On stable tags, generates Scoop and Chocolatey manifests from the published bytes and opens
   a Gitea pull request updating bucket/perfectcup-windows.json and
   bucket/perfectcup-windows-cli.json on main.
#>
[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

<#
.SYNOPSIS
Verifies that a file carries a valid, RFC 3161-timestamped Authenticode signature for the expected publisher.
#>
function Test-ExpectedSignature
{
   param(
      [Parameter(Mandatory)] [string] $FilePath,
      [Parameter(Mandatory)] [string] $SignToolPath,
      [Parameter(Mandatory)] [string] $ExpectedSubject
   )

   & $SignToolPath verify /pa /all /v $FilePath | Out-Null
   $signature = Get-AuthenticodeSignature -LiteralPath $FilePath
   return $signature.Status -eq 'Valid' `
      -and $null -ne $signature.TimeStamperCertificate `
      -and $signature.SignerCertificate.Subject -eq $ExpectedSubject
}

<#
.SYNOPSIS
Signs a single owned executable or library with Azure Artifact Signing and verifies the signature immediately.
#>
function Invoke-SignOwnedFile
{
   param(
      [Parameter(Mandatory)] [string] $FilePath,
      [Parameter(Mandatory)] [string] $SignToolPath,
      [Parameter(Mandatory)] [string] $DlibPath,
      [Parameter(Mandatory)] [string] $MetadataPath
   )

   $current = Get-AuthenticodeSignature -LiteralPath $FilePath
   if($current.Status -eq 'Valid')
   {
      return
   }
   if($current.Status -ne 'NotSigned')
   {
      throw "Refusing to replace an invalid signature on $FilePath."
   }
   & $SignToolPath sign /fd SHA256 /tr http://timestamp.acs.microsoft.com /td SHA256 /dlib $DlibPath /dmdf $MetadataPath $FilePath
   & $SignToolPath verify /pa /all /v $FilePath | Out-Null
}

<#
.SYNOPSIS
Verifies that a Microsoft-supplied signing tool carries a valid Microsoft Corporation Authenticode signature.
#>
function Assert-MicrosoftBinary
{
   param([Parameter(Mandatory)] [string] $FilePath)

   $signature = Get-AuthenticodeSignature -LiteralPath $FilePath
   if($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notlike '*Microsoft Corporation*')
   {
      throw "Downloaded signing tool '$FilePath' failed Microsoft Authenticode signature verification (status: $($signature.Status))."
   }
}

<#
.SYNOPSIS
Creates a Gitea pull request updating bucket/*.json for a published stable release.
#>
function Publish-ScoopBucketPullRequest
{
   param(
      [Parameter(Mandatory)] [string] $Version,
      [Parameter(Mandatory)] [string] $Tag,
      [Parameter(Mandatory)] [string] $ApiBase,
      [Parameter(Mandatory)] [hashtable] $Headers,
      [Parameter(Mandatory)] [string] $Token
   )

   $branch = "packaging/v$Version"
   git checkout -B $branch origin/main
   $bucketDir = Join-Path $PWD 'bucket'
   New-Item -ItemType Directory -Force -Path $bucketDir | Out-Null
   Copy-Item -LiteralPath 'artifacts/distribution/bucket/perfectcup-windows.json' -Destination (Join-Path $bucketDir 'perfectcup-windows.json') -Force
   Copy-Item -LiteralPath 'artifacts/distribution/bucket/perfectcup-windows-cli.json' -Destination (Join-Path $bucketDir 'perfectcup-windows-cli.json') -Force

   git config user.name 'KofTwentyTwo Release Bot'
   git config user.email 'release-bot@kof22.com'
   git add bucket/perfectcup-windows.json bucket/perfectcup-windows-cli.json
   $changes = @(git status --porcelain bucket/perfectcup-windows.json bucket/perfectcup-windows-cli.json)
   if($changes.Count -eq 0)
   {
      Write-Output "Scoop manifests already match v$Version."
      return
   }

   git commit -s -m "build(packaging): update Scoop manifests for v$Version"
   $remoteUri = [Uri]::new("$env:GITHUB_SERVER_URL/$env:GITHUB_REPOSITORY.git")
   $authHeader = [Convert]::ToBase64String([Text.Encoding]::ASCII.GetBytes("x-access-token:$Token"))
   $env:PC_RELEASE_AUTH = "Authorization: Basic $authHeader"
   try
   {
      git --config-env=http.extraHeader=PC_RELEASE_AUTH push $remoteUri.AbsoluteUri "HEAD:refs/heads/$branch"
   }
   finally
   {
      Remove-Item Env:PC_RELEASE_AUTH
   }

   $prBody = @{
      title = "build(packaging): update Scoop manifests for v$Version"
      head  = $branch
      base  = 'main'
      body  = "Automated Scoop bucket update for signed Gitea release ``$Tag``. Updates ``bucket/perfectcup-windows.json`` and ``bucket/perfectcup-windows-cli.json`` from verified ``SHA256SUMS``."
   } | ConvertTo-Json
   try
   {
      $pr = Invoke-RestMethod -Method Post -Headers $Headers -ContentType 'application/json' -Body $prBody "$ApiBase/pulls"
      Write-Output "Opened Scoop bucket PR: $($pr.html_url)"
   }
   catch
   {
      Write-Output "Scoop bucket branch '$branch' pushed (PR may already exist): $($_.Exception.Message)"
   }
}

$tag = $env:GITHUB_REF_NAME
if($env:GITHUB_REF_TYPE -ne 'tag')
{
   throw "Releases run only for tags; got '$tag'."
}
$semver = '^v(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(?:-(?:0|[1-9]\d*|\d*[A-Za-z-][0-9A-Za-z-]*)(?:\.(?:0|[1-9]\d*|\d*[A-Za-z-][0-9A-Za-z-]*))*)?$'
if($tag -cnotmatch $semver)
{
   throw "Tag '$tag' is not vMAJOR.MINOR.PATCH with an optional prerelease suffix."
}
$version = $tag.Substring(1)
$prerelease = $version.Contains('-')
$channel = if($prerelease) { 'dev' } else { 'stable' }
$appId = if($prerelease) { 'perfectcup-windows-dev' } else { 'perfectcup-windows' }

# Fail closed before building: every Azure Artifact Signing input and caller rule must pass.
pwsh -NoProfile -File ./build/Assert-ReleaseSigning.ps1 -RequireClientSecret
if([string]::IsNullOrWhiteSpace($env:TOKEN))
{
   throw 'Missing Gitea release token (PACKAGES_TOKEN or GITHUB_TOKEN).'
}

# Keep credentials out of restore, tests and tools that do not need them.
$signingSecret = $env:AZURE_CLIENT_SECRET
$releaseToken = $env:TOKEN
Remove-Item Env:AZURE_CLIENT_SECRET, Env:TOKEN

# Releases are cut from main only.
git fetch --quiet origin refs/heads/main:refs/remotes/origin/main
if((git rev-parse --is-shallow-repository) -eq 'true')
{
   git fetch --quiet --unshallow origin
}
git merge-base --is-ancestor $env:GITHUB_SHA origin/main
Write-Output "OK: $tag is contained in main."

# Re-run full CI gates in Release configuration before publishing (K22-CI-31).
dotnet restore PerfectCup.Windows.slnx -p:Platform=x64 --locked-mode
dotnet build PerfectCup.Windows.slnx -c Release -p:Platform=x64 "-p:Version=$version" -warnaserror --no-restore
dotnet build src/PerfectCup.Windows/PerfectCup.Windows.csproj -c Release -p:Platform=x64 "-p:Version=$version" -warnaserror --no-restore
# dotnet format evaluates Debug by default; generate Debug WinUI XAML code-behind so IDE0051 sees XAML event handlers.
dotnet build src/PerfectCup.Windows/PerfectCup.Windows.csproj -c Debug -p:Platform=x64 -warnaserror --no-restore
$env:Platform = 'x64'
dotnet format PerfectCup.Windows.slnx --verify-no-changes --severity warn --no-restore
Remove-Item Env:Platform

if(Test-Path TestResults)
{
   Remove-Item TestResults -Recurse -Force
}
dotnet test tests/PerfectCup.Windows.Core.Tests -c Release --no-build --settings coverage.runsettings --collect:'XPlat Code Coverage' --results-directory TestResults
dotnet test tests/PerfectCup.Windows.Cli.Tests -c Release --no-build --settings coverage.runsettings --collect:'XPlat Code Coverage' --results-directory TestResults
pwsh -NoProfile -File ./build/Assert-Coverage.ps1 -ResultsDirectory TestResults -Packages 'PerfectCup.Windows.Core,perfectcup-windows'
dotnet test tests/PerfectCup.Windows.Core.Tests -c Release --no-build --filter Category=Fuzz

# Re-run PowerShell tooling gates (PSScriptAnalyzer 1.25.0 + Pester 5.7.1) for K22-CI-31 parity.
$runnerTemp = if($env:RUNNER_TEMP) { $env:RUNNER_TEMP } else { [IO.Path]::GetTempPath() }
$psModules = Join-Path $runnerTemp "psmodules-$env:GITHUB_RUN_ID"
New-Item -ItemType Directory -Force -Path $psModules | Out-Null
Save-PSResource -Name PSScriptAnalyzer -Version 1.25.0 -Repository PSGallery -TrustRepository -Path $psModules
Save-PSResource -Name Pester -Version 5.7.1 -Repository PSGallery -TrustRepository -Path $psModules
Import-Module (Join-Path $psModules 'PSScriptAnalyzer/1.25.0/PSScriptAnalyzer.psd1')
Import-Module (Join-Path $psModules 'Pester/5.7.1/Pester.psd1')
foreach($scriptFile in Get-ChildItem -LiteralPath build, .gitea/scripts -Recurse -File | Where-Object Extension -In '.ps1', '.psm1', '.psd1')
{
   $findings = @(
      Invoke-ScriptAnalyzer -Path $scriptFile.FullName -Settings ./PSScriptAnalyzerSettings.psd1 -IncludeRule PSUseCorrectCasing
      Invoke-ScriptAnalyzer -Path $scriptFile.FullName -Settings ./PSScriptAnalyzerSettings.psd1 -ExcludeRule PSUseCorrectCasing
   )
   if($findings.Count -gt 0)
   {
      $findings | Format-Table | Out-String | Write-Output
      throw "Script analysis failed: $($scriptFile.Name)"
   }
}
$PSNativeCommandUseErrorActionPreference = $false
$pesterConfig = New-PesterConfiguration
$pesterConfig.Run.Path = @('build/Assert-Coverage.Tests.ps1', 'build/ReleaseSigning.Tests.ps1', 'build/Distribution.Tests.ps1')
$pesterConfig.Run.PassThru = $true
if((Invoke-Pester -Configuration $pesterConfig).Result -ne 'Passed')
{
   throw 'Pester tests failed.'
}
$PSNativeCommandUseErrorActionPreference = $true

# Publish unpackaged self-contained WinUI app and single-file CLI.
if(Test-Path publish)
{
   Remove-Item publish -Recurse -Force
}
dotnet publish src/PerfectCup.Windows/PerfectCup.Windows.csproj -c Release -p:Platform=x64 -r win-x64 --self-contained "-p:Version=$version" -p:RestoreLockedMode=true -p:WindowsPackageType=None -p:WindowsAppSDKSelfContained=true -p:PublishTrimmed=false -o publish/app
dotnet publish src/PerfectCup.Windows.Cli/PerfectCup.Windows.Cli.csproj -c Release -r win-x64 --self-contained "-p:Version=$version" -p:RestoreLockedMode=true -o publish/cli

# A successful Windows App SDK publish can omit the compiled XAML. Fail before signing.
$requiredResources = @('App.xbf', 'MainWindow.xbf', 'PerfectCup.Windows.pri')
foreach($resource in $requiredResources)
{
   if(-not (Test-Path -LiteralPath (Join-Path 'publish/app' $resource) -PathType Leaf))
   {
      throw "Published desktop app is missing $resource."
   }
}

# Acquire x64 SignTool + verified Microsoft.ArtifactSigning.Client dlib (EnvironmentCredential only).
$tools = Join-Path $runnerTemp "ArtifactSigning-$env:GITHUB_RUN_ID-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Force -Path $tools | Out-Null
$nuget = Join-Path $tools 'nuget.exe'
Invoke-WebRequest -Uri 'https://dist.nuget.org/win-x86-commandline/v6.12.1/nuget.exe' -OutFile $nuget
Assert-MicrosoftBinary -FilePath $nuget
& $nuget install Microsoft.ArtifactSigning.Client -Version 1.0.151 -x -OutputDirectory $tools | Out-Null
$signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin" -Recurse -Filter signtool.exe | Where-Object FullName -Match '\\x64\\' | Sort-Object FullName -Descending | Select-Object -First 1
$dlib = Get-ChildItem $tools -Recurse -Filter Azure.CodeSigning.Dlib.dll | Where-Object FullName -Match '\\x64\\' | Select-Object -First 1
if(-not $signtool -or -not $dlib)
{
   throw 'x64 SignTool or the Artifact Signing dlib was not found.'
}
Assert-MicrosoftBinary -FilePath $dlib.FullName

$metadata = Join-Path $tools 'metadata.json'
@{
   Endpoint               = $env:ARTIFACT_SIGNING_ENDPOINT
   CodeSigningAccountName = $env:ARTIFACT_SIGNING_ACCOUNT
   CertificateProfileName = $env:ARTIFACT_SIGNING_PROFILE
   ExcludeCredentials     = @(
      'WorkloadIdentityCredential',
      'ManagedIdentityCredential',
      'SharedTokenCacheCredential',
      'VisualStudioCredential',
      'VisualStudioCodeCredential',
      'AzurePowerShellCredential',
      'AzureCliCredential',
      'AzureDeveloperCliCredential',
      'InteractiveBrowserCredential'
   )
} | ConvertTo-Json | Set-Content -LiteralPath $metadata -Encoding utf8

# Install all tools before making the signing credential available.
$vpkTools = Join-Path $tools 'vpk'
dotnet tool install vpk --version 1.2.161 --tool-path $vpkTools
$env:AZURE_CLIENT_SECRET = $signingSecret

# Sign strictly the 7 owned binaries; preserve third-party runtime signatures untouched.
$ownedBinaries = @(
   'publish/app/PerfectCup.Windows.exe',
   'publish/app/PerfectCup.Windows.dll',
   'publish/app/PerfectCup.Windows.Core.dll',
   'publish/app/KofTwentyTwo.AppKit.dll',
   'publish/app/KofTwentyTwo.AppKit.Updates.dll',
   'publish/app/KofTwentyTwo.AppKit.WinUI.dll',
   'publish/cli/perfectcup-windows.exe'
)
foreach($relative in $ownedBinaries)
{
   if(-not (Test-Path -LiteralPath $relative -PathType Leaf))
   {
      throw "Required owned binary missing from publish output: $relative"
   }
   Invoke-SignOwnedFile -FilePath (Resolve-Path -LiteralPath $relative).Path -SignToolPath $signtool.FullName -DlibPath $dlib.FullName -MetadataPath $metadata
}

# Pack signed Setup.exe, per-user MSI, Portable.zip, and update feed with pinned Velopack 1.2.161.
$vpkExe = Join-Path $vpkTools 'vpk.exe'
$signOne = Join-Path $tools 'sign-one.ps1'
$signTemplate = @'
param([Parameter(Mandatory)][string] $File)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$sig = Get-AuthenticodeSignature -LiteralPath $File
if($sig.Status -eq 'Valid') { exit 0 }
if($sig.Status -ne 'NotSigned') { throw "Refusing to replace an invalid signature on $File." }
& '@@TOOL@@' sign /fd SHA256 /tr http://timestamp.acs.microsoft.com /td SHA256 /dlib '@@DLIB@@' /dmdf '@@META@@' $File
if($LASTEXITCODE -ne 0) { throw "Signing failed on $File." }
'@
$signTemplate.Replace('@@TOOL@@', $signtool.FullName).Replace('@@DLIB@@', $dlib.FullName).Replace('@@META@@', $metadata) |
   Set-Content -LiteralPath $signOne -Encoding utf8NoBOM
$exclude = '(?i)[\\/](?!(?:Squirrel\.exe|.*_ExecutionStub\.exe)$)[^\\/]+$'
$env:VELOPACK_TEMP = Join-Path $tools 'k22-velopack'
$env:VPK_MSI = 'true'
& $vpkExe pack --runtime win-x64 --packId $appId --packTitle PerfectCup --packAuthors "James Maes" --packVersion $version --packDir publish/app --mainExe PerfectCup.Windows.exe --channel $channel --icon src/PerfectCup.Windows/Assets/Brand/app.ico --outputDir Releases --instLocation PerUser --signTemplate "pwsh -NoProfile -NonInteractive -File `"$signOne`" `"{{file}}`"" --signExclude $exclude
Remove-Item Env:AZURE_CLIENT_SECRET

if(Test-Path release)
{
   Remove-Item release -Recurse -Force
}
New-Item -ItemType Directory -Force -Path release | Out-Null
$assets = @(Get-Content -LiteralPath "Releases/assets.$channel.json" -Raw | ConvertFrom-Json)
if($assets.Count -eq 0)
{
   throw "vpk produced no assets for channel $channel."
}
$names = foreach($asset in $assets)
{
   Copy-Item -LiteralPath (Join-Path Releases $asset.RelativeFileName) -Destination release
   [IO.Path]::GetFileName($asset.RelativeFileName)
}
$feed = Get-Content -LiteralPath "Releases/releases.$channel.json" -Raw | ConvertFrom-Json
$feed.Assets = @($feed.Assets | Where-Object { $_.FileName -in $names })
$feed | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath "release/releases.$channel.json" -Encoding utf8NoBOM
$cliZipName = "$appId-cli-win-x64-$version.zip"
Compress-Archive -LiteralPath publish/cli/perfectcup-windows.exe -DestinationPath (Join-Path release $cliZipName) -Force

# Verify every shipped owned binary, Setup.exe, MSI, Update.exe, and CLI before publishing.
$setup = Get-ChildItem -LiteralPath release -Filter '*-Setup.exe' | Select-Object -First 1
$msi = Get-ChildItem -LiteralPath release -Filter '*.msi' | Select-Object -First 1
if(-not $setup -or -not (Test-ExpectedSignature -FilePath $setup.FullName -SignToolPath $signtool.FullName -ExpectedSubject $env:ARTIFACT_SIGNING_SUBJECT))
{
   throw 'Setup.exe is missing or not validly signed by the expected publisher.'
}
if(-not $msi -or -not (Test-ExpectedSignature -FilePath $msi.FullName -SignToolPath $signtool.FullName -ExpectedSubject $env:ARTIFACT_SIGNING_SUBJECT))
{
   throw 'MSI installer is missing or not validly signed by the expected publisher.'
}
$verifyExtract = Join-Path $tools 'verify-portable'
$portableZip = Get-ChildItem -LiteralPath release -Filter '*-Portable.zip' | Select-Object -First 1
if(-not $portableZip)
{
   throw 'Portable ZIP is missing from release output.'
}
$full = @($feed.Assets | Where-Object { $_.Type -eq 'Full' -and $_.Version -eq $version })
if($full.Count -ne 1 -or (Get-FileHash -LiteralPath (Join-Path release $full[0].FileName)).Hash -ne $full[0].SHA256)
{
   throw 'Missing, ambiguous or corrupt full update package.'
}
$updateExtract = Join-Path $tools 'verify-full'
$cliExtract = Join-Path $tools 'verify-cli'
[IO.Compression.ZipFile]::ExtractToDirectory($portableZip.FullName, $verifyExtract)
[IO.Compression.ZipFile]::ExtractToDirectory((Join-Path $PWD "release/$($full[0].FileName)"), $updateExtract)
[IO.Compression.ZipFile]::ExtractToDirectory((Join-Path $PWD "release/$cliZipName"), $cliExtract)
foreach($resource in $requiredResources)
{
   $hash = (Get-FileHash -LiteralPath (Join-Path 'publish/app' $resource)).Hash
   foreach($folder in @((Join-Path $verifyExtract 'current'), (Join-Path $updateExtract 'lib/app')))
   {
      if((Get-FileHash -LiteralPath (Join-Path $folder $resource)).Hash -ne $hash)
      {
         throw "The packaged copy of $resource does not match the published desktop app."
      }
   }
}
$shippedOwned = @(
   Join-Path $verifyExtract 'Update.exe'
   Join-Path $verifyExtract 'PerfectCup.exe'
   Join-Path $updateExtract 'lib/app/Squirrel.exe'
   Join-Path $updateExtract 'lib/app/PerfectCup_ExecutionStub.exe'
   Join-Path $cliExtract 'perfectcup-windows.exe'
   foreach($relative in $ownedBinaries | Where-Object { $_ -like 'publish/app/*' })
   {
      $leaf = Split-Path -Leaf $relative
      Join-Path $verifyExtract "current/$leaf"
      Join-Path $updateExtract "lib/app/$leaf"
   }
)
foreach($binary in $shippedOwned)
{
   if(-not (Test-Path -LiteralPath $binary -PathType Leaf) -or
      -not (Test-ExpectedSignature -FilePath $binary -SignToolPath $signtool.FullName -ExpectedSubject $env:ARTIFACT_SIGNING_SUBJECT))
   {
      throw "Shipped binary '$binary' missing or failed signature verification."
   }
}

# Bind one CycloneDX inventory to each application artifact, including the bundled CLI.
$cliDeps = Get-ChildItem -LiteralPath 'src/PerfectCup.Windows.Cli/bin/Release' -Recurse -Filter 'perfectcup-windows.deps.json' |
   Where-Object { $_.Directory.Name -eq 'win-x64' } | Select-Object -First 1
foreach($artifact in @(Get-ChildItem -LiteralPath release -File | Where-Object Extension -In '.exe', '.msi', '.zip', '.nupkg'))
{
   $isCli = $artifact.Name -eq $cliZipName
   $depsFile = if($isCli) { $cliDeps.FullName } else { 'publish/app/PerfectCup.Windows.deps.json' }
   & ./build/New-ReleaseInventory.ps1 -Artifact $artifact.FullName -Dependencies $depsFile -Version $version -IncludeVelopack:(!$isCli)
}

# Write SHA256SUMS over every asset and publish immutable draft-then-publish Gitea release.
$releaseFiles = @(Get-ChildItem -LiteralPath release -File | Sort-Object Name)
$sumsPath = Join-Path $tools 'SHA256SUMS'
$releaseFiles | ForEach-Object { '{0}  {1}' -f (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Name } |
   Set-Content -LiteralPath $sumsPath -Encoding ascii

$api = "$env:GITHUB_SERVER_URL/api/v1/repos/$env:GITHUB_REPOSITORY"
$headers = @{ Authorization = "token $releaseToken" }
$notes = @"
## PerfectCup for Windows $version

Download **$($setup.Name)** for a per-user install on Windows 10 or 11 (x64). Open Devices to pair your mug or try Connect Demo Mug.

PerfectCup now reconnects to Windows-paired mugs when they come into range. To monitor several, choose **Menu → Preferences → Keep multiple mugs connected** and use the header to switch controls.

Choose **Menu → Notifications** to mute alerts or adjust the low-battery threshold. A mug that stays low no longer triggers repeated warnings after brief coaster contact or a restart. LED settings now show the color confirmed by your mug.

The MSI, portable ZIP and standalone CLI are alternative downloads. The update package and JSON feed are for automatic updates. Verify SHA-256 hashes against SHA256SUMS and check the installer signature before installing.
"@
$draftBody = @{ tag_name = $tag; name = "PerfectCup for Windows $version"; body = $notes; prerelease = $prerelease; draft = $true } | ConvertTo-Json
$created = Invoke-RestMethod -Method Post -Headers $headers -ContentType 'application/json' -Body $draftBody "$api/releases"
foreach($filePath in @($releaseFiles.FullName) + @($sumsPath))
{
   $leaf = [Uri]::EscapeDataString([IO.Path]::GetFileName($filePath))
   $null = Invoke-RestMethod -Method Post -Headers $headers -Form @{ attachment = Get-Item -LiteralPath $filePath } "$api/releases/$($created.id)/assets?name=$leaf"
}
$null = Invoke-RestMethod -Method Patch -Headers $headers -ContentType 'application/json' -Body (@{ draft = $false } | ConvertTo-Json) "$api/releases/$($created.id)"
Write-Output "Published signed $tag to $($created.html_url)"

# Stable releases: generate Scoop and Chocolatey manifests pointing at the published Gitea release.
if(-not $prerelease)
{
   $serverHost = ([Uri]::new($env:GITHUB_SERVER_URL)).GetLeftPart([UriPartial]::Authority)
   pwsh -NoProfile -File ./build/New-DistributionManifests.ps1 -Version $version -ArtifactKind Portable -ArtifactPath $portableZip.FullName -Repository $env:GITHUB_REPOSITORY -HomepageHost $serverHost -DownloadHost $serverHost
   pwsh -NoProfile -File ./build/New-DistributionManifests.ps1 -Version $version -ArtifactKind Cli -ArtifactPath (Join-Path release $cliZipName) -Repository $env:GITHUB_REPOSITORY -HomepageHost $serverHost -DownloadHost $serverHost
   if(Get-Command choco -ErrorAction SilentlyContinue)
   {
      foreach($spec in Get-ChildItem -LiteralPath artifacts/distribution/chocolatey -Recurse -Filter '*.nuspec')
      {
         choco pack $spec.FullName --outputdirectory artifacts/distribution
      }
   }
   Publish-ScoopBucketPullRequest -Version $version -Tag $tag -ApiBase $api -Headers $headers -Token $releaseToken
}
