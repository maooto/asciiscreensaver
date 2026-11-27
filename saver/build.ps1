# Builds ClownfishSaver.scr with the C# compiler that ships with Windows (.NET Framework 4.x).
# The baked animation (data\wide.bin.gz, made by bake\bake.py) is embedded, so the .scr is a single file.
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (-not (Test-Path (Join-Path $here 'data\wide.bin.gz'))) { throw "Missing data\wide.bin.gz - run the bake step first (see README.md)." }
$out = Join-Path $here 'ClownfishSaver.scr'
& $csc /nologo /target:winexe /optimize+ /platform:anycpu "/out:$out" `
    "/resource:$here\data\wide.bin.gz,wide.bin.gz" `
    /r:System.Windows.Forms.dll /r:System.Drawing.dll "$here\ClownfishSaver.cs"
if ($LASTEXITCODE -ne 0) { throw "csc failed with exit code $LASTEXITCODE" }
Write-Host "Built $out"
