using System.Globalization;
using System.IO;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using Autodesk.Civil.DatabaseServices;
using CSharpFunctionalExtensions;
using IntersectUtilities.PipelineNetworkSystem;
using IntersectUtilities.PipelineNetworkSystem.PipelineSizeArray;
using IntersectUtilities.UtilsCommon;
using IntersectUtilities.UtilsCommon.DataManager;
using IntersectUtilities.UtilsCommon.Enums;
using Application = Autodesk.AutoCAD.ApplicationServices.Core.Application;
using Entity = Autodesk.AutoCAD.DatabaseServices.Entity;
using AcadException = Autodesk.AutoCAD.Runtime.Exception;
using Result = CSharpFunctionalExtensions.Result;
using Schedule = IntersectUtilities.PipeScheduleV2.PipeScheduleV2;
using static IntersectUtilities.UtilsCommon.Utils;

namespace IntersectUtilities
{
    public partial class Intersect
    {
        /// <command>CREATE3DTRACEFROMMIDTPROFILE</command>
        /// <summary>Exports MIDT centrelines as layered 3D polylines to a separate DWG.</summary>
        /// <category>Longitudinal Profiles</category>
        /// <execution>
        /// Run in the longitudinal-profile DWG. The command uses the project's FJV_fremtid
        /// pipe sizes. Open the exported DWG to run PRINT3DPIPEVOLUMESUMMARY.
        /// </execution>
        [CommandMethod("CREATE3DTRACEFROMMIDTPROFILE", CommandFlags.Modal)]
        public void Create3DTraceFromMidtProfile() =>
            LongitudinalProfiles.ModelSpacePipeTraces.Export(Application.DocumentManager.MdiActiveDocument);

        /// <command>PRINT3DPIPEVOLUMESUMMARY</command>
        /// <summary>Reports 3D pipe lengths, plan trench lengths and water volumes.</summary>
        /// <category>PipeSchedule</category>
        /// <execution>
        /// Run in the 3D MIDT export DWG and review the table in F2. Supply and return
        /// are grouped as ENKELT. Twin uses one route length and the volume of both carriers.
        /// </execution>
        [CommandMethod("PRINT3DPIPEVOLUMESUMMARY", CommandFlags.Modal)]
        public void Print3DPipeVolumeSummary() =>
            LongitudinalProfiles.ModelSpacePipeTraces.Report(Application.DocumentManager.MdiActiveDocument);
    }
}

namespace IntersectUtilities.LongitudinalProfiles
{
    internal static class ModelSpacePipeTraces
    {
        private const double SampleStep = 0.1;
        private const double ChordTolerance = 0.0001;
        private const double StationTolerance = 1e-7;
        private static readonly char[] ProfileNameSeparators = [' ', '_', '-'];

        private readonly record struct PipeSize(PipeSystemEnum System, PipeTypeEnum Type, int Dn)
        {
            public string Layer => Schedule.GetLayerName(Dn, System, Type);
            public bool IsValid => Dn > 0 && System != PipeSystemEnum.Ukendt &&
                Type is PipeTypeEnum.Frem or PipeTypeEnum.Retur or PipeTypeEnum.Enkelt or PipeTypeEnum.Twin;
            public PipeSize VolumeGroup => Type is PipeTypeEnum.Frem or PipeTypeEnum.Retur
                ? this with { Type = PipeTypeEnum.Enkelt } : this;

            public static PipeSize FromLayer(string layer) =>
                new(Schedule.GetPipeSystem(layer), Schedule.GetPipeType(layer), Schedule.GetPipeDN(layer));
        }

        private readonly record struct TraceError(string Message);
        private sealed record Trace(PipeSize Size, List<Point3d> Points);
        private sealed record AlignmentTraces(List<Trace> Traces, double CoveredStationLength);

        internal static void Export(Document document)
        {
            Editor editor = document.Editor;
            try
            {
                if (DataReferencesOptions.Create() is not DataReferencesOptions references)
                    return;

                using Database plan = new DataManager(references).Fremtid();
                editor.WriteMessage($"\nPipe-size source: {plan.Filename}");
                List<Trace> traces = CollectTraces(document.Database, plan, editor);
                if (traces.Count == 0)
                {
                    editor.WriteMessage("\nNo MIDT traces could be exported.");
                    return;
                }

                string source = document.Database.Filename;
                var options = new PromptSaveFileOptions("\nSave the layered 3D MIDT drawing")
                {
                    Filter = "Drawing (*.dwg)|*.dwg",
                    InitialFileName = Path.GetFileNameWithoutExtension(source) + "_3D_Midtprofil.dwg"
                };
                if (Path.GetDirectoryName(source) is { Length: > 0 } directory && Directory.Exists(directory))
                    options.InitialDirectory = directory;
                PromptFileNameResult destination = editor.GetFileNameForSave(options);
                if (destination.Status != PromptStatus.OK)
                    return;

                string output = Path.GetFullPath(destination.StringResult);
                if (SameFile(output, source) || SameFile(output, plan.Filename))
                {
                    editor.WriteMessage("\nChoose a destination other than the profile or FJV_fremtid drawing.");
                    return;
                }

                int count = SaveDrawing(output, traces);
                editor.WriteMessage($"\nExported {count} 3D pipe polylines to {output}");
            }
            catch (System.Exception error)
            {
                editor.WriteMessage($"\nMIDT export failed: {error.Message}");
            }
        }

