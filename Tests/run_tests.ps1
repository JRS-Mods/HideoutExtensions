param(
    [Alias('SPTPath')]
    [string] $TarkovDir = (Join-Path $PSScriptRoot '..\..\..\SPT 5'),
    # Only the tests whose name contains one of these (e.g. FloorPlan, SpotTests.Every).
    [string[]] $Filter = @()
)

# The offline tests: builds the client's sources with the tests and runs them outside the game.
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'HideoutExtensions.Tests.csproj'
$userDotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
$dotnet = if (Test-Path $userDotnet) { $userDotnet } else { 'dotnet' }
& $dotnet build $project -c Release --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'The tests didn''t build.' }
$env:SPT_PATH = $TarkovDir
& (Join-Path $PSScriptRoot 'bin\Release\HideoutExtensions.Tests.exe') @Filter
if ($LASTEXITCODE -ne 0) { throw 'Some tests failed (see above).' }
