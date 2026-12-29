using Xunit;
using Yaat.ControllerAi.Desks;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Rules;

namespace Yaat.ControllerAi.Tests;

/// <summary>The transfer of a taxiing departure to the tower, decided from hand-written pictures.</summary>
public class HandToLocalTests
{
    private const string Callsign = "SWA1234";
    private const string Ground = "OAK_GND";

    /// <summary>Longer than any think time or gap between transmissions.</summary>
    private const double Ample = 10;

    private readonly AircraftMemories _memories = new();
    private readonly Desk _desk;

    public HandToLocalTests()
    {
        _desk = new Desk(Ground, new Pacing(1, Ground), new InstructionNumbers(), _memories);
    }

    [Fact]
    public void DepartureNearItsRunway_IsSentToTheTower_AfterTheThinkTime()
    {
        AircraftPicture departure = Pictures.Taxiing(Callsign, 1130.4);
        double think = Pacing.ThinkSeconds(Callsign, HandToLocal.RuleName);

        Assert.Empty(At(600, departure));
        Assert.Empty(At(600 + think - 0.001, departure));
        IssuedInstruction said = Assert.Single(At(600 + think, departure));

        Assert.Equal(new Instruction.Contact("OAK_TWR"), said.Instruction);
        Assert.Equal((Ground, Callsign), (said.PositionId, said.AircraftId));
        Assert.Equal("hand-to-local", said.Why.Rule);
        Assert.Equal("1130 ft from the departure-runway bar, no crossing ahead: transferred to OAK_TWR", said.Why.Detail);
    }

    [Theory]
    [InlineData(1600.1, false, false)]
    [InlineData(1600, true, false)]
    [InlineData(1200.1, true, false)]
    [InlineData(1200, true, true)]
    [InlineData(0, true, true)]
    public void ThinkTimeStartsAt1600Feet_AndTheTransferIsDueAt1200(double toBarFt, bool thinking, bool due)
    {
        AircraftPicture departure = Pictures.Taxiing(Callsign, toBarFt);

        At(600, departure);
        Assert.Equal(thinking ? HandToLocal.RuleName : null, _memories.For(Callsign).ThinkingRule);
        IReadOnlyList<IssuedInstruction> said = At(600 + Ample, departure);

        Assert.Equal(due ? 1 : 0, said.Count);
        Assert.Equal(due ? toBarFt : null, HandToLocal.DueAtFt(Picture(600, "OAK_TWR", departure), Callsign, NewDesk()));
    }

    [Theory]
    [InlineData(BarKind.RunwayCrossing, false, false)]
    [InlineData(BarKind.RunwayCrossing, true, false)]
    [InlineData(BarKind.Taxiway, false, false)]
    [InlineData(BarKind.Taxiway, true, true)]
    public void BarBeforeTheDepartureRunways_HoldsTheTransferBack_ACrossingEvenOnceItIsCleared(BarKind kind, bool isCleared, bool sent)
    {
        AircraftPicture departure = Pictures.Taxiing(Callsign, 1100).WithBar(1, kind, isCleared);

        At(600, departure);

        Assert.Equal(sent ? 1 : 0, At(600 + Ample, departure).Count);
    }

    [Fact]
    public void ClearedCrossing_HoldsTheTransferBack_UntilItsLegIsDrivenAndTheAircraftTaxies()
    {
        AircraftPicture before = Pictures.Taxiing(Callsign, 1100).WithBar(1, BarKind.RunwayCrossing, isCleared: true);
        AircraftPicture beyond = before.WithRoute(route => route with { LegsDriven = 2 });

        Assert.Empty(At(600, before));
        Assert.Empty(At(600 + Ample, before));
        Assert.Empty(At(601 + Ample, beyond with { Place = new Place(PlaceKind.CrossingRunway, null) }));

        Assert.Single(At(602 + Ample, beyond));
    }

    [Fact]
    public void BarTheRouteStartsAt_HoldsTheTransferBack_UntilItIsBehind()
    {
        AircraftPicture behind = Pictures.Taxiing(Callsign, 1100);
        AircraftPicture ahead = behind.WithRoute(route => route with { StartBarAhead = true });

        Assert.Empty(At(600, ahead));
        Assert.Empty(At(600 + Ample, ahead));

        Assert.Single(At(601 + Ample, behind));
    }

    [Fact]
    public void BetweenTwoClearedCrossings_NobodyIsSent()
    {
        AircraftPicture between = Pictures
            .Taxiing(Callsign, 1100)
            .WithBar(0, BarKind.RunwayCrossing, isCleared: true)
            .WithBar(1, BarKind.RunwayCrossing, isCleared: true);

        Assert.Empty(At(600, between));
        Assert.Empty(At(600 + Ample, between));
        Assert.Null(_memories.For(Callsign).ThinkingRule);
    }

