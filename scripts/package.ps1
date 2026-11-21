param([string]$Proxy)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$originalEnvironment = [Environment]::GetEnvironmentVariables('Process')
Push-Location $projectRoot
try {
    & (Join-Path $PSScriptRoot 'initialize.ps1') -Proxy $Proxy
    $sdk = Join-Path $projectRoot '.tools\dotnet\dotnet.exe'
    & $sdk restore LightsOut.slnx --configfile NuGet.Config --locked-mode -p:Platform=x64
    if ($LASTEXITCODE) { throw 'Locked restore failed.' }

    $version = ([xml](Get-Content -LiteralPath 'Directory.Build.props' -Raw)).Project.PropertyGroup.Version
    $release = "LightsOut-$version-win-x64"
    $dist = Join-Path $projectRoot 'dist'
    New-Item -ItemType Directory -Force -Path $dist | Out-Null
    $destination = Join-Path $dist $release
    if ((Test-Path -LiteralPath $destination) -or (Test-Path -LiteralPath "$destination.zip")) {
        $destination += '-' + [Guid]::NewGuid().ToString('N').Substring(0,8)
    }
    $stage = Join-Path $projectRoot ('.tools\package-' + [Guid]::NewGuid().ToString('N'))
    $app = Join-Path $stage 'app'
    & $sdk publish src/LightsOut.App/LightsOut.App.csproj -c Release --no-restore -p:Platform=x64 --nologo -o $app
    if ($LASTEXITCODE) { throw 'WinUI publication failed.' }
    # Both projects use the same locked x64 runtime, which can be shared on disk.
    & $sdk publish src/LightsOut.Host/LightsOut.Host.csproj -c Release --no-restore -p:Platform=x64 --nologo -o $app
    if ($LASTEXITCODE) { throw 'Host publication failed.' }

    # Windows 11 includes the .NET Framework compiler. This short-lived launcher keeps the
    # install root navigable and passes the local temp directory to WinUI before startup.
    $launcherCompiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    & $launcherCompiler /nologo /target:winexe /platform:x64 /optimize+ /reference:System.Windows.Forms.dll /win32manifest:scripts\launcher.manifest /win32icon:assets\LightsOut.ico "/out:$stage\LightsOut.exe" scripts\PortableLauncher.cs
    if ($LASTEXITCODE) { throw 'Launcher compilation failed.' }
    [IO.File]::WriteAllText((Join-Path $stage 'LightsOut.portable'), $version)
    Copy-Item -LiteralPath 'docs\portable.md' -Destination (Join-Path $stage '使用说明.md')

    foreach ($required in @('LightsOut.exe','app\LightsOut.App.exe','app\Assets\LightsOut.Monitor.apk','app\Assets\HdrToneTool.jar','app\Assets\Eclipse.png','app\Assets\CrtChassis.png','app\Assets\CrtPhosphor.png','app\Assets\LightsOut.ico','app\size-presets.json','app\Microsoft.ui.xaml.dll','app\resources.pri','app\App.xbf','app\MainWindow.xbf','app\MonitorPanel.xbf','app\coreclr.dll','app\LightsOut.Host.exe','app\LightsOut.Host.deps.json','app\LightsOut.App.deps.json')) {
        if (-not (Test-Path -LiteralPath (Join-Path $stage $required) -PathType Leaf)) { throw "Missing release component: $required" }
    }
    $verifiedStage = (Resolve-Path -LiteralPath $stage).Path
    if (-not $verifiedStage.StartsWith("$projectRoot\.tools\package-", [StringComparison]::OrdinalIgnoreCase) -or
        -not [IO.Path]::GetFullPath($destination).StartsWith("$dist\", [StringComparison]::OrdinalIgnoreCase)) { throw 'Unexpected package path.' }
    # Write the archive before the editable portable directory can acquire user data.
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($verifiedStage, "$destination.zip", [IO.Compression.CompressionLevel]::Optimal, $false)
    Move-Item -LiteralPath $verifiedStage -Destination $destination
    Write-Host "Executable: $destination\LightsOut.exe"
    Write-Host "Archive: $destination.zip"
} finally {
    Pop-Location
    foreach ($key in [Environment]::GetEnvironmentVariables('Process').Keys) {
        if ([Environment]::GetEnvironmentVariable($key, 'Process') -cne $originalEnvironment[$key]) {
            [Environment]::SetEnvironmentVariable($key, $originalEnvironment[$key], 'Process')
        }
    }
}
