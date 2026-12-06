namespace SideCarTasks.Retirement;

internal static class Money
{
    /// <summary>Rounds to tens, hundreds, thousands (<paramref name="digits"/> -1, -2, -3), which Math.Round can't for doubles.</summary>
    public static double Round(double v, int digits)
    {
        if (digits >= 0) return Math.Round(v, digits);
        var f = Math.Pow(10, -digits);
        return Math.Round(v / f) * f;
    }
}
