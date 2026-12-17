using System.Reflection;
using System.Runtime.ExceptionServices;

namespace Wheelhouse.SelfTest;

/// <summary>Runs only the named groups of checks: those whose Run/RunAsync needs no media (Check, and maybe the iTunesDB fixtures folder).</summary>
public static class OnlyChecks
{
    public static int Run(string names)
    {
        var fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures", "iTunesDB");
        var groups = new List<(string Name, MethodInfo Run)>();
        foreach (var name in names.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var full = name.EndsWith("Tests", StringComparison.OrdinalIgnoreCase) ? name : name + "Tests";
            var type = typeof(OnlyChecks).Assembly.GetTypes().FirstOrDefault(x => x.Name.Equals(full, StringComparison.OrdinalIgnoreCase));
            var run = type?.GetMethods(BindingFlags.Public | BindingFlags.Static).FirstOrDefault(m => m.Name is "Run" or "RunAsync" && Takes(m));
            if (run is null) { Console.WriteLine($"No group of checks called {full} that can run by itself."); return 2; }
            groups.Add((full, run));
        }
        if (groups.Count == 0) { Console.WriteLine("Name at least one group of checks."); return 2; }
        var t = new Check();
        foreach (var (name, run) in groups)
        {
            Console.WriteLine(name + ":");
            object?[] with = run.GetParameters().Length == 1 ? [t] : [t, fixtures];
            try { (run.Invoke(null, with) as Task)?.GetAwaiter().GetResult(); }
            catch (TargetInvocationException e) when (e.InnerException is { } inner) { ExceptionDispatchInfo.Throw(inner); }
        }
        return t.Summary();
    }

    private static bool Takes(MethodInfo m)
    {
        var p = m.GetParameters();
        return p.Length is 1 or 2 && p[0].ParameterType == typeof(Check) && (p.Length == 1 || (p[1].ParameterType == typeof(string) && p[1].Name == "dir"));
    }
}
