using Microsoft.Extensions.Logging.Abstractions;
using Nementis.Maui.NFC.ReferenceApp.Models;
using Nementis.Maui.NFC.ReferenceApp.ViewModels;
using Xunit;

namespace Nementis.Maui.NFC.ReferenceApp.Tests;

/// <summary>Executes production CommunityToolkit commands to test consent, lifetime, cleanup and completion consumption.</summary>
public sealed class WorkbenchViewModelTests {
  /// <summary>Consumes the exact observer or task result while submitting only one live read for repeated discoveries.</summary>
  /// <param name="events">Whether to consume the completion notification rather than its task result.</param>
  /// <returns>Completion of one prepared scan/read/disposal.</returns>
  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task PreparedReadExecutesOnceAndUsesOneConsumptionChannel(bool events) {
    var service = new ConsumerService();
    var observer = new CompletionObserver();
    var vm = Create(service, observer: observer);
    vm.RunOnDiscovery = true;
    vm.UseCompletionEvents = events;
    await vm.ActivateAsync();
    var task = vm.StartCommand.ExecuteAsync(null);
    await service.Session.Ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
    var tag = new ConsumerTag { SessionId = service.Session.Id };
    var ndef = new ConsumerNdef { TagId = tag.Id, Observer = observer };
    tag.Views.Add(typeof(INfcNdefTag), ndef);
    service.Session.Discover(tag);
    service.Session.Discover(tag);
    await task.WaitAsync(TimeSpan.FromSeconds(5));
    Assert.Equal(1, service.Starts);
    Assert.Equal(1, ndef.Reads);
    Assert.True(service.Session.Disposed);
    Assert.Contains("Stopped", vm.SessionDetails);
    Assert.Equal(0, service.Session.Subscribers);
    Assert.Equal(0, tag.Subscribers);
    var marker = $"{(events ? "Completion event" : "Awaited task")}: operation {ndef.ReadResult.Context.OperationId}";
    Assert.Equal(1, vm.Output.Split(marker).Length - 1);
    await vm.DeactivateAsync();
    Assert.Equal(0, service.Subscribers);
  }

  /// <summary>Rejects consent before requesting NFC and clears no part of the unexecuted outcome as success.</summary>
  /// <returns>Completion of the declined prepared write.</returns>
  [Fact]
  public async Task DeclinedConsentNeverAcquiresScanner() {
    var service = new ConsumerService();
    var interaction = new ConsumerInteraction { Confirm = () => Task.FromResult(false) };
    var vm = Create(service, interaction);
    SelectWrite(vm);
    vm.RunOnDiscovery = true;
    await vm.ActivateAsync();
    await vm.StartCommand.ExecuteAsync(null);
    Assert.Equal(0, service.Starts);
    Assert.False(vm.IsScanning);
    await vm.DeactivateAsync();
  }

  /// <summary>Prevents a delayed dialog continuation from starting NFC after Shell departure.</summary>
  /// <returns>Completion of both departure and the subsequently answered dialog.</returns>
  [Fact]
  public async Task DepartureDuringConsentRejectsLateAcquisition() {
    var service = new ConsumerService();
    var consent = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    var interaction = new ConsumerInteraction { Confirm = () => consent.Task };
    var vm = Create(service, interaction);
    SelectWrite(vm);
    vm.RunOnDiscovery = true;
    await vm.ActivateAsync();
    var command = vm.StartCommand.ExecuteAsync(null);
    await interaction.Asked.Task;
    await vm.DeactivateAsync();
    consent.SetResult(true);
    await command;
    Assert.Equal(0, service.Starts);
    Assert.False(vm.StartCommand.CanExecute(null));
  }

  /// <summary>Prevents a delayed consent response after explicit Stop from acquiring NFC.</summary>
  /// <returns>Completion of the cancelled admission.</returns>
  [Fact]
  public async Task StopDuringConsentRejectsLateAcquisition() {
    var service = new ConsumerService();
    var consent = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    var interaction = new ConsumerInteraction { Confirm = () => consent.Task };
    var vm = Create(service, interaction);
    SelectWrite(vm);
    vm.RunOnDiscovery = true;
    await vm.ActivateAsync();
    var command = vm.StartCommand.ExecuteAsync(null);
    await interaction.Asked.Task;
    await vm.StopCommand.ExecuteAsync(null);
    consent.SetResult(true);
    await command;
    Assert.Equal(0, service.Starts);
    await vm.DeactivateAsync();
  }

