using Nementis.Maui.NFC;
using Nementis.Maui.NFC.Examples;
using Xunit;

namespace Nementis.Maui.NFC.SimpleApp.Tests;

/// <summary>Verifies that completion presentation retains the original outcome rather than executing NFC work.</summary>
public sealed class CompletionObserverTests {
  /// <summary>Preserves result identity, correlation and known mutation effects in exactly one notification.</summary>
  [Fact]
  public void ForwardsOriginalResultOnce() {
    var observer = new CompletionObserver();
    var result = NfcResult.Success(NfcOperationContext.Create());
    var received = new List<NfcResult>();
    observer.Completed += (_, value) => received.Add(value);
    observer.OnCompleted(result);
    Assert.Same(result, Assert.Single(received));
  }

  /// <summary>Rejects a null outcome instead of publishing an unusable completion.</summary>
  [Fact]
  public void RejectsNullResult() =>
    Assert.Throws<ArgumentNullException>(() => new CompletionObserver().OnCompleted(null!));
}
