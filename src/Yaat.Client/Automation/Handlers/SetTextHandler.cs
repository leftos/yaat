using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Yaat.Client.Automation.Protocol;
using Yaat.Client.Automation.Tree;

namespace Yaat.Client.Automation.Handlers;

/// <summary>
/// <c>set_text</c>: replaces a TextBox's text and puts the caret at its end. The target (<c>nodeId</c> or
/// <c>selector</c>) is the TextBox or an element holding one, whose first TextBox is written; anything else is
/// <c>INVALID_PARAM</c>; a disabled or read-only TextBox is <c>ELEMENT_DISABLED</c>. Params: the target and <c>text</c>. The text is
/// read back after the write; a box that holds something else (a coercing binding, a handler that rewrites it) gets its old text
/// back and the answer is <c>INVALID_PARAM</c> naming the text sent, the text read back and the text restored.
/// </summary>
public sealed class SetTextHandler(NodeRegistry registry, TargetResolver targets) : IRequestHandler
{
    private sealed record SetTextParams(ElementTarget Target, string Text);

    public string Method => ProtocolMethods.SetText;

    public async Task<object> Handle(AutomationRequest request, CancellationToken cancellationToken)
    {
        (JsonElement element, HandlerErrorResult? objectError) = InputParams.RequireObject(request.Params);
        if (objectError is not null)
        {
            return objectError;
        }

        (ElementTarget target, HandlerErrorResult? targetError) = InputParams.ReadTarget(element, "nodeId", "selector");
        (string text, HandlerErrorResult? textError) = InputParams.ReadRequiredString(element, "text");
        HandlerErrorResult? error = targetError ?? textError;
        if (error is not null)
        {
            return error;
        }

        return await Dispatcher.UIThread.InvokeAsync(() => SetText(new SetTextParams(target, text)));
    }

    private object SetText(SetTextParams parameters)
    {
        if (!targets.TryResolve(parameters.Target, out Visual? visual, out HandlerErrorResult? error))
        {
            return error;
        }

        TextBox? textBox = (visual as TextBox) ?? visual.GetVisualDescendants().OfType<TextBox>().FirstOrDefault();
        if (textBox is null)
        {
            string param = parameters.Target.ParamName;
            return HandlerResult.InvalidParam(param, $"'{param}' names a {visual.GetType().Name}, which is not a TextBox and holds none.");
        }

        if (!textBox.IsEffectivelyEnabled)
        {
            return HandlerResult.ElementDisabled(registry.GetOrRegister(textBox), textBox.GetType().Name);
        }

        if (textBox.IsReadOnly)
        {
            return HandlerResult.ElementDisabled(registry.GetOrRegister(textBox), textBox.GetType().Name, "It is read-only.");
        }

        return WriteAndReadBack(textBox, registry.GetOrRegister(textBox), parameters.Text);
    }

    /// <summary>
    /// Writes <paramref name="text"/> and reads it back; a different read-back puts the old text back and is an error naming the
    /// text sent, read back and restored.
    /// </summary>
    private static object WriteAndReadBack(TextBox textBox, int nodeId, string text)
    {
        string? old = textBox.Text;
        textBox.Text = text;
        string got = textBox.Text ?? "";
        if (!string.Equals(got, text, StringComparison.Ordinal))
        {
            string restore = Restore(textBox, old);
            string message = string.Create(
                CultureInfo.InvariantCulture,
                $"set_text on '{nodeId}': sent '{text}', read back '{got}'; restored '{old ?? ""}'{restore}"
            );
            return HandlerResult.InvalidParam(nameof(text), message);
        }

        textBox.CaretIndex = text.Length;
        textBox.ClearSelection();
        return new SetTextResult(nodeId, got);
    }

    /// <summary>
    /// Puts <paramref name="old"/> back and reads it again: empty when it stuck, else the clause naming what the box holds.
    /// </summary>
    private static string Restore(TextBox textBox, string? old)
    {
        textBox.Text = old;
        textBox.CaretIndex = old?.Length ?? 0;
        string after = textBox.Text ?? "";
        return string.Equals(after, old ?? "", StringComparison.Ordinal) ? "" : $"; restore failed, holds '{after}'";
    }
}
