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

using CSharpFunctionalExtensions;

using Dreambuild.AutoCAD;

using GroupByCluster;

using IntersectUtilities.LongitudinalProfiles;
using IntersectUtilities.LongitudinalProfiles.Detailing;
using IntersectUtilities.LongitudinalProfiles.Detailing.BlockDetailing;
using IntersectUtilities.LongitudinalProfiles.Detailing.ProfileViewSymbol;
using IntersectUtilities.LongitudinalProfiles.KoteReport;
using IntersectUtilities.LongitudinalProfiles.Relocability;
using IntersectUtilities.PipelineNetworkSystem;
using IntersectUtilities.PipelineNetworkSystem.PipelineSizeArray;
using IntersectUtilities.UtilsCommon;
using IntersectUtilities.UtilsCommon.DataManager;
using IntersectUtilities.UtilsCommon.DataManager.CsvData;
using IntersectUtilities.UtilsCommon.Enums;
using IntersectUtilities.UtilsCommon.Graphs;

using MoreLinq;

using System.Data;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

using static IntersectUtilities.Enums;
using static IntersectUtilities.HelperMethods;
using static IntersectUtilities.PipeScheduleV2.PipeScheduleV2;
using static IntersectUtilities.Utils;
using static IntersectUtilities.UtilsCommon.Utils;

using Application = Autodesk.AutoCAD.ApplicationServices.Application;
using Assembly = System.Reflection.Assembly;
using BlockReference = Autodesk.AutoCAD.DatabaseServices.BlockReference;
using CivSurface = Autodesk.Civil.DatabaseServices.Surface;
using Color = Autodesk.AutoCAD.Colors.Color;
using DBObject = Autodesk.AutoCAD.DatabaseServices.DBObject;
using Entity = Autodesk.AutoCAD.DatabaseServices.Entity;
using Label = Autodesk.Civil.DatabaseServices.Label;
using ObjectIdCollection = Autodesk.AutoCAD.DatabaseServices.ObjectIdCollection;
using Oid = Autodesk.AutoCAD.DatabaseServices.ObjectId;
using OpenMode = Autodesk.AutoCAD.DatabaseServices.OpenMode;
using Npp = NorsynObjectsInterop.NorsynProjectionProfileLabel;


namespace IntersectUtilities
{
    public partial class Intersect
    {
        /// <command>CHEL</command>
        /// <summary>
        /// CHanges the ELevation of a selected projected COGO point by the input value.
        /// </summary>
        /// <category>Longitudinal Profiles</category>
        [CommandMethod("CHEL")]
        public void changeelevationofprojectedcogopoint()
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database db = docCol.MdiActiveDocument.Database;
            Editor editor = docCol.MdiActiveDocument.Editor;
            Document doc = docCol.MdiActiveDocument;
            CivilDocument civilDoc = Autodesk
                .Civil
                .ApplicationServices
                .CivilApplication
                .ActiveDocument;

