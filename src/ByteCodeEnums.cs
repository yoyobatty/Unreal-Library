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
            /// <summary>
            /// The byte-code only has a number for an enum tag, and an 'int' cast around every enum that is compared.
            /// With the other packages linked we can look at what the number is compared with, assigned or passed to.
            /// </summary>
            private readonly Dictionary<Token, UEnum> _EnumConstants = new();

            private readonly HashSet<Token> _ImplicitCasts = new();
            private bool _HasResolvedEnums;

            private string? GetEnumTag(ByteConstToken token)
            {
                ResolveEnums();
                return _EnumConstants.TryGetValue(token, out var @enum) && token.Value < @enum.Names.Count
                    ? (string)@enum.Names[token.Value]
                    : null;
            }

            private string? GetEnumCastName(PrimitiveCastToken token)
            {
                ResolveEnums();
                return _EnumConstants.TryGetValue(token, out var @enum) ? (string)@enum.Name : null;
            }

            /// <summary>
            /// Adds the cast that is needed to assign a plain byte to an enum. There is no trace of it in the byte-code.
            /// </summary>
            private string FormatEnumCast(Token token, string output)
            {
                ResolveEnums();
                return token is not (ByteConstToken or PrimitiveCastToken) && _EnumConstants.TryGetValue(token, out var @enum)
                    ? $"{@enum.Name}({output})"
                    : output;
            }

            /// <summary>
            /// Finds the name for a constant that is read from another class, e.g. Stats.MaxKills.
            /// The byte-code only has its value.
            /// </summary>
            private string? FindConstant(Token context, string value)
            {
                var constants = FindClass(context, null) is { } @class
                    ? new UStruct[] { @class }
                        .Concat(@class.EnumerateSuper())
                        .SelectMany(super => super.EnumerateFields<UConst>())
                        .Where(constant => constant.Value.Trim() == value)
                        .Take(2)
                        .ToList()
                    : null;

                return constants?.Count == 1 ? (string)constants[0].Name : null;
            }

            private bool IsImplicitCast(PrimitiveCastToken token)
            {
                ResolveEnums();
                return _ImplicitCasts.Contains(token);
            }

            private void ResolveEnums()
            {
                if (_HasResolvedEnums || _Package.ImportLinker == null)
                {
                    return;
                }

                _HasResolvedEnums = true;

                var switches = new Stack<UEnum?>();
                foreach (var token in DeserializedTokens)
                {
                    switch (token)
                    {
                        case SwitchToken:
                            switches.Push(FindEnum(token.Children.FirstOrDefault(), null));
                            break;

                        // The compiler always ends a switch with a default
                        case CaseToken { IsDefault: true } when switches.Count > 0:
                            switches.Pop();
                            break;

                        case CaseToken when switches.Count > 0:
                            SetEnum(token.Children.FirstOrDefault(), switches.Peek());
                            break;

                        case LetToken when token.Children.Count > 1:
                            SetOperand(token.Children[1], FindEnum(token.Children[0], null));
                            break;

                        case ReturnToken when token.Children.Count > 0:
                            SetOperand(token.Children[0], FindEnum((_Container as UFunction)?.ReturnProperty));
                            break;

                        case ArrayElementToken when token.Children.Count > 0:
                            SetOperand(token.Children[0], null);
                            break;

                        // The called function is in the class of the first expression
                        case ContextToken when token.Children.Count > 1 && token.Children[1] is FunctionToken call:
                            ResolveCall(call, FindClass(token.Children[0], null));
                            break;

                        case FunctionToken call when call.Parent is not ContextToken || call.Parent.Children[0] == call:
                            ResolveCall(call, null);
                            break;
                    }
                }
            }

            private void ResolveCall(FunctionToken call, UStruct? context)
            {
                var arguments = call.Children;
                var function = FindFunction(call, context);
                bool isOperator = call is NativeFunctionToken native
                    ? native.NativeItem.Type != FunctionType.Function
                    : function?.IsOperator() == true;
                if (isOperator)
                {
                    // e.g. Role == ROLE_Authority
                    var leftEnum = arguments.Count > 2 ? FindEnum(arguments[0], null) : null;
                    for (var i = 0; i < arguments.Count; ++i)
                    {
                        SetOperand(arguments[i], i == 1 ? leftEnum : null);
                    }

                    return;
                }

                var parameters = function?
                    .EnumerateFields<UProperty>()
                    .Where(p => p.IsParm() && !p.PropertyFlags.HasFlag(PropertyFlag.ReturnParm))
                    .ToList();
                for (var i = 0; i < arguments.Count; ++i)
                {
                    SetOperand(arguments[i], i < parameters?.Count ? FindEnum(parameters[i]) : null);
                }
            }

            private void SetOperand(Token token, UEnum? @enum)
            {
                // The compiler puts this cast back by itself
                if (token is PrimitiveCastToken { CastOpCode: CastToken.ByteToInt } && token.Children.Count > 0)
                {
                    bool isOperator = token.Children[0] switch
                    {
                        NativeFunctionToken native => native.NativeItem.Type != FunctionType.Function,
                        FinalFunctionToken final => final.Function.IsOperator(),
                        _ => false
                    };

                    if (!isOperator)
                    {
                        _ImplicitCasts.Add(token);
                    }

                    token = token.Children[0];
                }

                SetEnum(token, @enum);
            }

            private void SetEnum(Token? token, UEnum? @enum)
            {
                if (token == null || @enum?.Names == null)
                {
                    return;
                }

                switch (token)
                {
                    // A number only becomes an enum with an explicit cast
                    case PrimitiveCastToken cast when cast.CastOpCode is CastToken.IntToByte
                        or CastToken.FloatToByte
                        or CastToken.BoolToByte
                        or CastToken.StringToByte:
                        _EnumConstants[token] = @enum;
                        break;

                    case ByteConstToken:
                        _EnumConstants[token] = @enum;
                        break;

                    case ConditionalToken:
                        foreach (var result in token.Children.Skip(1))
                        {
                            SetEnum(result, @enum);
                        }

                        break;

                    // Neither does a plain byte, or a different enum
                    default:
                        if (FindProperty(token, null) is UByteProperty property
                            && !string.Equals(property.Enum?.Name, @enum.Name, StringComparison.OrdinalIgnoreCase))
                        {
                            _EnumConstants[token] = @enum;
                        }

                        break;
                }
            }

            private static UEnum? FindEnum(UProperty? property)
            {
                property = property.Linked();
                if (property is UArrayProperty array)
                {
                    property = array.InnerProperty;
                }

                return (property as UByteProperty)?.Enum.Linked();
            }

            private UEnum? FindEnum(Token? token, UStruct? context) => token switch
            {
                PrimitiveCastToken { CastOpCode: CastToken.ByteToInt } => FindEnum(token.Children.FirstOrDefault(), context),
                _ => FindEnum(FindProperty(token, context))
            };

            /// <summary>
            /// Finds the property that has the type of an expression.
            /// </summary>
            private UProperty? FindProperty(Token? token, UStruct? context) => token switch
            {
                FieldToken field => (field.Object as UProperty).Linked(),
                StructMemberToken member => (member.Property as UProperty).Linked(),
                ArrayElementToken when token.Children.Count > 1 => FindProperty(token.Children[1], context),
                ContextToken when token.Children.Count > 1 => FindProperty(token.Children[1], FindClass(token.Children[0], context)),
                BoolVariableToken => FindProperty(token.Children.FirstOrDefault(), context),
                FunctionToken call => FindFunction(call, context)?.ReturnProperty,
                _ => null
            };

            private UClass? FindClass(Token? token, UStruct? context)
            {
                switch (token)
                {
                    case SelfToken:
                        return FindContainerClass();

                    case DynamicCastToken cast:
                        return cast.CastClass.Linked();

                    case ObjectConstToken constant:
                        return (constant.ObjectRef as UClass ?? constant.ObjectRef?.Class).Linked();

                    case ContextToken when token.Children.Count > 1:
                        return FindClass(token.Children[1], FindClass(token.Children[0], context));
                }

                var property = FindProperty(token, context);
                if (property is UArrayProperty array)
                {
                    property = array.InnerProperty;
                }

                return property switch
                {
                    UClassProperty classProperty => classProperty.MetaClass.Linked(),
                    UObjectProperty objectProperty => (objectProperty.Object as UClass).Linked(),
                    _ => null
                };
            }

            private UClass? FindContainerClass()
            {
                UObject? outer = _Container;
                while (outer != null && outer is not UClass)
                {
                    outer = outer.Outer;
                }

                return (UClass?)outer;
            }

            private UFunction? FindFunction(FunctionToken call, UStruct? context)
            {
                string? name;
                switch (call)
                {
                    case FinalFunctionToken final:
                        return final.Function.Linked();

                    case NativeFunctionToken native:
                        return native.NativeItem.Function;

                    case DelegateFunctionToken @delegate:
                        name = @delegate.FunctionName;
                        break;

                    case VirtualFunctionToken @virtual:
                        name = @virtual.FunctionName;
                        break;

                    case GlobalFunctionToken global:
                        name = global.FunctionName;
                        break;

                    default:
                        return null;
                }

                if (context == null)
                {
                    // A state can have functions of its own
                    var state = _Container as UState ?? _Container.Outer as UState;
                    if (state != null && state is not UClass && FindFunction(state, name) is { } function)
                    {
                        return function;
                    }

                    context = FindContainerClass();
                }

                return context != null ? FindFunction(context, name) : null;
            }

            private UFunction? FindFunction(UStruct type, string name)
            {
                foreach (var super in new[] { type }.Concat(type.EnumerateSuper()))
                {
                    if (_Package.ImportLinker!.GetFunctions(super).TryGetValue(name, out var function))
                    {
                        return function;
                    }
                }

                return null;
            }
        }
    }
}
