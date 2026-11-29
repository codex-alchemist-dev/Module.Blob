# Cdax.Blob

A content-addressed blob store for .NET 11. A blob id is the lowercase hex SHA-256 of its bytes. Uploads arrive in chunks, are
hash-checked when the last chunk lands, and are then committed. The filesystem implementation has no third-party dependencies.

## Packages

- `Cdax.Blob.Abstractions`: `IBlobStore`, `BlobIds`, `UploadSession`, `AppendResult`, `BlobHandle`. No dependencies.
- `Cdax.Blob`: `FileBlobStore` and `BlobStoreOptions`. Depends on the abstractions only.

The library reads no configuration keys and no environment variables. The host chooses the root directory and passes it in.
Access control (who may read a blob) is a host concern and is not part of this library.

## Use

```csharp
var store = new FileBlobStore(new BlobStoreOptions { RootDirectory = "/var/lib/myapp/blobs" }, TimeProvider.System);
var session = await store.CreateUploadAsync(ownerId, length, declaredSha256, ct);
var result = await store.AppendAsync(ownerId, session!.Id, 0, body, length, ct);
// result.Status == AppendStatus.Completed, result.Hash is the blob id
```

## Test

```
dotnet test Cdax.Blob.slnx -c Release
dotnet format Cdax.Blob.slnx --verify-no-changes
```

## Licence

AGPL-3.0-only (see `LICENSE`). Licence for this module is an owner decision still pending; see the Bazaar design doc 47.