    [Fact]
    public void StandingAtTheDepartureBar_WithNoCrossingLeft_IsSentFromThere_Once()
    {
        AircraftPicture standing = AtTheDepartureBar(Pictures.Taxiing(Callsign, 0).WithBar(0, BarKind.RunwayCrossing, isCleared: true));
        Assert.Equal(0, HandToLocal.DueAtFt(Picture(600, "OAK_TWR", standing), Callsign, NewDesk()));

        IssuedInstruction said = SentAt(610, standing);

        Assert.Equal(new Instruction.Contact("OAK_TWR"), said.Instruction);
        Assert.Equal("at the departure-runway bar, last crossing done: transferred to OAK_TWR", said.Why.Detail);
        Report(611, said, ReportKind.Carried);
        Assert.Null(HandToLocal.DueAtFt(Picture(630, "OAK_TWR", standing), Callsign, _desk));
        Assert.Empty(At(630, standing));
    }

    [Fact]
    public void StandingAtTheDepartureBar_WithACrossingOnAnUndrivenRoute_IsSentFromThere_Once()
    {
        AircraftPicture standing = AtTheDepartureBar(Pictures.Taxiing(Callsign, 0).WithBar(1, BarKind.RunwayCrossing, isCleared: true));

        IssuedInstruction said = SentAt(610, standing);

        Assert.Equal(new Instruction.Contact("OAK_TWR"), said.Instruction);
        Assert.Equal("at the departure-runway bar, last crossing done: transferred to OAK_TWR", said.Why.Detail);
        Report(611, said, ReportKind.Carried);
        Assert.Empty(At(630, standing));
    }

    [Theory]
    [InlineData("cleared past the bar")]
    [InlineData("at a crossing's bar")]
    [InlineData("at a taxiway's bar")]
    public void StandingAtABar_WithTheTransferNotDue_IsLeftAlone(string why)
    {
        AircraftPicture departure = Pictures.Taxiing(Callsign, 0);
        AircraftPicture standing = why switch
        {
            "cleared past the bar" => departure with
            {
                Place = new Place(PlaceKind.HoldingShort, new HoldBar(30, BarKind.DepartureRunway, IsCleared: true)),
            },
            "at a crossing's bar" => departure with
            {
                Place = new Place(PlaceKind.HoldingShort, new HoldBar(20, BarKind.RunwayCrossing, IsCleared: false)),
            },
            "at a taxiway's bar" => departure with { Place = new Place(PlaceKind.HoldingShort, new HoldBar(20, BarKind.Taxiway, IsCleared: false)) },
            _ => throw new ArgumentOutOfRangeException(nameof(why), why, "Not a case of this test"),
        };

        Assert.Empty(At(600, standing));
        Assert.Empty(At(600 + Ample, standing));
    }

    [Theory]
    [InlineData("another position's")]
    [InlineData("nobody's")]
    [InlineData("at no known field")]
    [InlineData("without a route")]
    public void AircraftGroundDoesNotTransfer_IsLeftAlone(string why)
    {
        AircraftPicture due = Pictures.Taxiing(Callsign, 300);
        AircraftPicture aircraft = why switch
        {
            "another position's" => due with { ResponsiblePositionId = "OAK_TWR" },
            "nobody's" => due with { ResponsiblePositionId = null },
            "at no known field" => due with { FieldId = null },
            "without a route" => due with { Route = null },
            _ => throw new ArgumentOutOfRangeException(nameof(why), why, "Not a case of this test"),
        };

        Assert.Empty(At(600, aircraft));
        Assert.Empty(At(600 + Ample, aircraft));
        Assert.Null(_memories.Find(Callsign)?.ThinkingRule);
    }

    [Fact]
    public void TowerNobodyWorks_IsSentNobody_AndOnceWorked_IsSentTheDepartureAtOnce()
    {
        AircraftPicture departure = Pictures.Taxiing(Callsign, 1000);
        Assert.Empty(Said(Picture(600, null, departure)));
        Assert.Empty(Said(Picture(600 + Ample, null, departure)));
        Assert.Null(_memories.For(Callsign).ThinkingRule);

        Assert.Single(Said(Picture(601 + Ample, "OAK_TWR", departure)));
    }

    [Fact]
    public void DepartureKnownFromFartherOut_ThinksOnlyOnce()
    {
        double think = Pacing.ThinkSeconds(Callsign, HandToLocal.RuleName);
        At(599, Pictures.Taxiing(Callsign, 1700));
        At(600, Pictures.Taxiing(Callsign, 1500));

        Assert.Empty(At(600 + think - 0.5, Pictures.Taxiing(Callsign, 1190)));
        Assert.Single(At(600 + think, Pictures.Taxiing(Callsign, 1180)));
    }

    [Fact]
    public void DepartureSentOnce_IsNotSentAgain_UntilTheMarkIsCleared()
    {
        AircraftPicture departure = Pictures.Taxiing(Callsign, 1000);
        IssuedInstruction said = SentAt(610, departure);
        Report(620, said, ReportKind.Carried);

        Assert.Empty(At(630, departure));
        Assert.Null(HandToLocal.DueAtFt(Picture(630, "OAK_TWR", departure), Callsign, _desk));

        _memories.For(Callsign).ClearStanding(HandToLocal.RuleName);

        Assert.Single(At(640, departure));
    }

