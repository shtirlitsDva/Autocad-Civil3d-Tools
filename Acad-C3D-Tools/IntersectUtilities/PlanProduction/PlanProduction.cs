using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using Autodesk.Civil;
using Autodesk.Civil.ApplicationServices;
using Autodesk.Civil.DatabaseServices;
using Autodesk.Civil.DatabaseServices.Styles;
using Autodesk.Civil.DataShortcuts;
using Autodesk.Gis.Map;
using Autodesk.Gis.Map.ObjectData;
using Autodesk.Gis.Map.Utilities;
using Autodesk.Aec.PropertyData;
using Autodesk.Aec.PropertyData.DatabaseServices;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using CSharpFunctionalExtensions;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using System.Data;
using MoreLinq;
using GroupByCluster;
using IntersectUtilities.UtilsCommon;
using IntersectUtilities.UtilsCommon.DataManager.CsvData;
using static IntersectUtilities.UtilsCommon.Utils;
using Dreambuild.AutoCAD;

using static IntersectUtilities.Enums;
using static IntersectUtilities.HelperMethods;
using static IntersectUtilities.Utils;
using static IntersectUtilities.PipeScheduleV2.PipeScheduleV2;

using static IntersectUtilities.UtilsCommon.UtilsDataTables;
using static IntersectUtilities.UtilsCommon.UtilsODData;

using BlockReference = Autodesk.AutoCAD.DatabaseServices.BlockReference;
using CivSurface = Autodesk.Civil.DatabaseServices.Surface;
using DataType = Autodesk.Gis.Map.Constants.DataType;
using Entity = Autodesk.AutoCAD.DatabaseServices.Entity;
using ObjectIdCollection = Autodesk.AutoCAD.DatabaseServices.ObjectIdCollection;
using Oid = Autodesk.AutoCAD.DatabaseServices.ObjectId;
using OpenMode = Autodesk.AutoCAD.DatabaseServices.OpenMode;
using Application = Autodesk.AutoCAD.ApplicationServices.Application;
using Label = Autodesk.Civil.DatabaseServices.Label;
using DBObject = Autodesk.AutoCAD.DatabaseServices.DBObject;
using System.Text.Json;
using IntersectUtilities.DynamicBlocks;
using System.Text.Encodings.Web;
using System.Text.Unicode;
using Plane = Autodesk.AutoCAD.Geometry.Plane;
using NetTopologySuite.Triangulate;
using IntersectUtilities.LongitudinalProfiles;
using NetTopologySuite.Algorithm;
using SharpKml.Base;
using IntersectUtilities.UtilsCommon.DataManager;
using IntersectUtilities.PlanProduction;

namespace IntersectUtilities
{
    public partial class Intersect
    {
        /// <command>FINALIZESHEETSAUTO</command>
        /// <summary>
        /// Automatically finalizes the sheets by resetting profile views, importing styles, and applying styles.
        /// USE THIS COMMAND TO MANUALLY FINALIZE SHEETS.
        /// </summary>
        /// <category>Sheet Management</category>
        [CommandMethod("FINALIZESHEETSAUTO")]
        public void finalizesheetsauto()
        {
            var dro = DataReferencesOptions.Create();
            if (dro == null) return;
            if (!finalizesheetscore(dro)) return;
            prdDbg("FINISHED!");
        }

        /// <command>FINALIZESHEETSAHK</command>
        /// <summary>
        /// Finalizes the sheets using a specified path for DataReferencesOptions read from temp file.
        /// THIS IS USED FOR SHEET CREATION AUTOMATION WITH AUTOHOTKEY.
        /// DO NOT USE THIS COMMAND WITH MANUAL SHEET FINALIZATION.
        /// </summary>
        /// <category>Sheet Management</category>
        [CommandMethod("FINALIZESHEETSAHK")]
        public void finalizesheetsahk()
        {
            var droText = File.ReadAllLines(Environment.ExpandEnvironmentVariables("%temp%") + "\\DRO.txt");
            DataReferencesOptions dro = new DataReferencesOptions(droText[0], droText[1]);
            if (droText.Length == 3 && Guid.TryParseExact(droText[2], "N", out Guid runId))
            {
                string receiptPath = Path.Combine(Path.GetTempPath(), $"P3-finalize-{runId:N}.txt");
                string drawing = Path.GetFileName(Application.DocumentManager.MdiActiveDocument.Name);
                string result;
                try
                {
                    result = finalizesheetscore(dro) ? "completed" : "stopped";
                }
                catch (System.Exception ex)
                {
                    result = "crashed";
                    prdDbg(ex);
                }

                File.WriteAllLines(receiptPath, [result, drawing]);
                return;
            }

            if (!finalizesheetscore(dro)) return;
            Interaction.TaskDialog("Finilization finished!", "OK", "Not OK");
        }

        private bool finalizesheetscore(DataReferencesOptions dro)
        {
            // DK vs DE finalization differs only in: the profile-view style
            // (DK "1:250:100" = 2.5x / DE "1:200:50 DE" = 4x exaggeration), the elevation-description prefix
            // ("K:" / "Hö:", assigned in createlerdatapssmethod2), and a DE-only pass at the
            // very end that replaces the Civil projection labels with German NPPLs. The active
            // configuration (set via NSCMD, e.g. DKv1 / DKv2 / DEv1) is the single switch.
            bool german = ConfigurationManager.ActiveConfiguration?.StartsWith(
                "DE", StringComparison.OrdinalIgnoreCase) == true;

            var report = new FinalizeSheetsReport(FinalizeStep.Sequence(german));
            try
            {
                bool finished = finalizesheetssteps(dro, german, report);
                if (finished) report.Finished();
                else report.Stopped();
                report.Print();
                return finished;
            }
            catch (System.Exception ex)
            {
                // Last-resort guard, for the report only: the exception propagates exactly as before.
                report.Crashed(ex);
                report.Print();
                throw;
            }
        }

        private bool finalizesheetssteps(DataReferencesOptions dro, bool german, FinalizeSheetsReport report)
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database localDb = docCol.MdiActiveDocument.Database;
            Editor ed = docCol.MdiActiveDocument.Editor;
            CivilDocument civilDoc = Autodesk.Civil.ApplicationServices.CivilApplication.ActiveDocument;

            report.Begin(FinalizeStep.ResetProfileViews);
            resetprofileviews();
            report.Begin(FinalizeStep.ImportCivilStyles);
            importcivilstyles();

            report.Begin(FinalizeStep.PrepareProfileViewStyle);
            #region Fix wrong PV style at start
            using (Transaction tx = localDb.TransactionManager.StartTransaction())
            {
                try
                {
                    HashSet<ProfileView> pvs = localDb.HashSetOfType<ProfileView>(tx);

                    Oid pvStyleId = Oid.Null;
                    try
                    {
                        pvStyleId = civilDoc.Styles.ProfileViewStyles["PROFILE VIEW L TO R NO SCALE"];
                    }
                    catch (System.Exception)
                    {
                        ed.WriteMessage($"\nProfile view style missing! Run IMPORTCIVILSTYLES.");
                        tx.Abort();
                        return false;
                    }

                    foreach (ProfileView pv in pvs)
                    {
                        Oid pvCurStyleId = pv.StyleId;
                        ProfileViewStyle curPvStyle = pvCurStyleId.Go<ProfileViewStyle>(tx);
                        if (curPvStyle.Name != "PROFILE VIEW L TO R NO SCALE")
                        {
                            pv.CheckOrOpenForWrite();
                            pv.StyleId = pvStyleId;
                        }
                    }
                }
                catch (System.Exception ex)
                {
                    tx.Abort();
                    ed.WriteMessage("\n" + ex.ToString());
                    return false;
                }
                tx.Commit();
            }
            #endregion

            report.Begin(FinalizeStep.LoadSurface);
            DataManager dm = new DataManager(dro);
            using var surfaceDb = dm.Surface();
            using var stx = surfaceDb.TransactionManager.StartTransaction();
            var surface = surfaceDb.HashSetOfType<TinSurface>(stx).FirstOrDefault();
            if (surface == null)
            {
                prdDbg("\nNo surface found in the specified DataReferencesOptions.");
                return false;
            }

            report.Begin(FinalizeStep.CreateLerData);
            createlerdatapssmethod2(dro, surface);
            report.Begin(FinalizeStep.PopulateProfiles);
            populateprofilesmethod(dro);

            report.Begin(FinalizeStep.StyleProfileViews);
            using var profs = dm.Længdeprofiler();

