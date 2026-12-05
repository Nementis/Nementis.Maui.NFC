using System.Collections.Immutable;
using Microsoft.Extensions.DependencyInjection;
using Nementis.Maui.NFC.Configuration;
using Nementis.Maui.NFC.IosExtensions;
using Nementis.Maui.NFC.Platforms.iOS;

namespace Nementis.Maui.NFC.Tests;

/// <summary>Exercises the production iOS provider and shared completion/ownership engine without claiming physical RF evidence.</summary>
public sealed class IosBaselineTests {
  private static readonly string[] ExpectedIso15693Commands = ["iso15693.readSingleBlock", "iso15693.writeSingleBlock", "iso15693.custom"];
  private static readonly string[] ExpectedFeliCaCommands = ["felica.readWithoutEncryption", "felica.writeWithoutEncryption"];
  private static readonly string[] ExpectedUltralightCommands = ["mifare.ultralight.readFourPages", "mifare.ultralight.writePage"];

  /// <summary>Shows all inspectable missing requirements while distinguishing
  ///   unverified signing from known configuration failure.</summary>
  [Fact]
  public void InitializationDiagnosticsDoNotRequireCastsOrNativePresentation() {
    var api = new ReaderApi {
      Configuration = new(null, [], [], [])
    };
    var report = new IosNfcProvider(api).Capabilities;
    Assert.Empty(api.Readers);
    Assert.True(report.Discovery!.SystemUiRequired);
    Assert.Equal(NfcDataProvenance.NotInspected, report.Discovery.NdefDataProvenance);
    Assert.Equal(NfcImplementationSupport.Native, report.Features.Single(item => item.Feature == NfcFeature.NdefRead).Support);
    Assert.Equal(NfcImplementationSupport.Native, report.Features.Single(item => item.Feature == NfcFeature.NdefMakeReadOnly).Support);
    Assert.DoesNotContain(report.Diagnostics, item => item.Code == "protocol.experimental"
      && item.Feature is NfcFeature.NdefMakeReadOnly or NfcFeature.Mifare);
    Assert.Contains(report.Diagnostics, item => item.Code == "protocol.experimental"
      && item.Feature == NfcFeature.Iso15693 && item.Kind == NfcCapabilityDiagnosticKind.RequiresValidation);
    Assert.Equal(NfcImplementationSupport.UnsupportedByPlatform,
      report.Features.Single(item => item.Feature == NfcFeature.AndroidNativeAccess).Support);
    Assert.Contains(report.Diagnostics, item => item.Code == "ios.configuration.NFCReaderUsageDescription");
    Assert.Contains(report.Diagnostics, item => item.Code == "ios.configuration.readerSessionFormats.declarationAndEntitlement");
    Assert.Contains(report.Diagnostics, item => item.Code == "ios.configuration.iso7816.selectIdentifiers");
    Assert.Contains(report.Diagnostics, item => item.Code == "ios.configuration.felica.systemCodes");
    Assert.Contains(report.Diagnostics, item => item.Code == "ios.entitlements.nativeAuthorizationRequired"
      && item.Kind == NfcCapabilityDiagnosticKind.RequiresValidation);
    Assert.Equal(NfcLaunchEntryCapabilities.Ios(false),
      report.Features.Single(item => item.Feature == NfcFeature.LaunchEntry));
    Assert.Equal(NfcLaunchEntryCapabilities.Ios(true),
      new IosNfcProvider(api, true).Capabilities.Features.Single(item => item.Feature == NfcFeature.LaunchEntry));
  }

  [Fact]
  public void LaunchFilterSchemeDiagnosticsAreReported() {
    var api = new ReaderApi();
    var policy = new NfcLaunchEntryOptions {
      UriFilters = [new("http", "example.com", null), new("custom", "example.com", null)]
    };
    var diagnostics = new IosNfcProvider(api, true, policy).Capabilities.Diagnostics;

    Assert.Contains(diagnostics, item => item.Code == "ios.launch.scheme.unsupported"
      && item.Kind == NfcCapabilityDiagnosticKind.ConfigurationRequired
      && item.Feature == NfcFeature.LaunchEntry);
    Assert.Contains(diagnostics, item => item.Code == "launch.scheme.insecure"
      && item.Kind == NfcCapabilityDiagnosticKind.Limitation
      && item.Feature == NfcFeature.LaunchEntry);
  }

  /// <summary>Reports TECH/TAG_DISCOVERED routing as unsupported by the platform, whether or not launch entries are enabled.</summary>
  /// <param name="launchEntry">Whether the host opted in to launch entries.</param>
  [Theory]
  [InlineData(true)]
  [InlineData(false)]
  public void TechAndTagRoutingIsReportedUnsupportedByPlatform(bool launchEntry) {
    var diagnostics = new IosNfcProvider(new ReaderApi(), launchEntry).Capabilities.Diagnostics;

    Assert.Contains(diagnostics, item => item.Code == "ios.launch.routing.techTag.unsupportedByPlatform"
      && item.Kind == NfcCapabilityDiagnosticKind.Limitation && item.Feature == NfcFeature.LaunchEntry);
  }

  /// <summary>
  ///   Reports the reader-session launch limitation exactly while a reader session is active, whether or not launch
  ///   entries are enabled.
  /// </summary>
  /// <param name="launchEntry">Whether the host opted in to launch entries.</param>
  /// <returns>Completion of the before, during and after capability checks.</returns>
  [Theory]
  [InlineData(true)]
  [InlineData(false)]
  public async Task LaunchCapabilityReportsUnavailableDuringSessionOnlyWhileActive(bool launchEntry) {
    await using var host = new Host(launchEntry);
    static bool Reported(NfcCapabilitySnapshot snapshot) => snapshot.Diagnostics.Any(item =>
      item.Code == "ios.launch.unavailableDuringSession" && item.Kind == NfcCapabilityDiagnosticKind.Limitation
      && item.Feature == NfcFeature.LaunchEntry);
    Assert.False(Reported(host.Service.Capabilities));
    var session = await host.StartAsync();
    Assert.True(Reported(host.Service.Capabilities));
    var launch = host.Service.Capabilities.Features.Single(item => item.Feature == NfcFeature.LaunchEntry);
    Assert.Equal(NfcLaunchEntryCapabilities.Ios(launchEntry), launch);
    await session.StopAsync();
    await host.Service.WhenIdleAsync();
    Assert.False(Reported(host.Service.Capabilities));
  }

  /// <summary>Reports the limitation after the reader is requested and clears it once native invalidation completes.</summary>
  /// <returns>Completion of the native-invalidation capability check.</returns>
  [Fact]
  public async Task UnavailableDuringSessionDiagnosticClearsWhenNativeSessionEnds() {
    await using var host = new Host(true);
    await host.StartAsync();
    Assert.Contains(host.Service.Capabilities.Diagnostics, item => item.Code == "ios.launch.unavailableDuringSession");
    host.Api.Last.End(6);
    await host.Service.WhenIdleAsync();
    Assert.DoesNotContain(host.Service.Capabilities.Diagnostics, item => item.Code == "ios.launch.unavailableDuringSession");
  }

  /// <summary>Does not turn an absent APDU technology or read-only tag into an unimplemented native feature.</summary>
  /// <returns>Completion of native discovery, read-only/absent-view and lifetime-report checks.</returns>
  [Fact]
  public async Task TagAvailabilityNeverChangesImplementationClassification() {
    await using var host = new Host();
    var session = await host.StartAsync();
    var tag = await host.DiscoverAsync(session, new NativeTag(host.Api.Last) { Writable = false });
    var report = tag.Capabilities;
    Assert.Equal(NfcImplementationSupport.Native, report.Features.Single(item => item.Feature == NfcFeature.Iso7816).Support);
    Assert.Equal(NfcAvailability.TagUnsupported, report.Features.Single(item => item.Feature == NfcFeature.Iso7816).Availability);
    Assert.Equal(NfcAvailability.TagUnsupported, report.Features.Single(item => item.Feature == NfcFeature.NdefWrite).Availability);
    Assert.Equal(NfcAvailability.Ready, report.Features.Single(item => item.Feature == NfcFeature.NdefRead).Availability);
    Assert.Null(tag.GetProtocol<INfcIso7816Tag>());
    await session.StopAsync();
    Assert.Equal(NfcAvailability.TagInvalidated,
      tag.Capabilities.Features.Single(item => item.Feature == NfcFeature.NdefRead).Availability);
    Assert.Equal(NfcAvailability.Ready, report.Features.Single(item => item.Feature == NfcFeature.NdefRead).Availability);
  }

  /// <summary>Preserves native-only radio and signed-authorization failures
  ///   until an explicitly requested reader actually activates.</summary>
  /// <param name="code">The native radio-disabled or security-violation error.</param>
  /// <param name="availability">The expected availability, independent of Native support.</param>
  /// <returns>Completion of native invalidation, diagnostics and successful explicit retry checks.</returns>
  [Theory]
  [InlineData(6, NfcAvailability.Disabled)]
  [InlineData(2, NfcAvailability.ConfigurationMissing)]
  public async Task NativeAvailabilityFailuresRemainActionable(long code, NfcAvailability availability) {
    await using var host = new Host();
    await host.StartAsync();
    host.Api.Last.End(code);
    await host.Service.WhenIdleAsync();
    var discovery = host.Service.Capabilities.Features.Single(item => item.Feature == NfcFeature.Discovery);
    Assert.Equal(NfcImplementationSupport.Native, discovery.Support);
    Assert.Equal(availability, discovery.Availability);
    await host.StartAsync();
    Assert.Equal(NfcAvailability.Busy,
      host.Service.Capabilities.Features.Single(item => item.Feature == NfcFeature.Discovery).Availability);
    Assert.DoesNotContain(host.Service.Capabilities.Diagnostics, item => item.Code == "ios.configuration.entitlementOrProvisioning");
  }

  /// <summary>Uses native availability rather than identifiers or a device-model whitelist.</summary>
  /// <returns>Completion of typed unavailability and no-presentation assertions.</returns>
  [Fact]
  public async Task UnavailableNativeReaderNeverCreatesASheet() {
    await using var host = new Host();
    host.Api.NdefReadingAvailable = false;
    host.Api.TagReadingAvailable = false;
    var result = await host.Service.StartSessionAsync(new());
    Assert.Equal(NfcErrorCode.NotAvailable, result.Error!.Code);
    Assert.Empty(host.Api.Readers);
    Assert.Equal(NfcAvailability.HardwareMissing, host.Service.Capabilities.Features
      .Single(feature => feature.Feature == NfcFeature.Discovery).Availability);
  }

  /// <summary>Distinguishes missing usage text, declared reader formats, AIDs and FeliCa system codes.</summary>
  /// <param name="missing">The host configuration element removed from the otherwise usable declaration.</param>
  /// <param name="reason">The stable actionable diagnostic expected before native presentation.</param>
  [Theory]
  [InlineData("usage", "ios.configuration.NFCReaderUsageDescription")]
  [InlineData("formats", "ios.configuration.readerSessionFormats.declarationAndEntitlement")]
  [InlineData("aid", "ios.configuration.iso7816.selectIdentifiers")]
  [InlineData("system", "ios.configuration.felica.systemCodes")]
  [InlineData("malformed", "ios.configuration.protocolIdentifiers.invalid")]
  public void ConfigurationFailuresAreActionableWithoutCertifyingSignedEntitlements(string missing, string reason) {
    var api = new ReaderApi();
    api.Configuration = api.Configuration with {
      UsageDescription = missing == "usage" ? "" : "Read a test tag.",
      DeclaredFormats = missing == "formats" ? [] : ["TAG"],
      ApplicationIdentifiers = missing == "aid" ? [] : missing == "malformed" ? ["not-hex"] : ["A000000001"],
      SystemCodes = missing == "system" ? [] : ["0003"]
    };
    var provider = new IosNfcProvider(api);
    var options = new IosNfcScanOptions {
      Mode = NfcDiscoveryMode.Technology,
      Protocols = [missing == "system" ? NfcProtocol.FeliCa : NfcProtocol.Iso7816],
      Polling = IosNfcPollingOptions.Iso14443 | IosNfcPollingOptions.Iso18092
    };
    var result = provider.Prepare(options, NfcOperationContext.Create());
    Assert.Equal(NfcErrorCode.Configuration, result.Error!.Code);
    Assert.Equal(reason, result.Error.ReasonCode);
    Assert.Empty(api.Readers);
  }

  /// <summary>Uses the current TAG entitlement declaration for either native reader-session kind.</summary>
  /// <param name="mode">The discovery intent selecting the NDEF or tag native session.</param>
  [Theory]
  [InlineData(NfcDiscoveryMode.Ndef)]
  [InlineData(NfcDiscoveryMode.Tag)]
  public void TagEntitlementDeclarationSupportsBothReaderKinds(NfcDiscoveryMode mode) {
    var provider = new IosNfcProvider(new ReaderApi());
    var result = provider.Prepare(new NfcScanOptions { Mode = mode }, NfcOperationContext.Create());
    Assert.True(result.IsSuccess);
    Assert.Equal(mode == NfcDiscoveryMode.Ndef ? NfcBackend.IosNdefSession : NfcBackend.IosTagSession,
      result.Value.Backend);
  }

  /// <summary>Rejects obsolete or unknown entitlement declarations rather than recommending an invalid signed format.</summary>
  /// <param name="formats">The declared formats that cannot match the supported current TAG-only entitlement.</param>
  [Theory]
  [InlineData("NDEF")]
  [InlineData("TAG", "NDEF")]
  [InlineData("UNKNOWN")]
  public void LegacyOrUnknownEntitlementFormatsAreConfigurationFailures(params string[] formats) {
    var api = new ReaderApi();
    api.Configuration = api.Configuration with { DeclaredFormats = formats.ToImmutableHashSet() };
    var result = new IosNfcProvider(api).Prepare(new NfcScanOptions(), NfcOperationContext.Create());
    Assert.Equal(NfcErrorCode.Configuration, result.Error!.Code);
    Assert.Equal("ios.configuration.readerSessionFormats.declarationAndEntitlement", result.Error.ReasonCode);
    Assert.Empty(api.Readers);
  }

