using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Xunit;
using Yaat.Client.ContextMenus;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.UI.Tests.Views;
using Yaat.Client.ViewModels;
using Yaat.Client.Views;
using Yaat.Sim.Commands;

namespace Yaat.Client.UI.Tests.ViewModels;

/// <summary>
/// The student position a menu offers a handoff to: how the view model names it from the online controllers and the acting
/// position, and what the menu row shows and sends.
/// </summary>
public class MainViewModelStudentPositionTests
{
    private const string Student = "OAK_APP";

    private static OnlineControllerDto Controller(string callsign, string? tcp, string? handoffCode) =>
        new(callsign, "Approach", "120.000", "NCT", "NorCal", "Tracon", tcp, null, "Real Name", true, true, handoffCode);

    private static PositionDisplayConfigDto Config(string callsign, string tcp) =>
        new([], [], [], tcp, new(callsign, "Name", "Radio", "120.000", "OAK", "Oakland", "Atct", tcp, TrackFacilityId: "NCT"), 3);

    private static MainViewModel WithStudent(string callsign)
    {
        var vm = new MainViewModel(new FakeFilePickerService());
        vm.SetStudentPosition(callsign);
        return vm;
    }

    [AvaloniaFact]
    public void Student_IsNamedByItsOnlineTcp_ThenItsHandoffCode()
    {
        MainViewModel vm = WithStudent(Student);
        vm.OnlineControllers.Add(Controller(Student, "3Y", "NCT3Y"));

        Assert.Equal(new MenuStudent(Student, null, "3Y"), ClientMenuHost.SessionOf(vm).Student);

        vm.OnlineControllers[0] = Controller(Student, null, "C33");

        Assert.Equal("C33", ClientMenuHost.SessionOf(vm).Student?.Code);
    }

    [AvaloniaFact]
    public void Student_AbsentFromTheOnlineList_IsNamedByTheActingCode_ThenItsCallsign()
    {
        MainViewModel vm = WithStudent(Student);
        vm.SetActivePositionFromServer(Config(Student, "3Y"));

        Assert.Equal(new MenuStudent(Student, "NCT", "3Y"), ClientMenuHost.SessionOf(vm).Student);

        vm.SetActivePositionFromServer(Config("SFO_DEP", "4U"));

        Assert.Equal(new MenuStudent(Student, "NCT", Student), ClientMenuHost.SessionOf(vm).Student);
    }

    [AvaloniaFact]
    public void Student_KeepsTheCallsignAsTheServerSentIt_AndForgetsTheFacilityOfAnotherStudent()
    {
        MainViewModel vm = WithStudent("Oak_App");
        vm.SetActivePositionFromServer(Config("Oak_App", "3Y"));

        Assert.Equal("Oak_App", ClientMenuHost.SessionOf(vm).Student?.Callsign);

        vm.SetStudentPosition("SFO_APP");

        Assert.Equal(new MenuStudent("SFO_APP", null, "SFO_APP"), ClientMenuHost.SessionOf(vm).Student);
    }

    [AvaloniaFact]
    public void NoStudentPosition_NamesNone() => Assert.Null(ClientMenuHost.SessionOf(new MainViewModel(new FakeFilePickerService())).Student);

    [AvaloniaFact]
    public void Row_NamesTheStudentsCode_AndSendsBareHandoff()
    {
        var host = new RecordingMenuHost("");
        MenuContext context = TestMenuContext.Create("N123AB", "AB", null, false, VfrCommandsForIfr.None);
        context = context with { Session = context.Session with { Student = new(Student, "NCT", "3Y") } };

        MenuItem item = Assert.IsType<MenuItem>(MenuCatalog.Get(MenuIds.TrackHandoffToStudent).Build(null, context, host));
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

        Assert.Equal("Hand off to 3Y", item.Header);
        Assert.Equal([("N123AB", "HO", "AB")], host.Sent);
    }
}
