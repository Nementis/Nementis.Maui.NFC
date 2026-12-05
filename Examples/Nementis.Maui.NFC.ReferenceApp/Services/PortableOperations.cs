using System.Collections.Immutable;
using Nementis.Maui.NFC.ReferenceApp.Models;

namespace Nementis.Maui.NFC.ReferenceApp.Services;

/// <summary>Builds portable consumers solely from operation contracts, not native handles or sample page behavior.</summary>
public static class PortableOperations {
  /// <summary>The name of the read-back verification input of the NDEF write workflows.</summary>
  private const string VerifyInput = "Verify";

  /// <summary>Gets the consent required for every command with possible data or application-state effects.</summary>
  public const string MutationWarning =
    "Use only an authorized disposable tag. This may replace data or change authentication, value or lock state. "
    + "Completed is not verified application success. Cancellation can leave unknown effects. No automatic replay occurs.";

  /// <summary>Creates NDEF, protocol capabilities, APDU, ISO 15693, FeliCa and Ultralight workflows.</summary>
  /// <returns>Fresh argument forms without prefilled commands, keys or memory addresses.</returns>
  public static IEnumerable<OperationDefinition> Create() {
    yield return Define("ndef.status", "NDEF / Query status", [], _ => new(null, async (tag, report, token) => {
      var result = await View<INfcNdefTag>(tag).QueryStatusAsync(token);
      report(result, result.IsSuccess ? NfcDisplay.DescribeStatus(result.Value) : null);
    }));
    yield return Define("ndef.read", "NDEF / Live read", [], _ => new(null, async (tag, report, token) => {
      var result = await View<INfcNdefTag>(tag).ReadAsync(token);
      report(result, result.IsSuccess ? DescribeNdef(result.Value) : null);
    }));
    yield return NdefWrite("ndef.text", "NDEF / Write UTF-8 text", [
      new("Text", "Full replacement message text"), new("Language", "ASCII language tag, e.g. en")],
      values => new([NfcNdefRtd.CreateTextRecord(values["Text"], values["Language"])]));
    yield return NdefWrite("ndef.utf16", "NDEF / Write UTF-16 text", [
      new("Text", "Full replacement message text"), new("Language", "ASCII language tag, e.g. en")],
      values => new([NfcNdefRtd.CreateTextRecord(values["Text"], values["Language"], NfcNdefTextEncoding.Utf16)]));
    yield return NdefWrite("ndef.uri", "NDEF / Write URI", [new("URI", "Complete URI; displayed, never opened")],
      values => new([NfcNdefRtd.CreateUriRecord(values["URI"])]));
    yield return NdefWrite("ndef.message", "NDEF / Write full binary or multi-record message", [
      new("Message hex", "Complete serialized NDEF message; every TNF/type/ID/payload is retained")],
      values => ParseMessage(values["Message hex"]));
    yield return Define("ndef.launch", "NDEF / Write launch tag (https URI first, optional AAR)", [
      new("Link", $"Absolute https URL, e.g. https://{LaunchSetup.Host}{LaunchSetup.PathPrefix}/test"),
      new("Android package", $"Optional Android Application Record, e.g. {LaunchSetup.AndroidPackage}; blank omits it"),
      new(VerifyInput, "Enter yes for one read-back, no to omit verification"),
      new("Lock", "Enter yes to make the tag permanently read-only after writing, otherwise no")], values => {
        var package = string.IsNullOrWhiteSpace(values["Android package"]) ? null : values["Android package"].Trim();
        var launch = LaunchTagWriter.Create(values["Link"].Trim(), package);
        var verify = YesNo(values[VerifyInput], VerifyInput);
        var lockTag = YesNo(values["Lock"], "Lock");
        return new($"Replace ALL NDEF records with a {launch.SerializedLength}-byte launch message."
          + (lockTag ? " IRREVERSIBLE: the tag is then permanently locked." : " This does not lock the tag.") + " " + MutationWarning,
          async (tag, report, token) => report(await LaunchTagWriter.WriteAsync(
            tag ?? throw new NotSupportedException("Discover a tag before writing."), launch, verify, lockTag, token), null));
      });
    yield return Define("ndef.lock", "NDEF / Make permanently read-only", [], _ =>
      new("IRREVERSIBLE: permanently lock this disposable tag. " + MutationWarning,
        async (tag, report, token) => report(await View<INfcNdefReadOnlyTag>(tag).MakeReadOnlyAsync(token), null)));

    foreach (var protocol in Enum.GetValues<NfcProtocol>().Where(value => value != NfcProtocol.Ndef)) {
      yield return Define($"protocol.{protocol}.capabilities", $"{protocol} / Query exact commands and limits", [], _ =>
        new(null, async (tag, report, token) => {
          INfcProtocolView view = protocol switch {
            NfcProtocol.Iso7816 => View<INfcIso7816Tag>(tag),
            NfcProtocol.Iso15693 => View<INfcIso15693Tag>(tag),
            NfcProtocol.FeliCa => View<INfcFeliCaTag>(tag),
            _ => View<INfcMifareUltralightTag>(tag)
          };
          var result = await view.QueryCapabilitiesAsync(token);
          report(result, result.IsSuccess ? ProtocolDisplay.Describe(result.Value) : null);
        }));
    }

    yield return Define("apdu.once", "ISO 7816 / One-shot APDU", ApduInputs(false), values => {
      var command = ProtocolDisplay.ParseApdu(values["Header"], values["Data"], values["Le"]);
      return new(MutationWarning, async (tag, report, token) => {
        var result = await View<INfcIso7816Tag>(tag).SendAsync(command, token);
        report(result, result.IsSuccess ? ProtocolDisplay.Describe(result.Value) : null);
      });
    });
    yield return Define("apdu.retained", "ISO 7816 / Retained conditional APDU sequence", ApduInputs(true), values => {
      var first = ProtocolDisplay.ParseApdu(values["Header"], values["Data"], values["Le"]);
      var second = ProtocolDisplay.ParseApdu(values["Second header"], values["Second data"], values["Second Le"]);
      var expectedStatus = ProtocolDisplay.ParseBytes(values["Continue only on SW"], 2);
      return new(MutationWarning, async (tag, report, token) => {
        var opened = await View<INfcIso7816Tag>(tag).OpenConnectionAsync(token);
        report(opened, null);
        if (!opened.IsSuccess) return;
        await using var connection = opened.Value;
        var response = await connection.SendAsync(first, token);
        report(response, response.IsSuccess ? ProtocolDisplay.Describe(response.Value) : null);
        if (!response.IsSuccess || response.Value.Sw1 != expectedStatus[0] || response.Value.Sw2 != expectedStatus[1]) return;
        var next = await connection.SendAsync(second, token);
        report(next, next.IsSuccess ? ProtocolDisplay.Describe(next.Value) : null);
      });
    });
    yield return Define("v.read", "ISO 15693 / Read single block", [Address(255)], values => {
      var address = Number(values, "Address", 255);
      return new(null, async (tag, report, token) => {
        var result = await View<INfcIso15693Tag>(tag).ReadSingleBlockAsync((byte)address, cancellationToken: token);
        report(result, result.IsSuccess ? ProtocolDisplay.Describe(result.Value) : null);
      });
    });
    yield return Define("v.write", "ISO 15693 / Write single block", [Address(255), Data("Complete block, 1-32 bytes")], values => {
      var address = Number(values, "Address", 255);
      var data = Bytes(values, "Data", 1, 32);
      return new(MutationWarning, async (tag, report, token) => {
        var result = await View<INfcIso15693Tag>(tag).WriteSingleBlockAsync((byte)address, data, cancellationToken: token);
        report(result, result.IsSuccess ? ProtocolDisplay.Describe(result.Value) : null);
      });
    });
    yield return Define("v.custom", "ISO 15693 / Manufacturer custom command", [
      new("Command", "One hex byte A0-DF"), new("Manufacturer", "One nonzero assigned hex byte"),
      Data("Parameters only; exclude flags, command, manufacturer, UID and CRC")], values => {
        var command = ProtocolDisplay.ParseBytes(values["Command"], 1)[0];
        var manufacturer = ProtocolDisplay.ParseBytes(values["Manufacturer"], 1)[0];
        if (command is < 0xA0 or > 0xDF || manufacturer == 0) throw new FormatException("Invalid command or manufacturer range.");
        var data = ProtocolDisplay.ParseBytes(values["Data"]);
        return new(MutationWarning, async (tag, report, token) => {
          var result = await View<INfcIso15693Tag>(tag).CustomCommandAsync(command, manufacturer, data, true, cancellationToken: token);
          report(result, result.IsSuccess ? ProtocolDisplay.Describe(result.Value) : null);
        });
      });
    foreach (var write in new[] { false, true }) {
      yield return Define(write ? "f.write" : "f.read", $"FeliCa / {(write ? "Write" : "Read")} without encryption", write
        ? [new("Services", "1-16 semantic hex codes separated by spaces, e.g. 090F"),
          new("Blocks", "1-15 serviceIndex:blockNumber decimal pairs, e.g. 0:12 0:13"), Data("16 bytes per block")]
        : [new("Services", "1-16 semantic hex codes separated by spaces, e.g. 090F"),
          new("Blocks", "1-15 serviceIndex:blockNumber decimal pairs, e.g. 0:12 0:13")], values => {
            var services = ParseServices(values["Services"]);
            var blocks = ParseBlocks(values["Blocks"], services.Length);
            var data = write ? ProtocolDisplay.ParseBytes(values["Data"], blocks.Length * 16) : [];
            return new(write ? MutationWarning : null, async (tag, report, token) => {
              var view = View<INfcFeliCaTag>(tag);
              var result = write ? await view.WriteWithoutEncryptionAsync(services, blocks, data, token)
                : await view.ReadWithoutEncryptionAsync(services, blocks, token);
              report(result, result.IsSuccess ? ProtocolDisplay.Describe(result.Value) : null);
            });
          });
    }
    yield return Define("ultralight.read", "MIFARE portable / Read four pages", [Address(255)], values => {
      var page = Number(values, "Address", 255);
      return new(null, async (tag, report, token) => {
        var result = await View<INfcMifareUltralightTag>(tag).ReadFourPagesAsync((byte)page, token);
        report(result, result.IsSuccess ? Convert.ToHexString(result.Value.AsSpan()) : null);
      });
    });
    yield return Define("ultralight.write", "MIFARE portable / Write page", [Address(255), Data("Exactly four bytes")], values => {
      var page = Number(values, "Address", 255);
      var data = ProtocolDisplay.ParseBytes(values["Data"], 4);
      return new(MutationWarning, async (tag, report, token) =>
        report(await View<INfcMifareUltralightTag>(tag).WritePageAsync((byte)page, data, token), null));
    });
  }

