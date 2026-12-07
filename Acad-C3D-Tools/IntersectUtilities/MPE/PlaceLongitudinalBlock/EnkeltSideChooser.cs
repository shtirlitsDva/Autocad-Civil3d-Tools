using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;

using CSharpFunctionalExtensions;

using Norsyn.AecPropertySets;

using Alignment = Autodesk.Civil.DatabaseServices.Alignment;
using Result = CSharpFunctionalExtensions.Result;
using TransientDrawingMode = Autodesk.AutoCAD.GraphicsInterface.TransientDrawingMode;
using TransientManager = Autodesk.AutoCAD.GraphicsInterface.TransientManager;

namespace IntersectUtilities.MPE.PlaceLongitudinalBlock;

/// <summary>
/// Decides where every block of a job goes, before anything is written (spec #27 B5, B6). A side of an enkelt
/// station whose pipe the normal does not cross is asked for in FV_Fremtid, in pick order, frem before retur: the
/// view shows the station, the alignment point and its normal are marked, and the click is taken to the nearest FJV
/// polyline within <see cref="EnkeltPipes.SnapReach"/>. Esc at any prompt cancels the run. The marker is transient,
/// and the view goes back to what it was before the first prompt, also after Esc and after an error.
/// </summary>
internal static class EnkeltSideChooser
{
    /// <summary>The smaller side of the view at a prompt, in metres (IU Main, Q4).</summary>
    private const double ZoomWindow = 10.0;

    private const double MarkerRadius = 0.15;
    private const short MarkerColour = 1;

    /// <summary>A block of the job: one whose site is known, or a side of an enkelt station to ask for.</summary>
    private abstract record Slot
    {
        private Slot() { }

        public abstract TOut Match<TOut>(Func<Known, TOut> known, Func<Missing, TOut> missing);

        internal sealed record Known(BlockSite Site) : Slot
        {
            public override TOut Match<TOut>(Func<Known, TOut> known, Func<Missing, TOut> missing) => known(this);
        }

        internal sealed record Missing(LongitudinalBlockPick Pick, PipeSide Side, StationNormal Normal) : Slot
        {
            public override TOut Match<TOut>(Func<Known, TOut> known, Func<Missing, TOut> missing) => missing(this);
        }
    }

    /// <summary>The sites chosen so far, or a cancelled run.</summary>
    private sealed record Chosen(bool Cancelled, IReadOnlyList<BlockSite> Sites)
    {
        internal static readonly Chosen Start = new(false, []);

        internal Chosen With(BlockSite site) => this with { Sites = [.. Sites, site] };
    }

    /// <summary>Every block's site, in pick order, frem before retur; None when the user pressed Esc.</summary>
    internal static Maybe<IReadOnlyList<BlockSite>> Sites(
        Document fremtid, Database localDb, IReadOnlyList<StationFind> stations)
    {
        List<Slot> slots = stations.SelectMany(SlotsOf).ToList();
        Chosen chosen = slots.Any(slot => slot.Match(_ => false, _ => true))
            ? WithViewKept(fremtid.Editor, () => Choose(fremtid, localDb, slots))
            : Choose(fremtid, localDb, slots);
        return chosen.Cancelled ? Maybe<IReadOnlyList<BlockSite>>.None : Maybe.From(chosen.Sites);
    }

    private static IEnumerable<Slot> SlotsOf(StationFind station) =>
        station.Match(
            onAlignment => new Slot[] { new Slot.Known(BlockSite.OnAlignment(onAlignment.Pick)) },
            enkelt => enkelt.Crossings.Sides
                .Select(side => side.Point.Match(
                    point => (Slot)new Slot.Known(BlockSite.OnCrossing(enkelt.Pick, side.Side, point)),
                    () => new Slot.Missing(enkelt.Pick, side.Side, enkelt.Crossings.Normal)))
                .ToArray());

    private static Chosen Choose(Document fremtid, Database localDb, IReadOnlyList<Slot> slots) =>
        slots.Aggregate(Chosen.Start, (done, slot) => done.Cancelled
            ? done
            : slot.Match(
                known => done.With(known.Site),
                missing => Ask(fremtid.Editor, fremtid.Database, localDb, missing).Match(
                    site => done.With(site),
                    () => done with { Cancelled = true })));

    /// <summary>Runs the prompts and puts the view back as it was, however they end.</summary>
    private static Chosen WithViewKept(Editor editor, Func<Chosen> prompts)
    {
        using ViewTableRecord before = editor.GetCurrentView();
        try
        {
            return prompts();
        }
        finally
        {
            editor.SetCurrentView(before);
        }
    }

