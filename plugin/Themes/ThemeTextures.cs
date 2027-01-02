using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Services;

namespace EorzeaUi.Themes;

// 一套主题的贴图：在后台读好，整套一起换上，旧的过一会儿再放掉。
internal sealed class ThemeTextures(ITextureProvider provider, IDataManager data, Action<Exception> fail) : IDisposable
{
    // 贴图和它属于哪套主题绑在一起，不会拿错
    private sealed record Set(GameTheme Theme, Dictionary<string, IDalamudTextureWrap> Wraps) : IDisposable
    {
        public void Dispose()
        {
            foreach (var wrap in Wraps.Values) wrap.Dispose();
        }
    }

    // 换下来的贴图可能还在已经交给显卡的画面里，多留这么多帧再放
    private const int Linger = 30;

    private readonly List<(Set Set, int Left)> retired = [];
    private GameTheme? wanted;
    private CancellationTokenSource? loading;
    private Set? ready;
    private Set? worn;

    // 正在用的是哪套；还没有读好任何一套时为空
    public GameTheme? Worn => worn?.Theme;

    public ImTextureID? Find(string name) => worn is { } set && set.Wraps.TryGetValue(name, out var wrap) ? wrap.Handle : null;

    // 每帧画之前调用一次。返回 true 表示刚换上了新的一套，样式要在同一帧跟着换
    public bool Update(GameTheme theme)
    {
        Release();
        if (!ReferenceEquals(theme, wanted))
        {
            wanted = theme;
            Load(theme);
        }

        if (Interlocked.Exchange(ref ready, null) is not { } fresh)
        {
            return false;
        }

        // 读的途中玩家又换了一套，这一份用不上了
        if (!ReferenceEquals(fresh.Theme, wanted))
        {
            fresh.Dispose();
            return false;
        }

        if (worn is not null) retired.Add((worn, Linger));
        worn = fresh;
        return true;
    }

    public void Dispose()
    {
        loading?.Cancel();
        loading?.Dispose();
        Interlocked.Exchange(ref ready, null)?.Dispose();
        foreach (var (set, _) in retired) set.Dispose();
        retired.Clear();
        worn?.Dispose();
        worn = null;
    }

    private void Release()
    {
        for (var i = retired.Count - 1; i >= 0; i--)
        {
            var (set, left) = retired[i];
            if (left > 0)
            {
                retired[i] = (set, left - 1);
                continue;
            }

            set.Dispose();
            retired.RemoveAt(i);
        }
    }

    private void Load(GameTheme theme)
    {
        loading?.Cancel();
        loading?.Dispose();
        loading = new();
        _ = Load(theme, loading.Token);
    }

    private async Task Load(GameTheme theme, CancellationToken stop)
    {
        var set = new Set(theme, []);
        try
        {
            foreach (var name in GameArt.Files)
            {
                var high = GameArt.PathFor(name, theme, true);

                // 自己持有贴图，避免几帧没用到就被卫月回收，造成界面闪烁
                var path = data.FileExists(high) ? high : GameArt.PathFor(name, theme, false);
                set.Wraps[name] = await provider.GetFromGame(path).RentAsync(stop);
            }

            stop.ThrowIfCancellationRequested();
            Interlocked.Exchange(ref ready, set)?.Dispose();
        }
        catch (Exception exception)
        {
            set.Dispose();
            if (!stop.IsCancellationRequested) fail(exception);
        }
    }
}
