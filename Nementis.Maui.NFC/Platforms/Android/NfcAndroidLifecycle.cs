using System.Runtime.CompilerServices;
using Android.App;
using Android.Content;
using Nementis.Maui.NFC.AndroidExtensions;

namespace Nementis.Maui.NFC.Platforms.Android;

/// <summary>Bridges actual MAUI Android callbacks to generation-aware ownership and native pause deadlines.</summary>
/// <param name="lifecycle">The store registered before DI resolution.</param>
/// <param name="intents">The activity-local intent capture store, also created before DI resolution.</param>
internal sealed class NfcAndroidLifecycle(NfcLifecycle lifecycle, AndroidIntentInbox intents) {
  /// <summary>Associates activity objects with lifetime identities without retaining destroyed activities.</summary>
  private readonly ConditionalWeakTable<Activity, NfcOwner> _owners = new();

  /// <summary>Records creation even when the NFC service has not yet been resolved.</summary>
  /// <param name="activity">The newly created Android activity.</param>
  internal void Created(Activity activity) {
    lifecycle.Created(_owners.GetValue(activity, native => new(native)));
    intents.Receive(activity, activity.Intent, initial: true);
  }

  /// <summary>Normalizes an NFC OnNewIntent through the same ingress as opt-in initial entry.</summary>
  /// <param name="activity">The registered receiving activity.</param>
  /// <param name="intent">The delivered intent; unrelated actions are ignored.</param>
  internal void NewIntent(Activity activity, Intent? intent) {
    if (_owners.TryGetValue(activity, out _)) intents.Receive(activity, intent, initial: false);
  }

  /// <summary>Allows this live activity to acquire native reader ownership.</summary>
  /// <param name="activity">The activity executing OnResume.</param>
  internal void Resumed(Activity activity) {
    if (_owners.TryGetValue(activity, out var owner)) {
      lifecycle.Resumed(owner);
    }
  }

  /// <summary>Disables native reader mode before the activity's OnPause callback returns.</summary>
  /// <param name="activity">The activity executing OnPause.</param>
  internal void Paused(Activity activity) {
    if (_owners.TryGetValue(activity, out var owner)) {
      lifecycle.Paused(owner);
    }
  }

  /// <summary>Releases this activity's resources and removes its lifetime association.</summary>
  /// <param name="activity">The activity executing OnDestroy.</param>
  internal void Destroyed(Activity activity) {
    if (_owners.TryGetValue(activity, out var owner)) {
      lifecycle.Destroyed(owner);
      intents.Destroyed(activity);
      _owners.Remove(activity);
    }
  }
}
