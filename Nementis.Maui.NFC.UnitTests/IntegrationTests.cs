using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui.Hosting;
using Nementis.Maui.NFC.Configuration;

namespace Nementis.Maui.NFC.Tests;

public class IntegrationTests {
  [Fact]
  public async Task RegistrationIsIdempotentHeadlessAndAllDefaultAliasesShareOneOwner() {
    var services = new ServiceCollection();
    services.AddNfc().AddNfc();
    await using var container = services.BuildServiceProvider();
    var service = container.GetRequiredService<INfcService>();
    Assert.Same(service, container.GetRequiredService<NfcCoordinator>());
    Assert.Same(service, container.GetRequiredService<INfcSessionCoordinator>());
    Assert.Same(service, container.GetRequiredService<INfcOperationSubmitter>());
    Assert.Null(container.GetRequiredService<INfcSessionCoordinator>().CurrentSession);
    Assert.All(service.Capabilities.Features.Where(feature => feature.Feature != NfcFeature.LaunchEntry),
      feature => Assert.Equal(NfcImplementationSupport.UnsupportedByPlatform, feature.Support));
    Assert.Equal(NfcLaunchEntryCapabilities.NotImplemented,
      service.Capabilities.Features.Single(feature => feature.Feature == NfcFeature.LaunchEntry));
    Assert.All(service.Capabilities.Features, feature => Assert.NotEqual(NfcAvailability.Ready, feature.Availability));
    var result = await service.StartSessionAsync(new());
    Assert.Equal(NfcErrorCode.Unsupported, result.Error!.Code);
    Assert.Equal("platform.unsupported", result.Error.ReasonCode);
    Assert.DoesNotContain(typeof(NfcCoordinator).Assembly.GetReferencedAssemblies(),
      assembly => assembly.Name is "Microsoft.Maui.Controls" or "Microsoft.Maui.Controls.Compatibility");
  }

  [Fact]
  public async Task MauiRegistrationIsIdempotentAndPreservesCustomProviderAndDispatcher() {
    var builder = MauiApp.CreateBuilder();
    var provider = new TestProvider();
    var dispatcher = new NfcEventDispatcher();
    builder.Services.AddSingleton<INfcPlatformProvider>(provider);
    builder.Services.AddSingleton<INfcEventDispatcher>(dispatcher);
    builder.UseNfc();
    var count = builder.Services.Count;
    builder.UseNfc();
    Assert.Equal(count, builder.Services.Count);
    await using var container = builder.Services.BuildServiceProvider();
    Assert.Same(provider, container.GetRequiredService<INfcPlatformProvider>());
    Assert.Same(dispatcher, container.GetRequiredService<INfcEventDispatcher>());
    Assert.NotNull(container.GetRequiredService<INfcService>());
    Assert.Empty(provider.Activations);
  }

  [Fact]
  public async Task WholeServiceReplacementDoesNotRequireConcreteOrLifecycleCasts() {
    var custom = new CustomService();
    var services = new ServiceCollection();
    services.AddSingleton<INfcService>(custom);
    services.AddNfc();
    await using var container = services.BuildServiceProvider();
    Assert.Same(custom, container.GetRequiredService<INfcService>());
    Assert.Null(container.GetService<NfcCoordinator>());
    Assert.Null(container.GetService<INfcSessionCoordinator>());
  }

  [Fact]
  public async Task LateResolutionUsesAlreadyResumedOwner() {
    await using var host = new Host();
    var owner = host.ResumeNewOwner();
    Assert.Empty(host.Provider.Activations);
    var service = host.Service;
    var result = await service.StartSessionAsync(new());
    Assert.True(result.IsSuccess);
    Assert.Equal(NfcSessionState.Active, result.Value.State);
    Assert.Same(owner, Assert.Single(host.Provider.Activations).Owner);
  }

