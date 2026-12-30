using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json.Nodes;
using Xunit;
using Yaat.Client.Services;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Sim;
using Yaat.Sim.Authoring.AirportMap;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Testing;

namespace Yaat.Client.Tests.Authoring;

/// <summary>
/// The Airport Editor's view model keeps the open map when an open fails, shows why, and selects a raw feature by index.
/// </summary>
public sealed partial class AirportEditorViewModelTests : IDisposable
{
    private readonly AirportEditorTestFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private const string EmptyMap = """{"type":"FeatureCollection","features":[]}""";

    private static readonly string CmhText = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "CMH.geojson"));

    private static readonly ImmutableArray<MapPosition> Line = [new(-122.2, 37.7), new(-122.21, 37.71)];

    private static readonly ImmutableArray<MapPosition> Point = [new(-122.2, 37.7)];

    [Fact]
    public async Task TheAutoName_OnAnEmptyMap_IsEachTypesPrefixAndOne()
    {
        string path = _folder.WriteFile("empty.geojson", EmptyMap);
        using var vm = new AirportEditorViewModel(_folder.Loader(), new FakeAirportEditorPrompts(), NoAirportImagery.Instance, null);
        await vm.OpenFilePathAsync(path);

        vm.AddFeature("taxiway", Line);
        vm.AddFeature("runway", Line);
        vm.AddFeature("parking", Point);
        vm.AddFeature("spot", Point);
        vm.AddFeature("helipad", Point);

        Assert.Equal(["TWY1", "RWY1", "PARK1", "SPOT1", "HELI1"], vm.Document!.Features.Select(FeatureName));
    }

    [Fact]
    public async Task TheAutoName_TakesTheLowestUnusedNumber_IgnoringCase_AndANonNumericSuffixDoesNotCount()
    {
        string numbered = _folder.WriteFile("numbered.geojson", MapOfTaxiways("TWY1", "twy3"));
        string lettered = _folder.WriteFile("lettered.geojson", MapOfTaxiways("TWYA"));
        using var vm = new AirportEditorViewModel(_folder.Loader(), new FakeAirportEditorPrompts(), NoAirportImagery.Instance, null);
        await vm.OpenFilePathAsync(numbered);

        vm.AddFeature("taxiway", Line);

        Assert.Equal("TWY2", FeatureName(vm.Document!.Features[^1]));

        await vm.OpenFilePathAsync(lettered);

        vm.AddFeature("taxiway", Line);

        Assert.Equal("TWY1", FeatureName(vm.Document!.Features[^1]));
    }

    [Fact]
    public async Task TheAutoName_SkipsNoNumberForTwy0_AndCountsTwy01AsOne()
    {
        string zero = _folder.WriteFile("zero.geojson", MapOfTaxiways("TWY0"));
        string padded = _folder.WriteFile("padded.geojson", MapOfTaxiways("TWY01"));
        using var vm = new AirportEditorViewModel(_folder.Loader(), new FakeAirportEditorPrompts(), NoAirportImagery.Instance, null);
        await vm.OpenFilePathAsync(zero);

        vm.AddFeature("taxiway", Line);

        Assert.Equal("TWY1", FeatureName(vm.Document!.Features[^1]));

        await vm.OpenFilePathAsync(padded);

        vm.AddFeature("taxiway", Line);

        Assert.Equal("TWY2", FeatureName(vm.Document!.Features[^1]));
    }

    [Fact]
    public async Task CommittingATaxiway_AddsItLastSelected_AndOneUndoRemovesIt_InTheSameMode()
    {
        string oak = _folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText);
        using var vm = new AirportEditorViewModel(_folder.Loader(), new FakeAirportEditorPrompts(), NoAirportImagery.Instance, null);
        await vm.OpenFilePathAsync(oak);
        vm.PickMode(AirportEditorMode.DrawTaxiway);
        AirportMapDocument opened = vm.Document!;
        int count = opened.Features.Count;

        vm.AddFeature("taxiway", Line);

        Assert.Equal(count + 1, vm.Document!.Features.Count);
        MapFeature added = vm.Document.Features[count];
        Assert.Equal("taxiway", added.FeatureType);
        Assert.Equal("LineString", added.GeometryType);
        Assert.Equal<MapPosition>(Line, added.Coordinates);
        Assert.Equal("TWY1", FeatureName(added));
        Assert.Equal(count, vm.SelectedFeatureIndex);
        Assert.Null(vm.SelectedVertexIndex);
        Assert.Equal("Undo Draw taxiway", vm.UndoDescription);
        Assert.Equal(AirportEditorMode.DrawTaxiway, vm.Mode);

        vm.UndoCommand.Execute(null);

        Assert.Same(opened, vm.Document);
        Assert.Null(vm.SelectedFeatureIndex);
        Assert.Equal(AirportEditorMode.DrawTaxiway, vm.Mode);
    }

    [Fact]
    public async Task EscWithNoDrawing_ReturnsToSelect_AndPickingAModeOrOpeningAMap_CancelsTheDrawing()
    {
        string oak = _folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText);
        using var vm = new AirportEditorViewModel(_folder.Loader(), new FakeAirportEditorPrompts(), NoAirportImagery.Instance, null);
        int cancels = 0;
        vm.DrawingCancelRequested += (_, _) => cancels++;
        Assert.Equal(AirportEditorMode.Select, vm.Mode);
        Assert.False(vm.ReturnToSelect());

        await vm.OpenFilePathAsync(oak);

        Assert.Equal(1, cancels);

        vm.PickMode(AirportEditorMode.DrawRunway);

        Assert.Equal(2, cancels);
        Assert.Equal(AirportEditorMode.DrawRunway, vm.Mode);

        vm.PickMode(AirportEditorMode.DrawRunway);

        Assert.Equal(3, cancels);
        Assert.True(vm.ReturnToSelect());
        Assert.Equal(AirportEditorMode.Select, vm.Mode);

        vm.PickMode(AirportEditorMode.PlaceSpot);

        Assert.Equal(4, cancels);
        Assert.Equal(AirportEditorMode.PlaceSpot, vm.Mode);
    }

    private static string? FeatureName(MapFeature feature) => feature.CloneProperties()?["name"]?.GetValue<string>();

    private static string MapOfTaxiways(params string[] names) =>
        "{\"type\":\"FeatureCollection\",\"features\":["
        + string.Join(
            ",",
            names.Select(name =>
                "{\"type\":\"Feature\",\"properties\":{\"type\":\"taxiway\",\"name\":\""
                + name
                + "\"},"
                + "\"geometry\":{\"type\":\"LineString\",\"coordinates\":[[-122.2,37.7],[-122.21,37.71]]}}"
            )
        )
        + "]}";

    [Fact]
    public async Task AFailedOpen_KeepsThePreviousDocument_AndShowsItsMessage()
    {
        string oak = _folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText);
        string broken = _folder.WriteFile("broken.geojson", "this is not JSON");
        using var vm = new AirportEditorViewModel(_folder.Loader(), new FakeAirportEditorPrompts(), NoAirportImagery.Instance, null);
        await vm.OpenFilePathAsync(oak);
        AirportMapDocument? document = vm.Document;
        Assert.Equal(AirportEditorTestFolder.OakFeatureCount, document?.Features.Count);
        Assert.Equal($"Opened {oak}: {AirportEditorTestFolder.OakFeatureCount} features.", vm.StatusText);

        await vm.OpenFilePathAsync(broken);

        Assert.Same(document, vm.Document);
        Assert.Equal(oak, vm.SourceLabel);
        Assert.Equal($"Couldn't read {broken}: {AirportEditorTestFolder.NotJsonReaderMessage}", vm.StatusText);

        string missing = Path.Combine(_folder.Root, "missing.geojson");
        await vm.OpenFilePathAsync(missing);

        Assert.Same(document, vm.Document);
        Assert.Equal($"File not found: {missing}", vm.StatusText);
    }

    [Fact]
    public async Task Selecting_AFeature_ExposesIt_AndOpeningAnotherMapClearsTheSelection()
    {
        string oak = _folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText);
        string other = _folder.WriteFile(Path.Combine("other", "oak.geojson"), AirportEditorTestFolder.OakText);
        var prompts = new FakeAirportEditorPrompts { File = oak, Folder = Path.GetDirectoryName(other) };
        using var vm = new AirportEditorViewModel(_folder.Loader(), prompts, NoAirportImagery.Instance, null);
        await vm.OpenFileCommand.ExecuteAsync(null);
        Assert.Null(vm.SelectedFeature);

        vm.SelectedFeatureIndex = 3;

        Assert.Same(vm.Document!.Features[3], vm.SelectedFeature);

        await vm.OpenFolderCommand.ExecuteAsync(null);

        Assert.Equal(other, vm.SourceLabel);
        Assert.Null(vm.SelectedFeatureIndex);
        Assert.Null(vm.SelectedFeature);
    }

    [Fact]
    public async Task SelectionRows_AreEmpty_WithNothingSelected()
    {
        string oak = _folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText);
        using var vm = new AirportEditorViewModel(_folder.Loader(), new FakeAirportEditorPrompts(), NoAirportImagery.Instance, null);
        Assert.Empty(vm.SelectionRows);

        await vm.OpenFilePathAsync(oak);

        Assert.Empty(vm.SelectionRows);
    }

    [Fact]
    public async Task SelectionRows_ForATaxiway_ListItsFeatureTypeGeometryAndPositions_ThenItsPropertiesInKeyOrder()
    {
        string oak = _folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText);
        using var vm = new AirportEditorViewModel(_folder.Loader(), new FakeAirportEditorPrompts(), NoAirportImagery.Instance, null);
        await vm.OpenFilePathAsync(oak);
        int index = FirstTaxiway(vm.Document!);
        MapFeature taxiway = vm.Document!.Features[index];

        vm.SelectedFeatureIndex = index;

        AirportEditorPropertyRow[] expected =
        [
            new("Feature", $"{index + 1} of {AirportEditorTestFolder.OakFeatureCount}"),
            new("Type", "taxiway"),
            new("Geometry", "LineString"),
            new("Positions", taxiway.Coordinates.Length.ToString(CultureInfo.InvariantCulture)),
            new("circular", "false"),
            new("name", "W"),
            new("type", "taxiway"),
        ];
        Assert.Equal(expected, vm.SelectionRows);
    }

    [Fact]
    public async Task SelectionRows_ForASelectedVertex_AddItsNumberAndPosition_AfterThePositionsCount()
    {
        string oak = _folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText);
        using var vm = new AirportEditorViewModel(_folder.Loader(), new FakeAirportEditorPrompts(), NoAirportImagery.Instance, null);
        await vm.OpenFilePathAsync(oak);
        int index = FirstTaxiway(vm.Document!);
        MapFeature taxiway = vm.Document!.Features[index];
        MapPosition vertex = taxiway.Coordinates[1];

        vm.SelectedFeatureIndex = index;
        vm.SelectedVertexIndex = 1;

        Assert.Equal("Positions", vm.SelectionRows[3].Name);
        Assert.Equal(new AirportEditorPropertyRow("Vertex", $"2 of {taxiway.Coordinates.Length}"), vm.SelectionRows[4]);
        string position = string.Create(CultureInfo.InvariantCulture, $"{vertex.Lat:F7}, {vertex.Lon:F7}");
        Assert.Equal(new AirportEditorPropertyRow("Position", position), vm.SelectionRows[5]);
        Assert.Equal("circular", vm.SelectionRows[6].Name);
    }

    [Fact]
    public async Task TheSelectedVertex_IsClearedByAnotherFeature_AndByANewDocument_ButNotByTheSameFeatureAgain()
    {
        string oak = _folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText);
        string other = _folder.WriteFile(Path.Combine("other", "oak.geojson"), AirportEditorTestFolder.OakText);
        var prompts = new FakeAirportEditorPrompts { File = oak, Folder = Path.GetDirectoryName(other) };
        using var vm = new AirportEditorViewModel(_folder.Loader(), prompts, NoAirportImagery.Instance, null);
        await vm.OpenFileCommand.ExecuteAsync(null);
        int index = FirstTaxiway(vm.Document!);
        vm.SelectedFeatureIndex = index;
        vm.SelectedVertexIndex = 1;

        vm.SelectedFeatureIndex = index;
        Assert.Equal(1, vm.SelectedVertexIndex);

        vm.SelectedFeatureIndex = index + 1;
        Assert.Null(vm.SelectedVertexIndex);

        vm.SelectedFeatureIndex = index;
        vm.SelectedVertexIndex = 1;
        await vm.OpenFolderCommand.ExecuteAsync(null);

        Assert.Null(vm.SelectedFeatureIndex);
        Assert.Null(vm.SelectedVertexIndex);
        Assert.Empty(vm.SelectionRows);
    }

    [Fact]
    public async Task ASecondOpen_CancelsTheFirst_AndDropsItsOutcome()
    {
        var gate = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        AirportLayoutDownloader downloader = _folder.GatedDownloader(_ =>
        {
            reached.TrySetResult();
            return gate.Task;
        });
        string oak = _folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText);
        using var vm = new AirportEditorViewModel(
            new AirportMapSourceLoader(downloader),
            new FakeAirportEditorPrompts(),
            NoAirportImagery.Instance,
            null
        );

        Task first = vm.OpenAirportAsync("KOAK");
        await reached.Task;
        await vm.OpenFilePathAsync(oak);
        AirportMapDocument? second = vm.Document;
        gate.SetResult(StubMapHandler.Ok(AirportEditorTestFolder.OakText));
        await first;

        Assert.Same(second, vm.Document);
        Assert.Equal(oak, vm.SourceLabel);
        Assert.Equal($"Opened {oak}: {AirportEditorTestFolder.OakFeatureCount} features.", vm.StatusText);
    }

    [Fact]
    public async Task Dispose_DropsAnOpenInFlight()
    {
        var gate = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        AirportLayoutDownloader downloader = _folder.GatedDownloader(_ =>
        {
            reached.TrySetResult();
            return gate.Task;
        });
        var vm = new AirportEditorViewModel(new AirportMapSourceLoader(downloader), new FakeAirportEditorPrompts(), NoAirportImagery.Instance, null);

        Task open = vm.OpenAirportAsync("KOAK");
        await reached.Task;
        vm.Dispose();
        gate.SetResult(StubMapHandler.Ok(AirportEditorTestFolder.OakText));
        await open;

        Assert.Null(vm.Document);
        Assert.Equal("", vm.SourceLabel);
        Assert.Equal("", vm.StatusText);
    }

    [Fact]
    public async Task DeleteFeature_ThenUndo_RestoresTheDocument_AndRedoDeletesAgain()
    {
        using AirportEditorViewModel vm = await OpenOakAsync();
        AirportMapDocument opened = vm.Document!;
        Assert.False(vm.IsDirty);
        Assert.False(vm.UndoCommand.CanExecute(null));
        Assert.False(vm.RedoCommand.CanExecute(null));
        vm.SelectedFeatureIndex = 3;

        vm.DeleteSelectedCommand.Execute(null);

        Assert.Equal(AirportEditorTestFolder.OakFeatureCount - 1, vm.Document!.Features.Count);
        Assert.True(vm.IsDirty);
        Assert.True(vm.UndoCommand.CanExecute(null));
        Assert.Equal("Undo Delete feature", vm.UndoDescription);
        Assert.Null(vm.SelectedFeatureIndex);

        vm.UndoCommand.Execute(null);

        Assert.Same(opened, vm.Document);
        Assert.False(vm.IsDirty);
        Assert.False(vm.UndoCommand.CanExecute(null));
        Assert.True(vm.RedoCommand.CanExecute(null));
        Assert.Null(vm.UndoDescription);
        Assert.Equal("Redo Delete feature", vm.RedoDescription);

        vm.RedoCommand.Execute(null);

        Assert.Equal(AirportEditorTestFolder.OakFeatureCount - 1, vm.Document!.Features.Count);
        Assert.DoesNotContain(opened.Features[3], vm.Document!.Features);
        Assert.True(vm.IsDirty);
        Assert.False(vm.RedoCommand.CanExecute(null));
        Assert.Null(vm.RedoDescription);
    }

    [Fact]
    public async Task DeleteVertex_OnALineAtItsMinimum_IsDisabled()
    {
        using AirportEditorViewModel vm = await OpenOakAsync();
        Assert.False(vm.DeleteSelectedCommand.CanExecute(null));
        int index = FirstTaxiway(vm.Document!);
        while (vm.Document!.Features[index].Coordinates.Length > 2)
        {
            vm.ApplyEdit("Delete vertex", d => MapEdits.DeleteVertex(d, index, 0));
        }

        vm.SelectedFeatureIndex = index;
        vm.SelectedVertexIndex = 0;

        Assert.False(vm.DeleteSelectedCommand.CanExecute(null));
        vm.DeleteSelectedCommand.Execute(null);
        Assert.Equal(2, vm.Document!.Features[index].Coordinates.Length);
        Assert.Equal(AirportEditorTestFolder.OakFeatureCount, vm.Document!.Features.Count);

        vm.SelectedVertexIndex = null;

        Assert.True(vm.DeleteSelectedCommand.CanExecute(null));
    }

    [Fact]
    public async Task DeleteVertex_RemovesOnlyThatVertex_AndKeepsTheFeatureSelected()
    {
        using AirportEditorViewModel vm = await OpenOakAsync();
        AirportMapDocument opened = vm.Document!;
        int index = FirstTaxiway(opened);
        MapFeature taxiway = opened.Features[index];
        Assert.True(taxiway.Coordinates.Length > 2);
        vm.SelectedFeatureIndex = index;
        vm.SelectedVertexIndex = 1;
        Assert.True(vm.DeleteSelectedCommand.CanExecute(null));

        vm.DeleteSelectedCommand.Execute(null);

        Assert.Equal(taxiway.Coordinates.RemoveAt(1), vm.Document!.Features[index].Coordinates);
        Assert.Equal(opened.Features.Count, vm.Document!.Features.Count);
        for (int i = 0; i < opened.Features.Count; i++)
        {
            if (i != index)
            {
                Assert.Same(opened.Features[i], vm.Document!.Features[i]);
            }
        }

        Assert.Equal(index, vm.SelectedFeatureIndex);
        Assert.Null(vm.SelectedVertexIndex);
        Assert.Same(vm.Document!.Features[index], vm.SelectedFeature);
        Assert.Equal("Undo Delete vertex", vm.UndoDescription);
    }

    [Fact]
    public async Task Redo_OfADelete_ClearsTheSelectionOfTheDeletedFeature()
    {
        using AirportEditorViewModel vm = await OpenOakAsync();
        AirportMapDocument opened = vm.Document!;
        vm.SelectedFeatureIndex = 3;
        vm.DeleteSelectedCommand.Execute(null);
        vm.UndoCommand.Execute(null);
        vm.SelectedFeatureIndex = 3;

        vm.RedoCommand.Execute(null);

        Assert.Null(vm.SelectedFeatureIndex);
        Assert.Null(vm.SelectedFeature);
        Assert.Empty(vm.SelectionRows);

        vm.UndoCommand.Execute(null);
        vm.SelectedFeatureIndex = 5;

        vm.RedoCommand.Execute(null);

        Assert.Equal(4, vm.SelectedFeatureIndex);
        Assert.Same(opened.Features[5], vm.SelectedFeature);
    }

    [Fact]
    public async Task Open_ClearsTheUndoStack()
    {
        string oak = _folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText);
        using var vm = new AirportEditorViewModel(_folder.Loader(), new FakeAirportEditorPrompts(), NoAirportImagery.Instance, null);
        await vm.OpenFilePathAsync(oak);
        vm.SelectedFeatureIndex = 3;
        vm.DeleteSelectedCommand.Execute(null);
        vm.SelectedFeatureIndex = 3;
        vm.DeleteSelectedCommand.Execute(null);
        vm.UndoCommand.Execute(null);
        Assert.True(vm.UndoCommand.CanExecute(null));
        Assert.True(vm.RedoCommand.CanExecute(null));

        await vm.OpenFilePathAsync(oak);

        Assert.False(vm.UndoCommand.CanExecute(null));
        Assert.False(vm.RedoCommand.CanExecute(null));
        Assert.Null(vm.UndoDescription);
        Assert.Null(vm.RedoDescription);
        Assert.False(vm.IsDirty);
        Assert.Equal(AirportEditorTestFolder.OakFeatureCount, vm.Document!.Features.Count);
    }

    [Fact]
    public async Task ApplyEdit_ReturningTheSameDocument_RecordsNothing()
    {
        using AirportEditorViewModel vm = await OpenOakAsync();
        AirportMapDocument opened = vm.Document!;
        bool documentChanged = false;
        vm.PropertyChanged += (_, e) => documentChanged |= e.PropertyName == nameof(AirportEditorViewModel.Document);

        vm.ApplyEdit("Nothing", d => d);

        Assert.Same(opened, vm.Document);
        Assert.False(documentChanged);
        Assert.False(vm.UndoCommand.CanExecute(null));
        Assert.Null(vm.UndoDescription);
        Assert.False(vm.IsDirty);
    }

    [Fact]
    public async Task Redo_OfAVertexDelete_ClearsTheVertexSelection_AndKeepsTheFeatureSelected()
    {
        using AirportEditorViewModel vm = await OpenOakAsync();
        int index = FirstTaxiway(vm.Document!);
        vm.SelectedFeatureIndex = index;
        vm.SelectedVertexIndex = 1;
        vm.DeleteSelectedCommand.Execute(null);
        vm.UndoCommand.Execute(null);
        Assert.Equal(index, vm.SelectedFeatureIndex);
        vm.SelectedVertexIndex = 1;

        vm.RedoCommand.Execute(null);

        Assert.Equal(index, vm.SelectedFeatureIndex);
        Assert.Null(vm.SelectedVertexIndex);
        Assert.Same(vm.Document!.Features[index], vm.SelectedFeature);
    }

    [Fact]
    public async Task MoveVertex_ThenUndo_RestoresTheVertex()
    {
        using AirportEditorViewModel vm = await OpenOakAsync();
        AirportMapDocument opened = vm.Document!;
        int index = FirstTaxiway(opened);
        MapPosition was = opened.Features[index].Coordinates[1];
        var to = new MapPosition(was.Lon + 0.0001, was.Lat + 0.0001);
        vm.SelectedFeatureIndex = index;
        vm.SelectedVertexIndex = 1;

        vm.MoveVertex(index, 1, to);

        Assert.Equal(to, vm.Document!.Features[index].Coordinates[1]);
        Assert.Equal("Undo Move vertex", vm.UndoDescription);
        Assert.Equal(index, vm.SelectedFeatureIndex);
        Assert.Equal(1, vm.SelectedVertexIndex);

        vm.UndoCommand.Execute(null);

        Assert.Same(opened, vm.Document);
        Assert.Equal(was, vm.Document!.Features[index].Coordinates[1]);
        Assert.False(vm.UndoCommand.CanExecute(null));
    }

    [Fact]
    public async Task MoveFeature_MovesAPoint_AsOneMoveFeatureStep_AndAMoveToWhereItIsRecordsNothing()
    {
        using AirportEditorViewModel vm = await OpenOakAsync();
        AirportMapDocument opened = vm.Document!;
        int parking = FirstOfType(opened, "parking");
        MapPosition was = opened.Features[parking].Coordinates[0];

        vm.MoveFeature(parking, was);

        Assert.Same(opened, vm.Document);
        Assert.False(vm.UndoCommand.CanExecute(null));

        var to = new MapPosition(was.Lon - 0.0002, was.Lat);
        vm.MoveFeature(parking, to);

        Assert.Equal(to, vm.Document!.Features[parking].Coordinates[0]);
        Assert.Equal("Undo Move feature", vm.UndoDescription);

        vm.UndoCommand.Execute(null);

        Assert.Same(opened, vm.Document);
    }

    [Fact]
    public async Task InsertVertex_OnSegmentK_PutsTheNewVertexAtKPlusOne_AtThePosition()
    {
        using AirportEditorViewModel vm = await OpenOakAsync();
        AirportMapDocument opened = vm.Document!;
        int index = FirstTaxiway(opened);
        MapFeature taxiway = opened.Features[index];
        MapPosition a = taxiway.Coordinates[1];
        MapPosition b = taxiway.Coordinates[2];
        var at = new MapPosition((a.Lon + b.Lon) / 2, (a.Lat + b.Lat) / 2);

        vm.InsertVertex(index, 1, at);

        Assert.Equal(taxiway.Coordinates.Insert(2, at), vm.Document!.Features[index].Coordinates);
        Assert.Equal("Undo Insert vertex", vm.UndoDescription);

        vm.UndoCommand.Execute(null);

        Assert.Same(opened, vm.Document);
    }

    [Fact]
    public async Task SplitTaxiway_AtAnInteriorVertex_YieldsTwoTaxiwaysSharingIt_TheFirstSelected()
    {
        using AirportEditorViewModel vm = await OpenOakAsync();
        AirportMapDocument opened = vm.Document!;
        int index = FirstTaxiway(opened);
        MapFeature taxiway = opened.Features[index];
        vm.SelectedFeatureIndex = index;
        vm.SelectedVertexIndex = 1;
        Assert.True(vm.CanSplitTaxiway(index, 1));

        vm.SplitTaxiway(index, 1);

        Assert.Equal(opened.Features.Count + 1, vm.Document!.Features.Count);
        MapFeature first = vm.Document!.Features[index];
        MapFeature second = vm.Document!.Features[index + 1];
        Assert.Equal([.. taxiway.Coordinates.Take(2)], first.Coordinates);
        Assert.Equal([.. taxiway.Coordinates.Skip(1)], second.Coordinates);
        Assert.Equal(first.Coordinates[^1], second.Coordinates[0]);
        Assert.Equal("taxiway", first.FeatureType);
        Assert.Equal("taxiway", second.FeatureType);
        Assert.Equal(index, vm.SelectedFeatureIndex);
        Assert.Same(first, vm.SelectedFeature);
        Assert.Equal("Undo Split taxiway", vm.UndoDescription);
    }

    [Fact]
    public async Task SplitTaxiwayAt_ASegment_IsOneUndoStep()
    {
        using AirportEditorViewModel vm = await OpenOakAsync();
        AirportMapDocument opened = vm.Document!;
        int index = FirstTaxiway(opened);
        MapFeature taxiway = opened.Features[index];
        MapPosition a = taxiway.Coordinates[0];
        MapPosition b = taxiway.Coordinates[1];
        var at = new MapPosition((a.Lon + b.Lon) / 2, (a.Lat + b.Lat) / 2);
        vm.SelectedFeatureIndex = index;
        Assert.True(vm.CanSplitTaxiwayAt(index, 0, at));

        vm.SplitTaxiwayAt(index, 0, at);

        Assert.Equal(opened.Features.Count + 1, vm.Document!.Features.Count);
        Assert.Equal([a, at], vm.Document!.Features[index].Coordinates);
        Assert.Equal([at, .. taxiway.Coordinates.Skip(1)], vm.Document!.Features[index + 1].Coordinates);
        Assert.Equal(index, vm.SelectedFeatureIndex);
        Assert.Equal("Undo Split taxiway", vm.UndoDescription);

        vm.UndoCommand.Execute(null);

        Assert.Same(opened, vm.Document);
        Assert.False(vm.UndoCommand.CanExecute(null));
    }

    [Fact]
    public async Task Split_IsDisabled_AtAnEndVertex_AndForANonTaxiwayLine()
    {
        using AirportEditorViewModel vm = await OpenOakAsync();
        AirportMapDocument opened = vm.Document!;
        int index = FirstTaxiway(opened);
        int last = opened.Features[index].Coordinates.Length - 1;
        int runway = FirstOfType(opened, "runway");

        Assert.False(vm.CanSplitTaxiway(index, 0));
        Assert.False(vm.CanSplitTaxiway(index, last));
        Assert.False(vm.CanSplitTaxiway(runway, 1));
        Assert.False(vm.CanSplitTaxiwayAt(runway, 0, Middle(opened.Features[runway], 0)));
        Assert.True(vm.CanSplitTaxiwayAt(index, 0, Middle(opened.Features[index], 0)));

        vm.SplitTaxiway(index, 0);
        vm.SplitTaxiwayAt(runway, 0, opened.Features[runway].Coordinates[0]);

        Assert.Same(opened, vm.Document);
        Assert.False(vm.UndoCommand.CanExecute(null));
    }

    [Fact]
    public async Task DeleteVertex_IsDisabled_AtTheLinesMinimumCount_AndDeleteFeatureIsOneStep()
    {
        using AirportEditorViewModel vm = await OpenOakAsync();
        int index = FirstTaxiway(vm.Document!);
        Assert.True(vm.CanDeleteVertex(index, 1));

        vm.DeleteVertex(index, 1);

        Assert.Equal("Undo Delete vertex", vm.UndoDescription);
        while (vm.Document!.Features[index].Coordinates.Length > 2)
        {
            vm.DeleteVertex(index, 0);
        }

        AirportMapDocument atMinimum = vm.Document!;
        Assert.False(vm.CanDeleteVertex(index, 0));

        vm.DeleteVertex(index, 0);

        Assert.Same(atMinimum, vm.Document);

        vm.DeleteFeature(index);

        Assert.Equal(atMinimum.Features.Count - 1, vm.Document!.Features.Count);
        Assert.Equal("Undo Delete feature", vm.UndoDescription);
    }

    [Fact]
    public async Task InsertVertex_AndSplitTaxiwayAt_RefuseAPointOnEitherEndOfTheSegment()
    {
        using AirportEditorViewModel vm = await OpenOakAsync();
        AirportMapDocument opened = vm.Document!;
        int index = FirstTaxiway(opened);
        MapPosition a = opened.Features[index].Coordinates[0];
        MapPosition b = opened.Features[index].Coordinates[1];
        Assert.True(vm.CanInsertVertex(index, 0, Middle(opened.Features[index], 0)));

        Assert.False(vm.CanInsertVertex(index, 0, a));
        Assert.False(vm.CanInsertVertex(index, 0, b));
        Assert.False(vm.CanSplitTaxiwayAt(index, 0, a));
        Assert.False(vm.CanSplitTaxiwayAt(index, 0, b));

        vm.InsertVertex(index, 0, a);
        vm.InsertVertex(index, 0, b);
        vm.SplitTaxiwayAt(index, 0, a);
        vm.SplitTaxiwayAt(index, 0, b);

        Assert.Same(opened, vm.Document);
        Assert.False(vm.UndoCommand.CanExecute(null));
    }

    [Fact]
    public async Task RenamingTwy1ToA_IsOneEditNameStep_AndUndoRestoresTwy1()
    {
        using AirportEditorViewModel vm = await OpenOakAsync();
        vm.AddFeature("taxiway", Line);
        int added = vm.SelectedFeatureIndex!.Value;
        Assert.Equal("TWY1", FeatureName(vm.Document!.Features[added]));
        Assert.Null(vm.SelectionRows.Single(r => r.Name == "Type").Editor);
        AirportEditorPropertyEditor name = EditorOf(vm, "name");

        name.Text = "A";
        name.Commit();

        Assert.Null(name.Error);
        Assert.Equal("A", FeatureName(vm.Document!.Features[added]));
        Assert.Equal("Undo Edit name", vm.UndoDescription);
        Assert.Equal("A", vm.SelectionRows.Single(r => r.Name == "name").Value);

        vm.UndoCommand.Execute(null);

        Assert.Equal("TWY1", FeatureName(vm.Document!.Features[added]));
    }

    [Fact]
    public async Task CancellingAnEdit_RestoresTheText_AndCommitsNothing()
    {
        using AirportEditorViewModel vm = await OpenOakAsync();
        vm.AddFeature("taxiway", Line);
        AirportMapDocument before = vm.Document!;
        AirportEditorPropertyEditor name = EditorOf(vm, "name");

        name.Text = "A";
        name.Cancel();
        name.Commit();

        Assert.Equal("TWY1", name.Text);
        Assert.Same(before, vm.Document);
    }

    [Fact]
    public async Task AHeading_TakesWholeDegreesFrom0To360_AndRefusesTheRest()
    {
        using AirportEditorViewModel vm = await OpenOakAsync();
        vm.AddFeature("parking", Point);
        int added = vm.SelectedFeatureIndex!.Value;
        AirportMapDocument before = vm.Document!;

        foreach (string refused in new[] { "370", "361", "-1", "90.5" })
        {
            Assert.Equal("heading is a whole number from 0 to 360", Refusal(vm, "heading", refused));
            Assert.Same(before, vm.Document);
        }

        foreach ((string typed, long stored) in new[] { ("0", 0L), ("360", 360L), ("090", 90L) })
        {
            Commit(vm, "heading", typed);
            Assert.Equal(stored, vm.Document!.Features[added].CloneProperties()!["heading"]!.GetValue<long>());
        }

        Assert.Equal("Undo Edit heading", vm.UndoDescription);
    }

    [Fact]
    public async Task AnEmptyName_IsRefused()
    {
        using AirportEditorViewModel vm = await OpenOakAsync();
        vm.AddFeature("spot", Point);
        AirportMapDocument before = vm.Document!;
        AirportEditorPropertyEditor name = EditorOf(vm, "name");

        name.Text = "  ";
        name.Commit();

        Assert.Equal("A name cannot be empty", name.Error);
        Assert.Same(before, vm.Document);
    }

    [Fact]
    public async Task ARunwaysThreshold_EditsAsTwoDistances_AndAnythingElseIsRefused()
    {
        using AirportEditorViewModel vm = await OpenOakAsync();
        int runway = FirstOfType(vm.Document!, "runway");
        vm.SelectedFeatureIndex = runway;
        AirportMapDocument before = vm.Document!;
        AirportEditorPropertyEditor threshold = EditorOf(vm, "threshold");

        foreach (string refused in new[] { "abc", "500", "1 - 2 - 3", "-5 - 3" })
        {
            threshold.Text = refused;
            threshold.Commit();
            Assert.Equal("threshold is two distances in feet, end 1 - end 2 (e.g. 0 - 957)", threshold.Error);
            Assert.Same(before, vm.Document);
        }

        foreach ((string typed, string written) in new[] { ("0 - 500", "0 - 500"), ("0.0000001 - 0", "0 - 0"), ("957.25 - 12", "957.25 - 12") })
        {
            Commit(vm, "threshold", typed);
            string stored = vm.Document!.Features[runway].CloneProperties()!["threshold"]!.GetValue<string>();
            Assert.Equal(written, stored);
            string[] ends = stored.Split('-', StringSplitOptions.TrimEntries);
            Assert.Equal(2, ends.Length);
            Assert.All(ends, end => Assert.True(double.TryParse(end, NumberStyles.Float, CultureInfo.InvariantCulture, out double ft) && (ft >= 0)));
        }
    }

    [Fact]
    public async Task ARunwaysOtherKeys_TakeTheirOwnForms()
    {
        using AirportEditorViewModel vm = await OpenOakAsync();
        int runway = vm.Document!.Features.Select((f, i) => (f, i)).First(x => x.f.CloneProperties()?["patternAltitude"] is not null).i;
        vm.SelectedFeatureIndex = runway;
        AirportMapDocument before = vm.Document!;

        Assert.Equal("patternAltitude must be a number", Refusal(vm, "patternAltitude", "high"));
        Assert.Equal("turnoff is left or right", Refusal(vm, "turnoff", "north"));
        Assert.Same(before, vm.Document);

        Commit(vm, "patternAltitude", "1000");
        Commit(vm, "turnoff", "Left");

        JsonObject properties = vm.Document!.Features[runway].CloneProperties()!;
        Assert.Equal(1000, properties["patternAltitude"]!.GetValue<long>());
        Assert.Equal("left", properties["turnoff"]!.GetValue<string>());
        Assert.Equal(
            "noTurnoff is two lists of taxiway names ([[\"A\"], [\"B\"]])",
            AirportEditorPropertyValues.ParseEdit("noTurnoff", "[\"A\"]").Error
        );
        AirportEditorPropertyEdit noTurnoff = AirportEditorPropertyValues.ParseEdit("noTurnoff", """[["A"], []]""");
        Assert.Null(noTurnoff.Error);
        Assert.Equal("""[["A"],[]]""", noTurnoff.Value!.ToJsonString());
    }

    [Fact]
    public async Task AnUnchangedValue_CommitsNothing()
    {
        using AirportEditorViewModel vm = await OpenOakAsync();
        vm.AddFeature("taxiway", Line);
        AirportMapDocument before = vm.Document!;
        string? undo = vm.UndoDescription;
        AirportEditorPropertyEditor name = EditorOf(vm, "name");

        name.Text = "TWY1";
        name.Commit();

        Assert.Same(before, vm.Document);
        Assert.Equal(undo, vm.UndoDescription);
        Assert.Null(name.Error);

        int calls = 0;
        var editor = new AirportEditorPropertyEditor(
            "TWY1",
            _ =>
            {
                calls++;
                return "reached";
            }
        )
        {
            Text = "TWY1",
        };
        editor.Commit();

        Assert.Equal(0, calls);
        Assert.Null(editor.Error);
    }

    [Fact]
    public async Task ACommitTypedAgainstAMapThatHasSinceChanged_IsDropped()
    {
        using AirportEditorViewModel vm = await OpenOakAsync();
        vm.AddFeature("taxiway", Line);
        int added = vm.SelectedFeatureIndex!.Value;
        AirportEditorPropertyEditor name = EditorOf(vm, "name");
        vm.AddFeature("spot", Point);
        AirportMapDocument changed = vm.Document!;

        name.Text = "A";
        name.Commit();

        Assert.Same(changed, vm.Document);
        Assert.Equal("TWY1", FeatureName(vm.Document!.Features[added]));
        Assert.Null(name.Error);
    }

    [Theory]
    [InlineData("threshold", "")]
    [InlineData("threshold", "   ")]
    [InlineData("threshold", "null")]
    [InlineData("threshold", "NULL")]
    [InlineData("turnoff", "")]
    [InlineData("turnoff", "   ")]
    [InlineData("turnoff", "null")]
    [InlineData("turnoff", "NULL")]
    [InlineData("noTurnoff", "")]
    [InlineData("noTurnoff", "   ")]
    [InlineData("noTurnoff", "null")]
    [InlineData("noTurnoff", "NULL")]
    [InlineData("holdShortDistance", "")]
    [InlineData("holdShortDistance", "   ")]
    [InlineData("holdShortDistance", "null")]
    [InlineData("holdShortDistance", "NULL")]
    [InlineData("patternSize", "")]
    [InlineData("patternSize", "   ")]
    [InlineData("patternSize", "null")]
    [InlineData("patternSize", "NULL")]
    [InlineData("patternAltitude", "")]
    [InlineData("patternAltitude", "   ")]
    [InlineData("patternAltitude", "null")]
    [InlineData("patternAltitude", "NULL")]
    public async Task ClearingARunwaysOptionalKey_RemovesIt_AndOneUndoRestoresItsValue(string key, string clearing)
    {
        using AirportEditorViewModel vm = await OpenOakAsync();
        int runway = RunwayNamed(vm.Document!, "28L - 10R");
        vm.SelectedFeatureIndex = runway;
        if (!HasKey(vm.Document!.Features[runway], key))
        {
            Commit(vm, key, (key == "noTurnoff") ? """[["A"], []]""" : "1000");
        }

        AirportMapDocument before = vm.Document!;
        string stored = StoredText(before.Features[runway], key);
        AirportEditorPropertyEditor editor = EditorOf(vm, key);

        editor.Text = clearing;
        editor.Commit();

        Assert.Null(editor.Error);
        Assert.False(HasKey(vm.Document!.Features[runway], key));
        Assert.Equal($"Undo Edit {key}", vm.UndoDescription);

        vm.UndoCommand.Execute(null);

        Assert.Equal(stored, StoredText(vm.Document!.Features[runway], key));
    }

    [Fact]
    public async Task ARunwaysName_StillRefusesClearing()
    {
        using AirportEditorViewModel vm = await OpenOakAsync();
        int runway = RunwayNamed(vm.Document!, "30 - 12");
        vm.SelectedFeatureIndex = runway;
        AirportMapDocument before = vm.Document!;
        string? undo = vm.UndoDescription;
        AirportEditorPropertyEditor name = EditorOf(vm, "name");

        name.Text = "";
        name.Commit();

        Assert.Equal("A name cannot be empty", name.Error);
        Assert.Same(before, vm.Document);
        Assert.Equal(undo, vm.UndoDescription);
    }

    [Fact]
    public async Task ANewRunway_ShowsARowForEverySupportedKey_AndAValueOnAMissingOneIsOneUndoStep()
    {
        using AirportEditorViewModel vm = await OpenOakAsync();
        vm.AddFeature("runway", Line);
        int added = vm.SelectedFeatureIndex!.Value;
        Assert.False(HasKey(vm.Document!.Features[added], "patternAltitude"));

        AirportEditorPropertyRow row = vm.SelectionRows.Single(r => r.Name == "patternAltitude");
        Assert.Equal("null", row.Value);
        Assert.NotNull(row.Editor);

        Commit(vm, "patternAltitude", "1000");

        Assert.Equal(1000, vm.Document!.Features[added].CloneProperties()!["patternAltitude"]!.GetValue<long>());
        Assert.Equal("Undo Edit patternAltitude", vm.UndoDescription);

        vm.UndoCommand.Execute(null);

        Assert.False(HasKey(vm.Document!.Features[added], "patternAltitude"));
    }

    [Fact]
    public async Task AMissingKeysRow_RefusesAnInvalidValue_AndClearingItCommitsNothing()
    {
        using AirportEditorViewModel vm = await OpenOakAsync();
        vm.AddFeature("runway", Line);
        AirportMapDocument before = vm.Document!;
        string? undo = vm.UndoDescription;

        Assert.Equal("patternSize must be a number", Refusal(vm, "patternSize", "tall"));
        Assert.Same(before, vm.Document);

        AirportEditorPropertyEditor missing = EditorOf(vm, "noTurnoff");
        missing.Text = "";
        missing.Commit();

        Assert.Null(missing.Error);
        Assert.Same(before, vm.Document);
        Assert.Equal(undo, vm.UndoDescription);
    }

    [Fact]
    public async Task ARunwayLackingAKey_ShowsItsRowAsNull()
    {
        using AirportEditorViewModel vm = await OpenOakAsync();
        int runway = RunwayNamed(vm.Document!, "30 - 12");
        vm.SelectedFeatureIndex = runway;

        Assert.False(HasKey(vm.Document!.Features[runway], "holdShortDistance"));
        Assert.Equal("null", vm.SelectionRows.Single(r => r.Name == "holdShortDistance").Value);
        Assert.Contains(vm.SelectionRows, row => row.Name == "noTurnoff");
    }

    [Fact]
    public async Task ClearingAKey_LeavesItsRowWhereItWas()
    {
        using AirportEditorViewModel vm = await OpenOakAsync();
        int runway = RunwayNamed(vm.Document!, "28L - 10R");
        vm.SelectedFeatureIndex = runway;
        string[] opened = [.. vm.SelectionRows.Select(row => row.Name)];

        AirportEditorPropertyEditor editor = EditorOf(vm, "patternAltitude");
        editor.Text = "";
        editor.Commit();

        Assert.Null(editor.Error);
        Assert.Equal(opened, vm.SelectionRows.Select(row => row.Name).ToArray());
    }

    [Fact]
    public async Task BlankText_IsStillRefused_OnAParkingHeadingAndATaxiwayCircular()
    {
        using AirportEditorViewModel vm = await OpenOakAsync();
        AirportMapDocument before = vm.Document!;

        vm.SelectedFeatureIndex = FirstOfType(vm.Document!, "parking");
        foreach (string refused in new[] { "", "   " })
        {
            Assert.Equal("heading is a whole number from 0 to 360", Refusal(vm, "heading", refused));
            Assert.Same(before, vm.Document);
        }

        vm.SelectedFeatureIndex = FirstTaxiway(vm.Document!);
        foreach (string refused in new[] { "", "   " })
        {
            Assert.Equal("circular is true or false", Refusal(vm, "circular", refused));
            Assert.Same(before, vm.Document);
        }
    }

    private static int RunwayNamed(AirportMapDocument document, string name) =>
        document.Features.Select((f, i) => (f, i)).First(x => (x.f.FeatureType == "runway") && (FeatureName(x.f) == name)).i;

    private static bool HasKey(MapFeature feature, string key) =>
        (feature.CloneProperties()?.Any(property => string.Equals(property.Key, key, StringComparison.OrdinalIgnoreCase))) == true;

    private static string StoredText(MapFeature feature, string key) =>
        feature.CloneProperties()!.Single(property => string.Equals(property.Key, key, StringComparison.OrdinalIgnoreCase)).Value!.ToJsonString();

    private static AirportEditorPropertyEditor EditorOf(AirportEditorViewModel vm, string key) =>
        vm.SelectionRows.Single(r => r.Name == key).Editor ?? throw new InvalidOperationException($"{key} is not editable");

    private static string? Refusal(AirportEditorViewModel vm, string key, string text)
    {
        AirportEditorPropertyEditor editor = EditorOf(vm, key);
        editor.Text = text;
        editor.Commit();
        return editor.Error;
    }

    private static void Commit(AirportEditorViewModel vm, string key, string text)
    {
        AirportEditorPropertyEditor editor = EditorOf(vm, key);
        editor.Text = text;
        editor.Commit();
        Assert.Null(editor.Error);
    }

    private static MapPosition Middle(MapFeature line, int segment)
    {
        MapPosition a = line.Coordinates[segment];
        MapPosition b = line.Coordinates[segment + 1];
        return new MapPosition((a.Lon + b.Lon) / 2, (a.Lat + b.Lat) / 2);
    }

    [Fact]
    public async Task TheOpenedOutcome_ReportsCmhsSkippedCommentLines_AndTheStatusLineShowsThem()
    {
        string cmh = _folder.WriteFile("cmh.geojson", CmhText);
        string oak = _folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText);
        AirportMapOpenOutcome.Opened opened = Assert.IsType<AirportMapOpenOutcome.Opened>(
            await AirportMapSourceLoader.OpenFileAsync(cmh, TestContext.Current.CancellationToken)
        );
        AirportMapOpenOutcome.Opened plain = Assert.IsType<AirportMapOpenOutcome.Opened>(
            await AirportMapSourceLoader.OpenFileAsync(oak, TestContext.Current.CancellationToken)
        );
        using var vm = new AirportEditorViewModel(_folder.Loader(), new FakeAirportEditorPrompts(), NoAirportImagery.Instance, null);

        await vm.OpenFilePathAsync(cmh);

        Assert.Equal(7, opened.SkippedCommentLines);
        Assert.Equal(cmh, opened.FilePath);
        Assert.Equal(0, plain.SkippedCommentLines);
        Assert.Equal(
            $"Opened {cmh}: {opened.Document.Features.Count} features. 7 comment lines were skipped; an export will not keep them.",
            vm.StatusText
        );
        await vm.OpenFilePathAsync(oak);
        Assert.Equal($"Opened {oak}: {AirportEditorTestFolder.OakFeatureCount} features.", vm.StatusText);
    }

    [Fact]
    public async Task Export_IsPrefilledWithTheOpenedFilesPath_WritesTheEditedMap_AndLeavesItClean()
    {
        var prompts = new FakeAirportEditorPrompts();
        string oak = _folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText);
        using var vm = new AirportEditorViewModel(_folder.Loader(), prompts, NoAirportImagery.Instance, null);
        await vm.OpenFilePathAsync(oak);
        vm.DeleteFeature(0);
        Assert.True(vm.IsDirty);
        string target = Path.Combine(_folder.Root, "out", "oak-export.geojson");
        prompts.ExportPicks.Enqueue(target);

        await vm.ExportMapCommand.ExecuteAsync(null);

        Assert.Equal([oak], prompts.ExportSuggestions);
        Assert.Equal(vm.Document!.Write(), File.ReadAllText(target));
        Assert.False(vm.IsDirty);
        Assert.Empty(prompts.OverwriteQuestions);
        Assert.Equal($"Exported {AirportEditorTestFolder.OakFeatureCount - 1} features to {target}.", vm.StatusText);
        Assert.Equal(Path.GetDirectoryName(target), vm.LastExportFolder);
        Assert.True(await vm.CanCloseAsync());
        Assert.Empty(prompts.UnsavedQuestions);
    }

    [Fact]
    public async Task Export_OfAVnasCacheMap_IsPrefilledWithItsFaaIdInTheLastExportFolder_AndACancelledPickWritesNothing()
    {
        AirportLayoutDownloader downloader = _folder.Downloader(_ => StubMapHandler.Ok(AirportEditorTestFolder.OakText));
        var prompts = new FakeAirportEditorPrompts { AirportId = "KOAK" };
        using var vm = new AirportEditorViewModel(new AirportMapSourceLoader(downloader), prompts, NoAirportImagery.Instance, null);
        await vm.OpenFromCacheCommand.ExecuteAsync(null);
        string[] cacheFiles = Directory.GetFileSystemEntries(downloader.CacheDir);

        Assert.False(await vm.ExportAsync());
        vm.LastExportFolder = _folder.Root;
        Assert.False(await vm.ExportAsync());

        Assert.Equal("OAK", vm.AirportId);
        Assert.Equal(["OAK.geojson", Path.Combine(_folder.Root, "OAK.geojson")], prompts.ExportSuggestions);
        Assert.False(File.Exists(Path.Combine(_folder.Root, "OAK.geojson")));
        Assert.Equal(cacheFiles, Directory.GetFileSystemEntries(downloader.CacheDir));
    }

    [Fact]
    public async Task Export_OverAFileWithoutComments_AsksNothing_AndOverACommentedFile_AsksWithItsCountFirst()
    {
        var prompts = new FakeAirportEditorPrompts();
        using AirportEditorViewModel vm = await OpenOakAsync(prompts);
        string plain = _folder.WriteFile("plain.geojson", EmptyMap);
        string commented = _folder.WriteFile("CMH.geojson", CmhText);
        prompts.ExportPicks.Enqueue(plain);
        prompts.ExportPicks.Enqueue(commented);
        prompts.OverwriteChoices.Enqueue(MapOverwriteChoice.Overwrite);

        Assert.True(await vm.ExportAsync());
        Assert.Empty(prompts.OverwriteQuestions);
        Assert.True(await vm.ExportAsync());

        Assert.Equal(("CMH.geojson", new MapCommentLines(7, "///Parking///")), Assert.Single(prompts.OverwriteQuestions));
        Assert.Equal(vm.Document!.Write(), File.ReadAllText(plain));
        Assert.Equal(vm.Document!.Write(), File.ReadAllText(commented));
    }

    [Fact]
    public async Task CancelAndSaveElsewhere_AtTheCommentWarning_WriteNothingToTheCommentedFile()
    {
        var prompts = new FakeAirportEditorPrompts();
        using AirportEditorViewModel vm = await OpenOakAsync(prompts);
        vm.DeleteFeature(0);
        string commented = _folder.WriteFile("CMH.geojson", CmhText);
        byte[] before = File.ReadAllBytes(commented);
        string elsewhere = Path.Combine(_folder.Root, "elsewhere.geojson");
        prompts.ExportPicks.Enqueue(commented);
        prompts.OverwriteChoices.Enqueue(MapOverwriteChoice.Cancel);

        Assert.False(await vm.ExportAsync());
        Assert.Equal(before, File.ReadAllBytes(commented));
        Assert.True(vm.IsDirty);

        prompts.ExportPicks.Enqueue(commented);
        prompts.ExportPicks.Enqueue(elsewhere);
        prompts.OverwriteChoices.Enqueue(MapOverwriteChoice.SaveElsewhere);
        Assert.True(await vm.ExportAsync());

        Assert.Equal(before, File.ReadAllBytes(commented));
        Assert.Equal(vm.Document!.Write(), File.ReadAllText(elsewhere));
        Assert.Equal(commented, prompts.ExportSuggestions[^1]);
        Assert.Equal(2, prompts.OverwriteQuestions.Count);
        Assert.False(vm.IsDirty);
    }

    [Fact]
    public async Task CanClose_WithUnsavedEdits_Asks_CancelRefuses_DiscardAllows_ExportExportsThenAllows()
    {
        var prompts = new FakeAirportEditorPrompts();
        using AirportEditorViewModel vm = await OpenOakAsync(prompts);
        vm.DeleteFeature(0);
        string target = Path.Combine(_folder.Root, "closed.geojson");

        prompts.UnsavedChoice = UnsavedMapChoice.Cancel;
        Assert.False(await vm.CanCloseAsync());
        prompts.UnsavedChoice = UnsavedMapChoice.Discard;
        Assert.True(await vm.CanCloseAsync());
        Assert.True(vm.IsDirty);
        prompts.UnsavedChoice = UnsavedMapChoice.Export;
        Assert.False(await vm.CanCloseAsync());
        prompts.ExportPicks.Enqueue(target);
        Assert.True(await vm.CanCloseAsync());

        Assert.Equal(["oak.geojson", "oak.geojson", "oak.geojson", "oak.geojson"], prompts.UnsavedQuestions);
        Assert.Equal(vm.Document!.Write(), File.ReadAllText(target));
        Assert.False(vm.IsDirty);
    }

    [Fact]
    public async Task CanClose_WithNoMapOrACleanMap_AsksNothing()
    {
        var prompts = new FakeAirportEditorPrompts();
        using var empty = new AirportEditorViewModel(_folder.Loader(), prompts, NoAirportImagery.Instance, null);
        using AirportEditorViewModel vm = await OpenOakAsync(prompts);

        Assert.True(await empty.CanCloseAsync());
        Assert.True(await vm.CanCloseAsync());
        vm.DeleteFeature(0);
        vm.UndoCommand.Execute(null);
        Assert.True(await vm.CanCloseAsync());

        Assert.Empty(prompts.UnsavedQuestions);
    }

    [Fact]
    public async Task OpeningAnotherMap_OverUnsavedEdits_Asks_CancelKeepsTheEdits_DiscardOpensIt()
    {
        var prompts = new FakeAirportEditorPrompts();
        using AirportEditorViewModel vm = await OpenOakAsync(prompts);
        vm.DeleteFeature(0);
        AirportMapDocument edited = vm.Document!;
        prompts.File = _folder.WriteFile("empty.geojson", EmptyMap);
        prompts.UnsavedChoice = UnsavedMapChoice.Cancel;

        await vm.OpenFileCommand.ExecuteAsync(null);
        Assert.Same(edited, vm.Document);

        prompts.UnsavedChoice = UnsavedMapChoice.Discard;
        await vm.OpenFileCommand.ExecuteAsync(null);
        Assert.Empty(vm.Document!.Features);

        await vm.OpenFileCommand.ExecuteAsync(null);
        Assert.Equal(["oak.geojson", "oak.geojson"], prompts.UnsavedQuestions);
    }

    [Fact]
    public void ThePromptTexts_AreTheDecidedWordings()
    {
        Assert.Equal(
            "CMH.geojson has 7 comment lines (such as ///Parking///) that the export will not keep.",
            AirportEditorPromptText.CommentLoss("CMH.geojson", new MapCommentLines(7, "///Parking///"))
        );
        Assert.Equal(
            "a.geojson has 1 comment line (such as // note) that the export will not keep.",
            AirportEditorPromptText.CommentLoss("a.geojson", new MapCommentLines(1, "// note"))
        );
        Assert.Equal(
            "a.geojson has 3 comment lines that the export will not keep.",
            AirportEditorPromptText.CommentLoss("a.geojson", new MapCommentLines(3, null))
        );
        Assert.Equal("Export your changes to oak.geojson before closing?", AirportEditorPromptText.UnsavedChanges("oak.geojson", null));
        Assert.Equal("Export your changes to oak.geojson before opening OAK?", AirportEditorPromptText.UnsavedChanges("oak.geojson", "OAK"));
    }

    [Fact]
    public async Task OpeningAnotherAirportFromTheCache_Asks_NamingTheMapAndTheAirportAboutToOpen()
    {
        var prompts = new FakeAirportEditorPrompts();
        using AirportEditorViewModel vm = await OpenOakAsync(prompts);
        vm.DeleteFeature(0);
        prompts.AirportId = " oak";
        prompts.UnsavedChoice = UnsavedMapChoice.Cancel;

        await vm.OpenFromCacheCommand.ExecuteAsync(null);

        string mapName = Assert.Single(prompts.UnsavedQuestions);
        string? openingName = Assert.Single(prompts.UnsavedOpeningNames);
        Assert.Equal("Export your changes to oak.geojson before opening OAK?", AirportEditorPromptText.UnsavedChanges(mapName, openingName));
    }

    [Fact]
    public async Task TheOpenedStatusLine_SaysOneCommentLineInTheSingular()
    {
        string path = _folder.WriteFile("one.geojson", "{\"type\": \"FeatureCollection\",\n// one note\n\"features\": []}");
        using var vm = new AirportEditorViewModel(_folder.Loader(), new FakeAirportEditorPrompts(), NoAirportImagery.Instance, null);

        await vm.OpenFilePathAsync(path);

        Assert.Equal($"Opened {path}: 0 features. 1 comment line was skipped; an export will not keep it.", vm.StatusText);
    }

    [Fact]
    public async Task Export_OfAMapInTheVnasCacheFolder_SuggestsTheFallback_AndAPickedCachePathIsRefusedAndThePickerReopens()
    {
        // The airport id comes from the file stem checked against the real navdata; a parallel class may swap the
        // process-wide database for a synthetic one without OAK, so this test reads the real one through its own scope.
        using IDisposable navData = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb!);
        var prompts = new FakeAirportEditorPrompts();
        string cacheFolder = Path.Combine(YaatPaths.Combine("cache", "airports"), "editor-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(cacheFolder);
        string cached = Path.Combine(cacheFolder, "oak.geojson");
        File.WriteAllText(cached, AirportEditorTestFolder.OakText);
        byte[] before = File.ReadAllBytes(cached);
        try
        {
            using var vm = new AirportEditorViewModel(_folder.Loader(), prompts, NoAirportImagery.Instance, null);
            await vm.OpenFilePathAsync(cached);
            vm.DeleteFeature(0);
            string elsewhere = Path.Combine(_folder.Root, "oak-out.geojson");
            prompts.ExportPicks.Enqueue(cached);
            prompts.ExportPicks.Enqueue(elsewhere);

            Assert.True(await vm.ExportAsync());

            Assert.Equal("OAK", vm.AirportId);
            Assert.Equal(["OAK.geojson", "OAK.geojson"], prompts.ExportSuggestions);
            Assert.Equal(before, File.ReadAllBytes(cached));
            Assert.Equal(vm.Document!.Write(), File.ReadAllText(elsewhere));

            prompts.ExportPicks.Enqueue(cached);
            Assert.False(await vm.ExportAsync());

            Assert.Equal(AirportEditorViewModel.VnasCacheReadOnlyText, vm.StatusText);
            Assert.Equal([elsewhere, Path.Combine(_folder.Root, "OAK.geojson")], prompts.ExportSuggestions[2..]);
            Assert.Equal(before, File.ReadAllBytes(cached));
        }
        finally
        {
            Directory.Delete(cacheFolder, recursive: true);
        }
    }

    [Fact]
    public async Task Export_OverADestinationWhoseCommentsCannotBeRead_AsksNothing_AndWrites()
    {
        var prompts = new FakeAirportEditorPrompts();
        string oak = _folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText);
        using var vm = new AirportEditorViewModel(_folder.Loader(), prompts, NoAirportImagery.Instance, null)
        {
            CountDestinationComments = _ => throw new IOException("locked"),
        };
        await vm.OpenFilePathAsync(oak);
        string target = _folder.WriteFile("CMH.geojson", CmhText);
        prompts.ExportPicks.Enqueue(target);

        Assert.True(await vm.ExportAsync());

        Assert.Empty(prompts.OverwriteQuestions);
        Assert.Equal(vm.Document!.Write(), File.ReadAllText(target));
    }

    [Fact]
    public async Task AnOpen_ValidatesAtOnce_AndAnEditWaitsForTheDebounce()
    {
        var seams = new ValidationSeams();
        using AirportEditorViewModel vm = EditorWith(seams);
        await vm.OpenFilePathAsync(_folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText));

        Assert.Single(seams.Runs);
        Assert.Empty(seams.Gates);
        Assert.Same(seams.Result, vm.Validation);

        vm.AddFeature("taxiway", Line);

        Assert.Single(seams.Gates);
        Assert.Single(seams.Runs);
        Assert.Same(seams.Result, vm.Validation);

        seams.Gates[0].Elapse();
        await vm.ValidationLoad;

        Assert.Equal(2, seams.Runs.Count);
        Assert.Same(seams.Result, vm.Validation);
    }

    [Fact]
    public async Task AnEdit_KeepsTheLastClassificationAndNamesItsDocument_UntilTheNewOneLands()
    {
        var seams = new ValidationSeams { Answer = (target, _) => Task.FromResult(RealOutcome(target)) };
        using AirportEditorViewModel vm = EditorWith(seams);
        await vm.OpenFilePathAsync(_folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText));
        AirportMapDocument opened = vm.Document!;
        AirportMapValidationResult openedValidation = vm.Validation!;
        Assert.Same(opened, vm.ValidatedDocument);

        vm.AddFeature("taxiway", Line);

        // The added taxiway is not in the published layout yet: the map it was built from still answers.
        Assert.Same(opened, vm.ValidatedDocument);
        Assert.Same(openedValidation, vm.Validation);
        Assert.StartsWith("TWY1 is not a taxiway in the layout", vm.MarkRefusal("TWY1"), StringComparison.Ordinal);

        seams.Gates[0].Elapse();
        await vm.ValidationLoad;

        Assert.Same(vm.Document, vm.ValidatedDocument);
        Assert.NotSame(openedValidation, vm.Validation);
        Assert.Null(vm.MarkRefusal("TWY1"));
    }

    // The shared parse and the movement-area verdicts, as the real runner builds them, for the run's own document.
    private static AirportEditorValidationOutcome RealOutcome(AirportEditorValidationTarget target)
    {
        var inputs = new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: []);
        AirportMapValidationResult validation = AirportMapValidation.Run(target.Document, target.LayoutId, target.Airport, inputs);
        MovementAreaClassification? classification = validation.Layout is { } layout
            ? MovementAreaClassification.Build(layout, AirportSidecarCatalog.Empty)
            : null;
        return new AirportEditorValidationOutcome(validation, classification);
    }

    [Fact]
    public async Task ASecondEditWithinTheDebounce_CancelsTheFirstRunsWait()
    {
        var seams = new ValidationSeams();
        using AirportEditorViewModel vm = EditorWith(seams);
        await vm.OpenFilePathAsync(_folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText));

        vm.AddFeature("taxiway", Line);
        vm.AddFeature("runway", Line);

        Assert.Equal(2, seams.Gates.Count);
        Assert.True(seams.Gates[0].Token.IsCancellationRequested);
        Assert.False(seams.Gates[1].Token.IsCancellationRequested);

        seams.Gates[1].Elapse();
        await vm.ValidationLoad;

        Assert.Equal(2, seams.Runs.Count);
        Assert.Same(seams.Result, vm.Validation);
    }

    [Fact]
    public async Task ACancelledRun_PublishesNothing()
    {
        var seams = new ValidationSeams();
        using AirportEditorViewModel vm = EditorWith(seams);
        await vm.OpenFilePathAsync(_folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText));
        AirportMapDocument opened = vm.Document!;
        var held = new TaskCompletionSource<AirportEditorValidationOutcome>();
        seams.Answer = (_, _) => held.Task;

        vm.AddFeature("taxiway", Line);
        seams.Gates[0].Elapse();
        Task inFlight = vm.ValidationLoad;
        Assert.Equal(2, seams.Runs.Count);

        vm.AddFeature("runway", Line);
        held.SetResult(new AirportEditorValidationOutcome(new AirportMapValidationResult(null, []), null));
        await inFlight;

        Assert.Same(seams.Result, vm.Validation);
        Assert.Same(opened, vm.ValidatedDocument);
        Assert.Equal(2, seams.Gates.Count);
    }

    [Fact]
    public async Task ADisposedViewModel_PublishesNothing()
    {
        var seams = new ValidationSeams();
        AirportEditorViewModel vm = EditorWith(seams);
        await vm.OpenFilePathAsync(_folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText));
        var held = new TaskCompletionSource<AirportEditorValidationOutcome>();
        seams.Answer = (_, _) => held.Task;
        vm.AddFeature("taxiway", Line);
        seams.Gates[0].Elapse();
        var published = new List<string?>();
        vm.PropertyChanged += (_, args) => published.Add(args.PropertyName);

        vm.Dispose();
        held.SetResult(new AirportEditorValidationOutcome(new AirportMapValidationResult(null, []), null));

        Assert.Same(seams.Result, vm.Validation);
        Assert.DoesNotContain(nameof(AirportEditorViewModel.Validation), published);
        Assert.DoesNotContain(nameof(AirportEditorViewModel.ValidatedDocument), published);
    }

    [Fact]
    public async Task AValidationThatThrows_IsPublishedAsAnIssue_AndTheOpenReturns()
    {
        var seams = new ValidationSeams
        {
            Answer = (_, _) => Task.FromException<AirportEditorValidationOutcome>(new InvalidOperationException("boom")),
        };
        using AirportEditorViewModel vm = EditorWith(seams);

        await vm.OpenFilePathAsync(_folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText));

        AirportMapValidationResult result = vm.Validation!;
        Assert.Null(result.Layout);
        AirportMapIssue issue = Assert.Single(result.Issues);
        Assert.Equal("validation-failure", issue.Code);
        Assert.Contains("boom", issue.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ShowGraph_IsOffOnOpen_AndStaysAsSetAcrossAnOpen()
    {
        var seams = new ValidationSeams();
        using AirportEditorViewModel vm = EditorWith(seams);
        Assert.False(vm.ShowGraph);

        await vm.OpenFilePathAsync(_folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText));

        Assert.False(vm.ShowGraph);

        vm.ShowGraph = true;
        await vm.OpenFilePathAsync(_folder.WriteFile(Path.Combine("other", "oak.geojson"), AirportEditorTestFolder.OakText));

        Assert.True(vm.ShowGraph);
    }

    [Fact]
    public async Task IssueCountText_CountsTheLiveIssues()
    {
        var seams = new ValidationSeams { Answer = (target, _) => Task.FromResult(RealOutcome(target)) };
        using AirportEditorViewModel vm = EditorWith(seams);
        await vm.OpenFilePathAsync(_folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText));
        Assert.Equal(0, vm.IssueCount);
        Assert.Equal("No issues", vm.IssueCountText);

        // A stand dragged well clear of the field reaches no taxiway.
        vm.MoveFeature(FirstOfType(vm.Document!, "parking"), new MapPosition(-122.0, 37.9));
        seams.Gates[0].Elapse();
        await vm.ValidationLoad;

        Assert.Equal(1, vm.IssueCount);
        Assert.Equal("1 issue", vm.IssueCountText);
        AirportEditorIssueRow row = Assert.Single(vm.Issues);
        Assert.Equal(AirportEditorIssueSeverity.Error, row.Severity);
        Assert.NotNull(row.Position);
    }

    [Fact]
    public async Task IsValidating_TrueWhileARunIsPending_FalseAfterItPublishes()
    {
        var seams = new ValidationSeams();
        using AirportEditorViewModel vm = EditorWith(seams);
        await vm.OpenFilePathAsync(_folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText));
        Assert.False(vm.IsValidating);
        var raised = new List<string?>();
        vm.PropertyChanged += (_, args) => raised.Add(args.PropertyName);
        var held = new TaskCompletionSource<AirportEditorValidationOutcome>();
        seams.Answer = (_, _) => held.Task;

        vm.AddFeature("taxiway", Line);

        Assert.True(vm.IsValidating);
        Assert.Contains(nameof(AirportEditorViewModel.IsValidating), raised);

        seams.Gates[0].Elapse();

        Assert.True(vm.IsValidating);

        held.SetResult(new AirportEditorValidationOutcome(seams.Result, null));
        await vm.ValidationLoad;

        Assert.False(vm.IsValidating);
    }

    [Fact]
    public async Task ParseFailure_NoLayout_ParseFailedTrue_IssuesHoldTheParseError()
    {
        var failure = new AirportMapValidationResult(null, [new AirportMapIssue("parse-failure", "the airport map could not be parsed: boom", null)]);
        var seams = new ValidationSeams { Answer = (_, _) => Task.FromResult(new AirportEditorValidationOutcome(failure, null)) };
        using AirportEditorViewModel vm = EditorWith(seams);
        Assert.False(vm.ParseFailed);

        await vm.OpenFilePathAsync(_folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText));

        Assert.True(vm.ParseFailed);
        Assert.Null(vm.Validation!.Layout);
        AirportEditorIssueRow row = Assert.Single(vm.Issues);
        Assert.Equal("the airport map could not be parsed: boom", row.Text);
        Assert.Equal(AirportEditorIssueSeverity.Error, row.Severity);
        Assert.Equal("1 issue", vm.IssueCountText);
    }

    [Fact]
    public async Task CenterOnIssue_CentresOnTheIssuePosition()
    {
        var at = new LatLon(37.71, -122.21);
        var result = new AirportMapValidationResult(null, [new AirportMapIssue("orphan-node", "Node #7 has no edges.", null) { Position = at }]);
        var seams = new ValidationSeams { Answer = (_, _) => Task.FromResult(new AirportEditorValidationOutcome(result, null)) };
        using AirportEditorViewModel vm = EditorWith(seams);
        await vm.OpenFilePathAsync(_folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText));
        var zooms = new List<LatLon>();
        vm.CenterOnRequested += (_, point) => zooms.Add(point);

        vm.CenterOnIssueCommand.Execute(Assert.Single(vm.Issues));

        Assert.Equal([at], zooms);
    }

    [Fact]
    public async Task AnOrphanSpot_NamesTheFeatureInItsIssueRow()
    {
        var seams = new ValidationSeams { Answer = (target, _) => Task.FromResult(RealOutcome(target)) };
        using AirportEditorViewModel vm = EditorWith(seams);
        await vm.OpenFilePathAsync(_folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText));

        vm.AddFeature("spot", Point);
        seams.Gates[0].Elapse();
        await vm.ValidationLoad;

        AirportEditorIssueRow row = Assert.Single(vm.Issues, issue => issue.Text.Contains("SPOT1", StringComparison.Ordinal));
        Assert.Equal("Spot SPOT1 has no edges.", row.Text);
    }

    [Fact]
    public void AnOrphanNodeWithNoName_KeepsTheValidatorsText()
    {
        var layout = new AirportGroundLayout
        {
            AirportId = "OAK",
            Nodes = new Dictionary<int, GroundNode>
            {
                [7] = new()
                {
                    Id = 7,
                    Position = new LatLon(37.7, -122.2),
                    Type = GroundNodeType.Spot,
                },
            },
        };
        var issue = new AirportMapIssue("orphan-node", "Node #7 (Spot) at (37.700000,-122.200000) has no edges. Origin: map", null) { NodeIds = [7] };

        AirportEditorIssueRow row = Assert.Single(AirportEditorIssueRows.Build(new AirportMapValidationResult(layout, [issue])));

        Assert.Equal(issue.Message, row.Text);
    }

    [Fact]
    public void PickMode_WithNoMapOpen_LeavesTheModeUnchanged()
    {
        using var vm = new AirportEditorViewModel(_folder.Loader(), new FakeAirportEditorPrompts(), NoAirportImagery.Instance, null);
        Assert.False(vm.HasMap);

        vm.PickMode(AirportEditorMode.PlaceSpot);

        Assert.Equal(AirportEditorMode.Select, vm.Mode);
    }

    [Fact]
    public async Task OneAtATime_ANewRunWaitsForTheRunningParse_AndOnlyTheNewestPendingRuns()
    {
        var seams = new ValidationSeams();
        using AirportEditorViewModel vm = EditorWith(seams);
        await vm.OpenFilePathAsync(_folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText));
        var parses = new ParseGate(seams.Result);
        seams.Answer = parses.Answer;

        vm.AddFeature("taxiway", Line);
        AirportMapDocument first = vm.Document!;
        seams.Gates[0].Elapse();
        await parses.Entered(0);
        vm.AddFeature("runway", Line);
        seams.Gates[1].Elapse();
        vm.AddFeature("parking", Point);
        AirportMapDocument third = vm.Document!;
        seams.Gates[2].Elapse();

        // The first parse still runs: neither later run has started its own.
        Assert.Equal(2, seams.Runs.Count);
        Assert.True(seams.Gates[1].Token.IsCancellationRequested);

        parses.Release(0);
        await parses.Entered(1);
        parses.Release(1);
        await vm.ValidationLoad;

        Assert.Equal(1, parses.MostInside);
        Assert.Equal(3, seams.Runs.Count);
        Assert.Same(first, seams.Runs[1].Document);
        Assert.Same(third, seams.Runs[2].Document);
        Assert.Same(third, vm.ValidatedDocument);
    }

    [Fact]
    public async Task Open_ClearsThePreviousValidation_BeforeHandlersRun()
    {
        var seams = new ValidationSeams();
        using AirportEditorViewModel vm = EditorWith(seams);
        await vm.OpenFilePathAsync(_folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText));
        Assert.NotNull(vm.Validation);
        var seen = new List<(AirportMapValidationResult? Validation, AirportMapDocument? Validated, int Issues)>();
        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(AirportEditorViewModel.Document))
            {
                seen.Add((vm.Validation, vm.ValidatedDocument, vm.IssueCount));
            }
        };

        await vm.OpenFilePathAsync(_folder.WriteFile(Path.Combine("other", "oak.geojson"), AirportEditorTestFolder.OakText));

        (AirportMapValidationResult? validation, AirportMapDocument? validated, int issues) = Assert.Single(seen);
        Assert.Null(validation);
        Assert.Null(validated);
        Assert.Equal(0, issues);
    }

    [Fact]
    public async Task OpenSetsDraftToCatalogBaseline()
    {
        var entry = new CornerFilletOverride(
            37.72,
            -122.22,
            "A",
            "B",
            0.0,
            90.0,
            Suppress: true,
            RadiusFt: null,
            Force: false,
            TangentAFt: null,
            TangentBFt: null
        );
        var sidecars = new AirportSidecarCatalog([new AirportSidecar("OAK") { CornerFillets = [entry] }]);
        using IDisposable navData = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb!.WithAirportSidecars(sidecars));
        var seams = new ValidationSeams();
        using AirportEditorViewModel vm = EditorWith(seams);
        Assert.Same(FilletReport.Empty, vm.FilletReport);

        await vm.OpenFilePathAsync(_folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText));

        Assert.NotNull(vm.AirportId);
        CornerFilletOverrides catalog = sidecars.GetCornerFillets(vm.AirportId);
        Assert.NotSame(CornerFilletOverrides.None, catalog);
        Assert.Same(entry, Assert.Single(catalog.Entries));
        Assert.Same(catalog, CatalogFillets(vm));
        Assert.Same(catalog, vm.FilletBaseline);
        Assert.Same(catalog, vm.FilletDraft);
        Assert.Same(catalog, Assert.Single(seams.Runs).CornerFillets);
        Assert.Same(seams.Result.Fillets, vm.FilletReport);
    }

    [Fact]
    public async Task ReplaceFilletDraft_ReachesValidation()
    {
        var seams = new ValidationSeams { Answer = (target, _) => Task.FromResult(DraftOutcome(target)) };
        using AirportEditorViewModel vm = EditorWith(seams);
        await vm.OpenFilePathAsync(_folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText));
        FilletCornerReport built = vm.FilletReport.Corners.First(c => c.Outcome == FilletCornerOutcome.Built);
        var draft = new CornerFilletOverrides([SuppressOf(built)]);

        vm.ReplaceFilletDraft(draft);

        Assert.Same(draft, vm.FilletDraft);
        Assert.Single(seams.Runs);
        seams.Gates[0].Elapse();
        await vm.ValidationLoad;

        Assert.Same(draft, seams.Runs[^1].CornerFillets);
        AssertSuppressed(vm.FilletReport, built);
    }

    [Fact]
    public async Task DraftSurvivesDocumentEdit()
    {
        var seams = new ValidationSeams { Answer = (target, _) => Task.FromResult(DraftOutcome(target)) };
        using AirportEditorViewModel vm = EditorWith(seams);
        await vm.OpenFilePathAsync(_folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText));
        FilletCornerReport built = vm.FilletReport.Corners.First(c => c.Outcome == FilletCornerOutcome.Built);
        var draft = new CornerFilletOverrides([SuppressOf(built)]);
        vm.ReplaceFilletDraft(draft);
        seams.Gates[0].Elapse();
        await vm.ValidationLoad;

        vm.AddFeature("taxiway", Line);
        seams.Gates[1].Elapse();
        await vm.ValidationLoad;

        Assert.Equal(3, seams.Runs.Count);
        Assert.Same(vm.Document, vm.ValidatedDocument);
        Assert.Same(draft, seams.Runs[^1].CornerFillets);
        AssertSuppressed(vm.FilletReport, built);
    }

    [Fact]
    public async Task OpenResetsDraft()
    {
        var seams = new ValidationSeams();
        using AirportEditorViewModel vm = EditorWith(seams);
        await vm.OpenFilePathAsync(_folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText));
        var draft = new CornerFilletOverrides([]);
        vm.ReplaceFilletDraft(draft);

        await vm.OpenFilePathAsync(_folder.WriteFile(Path.Combine("other", "oak.geojson"), AirportEditorTestFolder.OakText));

        CornerFilletOverrides catalog = CatalogFillets(vm);
        Assert.NotSame(draft, vm.FilletDraft);
        Assert.Same(catalog, vm.FilletDraft);
        Assert.Same(catalog, vm.FilletBaseline);
        Assert.Same(catalog, seams.Runs[^1].CornerFillets);
    }

    [Fact]
    public async Task SelectedCorner_SurvivesRevalidation()
    {
        var seams = new ValidationSeams { Answer = (target, _) => Task.FromResult(DraftOutcome(target)) };
        using AirportEditorViewModel vm = EditorWith(seams);
        await vm.OpenFilePathAsync(_folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText));
        FilletCornerReport built = vm.FilletReport.Corners.First(c => c.Outcome == FilletCornerOutcome.Built);
        AirportEditorCornerKey key = AirportEditorCornerKey.Of(built)!;
        vm.PickMode(AirportEditorMode.Fillet);
        vm.SelectCorner(key);
        FilletReport before = vm.FilletReport;

        vm.AddFeature("taxiway", Line);
        seams.Gates[0].Elapse();
        await vm.ValidationLoad;

        Assert.NotSame(before, vm.FilletReport);
        Assert.Equal(key, vm.SelectedCorner);
        FilletCornerReport row = Assert.IsType<FilletCornerReport>(vm.SelectedCornerReport);
        Assert.Contains(row, vm.FilletReport.Corners);
        AirportEditorCornerPanel panel = Assert.IsType<AirportEditorCornerPanel>(vm.CornerPanel);
        Assert.Equal($"{built.TaxiwayA} / {built.TaxiwayB}", panel.TaxiwaysText);
    }

    [Fact]
    public async Task SelectedCorner_ClearsWhenTheCornerIsGone()
    {
        bool gone = false;
        var seams = new ValidationSeams();
        seams.Answer = (target, _) => Task.FromResult(gone ? new AirportEditorValidationOutcome(seams.Result, null) : DraftOutcome(target));
        using AirportEditorViewModel vm = EditorWith(seams);
        await vm.OpenFilePathAsync(_folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText));
        FilletCornerReport built = vm.FilletReport.Corners.First(c => c.Outcome == FilletCornerOutcome.Built);
        vm.PickMode(AirportEditorMode.Fillet);
        vm.SelectCorner(AirportEditorCornerKey.Of(built));
        Assert.NotNull(vm.CornerPanel);

        gone = true;
        vm.AddFeature("taxiway", Line);
        seams.Gates[0].Elapse();
        await vm.ValidationLoad;

        Assert.Null(vm.SelectedCorner);
        Assert.Null(vm.SelectedCornerReport);
        Assert.Null(vm.CornerPanel);
    }

    [Fact]
    public async Task Inspector_ShowsSkipReasonInWords()
    {
        var seams = new ValidationSeams { Answer = (target, _) => Task.FromResult(DraftOutcome(target)) };
        using AirportEditorViewModel vm = EditorWith(seams);
        await vm.OpenFilePathAsync(_folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText));
        FilletCornerReport built = vm.FilletReport.Corners.First(c => c.Outcome == FilletCornerOutcome.Built);
        vm.ReplaceFilletDraft(new CornerFilletOverrides([SuppressOf(built)]));
        seams.Gates[0].Elapse();
        await vm.ValidationLoad;
        vm.PickMode(AirportEditorMode.Fillet);

        vm.SelectCorner(AirportEditorCornerKey.Of(built));

        AirportEditorCornerPanel panel = Assert.IsType<AirportEditorCornerPanel>(vm.CornerPanel);
        Assert.Equal("Skipped", panel.OutcomeText);
        Assert.Equal("An override removes this fillet: the corner stays sharp.", panel.WhyText);
        Assert.Equal("Remove fillet", panel.OverrideText);
        Assert.Contains(panel.Rows, row => (row.Name == "Why") && (row.Value == panel.WhyText));
        Assert.Null(panel.RejectedText);
    }

    [Fact]
    public async Task OrphanRows_ListOrphanedOverrides()
    {
        var seams = new ValidationSeams { Answer = (target, _) => Task.FromResult(DraftOutcome(target)) };
        using AirportEditorViewModel vm = EditorWith(seams);
        await vm.OpenFilePathAsync(_folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText));
        FilletCornerReport built = vm.FilletReport.Corners.First(c => c.Outcome == FilletCornerOutcome.Built);
        CornerFilletOverride moved = SuppressOf(built) with { ApexLat = built.ApexLat + 0.001 };
        vm.ReplaceFilletDraft(new CornerFilletOverrides([moved]));
        seams.Gates[0].Elapse();
        await vm.ValidationLoad;
        LatLon? centred = null;
        vm.CenterOnRequested += (_, at) => centred = at;

        AirportEditorOrphanRow row = Assert.Single(vm.OrphanRows);
        Assert.Equal($"{moved.TaxiwayA} / {moved.TaxiwayB}", row.TaxiwaysText);
        Assert.Equal(new LatLon(moved.ApexLat, moved.ApexLon), row.Apex);
        Assert.False(vm.ShowOrphanRows);
        vm.PickMode(AirportEditorMode.Fillet);
        Assert.True(vm.ShowOrphanRows);
        vm.CenterOnOrphanCommand.Execute(row);

        Assert.Equal(row.Apex, centred);
    }

    [Fact]
    public async Task SelectedCorner_IsTheReportRowsKey_ForAnABSwappedKey()
    {
        var seams = new ValidationSeams { Answer = (target, _) => Task.FromResult(DraftOutcome(target)) };
        using AirportEditorViewModel vm = EditorWith(seams);
        await vm.OpenFilePathAsync(_folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText));
        FilletCornerReport built = vm.FilletReport.Corners.First(c => c.Outcome == FilletCornerOutcome.Built);
        AirportEditorCornerKey canonical = AirportEditorCornerKey.Of(built)!;
        var swapped = new AirportEditorCornerKey(
            built.ApexLat,
            built.ApexLon,
            built.TaxiwayB!.ToLowerInvariant(),
            built.TaxiwayA!,
            built.BearingB!.Value,
            built.BearingA!.Value
        );
        vm.PickMode(AirportEditorMode.Fillet);

        vm.SelectCorner(swapped);

        Assert.Equal(canonical, vm.SelectedCorner);
        Assert.Same(built, vm.SelectedCornerReport);
    }

    [Fact]
    public async Task OrphanRows_ListAmbiguousOverrides()
    {
        var seams = new ValidationSeams { Answer = (target, _) => Task.FromResult(DraftOutcome(target)) };
        using AirportEditorViewModel vm = EditorWith(seams);
        await vm.OpenFilePathAsync(_folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText));
        FilletCornerReport built = vm.FilletReport.Corners.First(c => c.Outcome == FilletCornerOutcome.Built);
        CornerFilletOverride suppress = SuppressOf(built);
        vm.ReplaceFilletDraft(new CornerFilletOverrides([suppress, suppress with { Suppress = false, RadiusFt = 90 }]));
        seams.Gates[0].Elapse();
        await vm.ValidationLoad;

        Assert.Equal(2, vm.OrphanRows.Count);
        Assert.All(vm.OrphanRows, row => Assert.Equal(AirportEditorOrphanRow.AmbiguousDetail, row.Detail));
        Assert.Equal("Overrides that match no single corner (2)", vm.OrphanHeaderText);
    }

    [Fact]
    public async Task Baseline_FromCheckout_WhenSet()
    {
        using IDisposable navData = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb!);
        string checkout = FilletCheckout(",\n  \"cornerFillets\": [ " + CheckoutEntryJson + " ]");
        var seams = new ValidationSeams();
        using AirportEditorViewModel fromCheckout = EditorWith(seams);
        fromCheckout.SidecarCheckoutFolder = () => checkout;

        await fromCheckout.OpenFilePathAsync(_folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText));

        Assert.Equal([CheckoutCorner], fromCheckout.FilletBaseline.Entries);
        Assert.Same(fromCheckout.FilletBaseline, fromCheckout.FilletDraft);
        Assert.Same(fromCheckout.FilletDraft, seams.Runs[^1].CornerFillets);
        Assert.False(fromCheckout.HasUnwrittenSidecarChanges);

        using AirportEditorViewModel fromCatalog = EditorWith(new ValidationSeams());
        await fromCatalog.OpenFilePathAsync(_folder.WriteFile(Path.Combine("other", "oak.geojson"), AirportEditorTestFolder.OakText));

        Assert.Same(CatalogFillets(fromCatalog), fromCatalog.FilletBaseline);
        Assert.Same(fromCatalog.FilletBaseline, fromCatalog.FilletDraft);
    }

    [Fact]
    public async Task WriteSidecar_ThenBaselineEqualsDraft()
    {
        using IDisposable navData = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb!);
        string checkout = FilletCheckout("");
        var seams = new ValidationSeams();
        using AirportEditorViewModel vm = EditorWith(seams);
        vm.SidecarCheckoutFolder = () => checkout;
        await vm.OpenFilePathAsync(_folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText));
        Assert.Empty(vm.FilletBaseline.Entries);
        var draft = new CornerFilletOverrides([CheckoutCorner]);

        vm.ReplaceFilletDraft(draft);

        Assert.True(vm.HasUnwrittenSidecarChanges);
        Assert.True(vm.WriteSidecarCommand.CanExecute(null));
        Assert.False(vm.IsDirty);

        Assert.True(await WriteSettledAsync(vm, seams));

        Assert.Equal(draft.Entries, vm.FilletBaseline.Entries);
        Assert.Same(draft, vm.FilletDraft);
        Assert.False(vm.HasUnwrittenSidecarChanges);
        Assert.Equal(AirportEditorPromptText.SidecarWritten("src/Yaat.Sim/Data/ARTCCs/ZOA/Airports/oak.json"), vm.StatusText);
        Assert.Equal(draft.Entries, AirportSidecarWriter.ReadCornerFillets(checkout, vm.AirportId, null)!.Entries);
    }

    [Fact]
    public async Task UnwrittenOverrideEdit_AsksBeforeClose()
    {
        using IDisposable navData = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb!);
        var prompts = new FakeAirportEditorPrompts { SidecarChoice = UnsavedSidecarChoice.Cancel };
        using AirportEditorViewModel vm = await OpenOakAsync(prompts);
        Assert.True(await vm.CanCloseAsync());
        Assert.Empty(prompts.SidecarQuestions);

        vm.ReplaceFilletDraft(new CornerFilletOverrides([CheckoutCorner]));

        Assert.True(vm.HasUnwrittenSidecarChanges);
        Assert.False(vm.IsDirty);
        Assert.False(await vm.CanCloseAsync());
        Assert.Equal([vm.AirportId!], prompts.SidecarQuestions);
    }

    [Fact]
    public async Task Discard_ResetsDraftToBaseline()
    {
        var prompts = new FakeAirportEditorPrompts { SidecarChoice = UnsavedSidecarChoice.Discard };
        using AirportEditorViewModel vm = await OpenOakAsync(prompts);
        CornerFilletOverrides baseline = vm.FilletBaseline;
        vm.ReplaceFilletDraft(new CornerFilletOverrides([CheckoutCorner]));

        Assert.True(await vm.CanCloseAsync());

        Assert.Single(prompts.SidecarQuestions);
        Assert.Same(baseline, vm.FilletDraft);
        Assert.False(vm.HasUnwrittenSidecarChanges);
    }

    [Fact]
    public async Task CheckoutSetAfterOpen_ThenWrite_KeepsTheFilesEntries()
    {
        CornerFilletOverride catalogEntry = CheckoutCorner with { ApexLat = 37.8, ApexLon = -122.3, Suppress = false, RadiusFt = 70 };
        var sidecars = new AirportSidecarCatalog([new AirportSidecar("OAK") { CornerFillets = [catalogEntry] }]);
        using IDisposable navData = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb!.WithAirportSidecars(sidecars));
        string checkout = FilletCheckout(",\n  \"cornerFillets\": [ " + CheckoutEntryJson + " ]");
        var seams = new ValidationSeams();
        using AirportEditorViewModel vm = EditorWith(seams);
        await vm.OpenFilePathAsync(_folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText));
        Assert.Equal([catalogEntry], vm.FilletBaseline.Entries);
        CornerFilletOverride added = CheckoutCorner with { ApexLat = 37.75, ApexLon = -122.25, Suppress = false, Force = true };
        vm.ReplaceFilletDraft(new CornerFilletOverrides([catalogEntry, added]));

        vm.SidecarCheckoutFolder = () => checkout;
        Assert.True(await WriteSettledAsync(vm, seams));

        Assert.Equal([CheckoutCorner, added], AirportSidecarWriter.ReadCornerFillets(checkout, vm.AirportId, null)!.Entries);
        Assert.Equal([CheckoutCorner, added], vm.FilletBaseline.Entries);
        Assert.False(vm.HasUnwrittenSidecarChanges);
    }

    [Fact]
    public async Task ClearingACornersLastEdit_ThenWrite_LeavesNothingUnwritten()
    {
        using IDisposable navData = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb!);
        string checkout = FilletCheckout(",\n  \"cornerFillets\": [ " + CheckoutEntryJson + " ]");
        var seams = new ValidationSeams();
        using AirportEditorViewModel vm = EditorWith(seams);
        vm.SidecarCheckoutFolder = () => checkout;
        await vm.OpenFilePathAsync(_folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText));

        vm.ReplaceFilletDraft(new CornerFilletOverrides([CheckoutCorner with { Suppress = false }]));
        Assert.True(vm.HasUnwrittenSidecarChanges);
        Assert.True(await WriteSettledAsync(vm, seams));

        Assert.Empty(AirportSidecarWriter.ReadCornerFillets(checkout, vm.AirportId, null)!.Entries);
        Assert.Empty(vm.FilletBaseline.Entries);
        Assert.False(vm.HasUnwrittenSidecarChanges);
    }

    // ---- YAAT-3272: corner override edits from the Fillet inspector, one undo stack with the map ----

    [Fact]
    public async Task SetCornerSuppress_RemovesTheFillet_AsOneUndoStep()
    {
        using IDisposable navData = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb!);
        (AirportEditorViewModel vm, ValidationSeams seams, FilletCornerReport built) = await OpenOakOnCornerAsync(IsPinnableBuilt);
        using IDisposable owner = vm;

        vm.SetCornerSuppress(true);

        Assert.True(EntryOf(vm, built).Suppress);
        Assert.True(vm.HasUnwrittenSidecarChanges);
        Assert.False(vm.IsDirty);
        Assert.Equal("Undo Remove fillet", vm.UndoDescription);
        await SettleAsync(vm, seams);
        FilletCornerReport row = RowOf(vm.FilletReport, built);
        Assert.Equal((FilletCornerOutcome.Skipped, FilletSkipReason.Suppressed), (row.Outcome, row.SkipReason!.Value));
    }

    [Fact]
    public async Task SetCornerSuppress_ThenUndo_RestoresTheBaseline_AndRedoReapplies()
    {
        using IDisposable navData = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb!);
        (AirportEditorViewModel vm, ValidationSeams seams, FilletCornerReport built) = await OpenOakOnCornerAsync(IsPinnableBuilt);
        using IDisposable owner = vm;
        CornerFilletOverrides baseline = vm.FilletBaseline;
        vm.SetCornerSuppress(true);
        await SettleAsync(vm, seams);

        vm.UndoCommand.Execute(null);

        Assert.Same(baseline, vm.FilletDraft);
        Assert.False(vm.HasUnwrittenSidecarChanges);
        await SettleAsync(vm, seams);
        Assert.Equal(FilletCornerOutcome.Built, RowOf(vm.FilletReport, built).Outcome);
        Assert.Equal("Redo Remove fillet", vm.RedoDescription);

        vm.RedoCommand.Execute(null);

        Assert.True(EntryOf(vm, built).Suppress);
        Assert.Equal("Undo Remove fillet", vm.UndoDescription);
    }

    [Fact]
    public async Task SetCornerRadius_AsksTheRadius()
    {
        using IDisposable navData = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb!);
        (AirportEditorViewModel vm, ValidationSeams seams, FilletCornerReport built) = await OpenOakOnCornerAsync(IsPinnableBuilt);
        using IDisposable owner = vm;

        vm.SetCornerRadius(60);

        Assert.Equal(60, EntryOf(vm, built).RadiusFt);
        Assert.Equal("Undo Set fillet radius", vm.UndoDescription);
        await SettleAsync(vm, seams);
        Assert.Equal(60, RowOf(vm.FilletReport, built).RequestedRadiusFt);
    }

    [Fact]
    public async Task SetCornerRadiusNull_OnARadiusOnlyEntry_RemovesTheEntry()
    {
        using IDisposable navData = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb!);
        (AirportEditorViewModel vm, _, FilletCornerReport built) = await OpenOakOnCornerAsync(IsPinnableBuilt);
        using IDisposable owner = vm;
        vm.SetCornerRadius(60);

        vm.SetCornerRadius(null);

        Assert.DoesNotContain(vm.FilletDraft.Entries, e => e.HasSameKey(SuppressOf(built)));
        Assert.Equal("Undo Clear fillet radius", vm.UndoDescription);
    }

    [Fact]
    public async Task SetCornerForce_OnAForceableSkippedCorner_GivesTheMeasuredOutcome()
    {
        using IDisposable navData = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb!);
        (AirportEditorViewModel vm, ValidationSeams seams, FilletCornerReport skipped) = await OpenOakOnCornerAsync(IsForceableSkip);
        using IDisposable owner = vm;

        vm.SetCornerForce(true);

        Assert.True(EntryOf(vm, skipped).Force);
        Assert.Equal("Undo Force fillet", vm.UndoDescription);
        await SettleAsync(vm, seams);
        FilletCornerReport row = RowOf(vm.FilletReport, skipped);
        FilletOverrideReport applied = vm.FilletReport.Overrides[row.AppliedOverrideIndex!.Value];
        Assert.Equal(ForcedOutcome, (row.Outcome, row.SkipReason, applied.Effect, applied.RejectedReason));
    }

    [Fact]
    public async Task SetCornerTangents_PinsBothArms()
    {
        using IDisposable navData = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb!);
        (AirportEditorViewModel vm, ValidationSeams seams, FilletCornerReport built) = await OpenOakOnCornerAsync(IsPinnableBuilt);
        using IDisposable owner = vm;

        vm.SetCornerTangents(40, 40);

        CornerFilletOverride entry = EntryOf(vm, built);
        Assert.Equal((40.0, 40.0), (entry.TangentAFt!.Value, entry.TangentBFt!.Value));
        Assert.Equal((40.0, 40.0), (vm.CornerPinA!.Value, vm.CornerPinB!.Value));
        Assert.Equal("Undo Pin tangent points", vm.UndoDescription);
        await SettleAsync(vm, seams);
        FilletCornerReport row = RowOf(vm.FilletReport, built);
        Assert.Equal(40, row.TangentA!.DistanceFt, 0.5);
        Assert.Equal(40, row.TangentB!.DistanceFt, 0.5);
    }

    [Fact]
    public async Task SetCornerTangents_WithOnePin_IsRefused()
    {
        using IDisposable navData = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb!);
        (AirportEditorViewModel vm, ValidationSeams seams, _) = await OpenOakOnCornerAsync(IsPinnableBuilt);
        using IDisposable owner = vm;
        CornerFilletOverrides before = vm.FilletDraft;
        int gates = seams.Gates.Count;

        vm.SetCornerTangents(40, null);

        Assert.Same(before, vm.FilletDraft);
        Assert.Null(vm.UndoDescription);
        Assert.Equal(gates, seams.Gates.Count);
    }

    [Fact]
    public async Task TheSameEditTwice_RecordsOnce()
    {
        using IDisposable navData = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb!);
        (AirportEditorViewModel vm, _, _) = await OpenOakOnCornerAsync(IsPinnableBuilt);
        using IDisposable owner = vm;
        CornerFilletOverrides baseline = vm.FilletBaseline;
        vm.SetCornerRadius(60);
        CornerFilletOverrides once = vm.FilletDraft;

        vm.SetCornerRadius(60);

        Assert.Same(once, vm.FilletDraft);
        vm.UndoCommand.Execute(null);
        Assert.Same(baseline, vm.FilletDraft);
        Assert.Null(vm.UndoDescription);
    }

    [Fact]
    public async Task DocumentEditThenFilletEdit_UndoesTheFilletEditFirst()
    {
        using IDisposable navData = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb!);
        (AirportEditorViewModel vm, _, _) = await OpenOakOnCornerAsync(IsPinnableBuilt);
        using IDisposable owner = vm;
        AirportMapDocument opened = vm.Document!;
        CornerFilletOverrides baseline = vm.FilletDraft;
        vm.AddFeature("parking", Point);
        AirportMapDocument edited = vm.Document!;
        vm.SetCornerRadius(60);

        vm.UndoCommand.Execute(null);

        Assert.Same(baseline, vm.FilletDraft);
        Assert.Same(edited, vm.Document);

        vm.UndoCommand.Execute(null);

        Assert.Same(opened, vm.Document);
        Assert.Same(baseline, vm.FilletDraft);
        Assert.False(vm.IsDirty);
    }

    [Fact]
    public async Task FilletEditThenDocumentEdit_UndoOnce_KeepsTheDraft()
    {
        using IDisposable navData = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb!);
        (AirportEditorViewModel vm, _, _) = await OpenOakOnCornerAsync(IsPinnableBuilt);
        using IDisposable owner = vm;
        AirportMapDocument opened = vm.Document!;
        vm.SetCornerRadius(60);
        CornerFilletOverrides edited = vm.FilletDraft;
        vm.AddFeature("parking", Point);

        vm.UndoCommand.Execute(null);

        Assert.Same(opened, vm.Document);
        Assert.Same(edited, vm.FilletDraft);
        Assert.Equal("Undo Set fillet radius", vm.UndoDescription);
    }

    [Fact]
    public async Task ResetCorner_RemovesTheEntry_AsOneStep()
    {
        using IDisposable navData = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb!);
        (AirportEditorViewModel vm, _, FilletCornerReport built) = await OpenOakOnCornerAsync(IsPinnableBuilt);
        using IDisposable owner = vm;
        vm.SetCornerRadius(60);
        vm.SetCornerTangents(40, 40);
        CornerFilletOverrides pinned = vm.FilletDraft;
        Assert.True(vm.CanResetCorner);

        vm.ResetCornerCommand.Execute(null);

        Assert.DoesNotContain(vm.FilletDraft.Entries, e => e.HasSameKey(SuppressOf(built)));
        Assert.False(vm.CanResetCorner);
        Assert.Equal("Undo Reset corner", vm.UndoDescription);
        vm.UndoCommand.Execute(null);
        Assert.Same(pinned, vm.FilletDraft);
    }

    [Fact]
    public async Task OpeningAnotherMap_ClearsUndo_AndTakesTheNewBaseline()
    {
        using IDisposable navData = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb!);
        (AirportEditorViewModel vm, _, _) = await OpenOakOnCornerAsync(IsPinnableBuilt);
        using IDisposable owner = vm;
        vm.SetCornerRadius(60);

        await vm.OpenFilePathAsync(_folder.WriteFile("oak2.geojson", AirportEditorTestFolder.OakText));

        Assert.Null(vm.UndoDescription);
        Assert.False(vm.UndoCommand.CanExecute(null));
        Assert.Same(vm.FilletBaseline, vm.FilletDraft);
    }

    [Fact]
    public async Task UndoAfterWriteSidecar_ShowsTheEditUnwrittenAgain()
    {
        using IDisposable navData = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb!);
        string checkout = FilletCheckout("");
        (AirportEditorViewModel vm, ValidationSeams seams, _) = await OpenOakOnCornerAsync(IsPinnableBuilt, checkout);
        using IDisposable owner = vm;
        vm.SetCornerSuppress(true);
        Assert.True(await WriteSettledAsync(vm, seams));
        Assert.False(vm.HasUnwrittenSidecarChanges);

        vm.UndoCommand.Execute(null);

        Assert.True(vm.HasUnwrittenSidecarChanges);
    }

    [Fact]
    public async Task UndoAndRedo_EachStartOneValidationRun()
    {
        using IDisposable navData = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb!);
        (AirportEditorViewModel vm, ValidationSeams seams, _) = await OpenOakOnCornerAsync(IsPinnableBuilt);
        using IDisposable owner = vm;
        vm.SetCornerRadius(60);
        int gates = seams.Gates.Count;

        vm.UndoCommand.Execute(null);

        Assert.Equal(gates + 1, seams.Gates.Count);

        vm.RedoCommand.Execute(null);

        Assert.Equal(gates + 2, seams.Gates.Count);
    }

    [Fact]
    public async Task UndoOfTheMapAndTheDraft_RestoresBoth_WithOneRun()
    {
        using IDisposable navData = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb!);
        (AirportEditorViewModel vm, ValidationSeams seams, FilletCornerReport built) = await OpenOakOnCornerAsync(IsPinnableBuilt);
        using IDisposable owner = vm;
        AirportMapDocument opened = vm.Document!;
        CornerFilletOverrides baseline = vm.FilletDraft;
        vm.AddFeature("parking", Point);
        vm.ReplaceFilletDraft(new CornerFilletOverrides([SuppressOf(built)]));
        int gates = seams.Gates.Count;

        vm.UndoCommand.Execute(null);

        Assert.Same(opened, vm.Document);
        Assert.Same(baseline, vm.FilletDraft);
        Assert.Equal(gates + 1, seams.Gates.Count);
    }

    [Fact]
    public async Task AnAppliedSidecarEntryWithRoundedBearings_IsTheCornersEntry()
    {
        FilletCornerReport built;
        using (IDisposable plain = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb!))
        {
            (AirportEditorViewModel probe, _, built) = await OpenOakOnCornerAsync(IsPinnableBuilt);
            probe.Dispose();
        }

        CornerFilletOverride rounded = SuppressOf(built) with
        {
            BearingA = Math.Round(built.BearingA!.Value),
            BearingB = Math.Round(built.BearingB!.Value),
        };
        Assert.NotEqual(built.BearingA!.Value, rounded.BearingA);
        var sidecars = new AirportSidecarCatalog([new AirportSidecar("OAK") { CornerFillets = [rounded] }]);
        using IDisposable navData = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb!.WithAirportSidecars(sidecars));
        (AirportEditorViewModel vm, _, _) = await OpenOakOnCornerAsync(AirportEditorCornerKey.Of(built)!.Matches);
        using IDisposable owner = vm;

        Assert.True(vm.CornerSuppress);
        Assert.True(vm.CanResetCorner);

        vm.SetCornerRadius(60);
        vm.SetCornerSuppress(false);

        CornerFilletOverride entry = Assert.Single(vm.FilletDraft.Entries);
        Assert.Equal((false, 60.0, rounded.BearingA, rounded.BearingB), (entry.Suppress, entry.RadiusFt!.Value, entry.BearingA, entry.BearingB));
    }

    [Fact]
    public async Task CornerRadiusError_ClearsWhenUndoResetsTheRadius()
    {
        using IDisposable navData = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb!);
        (AirportEditorViewModel vm, _, _) = await OpenOakOnCornerAsync(IsPinnableBuilt);
        using IDisposable owner = vm;
        vm.SetCornerRadius(60);
        Assert.False(vm.CommitCornerRadius(vm.SelectedCorner!, "abc"));
        Assert.Equal(AirportEditorViewModel.RadiusErrorText, vm.CornerRadiusError);

        vm.UndoCommand.Execute(null);

        Assert.Equal("", vm.CornerRadiusText);
        Assert.Null(vm.CornerRadiusError);
    }

    // What forcing the first forceable skipped corner of the committed OAK map gives, measured on the real generator.
    private static readonly (FilletCornerOutcome, FilletSkipReason?, FilletOverrideEffect?, FilletSkipReason?) ForcedOutcome = (
        FilletCornerOutcome.Skipped,
        FilletSkipReason.Collinear,
        FilletOverrideEffect.Rejected,
        FilletSkipReason.NoTurn
    );

    // A built pair corner whose two arms both take a pin at 40 ft.
    private static bool IsPinnableBuilt(FilletCornerReport c) =>
        (c.Outcome == FilletCornerOutcome.Built)
        && (AirportEditorCornerKey.Of(c) is not null)
        && (c.PinRangeA is { MinFt: <= 40, MaxFt: >= 40 })
        && (c.PinRangeB is { MinFt: <= 40, MaxFt: >= 40 });

    private static bool IsForceableSkip(FilletCornerReport c) =>
        (c.Outcome == FilletCornerOutcome.Skipped)
        && (AirportEditorCornerKey.Of(c) is not null)
        && (c.SkipReason is { } reason)
        && AirportEditorCornerText.IsForceable(reason);

    // Opens OAK with every validation run on the real generator with the run's draft, and selects the first corner the
    // predicate takes in Fillet mode.
    private async Task<(AirportEditorViewModel Vm, ValidationSeams Seams, FilletCornerReport Corner)> OpenOakOnCornerAsync(
        Func<FilletCornerReport, bool> pick,
        string? checkout = null
    )
    {
        var seams = new ValidationSeams { Answer = (target, _) => Task.FromResult(DraftOutcome(target)) };
        AirportEditorViewModel vm = EditorWith(seams);
        if (checkout is not null)
        {
            vm.SidecarCheckoutFolder = () => checkout;
        }

        await vm.OpenFilePathAsync(_folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText));
        FilletCornerReport corner = vm.FilletReport.Corners.First(pick);
        vm.PickMode(AirportEditorMode.Fillet);
        vm.SelectCorner(AirportEditorCornerKey.Of(corner));
        Assert.NotNull(vm.SelectedCornerReport);
        return (vm, seams, corner);
    }

    // Lets the newest debounced validation run go, and waits for it.
    // Writes the sidecar while every validation gate opens, as the debounce would.
    private static async Task<bool> WriteSettledAsync(AirportEditorViewModel vm, ValidationSeams seams)
    {
        Task<bool> write = vm.WriteSidecarNowAsync();
        while (!write.IsCompleted)
        {
            foreach (ValidationGate gate in seams.Gates)
            {
                gate.Elapse();
            }

            await Task.Delay(10);
        }

        return await write;
    }

    private static async Task SettleAsync(AirportEditorViewModel vm, ValidationSeams seams)
    {
        seams.Gates[^1].Elapse();
        await vm.ValidationLoad;
    }

    private static CornerFilletOverride EntryOf(AirportEditorViewModel vm, FilletCornerReport corner) =>
        Assert.Single(vm.FilletDraft.Entries, e => e.HasSameKey(SuppressOf(corner)));

    private static FilletCornerReport RowOf(FilletReport report, FilletCornerReport corner) =>
        Assert.Single(report.Corners, c => AirportEditorCornerKey.Of(corner)!.Matches(c));

    private const string CheckoutEntryJson = "{ \"apex\": [-122.2, 37.7], \"taxiways\": [\"A\", \"B\"], \"bearings\": [0, 90], \"suppress\": true }";

    private static readonly CornerFilletOverride CheckoutCorner = new(
        37.7,
        -122.2,
        "A",
        "B",
        0.0,
        90.0,
        Suppress: true,
        RadiusFt: null,
        Force: false,
        TangentAFt: null,
        TangentBFt: null
    );

    // A YAAT source checkout whose ZOA oak.json holds KOAK and the given text after its airport id.
    private string FilletCheckout(string afterAirportId)
    {
        string root = Path.Combine(_folder.Root, "checkout");
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(root).FullName, "yaat.slnx"), "<Solution />");
        string airports = Directory.CreateDirectory(Path.Combine(root, "src", "Yaat.Sim", "Data", "ARTCCs", "ZOA", "Airports")).FullName;
        File.WriteAllText(Path.Combine(airports, "oak.json"), "{\n  \"airportId\": \"KOAK\"" + afterAirportId + "\n}\n");
        return root;
    }

    [Fact]
    public async Task HelipadFlag_OnAParking_DraftsTheChange_AndWriteSidecarWritesIt()
    {
        string checkout = FilletCheckout("");
        using AirportEditorViewModel vm = await OpenOakWithCheckoutAsync(new FakeAirportEditorPrompts(), checkout);
        string stand = SelectParking(vm);
        Assert.True(vm.CanFlagHelipad);
        Assert.False(vm.IsSelectedParkingHelipad);

        vm.SetHelipadFlag(FeatureName(vm.SelectedFeature!)!, true);

        Assert.True(vm.HasUnwrittenSidecarChanges);
        Assert.True(vm.UnwrittenSidecarKinds.HasFlag(UnwrittenSidecarKinds.Helipads));
        Assert.True(vm.WriteSidecarCommand.CanExecute(null));
        Assert.False(vm.IsDirty);

        Assert.True(await vm.WriteSidecarNowAsync());

        string sidecar = Path.Combine(checkout, "src", "Yaat.Sim", "Data", "ARTCCs", "ZOA", "Airports", "oak.json");
        JsonArray written = JsonNode.Parse(File.ReadAllText(sidecar))!["helipads"]!.AsArray();
        Assert.Equal([stand.ToUpperInvariant()], written.Select(n => n!.GetValue<string>()));
        Assert.False(vm.HasUnwrittenSidecarChanges);
        Assert.True(vm.IsSelectedParkingHelipad);
    }

    [Fact]
    public async Task HelipadFlag_SetBackToBaseline_LeavesNothingUnwritten()
    {
        using AirportEditorViewModel vm = await OpenOakWithCheckoutAsync(new FakeAirportEditorPrompts(), FilletCheckout(""));
        SelectParking(vm);

        vm.SetHelipadFlag(FeatureName(vm.SelectedFeature!)!, true);
        vm.SetHelipadFlag(FeatureName(vm.SelectedFeature!)!, false);

        Assert.False(vm.IsSelectedParkingHelipad);
        Assert.False(vm.HasUnwrittenSidecarChanges);
        Assert.False(vm.WriteSidecarCommand.CanExecute(null));
    }

    [Fact]
    public async Task HelipadFlag_TheValidationLayoutBuildsTheHelipad()
    {
        using AirportEditorViewModel vm = await OpenOakWithCheckoutAsync(new FakeAirportEditorPrompts(), FilletCheckout(""));
        string stand = SelectParking(vm);
        Assert.NotNull(vm.Validation!.Layout!.FindParkingByName(stand));

        vm.SetHelipadFlag(FeatureName(vm.SelectedFeature!)!, true);
        await vm.ValidationLoad;

        Assert.NotNull(vm.Validation!.Layout!.FindHelipadByName(stand));
        Assert.Null(vm.Validation!.Layout!.FindParkingByName(stand));
    }

    [Fact]
    public async Task HelipadFlag_NotOfferedForATaxiway()
    {
        using AirportEditorViewModel vm = await OpenOakWithCheckoutAsync(new FakeAirportEditorPrompts(), FilletCheckout(""));
        vm.SelectedFeatureIndex = FirstTaxiway(vm.Document!);

        Assert.False(vm.CanFlagHelipad);
        Assert.NotNull(vm.SetHelipadFlag(FeatureName(vm.SelectedFeature!)!, true));
        Assert.False(vm.HasUnwrittenSidecarChanges);
    }

    [Fact]
    public async Task HelipadFlag_FlaggedStand_GateAreaPanelRefuses()
    {
        using AirportEditorViewModel vm = await OpenOakWithCheckoutAsync(new FakeAirportEditorPrompts(), FilletCheckout(""));
        string stand = SelectParking(vm);
        Assert.Null(vm.GateAreaPanel!.Refusal);

        vm.SetHelipadFlag(FeatureName(vm.SelectedFeature!)!, true);

        Assert.Equal($"{stand} is flagged as a helipad, so it is never arrival parking and cannot be tagged.", vm.GateAreaPanel!.Refusal);
    }

    [Fact]
    public async Task HelipadFlag_Discard_DropsIt()
    {
        var prompts = new FakeAirportEditorPrompts { SidecarChoice = UnsavedSidecarChoice.Discard };
        using AirportEditorViewModel vm = await OpenOakWithCheckoutAsync(prompts, FilletCheckout(""));
        SelectParking(vm);
        vm.SetHelipadFlag(FeatureName(vm.SelectedFeature!)!, true);

        Assert.True(await vm.CanCloseAsync());

        Assert.Single(prompts.SidecarQuestions);
        Assert.False(vm.HasUnwrittenSidecarChanges);
        Assert.False(vm.IsSelectedParkingHelipad);
    }

    private async Task<AirportEditorViewModel> OpenOakWithCheckoutAsync(FakeAirportEditorPrompts prompts, string checkout)
    {
        var vm = new AirportEditorViewModel(_folder.Loader(), prompts, NoAirportImagery.Instance, null) { SidecarCheckoutFolder = () => checkout };
        await vm.OpenFilePathAsync(_folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText));
        return vm;
    }

    // Selects the map's first named parking and returns its name.
    private static string SelectParking(AirportEditorViewModel vm)
    {
        AirportMapDocument document = vm.Document!;
        vm.SelectedFeatureIndex = Enumerable
            .Range(0, document.Features.Count)
            .First(i => (document.Features[i].FeatureType == "parking") && (!string.IsNullOrWhiteSpace(FeatureName(document.Features[i]))));
        return FeatureName(vm.SelectedFeature!)!.Trim();
    }

    // The catalog's corner fillet overrides for the open map's airport, as the editor looks them up.
    private static CornerFilletOverrides CatalogFillets(AirportEditorViewModel vm) =>
        (NavigationDatabase.InstanceOrNull?.AirportSidecars ?? AirportSidecarCatalog.Empty).GetCornerFillets(vm.AirportId ?? "map");

    // The shared parse with the run's own corner fillet overrides, as the real runner builds it.
    private static AirportEditorValidationOutcome DraftOutcome(AirportEditorValidationTarget target)
    {
        var inputs = new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: target.CornerFillets, Helipads: []);
        return new AirportEditorValidationOutcome(AirportMapValidation.Run(target.Document, target.LayoutId, target.Airport, inputs), null);
    }

    // A suppress override keyed on the corner's apex, taxiway names and arm bearings.
    private static CornerFilletOverride SuppressOf(FilletCornerReport corner) =>
        new(
            corner.ApexLat,
            corner.ApexLon,
            corner.TaxiwayA!.Trim().ToUpperInvariant(),
            corner.TaxiwayB!.Trim().ToUpperInvariant(),
            corner.BearingA!.Value,
            corner.BearingB!.Value,
            Suppress: true,
            RadiusFt: null,
            Force: false,
            TangentAFt: null,
            TangentBFt: null
        );

    private static void AssertSuppressed(FilletReport report, FilletCornerReport corner)
    {
        FilletCornerReport row = Assert.Single(
            report.Corners,
            c =>
                (c.ApexLat == corner.ApexLat)
                && (c.ApexLon == corner.ApexLon)
                && (c.TaxiwayA == corner.TaxiwayA)
                && (c.TaxiwayB == corner.TaxiwayB)
                && (c.BearingA == corner.BearingA)
                && (c.BearingB == corner.BearingB)
        );
        Assert.Equal(
            (FilletCornerOutcome.Skipped, FilletSkipReason.Suppressed, 0),
            (row.Outcome, row.SkipReason!.Value, row.AppliedOverrideIndex!.Value)
        );
    }

    private AirportEditorViewModel EditorWith(ValidationSeams seams) =>
        new(_folder.Loader(), new FakeAirportEditorPrompts(), NoAirportImagery.Instance, null)
        {
            ValidationDelay = seams.Delay,
            ValidationWork = seams.Work,
        };

    private Task<AirportEditorViewModel> OpenOakAsync() => OpenOakAsync(new FakeAirportEditorPrompts());

    private async Task<AirportEditorViewModel> OpenOakAsync(FakeAirportEditorPrompts prompts)
    {
        string oak = _folder.WriteFile("oak.geojson", AirportEditorTestFolder.OakText);
        var vm = new AirportEditorViewModel(_folder.Loader(), prompts, NoAirportImagery.Instance, null);
        await vm.OpenFilePathAsync(oak);
        return vm;
    }

    private static int FirstTaxiway(AirportMapDocument document) =>
        document.Features.Select((f, i) => (f, i)).First(x => x.f.FeatureType == "taxiway").i;

    private static int FirstOfType(AirportMapDocument document, string type) =>
        document.Features.Select((f, i) => (f, i)).First(x => x.f.FeatureType == type).i;
}

