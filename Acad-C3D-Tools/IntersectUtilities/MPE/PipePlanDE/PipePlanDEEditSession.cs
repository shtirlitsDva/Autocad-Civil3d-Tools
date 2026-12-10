using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using CSharpFunctionalExtensions;
using IntersectUtilities.MPE.PipePlan;
using Norsyn.AecPropertySets;

namespace IntersectUtilities.MPE.PipePlanDE;

/// <summary>One resolved edit draft for a PDDRAW run: the working control points + per-corner
/// inner-pipe radii, and whether they re-solve to a feasible filleted run.</summary>
internal sealed record PipePlanDEEditCandidate(
    IReadOnlyList<Point3d> ControlPoints,
    IReadOnlyList<double> RMinRadii,
    bool Feasible,
    string Message);

/// <summary>
/// PDEDIT session — the German-pipe analogue of <c>PipePlanEditSession</c>. It owns the run's
/// three polyline ids + shared token, the authoring control points + per-corner radii, and
/// re-solves every operation through <c>PipePlanDEGeometryBuilder</c>. Because a PDDRAW run is
/// three polylines (not one), Commit erases the run and re-bakes it from the edited data,
/// preserving the token so the run keeps its identity.
/// </summary>
internal sealed class PipePlanDEEditSession : IDisposable
{
    private readonly Document _document;
    // Always present: PipePlanDERunLocator refuses a run without a token.
    private readonly Maybe<string> _token;
    private readonly PipePlanDESystem _system;
    private readonly int _dn;
    private readonly PipePlanDETrenchDepth _depth;
    private readonly bool _flip;
    private readonly PipePlanDEParameters _parameters;
    private readonly List<Point3d> _controlPoints;
    private readonly List<double> _rMinRadii;
    private readonly PipePlanDEHandleMarkerManager _markers = new();
    private readonly PipePlanDEPreviewManager _preview = new();

    private ObjectId _centreId;
    private ObjectId _fremId;
    private ObjectId _returId;
    private int? _pendingRadiusVertex;
    private double _pendingRadiusValue;

    private PipePlanDEEditSession(
        Document document, ObjectId centreId, ObjectId fremId, ObjectId returId,
        Maybe<string> token, PipePlanDESystem system, int dn, PipePlanDETrenchDepth depth, bool flip,
        PipePlanDEParameters parameters, IReadOnlyList<Point3d> controlPoints, IReadOnlyList<double> rMinRadii)
    {
        _document = document;
        _centreId = centreId;
        _fremId = fremId;
        _returId = returId;
        _token = token;
        _system = system;
        _dn = dn;
        _depth = depth;
        _flip = flip;
        _parameters = parameters;
        _controlPoints = [.. controlPoints];
        _rMinRadii = [.. rMinRadii];
    }

    public void Dispose()
    {
        _markers.Dispose();
        _preview.Dispose();
    }

    public int Dn => _dn;
    public double Half => _parameters.PipeSpacing / 2.0;
    public IReadOnlyList<Point3d> ControlPoints => _controlPoints;
    public IReadOnlyList<double> RMinRadii => _rMinRadii;
    public string SizeLabel => $"DN {_dn}";

    /// <summary>The session for the run of the picked polyline, with the run's system and that
    /// system's row for the run's DN.</summary>
    public static Result<PipePlanDEEditSession, AecError> CreateFrom(Document document, ObjectId pickedId)
    {
        Result<FoundRun, AecError> found;
        using (Transaction tx = document.Database.TransactionManager.StartTransaction())
        {
            found = FindRun(document.Database, tx, pickedId);
            tx.Commit();
        }

        return found.Bind(run => PipePlanDEParameterStore.GetEffective(document.Database, run.PipeSystem, run.Data.Dn)
            .ToResult(AecError.Drawing($"Ingen parametre for DN {run.Data.Dn}."))
            .Map(parameters => new PipePlanDEEditSession(document, run.CentreId, run.FremId, run.ReturId,
                Maybe.From(run.Data.Token), run.PipeSystem, run.Data.Dn, run.Data.Depth, run.Authoring.Flip, parameters,
                run.Authoring.ControlPoints, run.Authoring.RMinRadii)));
    }

