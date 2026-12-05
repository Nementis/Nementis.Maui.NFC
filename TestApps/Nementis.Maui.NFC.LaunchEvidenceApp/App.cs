namespace Nementis.Maui.NFC.LaunchEvidenceApp;

public sealed class App(IServiceProvider services) : Application {
  protected override Window CreateWindow(IActivationState? activationState) =>
    new(services.GetRequiredService<EvidencePage>());
}
