using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.Extensions.DependencyInjection;
using Nementis.Maui.NFC.Configuration;
using Nementis.Maui.NFC.Platforms.iOS;

namespace Nementis.Maui.NFC.Tests;

/// <summary>Exercises the portable launch-entry delivery service over the shared pre-DI buffer.</summary>
public sealed class NfcLaunchEntryServiceTests {
  private static readonly DateTimeOffset Now = new(2026, 11, 2, 10, 0, 0, TimeSpan.Zero);
  private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

  /// <summary>An entry captured before DI resolution is delivered once, and then the service reports nothing pending.</summary>
  /// <returns>Completion of the cold-launch delivery checks.</returns>
  [Fact]
  public async Task ColdEntryBufferedBeforeResolutionIsTakenExactlyOnce() {
    var buffer = new NfcLaunchEntryBuffer();
    var inbox = new IosLaunchInbox(() => Now, buffer);
    var application = new object();
    Assert.True(inbox.CaptureLaunch(application, Activity()));

    var host = new Host(buffer, () => application);
    var first = await host.Service.TakePendingAsync();
    var second = await host.Service.TakePendingAsync();

    Assert.True(first.IsSuccess);
    Assert.Equal(NfcLaunchActivation.Cold, first.Value!.Activation);
    Assert.Equal("https://example.com/tag", first.Value.PrimaryUri);
    Assert.True(second.IsSuccess);
    Assert.Null(second.Value);
    Assert.Null(inbox.TakePending(application));
  }

  /// <summary>A warm entry raises a data-free notification for an existing subscriber, which then takes it.</summary>
  /// <returns>Completion of the warm-delivery checks.</returns>
  [Fact]
  public async Task WarmEntryNotifiesAnExistingSubscriber() {
    var buffer = new NfcLaunchEntryBuffer();
    var inbox = new IosLaunchInbox(() => Now, buffer);
    var application = new object();
    var host = new Host(buffer, () => application);
    var raised = new TaskCompletionSource<(object? Sender, EventArgs Args)>(TaskCreationOptions.RunContinuationsAsynchronously);
    host.Service.EntryAvailable += (sender, args) => raised.TrySetResult((sender, args));

    Assert.True(inbox.CaptureContinue(application, Activity()));
    var (sender, args) = await raised.Task.WaitAsync(Timeout);
    var result = await host.Service.TakePendingAsync();

    Assert.Same(host.Service, sender);
    Assert.Same(EventArgs.Empty, args);
    Assert.Equal(NfcLaunchActivation.Warm, result.Value?.Activation);
  }

  /// <summary>A newer entry for the same owner replaces the unconsumed one.</summary>
  /// <returns>Completion of the replacement checks.</returns>
  [Fact]
  public async Task NewerEntryReplacesTheUnconsumedOne() {
    var buffer = new NfcLaunchEntryBuffer();
    var inbox = new IosLaunchInbox(() => Now, buffer);
    var application = new object();
    inbox.CaptureLaunch(application, Activity("https://example.com/first"));
    inbox.CaptureContinue(application, Activity("https://example.com/second"));
    var host = new Host(buffer, () => application);

    Assert.Equal("https://example.com/second", (await host.Service.TakePendingAsync()).Value?.PrimaryUri);
    Assert.Null((await host.Service.TakePendingAsync()).Value);
  }

  /// <summary>Cancellation before execution reports a cancelled failure and keeps the entry pending.</summary>
  /// <returns>Completion of the pre-cancelled checks.</returns>
  [Fact]
  public async Task CancelledTakeLeavesTheEntryPending() {
    var buffer = new NfcLaunchEntryBuffer();
    var owner = new object();
    buffer.Buffer(owner, NfcLaunchSlot.ForEntry(Entry()));
    var host = new Host(buffer, () => owner);

    var cancelled = await host.Service.TakePendingAsync(new CancellationToken(true));
    var taken = await host.Service.TakePendingAsync();

    Assert.Equal(NfcErrorCode.Cancelled, cancelled.Error?.Code);
    Assert.NotNull(taken.Value);
  }

