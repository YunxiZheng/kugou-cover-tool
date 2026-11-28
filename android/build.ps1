<#
  Android 版构建脚本（不依赖 Gradle）
  依赖：JDK 17 + Android SDK 的 platforms;android-34 与 build-tools;34.0.0
  用法：先改下面两个路径，然后 powershell -ExecutionPolicy Bypass -File build.ps1
  产物：dist\kugou-cover.apk（已签名）
#>

$ErrorActionPreference = 'Stop'

# ============ 按需修改 ============
$JAVA_HOME = 'C:\Program Files\Eclipse Adoptium\jdk-17.0.19.10-hotspot'
$SDK       = 'C:\AndroidBuild\sdk'
# 自签名密钥：不存在会自动生成（正式发布请换成自己的密钥）
$KEYSTORE  = 'C:\AndroidBuild\kugou.keystore'
$KS_PASS   = 'kugou123'
$KS_ALIAS  = 'kugou'
# ==================================

$env:JAVA_HOME = $JAVA_HOME

$root  = Split-Path -Parent $MyInvocation.MyCommand.Path
$repo  = Split-Path -Parent $root
$BT    = Join-Path $SDK 'build-tools\34.0.0'
$AJAR  = Join-Path $SDK 'platforms\android-34\android.jar'
$OUT   = Join-Path $root 'out'
$GEN   = Join-Path $root 'gen'
$DIST  = Join-Path $repo 'dist'

$aapt2 = Join-Path $BT 'aapt2.exe'
$d8    = Join-Path $BT 'd8.bat'
$zip   = Join-Path $BT 'zipalign.exe'
$sign  = Join-Path $BT 'apksigner.bat'

foreach ($tool in @($aapt2, $d8, $zip, $sign, $AJAR)) {
  if (-not (Test-Path $tool)) {
    throw "缺少构建工具：$tool`n请先安装：sdkmanager `"platforms;android-34`" `"build-tools;34.0.0`""
  }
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
  $z, (Join-Path $OUT 'dex\classes.dex'), 'classes.dex',
  [System.IO.Compression.CompressionLevel]::Optimal) | Out-Null
$z.Dispose()

Write-Host '=== 6/7 zipalign ==='
& $zip -f -p 4 (Join-Path $OUT 'unaligned.apk') (Join-Path $OUT 'aligned.apk')
if ($LASTEXITCODE -ne 0) { throw 'zipalign 失败' }

Write-Host '=== 7/7 签名 ==='
if (-not (Test-Path $KEYSTORE)) {
  Write-Host '  生成自签名密钥（仅调试用）'
  & keytool -genkeypair -keystore $KEYSTORE -alias $KS_ALIAS -keyalg RSA -keysize 2048 `
    -validity 10950 -storepass $KS_PASS -keypass $KS_PASS `
    -dname "CN=Kugou Cover Tool, OU=Personal, O=Personal, L=CN, C=CN" 2>$null
}
$apk = Join-Path $DIST '酷狗封面.apk'
& $sign sign --ks $KEYSTORE --ks-pass "pass:$KS_PASS" --key-pass "pass:$KS_PASS" `
  --out $apk (Join-Path $OUT 'aligned.apk')
if ($LASTEXITCODE -ne 0) { throw '签名失败' }

& $sign verify $apk
if ($LASTEXITCODE -ne 0) { throw '签名校验失败' }

$item = Get-Item $apk
Write-Host ("构建完成：{0}  ({1:N1} KB)" -f $item.FullName, ($item.Length / 1KB))
