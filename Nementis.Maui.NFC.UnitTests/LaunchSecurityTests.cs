using System.Collections.Concurrent;
using System.Text;
using Microsoft.Extensions.Logging;
using Nementis.Maui.NFC.Platforms.iOS;

namespace Nementis.Maui.NFC.Tests;

/// <summary>Verifies the security and privacy rules of launch entries.</summary>
public sealed class LaunchSecurityTests {
  private static readonly DateTimeOffset Now = new(2026, 11, 2, 10, 0, 0, TimeSpan.Zero);
  private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
  private const string BrowsingWeb = IosLaunchInbox.BrowsingWebActivityType;
  private const string MarkerUri = "https://marker-uri.example/secret-5b1d";
  private const string MarkerText = "marker-payload-7c1e";
  private const string MarkerRecordId = "marker-record-id-55ab";
  private static readonly byte[] MarkerUid = [0xDE, 0xAD, 0xBE, 0xEF, 0x13, 0x37, 0x42];

  private static NfcNdefRecord EmptyRecord() => new(NfcNdefTypeNameFormat.Empty, [], null, []);

  private static NfcNdefMessage UriMessage(string uri) => new([NfcNdefRtd.CreateUriRecord(uri)]);

  private static IosLaunchActivity Activity(string? type, NfcNdefMessage? ndef, string? webpage = MarkerUri) =>
    new(new object(), type, ndef, webpage);

  // iOS hands a single empty record to an activity that is not a background tag reading.
  private static IosLaunchActivity SafariStyleLink() => Activity(BrowsingWeb, new([EmptyRecord()]));

  private static NfcNdefMessage MarkerMessage() {
    var text = NfcNdefRtd.CreateTextRecord(MarkerText);
    return new([
      NfcNdefRtd.CreateUriRecord(MarkerUri),
      new(text.TypeNameFormat, text.Type, Encoding.ASCII.GetBytes(MarkerRecordId), text.Payload)]);
  }

  private static NfcLaunchEntry MarkerAndroidEntry() {
    var message = MarkerMessage();
    var snapshot = new NfcTagSnapshot(MarkerUid, ["android.nfc.tech.NfcA", "android.nfc.tech.Ndef"], [NfcProtocol.Ndef],
      new(NfcNdefSupport.Supported, true, 137, true, NfcDataProvenance.Cached), new(NfcDataProvenance.Cached, message));
    return NfcLaunchEntry.FromAndroid(NfcLaunchSource.AndroidNdefDiscovered, NfcLaunchActivation.Cold, Now, message,
      snapshot, true);
  }

  /// <summary>A Safari- or Messages-style universal link is never an NFC entry on any delivery callback.</summary>
  [Fact]
  public void SafariStyleUniversalLinkIsIgnoredOnEveryCallback() {
    var buffer = new NfcLaunchEntryBuffer();
    var inbox = new IosLaunchInbox(() => Now, buffer);
    var seen = new List<IosLaunchObservation>();
    inbox.Observed += seen.Add;
    var application = new object();
    var scene = new object();

    Assert.False(inbox.CaptureLaunch(application, SafariStyleLink()));
    Assert.False(inbox.CaptureContinue(application, SafariStyleLink()));
    Assert.False(inbox.CaptureSceneConnect(scene, [SafariStyleLink()]));
    Assert.False(inbox.CaptureSceneContinue(scene, SafariStyleLink()));

    Assert.Equal(4, seen.Count);
    Assert.All(seen, item => {
      Assert.Equal(IosLaunchOutcome.Ignored, item.Outcome);
      Assert.Null(item.EntryId);
      Assert.Equal(1, item.RecordCount);
    });
    Assert.Null(buffer.Take(application));
    Assert.Null(buffer.Take(scene));
  }

  /// <summary>Only the exact <c>NSUserActivityTypeBrowsingWeb</c> type is accepted, even when NDEF records are present.</summary>
  /// <param name="type">The activity type to reject.</param>
  [Theory]
  [InlineData(null)]
  [InlineData("")]
  [InlineData("com.example.app.handoff")]
  [InlineData("nsuseractivitytypebrowsingweb")]
  [InlineData("NSUserActivityTypeBrowsingWeb ")]
  public void ActivityTypesOtherThanBrowsingWebAreIgnoredEvenWithNdef(string? type) {
    var inbox = new IosLaunchInbox(() => Now);
    var application = new object();
    var activity = Activity(type, UriMessage(MarkerUri));

    Assert.False(IosLaunchInbox.IsBackgroundTagReading(activity));
    Assert.False(inbox.CaptureContinue(application, activity));
    Assert.Null(inbox.TakePending(application));
  }

