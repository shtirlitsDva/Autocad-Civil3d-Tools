using Autodesk.AutoCAD.Geometry;

using CSharpFunctionalExtensions;

namespace IntersectUtilities.MPE.PlaceLongitudinalBlock;

/// <summary>The pipe a block of an enkelt station sits on, and whether the user chose its point.</summary>
internal sealed record PipeSite(PipeSide Side, bool Chosen);

/// <summary>
/// Where one block goes: the pick it belongs to, its own station (the station of its point), its point and
/// rotation in FV_Fremtid, and, at an enkelt station, its pipe.
/// </summary>
internal sealed record BlockSite(
    LongitudinalBlockPick Pick, double Station, Point3d Point, double Rotation, Maybe<PipeSite> Pipe)
{
    /// <summary>The block on the alignment at the picked station, as before spec #27.</summary>
    internal static BlockSite OnAlignment(LongitudinalBlockPick pick) =>
        new(pick, pick.Station, pick.PlanPoint, pick.Rotation, Maybe<PipeSite>.None);

    /// <summary>The block where the normal at the picked station crosses a side's pipe: that station and rotation.</summary>
    internal static BlockSite OnCrossing(LongitudinalBlockPick pick, PipeSide side, Point3d point) =>
        new(pick, pick.Station, point, pick.Rotation, Maybe.From(new PipeSite(side, false)));

    /// <summary>The block at a point the user chose on a side's pipe: the station and rotation of that point.</summary>
    internal static BlockSite OnChosen(
        LongitudinalBlockPick pick, PipeSide side, Point3d point, double station, double rotation) =>
        new(pick, station, point, rotation, Maybe.From(new PipeSite(side, true)));

    /// <summary>The report's text after the alignment name: the side, and whether it was chosen; empty on the alignment.</summary>
    internal string SideText => Pipe.Match(
        pipe => pipe.Chosen ? $", {pipe.Side.Name}, valgt placering" : $", {pipe.Side.Name}",
        () => string.Empty);
}
