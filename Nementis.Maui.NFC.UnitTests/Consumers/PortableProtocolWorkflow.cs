namespace Nementis.Maui.NFC.Tests.Consumers;

/// <summary>Compile-checks an independent portable protocol consumer with no Android or sample dependencies.</summary>
public static class PortableProtocolWorkflow {
  /// <summary>Sends exactly two application-supplied APDUs on one retained
  ///   connection without interpreting status as transport failure.</summary>
  /// <param name="protocol">The portable ISO 7816 view obtained from the current shared discovery lifetime.</param>
  /// <param name="select">The application's explicit selection APDU.</param>
  /// <param name="next">The application's explicit follow-up APDU, not a library-generated replay.</param>
  /// <param name="cancellationToken">Cancels acquisition or native commands.</param>
  /// <returns>The final response or preserved typed failure; selection rejection is returned without submitting the next command.</returns>
  /// <remarks>A real application interprets both status words according to
  ///   its application protocol before choosing follow-up work.</remarks>
  public static async Task<NfcResult<NfcApduResponse>> ExchangeAsync(INfcIso7816Tag protocol, NfcApduCommand select, NfcApduCommand next,
    CancellationToken cancellationToken = default) {
    var opened = await protocol.OpenConnectionAsync(cancellationToken);
    if (!opened.IsSuccess) return NfcResult<NfcApduResponse>.Failure(opened.Context, opened.Error!, opened.Effects);
    await using var connection = opened.Value;
    var first = await connection.SendAsync(select, cancellationToken);
    if (!first.IsSuccess || first.Value.Sw1 != 0x90 || first.Value.Sw2 != 0) return first;
    return await connection.SendAsync(next, cancellationToken);
  }

  /// <summary>Compile-checks each selected typed read/write/custom command without accepting platform raw frames.</summary>
  /// <param name="tag">The current discovery lifetime.</param>
  /// <param name="cancellationToken">Cancels each explicitly submitted request.</param>
  /// <returns>All typed outcomes, preserving tag statuses and effects for application interpretation.</returns>
  /// <remarks>Mutating calls below are examples only and require a disposable tag, known memory map and application consent.</remarks>
  public static async Task<IReadOnlyList<NfcResult>> CommandsAsync(INfcTag tag, CancellationToken cancellationToken) {
    var outcomes = new List<NfcResult>();
    if (tag.GetProtocol<INfcIso15693Tag>() is { } vicinity) {
      outcomes.Add(await vicinity.QueryCapabilitiesAsync(cancellationToken));
      outcomes.Add(await vicinity.ReadSingleBlockAsync(4, cancellationToken: cancellationToken));
      outcomes.Add(await vicinity.WriteSingleBlockAsync(4, new byte[4], cancellationToken: cancellationToken));
      outcomes.Add(await vicinity.CustomCommandAsync(0xA0, 4, ReadOnlyMemory<byte>.Empty, false, cancellationToken: cancellationToken));
    }
    if (tag.GetProtocol<INfcFeliCaTag>() is { } felica) {
      outcomes.Add(await felica.ReadWithoutEncryptionAsync([0x090F], [new(0, 0)], cancellationToken));
      outcomes.Add(await felica.WriteWithoutEncryptionAsync([0x0909], [new(0, 0)], new byte[16], cancellationToken));
    }
    if (tag.GetProtocol<INfcMifareUltralightTag>() is { } ultralight) {
      outcomes.Add(await ultralight.ReadFourPagesAsync(4, cancellationToken));
      outcomes.Add(await ultralight.WritePageAsync(4, new byte[4], cancellationToken));
    }
    return outcomes;
  }
}
