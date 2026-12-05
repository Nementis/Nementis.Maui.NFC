using System.Collections.Immutable;

namespace Nementis.Maui.NFC.Tests;

/// <summary>Provides the provider-independent expectations shared by the conformance suite and its negative self-test.</summary>
internal static class NfcConformance {
  /// <summary>The text stored by every fixture's tag before the suite mutates it.</summary>
  internal const string InitialText = "Original";

  /// <summary>Bounds every asynchronous wait so a broken provider fails instead of hanging the suite.</summary>
  internal static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

  /// <summary>Describes one portable protocol view and the feature reports that declare it.</summary>
  /// <param name="View">The portable view interface requested through <see cref="INfcTag.GetProtocol{TProtocol}"/>.</param>
  /// <param name="Get">Requests the view from a tag without performing native I/O.</param>
  /// <param name="Features">The features whose report must agree with the view's presence.</param>
  internal sealed record ViewDeclaration(Type View, Func<INfcTag, INfcTagProtocol?> Get, ImmutableArray<NfcFeature> Features);

  /// <summary>Gets every portable view together with the capability features declaring it.</summary>
  internal static ImmutableArray<ViewDeclaration> Views { get; } = [
    new(typeof(INfcNdefTag), tag => tag.GetProtocol<INfcNdefTag>(), [NfcFeature.NdefRead, NfcFeature.NdefWrite]),
    new(typeof(INfcNdefReadOnlyTag), tag => tag.GetProtocol<INfcNdefReadOnlyTag>(), [NfcFeature.NdefMakeReadOnly]),
    new(typeof(INfcIso7816Tag), tag => tag.GetProtocol<INfcIso7816Tag>(), [NfcFeature.Iso7816]),
    new(typeof(INfcIso15693Tag), tag => tag.GetProtocol<INfcIso15693Tag>(), [NfcFeature.Iso15693]),
    new(typeof(INfcFeliCaTag), tag => tag.GetProtocol<INfcFeliCaTag>(), [NfcFeature.FeliCa]),
    new(typeof(INfcMifareUltralightTag), tag => tag.GetProtocol<INfcMifareUltralightTag>(), [NfcFeature.Mifare])
  ];

  /// <summary>Gets one feature report, failing when the tag omits a feature the suite relies on.</summary>
  /// <param name="tag">The tag whose report is inspected.</param>
  /// <param name="feature">The required feature.</param>
  /// <returns>The single declared report.</returns>
  internal static NfcFeatureCapability Feature(INfcTag tag, NfcFeature feature) =>
    Assert.Single(tag.Capabilities.Features, item => item.Feature == feature);

  /// <summary>Determines whether a report declares an implemented feature that is usable now.</summary>
  /// <param name="capability">The feature report, or null when the tag omits the feature.</param>
  /// <returns>True for native or adapted support with ready availability.</returns>
  internal static bool IsUsable(NfcFeatureCapability? capability) =>
    capability is {
      Support: NfcImplementationSupport.Native or NfcImplementationSupport.Adapted,
      Availability: NfcAvailability.Ready
    };

  /// <summary>
  ///   Requires the declared capabilities and the exposed portable views of a valid tag to agree in both directions:
  ///   an exposed view needs a usable declaring feature, and every usable declared feature needs its view.
  /// </summary>
  /// <param name="tag">The valid tag being checked.</param>
  /// <exception cref="Xunit.Sdk.XunitException">The tag misdeclares at least one view.</exception>
  internal static void AssertViewsMatchCapabilities(INfcTag tag) {
    Assert.True(tag.IsValid, "Capability/view agreement is defined only for a valid tag lifetime.");
    var features = tag.Capabilities.Features;
    Assert.Equal(features.Length, features.Select(item => item.Feature).Distinct().Count());
    foreach (var declaration in Views) {
      var view = declaration.Get(tag);
      var usable = declaration.Features.Where(feature =>
        IsUsable(features.FirstOrDefault(item => item.Feature == feature))).ToArray();
      if (view is null) {
        Assert.True(usable.Length == 0,
          $"{declaration.View.Name} is hidden although {string.Join(", ", usable)} is declared usable.");
      }
      else if (declaration.View == typeof(INfcNdefReadOnlyTag) && usable.Length == 0) {
        // Like Android, a lock view may stay exposed on an already read-only tag to report alreadyReadOnly.
        Assert.Equal("ndef.readOnly.alreadyReadOnly",
          features.Single(item => item.Feature == NfcFeature.NdefMakeReadOnly).ReasonCode);
        Assert.Equal(tag.Id, view.TagId);
      }
      else {
        Assert.True(usable.Length > 0,
          $"{declaration.View.Name} is exposed without a usable declaration of {string.Join(" or ", declaration.Features)}.");
        Assert.Equal(tag.Id, view.TagId);
      }
    }
  }