            using (Transaction tx = localDb.TransactionManager.StartTransaction())
            {
                try
                {
                    BlockTable bt = tx.GetObject(localDb.BlockTableId, OpenMode.ForWrite) as BlockTable;
                    HashSet<ProfileView> pvs = localDb.HashSetOfType<ProfileView>(tx);

                    #region Stylize Profile Views
                    Oid pvStyleId = Oid.Null;
                    try
                    {
                        pvStyleId = civilDoc.Styles.ProfileViewStyles[
                            german ? "PROFILE VIEW L TO R 1:200:50 DE" : "PROFILE VIEW L TO R 1:250:100"];
                    }
                    catch (System.Exception)
                    {
                        ed.WriteMessage($"\nProfile view style missing! Run IMPORTCIVILSTYLES.");
                        tx.Abort();
                        return false;
                    }

                    // The LER-block stretch below must match the applied style's vertical
                    // exaggeration (2.5x for DK "1:250:100", 4x for DE "1:200:50 DE"). Read it
                    // from the style instead of hardcoding so DK and DE both stay correct.
                    double vertExag = pvStyleId.Go<ProfileViewStyle>(tx)
                        .GraphStyle.VerticalExaggeration;

                    Oid elevationBandId = Oid.Null;
                    if (pvs.Count > 0)
                    {
                        string bandName = german ? "Elevations and Stations DE Frem" : "Elevations and Stations";
                        var bandStyles = civilDoc.Styles.BandStyles.ProfileViewProfileDataBandStyles;
                        bool bandReady = FinalizeElevationBandStyle.Resolve(bandStyles, tx, bandName, CivilStylesDrawingPath)
                            .Match(id =>
                            {
                                elevationBandId = id;
                                return true;
                            }, error =>
                            {
                                ed.WriteMessage($"\n{error.Message}");
                                return false;
                            });
                        if (!bandReady)
                        {
                            tx.Abort();
                            return false;
                        }
                    }

                    foreach (ProfileView pv in pvs)
                    {
                        pv.CheckOrOpenForWrite();
                        pv.StyleId = pvStyleId;

                        Oid alId = pv.AlignmentId;
                        Alignment al = alId.Go<Alignment>(tx);

                        ObjectIdCollection psIds = al.GetProfileIds();
                        HashSet<Profile> ps = new HashSet<Profile>();
                        foreach (Oid oid in psIds) ps.Add(oid.Go<Profile>(tx));

                        Profile surfaceProfile = ps.Where(x => x.Name.Contains("surface")).FirstOrDefault();
                        Oid surfaceProfileId = Oid.Null;
                        if (surfaceProfile != null) surfaceProfileId = surfaceProfile.ObjectId;
                        else ed.WriteMessage("\nSurface profile not found!");

                        Profile topProfile = ps.Where(x => x.Name.Contains("TOP")).FirstOrDefault();
                        Oid topProfileId = Oid.Null;
                        if (topProfile != null) topProfileId = topProfile.ObjectId;
                        else ed.WriteMessage("\nTop profile not found!");

                        Oid pvbsId;

                        if (german) pvbsId = civilDoc.Styles.ProfileViewBandSetStyles["EG-FG Elevations and Stations DE Frem"];
                        else pvbsId = civilDoc.Styles.ProfileViewBandSetStyles["EG-FG Elevations and Stations"];
                        ProfileViewBandSet pvbs = pv.Bands;
                        pvbs.ImportBandSetStyle(pvbsId);

                        Oid pvBSId2 = civilDoc.Styles.BandStyles.ProfileViewProfileDataBandStyles["TitleBuffer"];
                        
                        ProfileViewBandItemCollection pvic = new ProfileViewBandItemCollection(pv.Id, BandLocationType.Bottom);
                        pvic.Add(elevationBandId);
                        pvic.Add(pvBSId2);
                        pvbs.SetBottomBandItems(pvic);

                        ProfileViewBandItemCollection pbic = pvbs.GetBottomBandItems();
                        for (int i = 0; i < pbic.Count; i++)
                        {
                            ProfileViewBandItem pvbi = pbic[i];
                            if (i == 0)
                            {
                                pvbi.Gap = 0;
                                pvbi.ShowLabels = true;
                            }
                            else if (i == 1) pvbi.Gap = 0.016;
                            if (surfaceProfileId != Oid.Null) pvbi.Profile1Id = surfaceProfileId;
                            if (topProfileId != Oid.Null) pvbi.Profile2Id = topProfileId;
                            pvbi.LabelAtStartStation = true;
                            pvbi.LabelAtEndStation = true;
                        }
                        pvbs.SetBottomBandItems(pbic);

                        #region Scale LER block
                        if (bt.Has(pv.Name))
                        {
                            BlockTableRecord btr = tx.GetObject(bt[pv.Name], OpenMode.ForRead) as BlockTableRecord;
                            ObjectIdCollection brefIds = btr.GetBlockReferenceIds(false, true);

                            foreach (Oid oid in brefIds)
                            {
                                BlockReference bref = oid.Go<BlockReference>(tx, OpenMode.ForWrite);
                                bref.ScaleFactors = new Scale3d(1, vertExag, 1);
                            }
                        }
                        #endregion
                    }
                    #endregion

                    #region Transfer MLeaders to the partial profile views
                    string mLeaderStyleName = "Note_Længdeprofiler";

                    var localAlignments = localDb.HashSetOfType<Alignment>(tx);

                    var alignmentToDbMap = new Dictionary<string, Database>();
                    if (profs.Count == 1)
                    {
                        foreach (var localAl in localAlignments)
                            alignmentToDbMap[localAl.Name] = profs[0];
                    }
                    else
                    {
                        foreach (Database profDb in profs)
                        {
                            using var mapTx = profDb.TransactionManager.StartTransaction();
                            var profAlignments = profDb.HashSetOfType<Alignment>(mapTx);
                            foreach (var profAl in profAlignments)
                                alignmentToDbMap[profAl.Name] = profDb;
                            mapTx.Commit();
                        }
                    }

                    foreach (Alignment localAl in localAlignments)
                    {
                        if (!alignmentToDbMap.TryGetValue(localAl.Name, out Database profDb))
                            continue;

                        var localPpvs = pvs
                            .Where(p => p.AlignmentId == localAl.Id)
                            .OrderBy(p => p.StationStart)
                            .ToList();

                        if (localPpvs.Count == 0) continue;

                        using var profTx = profDb.TransactionManager.StartTransaction();

                        DBDictionary mleaderStyleDict = profTx.GetObject(
                            profDb.MLeaderStyleDictionaryId, OpenMode.ForRead) as DBDictionary;

                        if (!mleaderStyleDict.Contains(mLeaderStyleName))
                        {
                            profTx.Commit();
                            continue;
                        }

                        Oid targetStyleId = mleaderStyleDict.GetAt(mLeaderStyleName);

                        var profAlignments = profDb.HashSetOfType<Alignment>(profTx);
                        var matchingProfAl = profAlignments
                            .FirstOrDefault(a => a.Name == localAl.Name);

                        if (matchingProfAl == null)
                        {
                            profTx.Commit();
                            continue;
                        }

                        var profPvIds = matchingProfAl.GetProfileViewIds();
                        if (profPvIds.Count == 0)
                        {
                            profTx.Commit();
                            continue;
                        }

                        ProfileView opv = profPvIds[0].Go<ProfileView>(profTx);
                        Extents3d opvBbox = opv.GetBufferedXYGeometricExtents(10.0);

                        var allMLeaders = profDb.HashSetOfType<MLeader>(profTx)
                            .Where(m => m.MLeaderStyle == targetStyleId)
                            .Where(m => opvBbox.IsPointInsideXY(m.GetFirstVertex(0)))
                            .ToList();

                        if (allMLeaders.Count == 0)
                        {
                            profTx.Commit();
                            continue;
                        }

                        ObjectIdCollection idsToClone = new ObjectIdCollection();
                        var mLeaderData = new List<(Oid OriginalId, double Station, double Elevation)>();

                        foreach (var mldr in allMLeaders)
                        {
                            Point3d mLdrLoc = mldr.GetFirstVertex(0);
                            double station = 0, elevation = 0;
                            opv.FindStationAndElevationAtXY(
                                mLdrLoc.X, mLdrLoc.Y, ref station, ref elevation);

                            var targetPpv = localPpvs
                                .FirstOrDefault(p => p.StationStart <= station && p.StationEnd >= station);

                            if (targetPpv == null) continue;

                            idsToClone.Add(mldr.Id);
                            mLeaderData.Add((mldr.Id, station, elevation));
                        }

                        if (idsToClone.Count == 0)
                        {
                            profTx.Commit();
                            continue;
                        }

                        Oid destMsId = SymbolUtilityServices.GetBlockModelSpaceId(localDb);
                        IdMapping mapping = new IdMapping();
                        profDb.WblockCloneObjects(
                            idsToClone, destMsId, mapping,
                            DuplicateRecordCloning.Replace, false);

                        foreach (var data in mLeaderData)
                        {
                            var targetPpv = localPpvs
                                .FirstOrDefault(p => p.StationStart <= data.Station && p.StationEnd >= data.Station);

                            if (targetPpv == null) continue;

                            double newX = 0, newY = 0;
                            targetPpv.FindXYAtStationAndElevation(
                                data.Station, data.Elevation, ref newX, ref newY);
                            Point3d newLoc = new Point3d(newX, newY, 0);

                            foreach (IdPair pair in mapping)
                            {
                                if (!pair.IsCloned || pair.Key != data.OriginalId) continue;

                                MLeader clonedMldr = pair.Value.Go<MLeader>(tx, OpenMode.ForWrite);
                                Point3d oldLoc = clonedMldr.GetFirstVertex(0);
                                Vector3d displacement = newLoc - oldLoc;

                                clonedMldr.Move(displacement);
                                break;
                            }
                        }

                        profTx.Commit();
                    }
                    #endregion

                    #region ProfileStyles
                    Oid pPipeStyleKantId = Oid.Null;
                    try
                    {
                        pPipeStyleKantId = civilDoc.Styles.ProfileStyles["PROFIL STYLE MGO KANT"];
                    }
                    catch (System.Exception)
                    {
                        ed.WriteMessage($"\nPROFIL STYLE MGO KANT style missing! Run IMPORTCIVILSTYLES.");
                        tx.Abort();
                        return false;
                    }

                    Oid pPipeStyleMidtId = Oid.Null;
                    try
                    {
                        pPipeStyleMidtId = civilDoc.Styles.ProfileStyles["PROFIL STYLE MGO MIDT"];
                    }
                    catch (System.Exception)
                    {
                        ed.WriteMessage($"\nPROFIL STYLE MGO MIDT style missing! Run IMPORTCIVILSTYLES.");
                        tx.Abort();
                        return false;
                    }

                    Oid pTerStyleId = Oid.Null;
                    try
                    {
                        pTerStyleId = civilDoc.Styles.ProfileStyles["Terræn"];
                    }
                    catch (System.Exception)
                    {
                        ed.WriteMessage($"\nTerræn style missing! Run IMPORTCIVILSTYLES.");
                        tx.Abort();
                        return false;
                    }

                    Oid alStyleId = Oid.Null;
                    try
                    {
                        alStyleId = civilDoc.Styles.AlignmentStyles["FJV TRACE NO SHOW"];
                    }
                    catch (System.Exception)
                    {
                        ed.WriteMessage($"\nFJV TRACE NO SHOW style missing! Run IMPORTCIVILSTYLES.");
                        tx.Abort();
                        return false;
                    }

                    Oid alLabelSetStyleId = Oid.Null;
                    try
                    {
                        alLabelSetStyleId = civilDoc.Styles.LabelSetStyles.AlignmentLabelSetStyles["STD 20-5"];
                    }
                    catch (System.Exception)
                    {
                        ed.WriteMessage($"\nSTD 20-5 style missing! Run IMPORTCIVILSTYLES.");
                        tx.Abort();
                        return false;
                    }

                    Oid crestCurveLabelId = Oid.Null;
                    try
                    {
                        crestCurveLabelId = civilDoc.Styles.LabelStyles.ProfileLabelStyles.CurveLabelStyles["Radius Crest"];
                    }
                    catch (System.Exception)
                    {
                        ed.WriteMessage($"\nRADIUS CREST style missing! Run IMPORTCIVILSTYLES.");
                        tx.Abort();
                        return false;
                    }

                    Oid sagCurveLabelId = Oid.Null;
                    try
                    {
                        sagCurveLabelId = civilDoc.Styles.LabelStyles.ProfileLabelStyles.CurveLabelStyles["Radius Sag"];
                    }
                    catch (System.Exception)
                    {
                        ed.WriteMessage($"\nRADIUS SAG style missing! Run IMPORTCIVILSTYLES.");
                        tx.Abort();
                        return false;
                    }

                    HashSet<Alignment> als = localDb.HashSetOfType<Alignment>(tx);
                    foreach (Alignment al in als)
                    {
                        al.CheckOrOpenForWrite();
                        al.StyleId = alStyleId;
                        al.ImportLabelSet(alLabelSetStyleId);

                        ObjectIdCollection pIds = al.GetProfileIds();
                        foreach (Oid oid in pIds)
                        {
                            Profile p = oid.Go<Profile>(tx);
                            if (p.Name == $"{al.Name}_surface_P")
                            {
                                p.CheckOrOpenForWrite();
                                p.StyleId = pTerStyleId;
                            }
                            else
                            {
                                p.CheckOrOpenForWrite();
                                p.StyleId = pPipeStyleKantId;

                                if (p.Name.Contains("MIDT"))
                                {
                                    p.StyleId = pPipeStyleMidtId;

                                    foreach (ProfileView pv in pvs)
                                    {
                                        pv.CheckOrOpenForWrite();
                                        ProfileCrestCurveLabelGroup.Create(pv.ObjectId, p.ObjectId, crestCurveLabelId);
                                        ProfileSagCurveLabelGroup.Create(pv.ObjectId, p.ObjectId, sagCurveLabelId);
                                    }
                                }
                            }
                        }
                    }
                    #endregion
                }
                catch (System.Exception ex)
                {
                    tx.Abort();
                    ed.WriteMessage("\n" + ex.ToString());
                    return false;
                }
                tx.Commit();
            }

