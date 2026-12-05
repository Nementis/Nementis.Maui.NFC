using System.Security.Cryptography;
using Android.Nfc.Tech;
using Nementis.Maui.NFC.AndroidExtensions;
using Nementis.Maui.NFC.ReferenceApp.Models;
using Nementis.Maui.NFC.ReferenceApp.Services;
using static Nementis.Maui.NFC.ReferenceApp.Services.PortableOperations;

namespace Nementis.Maui.NFC.ReferenceApp.Platforms;

/// <summary>Exercises Android-only wrappers and bounded native borrowing through the library's single owner.</summary>
public static class AndroidOperations {
  /// <summary>Creates explicit reader/writer, destructive and adapter workflows without acquiring a scanner.</summary>
  /// <param name="management">The host-registered public adapter management service.</param>
  /// <param name="notify">Reports native removal separately from command completion.</param>
  /// <param name="subscriptions">Retains removal unsubscriptions until page/session departure.</param>
  /// <returns>Fresh empty command and credential forms.</returns>
  public static IEnumerable<OperationDefinition> Create(IAndroidNfcAdapterManagement management,
    Action<string> notify, ICollection<Action> subscriptions) {
    yield return Define("android.ndef.native-metadata", "Android NDEF / Native-only type and lease metadata", [], _ =>
      new(null, async (tag, report, token) => {
        var opened = await AndroidTag(tag).OpenConnectionAsync<Ndef>(cancellationToken: token);
        report(opened, null);
        if (!opened.IsSuccess) return;
        await using var connection = opened.Value;
        var result = await connection.ExecuteNativeAsync(native =>
          $"Native NDEF type: {native.Type}; connected: {native.IsConnected}; cached writable: {native.IsWritable}; "
          + $"capacity: {native.MaxSize}; can make read-only: {native.CanMakeReadOnly()}. "
          + "These native getters are not a live-message read or a continuing RF-presence guarantee.",
          cancellationToken: token);
        report(result, result.IsSuccess ? result.Value : null);
        report(await connection.CloseAsync(), null);
      }));
    foreach (var send in new[] { false, true }) {
      yield return Define(send ? "android.raw.send" : "android.raw.metadata",
        send ? "Android raw / Exchange exact frame" : "Android raw / Metadata and native timeout",
        send ? [Technology(), Data("Exact native frame; no added framing or CRC"), NativeTimeout(), Deadline()]
          : [Technology(), NativeTimeout(), Deadline()], values => {
            var technology = ParseTechnology(values["Technology"]);
            var nativeTimeout = AndroidRawDisplay.ParseMilliseconds(values["Native timeout"]);
            var deadline = ParseDeadline(values["Deadline"]);
            var frame = send ? AndroidRawDisplay.ParseCommand(values["Data"]) : [];
            return new(send ? MutationWarning : null, async (tag, report, token) => {
              var opened = await AndroidTag(tag).OpenRawConnectionAsync(technology, deadline, cancellationToken: token);
              report(opened, null);
              if (!opened.IsSuccess) return;
              await using var connection = opened.Value;
              if (nativeTimeout is { } milliseconds) {
                var configured = await connection.SetNativeTimeoutAsync(milliseconds, deadline, token);
                report(configured, null);
                if (!configured.IsSuccess) return;
              }
              var metadata = await connection.QueryMetadataAsync(deadline, token);
              report(metadata, metadata.IsSuccess ? AndroidRawDisplay.DescribeMetadata(metadata.Value) : null);
              if (!metadata.IsSuccess) return;
              if (send) {
                var response = await connection.TransceiveAsync(frame, true, deadline, token);
                report(response, response.IsSuccess ? Convert.ToHexString(response.Value.AsSpan()) : null);
              }
              report(await connection.CloseAsync(), null);
            });
          });
    }
    yield return Define("android.native", "Android native / Scoped native command", [
      Technology(), Data("Exact native command; borrowed object never escapes callback"), Deadline()], values => {
        var technology = ParseTechnology(values["Technology"]);
        var command = AndroidRawDisplay.ParseCommand(values["Data"]);
        var deadline = ParseDeadline(values["Deadline"]);
        return new("Advanced native access is not safe by construction. " + MutationWarning, (tag, report, token) =>
          technology switch {
            AndroidNfcRawTechnology.IsoDep => BorrowAsync<IsoDep>(tag, native => native.Transceive(command)!, report, token, deadline),
            AndroidNfcRawTechnology.NfcA => BorrowAsync<NfcA>(tag, native => native.Transceive(command)!, report, token, deadline),
            AndroidNfcRawTechnology.NfcB => BorrowAsync<NfcB>(tag, native => native.Transceive(command)!, report, token, deadline),
            AndroidNfcRawTechnology.NfcF => BorrowAsync<NfcF>(tag, native => native.Transceive(command)!, report, token, deadline),
            AndroidNfcRawTechnology.NfcV => BorrowAsync<NfcV>(tag, native => native.Transceive(command)!, report, token, deadline),
            AndroidNfcRawTechnology.MifareClassic =>
              BorrowAsync<MifareClassic>(tag, native => native.Transceive(command)!, report, token, deadline),
            AndroidNfcRawTechnology.MifareUltralight =>
              BorrowAsync<MifareUltralight>(tag, native => native.Transceive(command)!, report, token, deadline),
            _ => throw new ArgumentOutOfRangeException(nameof(technology))
          });
      });
    yield return Define("android.classic.geometry", "Android Classic / Geometry and native address mappings",
      [Address(int.MaxValue), new("Sector", "Decimal sector index; native bounds checked")], values => {
        var block = Number(values, "Address", int.MaxValue);
        var sector = Number(values, "Sector", int.MaxValue);
        return new(null, async (tag, report, token) => {
          var opened = await AndroidTag(tag).OpenMifareClassicConnectionAsync(cancellationToken: token);
          report(opened, null);
          if (!opened.IsSuccess) return;
          await using var connection = opened.Value;
          var metadata = await connection.QueryClassicMetadataAsync(cancellationToken: token);
          report(metadata, metadata.IsSuccess ? AndroidRawDisplay.DescribeMetadata(metadata.Value) : null);
          if (!metadata.IsSuccess) return;
          var mappedSector = await connection.BlockToSectorAsync(block, cancellationToken: token);
          report(mappedSector, mappedSector.IsSuccess ? $"Block {block} belongs to sector {mappedSector.Value}" : null);
          if (!mappedSector.IsSuccess) return;
          var firstBlock = await connection.SectorToBlockAsync(sector, cancellationToken: token);
          report(firstBlock, firstBlock.IsSuccess ? $"Sector first block: {firstBlock.Value}" : null);
          if (!firstBlock.IsSuccess) return;
          var count = await connection.GetBlockCountInSectorAsync(sector, cancellationToken: token);
          report(count, count.IsSuccess ? $"Sector block count: {count.Value}" : null);
        });
      });
    foreach (var action in new[] { "read", "write", "increment", "decrement", "restore" }) {
      var inputs = new List<OperationInput> {
        new("Key slot", "Explicit A or B"), new("Key", "Exactly six hex credential bytes; never logged", true),
        new("Sector", "Decimal authentication sector"), Address(int.MaxValue)
      };
      if (action == "write") inputs.Add(Data("Exactly sixteen bytes; manufacturer/trailer blocks may be irreversible"));
      if (action is "increment" or "decrement") inputs.Add(new("Amount", "Nonnegative decimal value"));
      if (action is "increment" or "decrement" or "restore")
        inputs.Add(new("Transfer destination", "Required decimal destination; explicit transfer on SAME authenticated lease"));
      yield return Define("android.classic." + action, "Android Classic / Authenticate A/B then " + action,
        inputs.ToArray(), values => {
          var keyType = values["Key slot"].Trim().ToUpperInvariant() switch {
            "A" => AndroidMifareKeyType.A,
            "B" => AndroidMifareKeyType.B,
            _ => throw new FormatException("Select key slot A or B explicitly.")
          };
          var sector = Number(values, "Sector", int.MaxValue);
          var block = Number(values, "Address", int.MaxValue);
          var data = action == "write" ? ProtocolDisplay.ParseBytes(values["Data"], 16) : [];
          var amount = action is "increment" or "decrement" ? Number(values, "Amount", int.MaxValue) : 0;
          var destination = action is "increment" or "decrement" or "restore"
            ? Number(values, "Transfer destination", int.MaxValue) : 0;
          var key = ProtocolDisplay.ParseBytes(values["Key"], 6);
          return new(action == "read" ? null : MutationWarning, async (tag, report, token) => {
            var opened = await AndroidTag(tag).OpenMifareClassicConnectionAsync(cancellationToken: token);
            report(opened, null);
            if (!opened.IsSuccess) return;
            await using var connection = opened.Value;
            var authenticated = await connection.AuthenticateSectorAsync(sector, keyType, key, cancellationToken: token);
            report(authenticated, null);
            if (!authenticated.IsSuccess) return;
            if (action == "read") {
              var read = await connection.ReadBlockAsync(block, cancellationToken: token);
              report(read, read.IsSuccess ? Convert.ToHexString(read.Value.AsSpan()) : null);
              return;
            }
            var changed = action switch {
              "write" => await connection.WriteBlockAsync(block, data, cancellationToken: token),
              "increment" => await connection.IncrementAsync(block, amount, cancellationToken: token),
              "decrement" => await connection.DecrementAsync(block, amount, cancellationToken: token),
              _ => await connection.RestoreAsync(block, cancellationToken: token)
            };
            report(changed, null);
            if (changed.IsSuccess && action != "write")
              report(await connection.TransferAsync(destination, cancellationToken: token),
                "Explicit transfer of temporary register; no automatic verification.");
          }, () => CryptographicOperations.ZeroMemory(key));
        });
    }
    foreach (var action in new[] { "metadata", "read", "write" }) {
      yield return Define("android.ultralight." + action, "Android Ultralight / " + action,
        action == "metadata" ? [] : action == "read" ? [Address(255)] : [Address(255), Data("Exactly four bytes")], values => {
          var page = action != "metadata" ? Number(values, "Address", 255) : 0;
          var data = action == "write" ? ProtocolDisplay.ParseBytes(values["Data"], 4) : [];
          return new(action == "write" ? MutationWarning : null, async (tag, report, token) => {
            var opened = await AndroidTag(tag).OpenMifareUltralightConnectionAsync(cancellationToken: token);
            report(opened, null);
            if (!opened.IsSuccess) return;
            await using var connection = opened.Value;
            if (action == "metadata") {
              var result = await connection.QueryUltralightMetadataAsync(cancellationToken: token);
              report(result, result.IsSuccess ? AndroidRawDisplay.DescribeMetadata(result.Value) : null);
            }
            else if (action == "read") {
              var result = await connection.ReadPagesAsync(page, cancellationToken: token);
              report(result, result.IsSuccess ? Convert.ToHexString(result.Value.AsSpan()) : null);
            }
            else report(await connection.WritePageAsync(page, data, cancellationToken: token), null);
          });
        });
    }
    yield return Define("android.barcode", "Android Barcode / Discovery metadata only", [], _ => new(null, (tag, _, _) => {
      var barcode = AndroidTag(tag).Barcode;
      notify(barcode is null ? "No native Barcode metadata. No read/write transport was invented."
        : $"Native type: {barcode.NativeType}; barcode: {(barcode.Barcode is { } bytes ? Convert.ToHexString(bytes.AsSpan())
          : "not supplied")}");
      return Task.CompletedTask;
    }));
    foreach (var lockAfter in new[] { false, true }) {
      yield return Define(lockAfter ? "android.format.lock" : "android.format",
        lockAfter ? "Android / Format AND permanently lock" : "Android / Format with initial NDEF message",
        [new("Message hex", "Complete initial NDEF wire message, including at least one valid record")], values => {
          var message = ParseMessage(values["Message hex"]);
          return new((lockAfter ? "IRREVERSIBLE format AND lock. " : "Explicit formatting, not a write fallback. ") + MutationWarning,
            async (tag, report, token) => {
              var view = View<IAndroidNdefFormatableTag>(tag);
              report(lockAfter ? await view.FormatReadOnlyAsync(message, token) : await view.FormatAsync(message, token), null);
            });
        });
    }
    yield return Define("android.ignore", "Android / Ignore with native removal notification",
      [new("Debounce", "Nonnegative decimal milliseconds; not a universal presence detector")], values => {
        var debounce = Number(values, "Debounce", int.MaxValue);
        return new("Ignore ends this tag handle and cannot be undone. Removal notification is not guaranteed.",
          async (tag, report, token) => {
            var view = View<IAndroidNfcIgnoreTag>(tag);
            EventHandler removed = (_, _) => notify("Android reported native removal (not a universal presence guarantee).");
            view.NativeRemoved += removed;
            subscriptions.Add(() => view.NativeRemoved -= removed);
            var result = await view.IgnoreAsync(debounce, token);
            report(result, null);
            if (!result.IsSuccess) view.NativeRemoved -= removed;
          });
      });
    yield return new("android.adapter", "Android adapter / Guarded state and metadata", false, [], _ =>
      new(null, async (_, report, token) => {
        var result = await management.GetInfoAsync(token);
        report(result, result.IsSuccess ? AndroidManagementDisplay.Describe(result.Value) : null);
        await management.WhenIdleAsync();
      }));
    foreach (var page in Enum.GetValues<AndroidNfcSettingsPage>())
      yield return new("android.settings." + page, "Android settings / " + page, false, [], _ =>
        new(null, async (_, report, token) => report(await management.OpenSettingsAsync(page, token),
          "Settings navigation does not enable NFC or certify permission.")));
    foreach (var enabled in new[] { false, true })
      yield return new("android.radio." + enabled, $"Android / Explain restricted radio {(enabled ? "enable" : "disable")}",
        false, [], _ => new(null, async (_, report, token) =>
          report(await management.SetRadioEnabledAsync(enabled, token), null)));
  }

  /// <summary>Rejects absent native tag support rather than casting a portable view unsafely.</summary>
  /// <param name="tag">The selected discovery.</param>
  /// <returns>The Android lifetime sharing all portable/native connection arbitration.</returns>
  /// <exception cref="NotSupportedException">This discovery does not expose Android technology access.</exception>
  private static IAndroidNfcTag AndroidTag(INfcTag? tag) => tag as IAndroidNfcTag
    ?? throw new NotSupportedException("The selected discovery does not expose Android technology access.");

  /// <summary>Builds an exact technology selector without silently choosing the first advertised technology.</summary>
  /// <returns>The initially empty native transport form.</returns>
  private static OperationInput Technology() => new("Technology", string.Join(", ", Enum.GetNames<AndroidNfcRawTechnology>()));

  /// <summary>Builds the optional native timeout argument.</summary>
  /// <returns>A timeout form independent of the software deadline.</returns>
  private static OperationInput NativeTimeout() =>
    new("Native timeout", "Positive milliseconds or blank; NFC-B/V reject native timeout changes");

  /// <summary>Builds the optional acquisition/command deadline argument.</summary>
  /// <returns>A software timeout form.</returns>
  private static OperationInput Deadline() => new("Deadline", "Positive software milliseconds or blank; independent-close interruption");

  /// <summary>Validates an explicitly named exact native transport.</summary>
  /// <param name="text">The enum name, not a native technology list to guess from.</param>
  /// <returns>The requested supported wrapper type.</returns>
  /// <exception cref="FormatException">No exact defined name was supplied.</exception>
  private static AndroidNfcRawTechnology ParseTechnology(string text) =>
    Enum.TryParse<AndroidNfcRawTechnology>(text, true, out var value) && Enum.IsDefined(value)
      && !int.TryParse(text, out _) ? value : throw new FormatException("Enter one exact native technology name.");

  /// <summary>Parses a finite, positive optional software deadline.</summary>
  /// <param name="text">Milliseconds or blank.</param>
  /// <returns>A duration or null for no additional deadline.</returns>
  /// <exception cref="FormatException">The duration is invalid.</exception>
  private static TimeSpan? ParseDeadline(string text) =>
    AndroidRawDisplay.ParseMilliseconds(text) is { } value ? TimeSpan.FromMilliseconds(value) : null;

  /// <summary>Executes one native command on a worker under a deterministic exclusive lease.</summary>
  /// <typeparam name="T">The exact native binding selected by the user.</typeparam>
  /// <param name="tag">The selected discovery.</param>
  /// <param name="command">The synchronous native call; neither binding nor native buffers escape.</param>
  /// <param name="report">The original-outcome presenter.</param>
  /// <param name="token">The operation cancellation request.</param>
  /// <param name="deadline">The independent software acquisition/command timeout.</param>
  /// <returns>Completion of acquisition, the single native command and asynchronous release.</returns>
  private static async Task BorrowAsync<T>(INfcTag? tag, Func<T, byte[]> command, Action<NfcResult, string?> report,
    CancellationToken token, TimeSpan? deadline) where T : Java.Lang.Object, ITagTechnology {
    var opened = await AndroidTag(tag).OpenConnectionAsync<T>(deadline, cancellationToken: token);
    report(opened, null);
    if (!opened.IsSuccess) return;
    await using var connection = opened.Value;
    var result = await connection.ExecuteNativeAsync(command, true, deadline, token);
    report(result, result.IsSuccess ? Convert.ToHexString(result.Value) : null);
    report(await connection.CloseAsync(), null);
  }
}
