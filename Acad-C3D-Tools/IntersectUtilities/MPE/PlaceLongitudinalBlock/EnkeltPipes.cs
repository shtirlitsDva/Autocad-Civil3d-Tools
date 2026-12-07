using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

using Autodesk.Civil.DatabaseServices;

using CSharpFunctionalExtensions;

using IntersectUtilities.UtilsCommon;
using IntersectUtilities.UtilsCommon.Enums;

using Norsyn.AecPropertySets;

using AcIntersect = Autodesk.AutoCAD.DatabaseServices.Intersect;
using Entity = Autodesk.AutoCAD.DatabaseServices.Entity;
using PointNotOnEntityException = Autodesk.Civil.PointNotOnEntityException;
using Result = CSharpFunctionalExtensions.Result;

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

/// <summary>The alignment's normal at a station, <see cref="EnkeltPipes.NormalReach"/> to either side, and the alignment point on it.</summary>
internal sealed record StationNormal(Point3d Centre, Point3d From, Point3d To);

/// <summary>An enkelt station's normal and, per side, frem first, where it crosses that side's pipe.</summary>
internal sealed record StationCrossings(StationNormal Normal, IReadOnlyList<SideCrossing> Sides);

/// <summary>The FJV polyline nearest a point, the point on it nearest that point, and their distance in plan.</summary>
internal sealed record NearPipe(Polyline Pipe, Point3d Point, double Distance);

/// <summary>
/// The pipes of an enkelt station (spec #27 B2): per side, the FJV polylines of the pick's alignment that are that
/// side's pipe by their layer, crossed by the alignment's normal at the station within <see cref="NormalReach"/> of
/// the alignment. Of several crossings of one side, the one nearest the alignment point. Also the FJV polyline
/// nearest a point the user chooses (B5). It only reads.
/// </summary>
internal static class EnkeltPipes
{
    internal const double NormalReach = 2.0;

    /// <summary>How far from the chosen point the nearest FJV polyline may lie (spec #27 B5, R3).</summary>
    internal const double SnapReach = 1.0;

    private static readonly string PipelineSet = PSetDefs.DefinedSets.DriPipelineData.ToString();
    private static readonly string BelongsToAlignment = new PSetDefs.DriPipelineData().BelongsToAlignment.Name;

    /// <summary>The normal and, per side, frem first, the crossing nearest the alignment point, or None.</summary>
    internal static Result<StationCrossings, AecError> CrossingsAt(
        Database db, Transaction tx, Alignment alignment, string alignmentName, double station) =>
        NormalAt(alignment, alignmentName, station)
            .Bind(normal => PipesOf(db, tx, alignmentName, normal)
                .Bind(pipes => PipeSide.Both.Traverse(side => NearestCrossing(pipes.Where(side.Holds).ToList(), normal)
                    .Map((Maybe<Point3d> point) => new SideCrossing(side, point))))
                .Map(sides => new StationCrossings(normal, sides)));

    /// <summary>The FJV polyline of any alignment nearest the point, within <see cref="SnapReach"/> in plan.</summary>
    internal static Result<Maybe<NearPipe>, AecError> NearestPipe(Database db, Transaction tx, Point3d point) =>
        db.GetFjvPipes(tx)
            .Where(pipe => IsNear(pipe, point))
            .Traverse(pipe => ClosestPoint(pipe, PipeTrimmer.InPlaneOf(pipe, point))
                .Map(closest => new NearPipe(pipe, closest, closest.DistanceHorizontalTo(point))))
            .Map(near => near.Where(pipe => pipe.Distance <= SnapReach).OrderBy(pipe => pipe.Distance).TryFirst());

    /// <summary>Whether the entity's BelongsToAlignment is the alignment; false when it carries none. Attaches no set.</summary>
    internal static Result<bool, AecError> BelongsTo(Entity entity, Transaction tx, string alignmentName) =>
        PropertySetFields.ReadText(entity, tx, PipelineSet, BelongsToAlignment)
            .Map((Maybe<string> alignment) => alignment.Match(name => name == alignmentName, () => false));

    /// <summary>
    /// The plan point at the station and Civil offset (negative to the left), at elevation 0. Alignment.PointLocation
    /// throws Civil's PointNotOnEntityException, which derives from System.Exception, for a station outside the
    /// alignment (Civil 3D .NET API reference, PointLocation(Double, Double, Double, Double), Exceptions).
    /// </summary>
    internal static Result<Point3d, AecError> PointAt(
        Alignment alignment, string alignmentName, double station, double offset)
    {
        double x = 0.0;
        double y = 0.0;
        try
        {
            return AutoCadCall
                .Do(
                    $"punktet ved st. {station:0.###}, forskudt {offset:0.###} m, på {alignmentName}",
                    () => alignment.PointLocation(station, offset, ref x, ref y))
                .Map(() => new Point3d(x, y, 0.0));
        }
        catch (PointNotOnEntityException)
        {
            return Result.Failure<Point3d, AecError>(AecError.Drawing(
                $"st. {station:0.###}, forskudt {offset:0.###} m, ligger uden for {alignmentName}"));
        }
    }

