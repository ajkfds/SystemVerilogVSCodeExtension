using System;
using System.IO;
using Xunit;

namespace SystemVerilogLanguageServer.Tests
{
    /// <summary>
    /// The compile list's walk identity must be the instance identity, not the
    /// file identity.
    ///
    /// <para>
    /// <b>Why a source check.</b> The behavioural test
    /// (<see cref="SimulationSetupParameterBranchTests"/>) drives the real parser
    /// and therefore only compiles when <c>CodeEditor2VerilogPlugin</c> is
    /// checked out beside this repository. The defect it guards against is a
    /// ONE-LINE identity expression in <c>SimulationSetup.SearchHier</c>, and it
    /// can be pinned without a parser: the rule is "the key is
    /// <c>ParsedDocument.KeyGenerator</c> with the parameter overrides", which is
    /// visible in the source.
    /// </para>
    ///
    /// <para>
    /// This is the same trade the repository already makes elsewhere (the
    /// hierarchy-walk and webview contracts are pinned by reading the generated
    /// source), and it is the only check that runs in a checkout without the
    /// desktop plugin.
    /// </para>
    /// </summary>
    public class SimulationSetupWalkIdentityTests
    {
        /// <summary>
        /// The path of <c>SimulationSetup.cs</c>, found by walking up from the
        /// test assembly. Null when the checkout is not the usual layout, in
        /// which case the tests below skip rather than fail.
        /// </summary>
        private static string? FindSimulationSetupSource()
        {
            DirectoryInfo? directory = new(AppContext.BaseDirectory);
            while (directory != null)
            {
                string candidate = Path.Combine(
                    directory.FullName, "SystemVerilogCore", "Data", "SimulationSetup.cs");
                if (File.Exists(candidate)) return candidate;
                directory = directory.Parent;
            }
            return null;
        }

        private static string ReadSourceOrSkip(out bool skip)
        {
            string? path = FindSimulationSetupSource();
            if (path == null)
            {
                skip = true;
                return string.Empty;
            }
            skip = false;
            return File.ReadAllText(path);
        }

        /// <summary>
        /// <c>SearchHier</c> builds its visit identity from
        /// <c>ParsedDocument.KeyGenerator</c> (which carries the parameter
        /// overrides), not from the file id.
        /// </summary>
        /// <remarks>
        /// The old expression was
        /// <c>projectName + ":" + file.Id + ":" + buildingBlockName</c>, which
        /// made <c>child #(.W(4))</c> and <c>child #(.W(8))</c> the same key -
        /// so the second branch was a memoisation hit and its dependencies were
        /// silently missing from the compile list.
        /// </remarks>
        [Fact]
        public void TheWalkIdentity_IsTheParseCacheKey()
        {
            string source = ReadSourceOrSkip(out bool skip);
            if (skip) return;

            Assert.Contains(
                "string visitedKey = ParsedDocument.KeyGenerator(",
                source,
                StringComparison.Ordinal);

            // The identity must not be built by hand from the file id any more.
            Assert.DoesNotContain(
                "file.Id + \":\" + buildingBlockName",
                source,
                StringComparison.Ordinal);
        }

        /// <summary>
        /// Both guards (memoisation and the cycle guard) must use that one key.
        /// Fixing only one leaves the other defect: "the memoisation is right but
        /// a legitimate parameterised recursion is cut as a cycle", or the
        /// reverse.
        /// </summary>
        [Fact]
        public void BothGuards_UseTheSameKey()
        {
            string source = ReadSourceOrSkip(out bool skip);
            if (skip) return;

            Assert.Contains("traversal.Clean.Contains(visitedKey)", source, StringComparison.Ordinal);
            Assert.Contains("traversal.Path.Contains(visitedKey)", source, StringComparison.Ordinal);
        }

        /// <summary>
        /// Every instantiation-driven walk must pass its overrides through, or
        /// the key is right but the callers hand it <c>null</c> and the defect
        /// comes back.
        /// </summary>
        [Fact]
        public void EveryInstantiationWalk_PassesItsOverrides()
        {
            string source = ReadSourceOrSkip(out bool skip);
            if (skip) return;

            // One module instantiation (own project), one cross-project
            // instantiation and one interface instantiation.
            int passed = CountOccurrences(source, "instantiation.ParameterOverrides)");
            Assert.True(
                passed >= 3,
                $"expected the module / cross-project / interface walks to pass their overrides, found {passed}");
        }

        /// <summary>
        /// The walk must read the parse of the INSTANCE it is walking, not the
        /// declaring file's plain parse.
        /// </summary>
        /// <remarks>
        /// The identity above already distinguished two parameter sets, but the
        /// parse it then read was the file's - which carries the DECLARED
        /// defaults. So <c>child #(.W(4))</c> was walked as <c>W = 8</c>, and the
        /// <c>generate if</c> branch the override selects was never read. The
        /// two facts have to agree: the same key decides both what is visited and
        /// which parse is read.
        /// </remarks>
        [Fact]
        public void TheWalk_ReadsTheInstancesOwnParse()
        {
            string source = ReadSourceOrSkip(out bool skip);
            if (skip) return;

            // The overrides are resolved to a parse through the instance cache
            // (and produced on demand when it is cold).
            Assert.Contains("ResolveParseFor(", source, StringComparison.Ordinal);
            Assert.Contains("GetInstancedParsedDocument(key)", source, StringComparison.Ordinal);

            // ...and the plain parse is not read directly in the walk any more.
            Assert.DoesNotContain(
                "ParsedDocument? parsedDocument = file.VerilogParsedResult as ParsedDocument;",
                source,
                StringComparison.Ordinal);
        }

        /// <summary>
        /// A collection that cannot describe the design must not be returned as
        /// a successful one.
        /// </summary>
        /// <remarks>
        /// The reasons are collected while walking (missing parameter-applied
        /// parse, index-only parse, depth cap) and checked before the setup is
        /// handed back, because a backend that receives a short file list cannot
        /// tell it is short.
        /// </remarks>
        [Fact]
        public void AnIncompleteCollection_IsNotReturnedAsSuccess()
        {
            string source = ReadSourceOrSkip(out bool skip);
            if (skip) return;

            Assert.Contains("public bool Incomplete =>", source, StringComparison.Ordinal);
            // The guard still refuses to hand back a short list - it now also
            // reports WHY (the partial setup goes out through `incomplete`), so
            // the pin is on the refusal, not on one exact statement.
            Assert.Contains("if (setup.Incomplete)", source, StringComparison.Ordinal);
            Assert.Contains("incomplete = setup;", source, StringComparison.Ordinal);
            Assert.Contains("return null;", source, StringComparison.Ordinal);
        }

        /// <summary>
        /// The depth cap is the backstop now that a parameterised recursion is no
        /// longer treated as a cycle, so it must still exist.
        /// </summary>
        [Fact]
        public void TheDepthCap_StillExists()
        {
            string source = ReadSourceOrSkip(out bool skip);
            if (skip) return;

            Assert.Contains("private const int MaxSearchDepth", source, StringComparison.Ordinal);
        }

        private static int CountOccurrences(string text, string value)
        {
            int count = 0;
            int index = 0;
            while (true)
            {
                index = text.IndexOf(value, index, StringComparison.Ordinal);
                if (index < 0) return count;
                count++;
                index += value.Length;
            }
        }
    }
}