  /// <summary>Decodes the single English text record that every fixture stores.</summary>
  /// <param name="message">The live message read from the tag.</param>
  /// <returns>The decoded text.</returns>
  internal static string Text(NfcNdefMessage? message) {
    Assert.NotNull(message);
    var decoded = NfcNdefRtd.DecodeTextRecord(Assert.Single(message.Records));
    Assert.True(decoded.IsSuccess, decoded.Error?.ReasonCode);
    return decoded.Value.Text;
  }

  /// <summary>Creates the one-record message written by the suite.</summary>
  /// <param name="text">The text payload.</param>
  /// <returns>A valid English text message.</returns>
  internal static NfcNdefMessage Message(string text) => new([NfcNdefRtd.CreateTextRecord(text, "en")]);

  /// <summary>
  ///   Waits until a workflow that owns its session has activated it and subscribed to discovery, so a tag published
  ///   next reaches that workflow instead of the instant before it listens.
  /// </summary>
  /// <param name="service">The production service whose current session is observed.</param>
  /// <returns>The active session observed by a discovery subscriber.</returns>
  /// <exception cref="TimeoutException">No listening session appeared within <see cref="Timeout"/>.</exception>
  internal static async Task<INfcScanSession> WaitForListenerAsync(INfcService service) {
    var coordinator = Assert.IsType<NfcCoordinator>(service);
    var elapsed = System.Diagnostics.Stopwatch.StartNew();
    while (true) {
      if (coordinator.CurrentSession is NfcScanSession {
        State: NfcSessionState.Active, HasDiscoverySubscribers: true
      } session) {
        return session;
      }
      if (elapsed.Elapsed > Timeout) throw new TimeoutException("No active session subscribed to discovery.");
      await Task.Delay(5);
    }
  }

  /// <summary>Converts a no-value write outcome into the value-bearing result expected by a single-tap operation.</summary>
  /// <param name="write">The committed write outcome.</param>
  /// <returns>The same context, failure and effects, with <see langword="true"/> as the successful value.</returns>
  internal static NfcResult<bool> Written(NfcResult write) => write.IsSuccess
    ? NfcResult<bool>.Success(write.Context, true, write.Effects)
    : NfcResult<bool>.Failure(write.Context, write.Error!, write.Effects);
}

/// <summary>Represents a protocol view that no provider implements, used to verify unknown view requests.</summary>
public interface IUnknownConformanceView : INfcTagProtocol {
}

/// <summary>
///   Delegates to a real provider tag while hiding views or replacing its capability report,
///   proving that the conformance agreement check fails on a misdeclaring provider.
/// </summary>
/// <param name="inner">The real tag supplying identity, lifetime and views.</param>
/// <param name="capabilities">Rewrites the inner capability report.</param>
/// <param name="hidden">The view interfaces suppressed despite their declaration.</param>
internal sealed class MisdeclaredTag(INfcTag inner, Func<NfcCapabilitySnapshot, NfcCapabilitySnapshot> capabilities,
  params Type[] hidden) : INfcTag {
  /// <inheritdoc />
  public Guid Id => inner.Id;
  /// <inheritdoc />
  public Guid SessionId => inner.SessionId;
  /// <inheritdoc />
  public bool IsValid => inner.IsValid;
  /// <inheritdoc />
  public NfcTagSnapshot Snapshot => inner.Snapshot;
  /// <inheritdoc />
  public NfcCapabilitySnapshot Capabilities => capabilities(inner.Capabilities);
  /// <inheritdoc />
  public event EventHandler<NfcInvalidatedEventArgs>? Invalidated {
    add => inner.Invalidated += value;
    remove => inner.Invalidated -= value;
  }
  /// <inheritdoc />
  public TProtocol? GetProtocol<TProtocol>() where TProtocol : class, INfcTagProtocol =>
    hidden.Contains(typeof(TProtocol)) ? null : inner.GetProtocol<TProtocol>();

  /// <summary>Rewrites one feature report while keeping the rest of the original capability snapshot.</summary>
  /// <param name="snapshot">The original report.</param>
  /// <param name="feature">The feature to rewrite.</param>
  /// <param name="rewrite">The replacement factory.</param>
  /// <returns>A new report with the same diagnostics.</returns>
  internal static NfcCapabilitySnapshot Rewrite(NfcCapabilitySnapshot snapshot, NfcFeature feature,
    Func<NfcFeatureCapability, NfcFeatureCapability> rewrite) =>
    new(snapshot.Features.Select(item => item.Feature == feature ? rewrite(item) : item), snapshot.Diagnostics, snapshot.Discovery);
}
