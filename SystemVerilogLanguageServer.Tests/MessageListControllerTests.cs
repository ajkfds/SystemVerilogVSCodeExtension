using System;
using System.Collections.Generic;
using System.Linq;
using SystemVerilogCore.Ui;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// The Messages pane used to hold its rules in <c>messageView.js</c>: which
/// severity gets which glyph, how entries are ordered, what "current file"
/// means, which severities are counted. Those are domain decisions, so they now
/// live in <see cref="MessageListController"/> and are pinned here.
/// </summary>
public class MessageListControllerTests
{
    private static MessageListController.MessageListEntry Entry(
        string severity, string file = "top.sv", int line = 0, string message = "m")
        => new()
        {
            Uri = "file:///" + file,
            FileName = file,
            Line = line,
            Character = 0,
            Severity = severity,
            Message = message,
        };

    private static List<UiNode> Flatten(UiNode node)
    {
        List<UiNode> all = new() { node };
        if (node is UiStack stack)
        {
            foreach (UiNode child in stack.Children) all.AddRange(Flatten(child));
        }
        return all;
    }

    /// <summary>Errors come first, then warnings, then by file and line.</summary>
    [Fact]
    public void Build_OrdersErrorsFirstThenByFileAndLine()
    {
        List<MessageListController.MessageListEntry> entries = new()
        {
            Entry("hint", "a.sv", 9),
            Entry("warning", "b.sv", 5),
            Entry("error", "b.sv", 7),
            Entry("error", "a.sv", 3),
        };

        MessageListController controller = new(_ => entries);
        List<UiText> texts = Flatten(controller.Build()).OfType<UiText>().ToList();

        // Each row is ONE line ("<mark>[<line>] <message>"), so the order is the
        // order of the row texts.
        List<string> rows = texts
            .Where(t => t.Id != null && t.Id.StartsWith("sev:"))
            .Select(t => t.Text)
            .ToList();

        Assert.Equal(4, rows.Count);
        // active scope: no file name, just the bracketed line number
        Assert.StartsWith("\u25cf[4]", rows[0]);
        Assert.StartsWith("\u25cf[8]", rows[1]);
        Assert.StartsWith("\u25b2[6]", rows[2]);
        Assert.StartsWith("\u25cb[10]", rows[3]);
    }

    /// <summary>
    /// A row is a SINGLE column: <c>mark[line] message</c>, without the
    /// diagnostic code.
    ///
    /// <para>
    /// The pane used to lay the mark, the location and the text out as three
    /// columns, which in the narrow sidebar pushed the message out of view. The
    /// desktop editor's MessageView shows one line per message, so the row is one
    /// text node now - this pins that it stays one (a second child would be the
    /// three-column layout coming back).
    /// </para>
    /// <para>
    /// The diagnostic code (<c>[verilog/floating-input]</c>) is not shown: it is
    /// a rule id for tooling and was the longest part of the line. It still
    /// travels in <c>publishDiagnostics</c>.
    /// </para>
    /// </summary>
    [Fact]
    public void Build_RendersEachMessageAsOneLine()
    {
        List<MessageListController.MessageListEntry> entries = new()
        {
            Entry("error", "top.sv", 11, "undeclared identifier"),
        };

        MessageListController controller = new(_ => entries);
        List<UiNode> nodes = Flatten(controller.Build());

        UiStack row = nodes.OfType<UiStack>().Single(s => s.Id == "msg:0");
        // one column, not a horizontal row of columns
        Assert.False(row.Horizontal);
        UiText text = Assert.Single(row.Children.OfType<UiText>());

        Assert.Equal("\u25cf[12] undeclared identifier", text.Text);
        // no "[code]" suffix
        Assert.DoesNotContain("[", text.Text.Substring(text.Text.IndexOf(']') + 1));
    }

    /// <summary>
    /// A message row must not wrap: the pane scrolls sideways instead.
    ///
    /// <para>
    /// In a narrow Auxiliary Bar a wrapped message split mid-word, so the next
    /// entry's glyph landed inside the previous message and the list stopped
    /// being scannable. The flag is on the text, and it is separate from
    /// <see cref="UiTextKind"/> so the severity colour survives.
    /// </para>
    /// </summary>
    [Fact]
    public void Build_MessageRowsDoNotWrap()
    {
        MessageListController controller = new(_ => new[] { Entry("warning", "top.sv", 17) });

        UiText text = Flatten(controller.Build()).OfType<UiText>().Single(t => t.Id == "sev:0");

        Assert.True(text.NoWrap, "a message row must be a single line");
        // ...and it is still coloured by severity, which is a separate axis.
        Assert.Equal(UiTextKind.Warning, text.Kind);
    }

