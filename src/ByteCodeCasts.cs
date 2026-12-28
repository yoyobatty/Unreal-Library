using System;
using System.Collections.Generic;
using System.Linq;
using UELib.Flags;
using UELib.Tokens;

namespace UELib.Core
{
    public partial class UStruct
    {
        public partial class UByteCodeDecompiler
        {
            // What the UE1 and UE2 compilers convert without being told to.
            private static readonly HashSet<CastToken> s_automaticCasts = new()
            {
                CastToken.IntToByte,
                CastToken.FloatToByte,
                CastToken.ByteToInt,
                CastToken.FloatToInt,
                CastToken.ByteToFloat,
                CastToken.IntToFloat
            };

            private readonly HashSet<Token> _ImplicitCasts = new();
            private readonly HashSet<Token> _ParenthesizedTokens = new();
            private List<UFunction>? _Operators;

            private static string? GetCastSource(CastToken cast) => SplitCast(cast)?[0];

            private static string? GetCastResult(CastToken cast) => SplitCast(cast)?[1];

            // e.g. IntToFloat
            private static string[]? SplitCast(CastToken cast)
            {
                string name = cast.ToString();
                int index = name.IndexOf("To", StringComparison.Ordinal);
                return index > 0
                    ? new[] { name.Substring(0, index), name.Substring(index + 2) }
                    : null;
            }

            /// <summary>
            /// Leaves out the cast of an expression that has to be of a certain type, e.g. an argument or the right side of an assignment.
            /// </summary>
            private void ResolveRequiredCast(Token token, bool isKnownType, bool isCoerced)
            {
                if (token is PrimitiveCastToken cast
                    && !_EnumConstants.ContainsKey(cast)
                    && (isCoerced && GetCastSource(cast.CastOpCode) != null
                        || s_automaticCasts.Contains(cast.CastOpCode) && (isKnownType || cast.CastOpCode == CastToken.ByteToInt)))
                {
                    _ImplicitCasts.Add(cast);
                }
            }

            /// <summary>
            /// Leaves out the casts of the operands, unless the compiler would pick another operator without them.
            /// e.g. it would do an integer division for A / B if both are an int, so that has to stay float(A) / B
            /// </summary>
            private void ResolveOperatorCasts(FunctionToken call, UFunction? function)
            {
                var operands = call.Children
                    .TakeWhile(token => token is not EndFunctionParmsToken)
                    .ToList();
                var casts = operands.OfType<PrimitiveCastToken>().ToList();
                if (casts.Count == 0 || function == null || operands.Count > 2)
                {
                    return;
                }

                var attempts = new List<PrimitiveCastToken[]> { casts.ToArray() };
                if (casts.Count == 2)
                {
                    attempts.Add(new[] { casts[1] });
                    attempts.Add(new[] { casts[0] });
                }

                foreach (var attempt in attempts)
                {
                    if (!IsPreferredOperator(function, operands, attempt))
                    {
                        continue;
                    }

                    foreach (var cast in attempt)
                    {
                        _ImplicitCasts.Add(cast);
                    }

                    break;
                }
            }

            /// <summary>
            /// The compiler goes on with the operator if any of the functions with its name binds tight enough.
            /// e.g. Unreal 227 has a tighter '&amp;' for rotators, so A * B &amp; C would be A * (B &amp; C) for numbers too.
            /// </summary>
            private byte GetLowestPrecedence(string operatorName, byte precedence) =>
                _Package.ImportLinker == null
                    ? precedence
                    : GetOperators()
                        .Where(other => !other.IsPre() && !other.IsPost()
                                        && string.Equals(other.FriendlyName, operatorName, StringComparison.OrdinalIgnoreCase))
                        .Select(other => other.OperPrecedence)
                        .Append(precedence)
                        .Min();

            private bool IsPreferredOperator(UFunction function, List<Token> operands, PrimitiveCastToken[] droppedCasts)
            {
                var parameters = GetParameters(function);
                if (parameters.Count != operands.Count)
                {
                    return false;
                }

                var types = new List<string>();
                for (var i = 0; i < operands.Count; ++i)
                {
                    string? type = operands[i] is PrimitiveCastToken cast
                        ? droppedCasts.Contains(cast)
                            ? GetCastSource(cast.CastOpCode)
                            : GetCastResult(cast.CastOpCode)
                        : GetTypeName(parameters[i]);
                    if (type == null)
                    {
                        return false;
                    }

                    types.Add(type);
                }

                int functionCost = GetConversionCost(parameters, types);
                if (functionCost == int.MaxValue)
                {
                    return false;
                }

                return GetOperators()
                    .Where(other => string.Equals(other.FriendlyName, function.FriendlyName, StringComparison.OrdinalIgnoreCase)
                                    && other.IsPre() == function.IsPre()
                                    && !IsSameFunction(other, function))
                    .Select(GetParameters)
                    .Where(otherParameters => otherParameters.Count == parameters.Count)
                    .All(otherParameters => GetConversionCost(otherParameters, types) > functionCost);
            }

            private static bool IsSameFunction(UFunction a, UFunction b) =>
                a == b || IsSameName(a, b) && IsSameName(a.Outer, b.Outer);

            private static List<UProperty> GetParameters(UFunction function) =>
                function
                    .EnumerateFields<UProperty>()
                    .Where(p => p.IsParm() && !p.PropertyFlags.HasFlag(PropertyFlag.ReturnParm))
                    .ToList();

