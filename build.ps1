param(
    [switch]$SkipAndroid,
    [switch]$SkipWindows
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$dist = Join-Path $root 'dist'
$androidHome = if ($env:ANDROID_HOME) {
    $env:ANDROID_HOME
} else {
    Join-Path $env:LOCALAPPDATA 'Android\Sdk'
}

if (-not $SkipAndroid) {
    $env:ANDROID_HOME = $androidHome
    Push-Location (Join-Path $root 'android')
    try {
        & .\gradlew.bat assembleDebug
        if ($LASTEXITCODE -ne 0) { throw "Android 构建失败：$LASTEXITCODE" }
    } finally {
        Pop-Location
    }
}

if (-not $SkipWindows) {
    dotnet publish (Join-Path $root 'windows\EtHeadTrack\EtHeadTrack.csproj') `
        -c Release -r win-x64 --self-contained true `
        -p:PublishSingleFile=true `
        -p:EnableCompressionInSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:DebugType=None `
        -o (Join-Path $dist 'windows')
    if ($LASTEXITCODE -ne 0) { throw "Windows 构建失败：$LASTEXITCODE" }
}

New-Item -ItemType Directory -Path $dist -Force | Out-Null

if (-not $SkipAndroid) {
    Copy-Item (Join-Path $root 'android\app\build\outputs\apk\debug\app-debug.apk') `
        (Join-Path $dist 'EtHeadTrack.apk') -Force
    Copy-Item (Join-Path $root 'android\app\build\outputs\apk\debug\app-debug.apk') `
        (Join-Path $dist 'EtHeadTrack-1.2.0.apk') -Force
}

if (-not $SkipWindows) {
    Copy-Item (Join-Path $dist 'windows\EtHeadTrack.exe') `
        (Join-Path $dist 'EtHeadTrack.exe') -Force
    Copy-Item (Join-Path $dist 'windows\EtHeadTrack.exe') `
        (Join-Path $dist 'EtHeadTrack-1.2.0-WPF.exe') -Force
}

Write-Host "构建完成：$dist"
