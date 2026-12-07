using System.Collections.Generic;
using System.Linq;
using SystemVerilogCore.Skill;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// The SKILL scope parser and the identifier-chain reader.
///
/// <para>
/// These pin the two questions completion asks: which names are visible at a
/// position, and which instance a chain like <c>I0.</c> refers to. The parser
/// does not resolve the chain to a netlist instance yet - it records the chain
/// and the binding's value text, which is what the next stage reads.
/// </para>
/// </summary>
public class SkillParserTests
{
    // ---- scopes and bindings ------------------------------------------------

    [Fact]
    public void Parse_RecordsTopLevelSetqAsAVariable()
    {
        SkillDocument document = SkillParser.Parse("(setq I0 1)");

        SkillBinding binding = document.Root.Bindings.Single();
        Assert.Equal("I0", binding.Name);
        Assert.Equal(SkillBindingKind.Variable, binding.Kind);
    }

    [Fact]
    public void Parse_KeepsTheValueTextVerbatim()
    {
        // The next stage reads this to answer "which netlist instance is I0?".
        // The parser must keep the call text without interpreting it.
        SkillDocument document = SkillParser.Parse("(setq I0 dbGetInstByName(\"I0\"))");

        Assert.Equal("dbGetInstByName(\"I0\")", document.Root.Bindings.Single().ValueText);
    }

    [Fact]
    public void Parse_SetqWithNoValueRecordsNull()
    {
        SkillDocument document = SkillParser.Parse("(setq a)");

        Assert.Null(document.Root.Bindings.Single().ValueText);
    }

    [Fact]
    public void Parse_SecondSetqReplacesRatherThanDuplicates()
    {
        SkillDocument document = SkillParser.Parse("(setq I0 1) (setq I0 2)");

        SkillBinding binding = document.Root.Bindings.Single();
        Assert.Equal("I0", binding.Name);
        Assert.Equal("2", binding.ValueText);
    }

    [Fact]
    public void Parse_ProcedureParametersAreLocalToItsBody()
    {
        SkillDocument document = SkillParser.Parse("(procedure (p1 p2) p1)");

        SkillScope function = document.Root.Children.Single();
        Assert.Equal(SkillScopeKind.Function, function.Kind);
        Assert.Equal(new[] { "p1", "p2" }, function.Bindings.Select(b => b.Name).ToArray());
        Assert.All(function.Bindings, b => Assert.Equal(SkillBindingKind.Local, b.Kind));
    }

    [Fact]
    public void Parse_DefunBindsTheFunctionNameInTheEnclosingScope()
    {
        SkillDocument document = SkillParser.Parse("(defun myFunc (a) a)");

        Assert.Equal("myFunc", document.Root.Bindings.Single().Name);
        Assert.Equal(SkillBindingKind.Function, document.Root.Bindings.Single().Kind);

        SkillScope function = document.Root.Children.Single();
        Assert.Equal("a", function.Bindings.Single().Name);
    }

    [Fact]
    public void Parse_LetBindingsAreLocalToItsBody()
    {
        SkillDocument document = SkillParser.Parse("(let ((a 1) (b 2)) a)");

        SkillScope let = document.Root.Children.Single();
        Assert.Equal(SkillScopeKind.Let, let.Kind);
        Assert.Equal(new[] { "a", "b" }, let.Bindings.Select(x => x.Name).ToArray());
    }

    [Fact]
    public void Parse_ForeachBindsTheLoopVariable()
    {
        SkillDocument document = SkillParser.Parse("(foreach x myList x)");

        SkillScope loop = document.Root.Children.Single();
        Assert.Equal(SkillScopeKind.Foreach, loop.Kind);
        Assert.Equal("x", loop.Bindings.Single().Name);
    }

    [Fact]
    public void Parse_ClassSlotsAreMembersNotVariables()
    {
        SkillDocument document = SkillParser.Parse("(defclass C () ((slotA 1) (slotB 2)))");

        SkillScope cls = document.Root.Children.Single();
        Assert.Equal(SkillScopeKind.Class, cls.Kind);
        Assert.Equal("C", cls.ClassName);

        // A slot has no owning scope: it is reached through an instance
        // (`obj->slot`), not by bare name.
        Assert.All(cls.Bindings, b => Assert.Null(b.Owner));
        Assert.Equal(new[] { "slotA", "slotB" }, cls.Bindings.Select(b => b.Name).ToArray());
    }

    // ---- visibility ---------------------------------------------------------

    [Fact]
    public void VisibleNamesAt_IncludesOuterScopesInnermostFirst()
    {
        const string text = "(setq outer 1) (let ((inner 2)) inner)";
        SkillDocument document = SkillParser.Parse(text);

        // Caret inside the let body.
        int index = text.IndexOf("inner)", System.StringComparison.Ordinal);
        IReadOnlyList<SkillBinding> visible = document.VisibleNamesAt(index);

        Assert.Equal("inner", visible[0].Name);
        Assert.Contains(visible, b => b.Name == "outer");
    }

    [Fact]
    public void VisibleNamesAt_PrefersTheInnermostDeclaration()
    {
        // `x` is bound twice: once at file level and once by the let.
        const string text = "(setq x 1) (let ((x 2)) x)";
        SkillDocument document = SkillParser.Parse(text);

        int index = text.LastIndexOf("x)", System.StringComparison.Ordinal);
        IReadOnlyList<SkillBinding> visible = document.VisibleNamesAt(index);

        Assert.Single(visible, b => b.Name == "x");
        Assert.Equal(SkillScopeKind.Let, visible.Single(b => b.Name == "x").Owner!.Kind);
    }