  /// <summary>Creates a tag-bound operation descriptor.</summary>
  /// <param name="id">The stable coverage key.</param>
  /// <param name="title">The operation label.</param>
  /// <param name="inputs">The argument form.</param>
  /// <param name="prepare">The pre-presentation validator.</param>
  /// <returns>A workflow requiring a current discovery.</returns>
  public static OperationDefinition Define(string id, string title, OperationInput[] inputs,
    Func<IReadOnlyDictionary<string, string>, PreparedOperation> prepare) => new(id, title, true, inputs, prepare);

  /// <summary>Obtains an exact supported view without inferring support from discovery mode.</summary>
  /// <typeparam name="T">The required portable or native operation view.</typeparam>
  /// <param name="tag">The current discovery lifetime.</param>
  /// <returns>The exact view provided by this discovery.</returns>
  /// <exception cref="NotSupportedException">The selected tag/provider does not expose this view.</exception>
  public static T View<T>(INfcTag? tag) where T : class, INfcTagProtocol =>
    tag?.GetProtocol<T>()
      ?? throw new NotSupportedException($"The current tag/provider does not expose {typeof(T).Name}. No fallback was attempted.");

  /// <summary>Creates a decimal native address input without assuming a safe memory location.</summary>
  /// <param name="maximum">The inclusive address limit.</param>
  /// <returns>The initially empty address form.</returns>
  public static OperationInput Address(int maximum) => new("Address", $"Decimal 0-{maximum}; consult the tag memory map");

