using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CSharpFunctionalExtensions;
using IntersectUtilities.MPE.PipePlan;
using Norsyn.AecPropertySets;

namespace IntersectUtilities.MPE.PipePlanDE.ViewModels;

/// <summary>
/// Drives the PDDRAW size palette: a "System" choice, and a "Dimension" choice listing the
/// DNs of the chosen system. Both are mirrored into the per-document
/// <see cref="PipePlanDEState"/>, which PDDRAW reads and also sets from its own prompts.
/// The palette is modeless and stays open across draws.
/// </summary>
internal sealed partial class PipePlanDESizeViewModel : PipePlanDEStatusViewModel
{
    // None until the first DocumentActivated rebind: the palette is constructed up front
    // (process-wide).
    private Maybe<PipePlanDEState> _state = Maybe<PipePlanDEState>.None;
    private bool _suppressSelectionSideEffects;

    private const string NothingChosen = "Vælg system og dimension, og kør PDDRAW.";

    public PipePlanDESizeViewModel()
    {
        Status = NothingChosen;
    }

    public IReadOnlyList<PipePlanDESystem> Systems { get; } = PipePlanDESystem.All;

    /// <summary>The DNs of the chosen system; empty while none is chosen.</summary>
    public ObservableCollection<PipePlanDEDnVm> Dns { get; } = new();

    // The two choices are WPF ComboBox selections, where null is "nothing selected".
    [ObservableProperty]
    private PipePlanDESystem? _selectedSystem;

    [ObservableProperty]
    private PipePlanDEDnVm? _selectedDn;

    /// <summary>Checked = depth &gt; 1.3 m → trench uses B1; unchecked = ≤ 1.3 m → B.</summary>
    [ObservableProperty]
    private bool _isDeep;

    public void Rebind(PipePlanDEState state)
    {
        _state = Maybe.From(state);
        RestoreSelectionFromState();
        ShowStateStatus(state);
    }

    // The status says what the state holds: nothing, a system, or a system and its DN.
    private void ShowStateStatus(PipePlanDEState state) =>
        state.ActiveSystem.Match(
            system => SetStatus(
                state.ActiveDn.Match(
                    dn => $"Aktivt system: {system.Name}, DN {dn}. Kør PDDRAW.",
                    () => $"Aktivt system: {system.Name}. Vælg en dimension."),
                PipePlanStatusKind.Ok),
            () => SetStatus(NothingChosen, PipePlanStatusKind.Info));

    public override void Reload() => RestoreSelectionFromState();

    partial void OnIsDeepChanged(bool value)
    {
        _state.Match(
            state => state.ActiveDepth = value ? PipePlanDETrenchDepth.Deep : PipePlanDETrenchDepth.Shallow,
            // Before the first rebind: the box is set from the state when one is bound.
            () => { });

        if (!_suppressSelectionSideEffects)
        {
            SetStatus(
                value ? "Dybde > 1,3 m: graven bruger B1." : "Dybde ≤ 1,3 m: graven bruger B.",
                PipePlanStatusKind.Info);
        }
    }

    partial void OnSelectedSystemChanged(PipePlanDESystem? value)
    {
        if (_suppressSelectionSideEffects)
        {
            return;
        }

        Maybe.From(value).Match(
            system => _state.Match(
                state =>
                {
                    state.ChooseSystem(system, state.ActiveDn);
                    RestoreSelectionFromState();
                    ShowStateStatus(state);
                },
                () => SetStatus("Ingen aktiv tegning.", PipePlanStatusKind.Warning)),
            // The box is cleared only by RestoreSelectionFromState, under the suppression
            // above: no choice was made.
            () => { });
    }

    partial void OnSelectedDnChanged(PipePlanDEDnVm? value)
    {
        if (_suppressSelectionSideEffects)
        {
            return;
        }

        // The status names a DN only once the state holds it.
        Maybe.From(value).Match(
            chosen => _state
                .ToResult(AecError.Value("Ingen aktiv tegning."))
                .Bind(state => state.ChooseDn(chosen.Dn))
                .Match(
                    () => SetStatus($"Aktiv dimension: DN {chosen.Dn}. Kør PDDRAW.", PipePlanStatusKind.Ok),
                    error => SetStatus(error.Message, PipePlanStatusKind.Warning)),
            // The box is cleared only by RestoreSelectionFromState, under the suppression
            // above: no choice was made.
            () => { });
    }

    private void RestoreSelectionFromState()
    {
        _suppressSelectionSideEffects = true;
        try
        {
            Maybe<PipePlanDESystem> system = _state.Bind(state => state.ActiveSystem);
            SelectedSystem = system.Match(chosen => (PipePlanDESystem?)chosen, () => null);

            Dns.Clear();
            foreach (int dn in system.Match(chosen => chosen.Dns, () => []))
            {
                Dns.Add(new PipePlanDEDnVm(dn, $"DN {dn}"));
            }

            SelectedDn = _state
                .Bind(state => state.ActiveDn)
                .Bind(dn => Dns.TryFirst(item => item.Dn == dn))
                .Match(item => (PipePlanDEDnVm?)item, () => null);
            IsDeep = _state.Match(state => state.ActiveDepth == PipePlanDETrenchDepth.Deep, () => false);
        }
        finally
        {
            _suppressSelectionSideEffects = false;
        }
    }
}

internal sealed class PipePlanDEDnVm
{
    public PipePlanDEDnVm(int dn, string label)
    {
        Dn = dn;
        Label = label;
    }

    public int Dn { get; }

    public string Label { get; }
}
