// The check of the code blocks of the documentation. The target Verify-Doc-Snippets of build.cake calls
// VerifyDocSnippets. "Code blocks of the documentation" in CONTRIBUTING.md tells how to add a stub, what a key
// is, and what to do when a key moves.
//
// The check reads each C# and F# block of docs/docs/*.md and of docs/index.md. It puts each block, with the stub
// of its key, into a file of its own, and writes the list of those files for the two projects beside this file.
// Then it builds the two projects, compares the diagnostics of each key with the manifest, and runs the blocks
// that the manifest gives an output for.
//
// A key is the page, the anchor of the nearest heading, and the position of the block among the blocks of its
// language in that section, for example collections/views/2. A block before the first heading has no anchor in
// its key, for example index/1. The headings of the language tabs are not headings for a key.

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

// One fenced block of C# or F# on a page. FirstLine is the line number of the first line of code, from 1.
sealed record DocSnippetBlock(string Language, string Key, string Page, int FirstLine, IReadOnlyList<string> Lines);

// The manifest entry of a key. Each member is empty or false when the entry does not set it.
sealed record DocSnippetEntry(
    string Skip,
    bool NoStubs,
    IReadOnlyList<string> Diagnostics,
    IReadOnlyList<string> Expect,
    IReadOnlyList<string> After,
    string ClassName,
    bool Members,
    string Wrap);

// Lines of code from one file, the page or the stub. FirstLine is the line number of the first line, from 1.
sealed record DocSnippetSource(string Path, int FirstLine, IReadOnlyList<string> Lines);

// A part of a block or a stub that goes to one place of the generated file. Kind is Using, Type, Member, or
// Statement for C#, and Open, Type, or Body for F#.
sealed record DocSnippetChunk(string Kind, DocSnippetSource Source);

// A diagnostic of the compiler or of an analyzer, as the build writes it. Key is empty when the diagnostic is
// not in a snippet.
sealed record DocSnippetDiagnostic(string Key, string Severity, string Id, string Where, string Message);

// What one language of the check uses: the folder of its stubs and its project, and the file extension.
sealed record DocSnippetLanguage(string Name, string Title, string Extension, DirectoryPath Folder, FilePath Project);

// Reads C# one line at a time and keeps the depth of the brackets, of each kind together. It skips comments,
// strings, and character literals. It does not read the holes of an interpolated string as code.
sealed class DocSnippetCSharpLexer
{
    private bool inBlockComment;
    private bool inVerbatimString;
    private bool inRawString;

    public int Depth { get; private set; }

    public char Last { get; private set; }

    public bool InToken => this.inBlockComment || this.inVerbatimString || this.inRawString;

    // Reads one line. Returns true when the line has code that is not a comment.
    public bool Read(string line)
    {
        var significant = false;

        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            var next = i + 1 < line.Length ? line[i + 1] : '\0';

            if (this.inBlockComment)
            {
                if (c == '*' && next == '/')
                {
                    this.inBlockComment = false;
                    i++;
                }

                continue;
            }

            if (this.inRawString)
            {
                if (string.CompareOrdinal(line, i, "\"\"\"", 0, 3) == 0)
                {
                    this.inRawString = false;
                    this.Last = '"';
                    i += 2;
                }

                continue;
            }

            if (this.inVerbatimString)
            {
                if (c == '"')
                {
                    if (next == '"')
                    {
                        i++;
                    }
                    else
                    {
                        this.inVerbatimString = false;
                        this.Last = '"';
                    }
                }

                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                continue;
            }

            if (c == '/' && next == '/')
            {
                break;
            }

            if (c == '/' && next == '*')
            {
                this.inBlockComment = true;
                i++;
                continue;
            }

            significant = true;

            if (string.CompareOrdinal(line, i, "\"\"\"", 0, 3) == 0)
            {
                this.inRawString = true;
                i += 2;
                continue;
            }

            if ((c == '@' && next == '"') || (c == '@' && next == '$') || (c == '$' && next == '@'))
            {
                this.inVerbatimString = true;
                i = line.IndexOf('"', i);
                continue;
            }

            if (c == '"')
            {
                var end = i + 1;

                while (end < line.Length && line[end] != '"')
                {
                    end += line[end] == '\\' ? 2 : 1;
                }

                i = end;
                this.Last = '"';
                continue;
            }

            if (c == '\'')
            {
                var end = i + 1;

                while (end < line.Length && line[end] != '\'')
                {
                    end += line[end] == '\\' ? 2 : 1;
                }

                i = end;
                this.Last = '\'';
                continue;
            }

            if (c == '(' || c == '[' || c == '{')
            {
                this.Depth++;
            }
            else if (c == ')' || c == ']' || c == '}')
            {
                this.Depth--;
            }

            this.Last = c;
        }

        return significant;
    }
}

// The slug of a heading, as the anchor of the heading on the site: lower case, a hyphen for each space, and no
// other character that is not a letter, a digit, a hyphen, or an underscore.
string DocSnippetSlug(string heading)
{
    var builder = new StringBuilder();

    foreach (var c in heading.Trim().ToLowerInvariant())
    {
        if (char.IsLetterOrDigit(c) || c == '-' || c == '_')
        {
            builder.Append(c);
        }
        else if (c == ' ')
        {
            builder.Append('-');
        }
    }

    return builder.ToString();
}

// The language of the info string of a fence, or null for a language that the check does not compile.
string DocSnippetLanguageOf(string info)
{
    switch (info.ToLowerInvariant())
    {
        case "csharp":
        case "cs":
        case "c#":
            return "csharp";
        case "fsharp":
        case "fs":
        case "f#":
            return "fsharp";
        default:
            return null;
    }
}

