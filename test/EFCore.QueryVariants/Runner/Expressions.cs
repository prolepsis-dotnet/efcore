// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Linq.Expressions;
using System.Reflection;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

/// <summary>The types that a variable with a list of values can have.</summary>
public enum ListKind
{
    Array, List, Enumerable, ImmutableArray, HashSet, Collection, ListInterface, ReadOnlyList, ReadOnlyCollection, ImmutableList,
    ImmutableHashSet, ReadOnlyWrapper
}

/// <summary>
///     Creates random expressions over an entity, a row or a group. The trees are the ones that the C# compiler creates, because bugs can
///     depend on it: for example, it compares enums with == as integers, but passes the enum value to Equals.
/// </summary>
/// <remarks>
///     Two rules keep out results that differ between C# and SQL by design. Values read through an optional reference are always nullable, and
///     values that can be null are only compared with == and !=.
/// </remarks>
public class Expressions(Random random)
{
    /// <summary>More than the 2,100 parameters that SQL Server allows.</summary>
    private const int LongList = 2500;

    private static readonly ConcurrentDictionary<PropertyInfo, bool> OptionalReferences = new();
    private static readonly string[] Texts = ["a", "b", "north", "bob"];

    private int _names;

    public T Pick<T>(params IReadOnlyList<T> items)
        => items[random.Next(items.Count)];

    public bool OneIn(int n)
        => random.Next(n) == 0;

    public ParameterExpression Parameter(Type type)
        => Expression.Parameter(
            type,
            (typeof(IRow).IsAssignableFrom(type) ? "r" : IsGrouping(type) ? "g" : GetName(type)) + ++_names);

    /// <summary>A start for the name of a parameter. The names of variables start with "p", so those of parameters don't.</summary>
    public static string GetName(Type type)
        => type.Name[..1].ToLowerInvariant() is var first && first == "p" ? type.Name[..2].ToLowerInvariant() : first;

