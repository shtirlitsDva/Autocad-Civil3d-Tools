using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CSharpFunctionalExtensions;
using IntersectUtilities.MPE.PipePlan;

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

    public PipePlanDESizeViewModel()
    {
        Status = "Vælg system og dimension, og kør PDDRAW.";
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
    }

    public override void Reload() => RestoreSelectionFromState();

    partial void OnIsDeepChanged(bool value)
    {
        _state.Tap(state => state.ActiveDepth = value ? PipePlanDETrenchDepth.Deep : PipePlanDETrenchDepth.Shallow);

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

        Maybe.From(value).Tap(system => _state.Tap(state =>
        {
            state.ChooseSystem(system);
            RestoreSelectionFromState();
            SetStatus(
                state.ActiveDn.Match(
                    dn => $"Aktivt system: {system.Name}, DN {dn}. Kør PDDRAW.",
                    () => $"Aktivt system: {system.Name}. Vælg en dimension."),
                PipePlanStatusKind.Ok);
        }));
    }

    partial void OnSelectedDnChanged(PipePlanDEDnVm? value)
    {
        if (_suppressSelectionSideEffects)
        {
            return;
        }

        Maybe.From(value).Tap(chosen =>
        {
            _state.Tap(state => state.ChooseDn(chosen.Dn));
            SetStatus($"Aktiv dimension: DN {chosen.Dn}. Kør PDDRAW.", PipePlanStatusKind.Ok);
        });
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
