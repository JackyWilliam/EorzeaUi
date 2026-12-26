using Mono.Cecil;

// 生成一份只供编译使用的 Dalamud 引用，把内部成员标成公开，这样重排窗口的代码能由编译器检查，不必全靠反射字符串。
// 产物不随插件分发；运行时由 IgnoresAccessChecksTo 放行，用的仍是 Dalamud 自己的程序集。
var resolver = new DefaultAssemblyResolver(); resolver.AddSearchDirectory(Path.GetDirectoryName(args[0])!);
using var assembly = AssemblyDefinition.ReadAssembly(args[0], new ReaderParameters { AssemblyResolver = resolver });
foreach (var type in assembly.MainModule.GetTypes())
{
    if (type.Name.StartsWith('<')) continue;
    if (type.IsNested) type.IsNestedPublic = true; else type.IsPublic = true;
    // 事件的同名字段保持私有，否则名字会冲突。
    var events = type.Events.Select(e => e.Name).ToHashSet();
    foreach (var field in type.Fields) if (!field.Name.StartsWith('<') && !events.Contains(field.Name)) field.IsPublic = true;
    // 显式接口实现（名字里带点）必须保持私有。
    foreach (var method in type.Methods) if (!method.Name.StartsWith('<') && (method.IsConstructor || !method.Name.Contains('.'))) if (!(method.IsConstructor && method.IsStatic)) method.IsPublic = true;
}
Directory.CreateDirectory(Path.GetDirectoryName(args[1])!);
assembly.Write(args[1]);