    /// <summary>
    /// The whole-workspace scope names the file, because the lines come from
    /// several files; the current-file scope does not, because repeating the same
    /// name on every line only costs width.
    /// </summary>
    [Fact]
    public void Build_NamesTheFileOnlyInTheWorkspaceScope()
    {
        List<MessageListController.MessageListEntry> entries = new()
        {
            Entry("error", "a.sv", 3, "boom"),
        };

        MessageListController active = new(_ => entries, "active");
        Assert.Equal("\u25cf[4] boom", RowText(active));

        MessageListController workspace = new(_ => entries, "workspace");
        Assert.Equal("\u25cf[a.sv:4] boom", RowText(workspace));
    }

    private static string RowText(MessageListController controller)
        => Flatten(controller.Build()).OfType<UiText>().Single(t => t.Id == "sev:0").Text;

    /// <summary>
    /// Severity glyphs are the editor's: filled circle / triangle / square /
    /// hollow circle. A wrong glyph makes the pane disagree with the marks.
    /// </summary>
    [Theory]
    [InlineData("error", "\u25cf")]
    [InlineData("warning", "\u25b2")]
    [InlineData("info", "\u25a0")]
    [InlineData("hint", "\u25cb")]
    public void SeverityGlyph_MatchesTheEditor(string severity, string expected)
    {
        Assert.Equal(expected, MessageListController.SeverityGlyph(severity));
    }

    /// <summary>The counts line reflects the entries actually listed.</summary>
    [Fact]
    public void Build_CountsEachSeverity()
    {
        List<MessageListController.MessageListEntry> entries = new()
        {
            Entry("error"), Entry("error"), Entry("warning"), Entry("info"),
        };

        MessageListController controller = new(_ => entries);
        List<UiText> texts = Flatten(controller.Build()).OfType<UiText>().ToList();
        UiText counts = Assert.Single(texts.Where(t => t.Id == "counts"));

        Assert.Contains("2 error(s)", counts.Text);
        Assert.Contains("1 warning(s)", counts.Text);
        Assert.Contains("1 info", counts.Text);
        Assert.Contains("0 hint", counts.Text);
    }

    /// <summary>
    /// The scope switch re-collects through the host: the controller asks for
    /// the new scope instead of filtering a cached list.
    /// </summary>
    [Fact]
    public void ScopeSwitch_AsksTheHostForTheNewScope()
    {
        List<string> requested = new();
        MessageListController controller = new(scope =>
        {
            requested.Add(scope);
            return scope == "workspace"
                ? new[] { Entry("error", "a.sv"), Entry("error", "b.sv") }
                : new[] { Entry("error", "a.sv") };
        });

        controller.Build();
        Assert.Equal(new[] { "active" }, requested);

        controller.Handle(new UiEvent { Kind = "click", NodeId = "scope:workspace" });

        Assert.Equal(new[] { "active", "workspace" }, requested);
        Assert.Equal("workspace", controller.Scope);
    }

    /// <summary>Clicking an entry asks the host to open that position.</summary>
    [Fact]
    public void ClickOnAnEntry_RequestsReveal()
    {
        List<MessageListController.MessageListEntry> entries = new()
        {
            Entry("error", "a.sv", 4),
        };

        MessageListController controller = new(_ => entries);
        controller.Build();

        UiActionResult result = controller.Handle(new UiEvent { Kind = "click", NodeId = "msg:0" });

        HostAction action = Assert.Single(result.HostActions);
        Assert.Equal("reveal", action.Kind);
        Assert.Equal("file:///a.sv", action.Uri);
        Assert.Equal(4, action.Line);
    }

    /// <summary>
    /// An empty scope still renders: the pane explains itself instead of showing
    /// a blank area, and the scope buttons stay usable.
    /// </summary>
    [Fact]
    public void Build_WithoutMessages_ExplainsItself()
    {
        MessageListController controller = new(_ => Array.Empty<MessageListController.MessageListEntry>());

        List<UiNode> nodes = Flatten(controller.Build());
        List<UiText> texts = nodes.OfType<UiText>().ToList();

        Assert.Contains(texts, t => t.Id == "empty");
        // The scope buttons are still there so the user can switch.
        Assert.Equal(2, nodes.OfType<UiButton>().Count(b => b.Id != null && b.Id.StartsWith("scope:")));
    }

    /// <summary>A stray event must not throw or change the scope.</summary>
    [Fact]
    public void UnknownEvents_AreIgnored()
    {
        MessageListController controller = new(_ => new[] { Entry("error") });
        controller.Build();

        controller.Handle(new UiEvent { Kind = "wat" });
        controller.Handle(new UiEvent { Kind = "click", NodeId = "no-such-node" });
        controller.Handle(new UiEvent { Kind = "click", NodeId = "msg:99" });

        Assert.Equal("active", controller.Scope);
    }
}
