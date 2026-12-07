using System.Globalization;

using Autodesk.AutoCAD.DatabaseServices;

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
/// (System set last), never on its Enkelt S2 row. When a value does not read back as given, every row of the
/// block's tables (dynamic properties named "Block Table…") is tried, each followed by the sets that row did not
/// satisfy, until all values read back as given.
/// </summary>
internal static class DynamicSizing
{
    private const string BlockTablePrefix = "Block Table";

    // A table that names no allowed values is scanned over these row numbers, every one of them: a refused number
    // does not end the scan, so numbering from 1 and gaps are covered. The bound keeps the scan to one set per
    // number, once per block whose values do not hold, and the warning names it, so a longer table shows there.
    private const int ScannedRowNumbers = 256;

    /// <summary>The integral types a row number can have, each holding every scanned number, with its conversion.</summary>
    private static readonly IReadOnlyList<(Type Type, Func<int, object> From)> RowNumberTypes =
    [
        (typeof(short), number => (short)number),
        (typeof(int), number => number),
        (typeof(long), number => (long)number),
        (typeof(ushort), number => (ushort)number),
        (typeof(uint), number => (uint)number),
        (typeof(ulong), number => (ulong)number),
    ];

    /// <summary>The rows of a table to try, and how the warning names them.</summary>
    private sealed record Rows(IReadOnlyList<object> Values, string Description);

    /// <summary>
    /// A search through one table's rows so far: settled, and, counted apart, the rows AutoCAD refused and the size
    /// parameters it refused to set again on a row it took, each with the first refusal.
    /// </summary>
    private sealed record Search(
        bool Settled, int RowsRefused, Maybe<string> FirstRowRefusal, int ResetsRefused, Maybe<string> FirstResetRefusal)
    {
        internal static readonly Search Start = new(false, 0, Maybe<string>.None, 0, Maybe<string>.None);

        internal string Refusals =>
            $"{RowsRefused} rækker afvist{First(FirstRowRefusal)}, " +
            $"{ResetsRefused} gensætninger af størrelsesparametrene afvist{First(FirstResetRefusal)}";

        private static string First(Maybe<string> refusal) =>
            refusal.Match(first => $" (første: {first})", () => string.Empty);
    }