  /// <summary>A browsing-web activity without at least one record whose TNF is not empty is ignored.</summary>
  [Fact]
  public void BrowsingWebWithoutANonEmptyRecordIsIgnored() {
    var inbox = new IosLaunchInbox(() => Now);
    var application = new object();

    foreach (var ndef in new NfcNdefMessage?[] { null, new([]), new([EmptyRecord()]), new([EmptyRecord(), EmptyRecord()]) }) {
      var activity = Activity(BrowsingWeb, ndef);
      Assert.False(IosLaunchInbox.IsBackgroundTagReading(activity));
      Assert.False(inbox.CaptureLaunch(application, activity));
    }
    Assert.Null(inbox.TakePending(application));
  }

  /// <summary>Empty records do not hide a populated record of a background tag reading.</summary>
  [Fact]
  public void EmptyRecordsAlongsideAPopulatedRecordAreAccepted() {
    var inbox = new IosLaunchInbox(() => Now);
    var application = new object();
    var message = new NfcNdefMessage([EmptyRecord(), NfcNdefRtd.CreateUriRecord("https://example.com/tag")]);

    Assert.True(inbox.CaptureContinue(application, Activity(BrowsingWeb, message, "https://example.com/tag")));

    var entry = inbox.TakePending(application);
    Assert.NotNull(entry);
    Assert.Same(message, entry.Ndef.Message);
    Assert.Equal("https://example.com/tag", entry.PrimaryUri);
  }

  /// <summary>An ignored ordinary deep link neither replaces nor consumes an unconsumed NFC entry.</summary>
  [Fact]
  public void IgnoredUniversalLinkKeepsThePendingNfcEntry() {
    var inbox = new IosLaunchInbox(() => Now);
    var application = new object();

    Assert.True(inbox.CaptureLaunch(application, Activity(BrowsingWeb, UriMessage("https://example.com/tag"))));
    Assert.False(inbox.CaptureContinue(application, SafariStyleLink()));

    Assert.Equal(NfcLaunchActivation.Cold, inbox.TakePending(application)?.Activation);
  }

