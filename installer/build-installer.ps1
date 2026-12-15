param(
    [string]$Version = "0.5.0",
    [switch]$Dev,
    [switch]$SkipInstaller,
    [switch]$RequireInstaller,
    [switch]$IncludeLegacyNames
)

$ErrorActionPreference = "Stop"

$Root = Split-Path -Parent $PSScriptRoot
$PublishDir = if ($Dev) { Join-Path $Root "publish\win-x64-dev" } else { Join-Path $Root "publish\win-x64" }
$OutDir = Join-Path $Root "publish"
$CacheDir = Join-Path $PSScriptRoot ".cache"

$UsbipVersion = "0.9.8.1"
$UsbipUrl = "https://github.com/vadimgrn/usbip-win2/releases/download/v.$UsbipVersion/USBip-$UsbipVersion-x64.exe"
$UsbipSha256 = "38CAD6D4432B52D5BB9409D9AD03B72FDFFC4ADA4CD3A48FBECA1A2752A8518A"
$UsbipFile = Join-Path $CacheDir "USBip-$UsbipVersion-x64.exe"

$ChannelLabel = if ($Dev) { "v$Version-dev" } else { "v$Version" }
$TargetBinaryName = if ($Dev) { "GamepadlyDesktop-dev.exe" } else { "GamepadlyDesktop.exe" }

Write-Host "[1/3] Publishing self-contained single-file $TargetBinaryName ($ChannelLabel)..." -ForegroundColor Cyan
$PublishArgs = @(
    "publish", (Join-Path $Root "src\Gamepadly.Desktop.App\Gamepadly.Desktop.App.csproj"),
    "-c", "Release",
    "-r", "win-x64",
    "--self-contained", "true",
    "-p:PublishSingleFile=true",
    "-p:IncludeNativeLibrariesForSelfExtract=true",
    "-p:EnableCompressionInSingleFile=true",
    "-p:DebugType=none",
    "-p:Version=$Version",
    "-o", $PublishDir
)
if ($Dev) {
    $PublishArgs += "-p:GamepadlyDevBuild=true"
}
& dotnet @PublishArgs

if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed." }

$PortableExe = Join-Path $OutDir $TargetBinaryName
Copy-Item (Join-Path $PublishDir "GamepadlyDesktop.exe") $PortableExe -Force
Write-Host "  -> Portable binary: $PortableExe" -ForegroundColor Green

if ($Dev) {
    Write-Host "Dev build complete (relocation & installer skipped by default)." -ForegroundColor Cyan
    exit 0
}

if ($IncludeLegacyNames) {
    $LegacyPortableExe = Join-Path $OutDir "GamepadlyDesktop-v$Version-win-x64.exe"
    Copy-Item $PortableExe $LegacyPortableExe -Force
    Write-Host "  -> Legacy compatibility alias: $LegacyPortableExe" -ForegroundColor DarkCyan
}

if ($SkipInstaller) {
    exit 0
}

Write-Host "[2/3] Ensuring official usbip-win2 v$UsbipVersion installer (SHA-256 verified)..." -ForegroundColor Cyan
New-Item -ItemType Directory -Force -Path $CacheDir | Out-Null
if (-not (Test-Path $UsbipFile)) {
    Invoke-WebRequest -Uri $UsbipUrl -OutFile $UsbipFile
}

$actualHash = (Get-FileHash -Path $UsbipFile -Algorithm SHA256).Hash.ToUpperInvariant()
if ($actualHash -ne $UsbipSha256) {
    Remove-Item $UsbipFile -Force -ErrorAction SilentlyContinue
    throw "usbip-win2 SHA-256 mismatch! Expected $UsbipSha256, got $actualHash"
}
Write-Host "  -> Verified SHA-256: $actualHash" -ForegroundColor Green

Write-Host "[3/3] Compiling offline unified Inno Setup installer..." -ForegroundColor Cyan
$IsccCandidates = @(
    (Get-Command iscc -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source -ErrorAction SilentlyContinue),
    "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
    "C:\Program Files\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
) | Where-Object { $_ -and (Test-Path $_) }

$Iscc = $IsccCandidates | Select-Object -First 1
if (-not $Iscc) {
    if ($RequireInstaller) {
        throw "Inno Setup 6 (ISCC.exe) not found, and -RequireInstaller was specified."
    }
    Write-Warning "Inno Setup 6 (ISCC.exe) not found. Install via 'winget install JRSoftware.InnoSetup' to build the Setup EXE."
    Write-Host "Portable EXE is already ready at: $PortableExe" -ForegroundColor Yellow
    exit 0
}

$IsccDir = Split-Path -Parent $Iscc
$IsccLangDir = Join-Path $IsccDir "Languages"
$OptionalLangs = @{
    "HasChineseSimplified"  = "ChineseSimplified.isl"
    "HasChineseTraditional" = "ChineseTraditional.isl"
    "HasJapanese"           = "Japanese.isl"
    "HasKorean"             = "Korean.isl"
    "HasSpanish"            = "Spanish.isl"
    "HasBrazilianPortuguese" = "BrazilianPortuguese.isl"
    "HasGerman"             = "German.isl"
    "HasFrench"             = "French.isl"
    "HasRussian"            = "Russian.isl"
}

$IsccArgs = @(
    "/DAppVersion=$Version",
    "/DPublishDir=$PublishDir",
    "/DOutputDir=$OutDir",
    "/DUsbipInstallerPath=$UsbipFile"
)
foreach ($entry in $OptionalLangs.GetEnumerator()) {
    if (Test-Path (Join-Path $IsccLangDir $entry.Value)) {
        $IsccArgs += "/D$($entry.Key)=1"
    }
}
$IsccArgs += (Join-Path $PSScriptRoot "GamepadlyDesktop.iss")

& $Iscc @IsccArgs

if ($LASTEXITCODE -ne 0) { throw "Inno Setup compilation failed." }

$SetupExe = Join-Path $OutDir "GamepadlyDesktop-Setup.exe"
if ($IncludeLegacyNames -and (Test-Path $SetupExe)) {
    $LegacySetupExe = Join-Path $OutDir "GamepadlyDesktop-Setup-v$Version-x64.exe"
    Copy-Item $SetupExe $LegacySetupExe -Force
    Write-Host "  -> Legacy compatibility alias: $LegacySetupExe" -ForegroundColor DarkCyan
}

Write-Host "Done! Artifacts written to $OutDir" -ForegroundColor Green