    /// <summary>The run of the picked polyline, its centreline's data and authoring, and its system.</summary>
    private sealed record FoundRun(
        ObjectId CentreId, ObjectId FremId, ObjectId ReturId,
        PipePlanDEStoredData Data, PipePlanDEAuthoring Authoring, PipePlanDESystem PipeSystem);

    private static Result<FoundRun, AecError> FindRun(Database db, Transaction tx, ObjectId pickedId)
    {
        if (!PipePlanDERunLocator.TryFindRun(db, tx, pickedId,
                out ObjectId centreId, out ObjectId fremId, out ObjectId returId,
                out PipePlanDEStoredData? centreData, out string error))
        {
            return Result.Failure<FoundRun, AecError>(AecError.Drawing(error));
        }

        // TryFindRun succeeds only with the centreline's data and its authoring; its out
        // parameter is nullable, so they come in as Maybe.
        return Maybe.From(centreData)
            .Bind(data => Maybe.From(data.Authoring).Map(authoring => (Data: data, Authoring: authoring)))
            .ToResult(AecError.Drawing("Løbet mangler redigerbare data (kontrolpunkter). Tegn det igen."))
            .Bind(centre => PipePlanDERunSystem.Read((Polyline)tx.GetObject(centreId, OpenMode.ForRead), tx)
                .Map(system => new FoundRun(centreId, fremId, returId, centre.Data, centre.Authoring, system)));
    }

    public void ShowHandles()
    {
        _preview.Clear();
        IReadOnlyList<PipePlanRadiusAnnotation> annotations = [];
        if (PipePlanDEGeometryBuilder.TryBuild(_controlPoints, _rMinRadii, _parameters, _flip, straight: false,
                out _, out _, out _, out PipePlanAnalysis? analysis, out _) && analysis is not null)
        {
            annotations = analysis.RadiusAnnotations;
        }

        _markers.Show(_document, _controlPoints, annotations, Half);
    }

    public void ClearVisuals()
    {
        _markers.Clear();
        _preview.Clear();
    }

    public double GetPickTolerance() => _markers.GetPickTolerance(_document);

    // --- Handle resolution -------------------------------------------------

    public bool TryResolveHandle(Point3d pick, out PipePlanEditHandle? handle, out string message)
    {
        handle = null;
        message = string.Empty;

        int bestVertex = -1;
        double bestVertexDist = double.MaxValue;
        for (int i = 0; i < _controlPoints.Count; i++)
        {
            double d = Dist(pick, _controlPoints[i]);
            if (d < bestVertexDist) { bestVertexDist = d; bestVertex = i; }
        }

        int bestSegment = -1;
        double bestSegmentDist = double.MaxValue;
        for (int i = 0; i < _controlPoints.Count - 1; i++)
        {
            double d = Dist(pick, Midpoint(i));
            if (d < bestSegmentDist) { bestSegmentDist = d; bestSegment = i; }
        }

        double tolerance = GetPickTolerance();
        if (bestVertexDist <= bestSegmentDist)
        {
            if (bestVertexDist > tolerance) { message = "Vælg et synligt håndtag."; return false; }
            handle = new PipePlanEditHandle(PipePlanEditHandleKind.Vertex, bestVertex, _controlPoints[bestVertex]);
            return true;
        }

        if (bestSegmentDist > tolerance) { message = "Vælg et synligt håndtag."; return false; }
        handle = new PipePlanEditHandle(PipePlanEditHandleKind.Segment, bestSegment, Midpoint(bestSegment));
        return true;
    }

