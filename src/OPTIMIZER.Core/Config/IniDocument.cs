using System.Text;

namespace OPTIMIZER.Core.Config;

/// <summary>
/// Lossless INI parser and writer engineered specifically for Unreal Engine (<c>GameUserSettings.ini</c>,
/// <c>Engine.ini</c>, <c>Scalability.ini</c>) and generic game configuration files.
/// Preserves exact comments, blank lines, section ordering, duplicate Unreal <c>+</c>/<c>-</c> keys,
/// and original newline style, and writes atomically so files can never be corrupted mid-write.
/// </summary>
public sealed class IniDocument
{
    private enum LineKind { Raw, Section, KeyValue }

    private sealed class IniLine
    {
        public LineKind Kind { get; set; }
        public string RawText { get; set; } = string.Empty;
        public string SectionName { get; set; } = string.Empty;
        public string Key { get; set; } = string.Empty;
        public string Value { get; set; } = string.Empty;
        public string LeadingWhitespace { get; set; } = string.Empty;
        public string KeyValueSeparator { get; set; } = "=";
    }

    private readonly List<IniLine> _lines = new();
    private string _newLine = "\r\n";
    private bool _hadTrailingNewLine = true;

    public static IniDocument Parse(string content)
    {
        var doc = new IniDocument();
        if (string.IsNullOrEmpty(content))
            return doc;

        doc._newLine = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        doc._hadTrailingNewLine = content.EndsWith("\n", StringComparison.Ordinal);

        var normalized = content.Replace("\r\n", "\n");
        var rawLines = normalized.Split('\n');
        int count = doc._hadTrailingNewLine && rawLines.Length > 0 && rawLines[^1] == string.Empty
            ? rawLines.Length - 1
            : rawLines.Length;

        string currentSection = string.Empty;

        for (int i = 0; i < count; i++)
        {
            var raw = rawLines[i];
            var trimmed = raw.Trim();

            if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith(';') || trimmed.StartsWith('#'))
            {
                doc._lines.Add(new IniLine
                {
                    Kind = LineKind.Raw,
                    RawText = raw,
                    SectionName = currentSection
                });
                continue;
            }

            if (trimmed.StartsWith('[') && trimmed.EndsWith(']') && trimmed.Length >= 3)
            {
                currentSection = trimmed[1..^1].Trim();
                doc._lines.Add(new IniLine
                {
                    Kind = LineKind.Section,
                    RawText = raw,
                    SectionName = currentSection
                });
                continue;
            }

            int eq = raw.IndexOf('=');
            if (eq > 0)
            {
                var leftPart = raw[..eq];
                var rightPart = raw[(eq + 1)..];
                int leadLen = 0;
                while (leadLen < leftPart.Length && char.IsWhiteSpace(leftPart[leadLen]))
                    leadLen++;

                var key = leftPart.Trim();
                // Preserve Unreal array directives (+Key, -Key, !Key, .Key) intact as raw keys,
                // while still allowing direct lookup/editing for standard keys.
                var separator = leftPart.EndsWith(' ') && rightPart.StartsWith(' ') ? " = " : "=";
                doc._lines.Add(new IniLine
                {
                    Kind = LineKind.KeyValue,
                    RawText = raw,
                    SectionName = currentSection,
                    LeadingWhitespace = leftPart[..leadLen],
                    Key = key,
                    Value = separator == " = " ? rightPart[1..] : rightPart,
                    KeyValueSeparator = separator
                });
                continue;
            }

            // Unknown/malformed line: preserve verbatim so we NEVER lose user/engine data
            doc._lines.Add(new IniLine
            {
                Kind = LineKind.Raw,
                RawText = raw,
                SectionName = currentSection
            });
        }