  /// <summary>Cancellation observed while the take waits for the dispatcher still leaves the entry pending.</summary>
  /// <returns>Completion of the in-dispatch cancellation checks.</returns>
  [Fact]
  public async Task CancellationWhileQueuedOnTheDispatcherLeavesTheEntryPending() {
    var buffer = new NfcLaunchEntryBuffer();
    var owner = new object();
    buffer.Buffer(owner, NfcLaunchSlot.ForEntry(Entry()));
    using var source = new CancellationTokenSource();
    var dispatcher = new NfcEventDispatcher(notification => {
      source.Cancel();
      notification();
      return Task.CompletedTask;
    });
    var host = new Host(buffer, () => owner, dispatcher);

    var cancelled = await host.Service.TakePendingAsync(source.Token);

    Assert.Equal(NfcErrorCode.Cancelled, cancelled.Error?.Code);
    Assert.Equal("operation.cancelled", cancelled.Error?.ReasonCode);
    Assert.NotNull(buffer.Take(owner)?.Entry);
  }

  /// <summary>A captured input error is returned once as a failure and then nothing is pending.</summary>
  /// <returns>Completion of the error-once checks.</returns>
  [Fact]
  public async Task CapturedErrorIsReturnedOnce() {
    var buffer = new NfcLaunchEntryBuffer();
    var owner = new object();
    var error = new NfcError(NfcErrorCode.InvalidData, "android.intent.ndef.invalid");
    buffer.Buffer(owner, NfcLaunchSlot.ForError(error));
    var host = new Host(buffer, () => owner);

    var failed = await host.Service.TakePendingAsync();
    var next = await host.Service.TakePendingAsync();

    Assert.Same(error, failed.Error);
    Assert.Throws<InvalidOperationException>(() => failed.Value);
    Assert.True(next.IsSuccess);
    Assert.Null(next.Value);
  }

  /// <summary>Consumption by the platform surface (Android drain/iOS inbox) and the service is mutually exclusive.</summary>
  /// <returns>Completion of the cross-surface single-consumption checks.</returns>
  [Fact]
  public async Task PlatformSurfaceAndServiceConsumeTheSameSlotOnce() {
    var buffer = new NfcLaunchEntryBuffer();
    var inbox = new IosLaunchInbox(() => Now, buffer);
    var owner = new object();
    var host = new Host(buffer, () => owner);

    inbox.CaptureLaunch(owner, Activity("https://example.com/platform"));
    Assert.NotNull(buffer.Take(owner));
    Assert.Null((await host.Service.TakePendingAsync()).Value);

    inbox.CaptureContinue(owner, Activity("https://example.com/service"));
    Assert.Equal("https://example.com/service", (await host.Service.TakePendingAsync()).Value?.PrimaryUri);
    Assert.Null(buffer.Take(owner));
    Assert.Null(inbox.TakePending(owner));
  }

  /// <summary>The current owner is preferred; otherwise the most recently buffered owner is consumed.</summary>
  /// <returns>Completion of the owner-selection checks.</returns>
  [Fact]
  public async Task CurrentOwnerIsPreferredOtherwiseTheMostRecentEntry() {
    var buffer = new NfcLaunchEntryBuffer();
    var first = new object();
    var second = new object();
    object? current = first;
    buffer.Buffer(first, NfcLaunchSlot.ForEntry(Entry("https://example.com/first")));
    buffer.Buffer(second, NfcLaunchSlot.ForEntry(Entry("https://example.com/second")));
    var host = new Host(buffer, () => current);

    Assert.Equal("https://example.com/first", (await host.Service.TakePendingAsync()).Value?.PrimaryUri);
    buffer.Buffer(first, NfcLaunchSlot.ForEntry(Entry("https://example.com/third")));
    current = null;
    Assert.Equal("https://example.com/third", (await host.Service.TakePendingAsync()).Value?.PrimaryUri);
    Assert.Equal("https://example.com/second", (await host.Service.TakePendingAsync()).Value?.PrimaryUri);
    Assert.Null((await host.Service.TakePendingAsync()).Value);
    // The buffer holds owners weakly; keep both alive so a Release GC cannot drop their entries.
    GC.KeepAlive(first);
    GC.KeepAlive(second);
  }

