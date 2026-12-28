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

            private bool _HasResolvedEnums;

            private string? GetEnumTag(Token token, int value)
            {
                ResolveEnums();
                return _EnumConstants.TryGetValue(token, out var @enum) && value >= 0 && value < @enum.Names.Count
                    ? (string)@enum.Names[value]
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
                return token is not (ByteConstToken or PrimitiveCastToken) && !IsFoldedEnum(token) && _EnumConstants.TryGetValue(token, out var @enum)
                    ? $"{@enum.Name}({output})"
                    : output;
            }

            /// <summary>
            /// The UE1 compiler turns an enum into an int right away, e.g. NetMode != NM_Standalone has a 0.
            /// </summary>
            private bool IsFoldedEnum(Token token) =>
                _Package.Version < 100 && token is (IntZeroToken or IntOneToken or IntConstByteToken or IntConstToken);

            private static bool IsComparison(string? name) => name is "==" or "!=" or "<" or ">" or "<=" or ">=";

            /// <summary>
            /// Finds the name for a constant that is read from another class, e.g. Stats.MaxKills.
            /// The byte-code only has its value.
            /// </summary>
            private string? FindConstant(Token context, Token constantToken, string value)
            {
                if (_EnumConstants.TryGetValue(constantToken, out var @enum))
                {
                    return $"{@enum.Name}.{value}";
                }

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

            internal bool IsAssigned(UProperty property)
            {
                Deserialize();
                return DeserializedTokens.Any(token => token is LetToken { Children: { Count: > 0 } operands }
                                                       && operands[0] is FieldToken field && field.Object == property
                                                       || token is LetBoolToken { Children: { Count: > 0 } boolOperands }
                                                       && boolOperands[0] is BoolVariableToken { Children: { Count: > 0 } variables }
                                                       && variables[0] is FieldToken boolField && boolField.Object == property);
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
                            SetRequired(token.Children.FirstOrDefault(), true);
                            break;

                        case LetToken when token.Children.Count > 1:
                            SetContextEnum(token.Children[1], FindProperty(token.Children[0], null));
                            SetOperand(token.Children[1], FindEnum(token.Children[0], null));
                            SetRequired(token.Children[1],
                                token.Children[0] is DynamicArrayLengthToken || FindProperty(token.Children[0], null) != null);
                            break;

                        case ReturnToken when token.Children.Count > 0:
                            SetOperand(token.Children[0], FindEnum((_Container as UFunction)?.ReturnProperty));
                            SetRequired(token.Children[0], true);
                            break;

                        case ArrayElementToken when token.Children.Count > 0:
                            SetOperand(token.Children[0], null);
                            SetRequired(token.Children[0], true);
                            break;

                        case DynamicArrayInsertToken or DynamicArrayRemoveToken:
                            foreach (var argument in token.Children.Skip(1))
                            {
                                SetRequired(argument, true);
                            }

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

                // Now that all of the casts are known
                foreach (var (token, type) in _RequiredTypes)
                {
                    RestoreExplicitCast(token, type);
                }
            }

            private readonly List<(Token token, string? type)> _RequiredTypes = new();

            private void SetRequired(Token? token, bool isKnownType, UProperty? property = null)
            {
                if (token == null)
                {
                    return;
                }

                ResolveRequiredCast(token, isKnownType, property?.PropertyFlags.HasFlag(PropertyFlag.CoerceParm) == true);
                string? type = property != null
                    ? GetTypeName(property)
                    : FindTypeName(token);
                _RequiredTypes.Add((token, type));
            }

            /// <summary>
            /// The type of an expression, as far as it has one that a number can be.
            /// </summary>
            private string? FindTypeName(Token token) => token switch
            {
                PrimitiveCastToken cast => GetCastResult(cast.CastOpCode),
                _ => FindProperty(token, null) is { } property ? GetTypeName(property) : null
            };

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
                    string? name = (call as NativeFunctionToken)?.NativeItem.Name ?? function?.FriendlyName;
                    for (var i = 0; i < arguments.Count; ++i)
                    {
                        if (i == 1)
                        {
                            SetContextEnum(arguments[1], FindProperty(StripByteToInt(arguments[0]), null));
                        }

                        if (i == 1 && leftEnum != null && IsComparison(name) && IsFoldedEnum(arguments[i]))
                        {
                            SetEnum(arguments[i], leftEnum);
                            continue;
                        }

                        SetOperand(arguments[i], i == 1 ? leftEnum : null, true);
                    }

                    ResolveOperatorCasts(call, function);

                    // UT99 v469 reads the first number on the right side as the type of the left side,
                    // 4 * W would be done with floats in WinWidth - 4 * W, but not in WinWidth - (4 * W)
                    if (_Package.Version < 100 && !_Package.IsUnreal227 && arguments.Count > 2
                        && arguments[1] is PrimitiveCastToken { CastOpCode: CastToken.IntToFloat, Children: { Count: > 0 } number }
                        && number[0] is FunctionToken { Children: { Count: > 0 } factors } && IsConstantNumber(factors[0])
                        && (arguments[0] is PrimitiveCastToken left
                            ? GetCastResult(left.CastOpCode)
                            : FindTypeName(arguments[0])) is null or "Float")
                    {
                        _ParenthesizedTokens.Add(arguments[1]);
                    }

                    return;
                }

                var parameters = function?
                    .EnumerateFields<UProperty>()
                    .Where(p => p.IsParm() && !p.PropertyFlags.HasFlag(PropertyFlag.ReturnParm))
                    .ToList();
                for (var i = 0; i < arguments.Count; ++i)
                {
                    var parameter = i < parameters?.Count ? parameters[i] : null;
                    SetOperand(arguments[i], FindEnum(parameter));
                    SetRequired(arguments[i], parameter != null || i > 1 && IsUnreal227Conditional(call), parameter);
                }
            }

            private static Token StripByteToInt(Token token) =>
                token is PrimitiveCastToken { CastOpCode: CastToken.ByteToInt } && token.Children.Count > 0
                    ? token.Children[0]
                    : token;

            /// <summary>
            /// Finds the enum of a tag that is read from another class, e.g. Canvas.Style = Viewport.Actor.ERenderStyle.STY_Normal
            /// </summary>
            private void SetContextEnum(Token token, UProperty? property)
            {
                token = StripByteToInt(token);
                if (property == null || token is not ContextToken || token.Children.Count < 2 || !IsConstantNumber(token.Children[1]))
                {
                    return;
                }

                // Canvas.Style is only a byte, but its name fits with ERenderStyle.
                string? enumName = FindEnum(property)?.Name;
                var @enum = FindClass(token.Children[0], null) is { } @class
                    ? new UStruct[] { @class }
                        .Concat(@class.EnumerateSuper())
                        .SelectMany(super => super.EnumerateFields<UEnum>())
                        .FirstOrDefault(e => enumName != null
                            ? string.Equals(e.Name, enumName, StringComparison.OrdinalIgnoreCase)
                            : ((string)e.Name).EndsWith(property.Name, StringComparison.OrdinalIgnoreCase))
                    : null;
                if (@enum?.Names != null)
                {
                    _EnumConstants[token.Children[1]] = @enum;
                }
            }

            private static bool IsConstantNumber(Token token) =>
                token is IntZeroToken or IntOneToken or IntConstByteToken or IntConstToken or ByteConstToken;

            private void SetOperand(Token token, UEnum? @enum, bool isCompared = false)
            {
                token = StripByteToInt(token);

                // Any two enums can be compared
                if (!isCompared || token is ByteConstToken or PrimitiveCastToken or ConditionalToken)
                {
                    SetEnum(token, @enum);
                }
            }

            private bool IsUnreal227Conditional(Token token) =>
                _Package.IsUnreal227 && token is NativeFunctionToken { NativeItem: { Function: null, ByteToken: 542 } };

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
                    case var _ when IsFoldedEnum(token):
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
                            && !IsSameEnum(property.Enum, @enum))
                        {
                            _EnumConstants[token] = @enum;
                        }

                        break;
                }
            }

            // Actor and Material both have an ESurfaceTypes
            private static bool IsSameEnum(UEnum? a, UEnum b) =>
                a != null && IsSameName(a, b) && IsSameName(a.Outer, b.Outer);

            // As text, because a UName is only equal to one from the same package
            private static bool IsSameName(UObject? a, UObject? b) =>
                string.Equals(a?.Name, b?.Name, StringComparison.OrdinalIgnoreCase);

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
                // 'Outer' of a class that is declared 'within' another one
                if (property is { Name: var name, Outer: UClass { Name: var ownerName } }
                    && string.Equals(name, "Outer", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(ownerName, "Object", StringComparison.OrdinalIgnoreCase)
                    && (context ?? FindContainerClass()) is UClass { Within: { } within })
                {
                    return within.Linked();
                }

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

            /// <summary>
            /// Finds out how to call a function of a super class or state, the same way as the UE2 compiler looks it up.
            /// </summary>
            /// <returns>"super", "super(ClassName)" or null if it isn't either of those.</returns>
            private string? FindSuperName(UFunction function)
            {
                if (_Package.ImportLinker == null)
                {
                    return null;
                }

                function = function.Linked()!;
                string name = function.Name;

                // A function has no super to look in, so 'super' begins with the state or class that the function is in.
                var scope = _Container is UFunction ? _Container.Outer as UStruct : _Container;
                var state = scope is UState and not UClass ? scope : null;
                while (scope != null && scope.Super == null)
                {
                    scope = scope.Outer as UStruct;
                }

                if (scope?.Super.Linked() is { } super && FindScopedFunction(super, name) == function)
                {
                    return "super";
                }

                // e.g. super(Pawn), but the state of that class comes first if we are in a state with the same name.
                for (var type = FindContainerClass(); type != null; type = (UClass?)type.Super.Linked())
                {
                    var superState = state != null
                        ? new UStruct[] { type }
                            .Concat(type.EnumerateSuper())
                            .SelectMany(t => t.EnumerateFields<UState>())
                            .FirstOrDefault(s => IsSameName(s, state))
                        : null;
                    if (FindScopedFunction(superState ?? type, name) == function)
                    {
                        return $"super({type.Name})";
                    }
                }

                return null;
            }

            private UFunction? FindScopedFunction(UStruct? scope, string name)
            {
                for (; scope != null; scope = scope.Outer as UStruct)
                {
                    if (FindFunction(scope, name) is { } function)
                    {
                        return function;
                    }
                }

                return null;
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
