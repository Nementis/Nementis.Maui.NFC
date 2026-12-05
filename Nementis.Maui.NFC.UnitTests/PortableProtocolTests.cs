using System.Collections.Immutable;
using Microsoft.Extensions.Logging.Abstractions;
using Nementis.Maui.NFC.AndroidExtensions;
using Nementis.Maui.NFC.Platforms.Android;

namespace Nementis.Maui.NFC.Tests;

/// <summary>Exercises actual portable framing, exact view selection and
///   production lease orchestration with recorded native calls.</summary>
public sealed class PortableProtocolTests {
  /// <summary>Checks ISO 7816 cases 1-4, semantic maximum Le encodings and short/extended boundaries against wire vectors.</summary>
  /// <param name="dataHex">The semantic command data, excluding Lc.</param>
  /// <param name="expectedLength">Semantic Le, or null for its absence.</param>
  /// <param name="wireHex">The complete independently specified APDU.</param>
  [Theory]
  [InlineData("", null, "00A40400")]
  [InlineData("", 1, "00A4040001")]
  [InlineData("", 256, "00A4040000")]
  [InlineData("", 257, "00A40400000101")]
  [InlineData("", 65536, "00A40400000000")]
  [InlineData("FF80", null, "00A4040002FF80")]
  [InlineData("FF80", 256, "00A4040002FF8000")]
  [InlineData("FF80", 257, "00A40400000002FF800101")]
  [InlineData("FF80", 65536, "00A40400000002FF800000")]
  public void ApduEncodingMatchesExactVectors(string dataHex, int? expectedLength, string wireHex) =>
    Assert.Equal(Convert.FromHexString(wireHex), Iso7816Codec.Encode(Command(dataHex, expectedLength)));

  /// <summary>Checks exact data limits and the short/extended Lc switch without splitting or truncating the payload.</summary>
  /// <param name="length">The complete APDU data length.</param>
  [Theory]
  [InlineData(255)]
  [InlineData(256)]
  [InlineData(65535)]
  public void ApduDataBoundaryRetainsEveryByte(int length) {
    var data = Enumerable.Range(0, length).Select(index => (byte)index).ToImmutableArray();
    var encoded = Iso7816Codec.Encode(new(0x80, 0xDA, 0, 0, data, 256));
    var prefix = length == 255 ? new byte[] { 0x80, 0xDA, 0, 0, 255 }
      : new byte[] { 0x80, 0xDA, 0, 0, 0, (byte)(length >> 8), (byte)length };
    var suffix = length == 255 ? new byte[] { 0 } : new byte[] { 1, 0 };
    Assert.Equal(prefix.Concat(data).Concat(suffix), encoded);
  }

  /// <summary>Preserves all APDU response bytes and statuses without GET RESPONSE, corrected-Le replay or duplicate completions.</summary>
  /// <param name="status">A complete response carrying application status rather than a transport failure.</param>
  /// <returns>Completion of exact frame, copied response, worker, cleanup, identity and observer assertions.</returns>
  [Theory]
  [InlineData("80006110")]
  [InlineData("6C00")]
  [InlineData("6982")]
  [InlineData("9000")]
  public async Task ApduStatusNeverTriggersHiddenCommands(string status) {
    var host = new Host { Response = Convert.FromHexString(status) };
    var result = await host.View<INfcIso7816Tag>().SendAsync(Command("FF", 256));
    Assert.True(result.IsSuccess);
    Assert.Equal(host.Response!.AsSpan(0, host.Response.Length - 2).ToArray(), result.Value.Data.ToArray());
    Assert.Equal(host.Response[^2], result.Value.Sw1);
    Assert.Equal(host.Response[^1], result.Value.Sw2);
    Assert.Equal(Convert.FromHexString("00A4040001FF00"), Assert.Single(host.Commands));
    Assert.Equal(AndroidNfcRawTechnology.IsoDep, host.Selected);
    Assert.Equal(NfcMutationDisposition.Completed, result.Effects.Mutation);
    Assert.Equal(host.Tag.Id, result.Context.TagId);
    Assert.Same(result, Assert.Single(host.Results));
    Assert.True(host.OnWorker);
    Assert.Equal(1, host.Connects);
    Assert.Equal(1, host.Closes);
    Assert.False(host.Owner.IsBusy);
    host.Response[0] ^= 0xFF;
    Assert.Equal(Convert.FromHexString(status).AsSpan(0, Convert.FromHexString(status).Length - 2).ToArray(),
      result.Value.Data.ToArray());
  }

