param(
    [Alias('SPTPath')]
    [string] $TarkovDir = (Join-Path $PSScriptRoot '..\..\SPT 5'),
    [switch] $NoInstall,
    [switch] $SkipTests
)

$ErrorActionPreference = 'Stop'
$name = 'HideoutExtensions'
$root = $PSScriptRoot
$client = Join-Path $root "Client\$name.csproj"
$server = Join-Path $root "Server\$name.Server.csproj"

if (-not (Test-Path (Join-Path $TarkovDir 'BepInEx\core\BepInEx.Unity.IL2CPP.dll'))) {
    throw "$TarkovDir doesn't look like an SPT 5 folder (no BepInEx\core\BepInEx.Unity.IL2CPP.dll)."
}

# One version for both halves.
$version = ([xml](Get-Content $client)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$pluginVersion = (Select-String -Path (Join-Path $root 'Client\Plugin.cs') -Pattern 'Version = "([^"]+)"').Matches[0].Groups[1].Value
$serverVersion = ([xml](Get-Content $server)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$metaVersion = (Select-String -Path (Join-Path $root 'Server\ModMetadata.cs') -Pattern 'new\("([^"]+)"\)').Matches[0].Groups[1].Value
if ($version -ne $pluginVersion -or $version -ne $serverVersion -or $version -ne $metaVersion) {
    throw "Versions differ: client csproj $version, Plugin.cs $pluginVersion, server csproj $serverVersion, ModMetadata $metaVersion."
}

# The overview cap's shader (Shaders\build_shader.ps1, needs a signed-in Unity 6000.5.7); without it built rooms stay black on the overview.
$shaderBundle = Join-Path $root 'Client\hideoutextensions.bundle'
if (-not [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($shaderBundle), 0, 40).Contains('6000.5.')) {
    Write-Warning "$shaderBundle wasn't made with the game's Unity (6000.5.7f1), so built rooms may stay black on the overview: run Shaders\build_shader.ps1."
}

# The offline tests come first: nothing's packed or installed if any fail.
if (-not $SkipTests) { & (Join-Path $root 'Tests\run_tests.ps1') -TarkovDir $TarkovDir }

# A running server locks its DLL: move that one aside (it keeps running) and clear older ones once they're free.
if (-not $NoInstall) {
    $serverDest = Join-Path $TarkovDir "SPT_Runtime\user\mods\$name.Server"
    Get-ChildItem $serverDest -Filter '*.dll.previous*' -ErrorAction SilentlyContinue | ForEach-Object { Remove-Item $_.FullName -ErrorAction SilentlyContinue }
    $installed = Join-Path $serverDest "$name.Server.dll"
    if (Test-Path $installed) {
        try { [IO.File]::Open($installed, 'Open', 'ReadWrite', 'None').Close() }
        catch { Rename-Item $installed "$name.Server.dll.previous-$(Get-Date -Format yyyyMMddHHmmss)" }
    }
}

$userDotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
$dotnet = if (Test-Path $userDotnet) { $userDotnet } else { 'dotnet' }
$deploy = (-not $NoInstall).ToString().ToLower()
# The server project builds the client too, and packs (and installs) both.
& $dotnet build $server -c Release "-p:TarkovDir=$([IO.Path]::GetFullPath($TarkovDir))" "-p:DeployToGame=$deploy" --nologo
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