  /// <summary>A destroyed owner's entry is discarded and never delivered to another owner.</summary>
  /// <returns>Completion of the discard checks.</returns>
  [Fact]
  public async Task DestroyedOwnerDiscardsItsEntry() {
    var buffer = new NfcLaunchEntryBuffer();
    var inbox = new IosLaunchInbox(() => Now, buffer);
    var scene = new object();
    inbox.CaptureSceneContinue(scene, Activity());
    inbox.Destroyed(scene);
    var host = new Host(buffer, () => null);

    Assert.Null((await host.Service.TakePendingAsync()).Value);
  }

  /// <summary>
  ///   Filter-rejected entries are not buffered, are left to the host and are reported to observers, including before
  ///   DI attaches.
  /// </summary>
  /// <returns>Completion of the rejection checks.</returns>
  [Fact]
  public async Task RejectedEntriesAreNotBufferedAndAreReported() {
    var buffer = new NfcLaunchEntryBuffer { Accept = _ => false };
    var inbox = new IosLaunchInbox(() => Now, buffer);
    var observations = new List<IosLaunchObservation>();
    inbox.Observed += observations.Add;
    var owner = new object();

    Assert.False(inbox.CaptureLaunch(owner, Activity()));
    var host = new Host(buffer, () => owner);
    var early = await host.Observer.NextAsync();
    Assert.False(buffer.Buffer(owner, NfcLaunchSlot.ForEntry(Entry())));
    var late = await host.Observer.NextAsync();

    Assert.Equal(IosLaunchOutcome.Rejected, Assert.Single(observations).Outcome);
    foreach (var report in new[] { early, late }) {
      Assert.Equal(NfcErrorCode.Configuration, report.Error?.Code);
      Assert.Equal(NfcLaunchEntryService.FilterRejectedReason, report.Error?.ReasonCode);
    }
    Assert.Null((await host.Service.TakePendingAsync()).Value);
  }

  /// <summary>Rejection reports retained before the service attaches are bounded.</summary>
  [Fact]
  public void PreAttachRejectionsAreBounded() {
    var buffer = new NfcLaunchEntryBuffer { Accept = _ => false };
    var owner = new object();
    for (var index = 0; index < 40; index++) buffer.Buffer(owner, NfcLaunchSlot.ForEntry(Entry()));
    var count = 0;

    buffer.AttachRejectionSink(() => count++);

    Assert.Equal(16, count);
  }

  /// <summary>Errors bypass the entry filter, so they are still returned once.</summary>
  [Fact]
  public void ErrorsAreNotFiltered() {
    var buffer = new NfcLaunchEntryBuffer { Accept = _ => false };
    var owner = new object();

    Assert.True(buffer.Buffer(owner, NfcLaunchSlot.ForError(new(NfcErrorCode.InvalidData, "test.invalid"))));
    Assert.NotNull(buffer.Take(owner)?.Error);
  }

  public static TheoryData<string, string?, bool> UriFilterCases => new() {
    { "https://example.com/tag", "/tag", true },
    { "https://example.com/tag/child", "/tag", true },
    { "https://example.com/tagged", "/tag", false },
    { "https://example.com/Tag", "/tag", false },
    { "HTTPS://EXAMPLE.COM/tag", "/tag", true },
    { "http://example.com/tag", "/tag", false },
    { "https://example.com/tag/child", "/tag/", true }
  };

  [Theory]
  [MemberData(nameof(UriFilterCases))]
  public void UriFiltersRespectCaseRulesAndSegmentBoundaries(string primaryUri, string? pathPrefix, bool expected) {
    var accept = NfcLaunchEntryResolution.CreateAcceptanceRule(new() {
      UriFilters = [new("https", "example.com", pathPrefix)]
    });

    Assert.Equal(expected, accept(Entry(primaryUri)));
  }

