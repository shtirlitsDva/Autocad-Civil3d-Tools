namespace IntersectUtilities.LongitudinalProfiles.Detailing;

internal readonly record struct BendAnnotationSpan(double StartStation, double EndStation, double Station)
{
    internal double Length => EndStation - StartStation;
    internal bool IsVisible => Length > Consts.Epsilon;

    internal static BendAnnotationSpan FromEndpoints(double first, double last, double anchor) =>
        new(Math.Min(first, last), Math.Max(first, last), anchor);

    internal BendAnnotationSpan AverageWith(BendAnnotationSpan other) => new(
        (StartStation + other.StartStation) / 2,
        (EndStation + other.EndStation) / 2,
        (Station + other.Station) / 2);

    internal BendAnnotationSpan ClipTo(double viewStart, double viewEnd)
    {
        double start = Math.Max(StartStation, viewStart);
        double end = Math.Max(start, Math.Min(EndStation, viewEnd));
        bool keepAnchor = start == StartStation && end == EndStation && Station > start && Station < end;
        return new BendAnnotationSpan(start, end, keepAnchor ? Station : (start + end) / 2);
    }
}
