using Autodesk.AutoCAD.DatabaseServices;

using Autodesk.Civil.DatabaseServices;

using CSharpFunctionalExtensions;

using IntersectUtilities.PipelineNetworkSystem;
using IntersectUtilities.PipelineNetworkSystem.PipelineSizeArray;
using IntersectUtilities.UtilsCommon;
using IntersectUtilities.UtilsCommon.Enums;

using Norsyn.AecPropertySets;

using Entity = Autodesk.AutoCAD.DatabaseServices.Entity;
using Result = CSharpFunctionalExtensions.Result;

namespace IntersectUtilities.MPE.PlaceLongitudinalBlock;

/// <summary>What the read pass found at one picked station.</summary>
internal abstract record StationFind
{
    private StationFind() { }

    public abstract TOut Match<TOut>(Func<OnAlignment, TOut> onAlignment, Func<Enkelt, TOut> enkelt);

    /// <summary>Not an enkelt station (spec #27 B1): one block on the alignment, as before.</summary>
    internal sealed record OnAlignment(LongitudinalBlockPick Pick) : StationFind
    {
        public override TOut Match<TOut>(Func<OnAlignment, TOut> onAlignment, Func<Enkelt, TOut> enkelt) =>
            onAlignment(this);
    }

    /// <summary>An enkelt station (B1): per side, frem first, where the normal crosses that side's pipe (B2).</summary>
    internal sealed record Enkelt(LongitudinalBlockPick Pick, IReadOnlyList<SideCrossing> Sides) : StationFind
    {
        public override TOut Match<TOut>(Func<OnAlignment, TOut> onAlignment, Func<Enkelt, TOut> enkelt) =>
            enkelt(this);
    }
}

/// <summary>
/// What FV_Fremtid holds for a job, read before anything is written: per alignment, the pipeline size array, and
/// per pick, in pick order, what the station is.
/// </summary>
internal sealed record FremtidSurvey(
    IReadOnlyList<StationFind> Stations,
    IReadOnlyDictionary<string, Maybe<IPipelineSizeArrayV2>> SizeArrays)
{
    /// <summary>
    /// Reads in a transaction that is aborted: building a size array attaches property sets to the entities it
    /// reads, and none of that is kept. A size array holds values only, so it stays valid after the transaction.
    /// The alignments are read in the længdeprofil without a lock, as CREATEOFFSETPROFILES reads them.
    /// </summary>
    internal static Result<FremtidSurvey, AecError> Read(Database fremDb, FremtidJob job)
    {
        using Transaction fremTx = fremDb.TransactionManager.StartTransaction();
        using Transaction localTx = job.Profile.Database.TransactionManager.StartTransaction();

        Dictionary<string, Maybe<IPipelineSizeArrayV2>> sizeArrays = job.Picks
            .DistinctBy(pick => pick.AlignmentName)
            .ToDictionary(
                pick => pick.AlignmentName,
                pick => BuildSizeArray(fremDb, fremTx, AlignmentOf(pick, localTx), pick.AlignmentName));

        Result<FremtidSurvey, AecError> survey = job.Picks
            .Traverse(pick => Find(fremDb, fremTx, localTx, pick, sizeArrays[pick.AlignmentName]))
            .Map(stations => new FremtidSurvey(stations, sizeArrays));

        localTx.Commit();
        fremTx.Abort();
        return survey;
    }

    private static Result<StationFind, AecError> Find(
        Database fremDb,
        Transaction fremTx,
        Transaction localTx,
        LongitudinalBlockPick pick,
        Maybe<IPipelineSizeArrayV2> sizeArray) =>
        sizeArray.Match(array => IsEnkelt(array.GetSizeAtStation(pick.Station)), () => false)
            ? EnkeltPipes
                .CrossingsAt(fremDb, fremTx, AlignmentOf(pick, localTx), pick.AlignmentName, pick.Station)
                .Map(sides => (StationFind)new StationFind.Enkelt(pick, sides))
            : Result.Success<StationFind, AecError>(new StationFind.OnAlignment(pick));

    /// <summary>The pick's alignment in the længdeprofil; it was resolved from a profile view there, so it exists.</summary>
    private static Alignment AlignmentOf(LongitudinalBlockPick pick, Transaction localTx) =>
        (Alignment)localTx.GetObject(pick.AlignmentId, OpenMode.ForRead);

    /// <summary>B1: the size at the station has system Enkelt; Frem and Retur count as Enkelt, as in the size note.</summary>
    private static bool IsEnkelt(SizeEntryV2 size) =>
        size.DN != 0 && size.Type is PipeTypeEnum.Enkelt or PipeTypeEnum.Frem or PipeTypeEnum.Retur;

    /// <summary>
    /// The pipeline size array of one alignment, the same construction CREATEOFFSETPROFILES uses; None when
    /// FV_Fremtid holds no FJV entities for the alignment.
    /// </summary>
    private static Maybe<IPipelineSizeArrayV2> BuildSizeArray(
        Database fremDb, Transaction fremTx, Alignment alignment, string alignmentName)
    {
        PropertySetManager psmPipeline = new(fremDb, PSetDefs.DefinedSets.DriPipelineData);
        PSetDefs.DriPipelineData pipelineDef = new();

        HashSet<Entity> ents = fremDb.GetFjvEntities(fremTx)
            .Where(x => psmPipeline.FilterPropetyString(x, pipelineDef.BelongsToAlignment, alignmentName))
            .ToHashSet();

        return ents.Count == 0
            ? Maybe<IPipelineSizeArrayV2>.None
            : Maybe.From(PipelineSizeArrayFactory.CreateSizeArray(PipelineV2Factory.Create(ents, alignment)));
    }
}
