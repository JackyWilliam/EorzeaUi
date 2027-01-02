using System.Reflection;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Services;
using EorzeaUi;
using EorzeaUi.Themes;

// 换界面主题时读贴图的先后：读到一半又换、读失败、旧贴图什么时候放掉
internal static class ThemeWork
{
    private sealed class Wrap(ulong id) : IDalamudTextureWrap
    {
        public bool Gone { get; private set; }
        public ImTextureID Handle { get; } = new(id);
        public int Width => 1;
        public int Height => 1;
        public void Dispose() => Gone = true;
    }

    // 假的贴图服务。Hold 不为空时，读贴图要等它放行
    private sealed class Shelf
    {
        public readonly List<(string Path, Wrap Wrap)> Given = [];
        public TaskCompletionSource? Hold;
        public bool Broken;
        private ulong next = 9000;

        public async Task<IDalamudTextureWrap> Rent(string path, CancellationToken stop)
        {
            if (Hold is { } gate) await gate.Task;
            stop.ThrowIfCancellationRequested();
            if (Broken) throw new FileNotFoundException(path);
            lock (Given)
            {
                var wrap = new Wrap(next++);
                Given.Add((path, wrap));
                return wrap;
            }
        }

        public IEnumerable<Wrap> From(string folder) => Given.Where(x => x.Path.Contains(folder)).Select(x => x.Wrap);
    }

    public class Fake : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Answer = (_, _) => null;
        protected override object? Invoke(MethodInfo? method, object?[]? args) => Answer(method!, args);
    }

    private static T Make<T>(Func<MethodInfo, object?[]?, object?> answer) where T : class
    {
        var made = DispatchProxy.Create<T, Fake>();
        ((Fake)(object)made).Answer = answer;
        return made;
    }

    public static void Loading()
    {
        var shelf = new Shelf();
        var failures = 0;
        var provider = Make<ITextureProvider>((method, args) => method.Name == nameof(ITextureProvider.GetFromGame)
            ? Make<ISharedImmediateTexture>((rent, given) => rent.Name == nameof(ISharedImmediateTexture.RentAsync) ? shelf.Rent((string)args![0]!, (CancellationToken)given![0]!) : null)
            : null);
        var data = Make<IDataManager>((method, _) => method.Name == nameof(IDataManager.FileExists) ? true : null);
        var textures = new ThemeTextures(provider, data, _ => failures++);

        // 一直调用到换上为止，和游戏里每帧调用一次一样
        bool Until(GameTheme theme, int tries = 200)
        {
            for (var i = 0; i < tries; i++)
            {
                if (textures.Update(theme)) return true;
                Thread.Sleep(2);
            }

            return false;
        }

        void Check(string what, bool good) => Console.WriteLine($"{what}={good}（应为 True）");

        // 假的服务默认立刻就有结果，要先拦住才有“还没读好”的时候
        shelf.Hold = new();
        Check("没读好之前不算换上", !textures.Update(GameThemes.Light) && textures.Worn is null);
        shelf.Hold.SetResult();
        shelf.Hold = null;
        Check("浅色换上", Until(GameThemes.Light) && ReferenceEquals(textures.Worn, GameThemes.Light));
        Check("取的是浅色的贴图", textures.Find("ButtonA") is { } button && shelf.From("img01/ButtonA").Single().Handle == button);

        // 刚要换成深色，还没读完又换成经典
        shelf.Hold = new();
        textures.Update(GameThemes.Dark);
        Check("读的时候还用着旧的", ReferenceEquals(textures.Worn, GameThemes.Light) && shelf.From("img01/").All(x => !x.Gone));
        textures.Update(GameThemes.Classic);
        shelf.Hold.SetResult();
        shelf.Hold = null;
        Check("最后换上的是经典", Until(GameThemes.Classic) && ReferenceEquals(textures.Worn, GameThemes.Classic));
        Check("旧贴图没有马上放掉", shelf.From("img01/").All(x => !x.Gone));
        for (var i = 0; i < 40; i++) textures.Update(GameThemes.Classic);
        Check("过一会儿旧贴图都放掉了", shelf.From("img01/").All(x => x.Gone));
        Check("正在用的还在", textures.Find("ButtonA") is not null && shelf.From("img02/").All(x => !x.Gone));
        Check("中途放弃的没有报错", failures == 0);

        // 读不出来：报告一次，继续用原来那套
        shelf.Broken = true;
        textures.Update(GameThemes.ClearBlue);
        for (var i = 0; i < 50 && failures == 0; i++) Thread.Sleep(2);
        for (var i = 0; i < 5; i++) textures.Update(GameThemes.ClearBlue);
        Check("读失败只报一次，还用着经典", failures == 1 && ReferenceEquals(textures.Worn, GameThemes.Classic));

        textures.Dispose();
        Check("关掉后全部放掉", shelf.Given.All(x => x.Wrap.Gone));
        Check("游戏里没见过的编号用浅色", ReferenceEquals(GameThemes.For(99), GameThemes.Light) && ReferenceEquals(GameThemes.For(-1), GameThemes.Light));
    }
}