// The C# and F# blocks of one page, in the order of the page.
List<DocSnippetBlock> ReadDocSnippetPage(string path, string pageName)
{
    var lines = System.IO.File.ReadAllLines(path);
    var blocks = new List<DocSnippetBlock>();
    var slugs = new Dictionary<string, int>(StringComparer.Ordinal);
    var positions = new Dictionary<string, int>(StringComparer.Ordinal);
    // A fence can have any indent, thus a block in a list item is also a block.
    var fence = new Regex(@"^(?<indent> *)(?<marker>`{3,}|~{3,})\s*(?<info>[^\s`{]*)");
    var heading = new Regex(@"^ {0,3}#{1,6}\s+(?<text>.*?)\s*#*\s*$");
    var tab = new Regex(@"^\[[^\]]*\]\(#tab/[^)]*\)$");
    string section = null;
    var index = 0;

    // The front matter of DocFX.
    if (lines.Length > 0 && lines[0].Trim() == "---")
    {
        index = 1;

        while (index < lines.Length && lines[index].Trim() != "---")
        {
            index++;
        }

        index++;
    }

    for (; index < lines.Length; index++)
    {
        var open = fence.Match(lines[index]);

        if (open.Success)
        {
            var marker = open.Groups["marker"].Value;
            var indent = open.Groups["indent"].Value.Length;
            var language = DocSnippetLanguageOf(open.Groups["info"].Value);
            var firstLine = index + 2;
            var body = new List<string>();
            var close = new Regex("^ *" + Regex.Escape(marker.Substring(0, 1)) + "{" + marker.Length + ",}\\s*$");

            for (index++; index < lines.Length && !close.IsMatch(lines[index]); index++)
            {
                var line = lines[index];
                var strip = 0;

                while (strip < indent && strip < line.Length && line[strip] == ' ')
                {
                    strip++;
                }

                body.Add(line.Substring(strip));
            }

            if (language != null)
            {
                var place = section == null ? pageName : pageName + "/" + section;
                var counter = language + " " + place;
                positions.TryGetValue(counter, out var position);
                positions[counter] = ++position;
                blocks.Add(new DocSnippetBlock(language, place + "/" + position, path, firstLine, body));
            }

            continue;
        }

        var title = heading.Match(lines[index]);

        if (title.Success && !tab.IsMatch(title.Groups["text"].Value))
        {
            var slug = DocSnippetSlug(title.Groups["text"].Value);
            slugs.TryGetValue(slug, out var seen);
            slugs[slug] = seen + 1;
            section = seen == 0 ? slug : slug + "-" + seen;
        }
    }

    return blocks;
}

// Each C# and F# block of the pages that the site publishes: docs/docs/*.md, then docs/index.md.
List<DocSnippetBlock> ReadDocSnippetBlocks(DirectoryPath root)
{
    var pages = System.IO.Directory
        .GetFiles(root.Combine("docs/docs").FullPath, "*.md")
        .OrderBy(page => page, StringComparer.Ordinal)
        .ToList();

    pages.Add(root.CombineWithFilePath("docs/index.md").FullPath);

    return pages
        .SelectMany(page => ReadDocSnippetPage(
            System.IO.Path.GetFullPath(page),
            System.IO.Path.GetFileNameWithoutExtension(page)))
        .ToList();
}

// The strings of a JSON array, or an empty list when the member is not there.
IReadOnlyList<string> DocSnippetStrings(JsonElement entry, string name, string key)
{
    if (!entry.TryGetProperty(name, out var value))
    {
        return Array.Empty<string>();
    }

    if (value.ValueKind != JsonValueKind.Array || value.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String))
    {
        throw new Exception($"The manifest entry {key} has a \"{name}\" that is not an array of strings.");
    }

    return value.EnumerateArray().Select(item => item.GetString()).ToList();
}

string DocSnippetString(JsonElement entry, string name, string key)
{
    if (!entry.TryGetProperty(name, out var value))
    {
        return string.Empty;
    }

    if (value.ValueKind != JsonValueKind.String || value.GetString().Trim().Length == 0)
    {
        throw new Exception($"The manifest entry {key} has a \"{name}\" that is not a string with text.");
    }

    return value.GetString();
}

// The entries of the manifest, by language and then by key.
Dictionary<string, Dictionary<string, DocSnippetEntry>> ReadDocSnippetManifest(FilePath path)
{
    var known = new[] { "skip", "stubs", "diagnostics", "expect", "after", "class", "members", "wrap" };
    var options = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    var manifest = new Dictionary<string, Dictionary<string, DocSnippetEntry>>(StringComparer.Ordinal);

    using var document = JsonDocument.Parse(System.IO.File.ReadAllText(path.FullPath), options);

    foreach (var language in document.RootElement.EnumerateObject())
    {
        if (language.Name != "csharp" && language.Name != "fsharp")
        {
            throw new Exception($"The manifest has the language \"{language.Name}\". Use csharp or fsharp.");
        }

        var entries = new Dictionary<string, DocSnippetEntry>(StringComparer.Ordinal);

        foreach (var item in language.Value.EnumerateObject())
        {
            var key = language.Name + " " + item.Name;
            var entry = item.Value;

            foreach (var member in entry.EnumerateObject().Where(member => !known.Contains(member.Name)))
            {
                throw new Exception($"The manifest entry {key} has \"{member.Name}\", which the check does not know.");
            }

            var stubs = DocSnippetString(entry, "stubs", key);

            if (stubs.Length > 0 && stubs != "none")
            {
                throw new Exception($"The manifest entry {key} has \"stubs\": \"{stubs}\". The only value is \"none\".");
            }

            var wrap = DocSnippetString(entry, "wrap", key);

            if (wrap.Length > 0 && (language.Name != "fsharp" || (wrap != "task" && wrap != "module")))
            {
                throw new Exception($"The manifest entry {key} has \"wrap\": \"{wrap}\". F# takes \"task\" or \"module\".");
            }

            var members = entry.TryGetProperty("members", out var membersValue) && membersValue.ValueKind == JsonValueKind.True;

            entries.Add(
                item.Name,
                new DocSnippetEntry(
                    Skip: DocSnippetString(entry, "skip", key),
                    NoStubs: stubs == "none",
                    Diagnostics: DocSnippetStrings(entry, "diagnostics", key),
                    Expect: DocSnippetStrings(entry, "expect", key),
                    After: DocSnippetStrings(entry, "after", key),
                    ClassName: DocSnippetString(entry, "class", key),
                    Members: members,
                    Wrap: wrap));
        }

        manifest.Add(language.Name, entries);
    }

    return manifest;
}

