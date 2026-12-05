namespace Yaat.Sim.Commands;

public enum ArgMode
{
    None,
    Required,
    Optional,
}

public record CommandDefinition(
    CanonicalCommandType Type,
    string Label,
    string Category,
    bool IsGlobal,
    string[] DefaultAliases,
    CommandOverload[] Overloads,
    CompoundModifier[]? CompoundModifiers = null,
    string[]? SyntaxPatterns = null
)
{
    /// <summary>
    /// The dimensions this command occupies while it is still <em>queued</em> — which incoming commands
    /// displace it before it has fired. Deliberately not the same question as
    /// <c>CommandDescriber.GetCommandDimension</c>, which reports what a command seizes once it does fire:
    /// a pattern entry or an approach clearance takes all three axes at that point, but while it waits its
    /// turn it is only a lateral plan. A fresh vector or DCT replaces that plan and must cancel it; an
    /// altitude or speed assignment issued on the way to the trigger must leave it alone.
    ///
    /// Required so that a new command cannot silently inherit <see cref="CommandDimension.None"/> and
    /// survive every supersede — the defect behind #336 and #422.
    /// </summary>
    public required CommandDimension QueuedDimension { get; init; }

    /// <summary>
    /// The axes this command seizes when it <em>fires</em> — what a fresh issue of it supersedes, and what
    /// <c>CommandDescriber.GetCommandDimension</c> answers for it.
    ///
    /// Required so that a new command cannot silently inherit <see cref="CommandDimension.None"/> and supersede
    /// nothing. The instance-sensitive shapes — a takeoff clearance naming a departure or altitude, CrossFix carrying
    /// a speed, and EXP carrying an altitude — declare the union of what they can seize; the code arm decides the
    /// actual value per instance.
    /// </summary>
    public required CommandDimension FiredDimension { get; init; }

    public bool ProducesPilotUnable { get; init; }

    /// <summary>
    /// True for the sim-control resets (WARP, WARPG, DEL) that start the aircraft over: issued unconditionally, they cancel
    /// every queued block and pending WAIT whatever axis it occupies. Every other command, one on every airborne axis
    /// included, cancels only the queued work on the axes it takes.
    /// </summary>
    public bool IsReset { get; init; }

    public ArgMode ArgMode => DeriveArgMode();

    public string SampleArg => Overloads.SelectMany(o => o.Parameters).FirstOrDefault(p => !p.IsLiteral)?.TypeHint ?? "";

    private ArgMode DeriveArgMode()
    {
        bool hasBare = Overloads.Any(o => o.Parameters.Length == 0);
        bool hasParams = Overloads.Any(o => o.Parameters.Length > 0);
        // Compound modifiers (e.g. RES CROSS <rwy>, CLAND NODEL) are optional arguments too —
        // a verb whose only overload is bare but that carries modifiers still accepts input.
        // Without this, the client parser rejects "RES CROSS 28L" with "does not accept
        // arguments", which then prevents the callsign prefix from being stripped.
        bool hasModifiers = CompoundModifiers is { Length: > 0 };
        if (!hasParams && !hasModifiers)
        {
            return ArgMode.None;
        }

        if (!hasParams)
        {
            // Modifier-only verb: the bare form is always valid, so the argument is optional.
            return ArgMode.Optional;
        }

        return hasBare ? ArgMode.Optional : ArgMode.Required;
    }
}

public record CommandOverload(string? VariantLabel, CommandParameter[] Parameters, string? UsageHint);

public record CompoundModifier(string Keyword, string? ArgHint, bool Repeatable)
{
    /// <summary>
    /// True when the parser only reads this modifier off the command's first argument token — PUSH's
    /// <c>@parking</c>/<c>$spot</c>, which <c>GroundCommandParser.ParsePushback</c> strips from
    /// <c>tokens[0]</c> and nowhere else. Later in the argument list the same token means something else
    /// (<c>PUSH TE @B27</c> reads <c>@B27</c> as a facing taxiway), so autocomplete must not offer it
    /// past the first slot.
    /// </summary>
    public bool LeadingTokenOnly { get; init; }

    /// <summary>
    /// True when this modifier is a complete form on its own at the command's first argument slot — TAXI's
    /// <c>RWY 28R</c> is the canonical no-route taxi, so autocomplete offers the keyword before any route
    /// token is typed. A command with no modifier flagged here keeps its first slot for its parameters alone.
    /// </summary>
    public bool StandsAlone { get; init; }
}

/// <summary>
/// The two dimensions a registry row declares, carried as one value so the registry builders keep their parameter
/// counts: <see cref="Queued"/> is what the command occupies while it waits, <see cref="Fired"/> what it seizes when
/// it fires.
/// </summary>
internal readonly record struct QueueDimensions(CommandDimension Queued, CommandDimension Fired);
