using Android.App;
using Android.OS;
using Android.Runtime;

namespace Nementis.Maui.NFC.Android.DeviceTests;

/// <summary>
///   Shared lifecycle of an instrumentation suite: it starts the suite on the instrumentation worker and reports actual
///   completion or failure to adb, so an incomplete check is never reported as passing.
/// </summary>
public abstract class SuiteInstrumentation : Instrumentation {
  /// <summary>Constructs the managed peer requested by Android's instrumentation loader.</summary>
  /// <param name="handle">The Java instrumentation peer handle.</param>
  /// <param name="ownership">The JNI reference ownership policy.</param>
  protected SuiteInstrumentation(IntPtr handle, JniHandleOwnership ownership) : base(handle, ownership) { }

  /// <summary>The line reported to adb when the whole suite completed.</summary>
  protected abstract string PassMessage { get; }

  /// <summary>Runs every assertion of the suite and its deterministic cleanup.</summary>
  /// <returns>Completion after the suite finished; any failure is thrown.</returns>
  protected abstract Task RunSuiteAsync();

  /// <summary>Starts the bounded suite on the instrumentation worker.</summary>
  /// <param name="arguments">Optional adb arguments; none are required.</param>
  public override void OnCreate(Bundle? arguments) {
    base.OnCreate(arguments);
    Start();
  }

  /// <summary>Reports actual completion or failure to adb.</summary>
  public override void OnStart() {
    using var results = new Bundle();
    try {
      RunSuiteAsync().GetAwaiter().GetResult();
      results.PutString("stream", $"PASS: {PassMessage}\n");
      Finish(Result.Ok, results);
    }
    catch (Exception error) {
      results.PutString("stream", $"FAIL: {error}\n");
      Finish(Result.Canceled, results);
    }
  }

  /// <summary>Fails the instrumentation run with the violated observable requirement.</summary>
  /// <param name="condition">The required behavior.</param>
  /// <param name="message">The precise assertion failure.</param>
  /// <exception cref="InvalidOperationException">The required behavior did not occur.</exception>
  protected static void Require(bool condition, string message) {
    if (!condition) throw new InvalidOperationException(message);
  }
}
