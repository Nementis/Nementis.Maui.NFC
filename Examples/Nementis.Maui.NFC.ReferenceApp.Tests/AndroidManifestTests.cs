using System.Xml.Linq;
using Xunit;

namespace Nementis.Maui.NFC.ReferenceApp.Tests;

/// <summary>Tests the Android application's explicit network policy using its production manifest.</summary>
public sealed class AndroidManifestTests {
  /// <summary>Disables cleartext traffic explicitly, including on Android versions that otherwise allow it by default.</summary>
  [Fact]
  public void ApplicationExplicitlyDisablesCleartextTraffic() {
    using var stream = typeof(AndroidManifestTests).Assembly.GetManifestResourceStream("ReferenceApp.AndroidManifest.xml");
    Assert.NotNull(stream);
    var application = XDocument.Load(stream).Root?.Element("application");
    Assert.NotNull(application);
    XNamespace android = "http://schemas.android.com/apk/res/android";
    Assert.Equal("false", (string?)application.Attribute(android + "usesCleartextTraffic"));
  }
}