            bool hasMidt = false;
            using (Transaction tx = localDb.TransactionManager.StartTransaction())
            {
                var profiles = localDb.HashSetOfType<Profile>(tx);
                if (profiles.Any(x => x.Name.Contains("MIDT"))) hasMidt = true;
            }
            report.Begin(FinalizeStep.CreateDetailing, hasMidt ? "MIDT profile found: full" : "no MIDT profile: preliminary");
            if (hasMidt) createdetailingmethod(dro, localDb);
            else createdetailingpreliminarymethod(dro, localDb);

            report.Begin(FinalizeStep.StaggerLabels);
            staggerlabelsall();
            report.Begin(FinalizeStep.ViewportRectangles);
            drawviewportrectangles();
            report.Begin(FinalizeStep.ColorizeLerLayers);
            colorizealllerlayersmethod();

            // DE only: replace the (now styled, colored, staggered) Civil projection labels
            // with German NPPLs, de-cluttered per partial profile view. Runs last so the NPPLs
            // inherit the final layer/color and the already-exaggerated geometry; the
            // station/elevation round-trip inside NpplRun makes the 4x exaggeration correct.
            // DK keeps the Civil PPLs staggered above. Reuses NDHPPLREPLACE's engine — no
            // duplicate conversion code.
            if (german)
            {
                report.Begin(FinalizeStep.GermanProjectionLabels);
                Norsyn.OnDemandLoading.NorsynProjectionProfileLabelLoader.EnsureLoaded();
                NpplRun(eraseOriginals: true, limit: 0, dro);
            }

            return true;
        }

        /// <command>LISTNUMBEROFPROFILEVIEWS</command>
        /// <summary>
        /// Lists the number of profile views in drawing.
        /// This is used for automatic sheet creation process.
        /// Has no effect for manual processes.
        /// </summary>
        /// <category>Sheet Management</category>
        [CommandMethod("LISTNUMBEROFPROFILEVIEWS")]
        public void listnumberofprofileviews()
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database localDb = docCol.MdiActiveDocument.Database;
            Editor editor = docCol.MdiActiveDocument.Editor;
            Document doc = docCol.MdiActiveDocument;

