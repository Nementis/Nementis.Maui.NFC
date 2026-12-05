using Android.Nfc;
using Android.Nfc.Tech;

namespace Nementis.Maui.NFC.Platforms.Android;

/// <summary>Copies cached native discovery data without connecting, performing live I/O or invoking UI subscribers.</summary>
/// <param name="activation">The immutable generation-bound discovery ingress.</param>
/// <param name="inspectNdef">Whether Android's NDEF discovery check was enabled.</param>
/// <exception cref="ArgumentException">The activation does not supply a discovery ingress.</exception>
internal sealed class AndroidReaderCallback(NfcSessionActivation activation, bool inspectNdef)
  : Java.Lang.Object, NfcAdapter.IReaderCallback {
  /// <summary>Stores the activation after requiring its common discovery ingress, rather than silently dropping discoveries.</summary>
  private readonly NfcSessionActivation _activation = activation.Discover is null
    ? throw new ArgumentException("A discovery ingress is required.", nameof(activation)) : activation;
  /// <summary>Rejects callbacks immediately on native pause, before queued coordinator work executes.</summary>
  private int _armed = 1;

  /// <summary>Prevents this registration from accepting further native callbacks.</summary>
  internal void Disarm() => Interlocked.Exchange(ref _armed, 0);

  /// <summary>Normalizes one native discovery into the common generation-checked ingress.</summary>
  /// <param name="tag">The discovered native tag, or null for an invalid native callback.</param>
  public void OnTagDiscovered(Tag? tag) {
    if (Volatile.Read(ref _armed) == 0) {
      return;
    }
    if (tag is null) {
      _activation.Invalidate(NfcInvalidationReason.SystemEnded,
        new(NfcErrorCode.InvalidData, "android.reader.tag.missing"));
      return;
    }
    NfcTagSnapshot snapshot;
    try {
      snapshot = Capture(tag, inspectNdef);
    }
    catch (Exception error) when (error is InvalidDataException or Java.IO.IOException or Java.Lang.SecurityException
      or Java.Lang.IllegalStateException or global::Android.Nfc.FormatException) {
      _activation.Invalidate(NfcInvalidationReason.SystemEnded,
        new(error is InvalidDataException or global::Android.Nfc.FormatException
          ? NfcErrorCode.InvalidData : NfcErrorCode.IoFailure,
          "android.reader.snapshot.failed", error.GetType().FullName));
      return;
    }
    if (Volatile.Read(ref _armed) != 0) {
      AndroidNfcTag.Publish(_activation, tag, snapshot);
    }
  }

  /// <summary>Copies only known technology mappings and cached NDEF metadata; unknown native names are retained.</summary>
  /// <param name="tag">The current native discovery, not a durable connection handle.</param>
  /// <param name="inspectNdef">Whether discovery performed native NDEF inspection.</param>
  /// <returns>A fully copied immutable snapshot with truthful cached/no-data/not-inspected provenance.</returns>
  /// <exception cref="InvalidDataException">Native discovery supplied no technology list or malformed NDEF fields.</exception>
  internal static NfcTagSnapshot Capture(Tag tag, bool inspectNdef) {
    var technologies = tag.GetTechList()
      ?? throw new InvalidDataException("The native tag has no technology list.");
    using var ndef = inspectNdef ? Ndef.Get(tag) : null;
    using var message = ndef?.CachedNdefMessage;
    var cached = message is null ? null : CopyMessage(message);
    return AndroidDiscoverySnapshot.Create(tag.GetId(), technologies,
      new(GetSupport(inspectNdef, ndef), ndef?.IsWritable, ndef?.MaxSize, ndef is null ? null : CanMakeReadOnly(ndef),
        inspectNdef ? NfcDataProvenance.Cached : NfcDataProvenance.NotInspected),
      new(GetMessageProvenance(inspectNdef, cached), cached));
  }

  /// <summary>Classifies NDEF support without claiming a result for an uninspected discovery.</summary>
  /// <param name="inspectNdef">Whether discovery performed native NDEF inspection.</param>
  /// <param name="ndef">The native NDEF binding, or null when absent or not inspected.</param>
  /// <returns>NotInspected, Unsupported or Supported.</returns>
  private static NfcNdefSupport GetSupport(bool inspectNdef, Ndef? ndef) {
    if (!inspectNdef) {
      return NfcNdefSupport.NotInspected;
    }
    return ndef is null ? NfcNdefSupport.Unsupported : NfcNdefSupport.Supported;
  }

  /// <summary>Classifies the cached message provenance, distinguishing no data from no inspection.</summary>
  /// <param name="inspectNdef">Whether discovery performed native NDEF inspection.</param>
  /// <param name="cached">The copied cached message, or null when none was delivered.</param>
  /// <returns>NotInspected, NoData or Cached.</returns>
  private static NfcDataProvenance GetMessageProvenance(bool inspectNdef, NfcNdefMessage? cached) {
    if (!inspectNdef) {
      return NfcDataProvenance.NotInspected;
    }
    return cached is null ? NfcDataProvenance.NoData : NfcDataProvenance.Cached;
  }

  /// <summary>Reads the lock capability without discarding the rest of an already delivered discovery.</summary>
  /// <param name="ndef">The NDEF binding of the captured discovery.</param>
  /// <returns>The native answer, or null (unknown) when the tag is no longer current.</returns>
  /// <remarks>
  ///   Unlike the other snapshot fields, Android answers <c>CanMakeReadOnly</c> through the NFC service, which on API 33+
  ///   throws <see cref="Java.Lang.SecurityException"/> once the tag left the field. A short tap can end before a cold
  ///   start captures its launch intent, so the stale tag reports an unknown capability instead of failing the entry.
  /// </remarks>
  private static bool? CanMakeReadOnly(Ndef ndef) {
    try {
      return ndef.CanMakeReadOnly();
    }
    catch (Java.Lang.SecurityException) {
      return null;
    }
  }

  /// <summary>Copies native records byte-for-byte without URI/text conversion or wire-format reserialization.</summary>
  /// <param name="message">The non-null cached native NDEF message.</param>
  /// <returns>An immutable ordered record copy independent of Java object lifetime.</returns>
  /// <exception cref="InvalidDataException">Native message records or required byte arrays are missing.</exception>
  internal static NfcNdefMessage CopyMessage(NdefMessage message) => new(
    (message.GetRecords() ?? throw new InvalidDataException("Native NDEF records are missing."))
      .Select(record => new NfcNdefRecord((NfcNdefTypeNameFormat)record.Tnf,
        record.GetTypeInfo() ?? throw new InvalidDataException("Native NDEF type bytes are missing."),
        record.GetId(), record.GetPayload()
          ?? throw new InvalidDataException("Native NDEF payload bytes are missing."))));
}
