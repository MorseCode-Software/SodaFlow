using System;
using System.Collections;
using System.Collections.Generic;
using SodaFlow.Bindable.ObjectModel;
using System.Threading.Tasks;

namespace ListProbe;

/// <summary>
///     Which binding: the left box binds CreateList, the right box CreateOneWay of
///     ItemsCell. The two controls use the left box with a plain observable
///     collection that gets the operations of the bindable list (Control), or a reset
///     for each of them (ControlReset). A control counts toward no result.
/// </summary>
public enum Side
{
    Left,
    Right,
    Control,
    ControlReset,

    /// <summary>The left side, with a selected value whose graph refuses a null for a row that stays.</summary>
    Keep
}

/// <summary>The instruments that a UI head gives the probe. Each member runs on the UI thread.</summary>
public interface IProbeHost
{
    /// <summary>The name of the head, as WPF net10.0-windows.</summary>
    string Name { get; }

    /// <summary>The number of rows that the list box shows at one time.</summary>
    int RowsOnScreen { get; }

    /// <summary>Binds the list box of the side to the scenario, and unbinds the other one.</summary>
    void Bind(Side side, Scenario scenario);

    /// <summary>
    ///     Binds the left list box to the control collection, and its selected item to
    ///     the selected value of the scenario. The members that take a control side
    ///     read the left box.
    /// </summary>
    void BindControl(Scenario scenario, ControlCollection items);

    /// <summary>
    ///     Binds two text boxes to the values, with an explicit trigger, the errors of
    ///     INotifyDataErrorInfo, and the default error template of the platform.
    /// </summary>
    void BindValidation(IValidatedBindableValue<string> a, IValidatedBindableValue<string> b);

    void UnbindValidation();

    /// <summary>Sets the text of the box of the field (0 for A, 1 for B), and updates the source in code.</summary>
    void WriteField(int field, string text);

    string FieldText(int field);

    /// <summary>The errors that the control of the field shows now, as text. Empty where it shows none.</summary>
    IReadOnlyList<string> FieldErrors(int field);

    /// <summary>True where the control of the field shows an error.</summary>
    bool FieldHasError(int field);

    /// <summary>Binds the list box of the side to a plain list, for action 12.</summary>
    void BindPlain(Side side, IList list);

    void Unbind();

    /// <summary>Completes when the UI thread did each job, the layout, and the render that it has.</summary>
    Task IdleAsync();

    /// <summary>The containers that the list box made and the containers that it prepared, since the reset.</summary>
    (int Made, int Prepared) Containers(Side side);

    void ResetContainers();

    /// <summary>The SelectionChanged events of the list box since the reset of the containers.</summary>
    int SelectionChanges(Side side);

    /// <summary>Runs at each SelectionChanged of a list box, with the item that it selects now.</summary>
    Action<object?>? SelectionChangedHook { get; set; }

    /// <summary>Scrolls so that the row at the index is the first row on screen.</summary>
    void ScrollToIndex(Side side, int index);

    double ScrollOffset(Side side);

    /// <summary>The item of the first row on screen.</summary>
    object? FirstVisibleItem(Side side);

    object? SelectedItem(Side side);

    /// <summary>Selects the item through the list box, as a click does.</summary>
    void Select(Side side, object item);

    /// <summary>True where the container of the item is there and is selected.</summary>
    bool IsSelectedContainer(Side side, object item);

    /// <summary>Focuses the text box of the row and types the text, with no commit.</summary>
    bool TypeInto(Side side, object item, string text);

    /// <summary>The data context of the element that has the keyboard focus.</summary>
    object? FocusedItem();

    /// <summary>The text in the text box of the row, or null where the row has no container.</summary>
    string? TextOf(Side side, object item);

    /// <summary>The number of items that the list box holds now.</summary>
    int ItemCount(Side side);

    /// <summary>True where the list box holds the item now.</summary>
    bool Holds(Side side, object item);

    /// <summary>The binding errors and the exceptions of the UI thread since the start.</summary>
    int Errors { get; }

    /// <summary>The text of the last error, or null.</summary>
    string? LastError { get; }
}
