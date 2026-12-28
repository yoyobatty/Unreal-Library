using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using UELib.Branch;
using UELib.Flags;
using UELib.ObjectModel.Annotations;
using UELib.Tokens;

namespace UELib.Core
{
    public partial class UStruct
    {
        public partial class UByteCodeDecompiler
        {
            [ExprToken(ExprToken.EndFunctionParms)]
            public class EndFunctionParmsToken : Token
            {
            }

            public abstract class FunctionToken : Token
            {
                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                protected UName DeserializeFunctionName(IUnrealStream stream)
                {
                    return ReadName(stream);
                }

                protected virtual void DeserializeCall(IUnrealStream stream)
                {
                    DeserializeParms();
                    Decompiler.DeserializeDebugToken();
                }

                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                private void DeserializeParms()
                {
#pragma warning disable 642
                    while (!(DeserializeNext() is EndFunctionParmsToken)) ;
#pragma warning restore 642
                }

                private byte GetInfixOperPrecedence(Token t)
                {
                    switch (t)
                    {
                        // The right side of && and ||
                        case SkipToken when t.Children.Count > 0:
                            return GetInfixOperPrecedence(t.Children[0]);

                        // Won't be written
                        case PrimitiveCastToken cast when t.Children.Count > 0 && Decompiler.IsImplicitCast(cast):
                            return GetInfixOperPrecedence(t.Children[0]);

                        case NativeFunctionToken token when token.NativeItem.Type == FunctionType.Operator:
                            return token.NativeItem.OperPrecedence;

                        case FinalFunctionToken { LinkedFunction: var function } when function.IsOperator()
                                                                                      && !function.IsPre()
                                                                                      && !function.IsPost():
                            return function.OperPrecedence;

                        default:
                            return 0;
                    }
                }

                private string PrecedenceToken(Token t, byte parentPrecedence, bool isRightOperand = false)
                {
                    byte childPrecedence = GetInfixOperPrecedence(t);
                    if (childPrecedence == 0)
                        return t.Decompile();

                    // Operators go from left to right, e.g. A - (B - C)
                    return childPrecedence > parentPrecedence || (isRightOperand && childPrecedence == parentPrecedence)
                           || Decompiler._ParenthesizedTokens.Contains(t)
                        ? $"({t.Decompile()})"
                        : t.Decompile();
                }

                private bool UnaryOperandNeedsParentheses(Token t)
                {
                    return t switch
                    {
                        NativeFunctionToken { NativeItem.Type: FunctionType.Operator or FunctionType.Function } => true,
                        FinalFunctionToken { LinkedFunction: var function } when function.IsOperator() => true,
                        PrimitiveCastToken cast when t.Children.Count > 0 && Decompiler.IsImplicitCast(cast) => UnaryOperandNeedsParentheses(t.Children[0]),
                        _ => GetInfixOperPrecedence(t) > 0
                    };
                }

                protected string DecompileUnaryOperand(Token t)
                {
                    return UnaryOperandNeedsParentheses(t)
                        ? $"({t.Decompile()})"
                        : PrecedenceToken(t, 0);
                }

                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                private bool NeedsSpace(string operatorName)
                {
                    return char.IsUpper(operatorName[0])
                           || char.IsLower(operatorName[0]);
                }

                protected string DecompilePreOperator(string operatorName)
                {
                    var operandToken = NextToken();
                    string operand = DecompileUnaryOperand(operandToken);
                    AssertSkipCurrentToken<EndFunctionParmsToken>();

                    // Only space out if we have a non-symbol operator name.
                    // Also for '- 1', because the compiler turns '-1' into a single number.
                    return NeedsSpace(operatorName) || (operatorName == "-" && operand.Length > 0 && char.IsDigit(operand[0]))
                        ? $"{operatorName} {operand}"
                        : $"{operatorName}{operand}";
                }

                protected string DecompileOperator(string operatorName, byte operPrecedence = byte.MaxValue)
                {
                    var output =
                        $"{PrecedenceToken(NextToken(), Decompiler.GetLowestPrecedence(operatorName, operPrecedence))} {operatorName} {PrecedenceToken(NextToken(), operPrecedence, true)}";
                    AssertSkipCurrentToken<EndFunctionParmsToken>();
                    return output;
                }

