#!/usr/bin/env pwsh
# The suites tools/test-all.ps1 runs: the test projects it splits over several processes (shards), the
# checks that every test still runs exactly once, and the job each suite runs in.
#
# Dot-sourced by test-all.ps1. tools/test-shards.json maps a test project to its shards, each a list of
# class-name prefixes. The file leaves out one more shard: the rest, every class no listed prefix
# matches, so a new class lands there and none is dropped. The prefixes of two shards never begin with
# one another, so no class matches two shards: together the shards run each test exactly once.
[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseShouldProcessForStateChangingFunctions', '',
    Justification = 'Start-TestJob starts only this run''s own job, and New-Suite only builds a record.')]
param()

$testAllJobPidTag = 'test-all-job-pid'

# The shards of tools/test-shards.json: project path to a list of shards, each a list of prefixes.
function Read-TestAllShardMap {
    param([Parameter(Mandatory)][string]$Path)
    return Get-Content -Raw -LiteralPath $Path | ConvertFrom-Json -AsHashtable
}

# The test projects a solution (.slnx) or solution filter (.slnf) lists, with forward slashes.
function Read-TestAllTestProject {
    param([Parameter(Mandatory)][string]$Path)
    $text = Get-Content -Raw -LiteralPath $Path
    $projects = if ($Path -like '*.slnx') {
        ([xml]$text).SelectNodes('//Project') | ForEach-Object { $_.GetAttribute('Path') }
    } else {
        ($text | ConvertFrom-Json).solution.projects
    }
    return @($projects | ForEach-Object { $_ -replace '\\', '/' } | Where-Object { $_ -like 'tests/*' })
}

