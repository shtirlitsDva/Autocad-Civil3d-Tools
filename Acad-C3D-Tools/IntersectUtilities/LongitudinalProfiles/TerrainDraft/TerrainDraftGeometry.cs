using CSharpFunctionalExtensions;
using Google.OrTools.LinearSolver;
using Norsyn.AecPropertySets;
using Results = CSharpFunctionalExtensions.Result;

namespace IntersectUtilities.LongitudinalProfiles.TerrainDraft;

internal readonly record struct TerrainDraftPoint(double Station, double Elevation);
internal readonly record struct TerrainDraftSize(double Start, double End, double Radius);
internal readonly record struct TerrainDraftCover(double Station, double Depth);
internal sealed record TerrainDraftPlan(TerrainDraftPoint[][] CentrelineParts, TerrainDraftCover WorstCover);

internal static class TerrainDraftGeometry
{
    internal const double MinimumCover = 0.60;
    internal const double LegacyBreakTolerance = 0.05;
    private const double LegacySampleSpacing = 0.10;
    private const double StationEpsilon = 1e-8;
    private const double CoverPad = 1e-6;

    private readonly record struct FitRange(double Start, double End, TerrainDraftSize Pipe);
    private readonly record struct CasingContact(double CentreStation, TerrainDraftCover Cover);

    internal static Result<TerrainDraftPlan, AecError> Plan(TerrainDraftPoint[] soil, TerrainDraftSize[] sizes,
        double start, double end, Func<TerrainDraftPoint[], IEnumerable<double>> reduceLegacySamples)
    {
        if (soil.Length < 2 || soil.Any(p => !double.IsFinite(p.Station) || !double.IsFinite(p.Elevation)) ||
            Enumerable.Range(1, soil.Length - 1).Any(i => soil[i].Station - soil[i - 1].Station <= StationEpsilon) ||
            !double.IsFinite(start) || !double.IsFinite(end) || end - start <= StationEpsilon ||
            start < soil[0].Station || end > soil[^1].Station)
            return Failure<TerrainDraftPlan>("The selected range needs a continuous soil profile with increasing stations.");

        return ReadSizes(sizes, start, end).Bind(ranges =>
        {
            var parts = ranges.Select(range =>
                FitWeighted(soil, LegacyBreaks(soil, range, reduceLegacySamples), range.Pipe.Radius));
            return parts.Combine(errors => errors.First()).Bind(fitted =>
            {
                var axes = fitted.ToArray();
                var worst = axes.SelectMany((axis, i) => axis.Zip(axis.Skip(1),
                    (a, b) => SegmentCover(soil, a, b, ranges[i].Pipe.Radius))).MinBy(cover => cover.Depth);
                return double.IsFinite(worst.Depth) && worst.Depth >= MinimumCover
                    ? Results.Success<TerrainDraftPlan, AecError>(new(axes, worst))
                    : Failure<TerrainDraftPlan>("The casing could not be verified against the soil profile.");
            });
        });
    }

    private static double[] LegacyBreaks(TerrainDraftPoint[] soil, FitRange range,
        Func<TerrainDraftPoint[], IEnumerable<double>> reduce)
    {
        // Keep the original pipe range's sampling grid, including where the view clips that range.
        // Only sample where soil exists. The fitted pipe uses the actual range endpoints.
        double origin = range.Pipe.Start;
        int first = Math.Max(0, (int)Math.Ceiling((soil[0].Station - origin - StationEpsilon) / LegacySampleSpacing));
        int last = (int)Math.Floor((Math.Min(range.Pipe.End, soil[^1].Station) - origin + StationEpsilon) / LegacySampleSpacing);
        if (last - first < 2) return [range.Start, range.End];

        var samples = new TerrainDraftPoint[last - first + 1];
        for (int i = first; i <= last; i++)
        {
            double station = Math.Clamp(origin + i * LegacySampleSpacing, soil[0].Station, soil[^1].Station);
            samples[i - first] = new(station, At(soil, station));
        }

        return reduce(samples).Skip(1).SkipLast(1)
            .Where(station => station > range.Start + StationEpsilon && station < range.End - StationEpsilon)
            .Prepend(range.Start).Append(range.End).ToArray();
    }

