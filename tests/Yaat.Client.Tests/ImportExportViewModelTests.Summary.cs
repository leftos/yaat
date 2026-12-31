using Xunit;
using Yaat.Client.ViewModels;

namespace Yaat.Client.Tests;

public partial class ImportExportViewModelTests
{
    [Fact]
    public void Export_WithNothingTicked_DoesNotCountZeroItems()
    {
        ImportExportViewModel vm = NewViewModel(NewTarget(), [], ImportExportTab.Export);

        Assert.False(vm.CanExport);
        Assert.DoesNotContain("0", vm.ExportSummary);
    }
}
