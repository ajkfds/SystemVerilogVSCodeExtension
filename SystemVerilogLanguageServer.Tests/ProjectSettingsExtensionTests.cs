using System;
using System.Collections.Generic;
using SystemVerilogCore.Data;
using SystemVerilogCore.Verilog;
using SystemVerilogLanguageServer.Server;
using SystemVerilogLanguageServerWrapper;
using Xunit;

namespace SystemVerilogLanguageServer.Tests
{
    /// <summary>
    /// The per-project settings hook: what a wrapper may add to a project's
    /// parser settings, and what it must not be able to break.
    ///
    /// <para>
    /// <b>The contract in one line.</b> The hook runs once per project, before the
    /// first parse, over an object whose defaults are already in place - so it can
    /// ADD a system task or change an annotation delimiter, and a settings file
    /// that mentions nothing leaves the server byte-identical.
    /// </para>
    /// </summary>
    public class ProjectSettingsExtensionTests
    {
        /// <summary>
        /// The hook sees the standard catalogue, so a host cannot accidentally
        /// ship a server where <c>$display</c> is an unknown system task.
        /// </summary>
        [Fact]
        public void TheHook_SeesTheStandardTables()
        {
            InMemorySystemVerilogCore core = new();
            VerilogProjectSettings? seen = null;
            core.ConfigureProjectSettings = (settings, context) => seen = settings;

            InMemoryProject project = core.GetOrCreateProjectForRoot("/tmp/does-not-matter");
            // `Settings` is an EXPLICIT interface implementation, so reading it
            // through the concrete type binds to the base class's auto-property
            // (which nothing sets). The cast is the contract's own shape.
            _ = ((SystemVerilogCore.Projects.IVerilogProject)project).Settings;

            Assert.NotNull(seen);
            Assert.True(seen!.SystemTaskParsers.ContainsKey("$display"),
                "the hook must run on a fully populated catalogue, not on an empty one");
            Assert.False(string.IsNullOrEmpty(seen.AnnotationKeyValueDelimiter));
        }

        /// <summary>
        /// The context names the project the hook is configuring: the id, the
        /// name a <c>// @project</c> annotation spells, and the roots.
        /// </summary>
        [Fact]
        public void TheHook_GetsTheProjectIdentity()
        {
            InMemorySystemVerilogCore core = new();
            ProjectSettingsContext? seen = null;
            core.ConfigureProjectSettings = (_, context) => seen = context;

            InMemoryProject project = core.GetOrCreateProjectForRoot("/tmp/proj");
            _ = ((SystemVerilogCore.Projects.IVerilogProject)project).Settings;

            Assert.NotNull(seen);
            Assert.Equal(project.Id, seen!.ProjectId);
            Assert.Equal(project.ProjectKey, seen.ProjectName);
        }

        /// <summary>
        /// The hook runs once per project: the settings getter caches, so a second
        /// read must not run it again (a second run would mean two writers to a
        /// table the parser is reading).
        /// </summary>
        [Fact]
        public void TheHook_RunsOncePerProject()
        {
            InMemorySystemVerilogCore core = new();
            int calls = 0;
            core.ConfigureProjectSettings = (_, _) => calls++;

            InMemoryProject project = core.GetOrCreateProjectForRoot("/tmp/once");
            SystemVerilogCore.Projects.IVerilogProject contract = project;
            _ = contract.Settings;
            _ = contract.Settings;
            _ = contract.Settings;

            Assert.Equal(1, calls);
        }

        /// <summary>
        /// No hook means the defaults: the wrapper's "empty settings file behaves
        /// like the bare server" contract, checked on the settings themselves.
        /// </summary>
        [Fact]
        public void WithoutTheHook_EveryDefaultIsKept()
        {
            InMemorySystemVerilogCore core = new();
            InMemoryProject project = core.GetOrCreateProjectForRoot("/tmp/defaults");
            VerilogProjectSettings settings =
                ((SystemVerilogCore.Projects.IVerilogProject)project).Settings!;

            VerilogProjectSettings fresh = new();
            Assert.Equal(fresh.AnnotationKeyValueDelimiter, settings.AnnotationKeyValueDelimiter);
            Assert.Equal(fresh.AnnotationSeparator, settings.AnnotationSeparator);
            Assert.Equal(fresh.SystemTaskParsers.Count, settings.SystemTaskParsers.Count);
        }

        /// <summary>
        /// The wrapper's declarative section adds a system task name and the
        /// annotation delimiters, and does nothing when the section is empty.
        /// </summary>
        [Fact]
        public void TheWrapperSection_AddsTasksAndDelimiters()
        {
            WrapperSettings wrapperSettings = new()
            {
                ProjectSettings = new WrapperProjectSettingsSection
                {
                    Annotation = new WrapperAnnotationSection
                    {
                        KeyValueDelimiter = "=",
                        Separator = ";",
                    },
                    SystemTasks = new List<string> { "$my_task" },
                },
            };

            Action<VerilogProjectSettings, ProjectSettingsContext>? hook =
                WrapperProjectSettingsContribution.Build(wrapperSettings);
            Assert.NotNull(hook);

            VerilogProjectSettings settings = new();
            hook!(settings, new ProjectSettingsContext());

            Assert.Equal("=", settings.AnnotationKeyValueDelimiter);
            Assert.Equal(";", settings.AnnotationSeparator);
            Assert.True(settings.SystemTaskParsers.ContainsKey("$my_task"));
            // A null parser means "known, nothing extra to parse".
            Assert.Null(settings.SystemTaskParsers["$my_task"]);
            // The standard entries are untouched.
            Assert.True(settings.SystemTaskParsers.ContainsKey("$display"));
        }

        /// <summary>
        /// An empty section produces NO hook at all, so the no-settings path stays
        /// literally identical to the bare server.
        /// </summary>
        [Fact]
        public void AnEmptySection_ProducesNoHook()
        {
            Assert.Null(WrapperProjectSettingsContribution.Build(new WrapperSettings()));
            Assert.Null(WrapperProjectSettingsContribution.Build(null));

            WrapperSettings withEmptySection = new()
            {
                ProjectSettings = new WrapperProjectSettingsSection(),
            };
            Assert.Null(WrapperProjectSettingsContribution.Build(withEmptySection));
        }

        /// <summary>
        /// The annotation delimiter is a project setting, so the portgroup parser
        /// has to honour it - not compare against a literal ":".
        /// </summary>
        /// <remarks>
        /// This is a source check on purpose: the behaviour needs a full parse of a
        /// commented port list, which belongs to the parser-backed suite. What is
        /// pinned here is the RULE ("read the setting"), which is one expression.
        /// </remarks>
        [Fact]
        public void TheAnnotationReaders_HonourTheConfiguredDelimiter()
        {
            string? path = FindSource("PortAnnotation.cs");
            if (path == null) return;

            string source = System.IO.File.ReadAllText(path);

            Assert.Contains("projectProperty.AnnotationKeyValueDelimiter", source, StringComparison.Ordinal);
            Assert.DoesNotContain("comment.Text != \":\"", source, StringComparison.Ordinal);
            Assert.DoesNotContain("comment.Text == \":\"", source, StringComparison.Ordinal);
        }

        private static string? FindSource(string fileName)
        {
            System.IO.DirectoryInfo? directory = new(AppContext.BaseDirectory);
            while (directory != null)
            {
                string candidate = System.IO.Path.Combine(
                    directory.FullName, "SystemVerilogCore", "Verilog", "CommentAnnotation", fileName);
                if (System.IO.File.Exists(candidate)) return candidate;
                directory = directory.Parent;
            }
            return null;
        }
    }
}
