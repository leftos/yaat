using System.Globalization;
using Xunit;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Rules;

namespace Yaat.ControllerAi.Tests;

/// <summary>The transfer of a departure to departure control, decided from hand-written pictures.</summary>
public class HandToDepartureTests
{
    private const string Callsign = "SWA1234";

    private readonly RuleBench _tower = new(new HandToDeparture(), Pictures.Tower("OAK_TWR", "OAK"));

    [Fact]
    public void DepartureAtItsTransferPoint_IsSentToDeparture_AfterTheThinkTime()
    {
        AircraftPicture departure = Pictures.Departure(Callsign);

        Assert.Empty(_tower.At(600, departure));
        IssuedInstruction said = Assert.Single(_tower.At(608, departure));

        Assert.Equal(new Instruction.Contact("NCT_APP"), said.Instruction);
        Assert.Equal(Callsign, said.AircraftId);
        Assert.Equal("hand-to-departure", said.Why.Rule);
        Assert.Contains("0.55 nm clear of runway 30", said.Why.Detail, StringComparison.Ordinal);
        Assert.Contains("NCT_APP (catalog)", said.Why.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void ReasonDetail_ReadsTheSame_WhereTheDecimalSeparatorIsAComma()
    {
        var decimalComma = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        decimalComma.NumberFormat.NumberDecimalSeparator = ",";
        CultureInfo before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = decimalComma;
        try
        {
            AircraftPicture departure = Pictures.Departure(Callsign);
            _tower.At(600, departure);

            IssuedInstruction said = Assert.Single(_tower.At(608, departure));

            Assert.Contains("0.55 nm clear", said.Why.Detail, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void DepartureSentOnce_IsNotSentAgain()
    {
        AircraftPicture departure = Pictures.Departure(Callsign);
        _tower.At(600, departure);
        Assert.Single(_tower.At(608, departure));

        Assert.Empty(_tower.At(620, departure));
        Assert.Empty(_tower.At(640, departure));
    }

    [Fact]
    public void DepartureShortOfItsTransferPoint_IsLeftAlone_UntilItReachesIt()
    {
        AircraftPicture atThePoint = Pictures.Departure(Callsign);
        AircraftPicture shortOfIt = atThePoint.WithDeparting(d => d with { AtTransferPoint = false, ClearOfRunwayNm = 0.45 });

        Assert.Empty(_tower.At(600, shortOfIt));
        Assert.Empty(_tower.At(610, shortOfIt));

        Assert.Empty(_tower.At(611, atThePoint));
        Assert.Single(_tower.At(619, atThePoint));
    }

    [Theory]
    [InlineData("no departure")]
    [InlineData("VFR")]
    [InlineData("helicopter")]
    [InlineData("already with the next position")]
    [InlineData("no next position")]
    [InlineData("another field's runway")]
    [InlineData("past the watch radius")]
    public void AircraftTheTowerDoesNotTransfer_IsLeftAlone(string why)
    {
        AircraftPicture due = Pictures.Departure(Callsign);
        AircraftPicture aircraft = why switch
        {
            "no departure" => due with { Departing = null },
            "VFR" => due with { Kind = due.Kind with { IsIfr = false } },
            "helicopter" => due with { Kind = due.Kind with { IsHelicopter = true } },
            "already with the next position" => due.WithDeparting(d => d with { AlreadyWithNext = true }),
            "no next position" => due.WithDeparting(d => d with { NextPosition = null, NextPositionWhy = null }),
            "another field's runway" => due.WithDeparting(d => d with { FieldId = "SFO" }),
            "past the watch radius" => due.WithDeparting(d => d with { ClearOfRunwayNm = 10 }),
            _ => throw new ArgumentOutOfRangeException(nameof(why), why, "Not a case of this test"),
        };

        Assert.Empty(_tower.At(600, aircraft));
        Assert.Empty(_tower.At(608, aircraft));
        Assert.Empty(_tower.At(630, aircraft));
    }

    [Fact]
    public void DepartureJustInsideTheWatchRadius_IsStillSent()
    {
        AircraftPicture departure = Pictures.Departure(Callsign).WithDeparting(d => d with { ClearOfRunwayNm = 9.99 });

        _tower.At(600, departure);

        Assert.Single(_tower.At(608, departure));
    }

    [Fact]
    public void MilitaryTurbine_IsSentOnlyFrom2500FeetAboveTheRunway()
    {
        AircraftPicture civil = Pictures.Departure(Callsign);
        AircraftPicture low = (civil with { Kind = civil.Kind with { IsMilitaryTurbine = true } }).WithDeparting(d =>
            d with
            {
                HeightAboveRunwayFt = 2499,
            }
        );
        AircraftPicture high = low.WithDeparting(d => d with { HeightAboveRunwayFt = 2500 });

        Assert.Empty(_tower.At(600, low));
        Assert.Empty(_tower.At(610, low));

        Assert.Empty(_tower.At(611, high));
        Assert.Single(_tower.At(619, high));
    }

    [Theory]
    [InlineData(CabRoles.Ground, StaffedBy.Ai)]
    [InlineData(CabRoles.Local, StaffedBy.Human)]
    [InlineData(CabRoles.Local, StaffedBy.Nobody)]
    public void PositionThatIsNoAiTower_SendsNobody(CabRoles roles, StaffedBy by)
    {
        var bench = new RuleBench(new HandToDeparture(), new PositionPicture("OAK_CAB", roles, by, ["OAK"]));
        AircraftPicture departure = Pictures.Departure(Callsign);

        Assert.Empty(bench.At(600, departure));
        Assert.Empty(bench.At(608, departure));
    }

    [Fact]
    public void TwoDeparturesDueAtOnce_AreSentOnePerTick_BothThoughtAboutFromTheStart()
    {
        AircraftPicture first = Pictures.Departure("AAL1");
        AircraftPicture second = Pictures.Departure("UAL2");

        Assert.Empty(_tower.At(600, first, second));
        Assert.Equal("AAL1", Assert.Single(_tower.At(608, first, second)).AircraftId);
        Assert.Empty(_tower.At(609, first, second));
        Assert.Equal("UAL2", Assert.Single(_tower.At(608 + RuleBench.GapSeconds, first, second)).AircraftId);
    }

    [Fact]
    public void AircraftNoLongerADeparture_IsForgotten_SoTheThinkTimeStartsAgain()
    {
        AircraftPicture departure = Pictures.Departure(Callsign);
        Assert.Empty(_tower.At(600, departure));

        Assert.Empty(_tower.At(603, departure with { Departing = null }));

        Assert.Empty(_tower.At(604, departure));
        Assert.Empty(_tower.At(608, departure));
        Assert.Single(_tower.At(610, departure));
    }

    [Theory]
    [InlineData("UAL2", "AAL1")]
    [InlineData("AAL1", "AAL1")]
    [InlineData("a1", "B1")]
    public void UnsortedOrRepeatedAircraft_Throws(string first, string second) =>
        Assert.Throws<ArgumentException>(() => _tower.At(600, Pictures.Aircraft(first), Pictures.Aircraft(second)));

    [Theory]
    [InlineData("SFO_TWR", "OAK_TWR")]
    [InlineData("OAK_TWR", "OAK_TWR")]
    public void UnsortedOrRepeatedPositions_Throws(string first, string second)
    {
        TrafficPicture picture = Pictures.Traffic(600, [Pictures.Tower(first, "OAK"), Pictures.Tower(second, "OAK")], []);

        Assert.Throws<ArgumentException>(() => _tower.At(picture));
    }

    [Fact]
    public void PositionMissingFromThePicture_Throws() =>
        Assert.Throws<ArgumentException>(() => _tower.At(Pictures.Traffic(600, [Pictures.Tower("SFO_TWR", "SFO")], [])));
}
