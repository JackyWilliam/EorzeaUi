using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text;

internal static class Program
{
#if GLOBAL
    private const string Launcher = "XIVLauncher";
#else
    private const string Launcher = "XIVLauncherCN";
#endif
    internal static readonly string Home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Launcher);
    internal static readonly string Hooks = FindHooks();

    // 和 Directory.Build.props 找的是同一份：启动器更新到一半时 dev 里会缺文件，那时用带版本号的文件夹
    private static string FindHooks()
    {
        var root = Path.Combine(Home, "addon", "Hooks");
        var dev = Path.Combine(root, "dev");
        return File.Exists(Path.Combine(dev, "Dalamud.dll")) ? dev : Directory.GetDirectories(root).Where(x => x != dev).Order().Last();
    }

    // 用法：Preview <sqpack> <输出目录> [windows]，带 windows 时检查重排后的安装器和设置窗口
    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        var hooks = Hooks;
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            var path = Path.Combine(hooks, name.Name + ".dll");
            return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
        };
        if (args[0] == "package") return Packaged(args);
        // 绑定库只从程序自己的目录加载 cimgui.dll；从同一路径取句柄，拦截的才是它真正调用的那一份。
        var library = Path.Combine(AppContext.BaseDirectory, "cimgui.dll");
        return args.Length > 2 ? Windows(NativeLibrary.Load(library), args) : Work.Run(NativeLibrary.Load(library), args[0], args[1]);
    }

    // CoreWork 的静态字段用到 ImGui 类型，必须等上面的程序集解析挂好之后才加载。
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static int Windows(nint library, string[] args) => CoreWork.Run(library, args[0], args[1]);

    // 单独一个方法：里面用到卫月的类型，要等上面的查找规则生效后才能编译
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static int Packaged(string[] args) => Package.Run(args[1], args[2]);
}
