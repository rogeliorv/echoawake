param([string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
if (-not (Test-Path -LiteralPath $compiler)) { throw 'The Windows .NET Framework C# compiler was not found.' }
$versionText = [System.IO.File]::ReadAllText((Join-Path $PSScriptRoot 'AssemblyInfo.cs'))
$version = [regex]::Match($versionText, 'Version = "([0-9.]+)"').Groups[1].Value
if (-not $version) { throw 'Release version was not found.' }
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $PSScriptRoot "dist\$version" }
$OutputDirectory = [System.IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$buildDirectory = Join-Path $OutputDirectory ('build-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $buildDirectory | Out-Null
$application = Join-Path $buildDirectory 'EchoAwake.exe'
$installer = Join-Path $buildDirectory 'EchoAwake-Setup.exe'
$source = Join-Path $PSScriptRoot 'EchoAwake.cs'
$setup = Join-Path $PSScriptRoot 'Setup.cs'
$metadata = Join-Path $PSScriptRoot 'AssemblyInfo.cs'
$manifest = Join-Path $PSScriptRoot 'app.manifest'
$license = Join-Path $PSScriptRoot 'LICENSE'
& $compiler /nologo /optimize /platform:anycpu /target:winexe /main:EchoAwake "/win32manifest:$manifest" "/out:$application" $source (Join-Path $PSScriptRoot 'BluetoothResync.cs') (Join-Path $PSScriptRoot 'ResyncControl.cs') (Join-Path $PSScriptRoot 'UserStorage.cs') $metadata
if ($LASTEXITCODE -ne 0) { throw 'Application build failed.' }
& $compiler /nologo /optimize /platform:anycpu /target:winexe /main:EchoAwakeSetup /reference:System.Windows.Forms.dll /reference:System.Drawing.dll "/win32manifest:$manifest" "/resource:$application,Application" "/resource:$license,License" "/out:$installer" $source $setup (Join-Path $PSScriptRoot 'BluetoothResync.cs') (Join-Path $PSScriptRoot 'ResyncControl.cs') (Join-Path $PSScriptRoot 'UserStorage.cs') $metadata
if ($LASTEXITCODE -ne 0) { throw 'Installer build failed.' }
$assembly = [System.Reflection.AssemblyName]::GetAssemblyName($installer)
if ($assembly.ProcessorArchitecture -ne 'MSIL') { throw 'Installer is not AnyCPU.' }
$hash = (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash.ToLowerInvariant()
[System.IO.File]::WriteAllText((Join-Path $buildDirectory 'SHA256SUMS.txt'), "$hash  EchoAwake-Setup.exe`n", (New-Object System.Text.UTF8Encoding($false)))
$previous = @('EchoAwake.exe', 'EchoAwake-Setup.exe', 'SHA256SUMS.txt') | Where-Object { Test-Path -LiteralPath (Join-Path $OutputDirectory $_) }
if ($previous) {
    $archive = Join-Path $OutputDirectory ('archive\' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $archive | Out-Null
    foreach ($name in $previous) { Move-Item -LiteralPath (Join-Path $OutputDirectory $name) -Destination (Join-Path $archive $name) }
}
foreach ($name in @('EchoAwake.exe', 'EchoAwake-Setup.exe', 'SHA256SUMS.txt')) {
    Move-Item -LiteralPath (Join-Path $buildDirectory $name) -Destination (Join-Path $OutputDirectory $name)
}
$installer = Join-Path $OutputDirectory 'EchoAwake-Setup.exe'
Write-Output "Built EchoAwake $version (AnyCPU): $installer"
Write-Output "SHA256: $hash"
