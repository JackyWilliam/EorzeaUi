using Dalamud.Configuration;
using Newtonsoft.Json;

namespace EorzeaUi;

[Flags]
public enum Modifiers { None = 0, Ctrl = 1, Shift = 2, Alt = 4, Win = 8 }

// 插件自己的设置，由卫月存成 pluginConfigs\EorzeaUi.json
[Serializable]
public sealed class Options : IPluginConfiguration
{
    public int Version { get; set; } = 1;
    public bool Skin { get; set; } = true;
    public bool Search { get; set; } = true;
    // 默认 Ctrl+Shift+T，用户确认过没有冲突。DACT 的全局搜索默认是 Ctrl+Shift+K，两个一样会同时弹出来。
    public int Key { get; set; } = 'T';
    public Modifiers Modifiers { get; set; } = Modifiers.Ctrl | Modifiers.Shift;
    // 快捷搜索里最近用过的条目，最新的在前，用来往前排
    public List<string> Recent { get; set; } = [];
    // 看过快捷搜索的使用说明，之后不再自动弹出
    public bool GuideSeen { get; set; }
    // 国际服安装器是否按来源仓库分组，默认不分组。国服的由卫月自己记
    public bool Grouped { get; set; }
    // 国际服安装器的边栏是展开还是只留图标，列表是宽松还是紧凑。国服的这两项由卫月自己记
    public bool SideOpen { get; set; } = true;
    public bool Compact { get; set; }

    // 不用卫月的 GetPluginConfig：它会先把这份程序里的类型全部检查一遍，卫月更新后只要有一个窗口用到的内部类型没了，
    // 就会在这里报错，整个插件都加载不了。读法和它相同，存仍交给卫月。
    public static Options Load(FileInfo file) => file.Exists ? JsonConvert.DeserializeObject<Options>(File.ReadAllText(file.FullName)) ?? new() : new();
}
