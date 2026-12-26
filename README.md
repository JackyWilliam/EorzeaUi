# FFUI

原名“艾欧泽亚界面”，内部名仍是 `EorzeaUi`。

卫月（Dalamud）插件：把卫月和其他插件的窗口换成 FF14 原版界面的样子，并重新排版卫月自带的窗口，另带一个快捷搜索。

只在国服 XIVLauncherCN、Dalamud API 15 上测过。ImGui 不是 1.88 时插件会拒绝启用，免得拦错函数让游戏崩溃。

## 安装

在卫月设置里加入 DACT 的库链，再到 `/xlplugins` 搜索 **FFUI**：

```text
https://raw.githubusercontent.com/JackyWilliam/DalamudActCompatRepo/main/pluginmaster.json
```

不装 DACT 也能用。

## 功能

- **皮肤**：窗口、按钮、进度条、下拉栏、标签页、复选框、滑条和菜单，都用本机游戏里的界面贴图画。贴图在运行时读取，不随插件分发，也不在这个仓库里。
- **文字自动换深浅**：按每段字下面实际的颜色判断，底太深换浅字，底太浅换深字；看得清的、带描边的和压在图片上的不动。
- **重排的窗口**：插件安装器、卫月设置、日志窗口、标题菜单、开发者工具、样式编辑器、插件性能。
- **快捷搜索**：默认 Ctrl+Shift+T，找插件、设置和聊天命令；装了 [DACT](https://github.com/JackyWilliam/DalamudActCompat) 时也能调用它的功能。

聊天命令：`/ffui` 开关皮肤，`/ffui search` 打开快捷搜索，`/ffui config` 打开设置。旧命令 `/eorzeaui` 仍可用。

## 目录

| 目录 | 内容 |
| --- | --- |
| `plugin/` | 插件本体。`SkinHooks.cs` 拦截 ImGui 绘制，`GameArt.cs` 画游戏贴图，`Windows/` 是重排的窗口和快捷搜索 |
| `preview/` | 离线检查：不开游戏，用卫月的真实窗口代码跑一遍，模拟点击和打字，并渲染成图片 |
| `publicize/` | 生成只供编译使用的 Dalamud 引用，让编译器能检查对内部成员的调用 |
| `uldprobe/` | 从游戏布局文件里读标准控件的尺寸和切片 |

## 编译

需要 .NET 10 SDK，并且本机装过国服卫月。

```powershell
# 第一次编译前，以及每次卫月更新后，先生成编译用的引用
dotnet run --project publicize -- "$env:APPDATA\XIVLauncherCN\addon\Hooks\dev\Dalamud.dll" publicize\ref\Dalamud.dll
dotnet build plugin\EorzeaUi.csproj -c Release
```

产物在 `plugin\bin\Release`。替换正在使用的插件时最后再换 `EorzeaUi.dll`，卫月看到它变化就会重载。

## 检查

```bash
bash check.sh
```

编译后四组检查同时跑，约二十秒，渲染结果在 `out/`。`contrast.py out 旧图目录` 逐段量文字和底色的差距，列出比旧图变差的字。检查依赖本机环境，换电脑要改路径：

- `check.sh`、`run-windows.ps1`：.NET SDK 和游戏 `sqpack` 的位置。
- `preview/Preview.csproj`：DACT 源码的位置，要用到它测试里的两个渲染文件。

卫月更新后要重新生成引用、编译并跑完检查，再换进游戏。

## 协议

[AGPL-3.0](LICENSE)，与卫月（[Dalamud](https://github.com/goatcorp/Dalamud)）一致：重排的窗口对照卫月原窗口重写，并直接调用它的内部代码。

游戏贴图属于 SQUARE ENIX，运行时从本机游戏读取，不在本仓库，也不随插件分发。
