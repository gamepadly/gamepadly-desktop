# Run after a Release build and build-installer.ps1 -SkipInstaller.
param(
    [switch]$AllowMissingDriver,
    [string]$DiagnosticsPath
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$tfm = 'net10.0-windows10.0.22621.0'
$cli = "$root/src/Gamepadly.Desktop.Cli/bin/Release/$tfm/gamepadly-desktop-cli.exe"
foreach ($command in '--help', 'doctor') {
    $result = & $cli $command
    if ($LASTEXITCODE -eq 0) { continue }
    # Hosted runners do not ship the optional driver. Doctor reports this with exit code 1.
    if ($AllowMissingDriver -and $command -eq 'doctor' -and $LASTEXITCODE -eq 1 -and
        ($result -match '^usbip-win2 CLI: NOT FOUND') -and ($result -match '^Bluetooth LE adapter:')) {
        Write-Host 'Doctor completed without the optional USB/IP driver.'
        continue
    }
    throw "CLI $command failed ($LASTEXITCODE)"
}

# Run the portable copy with no adjacent DLLs or unpacked XAML.
$tmp = [IO.Directory]::CreateTempSubdirectory('desktop-smoke-')
try {
    $portable = Join-Path $tmp.FullName 'GamepadlyDesktop.exe'
    Copy-Item -LiteralPath "$root/publish/GamepadlyDesktop.exe" -Destination $portable
    $app = "$root/src/Gamepadly.Desktop.App/bin/Release/$tfm/GamepadlyDesktop.exe"
    # Settings renders the home window before navigation but hides its subtitle.
    # This primes WPF text rendering without capturing the cold Consolas ampersand.
    # Keep the settings image in the same full-file comparison as every other frame.
    $cases = [ordered]@{
        settings = @('--view','settings','--demo-time','1.0')
        second = @('--demo-model','jc2','--demo-mode','ble','--demo-time','1.8')
        main = @('--demo-time','1.0')
        first = @('--demo-model','jc2','--demo-mode','ble','--demo-time','0.1')
    }
    $cases['second-repeat'] = $cases.second
    $packages = [ordered]@{ build = $app; portable = $portable }
    $project = [xml](Get-Content -Raw "$root/src/Gamepadly.Desktop.App/Gamepadly.Desktop.App.csproj")
    $expectedVersion = $project.SelectSingleNode('/Project/PropertyGroup/Version').InnerText.Trim()
    foreach ($package in $packages.Keys) {
        $vi = (Get-Item -LiteralPath $packages[$package]).VersionInfo
        if ($vi.ProductName -cne 'Gamepadly Desktop' -or
            $vi.CompanyName -cne 'Gamepadly' -or
            $vi.ProductVersion -cne $expectedVersion -or
            $vi.FileVersionRaw.ToString(3) -cne $expectedVersion) {
            throw "Unexpected PE metadata for ${package}: ProductName='$($vi.ProductName)', CompanyName='$($vi.CompanyName)', ProductVersion='$($vi.ProductVersion)', FileVersion='$($vi.FileVersion)'"
        }
    }
    $hashes = @{}
    foreach ($package in $packages.Keys) {
        $exe = $packages[$package]
        foreach ($case in $cases.Keys) {
            $flags = $cases[$case]
            $id = "$package-$case"
            $path = Join-Path $tmp.FullName "$id.png"
            & $exe --screenshot $path @flags | Out-Host
            if ($LASTEXITCODE -or !(Test-Path -LiteralPath $path)) { throw "Render failed for $id ($LASTEXITCODE)" }
            $image = [Drawing.Image]::FromFile($path)
            try {
                $hashes[$id] = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
                Write-Host "$id $($image.Width)x$($image.Height) $($hashes[$id])"
                if ($image.Width -lt 100 -or $image.Height -lt 100) { throw "Invalid screenshot for $id" }
            } finally { $image.Dispose() }
        }
    }

    foreach ($package in $packages.Keys) {
        if ($hashes["$package-second"] -ne $hashes["$package-second-repeat"]) {
            throw "Inconsistent Joy-Con 2 frame across $package launches at 1.8s"
        }
        if ($hashes["$package-first"] -eq $hashes["$package-second"]) {
            throw "Pairing animation is static in $package"
        }
    }
    foreach ($case in $cases.Keys) {
        if ($hashes["build-$case"] -ne $hashes["portable-$case"]) {
            throw "Portable rendering mismatch for $case"
        }
    }
} catch {
    if ($DiagnosticsPath) {
        [IO.Directory]::CreateDirectory($DiagnosticsPath) | Out-Null
        foreach ($file in $tmp.GetFiles('*.png')) {
            Copy-Item -LiteralPath $file.FullName -Destination $DiagnosticsPath
        }
    }
    throw
} finally {
    foreach ($file in $tmp.GetFiles()) { $file.Delete() }
    $tmp.Delete()
}