        private static bool SameFile(string output, string input) =>
            Path.IsPathFullyQualified(input) &&
            string.Equals(output, Path.GetFullPath(input), StringComparison.OrdinalIgnoreCase);

        private static List<Trace> CollectTraces(Database source, Database plan, Editor editor)
        {
            using Transaction sourceTx = source.TransactionManager.StartTransaction();
            using Transaction planTx = plan.TransactionManager.StartTransaction();
            // The profile checks use the same property and size-array factory.
            var linked = plan.GetFjvEntities(planTx).ToLookup(entity =>
                PropertySetManager.TryReadNonDefinedPropertySetObject(
                    entity, "DriPipelineData", "BelongsToAlignment", out object value)
                    ? Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty
                    : string.Empty, StringComparer.OrdinalIgnoreCase);

            var traces = new List<Trace>();
            int warnings = 0;
            foreach (Alignment alignment in source.HashSetOfType<Alignment>(sourceTx).OrderBy(a => a.Name))
            {
                Profile[] profiles = alignment.GetProfileIds().Cast<ObjectId>()
                    .Select(id => (Profile)sourceTx.GetObject(id, OpenMode.ForRead))
                    .Where(profile => profile.Name.Split(ProfileNameSeparators, StringSplitOptions.RemoveEmptyEntries)
                        .Contains("MIDT", StringComparer.OrdinalIgnoreCase)).ToArray();
                Entity[] pipes = linked[alignment.Name].ToArray();
                if (profiles.Length == 0 && pipes.Length == 0)
                    continue;

                if (profiles.Length != 1)
                {
                    Warn(profiles.Length == 0 ? "no MIDT profile." :
                        $"multiple MIDT profiles ({string.Join(", ", profiles.Select(p => p.Name))}).");
                    continue;
                }

                if (pipes.Length == 0)
                {
                    Warn("no linked pipe data in FJV_fremtid.");
                    continue;
                }

                BuildTraces(alignment, profiles[0], pipes).Match(result =>
                {
                    traces.AddRange(result.Traces);
                    double missing = alignment.EndingStation - alignment.StartingStation - result.CoveredStationLength;
                    if (missing > StationTolerance)
                        Warn($"{missing:F3} m of station range has no complete MIDT and pipe-size coverage.");
                }, error => Warn(error.Message));

                void Warn(string message)
                {
                    warnings++;
                    editor.WriteMessage($"\n{alignment.Name}: {message}");
                }
            }

            if (warnings > 0 && traces.Count > 0)
                editor.WriteMessage($"\nExport is partial. Review the {warnings} alignment warning(s) above.");
            // The legacy pipeline helpers can create temporary alignment geometry or attach defaults.
            // Disposing these input transactions without a commit rolls those changes back.
            return traces;
        }