    public bool TryGetNearestVertexIndex(Point3d pick, double tolerance, out int index)
    {
        index = -1;
        double best = double.MaxValue;
        for (int i = 0; i < _controlPoints.Count; i++)
        {
            double d = Dist(pick, _controlPoints[i]);
            if (d < best) { best = d; index = i; }
        }

        return best <= tolerance && index >= 0;
    }

    // --- Candidate builders (re-solve, do not mutate) ----------------------

    public PipePlanDEEditCandidate BuildCandidate(PipePlanEditHandle handle, Point3d dragPoint)
    {
        List<Point3d> cps = [.. _controlPoints];
        List<double> radii = [.. _rMinRadii];

        if (handle.Kind == PipePlanEditHandleKind.Vertex)
        {
            cps[handle.Index] = new Point3d(dragPoint.X, dragPoint.Y, cps[handle.Index].Z);
            if (_pendingRadiusVertex == handle.Index && handle.Index > 0 && handle.Index < cps.Count - 1)
            {
                radii[handle.Index] = _pendingRadiusValue;
            }
        }
        else
        {
            // Segment handle: slide the whole segment by the grip→cursor delta.
            Vector3d delta = dragPoint - handle.GripPoint;
            cps[handle.Index] = cps[handle.Index] + delta;
            cps[handle.Index + 1] = cps[handle.Index + 1] + delta;
        }

        return Analyze(cps, radii);
    }

    public PipePlanDEEditCandidate BuildNearestInsertCandidate(Point3d cursor, double radius, out int segmentIndex)
    {
        segmentIndex = FindNearestControlSegment(cursor);
        List<Point3d> cps = [.. _controlPoints];
        List<double> radii = [.. _rMinRadii];

        // Place the new corner at the free cursor (matching PPEDIT), NOT projected onto the
        // segment. Projecting pinned the vertex onto the straight chord, so it stayed collinear
        // with its neighbours — no bend, and the preview looked identical to the original.
        cps.Insert(segmentIndex + 1, new Point3d(cursor.X, cursor.Y, cps[segmentIndex].Z));
        radii.Insert(segmentIndex + 1, radius);
        return Analyze(cps, radii);
    }

    public bool TryBuildRemoveVertexCandidate(int vertexIndex, out PipePlanDEEditCandidate? candidate, out string error)
    {
        candidate = null;
        error = string.Empty;
        if (vertexIndex <= 0 || vertexIndex >= _controlPoints.Count - 1)
        {
            error = "Endepunkter kan ikke slettes.";
            return false;
        }

        List<Point3d> cps = [.. _controlPoints];
        List<double> radii = [.. _rMinRadii];
        cps.RemoveAt(vertexIndex);
        radii.RemoveAt(vertexIndex);
        if (cps.Count < 2)
        {
            error = "Mindst to punkter kræves.";
            return false;
        }

        radii[0] = 0.0;
        radii[^1] = 0.0;
        candidate = Analyze(cps, radii);
        return true;
    }

    private PipePlanDEEditCandidate Analyze(List<Point3d> cps, List<double> radii)
    {
        bool ok = PipePlanDEGeometryBuilder.TryBuild(cps, radii, _parameters, _flip, straight: false,
            out _, out _, out _, out _, out string error);
        return new PipePlanDEEditCandidate(cps, radii, ok, ok ? "OK" : error);
    }

    /// <summary>Builds a candidate from an explicit control-point / radii pair (used by
    /// Continue, which grows the run from an endpoint). The lists are copied.</summary>
    public PipePlanDEEditCandidate BuildRawCandidate(IReadOnlyList<Point3d> controlPoints, IReadOnlyList<double> rMinRadii)
        => Analyze([.. controlPoints], [.. rMinRadii]);

    // --- Previews & pending radius -----------------------------------------

    public void ShowCandidatePreview(PipePlanDEEditCandidate candidate)
    {
        _markers.Clear();
        _preview.Show(candidate.ControlPoints, candidate.RMinRadii, _parameters, _flip, straight: false);
    }

    public void ClearPreview() => _preview.Clear();

