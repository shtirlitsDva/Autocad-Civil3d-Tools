using System.Globalization;

using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using Autodesk.Civil.ApplicationServices;
using Autodesk.Civil.DatabaseServices;
using CSharpFunctionalExtensions;
using Norsyn.AecPropertySets;
using AcApplication = Autodesk.AutoCAD.ApplicationServices.Core.Application;
using AcIntersect = Autodesk.AutoCAD.DatabaseServices.Intersect;
using Result = CSharpFunctionalExtensions.Result;

namespace IntersectUtilities
{
    public partial class Intersect
    {
        /// <command>MLFIT</command>
        /// <summary>Reports match-line stations and fits native match lines to adjoining view frames.</summary>
        /// <category>Plan Production</category>
        /// <execution>Review the match-line stations, adjoining frame ranges and proposed fits, then choose Apply.</execution>
        [CommandMethod("MLFIT", CommandFlags.Modal)]
        public void FitMatchLines() => PlanProduction.MatchLineCommands.Run();
    }
}

namespace IntersectUtilities.PlanProduction
{
    internal static class MatchLineCommands
    {
        private const double Tolerance = 1e-5;

        private readonly record struct Segment(Point3d Start, Point3d End)
        {
            public double Length => Start.DistanceTo(End);
            public Vector3d Direction => (End - Start).GetNormal();

            public bool Matches(Segment other) =>
                (Start.DistanceTo(other.Start) <= Tolerance && End.DistanceTo(other.End) <= Tolerance) ||
                (Start.DistanceTo(other.End) <= Tolerance && End.DistanceTo(other.Start) <= Tolerance);
        }

        private sealed record Fit(Segment Current, Segment Target, double Turn)
        {
            public bool NeedsChange => !Current.Matches(Target);
        }

        private sealed record Row(ObjectId Id, string Group, string Name, int Number, double Station,
            string AdjoiningRanges, Result<Fit, AecError> Plan)
        {
            public string Label => $"{Group} / #{Number} {Name} [{Id.Handle}]";
        }

        internal static void Run()
        {
            var document = AcApplication.DocumentManager.MdiActiveDocument;
            var editor = document.Editor;
            try
            {
                var rows = ReadRows(document.Database, CivilApplication.ActiveDocument);
                if (rows.Count == 0)
                {
                    editor.WriteMessage("\nNo match lines were found in this drawing.");
                    return;
                }

                const string lineHeader = "Match line";
                const string rangesHeader = "Adjoining ranges (m)";
                var lineWidth = Math.Max(lineHeader.Length, rows.Max(row => row.Label.Length));
                var rangesWidth = Math.Max(rangesHeader.Length, rows.Max(row => row.AdjoiningRanges.Length));
                editor.WriteMessage($"\n{lineHeader.PadRight(lineWidth)} | {"Raw station",14} | {rangesHeader.PadRight(rangesWidth)} | Fit");

                foreach (var row in rows)
                {
                    var station = row.Station.ToString("0.000000", CultureInfo.InvariantCulture);
                    var description = row.Plan.Match(
                        fit => fit.NeedsChange
                            ? FormattableString.Invariant($"rotate {fit.Turn * 180 / Math.PI:+0.000;-0.000;0.000}°, length {fit.Current.Length:F3} → {fit.Target.Length:F3}")
                            : "already fits",
                        error => error.Message);
                    editor.WriteMessage($"\n{row.Label.PadRight(lineWidth)} | {station,14} | {row.AdjoiningRanges.PadRight(rangesWidth)} | {description}");
                }

                var count = rows.Count(row => row.Plan.Match(fit => fit.NeedsChange, _ => false));
                if (count == 0)
                    return;

                var prompt = new PromptKeywordOptions($"\nFit {count} match line(s)? ") { AllowNone = true };
                prompt.Keywords.Add("Apply");
                prompt.Keywords.Add("ReportOnly");
                prompt.Keywords.Default = "Apply";
                var reply = editor.GetKeywords(prompt);
                if (reply.Status == PromptStatus.None || (reply.Status == PromptStatus.OK && reply.StringResult == "Apply"))
                    Apply(document.Database, editor, rows);
            }
            catch (System.Exception error)
            {
                editor.WriteMessage($"\nMLFIT stopped. {error.Message}");
            }
        }

