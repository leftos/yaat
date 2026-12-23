namespace Yaat.Client.Views.Scope;

/// <summary>
/// CRC's ERAM Response Area wording for the refusals the Scope's client answers itself when the ERAM side answers an entry. A
/// STARS side answer keeps CRC's STARS wording (<see cref="Entries.StarsEntryParser.StarsErrorText"/>).
/// </summary>
internal static class EramResponseTexts
{
    /// <summary>CRC's answer to a function this ERAM adaptation has none of (InputManager's <c>NOT ADAPTED</c>).</summary>
    internal const string NotAdapted = "NOT ADAPTED";

    /// <summary>CRC's answer to a reference no flight holds (<c>MsgFLIDNotStored</c>).</summary>
    internal const string FlidNotStored = "FLID NOT STORED";

    /// <summary>CRC's answer to a send while the client is not connected (InputManager's <c>NOT CONNECTED</c>).</summary>
    internal const string NotConnected = "NOT CONNECTED";

    /// <summary>CRC's answer to a failed message send (<c>MsgMessageTypeMessageFailed</c>).</summary>
    internal const string MessageFailed = "MESSAGE FAILED";

    /// <summary>CRC's answer to an entry with fewer fields than it takes (InputManager's <c>MESSAGE TOO SHORT</c>).</summary>
    internal const string MessageTooShort = "MESSAGE TOO SHORT";

    /// <summary>CRC's answer to an entry with more fields than it takes (InputManager's <c>MESSAGE TOO LONG</c>).</summary>
    internal const string MessageTooLong = "MESSAGE TOO LONG";

    /// <summary>CRC's answer to a beacon code that is not four octal digits (InputManager's <c>BCN CODE FORMAT</c>).</summary>
    internal const string BcnCodeFormat = "BCN CODE FORMAT";

    /// <summary>CRC's answer to a QD altitude limit whose low is not below its high (InputManager's <c>INVALID ALTITUDE LIMITS</c>).</summary>
    internal const string InvalidAltitudeLimits = "INVALID ALTITUDE LIMITS";

    /// <summary>
    /// CRC's format refusal naming <paramref name="entry"/>'s first word (a leading <c>$</c> is the YAAT command marker, not
    /// part of the word): CRC's <c>&lt;field&gt; FORMAT</c> (<c>MsgCofieFormat</c>).
    /// </summary>
    internal static string FormatOf(string entry)
    {
        string text = entry.Trim();
        text = (text.StartsWith(ScopeEntryClassifier.YaatPrefix)) ? text[1..].TrimStart() : text;
        int space = text.IndexOf(' ');
        string word = ((space < 0) ? text : text[..space]).ToUpperInvariant();
        return (word.Length == 0) ? "FORMAT" : $"{word} FORMAT";
    }
}