/// <summary>
/// Drives an <see cref="AirportEditorViewModel"/>'s validation runner: the debounce elapses only when the test says, so no
/// test sleeps, and every run is recorded with its token so a test can see that a newer edit cancelled an older run.
/// </summary>
internal sealed class ValidationSeams
{
    private readonly Lock _lock = new();
    private readonly List<ValidationGate> _gates = [];
    private readonly List<AirportEditorValidationTarget> _runs = [];

    /// <summary>Gets the result every run answers with unless <see cref="Answer"/> says otherwise.</summary>
    public AirportMapValidationResult Result { get; } = new(null, []);

    /// <summary>Gets or sets what a run answers with; null for <see cref="Result"/>, at once.</summary>
    public Func<AirportEditorValidationTarget, CancellationToken, Task<AirportEditorValidationOutcome>>? Answer { get; set; }

    public IReadOnlyList<ValidationGate> Gates
    {
        get
        {
            lock (_lock)
            {
                return [.. _gates];
            }
        }
    }

    public IReadOnlyList<AirportEditorValidationTarget> Runs
    {
        get
        {
            lock (_lock)
            {
                return [.. _runs];
            }
        }
    }

    public Task Delay(TimeSpan delay, CancellationToken ct)
    {
        _ = delay; // The fake ignores the interval: each call waits on a gate the test opens.
        var gate = new ValidationGate(ct);
        lock (_lock)
        {
            _gates.Add(gate);
        }

        return gate.Task;
    }

