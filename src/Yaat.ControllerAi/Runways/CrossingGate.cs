using Yaat.ControllerAi.Picture;

namespace Yaat.ControllerAi.Runways;

/// <summary>An aircraft that wants to cross a runway, and where.</summary>
/// <param name="CrosserId">The aircraft.</param>
/// <param name="HalfSpanFt">Half its wingspan.</param>
/// <param name="Bars">The crossing's two bars, measured from each end of the runway.</param>
public sealed record CrossingQuestion(string CrosserId, double HalfSpanFt, IReadOnlyList<CrossingBars> Bars);

/// <summary>Where a crossing's holding positions are along the runway, from the start of the pavement in one end's direction.</summary>
/// <param name="End">The runway end the lengths are measured from.</param>
/// <param name="NearFt">The bar the crosser holds at; null when not known.</param>
/// <param name="FarFt">The bar it leaves the runway at; null when not known.</param>
public sealed record CrossingBars(string End, double? NearFt, double? FarFt);

/// <summary>Why an aircraft closes a crossing.</summary>
public enum CrossingBlock
{
    /// <summary>It is on the runway to stay.</summary>
    OnTheRunway,

    /// <summary>It is taking off or climbing out, and is not past the crossing.</summary>
    Departing,

    /// <summary>It flies low over the runway, and is not past the crossing.</summary>
    OverTheRunway,

    /// <summary>It is about to touch down.</summary>
    Landing,

    /// <summary>It has landed and has not both finished its roll and passed the crossing.</summary>
    RollingOut,

    /// <summary>It is turning off the runway, at or beyond the crossing.</summary>
    TurningOff,

    /// <summary>It taxis or stands along the runway.</summary>
    AlongTheRunway,

    /// <summary>It is on final approach, inside the final gate.</summary>
    InsideTheFinalGate,
}

/// <summary>Whether a crossing is clear, and when it is not, which aircraft closes it and why.</summary>
/// <param name="BlockedBy">The aircraft that closes the crossing; null when it is clear.</param>
/// <param name="Cause">Why that aircraft closes it; null when it is clear.</param>
public sealed record CrossingAnswer(string? BlockedBy, CrossingBlock? Cause)
{
    /// <summary>The answer when nothing closes the crossing.</summary>
    public static readonly CrossingAnswer Clear = new(null, null);

    /// <summary>Nothing closes the crossing.</summary>
    public bool IsClear => BlockedBy is null;
}

/// <summary>
/// Whether a tower may let an aircraft cross a runway right now (7110.65 §3-1-3, §3-7-2.a.7). A departure releases the crossing
/// once it is its own length past it, or airborne and turned away. A lander releases it once its landing roll is complete and it is
/// past by the lander margin; one turning off, once it is past by that margin or when its exit lies wholly before the crossing. An
/// aircraft taxiing along the runway releases it past the same margin, when it leaves the runway ahead. An aircraft that may turn back
/// releases nothing. An arrival closes it inside the final gate. An aircraft only crossing the runway, or off the pavement past its
/// marking, does not close it.
/// </summary>
public static class CrossingGate
{
    /// <summary>An arrival this close to the landing threshold closes the crossing.</summary>
    public const double FinalGateNm = 3.0;

    /// <summary>An arrival this close in time to the landing threshold closes the crossing, however far it is.</summary>
    public const double FinalGateSeconds = 90;

    /// <summary>Judges a crossing against everything on the runway, over it and on final for it.</summary>
    /// <param name="question">Who crosses, and where.</param>
    /// <param name="runway">The runway.</param>
    /// <returns>Clear, or the first aircraft by id that closes the crossing. The crosser itself never does.</returns>
    /// <exception cref="ArgumentException">
    /// The runway's users are not sorted, or a user's end is not one the bars are measured from.
    /// </exception>
    public static CrossingAnswer Judge(CrossingQuestion question, RunwayPicture runway)
    {
        PictureCheck.Check(runway);
        foreach (RunwayUser user in runway.Users)
        {
            if (string.Equals(user.AircraftId, question.CrosserId, StringComparison.Ordinal))
            {
                continue;
            }

            if (BlockBy(user, question, runway.Id) is { } cause)
            {
                return new CrossingAnswer(user.AircraftId, cause);
            }
        }

        return CrossingAnswer.Clear;
    }

    private static CrossingBlock? BlockBy(RunwayUser user, CrossingQuestion question, string runwayId)
    {
        if (Releases(user, question, runwayId))
        {
            return null;
        }

        // Whatever else it is doing, an aircraft on final that is not over the runway yet counts by its distance and its time.
        if (user.ToThresholdNm is { } distanceNm)
        {
            bool inside = (distanceNm <= FinalGateNm) || (user.ToThresholdSeconds is <= FinalGateSeconds);
            return inside ? CrossingBlock.InsideTheFinalGate : null;
        }

        return CauseOf(user.Kind);
    }

