[CmdletBinding()]
param([string]$OutputRoot=(Join-Path $PSScriptRoot '..\artifacts'))
$ErrorActionPreference='Stop'
$taskRoot=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$taskOutput=[IO.Path]::GetFullPath($OutputRoot)
$taskStamp=Get-Date -Format 'yyyyMMdd-HHmmss'
$taskWork=Join-Path $taskOutput "single-file-build-$taskStamp"
$taskPayload=Join-Path $taskWork 'payload'
$taskZip=Join-Path $taskWork 'payload.zip'
$taskLauncher=Join-Path $taskWork 'launcher'
New-Item -ItemType Directory -Path $taskPayload,$taskLauncher -Force | Out-Null
& dotnet publish (Join-Path $taskRoot 'src/CodeReviewer.Web/CodeReviewer.Web.csproj') -c Release -r win-x64 --self-contained true -o $taskPayload
if($LASTEXITCODE -ne 0){throw 'ساخت وب‌اپ ویندوزی ناموفق بود.'}
if(Test-Path (Join-Path $taskPayload 'appsettings.Development.json')){throw 'تنظیمات Development نباید در بسته باشد.'}
Compress-Archive -Path (Join-Path $taskPayload '*') -DestinationPath $taskZip
& dotnet publish (Join-Path $taskRoot 'tools/CodeReviewer.WindowsLauncher/CodeReviewer.WindowsLauncher.csproj') -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=embedded -p:DebugSymbols=false "-p:PayloadZip=$taskZip" -o $taskLauncher
if($LASTEXITCODE -ne 0){throw 'ساخت launcher تک‌فایل ناموفق بود.'}
$taskFiles=@(Get-ChildItem -LiteralPath $taskLauncher -File)
if($taskFiles.Count -ne 1 -or $taskFiles[0].Name -ne 'CodeReviewer.WindowsLauncher.exe'){throw 'خروجی نهایی دقیقاً یک EXE نیست.'}
$taskFinal=Join-Path $taskOutput "CodeReviewer-Windows-x64-$taskStamp.exe"
Copy-Item -LiteralPath $taskFiles[0].FullName -Destination $taskFinal
Get-FileHash -LiteralPath $taskFinal -Algorithm SHA256 | Format-List
Write-Output "Windows single-file package: $taskFinal"
