using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// How <see cref="ApproachCommandHandler.BuildProcedureTurnPhase"/> derives a procedure turn's courses from real CIFP legs.
/// </summary>
public class ProcedureTurnInboundCourseTests
{
    private static NavigationDatabase NavDb()
    {
        TestVnasData.EnsureInitialized();
        NavigationDatabase navDb = Assert.IsType<NavigationDatabase>(TestVnasData.NavigationDb);
        NavigationDatabase.SetInstance(navDb);
        return navDb;
    }

    private static TrueHeading FinalCourse(NavigationDatabase navDb, CifpApproachProcedure procedure, string airport, string runway)
    {
        RunwayInfo runwayInfo = Assert.IsType<RunwayInfo>(navDb.GetRunway(airport, runway));
        return FinalApproachCourseExtractor.Extract(procedure, runwayInfo, navDb).Course;
    }

    /// <summary>
    /// KANJ VOR RWY 32: the course into the PT fix sits in the PT's own transition (PI SSM, then CF SSM 336.6°M);
    /// the common IF SSM leg carries none. 336.6°M with the SSM VOR's station declination (W0040) is 332.6°T.
    /// </summary>
    [Fact]
    public void KanjS32_InboundCourse_IsTransitionCfLegAfterPi_ConvertedWithStationDeclination()
    {
        NavigationDatabase navDb = NavDb();
        CifpApproachProcedure procedure = Assert.IsType<CifpApproachProcedure>(navDb.GetApproach("KANJ", "S32"));
        CifpLeg piLeg = Assert.IsType<CifpLeg>(procedure.ProcedureTurnLeg);
        Assert.Equal(-4.0, navDb.GetStationDeclination("SSM"));

        ProcedureTurnPhase pt = Assert.IsType<ProcedureTurnPhase>(
            ApproachCommandHandler.BuildProcedureTurnPhase(piLeg, procedure, null, "KANJ", FinalCourse(navDb, procedure, "KANJ", "32"))
        );

        Assert.Equal("SSM", pt.FixName);
        Assert.InRange(pt.InboundCourseDeg, 332.5, 332.7);
    }

    /// <summary>
    /// The entry altitude comes only from the flown transition's own leg: the SNS transition's TF SAMES +04500 leg before its
    /// PI leg gives 4,500; a transition that does not carry the PI leg gives the turn's minimum (3,300); and with no lead
    /// transition (the turn phase is first) the altitude is held to the fix instead of flown to a published one.
    /// </summary>
    [Fact]
    public void KsnsS13_EntryAltitude_ComesOnlyFromTheFlownTransition()
    {
        NavigationDatabase navDb = NavDb();
        CifpApproachProcedure procedure = Assert.IsType<CifpApproachProcedure>(navDb.GetApproach("KSNS", "S13"));
        CifpLeg piLeg = Assert.IsType<CifpLeg>(procedure.ProcedureTurnLeg);
        TrueHeading course = FinalCourse(navDb, procedure, "KSNS", "13");

        ProcedureTurnPhase noLead = Assert.IsType<ProcedureTurnPhase>(
            ApproachCommandHandler.BuildProcedureTurnPhase(piLeg, procedure, null, "KSNS", course)
        );
        Assert.Equal(0, noLead.EntryAltitudeFt);
        Assert.Equal(3300, noLead.MinAltitudeFt);

        ProcedureTurnPhase viaSns = Assert.IsType<ProcedureTurnPhase>(
            ApproachCommandHandler.BuildProcedureTurnPhase(piLeg, procedure, procedure.Transitions["SNS"], "KSNS", course)
        );
        Assert.Equal(4500, viaSns.EntryAltitudeFt);

        ProcedureTurnPhase viaSanty = Assert.IsType<ProcedureTurnPhase>(
            ApproachCommandHandler.BuildProcedureTurnPhase(piLeg, procedure, procedure.Transitions["SANTY"], "KSNS", course)
        );
        Assert.Equal(3300, viaSanty.EntryAltitudeFt);
    }

    /// <summary>
    /// A PI leg without a course flies 45° off the outbound course, on the side away from the 180° turn back. KCCR S19R
    /// with the PI course removed: inbound 207.6°T, outbound 027.6°T, left turn back, so 072.6°T, the published value.
    /// </summary>
    [Fact]
    public void KccrS19R_PiLegWithoutCourse_PtHeadingIs45DegreesOffOutboundAwayFromTurnBack()
    {
        NavigationDatabase navDb = NavDb();
        CifpApproachProcedure procedure = Assert.IsType<CifpApproachProcedure>(navDb.GetApproach("KCCR", "S19R"));
        CifpLeg piLeg = Assert.IsType<CifpLeg>(procedure.ProcedureTurnLeg);
        Assert.Equal('L', piLeg.TurnDirection);

        ProcedureTurnPhase pt = Assert.IsType<ProcedureTurnPhase>(
            ApproachCommandHandler.BuildProcedureTurnPhase(
                piLeg with
                {
                    OutboundCourse = null,
                },
                procedure,
                null,
                "KCCR",
                FinalCourse(navDb, procedure, "KCCR", "19R")
            )
        );

        Assert.InRange(pt.InboundCourseDeg, 207.5, 207.7);
        Assert.InRange(pt.PtOutboundCourseDeg, 72.5, 72.7);
    }