                protected string DecompilePostOperator(string operatorName)
                {
                    var operandToken = NextToken();
                    string operand = DecompileUnaryOperand(operandToken);
                    AssertSkipCurrentToken<EndFunctionParmsToken>();

                    // Only space out if we have a non-symbol operator name.
                    return NeedsSpace(operatorName)
                        ? $"{operand} {operatorName}"
                        : $"{operand}{operatorName}";
                }

                protected string DecompileCall(string functionName)
                {
                    if (Decompiler._IsWithinClassContext)
                    {
                        functionName = $"static.{functionName}";

                        // Set false elsewhere as well but to be sure we set it to false here to avoid getting static calls inside the params.
                        // e.g.
                        // A1233343.DrawText(Class'BTClient_Interaction'.static.A1233332(static.Max(0, A1233328 - A1233322[A1233222].StartTime)), true);
                        Decompiler._IsWithinClassContext = false;
                    }

                    string arguments = DecompileParms();
                    var output = $"{functionName}({arguments})";
                    return output;
                }

                protected string DecompileParms()
                {
                    var tokens = new List<Tuple<Token, string>>();
                    {
                    next:
                        var t = NextToken();
                        // A mark that Unreal 227 puts in front of some string arguments, it's not in the source.
                        if (t is NativeFunctionToken { NativeItem: { Function: null, ByteToken: 209 } } && Package.IsUnreal227)
                        {
                            t.Decompile();
                            goto next;
                        }

                        tokens.Add(Tuple.Create(t, Decompiler.FormatEnumCast(t, t.Decompile())));
                        if (!(t is EndFunctionParmsToken))
                            goto next;
                    }

                    var output = new StringBuilder();
                    for (var i = 0; i < tokens.Count; ++i)
                    {
                        var t = tokens[i].Item1; // Token
                        string v = tokens[i].Item2; // Value

                        switch (t)
                        {
                            // Skipped optional parameters
                            case EmptyParmToken _:
                                // The first one has no ',' in front of it, e.g. SetLightProperties(, NewColor)
                                if (i > 0 || Package.Version < (uint)PackageObjectLegacyVersion.UE3)
                                {
                                    output.Append(v);
                                }

                                break;

                            // End ")"
                            case EndFunctionParmsToken _:
                                // The older compilers only write a skipped parameter if there is a ',' for it.
                                if (Package.ImportLinker == null || Package.Version >= (uint)PackageObjectLegacyVersion.UE3)
                                {
                                    output = new StringBuilder(output.ToString().TrimEnd(','));
                                }
                                else if (i > 0 && tokens[i - 1].Item1 is NothingToken or EmptyParmToken)
                                {
                                    output.Append(',');
                                }

                                break;

                            // Any passed values
                            default:
                                {
                                    if (i != tokens.Count - 1 && i > 0) // Skipped optional parameters
                                    {
                                        output.Append(v == string.Empty ? "," : ", ");
                                    }

                                    output.Append(v);
                                    break;
                                }
                        }
                    }

                    return output.ToString();
                }
            }

            [ExprToken(ExprToken.FinalFunction)]
            public class FinalFunctionToken : FunctionToken
            {
                public UFunction Function;

                /// An operator from another package is only known as one if that package is open too.
                public UFunction LinkedFunction => Function.Linked() ?? Function;

                public override void Deserialize(IUnrealStream stream)
                {
                    Function = stream.ReadObject<UFunction>();
                    Decompiler.AlignObjectSize();

                    DeserializeCall(stream);
                }