    [Fact]
    public void RefusedTransfer_IsMadeAgainAfterTheBackoff()
    {
        AircraftPicture departure = Pictures.Taxiing(Callsign, 1000);
        IssuedInstruction said = SentAt(610, departure);
        Report(611, said, ReportKind.Refused);

        Assert.Empty(At(611 + AircraftMemory.RetryBackoffSeconds - 0.1, departure));
        Assert.Single(At(611 + AircraftMemory.RetryBackoffSeconds, departure));
    }

    [Fact]
    public void TransferNotReportedOnYet_IsNotRepeated_EvenWithoutTheMark()
    {
        AircraftPicture departure = Pictures.Taxiing(Callsign, 1000);
        SentAt(610, departure);
        _memories.For(Callsign).ClearStanding(HandToLocal.RuleName);

        Assert.Empty(At(610 + Ample, departure));
    }

    [Fact]
    public void ForgottenDesk_ThinksAboutADueDepartureAnew()
    {
        AircraftPicture departure = Pictures.Taxiing(Callsign, 1000);
        SentAt(610, departure);

        _desk.Reset();

        Assert.Empty(At(700, departure));
        Assert.Single(At(700 + Ample, departure));
    }

    [Fact]
    public void ServingOrder_IsTheHosts_AndChangesOnlyWhoIsSentFirst()
    {
        AircraftPicture first = Pictures.Taxiing("AAL1", 1000);
        AircraftPicture second = Pictures.Taxiing("UAL2", 900);
        TrafficPicture later = Picture(600 + Ample, "OAK_TWR", first, second);
        Pass(Picture(600, "OAK_TWR", first, second));

        Pass(later);
        Assert.True(HandToLocal.Serve(later, "UAL2", _desk));
        Assert.False(HandToLocal.Serve(later, "AAL1", _desk));

        TrafficPicture last = Picture(600 + (2 * Ample), "OAK_TWR", first, second);
        Pass(last);
        Assert.True(HandToLocal.Serve(last, "AAL1", _desk));
    }

    [Fact]
    public void ShuffledAircraft_AreRefused() =>
        Assert.Throws<ArgumentException>(() => At(600, Pictures.Taxiing("UAL2", 900), Pictures.Taxiing("AAL1", 1000)));

    [Fact]
    public void FieldOrAircraftMissingFromThePicture_Throws()
    {
        AircraftPicture departure = Pictures.Taxiing(Callsign, 1000);

        Assert.Throws<ArgumentException>(() => Said(Pictures.Traffic(600, [], [departure])));
        Assert.Throws<ArgumentException>(() => HandToLocal.DueAtFt(Picture(600, "OAK_TWR", departure), "N1", _desk));
    }

    /// <summary>Seen at 600 and sent at that time.</summary>
    private IssuedInstruction SentAt(double nowSeconds, AircraftPicture departure)
    {
        Assert.Empty(At(600, departure));
        return Assert.Single(At(nowSeconds, departure));
    }

    private static AircraftPicture AtTheDepartureBar(AircraftPicture departure) =>
        departure with
        {
            Place = new Place(PlaceKind.HoldingShort, departure.Route!.Bars.Single(bar => bar.Bar.Kind == BarKind.DepartureRunway).Bar),
        };

    private void Report(double nowSeconds, IssuedInstruction said, ReportKind kind)
    {
        _desk.BeginTick(nowSeconds, Desk.EffectGraceSeconds);
        _desk.Settle([new InstructionReport(said.Number, kind, null)]);
    }

    /// <summary>What Ground says at that instant, over those aircraft, with the tower worked.</summary>
    private IReadOnlyList<IssuedInstruction> At(double nowSeconds, params AircraftPicture[] aircraft) =>
        Said(Picture(nowSeconds, "OAK_TWR", aircraft));

    /// <summary>A pass over the picture, then each due transfer served, as a host does.</summary>
    private IReadOnlyList<IssuedInstruction> Said(TrafficPicture picture)
    {
        Pass(picture);
        foreach (AircraftPicture aircraft in picture.Aircraft.Where(aircraft => aircraft.ResponsiblePositionId == Ground))
        {
            HandToLocal.Serve(picture, aircraft.Id, _desk);
        }

        return [.. _desk.IssuedThisTick];
    }

    private void Pass(TrafficPicture picture)
    {
        _desk.BeginTick(picture.NowSeconds, Desk.EffectGraceSeconds);
        HandToLocal.BeginPass(picture, Ground, _desk);
    }

    private static Desk NewDesk() => new(Ground, new Pacing(1, Ground), new InstructionNumbers(), new AircraftMemories());

    private static TrafficPicture Picture(double nowSeconds, string? tower, params AircraftPicture[] aircraft) =>
        Pictures.Traffic(nowSeconds, [Pictures.Ground(Ground, "OAK")], aircraft) with
        {
            Fields = [new FieldPicture("OAK", tower)],
        };
}
