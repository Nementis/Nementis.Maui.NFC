using Microsoft.Extensions.Logging.Abstractions;
using Nementis.Maui.NFC.AndroidExtensions;
using Nementis.Maui.NFC.Platforms.Android;

namespace Nementis.Maui.NFC.Tests;

/// <summary>Exercises production typed MIFARE facades, credential ownership and the real exclusive worker engine.</summary>
public sealed class MifareTechnologyTests {
  /// <summary>Retains explicit authentication across typed and raw commands without reconnecting or logging credentials.</summary>
  /// <param name="keyType">The exact caller-selected A/B key slot.</param>
  /// <returns>Completion of credential-copy, zeroing, retained-state and result-observer assertions.</returns>
  [Theory]
  [InlineData(AndroidMifareKeyType.A)]
  [InlineData(AndroidMifareKeyType.B)]
  public async Task AuthenticationRetainsOneConnectionAcrossSequentialCommands(AndroidMifareKeyType keyType) {
    var host = new Host();
    host.Native.RequireAuthentication = true;
    await using var connection = (await host.OpenClassicAsync()).Value;
    byte[] key = [1, 2, 3, 4, 5, 6];
    var authenticated = await connection.AuthenticateSectorAsync(2, keyType, key);
    Assert.True(authenticated.IsSuccess);
    Assert.Equal(NfcMutationDisposition.NotAttempted, authenticated.Effects.Mutation);
    Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6 }, key);
    Assert.All(host.Native.BorrowedKey!, value => Assert.Equal(0, value));
    Assert.True((await connection.ReadBlockAsync(8)).IsSuccess);
    Assert.True((await connection.WriteBlockAsync(8, new byte[16])).IsSuccess);
    Assert.True((await connection.TransceiveAsync(new byte[] { 0x01 }, mayMutate: false)).IsSuccess);
    Assert.Equal([$"auth:{keyType}:2", "read:8", "write:8", "raw"], host.Native.Calls);
    Assert.Equal(1, host.Native.Connects);
    Assert.Equal(0, host.Native.Closes);
    Assert.True(host.Native.WorkerOnly);
    Assert.Equal(connection.TagId, authenticated.Context.TagId);
    Assert.Same(authenticated, host.Observer.Results[1]);
  }

  /// <summary>Reports rejected credentials separately from I/O or tag loss and never retries authentication.</summary>
  /// <param name="failure">The native failure variant: false, I/O, or tag loss.</param>
  /// <param name="expected">The exact expected portable classification.</param>
  /// <returns>Completion of single-attempt, zeroing, invalidation and error-classification assertions.</returns>
  [Theory]
  [InlineData("false", NfcErrorCode.AuthenticationFailed)]
  [InlineData("io", NfcErrorCode.IoFailure)]
  [InlineData("lost", NfcErrorCode.TagLost)]
  public async Task AuthenticationFailuresAreDistinctAndInvalidateTheLease(string failure, NfcErrorCode expected) {
    var host = new Host();
    host.Native.AuthenticationResult = failure != "false";
    host.Native.OnAuthenticate = () => {
      if (failure == "io") throw new IOException("Test RF failure.");
      if (failure == "lost") throw new NfcConnectionException(new(NfcErrorCode.TagLost, "test.tag.lost"));
    };
    await using var connection = (await host.OpenClassicAsync()).Value;
    var result = await connection.AuthenticateSectorAsync(0, AndroidMifareKeyType.B, new byte[6]);
    Assert.Equal(expected, result.Error!.Code);
    Assert.Single(host.Native.Calls);
    Assert.False(connection.IsValid);
    Assert.Equal(failure != "lost", host.Tag.IsValid);
    Assert.All(host.Native.BorrowedKey!, value => Assert.Equal(0, value));
    Assert.Equal(1, host.Native.Closes);
    Assert.Same(result, host.Observer.Results.Last());
  }

  /// <summary>Uses native Classic 4K geometry rather than assuming four blocks in every sector.</summary>
  /// <param name="block">The requested native block.</param>
  /// <param name="sector">The native containing sector.</param>
  /// <param name="firstBlock">The native first block of that sector.</param>
  /// <param name="count">The native sector block count.</param>
  /// <returns>Completion of metadata and exact mapping assertions.</returns>
  [Theory]
  [InlineData(0, 0, 0, 4)]
  [InlineData(127, 31, 124, 4)]
  [InlineData(128, 32, 128, 16)]
  [InlineData(255, 39, 240, 16)]
  public async Task ClassicMappingsFollowActualNativeGeometry(int block, int sector, int firstBlock, int count) {
    var host = new Host();
    await using var connection = (await host.OpenClassicAsync()).Value;
    var metadata = (await connection.QueryClassicMetadataAsync()).Value;
    Assert.Equal(4096, metadata.SizeBytes);
    Assert.Equal(40, metadata.SectorCount);
    Assert.Equal(256, metadata.BlockCount);
    Assert.Equal(sector, (await connection.BlockToSectorAsync(block)).Value);
    Assert.Equal(firstBlock, (await connection.SectorToBlockAsync(sector)).Value);
    Assert.Equal(count, (await connection.GetBlockCountInSectorAsync(sector)).Value);
    Assert.Equal([$"blockToSector:{block}", $"sectorToBlock:{sector}", $"sectorBlocks:{sector}"], host.Native.Calls);
  }

  /// <summary>Preserves every supported Classic native type, including unknown-compatible, without selecting another transport.</summary>
  /// <param name="type">The native Classic type value.</param>
  /// <returns>Completion of native type and exact binding assertions.</returns>
  [Theory]
  [InlineData(-1)]
  [InlineData(0)]
  [InlineData(1)]
  [InlineData(2)]
  public async Task ClassicSupportsNativeCompatibleTypes(int type) {
    var host = new Host();
    host.Native.NativeType = type;
    await using var connection = (await host.OpenClassicAsync()).Value;
    Assert.Equal(type, (await connection.QueryClassicMetadataAsync()).Value.NativeType);
    Assert.True((await connection.ReadBlockAsync(0)).IsSuccess);
    Assert.Equal(AndroidNfcRawTechnology.MifareClassic, connection.Technology);
  }

  /// <summary>Uses each native Classic memory size and its actual block/sector upper bound.</summary>
  /// <param name="size">The native memory size, including system/trailer blocks.</param>
  /// <param name="sectors">The actual native sector count.</param>
  /// <param name="blocks">The actual native block count.</param>
  /// <returns>Completion of all native size variants and final-block assertions.</returns>
  [Theory]
  [InlineData(320, 5, 20)]
  [InlineData(1024, 16, 64)]
  [InlineData(2048, 32, 128)]
  [InlineData(4096, 40, 256)]
  public async Task ClassicUsesActualNativeCapacity(int size, int sectors, int blocks) {
    var host = new Host();
    host.Native.Size = size;
    host.Native.Sectors = sectors;
    host.Native.Blocks = blocks;
    await using var connection = (await host.OpenClassicAsync()).Value;
    Assert.Equal(size, (await connection.QueryClassicMetadataAsync()).Value.SizeBytes);
    Assert.True((await connection.ReadBlockAsync(blocks - 1)).IsSuccess);
    await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => connection.ReadBlockAsync(blocks));
    Assert.Single(host.Native.Calls);
  }

  /// <summary>Rejects inconsistent native geometry before authentication or any data-changing command.</summary>
  /// <returns>Completion of invalid-native-metadata and no-RF assertions.</returns>
  [Fact]
  public async Task InvalidNativeGeometryDoesNotAuthorizeACommand() {
    var host = new Host();
    host.Native.Size = 1;
    await using var connection = (await host.OpenClassicAsync()).Value;
    var result = await connection.WriteBlockAsync(0, new byte[16]);
    Assert.Equal(NfcErrorCode.InvalidData, result.Error!.Code);
    Assert.Equal(NfcMutationDisposition.NotAttempted, result.Effects.Mutation);
    Assert.Empty(host.Native.Calls);
  }

  /// <summary>Keeps temporary value commands separate from explicit persistent transfer and never inserts an extra command.</summary>
  /// <returns>Completion of native command order, zero-value and mutation-disposition assertions.</returns>
  [Fact]
  public async Task ValueOperationsRetainStateWithoutAutomaticTransfer() {
    var host = new Host();
    await using var connection = (await host.OpenClassicAsync()).Value;
    Assert.Equal(NfcMutationDisposition.Completed, (await connection.IncrementAsync(8, 0)).Effects.Mutation);
    Assert.Equal(["increment:8:0"], host.Native.Calls);
    Assert.True((await connection.DecrementAsync(8, int.MaxValue)).IsSuccess);
    Assert.True((await connection.RestoreAsync(8)).IsSuccess);
    Assert.Equal(3, host.Native.Calls.Count);
    Assert.True((await connection.TransferAsync(9)).IsSuccess);
    Assert.Equal(["increment:8:0", $"decrement:8:{int.MaxValue}", "restore:8", "transfer:9"], host.Native.Calls);
    Assert.Equal(1, host.Native.Connects);
  }

  /// <summary>Rejects programmer arguments before transmitting and validates tag-specific upper bounds on the worker.</summary>
  /// <param name="sector">Whether to test sector rather than block upper bounds.</param>
  /// <returns>Completion of range, payload, key-slot and no-native-command assertions.</returns>
  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task InvalidClassicArgumentsDoNotTransmit(bool sector) {
    var host = new Host();
    await using var connection = (await host.OpenClassicAsync()).Value;
    Assert.Throws<ArgumentOutOfRangeException>(() => { _ = connection.ReadBlockAsync(-1); });
    Assert.Throws<ArgumentOutOfRangeException>(() => { _ = connection.IncrementAsync(0, -1); });
    Assert.Throws<ArgumentOutOfRangeException>(() => { _ = connection.DecrementAsync(0, -1); });
    Assert.Throws<ArgumentException>(() => { _ = connection.WriteBlockAsync(0, new byte[15]); });
    Assert.Throws<ArgumentException>(() => { _ = connection.AuthenticateSectorAsync(0, AndroidMifareKeyType.A, new byte[5]); });
    Assert.Throws<ArgumentOutOfRangeException>(() => { _ = connection.AuthenticateSectorAsync(0, (AndroidMifareKeyType)7, new byte[6]); });
    Assert.Throws<ArgumentOutOfRangeException>(() => { _ = connection.ReadBlockAsync(0, timeout: TimeSpan.Zero); });
    if (sector) await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => connection.SectorToBlockAsync(40));
    else await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => connection.WriteBlockAsync(256, new byte[16]));
    Assert.Empty(host.Native.Calls);
  }

  /// <summary>Preserves native four-page response ordering and accepts the native address range without guessing capacity.</summary>
  /// <param name="type">The native Ultralight type hint.</param>
  /// <returns>Completion of type, four-page, write-size and native address assertions.</returns>
  [Theory]
  [InlineData(-1)]
  [InlineData(1)]
  [InlineData(2)]
  public async Task UltralightUsesNativeMultiPageReadsAndOnePageWrites(int type) {
    var host = new Host();
    host.Native.NativeType = type;
    host.Native.Response = Enumerable.Range(0, 16).Select(value => (byte)value).ToArray();
    await using var connection = (await host.OpenUltralightAsync()).Value;
    Assert.Equal(type, (await connection.QueryUltralightMetadataAsync()).Value.NativeType);
    var read = await connection.ReadPagesAsync(14);
    Assert.Equal(host.Native.Response, read.Value.ToArray());
    host.Native.Response[0] = 99;
    Assert.Equal(0, read.Value[0]);
    Assert.Equal(NfcMutationDisposition.NotAttempted, read.Effects.Mutation);
    var write = await connection.WritePageAsync(255, new byte[] { 1, 2, 3, 4 });
    Assert.Equal(NfcMutationDisposition.Completed, write.Effects.Mutation);
    Assert.Equal(["pages:14", "page:255"], host.Native.Calls);
    Assert.Equal(new byte[] { 1, 2, 3, 4 }, host.Native.Written);
    Assert.Throws<ArgumentOutOfRangeException>(() => { _ = connection.ReadPagesAsync(-1); });
    Assert.Throws<ArgumentOutOfRangeException>(() => { _ = connection.WritePageAsync(256, new byte[4]); });
    Assert.Throws<ArgumentException>(() => { _ = connection.WritePageAsync(4, new byte[5]); });
  }

  /// <summary>Rejects null or malformed native fixed-size read results without a cache or padded success fallback.</summary>
  /// <param name="ultralight">Whether to exercise four-page rather than Classic block reads.</param>
  /// <param name="length">The native byte length, or -1 for null.</param>
  /// <returns>Completion of exact response-shape and single-call assertions.</returns>
  [Theory]
  [InlineData(false, -1)]
  [InlineData(false, 0)]
  [InlineData(false, 15)]
  [InlineData(true, -1)]
  [InlineData(true, 17)]
  public async Task MalformedNativeReadsAreNotSuccessfulData(bool ultralight, int length) {
    var host = new Host();
    host.Native.Response = length < 0 ? null : new byte[length];
    await using IAndroidNfcRawConnection connection = ultralight
      ? (await host.OpenUltralightAsync()).Value : (await host.OpenClassicAsync()).Value;
    var result = ultralight ? await ((IAndroidMifareUltralightConnection)connection).ReadPagesAsync(0)
      : await ((IAndroidMifareClassicConnection)connection).ReadBlockAsync(0);
    Assert.Equal(NfcErrorCode.InvalidData, result.Error!.Code);
    Assert.Equal(NfcMutationDisposition.NotAttempted, result.Effects.Mutation);
    Assert.Single(host.Native.Calls);
  }

  /// <summary>Preserves unsupported future type metadata through raw access but never guesses typed command support.</summary>
  /// <param name="ultralight">The requested typed family.</param>
  /// <returns>Completion of native-type preservation and no-RF assertions.</returns>
  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task FutureNativeTypesDoNotGainGuessedTypedOperations(bool ultralight) {
    var host = new Host();
    host.Native.NativeType = 123;
    await using IAndroidNfcRawConnection connection = ultralight
      ? (await host.OpenUltralightAsync()).Value : (await host.OpenClassicAsync()).Value;
    var raw = await connection.QueryMetadataAsync();
    Assert.True(raw.IsSuccess);
    var result = ultralight ? await ((IAndroidMifareUltralightConnection)connection).ReadPagesAsync(0)
      : await ((IAndroidMifareClassicConnection)connection).ReadBlockAsync(0);
    Assert.Equal(NfcErrorCode.Unsupported, result.Error!.Code);
    Assert.Empty(host.Native.Calls);
  }

  /// <summary>Copies caller payloads before a blocked metadata preflight can delay native transmission.</summary>
  /// <param name="ultralight">Whether to write one page rather than one Classic block.</param>
  /// <returns>Completion of input immutability and single-transmission assertions.</returns>
  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task WriteBuffersAreCopiedBeforeWorkerPreflight(bool ultralight) {
    var host = new Host();
    await using IAndroidNfcRawConnection connection = ultralight
      ? (await host.OpenUltralightAsync()).Value : (await host.OpenClassicAsync()).Value;
    using var entered = new ManualResetEventSlim();
    using var finish = new ManualResetEventSlim();
    host.Native.OnMetadata = () => { entered.Set(); Wait(finish); };
    var data = new byte[ultralight ? 4 : 16];
    data[0] = 0x80;
    var pending = ultralight ? ((IAndroidMifareUltralightConnection)connection).WritePageAsync(4, data)
      : ((IAndroidMifareClassicConnection)connection).WriteBlockAsync(8, data);
    try {
      Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
      data[0] = 0;
    }
    finally { finish.Set(); }
    Assert.True((await pending).IsSuccess);
    Assert.Equal(0x80, host.Native.Written![0]);
  }

  /// <summary>Does not clear a copied key while a cancelled native authentication callback still borrows it.</summary>
  /// <returns>Completion of prompt cancellation, credential ownership, independent close and delayed zeroing assertions.</returns>
  [Fact]
  public async Task CancellationDoesNotEraseAnInFlightNativeKeyBorrow() {
    var host = new Host();
    await using var connection = (await host.OpenClassicAsync()).Value;
    using var entered = new ManualResetEventSlim();
    using var finish = new ManualResetEventSlim();
    using var cancellation = new CancellationTokenSource();
    host.Native.OnAuthenticate = () => { entered.Set(); Wait(finish); };
    byte[] key = [1, 2, 3, 4, 5, 6];
    var pending = connection.AuthenticateSectorAsync(0, AndroidMifareKeyType.A, key, cancellationToken: cancellation.Token);
    try {
      Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
      key[0] = 99;
      await cancellation.CancelAsync();
      Assert.Equal(NfcErrorCode.Cancelled, (await pending.WaitAsync(TimeSpan.FromSeconds(5))).Error!.Code);
      await host.Native.Closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
      Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6 }, host.Native.BorrowedKey);
      Assert.True(host.Owner.IsBusy);
    }
    finally { finish.Set(); }
    Assert.True((await connection.CloseAsync()).IsSuccess);
    Assert.All(host.Native.BorrowedKey!, value => Assert.Equal(0, value));
  }

  /// <summary>Clears unclaimed copied credentials and transfers claimed credentials exclusively to the native worker.</summary>
  [Fact]
  public void CredentialOwnershipHasNoDoubleBorrowOrPostCancellationBorrow() {
    using var released = new AndroidMifareKeyBuffer(new byte[6]);
    released.Dispose();
    Assert.Equal(NfcErrorCode.Cancelled, Assert.Throws<NfcConnectionException>(() => released.Take()).Error.Code);
    using var claimed = new AndroidMifareKeyBuffer(new byte[] { 1, 2, 3, 4, 5, 6 });
    var bytes = claimed.Take();
    claimed.Dispose();
    Assert.Equal(1, bytes[0]);
    Assert.Throws<NfcConnectionException>(() => claimed.Take());
    System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes);
  }

  /// <summary>Interrupts an actual mutation independently and holds the shared gate until its worker really exits.</summary>
  /// <param name="deadline">Whether a deadline rather than caller cancellation interrupts the request.</param>
  /// <returns>Completion of unknown-effect, busy-operation and no-early-reacquisition assertions.</returns>
  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task InterruptedMutationRetainsUnknownEffectsAndExclusiveOwnership(bool deadline) {
    var host = new Host();
    await using var connection = (await host.OpenClassicAsync()).Value;
    using var entered = new ManualResetEventSlim();
    using var finish = new ManualResetEventSlim();
    using var cancellation = new CancellationTokenSource();
    host.Native.OnWrite = () => { entered.Set(); Wait(finish); };
    var pending = connection.WriteBlockAsync(8, new byte[16], deadline ? TimeSpan.FromSeconds(1) : null, cancellation.Token);
    try {
      Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
      Assert.Equal(NfcErrorCode.Busy, (await connection.ReadBlockAsync(8)).Error!.Code);
      Assert.Equal(NfcErrorCode.Busy, (await host.OpenUltralightAsync()).Error!.Code);
      if (!deadline) await cancellation.CancelAsync();
      var result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
      Assert.Equal(deadline ? NfcErrorCode.Timeout : NfcErrorCode.Cancelled, result.Error!.Code);
      Assert.Equal(NfcMutationDisposition.OutcomeUnknown, result.Effects.Mutation);
      Assert.True(host.Owner.IsBusy);
      Assert.Single(host.Native.Calls);
    }
    finally { finish.Set(); }
    Assert.True((await connection.CloseAsync()).IsSuccess);
    Assert.False(host.Owner.IsBusy);
  }

  /// <summary>Does not transmit when cancellation wins during typed native metadata preflight.</summary>
  /// <returns>Completion of no-mutation, no-command and independent resource-release assertions.</returns>
  [Fact]
  public async Task CancellationDuringTypedPreflightDoesNotMutate() {
    var host = new Host();
    await using var connection = (await host.OpenUltralightAsync()).Value;
    using var entered = new ManualResetEventSlim();
    using var finish = new ManualResetEventSlim();
    using var cancellation = new CancellationTokenSource();
    host.Native.OnMetadata = () => { entered.Set(); Wait(finish); };
    var pending = connection.WritePageAsync(4, new byte[4], cancellationToken: cancellation.Token);
    try {
      Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
      await cancellation.CancelAsync();
      var result = await pending.WaitAsync(TimeSpan.FromSeconds(5));
      Assert.Equal(NfcErrorCode.Cancelled, result.Error!.Code);
      Assert.Equal(NfcMutationDisposition.NotAttempted, result.Effects.Mutation);
      Assert.True(host.Owner.IsBusy);
    }
    finally { finish.Set(); }
    Assert.True((await connection.CloseAsync()).IsSuccess);
    Assert.Empty(host.Native.Calls);
  }

  /// <summary>Classifies native write failure without erasing unknown effects or replaying the mutation.</summary>
  /// <returns>Completion of native-error, single-command and cleanup assertions.</returns>
  [Fact]
  public async Task NativeMutationFailureIsNotAnUnattemptedWrite() {
    var host = new Host();
    await using var connection = (await host.OpenClassicAsync()).Value;
    host.Native.OnWrite = () => throw new IOException("Test failed mutation.");
    var result = await connection.WriteBlockAsync(8, new byte[16]);
    Assert.Equal(NfcErrorCode.IoFailure, result.Error!.Code);
    Assert.Equal(NfcMutationDisposition.OutcomeUnknown, result.Effects.Mutation);
    Assert.Single(host.Native.Calls);
    Assert.Equal(1, host.Native.Closes);
    Assert.Same(result, host.Observer.Results.Last());
  }

  /// <summary>Uses one gate for typed, raw and advanced native-style acquisitions and requires explicit close before switching.</summary>
  /// <returns>Completion of cross-surface exclusivity and exact-technology switching assertions.</returns>
  [Fact]
  public async Task TypedRawAndNativeConnectionsCannotOverlap() {
    var host = new Host();
    await using var first = (await host.OpenClassicAsync()).Value;
    Assert.Equal(NfcErrorCode.Busy, (await host.OpenRawAsync()).Error!.Code);
    var native = await host.Owner.OpenAsync(() => host.Native, _ => null,
      NfcOperationContext.Create(host.Tag.SessionId, host.Tag.Id), new(() => null, (_, _) => { }, _ => { }), null, default);
    Assert.Equal(NfcErrorCode.Busy, native.Error!.Code);
    Assert.Equal(1, host.Native.Connects);
    Assert.True((await first.CloseAsync()).IsSuccess);
    await using var next = (await host.OpenUltralightAsync()).Value;
    Assert.Equal(AndroidNfcRawTechnology.MifareUltralight, next.Technology);
    Assert.Equal(2, host.Native.Connects);
    Assert.Equal(1, host.Native.Closes);
  }

  /// <summary>Distinguishes optional technology absence and already-cancelled acquisition without connecting.</summary>
  /// <returns>Completion of absent technology, pre-cancellation and no-lookup assertions.</returns>
  [Fact]
  public async Task AbsentOrPreCancelledTechnologyDoesNotConnect() {
    var host = new Host { Absent = true };
    Assert.Equal(NfcErrorCode.Unsupported, (await host.OpenClassicAsync()).Error!.Code);
    Assert.Equal(NfcErrorCode.Unsupported, (await host.OpenUltralightAsync()).Error!.Code);
    host.Absent = false;
    using var cancellation = new CancellationTokenSource();
    await cancellation.CancelAsync();
    Assert.Equal(NfcErrorCode.Cancelled, (await host.OpenClassicAsync(cancellation.Token)).Error!.Code);
    Assert.Equal(0, host.Native.Connects);
  }

  /// <summary>Does not borrow credentials or issue commands for an already-cancelled typed request.</summary>
  /// <returns>Completion of no-native-call and retained-valid-lease assertions.</returns>
  [Fact]
  public async Task PreCancelledTypedAuthenticationDoesNotBorrowOrTransmit() {
    var host = new Host();
    await using var connection = (await host.OpenClassicAsync()).Value;
    using var cancellation = new CancellationTokenSource();
    await cancellation.CancelAsync();
    var result = await connection.AuthenticateSectorAsync(0, AndroidMifareKeyType.A, new byte[6], cancellationToken: cancellation.Token);
    Assert.Equal(NfcErrorCode.Cancelled, result.Error!.Code);
    Assert.Equal(NfcMutationDisposition.NotAttempted, result.Effects.Mutation);
    Assert.Empty(host.Native.Calls);
    Assert.Null(host.Native.BorrowedKey);
    Assert.True(connection.IsValid);
    Assert.Same(result, host.Observer.Results.Last());
  }

  /// <summary>Reports failed cleanup separately from an earlier completed mutation and quarantines all typed/native acquisition.</summary>
  /// <returns>Completion of resource-failure, managed-disposal and stale-lifetime assertions.</returns>
  [Fact]
  public async Task CleanupFailureNeverBecomesSuccessfulRelease() {
    var host = new Host();
    var connection = (await host.OpenClassicAsync()).Value;
    var written = await connection.WriteBlockAsync(8, new byte[16]);
    host.Native.FailClose = true;
    var closed = await connection.CloseAsync();
    Assert.Equal(NfcErrorCode.ResourceFailure, closed.Error!.Code);
    Assert.NotNull(closed.Effects.CleanupError);
    Assert.Equal(NfcMutationDisposition.Completed, written.Effects.Mutation);
    Assert.Equal(NfcErrorCode.ResourceFailure, (await host.OpenUltralightAsync()).Error!.Code);
    await Assert.ThrowsAsync<IOException>(async () => await connection.DisposeAsync());
    Assert.Throws<ObjectDisposedException>(() => { _ = connection.ReadBlockAsync(8); });
  }

  /// <summary>Prevents typed APIs from reviving a replaced tag and distinguishes managed disposal from native invalidation.</summary>
  /// <returns>Completion of tag and managed lifetime assertions.</returns>
  [Fact]
  public async Task ExpiredAndDisposedLifetimesCannotIssueCommands() {
    var host = new Host();
    var connection = (await host.OpenUltralightAsync()).Value;
    host.Tag.Invalidate(NfcInvalidationReason.Replaced);
    Assert.Equal(NfcErrorCode.InvalidTag, (await connection.ReadPagesAsync(4)).Error!.Code);
    await connection.DisposeAsync();
    Assert.Throws<ObjectDisposedException>(() => { _ = connection.QueryUltralightMetadataAsync(); });
    Assert.Throws<ObjectDisposedException>(() => { _ = connection.WritePageAsync(4, new byte[4]); });
    Assert.Empty(host.Native.Calls);
    Assert.Equal(NfcErrorCode.InvalidTag, (await host.OpenClassicAsync()).Error!.Code);
  }

  /// <summary>Preserves barcode native type and copied binary bytes without adding a connection or interpreting its payload.</summary>
  [Fact]
  public void BarcodeMetadataIsImmutableAndDistinguishesAbsentFromEmpty() {
    byte[] bytes = [0x80, 0xFF, 0];
    var metadata = new AndroidNfcBarcodeMetadata(123, bytes);
    bytes[0] = 0;
    Assert.Equal(123, metadata.NativeType);
    Assert.Equal(new byte[] { 0x80, 0xFF, 0 }, metadata.Barcode!.Value.ToArray());
    Assert.Null(new AndroidNfcBarcodeMetadata(-1, null).Barcode);
    Assert.Empty(new AndroidNfcBarcodeMetadata(1, []).Barcode!.Value);
  }

  /// <summary>Bounds intentionally blocked test workers so an assertion cannot leave an unbounded native substitute.</summary>
  /// <param name="signal">The test-controlled release gate.</param>
  /// <exception cref="TimeoutException">The worker was not released within fifteen seconds.</exception>
  private static void Wait(ManualResetEventSlim signal) {
    if (!signal.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("MIFARE test worker was not released.");
  }

  /// <summary>Supplies production ownership and operation services, replacing only native lookup and RF calls.</summary>
  private sealed class Host {
    /// <summary>Gets the coordinator-wide exclusive resource gate.</summary>
    internal NfcConnectionOwner Owner { get; } = new(NullLogger.Instance);
    /// <summary>Gets the recorded native boundary, never a second plugin implementation.</summary>
    internal Technology Native { get; } = new();
    /// <summary>Gets the exact committed public outcomes.</summary>
    internal Observer Observer { get; } = new();
    /// <summary>Gets the immutable multi-technology discovery and its operational lifetime.</summary>
    internal NfcDiscoveredTag Tag { get; } = new(Guid.NewGuid(), new(null,
      ["android.nfc.tech.NfcA", "android.nfc.tech.MifareClassic", "android.nfc.tech.MifareUltralight"],
      [NfcProtocol.Mifare], new(NfcNdefSupport.Unsupported, null, null, null, NfcDataProvenance.Cached),
      new(NfcDataProvenance.NoData, null)));
    /// <summary>Retains the production session services used by every typed/raw facade.</summary>
    private readonly NfcTagContext _services;
    /// <summary>Gets or sets whether the exact native technology is absent.</summary>
    internal bool Absent { get; set; }

    /// <summary>Creates the real operation observer, dispatcher and tag-loss propagation services.</summary>
    internal Host() {
      var operations = new NfcOperationExecutor(new NfcEventDispatcher(action => { action(); return Task.CompletedTask; }), [Observer]);
      _services = new(Tag.SessionId, Owner, operations, () => { }, action => action(), () => null,
        (tag, error) => tag.Invalidate(NfcInvalidationReason.TagLost, error));
    }

    /// <summary>Uses production typed Classic acquisition and the shared reservation.</summary>
    /// <param name="token">The acquisition cancellation token.</param>
    /// <returns>The real typed facade or its exact native/ownership failure.</returns>
    internal Task<NfcResult<IAndroidMifareClassicConnection>> OpenClassicAsync(CancellationToken token = default) =>
      AndroidNfcRawConnection.OpenAsync<IAndroidMifareClassicConnection>(Tag, _services,
        new(AndroidNfcRawTechnology.MifareClassic, () => Lookup(AndroidNfcRawTechnology.MifareClassic), Map),
        (lease, services) => new AndroidMifareClassicConnection(lease, services), null, token);

    /// <summary>Uses production typed Ultralight acquisition without substituting NFC-A.</summary>
    /// <param name="token">The acquisition cancellation token.</param>
    /// <returns>The real typed facade or its exact native/ownership failure.</returns>
    internal Task<NfcResult<IAndroidMifareUltralightConnection>> OpenUltralightAsync(CancellationToken token = default) =>
      AndroidNfcRawConnection.OpenAsync<IAndroidMifareUltralightConnection>(Tag, _services,
        new(AndroidNfcRawTechnology.MifareUltralight, () => Lookup(AndroidNfcRawTechnology.MifareUltralight), Map),
        (lease, services) => new AndroidMifareUltralightConnection(lease, services), null, token);

    /// <summary>Requests a separate raw facade through the same production owner for exclusivity assertions.</summary>
    /// <returns>The raw acquisition result without replacing an existing typed owner.</returns>
    internal Task<NfcResult<IAndroidNfcRawConnection>> OpenRawAsync() =>
      AndroidNfcRawConnection.OpenAsync(Tag, _services, AndroidNfcRawTechnology.MifareClassic,
        () => Lookup(AndroidNfcRawTechnology.MifareClassic), Map, null, default);

    /// <summary>Records exact worker lookup only after the production owner admits acquisition.</summary>
    /// <param name="kind">The exact requested family.</param>
    /// <returns>The recorded native transport.</returns>
    /// <exception cref="NfcConnectionException">The optional native technology is absent.</exception>
    private Technology Lookup(AndroidNfcRawTechnology kind) {
      if (Absent) throw new NfcConnectionException(new(NfcErrorCode.Unsupported, "android.technology.unavailable"));
      Native.Kind = kind;
      return Native;
    }

    /// <summary>Classifies intentional native I/O errors without translating arbitrary programming faults.</summary>
    /// <param name="error">The native-boundary exception.</param>
    /// <returns>The typed native I/O error, or null for an unclassified programming exception.</returns>
    private static NfcError? Map(Exception error) => error is IOException ? new(NfcErrorCode.IoFailure, "test.mifare.io") : null;
  }

  /// <summary>Records the exact public outcomes returned by the production operation executor.</summary>
  private sealed class Observer : INfcOperationObserver {
    /// <summary>Gets committed outcomes in notification order.</summary>
    internal List<NfcResult> Results { get; } = [];
    /// <inheritdoc />
    public void OnCompleted(NfcResult result) => Results.Add(result);
  }

  /// <summary>Replaces only native metadata, connection and RF calls while preserving production orchestration.</summary>
  private sealed class Technology : IAndroidMifareClassicTechnology, IAndroidMifareUltralightTechnology,
    INfcConnectionTransport<IAndroidNfcRawTechnology> {
    /// <summary>Gets or sets the family requested by exact worker lookup.</summary>
    internal AndroidNfcRawTechnology Kind { get; set; }
    /// <summary>Gets or sets the native type, including supported unknown and future values.</summary>
    internal int NativeType { get; set; } = -1;
    /// <summary>Gets or sets the native Classic memory size.</summary>
    internal int Size { get; set; } = 4096;
    /// <summary>Gets or sets the actual native sector count.</summary>
    internal int Sectors { get; set; } = 40;
    /// <summary>Gets or sets the actual native block count.</summary>
    internal int Blocks { get; set; } = 256;
    /// <summary>Gets or sets the native fixed-size read bytes.</summary>
    internal byte[]? Response { get; set; } = new byte[16];
    /// <summary>Gets native command order without credential contents.</summary>
    internal List<string> Calls { get; } = [];
    /// <summary>Gets the copied native write payload.</summary>
    internal byte[]? Written { get; private set; }
    /// <summary>Gets the actual borrowed managed credential solely to assert its lifetime and subsequent zeroing.</summary>
    internal byte[]? BorrowedKey { get; private set; }
    /// <summary>Gets or sets the native authentication response.</summary>
    internal bool AuthenticationResult { get; set; } = true;
    /// <summary>Gets or sets whether commands assert successful authentication was retained.</summary>
    internal bool RequireAuthentication { get; set; }
    /// <summary>Retains native authentication until connection close.</summary>
    private bool _authenticated;
    /// <summary>Gets or sets a blocked native metadata preflight.</summary>
    internal Action? OnMetadata { get; set; }
    /// <summary>Gets or sets blocked/failing native authentication.</summary>
    internal Action? OnAuthenticate { get; set; }
    /// <summary>Gets or sets blocked/failing native mutation.</summary>
    internal Action? OnWrite { get; set; }
    /// <summary>Gets or sets a failed native release.</summary>
    internal bool FailClose { get; set; }
    /// <summary>Gets whether all recorded native calls ran on worker threads.</summary>
    internal bool WorkerOnly { get; private set; } = true;
    /// <summary>Gets native connect count.</summary>
    internal int Connects { get; private set; }
    /// <summary>Gets native close count.</summary>
    internal int Closes { get; private set; }
    /// <summary>Signals independent native close without releasing a deliberately blocked worker.</summary>
    internal TaskCompletionSource Closed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    /// <inheritdoc />
    public IAndroidNfcRawTechnology Native => this;
    /// <inheritdoc />
    public int MaxTransceiveLength => 253;
    /// <inheritdoc />
    public void Connect() { WorkerOnly &= Thread.CurrentThread.IsThreadPoolThread; Connects++; }
    /// <inheritdoc />
    public void Close() {
      Closes++;
      _authenticated = false;
      Closed.TrySetResult();
      if (FailClose) throw new IOException("Test release failure.");
    }
    /// <summary>Leaves the test-owned recorder available after native close for lifetime assertions.</summary>
    public void Dispose() { }
    /// <inheritdoc />
    public AndroidNfcRawMetadata QueryMetadata() {
      OnMetadata?.Invoke();
      return Kind == AndroidNfcRawTechnology.MifareClassic
        ? new AndroidMifareClassicMetadata(NativeType, Size, Sectors, Blocks, 253, 500)
        : new AndroidMifareUltralightMetadata(NativeType, 253, 500);
    }
    /// <inheritdoc />
    public int? SetTimeout(int milliseconds) => milliseconds;
    /// <inheritdoc />
    public byte[]? Transceive(byte[] command) { Record("raw"); return [0x90, 0]; }
    /// <inheritdoc />
    public int BlockToSector(int block) { Record($"blockToSector:{block}"); return block < 128 ? block / 4 : 32 + (block - 128) / 16; }
    /// <inheritdoc />
    public int SectorToBlock(int sector) { Record($"sectorToBlock:{sector}"); return sector < 32 ? sector * 4 : 128 + (sector - 32) * 16; }
    /// <inheritdoc />
    public int GetBlockCountInSector(int sector) { Record($"sectorBlocks:{sector}"); return sector < 32 ? 4 : 16; }
    /// <inheritdoc />
    public bool Authenticate(int sector, AndroidMifareKeyType keyType, byte[] key) {
      Calls.Add($"auth:{keyType}:{sector}");
      WorkerOnly &= Thread.CurrentThread.IsThreadPoolThread;
      BorrowedKey = key;
      OnAuthenticate?.Invoke();
      _authenticated = AuthenticationResult;
      return AuthenticationResult;
    }
    /// <inheritdoc />
    public byte[]? ReadBlock(int block) { Record($"read:{block}"); return Response; }
    /// <inheritdoc />
    public void WriteBlock(int block, byte[] data) { Record($"write:{block}"); Written = data.ToArray(); OnWrite?.Invoke(); }
    /// <inheritdoc />
    public void Increment(int block, int value) => Record($"increment:{block}:{value}");
    /// <inheritdoc />
    public void Decrement(int block, int value) => Record($"decrement:{block}:{value}");
    /// <inheritdoc />
    public void Restore(int block) => Record($"restore:{block}");
    /// <inheritdoc />
    public void Transfer(int block) => Record($"transfer:{block}");
    /// <inheritdoc />
    public byte[]? ReadPages(int page) { Record($"pages:{page}"); return Response; }
    /// <inheritdoc />
    public void WritePage(int page, byte[] data) { Record($"page:{page}"); Written = data.ToArray(); OnWrite?.Invoke(); }

    /// <summary>Checks retained connection authentication and records one native command without sensitive data.</summary>
    /// <param name="operation">The non-sensitive operation description.</param>
    private void Record(string operation) {
      WorkerOnly &= Thread.CurrentThread.IsThreadPoolThread;
      if (RequireAuthentication) Assert.True(_authenticated);
      Calls.Add(operation);
    }
  }
}
