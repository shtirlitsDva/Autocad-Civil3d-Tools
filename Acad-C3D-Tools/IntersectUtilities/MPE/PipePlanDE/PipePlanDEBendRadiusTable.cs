using CSharpFunctionalExtensions;

namespace IntersectUtilities.MPE.PipePlanDE;

/// <summary>
/// Minimum elastic bending radius (metres) of the steel medium pipe, keyed by nominal
/// DN. Only the steel pipe bends elastically, so this is the physical floor on how
/// tight a corner can be drawn. PDDRAW applies it to the INNER pipe of a bend; the
/// centreline and outer pipe radii are derived from it by the ± half-spacing offset
/// (see <see cref="PipePlanDEGeometryBuilder"/>).
///
/// Transcribed from the manufacturer's "Min. elastisk bukkeradius" table, which is
/// indexed by steel outer diameter (26.9 mm = DN20 … 508 mm = DN500). The DN20 row
/// (13 m) is omitted because DN20 is not a PDDRAW drawing size; DN600 has no published
/// value and uses 305 m. Every DN of <see cref="PipePlanDEStandardTable.Rows"/>
/// is covered, so an Isoplus size never lacks a radius.
/// </summary>
internal static class PipePlanDEBendRadiusTable
{
    private static readonly IReadOnlyDictionary<int, double> _radii = new Dictionary<int, double>
    {
        [25] = 17.0,
        [32] = 21.0,
        [40] = 24.0,
        [50] = 30.0,
        [65] = 38.0,
        [80] = 44.0,
        [100] = 57.0,
        [125] = 70.0,
        [150] = 84.0,
        [200] = 110.0,
        [250] = 137.0,
        [300] = 162.0,
        [350] = 178.0,
        [400] = 203.0,
        [450] = 229.0,
        [500] = 254.0,
        [600] = 305.0,
    };

    /// <summary>Minimum elastic bending radius in metres for the steel medium pipe of
    /// the given nominal DN.</summary>
    public static Maybe<double> MinRadius(int dn) =>
        _radii.TryGetValue(dn, out double rMinMetres) ? Maybe.From(rMinMetres) : Maybe<double>.None;
}
