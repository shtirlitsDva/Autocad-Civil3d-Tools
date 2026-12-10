using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using Autodesk.Civil.DatabaseServices;
using CSharpFunctionalExtensions;
using Norsyn.AecPropertySets;
using AcApplication = Autodesk.AutoCAD.ApplicationServices.Core.Application;
using Result = CSharpFunctionalExtensions.Result;

namespace IntersectUtilities
{
    public partial class Intersect
    {
        /// <command>VFALIGN</command>
        /// <summary>Orients a view frame along a picked range and centers it on its assigned station range.</summary>
        /// <category>Plan Production</category>
        /// <execution>Select a view frame and pick the alignment segment that sets its orientation.</execution>
        [CommandMethod("VFALIGN", CommandFlags.Modal | CommandFlags.UsePickSet)]
        public void AlignViewFrame() => PlanProduction.ViewFrameCommands.Run(align: true);

        /// <command>VFCENTER</command>
        /// <summary>Translates a view frame to the center of a picked alignment range.</summary>
        /// <category>Plan Production</category>
        /// <execution>Select a view frame and pick the two ends of the range to center over.</execution>
        [CommandMethod("VFCENTER", CommandFlags.Modal | CommandFlags.UsePickSet)]
        public void CenterViewFrame() => PlanProduction.ViewFrameCommands.Run(align: false);
    }
}

namespace IntersectUtilities.PlanProduction
{
    internal static class ViewFrameCommands
    {
        private const double PointTolerance = 1e-6;
        private const double AngleTolerance = 1e-8;

        internal static void Run(bool align)
        {
            var document = AcApplication.DocumentManager.MdiActiveDocument;
            var editor = document.Editor;

            try
            {
                SelectFrame(editor).Execute(id => EditSelectedFrame(document.Database, editor, id, align));
            }
            catch (System.Exception error)
            {
                var command = align ? "VFALIGN" : "VFCENTER";
                editor.WriteMessage($"\n{command} stopped. {error.Message}");
            }
        }

        private static Maybe<ObjectId> SelectFrame(Editor editor)
        {
            var selection = editor.SelectImplied();
            if (selection.Status == PromptStatus.OK && selection.Value.Count == 1)
            {
                var selectedId = selection.Value.GetObjectIds()[0];
                if (selectedId.ObjectClass.IsDerivedFrom(RXObject.GetClass(typeof(ViewFrame))))
                {
                    editor.SetImpliedSelection(Array.Empty<ObjectId>());
                    return Maybe.From(selectedId);
                }
            }

            var options = new PromptEntityOptions("\nSelect a Civil 3D view frame: ");
            options.SetRejectMessage("\nSelect the view frame border.");
            options.AddAllowedClass(typeof(ViewFrame), exactMatch: true);
            var result = editor.GetEntity(options);
            return result.Status == PromptStatus.OK ? Maybe.From(result.ObjectId) : Maybe<ObjectId>.None;
        }

        private static void EditSelectedFrame(Database database, Editor editor, ObjectId frameId, bool align)
        {
            using var transaction = database.TransactionManager.StartTransaction();
            var frame = (ViewFrame)transaction.GetObject(frameId, OpenMode.ForRead);

            GetAlignment(transaction, frame).Match(
                alignment => SelectRange(editor, alignment.Name, align ? "orientation" : "centering").Execute(range =>
                    Edit(transaction, frame, alignment, range.Start, range.End, align).Match(
                        message =>
                        {
                            transaction.Commit();
                            editor.WriteMessage("\n" + message);
                        },
                        error => editor.WriteMessage("\n" + error.Message))),
                error => editor.WriteMessage("\n" + error.Message));
        }

        private static Result<Alignment, AecError> GetAlignment(Transaction transaction, ViewFrame frame)
        {
            if (frame.IsReferenceObject)
                return Result.Failure<Alignment, AecError>(AecError.Drawing("Open the source drawing to edit this referenced view frame."));

            var alignmentId = frame.AlignmentId;
            if (alignmentId.IsNull || alignmentId.IsErased || transaction.GetObject(alignmentId, OpenMode.ForRead) is not Alignment alignment)
                return Result.Failure<Alignment, AecError>(AecError.Drawing("This view frame has no available source alignment."));

            return Result.Success<Alignment, AecError>(alignment);
        }