  /// <summary>Rejects NDEF-only exact-policy mismatches and impossible polling rather than broadening silently.</summary>
  [Fact]
  public void ExactPoliciesAreNotDroppedOrBroadened() {
    var provider = new IosNfcProvider(new ReaderApi());
    var context = NfcOperationContext.Create();
    var ndef = provider.Prepare(new IosNfcScanOptions {
      Backend = NfcBackend.IosNdefSession,
      Mode = NfcDiscoveryMode.Tag
    }, context);
    Assert.Equal(NfcErrorCode.Unsupported, ndef.Error!.Code);
    var polling = provider.Prepare(new IosNfcScanOptions {
      Mode = NfcDiscoveryMode.Technology,
      Protocols = [NfcProtocol.FeliCa]
    }, context);
    Assert.Equal("ios.polling.excludesRequestedProtocol", polling.Error!.ReasonCode);
    Assert.Throws<ArgumentException>(() => provider.Prepare(new IosNfcScanOptions {
      Polling = (IosNfcPollingOptions)128
    }, context));
    Assert.Throws<ArgumentOutOfRangeException>(() => provider.Prepare(new IosNfcScanOptions {
      OperationTimeout = TimeSpan.Zero
    }, context));
  }

  /// <summary>Does not equate Begin with actual native activation or silently replace an existing sheet.</summary>
  /// <returns>Completion of pending-start, competing-owner and native-readiness assertions.</returns>
  [Fact]
  public async Task StartWaitsForActualNativeReadinessAndSecondStartIsBusy() {
    await using var host = new Host();
    host.Api.ActivateOnBegin = false;
    var pending = host.Service.StartSessionAsync(new());
    await host.Service.WhenIdleAsync();
    Assert.Equal(NfcSessionState.Starting, host.Service.CurrentSession!.State);
    Assert.Null(host.Service.Capabilities.Discovery!.ActiveBackend);
    Assert.False(pending.IsCompleted);
    Assert.Equal(NfcErrorCode.Busy, (await host.Service.StartSessionAsync(new())).Error!.Code);
    host.Api.Last.Activate();
    var result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
    Assert.True(result.IsSuccess);
    Assert.Equal(NfcBackend.IosNdefSession, result.Value.EffectiveOptions.Backend);
    Assert.True(result.Value.EffectiveOptions.SystemUiRequired);
    Assert.Equal(NfcSessionState.Active, result.Value.State);
    Assert.Equal(NfcBackend.IosNdefSession, host.Service.Capabilities.Discovery.ActiveBackend);
  }

  /// <summary>Rejects arbitrary first-tag selection, updates native instructions and restarts polling without publishing a tag.</summary>
  /// <returns>Completion of candidate-list and localized-message assertions.</returns>
  [Fact]
  public async Task MultipleTagsRequireTheUserToIsolateOneCandidate() {
    await using var host = new Host();
    var session = await host.StartAsync(new NfcScanOptions { Prompt = new(MultipleTags: "Use one test tag.") });
    var discoveries = new List<INfcTag>();
    session.TagDiscovered += (_, args) => discoveries.Add(args.Tag);
    host.Api.Last.Detect(new NativeTag(host.Api.Last), new NativeTag(host.Api.Last));
    await host.Service.WhenIdleAsync();
    Assert.Empty(discoveries);
    Assert.Equal("Use one test tag.", Assert.Single(host.Api.Last.Restarts));
    var tag = await host.DiscoverAsync(session);
    Assert.True(tag.IsValid);
    Assert.Equal(0, host.Api.Last.Invalidations);
  }

  /// <summary>Shows non-null portable prompt texts on the native sheet and the library defaults for the others, per text.</summary>
  /// <returns>Completion of native alert and effective prompt assertions.</returns>
  [Fact]
  public async Task PromptTextsTakePrecedenceOverLibraryDefaults() {
    await using var host = new Host();
    var options = new IosNfcScanOptions {
      Prompt = new(Scanning: "Prompt scan", Connected: "Prompt connected", Success: "Prompt success")
    };
    var session = await host.StartAsync(options);
    Assert.Equal("Prompt scan", Assert.Single(host.Api.CreatedAlertMessages));
    var prompt = session.EffectiveOptions.Prompt;
    Assert.Equal(new NfcScanPrompt("Prompt scan", NfcScanPrompt.DefaultMultipleTags, "Prompt connected",
      "Prompt success"), prompt);
    host.Api.Last.Detect(new NativeTag(host.Api.Last), new NativeTag(host.Api.Last));
    await host.Service.WhenIdleAsync();
    Assert.Equal(NfcScanPrompt.DefaultMultipleTags, Assert.Single(host.Api.Last.Restarts));
    await host.DiscoverAsync(session);
    Assert.Equal("Prompt connected", Assert.Single(host.Api.Last.AlertMessages));
  }

  /// <summary>Uses the library defaults when no prompt text is supplied.</summary>
  /// <returns>Completion of default assertions.</returns>
  [Fact]
  public async Task LibraryDefaultsApplyWithoutPromptTexts() {
    await using var defaults = new Host();
    var session = await defaults.StartAsync(new NfcScanOptions { Prompt = new() });
    Assert.Equal(NfcScanPrompt.DefaultScanning, Assert.Single(defaults.Api.CreatedAlertMessages));
    Assert.Equal(new NfcScanPrompt(NfcScanPrompt.DefaultScanning, NfcScanPrompt.DefaultMultipleTags,
      NfcScanPrompt.DefaultConnected), session.EffectiveOptions.Prompt);
    Assert.DoesNotContain(NfcScanPrompt.HostRenderedLimitation, session.EffectiveOptions.Limitations);
  }

  /// <summary>Rejects blank prompt texts instead of silently falling back to a different message.</summary>
  [Fact]
  public void BlankPromptTextsAreRejected() {
    var provider = new IosNfcProvider(new ReaderApi());
    Assert.Throws<ArgumentException>(() => provider.Prepare(
      new NfcScanOptions { Prompt = new(Scanning: " ") }, NfcOperationContext.Create()));
  }

  /// <summary>Updates the native sheet through the optional prompt session and rejects ended sessions.</summary>
  /// <returns>Completion of native update and ended-session assertions.</returns>
  [Fact]
  public async Task UpdatePromptChangesTheNativeSheetWhileActive() {
    await using var host = new Host();
    var session = await host.StartAsync();
    var prompt = Assert.IsType<INfcPromptSession>(session, exactMatch: false);
    var updates = new List<string>();
    prompt.PromptUpdated += (_, args) => updates.Add(args.Message);
    Assert.True((await prompt.UpdatePromptAsync("Writing, hold still")).IsSuccess);
    await host.Service.WhenIdleAsync();
    Assert.Equal("Writing, hold still", Assert.Single(host.Api.Last.AlertMessages));
    Assert.Equal("Writing, hold still", Assert.Single(updates));
    Assert.True((await session.StopAsync()).IsSuccess);
    Assert.Equal(NfcErrorCode.SessionEnded, (await prompt.UpdatePromptAsync("Late")).Error!.Code);
    Assert.Single(host.Api.Last.AlertMessages);
  }

  /// <summary>Keeps the native selection alive across status, live read, write and verification without extra discovery events.</summary>
  /// <returns>Completion of provenance, capacity-boundary, mutation and no-reconnect assertions.</returns>
  [Fact]
  public async Task NdefSelectionSurvivesDiscoveryAndSequentialNativeOperations() {
    await using var host = new Host();
    var session = await host.StartAsync();
    var native = new NativeTag(host.Api.Last);
    var tag = await host.DiscoverAsync(session, native);
    var snapshot = tag.Snapshot;
    var ndef = Assert.IsType<INfcNdefTag>(tag.GetProtocol<INfcNdefTag>(), exactMatch: false);
    Assert.Equal(NfcDataProvenance.NotInspected, snapshot.NdefData.Provenance);
    Assert.Equal(NfcDataProvenance.Live, (await ndef.QueryStatusAsync()).Value.Provenance);
    native.Message = Message("Live native data");
    var read = await ndef.ReadAsync();
    Assert.Same(native.Message, read.Value.Message);
    Assert.Equal(NfcDataProvenance.Live, read.Value.Provenance);
    var written = Message("At exact native capacity");
    native.Capacity = NfcNdefSerializer.GetSerializedLength(written);
    var result = await ndef.WriteAsync(written, new(true));
    Assert.True(result.IsSuccess);
    Assert.Equal(NfcMutationDisposition.Completed, result.Effects.Mutation);
    Assert.Equal(NfcVerificationState.Matched, result.Effects.Verification!.State);
    Assert.Same(snapshot, tag.Snapshot);
    Assert.Null(snapshot.NdefData.Message);
    Assert.Equal(1, native.Connects);
    Assert.Equal(1, native.Writes);
    Assert.Equal(0, host.Api.Last.Invalidations);
    Assert.True(tag.IsValid);
    Assert.Same(result, host.Observer.Results.Last());
    Assert.Equal(3, host.Observer.Results.Count(result => result.Context.TagId == tag.Id));
  }

  /// <summary>Rejects native read-only state and capacity overflow before admitting any mutation.</summary>
  /// <param name="readOnly">Whether the failure is native read-only state rather than insufficient capacity.</param>
  /// <returns>Completion of no-write and precise unattempted-effect assertions.</returns>
  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task NativeWritePreflightNeverClaimsAnAttemptForRejectedData(bool readOnly) {
    await using var host = new Host();
    var session = await host.StartAsync();
    var native = new NativeTag(host.Api.Last);
    var tag = await host.DiscoverAsync(session, native);
    var message = Message("Capacity test");
    native.Capacity = NfcNdefSerializer.GetSerializedLength(message) - 1;
    native.Writable = !readOnly;
    var result = await tag.GetProtocol<INfcNdefTag>()!.WriteAsync(message, new());
    Assert.Equal(readOnly ? NfcErrorCode.ReadOnly : NfcErrorCode.CapacityExceeded, result.Error!.Code);
    Assert.Equal(NfcMutationDisposition.NotAttempted, result.Effects.Mutation);
    Assert.Equal(0, native.Writes);
  }

  /// <summary>Preserves completed mutation when read-back fails or differs; no automatic write replay occurs.</summary>
  /// <param name="nativeReadError">Whether verification encounters native tag loss instead of a mismatching message.</param>
  /// <returns>Completion of independent mutation, verification and exactly-one-write assertions.</returns>
  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task VerificationCannotEraseACompletedWrite(bool nativeReadError) {
    await using var host = new Host();
    var session = await host.StartAsync();
    var native = new NativeTag(host.Api.Last) { StoreWrite = false };
    var tag = await host.DiscoverAsync(session, native);
    if (nativeReadError) native.ReadError = IosNfcErrors.Map("NFCError", 100);
    var result = await tag.GetProtocol<INfcNdefTag>()!.WriteAsync(Message("New"), new(true));
    Assert.False(result.IsSuccess);
    Assert.Equal(NfcMutationDisposition.Completed, result.Effects.Mutation);
    Assert.Equal(nativeReadError ? NfcVerificationState.Unavailable : NfcVerificationState.Mismatched,
      result.Effects.Verification!.State);
    Assert.NotNull(result.Effects.Verification.Error);
    Assert.Equal(1, native.Writes);
  }

  /// <summary>Waits for actual native invalidation before reporting successful stop or admitting another session.</summary>
  /// <returns>Completion of delayed-native-cleanup and stale-callback assertions.</returns>
  [Fact]
  public async Task StopRetainsOwnershipUntilDidInvalidateAndRejectsStaleCallbacks() {
    await using var host = new Host();
    var session = await host.StartAsync();
    var oldReader = host.Api.Last;
    var tag = await host.DiscoverAsync(session);
    oldReader.InvalidateImmediately = false;
    var stopped = session.StopAsync();
    await oldReader.InvalidationRequested.Task.WaitAsync(TimeSpan.FromSeconds(5));
    Assert.False(stopped.IsCompleted);
    Assert.False(tag.IsValid);
    Assert.Equal(NfcErrorCode.Busy, (await host.Service.StartSessionAsync(new())).Error!.Code);
    oldReader.End(200);
    Assert.True((await stopped).IsSuccess);
    var replacement = await host.StartAsync();
    oldReader.End(201);
    oldReader.Detect(new NativeTag(oldReader));
    await host.Service.WhenIdleAsync();
    Assert.Equal(NfcSessionState.Active, replacement.State);
    Assert.Same(replacement, host.Service.CurrentSession);
    Assert.Equal(2, host.Api.Readers.Count);
  }

  /// <summary>Reports user dismissal and native timeout as terminal, without an automatic sheet loop on lifecycle activation.</summary>
  /// <param name="nativeCode">The native user-cancel or session-timeout code.</param>
  /// <param name="expected">The corresponding portable category.</param>
  /// <returns>Completion of native-reason, handle-invalidation and no-restart assertions.</returns>
  [Theory]
  [InlineData(200, NfcErrorCode.Cancelled)]
  [InlineData(201, NfcErrorCode.Timeout)]
  [InlineData(2, NfcErrorCode.Configuration)]
  public async Task NativeTerminalConditionsInvalidateWithoutRestarting(long nativeCode, NfcErrorCode expected) {
    await using var host = new Host();
    var session = await host.StartAsync();
    var tag = await host.DiscoverAsync(session);
    NfcError? error = null;
    session.Invalidated += (_, args) => error = args.Error;
    host.Api.Last.End(nativeCode);
    await host.Service.WhenIdleAsync();
    Assert.Equal(expected, error!.Code);
    Assert.Equal(nativeCode.ToString(), error.NativeCode);
    Assert.Equal(NfcSessionState.Invalidated, session.State);
    Assert.False(tag.IsValid);
    host.Lifecycle.RefreshCapabilities();
    await host.Service.WhenIdleAsync();
    Assert.Single(host.Api.Readers);
  }

  /// <summary>Cancellation/deadlines end the whole sheet, preserve uncertain
  ///   write effects and hold the gate until native release.</summary>
  /// <param name="deadline">Whether an explicit operation deadline, rather than a caller token, requests interruption.</param>
  /// <returns>Completion of interruption, ownership, native consequence and single-write assertions.</returns>
  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task InterruptedNativeWriteInvalidatesTheSessionWithUnknownEffects(bool deadline) {
    await using var host = new Host();
    var session = await host.StartAsync(new IosNfcScanOptions {
      OperationTimeout = deadline ? TimeSpan.FromMilliseconds(250) : null
    });
    var native = new NativeTag(host.Api.Last) { BlockWrite = true };
    var tag = await host.DiscoverAsync(session, native);
    host.Api.Last.InvalidateImmediately = false;
    using var cancellation = new CancellationTokenSource();
    var write = tag.GetProtocol<INfcNdefTag>()!.WriteAsync(Message("Pending"), new(), cancellation.Token);
    await native.WriteEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
    if (!deadline) await cancellation.CancelAsync();
    await host.Api.Last.InvalidationRequested.Task.WaitAsync(TimeSpan.FromSeconds(5));
    Assert.Equal(NfcErrorCode.Busy, (await host.Service.StartSessionAsync(new())).Error!.Code);
    host.Api.Last.End(200);
    var result = await write.WaitAsync(TimeSpan.FromSeconds(5));
    await host.Service.WhenIdleAsync();
    Assert.Equal(deadline ? NfcErrorCode.Timeout : NfcErrorCode.Cancelled, result.Error!.Code);
    Assert.Equal(NfcMutationDisposition.OutcomeUnknown, result.Effects.Mutation);
    Assert.False(tag.IsValid);
    Assert.Equal(NfcSessionState.Invalidated, session.State);
    Assert.Equal(1, native.Writes);
    Assert.Equal(1, host.Api.Last.Invalidations);
  }

