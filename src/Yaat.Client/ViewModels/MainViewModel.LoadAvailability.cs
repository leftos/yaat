namespace Yaat.Client.ViewModels;

/// <summary>What else is offered to whoever may load a scenario (<see cref="CanLoadScenario"/>), and follows it.</summary>
public partial class MainViewModel
{
    /// <summary>
    /// Export Room as Scenario is offered to the users who may load one (mentor/instructor in a room), once the room has
    /// an aircraft to export.
    /// </summary>
    public bool CanExportRoomAsScenario => CanLoadScenario && (Aircraft.Count > 0);

    private void WireLoadAvailability()
    {
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CanLoadScenario))
            {
                OnPropertyChanged(nameof(CanExportRoomAsScenario));
                LoadRecordingCommand.NotifyCanExecuteChanged();
            }
        };
        Aircraft.CollectionChanged += (_, _) => OnPropertyChanged(nameof(CanExportRoomAsScenario));
    }
}
