// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

/// <summary>
///     Writes a query as C# that compiles against the model, for bug reports and tests. Rows become anonymous types. The variables that the
///     query uses are declared first, one on each line, and the query is the last line.
/// </summary>
public static class CSharpPrinter
{
    public static string Print(Expression body)
    {
        var printer = new Printer(Tracking.IsNeeded(body) ? Tracking.GetSource(body) : null);
        var query = printer.Print(body);
        return string.Join('\n', [.. printer.Declarations, query]);
    }

    private sealed class Printer(Expression? untracked)
    {
        private const int Primary = 20;
        private const int Unary = 19;
        private const int Relational = 9;
        private const int Lowest = 0;

        private readonly Dictionary<(object Instance, MemberInfo Member), string> _variables = [];

        public List<string> Declarations { get; } = [];

        public string Print(Expression node, int minimumPrecedence = Lowest)
        {
            var (text, precedence) = PrintNode(node);
            if (node == untracked)
            {
                text += ".AsNoTracking()";
            }

            return precedence < minimumPrecedence ? $"({text})" : text;
        }

        private (string Text, int Precedence) PrintNode(Expression node)
        {
            switch (node)
            {
                case ParameterExpression { Type: var type } when type == typeof(IQueryable<Ticket>):
                    return ("db.Tickets", Primary);
                case ParameterExpression parameter:
                    return (parameter.Name!, Primary);
                case ConstantExpression constant:
                    return (Literal(constant.Value), Primary);
                case MemberExpression { Expression: ConstantExpression { Value: { } instance } } variable:
                    return (Variable(instance, variable.Member), Primary);
                case MemberExpression { Expression: { } instance } member:
                    return ($"{Print(instance, Primary)}.{member.Member.Name}", Primary);
                case LambdaExpression lambda:
                    return (
                        (lambda.Parameters is [var single] ? single.Name : $"({string.Join(", ", lambda.Parameters.Select(p => p.Name))})")
                        + $" => {Print(lambda.Body)}", Lowest);
                case UnaryExpression { NodeType: ExpressionType.Quote } quote:
                    return PrintNode(quote.Operand);
                case UnaryExpression { NodeType: ExpressionType.Not } not when not.Type == typeof(bool):
                    return ("!" + Print(not.Operand, Unary), Unary);
                case UnaryExpression
                    {
                        NodeType: ExpressionType.Convert, Operand: UnaryExpression { NodeType: ExpressionType.Convert, Operand: var value } boxed
                    } unboxed when boxed.Type == typeof(object) && unboxed.Type == typeof(string):
                    return ($"(string)(object){Print(value, Unary)}", Unary);
                case UnaryExpression { NodeType: ExpressionType.Convert } convert when convert.Type == typeof(object):
                    return PrintNode(convert.Operand);
                case UnaryExpression { NodeType: ExpressionType.Convert } convert:
                    return ($"({TypeName(convert.Type)}){Print(convert.Operand, Unary)}", Unary);
                case UnaryExpression { NodeType: ExpressionType.TypeAs } cast:
                    return ($"{Print(cast.Operand, Relational)} as {TypeName(cast.Type)}", Relational);
                case TypeBinaryExpression { NodeType: ExpressionType.TypeIs } test:
                    return ($"{Print(test.Expression, Relational)} is {TypeName(test.TypeOperand)}", Relational);
                case BinaryExpression { NodeType: ExpressionType.ArrayIndex } item:
                    return ($"{Print(item.Left, Primary)}[{Print(item.Right)}]", Primary);
                case BinaryExpression binary:
                    return PrintBinary(binary);
                case ConditionalExpression conditional:
                    return ($"{Print(conditional.Test, 2)} ? {Print(conditional.IfTrue, 1)} : {Print(conditional.IfFalse, 1)}", 1);
                case NewExpression row when typeof(IRow).IsAssignableFrom(row.Type):
                    return ($"new {{ {string.Join(", ", row.Arguments.Select((a, i) => $"{"ABCD"[i]} = {Print(a)}"))} }}", Primary);
                case NewArrayExpression { NodeType: ExpressionType.NewArrayInit } array:
                    return (Array(array.Type.GetElementType()!, array.Expressions.Select(e => Print(WithoutConversion(e)))), Primary);
                case MethodCallExpression { Method: { DeclaringType: var type } method } when type == typeof(Tables):
                    return ($"db.{HelpDesk.GetSetName(method.GetGenericArguments()[0])}", Primary);
                case MethodCallExpression { Method: { DeclaringType: var type, Name: var name } } call when type == typeof(Values):
                    return ($"EF.{(name == nameof(Values.AsConstant) ? "Constant" : "Parameter")}({Print(call.Arguments[0])})", Primary);
                case MethodCallExpression { Method.Name: "get_Item", Object: { } list } item:
                    return ($"{Print(list, Primary)}[{Print(item.Arguments[0])}]", Primary);
                case UnaryExpression { NodeType: ExpressionType.ArrayLength } length:
                    return ($"{Print(length.Operand, Primary)}.Length", Primary);
                case MethodCallExpression { Method: var conversion, Arguments: [var array] } when IsSpanConversion(conversion):
                    return PrintNode(array);
                case MethodCallExpression { Object: { } instance } call:
                    return (Call(instance, call.Method, call.Arguments), Primary);
                case MethodCallExpression { Method: var method } call
                    when method.DeclaringType == typeof(Queryable) || method.DeclaringType == typeof(Enumerable)
                        || Includes.IsInclude(method) || Includes.IsSplitQuery(method)
                        // For example Max of an array, which C# reads as a span.
                        || call.Arguments is [MethodCallExpression { Method: var first }, ..] && IsSpanConversion(first):
                    return (Call(call.Arguments[0], method, call.Arguments.Skip(1)), Primary);
                default:
                    throw new NotSupportedException($"Can't write a {node.NodeType} expression as C#: {node}");
            }
        }

