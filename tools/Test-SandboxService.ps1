[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$taskWorkspace=Split-Path -Parent $PSScriptRoot
$taskEnvironmentNames=@('Runner__Token','Runner__Urls','Runner__Presets__0__Id','Runner__Presets__0__ProjectPath','Runner__Presets__0__ConsoleContract','Runner__Presets__0__ConsoleAssemblyPath')
$taskOldEnvironment=@{}
foreach($taskName in $taskEnvironmentNames){$taskOldEnvironment[$taskName]=[Environment]::GetEnvironmentVariable($taskName,'Process')}
$taskProcess=$null
function Get-TaskHash([string]$Text){[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($Text))).ToLowerInvariant()}
try {
    $taskListener=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0);$taskListener.Start();$taskPort=$taskListener.LocalEndpoint.Port;$taskListener.Stop()
    $taskToken=[Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
    $env:Runner__Token=$taskToken;$env:Runner__Urls="http://127.0.0.1:$taskPort"
    $env:Runner__Presets__0__Id='fixture-contract';$env:Runner__Presets__0__ProjectPath='App.csproj'
    $env:Runner__Presets__0__ConsoleContract='true';$env:Runner__Presets__0__ConsoleAssemblyPath='bin/Debug/net10.0/App.dll'
    $taskProject=Join-Path $taskWorkspace 'src/CodeReviewer.SandboxRunner/CodeReviewer.SandboxRunner.csproj'
    $taskProcess=Start-Process -FilePath (Get-Command dotnet).Source -ArgumentList @('run','--project',$taskProject,'--no-build','--no-launch-profile') -WindowStyle Hidden -PassThru
    $taskHeaders=@{Authorization="Bearer $taskToken"}
    $taskCapabilities=$null
    for($taskAttempt=0;$taskAttempt -lt 60;$taskAttempt++) {
        if($taskProcess.HasExited){throw 'میزبان runner پیش از آماده‌شدن متوقف شد.'}
        try{$taskCapabilities=Invoke-RestMethod "$env:Runner__Urls/capabilities" -Headers $taskHeaders -TimeoutSec 2;break}catch{Start-Sleep -Milliseconds 250}
    }
    if(-not $taskCapabilities.available){throw 'قابلیت isolation یا image .NET 10 آماده نیست.'}
    $taskFiles=[ordered]@{'App.csproj'='<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework><OutputType>Exe</OutputType></PropertyGroup></Project>'; 'Program.cs'='return 0;'}
    $taskManifest=@(foreach($taskPath in @($taskFiles.Keys | Sort-Object -CaseSensitive)){[ordered]@{Path=$taskPath;ContentHash=(Get-TaskHash $taskFiles[$taskPath])}})
    $taskSnapshotHash=Get-TaskHash (ConvertTo-Json -InputObject $taskManifest -Compress -Depth 10)
    $taskRequest=@{ExecutionId=[guid]::NewGuid();RunId=[guid]::NewGuid();SnapshotSha=('a'*40);SnapshotHash=$taskSnapshotHash;PatchHash=('b'*64);PresetId='fixture-contract';Files=$taskFiles;Limits=@{TimeoutSeconds=120;MemoryMegabytes=512;WorkspaceMegabytes=128;MaxOutputBytes=4096;ProcessLimit=128}}
    $taskResult=Invoke-RestMethod "$env:Runner__Urls/execute" -Method Post -Headers $taskHeaders -ContentType 'application/json' -Body (ConvertTo-Json -InputObject $taskRequest -Compress -Depth 10) -TimeoutSec 150
    if($taskResult.state -ne 0 -or @($taskResult.stages).Count -ne 3){throw ('اجرای مستقل runner ناموفق بود: '+$taskResult.reason)}
    Write-Output 'Smoke سرویس مستقل با .NET 10، restore/build/test و احراز هویت موفق بود.'
    Write-Output ('Environment hash: '+$taskResult.environmentHash)
} finally {
    if($null -ne $taskProcess -and -not $taskProcess.HasExited){$taskProcess.Kill($true);$taskProcess.WaitForExit()}
    foreach($taskName in $taskEnvironmentNames){[Environment]::SetEnvironmentVariable($taskName,$taskOldEnvironment[$taskName],'Process')}
}
