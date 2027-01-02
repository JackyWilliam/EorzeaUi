# FFUI

原名“艾欧泽亚界面”，内部名仍是 `EorzeaUi`。

卫月（Dalamud）插件：把卫月和其他插件的窗口换成 FF14 原版界面的样子，并重新排版卫月自带的窗口，另带一个快捷搜索。

国服和国际服的卫月（Dalamud API 15）都支持。安装包里有两份界面，启动时看清是哪一边的卫月，自动用对应的那份，不用选。国服的插件安装器直接用卫月自己的窗口，FFUI 只换画法，所以卫月加了新页面、改了排版也能跟着变。其他重排的窗口在卫月改了内部结构、对不上时，只有那一个会用回卫月原来的样子，其余照常。

ImGui 不是 1.88 时插件会拒绝启用，免得拦错函数让游戏崩溃。

插件的文字跟着卫月的界面语言走：简体中文、繁体中文、英、日、韩、德、法、西、意、挪威、俄语，换语言马上生效。译文没有请母语者校对过，发现不对可以直接提 issue。

## 安装

在卫月设置里加入 DACT 的库链，再到 `/xlplugins` 搜索 **FFUI**：

```text
https://raw.githubusercontent.com/JackyWilliam/DalamudActCompatRepo/main/pluginmaster.json
```

不装 DACT 也能用。

## 功能

- **跟着游戏的界面主题换**：游戏里选的是深色、浅色、最终幻想经典，还是透明蓝、白、绿、灰、粉，FFUI 就用哪一套，不用另外设置。
- **皮肤**：窗口、按钮、进度条、下拉栏、标签页、复选框、滑条和菜单，都用本机游戏里的界面贴图画。贴图在运行时读取，不随插件分发，也不在这个仓库里。
- **文字自动换深浅**：按每段字下面实际的颜色判断，底太深换浅字，底太浅换深字；看得清的、带描边的和压在图片上的不动。
- **重排的窗口**：插件安装器、卫月设置、日志窗口、标题菜单、开发者工具、样式编辑器、插件性能。
- **快捷搜索**：默认 Ctrl+Shift+T，找插件、设置和聊天命令；装了 [DACT](https://github.com/JackyWilliam/DalamudActCompat) 时也能调用它的功能。

聊天命令：`/ffui` 开关皮肤，`/ffui search` 打开快捷搜索，`/ffui config` 打开设置。旧命令 `/eorzeaui` 仍可用。

## 目录

| 目录 | 内容 |
| --- | --- |
| `loader/` | 卫月直接加载的入口，只负责认出是国服还是国际服，再加载对应的那份界面 |
| `plugin/` | 界面本体，同一份源码按国服、国际服各编译一次。`SkinHooks.cs` 拦截 ImGui 绘制，`GameArt.cs` 画游戏贴图，`Windows/` 是重排的窗口和快捷搜索；两边卫月不一样的地方只放在 `Windows/Compat.cs` |
| `plugin/Themes/` | 界面主题。`GameThemes.cs` 是八套主题的数据（贴图目录、配色、各种底的平均颜色），游戏以后加新主题只要在这里加一份；`ActiveTheme.cs` 读游戏正在用哪套，`ThemeTextures.cs` 在后台读贴图、整套换上，`Wardrobe.cs` 让样式和贴图同一帧一起换 |
| `plugin/Hosted/` | 托管卫月自己的窗口，国服的插件安装器走这里。`DrawTap.cs` 只在画这个窗口时接管 ImGui 绑定库的几个绘制函数，`HostPalette.cs` 按名字读出它用的颜色，`HostPainter.cs` 看颜色和形状认出是哪种控件，换成游戏的样子；认不出来的照原样画 |
| `plugin/Windows/Global/` | 只有国际服用的：插件安装器、卫月设置和样式编辑器按我们的排法重排。安装器的画面只认 `Installer.cs` 里的接口，由 `InstallerGlobal.cs` 对接卫月 |
| `plugin/Windows/Chinese/` | 只有国服用的。国服的安装器和设置窗口用卫月自己的，只换画法（`plugin/Hosted/`）；样式编辑器不动 |
| `plugin/Windows/SearchCatalog.cs` | 快捷搜索能找到的东西，每一类各自收集。卫月改了哪一处，就只少那一类 |
| `plugin/lang/` | 各语言的译文。源码里直接写中文，这里按中文原文对照；改了中文，每个文件里对应的那一条也要改 |
| `preview/` | 离线检查：不开游戏，用卫月的真实窗口代码跑一遍，模拟点击和打字，并渲染成图片。两边的安装器不同，造测试数据的部分分在 `ProbeCn.cs` 和 `ProbeGlobal.cs`，检查内容分在 `InstallerCnWork.cs` 和 `InstallerGlobalWork.cs` |
| `publicize/` | 生成只供编译使用的 Dalamud 引用，让编译器能检查对内部成员的调用 |
| `uldprobe/` | 从游戏布局文件里读标准控件的尺寸和切片 |

## 编译

需要 .NET 10 SDK，并且本机国服、国际服的卫月都装过。

```powershell
# 第一次编译前，以及每次卫月更新后，先生成编译用的引用
# 国服启动器更新到一半时 dev 里可能没有 Dalamud.dll，那时换成带版本号的文件夹，比如 27-01-01-01
dotnet run --project publicize -- "$env:APPDATA\XIVLauncherCN\addon\Hooks\dev\Dalamud.dll" publicize\ref\CN\Dalamud.dll
dotnet run --project publicize -- "$env:APPDATA\XIVLauncher\addon\Hooks\dev\Dalamud.dll" publicize\ref\Global\Dalamud.dll
dotnet build loader\EorzeaUi.csproj -c Release
```

产物在 `loader\bin\Release`，三个 `EorzeaUi*.dll` 要放在一起。替换正在使用的插件时最后再换 `EorzeaUi.dll`，卫月看到它变化就会重载。版本号写在 `Directory.Build.props`。

## 检查

```bash
bash check.sh
```

国服、国际服各跑六组检查，再用两边卫月自己的加载器各加载一次安装包，最后换各种语言把每个窗口走一遍，看有没有缺字、切断和相叠，一共两分钟左右。最后七套非浅色的界面主题再各跑一遍，`preview/themes.py` 会列出“浅色里看得清、换了主题就看不清”的字。`preview/lang.py` 单独核对译文有没有漏。渲染结果在 `out/` 和 `out/Global/`；`bash check.sh "" Global` 只跑一边。`contrast.py out 旧图目录` 逐段量文字和底色的差距，列出比旧图变差的字。检查依赖本机环境，换电脑要改路径：

- `check.sh`、`run-windows.ps1`：.NET SDK 和游戏 `sqpack` 的位置。
- `preview/Preview.csproj`：DACT 源码的位置，要用到它测试里的两个渲染文件。

任何一边的卫月更新后，都要重新生成引用、编译并跑完检查，再换进游戏。

## 协议

[AGPL-3.0](LICENSE)，与卫月（[Dalamud](https://github.com/goatcorp/Dalamud)）一致：重排的窗口对照卫月原窗口重写，并直接调用它的内部代码。

游戏贴图属于 SQUARE ENIX，运行时从本机游戏读取，不在本仓库，也不随插件分发。