  [Fact]
  public async Task BeforeActivityStartIsObservableAndCompetingStartIsBusy() {
    await using var host = new Host();
    var service = host.Service;
    var starting = new TaskCompletionSource<INfcScanSession>(TaskCreationOptions.RunContinuationsAsynchronously);
    service.CurrentSessionChanged += (_, change) => {
      if (change.Current is { } current) {
        Assert.Same(current, service.CurrentSession);
        Assert.Equal(NfcSessionState.Starting, current.State);
        starting.SetResult(current);
      }
    };
    var submission = ((INfcOperationSubmitter)service).SubmitStartSession(new());
    await starting.Task.WaitAsync(TimeSpan.FromSeconds(5));
    Assert.Equal(NfcSessionState.Starting, service.CurrentSession!.State);
    Assert.False(submission.Completion.IsCompleted);
    var competitor = await service.StartSessionAsync(new());
    Assert.Equal(NfcErrorCode.Busy, competitor.Error!.Code);
    host.ResumeNewOwner();
    var result = await submission.Completion.WaitAsync(TimeSpan.FromSeconds(5));
    Assert.True(result.IsSuccess);
    Assert.Equal(submission.Context, result.Context);
    Assert.Same(result.Value, service.CurrentSession);
    Assert.Single(host.Provider.Activations);
    Assert.Single(host.Observer.Results, observed => ReferenceEquals(observed, result));
  }

  [Fact]
  public async Task PendingCancellationReleasesReservationAndNeverActivatesLater() {
    await using var host = new Host();
    using var cancellation = new CancellationTokenSource();
    var pending = host.Service.StartSessionAsync(new(), cancellation.Token);
    await host.Service.RefreshCapabilitiesAsync();
    var session = host.Service.CurrentSession!;
    cancellation.Cancel();
    var result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
    Assert.Equal(NfcErrorCode.Cancelled, result.Error!.Code);
    Assert.Null(host.Service.CurrentSession);
    Assert.Equal(NfcSessionState.Invalidated, session.State);
    host.ResumeNewOwner();
    await host.Service.WhenIdleAsync();
    Assert.Empty(host.Provider.Activations);
    Assert.Same(result, Assert.Single(host.Observer.Results));
    Assert.True((await host.Service.StartSessionAsync(new())).IsSuccess);
  }

  [Fact]
  public async Task MissingOwnerHasFiniteActionableDeadline() {
    await using var host = new Host(new() { ActivationTimeout = TimeSpan.FromMilliseconds(30) });
    var result = await host.Service.StartSessionAsync(new()).WaitAsync(TimeSpan.FromSeconds(5));
    Assert.Equal(NfcErrorCode.Timeout, result.Error!.Code);
    Assert.Equal("session.owner.timeout", result.Error.ReasonCode);
    Assert.Null(host.Service.CurrentSession);
    Assert.Empty(host.Provider.Activations);
  }

  [Fact]
  public async Task PrecancelledStartDoesNotPrepareOrAcquireAndIsObservedOnce() {
    await using var host = new Host();
    host.ResumeNewOwner();
    var result = await host.Service.StartSessionAsync(new(), new CancellationToken(true));
    Assert.Equal(NfcErrorCode.Cancelled, result.Error!.Code);
    Assert.Equal(0, host.Provider.Preparations);
    Assert.Empty(host.Provider.Activations);
    Assert.Same(result, Assert.Single(host.Observer.Results));
  }

  [Fact]
  public async Task CancellationWhileStartWaitsForDispatcherDoesNotPrepareOrAcquire() {
    var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var dispatcher = new NfcEventDispatcher(async notification => {
      entered.TrySetResult();
      await release.Task;
      notification();
    });
    await using var host = new Host(dispatcher: dispatcher);
    using var cancellation = new CancellationTokenSource();
    var pending = host.Service.StartSessionAsync(new(), cancellation.Token);
    try {
      await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
      cancellation.Cancel();
    }
    finally {
      release.TrySetResult();
    }
    var result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
    Assert.Equal(NfcErrorCode.Cancelled, result.Error!.Code);
    Assert.Equal(0, host.Provider.Preparations);
    Assert.Empty(host.Provider.Activations);
    Assert.Null(host.Service.CurrentSession);
    Assert.Same(result, Assert.Single(host.Observer.Results));
  }

  [Fact]
  public async Task RejectedPreparationPreservesErrorEffectsAndCompletionIdentity() {
    await using var host = new Host();
    host.ResumeNewOwner();
    var error = new NfcError(NfcErrorCode.Configuration, "filter.unsupported");
    var effects = new NfcOperationEffects(NfcMutationDisposition.OutcomeUnknown);
    host.Provider.PreparationError = error;
    host.Provider.PreparationEffects = effects;
    var result = await host.Service.StartSessionAsync(new());
    Assert.Same(error, result.Error);
    Assert.Same(effects, result.Effects);
    Assert.Null(host.Service.CurrentSession);
    Assert.Empty(host.Provider.Activations);
    Assert.Same(result, Assert.Single(host.Observer.Results));
  }

