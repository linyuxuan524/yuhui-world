$ErrorActionPreference = 'Stop'
$hostRoot = Split-Path $PSScriptRoot -Parent
$compiler = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$outputDirectory = Join-Path $env:TEMP ('MosaicProtocol-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $outputDirectory -Force | Out-Null
$output = Join-Path $outputDirectory 'ProtocolSelfTest.exe'
& $compiler /nologo /target:exe /optimize+ /codepage:65001 "/out:$output" `
    (Join-Path $hostRoot 'src\Protocol.cs') (Join-Path $hostRoot 'src\TriModelAgent.cs') `
    (Join-Path $hostRoot 'src\GridAi.cs') (Join-Path $hostRoot 'src\AppPaths.cs') (Join-Path $hostRoot 'src\InkTonePlan.cs') (Join-Path $hostRoot 'src\A2ParameterPlan.cs') `
    (Join-Path $PSScriptRoot 'ProtocolSelfTest.cs')
if ($LASTEXITCODE -ne 0) { throw 'Protocol self-test compilation failed.' }
& $output
if ($LASTEXITCODE -ne 0) { throw 'Protocol self-test failed.' }
