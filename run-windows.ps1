# 编译并运行窗口离线检查。参数 windows 只跑重排窗口，不带则跑皮肤检查。
param([string]$mode = 'windows', [switch]$noBuild)
$p = $PSScriptRoot; $env:DOTNET_ROOT = 'E:\DACT\.tools\dotnet'; $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'; $env:DOTNET_NOLOGO = '1'
if (-not $noBuild) { $build = & E:\DACT\.tools\dotnet\dotnet.exe build "$p\preview\Preview.csproj" -c Release -v m 2>&1
if ($LASTEXITCODE -ne 0) { $build | Select-String 'error' | ForEach-Object { $_.Line -replace [regex]::Escape($p), '' } | Select-Object -Unique -First 30; exit 1 } }
# 不能在这里限制行数：Select-Object 取够后会把前面的检查程序直接停掉，后半段就没跑
& E:\DACT\.tools\dotnet\dotnet.exe "$p\preview\bin\Release\net10.0-windows\Preview.dll" D:\FFXIV\game\sqpack "$p\out" $(if ($mode -eq 'windows') { 'windows' }) 2>&1 | Tee-Object -FilePath "$p\out\run-$mode$env:ONLY.log" | Where-Object { $_ -notmatch '^已渲染' }
"exit $LASTEXITCODE"