    public static bool IsGrouping(Type type)
        => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IGrouping<,>);

    /// <summary>Whether there is a predicate for elements of this type.</summary>
    public static bool Supports(Type type)
        => HelpDesk.HasMembers(type) || typeof(IRow).IsAssignableFrom(type) || IsGrouping(type);

    /// <summary>Whether the element is an entity, or a row that a join made.</summary>
    public static bool HasEntities(Type type)
        => HelpDesk.HasMembers(type)
            || typeof(IRow).IsAssignableFrom(type) && type.GetProperties().Any(p => p.Name != nameof(IRow.Values) && HasEntities(p.PropertyType));

    // ---- Values ----

    /// <summary>A mapped scalar, maybe through references. It is nullable when a reference on the way to it is optional.</summary>
    public Expression Scalar(Expression root, params Type[] types)
    {
        if (OneIn(8)
            && InCollection(root).Where(s => types.Length == 0 || types.Contains(s.Type)).ToList() is [_, ..] items)
        {
            return Pick<Expression>(items);
        }

        var values = Scalars(root).Where(s => types.Length == 0 || types.Contains(s.Type)).ToList();
        // The values of the element itself are few among all that can be reached from it, and many bugs need them.
        var own = values.Where(IsOwn).ToList();
        return WriteCasts(Pick(own.Count > 0 && OneIn(2) ? own : values));
    }

    private static bool IsOwn(Expression value)
    {
        var member = (value is UnaryExpression unary ? unary.Operand : value) as MemberExpression;
        var instance = member?.Expression;
        while (instance is MemberExpression { Expression: { } row } && typeof(IRow).IsAssignableFrom(row.Type))
        {
            instance = row;
        }

        return instance is ParameterExpression;
    }

    /// <summary>
    ///     A column of the element itself, or a variable. An array in a query can't hold what is read through a reference, or a value of an
    ///     element of a JSON collection: EF Core writes invalid SQL for most operators on it.
    /// </summary>
    private Expression OwnNumber(Expression root)
    {
        var values = HelpDesk.IsEntity(root.Type) || typeof(IRow).IsAssignableFrom(root.Type)
            ? Scalars(root).Where(s => (s.Type == typeof(int) || s.Type == typeof(int?)) && IsOwn(s)).ToList()
            : [];
        return values.Count > 0 ? ToInt(WriteCasts(Pick(values))) : Variable(random.Next(4), typeof(int));
    }

    public static IEnumerable<Expression> Scalars(Expression root)
        => IsScalar(root.Type) ? [root] : RowValues(root).Concat(
            References(root, isOptional: false, depth: 2).SelectMany(
                r => Members(r.Path)
                    .Where(p => IsScalar(p.PropertyType) && p.Name != nameof(Order.Hidden))
                    .Select(p => r.IsOptional ? MakeNullable(Expression.Property(r.Path, p)) : Expression.Property(r.Path, p))));

    /// <summary>Numbers of items, and values of the first items, of the collections that are stored in JSON.</summary>
    private IEnumerable<Expression> InCollection(Expression root)
    {
        if (IsScalar(root.Type))
        {
            yield break;
        }

        foreach (var (path, isOptional) in References(root, isOptional: false, depth: 1))
        {
            foreach (var property in Members(path).Where(p => IsJsonCollection(p.PropertyType)))
            {
                var collection = Expression.Property(path, property);
                Expression count = property.PropertyType.IsArray
                    ? Expression.ArrayLength(collection)
                    : Expression.Property(collection, "Count");
                // Of a collection that is missing, SQL has no number of items. C# can't be asked, and EF Core gives 0 for a collection of rows.
                if (!isOptional)
                {
                    yield return count;
                }

                // Only a collection that every row has two items of: past the end of a list, C# throws and SQL gives null.
                if (property.Name != nameof(Profile.Marks))
                {
                    continue;
                }

                var index = Expression.Constant(OneIn(3) ? 1 : 0);
                Expression item = property.PropertyType.IsArray
                    ? Expression.ArrayIndex(collection, index)
                    : Expression.Call(collection, "get_Item", [], index);
                if (IsScalar(item.Type))
                {
                    yield return MakeNullable(item);
                }
                else
                {
                    foreach (var value in item.Type.GetProperties().Where(p => IsScalar(p.PropertyType)))
                    {
                        yield return MakeNullable(Expression.Property(item, value));
                    }
                }
            }
        }
    }

    /// <summary>A collection that is stored in a column, so its items have an order.</summary>
    public static bool IsJsonCollection(Type type)
        => IsCollection(type)
            && (type.IsArray ? type.GetElementType()! : type.GetGenericArguments()[0]) is var element
            && !HelpDesk.IsEntity(element)
            && element != typeof(Note);

    public static bool IsCollection(Type type)
        => type.IsArray || type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>);

    /// <summary>
    ///     The properties of a path. For a cast to a derived type, only those that the type itself declares: EF Core reads the others without
    ///     looking at the type.
    /// </summary>
    private static IEnumerable<PropertyInfo> Members(Expression path)
        => path.Type.GetProperties()
            .Where(
                p => path is not UnaryExpression { NodeType: ExpressionType.TypeAs } || p.DeclaringType == path.Type);

    // The paths have "x as T". C# can also write (T)x.
    private Expression WriteCasts(Expression expression)
        => OneIn(2) ? new CastWriter().Visit(expression) : expression;

    private sealed class CastWriter : ExpressionVisitor
    {
        protected override Expression VisitUnary(UnaryExpression node)
            => node.NodeType == ExpressionType.TypeAs
                ? Expression.Convert(Visit(node.Operand), node.Type)
                : base.VisitUnary(node);
    }

    // The values in a row, and in the rows inside of it.
    private static IEnumerable<Expression> RowValues(Expression root)
        => typeof(IRow).IsAssignableFrom(root.Type)
            ? root.Type.GetProperties().Select(p => Expression.Property(root, p))
                .SelectMany(p => IsScalar(p.Type) ? [p] : RowValues(p))
            : [];

    /// <summary>An entity that can be reached from the element, which can be missing.</summary>
    /// <summary>A complex value that can be reached from the element, or null when there is none.</summary>
    public Expression? Complex(Expression root)
        => References(root, isOptional: false, depth: 2).Select(r => r.Path).Where(p => HelpDesk.IsComplex(p.Type)).ToList() is [_, ..] values
            ? WriteCasts(Pick<Expression>(values))
            : null;

    public Expression Entity(Expression root)
        => WriteCasts(Pick(References(root, isOptional: false, depth: 2).Select(r => r.Path).Where(p => p is not UnaryExpression).ToList()));

    public Expression Int(Expression root, int depth)
    {
        if (depth > 0 && OneIn(6))
        {
            return Subquery(root, typeof(int));
        }

        if (depth > 0 && OneIn(12) && SetOfCollections(root) is { } set)
        {
            return set;
        }

        if (depth > 0 && OneIn(12) && AggregateOfList(root) is { } aggregate)
        {
            return aggregate;
        }

        var collection = Collection(root);
        return random.Next(collection == null ? 3 : 6) switch
        {
            2 when depth > 0 => Expression.Condition(Bool(root, depth - 1), SimpleInt(), Expression.Constant(random.Next(3))),
            3 => Call("Count", [Element(collection!)], collection!),
            4 when HasNumbers(collection!) => Call("Sum", collection!, x => ToInt(Scalar(x, typeof(int), typeof(int?)))),
            5 when depth > 0 => Call("Count", collection!, x => Bool(x, depth - 1)),
            _ => SimpleInt()
        };

        Expression SimpleInt()
            => ToInt(Scalar(root, typeof(int), typeof(int?)));
    }

    public Expression NullableInt(Expression root)
        => OneIn(6) ? Subquery(root, typeof(int?))
            : Collection(root) is { } collection && HasNumbers(collection) && OneIn(3)
            ? Call(Pick("Max", "Min"), collection, x => MakeNullable(Scalar(x, typeof(int), typeof(int?))))
            : MakeNullable(Scalar(root, typeof(int), typeof(int?)));

    private static bool HasNumbers(Expression collection)
    {
        var item = Expression.Parameter(Element(collection));
        return Scalars(item).Any(s => s.Type == typeof(int) || s.Type == typeof(int?));
    }

    // ---- Predicates ----

    public Expression Bool(Expression root, int depth)
    {
        if (IsGrouping(root.Type))
        {
            return Compare(Call("Count", [Element(root)], root));
        }

        if (!HasEntities(root.Type))
        {
            return Scalars(root).Any() ? Compare(Scalar(root)) : Expression.Constant(true);
        }

        if (depth > 0 && OneIn(6))
        {
            return Subquery(root, typeof(bool));
        }

        if (depth > 0 && OneIn(10) && OverList(root) is { } overList)
        {
            return overList;
        }

        var collection = Collection(root);
        switch (random.Next(13))
        {
            case 3 when References(root, isOptional: false, depth: 2).Where(r => r.IsOptional && r.Path is not UnaryExpression)
                .Select(r => r.Path).ToList() is [_, ..] optional:
                var reference = WriteCasts(Pick<Expression>(optional));
                return Expression.MakeBinary(
                    Pick(ExpressionType.Equal, ExpressionType.NotEqual), reference, Expression.Constant(null, reference.Type));
            case 11 when TypeTest(root) is { } typeTest:
                return typeTest;
            case 12 when CompareReferences(root) is { } comparison:
                return comparison;
            case 4 when collection != null:
                return Call("Any", [Element(collection)], collection);
            case 5 or 6 when collection != null && depth > 0:
                if (IsScalar(Element(collection)) && OneIn(2))
                {
                    var type = Nullable.GetUnderlyingType(Element(collection)) ?? Element(collection);
                    var outer = Scalars(root)
                        .Where(s => (Nullable.GetUnderlyingType(s.Type) ?? s.Type) == type && s.Type != typeof(Channel)).ToList();
                    if (outer.Count > 0)
                    {
                        var value = Pick(outer);
                        return OneIn(2) && value.Type == Element(collection)
                            ? Call("Contains", [value.Type], collection, value)
                            : Call(Pick("Any", "All"), collection, x => AreEqual(x, value));
                    }
                }

                return Call(Pick("Any", "All"), collection, x => Bool(x, depth - 1));
            case 7:
                return Compare(Int(root, depth));
            case 8 when depth > 0:
                return Expression.MakeBinary(
                    Pick(ExpressionType.AndAlso, ExpressionType.OrElse), Bool(root, depth - 1), Bool(root, depth - 1));
            case 9 when depth > 0:
                return VariableCondition(root, depth);
            case 10 when depth > 0:
                var valueType = Pick(typeof(int), typeof(string));
                return InList(Expression.Condition(Bool(root, depth - 1), Constant(valueType), Constant(valueType)));
            default:
                return Compare(Scalar(root));
        }
    }

    /// <summary>Asks for the type of an entity that is in a hierarchy. Returns null when there is no such entity.</summary>
    public Expression? TypeTest(Expression root)
    {
        var references = References(root, isOptional: false, depth: 2)
            .Where(r => r.Path is not UnaryExpression && HelpDesk.GetDerivedTypes(r.Path.Type).Count > 0).ToList();
        if (references.Count == 0)
        {
            return null;
        }

        var (path, isOptional) = Pick(references);
        var type = Pick(HelpDesk.GetDerivedTypes(path.Type));
        switch (random.Next(2))
        {
            // On an entity that is missing, C# would fail.
            case 0 when !isOptional && !path.Type.IsAbstract:
                // In a TPT hierarchy, EF Core doesn't find the entities whose exact type is the root.
                var exact = Pick<Type>([.. HelpDesk.GetDerivedTypes(path.Type), .. path.Type == typeof(Party) ? [] : new[] { path.Type }]);
                return Expression.MakeBinary(
                    Pick(ExpressionType.Equal, ExpressionType.NotEqual),
                    Expression.Call(path, typeof(object).GetMethod(nameof(GetType))!),
                    Expression.Constant(exact, typeof(Type)));
            default:
                return Expression.TypeIs(path, type);
        }
    }

    private Expression? CompareReferences(Expression root)
    {
        // Owned values are compared by the key of their owner, which C# can't do.
        var references = References(root, isOptional: false, depth: 2).Select(r => r.Path)
            .Where(p => p is not UnaryExpression && !HelpDesk.IsOwned(p.Type)).ToList();
        var complex = references.Where(p => p.Type == typeof(Address) || p.Type == typeof(Geo) || p.Type == typeof(Profile)).ToList();
        if (complex.Count > 0 && OneIn(3))
        {
            // With a value from a variable, which EF Core has to take apart.
            var value = Pick(complex);
            object? other = value.Type == typeof(Profile)
                ? OneIn(4) ? null : Data.CreateProfile(random.Next(8))
                : value.Type == typeof(Geo)
                ? OneIn(4) ? null : new Geo { Lat = random.Next(3), Lon = OneIn(2) ? null : random.Next(2) }
                : OneIn(4) ? null : new Address
                {
                    City = Pick("a", "b"), Zip = random.Next(4), Street = OneIn(3) ? null : "a",
                    Geo = OneIn(2) ? null : new Geo { Lat = random.Next(3), Lon = OneIn(2) ? null : random.Next(2) }
                };
            return Expression.MakeBinary(Pick(ExpressionType.Equal, ExpressionType.NotEqual), value, Variable(other, value.Type));
        }

        var pairs = (from first in references
                     from second in references
                     where first != second && first.Type.IsAssignableFrom(second.Type)
                     select (first, second)).ToList();
        if (pairs.Count == 0)
        {
            return null;
        }

        var (left, right) = Pick(pairs);
        return Expression.MakeBinary(Pick(ExpressionType.Equal, ExpressionType.NotEqual), left, right);
    }

    /// <summary>Compares a value with constants or variables, in one of the ways that C# has for it.</summary>
    public Expression Compare(Expression value)
    {
        var type = Nullable.GetUnderlyingType(value.Type) ?? value.Type;
        if (type == typeof(bool))
        {
            return value.Type != typeof(bool) ? Expression.Equal(value, Expression.Constant(OneIn(2), typeof(bool?)))
                : OneIn(2) ? value : Expression.Not(value);
        }

        if (value.Type == typeof(int) && OneIn(3))
        {
            return Expression.MakeBinary(Pick(ExpressionType.LessThan, ExpressionType.GreaterThan), value, Constant(type));
        }

        return Equality(value);
    }

    public Expression Equality(Expression value)
    {
        var type = Nullable.GetUnderlyingType(value.Type) ?? value.Type;
        var canBeNull = value.Type != type || type == typeof(string);
        switch (random.Next(6))
        {
            case 0:
                var array = Expression.NewArrayInit(value.Type, List());
                return Call("Contains", [value.Type], array, value);
            case 1:
                return InList(value);
            case 2 when type.IsEnum && !canBeNull:
                return Expression.Call(value, typeof(object).GetMethod(nameof(Equals), [typeof(object)])!, Expression.Convert(Constant(type), typeof(object)));
            case 2 when !canBeNull || type == typeof(string):
                return Expression.Call(value, type.GetMethod(nameof(Equals), [type])!, Constant(type));
            case 3 when canBeNull:
                return Expression.MakeBinary(
                    Pick(ExpressionType.Equal, ExpressionType.NotEqual), value, Expression.Constant(null, value.Type));
            default:
                return Expression.MakeBinary(Pick(ExpressionType.Equal, ExpressionType.Equal, ExpressionType.NotEqual), Operand(value), Operand(Constant(type)));
        }

        // The compiler compares enums as integers, and folds the conversion of a constant.
        Expression Operand(Expression operand)
        {
            if (type.IsEnum)
            {
                operand = operand is ConstantExpression { Value: { } enumValue }
                    ? Expression.Constant((int)enumValue)
                    : Expression.Convert(operand, operand.Type == type ? typeof(int) : typeof(int?));
            }

            return canBeNull ? MakeNullable(operand) : operand;
        }

        // Values of the same element, which EF Core can't tell apart from the others in the list.
        List<Expression> Columns()
        {
            var root = value;
            while (root is UnaryExpression or MemberExpression { Expression: not null })
            {
                root = root is UnaryExpression unary ? unary.Operand : ((MemberExpression)root).Expression!;
            }

            return root is ParameterExpression && type != typeof(Channel)
                ? Scalars(root).Where(s => s.Type == type || s.Type == value.Type).ToList()
                : [];
        }

        IEnumerable<Expression> List()
        {
            for (var i = 0; i < 2; i++)
            {
                var item = canBeNull && OneIn(5) ? Expression.Constant(null, value.Type)
                    : OneIn(5) ? Variable(Value(type), type)
                    : OneIn(5) && Columns() is [_, ..] columns ? Pick(columns)
                    : Constant(type);
                yield return item.Type == value.Type ? item : Expression.Convert(item, value.Type);
            }
        }
    }

    // Part of the condition uses only variables, so EF Core can evaluate that part before it runs the query.
    private Expression VariableCondition(Expression root, int depth)
    {
        switch (random.Next(4))
        {
            case 0:
                return Expression.OrElse(Variable(OneIn(2), typeof(bool)), Bool(root, depth - 1));
            case 1:
                return Expression.Condition(Variable(OneIn(2), typeof(bool)), Bool(root, depth - 1), Bool(root, depth - 1));
            default:
                var value = MakeNullable(Scalar(root, typeof(int), typeof(int?), typeof(string)));
                var type = Nullable.GetUnderlyingType(value.Type) ?? value.Type;
                var variable = Variable(OneIn(2) ? null : Value(type), value.Type);
                return Expression.OrElse(
                    Expression.Equal(variable, Expression.Constant(null, value.Type)), Expression.Equal(value, variable));
        }
    }

    // ---- Variables ----

    public static Expression Variable(object? value, Type type)
        => Expression.Property(
            Expression.Constant(Activator.CreateInstance(typeof(Box<>).MakeGenericType(type), [value])), nameof(Box<>.Value));

    public static bool IsVariable(Expression expression)
        => expression is MemberExpression { Expression: ConstantExpression };

    /// <summary>Whether the value is in a new list.</summary>
    public Expression InList(Expression value)
    {
        var list = List(value.Type);
        if (OneIn(6))
        {
            list = Mark(list);
        }

        // C# has another Any for immutable arrays, which EF Core doesn't know.
        return OneIn(5) && GetListKind(list.Type) != ListKind.ImmutableArray ? Any() : Contains(list, value);

        Expression Any()
        {
            var item = Parameter(value.Type);
            return Call("Any", [value.Type], list, Expression.Lambda(AreEqual(item, value), item));
        }
    }

    /// <summary>Compares two values that aren't constants with ==. One of them can have the nullable type.</summary>
    public static Expression AreEqual(Expression left, Expression right)
    {
        var isNullable = Nullable.GetUnderlyingType(left.Type) != null || Nullable.GetUnderlyingType(right.Type) != null;
        return Expression.Equal(Operand(left), Operand(right));

        // The compiler compares enums as integers, with one conversion.
        Expression Operand(Expression operand)
            => (Nullable.GetUnderlyingType(operand.Type) ?? operand.Type).IsEnum
                ? Expression.Convert(operand, isNullable ? typeof(int?) : typeof(int))
                : isNullable ? MakeNullable(operand) : operand;
    }

    /// <summary>A variable with a list: of any kind, empty, with a value twice, with a null, or very long.</summary>
    public Expression List(Type element)
    {
        var type = Nullable.GetUnderlyingType(element) ?? element;
        Array values;
        if (type == typeof(int) && OneIn(8))
        {
            values = element == type
                ? Enumerable.Range(0, LongList).ToArray()
                : Enumerable.Range(0, LongList).Select(i => (int?)i).ToArray();
        }
        else
        {
            values = Array.CreateInstance(element, random.Next(4));
            for (var i = 0; i < values.Length; i++)
            {
                values.SetValue(i == 2 ? values.GetValue(0) : Value(type), i);
            }

            if (values.Length > 0 && (element != type || type == typeof(string)) && OneIn(2))
            {
                values.SetValue(null, values.Length - 1);
            }
        }

        return ListVariable(Pick(Enum.GetValues<ListKind>()), values);
    }

    public static Expression ListVariable(ListKind kind, Array values)
        => (Expression)typeof(Expressions).GetMethod(nameof(CreateList), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(values.GetType().GetElementType()!).Invoke(null, [kind, values])!;

    private static Expression CreateList<T>(ListKind kind, T[] values)
        => kind switch
        {
            ListKind.Array => Variable(values, typeof(T[])),
            ListKind.List => Variable(values.ToList(), typeof(List<T>)),
            ListKind.Enumerable => Variable(values.Select(v => v), typeof(IEnumerable<T>)),
            ListKind.HashSet => Variable(values.ToHashSet(), typeof(HashSet<T>)),
            ListKind.Collection => Variable(values.ToList(), typeof(ICollection<T>)),
            ListKind.ListInterface => Variable(values.ToList(), typeof(IList<T>)),
            ListKind.ReadOnlyList => Variable(values.ToList(), typeof(IReadOnlyList<T>)),
            ListKind.ReadOnlyCollection => Variable(values.ToList(), typeof(IReadOnlyCollection<T>)),
            ListKind.ImmutableList => Variable(values.ToImmutableList(), typeof(ImmutableList<T>)),
            ListKind.ImmutableHashSet => Variable(values.ToImmutableHashSet(), typeof(ImmutableHashSet<T>)),
            ListKind.ReadOnlyWrapper => Variable(values.ToList().AsReadOnly(), typeof(ReadOnlyCollection<T>)),
            _ => Variable(values.ToImmutableArray(), typeof(ImmutableArray<T>))
        };

    /// <summary>Returns null when the type isn't one for a list of values.</summary>
    public static ListKind? GetListKind(Type type)
        => type.IsArray ? ListKind.Array
            : !type.IsGenericType ? null
            : type.GetGenericTypeDefinition() is var definition && definition == typeof(List<>) ? ListKind.List
            : definition == typeof(IEnumerable<>) ? ListKind.Enumerable
            : definition == typeof(ImmutableArray<>) ? ListKind.ImmutableArray
            : definition == typeof(HashSet<>) ? ListKind.HashSet
            : definition == typeof(ICollection<>) ? ListKind.Collection
            : definition == typeof(IList<>) ? ListKind.ListInterface
            : definition == typeof(IReadOnlyList<>) ? ListKind.ReadOnlyList
            : definition == typeof(IReadOnlyCollection<>) ? ListKind.ReadOnlyCollection
            : definition == typeof(ImmutableList<>) ? ListKind.ImmutableList
            : definition == typeof(ImmutableHashSet<>) ? ListKind.ImmutableHashSet
            : definition == typeof(ReadOnlyCollection<>) ? ListKind.ReadOnlyWrapper
            : null;

    // The method that C# picks: the one of the type when it has one.
    public static Expression Contains(Expression list, Expression value)
        => GetListKind(list.Type) switch
        {
            ListKind.Array or ListKind.Enumerable or ListKind.ReadOnlyList or ListKind.ReadOnlyCollection
                => Call("Contains", [value.Type], list, value),
            ListKind.ListInterface
                => Expression.Call(list, typeof(ICollection<>).MakeGenericType(value.Type).GetMethod("Contains", [value.Type])!, value),
            _ => Expression.Call(list, list.Type.GetMethod("Contains", [value.Type])!, value)
        };

    /// <summary>Asks EF Core to send the value as a constant or as a parameter.</summary>
    public Expression Mark(Expression value)
        => Expression.Call(
            typeof(Values), value is ConstantExpression ? nameof(Values.AsParameter) : Pick(nameof(Values.AsConstant), nameof(Values.AsParameter)),
            [value.Type], value);

    // ---- Other tables ----

    /// <summary>
    ///     A subquery on another table, with a condition that compares a value of its rows with one of the element, or with the key of the
    ///     group. The type is that of the result: int, int? or bool.
    /// </summary>
    public Expression Subquery(Expression root, Type type)
    {
        var table = Expression.Call(typeof(Tables), nameof(Tables.All), [Pick(HelpDesk.OtherTypes)]);
        if (type == typeof(int))
        {
            return Call("Count", table, Matches);
        }

        if (type == typeof(bool))
        {
            return Call("Any", table, Matches);
        }

        var rows = Call("Where", table, Matches);
        return OneIn(2)
            ? Call(Pick("Max", "Min"), rows, NullableScalar)
            : Call("FirstOrDefault", [typeof(int?)], Call("Select", Call("OrderBy", rows, r => Expression.Property(r, "Id")), NullableScalar));

        Expression NullableScalar(ParameterExpression row)
            => MakeNullable(Scalar(row, typeof(int), typeof(int?)));

        Expression Matches(ParameterExpression row)
            => Match(row, root);
    }

    // A condition that compares a value of the row with a value of the outer element.
    private Expression Match(Expression row, Expression root)
    {
        var pairs = GetPairs(row, root);
        if (pairs.Count == 0)
        {
            return Compare(Scalar(row));
        }

        var (left, right) = Pick(pairs);
        return OneIn(4) ? Expression.AndAlso(AreEqual(left, right), Compare(Scalar(row))) : AreEqual(left, right);
    }

    private static List<(Expression Inner, Expression Outer)> GetPairs(Expression row, Expression root)
    {
        return (from inner in Scalars(row).Where(CanMatch)
                from outer in OuterValues().Where(CanMatch)
                where (Nullable.GetUnderlyingType(inner.Type) ?? inner.Type) == (Nullable.GetUnderlyingType(outer.Type) ?? outer.Type)
                select (inner, outer)).ToList();

        IEnumerable<Expression> OuterValues()
        {
            if (!IsGrouping(root.Type))
            {
                return Scalars(root);
            }

            var key = Expression.Property(root, "Key");
            return IsScalar(key.Type) ? [key] : typeof(IRow).IsAssignableFrom(key.Type) ? Scalars(key) : [];
        }

        // EF Core doesn't support comparing two columns that are stored in different ways.
        static bool CanMatch(Expression value)
            => (Nullable.GetUnderlyingType(value.Type) ?? value.Type) is var t && t != typeof(bool) && t != typeof(Channel);
    }

    // ---- Joins ----

    /// <summary>A join of any kind to elements of this type.</summary>
    public Step Join(Type type)
    {
        var element = Parameter(type);
        if (OneIn(8))
        {
            // To a list of values. An immutable array would need a cast.
            var kind = Pick(ListKind.Array, ListKind.List, ListKind.Enumerable);
            var values = Enumerable.Range(0, OneIn(6) ? LongList : random.Next(4)).Select(i => i < 2 ? random.Next(4) : i).ToArray();
            var item = Parameter(typeof(int));
            return new Step(
                "Join",
                [
                    ListVariable(kind, values), Expression.Lambda(ToInt(Scalar(element, typeof(int), typeof(int?))), element),
                    Expression.Lambda(item, item)
                ]);
        }

        Expression table = Expression.Call(typeof(Tables), nameof(Tables.All), [Pick(HelpDesk.OtherTypes)]);
        if (OneIn(2))
        {
            var row = Parameter(Element(table));
            var (inner, outer) = Pick(GetPairs(row, element));
            if (inner.Type != outer.Type)
            {
                (inner, outer) = (MakeNullable(inner), MakeNullable(outer));
            }

            return new Step(
                Pick("Join", "LeftJoin", "GroupJoin"),
                [
                    OneIn(4) ? Call("Where", table, r => Bool(r, 1)) : table, Expression.Lambda(outer, element), Expression.Lambda(inner, row)
                ]);
        }

        var collection = Collection(element) is { } navigation && !OneIn(3)
            ? OneIn(3) ? Call("Where", navigation, x => Bool(x, 1)) : navigation
            : Call("Where", table, r => Match(r, element));
        if (OneIn(3))
        {
            collection = Call("Select", collection, x => Scalar(x));
        }

        return new Step("SelectMany", [Expression.Lambda(OneIn(2) ? DefaultIfEmpty(collection) : collection, element)]);
    }

    // ---- Loading ----

    /// <summary>An Include, maybe followed by ThenInclude. Empty when the type has no navigations.</summary>
    public IReadOnlyList<Step> Include(Type type)
    {
        var steps = new List<Step>();
        var visited = new HashSet<Type> { Root(type) };
        for (var method = "Include"; steps.Count < 3; method = "ThenInclude")
        {
            var navigations = Navigations(Parameter(type)).Where(n => !visited.Contains(Root(Target(n.Member.Type)))).ToList();
            if (navigations.Count == 0)
            {
                break;
            }

            var (member, parameter) = Pick(navigations);
            var body = (Expression)member;
            if (Target(member.Type) is var target && target != member.Type && OneIn(3))
            {
                // A filtered include.
                if (OneIn(2))
                {
                    body = Call("Where", body, x => Bool(x, 1));
                }

                if (OneIn(2))
                {
                    body = Call(Pick("OrderBy", "OrderByDescending"), body, x => Expression.Property(x, "Id"));
                    if (OneIn(2))
                    {
                        body = Expression.Call(typeof(Enumerable), Pick("Skip", "Take"), [target], body, Expression.Constant(Pick(1, 2)));
                    }
                }
            }

            var lambda = Expression.Lambda(body, parameter);
            steps.Add(new Step(method, [lambda]));
            type = Target(member.Type);
            visited.Add(Root(type));
            if (OneIn(2))
            {
                break;
            }
        }

        return steps;

        static Type Target(Type navigation)
            => navigation.IsGenericType ? navigation.GetGenericArguments()[0] : navigation;

        static Type Root(Type entity)
            => entity.BaseType is { } parent && HelpDesk.IsEntity(parent) ? Root(parent) : entity;
    }

    // The navigations of an entity, those of derived types through a cast.
    private static IEnumerable<(MemberExpression Member, ParameterExpression Parameter)> Navigations(ParameterExpression element)
    {
        var instances = HelpDesk.GetDerivedTypes(element.Type).Select(t => (Expression)Expression.Convert(element, t)).Prepend(element);
        return from instance in instances
               from property in instance.Type.GetProperties()
               where instance == element || property.DeclaringType == instance.Type
               let target = property.PropertyType.IsGenericType ? property.PropertyType.GetGenericArguments()[0] : property.PropertyType
               where HelpDesk.IsEntity(target)
               select (Expression.Property(instance, property), element);
    }

    /// <summary>A collection to project, or null when the element has none.</summary>
    public Expression? ProjectedCollection(Expression root)
    {
        if (Collection(root) is not { } collection)
        {
            return null;
        }

        var type = Element(collection);
        if (OneIn(3))
        {
            collection = Call("Where", collection, x => Bool(x, 1));
        }

        // EF Core doesn't order payments by id by itself, as they come from two tables, so their order is left open.
        if (type.GetProperty("Id") != null && (typeof(Payment).IsAssignableFrom(type) || OneIn(3)))
        {
            collection = Call(Pick("OrderBy", "OrderByDescending"), collection, x => Expression.Property(x, "Id"));
            if (OneIn(2))
            {
                collection = Expression.Call(
                    typeof(Enumerable), Pick("Skip", "Take"), [type], collection, Expression.Constant(Pick(1, 2)));
            }
        }

        if (!IsScalar(type) && OneIn(3))
        {
            collection = Call("Select", collection, x => Scalar(x));
        }

        return Expression.Call(typeof(Enumerable), "ToList", [Element(collection)], collection);
    }

    /// <summary>The count of two collections put together as sets.</summary>
    private Expression? SetOfCollections(Expression root)
    {
        if (Collection(root) is not { } collection)
        {
            return null;
        }

        var operation = Pick("Union", "Concat", "Except", "Intersect");
        var first = Call("Where", collection, x => Bool(x, 1));
        var second = OneIn(2) ? Call("Where", collection, x => Bool(x, 1)) : collection;
        if (OneIn(2) && !IsScalar(Element(collection)) && Scalars(Parameter(Element(collection))).Any())
        {
            // Of values, where duplicates count.
            var item = Parameter(Element(collection));
            var value = Expression.Lambda(Scalar(item), item);
            Types(out var types, value);
            first = Expression.Call(typeof(Enumerable), "Select", types, first, value);
            second = Expression.Call(typeof(Enumerable), "Select", types, second, value);
        }

        var type = Element(first);
        var set = Expression.Call(typeof(Enumerable), operation, [type], first, second);
        return Expression.Call(typeof(Enumerable), "Count", [type], set);

        static void Types(out Type[] types, LambdaExpression lambda)
            => types = [lambda.Parameters[0].Type, lambda.ReturnType];
    }

    // ---- Lists and inline arrays ----

    /// <summary>A variable with a list of numbers, or an array that is written in the query.</summary>
    private Expression Numbers(Expression root)
    {
        if (OneIn(2))
        {
            return List(OneIn(3) ? typeof(int?) : typeof(int));
        }

        var type = OneIn(3) ? typeof(int?) : typeof(int);
        // Two or more: on SQLite, Max of one value is the aggregate function, which fails.
        var items = Enumerable.Range(0, 2 + random.Next(2)).Select(
            i => (Expression)(i > 0 && OneIn(2) ? Constant(typeof(int)) : OneIn(4) ? Variable(random.Next(4), typeof(int)) : OwnNumber(root)));
        return Expression.NewArrayInit(type, items.Select(i => type == typeof(int) ? i : MakeNullable(i)));
    }

    // All, Any or Contains, with a condition on the items.
    private Expression? OverList(Expression root)
    {
        if (!Scalars(root).Any(s => s.Type == typeof(int) || s.Type == typeof(int?)))
        {
            return null;
        }

        var list = Numbers(root);
        // C# has other methods of these names for immutable arrays, which EF Core doesn't know.
        if (GetListKind(list.Type) == ListKind.ImmutableArray)
        {
            return null;
        }

        var item = Parameter(Element(list));
        var value = list is NewArrayExpression ? OwnNumber(root) : Scalar(root, typeof(int), typeof(int?));
        var type = Nullable.GetUnderlyingType(item.Type) != null || Nullable.GetUnderlyingType(value.Type) != null;
        var (left, right) = type ? (MakeNullable(item), MakeNullable(value)) : ((Expression)item, value);
        // Values that can be null are only compared with == and !=.
        var condition = Expression.MakeBinary(
            type ? Pick(ExpressionType.Equal, ExpressionType.NotEqual)
                : Pick(ExpressionType.Equal, ExpressionType.NotEqual, ExpressionType.LessThan, ExpressionType.GreaterThan),
            left, right);
        return Call(Pick("Any", "All"), [item.Type], list, Expression.Lambda(condition, item));
    }

    private Expression? AggregateOfList(Expression root)
    {
        if (!Scalars(root).Any(s => s.Type == typeof(int) || s.Type == typeof(int?)))
        {
            return null;
        }

        var list = Numbers(root);
        if (GetListKind(list.Type) == ListKind.ImmutableArray)
        {
            return null;
        }

        var element = Element(list);
        var item = Parameter(element);
        switch (random.Next(3))
        {
            case 0:
                var isNullable = element != typeof(int);
                var value = list is NewArrayExpression ? OwnNumber(root) : ToInt(Scalar(root, typeof(int), typeof(int?)));
                var condition = Expression.Equal(item, isNullable ? MakeNullable(value) : value);
                return Call("Count", [element], list, Expression.Lambda(condition, item));
            default:
                // Of an empty list, C# has no Max or Min of numbers, and null of numbers with null.
                // A variable can have an empty list.
                var method = element != typeof(int) || list is NewArrayExpression ? Pick("Max", "Min", "Sum") : "Sum";
                var call = Expression.Call(
                    GetOperators(list), method, Type.EmptyTypes, element == typeof(int) ? Expression.Convert(list, typeof(IEnumerable<int>)) : Expression.Convert(list, typeof(IEnumerable<int?>)));
                return ToInt(call);
        }
    }

    public static Expression DefaultIfEmpty(Expression source)
        => Call("DefaultIfEmpty", [Element(source)], source);

    // ---- Aggregates ----

    public Expression Aggregate(ParameterExpression grouping)
    {
        if (OneIn(6))
        {
            return Subquery(grouping, Pick(typeof(int), typeof(int?), typeof(bool)));
        }

        Expression source = OneIn(4) ? Call("Where", grouping, t => Bool(t, 1)) : grouping;
        switch (random.Next(11))
        {
            case 0:
                return Call("Count", [Element(source)], source);
            case 1 or 2:
                return Call("Count", source, t => Bool(t, 1));
            case 3:
                return Call("Any", source, t => Bool(t, 1));
            case 4:
                return Call("All", source, t => Bool(t, 1));
            case 5:
                return Call("Sum", source, t => Int(t, 1));
            case 6:
                return Call("Sum", source, t => Expression.Condition(Bool(t, 1), Expression.Constant(1), Expression.Constant(0)));
            case 7 or 8:
                return Call(Pick("Max", "Min", "Average"), source, NullableInt);
            case 9:
                var values = Call("Select", source, t => Scalar(t));
                Type[] type = [values.Type.GetGenericArguments()[0]];
                return Call("Count", type, Call("Distinct", type, values));
            case 10 when !HelpDesk.IsEntity(Element(source)):
                // There is no single value to order the rows of a join by.
                return Call("Sum", source, NullableInt);
            default:
                var ordered = Call("OrderBy", source, t => Expression.Property(t, nameof(Ticket.Id)));
                return Call("FirstOrDefault", [typeof(int?)], Call("Select", ordered, NullableInt));
        }
    }

    // ---- Helpers ----

    public static bool IsScalar(Type type)
        => (Nullable.GetUnderlyingType(type) ?? type) is var t && (t.IsPrimitive || t.IsEnum || t == typeof(string));

    public static Expression MakeNullable(Expression expression)
        => expression.Type.IsValueType && Nullable.GetUnderlyingType(expression.Type) == null
            ? Expression.Convert(expression, typeof(Nullable<>).MakeGenericType(expression.Type))
            : expression;

    private static Expression ToInt(Expression expression)
        => expression.Type == typeof(int) ? expression : Expression.Coalesce(expression, Expression.Constant(-1));

    /// <summary>The entities that can be reached: the root itself or the ones in a row, and what they refer to.</summary>
    private static IEnumerable<(Expression Path, bool IsOptional)> References(Expression root, bool isOptional, int depth)
    {
        var isRow = typeof(IRow).IsAssignableFrom(root.Type);
        if (!isRow)
        {
            yield return (root, isOptional);
        }

        if (depth > 0 || isRow)
        {
            foreach (var property in Members(root)
                         .Where(p => HelpDesk.HasMembers(p.PropertyType) || isRow && typeof(IRow).IsAssignableFrom(p.PropertyType)))
            {
                foreach (var nested in References(
                             Expression.Property(root, property), isOptional || IsOptional(property), isRow ? depth : depth - 1))
                {
                    yield return nested;
                }
            }
        }

        if (!isRow && root is not UnaryExpression)
        {
            foreach (var derived in HelpDesk.GetDerivedTypes(root.Type))
            {
                foreach (var nested in References(Expression.TypeAs(root, derived), isOptional: true, depth))
                {
                    yield return nested;
                }
            }
        }
    }

    /// <summary>
    ///     Whether an entity can be missing: the inner side of a left join, an optional reference, a cast to a derived type, or anything that
    ///     is read from one.
    /// </summary>
    public static bool IsOptional(Expression path)
        => path switch
        {
            UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.TypeAs, Operand: var operand }
                when HelpDesk.IsEntity(path.Type) && HelpDesk.IsEntity(operand.Type)
                => path.Type.IsSubclassOf(operand.Type) || IsOptional(operand),
            MemberExpression { Expression: { } instance, Member: PropertyInfo property }
                => HelpDesk.HasMembers(property.PropertyType) && (IsOptional(property) || IsOptional(instance)),
            MethodCallExpression { Method.Name: "get_Item" } or BinaryExpression { NodeType: ExpressionType.ArrayIndex } => true,
            _ => false
        };

    private static bool IsOptional(PropertyInfo property)
        => property.DeclaringType is { IsGenericType: true } type
            ? type.GetGenericTypeDefinition() == typeof(OptionalRow<,>) && property.Name == nameof(OptionalRow<,>.B)
            // NullabilityInfoContext can't be shared between threads.
            : OptionalReferences.GetOrAdd(property, p => new NullabilityInfoContext().Create(p).ReadState == NullabilityState.Nullable);

    private Expression? Collection(Expression root)
    {
        var collections = References(root, isOptional: false, depth: 1).SelectMany(
            r => Members(r.Path)
                .Where(p => IsCollection(p.PropertyType) && !(r.IsOptional && IsJsonCollection(p.PropertyType)))
                .Select(p => (Expression)Expression.Property(r.Path, p))).ToList();
        if (collections.Count == 0)
        {
            return null;
        }

        var collection = WriteCasts(Pick(collections));
        var derived = HelpDesk.GetDerivedTypes(Element(collection));
        return derived.Count > 0 && OneIn(4) ? Call("OfType", [Pick(derived)], collection) : collection;
    }

    private object Value(Type type)
        => type.IsEnum ? Pick(Enum.GetValues(type).Cast<object>().ToList())
            : type == typeof(string) ? Pick(Texts)
            : Convert.ChangeType(random.Next(4), type);

    private Expression Constant(Type type)
        => Expression.Constant(Value(type), type);

    public static Type Element(Expression sequence)
        => sequence.Type == typeof(string) || !typeof(IEnumerable).IsAssignableFrom(sequence.Type) ? throw new ArgumentException($"{sequence} has no elements.")
            : sequence.Type.IsArray ? sequence.Type.GetElementType()! : sequence.Type.GetGenericArguments()[^1];

    private static Expression Call(string method, Type[] types, params Expression[] arguments)
        => Expression.Call(GetOperators(arguments[0]), method, types, arguments);

    // On a table, the compiler takes the operators for queries.
    private static Type GetOperators(Expression source)
        => typeof(IQueryable).IsAssignableFrom(source.Type) ? typeof(Queryable) : typeof(Enumerable);

    private Expression Call(string method, Expression source, Func<ParameterExpression, Expression> body)
    {
        var parameter = Parameter(Element(source));
        var lambda = Expression.Lambda(body(parameter), parameter);
        Type[] types = method is "Select" or "OrderBy" or "OrderByDescending" || method is "Max" or "Min" && source.Type.IsAssignableTo(typeof(IQueryable)) ? [parameter.Type, lambda.ReturnType] : [parameter.Type];
        return Expression.Call(GetOperators(source), method, types, source, lambda);
    }
}
