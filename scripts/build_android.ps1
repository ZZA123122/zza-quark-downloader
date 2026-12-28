# 一键使用本机 Android SDK 离线编译并签名 Android APK（无需 Gradle 联网）
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$app = Join-Path $root 'android-app'
$build = Join-Path $app 'build'
$outDir = Join-Path $root 'release\android'

$sdk = if ($env:ANDROID_HOME) { $env:ANDROID_HOME } elseif ($env:ANDROID_SDK_ROOT) { $env:ANDROID_SDK_ROOT } else { "$env:LOCALAPPDATA\Android\Sdk" }
$bt = Get-ChildItem "$sdk\build-tools" | Sort-Object Name -Descending | Select-Object -First 1 -ExpandProperty FullName
$plat = Get-ChildItem "$sdk\platforms" | Sort-Object Name -Descending | Select-Object -First 1 -ExpandProperty FullName
$androidJar = Join-Path $plat 'android.jar'

if (-not (Test-Path $androidJar)) { throw "未找到 Android SDK platform，请先配置 ANDROID_HOME" }

New-Item -ItemType Directory -Force -Path "$build\res", "$build\gen", "$build\classes", "$build\dex", $outDir | Out-Null

& "$bt\aapt2.exe" compile --dir "$app\res" -o "$build\res\resources.zip"
& "$bt\aapt2.exe" link -I $androidJar --manifest "$app\AndroidManifest.xml" `
  -R "$build\res\resources.zip" --java "$build\gen" -o "$build\unaligned.apk" --auto-add-overlay

$javaFiles = @(Get-ChildItem "$app\src" -Recurse -Filter "*.java" | Select-Object -ExpandProperty FullName)
$javaFiles += @(Get-ChildItem "$build\gen" -Recurse -Filter "*.java" | Select-Object -ExpandProperty FullName)
& javac --release 11 -encoding UTF-8 -cp $androidJar -d "$build\classes" $javaFiles

$classFiles = @(Get-ChildItem "$build\classes" -Recurse -Filter "*.class" | Select-Object -ExpandProperty FullName)
& "$bt\d8.bat" --min-api 24 --lib $androidJar --output "$build\dex" $classFiles

python -c "import zipfile; z=zipfile.ZipFile(r'$build\unaligned.apk','a',zipfile.ZIP_DEFLATED); z.write(r'$build\dex\classes.dex','classes.dex'); z.close()"
& "$bt\zipalign.exe" -f -p 4 "$build\unaligned.apk" "$build\aligned.apk"

$ks = Join-Path $app 'release.keystore'
if (-not (Test-Path $ks)) {
  & keytool -genkeypair -v -keystore $ks -storepass zza123122 -keypass zza123122 -alias zza `
    -keyalg RSA -keysize 2048 -validity 10000 -dname "CN=zza, OU=Dev, O=QuarkDownloader, L=CN, S=CN, C=CN"
}
$finalApk = Join-Path $outDir 'ZZA夸克下载器.apk'
& "$bt\apksigner.bat" sign --ks $ks --ks-key-alias zza --ks-pass pass:zza123122 --key-pass pass:zza123122 --out $finalApk "$build\aligned.apk"
& "$bt\apksigner.bat" verify $finalApk

Write-Host "Build OK: $finalApk" -ForegroundColor Green

