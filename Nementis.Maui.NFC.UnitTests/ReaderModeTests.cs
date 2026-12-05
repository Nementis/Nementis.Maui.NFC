using System.Collections.Immutable;
using Microsoft.Extensions.DependencyInjection;
using Nementis.Maui.NFC.AndroidExtensions;
using Nementis.Maui.NFC.Configuration;
using Nementis.Maui.NFC.Platforms.Android;

namespace Nementis.Maui.NFC.Tests;

/// <summary>Exercises the production reader provider and common discovery/session pipeline without RF success stubs.</summary>
public sealed class ReaderModeTests {
  /// <summary>Keeps native/adapted support stable when permission, radio or hardware availability changes.</summary>
  /// <param name="availability">The transient native condition, not an implementation classification.</param>
  [Theory]
  [InlineData(NfcAvailability.Disabled)]
  [InlineData(NfcAvailability.HardwareMissing)]
  [InlineData(NfcAvailability.ConfigurationMissing)]
  public void InitialReportsExposeSharedBehaviorWithoutAcquiringAReader(NfcAvailability availability) {
    var adapter = new RecordingReader {
      DiscoveryCapability = new(NfcFeature.Discovery, NfcImplementationSupport.Native, availability, "test.unavailable")
    };
    var report = new AndroidReaderModeProvider(adapter).Capabilities;
    Assert.Empty(adapter.Registrations);
    Assert.Equal(NfcFilterApplication.Software, report.Discovery!.ProtocolFilterApplication);
    Assert.False(report.Discovery.SystemUiRequired);
    Assert.Equal(NfcDataProvenance.Cached, report.Discovery.NdefDataProvenance);
    Assert.Equal(NfcDataProvenance.Cached, report.Discovery.NdefStatusProvenance);
    Assert.Equal(NfcImplementationSupport.Native, report.Features.Single(item => item.Feature == NfcFeature.NdefRead).Support);
    Assert.Equal(availability, report.Features.Single(item => item.Feature == NfcFeature.NdefRead).Availability);
    Assert.Equal(NfcImplementationSupport.Adapted, report.Features.Single(item => item.Feature == NfcFeature.Iso15693).Support);
    Assert.Equal(availability == NfcAvailability.ConfigurationMissing, report.Diagnostics.Any(item =>
      item.Kind == NfcCapabilityDiagnosticKind.ConfigurationRequired && item.Feature == NfcFeature.Discovery));
    Assert.Equal(NfcLaunchEntryCapabilities.Android(false),
      report.Features.Single(item => item.Feature == NfcFeature.LaunchEntry));
  }

  [Fact]
  public void InsecureLaunchSchemeDiagnosticIsReported() {
    var adapter = new RecordingReader();
    var report = new AndroidReaderModeProvider(adapter, launchEntry: new NfcLaunchEntryOptions {
      UriFilters = [new("http", "example.com", null)]
    }).Capabilities;

    Assert.Contains(report.Diagnostics, item => item.Code == "launch.scheme.insecure"
      && item.Kind == NfcCapabilityDiagnosticKind.Limitation
      && item.Feature == NfcFeature.LaunchEntry);
  }

