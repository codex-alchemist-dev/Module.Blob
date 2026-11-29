namespace Cdax.Blob;

/// <summary>
/// Settings for <see cref="FileBlobStore"/>. A host binds these from its own configuration and passes them in; the library
/// reads no configuration keys and no environment variables.
/// </summary>
public sealed class BlobStoreOptions
{
    /// <summary>
    /// Directory the store keeps its files in. Required; the host chooses it (operator-set, never taken from a request).
    /// The store creates <c>blobs/</c> and <c>uploads/</c> beneath it.
    /// </summary>
    public string RootDirectory { get; set; } = string.Empty;

    /// <summary>Unfinished uploads one owner may hold at a time.</summary>
    public int MaxActiveUploadsPerPrincipal { get; set; } = 8;

    /// <summary>Hours after which an unfinished upload is discarded.</summary>
    public int UploadTtlHours { get; set; } = 24;

    /// <summary>Throws <see cref="ArgumentException"/> or <see cref="ArgumentOutOfRangeException"/> for an unusable setting.</summary>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(RootDirectory)) throw new ArgumentException("RootDirectory is required.", nameof(RootDirectory));
        if (MaxActiveUploadsPerPrincipal < 1) throw new ArgumentOutOfRangeException(nameof(MaxActiveUploadsPerPrincipal), "Must be at least 1.");
        if (UploadTtlHours < 1) throw new ArgumentOutOfRangeException(nameof(UploadTtlHours), "Must be at least 1.");
    }
}
