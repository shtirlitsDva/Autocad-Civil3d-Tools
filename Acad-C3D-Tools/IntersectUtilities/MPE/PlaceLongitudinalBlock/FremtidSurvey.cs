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

    public abstract TOut Match<TOut>(
        Func<OnAlignment, TOut> onAlignment, Func<Enkelt, TOut> enkelt, Func<Refused, TOut> refused);

    /// <summary>Not an enkelt station (spec #27 B1): one block on the alignment, as before.</summary>
    internal sealed record OnAlignment(LongitudinalBlockPick Pick) : StationFind
    {
        public override TOut Match<TOut>(
            Func<OnAlignment, TOut> onAlignment, Func<Enkelt, TOut> enkelt, Func<Refused, TOut> refused) =>
            onAlignment(this);
    }

    /// <summary>An enkelt station (B1): its normal and, per side, frem first, where it crosses that side's pipe (B2).</summary>
    internal sealed record Enkelt(LongitudinalBlockPick Pick, StationCrossings Crossings) : StationFind
    {
        public override TOut Match<TOut>(
            Func<OnAlignment, TOut> onAlignment, Func<Enkelt, TOut> enkelt, Func<Refused, TOut> refused) =>
            enkelt(this);
    }

    /// <summary>
    /// An enkelt station whose crossings AutoCAD refused to read: nothing goes there, and the report says why. The
    /// other picks go on (ruling on #27).
    /// </summary>
    internal sealed record Refused(LongitudinalBlockPick Pick, AecError Error) : StationFind
    {
        public override TOut Match<TOut>(
            Func<OnAlignment, TOut> onAlignment, Func<Enkelt, TOut> enkelt, Func<Refused, TOut> refused) =>
            refused(this);
    }
}

/// <summary>
/// The sizes of one alignment's pipeline size array, copied out of it: the entries are values, so they stay valid
/// after the read pass's transaction, which the array's own block references do not.
/// </summary>
internal sealed record SizeTable(IReadOnlyList<SizeEntryV2> Sizes)
{
    /// <summary>
    /// The size in force at the station, the first entry whose END station is not before it, as
    /// PipelineSizeArrayV2Base.GetSizeAtStation finds it. None when no entry is, or the entry has no DN: both were
    /// "no dimension" before (GetSizeAtStation's default has DN 0).
    /// </summary>
    internal Maybe<SizeEntryV2> At(double station) =>
        Sizes.TryFirst(entry => station <= entry.EndStation).Where(entry => entry.DN != 0);
}