  /// <summary>Commits effective inspection/filter behavior, deduplicates
  ///   reconstructed reports and exposes suspension consistently.</summary>
  /// <returns>Completion of startup, reconfiguration, pause, resume and immutable-event assertions.</returns>
  [Fact]
  public async Task SharedReportsTrackEffectivePolicyAndSessionAvailability() {
    await using var host = new ReaderHost();
    var initial = host.Service.Capabilities;
    var changes = new List<NfcCapabilitiesChangedEventArgs>();
    host.Service.CapabilitiesChanged += (_, change) => {
      Assert.Same(change.Current, host.Service.Capabilities);
      changes.Add(change);
    };
    var session = await host.StartAsync(new AndroidNfcScanOptions {
      Mode = NfcDiscoveryMode.Tag,
      Reader = new() { SkipNdefCheck = true }
    });
    Assert.Equal(NfcBackend.AndroidReaderMode, host.Service.Capabilities.Discovery!.ActiveBackend);
    Assert.Equal(NfcFilterApplication.Native, host.Service.Capabilities.Discovery.ProtocolFilterApplication);
    Assert.Equal(NfcDataProvenance.NotInspected, host.Service.Capabilities.Discovery.NdefDataProvenance);
    Assert.Equal(NfcAvailability.TagRequired,
      host.Service.Capabilities.Features.Single(item => item.Feature == NfcFeature.NdefRead).Availability);
    var count = changes.Count;
    await host.Service.RefreshCapabilitiesAsync();
    await host.Service.RefreshCapabilitiesAsync();
    Assert.Equal(count, changes.Count);
    var reconfigured = await session.ReconfigureAsync(new() { Mode = NfcDiscoveryMode.Tag, Protocols = [NfcProtocol.Iso7816] });
    Assert.True(reconfigured.IsSuccess);
    Assert.Equal(NfcFilterApplication.Software, host.Service.Capabilities.Discovery.ProtocolFilterApplication);
    Assert.Equal(NfcDataProvenance.Cached, host.Service.Capabilities.Discovery.NdefDataProvenance);
    host.Lifecycle.Paused(host.Owner);
    await host.Service.WhenIdleAsync();
    Assert.Equal(NfcAvailability.Suspended,
      host.Service.Capabilities.Features.Single(item => item.Feature == NfcFeature.NdefRead).Availability);
    Assert.Null(host.Service.Capabilities.Discovery.ActiveBackend);
    Assert.NotEmpty(host.Service.Capabilities.Diagnostics);
    host.Lifecycle.Resumed(host.Owner);
    await host.Service.WhenIdleAsync();
    Assert.Equal(NfcBackend.AndroidReaderMode, host.Service.Capabilities.Discovery.ActiveBackend);
    await session.StopAsync();
    Assert.True(initial.SemanticallyEquals(host.Service.Capabilities));
    Assert.Null(initial.Discovery!.ActiveBackend);
  }

  /// <summary>Ends the active session and its tag when native adapter broadcasts report disabled hardware.</summary>
  /// <returns>Completion of capability refresh, native release and lifetime invalidation assertions.</returns>
  [Fact]
  public async Task AdapterStateRefreshEndsActiveSessionAndOldTag() {
    await using var host = new ReaderHost();
    var session = await host.StartAsync(new() { Mode = NfcDiscoveryMode.Tag });
    INfcTag? tag = null;
    session.TagDiscovered += (_, args) => tag = args.Tag;
    host.Adapter.Registrations[0].Activation.Discover!(Snapshot(NfcNdefSupport.Unsupported));
    await host.Service.WhenIdleAsync();
    Assert.NotNull(tag);
    host.Adapter.DiscoveryCapability = host.Adapter.DiscoveryCapability with {
      Availability = NfcAvailability.Disabled,
      ReasonCode = "adapter.disabled"
    };
    host.Lifecycle.RefreshCapabilities();
    await host.Service.WhenIdleAsync();
    Assert.Equal(NfcSessionState.Invalidated, session.State);
    Assert.False(tag.IsValid);
    Assert.Equal(NfcAvailability.Disabled,
      host.Service.Capabilities.Features.Single(feature => feature.Feature == NfcFeature.Discovery).Availability);
  }

  /// <summary>Verifies exact Android technology mappings and that RF polling families do not invent higher protocols.</summary>
  /// <param name="technology">The Android technology name supplied by discovery.</param>
  /// <param name="protocol">The established portable family, or null when none can be inferred.</param>
  [Theory]
  [InlineData("android.nfc.tech.IsoDep", NfcProtocol.Iso7816)]
  [InlineData("android.nfc.tech.NfcV", NfcProtocol.Iso15693)]
  [InlineData("android.nfc.tech.NfcF", NfcProtocol.FeliCa)]
  [InlineData("android.nfc.tech.MifareClassic", NfcProtocol.Mifare)]
  [InlineData("android.nfc.tech.MifareUltralight", NfcProtocol.Mifare)]
  [InlineData("android.nfc.tech.NfcA", null)]
  [InlineData("android.nfc.tech.NfcB", null)]
  [InlineData("android.nfc.tech.NfcBarcode", null)]
  [InlineData("unknown.vendor.Technology", null)]
  public void NativeTechnologyMappingsNeverGuessCapabilities(string technology, NfcProtocol? protocol) {
    byte[] identifier = [1, 2];
    string[] technologies = [technology];
    var snapshot = AndroidDiscoverySnapshot.Create(identifier, technologies,
      new(NfcNdefSupport.NotInspected, null, null, null, NfcDataProvenance.NotInspected),
      new(NfcDataProvenance.NotInspected, null));
    identifier[0] = 99;
    technologies[0] = "mutated";
    Assert.Equal(1, snapshot.Identifier[0]);
    Assert.Equal(technology, Assert.Single(snapshot.Technologies));
    if (protocol.HasValue) Assert.Equal(protocol.Value, Assert.Single(snapshot.Protocols));
    else Assert.Empty(snapshot.Protocols);
  }

