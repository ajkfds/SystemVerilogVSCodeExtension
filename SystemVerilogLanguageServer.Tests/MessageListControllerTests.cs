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
        string severity, string file = "top.sv", int line = 0, string message = "m", string? code = null)
        => new()
        {
            Uri = "file:///" + file,
            FileName = file,
            Line = line,
            Character = 0,
            Severity = severity,
            Message = message,
            Code = code,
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

        // The locations, in the order they appear in the tree.
        List<string> locations = texts
            .Where(t => t.Id != null && t.Id.StartsWith("loc:"))
            .Select(t => t.Text)
            .ToList();

        Assert.Equal(new[] { "a.sv:4", "b.sv:8", "b.sv:6", "a.sv:10" }, locations);
    }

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
