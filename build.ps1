param([switch]$Check)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$f = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$m = Join-Path $env:WINDIR 'System32\WinMetadata'
$csc = Join-Path $f 'csc.exe'
$facade = Get-ChildItem (Join-Path $env:WINDIR 'Microsoft.NET\assembly\GAC_MSIL\System.Runtime') -Filter System.Runtime.dll -Recurse | Select-Object -First 1 -ExpandProperty FullName
if (-not (Test-Path -LiteralPath $csc) -or -not $facade) { throw '64 位 .NET Framework 构建环境不可用。' }
$out = Join-Path $root 'dist'
New-Item -ItemType Directory -Path $out -Force | Out-Null
$exe = Join-Path $out 'PeripheralBatteryFloat.exe'
$src = Join-Path $root 'src\PeripheralBattery.cs'
$ico = Join-Path $root 'assets\Battery.ico'
& $csc /nologo /target:winexe /optimize+ "/out:$exe" "/win32icon:$ico" /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Management.dll /r:System.Xml.Linq.dll "/r:$m\Windows.Devices.winmd" "/r:$m\Windows.Foundation.winmd" "/r:$m\Windows.Storage.winmd" "/r:$f\System.Runtime.WindowsRuntime.dll" "/r:$facade" $src
if ($LASTEXITCODE -ne 0) { throw 'C# 编译失败。' }
if ($Check) {
    $p = Start-Process -FilePath $exe -ArgumentList '--check' -PassThru -WindowStyle Hidden
    if (-not $p.WaitForExit(30000)) { throw '自检超时。' }
    Get-Content -LiteralPath (Join-Path $out 'check-v2.txt')
    if ($p.ExitCode -ne 0) { throw '自检未通过。' }
}
Write-Output $exe
