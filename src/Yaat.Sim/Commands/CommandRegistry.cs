using static Yaat.Sim.Commands.CanonicalCommandType;

namespace Yaat.Sim.Commands;

public static class CommandRegistry
{
    public static IReadOnlyDictionary<CanonicalCommandType, CommandDefinition> All { get; } = Build();

    /// <summary>
    /// Reverse lookup: alias (uppercased) → CanonicalCommandType.
    /// Used by CommandParser as a fallback when the switch doesn't handle a verb.
    /// </summary>
    public static IReadOnlyDictionary<string, CanonicalCommandType> AliasToCanonicType { get; } = BuildAliasToCanonicType();

    public static CommandDefinition? Get(CanonicalCommandType type) => All.GetValueOrDefault(type);

    public static IReadOnlyList<string> AliasesFor(CanonicalCommandType type) =>
        All.TryGetValue(type, out CommandDefinition? def) ? def.DefaultAliases : [];

    public static bool IsAliasFor(CanonicalCommandType type, string token)
    {
        foreach (string alias in AliasesFor(type))
        {
            if (string.Equals(alias, token, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static IReadOnlyList<CommandDefinition> ByCategory(string category) => [.. All.Values.Where(d => d.Category == category)];

    /// <summary>
    /// Renders the expected signature for a command suitable for inclusion in parse-error
    /// feedback. Examples: "CM &lt;altitude&gt;", "RWY &lt;runway&gt; [TAXI &lt;path&gt;]",
    /// "EXP | EXP &lt;altitude&gt;". Required parameters are rendered as &lt;name&gt;,
    /// optionals as [&lt;name&gt;], literals stay uppercase. Returns the bare verb if the
    /// command type isn't in the registry.
    /// </summary>
    public static string RenderSignature(CanonicalCommandType type)
    {
        if (!All.TryGetValue(type, out CommandDefinition? def))
        {
            return type.ToString().ToUpperInvariant();
        }

        string verb = def.DefaultAliases.Length > 0 ? def.DefaultAliases[0] : def.Type.ToString().ToUpperInvariant();
        if (def.Overloads.Length == 0)
        {
            return verb;
        }

        var rendered = new List<string>(def.Overloads.Length);
        foreach (CommandOverload overload in def.Overloads)
        {
            rendered.Add(RenderOverload(verb, overload));
        }

        return string.Join(" | ", rendered);
    }

    private static string RenderOverload(string verb, CommandOverload overload)
    {
        if (overload.Parameters.Length == 0)
        {
            return verb;
        }

        var parts = new List<string>(overload.Parameters.Length + 1) { verb };
        foreach (CommandParameter param in overload.Parameters)
        {
            if (param.IsLiteral)
            {
                parts.Add(param.IsOptional ? $"[{param.Name.ToUpperInvariant()}]" : param.Name.ToUpperInvariant());
                continue;
            }

            string name = param.Repeatable ? $"{param.Name}..." : param.Name;
            parts.Add(param.IsOptional ? $"[<{name}>]" : $"<{name}>");
        }

        return string.Join(' ', parts);
    }

    /// <summary>
    /// Returns the set of aliases (uppercased) for commands where every overload
    /// takes exactly one required non-literal parameter. Used by ExpandMultiCommand
    /// to split concatenated verb-arg pairs like "FH 270 CM 5000" → "FH 270, CM 5000".
    /// </summary>
    public static HashSet<string> SingleArgAliases { get; } = BuildSingleArgAliases();

    private static HashSet<string> BuildSingleArgAliases()
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (CommandDefinition def in All.Values)
        {
            if (def.Overloads.Length == 0)
            {
                continue;
            }

            // A verb is splittable if it has an overload with exactly 1 non-literal param
            // AND no overload has more than 1 non-literal param (avoids multi-arg verbs like DEPART).
            bool hasSingleArg = def.Overloads.Any(o => o.Parameters.Count(p => !p.IsLiteral) == 1);
            bool hasMultiArg = def.Overloads.Any(o => o.Parameters.Count(p => !p.IsLiteral) > 1);

            if (!hasSingleArg || hasMultiArg)
            {
                continue;
            }

            foreach (string alias in def.DefaultAliases)
            {
                result.Add(alias);
            }
        }

        return result;
    }

    private static Dictionary<string, CanonicalCommandType> BuildAliasToCanonicType()
    {
        var result = new Dictionary<string, CanonicalCommandType>(StringComparer.OrdinalIgnoreCase);
        foreach (CommandDefinition def in All.Values)
        {
            foreach (string alias in def.DefaultAliases)
            {
                result.TryAdd(alias, def.Type);
            }
        }

        return result;
    }

    private static Dictionary<CanonicalCommandType, CommandDefinition> Build()
    {
        CommandDefinition[] defs =
        [
            .. HeadingCommands(),
            .. AltitudeSpeedCommands(),
            .. ForceCommands(),
            .. TransponderCommands(),
            .. NavigationCommands(),
            .. TowerCommands(),
            .. PatternCommands(),
            .. HoldCommands(),
            .. HelicopterCommands(),
            .. GroundCommands(),
            .. SimControlCommands(),
            .. TrackCommands(),
            .. DataCommands(),
            .. CoordinationCommands(),
            .. BroadcastCommands(),
            .. ApproachCommands(),
            .. QueueCommands(),
            .. ConsolidationCommands(),
            .. FlightPlanCommands(),
        ];
        return defs.ToDictionary(d => d.Type);
    }

    private static CommandDefinition[] HeadingCommands() =>
        [
            Cmd(
                FlyHeading,
                "Fly Heading",
                "Heading",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.Lateral),
                false,
                ["FH", "H"],
                [O(null, [R("heading", "0-360")], "Fly assigned heading")]
            ),
            Cmd(
                TurnLeft,
                "Turn Left",
                "Heading",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.Lateral),
                false,
                ["TL", "L"],
                [O(null, [R("heading", "0-360")], "Turn left to heading")]
            ),
            Cmd(
                TurnRight,
                "Turn Right",
                "Heading",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.Lateral),
                false,
                ["TR", "R"],
                [O(null, [R("heading", "0-360")], "Turn right to heading")]
            ),
            Cmd(
                RelativeLeft,
                "Relative Left",
                "Heading",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.Lateral),
                false,
                ["RELL", "LT"],
                [O(null, [R("degrees", "1-360")], "Turn left by degrees")],
                syntaxPatterns: ["T{n}L"]
            ),
            Cmd(
                RelativeRight,
                "Relative Right",
                "Heading",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.Lateral),
                false,
                ["RELR", "RT"],
                [O(null, [R("degrees", "1-360")], "Turn right by degrees")],
                syntaxPatterns: ["T{n}R"]
            ),
            Bare(
                FlyPresentHeading,
                "Fly Present Heading",
                "Heading",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.Lateral),
                false,
                ["FPH", "FCH"]
            ),
        ];

    private static CommandDefinition[] AltitudeSpeedCommands() =>
        [
            Cmd(
                ClimbMaintain,
                "Climb/Maintain",
                "Altitude / Speed",
                new QueueDimensions(CommandDimension.Vertical, CommandDimension.Vertical),
                false,
                ["CM"],
                [O(null, [R("altitude", "altitude in hundreds")], "Climb and maintain altitude")]
            ),
            Cmd(
                DescendMaintain,
                "Descend/Maintain",
                "Altitude / Speed",
                new QueueDimensions(CommandDimension.Vertical, CommandDimension.Vertical),
                false,
                ["DM"],
                [O(null, [R("altitude", "altitude in hundreds")], "Descend and maintain altitude")]
            ),
            Bare(
                PresentAltitude,
                "Maintain Present Altitude",
                "Altitude / Speed",
                new QueueDimensions(CommandDimension.Vertical, CommandDimension.Vertical),
                false,
                ["PA"]
            ),
            Cmd(
                Speed,
                "Speed",
                "Altitude / Speed",
                new QueueDimensions(CommandDimension.Speed, CommandDimension.Speed),
                false,
                ["SPD", "SPEED", "DS", "IS", "SLOW", "SL"],
                [O(null, [R("speed", "knots IAS, or RFAS for final approach speed")], "Maintain speed")]
            ),
            Cmd(
                ForceSpeedFinal,
                "Force Speed (Final)",
                "Altitude / Speed",
                new QueueDimensions(CommandDimension.Speed, CommandDimension.Speed),
                false,
                ["SPEEDF", "SPDF", "SLF"],
                [O(null, [R("speed", "knots IAS (+/- ok)")], "Maintain speed, overriding the 5nm-final restriction")]
            ),
            Bare(
                ResumeNormalSpeed,
                "Resume Normal Speed",
                "Altitude / Speed",
                new QueueDimensions(CommandDimension.Speed, CommandDimension.Speed),
                false,
                ["RNS", "NS"]
            ),
            Bare(
                ResumePublishedSpeed,
                "Resume Published Speed",
                "Altitude / Speed",
                new QueueDimensions(CommandDimension.Speed, CommandDimension.Speed),
                false,
                ["RPS"]
            ),
            Bare(
                ReduceToFinalApproachSpeed,
                "Reduce to Final Approach Speed",
                "Altitude / Speed",
                new QueueDimensions(CommandDimension.Speed, CommandDimension.Speed),
                false,
                ["RFAS", "FAS"]
            ),
            Bare(
                DeleteSpeedRestrictions,
                "Delete Speed Restrictions",
                "Altitude / Speed",
                new QueueDimensions(CommandDimension.Speed, CommandDimension.Speed),
                false,
                ["DSR"]
            ),
            Cmd(
                Expedite,
                "Expedite",
                "Altitude / Speed",
                new QueueDimensions(CommandDimension.None, CommandDimension.Vertical),
                false,
                ["EXP"],
                [
                    O(null, [], "Expedite current climb/descent (or taxi when on the ground)"),
                    O("Altitude", [R("altitude", "altitude in hundreds")], "Assign altitude and expedite the climb/descent to it"),
                ]
            ),
            Bare(NormalRate, "Normal Rate", "Altitude / Speed", new QueueDimensions(CommandDimension.None, CommandDimension.None), false, ["NORM"]),
            Cmd(
                Mach,
                "Maintain Mach",
                "Altitude / Speed",
                new QueueDimensions(CommandDimension.Speed, CommandDimension.Speed),
                false,
                ["MACH", "M"],
                [O(null, [R("mach", ".XX mach number")], "Maintain Mach number")]
            ),
            Bare(
                SpeedMax,
                "Maximum Forward Speed",
                "Altitude / Speed",
                new QueueDimensions(CommandDimension.Speed, CommandDimension.Speed),
                false,
                ["SMAX", "BFS", "MAXSPD"]
            ),
        ];

    private static CommandDefinition[] ForceCommands() =>
        [
            Cmd(
                ForceHeading,
                "Force Heading",
                "Sim Control",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.Lateral),
                false,
                ["FHN"],
                [O(null, [R("heading", "0-360")], "Instantly set heading")]
            ),
            Cmd(
                ForceAltitude,
                "Force Altitude",
                "Sim Control",
                new QueueDimensions(CommandDimension.Vertical, CommandDimension.Vertical),
                false,
                ["CMN", "DMN"],
                [O(null, [R("altitude", "altitude in hundreds")], "Instantly set altitude")]
            ),
            Cmd(
                ForceSpeed,
                "Force Speed",
                "Sim Control",
                new QueueDimensions(CommandDimension.Speed, CommandDimension.Speed),
                false,
                ["SPDN", "SLN", "SPEEDN"],
                [O(null, [R("speed", "knots IAS, or RFAS for final approach speed")], "Instantly set speed")]
            ),
            Cmd(
                Warp,
                "Warp to Position",
                "Sim Control",
                new QueueDimensions(CommandDimension.None, CommandDimension.All),
                false,
                ["WARP"],
                [
                    O(
                        null,
                        [
                            R("FRD", "fix/radial/distance"),
                            Opt("heading", "1-360 (omit to keep current)"),
                            Opt("altitude", "feet or hundreds (omit to keep current)"),
                            Opt("speed", "knots IAS (omit to keep current)"),
                        ],
                        "Teleport aircraft to position"
                    ),
                ]
            ) with
            {
                IsReset = true,
            },
            Cmd(
                WarpGround,
                "Warp Ground",
                "Sim Control",
                new QueueDimensions(CommandDimension.None, CommandDimension.All),
                false,
                ["WARPG"],
                [O(null, [R("location", "C B / #42 / @B12 / $9")], "Teleport aircraft on ground")]
            ) with
            {
                IsReset = true,
            },
        ];

    private static CommandDefinition[] TransponderCommands() =>
        [
            Cmd(
                Squawk,
                "Squawk",
                "Transponder",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["SQ", "SQUAWK"],
                [O(null, [], "Squawk the assigned code"), O("Code", [R("code", "0000-7777")], "Assign squawk code")]
            ),
            Bare(SquawkVfr, "Squawk VFR", "Transponder", new QueueDimensions(CommandDimension.None, CommandDimension.None), false, ["SQVFR", "SQV"]),
            Bare(
                SquawkNormal,
                "Squawk Normal",
                "Transponder",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["SQNORM", "SN", "SQA", "SQON"]
            ),
            Bare(
                SquawkStandby,
                "Squawk Standby",
                "Transponder",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["SQSBY", "SQS", "SS"]
            ),
            Bare(
                Ident,
                "Ident",
                "Transponder",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["IDENT", "ID", "SQI", "SQID"]
            ),
            Bare(RandomSquawk, "Random Squawk", "Transponder", new QueueDimensions(CommandDimension.None, CommandDimension.None), false, ["RANDSQ"]),
            Bare(SquawkAll, "Squawk All", "Transponder", new QueueDimensions(CommandDimension.None, CommandDimension.None), true, ["SQALL"]),
            Bare(
                SquawkNormalAll,
                "Squawk Normal All",
                "Transponder",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                true,
                ["SNALL"]
            ),
            Bare(
                SquawkStandbyAll,
                "Squawk Standby All",
                "Transponder",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                true,
                ["SSALL"]
            ),
        ];

    private static CommandDefinition[] NavigationCommands() =>
        [
            Cmd(
                DirectTo,
                "Direct To",
                "Navigation",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.Lateral),
                false,
                ["DCT"],
                [O(null, [R("fix", "fix name")], "Proceed direct to fix")]
            ),
            Bare(OnCourse, "On Course", "Navigation", new QueueDimensions(CommandDimension.Lateral, CommandDimension.Lateral), false, ["OC"]),
            Cmd(
                ForceDirectTo,
                "Force Direct To Fix",
                "Navigation",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.Lateral),
                false,
                ["DCTF"],
                [O(null, [R("fix", "fix name")], "Direct to fix (bypass validation)")]
            ),
            Cmd(
                AppendDirectTo,
                "Append Direct To",
                "Navigation",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.Lateral),
                false,
                ["ADCT"],
                [O(null, [R("fix", "fix name")], "Append direct-to after current route")]
            ),
            Cmd(
                AppendForceDirectTo,
                "Append Force Direct To",
                "Navigation",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.Lateral),
                false,
                ["ADCTF"],
                [O(null, [R("fix", "fix name")], "Append force direct-to after current route")]
            ),
            Cmd(
                TurnLeftDirectTo,
                "Turn Left Direct To",
                "Navigation",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.Lateral),
                false,
                ["TLDCT"],
                [O(null, [R("fix", "fix name")], "Turn left, proceed direct to fix")]
            ),
            Cmd(
                TurnRightDirectTo,
                "Turn Right Direct To",
                "Navigation",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.Lateral),
                false,
                ["TRDCT"],
                [O(null, [R("fix", "fix name")], "Turn right, proceed direct to fix")]
            ),
        ];

    private static CommandDefinition[] TowerCommands() =>
        [
            Cmd(
                LineUpAndWait,
                "Line Up and Wait",
                "Tower",
                new QueueDimensions(CommandDimension.Ground, CommandDimension.Ground),
                false,
                ["LUAW", "POS", "LU", "PH"],
                [O(null, [], "Line up and wait"), O("Runway", [R("runway", "runway designator")], "Line up and wait on the named runway")],
                [Mod("IMM", null, false), Mod("WD", null, false), Mod("ND", null, false)]
            ),
            Cmd(
                ClearedForTakeoff,
                "Cleared for Takeoff",
                "Tower",
                new QueueDimensions(CommandDimension.Ground, CommandDimension.Ground | CommandDimension.Lateral | CommandDimension.Vertical),
                false,
                ["CTO"],
                [
                    O(null, [], "Cleared for takeoff (fly runway heading)"),
                    O("RH", [L("RH"), Opt("altitude", "alt")], "Fly runway heading on departure"),
                    O("OC", [L("OC"), Opt("altitude", "alt")], "Fly on course after departure"),
                    O("Heading", [R("heading", "001-360"), Opt("altitude", "alt")], "Fly heading on departure"),
                    O("LT", [L("LT"), R("heading", "0-360"), Opt("altitude", "alt")], "Turn left to heading on departure"),
                    O("RT", [L("RT"), R("heading", "0-360"), Opt("altitude", "alt")], "Turn right to heading on departure"),
                    O("MLT", [L("MLT"), Opt("runway", "runway designator")], "Make left traffic on departure"),
                    O("MRT", [L("MRT"), Opt("runway", "runway designator")], "Make right traffic on departure"),
                    O("DCT", [L("DCT"), R("fix", "fix name"), Opt("altitude", "alt")], "Proceed direct to fix on departure"),
                    O("TLDCT", [L("TLDCT"), R("fix", "fix name"), Opt("altitude", "alt")], "Turn left direct to fix on departure"),
                    O("TRDCT", [L("TRDCT"), R("fix", "fix name"), Opt("altitude", "alt")], "Turn right direct to fix on departure"),
                    O("MRC", [L("MRC"), Opt("altitude", "alt")], "Turn right crosswind on departure"),
                    O("MRD", [L("MRD"), Opt("altitude", "alt")], "Turn right downwind on departure"),
                    O("MLC", [L("MLC"), Opt("altitude", "alt")], "Turn left crosswind on departure"),
                    O("MLD", [L("MLD"), Opt("altitude", "alt")], "Turn left downwind on departure"),
                    O("MR270", [L("MR270"), Opt("altitude", "alt")], "Right 270 on departure"),
                    O("ML270", [L("ML270"), Opt("altitude", "alt")], "Left 270 on departure"),
                    O(
                        "ODP",
                        [R("odp", "ODP + runway, e.g. ODP30"), Opt("turn", "TL or TR"), Opt("heading", "001-360"), Opt("altitude", "alt")],
                        "Fly the runway's obstacle departure procedure"
                    ),
                    O(
                        "VCOA",
                        [R("vcoa", "VCOA + runway, e.g. VCOA28R"), Opt("turn", "TL or TR"), Opt("altitude", "alt")],
                        "Climb in visual conditions over the airport"
                    ),
                    O("Runway", [R("runway", "runway designator")], "Cleared for takeoff on the named runway, then any form above"),
                ],
                [Mod("CWT", null, false), Mod("IMM", null, false), Mod("WD", null, false), Mod("ND", null, false)]
            ),
            Bare(
                CancelTakeoffClearance,
                "Cancel Takeoff Clearance",
                "Tower",
                new QueueDimensions(CommandDimension.Ground, CommandDimension.Ground),
                false,
                ["CTOC"]
            ),
            Cmd(
                GoAround,
                "Go Around",
                "Tower",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.All),
                false,
                ["GA"],
                [
                    O(null, [], "Go around (published missed approach on an instrument approach, else runway heading)"),
                    O("Heading", [R("heading", "0-360")], "Go around and fly heading"),
                    O("Heading+Alt", [R("heading", "0-360"), R("altitude", "alt")], "Go around, fly heading, climb to altitude"),
                    O("MLT", [L("MLT")], "Go around, make left traffic"),
                    O("MRT", [L("MRT")], "Go around, make right traffic"),
                    O("MLT+Alt", [L("MLT"), R("altitude", "pattern alt")], "Go around, left traffic at altitude"),
                    O("MRT+Alt", [L("MRT"), R("altitude", "pattern alt")], "Go around, right traffic at altitude"),
                ]
            ),
            Cmd(
                ClearedToLand,
                "Cleared to Land",
                "Tower",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.All),
                false,
                ["CLAND", "CL", "FS"],
                [O(null, [], "Cleared to land"), O(null, [R("runway", "runway")], "Cleared to land on runway")],
                [Mod("NODEL", null, false), Mod("CWT", null, false)]
            ),
            Cmd(
                LandAndHoldShort,
                "Land and Hold Short",
                "Tower",
                new QueueDimensions(CommandDimension.Lateral | CommandDimension.Ground, CommandDimension.All),
                false,
                ["LAHSO"],
                [O(null, [R("runway", "hold short runway")], "Cleared to land, hold short of runway")]
            ),
            Bare(
                CancelLandingClearance,
                "Cancel Landing Clearance",
                "Tower",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.All),
                false,
                ["CLC", "CTLC"]
            ),
            Bare(ForceLanding, "Force Landing", "Tower", new QueueDimensions(CommandDimension.Lateral, CommandDimension.All), false, ["CLANDF"]),
            Cmd(
                TouchAndGo,
                "Touch and Go",
                "Tower",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.All),
                false,
                ["TG"],
                [
                    O(null, [], "Touch and go"),
                    O("Runway", [R("runway", "runway designator")], "Touch and go runway"),
                    O("Traffic", [R("direction", "MLT/MRT")], "Touch and go, make traffic"),
                ]
            ),
            Cmd(
                StopAndGo,
                "Stop and Go",
                "Tower",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.All),
                false,
                ["SG"],
                [O(null, [], "Stop and go"), O("Traffic", [R("direction", "MLT/MRT")], "Stop and go, make traffic")]
            ),
            Cmd(
                LowApproach,
                "Low Approach",
                "Tower",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.All),
                false,
                ["LA"],
                [O(null, [], "Low approach"), O("Traffic", [R("direction", "MLT/MRT")], "Low approach, make traffic")]
            ),
            Cmd(
                ClearedForOption,
                "Cleared for the Option",
                "Tower",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.All),
                false,
                ["COPT"],
                [O(null, [], "Cleared for the option"), O("Traffic", [R("direction", "MLT/MRT")], "Option, make traffic")]
            ),
        ];

    private static CommandDefinition[] PatternCommands() =>
        [
            PatternEntry(EnterLeftDownwind, "Enter Left Downwind", CommandDimension.Lateral, ["ELD"], takesDownwindWidth: true),
            PatternEntry(EnterRightDownwind, "Enter Right Downwind", CommandDimension.Lateral, ["ERD"], takesDownwindWidth: true),
            PatternEntry(EnterLeftCrosswind, "Enter Left Crosswind", CommandDimension.Lateral, ["ELC"], takesDownwindWidth: false),
            PatternEntry(EnterRightCrosswind, "Enter Right Crosswind", CommandDimension.Lateral, ["ERC"], takesDownwindWidth: false),
            Cmd(
                EnterLeftBase,
                "Enter Left Base",
                "Pattern",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.All),
                false,
                ["ELB"],
                [
                    O(null, [], "Enter left base for current runway"),
                    O("Runway", [R("runway", "runway designator"), FloorToken()], "Enter left base for runway"),
                    O(
                        "Runway + Distance",
                        [R("runway", "runway designator"), R("distance", "nm from threshold"), FloorToken()],
                        "Enter left base at distance"
                    ),
                ]
            ),
            Cmd(
                EnterRightBase,
                "Enter Right Base",
                "Pattern",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.All),
                false,
                ["ERB"],
                [
                    O(null, [], "Enter right base for current runway"),
                    O("Runway", [R("runway", "runway designator"), FloorToken()], "Enter right base for runway"),
                    O(
                        "Runway + Distance",
                        [R("runway", "runway designator"), R("distance", "nm from threshold"), FloorToken()],
                        "Enter right base at distance"
                    ),
                ]
            ),
            PatternEntry(EnterFinal, "Enter Final", CommandDimension.Lateral, ["EF"], takesDownwindWidth: false),
            Cmd(
                MakeLeftTraffic,
                "Make Left Traffic",
                "Pattern",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.All),
                false,
                ["MLT"],
                [
                    O(null, [], "Make left traffic for current runway"),
                    O("Runway", [R("runway", "runway designator")], "Make left traffic for runway"),
                    O("Altitude", [R("altitude", "pattern alt")], "Make left traffic at altitude"),
                    O("RunwayAltitude", [R("runway", "runway designator"), R("altitude", "pattern alt")], "Make left traffic for runway at altitude"),
                ]
            ),
            Cmd(
                MakeRightTraffic,
                "Make Right Traffic",
                "Pattern",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.All),
                false,
                ["MRT"],
                [
                    O(null, [], "Make right traffic for current runway"),
                    O("Runway", [R("runway", "runway designator")], "Make right traffic for runway"),
                    O("Altitude", [R("altitude", "pattern alt")], "Make right traffic at altitude"),
                    O(
                        "RunwayAltitude",
                        [R("runway", "runway designator"), R("altitude", "pattern alt")],
                        "Make right traffic for runway at altitude"
                    ),
                ]
            ),
            Bare(TurnCrosswind, "Turn Crosswind", "Pattern", new QueueDimensions(CommandDimension.Lateral, CommandDimension.All), false, ["TC"]),
            Bare(TurnDownwind, "Turn Downwind", "Pattern", new QueueDimensions(CommandDimension.Lateral, CommandDimension.All), false, ["TD"]),
            Bare(TurnBase, "Turn Base", "Pattern", new QueueDimensions(CommandDimension.Lateral, CommandDimension.All), false, ["TB"]),
            Cmd(
                ExtendPattern,
                "Extend Pattern Leg",
                "Pattern",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.All),
                false,
                ["EXT", "EXTEND"],
                [
                    O(null, [], "Extend current pattern leg"),
                    O("Leg", [R("leg", "pattern leg")], "Extend specific pattern leg (rolls back one leg if already past it)"),
                ]
            ),
            Bare(
                MakeShortApproach,
                "Make Short Approach",
                "Pattern",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.All),
                false,
                ["SA", "MSA"]
            ),
            Bare(
                MakeNormalApproach,
                "Make Normal Approach",
                "Pattern",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.All),
                false,
                ["MNA"]
            ),
            Bare(Cancel270, "Cancel 270", "Pattern", new QueueDimensions(CommandDimension.Lateral, CommandDimension.All), false, ["NO270"]),
            Bare(
                CancelAltitudeRestriction,
                "Cancel Altitude Restriction",
                "Pattern",
                new QueueDimensions(CommandDimension.Vertical, CommandDimension.Vertical),
                false,
                ["CNCLALT"]
            ),
            Bare(
                MakeLeft360,
                "Make Left 360",
                "Pattern",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.All),
                false,
                ["L360", "ML3", "ML360"]
            ),
            Bare(
                MakeRight360,
                "Make Right 360",
                "Pattern",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.All),
                false,
                ["R360", "MR3", "MR360"]
            ),
            Bare(MakeLeft270, "Make Left 270", "Pattern", new QueueDimensions(CommandDimension.Lateral, CommandDimension.All), false, ["L270"]),
            Bare(MakeRight270, "Make Right 270", "Pattern", new QueueDimensions(CommandDimension.Lateral, CommandDimension.All), false, ["R270"]),
            Cmd(
                PatternSize,
                "Pattern Size",
                "Pattern",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.All),
                false,
                ["PS", "PATTSIZE"],
                [O(null, [R("multiplier", "e.g. 0.5 / 1.0 / 2.0")], "Set traffic pattern size multiplier")]
            ),
            Cmd(
                MakeLeftSTurns,
                "S-Turns (Initial Left)",
                "Pattern",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.All),
                false,
                ["MLS"],
                [O(null, [], "Make S-turns, initial turn left"), O("Count", [R("count", "number of turns")], "Make N S-turns, initial turn left")]
            ),
            Cmd(
                MakeRightSTurns,
                "S-Turns (Initial Right)",
                "Pattern",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.All),
                false,
                ["MRS"],
                [O(null, [], "Make S-turns, initial turn right"), O("Count", [R("count", "number of turns")], "Make N S-turns, initial turn right")]
            ),
            Cmd(
                OffsetLeftPattern,
                "Offset Pattern Left",
                "Pattern",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.All),
                false,
                ["OFL", "OFFSETL"],
                [
                    O(null, [], "Dogleg left, hold 0.5 NM left of current pattern heading"),
                    O("OffsetNm", [R("offsetNm", "0.1-2.0 NM")], "Dogleg left, hold N NM left of current pattern heading"),
                ]
            ),
            Cmd(
                OffsetRightPattern,
                "Offset Pattern Right",
                "Pattern",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.All),
                false,
                ["OFR", "OFFSETR"],
                [
                    O(null, [], "Dogleg right, hold 0.5 NM right of current pattern heading"),
                    O("OffsetNm", [R("offsetNm", "0.1-2.0 NM")], "Dogleg right, hold N NM right of current pattern heading"),
                ]
            ),
            Bare(
                Plan270,
                "Plan 270 at Next Turn",
                "Pattern",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.All),
                false,
                ["P270", "PLAN270"]
            ),
            Bare(
                CircleAirport,
                "Circle Airport",
                "Pattern",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.All),
                false,
                ["CA", "CIRCLE"]
            ),
        ];

    private static CommandDefinition[] HoldCommands() =>
        [
            Bare(
                HoldPresentPosition360Left,
                "Hold (360 Left)",
                "Hold",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.Lateral),
                false,
                ["HPPL"]
            ),
            Bare(
                HoldPresentPosition360Right,
                "Hold (360 Right)",
                "Hold",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.Lateral),
                false,
                ["HPPR"]
            ),
            Bare(
                HoldPresentPositionHover,
                "Hold Present Position",
                "Hold",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.Lateral),
                false,
                ["HPP"]
            ),
            Cmd(
                HoldAtFixLeft,
                "Hold at Fix (Left)",
                "Hold",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.Lateral),
                false,
                ["HFIXL"],
                [O(null, [R("fix", "fix name")], "Hold at fix with left turns")]
            ),
            Cmd(
                HoldAtFixRight,
                "Hold at Fix (Right)",
                "Hold",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.Lateral),
                false,
                ["HFIXR"],
                [O(null, [R("fix", "fix name")], "Hold at fix with right turns")]
            ),
            Cmd(
                HoldAtFixHover,
                "Hold at Fix",
                "Hold",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.Lateral),
                false,
                ["HFIX"],
                [O(null, [R("fix", "fix name")], "Hold/hover at fix")]
            ),
        ];

    private static CommandDefinition[] HelicopterCommands() =>
        [
            Cmd(
                AirTaxi,
                "Air Taxi",
                "Helicopter",
                new QueueDimensions(CommandDimension.Ground, CommandDimension.Ground),
                false,
                ["ATXI"],
                [
                    O(null, [], "Air taxi to destination"),
                    O(
                        "Destination",
                        [R("destination", "runway[@taxiway], @helipad/gate, or $spot")],
                        "Air taxi to a helipad, gate, taxiway spot, or runway holding position"
                    ),
                ]
            ),
            Cmd(
                Land,
                "Land",
                "Helicopter",
                new QueueDimensions(CommandDimension.Lateral | CommandDimension.Ground, CommandDimension.All),
                false,
                ["LAND"],
                [O(null, [R("helipad", "helipad/gate ID")], "Land at helipad")],
                [Mod("NODEL", null, false)]
            ),
            Cmd(
                ClearedTakeoffPresent,
                "Cleared Takeoff Present Position",
                "Helicopter",
                new QueueDimensions(CommandDimension.Ground, CommandDimension.Ground | CommandDimension.Lateral | CommandDimension.Vertical),
                false,
                ["CTOPP"],
                [
                    O(null, [], "Vertical liftoff to a hover, hold present position at 25 ft AGL"),
                    O("Hover alt", [R("agl", "+0XX AGL")], "Vertical liftoff to a hover at +0XX ft AGL (e.g. +002 = 200 ft)"),
                    O("OC", [L("OC"), Opt("altitude", "alt")], "Fly on course after liftoff"),
                    O("Heading", [R("heading", "0-360"), Opt("altitude", "alt")], "Fly heading after liftoff"),
                    O("LT", [L("LT"), R("heading", "0-360"), Opt("altitude", "alt")], "Turn left to heading after liftoff"),
                    O("RT", [L("RT"), R("heading", "0-360"), Opt("altitude", "alt")], "Turn right to heading after liftoff"),
                    O("DCT", [L("DCT"), R("fix", "fix name"), Opt("altitude", "alt")], "Proceed direct to fix after liftoff"),
                    O("TLDCT", [L("TLDCT"), R("fix", "fix name"), Opt("altitude", "alt")], "Turn left direct to fix after liftoff"),
                    O("TRDCT", [L("TRDCT"), R("fix", "fix name"), Opt("altitude", "alt")], "Turn right direct to fix after liftoff"),
                ]
            ),
        ];

    /// <summary>
    /// <c>PUSH</c> or its forced form <c>PUSHF</c>: the same forms and modifiers; the forced form's usage hints say so.
    /// </summary>
    private static CommandDefinition PushDefinition(CanonicalCommandType type, string name, string alias, string hintPrefix) =>
        Cmd(
            type,
            name,
            "Ground",
            new QueueDimensions(CommandDimension.Ground, CommandDimension.Ground),
            false,
            [alias],
            [
                O(null, [], $"{hintPrefix}Pushback (auto heading)"),
                O("Cardinal", [R("orientation", "<C/>C or FACE C/TAIL C, C∈N/NE/E/SE/S/SW/W/NW")], $"{hintPrefix}Pushback with cardinal facing"),
                O("Onto", [R("taxiway", "taxiway/exit")], $"{hintPrefix}Pushback onto taxiway"),
                O(
                    "Onto+facing",
                    [R("taxiway", "taxiway"), R("facing_taxiway", "taxiway")],
                    $"{hintPrefix}Onto taxiway facing toward another taxiway"
                ),
                O(
                    "Onto+cardinal",
                    [R("taxiway", "taxiway"), R("orientation", "<C/>C or FACE C/TAIL C")],
                    $"{hintPrefix}Onto taxiway with cardinal hint"
                ),
            ],
            [
                Mod("@", "parking", false) with
                {
                    LeadingTokenOnly = true,
                },
                Mod("$", "spot", false) with
                {
                    LeadingTokenOnly = true,
                },
                Mod("#", "node", false) with
                {
                    LeadingTokenOnly = true,
                },
            ]
        );

    /// <summary><c>PUSHM</c> or its forced form <c>PUSHMF</c>: the same forms and modifiers; the forced form's usage hints say so.</summary>
    private static CommandDefinition PushMultiDefinition(CanonicalCommandType type, string name, string alias, string hintPrefix) =>
        Cmd(
            type,
            name,
            "Ground",
            new QueueDimensions(CommandDimension.Ground, CommandDimension.Ground),
            false,
            [alias],
            [
                O(
                    null,
                    [Rep("target", "$spot/@parking/#node")],
                    $"{hintPrefix}Tug move through two or more ramp points (one re-plans a running tow)"
                ),
                O(
                    "Facing",
                    [Rep("target", "$spot/@parking/#node"), R("orientation", "<C/>C or FACE C/TAIL C, C∈N/NE/E/SE/S/SW/W/NW")],
                    $"{hintPrefix}Tug move, left facing a cardinal at the last point"
                ),
            ],
            // Every slot takes a sigil, so — unlike PUSH — none of these is LeadingTokenOnly: autocomplete
            // must offer $/@/# on the second and later targets too.
            [Mod("@", "parking", false), Mod("$", "spot", false), Mod("#", "node", false)]
        );

    private static CommandDefinition[] GroundCommands() =>
        [
            PushDefinition(Pushback, "Pushback", "PUSH", ""),
            PushMultiDefinition(PushbackMulti, "Tug Move", "PUSHM", ""),
            PushDefinition(ForcedPushback, "Forced Pushback", "PUSHF", "Forced: "),
            PushMultiDefinition(ForcedPushbackMulti, "Forced Tug Move", "PUSHMF", "Forced: "),
            Cmd(
                PushbackPast,
                "Push Past",
                "Ground",
                new QueueDimensions(CommandDimension.Ground, CommandDimension.Ground),
                false,
                ["PUSHP"],
                [
                    O(
                        null,
                        [
                            R("taxiway", "taxiway"),
                            R("past", "taxiway, $spot, @gate or #node"),
                            R("orientation", "C, FACE C or TAIL C, C∈N/NE/E/SE/S/SW/W/NW"),
                        ],
                        "Push onto taxiway past X with facing"
                    ),
                ],
                [Mod("@", "parking", false), Mod("$", "spot", false), Mod("#", "node", false)]
            ),
            Cmd(
                Taxi,
                "Taxi",
                "Ground",
                new QueueDimensions(CommandDimension.Ground, CommandDimension.Ground),
                false,
                ["TAXI"],
                [O(null, [Rep("route", "taxiway names")], "Taxi via route")],
                [
                    Mod("RWY", "runway", false) with
                    {
                        StandsAlone = true,
                    },
                    Mod("HS", "taxiway/runway/$spot", true),
                    Mod("CROSS", "runway", true),
                    Mod("NODEL", null, false),
                    Mod("@", "parking", false) with
                    {
                        StandsAlone = true,
                    },
                    Mod("$", "spot", false) with
                    {
                        StandsAlone = true,
                    },
                    Mod("EXP", null, false),
                ]
            ),
            Cmd(
                ReRouteTaxi,
                "Re-route Taxi",
                "Ground",
                new QueueDimensions(CommandDimension.Ground, CommandDimension.Ground),
                false,
                ["RTAXI"],
                [O(null, [Rep("route", "taxiway names")], "Re-route taxi via route, keeping the taxi destination")],
                [
                    Mod("RWY", "runway", false) with
                    {
                        StandsAlone = true,
                    },
                    Mod("HS", "taxiway/runway/$spot", true),
                    Mod("CROSS", "runway", true),
                    Mod("NODEL", null, false),
                    Mod("@", "parking", false) with
                    {
                        StandsAlone = true,
                    },
                    Mod("$", "spot", false) with
                    {
                        StandsAlone = true,
                    },
                    Mod("EXP", null, false),
                ]
            ),
            Cmd(
                TaxiToParking,
                "Taxi to Parking",
                "Ground",
                new QueueDimensions(CommandDimension.Ground, CommandDimension.Ground),
                false,
                ["TTP"],
                [O(null, [Rep("route", "taxiway names")], "Taxi via route to the gate in the flight plan remarks")],
                [
                    Mod("HS", "taxiway/runway/$spot", true),
                    Mod("CROSS", "runway", true),
                    Mod("NODEL", null, false),
                    Mod("$", "spot", false),
                    Mod("EXP", null, false),
                ]
            ),
            Bare(
                HoldPosition,
                "Hold Position",
                "Ground",
                new QueueDimensions(CommandDimension.Ground, CommandDimension.Ground),
                false,
                ["HOLD", "HP"]
            ),
            Cmd(
                Resume,
                "Resume Taxi",
                "Ground",
                new QueueDimensions(CommandDimension.Ground, CommandDimension.Ground),
                false,
                ["RES", "RESUME"],
                [O(null, [], "Resume taxi")],
                [Mod("CROSS", "runway", true), Mod("HS", "taxiway/runway/$spot", true)]
            ),
            Cmd(
                CrossRunway,
                "Cross Runway",
                "Ground",
                new QueueDimensions(CommandDimension.Ground, CommandDimension.Ground),
                false,
                ["CROSS"],
                [O(null, [], "Cross next hold-short"), O(null, [Rep("runway", "runway designator")], "Cross runway(s)")],
                [Mod("HS", "taxiway/runway/$spot", true), Mod("EXP", null, false)]
            ),
            Cmd(
                HoldShort,
                "Hold Short",
                "Ground",
                new QueueDimensions(CommandDimension.Ground, CommandDimension.Ground),
                false,
                ["HS"],
                [O(null, [R("taxiway", "taxiway/runway/$spot")], "Hold short of taxiway, runway, or spot")]
            ),
            Cmd(
                AssignRunway,
                "Assign Runway",
                "Ground",
                new QueueDimensions(CommandDimension.Lateral | CommandDimension.Ground, CommandDimension.Lateral | CommandDimension.Ground),
                false,
                ["RWY"],
                [O(null, [R("runway", "runway number")], "Assign departure/arrival runway")],
                [Mod("TAXI", null, false)]
            ),
            Cmd(
                FollowGround,
                "Follow (Ground)",
                "Ground",
                new QueueDimensions(CommandDimension.Ground, CommandDimension.Ground),
                false,
                ["FOLLOWG", "FOLG"],
                [O(null, [R("callsign", "traffic callsign")], "Follow traffic on ground")]
            ),
            Cmd(
                GiveWay,
                "Give Way",
                "Ground",
                new QueueDimensions(CommandDimension.Ground, CommandDimension.Ground),
                false,
                ["GIVEWAY", "BEHIND", "GW"],
                [O(null, [R("callsign", "traffic callsign")], "Give way to traffic")]
            ),
            Cmd(
                ExitLeft,
                "Exit Left",
                "Ground",
                new QueueDimensions(CommandDimension.Ground, CommandDimension.Ground),
                false,
                ["EL", "EXITL"],
                [O(null, [], "Exit runway to the left"), O("Taxiway", [R("taxiway", "taxiway name")], "Exit runway left onto taxiway")],
                [Mod("NODEL", null, false), Mod("EXP", null, false)]
            ),
            Cmd(
                ExitRight,
                "Exit Right",
                "Ground",
                new QueueDimensions(CommandDimension.Ground, CommandDimension.Ground),
                false,
                ["ER", "EXITR"],
                [O(null, [], "Exit runway to the right"), O("Taxiway", [R("taxiway", "taxiway name")], "Exit runway right onto taxiway")],
                [Mod("NODEL", null, false), Mod("EXP", null, false)]
            ),
            Cmd(
                ExitTaxiway,
                "Exit Taxiway",
                "Ground",
                new QueueDimensions(CommandDimension.Ground, CommandDimension.Ground),
                false,
                ["EXIT"],
                [O(null, [R("taxiway", "taxiway or runway")], "Exit onto taxiway or runway")],
                [Mod("NODEL", null, false), Mod("EXP", null, false)]
            ),
            Cmd(
                TaxiAll,
                "Taxi All",
                "Ground",
                new QueueDimensions(CommandDimension.Ground, CommandDimension.Ground),
                true,
                ["TAXIALL"],
                [O(null, [R("destination", "runway, @parking, or $spot")], "Taxi all parked aircraft to destination (A* pathfinding)")],
                [Mod("@", "parking", false) with { LeadingTokenOnly = true }, Mod("$", "spot", false) with { LeadingTokenOnly = true }]
            ),
            Cmd(
                TaxiAuto,
                "Taxi Auto",
                "Ground",
                new QueueDimensions(CommandDimension.Ground, CommandDimension.Ground),
                false,
                ["TAXIAUTO"],
                [O(null, [R("destination", "runway, @parking, or $spot")], "Auto-route taxi to runway, parking, or spot (A* pathfinding)")],
                [
                    Mod("@", "parking", false) with
                    {
                        LeadingTokenOnly = true,
                    },
                    Mod("$", "spot", false) with
                    {
                        LeadingTokenOnly = true,
                    },
                    Mod("EXP", null, false),
                ]
            ),
            Bare(BreakConflict, "Break Conflict", "Ground", new QueueDimensions(CommandDimension.Ground, CommandDimension.Ground), false, ["BREAK"]),
            Bare(
                ClearRunway,
                "Clear Runway",
                "Ground",
                new QueueDimensions(CommandDimension.Ground, CommandDimension.Ground),
                false,
                ["CLRWY", "CLEARRWY"]
            ),
            Bare(Go, "Begin Takeoff Roll", "Tower", new QueueDimensions(CommandDimension.Ground, CommandDimension.Ground), false, ["GO"]),
        ];

    private static CommandDefinition[] SimControlCommands() =>
        [
            Bare(Delete, "Delete", "Sim Control", new QueueDimensions(CommandDimension.None, CommandDimension.All), false, ["DEL", "X"]) with
            {
                IsReset = true,
            },
            Bare(Assume, "Assume live traffic", "Sim Control", new QueueDimensions(CommandDimension.None, CommandDimension.None), false, ["ASSUME"]),
            Bare(
                Unassume,
                "Return an assumed aircraft to the live feed",
                "Sim Control",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["UNASSUME"]
            ),
            Bare(
                CancelAutoDelete,
                "Cancel Auto-Delete",
                "Sim Control",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["NODEL"]
            ),
            Bare(Pause, "Pause", "Sim Control", new QueueDimensions(CommandDimension.None, CommandDimension.None), true, ["PAUSE", "P"]),
            Bare(
                Unpause,
                "Unpause",
                "Sim Control",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                true,
                ["UNPAUSE", "U", "UN", "UNP", "UP"]
            ),
            Cmd(
                SimRate,
                "Sim Rate",
                "Sim Control",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                true,
                ["SIMRATE"],
                [O(null, [R("rate", "1-8")], "Set simulation speed")]
            ),
            Cmd(
                SetTurnRate,
                "Set Turn Rate",
                "Sim Control",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["TRATE"],
                [O(null, [Opt("rate", "deg/sec, 0.5-45; omit to clear")], "Set aircraft turn rate")]
            ),
            Cmd(
                Wait,
                "Wait (seconds)",
                "Sim Control",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["WAIT", "DELAY"],
                [O(null, [R("seconds", "delay in seconds")], "Wait before next command")]
            ),
            Cmd(
                WaitDistance,
                "Wait (distance)",
                "Sim Control",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["WAITD"],
                [O(null, [R("distance", "nm from fix")], "Wait until distance from fix")]
            ),
            Cmd(
                CanonicalCommandType.Timer,
                "Timer",
                "Sim Control",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["TIMER", "TMR"],
                [
                    O(
                        null,
                        [R("duration", "mm:ss or seconds"), Opt("message", "free text")],
                        "Set a timer; SAYs the message (or \"timer expired\") on expiry"
                    ),
                    O("Cancel", [L("CANCEL"), R("id", "timer id or ALL")], "Cancel a running timer"),
                ]
            ),
            Cmd(
                CanonicalCommandType.Bookmark,
                "Bookmark",
                "Sim Control",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["BM", "BOOKMARK"],
                [
                    O(null, [Opt("name", "free text; omit for unnamed")], "Add a timeline bookmark at the current position"),
                    O("Add", [L("ADD"), Opt("name", "free text, even a reserved word")], "Add a bookmark with a literal name"),
                    O("List", [L("LIST")], "List every bookmark with its id"),
                    O("Rename", [L("REN"), R("id", "bookmark id"), Opt("name", "free text; omit to clear")], "Rename a bookmark"),
                    O("Delete", [L("DEL"), R("id", "bookmark id or ALL")], "Delete a bookmark"),
                    O("Goto", [L("GO"), R("id", "bookmark id")], "Seek the timeline to a bookmark"),
                    O("Next", [L("NEXT")], "Seek to the next bookmark"),
                    O("Prev", [L("PREV")], "Seek to the previous bookmark"),
                ]
            ),
            Cmd(
                CanonicalCommandType.Flag,
                "Flag",
                "Sim Control",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["FLAG"],
                [O(null, [R("note", "free text")], "Bookmark this moment with a note, about the aircraft named before FLAG if any")]
            ),
            Cmd(
                Add,
                "Add Aircraft",
                "Sim Control",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                true,
                ["ADD"],
                [
                    O(
                        null,
                        [
                            R("rules", "IFR/VFR"),
                            R("weight", "S/S+/L/H"),
                            R("engine", "J/T/P/H"),
                            R("-bearing", "from airport"),
                            R("distance", "nm"),
                            R("altitude", "in hundreds"),
                        ],
                        "Add airborne aircraft"
                    ),
                    O(
                        "At fix or FRD",
                        [
                            R("rules", "IFR/VFR"),
                            R("weight", "S/S+/L/H"),
                            R("engine", "J/T/P/H"),
                            R("@fix", "fix or FRD (Copy FRD paste)"),
                            R("altitude", "in hundreds"),
                        ],
                        "Add airborne aircraft at a fix or fix/radial/distance (e.g. @AAAME093002)"
                    ),
                    O(
                        "At parking",
                        [R("rules", "IFR/VFR"), R("weight", "S/S+/L/H"), R("engine", "J/T/P/H"), R("@spot", "parking/helipad name")],
                        "Add aircraft parked at a spot or helipad"
                    ),
                    O(
                        "Lined up on runway",
                        [R("rules", "IFR/VFR"), R("weight", "S/S+/L/H"), R("engine", "J/T/P/H"), R("runway", "e.g. 28R")],
                        "Add aircraft lined up on the runway"
                    ),
                    O(
                        "On final",
                        [R("rules", "IFR/VFR"), R("weight", "S/S+/L/H"), R("engine", "J/T/P/H"), R("runway", "e.g. 28R"), R("distance", "nm out")],
                        "Add aircraft on final for a runway"
                    ),
                    O(
                        "Departure with route",
                        [
                            R("rules", "IFR/VFR"),
                            R("weight", "S/S+/L/H"),
                            R("engine", "J/T/P/H"),
                            R("runway", "e.g. 28R"),
                            R("route", "dot-joined, e.g. NIMI6.OAK.SAU"),
                        ],
                        "Add a departure lined up on the runway with a filed route"
                    ),
                    O(
                        "Arrival on STAR",
                        [
                            R("rules", "IFR"),
                            R("weight", "S/S+/L/H"),
                            R("engine", "J/T/P/H"),
                            R("wpt.star.rwy", "e.g. TBARR.TBARR4.34R"),
                            Opt("altitude", "in hundreds"),
                            Opt("SPspeed", "e.g. SP250"),
                            Opt("LVL", "hold level"),
                            Opt("airport", "ICAO, dflt primary"),
                        ],
                        "Add an IFR arrival established on a STAR (descend via, or level with LVL)"
                    ),
                ]
            ),
            Bare(SpawnNow, "Spawn Now", "Sim Control", new QueueDimensions(CommandDimension.None, CommandDimension.None), false, ["SPAWN"]),
            Cmd(
                SpawnDelay,
                "Set Spawn Delay",
                "Sim Control",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["SPAWNDELAY"],
                [O(null, [R("seconds", "delay in seconds")], "Set deferred spawn delay")]
            ),
            Cmd(
                HoldForRelease,
                "Hold for Release",
                "Sim Control",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                true,
                ["HFR"],
                [O(null, [R("airport", "airport ID")], "Arm hold-for-release for an airport's IFR departures")]
            ),
            Cmd(
                DisarmHoldForRelease,
                "Disarm Hold for Release",
                "Sim Control",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                true,
                ["HFROFF"],
                [
                    O(
                        null,
                        [R("airport", "airport ID"), Opt("minutes", "1-30: release one every N minutes until back on schedule")],
                        "Disarm hold-for-release (releases what is held; later departures keep their spacing)"
                    ),
                ]
            ),
            Cmd(
                ActiveRunways,
                "Active Runways",
                "Sim Control",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                true,
                ["ARWY"],
                [
                    O(
                        null,
                        [Opt("airport", "airport ID (default: primary)"), Rep("runway", "runway end; D/A prefix for departures/arrivals only")],
                        "Replace an airport's active runways"
                    ),
                    O("Show", [R("airport", "airport ID")], "Show an airport's active runways"),
                    O("Clear", [Opt("airport", "airport ID (default: primary)"), L("NONE")], "Clear an airport's active runways"),
                ]
            ),
            Cmd(
                ReleaseDeparture,
                "Release Departure",
                "Sim Control",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                true,
                ["REL", "CTOA"],
                [
                    O(null, [R("target", "airport or callsign")], "Release the next pending departure at a field, or a specific callsign"),
                    O(
                        "Spaced",
                        [R("airport", "airport ID"), R("interval", "minutes between releases")],
                        "Release the whole field's queue, auto-spaced"
                    ),
                ]
            ),
            Cmd(
                Cfr,
                "Call For Release",
                "Sim Control",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["CFR"],
                [
                    O(
                        null,
                        [Opt("time", "HHMM Zulu release time")],
                        "Release the selected departure with a −2/+1 min CFR window; alerts if it departs outside it (no time = immediate release from now)"
                    ),
                    O("Clear", [L("OFF")], "Clear the release window"),
                    O("Check", [L("CHECK")], "Report the release-window status without changing it"),
                ]
            ),
        ];

    private static CommandDefinition[] TrackCommands() =>
        [
            Cmd(
                SetActivePosition,
                "Act As Position",
                "Track Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                true,
                ["AS"],
                [
                    O(null, [R("position", "position ID")], "Set active radar position"),
                    O("Callsign", [R("callsign", "position callsign, or callsign@tcp")], "Set active position by callsign"),
                ]
            ),
            Cmd(
                TrackAircraft,
                "Track",
                "Track Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["TRACK"],
                [O(null, [], "Track aircraft"), O("Position", [R("position", "position ID")], "Track with position")]
            ),
            Bare(DropTrack, "Drop Track", "Track Operations", new QueueDimensions(CommandDimension.None, CommandDimension.None), false, ["DROP"]),
            Cmd(
                Contact,
                "Contact",
                "Track Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["CT", "CONT", "CON", "CONTACT"],
                [
                    O(null, [], "Contact next controller (auto-resolves to handoff target)"),
                    O("Position", [R("position", "TWR/GND/DEP/APP/CTR, MHz, callsign, radio name, TCP")], "Contact specific position"),
                ]
            ),
            Cmd(
                CanonicalCommandType.Monitor,
                "Monitor",
                "Track Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["MON", "MONITOR"],
                [
                    O(null, [], "Monitor next controller, no check-in (auto-resolves to handoff target; ground only)"),
                    O("Position", [R("position", "TWR/GND/DEP/APP/CTR, MHz, callsign, radio name, TCP")], "Monitor specific position (ground only)"),
                ]
            ),
            Bare(
                FrequencyChangeApproved,
                "Frequency Change Approved",
                "Track Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["FCA"]
            ),
            Bare(
                ClearedBravoAirspace,
                "Cleared Bravo Airspace",
                "Track Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["CLBRV", "CBRV", "BRAVO"]
            ),
            Cmd(
                RemainOutsideBravo,
                "Remain Outside Bravo",
                "Track Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["RMOB"],
                [
                    O(null, [], "Remain outside Bravo airspace"),
                    O("Minutes", [R("minutes", "minutes until clearance can be expected, 1 to 60")], "Remain outside, expect clearance in N minutes"),
                ]
            ),
            Cmd(
                AcknowledgePilotContact,
                "Acknowledge Pilot Contact",
                "Track Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["STBY", "STANDBY", "ROGER", "RGR"],
                [O(null, [], "Standby"), O(null, [Opt("reason", "free text")], "Standby, with an optional reason")]
            ),
            Cmd(
                SayAgain,
                "Say Again",
                "Track Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["AGAIN"],
                [
                    O(null, [], "Ask the pilot to repeat its last transmission (solo training)"),
                    O("Callsign", [L("CS")], "Ask the pilot to say again its callsign only (solo training)"),
                ]
            ),
            Cmd(
                SayAgainUnaddressed,
                "Say Again (Unaddressed)",
                "Track Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["AGAINU", "BLOCKED"],
                [
                    O(null, [], "Aircraft calling, say again: the pilot who called last repeats its transmission (solo training)"),
                    O(
                        "Callsign",
                        [L("CS")],
                        "Aircraft calling, say again your call sign: the pilot who called last says its call sign only (solo training)"
                    ),
                ]
            ),
            Cmd(
                SayStandByUnaddressed,
                "Stand By (Unaddressed)",
                "Track Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["STBYU"],
                [
                    O(
                        null,
                        [],
                        "Aircraft calling, stand by: blocked pilots wait 20-30 s to call again, else the pilot who called last waits (solo training)"
                    ),
                ]
            ),
            Cmd(
                InitiateHandoff,
                "Handoff",
                "Track Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["HO"],
                [O(null, [], "Initiate handoff"), O("Position", [R("position", "position ID")], "Initiate handoff to position")]
            ),
            Cmd(
                ForceHandoff,
                "Force Handoff",
                "Track Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["HOF"],
                [O(null, [R("position", "position ID")], "Force handoff to position")]
            ),
            Cmd(
                AcceptHandoff,
                "Accept Handoff",
                "Track Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["ACCEPT", "A"],
                [O(null, [], "Accept handoff"), O("Callsign", [R("callsign", "aircraft callsign")], "Accept specific callsign")]
            ),
            Bare(
                CancelHandoff,
                "Cancel Handoff",
                "Track Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["CANCEL"]
            ),
            Bare(
                AcceptAllHandoffs,
                "Accept All Handoffs",
                "Track Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                true,
                ["ACCEPTALL"]
            ),
            Cmd(
                InitiateHandoffAll,
                "Handoff All",
                "Track Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                true,
                ["HOALL"],
                [O(null, [R("position", "position ID")], "Handoff all tracked aircraft")]
            ),
            Cmd(
                PointOut,
                "Point Out",
                "Track Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["PO"],
                [O(null, [], "Point out to student position"), O("Position", [R("position", "position ID")], "Point out to position")]
            ),
            Bare(Acknowledge, "Acknowledge", "Track Operations", new QueueDimensions(CommandDimension.None, CommandDimension.None), false, ["OK"]),
            Bare(
                RejectPointout,
                "Reject Pointout",
                "Track Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["PORJ"]
            ),
            Bare(
                RetractPointout,
                "Retract Pointout",
                "Track Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["PORT"]
            ),
            Bare(
                ConvertPointout,
                "Convert Pointout To Handoff",
                "Track Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["POHO"]
            ),
            Cmd(
                ForceQuicklook,
                "Force Quicklook",
                "Track Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["FQL"],
                [O(null, [R("tcps", "TCP code(s), space-separated")], "Force quicklook at TCP(s) (STARS **)")]
            ),
            Cmd(
                ForceQuicklookClear,
                "Clear Forced Quicklook",
                "Track Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["FQLCLR"],
                [O(null, [R("tcp", "TCP code")], "Clear a forced quicklook (STARS slew acknowledge)")]
            ),
            Bare(
                AcknowledgeConflictAlert,
                "Acknowledge Conflict Alert",
                "Track Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["CAACK"]
            ),
            Bare(
                InhibitConflictAlert,
                "Inhibit Conflict Alert",
                "Track Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["CAINH", "CAI"]
            ),
            Cmd(
                SuppressConflictAlert,
                "Suppress Conflict Alert Pair",
                "Track Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["CASUP"],
                [O("Callsign", [R("callsign", "other aircraft callsign")], "Toggle conflict-alert suppression between this aircraft and another")]
            ),
            Bare(
                InhibitDuplicateBeacon,
                "Inhibit Duplicate Beacon",
                "Track Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["DBINH"]
            ),
            Cmd(
                PilotReportedAltitude,
                "Pilot Reported Altitude",
                "Data Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["PRA"],
                [O(null, [R("altitude", "altitude in hundreds (0 = clear)")], "Set pilot reported altitude")]
            ),
            Cmd(
                LeaderDirection,
                "Leader Direction",
                "Display Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["LDR"],
                [O(null, [R("direction", "1-9 (5 = default)")], "Set leader line direction")]
            ),
            Cmd(
                JRing,
                "J-Ring",
                "Display Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["JRING"],
                [O(null, [], "Clear J-Ring"), O(null, [R("radius", "radius")], "Set J-Ring")]
            ),
            Cmd(
                Cone,
                "Cone",
                "Display Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["CONE"],
                [O(null, [], "Clear cone"), O(null, [R("radius", "radius")], "Set cone")]
            ),
            Cmd(
                GhostTrack,
                "Ghost Track",
                "Track Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                true,
                ["GHOST"],
                [
                    O(
                        null,
                        [R("callsign", "aircraft callsign"), R("runway", "runway designator")],
                        "Create ghost track off runway (scenario airport)"
                    ),
                    O(
                        "Airport",
                        [R("callsign", "aircraft callsign"), R("airport", "airport ICAO"), R("runway", "runway designator")],
                        "Create ghost track off runway at airport"
                    ),
                    O(
                        "Position",
                        [R("callsign", "aircraft callsign"), R("lat", "latitude"), R("lon", "longitude")],
                        "Create ghost track at exact position"
                    ),
                ]
            ),
            Cmd(
                RepositionToLocation,
                "Reposition Datablock To Location",
                "Track Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                true,
                ["RPOSLOC"],
                [
                    O(
                        null,
                        [R("callsign", "aircraft callsign"), R("lat", "latitude"), R("lon", "longitude")],
                        "Park datablock at a location (STARS TRK RPOS)"
                    ),
                ]
            ),
            Cmd(
                RepositionMove,
                "Reposition Datablock To Track",
                "Track Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                true,
                ["RPOSMOVE"],
                [O(null, [R("from", "source callsign"), R("to", "target callsign")], "Move datablock onto another track (STARS TRK RPOS)")]
            ),
        ];

    private static CommandDefinition[] DataCommands() =>
        [
            Cmd(
                Annotate,
                "Annotate Strip Box",
                "Strip Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["ANNOTATE", "AN", "BOX"],
                [O(null, [R("box", "1-9"), R("text", "annotation text")], "Write text in strip annotation box")]
            ),
            Cmd(
                StripMove,
                "Move Strip to Bay",
                "Strip Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["STRIP"],
                [
                    O(null, [R("dest", "facility/bay")], "Move flight strip to top of bay's first rack"),
                    O(null, [R("dest", "facility/bay/rack")], "Move flight strip to first-available slot in rack"),
                    O(null, [R("dest", "facility/bay/rack/index")], "Move flight strip to specific 1-based position"),
                ]
            ),
            Cmd(
                StripScan,
                "Scan Strip to External Bay",
                "Strip Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["SCAN"],
                [
                    O(null, [R("dest", "facility/external-bay")], "Copy flight strip to external bay's first rack (originator keeps its strip)"),
                    O(null, [R("dest", "facility/external-bay/rack")], "Copy flight strip to first-available slot in external-bay's rack"),
                    O(null, [R("dest", "facility/external-bay/rack/index")], "Copy flight strip to specific 1-based position in external bay"),
                ]
            ),
            Cmd(
                StripDelete,
                "Delete Flight Strip",
                "Strip Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["STRIPD"],
                [O(null, [], "Delete the aircraft's flight strip")]
            ),
            Cmd(
                StripOffset,
                "Toggle Strip Offset",
                "Strip Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["STRIPO"],
                [O(null, [], "Toggle offset on the aircraft's flight strip")]
            ),
            Cmd(
                HalfStripMove,
                "Move Half-Strip",
                "Strip Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["HSM", "HALFSTRIPMOVE"],
                [
                    O("Aircraft-scoped", [R("dest", "facility/dest-bay[/rack[/index]]")], "Move half-strip matching callsign to destination"),
                    O(
                        "Global key",
                        [R("key", "first line of half-strip"), R("dest", "facility/dest-bay[/rack[/index]]")],
                        "Move half-strip by key to destination"
                    ),
                    O(
                        "Explicit source",
                        [R("src", "facility/src-bay[/rack]"), R("key", "first line"), R("dest", "facility/dest-bay[/rack[/index]]")],
                        "Move with source bay disambiguation"
                    ),
                ]
            ),
            Cmd(
                HalfStripOffset,
                "Toggle Half-Strip Offset",
                "Strip Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["HSO", "HALFSTRIPOFFSET"],
                [
                    O("Aircraft-scoped", [], "Toggle offset on half-strip whose first line is the callsign"),
                    O("Global", [R("key", "first line of half-strip")], "Toggle offset on half-strip by key"),
                    O("Explicit bay", [R("bay", "facility/bay[/rack]"), R("key", "first line")], "Toggle with bay disambiguation"),
                ]
            ),
            Cmd(
                HalfStripSlide,
                "Slide Half-Strip Left/Right",
                "Strip Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["HSS", "HALFSTRIPSLIDE"],
                [
                    O("Aircraft-scoped", [], "Slide half-strip whose first line is the callsign (toggles left/right)"),
                    O("Global", [R("key", "first line of half-strip")], "Slide half-strip by key"),
                    O("Explicit bay", [R("bay", "facility/bay[/rack]"), R("key", "first line")], "Slide with bay disambiguation"),
                ]
            ),
            Cmd(
                SeparatorCreate,
                "Create Separator",
                "Strip Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["SEP", "SEPARATOR"],
                [
                    O(null, [R("style", "H|W|R|G"), R("dest", "facility/bay")], "Create separator at bay's first rack, top"),
                    O(null, [R("style", "H|W|R|G"), R("dest", "facility/bay/rack")], "Create separator at top of rack"),
                    O(
                        null,
                        [R("style", "H|W|R|G"), R("dest", "facility/bay/rack/index"), R("label", "optional label")],
                        "Create separator at 1-based slot with optional label"
                    ),
                ]
            ),
            Cmd(
                SeparatorDelete,
                "Delete Separator",
                "Strip Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["SEPD", "SEPARATORDEL"],
                [
                    O("By label", [R("dest", "facility/bay/rack"), R("label", "separator label")], "Delete separator by label (preferred)"),
                    O("By position", [R("dest", "facility/bay/rack"), R("index", "1-based slot")], "Delete separator at position (fallback)"),
                ]
            ),
            Cmd(
                SeparatorEdit,
                "Edit Separator Label",
                "Strip Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["SEPE"],
                [
                    O(
                        "By position",
                        [R("dest", "facility/bay/rack/index"), R("label", "new label text")],
                        "Atomic separator label edit at the given slot"
                    ),
                    O(
                        "By id",
                        [R("stripId", "separator id"), R("label", "new label text")],
                        "Atomic separator label edit by strip id (powers inline edit)"
                    ),
                ]
            ),
            Cmd(
                SeparatorMove,
                "Move Separator",
                "Strip Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["SEPM"],
                [
                    O(
                        null,
                        [R("stripId", "separator id"), R("dest", "facility/bay/rack/index")],
                        "Relocate a separator to a new rack slot (preserves label and style)"
                    ),
                ]
            ),
            Cmd(
                RackSort,
                "Auto-Sort Rack",
                "Strip Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["RACKSORT"],
                [
                    O(
                        null,
                        [R("dest", "facility/bay/rack"), R("state", "ON or OFF")],
                        "Keep the rack sorted by callsign, tails above airlines, or stop sorting it"
                    ),
                ]
            ),
            // ── vTDLS ─────────────────────────────────────────────
            Cmd(
                TdlsQueue,
                "Queue PDC for Aircraft",
                "vTDLS",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["TDLSQ"],
                [O(null, [], "Queue a Pending PDC for the aircraft's filed departure facility (auto-gen also emits this internally)")]
            ),
            Cmd(
                TdlsOpsConfig,
                "Set ops config",
                "vTDLS",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["TDLSOPS"],
                [
                    O(
                        null,
                        [R("facility", "TDLS facility id"), R("config", "ops config name or id")],
                        "Select a facility's active operational configuration"
                    ),
                ]
            ),
            Cmd(
                TdlsSend,
                "Send PDC",
                "vTDLS",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["TDLSS"],
                [
                    O(
                        null,
                        [R("fields", "Expect|Sid|Transition|Climbout|Climbvia|InitialAlt|ContactInfo|DepFreq|LocalInfo")],
                        "Send the queued PDC with nine '|'-separated fields (empty between separators = null)"
                    ),
                ]
            ),
            Cmd(
                TdlsWilco,
                "Force PDC Wilco",
                "vTDLS",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["TDLSW"],
                [O(null, [], "Manually mark the Sent PDC as WILCO'd (normally auto-fired)")]
            ),
            Cmd(
                TdlsDump,
                "Dump PDC",
                "vTDLS",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["TDLSDUMP", "TDLSD"],
                [O(null, [], "Remove the PDC from TDLS — clearance must now be given by voice. Terminal: cannot be re-added this session.")]
            ),
            Cmd(
                BlankCreate,
                "Create Blank Strip",
                "Strip Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["BLANK", "BLANKSTRIP"],
                [
                    O(null, [], "Create blank in the printer queue"),
                    O(null, [R("dest", "facility/bay")], "Create blank at bay's first rack, top"),
                    O(null, [R("dest", "facility/bay/rack")], "Create blank at top of rack"),
                    O(null, [R("dest", "facility/bay/rack/index")], "Create blank at 1-based slot"),
                ]
            ),
            Cmd(
                BlankDelete,
                "Delete Blank Strip",
                "Strip Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["BLANKD", "BLANKSTRIPDEL"],
                [
                    O(null, [R("dest", "facility/bay")], "Delete any one blank from the bay (blanks are fungible)"),
                    O(null, [R("dest", "facility/bay/rack")], "Delete any one blank from the specific rack"),
                ]
            ),
            Cmd(
                BlankMove,
                "Move Blank Strip",
                "Strip Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["BLANKM"],
                [
                    O(null, [R("stripId", "blank strip id"), R("dest", "facility/bay")], "Move a blank to the top of the bay's first rack"),
                    O(null, [R("stripId", "blank strip id"), R("dest", "facility/bay/rack")], "Move a blank to the top of a rack"),
                    O(
                        null,
                        [R("stripId", "blank strip id"), R("dest", "facility/bay/rack/index")],
                        "Move a blank to a 1-based slot (preserves text and ink)"
                    ),
                ]
            ),
            Cmd(
                HalfStripCreate,
                "Create Half-Strip",
                "Strip Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["HSC", "HALFSTRIPCREATE"],
                [
                    O(
                        null,
                        [R("bay", "facility/bay[/rack]"), R("lines", @"line1\line2\... (up to 6)")],
                        "Create half-strip in bay (callsign becomes line 1 if aircraft selected)"
                    ),
                ]
            ),
            Cmd(
                HalfStripAmend,
                "Amend Half-Strip",
                "Strip Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["HSA", "HALFSTRIPAMEND"],
                [
                    O("Auto-search", [R("body", @"key\new1\new2\...")], "Amend half-strip by first-line key (auto-search across bays)"),
                    O("Explicit bay", [R("bay", "facility/bay[/rack]"), R("body", @"key\new1\new2\...")], "Amend with explicit bay disambiguation"),
                    O("Aircraft-scoped", [], "With aircraft selected: lookup by callsign, replace lines 2-6"),
                    O(
                        "Strip id",
                        [R("stripId", "HSTRIP_… id"), R("lines", @"line1\line2\... (up to 6, empty cells preserved)")],
                        "Replace every line of the half-strip with this id (what the strips UI and CRC translator emit)"
                    ),
                ]
            ),
            Cmd(
                HalfStripDelete,
                "Delete Half-Strip",
                "Strip Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["HSD", "HALFSTRIPDEL"],
                [
                    O("Auto-search", [R("key", "first line of half-strip")], "Delete half-strip by first-line key (auto-search across bays)"),
                    O(
                        "Explicit bay",
                        [R("bay", "facility/bay[/rack]"), R("key", "first line of half-strip")],
                        "Delete with explicit bay disambiguation"
                    ),
                    O("Aircraft-scoped", [], "With aircraft selected: delete half-strip whose first line is the callsign"),
                ]
            ),
            Cmd(
                Scratchpad1,
                "Scratchpad 1",
                "Data Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["SP1", "SP", "SCRATCHPAD"],
                [O(null, [], "Clear scratchpad 1"), O(null, [R("text", "up to 3 chars (4 if facility allows)")], "Set scratchpad 1")]
            ),
            Cmd(
                Scratchpad2,
                "Scratchpad 2",
                "Data Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["SP2"],
                [O(null, [], "Clear scratchpad 2"), O(null, [R("text", "up to 3 chars (4 if facility allows)")], "Set scratchpad 2")]
            ),
            Cmd(
                Note,
                "Note",
                "Data Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["NOTE"],
                [O(null, [], "Clear note"), O(null, [R("text", $"freetext note, max {AircraftState.MaxNoteLength} chars")], "Set instructor note")]
            ),
            Cmd(
                TemporaryAltitude,
                "Temporary Altitude",
                "Data Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["TEMPALT", "TA", "TEMP", "QQ"],
                [O(null, [R("altitude", "altitude in hundreds")], "Set temporary altitude")]
            ),
            Cmd(
                Cruise,
                "Cruise Altitude",
                "Data Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["CRUISE", "QZ"],
                [O(null, [R("altitude", "altitude in hundreds")], "Set cruise altitude")]
            ),
            Bare(
                OnHandoff,
                "On Handoff",
                "Track Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["ONHO", "ONH"]
            ),
            Bare(
                OnHoldShort,
                "On Hold-Short",
                "Track Operations",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["ONHS"]
            ),
            Bare(OnTheGo, "On the Go", "Track Operations", new QueueDimensions(CommandDimension.None, CommandDimension.None), false, ["OTG"]),
            Cmd(
                AsdexScratchpad1,
                "ASDE-X Scratchpad 1",
                "ASDE-X",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["ASDXSP1"],
                [O(null, [], "Clear ASDE-X scratchpad 1"), O(null, [R("text", "display text")], "Set ASDE-X scratchpad 1")]
            ),
            Cmd(
                AsdexScratchpad2,
                "ASDE-X Scratchpad 2",
                "ASDE-X",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["ASDXSP2"],
                [O(null, [], "Clear ASDE-X scratchpad 2"), O(null, [R("text", "display text")], "Set ASDE-X scratchpad 2")]
            ),
            Cmd(
                AsdexCallsign,
                "ASDE-X Callsign Override",
                "ASDE-X",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["ASDXCS"],
                [O(null, [], "Clear ASDE-X callsign override"), O(null, [R("text", "display callsign")], "Override ASDE-X callsign")]
            ),
            Cmd(
                AsdexBeaconCode,
                "ASDE-X Beacon Code Override",
                "ASDE-X",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["ASDXBCN"],
                [O(null, [], "Clear ASDE-X beacon override"), O(null, [R("code", "beacon code")], "Override ASDE-X beacon code")]
            ),
            Cmd(
                AsdexCategory,
                "ASDE-X Category Override",
                "ASDE-X",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["ASDXCAT"],
                [O(null, [], "Clear ASDE-X category override"), O(null, [R("cat", "wake category")], "Override ASDE-X category")]
            ),
            Cmd(
                AsdexAircraftType,
                "ASDE-X Aircraft Type Override",
                "ASDE-X",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["ASDXTYPE"],
                [O(null, [], "Clear ASDE-X type override"), O(null, [R("type", "aircraft type")], "Override ASDE-X aircraft type")]
            ),
            Cmd(
                AsdexFix,
                "ASDE-X Fix Override",
                "ASDE-X",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["ASDXFIX"],
                [O(null, [], "Clear ASDE-X fix override"), O(null, [R("fix", "fix identifier")], "Override ASDE-X fix")]
            ),
            Bare(
                AsdexTagTarget,
                "ASDE-X Tag Target (untermination)",
                "ASDE-X",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["ASDXTAG"]
            ),
            Bare(
                AsdexTerminate,
                "ASDE-X Terminate Track",
                "ASDE-X",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["ASDXTERM"]
            ),
            Bare(
                AsdexSuspend,
                "ASDE-X Suspend Track",
                "ASDE-X",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["ASDXSUSP"]
            ),
            Bare(
                AsdexUnsuspend,
                "ASDE-X Unsuspend Track",
                "ASDE-X",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["ASDXUSUS"]
            ),
            Bare(
                AsdexInhibitAlerts,
                "ASDE-X Inhibit Alerts",
                "ASDE-X",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["ASDXINHIB"]
            ),
            Bare(
                AsdexEnableAllAlerts,
                "ASDE-X Enable All Alerts",
                "ASDE-X",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                true,
                ["ASDXALERTS"]
            ),
        ];

    private static CommandDefinition[] CoordinationCommands() =>
        [
            Cmd(
                CoordinationRelease,
                "Release (Rundown)",
                "Coordination",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["RD"],
                [O(null, [], "Release on default channel"), O("Channel", [R("channel", "coordination channel")], "Release on specific channel")]
            ),
            Cmd(
                CoordinationHold,
                "Hold Release",
                "Coordination",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["RDH"],
                [
                    O(null, [], "Hold release on default channel"),
                    O("Channel", [R("channel", "coordination channel")], "Hold release on specific channel"),
                ]
            ),
            Cmd(
                CoordinationRecall,
                "Recall Release",
                "Coordination",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["RDR"],
                [
                    O(null, [], "Recall release on default channel"),
                    O("Channel", [R("channel", "coordination channel")], "Recall release on specific channel"),
                ]
            ),
            Cmd(
                CoordinationAcknowledge,
                "Acknowledge Release",
                "Coordination",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["RDACK"],
                [
                    O(null, [], "Acknowledge release on default channel"),
                    O("Channel", [R("channel", "coordination channel")], "Acknowledge release on specific channel"),
                ]
            ),
            Cmd(
                CoordinationAutoAck,
                "Toggle Auto-Ack",
                "Coordination",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                true,
                ["RDAUTO"],
                [
                    O(null, [R("channel", "coordination channel")], "Toggle auto-acknowledge for channel"),
                    O("Explicit", [R("channel", "coordination channel"), R("state", "ON or OFF")], "Set auto-acknowledge for channel"),
                ]
            ),
            Cmd(
                CoordinationDelete,
                "Delete Release",
                "Coordination",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["RDDEL"],
                [
                    O(null, [], "Delete coordination message on default channel"),
                    O("Channel", [R("channel", "coordination channel")], "Delete coordination message on specific channel"),
                ]
            ),
            Cmd(
                CoordinationReorder,
                "Reorder Release",
                "Coordination",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["RDPOS"],
                [
                    O(null, [R("line", "line number")], "Move coordination message to line"),
                    O("Channel", [R("channel", "coordination channel"), R("line", "line number")], "Move on specific channel"),
                ]
            ),
            Cmd(
                CoordinationModify,
                "Modify Release Text",
                "Coordination",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["RDTXT"],
                [
                    O(null, [R("text", "message text")], "Set held coordination message text"),
                    O("Channel", [R("/channel", "coordination channel, slash-prefixed"), R("text", "message text")], "Set text on specific channel"),
                ]
            ),
        ];

    private static CommandDefinition[] BroadcastCommands() =>
        [
            Cmd(
                Say,
                "Say",
                "Broadcast",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["SAY", "SAYF"],
                [O(null, [R("message", "free text")], "Broadcast pilot message")]
            ),
            Bare(SaySpeed, "Say Speed", "Broadcast", new QueueDimensions(CommandDimension.None, CommandDimension.None), false, ["SSPD"]),
            Bare(SayMach, "Say Mach", "Broadcast", new QueueDimensions(CommandDimension.None, CommandDimension.None), false, ["SMACH"]),
            Bare(
                SayExpectedApproach,
                "Say Expected Approach",
                "Broadcast",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["SEAPP"]
            ),
            Bare(
                SayAltitude,
                "Say Altitude",
                "Broadcast",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["SALT", "VALT"]
            ),
            Bare(SayHeading, "Say Heading", "Broadcast", new QueueDimensions(CommandDimension.None, CommandDimension.None), false, ["SHDG"]),
            Bare(SayPosition, "Say Position", "Broadcast", new QueueDimensions(CommandDimension.None, CommandDimension.None), false, ["SPOS"]),
            Cmd(
                Report,
                "Report",
                "Approach",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["REPORT"],
                [
                    O("Pattern leg", [R("leg", "base/final/crosswind/downwind")], "Report turning the leg (each circuit)"),
                    O("Midfield downwind", [L("MIDFIELD")], "Report midfield downwind (each circuit)"),
                    O("N-mile final", [R("miles", "distance NM"), L("FINAL")], "Report n-mile final"),
                    O("At fix", [R("fix", "fix name")], "Report passing the fix"),
                    O("Reaching altitude", [L("REACHING"), R("altitude", "altitude")], "Report reaching the altitude"),
                    O("Leaving altitude", [L("LEAVING"), R("altitude", "altitude")], "Report leaving the altitude"),
                    O("Cancel", [R("off", "OFF [leg]")], "Stop a standing report (OFF [leg|MIDFIELD]; bare OFF cancels all)"),
                ]
            ),
        ];

    private static CommandDefinition[] ApproachCommands() =>
        [
            Cmd(
                ExpectApproach,
                "Expect Approach",
                "Approach",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["EAPP", "EXPECT"],
                [O(null, [R("approach", "approach ID")], "Advise expected approach")]
            ),
            Cmd(
                ClearedApproach,
                "Cleared Approach",
                "Approach",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.All),
                false,
                ["CAPP", "CTL"],
                [O(null, [], "Auto-resolve approach"), O("Approach", [R("approach", "approach ID")], "Clear for approach")]
            ),
            Cmd(
                JoinApproach,
                "Join Approach",
                "Approach",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.All),
                false,
                ["JAPP"],
                [O(null, [R("approach", "approach ID")], "Join approach course")]
            ),
            Cmd(
                ClearedApproachStraightIn,
                "Cleared Straight-In",
                "Approach",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.All),
                false,
                ["CAPPSI"],
                [O(null, [R("approach", "approach ID")], "Clear for straight-in approach")]
            ),
            Cmd(
                JoinApproachStraightIn,
                "Join Straight-In",
                "Approach",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.All),
                false,
                ["JAPPSI"],
                [O(null, [R("approach", "approach ID")], "Join straight-in approach")]
            ),
            Cmd(
                ClearedApproachForce,
                "Cleared Approach (Force)",
                "Approach",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.All),
                false,
                ["CAPPF"],
                [O(null, [R("approach", "approach ID")], "Clear for approach (force)")]
            ),
            Cmd(
                JoinApproachForce,
                "Join Approach (Force)",
                "Approach",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.All),
                false,
                ["JAPPF"],
                [O(null, [R("approach", "approach ID")], "Join approach (force)")]
            ),
            Cmd(
                JoinFinalApproachCourse,
                "Join Final Approach Course",
                "Approach",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.All),
                false,
                ["JFAC", "JLOC", "JF"],
                [O(null, [], "Auto-resolve approach"), O("Approach", [R("approach", "approach ID")], "Join final approach course")]
            ),
            Cmd(
                JoinStar,
                "Join STAR",
                "Approach",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.Lateral),
                false,
                ["JARR", "ARR", "STAR", "JSTAR"],
                [O(null, [R("STAR", "STAR name"), R("entry_fix", "entry fix")], "Join STAR at entry fix")]
            ),
            Cmd(
                JoinAirway,
                "Join Airway",
                "Approach",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.Lateral),
                false,
                ["JAWY"],
                [O(null, [R("airway", "airway ID")], "Intercept and join airway")]
            ),
            Cmd(
                ClearedIntoMilitaryRoute,
                "Cleared Into Military Route",
                "Navigation",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.Lateral),
                false,
                ["CMTR", "CIR"],
                [
                    O(null, [R("route", "military route ID")], "Cleared into route, maintain published route altitudes"),
                    O(
                        "Altitude",
                        [R("route", "military route ID"), R("altitude", "altitude")],
                        "Cleared into route, maintain altitude (prefix B for at or below)"
                    ),
                ]
            ),
            Cmd(
                MaintainMilitaryRouteAltitudes,
                "Maintain Military Route Altitudes",
                "Navigation",
                new QueueDimensions(CommandDimension.Vertical, CommandDimension.Vertical),
                false,
                ["MTRA", "MRA"],
                [O(null, [], "Revert to the route's published altitude blocks")]
            ),
            Cmd(
                ClearedOutOfMilitaryRoute,
                "Cleared Out Of Military Route",
                "Navigation",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.Lateral),
                false,
                ["XMTR", "EMTR"],
                [
                    O(null, [R("destination", "clearance limit")], "Cleared out of route to a clearance limit"),
                    O(
                        "Altitude",
                        [R("destination", "clearance limit"), R("altitude", "altitude")],
                        "Cleared out of route to a clearance limit, maintain altitude"
                    ),
                    O("Route", [R("destination", "clearance limit"), R("route", "route of flight")], "Cleared out of route via a route of flight"),
                ]
            ),
            Cmd(
                SayExitFixEstimate,
                "Say Exit Fix Estimate",
                "Broadcast",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["SAYEXIT", "SAYXF"],
                [O(null, [], "Verify exit fix estimate and requested altitude after exit")]
            ),
            Cmd(
                ClearedToConductRefueling,
                "Cleared To Conduct Refueling",
                "Navigation",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.Lateral),
                false,
                ["CAR", "CREF"],
                [
                    O(null, [R("track", "aerial refueling track")], "Cleared to conduct refueling along the track at its published block"),
                    O(
                        "Block",
                        [R("track", "aerial refueling track"), R("floor", "altitude"), R("ceiling", "altitude")],
                        "Cleared to conduct refueling, maintain block floor through ceiling"
                    ),
                ]
            ),
            Cmd(
                JoinRadialOutbound,
                "Join Radial Outbound",
                "Approach",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.Lateral),
                false,
                ["JRADO", "JRAD"],
                [O(null, [R("radial", "FIX + 3-digit radial, one token (SJC150)")], "Join radial outbound")]
            ),
            Cmd(
                JoinRadialInbound,
                "Join Radial Inbound",
                "Approach",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.Lateral),
                false,
                ["JRADI", "JICRS"],
                [O(null, [R("radial", "FIX + 3-digit radial, one token (SJC150)")], "Join radial inbound")]
            ),
            Cmd(
                HoldingPattern,
                "Holding Pattern",
                "Approach",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.Lateral),
                false,
                ["HOLDP"],
                [
                    O(
                        "Standard legs",
                        [
                            R("fix", "hold fix"),
                            R("inbound", "inbound heading"),
                            R("turn", "L/R turn direction"),
                            Opt("EFC", "EFC HHMM or EFC +minutes"),
                        ],
                        "Enter holding pattern with the altitude-standard leg"
                    ),
                    O(
                        "Leg given",
                        [
                            R("fix", "hold fix"),
                            R("inbound", "inbound heading"),
                            R("leg", "leg length min"),
                            R("turn", "L/R turn direction"),
                            Opt("EFC", "EFC HHMM or EFC +minutes"),
                        ],
                        "Enter holding pattern with an explicit leg length"
                    ),
                ]
            ),
            Cmd(
                PositionTurnAltitudeClearance,
                "PTAC",
                "Approach",
                new QueueDimensions(CommandDimension.Lateral | CommandDimension.Vertical, CommandDimension.All),
                false,
                ["PTAC"],
                [
                    O(null, [], "Present heading, present altitude, auto approach"),
                    O(
                        null,
                        [R("heading", "1-360 (L or R prefix forces the turn: L240) or PH"), R("altitude", "hundreds or PA")],
                        "Heading + altitude, auto approach"
                    ),
                    O(
                        null,
                        [
                            R("heading", "1-360 (L or R prefix forces the turn: L240) or PH"),
                            R("altitude", "hundreds or PA"),
                            R("approach", "approach ID"),
                        ],
                        "Position turn altitude clearance"
                    ),
                ]
            ),
            Cmd(
                PositionTurnAltitudeClearanceForce,
                "PTAC (Force)",
                "Approach",
                new QueueDimensions(CommandDimension.Lateral | CommandDimension.Vertical, CommandDimension.All),
                false,
                ["PTACF"],
                [
                    O(null, [], "Forced: present heading, present altitude, auto approach"),
                    O(
                        null,
                        [R("heading", "1-360 (L or R prefix forces the turn: L240) or PH"), R("altitude", "hundreds or PA")],
                        "Forced heading + altitude, auto approach"
                    ),
                    O(
                        null,
                        [
                            R("heading", "1-360 (L or R prefix forces the turn: L240) or PH"),
                            R("altitude", "hundreds or PA"),
                            R("approach", "approach ID"),
                        ],
                        "Forced position turn altitude clearance (bypasses 30\u00b0 intercept gate)"
                    ),
                ]
            ),
            Cmd(
                ClimbVia,
                "Climb Via",
                "Approach",
                new QueueDimensions(CommandDimension.Lateral | CommandDimension.Vertical, CommandDimension.Lateral | CommandDimension.Vertical),
                false,
                ["CVIA"],
                [
                    O(null, [], "Resume SID altitude constraints"),
                    O("Altitude", [R("altitude", "altitude in hundreds")], "Climb via except maintain altitude"),
                ]
            ),
            Cmd(
                DescendVia,
                "Descend Via",
                "Approach",
                new QueueDimensions(CommandDimension.Lateral | CommandDimension.Vertical, CommandDimension.Lateral | CommandDimension.Vertical),
                false,
                ["DVIA"],
                [
                    O(null, [], "Resume STAR altitude constraints"),
                    O("Altitude", [R("altitude", "altitude in hundreds")], "Descend via except maintain altitude"),
                ]
            ),
            Cmd(
                DescendViaExceptSpeed,
                "Descend Via Except Speed",
                "Approach",
                new QueueDimensions(CommandDimension.Lateral | CommandDimension.Vertical | CommandDimension.Speed, CommandDimension.AllAirborne),
                false,
                ["DVXM"],
                [
                    O("Speed until fix", [R("speed", "knots IAS"), R("fix", "fix name")], "Descend via STAR, except maintain speed until fix"),
                    O("Speed", [R("speed", "knots IAS")], "Descend via STAR, except maintain speed until ATC changes it"),
                    O(
                        "Mach until fix",
                        [R("mach", "M.XX mach number, at or above FL240"), R("fix", "fix name")],
                        "Descend via STAR, except maintain Mach until fix"
                    ),
                    O("Mach", [R("mach", "M.XX mach number, at or above FL240")], "Descend via STAR, except maintain Mach until ATC changes it"),
                ]
            ),
            Cmd(
                CrossFix,
                "Cross Fix",
                "Approach",
                new QueueDimensions(CommandDimension.None, CommandDimension.Vertical | CommandDimension.Speed),
                false,
                ["CFIX", "CF"],
                [O(null, [R("fix", "fix name"), R("constraint", "A/B + altitude")], "Cross fix at altitude constraint")]
            ),
            Cmd(
                DepartFix,
                "Depart Fix",
                "Approach",
                new QueueDimensions(CommandDimension.Lateral | CommandDimension.Vertical, CommandDimension.Lateral | CommandDimension.Vertical),
                false,
                ["DEPART", "DEP", "D"],
                [O(null, [R("fix", "fix name"), R("heading", "0-360")], "Depart fix on heading")]
            ),
            Cmd(
                ListApproaches,
                "List Approaches",
                "Approach",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                true,
                ["APPS"],
                [O(null, [], "List approaches for primary airport"), O("Airport", [R("airport", "airport ID")], "List approaches for airport")]
            ),
            Cmd(
                ClearedVisualApproach,
                "Cleared Visual Approach",
                "Approach",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.All),
                false,
                ["CVA", "VISUAL"],
                [
                    O(null, [], "Cleared visual approach to the destination (untowered; the pilot picks the runway)"),
                    O("Airport", [R("airport", "airport ID")], "Cleared visual approach to the airport (untowered; the pilot picks the runway)"),
                    O(
                        "Runway",
                        [R("runway", "runway designator"), Opt("airport", "airport ID"), FloorToken()],
                        "Clear for visual approach to runway"
                    ),
                ]
            ),
            Cmd(
                ClearedVisualApproachForce,
                "Cleared Visual Approach (Force)",
                "Approach",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.All),
                false,
                ["CVAF", "VISUALF"],
                [
                    O(null, [], "Cleared visual approach to the destination without RFIS/RTIS first (untowered; RPO-only)"),
                    O(
                        "Airport",
                        [R("airport", "airport ID")],
                        "Cleared visual approach to the airport without RFIS/RTIS first (untowered; RPO-only)"
                    ),
                    O(
                        "Runway",
                        [R("runway", "runway designator"), Opt("airport", "airport ID"), FloorToken()],
                        "Clear for visual approach without RFIS/RTIS first (RPO-only)"
                    ),
                ]
            ),
            Cmd(
                Follow,
                "Follow Traffic",
                "Approach",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.Lateral),
                false,
                ["FOLLOW", "FOL"],
                [O(null, [], "Follow last-reported traffic in sight"), O("Target", [R("callsign", "traffic callsign")], "Follow specific traffic")]
            ),
            Cmd(
                FollowForce,
                "Follow Traffic (Force)",
                "Approach",
                new QueueDimensions(CommandDimension.Lateral, CommandDimension.Lateral),
                false,
                ["FOLLOWF", "FOLF"],
                [
                    O(null, [], "Follow last-reported traffic without RTIS first (RPO-only)"),
                    O("Target", [R("callsign", "traffic callsign")], "Follow specific traffic without RTIS first (RPO-only)"),
                ]
            ),
            Cmd(
                ReportFieldInSight,
                "Report Field In Sight",
                "Approach",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                true,
                ["RFIS"],
                [
                    O(null, [], "RPO shorthand: report field in sight"),
                    O("Descriptive", [R("clock", "1-12"), R("miles", "NM")], "Issue field advisory"),
                ]
            ),
            Bare(
                ReportFieldInSightForced,
                "Report Field In Sight (Forced)",
                "Approach",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                true,
                ["RFISF"]
            ),
            Cmd(
                ReportTrafficInSight,
                "Report Traffic In Sight",
                "Approach",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                true,
                ["RTIS"],
                [
                    O(null, [], "RPO shorthand: report traffic in sight"),
                    O("Target", [R("callsign", "traffic callsign")], "RPO shorthand: report specific traffic in sight"),
                    O(
                        "Descriptive",
                        [
                            R("clock", "1-12"),
                            R("miles", "NM"),
                            R("direction", "N/NE/E/SE/S/SW/W/NW"),
                            R("type", "aircraft type"),
                            Opt("altitude", "altitude (optional)"),
                        ],
                        "Issue traffic advisory"
                    ),
                    O(
                        "Relative",
                        [R("position", "NOSE/NL/NR/L/R/LR/RR/TAIL"), R("miles", "NM"), R("type", "aircraft type")],
                        "VFR relative-position advisory"
                    ),
                    O(
                        "Pattern",
                        [
                            R("leg", "UW/XW/DW/BASE/FINAL"),
                            R("side", "L/R (omit for FINAL)"),
                            R("miles", "NM"),
                            R("runway", "runway"),
                            R("type", "aircraft type"),
                        ],
                        "VFR pattern-leg advisory"
                    ),
                    O("Landmark", [L("OVER"), R("landmark", "fix / VFR point"), R("type", "aircraft type")], "VFR landmark advisory"),
                ]
            ),
            Cmd(
                ReportTrafficInSightForced,
                "Report Traffic In Sight (Forced)",
                "Approach",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                true,
                ["RTISF"],
                [O(null, [], "Force traffic in sight"), O("Target", [R("callsign", "traffic callsign")], "Force specific traffic in sight")]
            ),
            Cmd(
                SafetyAlert,
                "Safety Alert",
                "Approach",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                true,
                ["SAFAL"],
                [
                    O(null, [R("clock", "1-12"), R("miles", "NM")], "Issue traffic safety alert"),
                    O(
                        null,
                        [R("clock", "1-12"), R("miles", "NM"), Opt("turn", "L/R"), Opt("vertical", "C/D")],
                        "Issue traffic safety alert with action"
                    ),
                ]
            ),
            Bare(
                WakeAdvisory,
                "Caution Wake Turbulence",
                "Approach",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                true,
                ["CWT"]
            ),
        ];

    private static CommandDefinition[] QueueCommands() =>
        [
            Cmd(
                DeleteQueuedCommands,
                "Delete Queued Commands",
                "Queue",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["DELAT", "DELCOND", "DC", "CXL", "CLR"],
                [O(null, [], "Delete all queued conditionals"), O("Index", [R("index", "1-based index")], "Delete specific conditional")]
            ),
            Bare(
                ShowQueuedCommands,
                "Show Queued Commands",
                "Queue",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["SHOWAT", "SHOWCOND"]
            ),
        ];

    private static CommandDefinition[] FlightPlanCommands() =>
        [
            Cmd(
                ChangeDestination,
                "Change Destination",
                "Flight Plan",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["APT", "DEST"],
                [O(null, [R("airport", "airport ID")], "Change destination airport")]
            ),
            Cmd(
                CreateFlightPlan,
                "Create Flight Plan (IFR)",
                "Flight Plan",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["FP"],
                [
                    O(
                        null,
                        [R("type", "aircraft type"), R("altitude", "cruise altitude"), R("route", "departure route destination")],
                        "Create IFR flight plan"
                    ),
                ]
            ),
            Cmd(
                CreateVfrFlightPlan,
                "Create Flight Plan (VFR)",
                "Flight Plan",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["VP"],
                [
                    O(
                        null,
                        [R("type", "aircraft type"), R("altitude", "cruise altitude"), R("route", "departure route destination")],
                        "Create VFR flight plan"
                    ),
                ]
            ),
            Cmd(
                CreateAbbreviatedFlightPlan,
                "Flight Data (Abbreviated FP)",
                "Flight Plan",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["DA"],
                [O(null, [R("fields", "beacon scratchpad type altitude rules")], "Create abbreviated flight plan (optional fields, any order)")]
            ),
            Cmd(
                SetRemarks,
                "Set Remarks",
                "Flight Plan",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                false,
                ["REMARKS", "REM"],
                [O(null, [R("text", "remarks text")], "Set flight plan remarks")]
            ),
            Bare(CancelIfr, "Cancel IFR", "Flight Plan", new QueueDimensions(CommandDimension.None, CommandDimension.None), false, ["CIFR"]),
        ];

    private static CommandDefinition[] ConsolidationCommands() =>
        [
            Cmd(
                Consolidate,
                "Consolidate",
                "Consolidation",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                true,
                ["CONS"],
                [O(null, [R("positions", "position IDs")], "Consolidate positions")]
            ),
            Cmd(
                ConsolidateFull,
                "Consolidate (Full)",
                "Consolidation",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                true,
                ["CONS+"],
                [O(null, [R("positions", "position IDs")], "Full consolidate positions")]
            ),
            Cmd(
                Deconsolidate,
                "Deconsolidate",
                "Consolidation",
                new QueueDimensions(CommandDimension.None, CommandDimension.None),
                true,
                ["DECON"],
                [O(null, [R("position", "position ID")], "Deconsolidate position")]
            ),
        ];

    // --- Helpers ---

    private static CommandParameter R(string name, string typeHint) => new(name, typeHint, false);

    private static CommandParameter L(string name) => new(name, "literal", false, IsLiteral: true);

    private static CommandParameter Opt(string name, string typeHint) => new(name, typeHint, true);

    /// <summary>The optional "at or above" altitude token of a pattern entry or CVA (<c>A025</c>), last after the runway.</summary>
    private static CommandParameter FloorToken() => Opt("floor", "A<alt>: at or above altitude, e.g. A025");

    private static CommandParameter Rep(string name, string typeHint) => new(name, typeHint, false, Repeatable: true);

    private static CommandOverload O(string? variantLabel, CommandParameter[] parameters, string? usageHint) =>
        new(variantLabel, parameters, usageHint);

    private static CompoundModifier Mod(string keyword, string? argHint, bool repeatable) => new(keyword, argHint, repeatable);

    private static CommandDefinition Bare(
        CanonicalCommandType type,
        string label,
        string category,
        QueueDimensions dimensions,
        bool isGlobal,
        string[] aliases
    )
    {
        return new CommandDefinition(type, label, category, isGlobal, aliases, [O(null, [], null)])
        {
            ProducesPilotUnable = DefaultProducesPilotUnable(category, isGlobal),
            QueuedDimension = dimensions.Queued,
            FiredDimension = dimensions.Fired,
        };
    }

    private static CommandDefinition Cmd(
        CanonicalCommandType type,
        string label,
        string category,
        QueueDimensions dimensions,
        bool isGlobal,
        string[] aliases,
        CommandOverload[] overloads,
        CompoundModifier[]? modifiers = null,
        string[]? syntaxPatterns = null
    )
    {
        return new CommandDefinition(type, label, category, isGlobal, aliases, overloads, modifiers, syntaxPatterns)
        {
            ProducesPilotUnable = DefaultProducesPilotUnable(category, isGlobal),
            QueuedDimension = dimensions.Queued,
            FiredDimension = dimensions.Fired,
        };
    }

    /// <summary>
    /// A pattern entry is a tower clearance: it takes every axis when it fires, while it waits only the lateral plan. ELD/ERD
    /// (<paramref name="takesDownwindWidth"/>) also take a downwind width after the runway.
    /// </summary>
    private static CommandDefinition PatternEntry(
        CanonicalCommandType type,
        string label,
        CommandDimension queuedDimension,
        string[] aliases,
        bool takesDownwindWidth
    )
    {
        CommandOverload[] overloads = takesDownwindWidth
            ?
            [
                O(null, [], $"{label} for current runway"),
                O("Runway", [R("runway", "runway designator"), FloorToken()], $"{label} for runway"),
                O("Runway + Width", [R("runway", "runway designator"), R("width", "nm off the centreline"), FloorToken()], $"{label} at that width"),
            ]
            : [O(null, [], $"{label} for current runway"), O("Runway", [R("runway", "runway designator"), FloorToken()], $"{label} for runway")];
        return new CommandDefinition(type, label, "Pattern", false, aliases, overloads)
        {
            ProducesPilotUnable = true,
            QueuedDimension = queuedDimension,
            FiredDimension = CommandDimension.All,
        };
    }

    private static bool DefaultProducesPilotUnable(string category, bool isGlobal)
    {
        if (isGlobal)
        {
            return false;
        }

        return category
            is "Heading"
                or "Altitude / Speed"
                or "Navigation"
                or "Tower"
                or "Pattern"
                or "Hold"
                or "Helicopter"
                or "Ground"
                or "Approach";
    }
}
