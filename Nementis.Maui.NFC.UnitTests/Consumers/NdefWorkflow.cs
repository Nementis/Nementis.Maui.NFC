using System.Threading.Channels;

namespace Nementis.Maui.NFC.Tests.Consumers;

/// <summary>
///   Demonstrates a shared NDEF consumer using only production contracts, independently of MAUI.
///   Compilation establishes API usability, not a working native backend or hardware verification.
/// </summary>
public static class NdefWorkflow {
  /// <summary>
  ///   Inspects capabilities, starts an owned NDEF session, awaits discovery, reads live data and performs one verified write.
  ///   Session invalidation and cancellation while awaiting discovery produce explicit failures, and subscriptions are removed on exit.
  /// </summary>
  /// <param name="service">The host-supplied portable service that owns native discovery and operation execution.</param>
  /// <param name="message">The immutable NDEF message to write after a successful live read.</param>
  /// <param name="cancellationToken">Cancels startup, discovery waiting or the requested live operations.</param>
  /// <returns>The first startup/read failure, discovery-lifetime failure, or committed verified-write result.</returns>
  /// <exception cref="IOException">Asynchronous session disposal cannot confirm resource release.</exception>
  /// <remarks>This is a compile-only contract example; it is not invoked by the pure contract tests.</remarks>
  public static async Task<NfcResult> ReadThenWriteAsync(
    INfcService service, NfcNdefMessage message, CancellationToken cancellationToken) {
    _ = service.Capabilities;
    var start = await service.StartSessionAsync(new(), cancellationToken);
    if (!start.IsSuccess) {
      return start;
    }

    await using var session = start.Value;
    var tags = Channel.CreateUnbounded<INfcTag>(new() { SingleReader = true });
    void OnTag(object? sender, NfcTagDiscoveredEventArgs args) => tags.Writer.TryWrite(args.Tag);
    void OnInvalidated(object? sender, NfcInvalidatedEventArgs args) => tags.Writer.TryComplete();
    session.TagDiscovered += OnTag;
    session.Invalidated += OnInvalidated;
    try {
      if (session.State is NfcSessionState.Stopped or NfcSessionState.Invalidated) {
        return NfcResult.Failure(NfcOperationContext.Create(session.Id),
          new(NfcErrorCode.SessionEnded, "session.ended"));
      }
      INfcTag tag;
      try {
        tag = await tags.Reader.ReadAsync(cancellationToken);
      }
      catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
        return NfcResult.Failure(NfcOperationContext.Create(session.Id),
          new(NfcErrorCode.Cancelled, "consumer.cancelled"));
      }
      catch (ChannelClosedException) {
        return NfcResult.Failure(NfcOperationContext.Create(session.Id),
          new(NfcErrorCode.SessionEnded, "session.ended"));
      }
      var ndef = tag.GetProtocol<INfcNdefTag>();
      if (ndef is null) {
        return NfcResult.Failure(NfcOperationContext.Create(session.Id, tag.Id),
          new(NfcErrorCode.Unsupported, "tag.ndef.unavailable"));
      }
      var read = await ndef.ReadAsync(cancellationToken);
      if (!read.IsSuccess) {
        return read;
      }
      return await ndef.WriteAsync(message, new(VerifyAfterWrite: true), cancellationToken);
    }
    finally {
      session.TagDiscovered -= OnTag;
      session.Invalidated -= OnInvalidated;
    }
  }
}
