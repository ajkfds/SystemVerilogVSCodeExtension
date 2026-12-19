using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// The xUnit collection for tests that mutate the <b>process-global thread
/// pool</b>.
/// </summary>
/// <remarks>
/// <para>
/// <c>ThreadPool.SetMinThreads</c> / <c>SetMaxThreads</c> affect the whole
/// process, so a test that pins the pool to one worker makes every OTHER test
/// running at the same time starve - which looks like an unrelated flake (it was
/// first seen as "the log pump delivered nothing" while the assertion was
/// correct in isolation).
/// </para>
/// <para>
/// Such a test runs alone: one collection, no parallelisation. The pool is
/// restored in a <c>finally</c>, but a parallel test could still observe the
/// pinned state during the window, so restoring is not enough.
/// </para>
/// </remarks>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ThreadPoolCollection
{
    /// <summary>The collection name to put on a test class.</summary>
    public const string Name = "thread pool";
}