  /// <summary>Checks native NDEF capability remains independent of cached message presence and record count.</summary>
  /// <param name="hasEmptyMessage">Whether native discovery supplied an empty cached message object.</param>
  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public void NdefSupportDoesNotDependOnCachedRecordCount(bool hasEmptyMessage) {
    var snapshot = AndroidDiscoverySnapshot.Create(null, ["android.nfc.tech.Ndef"],
      new(NfcNdefSupport.Supported, true, 128, false, NfcDataProvenance.Cached),
      new(hasEmptyMessage ? NfcDataProvenance.Cached : NfcDataProvenance.NoData,
        hasEmptyMessage ? new NfcNdefMessage([]) : null));
    Assert.Equal(NfcProtocol.Ndef, Assert.Single(snapshot.Protocols));
    Assert.Equal(NfcNdefSupport.Supported, snapshot.NdefStatus.Support);
    Assert.Empty(snapshot.Identifier);
    Assert.Equal(128, snapshot.NdefStatus.CapacityBytes);
  }

  /// <summary>Verifies broad defaults, software NDEF filtering and explicit device-dependent polling disclosure.</summary>
  [Fact]
  public async Task DefaultsRequestAllPublicPollingFamiliesWithNdefInspection() {
    await using var host = new ReaderHost();
    var session = await host.StartAsync(new());
    var registration = Assert.Single(host.Adapter.Registrations);
    Assert.Equal(AndroidNfcPollingTechnologies.All, registration.Options.PollingTechnologies);
    Assert.False(registration.Options.SkipNdefCheck);
    Assert.False(registration.Options.NoPlatformSounds);
    Assert.Null(registration.Options.PresenceCheckDelayMilliseconds);
    Assert.Equal(NfcBackend.AndroidReaderMode, session.EffectiveOptions.Backend);
    Assert.Equal(NfcFilterApplication.Software, session.EffectiveOptions.FilterApplication);
    Assert.True(session.EffectiveOptions.NdefInspected);
    Assert.False(session.EffectiveOptions.SystemUiRequired);
    Assert.Contains("android.reader.polling.deviceDependent", session.EffectiveOptions.Limitations);
    Assert.Equal(NfcImplementationSupport.Native, host.Service.Capabilities.Features
      .Single(feature => feature.Feature == NfcFeature.AndroidReaderMode).Support);
    Assert.Equal(NfcImplementationSupport.Native, host.Service.Capabilities.Features
      .Single(feature => feature.Feature == NfcFeature.NdefRead).Support);
  }

  /// <summary>Declares that Android prompts are host-rendered and exposes the supplied texts without inventing defaults.</summary>
  /// <param name="suppliedPrompt">Whether the application supplies prompt texts.</param>
  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task PromptIsDeclaredHostRenderedAndExposesApplicationTexts(bool suppliedPrompt) {
    await using var host = new ReaderHost();
    var prompt = new NfcScanPrompt(Scanning: "Scan now", Success: "Done");
    var session = await host.StartAsync(new() { Prompt = suppliedPrompt ? prompt : null });
    Assert.Contains(NfcScanPrompt.HostRenderedLimitation, session.EffectiveOptions.Limitations);
    Assert.Equal(suppliedPrompt ? prompt : new NfcScanPrompt(), session.EffectiveOptions.Prompt);
    Assert.Contains(host.Service.Capabilities.Diagnostics, diagnostic => diagnostic.Code == "prompt.hostRendered");
  }

  /// <summary>Delivers prompt updates to the host and rejects blank text or ended sessions.</summary>
  [Fact]
  public async Task PromptUpdatesAreDeliveredToTheHostWhileActive() {
    await using var host = new ReaderHost();
    var session = await host.StartAsync(new());
    var prompt = Assert.IsType<INfcPromptSession>(session, exactMatch: false);
    var updates = new List<NfcPromptUpdatedEventArgs>();
    prompt.PromptUpdated += (_, args) => updates.Add(args);
    await Assert.ThrowsAsync<ArgumentException>(() => prompt.UpdatePromptAsync(" "));
    Assert.True((await prompt.UpdatePromptAsync("Hold steady")).IsSuccess);
    await host.Service.WhenIdleAsync();
    var update = Assert.Single(updates);
    Assert.Equal("Hold steady", update.Message);
    Assert.Equal(session.Id, update.SessionId);
    using var cancelled = new CancellationTokenSource();
    await cancelled.CancelAsync();
    Assert.Equal(NfcErrorCode.Cancelled, (await prompt.UpdatePromptAsync("Ignored", cancelled.Token)).Error!.Code);
    Assert.True((await session.StopAsync()).IsSuccess);
    Assert.Equal(NfcErrorCode.SessionEnded, (await prompt.UpdatePromptAsync("Late")).Error!.Code);
    Assert.Single(updates);
  }

