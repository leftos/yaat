using System.Collections.Specialized;
using System.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Yaat.Client.Models;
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
            IsDarkMode = TdlsIsDark(_preferences.TdlsTheme),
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
    /// under <see cref="TdlsThemeMode.FollowApp"/> vTDLS takes this mode.
    /// </summary>
    public bool CurrentAppIsDark { get; set; } = true;

    /// <summary>True while this view-model sets the vTDLS tabs' mode itself, so the change is not read as a hand toggle.</summary>
    private bool _applyingTdlsTheme;

    /// <summary>Whether vTDLS draws dark under <paramref name="mode"/>: fixed for Light and Dark, the app's mode otherwise.</summary>
    private bool TdlsIsDark(TdlsThemeMode mode) =>
        mode switch
        {
            TdlsThemeMode.Light => false,
            TdlsThemeMode.Dark => true,
            _ => CurrentAppIsDark,
        };

    /// <summary>Follows an app theme switch: every open vTDLS tab takes the saved vTDLS theme, the app's mode under Follow app theme.</summary>
    public void ApplyAppTheme(bool isDark)
    {
        CurrentAppIsDark = isDark;
        ApplyTdlsTheme(_preferences.TdlsTheme);
    }

    /// <summary>
    /// Shows every open vTDLS tab in <paramref name="mode"/> without saving it: the saved theme, or the one Settings
    /// previews.
    /// </summary>
    public void ApplyTdlsTheme(TdlsThemeMode mode) => SetTdlsDarkMode(TdlsIsDark(mode));

    private void SetTdlsDarkMode(bool isDark)
    {
        _applyingTdlsTheme = true;
        try
        {
            foreach (VTdlsDockEntryViewModel entry in TdlsEntries)
            {
                entry.Vm.IsDarkMode = isDark;
            }
        }
        finally
        {
            _applyingTdlsTheme = false;
        }
    }

    /// <summary>
    /// A hand toggle of one tab's Dark Mode (the Facility Menu): every tab takes it, since upstream treats Dark Mode as a
    /// per-user global, and it is saved as the vTDLS theme (Light or Dark), so it outlasts app theme changes and restarts.
    /// </summary>
    private void OnTdlsDarkModeChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_applyingTdlsTheme || (e.PropertyName != nameof(VTdlsViewModel.IsDarkMode)) || (sender is not VTdlsViewModel changed))
        {
            return;
        }

        _preferences.SetTdlsTheme(changed.IsDarkMode ? TdlsThemeMode.Dark : TdlsThemeMode.Light);
        SetTdlsDarkMode(changed.IsDarkMode);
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
