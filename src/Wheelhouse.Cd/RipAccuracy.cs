namespace Wheelhouse.Cd;

/// <summary>How carefully a CD is read and whether the CUETools Database checks it (the page's Accuracy choice).</summary>
public enum RipAccuracy
{
    /// <summary>Read every block twice (re-reading disagreements), then check with the CUETools Database. The default.</summary>
    CarefulChecked,
    /// <summary>Read once, then check with the CUETools Database.</summary>
    FastChecked,
    /// <summary>Read once, no check.</summary>
    Fast,
}

public static class RipAccuracyInfo
{
    public static bool IsCareful(this RipAccuracy a) => a == RipAccuracy.CarefulChecked;
    public static bool IsChecked(this RipAccuracy a) => a != RipAccuracy.Fast;
}