  /// <summary>
  ///   Exposes the lock view for every supported NDEF tag (so a read-only tag can report alreadyReadOnly, as on Android)
  ///   while the tag-level capability stays unusable for a read-only tag.
  /// </summary>
  /// <param name="writable">Whether native discovery status reports a writable tag.</param>
  /// <returns>Completion of view, availability and no-native-call assertions.</returns>
  [Theory]
  [InlineData(true)]
  [InlineData(false)]
  public async Task ReadOnlyViewIsExposedForEverySupportedNdefTag(bool writable) {
    await using var host = new Host();
    var session = await host.StartAsync();
    var native = new NativeTag(host.Api.Last) { Writable = writable };
    var tag = await host.DiscoverAsync(session, native);
    var capability = tag.Capabilities.Features.Single(item => item.Feature == NfcFeature.NdefMakeReadOnly);
    Assert.True(tag.GetProtocol<INfcNdefReadOnlyTag>() is not null);
    Assert.Equal(NfcImplementationSupport.Native, capability.Support);
    Assert.Equal(NfcCancellationSupport.SessionInvalidation, capability.Cancellation);
    Assert.Equal(writable ? NfcAvailability.Ready : NfcAvailability.TagUnsupported, capability.Availability);
    Assert.Equal(writable ? "ios.tag.nativeCompletion" : "ndef.readOnly.alreadyReadOnly", capability.ReasonCode);
    Assert.Equal(0, native.Locks);
    Assert.DoesNotContain(tag.Capabilities.Diagnostics, item => item.Code == "protocol.experimental"
      && item.Feature == NfcFeature.NdefMakeReadOnly);
  }

  /// <summary>Sends exactly one native lock, keeps the selection and replaces the cached writable status.</summary>
  /// <returns>Completion of completed-effect, single-call, cache and capability assertions.</returns>
  [Fact]
  public async Task SuccessfulLockCompletesOnceAndUpdatesTheCachedNdefStatus() {
    await using var host = new Host();
    var session = await host.StartAsync();
    var native = new NativeTag(host.Api.Last);
    var tag = await host.DiscoverAsync(session, native);
    var before = tag.Snapshot;
    Assert.True(before.NdefStatus.IsWritable);
    var result = await tag.GetProtocol<INfcNdefReadOnlyTag>()!.MakeReadOnlyAsync();
    Assert.True(result.IsSuccess);
    Assert.Equal(NfcMutationDisposition.Completed, result.Effects.Mutation);
    Assert.Equal(1, native.Locks);
    Assert.Equal(1, native.Connects);
    Assert.Equal(0, host.Api.Last.Invalidations);
    Assert.True(tag.IsValid);
    Assert.True(before.NdefStatus.IsWritable);
    Assert.False(tag.Snapshot.NdefStatus.IsWritable);
    Assert.Equal(NfcDataProvenance.Cached, tag.Snapshot.NdefStatus.Provenance);
    Assert.Equal(before.NdefStatus.Support, tag.Snapshot.NdefStatus.Support);
    Assert.Equal(before.NdefStatus.CapacityBytes, tag.Snapshot.NdefStatus.CapacityBytes);
    var second = await tag.GetProtocol<INfcNdefReadOnlyTag>()!.MakeReadOnlyAsync();
    Assert.Equal((NfcErrorCode.ReadOnly, "ndef.readOnly.alreadyReadOnly", NfcMutationDisposition.NotAttempted),
      (second.Error!.Code, second.Error.ReasonCode, second.Effects.Mutation));
    Assert.Equal(1, native.Locks);
    var features = tag.Capabilities.Features;
    Assert.Equal(NfcAvailability.TagUnsupported, features.Single(item => item.Feature == NfcFeature.NdefMakeReadOnly).Availability);
    Assert.Equal(NfcAvailability.TagUnsupported, features.Single(item => item.Feature == NfcFeature.NdefWrite).Availability);
    var write = await tag.GetProtocol<INfcNdefTag>()!.WriteAsync(Message("Rejected"), new());
    Assert.Equal(NfcErrorCode.ReadOnly, write.Error!.Code);
    Assert.Equal(0, native.Writes);
    Assert.Contains(host.Observer.Results, item => ReferenceEquals(item, result));
  }

  /// <summary>Rejects an already read-only or unreadable tag before transmitting any lock.</summary>
  /// <param name="alreadyReadOnly">Whether live status shows read-only rather than failing.</param>
  /// <returns>Completion of no-lock and unattempted-effect assertions.</returns>
  [Theory]
  [InlineData(true)]
  [InlineData(false)]
  public async Task LockPreflightFailuresNeverClaimAnAttempt(bool alreadyReadOnly) {
    await using var host = new Host();
    var session = await host.StartAsync();
    var native = new NativeTag(host.Api.Last);
    var tag = await host.DiscoverAsync(session, native);
    var view = tag.GetProtocol<INfcNdefReadOnlyTag>()!;
    if (alreadyReadOnly) native.Writable = false;
    else native.StatusError = IosNfcErrors.Map("NFCError", 100);
    var result = await view.MakeReadOnlyAsync();
    Assert.False(result.IsSuccess);
    Assert.Equal(alreadyReadOnly ? NfcErrorCode.ReadOnly : NfcErrorCode.TagLost, result.Error!.Code);
    if (alreadyReadOnly) Assert.Equal("ndef.readOnly.alreadyReadOnly", result.Error.ReasonCode);
    Assert.Equal(NfcMutationDisposition.NotAttempted, result.Effects.Mutation);
    Assert.Equal(0, native.Locks);
    Assert.True(tag.Snapshot.NdefStatus.IsWritable);
  }

  /// <summary>
  ///   Exposes the lock view on a tag discovered read-only, so a second lock reports
  ///   alreadyReadOnly from live status instead of hiding the operation, and transmits no native lock.
  /// </summary>
  /// <returns>Completion of exposed-view, read-only result and no-lock assertions.</returns>
  [Fact]
  public async Task LockOnTagDiscoveredReadOnlyReportsAlreadyReadOnly() {
    await using var host = new Host();
    var session = await host.StartAsync();
    var native = new NativeTag(host.Api.Last) { Writable = false };
    var tag = await host.DiscoverAsync(session, native);
    Assert.False(tag.Snapshot.NdefStatus.IsWritable);
    var capability = tag.Capabilities.Features.Single(item => item.Feature == NfcFeature.NdefMakeReadOnly);
    Assert.Equal((NfcAvailability.TagUnsupported, "ndef.readOnly.alreadyReadOnly"),
      (capability.Availability, capability.ReasonCode));
    var view = Assert.IsType<INfcNdefReadOnlyTag>(tag.GetProtocol<INfcNdefReadOnlyTag>(), exactMatch: false);
    var result = await view.MakeReadOnlyAsync();
    Assert.Equal((NfcErrorCode.ReadOnly, "ndef.readOnly.alreadyReadOnly", NfcMutationDisposition.NotAttempted),
      (result.Error!.Code, result.Error.ReasonCode, result.Effects.Mutation));
    Assert.Equal(0, native.Locks);
  }

  /// <summary>
  ///   Reports and enforces one Type 2 capacity that Core NFC can write: the native value minus the
  ///   Terminator TLV byte, consistently in discovery, Query status, capabilities and write preflight.
  /// </summary>
  /// <param name="extraByte">Zero writes exactly the effective capacity; one exceeds it by one byte.</param>
  /// <returns>Completion of capacity, effect and no-write assertions.</returns>
  [Theory]
  [InlineData(0)]
  [InlineData(1)]
  public async Task Type2CapacityReservesTheTerminatorByte(int extraByte) {
    await using var host = new Host();
    var message = Message("Exact Type 2 capacity");
    var effective = NfcNdefSerializer.GetSerializedLength(message) - extraByte;
    var (tag, _, native) = await DiscoverUltralightAsync(host, reader => new(reader) {
      SupportsMifareUltralight = true,
      Capacity = effective + 1
    });
    Assert.Equal(effective, tag.Snapshot.NdefStatus.CapacityBytes);
    var ndef = tag.GetProtocol<INfcNdefTag>()!;
    Assert.Equal(effective, (await ndef.QueryStatusAsync()).Value.CapacityBytes);
    Assert.Contains(tag.Capabilities.Diagnostics, item => item.Code == "ios.ndef.capacity.terminatorReserved"
      && item.Kind == NfcCapabilityDiagnosticKind.Limitation && item.Feature == NfcFeature.NdefWrite);
    var result = await ndef.WriteAsync(message, new(true));
    if (extraByte == 0) {
      Assert.True(result.IsSuccess);
      Assert.Equal(NfcMutationDisposition.Completed, result.Effects.Mutation);
      Assert.Equal(NfcVerificationState.Matched, result.Effects.Verification!.State);
      Assert.Equal(1, native.Writes);
    }
    else {
      Assert.Equal((NfcErrorCode.CapacityExceeded, "ndef.write.capacity", NfcMutationDisposition.NotAttempted),
        (result.Error!.Code, result.Error.ReasonCode, result.Effects.Mutation));
      Assert.Equal(0, native.Writes);
    }
  }

  /// <summary>Keeps the native capacity for tag families without Type 2 Terminator evidence.</summary>
  /// <returns>Completion of unchanged-capacity and no-diagnostic assertions.</returns>
  [Fact]
  public async Task NonType2CapacityIsUnchanged() {
    await using var host = new Host();
    var session = await host.StartAsync();
    var native = new NativeTag(host.Api.Last) { Capacity = 142 };
    var tag = await host.DiscoverAsync(session, native);
    Assert.Equal(142, tag.Snapshot.NdefStatus.CapacityBytes);
    Assert.Equal(142, (await tag.GetProtocol<INfcNdefTag>()!.QueryStatusAsync()).Value.CapacityBytes);
    Assert.DoesNotContain(tag.Capabilities.Diagnostics, item => item.Code == "ios.ndef.capacity.terminatorReserved");
  }

  /// <summary>Keeps an irreversible lock uncertain after a native error following transmission, without retry or cache change.</summary>
  /// <returns>Completion of uncertain-effect, single-call and unchanged-cache assertions.</returns>
  [Fact]
  public async Task NativeLockErrorAfterTransmissionIsUncertainAndNeverRetried() {
    await using var host = new Host();
    var session = await host.StartAsync();
    var native = new NativeTag(host.Api.Last) { LockError = IosNfcErrors.Map("NFCError", 100) };
    var tag = await host.DiscoverAsync(session, native);
    var result = await tag.GetProtocol<INfcNdefReadOnlyTag>()!.MakeReadOnlyAsync();
    Assert.False(result.IsSuccess);
    Assert.Equal(NfcMutationDisposition.OutcomeUnknown, result.Effects.Mutation);
    Assert.Equal(1, native.Locks);
    Assert.True(tag.Snapshot.NdefStatus.IsWritable);
    Assert.NotNull(tag.GetProtocol<INfcNdefReadOnlyTag>());
  }

  /// <summary>Cancellation or a deadline ends the whole sheet and leaves the transmitted lock uncertain.</summary>
  /// <param name="deadline">Whether an explicit operation deadline, rather than a caller token, requests interruption.</param>
  /// <returns>Completion of interruption, uncertain-effect and invalidation assertions.</returns>
  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task InterruptedNativeLockInvalidatesTheSessionWithUnknownEffects(bool deadline) {
    await using var host = new Host();
    var session = await host.StartAsync(new IosNfcScanOptions {
      OperationTimeout = deadline ? TimeSpan.FromMilliseconds(250) : null
    });
    var native = new NativeTag(host.Api.Last) { BlockLock = true };
    var tag = await host.DiscoverAsync(session, native);
    host.Api.Last.InvalidateImmediately = false;
    using var cancellation = new CancellationTokenSource();
    var lockTask = tag.GetProtocol<INfcNdefReadOnlyTag>()!.MakeReadOnlyAsync(cancellation.Token);
    await native.LockEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
    if (!deadline) await cancellation.CancelAsync();
    await host.Api.Last.InvalidationRequested.Task.WaitAsync(TimeSpan.FromSeconds(5));
    host.Api.Last.End(200);
    var result = await lockTask.WaitAsync(TimeSpan.FromSeconds(5));
    await host.Service.WhenIdleAsync();
    Assert.Equal(deadline ? NfcErrorCode.Timeout : NfcErrorCode.Cancelled, result.Error!.Code);
    Assert.Equal(NfcMutationDisposition.OutcomeUnknown, result.Effects.Mutation);
    Assert.False(tag.IsValid);
    Assert.Equal(1, native.Locks);
    Assert.True(tag.Snapshot.NdefStatus.IsWritable);
  }

  /// <summary>Cancelled pending startup ends native presentation and rejects a delayed readiness callback.</summary>
  /// <returns>Completion of typed startup cancellation, actual release and stale-activation assertions.</returns>
  [Fact]
  public async Task CancellingStartupDoesNotLeaveAStartingSheetOrReviveItLater() {
    await using var host = new Host();
    host.Api.ActivateOnBegin = false;
    using var cancellation = new CancellationTokenSource();
    var pending = host.Service.StartSessionAsync(new(), cancellation.Token);
    await host.Service.WhenIdleAsync();
    var reader = host.Api.Last;
    await cancellation.CancelAsync();
    var result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
    Assert.Equal(NfcErrorCode.Cancelled, result.Error!.Code);
    reader.Activate();
    await host.Service.WhenIdleAsync();
    Assert.Null(host.Service.CurrentSession);
    Assert.Equal(1, reader.Invalidations);
    Assert.Single(host.Api.Readers);
  }

