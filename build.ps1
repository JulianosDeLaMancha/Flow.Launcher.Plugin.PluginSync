$ErrorActionPreference = 'Stop'
$name = 'Flow.Launcher.Plugin.PluginSync'
$localDotnet = "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe"
$dotnet = if (Test-Path $localDotnet) { $localDotnet } else { 'dotnet' }

& $dotnet test "$PSScriptRoot\$name.Tests"
if ($LASTEXITCODE) { exit $LASTEXITCODE }
& $dotnet build -c Release "$PSScriptRoot\$name"
if ($LASTEXITCODE) { exit $LASTEXITCODE }

New-Item -ItemType Directory -Force "$PSScriptRoot\dist" | Out-Null
Compress-Archive -Force "$PSScriptRoot\$name\bin\Release\*" "$PSScriptRoot\dist\$name.zip"
