using Nementis.Maui.NFC.ReferenceApp.Services;
using Xunit;

namespace Nementis.Maui.NFC.ReferenceApp.Tests;

/// <summary>Executes the reference app's portable launch flow, whose blocks are the C# snippets of the launch guide.</summary>
public sealed class LaunchFlowTests {
  private const string Link = "https://mauitest.nementis.eu/nfc/test";

  /// <summary>Starting takes the cold entry, the event takes a warm one, and stopping unsubscribes.</summary>
  /// <returns>Completion of the receiver workflow.</returns>
  [Fact]
  public async Task ReceiverTakesAtStartAndOnEntryAvailable() {
    var service = new LaunchService();
    var cold = Entry(NfcLaunchActivation.Cold);
    var warm = Entry(NfcLaunchActivation.Warm);
    service.Pending.Enqueue(Taken(cold));
    var received = new List<NfcLaunchEntry>();
    using var receiver = new LaunchEntryReceiver(service, entry => { received.Add(entry); return Task.CompletedTask; },
      error => Assert.Fail(error.ReasonCode), exception => Assert.Fail(exception.Message));

    await receiver.StartAsync();
    await receiver.StartAsync();
    service.Pending.Enqueue(Taken(warm));
    service.Raise();
    service.Raise();
    receiver.Stop();
    service.Raise();

    Assert.Equal([cold, warm], received);
    Assert.Equal(3, service.Takes);
    Assert.Equal(0, service.Subscribers);
  }

  /// <summary>A failed take reaches the failure handler and never the entry handler.</summary>
  /// <returns>Completion of the start.</returns>
  [Fact]
  public async Task ReceiverReportsFailedTake() {
    var service = new LaunchService();
    var context = NfcOperationContext.Create();
    service.Pending.Enqueue(NfcResult<NfcLaunchEntry?>.Failure(context, new(NfcErrorCode.Configuration, "launch.notEnabled")));
    NfcError? failure = null;
    using var receiver = new LaunchEntryReceiver(service, _ => throw new InvalidOperationException(), error => failure = error,
      exception => Assert.Fail(exception.Message));

    await receiver.StartAsync();

    Assert.Equal("launch.notEnabled", failure?.ReasonCode);
  }

  /// <summary>An exception of a take started by EntryAvailable is reported instead of escaping the event handler.</summary>
  /// <returns>Completion of the start.</returns>
  [Fact]
  public async Task ReceiverReportsExceptionFromEntryAvailable() {
    var service = new LaunchService();
    var faults = new List<Exception>();
    using var receiver = new LaunchEntryReceiver(service, _ => throw new InvalidOperationException("handler"),
      error => Assert.Fail(error.ReasonCode), faults.Add);
    await receiver.StartAsync();
    service.Pending.Enqueue(Taken(Entry(NfcLaunchActivation.Warm)));

    service.Raise();

    Assert.Equal("handler", Assert.IsType<InvalidOperationException>(Assert.Single(faults)).Message);
  }

  /// <summary>Only https links of the configured host below the path prefix produce a route.</summary>
  /// <param name="uri">The primary URI of the entry.</param>
  /// <param name="route">The expected route, or null.</param>
  [Theory]
  [InlineData(Link, "/test")]
  [InlineData("https://MAUITEST.nementis.eu/nfc/a/b", "/a/b")]
  [InlineData("http://mauitest.nementis.eu/nfc/test", null)]
  [InlineData("https://example.org/nfc/test", null)]
  [InlineData("https://mauitest.nementis.eu/nfcx/test", null)]
  [InlineData("https://mauitest.nementis.eu/nfc", null)]
  [InlineData(null, null)]
  public void RoutingTreatsEntryAsUntrusted(string? uri, string? route) =>
    Assert.Equal(route, LaunchEntryRouting.GetRoute(NfcLaunchEntry.FromIos(NfcLaunchActivation.Cold, DateTimeOffset.UtcNow, null, uri)));

  /// <summary>The written message keeps the cross-platform launch tag record order and the lock runs only when requested.</summary>
  /// <param name="lockTag">Whether the tag is made read-only after writing.</param>
  /// <returns>Completion of the write.</returns>
  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task WriterWritesLaunchLayoutAndOptionallyLocks(bool lockTag) {
    var (tag, ndef, readOnly) = Tag();
    var launch = LaunchTagWriter.Create(Link, LaunchSetup.AndroidPackage);

    var result = await LaunchTagWriter.WriteAsync(tag, launch, verify: true, lockTag);

    Assert.True(result.IsSuccess);
    Assert.Same(launch.Message, ndef.Written);
    Assert.True(ndef.WriteOptions!.VerifyAfterWrite);
    Assert.Equal(Link, NfcNdefRtd.DecodeUriRecord(launch.Message.Records[0]).Value);
    Assert.Equal(LaunchSetup.AndroidPackage, NfcNdefRtd.TryDecodeAndroidApplicationRecord(launch.Message.Records[^1]).Value);
    Assert.Equal(lockTag ? 1 : 0, readOnly.Locks);
  }

  /// <summary>A message larger than the tag is refused before writing, and a missing lock view is reported.</summary>
  /// <returns>Completion of the writes.</returns>
  [Fact]
  public async Task WriterChecksCapacityAndLockSupport() {
    var (tag, ndef, _) = Tag();
    var launch = LaunchTagWriter.Create(Link, null);
    ndef.Capacity = launch.SerializedLength - 1;

    var tooLarge = await LaunchTagWriter.WriteAsync(tag, launch, verify: false, makeReadOnly: true);

    Assert.Equal(NfcErrorCode.CapacityExceeded, tooLarge.Error?.Code);
    Assert.Null(ndef.Written);
    ndef.Capacity = null;
    tag.Views.Remove(typeof(INfcNdefReadOnlyTag));
    var unlocked = await LaunchTagWriter.WriteAsync(tag, launch, verify: false, makeReadOnly: true);
    Assert.Equal(LaunchTagWriter.ReadOnlyUnsupportedReason, unlocked.Error?.ReasonCode);
    Assert.NotNull(ndef.Written);
    Assert.Throws<ArgumentException>(() => LaunchTagWriter.Create("http://mauitest.nementis.eu/nfc/test", null));
  }