  /// <summary>Creates a binary data input.</summary>
  /// <param name="hint">The required framing and byte count.</param>
  /// <returns>An initially empty hex form.</returns>
  public static OperationInput Data(string hint) => new("Data", "Hex: " + hint);

  /// <summary>Reads an explicit decimal argument.</summary>
  /// <param name="values">The captured argument strings.</param>
  /// <param name="name">The argument name.</param>
  /// <param name="maximum">The inclusive upper bound.</param>
  /// <returns>The validated integer.</returns>
  /// <exception cref="FormatException">The value is absent, malformed or outside the range.</exception>
  public static int Number(IReadOnlyDictionary<string, string> values, string name, int maximum) =>
    ProtocolDisplay.ParseNumber(values[name], maximum);

  /// <summary>Validates a variable-length binary argument.</summary>
  /// <param name="values">The captured arguments.</param>
  /// <param name="name">The binary argument name.</param>
  /// <param name="minimum">The inclusive minimum byte count.</param>
  /// <param name="maximum">The inclusive maximum byte count.</param>
  /// <returns>Newly allocated, validated bytes.</returns>
  /// <exception cref="FormatException">The encoding or size is invalid.</exception>
  public static byte[] Bytes(IReadOnlyDictionary<string, string> values, string name, int minimum, int maximum) {
    var data = ProtocolDisplay.ParseBytes(values[name]);
    return data.Length >= minimum && data.Length <= maximum ? data
      : throw new FormatException($"{name} requires {minimum}-{maximum} bytes.");
  }