  /// <summary>Retains native selection across APDUs, rejects competing
  ///   protocol/native access and releases explicitly by disposal.</summary>
  /// <returns>Completion of retained connection, shared arbitration, metadata and disposal assertions.</returns>
  [Fact]
  public async Task RetainedApdusShareTheExistingCrossProtocolGate() {
    var host = new Host();
    var tag = host.View<INfcIso7816Tag>();
    var opened = await tag.OpenConnectionAsync();
    Assert.True(opened.IsSuccess);
    var connection = opened.Value;
    await using (connection) {
      Assert.True(connection.IsValid);
      var capabilities = (await connection.QueryCapabilitiesAsync()).Value;
      Assert.False(capabilities.IsExperimental);
      Assert.True(capabilities.ExtendedLengthApduSupported);
      Assert.Equal("iso7816.send", Assert.Single(capabilities.Commands));
      Assert.True((await connection.SendAsync(Command())).IsSuccess);
      Assert.True((await connection.SendAsync(Command("01"))).IsSuccess);
      Assert.Equal(1, host.Connects);
      Assert.Equal(0, host.Closes);
      Assert.Equal(NfcErrorCode.Busy, (await host.View<INfcIso15693Tag>().ReadSingleBlockAsync(0)).Error!.Code);
      Assert.Equal(NfcErrorCode.Busy, (await host.OpenRawAsync()).Error!.Code);
      Assert.Equal(NfcErrorCode.Busy, (await tag.SendAsync(Command())).Error!.Code);
    }
    Assert.False(connection.IsValid);
    Assert.False(host.Owner.IsBusy);
    Assert.Equal(1, host.Closes);
    await Assert.ThrowsAsync<ObjectDisposedException>(() => connection.SendAsync(Command()));
    Assert.True((await tag.SendAsync(Command())).IsSuccess);
    Assert.Equal(2, host.Connects);
  }

  /// <summary>Rejects unsupported extended APDUs and native over-capacity requests before RF, while accepting the exact maximum.</summary>
  /// <returns>Completion of exact native-limit and mutation assertions.</returns>
  [Fact]
  public async Task NativeApduLimitsAreNotInferredFromEncodingOrFragmented() {
    var host = new Host { Extended = false };
    var tag = host.View<INfcIso7816Tag>();
    var unsupported = await tag.SendAsync(Command("", 257));
    Assert.Equal(NfcErrorCode.Unsupported, unsupported.Error!.Code);
    Assert.Empty(host.Commands);
    Assert.Equal(NfcMutationDisposition.NotAttempted, unsupported.Effects.Mutation);
    host.Maximum = 4;
    Assert.True((await tag.SendAsync(Command())).IsSuccess);
    var oversized = await tag.SendAsync(Command("", 1));
    Assert.Equal(NfcErrorCode.CapacityExceeded, oversized.Error!.Code);
    Assert.Single(host.Commands);
    Assert.Equal(NfcMutationDisposition.NotAttempted, oversized.Effects.Mutation);
  }

  /// <summary>Rejects malformed native APDU responses rather than inventing status words or returning partial data.</summary>
  /// <param name="length">The malformed response length.</param>
  /// <returns>Completion of typed InvalidData and conservative mutation assertions.</returns>
  [Theory]
  [InlineData(0)]
  [InlineData(1)]
  [InlineData(65539)]
  public async Task ApduMalformedResponseHasNoAccessiblePartialValue(int length) {
    var host = new Host { Response = new byte[length] };
    var result = await host.View<INfcIso7816Tag>().SendAsync(Command());
    Assert.Equal(NfcErrorCode.InvalidData, result.Error!.Code);
    Assert.Equal(NfcMutationDisposition.OutcomeUnknown, result.Effects.Mutation);
    Assert.Throws<InvalidOperationException>(() => result.Value);
    Assert.Single(host.Commands);
    Assert.False(host.Owner.IsBusy);
  }

  /// <summary>Preserves explicit read-only APDU declarations and rejects
  ///   a missing native response without inventing status bytes.</summary>
  /// <returns>Completion of immutable response, nonmutating and missing-response assertions.</returns>
  [Fact]
  public async Task ReadOnlyApduDeclarationDoesNotReportADataMutation() {
    var host = new Host();
    var view = host.View<INfcIso7816Tag>();
    var command = Command() with { MayMutate = false };
    Assert.Equal(NfcMutationDisposition.NotAttempted, (await view.SendAsync(command)).Effects.Mutation);
    host.Response = null;
    var missing = await view.SendAsync(command);
    Assert.Equal(NfcErrorCode.InvalidData, missing.Error!.Code);
    Assert.Equal(NfcMutationDisposition.NotAttempted, missing.Effects.Mutation);
    Assert.Equal(2, host.Commands.Count);
  }

  /// <summary>Checks addressed NfcV request order, manufacturer placement, data-rate selection and exact status/data retention.</summary>
  /// <returns>Completion of standard/custom wire vectors and mutation assertions.</returns>
  [Fact]
  public async Task Iso15693UsesProtocolSpecificAddressedVectors() {
    var host = new Host { Response = [0, 0x80, 0xFF, 0, 1] };
    var tag = host.View<INfcIso15693Tag>();
    var read = await tag.ReadSingleBlockAsync(0xFE);
    Assert.Equal(Convert.FromHexString("222001020304050604E0FE"), host.Commands[0]);
    Assert.Equal(new byte[] { 0x80, 0xFF, 0, 1 }, read.Value.Data.ToArray());
    Assert.Null(read.Value.ErrorCode);
    Assert.Equal(NfcMutationDisposition.NotAttempted, read.Effects.Mutation);
    host.Response = [0];
    var write = await tag.WriteSingleBlockAsync(2, new byte[] { 0xFF, 0, 0x80, 1 }, NfcIso15693RequestOptions.None);
    Assert.Equal(Convert.FromHexString("202101020304050604E002FF008001"), host.Commands[1]);
    Assert.Equal(NfcMutationDisposition.Completed, write.Effects.Mutation);
    host.Response = [1, 0xA2, 0xFF];
    var custom = await tag.CustomCommandAsync(0xA0, 4, new byte[] { 9 }, true);
    Assert.Equal(Convert.FromHexString("22A00401020304050604E009"), host.Commands[2]);
    Assert.True(custom.IsSuccess);
    Assert.Equal(1, custom.Value.Flags);
    Assert.Equal((byte)0xA2, custom.Value.ErrorCode);
    Assert.Equal(new byte[] { 0xFF }, custom.Value.Data.ToArray());
    Assert.Equal(NfcMutationDisposition.OutcomeUnknown, custom.Effects.Mutation);
    Assert.Equal(AndroidNfcRawTechnology.NfcV, host.Selected);
  }