        /// <summary>The conversion to a span that C# adds to an array, which isn't written.</summary>
        private static bool IsSpanConversion(MethodInfo method)
            => method.Name == "op_Implicit" && method.ReturnType.IsByRefLike;

        private string Call(Expression instance, MethodInfo method, IEnumerable<Expression> arguments)
            // Without the type, C# can't tell the two methods apart when the lambda fits both.
            => method.Name == nameof(EntityFrameworkQueryableExtensions.ThenInclude)
                ? $"{Print(instance, Primary)}.{method.Name}({Typed(Expected.Unquote(arguments.Single()))})"
                : $"{Print(instance, Primary)}.{method.Name}"
                + (method.Name == "OfType" ? $"<{method.GetGenericArguments()[0].Name}>" : "")
                + $"({string.Join(", ", arguments.Select(a => Print(a)))})";

        private string Typed(LambdaExpression lambda)
            => $"({TypeName(lambda.Parameters[0].Type)} {lambda.Parameters[0].Name}) => {Print(lambda.Body)}";

        private (string, int) PrintBinary(BinaryExpression node)
        {
            var (symbol, precedence) = node.NodeType switch
            {
                ExpressionType.Multiply => ("*", 12),
                ExpressionType.Divide => ("/", 12),
                ExpressionType.Modulo => ("%", 12),
                ExpressionType.Add => ("+", 11),
                ExpressionType.Subtract => ("-", 11),
                ExpressionType.LessThan => ("<", 9),
                ExpressionType.LessThanOrEqual => ("<=", 9),
                ExpressionType.GreaterThan => (">", 9),
                ExpressionType.GreaterThanOrEqual => (">=", 9),
                ExpressionType.Equal => ("==", 8),
                ExpressionType.NotEqual => ("!=", 8),
                ExpressionType.AndAlso => ("&&", 4),
                ExpressionType.OrElse => ("||", 3),
                ExpressionType.Coalesce => ("??", 2),
                _ => throw new NotSupportedException($"Can't write a {node.NodeType} expression as C#: {node}")
            };

            var (left, right) = (node.Left, node.Right);
            if (precedence is 8 or 9)
            {
                // The compiler compares enums as integers. Undo that.
                var enumType = GetConvertedEnum(left) ?? GetConvertedEnum(right);
                if (enumType != null)
                {
                    left = ToEnum(left, enumType);
                    right = ToEnum(right, enumType);
                }

                (left, right) = (ConstantWithoutConversion(left), ConstantWithoutConversion(right));
            }

            // ?? groups from the right and the others from the left.
            var isCoalesce = node.NodeType == ExpressionType.Coalesce;
            return ($"{Print(left, isCoalesce ? precedence + 1 : precedence)} {symbol} {Print(right, isCoalesce ? precedence : precedence + 1)}",
                precedence);
        }

        private static Type? GetConvertedEnum(Expression node)
            => node is UnaryExpression { NodeType: ExpressionType.Convert } convert
                && (Nullable.GetUnderlyingType(convert.Operand.Type) ?? convert.Operand.Type) is { IsEnum: true } type
                && (Nullable.GetUnderlyingType(convert.Type) ?? convert.Type) == typeof(int)
                    ? type
                    : null;

        private static Expression ToEnum(Expression node, Type enumType)
            => GetConvertedEnum(node) != null ? ((UnaryExpression)node).Operand
                : WithoutConversion(node) is ConstantExpression { Value: int value } ? Expression.Constant(Enum.ToObject(enumType, value))
                : node;

