using Nementis.Maui.NFC.AndroidExtensions;
using Nementis.Maui.NFC.Platforms.Android;

namespace Nementis.Maui.NFC.Tests;

/// <summary>
///   Runs the production Android reader-mode provider and the production operational tag composition,
///   replacing only the native NDEF and ISO-DEP technology calls.
/// </summary>
public sealed class AndroidReaderModeConformanceFixture : INfcConformanceFixture {
  /// <summary>Owns the production container, reader-mode provider and resumed activity.</summary>
  private readonly ReaderModeTests.ReaderHost _host = new();
  /// <summary>Replaces the native NDEF technology shared by every NDEF operation.</summary>
  private readonly NdefOperationTests.Technology _ndef = new() {
    Status = new(NfcNdefSupport.Supported, true, 4096, true, NfcDataProvenance.Cached),
    LockResult = true,
    Message = NfcConformance.Message(NfcConformance.InitialText)
  };
  /// <summary>Replaces the native ISO-DEP technology answering every APDU with SW 9000.</summary>
  private readonly RawTechnologyTests.Technology _raw = new();
  /// <summary>Signals independent native close to a blocked write.</summary>
  private readonly ManualResetEventSlim _closed = new();
  /// <summary>Counts worker-side native technology lookups.</summary>
  private int _lookups;
  /// <summary>Records that native release was deliberately made to fail.</summary>
  private bool _cleanupFails;

  /// <summary>Initializes the native NDEF double so writes update the next live read.</summary>
  public AndroidReaderModeConformanceFixture() => _ndef.OnWrite = Store;

  /// <inheritdoc />
  public INfcService Service => _host.Service;

  /// <inheritdoc />
  public int NativeIo => Volatile.Read(ref _lookups) + Volatile.Read(ref _ndef.Connects) + Volatile.Read(ref _ndef.Closes)
    + Volatile.Read(ref _ndef.Reads) + Volatile.Read(ref _ndef.Writes) + Volatile.Read(ref _ndef.Locks)
    + _raw.Connects + _raw.Closes + _raw.Commands.Count;

  /// <inheritdoc />
  public Task<INfcScanSession> StartAsync() => _host.StartAsync(new() { Mode = NfcDiscoveryMode.Tag });

  /// <inheritdoc />
  public async Task<INfcTag> DiscoverAsync(INfcScanSession session) {
    var activation = _host.Adapter.Registrations[^1].Activation;
    var completion = new TaskCompletionSource<INfcTag>(TaskCreationOptions.RunContinuationsAsynchronously);
    EventHandler<NfcTagDiscoveredEventArgs> handler = (_, args) => completion.TrySetResult(args.Tag);
    session.TagDiscovered += handler;
    try {
      activation.DiscoverNative!(new ConformanceTag(activation.TagContext!, this));
      var tag = await completion.Task.WaitAsync(NfcConformance.Timeout);
      await _host.Service.WhenIdleAsync();
      return tag;
    }
    finally {
      session.TagDiscovered -= handler;
    }
  }

  /// <inheritdoc />
  public Task EndNativeSessionAsync() {
    _host.Adapter.DiscoveryCapability = _host.Adapter.DiscoveryCapability with {
      Availability = NfcAvailability.Disabled,
      ReasonCode = "adapter.disabled"
    };
    _host.Lifecycle.RefreshCapabilities();
    return _host.Service.WhenIdleAsync();
  }

  /// <inheritdoc />
  public Task BlockNextWrite() {
    var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    _closed.Reset();
    _ndef.OnClose = _closed.Set;
    _ndef.OnWrite = () => {
      _ndef.OnWrite = Store;
      entered.TrySetResult();
      if (!_closed.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("The blocked write was never interrupted.");
      throw new IOException("The native connection was closed during the write.");
    };
    return entered.Task;
  }

  /// <inheritdoc />
  public void FailCleanup() {
    _cleanupFails = true;
    _host.Adapter.DisableError = new(NfcErrorCode.ResourceFailure, "test.disable.failed");
  }

  /// <inheritdoc />
  public Task WhenIdleAsync() => _host.Service.WhenIdleAsync();

  /// <inheritdoc />
  public async ValueTask DisposeAsync() {
    try {
      await _host.DisposeAsync();
    }
    catch (IOException) when (_cleanupFails) {
      // The injected native release failure remains quarantined by design.
    }
    finally {
      _closed.Dispose();
    }
  }

  /// <summary>Stores the exact written bytes as the next live message, like a real tag.</summary>
  private void Store() {
    var written = NfcNdefSerializer.Deserialize(_ndef.WrittenBytes);
    Assert.True(written.IsSuccess, written.Error?.ReasonCode);
    _ndef.Message = written.Value;
  }

  /// <summary>Uses the production Android operational composition with test-owned native technology seams.</summary>
  /// <param name="context">The activation's real session and connection services.</param>
  /// <param name="fixture">The fixture owning the native doubles and lookup counter.</param>
  private sealed class ConformanceTag(NfcTagContext context, AndroidReaderModeConformanceFixture fixture)
    : AndroidOperationalTag(context, new([4, 3, 2, 1], ["android.nfc.tech.Ndef", "android.nfc.tech.IsoDep"],
      [NfcProtocol.Ndef, NfcProtocol.Iso7816],
      new(NfcNdefSupport.Supported, true, 4096, true, NfcDataProvenance.Cached),
      new(NfcDataProvenance.Cached, NfcConformance.Message(NfcConformance.InitialText)))) {
    /// <inheritdoc />
    protected override INfcConnectionTransport<IAndroidNfcRawTechnology> CreateRawTechnology(AndroidNfcRawTechnology technology) {
      Interlocked.Increment(ref fixture._lookups);
      fixture._raw.Kind = technology;
      return fixture._raw;
    }

    /// <inheritdoc />
    protected override INfcConnectionTransport<INfcNdefTechnology> CreateNdefTechnology() {
      Interlocked.Increment(ref fixture._lookups);
      return fixture._ndef;
    }

    /// <inheritdoc />
    protected override INfcConnectionTransport<IAndroidNdefFormatableTechnology> CreateFormatableTechnology() =>
      throw new InvalidOperationException("The conformance tag does not expose NdefFormatable.");

    /// <inheritdoc />
    protected override bool Ignore(int debounceMilliseconds, Action removed) => false;

    /// <inheritdoc />
    protected override NfcError? MapError(Exception exception) =>
      exception is IOException ? new(NfcErrorCode.IoFailure, "test.native.io") : null;
  }
}

/// <summary>Runs the shared conformance suite against the production Android reader-mode provider.</summary>
public sealed class AndroidReaderModeConformanceTests : NfcProviderConformanceTests<AndroidReaderModeConformanceFixture> {
}