  /// <summary>Rejects malformed addressed metadata and mismatched custom manufacturers without transmitting a raw substitute.</summary>
  /// <returns>Completion of explicit unsupported outcomes and no-mutation assertions.</returns>
  [Fact]
  public async Task Iso15693RequiresValidAddressAndMatchingCustomManufacturer() {
    var host = new Host();
    var mismatch = await host.View<INfcIso15693Tag>().CustomCommandAsync(0xDF, 2, ReadOnlyMemory<byte>.Empty, true);
    Assert.Equal(NfcErrorCode.Unsupported, mismatch.Error!.Code);
    Assert.Empty(host.Commands);
    var missing = new Host(identifier: []);
    Assert.Equal(NfcErrorCode.Unsupported, (await missing.View<INfcIso15693Tag>().ReadSingleBlockAsync(0)).Error!.Code);
    Assert.Empty(missing.Commands);
  }

  /// <summary>Checks standard ISO 15693 response shapes without classifying a valid tag error as a transport exception.</summary>
  /// <param name="response">The complete native NfcV response.</param>
  /// <param name="write">Whether the standard command was a write.</param>
  /// <param name="valid">Whether the selected standard command permits this exact shape.</param>
  /// <returns>Completion of parser and effect assertions.</returns>
  [Theory]
  [InlineData("", false, false)]
  [InlineData("01", false, false)]
  [InlineData("00", false, false)]
  [InlineData("000102", true, false)]
  [InlineData("00", true, true)]
  [InlineData("010F", true, true)]
  public async Task Iso15693ResponseShapeIsCommandSpecific(string response, bool write, bool valid) {
    var host = new Host { Response = Convert.FromHexString(response) };
    var tag = host.View<INfcIso15693Tag>();
    var result = write ? await tag.WriteSingleBlockAsync(0, new byte[] { 1 })
      : await tag.ReadSingleBlockAsync(0);
    Assert.Equal(valid, result.IsSuccess);
    if (!valid) Assert.Equal(NfcErrorCode.InvalidData, result.Error!.Code);
    if (write) Assert.Equal(valid && response == "00" ? NfcMutationDisposition.Completed
      : NfcMutationDisposition.OutcomeUnknown, result.Effects.Mutation);
  }

  /// <summary>Keeps iOS ISO 15693 command names and experimental status identical
  ///   to Android, differing only in declared support and limits.</summary>
  /// <returns>Completion of cross-platform capability parity assertions.</returns>
  [Fact]
  public async Task Iso15693CapabilitiesMatchAcrossPlatformsExceptDocumentedDifferences() {
    var android = (await new Host().View<INfcIso15693Tag>().QueryCapabilitiesAsync()).Value;
    var ios = Nementis.Maui.NFC.Platforms.iOS.IosNfcTag.Iso15693Capabilities();
    Assert.Equal(android.Commands.ToArray(), ios.Commands.ToArray());
    Assert.Equal(android.IsExperimental, ios.IsExperimental);
    Assert.True(ios.IsExperimental);
    Assert.Equal(NfcImplementationSupport.Adapted, android.Support);
    Assert.Equal(NfcImplementationSupport.Native, ios.Support);
    Assert.Null(ios.MaxCommandBytes);
    Assert.Null(ios.ExtendedLengthApduSupported);
    Assert.Equal(android.ExtendedLengthApduSupported, ios.ExtendedLengthApduSupported);
    Assert.Contains("ios.iso15693.responseFlags.synthesized", ios.Limitations);
  }

  /// <summary>Checks FeliCa service/block little-endian ordering, two/three-byte block descriptors and native length framing.</summary>
  /// <returns>Completion of exact request/response and write status assertions.</returns>
  [Fact]
  public async Task FeliCaUsesNativeLengthAndPreservesBothStatusFlags() {
    var host = new Host(identifier: [1, 2, 3, 4, 5, 6, 7, 8]);
    var tag = host.View<INfcFeliCaTag>();
    var data = Enumerable.Range(0, 32).Select(index => (byte)index).ToArray();
    host.Response = Convert.FromHexString("2D070102030405060708000002").Concat(data).ToArray();
    var read = await tag.ReadWithoutEncryptionAsync([0x090F, 0x008B], [new(0, 2), new(1, 0x1234)]);
    Assert.Equal(Convert.FromHexString("15060102030405060708020F098B00028002013412"), Assert.Single(host.Commands));
    Assert.Equal(data, read.Value.Data.ToArray());
    Assert.Equal(0, read.Value.StatusFlag1);
    Assert.Equal(0, read.Value.StatusFlag2);
    host.Response = Convert.FromHexString("0C09010203040506070801A2");
    var rejected = await tag.WriteWithoutEncryptionAsync([0x0909], [new(0, 2)], new byte[16]);
    Assert.Equal(Convert.FromHexString("20080102030405060708010909018002").Concat(new byte[16]), host.Commands[1]);
    Assert.True(rejected.IsSuccess);
    Assert.Equal(1, rejected.Value.StatusFlag1);
    Assert.Equal(0xA2, rejected.Value.StatusFlag2);
    Assert.Equal(NfcMutationDisposition.OutcomeUnknown, rejected.Effects.Mutation);
    host.Response = Convert.FromHexString("0C0901020304050607080000");
    var written = await tag.WriteWithoutEncryptionAsync([0x0909], [new(0, 2)], new byte[16]);
    Assert.Equal(NfcMutationDisposition.Completed, written.Effects.Mutation);
    Assert.Equal(AndroidNfcRawTechnology.NfcF, host.Selected);
  }