// The stub files of one language, by key. The key is the path under the folder of the language, without the
// extension. The project and its bin and obj folders are not stubs.
Dictionary<string, string> ReadDocSnippetStubs(DocSnippetLanguage language)
{
    var folder = language.Folder.FullPath;
    var stubs = new Dictionary<string, string>(StringComparer.Ordinal);

    foreach (var file in System.IO.Directory.GetFiles(folder, "*" + language.Extension, System.IO.SearchOption.AllDirectories))
    {
        var relative = System.IO.Path.GetRelativePath(folder, file).Replace('\\', '/');

        if (relative.StartsWith("obj/", StringComparison.Ordinal) || relative.StartsWith("bin/", StringComparison.Ordinal))
        {
            continue;
        }

        stubs.Add(relative.Substring(0, relative.Length - language.Extension.Length), System.IO.Path.GetFullPath(file));
    }

    return stubs;
}

// The name of the namespace or the module of a key. A slash becomes two underscores and a hyphen one, thus two
// keys cannot get the same name.
string DocSnippetIdentifier(string key) =>
    "Snippet_" + Regex.Replace(key.Replace("/", "__").Replace("-", "_"), @"[^A-Za-z0-9_]", "_");

// Joins each part to the part before it when the two are of one kind and follow each other in the file. Thus, the
// generated file has fewer line directives.
List<DocSnippetChunk> JoinDocSnippetChunks(List<DocSnippetChunk> chunks)
{
    var joined = new List<DocSnippetChunk>();

    foreach (var chunk in chunks)
    {
        var last = joined.Count > 0 ? joined[joined.Count - 1] : null;

        if (last != null && last.Kind == chunk.Kind &&
            last.Source.FirstLine + last.Source.Lines.Count == chunk.Source.FirstLine)
        {
            var lines = last.Source.Lines.Concat(chunk.Source.Lines).ToList();
            joined[joined.Count - 1] = last with { Source = last.Source with { Lines = lines } };
        }
        else
        {
            joined.Add(chunk);
        }
    }

    return joined;
}

// Splits C# into its parts. A part starts on a line at bracket depth 0 after a line that ends a statement or a
// declaration. Comments, blank lines, and attributes go with the part after them.
List<DocSnippetChunk> SplitDocSnippetCSharp(DocSnippetSource source, bool members)
{
    var chunks = new List<DocSnippetChunk>();
    var lexer = new DocSnippetCSharpLexer();
    var usingDirective = new Regex(@"^using\s+(static\s+)?[\w.]+\s*;|^using\s+\w+\s*=");
    var typeDeclaration = new Regex(
        @"^((public|private|protected|internal|static|sealed|abstract|partial|readonly|file|ref|unsafe|new)\s+)*" +
        @"(class|struct|interface|enum|record|delegate)\b");
    var memberDeclaration = new Regex(@"^(public|private|protected|internal)\b");
    var complete = true;
    var start = 0;
    string kind = null;

    void Flush(int end)
    {
        if (kind != null && end > start)
        {
            var lines = source.Lines.Skip(start).Take(end - start).ToList();
            chunks.Add(new DocSnippetChunk(kind, new DocSnippetSource(source.Path, source.FirstLine + start, lines)));
        }

        start = end;
    }

    // The first line of the comments and attributes before the next part, or -1.
    var leading = -1;

    for (var index = 0; index < source.Lines.Count; index++)
    {
        var line = source.Lines[index];
        var trimmed = line.TrimStart();

        if (lexer.Depth == 0 && !lexer.InToken && complete)
        {
            if (trimmed.Length == 0 || trimmed.StartsWith("//", StringComparison.Ordinal) ||
                trimmed.StartsWith("/*", StringComparison.Ordinal) || trimmed.StartsWith("[", StringComparison.Ordinal))
            {
                if (leading < 0 && trimmed.Length > 0)
                {
                    leading = index;
                }

                lexer.Read(line);
                continue;
            }

            var first = leading < 0 ? index : leading;
            leading = -1;
            Flush(first);

            if (trimmed.StartsWith("#", StringComparison.Ordinal))
            {
                // A directive, such as #pragma, goes with the statements.
                kind = "Statement";
                Flush(index + 1);
                continue;
            }

            kind = usingDirective.IsMatch(trimmed) ? "Using"
                : typeDeclaration.IsMatch(trimmed) ? "Type"
                : members || memberDeclaration.IsMatch(trimmed) ? "Member"
                : "Statement";
        }

        leading = -1;

        if (kind == null)
        {
            kind = members ? "Member" : "Statement";
        }

        if (lexer.Read(line))
        {
            complete = lexer.Depth == 0 && (lexer.Last == ';' || lexer.Last == '}');
        }
    }

    Flush(source.Lines.Count);

    return JoinDocSnippetChunks(chunks);
}

// Splits F# into its parts. A part starts on a line at column 0 that does not continue the part before it.
// Comments at column 0 go with the part after them.
List<DocSnippetChunk> SplitDocSnippetFSharp(DocSnippetSource source)
{
    var chunks = new List<DocSnippetChunk>();
    var continuation = new Regex(@"^(\||\)|\]|\}|>|and\b|with\b|elif\b|else\b|then\b|end\b|::)");
    var start = 0;
    string kind = null;
    var leading = -1;

    void Flush(int end)
    {
        if (kind != null && end > start)
        {
            var lines = source.Lines.Skip(start).Take(end - start).ToList();
            chunks.Add(new DocSnippetChunk(kind, new DocSnippetSource(source.Path, source.FirstLine + start, lines)));
        }

        start = end;
    }

    for (var index = 0; index < source.Lines.Count; index++)
    {
        var line = source.Lines[index];

        if (line.Length == 0 || char.IsWhiteSpace(line[0]) || continuation.IsMatch(line))
        {
            if (line.Trim().Length > 0)
            {
                leading = -1;
            }

            continue;
        }

        if (line.StartsWith("//", StringComparison.Ordinal) || line.StartsWith("(*", StringComparison.Ordinal))
        {
            if (leading < 0)
            {
                leading = index;
            }

            continue;
        }

        Flush(leading < 0 ? index : leading);
        leading = -1;

        kind = line.StartsWith("open ", StringComparison.Ordinal) ? "Open"
            : Regex.IsMatch(line, @"^(type|exception|module|namespace)\b|^\[<|^#") ? "Type"
            : "Body";
    }

    if (kind == null)
    {
        kind = "Body";
    }

    Flush(source.Lines.Count);

    return JoinDocSnippetChunks(chunks);
}

