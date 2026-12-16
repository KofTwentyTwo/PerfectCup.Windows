#Requires -Version 7.4
# Copyright (c) 2026 James Maes
# SPDX-License-Identifier: MIT
<#
.SYNOPSIS
Writes a CycloneDX 1.6 inventory from the resolved .NET runtime graph and final artifact hash.
#>
[CmdletBinding()]
param(
   [Parameter(Mandatory)] [string] $Artifact,
   [Parameter(Mandatory)] [string] $Dependencies,
   [Parameter(Mandatory)] [string] $Version,
   [switch] $IncludeVelopack
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$graph = Get-Content -LiteralPath $Dependencies -Raw | ConvertFrom-Json -AsHashtable
$components = @(
   foreach($key in $graph.libraries.Keys)
   {
      $name, $resolved = $key -split '/', 2
      if(-not $resolved) { throw "Missing dependency version in $key." }
      $component = [ordered]@{ type = 'library'; name = $name; version = $resolved }
      if($graph.libraries[$key].type -eq 'package')
      {
         $component.purl = "pkg:nuget/$name@$resolved"
      }
      $component
   }
   if($IncludeVelopack)
   {
      @{ type = 'application'; name = 'Velopack installer and updater'; version = '1.2.161' }
   }
)
if($graph.libraries.Count -eq 0) { throw 'Missing runtime dependency graph.' }
$inventory = [ordered]@{
   bomFormat   = 'CycloneDX'
   specVersion = '1.6'
   version     = 1
   metadata    = @{
      component = @{
         type    = 'application'
         name    = Split-Path -Leaf $Artifact
         version = $Version
         hashes  = @(@{ alg = 'SHA-256'; content = (Get-FileHash -LiteralPath $Artifact -Algorithm SHA256).Hash })
      }
   }
   components  = $components
}
$inventory | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath "$Artifact.cdx.json" -Encoding utf8NoBOM