  /// <summary>Rejects mismatched length/response/IDm/status/count/data framing and never returns a partial successful block.</summary>
  /// <param name="responseHex">The malformed or mismatched response.</param>
  /// <returns>Completion of InvalidData, single-command and no-replay assertions.</returns>
  [Theory]
  [InlineData("")]
  [InlineData("0C07010203040506070800")]
  [InlineData("0D0701020304050607080000")]
  [InlineData("0C0901020304050607080000")]
  [InlineData("0C0701020304050607090100")]
  [InlineData("0D070102030405060708010001")]
  [InlineData("0D070102030405060708000001")]
  [InlineData("0C0701020304050607080000")]
  public async Task FeliCaRejectsMalformedOrMismatchedResponses(string responseHex) {
    var host = new Host(identifier: [1, 2, 3, 4, 5, 6, 7, 8]) { Response = Convert.FromHexString(responseHex) };
    var result = await host.View<INfcFeliCaTag>().ReadWithoutEncryptionAsync([0x090F], [new(0, 0)]);
    Assert.Equal(NfcErrorCode.InvalidData, result.Error!.Code);
    Assert.Single(host.Commands);
  }

  /// <summary>Enforces both native and one-byte FeliCa frame capacities without splitting writes or losing mutation precision.</summary>
  /// <returns>Completion of exact-capacity, over-capacity and no-transmission assertions.</returns>
  [Fact]
  public async Task FeliCaCapacityIncludesLengthServicesAndBlockDescriptors() {
    var host = new Host { Maximum = 32, Response = [12, 9, 1, 2, 3, 4, 5, 6, 4, 0xE0, 0, 0] };
    var tag = host.View<INfcFeliCaTag>();
    Assert.True((await tag.WriteWithoutEncryptionAsync([0x0909], [new(0, 0)], new byte[16])).IsSuccess);
    host.Maximum = 31;
    var tooLarge = await tag.WriteWithoutEncryptionAsync([0x0909], [new(0, 0)], new byte[16]);
    Assert.Equal(NfcErrorCode.CapacityExceeded, tooLarge.Error!.Code);
    Assert.Equal(NfcMutationDisposition.NotAttempted, tooLarge.Effects.Mutation);
    host.Maximum = 1000;
    var blocks = Enumerable.Range(0, 13).Select(index => new NfcFeliCaBlock(0, (ushort)(256 + index))).ToImmutableArray();
    var frameOverflow = await tag.WriteWithoutEncryptionAsync([0x0909], blocks, new byte[13 * 16]);
    Assert.Equal(NfcErrorCode.CapacityExceeded, frameOverflow.Error!.Code);
    Assert.Single(host.Commands);
  }

  /// <summary>Checks the exact maximum successful read shape and the 13/14-block write frame boundary without fragmentation.</summary>
  /// <returns>Completion of 16-service/15-read-block and one-byte-write-capacity assertions.</returns>
  [Fact]
  public async Task FeliCaMaximumListsAndPayloadsRespectActualWireBoundaries() {
    var host = new Host { Maximum = 255 };
    var tag = host.View<INfcFeliCaTag>();
    var services = Enumerable.Range(0, 16).Select(index => (ushort)(0x0900 + index)).ToImmutableArray();
    var readBlocks = Enumerable.Range(0, 15).Select(index => new NfcFeliCaBlock(15, (ushort)(65521 + index))).ToImmutableArray();
    var data = Enumerable.Range(0, 240).Select(index => (byte)index).ToArray();
    host.Response = new byte[] { 253, 7, 1, 2, 3, 4, 5, 6, 4, 0xE0, 0, 0, 15 }.Concat(data).ToArray();
    Assert.Equal(data, (await tag.ReadWithoutEncryptionAsync(services, readBlocks)).Value.Data.ToArray());
    Assert.Equal(89, Assert.Single(host.Commands).Length);
    Assert.Equal(new byte[] { 0x0F, 0xFF, 0xFF }, host.Commands[0].AsSpan(host.Commands[0].Length - 3).ToArray());
    host.Response = [12, 9, 1, 2, 3, 4, 5, 6, 4, 0xE0, 0, 0];
    var writeBlocks = Enumerable.Range(0, 13).Select(index => new NfcFeliCaBlock(0, (ushort)index)).ToImmutableArray();
    Assert.True((await tag.WriteWithoutEncryptionAsync([0x0909], writeBlocks, new byte[208])).IsSuccess);
    Assert.Equal(248, host.Commands[1].Length);
    var rejected = await tag.WriteWithoutEncryptionAsync([0x0909], writeBlocks.Add(new(0, 13)), new byte[224]);
    Assert.Equal(NfcErrorCode.CapacityExceeded, rejected.Error!.Code);
    Assert.Equal(NfcMutationDisposition.NotAttempted, rejected.Effects.Mutation);
    Assert.Equal(2, host.Commands.Count);
  }