        private static List<Row> ReadRows(Database database, CivilDocument civil)
        {
            using var transaction = database.TransactionManager.StartTransaction();
            var rows = new List<Row>();
            foreach (ObjectId id in civil.GetViewFrameGroupIds())
            {
                var group = (ViewFrameGroup)transaction.GetObject(id, OpenMode.ForRead);
                var frames = group.GetViewFrameIds().Cast<ObjectId>()
                    .Select(frameId => (ViewFrame)transaction.GetObject(frameId, OpenMode.ForRead))
                    .ToArray();
                var lines = group.GetMatchLineIds().Cast<ObjectId>()
                    .Select(lineId => (MatchLine)transaction.GetObject(lineId, OpenMode.ForRead))
                    .OrderBy(line => line.Station);
                foreach (var line in lines)
                {
                    var adjoining = FindAdjoiningFrames(line, frames);
                    var ranges = adjoining.Match(pair =>
                    {
                        var before = pair.Before.EndStation - pair.Before.StartStation;
                        var after = pair.After.EndStation - pair.After.StartStation;
                        return FormattableString.Invariant($"{pair.Before.Name} {before:F3} / {pair.After.Name} {after:F3}");
                    }, _ => "-");
                    var plan = adjoining.Bind(pair => PlanFit(transaction, line, pair.Before, pair.After));
                    rows.Add(new Row(line.ObjectId, group.Name, line.Name, line.Number, line.Station, ranges, plan));
                }
            }

            return rows;
        }

        private static Result<(ViewFrame Before, ViewFrame After), AecError> FindAdjoiningFrames(MatchLine line, ViewFrame[] frames)
        {
            var alignmentId = line.AlignmentId;
            if (alignmentId.IsNull || alignmentId.IsErased)
                return Result.Failure<(ViewFrame, ViewFrame), AecError>(AecError.Drawing("The source alignment is unavailable."));

            var station = line.Station;
            var preceding = frames.Where(frame => frame.AlignmentId == alignmentId && Math.Abs(frame.EndStation - station) <= Tolerance)
                .Take(2).ToArray();
            var following = frames.Where(frame => frame.AlignmentId == alignmentId && Math.Abs(frame.StartStation - station) <= Tolerance)
                .Take(2).ToArray();
            if (preceding.Length != 1 || following.Length != 1 || preceding[0].ObjectId == following[0].ObjectId)
                return Result.Failure<(ViewFrame, ViewFrame), AecError>(
                    AecError.Drawing("The two adjoining view frames could not be identified by their stations."));

            return Result.Success<(ViewFrame, ViewFrame), AecError>((preceding[0], following[0]));
        }

        private static Result<Fit, AecError> PlanFit(Transaction transaction, MatchLine line, ViewFrame before, ViewFrame after)
        {
            if (line.IsReadOnlyReferenceObject)
                return Result.Failure<Fit, AecError>(AecError.Drawing("Edit this match line in its source drawing."));

            if (transaction.GetObject(line.AlignmentId, OpenMode.ForRead) is not Alignment alignment)
                return Result.Failure<Fit, AecError>(AecError.Drawing("The source alignment is unavailable."));

            try
            {
                return ReadSegment(line).Bind(current => BuildFit(alignment, line.Station, before, after, current));
            }
            catch (Autodesk.AutoCAD.Runtime.Exception error)
            {
                return Result.Failure<Fit, AecError>(AecError.Drawing($"Civil 3D could not read the fit geometry. {error.Message}"));
            }
        }

