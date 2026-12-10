using System;
using System.Collections.Generic;
using System.Linq;
using CSharpFunctionalExtensions;
using Norsyn.AecPropertySets;
using R = CSharpFunctionalExtensions.Result;

namespace IntersectUtilities.LongitudinalProfiles.Sagging;

internal readonly record struct V(double X, double Y)
{
    public static V operator +(V a, V b) => new(a.X + b.X, a.Y + b.Y);
    public static V operator -(V a, V b) => new(a.X - b.X, a.Y - b.Y);
    public static V operator *(V a, double k) => new(a.X * k, a.Y * k);
    public static V operator /(V a, double k) => new(a.X / k, a.Y / k);
    public double Dot(V b) => X * b.X + Y * b.Y;
    public double Length => Math.Sqrt(Dot(this));
    public V Normalized() => this / Length;
    public V PerpendicularLeft() => new(-Y, X);
    public double Distance(V b) => (this - b).Length;
    public override string ToString() => FormattableString.Invariant($"({X:R}, {Y:R})");
}
internal sealed record Vertex(V Point, double Bulge = 0, double StartWidth = 0, double EndWidth = 0);
internal sealed record Guide(V Center, double Radius);
internal sealed record CircularArc(V Center, double Radius, double StartAngle, double Sweep)
{
    public V At(double fraction)
    {
        var a = StartAngle + Sweep * fraction;
        return Center + new V(Math.Cos(a), Math.Sin(a)) * Radius;
    }
    public V Tangent(double fraction)
    {
        var a = StartAngle + Sweep * fraction;
        return new V(-Math.Sin(a), Math.Cos(a)) * Math.Sign(Sweep);
    }
    public double Bulge => Math.Tan(Sweep / 4);
    public bool ContainsAngle(double angle)
    {
        var d = Sweep > 0 ? Geometry.Ccw(StartAngle, angle) : Geometry.Ccw(angle, StartAngle);
        return d <= Math.Abs(Sweep) + 1e-10;
    }
    public bool IncreasesX()
    {
        if (Math.Abs(Sweep) >= Math.PI + 1e-10) return false;
        if (Tangent(0).X < -1e-9 || Tangent(1).X < -1e-9) return false;
        var backwardAngle = Sweep > 0 ? Math.PI / 2 : -Math.PI / 2;
        return !ContainsAngle(backwardAngle);
    }
    public double DistanceTo(V p)
    {
        var d = p - Center;
        var minimum = Math.Min(At(0).Distance(p), At(1).Distance(p));
        if (d.Length > 1e-14 && ContainsAngle(Math.Atan2(d.Y, d.X)))
            minimum = Math.Min(minimum, Math.Abs(d.Length - Radius));
        return minimum;
    }
}
internal sealed record SagPlan(Vertex[] Vertices, V Crossing, V Contact, CircularArc[] Arcs,
    double GradeRadians, double LeftX, double RightX, bool OriginalReversed);