    /// <summary>
    /// KDNV ILS RWY 21: the PI leg at JULIP (074.2°M) and the CF leg into JULIP (209.0°M) both name the IDNV localizer,
    /// whose own CIFP record says E0000 (the KDNV airport record says W0010), so the courses convert with 0.0: PT outbound
    /// 074.2°T and inbound 209.0°T.
    /// </summary>
    [Fact]
    public void Kdnv_I21_ProcedureTurn_UsesTheLocalizerDeclination()
    {
        NavigationDatabase navDb = NavDb();
        CifpApproachProcedure procedure = Assert.IsType<CifpApproachProcedure>(navDb.GetApproach("KDNV", "I21"));
        CifpLeg piLeg = Assert.IsType<CifpLeg>(procedure.ProcedureTurnLeg);
        Assert.Equal("IDNV", piLeg.RecommendedNavaidId);

        ProcedureTurnPhase pt = Assert.IsType<ProcedureTurnPhase>(
            ApproachCommandHandler.BuildProcedureTurnPhase(piLeg, procedure, null, "KDNV", FinalCourse(navDb, procedure, "KDNV", "21"))
        );

        Assert.Equal("JULIP", pt.FixName);
        Assert.Equal(74.2, pt.PtOutboundCourseDeg, 0.05);
        Assert.Equal(209.0, pt.InboundCourseDeg, 0.05);
    }

    /// <summary>
    /// KMFD NDB RWY 32: the PI leg at MF (097.5°M) and the CF leg into MF (322.5°M) name the MF NDB of region K5 (MANNS,
    /// W0060). Another MF NDB in region K4 (MISSI, E0040) is the one an ident-only lookup finds first, so the courses
    /// must convert with the region's -6.0: PT outbound 091.5°T and inbound 316.5°T.
    /// </summary>
    [Fact]
    public void Kmfd_N32_ProcedureTurn_UsesTheK5MfNdbDeclination()
    {
        NavigationDatabase navDb = NavDb();
        CifpApproachProcedure procedure = Assert.IsType<CifpApproachProcedure>(navDb.GetApproach("KMFD", "N32"));
        CifpLeg piLeg = Assert.IsType<CifpLeg>(procedure.ProcedureTurnLeg);
        Assert.Equal("MF", piLeg.RecommendedNavaidId);

        ProcedureTurnPhase pt = Assert.IsType<ProcedureTurnPhase>(
            ApproachCommandHandler.BuildProcedureTurnPhase(piLeg, procedure, null, "KMFD", FinalCourse(navDb, procedure, "KMFD", "32"))
        );

        Assert.Equal("MF", pt.FixName);
        Assert.Equal(91.5, pt.PtOutboundCourseDeg, 0.05);
        Assert.Equal(316.5, pt.InboundCourseDeg, 0.05);
    }

    /// <summary>
    /// KRUQ NDB RWY 20: the PI leg at RU (337.0°M) names the RU NDB of region K7 (ROVDY, W0060), not the K4 one (GARYS,
    /// E0070) an ident-only lookup finds first: PT outbound 331.0°T. No leg into RU carries a course, so the inbound course
    /// is the final approach course, CF RW20 202.0°M against the same NDB: 196.0°T.
    /// </summary>
    [Fact]
    public void Kruq_N20_ProcedureTurn_UsesTheK7RuNdbDeclination()
    {
        NavigationDatabase navDb = NavDb();
        CifpApproachProcedure procedure = Assert.IsType<CifpApproachProcedure>(navDb.GetApproach("KRUQ", "N20"));
        CifpLeg piLeg = Assert.IsType<CifpLeg>(procedure.ProcedureTurnLeg);
        Assert.Equal("RU", piLeg.RecommendedNavaidId);

        ProcedureTurnPhase pt = Assert.IsType<ProcedureTurnPhase>(
            ApproachCommandHandler.BuildProcedureTurnPhase(piLeg, procedure, null, "KRUQ", FinalCourse(navDb, procedure, "KRUQ", "20"))
        );

        Assert.Equal("RU", pt.FixName);
        Assert.Equal(331.0, pt.PtOutboundCourseDeg, 0.05);
        Assert.Equal(196.0, pt.InboundCourseDeg, 0.05);
    }
}