  /// <summary>Verifies all three modes receive one common projection with all known protocols retained.</summary>
  /// <param name="mode">The portable discovery intent to project.</param>
  [Theory]
  [InlineData(NfcDiscoveryMode.Ndef)]
  [InlineData(NfcDiscoveryMode.Tag)]
  [InlineData(NfcDiscoveryMode.Technology)]
  public async Task EachModeProjectsOneAcceptedDiscoveryWithoutHidingCapabilities(NfcDiscoveryMode mode) {
    await using var host = new ReaderHost();
    var criteria = mode == NfcDiscoveryMode.Technology
      ? ImmutableHashSet.Create(NfcProtocol.Iso7816, NfcProtocol.FeliCa)
      : ImmutableHashSet<NfcProtocol>.Empty;
    var session = await host.StartAsync(new() { Mode = mode, Protocols = criteria });
    var discoveries = new List<NfcTagDiscoveredEventArgs>();
    session.TagDiscovered += (_, discovery) => discoveries.Add(discovery);
    var snapshot = Snapshot(NfcNdefSupport.Supported, NfcProtocol.Ndef, NfcProtocol.Iso7816);
    host.Adapter.Registrations[0].Activation.Discover!(snapshot);
    await host.Service.WhenIdleAsync();
    var accepted = Assert.Single(discoveries);
    Assert.Equal(mode, accepted.Mode);
    Assert.Same(snapshot, accepted.Tag.Snapshot);
    Assert.Equal(session.Id, accepted.Tag.SessionId);
    Assert.True(accepted.Tag.IsValid);
    Assert.Contains(NfcProtocol.Ndef, accepted.Tag.Snapshot.Protocols);
    Assert.Equal(criteria.IsEmpty ? [] : new[] { NfcProtocol.Iso7816 }, accepted.MatchedProtocols);
    Assert.Null(accepted.Tag.GetProtocol<INfcNdefTag>());
  }

  /// <summary>Checks default non-NDEF suppression, explicit incompatible delivery and exact any-of matching.</summary>
  /// <param name="notifyIncompatible">Whether the NDEF policy explicitly requests incompatible discoveries.</param>
  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task NdefPolicyAndProtocolCriteriaAreAppliedExactly(bool notifyIncompatible) {
    await using var host = new ReaderHost();
    var session = await host.StartAsync(new() {
      NonNdefPolicy = notifyIncompatible ? NfcNonNdefPolicy.NotifyIncompatible : NfcNonNdefPolicy.Ignore,
      Protocols = ImmutableHashSet.Create(NfcProtocol.Iso7816, NfcProtocol.FeliCa)
    });
    var discoveries = new List<NfcTagDiscoveredEventArgs>();
    session.TagDiscovered += (_, discovery) => discoveries.Add(discovery);
    var activation = host.Adapter.Registrations[0].Activation;
    activation.Discover!(Snapshot(NfcNdefSupport.Unsupported, NfcProtocol.Iso7816));
    activation.Discover!(Snapshot(NfcNdefSupport.Supported, NfcProtocol.Ndef));
    activation.Discover!(Snapshot(NfcNdefSupport.Supported, NfcProtocol.Ndef, NfcProtocol.FeliCa));
    await host.Service.WhenIdleAsync();
    Assert.Equal(notifyIncompatible ? 2 : 1, discoveries.Count);
    Assert.Equal(new[] { NfcProtocol.FeliCa }, discoveries.Last().MatchedProtocols);
  }