internal static class Geometry
{
    public const double Epsilon = 1e-7;
    private sealed record Connection(int Segment, double Fraction, V OnLine, V Join,
        CircularArc Fillet, double Width);
    public static double Ccw(double from, double to)
    {
        var a = (to - from) % (2 * Math.PI);
        return a < 0 ? a + 2 * Math.PI : a;
    }
    public static CircularArc FromBulge(V a, V b, double bulge)
    {
        var chord = b - a;
        var center = (a + b) / 2 + chord.PerpendicularLeft() * ((1 - bulge * bulge) / (4 * bulge));
        return new(center, a.Distance(center),
            Math.Atan2(a.Y - center.Y, a.X - center.X), 4 * Math.Atan(bulge));
    }
    public static Vertex[] Reverse(IReadOnlyList<Vertex> source)
    {
        var result = new Vertex[source.Count];
        for (var i = 0; i < source.Count; i++)
        {
            var old = source.Count - 1 - i;
            result[i] = old == 0 ? new(source[0].Point) :
                new(source[old].Point, -source[old - 1].Bulge,
                    source[old - 1].EndWidth, source[old - 1].StartWidth);
        }
        return result;
    }
    public static UnitResult<AecError> Validate(IReadOnlyList<Vertex> vertices)
    {
        if (vertices.Count < 2) return UnitResult.Failure(AecError.Value("The profile needs at least two vertices."));
        for (var i = 0; i < vertices.Count; i++)
        {
            var v = vertices[i];
            if (!double.IsFinite(v.Point.X) || !double.IsFinite(v.Point.Y) ||
                !double.IsFinite(v.Bulge) || !double.IsFinite(v.StartWidth) ||
                !double.IsFinite(v.EndWidth) || v.StartWidth < 0 || v.EndWidth < 0)
                return UnitResult.Failure(AecError.Value("The profile contains invalid coordinates or widths."));
            if (i == vertices.Count - 1) break;
            var next = vertices[i + 1];
            if (next.Point.X - v.Point.X <= Epsilon)
                return UnitResult.Failure(AecError.Value("The profile must run consistently along X, without vertical or returning segments."));
            if (Math.Abs(v.Bulge) > 1e-12 && !FromBulge(v.Point, next.Point, v.Bulge).IncreasesX())
                return UnitResult.Failure(AecError.Value("The profile contains an arc that returns along X."));
        }
        return UnitResult.Success<AecError>();
    }
    public static Result<SagPlan, AecError> Build(IReadOnlyList<Vertex> original, Guide guide, double radius)
    {
        if (!double.IsFinite(radius) || radius <= Epsilon ||
            !double.IsFinite(guide.Radius) || guide.Radius <= Epsilon ||
            !double.IsFinite(guide.Center.X) || !double.IsFinite(guide.Center.Y))
            return Failure("The sag and guide radii must be positive finite numbers.");
        if (original.Count < 2) return Failure("The profile needs at least two vertices.");
        var reversed = original[0].Point.X > original[^1].Point.X;
        var vertices = reversed ? Reverse(original) : original.ToArray();
        if (radius + Epsilon < guide.Radius)
            return Failure("The sag radius is smaller than the guide radius; a tangent sag would enter the guide.");
        return Validate(vertices).Bind(() => BuildValidated(vertices, guide, radius, reversed));
    }
    private static Result<SagPlan, AecError> Failure(string message) =>
        R.Failure<SagPlan, AecError>(AecError.Value(message));

