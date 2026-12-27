$ErrorActionPreference = "Stop"

$source = Join-Path $PSScriptRoot "BtRemoteChineseHelper.cs"
$output = Join-Path $PSScriptRoot "BtRemoteChineseHelper.exe"
$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"

if (-not (Test-Path -LiteralPath $csc)) {
    throw "C# compiler not found at $csc"
}

& $csc /nologo /optimize+ /target:winexe /platform:anycpu /r:System.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll "/out:$output" $source
if ($LASTEXITCODE -ne 0) {
    throw "Helper compilation failed with exit code $LASTEXITCODE"
}

Write-Host "Built $output"
