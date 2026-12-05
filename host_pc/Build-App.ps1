param([string]$OutputFile=(Join-Path $PSScriptRoot 'build\MosaicConsole.exe'))
$ErrorActionPreference='Stop'
New-Item -ItemType Directory -Force -Path (Split-Path $OutputFile) | Out-Null
$sources=@(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'src') -Filter '*.cs' -File | ForEach-Object FullName)
& 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe' /nologo /warn:0 /codepage:65001 /optimize+ /platform:anycpu /target:winexe ('/out:'+$OutputFile) /reference:System.dll /reference:System.Core.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll /reference:System.Security.dll /reference:'C:\Windows\Microsoft.NET\assembly\GAC_MSIL\System.Speech\v4.0_4.0.0.0__31bf3856ad364e35\System.Speech.dll' @sources
if($LASTEXITCODE -ne 0){throw 'Build failed'}
Write-Output "HOST_BUILD_PASS $OutputFile"
