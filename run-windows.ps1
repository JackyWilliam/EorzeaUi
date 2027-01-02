# 编译并运行窗口离线检查。-theme 是游戏界面主题的编号（0 到 7，默认 1 浅色），其他主题的结果放在 out 下的 theme-编号。参数 windows 只跑重排窗口，不带则跑皮肤检查。-edition Global 对着国际服卫月跑，结果放在 out/Global。
param([string]$mode = 'windows', [switch]$noBuild, [ValidateSet('CN', 'Global')][string]$edition = 'CN', [ValidateRange(0, 7)][int]$theme = 1)
$p = $PSScriptRoot; $out = if ($edition -eq 'CN') { "$p\out" } else { "$p\out\$edition" }
if ($theme -ne 1) { $out = "$out\theme-$theme" }; $env:THEME = $theme; $null = New-Item -ItemType Directory -Force $out
$game = if ($edition -eq 'CN') { 'D:\FFXIV\game\sqpack' } else { 'D:\SteamLibrary\steamapps\common\FINAL FANTASY XIV Online\game\sqpack' }
$env:DOTNET_ROOT = 'E:\DACT\.tools\dotnet'; $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'; $env:DOTNET_NOLOGO = '1'
if (-not $noBuild) { $build = & E:\DACT\.tools\dotnet\dotnet.exe build "$p\preview\Preview.csproj" -c Release -p:Edition=$edition -v m 2>&1
if ($LASTEXITCODE -ne 0) { $build | Select-String 'error' | ForEach-Object { $_.Line -replace [regex]::Escape($p), '' } | Select-Object -Unique -First 30; exit 1 } }
# 不能在这里限制行数：Select-Object 取够后会把前面的检查程序直接停掉，后半段就没跑
& E:\DACT\.tools\dotnet\dotnet.exe "$p\preview\bin\Release\$edition\net10.0-windows\Preview.dll" $game $out $(if ($mode -eq 'windows') { 'windows' }) 2>&1 | Tee-Object -FilePath "$out\run-$mode$env:ONLY$env:LANG_CODE.log" | Where-Object { $_ -notmatch '^已渲染' }
"exit $LASTEXITCODE"