  [Fact]
  public async Task TwoWindowsShareOneOwnerAndOldOwnerCallbacksCannotStopReplacement() {
    await using var host = new Host();
    var first = host.ResumeNewOwner();
    var session = (await host.Service.StartSessionAsync(new())).Value;
    var oldActivation = Assert.Single(host.Provider.Activations);
    var second = host.ResumeNewOwner();
    await host.Service.WhenIdleAsync();
    Assert.Same(second, host.Provider.Activations.Last().Owner);
    Assert.Single(host.Provider.Releases);
    host.Lifecycle.Paused(first);
    host.Lifecycle.Destroyed(first);
    host.Lifecycle.Resumed(first);
    oldActivation.Invalidate(NfcInvalidationReason.SystemEnded, null);
    await host.Service.WhenIdleAsync();
    Assert.Equal(NfcSessionState.Active, session.State);
    Assert.Equal(2, host.Provider.Activations.Count);
    Assert.Single(host.Provider.Releases);
    host.Lifecycle.Destroyed(second);
    await host.Service.WhenIdleAsync();
    Assert.Equal(NfcSessionState.Suspended, session.State);
    Assert.Null(host.Lifecycle.Current.Owner);
  }

  [Fact]
  public async Task PausingLatestWindowFallsBackToAnotherResumedWindow() {
    await using var host = new Host();
    var first = host.ResumeNewOwner();
    var session = (await host.Service.StartSessionAsync(new())).Value;
    var second = host.ResumeNewOwner();
    await host.Service.WhenIdleAsync();
    host.Lifecycle.Paused(second);
    await host.Service.WhenIdleAsync();
    Assert.Same(first, host.Provider.Activations.Last().Owner);
    Assert.Equal(NfcSessionState.Active, session.State);
    Assert.Equal(3, host.Provider.Activations.Count);
  }

  [Fact]
  public async Task PauseResumeUsesNewGenerationAndExplicitStopPreventsAutomaticResume() {
    await using var host = new Host();
    var owner = host.ResumeNewOwner();
    var session = (await host.Service.StartSessionAsync(new())).Value;
    var first = host.Provider.Activations.Single();
    host.Lifecycle.Paused(owner);
    await host.Service.WhenIdleAsync();
    Assert.Equal(NfcSessionState.Suspended, session.State);
    host.Lifecycle.Resumed(owner);
    await host.Service.WhenIdleAsync();
    Assert.Equal(NfcSessionState.Active, session.State);
    Assert.NotEqual(first.Generation, host.Provider.Activations.Last().Generation);
    var invalidations = 0;
    session.Invalidated += (_, _) => invalidations++;
    Assert.True((await session.StopAsync()).IsSuccess);
    Assert.True((await session.StopAsync()).IsSuccess);
    host.Lifecycle.Paused(owner);
    host.Lifecycle.Resumed(owner);
    await host.Service.WhenIdleAsync();
    Assert.Equal(NfcSessionState.Stopped, session.State);
    Assert.Equal(2, host.Provider.Activations.Count);
    Assert.Equal(1, invalidations);
  }

  [Fact]
  public async Task CurrentNativeInvalidationIsTerminalButStaleCallbacksCannotAffectNewSession() {
    await using var host = new Host();
    host.ResumeNewOwner();
    var first = (await host.Service.StartSessionAsync(new())).Value;
    var activation = host.Provider.Activations.Single();
    activation.Invalidate(NfcInvalidationReason.SystemEnded, null);
    await host.Service.WhenIdleAsync();
    Assert.Equal(NfcSessionState.Invalidated, first.State);
    Assert.Null(host.Service.CurrentSession);
    var second = (await host.Service.StartSessionAsync(new())).Value;
    activation.Invalidate(NfcInvalidationReason.TagLost, new(NfcErrorCode.TagLost, "tag.lost"));
    await host.Service.WhenIdleAsync();
    Assert.Equal(NfcSessionState.Active, second.State);
    Assert.Single(host.Provider.Releases);
  }