  /// <summary>Discloses unsupported transactional native reconfiguration without stopping the existing sheet or changing handles.</summary>
  /// <returns>Completion of old-policy, active-state and valid-handle assertions.</returns>
  [Fact]
  public async Task ReconfigurationRequiresExplicitStopAndAnotherUserInitiatedStart() {
    await using var host = new Host();
    var session = await host.StartAsync();
    var tag = await host.DiscoverAsync(session);
    var options = session.EffectiveOptions;
    var result = await session.ReconfigureAsync(new NfcScanOptions { Mode = NfcDiscoveryMode.Tag });
    Assert.Equal(NfcErrorCode.Unsupported, result.Error!.Code);
    Assert.Equal("ios.reconfigure.stopAndStartRequired", result.Error.ReasonCode);
    Assert.Same(options, session.EffectiveOptions);
    Assert.True(tag.IsValid);
    Assert.Equal(NfcSessionState.Active, session.State);
    Assert.Equal(0, host.Api.Last.Invalidations);
  }

  /// <summary>Reports independent native NDEF availability without requiring AIDs or inventing tag-session/APDU access.</summary>
  [Fact]
  public void NdefAvailabilityDoesNotRequireIso7816ConfigurationOrTagReaderAvailability() {
    var api = new ReaderApi { TagReadingAvailable = false };
    api.Configuration = api.Configuration with { ApplicationIdentifiers = [] };
    var provider = new IosNfcProvider(api);
    Assert.True(provider.Prepare(new(), NfcOperationContext.Create()).IsSuccess);
    var capabilities = provider.Capabilities;
    Assert.Equal(NfcAvailability.SessionRequired,
      capabilities.Features.Single(feature => feature.Feature == NfcFeature.NdefWrite).Availability);
    Assert.NotEqual(NfcAvailability.Ready,
      capabilities.Features.Single(feature => feature.Feature == NfcFeature.Iso7816).Availability);
    Assert.Equal(NfcImplementationSupport.UnsupportedByPlatform,
      capabilities.Features.Single(feature => feature.Feature == NfcFeature.AndroidReaderMode).Support);
  }

  /// <summary>A missing native invalidation callback is a resource failure,
  ///   never a successful stop followed by conflicting acquisition.</summary>
  /// <returns>Completion of bounded cleanup failure, quarantine and eventual native release assertions.</returns>
  [Fact]
  public async Task MissingInvalidationCallbackCannotBecomeSuccessfulCleanup() {
    var host = new Host();
    try {
      var session = await host.StartAsync();
      var reader = host.Api.Last;
      reader.InvalidateImmediately = false;
      var stopped = await session.StopAsync().WaitAsync(TimeSpan.FromSeconds(10));
      Assert.Equal(NfcErrorCode.ResourceFailure, stopped.Error!.Code);
      Assert.Equal("ios.session.invalidationCallback.pending", stopped.Effects.CleanupError!.ReasonCode);
      Assert.Equal(NfcErrorCode.ResourceFailure, (await host.Service.StartSessionAsync(new())).Error!.Code);
      reader.End(200);
      await host.Service.WhenIdleAsync();
      Assert.Single(host.Api.Readers);
    }
    finally {
      // The intentionally unconfirmed release remains quarantined even after a late native callback.
      var error = await Assert.ThrowsAsync<IOException>(() => host.DisposeAsync().AsTask());
      Assert.Contains("ios.session.invalidationCallback.pending", error.Message);
    }
  }

  /// <summary>Preserves native APDU statuses, selection and exclusive access without Android raw/native views.</summary>
  /// <returns>Completion of APDU replay, configured-AID and retained-connection cleanup assertions.</returns>
  [Fact]
  public async Task Iso7816RetainsSelectionAndStatusesWithoutReplay() {
    await using var host = new Host();
    var session = await host.StartAsync(new NfcScanOptions { Mode = NfcDiscoveryMode.Tag });
    var native = new NativeTag(host.Api.Last) { SupportsIso7816 = true };
    var tag = await host.DiscoverAsync(session, native);
    var iso = Assert.IsType<INfcIso7816Tag>(tag.GetProtocol<INfcIso7816Tag>(), exactMatch: false);
    var capabilities = (await iso.QueryCapabilitiesAsync()).Value;
    Assert.Null(capabilities.MaxCommandBytes);
    Assert.Null(capabilities.ExtendedLengthApduSupported);
    var command = new NfcApduCommand(0, 0xCA, 0, 0, [], 256, false);
    native.Response = new([1, 2], 0x61, 0x10);
    var first = await iso.SendAsync(command);
    Assert.Equal(0x61, first.Value.Sw1);
    Assert.Equal(new byte[] { 1, 2 }, first.Value.Data);
    await using var connection = (await iso.OpenConnectionAsync()).Value;
    native.Response = new([], 0x6C, 0x20);
    Assert.Equal(0x6C, (await connection.SendAsync(command)).Value.Sw1);
    Assert.Equal(2, native.Commands.Count);
    Assert.Equal(NfcErrorCode.Busy, (await tag.GetProtocol<INfcNdefTag>()!.ReadAsync()).Error!.Code);
    var forbidden = await connection.SendAsync(new(0, 0xA4, 4, 0, [1, 2, 3, 4, 5]));
    Assert.Equal("ios.iso7816.selectAid.notConfigured", forbidden.Error!.ReasonCode);
    Assert.Equal(NfcMutationDisposition.NotAttempted, forbidden.Effects.Mutation);
    Assert.Equal(2, native.Commands.Count);
    Assert.Null(tag.GetProtocol<AndroidExtensions.IAndroidNdefFormatableTag>());
    Assert.Null(tag.GetProtocol<INfcMifareUltralightTag>());
    await connection.DisposeAsync();
    await host.Service.WhenIdleAsync();
    Assert.False(connection.IsValid);
    Assert.False(tag.IsValid);
    Assert.Equal(1, host.Api.Last.Invalidations);
  }

  /// <summary>Exposes the ISO 15693 view and Ready capability only for a native ISO 15693 candidate, without native I/O.</summary>
  /// <param name="family">The native candidate family reported by Core NFC.</param>
  /// <returns>Completion of view selection, capability and no-native-call assertions.</returns>
  [Theory]
  [InlineData("iso15693")]
  [InlineData("iso7816")]
  [InlineData("ndefOnly")]
  public async Task Iso15693ViewRequiresANativeIso15693TagWithoutIo(string family) {
    await using var host = new Host();
    var session = await host.StartAsync(new NfcScanOptions { Mode = NfcDiscoveryMode.Tag });
    var native = new NativeTag(host.Api.Last) {
      SupportsIso15693 = family == "iso15693",
      SupportsIso7816 = family == "iso7816"
    };
    var tag = await host.DiscoverAsync(session, native);
    var calls = native.NativeCalls;
    var view = tag.GetProtocol<INfcIso15693Tag>();
    var capability = tag.Capabilities.Features.Single(item => item.Feature == NfcFeature.Iso15693);
    Assert.Equal(family == "iso15693", view is not null);
    Assert.Equal(calls, native.NativeCalls);
    Assert.Empty(native.Iso15693Commands);
    Assert.Equal(NfcImplementationSupport.Native, capability.Support);
    Assert.Equal(NfcCancellationSupport.SessionInvalidation, capability.Cancellation);
    Assert.Equal(family == "iso15693" ? NfcAvailability.Ready : NfcAvailability.TagUnsupported, capability.Availability);
    Assert.Equal(family == "iso15693" ? "protocol.experimental" : "ios.tag.protocol.absent", capability.ReasonCode);
    Assert.Contains(tag.Capabilities.Diagnostics, item => item.Code == "protocol.experimental"
      && item.Feature == NfcFeature.Iso15693 && item.Kind == NfcCapabilityDiagnosticKind.RequiresValidation);
    var provider = new IosNfcProvider(new ReaderApi()).Capabilities.Features.Single(item => item.Feature == NfcFeature.Iso15693);
    Assert.Equal(NfcImplementationSupport.Native, provider.Support);
    Assert.Equal(NfcCancellationSupport.SessionInvalidation, provider.Cancellation);
  }

  /// <summary>Maps portable data-rate flags to native addressed requests and preserves the native high-level response.</summary>
  /// <returns>Completion of command, flag, parameter, response, capability and effect assertions.</returns>
  [Fact]
  public async Task Iso15693MapsCommandsAndFlagsToAddressedNativeRequests() {
    await using var host = new Host();
    var session = await host.StartAsync(new NfcScanOptions { Mode = NfcDiscoveryMode.Tag });
    var native = new NativeTag(host.Api.Last) { SupportsIso15693 = true, Iso15693ManufacturerCode = 0x04 };
    var tag = await host.DiscoverAsync(session, native);
    var iso = Assert.IsType<INfcIso15693Tag>(tag.GetProtocol<INfcIso15693Tag>(), exactMatch: false);
    var capabilities = (await iso.QueryCapabilitiesAsync()).Value;
    Assert.Equal(NfcImplementationSupport.Native, capabilities.Support);
    Assert.Equal(ExpectedIso15693Commands, capabilities.Commands.ToArray());
    Assert.Null(capabilities.MaxCommandBytes);
    Assert.Null(capabilities.ExtendedLengthApduSupported);
    Assert.True(capabilities.IsExperimental);
    Assert.Contains("protocol.experimental", capabilities.Limitations);
    Assert.Empty(native.Iso15693Commands);
    var read = await iso.ReadSingleBlockAsync(0xFE);
    Assert.True(read.IsSuccess);
    Assert.Equal(0, read.Value.Flags);
    Assert.Null(read.Value.ErrorCode);
    Assert.Equal(new byte[] { 0x11, 0x22, 0x33, 0x44 }, read.Value.Data.ToArray());
    Assert.Equal(NfcMutationDisposition.NotAttempted, read.Effects.Mutation);
    native.Iso15693Response = IosIso15693.Success([]);
    var write = await iso.WriteSingleBlockAsync(2, new byte[] { 0xFF, 0, 0x80, 1 }, NfcIso15693RequestOptions.None);
    Assert.True(write.IsSuccess);
    Assert.Equal(NfcMutationDisposition.Completed, write.Effects.Mutation);
    native.Iso15693Response = IosIso15693.Success([9, 8]);
    var custom = await iso.CustomCommandAsync(0xA5, 0x04, new byte[] { 7 }, false);
    Assert.Equal(new byte[] { 9, 8 }, custom.Value.Data.ToArray());
    Assert.Equal(NfcMutationDisposition.NotAttempted, custom.Effects.Mutation);
    var mutating = await iso.CustomCommandAsync(0xDF, 0x04, ReadOnlyMemory<byte>.Empty, true);
    Assert.Equal(NfcMutationDisposition.Completed, mutating.Effects.Mutation);
    Assert.Collection(native.Iso15693Commands,
      item => Assert.Equal((0x20, 0x22, "FE"), (item.Command, item.Flags, Convert.ToHexString(item.Parameters))),
      item => Assert.Equal((0x21, 0x20, "02FF008001"), (item.Command, item.Flags, Convert.ToHexString(item.Parameters))),
      item => Assert.Equal((0xA5, 0x22, "07"), (item.Command, item.Flags, Convert.ToHexString(item.Parameters))),
      item => Assert.Equal((0xDF, 0x22, ""), (item.Command, item.Flags, Convert.ToHexString(item.Parameters))));
    Assert.Equal(1, native.Connects);
    Assert.True(tag.IsValid);
    Assert.Contains(host.Observer.Results, item => ReferenceEquals(item, write));
  }

  /// <summary>Adds addressed mode to every request and rejects unsupported portable flag bits before native access.</summary>
  /// <param name="flags">The portable request flags.</param>
  /// <param name="expected">The native NFCISO15693RequestFlag value, or -1 for rejection.</param>
  [Theory]
  [InlineData(NfcIso15693RequestOptions.None, 0x20)]
  [InlineData(NfcIso15693RequestOptions.HighDataRate, 0x22)]
  [InlineData((NfcIso15693RequestOptions)0x01, -1)]
  [InlineData((NfcIso15693RequestOptions)0x40, -1)]
  [InlineData((NfcIso15693RequestOptions)0x22, -1)]
  public void Iso15693RequestFlagsMapToNativeAddressedFlags(NfcIso15693RequestOptions flags, int expected) {
    if (expected < 0) Assert.Throws<ArgumentOutOfRangeException>(() => IosIso15693.RequestFlags(flags));
    else Assert.Equal(expected, IosIso15693.RequestFlags(flags));
  }

  /// <summary>Converts native NFCISO15693TagResponseErrorKey values to protocol data and rejects impossible codes.</summary>
  /// <param name="code">The native tag error value, or null for an ordinary native failure.</param>
  /// <param name="valid">Whether the value is a one-byte ISO 15693 error code.</param>
  [Theory]
  [InlineData(null, true)]
  [InlineData(0x0FL, true)]
  [InlineData(0xA2L, true)]
  [InlineData(256L, false)]
  [InlineData(-1L, false)]
  public void Iso15693NativeTagErrorsBecomeResponseFlags(long? code, bool valid) {
    if (!valid) {
      var error = Assert.Throws<NfcConnectionException>(() => IosIso15693.Rejection(code)).Error;
      Assert.Equal((NfcErrorCode.InvalidData, "iso15693.response.invalid"), (error.Code, error.ReasonCode));
      return;
    }
    var response = IosIso15693.Rejection(code);
    if (code is null) Assert.Null(response);
    else Assert.Equal((1, (byte?)code, 0), (response!.Flags, response.ErrorCode, response.Data.Length));
  }

  /// <summary>Validates error-state consistency and standard block shapes while leaving custom data uninterpreted.</summary>
  /// <param name="flags">The response flags.</param>
  /// <param name="errorCode">The tag error code, or -1 for none.</param>
  /// <param name="length">The response data length.</param>
  /// <param name="command">The submitted command.</param>
  /// <param name="valid">Whether the response is accepted.</param>
  [Theory]
  [InlineData(0, -1, 4, 0x20, true)]
  [InlineData(0, -1, 32, 0x20, true)]
  [InlineData(0, -1, 0, 0x20, false)]
  [InlineData(0, -1, 33, 0x20, false)]
  [InlineData(0, -1, 0, 0x21, true)]
  [InlineData(0, -1, 1, 0x21, false)]
  [InlineData(1, 0x0F, 0, 0x20, true)]
  [InlineData(1, 0x12, 0, 0x21, true)]
  [InlineData(1, -1, 0, 0x20, false)]
  [InlineData(0, 0x0F, 0, 0x21, false)]
  [InlineData(0, -1, 0, 0xA0, true)]
  [InlineData(0, -1, 40, 0xA0, true)]
  public void Iso15693ResponsesAreValidatedPerCommand(byte flags, int errorCode, int length, byte command, bool valid) {
    var response = new NfcIso15693Response(flags, errorCode < 0 ? null : (byte)errorCode, [.. new byte[length]]);
    if (valid) Assert.Same(response, IosIso15693.Validate(response, command));
    else Assert.Equal("iso15693.response.invalid",
      Assert.Throws<NfcConnectionException>(() => IosIso15693.Validate(response, command)).Error.ReasonCode);
  }

