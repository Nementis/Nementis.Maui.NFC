using System.Collections.Immutable;
using Microsoft.Extensions.DependencyInjection;
using Nementis.Maui.NFC.AndroidExtensions;
using Nementis.Maui.NFC.Configuration;
using Nementis.Maui.NFC.Platforms.Android;

namespace Nementis.Maui.NFC.Tests;

/// <summary>Exercises the production transport router and coordinator, not a parallel dispatch ownership implementation.</summary>
public sealed class DispatchTests {
  private static readonly string[] SwitchToDispatchCalls = ["reader.enable", "reader.disable", "dispatch.enable"];
  private static readonly string[] RolledBackDispatchCalls = ["dispatch.disable", "reader.enable", "dispatch.enable"];

  /// <summary>Reports the opted-in launch-entry row without the session overlay while a session is active.</summary>
  /// <returns>Completion of launch-entry capability assertions before and during a session.</returns>
  [Fact]
  public async Task LaunchEntryRowIsIndependentOfTheActiveSession() {
    await using var host = new DispatchHost();
    var before = host.Service.Capabilities.Features.Single(item => item.Feature == NfcFeature.LaunchEntry);
    var started = await host.Service.StartSessionAsync(Options(new()));
    Assert.True(started.IsSuccess);
    var during = host.Service.Capabilities.Features.Single(item => item.Feature == NfcFeature.LaunchEntry);
    await started.Value.StopAsync();
    Assert.Equal(NfcLaunchEntryCapabilities.Android(true), before);
    Assert.Equal(before, during);
  }

  /// <summary>Uses the chosen dispatch backend's availability even when Android's independent reader option is disabled.</summary>
  /// <returns>Completion of native-backend, shared operation and immutable initialization-report assertions.</returns>
  [Fact]
  public async Task DispatchReportsDoNotInheritReaderOnlyDisablement() {
    await using var host = new DispatchHost();
    host.Reader.DiscoveryCapability = host.Reader.DiscoveryCapability with {
      Availability = NfcAvailability.Disabled,
      ReasonCode = "android.reader.option.disabled"
    };
    await host.Service.RefreshCapabilitiesAsync();
    var before = host.Service.Capabilities;
    var started = await host.Service.StartSessionAsync(Options(new()));
    Assert.True(started.IsSuccess);
    var current = host.Service.Capabilities;
    Assert.Equal(NfcAvailability.TagRequired, current.Features.Single(item => item.Feature == NfcFeature.NdefRead).Availability);
    Assert.Equal(NfcAvailability.Disabled, current.Features.Single(item => item.Feature == NfcFeature.AndroidReaderMode).Availability);
    Assert.Equal(NfcBackend.AndroidForegroundDispatch, current.Discovery!.ActiveBackend);
    Assert.Equal(NfcAvailability.Disabled, before.Features.Single(item => item.Feature == NfcFeature.Discovery).Availability);
    await started.Value.StopAsync();
    Assert.True(before.SemanticallyEquals(host.Service.Capabilities));
  }

  /// <summary>Checks adapter refresh uses dispatch availability, not the unrelated API 35 reader option.</summary>
  /// <returns>Completion of backend-specific survival, invalidation and native cleanup assertions.</returns>
  [Fact]
  public async Task AdapterRefreshChecksActualSessionBackend() {
    await using var host = new DispatchHost();
    host.Reader.DiscoveryCapability = host.Reader.DiscoveryCapability with {
      Availability = NfcAvailability.Disabled,
      ReasonCode = "android.reader.option.disabled"
    };
    var started = await host.Service.StartSessionAsync(Options(new()));
    Assert.True(started.IsSuccess);
    host.Lifecycle.RefreshCapabilities();
    await host.Service.WhenIdleAsync();
    Assert.Equal(NfcSessionState.Active, started.Value.State);
    Assert.DoesNotContain("dispatch.disable", host.Calls);
    host.Dispatch.DiscoveryCapability = host.Dispatch.DiscoveryCapability with {
      Availability = NfcAvailability.Disabled,
      ReasonCode = "adapter.disabled"
    };
    host.Lifecycle.RefreshCapabilities();
    await host.Service.WhenIdleAsync();
    Assert.Equal(NfcSessionState.Invalidated, started.Value.State);
    Assert.Contains("dispatch.disable", host.Calls);
  }