  [Fact]
  public async Task ReconfigurationIsTransactionalAndNeverChangesAHeldConnection() {
    await using var host = new Host();
    host.ResumeNewOwner();
    var session = (await host.Service.StartSessionAsync(new())).Value;
    var original = session.EffectiveOptions;
    var options = new NfcScanOptions { Mode = NfcDiscoveryMode.Tag };
    host.Provider.IsConnectionBusy = true;
    Assert.Equal(NfcErrorCode.Busy, (await session.ReconfigureAsync(options)).Error!.Code);
    Assert.Empty(host.Provider.Reconfigurations);
    host.Provider.IsConnectionBusy = false;
    host.Provider.ReconfigurationError = new(NfcErrorCode.Configuration, "filter.unsupported");
    Assert.Equal(NfcErrorCode.Configuration, (await session.ReconfigureAsync(options)).Error!.Code);
    Assert.Same(original, session.EffectiveOptions);
    host.Provider.ReconfigurationError = null;
    var applied = await session.ReconfigureAsync(options);
    Assert.True(applied.IsSuccess);
    Assert.Same(applied.Value, session.EffectiveOptions);
    Assert.Equal(NfcDiscoveryMode.Tag, session.EffectiveOptions.Requested.Mode);
    Assert.Single(host.Provider.Activations);
    Assert.Empty(host.Provider.Releases);
  }

  [Fact]
  public async Task RejectedReconfigurationPreservesEffectsAndEndedSessionDoesNotPrepare() {
    await using var host = new Host();
    host.ResumeNewOwner();
    var session = (await host.Service.StartSessionAsync(new())).Value;
    var original = session.EffectiveOptions;
    var error = new NfcError(NfcErrorCode.Configuration, "filter.unsupported");
    var effects = new NfcOperationEffects(NfcMutationDisposition.OutcomeUnknown);
    host.Provider.PreparationError = error;
    host.Provider.PreparationEffects = effects;
    var result = await session.ReconfigureAsync(new() { Mode = NfcDiscoveryMode.Tag });
    Assert.Same(error, result.Error);
    Assert.Same(effects, result.Effects);
    Assert.Same(original, session.EffectiveOptions);
    Assert.Empty(host.Provider.Reconfigurations);
    Assert.Same(result, host.Observer.Results.Last());
    await session.StopAsync();
    var preparations = host.Provider.Preparations;
    var ended = await session.ReconfigureAsync(new());
    Assert.Equal(NfcErrorCode.SessionEnded, ended.Error!.Code);
    Assert.Equal(preparations, host.Provider.Preparations);
  }

  [Fact]
  public async Task MutationNotificationExceptionIsNotReplacedByTheCommittedOutcome() {
    await using var host = new Host();
    host.ResumeNewOwner();
    var service = host.Service;
    EventHandler<NfcCurrentSessionChangedEventArgs> subscriber = (_, _) => throw new SubscriberException();
    service.CurrentSessionChanged += subscriber;
    try {
      await Assert.ThrowsAsync<SubscriberException>(() => service.StartSessionAsync(new()));
      Assert.Equal(NfcSessionState.Active, service.CurrentSession!.State);
      Assert.Single(host.Provider.Activations);
      Assert.Empty(host.Observer.Results);
    }
    finally {
      service.CurrentSessionChanged -= subscriber;
    }
  }

  [Fact]
  public async Task FailedCleanupQuarantinesOwnerUntilExplicitSuccessfulRelease() {
    await using var host = new Host();
    var owner = host.ResumeNewOwner();
    var session = (await host.Service.StartSessionAsync(new())).Value;
    host.Provider.ReleaseError = new(NfcErrorCode.ResourceFailure, "native.close.failed");
    host.Lifecycle.Paused(owner);
    await host.Service.WhenIdleAsync();
    Assert.Equal(NfcSessionState.Invalidated, session.State);
    Assert.Single(host.Provider.Releases);
    host.Lifecycle.Resumed(owner);
    await host.Service.WhenIdleAsync();
    var rejected = await host.Service.StartSessionAsync(new());
    Assert.Equal(NfcErrorCode.ResourceFailure, rejected.Error!.Code);
    Assert.Single(host.Provider.Activations);
    Assert.Equal(NfcAvailability.Restricted,
      host.Service.Capabilities.Features.Single(feature => feature.Feature == NfcFeature.Discovery).Availability);
    var failedStop = await session.StopAsync();
    Assert.Equal(NfcErrorCode.ResourceFailure, failedStop.Effects.CleanupError!.Code);
    host.Provider.ReleaseError = null;
    Assert.True((await session.StopAsync()).IsSuccess);
    Assert.True((await host.Service.StartSessionAsync(new())).IsSuccess);
  }

