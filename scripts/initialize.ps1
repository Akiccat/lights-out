param([string]$Proxy)
$ErrorActionPreference = 'Stop'
if ($Proxy) {
    $proxyUri = [Uri]$Proxy
    if ($proxyUri.Scheme -notin @('http', 'https', 'socks5', 'socks5h')) { throw 'Unsupported proxy scheme.' }
    $env:HTTPS_PROXY = $Proxy
    $env:HTTP_PROXY = $Proxy
}
$projectRoot = Split-Path -Parent $PSScriptRoot
$localDirectories = @{
    APPDATA = '.tools\profile\Roaming'
    LOCALAPPDATA = '.tools\profile\Local'
    DOTNET_CLI_HOME = '.tools\cli-home'
    NUGET_PACKAGES = '.nuget\packages'
    NUGET_HTTP_CACHE_PATH = '.nuget\http-cache'
    NUGET_PLUGINS_CACHE_PATH = '.nuget\plugins-cache'
    NUGET_SCRATCH = '.tools\nuget-scratch'
    TEMP = '.tools\temp'
    TMP = '.tools\temp'
    DOTNET_BUNDLE_EXTRACT_BASE_DIR = '.tools\bundle'
    MSBUILDDEBUGPATH = '.tools\logs'
}
foreach ($entry in $localDirectories.GetEnumerator()) {
    $directory = Join-Path $projectRoot $entry.Value
    New-Item -ItemType Directory -Path $directory -Force | Out-Null
    [Environment]::SetEnvironmentVariable($entry.Key, $directory, 'Process')
}
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = 'true'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:MSBUILDDISABLENODEREUSE = '1'
$sdkVersion = (Get-Content -LiteralPath (Join-Path $projectRoot 'global.json') -Raw | ConvertFrom-Json).sdk.version
$sdkDirectory = Join-Path $projectRoot '.tools\dotnet'
$sdkExecutable = Join-Path $sdkDirectory 'dotnet.exe'

if (-not (Test-Path -LiteralPath (Join-Path $sdkDirectory "sdk\$sdkVersion\dotnet.dll"))) {
    New-Item -ItemType Directory -Path $sdkDirectory -Force | Out-Null
    $archivePath = Join-Path $projectRoot ".tools\dotnet-sdk-$sdkVersion-win-x64.zip"
    $expectedHash = '330ddd2665b43cd2e428216a0d8ea1ac7bb19b5434fdc530e62010dc3b52823a620bf95489d628e1ed6f5122401793ee4887cca4a019122361a1231497f632ee'
    $validArchive = (Test-Path -LiteralPath $archivePath) -and ((Get-FileHash -LiteralPath $archivePath -Algorithm SHA512).Hash -eq $expectedHash)
    if (-not $validArchive) {
        Write-Host "Downloading .NET SDK $sdkVersion into this project..."
        $downloadArguments = @('--fail', '--location', '--retry', '2', '--retry-max-time', '120', '--connect-timeout', '20', '--max-time', '480', '--output', $archivePath)
        if ($Proxy) { $downloadArguments += @('--proxy', $Proxy) }
        $downloadArguments += "https://dotnetcli.blob.core.windows.net/dotnet/Sdk/$sdkVersion/dotnet-sdk-$sdkVersion-win-x64.zip"
        & curl.exe @downloadArguments
        if ($LASTEXITCODE -ne 0) { throw 'SDK download failed.' }
    }
    if ((Get-FileHash -LiteralPath $archivePath -Algorithm SHA512).Hash -ne $expectedHash) { throw 'SDK SHA-512 mismatch.' }
    Expand-Archive -LiteralPath $archivePath -DestinationPath $sdkDirectory -Force
}

$env:DOTNET_ROOT = $sdkDirectory
& $sdkExecutable --version
if ($LASTEXITCODE -ne 0) { throw 'The project-local SDK is unavailable.' }