    private static Result<TerrainDraftPoint[], AecError> FitWeighted(TerrainDraftPoint[] soil, double[] stations, double radius)
    {
        using var solver = Solver.CreateSolver("GLOP");
        if (solver is null) return Failure<TerrainDraftPoint[]>("The GLOP linear solver is unavailable.");
        solver.SetSolverSpecificParametersAsString("primal_feasibility_tolerance: 1e-9");

        double datum = At(soil, stations[0]);
        var heights = stations.Select(station => solver.MakeNumVar(double.NegativeInfinity,
            At(soil, station) - datum - MinimumCover - radius - CoverPad, "")).ToArray();
        var objective = solver.Objective();
        for (int i = 0; i < heights.Length; i++)
        {
            double left = stations[Math.Max(0, i - 1)];
            double right = stations[Math.Min(heights.Length - 1, i + 1)];
            objective.SetCoefficient(heights[i], (right - left) / 2);
        }
        objective.SetMaximization();

        for (int iteration = 0; iteration < 40; iteration++)
        {
            var status = solver.Solve();
            if (status != Solver.ResultStatus.OPTIMAL)
                return Failure<TerrainDraftPoint[]>($"Could not solve the weighted terrain draft ({status}).");

            var points = stations.Select((station, i) => new TerrainDraftPoint(station, datum + heights[i].SolutionValue())).ToArray();
            bool addedConstraint = false;
            for (int i = 1; i < points.Length; i++)
            {
                var a = points[i - 1];
                var b = points[i];
                var contact = FindContact(soil, a, b, radius);
                if (contact.Cover.Depth >= MinimumCover + CoverPad / 2) continue;

                // At this contact the casing offset is fixed. The axis height is a linear
                // combination of the two vertex heights, so every feasible draft obeys this bound.
                double station = contact.CentreStation;
                double fraction = (station - a.Station) / (b.Station - a.Station);
                double ceiling = Interpolate(a, b, station) - datum + contact.Cover.Depth - MinimumCover - CoverPad;
                var constraint = solver.MakeConstraint(double.NegativeInfinity, ceiling);
                constraint.SetCoefficient(heights[i - 1], 1 - fraction);
                constraint.SetCoefficient(heights[i], fraction);
                addedConstraint = true;
            }
            if (!addedConstraint) return Results.Success<TerrainDraftPoint[], AecError>(points);
        }

        return Failure<TerrainDraftPoint[]>("The weighted terrain draft did not converge to the required casing cover.");
    }

    private static Result<FitRange[], AecError> ReadSizes(TerrainDraftSize[] sizes, double start, double end)
    {
        var ranges = new List<FitRange>();
        double from = start;
        foreach (var size in sizes.Where(s => s.End > start && s.Start < end).OrderBy(s => s.Start))
        {
            double to = Math.Min(size.End, end);
            if (Math.Abs(from - Math.Max(start, size.Start)) > StationEpsilon)
                return Failure<FitRange[]>($"Pipe-size ranges have a gap or overlap near station {from:F3} m.");
            if (!double.IsFinite(size.Radius) || size.Radius <= 0 || to <= from)
                return Failure<FitRange[]>($"Invalid casing radius or size range at station {from:F3} m.");
            if (end - to <= StationEpsilon) to = end;
            ranges.Add(new(from, to, size));
            from = to;
        }
        return from == end
            ? Results.Success<FitRange[], AecError>(ranges.ToArray())
            : Failure<FitRange[]>($"No casing size is available from station {from:F3} m.");
    }

    internal static TerrainDraftCover SegmentCover(TerrainDraftPoint[] soil, TerrainDraftPoint a, TerrainDraftPoint b,
        double radius) => FindContact(soil, a, b, radius).Cover;

    private static CasingContact FindContact(TerrainDraftPoint[] soil, TerrainDraftPoint a, TerrainDraftPoint b, double radius)
    {
        double pipeGrade = (b.Elevation - a.Elevation) / (b.Station - a.Station);
        double pipeShift = radius * pipeGrade / LengthFactor(pipeGrade);
        var worst = new CasingContact(a.Station, new(a.Station, double.PositiveInfinity));
        for (int i = Span(soil, a.Station - radius); i < soil.Length - 1 && soil[i].Station <= b.Station + radius; i++)
        {
            var low = soil[i];
            var high = soil[i + 1];
            double first = Math.Max(a.Station, low.Station - radius);
            double last = Math.Min(b.Station, high.Station + radius);
            if (first > last) continue;
            double grade = (high.Elevation - low.Elevation) / (high.Station - low.Station);
            double soilShift = radius * grade / LengthFactor(grade);

            // For each centre station the worst point on this soil edge is its normal contact or a
            // soil endpoint. The minimum over the pipe segment is at a domain end or an endpoint contact.
            Check(first);
            Check(last);
            Check(Math.Clamp(low.Station + pipeShift, first, last));
            Check(Math.Clamp(high.Station + pipeShift, first, last));

            void Check(double s)
            {
                double x = Math.Clamp(s - soilShift, low.Station, high.Station);
                double dx = Math.Min(radius, Math.Abs(x - s));
                double casing = Interpolate(a, b, s) + Math.Sqrt((radius - dx) * (radius + dx));
                double cover = Interpolate(low, high, x) - casing;
                if (cover < worst.Cover.Depth) worst = new(s, new(x, cover));
            }
        }
        return worst;
    }

    private static double LengthFactor(double grade) => Math.Sqrt(1 + grade * grade);

    private static double At(TerrainDraftPoint[] points, double station)
    {
        int i = Span(points, station);
        return Interpolate(points[i], points[i + 1], station);
    }

    private static double Interpolate(TerrainDraftPoint a, TerrainDraftPoint b, double station) =>
        a.Elevation + (station - a.Station) / (b.Station - a.Station) * (b.Elevation - a.Elevation);

    private static int Span(TerrainDraftPoint[] points, double station)
    {
        int lo = 0, hi = points.Length - 1;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) / 2;
            if (points[mid].Station <= station) lo = mid;
            else hi = mid;
        }
        return lo;
    }

    private static Result<T, AecError> Failure<T>(string message) => Results.Failure<T, AecError>(AecError.Value(message));
}