  /// <summary>Returns a tag rejection as successful protocol data and never claims a completed write.</summary>
  /// <returns>Completion of rejection, flag, error-code and conservative effect assertions.</returns>
  [Fact]
  public async Task Iso15693TagRejectionIsDataNotTransportFailure() {
    await using var host = new Host();
    var session = await host.StartAsync(new NfcScanOptions { Mode = NfcDiscoveryMode.Tag });
    var native = new NativeTag(host.Api.Last) { SupportsIso15693 = true, Iso15693Response = IosIso15693.Rejection(0x10) };
    var tag = await host.DiscoverAsync(session, native);
    var iso = tag.GetProtocol<INfcIso15693Tag>()!;
    var read = await iso.ReadSingleBlockAsync(9);
    Assert.True(read.IsSuccess);
    Assert.Equal((1, (byte?)0x10), (read.Value.Flags, read.Value.ErrorCode));
    Assert.Empty(read.Value.Data);
    Assert.Equal(NfcMutationDisposition.NotAttempted, read.Effects.Mutation);
    native.Iso15693Response = IosIso15693.Rejection(0x12);
    var write = await iso.WriteSingleBlockAsync(9, new byte[] { 1, 2, 3, 4 });
    Assert.True(write.IsSuccess);
    Assert.Equal((byte?)0x12, write.Value.ErrorCode);
    Assert.Equal(NfcMutationDisposition.OutcomeUnknown, write.Effects.Mutation);
    Assert.Equal(2, native.Iso15693Commands.Count);
    Assert.True(tag.IsValid);
  }