    public Task<AirportEditorValidationOutcome> Work(AirportEditorValidationTarget target, CancellationToken ct)
    {
        lock (_lock)
        {
            _runs.Add(target);
        }

        return Answer?.Invoke(target, ct) ?? Task.FromResult(new AirportEditorValidationOutcome(Result, null));
    }
}

/// <summary>
/// Holds each validation parse until the test releases it, signals when each one starts, and counts how many run at once.
/// </summary>
internal sealed class ParseGate(AirportMapValidationResult result)
{
    private readonly Lock _lock = new();
    private readonly List<TaskCompletionSource> _entered = [];
    private readonly List<TaskCompletionSource> _releases = [];
    private int _started;
    private int _inside;

    /// <summary>Gets the most parses that ran at once.</summary>
    public int MostInside { get; private set; }

    public async Task<AirportEditorValidationOutcome> Answer(AirportEditorValidationTarget target, CancellationToken ct)
    {
        _ = target;
        _ = ct;
        TaskCompletionSource release;
        lock (_lock)
        {
            _inside++;
            MostInside = Math.Max(MostInside, _inside);
            int index = _started++;
            release = Slot(_releases, index);
            Slot(_entered, index).TrySetResult();
        }

        await release.Task;
        lock (_lock)
        {
            _inside--;
        }

        return new AirportEditorValidationOutcome(result, null);
    }

