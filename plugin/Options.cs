using Dalamud.Configuration;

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
    // 插件安装器是否按来源仓库分组。国服卫月自己的开关默认是开的，存下来也分不清是默认值还是用户选的，所以这里单独记，默认不分组
    public bool Grouped { get; set; }
    // 上次看到的卫月开关。它变了，说明用户刚在卫月设置里选过，这边跟着变；空表示还没看过
    public bool? DalamudGrouped { get; set; }
}
