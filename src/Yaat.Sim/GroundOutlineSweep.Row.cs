using Yaat.Sim.Data.Airport;

namespace Yaat.Sim;

/// <summary>The clearance of the row a tow began in.</summary>
internal static partial class GroundOutlineSweep
{
    /// <summary>
    /// The row anchor's clearance, feet (<see cref="FloorFt"/>): the least clearance the mover's outline — no tug lead —
    /// keeps from the neighbour's as it slides from <see cref="TugRowAnchor.TowStartPose"/> along its own nose axis, aft
    /// for a tow whose first move is a push and forward for a pull, in steps of <see cref="RowSlideStepFt"/>, as far as
    /// the neighbour's abeam point along that axis plus the two outlines' reaches, so a neighbour staggered however far
    /// back is measured where the wings pass. A step whose reference point is too far off to come closer than the least
    /// clearance found so far is not measured. Null when it does not count: the neighbour's nose is more than
    /// <see cref="RowAnchorNoseToleranceDeg"/> off the mover's, or the slide comes closer than
    /// <see cref="RowAnchorMinFt"/> — as it does for a neighbour on the push line, which it overlaps. Measured in a frame
    /// on the tow's start, so the figure depends on its inputs alone and the same inputs always give the same figure
    /// (<see cref="TugRowClearances"/>).
    /// </summary>
    /// <param name="anchor">Where the tow began and its first move's kind.</param>
    /// <param name="mover">The towed aircraft's dimensions.</param>
    /// <param name="neighbourPose">Where the neighbour stands, with its nose.</param>
    /// <param name="neighbour">The neighbour's dimensions.</param>
    /// <returns>The row clearance, feet, or null when it does not count.</returns>
    internal static double? RowClearanceFt(TugRowAnchor anchor, AircraftFootprint mover, PushbackPose neighbourPose, AircraftFootprint neighbour)
    {
        PushbackPose start = anchor.TowStartPose;
        if (new TrueHeading(start.NoseTrueDeg).AbsAngleTo(new TrueHeading(neighbourPose.NoseTrueDeg)) > RowAnchorNoseToleranceDeg)
        {
            return null;
        }

        var frame = new GroundOutlineFrame(start.Position);
        var moverSize = GroundOutlineSize.Of(mover, towedNoseFirst: false);
        var neighbourSize = GroundOutlineSize.Of(neighbour, towedNoseFirst: false);
        OutlinePoint neighbourCentre = frame.ToLocal(neighbourPose.Position);
        var neighbourOutline = GroundOutline.At(neighbourCentre, neighbourPose.NoseTrueDeg, neighbourSize);
        double slideRad = (anchor.FirstKind == PushbackLegKind.Push ? start.NoseTrueDeg + 180.0 : start.NoseTrueDeg) * Math.PI / 180.0;
        var slideStep = new OutlinePoint(Math.Sin(slideRad), Math.Cos(slideRad));
        OutlinePoint origin = frame.ToLocal(start.Position);
        OutlinePoint toNeighbour = neighbourCentre - origin;
        double abeamFt = Math.Max(0.0, (toNeighbour.EastFt * slideStep.EastFt) + (toNeighbour.NorthFt * slideStep.NorthFt));
        double reachFt = moverSize.ReachFt + neighbourSize.ReachFt;
        double slideFt = abeamFt + reachFt;
        int steps = (int)Math.Ceiling(slideFt / RowSlideStepFt);
        double leastFt = double.MaxValue;
        for (int i = 0; i <= steps; i++)
        {
            OutlinePoint centre = origin + (Math.Min(i * RowSlideStepFt, slideFt) * slideStep);
            if ((OutlinePoint.Distance(centre, neighbourCentre) - reachFt) >= leastFt)
            {
                continue;
            }

            leastFt = Math.Min(leastFt, GroundOutline.Clearance(GroundOutline.At(centre, start.NoseTrueDeg, moverSize), neighbourOutline));
            if (leastFt < RowAnchorMinFt)
            {
                return null;
            }
        }

        return leastFt;
    }
}