  /// <summary>Checks fast/raw mode keeps explicit native options and truthful not-inspected provenance.</summary>
  [Fact]
  public async Task RawPolicyDoesNotInventAbsentNdefOrDropNativeOptions() {
    await using var host = new ReaderHost();
    var reader = new AndroidNfcReaderOptions {
      PollingTechnologies = AndroidNfcPollingTechnologies.NfcB | AndroidNfcPollingTechnologies.NfcV,
      SkipNdefCheck = true,
      NoPlatformSounds = true,
      PresenceCheckDelayMilliseconds = 0
    };
    var session = await host.StartAsync(new AndroidNfcScanOptions { Mode = NfcDiscoveryMode.Tag, Reader = reader });
    NfcTagDiscoveredEventArgs? received = null;
    session.TagDiscovered += (_, discovery) => received = discovery;
    var registration = Assert.Single(host.Adapter.Registrations);
    Assert.Same(reader, registration.Options);
    registration.Activation.Discover!(Snapshot(NfcNdefSupport.NotInspected, NfcProtocol.Iso15693));
    await host.Service.WhenIdleAsync();
    Assert.False(session.EffectiveOptions.NdefInspected);
    Assert.Equal(NfcFilterApplication.Native, session.EffectiveOptions.FilterApplication);
    Assert.Contains("android.reader.ndef.notInspected", session.EffectiveOptions.Limitations);
    Assert.Equal(NfcNdefSupport.NotInspected, received!.Tag.Snapshot.NdefStatus.Support);
    Assert.Equal(NfcDataProvenance.NotInspected, received.Tag.Snapshot.NdefData.Provenance);
  }

  /// <summary>Rejects invalid polling flags, negative delays, null options and contradictory NDEF policies.</summary>
  [Fact]
  public async Task InvalidNativeOptionsNeverAcquireReaderMode() {
    await using var host = new ReaderHost();
    AndroidNfcScanOptions[] invalid = [
      new() { Reader = null! },
      new() { Reader = new() { PollingTechnologies = AndroidNfcPollingTechnologies.None } },
      new() { Reader = new() { PollingTechnologies = (AndroidNfcPollingTechnologies)32 } },
      new() { Reader = new() { PresenceCheckDelayMilliseconds = -1 } },
      new() { Reader = new() { SkipNdefCheck = true } },
      new() {
        Mode = NfcDiscoveryMode.Tag, Protocols = ImmutableHashSet.Create(NfcProtocol.Ndef),
        Reader = new() { SkipNdefCheck = true }
      }
    ];
    foreach (var options in invalid) {
      await Assert.ThrowsAsync<ArgumentException>(() => host.Service.StartSessionAsync(options));
      Assert.Null(host.Service.CurrentSession);
    }
    Assert.Empty(host.Adapter.Registrations);
  }

  /// <summary>Checks actual configuration/hardware failures remain actionable and never certify a scan.</summary>
  /// <param name="availability">The native availability to expose.</param>
  /// <param name="code">The expected portable failure category.</param>
  [Theory]
  [InlineData(NfcAvailability.ConfigurationMissing, NfcErrorCode.Configuration)]
  [InlineData(NfcAvailability.HardwareMissing, NfcErrorCode.NotAvailable)]
  [InlineData(NfcAvailability.Disabled, NfcErrorCode.NotAvailable)]
  public async Task UnavailableReaderReturnsTypedFailureWithoutActivation(NfcAvailability availability, NfcErrorCode code) {
    await using var host = new ReaderHost();
    host.Adapter.DiscoveryCapability = new(NfcFeature.Discovery, NfcImplementationSupport.Native,
      availability, "test.native.unavailable");
    var result = await host.Service.StartSessionAsync(new());
    Assert.Equal(code, result.Error!.Code);
    Assert.Equal("test.native.unavailable", result.Error.ReasonCode);
    Assert.Empty(host.Adapter.Registrations);
    Assert.Null(host.Service.CurrentSession);
  }