        private static Result<Fit, AecError> BuildFit(Alignment alignment, double station, ViewFrame before, ViewFrame after, Segment current)
        {
            var anchor = ViewFrameCommands.PointAt(alignment, station, current.Start.Z);

            // Use the alignment's approach and departure to identify the two facing edges through a bend.
            var incoming = anchor - ViewFrameCommands.PointAt(alignment, before.StartStation + (station - before.StartStation) / 2, anchor.Z);
            var outgoing = ViewFrameCommands.PointAt(alignment, station + (after.EndStation - station) / 2, anchor.Z) - anchor;
            var beforeBounds = before.GeometricExtents;
            var afterBounds = after.GeometricExtents;
            var fallback = CenterOf(afterBounds) - CenterOf(beforeBounds);
            if (fallback.Length <= Tolerance)
                fallback = Vector3d.ZAxis.CrossProduct(current.Direction);

            return FacingEdge(before, beforeBounds, incoming.Length > Tolerance ? incoming : fallback).Bind(first =>
                FacingEdge(after, afterBounds, outgoing.Length > Tolerance ? outgoing : fallback).Bind(second =>
                {
                    var direction = Bisect(first, second, current.Direction);
                    var turn = Math.Atan2(current.Direction.CrossProduct(direction).Z, current.Direction.DotProduct(direction));
                    return Clip(before, beforeBounds, anchor, direction).Bind(left =>
                        Clip(after, afterBounds, anchor, direction).Bind(right =>
                        {
                            var lower = Math.Min(left.Start, right.Start);
                            var upper = Math.Max(left.End, right.End);
                            if (lower > Tolerance || upper < -Tolerance)
                                return Result.Failure<Fit, AecError>(AecError.Drawing("The fitted span would miss the stored alignment station."));

                            var target = new Segment(anchor + direction * lower, anchor + direction * upper);
                            return Result.Success<Fit, AecError>(new Fit(current, target, turn));
                        }));
                }));
        }

        private static Result<Vector3d, AecError> FacingEdge(ViewFrame frame, Extents3d bounds, Vector3d travel) =>
            ViewFrameCommands.GetFrameEdgeDirection(frame, bounds, CenterOf(bounds)).Map(edge =>
            {
                var perpendicular = Vector3d.ZAxis.CrossProduct(edge);
                var facing = Math.Abs(edge.DotProduct(travel)) <= Math.Abs(perpendicular.DotProduct(travel))
                    ? edge : perpendicular;

                // Use the same side of increasing station on both frames to resolve the bisector at a bend.
                var travelNormal = Vector3d.ZAxis.CrossProduct(travel);
                return facing.DotProduct(travelNormal) < 0 ? -facing : facing;
            });

        private static Vector3d Bisect(Vector3d first, Vector3d second, Vector3d current)
        {
            var bisector = first + second;
            // At a reversal the signed edges can cancel, leaving their common axis as the fit.
            var direction = bisector.Length <= Tolerance ? first : bisector.GetNormal();
            return direction.DotProduct(current) < 0 ? -direction : direction;
        }

        private static Result<(double Start, double End), AecError> Clip(ViewFrame frame, Extents3d bounds, Point3d anchor, Vector3d axis)
        {
            var reach = anchor.DistanceTo(bounds.MinPoint) + bounds.MinPoint.DistanceTo(bounds.MaxPoint) + 1;
            using var trace = new Line(anchor - axis * reach, anchor + axis * reach);
            var hits = new Point3dCollection();
            frame.IntersectWith(trace, AcIntersect.OnBothOperands, hits, IntPtr.Zero, IntPtr.Zero);
            var distances = hits.Cast<Point3d>().Select(hit => (hit - anchor).DotProduct(axis)).ToArray();
            if (distances.Length >= 2 && distances.Max() - distances.Min() > Tolerance)
                return Result.Success<(double, double), AecError>((distances.Min(), distances.Max()));

            return Result.Failure<(double, double), AecError>(
                AecError.Drawing($"The proposed match line does not cross both edges of view frame '{frame.Name}'."));
        }

