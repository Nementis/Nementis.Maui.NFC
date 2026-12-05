using Android.Nfc;
using Android.Nfc.Tech;
using Nementis.Maui.NFC.AndroidExtensions;

namespace Nementis.Maui.NFC.Platforms.Android;

/// <summary>Retains the exact native discovery without exposing it in the immutable portable snapshot.</summary>
/// <param name="context">The activity-free session and connection ownership services.</param>
/// <param name="snapshot">The immutable discovery data.</param>
/// <param name="nativeTag">The native handle for this discovery only, never looked up again by UID.</param>
internal sealed class AndroidNfcTag(NfcTagContext context, NfcTagSnapshot snapshot, Tag nativeTag)
  : AndroidOperationalTag(context, snapshot), IAndroidNfcTag {
  /// <inheritdoc />
  public AndroidNfcBarcodeMetadata? Barcode { get; } = ReadBarcode(nativeTag);

  /// <inheritdoc />
  protected override INfcConnectionTransport<IAndroidNfcRawTechnology> CreateRawTechnology(
    AndroidNfcRawTechnology technology) => AndroidRawTechnology.Create(nativeTag, technology);

  /// <inheritdoc />
  protected override INfcConnectionTransport<INfcNdefTechnology> CreateNdefTechnology() =>
    AndroidNdefTechnology.Create(nativeTag);

  /// <inheritdoc />
  protected override INfcConnectionTransport<IAndroidNdefFormatableTechnology> CreateFormatableTechnology() =>
    AndroidNdefFormatableTechnology.Create(nativeTag);

  /// <inheritdoc />
  protected override bool Ignore(int debounceMilliseconds, Action removed) =>
    AndroidTagIgnoreApi.Ignore(nativeTag, debounceMilliseconds, removed);

  /// <inheritdoc />
  protected override NfcError? MapError(Exception exception) => AndroidConnectionErrors.MapTag(exception);

  /// <inheritdoc />
  protected override NfcError? MapAdapterError(Exception exception) => AndroidConnectionErrors.Map(exception);

  /// <inheritdoc />
  public Task<NfcResult<IAndroidNfcRawConnection>> OpenRawConnectionAsync(AndroidNfcRawTechnology technology,
    TimeSpan? timeout = null, CancellationToken cancellationToken = default) =>
    AndroidNfcRawConnection.OpenAsync(this, Context, technology,
      () => AndroidRawTechnology.Create(nativeTag, technology), AndroidConnectionErrors.MapTag, timeout, cancellationToken);

  /// <inheritdoc />
  public Task<NfcResult<IAndroidMifareClassicConnection>> OpenMifareClassicConnectionAsync(
    TimeSpan? timeout = null, CancellationToken cancellationToken = default) =>
    AndroidNfcRawConnection.OpenAsync<IAndroidMifareClassicConnection>(this, Context, new(AndroidNfcRawTechnology.MifareClassic,
      () => AndroidRawTechnology.Create(nativeTag, AndroidNfcRawTechnology.MifareClassic), AndroidConnectionErrors.MapTag),
      (lease, services) => new AndroidMifareClassicConnection(lease, services), timeout, cancellationToken);

  /// <inheritdoc />
  public Task<NfcResult<IAndroidMifareUltralightConnection>> OpenMifareUltralightConnectionAsync(
    TimeSpan? timeout = null, CancellationToken cancellationToken = default) =>
    AndroidNfcRawConnection.OpenAsync<IAndroidMifareUltralightConnection>(this, Context,
      new(AndroidNfcRawTechnology.MifareUltralight,
        () => AndroidRawTechnology.Create(nativeTag, AndroidNfcRawTechnology.MifareUltralight), AndroidConnectionErrors.MapTag),
      (lease, services) => new AndroidMifareUltralightConnection(lease, services), timeout, cancellationToken);

  /// <inheritdoc />
  public Task<NfcResult<IAndroidNfcConnection<TTechnology>>> OpenConnectionAsync<TTechnology>(
    TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    where TTechnology : Java.Lang.Object, ITagTechnology {
    Context.ThrowIfDisposed();
    NfcConnectionLease<TTechnology>.ValidateTimeout(timeout);
    return Context.Operations.ExecuteAsync<IAndroidNfcConnection<TTechnology>>(async (operation, token) => {
      AndroidNfcConnection<TTechnology>? connection = null;
      var result = await Context.Connections.OpenAsync(
        () => AndroidConnectionTransport<TTechnology>.Create(nativeTag), AndroidConnectionErrors.MapTag,
        operation, new(() => LifetimeError ?? Context.LifetimeError(),
        (reason, error) => Context.NotifyConnection(() => connection?.RaiseInvalidated(reason, error)),
        error => Context.LoseTag(this, error)), timeout, token).ConfigureAwait(false);
      if (!result.IsSuccess) return NfcResult<IAndroidNfcConnection<TTechnology>>.Failure(
        operation, result.Error!, result.Effects);
      connection = new(result.Value, Context);
      return NfcResult<IAndroidNfcConnection<TTechnology>>.Success(operation, connection);
    }, SessionId, Id, cancellationToken);
  }

  /// <summary>Uses the native ingress when owned by a coordinator, otherwise supports snapshot-only provider hosts.</summary>
  /// <param name="activation">The discovery's generation-bound ingress.</param>
  /// <param name="tag">The exact native tag to retain only for an operational discovery.</param>
  /// <param name="snapshot">The copied metadata, not a connection.</param>
  internal static void Publish(NfcSessionActivation activation, Tag tag, NfcTagSnapshot snapshot) {
    if (activation.DiscoverNative is { } discover) discover(new AndroidNfcTag(activation.TagContext!, snapshot, tag));
    else activation.Discover!(snapshot);
  }

  /// <summary>Copies cached barcode data without connecting or manufacturing read/write support.</summary>
  /// <param name="tag">The native discovery whose metadata is being copied.</param>
  /// <returns>The immutable barcode snapshot, or null when the native technology is absent.</returns>
  private static AndroidNfcBarcodeMetadata? ReadBarcode(Tag tag) {
    using var barcode = NfcBarcode.Get(tag);
    return barcode is null ? null : new((int)barcode.Type, barcode.GetBarcode());
  }
}

/// <summary>Maps only documented native boundary failures; callback programming errors remain exceptions.</summary>
internal static class AndroidConnectionErrors {
  /// <summary>Classifies adapter-level native failures while preserving their domain without logging exception messages.</summary>
  /// <param name="exception">The exception raised by a native adapter or technology operation.</param>
  /// <returns>A typed native failure, or null for an unclassified programming exception.</returns>
  /// <remarks>A <see cref="Java.Lang.SecurityException"/> is a missing NFC permission at adapter level.</remarks>
  internal static NfcError? Map(Exception exception) => exception switch {
    TagLostException => new(NfcErrorCode.TagLost, "android.tag.lost", exception.GetType().FullName),
    Java.IO.InterruptedIOException => new(NfcErrorCode.Timeout, "android.connection.timeout", exception.GetType().FullName),
    Java.IO.IOException => new(NfcErrorCode.IoFailure, "android.connection.io", exception.GetType().FullName),
    Java.Lang.SecurityException => new(NfcErrorCode.Configuration, "android.permission.nfc.denied", exception.GetType().FullName),
    Java.Lang.UnsupportedOperationException =>
      new(NfcErrorCode.Unsupported, "android.technology.unsupported", exception.GetType().FullName),
    Java.Lang.IllegalStateException => new(NfcErrorCode.InvalidTag, "android.connection.state", exception.GetType().FullName),
    global::Android.Nfc.FormatException => new(NfcErrorCode.InvalidData, "android.connection.format", exception.GetType().FullName),
    InvalidDataException => new(NfcErrorCode.InvalidData, "android.ndef.data.invalid", exception.GetType().FullName),
    _ => null
  };

  /// <summary>Classifies failures of I/O on one discovered tag's technology (connect, transceive, NDEF, lock, format).</summary>
  /// <param name="exception">The exception raised by a native tag technology operation.</param>
  /// <returns>A typed native failure, or null for an unclassified programming exception.</returns>
  /// <remarks>
  ///   From API 33 Android rejects every service call on a tag handle superseded by a later discovery or removed from the
  ///   field with <see cref="Java.Lang.SecurityException"/> ("Tag is out of date"). On a tag technology this means the
  ///   tag is gone, not that the NFC permission is missing, so it is reported as <see cref="NfcErrorCode.TagLost"/>.
  /// </remarks>
  internal static NfcError? MapTag(Exception exception) => exception is Java.Lang.SecurityException
    ? new(NfcErrorCode.TagLost, "android.tag.outOfDate", exception.GetType().FullName)
    : Map(exception);
}

/// <summary>Confirms native technology release, including handles Android has already retired.</summary>
internal static class AndroidTagTechnologyRelease {
  /// <summary>Closes a technology, treating an out-of-date tag handle as already released.</summary>
  /// <param name="technology">The owned native technology binding.</param>
  /// <remarks>
  ///   From API 33 Android rejects every service call on a tag handle superseded by a later discovery or removed from
  ///   the field with <see cref="Java.Lang.SecurityException"/>, including the reconnect performed by close. Close
  ///   still clears the technology's connected state in its own finally block, so nothing remains to release; reporting
  ///   a cleanup failure would quarantine the connection owner and block every later activation of the session.
  /// </remarks>
  internal static void Close(ITagTechnology technology) {
    try {
      technology.Close();
    }
    catch (Java.Lang.SecurityException) {
      // The handle is out of date and close has already cleared the connected state, so nothing remains to release.
    }
  }
}

/// <summary>Looks up only the explicitly requested public technology and owns its native close.</summary>
/// <typeparam name="TTechnology">The exact requested Android technology binding.</typeparam>
/// <param name="native">The matching native binding, owned exclusively until confirmed close.</param>
internal sealed class AndroidConnectionTransport<TTechnology>(TTechnology native)
  : INfcConnectionTransport<TTechnology> where TTechnology : Java.Lang.Object, ITagTechnology {
  /// <inheritdoc />
  public TTechnology Native => native;
  /// <inheritdoc />
  public void Connect() => native.Connect();
  /// <inheritdoc />
  public void Close() => AndroidTagTechnologyRelease.Close(native);
  /// <summary>Disposes the Java wrapper only after native close and worker exit are both confirmed.</summary>
  public void Dispose() => native.Dispose();

  /// <summary>Resolves one verified public binding; unavailable or unknown technologies never substitute another type.</summary>
  /// <param name="tag">The exact native discovery handle.</param>
  /// <returns>The owned transport wrapping the matching technology.</returns>
  /// <exception cref="NfcConnectionException">The technology is absent, metadata-only, or not wrapped by this library.</exception>
  internal static INfcConnectionTransport<TTechnology> Create(Tag tag) =>
    Lookup(tag) is TTechnology exact ? new AndroidConnectionTransport<TTechnology>(exact)
      : throw new NfcConnectionException(new(NfcErrorCode.Unsupported, "android.technology.unavailable"));

  /// <summary>Looks up only the binding whose type exactly matches <typeparamref name="TTechnology"/>.</summary>
  /// <param name="tag">The exact native discovery handle.</param>
  /// <returns>The matching native binding, or null when it is absent or not wrapped by this library.</returns>
  private static Java.Lang.Object? Lookup(Tag tag) {
    var type = typeof(TTechnology);
    if (type == typeof(Ndef)) return Ndef.Get(tag);
    if (type == typeof(NdefFormatable)) return NdefFormatable.Get(tag);
    if (type == typeof(IsoDep)) return IsoDep.Get(tag);
    if (type == typeof(NfcA)) return NfcA.Get(tag);
    if (type == typeof(NfcB)) return NfcB.Get(tag);
    if (type == typeof(NfcF)) return NfcF.Get(tag);
    if (type == typeof(NfcV)) return NfcV.Get(tag);
    if (type == typeof(MifareClassic)) return MifareClassic.Get(tag);
    if (type == typeof(MifareUltralight)) return MifareUltralight.Get(tag);
    return null;
  }
}