# The prefixes of two shards of $Project that could both match one class. The comparison ignores case,
# so it holds whether or not the runner's filter does.
function Get-TestAllPrefixOverlap {
    param(
        [Parameter(Mandatory)][string]$Project,
        [Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Shards
    )
    $ignoreCase = [System.StringComparison]::OrdinalIgnoreCase
    for ($first = 0; $first -lt $Shards.Count; $first++) {
        for ($second = $first + 1; $second -lt $Shards.Count; $second++) {
            foreach ($one in $Shards[$first]) {
                foreach ($other in $Shards[$second]) {
                    if ($one.StartsWith($other, $ignoreCase) -or $other.StartsWith($one, $ignoreCase)) {
                        "${Project}: '$one' (shard $($first + 1)) and '$other' (shard $($second + 1)) overlap, so a class could run twice."
                    }
                }
            }
        }
    }
}

# What is wrong with a shard map, one line each; nothing when every test of each project in it runs
# exactly once. $TestProjects are the test projects the run builds.
function Get-TestAllShardProblem {
    param(
        [Parameter(Mandatory)][System.Collections.IDictionary]$ShardMap,
        [Parameter(Mandatory)][AllowEmptyCollection()][string[]]$TestProjects
    )
    foreach ($project in $ShardMap.Keys) {
        if ($TestProjects -notcontains $project) {
            "${project}: sharded, but not a test project of tools/yaat.tests.slnf."
        }
        $shards = @($ShardMap[$project])
        if (($shards.Count -eq 0) -or (@($shards | Where-Object { @($_).Count -eq 0 }).Count -gt 0)) {
            "${project}: a shard has no prefixes."
        }
        foreach ($prefix in @($shards | ForEach-Object { $_ })) {
            # A wildcard inside a prefix would match classes the overlap check cannot see.
            if ($prefix -notmatch '^[\w.]+$') {
                "${project}: '$prefix' is not a class-name prefix (letters, digits, '_' and '.')."
            }
        }
        Get-TestAllPrefixOverlap -Project $project -Shards $shards
    }
}

# The test projects of yaat.slnx the run would build but never test, test twice, or not build at all.
function Get-TestAllCoverageProblem {
    param(
        [Parameter(Mandatory)][AllowEmptyCollection()][string[]]$SolutionProjects,
        [Parameter(Mandatory)][AllowEmptyCollection()][string[]]$BuiltProjects,
        [Parameter(Mandatory)][AllowEmptyCollection()][string[]]$UnshardedProjects,
        [Parameter(Mandatory)][AllowEmptyCollection()][string[]]$ShardedProjects
    )
    foreach ($project in $SolutionProjects) {
        if ($BuiltProjects -notcontains $project) {
            "${project}: in yaat.slnx but not in tools/yaat.tests.slnf; add it there (and any tools/ project it references)."
        }
        $unsharded = $UnshardedProjects -contains $project
        $sharded = $ShardedProjects -contains $project
        if ($unsharded -and $sharded) {
            "${project}: in tools/yaat.tests.unsharded.slnf and in tools/test-shards.json, so it would run twice; take it out of one."
        } elseif ((-not $unsharded) -and (-not $sharded)) {
            "${project}: neither in tools/yaat.tests.unsharded.slnf nor in tools/test-shards.json, so it would never run; add it to one."
        }
    }
}

# Every problem of the checkout's own solution, filters and shard file.
function Get-TestAllPlanProblem {
    param([Parameter(Mandatory)][string]$YaatRoot)
    $tools = Join-Path $YaatRoot 'tools'
    $shardMap = Read-TestAllShardMap -Path (Join-Path $tools 'test-shards.json')
    $built = @(Read-TestAllTestProject -Path (Join-Path $tools 'yaat.tests.slnf'))
    Get-TestAllShardProblem -ShardMap $shardMap -TestProjects $built
    $coverage = @{
        SolutionProjects  = @(Read-TestAllTestProject -Path (Join-Path $YaatRoot 'yaat.slnx'))
        BuiltProjects     = $built
        UnshardedProjects = @(Read-TestAllTestProject -Path (Join-Path $tools 'yaat.tests.unsharded.slnf'))
        ShardedProjects   = @($shardMap.Keys)
    }
    Get-TestAllCoverageProblem @coverage
}

# One record per shard: the suite's name (client-ui-1 for the first of Yaat.Client.UI.Tests) and its
# command. $TraitFilter holds the trait options every suite of the run carries, empty for a full run.
function Get-TestAllShardSuite {
    param(
        [Parameter(Mandatory)][System.Collections.IDictionary]$ShardMap,
        [Parameter(Mandatory)][string]$Config,
        [Parameter(Mandatory)][AllowEmptyString()][string]$TraitFilter
    )
    foreach ($project in $ShardMap.Keys) {
        $assembly = [System.IO.Path]::GetFileNameWithoutExtension($project)
        $stem = ($assembly -replace '^Yaat\.', '' -replace '\.Tests$', '' -replace '\.', '-').ToLowerInvariant()
        $shards = @($ShardMap[$project])
        $filters = @(
            foreach ($shard in $shards) {
                @($shard | ForEach-Object { "--filter-class `"$_*`"" }) -join ' '
            }
            @($shards | ForEach-Object { $_ } | ForEach-Object { "--filter-not-class `"$_*`"" }) -join ' '
        )
        for ($index = 0; $index -lt $filters.Count; $index++) {
            [pscustomobject]@{
                Name    = "$stem-$($index + 1)"
                Command = "dotnet test --project $project -c $Config --no-build -- $TraitFilter $($filters[$index])"
            }
        }
    }
}

# Runs a suite's command in a job of its own. Output is captured per job and printed in a fixed order
# once every suite has finished, because interleaved output is unreadable exactly when it matters. Each
# line also goes to a log file under .tmp/ as it arrives: that log is what a killed run leaves behind,
# the last lines of each suite, and which assembly never printed its `passed` line.
#
# The yaat and server suites share %LOCALAPPDATA%/yaat, deliberately. They only write to it when the
# navdata or CIFP cache is stale (once per AIRAC cycle) and the loser of that race fails to open the
# file, catches, and falls back to the bundled TestData copies. Giving each job its own
# YAAT_APPDATA_DIR would trade that rare, self-healing window for a cold cache on every run.
function Start-TestJob {
    param([string]$WorkDir, [string]$Command, [string]$LogPath)
    # Empty the log before the job starts, so the progress reader never picks up a previous
    # run's lines in the moment before the job opens the file.
    [System.IO.File]::WriteAllBytes($LogPath, [byte[]]@())
    Start-Job -ScriptBlock {
        param($workDir, $command, $outputLogPath, $pidTag)
        # The watchdog tells by this pid which suite a test host belongs to.
        Write-Information -MessageData $PID -Tags $pidTag
        Set-Location $workDir
        # UTF-8 without a BOM and LF endings, flushed per line: the log is the only evidence a
        # host killed mid-run leaves behind, so it cannot wait for a buffer to fill.
        $writer = [System.IO.StreamWriter]::new($outputLogPath, $false, [System.Text.UTF8Encoding]::new($false))
        $writer.NewLine = "`n"
        $writer.AutoFlush = $true
        try {
            $output = Invoke-Expression $command 2>&1 | Out-String -Stream | ForEach-Object {
                $writer.WriteLine($_)
                $_
            }
            [pscustomobject]@{
                Output   = $output
                ExitCode = if ($null -eq $LASTEXITCODE) { 0 } else { $LASTEXITCODE }
            }
        } finally {
            $writer.Dispose()
        }
    } -ArgumentList $WorkDir, $Command, $LogPath, $testAllJobPidTag
}

function New-Suite {
    param([string]$Name, $Job, [string]$LogPath)
    return @{
        Name    = $Name
        Job     = $Job
        LogPath = $LogPath
        Offset  = 0L
        Running = [System.Collections.Generic.HashSet[string]]::new()
    }
}

# The pid of the process a suite's job runs in, or $null while the job has yet to announce it.
function Get-TestAllSuitePid {
    param([Parameter(Mandatory)][hashtable]$Suite)
    foreach ($record in @($Suite.Job.ChildJobs[0].Information)) {
        if ($record.Tags -contains $testAllJobPidTag) {
            return [int]$record.MessageData
        }
    }
    return $null
}