        private static Maybe<(Point3d Start, Point3d End)> SelectRange(Editor editor, string alignmentName, string purpose)
        {
            var first = editor.GetPoint($"\nPick the start of the {purpose} range on alignment '{alignmentName}': ");
            if (first.Status != PromptStatus.OK)
                return Maybe<(Point3d, Point3d)>.None;

            var second = editor.GetPoint(new PromptPointOptions($"\nPick the end of the {purpose} range on alignment '{alignmentName}': ")
            {
                UseBasePoint = true,
                BasePoint = first.Value
            });
            if (second.Status != PromptStatus.OK)
                return Maybe<(Point3d, Point3d)>.None;

            var ucsToWorld = editor.CurrentUserCoordinateSystem;
            return Maybe.From((first.Value.TransformBy(ucsToWorld), second.Value.TransformBy(ucsToWorld)));
        }

        private static Result<string, AecError> Edit(Transaction transaction, ViewFrame frame, Alignment alignment,
            Point3d first, Point3d second, bool align)
        {
            var firstStation = PickStation(alignment, first);
            var secondStation = PickStation(alignment, second);
            var start = Math.Min(firstStation, secondStation);
            var end = Math.Max(firstStation, secondStation);
            if (end - start <= PointTolerance)
                return Result.Failure<string, AecError>(AecError.Value("Pick two different locations along the alignment."));

            var bounds = frame.GeometricExtents;
            var center = bounds.MinPoint + (bounds.MaxPoint - bounds.MinPoint) * 0.5;
            if (!align)
                return Result.Success<string, AecError>(CenterOnRange(frame, alignment, center, start, end));

            var frameStart = frame.StartStation;
            var frameEnd = frame.EndStation;
            if (!double.IsFinite(frameStart) || !double.IsFinite(frameEnd) || frameEnd - frameStart <= PointTolerance)
                return Result.Failure<string, AecError>(AecError.Drawing("This view frame has no usable assigned station range."));

            var direction = PointAt(alignment, end, center.Z) - PointAt(alignment, start, center.Z);
            if (direction.Length <= PointTolerance)
                return Result.Failure<string, AecError>(AecError.Value("The endpoints coincide in plan. Pick a range with distinct endpoints."));

            return GetFrameReadingDirection(transaction, frame).Match(
                axis => Result.Success<(double Turn, bool HasReadingDirection), AecError>((
                    Math.Atan2(axis.CrossProduct(direction).Z, axis.DotProduct(direction)), true)),
                () => FindLongEdgeTurn(frame, bounds, center, Math.Atan2(direction.Y, direction.X))
                    .Map(turn => (Turn: turn, HasReadingDirection: false)))
                .Map(plan =>
                {
                    var (target, samples) = GetRangeCenter(alignment, frameStart, frameEnd, center.Z);
                    var displacement = target - center;
                    var coverage = ReportCoverage(frame, bounds, center, target, plan.Turn, samples);
                    var reading = plan.HasReadingDirection ? "" : " Reading direction could not be verified.";
                    if (Math.Abs(plan.Turn) <= AngleTolerance && displacement.Length <= PointTolerance)
                        return $"View frame '{frame.Name}' is already aligned and centered.{reading}{coverage}";

                    frame.UpgradeOpen();
                    frame.TransformBy(Matrix3d.Displacement(displacement) * Matrix3d.Rotation(plan.Turn, Vector3d.ZAxis, center));
                    return FormattableString.Invariant(
                        $"Aligned view frame '{frame.Name}' ({plan.Turn * 180 / Math.PI:+0.00;-0.00;0.00}°) and centered it on {samples.Count} samples from its assigned range {frameStart:F3}–{frameEnd:F3}.{reading}{coverage}");
                });
        }