  /// <summary>Validates arguments synchronously and the custom-command manufacturer before any native transmission.</summary>
  /// <param name="nativeManufacturer">The native IC manufacturer code, or -1 when Core NFC reports none.</param>
  /// <returns>Completion of argument, mismatch and unattempted-effect assertions.</returns>
  [Theory]
  [InlineData(0x07)]
  [InlineData(-1)]
  public async Task Iso15693CustomCommandVerifiesManufacturerBeforeSending(int nativeManufacturer) {
    await using var host = new Host();
    var session = await host.StartAsync(new NfcScanOptions { Mode = NfcDiscoveryMode.Tag });
    var native = new NativeTag(host.Api.Last) {
      SupportsIso15693 = true,
      Iso15693ManufacturerCode = nativeManufacturer < 0 ? null : (byte)nativeManufacturer
    };
    var tag = await host.DiscoverAsync(session, native);
    var iso = tag.GetProtocol<INfcIso15693Tag>()!;
    var calls = native.NativeCalls;
    await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => iso.CustomCommandAsync(0x9F, 0x04, ReadOnlyMemory<byte>.Empty, false));
    await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => iso.CustomCommandAsync(0xE0, 0x04, ReadOnlyMemory<byte>.Empty, false));
    await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => iso.CustomCommandAsync(0xA0, 0, ReadOnlyMemory<byte>.Empty, false));
    await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => iso.ReadSingleBlockAsync(0, (NfcIso15693RequestOptions)0x40));
    await Assert.ThrowsAsync<ArgumentException>(() => iso.WriteSingleBlockAsync(0, ReadOnlyMemory<byte>.Empty));
    await Assert.ThrowsAsync<ArgumentException>(() => iso.WriteSingleBlockAsync(0, new byte[33]));
    Assert.Equal(calls, native.NativeCalls);
    var mismatch = await iso.CustomCommandAsync(0xA0, 0x04, new byte[] { 1 }, true);
    Assert.Equal((NfcErrorCode.Unsupported, "iso15693.manufacturer.mismatch"), (mismatch.Error!.Code, mismatch.Error.ReasonCode));
    Assert.Equal(NfcMutationDisposition.NotAttempted, mismatch.Effects.Mutation);
    Assert.Empty(native.Iso15693Commands);
  }

  /// <summary>Keeps a transmitted write uncertain after a native transport
  ///   failure or malformed completion, and a failed read unattempted.</summary>
  /// <param name="operation">The single operation attempted in this native session.</param>
  /// <returns>Completion of typed failure, single-transmission and effect assertions.</returns>
  [Theory]
  [InlineData("read")]
  [InlineData("write")]
  [InlineData("missing")]
  public async Task Iso15693NativeErrorAfterTransmissionKeepsWriteUncertain(string operation) {
    await using var host = new Host();
    var session = await host.StartAsync(new NfcScanOptions { Mode = NfcDiscoveryMode.Tag });
    var native = new NativeTag(host.Api.Last) { SupportsIso15693 = true };
    if (operation == "missing") native.Iso15693Response = null;
    else native.Iso15693Error = IosNfcErrors.Map("NFCError", 102);
    var tag = await host.DiscoverAsync(session, native);
    var iso = tag.GetProtocol<INfcIso15693Tag>()!;
    var result = operation switch {
      "read" => await iso.ReadSingleBlockAsync(0),
      "write" => await iso.WriteSingleBlockAsync(0, new byte[] { 1 }),
      _ => await iso.CustomCommandAsync(0xA0, 0x04, ReadOnlyMemory<byte>.Empty, true)
    };
    Assert.False(result.IsSuccess);
    if (operation == "missing")
      Assert.Equal((NfcErrorCode.InvalidData, "iso15693.response.invalid"), (result.Error!.Code, result.Error.ReasonCode));
    else Assert.Equal((NfcErrorCode.IoFailure, "NFCError", "102"),
      (result.Error!.Code, result.Error.NativeDomain, result.Error.NativeCode));
    Assert.Equal(operation == "read" ? NfcMutationDisposition.NotAttempted : NfcMutationDisposition.OutcomeUnknown,
      result.Effects.Mutation);
    Assert.Single(native.Iso15693Commands);
  }

  /// <summary>Cancellation or a deadline ends the whole sheet and leaves a transmitted ISO 15693 write uncertain.</summary>
  /// <param name="deadline">Whether IosNfcScanOptions.OperationTimeout, rather than a caller token, requests interruption.</param>
  /// <returns>Completion of interruption, uncertain-effect and invalidation assertions.</returns>
  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task InterruptedIso15693WriteInvalidatesTheSessionWithUnknownEffects(bool deadline) {
    await using var host = new Host();
    var session = await host.StartAsync(new IosNfcScanOptions {
      Mode = NfcDiscoveryMode.Tag,
      OperationTimeout = deadline ? TimeSpan.FromMilliseconds(250) : null
    });
    var native = new NativeTag(host.Api.Last) { SupportsIso15693 = true, BlockIso15693 = true };
    var tag = await host.DiscoverAsync(session, native);
    host.Api.Last.InvalidateImmediately = false;
    using var cancellation = new CancellationTokenSource();
    var write = tag.GetProtocol<INfcIso15693Tag>()!.WriteSingleBlockAsync(0, new byte[] { 1 },
      cancellationToken: cancellation.Token);
    await native.WriteEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
    if (!deadline) await cancellation.CancelAsync();
    await host.Api.Last.InvalidationRequested.Task.WaitAsync(TimeSpan.FromSeconds(5));
    host.Api.Last.End(200);
    var result = await write.WaitAsync(TimeSpan.FromSeconds(5));
    await host.Service.WhenIdleAsync();
    Assert.Equal(deadline ? NfcErrorCode.Timeout : NfcErrorCode.Cancelled, result.Error!.Code);
    Assert.Equal(NfcMutationDisposition.OutcomeUnknown, result.Effects.Mutation);
    Assert.False(tag.IsValid);
    Assert.Single(native.Iso15693Commands);
  }

  /// <summary>Creates a started Tag-mode session polling FeliCa and returns a discovered native FeliCa candidate.</summary>
  /// <param name="host">The deterministic host.</param>
  /// <param name="native">Receives the exact FeliCa candidate.</param>
  /// <returns>The published tag and its portable FeliCa view.</returns>
  private static async Task<(INfcTag Tag, INfcFeliCaTag View, NativeTag Native)> DiscoverFeliCaAsync(Host host,
    Func<Reader, NativeTag> native) {
    var session = await host.StartAsync(new IosNfcScanOptions {
      Mode = NfcDiscoveryMode.Tag,
      Polling = IosNfcPollingOptions.Iso14443 | IosNfcPollingOptions.Iso15693 | IosNfcPollingOptions.Iso18092
    });
    var candidate = native(host.Api.Last);
    var tag = await host.DiscoverAsync(session, candidate);
    return (tag, tag.GetProtocol<INfcFeliCaTag>()!, candidate);
  }

  /// <summary>Exposes the FeliCa view and Ready capability only for a native
  ///   FeliCa candidate polled with ISO 18092, without native I/O.</summary>
  /// <param name="family">The native candidate family reported by Core NFC.</param>
  /// <param name="felicaPolling">Whether the session polled ISO 18092.</param>
  /// <returns>Completion of view selection, capability and no-native-call assertions.</returns>
  [Theory]
  [InlineData("felica", true)]
  [InlineData("felica", false)]
  [InlineData("iso15693", true)]
  [InlineData("iso7816", true)]
  [InlineData("ndefOnly", true)]
  public async Task FeliCaViewRequiresANativeFeliCaTagWithoutIo(string family, bool felicaPolling) {
    await using var host = new Host();
    var polling = IosNfcPollingOptions.Iso14443 | IosNfcPollingOptions.Iso15693 | (felicaPolling ? IosNfcPollingOptions.Iso18092 : 0);
    var session = await host.StartAsync(new IosNfcScanOptions { Mode = NfcDiscoveryMode.Tag, Polling = polling });
    var native = new NativeTag(host.Api.Last) {
      SupportsFeliCa = family == "felica",
      SupportsIso15693 = family == "iso15693",
      SupportsIso7816 = family == "iso7816"
    };
    var tag = await host.DiscoverAsync(session, native);
    var calls = native.NativeCalls;
    var view = tag.GetProtocol<INfcFeliCaTag>();
    var capability = tag.Capabilities.Features.Single(item => item.Feature == NfcFeature.FeliCa);
    var exposed = family == "felica" && felicaPolling;
    Assert.Equal(exposed, view is not null);
    Assert.Equal(calls, native.NativeCalls);
    Assert.Empty(native.FeliCaCommands);
    Assert.Equal(NfcImplementationSupport.Native, capability.Support);
    Assert.Equal(NfcCancellationSupport.SessionInvalidation, capability.Cancellation);
    Assert.Equal(exposed ? NfcAvailability.Ready : NfcAvailability.TagUnsupported, capability.Availability);
    Assert.Equal(exposed ? "protocol.experimental" : "ios.tag.protocol.absent", capability.ReasonCode);
    Assert.Contains(tag.Capabilities.Diagnostics, item => item.Code == "protocol.experimental"
      && item.Feature == NfcFeature.FeliCa && item.Kind == NfcCapabilityDiagnosticKind.RequiresValidation);
  }

  /// <summary>Reports a missing Info.plist system-code list as configuration, never as a usable FeliCa feature.</summary>
  [Fact]
  public void FeliCaProviderCapabilityRequiresSystemCodes() {
    var api = new ReaderApi();
    var ready = new IosNfcProvider(api).Capabilities.Features.Single(item => item.Feature == NfcFeature.FeliCa);
    Assert.Equal((NfcImplementationSupport.Native, NfcCancellationSupport.SessionInvalidation),
      (ready.Support, ready.Cancellation));
    Assert.NotEqual(NfcAvailability.ConfigurationMissing, ready.Availability);
    api.Configuration = api.Configuration with { SystemCodes = [] };
    var missing = new IosNfcProvider(api).Capabilities.Features.Single(item => item.Feature == NfcFeature.FeliCa);
    Assert.Equal((NfcAvailability.ConfigurationMissing, "ios.configuration.felica.systemCodes"),
      (missing.Availability, missing.ReasonCode));
  }

  /// <summary>Maps service codes and block descriptors to the same elements Android frames, and preserves ordered block data.</summary>
  /// <returns>Completion of command, encoding, response, capability and effect assertions.</returns>
  [Fact]
  public async Task FeliCaMapsServicesAndBlocksToNativeArrays() {
    await using var host = new Host();
    var (tag, felica, native) = await DiscoverFeliCaAsync(host, reader => new(reader) { SupportsFeliCa = true });
    var capabilities = (await felica.QueryCapabilitiesAsync()).Value;
    Assert.Equal(NfcImplementationSupport.Native, capabilities.Support);
    Assert.Equal(ExpectedFeliCaCommands, capabilities.Commands.ToArray());
    Assert.Null(capabilities.MaxCommandBytes);
    Assert.Null(capabilities.ExtendedLengthApduSupported);
    Assert.True(capabilities.IsExperimental);
    Assert.Contains("protocol.experimental", capabilities.Limitations);
    Assert.Contains("felica.unencrypted.accessModeZero", capabilities.Limitations);
    Assert.Empty(native.FeliCaCommands);
    ImmutableArray<ushort> services = [0x090F, 0x008B];
    ImmutableArray<NfcFeliCaBlock> blocks = [new(0, 2), new(1, 0x1234)];
    var read = await felica.ReadWithoutEncryptionAsync(services, blocks);
    Assert.True(read.IsSuccess);
    Assert.Equal((0, 0, 32), (read.Value.StatusFlag1, read.Value.StatusFlag2, read.Value.Data.Length));
    Assert.Equal(NfcMutationDisposition.NotAttempted, read.Effects.Mutation);
    var payload = Enumerable.Range(0, 32).Select(value => (byte)value).ToArray();
    var write = await felica.WriteWithoutEncryptionAsync(services, blocks, payload);
    Assert.True(write.IsSuccess);
    Assert.Empty(write.Value.Data);
    Assert.Equal(NfcMutationDisposition.Completed, write.Effects.Mutation);
    Assert.Collection(native.FeliCaCommands, item => {
      Assert.False(item.Write);
      Assert.Equal(["0F09", "8B00"], item.Services.Select(Convert.ToHexString));
      Assert.Equal(["8002", "013412"], item.Blocks.Select(Convert.ToHexString));
      Assert.Empty(item.Data);
    }, item => {
      Assert.True(item.Write);
      Assert.Equal(["0F09", "8B00"], item.Services.Select(Convert.ToHexString));
      Assert.Equal(["8002", "013412"], item.Blocks.Select(Convert.ToHexString));
      Assert.Equal(payload, item.Data);
    });
    Assert.Equal(1, native.Connects);
    Assert.True(tag.IsValid);
  }

  /// <summary>Uses one codec for Android frames and iOS arrays so their service and block encodings cannot diverge.</summary>
  [Fact]
  public void FeliCaCodecEncodesIdenticallyForFramesAndNativeArrays() {
    ImmutableArray<ushort> services = [0x090F, 0x008B];
    ImmutableArray<NfcFeliCaBlock> blocks = [new(0, 2), new(1, 0x1234), new(1, 0xFF), new(0, 0x100)];
    ImmutableArray<byte> idm = [1, 2, 3, 4, 5, 6, 7, 8];
    var data = new byte[64];
    var frame = FeliCaCodec.Encode(idm, services, blocks, data);
    var elements = FeliCaCodec.EncodeServiceCodes(services).SelectMany(item => item)
      .Concat([(byte)blocks.Length]).Concat(FeliCaCodec.EncodeBlockList(blocks).SelectMany(item => item)).ToArray();
    Assert.Equal([.. idm, (byte)services.Length, .. elements, .. data], frame.AsSpan(2).ToArray());
    Assert.Equal((byte)frame.Length, frame[0]);
    Assert.Equal("8002013412" + "81FF" + "000001", Convert.ToHexString(FeliCaCodec.EncodeBlockList(blocks)
      .SelectMany(item => item).ToArray()));
  }

  /// <summary>Returns a tag status error as successful protocol data and never claims a completed write.</summary>
  /// <returns>Completion of status, empty data and conservative effect assertions.</returns>
  [Fact]
  public async Task FeliCaTagStatusErrorIsDataNotTransportFailure() {
    await using var host = new Host();
    var (tag, felica, _) = await DiscoverFeliCaAsync(host, reader => new(reader) {
      SupportsFeliCa = true,
      FeliCaResponse = new(0xFF, 0xA1, [])
    });
    var read = await felica.ReadWithoutEncryptionAsync([0x0009], [new(0, 0)]);
    Assert.True(read.IsSuccess);
    Assert.Equal((0xFF, 0xA1), (read.Value.StatusFlag1, read.Value.StatusFlag2));
    Assert.Empty(read.Value.Data);
    Assert.Equal(NfcMutationDisposition.NotAttempted, read.Effects.Mutation);
    var write = await felica.WriteWithoutEncryptionAsync([0x0009], [new(0, 0)], new byte[16]);
    Assert.True(write.IsSuccess);
    Assert.Equal((0xFF, 0xA1), (write.Value.StatusFlag1, write.Value.StatusFlag2));
    Assert.Equal(NfcMutationDisposition.OutcomeUnknown, write.Effects.Mutation);
    Assert.True(tag.IsValid);
  }

  /// <summary>Validates lists, data length and frame capacity before any
  ///   native transmission, with the same exceptions as Android.</summary>
  /// <returns>Completion of argument, capacity and unattempted-effect assertions.</returns>
  [Fact]
  public async Task FeliCaValidatesBeforeNativeIo() {
    await using var host = new Host();
    var (_, felica, native) = await DiscoverFeliCaAsync(host, reader => new(reader) { SupportsFeliCa = true });
    var calls = native.NativeCalls;
    ImmutableArray<NfcFeliCaBlock> one = [new(0, 0)];
    ImmutableArray<NfcFeliCaBlock> sixteen = [.. Enumerable.Range(0, 16).Select(_ => new NfcFeliCaBlock(0, 0))];
    await Assert.ThrowsAsync<ArgumentException>(() => felica.ReadWithoutEncryptionAsync(default, one));
    await Assert.ThrowsAsync<ArgumentException>(() => felica.ReadWithoutEncryptionAsync([], one));
    await Assert.ThrowsAsync<ArgumentException>(() => felica.ReadWithoutEncryptionAsync([.. new ushort[17]], one));
    await Assert.ThrowsAsync<ArgumentException>(() => felica.ReadWithoutEncryptionAsync([9], default));
    await Assert.ThrowsAsync<ArgumentException>(() => felica.ReadWithoutEncryptionAsync([9], []));
    await Assert.ThrowsAsync<ArgumentException>(() => felica.ReadWithoutEncryptionAsync([9], sixteen));
    await Assert.ThrowsAsync<ArgumentException>(() => felica.ReadWithoutEncryptionAsync([9], [new(1, 0)]));
    await Assert.ThrowsAsync<ArgumentException>(() => felica.WriteWithoutEncryptionAsync([9], one, new byte[15]));
    await Assert.ThrowsAsync<ArgumentException>(() => felica.WriteWithoutEncryptionAsync([9], one, new byte[17]));
    Assert.Equal(calls, native.NativeCalls);
    ImmutableArray<NfcFeliCaBlock> fifteen = [.. Enumerable.Range(0, 15).Select(_ => new NfcFeliCaBlock(0, 0))];
    var capacity = await felica.WriteWithoutEncryptionAsync([9], fifteen, new byte[240]);
    Assert.Equal((NfcErrorCode.CapacityExceeded, "felica.command.capacity"), (capacity.Error!.Code, capacity.Error.ReasonCode));
    Assert.Equal(NfcMutationDisposition.NotAttempted, capacity.Effects.Mutation);
    Assert.Empty(native.FeliCaCommands);
  }

  /// <summary>Keeps a transmitted write uncertain after a native failure or malformed completion, and a failed read unattempted.</summary>
  /// <param name="operation">The single operation attempted in this native session.</param>
  /// <returns>Completion of typed failure, single-transmission and effect assertions.</returns>
  [Theory]
  [InlineData("read")]
  [InlineData("write")]
  [InlineData("shortRead")]
  [InlineData("dataOnError")]
  public async Task FeliCaNativeErrorAfterTransmissionKeepsWriteUncertain(string operation) {
    await using var host = new Host();
    var (_, felica, native) = await DiscoverFeliCaAsync(host, reader => {
      var tag = new NativeTag(reader) { SupportsFeliCa = true };
      if (operation == "shortRead") tag.FeliCaResponse = new(0, 0, [.. new byte[15]]);
      else if (operation == "dataOnError") tag.FeliCaResponse = new(0, 1, [.. new byte[16]]);
      else tag.FeliCaError = IosNfcErrors.Map("NFCError", 102);
      return tag;
    });
    var result = operation == "write" ? await felica.WriteWithoutEncryptionAsync([9], [new(0, 0)], new byte[16])
      : await felica.ReadWithoutEncryptionAsync([9], [new(0, 0)]);
    Assert.False(result.IsSuccess);
    if (operation is "shortRead" or "dataOnError")
      Assert.Equal((NfcErrorCode.InvalidData, "felica.response.invalid"), (result.Error!.Code, result.Error.ReasonCode));
    else Assert.Equal((NfcErrorCode.IoFailure, "NFCError", "102"),
      (result.Error!.Code, result.Error.NativeDomain, result.Error.NativeCode));
    Assert.Equal(operation == "write" ? NfcMutationDisposition.OutcomeUnknown : NfcMutationDisposition.NotAttempted,
      result.Effects.Mutation);
    Assert.Single(native.FeliCaCommands);
  }

  /// <summary>Cancellation or a deadline ends the whole sheet and leaves a transmitted FeliCa write uncertain.</summary>
  /// <param name="deadline">Whether IosNfcScanOptions.OperationTimeout, rather than a caller token, requests interruption.</param>
  /// <returns>Completion of interruption, uncertain-effect and invalidation assertions.</returns>
  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task InterruptedFeliCaWriteInvalidatesTheSessionWithUnknownEffects(bool deadline) {
    await using var host = new Host();
    var session = await host.StartAsync(new IosNfcScanOptions {
      Mode = NfcDiscoveryMode.Tag,
      Polling = IosNfcPollingOptions.Iso14443 | IosNfcPollingOptions.Iso18092,
      OperationTimeout = deadline ? TimeSpan.FromMilliseconds(250) : null
    });
    var native = new NativeTag(host.Api.Last) { SupportsFeliCa = true, BlockFeliCa = true };
    var tag = await host.DiscoverAsync(session, native);
    host.Api.Last.InvalidateImmediately = false;
    using var cancellation = new CancellationTokenSource();
    var write = tag.GetProtocol<INfcFeliCaTag>()!.WriteWithoutEncryptionAsync([9], [new(0, 0)], new byte[16],
      cancellation.Token);
    await native.WriteEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
    if (!deadline) await cancellation.CancelAsync();
    await host.Api.Last.InvalidationRequested.Task.WaitAsync(TimeSpan.FromSeconds(5));
    host.Api.Last.End(200);
    var result = await write.WaitAsync(TimeSpan.FromSeconds(5));
    await host.Service.WhenIdleAsync();
    Assert.Equal(deadline ? NfcErrorCode.Timeout : NfcErrorCode.Cancelled, result.Error!.Code);
    Assert.Equal(NfcMutationDisposition.OutcomeUnknown, result.Effects.Mutation);
    Assert.False(tag.IsValid);
    Assert.Single(native.FeliCaCommands);
  }

  /// <summary>Starts a Tag-mode session and discovers a native MIFARE candidate.</summary>
  /// <param name="host">The deterministic host.</param>
  /// <param name="native">Creates the exact native candidate.</param>
  /// <param name="options">Optional scan options.</param>
  /// <returns>The published tag, its Ultralight view (null when not exposed) and the candidate.</returns>
  private static async Task<(INfcTag Tag, INfcMifareUltralightTag? View, NativeTag Native)> DiscoverUltralightAsync(
    Host host, Func<Reader, NativeTag> native, IosNfcScanOptions? options = null) {
    var session = await host.StartAsync(options ?? new IosNfcScanOptions {
      Mode = NfcDiscoveryMode.Tag,
      Polling = IosNfcPollingOptions.Iso14443
    });
    var candidate = native(host.Api.Last);
    var tag = await host.DiscoverAsync(session, candidate);
    return (tag, tag.GetProtocol<INfcMifareUltralightTag>(), candidate);
  }

  /// <summary>Exposes the Ultralight view and Adapted capability only for the native Ultralight family, without native I/O.</summary>
  /// <param name="family">The native candidate family.</param>
  [Theory]
  [InlineData("ultralight")]
  [InlineData("plus")]
  [InlineData("desfire")]
  [InlineData("unknown")]
  [InlineData("iso7816")]
  [InlineData("ndefOnly")]
  public async Task UltralightViewRequiresTheNativeUltralightFamilyWithoutIo(string family) {
    await using var host = new Host();
    var (tag, view, native) = await DiscoverUltralightAsync(host, reader => new(reader) {
      SupportsMifareUltralight = family == "ultralight",
      SupportsIso7816 = family == "iso7816"
    });
    var calls = native.NativeCalls;
    var capability = tag.Capabilities.Features.Single(item => item.Feature == NfcFeature.Mifare);
    var exposed = family == "ultralight";
    Assert.Equal(exposed, view is not null);
    Assert.Equal(calls, native.NativeCalls);
    Assert.Empty(native.MifareCommands);
    Assert.Equal(NfcImplementationSupport.Adapted, capability.Support);
    Assert.Equal(NfcCancellationSupport.SessionInvalidation, capability.Cancellation);
    Assert.Equal(exposed ? NfcAvailability.Ready : NfcAvailability.TagUnsupported, capability.Availability);
    Assert.Equal(exposed ? "ios.tag.nativeCompletion" : "ios.tag.protocol.absent", capability.ReasonCode);
    Assert.DoesNotContain(tag.Capabilities.Diagnostics, item => item.Code == "protocol.experimental"
      && item.Feature == NfcFeature.Mifare);
  }

  /// <summary>Reports the provider-level Mifare feature as Adapted rather than Native or unsupported.</summary>
  [Fact]
  public void UltralightProviderCapabilityIsAdapted() {
    var capability = new IosNfcProvider(new ReaderApi()).Capabilities.Features.Single(item => item.Feature == NfcFeature.Mifare);
    Assert.Equal((NfcImplementationSupport.Adapted, NfcCancellationSupport.SessionInvalidation),
      (capability.Support, capability.Cancellation));
    Assert.NotEqual(NfcAvailability.ConfigurationMissing, capability.Availability);
  }

  /// <summary>Returns the exact command set, Adapted support, and null limits Core NFC does not expose.</summary>
  [Fact]
  public async Task UltralightQueryCapabilitiesReportsExactCommands() {
    await using var host = new Host();
    var (_, view, native) = await DiscoverUltralightAsync(host, reader => new(reader) { SupportsMifareUltralight = true });
    var capabilities = (await view!.QueryCapabilitiesAsync()).Value;
    Assert.Equal(NfcImplementationSupport.Adapted, capabilities.Support);
    Assert.Equal(ExpectedUltralightCommands, capabilities.Commands.ToArray());
    Assert.Null(capabilities.MaxCommandBytes);
    Assert.Null(capabilities.ExtendedLengthApduSupported);
    Assert.False(capabilities.IsExperimental);
    Assert.DoesNotContain("protocol.experimental", capabilities.Limitations);
    Assert.DoesNotContain("ios.mifare.ackNak.unconfirmed", capabilities.Limitations);
    Assert.Contains("mifare.ultralight.lockPages.irreversible", capabilities.Limitations);
    Assert.Empty(native.MifareCommands);
  }

  /// <summary>Sends READ 30 page and accepts exactly sixteen bytes.</summary>
  [Fact]
  public async Task UltralightReadSendsTheFrameAndReturnsSixteenBytes() {
    await using var host = new Host();
    var payload = Enumerable.Range(1, 16).Select(value => (byte)value).ToArray();
    var (_, view, native) = await DiscoverUltralightAsync(host, reader => new(reader) {
      SupportsMifareUltralight = true,
      MifareResponse = payload
    });
    var result = await view!.ReadFourPagesAsync(4);
    Assert.True(result.IsSuccess);
    Assert.Equal(payload, result.Value.ToArray());
    Assert.Equal(NfcMutationDisposition.NotAttempted, result.Effects.Mutation);
    Assert.Equal("3004", Convert.ToHexString(Assert.Single(native.MifareCommands)));
  }

  /// <summary>Rejects every read reply that is not exactly sixteen bytes as invalid data, without any mutation.</summary>
  /// <param name="length">The reply length; negative models a missing reply.</param>
  [Theory]
  [InlineData(-1)]
  [InlineData(0)]
  [InlineData(1)]
  [InlineData(15)]
  [InlineData(17)]
  public async Task UltralightReadRequiresExactlySixteenBytes(int length) {
    await using var host = new Host();
    var (tag, view, native) = await DiscoverUltralightAsync(host, reader => new(reader) {
      SupportsMifareUltralight = true,
      MifareResponse = length < 0 ? null : new byte[length]
    });
    var result = await view!.ReadFourPagesAsync(0);
    Assert.False(result.IsSuccess);
    Assert.Equal((NfcErrorCode.InvalidData, "mifare.ultralight.response.invalid"),
      (result.Error!.Code, result.Error.ReasonCode));
    Assert.Equal(NfcMutationDisposition.NotAttempted, result.Effects.Mutation);
    Assert.Single(native.MifareCommands);
    Assert.True(tag.IsValid);
  }

  /// <summary>Sends WRITE A2 page data and reports Completed only on a positive ACK nibble.</summary>
  /// <param name="reply">The single-byte reply; only the low nibble is significant.</param>
  [Theory]
  [InlineData((byte)0x0A)]
  [InlineData((byte)0xFA)]
  public async Task UltralightAckCompletesTheWrite(byte reply) {
    await using var host = new Host();
    var (_, view, native) = await DiscoverUltralightAsync(host, reader => new(reader) {
      SupportsMifareUltralight = true,
      MifareResponse = [reply]
    });
    var result = await view!.WritePageAsync(5, new byte[] { 0xDE, 0xAD, 0xBE, 0xEF });
    Assert.True(result.IsSuccess);
    Assert.Equal(NfcMutationDisposition.Completed, result.Effects.Mutation);
    Assert.Equal("A205DEADBEEF", Convert.ToHexString(Assert.Single(native.MifareCommands)));
  }

  /// <summary>Treats a NAK as a rejection with no mutation, and a missing or unrecognized reply as an uncertain write.</summary>
  /// <param name="reply">The native reply, or null for no response.</param>
  /// <param name="rejected">Whether the reply is a recognized NAK.</param>
  [Theory]
  [InlineData(new byte[] { 0x00 }, true)]
  [InlineData(new byte[] { 0x01 }, true)]
  [InlineData(new byte[] { 0x04 }, true)]
  [InlineData(new byte[] { 0x05 }, true)]
  [InlineData(null, false)]
  [InlineData(new byte[0], false)]
  [InlineData(new byte[] { 0x07 }, false)]
  [InlineData(new byte[] { 0x0A, 0x0A }, false)]
  public async Task UltralightNakIsRejectedAndMissingReplyIsUncertain(byte[]? reply, bool rejected) {
    await using var host = new Host();
    var (_, view, native) = await DiscoverUltralightAsync(host, reader => new(reader) {
      SupportsMifareUltralight = true,
      MifareResponse = reply
    });
    var result = await view!.WritePageAsync(5, new byte[4]);
    Assert.False(result.IsSuccess);
    Assert.Equal(rejected ? NfcMutationDisposition.NotAttempted : NfcMutationDisposition.OutcomeUnknown,
      result.Effects.Mutation);
    Assert.Equal(rejected ? "mifare.ultralight.write.nak" : "mifare.ultralight.response.unrecognized",
      result.Error!.ReasonCode);
    Assert.Single(native.MifareCommands);
  }

  /// <summary>Validates the page size before any native transmission.</summary>
  [Fact]
  public async Task UltralightWriteValidatesDataLengthBeforeIo() {
    await using var host = new Host();
    var (_, view, native) = await DiscoverUltralightAsync(host, reader => new(reader) { SupportsMifareUltralight = true });
    var calls = native.NativeCalls;
    await Assert.ThrowsAsync<ArgumentException>(() => view!.WritePageAsync(4, new byte[3]));
    await Assert.ThrowsAsync<ArgumentException>(() => view!.WritePageAsync(4, new byte[5]));
    await Assert.ThrowsAsync<ArgumentException>(() => view!.WritePageAsync(4, default));
    Assert.Equal(calls, native.NativeCalls);
    Assert.Empty(native.MifareCommands);
  }

  /// <summary>Keeps a transmitted write uncertain after a native failure, and a failed read unattempted.</summary>
  /// <param name="write">Whether the attempted operation is a write.</param>
  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task UltralightNativeErrorAfterTransmissionKeepsWriteUncertain(bool write) {
    await using var host = new Host();
    var (_, view, native) = await DiscoverUltralightAsync(host, reader => new(reader) {
      SupportsMifareUltralight = true,
      MifareError = IosNfcErrors.Map("NFCError", 102)
    });
    var result = write ? await view!.WritePageAsync(5, new byte[4]) : await view!.ReadFourPagesAsync(5);
    Assert.False(result.IsSuccess);
    Assert.Equal((NfcErrorCode.IoFailure, "NFCError", "102"),
      (result.Error!.Code, result.Error.NativeDomain, result.Error.NativeCode));
    Assert.Equal(write ? NfcMutationDisposition.OutcomeUnknown : NfcMutationDisposition.NotAttempted, result.Effects.Mutation);
    Assert.Single(native.MifareCommands);
  }

  /// <summary>Cancellation or a deadline ends the whole sheet and leaves a transmitted Ultralight write uncertain.</summary>
  /// <param name="deadline">Whether the operation timeout, rather than a caller token, requests interruption.</param>
  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task InterruptedUltralightWriteInvalidatesTheSessionWithUnknownEffects(bool deadline) {
    await using var host = new Host();
    var (tag, view, native) = await DiscoverUltralightAsync(host,
      reader => new(reader) { SupportsMifareUltralight = true, BlockMifare = true },
      new IosNfcScanOptions {
        Mode = NfcDiscoveryMode.Tag,
        Polling = IosNfcPollingOptions.Iso14443,
        OperationTimeout = deadline ? TimeSpan.FromMilliseconds(250) : null
      });
    host.Api.Last.InvalidateImmediately = false;
    using var cancellation = new CancellationTokenSource();
    var write = view!.WritePageAsync(5, new byte[4], cancellation.Token);
    await native.WriteEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
    if (!deadline) await cancellation.CancelAsync();
    await host.Api.Last.InvalidationRequested.Task.WaitAsync(TimeSpan.FromSeconds(5));
    host.Api.Last.End(200);
    var result = await write.WaitAsync(TimeSpan.FromSeconds(5));
    await host.Service.WhenIdleAsync();
    Assert.Equal(deadline ? NfcErrorCode.Timeout : NfcErrorCode.Cancelled, result.Error!.Code);
    Assert.Equal(NfcMutationDisposition.OutcomeUnknown, result.Effects.Mutation);
    Assert.False(tag.IsValid);
    Assert.Single(native.MifareCommands);
  }

  /// <summary>Classifies native errors by domain/code, including native provisioning failures, without parsing exception text.</summary>
  /// <param name="code">The stable Apple reader error value.</param>
  /// <param name="category">The expected portable category.</param>
  [Theory]
  [InlineData(1, NfcErrorCode.Unsupported)]
  [InlineData(2, NfcErrorCode.Configuration)]
  [InlineData(100, NfcErrorCode.TagLost)]
  [InlineData(105, NfcErrorCode.CapacityExceeded)]
  [InlineData(200, NfcErrorCode.Cancelled)]
  [InlineData(201, NfcErrorCode.Timeout)]
  [InlineData(203, NfcErrorCode.Busy)]
  [InlineData(400, NfcErrorCode.ReadOnly)]
  [InlineData(402, NfcErrorCode.CapacityExceeded)]
  public void NativeErrorsRetainDiagnosticDomainAndCode(long code, NfcErrorCode category) {
    var error = IosNfcErrors.Map("NFCError", code);
    Assert.Equal(category, error.Code);
    Assert.Equal("NFCError", error.NativeDomain);
    Assert.Equal(code.ToString(), error.NativeCode);
    Assert.Equal(NfcErrorCode.IoFailure, IosNfcErrors.Map("AnotherDomain", code).Code);
  }

  /// <summary>Treats only Core NFC's zero-length read completion as a legitimate absence of NDEF data.</summary>
  /// <param name="domain">The native error domain.</param>
  /// <param name="code">The native error code.</param>
  /// <param name="empty">Whether the completion denotes an empty formatted tag.</param>
  [Theory]
  [InlineData("NFCError", 403, true)]
  [InlineData("NFCErrorDomain", 403, true)]
  [InlineData("NFCError", 100, false)]
  [InlineData("NFCError", 402, false)]
  [InlineData("AnotherDomain", 403, false)]
  public void ZeroLengthReadCompletionIsClassifiedAsEmptyMessage(string domain, long code, bool empty) =>
    Assert.Equal(empty, IosNfcErrors.IsEmptyNdefMessage(domain, code));

  /// <summary>Reports a formatted tag without a message as a successful live read with a null message, like Android.</summary>
  /// <returns>Completion of provenance, absence and writability assertions.</returns>
  [Fact]
  public async Task EmptyFormattedTagReadsAsLiveNullMessage() {
    await using var host = new Host();
    var session = await host.StartAsync();
    var native = new NativeTag(host.Api.Last) { Message = null };
    var tag = await host.DiscoverAsync(session, native);
    var ndef = Assert.IsType<INfcNdefTag>(tag.GetProtocol<INfcNdefTag>(), exactMatch: false);
    var read = await ndef.ReadAsync();
    Assert.True(read.IsSuccess);
    Assert.Equal(NfcDataProvenance.Live, read.Value.Provenance);
    Assert.Null(read.Value.Message);
    Assert.True((await ndef.WriteAsync(Message("First message"), new(true))).IsSuccess);
    Assert.True(tag.IsValid);
  }

  /// <summary>Creates a valid copied NDEF text message for native-seam tests.</summary>
  /// <param name="text">The explicit message content.</param>
  /// <returns>A complete one-record message.</returns>
  internal static NfcNdefMessage Message(string text) => new([NfcNdefRtd.CreateTextRecord(text, "en")]);

  /// <summary>Owns the production DI coordinator and deterministic native boundary for one test.</summary>
  internal sealed class Host : IAsyncDisposable {
    /// <summary>Gets the completion-driven native test boundary.</summary>
    internal ReaderApi Api { get; } = new();
    /// <summary>Gets the single-result observer used to detect duplicate operation publication.</summary>
    internal Observer Observer { get; } = new();
    /// <summary>Retains production registration and asynchronous resource disposal.</summary>
    private readonly ServiceProvider _container;
    /// <summary>Gets the real shared coordinator.</summary>
    internal NfcCoordinator Service => _container.GetRequiredService<NfcCoordinator>();
    /// <summary>Gets the real lifecycle store used to verify no automatic sheet recreation.</summary>
    internal NfcLifecycle Lifecycle => _container.GetRequiredService<NfcLifecycle>();
    /// <summary>Registers the actual iOS provider without replacing the shared execution or ownership engines.</summary>
    internal Host(bool launchEntry = false) {
      var services = new ServiceCollection();
      services.AddSingleton<INfcPlatformProvider>(new IosNfcProvider(Api, launchEntry));
      services.AddSingleton<INfcOperationObserver>(Observer);
      services.AddNfc();
      _container = services.BuildServiceProvider();
    }
    /// <summary>Starts and asserts a usable native-confirmed session.</summary>
    /// <param name="options">The requested policy, or portable NDEF defaults.</param>
    /// <returns>The owned production session.</returns>
    internal async Task<INfcScanSession> StartAsync(NfcScanOptions? options = null) {
      var result = await Service.StartSessionAsync(options ?? new());
      Assert.True(result.IsSuccess, result.Error?.ReasonCode);
      return result.Value;
    }
    /// <summary>Publishes a deterministic native detection and awaits its actual connection/status pipeline.</summary>
    /// <param name="session">The owning session.</param>
    /// <param name="native">The exact test candidate, or a fresh NDEF candidate.</param>
    /// <returns>The published production operational handle.</returns>
    internal async Task<INfcTag> DiscoverAsync(INfcScanSession session, NativeTag? native = null) {
      var completion = new TaskCompletionSource<INfcTag>(TaskCreationOptions.RunContinuationsAsynchronously);
      session.TagDiscovered += (_, args) => completion.TrySetResult(args.Tag);
      Api.Last.Detect(native ?? new NativeTag(Api.Last));
      var tag = await completion.Task.WaitAsync(TimeSpan.FromSeconds(5));
      await Service.WhenIdleAsync();
      return tag;
    }
    /// <inheritdoc />
    public ValueTask DisposeAsync() => _container.DisposeAsync();
  }

  /// <summary>Collects exactly the same committed result objects returned by public operations.</summary>
  internal sealed class Observer : INfcOperationObserver {
    /// <summary>Gets ordered committed operation results.</summary>
    internal List<NfcResult> Results { get; } = [];
    /// <inheritdoc />
    public void OnCompleted(NfcResult result) => Results.Add(result);
  }

  /// <summary>Controls native availability/configuration and creates callback-driven test reader lifetimes.</summary>
  internal sealed class ReaderApi : IIosNfcReaderApi {
    /// <inheritdoc />
    public bool NdefReadingAvailable { get; set; } = true;
    /// <inheritdoc />
    public bool TagReadingAvailable { get; set; } = true;
    /// <inheritdoc />
    public IosNfcHostConfiguration Configuration { get; set; } =
      new("Read a test tag.", ["TAG"], ["A000000001"], ["0003"]);
    /// <summary>Gets or sets whether Begin immediately produces native didBecomeActive.</summary>
    internal bool ActivateOnBegin { get; set; } = true;
    /// <summary>Gets every created reader for no-restart and stale-callback assertions.</summary>
    internal List<Reader> Readers { get; } = [];
    /// <summary>Gets the resolved native options passed to each created reader.</summary>
    internal List<IosNfcScanOptions> CreatedOptions { get; } = [];
    /// <summary>Gets the resolved initial alert message passed to each created reader.</summary>
    internal List<string> CreatedAlertMessages { get; } = [];
    /// <summary>Gets the most recently created native reader.</summary>
    internal Reader Last => Readers.Last();
    /// <inheritdoc />
    public IIosNfcReaderSession Create(NfcBackend backend, IosNfcScanOptions options, string alertMessage, Action active,
      Action<IIosNfcTag[]> detected, Action<NfcError> invalidated) {
      var reader = new Reader(active, detected, invalidated, ActivateOnBegin);
      Readers.Add(reader);
      CreatedOptions.Add(options);
      CreatedAlertMessages.Add(alertMessage);
      return reader;
    }
  }

  /// <summary>Separates native Begin/Invalidate requests from their actual callbacks.</summary>
  /// <param name="active">The retained native-readiness callback.</param>
  /// <param name="detected">The retained candidate callback.</param>
  /// <param name="invalidated">The retained actual invalidation callback.</param>
  /// <param name="activateOnBegin">Whether native readiness follows Begin immediately.</param>
  internal sealed class Reader(Action active, Action<IIosNfcTag[]> detected,
    Action<NfcError> invalidated, bool activateOnBegin) : IIosNfcReaderSession {
    /// <summary>Gets or sets whether Invalidate immediately confirms native release.</summary>
    internal bool InvalidateImmediately { get; set; } = true;
    /// <summary>Gets the number of actual native invalidation requests.</summary>
    internal int Invalidations { get; private set; }
    /// <summary>Gets localized instructions submitted with native polling restarts.</summary>
    internal List<string> Restarts { get; } = [];
    /// <summary>Gets alert messages applied to the native sheet after creation.</summary>
    internal List<string> AlertMessages { get; } = [];
    /// <summary>Gets the error-styled final messages submitted with native invalidation requests.</summary>
    internal List<string> ErrorInvalidations { get; } = [];
    /// <summary>Signals that native invalidation was requested but not necessarily completed.</summary>
    internal TaskCompletionSource InvalidationRequested { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    /// <summary>Settles native commands only when the simulated native session actually ends.</summary>
    internal TaskCompletionSource<NfcError> Ended { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    /// <inheritdoc />
    public void Begin() { if (activateOnBegin) active(); }
    /// <summary>Delivers native readiness independently of the Begin request.</summary>
    internal void Activate() => active();
    /// <summary>Delivers an explicit native candidate list.</summary>
    /// <param name="tags">The original native candidates.</param>
    internal void Detect(params IIosNfcTag[] tags) => detected(tags);
    /// <summary>Delivers actual native invalidation, including a deliberately stale callback when requested by a test.</summary>
    /// <param name="code">The native reader error code.</param>
    internal void End(long code) {
      var error = IosNfcErrors.Map("NFCError", code);
      Ended.TrySetResult(error);
      invalidated(error);
    }
    /// <inheritdoc />
    public void RestartPolling(string message) => Restarts.Add(message);
    /// <inheritdoc />
    public void SetAlertMessage(string message) => AlertMessages.Add(message);
    /// <inheritdoc />
    public void Invalidate() {
      Invalidations++;
      InvalidationRequested.TrySetResult();
      if (InvalidateImmediately) End(200);
    }
    /// <inheritdoc />
    public void Invalidate(string errorMessage) {
      ErrorInvalidations.Add(errorMessage);
      Invalidate();
    }
    /// <inheritdoc />
    public void Dispose() { }
  }

  /// <summary>Supplies deterministic native completions, not a production success-shaped scanner.</summary>
  /// <param name="reader">The native reader whose actual invalidation ends pending I/O.</param>
  internal sealed class NativeTag(Reader reader) : IIosNfcTag {
    /// <summary>Gets or sets whether this candidate exposes native ISO 7816 operations.</summary>
    public bool SupportsIso7816 { get; set; }
    /// <summary>Gets the number of established native selections.</summary>
    internal int Connects { get; private set; }
    /// <summary>Gets every native call reaching this candidate, including repeated connection requests.</summary>
    internal int NativeCalls { get; private set; }
    /// <summary>Gets the number of transmitted native NDEF writes.</summary>
    internal int Writes { get; private set; }
    /// <summary>Gets the number of transmitted native writeLock commands.</summary>
    internal int Locks { get; private set; }
    /// <summary>Gets or sets the native failure returned after writeLock was transmitted.</summary>
    internal NfcError? LockError { get; set; }
    /// <summary>Gets or sets whether writeLock remains pending until actual session invalidation.</summary>
    internal bool BlockLock { get; set; }
    /// <summary>Gets or sets the native failure of the status query that precedes a lock.</summary>
    internal NfcError? StatusError { get; set; }
    /// <summary>Signals that writeLock was transmitted before cancellation/deadline tests interrupt it.</summary>
    internal TaskCompletionSource LockEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    /// <summary>Gets or sets native NDEF capacity, including serialized record headers.</summary>
    internal int Capacity { get; set; } = 1024;
    /// <summary>Gets or sets native writability independently of message content.</summary>
    internal bool Writable { get; set; } = true;
    /// <summary>Gets or sets whether writes update the next live read for verification.</summary>
    internal bool StoreWrite { get; set; } = true;
    /// <summary>Gets or sets whether a native write remains pending until actual session invalidation.</summary>
    internal bool BlockWrite { get; set; }
    /// <summary>Gets or sets the expected native live-read failure.</summary>
    internal NfcError? ReadError { get; set; }
    /// <summary>Gets or sets current native NDEF contents; null models a formatted tag without a message.</summary>
    internal NfcNdefMessage? Message { get; set; } = IosBaselineTests.Message("Original");
    /// <summary>Gets or sets the exact native APDU data/status response.</summary>
    internal NfcApduResponse Response { get; set; } = new([], 0x90, 0);
    /// <summary>Gets APDUs actually submitted to native code.</summary>
    internal List<NfcApduCommand> Commands { get; } = [];
    /// <summary>Signals that a mutation was transmitted before cancellation/deadline tests interrupt it.</summary>
    internal TaskCompletionSource WriteEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    /// <inheritdoc />
    public NfcTagSnapshot Snapshot => new([1, 2, 3], ["CoreNFC.TestNativeTag"],
      SupportsIso7816 ? [NfcProtocol.Iso7816] : SupportsIso15693 ? [NfcProtocol.Iso15693]
        : SupportsFeliCa ? [NfcProtocol.FeliCa] : SupportsMifareUltralight ? [NfcProtocol.Mifare] : [],
      new(NfcNdefSupport.NotInspected, null, null, null, NfcDataProvenance.NotInspected),
      new(NfcDataProvenance.NotInspected, null));
    /// <inheritdoc />
    public Task ConnectAsync() {
      NativeCalls++;
      if (Connects == 0) Connects++;
      return Task.CompletedTask;
    }
    /// <inheritdoc />
    public Task<NfcNdefStatus> QueryStatusAsync() {
      NativeCalls++;
      return StatusError is { } error ? Task.FromException<NfcNdefStatus>(new NfcConnectionException(error))
        : Task.FromResult(new NfcNdefStatus(NfcNdefSupport.Supported, Writable, Capacity, null, NfcDataProvenance.Live));
    }
    /// <inheritdoc />
    public Task<NfcNdefData> ReadAsync() {
      NativeCalls++;
      return ReadError is { } error
        ? Task.FromException<NfcNdefData>(new NfcConnectionException(error))
        : Task.FromResult(new NfcNdefData(NfcDataProvenance.Live, Message));
    }
    /// <inheritdoc />
    public int GetWriteLength(NfcNdefMessage message) => NfcNdefSerializer.GetSerializedLength(message);
    /// <inheritdoc />
    public async Task WriteAsync(NfcNdefMessage message) {
      NativeCalls++;
      Writes++;
      WriteEntered.TrySetResult();
      if (BlockWrite) throw new NfcConnectionException(await reader.Ended.Task.ConfigureAwait(false));
      if (StoreWrite) Message = message;
    }
    /// <inheritdoc />
    public async Task MakeReadOnlyAsync() {
      NativeCalls++;
      Locks++;
      LockEntered.TrySetResult();
      if (BlockLock) throw new NfcConnectionException(await reader.Ended.Task.ConfigureAwait(false));
      if (LockError is { } error) throw new NfcConnectionException(error);
      Writable = false;
    }
    /// <inheritdoc />
    public Task<NfcApduResponse> SendAsync(NfcApduCommand command) {
      NativeCalls++;
      Commands.Add(command);
      return Task.FromResult(Response);
    }
    /// <summary>Gets or sets whether Core NFC reported this candidate's native type as ISO 15693.</summary>
    public bool SupportsIso15693 { get; set; }
    /// <summary>Gets or sets the native IC manufacturer code reported for an ISO 15693 candidate.</summary>
    public byte? Iso15693ManufacturerCode { get; set; } = 0x04;
    /// <summary>Gets or sets the native ISO 15693 reply; null models a callback without data.</summary>
    internal NfcIso15693Response? Iso15693Response { get; set; } = new(0, null, [0x11, 0x22, 0x33, 0x44]);
    /// <summary>Gets or sets the native transport failure returned after an ISO 15693 command was transmitted.</summary>
    internal NfcError? Iso15693Error { get; set; }
    /// <summary>Gets or sets whether ISO 15693 commands remain pending until actual session invalidation.</summary>
    internal bool BlockIso15693 { get; set; }
    /// <summary>Gets ISO 15693 commands actually submitted to native code as (command, native flags, parameters).</summary>
    internal List<(byte Command, byte Flags, byte[] Parameters)> Iso15693Commands { get; } = [];
    /// <inheritdoc />
    public Task<NfcIso15693Response> ReadSingleBlockAsync(byte requestFlags, byte blockNumber) =>
      Iso15693Async(0x20, requestFlags, [blockNumber]);
    /// <inheritdoc />
    public Task<NfcIso15693Response> WriteSingleBlockAsync(byte requestFlags, byte blockNumber, ImmutableArray<byte> data) =>
      Iso15693Async(0x21, requestFlags, [blockNumber, .. data]);
    /// <inheritdoc />
    public Task<NfcIso15693Response> CustomCommandAsync(byte requestFlags, byte commandCode, ImmutableArray<byte> parameters) =>
      Iso15693Async(commandCode, requestFlags, [.. parameters]);

    /// <summary>Records one transmitted ISO 15693 command and completes it deterministically.</summary>
    /// <param name="command">The command code reaching native code.</param>
    /// <param name="flags">The complete native request flags.</param>
    /// <param name="parameters">The command parameters reaching native code.</param>
    /// <returns>The configured reply, failure or session-invalidation outcome.</returns>
    private async Task<NfcIso15693Response> Iso15693Async(byte command, byte flags, byte[] parameters) {
      NativeCalls++;
      Iso15693Commands.Add((command, flags, parameters));
      WriteEntered.TrySetResult();
      if (BlockIso15693) throw new NfcConnectionException(await reader.Ended.Task.ConfigureAwait(false));
      if (Iso15693Error is { } error) throw new NfcConnectionException(error);
      return Iso15693Response!;
    }
    /// <summary>Gets or sets whether Core NFC reported this candidate's native type as FeliCa.</summary>
    public bool SupportsFeliCa { get; set; }
    /// <summary>Gets or sets the native FeliCa reply; null models a callback without a response.</summary>
    internal NfcFeliCaResponse? FeliCaResponse { get; set; }
    /// <summary>Gets or sets the native transport failure returned after a FeliCa command was transmitted.</summary>
    internal NfcError? FeliCaError { get; set; }
    /// <summary>Gets or sets whether FeliCa commands remain pending until actual session invalidation.</summary>
    internal bool BlockFeliCa { get; set; }
    /// <summary>Gets FeliCa commands actually submitted to native code, with the exact native arrays.</summary>
    internal List<(bool Write, byte[][] Services, byte[][] Blocks, byte[] Data)> FeliCaCommands { get; } = [];
    /// <inheritdoc />
    public Task<NfcFeliCaResponse> ReadWithoutEncryptionAsync(ImmutableArray<ImmutableArray<byte>> serviceCodeList,
      ImmutableArray<ImmutableArray<byte>> blockList) => FeliCaAsync(false, serviceCodeList, blockList, []);
    /// <inheritdoc />
    public Task<NfcFeliCaResponse> WriteWithoutEncryptionAsync(ImmutableArray<ImmutableArray<byte>> serviceCodeList,
      ImmutableArray<ImmutableArray<byte>> blockList, ImmutableArray<byte> data) =>
      FeliCaAsync(true, serviceCodeList, blockList, [.. data]);

    /// <summary>Records one transmitted FeliCa command and completes it deterministically.</summary>
    /// <param name="write">Whether the command is Write Without Encryption.</param>
    /// <param name="services">The encoded service codes reaching native code.</param>
    /// <param name="blocks">The encoded block-list elements reaching native code.</param>
    /// <param name="data">The write data reaching native code.</param>
    /// <returns>The configured reply, failure or session-invalidation outcome.</returns>
    private async Task<NfcFeliCaResponse> FeliCaAsync(bool write, ImmutableArray<ImmutableArray<byte>> services,
      ImmutableArray<ImmutableArray<byte>> blocks, byte[] data) {
      NativeCalls++;
      FeliCaCommands.Add((write, [.. services.Select(item => item.ToArray())], [.. blocks.Select(item => item.ToArray())], data));
      WriteEntered.TrySetResult();
      if (BlockFeliCa) throw new NfcConnectionException(await reader.Ended.Task.ConfigureAwait(false));
      if (FeliCaError is { } error) throw new NfcConnectionException(error);
      return FeliCaResponse ?? new(0, 0, write ? [] : [.. new byte[16 * blocks.Length]]);
    }
    /// <summary>Gets or sets whether Core NFC reported this candidate as a MIFARE Ultralight-family tag.</summary>
    public bool SupportsMifareUltralight { get; set; }
    /// <summary>Gets or sets the native MIFARE reply; null models a completion without response data.</summary>
    internal byte[]? MifareResponse { get; set; } = [0x0A];
    /// <summary>Gets or sets the native transport failure returned after a MIFARE command was transmitted.</summary>
    internal NfcError? MifareError { get; set; }
    /// <summary>Gets or sets whether MIFARE commands remain pending until actual session invalidation.</summary>
    internal bool BlockMifare { get; set; }
    /// <summary>Gets MIFARE command packets actually submitted to native code.</summary>
    internal List<byte[]> MifareCommands { get; } = [];
    /// <inheritdoc />
    public async Task<ImmutableArray<byte>?> SendMifareCommandAsync(ImmutableArray<byte> command) {
      NativeCalls++;
      MifareCommands.Add(command.ToArray());
      WriteEntered.TrySetResult();
      if (BlockMifare) throw new NfcConnectionException(await reader.Ended.Task.ConfigureAwait(false));
      if (MifareError is { } error) throw new NfcConnectionException(error);
      return MifareResponse is null ? null : [.. MifareResponse];
    }
  }
}
