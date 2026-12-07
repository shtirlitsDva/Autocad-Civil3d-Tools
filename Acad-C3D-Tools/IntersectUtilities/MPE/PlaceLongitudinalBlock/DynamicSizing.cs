using System.Globalization;

using Autodesk.AutoCAD.DatabaseServices;

using CSharpFunctionalExtensions;

using IntersectUtilities.UtilsCommon;

using Norsyn.AecPropertySets;

using Result = CSharpFunctionalExtensions.Result;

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

    // Only a guard against a table that takes every row number it is given; the search says so when it stops here.
    private const int ProbeLimit = 1000;

    /// <summary>What the search in one table found: whether a row holds every value, and what the report must add.</summary>
    private sealed record TableSearch(bool Settled, IReadOnlyList<string> Notes);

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

    /// <summary>The parameters whose value reads back as given.</summary>
    internal static List<SizeParameter> Holding(BlockReference br, IReadOnlyList<SizeParameter> parameters) =>
        parameters.Where(parameter => Reads(br, parameter)).ToList();

    /// <summary>
    /// Success when every parameter reads back as given, after a table row was chosen if needed. A failure names
    /// the parameters that do not, as they read after the search, and anything that stopped the search or kept a
    /// table from going back to the row it held.
    /// </summary>
    internal static UnitResult<AecError> Reconcile(BlockReference br, IReadOnlyList<SizeParameter> wanted)
    {
        if (Mismatches(br, wanted).Count == 0)
        {
            return UnitResult.Success<AecError>();
        }

        List<string> notes = [];
        foreach (string tableName in TableNames(br))
        {
            TableSearch search = SettleOnRow(br, tableName, wanted);
            if (search.Settled)
            {
                return UnitResult.Success<AecError>();
            }

            notes.AddRange(search.Notes);
        }

        List<string> mismatches = Mismatches(br, wanted);
        return mismatches.Count == 0
            ? UnitResult.Success<AecError>()
            : UnitResult.Failure(AecError.Drawing(string.Join("; ", mismatches.Concat(notes))));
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
    /// Tries the table's rows in order: its allowed values, or, when it names none, its row numbers. Settled on the
    /// first row where every parameter reads back as given; otherwise the table goes back to the row it held, and a
    /// refused return is a note.
    /// </summary>
    private static TableSearch SettleOnRow(BlockReference br, string tableName, IReadOnlyList<SizeParameter> wanted)
    {
        Maybe<DynamicBlockReferenceProperty> table = PropertyNamed(br, tableName);
        Maybe<object> held = table.Bind(property => Maybe.From(property.Value));

        TableSearch search = table.Bind(AllowedValues).Match(
            rows => new TableSearch(rows.Any(row => SetRow(br, tableName, row).IsSuccess && Satisfied(br, wanted)), []),
            () => Probe(br, tableName, held, wanted));

        if (search.Settled)
        {
            return search;
        }

        return held.Match(
            value => SetRow(br, tableName, value).Match(
                () => search,
                error => search with { Notes = [.. search.Notes, $"{tableName} kunne ikke sættes tilbage ({error.Message})"] }),
            () => search);
    }

    private static UnitResult<AecError> SetRow(BlockReference br, string tableName, object row) =>
        PropertyNamed(br, tableName)
            .ToResult(AecError.Drawing($"{br.RealName()} har ingen {tableName}"))
            .Bind(table => AutoCadCall.Do($"sæt {tableName}={row}", () => table.Value = row));

    /// <summary>Sets again the parameters the current row does not satisfy; true when every value then reads back.</summary>
    private static bool Satisfied(BlockReference br, IReadOnlyList<SizeParameter> wanted) =>
        wanted.Where(parameter => !Reads(br, parameter)).ToList().All(parameter => Set(br, parameter).IsSuccess) &&
        Mismatches(br, wanted).Count == 0;

    private static Maybe<List<object>> AllowedValues(DynamicBlockReferenceProperty table) =>
        AutoCadCall
            .Run($"læs rækkerne i {table.PropertyName}", () => table.GetAllowedValues())
            .Match(allowed => Maybe.From(allowed.ToList()), _ => Maybe<List<object>>.None)
            .Where(allowed => allowed.Count > 0);

    /// <summary>
    /// Row numbers 0, 1, 2 and on, of the type the table's value has, until AutoCAD refuses one or the table does
    /// not read back as it (the end of the table), or a number cannot be given as that type. Stopping at
    /// <see cref="ProbeLimit"/>, or at a number that cannot be given, is a note.
    /// </summary>
    private static TableSearch Probe(
        BlockReference br, string tableName, Maybe<object> held, IReadOnlyList<SizeParameter> wanted)
    {
        Type rowType = held
            .Map(value => value.GetType())
            .Where(type => typeof(IConvertible).IsAssignableFrom(type))
            .GetValueOrDefault(typeof(short));

        TableSearch unsettled = new(false, []);
        for (int index = 0; index < ProbeLimit; index++)
        {
            Maybe<TableSearch> end = RowNumber(index, rowType).Match(
                row => !Taken(br, tableName, row) ? Maybe.From(unsettled)
                    : Satisfied(br, wanted) ? Maybe.From(new TableSearch(true, []))
                    : Maybe<TableSearch>.None,
                error => Maybe.From(new TableSearch(false, [error.Message])));
            if (end.HasValue)
            {
                return end.GetValueOrDefault(unsettled);
            }
        }

        return new TableSearch(false, [$"{tableName}: ingen af de første {ProbeLimit} rækker giver værdierne"]);
    }

    /// <summary>True when AutoCAD takes the row and the table reads back as it.</summary>
    private static bool Taken(BlockReference br, string tableName, object row) =>
        SetRow(br, tableName, row).IsSuccess && ReadText(br, tableName).Match(
            actual => SameValue(actual, Convert.ToString(row, CultureInfo.InvariantCulture) ?? string.Empty),
            () => false);

    private static Result<object, AecError> RowNumber(int index, Type rowType)
    {
        try
        {
            return Result.Success<object, AecError>(Convert.ChangeType(index, rowType, CultureInfo.InvariantCulture));
        }
        catch (InvalidCastException exception)
        {
            return Result.Failure<object, AecError>(
                AecError.Drawing($"rækkenummer {index} kan ikke gives som {rowType.Name} ({exception.Message})"));
        }
        catch (OverflowException exception)
        {
            return Result.Failure<object, AecError>(
                AecError.Drawing($"rækkenummer {index} kan ikke gives som {rowType.Name} ({exception.Message})"));
        }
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