        private static string CenterOnRange(ViewFrame frame, Alignment alignment, Point3d center, double start, double end)
        {
            var (target, _) = GetRangeCenter(alignment, start, end, center.Z);
            var displacement = target - center;
            var range = FormattableString.Invariant($"{start:F3}–{end:F3}");
            if (displacement.Length <= PointTolerance)
                return $"View frame '{frame.Name}' is already centered on the picked range {range}.";

            frame.UpgradeOpen();
            frame.TransformBy(Matrix3d.Displacement(displacement));
            return $"Centered view frame '{frame.Name}' on the picked range {range}.";
        }

        private static (Point3d Center, List<Point3d> Samples) GetRangeCenter(
            Alignment alignment, double start, double end, double elevation)
        {
            var origin = PointAt(alignment, start, elevation);
            var samples = new List<Point3d> { origin };
            for (var station = Math.Ceiling(start + PointTolerance); station < end - PointTolerance; station++)
                samples.Add(PointAt(alignment, station, elevation));
            samples.Add(PointAt(alignment, end, elevation));

            var offsets = new Vector3d(0, 0, 0);
            foreach (var sample in samples)
                offsets += sample - origin;
            return (origin + offsets / samples.Count, samples);
        }

        private static string ReportCoverage(ViewFrame frame, Extents3d bounds, Point3d center, Point3d target,
            double turn, List<Point3d> samples) =>
            GetFrameEdgeDirection(frame, bounds, center).Match(axis =>
            {
                var across = Vector3d.ZAxis.CrossProduct(axis);
                var reach = bounds.MinPoint.DistanceTo(bounds.MaxPoint);
                var alongBorder = IntersectBorder(frame, center, axis, reach);
                var acrossBorder = IntersectBorder(frame, center, across, reach);
                if (!alongBorder.Crosses(center) || !acrossBorder.Crosses(center))
                    return "";

                var rotation = Matrix3d.Rotation(turn, Vector3d.ZAxis, Point3d.Origin);
                var alongDirection = axis.TransformBy(rotation);
                var acrossDirection = across.TransformBy(rotation);
                var outside = samples.Any(sample =>
                {
                    var offset = sample - target;
                    return Math.Abs(offset.DotProduct(alongDirection)) > alongBorder.Length * 0.5 + PointTolerance ||
                           Math.Abs(offset.DotProduct(acrossDirection)) > acrossBorder.Length * 0.5 + PointTolerance;
                });

                return outside ? " Some stations in the assigned range fall outside the frame at this orientation." : "";
            }, _ => "");

        private static Maybe<Vector3d> GetFrameReadingDirection(Transaction transaction, ViewFrame frame)
        {
            var groupId = frame.GroupId;
            if (groupId.IsNull || groupId.IsErased || transaction.GetObject(groupId, OpenMode.ForRead) is not ViewFrameGroup group)
                return Maybe<Vector3d>.None;

            var frameIndex = group.GetViewFrameIds().IndexOf(frame.ObjectId);
            if (frameIndex < 0)
                return Maybe<Vector3d>.None;

            // The label anchor stores the signed frame axis before the label style adjusts the displayed text.
            foreach (ObjectId labelId in group.GetAvailableViewFrameLabelGroupIds())
            {
                if (labelId.IsNull || labelId.IsErased ||
                    transaction.GetObject(labelId, OpenMode.ForRead) is not ViewFrameLabelGroup labels)
                    continue;

                foreach (var label in labels.SubEntities)
                {
                    if (label.Index != frameIndex)
                        continue;

                    var axis = label.AnchorInfo.DirectionAtLocation;
                    var planAxis = new Vector3d(axis.X, axis.Y, 0);
                    if (planAxis.Length > PointTolerance)
                        return Maybe.From(planAxis);
                }
            }

            return Maybe<Vector3d>.None;
        }

        private static double PickStation(Alignment alignment, Point3d point)
        {
            double station = 0, offset = 0;
            bool outside = false;
            alignment.StationOffsetAcceptOutOfRange(point.X, point.Y, ref station, ref offset, ref outside);
            return station;
        }

        internal static Point3d PointAt(Alignment alignment, double station, double elevation)
        {
            double east = 0, north = 0;
            alignment.PointLocation(station, 0, ref east, ref north);
            return new Point3d(east, north, elevation);
        }

