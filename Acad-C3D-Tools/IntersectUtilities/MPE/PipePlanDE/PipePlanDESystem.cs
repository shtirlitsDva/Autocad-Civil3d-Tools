using CSharpFunctionalExtensions;
using Norsyn.AecPropertySets;

namespace IntersectUtilities.MPE.PipePlanDE;

/// <summary>
/// A pipe system PipePlanDE draws: its rows (DN, label, the six default inputs), its smallest
/// bend radius per DN, its layers, and the Named Objects Dictionary entry that keeps its edited
/// values. There are two fixed instances; code asks the instance rather than switching on it.
/// </summary>
internal sealed class PipePlanDESystem
{
    // Small tolerance so a radius typed exactly as the table value is accepted.
    private const double RadiusTolerance = 1e-6;

    private readonly string _layerToken;
    private readonly Func<int, Maybe<double>> _minRadius;

    private PipePlanDESystem(
        string name,
        string layerToken,
        string storeName,
        IReadOnlyList<PipePlanDEStandardRow> rows,
        Func<int, Maybe<double>> minRadius,
        double trenchArcStep)
    {
        Name = name;
        _layerToken = layerToken;
        StoreName = storeName;
        Rows = rows;
        Dns = rows.Select(row => row.Dn).ToList();
        _minRadius = minRadius;
        TrenchArcStep = trenchArcStep;
    }

    /// <summary>Today's steel table; its values live where they always have. Its bends
    /// (R ≥ 17 m) are sampled every 2 m, which keeps the chord error under 3 cm.</summary>
    public static readonly PipePlanDESystem Isoplus = new(
        "Isoplus", "DN", "PIPEPLANDE_PARAMS", PipePlanDEStandardTable.Rows, PipePlanDEBendRadiusTable.MinRadius, 2.0);

    /// <summary>BRUGG CASAFLEX UNO. Its bends (R ≈ 1.1 to 1.6 m at the centreline) are sampled
    /// every 0.1 m, which keeps the chord error near 1 mm.</summary>
    public static readonly PipePlanDESystem Casaflex = new(
        "CASAFLEX", "CASAFLEX", "PIPEPLANDE_PARAMS_CASAFLEX", PipePlanDECasaflexTable.Rows, PipePlanDECasaflexTable.MinRadius, 0.1);

    public static IReadOnlyList<PipePlanDESystem> All { get; } = [Isoplus, Casaflex];

    /// <summary>The name shown to the user, offered as a keyword, and stored on a run.</summary>
    public string Name { get; }

    /// <summary>The Named Objects Dictionary entry holding this system's edited rows.</summary>
    public string StoreName { get; }

    public IReadOnlyList<PipePlanDEStandardRow> Rows { get; }

    /// <summary>The DNs of <see cref="Rows"/>, in row order: the sizes PDDRAW offers.</summary>
    public IReadOnlyList<int> Dns { get; }

    /// <summary>The longest step (metres) along a bend when PDTRENCH samples a centreline, so
    /// that the trench follows this system's tightest bend.</summary>
    public double TrenchArcStep { get; }

    public static Maybe<PipePlanDESystem> FromName(string name) =>
        All.TryFirst(system => string.Equals(system.Name, name, StringComparison.Ordinal));

    public Maybe<PipePlanDEStandardRow> Row(int dn) => Rows.TryFirst(row => row.Dn == dn);

    /// <summary>Accepts <paramref name="dn"/> when it is one of this system's DNs.</summary>
    public Result<int, AecError> CheckDn(int dn) =>
        Dns.Contains(dn)
            ? Result.Success<int, AecError>(dn)
            : Result.Failure<int, AecError>(AecError.Value($"DN {dn} findes ikke for {Name}."));

    /// <summary>The smallest bend radius (metres) of the inner pipe of a bend.</summary>
    public Maybe<double> MinRadius(int dn) => _minRadius(dn);

    /// <summary>
    /// Accepts an inner-pipe bending radius at or above this system's smallest radius for the DN.
    /// The texts are those PDDRAW and PDEDIT have always shown for steel.
    /// </summary>
    public Result<double, AecError> CheckRadius(int dn, double value) =>
        MinRadius(dn)
            .ToResult(AecError.Drawing($"Ingen bukkeradius for DN {dn}."))
            .Ensure(_ => value > 0.0, AecError.Value("Radius skal være > 0."))
            .Ensure(
                minRadius => value >= minRadius - RadiusTolerance,
                minRadius => AecError.Value(
                    $"Radius {value:0.###} m er under min. elastisk bukkeradius for DN {dn} ({minRadius:0.###} m)."))
            .Map(_ => value);

    public string SupplyLayer(int dn) => $"FJV-FREM-{_layerToken}{dn}";

    public string ReturnLayer(int dn) => $"FJV-RETUR-{_layerToken}{dn}";
}