  /// <summary>Uses exact native Ultralight page operations and validates copied response shape without raw NFC-A substitution.</summary>
  /// <returns>Completion of page order, write data, effects and exact-family assertions.</returns>
  [Fact]
  public async Task PortableUltralightUsesOnlyNativePageSemantics() {
    var host = new Host { Response = Enumerable.Range(0, 16).Select(index => (byte)index).ToArray() };
    var tag = host.View<INfcMifareUltralightTag>();
    var read = await tag.ReadFourPagesAsync(255);
    Assert.Equal(255, host.Page);
    Assert.Equal(host.Response, read.Value.ToArray());
    Assert.Equal(AndroidNfcRawTechnology.MifareUltralight, host.Selected);
    var written = await tag.WritePageAsync(4, new byte[] { 0, 0x80, 0xFF, 1 });
    Assert.True(written.IsSuccess);
    Assert.Equal(4, host.Page);
    Assert.Equal(new byte[] { 0, 0x80, 0xFF, 1 }, host.PageData);
    Assert.Equal(NfcMutationDisposition.Completed, written.Effects.Mutation);
    Assert.Empty(host.Commands);
    host.Response = new byte[15];
    Assert.Equal(NfcErrorCode.InvalidData, (await tag.ReadFourPagesAsync(0)).Error!.Code);
  }

