using System.Globalization;

using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

using CSharpFunctionalExtensions;

using IntersectUtilities.UtilsCommon;

using Norsyn.AecPropertySets;

using Result = CSharpFunctionalExtensions.Result;

namespace IntersectUtilities.MPE.PlaceLongitudinalBlock;

/// <summary>A size parameter set on a block: the dynamic property's name, the value given it, and the report's label.</summary>
internal sealed record SizeParameter(string Name, string Given, string Label);

/// <summary>
/// Brings a block's size parameters to the values they were given. A block driven by a block table moves to the
/// table's first row that matches the one value just set, so single sets in any order can leave an earlier value
/// changed: BØJN KDLR VERT v1 set to DN200 Enkelt S2 ends on its Twin S2 row (Serie set last) or its Enkelt S3 row
/// (System set last), never on its Enkelt S2 row (fact sheet bojn-kdlr-vert-v1). When a value does not read back as
/// given, the rows of the block's tables (dynamic properties named "Block Table…") are set directly, one by one,
/// until a row gives every value and leaves every other dynamic property as it was. Fact sheet
/// bojn-kdlr-vert-v1-table: Block Table1 is an Int16 row number with no allowed values; rows 0–5 are accepted and
/// row 6 on refused; a row set changes only System and Serie, and Type is not a column.
/// </summary>
internal static class DynamicSizing
{
    private const string BlockTablePrefix = "Block Table";

    /// <summary>
    /// The integral types a row number can have, with its conversion. Rows are numbered from 0 and end at the first
    /// one AutoCAD refuses (fact sheet bojn-kdlr-vert-v1-table §2); the range of short, Block Table1's type, bounds
    /// the numbers tried in any case.
    /// </summary>
    private static readonly IReadOnlyList<(Type Type, Func<int, object> From)> RowNumberTypes =
    [
        (typeof(short), number => (short)number),
        (typeof(int), number => number),
        (typeof(long), number => (long)number),
        (typeof(ushort), number => (ushort)number),
        (typeof(uint), number => (uint)number),
        (typeof(ulong), number => (ulong)number),
    ];

    /// <summary>
    /// The rows of a table to try, in order, how the warning names them, and whether a refused row is past the
    /// table's end: so for row numbers (fact sheet bojn-kdlr-vert-v1-table §2), not for the table's own list of
    /// allowed values, where a refusal is only that value's.
    /// </summary>
    private sealed record Rows(IEnumerable<object> Values, string Description, bool EndsAtRefusal);

    /// <summary>A row AutoCAD refused, and what it said.</summary>
    private sealed record Refusal(object Row, string Message);

    /// <summary>
    /// A search through one table's rows so far: how many rows were set, the row it settled on, if it has, and the
    /// rows AutoCAD refused.
    /// </summary>
    private sealed record Search(int Tried, Maybe<object> SettledOn, IReadOnlyList<Refusal> Refusals)
    {
        internal static readonly Search Start = new(0, Maybe<object>.None, []);

        internal bool Settled => SettledOn.Match(_ => true, () => false);

        internal bool Ended(Rows rows) => Settled || (rows.EndsAtRefusal && Refusals.Count > 0);
    }

    /// <summary>A dynamic property the catalogue does not set, by its place in the collection, with the value it had.</summary>
    private sealed record Other(int Index, string Name, Maybe<object> Before);

    /// <summary>What the search in one table found: whether a row holds every value, and what the warning must add.</summary>
    private sealed record TableOutcome(bool Settled, IReadOnlyList<string> Notes);

    internal static Maybe<DynamicBlockReferenceProperty> PropertyNamed(BlockReference br, string name) =>
        Properties(br).TryFirst(property => property.PropertyName == name);

    internal static UnitResult<AecError> Set(BlockReference br, SizeParameter parameter) =>
        PropertyNamed(br, parameter.Name)
            .ToResult(AecError.Drawing($"{br.RealName()} har ingen parameter {parameter.Name}"))
            .Bind(property => AutoCadCall.Do(
                $"sæt {parameter.Name}={parameter.Given}", () => property.Value = parameter.Given));

    /// <summary>The parameters whose value reads back as given.</summary>
    internal static List<SizeParameter> Holding(BlockReference br, IReadOnlyList<SizeParameter> parameters) =>
        parameters.Where(parameter => Reads(br, parameter)).ToList();