  /// <summary>Verifies pause/resume rejects old discoveries, invalidates handles and cannot revive a disposed session.</summary>
  [Fact]
  public async Task PauseResumeAndDisposalRejectStaleGenerationsAndInvalidateTags() {
    await using var host = new ReaderHost();
    var session = await host.StartAsync(new() { Mode = NfcDiscoveryMode.Tag });
    var discoveries = new List<INfcTag>();
    session.TagDiscovered += (_, discovery) => discoveries.Add(discovery.Tag);
    var first = host.Adapter.Registrations[0].Activation;
    first.Discover!(Snapshot(NfcNdefSupport.Unsupported));
    await host.Service.WhenIdleAsync();
    var tag = Assert.Single(discoveries);
    NfcInvalidatedEventArgs? invalidation = null;
    tag.Invalidated += (_, args) => {
      Assert.False(tag.IsValid);
      invalidation = args;
    };
    host.Lifecycle.Paused(host.Owner);
    first.Discover!(Snapshot(NfcNdefSupport.Unsupported));
    await host.Service.WhenIdleAsync();
    Assert.Equal(NfcSessionState.Suspended, session.State);
    Assert.Equal(NfcInvalidationReason.OwnerChanged, invalidation!.Reason);
    host.Lifecycle.Resumed(host.Owner);
    await host.Service.WhenIdleAsync();
    first.Discover!(Snapshot(NfcNdefSupport.Unsupported));
    var resumed = host.Adapter.Registrations[1].Activation;
    resumed.Discover!(Snapshot(NfcNdefSupport.Unsupported));
    await host.Service.WhenIdleAsync();
    Assert.Equal(2, discoveries.Count);
    Assert.NotEqual(discoveries[0].Id, discoveries[1].Id);
    await session.DisposeAsync();
    resumed.Discover!(Snapshot(NfcNdefSupport.Unsupported));
    host.Lifecycle.Paused(host.Owner);
    host.Lifecycle.Resumed(host.Owner);
    await host.Service.WhenIdleAsync();
    Assert.Equal(2, discoveries.Count);
    Assert.False(discoveries[1].IsValid);
    Assert.Equal(2, host.Adapter.Registrations.Count);
  }

  /// <summary>Checks a new window owns the reader and stale native callbacks cannot clear its resources.</summary>
  [Fact]
  public async Task OldOwnerCallbacksCannotPublishOrStopAnotherWindow() {
    await using var host = new ReaderHost();
    var session = await host.StartAsync(new() { Mode = NfcDiscoveryMode.Tag });
    var first = host.Adapter.Registrations[0].Activation;
    var secondOwner = new NfcOwner(new object());
    host.Lifecycle.Created(secondOwner);
    host.Lifecycle.Resumed(secondOwner);
    await host.Service.WhenIdleAsync();
    var count = 0;
    session.TagDiscovered += (_, _) => count++;
    first.Discover!(Snapshot(NfcNdefSupport.Unsupported));
    first.Invalidate(NfcInvalidationReason.SystemEnded, null);
    host.Lifecycle.Destroyed(host.Owner);
    host.Adapter.Registrations[1].Activation.Discover!(Snapshot(NfcNdefSupport.Unsupported));
    await host.Service.WhenIdleAsync();
    Assert.Equal(1, count);
    Assert.Equal(1, host.Adapter.Disables);
    Assert.Equal(NfcSessionState.Active, session.State);
  }

  /// <summary>Verifies committed reconfiguration invalidates old handles and rejects old callback generations.</summary>
  [Fact]
  public async Task ReconfigurationCommitsNewPolicyAndInvalidatesPreviousGeneration() {
    await using var host = new ReaderHost();
    var session = await host.StartAsync(new() { Mode = NfcDiscoveryMode.Tag });
    var tags = new List<INfcTag>();
    session.TagDiscovered += (_, discovery) => tags.Add(discovery.Tag);
    var first = host.Adapter.Registrations[0].Activation;
    first.Discover!(Snapshot(NfcNdefSupport.Supported, NfcProtocol.Ndef));
    await host.Service.WhenIdleAsync();
    var result = await session.ReconfigureAsync(new AndroidNfcScanOptions {
      Mode = NfcDiscoveryMode.Technology,
      Protocols = ImmutableHashSet.Create(NfcProtocol.Iso7816),
      Reader = new() { PollingTechnologies = AndroidNfcPollingTechnologies.NfcB }
    });
    Assert.True(result.IsSuccess);
    Assert.False(tags[0].IsValid);
    first.Discover!(Snapshot(NfcNdefSupport.Supported, NfcProtocol.Ndef));
    host.Adapter.Registrations[1].Activation.Discover!(Snapshot(NfcNdefSupport.Unsupported, NfcProtocol.Iso7816));
    await host.Service.WhenIdleAsync();
    Assert.Equal(2, tags.Count);
    Assert.Equal(AndroidNfcPollingTechnologies.NfcB, host.Adapter.Registrations[1].Options.PollingTechnologies);
  }

