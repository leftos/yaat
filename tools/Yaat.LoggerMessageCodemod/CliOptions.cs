using System.Text;
using System.Text.RegularExpressions;

namespace Yaat.LoggerMessageCodemod;

/// <summary>Command line: --project &lt;csproj&gt; --include &lt;repo-relative glob&gt;... [--dry-run].</summary>
internal sealed class CliOptions(string projectPath, IReadOnlyList<Regex> includes, bool dryRun)
{
    public const string Usage = "usage: Yaat.LoggerMessageCodemod --project <csproj> --include <repo-relative glob>... [--dry-run]";

    public string ProjectPath { get; } = projectPath;

    public IReadOnlyList<Regex> Includes { get; } = includes;

    public bool DryRun { get; } = dryRun;

    public static CliOptions? Parse(string[] args)
    {
        var parsed = new ParsedArgs();
        for (int i = 0; i < args.Length; i++)
        {
            if (!parsed.Read(args, ref i))
            {
                return null;
            }
        }

        return parsed.Build();
    }

    /// <summary>The options read so far.</summary>
    private sealed class ParsedArgs
    {
        private readonly List<Regex> _includes = [];
        private string? _project;
        private bool _dryRun;

        /// <summary>Reads the option at <paramref name="i"/> and its value, if it takes one; false for anything unknown.</summary>
        public bool Read(string[] args, ref int i)
        {
            if (args[i] == "--dry-run")
            {
                _dryRun = true;
                return true;
            }

            if (i + 1 >= args.Length)
            {
                return false;
            }

            string option = args[i];
            string value = args[++i];
            switch (option)
            {
                case "--project":
                    _project = value;
                    return true;
                case "--include":
                    _includes.Add(GlobToRegex(value));
                    return true;
                default:
                    return false;
            }
        }

        public CliOptions? Build() => (_project is null) || (_includes.Count == 0) ? null : new CliOptions(_project, _includes, _dryRun);
    }

    /// <summary>True when the path (relative to the working directory, '/' separators) matches an include.</summary>
    public bool IsIncluded(string relativePath) => Includes.Any(r => r.IsMatch(relativePath));

    /// <summary>'**' matches any run of characters, '*' any run without '/', '?' one character other than '/'.</summary>
    private static Regex GlobToRegex(string glob)
    {
        var sb = new StringBuilder("^");
        string g = glob.Replace('\\', '/');
        for (int i = 0; i < g.Length; i++)
        {
            if (g[i] == '*' && (i + 1 < g.Length) && g[i + 1] == '*')
            {
                sb.Append(".*");
                i++;
            }
            else
            {
                sb.Append(
                    g[i] switch
                    {
                        '*' => "[^/]*",
                        '?' => "[^/]",
                        _ => Regex.Escape(g[i].ToString()),
                    }
                );
            }
        }

        return new Regex(sb.Append('$').ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
}
