using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using Autodesk.Civil.ApplicationServices;
using Autodesk.Civil.DatabaseServices;
using CSharpFunctionalExtensions;
using IntersectUtilities.LongitudinalProfiles.Quality;
using IntersectUtilities.UtilsCommon;
using Norsyn.AecPropertySets;
using Application = Autodesk.AutoCAD.ApplicationServices.Core.Application;
using Results = CSharpFunctionalExtensions.Result;

namespace IntersectUtilities
{
    public partial class Intersect
    {
        /// <command>CREATETERRAINDRAFT</command>
        /// <summary>Fits a straight-edge casing centreline at the original draft grade breaks with 0.60 m minimum vertical cover.</summary>
        /// <category>Longitudinal Profiles</category>
        /// <execution>
        /// Select a profile view. The original draft method supplies grade-break stations, and the fit weights each elevation by its adjacent station lengths.
        /// The entire original soil profile is checked for vertical cover above the casing.
        /// Provide the project FJV-fremtid pipe-data references. The command draws one centreline polyline per pipe-size range.
        /// Each piece is checked with its own casing size. At a size change, the endpoints share a station and can have different elevations.
        /// </execution>
        [CommandMethod("CREATETERRAINDRAFT", CommandFlags.Modal)]
        public void CreateTerrainDraft() => LongitudinalProfiles.TerrainDraft.TerrainDraftProfileCommand.Run();
    }
}

namespace IntersectUtilities.LongitudinalProfiles.TerrainDraft
{
    internal static class TerrainDraftProfileCommand
    {
        private const string DraftLayer = "0-FJV-PROFILE-TERRAIN-DRAFT";

        internal static void Run()
        {
            var document = Application.DocumentManager.MdiActiveDocument;
            var editor = document.Editor;
            try
            {
                if (CivilApplication.ActiveDocument.Settings.DrawingSettings.UnitZoneSettings.DrawingUnits
                    != Autodesk.Civil.Settings.DrawingUnitType.Meters)
                {
                    editor.WriteMessage("\nCREATETERRAINDRAFT requires Civil drawing units in metres.");
                    return;
                }

                var viewOptions = new PromptEntityOptions("\nSelect profile view: ");
                viewOptions.SetRejectMessage("\nSelect a Civil 3D profile view.");
                viewOptions.AddAllowedClass(typeof(ProfileView), true);
                var viewPick = editor.GetEntity(viewOptions);
                if (viewPick.Status != PromptStatus.OK) return;

                using var transaction = document.Database.TransactionManager.StartTransaction();
                var view = (ProfileView)transaction.GetObject(viewPick.ObjectId, OpenMode.ForRead);
                var alignment = (Alignment)transaction.GetObject(view.AlignmentId, OpenMode.ForRead);
                Result<TerrainDraftPlan, AecError> Plan(QaTerrain terrain)
                {
                    return ReadSoil(terrain).Bind(soil =>
                    {
                        double start = Math.Max(view.StationStart, soil[0].Station);
                        double end = Math.Min(view.StationEnd, soil[^1].Station);
                        if (end <= start)
                            return Results.Failure<TerrainDraftPlan, AecError>(AecError.Drawing("The soil profile does not overlap the view."));
                        return ProfileQaCommands.ReadPipeSizes(alignment, start, end).Match(
                            pipes => TerrainDraftGeometry.Plan(soil,
                                pipes.Sizes.Select(s => new TerrainDraftSize(s.Start, s.End, s.Diameter / 2)).ToArray(),
                                start, end, ReduceLegacySamples),
                            message => Results.Failure<TerrainDraftPlan, AecError>(AecError.Drawing(message)));
                    });
                }

                QaViewMap.Read(view).Match(map => ProfileQaCommands.ReadTerrain(transaction, alignment).Match(terrain =>
                {
                    return Plan(terrain).Match(plan =>
                    {
                        Draw(transaction, document.Database, view, map, plan.CentrelineParts);
                        transaction.Commit();
                        int edges = plan.CentrelineParts.Sum(part => part.Length - 1);
                        editor.WriteMessage($"\n{terrain.Name} | Weighted fit at original grade-break stations."
                            + $"\nDraft centreline has {edges} straight edges in {plan.CentrelineParts.Length} polylines."
                            + $" Minimum calculated vertical casing cover {plan.WorstCover.Depth:F3} m at station {plan.WorstCover.Station:F3} m.");
                        return true;
                    }, error => Report(error.Message));
                }, Report), Report);

                bool Report(string message)
                {
                    editor.WriteMessage($"\nCREATETERRAINDRAFT: {message}");
                    return false;
                }
            }
            catch (System.Exception error)
            {
                editor.WriteMessage($"\nCREATETERRAINDRAFT stopped: {error.Message}");
            }
        }

        private static IEnumerable<double> ReduceLegacySamples(TerrainDraftPoint[] samples) =>
            DouglasPeuckerReduction.DouglasPeuckerReductionMethod(
                samples.Select(point => new Point2d(point.Station, point.Elevation)).ToList(),
                TerrainDraftGeometry.LegacyBreakTolerance).Select(point => point.X);

        private static Result<TerrainDraftPoint[], AecError> ReadSoil(QaTerrain terrain)
        {
            var points = new List<TerrainDraftPoint>();
            foreach (var segment in terrain.Segments)
            {
                double z = segment.At(segment.Start);
                if (points.Count == 0)
                    points.Add(new(segment.Start, z));
                else if (Math.Abs(segment.Start - points[^1].Station) > QaGeometry.StationTolerance ||
                         Math.Abs(z - points[^1].Elevation) > QaGeometry.StationTolerance)
                    return Results.Failure<TerrainDraftPoint[], AecError>(
                        AecError.Drawing($"The soil profile has a gap or discontinuity at station {segment.Start:F3} m."));
                points.Add(new(segment.End, segment.At(segment.End)));
            }
            return points.Count >= 2
                ? Results.Success<TerrainDraftPoint[], AecError>(points.ToArray())
                : Results.Failure<TerrainDraftPoint[], AecError>(AecError.Drawing("The soil profile has no terrain segments."));
        }

        private static void Draw(Transaction transaction, Database database, ProfileView view, QaViewMap map,
            TerrainDraftPoint[][] parts)
        {
            var layers = (LayerTable)transaction.GetObject(database.LayerTableId, OpenMode.ForRead);
            if (!layers.Has(DraftLayer))
            {
                layers.UpgradeOpen();
                using var layer = new LayerTableRecord
                {
                    Name = DraftLayer,
                    IsPlottable = false,
                    Color = Color.FromColorIndex(ColorMethod.ByAci, 1)
                };
                layers.Add(layer);
                transaction.AddNewlyCreatedDBObject(layer, true);
            }

            var owner = (BlockTableRecord)transaction.GetObject(view.OwnerId, OpenMode.ForWrite);
            var layerId = layers[DraftLayer];
            foreach (var points in parts)
            {
                using var line = new Polyline(points.Length);
                line.SetDatabaseDefaults(database);
                line.LayerId = layerId;
                for (int i = 0; i < points.Length; i++)
                {
                    var point = points[i];
                    var xy = new Point2d(map.X + (point.Station - map.Station) * map.ScaleX,
                        map.Y + (point.Elevation - map.Elevation) * map.ScaleY);
                    line.AddVertexAt(i, xy, 0, 0, 0);
                }
                owner.AppendEntity(line);
                transaction.AddNewlyCreatedDBObject(line, true);
            }
        }
    }
}