  /// <summary>Checks ordinary acquisition failure rolls back exactly once without changing effective policy.</summary>
  [Fact]
  public async Task FailedReconfigurationRestoresPreviousNativeRegistrationAndPolicy() {
    await using var host = new ReaderHost();
    var session = await host.StartAsync(new());
    var previous = session.EffectiveOptions;
    host.Adapter.EnableErrors.Enqueue(new(NfcErrorCode.NotAvailable, "test.enable.failed"));
    var failed = await session.ReconfigureAsync(new() { Mode = NfcDiscoveryMode.Tag });
    Assert.Equal("test.enable.failed", failed.Error!.ReasonCode);
    Assert.Same(previous, session.EffectiveOptions);
    Assert.Equal(3, host.Adapter.Registrations.Count);
    Assert.Same(host.Adapter.Registrations[0].Activation, host.Adapter.Registrations[2].Activation);
    Assert.Equal(NfcSessionState.Active, session.State);
  }

  /// <summary>Verifies failed native cleanup blocks both replacement and new competing sessions until released.</summary>
  [Fact]
  public async Task CleanupFailureQuarantinesReaderUntilExplicitRelease() {
    await using var host = new ReaderHost();
    var session = await host.StartAsync(new());
    host.Adapter.DisableError = new(NfcErrorCode.ResourceFailure, "test.disable.failed");
    var failed = await session.ReconfigureAsync(new() { Mode = NfcDiscoveryMode.Tag });
    Assert.Equal(NfcErrorCode.ResourceFailure, failed.Effects.CleanupError!.Code);
    Assert.Equal(NfcErrorCode.ResourceFailure, (await host.Service.StartSessionAsync(new())).Error!.Code);
    Assert.Single(host.Adapter.Registrations);
    host.Adapter.DisableError = null;
    Assert.True((await session.StopAsync()).IsSuccess);
    Assert.True((await host.Service.StartSessionAsync(new())).IsSuccess);
  }

  /// <summary>Verifies stop/disposal from discovery is deadlock-free and cannot be undone by later callbacks.</summary>
  /// <param name="dispose">Whether the subscriber disposes rather than explicitly stops the session.</param>
  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task ReentrantStopOrDisposalFromDiscoveryCannotBeUndone(bool dispose) {
    await using var host = new ReaderHost();
    var session = await host.StartAsync(new() { Mode = NfcDiscoveryMode.Tag });
    Task? stop = null;
    session.TagDiscovered += (_, _) => stop = dispose ? session.DisposeAsync().AsTask() : session.StopAsync();
    var activation = host.Adapter.Registrations[0].Activation;
    activation.Discover!(Snapshot(NfcNdefSupport.Unsupported));
    await host.Service.WhenIdleAsync();
    await stop!.WaitAsync(TimeSpan.FromSeconds(5));
    activation.Discover!(Snapshot(NfcNdefSupport.Unsupported));
    await host.Service.WhenIdleAsync();
    Assert.Equal(NfcSessionState.Stopped, session.State);
    Assert.Single(host.Adapter.Registrations);
  }

  /// <summary>Rejects a callback queued before pause when the owner changes before publication, not just after reconciliation.</summary>
  [Fact]
  public async Task QueuedDiscoveryCannotPublishAfterNativeOwnerWasPaused() {
    TaskCompletionSource? held = null;
    var dispatcher = new NfcEventDispatcher(async notification => {
      if (held is { } gate) await gate.Task;
      notification();
    });
    await using var host = new ReaderHost(dispatcher);
    var session = await host.StartAsync(new() { Mode = NfcDiscoveryMode.Tag });
    var discoveries = 0;
    session.TagDiscovered += (_, _) => discoveries++;
    held = new(TaskCreationOptions.RunContinuationsAsynchronously);
    host.Adapter.Registrations[0].Activation.Discover!(Snapshot(NfcNdefSupport.Unsupported));
    host.Lifecycle.Paused(host.Owner);
    held.SetResult();
    await host.Service.WhenIdleAsync();
    Assert.Equal(0, discoveries);
    Assert.Equal(NfcSessionState.Suspended, session.State);
  }

  /// <summary>Verifies subscriber exceptions fault observable callback work without becoming native failures.</summary>
  [Fact]
  public async Task DiscoverySubscriberExceptionsRemainObservableWithoutInvalidatingSession() {
    var host = new ReaderHost();
    var session = await host.StartAsync(new() { Mode = NfcDiscoveryMode.Tag });
    session.TagDiscovered += (_, _) => throw new InvalidOperationException("test subscriber");
    host.Adapter.Registrations[0].Activation.Discover!(Snapshot(NfcNdefSupport.Unsupported));
    await Assert.ThrowsAsync<InvalidOperationException>(host.Service.WhenIdleAsync);
    Assert.Equal(NfcSessionState.Active, session.State);
    // Observe and release explicitly; disposal intentionally observes the same callback failure.
    await session.StopAsync();
    await Assert.ThrowsAsync<InvalidOperationException>(() => host.DisposeAsync().AsTask());
  }