    private static Result<SagPlan, AecError> BuildValidated(Vertex[] vertices, Guide guide, double radius, bool reversed)
    {
        var gx = guide.Center.X;
        if (gx <= vertices[0].Point.X + Epsilon || gx >= vertices[^1].Point.X - Epsilon)
            return Failure("The guide centre is outside the profile, or too close to an endpoint.");

        var segment = 0;
        while (segment < vertices.Length - 2 && vertices[segment + 1].Point.X < gx - Epsilon) segment++;
        var protectedSags = FindProtectedSagSegments(vertices);
        if (protectedSags.Contains(segment))
            return Failure("The guide crosses an existing sag. Earlier sags are left unchanged.");

        var b = vertices[segment + 1].Point;
        var crossing = PointAtX(vertices, segment, gx);
        var u = TangentAt(vertices, segment, crossing);
        var rightStart = segment;
        if (Math.Abs(gx - b.X) <= Epsilon && segment + 1 < vertices.Length - 1)
        {
            if (protectedSags.Contains(segment + 1))
                return Failure("The guide crosses an existing sag endpoint.");
            var nextU = TangentAt(vertices, segment + 1, b);
            u = (TangentAt(vertices, segment, b) + nextU).Normalized();
            crossing = b;
            rightStart++;
        }
        var n = u.PerpendicularLeft();
        var q = guide.Center - n * guide.Radius;
        var depth = (crossing - q).Dot(n);
        if (depth <= Epsilon)
            return Failure("The profile is already at or below the guide's lower tangent.");
        var centralCenter = q + n * radius;
        var qAngle = Math.Atan2(q.Y - centralCenter.Y, q.X - centralCenter.X);

        var fitError = AecError.Value("No tangent fit was found before a profile endpoint or an earlier sag. Try another radius or guide position.");
        return FindConnection(vertices, segment, -1, gx, q, qAngle, centralCenter, guide, radius, protectedSags)
            .ToResult(fitError).Bind(left =>
                FindConnection(vertices, rightStart, 1, gx, q, qAngle, centralCenter, guide, radius, protectedSags)
                    .ToResult(fitError).Bind(right =>
                        JoinConnections(vertices, guide, radius, reversed, crossing, q, u, centralCenter, left, right, protectedSags)));
    }
    private static Result<SagPlan, AecError> JoinConnections(Vertex[] vertices, Guide guide,
        double radius, bool reversed, V crossing, V q, V u, V centralCenter,
        Connection left, Connection right, IReadOnlySet<int> protectedSags)
    {
        if (left.OnLine.X >= right.OnLine.X - Epsilon)
            return Failure("The two connections overlap.");
        var middle = new CircularArc(centralCenter, radius,
            Math.Atan2(left.Join.Y - centralCenter.Y, left.Join.X - centralCenter.X),
            Ccw(Math.Atan2(left.Join.Y - centralCenter.Y, left.Join.X - centralCenter.X),
                Math.Atan2(right.Join.Y - centralCenter.Y, right.Join.X - centralCenter.X)));
        var arcs = new[] { left.Fillet, middle, right.Fillet };
        if (arcs.Any(arc => !arc.IncreasesX() || arc.DistanceTo(guide.Center) < guide.Radius - Epsilon))
            return Failure("The connecting arcs would overhang or enter the guide.");
        // Ordinary direction-change curves between the retained outer straights are replaced.
        // A recognised earlier sag remains a search boundary on either side.
        for (var i = left.Segment; i <= right.Segment; i++)
            if (protectedSags.Contains(i))
                return Failure("This crossing would replace an earlier sag.");

        var totalLength = arcs.Sum(arc => arc.Radius * Math.Abs(arc.Sweep));
        var w1 = left.Width + (right.Width - left.Width) *
            (radius * Math.Abs(arcs[0].Sweep) / totalLength);
        var w2 = left.Width + (right.Width - left.Width) *
            (radius * (Math.Abs(arcs[0].Sweep) + Math.Abs(arcs[1].Sweep)) / totalLength);
        var result = vertices.Take(left.Segment + 1).ToList();
        result[^1] = result[^1] with { EndWidth = left.Width };
        // Retain a taper's original endpoint, then extend with its endpoint width.
        // Constant-width lines need no additional collinear vertex.
        if (left.Fraction > 1 &&
            Math.Abs(vertices[left.Segment].StartWidth - vertices[left.Segment].EndWidth) > 1e-12)
            Add(result, new(vertices[left.Segment + 1].Point, 0, left.Width, left.Width));
        Add(result, new(left.OnLine, arcs[0].Bulge, left.Width, w1));
        Add(result, new(left.Join, arcs[1].Bulge, w1, w2));
        Add(result, new(right.Join, arcs[2].Bulge, w2, right.Width));
        var rightEndWidth = right.Fraction < 0 ? right.Width : vertices[right.Segment].EndWidth;
        Add(result, new(right.OnLine, 0, right.Width, rightEndWidth));
        if (right.Fraction < 0 &&
            Math.Abs(vertices[right.Segment].StartWidth - vertices[right.Segment].EndWidth) > 1e-12)
            Add(result, vertices[right.Segment]);
        for (var i = right.Segment + 1; i < vertices.Length; i++) Add(result, vertices[i]);
        var output = reversed ? Reverse(result) : result.ToArray();
        return Validate(result).Map(() => new SagPlan(output, crossing, q, arcs, Math.Atan2(u.Y, u.X),
            left.OnLine.X, right.OnLine.X, reversed));
    }
    private static V PointAtX(Vertex[] vertices, int segment, double x)
    {
        var start = vertices[segment];
        var end = vertices[segment + 1].Point;
        if (Math.Abs(start.Bulge) <= 1e-12)
            return start.Point + (end - start.Point) * ((x - start.Point.X) / (end.X - start.Point.X));

        var arc = FromBulge(start.Point, end, start.Bulge);
        var dx = x - arc.Center.X;
        var dy = Math.Sqrt(Math.Max(0, arc.Radius * arc.Radius - dx * dx));
        // A validated increasing-X arc stays on the lower half when CCW, upper half when CW.
        return new(x, arc.Center.Y - Math.Sign(start.Bulge) * dy);
    }

    private static V TangentAt(Vertex[] vertices, int segment, V point)
    {
        var start = vertices[segment];
        var end = vertices[segment + 1].Point;
        if (Math.Abs(start.Bulge) <= 1e-12) return (end - start.Point).Normalized();
        var arc = FromBulge(start.Point, end, start.Bulge);
        return (point - arc.Center).PerpendicularLeft().Normalized() * Math.Sign(start.Bulge);
    }