  /// <summary>Validates caller arguments before native lookup/connection rather than returning success-shaped empty results.</summary>
  /// <returns>Completion of argument-error assertions without any native admission.</returns>
  [Fact]
  public async Task InvalidArgumentsNeverAcquireNativeResources() {
    var host = new Host();
    var apdu = host.View<INfcIso7816Tag>();
    await Assert.ThrowsAsync<ArgumentNullException>(() => apdu.SendAsync(null!));
    await Assert.ThrowsAsync<ArgumentException>(() => apdu.SendAsync(new(0, 0, 0, 0, default)));
    await Assert.ThrowsAsync<ArgumentException>(() => apdu.SendAsync(Command("", 0)));
    await Assert.ThrowsAsync<ArgumentException>(() => apdu.SendAsync(Command("", 65537)));
    await Assert.ThrowsAsync<ArgumentException>(() => apdu.SendAsync(new(0, 0, 0, 0, new byte[65536].ToImmutableArray())));
    var vicinity = host.View<INfcIso15693Tag>();
    await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => vicinity.ReadSingleBlockAsync(0, (NfcIso15693RequestOptions)0x40));
    await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => vicinity.CustomCommandAsync(0x20, 4, default, false));
    await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => vicinity.CustomCommandAsync(0xA0, 0, default, false));
    await Assert.ThrowsAsync<ArgumentException>(() => vicinity.WriteSingleBlockAsync(0, default));
    await Assert.ThrowsAsync<ArgumentException>(() => vicinity.WriteSingleBlockAsync(0, new byte[33]));
    var felica = host.View<INfcFeliCaTag>();
    await Assert.ThrowsAsync<ArgumentException>(() => felica.ReadWithoutEncryptionAsync(default, [new(0, 0)]));
    await Assert.ThrowsAsync<ArgumentException>(() => felica.ReadWithoutEncryptionAsync([1], []));
    await Assert.ThrowsAsync<ArgumentException>(() => felica.ReadWithoutEncryptionAsync([1], [null!]));
    await Assert.ThrowsAsync<ArgumentException>(() => felica.ReadWithoutEncryptionAsync([1], [new(1, 0)]));
    await Assert.ThrowsAsync<ArgumentException>(() => felica.WriteWithoutEncryptionAsync([1], [new(0, 0)], new byte[15]));
    await Assert.ThrowsAsync<ArgumentException>(() => host.View<INfcMifareUltralightTag>().WritePageAsync(4, new byte[5]));
    Assert.Equal(0, host.Connects);
    Assert.Empty(host.Results);
  }

  /// <summary>Exposes implemented exact views without mode restrictions, but never advertises Classic as portable Ultralight.</summary>
  /// <returns>Completion of no-I/O view selection and command-specific capability assertions.</returns>
  [Fact]
  public async Task ViewSelectionAndCapabilitiesAreExactAndTruthful() {
    var host = new Host();
    var reports = new INfcProtocolView[] { host.View<INfcIso7816Tag>(), host.View<INfcIso15693Tag>(),
      host.View<INfcFeliCaTag>(), host.View<INfcMifareUltralightTag>() };
    Assert.Equal(0, host.Connects);
    foreach (var view in reports) {
      var report = (await view.QueryCapabilitiesAsync()).Value;
      Assert.Equal(host.Maximum, report.MaxCommandBytes);
      Assert.NotEmpty(report.Commands);
      Assert.Equal(view is INfcIso15693Tag or INfcFeliCaTag, report.IsExperimental);
    }
    Assert.Empty(host.Commands);
    var classic = new Host(technologies: ["android.nfc.tech.MifareClassic", "android.nfc.tech.NfcA"]);
    Assert.Null(classic.Find<INfcMifareUltralightTag>());
    Assert.Null(classic.Find<INfcIso7816Tag>());
    Assert.Null(classic.Find<INfcFeliCaTag>());
    var capability = AndroidPortableProtocols.Capability(NfcFeature.Mifare, classic.Tag.Snapshot);
    Assert.Equal(NfcImplementationSupport.Native, capability.Support);
    Assert.Equal(NfcAvailability.TagUnsupported, capability.Availability);
    Assert.Equal(0, classic.Connects);
  }

  /// <summary>Returns the known completed write effect even when cleanup fails, and quarantines the shared resource owner.</summary>
  /// <returns>Completion of cleanup-error, mutation, observer identity and gate assertions.</returns>
  [Fact]
  public async Task CleanupFailureCannotBecomeProtocolSuccess() {
    var host = new Host { FailClose = true, Response = [0] };
    var result = await host.View<INfcIso15693Tag>().WriteSingleBlockAsync(0, new byte[] { 1 });
    Assert.Equal(NfcErrorCode.ResourceFailure, result.Error!.Code);
    Assert.Equal(NfcMutationDisposition.Completed, result.Effects.Mutation);
    Assert.NotNull(result.Effects.CleanupError);
    Assert.True(host.Owner.IsBusy);
    Assert.Same(result, Assert.Single(host.Results));
    Assert.Equal(NfcErrorCode.ResourceFailure, (await host.OpenRawAsync()).Error!.Code);
  }

  /// <summary>Cancellation independently closes a blocked portable write and keeps conflicting protocols out until worker exit.</summary>
  /// <returns>Completion of cancellation, unknown-effects, no-replay and cleanup-gate assertions.</returns>
  [Fact]
  public async Task CancelledPortableWriteDoesNotReleaseTheGateBeforeWorkerExit() {
    var host = new Host { Response = [0] };
    using var entered = new ManualResetEventSlim();
    using var release = new ManualResetEventSlim();
    using var cancellation = new CancellationTokenSource();
    host.OnExchange = () => { entered.Set(); Wait(release); };
    var pending = host.View<INfcIso15693Tag>().WriteSingleBlockAsync(0, new byte[] { 1 },
      cancellationToken: cancellation.Token);
    try {
      Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
      Assert.Equal(NfcErrorCode.Busy, (await host.View<INfcFeliCaTag>().QueryCapabilitiesAsync()).Error!.Code);
      await cancellation.CancelAsync();
      await host.Closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
      Assert.True(host.Owner.IsBusy);
      Assert.Equal(NfcErrorCode.Busy, (await host.OpenRawAsync()).Error!.Code);
    }
    finally { release.Set(); }
    var result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
    Assert.Equal(NfcErrorCode.Cancelled, result.Error!.Code);
    Assert.Equal(NfcMutationDisposition.OutcomeUnknown, result.Effects.Mutation);
    Assert.Single(host.Commands);
    Assert.Same(result, await pending);
    Assert.False(host.Owner.IsBusy);
  }

  /// <summary>Rejects invalidated lifetimes and pre-cancelled operations before native access, without reviving by UID.</summary>
  /// <returns>Completion of typed cancellation/lifetime and no-transmission assertions.</returns>
  [Fact]
  public async Task LifetimeAndPreCancellationAreSharedWithNativeConnections() {
    var host = new Host();
    var view = host.View<INfcIso7816Tag>();
    using var cancellation = new CancellationTokenSource();
    await cancellation.CancelAsync();
    Assert.Equal(NfcErrorCode.Cancelled, (await view.SendAsync(Command(), cancellation.Token)).Error!.Code);
    Assert.Equal(0, host.Connects);
    host.Tag.Invalidate(NfcInvalidationReason.Replaced);
    Assert.Equal(NfcErrorCode.InvalidTag, (await view.SendAsync(Command())).Error!.Code);
    Assert.Equal(0, host.Connects);
    Assert.Empty(host.Commands);
  }

  /// <summary>Copies mutable write buffers before delayed acquisition across all non-APDU portable write paths.</summary>
  /// <param name="protocol">The selected portable write command set.</param>
  /// <returns>Completion of input-copy, precise-effect and bounded worker-release assertions.</returns>
  [Theory]
  [InlineData(NfcProtocol.Iso15693)]
  [InlineData(NfcProtocol.FeliCa)]
  [InlineData(NfcProtocol.Mifare)]
  public async Task MutableWriteInputIsCopiedBeforeAcquisition(NfcProtocol protocol) {
    var host = new Host();
    using var entered = new ManualResetEventSlim();
    using var release = new ManualResetEventSlim();
    host.OnConnect = () => { entered.Set(); Wait(release); };
    var data = new byte[protocol == NfcProtocol.FeliCa ? 16 : 4];
    data[0] = 0x80;
    host.Response = protocol == NfcProtocol.FeliCa ? [12, 9, 1, 2, 3, 4, 5, 6, 4, 0xE0, 0, 0] : [0];
    Task pending = protocol switch {
      NfcProtocol.Iso15693 => host.View<INfcIso15693Tag>().WriteSingleBlockAsync(2, data),
      NfcProtocol.FeliCa => host.View<INfcFeliCaTag>().WriteWithoutEncryptionAsync([0x0909], [new(0, 2)], data),
      _ => host.View<INfcMifareUltralightTag>().WritePageAsync(2, data)
    };
    try {
      Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
      data[0] = 0;
    }
    finally { release.Set(); }
    await pending;
    Assert.True(Assert.Single(host.Results).IsSuccess);
    if (protocol == NfcProtocol.Mifare) Assert.Equal(0x80, host.PageData![0]);
    else Assert.Equal(0x80, Assert.Single(host.Commands)[^data.Length]);
  }

  /// <summary>Maps native I/O failures once with unknown mutation effects instead of replaying or inventing successful statuses.</summary>
  /// <returns>Completion of transport-failure, observer and no-retry assertions.</returns>
  [Fact]
  public async Task NativeIoFailurePreservesUncertainEffectsAndDoesNotRetry() {
    var host = new Host { OnExchange = () => throw new IOException("Intentional native failure.") };
    var result = await host.View<INfcIso7816Tag>().SendAsync(Command());
    Assert.Equal(NfcErrorCode.IoFailure, result.Error!.Code);
    Assert.Equal(NfcMutationDisposition.OutcomeUnknown, result.Effects.Mutation);
    Assert.Single(host.Commands);
    Assert.Same(result, Assert.Single(host.Results));
    Assert.False(host.Owner.IsBusy);
  }

  /// <summary>Propagates retained lease invalidation through the same ordered notification route as native connections.</summary>
  /// <returns>Completion of invalidation identity, lifetime rejection and resource-release assertions.</returns>
  [Fact]
  public async Task RetainedApduLeaseCannotOutliveItsOwner() {
    var host = new Host();
    await using var connection = (await host.View<INfcIso7816Tag>().OpenConnectionAsync()).Value;
    NfcInvalidatedEventArgs? notification = null;
    connection.Invalidated += (_, invalidated) => notification = invalidated;
    host.Owner.Suspend(NfcInvalidationReason.OwnerChanged);
    Assert.False(connection.IsValid);
    Assert.Equal(host.Tag.Id, notification!.TagId);
    Assert.Equal(NfcInvalidationReason.OwnerChanged, notification.Reason);
    Assert.Equal(NfcErrorCode.InvalidTag, (await connection.SendAsync(Command())).Error!.Code);
    Assert.Empty(host.Commands);
  }

  /// <summary>Creates an immutable APDU fixture with a fixed header and explicit semantic Le.</summary>
  /// <param name="dataHex">The hexadecimal data bytes.</param>
  /// <param name="expectedLength">Semantic Le, or null for no response-length field.</param>
  /// <returns>The immutable command fixture.</returns>
  private static NfcApduCommand Command(string dataHex = "", int? expectedLength = null) =>
    new(0, 0xA4, 4, 0, Convert.FromHexString(dataHex).ToImmutableArray(), expectedLength);

  /// <summary>Bounds intentionally blocked worker calls even if a test fails before releasing them.</summary>
  /// <param name="signal">The test-controlled worker release signal.</param>
  /// <exception cref="TimeoutException">The test did not release its worker within fifteen seconds.</exception>
  private static void Wait(ManualResetEventSlim signal) {
    if (!signal.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("Portable protocol test worker was not released.");
  }

  /// <summary>Replaces only native RF/metadata while executing the production view factory, exclusive gate and completion engine.</summary>
  private sealed class Host : IAndroidMifareUltralightTechnology,
    INfcConnectionTransport<IAndroidNfcRawTechnology>, INfcOperationObserver {
    /// <summary>Gets the real shared cross-surface native connection owner.</summary>
    internal NfcConnectionOwner Owner { get; } = new(NullLogger.Instance);
    /// <summary>Gets the immutable discovered lifetime used by all protocol views.</summary>
    internal NfcDiscoveredTag Tag { get; }
    /// <summary>Retains the existing production execution and notification context.</summary>
    private readonly NfcTagContext _services;
    /// <summary>Gets or sets native response bytes, including deliberate malformed/null responses.</summary>
    internal byte[]? Response { get; set; } = [0x90, 0];
    /// <summary>Gets or sets the exact native maximum request size.</summary>
    internal int Maximum { get; set; } = 65544;
    /// <summary>Gets or sets native extended-length APDU device support.</summary>
    internal bool Extended { get; set; } = true;
    /// <summary>Gets or sets an explicit native cleanup failure.</summary>
    internal bool FailClose { get; set; }
    /// <summary>Gets or sets a worker barrier or intentional native failure.</summary>
    internal Action? OnExchange { get; set; }
    /// <summary>Gets or sets a barrier inside exact native acquisition, before any protocol command is submitted.</summary>
    internal Action? OnConnect { get; set; }
    /// <summary>Gets complete submitted frames without logging their contents.</summary>
    internal List<byte[]> Commands { get; } = [];
    /// <summary>Gets the single committed result per public operation.</summary>
    internal List<NfcResult> Results { get; } = [];
    /// <summary>Gets the exact selected native technology at the worker boundary.</summary>
    internal AndroidNfcRawTechnology Selected { get; private set; }
    /// <summary>Gets native connection count.</summary>
    internal int Connects { get; private set; }
    /// <summary>Gets independent native close count.</summary>
    internal int Closes { get; private set; }
    /// <summary>Gets whether all connection and RF calls ran on a worker.</summary>
    internal bool OnWorker { get; private set; } = true;
    /// <summary>Gets the last native page address.</summary>
    internal int Page { get; private set; }
    /// <summary>Gets the copied native page payload.</summary>
    internal byte[]? PageData { get; private set; }
    /// <summary>Signals independent close without unblocking native work.</summary>
    internal TaskCompletionSource Closed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    /// <inheritdoc />
    public IAndroidNfcRawTechnology Native => this;
    /// <inheritdoc />
    public int MaxTransceiveLength => Maximum;

    /// <summary>Builds a multi-technology discovery without fake scanning, UID lookup or replacement orchestration.</summary>
    /// <param name="identifier">The optional exact UID/IDm; null uses an addressed ISO 15693 fixture.</param>
    /// <param name="technologies">The exact discovery technologies; null exposes all implemented portable technologies.</param>
    internal Host(byte[]? identifier = null, string[]? technologies = null) {
      Tag = new(Guid.NewGuid(), new(identifier ?? [1, 2, 3, 4, 5, 6, 4, 0xE0],
        technologies ?? ["android.nfc.tech.IsoDep", "android.nfc.tech.NfcV", "android.nfc.tech.NfcF",
          "android.nfc.tech.MifareUltralight"], [], new(NfcNdefSupport.Unsupported, null, null, null, NfcDataProvenance.Cached),
        new(NfcDataProvenance.NoData, null)));
      var operations = new NfcOperationExecutor(new NfcEventDispatcher(action => { action(); return Task.CompletedTask; }), [this]);
      _services = new(Tag.SessionId, Owner, operations, () => { }, action => action(), () => null,
        (tag, error) => tag.Invalidate(NfcInvalidationReason.TagLost, error));
    }

    /// <summary>Obtains an exact supported view through the same selection function called by AndroidNfcTag.</summary>
    /// <typeparam name="T">The requested portable interface.</typeparam>
    /// <returns>The actual production view, failing immediately if the fixture does not expose it.</returns>
    internal T View<T>() where T : class, INfcTagProtocol => Find<T>() ?? throw new InvalidOperationException("Missing test view.");

    /// <summary>Obtains a view without asserting availability, allowing exact unsupported selection tests.</summary>
    /// <typeparam name="T">The requested portable interface.</typeparam>
    /// <returns>The actual production view or null.</returns>
    internal T? Find<T>() where T : class, INfcTagProtocol =>
      AndroidPortableProtocols.GetProtocol<T>(Tag, _services, Create, Map);

    /// <summary>Attempts competing raw acquisition through the existing native gate.</summary>
    /// <returns>The actual production raw facade or its committed conflict/cleanup failure.</returns>
    internal Task<NfcResult<IAndroidNfcRawConnection>> OpenRawAsync() =>
      AndroidNfcRawConnection.OpenAsync(Tag, _services, AndroidNfcRawTechnology.IsoDep,
        () => Create(AndroidNfcRawTechnology.IsoDep), Map, null, default);

    /// <summary>Records exact native lookup only after production reservation and worker admission.</summary>
    /// <param name="technology">The requested exact native transport.</param>
    /// <returns>This test-owned native call recorder.</returns>
    private INfcConnectionTransport<IAndroidNfcRawTechnology> Create(AndroidNfcRawTechnology technology) {
      Selected = technology;
      return this;
    }

    /// <summary>Classifies only expected native I/O failures, never arbitrary programming exceptions.</summary>
    /// <param name="exception">The deliberate native-boundary failure.</param>
    /// <returns>The typed I/O failure or null.</returns>
    private static NfcError? Map(Exception exception) => exception is IOException
      ? new(NfcErrorCode.IoFailure, "test.protocol.io") : null;

    /// <inheritdoc />
    public void Connect() { OnWorker &= Thread.CurrentThread.IsThreadPoolThread; Connects++; OnConnect?.Invoke(); }
    /// <inheritdoc />
    public void Close() {
      Closes++;
      Closed.TrySetResult();
      if (FailClose) throw new IOException("Intentional protocol cleanup failure.");
    }
    /// <summary>Leaves this test-owned recorder available after production release for subsequent assertions.</summary>
    public void Dispose() { }
    /// <inheritdoc />
    public byte[]? Transceive(byte[] command) {
      OnWorker &= Thread.CurrentThread.IsThreadPoolThread;
      Commands.Add(command.ToArray());
      OnExchange?.Invoke();
      return Response;
    }
    /// <inheritdoc />
    public AndroidNfcRawMetadata QueryMetadata() => new AndroidIsoDepMetadata(Maximum, 500, Extended, null, null);
    /// <inheritdoc />
    public int? SetTimeout(int milliseconds) => milliseconds;
    /// <inheritdoc />
    public byte[]? ReadPages(int page) { Page = page; OnWorker &= Thread.CurrentThread.IsThreadPoolThread; return Response; }
    /// <inheritdoc />
    public void WritePage(int page, byte[] data) { Page = page; PageData = data.ToArray(); OnExchange?.Invoke(); }
    /// <inheritdoc />
    public void OnCompleted(NfcResult result) => Results.Add(result);
  }
}