  [Fact]
  public async Task SessionDisposalIsIdempotentAndFailureDoesNotClaimRelease() {
    await using var host = new Host();
    host.ResumeNewOwner();
    var session = (await host.Service.StartSessionAsync(new())).Value;
    host.Provider.ReleaseError = new(NfcErrorCode.ResourceFailure, "native.close.failed");
    await Assert.ThrowsAsync<IOException>(() => session.DisposeAsync().AsTask());
    await Assert.ThrowsAsync<IOException>(() => session.DisposeAsync().AsTask());
    Assert.Single(host.Provider.Releases);
    Assert.Throws<ObjectDisposedException>(() => { _ = session.StopAsync(); });
    Assert.Equal(NfcErrorCode.ResourceFailure, (await host.Service.StartSessionAsync(new())).Error!.Code);
    host.Provider.ReleaseError = null;
  }

  [Fact]
  public async Task CoordinatorDisposalFailureRemainsObservableAndIdempotent() {
    var host = new Host();
    host.ResumeNewOwner();
    var service = host.Service;
    var session = (await service.StartSessionAsync(new())).Value;
    host.Provider.ReleaseError = new(NfcErrorCode.ResourceFailure, "native.close.failed");
    var disposal = service.DisposeAsync().AsTask();
    await Assert.ThrowsAsync<IOException>(() => disposal);
    var repeated = service.DisposeAsync().AsTask();
    Assert.Same(disposal, repeated);
    await Assert.ThrowsAsync<IOException>(() => repeated);
    Assert.Single(host.Provider.Releases);
    Assert.Same(session, service.CurrentSession);
    Assert.Equal(NfcSessionState.Invalidated, session.State);
    await Assert.ThrowsAsync<IOException>(() => host.DisposeAsync().AsTask());
  }

  [Fact]
  public async Task ActivationFailureReleasesReservationUnlessNativeResourcesAreUncertain() {
    await using var host = new Host();
    host.ResumeNewOwner();
    host.Provider.ActivationError = new(NfcErrorCode.Configuration, "native.configuration.invalid");
    var rejected = await host.Service.StartSessionAsync(new());
    Assert.Equal(NfcErrorCode.Configuration, rejected.Error!.Code);
    Assert.Null(host.Service.CurrentSession);
    Assert.Empty(host.Provider.Releases);
    host.Provider.ActivationError = new(NfcErrorCode.ResourceFailure, "native.activation.uncertain");
    var quarantined = await host.Service.StartSessionAsync(new());
    Assert.Equal(NfcErrorCode.ResourceFailure, quarantined.Effects.CleanupError!.Code);
    Assert.NotNull(host.Service.CurrentSession);
    Assert.Empty(host.Provider.Releases);
    Assert.Equal(NfcErrorCode.ResourceFailure, (await host.Service.StartSessionAsync(new())).Error!.Code);
    host.Provider.ActivationError = null;
    await host.Service.CurrentSession!.StopAsync();
    Assert.True((await host.Service.StartSessionAsync(new())).IsSuccess);
  }

  [Fact]
  public async Task ResourceFailureDuringReconfigurationQuarantinesTheOldActivation() {
    await using var host = new Host();
    host.ResumeNewOwner();
    var session = (await host.Service.StartSessionAsync(new())).Value;
    host.Provider.ReconfigurationError = new(NfcErrorCode.ResourceFailure, "native.reconfigure.uncertain");
    var result = await session.ReconfigureAsync(new() { Mode = NfcDiscoveryMode.Tag });
    Assert.Equal(NfcErrorCode.ResourceFailure, result.Effects.CleanupError!.Code);
    Assert.Equal(NfcSessionState.Invalidated, session.State);
    Assert.Empty(host.Provider.Releases);
    Assert.Equal(NfcErrorCode.ResourceFailure, (await host.Service.StartSessionAsync(new())).Error!.Code);
    await session.StopAsync();
    Assert.Single(host.Provider.Releases);
  }

  [Fact]
  public async Task StoppedSessionsCannotUseTheirDisposedCoordinator() {
    await using var host = new Host();
    host.ResumeNewOwner();
    var session = (await host.Service.StartSessionAsync(new())).Value;
    await session.StopAsync();
    await host.Service.DisposeAsync();
    Assert.Throws<ObjectDisposedException>(() => { _ = session.StopAsync(); });
    Assert.Throws<ObjectDisposedException>(() => { _ = session.ReconfigureAsync(new()); });
    await session.DisposeAsync();
  }