  /// <summary>Builds immutable metadata without claiming live I/O or decoding native identifiers.</summary>
  /// <param name="support">The known discovery inspection status.</param>
  /// <param name="protocols">The native protocols established by the test discovery.</param>
  /// <returns>A snapshot with no fabricated cached message.</returns>
  private static NfcTagSnapshot Snapshot(NfcNdefSupport support, params NfcProtocol[] protocols) =>
    new(null, ["unknown.vendor.Technology"], protocols,
      new(support, null, null, null, support == NfcNdefSupport.NotInspected
        ? NfcDataProvenance.NotInspected : NfcDataProvenance.Cached),
      new(support == NfcNdefSupport.NotInspected ? NfcDataProvenance.NotInspected : NfcDataProvenance.NoData, null));

  /// <summary>Hosts production coordination and the source-linked production reader provider with a native-call recorder.</summary>
  internal sealed class ReaderHost : IAsyncDisposable {
    /// <summary>Gets the explicit native boundary; it never claims to perform RF operations.</summary>
    internal RecordingReader Adapter { get; } = new();
    /// <summary>Gets the container owning the production coordinator.</summary>
    private ServiceProvider Container { get; }
    /// <summary>Gets the common service and discovery normalization implementation.</summary>
    internal NfcCoordinator Service => Container.GetRequiredService<NfcCoordinator>();
    /// <summary>Gets the lifecycle store used by production arbitration.</summary>
    internal NfcLifecycle Lifecycle => Container.GetRequiredService<NfcLifecycle>();
    /// <summary>Gets the current test activity identity.</summary>
    internal NfcOwner Owner { get; } = new(new object());

    /// <summary>Registers the explicit provider and creates a resumed owner without acquiring native resources.</summary>
    /// <param name="dispatcher">An optional ordered executor for deterministic queued-callback races.</param>
    internal ReaderHost(INfcEventDispatcher? dispatcher = null) {
      var services = new ServiceCollection();
      services.AddSingleton<INfcPlatformProvider>(new AndroidReaderModeProvider(Adapter));
      if (dispatcher is not null) services.AddSingleton(dispatcher);
      services.AddNfc();
      Container = services.BuildServiceProvider();
      Lifecycle.Created(Owner);
      Lifecycle.Resumed(Owner);
    }

    /// <summary>Starts and asserts a successful native registration boundary, not successful tag I/O.</summary>
    /// <param name="options">The discovery policy to apply.</param>
    /// <returns>The owned production scan session.</returns>
    internal async Task<INfcScanSession> StartAsync(NfcScanOptions options) {
      var result = await Service.StartSessionAsync(options);
      Assert.True(result.IsSuccess, result.Error?.ReasonCode);
      return result.Value;
    }

    /// <summary>Releases the container while preserving already-observed subscriber failures in their owning tests.</summary>
    /// <returns>The asynchronous cleanup completion.</returns>
    public ValueTask DisposeAsync() => Container.DisposeAsync();
  }

  /// <summary>Records native registration requests and injects explicit expected failures without simulating NFC data.</summary>
  internal sealed class RecordingReader : IAndroidReaderModeAdapter {
    /// <inheritdoc />
    public NfcFeatureCapability DiscoveryCapability { get; set; } =
      new(NfcFeature.Discovery, NfcImplementationSupport.Native, NfcAvailability.Ready, "test.reader.ready");
    /// <summary>Gets exact registration arguments, including rollback attempts.</summary>
    internal List<(NfcSessionActivation Activation, AndroidNfcReaderOptions Options)> Registrations { get; } = [];
    /// <summary>Gets explicit failures consumed by successive enable attempts.</summary>
    internal Queue<NfcError> EnableErrors { get; } = new();
    /// <summary>Gets the number of native disable requests.</summary>
    internal int Disables { get; private set; }
    /// <summary>Gets or sets the expected native cleanup failure.</summary>
    internal NfcError? DisableError { get; set; }

    /// <inheritdoc />
    public NfcError? Enable(NfcSessionActivation activation, AndroidNfcReaderOptions options) {
      Registrations.Add((activation, options));
      return EnableErrors.TryDequeue(out var error) ? error : null;
    }

    /// <inheritdoc />
    public NfcError? Disable() {
      Disables++;
      return DisableError;
    }
  }
}
