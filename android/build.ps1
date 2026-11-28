<#
  Android 版构建脚本（不依赖 Gradle，Windows / Linux / macOS 通用）
  依赖：JDK 17 + Android SDK 的 platforms;android-34 与 build-tools;34.0.0
  用法：powershell ./android/build.ps1
  可用环境变量覆盖：ANDROID_SDK_ROOT / JAVA_HOME / KEYSTORE / KS_PASS / KS_ALIAS
  产物：dist/kugou-cover.apk（已签名）
#>

param(
    [string]$SdkRoot      = $env:ANDROID_SDK_ROOT,
    [string]$Keystore     = $env:KEYSTORE,
    [string]$KeystorePass = $env:KS_PASS,
    [string]$KeystoreAlias= $env:KS_ALIAS
)

$ErrorActionPreference = 'Stop'

$isWin = ($PSVersionTable.Platform -eq 'Win32NT') -or ($env:OS -eq 'Windows_NT')

# ---------- 默认值 ----------
if (-not $SdkRoot) {
    $SdkRoot = if ($isWin) { 'C:\AndroidBuild\sdk' } else { Join-Path $env:HOME 'android-sdk' }
}
if (-not $Keystore) {
    $Keystore = if ($isWin) { 'C:\AndroidBuild\kugou.keystore' } else { Join-Path $env:HOME '.kugou-cover-tool.keystore' }
}
if (-not $KeystorePass) { $KeystorePass = 'kugou123' }
if (-not $KeystoreAlias) { $KeystoreAlias = 'kugou' }

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$repo = Split-Path -Parent $root
$BT   = Join-Path $SdkRoot 'build-tools/34.0.0'
$AJAR = Join-Path $SdkRoot 'platforms/android-34/android.jar'
$OUT  = Join-Path $root 'out'
$GEN  = Join-Path $root 'gen'
$DIST = Join-Path $repo 'dist'

# Windows 上的工具带 .exe / .bat 后缀，类 Unix 上不带
function Resolve-Tool([string]$dir, [string]$name) {
    foreach ($candidate in @("$name.exe", "$name.bat", $name)) {
        $p = Join-Path $dir $candidate
        if (Test-Path $p) { return $p }
    }
    return $null
}

$aapt2 = Resolve-Tool $BT 'aapt2'
$d8    = Resolve-Tool $BT 'd8'
$zip   = Resolve-Tool $BT 'zipalign'
$sign  = Resolve-Tool $BT 'apksigner'

foreach ($item in @(
    @{ path = $aapt2;  name = 'aapt2' },
    @{ path = $d8;     name = 'd8' },
    @{ path = $zip;    name = 'zipalign' },
    @{ path = $sign;   name = 'apksigner' },
    @{ path = $AJAR;   name = 'android.jar (platforms;android-34)' }
)) {
    if (-not $item.path -or -not (Test-Path $item.path)) {
        throw "缺少构建工具：$($item.name)`n请先安装：sdkmanager `"platforms;android-34`" `"build-tools;34.0.0`"`n当前 SDK 路径：$SdkRoot"
    }
}
if (-not $env:JAVA_HOME -and $isWin) {
    $jdk = 'C:\Program Files\Eclipse Adoptium\jdk-17.0.19.10-hotspot'
    if (Test-Path $jdk) { $env:JAVA_HOME = $jdk }
}

Remove-Item $OUT, $GEN -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Path $OUT, $GEN, (Join-Path $OUT 'classes'), (Join-Path $OUT 'dex'), $DIST -Force | Out-Null

Write-Host '=== 1/7 aapt2 compile ==='
& $aapt2 compile --dir (Join-Path $root 'res') -o (Join-Path $OUT 'res.zip')
if ($LASTEXITCODE -ne 0) { throw 'aapt2 compile 失败' }

Write-Host '=== 2/7 aapt2 link ==='
& $aapt2 link -o (Join-Path $OUT 'base.apk') -I $AJAR `
    --manifest (Join-Path $root 'AndroidManifest.xml') --java $GEN (Join-Path $OUT 'res.zip')
if ($LASTEXITCODE -ne 0) { throw 'aapt2 link 失败' }

Write-Host '=== 3/7 javac ==='
$srcs = @(Get-ChildItem (Join-Path $root 'src') -Recurse -Filter *.java | ForEach-Object { $_.FullName })
$srcs += @(Get-ChildItem $GEN -Recurse -Filter *.java | ForEach-Object { $_.FullName })
& javac -source 8 -target 8 -encoding UTF-8 -bootclasspath $AJAR -d (Join-Path $OUT 'classes') $srcs
if ($LASTEXITCODE -ne 0) { throw 'javac 失败' }

Write-Host '=== 4/7 d8 ==='
$classes = Get-ChildItem (Join-Path $OUT 'classes') -Recurse -Filter *.class | ForEach-Object { $_.FullName }
& $d8 --lib $AJAR --min-api 21 --output (Join-Path $OUT 'dex') $classes
if ($LASTEXITCODE -ne 0) { throw 'd8 失败' }

Write-Host '=== 5/7 打包 classes.dex ==='
Copy-Item (Join-Path $OUT 'base.apk') (Join-Path $OUT 'unaligned.apk') -Force
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$z = [System.IO.Compression.ZipFile]::Open((Join-Path $OUT 'unaligned.apk'), 'Update')
($z.Entries | Where-Object { $_.FullName -eq 'classes.dex' }) | ForEach-Object { $_.Delete() }
[System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
    $z, (Join-Path $OUT 'dex/classes.dex'), 'classes.dex',
    [System.IO.Compression.CompressionLevel]::Optimal) | Out-Null
$z.Dispose()

Write-Host '=== 6/7 zipalign ==='
& $zip -f -p 4 (Join-Path $OUT 'unaligned.apk') (Join-Path $OUT 'aligned.apk')
if ($LASTEXITCODE -ne 0) { throw 'zipalign 失败' }

Write-Host '=== 7/7 签名 ==='
if (-not (Test-Path $Keystore)) {
    Write-Host '  生成自签名密钥（仅调试用，正式发布请换成自己的密钥）'
    & keytool -genkeypair -keystore $Keystore -alias $KeystoreAlias -keyalg RSA -keysize 2048 `
        -validity 10950 -storepass $KeystorePass -keypass $KeystorePass `
        -dname "CN=Kugou Cover Tool, OU=Personal, O=Personal, L=CN, C=CN" 2>$null
}
$apk = Join-Path $DIST 'kugou-cover.apk'
& $sign sign --ks $Keystore --ks-pass "pass:$KeystorePass" --key-pass "pass:$KeystorePass" `
    --out $apk (Join-Path $OUT 'aligned.apk')
if ($LASTEXITCODE -ne 0) { throw '签名失败' }

& $sign verify $apk
if ($LASTEXITCODE -ne 0) { throw '签名校验失败' }

$item = Get-Item $apk
Write-Host ("构建完成：{0}  ({1:N1} KB)" -f $item.FullName, ($item.Length / 1KB))