    private static HashSet<int> FindProtectedSagSegments(Vertex[] vertices)
    {
        var protectedSegments = new HashSet<int>();
        for (var i = 0; i + 3 < vertices.Length; i++)
        {
            // SAGPROFILE creates a clockwise fillet, CCW sag, clockwise fillet, all at one radius.
            if (vertices[i].Bulge >= -1e-12 || vertices[i + 1].Bulge <= 1e-12 ||
                vertices[i + 2].Bulge >= -1e-12) continue;
            var first = FromBulge(vertices[i].Point, vertices[i + 1].Point, vertices[i].Bulge);
            var middle = FromBulge(vertices[i + 1].Point, vertices[i + 2].Point, vertices[i + 1].Bulge);
            var last = FromBulge(vertices[i + 2].Point, vertices[i + 3].Point, vertices[i + 2].Bulge);
            var radiusTolerance = Math.Max(Epsilon, middle.Radius * 1e-6);
            if (Math.Abs(first.Radius - middle.Radius) > radiusTolerance ||
                Math.Abs(last.Radius - middle.Radius) > radiusTolerance ||
                first.Tangent(1).Distance(middle.Tangent(0)) > 1e-6 ||
                middle.Tangent(1).Distance(last.Tangent(0)) > 1e-6) continue;
            protectedSegments.Add(i);
            protectedSegments.Add(i + 1);
            protectedSegments.Add(i + 2);
        }
        return protectedSegments;
    }

    public static Guide OuterConcentric(Guide selected, IEnumerable<Guide> candidates) =>
        candidates.Where(c => c.Center.Distance(selected.Center) <= Epsilon)
            .Append(selected).OrderByDescending(c => c.Radius).First();

    private static void Add(List<Vertex> result, Vertex vertex)
    {
        if (result.Count > 0 && result[^1].Point.Distance(vertex.Point) <= Epsilon)
            result[^1] = vertex;
        else result.Add(vertex);
    }
    private static Maybe<Connection> FindConnection(Vertex[] vertices, int start, int side, double gx,
        V q, double qAngle, V center, Guide guide, double radius, IReadOnlySet<int> protectedSags)
    {
        for (var i = start; i >= 0 && i < vertices.Length - 1; i += side)
        {
            var v = vertices[i];
            if (protectedSags.Contains(i)) break;
            if (Math.Abs(v.Bulge) > 1e-12) continue;
            var a = v.Point;
            var delta = vertices[i + 1].Point - a;
            var length = delta.Length;
            var u = delta / length;
            var n = u.PerpendicularLeft();
            var cu = (center - a).Dot(u);
            var cn = (center - a).Dot(n);
            var perpendicular = -radius - cn;
            var discriminant = 4 * radius * radius - perpendicular * perpendicular;
            if (discriminant <= Epsilon * Epsilon) continue;
            var t = cu + side * Math.Sqrt(discriminant);
            // The old bend is removed, so its adjacent straight can extend into that gap.
            // Keep the outer anchor: extend only toward this crossing, never past the far endpoint.
            if (side < 0 && t < -Epsilon || side > 0 && t > length + Epsilon) continue;
            if (Math.Abs(t) <= Epsilon) t = 0;
            else if (Math.Abs(t - length) <= Epsilon) t = length;
            var onLine = a + u * t;
            if (side * (onLine.X - gx) <= Epsilon) continue;
            var filletCenter = onLine - n * radius;
            var join = (filletCenter + center) / 2;
            var joinAngle = Math.Atan2(join.Y - center.Y, join.X - center.X);
            if (joinAngle >= 0 || joinAngle <= -Math.PI ||
                side * (joinAngle - qAngle) <= 1e-10) continue;
            var startPoint = side < 0 ? onLine : join;
            var endPoint = side < 0 ? join : onLine;
            if (endPoint.X - startPoint.X <= Epsilon ||
                side * (join.X - q.X) <= Epsilon) continue;
            var startAngle = Math.Atan2(startPoint.Y - filletCenter.Y, startPoint.X - filletCenter.X);
            var endAngle = Math.Atan2(endPoint.Y - filletCenter.Y, endPoint.X - filletCenter.X);
            var arc = new CircularArc(filletCenter, radius, startAngle, -Ccw(endAngle, startAngle));
            if (Math.Abs(arc.Sweep) <= 1e-10 || !arc.IncreasesX() ||
                arc.DistanceTo(guide.Center) < guide.Radius - Epsilon) continue;
            var fraction = t / length;
            var widthFraction = Math.Clamp(fraction, 0, 1);
            // X-monotonicity makes the first fit on this outward walk the nearest fit.
            return Maybe.From(new Connection(i, fraction, onLine, join, arc,
                v.StartWidth + (v.EndWidth - v.StartWidth) * widthFraction));
        }
        return Maybe<Connection>.None;
    }
}