        private static Result<Segment, AecError> ReadSegment(MatchLine line)
        {
            var bounds = line.GeometricExtents;
            var min = bounds.MinPoint;
            var max = bounds.MaxPoint;
            var width = max.X - min.X;
            var height = max.Y - min.Y;
            if (max.Z - min.Z > Tolerance || Math.Max(width, height) <= Tolerance)
                return Result.Failure<Segment, AecError>(AecError.Drawing("The match line has no measurable plan length."));

            var rise = new Segment(min, max);
            if (width <= Tolerance || height <= Tolerance)
                return Result.Success<Segment, AecError>(rise);

            // The native Curve endpoints are placeholders. One interior intersection identifies the correct diagonal.
            var x = min.X + width * 0.25;
            using var probe = new Line(new Point3d(x, min.Y - 1, min.Z), new Point3d(x, max.Y + 1, min.Z));
            var hits = new Point3dCollection();
            line.IntersectWith(probe, AcIntersect.OnBothOperands, hits, IntPtr.Zero, IntPtr.Zero);
            if (hits.Count == 1 && Math.Abs(hits[0].Y - (min.Y + height * 0.25)) <= Tolerance)
                return Result.Success<Segment, AecError>(rise);
            if (hits.Count == 1 && Math.Abs(hits[0].Y - (max.Y - height * 0.25)) <= Tolerance)
                return Result.Success<Segment, AecError>(
                    new Segment(new Point3d(min.X, max.Y, min.Z), new Point3d(max.X, min.Y, min.Z)));

            return Result.Failure<Segment, AecError>(AecError.Drawing("Civil 3D could not determine the match line's plan endpoints."));
        }

        private static void Apply(Database database, Editor editor, List<Row> rows)
        {
            using var transaction = database.TransactionManager.StartTransaction();
            var fitted = 0;
            foreach (var row in rows)
                row.Plan.Match(fit =>
                {
                    if (fit.NeedsChange)
                        ApplyOne(database, row, fit).Match(
                            () => fitted++,
                            error => editor.WriteMessage($"\n{row.Label} | {error.Message}"));
                }, _ => { });

            transaction.Commit();
            editor.WriteMessage($"\nFitted {fitted} match line(s).");
        }

        private static UnitResult<AecError> ApplyOne(Database database, Row row, Fit fit)
        {
            try
            {
                using var transaction = database.TransactionManager.StartTransaction();
                var line = (MatchLine)transaction.GetObject(row.Id, OpenMode.ForWrite);
                var scale = fit.Target.Length / fit.Current.Length;
                var transform = Matrix3d.Displacement(fit.Target.Start - fit.Current.Start)
                    * Matrix3d.Rotation(fit.Turn, Vector3d.ZAxis, fit.Current.Start)
                    * Matrix3d.Scaling(scale, fit.Current.Start);
                line.TransformBy(transform);

                return ReadSegment(line).Match(result =>
                {
                    if (!fit.Target.Matches(result) || Math.Abs(line.Station - row.Station) > Tolerance)
                        return UnitResult.Failure(AecError.Drawing("Civil 3D did not retain the requested endpoints and station."));

                    transaction.Commit();
                    return UnitResult.Success<AecError>();
                }, error => UnitResult.Failure(error));
            }
            catch (Autodesk.AutoCAD.Runtime.Exception error)
            {
                return UnitResult.Failure(AecError.Drawing($"Civil 3D could not fit this match line. {error.Message}"));
            }
        }

        private static Point3d CenterOf(Extents3d bounds) =>
            bounds.MinPoint + (bounds.MaxPoint - bounds.MinPoint) * 0.5;
    }
}
