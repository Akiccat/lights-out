param([switch]$UpdateLock, [switch]$HostOnly, [string]$Proxy)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$originalEnvironment = [Environment]::GetEnvironmentVariables('Process')
$sdkExecutable = Join-Path $projectRoot '.tools\dotnet\dotnet.exe'
$target = if ($HostOnly) { 'src\LightsOut.Host\LightsOut.Host.csproj' } else { 'LightsOut.slnx' }
Push-Location $projectRoot
try {
    & (Join-Path $PSScriptRoot 'initialize.ps1') -Proxy $Proxy
    $restoreArguments = @('restore', $target, '--configfile', 'NuGet.Config', '-p:Platform=x64')
    if (-not $UpdateLock) { $restoreArguments += '--locked-mode' }
    & $sdkExecutable @restoreArguments
    if ($LASTEXITCODE -ne 0) { throw 'Dependency restore failed.' }
    & $sdkExecutable build $target --no-restore -c Release '-p:Platform=x64' --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Compilation failed.' }
    & $sdkExecutable publish 'src\LightsOut.Host\LightsOut.Host.csproj' --no-restore -c Release '-p:Platform=x64' -o 'artifacts\m1\host' --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Host publication failed.' }
    Write-Host "M1 Host: $(Join-Path $projectRoot 'artifacts\m1\host\LightsOut.Host.exe')"
} finally {
    Pop-Location
    # A build launched from an interactive shell must not leave its cache or proxy settings there.
    foreach ($key in [Environment]::GetEnvironmentVariables('Process').Keys) {
        $before = $originalEnvironment[$key]
        if ([Environment]::GetEnvironmentVariable($key, 'Process') -cne $before) {
            [Environment]::SetEnvironmentVariable($key, $before, 'Process')
        }
    }
}
