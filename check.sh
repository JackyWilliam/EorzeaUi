#!/usr/bin/env bash
# 国服、国际服两份各跑六组检查，再用两边卫月的加载器各加载一次安装包，全部同时进行；然后换各种语言把每个窗口走一遍。参数一是要额外显示的行（正则），参数二可只跑一边（CN 或 Global）
cd "$(dirname "$0")"
export DOTNET_ROOT='E:\DACT\.tools\dotnet' DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
D=/e/DACT/.tools/dotnet/dotnet.exe; editions="${2:-CN Global}"; T="$(mktemp -d)"
$D build loader/EorzeaUi.csproj -c Release -v m 2>&1 | grep -E "error|warn|Warn|Error" | sed -E 's/ \[C:.*//; s/^.*eorzea-ui.//' | sort -u | cut -c1-240
/c/ProgramData/anaconda3/python.exe -X utf8 preview/lang.py || exit 1
# 还原包的结果两边共用一份，要先做完，两边才能同时编译
$D restore preview/Preview.csproj -v q
for e in $editions; do $D build preview/Preview.csproj -c Release --no-restore -p:Edition=$e -v q 2>&1 | grep -E " error " | sed -E 's/ \[C:.*//' | sort -u | cut -c1-240 | head > "$T/build-$e" & done; wait
# 编译失败就停。接着跑只会测到上一次的编译结果，看着像通过了
[ -n "$(cat "$T"/build-*)" ] && { echo "测试编译失败，没有运行"; cat "$T"/build-*; exit 1; }
run() { /usr/bin/env ONLY="$2" LANG_CODE="$5" powershell.exe -NoProfile -ExecutionPolicy Bypass -Command "[Console]::OutputEncoding=[Text.Encoding]::UTF8; & './run-windows.ps1' $1 -noBuild -edition $3 -theme ${6:-1}" > "$T/$3-$4" 2>&1; }
package() { mkdir -p "out/$1"; $D "preview/bin/Release/$1/net10.0-windows/Preview.dll" package loader/bin/Release/EorzeaUi/latest.zip "out/$1" > "$T/$1-package" 2>&1; }
for e in $editions; do package $e & run windows rest $e rest & run windows nav $e nav & run windows tools $e tools & run windows freeze $e freeze & run windows theme $e theme & run skin "" $e skin & done; wait
# 国服卫月只有中文和英文。语言分在第二批跑，两批挤在一起内存占得太多
spoken() { [ "$1" = CN ] && echo zh en || echo zh en ja ko tw de fr es it no ru; }
for e in $editions; do for c in $(spoken $e); do run windows words $e words-$c $c & done; done; wait
# 国服的设置窗口用的是卫月自己的，换画法以后每一页、每个开关都要走一遍。国际服的是我们重排的，rest 那组已经走过
hosted() { [ "$1" != CN ] || run windows settings "$1" "$2" zh "$3"; }
# 其他界面主题：每套把安装器和各种控件走一遍，再和浅色比有没有字看不清。一边一批，免得同时开太多
themes="0 2 3 4 5 6 7"
for e in $editions; do for t in $themes; do { run windows nav $e theme-$t-nav zh $t; run windows installer $e theme-$t-installer zh $t; hosted $e theme-$t-settings $t; } & done; wait; done
run windows installer CN light-installer zh & run windows installer Global light-installer zh & hosted CN light-settings 1 & wait
for e in $editions; do o=out; [ "$e" = CN ] || o="out/$e"; for t in $themes; do /c/ProgramData/anaconda3/python.exe -X utf8 preview/themes.py "$o" "$o/theme-$t" > "$T/$e-faint-$t" 2>&1 & done; done; wait
for e in $editions; do
  echo "==== $e"
  for k in nav tools rest freeze theme skin; do echo "== $k: $(grep -E "^无异常|绘制无异常|Unhandled|画面上没有|超时|卡死: |画面在等|Exception|exit" "$T/$e-$k" | cut -c1-300 | tr '\n' ' ')"; done
  for c in $(spoken $e); do echo "== $c: $(grep -E "^无异常|绘制无异常|Unhandled|画面上没有|搜不到|超时，窗口|相叠|切掉 .* 处|界面断言 [^0]" "$T/$e-words-$c" | cut -c1-200 | tr '\n' ' ')"; done
  for t in $themes; do for k in nav installer $([ "$e" = CN ] && echo settings); do echo "== 主题 $t $k: $(grep -E "^无异常|Unhandled|超时|卡死: |exit" "$T/$e-theme-$t-$k" | cut -c1-200 | tr '\n' ' ')"; done; head -1 "$T/$e-faint-$t"; done
  grep -hE "=False（应为 True）|=True（应为 False）" "$T/$e-theme" "$T/$e-nav" "$T/$e-rest" "$T/$e-tools" "$T/$e"-theme-*-nav $(ls "$T/$e"-*-settings 2> /dev/null)
  grep -hE "颜色还原|拦截前后不同|界面断言|绘制列表|未找到入口" "$T/$e"-* | cut -c1-200
  grep -hE "自动选了|逐个方法|读得出|安装包|Unhandled|  缺 " "$T/$e-package" | cut -c1-260
  [ -n "$1" ] && grep -hE "$1" "$T/$e"-* | cut -c1-330
done
sha256sum loader/bin/Release/EorzeaUi/latest.zip