  /// <summary>Checks invalid dispatch collections, MIME, URI and OR-of-AND groups fail before native registration.</summary>
  /// <returns>Completion after every invalid configuration has been rejected without native acquisition.</returns>
  [Fact]
  public async Task MalformedFiltersNeverAcquireEitherTransport() {
    await using var host = new DispatchHost();
    AndroidNfcDispatchOptions[] invalid = [
      new() { NdefFilters = default },
      new() { TechnologyGroups = default },
      new() { NdefFilters = [null!] },
      new() { NdefFilters = [new()] },
      new() { NdefFilters = [new() { MimeType = "text" }] },
      new() { NdefFilters = [new() { MimeType = "*/plain" }] },
      new() { NdefFilters = [new() { MimeType = "text/white space" }] },
      new() { NdefFilters = [new() { Scheme = "https:", Host = "example.org" }] },
      new() { NdefFilters = [new() { Scheme = "HTTPS" }] },
      new() { NdefFilters = [new() { Host = "example.org" }] },
      new() { NdefFilters = [new() { Scheme = "https", Port = 443 }] },
      new() { NdefFilters = [new() { Scheme = "https", Host = "example.org", Port = 65536 }] },
      new() { NdefFilters = [new() { Scheme = "https", Host = "example.org", Path = "relative" }] },
      new() { TechnologyGroups = [ImmutableArray<string>.Empty] },
      new() { TechnologyGroups = [default] },
      new() { TechnologyGroups = [["android.nfc.tech.NfcA", " "]] }
    ];
    foreach (var filters in invalid) {
      await Assert.ThrowsAsync<ArgumentException>(() => host.Service.StartSessionAsync(Options(filters)));
      Assert.Null(host.Service.CurrentSession);
    }
    Assert.Empty(host.Dispatch.Activations);
    Assert.Equal(0, host.Reader.Enables);
  }

  /// <summary>Verifies a dispatch scan retains exact native filters while applying shared discovery criteria only once.</summary>
  /// <returns>Completion after a copied snapshot has passed through the real shared projection.</returns>
  [Fact]
  public async Task DispatchUsesCommonProjectionAndRetainsExactNativeOptions() {
    await using var host = new DispatchHost();
    var filters = new AndroidNfcDispatchOptions {
      NdefFilters = [new() { MimeType = "*/*" }, new() { Scheme = "https", Host = "example.org", Path = "/nfc" }],
      TechnologyGroups = [["android.nfc.tech.NfcA", "android.nfc.tech.IsoDep"], ["unknown.Technology"]]
    };
    var options = Options(filters) with { Protocols = ImmutableHashSet.Create(NfcProtocol.Iso7816) };
    var result = await host.Service.StartSessionAsync(options);
    Assert.True(result.IsSuccess);
    var session = result.Value;
    Assert.Same(options, session.EffectiveOptions.Requested);
    Assert.Equal(NfcBackend.AndroidForegroundDispatch, session.EffectiveOptions.Backend);
    Assert.True(session.EffectiveOptions.NdefInspected);
    Assert.Equal(NfcFilterApplication.Software, session.EffectiveOptions.FilterApplication);
    Assert.Same(filters, Assert.Single(host.Dispatch.Activations).Options);
    var discoveries = new List<NfcTagDiscoveredEventArgs>();
    session.TagDiscovered += (_, args) => discoveries.Add(args);
    var activation = host.Dispatch.Activations[0].Activation;
    activation.Discover!(AndroidDiscoverySnapshot.Create([], ["android.nfc.tech.IsoDep"],
      new(NfcNdefSupport.Unsupported, null, null, null, NfcDataProvenance.Cached),
      new(NfcDataProvenance.NoData, null)));
    await host.Service.WhenIdleAsync();
    Assert.Equal(NfcProtocol.Iso7816, Assert.Single(Assert.Single(discoveries).MatchedProtocols));
    Assert.Equal(0, host.Reader.Enables);
  }