    /// <summary>Completes once the parse with this place in start order has started.</summary>
    public Task Entered(int index)
    {
        lock (_lock)
        {
            return Slot(_entered, index).Task;
        }
    }

    public void Release(int index)
    {
        TaskCompletionSource release;
        lock (_lock)
        {
            release = Slot(_releases, index);
        }

        release.TrySetResult();
    }

    private static TaskCompletionSource Slot(List<TaskCompletionSource> slots, int index)
    {
        while (slots.Count <= index)
        {
            slots.Add(new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        }

        return slots[index];
    }
}

/// <summary>One debounce wait: elapsing lets its run go on, and cancelling it reports the cancellation its token carries.</summary>
internal sealed class ValidationGate
{
    private readonly TaskCompletionSource _elapsed = new();

    public ValidationGate(CancellationToken token)
    {
        Token = token;
        token.Register(() => _elapsed.TrySetCanceled(token));
    }

    public CancellationToken Token { get; }

    public Task Task => _elapsed.Task;

    public void Elapse() => _elapsed.TrySetResult();
}

/// <summary>Answers the Airport Editor's prompts with fixed values; null is a cancel.</summary>
internal sealed class FakeAirportEditorPrompts : IAirportEditorPrompts
{
    public string? AirportId { get; set; }

    public string? File { get; set; }