  [Fact]
  public void EmptyFiltersAcceptEveryEntry() {
    var accept = NfcLaunchEntryResolution.CreateAcceptanceRule(new());

    Assert.True(accept(Entry("https://example.com/tag")));
    Assert.True(accept(AndroidEntryWithoutNdef()));
  }

  [Fact]
  public void MimeFiltersMatchAnyRecordInTheMessage() {
    var message = new NfcNdefMessage([
      NfcNdefRtd.CreateUriRecord("https://example.com/other"),
      MimeRecord("text/plain")
    ]);
    var entry = NfcLaunchEntry.FromIos(NfcLaunchActivation.Warm, Now, message, "https://example.com/other");
    var accept = NfcLaunchEntryResolution.CreateAcceptanceRule(new() { MimeTypes = ["TEXT/PLAIN"] });

    Assert.True(accept(entry));
  }

  [Fact]
  public void AcceptUnfilteredOnlyAppliesWhenNdefDataIsMissing() {
    var missingNdef = AndroidEntryWithoutNdef();
    var missingNdefWithUri = NfcLaunchEntry.FromIos(
      NfcLaunchActivation.Warm, Now, null, "https://example.com/only-this");
    var withNdef = Entry("https://example.com/no-match");
    var rejectMissing = NfcLaunchEntryResolution.CreateAcceptanceRule(new() {
      UriFilters = [new("https", "example.com", "/only-this")],
      AcceptUnfiltered = false
    });
    var acceptMissing = NfcLaunchEntryResolution.CreateAcceptanceRule(new() {
      UriFilters = [new("https", "example.com", "/only-this")],
      AcceptUnfiltered = true
    });

    Assert.False(rejectMissing(missingNdef));
    Assert.False(rejectMissing(missingNdefWithUri));
    Assert.True(acceptMissing(missingNdef));
    Assert.True(acceptMissing(missingNdefWithUri));
    Assert.False(acceptMissing(withNdef));
  }

  /// <summary>Without an opt-in the native service reports missing configuration and fails with launch.notEnabled.</summary>
  /// <returns>Completion of the not-enabled checks.</returns>
  [Fact]
  public async Task NotOptedInReportsConfigurationFailure() {
    var host = new Host(null, () => null, capability: NfcLaunchEntryCapabilities.Android(false));

    var result = await host.Service.TakePendingAsync();

    Assert.Equal(NfcAvailability.ConfigurationMissing, host.Service.Capability.Availability);
    Assert.Equal(NfcErrorCode.Configuration, result.Error?.Code);
    Assert.Equal(NfcLaunchEntryCapabilities.NotEnabledReason, result.Error?.ReasonCode);
    Assert.Same(result, await host.Observer.NextAsync());
  }

  /// <summary>The service is registered on every target and the portable target reports it as not implemented.</summary>
  /// <param name="optIn">Whether the host opted in to launch entries.</param>
  /// <returns>Completion of the DI resolution checks.</returns>
  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task PortableTargetResolvesANotImplementedServiceWithoutAPlatformProvider(bool optIn) {
    var services = new ServiceCollection();
    services.AddSingleton<INfcPlatformProvider>(_ => throw new InvalidOperationException("No provider may be resolved."));
    services.AddNfc(optIn ? new() { LaunchEntry = new() } : null);
    await using var provider = services.BuildServiceProvider();

    var service = provider.GetRequiredService<INfcLaunchEntryService>();
    var result = await service.TakePendingAsync();

    Assert.Same(service, provider.GetRequiredService<INfcLaunchEntryService>());
    Assert.Equal(NfcFeature.LaunchEntry, service.Capability.Feature);
    Assert.Equal(NfcImplementationSupport.NotImplemented, service.Capability.Support);
    Assert.Equal(NfcErrorCode.Unsupported, result.Error?.Code);
    Assert.Equal(NfcLaunchEntryCapabilities.NotImplementedReason, result.Error?.ReasonCode);
    Assert.Null(RegistrationOf(services).LaunchBuffer);
  }