            private List<UFunction> GetOperators()
            {
                if (_Operators != null)
                {
                    return _Operators;
                }

                var type = FindContainerClass();
                return _Operators = type == null
                    ? new List<UFunction>()
                    : new UStruct[] { type }
                        .Concat(type.EnumerateSuper())
                        .SelectMany(super => _Package.ImportLinker!.GetOperators(super))
                        .ToList();
            }

            /// <summary>
            /// How far off the operands are, the operand that is the furthest off decides. Same numbers as in the UE2 compiler.
            /// </summary>
            private static int GetConversionCost(List<UProperty> parameters, List<string> types) =>
                parameters
                    .Select((parameter, i) => GetConversionCost(parameter, types[i]))
                    .Max();

            private static int GetConversionCost(UProperty parameter, string type)
            {
                string? parameterType = GetTypeName(parameter);
                if (parameterType == type)
                {
                    return 0;
                }

                if (parameterType == null
                    || parameter.PropertyFlags.HasFlag(PropertyFlag.OutParm)
                    || !Enum.TryParse($"{type}To{parameterType}", out CastToken cast))
                {
                    return int.MaxValue;
                }

                if (!s_automaticCasts.Contains(cast))
                {
                    return parameter.PropertyFlags.HasFlag(PropertyFlag.CoerceParm)
                        // 227 can compare anything as a bool, but only does that if nothing else fits.
                        ? parameter.Package.IsUnreal227 ? 105 : 101
                        : int.MaxValue;
                }

                return cast switch
                {
                    CastToken.ByteToInt => 101,
                    CastToken.ByteToFloat or CastToken.IntToFloat => 103,
                    _ => 104
                };
            }

            private static string? GetTypeName(UProperty property) => property switch
            {
                UByteProperty { Enum: { } @enum } => $"enum {@enum.Name}",
                UByteProperty => "Byte",
                UIntProperty => "Int",
                UBoolProperty => "Bool",
                UFloatProperty => "Float",
                UClassProperty or UObjectProperty => "Object",
                UNameProperty => "Name",
                UStrProperty => "String",
                UStructProperty { Struct: { } @struct } => (string)@struct.Name,
                _ => null
            };

            /// <summary>
            /// The compiler reads the first number of an expression as the type that the whole expression has to be.
            /// If the byte-code has another type there, then there must have been a cast in the source.
            /// </summary>
            private void RestoreExplicitCast(Token token, string? requiredType)
            {
                PrimitiveCastToken? lastCast = null;
                FunctionToken? parentCall = null;
                while (true)
                {
                    if (token is PrimitiveCastToken cast && _ImplicitCasts.Contains(cast))
                    {
                        requiredType ??= GetCastResult(cast.CastOpCode);
                        lastCast = cast;
                        token = cast.Children[0];
                        continue;
                    }

                    if (token is FunctionToken call && IsInfixOperator(call) && call.Children.Count > 0)
                    {
                        // It also converts whatever is in the first parentheses.
                        // e.g. A = (B - C) / D rounds B - C first if A is an int.
                        if (lastCast != null
                            && parentCall != null
                            && GetPrecedence(call) > GetPrecedence(parentCall)
                            && GetResultType(call) is { } resultType
                            && Enum.TryParse($"{resultType}To{requiredType}", out CastToken conversion)
                            && s_automaticCasts.Contains(conversion)
                            && GetFirstOperandType(parentCall) != requiredType)
                        {
                            _ImplicitCasts.Remove(lastCast);
                            return;
                        }

                        parentCall = call;
                        token = call.Children[0];
                        continue;
                    }

                    break;
                }

                if (lastCast == null)
                {
                    return;
                }

                float value;
                string type;
                switch (token)
                {
                    case IntZeroToken:
                        (value, type) = (0, "Int");
                        break;

                    case IntOneToken:
                        (value, type) = (1, "Int");
                        break;

                    case IntConstByteToken constant:
                        (value, type) = (constant.Value, "Int");
                        break;

                    case IntConstToken constant:
                        (value, type) = (constant.Value, "Int");
                        break;

                    case FloatConstToken constant:
                        (value, type) = (constant.Value, "Float");
                        break;

                    default:
                        return;
                }

                bool isWhole = value == Math.Floor(value);
                string readType = requiredType switch
                {
                    "Float" => "Float",
                    "Int" when isWhole => "Int",
                    // The compiler leaves 255 alone
                    "Byte" when isWhole && value >= 0 && value < 255 => "Byte",
                    _ => type
                };
                if (readType != type)
                {
                    _ImplicitCasts.Remove(lastCast);
                }
            }

            private string? GetResultType(FunctionToken call) =>
                FindFunction(call, null)?.ReturnProperty is { } property ? GetTypeName(property) : null;

            private string? GetFirstOperandType(FunctionToken call) =>
                FindFunction(call, null) is { } function && GetParameters(function).FirstOrDefault() is { } parameter
                    ? GetTypeName(parameter)
                    : null;

            private static byte GetPrecedence(FunctionToken call) => call switch
            {
                NativeFunctionToken native => native.NativeItem.OperPrecedence,
                FinalFunctionToken final => final.LinkedFunction.OperPrecedence,
                _ => 0
            };

            private static bool IsInfixOperator(FunctionToken call) => call switch
            {
                NativeFunctionToken native => native.NativeItem.Type == FunctionType.Operator,
                FinalFunctionToken final => final.LinkedFunction.IsOperator() && !final.LinkedFunction.IsPre() && !final.LinkedFunction.IsPost(),
                _ => false
            };
        }
    }
}
