using System;
using Xunit;

// The menu catalogs (HierarchyMenuCatalog / ToolMenuCatalog) are PROCESS-GLOBAL
// static state: they are the single source of truth both hosts read, so a test
// that registers a row is visible to every other test running at the same time.
//
// That is not a test-only problem - it is the real shape - so the fix belongs
// here rather than in a per-test cleanup: the classes that MUTATE the catalogs or
// read their GLOBAL contents (the manifest generator walks every registered row)
// run in one collection, one at a time. Everything else keeps running in
// parallel.
//
// Symptom this prevents: HierarchyMenuManifestTests asserting that package.json
// contains every catalog row while another test has temporarily registered
// "testNestedPluginRow" (or a wrapper example row), which fails with
// "'testNestedPluginRow' (should appear for rtlFile ...)".
[assembly: CollectionBehavior(DisableTestParallelization = false)]

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// The xUnit collection for every test that registers / unregisters rows in the
/// process-global menu catalogs, or that reads their contents as a whole.
/// </summary>
/// <remarks>
/// <para>
/// Tests in one collection never run in parallel with each other, which is what
/// makes "register a row, assert, unregister" safe. Tests in other collections
/// still run in parallel, so this costs little.
/// </para>
/// <para>
/// <b>Why it is needed.</b> <c>HierarchyMenuManifestTests</c> and
/// <c>HierarchyMenuManifestSyncTests</c> compare the committed
/// <c>package.json</c> against EVERY registered row, so any concurrently
/// registered temporary row makes them fail with a message about that row. The
/// catalogs are static because they are the one definition both hosts read; a
/// test cannot isolate them, so the tests take turns instead.
/// </para>
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class MenuCatalogCollection
{
    /// <summary>The collection name to put on a test class.</summary>
    public const string Name = "menu catalogs";
}