  /// <summary>The continuation matches the primary URI, reads the tag and disposes the continuation.</summary>
  /// <returns>Completion of the continuation.</returns>
  [Fact]
  public async Task ContinuationReadsTheTagAndStopsTheSession() {
    var service = new LaunchService();
    var (tag, ndef, _) = Tag();
    var continuation = new Continuation(tag);
    service.Continue = (_, options) => {
      Assert.Equal(NfcLaunchTagMatch.SamePrimaryUri, options.Match);
      return NfcResult<INfcLaunchContinuation>.Success(NfcOperationContext.Create(), continuation);
    };

    var result = await LaunchContinuation.ReadAgainAsync(service, Entry(NfcLaunchActivation.Cold));

    Assert.Same(ndef.ReadResult, result);
    Assert.True(continuation.Disposed);
    service.Continue = (_, _) => NfcResult<INfcLaunchContinuation>.Failure(NfcOperationContext.Create(),
      new(NfcErrorCode.Timeout, "launch.continuation.timeout"));
    var timedOut = await LaunchContinuation.ReadAgainAsync(service, Entry(NfcLaunchActivation.Cold));
    Assert.Equal("launch.continuation.timeout", timedOut.Error?.ReasonCode);
  }

  /// <summary>The workbench operation validates the link before consent and writes the launch layout.</summary>
  /// <returns>Completion of the prepared write.</returns>
  [Fact]
  public async Task WorkbenchOperationWritesLaunchTag() {
    Assert.Throws<ArgumentException>(() => PortableOperationsTests.Prepare("ndef.launch",
      new() { ["Link"] = "myapp://tag", ["Android package"] = "", ["Verify"] = "no", ["Lock"] = "no" }));
    using var prepared = PortableOperationsTests.Prepare("ndef.launch",
      new() { ["Link"] = Link, ["Android package"] = "", ["Verify"] = "no", ["Lock"] = "no" });
    var (tag, ndef, readOnly) = Tag();

    await prepared.Execute(tag, (_, _) => { }, default);

    Assert.Contains("does not lock", prepared.Warning);
    Assert.Single(ndef.Written!.Records);
    Assert.Equal(0, readOnly.Locks);
  }

  private static NfcLaunchEntry Entry(NfcLaunchActivation activation) => NfcLaunchEntry.FromIos(activation,
    DateTimeOffset.UtcNow, new([NfcNdefRtd.CreateUriRecord(Link)]), Link);

  private static NfcResult<NfcLaunchEntry?> Taken(NfcLaunchEntry entry) =>
    NfcResult<NfcLaunchEntry?>.Success(NfcOperationContext.Create(), entry);

  private static (ConsumerTag Tag, ConsumerNdef Ndef, ReadOnlyView ReadOnly) Tag() {
    var tag = new ConsumerTag();
    var ndef = new ConsumerNdef();
    var readOnly = new ReadOnlyView();
    tag.Views.Add(typeof(INfcNdefTag), ndef);
    tag.Views.Add(typeof(INfcNdefReadOnlyTag), readOnly);
    return (tag, ndef, readOnly);
  }

  private sealed class LaunchService : INfcLaunchEntryService {
    private EventHandler? _available;

    public Queue<NfcResult<NfcLaunchEntry?>> Pending { get; } = new();
    public int Takes { get; private set; }
    public int Subscribers => _available?.GetInvocationList().Length ?? 0;
    public Func<NfcLaunchEntry, NfcLaunchContinuationOptions, NfcResult<INfcLaunchContinuation>>? Continue { get; set; }
    public NfcFeatureCapability Capability { get; } =
      new(NfcFeature.LaunchEntry, NfcImplementationSupport.Native, NfcAvailability.Ready, "test.launch");

    public event EventHandler? EntryAvailable {
      add => _available += value;
      remove => _available -= value;
    }

    public void Raise() => _available?.Invoke(this, EventArgs.Empty);

    public Task<NfcResult<NfcLaunchEntry?>> TakePendingAsync(CancellationToken cancellationToken = default) {
      Takes++;
      return Task.FromResult(Pending.TryDequeue(out var result) ? result
        : NfcResult<NfcLaunchEntry?>.SuccessOrNull(NfcOperationContext.Create(), null));
    }

    public Task<NfcResult<INfcLaunchContinuation>> ContinueWithTagAsync(NfcLaunchEntry entry,
      NfcLaunchContinuationOptions options, CancellationToken cancellationToken = default) =>
      Task.FromResult(Continue!(entry, options));
  }

  private sealed class Continuation(INfcTag tag) : INfcLaunchContinuation {
    public INfcScanSession Session { get; } = new ConsumerSession();
    public INfcTag Tag { get; } = tag;
    public bool Disposed { get; private set; }

    public ValueTask DisposeAsync() {
      Disposed = true;
      return ValueTask.CompletedTask;
    }
  }

  private sealed class ReadOnlyView : INfcNdefReadOnlyTag {
    public int Locks { get; private set; }
    public Guid TagId { get; init; }

    public Task<NfcResult> MakeReadOnlyAsync(CancellationToken cancellationToken = default) {
      Locks++;
      return Task.FromResult(NfcResult.Success(NfcOperationContext.Create()));
    }
  }
}
