using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Yaat.Client.Automation.Protocol;
using Yaat.Client.Automation.Tree;

namespace Yaat.Client.Automation.Handlers;

/// <summary>
/// <c>select_item</c>: selects one item of a ComboBox by setting its <c>SelectedIndex</c>, never through the popup, so an item
/// scrolled out of the popup's view is selected as easily as a visible one. The target (<c>nodeId</c> or <c>selector</c>) is the
/// ComboBox or an element holding one; anything else is <c>INVALID_PARAM</c>; a disabled ComboBox is <c>ELEMENT_DISABLED</c>.
/// Params: the target and exactly one of <c>text</c> (the item's displayed text, matched whole after trimming, case-insensitive)
/// or <c>index</c> (0-based). No match or an index out of range is <c>INVALID_PARAM</c> listing the item count and up to ten
/// item texts; several matches is <c>INVALID_PARAM</c> naming their indexes. A target holding two or more ComboBoxes is
/// <c>AMBIGUOUS_SELECTOR</c> naming them. The selection is read back; a ComboBox holding another item afterwards gets the old
/// item back and is <c>INVALID_PARAM</c> naming the item sent, the item read back and what the ComboBox holds after the restore.
/// </summary>
public sealed class SelectItemHandler(NodeRegistry registry, TargetResolver targets) : IRequestHandler
{
    private const int ListedItems = 10;

    private sealed record SelectItemParams(ElementTarget Target, string? Text, int? Index);

    public string Method => ProtocolMethods.SelectItem;

    public async Task<object> Handle(AutomationRequest request, CancellationToken cancellationToken)
    {
        (JsonElement element, HandlerErrorResult? objectError) = InputParams.RequireObject(request.Params);
        if (objectError is not null)
        {
            return objectError;
        }

        (ElementTarget target, HandlerErrorResult? targetError) = InputParams.ReadTarget(element, "nodeId", "selector");
        (string? text, HandlerErrorResult? textError) = InputParams.ReadOptionalString(element, "text");
        (int? index, HandlerErrorResult? indexError) = ReadOptionalIndex(element);
        HandlerErrorResult? error = targetError ?? textError ?? indexError;
        if ((error is null) && ((text is null) == (index is null)))
        {
            error = HandlerResult.InvalidParam("text", "Give exactly one of 'text' and 'index'.");
        }

        if (error is not null)
        {
            return error;
        }

        return await Dispatcher.UIThread.InvokeAsync(
            () => SelectItem(new SelectItemParams(target, text, index)),
            DispatcherPriority.Default,
            cancellationToken
        );
    }

    private static (int? Value, HandlerErrorResult? Error) ReadOptionalIndex(JsonElement element)
    {
        if (!element.TryGetProperty("index", out JsonElement value) || (value.ValueKind == JsonValueKind.Null))
        {
            return (null, null);
        }

        return ((value.ValueKind == JsonValueKind.Number) && value.TryGetInt32(out int number) && (number >= 0))
            ? (number, null)
            : (null, HandlerResult.InvalidParam("index", "'index' must be a whole number from 0."));
    }

    private object SelectItem(SelectItemParams parameters)
    {
        if (!targets.TryResolve(parameters.Target, out Visual? visual, out HandlerErrorResult? error))
        {
            return error;
        }

        if (!TryFindCombo(visual, parameters.Target, out ComboBox? combo, out HandlerErrorResult? comboError))
        {
            return comboError;
        }

        int nodeId = registry.GetOrRegister(combo);
        if (!combo.IsEffectivelyEnabled)
        {
            return HandlerResult.ElementDisabled(nodeId, combo.GetType().Name);
        }

        (int index, HandlerErrorResult? findError) =
            (parameters.Text is { } text) ? FindByText(combo, text) : CheckIndex(combo, parameters.Index ?? 0);
        string param = (parameters.Text is not null) ? "text" : "index";
        return (findError is not null) ? findError : WriteAndReadBack(combo, nodeId, index, param);
    }

    /// <summary>
    /// The ComboBox <paramref name="visual"/> is, or the one ComboBox it holds; none is <c>INVALID_PARAM</c> and two or more is
    /// <c>AMBIGUOUS_SELECTOR</c> naming them.
    /// </summary>
    private bool TryFindCombo(
        Visual visual,
        ElementTarget target,
        [NotNullWhen(true)] out ComboBox? combo,
        [NotNullWhen(false)] out HandlerErrorResult? error
    )
    {
        combo = visual as ComboBox;
        error = null;
        if (combo is not null)
        {
            return true;
        }

        List<ComboBox> held = [.. visual.GetVisualDescendants().OfType<ComboBox>()];
        string param = target.ParamName;
        if (held.Count == 0)
        {
            error = HandlerResult.InvalidParam(param, $"'{param}' names a {visual.GetType().Name}, which is not a ComboBox and holds none.");
            return false;
        }

        if (held.Count == 1)
        {
            combo = held[0];
            return true;
        }

        string named = string.Join(
            ", ",
            held.Select(c => string.Create(CultureInfo.InvariantCulture, $"node {registry.GetOrRegister(c)} '{c.Name}'"))
        );
        string message = string.Create(
            CultureInfo.InvariantCulture,
            $"'{param}' names a {visual.GetType().Name} holding {held.Count} ComboBoxes: {named}."
        );
        string subject = target.Selector ?? string.Create(CultureInfo.InvariantCulture, $"#{target.NodeId}");
        error = HandlerResult.Error(
            AutomationErrorCodes.AmbiguousSelector,
            message,
            "Target one ComboBox by its node id or a narrower selector.",
            new AmbiguousSelectorDetails(subject, held.Count)
        );
        return false;
    }

