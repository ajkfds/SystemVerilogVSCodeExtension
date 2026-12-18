using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using SystemVerilogCore.Ui;
using SystemVerilogLanguageServer.Server;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// The wrapper's own form: the worked example of a host-contributed form, wired
/// through <see cref="LspServerOptions.FormFactory"/>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why this is tested and not just written.</b> The factory is only useful if
/// a host can actually reach it, so the wrapper registers it unconditionally (it
/// is that binary's feature, not an example behind a settings flag). These tests
/// pin the two halves: the factory claims its own name and declines everything
/// else, and the form it builds opens with editable fields.
/// </para>
/// <para>
/// <b>The declining half is the important one.</b> A factory that answered every
/// name would take over <c>autoConnect</c> and every other built-in form, which
/// is exactly what the server-side ordering prevents - but the factory must not
/// rely on that alone.
/// </para>
/// </remarks>
public class WrapperFormContributionTests
{
    private static UiFormRequest Request(string name, string? directory = null)
        => new()
        {
            FormName = name,
            NodeKind = "folder",
            DirectoryPath = directory,
            ProjectRoot = directory,
        };

    /// <summary>
    /// The factory answers its own name with a controller.
    /// </summary>
    [Fact]
    public void TheFactory_BuildsItsOwnForm()
    {
        IUiController? controller = SystemVerilogLanguageServerWrapper
            .WrapperFormContribution.CreateForm(
                Request(SystemVerilogLanguageServerWrapper.WrapperFormContribution.SettingsFormName));

        Assert.NotNull(controller);
        Assert.NotNull(controller!.Build());
    }

    /// <summary>
    /// Every other name is declined, so the server keeps its own forms.
    /// </summary>
    /// <remarks>
    /// Checked against the BUILT-IN names too, not just a made-up one: those are
    /// the names a greedy factory would actually steal.
    /// </remarks>
    [Theory]
    [InlineData("autoConnect")]
    [InlineData("messages")]
    [InlineData("snippetForm")]
    [InlineData("nodeProperty")]
    [InlineData("notTheWrappers")]
    public void TheFactory_DeclinesEveryOtherName(string name)
    {
        Assert.Null(SystemVerilogLanguageServerWrapper.WrapperFormContribution.CreateForm(Request(name)));
    }

    /// <summary>
    /// The form shows where it was opened, and the values are read-only fields so
    /// they can be selected and copied.
    /// </summary>
    /// <remarks>
    /// A <see cref="UiLabel"/> cannot be selected; a resolved path the user needs
    /// to paste somewhere has to be. That is what <c>readOnly</c> is for, as
    /// opposed to <c>enabled: false</c>.
    /// </remarks>
    [Fact]
    public void TheForm_ShowsTheTargetAsCopyableFacts()
    {
        IUiController controller = SystemVerilogLanguageServerWrapper
            .WrapperFormContribution.CreateForm(
                Request(SystemVerilogLanguageServerWrapper.WrapperFormContribution.SettingsFormName,
                    "/work/rtl"))!;

        string json = JsonSerializer.Serialize(controller.Build());

        // the directory reached the form, and it is a read-only field
        Assert.Contains("/work/rtl", json);
        Assert.Contains("\"readOnly\":true", json);
    }

    /// <summary>
    /// The form has both a single-line and a multi-line field, and typing into
    /// one updates what the form holds.
    /// </summary>
    /// <remarks>
    /// This is the whole feature in one test: a contributed form the user can
    /// actually fill in, with the value living on the server side.
    /// </remarks>
    [Fact]
    public void TheForm_HasEditableFields_AndAcceptsTyping()
    {
        IUiController controller = SystemVerilogLanguageServerWrapper
            .WrapperFormContribution.CreateForm(
                Request(SystemVerilogLanguageServerWrapper.WrapperFormContribution.SettingsFormName))!;

        UiStack root = Assert.IsType<UiStack>(controller.Build());
        List<UiInput> inputs = Flatten(root).OfType<UiInput>().ToList();

        // the editable single-line field and the multi-line notes box
        Assert.Contains(inputs, i => i.Id == "commandLine" && !i.MultiLine && !i.IsReadOnly);
        Assert.Contains(inputs, i => i.Id == "notes" && i.MultiLine && !i.IsReadOnly);

        // Typing into it round-trips through Handle, and the answer carries the
        // re-rendered tree - which is how the client sees the new value.
        UiActionResult result = controller.Handle(new UiEvent
        {
            NodeId = "commandLine",
            Kind = "input",
            Value = "xrun -f filelist.f",
        });

        Assert.NotNull(result.Tree);
        Assert.Contains("xrun -f filelist.f", JsonSerializer.Serialize(result.Tree));
    }

    /// <summary>
    /// Apply stays disabled until there is something to apply.
    /// </summary>
    /// <remarks>
    /// The kind of rule that belongs on the SERVER: the host knows what makes its
    /// screen valid, so the button's enabled state is computed there and merely
    /// drawn by the client.
    /// </remarks>
    [Fact]
    public void Apply_IsDisabledUntilSomethingWasTyped()
    {
        IUiController controller = SystemVerilogLanguageServerWrapper
            .WrapperFormContribution.CreateForm(
                Request(SystemVerilogLanguageServerWrapper.WrapperFormContribution.SettingsFormName))!;

        UiButton before = Assert.Single(
            Flatten(Assert.IsType<UiStack>(controller.Build())).OfType<UiButton>(),
            b => b.Id == "apply");
        Assert.False(before.Enabled);

        UiActionResult after = controller.Handle(new UiEvent
        {
            NodeId = "commandLine",
            Kind = "input",
            Value = "xrun",
        });

        UiButton enabled = Assert.Single(
            Flatten(Assert.IsType<UiStack>(after.Tree!)).OfType<UiButton>(),
            b => b.Id == "apply");
        Assert.True(enabled.Enabled);
    }

    /// <summary>Every node in the tree, depth first.</summary>
    private static List<UiNode> Flatten(UiNode node)
    {
        List<UiNode> all = new() { node };
        if (node is UiStack stack)
        {
            foreach (UiNode child in stack.Children) all.AddRange(Flatten(child));
        }
        return all;
    }
}