        private static Expression ConstantWithoutConversion(Expression node)
            => WithoutConversion(node) is ConstantExpression constant ? constant : node;

        private static Expression WithoutConversion(Expression node)
            => node is UnaryExpression { NodeType: ExpressionType.Convert } convert ? WithoutConversion(convert.Operand) : node;

        private string Variable(object instance, MemberInfo member)
        {
            if (!_variables.TryGetValue((instance, member), out var name))
            {
                var (value, type) = member is PropertyInfo property
                    ? (property.GetValue(instance), property.PropertyType)
                    : (((FieldInfo)member).GetValue(instance), ((FieldInfo)member).FieldType);
                name = $"p{_variables.Count}";
                _variables.Add((instance, member), name);
                if (value is IReadOnlySet<int> set && type == typeof(IReadOnlySet<int>))
                {
                    // With var, the query would call another Contains.
                    Declarations.Add($"IReadOnlySet<int> {name} = new HashSet<int> {{ {string.Join(", ", set)} }};");
                    return name;
                }

                var declared = value == null || Nullable.GetUnderlyingType(type) != null || type.IsInterface && !IsEnumerable(type)
                    ? TypeName(type)
                    : "var";
                Declarations.Add($"{declared} {name} = {(Expressions.GetListKind(type) is { } kind ? List(kind, value!) : Literal(value))};");
            }

            return name;
        }

        private static bool IsEnumerable(Type type)
            => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>);

        private static string Literal(object? value)
            => value switch
            {
                null => "null",
                bool b => b ? "true" : "false",
                string s => $"\"{s.Replace(@"\", @"\\").Replace("\"", "\\\"").Replace("\n", @"\n").Replace("\r", @"\r")}\"",
                Enum e => Enum.IsDefined(e.GetType(), e) ? $"{e.GetType().Name}.{e}" : $"({e.GetType().Name}){e:D}",
                int i => i.ToString(CultureInfo.InvariantCulture),
                double d => d.ToString("R", CultureInfo.InvariantCulture) + "d",
                Type type => $"typeof({type.Name})",
                System.Collections.IList list and not System.Array => $"new {TypeName(value.GetType())} {{ {string.Join(", ", list.Cast<object?>().Select(Literal))} }}",
                System.Array array => $"new {TypeName(value.GetType().GetElementType()!)}[] {{ {string.Join(", ", array.Cast<object?>().Select(Literal))} }}",
                _ when HelpDesk.IsComplex(value.GetType()) =>
                    $"new {value.GetType().Name} {{ {string.Join(", ", value.GetType().GetProperties().Select(p => $"{p.Name} = {Literal(p.GetValue(value))}"))} }}",
                _ => throw new NotSupportedException($"Can't write a value of type {value.GetType()} as C#.")
            };

        private static string List(ListKind kind, object list)
        {
            var type = list.GetType();
            var element = type.IsArray
                ? type.GetElementType()!
                : type.GetInterfaces().Single(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>)).GetGenericArguments()[0];
            var values = ((IEnumerable)list).Cast<object?>().ToList();
            var isRange = values.Count > 10 && values.Select((v, i) => v is int number && number == i).All(b => b);
            return (isRange, kind) switch
            {
                (true, ListKind.Enumerable) => Range(),
                (true, _) => Range() + To(kind),
                (_, ListKind.Array) => Literals(),
                (_, ListKind.Enumerable) => Literals() + ".Select(i => i)",
                _ => Literals() + To(kind)
            };

            static string To(ListKind kind)
                => kind switch
                {
                    ListKind.Collection or ListKind.ListInterface or ListKind.ReadOnlyList or ListKind.ReadOnlyCollection => ".ToList()",
                    ListKind.ReadOnlyWrapper => ".ToList().AsReadOnly()",
                    _ => $".To{kind}()"
                };

            string Literals()
                => Array(element, values.Select(Literal));

            string Range()
                => $"Enumerable.Range(0, {values.Count})" + (element == typeof(int) ? "" : $".Select(i => ({TypeName(element)})i)");
        }

        private static string Array(Type elementType, IEnumerable<string> values)
            => $"new {TypeName(elementType)}[] {{ {string.Join(", ", values)} }}";

        private static string TypeName(Type type)
            => Nullable.GetUnderlyingType(type) is { } underlying ? TypeName(underlying) + "?"
                : type == typeof(int) ? "int"
                : type == typeof(bool) ? "bool"
                : type == typeof(double) ? "double"
                : type == typeof(string) ? "string"
                : type.IsGenericType
                    ? $"{type.Name[..type.Name.IndexOf('`')]}<{string.Join(", ", type.GetGenericArguments().Select(TypeName))}>"
                    : type.Name;
    }
}