  /// <summary>Checks competing sessions cannot bypass ownership and explicit backend switching releases before acquisition.</summary>
  /// <returns>Completion after cross-transport acquisition and ordinary-failure rollback have been asserted.</returns>
  [Fact]
  public async Task BackendSwitchIsExclusiveAndTransactional() {
    await using var host = new DispatchHost();
    var start = await host.Service.StartSessionAsync(new() { Mode = NfcDiscoveryMode.Tag });
    Assert.True(start.IsSuccess);
    var session = start.Value;
    var competing = await host.Service.StartSessionAsync(Options(new()));
    Assert.Equal(NfcErrorCode.Busy, competing.Error?.Code);
    Assert.Empty(host.Dispatch.Activations);
    var switched = await session.ReconfigureAsync(Options(new()));
    Assert.True(switched.IsSuccess);
    Assert.Equal(SwitchToDispatchCalls, host.Calls);
    host.Reader.NextError = new(NfcErrorCode.Configuration, "test.reader.failed");
    var rejected = await session.ReconfigureAsync(new NfcScanOptions { Mode = NfcDiscoveryMode.Tag });
    Assert.Equal(NfcErrorCode.Configuration, rejected.Error?.Code);
    Assert.Equal(NfcBackend.AndroidForegroundDispatch, session.EffectiveOptions.Backend);
    Assert.Equal(RolledBackDispatchCalls, host.Calls.TakeLast(3));
    Assert.Equal(NfcSessionState.Active, session.State);
  }

  /// <summary>Checks failed dispatch cleanup quarantines both transports until explicit release succeeds.</summary>
  /// <returns>Completion after the cleanup gate has been released by an explicit retry.</returns>
  [Fact]
  public async Task DispatchCleanupFailureCannotBeBypassedByReaderMode() {
    await using var host = new DispatchHost();
    var start = await host.Service.StartSessionAsync(Options(new()));
    Assert.True(start.IsSuccess);
    host.Dispatch.DisableError = new(NfcErrorCode.ResourceFailure, "test.dispatch.release.failed");
    Assert.Equal(NfcErrorCode.ResourceFailure, (await start.Value.StopAsync()).Error?.Code);
    Assert.Equal(NfcErrorCode.ResourceFailure,
      (await host.Service.StartSessionAsync(new())).Error?.Code);
    Assert.Equal(0, host.Reader.Enables);
    host.Dispatch.DisableError = null;
    Assert.True((await start.Value.StopAsync()).IsSuccess);
    Assert.True((await host.Service.StartSessionAsync(new())).IsSuccess);
  }

  /// <summary>Verifies old dispatch ingress cannot publish into a resumed activity's generation.</summary>
  /// <returns>Completion after stale and current ingress have both been observed by production arbitration.</returns>
  [Fact]
  public async Task PauseAndOwnerReplacementRejectOldIntentIngress() {
    await using var host = new DispatchHost();
    var start = await host.Service.StartSessionAsync(Options(new()));
    Assert.True(start.IsSuccess);
    var events = 0;
    start.Value.TagDiscovered += (_, _) => events++;
    var old = host.Dispatch.Activations[0].Activation;
    host.Lifecycle.Paused(host.Owner);
    await host.Service.WhenIdleAsync();
    host.Lifecycle.Resumed(host.Owner);
    await host.Service.WhenIdleAsync();
    var snapshot = AndroidDiscoverySnapshot.Create([], [],
      new(NfcNdefSupport.Unsupported, null, null, null, NfcDataProvenance.Cached),
      new(NfcDataProvenance.NoData, null));
    old.Discover!(snapshot);
    host.Dispatch.Activations[^1].Activation.Discover!(snapshot);
    await host.Service.WhenIdleAsync();
    Assert.Equal(1, events);
  }

  /// <summary>Creates a dispatch request without implicitly changing shared discovery policy.</summary>
  /// <param name="filters">The immutable exact native filters.</param>
  /// <returns>A Tag-mode dispatch configuration.</returns>
  private static AndroidNfcScanOptions Options(AndroidNfcDispatchOptions filters) =>
    new() { Backend = NfcBackend.AndroidForegroundDispatch, Mode = NfcDiscoveryMode.Tag, Dispatch = filters };