  [Fact]
  public async Task ReentrantDisposeFromStateNotificationCannotBeUndoneByActivation() {
    await using var host = new Host();
    var pending = host.Service.StartSessionAsync(new());
    await host.Service.RefreshCapabilitiesAsync();
    var session = host.Service.CurrentSession!;
    Task? disposal = null;
    session.StateChanged += (_, args) => {
      if (args.Current == NfcSessionState.Active) {
        Assert.Equal(NfcSessionState.Active, session.State);
        disposal = session.DisposeAsync().AsTask();
      }
    };
    host.ResumeNewOwner();
    await pending;
    await host.Service.WhenIdleAsync();
    await (disposal ?? throw new InvalidOperationException("Active notification was not delivered."));
    Assert.Equal(NfcSessionState.Stopped, session.State);
    Assert.Null(host.Service.CurrentSession);
    Assert.Single(host.Provider.Activations);
    Assert.Single(host.Provider.Releases);
  }

  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task InlineDisposalNotificationsReenterTheSamePublishedDisposalTask(bool disposeCoordinator) {
    var dispatcher = new NfcEventDispatcher(notification => {
      notification();
      return Task.CompletedTask;
    });
    await using var host = new Host(dispatcher: dispatcher);
    host.ResumeNewOwner();
    var session = (await host.Service.StartSessionAsync(new())).Value;
    Task? reentrant = null;
    session.Invalidated += (_, _) => reentrant = disposeCoordinator
      ? host.Service.DisposeAsync().AsTask() : session.DisposeAsync().AsTask();
    var disposal = disposeCoordinator ? host.Service.DisposeAsync().AsTask() : session.DisposeAsync().AsTask();
    await disposal.WaitAsync(TimeSpan.FromSeconds(5));
    Assert.Same(disposal, reentrant);
    Assert.Single(host.Provider.Releases);
    Assert.Null(host.Service.CurrentSession);
  }

  [Fact]
  public async Task SemanticCapabilityChangesAreCommittedAndDeduplicated() {
    await using var host = new Host();
    var service = host.Service;
    var changes = new List<NfcCapabilitiesChangedEventArgs>();
    service.CapabilitiesChanged += (_, change) => {
      Assert.Same(change.Current, service.Capabilities);
      changes.Add(change);
    };
    await service.RefreshCapabilitiesAsync();
    Assert.Empty(changes);
    host.Provider.Capabilities = new([
      new(NfcFeature.Discovery, NfcImplementationSupport.Native, NfcAvailability.Disabled, "adapter.disabled")]);
    await service.RefreshCapabilitiesAsync();
    await service.RefreshCapabilitiesAsync();
    Assert.Single(changes);
    Assert.Equal(NfcAvailability.Disabled, changes[0].Current.Features[0].Availability);
    host.Provider.PreparationError = new(NfcErrorCode.NotAvailable, "adapter.disabled");
    Assert.Equal(NfcErrorCode.NotAvailable, (await service.StartSessionAsync(new())).Error!.Code);
    Assert.Empty(host.Provider.Activations);
  }

  /// <summary>Publishes diagnostics-only changes exactly once while retaining immutable previous/current values.</summary>
  /// <returns>Completion of semantic diagnostic addition, reordering and validation-state transition assertions.</returns>
  [Fact]
  public async Task DiagnosticsOnlyChangesAreCommittedAndDeduplicated() {
    await using var host = new Host();
    var service = host.Service;
    var original = service.Capabilities;
    var changes = new List<NfcCapabilitiesChangedEventArgs>();
    service.CapabilitiesChanged += (_, change) => {
      Assert.Same(change.Current, service.Capabilities);
      changes.Add(change);
    };
    host.Provider.Capabilities = new(original.Features, [
      new("z.limit", NfcCapabilityDiagnosticKind.Limitation),
      new("a.authorization", NfcCapabilityDiagnosticKind.RequiresValidation)
    ]);
    await service.RefreshCapabilitiesAsync();
    host.Provider.Capabilities = new(original.Features, service.Capabilities.Diagnostics.Reverse());
    await service.RefreshCapabilitiesAsync();
    Assert.Single(changes);
    Assert.Same(original, changes[0].Previous);
    Assert.Empty(original.Diagnostics);
    host.Provider.Capabilities = new(original.Features, [
      new("a.authorization", NfcCapabilityDiagnosticKind.ConfigurationRequired),
      new("z.limit", NfcCapabilityDiagnosticKind.Limitation)
    ]);
    await service.RefreshCapabilitiesAsync();
    Assert.Equal(2, changes.Count);
    Assert.Contains(changes[0].Current.Diagnostics, item => item.Kind == NfcCapabilityDiagnosticKind.RequiresValidation);
  }

