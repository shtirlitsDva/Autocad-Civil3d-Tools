using System.Globalization;

using Autodesk.AutoCAD.DatabaseServices;

using CSharpFunctionalExtensions;

using IntersectUtilities.UtilsCommon;

using Norsyn.AecPropertySets;

namespace IntersectUtilities.MPE.PlaceLongitudinalBlock;

/// <summary>A size parameter set on a block: the dynamic property's name, the value given it, and the report's label.</summary>
internal sealed record SizeParameter(string Name, string Value, string Label);

/// <summary>
/// Brings a block's size parameters to the values they were given. A block driven by a block table moves to the
/// table's first row that matches the one value just set, so single sets in any order can leave an earlier value
/// changed: BØJN KDLR VERT v1 set to DN200 Enkelt S2 ends on its Twin S2 row (Serie set last) or its Enkelt S3 row
/// (System set last), never on its Enkelt S2 row. When a value does not read back as given, every row of the
/// block's tables is tried, each followed by the sets that row did not satisfy, until all values read back as given.
/// </summary>
internal static class DynamicSizing
{
    private const string BlockTablePrefix = "Block Table";

    // Rows tried when a table names no allowed values.
    private const int ProbedRows = 32;

    internal static Maybe<DynamicBlockReferenceProperty> PropertyNamed(BlockReference br, string name) =>
        br.IsDynamicBlock
            ? br.DynamicBlockReferencePropertyCollection
                .Cast<DynamicBlockReferenceProperty>()
                .TryFirst(property => property.PropertyName == name)
            : Maybe<DynamicBlockReferenceProperty>.None;

    internal static UnitResult<AecError> Set(BlockReference br, SizeParameter parameter) =>
        PropertyNamed(br, parameter.Name)
            .ToResult(AecError.Drawing($"{br.RealName()} har ingen parameter {parameter.Name}"))
            .Bind(property => AutoCadCall.Do(
                $"sæt {parameter.Name}={parameter.Value}", () => property.Value = parameter.Value));

    /// <summary>
    /// Success when every parameter reads back as given, after a table row was chosen if needed. A failure names
    /// the parameters that did not, as they read before the search; the tables are then left on the rows they held.
    /// </summary>
    internal static UnitResult<AecError> Reconcile(BlockReference br, IReadOnlyList<SizeParameter> wanted)
    {
        List<string> mismatches = Mismatches(br, wanted);
        if (mismatches.Count == 0)
        {
            return UnitResult.Success<AecError>();
        }

        return TableNames(br).Any(table => SettleOnRow(br, table, wanted))
            ? UnitResult.Success<AecError>()
            : UnitResult.Failure(AecError.Drawing(string.Join("; ", mismatches)));
    }

    private static List<string> Mismatches(BlockReference br, IReadOnlyList<SizeParameter> wanted) =>
        wanted
            .Select(parameter => ReadText(br, parameter.Name).Match(
                actual => SameValue(actual, parameter.Value)
                    ? Maybe<string>.None
                    : Maybe.From($"{parameter.Name} er {actual}, forventet {parameter.Value}"),
                () => Maybe.From($"{parameter.Name} kan ikke læses, forventet {parameter.Value}")))
            .Choose()
            .ToList();

    private static List<string> TableNames(BlockReference br) =>
        br.DynamicBlockReferencePropertyCollection
            .Cast<DynamicBlockReferenceProperty>()
            .Select(property => property.PropertyName)
            .Where(name => name.StartsWith(BlockTablePrefix, StringComparison.Ordinal))
            .Distinct()
            .ToList();

    /// <summary>
    /// Tries the table's rows in order; on each, sets again the parameters it did not satisfy. True on the first row
    /// where every parameter reads back as given. Otherwise the table goes back to the row it held, and false.
    /// </summary>
    private static bool SettleOnRow(BlockReference br, string tableName, IReadOnlyList<SizeParameter> wanted)
    {
        Maybe<object> held = PropertyNamed(br, tableName).Bind(table => Maybe.From(table.Value));

        foreach (object row in RowsOf(br, tableName))
        {
            bool rowSet = PropertyNamed(br, tableName)
                .ToResult(AecError.Drawing($"{br.RealName()} har ingen {tableName}"))
                .Bind(table => AutoCadCall.Do($"sæt {tableName}={row}", () => table.Value = row))
                .IsSuccess;

            if (rowSet &&
                wanted.Where(parameter => !Reads(br, parameter)).ToList().All(parameter => Set(br, parameter).IsSuccess) &&
                Mismatches(br, wanted).Count == 0)
            {
                return true;
            }
        }

        // Best effort: the block is reported unsized either way, with the values it read before the search.
        held.Tap(value => PropertyNamed(br, tableName).Tap(table =>
            AutoCadCall.Do($"sæt {tableName}={value} tilbage", () => table.Value = value)));
        return false;
    }

    /// <summary>The table's allowed values; when it names none, row numbers 0 to 31 of the type its value has.</summary>
    private static List<object> RowsOf(BlockReference br, string tableName) =>
        PropertyNamed(br, tableName).Match(
            table => AllowedValues(table).Match(allowed => allowed, () => ProbedRowValues(table)),
            () => new List<object>());

    private static Maybe<List<object>> AllowedValues(DynamicBlockReferenceProperty table) =>
        AutoCadCall
            .Run($"læs rækkerne i {table.PropertyName}", () => table.GetAllowedValues())
            .Match(allowed => Maybe.From(allowed.ToList()), _ => Maybe<List<object>>.None)
            .Where(allowed => allowed.Count > 0);

    private static List<object> ProbedRowValues(DynamicBlockReferenceProperty table)
    {
        Type rowType = Maybe.From(table.Value)
            .Map(value => value.GetType())
            .Where(type => typeof(IConvertible).IsAssignableFrom(type))
            .GetValueOrDefault(typeof(short));
        return Enumerable.Range(0, ProbedRows)
            .Select(index => Convert.ChangeType(index, rowType, CultureInfo.InvariantCulture))
            .ToList();
    }

    private static bool Reads(BlockReference br, SizeParameter parameter) =>
        ReadText(br, parameter.Name).Match(actual => SameValue(actual, parameter.Value), () => false);

    private static Maybe<string> ReadText(BlockReference br, string name) =>
        PropertyNamed(br, name)
            .Bind(property => Maybe.From(property.Value))
            .Map(value => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty);

    /// <summary>Equal as text, ignoring case, or equal as numbers.</summary>
    private static bool SameValue(string actual, string wanted) =>
        string.Equals(actual.Trim(), wanted.Trim(), StringComparison.OrdinalIgnoreCase) ||
        (double.TryParse(actual, NumberStyles.Float, CultureInfo.InvariantCulture, out double a) &&
         double.TryParse(wanted, NumberStyles.Float, CultureInfo.InvariantCulture, out double w) &&
         Math.Abs(a - w) < 1e-9);
}
