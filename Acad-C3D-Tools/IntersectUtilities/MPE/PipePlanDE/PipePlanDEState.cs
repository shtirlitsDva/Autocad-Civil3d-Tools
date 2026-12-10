using CSharpFunctionalExtensions;
using Norsyn.AecPropertySets;

namespace IntersectUtilities.MPE.PipePlanDE;

/// <summary>
/// Per-document German-pipe session state: the active system and DN that drive PDDRAW,
/// chosen in the DE palette or at PDDRAW's prompts, and the depth band. Kept as a
/// per-document class (mirroring <c>PipePlanState</c>); none of it is kept in the drawing.
/// </summary>
internal sealed class PipePlanDEState : IDisposable
{
    /// <summary>The active system; None until the user picks one.</summary>
    public Maybe<PipePlanDESystem> ActiveSystem { get; private set; } = Maybe<PipePlanDESystem>.None;

    /// <summary>The DN to draw, always one of <see cref="ActiveSystem"/>'s; None until the user
    /// picks one.</summary>
    public Maybe<int> ActiveDn { get; private set; } = Maybe<int>.None;

    /// <summary>Excavation depth band chosen alongside the DN; selects B vs B1 for the
    /// trench. Defaults to Shallow (≤ 1.3 m → B), the common case.</summary>
    public PipePlanDETrenchDepth ActiveDepth { get; set; } = PipePlanDETrenchDepth.Shallow;

    /// <summary>Makes <paramref name="system"/> active with <paramref name="dn"/> when the system
    /// has it; otherwise with no DN until the user picks one.</summary>
    public void ChooseSystem(PipePlanDESystem system, Maybe<int> dn)
    {
        ActiveSystem = Maybe.From(system);
        ActiveDn = dn.Where(system.Dns.Contains);
    }

    /// <summary>Makes <paramref name="system"/> and <paramref name="dn"/> the active pair. Fails,
    /// changing nothing, when the system has no such DN.</summary>
    public UnitResult<AecError> Choose(PipePlanDESystem system, int dn) =>
        system.CheckDn(dn).Match(
            accepted =>
            {
                ActiveSystem = Maybe.From(system);
                ActiveDn = Maybe.From(accepted);
                return UnitResult.Success<AecError>();
            },
            error => UnitResult.Failure(error));

    /// <summary>Makes <paramref name="dn"/> the DN of the active system. Fails, changing nothing,
    /// when no system is active or it has no such DN.</summary>
    public UnitResult<AecError> ChooseDn(int dn) =>
        ActiveSystem.Match(
            system => Choose(system, dn),
            () => UnitResult.Failure(AecError.Value("Vælg et system først.")));

    public void Dispose()
    {
    }
}
