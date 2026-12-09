using System.Security.Cryptography;
using Microsoft.Extensions.Time.Testing;

namespace Cdax.Blob.Tests;

public sealed class FileBlobStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "module-blob-" + Guid.NewGuid().ToString("N"));
    private readonly Guid _alice = Guid.NewGuid();
    private readonly Guid _bob = Guid.NewGuid();
    private readonly FakeTimeProvider _time = new(DateTimeOffset.UtcNow);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private FileBlobStore Create(int maxActive = 8, int ttlHours = 24) =>
        new(new BlobStoreOptions { RootDirectory = _root, MaxActiveUploadsPerPrincipal = maxActive, UploadTtlHours = ttlHours }, _time);

    private static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static async Task<string> UploadAsync(FileBlobStore store, Guid owner, byte[] bytes, CancellationToken ct)
    {
        var session = await store.CreateUploadAsync(owner, bytes.Length, Sha(bytes), ct);
        Assert.NotNull(session);
        var result = await store.AppendAsync(owner, session.Id, 0, new MemoryStream(bytes), bytes.Length, ct);
        Assert.Equal(AppendStatus.Completed, result.Status);
        return result.Hash!;
    }

    [Fact]
    public async Task Uploaded_blob_round_trips_and_names_its_uploader()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = Create();
        var hash = await UploadAsync(store, _alice, [1, 2, 3, 4], ct);

        var handle = await store.OpenAsync(hash, ct);
        Assert.NotNull(handle);
        Assert.Equal(4, handle.Length);
        using (handle.Content)
        using (var copy = new MemoryStream())
        {
            await handle.Content.CopyToAsync(copy, ct);
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, copy.ToArray());
        }

        Assert.True(await store.IsUploaderAsync(hash, _alice, ct));
        Assert.False(await store.IsUploaderAsync(hash, _bob, ct));
    }

    [Fact]
    public async Task Multi_chunk_upload_reports_progress_then_completes()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = Create();
        byte[] bytes = [10, 20, 30, 40, 50];
        var session = await store.CreateUploadAsync(_alice, bytes.Length, Sha(bytes), ct);
        Assert.NotNull(session);

        var first = await store.AppendAsync(_alice, session.Id, 0, new MemoryStream(bytes[..2]), 2, ct);
        Assert.Equal(AppendStatus.Accepted, first.Status);
        Assert.Equal(2, first.Offset);

        var second = await store.AppendAsync(_alice, session.Id, 2, new MemoryStream(bytes[2..]), 3, ct);
        Assert.Equal(AppendStatus.Completed, second.Status);
        Assert.Equal(Sha(bytes), second.Hash);
        Assert.Null(await store.GetUploadAsync(_alice, session.Id, ct));
    }

    [Fact]
    public async Task Wrong_offset_is_rejected_with_the_held_offset()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = Create();
        var session = await store.CreateUploadAsync(_alice, 4, null, ct);
        var result = await store.AppendAsync(_alice, session!.Id, 2, new MemoryStream([1, 2]), 2, ct);
        Assert.Equal(AppendStatus.OffsetMismatch, result.Status);
        Assert.Equal(0, result.Offset);
    }

    [Fact]
    public async Task A_chunk_past_the_declared_length_is_bad()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = Create();
        var session = await store.CreateUploadAsync(_alice, 2, null, ct);
        var result = await store.AppendAsync(_alice, session!.Id, 0, new MemoryStream([1, 2, 3]), 3, ct);
        Assert.Equal(AppendStatus.BadChunk, result.Status);
    }

    [Fact]
    public async Task A_short_body_is_bad_and_leaves_the_upload_at_its_offset()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = Create();
        var session = await store.CreateUploadAsync(_alice, 4, null, ct);
        var result = await store.AppendAsync(_alice, session!.Id, 0, new MemoryStream([1]), 3, ct);
        Assert.Equal(AppendStatus.BadChunk, result.Status);
        Assert.Equal(0, (await store.GetUploadAsync(_alice, session.Id, ct))!.Offset);
    }

    [Fact]
    public async Task Only_the_owner_may_continue_an_upload()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = Create();
        var session = await store.CreateUploadAsync(_alice, 1, null, ct);
        Assert.Null(await store.GetUploadAsync(_bob, session!.Id, ct));
        var result = await store.AppendAsync(_bob, session.Id, 0, new MemoryStream([1]), 1, ct);
        Assert.Equal(AppendStatus.NotFound, result.Status);
    }

    [Fact]
    public async Task A_hash_mismatch_discards_the_upload()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = Create();
        var session = await store.CreateUploadAsync(_alice, 3, new string('a', 64), ct);
        var result = await store.AppendAsync(_alice, session!.Id, 0, new MemoryStream([1, 2, 3]), 3, ct);
        Assert.Equal(AppendStatus.HashMismatch, result.Status);
        Assert.Null(await store.GetUploadAsync(_alice, session.Id, ct));
    }

    [Fact]
    public async Task Active_upload_limit_is_per_owner()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = Create(maxActive: 1);
        Assert.NotNull(await store.CreateUploadAsync(_alice, 10, null, ct));
        Assert.Null(await store.CreateUploadAsync(_alice, 10, null, ct));
        Assert.NotNull(await store.CreateUploadAsync(_bob, 10, null, ct));
    }

    [Fact]
    public async Task Stale_uploads_are_discarded_after_the_ttl()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = Create(maxActive: 1, ttlHours: 24);
        var stale = await store.CreateUploadAsync(_alice, 10, null, ct);
        Assert.NotNull(stale);
        Assert.Null(await store.CreateUploadAsync(_alice, 10, null, ct));

        _time.Advance(TimeSpan.FromHours(25));
        Assert.NotNull(await store.CreateUploadAsync(_alice, 10, null, ct));
        Assert.Null(await store.GetUploadAsync(_alice, stale.Id, ct));
    }

    [Fact]
    public async Task The_same_bytes_from_two_owners_share_one_blob_and_both_are_uploaders()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = Create();
        var first = await UploadAsync(store, _alice, [5, 5, 5], ct);
        var second = await UploadAsync(store, _bob, [5, 5, 5], ct);

        Assert.Equal(first, second);
        Assert.True(await store.IsUploaderAsync(first, _alice, ct));
        Assert.True(await store.IsUploaderAsync(first, _bob, ct));
    }

    [Fact]
    public async Task Ids_that_are_not_hashes_never_reach_the_filesystem()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = Create();
        Assert.Null(await store.OpenAsync("../" + new string('a', 61), ct));
        Assert.False(await store.IsUploaderAsync("../" + new string('a', 61), _alice, ct));
        Assert.Null(await store.GetUploadAsync(_alice, "../../etc/passwd", ct));
    }

    [Fact]
    public void Hash_and_upload_ids_must_be_hex_of_the_exact_length()
    {
        Assert.True(BlobIds.TryNormalizeHash(new string('A', 64), out var normalized));
        Assert.Equal(new string('a', 64), normalized);
        Assert.False(BlobIds.TryNormalizeHash(new string('a', 63), out _));
        Assert.False(BlobIds.TryNormalizeHash(new string('g', 64), out _));
        Assert.False(BlobIds.TryNormalizeUploadId(null, out _));
        Assert.True(BlobIds.TryNormalizeUploadId(new string('0', 32), out _));
    }

    [Fact]
    public async Task StoreAsync_commits_in_one_call_and_names_the_uploader()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = Create();
        byte[] bytes = [3, 1, 4, 1, 5];
        var hash = await store.StoreAsync(_alice, new MemoryStream(bytes), bytes.Length, Sha(bytes), ct);
        Assert.Equal(Sha(bytes), hash);
        Assert.True(await store.ExistsAsync(hash!, ct));
        Assert.True(await store.IsUploaderAsync(hash!, _alice, ct));
        Assert.False(await store.IsUploaderAsync(hash!, _bob, ct));
    }

    [Fact]
    public async Task StoreAsync_returns_null_on_hash_mismatch_or_short_stream()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = Create();
        Assert.Null(await store.StoreAsync(_alice, new MemoryStream([1, 2, 3]), 3, new string('a', 64), ct));
        Assert.Null(await store.StoreAsync(_alice, new MemoryStream([1]), 3, null, ct));
        Assert.Null(await store.StoreAsync(_alice, new MemoryStream([1]), -1, null, ct));
    }

    [Fact]
    public async Task StoreAsync_returns_null_when_the_owner_is_at_the_upload_limit()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = Create(maxActive: 1);
        Assert.NotNull(await store.CreateUploadAsync(_alice, 10, null, ct));
        Assert.Null(await store.StoreAsync(_alice, new MemoryStream([1]), 1, null, ct));
    }

    [Fact]
    public async Task ExistsAsync_is_false_for_malformed_or_unknown_hashes()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = Create();
        Assert.False(await store.ExistsAsync("not-a-hash", ct));
        Assert.False(await store.ExistsAsync(new string('b', 64), ct));
    }

    [Fact]
    public async Task DeleteAsync_removes_the_blob_and_its_uploader_records()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = Create();
        var hash = await UploadAsync(store, _alice, [7, 7], ct);
        Assert.True(await store.DeleteAsync(hash, ct));
        Assert.False(await store.ExistsAsync(hash, ct));
        Assert.False(await store.IsUploaderAsync(hash, _alice, ct));
        Assert.Null(await store.OpenAsync(hash, ct));
        Assert.False(await store.DeleteAsync(hash, ct));
    }

    [Fact]
    public async Task RacingCommitsOfTheSameBytesBothSucceed()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = Create(maxActive: 64);
        var bytes = RandomNumberGenerator.GetBytes(4096);
        for (var round = 0; round < 20; round++)
        {
            bytes = RandomNumberGenerator.GetBytes(4096);
            var sessions = new List<UploadSession>();
            for (var i = 0; i < 8; i++)
            {
                var owner = Guid.NewGuid();
                var session = await store.CreateUploadAsync(owner, bytes.Length, Sha(bytes), ct);
                Assert.NotNull(session);
                sessions.Add(session);
            }

            var results = await Task.WhenAll(sessions.Select(s => Task.Run(
                async () =>
                {
                    var result = await store.AppendAsync(s.Owner, s.Id, 0, new MemoryStream(bytes), bytes.Length, ct);
                    var reads = 0;
                    while (reads++ < 5) _ = await store.IsUploaderAsync(Sha(bytes), s.Owner, ct);
                    return result;
                },
                ct)));

            Assert.All(results, r => Assert.Equal(AppendStatus.Completed, r.Status));
            foreach (var s in sessions) Assert.True(await store.IsUploaderAsync(Sha(bytes), s.Owner, ct));
        }
    }

    [Fact]
    public async Task ConcurrentCreationsDoNotExceedTheQuota()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = Create(maxActive: 3);
        var results = await Task.WhenAll(Enumerable.Range(0, 24).Select(_ => Task.Run(
            async () => await store.CreateUploadAsync(_alice, 10, null, ct), ct)));
        Assert.Equal(3, results.Count(r => r is not null));
    }

    [Fact]
    public async Task ACompleteButUncommittedUploadIsFinishedOnTheNextPatch()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = Create();
        byte[] bytes = [9, 8, 7, 6];
        var session = await store.CreateUploadAsync(_alice, bytes.Length, Sha(bytes), ct);
        Assert.NotNull(session);

        // The request that sent the last chunk died after the write and before the commit: the part file is full, the meta remains.
        await File.WriteAllBytesAsync(Path.Combine(_root, "uploads", session.Id + ".part"), bytes, ct);
        var held = await store.GetUploadAsync(_alice, session.Id, ct);
        Assert.Equal(bytes.Length, held!.Offset);

        // The client retries the last chunk from where it believes the upload stands, which is not the offset the server holds.
        var result = await store.AppendAsync(_alice, session.Id, 2, new MemoryStream(bytes[2..]), 2, ct);
        Assert.Equal(AppendStatus.Completed, result.Status);
        Assert.Equal(Sha(bytes), result.Hash);
        Assert.True(await store.ExistsAsync(result.Hash!, ct));
        Assert.True(await store.IsUploaderAsync(result.Hash!, _alice, ct));
        Assert.Null(await store.GetUploadAsync(_alice, session.Id, ct));
    }

    private sealed class BreakingStream(byte[] first) : Stream
    {
        private int _sent;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_sent >= first.Length) throw new IOException("The request body broke.");
            var n = Math.Min(buffer.Length, first.Length - _sent);
            first.AsMemory(_sent, n).CopyTo(buffer);
            _sent += n;
            return ValueTask.FromResult(n);
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task ABrokenSourceStreamMidChunkIsAShortChunkNotAnError()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = Create();
        var session = await store.CreateUploadAsync(_alice, 8, null, ct);
        var result = await store.AppendAsync(_alice, session!.Id, 0, new BreakingStream([1, 2]), 8, ct);
        Assert.Equal(AppendStatus.BadChunk, result.Status);
        Assert.Equal(0, (await store.GetUploadAsync(_alice, session.Id, ct))!.Offset);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void A_root_directory_is_required(string root)
    {
        var options = new BlobStoreOptions { RootDirectory = root };
        Assert.Throws<ArgumentException>(() => new FileBlobStore(options, _time));
    }

    [Fact]
    public void Limits_must_be_positive()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new BlobStoreOptions { RootDirectory = _root, MaxActiveUploadsPerPrincipal = 0 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new BlobStoreOptions { RootDirectory = _root, UploadTtlHours = 0 }.Validate());
    }

    [Fact]
    public async Task A_volume_wiped_while_running_heals_on_the_next_upload()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = Create();
        await UploadAsync(store, _alice, [1, 2, 3], ct);
        Directory.Delete(_root, recursive: true);

        var hash = await UploadAsync(store, _alice, [4, 5, 6, 7], ct);
        Assert.True(await store.ExistsAsync(hash, ct));
    }

    [Fact]
    public async Task A_storage_failure_during_commit_reports_unavailable_and_the_last_chunk_can_be_resent()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = Create();
        var data = new byte[150];
        Random.Shared.NextBytes(data);
        var sha = Sha(data);
        var session = await store.CreateUploadAsync(_alice, data.Length, sha, ct);
        Assert.NotNull(session);
        Assert.Equal(AppendStatus.Accepted, (await store.AppendAsync(_alice, session.Id, 0, new MemoryStream(data[..100]), 100, ct)).Status);

        // A file where the blob's fan-out directory must go fails the commit the way a full or read-only volume does.
        var blocker = Path.Combine(_root, "blobs", sha[..2]);
        await File.WriteAllTextAsync(blocker, "in the way", ct);

        var failed = await store.AppendAsync(_alice, session.Id, 100, new MemoryStream(data[100..]), 50, ct);
        Assert.Equal(AppendStatus.StorageUnavailable, failed.Status);
        Assert.Equal(100, failed.Offset);
        Assert.Equal(100, new FileInfo(Path.Combine(_root, "uploads", session.Id + ".part")).Length);

        File.Delete(blocker);
        var retried = await store.AppendAsync(_alice, session.Id, 100, new MemoryStream(data[100..]), 50, ct);
        Assert.Equal(AppendStatus.Completed, retried.Status);
        Assert.True(await store.IsUploaderAsync(sha, _alice, ct));
    }

    [Fact]
    public async Task A_failed_session_creation_throws_an_IO_error_and_the_store_heals_afterwards()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = Create();
        await UploadAsync(store, _alice, [1], ct);

        // Replace the uploads directory with a file so creating a session fails.
        var uploads = Path.Combine(_root, "uploads");
        Directory.Delete(uploads, recursive: true);
        await File.WriteAllTextAsync(uploads, "in the way", ct);

        await Assert.ThrowsAnyAsync<IOException>(async () => await store.CreateUploadAsync(_alice, 3, null, ct));
        File.Delete(uploads);

        // The store heals once the volume is back.
        Assert.NotNull(await store.CreateUploadAsync(_alice, 3, null, ct));
    }

    [Fact]
    public async Task The_owner_record_is_written_before_the_blob_is_placed()
    {
        var ct = TestContext.Current.CancellationToken;
        var store = Create();
        var data = new byte[] { 9, 8, 7 };
        var sha = Sha(data);
        var session = await store.CreateUploadAsync(_alice, data.Length, sha, ct);
        Assert.NotNull(session);

        // Block the blob path itself with a directory: the move fails. With the owner record first, the sidecar exists but no
        // blob does; the old order could commit a blob with no readable owner.
        var target = Path.Combine(_root, "blobs", sha[..2], sha);
        Directory.CreateDirectory(target);
        var failed = await store.AppendAsync(_alice, session.Id, 0, new MemoryStream(data), data.Length, ct);
        Assert.Equal(AppendStatus.StorageUnavailable, failed.Status);
        Assert.True(File.Exists(target + ".owners"));

        Directory.Delete(target);
        var retried = await store.AppendAsync(_alice, session.Id, 0, new MemoryStream(data), data.Length, ct);
        Assert.Equal(AppendStatus.Completed, retried.Status);
        Assert.True(await store.IsUploaderAsync(sha, _alice, ct));
    }
}