    public string? Folder { get; set; }

    public Task<string?> AskAirportIdAsync() => Task.FromResult(AirportId);

    public Task<string?> PickMapFileAsync() => Task.FromResult(File);

    public Task<string?> PickMapFolderAsync() => Task.FromResult(Folder);

    /// <summary>Gets the paths the export picker answers with, in order; none left is a cancel.</summary>
    public Queue<string?> ExportPicks { get; } = new();

    /// <summary>Gets the path each export picker opened prefilled with.</summary>
    public List<string> ExportSuggestions { get; } = [];

    /// <summary>Gets the answers to the comment warning, in order; none left is a cancel.</summary>
    public Queue<MapOverwriteChoice> OverwriteChoices { get; } = new();

    /// <summary>Gets each comment warning asked: the file's name and its comment lines.</summary>
    public List<(string FileName, MapCommentLines Comments)> OverwriteQuestions { get; } = [];

    /// <summary>Gets or sets the answer to the unsaved-changes question.</summary>
    public UnsavedMapChoice UnsavedChoice { get; set; } = UnsavedMapChoice.Cancel;

    /// <summary>Gets the map name each unsaved-changes question named.</summary>
    public List<string> UnsavedQuestions { get; } = [];

    /// <summary>Gets the airport id, file name or folder name each unsaved-changes question named as about to open, or null when closing.</summary>
    public List<string?> UnsavedOpeningNames { get; } = [];