    /// <summary>
    /// Success when every parameter reads back as given, after a table row was chosen if needed. A failure names
    /// each parameter that does not, as it reads after the search (its value and the value given), what each table
    /// search tried and where it ended, and any other dynamic property the search left changed.
    /// </summary>
    internal static UnitResult<AecError> Reconcile(BlockReference br, IReadOnlyList<SizeParameter> wanted)
    {
        if (Mismatches(br, wanted).Count == 0)
        {
            return UnitResult.Success<AecError>();
        }

        // Taken after the sets: a value the catalogue sets may move others (Type moves R), and that is as before.
        List<Other> others = Others(br, wanted);

        List<string> notes = [];
        foreach (string tableName in TableNames(br))
        {
            TableOutcome outcome = SettleOnRow(br, tableName, wanted, others);
            if (outcome.Settled)
            {
                return UnitResult.Success<AecError>();
            }

            notes.AddRange(outcome.Notes);
        }

        if (notes.Count == 0)
        {
            notes.Add($"blokken har ingen {BlockTablePrefix}-parameter at søge i");
        }

        List<string> changed = Changed(br, others);
        List<string> mismatches = Mismatches(br, wanted);
        return mismatches.Count == 0 && changed.Count == 0
            ? UnitResult.Success<AecError>()
            : UnitResult.Failure(AecError.Drawing(string.Join("; ", mismatches.Concat(notes).Concat(changed))));
    }

    private static List<DynamicBlockReferenceProperty> Properties(BlockReference br) =>
        br.IsDynamicBlock
            ? br.DynamicBlockReferencePropertyCollection.Cast<DynamicBlockReferenceProperty>().ToList()
            : [];

    private static List<string> Mismatches(BlockReference br, IReadOnlyList<SizeParameter> wanted) =>
        wanted
            .Select(parameter => ReadText(br, parameter.Name).Match(
                actual => SameText(actual, parameter.Given)
                    ? Maybe<string>.None
                    : Maybe.From($"{parameter.Name} er {actual}, forventet {parameter.Given}"),
                () => Maybe.From($"{parameter.Name} kan ikke læses, forventet {parameter.Given}")))
            .Choose()
            .ToList();

    private static List<string> TableNames(BlockReference br) =>
        Properties(br)
            .Select(property => property.PropertyName)
            .Where(IsTable)
            .Distinct()
            .ToList();

    private static bool IsTable(string name) => name.StartsWith(BlockTablePrefix, StringComparison.Ordinal);

    /// <summary>Every dynamic property but the tables and the parameters the catalogue sets, with its value now.</summary>
    private static List<Other> Others(BlockReference br, IReadOnlyList<SizeParameter> wanted) =>
        Properties(br)
            .Select((property, index) => (Property: property, Index: index))
            .Where(x => !IsTable(x.Property.PropertyName) && wanted.All(parameter => parameter.Name != x.Property.PropertyName))
            .Select(x => new Other(x.Index, x.Property.PropertyName, Maybe.From(x.Property.Value)))
            .ToList();

    /// <summary>The other dynamic properties whose value is no longer the one they had.</summary>
    private static List<string> Changed(BlockReference br, IReadOnlyList<Other> others)
    {
        List<DynamicBlockReferenceProperty> now = Properties(br);
        return others
            .Select(other => (Other: other, Now: Maybe.From(now[other.Index].Value)))
            .Where(x => !SameValue(x.Now, x.Other.Before))
            .Select(x => $"{x.Other.Name} er {Text(x.Now)}, var {Text(x.Other.Before)}")
            .ToList();
    }

    /// <summary>
    /// Sets the table's rows directly, in order, until one gives every value and changes no other dynamic property,
    /// or AutoCAD refuses a row number: past the last row of a numbered table that is its end. A refused allowed
    /// value is noted, and the search goes on. Otherwise the table goes back to the row it held.
    /// </summary>
    private static TableOutcome SettleOnRow(
        BlockReference br, string tableName, IReadOnlyList<SizeParameter> wanted, IReadOnlyList<Other> others)
    {
        Maybe<DynamicBlockReferenceProperty> table = PropertyNamed(br, tableName);
        Maybe<object> held = table.Bind(property => Maybe.From(property.Value));

        return RowsOf(br, table, held, tableName).Match(
            rows =>
            {
                Search search = Search.Start;
                foreach (object row in rows.Values)
                {
                    if (search.Ended(rows))
                    {
                        break;
                    }

                    search = TryRow(br, tableName, row, wanted, others, search);
                }

                return search.Settled
                    ? new TableOutcome(true, [])
                    : new TableOutcome(false, [Unsettled(tableName, rows, search), .. Restore(br, tableName, held)]);
            },
            error => new TableOutcome(false, [error.Message]));
    }

