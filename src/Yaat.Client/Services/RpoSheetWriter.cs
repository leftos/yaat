using ClosedXML.Excel;
using Yaat.Sim.Authoring;

namespace Yaat.Client.Services;

/// <summary>
/// Writes the Excel RPO sheet workbook <see cref="RpoSheet"/> builds: the summary sheet first, then one sheet per scenario
/// in the given order. Arrivals run down columns A-F and departures down H-M of each scenario sheet, column G is a
/// three-wide gap, and rows 1-4 stay frozen. Every column width is set explicitly, never measured from text.
/// </summary>
public static class RpoSheetWriter
{
    private const int HeaderRow = 3;

    private const int LabelRow = 4;

    private const int FirstDataRow = 5;

    private const int FirstArrivalColumn = 1;

    private const int FirstDepartureColumn = 8;

    private const int PrimaryApproachColumn = 6;

    private const int GapColumn = 7;

    private const double GapColumnWidth = 3;

    private const int FrozenRows = 4;

    private const string ArrivalLabel = "ARR";

    private const string DepartureLabel = "DEP";

    private static readonly string[] SummaryHeaders =
    [
        "Scenario",
        "Airport",
        "Min Rating",
        "Auto Delete",
        "Primary Approach",
        "Student Position",
        "ARR",
        "DEP",
    ];

    private static readonly double[] SummaryWidths = [34, 10, 12, 12, 22, 22, 6, 6];

    private static readonly string[] AircraftHeaders = ["Time", "Callsign", "Type", "Parking", "Route", "Notes"];

    private static readonly double[] AircraftWidths = [10, 12, 8, 13, 55, 30];

    private static readonly XLColor VfrColour = XLColor.FromArgb(0, 100, 180);

    /// <summary>Writes one workbook holding every sheet, saving it at <paramref name="path"/>.</summary>
    /// <param name="sheets">The sheets, in workbook order; the summary sheet is added before them.</param>
    /// <param name="path">The .xlsx file to write.</param>
    /// <exception cref="ArgumentNullException"><paramref name="sheets"/> or one of its sheets is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="path"/> is null, empty or whitespace.</exception>
    public static void Write(IReadOnlyList<RpoSheetModel> sheets, string path)
    {
        ArgumentNullException.ThrowIfNull(sheets);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        foreach (RpoSheetModel sheet in sheets)
        {
            ArgumentNullException.ThrowIfNull(sheet);
        }

        using var workbook = new XLWorkbook();
        WriteSummarySheet(workbook.AddWorksheet(RpoSheet.SummarySheetName), sheets);
        foreach (RpoSheetModel sheet in sheets)
        {
            WriteScenarioSheet(workbook.AddWorksheet(sheet.Name), sheet);
        }

        workbook.SaveAs(path);
    }

    private static void WriteSummarySheet(IXLWorksheet sheet, IReadOnlyList<RpoSheetModel> models)
    {
        for (int i = 0; i < SummaryHeaders.Length; i++)
        {
            SetBold(sheet.Cell(1, i + 1), SummaryHeaders[i]);
        }

        for (int i = 0; i < models.Count; i++)
        {
            RpoSummaryRow row = models[i].Summary;
            int rowNumber = i + 2;
            sheet.Cell(rowNumber, 1).Value = row.Scenario;
            sheet.Cell(rowNumber, 2).Value = row.Airport;
            sheet.Cell(rowNumber, 3).Value = row.MinimumRating;
            sheet.Cell(rowNumber, 4).Value = row.AutoDelete;
            sheet.Cell(rowNumber, 5).Value = row.PrimaryApproach;
            sheet.Cell(rowNumber, 6).Value = row.StudentPosition;
            sheet.Cell(rowNumber, 7).Value = row.ArrivalCount;
            sheet.Cell(rowNumber, 8).Value = row.DepartureCount;
        }

        SetWidths(sheet, 1, SummaryWidths);
    }

    private static void WriteScenarioSheet(IXLWorksheet sheet, RpoSheetModel model)
    {
        SetBold(sheet.Cell(1, 1), model.Summary.Scenario);
        string primaryApproach = model.Summary.PrimaryApproach;
        if (primaryApproach.Length > 0)
        {
            sheet.Cell(1, PrimaryApproachColumn).Value = primaryApproach;
        }

        for (int i = 0; i < AircraftHeaders.Length; i++)
        {
            SetBold(sheet.Cell(HeaderRow, FirstArrivalColumn + i), AircraftHeaders[i]);
            SetBold(sheet.Cell(HeaderRow, FirstDepartureColumn + i), AircraftHeaders[i]);
        }

        SetWidths(sheet, FirstArrivalColumn, AircraftWidths);
        SetWidths(sheet, FirstDepartureColumn, AircraftWidths);
        sheet.Column(GapColumn).Width = GapColumnWidth;
        SetLabel(sheet.Cell(LabelRow, FirstArrivalColumn + 1), ArrivalLabel, XLColor.LightSkyBlue);
        SetLabel(sheet.Cell(LabelRow, FirstDepartureColumn + 1), DepartureLabel, XLColor.Salmon);

        for (int i = 0; i < model.Arrivals.Count; i++)
        {
            WriteAircraftRow(sheet, FirstDataRow + i, FirstArrivalColumn, model.Arrivals[i]);
        }

        for (int i = 0; i < model.Departures.Count; i++)
        {
            WriteAircraftRow(sheet, FirstDataRow + i, FirstDepartureColumn, model.Departures[i]);
        }

        sheet.SheetView.FreezeRows(FrozenRows);
    }

    private static void WriteAircraftRow(IXLWorksheet sheet, int row, int firstColumn, RpoAircraftRow aircraft)
    {
        IXLCell time = sheet.Cell(row, firstColumn);
        time.Value = aircraft.Time;
        time.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        IXLCell callsign = sheet.Cell(row, firstColumn + 1);
        callsign.Value = aircraft.Callsign;
        callsign.Style.Font.Bold = true;
        callsign.Style.Font.FontColor = CallsignColour(aircraft.FlightRules);
        sheet.Cell(row, firstColumn + 2).Value = aircraft.AircraftType;
        sheet.Cell(row, firstColumn + 3).Value = aircraft.Parking;
        sheet.Cell(row, firstColumn + 4).Value = aircraft.Route;
        sheet.Cell(row, firstColumn + 5).Value = aircraft.Notes;
    }

    private static XLColor CallsignColour(string flightRules) =>
        flightRules switch
        {
            "IFR" => XLColor.Red,
            "VFR" or "SVFR" or "DVFR" => VfrColour,
            _ => XLColor.NoColor,
        };

    private static void SetBold(IXLCell cell, string text)
    {
        cell.Value = text;
        cell.Style.Font.Bold = true;
    }

    private static void SetLabel(IXLCell cell, string text, XLColor colour)
    {
        SetBold(cell, text);
        cell.Style.Font.FontColor = colour;
    }

    private static void SetWidths(IXLWorksheet sheet, int firstColumn, double[] widths)
    {
        for (int i = 0; i < widths.Length; i++)
        {
            sheet.Column(firstColumn + i).Width = widths[i];
        }
    }
}