// A file that the check writes. It keeps the line number of the next line, for the line directives that point
// back at the file itself.
sealed class DocSnippetWriter
{
    private readonly StringBuilder text = new StringBuilder();

    public DocSnippetWriter(string path)
    {
        this.Path = path;
    }

    public string Path { get; }

    public int NextLine { get; private set; } = 1;

    public void Line(string line)
    {
        this.text.Append(line).Append('\n');
        this.NextLine++;
    }

    public override string ToString() => this.text.ToString();
}

string DocSnippetLinePath(string path) => path.Replace('\\', '/');

// Writes a part of C# with a #line directive, thus the compiler gives the line of the page or of the stub.
void WriteDocSnippetCSharpChunk(DocSnippetWriter writer, DocSnippetChunk chunk)
{
    writer.Line($"#line {chunk.Source.FirstLine} \"{DocSnippetLinePath(chunk.Source.Path)}\"");

    foreach (var line in chunk.Source.Lines)
    {
        writer.Line(line);
    }

    writer.Line("#line default");
}

// The namespace of a key in C#. It is in the namespace of its page, thus the types of the page stub are in scope,
// also for a using alias.
string DocSnippetCSharpNamespace(string key) => DocSnippetPageIdentifier(key.Split('/')[0]) + "." + DocSnippetIdentifier(key);

// The C# file of one block: a namespace for the key, the stubs and the block in it, and the statements in the
// method Run of the class Snippet, or of the class that the manifest names.
string GenerateDocSnippetCSharp(
    DocSnippetBlock block,
    DocSnippetEntry entry,
    string stub,
    bool hasPageStub,
    string path)
{
    var identifier = DocSnippetIdentifier(block.Key);
    var className = entry.ClassName.Length > 0 ? entry.ClassName : "Snippet";
    var chunks = new List<DocSnippetChunk>();

    if (stub != null)
    {
        var stubLines = System.IO.File.ReadAllLines(stub);
        chunks.AddRange(SplitDocSnippetCSharp(new DocSnippetSource(stub, 1, stubLines), members: false));
    }

    chunks.AddRange(SplitDocSnippetCSharp(new DocSnippetSource(block.Page, block.FirstLine, block.Lines), entry.Members));

    var statements = chunks.Where(chunk => chunk.Kind == "Statement").ToList();
    var isAsync = statements.Any(chunk => chunk.Source.Lines.Any(line => Regex.IsMatch(line, @"\bawait\b")))
        || entry.After.Any(line => Regex.IsMatch(line, @"\bawait\b"));
    var writer = new DocSnippetWriter(path);

    writer.Line($"// The block {block.Key} of {System.IO.Path.GetFileName(block.Page)}, which Verify-Doc-Snippets wrote.");
    writer.Line($"namespace {DocSnippetCSharpNamespace(block.Key)}");
    writer.Line("{");
    writer.Line($"    using static global::{DocSnippetCSharpNamespace(block.Key)}.{className};");

    if (hasPageStub)
    {
        writer.Line($"    using static global::{DocSnippetPageIdentifier(block.Key.Split('/')[0])}.Page;");
    }

    foreach (var chunk in chunks.Where(chunk => chunk.Kind == "Using"))
    {
        WriteDocSnippetCSharpChunk(writer, chunk);
    }

    foreach (var chunk in chunks.Where(chunk => chunk.Kind == "Type"))
    {
        WriteDocSnippetCSharpChunk(writer, chunk);
    }

    writer.Line($"    internal partial class {className}");
    writer.Line("    {");

    foreach (var chunk in chunks.Where(chunk => chunk.Kind == "Member"))
    {
        WriteDocSnippetCSharpChunk(writer, chunk);
    }

    writer.Line(isAsync ? "        public async System.Threading.Tasks.Task Run()" : "        public void Run()");
    writer.Line("        {");

    foreach (var chunk in statements)
    {
        WriteDocSnippetCSharpChunk(writer, chunk);
    }

    foreach (var line in entry.After)
    {
        writer.Line("            " + line);
    }

    writer.Line("        }");
    writer.Line("    }");
    writer.Line("}");

    return writer.ToString();
}

// Writes a part of F# with a line directive, indented by indent. F# has no "#line default", thus the line after
// the part points back at the generated file.
void WriteDocSnippetFSharpChunk(DocSnippetWriter writer, DocSnippetChunk chunk, string indent)
{
    writer.Line($"# {chunk.Source.FirstLine} \"{DocSnippetLinePath(chunk.Source.Path)}\"");

    foreach (var line in chunk.Source.Lines)
    {
        writer.Line(line.Length == 0 ? line : indent + line);
    }

    writer.Line($"# {writer.NextLine + 1} \"{DocSnippetLinePath(writer.Path)}\"");
}

