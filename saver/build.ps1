# Builds both screensavers with the C# compiler that ships with Windows (.NET Framework 4.x).
#   ClownfishSaver.scr  embeds the baked animation (data\wide.bin.gz, made by bake\bake.py).
#   MatrixSaver.scr     embeds the EB Garamond font (fonts\EBGaramond-Regular.ttf).
# Each .scr is a single file. Pass -Only Clownfish or -Only Matrix to build one of them.
param([ValidateSet('All', 'Clownfish', 'Matrix')][string]$Only = 'All')
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }

function Build-Saver([string]$name, [string[]]$resources) {
    $out = Join-Path $here "$name.scr"
    $cscArgs = @('/nologo', '/target:winexe', '/optimize+', '/platform:anycpu', "/out:$out")
    foreach ($r in $resources) { $cscArgs += "/resource:$here\$r,$(Split-Path -Leaf $r)" }
    $cscArgs += @('/r:System.Windows.Forms.dll', '/r:System.Drawing.dll', "$here\$name.cs")
    & $csc $cscArgs
    if ($LASTEXITCODE -ne 0) { throw "csc failed for $name with exit code $LASTEXITCODE" }
    Write-Host "Built $out"
}

if ($Only -in 'All', 'Clownfish') {
    if (-not (Test-Path (Join-Path $here 'data\wide.bin.gz'))) { throw "Missing data\wide.bin.gz - run the bake step first (see README.md)." }
    Build-Saver 'ClownfishSaver' @('data\wide.bin.gz')
}
if ($Only -in 'All', 'Matrix') {
    if (-not (Test-Path (Join-Path $here 'fonts\EBGaramond-Regular.ttf'))) { throw "Missing fonts\EBGaramond-Regular.ttf (see README.md)." }
    Build-Saver 'MatrixSaver' @('fonts\EBGaramond-Regular.ttf')
}