/// <summary>
/// What FV_Fremtid holds for a job, read before anything is written: per alignment, the sizes of its pipeline size
/// array (none when FV_Fremtid holds no FJV entities for it, a failure when AutoCAD refused the read), and per pick,
/// in pick order, what the station is.
/// </summary>
internal sealed record FremtidSurvey(
    IReadOnlyList<StationFind> Stations,
    IReadOnlyDictionary<string, Result<Maybe<SizeTable>, AecError>> SizeTables)
{
    private static readonly string GraphSet = PSetDefs.DefinedSets.DriGraph.ToString();

    /// <summary>
    /// Reads in a transaction that is aborted: building a size array attaches property sets to the entities it
    /// reads, and none of that is kept. Only the sizes are kept, copied out. The alignments are read in the
    /// længdeprofil without a lock, as CREATEOFFSETPROFILES reads them. A refusal affects only the alignment or the
    /// pick it was met at.
    /// </summary>
    internal static FremtidSurvey Read(Database fremDb, FremtidJob job)
    {
        using Transaction fremTx = fremDb.TransactionManager.StartTransaction();
        using Transaction localTx = job.Profile.Database.TransactionManager.StartTransaction();

        Dictionary<string, Result<Maybe<SizeTable>, AecError>> sizeTables = job.Picks
            .DistinctBy(pick => pick.AlignmentName)
            .ToDictionary(
                pick => pick.AlignmentName,
                pick => SizesOf(fremDb, fremTx, AlignmentOf(pick, localTx), pick.AlignmentName));

        FremtidSurvey survey = new(
            job.Picks.Select(pick => Find(fremDb, fremTx, localTx, pick, sizeTables[pick.AlignmentName])).ToList(),
            sizeTables);

        localTx.Commit();
        fremTx.Abort();
        return survey;
    }

    /// <summary>
    /// An enkelt station when its size is Enkelt (B1). A station whose sizes could not be read is not enkelt: its
    /// block goes on the alignment, and sizing reports why it could not be sized.
    /// </summary>
    private static StationFind Find(
        Database fremDb,
        Transaction fremTx,
        Transaction localTx,
        LongitudinalBlockPick pick,
        Result<Maybe<SizeTable>, AecError> sizeTable) =>
        sizeTable.Match(found => found.Bind(table => table.At(pick.Station)).Match(IsEnkelt, () => false), _ => false)
            ? EnkeltPipes
                .CrossingsAt(fremDb, fremTx, AlignmentOf(pick, localTx), pick.AlignmentName, pick.Station)
                .Match(
                    crossings => (StationFind)new StationFind.Enkelt(pick, crossings),
                    error => new StationFind.Refused(pick, error))
            : new StationFind.OnAlignment(pick);

    /// <summary>The pick's alignment in the længdeprofil; it was resolved from a profile view there, so it exists.</summary>
    private static Alignment AlignmentOf(LongitudinalBlockPick pick, Transaction localTx) =>
        (Alignment)localTx.GetObject(pick.AlignmentId, OpenMode.ForRead);

    /// <summary>B1: the size at the station has system Enkelt; Frem and Retur count as Enkelt, as in the size note.</summary>
    private static bool IsEnkelt(SizeEntryV2 size) =>
        size.Type is PipeTypeEnum.Enkelt or PipeTypeEnum.Frem or PipeTypeEnum.Retur;

    /// <summary>
    /// The sizes of one alignment's pipeline size array, the same construction CREATEOFFSETPROFILES uses; None when
    /// FV_Fremtid holds no FJV entities for the alignment. The entities are those whose BelongsToAlignment is the
    /// alignment, read without attaching a set: the ones PropertySetManager.FilterPropetyString picks. A read AutoCAD
    /// refuses is the failure, and so is an entity the build would have to write to (see <see cref="Buildable"/>).
    /// </summary>
    private static Result<Maybe<SizeTable>, AecError> SizesOf(
        Database fremDb, Transaction fremTx, Alignment alignment, string alignmentName) =>
        fremDb.GetFjvEntities(fremTx)
            .Traverse(entity => EnkeltPipes.BelongsTo(entity, fremTx, alignmentName)
                .Map(belongs => (Entity: entity, Belongs: belongs)))
            .Map(read => read.Where(x => x.Belongs).Select(x => x.Entity).ToHashSet())
            .Bind(ents => ents.Each(entity => Buildable(entity, fremTx)).Map(() => ents))
            .Map(ents => ents.Count == 0
                ? Maybe<SizeTable>.None
                : Maybe.From(new SizeTable(PipelineSizeArrayFactory
                    .CreateSizeArray(PipelineV2Factory.Create(ents, alignment))
                    .Sizes
                    .ToList())));

    /// <summary>
    /// Refuses an entity the size-array build would have to write to. The build reads DriGraph's ConnectedEntities on
    /// each of its entities (EntityCollection.ReadConnection), and PropertySetManager attaches DriGraph to an entity
    /// that does not carry it; AutoCAD refuses that on a locked layer. Nothing else in the build writes to an entity.
    /// Read only, so an array built at 40187323 is built the same.
    /// </summary>
    private static UnitResult<AecError> Buildable(Entity entity, Transaction tx) =>
        PropertySetFields.Carries(entity, tx, GraphSet)
            .Bind(carries => carries
                ? UnitResult.Success<AecError>()
                : LockedLayer(entity, tx)
                    .Bind((Maybe<string> locked) => locked.Match(
                        layer => UnitResult.Failure(AecError.Drawing(
                            $"{entity.Handle} har intet {GraphSet} og ligger på det låste lag {layer}")),
                        () => UnitResult.Success<AecError>())));

    /// <summary>
    /// As PipeTrimmer.LockedLayer: the name of the entity's layer when it is locked and the entity is not open for
    /// write. Opening the layer is the call AutoCAD can refuse; the flags and the name are read from open objects.
    /// </summary>
    private static Result<Maybe<string>, AecError> LockedLayer(Entity entity, Transaction tx)
    {
        if (entity.IsWriteEnabled)
        {
            return Result.Success<Maybe<string>, AecError>(Maybe<string>.None);
        }

        ObjectId layerId = entity.LayerId;
        return AutoCadCall
            .Run($"læs laget for {entity.Handle}", () => (LayerTableRecord)tx.GetObject(layerId, OpenMode.ForRead))
            .Map(layer => layer.IsLocked ? Maybe.From(layer.Name) : Maybe<string>.None);
    }
}
