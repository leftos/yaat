using System.Collections.Specialized;
using System.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Yaat.Client.Tdls.ViewModels;

namespace Yaat.Client.ViewModels;

/// <summary>
/// Multi-facility vTDLS commands — opens additional
/// <see cref="VTdlsDockEntryViewModel"/> instances for facilities the student
/// position can access, and closes non-student entries. The student entry
/// itself (index 0 in <see cref="TdlsEntries"/>) is constructed once in the
/// main VM constructor and follows the scenario lifecycle.
///
/// Each entry is a top-level TabItem in the main window, adjacent to the
/// Strips tabs. Mirrors the Strips multi-instance pattern.
/// </summary>
public partial class MainViewModel
{
    /// <summary>
    /// Opens a new vTDLS tab for the given facility id. Called from the main
    /// window's View → 'New vTDLS Tab…' picker, which iterates the student
    /// entry's <see cref="VTdlsViewModel.AccessibleFacilities"/>. New entries
    /// start docked (<see cref="VTdlsDockEntryViewModel.IsPoppedOut"/> = false)
    /// and can be popped out via the header action.
    /// Idempotent: if an entry for the facility already exists, dock it.
    /// </summary>
    [RelayCommand]
    public async Task OpenTdlsEntryForFacilityAsync(string facilityId)
    {
        if (string.IsNullOrEmpty(facilityId))
        {
            return;
        }

        // Existing entry? Just dock it back if it was popped out.
        VTdlsDockEntryViewModel? existing = FindTdlsEntry(facilityId);
        if (existing is not null)
        {
            existing.IsPoppedOut = false;
            return;
        }

        var vm = new VTdlsViewModel(_connection, SendCommandForViewCoreAsync, () => _preferences.UserInitials)
        {
            IsDarkMode = CurrentAppIsDark,
            ZoomScale = _preferences.TdlsZoomPercent / 100.0,
        };
        var entry = new VTdlsDockEntryViewModel(vm, isStudentEntry: false);
        TdlsEntries.Add(entry);

        await vm.SwitchFacilityAsync(facilityId);
        await vm.RefreshAccessibleFacilitiesAsync();
    }

    /// <summary>
    /// The vTDLS tab showing <paramref name="facilityId"/>, the student's included, or null. vTDLS keeps one tab per
    /// facility; this is the one match rule (ordinal) for that, shared by the open command and layout apply.
    /// </summary>
    public VTdlsDockEntryViewModel? FindTdlsEntry(string facilityId) => TdlsEntries.FirstOrDefault(e => e.Vm.FacilityId == facilityId);

    /// <summary>Applies a page-zoom percent to every open vTDLS tab. Used by the
    /// Settings live preview / apply / revert paths.</summary>
    public void ApplyTdlsZoomPercent(int percent)
    {
        double scale = percent / 100.0;
        foreach (VTdlsDockEntryViewModel entry in TdlsEntries)
        {
            entry.Vm.ZoomScale = scale;
        }
    }

    /// <summary>
    /// Whether the app theme is currently dark. The main window keeps it in step with the app's actual theme variant;
    /// a new vTDLS tab opens in this mode.
    /// </summary>
    public bool CurrentAppIsDark { get; set; } = true;

    /// <summary>
    /// Follows an app theme switch: every open vTDLS tab takes the app's mode. The Facility Menu's Dark Mode toggle
    /// stays a temporary override until the next switch.
    /// </summary>
    public void ApplyAppTheme(bool isDark)
    {
        CurrentAppIsDark = isDark;
        foreach (VTdlsDockEntryViewModel entry in TdlsEntries)
        {
            entry.Vm.IsDarkMode = isDark;
        }
    }

    private void OnTdlsDarkModeChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(VTdlsViewModel.IsDarkMode) || sender is not VTdlsViewModel changed)
        {
            return;
        }

        // Not saved: the app theme drives vTDLS, and the Facility Menu toggle is a temporary override.
        // Fan out to every other open vTDLS tab so they stay in sync — upstream
        // treats Dark Mode as a per-user global, not per-tab.
        foreach (VTdlsDockEntryViewModel entry in TdlsEntries)
        {
            if (entry.Vm.IsDarkMode != changed.IsDarkMode)
            {
                entry.Vm.IsDarkMode = changed.IsDarkMode;
            }
        }
    }

    /// <summary>
    /// Closes a non-student vTDLS tab. The student entry stays because it's the
    /// position's own facility — the user can pop it out but not remove it.
    /// Non-student tabs are closed via the × button on the tab header.
    /// </summary>
    [RelayCommand]
    public void CloseTdlsEntry(VTdlsDockEntryViewModel entry)
    {
        if (entry.IsStudentEntry)
        {
            return;
        }
        TdlsEntries.Remove(entry);
    }

    private void OnTdlsEntriesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is not null)
        {
            foreach (VTdlsDockEntryViewModel added in e.NewItems)
            {
                SubscribeTdlsEntry(added);
            }
        }
        if (e.OldItems is not null)
        {
            foreach (VTdlsDockEntryViewModel removed in e.OldItems)
            {
                UnsubscribeTdlsEntry(removed);
            }
        }
        OnTabPoppedOutChanged();
    }

    private void SubscribeTdlsEntry(VTdlsDockEntryViewModel entry)
    {
        entry.PropertyChanged += OnTdlsEntryPropertyChanged;
        entry.Vm.PropertyChanged += OnTdlsDarkModeChanged;
    }

    private void UnsubscribeTdlsEntry(VTdlsDockEntryViewModel entry)
    {
        entry.PropertyChanged -= OnTdlsEntryPropertyChanged;
        entry.Vm.PropertyChanged -= OnTdlsDarkModeChanged;
    }

    private void OnTdlsEntryPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(VTdlsDockEntryViewModel.IsPoppedOut))
        {
            if (sender is VTdlsDockEntryViewModel entry && entry.IsStudentEntry)
            {
                _preferences.SetPoppedOut("VTdls", entry.IsPoppedOut);
            }
            OnTabPoppedOutChanged();
        }
    }
}