  /// <summary>Waits for actual asynchronous session release before navigation completes or commands are readmitted.</summary>
  /// <returns>Completion of delayed native release and page departure.</returns>
  [Fact]
  public async Task DepartureWaitsForReleaseAndUnsubscribes() {
    var service = new ConsumerService();
    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    service.Session.Release = release.Task;
    var vm = Create(service);
    await vm.ActivateAsync();
    var scanning = vm.StartCommand.ExecuteAsync(null);
    await service.Session.Ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
    var departure = vm.DeactivateAsync();
    await service.Session.Disposing.Task.WaitAsync(TimeSpan.FromSeconds(5));
    Assert.False(departure.IsCompleted);
    Assert.False(vm.StartCommand.CanExecute(null));
    release.SetResult();
    await Task.WhenAll(departure, scanning);
    Assert.True(service.Session.Disposed);
    Assert.Equal(0, service.Session.Subscribers);
    Assert.Equal(0, service.Subscribers);
  }

  /// <summary>Blocks every future acquisition after deterministic resource release fails.</summary>
  /// <returns>Completion of explicitly surfaced cleanup failure.</returns>
  [Fact]
  public async Task CleanupFailureQuarantinesNewScans() {
    var service = new ConsumerService();
    service.Session.FailDisposal = true;
    var vm = Create(service);
    await vm.ActivateAsync();
    var scanning = vm.StartCommand.ExecuteAsync(null);
    await service.Session.Ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
    service.Session.Invalidate();
    await scanning.WaitAsync(TimeSpan.FromSeconds(5));
    Assert.Contains("resource release failed", vm.Output);
    Assert.False(vm.StartCommand.CanExecute(null));
    await vm.DeactivateAsync();
  }

  /// <summary>Invalidation during manual-write consent cannot redirect the request to a same-UID replacement.</summary>
  /// <returns>Completion without a write on either discovery.</returns>
  [Fact]
  public async Task ReplacedTagDuringConsentIsNotReused() {
    var service = new ConsumerService();
    var consent = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    var interaction = new ConsumerInteraction { Confirm = () => consent.Task };
    var vm = Create(service, interaction);
    await vm.ActivateAsync();
    var scanning = vm.StartCommand.ExecuteAsync(null);
    await service.Session.Ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
    var tag = new ConsumerTag();
    var ndef = new ConsumerNdef();
    tag.Views.Add(typeof(INfcNdefTag), ndef);
    service.Session.Discover(tag);
    SelectWrite(vm);
    var command = vm.RunCommand.ExecuteAsync(null);
    await interaction.Asked.Task;
    tag.Invalidate();
    service.Session.Discover(new ConsumerTag());
    consent.SetResult(true);
    await command;
    Assert.Null(ndef.Written);
    Assert.Contains("ended during consent", vm.Output);
    await vm.StopCommand.ExecuteAsync(null);
    await scanning;
    await vm.DeactivateAsync();
  }

  /// <summary>Applies scan edits only on explicit reconfiguration and clears the previous operational handle.</summary>
  /// <returns>Completion of one transaction and session release.</returns>
  [Fact]
  public async Task ExplicitReconfigurationDoesNotReusePreviousTag() {
    var service = new ConsumerService();
    var vm = Create(service);
    await vm.ActivateAsync();
    var scanning = vm.StartCommand.ExecuteAsync(null);
    await service.Session.Ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
    service.Session.Discover(new ConsumerTag());
    vm.Configuration.Mode = NfcDiscoveryMode.Technology;
    vm.Configuration.Protocols = "Iso7816,Ndef";
    Assert.Equal(0, service.Session.Reconfigurations);
    await vm.ReconfigureCommand.ExecuteAsync(null);
    Assert.Equal(1, service.Session.Reconfigurations);
    Assert.Equal(NfcDiscoveryMode.Technology, service.Session.EffectiveOptions.Requested.Mode);
    Assert.False(vm.RunCommand.CanExecute(null));
    await vm.StopCommand.ExecuteAsync(null);
    await scanning;
    await vm.DeactivateAsync();
  }