                public override string Decompile()
                {
                    var output = string.Empty;
                    // Support for non native operators.
                    if (LinkedFunction.IsPost())
                    {
                        output = DecompilePostOperator(LinkedFunction.FriendlyName);
                    }
                    else if (LinkedFunction.IsPre())
                    {
                        output = DecompilePreOperator(LinkedFunction.FriendlyName);
                    }
                    else if (LinkedFunction.IsOperator())
                    {
                        output = DecompileOperator(LinkedFunction.FriendlyName, LinkedFunction.OperPrecedence);
                    }
                    else
                    {
                        // Calling Super??.
                        bool isOtherObject = Parent is ContextToken && Parent.Children.IndexOf(this) == 1;
                        // The compiler only skips the lookup by name for a final function, or if it was told to with 'super'
                        bool isSuper = Package.ImportLinker != null
                                       && Function.Linked() is { ExportTable: not null } linkedFunction
                                       && !linkedFunction.FunctionFlags.HasFlag(FunctionFlag.Final)
                                       && !linkedFunction.FunctionFlags.HasFlag(FunctionFlag.Private);
                        if ((isSuper || Function.Name == Decompiler._Container.Name) && !Decompiler._IsWithinClassContext && !isOtherObject)
                        {
                            string? superName = Decompiler.FindSuperName(Function);
                            if (superName != null)
                            {
                                return FinishCall($"{superName}.{DecompileCall(Function.Name)}");
                            }

                            output = "super";

                            // Check if the super call is within the super class of this functions outer(class)
                            var container = Decompiler._Container;
                            var context = (UField)container.Outer;
                            // ReSharper disable once PossibleNullReferenceException
                            var contextFuncOuterName = context.Name;
                            // ReSharper disable once PossibleNullReferenceException
                            var callFuncOuterName = Function.Outer.Name;
                            if (context.Super == null || callFuncOuterName != context.Super.Name)
                            {
                                // If there's no super to call, then we have a recursive call.
                                if (container.Super == null)
                                {
                                    output += $"({contextFuncOuterName})";
                                }
                                else
                                {
                                    // Different owners, then it is a deep super call.
                                    if (callFuncOuterName != contextFuncOuterName)
                                    {
                                        output += $"({callFuncOuterName})";
                                    }
                                }
                            }

                            output += ".";
                        }

                        output += DecompileCall(Function.Name);
                    }

                    return FinishCall(output);
                }

                private string FinishCall(string output)
                {
                    Decompiler._CanAddSemicolon = true;
                    return output;
                }
            }

            [ExprToken(ExprToken.VirtualFunction)]
            public class VirtualFunctionToken : FunctionToken
            {
                public UName FunctionName;

                public override void Deserialize(IUnrealStream stream)
                {
                    // FIXME: Version, seen in EndWar (222) and R6Vegas (v241), gone at least since RoboBlitz (369)
                    if (stream.Version >= (uint)PackageObjectLegacyVersion.UE3 &&
                        stream.Version <= 241)
                    {
                        byte isSuper = stream.ReadByte();
                        Decompiler.AlignSize(sizeof(byte));
                    }

                    FunctionName = DeserializeFunctionName(stream);
                    DeserializeCall(stream);
                }

                public override string Decompile()
                {
                    Decompiler._CanAddSemicolon = true;
                    return DecompileCall(FunctionName);
                }
            }

            [ExprToken(ExprToken.GlobalFunction)]
            public class GlobalFunctionToken : FunctionToken
            {
                public UName FunctionName;

                public override void Deserialize(IUnrealStream stream)
                {
                    FunctionName = DeserializeFunctionName(stream);
                    DeserializeCall(stream);
                }

                public override string Decompile()
                {
                    Decompiler._CanAddSemicolon = true;
                    return $"global.{DecompileCall(FunctionName)}";
                }
            }

            [ExprToken(ExprToken.DelegateFunction)]
            public class DelegateFunctionToken : FunctionToken
            {
                public byte? IsLocal;
                public UProperty DelegateProperty;
                public UName FunctionName;

                public override void Deserialize(IUnrealStream stream)
                {
                    // FIXME: Version
                    if (stream.Version >= (uint)PackageObjectLegacyVersion.IsLocalAddedToDelegateFunctionToken)
                    {
                        IsLocal = stream.ReadByte();
                        Decompiler.AlignSize(sizeof(byte));
                    }

                    DelegateProperty = stream.ReadObject<UProperty>();
                    Decompiler.AlignObjectSize();

                    FunctionName = DeserializeFunctionName(stream);
                    DeserializeCall(stream);
                }

                public override string Decompile()
                {
                    Decompiler._CanAddSemicolon = true;
                    return DecompileCall(FunctionName);
                }
            }

            [ExprToken(ExprToken.NativeFunction)]
            public class NativeFunctionToken : FunctionToken
            {
                private NativeTableItem _NativeItem;
                private bool _IsLinked;

                public NativeTableItem NativeItem
                {
                    get
                    {
                        // The packages may still be loading when the token is created, so look it up as late as possible.
                        if (!_IsLinked)
                        {
                            _IsLinked = true;
                            _NativeItem = Decompiler._Package.ImportLinker?.FindNative((ushort)_NativeItem.ByteToken) ?? _NativeItem;
                        }

                        return _NativeItem;
                    }
                    set => _NativeItem = value;
                }

                public override void Deserialize(IUnrealStream stream)
                {
                    DeserializeCall(stream);
                }

