using CSharpFunctionalExtensions;
using IntersectUtilities.LongitudinalProfiles.Sagging;
using Norsyn.AecPropertySets;
using SagGeometry = IntersectUtilities.LongitudinalProfiles.Sagging.Geometry;

namespace IntersectUtilities.Geometry.Tests;

public sealed class SagProfileGeometryTests
{
    private static SagPlan Plan(Vertex[] profile, Guide guide, double radius) =>
        SagGeometry.Build(profile, guide, radius).Match(value => value,
            error => throw new Xunit.Sdk.XunitException(error.Message));

    private static Vertex[] Line(double degrees = 0) =>
        [new(new(-1000, 10 - 1000 * Math.Tan(degrees * Math.PI / 180))),
         new(new(1000, 10 + 1000 * Math.Tan(degrees * Math.PI / 180)))];

    private static void Near(V a, V b) => Assert.True(a.Distance(b) < 1e-7);

    [Theory]
    [InlineData(-10)]
    [InlineData(-2)]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(10)]
    public void SagRotatesAboutGuideAndAllThreeArcsAreTangent(double degrees)
    {
        var guide = new Guide(new(0, 0), 2);
        var plan = Plan(Line(degrees), guide, 100);
        Assert.Equal(degrees, plan.GradeRadians * 180 / Math.PI, 8);
        Near(plan.Contact, guide.Center - new V(Math.Cos(plan.GradeRadians), Math.Sin(plan.GradeRadians)).PerpendicularLeft() * guide.Radius);
        foreach (var arc in plan.Arcs)
        {
            Assert.Equal(100, arc.Radius, 8);
            Assert.True(arc.IncreasesX());
            Assert.True(arc.DistanceTo(guide.Center) >= guide.Radius - 1e-7);
        }
        for (var i = 0; i < 2; i++)
        {
            Near(plan.Arcs[i].At(1), plan.Arcs[i + 1].At(0));
            Near(plan.Arcs[i].Tangent(1), plan.Arcs[i + 1].Tangent(0));
        }
        Assert.Equal(0, plan.Crossing.X, 8);
    }

    [Fact]
    public void GeometryRecordFormattingAndSerializationAreBounded()
    {
        var vector = new V(3, 4);
        Assert.Equal("(3, 4)", vector.ToString());
        Assert.True(vector.Normalized().ToString().Length < 100);
        Assert.True(vector.PerpendicularLeft().ToString().Length < 100);
        Assert.True(new Vertex(vector).ToString().Length < 500);
        Assert.True(new Guide(vector, .21).ToString().Length < 500);
        Assert.True(Plan(Line(2), new(new(0, 0), 2), 100).ToString().Length < 2000);
        var json = System.Text.Json.JsonSerializer.Serialize(vector);
        Assert.True(json.Length < 200);
        Assert.DoesNotContain("Normalized", json);
        Assert.DoesNotContain("PerpendicularLeft", json);
    }
    [Fact]
    public void OtherCrossingsInSameParentDoNotChangePickedGuide()
    {
        var center = new V(724941.8802893016, 6190260.950782381);
        var selected = new Guide(center, .02);
        Guide[] siblings = [new(center, .12), new(center, .21),
            new(new(724936.6033745367, 6190259.464241764), .265),
            new(new(center.X, center.Y + .009), 50)];
        var outer = SagGeometry.OuterConcentric(selected, siblings);
        Near(center, outer.Center);
        Assert.Equal(.21, outer.Radius, 8);
    }

    [Fact]
    public void ReverseAndRepeatedPicksPreserveExistingGeometry()
    {
        var guide = new Guide(new(0, 0), 2);
        var forward = Plan(Line(2), guide, 100);
        var reverse = Plan(SagGeometry.Reverse(Line(2)), guide, 100);
        Assert.True(reverse.OriginalReversed);
        var normalized = SagGeometry.Reverse(reverse.Vertices);
        Assert.Equal(forward.Vertices.Length, normalized.Length);
        for (var i = 0; i < normalized.Length; i++)
        {
            Near(forward.Vertices[i].Point, normalized[i].Point);
            Assert.Equal(forward.Vertices[i].Bulge, normalized[i].Bulge, 8);
        }
        var first = Plan(Line(), new(new(-350, 0), 2), 50);
        var second = Plan(first.Vertices, new(new(350, 0), 2), 50);
        Assert.Equal(6, second.Vertices.Count(v => Math.Abs(v.Bulge) > 1e-12));
        Assert.True(SagGeometry.Build(first.Vertices, new(new(-350, 0), 2), 50).Match(_ => false, _ => true));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    public void ImpossibleRadiusReturnsTypedFailure(double radius) =>
        Assert.True(SagGeometry.Build(Line(), new(new(0, 0), 2), radius).Match(_ => false, _ => true));

    [Fact]
    public void StoredBulgesReconstructSpecifiedRadiusAndClearance()
    {
        var guide = new Guide(new(0, 0), 2);
        var plan = Plan(Line(), guide, 100);
        for (var i = 0; i < plan.Vertices.Length - 1; i++)
        {
            var vertex = plan.Vertices[i];
            if (Math.Abs(vertex.Bulge) < 1e-12) continue;
            var actual = SagGeometry.FromBulge(vertex.Point, plan.Vertices[i + 1].Point, vertex.Bulge);
            Assert.Equal(100, actual.Radius, 7);
            for (var sample = 0; sample <= 100; sample++)
                Assert.True(actual.At(sample / 100.0).Distance(guide.Center) >= guide.Radius - 1e-7);
        }
    }

    [Fact]
    public void RandomSlopedCrossingsAndGradeBreaksKeepGuideTangency()
    {
        Vertex[] gradeBreak = [new(new(-1000, 30)), new(new(0, 10)), new(new(1000, 40))];
        Assert.Equal(3, Plan(gradeBreak, new(new(0, 0), 2), 100).Arcs.Length);
        var random = new Random(117);
        for (var i = 0; i < 1000; i++)
        {
            var degrees = (random.NextDouble() - .5) * 20;
            var slope = Math.Tan(degrees * Math.PI / 180);
            var x = (random.NextDouble() - .5) * 100;
            var guide = new Guide(new(x, 10 + slope * x - 2 - random.NextDouble() * 4), .2 + random.NextDouble() * 3);
            var plan = Plan(Line(degrees), guide, 30 + random.NextDouble() * 200);
            Assert.True(Math.Abs(plan.Contact.Distance(guide.Center) - guide.Radius) < 1e-7);
            for (var j = 0; j < 2; j++) Near(plan.Arcs[j].Tangent(1), plan.Arcs[j + 1].Tangent(0));
        }
    }

    private static Vertex[] ShortEdgeBetweenGradeChangeArcs()
    {
        const double curveRadius = 2;
        var angle = 15 * Math.PI / 180;
        var leftStart = new V(-3 - curveRadius * Math.Sin(angle), 10 - curveRadius * (1 - Math.Cos(angle)));
        var rightEnd = new V(3 + curveRadius * Math.Sin(angle), 10 + curveRadius * (1 - Math.Cos(angle)));
        var slope = Math.Tan(angle);
        return
        [
            new(new(-100, leftStart.Y + (-100 - leftStart.X) * slope)),
            new(leftStart, -Math.Tan(angle / 4)),
            new(new(-3, 10)),
            new(new(3, 10), Math.Tan(angle / 4)),
            new(rightEnd),
            new(new(100, rightEnd.Y + (100 - rightEnd.X) * slope))
        ];
    }

    private static Vertex[] SeveralShortEdgesAndArcs() =>
    [
        new(new(-100, 11)), new(new(-8, 11), .02),
        new(new(-6, 10.5)), new(new(-5, 10.5), -.02), new(new(-3, 10)),
        new(new(3, 10), .02), new(new(5, 10.5)), new(new(6, 10.5), -.02),
        new(new(8, 11)), new(new(100, 11))
    ];

    private static void AssertJoinsOriginalStraightSegments(Vertex[] original, SagPlan plan, Guide guide, double radius)
    {
        var normalized = original[0].Point.X < original[^1].Point.X ? original : SagGeometry.Reverse(original);
        var left = Enumerable.Range(0, normalized.Length - 1).First(i =>
            Math.Abs(normalized[i].Bulge) < 1e-12 &&
            normalized[i].Point.X <= plan.LeftX && normalized[i + 1].Point.X >= plan.LeftX);
        var right = Enumerable.Range(0, normalized.Length - 1).First(i =>
            Math.Abs(normalized[i].Bulge) < 1e-12 &&
            normalized[i].Point.X <= plan.RightX && normalized[i + 1].Point.X >= plan.RightX);
        Near(plan.Arcs[0].Tangent(0), (normalized[left + 1].Point - normalized[left].Point).Normalized());
        Near(plan.Arcs[2].Tangent(1), (normalized[right + 1].Point - normalized[right].Point).Normalized());
        for (var i = 0; i < plan.Arcs.Length; i++)
        {
            var arc = plan.Arcs[i];
            Assert.Equal(radius, arc.Radius, 7);
            Assert.True(arc.IncreasesX());
            Assert.True(arc.DistanceTo(guide.Center) >= guide.Radius - 1e-7);
            if (i == plan.Arcs.Length - 1) continue;
            Near(arc.At(1), plan.Arcs[i + 1].At(0));
            Near(arc.Tangent(1), plan.Arcs[i + 1].Tangent(0));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ShortCrossingEdgeSearchesBeyondBothGradeChangeArcs(bool reverse)
    {
        var input = ShortEdgeBetweenGradeChangeArcs();
        if (reverse) input = SagGeometry.Reverse(input);
        var guide = new Guide(new(0, 0), 2);
        var plan = Plan(input, guide, 20);
        Assert.True(plan.LeftX < -3 - 2 * Math.Sin(15 * Math.PI / 180));
        Assert.True(plan.RightX > 3 + 2 * Math.Sin(15 * Math.PI / 180));
        Assert.Equal(3, plan.Vertices.Count(v => Math.Abs(v.Bulge) > 1e-12));
        AssertJoinsOriginalStraightSegments(input, plan, guide, 20);
        Near(input[0].Point, plan.Vertices[0].Point);
        Near(input[^1].Point, plan.Vertices[^1].Point);
    }

    [Fact]
    public void OneSideCanMovePastABendWhileTheOtherKeepsItsNearestFit()
    {
        var bent = ShortEdgeBetweenGradeChangeArcs();
        Vertex[] input = [bent[0], bent[1], bent[2], new(new(100, 10))];
        var guide = new Guide(new(0, 0), 2);
        var plan = Plan(input, guide, 20);
        var flat = Plan(Line(), guide, 20);
        Assert.True(plan.LeftX < bent[1].Point.X);
        Assert.Equal(flat.RightX, plan.RightX, 7);
        AssertJoinsOriginalStraightSegments(input, plan, guide, 20);
    }

    [Fact]
    public void OutwardSearchContinuesPastSeveralInsufficientEdgesAndArcs()
    {
        var input = SeveralShortEdgesAndArcs();
        var guide = new Guide(new(0, 0), 2);
        var plan = Plan(input, guide, 20);
        Assert.True(plan.LeftX < -8);
        Assert.True(plan.RightX > 8);
        Assert.Equal(3, plan.Vertices.Count(v => Math.Abs(v.Bulge) > 1e-12));
        AssertJoinsOriginalStraightSegments(input, plan, guide, 20);
    }

    [Theory]
    [InlineData(-1, .1)]
    [InlineData(-.5, .1)]
    [InlineData(0, .1)]
    [InlineData(.5, .1)]
    [InlineData(1, .1)]
    [InlineData(-1, -.1)]
    [InlineData(-.5, -.1)]
    [InlineData(0, -.1)]
    [InlineData(.5, -.1)]
    [InlineData(1, -.1)]
    public void GuideOnAnOrdinaryArcUsesItsTrueVerticalCrossingAndTangent(double x, double bulge)
    {
        Vertex[] input = [new(new(-100, 10)), new(new(-1, 10), bulge), new(new(1, 10)), new(new(100, 10))];
        var guide = new Guide(new(x, 0), 2);
        var sourceArc = SagGeometry.FromBulge(input[1].Point, input[2].Point, bulge);
        var dy = Math.Sqrt(sourceArc.Radius * sourceArc.Radius - x * x);
        var expectedAngle = Math.Atan2(Math.Sign(bulge) * x, dy);
        if (Math.Abs(x) == 1) expectedAngle /= 2;
        var plan = Plan(input, guide, 20);
        Assert.Equal(x, plan.Crossing.X, 7);
        Assert.Equal(sourceArc.Center.Y - Math.Sign(bulge) * dy, plan.Crossing.Y, 7);
        Assert.Equal(expectedAngle, plan.GradeRadians, 7);
        Near(plan.Contact, guide.Center - new V(Math.Cos(expectedAngle), Math.Sin(expectedAngle)).PerpendicularLeft() * guide.Radius);
        AssertJoinsOriginalStraightSegments(input, plan, guide, 20);
    }

    [Fact]
    public void CurvesOutsideTheSuccessfulJoinsArePreserved()
    {
        var middle = SeveralShortEdgesAndArcs();
        Vertex[] input =
        [
            new(new(-150, 11), .03), .. middle[..^1],
            new(new(100, 11), -.03), new(new(150, 11))
        ];
        var guide = new Guide(new(0, 0), 2);
        var plan = Plan(input, guide, 20);
        Assert.Equal(input[0], plan.Vertices[0]);
        Assert.Equal(input[^2], plan.Vertices[^2]);
        Assert.Equal(5, plan.Vertices.Count(v => Math.Abs(v.Bulge) > 1e-12));
        AssertJoinsOriginalStraightSegments(input, plan, guide, 20);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExpandedSearchStopsAtAnEarlierSagInsteadOfRemovingIt(bool reverse)
    {
        var first = Plan(Line(), new(new(-350, 0), 2), 50);
        var input = reverse ? SagGeometry.Reverse(first.Vertices) : first.Vertices;
        var before = input.ToArray();
        var failed = SagGeometry.Build(input, new(new(-290, 0), 2), 50)
            .Match(_ => false, error => error.Message.Contains("earlier sag"));
        Assert.True(failed);
        Assert.Equal(before, input);
    }

    [Fact]
    public void ReachingProfileEndsWithoutAFitLeavesTheInputUnchanged()
    {
        Vertex[] input = [new(new(-2, 10)), new(new(-1, 10), .1), new(new(1, 10)), new(new(2, 10))];
        var before = input.ToArray();
        Assert.True(SagGeometry.Build(input, new(new(0, 0), 2), 20)
            .Match(_ => false, error => error.Message.Contains("endpoint")));
        Assert.Equal(before, input);
    }

    [Fact]
    public void ExpandedFitRemainsStableAtLargeDrawingCoordinates()
    {
        var input = SeveralShortEdgesAndArcs();
        var guide = new Guide(new(0, 0), 2);
        var offset = new V(724941.8802893016, 6190260.950782381);
        var plan = Plan(input, guide, 20);
        var shifted = Plan(input.Select(v => v with { Point = v.Point + offset }).ToArray(),
            new(guide.Center + offset, guide.Radius), 20);
        Assert.Equal(plan.Vertices.Length, shifted.Vertices.Length);
        for (var i = 0; i < plan.Vertices.Length; i++)
        {
            Near(plan.Vertices[i].Point, shifted.Vertices[i].Point - offset);
            Assert.Equal(plan.Vertices[i].Bulge, shifted.Vertices[i].Bulge, 7);
        }
    }

    [Fact]
    public void EarlierSagIsProtectedAtRealisticRadiusAndWorldCoordinates()
    {
        var offset = new V(724941.8802893016, 6190260.950782381);
        var input = Line().Select(v => v with { Point = v.Point + offset - new V(0, 9) }).ToArray();
        var first = Plan(input, new(offset + new V(-35, 0), .21), 5.2);
        Assert.True(SagGeometry.Build(first.Vertices, new(offset + new V(-29, 0), .21), 5.2)
            .Match(_ => false, error => error.Message.Contains("earlier sag")));
    }

    [Fact]
    public void ExpandedJoinsTrimAndInterpolateTheOriginalWidths()
    {
        var input = SeveralShortEdgesAndArcs();
        input[0] = input[0] with { StartWidth = 1, EndWidth = 3 };
        input[^2] = input[^2] with { StartWidth = 4, EndWidth = 6 };
        var plan = Plan(input, new(new(0, 0), 2), 20);
        var leftWidth = 1 + 2 * (plan.LeftX - input[0].Point.X) / (input[1].Point.X - input[0].Point.X);
        var rightWidth = 4 + 2 * (plan.RightX - input[^2].Point.X) / (input[^1].Point.X - input[^2].Point.X);
        Assert.Equal(leftWidth, plan.Vertices[0].EndWidth, 7);
        Assert.Equal(leftWidth, plan.Vertices[1].StartWidth, 7);
        Assert.Equal(rightWidth, plan.Vertices[^2].StartWidth, 7);
        Assert.Equal(6, plan.Vertices[^2].EndWidth, 7);
        for (var i = 0; i < plan.Vertices.Length - 2; i++)
            Assert.Equal(plan.Vertices[i].EndWidth, plan.Vertices[i + 1].StartWidth, 7);
    }

    // Neighbouring grades and the manual radius-5.2 result were read from polyline 2EA815.
    // Recreate the removed radius-52 grade bend between those unchanged straight grades.
    private static Vertex[] ManualGradeBendCase() =>
    [
        new(new(-17.739016494248062, -0.5793810049071908)),
        new(new(-0.44301805367031877, -0.03390352066428903), -0.004222972220277762),
        new(new(0.4351105391515452, -0.013631447163731991)),
        new(new(17.18807588063646, 0.23157486971467733))
    ];

    private static Vertex[] MirrorProfileX(Vertex[] source) =>
        SagGeometry.Reverse(source.Select(v => v with
        {
            Point = new V(-v.Point.X, v.Point.Y),
            Bulge = -v.Bulge
        }).ToArray());

    [Theory]
    [InlineData(false, 5)]
    [InlineData(false, 5.2)]
    [InlineData(true, 5)]
    [InlineData(true, 5.2)]
    public void RemovingGradeBendAllowsAdjacentStraightToExtendTowardSag(bool mirror, double radius)
    {
        var input = ManualGradeBendCase();
        var guide = new Guide(new(2.8468882417073473, -0.13130008894950151), 0.22);
        if (mirror)
        {
            input = MirrorProfileX(input);
            guide = guide with { Center = new(-guide.Center.X, guide.Center.Y) };
        }
        var plan = Plan(input, guide, radius);
        if (mirror) Assert.True(plan.RightX < input[^2].Point.X);
        else Assert.True(plan.LeftX > input[1].Point.X);
        Assert.Equal(3, plan.Vertices.Count(v => Math.Abs(v.Bulge) > 1e-12));
        Near(plan.Arcs[0].Tangent(0), (input[1].Point - input[0].Point).Normalized());
        Near(plan.Arcs[2].Tangent(1), (input[^1].Point - input[^2].Point).Normalized());
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(radius, plan.Arcs[i].Radius, 7);
            Assert.True(plan.Arcs[i].IncreasesX());
            Assert.True(plan.Arcs[i].DistanceTo(guide.Center) >= guide.Radius - 1e-7);
            if (i == 2) continue;
            Near(plan.Arcs[i].At(1), plan.Arcs[i + 1].At(0));
            Near(plan.Arcs[i].Tangent(1), plan.Arcs[i + 1].Tangent(0));
        }
    }

    [Fact]
    public void ExtendedJoinMatchesTheManualResult()
    {
        var plan = Plan(ManualGradeBendCase(),
            new(new(2.8468882417073473, -0.13130008894950151), 0.22), 5.2);
        V[] expected =
        [
            new(-17.739016494248062, -0.5793810049071908),
            new(-0.0056053000735118985, -0.02010849118232727),
            new(1.4661577549995854, -0.18467891495674849),
            new(4.227296087774448, -0.1446229862049222),
            new(5.604484228533693, 0.06203056592494249),
            new(17.18807588063646, 0.23157486971467733)
        ];
        Assert.Equal(expected.Length, plan.Vertices.Length);
        for (var i = 0; i < expected.Length; i++)
            Assert.True(expected[i].Distance(plan.Vertices[i].Point) < 1e-6);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StraightExtensionKeepsTheOriginalTaperAndUsesItsEndpointWidth(bool mirror)
    {
        var input = ManualGradeBendCase();
        input[0] = input[0] with { StartWidth = 1, EndWidth = 3 };
        var guide = new Guide(new(2.8468882417073473, -.13130008894950151), .22);
        if (mirror)
        {
            input = MirrorProfileX(input);
            guide = guide with { Center = new(-guide.Center.X, guide.Center.Y) };
        }
        var plan = Plan(input, guide, 5.2);
        var oldEndpoint = mirror ? input[^2].Point : input[1].Point;
        var retainedIndex = Array.FindIndex(plan.Vertices, v => v.Point.Distance(oldEndpoint) < 1e-7);
        Assert.True(retainedIndex >= 0);
        if (mirror)
        {
            Assert.Equal(input[^2], plan.Vertices[retainedIndex]);
            Assert.Equal(3, plan.Vertices[retainedIndex - 1].StartWidth, 7);
            Assert.Equal(3, plan.Vertices[retainedIndex - 1].EndWidth, 7);
        }
        else
        {
            Assert.Equal(input[0], plan.Vertices[0]);
            Assert.Equal(0, plan.Vertices[retainedIndex].Bulge);
            Assert.Equal(3, plan.Vertices[retainedIndex].StartWidth, 7);
            Assert.Equal(3, plan.Vertices[retainedIndex].EndWidth, 7);
        }
        Assert.All(plan.Vertices, v =>
        {
            Assert.True(v.StartWidth >= 0);
            Assert.True(v.EndWidth >= 0);
        });
        for (var i = 0; i < plan.Vertices.Length - 2; i++)
            Assert.Equal(plan.Vertices[i].EndWidth, plan.Vertices[i + 1].StartWidth, 7);
    }
}
