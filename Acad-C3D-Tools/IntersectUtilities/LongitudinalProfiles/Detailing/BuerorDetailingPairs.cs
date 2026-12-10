using System.Globalization;

using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.Civil.DatabaseServices;

using CSharpFunctionalExtensions;

using IntersectUtilities.UtilsCommon;

using BlockReference = Autodesk.AutoCAD.DatabaseServices.BlockReference;

namespace IntersectUtilities.LongitudinalProfiles.Detailing;

internal sealed class BuerorDetailingPairs
{
    internal static BuerorDetailingPairs Empty { get; } = new();

    private readonly Dictionary<ObjectId, Label> sharedLabels = new();
    private readonly HashSet<ObjectId> suppressed = new();

    internal readonly record struct Label(
        BendAnnotationSpan Span, double Radius, double AngleRadians, double NominalLength)
    {
        internal string Text => $"Buerør V{AngleRadians * 180 / Math.PI:0.##}° R{Radius:0.##} L{NominalLength:0.##}";
    }

    internal readonly record struct Bend(
        double Diameter, double StartStation, double EndStation, double FirstOffset, double LastOffset,
        double Radius, double AngleRadians, double NominalLength)
    {
        internal BendAnnotationSpan Span => new(StartStation, EndStation, (StartStation + EndStation) / 2);
    }

    internal bool IsSuppressed(ObjectId id) => suppressed.Contains(id);

    internal Maybe<Label> GetSharedLabel(ObjectId id) => sharedLabels.TryGetValue(id, out var label)
        ? Maybe.From(label)
        : Maybe<Label>.None;

    internal static BuerorDetailingPairs Read(
        Alignment alignment, IEnumerable<BlockReference> blocks, Transaction sourceTransaction, int profileViewCount)
    {
        if (profileViewCount == 0)
            return Empty;

        var bends = new List<Bend>();
        var sources = new List<ObjectId>();

        foreach (BlockReference block in blocks)
        {
            if (block.RealName() is not ("BUEROR1" or "BUEROR2") || !block.IsDynamicBlock)
                continue;

            ReadBend(block).Tap(bend =>
            {
                bends.Add(bend);
                sources.Add(block.ObjectId);
            });
        }

        var result = new BuerorDetailingPairs();
        foreach (var (first, second, label) in FindPairs(bends))
        {
            result.sharedLabels.Add(sources[first], label);
            result.suppressed.Add(sources[second]);
        }
        return result;

        Maybe<Bend> ReadBend(BlockReference block)
        {
            using var collection = block.DynamicBlockReferencePropertyCollection;
            var properties = collection.Cast<DynamicBlockReferenceProperty>()
                .ToLookup(property => property.PropertyName, property => property.Value);
            if (!properties["System"].OfType<string>().Contains("Enkelt", StringComparer.OrdinalIgnoreCase))
                return Maybe<Bend>.None;

            string type = properties["Type"].OfType<string>().FirstOrDefault() ?? string.Empty;
            double diameter = int.TryParse(type, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedDiameter)
                ? parsedDiameter : properties["DN1"].OfType<double>().FirstOrDefault();
            double radius = properties["R"].OfType<double>().FirstOrDefault();
            double angle = properties["Vinkel"].OfType<double>().FirstOrDefault();
            double nominalLength = properties["L"].OfType<double>().FirstOrDefault();
            if (new[] { diameter, radius, angle, nominalLength }.Any(v => !double.IsFinite(v) || v <= 0))
                return Maybe<Bend>.None;

            var ports = ComponentPorts.Read(block, sourceTransaction);
            if (ports.Count != 2)
                return Maybe<Bend>.None;

            try
            {
                var first = alignment.GetStationOffset(ports[0].Position);
                var last = alignment.GetStationOffset(ports[1].Position);
                return Maybe.From(new Bend(diameter, Math.Min(first.Station, last.Station),
                    Math.Max(first.Station, last.Station), first.Offset, last.Offset, radius, angle, nominalLength));
            }
            catch (Autodesk.Civil.PointNotOnEntityException)
            {
                return Maybe<Bend>.None;
            }
        }
    }

    internal static IEnumerable<(int First, int Second, Label Label)> FindPairs(IReadOnlyList<Bend> bends)
    {
        foreach (var (first, second) in HorizontalPipeArcAnnotations.FindUnambiguousPairs(
            bends, b => b.FirstOffset < -Consts.Epsilon && b.LastOffset < -Consts.Epsilon,
            b => b.FirstOffset > Consts.Epsilon && b.LastOffset > Consts.Epsilon, CanPair))
        {
            Bend a = bends[first];
            Bend b = bends[second];
            yield return (first, second, new Label(a.Span.AverageWith(b.Span),
                (a.Radius + b.Radius) / 2, (a.AngleRadians + b.AngleRadians) / 2, a.NominalLength));
        }
    }

    private static bool CanPair(Bend first, Bend second) =>
        Math.Abs(first.Diameter - second.Diameter) <= Consts.Epsilon &&
        Math.Abs(first.NominalLength - second.NominalLength) <= Consts.Epsilon &&
        HorizontalPipeArcAnnotations.HaveMatchingStations(first.Span, second.Span);
}
