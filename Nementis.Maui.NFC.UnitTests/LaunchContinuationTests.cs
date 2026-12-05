using System.Collections.Immutable;
using Microsoft.Extensions.DependencyInjection;
using Nementis.Maui.NFC.AndroidExtensions;
using Nementis.Maui.NFC.Configuration;
using Nementis.Maui.NFC.Platforms.Android;
using Nementis.Maui.NFC.Platforms.iOS;

namespace Nementis.Maui.NFC.Tests;

/// <summary>
///   Exercises <see cref="INfcLaunchEntryService.ContinueWithTagAsync"/> through the production coordinator, iOS
///   provider and Android dispatch router with fake native boundaries; no physical RF evidence is claimed.
/// </summary>
public sealed class LaunchContinuationTests {
  private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);
  private const string Uri = "https://example.com/launch/42";

  /// <summary>Matches the retapped tag whose live message equals the delivered one and returns the owned session.</summary>
  /// <returns>Completion of the match, ownership and disposal checks.</returns>
  [Fact]
  public async Task IosSameMessageMatchesTheRetappedTag() {
    await using var host = new IosHost();
    var pending = host.Launch.ContinueWithTagAsync(IosEntry(Message("Original")), new());
    var session = await host.Platform.Attached.Task.WaitAsync(Wait);
    host.Api.Last.Detect(new NativeTag());
    var result = await pending.WaitAsync(Wait);

    Assert.True(result.IsSuccess, result.Error?.ReasonCode);
    await using var continuation = result.Value;
    Assert.Same(session, continuation.Session);
    Assert.True(continuation.Tag.IsValid);
    Assert.Equal(NfcSessionState.Active, continuation.Session.State);
    Assert.Equal(NfcDiscoveryMode.Ndef, continuation.Session.EffectiveOptions.Requested.Mode);
    Assert.Single(host.Api.Readers);
    Assert.Empty(host.Api.Last.Restarts);

    await continuation.DisposeAsync();
    await host.Service.WhenIdleAsync();
    Assert.Equal(1, host.Api.Last.Invalidations);
    Assert.False(continuation.Tag.IsValid);
  }

  /// <summary>Rejects a different tag, shows the mismatch text on the same sheet and keeps discovering.</summary>
  /// <param name="custom">The application's mismatch text, or null for the library default.</param>
  /// <returns>Completion of the reject, prompt and retry checks.</returns>
  [Theory]
  [InlineData(null)]
  [InlineData("Wrong tag: tap the poster again.")]
  public async Task IosMismatchRestartsPollingWithTheMismatchMessage(string? custom) {
    await using var host = new IosHost();
    var pending = host.Launch.ContinueWithTagAsync(IosEntry(Message("Original")), new() { MismatchMessage = custom });
    var session = (INfcPromptSession)await host.Platform.Attached.Task.WaitAsync(Wait);
    var prompts = new List<string>();
    session.PromptUpdated += (_, args) => prompts.Add(args.Message);
    var other = new NativeTag { Message = Message("Other") };
    host.Api.Last.Detect(other);
    await host.Api.Last.WaitForRestartAsync();
    host.Api.Last.Detect(new NativeTag());
    var result = await pending.WaitAsync(Wait);

    Assert.True(result.IsSuccess, result.Error?.ReasonCode);
    await using var continuation = result.Value;
    var expected = custom ?? NfcLaunchContinuationOptions.DefaultMismatchMessage;
    Assert.Equal([expected], host.Api.Last.Restarts);
    Assert.Equal([expected], prompts);
    Assert.Single(host.Api.Readers);
    Assert.Equal(0, host.Api.Last.Invalidations);
  }

  /// <summary>Compares only the first URI record of the live message with the primary URI.</summary>
  /// <returns>Completion of the URI mismatch and match checks.</returns>
  [Fact]
  public async Task IosSamePrimaryUriComparesTheFirstUriRecord() {
    await using var host = new IosHost();
    var entry = NfcLaunchEntry.FromIos(NfcLaunchActivation.Warm, DateTimeOffset.UnixEpoch, null, Uri);
    var pending = host.Launch.ContinueWithTagAsync(entry, new() { Match = NfcLaunchTagMatch.SamePrimaryUri });
    await host.Platform.Attached.Task.WaitAsync(Wait);
    host.Api.Last.Detect(new NativeTag {
      Message = new([NfcNdefRtd.CreateUriRecord("https://example.com/launch/7"), NfcNdefRtd.CreateUriRecord(Uri)])
    });
    await host.Api.Last.WaitForRestartAsync();
    host.Api.Last.Detect(new NativeTag {
      Message = new([NfcNdefRtd.CreateTextRecord("Different text", "en"), NfcNdefRtd.CreateUriRecord(Uri)])
    });
    var result = await pending.WaitAsync(Wait);

    Assert.True(result.IsSuccess, result.Error?.ReasonCode);
    await result.Value.DisposeAsync();
    Assert.Equal([NfcLaunchContinuationOptions.DefaultMismatchMessage], host.Api.Last.Restarts);
  }

  /// <summary>Accepts any newly tapped tag without reading it, even when its live read would fail.</summary>
  /// <returns>Completion of the no-I/O match check.</returns>
  [Fact]
  public async Task IosAnyAcceptsTheTappedTagWithoutReadingIt() {
    await using var host = new IosHost();
    var pending = host.Launch.ContinueWithTagAsync(IosEntry(null), new() { Match = NfcLaunchTagMatch.Any });
    await host.Platform.Attached.Task.WaitAsync(Wait);
    host.Api.Last.Detect(new NativeTag { ReadError = IosNfcErrors.Map("NFCError", 100) });
    var result = await pending.WaitAsync(Wait);

    Assert.True(result.IsSuccess, result.Error?.ReasonCode);
    await result.Value.DisposeAsync();
    Assert.Equal(NfcDiscoveryMode.Ndef, host.Api.CreatedOptions.Single().Mode);
  }

  /// <summary>Resumes with the scanning text when a tag could not be read, then matches the next tag.</summary>
  /// <returns>Completion of the unread-retry check.</returns>
  [Fact]
  public async Task IosReadFailureResumesWithTheScanningText() {
    await using var host = new IosHost();
    var pending = host.Launch.ContinueWithTagAsync(IosEntry(Message("Original")), new());
    var session = await host.Platform.Attached.Task.WaitAsync(Wait);
    host.Api.Last.Detect(new NativeTag { ReadError = new(NfcErrorCode.InvalidData, "ndef.read.invalid") });
    await host.Api.Last.WaitForRestartAsync();
    host.Api.Last.Detect(new NativeTag());
    var result = await pending.WaitAsync(Wait);

    Assert.True(result.IsSuccess, result.Error?.ReasonCode);
    await result.Value.DisposeAsync();
    Assert.Equal([session.EffectiveOptions.Prompt.Scanning!], host.Api.Last.Restarts);
  }

  /// <summary>Reports the tag loss when Core NFC ends the whole session because the tag left during verification.</summary>
  /// <returns>Completion of the tag-loss propagation check.</returns>
  [Fact]
  public async Task IosTagLossEndsTheContinuationWithTheReadError() {
    await using var host = new IosHost();
    var pending = host.Launch.ContinueWithTagAsync(IosEntry(Message("Original")), new());
    await host.Platform.Attached.Task.WaitAsync(Wait);
    host.Api.Last.Detect(new NativeTag { ReadError = IosNfcErrors.Map("NFCError", 100) });
    var result = await pending.WaitAsync(Wait);

    Assert.False(result.IsSuccess);
    Assert.Equal((NfcErrorCode.TagLost, "ios.native.tagLost"), (result.Error!.Code, result.Error.ReasonCode));
    Assert.Equal(1, host.Api.Last.Invalidations);
    Assert.Empty(host.Api.Last.Restarts);
  }

  /// <summary>Passes the continuation prompt to the native sheet.</summary>
  /// <returns>Completion of the prompt propagation check.</returns>
  [Fact]
  public async Task IosUsesTheContinuationPrompt() {
    await using var host = new IosHost();
    var options = new NfcLaunchContinuationOptions { Prompt = new("Tap the poster again.", null, null, null, null) };
    var pending = host.Launch.ContinueWithTagAsync(IosEntry(Message("Original")), options);
    await host.Platform.Attached.Task.WaitAsync(Wait);
    host.Api.Last.Detect(new NativeTag());
    var result = await pending.WaitAsync(Wait);

    Assert.True(result.IsSuccess, result.Error?.ReasonCode);
    await result.Value.DisposeAsync();
    Assert.Equal("Tap the poster again.", result.Value.Session.EffectiveOptions.Prompt.Scanning);
    Assert.Equal("Tap the poster again.", host.Api.CreatedAlertMessages.Single());
  }

  /// <summary>Times out without a matching tag and stops the session it started.</summary>
  /// <returns>Completion of the timeout and cleanup checks.</returns>
  [Fact]
  public async Task IosTimeoutStopsTheSession() {
    await using var host = new IosHost();
    var result = await host.Launch.ContinueWithTagAsync(IosEntry(Message("Original")),
      new() { Timeout = TimeSpan.FromMilliseconds(100) }).WaitAsync(Wait);

    Assert.False(result.IsSuccess);
    Assert.Equal(NfcErrorCode.Timeout, result.Error!.Code);
    Assert.Equal(NfcLaunchContinuationRunner.TimeoutReason, result.Error.ReasonCode);
    await host.Service.WhenIdleAsync();
    Assert.Equal(1, host.Api.Last.Invalidations);
    Assert.True((await host.Service.StartSessionAsync(new())).IsSuccess);
  }

  /// <summary>Returns a cancelled outcome when the caller cancels the wait, and stops the session.</summary>
  /// <returns>Completion of the cancellation and cleanup checks.</returns>
  [Fact]
  public async Task IosCancellationStopsTheSession() {
    await using var host = new IosHost();
    using var cancellation = new CancellationTokenSource();
    var pending = host.Launch.ContinueWithTagAsync(IosEntry(Message("Original")), new(), cancellation.Token);
    await host.Platform.Attached.Task.WaitAsync(Wait);
    await cancellation.CancelAsync();
    var result = await pending.WaitAsync(Wait);

    Assert.False(result.IsSuccess);
    Assert.Equal(NfcErrorCode.Cancelled, result.Error!.Code);
    await host.Service.WhenIdleAsync();
    Assert.Equal(1, host.Api.Last.Invalidations);
  }

  /// <summary>Reports the native session end, such as the user closing the sheet, as the continuation failure.</summary>
  /// <returns>Completion of the session-end propagation check.</returns>
  [Fact]
  public async Task IosSheetDismissalEndsTheContinuation() {
    await using var host = new IosHost();
    var pending = host.Launch.ContinueWithTagAsync(IosEntry(Message("Original")), new());
    await host.Platform.Attached.Task.WaitAsync(Wait);
    host.Api.Last.End(200);
    var result = await pending.WaitAsync(Wait);

    Assert.False(result.IsSuccess);
    Assert.Equal(NfcErrorCode.Cancelled, result.Error!.Code);
    Assert.Equal("ios.session.userCancelled", result.Error.ReasonCode);
  }

  /// <summary>Returns Busy while another session is active and leaves that session untouched.</summary>
  /// <returns>Completion of the single-session arbitration check.</returns>
  [Fact]
  public async Task AnotherActiveSessionProducesBusy() {
    await using var host = new IosHost();
    var active = await host.Service.StartSessionAsync(new());
    Assert.True(active.IsSuccess);
    var result = await host.Launch.ContinueWithTagAsync(IosEntry(Message("Original")), new()).WaitAsync(Wait);

    Assert.Equal(NfcErrorCode.Busy, result.Error?.Code);
    Assert.Equal(NfcSessionState.Active, active.Value.State);
    Assert.Single(host.Api.Readers);
    Assert.False(host.Platform.Attached.Task.IsCompleted);
  }

  /// <summary>Fails with InvalidData, before starting a session, when the entry lacks the data required by the match.</summary>
  /// <param name="match">The requested match.</param>
  /// <param name="reason">The expected reason code.</param>
  /// <returns>Completion of the precheck.</returns>
  [Theory]
  [InlineData(NfcLaunchTagMatch.SameMessage, NfcLaunchContinuationRunner.MessageMissingReason)]
  [InlineData(NfcLaunchTagMatch.SamePrimaryUri, NfcLaunchContinuationRunner.PrimaryUriMissingReason)]
  public async Task MissingEntryDataFailsWithoutStartingASession(NfcLaunchTagMatch match, string reason) {
    await using var host = new IosHost();
    var result = await host.Launch.ContinueWithTagAsync(IosEntry(null), new() { Match = match });

    Assert.Equal(NfcErrorCode.InvalidData, result.Error?.Code);
    Assert.Equal(reason, result.Error?.ReasonCode);
    Assert.Empty(host.Api.Readers);
  }

  /// <summary>Rejects invalid arguments synchronously, before any session is started.</summary>
  /// <returns>Completion of the argument checks.</returns>
  [Fact]
  public async Task InvalidArgumentsThrow() {
    await using var host = new IosHost();
    var entry = IosEntry(Message("Original"));
    Assert.Throws<ArgumentNullException>(Start(null!, new()));
    Assert.Throws<ArgumentNullException>(Start(entry, null!));
    Assert.Throws<ArgumentOutOfRangeException>(Start(entry, new() { Match = (NfcLaunchTagMatch)42 }));
    Assert.Throws<ArgumentOutOfRangeException>(Start(entry, new() { Timeout = TimeSpan.Zero }));
    Assert.Throws<ArgumentOutOfRangeException>(Start(entry, new() { Timeout = TimeSpan.FromMilliseconds(-2) }));
    Assert.Throws<ArgumentOutOfRangeException>(Start(entry,
      new() { Timeout = TimeSpan.FromMilliseconds(uint.MaxValue) }));
    Assert.Throws<ArgumentException>(Start(entry, new() { MismatchMessage = " " }));
    Assert.Empty(host.Api.Readers);

    Action Start(NfcLaunchEntry value, NfcLaunchContinuationOptions options) =>
      () => _ = host.Launch.ContinueWithTagAsync(value, options);
  }

  /// <summary>Reports the same configuration failures as TakePendingAsync when launch entries are unavailable.</summary>
  /// <returns>Completion of the not-enabled and not-implemented checks.</returns>
  [Fact]
  public async Task UnavailableLaunchEntriesFailWithoutStartingASession() {
    var dispatcher = new NfcEventDispatcher();
    var operations = new NfcOperationExecutor(dispatcher, []);
    var entry = IosEntry(Message("Original"));
    var disabled = new NfcLaunchEntryService(null, NfcLaunchEntryCapabilities.Ios(false), () => null, dispatcher,
      operations, new(() => throw new InvalidOperationException("No session may be started.")));
    var unimplemented = new NfcLaunchEntryService(null, NfcLaunchEntryCapabilities.NotImplemented, () => null,
      dispatcher, operations);
    var noSessions = new NfcLaunchEntryService(new(), NfcLaunchEntryCapabilities.Ios(true), () => null, dispatcher,
      operations);

    var notEnabled = await disabled.ContinueWithTagAsync(entry, new());
    var notImplemented = await unimplemented.ContinueWithTagAsync(entry, new());
    var withoutSessions = await noSessions.ContinueWithTagAsync(entry, new());

    Assert.Equal((NfcErrorCode.Configuration, NfcLaunchEntryCapabilities.NotEnabledReason),
      (notEnabled.Error!.Code, notEnabled.Error.ReasonCode));
    Assert.Equal((NfcErrorCode.Unsupported, NfcLaunchEntryCapabilities.NotImplementedReason),
      (notImplemented.Error!.Code, notImplemented.Error.ReasonCode));
    Assert.Equal((NfcErrorCode.Unsupported, NfcLaunchEntryCapabilities.NotImplementedReason),
      (withoutSessions.Error!.Code, withoutSessions.Error.ReasonCode));
  }

  /// <summary>Reports that an iOS continuation always needs another tap.</summary>
  /// <param name="launchEntry">Whether the host opted in to launch entries.</param>
  [Theory]
  [InlineData(true)]
  [InlineData(false)]
  public void IosReportsTheRetapLimitation(bool launchEntry) {
    var diagnostics = new IosNfcProvider(new ReaderApi(), launchEntry).Capabilities.Diagnostics;
    Assert.Contains(diagnostics, item => item.Code == NfcLaunchEntryCapabilities.IosContinuationRequiresRetapReason
      && item.Kind == NfcCapabilityDiagnosticKind.Limitation && item.Feature == NfcFeature.LaunchEntry);
  }

  /// <summary>Publishes the retained handle without a tap and verifies its live message once.</summary>
  /// <returns>Completion of the reuse check.</returns>
  [Fact]
  public async Task AndroidReusesTheRetainedTagWithoutAnotherTap() {
    var entry = AndroidEntry(Message("Original"), [4, 5, 6, 7], retained: true);
    FakeTag? retained = null;
    await using var host = new AndroidHost((session, _) => retained = new(session.Id, entry.Snapshot!, Message("Original")));
    var result = await host.Launch.ContinueWithTagAsync(entry, new()).WaitAsync(Wait);

    Assert.True(result.IsSuccess, result.Error?.ReasonCode);
    await using var continuation = result.Value;
    Assert.Same(retained, continuation.Tag);
    Assert.Equal(1, retained!.Reads);
    var activation = Assert.Single(host.Dispatch.Activations);
    Assert.Equal(NfcBackend.AndroidForegroundDispatch, continuation.Session.EffectiveOptions.Backend);
    Assert.Equal(NfcDiscoveryMode.Ndef, continuation.Session.EffectiveOptions.Requested.Mode);
    Assert.Equal(new AndroidNfcDispatchOptions(), activation.Options);

    await continuation.DisposeAsync();
    await host.Service.WhenIdleAsync();
    Assert.Contains("dispatch.disable", host.Calls);
    Assert.False(retained.IsValid);
  }

  /// <summary>Falls back to waiting for a matching tap when the retained tag has left the field.</summary>
  /// <returns>Completion of the fallback check.</returns>
  [Fact]
  public async Task AndroidFallsBackToATapWhenTheRetainedTagLeftTheField() {
    var entry = AndroidEntry(Message("Original"), [4, 5, 6, 7], retained: true);
    FakeTag? retained = null;
    await using var host = new AndroidHost((session, _) => retained = new(session.Id, entry.Snapshot!, null,
      new(NfcErrorCode.TagLost, "android.tag.lost")));
    var pending = host.Launch.ContinueWithTagAsync(entry, new());
    var session = await host.Platform.Attached.Task.WaitAsync(Wait);
    await retained!.Ended.Task.WaitAsync(Wait);
    var tapped = new FakeTag(session.Id, Snapshot([4, 5, 6, 7], Message("Original")), Message("Original"));
    host.Tap(tapped);
    var result = await pending.WaitAsync(Wait);

    Assert.True(result.IsSuccess, result.Error?.ReasonCode);
    await result.Value.DisposeAsync();
    Assert.Same(tapped, result.Value.Tag);
    Assert.Equal(1, retained.Reads);
    Assert.Single(host.Dispatch.Activations);
  }

  /// <summary>Waits for a tap when no handle was retained, rejecting a different identifier and accepting the same one.</summary>
  /// <returns>Completion of the identifier criterion checks.</returns>
  [Fact]
  public async Task AndroidSameIdentifierRejectsADifferentTag() {
    var entry = AndroidEntry(Message("Original"), [4, 5, 6, 7], retained: false);
    var published = false;
    await using var host = new AndroidHost((_, _) => {
      published = true;
      return null;
    });
    var options = new AndroidNfcLaunchContinuationOptions { Match = NfcLaunchTagMatch.Any, SameIdentifier = true };
    var pending = host.Launch.ContinueWithTagAsync(entry, options);
    var session = await host.Platform.Attached.Task.WaitAsync(Wait);
    var prompts = new List<string>();
    ((INfcPromptSession)session).PromptUpdated += (_, args) => prompts.Add(args.Message);
    var different = new FakeTag(session.Id, Snapshot([9, 9], null), null);
    host.Tap(different);
    await different.Ended.Task.WaitAsync(Wait);
    var same = new FakeTag(session.Id, Snapshot([4, 5, 6, 7], null), null);
    host.Tap(same);
    var result = await pending.WaitAsync(Wait);

    Assert.True(result.IsSuccess, result.Error?.ReasonCode);
    await result.Value.DisposeAsync();
    Assert.False(published);
    Assert.Same(same, result.Value.Tag);
    Assert.Equal(0, same.Reads);
    Assert.Equal(NfcDiscoveryMode.Tag, session.EffectiveOptions.Requested.Mode);
    Assert.Equal([NfcLaunchContinuationOptions.DefaultMismatchMessage], prompts);
  }

  /// <summary>Rejects a retapped tag with a different message on Android and keeps waiting.</summary>
  /// <returns>Completion of the Android mismatch check.</returns>
  [Fact]
  public async Task AndroidMismatchKeepsWaiting() {
    var entry = AndroidEntry(Message("Original"), [4, 5, 6, 7], retained: false);
    await using var host = new AndroidHost((_, _) => null);
    var pending = host.Launch.ContinueWithTagAsync(entry, new() { MismatchMessage = "Not this one." });
    var session = await host.Platform.Attached.Task.WaitAsync(Wait);
    var other = new FakeTag(session.Id, Snapshot([4, 5, 6, 7], Message("Other")), Message("Other"));
    host.Tap(other);
    await other.Ended.Task.WaitAsync(Wait);
    Assert.False(pending.IsCompleted);
    var same = new FakeTag(session.Id, Snapshot([1, 1], Message("Original")), Message("Original"));
    host.Tap(same);
    var result = await pending.WaitAsync(Wait);

    Assert.True(result.IsSuccess, result.Error?.ReasonCode);
    await result.Value.DisposeAsync();
    Assert.Same(same, result.Value.Tag);
  }

  /// <summary>Times out on Android without a matching tag and stops the dispatch session.</summary>
  /// <returns>Completion of the Android timeout check.</returns>
  [Fact]
  public async Task AndroidTimeoutStopsTheSession() {
    var entry = AndroidEntry(Message("Original"), [4, 5, 6, 7], retained: false);
    await using var host = new AndroidHost((_, _) => null);
    var result = await host.Launch.ContinueWithTagAsync(entry,
      new() { Timeout = TimeSpan.FromMilliseconds(100) }).WaitAsync(Wait);

    Assert.Equal(NfcErrorCode.Timeout, result.Error?.Code);
    Assert.Equal(NfcLaunchContinuationRunner.TimeoutReason, result.Error?.ReasonCode);
    await host.Service.WhenIdleAsync();
    Assert.Contains("dispatch.disable", host.Calls);
  }

  /// <summary>Returns a cancelled outcome on Android and stops the dispatch session.</summary>
  /// <returns>Completion of the Android cancellation check.</returns>
  [Fact]
  public async Task AndroidCancellationStopsTheSession() {
    var entry = AndroidEntry(Message("Original"), [4, 5, 6, 7], retained: false);
    await using var host = new AndroidHost((_, _) => null);
    using var cancellation = new CancellationTokenSource();
    var pending = host.Launch.ContinueWithTagAsync(entry, new(), cancellation.Token);
    await host.Platform.Attached.Task.WaitAsync(Wait);
    await cancellation.CancelAsync();
    var result = await pending.WaitAsync(Wait);

    Assert.Equal(NfcErrorCode.Cancelled, result.Error?.Code);
    await host.Service.WhenIdleAsync();
    Assert.Contains("dispatch.disable", host.Calls);
  }

  /// <summary>Requires an entry identifier for the identifier criterion before starting a session.</summary>
  /// <returns>Completion of the identifier precheck.</returns>
  [Fact]
  public async Task AndroidSameIdentifierRequiresAnEntryIdentifier() {
    var entry = AndroidEntry(Message("Original"), [], retained: true);
    await using var host = new AndroidHost((_, _) => null);
    var result = await host.Launch.ContinueWithTagAsync(entry, new AndroidNfcLaunchContinuationOptions {
      SameIdentifier = true
    });

    Assert.Equal(NfcErrorCode.InvalidData, result.Error?.Code);
    Assert.Equal(NfcLaunchContinuationRunner.IdentifierMissingReason, result.Error?.ReasonCode);
    Assert.Empty(host.Dispatch.Activations);
  }

  /// <summary>Plans a foreground-dispatch session, in Tag mode only for <see cref="NfcLaunchTagMatch.Any"/>.</summary>
  /// <param name="match">The requested match.</param>
  /// <param name="mode">The expected discovery mode.</param>
  [Theory]
  [InlineData(NfcLaunchTagMatch.SameMessage, NfcDiscoveryMode.Ndef)]
  [InlineData(NfcLaunchTagMatch.SamePrimaryUri, NfcDiscoveryMode.Ndef)]
  [InlineData(NfcLaunchTagMatch.Any, NfcDiscoveryMode.Tag)]
  public void AndroidPlanUsesForegroundDispatch(NfcLaunchTagMatch match, NfcDiscoveryMode mode) {
    var prompt = new NfcScanPrompt("Tap again.", null, null, null, null);
    var portable = AndroidLaunchContinuationPlanning.Plan(new() { Match = match, Prompt = prompt });
    var android = AndroidLaunchContinuationPlanning.Plan(new AndroidNfcLaunchContinuationOptions {
      Match = match,
      SameIdentifier = true
    });

    var scan = Assert.IsType<AndroidNfcScanOptions>(portable.Scan);
    Assert.Equal(NfcBackend.AndroidForegroundDispatch, scan.Backend);
    Assert.Equal(new AndroidNfcDispatchOptions(), scan.Dispatch);
    Assert.Equal(mode, scan.Mode);
    Assert.Same(prompt, scan.Prompt);
    Assert.False(portable.SameIdentifier);
    Assert.True(android.SameIdentifier);
  }

  /// <summary>Retains the native handle with a consumed entry and hands it out once.</summary>
  [Fact]
  public void BufferHandsOutTheRetainedHandleOnce() {
    var buffer = new NfcLaunchEntryBuffer();
    var owner = new object();
    var native = new object();
    var entry = AndroidEntry(Message("Original"), [4, 5, 6, 7], retained: true);
    buffer.Buffer(owner, NfcLaunchSlot.ForEntry(entry, native));

    Assert.Null(buffer.TryTakeRetained(entry.Id));
    Assert.Same(entry, buffer.TakePreferred(owner)?.Entry);
    Assert.Null(buffer.TryTakeRetained(Guid.NewGuid()));
    Assert.Same(native, buffer.TryTakeRetained(entry.Id));
    Assert.Null(buffer.TryTakeRetained(entry.Id));
  }

  /// <summary>Drops the retained handle when the owner is discarded, replaced, or the entry cannot continue.</summary>
  [Fact]
  public void BufferDropsTheRetainedHandle() {
    var buffer = new NfcLaunchEntryBuffer();
    var owner = new object();
    var first = AndroidEntry(Message("Original"), [4, 5, 6, 7], retained: true);
    buffer.Buffer(owner, NfcLaunchSlot.ForEntry(first, new object()));
    buffer.TakePreferred(owner);
    buffer.Discard(owner);
    Assert.Null(buffer.TryTakeRetained(first.Id));

    var replaced = AndroidEntry(Message("Original"), [4, 5, 6, 7], retained: true);
    buffer.Buffer(owner, NfcLaunchSlot.ForEntry(replaced, new object()));
    buffer.TakePreferred(owner);
    var unretained = AndroidEntry(Message("Original"), [4, 5, 6, 7], retained: false);
    buffer.Buffer(owner, NfcLaunchSlot.ForEntry(unretained, new object()));
    buffer.TakePreferred(owner);
    Assert.Null(buffer.TryTakeRetained(replaced.Id));
    Assert.Null(buffer.TryTakeRetained(unretained.Id));
  }

  /// <summary>Reads a reused handle once for <see cref="NfcLaunchTagMatch.Any"/> to prove the tag is still in the field.</summary>
  /// <returns>Completion of the presence check.</returns>
  [Fact]
  public async Task AndroidAnyReadsTheReusedHandleOnce() {
    var entry = AndroidEntry(Message("Original"), [4, 5, 6, 7], retained: true);
    FakeTag? retained = null;
    await using var host = new AndroidHost((session, _) => retained = new(session.Id, entry.Snapshot!, Message("Changed")));
    var result = await host.Launch.ContinueWithTagAsync(entry, new() { Match = NfcLaunchTagMatch.Any }).WaitAsync(Wait);

    Assert.True(result.IsSuccess, result.Error?.ReasonCode);
    await result.Value.DisposeAsync();
    Assert.Same(retained, result.Value.Tag);
    Assert.Equal(1, retained!.Reads);
  }

  /// <summary>A tag without the NDEF protocol satisfies only <see cref="NfcLaunchTagMatch.Any"/>, even when reused.</summary>
  /// <returns>Completion of the non-NDEF checks.</returns>
  [Fact]
  public async Task TagsWithoutNdefMatchOnlyAny() {
    var entry = AndroidEntry(Message("Original"), [4, 5, 6, 7], retained: true);
    FakeTag? retained = null;
    await using (var reuse = new AndroidHost((session, _) => retained = new(session.Id, entry.Snapshot!, null, ndef: false))) {
      var any = await reuse.Launch.ContinueWithTagAsync(entry, new() { Match = NfcLaunchTagMatch.Any }).WaitAsync(Wait);
      Assert.True(any.IsSuccess, any.Error?.ReasonCode);
      await any.Value.DisposeAsync();
      Assert.Same(retained, any.Value.Tag);
    }

    var waiting = AndroidEntry(Message("Original"), [4, 5, 6, 7], retained: false);
    await using var host = new AndroidHost((_, _) => null);
    var pending = host.Launch.ContinueWithTagAsync(waiting, new());
    var session = await host.Platform.Attached.Task.WaitAsync(Wait);
    var plain = new FakeTag(session.Id, Snapshot([4, 5, 6, 7], null), null, ndef: false);
    host.Tap(plain);
    await plain.Ended.Task.WaitAsync(Wait);
    Assert.False(pending.IsCompleted);
    var same = new FakeTag(session.Id, Snapshot([4, 5, 6, 7], Message("Original")), Message("Original"));
    host.Tap(same);
    var result = await pending.WaitAsync(Wait);

    Assert.True(result.IsSuccess, result.Error?.ReasonCode);
    await result.Value.DisposeAsync();
    Assert.Same(same, result.Value.Tag);
  }

  /// <summary>A session that ended before it was watched fails the continuation and reports an unconfirmed cleanup.</summary>
  /// <returns>Completion of the end and cleanup checks.</returns>
  [Fact]
  public async Task SessionEndedBeforeWatchingReportsTheCleanupFailure() {
    var session = new ScriptedSession { State = NfcSessionState.Stopped, FailDispose = true };

    var result = await RunAsync(session, IosEntry(Message("Original"))).WaitAsync(Wait);

    Assert.Equal(NfcErrorCode.SessionEnded, result.Error?.Code);
    Assert.Equal(NfcLaunchContinuationRunner.CleanupFailedReason, result.Effects.CleanupError?.ReasonCode);
    Assert.Equal(1, session.Disposals);
  }

  /// <summary>An unexpected failure while verifying a tag disposes the session before it propagates.</summary>
  /// <returns>Completion of the disposal check.</returns>
  [Fact]
  public async Task UnexpectedVerificationFailureDisposesTheSession() {
    var session = new ScriptedSession();
    var pending = RunAsync(session, IosEntry(Message("Original")));
    session.Discover(new ThrowingTag(session.Id));

    await Assert.ThrowsAsync<InvalidOperationException>(() => pending.WaitAsync(Wait));
    Assert.Equal(1, session.Disposals);
  }

  /// <summary>Runs the shared continuation directly over a scripted session with the iOS adapter.</summary>
  /// <param name="session">The session returned by the scripted service.</param>
  /// <param name="entry">The consumed entry.</param>
  /// <returns>The continuation result.</returns>
  private static Task<NfcResult<INfcLaunchContinuation>> RunAsync(ScriptedSession session, NfcLaunchEntry entry) =>
    NfcLaunchContinuationRunner.RunAsync(NfcOperationContext.Create(), new ScriptedService(session),
      new InlineDispatcher(), NfcDefaultLaunchContinuationPlatform.Instance, entry, new(), CancellationToken.None);

  /// <summary>Creates a one-record text message.</summary>
  /// <param name="text">The record text.</param>
  /// <returns>The message.</returns>
  private static NfcNdefMessage Message(string text) => new([NfcNdefRtd.CreateTextRecord(text, "en")]);

  /// <summary>Creates an iOS background tag reading entry.</summary>
  /// <param name="message">The delivered message, or null.</param>
  /// <returns>The entry without snapshot.</returns>
  private static NfcLaunchEntry IosEntry(NfcNdefMessage? message) =>
    NfcLaunchEntry.FromIos(NfcLaunchActivation.Cold, DateTimeOffset.UnixEpoch, message, null);

  /// <summary>Creates an Android NDEF-discovered entry.</summary>
  /// <param name="message">The delivered message.</param>
  /// <param name="identifier">The tag identifier.</param>
  /// <param name="retained">Whether the native handle was retained.</param>
  /// <returns>The entry with its snapshot.</returns>
  private static NfcLaunchEntry AndroidEntry(NfcNdefMessage message, byte[] identifier, bool retained) =>
    NfcLaunchEntry.FromAndroid(NfcLaunchSource.AndroidNdefDiscovered, NfcLaunchActivation.Cold,
      DateTimeOffset.UnixEpoch, message, Snapshot(identifier, message), retained);

  /// <summary>Creates an NDEF-supported Android snapshot with cached data.</summary>
  /// <param name="identifier">The tag identifier.</param>
  /// <param name="message">The cached message, or null.</param>
  /// <returns>The snapshot.</returns>
  private static NfcTagSnapshot Snapshot(byte[] identifier, NfcNdefMessage? message) =>
    new(identifier, ["android.nfc.tech.Ndef"], [],
      new(NfcNdefSupport.Supported, true, 1024, null, NfcDataProvenance.Cached),
      new(NfcDataProvenance.Cached, message));

  /// <summary>Signals when the continuation attached to its session and optionally publishes a retained tag.</summary>
  /// <param name="plan">The platform planner under test.</param>
  /// <param name="publish">Publishes the retained tag, or returns false when the user must tap.</param>
  private sealed class Platform(Func<NfcLaunchContinuationOptions, NfcLaunchContinuationPlan> plan,
    Func<INfcScanSession, NfcLaunchEntry, bool> publish) : INfcLaunchContinuationPlatform {
    /// <summary>Gets the session once the continuation is watching it.</summary>
    internal TaskCompletionSource<INfcScanSession> Attached { get; } =
      new(TaskCreationOptions.RunContinuationsAsynchronously);
    /// <inheritdoc />
    public NfcLaunchContinuationPlan Plan(NfcLaunchContinuationOptions options) => plan(options);
    /// <inheritdoc />
    public bool TryPublishRetained(INfcScanSession session, NfcLaunchEntry entry) {
      var published = publish(session, entry);
      Attached.TrySetResult(session);
      return published;
    }
  }

  /// <summary>Hosts the production coordinator and iOS provider with a fake Core NFC boundary.</summary>
  private sealed class IosHost : IAsyncDisposable {
    private readonly ServiceProvider _container;
    /// <summary>Gets the fake Core NFC boundary.</summary>
    internal ReaderApi Api { get; } = new();
    /// <summary>Gets the production iOS adapter, which never retains a tag.</summary>
    internal Platform Platform { get; } = new(NfcDefaultLaunchContinuationPlatform.Instance.Plan,
      NfcDefaultLaunchContinuationPlatform.Instance.TryPublishRetained);
    /// <summary>Gets the real coordinator.</summary>
    internal NfcCoordinator Service => _container.GetRequiredService<NfcCoordinator>();
    /// <summary>Gets the launch-entry service under test.</summary>
    internal NfcLaunchEntryService Launch { get; }
    /// <summary>Registers the iOS provider through the production DI extension.</summary>
    internal IosHost() {
      var services = new ServiceCollection();
      services.AddSingleton<INfcPlatformProvider>(new IosNfcProvider(Api, true));
      services.AddNfc();
      _container = services.BuildServiceProvider();
      Launch = CreateLaunch(_container, NfcLaunchEntryCapabilities.Ios(true), Platform);
    }
    /// <inheritdoc />
    public ValueTask DisposeAsync() => _container.DisposeAsync();
  }

  /// <summary>Hosts the production coordinator and Android dispatch router with fake native adapters.</summary>
  private sealed class AndroidHost : IAsyncDisposable {
    private readonly ServiceProvider _container;
    /// <summary>Gets chronological native registration calls.</summary>
    internal List<string> Calls { get; } = [];
    /// <summary>Gets the dispatch registration recorder.</summary>
    internal RecordingDispatch Dispatch { get; }
    /// <summary>Gets the platform adapter, publishing the retained tag through the dispatch activation.</summary>
    internal Platform Platform { get; }
    /// <summary>Gets the real coordinator.</summary>
    internal NfcCoordinator Service => _container.GetRequiredService<NfcCoordinator>();
    /// <summary>Gets the launch-entry service under test.</summary>
    internal NfcLaunchEntryService Launch { get; }
    private NfcLifecycle Lifecycle => _container.GetRequiredService<NfcLifecycle>();
    /// <summary>Gets a synthetic resumed owner.</summary>
    private NfcOwner Owner { get; } = new(new object());
    /// <summary>Registers the Android provider and a retained-tag publisher.</summary>
    /// <param name="retain">Creates the retained tag for the session, or null when no handle is retained.</param>
    internal AndroidHost(Func<INfcScanSession, NfcLaunchEntry, FakeTag?> retain) {
      Dispatch = new(Calls);
      Platform = new(AndroidLaunchContinuationPlanning.Plan, (session, entry) => {
        if (!entry.CanContinueWithTag || retain(session, entry) is not { } tag) return false;
        Tap(tag);
        return true;
      });
      var services = new ServiceCollection();
      services.AddSingleton<INfcPlatformProvider>(new AndroidReaderModeProvider(new UnusedReader(), Dispatch));
      services.AddNfc();
      _container = services.BuildServiceProvider();
      Lifecycle.Created(Owner);
      Lifecycle.Resumed(Owner);
      Launch = CreateLaunch(_container, NfcLaunchEntryCapabilities.Android(true), Platform);
    }
    /// <summary>Publishes a discovered tag into the latest dispatch activation, like a tap or the retained handle.</summary>
    /// <param name="tag">The discovered tag.</param>
    internal void Tap(NfcDiscoveredTag tag) => Dispatch.Activations[^1].Activation.DiscoverNative!(tag);
    /// <inheritdoc />
    public ValueTask DisposeAsync() => _container.DisposeAsync();
  }

  /// <summary>Creates the launch-entry service over the container's dispatcher, executor and coordinator.</summary>
  /// <param name="container">The production container.</param>
  /// <param name="capability">The reported capability.</param>
  /// <param name="platform">The platform adapter.</param>
  /// <returns>The service under test.</returns>
  private static NfcLaunchEntryService CreateLaunch(ServiceProvider container, NfcFeatureCapability capability,
    INfcLaunchContinuationPlatform platform) =>
    new(new NfcLaunchEntryBuffer(), capability, () => null, container.GetRequiredService<INfcEventDispatcher>(),
      container.GetRequiredService<NfcOperationExecutor>(), new(container.GetRequiredService<INfcService>, platform));

  /// <summary>A reader-mode adapter that the continuation must never use.</summary>
  private sealed class UnusedReader : IAndroidReaderModeAdapter {
    /// <inheritdoc />
    public NfcFeatureCapability DiscoveryCapability { get; } = new(NfcFeature.Discovery,
      NfcImplementationSupport.Native, NfcAvailability.Ready, "test.reader.boundary");
    /// <inheritdoc />
    public NfcError? Enable(NfcSessionActivation activation, AndroidNfcReaderOptions options) =>
      throw new InvalidOperationException("The continuation must use foreground dispatch.");
    /// <inheritdoc />
    public NfcError? Disable() => null;
  }

  /// <summary>Records dispatch registrations without manufacturing NFC I/O.</summary>
  /// <param name="calls">The chronological native-call record.</param>
  private sealed class RecordingDispatch(List<string> calls) : IAndroidForegroundDispatchAdapter {
    /// <inheritdoc />
    public NfcFeatureCapability DiscoveryCapability { get; } = new(NfcFeature.AndroidForegroundDispatch,
      NfcImplementationSupport.Native, NfcAvailability.Ready, "test.dispatch.boundary");
    /// <inheritdoc />
    public bool IntentLaunchEnabled => true;
    /// <summary>Gets each activation and its exact filters.</summary>
    internal List<(NfcSessionActivation Activation, AndroidNfcDispatchOptions Options)> Activations { get; } = [];
    /// <inheritdoc />
    public NfcError? Enable(NfcSessionActivation activation, AndroidNfcDispatchOptions options) {
      calls.Add("dispatch.enable");
      Activations.Add((activation, options));
      return null;
    }
    /// <inheritdoc />
    public NfcError? Disable(NfcInvalidationReason reason) {
      calls.Add("dispatch.disable");
      return null;
    }
  }

  /// <summary>A discovered tag with a scripted live NDEF read, standing in for an Android tag handle.</summary>
  private sealed class FakeTag : NfcDiscoveredTag {
    private readonly FakeNdef? _ndef;
    /// <summary>Creates the tag.</summary>
    /// <param name="sessionId">The owning session.</param>
    /// <param name="snapshot">The discovery snapshot; the entry's snapshot identifies the retained handle.</param>
    /// <param name="live">The message returned by a live read.</param>
    /// <param name="readError">The live-read failure, or null.</param>
    /// <param name="ndef">Whether the tag exposes the NDEF protocol.</param>
    internal FakeTag(Guid sessionId, NfcTagSnapshot snapshot, NfcNdefMessage? live, NfcError? readError = null,
      bool ndef = true) : base(sessionId, snapshot) {
      _ndef = ndef ? new(this, live, readError) : null;
      Invalidated += (_, _) => Ended.TrySetResult();
    }
    /// <summary>Completes when the tag lifetime ends.</summary>
    internal TaskCompletionSource Ended { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    /// <summary>Gets the number of live reads.</summary>
    internal int Reads => _ndef?.Reads ?? 0;
    /// <inheritdoc />
    public override TProtocol? GetProtocol<TProtocol>() where TProtocol : class => _ndef as TProtocol;
  }

  /// <summary>A discovered tag whose protocol lookup fails unexpectedly.</summary>
  /// <param name="sessionId">The owning session.</param>
  private sealed class ThrowingTag(Guid sessionId) : NfcDiscoveredTag(sessionId, Snapshot([1], null)) {
    /// <inheritdoc />
    public override TProtocol? GetProtocol<TProtocol>() where TProtocol : class =>
      throw new InvalidOperationException("Unexpected protocol failure.");
  }

  /// <summary>Runs dispatcher work inline, so the continuation is watching as soon as it awaits.</summary>
  private sealed class InlineDispatcher : INfcEventDispatcher {
    /// <inheritdoc />
    public Task DispatchAsync(Action notification) {
      notification();
      return Task.CompletedTask;
    }
  }

  /// <summary>Starts the scripted session.</summary>
  /// <param name="session">The session returned by every start.</param>
  private sealed class ScriptedService(ScriptedSession session) : INfcService {
    /// <inheritdoc />
    public NfcCapabilitySnapshot Capabilities => throw new NotSupportedException();
#pragma warning disable CS0067 // The continuation never subscribes to capability changes.
    /// <inheritdoc />
    public event EventHandler<NfcCapabilitiesChangedEventArgs>? CapabilitiesChanged;
#pragma warning restore CS0067
    /// <inheritdoc />
    public Task<NfcResult<INfcScanSession>> StartSessionAsync(NfcScanOptions options,
      CancellationToken cancellationToken = default) =>
      Task.FromResult(NfcResult<INfcScanSession>.Success(NfcOperationContext.Create(session.Id), session));
  }

  /// <summary>A session with a scripted state, discoveries and disposal outcome.</summary>
  private sealed class ScriptedSession : INfcScanSession {
    private int _disposals;
    /// <inheritdoc />
    public Guid Id { get; } = Guid.NewGuid();
    /// <inheritdoc />
    public NfcSessionState State { get; init; } = NfcSessionState.Active;
    /// <summary>Gets whether disposal reports an unconfirmed release.</summary>
    internal bool FailDispose { get; init; }
    /// <summary>Gets the number of disposal requests.</summary>
    internal int Disposals => Volatile.Read(ref _disposals);
    /// <inheritdoc />
    public NfcEffectiveScanOptions EffectiveOptions => throw new NotSupportedException();
#pragma warning disable CS0067 // The scripted session never changes state or invalidates by itself.
    /// <inheritdoc />
    public event EventHandler<NfcSessionStateChangedEventArgs>? StateChanged;
    /// <inheritdoc />
    public event EventHandler<NfcInvalidatedEventArgs>? Invalidated;
#pragma warning restore CS0067
    /// <inheritdoc />
    public event EventHandler<NfcTagDiscoveredEventArgs>? TagDiscovered;
    /// <summary>Raises a discovery.</summary>
    /// <param name="tag">The discovered tag.</param>
    internal void Discover(INfcTag tag) => TagDiscovered?.Invoke(this, new(tag, NfcDiscoveryMode.Ndef, []));
    /// <inheritdoc />
    public Task<NfcResult> StopAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    /// <inheritdoc />
    public Task<NfcResult<NfcEffectiveScanOptions>> ReconfigureAsync(NfcScanOptions options,
      CancellationToken cancellationToken = default) => throw new NotSupportedException();
    /// <inheritdoc />
    public ValueTask DisposeAsync() {
      Interlocked.Increment(ref _disposals);
      return FailDispose ? ValueTask.FromException(new IOException("Release was not confirmed.")) : ValueTask.CompletedTask;
    }
  }

  /// <summary>Returns a scripted live read.</summary>
  /// <param name="tag">The owning tag.</param>
  /// <param name="live">The message returned by a live read.</param>
  /// <param name="readError">The live-read failure, or null.</param>
  private sealed class FakeNdef(FakeTag tag, NfcNdefMessage? live, NfcError? readError) : INfcNdefTag {
    private int _reads;
    /// <summary>Gets the number of live reads.</summary>
    internal int Reads => Volatile.Read(ref _reads);
    /// <inheritdoc />
    public Guid TagId => tag.Id;
    /// <inheritdoc />
    public Task<NfcResult<NfcNdefStatus>> QueryStatusAsync(CancellationToken cancellationToken = default) =>
      throw new NotSupportedException();
    /// <inheritdoc />
    public Task<NfcResult<NfcNdefData>> ReadAsync(CancellationToken cancellationToken = default) {
      Interlocked.Increment(ref _reads);
      var context = NfcOperationContext.Create(tag.SessionId, tag.Id);
      return Task.FromResult(readError is { } error ? NfcResult<NfcNdefData>.Failure(context, error)
        : NfcResult<NfcNdefData>.Success(context, new(NfcDataProvenance.Live, live)));
    }
    /// <inheritdoc />
    public Task<NfcResult> WriteAsync(NfcNdefMessage message, NfcNdefWriteOptions options,
      CancellationToken cancellationToken = default) => throw new NotSupportedException();
  }

  /// <summary>Creates fake Core NFC readers.</summary>
  private sealed class ReaderApi : IIosNfcReaderApi {
    /// <inheritdoc />
    public bool NdefReadingAvailable => true;
    /// <inheritdoc />
    public bool TagReadingAvailable => true;
    /// <inheritdoc />
    public IosNfcHostConfiguration Configuration { get; } = new("Read a test tag.", ["TAG"], ["A000000001"], ["0003"]);
    /// <summary>Gets every created reader.</summary>
    internal List<Reader> Readers { get; } = [];
    /// <summary>Gets the native options of each created reader.</summary>
    internal List<IosExtensions.IosNfcScanOptions> CreatedOptions { get; } = [];
    /// <summary>Gets the initial alert message of each created reader.</summary>
    internal List<string> CreatedAlertMessages { get; } = [];
    /// <summary>Gets the latest reader.</summary>
    internal Reader Last => Readers.Last();
    /// <inheritdoc />
    public IIosNfcReaderSession Create(NfcBackend backend, IosExtensions.IosNfcScanOptions options, string alertMessage,
      Action active, Action<IIosNfcTag[]> detected, Action<NfcError> invalidated) {
      var reader = new Reader(active, detected, invalidated);
      Readers.Add(reader);
      CreatedOptions.Add(options);
      CreatedAlertMessages.Add(alertMessage);
      return reader;
    }
  }

  /// <summary>A fake Core NFC reader that activates on Begin and confirms invalidation immediately.</summary>
  /// <param name="active">The readiness callback.</param>
  /// <param name="detected">The detection callback.</param>
  /// <param name="invalidated">The invalidation callback.</param>
  private sealed class Reader(Action active, Action<IIosNfcTag[]> detected, Action<NfcError> invalidated)
    : IIosNfcReaderSession {
    private readonly SemaphoreSlim _restarted = new(0);
    /// <summary>Gets the number of invalidation requests.</summary>
    internal int Invalidations { get; private set; }
    /// <summary>Gets the texts submitted with polling restarts.</summary>
    internal List<string> Restarts { get; } = [];
    /// <inheritdoc />
    public void Begin() => active();
    /// <summary>Delivers native candidates.</summary>
    /// <param name="tags">The candidates.</param>
    internal void Detect(params IIosNfcTag[] tags) => detected(tags);
    /// <summary>Delivers native invalidation.</summary>
    /// <param name="code">The native reader error code.</param>
    internal void End(long code) => invalidated(IosNfcErrors.Map("NFCError", code));
    /// <summary>Waits for the next polling restart.</summary>
    /// <returns>Completion when polling restarted.</returns>
    internal async Task WaitForRestartAsync() => Assert.True(await _restarted.WaitAsync(Wait));
    /// <inheritdoc />
    public void RestartPolling(string message) {
      lock (Restarts) Restarts.Add(message);
      _restarted.Release();
    }
    /// <inheritdoc />
    public void SetAlertMessage(string message) { }
    /// <inheritdoc />
    public void Invalidate() {
      Invalidations++;
      End(200);
    }
    /// <inheritdoc />
    public void Invalidate(string errorMessage) => Invalidate();
    /// <inheritdoc />
    /// <remarks>Core NFC disposal happens on invalidation while a test may still wait, so the signal stays usable.</remarks>
    public void Dispose() { }
  }

  /// <summary>A fake NDEF-capable Core NFC tag.</summary>
  private sealed class NativeTag : IIosNfcTag {
    /// <inheritdoc />
    public bool SupportsIso7816 => false;
    /// <summary>Gets or sets the live-read failure.</summary>
    internal NfcError? ReadError { get; init; }
    /// <summary>Gets or sets the live message.</summary>
    internal NfcNdefMessage? Message { get; init; } = LaunchContinuationTests.Message("Original");
    /// <inheritdoc />
    public NfcTagSnapshot Snapshot => new([1, 2, 3], ["CoreNFC.TestNativeTag"], [],
      new(NfcNdefSupport.NotInspected, null, null, null, NfcDataProvenance.NotInspected),
      new(NfcDataProvenance.NotInspected, null));
    /// <inheritdoc />
    public Task ConnectAsync() => Task.CompletedTask;
    /// <inheritdoc />
    public Task<NfcNdefStatus> QueryStatusAsync() =>
      Task.FromResult(new NfcNdefStatus(NfcNdefSupport.Supported, true, 1024, null, NfcDataProvenance.Live));
    /// <inheritdoc />
    public Task<NfcNdefData> ReadAsync() => ReadError is { } error
      ? Task.FromException<NfcNdefData>(new NfcConnectionException(error))
      : Task.FromResult(new NfcNdefData(NfcDataProvenance.Live, Message));
    /// <inheritdoc />
    public int GetWriteLength(NfcNdefMessage message) => NfcNdefSerializer.GetSerializedLength(message);
    /// <inheritdoc />
    public Task WriteAsync(NfcNdefMessage message) => throw new NotSupportedException();
    /// <inheritdoc />
    public Task MakeReadOnlyAsync() => throw new NotSupportedException();
    /// <inheritdoc />
    public Task<NfcApduResponse> SendAsync(NfcApduCommand command) => throw new NotSupportedException();
    /// <inheritdoc />
    public bool SupportsIso15693 => false;
    /// <inheritdoc />
    public byte? Iso15693ManufacturerCode => null;
    /// <inheritdoc />
    public Task<NfcIso15693Response> ReadSingleBlockAsync(byte requestFlags, byte blockNumber) =>
      throw new NotSupportedException();
    /// <inheritdoc />
    public Task<NfcIso15693Response> WriteSingleBlockAsync(byte requestFlags, byte blockNumber, ImmutableArray<byte> data) =>
      throw new NotSupportedException();
    /// <inheritdoc />
    public Task<NfcIso15693Response> CustomCommandAsync(byte requestFlags, byte commandCode, ImmutableArray<byte> parameters) =>
      throw new NotSupportedException();
    /// <inheritdoc />
    public bool SupportsFeliCa => false;
    /// <inheritdoc />
    public Task<NfcFeliCaResponse> ReadWithoutEncryptionAsync(ImmutableArray<ImmutableArray<byte>> serviceCodeList,
      ImmutableArray<ImmutableArray<byte>> blockList) => throw new NotSupportedException();
    /// <inheritdoc />
    public Task<NfcFeliCaResponse> WriteWithoutEncryptionAsync(ImmutableArray<ImmutableArray<byte>> serviceCodeList,
      ImmutableArray<ImmutableArray<byte>> blockList, ImmutableArray<byte> data) => throw new NotSupportedException();
    /// <inheritdoc />
    public bool SupportsMifareUltralight => false;
    /// <inheritdoc />
    public Task<ImmutableArray<byte>?> SendMifareCommandAsync(ImmutableArray<byte> command) => throw new NotSupportedException();
  }
}
