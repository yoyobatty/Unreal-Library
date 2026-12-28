using System;
using System.Collections.Generic;
using System.Linq;

namespace UELib.Core
{
    public partial class UStruct
    {
        public partial class UByteCodeDecompiler
        {
            /// <summary>
            /// A loop that was recognized by its jumps.
            ///
            /// for:   Init; Start: if (!cond) jump End; body; Step; jump Start; End:
            /// while: Start: if (!cond) jump End; body; jump Start; End:
            /// do:    Start: body; Condition: if (!cond) jump Start; End:
            /// </summary>
            private sealed class Loop
            {
                public JumpIfNotToken Condition;
                public Token? Init, Step;

                /// The jump back to the start, null for a 'do' loop.
                public JumpToken? Back;

                public string InitOutput = string.Empty;

                public int Start, End;

                /// The place that a 'continue' jumps to.
                public int Continue;

                public bool IsDoUntil;

                public bool Contains(int position) => position >= Start && position < End;
            }

            /// The index of each token that begins a statement.
            private readonly List<int> _Statements = new();

            private readonly List<Loop> _Loops = new();

            private Loop? FindLoop(Token condition) => _Loops.Find(loop => loop.Condition == condition);

            /// Unreal 2 has a line number in front of almost everything.
            private Token SkipLineNumbers(Token token)
            {
                if (token is not LineNumberToken)
                {
                    return token;
                }

                int index = DeserializedTokens.IndexOf(token);
                while (index + 1 < DeserializedTokens.Count && DeserializedTokens[index] is LineNumberToken) ++index;

                return DeserializedTokens[index];
            }

            /// The position that a jump to this statement has.
            private int GetStatementPosition(Token token)
            {
                int index = DeserializedTokens.IndexOf(token);
                while (index > 0 && DeserializedTokens[index - 1] is LineNumberToken) --index;

                return DeserializedTokens[index].Position;
            }

            /// The next case, or the line number in front of it.
            private ushort GetCaseEnd(CaseToken token)
            {
                var next = DeserializedTokens.Find(t => t.Position == token.CodeOffset && t is not LineNumberToken);
                return next != null ? (ushort)GetStatementPosition(next) : token.CodeOffset;
            }

