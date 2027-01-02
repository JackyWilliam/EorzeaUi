using Dalamud.Interface;
using Dalamud.Plugin.Internal.Types;

namespace EorzeaUi.Windows;

// 快捷搜索里的一条。Group 是归在哪个小标题下。
// Get 和 Set 有值的是开关，选中后直接切换，不离开搜索框。Set 返回是否真的切换成功。
// Icon 不填就用这一组的图标；Owner 有值时用那个插件自己的图标。Keywords 是名称的别的叫法，Notes 是整段说明，后者碰上了只算相关。
internal sealed record SearchEntry(
    int Group,
    string Title,
    string Where,
    string Keywords,
    Action Open,
    Func<bool>? Get = null,
    Func<bool, bool>? Set = null,
    FontAwesomeIcon Icon = FontAwesomeIcon.None,
    LocalPlugin? Owner = null,
    string Notes = "")
{
    public string Key => Group + "\n" + Title;

    public FontAwesomeIcon Mark => Icon != FontAwesomeIcon.None ? Icon : Group switch
    {
        3 or 4 => FontAwesomeIcon.Cog,
        5 => FontAwesomeIcon.Comment,
        2 => FontAwesomeIcon.BoxOpen,
        _ => FontAwesomeIcon.ChevronRight,
    };
}
