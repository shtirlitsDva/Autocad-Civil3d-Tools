using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

using Autodesk.Civil.DatabaseServices;

using CSharpFunctionalExtensions;

using IntersectUtilities.UtilsCommon;
using IntersectUtilities.UtilsCommon.Enums;

using Norsyn.AecPropertySets;

using AcIntersect = Autodesk.AutoCAD.DatabaseServices.Intersect;
using Entity = Autodesk.AutoCAD.DatabaseServices.Entity;

namespace IntersectUtilities.MPE.PlaceLongitudinalBlock;

/// <summary>One pipe of an enkelt (bonded) pair, as the report and the prompts name it.</summary>
internal sealed record PipeSide(string Name, PipeTypeEnum Type)
{
    internal static readonly PipeSide Frem = new("frem", PipeTypeEnum.Frem);
    internal static readonly PipeSide Retur = new("retur", PipeTypeEnum.Retur);

    /// <summary>Frem first, then retur: the order of a station's blocks and of its prompts.</summary>
    internal static readonly IReadOnlyList<PipeSide> Both = [Frem, Retur];

    /// <summary>Whether the polyline is this side's pipe by its layer: the pipe-type rule of the pipeline size array.</summary>
    internal bool Holds(Entity pipe) => PipeScheduleV2.PipeScheduleV2.GetPipeType(pipe) == Type;
}

/// <summary>Where the alignment's normal at a station crosses one side's pipe, if it does.</summary>
internal sealed record SideCrossing(PipeSide Side, Maybe<Point3d> Point);

/// <summary>
/// The pipes of an enkelt station (spec #27 B2): per side, the FJV polylines of the pick's alignment that are that
/// side's pipe by their layer, crossed by the alignment's normal at the station within <see cref="NormalReach"/> of
/// the alignment. Of several crossings of one side, the one nearest the alignment point. It only reads.
/// </summary>
internal static class EnkeltPipes
{
    internal const double NormalReach = 2.0;

    private static readonly string PipelineSet = PSetDefs.DefinedSets.DriPipelineData.ToString();
    private static readonly string BelongsToAlignment = new PSetDefs.DriPipelineData().BelongsToAlignment.Name;

    /// <summary>The normal at a station, <see cref="NormalReach"/> to either side, and the alignment point on it.</summary>
    private sealed record Normal(Point3d Centre, Point3d From, Point3d To);

    /// <summary>Per side, frem first, the crossing nearest the alignment point, or None.</summary>
    internal static Result<IReadOnlyList<SideCrossing>, AecError> CrossingsAt(
        Database db, Transaction tx, Alignment alignment, string alignmentName, double station) =>
        NormalAt(alignment, alignmentName, station)
            .Bind(normal => PipesOf(db, tx, alignmentName, normal)
                .Bind(pipes => PipeSide.Both.Traverse(side => NearestCrossing(pipes.Where(side.Holds).ToList(), normal)
                    .Map((Maybe<Point3d> point) => new SideCrossing(side, point)))));

    private static Result<Normal, AecError> NormalAt(Alignment alignment, string alignmentName, double station) =>
        AutoCadCall.Run($"normalen ved st. {station:0.###} på {alignmentName}", () => new Normal(
            ProfileViewStationResolver.PointAtStation(alignment, station),
            ProfileViewStationResolver.PointAtStation(alignment, station, -NormalReach),
            ProfileViewStationResolver.PointAtStation(alignment, station, NormalReach)));

    /// <summary>The FJV polylines of the alignment whose extents reach the normal.</summary>
    private static Result<IReadOnlyList<Polyline>, AecError> PipesOf(
        Database db, Transaction tx, string alignmentName, Normal normal) =>
        db.GetFjvPipes(tx)
            .Where(pipe => Reaches(pipe, normal))
            .Traverse(pipe => PropertySetFields.ReadText(pipe, tx, PipelineSet, BelongsToAlignment)
                .Map((Maybe<string> alignment) => (Pipe: pipe, Alignment: alignment)))
            .Map(read => (IReadOnlyList<Polyline>)read
                .Where(x => x.Alignment.Match(name => name == alignmentName, () => false))
                .Select(x => x.Pipe)
                .ToList());

    private static bool Reaches(Polyline pipe, Normal normal) =>
        pipe.Bounds is Extents3d box &&
        Math.Max(normal.From.X, normal.To.X) >= box.MinPoint.X &&
        Math.Min(normal.From.X, normal.To.X) <= box.MaxPoint.X &&
        Math.Max(normal.From.Y, normal.To.Y) >= box.MinPoint.Y &&
        Math.Min(normal.From.Y, normal.To.Y) <= box.MaxPoint.Y;

    private static Result<Maybe<Point3d>, AecError> NearestCrossing(IReadOnlyList<Polyline> pipes, Normal normal) =>
        pipes
            .Traverse(pipe => Crossings(pipe, normal))
            .Map(crossings => crossings
                .SelectMany(points => points)
                .OrderBy(point => point.DistanceHorizontalTo(normal.Centre))
                .TryFirst());

    /// <summary>Where the normal, taken at the polyline's elevation, crosses the polyline.</summary>
    private static Result<IReadOnlyList<Point3d>, AecError> Crossings(Polyline pipe, Normal normal) =>
        AutoCadCall.Run($"skæring mellem normalen og polylinje {pipe.Handle}", () =>
        {
            using Line line = new(PipeTrimmer.InPlaneOf(pipe, normal.From), PipeTrimmer.InPlaneOf(pipe, normal.To));
            using Point3dCollection points = new();
            pipe.IntersectWith(line, AcIntersect.OnBothOperands, points, IntPtr.Zero, IntPtr.Zero);
            return (IReadOnlyList<Point3d>)points.Cast<Point3d>().ToList();
        });
}