            private void InitLoops()
            {
                _Loops.Clear();

                var statements = _Statements
                    .Where(i => !(DeserializedTokens[i] is DebugInfoToken))
                    .Select(i => SkipLineNumbers(DeserializedTokens[i]))
                    .ToList();
                var jumps = DeserializedTokens.OfType<JumpToken>().ToList();

                for (var i = 0; i < statements.Count; ++i)
                {
                    if (statements[i] is not JumpIfNotToken condition)
                    {
                        continue;
                    }

                    var loop = condition.CodeOffset < condition.Position
                        ? FindDoUntil(condition, i, statements)
                        : FindForOrWhile(condition, i, statements, jumps);
                    if (loop != null)
                    {
                        _Loops.Add(loop);
                    }
                }

                // The outer loop comes first, so that it also opens first.
                _Loops.Sort((a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : b.End.CompareTo(a.End));

                foreach (var loop in _Loops)
                {
                    // The jump back to the start is part of the loop, so it doesn't need a label.
                    RemoveLabelReference(loop.Start);
                }

                FieldToken.LastField = null;
            }

            private Loop? FindDoUntil(JumpIfNotToken condition, int index, List<Token> statements)
            {
                if (!statements.Take(index).Any(s => GetStatementPosition(s) == condition.CodeOffset))
                {
                    return null;
                }

                return new Loop
                {
                    Condition = condition,
                    Start = condition.CodeOffset,
                    End = condition.Position + condition.Size,
                    Continue = GetStatementPosition(condition),
                    IsDoUntil = true
                };
            }

            private Loop? FindForOrWhile(JumpIfNotToken condition, int index, List<Token> statements, List<JumpToken> jumps)
            {
                int start = GetStatementPosition(condition);
                int endIndex = statements.FindIndex(index, s => s.Position >= condition.CodeOffset);
                if (endIndex == -1) endIndex = statements.Count;

                // The last statement of the loop has to jump back to the condition.
                var back = statements[endIndex - 1];
                if (endIndex - 1 <= index
                    || back.GetType() != typeof(JumpToken)
                    || ((JumpToken)back).CodeOffset != start)
                {
                    return null;
                }

                var loop = new Loop
                {
                    Condition = condition,
                    Start = start,
                    End = condition.CodeOffset,
                    Continue = GetStatementPosition(back),
                    Back = (JumpToken)back
                };

                // Nothing else may jump to the start or the end of the body, or it wouldn't be a 'for'.
                if (index > 0 && endIndex - 2 > index
                    && !jumps.Any(j => j != back && (j.CodeOffset == start || j.CodeOffset == loop.Continue))
                    && !_Labels.Any(l => l.Position == start && !l.Name.StartsWith("J0x", StringComparison.Ordinal))
                    && IsLoopCounter(statements[index - 1], statements[endIndex - 2]))
                {
                    loop.Init = statements[index - 1];
                    loop.Step = statements[endIndex - 2];
                    loop.Continue = GetStatementPosition(loop.Step);
                }

                return loop;
            }

            /// <summary>
            /// Tests for e.g. `i = 0` and `i++`
            /// </summary>
            private bool IsLoopCounter(Token init, Token step)
            {
                if (init is not LetToken)
                {
                    return false;
                }

                string initOutput = DecompileStatement(init);
                int nameEnd = initOutput.IndexOf(" = ", StringComparison.Ordinal);
                if (nameEnd == -1)
                {
                    return false;
                }

                string name = initOutput.Substring(0, nameEnd);
                string stepOutput = DecompileStatement(step);

                return stepOutput == $"++{name}" || stepOutput == $"--{name}"
                    || stepOutput == $"{name}++" || stepOutput == $"{name}--"
                    || stepOutput == $"++ {name}" || stepOutput == $"-- {name}"
                    || new[] { " = ", " += ", " -= ", " *= ", " /= " }
                        .Any(op => stepOutput.StartsWith(name + op, StringComparison.Ordinal));
            }

            /// <summary>
            /// Decompiles a statement out of order, without the semicolon.
            /// </summary>
            private string DecompileStatement(Token token)
            {
                int currentTokenIndex = CurrentTokenIndex;
                bool canAddSemicolon = _CanAddSemicolon;
                try
                {
                    CurrentTokenIndex = DeserializedTokens.IndexOf(token);
                    return token.Decompile();
                }
                finally
                {
                    CurrentTokenIndex = currentTokenIndex;
                    _CanAddSemicolon = canAddSemicolon;
                }
            }

            /// <summary>
            /// Decompiles the start of a 'for' or 'while' loop, or the end of a 'do' loop.
            /// </summary>
            private string DecompileLoop(Loop loop, string condition)
            {
                if (loop.IsDoUntil)
                {
                    _CanAddSemicolon = true;
                    return $"until({condition})";
                }

                string output = loop.Step != null
                    ? $"for({loop.InitOutput}; {condition}; {DecompileStatement(loop.Step)})"
                    : $"while({condition})";

                _CanAddSemicolon = false;
                _Nester.AddNest(NestManager.Nest.NestType.Loop, loop.Start, loop.End, loop.Condition);

                return output;
            }

            /// <summary>
            /// Opens every 'do' loop that begins with this statement.
            /// </summary>
            private string DecompileDo(Token token)
            {
                var output = string.Empty;
                foreach (var loop in _Loops.Where(loop => loop.IsDoUntil && loop.Start == token.Position))
                {
                    output += $"\r\n{UDecompilingState.Tabs}do{UnrealConfig.PrintBeginBracket()}";
                    UDecompilingState.AddTab();

                    _NestChain.Add(new NestManager.NestBegin
                    {
                        Position = loop.Start, Type = NestManager.Nest.NestType.Loop, Creator = loop.Condition
                    });
                    _Nester.AddNestEnd(NestManager.Nest.NestType.Loop, loop.Continue, loop.Condition);
                }

                return output;
            }

            /// <summary>
            /// Turns a jump into 'continue' or 'break' if it does the same thing here.
            /// </summary>
            /// <returns>null if it has to stay a goto.</returns>
            private string? DecompileLoopJump(JumpToken jump, bool isElse)
            {
                var loop = _Loops.LastOrDefault(l => l.Contains(jump.Position));
                if (loop == null)
                {
                    return null;
                }

                // Part of the loop itself
                if (jump == loop.Back)
                {
                    return string.Empty;
                }

                // Both belong to the innermost loop, and a 'break' may also belong to a switch.
                var scope = _NestChain.FindLast(nest =>
                    nest.Type is NestManager.Nest.NestType.Loop or NestManager.Nest.NestType.ForEach
                    || (jump.CodeOffset == loop.End && nest.Type is NestManager.Nest.NestType.Switch
                        or NestManager.Nest.NestType.Case or NestManager.Nest.NestType.Default));
                if (scope?.Creator != loop.Condition)
                {
                    return null;
                }

                if (jump.CodeOffset == loop.End)
                {
                    return "break";
                }

                return jump.CodeOffset == loop.Continue && !isElse
                    ? "continue"
                    : null;
            }

            /// <summary>
            /// Finds the end of the innermost switch that the jump is in, given that no loop sits in between.
            ///
            /// The compiler always writes a 'default' as the last part of a switch,
            /// so the closest jump past it is where every 'break' goes to.
            /// </summary>
            /// <returns>-1 if the jump isn't in a switch, or if nothing breaks out of the switch.</returns>
            private int FindSwitchEnd(JumpToken jump)
            {
                var switches = new Stack<Token>();
                for (int i = 0; i < DeserializedTokens.Count; ++i)
                {
                    var token = DeserializedTokens[i];
                    if (token is SwitchToken)
                    {
                        switches.Push(token);
                        continue;
                    }

                    if (token is not CaseToken { IsDefault: true } defaultToken || switches.Count == 0)
                    {
                        continue;
                    }

                    int begin = switches.Pop().Position;
                    if (begin > jump.Position)
                    {
                        continue;
                    }

                    int end = FindBreakOffset(begin, defaultToken);
                    if (jump.Position >= end)
                    {
                        continue;
                    }

                    // A loop or foreach inside of the switch
                    bool isWithinLoop = _Loops.Any(l => l.Start > begin && l.Contains(jump.Position))
                                        || DeserializedTokens.Any(t => t is IteratorToken or DynamicArrayIteratorToken
                                                                       && t.Position > begin && t.Position < jump.Position
                                                                       && ((JumpToken)t).CodeOffset > jump.Position);
                    return isWithinLoop ? -1 : end;
                }

                return -1;
            }

            /// <returns>-1 if nothing breaks out of the switch.</returns>
            private int FindBreakOffset(int begin, Token defaultToken)
            {
                var jumps = DeserializedTokens
                    .OfType<JumpToken>()
                    .Where(t => t.GetType() == typeof(JumpToken)
                                && t.Position > begin && t.Position < defaultToken.Position
                                && t.CodeOffset > defaultToken.Position)
                    .ToList();
                if (jumps.Count == 0)
                {
                    return -1;
                }

                // A 'goto' can go to a label in the default, but almost every case ends with a 'break'.
                var lastJumps = jumps
                    .Where(t => TokenAt((ushort)(t.Position + t.Size)) is CaseToken && !IsLoopJump(t))
                    .ToList();

                return (lastJumps.Count > 0 ? lastJumps : jumps).Min(t => t.CodeOffset);
            }

            private bool IsLoopJump(JumpToken jump) =>
                TokenAt(jump.CodeOffset) is IteratorNextToken or IteratorPopToken
                || _Loops.Any(l => l.Contains(jump.Position) && (jump.CodeOffset == l.Continue || jump.CodeOffset == l.End));

            /// <summary>
            /// Whether nothing comes between the 'default' and the end of the switch.
            /// </summary>
            private bool IsEmptyDefault(CaseToken defaultToken)
            {
                int end = defaultToken.Position + defaultToken.Size;
                var switches = new Stack<Token>();
                foreach (var token in DeserializedTokens)
                {
                    if (token == defaultToken)
                    {
                        break;
                    }

                    if (token is SwitchToken)
                    {
                        switches.Push(token);
                    }
                    else if (token is CaseToken { IsDefault: true } && switches.Count > 0)
                    {
                        switches.Pop();
                    }
                }

                if (switches.Count == 0)
                {
                    return false;
                }

                int breakOffset = FindBreakOffset(switches.Peek().Position, defaultToken);

                return breakOffset == end
                       // Nothing breaks out of this switch, but there's a 'break' behind it that goes out of the switch around it.
                       || breakOffset == -1
                       && switches.Count > 1
                       && TokenAt((ushort)end) is JumpToken jump && jump.GetType() == typeof(JumpToken)
                       && jump.CodeOffset > jump.Position + jump.Size
                       && TokenAt((ushort)(jump.Position + jump.Size)) is CaseToken;
            }

            private void RemoveLabelReference(int position)
            {
                int i = _TempLabels.FindIndex(p => p.entry.Position == position && IsJumpLabel(p.entry));
                if (i == -1)
                {
                    return;
                }

                var data = _TempLabels[i];
                if (data.refs == 1)
                {
                    _TempLabels.RemoveAt(i);
                }
                else
                {
                    data.refs -= 1;
                    _TempLabels[i] = data;
                }
            }
        }
    }
}
