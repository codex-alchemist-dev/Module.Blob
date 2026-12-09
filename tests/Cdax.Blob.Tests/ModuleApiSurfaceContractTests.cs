using System.Reflection;
using Cdax.Blob;
using Cdax.Testing.ModuleContracts;

namespace Cdax.Blob.Tests;

/// <summary>The Cdax.Blob.Abstractions public API contract (doc 49 section 8).</summary>
public sealed class BlobAbstractionsApiContract : ModuleApiSurfaceContractTests
{
    protected override Assembly ModuleAssembly => typeof(IBlobStore).Assembly;

    protected override ModuleApiVersion ApiVersion => new(1, 1, 0);

    protected override string SnapshotPath => ModuleContractPaths.ApiSnapshot("Cdax.Blob.Abstractions");
}