// The F# file of one block: a module for the key, the stubs and the opens and types of the block at its top, and
// the rest of the block in the function run. With "wrap": "task", run is a task expression. With "wrap":
// "module", the whole block stays at the top of the module, and the module has no run.
string GenerateDocSnippetFSharp(DocSnippetBlock block, DocSnippetEntry entry, string stub, string page, string path)
{
    var stubChunks = stub == null
        ? new List<DocSnippetChunk>()
        : SplitDocSnippetFSharp(new DocSnippetSource(stub, 1, System.IO.File.ReadAllLines(stub)));
    var blockChunks = SplitDocSnippetFSharp(new DocSnippetSource(block.Page, block.FirstLine, block.Lines));
    var writer = new DocSnippetWriter(path);

    writer.Line($"// The block {block.Key} of {System.IO.Path.GetFileName(block.Page)}, which Verify-Doc-Snippets wrote.");
    writer.Line($"module {DocSnippetIdentifier(block.Key)}");
    writer.Line(string.Empty);

    if (page != null)
    {
        writer.Line($"open {page}");
    }

    foreach (var chunk in stubChunks.Concat(blockChunks).Where(chunk => chunk.Kind == "Open"))
    {
        WriteDocSnippetFSharpChunk(writer, chunk, string.Empty);
    }

    foreach (var chunk in stubChunks.Where(chunk => chunk.Kind != "Open"))
    {
        WriteDocSnippetFSharpChunk(writer, chunk, string.Empty);
    }

    if (entry.Wrap == "module")
    {
        foreach (var chunk in blockChunks.Where(chunk => chunk.Kind != "Open"))
        {
            WriteDocSnippetFSharpChunk(writer, chunk, string.Empty);
        }

        return writer.ToString();
    }

    foreach (var chunk in blockChunks.Where(chunk => chunk.Kind == "Type"))
    {
        WriteDocSnippetFSharpChunk(writer, chunk, string.Empty);
    }

    var isTask = entry.Wrap == "task";
    var indent = isTask ? "        " : "    ";

    writer.Line("let run () =");

    if (isTask)
    {
        writer.Line("    task {");
    }

    foreach (var chunk in blockChunks.Where(chunk => chunk.Kind == "Body"))
    {
        WriteDocSnippetFSharpChunk(writer, chunk, indent);
    }

    foreach (var line in entry.After)
    {
        writer.Line(indent + line);
    }

    writer.Line(isTask ? indent + "return ()" : indent + "()");

    if (isTask)
    {
        writer.Line("    }");
    }

    return writer.ToString();
}

// The name of the namespace or the module of the stubs of a page.
string DocSnippetPageIdentifier(string page) => "SnippetPage_" + Regex.Replace(page.Replace("-", "_"), @"[^A-Za-z0-9_]", "_");

// The C# file of the stubs of a page: its types in a namespace for the page, and its members in the static class
// Page. The namespace of each block of the page is in the namespace of the page, and has a using static directive
// for Page. A page stub has no statements.
string GenerateDocSnippetCSharpPage(string page, string stub, string path, List<string> problems)
{
    var chunks = SplitDocSnippetCSharp(new DocSnippetSource(stub, 1, System.IO.File.ReadAllLines(stub)), members: false);
    var writer = new DocSnippetWriter(path);

    if (chunks.Any(chunk => chunk.Kind == "Statement"))
    {
        problems.Add($"{page}/_page: a page stub has types and members only. Put a statement into the stub of its key.");
    }

    writer.Line($"// The stubs of the page {page}, which Verify-Doc-Snippets wrote.");
    writer.Line($"namespace {DocSnippetPageIdentifier(page)}");
    writer.Line("{");

    foreach (var chunk in chunks.Where(chunk => chunk.Kind == "Using"))
    {
        WriteDocSnippetCSharpChunk(writer, chunk);
    }

    foreach (var chunk in chunks.Where(chunk => chunk.Kind == "Type"))
    {
        WriteDocSnippetCSharpChunk(writer, chunk);
    }

    writer.Line("    internal static partial class Page");
    writer.Line("    {");

    foreach (var chunk in chunks.Where(chunk => chunk.Kind == "Member"))
    {
        WriteDocSnippetCSharpChunk(writer, chunk);
    }

    writer.Line("    }");
    writer.Line("}");

    return writer.ToString();
}

// The F# file of the stubs of a page: a module for the page, which each block of the page opens.
string GenerateDocSnippetFSharpPage(string page, string stub, string path)
{
    var chunks = SplitDocSnippetFSharp(new DocSnippetSource(stub, 1, System.IO.File.ReadAllLines(stub)));
    var writer = new DocSnippetWriter(path);

    writer.Line($"// The stubs of the page {page}, which Verify-Doc-Snippets wrote.");
    writer.Line($"module {DocSnippetPageIdentifier(page)}");
    writer.Line(string.Empty);

    foreach (var chunk in chunks.Where(chunk => chunk.Kind == "Open").Concat(chunks.Where(chunk => chunk.Kind != "Open")))
    {
        WriteDocSnippetFSharpChunk(writer, chunk, string.Empty);
    }

    return writer.ToString();
}

// The entry point of the C# project. It runs the block of the key that it gets as its argument.
string GenerateDocSnippetCSharpProgram(IEnumerable<(DocSnippetBlock Block, DocSnippetEntry Entry)> runs)
{
    var writer = new DocSnippetWriter("Program.cs");

    writer.Line("// The entry point, which Verify-Doc-Snippets wrote. It runs the block of the key in its argument.");
    writer.Line("namespace DocSnippets");
    writer.Line("{");
    writer.Line("    internal static class Program");
    writer.Line("    {");
    writer.Line("        private static void Execute(System.Action run) => run();");
    writer.Line(string.Empty);
    writer.Line("        private static void Execute(System.Func<System.Threading.Tasks.Task> run) => run().GetAwaiter().GetResult();");
    writer.Line(string.Empty);
    writer.Line("        private static int Main(string[] args)");
    writer.Line("        {");
    writer.Line("            switch (args.Length == 1 ? args[0] : string.Empty)");
    writer.Line("            {");

    foreach (var (block, entry) in runs)
    {
        var className = entry.ClassName.Length > 0 ? entry.ClassName : "Snippet";

        // Execute takes Run as an Action or as a Func of Task, thus the same line runs a Run that awaits.
        writer.Line($"                case \"{block.Key}\":");
        writer.Line($"                    Execute(new global::{DocSnippetCSharpNamespace(block.Key)}.{className}().Run);");
        writer.Line("                    return 0;");
    }

    writer.Line("                default:");
    writer.Line("                    System.Console.Error.WriteLine(\"No block to run has that key.\");");
    writer.Line("                    return 2;");
    writer.Line("            }");
    writer.Line("        }");
    writer.Line("    }");
    writer.Line("}");

    return writer.ToString();
}

