#Requires -Version 7.4
# Copyright (c) 2026 James Maes
# SPDX-License-Identifier: MIT

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

BeforeAll `
{
   $script:Preflight = Join-Path $PSScriptRoot 'Assert-ReleaseSigning.ps1'
   $script:ValidWorkflow = @"
name: release
on:
  push:
    tags: ['v*']
jobs:
  release:
    env:
      AZURE_CLIENT_ID: `${{ vars.AZURE_CLIENT_ID }}
      AZURE_TENANT_ID: `${{ vars.AZURE_TENANT_ID }}
      AZURE_CLIENT_SECRET: `${{ secrets.AZURE_CLIENT_SECRET }}
      ARTIFACT_SIGNING_ENDPOINT: `${{ vars.ARTIFACT_SIGNING_ENDPOINT }}
      ARTIFACT_SIGNING_ACCOUNT: `${{ vars.ARTIFACT_SIGNING_ACCOUNT }}
      ARTIFACT_SIGNING_PROFILE: `${{ vars.ARTIFACT_SIGNING_PROFILE }}
      ARTIFACT_SIGNING_SUBJECT: `${{ vars.ARTIFACT_SIGNING_SUBJECT }}
    steps:
      - run: pwsh -NoProfile -File ./.gitea/scripts/Release.ps1
"@
   $script:Settings = @{
      AZURE_CLIENT_ID           = '11111111-1111-4111-8111-111111111111'
      AZURE_TENANT_ID           = '22222222-2222-4222-8222-222222222222'
      AZURE_CLIENT_SECRET       = 'example-test-placeholder-secret'
      ARTIFACT_SIGNING_ENDPOINT = 'https://eus.codesigning.azure.net'
      ARTIFACT_SIGNING_ACCOUNT  = 'example-signing'
      ARTIFACT_SIGNING_PROFILE  = 'releases'
      ARTIFACT_SIGNING_SUBJECT  = 'CN=Verified Example Publisher'
   }
   $script:OldSettings = @{}
   foreach($name in $script:Settings.Keys) { $script:OldSettings[$name] = [Environment]::GetEnvironmentVariable($name) }
}

Describe 'Release publication' {
   It 'uses the repository job token instead of package credentials' {
      $workflow = Get-Content -LiteralPath (Join-Path $PSScriptRoot '../.gitea/workflows/release.yaml') -Raw
      $workflow | Should -Match ([regex]::Escape('TOKEN: ${{ github.token }}'))
      $workflow | Should -Not -Match 'PACKAGES_TOKEN'
      $workflow | Should -Match 'contents: write'
   }
}

AfterAll `
{
   foreach($name in $script:OldSettings.Keys) { [Environment]::SetEnvironmentVariable($name, $script:OldSettings[$name]) }
}

Describe 'Gitea release signing preflight' `
{
   BeforeEach `
   {
      foreach($name in $script:Settings.Keys) { [Environment]::SetEnvironmentVariable($name, $script:Settings[$name]) }
      $script:Workflow = Join-Path $TestDrive 'release.yaml'
      Set-Content -LiteralPath $script:Workflow -Value $script:ValidWorkflow
   }

   It 'accepts complete configuration without contacting Azure' `
   {
      { & $script:Preflight -WorkflowPath $script:Workflow -RequireClientSecret } | Should -Not -Throw
   }

   It 'accepts the repository Gitea release workflow with verified environment variables' `
   {
      { & $script:Preflight -RequireClientSecret } | Should -Not -Throw
   }

   It 'blocks a release workflow missing signing variable wiring' `
   {
      Set-Content -LiteralPath $script:Workflow -Value ($script:ValidWorkflow -replace '(?m)^      ARTIFACT_SIGNING_SUBJECT:.*$', '')
      { & $script:Preflight -WorkflowPath $script:Workflow } | Should -Throw '*missing signing configuration wiring*'
   }

   It 'blocks a release workflow that does not invoke Release.ps1' `
   {
      Set-Content -LiteralPath $script:Workflow -Value ($script:ValidWorkflow -replace 'Release\.ps1', 'Other.ps1')
      { & $script:Preflight -WorkflowPath $script:Workflow } | Should -Throw '*signed release script*'
   }

   It 'blocks a missing client secret when RequireClientSecret is set' `
   {
      $env:AZURE_CLIENT_SECRET = ''
      { & $script:Preflight -WorkflowPath $script:Workflow -RequireClientSecret } | Should -Throw '*Missing verified signing variable: AZURE_CLIENT_SECRET*'
   }

   It 'blocks a missing publisher subject before release work starts' `
   {
      $env:ARTIFACT_SIGNING_SUBJECT = ''
      { & $script:Preflight -WorkflowPath $script:Workflow } | Should -Throw '*Missing verified signing variable: ARTIFACT_SIGNING_SUBJECT*'
   }

   It 'does not accept a directory domain as the tenant GUID' `
   {
      $env:AZURE_TENANT_ID = 'example.onmicrosoft.com'
      { & $script:Preflight -WorkflowPath $script:Workflow } | Should -Throw '*Invalid signing identifier: AZURE_TENANT_ID*'
   }

   It 'rejects an empty client identifier' `
   {
      $env:AZURE_CLIENT_ID = [guid]::Empty.ToString()
      { & $script:Preflight -WorkflowPath $script:Workflow } | Should -Throw '*Invalid signing identifier: AZURE_CLIENT_ID*'
   }

   It 'rejects an unrelated endpoint that must not receive signing requests' `
   {
      $env:ARTIFACT_SIGNING_ENDPOINT = 'https://example.com'
      { & $script:Preflight -WorkflowPath $script:Workflow } | Should -Throw '*endpoint must use HTTPS*'
   }

   It 'rejects an unencrypted signing endpoint' `
   {
      $env:ARTIFACT_SIGNING_ENDPOINT = 'http://eus.codesigning.azure.net'
      { & $script:Preflight -WorkflowPath $script:Workflow } | Should -Throw '*endpoint must use HTTPS*'
   }
}
