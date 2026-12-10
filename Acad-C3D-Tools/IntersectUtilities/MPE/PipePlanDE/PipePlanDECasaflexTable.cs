using CSharpFunctionalExtensions;

namespace IntersectUtilities.MPE.PipePlanDE;

/// <summary>
/// BRUGG CASAFLEX UNO defaults (metres), from BRUGG's catalogue of 04.02.2026, sheets 4.115
/// and 4.505. One list carries each size's row and its smallest bend radius. B1 equals B:
/// BRUGG gives no wider trench for depth.
/// </summary>
internal static class PipePlanDECasaflexTable
{
    private sealed record Size(PipePlanDEStandardRow Row, double MinRadius);

    // Inputs: z1/z3, d, x, z2/z4, B, B1 (b and b1 are computed sums, not stored).
    private static readonly Size[] _sizes =
    [
        Make(20, "20/91",  1.0, 0.10, 0.091, 0.10, 0.10, 0.50, 0.50),
        Make(25, "25/111", 1.0, 0.10, 0.111, 0.10, 0.10, 0.55, 0.55),
        Make(32, "32/126", 1.2, 0.10, 0.126, 0.10, 0.10, 0.55, 0.55),
        Make(40, "40/126", 1.2, 0.10, 0.126, 0.10, 0.10, 0.55, 0.55),
        Make(50, "50/142", 1.5, 0.10, 0.142, 0.10, 0.10, 0.60, 0.60),
    ];

    public static IReadOnlyList<PipePlanDEStandardRow> Rows { get; } = _sizes.Select(size => size.Row).ToList();

    public static Maybe<double> MinRadius(int dn) =>
        _sizes.TryFirst(size => size.Row.Dn == dn).Map(size => size.MinRadius);

    private static Size Make(int dn, string label, double minRadius, params double[] inputs)
        => new(new PipePlanDEStandardRow(dn, label, new PipePlanDEParameters(inputs)), minRadius);
}