    public void SetPendingRadius(int vertexIndex, double value)
    {
        _pendingRadiusVertex = vertexIndex;
        _pendingRadiusValue = value;
    }

    public void ClearPendingRadius() => _pendingRadiusVertex = null;

    public bool TryGetPendingRadius(out int vertexIndex, out double value)
    {
        vertexIndex = _pendingRadiusVertex ?? -1;
        value = _pendingRadiusValue;
        return _pendingRadiusVertex.HasValue;
    }

    /// <summary>The run's system's smallest bend radius for its DN: the default radius at a
    /// corner and the floor of every radius typed.</summary>
    public Result<double, AecError> TableRadius() =>
        _system.MinRadius(_dn).ToResult(AecError.Drawing($"Ingen bukkeradius for DN {_dn}."));

    /// <summary>A typed corner radius, accepted when at or above <see cref="TableRadius"/>.</summary>
    public Result<double, AecError> CheckRadius(double value) => _system.CheckRadius(_dn, value);

    // --- Commit: erase the run and re-bake from the edited data ------------

    public UnitResult<AecError> Commit(PipePlanDEEditCandidate candidate)
    {
        if (!candidate.Feasible)
        {
            return UnitResult.Failure(AecError.Value(candidate.Message));
        }

        Result<PipePlanDEWrittenRun, AecError> written;

        using DocumentLock documentLock = _document.LockDocument();
        using Transaction tx = _document.Database.TransactionManager.StartTransaction();
        try
        {
            PipePlanDERunLocator.EraseRun(tx, _centreId, _fremId, _returId);
            written = PipePlanDEPolylineWriter.Write(_document.Database, tx, _system, candidate.ControlPoints,
                candidate.RMinRadii, _dn, _parameters, _flip, straight: false, _depth, _token);
            written.Match(_ => tx.Commit(), _ => tx.Abort());
        }
        catch
        {
            tx.Abort();
            throw;
        }

        return written.Match(
            run =>
            {
                Adopt(run, candidate);
                return UnitResult.Success<AecError>();
            },
            error => UnitResult.Failure(error));
    }

    private void Adopt(PipePlanDEWrittenRun run, PipePlanDEEditCandidate candidate)
    {
        _centreId = run.CentreId;
        _fremId = run.FremId;
        _returId = run.ReturId;
        _controlPoints.Clear();
        _controlPoints.AddRange(candidate.ControlPoints);
        _rMinRadii.Clear();
        _rMinRadii.AddRange(candidate.RMinRadii);
        _pendingRadiusVertex = null;
    }

    // --- Geometry helpers --------------------------------------------------

    private Point3d Midpoint(int segmentIndex) => new(
        (_controlPoints[segmentIndex].X + _controlPoints[segmentIndex + 1].X) / 2.0,
        (_controlPoints[segmentIndex].Y + _controlPoints[segmentIndex + 1].Y) / 2.0,
        (_controlPoints[segmentIndex].Z + _controlPoints[segmentIndex + 1].Z) / 2.0);

    private int FindNearestControlSegment(Point3d cursor)
    {
        int best = 0;
        double bestDist = double.MaxValue;
        for (int i = 0; i < _controlPoints.Count - 1; i++)
        {
            double d = Dist(cursor, ProjectOntoSegment(cursor, _controlPoints[i], _controlPoints[i + 1]));
            if (d < bestDist) { bestDist = d; best = i; }
        }

        return best;
    }

    private static Point3d ProjectOntoSegment(Point3d p, Point3d a, Point3d b)
    {
        Vector3d ab = b - a;
        double len2 = ab.LengthSqrd;
        if (len2 < 1e-12)
        {
            return a;
        }

        double t = Math.Clamp(((p - a).DotProduct(ab)) / len2, 0.0, 1.0);
        return a + (ab * t);
    }

    private static double Dist(Point3d a, Point3d b) => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Y - b.Y) * (a.Y - b.Y)));
}