  /// <summary>Hosts the source-linked production router with deterministic native registration boundaries.</summary>
  private sealed class DispatchHost : IAsyncDisposable {
    /// <summary>Owns real coordinator and ordered event-dispatch resources.</summary>
    private readonly ServiceProvider _container;
    /// <summary>Gets chronological calls across both transports.</summary>
    internal List<string> Calls { get; } = [];
    /// <summary>Gets the reader registration recorder.</summary>
    internal RecordingReader Reader { get; }
    /// <summary>Gets the dispatch registration recorder.</summary>
    internal RecordingDispatch Dispatch { get; }
    /// <summary>Gets the real coordinator whose single session gate arbitrates both transports.</summary>
    internal NfcCoordinator Service => _container.GetRequiredService<NfcCoordinator>();
    /// <summary>Gets the production lifecycle owner store.</summary>
    internal NfcLifecycle Lifecycle => _container.GetRequiredService<NfcLifecycle>();
    /// <summary>Gets a synthetic owner, without claiming Android lifecycle/binding coverage.</summary>
    internal NfcOwner Owner { get; } = new(new object());
    /// <summary>Registers an explicit native boundary, leaving production routing and shared projection unchanged.</summary>
    internal DispatchHost() {
      Reader = new(Calls);
      Dispatch = new(Calls);
      var services = new ServiceCollection();
      services.AddSingleton<INfcPlatformProvider>(new AndroidReaderModeProvider(Reader, Dispatch));
      services.AddNfc();
      _container = services.BuildServiceProvider();
      Lifecycle.Created(Owner);
      Lifecycle.Resumed(Owner);
    }
    /// <summary>Asynchronously releases the real coordinator and any owned session.</summary>
    /// <returns>Completion of container cleanup.</returns>
    public ValueTask DisposeAsync() => _container.DisposeAsync();
  }

  /// <summary>Records reader acquisition/release and injects an explicit next-acquisition error.</summary>
  /// <param name="calls">The shared chronological native-call record.</param>
  private sealed class RecordingReader(List<string> calls) : IAndroidReaderModeAdapter {
    /// <inheritdoc />
    public NfcFeatureCapability DiscoveryCapability { get; set; } = new(NfcFeature.Discovery,
      NfcImplementationSupport.Native, NfcAvailability.Ready, "test.reader.boundary");
    /// <summary>Gets the number of reader acquisition attempts.</summary>
    internal int Enables { get; private set; }
    /// <summary>Gets or sets the next explicit native acquisition failure.</summary>
    internal NfcError? NextError { get; set; }
    /// <inheritdoc />
    public NfcError? Enable(NfcSessionActivation activation, AndroidNfcReaderOptions options) {
      calls.Add("reader.enable");
      Enables++;
      var error = NextError;
      NextError = null;
      return error;
    }
    /// <inheritdoc />
    public NfcError? Disable() {
      calls.Add("reader.disable");
      return null;
    }
  }

  /// <summary>Records exact dispatch requests without manufacturing successful NFC I/O.</summary>
  /// <param name="calls">The shared chronological native-call record.</param>
  private sealed class RecordingDispatch(List<string> calls) : IAndroidForegroundDispatchAdapter {
    /// <inheritdoc />
    public NfcFeatureCapability DiscoveryCapability { get; set; } = new(NfcFeature.AndroidForegroundDispatch,
      NfcImplementationSupport.Native, NfcAvailability.Ready, "test.dispatch.boundary");
    /// <inheritdoc />
    public bool IntentLaunchEnabled => true;
    /// <summary>Gets exact activation and filter arguments, including rollback.</summary>
    internal List<(NfcSessionActivation Activation, AndroidNfcDispatchOptions Options)> Activations { get; } = [];
    /// <summary>Gets or sets the explicit native cleanup failure.</summary>
    internal NfcError? DisableError { get; set; }
    /// <inheritdoc />
    public NfcError? Enable(NfcSessionActivation activation, AndroidNfcDispatchOptions options) {
      calls.Add("dispatch.enable");
      Activations.Add((activation, options));
      return null;
    }
    /// <inheritdoc />
    public NfcError? Disable(NfcInvalidationReason reason) {
      calls.Add("dispatch.disable");
      return DisableError;
    }
  }
}
