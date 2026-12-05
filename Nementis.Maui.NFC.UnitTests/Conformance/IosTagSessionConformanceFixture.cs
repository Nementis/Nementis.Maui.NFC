namespace Nementis.Maui.NFC.Tests;

/// <summary>Runs the production iOS tag-reader provider against completion-driven Core NFC doubles.</summary>
public sealed class IosTagSessionConformanceFixture : INfcConformanceFixture {
  /// <summary>Owns the production container, provider and simulated reader API.</summary>
  private readonly IosBaselineTests.Host _host = new();
  /// <summary>The native candidate delivered by the latest discovery.</summary>
  private IosBaselineTests.NativeTag? _native;
  /// <summary>Records that native release was deliberately made to fail.</summary>
  private bool _cleanupFails;

  /// <summary>Gets the simulated native reader of the latest session, for iOS-specific presentation assertions.</summary>
  internal IosBaselineTests.Reader Reader => _host.Api.Last;

  /// <inheritdoc />
  public INfcService Service => _host.Service;
  /// <inheritdoc />
  public int NativeIo => _native?.NativeCalls ?? 0;

  /// <inheritdoc />
  public Task<INfcScanSession> StartAsync() => _host.StartAsync(new() { Mode = NfcDiscoveryMode.Tag });

  /// <inheritdoc />
  public Task<INfcTag> DiscoverAsync(INfcScanSession session) {
    _native = new(_host.Api.Last) { SupportsIso7816 = true };
    return _host.DiscoverAsync(session, _native);
  }

  /// <inheritdoc />
  public Task EndNativeSessionAsync() {
    _host.Api.Last.End(201);
    return _host.Service.WhenIdleAsync();
  }

  /// <inheritdoc />
  public Task BlockNextWrite() {
    var native = _native ?? throw new InvalidOperationException("Discover a tag before blocking its write.");
    native.BlockWrite = true;
    return native.WriteEntered.Task;
  }

  /// <inheritdoc />
  public void FailCleanup() {
    _cleanupFails = true;
    // Core NFC never confirms invalidation, so release times out and stays quarantined.
    _host.Api.Last.InvalidateImmediately = false;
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
  }
}

/// <summary>Runs the shared conformance suite against the production iOS provider.</summary>
public sealed class IosTagSessionConformanceTests : NfcProviderConformanceTests<IosTagSessionConformanceFixture> {
}
