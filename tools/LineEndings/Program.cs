using System.Text;

// Rewrites the given files with LF line endings.
//
// Mixed CRLF / LF inside one file makes a text-match edit (replace_in_file) fail
// even though the visible lines look identical: a line that ends with CRLF is a
// different string from the same line ending with LF. This tool normalises a
// file so edits match, and reports what it changed.
//
// Usage: dotnet run --project tools/LineEndings -- <file> [<file> ...]

if (args.Length == 0)
{
    Console.Error.WriteLine("usage: LineEndings <file> [<file> ...]");
    return 2;
}

int changedFiles = 0;
foreach (string path in args)
{
    if (!File.Exists(path))
    {
        Console.Error.WriteLine($"{path}: not found");
        continue;
    }

    string text = File.ReadAllText(path);
    int crlf = CountCrlf(text);
    int loneCr = CountLoneCr(text);
    if (crlf == 0 && loneCr == 0)
    {
        Console.WriteLine($"{path}: already LF");
        continue;
    }

    string normalised = text.Replace("\r\n", "\n").Replace('\r', '\n');
    File.WriteAllText(path, normalised, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    changedFiles++;
    Console.WriteLine($"{path}: CRLF {crlf} -> LF, lone CR {loneCr} -> LF");
}

Console.WriteLine($"normalised {changedFiles} file(s)");
return 0;

static int CountCrlf(string text)
{
    int count = 0;
    for (int i = 0; i + 1 < text.Length; i++)
    {
        if (text[i] == '\r' && text[i + 1] == '\n') count++;
    }
    return count;
}

static int CountLoneCr(string text)
{
    int count = 0;
    for (int i = 0; i < text.Length; i++)
    {
        if (text[i] != '\r') continue;
        if (i + 1 < text.Length && text[i + 1] == '\n') continue;
        count++;
    }
    return count;
}
