using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Runtime.Loader;
using System.Windows;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace CustomTaskbar
{
    public sealed class PluginContext
    {
        public Window BarWindow { get; init; }
        public Action<string> Log { get; init; }
        public Func<int> CpuPercent { get; init; }
        public Func<int> RamPercent { get; init; }
    }

    public interface ITaskbarPlugin
    {
        string Name { get; }
        FrameworkElement CreateWidget(PluginContext ctx);
        void OnTick(PluginContext ctx);
    }

    /// <summary>
    /// Загружает пользовательские виджеты (.cs скрипты и .dll) из папки plugins\ без перекомпиляции exe.
    /// </summary>
    internal static class PluginHost
    {
        private static readonly List<Assembly> _assemblies = new();
        private static readonly List<string> _loadedNames = new();
        private static readonly List<string> _errors = new();
        private static AssemblyLoadContext _alc;
        private static bool _loaded;

        public static string PluginsFolder => Path.Combine(AppContext.BaseDirectory, "plugins");
        public static IReadOnlyList<string> LoadedNames => _loadedNames;
        public static IReadOnlyList<string> Errors => _errors;

        public static void LoadAll(bool force = false)
        {
            if (TaskbarHost.Theme?.PluginsEnabled != true)
            {
                _assemblies.Clear();
                _loadedNames.Clear();
                _errors.Clear();
                _loaded = false;
                try { _alc?.Unload(); } catch { }
                _alc = null;
                return;
            }
            if (_loaded && !force) return;
            _loaded = true;
            _assemblies.Clear();
            _loadedNames.Clear();
            _errors.Clear();
            try { _alc?.Unload(); } catch { }
            _alc = new AssemblyLoadContext("CustomTaskbarPlugins", isCollectible: true);

            try
            {
                Directory.CreateDirectory(PluginsFolder);
                foreach (var dll in Directory.GetFiles(PluginsFolder, "*.dll"))
                {
                    try
                    {
                        using var ms = new MemoryStream(File.ReadAllBytes(dll));
                        var asm = _alc.LoadFromStream(ms);
                        _assemblies.Add(asm);
                        _loadedNames.Add(Path.GetFileName(dll));
                    }
                    catch (Exception ex) { _errors.Add($"{Path.GetFileName(dll)}: {ex.Message}"); }
                }

                var scripts = Directory.GetFiles(PluginsFolder, "*.cs");
                if (scripts.Length > 0)
                {
                    var refs = BuildReferences();
                    foreach (var file in scripts)
                        CompileScript(file, refs);
                }
            }
            catch (Exception ex) { _errors.Add(ex.Message); }
        }

        private static unsafe List<MetadataReference> BuildReferences()
        {
            // Гарантируем, что базовые, сетевые и GUI-сборки (+ их транзитивные ссылки вроде System.Private.Uri) загружены в AppDomain.
            _ = typeof(System.Net.Http.HttpClient).Assembly;
            _ = typeof(System.Net.Http.Headers.AuthenticationHeaderValue).Assembly;
            _ = typeof(Uri).Assembly;
            _ = typeof(System.Text.Json.JsonSerializer).Assembly;
            _ = typeof(Enumerable).Assembly;
            _ = typeof(Microsoft.Win32.Registry).Assembly;
            _ = typeof(System.Windows.Window).Assembly;
            _ = typeof(System.Windows.Media.Brush).Assembly;
            _ = typeof(System.Windows.Point).Assembly;
            _ = typeof(System.Windows.Forms.Screen).Assembly;
            _ = typeof(System.Drawing.Point).Assembly;
            _ = typeof(System.Xaml.XamlReader).Assembly;
            var visitedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var q = new Queue<Assembly>(AppDomain.CurrentDomain.GetAssemblies());
            while (q.Count > 0)
            {
                var cur = q.Dequeue();
                var curName = cur.GetName().Name ?? "";
                if (!visitedNames.Add(curName)) continue;
                if (curName.StartsWith("Microsoft.CodeAnalysis", StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var refName in cur.GetReferencedAssemblies())
                {
                    if (!string.IsNullOrEmpty(refName.CultureName) || string.IsNullOrEmpty(refName.Name)) continue;
                    if (!visitedNames.Contains(refName.Name))
                    {
                        try { q.Enqueue(Assembly.Load(refName)); } catch { }
                    }
                }
            }

            var refs = new List<MetadataReference>();
            var seen = new HashSet<Assembly>();
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    if (asm.IsDynamic || !seen.Add(asm)) continue;
                    if (!string.IsNullOrEmpty(asm.Location) && File.Exists(asm.Location))
                    {
                        refs.Add(MetadataReference.CreateFromFile(asm.Location));
                    }
                    else if (asm.TryGetRawMetadata(out byte* blob, out int length))
                    {
                        var modMeta = ModuleMetadata.CreateFromMetadata((IntPtr)blob, length);
                        refs.Add(AssemblyMetadata.Create(modMeta).GetReference());
                    }
                }
                catch { }
            }
            return refs;
        }

        private static void CompileScript(string path, List<MetadataReference> refs)
        {
            try
            {
                string code = File.ReadAllText(path);
                var tree = CSharpSyntaxTree.ParseText(code, path: path);
                var comp = CSharpCompilation.Create(
                    "Plugin_" + Path.GetFileNameWithoutExtension(path) + "_" + Guid.NewGuid().ToString("N")[..6],
                    new[] { tree },
                    refs,
                    new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release));

                using var ms = new MemoryStream();
                var res = comp.Emit(ms);
                if (!res.Success)
                {
                    var err = string.Join("; ", res.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Take(3));
                    _errors.Add($"{Path.GetFileName(path)}: {err}");
                    App.Log($"plugin compile error ({Path.GetFileName(path)}): {err}");
                    return;
                }
                ms.Seek(0, SeekOrigin.Begin);
                _assemblies.Add((_alc ?? AssemblyLoadContext.Default).LoadFromStream(ms));
                _loadedNames.Add(Path.GetFileName(path));
            }
            catch (Exception ex)
            {
                _errors.Add($"{Path.GetFileName(path)}: {ex.Message}");
                App.Log("plugin error: " + ex);
            }
        }

        public static List<(ITaskbarPlugin plugin, FrameworkElement ui)> CreateInstances(PluginContext ctx)
        {
            if (TaskbarHost.Theme?.PluginsEnabled != true) return new();
            LoadAll();
            var list = new List<(ITaskbarPlugin, FrameworkElement)>();
            foreach (var asm in _assemblies)
            {
                Type[] types;
                try { types = asm.GetTypes(); } catch { continue; }
                foreach (var t in types)
                {
                    if (t.IsAbstract || t.IsInterface || !typeof(ITaskbarPlugin).IsAssignableFrom(t)) continue;
                    try
                    {
                        if (Activator.CreateInstance(t) is ITaskbarPlugin p)
                        {
                            var ui = p.CreateWidget(ctx);
                            if (ui != null) list.Add((p, ui));
                        }
                    }
                    catch (Exception ex) { App.Log($"plugin init ({t.Name}): {ex.Message}"); }
                }
            }
            return list;
        }
    }
}