    /// <summary>What the search in one table found: whether a row holds every value, and what the warning must add.</summary>
    private sealed record TableOutcome(bool Settled, IReadOnlyList<string> Notes);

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
                $"sæt {parameter.Name}={parameter.Given}", () => property.Value = parameter.Given));

    /// <summary>The parameters whose value reads back as given.</summary>
    internal static List<SizeParameter> Holding(BlockReference br, IReadOnlyList<SizeParameter> parameters) =>
        parameters.Where(parameter => Reads(br, parameter)).ToList();

    /// <summary>
    /// Success when every parameter reads back as given, after a table row was chosen if needed. A failure names
    /// each parameter that does not, as it reads after the search (its value and the value given), and what each
    /// table search tried.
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
            TableOutcome outcome = SettleOnRow(br, tableName, wanted);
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

        List<string> mismatches = Mismatches(br, wanted);
        return mismatches.Count == 0
            ? UnitResult.Success<AecError>()
            : UnitResult.Failure(AecError.Drawing(string.Join("; ", mismatches.Concat(notes))));
    }

    private static List<string> Mismatches(BlockReference br, IReadOnlyList<SizeParameter> wanted) =>
        wanted
            .Select(parameter => ReadText(br, parameter.Name).Match(
                actual => SameValue(actual, parameter.Given)
                    ? Maybe<string>.None
                    : Maybe.From($"{parameter.Name} er {actual}, forventet {parameter.Given}"),
                () => Maybe.From($"{parameter.Name} kan ikke læses, forventet {parameter.Given}")))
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
    /// Tries the table's rows in order, each followed by the sets it did not satisfy; settled on the first row where
    /// every parameter reads back as given. Otherwise the table goes back to the row it held, and the notes say what
    /// was tried, how many sets AutoCAD refused (with the first refusal), and a refused return.
    /// </summary>
    private static TableOutcome SettleOnRow(BlockReference br, string tableName, IReadOnlyList<SizeParameter> wanted)
    {
        Maybe<DynamicBlockReferenceProperty> table = PropertyNamed(br, tableName);
        Maybe<object> held = table.Bind(property => Maybe.From(property.Value));

        return RowsOf(br, table, held, tableName).Match(
            rows =>
            {
                Search search = rows.Values.Aggregate(
                    Search.Start,
                    (done, row) => done.Settled ? done : TryRow(br, tableName, row, wanted, done));
                return search.Settled
                    ? new TableOutcome(true, [])
                    : new TableOutcome(false,
                    [
                        $"{tableName}: {rows.Description} afprøvet, {search.Refusals}; ingen giver værdierne",
                        .. Restore(br, tableName, held),
                    ]);
            },
            error => new TableOutcome(false, [error.Message]));
    }

    /// <summary>Sets the table to the row, then sets again the parameters the row does not satisfy.</summary>
    private static Search TryRow(
        BlockReference br, string tableName, object row, IReadOnlyList<SizeParameter> wanted, Search done) =>
        SetRow(br, tableName, row).Match(
            () => wanted.Where(parameter => !Reads(br, parameter)).ToList().Each(parameter => Set(br, parameter)).Match(
                () => done with { Settled = Mismatches(br, wanted).Count == 0 },
                error => done with
                {
                    ResetsRefused = done.ResetsRefused + 1,
                    FirstResetRefusal = KeepFirst(done.FirstResetRefusal, error.Message),
                }),
            error => done with
            {
                RowsRefused = done.RowsRefused + 1,
                FirstRowRefusal = KeepFirst(done.FirstRowRefusal, error.Message),
            });

    private static Maybe<string> KeepFirst(Maybe<string> first, string message) =>
        first.Match(kept => Maybe.From(kept), () => Maybe.From(message));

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
    /// The table's allowed values; when it names none, or AutoCAD will not give them, its row numbers. A failure says
    /// why no row is tried.
    /// </summary>
    private static Result<Rows, AecError> RowsOf(
        BlockReference br, Maybe<DynamicBlockReferenceProperty> table, Maybe<object> held, string tableName) =>
        table
            .ToResult(AecError.Drawing($"{br.RealName()} har ingen {tableName}"))
            .Bind(property => AutoCadCall
                .Run($"læs rækkerne i {tableName}", () => property.GetAllowedValues().ToList())
                .Match(
                    allowed => allowed.Count > 0
                        ? Result.Success<Rows, AecError>(new Rows(allowed, $"{allowed.Count} tilladte værdier"))
                        : RowNumbers(held, tableName, "ingen tilladte værdier"),
                    error => RowNumbers(held, tableName, $"tilladte værdier kunne ikke læses: {error.Message}")));

    /// <summary>Row numbers 0 to <see cref="ScannedRowNumbers"/> - 1, of the integral type the table's value has.</summary>
    private static Result<Rows, AecError> RowNumbers(Maybe<object> held, string tableName, string why) =>
        held
            .ToResult(AecError.Drawing($"{tableName} har ingen værdi ({why}); ingen række afprøvet"))
            .Bind(value => RowNumberTypes
                .TryFirst(entry => entry.Type == value.GetType())
                .ToResult(AecError.Drawing(
                    $"{tableName} er {value.GetType().Name}, ikke et rækkenummer ({why}); ingen række afprøvet")))
            .Map(entry => new Rows(
                Enumerable.Range(0, ScannedRowNumbers).Select(entry.From).ToList(),
                $"rækkenummer 0–{ScannedRowNumbers - 1} ({why})"));

    private static bool Reads(BlockReference br, SizeParameter parameter) =>
        ReadText(br, parameter.Name).Match(actual => SameValue(actual, parameter.Given), () => false);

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
