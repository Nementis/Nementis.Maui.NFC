using Nementis.Maui.NFC.ReferenceApp.ViewModels;

namespace Nementis.Maui.NFC.ReferenceApp.Views;

/// <summary>Presents compiled command bindings and forms without owning sessions or executing NFC from event handlers.</summary>
public partial class WorkbenchPage : ContentPage {
  /// <summary>Connects the independently testable workbench.</summary>
  /// <param name="viewModel">The window-local view model created by DI.</param>
  public WorkbenchPage(WorkbenchViewModel viewModel) {
    InitializeComponent();
    BindingContext = viewModel;
  }
}