// The entry point of the F# project. It runs the block of the key that it gets as its argument.
string GenerateDocSnippetFSharpProgram(IEnumerable<(DocSnippetBlock Block, DocSnippetEntry Entry)> runs)
{
    var writer = new DocSnippetWriter("Program.fs");

    writer.Line("// The entry point, which Verify-Doc-Snippets wrote. It runs the block of the key in its argument.");
    writer.Line("module DocSnippets.Program");
    writer.Line(string.Empty);
    writer.Line("[<EntryPoint>]");
    writer.Line("let main args =");
    writer.Line("    match args with");

    foreach (var (block, entry) in runs)
    {
        writer.Line($"    | [| \"{block.Key}\" |] ->");
        writer.Line(entry.Wrap == "task"
            ? $"        ({DocSnippetIdentifier(block.Key)}.run ()).Wait()"
            : $"        {DocSnippetIdentifier(block.Key)}.run ()");
        writer.Line("        0");
    }

    writer.Line("    | _ ->");
    writer.Line("        eprintfn \"No block to run has that key.\"");
    writer.Line("        2");

    return writer.ToString();
}

// The MSBuild file that names each generated file for the project, in the order that F# needs.
string GenerateDocSnippetItems(IEnumerable<string> files)
{
    var builder = new StringBuilder();

    builder.Append("<Project>\n");
    builder.Append("    <!-- Verify-Doc-Snippets wrote this file. It names each file that the check generated. -->\n");
    builder.Append("    <ItemGroup>\n");

    foreach (var file in files)
    {
        builder.Append($"        <Compile Include=\"{System.Security.SecurityElement.Escape(file)}\"/>\n");
    }

    builder.Append("    </ItemGroup>\n");
    builder.Append("</Project>\n");

    return builder.ToString();
}

// The diagnostics in the output of a build, each one time. A diagnostic in a page goes to the key of the block
// that holds its line, a diagnostic in a stub to the key of the stub, and a diagnostic in a generated file to the
// key of that file. Each other diagnostic has no key.
List<DocSnippetDiagnostic> ReadDocSnippetDiagnostics(
    IEnumerable<string> output,
    IReadOnlyList<DocSnippetBlock> blocks,
    IReadOnlyDictionary<string, string> keysOfFiles,
    DirectoryPath root)
{
    var located = new Regex(
        @"^\s*(?<file>[^(]*?)\((?<line>\d+),(?<column>\d+)(,\d+,\d+)?\)\s*:\s*(?<severity>warning|error)\s+" +
        @"(?<id>[A-Za-z]+\d+)\s*:\s*(?<message>.*?)(\s+\[[^\]]*\])?\s*$");
    var unlocated = new Regex(
        @"^\s*(?<file>.*?)\s*:\s*(?<severity>warning|error)\s+(?<id>[A-Za-z]+\d+)\s*:\s*(?<message>.*?)(\s+\[[^\]]*\])?\s*$");
    var seen = new HashSet<string>(StringComparer.Ordinal);
    var diagnostics = new List<DocSnippetDiagnostic>();
    var rootPath = root.FullPath;

    string Relative(string file)
    {
        var full = System.IO.Path.GetFullPath(file);
        return System.IO.Path.GetRelativePath(rootPath, full).Replace('\\', '/');
    }

    foreach (var text in output)
    {
        var match = located.Match(text);

        if (match.Success)
        {
            var file = System.IO.Path.GetFullPath(match.Groups["file"].Value.Trim());
            var line = int.Parse(match.Groups["line"].Value, CultureInfo.InvariantCulture);
            var key = blocks
                .Where(block => string.Equals(block.Page, file, StringComparison.Ordinal) &&
                    line >= block.FirstLine && line < block.FirstLine + Math.Max(block.Lines.Count, 1))
                .Select(block => block.Key)
                .FirstOrDefault();

            if (key == null)
            {
                keysOfFiles.TryGetValue(file, out key);
            }

            var where = $"{Relative(file)}:{line}:{match.Groups["column"].Value}";
            var diagnostic = new DocSnippetDiagnostic(
                key ?? string.Empty,
                match.Groups["severity"].Value,
                match.Groups["id"].Value,
                where,
                match.Groups["message"].Value);

            if (seen.Add(diagnostic.ToString()))
            {
                diagnostics.Add(diagnostic);
            }

            continue;
        }

        match = unlocated.Match(text);

        if (match.Success)
        {
            var diagnostic = new DocSnippetDiagnostic(
                string.Empty,
                match.Groups["severity"].Value,
                match.Groups["id"].Value,
                match.Groups["file"].Value,
                match.Groups["message"].Value);

            if (seen.Add(diagnostic.ToString()))
            {
                diagnostics.Add(diagnostic);
            }
        }
    }

    return diagnostics;
}