                /// <summary>
                /// The 227 patch of Unreal has arrays, maps and a conditional operator, but its compiler writes them as native
                /// functions that aren't declared anywhere (except for some of the array functions).
                /// </summary>
                private string? DecompileUnreal227()
                {
                    int native = NativeItem.ByteToken;
                    if (NativeItem.Function != null && native != 240)
                    {
                        return null;
                    }

                    switch (native)
                    {
                        case 401:
                        {
                            // The parameter is written as an object, e.g. FloatProperty'Package.Class.Function.Param'
                            var parameter = NextToken() as ObjectConstToken;
                            string name = parameter?.ObjectRef?.Name ?? string.Empty;
                            AssertSkipCurrentToken<EndFunctionParmsToken>();

                            return $"IsValid({name})";
                        }

                        case 542:
                        {
                            string condition = DecompileNext();
                            // How much to skip if it's false or true
                            NextToken();
                            string ifTrue = DecompileNext();
                            string ifFalse = DecompileNext();
                            AssertSkipCurrentToken<EndFunctionParmsToken>();

                            // The compiler only keeps the first number of e.g. return (A == 4 ? 255 : B);
                            return Parent is ReturnToken or LetToken
                                ? $"{condition} ? {ifTrue} : {ifFalse}"
                                : $"({condition} ? {ifTrue} : {ifFalse})";
                        }

                        case 240:
                        {
                            string sortArray = DecompileUnaryOperand(NextToken());
                            string function = NextToken() is ObjectConstToken { ObjectRef: { } sortFunction } ? sortFunction.Name : "none";
                            DecompileParms();

                            return $"{sortArray}.Sort({function})";
                        }

                        case 499:
                        {
                            string array = DecompileUnaryOperand(NextToken());
                            string method = DecompileNext();
                            if (method != "3")
                            {
                                method = method switch { "0" => "Add", "1" => "AddUnique", _ => "RemoveValue" };

                                return $"{array}.{method}({DecompileParms()})";
                            }

                            // The name of a field comes first if the array has structs
                            bool hasField = DecompileNext() == "true";
                            string field = hasField && NextToken() is ObjectConstToken { ObjectRef: { } property }
                                ? $"{property.Name}, "
                                : string.Empty;

                            return $"{array}.Find({field}{DecompileParms()})";
                        }

                        case 513 or 515 or 516 or 535 or 538 or 640 or 641 or 642:
                        {
                            string array = DecompileUnaryOperand(NextToken());
                            string arguments = DecompileParms();

                            return native switch
                            {
                                513 => $"{array}.Has({arguments})",
                                535 or 642 => $"{array}.Remove({arguments})",
                                538 => $"{array}.Empty({arguments})",
                                640 => arguments.Length > 0 ? $"{array}.SetSize({arguments})" : $"{array}.Size()",
                                641 => $"{array}.Insert({arguments})",
                                // foreach
                                _ => $"{array}({arguments})"
                            };
                        }
                    }

                    return null;
                }

                public override string Decompile()
                {
                    string output;
                    if (Package.IsUnreal227 && DecompileUnreal227() is { } unreal227Output)
                    {
                        Decompiler._CanAddSemicolon = true;
                        return unreal227Output;
                    }

                    switch (NativeItem.Type)
                    {
                        // UT99 v469 has dynamic arrays, but these functions aren't declared anywhere.
                        case FunctionType.Function when Package.Version < 100 && NativeItem is { Function: null, ByteToken: >= 640 and <= 642 }:
                            string array = DecompileUnaryOperand(NextToken());
                            string arguments = DecompileParms();
                            output = NativeItem.ByteToken switch
                            {
                                640 => arguments.Length > 0 ? $"{array}.Length = {arguments}" : $"{array}.Length",
                                641 => $"{array}.Insert({arguments})",
                                _ => $"{array}.Remove({arguments})"
                            };
                            break;

                        case FunctionType.Function:
                            output = DecompileCall(NativeItem.Name);
                            break;

                        case FunctionType.Operator:
                            output = DecompileOperator(NativeItem.Name, NativeItem.OperPrecedence);
                            break;

                        case FunctionType.PostOperator:
                            output = DecompilePostOperator(NativeItem.Name);
                            break;

                        case FunctionType.PreOperator:
                            output = DecompilePreOperator(NativeItem.Name);
                            break;

                        default:
                            output = DecompileCall(NativeItem.Name);
                            break;
                    }

                    Decompiler._CanAddSemicolon = true;
                    return output;
                }
            }
        }
    }
}