            using (Transaction tx = db.TransactionManager.StartTransaction())
            {
                try
                {
                    #region Select Label
                    //Get alignment
                    PromptEntityOptions promptEntityOptions1 = new PromptEntityOptions(
                        "\nSelect label of Cogo Point on Profile View:"
                    );
                    promptEntityOptions1.SetRejectMessage("\n Not a label");
                    promptEntityOptions1.AddAllowedClass(typeof(ProfileProjectionLabel), true);
                    PromptEntityResult entity1 = editor.GetEntity(promptEntityOptions1);
                    if (((PromptResult)entity1).Status != PromptStatus.OK)
                        return;
                    Autodesk.AutoCAD.DatabaseServices.ObjectId alObjId = entity1.ObjectId;
                    LabelBase label = (LabelBase)tx.GetObject(alObjId, OpenMode.ForRead, false);
                    #endregion

                    Oid fId = label.FeatureId;

                    CogoPoint p = (CogoPoint)tx.GetObject(fId, OpenMode.ForWrite);
                    PromptDoubleResult result = editor.GetDouble("\nValue to modify elevation:");
                    if (((PromptResult)result).Status != PromptStatus.OK)
                    {
                        tx.Abort();
                        return;
                    }

                    double distToMove = result.Value;

                    editor.WriteMessage($"\nCogoElevation: {p.Elevation}");

                    editor.WriteMessage($"\nCalculated elevation: {p.Elevation + distToMove}");

                    p.Elevation += distToMove;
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

        /// <command>CHD</command>
        /// <summary>
        /// Changes the depth for a projected point.
        /// The deph is calculated as the difference between the surface elevation and the point elevation.
        /// The user inputs the new depth and the point elevation is calculated accordingly.
        /// </summary>
        /// <category>Longitudinal Profiles</category>
        [CommandMethod("CHD")]
        public void changedephforprojectedpoint()
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database db = docCol.MdiActiveDocument.Database;
            Editor editor = docCol.MdiActiveDocument.Editor;
            Document doc = docCol.MdiActiveDocument;

            using (Transaction tx = db.TransactionManager.StartTransaction())
            {
                try
                {
                    #region Select Label
                    //Get alignment
                    PromptEntityOptions promptEntityOptions1 = new PromptEntityOptions(
                        "\nSelect label of Cogo Point on Profile View:"
                    );
                    promptEntityOptions1.SetRejectMessage("\n Not a label");
                    promptEntityOptions1.AddAllowedClass(typeof(ProfileProjectionLabel), true);
                    PromptEntityResult entity1 = editor.GetEntity(promptEntityOptions1);
                    if (((PromptResult)entity1).Status != PromptStatus.OK)
                    {
                        tx.Abort();
                        return;
                    }
                    Autodesk.AutoCAD.DatabaseServices.ObjectId alObjId = entity1.ObjectId;
                    LabelBase label = tx.GetObject(alObjId, OpenMode.ForRead, false) as LabelBase;
                    #endregion

                    Oid fId = label.FeatureId;

                    CogoPoint pt = tx.GetObject(fId, OpenMode.ForWrite) as CogoPoint;
                    var pv = label.ViewId.Go<ProfileView>(tx);
                    Alignment al = pv.AlignmentId.Go<Alignment>(tx);
                    Profile p = default;
                    foreach (var item in al.GetProfileIds().Entities<Profile>(tx))
                    {
                        if (item.Name.EndsWith("surface_P"))
                            p = item;
                    }
                    if (p == null)
                        throw new System.Exception("No surface profile found!");

                    double station = al.StationAtPoint(pt.Location);
                    double surfaceElevation = p.ElevationAt(station);

                    prdDbg($"Current surface elevation: {surfaceElevation.ToString("0.000")}");
                    editor.WriteMessage(
                        $"\nCurrent point elevation: {pt.Elevation.ToString("0.000")}"
                    );
                    editor.WriteMessage(
                        $"\nCurrent point depth: {(surfaceElevation - pt.Elevation).ToString("0.000")}"
                    );

                    PromptDoubleResult result = editor.GetDouble("\nIndtast ny dybde:");
                    if (((PromptResult)result).Status != PromptStatus.OK)
                    {
                        tx.Abort();
                        return;
                    }
                    double newDepth = result.Value;

                    editor.WriteMessage($"\nTarget point depth: {newDepth.ToString("0.000")}");
                    editor.WriteMessage(
                        $"\nTarget point elevation: {(surfaceElevation - newDepth).ToString("0.000")}"
                    );

                    pt.Elevation = surfaceElevation - newDepth;
                }
                catch (System.Exception ex)
                {
                    tx.Abort();
                    editor.WriteMessage("\n" + ex.ToString());
                    return;
                }
                tx.Commit();
            }
        }

        /// <command>SELBYLABEL</command>
        /// <summary>
        /// Selects COGO points by their projection labels.
        /// The user must select a label of a COGO point on a profile view,
        /// and then the command selects the corresponding COGO point.
        /// </summary>
        /// <category>Selection</category>
        [CommandMethod("SELBYLABEL")]
        public void selectcogopointbyprojectionlabel()
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database db = docCol.MdiActiveDocument.Database;
            Editor editor = docCol.MdiActiveDocument.Editor;
            Document doc = docCol.MdiActiveDocument;
            CivilDocument civilDoc = Autodesk
                .Civil
                .ApplicationServices
                .CivilApplication
                .ActiveDocument;

            using (Transaction tx = db.TransactionManager.StartTransaction())
            {
                try
                {
                    #region Select Label
                    //Get alignment
                    PromptEntityOptions promptEntityOptions1 = new PromptEntityOptions(
                        "\nSelect label of Cogo Point on Profile View:"
                    );
                    promptEntityOptions1.SetRejectMessage("\n Not a label");
                    promptEntityOptions1.AddAllowedClass(typeof(ProfileProjectionLabel), true);
                    PromptEntityResult entity1 = editor.GetEntity(promptEntityOptions1);
                    if (((PromptResult)entity1).Status != PromptStatus.OK)
                    {
                        tx.Abort();
                        return;
                    }
                    Autodesk.AutoCAD.DatabaseServices.ObjectId alObjId = entity1.ObjectId;
                    LabelBase label = tx.GetObject(alObjId, OpenMode.ForRead, false) as LabelBase;
                    #endregion

                    Oid fId = label.FeatureId;
                    editor.SetImpliedSelection(new[] { fId });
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

        /// <command>CREATESURFACEPROFILES</command>
        /// <summary>
        /// Creates surface profiles for all alignments in current drawing.
        /// </summary>
        /// <category>Longitudinal Profiles</category>
        [CommandMethod("CREATESURFACEPROFILES")]
        public void createsurfaceprofiles()
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database db = docCol.MdiActiveDocument.Database;

            var dro = DataReferencesOptions.Create();
            if (dro == null) return;
            var dm = new DataManager(dro);

            using Database xRefSurfaceDB = dm.Surface();
            prdDbg(xRefSurfaceDB.Filename);
            using Transaction xRefSurfaceTx = xRefSurfaceDB.TransactionManager.StartTransaction();

            using Transaction tx = db.TransactionManager.StartTransaction();
            var allAlignments = db.ListOfType<Alignment>(tx).OrderBy(x => x.Name).ToList();

            try
            {
                var surface =
                    xRefSurfaceDB.HashSetOfType<TinSurface>(xRefSurfaceTx).FirstOrDefault()
                    as CivSurface;

                if (surface == null)
                {
                    prdDbg("Surface could not be loaded!");
                    return;
                }

                createsurfaceprofilesmethod(dro, allAlignments, surface);
            }
            catch (System.Exception ex)
            {
                tx.Abort();
                return;
            }
            tx.Commit();
        }

        private void createsurfaceprofilesmethod(
            DataReferencesOptions dro,
            List<Alignment> allAlignments,
            CivSurface surface
        )
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database db = docCol.MdiActiveDocument.Database;
            Editor editor = docCol.MdiActiveDocument.Editor;
            Document doc = docCol.MdiActiveDocument;
            CivilDocument civilDoc = Autodesk
                .Civil
                .ApplicationServices
                .CivilApplication
                .ActiveDocument;

            using (Transaction tx = db.TransactionManager.StartTransaction())
            {
                if (dro == null)
                    dro = DataReferencesOptions.Create();
                if (dro == null) return;

                string projectName = dro.ProjectName;
                string etapeName = dro.EtapeName;

                var dm = new DataManager(dro);

                try
                {
                    #region Create surface profiles

                    #region Get terrain layer id

                    LayerTable lt = db.LayerTableId.GetObject(OpenMode.ForRead) as LayerTable;
                    string terrainLayerName = "0_TERRAIN_PROFILE";
                    Oid terrainLayerId = Oid.Null;
                    if (!lt.Has(terrainLayerName))
                    {
                        LayerTableRecord ltr = new LayerTableRecord();
                        ltr.Name = terrainLayerName;
                        ltr.Color = Color.FromColorIndex(ColorMethod.ByAci, 34);
                        lt.CheckOrOpenForWrite();
                        terrainLayerId = lt.Add(ltr);
                        tx.AddNewlyCreatedDBObject(ltr, true);
                    }
                    else
                        terrainLayerId = lt[terrainLayerName];

                    if (terrainLayerId == Oid.Null)
                    {
                        editor.WriteMessage("Terrain layer missing!");
                        throw new System.Exception("Terrain layer missing!");
                    }

                    #endregion

                    Oid profileStyleId = civilDoc.Styles.ProfileStyles["Terræn"];
                    Oid profileLabelSetStyleId = civilDoc
                        .Styles
                        .LabelSetStyles
                        .ProfileLabelSetStyles["_No Labels"];

                    foreach (Alignment alignment in allAlignments)
                    {
                        Oid surfaceProfileId = Oid.Null;
                        string profileName = $"{alignment.Name}_surface_P";
                        bool noProfileExists = true;
                        ObjectIdCollection pIds = alignment.GetProfileIds();
                        foreach (Oid pId in pIds)
                        {
                            Profile p = pId.Go<Profile>(tx);
                            if (p.Name == profileName)
                            {
                                noProfileExists = false;
                                surfaceProfileId = pId;
                            }
                        }
                        if (noProfileExists)
                        {
                            try
                            {
                                surfaceProfileId = Profile.CreateFromSurface(
                                    profileName,
                                    alignment.ObjectId,
                                    surface.ObjectId,
                                    terrainLayerId,
                                    profileStyleId,
                                    profileLabelSetStyleId
                                );
                            }
                            catch (System.Exception ex)
                            {
                                prdDbg(alignment.Name + " failed!");
                                prdDbg(ex);
                                continue;
                            }


                            editor.WriteMessage($"\nSurface profile created for {alignment.Name}.");
                        }

                        System.Windows.Forms.Application.DoEvents();
                    }
                    #endregion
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

        /// <command>CREATEPROFILEVIEWS</command>
        /// <summary>
        /// Creates profile views for all alignments in current drawing.
        /// </summary>
        /// <category>Profile Views</category>
        [CommandMethod("CREATEPROFILEVIEWS")]
        public void createprofileviews()
        {
            createprofileviewsmethod();
        }

        private void createprofileviewsmethod(Point3d selectedPoint = default)
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database localDb = docCol.MdiActiveDocument.Database;
            Editor editor = docCol.MdiActiveDocument.Editor;
            Document doc = docCol.MdiActiveDocument;
            CivilDocument civilDoc = Autodesk
                .Civil
                .ApplicationServices
                .CivilApplication
                .ActiveDocument;

            using (Transaction tx = localDb.TransactionManager.StartTransaction())
            {
                try
                {
                    //Prepare for saving all the time
                    HostApplicationServices hs = HostApplicationServices.Current;

                    string path = hs.FindFile(doc.Name, doc.Database, FindFileHint.Default);

                    #region Alignments and profile views
                    List<Alignment> allAlignments = localDb
                        .ListOfType<Alignment>(tx)
                        .OrderBy(x => x.Name)
                        .ToList();
                    prdDbg($"Number of all alignments in drawing: {allAlignments.Count}");
                    HashSet<ProfileView> pvSetExisting = localDb.HashSetOfType<ProfileView>(tx);
                    HashSet<string> pvNames = pvSetExisting.Select(x => x.Name).ToHashSet();
                    //Filter out already created profile views
                    allAlignments = allAlignments
                        .Where(x => !pvNames.Contains(x.Name + "_PV"))
                        .OrderBy(x => x.Name)
                        .ToList();
                    prdDbg($"Number of alignments without profile view: {allAlignments.Count}");
                    #endregion

                    #region Create profile views
                    Oid profileViewBandSetStyleId = civilDoc.Styles.ProfileViewBandSetStyles[
                        "EG-FG Elevations and Stations"
                    ];
                    Oid profileViewStyleId = civilDoc.Styles.ProfileViewStyles[
                        "PROFILE VIEW L TO R NO SCALE"
                    ];

                    int index = 1;

                    #region Select point
                    if (selectedPoint == default)
                    {
                        PromptPointOptions pPtOpts = new PromptPointOptions("");
                        // Prompt for the start point
                        pPtOpts.Message = "\nSelect location where to draw first profile view:";
                        PromptPointResult pPtRes = editor.GetPoint(pPtOpts);
                        selectedPoint = pPtRes.Value;
                        // Exit if the user presses ESC or cancels the command
                        if (pPtRes.Status != PromptStatus.OK)
                            throw new System.Exception("Aborted by user!");
                    }
                    #endregion

                    editor.Regen();

                    if (allAlignments.Count == 0)
                        throw new System.Exception("Selection of alignment(s) failed!");

                    foreach (Alignment alignment in allAlignments)
                    {
                        #region Create profile view
                        //Profile view Id init
                        Oid pvId = Oid.Null;

                        editor.WriteMessage(
                            $"\n_-*-_ | Processing alignment {alignment.Name}. | _-*-_"
                        );
                        System.Windows.Forms.Application.DoEvents();

                        prdDbg($"Creating ProfileView: {alignment.Name}_PV");
                        Point3d insertionPoint = new Point3d(
                            selectedPoint.X,
                            selectedPoint.Y + (index - 1) * -120,
                            0
                        );
                        pvId = ProfileView.Create(
                            alignment.ObjectId,
                            insertionPoint,
                            $"{alignment.Name}_PV_temp",
                            profileViewBandSetStyleId,
                            profileViewStyleId
                        );
                        ProfileView pv = pvId.Go<ProfileView>(tx, OpenMode.ForWrite);
                        pv.Name = $"{alignment.Name}_PV";
                        index++;
                        #endregion
                    }
                    #endregion
                }
                catch (System.Exception e)
                {
                    tx.Abort();
                    prdDbg(e);
                    return;
                }

                tx.Commit();
            }
        }

        /// <command>CREATELERDATAPSS</command>
        /// <summary>
        /// Creates COGO points with LER data using property sets.
        /// The COGO points are projected onto longitudinal profiles to display utility data.
        /// </summary>
        /// <category>Longitudinal Profiles</category>
        [CommandMethod("CREATELERDATAPSS")]
        public void createlerdatapss()
        {
            var dro = DataReferencesOptions.Create();
            if (dro == null) return;
            DataManager dm = new(dro);
            using var surfaceDb = dm.Surface();
            using Transaction surfaceTx = surfaceDb.TransactionManager.StartTransaction();

            CivSurface? surface = surfaceDb
                .HashSetOfType<TinSurface>(surfaceTx)
                .FirstOrDefault();

            if (surface != null)
            {
                createlerdatapssmethod2(dro, surface);
            }
            else
            {
                prdDbg("Surface could not be loaded!");
            }

            surfaceTx.Abort();
        }

        public void createlerdatapssmethod2(
            DataReferencesOptions dro,
            CivSurface surface,
            List<Alignment>? allAlignments = null)
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database localDb = docCol.MdiActiveDocument.Database;
            Editor editor = docCol.MdiActiveDocument.Editor;
            Document doc = docCol.MdiActiveDocument;
            CivilDocument civilDoc = Autodesk
                .Civil
                .ApplicationServices
                .CivilApplication
                .ActiveDocument;

            PropertySetManager.UpdatePropertySetDefinition(
                localDb,
                PSetDefs.DefinedSets.DriCrossingData
            );

            DataManager dm = new(dro);

            using Database fjvDb = dm.Fremtid();
            using Transaction fjvTx = fjvDb.TransactionManager.StartTransaction();

            using Database alDb = dm.Alignments();
            using Transaction alTx = alDb.TransactionManager.StartTransaction();

            using Transaction tx = localDb.TransactionManager.StartTransaction();

            string projectName = dro.ProjectName;
            string etapeName = dro.EtapeName;

            bool german = ConfigurationManager.ActiveConfiguration?.StartsWith(
                "DE", StringComparison.OrdinalIgnoreCase) == true;

            #region Load LER data
            ILer3dManager lman = Ler3dManagerFactory.LoadLer3d(dm);
            #endregion

            try
            {
                //If allAlignments is not provided, load all alignments from the LOCAL database
                if (allAlignments == null)
                {
                    allAlignments = localDb.ListOfType<Alignment>(tx).OrderBy(x => x.Name).ToList();
                }

                //Get fjv entities for size array building
                var ents = fjvDb.GetFjvEntities(fjvTx);

                HashSet<ProfileView> pvSetExisting = localDb.HashSetOfType<ProfileView>(tx);

                #region Check or create propertysetdata to store crossing data
                PropertySetManager psmDriCrossingData = new PropertySetManager(
                    localDb,
                    PSetDefs.DefinedSets.DriCrossingData
                );
                PSetDefs.DriCrossingData dCDdef = new PSetDefs.DriCrossingData();

                PSetDefs.DriPipelineData ppld = new PSetDefs.DriPipelineData();
                PropertySetManager psmPpld = new PropertySetManager(
                    fjvDb,
                    ppld.SetName
                );
                #endregion

                #region Read Csv Data for Layers and Depth
                var krydsninger = Csv.Krydsninger;
                //Build the LerTypeResolution dictionary
                var lerTypeResolver = LerTypeResolverFactory.Create(krydsninger);
                var relocabilityService = RuleFactory.CreateDefaultService();

                var dybde = Csv.Dybde;
                #endregion

                #region Delete existing points
                //!!!!!Problem: How to determine that points for this alignmen not already created?
                //!!!!!So right now it works only on empty projects, so no deletion of points is needed

                //PointGroupCollection pgs = civilDoc.PointGroups;

                //for (int i = 0; i < pgs.Count; i++)
                //{
                //    PointGroup pg = tx.GetObject(pgs[i], OpenMode.ForRead) as PointGroup;
                //    if (allAlignments.Any(x => x.Name == pg.Name))
                //    {
                //        pg.CheckOrOpenForWrite();
                //        pg.Update();
                //        uint[] numbers = pg.GetPointNumbers();

                //        CogoPointCollection cpc = civilDoc.CogoPoints;

                //        for (int j = 0; j < numbers.Length; j++)
                //        {
                //            uint number = numbers[j];

                //            if (cpc.Contains(number))
                //            {
                //                cpc.Remove(number);
                //            }
                //        }

                //        StandardPointGroupQuery spgqEmpty = new StandardPointGroupQuery();
                //        spgqEmpty.IncludeNumbers = "";
                //        pg.SetQuery(spgqEmpty);

                //        pg.Update();
                //    }
                //}
                #endregion

                #region Name handling of point names
                //Used to keep track of point names
                HashSet<string> pNames = new HashSet<string>();
                CogoPointCollection cogoPoints = civilDoc.CogoPoints;
                pNames.UnionWith(cogoPoints.Select(x => x.Go<CogoPoint>(tx).PointName));
                #endregion

                #region CogoPoint style and label reference
                Oid cogoPointStyle = civilDoc.Styles.PointStyles["LER KRYDS"];
                #endregion

                int count = 1;
                foreach (Alignment al in allAlignments)
                {
                    #region Create ler data
                    #region Do not clone anymore, use property sets
                    Plane plane = new Plane();
                    HashSet<Entity> sourceEnts = lman.GetIntersectingEntities(al);
                    prdDbg($"Total intersecting pipes detected: {sourceEnts.Count}");
                    if (sourceEnts.Count == 0)
                        continue;
                    #endregion

                    #region Prepare variables
                    HashSet<CogoPoint> allNewlyCreatedPoints = new HashSet<CogoPoint>();
                    #endregion

                    #region Handle PointGroups
                    bool pointGroupAlreadyExists = civilDoc.PointGroups.Contains(al.Name);

                    PointGroup? currentPointGroup = null;

                    if (pointGroupAlreadyExists)
                    {
                        currentPointGroup = (PointGroup)
                            tx.GetObject(civilDoc.PointGroups[al.Name], OpenMode.ForWrite);
                    }
                    else
                    {
                        Oid pgId = civilDoc.PointGroups.Add(al.Name);
                        currentPointGroup = (PointGroup)pgId.GetObject(OpenMode.ForWrite);
                    }
                    #endregion

                    #region Build size array
                    IPipelineV2 pipeline = PipelineV2Factory.Create(
                        ents.Where(x =>
                            psmPpld.FilterPropetyString(
                                x, ppld.BelongsToAlignment, al.Name)), al);
                    IPipelineSizeArrayV2 sizeArray =
                        PipelineSizeArrayFactory.CreateSizeArray(pipeline);
                    #endregion

                    #region Create Points, assign elevation, layer and PS data
                    foreach (Entity ent in sourceEnts)
                    {
                        if (!(ent is Curve)) continue;

                        #region Read data parameters from csvs
                        //Read 'Type' value
                        string type = krydsninger.Type(ent.Layer) ?? "";
                        if (type.IsNoE())
                        { //Exit, if a layer is not defined in Krydsninger.csv
                            prdDbg(
                                $"Fejl: For lag {ent.Layer} mangler der enten "
                                    + $"selve definitionen eller 'Type'!"
                            );
                            lman.Dispose(true);
                            tx.Abort();
                            fjvTx.Abort();
                            alTx.Abort();
                            return;
                        }

                        //Read depth value for type
                        double depth = 0;
                        if (!type.IsNoE())
                        {
                            depth = dybde.GetDybdeDouble(type);
                        }

                        // Helper to strip -2D and -3D suffixes from layer names for LagLer lookup
                        static string StripSuffix(string? layerName)
                        {
                            if (string.IsNullOrEmpty(layerName)) return string.Empty;
                            if (layerName.EndsWith("-2D")) return layerName[..^3];
                            if (layerName.EndsWith("-3D")) return layerName[..^3];
                            return layerName;
                        }

                        //Read layer value for the object
                        string localPointLayerName = StripSuffix(ent.Layer);

                        //Read UtilityCategory for Relocability
                        LerType lerCat = lerTypeResolver.Resolve(ent.Layer);
                        #endregion

                        #region Populate description field
                        string descrFromKrydsninger = krydsninger.Description(ent.Layer) ?? "";

                        //Guard against empty descriptions
                        //All descriptions must contain some information
                        //If it does not, then abort the whole thing
                        //Do not allow to proceed
                        //Force the user to keep descriptions up to date
                        if (descrFromKrydsninger.IsNoE())
                        {
                            prdDbg(
                                $"Fejl: For lag {ent.Layer} mangler der en 'Description'!"
                                    + $"Fejl: Kan ikke fortsætte før dette er rettet i Krydsninger.csv"
                            );
                            lman.Dispose(true);
                            tx.Abort();
                            fjvTx.Abort();
                            alTx.Abort();
                            return;
                        }

                        string description = ProcessDescription(
                            ent,
                            descrFromKrydsninger,
                            krydsninger
                        );
                        #endregion

                        string h = lman.GetHandle(ent);
                        string entHandle = $"{projectName}:{etapeName}:{h}";

                        #region Create points
                        List<Point3d> p3dcol = new List<Point3d>();
                        al.IntersectWithValidation((Curve)ent, p3dcol);

                        foreach (Point3d p3d in p3dcol)
                        {
                            //Determine if the intersection point is within the polygon area
                            if (!lman.IsPointWithinPolygon(ent, p3d))
                                continue;

                            Oid pointId = cogoPoints.Add(p3d, true);
                            CogoPoint cogoPoint = pointId.Go<CogoPoint>(tx, OpenMode.ForWrite);

                            #region Assign elevation based on 3D conditions
                            double zElevation = 0;
                            //Implementing v2 labels with no elevations in point label
                            string kote = "";
                            if (type != "3D")
                            {

                                zElevation = surface.FindElevationAtXY(p3d.X, p3d.Y);

                                //Subtract the depth (if invalid it is zero, so no modification will occur)
                                zElevation -= depth;

                                cogoPoint.Elevation = zElevation;

                                description = AppendKoteUkendt(description);
                            }
                            else if (type == "3D")
                            {
                                Polyline3d pline3d = (Polyline3d)ent;
                                Point3d p3dInt = pline3d.GetClosestPointTo(
                                    p3d,
                                    new Vector3d(0.0, 0.0, 1.0),
                                    false
                                );

                                //Assume only one intersection
                                cogoPoint.Elevation = p3dInt.Z;

                                if (cogoPoint.Elevation == 0)
                                {
                                    editor.WriteMessage(
                                        $"\nFor type 3D entity {ent.Handle.ToString()}"
                                            + $" layer {ent.Layer},"
                                            + $" elevation is 0!"
                                    );
                                }
                                else
                                {
                                    if (german)
                                    {
                                        kote = $", Hö: {p3dInt.Z.ToString("#.00", danishCulture)}";
                                        description = description + kote;
                                    }
                                    else
                                    {
                                        kote = $"K: {p3dInt.Z.ToString("#.00", danishCulture)}, ";
                                        description = kote + description;
                                    }
                                }
                            }

                            string AppendKoteUkendt(string originalString)
                            {
                                if (string.IsNullOrEmpty(originalString))
                                    return originalString;

                                // ─── HORRIBLE QUICK HACK — untangle later ──────────────────────
                                // The "Kote Ukendt" marker is language-dependent, but there is no
                                // proper localization service yet. Derive the language straight from
                                // the active NSCMD configuration: anything starting with "DE" is
                                // German, everything else (DKv1 / DKv2) stays Danish.
                                bool german =
                                    ConfigurationManager.ActiveConfiguration?.StartsWith(
                                        "DE", StringComparison.OrdinalIgnoreCase) == true;

                                string appendText = german ? "Höhe unbekannt." : "Kote Ukendt.";

                                // For German drawings, any previously-written Danish marker must be
                                // converted in place rather than left next to the German one.
                                if (german && originalString.Contains("Kote Ukendt"))
                                    return originalString.Replace("Kote Ukendt", "Höhe unbekannt");
                                // ───────────────────────────────────────────────────────────────

                                if (originalString.EndsWith(appendText))
                                    return originalString;

                                return originalString[^1] switch
                                {
                                    char c when char.IsLetter(c) =>
                                        $"{originalString}, {appendText}",
                                    char c when char.IsDigit(c) =>
                                        $"{originalString}, {appendText}",
                                    '.' or ',' => $"{originalString} {appendText}",
                                    '!' or '?' =>
                                        $"{originalString} {char.ToUpper(appendText[0])}{appendText[1..]}",
                                    ':' or ';' =>
                                        $"{originalString} {char.ToLower(appendText[0])}{appendText[1..]}",
                                    char c when char.IsWhiteSpace(c) =>
                                        $"{originalString.TrimEnd()} {appendText}",
                                    _ => $"{originalString} {appendText}",
                                };
                            }
                            #endregion

                            //Set the layer
                            #region Layer handling
                            localDb.CheckOrCreateLayer(localPointLayerName);

                            cogoPoint.Layer = localPointLayerName;
                            #endregion

                            #region Point names, avoids duplicate names
                            string pointName = entHandle + "_" + count;

                            while (pNames.Contains(pointName))
                            {
                                count++;
                                pointName = entHandle + "_" + count;
                            }
                            pNames.Add(pointName);
                            cogoPoint.PointName = pointName;
                            cogoPoint.RawDescription = description;
                            cogoPoint.StyleId = cogoPointStyle;
                            #endregion

                            #region Populate DriCrossingData property set
                            //Fetch diameter definitions if any
                            string diaDef = krydsninger.Diameter(ent.Layer) ?? "";

                            int diameter = 0;
                            if (diaDef.IsNotNoE())
                            {
                                var parts = FindPropertySetParts(diaDef);
                                if (parts.propertyName != default && parts.setName != default)
                                {
                                    diameter = PropertySetManager.ReadNonDefinedPropertySetInt(
                                        ent,
                                        parts.setName,
                                        parts.propertyName
                                    );

                                    psmDriCrossingData.WritePropertyObject(
                                        cogoPoint,
                                        dCDdef.Diameter,
                                        diameter
                                    );
                                }
                            }

                            psmDriCrossingData.WritePropertyString(
                                cogoPoint,
                                dCDdef.Alignment,
                                al.Name
                            );
                            psmDriCrossingData.WritePropertyString(
                                cogoPoint,
                                dCDdef.SourceEntityHandle,
                                entHandle
                            );

                            //Determine if the utility is relocatable
                            var station = pipeline.GetStationAtPoint(p3d);
                            var size = sizeArray.GetSizeAtStation(station);
                            var fjvPipe = new FjvPipe(size.System, size.DN);
                            var lerKrydsning = new LerKrydsning(
                                lerCat.Type,
                                lerCat.Spatial,
                                diameter
                            );
                            bool isRelocatable = false;
                            isRelocatable = relocabilityService.IsRelocatable(
                                fjvPipe,
                                lerKrydsning
                            );
                            psmDriCrossingData.WritePropertyObject(
                                cogoPoint,
                                dCDdef.CanBeRelocated,
                                isRelocatable
                            );
                            #endregion

                            //Reference newly created cogoPoint to gathering collection
                            allNewlyCreatedPoints.Add(cogoPoint);
                        }

                        #endregion
                    }
                    #endregion

                    #region Build query for PointGroup
                    //Build query
                    StandardPointGroupQuery spgq = new StandardPointGroupQuery();
                    var newPointNumbers = allNewlyCreatedPoints.Select(x =>
                        x.PointNumber.ToString()
                    );

                    // Civil 3D parses IncludeNumbers using the Windows regional list separator
                    // (HKCU\Control Panel\International\sList); TextInfo.ListSeparator reads that.
                    // Fall back to the other common separator only if the deterministic pick is rejected.
                    string localeSeparator = System.Globalization.CultureInfo.CurrentCulture.TextInfo.ListSeparator;
                    string[] separators = new[] { localeSeparator, ";", "," }.Distinct().ToArray();

                    bool success = false;
                    for (int i = 0; i < separators.Length; i++)
                    {
                        if (success)
                            break;
                        string cur = separators[i];
                        string pointNumbersToInclude = string.Join(cur, newPointNumbers);

                        try
                        {
                            spgq.IncludeNumbers = pointNumbersToInclude;
                            currentPointGroup.SetQuery(spgq);
                            currentPointGroup.Update();
                            success = true;
                        }
                        catch (PointGroupQueryOperationFailedException)
                        {
                            prdDbg(
                                $"Failed to set query with separator \"{cur}\"!\n" +
                                $"Culture: {System.Globalization.CultureInfo.CurrentCulture.Name},\n" +
                                $"TextInfo.ListSeparator: \"{localeSeparator}\"\n");
                            //Civil 3D's parser rejected the syntax — try the next separator
                        }
                    }

                    if (!success)
                        throw new System.Exception(
                            $"Could not set query for PointGroup! " +
                            $"Culture: {System.Globalization.CultureInfo.CurrentCulture.Name}, " +
                            $"TextInfo.ListSeparator: \"{localeSeparator}\", " +
                            $"Tried separators: [{string.Join(", ", separators.Select(s => $"\"{s}\""))}], " +
                            $"Point count: {allNewlyCreatedPoints.Count}, " +
                            $"PointGroup: \"{currentPointGroup.Name}\".");
                    #endregion

                    #region Assign newly created points to projection on a profile view
                    #region Manage PVs
                    ObjectIdCollection pIds = al.GetProfileIds();
                    Profile pSurface = null;
                    foreach (Oid oid in pIds)
                    {
                        Profile pt = oid.Go<Profile>(tx);
                        if (pt.Name == $"{al.Name}_surface_P")
                            pSurface = pt;
                    }
                    if (pSurface == null)
                    {
                        prdDbg($"No profile named {al.Name}_surface_P found!");
                        lman.Dispose(true);
                        tx.Abort();
                        fjvTx.Abort();
                        alTx.Abort();
                        return;
                    }
                    else
                        editor.WriteMessage($"\nProfile {pSurface.Name} found!");

                    #region Find bottom profile
                    Profile bundProfile = null;
                    Profile midtProfile = null;
                    Profile topProfile = null;
                    Profile bottomProfile = null;
                    foreach (Oid oid in pIds)
                    {
                        Profile pt = oid.Go<Profile>(tx);
                        if (pt.Name.Contains("BUND"))
                            bundProfile = pt;
                        if (pt.Name.Contains("MIDT"))
                            midtProfile = pt;
                        if (pt.Name.Contains("TOP"))
                            topProfile = pt;
                    }
                    if (bundProfile == null && midtProfile == null && topProfile == null)
                    {
                        bottomProfile = pSurface;
                    }
                    else if (bundProfile != null)
                        bottomProfile = bundProfile;
                    else if (midtProfile != null)
                        bottomProfile = midtProfile;
                    else if (topProfile != null)
                        bottomProfile = topProfile;
                    #endregion

                    //Sorting is not verified!!!
                    //Must be sorted from start alignment to end
                    ObjectIdCollection pvIds = al.GetProfileViewIds();
                    List<ProfileView> pvs = new List<ProfileView>();
                    foreach (Oid pvId in pvIds)
                        pvs.Add(pvId.Go<ProfileView>(tx, OpenMode.ForWrite));
                    //ProfileView[] pvs = localDb.ListOfType<ProfileView>(tx).ToArray();

                    //Create StationPoints and assign PV number to them
                    HashSet<StationPoint> staPoints = new HashSet<StationPoint>(
                        allNewlyCreatedPoints.Count
                    );
                    foreach (CogoPoint cp in allNewlyCreatedPoints)
                    {
                        StationPoint sp;
                        try
                        {
                            sp = new StationPoint(cp, al);
                        }
                        catch (System.Exception)
                        {
                            continue;
                        }

                        int counter = 0;
                        foreach (ProfileView pv in pvs)
                        {
                            //Sorting of ProfileViews is not verified!!!
                            counter++;
                            if (sp.Station >= pv.StationStart && sp.Station <= pv.StationEnd)
                            {
                                sp.ProfileViewNumber = counter;
                                break;
                            }
                        }
                        staPoints.Add(sp);
                    }

                    for (int i = 0; i < pvs.Count; i++)
                    {
                        int idx = i + 1;
                        ProfileView pv = pvs[i];

                        #region Determine profile top and bottom elevations
                        //why this way? it seems there's no api method to determine the max/min elevations
                        //of profiles within a specific view, if you use ElevationMin/Max -> you get the GLOBAL values
                        double pvStStart = pv.StationStart;
                        double pvStEnd = pv.StationEnd;

                        int nrOfIntervals = (int)((pvStEnd - pvStStart) / 0.25);
                        double delta = (pvStEnd - pvStStart) / nrOfIntervals;
                        HashSet<double> topElevs = new HashSet<double>();
                        HashSet<double> minElevs = new HashSet<double>();

                        for (int j = 0; j < nrOfIntervals + 1; j++)
                        {
                            double topTestEl = 0;
                            try
                            {
                                topTestEl = pSurface.ElevationAt(pvStStart + delta * j);
                            }
                            catch (System.Exception)
                            {
                                editor.WriteMessage(
                                    $"\nTop profile at {pvStStart + delta * j} threw an exception! "
                                        + $"PV: {pv.StationStart}-{pv.StationEnd}."
                                );
                                continue;
                            }
                            topElevs.Add(topTestEl);
                            double bottomTestEl = 0;
                            try
                            {                                
                                bottomTestEl = bottomProfile.ElevationAt(pvStStart + delta * j);
                            }
                            catch (System.Exception)
                            {
                                editor.WriteMessage(
                                    $"\nBottom profile {bottomProfile.Name} at "
                                        + $"{pvStStart + delta * i} threw an exception! "
                                        + $"PV {pv.Name}: {pv.StationStart}-{pv.StationEnd}."
                                );
                                continue;
                            }
                            minElevs.Add(bottomTestEl);
                        }

                        double maxEl = topElevs.Max();
                        double profileMinEl = minElevs.Min();

                        var query = staPoints
                            .Where(x => x.ProfileViewNumber == idx)
                            .Select(x => x.CogoPoint.Elevation);
                        double pointsMinEl = default;
                        if (query.Count() > 0)
                        {
                            pointsMinEl = query.Min();
                        }

                        double minEl;
                        if (pointsMinEl == default)
                            minEl = profileMinEl;
                        else
                            minEl = profileMinEl > pointsMinEl ? pointsMinEl : profileMinEl;

                        prdDbg(
                            $"\nElevations of PV {pv.Name}> Max: {Math.Round(maxEl, 2)} | Min: {Math.Round(minEl, 2)}"
                        );
                        #endregion

                        //Set the elevations
                        pv.CheckOrOpenForWrite();
                        pv.ElevationRangeMode = ElevationRangeType.UserSpecified;
                        pv.ElevationMax = Math.Ceiling(maxEl);

                        if (german) pv.ElevationMin = Math.Floor(minEl);
                        else pv.ElevationMin = Math.Floor(minEl) - 2;

                        //Project the points

                        var selection = staPoints
                            .Where(x => x.ProfileViewNumber == idx)
                            .Select(x => x.CogoPoint.ObjectId)
                            .ToArray();

                        if (selection.Length == 0)
                            continue;

                        editor.SetImpliedSelection(selection);
                        prdDbg("");
                        // Arm UIA to dismiss the modal for this command invocation
                        using var projectionDialog = ModalDialogDismisser.ArmOkButtonDismisser();
                        editor.Command("._AeccProjectObjectsToProf", pv.ObjectId);
                    }
                    #endregion
                    #endregion
                    #endregion
                }
            }
            catch (System.Exception ex)
            {
                lman.Dispose(true);

                fjvTx.Abort();
                alTx.Abort();
                prdDbg(ex);
                return;
            }
            lman.Dispose(true);
            tx.Commit();
            fjvTx.Abort();
            alTx.Abort();
        }

        /// <command>DELETEALLCOGOPOINTS</command>
        /// <summary>
        /// Deletes all COGO points in the drawing.
        /// </summary>
        /// <category>Longitudinal Profiles</category>
        [CommandMethod("DELETEALLCOGOPOINTS")]
        public void deleteallcogopoints()
        {
            deleteallcogopointsmethod();
        }

        public void deleteallcogopointsmethod(Database? localDb = null)
        {
            DocumentCollection docCol = Application.DocumentManager;
            localDb ??= docCol.MdiActiveDocument.Database;
            var civilDoc = CivilDocument.GetCivilDocument(localDb);

            using (Transaction tx = localDb.TransactionManager.StartTransaction())
            {
                try
                {
                    var allpoints = localDb.HashSetOfType<CogoPoint>(tx);
                    foreach (var item in allpoints)
                    {
                        item.CheckOrOpenForWrite();
                        item.Erase(true);
                    }

                    //prdDbg(civilDoc.PointGroups.Count.ToString());

                    civilDoc.PointGroups.UpdateAllPointGroups();

                    foreach (var item in civilDoc.PointGroups)
                    {
                        //item.Go<PointGroup>(tx, OpenMode.ForWrite).Erase(true);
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

        /// <command>POPULATEPROFILES</command>
        /// <summary>
        /// Populates longitudinal profiles with LER data.
        /// Creates detailing blocks and symbols for LER data.
        /// </summary>
        /// <category>Longitudinal Profiles</category>
        [CommandMethod("POPULATEPROFILES")]
        public void populateprofiles()
        {
            var dro = DataReferencesOptions.Create();
            if (dro == null) return;
            populateprofilesmethod(dro);
        }

        public void populateprofilesmethod(DataReferencesOptions dro, HashSet<Oid> pvs = null)
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database localDb = docCol.MdiActiveDocument.Database;
            Editor editor = docCol.MdiActiveDocument.Editor;
            Document doc = docCol.MdiActiveDocument;
            CivilDocument civilDoc = Autodesk
                .Civil
                .ApplicationServices
                .CivilApplication
                .ActiveDocument;

            PropertySetManager.UpdatePropertySetDefinition(
                localDb,
                PSetDefs.DefinedSets.DriCrossingData
            );

            #region Create detailing blocks
            // Get all types that inherit from BlockBase using reflection
            var blockBaseTypes = Assembly
                .GetExecutingAssembly()
                .GetTypes()
                .Where(t => t.IsSubclassOf(typeof(BlockBase)) && !t.IsAbstract)
                .ToList();

            foreach (var type in blockBaseTypes)
            {
                if (Activator.CreateInstance(type) is BlockBase blockBaseInstance)
                {
                    using Transaction tx = localDb.TransactionManager.StartTransaction();
                    try
                    {
                        blockBaseInstance.HandleBlockDefinition(localDb);
                    }
                    catch (System.Exception ex)
                    {
                        prdDbg(ex);
                        tx.Abort();
                        return;
                    }
                    tx.Commit();
                }
            }
            #endregion

            var dm = new DataManager(dro);

            #region Get Ler data
            ILer3dManager lman = Ler3dManagerFactory.LoadLer3d(dm);
            #endregion

            using (Transaction tx = localDb.TransactionManager.StartTransaction())
            {
                try
                {
                    #region Read Csv Data for Layers
                    var krydsninger = Csv.Krydsninger;
                    #endregion

                    BlockTableRecord space = (BlockTableRecord)
                        tx.GetObject(localDb.CurrentSpaceId, OpenMode.ForWrite);
                    BlockTable bt = (BlockTable)
                        tx.GetObject(localDb.BlockTableId, OpenMode.ForRead);

                    #region Pss manager
                    PropertySetManager psm = new PropertySetManager(
                        localDb,
                        PSetDefs.DefinedSets.DriCrossingData
                    );

                    PSetDefs.DriCrossingData dcd = new PSetDefs.DriCrossingData();
                    #endregion

                    if (pvs == null)
                        pvs = localDb.HashSetIdsOfType<ProfileView>();

                    foreach (ProfileView pv in pvs.Select(x => x.Go<ProfileView>(tx)))
                    {
                        prdDbg($"Processing profile view: {pv.Name}");

                        #region Create a block for profile view detailing
                        //First, get the profile view

                        if (pv == null)
                        {
                            editor.WriteMessage($"\nNo profile view found in document!");
                            tx.Abort();
                            return;
                        }

                        bool styleExaggarated = false;
                        Oid originalStyleId = default;
                        #region Profile view styles
                        if (pv.StyleName != "PROFILE VIEW L TO R NO SCALE")
                        {
                            styleExaggarated = true;
                            originalStyleId = pv.StyleId;

                            Oid newStyleId = civilDoc.Styles.ProfileViewStyles[
                                "PROFILE VIEW L TO R NO SCALE"
                            ];
                            pv.CheckOrOpenForWrite();
                            pv.StyleId = newStyleId;
                        }
                        #endregion

                        #region Find zero point of profile view
                        //Find the zero-point of the profile view
                        pv.CheckOrOpenForWrite();
                        double x = 0.0;
                        double y = 0.0;
                        if (pv.ElevationRangeMode == ElevationRangeType.Automatic)
                        {
                            pv.ElevationRangeMode = ElevationRangeType.UserSpecified;
                            pv.FindXYAtStationAndElevation(
                                pv.StationStart,
                                pv.ElevationMin,
                                ref x,
                                ref y
                            );
                        }
                        else
                            pv.FindXYAtStationAndElevation(
                                pv.StationStart,
                                pv.ElevationMin,
                                ref x,
                                ref y
                            );
                        #endregion

                        #region Erase existing detailing block if it exists
                        if (bt.Has(pv.Name))
                        {
                            if (!EraseBlock(doc, pv.Name))
                            {
                                editor.WriteMessage($"\nFailed to erase block: {pv.Name}.");
                                return;
                            }
                        }
                        #endregion

                        BlockTableRecord detailingBlock = new BlockTableRecord();
                        detailingBlock.Name = pv.Name;
                        detailingBlock.Origin = new Point3d(x, y, 0);
                        bt.UpgradeOpen();
                        Oid bid = bt.Add(detailingBlock);
                        tx.AddNewlyCreatedDBObject(detailingBlock, true);

                        detailingBlock = (BlockTableRecord)tx.GetObject(bid, OpenMode.ForWrite);
                        #endregion

                        #region Process labels
                        LabelStyleCollection stc = civilDoc
                            .Styles
                            .LabelStyles
                            .ProjectionLabelStyles
                            .ProfileViewProjectionLabelStyles;

                        Oid prStId = stc["PROFILE PROJEKTION MGO"];

                        HashSet<Label> labels = localDb.HashSetOfType<Label>(tx);
                        Extents3d extentsPv = pv.GeometricExtents;

                        var pvLabels = labels.Where(l =>
                            extentsPv.IsPointInsideXY(l.LabelLocation)
                            && l is ProfileProjectionLabel
                        );
                        prdDbg($"Number of labels inside extents: {pvLabels.Count()}");

                        foreach (Label label in pvLabels)
                        {
                            label.CheckOrOpenForWrite();
                            label.StyleId = prStId;

                            Oid fId = label.FeatureId;
                            Entity fEnt = fId.Go<Entity>(tx);

                            var isRelocatable = psm.ReadPropertyBool(fEnt, dcd.CanBeRelocated);

                            var diaOriginal = psm.ReadPropertyInt(fEnt, dcd.Diameter);

                            double dia = Convert.ToDouble(diaOriginal) / 1000.0;

                            if (dia < 0)
                            {
                                prdDbg($"Diameter for entity {fEnt.Handle} is negative: {diaOriginal}! LER skal fikses!");
                                throw new System.Exception($"Diameter for entity {fEnt.Handle} is negative: {diaOriginal}");
                            }                                

                            if (dia == 0 || diaOriginal == 999)
                                dia = 0.11;

                            //Determine original layer
                            var originalEnt = lman.GetEntityByHandle(
                                psm.ReadPropertyString(fEnt, dcd.SourceEntityHandle)
                            );

                            string blockName = krydsninger.Block(originalEnt.Layer) ?? "";

                            if (blockName.IsNotNoE())
                            {
                                IProfileViewSymbol symbol =
                                    ProfileViewSymbolFactory.GetProfileViewSymbol(blockName);

                                symbol.CreateSymbol(
                                    bt,
                                    detailingBlock,
                                    label.LabelLocation,
                                    dia,
                                    fEnt.Layer,
                                    isRelocatable
                                );
                            }

                            label.CheckOrOpenForWrite();
                            label.Layer = fEnt.Layer;
                        }
                        #endregion

                        Oid brId = default;
                        using (var br = new BlockReference(new Point3d(x, y, 0), bt[pv.Name]))
                        {
                            brId = space.AppendEntity(br);
                            tx.AddNewlyCreatedDBObject(br, true);
                        }

                        if (styleExaggarated)
                        {
                            pv.CheckOrOpenForWrite();
                            pv.StyleId = originalStyleId;

                            var br = brId.Go<BlockReference>(tx, OpenMode.ForWrite);
                            br.ScaleFactors = new Scale3d(1, 2.5, 1);
                        }
                    }
                }
                catch (System.Exception ex)
                {
                    lman.Dispose(true);
                    tx.Abort();
                    prdDbg(ex);
                    return;
                }
                lman.Dispose(true);
                tx.Commit();
            }
        }

        /// <command>COLORIZEALLLERLAYERS</command>
        /// <summary>
        /// Colorizes all LER layers in the drawing.
        /// These are layers that are created for COGO points,
        /// not layers from Krydsninger.csv.
        /// </summary>
        /// <category>Longitudinal Profiles</category>
        [CommandMethod("COLORIZEALLLERLAYERS")]
        public void colorizealllerlayers()
        {
            colorizealllerlayersmethod();
        }

        /// <command>CREATEPROFILES</command>
        /// <summary>
        /// Creates draft pipe profiles for longitudinal profile views.
        /// </summary>
        /// <category>Longitudinal Profiles</category>
        [CommandMethod("CREATEPROFILES")]
        public void createprofiles()
        {
            createprofilesmethod();
        }

        public void createprofilesmethod(
            DataReferencesOptions dro = null,
            HashSet<Alignment> als = null
        )
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database localDb = docCol.MdiActiveDocument.Database;
            Editor editor = docCol.MdiActiveDocument.Editor;
            Document doc = docCol.MdiActiveDocument;
            CivilDocument civilDoc = Autodesk
                .Civil
                .ApplicationServices
                .CivilApplication
                .ActiveDocument;

            using (Transaction tx = localDb.TransactionManager.StartTransaction())
            {
                #region Open fremtidig db and get entities
                if (dro == null)
                    dro = DataReferencesOptions.Create();
                if (dro == null) return;

                var dm = new DataManager(dro);

                // open the xref database
                using Database fremDb = dm.Fremtid();
                using Transaction fremTx = fremDb.TransactionManager.StartTransaction();

                HashSet<Curve> allCurves = fremDb.GetFjvPipes(fremTx).Cast<Curve>().ToHashSet();
                HashSet<BlockReference> allBrs = fremDb.GetFjvBlocks(fremTx);

#if DEBUG
                prdDbg("FJV Blocks present:");
                prdDbg(
                    string.Join("\n", allBrs.Select(x => x.RealName()).Distinct().OrderBy(x => x))
                );
#endif
                #endregion

                //////////////////////////////////////
                string draftProfileLayerName = "0-FJV-PROFILE-DRAFT";
                //////////////////////////////////////

                try
                {
                    #region Create layer for draft profile
                    using (Transaction txLag = localDb.TransactionManager.StartTransaction())
                    {
                        LayerTable lt =
                            txLag.GetObject(localDb.LayerTableId, OpenMode.ForRead) as LayerTable;

                        if (!lt.Has(draftProfileLayerName))
                        {
                            LayerTableRecord ltr = new LayerTableRecord();
                            ltr.Name = draftProfileLayerName;
                            ltr.Color = Color.FromColorIndex(ColorMethod.ByAci, 40);
                            ltr.LineWeight = LineWeight.LineWeight030;
                            ltr.IsPlottable = false;

                            //Make layertable writable
                            lt.CheckOrOpenForWrite();

                            //Add the new layer to layer table
                            Oid ltId = lt.Add(ltr);
                            txLag.AddNewlyCreatedDBObject(ltr, true);
                        }
                        txLag.Commit();
                    }
                    #endregion

                    #region Common variables
                    BlockTableRecord modelSpace = localDb.GetModelspaceForWrite();
                    BlockTable bt =
                        tx.GetObject(localDb.BlockTableId, OpenMode.ForRead) as BlockTable;
                    Plane plane = new Plane(); //For intersecting
                    if (als == null)
                        als = localDb.HashSetOfType<Alignment>(tx);
                    #endregion

                    #region Initialize PS for Alignment
                    PropertySetManager psmPipeLineData = new PropertySetManager(
                        fremDb,
                        PSetDefs.DefinedSets.DriPipelineData
                    );
                    PSetDefs.DriPipelineData driPipelineData = new PSetDefs.DriPipelineData();
                    #endregion

                    foreach (Alignment al in als.OrderBy(x => x.Name))
                    {
                        prdDbg($"\nProcessing: {al.Name}...");
                        #region If exist get surface profile and profile view
                        ObjectIdCollection profileIds = al.GetProfileIds();
                        ObjectIdCollection profileViewIds = al.GetProfileViewIds();

                        ProfileView pv = null;
                        foreach (Oid oid in profileViewIds)
                        {
                            ProfileView pTemp = oid.Go<ProfileView>(tx);
                            if (pTemp.Name == $"{al.Name}_PV")
                                pv = pTemp;
                        }
                        if (pv == null)
                        {
                            prdDbg(
                                $"No profile view found for alignment: {al.Name}, skip to next."
                            );
                            continue;
                        }

                        #region Delete previous lines
                        //Delete previous blocks
                        var existingPlines = localDb
                            .HashSetOfType<Polyline>(tx, false)
                            .Where(x => x.Layer == draftProfileLayerName)
                            .ToHashSet();

                        var buffered = pv.GetBufferedXYGeometricExtents(5.0);

                        foreach (Entity ent in existingPlines)
                        {
                            if (!buffered.IsExtentsInsideXY(ent.GeometricExtents))
                                continue;

                            ent.CheckOrOpenForWrite();
                            ent.Erase(true);
                        }
                        #endregion

                        Profile surfaceProfile = null;
                        foreach (Oid oid in profileIds)
                        {
                            Profile pTemp = oid.Go<Profile>(tx);
                            if (pTemp.Name == $"{al.Name}_surface_P")
                                surfaceProfile = pTemp;
                        }
                        if (surfaceProfile == null)
                        {
                            prdDbg(
                                $"No surface profile found for alignment: {al.Name}, skip to next."
                            );
                            continue;
                        }
                        prdDbg(pv.Name);
                        prdDbg(surfaceProfile.Name);
                        #endregion

                        #region GetCurvesAndBRs from fremtidig
                        HashSet<Curve> curves = allCurves
                            .Where(x =>
                                psmPipeLineData.FilterPropetyString(
                                    x,
                                    driPipelineData.BelongsToAlignment,
                                    al.Name
                                )
                            )
                            .ToHashSet();

                        HashSet<BlockReference> brs = allBrs
                            .Where(x =>
                                psmPipeLineData.FilterPropetyString(
                                    x,
                                    driPipelineData.BelongsToAlignment,
                                    al.Name
                                )
                            )
                            .ToHashSet();
                        prdDbg($"Curves: {curves.Count}, Components: {brs.Count}");
                        if (curves.Count == 0 && brs.Count == 0)
                            throw new System.Exception(
                                $"Alignment {al.Name} har ikke Polylinjer eller Blokke tilføjet!"
                            );
                        #endregion

                        #region Variables and settings
                        Point3d pvOrigin = pv.Location;
                        double originX = pvOrigin.X;
                        double originY = pvOrigin.Y;

                        double pvStStart = pv.StationStart;
                        double pvStEnd = pv.StationEnd;
                        double pvElBottom = pv.ElevationMin;
                        double pvElTop = pv.ElevationMax;
                        double pvLength = pvStEnd - pvStStart;

                        //Settings
                        double weedAngle = 5; //In degrees
                        double weedAngleRad = weedAngle.ToRad();
                        double DouglasPeuckerTolerance = .05;

                        double stepLength = 0.1;
                        int nrOfSteps = (int)(pvLength / stepLength);
                        #endregion

                        #region Build size array
                        IPipelineV2 pipeline = PipelineV2Factory.Create(
                            curves.Cast<Entity>().Union(brs),
                            al
                        );
                        IPipelineSizeArrayV2 sizeArray = PipelineSizeArrayFactory.CreateSizeArray(
                            pipeline
                        );
                        prdDbg(sizeArray.ToString());
                        #endregion

                        #region Local method to sample profiles
                        //Local method to sample profiles
                        double SampleProfile(Profile profile, double station)
                        {
                            double sampledElevation = 0;
                            try
                            {
                                sampledElevation = profile.ElevationAt(station);
                            }
                            catch (System.Exception)
                            {
                                prdDbg(
                                    $"Station {station} threw an exception when placing size change blocks! Skipping..."
                                );
                                return 0;
                            }
                            return sampledElevation;
                        }
                        #endregion

                        #region Sample profile with cover
                        double startStation = 0;
                        double endStation = 0;
                        double curStation = 0;
                        for (int i = 0; i < sizeArray.Length; i++)
                        {
                            List<Point2d> allSteps = new List<Point2d>();
                            //Station management
                            endStation = sizeArray[i].EndStation;
                            double segmentLength = endStation - startStation;
                            nrOfSteps = (int)(segmentLength / stepLength);
                            //Cover depth management
                            int curDn = sizeArray[i].DN;
                            //double cover = curDn <= 65 ? 0.6 : 1.0; //CWO info
                            double cover = 0.6; //EDIT: 2024.08.22 iht. mail fra KEV HELA JJR CWO
                            double halfKappeOd = sizeArray[i].Kod / 2.0 / 1000.0;
                            prdDbg(
                                $"S: {startStation.ToString("0000.0")}, "
                                    + $"E: {endStation.ToString("0000.00")}, "
                                    + $"L: {segmentLength.ToString("0000.00")}, "
                                    + $"Steps: {nrOfSteps.ToString("D5")}"
                            );
                            //Sample elevation at each step and create points at current offset from surface
                            for (int j = 0; j < nrOfSteps + 1; j++) //+1 because first step is an "extra" step
                            {
                                curStation = startStation + stepLength * j;
                                double sampledSurfaceElevation = SampleProfile(
                                    surfaceProfile,
                                    curStation
                                );
                                allSteps.Add(
                                    new Point2d(
                                        originX + curStation,
                                        originY
                                            + (
                                                sampledSurfaceElevation
                                                - pvElBottom
                                                - cover
                                                - halfKappeOd
                                            )
                                    )
                                );
                            }
                            #region Apply Douglas Peucker reduction
                            List<Point2d> reducedSteps =
                                DouglasPeuckerReduction.DouglasPeuckerReductionMethod(
                                    allSteps,
                                    DouglasPeuckerTolerance
                                );
                            #endregion

                            #region Draw middle profile
                            Polyline draftProfile = new Polyline();
                            draftProfile.SetDatabaseDefaults();
                            draftProfile.Layer = draftProfileLayerName;
                            for (int j = 0; j < reducedSteps.Count; j++)
                            {
                                var curStep = reducedSteps[j];
                                draftProfile.AddVertexAt(j, curStep, 0, 0, 0);
                            }
                            draftProfile.Color = Color.FromColorIndex(ColorMethod.ByAci, 1);
                            modelSpace.AppendEntity(draftProfile);
                            tx.AddNewlyCreatedDBObject(draftProfile, true);
                            #endregion

                            #region Draw offset profiles
                            using (
                                DBObjectCollection col = draftProfile.GetOffsetCurves(halfKappeOd)
                            )
                            {
                                foreach (var ent in col)
                                {
                                    if (ent is Polyline poly)
                                    {
                                        poly.Color = Color.FromColorIndex(ColorMethod.ByLayer, 256);
                                        modelSpace.AppendEntity(poly);
                                        tx.AddNewlyCreatedDBObject(poly, true);
                                    }
                                }
                            }
                            using (
                                DBObjectCollection col = draftProfile.GetOffsetCurves(-halfKappeOd)
                            )
                            {
                                foreach (var ent in col)
                                {
                                    if (ent is Polyline poly)
                                    {
                                        poly.Color = Color.FromColorIndex(ColorMethod.ByLayer, 256);
                                        modelSpace.AppendEntity(poly);
                                        tx.AddNewlyCreatedDBObject(poly, true);
                                    }
                                }
                            }
                            #endregion

                            startStation = sizeArray[i].EndStation;
                        }
                        #endregion

                        #region Test Douglas Peucker reduction
                        ////Test Douglas Peucker reduction
                        //List<double> coverList = new List<double>();
                        //int factor = 10; //Using factor to get more sampling points
                        //for (int i = 0; i < (nrOfSteps + 1) * factor; i++) //+1 because first step is an "extra" step
                        //{
                        //    double sampledSurfaceElevation = 0;

                        //    double curStation = pvStStart + stepLength / factor * i;
                        //    try
                        //    {
                        //        sampledSurfaceElevation = surfaceProfile.ElevationAt(curStation);
                        //    }
                        //    catch (System.Exception)
                        //    {
                        //        //prdDbg($"\nStation {curStation} threw an exception! Skipping...");
                        //        continue;
                        //    }

                        //    //To find point perpendicularly beneath the surface point
                        //    //Use graphical method of intersection with a helper line
                        //    //Cannot find or think of a mathematical solution
                        //    //Create new line to intersect with the draft profile
                        //    Line intersectLine = new Line(
                        //        new Point3d(originX + curStation, originY + (sampledSurfaceElevation - pvElBottom), 0),
                        //        new Point3d(originX + curStation, originY + (sampledSurfaceElevation - pvElBottom) - 10, 0));

                        //    //Intersect and get the intersection point
                        //    Point3dCollection intersectionPoints = new Point3dCollection();

                        //    intersectLine.IntersectWith(draftProfile, 0, plane, intersectionPoints, new IntPtr(0), new IntPtr(0));
                        //    if (intersectionPoints.Count < 1) continue;

                        //    Point3d intersection = intersectionPoints[0];
                        //    coverList.Add(intersection.DistanceTo(
                        //        new Point3d(originX + curStation, originY + (sampledSurfaceElevation - pvElBottom), 0)));
                        //}

                        //prdDbg($"Max. cover: {(int)(coverList.Max() * 1000)} mm");
                        //prdDbg($"Min. cover: {(int)(coverList.Min() * 1000)} mm");
                        //prdDbg($"Average cover: {(int)((coverList.Sum() / coverList.Count) * 1000)} mm");
                        //prdDbg($"Percent values below cover req.: " +
                        //    $"{((coverList.Count(x => x < cover) / Convert.ToDouble(coverList.Count)) * 100.0).ToString("0.##")} %");
                        //#endregion

                        //#region Test Douglas Peucker reduction again
                        //////Test Douglas Peucker reduction
                        ////coverList = new List<double>();

                        ////for (int i = 0; i < (nrOfSteps + 1) * factor; i++) //+1 because first step is an "extra" step
                        ////{
                        ////    double sampledSurfaceElevation = 0;

                        ////    double curStation = pvStStart + stepLength / factor * i;
                        ////    try
                        ////    {
                        ////        sampledSurfaceElevation = surfaceProfile.ElevationAt(curStation);
                        ////    }
                        ////    catch (System.Exception)
                        ////    {
                        ////        //prdDbg($"\nStation {curStation} threw an exception! Skipping...");
                        ////        continue;
                        ////    }

                        ////    //To find point perpendicularly beneath the surface point
                        ////    //Use graphical method of intersection with a helper line
                        ////    //Cannot find or think of a mathematical solution
                        ////    //Create new line to intersect with the draft profile
                        ////    Line intersectLine = new Line(
                        ////        new Point3d(originX + curStation, originY + (sampledSurfaceElevation - pvElBottom), 0),
                        ////        new Point3d(originX + curStation, originY + (sampledSurfaceElevation - pvElBottom) - 10, 0));

                        ////    //Intersect and get the intersection point
                        ////    Point3dCollection intersectionPoints = new Point3dCollection();

                        ////    intersectLine.IntersectWith(draftProfile, 0, plane, intersectionPoints, new IntPtr(0), new IntPtr(0));
                        ////    if (intersectionPoints.Count < 1) continue;

                        ////    Point3d intersection = intersectionPoints[0];
                        ////    coverList.Add(intersection.DistanceTo(
                        ////        new Point3d(originX + curStation, originY + (sampledSurfaceElevation - pvElBottom), 0)));
                        ////}

                        ////prdDbg("After fitting polyline:");
                        ////prdDbg($"Max. cover: {(int)(coverList.Max() * 1000)} mm");
                        ////prdDbg($"Min. cover: {(int)(coverList.Min() * 1000)} mm");
                        ////prdDbg($"Average cover: {(int)((coverList.Sum() / coverList.Count) * 1000)} mm");
                        ////prdDbg($"Percent values below cover req.: " +
                        ////    $"{((coverList.Count(x => x < cover) / Convert.ToDouble(coverList.Count)) * 100.0).ToString("0.##")} %");
                        //#endregion

                        #endregion
                    }
                }
                catch (System.Exception ex)
                {
                    fremTx.Abort();
                    fremTx.Dispose();
                    fremDb.Dispose();
                    tx.Abort();
                    prdDbg(ex.ExceptionInfo());
                    prdDbg(ex);
                    return;
                }
                fremTx.Abort();
                fremTx.Dispose();
                fremDb.Dispose();
                tx.Commit();
            }
        }

        /// <command>CREATEDETAILINGPRELIMINARY</command>
        /// <summary>
        /// Creates detailing in profile views based on SURFACE profile.
        /// </summary>
        /// <category>Longitudinal Profiles</category>
        [CommandMethod("CREATEDETAILINGPRELIMINARY")]
        public void createdetailingpreliminary()
        {
            createdetailingpreliminarymethod();
        }

        public void createdetailingpreliminarymethod(
            DataReferencesOptions? dataReferencesOptions = default,
            Database? database = default,
            HashSet<Alignment>? alignments = default
        )
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database dB = database ?? docCol.MdiActiveDocument.Database;
            Editor editor = docCol.MdiActiveDocument.Editor;
            Document doc = docCol.MdiActiveDocument;
            CivilDocument civilDoc = Autodesk
                .Civil
                .ApplicationServices
                .CivilApplication
                .ActiveDocument;

            var dro = dataReferencesOptions ?? DataReferencesOptions.Create();
            if (dro == null) return;
            var dm = new DataManager(dro);

            var fjvComponents = Csv.FjvDynamicComponents;

            PropertySetManager.UpdatePropertySetDefinition(
                dB,
                PSetDefs.DefinedSets.DriSourceReference);

            using (Transaction tx = dB.TransactionManager.StartTransaction())
            {
                #region Open fremtidig db
                // open the xref database
                using Database fremDb = dm.Fremtid();
                using Transaction fremTx = fremDb.TransactionManager.StartTransaction();
                HashSet<Curve> allCurves = fremDb.GetFjvPipes(fremTx).Cast<Curve>().ToHashSet();
                HashSet<BlockReference> allBrs = fremDb.HashSetOfType<BlockReference>(fremTx);
                #endregion

                #region Initialize PS for Alignment adn detailing
                PropertySetManager psmPipeLineData = new PropertySetManager(
                    fremDb,
                    PSetDefs.DefinedSets.DriPipelineData
                );
                PSetDefs.DriPipelineData driPipelineData = new PSetDefs.DriPipelineData();

                PropertySetManager psmSourceReference = new PropertySetManager(
                    dB,
                    PSetDefs.DefinedSets.DriSourceReference
                );
                PSetDefs.DriSourceReference driSourceReference = new PSetDefs.DriSourceReference();
                #endregion

                //////////////////////////////////////
                string komponentBlockName = "DRISizeChangeAnno";
                string bueBlockName = "DRIPipeArcAnno";
                //////////////////////////////////////

                #region AlPls
                HashSet<Alignment> als = alignments ?? dB.HashSetOfType<Alignment>(tx);
                Dictionary<Alignment, Polyline> alDict =
                    als.ToDictionary(x => x, x => x.GetPolyline().Go<Polyline>(tx));
                #endregion

                try
                {
                    BlockTable bt = dB.BlockTableId.Go<BlockTable>(tx);

                    #region Import blocks if missing
                    if (!bt.Has(komponentBlockName) || !bt.Has(bueBlockName))
                    {
                        prdDbg("Some of the blocks for detailing are missing! Importing...");
                        Database blockDb = new Database(false, true);
                        blockDb.ReadDwgFile(
                            "X:\\AutoCAD DRI - 01 Civil 3D\\DynBlokke\\Symboler.dwg",
                            FileOpenMode.OpenForReadAndAllShare,
                            false,
                            null
                        );
                        Transaction blockTx = blockDb.TransactionManager.StartTransaction();

                        Oid sourceMsId = SymbolUtilityServices.GetBlockModelSpaceId(blockDb);
                        //Oid destDbMsId = SymbolUtilityServices.GetBlockModelSpaceId(localDb);
                        Oid destDbMsId = dB.BlockTableId;

                        BlockTable sourceBt =
                            blockDb.BlockTableId.Go<BlockTable>(blockTx);
                        ObjectIdCollection idsToClone = new ObjectIdCollection();
                        if (!bt.Has(komponentBlockName))
                            idsToClone.Add(sourceBt[komponentBlockName]);
                        if (!bt.Has(bueBlockName))
                            idsToClone.Add(sourceBt[bueBlockName]);

                        IdMapping mapping = new IdMapping();
                        blockDb.WblockCloneObjects(
                            idsToClone,
                            destDbMsId,
                            mapping,
                            DuplicateRecordCloning.Replace,
                            false
                        );
                        blockTx.Commit();
                        blockTx.Dispose();
                        blockDb.Dispose();
                    }
                    #endregion

                    foreach (Alignment al in als.OrderBy(x => x.Name))
                    {
                        prdDbg($"\nProcessing: {al.Name}...");
                        #region If exist get surface profile and profile view
                        ObjectIdCollection profileIds = al.GetProfileIds();
                        ObjectIdCollection profileViewIds = al.GetProfileViewIds();
                        ProfileViewCollection pvs = new ProfileViewCollection(profileViewIds);
                        //Polyline alPl = al.GetPolyline().Go<Polyline>(tx);

                        #region Fetch surface profile
                        Profile surfaceProfile = null;
                        foreach (Oid oid in profileIds)
                        {
                            Profile pTemp = oid.Go<Profile>(tx);
                            if (pTemp.Name == $"{al.Name}_surface_P")
                                surfaceProfile = pTemp;
                        }
                        if (surfaceProfile == null)
                        {
                            prdDbg(
                                $"No surface profile found for alignment: {al.Name}, skipping current alignment."
                            );
                            continue;
                        }
                        #endregion
                        #endregion

                        #region GetCurvesAndBRs from fremtidig
                        HashSet<Curve> curves = allCurves
                            .Where(x =>
                                psmPipeLineData.FilterPropetyString(
                                    x,
                                    driPipelineData.BelongsToAlignment,
                                    al.Name
                                )
                            )
                            .ToHashSet();

                        HashSet<BlockReference> brs = allBrs
                            .Where(x =>
                                psmPipeLineData.FilterPropetyString(
                                    x,
                                    driPipelineData.BelongsToAlignment,
                                    al.Name
                                ))
                                .Where(x =>
                                {
                                    var btr = x.BlockTableRecord.Go<BlockTableRecord>(fremTx);
                                    if (btr.IsFromExternalReference) return false;
                                    else return true;
                                })
                            .ToHashSet();

                        HashSet<BlockReference> afgreningsStudse = allBrs
                            .Where(x =>
                                psmPipeLineData.FilterPropetyString(
                                    x,
                                    driPipelineData.BranchesOffToAlignment,
                                    al.Name
                                )
                                && (
                                    x.RealName() == "AFGRSTUDS"
                                    || x.RealName() == "SH LIGE"
                                    || x.RealName() == "SH VINKLET"
                                    || x.RealName() == "STIKAFGRENING"
                                )
                            )
                            .ToHashSet();

                        //Tilføj afgreningsstudse til blokke
                        brs.UnionWith(afgreningsStudse);

                        prdDbg($"Curves: {curves.Count}, Components: {brs.Count}");
                        #endregion

                        Polyline alPl = alDict[al];

                        IPipelineV2 pipeline = PipelineV2Factory.Create(
                            curves.Cast<Entity>().Union(brs),
                            al
                        );
                        IPipelineSizeArrayV2 sizeArray = PipelineSizeArrayFactory.CreateSizeArray(
                            pipeline
                        );
                        prdDbg(sizeArray.ToString());

                        var pipeArcPairs = FindHorizontalPipeArcPairs(al, alPl, curves, pvs.Count);
                        var buerorPairs = BuerorDetailingPairs.Read(al, brs, fremTx, pvs.Count);
                        foreach (ProfileView pv in pvs)
                        {
                            prdDbg($"Processing PV {pv.Name}.");

                            #region Delete previous blocks
                            //Delete previous blocks
                            deletedetailingmethod(dB, pv);
                            #endregion

                            #region Variables and settings
                            Point3d pvOrigin = pv.Location;
                            double originX = pvOrigin.X;
                            double originY = pvOrigin.Y;

                            double pvStStart = pv.StationStart;
                            double pvStEnd = pv.StationEnd;
                            double pvElBottom = pv.ElevationMin;
                            double pvElTop = pv.ElevationMax;
                            double pvLength = pvStEnd - pvStStart;
                            #endregion

                            #region Determine what sizes appear in current PV
                            var pvSizeArray = sizeArray.GetPartialSizeArrayForPV(pv);
                            prdDbg(pvSizeArray.ToString());
                            #endregion

                            #region Prepare exaggeration handling
                            ProfileViewStyle profileViewStyle =
                                pv.StyleId.Go<ProfileViewStyle>(tx);
                            #endregion

                            double curStationBL = 0;
                            double sampledMidtElevation = 0;
                            double curX = 0,
                                curY = 0;

                            #region Place size change blocks
                            for (int i = 0; i < pvSizeArray.Length; i++)
                            { //Although look ahead is used, normal iteration is required
                                //Or cases where sizearray is only 1 size will not run at all
                                //In more general case the last iteration must be aborted
                                if (pvSizeArray.Length != 1 && i != pvSizeArray.Length - 1)
                                {
                                    //General case
                                    curStationBL = pvSizeArray[i].EndStation;
                                    sampledMidtElevation = SampleProfile(
                                        surfaceProfile,
                                        curStationBL
                                    );
                                    curX = originX + pvSizeArray[i].EndStation - pvStStart;
                                    curY =
                                        originY
                                        + (sampledMidtElevation - pvElBottom)
                                            * profileViewStyle.GraphStyle.VerticalExaggeration;
                                    double deltaY =
                                        (sampledMidtElevation - pvElBottom)
                                        * profileViewStyle.GraphStyle.VerticalExaggeration;
                                    //prdDbg($"{originY} + ({sampledMidtElevation} - {pvElBottom}) * " +
                                    //    $"{profileViewStyle.GraphStyle.VerticalExaggeration} = {deltaY}");
                                    BlockReference brInt = dB.CreateBlockWithAttributes(
                                        komponentBlockName,
                                        new Point3d(curX, curY, 0)
                                    );
                                    brInt.SetAttributeStringValue(
                                        "LEFTSIZE",
                                        $"{pvSizeArray[i].SizePrefix} {pvSizeArray[i].DN}"
                                    );
                                    brInt.SetAttributeStringValue(
                                        "RIGHTSIZE",
                                        $"{pvSizeArray[i + 1].SizePrefix} {pvSizeArray[i + 1].DN}"
                                    );

                                    psmSourceReference.WritePropertyObject(
                                        brInt,
                                        driSourceReference.AlignmentStation,
                                        curStationBL
                                    );
                                }
                                //Special cases
                                if (i == 0)
                                { //First iteration
                                    curStationBL = pvStStart;
                                    sampledMidtElevation = SampleProfile(
                                        surfaceProfile,
                                        curStationBL
                                    );
                                    curX = originX;
                                    curY =
                                        originY
                                        + (sampledMidtElevation - pvElBottom)
                                            * profileViewStyle.GraphStyle.VerticalExaggeration;
                                    BlockReference brAt0 = dB.CreateBlockWithAttributes(
                                        komponentBlockName,
                                        new Point3d(curX, curY, 0)
                                    );
                                    brAt0.SetAttributeStringValue("LEFTSIZE", "");
                                    brAt0.SetAttributeStringValue(
                                        "RIGHTSIZE",
                                        $"{pvSizeArray[0].SizePrefix} {pvSizeArray[0].DN}"
                                    );

                                    psmSourceReference.WritePropertyObject(
                                        brAt0,
                                        driSourceReference.AlignmentStation,
                                        curStationBL
                                    );

                                    if (pvSizeArray.Length == 1)
                                    { //If only one size in the array also place block at end
                                        curStationBL = pvStEnd;
                                        sampledMidtElevation = SampleProfile(
                                            surfaceProfile,
                                            curStationBL - .1
                                        );
                                        curX = originX + curStationBL - pvStStart;
                                        curY =
                                            originY
                                            + (sampledMidtElevation - pvElBottom)
                                                * profileViewStyle.GraphStyle.VerticalExaggeration;
                                        BlockReference brAtEnd = dB.CreateBlockWithAttributes(
                                            komponentBlockName,
                                            new Point3d(curX, curY, 0)
                                        );
                                        brAtEnd.SetAttributeStringValue(
                                            "LEFTSIZE",
                                            $"{pvSizeArray[0].SizePrefix} {pvSizeArray[0].DN}"
                                        );
                                        brAtEnd.SetAttributeStringValue("RIGHTSIZE", "");

                                        psmSourceReference.WritePropertyObject(
                                            brAtEnd,
                                            driSourceReference.AlignmentStation,
                                            curStationBL
                                        );
                                    }
                                }
                                if (i == pvSizeArray.Length - 2)
                                { //End of the iteration
                                    curStationBL = pvStEnd;
                                    sampledMidtElevation = SampleProfile(
                                        surfaceProfile,
                                        curStationBL - .1
                                    );
                                    curX = originX + curStationBL - pvStStart;
                                    curY =
                                        originY
                                        + (sampledMidtElevation - pvElBottom)
                                            * profileViewStyle.GraphStyle.VerticalExaggeration;
                                    BlockReference brAtEnd = dB.CreateBlockWithAttributes(
                                        komponentBlockName,
                                        new Point3d(curX, curY, 0)
                                    );
                                    brAtEnd.SetAttributeStringValue(
                                        "LEFTSIZE",
                                        $"{pvSizeArray[i + 1].SizePrefix} {pvSizeArray[i + 1].DN}"
                                    );
                                    brAtEnd.SetAttributeStringValue("RIGHTSIZE", "");

                                    psmSourceReference.WritePropertyObject(
                                        brAtEnd,
                                        driSourceReference.AlignmentStation,
                                        curStationBL
                                    );
                                }
                            }
                            #endregion

                            #region Local method to sample profiles
                            //Local method to sample profiles
                            double SampleProfile(Profile profile, double station)
                            {
                                double sampledElevation = 0;
                                try
                                {
                                    sampledElevation = profile.ElevationAt(station);
                                }
                                catch (System.Exception)
                                {
                                    prdDbg(
                                        $"Station {station} threw an exception when placing size change blocks! Skipping..."
                                    );
                                    return 0;
                                }
                                return sampledElevation;
                            }
                            #endregion

                            #region Place component and buerør blocks (OOP orchestrator)
                            {
                                var detailingContext = new BlockDetailingContext(
                                    dB,
                                    fremTx,
                                    al,
                                    alPl,
                                    surfaceProfile,
                                    profileViewStyle,
                                    originX,
                                    originY,
                                    pvStStart,
                                    pvStEnd,
                                    pvElBottom,
                                    komponentBlockName,
                                    bueBlockName,
                                    fjvComponents,
                                    psmPipeLineData,
                                    driPipelineData,
                                    psmSourceReference,
                                    driSourceReference,
                                    (double st) => SampleProfile(surfaceProfile, st),
                                    true
                                ) { BuerorPairs = buerorPairs };

                                foreach (var br in brs)
                                {
                                    PipelineElementType type = br.GetPipelineType();
                                    var detailer = BlockDetailerFactory.Resolve(type);
                                    if (detailer == null) continue;
                                    detailer.Detail(br, detailingContext, type);
                                }
                            }
                            #endregion

                            #region Find curves and annotate
                            foreach (Curve curve in curves)
                            {
                                if (curve is Polyline pline)
                                {
                                    //Detect arcs and determine if it is a buerør or not
                                    for (int i = 0; i < pline.NumberOfVertices; i++)
                                    {
                                        var segment = pline.GetSegmentType(i);

                                        if (segment != SegmentType.Arc)
                                            continue;

                                        double bulge = pline.GetBulgeAt(i);

                                        var arcKey = (pline.ObjectId, i);
                                        if (pipeArcPairs.Suppressed.Contains(arcKey))
                                            continue;
                                        bool hasSharedLabel = pipeArcPairs.SharedLabels.TryGetValue(arcKey, out var sharedLabel);

                                        // Project the arc midpoint and endpoints to alignment stations.
                                        CircularArc2d arcSegment2dAt;
                                        try
                                        {
                                            arcSegment2dAt = pline.GetArcSegment2dAt(i);
                                        }
                                        catch (System.Exception)
                                        {
                                            prdDbg(
                                                $"Pline {pline.Handle} threw when accessing arc segment at {i}!"
                                            );
                                            prdDbg(
                                                "Én af grundene kunne være, at ikke er alle plinjer blevet vendt om med strømmen."
                                            );
                                            throw;
                                        }

                                        Point2d samplePoint;
                                        using (arcSegment2dAt)
                                        {
                                            samplePoint = ((Curve2d)arcSegment2dAt).GetSamplePoints(11)[5];
                                        }
                                        Point3d location = alPl.GetClosestPointTo(
                                            new Point3d(samplePoint.X, samplePoint.Y, 0),
                                            false
                                        );
                                        double centreStation = 0;
                                        double centreOffset = 0;
                                        al.StationOffset(
                                            location.X,
                                            location.Y,
                                            ref centreStation,
                                            ref centreOffset
                                        );

                                        //Calculate radius
                                        double u = pline
                                            .GetPoint2dAt(i)
                                            .GetDistanceTo(pline.GetPoint2dAt(i + 1));
                                        double radius =
                                            u * ((1 + bulge.Pow(2)) / (4 * Math.Abs(bulge)));
                                        double minRadius =
                                            GetPipeMinElasticRadiusHorizontalCharacteristic(pline);

                                        TypeOfSegment tos;
                                        if (radius < minRadius)
                                            tos = TypeOfSegment.CurvedPipe;
                                        else
                                            tos = TypeOfSegment.ElasticArc;

                                        //Acquire start and end stations
                                        location = alPl.GetClosestPointTo(
                                            pline.GetPoint3dAt(i),
                                            false
                                        );
                                        double curveStartStation = 0;
                                        double offset = 0;
                                        try
                                        {
                                            al.StationOffset(
                                                location.X,
                                                location.Y,
                                                ref curveStartStation,
                                                ref offset
                                            );
                                        }
                                        catch (System.Exception)
                                        {
                                            prdDbg("Alignment: " + al.Name);
                                            prdDbg(
                                                $"Pline {pline.Handle} threw when finding START point station!"
                                            );
                                            prdDbg($"Point: {location}");
                                            throw;
                                        }

                                        location = alPl.GetClosestPointTo(
                                            pline.GetPoint3dAt(i + 1),
                                            false
                                        );
                                        double curveEndStation = 0;
                                        try
                                        {
                                            al.StationOffset(
                                                location.X,
                                                location.Y,
                                                ref curveEndStation,
                                                ref offset
                                            );
                                        }
                                        catch (System.Exception)
                                        {
                                            prdDbg("Alignment: " + al.Name);
                                            prdDbg(
                                                $"Pline {pline.Handle} threw when finding END point station!"
                                            );
                                            prdDbg($"Point: {location}");
                                            throw;
                                        }
                                        var span = hasSharedLabel ? sharedLabel.Span
                                            : BendAnnotationSpan.FromEndpoints(curveStartStation, curveEndStation, centreStation);
                                        var part = span.ClipTo(pvStStart, pvStEnd);
                                        if (!part.IsVisible)
                                            continue;
                                        if (hasSharedLabel)
                                            radius = sharedLabel.Radius;

                                        sampledMidtElevation = SampleProfile(
                                            surfaceProfile,
                                            part.Station
                                        );
                                        curX = originX + part.Station - pvStStart;
                                        curY =
                                            originY
                                            + (sampledMidtElevation - pvElBottom)
                                                * profileViewStyle.GraphStyle.VerticalExaggeration;
                                        Point3d curvePt = new Point3d(curX, curY, 0);
                                        BlockReference brCurve = dB.CreateBlockWithAttributes(
                                            bueBlockName,
                                            curvePt
                                        );

                                        using var dbrpc =
                                            brCurve.DynamicBlockReferencePropertyCollection;
                                        foreach (DynamicBlockReferenceProperty dbrp in dbrpc)
                                        {
                                            if (dbrp.PropertyName == "Length")
                                            {
                                                dbrp.Value = part.Length;
                                                break;
                                            }
                                        }

                                        //Set length text
                                        brCurve.SetAttributeStringValue(
                                            "LGD",
                                            part.Length.ToString("0.0") + " m"
                                        );

                                        switch (tos)
                                        {
                                            case TypeOfSegment.ElasticArc:
                                                brCurve.SetAttributeStringValue(
                                                    "TEXT",
                                                    $"Elastisk bue {radius.ToString("0.0")} m"
                                                );
                                                break;
                                            case TypeOfSegment.CurvedPipe:
                                                brCurve.SetAttributeStringValue(
                                                    "TEXT",
                                                    $"Buerør {radius.ToString("0.0")} m"
                                                );
                                                break;
                                            default:
                                                break;
                                        }
                                    }
                                }
                            }
                            #endregion
                        }
                    }
                }
                catch (System.Exception ex)
                {
                    foreach (var x in alDict.Values)
                    {
                        x.UpgradeOpen();
                        x.Erase(true);
                    }

                    fremTx.Abort();
                    fremTx.Dispose();
                    fremDb.Dispose();
                    tx.Abort();
                    prdDbg(ex.ExceptionInfo());
                    prdDbg(ex);
                    return;
                }
                foreach (var x in alDict.Values)
                {
                    x.UpgradeOpen();
                    x.Erase(true);
                }

                fremTx.Abort();
                fremTx.Dispose();
                fremDb.Dispose();
                tx.Commit();
            }
        }

        /// <command>CREATEDETAILING</command>
        /// <summary>
        /// Creates detailing in profile views based on MIDT profile.
        /// </summary>
        /// <category>Longitudinal Profiles</category>
        [CommandMethod("CREATEDETAILING")]
        public void createdetailing()
        {
            createdetailingmethod();
        }

        public void createdetailingmethod(
            DataReferencesOptions? dataReferencesOptions = default,
            Database? database = default
        )
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database dB = database ?? docCol.MdiActiveDocument.Database;
            Editor ed = docCol.MdiActiveDocument.Editor;

            Dictionary<Alignment, Polyline> alPlDict = new();

            using (Transaction tx = dB.TransactionManager.StartTransaction())
            {
                #region Open fremtidig db
                var dro = dataReferencesOptions ?? DataReferencesOptions.Create();
                if (dro == null) return;
                var dm = new DataManager(dro);

                // open the xref database
                using Database fremDb = dm.Fremtid();
                using Transaction fremTx = fremDb.TransactionManager.StartTransaction();
                HashSet<Curve> allCurves = fremDb.GetFjvPipes(fremTx).Cast<Curve>().ToHashSet();
                HashSet<BlockReference> allBrs = fremDb.HashSetOfType<BlockReference>(fremTx);
                #endregion

                #region Read CSV
                var fk = Csv.FjvDynamicComponents;
                #endregion

                //////////////////////////////////////
                string komponentBlockName = "DRISizeChangeAnno";
                string bueBlockName = "DRIPipeArcAnno";
                string weldBlockName = "DRIWeldAnno";
                string weldNumberBlockName = "DRIWeldAnnoText";
                //////////////////////////////////////

                

                try
                {
                    #region Common variables
                    BlockTable bt = tx.GetObject(dB.BlockTableId, OpenMode.ForRead) as BlockTable;
                    HashSet<Alignment> als = dB.HashSetOfType<Alignment>(tx);
                    alPlDict = als.ToDictionary(x => x, y => y.GetPolyline().Go<Polyline>(tx));
                    #endregion

                    #region Initialize PS for source object reference
                    PropertySetManager psmSource = new PropertySetManager(
                        dB,
                        PSetDefs.DefinedSets.DriSourceReference
                    );
                    PSetDefs.DriSourceReference driSourceReference =
                        new PSetDefs.DriSourceReference();
                    #endregion

                    #region Initialize PS for Alignment
                    PropertySetManager psmPipeLineData = new PropertySetManager(
                        fremDb,
                        PSetDefs.DefinedSets.DriPipelineData
                    );
                    PSetDefs.DriPipelineData driPipelineData = new PSetDefs.DriPipelineData();
                    #endregion

                    #region Import blocks if missing
                    if (
                        !bt.Has(komponentBlockName)
                        || !bt.Has(bueBlockName)
                        || !bt.Has(weldBlockName)
                        || !bt.Has(weldNumberBlockName)
                    )
                    {
                        prdDbg("Some of the blocks for detailing are missing! Importing...");
                        Database blockDb = new Database(false, true);
                        blockDb.ReadDwgFile(
                            "X:\\AutoCAD DRI - 01 Civil 3D\\DynBlokke\\Symboler.dwg",
                            FileOpenMode.OpenForReadAndAllShare,
                            false,
                            null
                        );
                        Transaction blockTx = blockDb.TransactionManager.StartTransaction();

                        Oid sourceMsId = SymbolUtilityServices.GetBlockModelSpaceId(blockDb);
                        //Oid destDbMsId = SymbolUtilityServices.GetBlockModelSpaceId(localDb);
                        Oid destDbMsId = dB.BlockTableId;

                        BlockTable sourceBt =
                            blockTx.GetObject(blockDb.BlockTableId, OpenMode.ForRead) as BlockTable;
                        ObjectIdCollection idsToClone = new ObjectIdCollection();
                        if (!bt.Has(komponentBlockName))
                            idsToClone.Add(sourceBt[komponentBlockName]);
                        if (!bt.Has(bueBlockName))
                            idsToClone.Add(sourceBt[bueBlockName]);
                        if (!bt.Has(weldBlockName))
                            idsToClone.Add(sourceBt[weldBlockName]);
                        if (!bt.Has(weldNumberBlockName))
                            idsToClone.Add(sourceBt[weldNumberBlockName]);

                        IdMapping mapping = new IdMapping();
                        blockDb.WblockCloneObjects(
                            idsToClone,
                            destDbMsId,
                            mapping,
                            DuplicateRecordCloning.Replace,
                            false
                        );
                        blockTx.Commit();
                        blockTx.Dispose();
                        blockDb.Dispose();
                    }
                    #endregion

                    #region Delete previous blocks
                    deletedetailingmethod(dB);
                    #endregion

                    foreach (Alignment al in als.OrderBy(x => x.Name))
                    {
                        prdDbg($"\nProcessing: {al.Name}...");

                        //Polyline alPline = al.GetPolyline().Go<Polyline>(tx);

                        #region If exist get surface profile and profile view
                        ObjectIdCollection profileIds = al.GetProfileIds();
                        ObjectIdCollection profileViewIds = al.GetProfileViewIds();
                        ProfileViewCollection pvs = new ProfileViewCollection(profileViewIds);

                        #region Fetch surface profile
                        Profile surfaceProfile = null;
                        foreach (Oid oid in profileIds)
                        {
                            Profile pTemp = oid.Go<Profile>(tx);
                            if (pTemp.Name == $"{al.Name}_surface_P")
                                surfaceProfile = pTemp;
                        }
                        if (surfaceProfile == null)
                        {
                            prdDbg(
                                $"No surface profile found for alignment: {al.Name}, skipping current alignment."
                            );
                            continue;
                        }
                        #endregion
                        #region Fetch midt profile
                        Profile midtProfile = null;
                        foreach (Oid oid in profileIds)
                        {
                            Profile pTemp = oid.Go<Profile>(tx);
                            if (pTemp.Name.Contains("MIDT"))
                                midtProfile = pTemp;
                        }
                        if (midtProfile == null)
                        {
                            prdDbg(
                                $"No midt profile found for alignment: {al.Name}, skipping current alignment."
                            );
                            continue;
                        }
                        #endregion
                        #endregion

                        #region GetCurvesAndBRs from fremtidig
                        HashSet<Curve> curves = allCurves
                            .Where(x =>
                                psmPipeLineData.FilterPropetyString(
                                    x,
                                    driPipelineData.BelongsToAlignment,
                                    al.Name
                                )
                            )
                            .ToHashSet();

                        HashSet<BlockReference> brs = allBrs
                            .Where(x =>
                                psmPipeLineData.FilterPropetyString(
                                    x,
                                    driPipelineData.BelongsToAlignment,
                                    al.Name
                                )
                            )
                            .ToHashSet();

                        HashSet<BlockReference> afgreningsStudse = allBrs
                            .Where(x =>
                                psmPipeLineData.FilterPropetyString(
                                    x,
                                    driPipelineData.BranchesOffToAlignment,
                                    al.Name
                                )
                                && (
                                    x.RealName() == "AFGRSTUDS"
                                    || x.RealName() == "SH LIGE"
                                    || x.RealName() == "SH VINKLET"
                                    || x.RealName() == "STIKAFGRENING"
                                )
                            )
                            .ToHashSet();

                        //Tilføj afgreningsstudse til blokke
                        brs.UnionWith(afgreningsStudse);

                        prdDbg($"Curves: {curves.Count}, Components: {brs.Count}");
                        #endregion

                        #region Size array
                        IPipelineV2 pipeline = PipelineV2Factory.Create(
                            curves.Cast<Entity>().Union(brs),
                            al
                        );
                        IPipelineSizeArrayV2 sizeArray = PipelineSizeArrayFactory.CreateSizeArray(
                            pipeline
                        );
                        prdDbg(sizeArray.ToString());
                        #endregion

                        var pipeArcPairs = FindHorizontalPipeArcPairs(al, alPlDict[al], curves, pvs.Count);
                        var buerorPairs = BuerorDetailingPairs.Read(al, brs, fremTx, pvs.Count);

                        #region Explode midt profile for later sampling
                        DBObjectCollection objs = new DBObjectCollection();
                        //First explode
                        midtProfile.Explode(objs);
                        //Explodes to 1 block
                        prdDbg($"Profile exploded to number of items: {objs.Count}.");
                        Entity firstExplode = (Entity)objs[0];

                        //Second explode
                        objs = new DBObjectCollection();
                        firstExplode.Explode(objs);
                        prdDbg($"Subsequent object exploded to number of items: {objs.Count}.");

                        HashSet<Line> lines = new HashSet<Line>();
                        foreach (DBObject obj in objs)
                            lines.Add((Line)obj);

                        Extents3d extentsPv = default;
                        var isInsideQuery = lines.Where(line =>
                            extentsPv.IsPointInsideXY(line.StartPoint)
                            && extentsPv.IsPointInsideXY(line.EndPoint)
                        );

                        HashSet<Polyline> polylinesToGetDerivative = new HashSet<Polyline>();

                        //Join the resulting lines
                        foreach (ProfileView pv in pvs)
                        {
                            Extents3d te = pv.GeometricExtents;
                            extentsPv = new Extents3d(
                                new Point3d(te.MinPoint.X - 1, te.MinPoint.Y - 1, 0),
                                new Point3d(te.MaxPoint.X + 1, te.MaxPoint.Y + 1, 0)
                            );

                            var linesInside = isInsideQuery.ToList();

                            Line seedLine = linesInside[0];
                            linesInside.RemoveAt(0);

                            Polyline pline = new Polyline();
                            pline.AddVertexAt(
                                0,
                                new Point2d(seedLine.StartPoint.X, seedLine.StartPoint.Y),
                                0,
                                0,
                                0
                            );
                            pline.AddVertexAt(
                                1,
                                new Point2d(seedLine.EndPoint.X, seedLine.EndPoint.Y),
                                0,
                                0,
                                0
                            );

                            try
                            {
                                if (linesInside.Count != 0)
                                    pline.JoinEntities(linesInside.Cast<Entity>().ToArray());
                            }
                            catch (System.Exception)
                            {
                                prdDbg($"Midt i {pv.Name} could not be joined!");
                                throw;
                            }
                            polylinesToGetDerivative.Add(pline);

                            //pline.AddEntityToDbModelSpace(localDb);
                        }

                        #endregion

                        foreach (ProfileView pv in pvs)
                        {
                            prdDbg($"Processing PV {pv.Name}.");

                            //Collection to hold component symbol blocks for overlap analysis
                            List<BlockReference> allNewBrs = new List<BlockReference>();

                            #region Variables and settings
                            Point3d pvOrigin = pv.Location;
                            double originX = pvOrigin.X;
                            double originY = pvOrigin.Y;

                            double pvStStart = pv.StationStart;
                            double pvStEnd = pv.StationEnd;
                            //This is needed because polyline gives slightly deviating
                            //Station values at start and ends
                            double extension = 0.01;
                            double extendedPvStStart = pvStStart - extension;
                            double extendedPvStEnd = pvStEnd + extension;

                            double pvElBottom = pv.ElevationMin;
                            double pvElTop = pv.ElevationMax;
                            double pvLength = pvStEnd - pvStStart;
                            #endregion

                            #region Determine what sizes appear in current PV
                            var pvSizeArray = sizeArray.GetPartialSizeArrayForPV(pv);
                            prdDbg(pvSizeArray.ToString());
                            #endregion

                            #region Prepare exaggeration handling
                            ProfileViewStyle profileViewStyle =
                                tx.GetObject(
                                    ((Autodesk.Aec.DatabaseServices.Entity)pv).StyleId,
                                    OpenMode.ForRead
                                ) as ProfileViewStyle;
                            #endregion

                            double curStationBL = 0;
                            double sampledMidtElevation = 0;
                            double curX = 0,
                                curY = 0;

                            #region Place size change blocks
                            for (int i = 0; i < pvSizeArray.Length; i++)
                            { //Although look ahead is used, normal iteration is required
                                //Or cases where sizearray is only 1 size will not run at all
                                //In more general case the last iteration must be aborted
                                if (pvSizeArray.Length != 1 && i != pvSizeArray.Length - 1)
                                {
                                    //General case
                                    curStationBL = pvSizeArray[i].EndStation;
                                    sampledMidtElevation = SampleProfile(midtProfile, curStationBL);
                                    curX = originX + pvSizeArray[i].EndStation - pvStStart;
                                    curY =
                                        originY
                                        + (sampledMidtElevation - pvElBottom)
                                            * profileViewStyle.GraphStyle.VerticalExaggeration;
                                    double deltaY =
                                        (sampledMidtElevation - pvElBottom)
                                        * profileViewStyle.GraphStyle.VerticalExaggeration;
                                    //prdDbg($"{originY} + ({sampledMidtElevation} - {pvElBottom}) * " +
                                    //    $"{profileViewStyle.GraphStyle.VerticalExaggeration} = {deltaY}");
                                    BlockReference brInt = dB.CreateBlockWithAttributes(
                                        komponentBlockName,
                                        new Point3d(curX, curY, 0)
                                    );
                                    brInt.SetAttributeStringValue(
                                        "LEFTSIZE",
                                        $"{pvSizeArray[i].SizePrefix} {pvSizeArray[i].DN}"
                                    );
                                    brInt.SetAttributeStringValue(
                                        "RIGHTSIZE",
                                        $"{pvSizeArray[i + 1].SizePrefix} {pvSizeArray[i + 1].DN}"
                                    );

                                    allNewBrs.Add(brInt);
                                }
                                //Special cases
                                if (i == 0)
                                { //First iteration
                                    curStationBL = pvStStart;
                                    sampledMidtElevation = SampleProfile(midtProfile, curStationBL);
                                    curX = originX;
                                    curY =
                                        originY
                                        + (sampledMidtElevation - pvElBottom)
                                            * profileViewStyle.GraphStyle.VerticalExaggeration;
                                    BlockReference brAt0 = dB.CreateBlockWithAttributes(
                                        komponentBlockName,
                                        new Point3d(curX, curY, 0)
                                    );
                                    brAt0.SetAttributeStringValue("LEFTSIZE", "");
                                    brAt0.SetAttributeStringValue(
                                        "RIGHTSIZE",
                                        $"{pvSizeArray[0].SizePrefix} {pvSizeArray[0].DN}"
                                    );

                                    allNewBrs.Add(brAt0);

                                    if (pvSizeArray.Length == 1)
                                    { //If only one size in the array also place block at end
                                        curStationBL = pvStEnd;
                                        sampledMidtElevation = SampleProfile(
                                            midtProfile,
                                            curStationBL - .1
                                        );
                                        curX = originX + curStationBL - pvStStart;
                                        curY =
                                            originY
                                            + (sampledMidtElevation - pvElBottom)
                                                * profileViewStyle.GraphStyle.VerticalExaggeration;
                                        BlockReference brAtEnd = dB.CreateBlockWithAttributes(
                                            komponentBlockName,
                                            new Point3d(curX, curY, 0)
                                        );
                                        brAtEnd.SetAttributeStringValue(
                                            "LEFTSIZE",
                                            $"{pvSizeArray[0].SizePrefix}  {pvSizeArray[0].DN}"
                                        );
                                        brAtEnd.SetAttributeStringValue("RIGHTSIZE", "");

                                        allNewBrs.Add(brAtEnd);
                                    }
                                }
                                if (i == pvSizeArray.Length - 2)
                                { //End of the iteration
                                    curStationBL = pvStEnd;
                                    sampledMidtElevation = SampleProfile(
                                        midtProfile,
                                        curStationBL - .1
                                    );
                                    curX = originX + curStationBL - pvStStart;
                                    curY =
                                        originY
                                        + (sampledMidtElevation - pvElBottom)
                                            * profileViewStyle.GraphStyle.VerticalExaggeration;
                                    BlockReference brAtEnd = dB.CreateBlockWithAttributes(
                                        komponentBlockName,
                                        new Point3d(curX, curY, 0)
                                    );
                                    brAtEnd.SetAttributeStringValue(
                                        "LEFTSIZE",
                                        $"{pvSizeArray[i + 1].SizePrefix}  {pvSizeArray[i + 1].DN}"
                                    );
                                    brAtEnd.SetAttributeStringValue("RIGHTSIZE", "");

                                    allNewBrs.Add(brAtEnd);
                                }
                            }
                            #endregion

                            #region Local method to sample profiles
                            //Local method to sample profiles
                            double SampleProfile(Profile profile, double station)
                            {
                                double sampledElevation = 0;
                                try
                                {
                                    sampledElevation = profile.ElevationAt(station);
                                }
                                catch (System.Exception)
                                {
                                    prdDbg(
                                        $"Station {station} threw an exception when placing size change blocks! Skipping..."
                                    );
                                    return 0;
                                }
                                return sampledElevation;
                            }
                            #endregion

                            #region Place component blocks
                            var fjvKomponenter = Csv.FjvDynamicComponents;
                            foreach (BlockReference br in brs)
                            {
#if DEBUG
                                string name = br.RealName();
                                ;
#endif
                                string type = br.ReadDynamicCsvProperty(DynamicProperty.Type);
                                if (type == "Reduktion" || type == "Svejsning")
                                    continue;

                                //Buerør need special treatment
                                if (br.RealName() == "BUEROR1" || br.RealName() == "BUEROR2")
                                    continue;

                                Polyline pl = al.GetPolyline().Go<Polyline>(tx);
                                //Point3d tpt = al.GetClosestPointTo(br.Position, false);
                                Point3d tpt = pl.GetClosestPointTo(br.Position, false);
                                pl.CheckOrOpenForWrite();
                                pl.Erase();

                                double station = 0;
                                double offset = 0;
                                try
                                {
                                    al.StationOffset(tpt.X, tpt.Y, ref station, ref offset);
                                }
                                catch (System.Exception)
                                {
                                    prdDbg(br.RealName());
                                    prdDbg(br.Handle.ToString());
                                    prdDbg(br.Position.ToString());
                                    throw;
                                }

                                //Determine if blockref is within current PV
                                //If within -> place block, else go to next iteration

                                if (!(station >= extendedPvStStart && station <= extendedPvStEnd))
                                    continue;

                                sampledMidtElevation = SampleProfile(midtProfile, station);
                                double X = originX + station - pvStStart;
                                double Y =
                                    originY
                                    + (sampledMidtElevation - pvElBottom)
                                        * profileViewStyle.GraphStyle.VerticalExaggeration;
                                BlockReference brSign = dB.CreateBlockWithAttributes(
                                    komponentBlockName,
                                    new Point3d(X, Y, 0)
                                );

#if DEBUG
                                if (type.IsNoE())
                                    prdDbg($"Block: {br.Handle} returns null for Type!");
#endif

                                //Write the left side text
                                brSign.SetAttributeStringValue("LEFTSIZE", type);

                                //Manage writing of right attribute
                                if (
                                    (
                                        new[]
                                        {
                                            "Parallelafgrening",
                                            "Lige afgrening",
                                            "Afgrening med spring",
                                            "Afgrening, parallel",
                                            "Svejsetee",
                                            "Preskobling tee",
                                            "Stikafgrening",
                                        }
                                    ).Contains(type)
                                )
                                    brSign.SetAttributeStringValue(
                                        "RIGHTSIZE",
                                        psmPipeLineData.ReadPropertyString(
                                            br,
                                            driPipelineData.BranchesOffToAlignment
                                        )
                                    );
                                else if (type == "Afgreningsstuds" || type == "Svanehals")
                                    brSign.SetAttributeStringValue(
                                        "RIGHTSIZE",
                                        psmPipeLineData.ReadPropertyString(
                                            br,
                                            driPipelineData.BelongsToAlignment
                                        )
                                    );
                                else
                                    brSign.SetAttributeStringValue("RIGHTSIZE", "");

                                allNewBrs.Add(brSign);

                                psmSource.WritePropertyString(
                                    brSign,
                                    driSourceReference.SourceEntityHandle,
                                    br.Handle.ToString()
                                );
                            }
                            #endregion

                            #region Place buerør blocks
                            foreach (BlockReference br in brs)
                            {
                                //Buerør need special treatment
                                if (br.RealName() != "BUEROR1" && br.RealName() != "BUEROR2")
                                    continue;
                                if (buerorPairs.IsSuppressed(br.ObjectId))
                                    continue;
                                var sharedLabel = buerorPairs.GetSharedLabel(br.ObjectId);

                                //The idea is to get the muffer at ends
                                //Get the station at both muffe intern
                                //And then use the station values to calculate position and length
                                List<Point3d> locs = ComponentPorts.Read(br, fremTx)
                                    .Select(p => p.Position)
                                    .ToList();

                                if (locs.Count > 2)
                                    prdDbg($"Block: {br.Handle} have more than two locations!");

                                double firstStation = 0;
                                double secondStation = 0;
                                double offset = 0;
                                Point3d pos = default;
                                try
                                {
                                    pos = locs.First();
                                    al.StationOffset(pos.X, pos.Y, ref firstStation, ref offset);
                                    pos = locs.Last();
                                    al.StationOffset(pos.X, pos.Y, ref secondStation, ref offset);
                                }
                                catch (System.Exception)
                                {
                                    prdDbg(pos);
                                    prdDbg(br.Position.ToString());
                                    throw;
                                }

                                var span = sharedLabel.Match(label => label.Span,
                                    () => BendAnnotationSpan.FromEndpoints(firstStation, secondStation, (firstStation + secondStation) / 2));
                                var part = span.ClipTo(pvStStart, pvStEnd);
                                if (!part.IsVisible)
                                    continue;

                                sampledMidtElevation = SampleProfile(surfaceProfile, part.Station);
                                double X = originX + part.Station - pvStStart;
                                double Y =
                                    originY
                                    + (sampledMidtElevation - pvElBottom)
                                        * profileViewStyle.GraphStyle.VerticalExaggeration;

                                BlockReference brBueRor = dB.CreateBlockWithAttributes(
                                    bueBlockName,
                                    new Point3d(X, Y, 0)
                                );

                                using var dbrpc =
                                    brBueRor.DynamicBlockReferencePropertyCollection;
                                foreach (DynamicBlockReferenceProperty dbrp in dbrpc)
                                {
                                    if (dbrp.PropertyName == "Length")
                                    {
                                        dbrp.Value = part.Length;
                                        break;
                                    }
                                }

                                //Set length text
                                brBueRor.SetAttributeStringValue(
                                    "LGD",
                                    part.Length.ToString("0.0") + " m"
                                );
                                string augmentedType = sharedLabel.Match(label => label.Text, () =>
                                    ComponentSchedule.ReadDynamicCsvProperty(br, UtilsCommon.Enums.DynamicProperty.Type));
                                brBueRor.SetAttributeStringValue("TEXT", augmentedType);
                            }
                            #endregion

                            #region Sort overlapping component and size labels
                            var clusters = allNewBrs.GroupByCluster(
                                (x, y) => Overlaps(x, y),
                                0.0001
                            );

                            foreach (IGrouping<BlockReference, BlockReference> cluster in clusters)
                            {
                                if (cluster.Count() < 2)
                                    continue;

                                var xSorted = cluster.OrderBy(x => x.Position.X).ToArray();
                                double deltaY = 0;
                                for (int i = 0; i < xSorted.Length - 1; i++)
                                {
                                    Extents3d extents = xSorted[i].GeometricExtents;
                                    deltaY =
                                        deltaY
                                        + (extents.MaxPoint.Y - xSorted[i].Position.Y)
                                        - 0.6156
                                        + 0.1;

                                    BlockReference nextBlock = xSorted[i + 1];
                                    DynamicBlockReferencePropertyCollection dbrpc =
                                        nextBlock.DynamicBlockReferencePropertyCollection;
                                    foreach (DynamicBlockReferenceProperty dbrp in dbrpc)
                                    {
                                        if (dbrp.PropertyName == "TOP_EXTENSION")
                                        {
                                            //prdDbg(length.ToString());
                                            dbrp.Value = deltaY;
                                        }
                                    }
                                }
                            }

                            #endregion

                            #region Place weld blocks
                            HashSet<BlockReference> newWeldNumberBlocks =
                                new HashSet<BlockReference>();

                            foreach (BlockReference br in brs)
                            {
                                #region Determine placement
                                string? type = fjvKomponenter.Type(br.RealName());
                                if (type != "Svejsning")
                                    continue;

                                Polyline pl = al.GetPolyline().Go<Polyline>(tx);
                                //Point3d brLocation = al.GetClosestPointTo(br.Position, false);
                                Point3d brLocation = pl.GetClosestPointTo(br.Position, false);
                                pl.CheckOrOpenForWrite();
                                pl.Erase(true);

                                double station = 0;
                                double offset = 0;
                                al.StationOffset(
                                    brLocation.X,
                                    brLocation.Y,
                                    ref station,
                                    ref offset
                                );

                                //Determine if blockref is within current PV
                                //If within -> place block, else go to next iteration
                                if (!(station >= extendedPvStStart && station <= extendedPvStEnd))
                                    continue;

                                sampledMidtElevation = SampleProfile(midtProfile, station);
                                double X = originX + station - pvStStart;
                                double Y =
                                    originY
                                    + (sampledMidtElevation - pvElBottom)
                                        * profileViewStyle.GraphStyle.VerticalExaggeration;

                                Point3d wPt = new Point3d(X, Y, 0);

                                BlockReference brWeld = dB.CreateBlockWithAttributes(
                                    weldBlockName,
                                    wPt
                                );

                                //Set attributes
                                string nummer = br.GetAttributeStringValue("NUMMER");

                                if (nummer != "")
                                {
                                    BlockReference brWeldNumber = dB.CreateBlockWithAttributes(
                                        weldNumberBlockName,
                                        wPt
                                    );

                                    //Gather new weld numebrs in a collection to be able to find overlaps
                                    newWeldNumberBlocks.Add(brWeldNumber);
                                    brWeldNumber.SetAttributeStringValue("NUMMER", nummer);
                                }

                                psmSource.WritePropertyString(
                                    brWeld,
                                    driSourceReference.SourceEntityHandle,
                                    br.Handle.ToString()
                                );
                                #endregion

                                #region Determine rotation
                                //Get the nearest exploded profile polyline and sample first derivative
                                HashSet<(Polyline pline, double dist)> ps =
                                    new HashSet<(Polyline pline, double dist)>();
                                foreach (Polyline pline in polylinesToGetDerivative)
                                {
                                    Point3d distPt = pline.GetClosestPointTo(wPt, false);
                                    ps.Add((pline, distPt.DistanceHorizontalTo(wPt)));
                                }
                                Polyline nearest = ps.MinBy(x => x.dist).pline;

                                Vector3d deriv = nearest.GetFirstDerivative(
                                    nearest.GetClosestPointTo(wPt, false)
                                );

                                double rotation = Math.Atan2(deriv.Y, deriv.X);
                                brWeld.Rotation = rotation;
                                #endregion

                                #region Scale block to fit kappe
                                SizeEntryV2 curSize = sizeArray.GetSizeAtStation(station);
                                brWeld.ScaleFactors = new Scale3d(
                                    1,
                                    curSize.Kod
                                        / 1000
                                        * profileViewStyle.GraphStyle.VerticalExaggeration,
                                    1
                                );
                                #endregion
                            }
                            #endregion

                            #region Overlaps function
                            double Overlaps(BlockReference i, BlockReference j)
                            {
                                try
                                {
                                    Extents3d extI = i.GeometricExtents;
                                    Extents3d extJ = j.GeometricExtents;

                                    double wI = extI.MaxPoint.X - extI.MinPoint.X;
                                    double wJ = extJ.MaxPoint.X - extJ.MinPoint.X;

                                    double threshold = wI / 2 + wJ / 2;

                                    double centreIX = extI.MinPoint.X + wI / 2;
                                    double centreJX = extJ.MinPoint.X + wJ / 2;

                                    double dist = Math.Abs(centreIX - centreJX);
                                    double result = dist - threshold;

                                    return result < 0 ? 0 : result;
                                }
                                catch (System.Exception ex)
                                {
                                    prdDbg(ex);
                                    prdDbg(i.Handle + " " + j.Handle);
                                    throw;
                                }
                            }
                            #endregion

                            #region Find overlapping weld labels and find a solution
                            if (newWeldNumberBlocks.Count() > 1)
                            {
                                clusters = newWeldNumberBlocks.GroupByCluster(
                                    (x, y) => Overlaps(x, y),
                                    0.0001
                                );

                                foreach (
                                    IGrouping<BlockReference, BlockReference> cluster in clusters
                                )
                                {
                                    if (cluster.Count() < 2)
                                        continue;

                                    List<string> numbers = new List<string>();
                                    string prefix = "";
                                    foreach (BlockReference item in cluster)
                                    {
                                        string number = item.GetAttributeStringValue("NUMMER");
                                        var splits = number.Split('.');
                                        prefix = splits[0];
                                        numbers.Add(splits[1]);
                                    }

                                    List<int> convertedNumbers = new List<int>();
                                    foreach (string number in numbers)
                                    {
                                        int result;
                                        if (int.TryParse(number, out result))
                                            convertedNumbers.Add(result);
                                    }

                                    convertedNumbers.Sort();

                                    string finalNumber =
                                        $"{prefix}.{convertedNumbers.First().ToString("000")}"
                                        + $" - {convertedNumbers.Last().ToString("000")}";

                                    int i = 0;
                                    foreach (BlockReference item in cluster)
                                    {
                                        if (i == 0)
                                            item.SetAttributeStringValue("NUMMER", finalNumber);
                                        else
                                        {
                                            item.Erase(true);
                                        }
                                        i++;
                                    }
                                }
                            }
                            #endregion

                            #region Find curves and annotate
                            foreach (Curve curve in curves)
                            {
                                if (curve is Polyline pline)
                                {
                                    //Detect arcs and determine if it is a buerør or not
                                    for (int i = 0; i < pline.NumberOfVertices - 1; i++)
                                    {
                                        TypeOfSegment tos;

                                        SegmentType segType = pline.GetSegmentType(i);
                                        if (
                                            (int)segType == 2
                                            || (int)segType == 3
                                            || (int)segType == 4
                                        )
                                        {
                                            prdDbg(
                                                $"SegmentType for polyline {pline.Handle} at index {i} is {segType}!"
                                            );
                                            prdDbg(
                                                "This is not allowed, fix it before proceeding."
                                            );
                                            prdDbg("Try to use CLEANPLINES.");
                                            throw new System.Exception("Wrong segment type!");
                                        }
                                        if (segType == SegmentType.Line)
                                            tos = TypeOfSegment.Straight;
                                        else
                                        {
                                            var arcKey = (pline.ObjectId, i);
                                            if (pipeArcPairs.Suppressed.Contains(arcKey))
                                                continue;
                                            bool hasSharedLabel = pipeArcPairs.SharedLabels.TryGetValue(arcKey, out var sharedLabel);

                                            // Project the arc midpoint and endpoints to alignment stations.
                                            using var arcSegment2dAt = pline.GetArcSegment2dAt(i);
                                            Point2d samplePoint = ((Curve2d)arcSegment2dAt).GetSamplePoints(11)[5];
                                            Point3d location = alPlDict[al].GetClosestPointTo(
                                                new Point3d(samplePoint.X, samplePoint.Y, 0),
                                                false);
                                            double centreStation = 0;
                                            double centreOffset = 0;
                                            al.StationOffset(
                                                location.X,
                                                location.Y,
                                                ref centreStation,
                                                ref centreOffset
                                            );

                                            //Calculate radius
                                            double bulge = pline.GetBulgeAt(i);
                                            double u = pline
                                                .GetPoint2dAt(i)
                                                .GetDistanceTo(pline.GetPoint2dAt(i + 1));
                                            double radius =
                                                u * ((1 + bulge.Pow(2)) / (4 * Math.Abs(bulge)));
                                            double minRadius =
                                                GetPipeMinElasticRadiusHorizontalCharacteristic(
                                                    pline
                                                );

                                            if (radius < minRadius)
                                                tos = TypeOfSegment.CurvedPipe;
                                            else
                                                tos = TypeOfSegment.ElasticArc;

                                            //Acquire start and end stations
                                            //location = al.GetClosestPointTo(
                                            //    pline.GetPoint3dAt(i),
                                            //    false
                                            //);

                                            location = alPlDict[al].GetClosestPointTo(
                                                pline.GetPoint3dAt(i),
                                                false
                                            );

                                            double curveStartStation = 0;
                                            double offset = 0;
                                            al.StationOffset(
                                                location.X,
                                                location.Y,
                                                ref curveStartStation,
                                                ref offset
                                            );

                                            location = alPlDict[al].GetClosestPointTo(
                                                pline.GetPoint3dAt(i + 1),
                                                false
                                            );
                                            double curveEndStation = 0;
                                            al.StationOffset(
                                                location.X,
                                                location.Y,
                                                ref curveEndStation,
                                                ref offset
                                            );

                                            var span = hasSharedLabel ? sharedLabel.Span
                                                : BendAnnotationSpan.FromEndpoints(curveStartStation, curveEndStation, centreStation);
                                            var part = span.ClipTo(pvStStart, pvStEnd);
                                            if (!part.IsVisible)
                                                continue;
                                            if (hasSharedLabel)
                                                radius = sharedLabel.Radius;

                                            sampledMidtElevation = SampleProfile(
                                                midtProfile,
                                                part.Station
                                            );
                                            curX = originX + part.Station - pvStStart;
                                            curY =
                                                originY
                                                + (sampledMidtElevation - pvElBottom)
                                                    * profileViewStyle
                                                        .GraphStyle
                                                        .VerticalExaggeration;
                                            Point3d curvePt = new Point3d(curX, curY, 0);
                                            BlockReference brCurve = dB.CreateBlockWithAttributes(
                                                bueBlockName,
                                                curvePt
                                            );

                                            using var dbrpc =
                                                brCurve.DynamicBlockReferencePropertyCollection;
                                            foreach (DynamicBlockReferenceProperty dbrp in dbrpc)
                                            {
                                                if (dbrp.PropertyName == "Length")
                                                {
                                                    dbrp.Value = part.Length;
                                                    break;
                                                }
                                            }

                                            //Set length text
                                            brCurve.SetAttributeStringValue(
                                                "LGD",
                                                "L=" + part.Length.ToString("0.0") + " m"
                                            );

                                            switch (tos)
                                            {
                                                case TypeOfSegment.ElasticArc:
                                                    brCurve.SetAttributeStringValue(
                                                        "TEXT",
                                                        $"Elastisk bue R={radius.ToString("0.0")} m"
                                                    );
                                                    break;
                                                case TypeOfSegment.CurvedPipe:
                                                    brCurve.SetAttributeStringValue(
                                                        "TEXT",
                                                        $"Buerør R={radius.ToString("0.0")} m"
                                                    );
                                                    break;
                                                default:
                                                    break;
                                            }

                                            #region Determine rotation
                                            //Get the nearest exploded profile polyline and sample first derivative
                                            HashSet<(Polyline pline, double dist)> ps =
                                                new HashSet<(Polyline pline, double dist)>();
                                            foreach (Polyline pline2 in polylinesToGetDerivative)
                                            {
                                                Point3d distPt = pline2.GetClosestPointTo(
                                                    curvePt,
                                                    false
                                                );
                                                ps.Add(
                                                    (pline2, distPt.DistanceHorizontalTo(curvePt))
                                                );
                                            }
                                            Polyline nearest = ps.MinBy(x => x.dist).pline;

                                            Vector3d deriv = nearest.GetFirstDerivative(
                                                nearest.GetClosestPointTo(curvePt, false)
                                            );

                                            double rotation = Math.Atan2(deriv.Y, deriv.X);
                                            brCurve.Rotation = rotation;
                                            #endregion
                                        }
                                    }
                                }
                            }
                            #endregion
                        }
                    }
                }
                catch (System.Exception ex)
                {
                    fremTx.Abort();
                    fremTx.Dispose();
                    fremDb.Dispose();
                    tx.Abort();
                    prdDbg(ex.ExceptionInfo());
                    prdDbg(ex);
                    return;
                }
                finally
                {
                    foreach (var kvp in alPlDict)
                    {
                        kvp.Value.CheckOrOpenForWrite();
                        kvp.Value.Erase(true);
                    }
                }
                fremTx.Abort();
                fremTx.Dispose();
                fremDb.Dispose();
                tx.Commit();
            }
        }

        /// <command>DELETEDETAILING</command>
        /// <summary>
        /// Deletes detailing from profile views.
        /// </summary>
        /// <category>Longitudinal Profiles</category>
        [CommandMethod("DELETEDETAILING")]
        public void deletedetailing()
        {
            deletedetailingmethod();
        }

        public void deletedetailingmethod(Database db = default, ProfileView pv = null)
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database localDb = db ?? docCol.MdiActiveDocument.Database;
            Editor editor = docCol.MdiActiveDocument.Editor;
            Document doc = docCol.MdiActiveDocument;

            using (Transaction tx = localDb.TransactionManager.StartTransaction())
            {
                //////////////////////////////////////
                List<string> names = new List<string>();
                names.Add("DRISizeChangeAnno");
                names.Add("DRIPipeArcAnno");
                names.Add("DRIWeldAnno");
                names.Add("DRIWeldAnnoText");
                //////////////////////////////////////

                #region Delete previous blocks
                //Delete previous blocks
                foreach (string name in names)
                {
                    var existingBlocks = localDb.HashSetOfType<BlockReference>(tx);
                    //prdDbg(existingBlocks.Count.ToString());
                    foreach (BlockReference br in existingBlocks)
                    {
                        if (pv != null)
                            if (!pv.GetBufferedXYGeometricExtents(5.0).IsPointInsideXY(br.Position))
                                continue;

                        if (!br.IsErased && br.RealName() == name)
                        {
                            br.CheckOrOpenForWrite();
                            br.Erase(true);
                        }
                    }
                }
                #endregion
                tx.Commit();
            }
        }

        /// <command>CREATEOFFSETPROFILES</command>
        /// <summary>
        /// Creates offset profiles symbolizing top and bottom of pipe jacket for selected MIDT profile.
        /// </summary>
        /// <category>Longitudinal Profiles</category>
        [CommandMethod("CREATEOFFSETPROFILES")]
        public void createoffsetprofiles()
        {
            createoffsetprofilesmethod();
        }

        public void createoffsetprofilesmethod(
            Profile p = null,
            ProfileView pv = null,
            DataReferencesOptions dataReferencesOptions = null
        )
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database localDb = docCol.MdiActiveDocument.Database;
            Editor editor = docCol.MdiActiveDocument.Editor;
            Document doc = docCol.MdiActiveDocument;
            CivilDocument civilDoc = Autodesk
                .Civil
                .ApplicationServices
                .CivilApplication
                .ActiveDocument;

            using (Transaction tx = localDb.TransactionManager.StartTransaction())
            {
                Profile profile;
                ProfileView profileView;

                profile = p;
                profileView = pv;

                #region Select Profile
                if (p == null)
                {
                    PromptEntityOptions promptEntityOptions1 = new PromptEntityOptions(
                        "\n Select a profile: "
                    );
                    promptEntityOptions1.SetRejectMessage("\n Not a profile!");
                    promptEntityOptions1.AddAllowedClass(typeof(Profile), true);
                    PromptEntityResult entity1 = editor.GetEntity(promptEntityOptions1);
                    if (((PromptResult)entity1).Status != PromptStatus.OK)
                        return;
                    Autodesk.AutoCAD.DatabaseServices.ObjectId profileId = entity1.ObjectId;
                    profile = profileId.Go<Profile>(tx);
                }

                #endregion

                #region Select Profile View
                if (profileView == null)
                {
                    PromptEntityOptions promptEntityOptions2 = new PromptEntityOptions(
                        "\n Select a ProfileView: "
                    );
                    promptEntityOptions2.SetRejectMessage("\n Not a ProfileView");
                    promptEntityOptions2.AddAllowedClass(typeof(ProfileView), true);
                    PromptEntityResult entity2 = editor.GetEntity(promptEntityOptions2);
                    if (((PromptResult)entity2).Status != PromptStatus.OK)
                        return;
                    profileView = tx.GetObject(entity2.ObjectId, OpenMode.ForWrite) as ProfileView;
                }
                #endregion

                #region Open fremtidig db
                var dro = dataReferencesOptions ?? DataReferencesOptions.Create();
                if (dro == null) return;
                var dm = new DataManager(dro);

                //open the xref database
                using Database fremDb = dm.Fremtid();
                using Transaction fremTx = fremDb.TransactionManager.StartTransaction();
                HashSet<Curve> allCurves = fremDb.HashSetOfType<Curve>(fremTx);
                HashSet<BlockReference> allBrs = fremDb.HashSetOfType<BlockReference>(fremTx);
                #endregion

                #region Initialize PS for Alignment
                PropertySetManager psmPipeLineData = new PropertySetManager(
                    fremDb,
                    PSetDefs.DefinedSets.DriPipelineData
                );
                PSetDefs.DriPipelineData driPipelineData = new PSetDefs.DriPipelineData();
                #endregion

                //////////////////////////////////////
                string profileLayerName = "0-FJV-PROFILE";
                //////////////////////////////////////

                try
                {
                    #region Create layer for profile
                    using (Transaction txLag = localDb.TransactionManager.StartTransaction())
                    {
                        LayerTable lt =
                            txLag.GetObject(localDb.LayerTableId, OpenMode.ForRead) as LayerTable;

                        if (!lt.Has(profileLayerName))
                        {
                            LayerTableRecord ltr = new LayerTableRecord();
                            ltr.Name = profileLayerName;
                            ltr.Color = Color.FromColorIndex(ColorMethod.ByAci, 6);
                            ltr.LineWeight = LineWeight.LineWeight030;
                            ltr.IsPlottable = false;

                            //Make layertable writable
                            lt.CheckOrOpenForWrite();

                            //Add the new layer to layer table
                            Oid ltId = lt.Add(ltr);
                            txLag.AddNewlyCreatedDBObject(ltr, true);
                        }
                        txLag.Commit();
                    }
                    #endregion

                    #region Initialize variables
                    Plane plane = new Plane(); //For intersecting

                    Alignment al = profileView.AlignmentId.Go<Alignment>(tx);

                    Point3d pvOrigin = profileView.Location;
                    double originX = pvOrigin.X;
                    double originY = pvOrigin.Y;

                    double pvStStart = profileView.StationStart;
                    double pvStEnd = profileView.StationEnd;
                    double pvElBottom = profileView.ElevationMin;
                    double pvElTop = profileView.ElevationMax;
                    double pvLength = pvStEnd - pvStStart;

                    //Settings
                    //double weedAngle = 5; //In degrees
                    //double weedAngleRad = weedAngle.ToRadians();
                    //double DouglasPeuckerTolerance = .05;

                    double stepLength = 0.1;
                    int nrOfSteps = (int)(pvLength / stepLength);
                    #endregion

                    #region GetCurvesAndBRs from fremtidig
                    HashSet<Curve> curves = allCurves
                        .Where(x =>
                            psmPipeLineData.FilterPropetyString(
                                x,
                                driPipelineData.BelongsToAlignment,
                                al.Name
                            )
                        )
                        .ToHashSet();

                    HashSet<BlockReference> brs = allBrs
                        .Where(x =>
                            psmPipeLineData.FilterPropetyString(
                                x,
                                driPipelineData.BelongsToAlignment,
                                al.Name
                            )
                        )
                        .ToHashSet();
                    #endregion

                    //PipelineSizeArray sizeArray = new PipelineSizeArray(al, curves);
                    //prdDbg("Curves:");
                    //prdDbg(sizeArray.ToString());

                    IPipelineV2 pipeline = PipelineV2Factory.Create(
                        curves.Cast<Entity>().Union(brs),
                        al
                    );
                    IPipelineSizeArrayV2 sizeArray = PipelineSizeArrayFactory.CreateSizeArray(
                        pipeline
                    );
                    prdDbg(sizeArray.ToString());

                    #region Create polyline from centre profile
                    ProfileEntityCollection entities = profile.Entities;
                    prdDbg($"Count of entities: {entities.Count}");
                    HashSet<string> types = new HashSet<string>();

                    Polyline pline = new Polyline(entities.Count + 1);

                    //Place first point
                    ProfileEntity pe = entities.EntityAtId(entities.FirstEntity);
                    double startX = originX,
                        startY = originY;
                    profileView.FindXYAtStationAndElevation(
                        pe.StartStation,
                        pe.StartElevation,
                        ref startX,
                        ref startY
                    );
                    Point2d startPoint = new Point2d(startX, startY);
                    Point2d endPoint = new Point2d(originX, originY);
                    pline.AddVertexAt(0, startPoint, pe.GetBulge(profileView), 0, 0);
                    int vertIdx = 1;
                    for (int i = 0; i < entities.Count + 1; i++)
                    {
                        endPoint = profileView.GetPoint2dAtStaAndEl(pe.EndStation, pe.EndElevation);
                        double bulge = entities.LookAheadAndGetBulge(pe, profileView);
                        pline.AddVertexAt(vertIdx, endPoint, bulge, 0, 0);
                        vertIdx++;
                        startPoint = endPoint;
                        try
                        {
                            pe = entities.EntityAtId(pe.EntityAfter);
                        }
                        catch (System.Exception)
                        {
                            break;
                        }
                    }
                    #endregion

                    #region Create partial curves
                    HashSet<Polyline> offsetCurvesTop = new HashSet<Polyline>();
                    HashSet<Polyline> offsetCurvesBund = new HashSet<Polyline>();
                    //Small offset to avoid vertical segments in profile
                    //************************************************//
                    double pDelta = 0.020;
                    //************************************************//
                    //Create lines to split the offset curves
                    //And it happens for each size segment
                    for (int i = 0; i < sizeArray.Length; i++)
                    {
                        var size = sizeArray[i];
                        double halfKod = size.Kod / 2.0 / 1000.0;

                        HashSet<Line> splitLines = new HashSet<Line>();
                        if (i != 0)
                        {
                            Point3d sP = new Point3d(
                                originX + sizeArray[i - 1].EndStation + pDelta,
                                originY,
                                0
                            );
                            Point3d eP = new Point3d(
                                originX + sizeArray[i - 1].EndStation + pDelta,
                                originY + 100,
                                0
                            );
                            Line splitLineStart = new Line(sP, eP);
                            splitLines.Add(splitLineStart);
                        }
                        if (i != sizeArray.Length - 1)
                        {
                            Point3d sP = new Point3d(
                                originX + sizeArray[i].EndStation - pDelta,
                                originY,
                                0
                            );
                            Point3d eP = new Point3d(
                                originX + sizeArray[i].EndStation - pDelta,
                                originY + 100,
                                0
                            );
                            Line splitLineEnd = new Line(sP, eP);
                            splitLines.Add(splitLineEnd);
                        }

                        //Top offset
                        //Handle case of only one size pipe
                        if (sizeArray.Length == 1)
                        {
                            using (DBObjectCollection col = pline.GetOffsetCurves(halfKod))
                            {
                                offsetCurvesTop.Add(col[0] as Polyline);
                            }
                        }
                        else
                        {
                            using (DBObjectCollection col = pline.GetOffsetCurves(halfKod))
                            {
                                if (col.Count == 0)
                                {
                                    throw new DebugEntityException("Offseting pline failed!", [pline]);
                                    //throw new System.Exception("Offsetting pline failed!");
                                }

                                Polyline offsetPline = col[0] as Polyline;
                                List<double> splitPts = new List<double>();
                                foreach (Line line in splitLines)
                                {
                                    List<Point3d> ipts = new List<Point3d>();
                                    offsetPline.IntersectWithValidation(line, ipts);
                                    foreach (Point3d pt in ipts)
                                        splitPts.Add(
                                            offsetPline.GetParameterAtPoint(
                                                offsetPline.GetClosestPointTo(pt, false)
                                            )
                                        );
                                }
                                if (splitPts.Count == 0)
                                    throw new System.Exception("Getting split points failed!");
                                splitPts.Sort();
                                try
                                {
                                    DBObjectCollection objs = offsetPline.GetSplitCurves(
                                        new DoubleCollection(splitPts.ToArray())
                                    );
                                    if (i == 0)
                                        offsetCurvesTop.Add(objs[0] as Polyline);
                                    else
                                        offsetCurvesTop.Add(objs[1] as Polyline);
                                }
                                catch (Autodesk.AutoCAD.Runtime.Exception ex)
                                {
                                    Application.ShowAlertDialog(ex.Message + "\n" + ex.StackTrace);
                                    throw new System.Exception("Splitting of pline failed!");
                                }
                            }
                        }
                        //Bund offset
                        if (sizeArray.Length == 1)
                        {
                            using (DBObjectCollection col = pline.GetOffsetCurves(-halfKod))
                            {
                                offsetCurvesBund.Add(col[0] as Polyline);
                            }
                        }
                        else
                        {
                            using (DBObjectCollection col = pline.GetOffsetCurves(-halfKod))
                            {
                                if (col.Count == 0)
                                    throw new System.Exception("Offsetting pline failed!");
                                Polyline offsetPline = col[0] as Polyline;
                                List<double> splitPts = new List<double>();
                                foreach (Line line in splitLines)
                                {
                                    List<Point3d> ipts = new List<Point3d>();
                                    offsetPline.IntersectWithValidation(line, ipts);
                                    foreach (Point3d pt in ipts)
                                        splitPts.Add(
                                            offsetPline.GetParameterAtPoint(
                                                offsetPline.GetClosestPointTo(pt, false)
                                            )
                                        );
                                }
                                if (splitPts.Count == 0)
                                    throw new System.Exception("Getting split points failed!");
                                splitPts.Sort();
                                try
                                {
                                    DBObjectCollection objs = offsetPline.GetSplitCurves(
                                        new DoubleCollection(splitPts.ToArray())
                                    );
                                    if (i == 0)
                                        offsetCurvesBund.Add(objs[0] as Polyline);
                                    else
                                        offsetCurvesBund.Add(objs[1] as Polyline);
                                }
                                catch (Autodesk.AutoCAD.Runtime.Exception ex)
                                {
                                    Application.ShowAlertDialog(ex.Message + "\n" + ex.StackTrace);
                                    throw new System.Exception("Splitting of pline failed!");
                                }
                            }
                        }
                    }
                    #endregion

                    #region Combine partial plines and convert to profile
                    //Get the number of the alignment
                    //Determine the pipeline number
                    Regex regexOld = new Regex(@"(?<number>\d{2,3})\s");
                    Regex regexNew = new Regex(@"(?<number>\d{2,3})");

                    string number = "";
                    if (regexNew.IsMatch(al.Name))
                        number = regexNew.Match(al.Name).Groups["number"].Value;
                    else if (regexOld.IsMatch(al.Name))
                        number = regexOld.Match(al.Name).Groups["number"].Value;

                    if (number.IsNoE())
                        throw new System.Exception(
                            $"Alignment {al.Name} failed to parse the pipeline number!"
                        );

                    //Combine to polylines
                    Polyline plineTop = new Polyline();
                    foreach (Polyline partPline in offsetCurvesTop)
                    {
                        for (int i = 0; i < partPline.NumberOfVertices; i++)
                        {
                            Point2d cp = new Point2d(
                                partPline.GetPoint3dAt(i).X,
                                partPline.GetPoint3dAt(i).Y
                            );
                            plineTop.AddVertexAt(
                                plineTop.NumberOfVertices,
                                cp,
                                partPline.GetBulgeAt(i),
                                0,
                                0
                            );
                        }
                    }
                    Profile profileTop = CreateProfileFromPolyline(
                        number + " BUND",
                        profileView,
                        al.Name,
                        profileLayerName,
                        "PROFIL STYLE MGO",
                        "_No Labels",
                        plineTop
                    );

                    //Combine to polylines
                    Polyline plineBund = new Polyline();
                    foreach (Polyline partPline in offsetCurvesBund)
                    {
                        for (int i = 0; i < partPline.NumberOfVertices; i++)
                        {
                            Point2d cp = new Point2d(
                                partPline.GetPoint3dAt(i).X,
                                partPline.GetPoint3dAt(i).Y
                            );
                            plineBund.AddVertexAt(
                                plineBund.NumberOfVertices,
                                cp,
                                partPline.GetBulgeAt(i),
                                0,
                                0
                            );
                        }
                    }
                    Profile profileBund = CreateProfileFromPolyline(
                        number + " TOP",
                        profileView,
                        al.Name,
                        profileLayerName,
                        "PROFIL STYLE MGO",
                        "_No Labels",
                        plineBund
                    );
                    #endregion
                }

                catch (DebugEntityException dbex)
                {
                    fremTx.Abort();
                    fremTx.Dispose();
                    fremDb.Dispose();
                    tx.Abort();

                    prdDbg(dbex);
                    if (dbex.DebugEntities != null && dbex.DebugEntities.Count > 0)
                    {
                        localDb.CheckOrCreateLayer("0-DEBUG", Color.FromColorIndex(ColorMethod.ByAci, 1));
                        using var dbgTx = localDb.TransactionManager.StartTransaction();
                        foreach (var obj in dbex.DebugEntities)
                        {
                            if (obj is Entity ent)
                            {
                                ent.AddEntityToDbModelSpace(localDb);
                                ent.Layer = "0-DEBUG";
                            }
                        }
                        dbgTx.Commit();
                    }
                    return;
                }
                catch (System.Exception ex)
                {
                    fremTx.Abort();
                    fremTx.Dispose();
                    fremDb.Dispose();
                    tx.Abort();
                    prdDbg(ex);
                    return;
                }
                fremTx.Abort();
                fremTx.Dispose();
                fremDb.Dispose();
                tx.Commit();
            }
        }

        //[CommandMethod("TESTPROFILEPARABOLA")]
        public void testprofileparabola()
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database localDb = docCol.MdiActiveDocument.Database;

            var profileId = Interaction.GetEntity("Select profile: ", typeof(Profile));
            if (profileId == Oid.Null)
                return;

            using (Transaction tx = localDb.TransactionManager.StartTransaction())
            {
                try
                {
                    Profile profile = profileId.Go<Profile>(tx);

                    var entities = profile.Entities;

                    foreach (var entity in entities)
                    {
                        switch (entity)
                        {
                            case ProfileTangent tan:
                                prdDbg("Tangent entity!");
                                continue;
                            case ProfileCircular circular:
                                prdDbg($"Circular entity R:{circular.Radius}.");
                                continue;
                            case ProfileParabolaSymmetric parabolaSymmetric:
                                prdDbg(
                                    $"ParabolcSymmetric entity CurveType: {parabolaSymmetric.CurveType}, "
                                        + $"EntityType: {parabolaSymmetric.EntityType}, "
                                        + $"Radius: {parabolaSymmetric.Radius}"
                                );
                                continue;
                            default:
                                prdDbg(
                                    "Segment type: "
                                        + entity.GetType().ToString()
                                        + ". Lav om til circular!"
                                );
                                throw new System.Exception(
                                    $"LookAheadAndGetBulge: ProfileEntity unknown type encountered!"
                                );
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

        /// <command>CREATEOFFSETPROFILESALL</command>
        /// <summary>
        /// Creates offset profiles symbolizing top and bottom of pipe jacket for all MIDT profiles.
        /// FOR USE ONLY WITH CONTINUOUS PVs!!!
        /// </summary>
        /// <category>Longitudinal Profiles</category>
        [CommandMethod("CREATEOFFSETPROFILESALL")]
        public void createoffsetprofilesall()
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database localDb = docCol.MdiActiveDocument.Database;
            Editor editor = docCol.MdiActiveDocument.Editor;
            Document doc = docCol.MdiActiveDocument;
            CivilDocument civilDoc = Autodesk
                .Civil
                .ApplicationServices
                .CivilApplication
                .ActiveDocument;

            using (Transaction tx = localDb.TransactionManager.StartTransaction())
            {
                var dro = DataReferencesOptions.Create();
                if (dro == null) return;

                HashSet<Profile> pvs = localDb.HashSetOfType<Profile>(tx);
                foreach (Profile profile in pvs.OrderBy(x => x.Name))
                {
                    if (profile.Name.Contains("MIDT"))
                    {
                        Alignment al = profile.AlignmentId.Go<Alignment>(tx);
                        prdDbg($"Processing: {al.Name}...");
                        ProfileView pv = al.GetProfileViewIds()[0].Go<ProfileView>(tx);

                        createoffsetprofilesmethod(profile, pv, dro);
                    }
                    System.Windows.Forms.Application.DoEvents();
                }
                tx.Commit();
            }
        }

        /// <command>DELETEOFFSETPROFILES</command>
        /// <summary>
        /// Deletes offset profiles from profile views.
        /// </summary>
        /// <category>Longitudinal Profiles</category>
        [CommandMethod("DELETEOFFSETPROFILES")]
        public void deleteoffsetprofiles()
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database localDb = docCol.MdiActiveDocument.Database;
            Editor editor = docCol.MdiActiveDocument.Editor;
            Document doc = docCol.MdiActiveDocument;
            CivilDocument civilDoc = Autodesk
                .Civil
                .ApplicationServices
                .CivilApplication
                .ActiveDocument;

            using (Transaction tx = localDb.TransactionManager.StartTransaction())
            {
                HashSet<Profile> pvs = localDb.HashSetOfType<Profile>(tx);
                foreach (Profile profile in pvs)
                {
                    if (profile.Name.Contains("TOP") || profile.Name.Contains("BUND"))
                    {
                        profile.CheckOrOpenForWrite();
                        profile.Erase(true);
                    }
                }
                tx.Commit();
            }
        }

        /// <command>LISTMIDTPROFILESSTARTENDSTATIONS</command>
        /// <summary>
        /// Lists alignments for which the sampling of elevation for the start and end stations of MIDT profiles FAILED.
        /// These profiles must be fixed so that elevation sampling is possible.
        /// </summary>
        /// <category>Longitudinal Profiles</category>
        [CommandMethod("LISTMIDTPROFILESSTARTENDSTATIONS")]
        public void listmidtprofilesstartendstations()
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database localDb = docCol.MdiActiveDocument.Database;
            Editor editor = docCol.MdiActiveDocument.Editor;
            Document doc = docCol.MdiActiveDocument;
            CivilDocument civilDoc = Autodesk
                .Civil
                .ApplicationServices
                .CivilApplication
                .ActiveDocument;

            //Lists MIDT profiles for which sampling of distances at start and ends failed.
            //These profiles must be fixed.

            using (Transaction tx = localDb.TransactionManager.StartTransaction())
            {
                HashSet<Profile> pvs = localDb.HashSetOfType<Profile>(tx);
                foreach (Profile profile in pvs)
                {
                    if (profile.Name.Contains("MIDT"))
                    {
                        Alignment al = profile.AlignmentId.Go<Alignment>(tx);

                        bool success = true;
                        double startElevation = SampleProfile(profile, 0, ref success);
                        double endElevation = SampleProfile(profile, al.EndingStation, ref success);
                        if (!success)
                        {
                            prdDbg($"Processing: {al.Name}...");
                            prdDbg(
                                $"S: 0 -> {startElevation.ToString("0.0")}, E: {al.EndingStation.ToString("0.0")} -> {endElevation.ToString("0.0")}"
                            );
                        }
                    }
                    System.Windows.Forms.Application.DoEvents();
                }
                tx.Commit();
            }

            //Local method to sample profiles
            double SampleProfile(Profile profile, double station, ref bool success)
            {
                double sampledElevation = 0;
                try
                {
                    sampledElevation = profile.ElevationAt(station);
                }
                catch (System.Exception)
                {
                    //prdDbg($"Station {station} threw an exception when sampling!");
                    success = false;
                    return 0;
                }
                return sampledElevation;
            }
        }

        public void createmultipleprofileviews()
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database db = docCol.MdiActiveDocument.Database;
            Editor editor = docCol.MdiActiveDocument.Editor;
            Document doc = docCol.MdiActiveDocument;
            CivilDocument civilDoc = Autodesk
                .Civil
                .ApplicationServices
                .CivilApplication
                .ActiveDocument;

            using (Transaction tx = db.TransactionManager.StartTransaction())
            {
                try
                {
                    BlockTableRecord space = (BlockTableRecord)
                        tx.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                    BlockTable bt = tx.GetObject(db.BlockTableId, OpenMode.ForWrite) as BlockTable;

                    List<Alignment> allAlignments = db.ListOfType<Alignment>(tx)
                        .OrderBy(x => x.Name)
                        .ToList();
                    HashSet<ProfileView> pvSetExisting = db.HashSetOfType<ProfileView>(tx);

                    #region Select and open XREF
                    PromptEntityOptions promptEntityOptions1 = new PromptEntityOptions(
                        "\n Select a LER XREF : "
                    );
                    promptEntityOptions1.SetRejectMessage("\n Not a XREF");
                    promptEntityOptions1.AddAllowedClass(
                        typeof(Autodesk.AutoCAD.DatabaseServices.BlockReference),
                        true
                    );
                    PromptEntityResult entity1 = editor.GetEntity(promptEntityOptions1);
                    if (((PromptResult)entity1).Status != PromptStatus.OK)
                        return;
                    Autodesk.AutoCAD.DatabaseServices.ObjectId blkObjId = entity1.ObjectId;
                    BlockReference blkRef =
                        tx.GetObject(blkObjId, OpenMode.ForRead, false)
                        as Autodesk.AutoCAD.DatabaseServices.BlockReference;

                    // open the block definition?
                    BlockTableRecord blockDef =
                        tx.GetObject(blkRef.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
                    // is not from external reference, exit
                    if (!blockDef.IsFromExternalReference)
                        return;

                    // open the xref database
                    Database xRefDB = new Database(false, true);
                    editor.WriteMessage($"\nPathName of the blockDef -> {blockDef.PathName}");

                    //Relative path handling
                    //I
                    string curPathName = blockDef.PathName;
                    bool isFullPath = IsFullPath(curPathName);
                    if (isFullPath == false)
                    {
                        string sourcePath = Path.GetDirectoryName(doc.Name);
                        editor.WriteMessage($"\nSourcePath -> {sourcePath}");
                        curPathName = GetAbsolutePath(sourcePath, blockDef.PathName);
                        editor.WriteMessage($"\nTargetPath -> {curPathName}");
                    }

                    xRefDB.ReadDwgFile(
                        curPathName,
                        FileOpenMode.OpenForReadAndAllShare,
                        false,
                        null
                    );
                    #endregion

                    // Krydsninger and Dybde can be accessed via Csv.Krydsninger and Csv.Dybde if needed

                    #region Delete existing points
                    PointGroupCollection pgs = civilDoc.PointGroups;

                    for (int i = 0; i < pgs.Count; i++)
                    {
                        PointGroup pg = tx.GetObject(pgs[i], OpenMode.ForRead) as PointGroup;
                        //If profile views already exist -- skip deleting of points
                        if (
                            allAlignments.Any(x => x.Name == pg.Name)
                            && !pvSetExisting.Any(x => x.Name.Contains(pg.Name + "_PV"))
                        )
                        {
                            pg.CheckOrOpenForWrite();
                            pg.Update();
                            uint[] numbers = pg.GetPointNumbers();

                            CogoPointCollection cpc = civilDoc.CogoPoints;

                            for (int j = 0; j < numbers.Length; j++)
                            {
                                uint number = numbers[j];

                                if (cpc.Contains(number))
                                {
                                    cpc.Remove(number);
                                }
                            }

                            StandardPointGroupQuery spgqEmpty = new StandardPointGroupQuery();
                            spgqEmpty.IncludeNumbers = "";
                            pg.SetQuery(spgqEmpty);

                            pg.Update();
                        }
                    }
                    #endregion

                    #region Create surface profiles and profile views

                    #region Select "surface"
                    //Get surface
                    PromptEntityOptions promptEntityOptions3 = new PromptEntityOptions(
                        "\n Select surface to get elevations: "
                    );
                    promptEntityOptions3.SetRejectMessage("\n Not a surface");
                    promptEntityOptions3.AddAllowedClass(typeof(TinSurface), true);
                    promptEntityOptions3.AddAllowedClass(typeof(GridSurface), true);
                    PromptEntityResult entity3 = editor.GetEntity(promptEntityOptions3);
                    if (((PromptResult)entity3).Status != PromptStatus.OK)
                        return;
                    Oid surfaceObjId = entity3.ObjectId;
                    CivSurface surface =
                        surfaceObjId.GetObject(OpenMode.ForRead, false) as CivSurface;
                    #endregion

                    #region Get terrain layer id

                    LayerTable lt = db.LayerTableId.GetObject(OpenMode.ForRead) as LayerTable;
                    string terrainLayerName = "0_TERRAIN_PROFILE";
                    Oid terrainLayerId = Oid.Null;
                    foreach (Oid id in lt)
                    {
                        LayerTableRecord ltr = id.GetObject(OpenMode.ForRead) as LayerTableRecord;
                        if (ltr.Name == terrainLayerName)
                            terrainLayerId = ltr.Id;
                    }
                    if (terrainLayerId == Oid.Null)
                    {
                        editor.WriteMessage("Terrain layer missing!");
                        return;
                    }

                    #endregion

                    #region ProfileView styles ids
                    Oid profileStyleId = civilDoc.Styles.ProfileStyles["Terræn"];
                    Oid profileLabelSetStyleId = civilDoc
                        .Styles
                        .LabelSetStyles
                        .ProfileLabelSetStyles["_No Labels"];

                    Oid profileViewBandSetStyleId = civilDoc.Styles.ProfileViewBandSetStyles[
                        "EG-FG Elevations and Stations"
                    ];
                    Oid profileViewStyleId = civilDoc.Styles.ProfileViewStyles[
                        "PROFILE VIEW L TO R NO SCALE"
                    ];
                    #endregion

                    //Used to keep track of point names
                    HashSet<string> pNames = new HashSet<string>();

                    int index = 1;

                    #region Select point
                    PromptPointOptions pPtOpts = new PromptPointOptions("");
                    // Prompt for the start point
                    pPtOpts.Message = "\nSelect location where to draw first profile view:";
                    PromptPointResult pPtRes = editor.GetPoint(pPtOpts);
                    Point3d selectedPoint = pPtRes.Value;
                    // Exit if the user presses ESC or cancels the command
                    if (pPtRes.Status != PromptStatus.OK)
                        return;
                    #endregion

                    foreach (Alignment alignment in allAlignments)
                    {
                        #region Create surface profiles
                        //If ProfileView already exists -> continue
                        if (pvSetExisting.Any(x => x.Name == $"{alignment.Name}_PV"))
                            continue;

                        Oid surfaceProfileId = Oid.Null;
                        string profileName = $"{alignment.Name}_surface_P";
                        bool noProfileExists = true;
                        ObjectIdCollection pIds = alignment.GetProfileIds();
                        foreach (Oid pId in pIds)
                        {
                            Profile p = pId.Go<Profile>(tx);
                            if (p.Name == profileName)
                            {
                                noProfileExists = false;
                                surfaceProfileId = pId;
                            }
                        }

                        if (noProfileExists)
                        {
                            surfaceProfileId = Profile.CreateFromSurface(
                                profileName,
                                alignment.ObjectId,
                                surfaceObjId,
                                terrainLayerId,
                                profileStyleId,
                                profileLabelSetStyleId
                            );
                        }
                        #endregion

                        #region Create profile view
                        #region Calculate point
                        Point3d insertionPoint = new Point3d(
                            selectedPoint.X,
                            selectedPoint.Y + index * -200,
                            0
                        );
                        #endregion

                        //oid pvId = ProfileView.Create(alignment.ObjectId, insertionPoint,
                        //    $"{alignment.Name}_PV", profileViewBandSetStyleId, profileViewStyleId);

                        MultipleProfileViewsCreationOptions mpvco =
                            new MultipleProfileViewsCreationOptions();
                        mpvco.DrawOrder = ProfileViewPlotType.ByRows;
                        mpvco.GapBetweenViewsInColumn = 100;
                        mpvco.GapBetweenViewsInRow = 100;
                        mpvco.LengthOfEachView = 200;
                        mpvco.MaxViewInRowOrColumn = 50;
                        mpvco.StartCorner = ProfileViewStartCornerType.LowerLeft;

                        //Naming format of created multiple PVs
                        //j = row, k = col
                        // {AlignmentName}_PV (jk)
                        ObjectIdCollection mPvIds = ProfileView.CreateMultiple(
                            alignment.ObjectId,
                            insertionPoint,
                            $"{alignment.Name}_PV",
                            profileViewBandSetStyleId,
                            profileViewStyleId,
                            mpvco
                        );

                        index++;
                        #endregion

                        #region Create ler data

                        //createlerdataloop(xRefDB, alignment, surface, pvId.Go<ProfileView>(tx),
                        //                  dtKrydsninger, dtDybde, ref pNames);
                        #endregion
                    }

                    #endregion
                }
                catch (System.Exception ex)
                {
                    editor.WriteMessage("\n" + ex.ToString());
                    throw new System.Exception(ex.Message);
                }
                tx.Commit();
            }
        }

        /// <command>STAGGERLABELS, SG</command>
        /// <summary>
        /// Staggers labels (sort labels by height) in selected profile view.
        /// </summary>
        /// <category>Longitudinal Profiles</category>
        [CommandMethod("STAGGERLABELS")]
        [CommandMethod("SG")]
        public void staggerlabels()
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database localDb = docCol.MdiActiveDocument.Database;
            Editor editor = docCol.MdiActiveDocument.Editor;
            Document doc = docCol.MdiActiveDocument;
            CivilDocument civilDoc = Autodesk
                .Civil
                .ApplicationServices
                .CivilApplication
                .ActiveDocument;

            using (Transaction tx = localDb.TransactionManager.StartTransaction())
            {
                try
                {
                    #region Get the selection set of all objects and profile view
                    PromptSelectionOptions pOptions = new PromptSelectionOptions();
                    PromptSelectionResult sSetResult = editor.GetSelection(pOptions);
                    if (sSetResult.Status != PromptStatus.OK)
                        return;
                    HashSet<Entity> allEnts = sSetResult
                        .Value.GetObjectIds()
                        .Select(e => e.Go<Entity>(tx))
                        .ToHashSet();
                    #endregion

                    #region Setup styles
                    LabelStyleCollection stc = civilDoc
                        .Styles
                        .LabelStyles
                        .ProjectionLabelStyles
                        .ProfileViewProjectionLabelStyles;

                    Oid profileProjection_RIGHT_Style = Oid.Null;
                    Oid profileProjection_LEFT_Style = Oid.Null;

                    try
                    {
                        profileProjection_RIGHT_Style = stc["PROFILE PROJECTION RIGHT"];
                    }
                    catch (System.Exception)
                    {
                        editor.WriteMessage($"\nPROFILE PROJECTION RIGHT style missing!");
                        tx.Abort();
                        return;
                    }

                    try
                    {
                        profileProjection_LEFT_Style = stc["PROFILE PROJECTION LEFT"];
                    }
                    catch (System.Exception)
                    {
                        editor.WriteMessage($"\nPROFILE PROJECTION LEFT style missing!");
                        tx.Abort();
                        return;
                    }
                    #endregion

                    #region Choose left or right orientation

                    string AskToChooseDirection(Editor locEd)
                    {
                        const string kwd1 = "Right";
                        const string kwd2 = "Left";
                        PromptKeywordOptions pKeyOpts2 = new PromptKeywordOptions("");
                        pKeyOpts2.Message = "\nChoose next label direction: ";
                        pKeyOpts2.Keywords.Add(kwd1);
                        pKeyOpts2.Keywords.Add(kwd2);
                        pKeyOpts2.AllowNone = true;
                        pKeyOpts2.Keywords.Default = kwd1;
                        PromptResult locpKeyRes2 = locEd.GetKeywords(pKeyOpts2);
                        return locpKeyRes2.StringResult;
                    }
                    #endregion

                    bool dirRight = AskToChooseDirection(editor) == "Right";

                    #region Labels
                    HashSet<ProfileProjectionLabel> unSortedLabels =
                        new HashSet<ProfileProjectionLabel>();

                    foreach (Entity ent in allEnts)
                        if (ent is ProfileProjectionLabel label)
                            unSortedLabels.Add(label);

                    ProfileProjectionLabel[] labels;

                    if (dirRight)
                    {
                        labels = unSortedLabels.OrderByDescending(x => x.LabelLocation.X).ToArray();
                    }
                    else
                    {
                        labels = unSortedLabels.OrderBy(x => x.LabelLocation.X).ToArray();
                    }

                    for (int i = 0; i < labels.Length - 1; i++)
                    {
                        ProfileProjectionLabel firstLabel = labels[i];
                        ProfileProjectionLabel secondLabel = labels[i + 1];

                        Point3d firstLocationPoint = firstLabel.LabelLocation;
                        Point3d secondLocationPoint = secondLabel.LabelLocation;

                        double firstAnchorDimensionInMeters =
                            firstLabel.DimensionAnchorValue * 250 + 0.0625;

                        double locationDelta = firstLocationPoint.Y - secondLocationPoint.Y;

                        double secondAnchorDimensionInMeters =
                            (locationDelta + firstAnchorDimensionInMeters + 0.75) / 250;

                        Oid styleId = dirRight
                            ? profileProjection_RIGHT_Style
                            : profileProjection_LEFT_Style;

                        //Handle first label
                        if (i == 0)
                        {
                            firstLabel.CheckOrOpenForWrite();
                            firstLabel.StyleId = styleId;
                        }

                        secondLabel.CheckOrOpenForWrite();
                        secondLabel.DimensionAnchorValue = secondAnchorDimensionInMeters;
                        secondLabel.StyleId = styleId;
                        secondLabel.DowngradeOpen();

                        //editor.WriteMessage($"\nAnchorDimensionValue: {firstLabel.DimensionAnchorValue}.");
                    }
                    #endregion
                }
                catch (System.Exception ex)
                {
                    editor.WriteMessage("\n" + ex.Message);
                    tx.Abort();
                    return;
                }
                tx.Commit();
            }
        }

        /// <command>STAGGERLABELSALL, SGALL</command>
        /// <summary>
        /// Staggers labels (sort labels by height) in all profile views.
        /// </summary>
        /// <category>Longitudinal Profiles</category>
        [CommandMethod("STAGGERLABELSALL")]
        [CommandMethod("SGALL")]
        public void staggerlabelsall()
        {
            staggerlabelsallmethod();
        }

        public void staggerlabelsallmethod(Database db = default, HashSet<Oid> pvs = null)
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database localDb = db ?? docCol.MdiActiveDocument.Database;
            Editor editor = docCol.MdiActiveDocument.Editor;
            Document doc = docCol.MdiActiveDocument;
            CivilDocument civilDoc = CivilDocument.GetCivilDocument(localDb);

            using (Transaction tx = localDb.TransactionManager.StartTransaction())
            {
                try
                {
                    LabelStyleCollection stc = civilDoc
                        .Styles
                        .LabelStyles
                        .ProjectionLabelStyles
                        .ProfileViewProjectionLabelStyles;

                    Oid profileProjection_RIGHT_Style = Oid.Null;
                    Oid profileProjection_LEFT_Style = Oid.Null;

                    HashSet<string> stylesToImport = new HashSet<string>();

                    if (!stc.Contains("PROFILE PROJECTION RIGHT v2"))
                        stylesToImport.Add("PROFILE PROJECTION RIGHT v2");

                    if (!stc.Contains("PROFILE PROJECTION LEFT v2"))
                        stylesToImport.Add("PROFILE PROJECTION LEFT v2");

                    if (stylesToImport.Count > 0)
                        importcivilstyles();
                }
                catch (System.Exception ex)
                {
                    prdDbg(ex);
                    tx.Abort();
                    return;
                }
                tx.Commit();
            }

            using (Transaction tx = localDb.TransactionManager.StartTransaction())
            {
                try
                {
                    if (pvs == null)
                        pvs = localDb.HashSetIdsOfType<ProfileView>();
                    HashSet<ProfileProjectionLabel> labelsSet =
                        localDb.HashSetOfType<ProfileProjectionLabel>(tx);

                    #region Setup styles
                    LabelStyleCollection stc = civilDoc
                        .Styles
                        .LabelStyles
                        .ProjectionLabelStyles
                        .ProfileViewProjectionLabelStyles;

                    Oid profileProjection_RIGHT_Style = Oid.Null;
                    Oid profileProjection_LEFT_Style = Oid.Null;

                    HashSet<string> stylesToImport = new HashSet<string>();

                    if (!stc.Contains("PROFILE PROJECTION RIGHT v2"))
                        throw new System.Exception(
                            "\"PROFILE PROJECTION RIGHT v2\" does not exist in current drawing!"
                        );

                    if (!stc.Contains("PROFILE PROJECTION LEFT v2"))
                        throw new System.Exception(
                            "\"PROFILE PROJECTION LEFT v2\" does not exist in current drawing!"
                        );

                    profileProjection_RIGHT_Style = stc["PROFILE PROJECTION RIGHT v2"];
                    profileProjection_LEFT_Style = stc["PROFILE PROJECTION LEFT v2"];
                    #endregion

                    #region Labels
                    Extents3d extents = default;

                    IEnumerable<ProfileProjectionLabel> labelsInView;

                    try
                    {
                        labelsInView = labelsSet.Where(
                            x => extents.IsPointInsideXY(x.LabelLocation));
                    }
                    catch (System.Exception ex)
                    {

                        throw;
                    }

                    Oid rightStyleId = profileProjection_RIGHT_Style;
                    Oid leftStyleId = profileProjection_LEFT_Style;

                    var pm = new ProgressMeter();
                    pm.Start("Staggering labels...");
                    pm.SetLimit(pvs.Count);
                    foreach (var pv in pvs.Select(x => x.Go<ProfileView>(tx)))
                    {
                        ProfileProjectionLabel[] allLabels;
                        extents = pv.GeometricExtents;
                        allLabels = labelsInView.OrderBy(x => x.LabelLocation.X).ToArray();

                        //split allLabels into two arrays with exactly half elements in each
                        //left array is ordered by X ascending
                        //right array is ordere by X descending
                        int half = allLabels.Length / 2;
                        ProfileProjectionLabel[] leftLabels = allLabels.Take(half).ToArray();
                        ProfileProjectionLabel[] rightLabels = allLabels
                            .Skip(half)
                            .OrderByDescending(x => x.LabelLocation.X)
                            .ToArray();

                        var pIds = pv.AlignmentId.Go<Alignment>(tx).GetProfileIds();
                        Profile surfaceP = default;
                        foreach (Oid oid in pIds)
                            if (oid.Go<Profile>(tx).Name.EndsWith("_surface_P"))
                                surfaceP = oid.Go<Profile>(tx);
                        if (surfaceP == null)
                            throw new System.Exception("Surface profile not found.");

                        SortLabels(leftLabels, surfaceP, leftStyleId);
                        SortLabels(rightLabels, surfaceP, rightStyleId);

                        double FirstLabelCalculateLength(ProfileProjectionLabel label, Profile sP)
                        {
                            if (sP != default)
                            {
                                //get the first label which is setting the start elevation
                                double station = 0;
                                double labelElevation = 0;
                                //Get station and elevation of label
                                pv.FindStationAndElevationAtXY(
                                    label.LabelLocation.X,
                                    label.LabelLocation.Y,
                                    ref station,
                                    ref labelElevation
                                );
                                //Update elevation to be that of surface
                                double surfaceElevation = sP.ElevationAt(station);
                                double labelDepthUnderSurface =
                                    (surfaceElevation - labelElevation) * 2.5;
                                double userSpecifiedLabelHeightOverSurfaceM = 5;
                                double deltaM =
                                    labelDepthUnderSurface + userSpecifiedLabelHeightOverSurfaceM;
                                double calculatedLengthOfFirstLabel = deltaM / 250;
                                //prdDbg($"{surfaceElevation}, {labelElevation}, {labelDepthUnderSurface}, {deltaM}, {calculatedLengthOfFirstLabel}");
                                return calculatedLengthOfFirstLabel;
                            }
                            else
                                return 0;
                        }

                        void SortLabels(ProfileProjectionLabel[] labels, Profile sP, Oid styleId)
                        {
                            if (labels.Length < 1)
                                return;
                            double calculatedLengthOfFirstLabel = FirstLabelCalculateLength(
                                labels[0],
                                sP
                            );

                            if (labels.Length == 1)
                            {
                                ProfileProjectionLabel label = labels.First();
                                label.CheckOrOpenForWrite();
                                label.DimensionAnchorValue = calculatedLengthOfFirstLabel;
                                label.StyleId = styleId;
                            }

                            for (int i = 0; i < labels.Length - 1; i++)
                            {
                                ProfileProjectionLabel firstLabel = labels[i];
                                ProfileProjectionLabel secondLabel = labels[i + 1];
                                secondLabel.CheckOrOpenForWrite();
                                secondLabel.StyleId = styleId;
                                //Handle first label
                                if (i == 0)
                                {
                                    firstLabel.CheckOrOpenForWrite();
                                    firstLabel.DimensionAnchorValue = calculatedLengthOfFirstLabel;
                                    firstLabel.StyleId = styleId;
                                }

                                Point3d firstLocationPoint = firstLabel.LabelLocation;
                                Point3d secondLocationPoint = secondLabel.LabelLocation;

                                //secondLabel.GeometricExtents.DrawExtents(localDb);
                                //Check to see if extents overlap
                                double secondAnchorDimensionInMeters = 0;
                                if (
                                    !secondLabel
                                        .GeometricExtents.ToExtents2d()
                                        .IsOverlapping(firstLabel.GeometricExtents.ToExtents2d())
                                )
                                { //Labels do not overlap, get length from surface
                                    secondAnchorDimensionInMeters = FirstLabelCalculateLength(
                                        secondLabel,
                                        sP
                                    );
                                }
                                else
                                { //Labels overlap, get length from previous
                                    double firstAnchorDimensionInMeters =
                                        firstLabel.DimensionAnchorValue * 250 + 0.0625;
                                    double locationDelta =
                                        firstLocationPoint.Y - secondLocationPoint.Y;
                                    secondAnchorDimensionInMeters =
                                        (locationDelta + firstAnchorDimensionInMeters + 0.75) / 250;
                                }

                                secondLabel.DimensionAnchorValue = secondAnchorDimensionInMeters;
                                secondLabel.DowngradeOpen();

                                //editor.WriteMessage($"\nAnchorDimensionValue: {firstLabel.DimensionAnchorValue}.");
                            }
                        }
                        pm.MeterProgress();
                        System.Windows.Forms.Application.DoEvents();
                    }
                    pm.Stop();
                    #endregion
                }
                catch (System.Exception ex)
                {
                    prdDbg(ex);
                    tx.Abort();
                    return;
                }
                tx.Commit();
            }
        }

        #region NDHPPLREPLACE — replace Civil ProfileProjectionLabels with NPPLs
        // The de-cluttering placement of NPPLs (NorsynProjectionProfileLabel) lives
        // here as user-driven "manipulation" code; the demand-loaded machinery
        // (object factory + live refresh) lives in the standalone
        // NorsynProjectionProfileLabelManaged runtime in the NorsynDrawingTools repo.
        // This command reads Civil (which the native C++ cannot), builds an NPPL per
        // ProfileProjectionLabel, and spreads them so the text columns don't overlap
        // and the leaders don't cross (NPPLPlacement). The runtime then self-discovers
        // the new labels and keeps them in sync — no reactor attach needed.

        // A label's text baseline sits this far (in elevation) above the surface
        // (top) profile at its station. Labels follow the terrain: each interaction
        // COMPONENT gets its own shelf at this clearance above the component's
        // highest surface point, lifted only if that component's leader ladder needs
        // the room (see NpplPlaceAll + NPPLPlacement.PlaceView).
        private const double NpplSurfaceClearance = 0.35;
        private const double NpplDefaultTextSizeMm = 1.5;
        // Readability gap added to the text-column thickness when spreading labels.
        private const double NpplReadabilityGap = 0.2;

        private static bool s_npplFactoriesReady;

        // Inputs the placement pass needs for one created label (gathered while Civil
        // is read in pass 1, consumed in the placement pass).
        private readonly struct NpplPlaceInput
        {
            public readonly Oid NpplId;
            public readonly Oid ViewId;
            public readonly double P0x;          // projection x in the view (leader anchor)
            public readonly double P0y;          // projection y (top of the leader)
            public readonly double ShelfYCand;   // surface+clearance view-y (shelf candidate)
            public readonly double TextLen;      // measured text length (column height)
            public NpplPlaceInput(Oid npplId, Oid viewId, double p0x, double p0y, double shelfYCand, double textLen)
            { NpplId = npplId; ViewId = viewId; P0x = p0x; P0y = p0y; ShelfYCand = shelfYCand; TextLen = textLen; }
        }

        /// <command>NDHPPLREPLACE</command>
        /// <summary>
        /// Replaces every Civil 3D ProfileProjectionLabel in model space with a
        /// NorsynProjectionProfileLabel (NPPL), de-cluttered so the vertical text
        /// columns don't overlap and the 4-point leaders don't cross.
        /// </summary>
        /// <category>Longitudinal Profiles</category>
        [CommandMethod("NDHPPLREPLACE")]
        public void ndhpplreplace()
        {
            // Load the proxy-only NorsynProjectionProfileLabel dbx BEFORE any NPPL type
            // is touched. This method must not reference NPPL interop types directly: the
            // JIT loads a method's referenced assemblies on entry, and the interop cannot
            // load until its dbx is present. All NPPL usage lives in NpplRun (separate
            // method, JITted only after EnsureLoaded has loaded the dbx).
            Norsyn.OnDemandLoading.NorsynProjectionProfileLabelLoader.EnsureLoaded();
            // Project/etape selection (auto-detected from the drawing filename) — needed to
            // open the Fremtid plan drawing where the pipe DN data lives. Null => cancelled.
            var dro = DataReferencesOptions.Create();
            if (dro == null) return;
            NpplRun(eraseOriginals: true, limit: 0, dro);
        }

        private static void NpplRun(bool eraseOriginals, int limit, DataReferencesOptions dro)
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            Database db = doc.Database;
            Editor ed = doc.Editor;
            NpplEnsureFactories();

            int total = 0, made = 0, failed = 0;
            var created = new List<NpplPlaceInput>();
            double modelHeight = NpplModelTextHeight(db);   // text column thickness (annotative)

            // Pass 1: create the NPPLs (reads Civil). Each label is created with caches
            // set but NOT yet placed — the placement pass below assigns the text position.
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                var ms = (BlockTableRecord)tr.GetObject(
                    SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForWrite);

                var pplIds = new List<Oid>();
                foreach (Oid id in ms)
                    if (id.ObjectClass.Name == "AeccDbProfileProjectionLabel")
                        pplIds.Add(id);
                total = pplIds.Count;

                foreach (Oid pid in pplIds)
                {
                    if (limit > 0 && made >= limit) break;
                    try
                    {
                        NpplPlaceInput? item = NpplCreateFor(tr, ms, pid, modelHeight);
                        if (item.HasValue)
                        {
                            made++; created.Add(item.Value);
                            if (eraseOriginals)
                                ((Entity)tr.GetObject(pid, OpenMode.ForWrite)).Erase();
                        }
                        else failed++;
                    }
                    catch (System.Exception ex)
                    {
                        failed++;
                        ed.WriteMessage($"\n  {pid.Handle}: {ex.Message}");
                    }
                }
                tr.Commit();
            }

            // Pass 1b: convert DRISizeChangeAnno component blocks into static, TOP-anchored
            // German NPPLs. Appends to `created` so the placement pass below de-clutters them
            // together with the projection labels. Never lets a failure abort the projection run.
            int blockMade = 0, blockSkipped = 0;
            try { blockMade = NpplBlockPass(db, dro, created, modelHeight, out blockSkipped); }
            catch (System.Exception ex) { ed.WriteMessage($"\nNDHPPL block pass failed: {ex.Message}"); }

            // Pass 1.5: de-clutter. Group by ProfileView and run the placement.
            NpplPlaceAll(db, created, modelHeight);

            // No reactor-attach pass: the standalone NorsynProjectionProfileLabelManaged
            // runtime self-discovers the newly-appended NPPLs (SourceWatcher's
            // ObjectAppended marks the source map stale) and keeps them in sync via the
            // database channel. The old per-object AttachReactors path was removed when
            // NPPL was split into its own vertical.

            ed.WriteMessage(
                $"\nNDHPPL: total={total} created={made} failed={failed} " +
                $"erased={(eraseOriginals ? made : 0)} " +
                $"blockLabels={blockMade} blockSkipped={blockSkipped}\n");
        }

        // Build one NPPL from a Civil ProfileProjectionLabel. Sets the caches and a
        // provisional (directly-above) text position; the real text position is
        // assigned by the placement pass. Returns the placement inputs, or null if the
        // label has no usable CogoPoint/ProfileView.
        private static NpplPlaceInput? NpplCreateFor(Transaction tr, BlockTableRecord ms, Oid pplId,
                                                     double modelHeight)
        {
            var ppl = (ProfileProjectionLabel)tr.GetObject(pplId, OpenMode.ForRead);
            if (ppl.ProjectionSourceId.IsNull || ppl.ViewId.IsNull) return null;
            if (ppl.ProjectionSourceId.ObjectClass.Name != "AeccDbCogoPoint") return null;

            var cp = (CogoPoint)tr.GetObject(ppl.ProjectionSourceId, OpenMode.ForRead);
            var pv = (ProfileView)tr.GetObject(ppl.ViewId, OpenMode.ForRead);
            var al = (Alignment)tr.GetObject(pv.AlignmentId, OpenMode.ForRead);

            // Projection location P0 = (station, point elevation) mapped to the view.
            double sta = 0, off = 0;
            al.StationOffset(cp.Location.X, cp.Location.Y, ref sta, ref off);
            double px = 0, py = 0;
            pv.FindXYAtStationAndElevation(sta, cp.Location.Z, ref px, ref py);
            var p0 = new Point3d(px, py, 0);

            // Shelf candidate: NpplSurfaceClearance above the surface (top) profile here.
            double surf = NpplSurfaceElevation(tr, al, sta);
            double tx = px, ty = py + NpplSurfaceClearance;
            if (!double.IsNaN(surf))
                pv.FindXYAtStationAndElevation(sta, surf + NpplSurfaceClearance, ref tx, ref ty);

            string desc = cp.RawDescription ?? string.Empty;

            var nppl = new Npp
            {
                CogoPointId = ppl.ProjectionSourceId,
                ProfileViewId = ppl.ViewId,
                Description = desc,
                ProjectionLocation = p0,
                Elevation = cp.Location.Z,   // initial cache; runtime keeps it in sync
                TextPosition = new Point3d(px, ty, 0),   // provisional; placed below
                MiddleSegmentElevation = (py + ty) * 0.5,
                TextSizeMm = NpplDefaultTextSizeMm,
            };

            var ent = (Entity)nppl;
            ms.AppendEntity(ent);
            tr.AddNewlyCreatedDBObject(ent, true);
            ent.LayerId = ppl.LayerId;   // inherit layer from the projection
            ent.Color = ppl.Color;       // inherit colour (ByLayer / explicit)
            // children built by the placement pass (after the final text position)

            return new NpplPlaceInput(ent.ObjectId, ppl.ViewId, px, py, ty, NpplMeasureTextWidth(desc, modelHeight));
        }

        // De-clutter every created label: group by ProfileView, then place each
        // view in ONE global solve. X-spread and the shoulder ladder are solved over
        // the whole view at once, and labels are grouped by interaction component so
        // each component follows the terrain on its own shelf. Columns never overlap
        // and leaders never cross (see NPPLPlacement.PlaceView).
        private static void NpplPlaceAll(Database db, List<NpplPlaceInput> items, double modelHeight)
        {
            if (items.Count == 0) return;
            double gap = modelHeight + NpplReadabilityGap;

            var byView = new Dictionary<Oid, List<NpplPlaceInput>>();
            foreach (NpplPlaceInput it in items)
            {
                if (!byView.TryGetValue(it.ViewId, out var list))
                    byView[it.ViewId] = list = new List<NpplPlaceInput>();
                list.Add(it);
            }

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                foreach (var kv in byView)
                {
                    if (tr.GetObject(kv.Key, OpenMode.ForRead) is not ProfileView pv) continue;
                    var bounds = ((Entity)pv).GeometricExtents;
                    double lo = bounds.MinPoint.X + modelHeight;
                    double hi = bounds.MaxPoint.X - modelHeight;

                    // sort by projection x (== station order) -> non-crossing order
                    var ordered = kv.Value.OrderBy(p => p.P0x).ToList();
                    int n = ordered.Count;

                    var p0x = new double[n];
                    var p0y = new double[n];
                    var shelfY = new double[n];
                    for (int i = 0; i < n; i++)
                    {
                        p0x[i] = ordered[i].P0x;
                        p0y[i] = ordered[i].P0y;
                        shelfY[i] = ordered[i].ShelfYCand;   // surface + clearance at this station
                    }

                    NPPLPlacement.Placed[] placed =
                        NPPLPlacement.PlaceView(p0x, p0y, shelfY, gap, lo, hi);

                    for (int i = 0; i < n; i++)
                    {
                        if (tr.GetObject(ordered[i].NpplId, OpenMode.ForWrite) is not Npp np) continue;
                        np.TextPosition = new Point3d(placed[i].X, placed[i].Baseline, 0);
                        np.MiddleSegmentElevation = placed[i].GripY;
                        np.RebuildChildren();
                    }
                }
                tr.Commit();
            }
        }

        // Annotative text column thickness = nominal mm * (DrawingUnits/PaperUnits).
        private static double NpplModelTextHeight(Database db)
        {
            double mm = NpplDefaultTextSizeMm;
            try
            {
                var cs = db.Cannoscale;
                if (cs != null && cs.PaperUnits > 0)
                    return mm * (cs.DrawingUnits / cs.PaperUnits);
            }
            catch { /* fall through to nominal */ }
            return mm;
        }

        // Length of the description rendered at the model height (vertical extent of
        // the rotated text column). Informational; the column thickness drives spacing.
        private static double NpplMeasureTextWidth(string text, double height)
        {
            if (string.IsNullOrEmpty(text)) return 0.0;
            try
            {
                using (var t = new DBText { TextString = text, Height = height, Position = Point3d.Origin })
                {
                    var e = t.GeometricExtents;
                    return e.MaxPoint.X - e.MinPoint.X;
                }
            }
            catch { return text.Length * height * 0.6; }
        }

        // The "surface" profile = the topmost profile at this station. Max elevation
        // across the alignment's profiles; NaN if none is evaluable here.
        private static double NpplSurfaceElevation(Transaction tr, Alignment al, double sta)
        {
            double best = double.NaN;
            foreach (Oid pid in al.GetProfileIds())
            {
                try
                {
                    var prof = (Profile)tr.GetObject(pid, OpenMode.ForRead);
                    double e = prof.ElevationAt(sta);
                    if (double.IsNaN(best) || e > best) best = e;
                }
                catch { /* station outside this profile's range */ }
            }
            return best;
        }

        // ===================== DRISizeChangeAnno -> German NPPL =====================
        // The component-annotation blocks (DRISizeChangeAnno, attr LEFTSIZE) are turned into
        // static NPPLs: anchored to the TOP profile at the block's station, text translated
        // Danish->German with the pipe DN filled in. These labels carry NO source ids
        // (CogoPointId/ProfileViewId both null) so the live runtime never touches them.

        // One label to create (a group of overlapping identical blocks collapses to one).
        private sealed class NpplBlockGroup
        {
            public Oid ViewId;              // local ProfileView (for the shared placement pass)
            public Oid TopProfileId;        // TOP profile the label follows (soft source for the NPPL)
            public double TopElevation;     // TOP profile elevation at Station (real-world, initial cache)
            public string ViewAlignment;    // alignment name (== pipeline name in the network)
            public double Station;          // block station in the view
            public Point3d Anchor;          // P0 on the TOP profile (leader end)
            public double ShelfY;           // view-Y a bit above TOP (shelf candidate)
            public Oid LayerId;             // inherited from the source block
            public string Left = "";        // LEFTSIZE (component type text, or "DN nnn")
            public string Right = "";       // RIGHTSIZE (branch alignment name, for tees)
            public string SourceHandle = "";// DriSourceReference.SourceEntityHandle (empty for type B)
            public bool AtViewEnd;          // station at the view's start/end (terminal callout)
            public int Count = 1;           // #overlapping identical blocks (enkelt pair -> 2)
            public readonly List<Oid> BlockIds = new();
            public string German;           // resolved text; null => suppress (no label)
        }

        private static readonly Regex s_npplBareDnRx =
            new(@"^DN\s*\d+$", RegexOptions.Compiled);
        private static readonly Regex s_npplSizeTailRx =
            new(@"(?<dn>\d+)$", RegexOptions.Compiled);
        private static readonly Regex s_npplLBendRx =
            new(@"^Præisoleret bøjning, L\s*([\d.,]+)x([\d.,]+)\s*m,\s*V\s*([\d.,]+)°?$",
                RegexOptions.Compiled);

        // Convert DRISizeChangeAnno blocks to NPPLs. Appends the created labels' placement
        // inputs to `created`; returns the number of labels made (out: number skipped).
        private static int NpplBlockPass(Database db, DataReferencesOptions dro,
                                         List<NpplPlaceInput> created, double modelHeight,
                                         out int skipped)
        {
            skipped = 0;
            PropertySetManager.UpdatePropertySetDefinition(
                db, PSetDefs.DefinedSets.DriSourceReference);

            // ---- Phase 1: read local geometry, assign blocks to views, group overlaps ----
            var groups = new List<NpplBlockGroup>();
            using (Transaction tx = db.TransactionManager.StartTransaction())
            {
                var psmSrc = new PropertySetManager(db, PSetDefs.DefinedSets.DriSourceReference);
                var srcDef = new PSetDefs.DriSourceReference();

                // profile views + their alignment / TOP profile / buffered bbox / station span
                var views = new List<(Oid id, Extents3d ext, string aln, Profile top,
                                      Alignment al, ProfileView pv, double stStart, double stEnd)>();
                var ms = (BlockTableRecord)tx.GetObject(
                    SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
                foreach (Oid id in ms)
                {
                    if (id.ObjectClass.Name != "AeccDbGraphProfile") continue;
                    var pv = (ProfileView)tx.GetObject(id, OpenMode.ForRead);
                    var al = (Alignment)tx.GetObject(pv.AlignmentId, OpenMode.ForRead);
                    Profile top = al.GetProfileIds().Cast<Oid>()
                        .Select(pid => (Profile)tx.GetObject(pid, OpenMode.ForRead))
                        .FirstOrDefault(p => p.Name.ToUpper().Contains("TOP"));
                    Extents3d ext;
                    try { ext = ((Entity)pv).GetBufferedXYGeometricExtents(10.0); }
                    catch { continue; }
                    views.Add((id, ext, al.Name, top, al, pv, pv.StationStart, pv.StationEnd));
                }

                var recs = new List<NpplBlockGroup>();
                foreach (Oid id in ms)
                {
                    if (id.ObjectClass.Name != "AcDbBlockReference") continue;
                    var br = (BlockReference)tx.GetObject(id, OpenMode.ForRead);
                    if (br.RealName() != "DRISizeChangeAnno") continue;

                    string left = "", right = "";
                    foreach (Oid aid in br.AttributeCollection)
                    {
                        if (tx.GetObject(aid, OpenMode.ForRead) is not AttributeReference ar) continue;
                        if (ar.Tag == "LEFTSIZE") left = ar.TextString ?? "";
                        else if (ar.Tag == "RIGHTSIZE") right = ar.TextString ?? "";
                    }

                    Point3d pos = br.Position;
                    var hit = views.FirstOrDefault(v => v.ext.IsPointInsideXY(pos));
                    if (hit.pv == null) { skipped++; continue; }

                    double sta = double.NaN, elev = 0;
                    try { hit.pv.FindStationAndElevationAtXY(pos.X, pos.Y, ref sta, ref elev); }
                    catch { }
                    if (double.IsNaN(sta)) { skipped++; continue; }

                    // TOP anchor P0 (skip if no TOP or station outside its range)
                    if (hit.top == null) { skipped++; continue; }
                    double topElev; try { topElev = hit.top.ElevationAt(sta); } catch { skipped++; continue; }

                    // P0 follows the pipe profile at topElev (typically BELOW ground).
                    // The text shelf must sit above the GROUND SURFACE, not above the
                    // pipe — otherwise the label lands below the surface. Surface =
                    // highest profile at this station (same rule the cogo path uses).
                    double surfElev = NpplSurfaceElevation(tx, hit.al, sta);
                    double shelfElev = double.IsNaN(surfElev)
                        ? topElev : System.Math.Max(surfElev, topElev);

                    double ax = 0, ay = 0, sx = 0, shelfY = 0;
                    hit.pv.FindXYAtStationAndElevation(sta, topElev, ref ax, ref ay);
                    hit.pv.FindXYAtStationAndElevation(sta, shelfElev + NpplSurfaceClearance, ref sx, ref shelfY);

                    string src = "";
                    try { src = psmSrc.ReadPropertyString(br, srcDef.SourceEntityHandle) ?? ""; }
                    catch { }

                    double endTol = 0.5;
                    bool atEnd = sta <= hit.stStart + endTol || sta >= hit.stEnd - endTol;

                    var r = new NpplBlockGroup
                    {
                        ViewId = hit.id,
                        TopProfileId = hit.top.ObjectId,
                        TopElevation = topElev,
                        ViewAlignment = hit.aln,
                        Station = sta,
                        Anchor = new Point3d(ax, ay, 0),
                        ShelfY = shelfY,
                        LayerId = br.LayerId,
                        Left = left,
                        Right = right,
                        SourceHandle = src,
                        AtViewEnd = atEnd,
                    };
                    r.BlockIds.Add(id);
                    // stash the extents on the first block id via a parallel dict below
                    s_npplExt[id] = SafeExt(br);
                    recs.Add(r);
                }

                // cluster: same view + identical LEFTSIZE + overlapping bbox -> one group
                foreach (var byView in recs.GroupBy(r => r.ViewId))
                    foreach (var byLeft in byView.GroupBy(r => r.Left))
                    {
                        var list = byLeft.ToList();
                        var used = new bool[list.Count];
                        for (int i = 0; i < list.Count; i++)
                        {
                            if (used[i]) continue;
                            var g = list[i]; used[i] = true;
                            Extents3d gi = s_npplExt[g.BlockIds[0]];
                            for (int j = i + 1; j < list.Count; j++)
                            {
                                if (used[j]) continue;
                                if (NpplXYOverlap(gi, s_npplExt[list[j].BlockIds[0]]))
                                { g.BlockIds.Add(list[j].BlockIds[0]); g.Count++; used[j] = true; }
                            }
                            groups.Add(g);
                        }
                    }
                tx.Commit();
            }
            s_npplExt.Clear();
            if (groups.Count == 0) return 0;

            // ---- Phase 2: resolve DN + German text via the Fremtid plan drawing ----
            DataManager dm = new(dro);
            using (Database fremDb = dm.Fremtid())
            using (Transaction fremTx = fremDb.TransactionManager.StartTransaction())
            using (Database alDb = dm.Alignments())
            using (Transaction alTx = alDb.TransactionManager.StartTransaction())
            {
                var ents = fremDb.GetFjvEntities(fremTx);
                var map = new Dictionary<string, Entity>();
                foreach (var e in ents) map[e.Handle.ToString()] = e;

                // Every DN is now read off the annotation/source block itself. The network
                // survives for exactly one thing: telling Enkelt from Twin at a reducer, so
                // the label can say "2x". If it fails to build (e.g. a malformed connection
                // string on one Fremtid entity), don't lose every label — drop the "2x" and
                // carry on; all sizes stay correct.
                PipelineNetwork pn = null;
                try
                {
                    var pnTry = new PipelineNetwork();
                    pnTry.CreatePipelineNetwork(ents, alDb.HashSetOfType<Alignment>(alTx));
                    pnTry.CreatePipelineGraph();
                    pnTry.CreateSizeArrays();
                    pn = pnTry;
                }
                catch (System.Exception ex)
                { prdDbg($"NDHPPL: PipelineNetwork build failed ({ex.Message}); branch/reducer DN -> 'xx'."); }

                foreach (var g in groups)
                {
                    string german = NpplTranslate(g, map, pn, out bool forceTwoX);
                    if (german == null) { g.German = null; continue; }
                    int n = g.Count;
                    if (forceTwoX) n = System.Math.Max(n, 2);
                    if (n > 1) german = $"{n}x " + german;
                    g.German = german;
                }
                fremTx.Commit(); alTx.Commit();
            }

            // ---- Phase 3: create the NPPLs and erase the converted blocks ----
            int made = 0;
            using (Transaction tx = db.TransactionManager.StartTransaction())
            {
                var ms = (BlockTableRecord)tx.GetObject(
                    SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForWrite);
                foreach (var g in groups)
                {
                    if (g.German == null) { skipped++; continue; } // suppressed -> leave blocks
                    try
                    {
                        // Append the followed profile's elevation as ", Hö: <kote>"
                        // (same format the cogo labels use), so the label reports the
                        // pipe height at its station.
                        string german = g.German +
                            $", Hö: {g.TopElevation.ToString("#.00", danishCulture)}";

                        var nppl = new Npp
                        {
                            Description = german,
                            ProjectionLocation = g.Anchor,
                            TextPosition = new Point3d(g.Anchor.X, g.ShelfY, 0),
                            MiddleSegmentElevation = (g.Anchor.Y + g.ShelfY) * 0.5,
                            TextSizeMm = NpplDefaultTextSizeMm,
                            // Follow the TOP profile at this station: the runtime
                            // recomputes ProjectionLocation from profile.ElevationAt(Station)
                            // on every profile edit. CogoPointId stays null (profile source,
                            // not a cogo projection); Description is authored once here.
                            ProfileId = g.TopProfileId,
                            ProfileViewId = g.ViewId,
                            Station = g.Station,
                            Elevation = g.TopElevation, // initial cache; runtime keeps it in sync via ElevationAt(Station)
                        };
                        var ent = (Entity)nppl;
                        ms.AppendEntity(ent);
                        tx.AddNewlyCreatedDBObject(ent, true);
                        ent.LayerId = g.LayerId;
                        created.Add(new NpplPlaceInput(
                            ent.ObjectId, g.ViewId, g.Anchor.X, g.Anchor.Y, g.ShelfY,
                            NpplMeasureTextWidth(german, modelHeight)));
                        made++;
                        foreach (Oid bid in g.BlockIds)
                            ((Entity)tx.GetObject(bid, OpenMode.ForWrite)).Erase();
                    }
                    catch (System.Exception ex)
                    { prdDbg($"NDHPPL block '{g.Left}': {ex.Message}"); }
                }
                tx.Commit();
            }
            return made;
        }

        // Scratch map: block id -> its XY extents (filled/cleared within phase 1).
        private static readonly Dictionary<Oid, Extents3d> s_npplExt = new();
        private static Extents3d SafeExt(Entity e)
        { try { return e.GeometricExtents; } catch { var p = ((BlockReference)e).Position; return new Extents3d(p, p); } }
        private static bool NpplXYOverlap(Extents3d a, Extents3d b) =>
            a.MinPoint.X <= b.MaxPoint.X && a.MaxPoint.X >= b.MinPoint.X &&
            a.MinPoint.Y <= b.MaxPoint.Y && a.MaxPoint.Y >= b.MinPoint.Y;

        // Danish LEFTSIZE -> German (DN filled from the source component / network).
        // Returns null to suppress (empty text, or a terminal size callout at a view end).
        private static string NpplTranslate(NpplBlockGroup g, Dictionary<string, Entity> map,
                                            PipelineNetwork pn, out bool forceTwoX)
        {
            forceTwoX = false;
            string left = (g.Left ?? "").Trim();
            if (left.Length == 0) return null;

            // Type B: bare "DN nnn" — reducer (mid) or terminal callout (start/end -> ignore).
            // CREATEDETAILING stamps the whole transition onto the annotation block itself:
            // LEFTSIZE = the size BEFORE the change, RIGHTSIZE = the size AFTER, both taken
            // from consecutive SizeArray entries, so they are already in station order.
            // (These blocks carry no source reference — the size array, not a component
            // block, is what produced them.)
            if (s_npplBareDnRx.IsMatch(left))
            {
                if (g.AtViewEnd) return null;
                forceTwoX = NpplIsEnkeltAt(pn, g.ViewAlignment, g.Station);
                return $"Reduzierungen DN {NpplDn(NpplSizeTextDN(left))}/" +
                       $"{NpplDn(NpplSizeTextDN(g.Right))}";
            }

            // Type A: main DN from the source component block (DN1).
            int mainDn = NpplSourceDN(g.SourceHandle, map, DynamicProperty.DN1);
            string dn = NpplDn(mainDn);

            var mL = s_npplLBendRx.Match(left);
            if (mL.Success)
                return $"Bogen DN {dn}, L.{NpplComma(mL.Groups[1].Value)}x" +
                       $"{NpplComma(mL.Groups[2].Value)} m, W. {NpplComma(mL.Groups[3].Value)}°";

            // Branch DN comes off the SAME source block (DN2) — a tee's dynamic "Type"
            // property already carries both sizes ("200x50"), so no graph walk is needed.
            string Branch() => NpplDn(NpplSourceDN(g.SourceHandle, map, DynamicProperty.DN2));

            switch (left)
            {
                case "Endebund": return "Klöpperboden + Endmuffe";
                case "Præisoleret bøjning, 90gr": return $"90°-Bogen DN {dn}";
                case "Kedelrørsbøjning": return $"Stahlrohrbogen DN {dn}";
                case "Kedelrørsbøjning, vertikal":
                    {
                        // Only the plain BØJN KDLR VERT gets an angle callout — VERT 45 and
                        // VERT 5D share this CSV Type but keep the generic German wording.
                        if (NpplSourceBlockName(g.SourceHandle, map) == "BØJN KDLR VERT")
                        {
                            string vinkel = NpplSourceVinkel(g.SourceHandle, map);
                            if (vinkel != null) return $"{vinkel}° Stahlrohrbögen DN {dn}";
                        }
                        return $"Vertikaler Stahlrohrbogen DN {dn}";
                    }
                case "Afgrening med spring": return $"45° T-Abzweig DN{dn}/{Branch()}";
                case "Lige afgrening": return $"Senkrecht-Abzweig DN{dn}/{Branch()}";
                case "Parallelafgrening":
                case "Afgrening, parallel": return $"Parallel-Abzweig DN {dn}/{Branch()}";
                case "Afgreningsstuds": return $"Anbohrung DN {dn}/{Branch()}";
                // Unreachable with the current detailing commands — both CREATEDETAILING and
                // CREATEDETAILINGPRELIMINARY skip Reduktion component blocks, so a reducer
                // only ever reaches us as the Type B size-change block above. Kept for
                // legacy drawings; DN1/DN2 come off the source block (the CSV normalises
                // which end is which per block version).
                case "Reduktion":
                    {
                        forceTwoX = NpplIsEnkeltAt(pn, g.ViewAlignment, g.Station);
                        return $"Reduzierungen DN {dn}/" +
                               $"{NpplDn(NpplSourceDN(g.SourceHandle, map, DynamicProperty.DN2))}";
                    }
                case "Engangsventil": return $"Einmalkugelhahn DN {dn}";
                // Both valve types read "Erdeinbau-Kugelhahn" in DE — the vent
                // ("mit Entlüftung") is not called out on the German drawings.
                case "Præisoleret ventil":
                case "Præventil med udluftning": return $"Erdeinbau-Kugelhahn DN {dn}";
                default:
                    prdDbg($"NDHPPL: no German mapping for LEFTSIZE '{left}' — kept as-is.");
                    return left;
            }
        }

        private static string NpplComma(string s) => (s ?? "").Replace('.', ',');
        private static string NpplDn(int dn) => dn > 0 ? dn.ToString() : "xx";

        // DN read directly off the source FJV component block via the CSV component table:
        // DN1 = main/run size, DN2 = branch size. For every tee/afgrening row both columns
        // resolve to the block's dynamic "Type" property ("200x50"), so the component itself
        // is the authority on its branch size. Returns 0 when unreadable (-> "xx").
        // The Polyline fallback (GetPipeDN) only makes sense for the main size.
        private static int NpplSourceDN(string handle, Dictionary<string, Entity> map,
                                        DynamicProperty prop)
        {
            if (string.IsNullOrWhiteSpace(handle)) return 0;
            if (!map.TryGetValue(handle.Trim(), out var ent)) return 0;
            if (ent is BlockReference br)
            {
                try { return System.Convert.ToInt32(br.ReadDynamicCsvProperty(prop, true)); }
                catch { return 0; }
            }
            if (prop != DynamicProperty.DN1) return 0;
            try { return GetPipeDN(ent); } catch { return 0; }
        }

        // Effective block name of the source FJV component (dynamic blocks report an
        // anonymous name, so RealName() is required).
        private static string NpplSourceBlockName(string handle, Dictionary<string, Entity> map)
        {
            if (string.IsNullOrWhiteSpace(handle)) return "";
            if (!map.TryGetValue(handle.Trim(), out var ent)) return "";
            return ent is BlockReference br ? br.RealName() : "";
        }

        // Bend angle in degrees, DE-formatted (comma decimal, trailing zeros trimmed).
        // The CSV Vinkel column resolves to an attribute (#GRADER) or a dynamic property
        // ($Vinkel) depending on the block version — ReadDynamicCsvProperty handles both.
        // Null when there is no readable/positive angle, so the caller can fall back.
        private static string NpplSourceVinkel(string handle, Dictionary<string, Entity> map)
        {
            if (string.IsNullOrWhiteSpace(handle)) return null;
            if (!map.TryGetValue(handle.Trim(), out var ent)) return null;
            if (ent is not BlockReference br) return null;

            string raw;
            try { raw = br.ReadDynamicCsvProperty(DynamicProperty.Vinkel) ?? ""; }
            catch { return null; }

            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var style = System.Globalization.NumberStyles.Float;
            // GRADER is hand-typed, so accept a Danish decimal comma too.
            if (!double.TryParse(raw, style, inv, out double deg) &&
                !double.TryParse(raw, style, danishCulture, out deg)) return null;
            if (deg <= 0) return null;

            return NpplComma(deg.ToString("0.##", inv));
        }

        // Trailing number of a LEFTSIZE/RIGHTSIZE size callout ("DN 150" -> 150). 0 when the
        // attribute is empty, which is how CREATEDETAILING marks the open side of a
        // start-/end-of-view callout.
        private static int NpplSizeTextDN(string sizeText)
        {
            if (string.IsNullOrWhiteSpace(sizeText)) return 0;
            var m = s_npplSizeTailRx.Match(sizeText.Trim());
            return m.Success && int.TryParse(m.Groups["dn"].Value, out int dn) ? dn : 0;
        }

        // Is the pipeline Enkelt at this station? Enkelt runs frem and retur as two separate
        // pipes, so one size change means two physical reducers but only one annotation block
        // -> the label gets a "2x" prefix. This is the ONE fact the annotation block does not
        // record, so it still needs the network; false (no prefix) when unavailable.
        private static bool NpplIsEnkeltAt(PipelineNetwork pn, string alName, double station)
        {
            var sa = pn?.GetPipeline(alName)?.PipelineSizes;
            if (sa == null || sa.Length == 0) return false;
            try { return sa.GetSizeAtStation(station).Type == PipeTypeEnum.Enkelt; }
            catch { return false; }
        }

        // Purge every NPPL from model space. The conversion pass only erases its SOURCES
        // (Civil projection labels / DRISizeChangeAnno blocks), never labels it made
        // earlier — so without this a second run stacks a whole new set of labels on top
        // of the first. RESETPROFILEVIEWS is the clean-slate step every finalization
        // starts from, which is where this belongs.
        // Kept in its own method (and with no NPPL type in its signature) so the caller's
        // JIT doesn't pull the interop in before EnsureLoaded() has loaded the dbx —
        // same rule as NpplRun. Returns the number erased.
        private static int NpplEraseAll(Database db)
        {
            NpplEnsureFactories();

            int erased = 0;
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                var ms = (BlockTableRecord)tr.GetObject(
                    SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);

                // Collect first, erase after — don't mutate the BTR while iterating it.
                var ids = new List<Oid>();
                foreach (Oid id in ms)
                    if (tr.GetObject(id, OpenMode.ForRead) is Npp) ids.Add(id);

                foreach (Oid id in ids)
                {
                    ((Entity)tr.GetObject(id, OpenMode.ForWrite)).Erase();
                    erased++;
                }
                tr.Commit();
            }
            return erased;
        }

        // Object factories aren't auto-registered when the interop is referenced (not
        // NETLOADed), so register both explicitly (idempotent; needs the dbx loaded).
        private static void NpplEnsureFactories()
        {
            if (s_npplFactoriesReady) return;
            Editor ed = Application.DocumentManager.MdiActiveDocument?.Editor;
            try { NorsynObjectsInterop.NorsynContainer.RegisterObjectFactory(); }
            catch (System.Exception e) { ed?.WriteMessage("\nNorsynContainer factory: " + e.Message); }
            try { Npp.RegisterObjectFactory(); }
            catch (System.Exception e) { ed?.WriteMessage("\nNPPL factory: " + e.Message); }
            s_npplFactoriesReady = true;
        }
        #endregion

        /// <command>SETLABELSLENGTH</command>
        /// <summary>
        /// Asks for input and sets the length of all labels in all profile views to the input value.
        /// </summary>
        /// <category>Longitudinal Profiles</category>
        [CommandMethod("SETLABELSLENGTH")]
        public void setlabelslength()
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database localDb = docCol.MdiActiveDocument.Database;
            Editor editor = docCol.MdiActiveDocument.Editor;
            Document doc = docCol.MdiActiveDocument;
            CivilDocument civilDoc = Autodesk
                .Civil
                .ApplicationServices
                .CivilApplication
                .ActiveDocument;

            using (Transaction tx = localDb.TransactionManager.StartTransaction())
            {
                HashSet<ProfileProjectionLabel> labels =
                    localDb.HashSetOfType<ProfileProjectionLabel>(tx);
                editor.WriteMessage($"\nNumber of labels: {labels.Count}.");

                #region Get length
                PromptDoubleResult result = editor.GetDouble("\nEnter length: ");
                if (((PromptResult)result).Status != PromptStatus.OK)
                {
                    tx.Abort();
                    return;
                }
                double length = result.Value;
                #endregion

                foreach (ProfileProjectionLabel label in labels)
                {
                    label.CheckOrOpenForWrite();

                    label.DimensionAnchorValue = length / 250 / 4;
                }

                tx.Commit();
            }
        }

        /// <command>SETPROFILESVIEW</command>
        /// <summary>
        /// Sets the bottom band of all profile views to display elevations from Surface and TOP profiles.
        /// </summary>
        /// <category>Longitudinal Profiles</category>
        [CommandMethod("SETPROFILESVIEW")]
        public void setprofilesview()
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database localDb = docCol.MdiActiveDocument.Database;
            Editor ed = docCol.MdiActiveDocument.Editor;
            Document doc = docCol.MdiActiveDocument;
            CivilDocument civilDoc = Autodesk
                .Civil
                .ApplicationServices
                .CivilApplication
                .ActiveDocument;
            using (Transaction tx = localDb.TransactionManager.StartTransaction())
            {
                try
                {
                    #region Stylize Profile Views

                    HashSet<ProfileView> pvs = localDb.HashSetOfType<ProfileView>(tx);
                    foreach (ProfileView pv in pvs)
                    {
                        pv.CheckOrOpenForWrite();
                        Oid alId = pv.AlignmentId;
                        Alignment al = alId.Go<Alignment>(tx);
                        ObjectIdCollection psIds = al.GetProfileIds();
                        HashSet<Profile> ps = new HashSet<Profile>();
                        foreach (Oid oid in psIds)
                            ps.Add(oid.Go<Profile>(tx));
                        Profile surfaceProfile = ps.Where(x => x.Name.Contains("surface"))
                            .FirstOrDefault();
                        Oid surfaceProfileId = Oid.Null;
                        if (surfaceProfile != null)
                            surfaceProfileId = surfaceProfile.ObjectId;
                        else
                        {
                            ed.WriteMessage("\nSurface profile not found!");
                            continue;
                        }
                        Profile topProfile = ps.Where(x => x.Name.Contains("TOP")).FirstOrDefault();
                        Oid topProfileId = Oid.Null;
                        if (topProfile != null)
                            topProfileId = topProfile.ObjectId;
                        else
                        {
                            ed.WriteMessage("\nTop profile not found!");
                            continue;
                        }
                        //this doesn't quite work
                        Oid pvbsId = civilDoc.Styles.ProfileViewBandSetStyles[
                            "EG-FG Elevations and Stations"
                        ];
                        ProfileViewBandSet pvbs = pv.Bands;
                        //pvbs.ImportBandSetStyle(pvbsId);
                        ////try this
                        //Oid pvBSId1 = civilDoc.Styles.BandStyles.ProfileViewProfileDataBandStyles["Elevations and Stations"];
                        //Oid pvBSId2 = civilDoc.Styles.BandStyles.ProfileViewProfileDataBandStyles["TitleBuffer"];
                        //ProfileViewBandItemCollection pvic = new ProfileViewBandItemCollection(pv.Id, BandLocationType.Bottom);
                        //pvic.Add(pvBSId1);
                        //pvic.Add(pvBSId2);
                        //pvbs.SetBottomBandItems(pvic);
                        ProfileViewBandItemCollection pbic = pvbs.GetBottomBandItems();
                        for (int i = 0; i < pbic.Count; i++)
                        {
                            ProfileViewBandItem pvbi = pbic[i];
                            if (i == 0)
                                pvbi.Gap = 0;
                            else if (i == 1)
                                pvbi.Gap = 0.016;
                            if (surfaceProfileId != Oid.Null)
                                pvbi.Profile1Id = surfaceProfileId;
                            if (topProfileId != Oid.Null)
                                pvbi.Profile2Id = topProfileId;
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

        /// <command>MOVECOMPONENTINPROFILEVIEW</command>
        /// <summary>
        /// Move a fjv component in a profile view and it will be moved in the plan view as well.
        /// </summary>
        /// <category>Longitudinal Profiles</category>
        [CommandMethod("MOVECOMPONENTINPROFILEVIEW")]
        public void movecomponentinprofileview()
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database localDb = docCol.MdiActiveDocument.Database;
            Editor editor = docCol.MdiActiveDocument.Editor;
            Document doc = docCol.MdiActiveDocument;
            using (Transaction tx = localDb.TransactionManager.StartTransaction())
            {
                #region Select profile view

                PromptEntityOptions promptEntityOptions2 = new PromptEntityOptions(
                    "\n Select a ProfileView where to move component: "
                );
                promptEntityOptions2.SetRejectMessage("\n Not a ProfileView");
                promptEntityOptions2.AddAllowedClass(typeof(ProfileView), true);
                PromptEntityResult entity2 = editor.GetEntity(promptEntityOptions2);
                if (((PromptResult)entity2).Status != PromptStatus.OK)
                {
                    tx.Abort();
                    return;
                }
                ProfileView profileView =
                    tx.GetObject(entity2.ObjectId, OpenMode.ForRead) as ProfileView;
                #endregion

                #region Select component block

                PromptEntityOptions promptEntityOptions = new PromptEntityOptions(
                    "\n Select component to move: "
                );
                promptEntityOptions.SetRejectMessage("\n Not a block reference!");
                promptEntityOptions.AddAllowedClass(typeof(BlockReference), true);
                PromptEntityResult entity = editor.GetEntity(promptEntityOptions);
                if (((PromptResult)entity).Status != PromptStatus.OK)
                {
                    tx.Abort();
                    return;
                }
                Autodesk.AutoCAD.DatabaseServices.ObjectId Id = entity.ObjectId;
                BlockReference detailingBr =
                    tx.GetObject(Id, OpenMode.ForWrite, false) as BlockReference;
                #endregion

                #region Select point where to move

                PromptPointOptions pPtOpts = new PromptPointOptions("");
                // Prompt for the start point
                pPtOpts.Message = "\nEnter location where to move the component:";
                PromptPointResult pPtRes = editor.GetPoint(pPtOpts);
                Point3d selectedPointOnPV = pPtRes.Value;
                // Exit if the user presses ESC or cancels the command
                if (pPtRes.Status != PromptStatus.OK)
                {
                    tx.Abort();
                    return;
                }
                #endregion

                PropertySetManager psmHandle = new PropertySetManager(
                    localDb,
                    PSetDefs.DefinedSets.DriSourceReference
                );
                PSetDefs.DriSourceReference driSourceReference = new PSetDefs.DriSourceReference();
                #region Open fremtidig db

                var dro = DataReferencesOptions.Create();
                if (dro == null) return;
                var dm = new DataManager(dro);
                //open the xref database
                using Database fremDb = dm.Fremtid();
                using Transaction fremTx = fremDb.TransactionManager.StartTransaction();
                //HashSet<Curve> allCurves = fremDb.HashSetOfType<Curve>(fremTx);
                HashSet<BlockReference> allBrs = fremDb.HashSetOfType<BlockReference>(fremTx);
                #endregion

                //Welds cannot be moved at the same time
                //As I cannot determine the new location
                //I think I could do it...
                //By finding the vector offset at the original location and applying
                //The same offset to the new point, buuuuuut....
                //I don't bother... yet...
                //////////////////////////////////////////
                //PropertySetManager.DefinedSets setNameBelongsTo = PropertySetManager.DefinedSets.DriPipelineData;
                //string propertyNameBelongsTo = "BelongsToAlignment";
                //////////////////////////////////////////
                //PropertySetManager psmBelongsTo = new PropertySetManager(fremDb, setNameBelongsTo);
                try
                {
                    #region Get the original source component block

                    string originalHandleString = psmHandle.ReadPropertyString(
                        detailingBr,
                        driSourceReference.SourceEntityHandle
                    );
                    prdDbg(originalHandleString);
                    long ln = Convert.ToInt64(originalHandleString, 16);
                    Handle hn = new Handle(ln);
                    BlockReference originalBr = fremDb
                        .GetObjectId(false, hn, 0)
                        .Go<BlockReference>(fremTx);
                    //Original location
                    Point3d originalLocation = originalBr.Position;
                    #endregion

                    #region Determine the new location

                    double station = 0;
                    double elevation = 0;
                    profileView.FindStationAndElevationAtXY(
                        selectedPointOnPV.X,
                        selectedPointOnPV.Y,
                        ref station,
                        ref elevation
                    );
                    double newX = 0;
                    double newY = 0;
                    Alignment al = profileView.AlignmentId.Go<Alignment>(tx);
                    al.PointLocation(station, 0, ref newX, ref newY);
                    Point3d newLocation = new Point3d(newX, newY, 0);
                    #endregion

                    #region Find block's welds

                    ////Filter allBrs to only contain belonging to the alignment in question
                    //HashSet<BlockReference> alBrs = allBrs.Where(x =>
                    //   psmBelongsTo.FilterPropetyString(x, propertyNameBelongsTo, al.Name)).ToHashSet();
                    //HashSet<BlockReference> welds = new HashSet<BlockReference>();
                    //BlockTableRecord originalBtr = originalBr.BlockTableRecord.Go<BlockTableRecord>(fremTx);
                    //foreach (Oid oid in originalBtr)
                    //{
                    //    if (!oid.IsDerivedFrom<BlockReference>()) continue;
                    //    BlockReference nestedBr = oid.Go<BlockReference>(fremTx);
                    //    if (!nestedBr.Name.Contains("MuffeIntern")) continue;
                    //    Point3d wPt = nestedBr.Position;
                    //    wPt = wPt.TransformBy(originalBr.BlockTransform);
                    //    BlockReference weld = alBrs.Where(x =>
                    //            x.Position.HorizontalEqualz(wPt) &&
                    //            x.RealName() == "Svejsepunkt")
                    //             .FirstOrDefault();
                    //    if (weld != default) welds.Add(weld);
                    //}
                    #endregion

                    #region Move the original block

                    Vector3d moveVector = originalLocation.GetVectorTo(newLocation);
                    originalBr.CheckOrOpenForWrite();
                    originalBr.TransformBy(Matrix3d.Displacement(moveVector));
                    #endregion

                    #region Move welds

                    //foreach (BlockReference weld in welds)
                    //{
                    //    weld.CheckOrOpenForWrite();
                    //    weld.TransformBy(Matrix3d.Displacement(moveVector));
                    //}
                    #endregion
                }
                catch (System.Exception ex)
                {
                    fremTx.Abort();
                    fremTx.Dispose();
                    fremDb.Dispose();
                    tx.Abort();
                    prdDbg(ex);
                    return;
                }
                fremTx.Commit();
                fremTx.Dispose();
                fremDb.SaveAs(fremDb.Filename, true, DwgVersion.Current, null);
                fremDb.Dispose();
                tx.Commit();
            }
        }

        /// <command>FIXMIDTPROFILESTYLE</command>
        /// <summary>
        /// Fixes the style of midt profiles.
        /// </summary>
        /// <category>Longitudinal Profiles</category>
        [CommandMethod("FIXMIDTPROFILESTYLE")]
        public void fixmidtprofilestyle()
        {
            try
            {
                DocumentCollection docCol = Application.DocumentManager;
                Database localDb = docCol.MdiActiveDocument.Database;
                Editor editor = docCol.MdiActiveDocument.Editor;
                Document doc = docCol.MdiActiveDocument;
                CivilDocument civilDoc = Autodesk
                    .Civil
                    .ApplicationServices
                    .CivilApplication
                    .ActiveDocument;

                #region Setup styles and clone blocks

                using (Transaction tx = localDb.TransactionManager.StartTransaction())
                {
                    try
                    {
                        //Profile Style
                        var psc = civilDoc.Styles.ProfileStyles;
                        ProfileStyle ps = psc["PROFIL STYLE MGO MIDT"].Go<ProfileStyle>(tx);
                        ps.CheckOrOpenForWrite();

                        DisplayStyle ds;
                        ds = ps.GetDisplayStyleProfile(ProfileDisplayStyleProfileType.Line);
                        ds.LinetypeScale = 10;

                        ds = ps.GetDisplayStyleProfile(ProfileDisplayStyleProfileType.Curve);
                        ds.LinetypeScale = 10;

                        ds = ps.GetDisplayStyleProfile(
                            ProfileDisplayStyleProfileType.SymmetricalParabola
                        );
                        ds.LinetypeScale = 10;
                    }
                    catch (System.Exception)
                    {
                        tx.Abort();
                        throw;
                    }
                    tx.Commit();
                }

                #endregion
            }
            catch (System.Exception ex)
            {
                prdDbg(ex);
            }
        }

        /// <command>DELETESURFACEPROFILES</command>
        /// <summary>
        /// Deletes surface profiles from alignments.
        /// </summary>
        /// <category>Longitudinal Profiles</category>
        [CommandMethod("DELETESURFACEPROFILES")]
        public void deletesurfaceprofiles()
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database localDb = docCol.MdiActiveDocument.Database;
            Editor editor = docCol.MdiActiveDocument.Editor;
            Document doc = docCol.MdiActiveDocument;

            using (Transaction tx = localDb.TransactionManager.StartTransaction())
            {
                //////////////////////////////////////
                List<Profile> profiles = localDb
                    .ListOfType<Profile>(tx)
                    .Where(x => x.Name.Contains("_surface_P"))
                    .ToList();
                //////////////////////////////////////

                #region Delete profiles
                foreach (Profile p in profiles)
                {
                    p.CheckOrOpenForWrite();
                    p.Erase(true);
                }
                #endregion
                tx.Commit();
            }
        }
        /// <command>MYPFPOLD</command>
        /// <summary>
        /// Legacy profile-conversion implementation retained for compatibility and comparison.
        /// </summary>
        /// <category>Longitudinal Profiles</category>
        /// <documentation status="legacy" />
        [CommandMethod("MYPFPOLD")]
        public void profilefrompolyline()
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database database = docCol.MdiActiveDocument.Database;
            Editor editor = docCol.MdiActiveDocument.Editor;
            CivilDocument doc = Autodesk.Civil.ApplicationServices.CivilApplication.ActiveDocument;

            using (Transaction tx = database.TransactionManager.StartTransaction())
            {
                try
                {
                    PromptEntityOptions promptEntityOptions1 = new PromptEntityOptions(
                        "\n Select a polyline : "
                    );
                    promptEntityOptions1.SetRejectMessage("\n Not a polyline");
                    promptEntityOptions1.AddAllowedClass(typeof(Polyline), true);
                    PromptEntityResult entity1 = editor.GetEntity(promptEntityOptions1);
                    if (((PromptResult)entity1).Status != PromptStatus.OK)
                        return;
                    Autodesk.AutoCAD.DatabaseServices.ObjectId plObjId = entity1.ObjectId;
                    PromptEntityOptions promptEntityOptions2 = new PromptEntityOptions(
                        "\n Select a ProfileView: "
                    );
                    promptEntityOptions2.SetRejectMessage("\n Not a ProfileView");
                    promptEntityOptions2.AddAllowedClass(typeof(ProfileView), true);
                    PromptEntityResult entity2 = editor.GetEntity(promptEntityOptions2);
                    if (((PromptResult)entity2).Status != PromptStatus.OK)
                        return;

                    ProfileView profileView =
                        tx.GetObject(entity2.ObjectId, OpenMode.ForWrite) as ProfileView;
                    double x = 0.0;
                    double y = 0.0;
                    if (profileView.ElevationRangeMode == ElevationRangeType.Automatic)
                    {
                        profileView.ElevationRangeMode = ElevationRangeType.UserSpecified;
                        profileView.FindXYAtStationAndElevation(
                            profileView.StationStart,
                            profileView.ElevationMin,
                            ref x,
                            ref y
                        );
                    }
                    else
                        profileView.FindXYAtStationAndElevation(
                            profileView.StationStart,
                            profileView.ElevationMin,
                            ref x,
                            ref y
                        );

                    ProfileViewStyle profileViewStyle =
                        tx.GetObject(
                            ((Autodesk.Aec.DatabaseServices.Entity)profileView).StyleId,
                            OpenMode.ForRead
                        ) as ProfileViewStyle;

                    Autodesk.AutoCAD.DatabaseServices.ObjectId layerId = (
                        (Autodesk.Aec.DatabaseServices.Entity)(
                            tx.GetObject(profileView.AlignmentId, OpenMode.ForRead) as Alignment
                        )
                    ).LayerId;

                    Autodesk.AutoCAD.DatabaseServices.ObjectId profileStyleId = (
                        (StyleCollectionBase)doc.Styles.ProfileStyles
                    ).FirstOrDefault();

                    Autodesk.AutoCAD.DatabaseServices.ObjectId profileLabelSetStylesId = (
                        (StyleCollectionBase)doc.Styles.LabelSetStyles.ProfileLabelSetStyles
                    ).FirstOrDefault();

                    Autodesk.AutoCAD.DatabaseServices.ObjectId profByLayout =
                        Profile.CreateByLayout(
                            "New Profile",
                            profileView.AlignmentId,
                            layerId,
                            profileStyleId,
                            profileLabelSetStylesId
                        );

                    Profile profile = tx.GetObject(profByLayout, OpenMode.ForWrite) as Profile;

                    BlockTableRecord blockTableRecord =
                        tx.GetObject(database.CurrentSpaceId, OpenMode.ForWrite)
                        as BlockTableRecord;

                    Polyline polyline = tx.GetObject(plObjId, OpenMode.ForRead, false) as Polyline;

                    if (polyline != null)
                    {
                        int numOfVert = polyline.NumberOfVertices - 1;
                        Point2d point2d1;
                        Point2d point2d2;
                        Point2d point2d3;

                        for (int i = 0; i < numOfVert; i++)
                        {
                            switch (polyline.GetSegmentType(i))
                            {
                                case SegmentType.Line:
                                    LineSegment2d lineSegment2dAt = polyline.GetLineSegment2dAt(i);
                                    point2d1 = lineSegment2dAt.StartPoint;
                                    double x1 = point2d1.X;
                                    double y1 = point2d1.Y;
                                    double num4 = x1 - x;
                                    double num5 =
                                        (y1 - y) / profileViewStyle.GraphStyle.VerticalExaggeration
                                        + profileView.ElevationMin;
                                    point2d2 = new Point2d(num4, num5);

                                    point2d1 = lineSegment2dAt.EndPoint;
                                    double x2 = point2d1.X;
                                    double y2 = point2d1.Y;
                                    double num6 = x2 - x;
                                    double num7 =
                                        (y2 - y) / profileViewStyle.GraphStyle.VerticalExaggeration
                                        + profileView.ElevationMin;
                                    point2d3 = new Point2d(num6, num7);

                                    profile.Entities.AddFixedTangent(point2d2, point2d3);
                                    break;
                                case SegmentType.Arc:
                                    CircularArc2d arcSegment2dAt = polyline.GetArcSegment2dAt(i);

                                    point2d1 = arcSegment2dAt.StartPoint;
                                    double x3 = point2d1.X;
                                    double y3 = point2d1.Y;
                                    point2d1 = arcSegment2dAt.EndPoint;
                                    double x4 = point2d1.X;
                                    double y4 = point2d1.Y;

                                    double num8 = x3 - x;
                                    double num9 =
                                        (y3 - y) / profileViewStyle.GraphStyle.VerticalExaggeration
                                        + profileView.ElevationMin;
                                    double num10 = x4 - x;
                                    double num11 =
                                        (y4 - y) / profileViewStyle.GraphStyle.VerticalExaggeration
                                        + profileView.ElevationMin;

                                    Point2d samplePoint = ((Curve2d)arcSegment2dAt).GetSamplePoints(
                                        11
                                    )[5]; //<-- was (10)[6] here, is wrong?
                                    double num12 = samplePoint.X - x;
                                    double num13 =
                                        (samplePoint.Y - y)
                                            / profileViewStyle.GraphStyle.VerticalExaggeration
                                        + profileView.ElevationMin;

                                    Point2d point2d4 = new Point2d(num12, num13);
                                    point2d3 = new Point2d(num10, num11);
                                    point2d2 = new Point2d(num8, num9);
                                    profile.Entities.AddFixedSymmetricParabolaByThreePoints(
                                        point2d2,
                                        point2d4,
                                        point2d3
                                    );

                                    break;
                                case SegmentType.Coincident:
                                    break;
                                case SegmentType.Point:
                                    break;
                                case SegmentType.Empty:
                                    break;
                                default:
                                    break;
                            }
                        }
                    }
                }
                catch (System.Exception ex)
                {
                    editor.WriteMessage("\n" + ex.Message);
                }
                tx.Commit();
            }
        }
        /// <command>MYPFP</command>
        /// <summary>
        /// Creates a Civil 3D profile from a polyline, automatically selecting the relevant profile view with
        /// manual fallback. Adjacent arcs use approximately 0.1 mm tangent pieces to retain the established AUDIT-
        /// compatible construction.
        /// </summary>
        /// <category>Longitudinal Profiles</category>
        /// <execution>
        /// Run MYPFP and select the source polyline near the intended profile view. Auto selects the view; type Manual at the first prompt for separate view selection, or Auto to restore automatic selection. Ambiguous candidates use manual fallback.
        /// The Auto/Manual setting is shared with POLYLINEFROMPROFILE and the five CHECKPROFILE commands while the plugin is loaded. The selected view is named in the command line. Adjacent arcs retain approximately 0.1 mm tangent pieces, so the conversion can still slightly reduce their radii.
        /// </execution>
        [CommandMethod("MYPFP")]
        public void profilefrompolyline2()
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database database = docCol.MdiActiveDocument.Database;
            Editor editor = docCol.MdiActiveDocument.Editor;
            CivilDocument doc = Autodesk.Civil.ApplicationServices.CivilApplication.ActiveDocument;

            using (Transaction tx = database.TransactionManager.StartTransaction())
            {
                try
                {
                    // Workaround flag: when true, shrinks R for polyline arcs adjacent to
                    // another arc so Civil 3D's free-curve resolver leaves a tiny tangent
                    // (~0.1mm total) between them instead of touching curves AUDIT removes.
                    // Set to false to restore original behavior.
                    const bool USE_TINY_TANGENT_WORKAROUND = true;
                    const double HALF_GAP = 0.00005;  // 0.05mm per side -> 0.1mm between adjacent arcs

                    #region Selection of polyline and profile view
                    PromptEntityResult entity1 = ProfileConversionSelection.SelectSource(
                        editor, typeof(Polyline), "polyline");
                    if (entity1.Status != PromptStatus.OK)
                        return;
                    Autodesk.AutoCAD.DatabaseServices.ObjectId plObjId = entity1.ObjectId;
                    var viewSelection = ProfileConversionSelection.SelectView(editor, tx, entity1);
                    if (!viewSelection.Accepted)
                        return;
                    #endregion

                    #region PV and style
                    ProfileView pv = viewSelection.ViewId.Go<ProfileView>(tx, OpenMode.ForWrite);
                    double x = 0.0;
                    double y = 0.0;
                    if (pv.ElevationRangeMode == ElevationRangeType.Automatic)
                    {
                        pv.ElevationRangeMode = ElevationRangeType.UserSpecified;
                        pv.FindXYAtStationAndElevation(
                            pv.StationStart,
                            pv.ElevationMin,
                            ref x,
                            ref y
                        );
                    }
                    else
                        pv.FindXYAtStationAndElevation(
                            pv.StationStart,
                            pv.ElevationMin,
                            ref x,
                            ref y
                        );

                    ProfileViewStyle profileViewStyle = pv.StyleId.Go<ProfileViewStyle>(tx);
                    #endregion

                    Oid layerId = pv.AlignmentId.Go<Alignment>(tx).LayerId;

                    Oid profileStyleId;
                    try
                    {
                        profileStyleId = doc.Styles.ProfileStyles["PROFIL STYLE MGO MIDT"];
                    }
                    catch (System.Exception)
                    {
                        profileStyleId = doc.Styles.ProfileStyles.FirstOrDefault();
                    }

                    Oid profileLabelSetStylesId = doc.Styles.LabelSetStyles.ProfileLabelSetStyles
                        .FirstOrDefault();

                    // Derive the profile name from the profile view name.
                    // PV names follow the pattern "017_PV" -> number "017" -> profile "017 MIDT".
                    string profileName = "New Profile";
                    string pvNumber = pv.Name?.Split('_').FirstOrDefault();
                    if (!string.IsNullOrWhiteSpace(pvNumber))
                        profileName = $"{pvNumber} MIDT";

                    Oid pId =
                        Profile.CreateByLayout(profileName, pv.AlignmentId,
                            layerId, profileStyleId, profileLabelSetStylesId);

                    Profile profile = pId.Go<Profile>(tx, OpenMode.ForWrite);

                    Polyline polyline = plObjId.Go<Polyline>(tx);

                    //Check direction
                    if (polyline.EndPoint.X < polyline.StartPoint.X)
                    {
                        polyline.UpgradeOpen();
                        polyline.ReverseCurve();
                    }

                    //Trim polyline if ends overlap the boundaries
                    Polyline firstCut = null;
                    Polyline lastCut = null;

                    var vpo = pv.Location;
                    var delta = vpo.X - polyline.StartPoint.X;
                    if (delta > 0 && Math.Abs(delta) > Tolerance.Global.EqualPoint)
                    {
                        var sp = polyline.GetClosestPointTo(vpo, Vector3d.YAxis, false);
                        var param = polyline.GetParameterAtPoint(sp);
                        var dc = new DoubleCollection([param]);
                        var objs = polyline.GetSplitCurves(dc);
                        if (objs.Count == 2)
                        {
                            var obj = objs[1] as Polyline;
                            if (obj != null) polyline = obj;
                            obj = objs[0] as Polyline;
                            if (obj != null) firstCut = obj;
                        }
                    }
                    delta = polyline.EndPoint.X - pv.GeometricExtents.MaxPoint.X;
                    if (delta > 0 && Math.Abs(delta) > Tolerance.Global.EqualPoint)
                    {
                        var sp = polyline.GetClosestPointTo(
                            new Point3d(pv.GeometricExtents.MaxPoint.X, vpo.Y, 0),
                            Vector3d.YAxis, false);
                        var param = polyline.GetParameterAtPoint(sp);
                        var dc = new DoubleCollection([param]);
                        var objs = polyline.GetSplitCurves(dc);
                        if (objs.Count == 2)
                        {
                            var obj = objs[0] as Polyline;
                            if (obj != null) polyline = obj;
                            obj = objs[1] as Polyline;
                            if (obj != null) lastCut = obj;
                        }
                    }

                    //Profile creation
                    double station = 0.0;
                    double elevation = 0.0;

                    if (polyline == null) { tx.Abort(); return; }
                    int numOfVert = polyline.NumberOfVertices - 1;

                    List<(double radius, ProfilePVI pvi)> pvis = new();

                    pv.FindStationAndElevationAtXY(
                        polyline.StartPoint.X, polyline.StartPoint.Y,
                        ref station,
                        ref elevation
                    );
                    profile.PVIs.AddPVI(station, elevation);

                    for (int i = 0; i < numOfVert; i++)
                    {
                        var segType = polyline.GetSegmentType(i);
                        bool isLast = (i == numOfVert - 1);
                        var nextType = isLast ? SegmentType.Point : polyline.GetSegmentType(i + 1);

                        switch (segType)
                        {
                            case SegmentType.Line:
                                {
                                    if (nextType == SegmentType.Line || nextType == SegmentType.Point)
                                    {
                                        LineSegment2d line = polyline.GetLineSegment2dAt(i);
                                        pv.FindStationAndElevationAtXY(line.EndPoint.X, line.EndPoint.Y, ref station, ref elevation);
                                        profile.PVIs.AddPVI(station, elevation);
                                    }
                                    break;
                                }

                            case SegmentType.Arc:
                                {
                                    CircularArc2d arc = polyline.GetArcSegment2dAt(i);

                                    var ts = arc.GetTangent(arc.StartPoint);
                                    var te = arc.GetTangent(arc.EndPoint);
                                    var pts = ts.IntersectWith(te);
                                    if (pts.Length == 1)
                                    {
                                        var ins = pts[0];
                                        pv.FindStationAndElevationAtXY(ins.X, ins.Y, ref station, ref elevation);
                                        var pvi = profile.PVIs.AddPVI(station, elevation);

                                        if (USE_TINY_TANGENT_WORKAROUND)
                                        {
                                            double effectiveRadius = arc.Radius;
                                            bool prevIsArc = i > 0 &&
                                                polyline.GetSegmentType(i - 1) == SegmentType.Arc;
                                            bool nextIsArc = !isLast && nextType == SegmentType.Arc;
                                            if (prevIsArc || nextIsArc)
                                            {
                                                double bulge = polyline.GetBulgeAt(i);
                                                // Δ = 4·atan(bulge); shrink T by HALF_GAP on each side
                                                // ⇒ ΔR = HALF_GAP / tan(Δ/2) = HALF_GAP / tan(2·atan(|bulge|))
                                                double tanHalfDelta = Math.Tan(2.0 * Math.Atan(Math.Abs(bulge)));
                                                if (tanHalfDelta > 1e-9)
                                                    effectiveRadius = arc.Radius - HALF_GAP / tanHalfDelta;
                                            }
                                            pvis.Add((effectiveRadius, pvi));
                                        }
                                        else
                                        {
                                            pvis.Add((arc.Radius, pvi));
                                        }
                                    }
                                    else
                                    {

                                    }

                                    if (nextType == SegmentType.Point)
                                    {
                                        pv.FindStationAndElevationAtXY(arc.EndPoint.X, arc.EndPoint.Y, ref station, ref elevation);
                                        profile.PVIs.AddPVI(station, elevation);
                                    }
                                    break;
                                }

                            default:
                                break;
                        }
                    }

                    {
                        double endSta = 0.0, endEl = 0.0;
                        pv.FindStationAndElevationAtXY(polyline.EndPoint.X, polyline.EndPoint.Y, ref endSta, ref endEl);

                        bool hasEnd = false;
                        foreach (ProfilePVI p in profile.PVIs)
                        {
                            if (Math.Abs(p.RawStation - endSta) < 1e-6) { hasEnd = true; break; }
                        }
                        if (!hasEnd)
                            profile.PVIs.AddPVI(endSta, endEl);
                    }

                    foreach (var (radius, pvi) in pvis)
                    {
                        try
                        {
                            profile.Entities.AddFreeCircularCurveByPVIAndRadius(pvi, radius);
                        }
                        catch (System.Exception ex)
                        {
                            prdDbg(
                                $"AddFreeCircularCurveByPVIAndRadius failed at PVI " +
                                $"(Sta: {pvi.RawStation:F3}, El: {pvi.Elevation:F3}) " +
                                $"R: {radius:F3} -> {ex.GetType().Name}: {ex.Message}");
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

        /// <command>LISTPROFILEDATA</command>
        /// <summary>
        /// Dumps the data of a selected profile (PVIs and entities) to the command line as a table.
        /// Useful for diagnosing profile-creation issues (e.g. MYPFP, AUDIT-removed curves).
        /// </summary>
        /// <category>Longitudinal Profiles</category>
        [CommandMethod("LISTPROFILEDATA")]
        public void listprofiledata()
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database localDb = docCol.MdiActiveDocument.Database;

            var profileId = Interaction.GetEntity("Select profile: ", typeof(Profile));
            if (profileId == Oid.Null)
                return;

            using (Transaction tx = localDb.TransactionManager.StartTransaction())
            {
                try
                {
                    // When true, entities are walked in profile-flow order via the
                    // FirstEntity → EntityAfter linked list (the order they actually appear
                    // along the alignment). When false, they're enumerated in the order
                    // ProfileEntityCollection's own iterator returns them (typically grouped
                    // by entity type — Tangents first, then Circulars, etc.).
                    const bool LIST_ENTITIES_IN_FLOW_ORDER = true;

                    Profile profile = profileId.Go<Profile>(tx);
                    Alignment al = profile.AlignmentId.Go<Alignment>(tx);

                    StringBuilder sb = new StringBuilder();
                    sb.AppendLine();
                    sb.AppendLine($"Profile: {profile.Name}  (Alignment: {al.Name})");
                    sb.AppendLine();

                    sb.AppendLine($"PVIs ({profile.PVIs.Count}):");
                    sb.AppendLine($"  {"Idx",-4} | {"Station",-12} | {"Elevation",-12}");
                    sb.AppendLine($"  {new string('-', 4)}-+-{new string('-', 12)}-+-{new string('-', 12)}");
                    int pviIdx = 0;
                    foreach (ProfilePVI pvi in profile.PVIs)
                    {
                        sb.AppendLine($"  {pviIdx,-4} | {pvi.RawStation,-12:F3} | {pvi.Elevation,-12:F3}");
                        pviIdx++;
                    }
                    sb.AppendLine();

                    string orderLabel = LIST_ENTITIES_IN_FLOW_ORDER ? "flow order" : "collection order";
                    sb.AppendLine($"Entities ({profile.Entities.Count}, {orderLabel}):");
                    sb.AppendLine(
                        $"  {"Idx",-4} | {"EntityType",-30} | {"StartSta",-10} | {"EndSta",-10} | " +
                        $"{"Length",-10} | {"Radius",-10} | {"Grade",-10}");
                    sb.AppendLine(
                        $"  {new string('-', 4)}-+-{new string('-', 30)}-+-{new string('-', 10)}-+-{new string('-', 10)}-+-" +
                        $"{new string('-', 10)}-+-{new string('-', 10)}-+-{new string('-', 10)}");

                    void AppendEntityRow(int idx, ProfileEntity entity)
                    {
                        string typeStr = entity.EntityType.ToString();
                        string startSta = entity.StartStation.ToString("F3");
                        string endSta = entity.EndStation.ToString("F3");
                        string length = entity.Length.ToString("F3");
                        string radiusStr = "-";
                        string gradeStr = "-";

                        switch (entity)
                        {
                            case ProfileTangent tan:
                                gradeStr = tan.Grade.ToString("F4");
                                break;
                            case ProfileCircular circ:
                                radiusStr = circ.Radius.ToString("F3");
                                break;
                            case ProfileParabolaSymmetric par:
                                radiusStr = par.Radius.ToString("F3");
                                break;
                        }

                        sb.AppendLine(
                            $"  {idx,-4} | {typeStr,-30} | {startSta,-10} | {endSta,-10} | " +
                            $"{length,-10} | {radiusStr,-10} | {gradeStr,-10}");
                    }

                    if (LIST_ENTITIES_IN_FLOW_ORDER)
                    {
                        if (profile.Entities.Count > 0)
                        {
                            int entIdx = 0;
                            uint id = profile.Entities.FirstEntity;
                            uint lastId = profile.Entities.LastEntity;
                            while (true)
                            {
                                ProfileEntity entity;
                                try { entity = profile.Entities.EntityAtId(id); }
                                catch (System.Exception ex)
                                {
                                    sb.AppendLine($"  -- linked-list walk aborted at id {id}: {ex.GetType().Name}: {ex.Message}");
                                    break;
                                }
                                AppendEntityRow(entIdx, entity);
                                entIdx++;
                                if (id == lastId) break;
                                uint nextId = entity.EntityAfter;
                                if (nextId == id || nextId == 0) break;
                                id = nextId;
                            }
                        }
                    }
                    else
                    {
                        int entIdx = 0;
                        foreach (ProfileEntity entity in profile.Entities)
                        {
                            AppendEntityRow(entIdx, entity);
                            entIdx++;
                        }
                    }

                    prdDbg(sb.ToString());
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

        /// <command>LISTPOLYLINEGEOM</command>
        /// <summary>
        /// Dumps polyline segment geometry and per-vertex tangent-mismatch table for a selected polyline.
        /// Surfaces sub-degree kinks between adjacent segments that AutoCAD doesn't show in the UI.
        /// Useful before MYPFP to verify tangent continuity is within Civil 3D's tolerance.
        /// </summary>
        /// <category>Longitudinal Profiles</category>
        [CommandMethod("LISTPOLYLINEGEOM")]
        public void listpolylinegeom()
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database localDb = docCol.MdiActiveDocument.Database;

            var plId = Interaction.GetEntity("Select polyline: ", typeof(Polyline));
            if (plId == Oid.Null)
                return;

            using (Transaction tx = localDb.TransactionManager.StartTransaction())
            {
                try
                {
                    Polyline pl = plId.Go<Polyline>(tx);
                    int nVerts = pl.NumberOfVertices;
                    int nSegs = pl.Closed ? nVerts : nVerts - 1;

                    StringBuilder sb = new StringBuilder();
                    sb.AppendLine();
                    sb.AppendLine(
                        $"Polyline: handle {pl.Handle}, {nVerts} vertices, " +
                        $"{nSegs} segments, Closed: {pl.Closed}");
                    sb.AppendLine();

                    sb.AppendLine($"Segments:");
                    sb.AppendLine(
                        $"  {"Idx",-4} | {"Type",-4} | {"StartPt",-26} | {"EndPt",-26} | " +
                        $"{"Length",-10} | {"Bulge",-12} | {"Radius",-10} | {"Defl(deg)",-10}");
                    sb.AppendLine(
                        $"  {new string('-', 4)}-+-{new string('-', 4)}-+-{new string('-', 26)}-+-" +
                        $"{new string('-', 26)}-+-{new string('-', 10)}-+-{new string('-', 12)}-+-" +
                        $"{new string('-', 10)}-+-{new string('-', 10)}");

                    Vector2d[] inTangents = new Vector2d[nSegs];
                    Vector2d[] outTangents = new Vector2d[nSegs];
                    string[] segTypes = new string[nSegs];
                    Point2d[] segEnd = new Point2d[nSegs];

                    for (int i = 0; i < nSegs; i++)
                    {
                        var segType = pl.GetSegmentType(i);
                        string typeStr;
                        Point2d sp, ep;
                        double length;
                        double bulge = pl.GetBulgeAt(i);
                        string radiusStr = "-";
                        string deflStr = "-";

                        if (segType == SegmentType.Line)
                        {
                            LineSegment2d ls = pl.GetLineSegment2dAt(i);
                            sp = ls.StartPoint;
                            ep = ls.EndPoint;
                            length = ls.Length;
                            typeStr = "Line";
                            Vector2d dir = (ep - sp).GetNormal();
                            inTangents[i] = dir;
                            outTangents[i] = dir;
                        }
                        else if (segType == SegmentType.Arc)
                        {
                            CircularArc2d arc = pl.GetArcSegment2dAt(i);
                            sp = arc.StartPoint;
                            ep = arc.EndPoint;
                            typeStr = "Arc";
                            radiusStr = arc.Radius.ToString("F4");
                            double deflRad = 4.0 * Math.Atan(bulge);
                            double deflDegAbs = Math.Abs(deflRad) * 180.0 / Math.PI;
                            deflStr = deflDegAbs.ToString("F4");
                            length = arc.Radius * Math.Abs(deflRad);

                            Vector2d rs = sp - arc.Center;
                            Vector2d re = ep - arc.Center;
                            Vector2d tStart, tEnd;
                            if (arc.IsClockWise)
                            {
                                tStart = new Vector2d(rs.Y, -rs.X).GetNormal();
                                tEnd = new Vector2d(re.Y, -re.X).GetNormal();
                            }
                            else
                            {
                                tStart = new Vector2d(-rs.Y, rs.X).GetNormal();
                                tEnd = new Vector2d(-re.Y, re.X).GetNormal();
                            }
                            inTangents[i] = tStart;
                            outTangents[i] = tEnd;
                        }
                        else
                        {
                            typeStr = segType.ToString();
                            Point2d v = pl.GetPoint2dAt(i);
                            sp = v; ep = v;
                            length = 0;
                            inTangents[i] = Vector2d.XAxis;
                            outTangents[i] = Vector2d.XAxis;
                        }

                        segTypes[i] = typeStr;
                        segEnd[i] = ep;

                        string spStr = $"({sp.X:F3},{sp.Y:F3})";
                        string epStr = $"({ep.X:F3},{ep.Y:F3})";
                        sb.AppendLine(
                            $"  {i,-4} | {typeStr,-4} | {spStr,-26} | {epStr,-26} | " +
                            $"{length,-10:F4} | {bulge,-12:F6} | {radiusStr,-10} | {deflStr,-10}");
                    }
                    sb.AppendLine();

                    sb.AppendLine($"Tangent continuity at interior vertices (mismatch < 0.001 deg = OK):");
                    sb.AppendLine(
                        $"  {"Vtx",-4} | {"Pt",-26} | {"InSeg",-5} | {"OutSeg",-6} | " +
                        $"{"InTanAng",-12} | {"OutTanAng",-12} | {"Mismatch(deg)",-14} | Status");
                    sb.AppendLine(
                        $"  {new string('-', 4)}-+-{new string('-', 26)}-+-{new string('-', 5)}-+-" +
                        $"{new string('-', 6)}-+-{new string('-', 12)}-+-{new string('-', 12)}-+-" +
                        $"{new string('-', 14)}-+-------");

                    int kinkCount = 0;
                    double maxMismatch = 0;
                    int interiorEnd = pl.Closed ? nSegs : nSegs - 1;
                    for (int v = 1; v <= interiorEnd; v++)
                    {
                        int prev = (v - 1) % nSegs;
                        int next = v % nSegs;
                        Vector2d tin = outTangents[prev];
                        Vector2d tout = inTangents[next];
                        double dot = tin.X * tout.X + tin.Y * tout.Y;
                        double cross = tin.X * tout.Y - tin.Y * tout.X;
                        double mismatchDeg = Math.Abs(Math.Atan2(cross, dot)) * 180.0 / Math.PI;
                        double inAngDeg = Math.Atan2(tin.Y, tin.X) * 180.0 / Math.PI;
                        double outAngDeg = Math.Atan2(tout.Y, tout.X) * 180.0 / Math.PI;
                        string status = mismatchDeg < 0.001 ? "OK" : "KINK";
                        if (mismatchDeg >= 0.001) kinkCount++;
                        if (mismatchDeg > maxMismatch) maxMismatch = mismatchDeg;

                        Point2d pt = segEnd[prev];
                        string ptStr = $"({pt.X:F3},{pt.Y:F3})";
                        sb.AppendLine(
                            $"  {v,-4} | {ptStr,-26} | {segTypes[prev],-5} | {segTypes[next],-6} | " +
                            $"{inAngDeg,-12:F6} | {outAngDeg,-12:F6} | {mismatchDeg,-14:F6} | {status}");
                    }
                    sb.AppendLine();
                    sb.AppendLine($"Summary: {kinkCount} kinks (>= 0.001 deg), max mismatch = {maxMismatch:F6} deg");

                    prdDbg(sb.ToString());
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

        //[CommandMethod("MYPFPUDV")]
        public void profilefrompolylineUDV()
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database database = docCol.MdiActiveDocument.Database;
            Editor editor = docCol.MdiActiveDocument.Editor;
            CivilDocument doc = Autodesk.Civil.ApplicationServices.CivilApplication.ActiveDocument;

            using (Transaction tx = database.TransactionManager.StartTransaction())
            {
                try
                {
                    PromptEntityOptions promptEntityOptions1 = new PromptEntityOptions(
                        "\n Select a polyline : "
                    );
                    promptEntityOptions1.SetRejectMessage("\n Not a polyline");
                    promptEntityOptions1.AddAllowedClass(typeof(Polyline), true);
                    PromptEntityResult entity1 = editor.GetEntity(promptEntityOptions1);
                    if (((PromptResult)entity1).Status != PromptStatus.OK)
                        return;
                    Autodesk.AutoCAD.DatabaseServices.ObjectId plObjId = entity1.ObjectId;
                    //PromptEntityOptions promptEntityOptions2 = new PromptEntityOptions("\n Select a ProfileView: ");
                    //promptEntityOptions2.SetRejectMessage("\n Not a ProfileView");
                    //promptEntityOptions2.AddAllowedClass(typeof(ProfileView), true);
                    //PromptEntityResult entity2 = editor.GetEntity(promptEntityOptions2);
                    //if (((PromptResult)entity2).Status != PromptStatus.OK) return;

                    //ProfileView profileView = tx.GetObject(entity2.ObjectId, OpenMode.ForWrite) as ProfileView;
                    //double x = 0.0;
                    //double y = 0.0;
                    //if (profileView.ElevationRangeMode == ElevationRangeType.Automatic)
                    //{
                    //    profileView.ElevationRangeMode = ElevationRangeType.UserSpecified;
                    //    profileView.FindXYAtStationAndElevation(profileView.StationStart, profileView.ElevationMin, ref x, ref y);
                    //}
                    //else
                    //    profileView.FindXYAtStationAndElevation(profileView.StationStart, profileView.ElevationMin, ref x, ref y);

                    //ProfileViewStyle profileViewStyle = tx
                    //    .GetObject(((Autodesk.Aec.DatabaseServices.Entity)profileView)
                    //    .StyleId, OpenMode.ForRead) as ProfileViewStyle;

                    //Autodesk.AutoCAD.DatabaseServices.ObjectId layerId =
                    //    ((Autodesk.Aec.DatabaseServices.Entity)
                    //    (tx.GetObject(profileView.AlignmentId, OpenMode.ForRead) as Alignment)).LayerId;

                    //Autodesk.AutoCAD.DatabaseServices.ObjectId profileStyleId = ((StyleCollectionBase)doc.Styles.ProfileStyles).FirstOrDefault();

                    //Autodesk.AutoCAD.DatabaseServices.ObjectId profileLabelSetStylesId =
                    //    ((StyleCollectionBase)doc.Styles.LabelSetStyles.ProfileLabelSetStyles).FirstOrDefault();

                    //Autodesk.AutoCAD.DatabaseServices.ObjectId profByLayout =
                    //    Profile.CreateByLayout("New Profile", profileView.AlignmentId, layerId, profileStyleId, profileLabelSetStylesId);

                    //Profile profile = tx.GetObject(profByLayout, OpenMode.ForWrite) as Profile;

                    //BlockTableRecord blockTableRecord = tx.GetObject(database.CurrentSpaceId, OpenMode.ForWrite) as BlockTableRecord;

                    Polyline polyline = tx.GetObject(plObjId, OpenMode.ForRead, false) as Polyline;

                    if (polyline != null)
                    {
                        int numOfVert = polyline.NumberOfVertices - 1;
                        Point2d point2d1;
                        Point2d point2d2;
                        Point2d point2d3;

                        for (int i = 0; i < numOfVert; i++)
                        {
                            switch (polyline.GetSegmentType(i))
                            {
                                case SegmentType.Line:
                                    //LineSegment2d lineSegment2dAt = polyline.GetLineSegment2dAt(i);
                                    //point2d1 = lineSegment2dAt.StartPoint;
                                    //double x1 = point2d1.X;
                                    //double y1 = point2d1.Y;
                                    //double num4 = x1 - x;
                                    //double num5 = (y1 - y) / profileViewStyle.GraphStyle.VerticalExaggeration + profileView.ElevationMin;
                                    //point2d2 = new Point2d(num4, num5);

                                    //point2d1 = lineSegment2dAt.EndPoint;
                                    //double x2 = point2d1.X;
                                    //double y2 = point2d1.Y;
                                    //double num6 = x2 - x;
                                    //double num7 = (y2 - y) / profileViewStyle.GraphStyle.VerticalExaggeration + profileView.ElevationMin;
                                    //point2d3 = new Point2d(num6, num7);

                                    //profile.Entities.AddFixedTangent(point2d2, point2d3);
                                    break;
                                case SegmentType.Arc:
                                    CircularArc2d arc = polyline.GetArcSegment2dAt(i);

                                    // Get radius vectors
                                    Vector2d v1 = arc.StartPoint - arc.Center;
                                    Vector2d v2 = arc.EndPoint - arc.Center;

                                    // Get tangent directions (perpendicular to radius, adjusted for direction)
                                    Vector2d t1 = arc.IsClockWise
                                        ? v1.GetPerpendicularVector()
                                        : -v1.GetPerpendicularVector();
                                    Vector2d t2 = arc.IsClockWise
                                        ? -v2.GetPerpendicularVector()
                                        : v2.GetPerpendicularVector();

                                    // Define lines as parametric: P + t * D
                                    // Solve for t1 and t2 where StartPoint + t1 * dir1 == EndPoint + t2 * dir2

                                    // Solve the linear system
                                    double a1 = t1.X,
                                        b1 = -t2.X,
                                        c1 = arc.EndPoint.X - arc.StartPoint.X;
                                    double a2 = t1.Y,
                                        b2 = -t2.Y,
                                        c2 = arc.EndPoint.Y - arc.StartPoint.Y;

                                    double denom = a1 * b2 - a2 * b1;

                                    if (Math.Abs(denom) > 1e-10)
                                    {
                                        double s = (c1 * b2 - c2 * b1) / denom;
                                        Point2d intersection = arc.StartPoint + s * t1;
                                        var pt = new DBPoint(intersection.To3d());
                                        pt.SetDatabaseDefaults();
                                        pt.Layer = "AutoProfileTest";
                                        pt.AddEntityToDbModelSpace(database);
                                        // intersection is the fillet's theoretical corner point
                                    }

                                    //point2d1 = arcSegment2dAt.StartPoint;
                                    //double x3 = point2d1.X;
                                    //double y3 = point2d1.Y;
                                    //point2d1 = arcSegment2dAt.EndPoint;
                                    //double x4 = point2d1.X;
                                    //double y4 = point2d1.Y;

                                    //double num8 = x3 - x;
                                    //double num9 = (y3 - y) / profileViewStyle.GraphStyle.VerticalExaggeration + profileView.ElevationMin;
                                    //double num10 = x4 - x;
                                    //double num11 = (y4 - y) / profileViewStyle.GraphStyle.VerticalExaggeration + profileView.ElevationMin;

                                    //Point2d samplePoint = ((Curve2d)arcSegment2dAt).GetSamplePoints(11)[5]; //<-- was (10)[6] here, is wrong?
                                    //double num12 = samplePoint.X - x;
                                    //double num13 = (samplePoint.Y - y) / profileViewStyle.GraphStyle.VerticalExaggeration + profileView.ElevationMin;

                                    //Point2d point2d4 = new Point2d(num12, num13);
                                    //point2d3 = new Point2d(num10, num11);
                                    //point2d2 = new Point2d(num8, num9);
                                    //profile.Entities.AddFreeCircularCurveByPVIAndRadius
                                    //profile.Entities.AddFixedSymmetricParabolaByThreePoints(point2d2, point2d4, point2d3);

                                    break;
                                case SegmentType.Coincident:
                                    break;
                                case SegmentType.Point:
                                    break;
                                case SegmentType.Empty:
                                    break;
                                default:
                                    break;
                            }
                        }
                    }
                }
                catch (System.Exception ex)
                {
                    editor.WriteMessage("\n" + ex.Message);
                }
                tx.Commit();
            }
        }
        /// <command>POLYLINEFROMPROFILE</command>
        /// <summary>
        /// Creates a polyline from a Civil 3D profile using automatic profile-view selection, with a shared
        /// Auto/Manual setting and manual fallback.
        /// </summary>
        /// <category>Longitudinal Profiles</category>
        /// <execution>
        /// Run POLYLINEFROMPROFILE and select the profile near the intended view. Auto selects a suitable view belonging to the profile alignment. Enter Manual for separate view selection or Auto to restore automatic selection. The setting is shared with MYPFP and the profile QA commands.
        /// </execution>
        [CommandMethod("POLYLINEFROMPROFILE")]
        public void polylinefromprofile()
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database database = docCol.MdiActiveDocument.Database;
            Editor editor = docCol.MdiActiveDocument.Editor;
            CivilDocument doc = Autodesk.Civil.ApplicationServices.CivilApplication.ActiveDocument;

            using (Transaction tx = database.TransactionManager.StartTransaction())
            {
                try
                {
                    PromptEntityResult entity1 = ProfileConversionSelection.SelectSource(
                        editor, typeof(Profile), "profile");
                    if (entity1.Status != PromptStatus.OK)
                        return;
                    Profile profile = entity1.ObjectId.Go<Profile>(tx);

                    var viewSelection = ProfileConversionSelection.SelectView(editor, tx, entity1);
                    if (!viewSelection.Accepted)
                        return;
                    ProfileView profileView = viewSelection.ViewId.Go<ProfileView>(tx);

                    var pline = profile.ToPolyline(profileView);

                    pline.AddEntityToDbModelSpace(database);
                }
                catch (System.Exception ex)
                {
                    tx.Abort();
                    prdDbg(ex);
                }
                tx.Commit();
            }
        }

        /// <command>POPULATEDISTANCES</command>
        /// <summary>
        /// Creates markings for safe distances for all LER symbols in all profile views.
        /// The distances are read from a csv file.
        /// </summary>
        /// <category>Longitudinal Profiles</category>
        [CommandMethod("POPULATEDISTANCES")]
        public void populatedistances()
        {
            populatedistancesmethod();
        }

        public void populatedistancesmethod(
            DataReferencesOptions? dro = null,
            HashSet<Oid>? pvs = null
        )
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database localDb = docCol.MdiActiveDocument.Database;
            Editor editor = docCol.MdiActiveDocument.Editor;
            Document doc = docCol.MdiActiveDocument;
            CivilDocument civilDoc = Autodesk
                .Civil
                .ApplicationServices
                .CivilApplication
                .ActiveDocument;

            #region Open fremtidig db
            if (dro == null)
                dro = DataReferencesOptions.Create();
            if (dro == null) return;
            var dm = new DataManager(dro);

            // open the xref database
            using Database fremDb = dm.Fremtid();
            using Transaction fremTx = fremDb.TransactionManager.StartTransaction();
            HashSet<Curve> allCurves = fremDb.GetFjvPipes(fremTx).Cast<Curve>().ToHashSet();
            HashSet<BlockReference> allBrs = fremDb.HashSetOfType<BlockReference>(fremTx);

            ILer3dManager lman = Ler3dManagerFactory.LoadLer3d(dm);
            #endregion

            using (Transaction tx = localDb.TransactionManager.StartTransaction())
            {
                try
                {
                    #region Read Csv Data
                    var krydsninger = Csv.Krydsninger;
                    var distances = Csv.Distances;
                    var fjvComponents = Csv.FjvDynamicComponents;
                    #endregion

                    BlockTableRecord space = (BlockTableRecord)
                        tx.GetObject(localDb.CurrentSpaceId, OpenMode.ForWrite);
                    BlockTable bt = (BlockTable)
                        tx.GetObject(localDb.BlockTableId, OpenMode.ForWrite);

                    #region Create layer for afstandsmarkering
                    string afstandsMarkeringLayerName = "0-PROFILE_AFSTANDS_MARKERING";
                    using (Transaction txLag = localDb.TransactionManager.StartTransaction())
                    {
                        LayerTable lt = (LayerTable)
                            txLag.GetObject(localDb.LayerTableId, OpenMode.ForRead);

                        if (!lt.Has(afstandsMarkeringLayerName))
                        {
                            LayerTableRecord ltr = new LayerTableRecord();
                            ltr.Name = afstandsMarkeringLayerName;
                            ltr.Color = Color.FromColorIndex(ColorMethod.ByAci, 0);
                            ltr.LineWeight = LineWeight.LineWeight000;

                            //Make layertable writable
                            lt.CheckOrOpenForWrite();

                            //Add the new layer to layer table
                            Oid ltId = lt.Add(ltr);
                            txLag.AddNewlyCreatedDBObject(ltr, true);
                        }
                        txLag.Commit();
                    }
                    #endregion

                    #region Instantiate property set manager
                    PSetDefs.DriCrossingData driCrossingData = new PSetDefs.DriCrossingData();
                    PropertySetManager psmDriCrossingData = new PropertySetManager(
                        localDb,
                        driCrossingData.SetName
                    );

                    PropertySetManager psmPipeLineData = new PropertySetManager(
                        fremDb,
                        PSetDefs.DefinedSets.DriPipelineData
                    );
                    PSetDefs.DriPipelineData driPipelineData = new PSetDefs.DriPipelineData();
                    #endregion

                    if (pvs == null)
                        pvs = localDb.HashSetIdsOfType<ProfileView>();
                    foreach (ProfileView pv in pvs.Select(x => x.Go<ProfileView>(tx)))
                    {
                        #region Variables declaration
                        System.Windows.Forms.Application.DoEvents();
                        Alignment al = pv.AlignmentId.Go<Alignment>(tx);
                        Point3d pvOrigin = pv.Location;
                        double originX = pvOrigin.X;
                        double originY = pvOrigin.Y;

                        double pvStStart = pv.StationStart;
                        double pvStEnd = pv.StationEnd;
                        double pvElBottom = pv.ElevationMin;
                        double pvElTop = pv.ElevationMax;
                        double pvLength = pvStEnd - pvStStart;
                        double stepLength = 0.1;
                        int nrOfSteps = (int)(pvLength / stepLength);
                        #endregion

                        #region GetCurvesAndBRs from fremtidig
                        HashSet<Curve> curves = allCurves
                            .Where(x =>
                                psmPipeLineData.FilterPropetyString(
                                    x,
                                    driPipelineData.BelongsToAlignment,
                                    al.Name
                                )
                            )
                            .ToHashSet();

                        HashSet<BlockReference> brs = allBrs
                            .Where(x =>
                                psmPipeLineData.FilterPropetyString(
                                    x,
                                    driPipelineData.BelongsToAlignment,
                                    al.Name
                                )
                            )
                            .ToHashSet();
                        prdDbg($"Curves: {curves.Count}, Components: {brs.Count}");
                        if (curves.Count == 0 && brs.Count == 0)
                            throw new System.Exception(
                                $"Alignment {al.Name} har ikke Polylinjer eller Blokke tilføjet!"
                            );
                        #endregion

                        #region Build size array
                        IPipelineV2 pipeline = PipelineV2Factory.Create(
                            curves.Cast<Entity>().Union(brs),
                            al
                        );
                        IPipelineSizeArrayV2 sizeArray = PipelineSizeArrayFactory.CreateSizeArray(
                            pipeline
                        );
                        prdDbg(sizeArray.ToString());
                        #endregion

                        #region Blockrefs and labels
                        BlockTableRecord btr;
                        if (bt.Has(pv.Name))
                        {
                            btr = bt[pv.Name].Go<BlockTableRecord>(tx, OpenMode.ForWrite);
                        }
                        else
                            throw new System.Exception($"Block {pv.Name} is missing!");

                        ObjectIdCollection brefIds = btr.GetBlockReferenceIds(true, true);
                        if (brefIds.Count == 0)
                            throw new System.Exception(
                                $"Block {pv.Name} does not have any references!"
                            );
                        Oid brefId = brefIds[0];
                        BlockReference bref = brefId.Go<BlockReference>(tx);

                        bool wasScaled = false;
                        if (Math.Abs(bref.ScaleFactors.Y - 2.5) < 0.0001)
                        {
                            wasScaled = true;
                            prdDbg("Scaled block detected!");
                            bref.CheckOrOpenForWrite();
                            bref.ScaleFactors = new Scale3d(1, 1, 1);
                        }

                        bool styleExaggarated = false;
                        Oid originalStyleId = default;
                        #region Profile view styles
                        if (pv.StyleName != "PROFILE VIEW L TO R NO SCALE")
                        {
                            styleExaggarated = true;
                            originalStyleId = pv.StyleId;

                            Oid newStyleId = civilDoc.Styles.ProfileViewStyles[
                                "PROFILE VIEW L TO R NO SCALE"
                            ];
                            pv.CheckOrOpenForWrite();
                            pv.StyleId = newStyleId;
                        }
                        #endregion

                        HashSet<ProfileProjectionLabel> ppls =
                            localDb.HashSetOfType<ProfileProjectionLabel>(tx);
                        #endregion

                        foreach (ProfileProjectionLabel ppl in ppls)
                        {
                            Oid pId = ppl.FeatureId;
                            if (!pId.IsDerivedFrom<CogoPoint>())
                                continue;
                            CogoPoint cp = pId.Go<CogoPoint>(tx);

                            if (
                                psmDriCrossingData.ReadPropertyString(cp, driCrossingData.Alignment)
                                != al.Name
                            )
                                continue;

                            string handle = psmDriCrossingData.ReadPropertyString(
                                cp,
                                driCrossingData.SourceEntityHandle
                            );

                            if (handle.IsNoE())
                                throw new System.Exception($"Handle is empty for {cp.Handle}!");

                            bool isRelocatable = psmDriCrossingData.ReadPropertyBool(
                                cp,
                                driCrossingData.CanBeRelocated
                            );

                            Entity originalEnt = lman.GetEntityByHandle(handle);

                            if (originalEnt == null)
                                throw new System.Exception(
                                    $"Entity with handle {handle} not found!"
                                );

                            //Determine type and distance
                            string distanceType = krydsninger.Distance(originalEnt.Layer) ?? "";
                            string blockType = krydsninger.Block(originalEnt.Layer) ?? "";
                            string distance = distances.Distance(distanceType) ?? "";
                            if (string.IsNullOrEmpty(distance))
                                throw new System.Exception(
                                    $"Distance not found for {distanceType}! Layer: {originalEnt.Layer}"
                                );
                            int originalDia = psmDriCrossingData.ReadPropertyInt(
                                cp,
                                driCrossingData.Diameter
                            );

                            double dia = Convert.ToDouble(originalDia) / 1000;
                            if (dia == 0)
                                dia = 0.11;

                            //Determine kOd
                            double station = 0;
                            double elevation = 0;

                            try
                            {
                                if (
                                    !pv.FindStationAndElevationAtXY(
                                        ppl.LabelLocation.X,
                                        ppl.LabelLocation.Y,
                                        ref station,
                                        ref elevation
                                    )
                                )
                                    throw new System.Exception(
                                        $"Point {ppl.Handle} couldn't finde elevation and station!!!"
                                    );
                            }
                            catch (System.Exception)
                            {
                                //prdDbg($"Point {ppl.Handle} couldn't finde elevation and station!!!");
                                continue;
                            }

                            double kappeOd = 0;
                            for (int i = 0; i < sizeArray.Length; i++)
                            {
                                if (station <= sizeArray[i].EndStation)
                                {
                                    kappeOd = sizeArray[i].Kod / 1000;
                                    break;
                                }
                            }

                            if (blockType.IsNotNoE())
                            {
                                IProfileViewSymbol symbol =
                                    ProfileViewSymbolFactory.GetProfileViewSymbol(blockType);

                                Point3d labelLocation = ppl.LabelLocation;
                                labelLocation = labelLocation.TransformBy(
                                    bref.BlockTransform.Inverse()
                                );
                                symbol.CreateDistances(
                                    btr,
                                    bref.BlockTransform.Inverse(),
                                    labelLocation,
                                    dia,
                                    afstandsMarkeringLayerName,
                                    distance,
                                    kappeOd,
                                    isRelocatable
                                );
                            }

                            Circle circle = null;
                            switch (blockType)
                            {
                                //case "Cirkel, Bund":
                                //    {
                                //        foreach (Oid oid in btr)
                                //        {
                                //            if (!oid.IsDerivedFrom<Circle>()) continue;
                                //            Circle tempC = oid.Go<Circle>(tx);
                                //            //prdDbg("C: " + tempC.Center.ToString());
                                //            Point3d theoreticalLocation = new Point3d(ppl.LabelLocation.X, ppl.LabelLocation.Y + (dia / 2), 0);
                                //            theoreticalLocation = theoreticalLocation.TransformBy(bref.BlockTransform.Inverse());
                                //            //prdDbg("T: " + theoreticalLocation.ToString());
                                //            //prdDbg($"dX: {tempC.Center.X - theoreticalLocation.X}, dY: {tempC.Center.Y - theoreticalLocation.Y}");
                                //            if (tempC.Center.DistanceHorizontalTo(theoreticalLocation) < 0.0001)
                                //            {
                                //                //prdDbg("Found Cirkel, Bund!");
                                //                circle = tempC;
                                //                break;
                                //            }
                                //        }
                                //    }
                                //    break;
                                //case "Cirkel, Top":
                                //    {
                                //        foreach (Oid oid in btr)
                                //        {
                                //            if (!oid.IsDerivedFrom<Circle>()) continue;
                                //            Circle tempC = oid.Go<Circle>(tx);
                                //            Point3d theoreticalLocation = new Point3d(ppl.LabelLocation.X, ppl.LabelLocation.Y - (dia / 2), 0);
                                //            theoreticalLocation = theoreticalLocation.TransformBy(bref.BlockTransform.Inverse());
                                //            if (tempC.Center.DistanceHorizontalTo(theoreticalLocation) < 0.0001)
                                //            {
                                //                //prdDbg("Found Cirkel, Top!");
                                //                circle = tempC;
                                //                break;
                                //            }
                                //        }
                                //    }
                                //    break;
                                //case "EL 0.4kV":
                                //    foreach (Oid oid in btr)
                                //    {
                                //        if (!oid.IsDerivedFrom<BlockReference>()) continue;
                                //        BlockReference tempBref = oid.Go<BlockReference>(tx);
                                //        //prdDbg("C: " + tempBref.Position.ToString());
                                //        BlockTableRecord tempBtr = tempBref.BlockTableRecord.Go<BlockTableRecord>(tx);
                                //        Point3d theoreticalLocation = new Point3d(ppl.LabelLocation.X, ppl.LabelLocation.Y, 0);
                                //        theoreticalLocation = theoreticalLocation.TransformBy(bref.BlockTransform.Inverse());
                                //        //prdDbg("T: " + theoreticalLocation.ToString());
                                //        //prdDbg($"dX: {tempBref.Position.X - theoreticalLocation.X}, dY: {tempBref.Position.Y - theoreticalLocation.Y}");
                                //        if (tempBref.Position.DistanceHorizontalTo(theoreticalLocation) < 0.0001)
                                //        {
                                //            //prdDbg("Found block!");
                                //            Extents3d ext = tempBref.GeometricExtents;
                                //            //prdDbg(ext.ToString());
                                //            using (Polyline pl = new Polyline(4))
                                //            {
                                //                pl.AddVertexAt(0, new Point2d(ext.MinPoint.X, ext.MinPoint.Y), 0.0, 0.0, 0.0);
                                //                pl.AddVertexAt(1, new Point2d(ext.MinPoint.X, ext.MaxPoint.Y), 0.0, 0.0, 0.0);
                                //                pl.AddVertexAt(2, new Point2d(ext.MaxPoint.X, ext.MaxPoint.Y), 0.0, 0.0, 0.0);
                                //                pl.AddVertexAt(3, new Point2d(ext.MaxPoint.X, ext.MinPoint.Y), 0.0, 0.0, 0.0);
                                //                pl.Closed = true;
                                //                pl.SetDatabaseDefaults();
                                //                pl.ReverseCurve();

                                //                using (DBObjectCollection col = pl.GetOffsetCurves(distance))
                                //                {
                                //                    foreach (var obj in col)
                                //                    {
                                //                        Entity ent = (Entity)obj;
                                //                        ent.Layer = afstandsMarkeringLayerName;
                                //                        btr.AppendEntity(ent);
                                //                        tx.AddNewlyCreatedDBObject(ent, true);
                                //                    }
                                //                }
                                //                using (DBObjectCollection col = pl.GetOffsetCurves(distance + kappeOd / 2))
                                //                {
                                //                    foreach (var obj in col)
                                //                    {
                                //                        Entity ent = (Entity)obj;
                                //                        ent.Layer = afstandsMarkeringLayerName;
                                //                        btr.AppendEntity(ent);
                                //                        tx.AddNewlyCreatedDBObject(ent, true);
                                //                    }
                                //                }
                                //            }
                                //            break;
                                //        }
                                //    }
                                //    break;
                                default:
                                    break;
                            }

                            //if (circle != null)
                            //{
                            //    using (DBObjectCollection col = circle.GetOffsetCurves(distance))
                            //    {
                            //        foreach (var obj in col)
                            //        {
                            //            Entity ent = (Entity)obj;
                            //            ent.Layer = afstandsMarkeringLayerName;
                            //            btr.AppendEntity(ent);
                            //            tx.AddNewlyCreatedDBObject(ent, true);
                            //        }
                            //    }
                            //    using (DBObjectCollection col = circle.GetOffsetCurves(distance + kappeOd / 2))
                            //    {
                            //        foreach (var obj in col)
                            //        {
                            //            Entity ent = (Entity)obj;
                            //            ent.Layer = afstandsMarkeringLayerName;
                            //            btr.AppendEntity(ent);
                            //            tx.AddNewlyCreatedDBObject(ent, true);
                            //        }
                            //    }
                            //}
                        }

                        //Update block references
                        ObjectIdCollection brsToUpdate = btr.GetBlockReferenceIds(true, true);
                        foreach (Oid oid in brsToUpdate)
                        {
                            BlockReference br = oid.Go<BlockReference>(tx, OpenMode.ForWrite);
                            br.RecordGraphicsModified(true);
                        }

                        if (wasScaled)
                        {
                            prdDbg("Scaling block back!");
                            bref.CheckOrOpenForWrite();
                            bref.ScaleFactors = new Scale3d(1, 2.5, 1);
                        }

                        if (styleExaggarated)
                        {
                            pv.CheckOrOpenForWrite();
                            pv.StyleId = originalStyleId;
                        }
                    }
                }
                catch (System.Exception ex)
                {
                    fremTx.Abort();
                    fremTx.Dispose();
                    fremDb.Dispose();

                    lman.Dispose(true);

                    tx.Abort();
                    prdDbg(ex);
                    return;
                }
                fremTx.Abort();
                fremTx.Dispose();
                fremDb.Dispose();

                lman.Dispose(true);

                tx.Commit();
            }
        }

        /// <command>UPDATESINGLEPROFILEVIEW</command>
        /// <summary>
        /// Regenerates a single profile view with all detailing.
        /// NOTE: MIDT profile must either be drawn fully or not at all. Half drawn or empty profiles will cause errors.
        /// </summary>
        /// <category>Longitudinal Profiles</category>
        [CommandMethod("UPDATESINGLEPROFILEVIEW")]
        public void updatesingleprofileview()
        {
            var dro = DataReferencesOptions.Create();
            if (dro == null) return;
            DataManager dm = new DataManager(dro);
            using var surfaceDb = dm.Surface();
            using var stx = surfaceDb.TransactionManager.StartTransaction();
            var surface = surfaceDb.HashSetOfType<TinSurface>(stx).FirstOrDefault();
            if (surface == null)
            {
                prdDbg("\nNo surface found in the specified DataReferencesOptions.");
                return;
            }

            updatesingleprofileviewmethod(Oid.Null, dro, surface);
        }

        public void updatesingleprofileviewmethod(
            Oid profileViewId,
            DataReferencesOptions? dro = null,
            CivSurface? surface = null
        )
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database localDb = docCol.MdiActiveDocument.Database;
            Editor editor = docCol.MdiActiveDocument.Editor;
            Document doc = Application.DocumentManager.MdiActiveDocument;

            Oid pvId;

            if (profileViewId == Oid.Null)
            {
                PromptEntityOptions promptEntityOptions2 = new PromptEntityOptions(
                    "\n Select a ProfileView to update: "
                );
                promptEntityOptions2.SetRejectMessage("\n Not a ProfileView");
                promptEntityOptions2.AddAllowedClass(typeof(ProfileView), true);
                PromptEntityResult entity2 = editor.GetEntity(promptEntityOptions2);
                if (((PromptResult)entity2).Status != PromptStatus.OK)
                    return;
                pvId = entity2.ObjectId;
            }
            else
                pvId = profileViewId;

            if (dro == null)
            {
                dro = DataReferencesOptions.Create();
                if (dro == null) return;
                if (dro.ProjectName.IsNoE() || dro.EtapeName.IsNoE())
                    return;
            }

            string activeLayer;

            using (Transaction tx = localDb.TransactionManager.StartTransaction())
            {
                try
                {
                    var ltr = (LayerTableRecord)tx.GetObject(localDb.Clayer, OpenMode.ForRead);
                    activeLayer = ltr?.Name ?? "0";
                    tx.Commit();
                }
                catch (System.Exception ex)
                {
                    prdDbg(ex);
                    tx.Abort();
                    return;
                }
            }

            using (doc.LockDocument())
            using (Transaction tx = localDb.TransactionManager.StartTransaction())
            {
                try
                {
                    var lt = (LayerTable)tx.GetObject(localDb.LayerTableId, OpenMode.ForRead);
                    localDb.Clayer = lt["0"];
                    tx.Commit();
                }
                catch (System.Exception ex)
                {
                    prdDbg(ex);
                    tx.Abort();
                    return;
                }
            }

            PropertySetManager.UpdatePropertySetDefinition(
                localDb,
                PSetDefs.DefinedSets.DriSourceReference
            );

            PropertySetManager.UpdatePropertySetDefinition(
                localDb,
                PSetDefs.DefinedSets.DriCrossingData
            );

            Point3d originalProfileViewLocation = default;
            double originalStStart;
            double originalStEnd;
            Extents3d bufferedOriginalBbox = default;
            Oid alId = Oid.Null;

            // Preserve user-placed Station Elevation Labels across the view rebuild.
            // The ProfileView is erased below (taking its owned labels with it), so we
            // capture each label's station/elevation, styles, and dragged offset here
            // and re-create them on the freshly built view afterwards.
            string? pvName = null;
            var savedStnElevLabels =
                new List<(double station, double elevation, Oid styleId, Vector3d offset)>();

            using (Transaction tx = localDb.TransactionManager.StartTransaction())
            {
                try
                {
                    #region Get Profile view and location
                    ProfileView pv = pvId.Go<ProfileView>(tx);
                    pvName = pv.Name;
                    prdDbg($"Updating ProfileView: {pv.Name}");
                    System.Windows.Forms.Application.DoEvents();

                    originalProfileViewLocation = pv.Location;
                    originalStStart = pv.StationStart;
                    originalStEnd = pv.StationEnd;
                    bufferedOriginalBbox = pv.GetBufferedXYGeometricExtents(5.0);
                    //Debug
                    //bufferedOriginalBbox.DrawExtents(localDb);
                    #endregion

                    #region Erase detailing block
                    var detailingBlock = localDb.GetBlockReferenceByName(pv.Name).FirstOrDefault();

                    if (detailingBlock == default)
                        prdDbg($"Detailing block {pv.Name} was not found!");
                    else
                    {
                        detailingBlock.CheckOrOpenForWrite();
                        detailingBlock.Erase(true);
                    }
                    #endregion

                    Alignment al = pv.AlignmentId.Go<Alignment>(tx);
                    alId = al.Id;
                    Polyline alPline = al.GetPolyline().Go<Polyline>(tx);

                    #region Erase PV CogoPoints
                    PropertySetManager psm = new PropertySetManager(
                        localDb,
                        PSetDefs.DefinedSets.DriCrossingData
                    );
                    PSetDefs.DriCrossingData psDef = new PSetDefs.DriCrossingData();

                    //Delete all pv cogos
                    var allCogos = localDb.HashSetOfType<CogoPoint>(tx);
                    var alCogos = allCogos.Where(x =>
                        psm.FilterPropetyString(x, psDef.Alignment, al.Name)
                    );
                    foreach (var item in alCogos)
                    {
                        double cogoStation = alPline.GetDistAtPoint(
                            alPline.GetClosestPointTo(item.Location, false)
                        );

                        if (cogoStation >= originalStStart && cogoStation <= originalStEnd)
                        {
                            item.CheckOrOpenForWrite();
                            item.Erase();
                        }
                    }
                    #endregion

                    #region Capture Station Elevation Labels before erasing the view
                    foreach (var lbl in localDb.HashSetOfType<StationElevationLabel>(tx))
                    {
                        // Guard each label individually: a single unreadable label
                        // (e.g. FindXYAtStationAndElevation throwing on an out-of-range
                        // elevation) must not abort the whole erase/rebuild transaction.
                        try
                        {
                            if (lbl.ViewId != pvId) continue;

                            double lblSta = lbl.Station;
                            double lblElev = lbl.Elevation;
                            double ax = 0.0, ay = 0.0;
                            pv.FindXYAtStationAndElevation(lblSta, lblElev, ref ax, ref ay);
                            Vector3d offset = lbl.LabelLocation - new Point3d(ax, ay, 0.0);

                            savedStnElevLabels.Add(
                                (lblSta, lblElev, lbl.StyleId, offset));
                        }
                        catch (System.Exception ex)
                        {
                            prdDbg($"Skipped capturing a Station Elevation Label: {ex.Message}");
                        }
                    }
                    if (savedStnElevLabels.Count > 0)
                        prdDbg($"Captured {savedStnElevLabels.Count} Station Elevation " +
                            $"Label(s) for restoration.");
                    #endregion

                    #region Erase PV
                    pv.CheckOrOpenForWrite();
                    pv.Erase(true);
                    #endregion

                    #region Erase polylines and points from prelim profile
                    HashSet<DBPoint> points = localDb.HashSetOfType<DBPoint>(tx);
                    foreach (var item in points)
                    {
                        if (!bufferedOriginalBbox.IsPointInsideXY(item.Position))
                            continue;

                        item.CheckOrOpenForWrite();
                        item.Erase(true);
                    }
                    #endregion

                    #region Erase existing surface profile and create new one
                    ObjectIdCollection profs = al.GetProfileIds();
                    string surfaceProfName;
                    foreach (Oid item in profs)
                    {
                        Profile prof = item.Go<Profile>(tx);
                        if (!prof.Name.EndsWith("_surface_P"))
                            continue;
                        surfaceProfName = prof.Name;
                        prof.CheckOrOpenForWrite();
                        prof.Erase(true);
                    }
                    #endregion

                    alPline.CheckOrOpenForWrite();
                    alPline.Erase();
                }
                catch (System.Exception ex)
                {
                    tx.Abort();
                    prdDbg(ex);
                }
                tx.Commit();
            }

            using (Transaction tx = localDb.TransactionManager.StartTransaction())
            {
                try
                {
                    Alignment al = alId.Go<Alignment>(tx);
                    createsurfaceprofilesmethod(dro, new List<Alignment>() { al }, surface);
                    createprofileviewsmethod(originalProfileViewLocation);
                    createlerdatapssmethod2(dro, surface, new List<Alignment>() { al });
                    populateprofilesmethod(dro, al.GetProfileViewIds().ToHashSet());
                    colorizealllerlayersmethod();
                    createprofilesmethod(dro, new HashSet<Alignment> { al });
                    createdetailingpreliminarymethod(dro, null, new HashSet<Alignment> { al });
                    staggerlabelsallmethod(null, al.GetProfileViewIds().ToHashSet());
                }
                catch (System.Exception ex)
                {
                    tx.Abort();
                    prdDbg(ex);
                }
                tx.Commit();
            }

            using (Transaction tx = localDb.TransactionManager.StartTransaction())
            {
                try
                {
                    Alignment al = alId.Go<Alignment>(tx);
                    populatedistancesmethod(dro, al.GetProfileViewIds().ToHashSet());
                }
                catch (System.Exception ex)
                {
                    tx.Abort();
                    prdDbg(ex);
                }
                tx.Commit();
            }

            #region Restore captured Station Elevation Labels onto the rebuilt view
            if (savedStnElevLabels.Count > 0)
            {
                using (Transaction tx = localDb.TransactionManager.StartTransaction())
                {
                    try
                    {
                        ProfileView? newPv = localDb.ListOfType<ProfileView>(tx)
                            .FirstOrDefault(x => x.Name == pvName);

                        if (newPv == null)
                            prdDbg($"Could not find rebuilt ProfileView '{pvName}'; " +
                                $"{savedStnElevLabels.Count} Station Elevation Label(s) not restored.");
                        else
                        {
                            // StationElevationLabel.Create requires a marker style, but the
                            // label never exposes the original back. Reuse the project's
                            // canonical marker (same one used elsewhere for these labels).
                            var markerStyles = CivilApplication.ActiveDocument.Styles.MarkerStyles;
                            Oid markerStyleId;
                            try { markerStyleId = markerStyles["Basic Circle with Cross"]; }
                            catch (System.Exception) { markerStyleId = markerStyles.FirstOrDefault(); }

                            int restored = 0;
                            foreach (var s in savedStnElevLabels)
                            {
                                try
                                {
                                    Oid newLblId = StationElevationLabel.Create(
                                        newPv.Id, s.styleId, markerStyleId,
                                        s.station, s.elevation);
                                    var newLbl = newLblId.Go<StationElevationLabel>(
                                        tx, OpenMode.ForWrite);
                                    double ax = 0.0, ay = 0.0;
                                    newPv.FindXYAtStationAndElevation(
                                        s.station, s.elevation, ref ax, ref ay);
                                    newLbl.LabelLocation =
                                        new Point3d(ax, ay, 0.0) + s.offset;
                                    restored++;
                                }
                                catch (System.Exception ex)
                                {
                                    prdDbg($"Failed to restore Station Elevation Label at " +
                                        $"(Sta: {s.station:F3}, El: {s.elevation:F3}): " +
                                        $"{ex.Message}");
                                }
                            }
                            prdDbg($"Restored {restored}/{savedStnElevLabels.Count} " +
                                $"Station Elevation Label(s).");
                        }
                    }
                    catch (System.Exception ex)
                    {
                        tx.Abort();
                        prdDbg(ex);
                    }
                    tx.Commit();
                }
            }
            #endregion

            using (doc.LockDocument())
            using (Transaction tx = localDb.TransactionManager.StartTransaction())
            {
                try
                {
                    var lt = (LayerTable)tx.GetObject(localDb.LayerTableId, OpenMode.ForRead);
                    localDb.Clayer = lt[activeLayer];
                    tx.Commit();
                }
                catch (System.Exception ex)
                {
                    prdDbg(ex);
                    tx.Abort();
                    return;
                }
            }

            prdDbg("Update finished! Run AUDIT (Y) to clean up drawing!");
        }

        /// <command>UPDATEPROFILEVIEWs</command>
        /// <summary>
        /// Regenerates all longitudinal profile views in drawing with all detailing.
        /// NOTE: MIDT profiles must either be drawn fully or not at all. Half drawn or empty profiles will cause errors.
        /// </summary>
        /// <category>Longitudinal Profiles</category>
        [CommandMethod("UPDATEPROFILEVIEWS")]
        public void updateprofileviews()
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database localDb = docCol.MdiActiveDocument.Database;
            Editor editor = docCol.MdiActiveDocument.Editor;

            var dro = DataReferencesOptions.Create();
            if (dro == null) return;
            if (dro.ProjectName.IsNoE() || dro.EtapeName.IsNoE())
                return;

            PropertySetManager.UpdatePropertySetDefinition(
                localDb,
                PSetDefs.DefinedSets.DriSourceReference
            );

            var pvIds = localDb.HashSetIdsOfType<ProfileView>();

            DataManager dm = new(dro);
            using Database surfaceDb = dm.Surface();
            using Transaction surfaceTx = surfaceDb.TransactionManager.StartTransaction();

            CivSurface? surface = null;
            try
            {
                surface =
                    surfaceDb.HashSetOfType<TinSurface>(surfaceTx).FirstOrDefault() as CivSurface;
            }
            catch (System.Exception)
            {
                surfaceTx.Abort();
                return;
            }

            if (surface == null)
            {
                editor.WriteMessage("\nSurface could not be loaded from the xref!");
                surfaceTx.Abort();
                return;
            }

            foreach (Oid pvId in pvIds)
            {
                updatesingleprofileviewmethod(pvId, dro, surface);
            }
        }

        /// <command>CALCULATEEXCAVATIONVOLUMES</command>
        /// <summary>
        /// Calculates excavation volumes for profiles. The volumes are based on standard
        /// trench widths from company standard cross section detail drawings.
        /// </summary>
        /// <category>Longitudinal Profiles</category>
        [CommandMethod("CALCULATEEXCAVATIONVOLUMES")]
        public void calculateexcavationvolumes()
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database localDb = docCol.MdiActiveDocument.Database;

            #region Open fremtidig db and get entities
            var dro = DataReferencesOptions.Create();
            if (dro == null) return;
            var dm = new DataManager(dro);

            // open the xref database
            using Database fremDb = dm.Fremtid();
            using Transaction fremTx = fremDb.TransactionManager.StartTransaction();            
            #endregion

            using (Transaction tx = localDb.TransactionManager.StartTransaction())
            {
                try
                {
                    #region Initialize PS for Alignment
                    PropertySetManager psmPipeLineData = new PropertySetManager(
                        fremDb,
                        PSetDefs.DefinedSets.DriPipelineData
                    );
                    PSetDefs.DriPipelineData driPipelineData = new PSetDefs.DriPipelineData();
                    #endregion

                    List<TrenchSamplingPoint> trenchSamplingPoints =
                        new List<TrenchSamplingPoint>();

                    var als = localDb.ListOfType<Alignment>(tx).OrderBy(x => x.Name);
                    foreach (Alignment al in als)
                    {
                        prdDbg(al.Name);
                        #region Get alignment profiles and profileview
                        ObjectIdCollection pids = al.GetProfileIds();
                        ObjectIdCollection vids = al.GetProfileViewIds();

                        Profile surfaceProfile = default;
                        Profile bundProfile = default;

                        foreach (Profile p in pids.Entities<Profile>(tx))
                        {
                            if (p.Name.Contains("_surface_P"))
                                surfaceProfile = p;
                            if (p.Name.Contains("BUND"))
                                bundProfile = p;
                        }

                        if (surfaceProfile == default)
                            throw new System.Exception(
                                $"Alignment {al.Name} cannot find surface profile!"
                            );
                        if (bundProfile == default)
                            throw new System.Exception(
                                $"Alignment {al.Name} cannot find surface profile!"
                            );

                        var vs = vids.Entities<ProfileView>(tx);
                        if (vs.Count() > 1 || vs.Count() < 1)
                            throw new System.Exception(
                                $"Alignment {al.Name} does not have required number of profile views!\n"
                                    + $"Has {vs.Count()} but we are expecting 1."
                            );
                        #endregion                        

                        #region Build size array
                        var sizeArray =
                            PipelineSizeArrayFactory.CreateSizeArray(
                                PipelineV2Factory.Create(
                                    fremDb.GetFjvEntities(tx).Where(x =>
                                    psmPipeLineData.FilterPropetyString(
                                        x,
                                        driPipelineData.BelongsToAlignment,
                                        al.Name)), al));
                        //prdDbg(sizeArray.ToString());
                        #endregion

                        #region Gather sampling points
                        double stepLength = 0.1;
                        double alLength = al.Length;
                        int nrOfSteps = (int)(alLength / stepLength);

                        for (int i = 0; i < nrOfSteps + 1; i++)
                        {
                            double currentStation = stepLength * i;
                            if (i == nrOfSteps)
                                currentStation = al.Length;

                            double tk = 0;
                            double bk = 0;

                            double sampledElevation = 0;
                            if (
                                surfaceProfile.SampleElevation(currentStation, ref sampledElevation)
                            )
                                tk = sampledElevation;
                            else
                                continue;
                            if (bundProfile.SampleElevation(currentStation, ref sampledElevation))
                                bk = sampledElevation;
                            else
                                continue;

                            SizeEntryV2 se = sizeArray.GetSizeAtStation(currentStation);

                            if (se.Equals(default(SizeEntryV2)))
                            {
                                prdDbg($"Station {currentStation} failed to get SizeEntry!");
                                continue;
                            }

                            string key = $"{se.DN}-{se.System}-{se.Type}-{se.Series}";

                            double tw = GetTrenchWidth(se.DN, se.System, se.Type, se.Series);
                            if (tw == 0)
                                continue;

                            TrenchSamplingPoint tsp = new TrenchSamplingPoint(
                                tk,
                                bk,
                                tw / 1000.0,
                                stepLength,
                                key
                            );
                            trenchSamplingPoints.Add(tsp);
                        }
                        #endregion

                        System.Windows.Forms.Application.DoEvents();
                    }

                    #region Analyze sampling points
                    var groups = trenchSamplingPoints.GroupBy(x => x.Key).OrderBy(x => x.Key);

                    // 1. Define headers for the table.
                    string headerTypeGrav = "Type grav";
                    string headerBredde = "Bredde [mm]";
                    string headerLængde = "Længde [m]";
                    string headerGnsDybde = "Gns. dybde [m]";
                    string headerVolumen = "Volumen (m³)";
                    string separator = " || ";

                    // 2. Calculate the maximum width of each column.
                    int maxTypeGravLength = Math.Max(
                        headerTypeGrav.Length,
                        trenchSamplingPoints.Max(p => p.Key.Length)
                    );
                    int maxBreddeLength = Math.Max(
                        headerBredde.Length,
                        (trenchSamplingPoints.Max(p => p.Width * 1000).ToString("F0").Length)
                    );
                    int maxLængdeLength = Math.Max(
                        headerLængde.Length,
                        (trenchSamplingPoints.Max(p => p.StepLength).ToString("F2").Length)
                    );
                    int maxGnsDybdeLength = Math.Max(
                        headerGnsDybde.Length,
                        (trenchSamplingPoints.Max(p => p.Depth).ToString("F2").Length)
                    );
                    int maxVolumenLength = Math.Max(
                        headerVolumen.Length,
                        (trenchSamplingPoints.Max(p => p.Volume).ToString("F2").Length)
                    );

                    // Initialize the result with headers
                    string result =
                        $"{headerTypeGrav.PadLeft(maxTypeGravLength)}{separator}{headerBredde.PadLeft(maxBreddeLength)}{separator}{headerLængde.PadLeft(maxLængdeLength)}{separator}{headerGnsDybde.PadLeft(maxGnsDybdeLength)}{separator}{headerVolumen.PadLeft(maxVolumenLength)}\n";
                    result +=
                        new string(
                            '-',
                            maxTypeGravLength
                                + maxBreddeLength
                                + maxLængdeLength
                                + maxGnsDybdeLength
                                + maxVolumenLength
                                + 4 * separator.Length
                        ) + "\n";

                    foreach (var group in groups)
                    {
                        string typeGrav = group.Key.PadLeft(maxTypeGravLength);
                        string bredde = (group.First().Width * 1000)
                            .ToString("F0")
                            .PadLeft(maxBreddeLength);
                        string længde = group
                            .Sum(x => x.StepLength)
                            .ToString("F2")
                            .PadLeft(maxLængdeLength);

                        // Calculate the weighted average depth
                        double weightedAverageDepth =
                            group.Sum(x => x.Depth * x.StepLength) / group.Sum(x => x.StepLength);
                        string gnsDybde = weightedAverageDepth
                            .ToString("F4")
                            .PadLeft(maxGnsDybdeLength);

                        string volumen = group
                            .Sum(x => x.Volume)
                            .ToString("F2")
                            .PadLeft(maxVolumenLength);

                        result +=
                            $"{typeGrav}{separator}{bredde}{separator}{længde}{separator}{gnsDybde}{separator}{volumen}\n";
                    }

                    //Total of volumen
                    double totalVolume = trenchSamplingPoints.Sum(x => x.Volume);

                    // Calculate the padding required for the "Total:" label
                    int totalLabelPadding =
                        maxTypeGravLength
                        + separator.Length
                        + maxBreddeLength
                        + separator.Length
                        + maxLængdeLength
                        + separator.Length
                        + maxGnsDybdeLength
                        + separator.Length;

                    // Append the total to the result
                    result +=
                        $"Total:".PadLeft(totalLabelPadding)
                        + $"{totalVolume.ToString("F2").PadLeft(maxVolumenLength)}\n";

                    prdDbg(result);

                    //CSV EXPORT
                    separator = ";";

                    // Initialize the result with headers
                    StringBuilder resultBuilder = new StringBuilder();
                    resultBuilder.AppendLine(
                        $"{headerTypeGrav}{separator}{headerBredde}{separator}{headerLængde}{separator}{headerGnsDybde}{separator}{headerVolumen}"
                    );

                    foreach (var group in groups)
                    {
                        string typeGrav = group.Key;
                        string bredde = (group.First().Width * 1000).ToString("F0");
                        string længde = group.Sum(x => x.StepLength).ToString("F2");

                        // Calculate the weighted average depth
                        double weightedAverageDepth =
                            group.Sum(x => x.Depth * x.StepLength) / group.Sum(x => x.StepLength);
                        string gnsDybde = weightedAverageDepth.ToString("F4");

                        string volumen = group.Sum(x => x.Volume).ToString("F2");

                        resultBuilder.AppendLine(
                            $"{typeGrav}{separator}{bredde}{separator}{længde}{separator}{gnsDybde}{separator}{volumen}"
                        );
                    }

                    //Total of volumen
                    //double totalVolume = trenchSamplingPoints.Sum(x => x.Volume);
                    resultBuilder.AppendLine(
                        $"{separator}{separator}{separator}Total:{separator}{totalVolume.ToString("F2")}"
                    );

                    result = resultBuilder.ToString();

                    // After constructing the result string:
                    string outputPath = @"C:\Temp\voluminer.csv"; // Replace with your desired path
                    OutputWriter(outputPath, result, true);

                    prdDbg($"Table exported to: {outputPath}");

                    string DumpGroupToString(IEnumerable<TrenchSamplingPoint> group)
                    {
                        StringBuilder sb = new StringBuilder();

                        sb.AppendLine("Key | Depth | Width | StepLength | Calculated Volume");

                        foreach (var point in group)
                        {
                            double calculatedVolume = point.Depth * point.Width * point.StepLength;
                            sb.AppendLine(
                                $"{point.Key} | {point.Depth} | {point.Width} | {point.StepLength} | {calculatedVolume}"
                            );
                        }

                        return sb.ToString();
                    }
                    #endregion
                }
                catch (System.Exception ex)
                {
                    prdDbg(ex);
                    tx.Abort();
                    fremTx.Abort();
                    fremTx.Dispose();
                    fremDb.Dispose();
                    return;
                }
                tx.Commit();
                fremTx.Abort();
                fremTx.Dispose();
                fremDb.Dispose();
            }
        }

        /// <command>CREATEELEVATIONREPORT</command>
        /// <summary>
        /// Creates an elevation report for all alignments in the project/phase.
        /// Elevation report is based on connections between alignments and MIDT profiles elevations at these connections.
        /// For this tool to work, GRAPHWRITE and GRAPHPIPELINES must produce meaningful results.
        /// User must input a tolerance in millimeters for acceptable deviation between profiles.
        /// </summary>
        /// <category>Longitudinal Profiles</category>
        [CommandMethod("CREATEELEVATIONREPORT")]
        public void createelevationreport()
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database localDb = docCol.MdiActiveDocument.Database;

            #region Ask for tolerance
            int tolerance = Interaction.GetInteger("Enter tolerance in MILLIMETER: ");
            if (tolerance == -1)
                return;
            #endregion

            var dro = DataReferencesOptions.Create();
            if (dro == null) return;
            var dm = new DataManager(dro);
            using Database fjvDb = dm.Fremtid();
            using Database alDb = dm.Alignments();
            HashSet<Database> længdeprofilerdbs = dm.Længdeprofiler().ToHashSet();

            using Transaction fjvTx = fjvDb.TransactionManager.StartTransaction();
            using Transaction alTx = alDb.TransactionManager.StartTransaction();

            try
            {
                var ents = fjvDb.GetFjvEntities(fjvTx, false, false);
                var als = alDb.HashSetOfType<Alignment>(alTx);

                PipelineNetwork pn = new PipelineNetwork();
                pn.CreatePipelineNetwork(ents, als);
                pn.CreatePipelineGraph();

                KoteReport.BuildGraphs(pn.PipelineGraphs);
                KoteReport.GenerateKoteReport(længdeprofilerdbs, tolerance / 1000.0);

                prdDbg("Finshed!");
            }
            catch (DebugEntityException dex)
            {
                //Two pipelines the report could not connect: their paths are
                //drawn in this drawing for the user to find them.
                prdDbg(dex);
                using Transaction dtx = localDb.TransactionManager.StartTransaction();
                foreach (Entity ent in dex.DebugEntities)
                    ent.AddEntityToDbModelSpace(localDb);
                dtx.Commit();
                return;
            }
            catch (System.Exception ex)
            {
                prdDbg(ex);
                return;
            }
            finally
            {
                fjvTx.Abort();
                fjvTx.Dispose();
                fjvDb.Dispose();

                alTx.Abort();
                alTx.Dispose();
                alDb.Dispose();

                foreach (var db in længdeprofilerdbs)
                    db.Dispose();
            }
        }

#if DEBUG
        [CommandMethod("CREATEELEVATIONREPORTDEBUG")]
        public void createelevationreportdebug()
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database localDb = docCol.MdiActiveDocument.Database;

            var dro = DataReferencesOptions.Create();
            if (dro == null) return;
            var dm = new DataManager(dro);
            using Database alDb = dm.Alignments();
            HashSet<Database> længdeprofilerdbs = dm.Længdeprofiler().ToHashSet();

            using Transaction fjvTx = localDb.TransactionManager.StartTransaction();
            using Transaction alTx = alDb.TransactionManager.StartTransaction();

            try
            {
                var ents = localDb.GetFjvEntities(fjvTx, false, false);
                var als = alDb.HashSetOfType<Alignment>(alTx);

                PipelineNetwork pn = new PipelineNetwork();
                pn.CreatePipelineNetwork(ents, als);
                pn.CreatePipelineGraph();

                KoteReport.BuildGraphs(pn.PipelineGraphs);
                KoteReport.GenerateKoteReport(længdeprofilerdbs, 50 / 1000.0);

                prdDbg("Finshed!");
            }
            catch (System.Exception ex)
            {
                prdDbg(ex);
                return;
            }
            finally
            {
                fjvTx.Abort();
                fjvTx.Dispose();

                alTx.Abort();
                alTx.Dispose();
                alDb.Dispose();

                foreach (var db in længdeprofilerdbs)
                    db.Dispose();
            }
        }

#endif
        /// <command>PLACEELEVATIONLABEL</command>
        /// <summary>
        /// Labels elevations of parent profiles on MIDT profiles.
        /// </summary>
        /// <category>Longitudinal Profiles</category>
        /// <execution>
        /// Run PLACEELEVATIONLABEL in the longitudinal-profile drawing with the appropriate parent and MIDT profiles available. It places parent-profile elevation labels on MIDT profiles using the existing project references.
        /// </execution>
        [CommandMethod("PLACEELEVATIONLABEL")]
        public void placeelevationlabel()
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database localDb = docCol.MdiActiveDocument.Database;
            CivilDocument cdoc = CivilDocument.GetCivilDocument(localDb);

            var dro = DataReferencesOptions.Create();
            if (dro == null) return;
            var dm = new DataManager(dro);
            using Database fjvDb = dm.Fremtid();
            using Database alDb = dm.Alignments();
            HashSet<Database> længdeprofilerdbs = dm.Længdeprofiler().ToHashSet();

            using var tx = localDb.TransactionManager.StartTransaction();
            using var fjvTx = fjvDb.TransactionManager.StartTransaction();
            using var alTx = alDb.TransactionManager.StartTransaction();

            try
            {
                var ents = fjvDb.GetFjvEntities(fjvTx, false, false);
                var als = alDb.HashSetOfType<Alignment>(alTx);

                PipelineNetwork pn = new PipelineNetwork();
                pn.CreatePipelineNetwork(ents, als);
                pn.CreatePipelineGraph();

                //Find the MIDT profiles for pipelines
                var midtProfiles = new Dictionary<Node<IPipelineV2>, (Database db, Oid pid)>();

                var rgx = new Regex(@"^(?<number>\d{2,3}).*");
                var rawMidtProfiles = new Dictionary<string, Oid>();
                foreach (var ldb in længdeprofilerdbs)
                {
                    using var ltx = ldb.TransactionManager.StartTransaction();
                    var profs = ldb.HashSetOfType<Profile>(ltx)
                        .Where(x => x.Name.Contains("MIDT"));
                    foreach (var prof in profs)
                    {
                        string name = prof.Name;
                        var match = rgx.Match(name);
                        name = match.Groups["number"].Value;
                        if (!rawMidtProfiles.TryAdd(name, prof.ObjectId))
                        {
                            prdDbg($"Duplicate MIDT profile found: {name} in {ldb.Filename}!");
                            throw new System.Exception("Duplicate MIDT profiles found!");
                        }
                    }
                }

                foreach (var graph in pn.PipelineGraphs)
                {
                    foreach (var node in graph.Dfs())
                    {
                        var match = rgx.Match(node.Value.Name);
                        var name = match.Groups["number"].Value;
                        if (rawMidtProfiles.TryGetValue(name, out var midtProfileId))
                        {
                            midtProfiles[node] = (midtProfileId.Database, midtProfileId);
                        }
                    }
                }

                var localPvs = localDb.ListOfType<ProfileView>(tx);

                var eligibleNodes = pn.PipelineGraphs
                    .SelectMany(x => x.Select(y => y))
                    .Where(x => x.Parent != null)
                    .Where(x => midtProfiles.ContainsKey(x.Parent))
                    .Where(x => localPvs.Any(y => y.Name.StartsWith(x.Value.Name)))
                    .ToLookup(x => x.Value.Name, x => x);

                var selection = StringGridFormCaller.Call(
                    eligibleNodes.Select(x => x.Key)
                    .OrderBy(x => x).ToList(), "Vælg rørstrækning: ");

                if (selection != null && eligibleNodes.Contains(selection))
                {
                    var node = eligibleNodes[selection].First();
                    var parent = node.Parent;
                    var (db, pid) = midtProfiles[parent];
                    var curPipeline = node.Value;
                    var parentPipeline = parent.Value;
                    var pt = curPipeline.GetConnectionLocationToParent(parentPipeline, 0.05);
                    var st = parentPipeline.GetStationAtPoint(pt);
                    using var ltx = db.TransactionManager.StartTransaction();
                    var prof = pid.Go<Profile>(ltx);
                    var elev = prof.ElevationAt(st);
                    var lst = curPipeline.GetStationAtPoint(pt);

                    //Place pipeline elevation label
                    var pv = localPvs.Where(x => x.Name.StartsWith(node.Value.Name)).First();
                    var colsels = cdoc.Styles.LabelStyles.ProfileViewLabelStyles.StationElevationLabelStyles;
                    var styleId = colsels["Station and Elevation"];
                    var colmark = cdoc.Styles.MarkerStyles;
                    var markerId = colmark["Basic Circle with Cross"];
                    var labelId = StationElevationLabel.Create(pv.Id, styleId, markerId, lst, elev);
                    var label = labelId.Go<StationElevationLabel>(tx, OpenMode.ForWrite);
                    var p = label.LabelLocation;
                    double dx = (lst < 1.0) ? -5.0 : 5.0; // left if < 1, right if >= 1
                    double dy = 5.0;                      // always up 5
                    label.LabelLocation = new Point3d(p.X + dx, p.Y + dy, p.Z);

                    //Place parent label
                    var parentPvs = localPvs.Where(x => x.Name.StartsWith(parent.Value.Name)).FirstOrDefault();
                    if (parentPvs != null)
                    {
                        var parentLabelId = StationElevationLabel.Create(
                            parentPvs.Id,
                            styleId,
                            markerId,
                            st,
                            elev
                        );
                        var parentLabel = parentLabelId.Go<StationElevationLabel>(tx, OpenMode.ForWrite);
                        var pp = parentLabel.LabelLocation;

                        double stS = parentPvs.StationStart;
                        double stE = parentPvs.StationEnd;

                        dx = 0.0;
                        dy = 5.0;

                        const double threshold = 0.5;

                        if (Math.Abs(st - stS) < threshold)
                            dx = -5.0; // right
                        else if (Math.Abs(st - stE) < threshold)
                            dx = 5.0; // left

                        parentLabel.LabelLocation = new Point3d(pp.X + dx, pp.Y + dy, pp.Z);
                    }

                    prdDbg($"Pipeline: {node.Value.Name}, ST: {lst.ToString("0.##")}, " +
                        $"Parent: {parent.Value.Name}, Parent ST: {st.ToString("0.##")}, " +
                        $"Elevation: {elev.ToString("0.##")}");
                }
            }
            catch (System.Exception ex)
            {
                prdDbg(ex);
                tx.Abort();
                return;
            }
            finally
            {
                fjvTx.Abort();
                fjvTx.Dispose();
                fjvDb.Dispose();

                alTx.Abort();
                alTx.Dispose();
                alDb.Dispose();

                foreach (var db in længdeprofilerdbs)
                    db.Dispose();
            }

            tx.Commit();
        }

        /// <command>LEROPENANDSELECT</command>
        /// <summary>
        /// Select a cogo point in a profile view.
        /// The command opens the corresponding LER database and selects the corresponding polyline3d.
        /// </summary>
        /// <category>Longitudinal Profiles</category>
        [CommandMethod("LEROPENANDSELECT", CommandFlags.UsePickSet | CommandFlags.Session)]
        public void leropenandselect()
        {
            DocumentCollection docCol = Application.DocumentManager;
            Database localDb = docCol.MdiActiveDocument.Database;
            Editor ed = docCol.MdiActiveDocument.Editor;

            // Get preselected objects (PickFirst selection)
            PromptSelectionResult ssResult = ed.SelectImplied();
            if (ssResult.Status != PromptStatus.OK)
            {
                ed.WriteMessage("\nNo cogo point was preselected.");
                return;
            }

            ObjectId[] ids = ssResult.Value.GetObjectIds();
            if (ids.Length != 1)
            {
                ed.WriteMessage("\nPlease select exactly one cogo point.");
                return;
            }

            using Transaction tx = localDb.TransactionManager.StartTransaction();

            try
            {
                // Get the selected entity
                Entity ent = ids[0].Go<Entity>(tx);

                // Check if it's a CogoPoint
                if (ent is not CogoPoint cogoPoint)
                {
                    ed.WriteMessage($"\nSelected object is not a CogoPoint. Type: {ent.GetType().Name}");
                    tx.Abort();
                    return;
                }

                string pointName = cogoPoint.PointName;
                prdDbg($"CogoPoint name: {pointName}");

                // Parse the point name
                // Ler3dManagerFile format: <project>:<phase>:<Handle>_<n>
                // Ler3dManagerFolder format: <project>:<phase>:<FileName>.dwg:<Handle>_<n>
                string[] parts = pointName.Split(':');
                if (parts.Length < 3)
                {
                    ed.WriteMessage($"\nInvalid point name format: {pointName}");
                    tx.Abort();
                    return;
                }

                string project = parts[0];
                string phase = parts[1];

                // Handle is always the last part, strip _<n> suffix if present
                string handlePart = parts[^1];
                string handle = handlePart.Contains('_')
                    ? handlePart.Split('_')[0]
                    : handlePart;

                prdDbg($"Project: {project}, Phase: {phase}, Handle: {handle}");

                // Create DataManager with parsed project and phase
                var dro = new DataReferencesOptions(project, phase);
                var dm = new DataManager(dro);

                // Load Ler3dManager to get the database path
                ILer3dManager lman = Ler3dManagerFactory.LoadLer3d(dm);
                string? dbPath = null;

                try
                {
                    // Get the correct database using the full ID string
                    Database? targetDb = lman.GetDatabaseByIdString(pointName);

                    if (targetDb == null)
                    {
                        ed.WriteMessage($"\nCould not find database for ID: {pointName}");
                        tx.Abort();
                        return;
                    }

                    dbPath = targetDb.Filename;
                    prdDbg($"Opening database: {dbPath}");
                }
                finally
                {
                    // Dispose the Ler3dManager before opening the document
                    // This releases file locks on all side-loaded databases
                    lman.Dispose(true);
                }

                // Commit current transaction before opening new document
                tx.Commit();

                // Check if the document is already open
                Document? newDoc = null;
                foreach (Document doc in docCol)
                {
                    if (string.Equals(doc.Database.Filename, dbPath, StringComparison.OrdinalIgnoreCase))
                    {
                        newDoc = doc;
                        break;
                    }
                }

                // Open the drawing if not already open, otherwise just switch to it
                if (newDoc == null)
                {
                    newDoc = docCol.Open(dbPath, false);
                }
                docCol.MdiActiveDocument = newDoc;

                // Now select and zoom to the entity in the new document
                using (DocumentLock dl = newDoc.LockDocument())
                {
                    Database newDb = newDoc.Database;
                    Editor newEd = newDoc.Editor;

                    // Convert handle string to ObjectId
                    long ln = Convert.ToInt64(handle, 16);
                    Handle hn = new Handle(ln);
                    Oid id = newDb.GetObjectId(false, hn, 0);

                    if (id.IsNull || !id.IsValid)
                    {
                        newEd.WriteMessage($"\nCould not find entity with handle: {handle}");
                        return;
                    }

                    // Select the entity using Internal.Utils (works cross-document)
                    Autodesk.AutoCAD.Internal.Utils.SelectObjects([id]);

                    // Zoom to the entity
                    Interaction.ZoomObjects([id]);

                    newEd.WriteMessage($"Selected and zoomed to entity with handle: {handle}");
                }

                return;
            }
            catch (System.Exception ex)
            {
                prdDbg(ex);
                return;
            }
        }
    }
}
