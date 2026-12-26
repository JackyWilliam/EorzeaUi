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
}
