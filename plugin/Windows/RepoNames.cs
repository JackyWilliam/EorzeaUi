namespace EorzeaUi.Windows;

// 仓库网址太长，也看不出是谁的，界面上换成短一点的名字
internal static class RepoNames
{
    public const string Dev = "dev"; // 本机的开发版没有来源仓库，用它占位，不显示

    // GitHub 和 Gitee 的地址里写着“作者/仓库名”，走镜像时夹在后半段。同一个仓库的原址和镜像会各成一组，要能分得清。
    public static string Of(string repo)
    {
        if (!Uri.TryCreate(repo, UriKind.Absolute, out var uri)) return repo;
        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        bool Host(string text, string name) => text.Equals(name, StringComparison.OrdinalIgnoreCase);
        var hub = Array.FindIndex(parts, part => Host(part, "raw.githubusercontent.com") || Host(part, "github.com"));
        var direct = Host(uri.Host, "raw.githubusercontent.com") || Host(uri.Host, "github.com") || Host(uri.Host, "gitee.com");
        var at = direct ? 0 : hub + 1;
        if ((!direct && hub < 0) || parts.Length < at + 2) return repo == Compat.DefaultRepo ? T("卫月默认仓库") : uri.Host;
        var name = $"{parts[at]}/{parts[at + 1]}";
        // 卫月自带的默认仓库，大多数插件都从这里来，单独写明
        if (Compat.DefaultRepo.Contains($"/{name}/", StringComparison.OrdinalIgnoreCase)) name = T("卫月默认仓库");
        return direct ? name : F($"{name}（镜像）");
    }
}