        private static Result<AlignmentTraces, TraceError> BuildTraces(
            Alignment alignment, Profile profile, Entity[] pipes)
        {
            SizeEntryV2[] sizes;
            try
            {
                sizes = PipelineSizeArrayFactory.CreateSizeArray(PipelineV2Factory.Create(pipes, alignment))
                    .Sizes.OrderBy(s => s.StartStation).ToArray();
            }
            catch (System.Exception error)
            {
                return Result.Failure<AlignmentTraces, TraceError>(new($"pipe sizes could not be resolved. {error.Message}"));
            }

            // Without a size-defining component, the legacy factory can report a single size
            // even when linked polylines have different layer sizes.
            var resolvedSizes = sizes.Select(s => new PipeSize(s.System, s.Type, s.DN).VolumeGroup).ToHashSet();
            string[] unresolvedLayers = pipes.OfType<Polyline>().Select(p => p.Layer)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(layer => !resolvedSizes.Contains(PipeSize.FromLayer(layer).VolumeGroup)).ToArray();
            if (unresolvedLayers.Length > 0)
                return Result.Failure<AlignmentTraces, TraceError>(
                    new($"pipe-size ranges do not account for these linked layers: {string.Join(", ", unresolvedLayers)}."));

            ProfileEntity[] segments = profile.Entities.Cast<ProfileEntity>().OrderBy(e => e.StartStation).ToArray();
            if (segments.Length == 0)
                return Result.Failure<AlignmentTraces, TraceError>(new("MIDT has no profile geometry."));

            double previousEnd = double.NegativeInfinity;
            foreach (ProfileEntity segment in segments)
            {
                if (!double.IsFinite(segment.StartStation) || !double.IsFinite(segment.EndStation) ||
                    segment.EndStation <= segment.StartStation || segment.StartStation < previousEnd - StationTolerance)
                    return Result.Failure<AlignmentTraces, TraceError>(new("MIDT has invalid or overlapping station ranges."));
                previousEnd = segment.EndStation;
            }

            var horizontalBreaks = new SortedSet<double>();
            foreach (AlignmentEntity entity in alignment.Entities)
            {
                for (int i = 0; i < entity.SubEntityCount; i++)
                {
                    horizontalBreaks.Add(entity[i].StartStation);
                    horizontalBreaks.Add(entity[i].EndStation);
                }
            }

            var traces = new List<Trace>();
            double covered = 0;
            previousEnd = alignment.StartingStation;
            try
            {
                foreach (SizeEntryV2 entry in sizes)
                {
                    // The size-array factory starts its first range at zero by convention.
                    double start = entry.StartStation == 0 && previousEnd == alignment.StartingStation
                        ? previousEnd : Math.Max(entry.StartStation, alignment.StartingStation);
                    double end = Math.Min(entry.EndStation, alignment.EndingStation);
                    if (end - start <= StationTolerance)
                        continue;

                    var size = new PipeSize(entry.System, entry.Type, entry.DN);
                    if (!size.IsValid || !double.IsFinite(start) || !double.IsFinite(end) ||
                        start < previousEnd - StationTolerance)
                        return Result.Failure<AlignmentTraces, TraceError>(new("pipe sizes have invalid or overlapping station ranges."));

                    previousEnd = end;
                    var points = new List<Point3d>();
                    double traceEnd = double.NegativeInfinity;
                    foreach (ProfileEntity segment in segments)
                    {
                        double from = Math.Max(start, segment.StartStation);
                        double to = Math.Min(end, segment.EndStation);
                        if (to - from <= StationTolerance)
                            continue;

                        Point3d first = Sample(alignment, profile, segment, from);
                        if (points.Count == 0 || from - traceEnd > StationTolerance ||
                            points[^1].DistanceTo(first) > StationTolerance)
                        {
                            points = [first];
                            traces.Add(new Trace(size, points));
                        }

                        double station = from;
                        foreach (double next in horizontalBreaks.GetViewBetween(from, to))
                        {
                            if (next - station <= StationTolerance || to - next <= StationTolerance)
                                continue;
                            AppendSamples(next);
                        }
                        AppendSamples(to);
                        traceEnd = to;
                        covered += to - from;

                        void AppendSamples(double next)
                        {
                            int steps = (int)Math.Ceiling((next - station) / SampleStep);
                            double edgeStart = station;
                            for (int i = 1; i <= steps; i++)
                            {
                                double edgeEnd = i == steps ? next : station + (next - station) * i / steps;
                                AppendEdge(edgeStart, points[^1], edgeEnd, Sample(alignment, profile, segment, edgeEnd));
                                edgeStart = edgeEnd;
                            }
                            station = next;
                        }

                        void AppendEdge(double fromStation, Point3d fromPoint, double toStation, Point3d toPoint)
                        {
                            if (toStation - fromStation > 2 * StationTolerance)
                            {
                                double stationAtMiddle = fromStation + (toStation - fromStation) / 2;
                                Point3d actualMiddle = Sample(alignment, profile, segment, stationAtMiddle);
                                Point3d chordMiddle = fromPoint + fromPoint.GetVectorTo(toPoint) * 0.5;
                                if (actualMiddle.DistanceTo(chordMiddle) > ChordTolerance)
                                {
                                    AppendEdge(fromStation, fromPoint, stationAtMiddle, actualMiddle);
                                    AppendEdge(stationAtMiddle, actualMiddle, toStation, toPoint);
                                    return;
                                }
                            }
                            points.Add(toPoint);
                        }
                    }
                }
            }
            catch (AcadException error)
            {
                return Result.Failure<AlignmentTraces, TraceError>(new($"could not sample the alignment and MIDT. {error.Message}"));
            }

            if (traces.Count == 0)
                return Result.Failure<AlignmentTraces, TraceError>(new("MIDT and the pipe-size ranges do not overlap."));
            if (traces.SelectMany(trace => trace.Points).Any(p =>
                !double.IsFinite(p.X) || !double.IsFinite(p.Y) || !double.IsFinite(p.Z)))
                return Result.Failure<AlignmentTraces, TraceError>(new("MIDT or the alignment yielded invalid coordinates."));
            return Result.Success<AlignmentTraces, TraceError>(new(traces, covered));
        }