    private static Search TryRow(
        BlockReference br,
        string tableName,
        object row,
        IReadOnlyList<SizeParameter> wanted,
        IReadOnlyList<Other> others,
        Search done) =>
        SetRow(br, tableName, row).Match(
            () => done with
            {
                Tried = done.Tried + 1,
                SettledOn = Mismatches(br, wanted).Count == 0 && Changed(br, others).Count == 0
                    ? Maybe.From(row)
                    : Maybe<object>.None,
            },
            error => done with { Refusals = [.. done.Refusals, new Refusal(row, error.Message)] });

    private static string Unsettled(string tableName, Rows rows, Search search) =>
        $"{tableName}: {search.Tried} rækker afprøvet ({rows.Description}), ingen giver værdierne uden at ændre andet" +
        string.Concat(search.Refusals.Select(refusal => $"; række {refusal.Row} afvist ({refusal.Message})"));

    /// <summary>The table back on the row it held; a refusal is a note.</summary>
    private static IEnumerable<string> Restore(BlockReference br, string tableName, Maybe<object> held) =>
        held.Match(
            value => SetRow(br, tableName, value).Match(
                () => Array.Empty<string>(),
                error => new[] { $"{tableName} kunne ikke sættes tilbage ({error.Message})" }),
            () => Array.Empty<string>());

    private static UnitResult<AecError> SetRow(BlockReference br, string tableName, object row) =>
        PropertyNamed(br, tableName)
            .ToResult(AecError.Drawing($"{br.RealName()} har ingen {tableName}"))
            .Bind(table => AutoCadCall.Do($"sæt {tableName}={row}", () => table.Value = row));

    /// <summary>
    /// The table's allowed values; when it names none, or AutoCAD will not give them, its row numbers from 0. A
    /// failure says why no row is tried.
    /// </summary>
    private static Result<Rows, AecError> RowsOf(
        BlockReference br, Maybe<DynamicBlockReferenceProperty> table, Maybe<object> held, string tableName) =>
        table
            .ToResult(AecError.Drawing($"{br.RealName()} har ingen {tableName}"))
            .Bind(property => AutoCadCall
                .Run($"læs rækkerne i {tableName}", () => property.GetAllowedValues().ToList())
                .Match(
                    allowed => allowed.Count > 0
                        ? Result.Success<Rows, AecError>(new Rows(allowed, $"{allowed.Count} tilladte værdier", false))
                        : RowNumbers(held, tableName, "ingen tilladte værdier"),
                    error => RowNumbers(held, tableName, $"tilladte værdier kunne ikke læses: {error.Message}")));

    /// <summary>Row numbers from 0, of the integral type the table's value has.</summary>
    private static Result<Rows, AecError> RowNumbers(Maybe<object> held, string tableName, string why) =>
        held
            .ToResult(AecError.Drawing($"{tableName} har ingen værdi ({why}); ingen række afprøvet"))
            .Bind(value => RowNumberTypes
                .TryFirst(entry => entry.Type == value.GetType())
                .ToResult(AecError.Drawing(
                    $"{tableName} er {value.GetType().Name}, ikke et rækkenummer ({why}); ingen række afprøvet")))
            .Map(entry => new Rows(
                Enumerable.Range(0, short.MaxValue + 1).Select(entry.From),
                $"rækkenummer fra 0, {why}",
                true));

    private static bool Reads(BlockReference br, SizeParameter parameter) =>
        ReadText(br, parameter.Name).Match(actual => SameText(actual, parameter.Given), () => false);

    private static Maybe<string> ReadText(BlockReference br, string name) =>
        PropertyNamed(br, name).Bind(property => Maybe.From(property.Value)).Map(TextOf);

    private static string TextOf(object value) => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;

    private static string Text(Maybe<object> value) => value.Match(TextOf, () => "(ingen)");

    /// <summary>Equal as numbers or points within 1e-9, or as text ignoring case.</summary>
    private static bool SameValue(Maybe<object> now, Maybe<object> before) =>
        now.Match(
            a => before.Match(b => (a, b) switch
            {
                (double x, double y) => Math.Abs(x - y) < 1e-9,
                (Point3d p, Point3d q) => p.DistanceTo(q) < 1e-9,
                _ => SameText(TextOf(a), TextOf(b)),
            }, () => false),
            () => before.Match(_ => false, () => true));

    /// <summary>Equal as text, ignoring case, or equal as numbers.</summary>
    private static bool SameText(string actual, string wanted) =>
        string.Equals(actual.Trim(), wanted.Trim(), StringComparison.OrdinalIgnoreCase) ||
        (double.TryParse(actual, NumberStyles.Float, CultureInfo.InvariantCulture, out double a) &&
         double.TryParse(wanted, NumberStyles.Float, CultureInfo.InvariantCulture, out double w) &&
         Math.Abs(a - w) < 1e-9);
}
