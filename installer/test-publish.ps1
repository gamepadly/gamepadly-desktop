# Run after a Release build and build-installer.ps1 -SkipInstaller.
param([switch]$AllowMissingDriver)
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
    $cases = @{
        main = @('--demo-time','1.0')
        settings = @('--view','settings','--demo-time','1.0')
        first = @('--demo-model','jc2','--demo-mode','ble','--demo-time','0.1')
        second = @('--demo-model','jc2','--demo-mode','ble','--demo-time','1.8')
    }
    $baseline = @{}
    foreach ($exe in $app, $portable) {
        foreach ($case in $cases.Keys) {
            $flags = $cases[$case]
            $path = Join-Path $tmp.FullName "$case-$([guid]::NewGuid()).png"
            & $exe --screenshot $path @flags | Out-Host
            if ($LASTEXITCODE -or !(Test-Path -LiteralPath $path)) { throw "Render failed for $case ($LASTEXITCODE)" }
            $image = [Drawing.Image]::FromFile($path)
            try {
                if ($image.Width -lt 100 -or $image.Height -lt 100) { throw "Invalid screenshot for $case" }
            } finally { $image.Dispose() }
            $hash = (Get-FileHash -LiteralPath $path).Hash
            if ($exe -eq $app) { $baseline[$case] = $hash }
            elseif ($baseline[$case] -ne $hash) { throw "Portable rendering mismatch for $case" }
            Write-Host "$case $hash"
        }
        if ($baseline.first -eq $baseline.second) { throw 'Pairing animation is static' }
    }
} finally {
    foreach ($file in $tmp.GetFiles()) { $file.Delete() }
    $tmp.Delete()
}
