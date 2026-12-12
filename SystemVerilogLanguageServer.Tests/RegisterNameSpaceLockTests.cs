using System;
using System.Collections.Generic;
using System.Threading;
using SystemVerilogCore.Verilog;
using Xunit;

namespace SystemVerilogLanguageServer.Tests;

/// <summary>
/// <see cref="RegisterNameSpace{T}"/> must never call into a declaring file
/// while holding its own lock.
/// </summary>
public class RegisterNameSpaceLockTests
{
    private sealed class Element
    {
        public string Name { get; init; } = "";
    }

    /// <summary>
    /// A file that registers a declaration back into the name space when its
    /// parse result is read.
    /// </summary>
    private sealed class ReentrantFile : IVerilogNameSpaceFile
    {
        private readonly RegisterNameSpace<Element> _nameSpace;
        private readonly string _declares;
        private int _parses;

        public ReentrantFile(RegisterNameSpace<Element> nameSpace, string id, string declares)
        {
            _nameSpace = nameSpace;
            _declares = declares;
            Id = id;
        }

        public int ParseCount => _parses;

        public object? FindRootNamedElement(string name)
        {
            Interlocked.Increment(ref _parses);
            _nameSpace.Register(_declares, new Element { Name = _declares }, this);
            return name == _declares ? new Element { Name = _declares } : null;
        }

        public string Id { get; }
        public string ProjectName => "p";
        public string FileRelativePath => Id;
        public SystemVerilogCore.Parsing.IParsedDocument? ParsedResult => null;
    }

    [Fact]
    public void Get_ThatParsesTheFile_DoesNotReenterTheLock()
    {
        RegisterNameSpace<Element> nameSpace = new();
        ReentrantFile file = new(nameSpace, "a.sv", "leaf");
        nameSpace.Register("leaf", new Element { Name = "leaf" }, file);

        Element? found = nameSpace.Get("leaf");

        Assert.NotNull(found);
        Assert.Equal("leaf", found!.Name);
        Assert.Equal(1, file.ParseCount);
    }

    [Fact]
    public void GetNameList_ThatParsesFiles_DoesNotReenterTheLock()
    {
        RegisterNameSpace<Element> nameSpace = new();
        ReentrantFile file = new(nameSpace, "a.sv", "leaf");
        nameSpace.Register("leaf", new Element { Name = "leaf" }, file);

        List<string> names = nameSpace.GetNameList(e => e.Name == "leaf");

        Assert.Contains("leaf", names);
    }

    [Fact]
    public void Get_ConcurrentWithRegistration_DoesNotDeadlock()
    {
        RegisterNameSpace<Element> nameSpace = new();
        ReentrantFile file = new(nameSpace, "a.sv", "leaf");
        nameSpace.Register("leaf", new Element { Name = "leaf" }, file);

        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(10));
        List<Thread> threads = new();
        for (int i = 0; i < 4; i++)
        {
            Thread reader = new(() =>
            {
                while (!cts.IsCancellationRequested) nameSpace.Get("leaf");
            });
            reader.IsBackground = true;
            threads.Add(reader);
            reader.Start();
        }

        Thread writer = new(() =>
        {
            while (!cts.IsCancellationRequested)
            {
                nameSpace.Register("leaf", new Element { Name = "leaf" }, file);
            }
        });
        writer.IsBackground = true;
        threads.Add(writer);
        writer.Start();

        Thread.Sleep(300);
        cts.Cancel();
        foreach (Thread t in threads) Assert.True(t.Join(TimeSpan.FromSeconds(10)));
    }
}
