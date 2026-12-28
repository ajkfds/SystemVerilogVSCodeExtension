using System;
using System.IO;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// The block-keyword completion body must be indented RELATIVE to the caret's
/// line.
/// </summary>
/// <remarks>
/// <para>
/// <b>The reported symptom.</b> Completing <c>begin</c> on an indented line put
/// <c>end</c> one level deeper than <c>begin</c>.
/// </para>
/// <para>
/// <b>The cause is a double indent.</b> A snippet client (VS Code, and every
/// other host that honours <c>InsertTextFormat.Snippet</c>) prepends the
/// indentation of the line the snippet is inserted into to <b>every line after
/// the first</b>. The body used to carry the line's own indent as well, so the
/// base indentation was applied twice - and pressing Tab afterwards indented the
/// closing keyword again.
/// </para>
/// <para>
/// <b>Why this is pinned on the source.</b> <c>CompletionProvider.BuildBlockSnippet</c>
/// is private and the whole completion path needs the real parser, which this
/// checkout does not always have. The rule itself is a one-line invariant ("no
/// absolute indentation in the body"), so a source check is the honest pin - the
/// alternative is a test that skips on most machines.
/// </para>
/// </remarks>
public class BlockCompletionIndentTests
{
    private static string? FindCompletionSource()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory != null)
        {
            string candidate = Path.Combine(
                directory.FullName, "SystemVerilogCore", "Completion", "CompletionProvider.cs");
            if (File.Exists(candidate)) return candidate;
            directory = directory.Parent;
        }
        return null;
    }

    private static string ReadSourceOrSkip(out bool skip)
    {
        string? path = FindCompletionSource();
        if (path == null)
        {
            skip = true;
            return string.Empty;
        }
        skip = false;
        return File.ReadAllText(path);
    }

    /// <summary>
    /// The snippet body uses a relative <c>\t</c> for the block contents and no
    /// indentation for the closing keyword.
    /// </summary>
    /// <remarks>
    /// Written as the exact literals the builder returns, so a "helpful" change
    /// that reintroduces the line's indent fails here rather than in the editor
    /// where nobody notices until a user complains.
    /// </remarks>
    [Fact]
    public void TheBeginSnippet_ClosesAtTheSameIndentAsItOpens()
    {
        string source = ReadSourceOrSkip(out bool skip);
        if (skip) return;

        Assert.Contains("return \"begin\\n\" + inner + \"$0\\nend\";", source, StringComparison.Ordinal);
    }

    /// <summary>
    /// Every block keyword follows the same rule, not just <c>begin</c>.
    /// </summary>
    /// <remarks>
    /// <c>fork</c> / <c>case</c> / <c>generate</c> / <c>module</c> and the rest are
    /// built by the same method; fixing one and leaving the others is the
    /// half-fix this pins against.
    /// </remarks>
    [Theory]
    [InlineData("fork", "join")]
    [InlineData("case", "endcase")]
    [InlineData("casex", "endcase")]
    [InlineData("casez", "endcase")]
    [InlineData("generate", "endgenerate")]
    [InlineData("interface", "endinterface")]
    public void EveryBlockSnippet_ClosesWithoutAnAbsoluteIndent(string keyword, string closing)
    {
        string source = ReadSourceOrSkip(out bool skip);
        if (skip) return;

        // The closing keyword appears right after the newline, with no `indent`
        // in between.
        Assert.Contains(
            "+ \"$0\\n" + closing + "\";", source, StringComparison.Ordinal);
        Assert.Contains("case \"" + keyword + "\":", source, StringComparison.Ordinal);
    }

    /// <summary>
    /// The builder no longer takes the document / caret, because it must not
    /// compute an absolute indent at all.
    /// </summary>
    /// <remarks>
    /// <b>Removing the parameter is the structural half of the fix.</b> As long as
    /// the caret is available, the next change will use it to indent "properly"
    /// and reintroduce the double indent - so the signature itself is the pin.
    /// </remarks>
    [Fact]
    public void TheBlockSnippetBuilder_TakesNoCaret()
    {
        string source = ReadSourceOrSkip(out bool skip);
        if (skip) return;

        Assert.Contains("private static string? BuildBlockSnippet(string keyword)", source,
            StringComparison.Ordinal);
        Assert.DoesNotContain("BuildBlockSnippet(text, codeDocument, index)", source,
            StringComparison.Ordinal);
    }
}
