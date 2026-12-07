using System.Collections.Generic;
using System.Linq;
using SystemVerilogCore.Skill;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// The SKILL lexer / parser (<c>SystemVerilogCore.Skill</c>).
///
/// <para>
/// This layer exists to support hierarchical completion in <c>.il</c> files:
/// "what names are visible at the caret" and "what does <c>I0</c> in <c>I0.</c>
/// refer to". The tests pin exactly those two questions plus the lexical
/// tolerance a half-typed editor buffer needs.
/// </para>
/// </summary>
public class SkillLexerTests
{
    private static List<SkillToken> Tokens(string text) =>
        SkillLexer.Tokenize(text).Where(t => t.Kind != SkillTokenKind.End).ToList();

    [Fact]
    public void Tokenize_ReadsParensSymbolsAndNumbers()
    {
        List<SkillToken> tokens = Tokens("(setq I0 1)");

        Assert.Equal(
            new[]
            {
                SkillTokenKind.OpenParen,
                SkillTokenKind.Symbol,
                SkillTokenKind.Symbol,
                SkillTokenKind.Number,
                SkillTokenKind.CloseParen
            },
            tokens.Select(t => t.Kind).ToArray());
        Assert.Equal(new[] { "(", "setq", "I0", "1", ")" }, tokens.Select(t => t.Text).ToArray());
    }

    [Fact]
    public void Tokenize_AlwaysEndsWithEndToken()
    {
        IReadOnlyList<SkillToken> tokens = SkillLexer.Tokenize("I0");

        Assert.Equal(SkillTokenKind.End, tokens[^1].Kind);
        Assert.Empty(SkillLexer.Tokenize("").Where(t => t.Kind != SkillTokenKind.End));
        Assert.Single(SkillLexer.Tokenize(""), t => t.Kind == SkillTokenKind.End);
    }

    [Fact]
    public void Tokenize_NullIsAnEmptyDocument()
    {
        IReadOnlyList<SkillToken> tokens = SkillLexer.Tokenize(null);

        Assert.Single(tokens);
        Assert.Equal(SkillTokenKind.End, tokens[0].Kind);
    }

    [Fact]
    public void Tokenize_LineCommentRunsToEndOfLine()
    {
        List<SkillToken> tokens = Tokens("a ; I0. do not complete this\nb");

        SkillToken comment = tokens.Single(t => t.Kind == SkillTokenKind.Comment);
        Assert.Equal("; I0. do not complete this", comment.Text);
        Assert.Equal("b", tokens[^1].Text);
    }

    [Fact]
    public void Tokenize_StringIsDecodedAndQuotesAreExcluded()
    {
        SkillToken str = Tokens("\"a\\\"b\"").Single();

        Assert.Equal(SkillTokenKind.String, str.Kind);
        Assert.Equal("a\"b", str.Text);
    }

    [Fact]
    public void Tokenize_UnterminatedStringDoesNotThrow()
    {
        // Half-typed input is normal in an editor; a throw would kill the
        // completion request that is probably being made right now.
        List<SkillToken> tokens = Tokens("\"unfinished");

        Assert.Single(tokens);
        Assert.Equal(SkillTokenKind.String, tokens[0].Kind);
        Assert.Equal("unfinished", tokens[0].Text);
    }

    [Fact]
    public void Tokenize_KeepsSlotAccessOperatorAsOneSymbol()
    {
        // `->` must not be read as a number: the sign only counts when a digit
        // follows it.
        Assert.Equal(new[] { "I0", "->", "name" }, Tokens("I0->name").Select(t => t.Text).ToArray());
    }

    [Fact]
    public void Tokenize_ReadsNegativeAndExponentNumbers()
    {
        Assert.Equal(SkillTokenKind.Number, Tokens("-5").Single().Kind);
        Assert.Equal(SkillTokenKind.Number, Tokens("1e-3").Single().Kind);
        Assert.Equal(SkillTokenKind.Number, Tokens("2.5").Single().Kind);
    }

    [Fact]
    public void Tokenize_QuoteIsItsOwnToken()
    {
        List<SkillToken> tokens = Tokens("'(a b)");

        Assert.Equal(SkillTokenKind.Quote, tokens[0].Kind);
        Assert.Equal(SkillTokenKind.OpenParen, tokens[1].Kind);
    }

    [Fact]
    public void Tokenize_SymbolsKeepSkillPunctuation()
    {
        Assert.Equal(
            new[] { "list?", "foo-bar", "a_b", "x*y" },
            Tokens("list? foo-bar a_b x*y").Select(t => t.Text).ToArray());
    }

    [Fact]
    public void Tokenize_SpansPointIntoTheSource()
    {
        const string text = "(setq I0 1)";
        List<SkillToken> tokens = Tokens(text);

        foreach (SkillToken token in tokens.Where(t => t.Kind != SkillTokenKind.String))
        {
            Assert.Equal(token.Text, text.Substring(token.Start, token.Length));
        }
    }
}