    private static CrossingBlock? CauseOf(RunwayUserKind kind) =>
        kind switch
        {
            RunwayUserKind.LinedUp => CrossingBlock.OnTheRunway,
            RunwayUserKind.TakeoffRoll or RunwayUserKind.ClimbingOut => CrossingBlock.Departing,
            RunwayUserKind.LowPass => CrossingBlock.OverTheRunway,
            RunwayUserKind.Landing => CrossingBlock.Landing,
            RunwayUserKind.RollingOut => CrossingBlock.RollingOut,
            RunwayUserKind.TurningOff => CrossingBlock.TurningOff,
            RunwayUserKind.AlongRunway => CrossingBlock.AlongTheRunway,
            RunwayUserKind.ShortFinal => CrossingBlock.InsideTheFinalGate,
            RunwayUserKind.Crossing or RunwayUserKind.Fouling => null,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a defined RunwayUserKind value"),
        };

    /// <summary>Whether the aircraft, though it uses the runway, no longer closes this crossing (§3-7-2.a.7).</summary>
    private static bool Releases(RunwayUser user, CrossingQuestion question, string runwayId)
    {
        if (user.MayTurnBack)
        {
            return false;
        }

        return user.Kind switch
        {
            RunwayUserKind.TakeoffRoll or RunwayUserKind.ClimbingOut or RunwayUserKind.LowPass => DepartureReleases(user, question, runwayId),
            RunwayUserKind.RollingOut => user.RollComplete && IsPastByTheLanderMargin(user, question, runwayId),
            RunwayUserKind.TurningOff => IsPastByTheLanderMargin(user, question, runwayId) || ExitsWhollyBefore(user, question, runwayId),
            RunwayUserKind.AlongRunway => user.LeavesAhead && IsPastByTheLanderMargin(user, question, runwayId),
            _ => false,
        };
    }

    /// <summary>
    /// A departure releases the crossing turned away, or at least its own length past the farther bar known, whatever its height
    /// (§3-7-2.a.7.1).
    /// </summary>
    private static bool DepartureReleases(RunwayUser user, CrossingQuestion question, string runwayId)
    {
        CrossingBars bars = BarsFrom(user.End, question, runwayId);
        double? fartherFt = ((bars.NearFt is { } near) && (bars.FarFt is { } far)) ? Math.Max(near, far) : (bars.NearFt ?? bars.FarFt);
        return user.TurnedAway || ((user.AlongFt - fartherFt) >= user.LengthFt);
    }

    /// <summary>
    /// Past the farther bar by the aircraft's own length, and by enough that its tail clears the bar by the crosser's half wingspan
    /// (§3-7-2.a.7(2) item 4). Never with a bar unknown.
    /// </summary>
    private static bool IsPastByTheLanderMargin(RunwayUser user, CrossingQuestion question, string runwayId)
    {
        CrossingBars bars = BarsFrom(user.End, question, runwayId);
        if ((bars.NearFt is not { } near) || (bars.FarFt is not { } far))
        {
            return false;
        }

        double marginFt = Math.Max(user.LengthFt, (user.LengthFt / 2.0) + question.HalfSpanFt);
        return (user.AlongFt - Math.Max(near, far)) >= marginFt;
    }

    /// <summary>
    /// The exit's holding position, widened by the aircraft's half wingspan, lies before the first bar, narrowed by the crosser's
    /// half wingspan (§3-7-2.a.7(2) item 3). Never with a bar or the exit unknown.
    /// </summary>
    private static bool ExitsWhollyBefore(RunwayUser user, CrossingQuestion question, string runwayId)
    {
        CrossingBars bars = BarsFrom(user.End, question, runwayId);
        if ((user.ExitAlongFt is not { } exitFt) || (bars.NearFt is not { } near) || (bars.FarFt is not { } far))
        {
            return false;
        }

        return (exitFt + user.HalfSpanFt) <= (Math.Min(near, far) - question.HalfSpanFt);
    }

    private static CrossingBars BarsFrom(string end, CrossingQuestion question, string runwayId) =>
        question.Bars.FirstOrDefault(bars => string.Equals(bars.End, end, StringComparison.Ordinal))
        ?? throw new ArgumentException(
            $"The question has no bars measured from '{end}' of runway {runwayId}; give them from each end of the runway",
            nameof(question)
        );
}