// The check of one language. It returns the problems that it found, each with its key, and writes what it did.
List<string> VerifyDocSnippetLanguage(
    DocSnippetLanguage language,
    IReadOnlyList<DocSnippetBlock> allBlocks,
    IReadOnlyDictionary<string, DocSnippetEntry> entries,
    DirectoryPath root,
    string configuration)
{
    var problems = new List<string>();
    var blocks = allBlocks.Where(block => block.Language == language.Name).ToList();
    var stubs = ReadDocSnippetStubs(language);
    var keys = new HashSet<string>(blocks.Select(block => block.Key), StringComparer.Ordinal);
    var none = new DocSnippetEntry(string.Empty, false, Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), string.Empty, false, string.Empty);

    foreach (var key in entries.Keys.Where(key => !keys.Contains(key)))
    {
        problems.Add($"{key}: the manifest has an entry for this key, but no {language.Title} block has it. Move the entry to the new key of its block, or remove it.");
    }

    var pages = new HashSet<string>(blocks.Select(block => block.Key.Split('/')[0]), StringComparer.Ordinal);

    foreach (var key in stubs.Keys.Where(key => !keys.Contains(key) && !(key.EndsWith("/_page", StringComparison.Ordinal) && pages.Contains(key.Split('/')[0]))))
    {
        problems.Add($"{key}: the stub {System.IO.Path.GetRelativePath(root.FullPath, stubs[key])} has no {language.Title} block with this key. Move it to the new key of its block, or remove it.");
    }

    var generatedFolder = language.Folder.Combine("obj/snippets");
    var generatedRoot = generatedFolder.FullPath;
    var compiled = new List<DocSnippetBlock>();
    var files = new List<string>();
    var keysOfFiles = new Dictionary<string, string>(StringComparer.Ordinal);
    var skipped = 0;

    EnsureDirectoryExists(generatedFolder);
    CleanDirectory(generatedFolder);

    string currentPage = null;
    string pageIdentifier = null;

    foreach (var block in blocks)
    {
        var pageName = block.Key.Split('/')[0];

        // The stubs of a page come before the first block of the page, thus F# reads them first.
        if (pageName != currentPage)
        {
            currentPage = pageName;
            pageIdentifier = null;

            if (stubs.TryGetValue(pageName + "/_page", out var pageStub))
            {
                var pageRelative = pageName + "/_page" + language.Extension;
                var pagePath = System.IO.Path.GetFullPath(System.IO.Path.Combine(generatedRoot, pageRelative));
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(pagePath));

                var pageText = language.Name == "csharp"
                    ? GenerateDocSnippetCSharpPage(pageName, pageStub, pagePath, problems)
                    : GenerateDocSnippetFSharpPage(pageName, pageStub, pagePath);

                System.IO.File.WriteAllText(pagePath, pageText, new UTF8Encoding(false));
                files.Add("obj/snippets/" + pageRelative);
                keysOfFiles.Add(pagePath, pageName + "/_page");
                keysOfFiles.Add(pageStub, pageName + "/_page");
                pageIdentifier = DocSnippetPageIdentifier(pageName);
            }
        }

        var hasEntry = entries.TryGetValue(block.Key, out var entry);
        entry = entry ?? none;
        var hasStub = stubs.TryGetValue(block.Key, out var stub);

        if (entry.Skip.Length > 0)
        {
            if (hasStub)
            {
                problems.Add($"{block.Key}: the manifest skips this block, but it has a stub. Remove the stub or the skip.");
            }

            if (entry.Expect.Count > 0 || entry.Diagnostics.Count > 0)
            {
                problems.Add($"{block.Key}: the manifest skips this block, but gives it an output or diagnostics.");
            }

            skipped++;
            continue;
        }

        if (!hasStub && !hasEntry)
        {
            problems.Add(
                $"{block.Key}: this {language.Title} block ({System.IO.Path.GetRelativePath(root.FullPath, block.Page)}:{block.FirstLine}) " +
                $"has no stub and no manifest entry. Add {System.IO.Path.GetRelativePath(root.FullPath, language.Folder.FullPath)}/{block.Key}{language.Extension}, " +
                "or an entry in docs/snippets/manifest.json.");
            continue;
        }

        if (hasStub && entry.NoStubs)
        {
            problems.Add($"{block.Key}: the manifest says that this block needs no stub, but it has one.");
        }

        var relative = block.Key + language.Extension;
        var path = System.IO.Path.GetFullPath(System.IO.Path.Combine(generatedRoot, relative));
        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));

        var text = language.Name == "csharp"
            ? GenerateDocSnippetCSharp(block, entry, hasStub ? stub : null, pageIdentifier != null, path)
            : GenerateDocSnippetFSharp(block, entry, hasStub ? stub : null, pageIdentifier, path);

        System.IO.File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        files.Add("obj/snippets/" + relative);
        keysOfFiles.Add(path, block.Key);
        compiled.Add(block);

        if (hasStub)
        {
            keysOfFiles.Add(stub, block.Key);
        }
    }

    var runs = compiled
        .Where(block => entries.TryGetValue(block.Key, out var entry) && entry.Expect.Count > 0)
        .Select(block => (Block: block, Entry: entries[block.Key]))
        .ToList();

    var program = language.Name == "csharp" ? GenerateDocSnippetCSharpProgram(runs) : GenerateDocSnippetFSharpProgram(runs);
    var programName = "Program" + language.Extension;
    System.IO.File.WriteAllText(System.IO.Path.Combine(generatedRoot, programName), program, new UTF8Encoding(false));
    files.Add("obj/snippets/" + programName);

    System.IO.File.WriteAllText(
        System.IO.Path.Combine(generatedRoot, "Snippets.props"),
        GenerateDocSnippetItems(files),
        new UTF8Encoding(false));

    Information(
        "{0}: {1} blocks, {2} compiled, {3} skipped, {4} to run.",
        language.Title,
        blocks.Count,
        compiled.Count,
        skipped,
        runs.Count);

    foreach (var block in blocks.Where(block => entries.TryGetValue(block.Key, out var entry) && entry.Skip.Length > 0))
    {
        Information("  skipped {0}: {1}", block.Key, entries[block.Key].Skip);
    }

    // -tl:off and -clp:NoSummary give each diagnostic on a line of its own, and each one time, in the form that
    // ReadDocSnippetDiagnostics reads. The check writes each file again in each run, thus the compiler runs and
    // gives the diagnostics again, also when nothing changed. -m:1 builds one project at a time. The project
    // references few projects, and one node keeps the memory of a small runner low.
    var buildArguments = new ProcessArgumentBuilder()
        .Append("build")
        .AppendQuoted(language.Project.FullPath)
        .Append("--configuration").Append(configuration)
        .Append("--nologo")
        .Append("-tl:off")
        .Append("-clp:NoSummary")
        .Append("-m:1");

    var buildExit = StartProcess(
        "dotnet",
        new ProcessSettings { Arguments = buildArguments, RedirectStandardOutput = true },
        out IEnumerable<string> buildOutput);

    var buildLines = buildOutput.ToList();
    var diagnostics = ReadDocSnippetDiagnostics(buildLines, compiled, keysOfFiles, root);

    // A page stub has no manifest entry, thus each diagnostic in it is a problem.
    foreach (var diagnostic in diagnostics.Where(diagnostic =>
                 diagnostic.Key.Length == 0 || diagnostic.Key.EndsWith("/_page", StringComparison.Ordinal)))
    {
        var key = diagnostic.Key.Length == 0 ? "(no key)" : diagnostic.Key;
        problems.Add($"{key}: {diagnostic.Severity} {diagnostic.Id} at {diagnostic.Where}: {diagnostic.Message}");
    }

    var hasErrors = diagnostics.Any(diagnostic => diagnostic.Severity == "error");

    foreach (var block in compiled)
    {
        entries.TryGetValue(block.Key, out var entry);
        entry = entry ?? none;

        var found = diagnostics.Where(diagnostic => diagnostic.Key == block.Key).ToList();
        var actual = found.Select(diagnostic => diagnostic.Id).OrderBy(id => id, StringComparer.Ordinal).ToList();
        var expected = entry.Diagnostics.OrderBy(id => id, StringComparer.Ordinal).ToList();

        if (actual.SequenceEqual(expected, StringComparer.Ordinal))
        {
            continue;
        }

        var missing = expected.ToList();

        foreach (var id in actual)
        {
            missing.Remove(id);
        }

        foreach (var diagnostic in found)
        {
            if (!expected.Remove(diagnostic.Id))
            {
                problems.Add($"{block.Key}: {diagnostic.Severity} {diagnostic.Id} at {diagnostic.Where}: {diagnostic.Message}");
            }
        }

        // The compiler does not run the analyzers when the project has an error. Thus, an id that did not come
        // is a problem only when the build has no error.
        foreach (var id in missing.Where(_ => !hasErrors))
        {
            problems.Add($"{block.Key}: the manifest expects {id}, and the build did not give it.");
        }
    }

    if (buildExit != 0)
    {
        if (!hasErrors)
        {
            foreach (var line in buildLines)
            {
                Information("  {0}", line);
            }

            problems.Add($"(no key): the build of {language.Project.GetFilename()} failed with exit code {buildExit}, and gave no error that the check reads. Its output is above.");
        }

        problems.Add(
            $"(no key): the {language.Title} project did not build, thus no block of it ran, and the check did not " +
            "look for the expected ids that did not come.");
        return problems;
    }

    var output = language.Project.GetDirectory()
        .Combine($"bin/{configuration}/net10.0")
        .CombineWithFilePath(language.Project.GetFilenameWithoutExtension() + ".dll");

    foreach (var (block, entry) in runs)
    {
        var runExit = StartProcess(
            "dotnet",
            new ProcessSettings
            {
                Arguments = new ProcessArgumentBuilder().AppendQuoted(output.FullPath).AppendQuoted(block.Key),
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                Timeout = 60000,
            },
            out IEnumerable<string> standardOutput,
            out IEnumerable<string> standardError);

        var lines = standardOutput.ToList();

        if (runExit != 0)
        {
            problems.Add($"{block.Key}: the block ended with exit code {runExit}. It wrote: {string.Join(" | ", lines.Concat(standardError))}");
            continue;
        }

        if (!lines.SequenceEqual(entry.Expect, StringComparer.Ordinal))
        {
            problems.Add($"{block.Key}: the block wrote [{string.Join(", ", lines)}], and the manifest expects [{string.Join(", ", entry.Expect)}].");
            continue;
        }

        Information("  ran {0}: {1}", block.Key, string.Join(", ", lines));
    }

    return problems;
}

