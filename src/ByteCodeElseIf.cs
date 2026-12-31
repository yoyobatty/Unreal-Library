using System;
using System.Collections.Generic;

namespace UELib.Core
{
    public partial class UStruct
    {
        public partial class UByteCodeDecompiler
        {
            /// <summary>
            /// Converts an 'else' that only contains an 'if' to 'else if'.
            /// The byte-code is identical, but the compiler has a nesting limit.
            /// </summary>
            private static string MergeElseIf(string code)
            {
                if (UnrealConfig.Indention.Length == 0 || code.IndexOf("else", StringComparison.Ordinal) == -1)
                {
                    return code;
                }

                var lines = new List<string>(code.Split(new[] { "\r\n" }, StringSplitOptions.None));

                // Iterate backwards so we handle the innermost chain first.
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
            /// Checks if the lines are a single 'if', including its 'else' blocks.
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