        private static Result<double, AecError> FindLongEdgeTurn(ViewFrame frame, Extents3d bounds, Point3d center, double targetAngle) =>
            GetFrameEdgeDirection(frame, bounds, center).Bind(edge =>
            {
                var reach = bounds.MinPoint.DistanceTo(bounds.MaxPoint);
                var perpendicular = new Vector3d(-edge.Y, edge.X, 0);
                var along = IntersectBorder(frame, center, edge, reach);
                var across = IntersectBorder(frame, center, perpendicular, reach);
                if (!along.Crosses(center) || !across.Crosses(center))
                    return Result.Failure<double, AecError>(UnreadableBorder());

                var edgeAngle = Math.Atan2(edge.Y, edge.X);
                var edgeTurn = Math.IEEERemainder(targetAngle - edgeAngle, Math.PI);
                var otherTurn = Math.IEEERemainder(targetAngle - edgeAngle - Math.PI / 2, Math.PI);
                var difference = along.Length - across.Length;

                if (Math.Abs(difference) <= PointTolerance)
                    return Result.Success<double, AecError>(Math.Abs(edgeTurn) <= Math.Abs(otherTurn) ? edgeTurn : otherTurn);

                return Result.Success<double, AecError>(difference > 0 ? edgeTurn : otherTurn);
            });

        internal static Result<Vector3d, AecError> GetFrameEdgeDirection(ViewFrame frame, Extents3d bounds, Point3d center)
        {
            var reach = bounds.MinPoint.DistanceTo(bounds.MaxPoint);
            var perimeter = new Point3d[12];

            // Six diameters yield at least three consecutive hits on a common edge of a rectangle.
            for (var index = 0; index < 6; index++)
            {
                var angle = index * Math.PI / 6;
                var ray = new Vector3d(Math.Cos(angle), Math.Sin(angle), 0);
                var chord = IntersectBorder(frame, center, ray, reach);
                if (!chord.Crosses(center))
                    return Result.Failure<Vector3d, AecError>(UnreadableBorder());

                perimeter[index] = chord.Forward;
                perimeter[index + 6] = chord.Backward;
            }

            for (var index = 0; index < perimeter.Length; index++)
            {
                var first = perimeter[index];
                var middle = perimeter[(index + 1) % perimeter.Length];
                var last = perimeter[(index + 2) % perimeter.Length];
                var edge = (last - first).GetNormal();
                if ((middle - first).CrossProduct(edge).Length <= PointTolerance)
                    return Result.Success<Vector3d, AecError>(edge);
            }

            return Result.Failure<Vector3d, AecError>(UnreadableBorder());
        }

        private static AecError UnreadableBorder() =>
            AecError.Drawing("Civil 3D could not read the view frame's rectangular border.");

        private static BorderChord IntersectBorder(ViewFrame frame, Point3d center, Vector3d ray, double reach)
        {
            using var line = new Line(center - ray * reach, center + ray * reach);
            var hits = new Point3dCollection();
            frame.IntersectWith(line, Autodesk.AutoCAD.DatabaseServices.Intersect.OnBothOperands, hits, IntPtr.Zero, IntPtr.Zero);

            // At a corner Civil 3D may report the same hit on both adjoining edges.
            var forward = center;
            var backward = center;
            double furthestForward = 0, furthestBackward = 0;
            foreach (Point3d hit in hits)
            {
                var distance = (hit - center).DotProduct(ray);
                if (distance > furthestForward)
                {
                    furthestForward = distance;
                    forward = hit;
                }
                else if (distance < furthestBackward)
                {
                    furthestBackward = distance;
                    backward = hit;
                }
            }

            return new BorderChord(forward, backward);
        }

        private readonly record struct BorderChord(Point3d Forward, Point3d Backward)
        {
            public double Length => Forward.DistanceTo(Backward);

            public bool Crosses(Point3d center) =>
                Forward.DistanceTo(center) > PointTolerance && Backward.DistanceTo(center) > PointTolerance;
        }
    }
}
