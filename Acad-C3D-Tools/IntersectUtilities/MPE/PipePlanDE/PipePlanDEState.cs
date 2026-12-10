using CSharpFunctionalExtensions;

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

    /// <summary>Makes <paramref name="system"/> active. The DN stays when the system has it;
    /// otherwise there is none until the user picks one.</summary>
    public void ChooseSystem(PipePlanDESystem system)
    {
        ActiveSystem = Maybe.From(system);
        ActiveDn = ActiveDn.Where(system.Dns.Contains);
    }

    /// <summary>Makes <paramref name="dn"/> the DN to draw. Callers offer only the active
    /// system's DNs; any other leaves no DN.</summary>
    public void ChooseDn(int dn) =>
        ActiveDn = ActiveSystem.Where(system => system.Dns.Contains(dn)).Map(_ => dn);

    public void Dispose()
    {
    }
}
