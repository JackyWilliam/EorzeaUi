using Dalamud.Plugin.Internal;
using Dalamud.Plugin.Internal.Types;

// 检查时要让安装器停在某一页、装作正在更新、换排序。两边卫月安装器的内部完全不同，怎么拨动各写一份（ProbeGlobal.cs、ProbeCn.cs）；
// 检查哪些项目、怎样算对，两边共用，写在 CoreWork.cs 和 Words.cs 里。
internal enum Page { Installed, Updatable, Favorites, Collections, Available, Dev, News, Changelog }
internal enum Job { Disable, Update, UpdateAll, Install }

internal interface IProbe
{
    void Show(Page page);
    // 现在打开的是哪个分组，写进检查结果
    string Opened { get; }
    // 记下现在的样子，调用返回的方法就恢复
    Action Remember();

    // 装作开始做一件事、刚做完、恢复空闲
    void Start(Job job);
    void Finish();
    void Rest();

    string Search { get; set; }
    bool Unsupported { get; set; }
    void SortByState();
    void Resort();

    // 卫月自己的列表，顺序也是它排的
    IReadOnlyList<LocalPlugin> Installed { get; }
    LocalPlugin Updatable { get; }
    // 安装器已经从后台拿到它要的服务
    bool Attached { get; }
    bool ChangelogsLoaded { get; }
    // 弄坏一处，让绘制报错；再恢复
    void Break(bool broken);
    // 后台的插件列表变了，照卫月的做法先占住列表的锁、再通知安装器。通知时锁放没放开，两边不同
    void Change(PluginManager manager);
    // 检查里直接改了后台的数据，告诉安装器一声。国际服每帧都重新读，不用说；国服只在收到通知后才重算
    void Tell();
    // 打开某个合集来编辑；空的就是退出编辑
    void Edit(Guid? collection);
    // 只有这一边才有的页面和弹窗：名字、怎么打开、看完点哪个按钮离开（空的就是不用点）
    IEnumerable<(string Name, Action Open, string? Leave)> Extra { get; }
}
