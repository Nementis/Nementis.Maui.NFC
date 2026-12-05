using CommunityToolkit.Mvvm.ComponentModel;

namespace Nementis.Maui.NFC.ReferenceApp.Services;

/// <summary>
///   Records what the library captured from a tag launch before any service or page existed, so a person holding a
///   physical device can verify cold/warm delivery. It only observes: it starts no session and performs no RF I/O.
/// </summary>
public sealed class LaunchProbe : ObservableObject {
  private const string OptInKey = "launch-entry-opt-in";
  private const string AutoReceiveKey = "launch-entry-auto-receive";
  private const int MaxLines = 60;
  private readonly List<string> _lines = [];
  private bool _optIn = Preferences.Default.Get(OptInKey, true);
  private bool _autoReceive = Preferences.Default.Get(AutoReceiveKey, true);

  /// <summary>Gets the opt-in value that was in effect when this process registered the library.</summary>
  public bool EffectiveOptIn { get; } = Preferences.Default.Get(OptInKey, true);

  /// <summary>Gets or sets the opt-in the next process launch will use; the running registration never changes.</summary>
  public bool OptIn {
    get => _optIn;
    set {
      if (!SetProperty(ref _optIn, value)) return;
      Preferences.Default.Set(OptInKey, value);
      OnPropertyChanged(nameof(RestartRequired));
    }
  }

  /// <summary>Gets whether the selected opt-in differs from the registration of this process.</summary>
  public bool RestartRequired => _optIn != EffectiveOptIn;

  /// <summary>
  ///   Gets or sets whether <see cref="LaunchEntryReceiver"/> takes entries at startup and on <c>EntryAvailable</c>.
  ///   Turn it off to leave entries pending for the manual Take button or the Android workbench drain.
  /// </summary>
  public bool AutoReceive {
    get => _autoReceive;
    set {
      if (SetProperty(ref _autoReceive, value)) Preferences.Default.Set(AutoReceiveKey, value);
    }
  }

  /// <summary>Gets the last entry taken in this process, used by "Continue with tag".</summary>
  public NfcLaunchEntry? LatestEntry { get; private set; }

  /// <summary>Gets a one-line summary of the registration in effect.</summary>
  public string Status => EffectiveOptIn
    ? "LaunchEntry is set: tag launches are captured before DI and the first page."
    : "LaunchEntry is null: nothing must be captured; deep links stay entirely with the host.";

  /// <summary>Gets the newest-last capture log.</summary>
  public string Log => _lines.Count == 0 ? "No activity observed yet." : string.Join(Environment.NewLine, _lines);

  /// <summary>Appends one timestamped line from any thread.</summary>
  /// <param name="message">A non-sensitive description of what happened.</param>
  public void Record(string message) {
    var line = $"{DateTimeOffset.Now:HH:mm:ss.fff}  {message}";
    if (MainThread.IsMainThread) Append(line);
    else MainThread.BeginInvokeOnMainThread(() => Append(line));
  }

  /// <summary>Clears the log.</summary>
  public void Clear() {
    _lines.Clear();
    OnPropertyChanged(nameof(Log));
  }

  /// <summary>Keeps a taken entry and logs it without its URI, payload or tag identifier.</summary>
  /// <param name="entry">The entry taken from the launch-entry service.</param>
  /// <param name="label">The log label, for example <c>RECEIVED</c> or <c>TAKEN</c>.</param>
  public void Accept(NfcLaunchEntry entry, string label) {
    LatestEntry = entry;
    Record($"{label} {entry.Source} {entry.Activation} | entry {entry.Id} | records "
      + $"{entry.Ndef.Message?.Records.Length ?? 0} | launch tag {(LaunchEntryRouting.GetRoute(entry) is null ? "no" : "yes")}"
      + $" | canContinueWithTag {entry.CanContinueWithTag}");
  }

  /// <summary>Handles an entry delivered by <see cref="LaunchEntryReceiver"/>.</summary>
  /// <param name="entry">The entry taken at startup or after <c>EntryAvailable</c>.</param>
  /// <returns>A completed task.</returns>
  public Task ReceiveAsync(NfcLaunchEntry entry) {
    Accept(entry, "RECEIVED");
    return Task.CompletedTask;
  }

  private void Append(string line) {
    _lines.Add(line);
    if (_lines.Count > MaxLines) _lines.RemoveAt(0);
    OnPropertyChanged(nameof(Log));
  }

#if IOS
  /// <summary>Formats one inbox decision; it never shows a payload, URI or tag identifier.</summary>
  /// <param name="observation">The decision reported by the library's iOS inbox.</param>
  internal void Observe(NFC.Platforms.iOS.IosLaunchObservation observation) {
    Record(observation.Outcome switch {
      NFC.Platforms.iOS.IosLaunchOutcome.Captured =>
        $"CAPTURED {observation.Activation} | entry {observation.EntryId} | records {observation.RecordCount}",
      NFC.Platforms.iOS.IosLaunchOutcome.Rejected =>
        $"REJECTED {observation.Activation} by launch filters | entry {observation.EntryId} | records {observation.RecordCount}",
      NFC.Platforms.iOS.IosLaunchOutcome.Duplicate =>
        $"DUPLICATE {observation.Activation} ignored (same native activity already captured)",
      _ => $"IGNORED {observation.Activation}: not a background tag reading (records {observation.RecordCount}), left to the host"
    });
  }
#endif
}
