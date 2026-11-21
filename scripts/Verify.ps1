param([switch]$Package)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repo = Split-Path $PSScriptRoot -Parent
Push-Location $repo
try {
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    $env:DOTNET_CLI_HOME = Join-Path $repo '.tools/dotnet'
    $evidenceRoot = Join-Path $repo 'artifacts/v052'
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
        dotnet publish src/DesktopWidgets.App/DesktopWidgets.App.csproj -c Release -r win-x64 --self-contained false -o $publishRoot -m:1 -nr:false -p:DebugType=None -p:DebugSymbols=false -p:EnableSourceLink=false "-p:PathMap=$repo=/_/" 2>&1 | Tee-Object "$evidenceRoot/publish.txt"
        if ($LASTEXITCODE -ne 0) { throw 'Publish failed' }
        Copy-Item README.md "$publishRoot/README.md"
        New-Item -ItemType Directory -Path "$publishRoot/docs" -Force | Out-Null
        $productDocs = @('ARCHITECTURE.md', 'DECISIONS.md', 'HOME-ASSISTANT.md')
        foreach ($name in $productDocs) { Copy-Item "docs/$name" "$publishRoot/docs/$name" -Force }
        # A closed allowlist prevents local reports, profiles, symbols or stale build outputs
        # from entering the public archive, even if they exist in the publish directory.
        $packageFiles = @('DesktopWidgets.exe', 'DesktopWidgets.dll', 'DesktopWidgets.deps.json', 'DesktopWidgets.runtimeconfig.json',
            'DesktopWidgets.Core.dll', 'DesktopWidgets.Audio.dll', 'DesktopWidgets.HomeAssistant.dll', 'README.md',
            'Sounds/alert.wav', 'Sounds/notice.wav', 'Sounds/soft.wav', 'Sounds/state-change.wav')
        $packageFiles += @($productDocs | ForEach-Object { "docs/$_" })
        $temporaryZip = $zipPath + '.tmp-' + [Guid]::NewGuid().ToString('N')
        try {
            $archive = [System.IO.Compression.ZipFile]::Open($temporaryZip, [System.IO.Compression.ZipArchiveMode]::Create)
            try {
                foreach ($name in $packageFiles) {
                    $file = Join-Path $publishRoot $name
                    if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing package file: $name" }
                    [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file, $name) | Out-Null
                }
            } finally { $archive.Dispose() }
            [System.IO.File]::Move($temporaryZip, $zipPath, $true)
        } finally {
            if (Test-Path -LiteralPath $temporaryZip) { Remove-Item -LiteralPath $temporaryZip -Force }
        }
        Get-FileHash $zipPath -Algorithm SHA256 | Format-List
    }
} finally { Pop-Location }
