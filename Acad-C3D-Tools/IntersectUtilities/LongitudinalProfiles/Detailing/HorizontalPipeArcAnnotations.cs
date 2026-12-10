using IntersectUtilities.UtilsCommon.Enums;

namespace IntersectUtilities.LongitudinalProfiles.Detailing;

internal static class HorizontalPipeArcAnnotations
{
    // Both ends and the centre must agree in alignment station, in metres.
    private const double StationTolerance = 2.0;

    internal readonly record struct Arc(
        PipeTypeEnum PipeType,
        PipeSystemEnum System,
        int Diameter,
        bool CounterclockwiseByStation,
        Annotation Label);

    internal readonly record struct Annotation(BendAnnotationSpan Span, double Radius, bool IsElastic);

    internal readonly record struct Pair(int Supply, int Return, Annotation Annotation);

    internal static IEnumerable<Pair> FindPairs(IReadOnlyList<Arc> arcs)
    {
        foreach (var (supply, returnIndex) in FindUnambiguousPairs(
            arcs, arc => arc.PipeType == PipeTypeEnum.Frem,
            arc => arc.PipeType == PipeTypeEnum.Retur, CanPair))
        {
            Annotation first = arcs[supply].Label;
            Annotation second = arcs[returnIndex].Label;
            if (first.IsElastic != second.IsElastic)
                continue;

            yield return new Pair(supply, returnIndex, new Annotation(
                first.Span.AverageWith(second.Span),
                (first.Radius + second.Radius) / 2,
                first.IsElastic));
        }
    }

    internal static IEnumerable<(int First, int Second)> FindUnambiguousPairs<T>(
        IReadOnlyList<T> items, Func<T, bool> isFirst, Func<T, bool> isSecond, Func<T, T, bool> canPair)
    {
        var secondIndices = Enumerable.Range(0, items.Count).Where(i => isSecond(items[i])).ToArray();
        var possiblePairs = new List<(int First, int Second)>();
        var candidateCounts = new int[items.Count];

        for (int first = 0; first < items.Count; first++)
        {
            if (!isFirst(items[first]))
                continue;

            foreach (int second in secondIndices)
            {
                if (!canPair(items[first], items[second]))
                    continue;

                possiblePairs.Add((first, second));
                candidateCounts[first]++;
                candidateCounts[second]++;
            }
        }

        return possiblePairs.Where(pair => candidateCounts[pair.First] == 1 && candidateCounts[pair.Second] == 1);
    }

    private static bool CanPair(Arc supply, Arc returnArc)
    {
        if (supply.System != returnArc.System || supply.Diameter != returnArc.Diameter ||
            supply.CounterclockwiseByStation != returnArc.CounterclockwiseByStation)
            return false;

        return HaveMatchingStations(supply.Label.Span, returnArc.Label.Span);
    }

    internal static bool HaveMatchingStations(BendAnnotationSpan first, BendAnnotationSpan second)
    {
        double overlap = Math.Min(first.EndStation, second.EndStation) - Math.Max(first.StartStation, second.StartStation);

        return overlap > 0 && overlap >= Math.Max(first.Length, second.Length) / 2
            && Math.Abs(first.StartStation - second.StartStation) <= StationTolerance
            && Math.Abs(first.EndStation - second.EndStation) <= StationTolerance
            && Math.Abs(first.Station - second.Station) <= StationTolerance;
    }
}