  /// <summary>The public entry exposes no flag that would suggest verified or trusted content.</summary>
  [Fact]
  public void EntryExposesNoTrustOrVerificationFlag() {
    string[] forbidden = ["verif", "trust", "authentic", "sign", "valid", "secure"];

    var members = typeof(NfcLaunchEntry).GetMembers().Select(member => member.Name);

    Assert.DoesNotContain(members, name => forbidden.Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase)));
  }

  /// <summary>The entry's text representation shows presence and counts only, never the payload, URI or identifier.</summary>
  [Fact]
  public void EntryTextRepresentationRedactsPayloadUriAndIdentifier() {
    var android = MarkerAndroidEntry();
    var ios = NfcLaunchEntry.FromIos(NfcLaunchActivation.Warm, Now, MarkerMessage(), MarkerUri);

    foreach (var entry in new[] { android, ios }) {
      var text = entry.ToString();
      AssertNoMarker(text);
      Assert.Contains(entry.Id.ToString(), text, StringComparison.Ordinal);
      Assert.Contains("PrimaryUri = <redacted>", text, StringComparison.Ordinal);
      Assert.Contains("RecordCount = 2", text, StringComparison.Ordinal);
    }
    Assert.Contains("Snapshot = <redacted>", android.ToString(), StringComparison.Ordinal);
    Assert.Contains("Snapshot = null", ios.ToString(), StringComparison.Ordinal);
    Assert.Equal(MarkerUri, ios.PrimaryUri);
  }

  /// <summary>
  ///   Log capture: every diagnostic surfaced by the launch path (inbox observations, operation results, filter
  ///   rejections, input errors and entries formatted by a host logger) contains no payload, URI or UID.
  /// </summary>
  /// <returns>Completion of the log-capture checks.</returns>
  [Fact]
  public async Task LogCaptureOfTheLaunchPathContainsNoPayloadUriOrUid() {
    var logger = new CapturingLogger();
    var buffer = new NfcLaunchEntryBuffer();
    var inbox = new IosLaunchInbox(() => Now, buffer);
    inbox.Observed += observation => {
      if (logger.IsEnabled(LogLevel.Information)) logger.LogInformation("iOS launch {Observation}", observation);
    };
    var observer = new LoggingObserver(logger);
    var dispatcher = new NfcEventDispatcher();
    var service = new NfcLaunchEntryService(buffer, NfcLaunchEntryCapabilities.Ios(true), () => null, dispatcher,
      new(dispatcher, [observer]));
    service.EntryAvailable += (_, args) => {
      if (logger.IsEnabled(LogLevel.Information)) logger.LogInformation("Entry available {Args}", args);
    };
    var application = new object();
    var native = new object();
    var tagReading = new IosLaunchActivity(native, BrowsingWeb, MarkerMessage(), MarkerUri);

    Assert.True(inbox.CaptureLaunch(application, tagReading));
    Assert.True(inbox.CaptureContinue(application, tagReading));
    Assert.False(inbox.CaptureContinue(application, SafariStyleLink()));
    Assert.False(inbox.CaptureContinue(application, Activity("com.example.app.handoff", MarkerMessage())));
    var delivered = await service.TakePendingAsync();
    if (logger.IsEnabled(LogLevel.Information)) logger.LogInformation("Delivered {Entry}", delivered.Value);

    buffer.Buffer(application, NfcLaunchSlot.ForEntry(MarkerAndroidEntry()));
    var next = await service.TakePendingAsync();
    if (logger.IsEnabled(LogLevel.Information)) logger.LogInformation("Delivered {Entry}", next.Value);
    buffer.Buffer(application, NfcLaunchSlot.ForError(new(NfcErrorCode.InvalidData, "android.intent.tag.missing")));
    var failed = await service.TakePendingAsync();
    buffer.Accept = _ => false;
    Assert.False(inbox.CaptureContinue(application, Activity(BrowsingWeb, MarkerMessage())));
    await observer.WaitForAsync(4);

    Assert.Equal(MarkerUri, delivered.Value?.PrimaryUri);
    Assert.Equal("android.intent.tag.missing", failed.Error?.ReasonCode);
    var log = logger.Text;
    foreach (var expected in new[] { "Captured", "Duplicate", "Ignored", "Rejected", "launch.filter.rejected",
      "android.intent.tag.missing", "PrimaryUri = <redacted>" }) {
      Assert.Contains(expected, log, StringComparison.Ordinal);
    }
    AssertNoMarker(log);
  }

  private static void AssertNoMarker(string text) {
    string[] markers = [
      MarkerUri, "marker-uri.example", "secret-5b1d", MarkerText, MarkerRecordId,
      Convert.ToHexString(MarkerUid), BitConverter.ToString(MarkerUid), string.Join(":", MarkerUid.Select(b => b.ToString("x2"))),
      string.Join(", ", MarkerUid)
    ];
    foreach (var marker in markers) {
      Assert.DoesNotContain(marker, text, StringComparison.OrdinalIgnoreCase);
    }
  }

  private sealed class CapturingLogger : ILogger {
    private readonly ConcurrentQueue<string> _lines = new();

    internal string Text => string.Join(Environment.NewLine, _lines);

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
      Func<TState, Exception?, string> formatter) => _lines.Enqueue(formatter(state, exception));
  }

  // Logs every completed operation the way a host diagnostic observer would.
  private sealed class LoggingObserver(ILogger logger) : INfcOperationObserver {
    private readonly SemaphoreSlim _completed = new(0);
    private int _count;

    public void OnCompleted(NfcResult result) {
      var value = result is NfcResult<NfcLaunchEntry?> { IsSuccess: true } typed ? typed.Value : null;
      if (logger.IsEnabled(LogLevel.Information)) {
        logger.LogInformation("Operation {Context} success {Success} error {Error} value {Value}",
          result.Context, result.IsSuccess, result.Error, value);
      }
      Interlocked.Increment(ref _count);
      _completed.Release();
    }

    internal async Task WaitForAsync(int count) {
      while (Volatile.Read(ref _count) < count) {
        Assert.True(await _completed.WaitAsync(Timeout), "An operation result was not published.");
      }
    }
  }
}
