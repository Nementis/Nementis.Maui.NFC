using UIKit;

namespace Nementis.Maui.NFC.ReferenceApp;

/// <summary>Provides the native iOS process entry point.</summary>
public static class Program {
  /// <summary>Starts UIKit with the reference host's application delegate.</summary>
  /// <param name="args">The native process arguments.</param>
  public static void Main(string[] args) => UIApplication.Main(args, null, typeof(AppDelegate));
}