  /// <summary>Parses a complete message through the production serializer rather than inventing a second codec.</summary>
  /// <param name="hex">The complete NDEF wire message.</param>
  /// <returns>The immutable decoded records.</returns>
  /// <exception cref="FormatException">The message is malformed.</exception>
  public static NfcNdefMessage ParseMessage(string hex) {
    var decoded = NfcNdefSerializer.Deserialize(ProtocolDisplay.ParseBytes(hex));
    return decoded.IsSuccess ? decoded.Value : throw new FormatException(decoded.Error!.ReasonCode);
  }

  /// <summary>Shows decoded data and all original record fields, including identifiers on recognized Text/URI records.</summary>
  /// <param name="data">The immutable discovery or live data; absence remains distinct from an empty message.</param>
  /// <returns>Provenance, semantic decoding and complete TNF/type/identifier/payload hex without opening URLs.</returns>
  public static string DescribeNdef(NfcNdefData data) {
    var raw = data.Message is null ? "" : string.Join("\n", data.Message.Records.Select((record, index) =>
      $"Raw record {index + 1}: TNF={record.TypeNameFormat}; type={Convert.ToHexString(record.Type.AsSpan())}; "
      + $"ID={Convert.ToHexString(record.Identifier.AsSpan())}; payload={Convert.ToHexString(record.Payload.AsSpan())}"));
    return $"Provenance: {data.Provenance}\n{NfcDisplay.DescribeRecords(data)}\n{raw}";
  }

