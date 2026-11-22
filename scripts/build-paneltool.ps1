$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot
$source = Join-Path $project 'src\LightsOut.PanelTool'
$output = Join-Path $project 'artifacts\monitor\PanelTool.jar'
$sdkRoot = if ($env:ANDROID_HOME) { $env:ANDROID_HOME } else { $env:ANDROID_SDK_ROOT }
if (!$env:JAVA_HOME -or !$sdkRoot) { throw 'Set JAVA_HOME (JDK 17+) and ANDROID_HOME (Android SDK with platform 36 and build-tools 37.0.0).' }
$jdk = Join-Path $env:JAVA_HOME 'bin'
$buildTools = Join-Path $sdkRoot 'build-tools\37.0.0'
$android = Join-Path $sdkRoot 'platforms\android-36\android.jar'
$stage = Join-Path $project ('.tools\paneltool-build-' + [Guid]::NewGuid().ToString('N'))
$classes = Join-Path $stage 'classes'
$priorOptions = $env:JAVA_TOOL_OPTIONS
function Invoke-BuildTool($program, [string[]]$arguments) {
    & $program @arguments
    if ($LASTEXITCODE) { throw "$(Split-Path -Leaf $program) failed ($LASTEXITCODE)." }
}
try {
    & (Join-Path $PSScriptRoot 'initialize.ps1')
    New-Item -ItemType Directory -Force -Path $classes,(Split-Path -Parent $output) | Out-Null
    $env:JAVA_TOOL_OPTIONS = '-XX:-UsePerfData "-Djava.io.tmpdir={0}" "-Duser.home={1}\.tools\profile"' -f $env:TEMP,$project
    $sources = @(Get-ChildItem -LiteralPath $source,(Join-Path $project 'src\LightsOut.Android') -Filter '*.java' -File | ForEach-Object FullName)
    Invoke-BuildTool "$jdk\javac.exe" (@('--release','8','-Xlint:-options','-encoding','UTF-8','-classpath',$android,'-d',$classes) + $sources)
    $bytecode = @(Get-ChildItem -LiteralPath $classes -Recurse -Filter '*.class' | ForEach-Object FullName)
    Invoke-BuildTool "$jdk\java.exe" (@('-cp',"$buildTools\lib\d8.jar",'com.android.tools.r8.D8','--min-api','28','--lib',$android,'--output',$output) + $bytecode)
} finally {
    $env:JAVA_TOOL_OPTIONS = $priorOptions
    if (Test-Path -LiteralPath $stage) {
        $resolved = (Resolve-Path -LiteralPath $stage).Path
        if ($resolved.StartsWith("$project\.tools\paneltool-build-", [StringComparison]::OrdinalIgnoreCase)) { Remove-Item -LiteralPath $resolved -Recurse -Force }
    }
}
