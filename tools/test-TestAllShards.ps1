#!/usr/bin/env pwsh
# Case table for tools/TestAllShards.ps1: the checks that let test-all.ps1 split a test project over
# several processes without dropping a test or running one twice. Nothing busy runs here, so the script
# is not gated.
[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSAvoidUsingWriteHost', '',
    Justification = 'The case results are the script''s console output, as in test-all.ps1.')]
param([string]$ShardsScript = (Join-Path $PSScriptRoot 'TestAllShards.ps1'))
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. $ShardsScript

$alpha = 'tests/Alpha.Tests/Alpha.Tests.csproj'
$beta = 'tests/Beta.Tests/Beta.Tests.csproj'
$failures = @()

# Passes when $Problems is exactly one line holding every one of $Expected, or is empty when none is given.
function Add-ProblemCase {
    param([string]$Name, [AllowEmptyCollection()][string[]]$Problems, [string[]]$Expected = @())
    $wanted = [Math]::Min($Expected.Count, 1)
    $found = @($Problems | Where-Object { $_ })
    $missing = @($Expected | Where-Object { ($found -join "`n") -cnotlike "*$_*" })
    if (($found.Count -eq $wanted) -and ($missing.Count -eq 0)) {
        Write-Host "PASS: $Name"
        return
    }
    $script:failures += $Name
    Write-Host "FAIL: $Name - expected $wanted problem(s) naming [$($Expected -join ', ')], got [$($found -join ' | ')]"
}

function Get-ShardCaseProblem {
    param([string]$Json)
    return @(Get-TestAllShardProblem -ShardMap ($Json | ConvertFrom-Json -AsHashtable) -TestProjects @($alpha))
}

function Get-CoverageCaseProblem {
    param([string[]]$Unsharded, [string[]]$Sharded)
    $lists = @{
        SolutionProjects  = @($alpha, $beta)
        BuiltProjects     = @($alpha, $beta)
        UnshardedProjects = $Unsharded
        ShardedProjects   = $Sharded
    }
    return @(Get-TestAllCoverageProblem @lists)
}

Add-ProblemCase 'disjoint shards pass' (Get-ShardCaseProblem "{ `"$alpha`": [[`"A.B`", `"A.Ba`"], [`"A.C`"]] }")
Add-ProblemCase 'a prefix that begins with one of a later shard is refused' `
    (Get-ShardCaseProblem "{ `"$alpha`": [[`"A.Bcd`"], [`"A.Bc`"]] }") @($alpha, "'A.Bcd'", "'A.Bc'")
Add-ProblemCase 'a prefix that is the beginning of one of a later shard is refused' `
    (Get-ShardCaseProblem "{ `"$alpha`": [[`"A.X`"], [`"A.Bc`"], [`"A.D`", `"A.Bcd`"]] }") @($alpha, "'A.Bc'", "'A.Bcd'")
Add-ProblemCase 'the same prefix in two shards is refused' `
    (Get-ShardCaseProblem "{ `"$alpha`": [[`"A.B`"], [`"A.B`"]] }") @($alpha, "'A.B'")
Add-ProblemCase 'an empty shard is refused' (Get-ShardCaseProblem "{ `"$alpha`": [[`"A.B`"], []] }") @($alpha, 'no prefixes')
Add-ProblemCase 'a project without a shard is refused' (Get-ShardCaseProblem "{ `"$alpha`": [] }") @($alpha, 'no prefixes')
Add-ProblemCase 'a project outside the test solution is refused' (Get-ShardCaseProblem "{ `"$beta`": [[`"B.A`"]] }") @($beta)

Add-ProblemCase 'each project in one list passes' (Get-CoverageCaseProblem @($alpha) @($beta))
Add-ProblemCase 'a project in neither list is refused' (Get-CoverageCaseProblem @($alpha) @()) @($beta, 'neither')
Add-ProblemCase 'a project in both lists is refused' (Get-CoverageCaseProblem @($alpha, $beta) @($beta)) @($beta, 'twice')

$yaatRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
Add-ProblemCase 'the checkout''s own files pass' @(Get-TestAllPlanProblem -YaatRoot $yaatRoot)

if ($failures.Count -gt 0) {
    Write-Host "$($failures.Count) case(s) failed"
    exit 1
}
Write-Host 'PASS: every test project runs, and no class runs in two shards'
exit 0