    public Task<string?> PickExportFileAsync(string suggestedPath)
    {
        ExportSuggestions.Add(suggestedPath);
        return Task.FromResult(ExportPicks.Count > 0 ? ExportPicks.Dequeue() : null);
    }

    public Task<MapOverwriteChoice> AskOverwriteCommentsAsync(string fileName, MapCommentLines comments)
    {
        OverwriteQuestions.Add((fileName, comments));
        return Task.FromResult(OverwriteChoices.Count > 0 ? OverwriteChoices.Dequeue() : MapOverwriteChoice.Cancel);
    }

    public Task<UnsavedMapChoice> AskUnsavedMapChangesAsync(string mapName, string? openingName)
    {
        UnsavedQuestions.Add(mapName);
        UnsavedOpeningNames.Add(openingName);
        return Task.FromResult(UnsavedChoice);
    }

    /// <summary>Gets or sets the answer to the unwritten-sidecar question.</summary>
    public UnsavedSidecarChoice SidecarChoice { get; set; } = UnsavedSidecarChoice.Discard;

    /// <summary>Gets the airport each unwritten-sidecar question named.</summary>
    public List<string> SidecarQuestions { get; } = [];

    public Task<UnsavedSidecarChoice> AskUnsavedSidecarAsync(string airportName, bool closing)
    {
        SidecarQuestions.Add(airportName);
        return Task.FromResult(SidecarChoice);
    }
}
