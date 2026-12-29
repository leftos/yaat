# One of the whole-solution checks of a push (prek.toml, pre-push stage), each through the gate. They run side by side, so none
# may count on another having restored or built. A push of a work-in-progress branch, a backup, is let through unchecked: its
# code is checked when it is pushed on main or a feat/ branch, and by CI there.
param(
    [Parameter(Mandatory)]
    [ValidateSet('build', 'unused-usings', 'style', 'analyzers')]
    [string]$Check
)

$ErrorActionPreference = 'Stop'

# prek passes the remote ref; without one (a run by hand) the check runs.
$ref = $env:PRE_COMMIT_REMOTE_BRANCH
if (($ref -like 'refs/heads/*') -and ($ref -ne 'refs/heads/main') -and ($ref -notlike 'refs/heads/feat/*')) {
    Write-Host "push-check $($Check): skipped, $ref is a backup branch"
    exit 0
}

$command = switch ($Check) {
    'build' { @('dotnet', 'build', '-p:TreatWarningsAsErrors=true') }
    'unused-usings' { @('dotnet', 'format', 'style', 'yaat.slnx', '--diagnostics', 'IDE0005', '--severity', 'warn', '--verify-no-changes') }
    'style' { @('dotnet', 'format', 'style', 'yaat.slnx', '--verify-no-changes', '--severity', 'info') }
    'analyzers' { @('dotnet', 'format', 'analyzers', 'yaat.slnx', '--verify-no-changes', '--severity', 'info') }
}

& pwsh -NoProfile -File tools/gate.ps1 run --log ".tmp/push-$Check.log" --timeout 900 --slot heavy -- @command
exit $LASTEXITCODE