    /// <summary>One side: the view on the station, and the marker while the prompt is open.</summary>
    private static Maybe<BlockSite> Ask(Editor editor, Database fremDb, Database localDb, Slot.Missing missing)
    {
        ZoomTo(editor, missing.Normal.Centre);

        using Line normal = new(missing.Normal.From, missing.Normal.To) { ColorIndex = MarkerColour };
        using Circle point = new(missing.Normal.Centre, Vector3d.ZAxis, MarkerRadius) { ColorIndex = MarkerColour };
        TransientManager transients = TransientManager.CurrentTransientManager;
        IntegerCollection viewports = new();
        transients.AddTransient(normal, TransientDrawingMode.DirectTopmost, 128, viewports);
        transients.AddTransient(point, TransientDrawingMode.DirectTopmost, 128, viewports);
        try
        {
            return Prompt(editor, fremDb, localDb, missing);
        }
        finally
        {
            transients.EraseTransient(normal, viewports);
            transients.EraseTransient(point, viewports);
        }
    }

    /// <summary>Asks until the click lands on the asked side's pipe of the pick's alignment; None on Esc.</summary>
    private static Maybe<BlockSite> Prompt(Editor editor, Database fremDb, Database localDb, Slot.Missing missing)
    {
        PromptPointResult result = editor.GetPoint(new PromptPointOptions(
            $"\nBlokken ligger uden for røret ({missing.Side.Name}) ved st. {missing.Pick.Station:0.###} på " +
            $"{missing.Pick.AlignmentName}. Vælg en placering på {missing.Side.Name}-røret: "));

        // GetPoint answers in the current UCS; the drawing is read in WCS.
        return result.Status == PromptStatus.OK
            ? Snap(fremDb, localDb, missing, result.Value.TransformBy(editor.CurrentUserCoordinateSystem)).Match(
                site => Maybe.From(site),
                refusal =>
                {
                    editor.WriteMessage($"\n{refusal.Message}");
                    return Prompt(editor, fremDb, localDb, missing);
                })
            : Maybe<BlockSite>.None;
    }

    /// <summary>
    /// The click taken to the nearest FJV polyline within <see cref="EnkeltPipes.SnapReach"/> (R3): on the asked
    /// side's pipe of the pick's alignment, the site at the point on it nearest the click; otherwise what to print.
    /// Read in transactions that write nothing.
    /// </summary>
    private static Result<BlockSite, AecError> Snap(
        Database fremDb, Database localDb, Slot.Missing missing, Point3d click)
    {
        using Transaction fremTx = fremDb.TransactionManager.StartTransaction();
        using Transaction localTx = localDb.TransactionManager.StartTransaction();

        Result<BlockSite, AecError> site = EnkeltPipes.NearestPipe(fremDb, fremTx, click)
            .Bind((Maybe<NearPipe> nearest) => nearest
                .Where(near => missing.Side.Holds(near.Pipe))
                .ToResult(AecError.Drawing($"Intet {missing.Side.Name}-rør ved det valgte punkt.")))
            .Bind(near => EnkeltPipes.BelongsTo(near.Pipe, fremTx, missing.Pick.AlignmentName)
                .Bind(belongs => belongs
                    ? Result.Success<NearPipe, AecError>(near)
                    : Result.Failure<NearPipe, AecError>(AecError.Drawing(
                        $"Røret {near.Pipe.Handle} hører ikke til {missing.Pick.AlignmentName}."))))
            .Bind(near => SiteAt(localTx, missing, near.Point));

        localTx.Commit();
        fremTx.Abort();
        return site;
    }

    /// <summary>The chosen point's own station on the alignment, and the rotation there.</summary>
    private static Result<BlockSite, AecError> SiteAt(Transaction localTx, Slot.Missing missing, Point3d point)
    {
        Alignment alignment = (Alignment)localTx.GetObject(missing.Pick.AlignmentId, OpenMode.ForRead);
        return AutoCadCall
            .Run($"stationen ved det valgte punkt på {missing.Pick.AlignmentName}", () =>
            {
                double station = 0.0;
                double offset = 0.0;
                alignment.StationOffset(point.X, point.Y, ref station, ref offset);
                return (Station: station, Rotation: ProfileViewStationResolver.TangentRotation(alignment, station));
            })
            .Map(at => BlockSite.OnChosen(missing.Pick, missing.Side, point, at.Station, at.Rotation));
    }

    /// <summary>Centres the view on the point, with its smaller side <see cref="ZoomWindow"/> across.</summary>
    private static void ZoomTo(Editor editor, Point3d centre)
    {
        using ViewTableRecord view = editor.GetCurrentView();
        double aspect = view.Width / view.Height;
        Point3d eye = centre.TransformBy(WorldToEye(view));
        view.CenterPoint = new Point2d(eye.X, eye.Y);
        view.Height = aspect >= 1.0 ? ZoomWindow : ZoomWindow / aspect;
        view.Width = aspect >= 1.0 ? ZoomWindow * aspect : ZoomWindow;
        editor.SetCurrentView(view);
    }

    /// <summary>World coordinates to the view's display coordinates.</summary>
    private static Matrix3d WorldToEye(AbstractViewTableRecord view) =>
        (Matrix3d.Rotation(-view.ViewTwist, view.ViewDirection, view.Target) *
         Matrix3d.Displacement(view.Target - Point3d.Origin) *
         Matrix3d.PlaneToWorld(view.ViewDirection)).Inverse();
}