  /// <summary>Builds a separately confirmed, optionally verified full-message write.</summary>
  /// <param name="id">The stable operation key.</param>
  /// <param name="title">The displayed operation label.</param>
  /// <param name="inputs">The message argument form.</param>
  /// <param name="messageFactory">Creates the complete replacement message from captured input.</param>
  /// <returns>A validated portable write workflow.</returns>
  private static OperationDefinition NdefWrite(string id, string title, OperationInput[] inputs,
    Func<IReadOnlyDictionary<string, string>, NfcNdefMessage> messageFactory) =>
    Define(id, title, [.. inputs, new(VerifyInput, "Enter yes for one read-back, no to omit verification")], values => {
      var message = messageFactory(values);
      _ = NfcNdefSerializer.GetSerializedLength(message);
      var verify = YesNo(values[VerifyInput], VerifyInput);
      return new("Replace ALL NDEF records. This does not format or lock. " + MutationWarning,
        async (tag, report, token) => report(await View<INfcNdefTag>(tag).WriteAsync(message, new(verify), token), null));
    });

  /// <summary>Parses an explicit yes/no argument.</summary>
  /// <param name="value">The captured text.</param>
  /// <param name="name">The argument name used in the error.</param>
  /// <returns>True for yes, false for no.</returns>
  /// <exception cref="FormatException">The value is neither yes nor no.</exception>
  private static bool YesNo(string value, string name) => value.Trim().ToLowerInvariant() switch {
    "yes" => true,
    "no" => false,
    _ => throw new FormatException($"{name} must be yes or no.")
  };

  /// <summary>Creates semantic APDU inputs including an explicitly conditional second command when requested.</summary>
  /// <param name="sequence">Whether to include the continuation status and second command.</param>
  /// <returns>Empty header, data and semantic length forms.</returns>
  private static OperationInput[] ApduInputs(bool sequence) {
    OperationInput[] first = [new("Header", "Four hex bytes CLA INS P1 P2"), Data("Optional APDU data, no Lc/Le"),
      new("Le", "Decimal 1-65536 or blank for absent")];
    return !sequence ? first : [.. first, new("Continue only on SW", "Exactly two hex status bytes"),
      new("Second header", "Four hex bytes CLA INS P1 P2"), new("Second data", "Optional hex APDU data"),
      new("Second Le", "Decimal 1-65536 or blank for absent")];
  }

  /// <summary>Parses semantic FeliCa service codes without reversing the entered values.</summary>
  /// <param name="text">One to sixteen whitespace-separated four-digit hexadecimal codes.</param>
  /// <returns>Ordered semantic codes.</returns>
  /// <exception cref="FormatException">A code or count is invalid.</exception>
  private static ImmutableArray<ushort> ParseServices(string text) {
    var items = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
    if (items.Length is < 1 or > 16) throw new FormatException("Enter 1-16 FeliCa service codes.");
    return items.Select(item => {
      var bytes = ProtocolDisplay.ParseBytes(item, 2);
      return (ushort)((bytes[0] << 8) | bytes[1]);
    }).ToImmutableArray();
  }

  /// <summary>Parses ordered FeliCa block descriptors and validates their service references.</summary>
  /// <param name="text">Whitespace-separated serviceIndex:blockNumber decimal pairs.</param>
  /// <param name="serviceCount">The number of supplied service codes.</param>
  /// <returns>One to fifteen descriptors in the requested order.</returns>
  /// <exception cref="FormatException">A descriptor or reference is invalid.</exception>
  private static ImmutableArray<NfcFeliCaBlock> ParseBlocks(string text, int serviceCount) {
    var items = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
    if (items.Length is < 1 or > 15) throw new FormatException("Enter 1-15 FeliCa blocks.");
    return items.Select(item => {
      var pair = item.Split(':');
      if (pair.Length != 2) throw new FormatException("Use serviceIndex:blockNumber.");
      return new NfcFeliCaBlock((byte)ProtocolDisplay.ParseNumber(pair[0], serviceCount - 1),
        (ushort)ProtocolDisplay.ParseNumber(pair[1], ushort.MaxValue));
    }).ToImmutableArray();
  }
}