  [Fact]
  public async Task ProviderLifecycleEventsAndCompletionsUseSelectedDispatcherFromWorkerCaller() {
    using var dispatcher = new DedicatedDispatcher();
    await using var host = new Host(dispatcher: dispatcher);
    host.Provider.ExpectedThread = dispatcher.ThreadId;
    host.Observer.ExpectedThread = dispatcher.ThreadId;
    host.ResumeNewOwner();
    var result = await Task.Run(() => host.Service.StartSessionAsync(new()));
    result.Value.StateChanged += (_, _) => Assert.Equal(dispatcher.ThreadId, Environment.CurrentManagedThreadId);
    await Task.Run(() => result.Value.StopAsync());
    Assert.Single(host.Provider.Activations);
    Assert.Single(host.Provider.Releases);
    Assert.Equal(2, host.Observer.Results.Count);
  }

  [Fact]
  public async Task SubmissionAndAwaitedExecutionUseOneEngineAndPreserveResultAndEffects() {
    await using var host = new Host();
    var executor = host.Container.GetRequiredService<NfcOperationExecutor>();
    var calls = 0;
    var effects = new NfcOperationEffects(NfcMutationDisposition.OutcomeUnknown);
    var submission = executor.Submit<int>((context, _) => {
      calls++;
      return Task.FromResult(NfcResult<int>.Failure(context,
        new(NfcErrorCode.Cancelled, "native.cancelled"), effects));
    });
    var first = await submission.Completion;
    var second = await executor.ExecuteAsync((context, _) => {
      calls++;
      return Task.FromResult(NfcResult.Success(context));
    });
    Assert.Equal(2, calls);
    Assert.Equal(submission.Context, first.Context);
    Assert.Same(effects, first.Effects);
    Assert.Equal(2, host.Observer.Results.Count);
    Assert.Same(first, host.Observer.Results[0]);
    Assert.Same(second, host.Observer.Results[1]);
  }

  [Fact]
  public async Task ObserverExceptionIsNotTranslatedToNativeFailureOrReexecuted() {
    var dispatcher = new NfcEventDispatcher();
    var executor = new NfcOperationExecutor(dispatcher, [new ThrowingObserver()]);
    var calls = 0;
    await Assert.ThrowsAsync<SubscriberException>(() => executor.ExecuteAsync((context, _) => {
      calls++;
      return Task.FromResult(NfcResult.Success(context));
    }));
    Assert.Equal(1, calls);
    var notified = false;
    await dispatcher.DispatchAsync(() => notified = true);
    Assert.True(notified);
  }

  [Fact]
  public async Task InvalidOptionsAndDisposedUseRemainNormalDotNetExceptions() {
    await using var host = new Host();
    Assert.Throws<ArgumentNullException>(() => { _ = host.Service.StartSessionAsync(null!); });
    Assert.Throws<ArgumentException>(() => { _ = host.Service.StartSessionAsync(new() { Mode = NfcDiscoveryMode.Technology }); });
    Assert.Throws<ArgumentException>(() => { _ = host.Service.StartSessionAsync(new() { Mode = (NfcDiscoveryMode)99 }); });
    await host.Service.DisposeAsync();
    Assert.Throws<ObjectDisposedException>(() => { _ = host.Service.StartSessionAsync(new()); });
    Assert.Empty(host.Provider.Activations);
  }

  private sealed class Host : IAsyncDisposable {
    public TestProvider Provider { get; } = new();
    public RecordingObserver Observer { get; } = new();
    public ServiceProvider Container { get; }
    public NfcCoordinator Service => Container.GetRequiredService<NfcCoordinator>();
    public NfcLifecycle Lifecycle => Container.GetRequiredService<NfcLifecycle>();

    public Host(NfcIntegrationOptions? options = null, INfcEventDispatcher? dispatcher = null) {
      var services = new ServiceCollection();
      services.AddSingleton<INfcPlatformProvider>(Provider);
      services.AddSingleton<INfcOperationObserver>(Observer);
      if (dispatcher is not null) {
        services.AddSingleton(dispatcher);
      }
      services.AddNfc(options);
      Container = services.BuildServiceProvider();
    }