    /// <summary>The one item whose text is <paramref name="text"/>, trimmed and case-insensitive; none or several is an error.</summary>
    private static (int Index, HandlerErrorResult? Error) FindByText(ComboBox combo, string text)
    {
        List<string> texts = [.. Enumerable.Range(0, combo.ItemCount).Select(i => TextAt(combo, i))];
        string wanted = text.Trim();
        List<int> matches =
        [
            .. Enumerable.Range(0, texts.Count).Where(i => string.Equals(texts[i].Trim(), wanted, StringComparison.OrdinalIgnoreCase)),
        ];
        if (matches.Count == 1)
        {
            return (matches[0], null);
        }

        string found =
            (matches.Count == 0)
                ? $"No item's text is '{text}'. {Listing(combo)}"
                : string.Create(
                    CultureInfo.InvariantCulture,
                    $"{matches.Count} items' text is '{text}' (indexes {string.Join(", ", matches)}); give 'index'."
                );
        return (-1, HandlerResult.InvalidParam(nameof(text), found));
    }

    private static (int Index, HandlerErrorResult? Error) CheckIndex(ComboBox combo, int index) =>
        (index < combo.ItemCount)
            ? (index, null)
            : (
                -1,
                HandlerResult.InvalidParam(
                    nameof(index),
                    string.Create(CultureInfo.InvariantCulture, $"Index {index} is out of range. {Listing(combo)}")
                )
            );

    /// <summary>The item count and the first ten item texts, in order, for an error; only those ten texts are built.</summary>
    private static string Listing(ComboBox combo)
    {
        int count = combo.ItemCount;
        if (count == 0)
        {
            return "The ComboBox holds no items.";
        }

        string shown = string.Join(", ", Enumerable.Range(0, Math.Min(count, ListedItems)).Select(i => $"'{TextAt(combo, i)}'"));
        string more = (count > ListedItems) ? string.Create(CultureInfo.InvariantCulture, $", … ({count - ListedItems} more)") : "";
        return string.Create(CultureInfo.InvariantCulture, $"The ComboBox holds {count} items: {shown}{more}.");
    }

    /// <summary>
    /// Sets <paramref name="index"/> and reads the selection back; a different read-back puts the old selection back and is an error
    /// on <paramref name="param"/> naming the item sent, the item read back, and the item restored or what the ComboBox holds instead.
    /// </summary>
    private static object WriteAndReadBack(ComboBox combo, int nodeId, int index, string param)
    {
        int old = combo.SelectedIndex;
        combo.SelectedIndex = index;
        int got = combo.SelectedIndex;
        if (got != index)
        {
            combo.SelectedIndex = old;
            int after = combo.SelectedIndex;
            string restore = (after == old) ? $"restored {Named(combo, old)}" : $"restore failed, holds {Named(combo, after)}";
            string message = string.Create(
                CultureInfo.InvariantCulture,
                $"select_item on '{nodeId}': sent {Named(combo, index)}, read back {Named(combo, got)}; {restore}"
            );
            return HandlerResult.InvalidParam(param, message);
        }

        return new SelectItemResult(nodeId, got, TextAt(combo, got));
    }

    private static string Named(ComboBox combo, int index) =>
        ((index >= 0) && (index < combo.ItemCount)) ? string.Create(CultureInfo.InvariantCulture, $"{index} '{TextAt(combo, index)}'") : "nothing";

    /// <summary>
    /// The text the item at <paramref name="index"/> shows: a ComboBoxItem's string content or the item's own string, else the
    /// first text of its control or realized container, else of the item template built over it (an unrealized item, one
    /// scrolled out of the popup or with the popup never opened), else the item's ToString.
    /// </summary>
    private static string TextAt(ComboBox combo, int index)
    {
        object? item = combo.Items[index];
        return PlainText(item) ?? ContainerText(combo, item, index) ?? TemplatedText(combo, item) ?? item?.ToString() ?? "";
    }

    private static string? PlainText(object? item) =>
        item switch
        {
            ComboBoxItem { Content: string content } => content,
            string text => text,
            _ => null,
        };

    private static string? ContainerText(ComboBox combo, object? item, int index) =>
        (((item as Control) ?? combo.ContainerFromIndex(index)) is Control container) ? FirstText(container) : null;

    private static string? TemplatedText(ComboBox combo, object? item)
    {
        if ((item is null) || (combo.ItemTemplate?.Build(item) is not Control built))
        {
            return null;
        }

        built.DataContext = item;
        return FirstText(built);
    }

    private static string? FirstText(Control control)
    {
        IEnumerable<TextBlock> blocks = control.GetVisualDescendants().OfType<TextBlock>();
        if (!blocks.Any())
        {
            blocks = control.GetSelfAndLogicalDescendants().OfType<TextBlock>();
        }

        return blocks.Select(b => b.Text).FirstOrDefault(t => !string.IsNullOrEmpty(t));
    }
}