// The whole check. It throws when it finds a problem, after it writes each problem with its key.
void VerifyDocSnippets(DirectoryPath root, string configuration)
{
    var folder = root.Combine("docs/snippets");
    var blocks = ReadDocSnippetBlocks(root);
    var manifest = ReadDocSnippetManifest(folder.CombineWithFilePath("manifest.json"));
    var duplicates = blocks
        .GroupBy(block => block.Language + " " + DocSnippetIdentifier(block.Key), StringComparer.Ordinal)
        .Where(group => group.Count() > 1)
        .Select(group => group.Key)
        .ToList();

    if (duplicates.Count > 0)
    {
        throw new Exception($"Two keys give the same name in the generated code: {string.Join(", ", duplicates)}.");
    }

    var languages = new[]
    {
        new DocSnippetLanguage("csharp", "C#", ".cs", folder.Combine("csharp"), folder.CombineWithFilePath("csharp/SodaFlow.DocSnippets.csproj")),
        new DocSnippetLanguage("fsharp", "F#", ".fs", folder.Combine("fsharp"), folder.CombineWithFilePath("fsharp/SodaFlow.FSharp.DocSnippets.fsproj")),
    };

    var problems = new List<string>();

    foreach (var language in languages)
    {
        manifest.TryGetValue(language.Name, out var entries);
        var found = VerifyDocSnippetLanguage(
            language,
            blocks,
            entries ?? new Dictionary<string, DocSnippetEntry>(StringComparer.Ordinal),
            root,
            configuration);
        problems.AddRange(found.Select(problem => language.Title + " " + problem));
    }

    foreach (var problem in problems)
    {
        Error("  {0}", problem);
    }

    if (problems.Count > 0)
    {
        throw new Exception(
            $"The code blocks of the documentation have {problems.Count} problem(s), listed above with the key of each. " +
            "\"Code blocks of the documentation\" in CONTRIBUTING.md tells how to fix them.");
    }

    Information("Each code block of the documentation compiled, and each one with an output wrote it.");
}
