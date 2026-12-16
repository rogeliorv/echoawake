$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
$output = Join-Path ([System.IO.Path]::GetTempPath()) ('echoawake-tests-' + [Guid]::NewGuid().ToString('N') + '.exe')
$source = Join-Path $PSScriptRoot '..\EchoAwake.cs'
$tests = Join-Path $PSScriptRoot 'EchoAwakeTests.cs'
& $compiler /nologo /optimize /target:exe /main:EchoAwakeTests "/out:$output" $source $tests
if ($LASTEXITCODE -ne 0) { throw 'Test build failed' }
& $output
if ($LASTEXITCODE -ne 0) { throw 'Tests failed' }
