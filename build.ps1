$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$wpfDir = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF'

if (-not (Test-Path $csc)) {
    throw "csc.exe not found at $csc"
}

$outExe = Join-Path $root 'VB_CCTV_Downloader.exe'
$sources = Get-ChildItem -Path (Join-Path $root 'src') -Filter '*.cs' | Select-Object -ExpandProperty FullName

$refs = @(
    'System.dll',
    'System.Core.dll',
    'System.Data.dll',
    'System.Drawing.dll',
    'System.Windows.Forms.dll',
    'System.Web.Extensions.dll',
    'System.Xml.dll',
    (Join-Path $wpfDir 'UIAutomationClient.dll'),
    (Join-Path $wpfDir 'UIAutomationTypes.dll'),
    (Join-Path $wpfDir 'WindowsBase.dll')
)

$args = @(
    '/nologo',
    '/target:winexe',
    '/platform:anycpu',
    '/optimize+',
    "/out:$outExe"
)
foreach ($r in $refs) { $args += "/r:$r" }
$args += $sources

Write-Host "Compiling $($sources.Count) C# source files -> $outExe ..."
& $csc @args
if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE"
}

Write-Host "Build succeeded: $outExe"
