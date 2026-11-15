param([switch]$Package)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = Split-Path $PSScriptRoot -Parent
Push-Location $repo
try {
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    $env:DOTNET_CLI_HOME = Join-Path $repo '.tools/dotnet'
    $evidenceRoot = Join-Path $repo 'artifacts/v02'
    New-Item -ItemType Directory -Path $evidenceRoot -Force | Out-Null
    dotnet build DesktopWidgets.sln -c Release -m:1 -nr:false 2>&1 | Tee-Object "$evidenceRoot/build.txt"
    if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
    dotnet tests/DesktopWidgets.Tests/bin/Release/net10.0/DesktopWidgets.Tests.dll "$evidenceRoot/core-tests" 2>&1 | Tee-Object "$evidenceRoot/core-tests.txt"
    if ($LASTEXITCODE -ne 0) { throw 'Core tests failed' }
    dotnet tests/DesktopWidgets.HomeAssistantTests/bin/Release/net10.0/DesktopWidgets.HomeAssistantTests.dll "$evidenceRoot/ha-tests" 2>&1 | Tee-Object "$evidenceRoot/ha-tests.txt"
    if ($LASTEXITCODE -ne 0) { throw 'Home Assistant protocol tests failed' }
    dotnet tests/DesktopWidgets.WindowsTests/bin/Release/net10.0-windows/DesktopWidgets.WindowsTests.dll "$evidenceRoot/windows-tests" 2>&1 | Tee-Object "$evidenceRoot/windows-tests.txt"
    if ($LASTEXITCODE -ne 0) { throw 'Windows integration tests failed' }
    if ($Package) {
        [xml]$properties = Get-Content Directory.Build.props
        $version = [string]$properties.Project.PropertyGroup.Version
        $publishRoot = Join-Path $repo "artifacts/publish/v$version-win-x64"
        $zipPath = Join-Path $repo "artifacts/DesktopWidgets-$version-win-x64.zip"
        dotnet publish src/DesktopWidgets.App/DesktopWidgets.App.csproj -c Release -r win-x64 --self-contained false -o $publishRoot -m:1 -nr:false 2>&1 | Tee-Object "$evidenceRoot/publish.txt"
        if ($LASTEXITCODE -ne 0) { throw 'Publish failed' }
        Copy-Item README.md "$publishRoot/README.md"
        New-Item -ItemType Directory -Path "$publishRoot/docs" -Force | Out-Null
        Copy-Item docs/* "$publishRoot/docs/" -Recurse -Force
        Compress-Archive -Path "$publishRoot/*" -DestinationPath $zipPath -Force
        Get-FileHash $zipPath -Algorithm SHA256 | Format-List
    }
} finally { Pop-Location }