        private static Point3d Sample(Alignment alignment, Profile profile, ProfileEntity segment, double station)
        {
            double x = 0, y = 0;
            alignment.PointLocation(station, 0, ref x, ref y);
            double z = station == segment.StartStation ? segment.StartElevation :
                station == segment.EndStation ? segment.EndElevation : profile.ElevationAt(station);
            return new Point3d(x, y, z);
        }

        private static int SaveDrawing(string path, List<Trace> traces)
        {
            using var output = new Database(true, true)
            {
                Insunits = UnitsValue.Meters,
                // Civil 3D can reset the insertion units on open when MEASUREMENT is English.
                Measurement = MeasurementValue.Metric
            };
            using Transaction tx = output.TransactionManager.StartTransaction();
            var blockTable = (BlockTable)tx.GetObject(output.BlockTableId, OpenMode.ForRead);
            var modelSpace = (BlockTableRecord)tx.GetObject(blockTable[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
            var layers = (LayerTable)tx.GetObject(output.LayerTableId, OpenMode.ForWrite);

            int count = 0;
            foreach (Trace trace in traces)
            {
                // Each bonded carrier uses the same design centreline because there is one MIDT per alignment.
                // Its two standard layers let the report recognise one physical pipe per trace.
                if (trace.Size.Type == PipeTypeEnum.Twin)
                    AddPolyline(trace, PipeTypeEnum.Twin);
                else
                {
                    AddPolyline(trace, PipeTypeEnum.Frem);
                    AddPolyline(trace, PipeTypeEnum.Retur);
                }
            }

            tx.Commit();
            output.SaveAs(path, DwgVersion.Current);
            return count;

            void AddPolyline(Trace trace, PipeTypeEnum type)
            {
                PipeSize size = trace.Size with { Type = type };
                string layerName = size.Layer;
                if (!layers.Has(layerName))
                {
                    using var layer = new LayerTableRecord
                    {
                        Name = layerName,
                        Color = Color.FromColorIndex(ColorMethod.ByAci, Schedule.GetLayerColor(size.System, type)),
                        LinetypeObjectId = output.ContinuousLinetype
                    };
                    layers.Add(layer);
                    tx.AddNewlyCreatedDBObject(layer, true);
                }

                using var polyline = new Polyline3d(Poly3dType.SimplePoly,
                    new Point3dCollection(trace.Points.ToArray()), false);
                polyline.SetDatabaseDefaults(output);
                polyline.LayerId = layers[layerName];
                modelSpace.AppendEntity(polyline);
                tx.AddNewlyCreatedDBObject(polyline, true);
                count++;
            }
        }

        internal static void Report(Document document)
        {
            Editor editor = document.Editor;
            try
            {
                Database drawing = document.Database;
                UnitsValue units = drawing.Insunits;
                double metresPerUnit = units is UnitsValue.Undefined or UnitsValue.Meters
                    ? 1.0 : UnitsConverter.GetConversionFactor(units, UnitsValue.Meters);
                var rows = new Dictionary<PipeSize, PipeLengths>();
                int skipped = 0;
                using Transaction tx = drawing.TransactionManager.StartTransaction();
                var blocks = (BlockTable)tx.GetObject(drawing.BlockTableId, OpenMode.ForRead);
                var model = (BlockTableRecord)tx.GetObject(blocks[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                RXClass polylineClass = RXClass.GetClass(typeof(Polyline3d));
                foreach (ObjectId id in model)
                {
                    if (id.ObjectClass != polylineClass)
                        continue;
                    var polyline = (Polyline3d)tx.GetObject(id, OpenMode.ForRead);
                    string layer = polyline.Layer.Split('|')[^1].ToUpperInvariant();
                    if (!layer.StartsWith("FJV-", StringComparison.Ordinal))
                        continue;
                    var size = PipeSize.FromLayer(layer);
                    if (!size.IsValid || !string.Equals(size.Layer, layer, StringComparison.Ordinal))
                    {
                        Skip("unrecognised pipe layer");
                        continue;
                    }
                    if (polyline.PolyType != Poly3dType.SimplePoly)
                    {
                        Skip("fit or spline 3D polyline");
                        continue;
                    }

                    double boreMm = Schedule.GetPipeId(polyline);
                    if (!double.IsFinite(boreMm) || boreMm <= 0)
                    {
                        Skip("missing internal diameter in PipeScheduleV2");
                        continue;
                    }
                    var (spatial, horizontal) = Measure(polyline, tx);
                    if (!double.IsFinite(spatial) || spatial <= 0)
                    {
                        Skip("invalid or zero 3D length");
                        continue;
                    }

                    bool twin = size.Type == PipeTypeEnum.Twin;
                    bool bondedPair = size.Type == PipeTypeEnum.Enkelt;
                    double pipe = spatial * metresPerUnit * (bondedPair ? 2 : 1);
                    double plan = horizontal * metresPerUnit;
                    double trench = plan * (twin || bondedPair ? 1 : 0.5);
                    double boreRadiusMetres = boreMm / 2000;
                    PipeSize key = size.VolumeGroup;
                    rows[key] = rows.GetValueOrDefault(key).Add(new(pipe, trench,
                        pipe * Math.PI * boreRadiusMetres * boreRadiusMetres * (twin ? 2 : 1),
                        size.Type == PipeTypeEnum.Frem ? plan : 0,
                        size.Type == PipeTypeEnum.Retur ? plan : 0));

                    void Skip(string reason)
                    {
                        skipped++;
                        editor.WriteMessage($"\nSkipped {polyline.Handle} on {polyline.Layer}: {reason}.");
                    }
                }

                if (rows.Count == 0)
                {
                    editor.WriteMessage("\nNo measurable 3D pipe polylines found in model space.");
                    return;
                }

                editor.WriteMessage("\n\n3D pipe volume summary (PipeScheduleV2)");
                if (units == UnitsValue.Undefined)
                    editor.WriteMessage("\nDrawing units are unspecified. Lengths are interpreted as metres.");
                editor.WriteMessage($"\n{"Pipe layer",-27}{"3D pipe (m)",15}{"Plan trench (m)",18}{"Volume (m³)",16}");
                PipeLengths total = default;
                foreach (var (size, lengths) in rows
                    .OrderBy(row => row.Key.System != PipeSystemEnum.Stål)
                    .ThenBy(row => row.Key.System)
                    .ThenByDescending(row => row.Key.Dn)
                    .ThenBy(row => row.Key.Type != PipeTypeEnum.Enkelt))
                {
                    PrintRow(size.Layer, lengths);
                    total = total.Add(lengths);
                }
                PrintRow("TOTAL", total);

                foreach (var (size, lengths) in rows.Where(row => Math.Abs(row.Value.Supply - row.Value.Return) > 0.01))
                    editor.WriteMessage($"\n{size.Layer}: FREM and RETUR plan lengths differ ({lengths.Supply:F2} m / {lengths.Return:F2} m). Trench uses half their combined length.");
                if (skipped > 0)
                    editor.WriteMessage($"\nTotal excludes {skipped} skipped FJV 3D polyline(s).");

                void PrintRow(string label, PipeLengths lengths) =>
                    editor.WriteMessage($"\n{label,-27}{lengths.Pipe,15:F2}{lengths.Trench,18:F2}{lengths.Volume,16:F3}");
            }
            catch (System.Exception error)
            {
                editor.WriteMessage($"\n3D pipe volume summary failed: {error.Message}");
            }
        }

        private static (double Spatial, double Horizontal) Measure(Polyline3d polyline, Transaction tx)
        {
            double spatial = 0, horizontal = 0;
            Point3d first = default, previous = default;
            int count = 0;
            foreach (ObjectId id in polyline)
            {
                Point3d point = ((PolylineVertex3d)tx.GetObject(id, OpenMode.ForRead)).Position;
                if (count++ == 0)
                    first = point;
                else
                    AddEdge(previous, point);
                previous = point;
            }
            if (polyline.Closed && count > 1)
                AddEdge(previous, first);
            return (spatial, horizontal);

            void AddEdge(Point3d from, Point3d to)
            {
                spatial += from.DistanceTo(to);
                horizontal += new Point2d(from.X, from.Y).GetDistanceTo(new Point2d(to.X, to.Y));
            }
        }

        private readonly record struct PipeLengths(double Pipe, double Trench, double Volume, double Supply, double Return)
        {
            public PipeLengths Add(PipeLengths other) =>
                new(Pipe + other.Pipe, Trench + other.Trench, Volume + other.Volume,
                    Supply + other.Supply, Return + other.Return);
        }
    }
}
