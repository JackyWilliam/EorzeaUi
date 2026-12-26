#!/usr/bin/env bash
# 编译后四组检查同时跑，约二十秒
cd "$(dirname "$0")"
export DOTNET_ROOT='E:\DACT\.tools\dotnet' DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
/e/DACT/.tools/dotnet/dotnet.exe build plugin/EorzeaUi.csproj -c Release -v m 2>&1 | grep -E "error|warn|Warn|Error" | sed -E 's/ \[C:.*//; s/^.*eorzea-ui.plugin.//' | sort -u | cut -c1-240
# 编译失败就停。接着跑只会测到上一次的编译结果，看着像通过了
errors="$(/e/DACT/.tools/dotnet/dotnet.exe build preview/Preview.csproj -c Release -v q 2>&1 | grep -E " error " | sed -E 's/ \[C:.*//' | sort -u | cut -c1-240 | head)"
[ -n "$errors" ] && { echo "测试编译失败，没有运行"; echo "$errors"; exit 1; }
T="$(mktemp -d)"
run() { /usr/bin/env ONLY="$2" powershell.exe -NoProfile -ExecutionPolicy Bypass -Command "[Console]::OutputEncoding=[Text.Encoding]::UTF8; & './run-windows.ps1' $1 -noBuild" > "$T/$3" 2>&1; }
run windows rest rest & run windows nav nav & run windows tools tools & run skin "" skin & wait
for k in nav tools rest skin; do echo "== $k: $(grep -E "^无异常|绘制无异常|Unhandled|画面上没有|超时|Exception|exit" "$T/$k" | cut -c1-300 | tr '\n' ' ')"; done
grep -hE "颜色还原|拦截前后不同|绘制列表|未找到入口" "$T"/* | cut -c1-200
[ -n "$1" ] && grep -hE "$1" "$T"/* | cut -c1-330
sha256sum plugin/bin/Release/EorzeaUi.dll
