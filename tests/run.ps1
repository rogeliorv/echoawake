$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
$output = Join-Path ([System.IO.Path]::GetTempPath()) ('echoawake-tests-' + [Guid]::NewGuid().ToString('N') + '.exe')
$source = Join-Path $PSScriptRoot '..\EchoAwake.cs'
$tests = Join-Path $PSScriptRoot 'EchoAwakeTests.cs'
& $compiler /nologo /optimize /target:exe /main:EchoAwakeTests /reference:System.Windows.Forms.dll /reference:System.Drawing.dll "/out:$output" $source (Join-Path $PSScriptRoot '..\BluetoothResync.cs') (Join-Path $PSScriptRoot '..\ResyncControl.cs') (Join-Path $PSScriptRoot '..\UserStorage.cs') $tests (Join-Path $PSScriptRoot 'SetupTests.cs') (Join-Path $PSScriptRoot '..\Setup.cs') (Join-Path $PSScriptRoot '..\AssemblyInfo.cs')
if ($LASTEXITCODE -ne 0) { throw 'Test build failed' }
& $output ([System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..')))
if ($LASTEXITCODE -ne 0) { throw 'Tests failed' }
