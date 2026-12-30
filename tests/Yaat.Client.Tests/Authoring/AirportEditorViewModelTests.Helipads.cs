using System.Text.Json.Nodes;
using Xunit;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Sim.Authoring.AirportMap;

namespace Yaat.Client.Tests.Authoring;

// Helipad flags against parking edits and against the airport's other sidecars.
public sealed partial class AirportEditorViewModelTests
{
    private const string OtherSidecarPath = "src/Yaat.Sim/Data/ARTCCs/ZOA/Airports/a.json";

    [Fact]
    public async Task HelipadFlag_ParkingRenamed_IsNotWritten()
    {
        string checkout = FilletCheckout("");
        using AirportEditorViewModel vm = await OpenOakWithCheckoutAsync(new FakeAirportEditorPrompts(), checkout);
        SelectParking(vm);
        vm.SetHelipadFlag(FeatureName(vm.SelectedFeature!)!, true);

        RenameSelected(vm, "H2");

        Assert.False(vm.HasUnwrittenSidecarChanges);
        Assert.False(vm.IsSelectedParkingHelipad);
        Assert.True(await vm.WriteSidecarNowAsync());
        Assert.Null(OakHelipads(checkout));
    }

    [Fact]
    public async Task HelipadFlag_ParkingDeleted_IsNotWritten()
    {
        string checkout = FilletCheckout("");
        using AirportEditorViewModel vm = await OpenOakWithCheckoutAsync(new FakeAirportEditorPrompts(), checkout);
        SelectParking(vm);
        vm.SetHelipadFlag(FeatureName(vm.SelectedFeature!)!, true);

        vm.DeleteSelectedCommand.Execute(null);

        Assert.False(vm.HasUnwrittenSidecarChanges);
        Assert.False(vm.WriteSidecarCommand.CanExecute(null));
        Assert.True(await vm.WriteSidecarNowAsync());
        Assert.Null(OakHelipads(checkout));
    }

    [Fact]
    public async Task HelipadFlag_ParkingRenamedAwayAndBack_StaysDropped()
    {
        string checkout = FilletCheckout("");
        using AirportEditorViewModel vm = await OpenOakWithCheckoutAsync(new FakeAirportEditorPrompts(), checkout);
        string stand = SelectParking(vm);
        vm.SetHelipadFlag(FeatureName(vm.SelectedFeature!)!, true);

        RenameSelected(vm, "H2");
        RenameSelected(vm, stand);

        Assert.False(vm.IsSelectedParkingHelipad);
        Assert.True(await vm.WriteSidecarNowAsync());
        Assert.Null(OakHelipads(checkout));
    }

    [Fact]
    public async Task HelipadUnflag_ParkingDeleted_LeavesTheFilesEntry()
    {
        string stand = FirstParkingName();
        string checkout = FilletCheckout($", \"helipads\": [\"{stand}\"]");
        using AirportEditorViewModel vm = await OpenOakWithCheckoutAsync(new FakeAirportEditorPrompts(), checkout);
        SelectParking(vm);
        vm.SetHelipadFlag(FeatureName(vm.SelectedFeature!)!, false);

        vm.DeleteSelectedCommand.Execute(null);

        Assert.False(vm.HasUnwrittenSidecarChanges);
        Assert.True(await vm.WriteSidecarNowAsync());
        Assert.Equal([stand], OakHelipads(checkout));
    }

    [Fact]
    public async Task HelipadFlag_ListedInAnotherSidecar_IsShown_AndNamed_AndNotCopied()
    {
        string stand = FirstParkingName();
        string checkout = FilletCheckout("");
        string other = WriteOtherSidecar(checkout, stand);
        string otherText = File.ReadAllText(other);
        using AirportEditorViewModel vm = await OpenOakWithCheckoutAsync(new FakeAirportEditorPrompts(), checkout);
        SelectParking(vm);

        Assert.True(vm.IsSelectedParkingHelipad);
        Assert.Equal(
            $"{stand} is flagged as a helipad, so it is never arrival parking and cannot be tagged.\n"
                + $"{stand} is also listed in {OtherSidecarPath}, which still applies; edit it there.",
            vm.GateAreaPanel!.Refusal
        );
        vm.SetHelipadFlag(FeatureName(vm.SelectedFeature!)!, false);
        vm.SetHelipadFlag(FeatureName(vm.SelectedFeature!)!, true);
        Assert.False(vm.HasUnwrittenSidecarChanges);

        string second = SelectSecondParking(vm);
        vm.SetHelipadFlag(FeatureName(vm.SelectedFeature!)!, true);
        Assert.True(await vm.WriteSidecarNowAsync());

        Assert.Equal([second], OakHelipads(checkout));
        Assert.Equal(otherText, File.ReadAllText(other));
    }

    [Fact]
    public async Task HelipadUnflag_AlsoListedInAnotherSidecar_SaysSo_AndStaysFlagged()
    {
        string stand = FirstParkingName();
        string checkout = FilletCheckout($", \"helipads\": [\"{stand}\"]");
        WriteOtherSidecar(checkout, stand);
        using AirportEditorViewModel vm = await OpenOakWithCheckoutAsync(new FakeAirportEditorPrompts(), checkout);
        SelectParking(vm);

        vm.SetHelipadFlag(FeatureName(vm.SelectedFeature!)!, false);
        Assert.True(await vm.WriteSidecarNowAsync());

        Assert.Empty(OakHelipads(checkout) ?? []);
        Assert.Contains($"{stand} is also listed in {OtherSidecarPath}, which still applies; edit it there.", vm.StatusText);
        Assert.True(vm.IsSelectedParkingHelipad);
    }

    private static void RenameSelected(AirportEditorViewModel vm, string name)
    {
        AirportEditorPropertyEditor editor = EditorOf(vm, "name");
        editor.Text = name;
        editor.Commit();
        Assert.Null(editor.Error);
    }

    // The upper-cased name of the parking SelectParking selects, read before any editor is open.
    private static string FirstParkingName() => ParkingNames(AirportMapDocument.Read(AirportEditorTestFolder.OakText)).First();

    private static IEnumerable<string> ParkingNames(AirportMapDocument document) =>
        document
            .Features.Where(f => f.FeatureType == "parking")
            .Select(f => FeatureName(f)?.Trim().ToUpperInvariant())
            .Where(name => !string.IsNullOrEmpty(name))
            .Select(name => name!);

    private static string SelectSecondParking(AirportEditorViewModel vm)
    {
        AirportMapDocument document = vm.Document!;
        string name = ParkingNames(document).Skip(1).First();
        vm.SelectedFeatureIndex = Enumerable
            .Range(0, document.Features.Count)
            .First(i => (document.Features[i].FeatureType == "parking") && (FeatureName(document.Features[i])?.Trim().ToUpperInvariant() == name));
        return name;
    }

    private static string WriteOtherSidecar(string checkout, string stand)
    {
        string path = Path.Combine(checkout, OtherSidecarPath);
        File.WriteAllText(path, $"{{\n  \"airportId\": \"KOAK\",\n  \"helipads\": [\"{stand}\"]\n}}\n");
        return path;
    }

    // The target sidecar's helipads, or null without the key.
    private static List<string>? OakHelipads(string checkout)
    {
        string path = Path.Combine(checkout, "src", "Yaat.Sim", "Data", "ARTCCs", "ZOA", "Airports", "oak.json");
        return JsonNode.Parse(File.ReadAllText(path))!["helipads"]?.AsArray().Select(n => n!.GetValue<string>()).ToList();
    }
}