    [Fact]
    public void ScopeAt_FallsBackToTheFileScope()
    {
        SkillDocument document = SkillParser.Parse("(setq a 1)");

        Assert.Same(document.Root, document.ScopeAt(0));
        Assert.Same(document.Root, document.ScopeAt(9999));
    }

    // ---- identifier chains (the completion entry point) ---------------------

    [Fact]
    public void FindChainAt_DotAfterAnInstanceReturnsOneSegment()
    {
        // `I0.` - the caret sits right after the dot, so completion should offer
        // I0's members.
        const string text = "I0.";
        SkillDocument document = SkillParser.Parse(text);

        IReadOnlyList<string>? chain = SkillParser.FindChainAt(document, text.Length);

        Assert.NotNull(chain);
        Assert.Equal(new[] { "I0" }, chain!.ToArray());
    }

    [Fact]
    public void FindChainAt_DottedPathReturnsEverySegment()
    {
        const string text = "I0.I1.";
        SkillDocument document = SkillParser.Parse(text);

        IReadOnlyList<string>? chain = SkillParser.FindChainAt(document, text.Length);

        Assert.Equal(new[] { "I0", "I1" }, chain!.ToArray());
    }

    [Fact]
    public void FindChainAt_SlotAccessKeepsTheInstanceSegments()
    {
        // `I0->name` is a slot access; the instance part is what has to be
        // resolved against the netlist.
        const string text = "I0->";
        SkillDocument document = SkillParser.Parse(text);

        IReadOnlyList<string>? chain = SkillParser.FindChainAt(document, text.Length);

        Assert.Equal(new[] { "I0" }, chain!.ToArray());
    }

    [Fact]
    public void FindChainAt_PlainWordIsNotAChain()
    {
        // A bare word is not hierarchical: the caller should offer the names
        // visible here instead, so an empty (not null) result is the signal.
        const string text = "I0";
        SkillDocument document = SkillParser.Parse(text);

        IReadOnlyList<string>? chain = SkillParser.FindChainAt(document, text.Length);

        Assert.NotNull(chain);
        Assert.Empty(chain!);
    }

    [Fact]
    public void FindChainAt_InsideACommentIsNotAChain()
    {
        // The whole point of reading tokens instead of text: `; I0.` must not
        // offer netlist members.
        const string text = "; I0.";
        SkillDocument document = SkillParser.Parse(text);

        IReadOnlyList<string>? chain = SkillParser.FindChainAt(document, text.Length);

        Assert.True(chain == null || chain.Count == 0,
            "a chain inside a comment must not be treated as a hierarchy reference");
    }

    [Fact]
    public void WordPrefixAt_ReturnsTheFragmentBeforeTheCaret()
    {
        const string text = "I0.In";
        SkillDocument document = SkillParser.Parse(text);

        Assert.Equal("In", SkillParser.WordPrefixAt(document, text.Length));
        Assert.Equal("I", SkillParser.WordPrefixAt(document, 1));
        Assert.Equal(string.Empty, SkillParser.WordPrefixAt(document, 0));
    }

    // ---- error tolerance ----------------------------------------------------

    [Fact]
    public void Parse_UnbalancedCloseParenDoesNotThrow()
    {
        SkillDocument document = SkillParser.Parse("(setq a 1)))");

        Assert.Equal("a", document.Root.Bindings.Single().Name);
    }

    [Fact]
    public void Parse_UnclosedOpenParenRunsToEndOfFile()
    {
        // A half-written form is the normal state of the file being edited: the
        // parameter list is complete, the body is not, and there is no closing
        // paren at all. The parameter must still be recorded, because completion
        // inside that body needs it.
        SkillDocument document = SkillParser.Parse("(procedure (p) (setq a 1)");

        SkillScope function = document.Root.Children.Single();
        Assert.Equal(SkillScopeKind.Function, function.Kind);
        Assert.Contains(function.Bindings, b => b.Name == "p");
    }

    [Fact]
    public void Parse_EmptyAndNullInputGiveAnEmptyDocument()
    {
        Assert.Empty(SkillParser.Parse("").Root.Bindings);
        Assert.Empty(SkillParser.Parse(null).Root.Bindings);
        Assert.Empty(SkillParser.Parse("").References);
    }

    [Fact]
    public void Parse_DeeplyNestedFormsDoNotOverflow()
    {
        // `SkipForm` bounds recursion; this checks the guard is reachable.
        string text = "(setq a " + new string('(', 300) + new string(')', 300) + ")";

        SkillDocument document = SkillParser.Parse(text);

        Assert.Equal("a", document.Root.Bindings.Single().Name);
    }

    // ---- references ---------------------------------------------------------

    [Fact]
    public void Parse_RecordsHierarchicalReferences()
    {
        SkillDocument document = SkillParser.Parse("(setq n I0.I1->name)");

        SkillReference reference = document.References.Single(r => r.Segments.Count > 1);

        // The slot name is part of the chain, but only the segments before the
        // `->` are hierarchy steps - that split is what a consumer resolving
        // against the netlist needs.
        Assert.Equal(new[] { "I0", "I1", "name" }, reference.Segments.ToArray());
        Assert.Equal(2, reference.SlotAccessFrom);
        Assert.Equal(new[] { "I0", "I1" }, reference.InstanceSegments.ToArray());
    }

    [Fact]
    public void Parse_DottedReferenceHasNoSlotAccess()
    {
        SkillDocument document = SkillParser.Parse("(setq n I0.I1)");

        SkillReference reference = document.References.Single(r => r.Segments.Count > 1);
        Assert.Equal(-1, reference.SlotAccessFrom);
        Assert.Equal(new[] { "I0", "I1" }, reference.InstanceSegments.ToArray());
    }
}
