using Nementis.Maui.NFC.ReferenceApp.ViewModels;

namespace Nementis.Maui.NFC.ReferenceApp.Views;

/// <summary>Displays side-effect-free diagnostics using compiled bindings; no NFC logic lives in the view.</summary>
public partial class DiagnosticsPage : ContentPage {
  /// <summary>Connects this window's observable report presentation.</summary>
  /// <param name="viewModel">The DI-created window-local workbench.</param>
  public DiagnosticsPage(WorkbenchViewModel viewModel) {
    InitializeComponent();
    BindingContext = viewModel;
  }
}
