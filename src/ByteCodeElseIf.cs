using System;
using System.Collections.Generic;

namespace UELib.Core
{
    public partial class UStruct
    {
        public partial class UByteCodeDecompiler
        {
            /// <summary>
            /// Rewrites an 'else' with nothing but an 'if' in it as 'else if'.
            /// The byte-code is the same for both, but the compiler can't nest long chains.
            /// </summary>
            private static string MergeElseIf(string code)
            {
                if (UnrealConfig.Indention.Length == 0 || code.IndexOf("else", StringComparison.Ordinal) == -1)
                {
                    return code;
                }

                var lines = new List<string>(code.Split(new[] { "\r\n" }, StringSplitOptions.None));

                // Start with the last one, so that the innermost chain is done first.
                for (int i = lines.Count - 1; i >= 0; --i)
                {
                    string indent = GetIndent(lines[i]);
                    string statement = lines[i].Substring(indent.Length);
                    bool isBracketOnNextLine = statement == "else" && i + 1 < lines.Count && lines[i + 1] == indent + "{";
                    if (!isBracketOnNextLine && statement != "else {" && statement != "else{")
                    {
                        continue;
                    }

                    int first = i + (isBracketOnNextLine ? 2 : 1);
                    int last = lines.IndexOf(indent + "}", first);
                    if (last == -1 || !IsSingleIf(lines, first, last, indent + UnrealConfig.Indention))
                    {
                        continue;
                    }

                    lines.RemoveAt(last);
                    for (int j = first; j < last; ++j)
                    {
                        lines[j] = lines[j].Length > 0 ? lines[j].Substring(UnrealConfig.Indention.Length) : lines[j];
                    }

                    lines[first] = $"{indent}else {lines[first].Substring(indent.Length)}";
                    lines.RemoveRange(i, first - i);
                }

                return string.Join("\r\n", lines);
            }

            private static string GetIndent(string line) =>
                line.Substring(0, line.Length - line.TrimStart('\t', ' ').Length);

            /// <summary>
            /// Whether the lines are one 'if', with any 'else' that belongs to it.
            /// </summary>
            private static bool IsSingleIf(List<string> lines, int first, int last, string indent)
            {
                if (first >= last || !lines[first].StartsWith(indent + "if(", StringComparison.Ordinal))
                {
                    return false;
                }

                bool isClosed = false;
                for (int i = first; i < last; ++i)
                {
                    if (lines[i].Length == 0)
                    {
                        continue;
                    }

                    // A label or comment
                    if (!lines[i].StartsWith(indent, StringComparison.Ordinal))
                    {
                        return false;
                    }

                    string statement = lines[i].Substring(indent.Length);
                    if (statement[0] is '\t' or ' ' or '{')
                    {
                        continue;
                    }

                    if (statement == "}")
                    {
                        isClosed = true;
                        continue;
                    }

                    if (i != first && !(isClosed && statement.StartsWith("else", StringComparison.Ordinal)))
                    {
                        return false;
                    }

                    isClosed = false;
                }

                return isClosed;
            }
        }
    }
}
