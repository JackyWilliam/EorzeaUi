using System.IO.Compression;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Dalamud.Plugin;
using Dalamud.Plugin.Internal.Loader;
using Dalamud.Plugin.Internal.Types;

// 检查最终的安装包：用卫月自己的加载器加载，看启动时选的是不是这一边的那份，
// 再把那份里的每个方法都对着真实的卫月编译一遍。缺方法、缺成员在这里就会报错，不用等到游戏里才发现。
internal static class Package
{
#if GLOBAL
    private const string mine = "EorzeaUi.Global", other = "EorzeaUi.CN";
#else
    private const string mine = "EorzeaUi.CN", other = "EorzeaUi.Global";
#endif

    internal static int Run(string zip, string folder)
    {
        folder = Path.GetFullPath(Path.Combine(folder, "package")); if (Directory.Exists(folder)) Directory.Delete(folder, true); ZipFile.ExtractToDirectory(zip, folder);
        var good = Check(folder, out var context);
        for (var i = 0; i < 20 && context.IsAlive; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
        Console.WriteLine($"停用后两份都卸掉了={!context.IsAlive}（应为 True）");
        var kept = Settings(folder); Console.WriteLine($"升级后还读得出原来的快捷键={kept}（应为 True）");
        try { Directory.Delete(folder, true); Console.WriteLine("文件没被占住=True（应为 True）"); } catch (Exception error) { Console.WriteLine("文件没被占住=False：" + error.Message); good = false; }
        good &= !context.IsAlive && kept; Console.WriteLine(good ? "安装包无异常" : "安装包有问题"); return good ? 0 : 1;
    }

    // 单独一个方法，返回后不再留着对插件的引用，才能看出有没有卸干净
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool Check(string folder, out WeakReference context)
    {
        var loader = PluginLoader.CreateFromAssemblyFile(Path.Combine(folder, "EorzeaUi.dll"), LocalPlugin.SetupLoaderConfig); context = new(loader.LoadContext);
        var entry = loader.LoadDefaultAssembly(); var types = entry.GetTypes().Where(x => typeof(IDalamudPlugin).IsAssignableFrom(x) && !x.IsAbstract).ToArray();
        Console.WriteLine($"卫月 {typeof(IDalamudPlugin).Assembly.GetName().Version} 找到的插件入口: {string.Join(",", types.Select(x => x.FullName))}（应为 EorzeaUi.Loader）");
        var constructor = types.Single().GetConstructors().Single(); Exception? stopped = null;
        try { constructor.Invoke(BindingFlags.DoNotWrapExceptions, null, constructor.GetParameters().Select(x => Fake.Make(x.ParameterType)).ToArray(), null); } catch (Exception error) { stopped = error; }
        var chosen = loader.LoadContext.Assemblies.Select(x => x.GetName().Name).Where(x => x is mine or other).ToArray();
        // 这里没有游戏，界面那一份的构造函数会停在取游戏内容的地方；要紧的是它已经被找到并开始运行
        var started = stopped is null || new System.Diagnostics.StackTrace(stopped).GetFrames().Any(x => x.GetMethod()?.DeclaringType?.Assembly.GetName().Name == mine);
        Console.WriteLine($"自动选了 {string.Join(",", chosen)}（应为 {mine}），开始运行={started}（应为 True），停在 {stopped?.GetType().Name} {stopped?.StackTrace?.Split('\n')[0].Trim()}");
        var missing = Prepare(loader.LoadContext.LoadFromAssemblyName(new(mine)), out var count); foreach (var line in missing.Take(10)) Console.WriteLine("  缺 " + line);
        Console.WriteLine($"逐个方法对照卫月: {count} 个，对不上 {missing.Count} 个（应为 0）");
        // 反过来拿另一边的试一次，确认这个检查真的查得出问题
        var wrong = Prepare(loader.LoadContext.LoadFromAssemblyName(new(other)), out _); Console.WriteLine($"换成另一边那份会对不上 {wrong.Count} 个（应大于 0），例如 {wrong.FirstOrDefault()}");
        loader.Dispose(); return types is [{ FullName: "EorzeaUi.Loader" }] && chosen is [mine] && started && missing.Count == 0 && wrong.Count > 0;
    }

    // 0.6.8.1 及以前存的设置记着旧的程序名，拆成两份后要照样读得出来。
    // 读设置用的 JSON 库会一直记着读过的类型，所以另外加载一次，不和上面的卸载检查混在一起。
    private static bool Settings(string folder)
    {
        var context = PluginLoader.CreateFromAssemblyFile(Path.Combine(folder, "EorzeaUi.dll"), LocalPlugin.SetupLoaderConfig).LoadContext;
        var file = new FileInfo(Path.Combine(folder, "Old.json")); File.WriteAllText(file.FullName, """{"$type":"EorzeaUi.Options, EorzeaUi","Version":1,"Key":74,"GuideSeen":true,"Recent":["a","b"]}""");
        var absent = new FileInfo(Path.Combine(folder, "没有这个文件.json"));
        bool Reads(string name)
        {
            var options = context.LoadFromAssemblyName(new(name)).GetType("EorzeaUi.Options", true)!; var load = options.GetMethod("Load")!;
            string Text(object? value) => Newtonsoft.Json.JsonConvert.SerializeObject(value);
            // 和卫月自己的读法逐项相同；第一次用、还没有设置文件时得到默认值
            var read = load.Invoke(null, [file])!; var theirs = typeof(Dalamud.Configuration.PluginConfigurations).GetMethod("LoadForType")!.MakeGenericMethod(options).Invoke(new Dalamud.Configuration.PluginConfigurations(folder), ["Old"]);
            return Convert.ToInt32(options.GetProperty("Key")!.GetValue(read)) == 74 && Text(read) == Text(theirs) && Text(load.Invoke(null, [absent])) == Text(Activator.CreateInstance(options));
        }
        // 2026-12-29 国服卫月更新后，有一个内部类型没了，读设置时连带报错，整个插件都加载不了。另一边那份在这里同样对不上，拿它重现
        string Listing(string name) { try { context.LoadFromAssemblyName(new(name)).GetTypes(); return "没有报错"; } catch (ReflectionTypeLoadException error) { return error.LoaderExceptions[0]!.Message; } }
        var usual = Reads(mine); var survives = Reads(other); Console.WriteLine($"对不上的那份列出全部类型会报错: {Listing(other)}；仍读得出设置={survives}（应为 True）");
        return usual && survives;
    }

    private static List<string> Prepare(Assembly assembly, out int count)
    {
        var missing = new List<string>(); count = 0;
        const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        Type[] types; try { types = assembly.GetTypes(); } catch (ReflectionTypeLoadException error) { types = error.Types.OfType<Type>().ToArray(); missing.AddRange(error.LoaderExceptions.OfType<Exception>().Select(x => x.Message)); }
        foreach (var type in types.Where(x => !x.ContainsGenericParameters))
        {
            MethodBase[] methods; try { methods = [.. type.GetMethods(all), .. type.GetConstructors(all)]; } catch (Exception error) { missing.Add(type.FullName + ": " + error.Message); continue; }
            foreach (var method in methods.Where(x => !x.IsAbstract && !x.ContainsGenericParameters))
                try { count++; if (method.GetMethodBody() is not null) RuntimeHelpers.PrepareMethod(method.MethodHandle); }
                catch (Exception error) { missing.Add($"{type.FullName}.{method.Name}: {error.Message}"); }
        }
        return missing;
    }

    // 什么都不做的替身，只为让构造函数能走起来
    public class Fake : DispatchProxy
    {
        public static object Make(Type type) => Create(type, typeof(Fake));
        // 设置文件的位置要真给一个，不然入口一开始就停住，后面的都走不到
        protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.ReturnType == typeof(FileInfo) ? new FileInfo("没有这个文件.json") : method.ReturnType is { IsValueType: true } value && value != typeof(void) ? Activator.CreateInstance(value) : null;
    }
}
