using System.Collections.Immutable;
using System.Runtime.CompilerServices;

namespace Nementis.Maui.NFC.AndroidExtensions;

/// <summary>
///   Exposes the Android-only data of the intent that produced an <see cref="NfcLaunchEntry"/>, as immutable copies.
///   The native <c>Intent</c> and <c>Tag</c> are never exposed.
/// </summary>
public sealed class AndroidNfcLaunchDetails {
  /// <summary>Initializes the details from already copied values.</summary>
  /// <param name="action">The intent action.</param>
  /// <param name="ndefMessages">Every message of <c>EXTRA_NDEF_MESSAGES</c>, in delivery order.</param>
  /// <param name="tagId">The copied <c>EXTRA_ID</c> bytes, or null when the intent carried none.</param>
  /// <param name="technologies">The tag technology class names reported by the tag.</param>
  /// <param name="dataUri">The intent data URI that matched the manifest filter, or null.</param>
  /// <param name="mimeType">The intent MIME type that matched the manifest filter, or null.</param>
  /// <param name="componentName">The flattened receiving component name, or null.</param>
  internal AndroidNfcLaunchDetails(string action, IEnumerable<NfcNdefMessage> ndefMessages,
    IEnumerable<byte>? tagId, IEnumerable<string> technologies, string? dataUri, string? mimeType,
    string? componentName) {
    Action = action;
    NdefMessages = ndefMessages.ToImmutableArray();
    TagId = tagId?.ToImmutableArray();
    Technologies = technologies.ToImmutableArray();
    DataUri = dataUri;
    MimeType = mimeType;
    ComponentName = componentName;
  }

  /// <summary>
  ///   Gets the intent action: <c>android.nfc.action.NDEF_DISCOVERED</c>, <c>TECH_DISCOVERED</c>, <c>TAG_DISCOVERED</c>
  ///   or <c>android.intent.action.VIEW</c> carrying <c>EXTRA_TAG</c>.
  /// </summary>
  public string Action { get; }
  /// <summary>Gets every message of <c>EXTRA_NDEF_MESSAGES</c>; the portable entry exposes only the first.</summary>
  public ImmutableArray<NfcNdefMessage> NdefMessages { get; }
  /// <summary>Gets the copied <c>EXTRA_ID</c> bytes, or null when the intent carried none.</summary>
  public ImmutableArray<byte>? TagId { get; }
  /// <summary>Gets the technology class names of the tag, such as <c>android.nfc.tech.IsoDep</c>.</summary>
  public ImmutableArray<string> Technologies { get; }
  /// <summary>Gets the intent data URI matched by the manifest filter, or null when the intent carried none.</summary>
  public string? DataUri { get; }
  /// <summary>Gets the intent MIME type matched by the manifest filter, or null when the intent carried none.</summary>
  public string? MimeType { get; }
  /// <summary>Gets the flattened name of the component that received the intent, or null.</summary>
  public string? ComponentName { get; }
}

/// <summary>Provides Android-only access to launch-entry details that the portable model does not carry.</summary>
public static class AndroidNfcLaunchExtensions {
  /// <summary>
  ///   The boolean intent extra, <c>org.nementis.maui.nfc.INTENT_CAPTURED</c>, that the library sets on an NFC intent
  ///   it has captured. A host that forwards the same intent again (for example from <c>OnNewIntent</c> or after
  ///   activity recreation) should skip intents where this extra is true, to avoid delivering one tap twice.
  ///   An <c>ACTION_VIEW</c> intent without <c>EXTRA_TAG</c> is an ordinary deep link: it is never marked and stays
  ///   entirely the host's to handle.
  /// </summary>
  public const string ConsumedIntentExtra = "org.nementis.maui.nfc.INTENT_CAPTURED";

  /// <summary>Associates details with the exact entry instance the portable service hands to the host.</summary>
  private static readonly ConditionalWeakTable<NfcLaunchEntry, AndroidNfcLaunchDetails> Details = new();

  /// <summary>Gets the Android intent details of an entry.</summary>
  /// <param name="entry">An entry returned by the launch-entry service.</param>
  /// <returns>The details, or null when the entry did not originate from an Android intent.</returns>
  /// <exception cref="ArgumentNullException">The entry is null.</exception>
  public static AndroidNfcLaunchDetails? GetAndroidDetails(this NfcLaunchEntry entry) {
    ArgumentNullException.ThrowIfNull(entry);
    return Details.TryGetValue(entry, out var details) ? details : null;
  }

  /// <summary>Associates details with a freshly projected entry.</summary>
  /// <param name="entry">The projected entry.</param>
  /// <param name="details">The details copied from the same intent.</param>
  /// <returns>The same entry, for chaining.</returns>
  internal static NfcLaunchEntry Attach(NfcLaunchEntry entry, AndroidNfcLaunchDetails details) {
    Details.AddOrUpdate(entry, details);
    return entry;
  }
}