    /// <summary>The block rotation at the station, as ProfileViewStationResolver.TangentRotation gives it.</summary>
    internal static Result<double, AecError> RotationAt(Alignment alignment, string alignmentName, double station)
    {
        (double behind, double ahead) = ProfileViewStationResolver.TangentChord(alignment, station);
        return ahead - behind <= 1e-9
            ? Result.Success<double, AecError>(0.0)
            : PointAt(alignment, alignmentName, behind, 0.0)
                .Bind(from => PointAt(alignment, alignmentName, ahead, 0.0)
                    .Map(to => ProfileViewStationResolver.RotationAlong(from, to)));
    }

    private static Result<Point3d, AecError> ClosestPoint(Polyline pipe, Point3d point) =>
        AutoCadCall.Run($"nærmeste punkt på polylinje {pipe.Handle}", () => pipe.GetClosestPointTo(point, false));

    /// <summary>
    /// The polyline's extents. AutoCAD gives none (a null Bounds) for an entity without geometry; such a polyline
    /// can neither be near a point nor reach a normal.
    /// </summary>
    private static Maybe<Extents3d> ExtentsOf(Polyline pipe)
    {
        Extents3d? bounds = pipe.Bounds;
        return bounds.AsMaybe();
    }

    private static bool IsNear(Polyline pipe, Point3d point) =>
        ExtentsOf(pipe).Match(
            box =>
                point.X >= box.MinPoint.X - SnapReach && point.X <= box.MaxPoint.X + SnapReach &&
                point.Y >= box.MinPoint.Y - SnapReach && point.Y <= box.MaxPoint.Y + SnapReach,
            () => false);

    private static Result<StationNormal, AecError> NormalAt(Alignment alignment, string alignmentName, double station) =>
        PointAt(alignment, alignmentName, station, 0.0)
            .Bind(centre => PointAt(alignment, alignmentName, station, -NormalReach)
                .Bind(from => PointAt(alignment, alignmentName, station, NormalReach)
                    .Map(to => new StationNormal(centre, from, to))));

    /// <summary>The FJV polylines of the alignment whose extents reach the normal.</summary>
    private static Result<IReadOnlyList<Polyline>, AecError> PipesOf(
        Database db, Transaction tx, string alignmentName, StationNormal normal) =>
        db.GetFjvPipes(tx)
            .Where(pipe => Reaches(pipe, normal))
            .Traverse(pipe => BelongsTo(pipe, tx, alignmentName).Map(belongs => (Pipe: pipe, Belongs: belongs)))
            .Map(read => (IReadOnlyList<Polyline>)read
                .Where(x => x.Belongs)
                .Select(x => x.Pipe)
                .ToList());

    private static bool Reaches(Polyline pipe, StationNormal normal) =>
        ExtentsOf(pipe).Match(
            box =>
                Math.Max(normal.From.X, normal.To.X) >= box.MinPoint.X &&
                Math.Min(normal.From.X, normal.To.X) <= box.MaxPoint.X &&
                Math.Max(normal.From.Y, normal.To.Y) >= box.MinPoint.Y &&
                Math.Min(normal.From.Y, normal.To.Y) <= box.MaxPoint.Y,
            () => false);

    private static Result<Maybe<Point3d>, AecError> NearestCrossing(IReadOnlyList<Polyline> pipes, StationNormal normal) =>
        pipes
            .Traverse(pipe => Crossings(pipe, normal))
            .Map(crossings => crossings
                .SelectMany(points => points)
                .OrderBy(point => point.DistanceHorizontalTo(normal.Centre))
                .TryFirst());

    /// <summary>Where the normal, taken at the polyline's elevation, crosses the polyline.</summary>
    private static Result<IReadOnlyList<Point3d>, AecError> Crossings(Polyline pipe, StationNormal normal)
    {
        using Line line = new(PipeTrimmer.InPlaneOf(pipe, normal.From), PipeTrimmer.InPlaneOf(pipe, normal.To));
        using Point3dCollection points = new();
        return AutoCadCall
            .Do(
                $"skæring mellem normalen og polylinje {pipe.Handle}",
                () => pipe.IntersectWith(line, AcIntersect.OnBothOperands, points, IntPtr.Zero, IntPtr.Zero))
            .Map(() => (IReadOnlyList<Point3d>)points.Cast<Point3d>().ToList());
    }
}