            using (Transaction tx = localDb.TransactionManager.StartTransaction())
            {
                try
                {
                    #region Determine number of profileviews with LER data
                    var droText = File.ReadAllLines(Environment.ExpandEnvironmentVariables("%temp%") + "\\DRO.txt");

                    //Create crossing points first
                    DataReferencesOptions dro = new DataReferencesOptions(droText[0], droText[1]);
                    var dm = new DataManager(dro);

                    var dtKrydsninger = Csv.Krydsninger;

                    Plane plane = new Plane();

                    #region Load linework from LER Xref
                    ILer3dManager lman = Ler3dManagerFactory.LoadLer3d(dm);
                    #endregion

                    try
                    {
                        List<Alignment> als = localDb.ListOfType<Alignment>(tx);
                        if (als.Count > 1)
                        {
                            prdDbg("Multiple alignments detected in drawing! Must only be one!");
                            throw new System.Exception("Multiple alignments!");
                        }
                        Alignment alignment = als.First();
                        var pvs = alignment.GetProfileViewIds().Entities<ProfileView>(tx);

                        HashSet<double> stationsOfIntersection = new HashSet<double>();
                        var remoteLerData = lman.GetIntersectingEntities(alignment);

                        foreach (Entity ent in remoteLerData)
                        {
                            var p3dcol = alignment.IntersectWithValidation(ent);

                            if (p3dcol.Count > 0)
                                foreach (Point3d p3d in p3dcol)
                                    stationsOfIntersection.Add(
                                        alignment.StationAtPoint(p3d));
                        }

                        int pvsWithLer = 0;
                        foreach (ProfileView pv in pvs)
                        {
                            if (stationsOfIntersection.Any(
                                x => pv.StationStart <= x && pv.StationEnd >= x))
                                pvsWithLer++;
                        }

                        prdDbg($"Number of PVs with LER: {{{pvsWithLer}}}");

                        var path = Environment.ExpandEnvironmentVariables("%temp%");
                        string fileName = path + "\\pvCount.txt";
                        File.WriteAllText(fileName, pvsWithLer.ToString());
                    }
                    catch (System.Exception ex)
                    {
                        prdDbg(ex);
                        throw;
                    }
                    finally
                    {
                        lman.Dispose(true);
                    }

                    System.Windows.Forms.Application.DoEvents();

                    #endregion
                }
                catch (System.Exception ex)
                {
                    tx.Abort();
                    editor.WriteMessage("\n" + ex.Message);
                    return;
                }
                finally
                {
                }
                tx.Abort();
            }
        }

        /// <command>RESETPROFILEVIEWS</command>
        /// <summary>
        /// Resets the profile views by deleting detailing, cogo points and any
        /// NorsynProjectionProfileLabels from a previous DE finalization,
        /// and setting styles with no scale in preparation for finalization.
        /// Use this command to reset profile views that already have beed finalized.
        /// </summary>
        /// <category>Longitudinal Profiles</category>
        [CommandMethod("RESETPROFILEVIEWS")]
        public void resetprofileviews()
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database localDb = docCol.MdiActiveDocument.Database;
            Editor ed = docCol.MdiActiveDocument.Editor;
            Document doc = docCol.MdiActiveDocument;
            CivilDocument civilDoc = Autodesk.Civil.ApplicationServices.CivilApplication.ActiveDocument;

            deletedetailingmethod(localDb);

            // NPPLs (DE finalization) are a custom object class, so nothing in the block/
            // MLeader/CogoPoint cleanup above can see them. NpplRun only erases its SOURCES,
            // never the labels a previous run made — so unless they are purged here, a second
            // finalization stacks a whole new set of labels on top of the old one.
            // EnsureLoaded first: the dbx must be present before the interop is touched, and
            // the erase lives in NpplEraseAll so this method's JIT never pulls it in early.
            Norsyn.OnDemandLoading.NorsynProjectionProfileLabelLoader.EnsureLoaded();
            int npplErased = NpplEraseAll(localDb);
            if (npplErased > 0) prdDbg($"RESETPROFILEVIEWS: erased {npplErased} NPPL(s).");

            using (Transaction tx = localDb.TransactionManager.StartTransaction())
            {
                try
                {
                    #region Delete Note_Længdeprofiler
                    var mlrs = localDb.HashSetOfType<MLeader>(tx);
                    foreach (var mlr in mlrs)
                    {
                        Oid sId = mlr.MLeaderStyle;
                        var s = sId.Go<MLeaderStyle>(tx)!;
                        if (s.Name == "Note_Længdeprofiler")
                        {
                            mlr.CheckOrOpenForWrite();
                            mlr.Erase(true);
                        }
                    }
                    #endregion

                    #region Delete cogo points
                    CogoPointCollection cogoPoints = civilDoc.CogoPoints;
                    ObjectIdCollection cpIds = new ObjectIdCollection();
                    foreach (Oid oid in cogoPoints) cpIds.Add(oid);
                    foreach (Oid oid in cpIds) cogoPoints.Remove(oid);
                    #endregion

                    #region Stylize Profile Views
                    HashSet<ProfileView> pvs = localDb.HashSetOfType<ProfileView>(tx);

                    Oid pvStyleId = Oid.Null;
                    try
                    {
                        pvStyleId = civilDoc.Styles.ProfileViewStyles["PROFILE VIEW L TO R NO SCALE"];
                    }
                    catch (System.Exception)
                    {
                        ed.WriteMessage($"\nProfile view style missing! Run IMPORTCIVILSTYLES.");
                        tx.Abort();
                        return;
                    }

                    foreach (ProfileView pv in pvs)
                    {
                        pv.CheckOrOpenForWrite();
                        pv.StyleId = pvStyleId;

                        var brs = localDb.HashSetOfType<BlockReference>(tx);
                        foreach (BlockReference br in brs)
                        {
                            if (br.Name == pv.Name)
                            {
                                br.CheckOrOpenForWrite();
                                br.Erase(true);
                            }
                        }
                    }
                    #endregion
                }
                catch (System.Exception ex)
                {
                    ed.WriteMessage("\n" + ex.Message);
                    tx.Abort();
                    return;
                }
                tx.Commit();
            }
        }

        /// <command>COLORVIEWFRAMES</command>
        /// <summary>
        /// Colors all view frames in all xrefs.
        /// This is used for quality assurance process regarding view frames.
        /// </summary>
        /// <category>Quality Assurance</category>
        [CommandMethod("COLORVIEWFRAMES")]
        public void colorviewframes()
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database localDb = docCol.MdiActiveDocument.Database;
            Editor editor = docCol.MdiActiveDocument.Editor;
            Document doc = docCol.MdiActiveDocument;
            CivilDocument civilDoc = Autodesk.Civil.ApplicationServices.CivilApplication.ActiveDocument;

            using (Transaction tx = localDb.TransactionManager.StartTransaction())
            {
                try
                {
                    #region XrefNodeMethod
                    //XrefGraph graph = localDb.GetHostDwgXrefGraph(false);

                    ////skip node zero, hence i=1
                    //for (int i = 1; i < graph.NumNodes; i++)
                    //{
                    //    XrefGraphNode node = graph.GetXrefNode(i);
                    //    if (node.Name.Contains("alignment"))
                    //    {
                    //        editor.WriteMessage($"\nXref: {node.Name}.");
                    //        node.
                    //    }
                    //} 
                    #endregion

                    var bt = (BlockTable)tx.GetObject(localDb.BlockTableId, OpenMode.ForRead);
                    var ms = (BlockTableRecord)tx.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);

                    foreach (Oid id in ms)
                    {
                        var br = tx.GetObject(id, OpenMode.ForRead) as BlockReference;
                        if (br != null)
                        {
                            var bd = (BlockTableRecord)tx.GetObject(br.BlockTableRecord, OpenMode.ForRead);
                            if (bd.IsFromExternalReference)
                            {
                                var xdb = bd.GetXrefDatabase(false);
                                if (xdb != null)
                                {
                                    string fileName = xdb.Filename;
                                    if (fileName.Contains("_VF"))
                                    {
                                        editor.WriteMessage($"\n{xdb.Filename}.");
                                        System.Windows.Forms.Application.DoEvents();
                                        if (IsFileLockedOrReadOnly(new FileInfo(fileName)))
                                        {
                                            editor.WriteMessage("\nUnable to modify the external reference. " +
                                                                  "It may be open in the editor or read-only.");
                                            System.Windows.Forms.Application.DoEvents();
                                        }
                                        else
                                        {
                                            using (var xf = XrefFileLock.LockFile(xdb.XrefBlockId))
                                            {
                                                //Make sure the original symbols are loaded
                                                xdb.RestoreOriginalXrefSymbols();
                                                // Depending on the operation you're performing,
                                                // you may need to set the WorkingDatabase to
                                                // be that of the Xref
                                                //HostApplicationServices.WorkingDatabase = xdb;

                                                using (Transaction xTx = xdb.TransactionManager.StartTransaction())
                                                {
                                                    try
                                                    {
                                                        CivilDocument stylesDoc = CivilDocument.GetCivilDocument(xdb);

                                                        //View Frame Styles edit
                                                        Oid vfsId = stylesDoc.Styles.ViewFrameStyles["Basic"];
                                                        ViewFrameStyle vfs = xTx.GetObject(vfsId, OpenMode.ForWrite) as ViewFrameStyle;
                                                        DisplayStyle planStyle = vfs.GetViewFrameBoundaryDisplayStylePlan();
                                                        planStyle.Color = Color.FromColorIndex(ColorMethod.ByLayer, 256);

                                                        string layName = "C-ANNO-VFRM";

                                                        LayerTable lt = xTx.GetObject(xdb.LayerTableId, OpenMode.ForRead)
                                                            as LayerTable;
                                                        if (lt.Has(layName))
                                                        {
                                                            LayerTableRecord ltr = xTx.GetObject(lt[layName], OpenMode.ForWrite)
                                                                as LayerTableRecord;
                                                            ltr.Color = Color.FromColorIndex(ColorMethod.ByAci, 7);
                                                        }
                                                    }
                                                    catch (System.Exception)
                                                    {
                                                        xTx.Abort();
                                                        tx.Abort();
                                                        return;
                                                        //throw;
                                                    }

                                                    xTx.Commit();
                                                }
                                                // And then set things back, afterwards
                                                //HostApplicationServices.WorkingDatabase = db;
                                                xdb.RestoreForwardingXrefSymbols();
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }

                    string viewFrameLayerName = "C-ANNO-VFRM";

                    LayerTable localLt = tx.GetObject(localDb.LayerTableId, OpenMode.ForRead)
                        as LayerTable;

                    short[] sequenceInit = new short[] { 1, 3, 4, 5, 6, 40 };
                    LinkedList<short> colorSequence = new LinkedList<short>(sequenceInit);
                    LinkedListNode<short> curNode;
                    curNode = colorSequence.First;

                    foreach (Oid id in localLt)
                    {
                        LayerTableRecord ltr = (LayerTableRecord)tx.GetObject(id, OpenMode.ForRead);

                        if (ltr.Name.Contains("_VF") &&
                            ltr.Name.Contains(viewFrameLayerName) &&
                            !ltr.Name.Contains("TEXT"))
                        {
                            editor.WriteMessage($"\n{ltr.Name}");
                            System.Windows.Forms.Application.DoEvents();
                            ltr.UpgradeOpen();
                            //Set color back to black
                            //ltr.Color = Color.FromColorIndex(ColorMethod.ByAci, 0);

                            //Set color
                            ltr.Color = Color.FromColorIndex(ColorMethod.ByAci, curNode.Value);
                            if (curNode.Next == null) curNode = colorSequence.First;
                            else curNode = curNode.Next;

                        }
                    }
                }
                catch (System.Exception ex)
                {
                    tx.Abort();
                    editor.WriteMessage("\n" + ex.Message);
                    return;
                }
                tx.Commit();
            }
        }

        /// <command>HALXREFS</command>
        /// <summary>
        /// Hides alignments in all xrefs.
        /// </summary>
        /// <category>Miscellaneous</category>
        [CommandMethod("HALXREFS")]
        public void halxrefs()
        {

            DocumentCollection docCol = Application.DocumentManager;
            Database localDb = docCol.MdiActiveDocument.Database;
            Editor editor = docCol.MdiActiveDocument.Editor;

            using (Transaction tx = localDb.TransactionManager.StartTransaction())
            {
                try
                {
                    var bt = (BlockTable)tx.GetObject(localDb.BlockTableId, OpenMode.ForRead);
                    var ms = (BlockTableRecord)tx.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);

                    foreach (Oid id in ms)
                    {
                        var br = tx.GetObject(id, OpenMode.ForRead) as BlockReference;
                        if (br == null) continue;

                        var bd = (BlockTableRecord)tx.GetObject(br.BlockTableRecord, OpenMode.ForRead);
                        if (!bd.IsFromExternalReference) continue;

                        var xdb = bd.GetXrefDatabase(false);
                        if (xdb == null) continue;
                        string fileName = xdb.Filename;

                        editor.WriteMessage($"\n{xdb.Filename}.");
                        System.Windows.Forms.Application.DoEvents();
                        if (IsFileLockedOrReadOnly(new FileInfo(fileName)))
                        {
                            editor.WriteMessage("\nUnable to modify the external reference. " +
                                                  "It may be open in the editor or read-only.");
                            System.Windows.Forms.Application.DoEvents();
                        }
                        else
                        {
                            using (var xf = XrefFileLock.LockFile(xdb.XrefBlockId))
                            {
                                //Make sure the original symbols are loaded
                                xdb.RestoreOriginalXrefSymbols();
                                // Depending on the operation you're performing,
                                // you may need to set the WorkingDatabase to
                                // be that of the Xref
                                //HostApplicationServices.WorkingDatabase = xdb;

                                using (Transaction xTx = xdb.TransactionManager.StartTransaction())
                                {
                                    try
                                    {
                                        CivilDocument sDoc = CivilDocument.GetCivilDocument(xdb);
                                        Oid alStyle;
                                        Oid labelSetStyle;
                                        if (sDoc.Styles.AlignmentStyles.Contains("FJV TRACE NO SHOW") &&
                                            sDoc.Styles.LabelSetStyles.AlignmentLabelSetStyles
                                            .Contains("_No Labels"))
                                        {
                                            alStyle = sDoc.Styles.AlignmentStyles["FJV TRACE NO SHOW"];
                                            labelSetStyle = sDoc.Styles.LabelSetStyles
                                                .AlignmentLabelSetStyles["_No Labels"];

                                            HashSet<Alignment> als = xdb.HashSetOfType<Alignment>(xTx);

                                            foreach (Alignment al in als)
                                            {
                                                al.CheckOrOpenForWrite();
                                                al.StyleId = alStyle;
                                                al.ImportLabelSet(labelSetStyle);
                                            }
                                        }
                                    }
                                    catch (System.Exception)
                                    {
                                        xTx.Abort();
                                        tx.Abort();
                                        xdb.RestoreForwardingXrefSymbols();
                                        return;
                                        //throw;
                                    }

                                    xTx.Commit();
                                }
                                // And then set things back, afterwards
                                //HostApplicationServices.WorkingDatabase = db;
                                xdb.RestoreForwardingXrefSymbols();
                            }
                        }

                    }
                }
                catch (System.Exception ex)
                {
                    tx.Abort();
                    prdDbg(ex);
                    return;
                }
                tx.Commit();
            }
        }

        /// <command>RALXREFS</command>
        /// <summary>
        /// Reveals alignments in all xrefs.
        /// </summary>
        /// <category>Miscellaneous</category>
        [CommandMethod("RALXREFS")]
        public void ralxrefs()
        {

            DocumentCollection docCol = Application.DocumentManager;
            Database localDb = docCol.MdiActiveDocument.Database;
            Editor editor = docCol.MdiActiveDocument.Editor;

            using (Transaction tx = localDb.TransactionManager.StartTransaction())
            {
                try
                {
                    var bt = (BlockTable)tx.GetObject(localDb.BlockTableId, OpenMode.ForRead);
                    var ms = (BlockTableRecord)tx.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);

                    foreach (Oid id in ms)
                    {
                        var br = tx.GetObject(id, OpenMode.ForRead) as BlockReference;
                        if (br == null) continue;

                        var bd = (BlockTableRecord)tx.GetObject(br.BlockTableRecord, OpenMode.ForRead);
                        if (!bd.IsFromExternalReference) continue;

                        var xdb = bd.GetXrefDatabase(false);
                        if (xdb == null) continue;
                        string fileName = xdb.Filename;

                        editor.WriteMessage($"\n{xdb.Filename}.");
                        System.Windows.Forms.Application.DoEvents();
                        if (IsFileLockedOrReadOnly(new FileInfo(fileName)))
                        {
                            editor.WriteMessage("\nUnable to modify the external reference. " +
                                                  "It may be open in the editor or read-only.");
                            System.Windows.Forms.Application.DoEvents();
                        }
                        else
                        {
                            using (var xf = XrefFileLock.LockFile(xdb.XrefBlockId))
                            {
                                //Make sure the original symbols are loaded
                                xdb.RestoreOriginalXrefSymbols();
                                // Depending on the operation you're performing,
                                // you may need to set the WorkingDatabase to
                                // be that of the Xref
                                //HostApplicationServices.WorkingDatabase = xdb;

                                using (Transaction xTx = xdb.TransactionManager.StartTransaction())
                                {
                                    try
                                    {
                                        CivilDocument sDoc = CivilDocument.GetCivilDocument(xdb);
                                        Oid alStyle;
                                        Oid labelSetStyle;
                                        if (sDoc.Styles.AlignmentStyles.Contains("FJV TRACÉ SHOW") &&
                                            sDoc.Styles.LabelSetStyles.AlignmentLabelSetStyles
                                            .Contains("STD 20-5"))
                                        {
                                            alStyle = sDoc.Styles.AlignmentStyles["FJV TRACÉ SHOW"];
                                            labelSetStyle = sDoc.Styles.LabelSetStyles
                                                .AlignmentLabelSetStyles["STD 20-5"];

                                            HashSet<Alignment> als = xdb.HashSetOfType<Alignment>(xTx);

                                            foreach (Alignment al in als)
                                            {
                                                al.CheckOrOpenForWrite();
                                                al.StyleId = alStyle;
                                                al.ImportLabelSet(labelSetStyle);
                                            }
                                        }
                                    }
                                    catch (System.Exception)
                                    {
                                        xTx.Abort();
                                        tx.Abort();
                                        xdb.RestoreForwardingXrefSymbols();
                                        return;
                                        //throw;
                                    }

                                    xTx.Commit();
                                }
                                // And then set things back, afterwards
                                //HostApplicationServices.WorkingDatabase = db;
                                xdb.RestoreForwardingXrefSymbols();
                            }
                        }

                    }
                }
                catch (System.Exception ex)
                {
                    tx.Abort();
                    prdDbg(ex);
                    return;
                }
                tx.Commit();
            }
        }

        /// <command>EXPORTVIEWFRAMESTOGEOJSON</command>
        /// <summary>
        /// Exports view frames from all xrefs to a GeoJSON file.
        /// </summary>
        /// <category>GIS</category>
        [CommandMethod("EXPORTVIEWFRAMESTOGEOJSON")]
        public void exportviewframestogeojson()
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database localDb = docCol.MdiActiveDocument.Database;
            Editor editor = docCol.MdiActiveDocument.Editor;

            GeoJsonFeatureCollection gjfc = new GeoJsonFeatureCollection("ViewFrames");

            using (Transaction tx = localDb.TransactionManager.StartTransaction())
            {
                try
                {
                    var bt = (BlockTable)tx.GetObject(localDb.BlockTableId, OpenMode.ForRead);
                    var ms = (BlockTableRecord)tx.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);

                    foreach (Oid id in ms)
                    {
                        var br = tx.GetObject(id, OpenMode.ForRead) as BlockReference;
                        if (br == null) continue;

                        var bd = (BlockTableRecord)tx.GetObject(br.BlockTableRecord, OpenMode.ForRead);
                        if (!bd.IsFromExternalReference) continue;

                        var xdb = bd.GetXrefDatabase(false);
                        if (xdb == null) continue;
                        string fileName = xdb.Filename;

                        //editor.WriteMessage($"\n{xdb.Filename}.");
                        System.Windows.Forms.Application.DoEvents();
                        if (IsFileLockedOrReadOnly(new FileInfo(fileName)))
                        {
                            editor.WriteMessage("\nUnable to modify the external reference. " +
                                                  "It may be open in the editor or read-only.");
                            System.Windows.Forms.Application.DoEvents();
                        }
                        else
                        {
                            using (var xf = XrefFileLock.LockFile(xdb.XrefBlockId))
                            {
                                //Make sure the original symbols are loaded
                                xdb.RestoreOriginalXrefSymbols();
                                // Depending on the operation you're performing,
                                // you may need to set the WorkingDatabase to
                                // be that of the Xref
                                //HostApplicationServices.WorkingDatabase = xdb;

                                using (Transaction xTx = xdb.TransactionManager.StartTransaction())
                                {
                                    try
                                    {
                                        var vfs = xdb.HashSetOfType<ViewFrame>(xTx);

                                        foreach (Entity vf in vfs)
                                        {
                                            prdDbg($"Processing: {((ViewFrame)vf).Name}");
                                            System.Windows.Forms.Application.DoEvents();
                                            var converter = ViewFrameToGeoJsonConverterFactory.CreateConverter(vf);
                                            if (converter == null) continue;
                                            var geoJsonFeatures = converter.Convert(vf);
                                            gjfc.Features.AddRange(geoJsonFeatures);

                                            #region Debug
                                            ////Debug
                                            //var f = geoJsonFeatures.First();
                                            //double rotationRad = (double)f.Properties["Rotation"] * (Math.PI / 180.0);
                                            //Point2d startPoint = new Point2d((double[])f.Properties["Centroid"]);
                                            //Point3d endPoint = new Point3d(
                                            //    startPoint.X + 25 * Math.Cos(rotationRad),
                                            //    startPoint.Y + 25 * Math.Sin(rotationRad), 0);

                                            //Line line = new Line(startPoint.To3D(), endPoint);
                                            //line.AddEntityToDbModelSpace(localDb); 
                                            #endregion
                                        }
                                    }
                                    catch (System.Exception)
                                    {
                                        xTx.Abort();
                                        tx.Abort();
                                        xdb.RestoreForwardingXrefSymbols();
                                        return;
                                        //throw;
                                    }

                                    xTx.Commit();
                                }
                                // And then set things back, afterwards
                                //HostApplicationServices.WorkingDatabase = db;
                                xdb.RestoreForwardingXrefSymbols();
                            }
                        }
                    }
                }
                catch (System.Exception ex)
                {
                    tx.Abort();
                    prdDbg(ex);
                    return;
                }
                tx.Commit();
            }

            var options = new JsonSerializerOptions
            {
                //WriteIndented = true,
                Converters = { new JsonConverterDouble(8) }
            };

            string path = Path.GetDirectoryName(localDb.Filename);
            string geoJsonFileName = Path.Combine(path, "ViewFrames.geojson");

            string json = JsonSerializer.Serialize(gjfc, options);
            File.WriteAllText(geoJsonFileName, json, new UTF8Encoding(false));
        }

        /// <command>EXPORTVIEWFRAMESTODWG</command>
        /// <summary>
        /// Exports view frames from all xrefs to a DWG file.
        /// </summary>
        /// <category>GIS</category>
        [CommandMethod("EXPORTVIEWFRAMESTODWG")]
        public void exportviewframestodwg()
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database localDb = docCol.MdiActiveDocument.Database;

            Database blockDb = new Database(false, true);
            if (!File.Exists(@"X:\AutoCAD DRI - SETUP\Templates\acadiso.dwt"))
                throw new System.Exception(@"X:\AutoCAD DRI - SETUP\Templates\acadiso.dwt does not exist!");
            blockDb.ReadDwgFile(@"X:\AutoCAD DRI - SETUP\Templates\acadiso.dwt",
                FileOpenMode.OpenForReadAndAllShare, false, null);

            string lyrName = "0-ViewFrames";
            blockDb.CheckOrCreateLayer(lyrName);

            string hostFileName = localDb.Filename;

            using (Transaction blockTx = blockDb.TransactionManager.StartTransaction())
            using (Transaction tx = localDb.TransactionManager.StartTransaction())
            {
                try
                {
                    var bt = (BlockTable)tx.GetObject(localDb.BlockTableId, OpenMode.ForRead);
                    var ms = (BlockTableRecord)tx.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);

                    foreach (Oid id in ms)
                    {
                        var br = tx.GetObject(id, OpenMode.ForRead) as BlockReference;
                        if (br == null) continue;

                        var bd = (BlockTableRecord)tx.GetObject(br.BlockTableRecord, OpenMode.ForRead);
                        if (!bd.IsFromExternalReference) continue;

                        var xdb = bd.GetXrefDatabase(false);
                        if (xdb == null) continue;
                        string fileName = xdb.Filename;

                        //editor.WriteMessage($"\n{xdb.Filename}.");
                        System.Windows.Forms.Application.DoEvents();
                        if (IsFileLockedOrReadOnly(new FileInfo(fileName)))
                        {
                            prdDbg("\nUnable to modify the external reference. " +
                                "It may be open in the editor or read-only.");
                            System.Windows.Forms.Application.DoEvents();
                        }
                        else
                        {
                            using (var xf = XrefFileLock.LockFile(xdb.XrefBlockId))
                            {
                                //Make sure the original symbols are loaded
                                xdb.RestoreOriginalXrefSymbols();
                                // Depending on the operation you're performing,
                                // you may need to set the WorkingDatabase to
                                // be that of the Xref
                                //HostApplicationServices.WorkingDatabase = xdb;

                                using (Transaction xTx = xdb.TransactionManager.StartTransaction())
                                {
                                    try
                                    {
                                        var vfs = xdb.HashSetOfType<ViewFrame>(xTx);

                                        foreach (ViewFrame vf in vfs)
                                        {
                                            string name = vf.Name;

                                            DBObjectCollection objs = new DBObjectCollection();
                                            vf.Explode(objs);

                                            foreach (DBObject obj in objs)
                                            {
                                                if (obj is BlockReference vfbr)
                                                {
                                                    objs = new DBObjectCollection();
                                                    vfbr.Explode(objs);

                                                    foreach (DBObject obj2 in objs)
                                                    {
                                                        if (obj2 is Polyline pline)
                                                        {
                                                            Polyline newPline = new Polyline(pline.NumberOfVertices);
                                                            for (int i = 0; i < pline.NumberOfVertices; i++)
                                                            {
                                                                newPline.AddVertexAt(i, pline.GetPoint2dAt(i), 0, 0, 0);
                                                            }

                                                            newPline.Closed = true;
                                                            newPline.AddEntityToDbModelSpace(blockDb);
                                                            newPline.Layer = lyrName;

                                                            LineSegment2d segment = newPline.GetLineSegment2dAt(0);

                                                            var text = new Autodesk.AutoCAD.DatabaseServices.MText();
                                                            text.Contents = name;
                                                            text.TextHeight = 10;

                                                            double rotationRadians = segment.Direction.Angle;
                                                            double rotationDegrees = rotationRadians * (180.0 / Math.PI);

                                                            if (rotationDegrees > 90 && rotationDegrees < 270)
                                                                rotationRadians += Math.PI;

                                                            text.Rotation = rotationRadians;

                                                            Extents3d extents = newPline.GeometricExtents;
                                                            Point3d center = new Point3d(
                                                                (extents.MaxPoint.X + extents.MinPoint.X) / 2.0,
                                                                (extents.MaxPoint.Y + extents.MinPoint.Y) / 2.0,
                                                                0);

                                                            text.Location = center;
                                                            text.Attachment = AttachmentPoint.MiddleCenter;

                                                            text.BackgroundFill = true;
                                                            text.UseBackgroundColor = true;
                                                            text.BackgroundScaleFactor = 1.2;

                                                            text.AddEntityToDbModelSpace(blockDb);
                                                            text.Layer = lyrName;
                                                        }
                                                    }
                                                }
                                            }
                                        }
                                    }
                                    catch (System.Exception)
                                    {
                                        xTx.Abort();
                                        tx.Abort();
                                        xdb.RestoreForwardingXrefSymbols();
                                        blockTx.Abort();
                                        blockTx.Dispose();
                                        blockDb.Dispose();
                                        return;
                                        //throw;
                                    }

                                    xTx.Commit();
                                }
                                // And then set things back, afterwards
                                //HostApplicationServices.WorkingDatabase = db;
                                xdb.RestoreForwardingXrefSymbols();
                            }
                        }
                    }
                }
                catch (System.Exception ex)
                {
                    tx.Abort();
                    blockTx.Abort();
                    blockTx.Dispose();
                    blockDb.Dispose();
                    prdDbg(ex);
                    return;
                }
                tx.Commit();
                blockTx.Commit();

                var path = Path.Combine(Path.GetDirectoryName(hostFileName), "ViewFrames.dwg");
                prdDbg("Filen gemt i " + path);
                blockDb.SaveAs(path, DwgVersion.Newest);
            }

            blockDb.Dispose();
        }

        /// <command>EXPORTFJVTOGEOJSONWGS84</command>
        /// <summary>
        /// Exports fjernvarme fremtidig to an all polygon GeoJSON file in WGS84 coordinate system.
        /// All elements are converted to polygons for better presentation.
        /// </summary>
        /// <category>GIS</category>
        [CommandMethod("EXPORTFJVTOGEOJSONWGS84")]
        public void exportfjvtogeojson3wgs84()
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database localDb = docCol.MdiActiveDocument.Database;
            Editor editor = docCol.MdiActiveDocument.Editor;

            GeoJsonFeatureCollection gjfc = new GeoJsonFeatureCollection("FjernVarme");

            using (Transaction tx = localDb.TransactionManager.StartTransaction())
            {
                try
                {
                    var ents = localDb.GetFjvEntities(tx, true);

                    foreach (var ent in ents)
                    {
                        var opts = new FjvToGeoJsonConverterOptions()
                        {
                            CRS = CRS.WGS84
                        };
                        var converter = FjvToGeoJsonConverterFactory.CreateConverter(ent, opts);
                        if (converter == null) continue;
                        var geoJsonFeature = converter.Convert(ent);
                        gjfc.Features.AddRange(geoJsonFeature);
                    }
                }
                catch (System.Exception ex)
                {
                    tx.Abort();
                    prdDbg(ex);
                    return;
                }
                tx.Commit();
            }

            var encoderSettings = new TextEncoderSettings();
            encoderSettings.AllowRange(UnicodeRanges.All);

            var options = new JsonSerializerOptions
            {
                //WriteIndented = true,
                //PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                Encoder = JavaScriptEncoder.Create(encoderSettings),
                Converters = { new JsonConverterDouble(8) }
            };

            string path = Path.GetDirectoryName(localDb.Filename);

            string geoJsonFileName = Path.Combine(path, "Fjernvarme.geojson");
            string json = JsonSerializer.Serialize(gjfc, options);

            try
            {
                File.WriteAllText(geoJsonFileName, json);
            }
            catch (System.IO.IOException)
            {
                prdDbg("File is locked for write! Abort operation.");
                return;
            }
        }

        /// <command>EXPORTFJVTOKML</command>
        /// <summary>
        /// Exports fjernvarme fremtidig to an all polygon KML file to use in Google Earth.
        /// All elements are converted to polygons for better presentation.
        /// </summary>
        /// <category>GIS</category>
        [CommandMethod("EXPORTFJVTOKML")]
        public void exportfjvtokml()
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database localDb = docCol.MdiActiveDocument.Database;
            Editor editor = docCol.MdiActiveDocument.Editor;

            GeoJsonFeatureCollection gjfc = new GeoJsonFeatureCollection("FjernVarme");            

            using (Transaction tx = localDb.TransactionManager.StartTransaction())
            {
                try
                {
                    var ents = localDb.GetFjvEntities(tx, true);

                    foreach (var ent in ents)
                    {
                        var opts = new FjvToGeoJsonConverterOptions()
                        {
                            CRS = CRS.WGS84
                        };
                        var converter = FjvToGeoJsonConverterFactory.CreateConverter(ent, opts);
                        if (converter == null) continue;
                        var geoJsonFeature = converter.Convert(ent);
                        gjfc.Features.AddRange(geoJsonFeature);
                    }
                }
                catch (System.Exception ex)
                {
                    tx.Abort();
                    prdDbg(ex);
                    return;
                }
                tx.Commit();
            }

            var kmlDoc = new SharpKml.Dom.Document();
            kmlDoc.Name = "Fjernvarme";

            #region Create styles for coloring polygons
            var stylesByColor = new Dictionary<string, SharpKml.Dom.Style>(StringComparer.OrdinalIgnoreCase);

            foreach (var feature in gjfc.Features)
            {
                if (!feature.Properties.TryGetValue("color", out var colorObj)) continue;

                string colorHex = colorObj?.ToString()?.Trim() ?? "#000000";
                if (!Regex.IsMatch(colorHex, "^#?[0-9a-fA-F]{6}$"))
                    colorHex = "#000000";

                colorHex = colorHex.StartsWith("#") ? colorHex : $"#{colorHex}";
                colorHex = colorHex.ToLowerInvariant();

                if (stylesByColor.ContainsKey(colorHex)) continue;

                var style = new SharpKml.Dom.Style
                {
                    Id = $"style-{colorHex.Substring(1)}", // e.g. "style-ff0000"
                    Polygon = new SharpKml.Dom.PolygonStyle { Color = ParseHexToColor32(colorHex), Fill = true, Outline = true },
                    Line = new SharpKml.Dom.LineStyle { Color = ParseHexToColor32(colorHex), Width = 2 }
                };

                stylesByColor[colorHex] = style;
                kmlDoc.AddStyle(style);
            }
            #endregion

            foreach (var feature in gjfc.Features)
            {
                var gjpolygon = feature.Geometry as GeoJsonGeometryPolygon;
                if (gjpolygon == null) continue;

                var polygon = new SharpKml.Dom.Polygon();
                var outerBoundary = new SharpKml.Dom.LinearRing();
                outerBoundary.Coordinates = [.. gjpolygon.Coordinates.SelectMany(x => x.Select(y => new Vector(y[1], y[0])))];
                polygon.OuterBoundary = new SharpKml.Dom.OuterBoundary { LinearRing = outerBoundary };

                var sb = new StringBuilder();
                void AddLine(string label, string? value)
                {
                    if (!string.IsNullOrWhiteSpace(value))
                        sb.AppendLine($"<p><b>{label}</b><br/>{value}</p>");
                    else sb.AppendLine($"<p><b>{label}</b><br/>" + @"¯\_(ツ)_/¯</p>");
                }

                foreach (var prop in feature.Properties)                
                    AddLine(prop.Key, prop.Value?.ToString());

                string colorHex = feature.Properties.TryGetValue("color", out var colorObj)
                    ? colorObj?.ToString() : "#000000"; // default

                if (!Regex.IsMatch(colorHex ?? "", "^#?[0-9a-fA-F]{6}$"))
                    colorHex = "#000000";

                colorHex = colorHex.StartsWith("#") ? colorHex : $"#{colorHex}";
                colorHex = colorHex.ToLowerInvariant();

                var styleId = stylesByColor[colorHex].Id;

                var placemark = new SharpKml.Dom.Placemark()
                {
                    Geometry = polygon,                    
                    Description = new SharpKml.Dom.Description { Text = sb.ToString() },
                    StyleUrl = new Uri($"#{styleId}", UriKind.Relative)
                };

                kmlDoc.AddFeature(placemark);
                //prdDbg(feature.Properties.Select(x => $"{x.Key}: {x.Value}").Aggregate((x, y) => $"{x}, {y}"));
            }

            var kml = new SharpKml.Dom.Kml { Feature = kmlDoc };
            var serializer = new SharpKml.Base.Serializer();

            string path = Path.GetDirectoryName(localDb.Filename);
            string kmlFileName = Path.Combine(path, "Fjernvarme.kml");

            using (var stream = File.Create(kmlFileName)) serializer.Serialize(kml, stream);


            //var encoderSettings = new TextEncoderSettings();
            //encoderSettings.AllowRange(UnicodeRanges.All);

            //var options = new JsonSerializerOptions
            //{
            //    //WriteIndented = true,
            //    //PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            //    Encoder = JavaScriptEncoder.Create(encoderSettings),
            //    Converters = { new JsonConverterDouble(8) }
            //};

            //string geoJsonFileName = Path.Combine(path, "Fjernvarme.geojson");
            //string json = JsonSerializer.Serialize(gjfc, options);

            //try
            //{
            //    File.WriteAllText(geoJsonFileName, json);
            //}
            //catch (System.IO.IOException)
            //{
            //    prdDbg("File is locked for write! Abort operation.");
            //    return;
            //}
        }

        private static Color32 ParseHexToColor32(string hex)
        {
            if (string.IsNullOrWhiteSpace(hex) || !Regex.IsMatch(hex, "^#?[0-9a-fA-F]{6}$"))
                return new Color32(255, 0, 0, 0); // default: opaque black

            hex = hex.TrimStart('#');

            byte r = Convert.ToByte(hex.Substring(0, 2), 16);
            byte g = Convert.ToByte(hex.Substring(2, 2), 16);
            byte b = Convert.ToByte(hex.Substring(4, 2), 16);

            return new Color32(255, b, g, r); // alpha, blue, green, red
        }

        /// <command>EXPORTFJVTOGEOJSONUTM32N</command>
        /// <summary>
        /// Exports fjernvarme fremtdig to an all polygon GeoJSON file in UTM32N coordinate system.
        /// All elements are converted to polygons for better presentation.
        /// </summary>
        /// <category>GIS</category>
        [CommandMethod("EXPORTFJVTOGEOJSONUTM32N")]
        public void exportfjvtogeojson3utm32N()
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database localDb = docCol.MdiActiveDocument.Database;
            Editor editor = docCol.MdiActiveDocument.Editor;

            GeoJsonFeatureCollection gjfc = new GeoJsonFeatureCollection("FjernVarme");

            using (Transaction tx = localDb.TransactionManager.StartTransaction())
            {
                try
                {
                    var ents = localDb.GetFjvEntities(tx, true);

                    foreach (var ent in ents)
                    {
                        var converter = FjvToGeoJsonConverterFactory.CreateConverter(ent);
                        if (converter == null) continue;
                        var geoJsonFeature = converter.Convert(ent);
                        gjfc.Features.AddRange(geoJsonFeature);
                    }
                }
                catch (System.Exception ex)
                {
                    tx.Abort();
                    prdDbg(ex);
                    return;
                }
                tx.Commit();
            }

            var encoderSettings = new TextEncoderSettings();
            encoderSettings.AllowRange(UnicodeRanges.All);

            var options = new JsonSerializerOptions
            {
                //WriteIndented = true,
                //PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                Encoder = JavaScriptEncoder.Create(encoderSettings),
                Converters = { new JsonConverterDouble(4) }
            };

            string path = Path.GetDirectoryName(localDb.Filename);

            string geoJsonFileName = Path.Combine(path, "Fjernvarme.geojson");
            string json = JsonSerializer.Serialize(gjfc, options);

            try
            {
                File.WriteAllText(geoJsonFileName, json);
            }
            catch (System.IO.IOException)
            {
                prdDbg("File is locked for write! Abort operation.");
                return;
            }
        }

        /// <command>SETPROFILEVIEWSTYLE</command>
        /// <summary>
        /// Sets the style of bottom band to Norsyn standard.
        /// Sets the band to show elevation of surface profile.
        /// MIDT profile is not handled in any way.
        /// </summary>
        /// <category>Longitudinal Profiles</category>
        [CommandMethod("SETPROFILEVIEWSTYLE")]
        public void setprofileviewstyle()
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database localDb = docCol.MdiActiveDocument.Database;
            Editor ed = docCol.MdiActiveDocument.Editor;
            Document doc = docCol.MdiActiveDocument;
            CivilDocument civilDoc = Autodesk.Civil.ApplicationServices.CivilApplication.ActiveDocument;

            using (Transaction tx = localDb.TransactionManager.StartTransaction())
            {
                try
                {
                    BlockTable bt = tx.GetObject(localDb.BlockTableId, OpenMode.ForWrite) as BlockTable;

                    #region Stylize Profile Views
                    HashSet<ProfileView> pvs = localDb.HashSetOfType<ProfileView>(tx);

                    foreach (ProfileView pv in pvs)
                    {
                        pv.CheckOrOpenForWrite();

                        ObjectIdCollection psIds = pv.AlignmentId.Go<Alignment>(tx).GetProfileIds();
                        HashSet<Profile> ps = new HashSet<Profile>();
                        foreach (Oid oid in psIds) ps.Add(oid.Go<Profile>(tx));

                        Profile surfaceProfile = ps.Where(x => x.Name.Contains("surface")).FirstOrDefault();
                        Oid surfaceProfileId = Oid.Null;
                        if (surfaceProfile != null) surfaceProfileId = surfaceProfile.ObjectId;
                        else ed.WriteMessage("\nSurface profile not found!");

                        //this doesn't quite work
                        Oid pvbsId = civilDoc.Styles.ProfileViewBandSetStyles["EG-FG Elevations and Stations"];
                        ProfileViewBandSet pvbs = pv.Bands;
                        pvbs.ImportBandSetStyle(pvbsId);

                        //try this
                        Oid pvBSId1 = civilDoc.Styles.BandStyles.ProfileViewProfileDataBandStyles["Elevations and Stations"];
                        Oid pvBSId2 = civilDoc.Styles.BandStyles.ProfileViewProfileDataBandStyles["TitleBuffer"];
                        ProfileViewBandItemCollection pvic = new ProfileViewBandItemCollection(pv.Id, BandLocationType.Bottom);
                        pvic.Add(pvBSId1);
                        pvic.Add(pvBSId2);
                        pvbs.SetBottomBandItems(pvic);

                        ProfileViewBandItemCollection pbic = pvbs.GetBottomBandItems();
                        for (int i = 0; i < pbic.Count; i++)
                        {
                            ProfileViewBandItem pvbi = pbic[i];
                            if (i == 0) pvbi.Gap = 0;
                            else if (i == 1) pvbi.Gap = 0.016;
                            if (surfaceProfileId != Oid.Null) pvbi.Profile1Id = surfaceProfileId;
                            pvbi.LabelAtStartStation = true;
                            pvbi.LabelAtEndStation = true;
                        }
                        pvbs.SetBottomBandItems(pbic);
                    }
                    #endregion
                }
                catch (System.Exception ex)
                {
                    tx.Abort();
                    ed.WriteMessage("\n" + ex.ToString());
                    return;
                }
                tx.Commit();
            }
        }

        /// <command>PROCESSALLSHEETSINEDITOR</command>
        /// <summary>
        /// Using a list of drawings, opens them all in editor and forces references to update.
        /// Used to refresh sheets in batch mode to force title block to update.
        /// </summary>
        /// <category>Sheet Management</category>
        [CommandMethod("PROCESSALLSHEETSINEDITOR", CommandFlags.Session)]
        public void processallsheetsineditor()
        {
            DocumentCollection docCol = Application.DocumentManager;
            //Application.DocumentManager.DocumentActivationEnabled = true;
            try
            {
                #region Dialog box for file list selection and path determination

                string path = string.Empty;
                OpenFileDialog dialog = new OpenFileDialog()
                {
                    Title = "Choose txt file:",
                    DefaultExt = "txt",
                    Filter = "txt files (*.txt)|*.txt|All files (*.*)|*.*",
                    FilterIndex = 0
                };
                if (dialog.ShowDialog() == DialogResult.OK)
                {
                    path = dialog.FileName;
                }
                else return;
                List<string> fileList;
                fileList = File.ReadAllLines(path).ToList();
                path = Path.GetDirectoryName(path) + "\\";
                #endregion

                foreach (string name in fileList)
                {
                    prdDbg(name);
                    string fileName = path + name;
                    #region Open drawings in editor

                    Document doc = DocumentCollectionExtension.Open(docCol, fileName, false);
                    docCol.MdiActiveDocument = doc;
                    docCol.MdiActiveDocument.Editor.Command("_SYNCHRONIZEREFERENCES");
                    docCol.MdiActiveDocument.Editor.Command("_qsave");
                    docCol.MdiActiveDocument.Editor.Command("_close");
                    #endregion

                    System.Windows.Forms.Application.DoEvents();
                }
            }
            catch (System.Exception ex)
            {
                Application.DocumentManager.MdiActiveDocument.Editor.WriteMessage("\n" + ex.ToString());
                return;
            }
        }
    }
}