        return doc;
    }

    public static IniDocument Load(string filePath)
    {
        if (!File.Exists(filePath))
            return new IniDocument();

        return Parse(File.ReadAllText(filePath, Encoding.UTF8));
    }

    public IReadOnlyList<string> GetSectionNames()
    {
        return _lines
            .Where(l => l.Kind == LineKind.Section)
            .Select(l => l.SectionName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public bool HasSection(string section) =>
        _lines.Any(l => l.Kind == LineKind.Section && string.Equals(l.SectionName, section, StringComparison.OrdinalIgnoreCase));

    public string? GetValue(string section, string key)
    {
        var line = _lines.LastOrDefault(l =>
            l.Kind == LineKind.KeyValue &&
            string.Equals(l.SectionName, section, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(l.Key, key, StringComparison.OrdinalIgnoreCase));

        return line?.Value;
    }

    public IReadOnlyList<string> GetAllValues(string section, string key)
    {
        return _lines
            .Where(l => l.Kind == LineKind.KeyValue &&
                        string.Equals(l.SectionName, section, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(l.Key, key, StringComparison.OrdinalIgnoreCase))
            .Select(l => l.Value)
            .ToList();
    }

    /// <summary>
    /// Sets <paramref name="key"/> in <paramref name="section"/> to <paramref name="value"/>.
    /// Creates the section if missing, updates in-place if present, and returns the previous value (or null if newly added).
    /// </summary>
    public string? SetValue(string section, string key, string value)
    {
        // Update existing key in-place
        for (int i = 0; i < _lines.Count; i++)
        {
            var line = _lines[i];
            if (line.Kind == LineKind.KeyValue &&
                string.Equals(line.SectionName, section, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(line.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                var old = line.Value;
                line.Value = value;
                line.RawText = $"{line.LeadingWhitespace}{line.Key}{line.KeyValueSeparator}{line.Value}";
                return old;
            }
        }

        // Section exists: insert right after the last non-blank line inside this section
        int sectionIdx = _lines.FindIndex(l =>
            l.Kind == LineKind.Section &&
            string.Equals(l.SectionName, section, StringComparison.OrdinalIgnoreCase));

        if (sectionIdx >= 0)
        {
            int insertAt = sectionIdx + 1;
            int lastContentInSection = sectionIdx;
            for (int i = sectionIdx + 1; i < _lines.Count; i++)
            {
                if (_lines[i].Kind == LineKind.Section)
                    break;
                if (!string.IsNullOrWhiteSpace(_lines[i].RawText))
                    lastContentInSection = i;
            }

            insertAt = lastContentInSection + 1;
            _lines.Insert(insertAt, new IniLine
            {
                Kind = LineKind.KeyValue,
                SectionName = section,
                Key = key,
                Value = value,
                RawText = $"{key}={value}"
            });
            return null;
        }

        // Section does not exist: append cleanly with a blank separator line
        if (_lines.Count > 0 && !string.IsNullOrWhiteSpace(_lines[^1].RawText))
        {
            _lines.Add(new IniLine { Kind = LineKind.Raw, RawText = string.Empty });
        }

        _lines.Add(new IniLine
        {
            Kind = LineKind.Section,
            SectionName = section,
            RawText = $"[{section}]"
        });
        _lines.Add(new IniLine
        {
            Kind = LineKind.KeyValue,
            SectionName = section,
            Key = key,
            Value = value,
            RawText = $"{key}={value}"
        });
        return null;
    }

    public bool RemoveKey(string section, string key)
    {
        int removed = _lines.RemoveAll(l =>
            l.Kind == LineKind.KeyValue &&
            string.Equals(l.SectionName, section, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(l.Key, key, StringComparison.OrdinalIgnoreCase));
        return removed > 0;
    }

    public string Serialize()
    {
        var sb = new StringBuilder();
        for (int i = 0; i < _lines.Count; i++)
        {
            sb.Append(_lines[i].RawText);
            if (i < _lines.Count - 1 || _hadTrailingNewLine)
                sb.Append(_newLine);
        }
        return sb.ToString();
    }

    /// <summary>
    /// Atomically writes the serialized INI document via a temporary file + replace
    /// so an unexpected crash or power loss can never corrupt the game's config file.
    /// </summary>
    public void SaveAtomically(string filePath)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        var tempPath = $"{filePath}.optimizer.tmp";
        var content = Serialize();

        // Use UTF-8 without BOM (Unreal Engine expects standard UTF-8/ASCII INI without BOM)
        File.WriteAllText(tempPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        if (File.Exists(filePath))
        {
            File.Replace(tempPath, filePath, destinationBackupFileName: null, ignoreMetadataErrors: true);
        }
        else
        {
            File.Move(tempPath, filePath);
        }
    }
}
