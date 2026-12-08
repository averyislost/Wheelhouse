namespace Wheelhouse.SelfTest;

/// <summary>A tiny assertion helper so the self-test needs no test framework packages.</summary>
public sealed class Check
{
    private int _passed;
    private readonly List<string> _failed = new();

    public void True(string name, bool condition, string? detail = null)
    {
        if (condition)
        {
            _passed++;
            Console.WriteLine($"  ok   {name}");
        }
        else
        {
            _failed.Add(name);
            Console.WriteLine($"  FAIL {name}{(detail is null ? "" : " — " + detail)}");
        }
    }

    public void Equal<T>(string name, T expected, T actual) =>
        True(name, EqualityComparer<T>.Default.Equals(expected, actual), $"expected [{expected}] got [{actual}]");

    public void InRange(string name, long value, long min, long max) =>
        True(name, value >= min && value <= max, $"{value} not in {min}..{max}");

    public void Timed(string name, long ms, long budgetMs) =>
        True($"{name} ({ms} ms, budget {budgetMs})", ms <= budgetMs);

    public int Summary()
    {
        Console.WriteLine();
        Console.WriteLine($"{_passed} passed, {_failed.Count} failed");
        foreach (var f in _failed) Console.WriteLine($"  failed: {f}");
        return _failed.Count == 0 ? 0 : 1;
    }
}
