# Cdax.Blob

A content-addressed blob store for .NET. A blob id is the lowercase hex SHA-256 of its bytes, so identical content is stored once.
Uploads arrive in chunks, are hash-checked when the last chunk lands, and are then committed. Reading, existence checks and
deletion are part of the same contract.

- Targets: .NET 11 (current stable) and the .NET 12 preview (advisory; runs in CI as an advisory check).
- Dependencies: none. The library uses only the .NET base class library. It is AOT-compatible.
- Scope: pure storage. It does not decide who may read a blob, when to delete one, or what a blob means. Hosts do that.

## Packages

| Package | Contents |
| --- | --- |
| `Cdax.Blob.Abstractions` | `IBlobStore`, `BlobIds`, `UploadSession`, `AppendStatus`, `AppendResult`, `BlobHandle`. Contracts only. |
| `Cdax.Blob` | `FileBlobStore` (filesystem implementation) and `BlobStoreOptions`. Depends on the abstractions. |

## Usage

Configure the store once with a root directory the host chooses. The library reads no configuration keys and no environment
variables.

```csharp
using Cdax.Blob;

var store = new FileBlobStore(
    new BlobStoreOptions { RootDirectory = "/var/lib/myapp/blobs", MaxActiveUploadsPerPrincipal = 8, UploadTtlHours = 24 },
    TimeProvider.System);
```

### One-call store

When the whole content is in hand, store it in one call. The hash is computed and checked for you.

```csharp
byte[] bytes = await File.ReadAllBytesAsync("receipt.jpg", ct);
string? hash = await store.StoreAsync(ownerId, new MemoryStream(bytes), bytes.Length, declaredSha256: null, ct);
// hash is the blob id, or null when the owner is at the upload limit, the bytes are short, or the hash does not match.
```

### Chunked upload

For large content, open an upload, send chunks at the server's current offset, and read the status of each append.

```csharp
var session = await store.CreateUploadAsync(ownerId, totalLength, declaredSha256, ct);
if (session is null) return; // too many unfinished uploads for this owner

var result = await store.AppendAsync(ownerId, session.Id, offset: 0, chunk, chunk.Length, ct);
switch (result.Status)
{
    case AppendStatus.Accepted:       /* more chunks expected at result.Offset */ break;
    case AppendStatus.Completed:      /* result.Hash is the blob id */ break;
    case AppendStatus.OffsetMismatch: /* resume from result.Offset */ break;
    case AppendStatus.HashMismatch:   /* upload discarded */ break;
    case AppendStatus.BadChunk:       /* bad length or short body */ break;
    case AppendStatus.StorageUnavailable: /* volume full or gone; resend the chunk later (callers map this to 507) */ break;
    case AppendStatus.NotFound:       /* no such upload for this owner */ break;
}
```

### Read, check and delete

```csharp
if (await store.ExistsAsync(hash, ct))
{
    var blob = await store.OpenAsync(hash, ct);               // BlobHandle { Content, Length }, or null
    using (blob!.Content)
    {
        await blob.Content.CopyToAsync(destination, ct);
    }
}

bool isUploader = await store.IsUploaderAsync(hash, ownerId, ct);
bool removed = await store.DeleteAsync(hash, ct);            // retention expiry or erasure
```

`DeleteAsync` removes the bytes and the uploader records together. The host decides when to call it.

### Validating ids from requests

Never build a path from request text. Validate first:

```csharp
if (!BlobIds.TryNormalizeHash(requestHash, out var hash)) return NotFound();
```

## Behaviour

- Blobs live under `<RootDirectory>/blobs/ab/<hash>`. Unfinished uploads live under `<RootDirectory>/uploads/`.
- Every upload is limited per owner (`MaxActiveUploadsPerPrincipal`) and expires after `UploadTtlHours` without a write.
- Writing the same bytes twice is safe. The second upload records the new owner and keeps one copy.
- Concurrent appends to one upload are serialised.

## Build and test

```
dotnet build Cdax.Blob.slnx -c Release
dotnet test tests/Cdax.Blob.Tests/Cdax.Blob.Tests.csproj -c Release
dotnet format Cdax.Blob.slnx --verify-no-changes
```

Public API members carry XML documentation, and a missing comment is a build error in the library projects.

## Licence

AGPL-3.0-only. See `LICENSE`.
