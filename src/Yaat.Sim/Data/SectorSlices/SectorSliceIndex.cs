namespace Yaat.Sim.Data.SectorSlices;

internal sealed class SectorSliceIndexFile
{
    public List<SectorSliceIndexArea>? Areas { get; set; }
}

internal sealed class SectorSliceIndexArea
{
    public string? Name { get; set; }
    public string? Kind { get; set; }
    public string? DefaultFlow { get; set; }
    public List<SectorSliceIndexFlowRule>? FlowRules { get; set; }
    public List<SectorSliceIndexSector>? Sectors { get; set; }
}

internal sealed class SectorSliceIndexFlowRule
{
    public string? Flow { get; set; }
    public string? Airport { get; set; }
    public string? On { get; set; }
    public List<string>? Runways { get; set; }
}

internal sealed class SectorSliceIndexSector
{
    public string? Name { get; set; }
    public SectorSliceIndexOwner? Owner { get; set; }
    public string? Shape { get; set; }
    public Dictionary<string, string?>? Shapes { get; set; }
}

internal sealed class SectorSliceIndexOwner
{
    public string? Facility { get; set; }
    public string? PositionId { get; set; }
}
