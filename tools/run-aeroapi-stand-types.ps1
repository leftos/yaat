# Runs tools/aeroapi_stand_types.py with the FlightAware AeroAPI key taken from the user-scope
# environment when this process lacks it. Every argument passes through; the script's exit code is returned.
$ErrorActionPreference = 'Stop'
if (-not $env:FLIGHTAWARE_API_KEY) {
    $env:FLIGHTAWARE_API_KEY = [Environment]::GetEnvironmentVariable('FLIGHTAWARE_API_KEY', 'User')
}
uv run --no-project python (Join-Path $PSScriptRoot 'aeroapi_stand_types.py') @args
exit $LASTEXITCODE