  /// <summary>Requires pre-presentation selection on iOS rather than depending on controls behind the native sheet.</summary>
  /// <returns>Completion without a native start request.</returns>
  [Fact]
  public async Task IosManualModeExplainsRequiredPreparedWorkflow() {
    var service = new ConsumerService();
    var vm = Create(service, systemSheet: true);
    Assert.True(vm.RunOnDiscovery);
    vm.RunOnDiscovery = false;
    await vm.ActivateAsync();
    await vm.StartCommand.ExecuteAsync(null);
    Assert.Equal(0, service.Starts);
    Assert.Contains("system sheet", vm.Output);
    await vm.DeactivateAsync();
  }

  /// <summary>Observes Stop during pending activation as a typed cancellation without leaking the pending owner.</summary>
  /// <returns>Completion of the cancelled startup command and departure.</returns>
  [Fact]
  public async Task StopCancelsPendingActivation() {
    var service = new ConsumerService();
    var requested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    service.Start = async token => {
      requested.TrySetResult();
      try { await Task.Delay(Timeout.Infinite, token); }
      catch (OperationCanceledException) when (token.IsCancellationRequested) { }
      return NfcResult<INfcScanSession>.Failure(NfcOperationContext.Create(), new(NfcErrorCode.Cancelled, "test.start.cancelled"));
    };
    var vm = Create(service);
    await vm.ActivateAsync();
    var starting = vm.StartCommand.ExecuteAsync(null);
    await requested.Task.WaitAsync(TimeSpan.FromSeconds(5));
    Assert.True(vm.StopCommand.CanExecute(null));
    await vm.StopCommand.ExecuteAsync(null);
    await starting;
    Assert.Contains(NfcReasonCodes.Cancelled, vm.Output);
    Assert.False(vm.IsScanning);
    await vm.DeactivateAsync();
  }

  /// <summary>Cannot turn an already admitted prepared scan into competing manual work by editing next-scan controls.</summary>
  /// <returns>Completion of one prepared read without duplicate operation admission.</returns>
  [Fact]
  public async Task PreparedScanPolicyRemainsImmutableDuringDiscovery() {
    var service = new ConsumerService();
    var vm = Create(service);
    vm.RunOnDiscovery = true;
    await vm.ActivateAsync();
    var scanning = vm.StartCommand.ExecuteAsync(null);
    await service.Session.Ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
    bool? manualAdmitted = null;
    vm.PropertyChanged += (_, args) => {
      if (args.PropertyName != nameof(vm.TagCapabilities) || manualAdmitted is not null) return;
      vm.RunOnDiscovery = false;
      manualAdmitted = vm.RunCommand.CanExecute(null);
    };
    var tag = new ConsumerTag();
    var ndef = new ConsumerNdef();
    tag.Views.Add(typeof(INfcNdefTag), ndef);
    service.Session.Discover(tag);
    await scanning.WaitAsync(TimeSpan.FromSeconds(5));
    Assert.False(manualAdmitted);
    Assert.Equal(1, ndef.Reads);
    await vm.DeactivateAsync();
  }

  /// <summary>Creates the production view model with only explicit consumer-boundary doubles.</summary>
  /// <param name="service">The scripted public service.</param>
  /// <param name="interaction">Optional dialog timing.</param>
  /// <param name="observer">Optional original-result notifications.</param>
  /// <param name="systemSheet">Whether to enforce Core NFC pre-presentation behavior.</param>
  /// <returns>An initially idle production view model.</returns>
  private static WorkbenchViewModel Create(ConsumerService service, ConsumerInteraction? interaction = null,
    CompletionObserver? observer = null, bool systemSheet = false) => new(service, interaction ?? new(),
      observer ?? new(), new ScanConfiguration(), NullLogger<WorkbenchViewModel>.Instance, systemSheet);

  /// <summary>Selects and fills a valid text write without supplying hidden command or credential defaults.</summary>
  /// <param name="vm">The workbench under test.</param>
  private static void SelectWrite(WorkbenchViewModel vm) {
    vm.SelectedOperation = vm.Operations.Single(operation => operation.Id == "ndef.text");
    vm.Inputs.Single(input => input.Name == "Text").Value = "Test";
    vm.Inputs.Single(input => input.Name == "Language").Value = "en";
    vm.Inputs.Single(input => input.Name == "Verify").Value = "yes";
  }
}
