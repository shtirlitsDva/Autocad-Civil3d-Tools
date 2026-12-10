using CSharpFunctionalExtensions;
using IntersectUtilities.LongitudinalProfiles.TerrainDraft;

namespace IntersectUtilities.Geometry.Tests;

public sealed class TerrainDraftGeometryTests
{
    [Fact]
    public void StraightTerrainKeepsItsGradeAtClippedEndpoints()
    {
        TerrainDraftPoint[] soil = [new(0, 10), new(2.5, 11.25), new(8, 14), new(15, 17.5)];
        var plan = Fit(soil, [new(0, 15, 0.5)], 2.3, 14.2);
        var axis = Assert.Single(plan.CentrelineParts);
        Assert.Equal(new[] { 2.3, 14.2 }, axis.Select(point => point.Station));
        Assert.Equal(0.5, (axis[1].Elevation - axis[0].Elevation) / (14.2 - 2.3), 7);
        Assert.InRange(plan.WorstCover.Depth, 0.60, 0.600002);
    }

    [Fact]
    public void ShortTerrainDipCanRequireMoreThanFiftyMillimetresOfExtraCover()
    {
        TerrainDraftPoint[] soil = [new(0, 0), new(2, -0.2), new(5, 0)];
        var plan = Fit(soil, [new(0, 5, 0.2)], 0, 5);
        var axis = Assert.Single(plan.CentrelineParts);
        Assert.Equal(2, axis.Length);
        Assert.True(axis[0].Elevation < -0.85 || axis[1].Elevation < -0.85);
        Assert.InRange(plan.WorstCover.Depth, 0.60, 0.600002);
    }

    [Fact]
    public void WeightedFitTradesDepthOnTheShortGradeForElevationOnTheLongGrade()
    {
        TerrainDraftPoint[] soil = [new(0, 0), new(2, -0.2), new(4, 0), new(14, 0)];
        var plan = TerrainDraftGeometry.Plan(soil, [new(0, 14, 0.001)], 0, 14,
                samples => [samples[0].Station, 4, samples[^1].Station])
            .Match(p => p, e => throw new InvalidOperationException(e.Message));

        var axis = Assert.Single(plan.CentrelineParts);
        Assert.Equal(new[] { 0d, 4d, 14d }, axis.Select(point => point.Station));
        Assert.InRange(axis[0].Elevation, -1.004, -1.000);
        Assert.InRange(axis[1].Elevation, -0.60101, -0.601);
        Assert.InRange(axis[2].Elevation, -0.60101, -0.601);
        Assert.InRange(plan.WorstCover.Depth, 0.60, 0.600002);
    }

    [Fact]
    public void ClippedRangeUsesItsOriginalSamplingGridAndExactEnds()
    {
        TerrainDraftPoint[] soil = [new(2.15, 0), new(6, 0)];
        var plan = TerrainDraftGeometry.Plan(soil, [new(2.05, 7, 0.2)], 2.42, 5.73,
            samples =>
            {
                Assert.Equal(2.15, samples[0].Station, 8);
                Assert.Equal(5.95, samples[^1].Station, 8);
                return [samples[0].Station, samples[9].Station, samples[^1].Station];
            }).Match(p => p, e => throw new InvalidOperationException(e.Message));

        var axis = Assert.Single(plan.CentrelineParts);
        Assert.Equal(3, axis.Length);
        Assert.Equal(2.42, axis[0].Station);
        Assert.Equal(3.05, axis[1].Station, 8);
        Assert.Equal(5.73, axis[2].Station);
    }

    [Fact]
    public void SizeChangeAllowsIndependentElevationsAtTheSameStation()
    {
        TerrainDraftPoint[] soil = [new(0, 0), new(10, 0)];
        var plan = Fit(soil, [new(0, 4, 0.1), new(4, 10, 0.4)], 0, 10);

        Assert.Equal(2, plan.CentrelineParts.Length);
        var first = plan.CentrelineParts[0];
        var second = plan.CentrelineParts[1];
        Assert.Equal(2, first.Length);
        Assert.Equal(2, second.Length);
        Assert.Equal(4, first[1].Station);
        Assert.Equal(first[1].Station, second[0].Station);
        Assert.Equal(0.3, first[1].Elevation - second[0].Elevation, 8);
        Assert.InRange(plan.WorstCover.Depth, 0.60, 0.600002);
    }

    [Fact]
    public void PipeRangesWithEqualCasingRadiiSplitAtExactStations()
    {
        TerrainDraftPoint[] soil = [new(0, 10), new(10, 15)];
        TerrainDraftSize[] sizes = [new(0, 2.6, 0.2), new(2.6, 6.7, 0.2), new(6.7, 10, 0.2)];
        var plan = Fit(soil, sizes, 1.3, 9.2);

        Assert.Equal(new[] { (1.3, 2.6), (2.6, 6.7), (6.7, 9.2) },
            plan.CentrelineParts.Select(part => (part[0].Station, part[^1].Station)));
        Assert.All(plan.CentrelineParts, part => Assert.Equal(2, part.Length));
        Assert.InRange(plan.WorstCover.Depth, 0.60, 0.600002);
    }

    [Fact]
    public void OffStationCasingCanControlCoverAtATerrainValley()
    {
        TerrainDraftPoint[] soil = [new(0, 5), new(5, 0), new(10, 5)];
        var cover = TerrainDraftGeometry.SegmentCover(soil, new(5, -1.1), new(8, 1.9), 0.5);
        Assert.Equal(5, cover.Station, 7);
        Assert.Equal(1.1 - Math.Sqrt(0.5), cover.Depth, 7);
    }

    [Fact]
    public void CasingIsCheckedAgainstTerrainBeyondTheSizeRange()
    {
        TerrainDraftPoint[] soil = [new(0, 0), new(0.15, 0), new(0.65, -5)];
        var plan = Fit(soil, [new(0, 0.15, 0.2), new(0.15, 0.65, 0.2)], 0, 0.65);
        Assert.True(plan.CentrelineParts[0][1].Elevation < -1.5);
        Assert.InRange(plan.WorstCover.Depth, 0.60, 0.600002);
    }

    [Fact]
    public void AGapInPipeSizesPreventsDrawing()
    {
        TerrainDraftPoint[] soil = [new(0, 0), new(10, 0)];
        var result = TerrainDraftGeometry.Plan(soil, [new(0, 4, 0.1), new(5, 10, 0.4)], 0, 10, Endpoints);
        Assert.Contains("gap or overlap", result.Match(_ => "", e => e.Message));
    }

    private static TerrainDraftPlan Fit(TerrainDraftPoint[] soil, TerrainDraftSize[] sizes, double start, double end) =>
        TerrainDraftGeometry.Plan(soil, sizes, start, end, Endpoints)
            .Match(p => p, e => throw new InvalidOperationException(e.Message));

    private static IEnumerable<double> Endpoints(TerrainDraftPoint[] samples) => [samples[0].Station, samples[^1].Station];
}
