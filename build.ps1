# PeakScope build 鈥?uses only the in-box .NET Framework 4.x C# compiler (no SDK needed).
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$src  = Join-Path $root 'src'
$bin  = Join-Path $root 'bin'
$csc  = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { throw "csc.exe not found at $csc (requires .NET Framework 4.x)" }

if (-not (Test-Path $bin)) { New-Item -ItemType Directory -Path $bin | Out-Null }

$files = @(Get-ChildItem -Path $src -Filter '*.cs' | ForEach-Object { $_.FullName })
if ($files.Count -eq 0) { throw 'no source files found' }

$outExe = Join-Path $bin 'PeakScope.exe'
$cscArgs = @(
    '/nologo'
    '/target:winexe'
    '/platform:x64'
    '/optimize+'
    '/unsafe+'
    '/warn:4'
    '/noconfig'
    ('/out:' + $outExe)
    ('/win32manifest:' + (Join-Path $root 'manifest.xml'))
    ('/win32icon:' + (Join-Path $root 'app.ico'))
    '/reference:System.dll'
    '/reference:System.Core.dll'
    '/reference:System.Drawing.dll'
    '/reference:System.Windows.Forms.dll'
    '/reference:System.Runtime.Serialization.dll'
    '/reference:System.Xml.dll'
    '/reference:System.Management.dll'
)
$cscArgs += $files

& $csc $cscArgs
if ($LASTEXITCODE -ne 0) { throw "compile failed (exit $LASTEXITCODE)" }
$size = [math]::Round((Get-Item $outExe).Length / 1kb, 1)
Write-Host "OK  $outExe  ($size KB)"