    public NfcOwner ResumeNewOwner() {
      var owner = new NfcOwner(new object());
      Lifecycle.Created(owner);
      Lifecycle.Resumed(owner);
      return owner;
    }

    public ValueTask DisposeAsync() => Container.DisposeAsync();
  }

  private sealed class TestProvider : INfcPlatformProvider {
    public NfcCapabilitySnapshot Capabilities { get; set; } = new([
      new(NfcFeature.Discovery, NfcImplementationSupport.Native, NfcAvailability.Ready, "test.ready")]);
    public bool RequiresOwner => true;
    public bool IsConnectionBusy { get; set; }
    public int? ExpectedThread { get; set; }
    public int Preparations { get; private set; }
    public List<NfcSessionActivation> Activations { get; } = [];
    public List<NfcSessionActivation> Releases { get; } = [];
    public List<NfcSessionActivation> Reconfigurations { get; } = [];
    public NfcError? ReleaseError { get; set; }
    public NfcError? ActivationError { get; set; }
    public NfcError? PreparationError { get; set; }
    public NfcOperationEffects? PreparationEffects { get; set; }
    public NfcError? ReconfigurationError { get; set; }

    public NfcResult<NfcEffectiveScanOptions> Prepare(NfcScanOptions options, NfcOperationContext context) {
      CheckThread();
      Preparations++;
      return PreparationError is { } error ? NfcResult<NfcEffectiveScanOptions>.Failure(context, error, PreparationEffects)
        : NfcResult<NfcEffectiveScanOptions>.Success(context, new(options, NfcBackend.AndroidReaderMode,
          NfcFilterApplication.Software, true, false, []));
    }

    public NfcError? Activate(NfcSessionActivation activation) {
      CheckThread();
      Activations.Add(activation);
      return ActivationError;
    }

    public NfcError? Deactivate(NfcSessionActivation activation, NfcInvalidationReason reason) {
      CheckThread();
      Releases.Add(activation);
      return ReleaseError;
    }

    public NfcError? Reconfigure(NfcSessionActivation previous, NfcSessionActivation replacement) {
      CheckThread();
      Reconfigurations.Add(replacement);
      return ReconfigurationError;
    }

    private void CheckThread() {
      if (ExpectedThread is { } thread) {
        Assert.Equal(thread, Environment.CurrentManagedThreadId);
      }
    }
  }

  private sealed class RecordingObserver : INfcOperationObserver {
    public List<NfcResult> Results { get; } = [];
    public int? ExpectedThread { get; set; }
    public void OnCompleted(NfcResult result) {
      if (ExpectedThread is { } thread) {
        Assert.Equal(thread, Environment.CurrentManagedThreadId);
      }
      Results.Add(result);
    }
  }

  private sealed class CustomService : INfcService {
    public NfcCapabilitySnapshot Capabilities => new([]);
    public event EventHandler<NfcCapabilitiesChangedEventArgs>? CapabilitiesChanged { add { } remove { } }
    public Task<NfcResult<INfcScanSession>> StartSessionAsync(NfcScanOptions options,
      CancellationToken cancellationToken = default) => throw new NotSupportedException();
  }

  private sealed class SubscriberException : Exception;
  private sealed class ThrowingObserver : INfcOperationObserver {
    public void OnCompleted(NfcResult result) => throw new SubscriberException();
  }

  private sealed class DedicatedDispatcher : INfcEventDispatcher, IDisposable {
    private readonly BlockingCollection<Action> _queue = new();
    private readonly Thread _thread;
    private readonly NfcEventDispatcher _ordered;
    public int ThreadId => _thread.ManagedThreadId;

    public DedicatedDispatcher() {
      _thread = new(() => {
        foreach (var action in _queue.GetConsumingEnumerable()) {
          action();
        }
      }) { IsBackground = true };
      _thread.Start();
      _ordered = new(action => {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _queue.Add(() => {
          try {
            action();
            completion.SetResult();
          }
          catch (Exception error) {
            completion.SetException(error);
          }
        });
        return completion.Task;
      });
    }

    public Task DispatchAsync(Action notification) => _ordered.DispatchAsync(notification);
    public void Dispose() {
      _queue.CompleteAdding();
      _thread.Join();
      _queue.Dispose();
    }
  }
}