  /// <summary>Platform capability rows: Android ready, iOS device-dependent, both missing configuration without opt-in.</summary>
  [Fact]
  public void PlatformCapabilitiesReflectTheOptIn() {
    Assert.Equal(NfcAvailability.Ready, NfcLaunchEntryCapabilities.Android(true).Availability);
    Assert.Equal(NfcAvailability.Unknown, NfcLaunchEntryCapabilities.Ios(true).Availability);
    foreach (var capability in new[] { NfcLaunchEntryCapabilities.Android(false), NfcLaunchEntryCapabilities.Ios(false) }) {
      Assert.Equal(NfcImplementationSupport.Native, capability.Support);
      Assert.Equal(NfcAvailability.ConfigurationMissing, capability.Availability);
      Assert.Equal(NfcLaunchEntryCapabilities.NotEnabledReason, capability.ReasonCode);
    }
  }

  /// <summary>Only <see cref="NfcResult{T}.SuccessOrNull"/> creates a successful null value.</summary>
  [Fact]
  public void SuccessOrNullAllowsANullValueButSuccessDoesNot() {
    var context = NfcOperationContext.Create();

    var empty = NfcResult<NfcLaunchEntry?>.SuccessOrNull(context, null);

    Assert.True(empty.IsSuccess);
    Assert.Null(empty.Value);
    Assert.Throws<ArgumentNullException>(() => NfcResult<NfcLaunchEntry?>.Success(context, null));
    Assert.Equal("value", NfcResult<string?>.SuccessOrNull(context, "value").Value);
  }

  private static NfcNdefMessage UriMessage(string uri) => new([NfcNdefRtd.CreateUriRecord(uri)]);

  private static NfcNdefRecord MimeRecord(string mime) =>
    new(NfcNdefTypeNameFormat.Mime, mime.Select(character => (byte)character), null, [0x01, 0x02]);

  private static IosLaunchActivity Activity(string uri = "https://example.com/tag") =>
    new(new object(), IosLaunchInbox.BrowsingWebActivityType, UriMessage(uri), uri);

  private static NfcLaunchEntry Entry(string uri = "https://example.com/tag") =>
    NfcLaunchEntry.FromIos(NfcLaunchActivation.Warm, Now, UriMessage(uri), uri);

  private static NfcLaunchEntry AndroidEntryWithoutNdef() {
    var snapshot = new NfcTagSnapshot(
      [0x01], ["android.nfc.tech.NfcA"], [NfcProtocol.Ndef],
      new(NfcNdefSupport.NotInspected, null, null, null, NfcDataProvenance.NotInspected),
      new(NfcDataProvenance.NoData, null));
    return NfcLaunchEntry.FromAndroid(
      NfcLaunchSource.AndroidTagDiscovered, NfcLaunchActivation.Warm, Now, null, snapshot, false);
  }

  private static NfcRegistration RegistrationOf(IServiceCollection services) =>
    services.Select(service => service.ImplementationInstance).OfType<NfcRegistration>().Single();

  private sealed class Host {
    internal Host(NfcLaunchEntryBuffer? buffer, Func<object?> currentOwner, INfcEventDispatcher? dispatcher = null,
      NfcFeatureCapability? capability = null) {
      dispatcher ??= new NfcEventDispatcher();
      Service = new(buffer, capability ?? NfcLaunchEntryCapabilities.Ios(true), currentOwner, dispatcher,
        new(dispatcher, [Observer]));
    }

    internal RecordingObserver Observer { get; } = new();
    internal NfcLaunchEntryService Service { get; }
  }

  private sealed class RecordingObserver : INfcOperationObserver {
    private readonly ConcurrentQueue<NfcResult> _results = new();
    private readonly SemaphoreSlim _available = new(0);

    public void OnCompleted(NfcResult result) {
      _results.Enqueue(result);
      _available.Release();
    }

    internal async Task<NfcResult> NextAsync() {
      Assert.True(await _available.WaitAsync(Timeout), "No operation result was published.");
      Assert.True(_results.TryDequeue(out var result));
      return result;
    }
  }
}
