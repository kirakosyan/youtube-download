param([switch]$Quick)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$target = Join-Path $root 'artifacts\windows-ui'
$env:STREAMNEST_UI_OUTPUT = (New-Item -Path $target -ItemType Directory -Force).FullName
$env:STREAMNEST_UI_QUICK = if ($Quick) { '1' } else { '0' }
$log = Join-Path $target 'run.log'
Set-Content -LiteralPath $log -Value 'Windows UI qualification'
dotnet build (Join-Path $root 'src\StreamNest.App') -c Release -p:StreamNestUiTests=true -p:WindowsPackageType=None -v:q
if ($LASTEXITCODE) { throw 'Windows UI build failed.' }
$exe = Join-Path $root 'src\StreamNest.App\bin\Release\net10.0-windows10.0.19041.0\win-x64\StreamNest.App.exe'
$process = Start-Process -FilePath $exe -WindowStyle Hidden -PassThru
if (!$process.WaitForExit(240000)) { throw 'UI test timed out.' }
Get-Content -LiteralPath $log
if ($process.ExitCode -ne 0 -or (Get-Content -LiteralPath $log -Tail 1) -ne 'PASS') { throw "Windows UI failed ($($process.ExitCode))" }
