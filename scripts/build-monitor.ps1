$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot
$source = Join-Path $project 'src\LightsOut.Monitor'
$output = Join-Path $project 'artifacts\monitor\LightsOut.Monitor.apk'
$sdkRoot = if ($env:ANDROID_HOME) { $env:ANDROID_HOME } else { $env:ANDROID_SDK_ROOT }
if (!$env:JAVA_HOME -or !$sdkRoot) { throw 'Set JAVA_HOME (JDK 17+) and ANDROID_HOME (Android SDK with platform 36 and build-tools 37.0.0).' }
$jdk = Join-Path $env:JAVA_HOME 'bin'
$buildTools = Join-Path $sdkRoot 'build-tools\37.0.0'
$android = Join-Path $sdkRoot 'platforms\android-36\android.jar'
$stage = Join-Path $project ('.tools\monitor-build-' + [Guid]::NewGuid().ToString('N'))
$signing = Join-Path $project '.tools\monitor-signing'
$secret = Join-Path $signing 'password'
$store = Join-Path $signing 'monitor.p12'
$classes = Join-Path $stage 'classes'
$priorOptions = $env:JAVA_TOOL_OPTIONS
$priorPass = $env:LIGHTSOUT_SIGN_PASS
function Invoke-BuildTool($program, [string[]]$arguments) {
    & $program @arguments
    if ($LASTEXITCODE) { throw "$(Split-Path -Leaf $program) failed ($LASTEXITCODE)." }
}
try {
    & (Join-Path $PSScriptRoot 'initialize.ps1')
    New-Item -ItemType Directory -Force -Path $classes,$signing,(Split-Path -Parent $output) | Out-Null
    $env:JAVA_TOOL_OPTIONS = '-XX:-UsePerfData "-Djava.io.tmpdir={0}" "-Duser.home={1}\.tools\profile"' -f $env:TEMP,$project
    if (!(Test-Path -LiteralPath $store)) {
        if (!(Test-Path -LiteralPath $secret)) {
            $bytes = New-Object byte[] 32
            $rng = [Security.Cryptography.RandomNumberGenerator]::Create()
            try { $rng.GetBytes($bytes) } finally { $rng.Dispose() }
            [IO.File]::WriteAllText($secret,[Convert]::ToBase64String($bytes))
        }
        $env:LIGHTSOUT_SIGN_PASS = [IO.File]::ReadAllText($secret)
        Invoke-BuildTool "$jdk\keytool.exe" @('-genkeypair','-storetype','PKCS12','-keystore',$store,'-storepass:env','LIGHTSOUT_SIGN_PASS','-alias','lightsout','-keyalg','RSA','-keysize','3072','-validity','10000','-dname','CN=Lights Out')
    }
    $env:LIGHTSOUT_SIGN_PASS = [IO.File]::ReadAllText($secret)
    $sources = @(Get-ChildItem -LiteralPath $source,(Join-Path $project 'src\LightsOut.Android') -Filter '*.java' -File | ForEach-Object FullName)
    Invoke-BuildTool "$jdk\javac.exe" (@('--release','8','-Xlint:-options','-encoding','UTF-8','-classpath',$android,'-d',$classes) + $sources)
    $bytecode = @(Get-ChildItem -LiteralPath $classes -Recurse -Filter '*.class' | ForEach-Object FullName)
    Invoke-BuildTool "$jdk\java.exe" (@('-cp',"$buildTools\lib\d8.jar",'com.android.tools.r8.D8','--min-api','28','--lib',$android,'--output',$stage) + $bytecode)
    # 无障碍服务的配置只能通过 @xml 资源引用，所以有 res 目录时先编译再链接。
    $res = Join-Path $source 'res'
    if (Test-Path -LiteralPath $res) {
        $resZip = Join-Path $stage 'res.zip'
        Invoke-BuildTool "$buildTools\aapt2.exe" @('compile','--dir',$res,'-o',$resZip)
        Invoke-BuildTool "$buildTools\aapt2.exe" @('link','-o',"$stage\base.apk",'--manifest',"$source\AndroidManifest.xml",'-I',$android,'-R',$resZip)
    } else {
        Invoke-BuildTool "$buildTools\aapt2.exe" @('link','-o',"$stage\base.apk",'--manifest',"$source\AndroidManifest.xml",'-I',$android)
    }
    Invoke-BuildTool "$jdk\jar.exe" @('uf',"$stage\base.apk",'-C',$stage,'classes.dex')
    Invoke-BuildTool "$buildTools\zipalign.exe" @('-f','4',"$stage\base.apk","$stage\aligned.apk")
    $signer = "$buildTools\lib\apksigner.jar"
    Invoke-BuildTool "$jdk\java.exe" @('-jar',$signer,'sign','--ks',$store,'--ks-key-alias','lightsout','--ks-pass','env:LIGHTSOUT_SIGN_PASS','--out',"$stage\signed.apk","$stage\aligned.apk")
    Invoke-BuildTool "$jdk\java.exe" @('-jar',$signer,'verify',"$stage\signed.apk")
    Copy-Item -LiteralPath "$stage\signed.apk" -Destination $output -Force
} finally {
    $env:JAVA_TOOL_OPTIONS = $priorOptions
    $env:LIGHTSOUT_SIGN_PASS = $priorPass
    if (Test-Path -LiteralPath $stage) {
        $resolved = (Resolve-Path -LiteralPath $stage).Path
        if ($resolved.StartsWith("$project\.tools\monitor-build-", [StringComparison]::OrdinalIgnoreCase)) {
            # 清理失败不该让已经签好的 APK 变成一次失败的构建；残留目录下次还能覆盖使用。
            try { Remove-Item -LiteralPath $resolved -Recurse -Force -ErrorAction Stop }
            catch { Write-Warning "临时目录未能删除：$resolved" }
        }
    }
}
