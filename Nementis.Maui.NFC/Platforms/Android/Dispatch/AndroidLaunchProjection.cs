namespace Nementis.Maui.NFC.AndroidExtensions;

/// <summary>
///   The portable part of <c>AndroidIntentInbox</c>: which intent actions are NFC entries and how data already copied
///   from an accepted intent becomes an <see cref="NfcLaunchEntry"/> with its <see cref="AndroidNfcLaunchDetails"/>.
///   It has no native dependency, so the shared launch conformance tests drive the same projection as the device.
/// </summary>
internal static class AndroidLaunchProjection {
  /// <summary>The value of <c>NfcAdapter.ACTION_NDEF_DISCOVERED</c>.</summary>
  internal const string ActionNdefDiscovered = "android.nfc.action.NDEF_DISCOVERED";
  /// <summary>The value of <c>NfcAdapter.ACTION_TECH_DISCOVERED</c>.</summary>
  internal const string ActionTechDiscovered = "android.nfc.action.TECH_DISCOVERED";
  /// <summary>The value of <c>NfcAdapter.ACTION_TAG_DISCOVERED</c>.</summary>
  internal const string ActionTagDiscovered = "android.nfc.action.TAG_DISCOVERED";
  /// <summary>The value of <c>Intent.ACTION_VIEW</c>.</summary>
  internal const string ActionView = "android.intent.action.VIEW";

  /// <summary>Decides whether an intent is an NFC entry rather than an ordinary activity intent.</summary>
  /// <param name="action">The intent action, or null.</param>
  /// <param name="hasTag">Reports whether the intent carries <c>EXTRA_TAG</c>; called only for <c>ACTION_VIEW</c>.</param>
  /// <returns>
  ///   True for the three NFC discovery actions, and for <c>ACTION_VIEW</c> only when it carries <c>EXTRA_TAG</c>;
  ///   any other <c>ACTION_VIEW</c> is an ordinary deep link and is left untouched for the host.
  /// </returns>
  internal static bool IsNfcEntry(string? action, Func<bool> hasTag) =>
    action is ActionNdefDiscovered or ActionTechDiscovered or ActionTagDiscovered || (action == ActionView && hasTag());

  /// <summary>Maps an accepted NFC intent action to its launch source.</summary>
  /// <param name="action">One of the four accepted actions.</param>
  /// <returns>The corresponding Android launch source.</returns>
  internal static NfcLaunchSource Source(string action) => action switch {
    ActionNdefDiscovered => NfcLaunchSource.AndroidNdefDiscovered,
    ActionTechDiscovered => NfcLaunchSource.AndroidTechDiscovered,
    ActionView => NfcLaunchSource.AndroidViewWithTag,
    _ => NfcLaunchSource.AndroidTagDiscovered
  };

  /// <summary>Projects the copied intent data onto a portable entry and attaches the Android details to it.</summary>
  /// <param name="details">The details copied from the accepted intent, including every delivered message.</param>
  /// <param name="activation">Whether the intent launched the process.</param>
  /// <param name="receivedAt">The capture instant.</param>
  /// <param name="snapshot">The copied tag snapshot.</param>
  /// <param name="tagHandleRetained">Whether the native tag handle is retained with the buffered entry.</param>
  /// <returns>The entry built from the first delivered message, with <paramref name="details"/> attached.</returns>
  internal static NfcLaunchEntry Project(AndroidNfcLaunchDetails details, NfcLaunchActivation activation,
    DateTimeOffset receivedAt, NfcTagSnapshot snapshot, bool tagHandleRetained) =>
    AndroidNfcLaunchExtensions.Attach(NfcLaunchEntry.FromAndroid(Source(details.Action), activation, receivedAt,
      details.NdefMessages.FirstOrDefault(), snapshot, tagHandleRetained), details);
}
