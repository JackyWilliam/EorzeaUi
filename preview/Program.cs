using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text;

internal static class Program
{
    // 用法：Preview <sqpack> <输出目录> [windows]，带 windows 时检查重排后的安装器和设置窗口
    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        var hooks = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "XIVLauncherCN", "addon", "Hooks", "dev");
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            var path = Path.Combine(hooks, name.Name + ".dll");
            return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
        };
        // 绑定库只从程序自己的目录加载 cimgui.dll；从同一路径取句柄，拦截的才是它真正调用的那一份。
        var library = Path.Combine(AppContext.BaseDirectory, "cimgui.dll");
        var source = new FileInfo(Path.Combine(hooks, "cimgui.dll")); var copy = new FileInfo(library);
        // 几组检查同时跑时，这个文件正被别的进程加载着，内容没变就不要再覆盖
        if (!copy.Exists || copy.Length != source.Length || copy.LastWriteTimeUtc != source.LastWriteTimeUtc) source.CopyTo(library, true);
        return args.Length > 2 ? Windows(NativeLibrary.Load(library), args) : Work.Run(NativeLibrary.Load(library), args[0], args[1]);
    }

    // CoreWork 的静态字段用到 ImGui 类型，必须等上面的程序集解析挂好之后才加载。
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static int Windows(nint library, string[] args) => CoreWork.Run(library, args[0], args[1]);
}
