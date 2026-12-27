// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Linq.Expressions;

namespace Microsoft.EntityFrameworkCore.QueryVariants;

/// <summary>
///     One LINQ operator. The arguments are the ones after the source. Joins don't have their last argument, because the result is always a row
///     with the outer and the inner element. A <c>GroupJoin</c> is one step together with the <c>SelectMany</c> and <c>DefaultIfEmpty</c> that
///     make it a left join.
/// </summary>
public record Step(string Method, IReadOnlyList<Expression> Arguments, Type? TypeArgument = null)
{
    /// <summary>The lambda on the elements, when there is only one.</summary>
    public LambdaExpression? Lambda
        => Arguments is [LambdaExpression lambda] ? lambda : null;

    public bool IsOrdering
        => Method is "OrderBy" or "OrderByDescending" or "ThenBy" or "ThenByDescending";

    /// <summary>The argument is the other query.</summary>
    public bool IsSetOperation
        => Method is "Union" or "Concat" or "Except" or "Intersect";

    public bool IsInclude
        => Method is "Include" or "ThenInclude";

    /// <summary>The arguments are the inner source, and the keys of the outer and the inner element.</summary>
    public bool IsKeyJoin
        => Method is "Join" or "LeftJoin" or "GroupJoin";

    /// <summary>The type of what is joined to each element.</summary>
    public Type? InnerType
        => IsKeyJoin ? Expressions.Element(Arguments[0])
            : Method == "SelectMany" ? Expressions.Element(Lambda!.Body)
            : null;

    /// <summary>Whether an element without a match gives a row too. A missing value is 0, but a missing entity is null.</summary>
    public bool IsLeftJoin
        => Method is "LeftJoin" or "GroupJoin" || Method == "SelectMany" && Lambda!.Body is MethodCallExpression { Method.Name: "DefaultIfEmpty" };

    public Type GetResultType(Type element)
        => Method switch
        {
            "OfType" => TypeArgument!,
            "Select" => Lambda!.ReturnType,
            "GroupBy" => typeof(IGrouping<,>).MakeGenericType(Lambda!.ReturnType, element),
            _ when InnerType is { } inner => GetRowDefinition(inner).MakeGenericType(element, inner),
            _ => element
        };

    private Type GetRowDefinition(Type inner)
        => IsLeftJoin && HelpDesk.HasMembers(inner) ? typeof(OptionalRow<,>) : typeof(Row<,>);
}

/// <summary>
///     A query as a list of operators on the tickets, or on another table. It is never changed: the methods that change something return a new chain, or null when
///     the result wouldn't be a valid query.
/// </summary>
public class QueryChain
{
    private static readonly string[] SupportedMethods =
    [
        "Where", "Select", "GroupBy", "OrderBy", "OrderByDescending", "ThenBy", "ThenByDescending", "Skip", "Take", "Distinct", "SelectMany",
        "Join", "LeftJoin", "GroupJoin", "OfType", "Union", "Concat", "Except", "Intersect", "Include", "ThenInclude", "AsSplitQuery"
    ];

    private QueryChain(ParameterExpression root, Expression source, IReadOnlyList<Step> steps)
    {
        Root = root;
        Source = source;
        Steps = steps;

        // The type of the elements before each step, and after the last one.
        var types = new List<Type> { Expressions.Element(source) };
        foreach (var step in steps)
        {
            types.Add(step.GetResultType(types[^1]));
        }

        ElementTypes = types;
    }

    /// <summary>The parameter that stands for the tickets.</summary>
    public ParameterExpression Root { get; }

    /// <summary>What the first step works on: the tickets, or another table.</summary>
    public Expression Source { get; }

    public IReadOnlyList<Step> Steps { get; }
    public IReadOnlyList<Type> ElementTypes { get; }

    public static QueryChain Parse(Expression body)
    {
        body = Seeds.NameRowMembers(body);
        var steps = new List<Step>();
        var root = RootFinder.Find(body);
        while (body is not ParameterExpression && body is not MethodCallExpression { Method.Name: nameof(Tables.All) })
        {
            if (body is not MethodCallExpression { Method: var method } call
                || method.DeclaringType != typeof(Queryable) && !Includes.IsInclude(method) && !Includes.IsSplitQuery(method)
                || !SupportedMethods.Contains(method.Name))
            {
                throw Refuse(body);
            }

            var arguments = call.Arguments.Skip(1).Select(a => a is UnaryExpression { NodeType: ExpressionType.Quote } q ? q.Operand : a).ToList();
            var isFlattened = false;
            var isJoin = method.Name is "SelectMany" or "Join" or "LeftJoin";
            if (isJoin && IsRow(arguments[^1], out isFlattened) && !isFlattened)
            {
                steps.Insert(0, new Step(method.Name, arguments[..^1]));
            }
            else if (isJoin
                     && isFlattened
                     && call.Arguments[0] is MethodCallExpression { Method.Name: "GroupJoin" } groupJoin
                     && arguments[0] is LambdaExpression { Body: MethodCallExpression { Method.Name: "DefaultIfEmpty", Arguments: [MemberExpression { Member.Name: "B" }] } })
            {
                call = groupJoin;
                steps.Insert(0, new Step("GroupJoin", groupJoin.Arguments.Skip(1).Take(3).Select(Unquote).ToList()));
            }
            else if (!isJoin && method.Name != "GroupJoin" && arguments.Count <= 1)
            {
                steps.Insert(0, new Step(method.Name, arguments, method.Name == "OfType" ? method.GetGenericArguments()[0] : null));
            }
            else
            {
                throw Refuse(body);
            }

            body = call.Arguments[0];
        }

        return Create(root, body, steps)
            ?? throw new ArgumentException(
                "Can't vary the query. Either it pages without an ordering that is unique, or it reads a value of an optional entity without a cast "
                + "to a type with null.");

        static Expression Unquote(Expression argument)
            => argument is UnaryExpression { NodeType: ExpressionType.Quote } quote ? quote.Operand : argument;

        static NotSupportedException Refuse(Expression query)
            => new(
                $"Can't vary '{(query as MethodCallExpression)?.Method.Name ?? query.ToString()}'. A starting query can use these operators: "
                + $"{string.Join(", ", SupportedMethods)}. They have one argument at most, except for joins. The result of a join must be "
                + "new Row<…>(outer, inner), and GroupJoin must be followed by SelectMany(x => x.B.DefaultIfEmpty(), (x, i) => new Row<…>(x.A, i)).");

        // (a, b) => new Row(a, b), or (x, b) => new Row(x.A, b)
        static bool IsRow(Expression argument, out bool isFlattened)
        {
            isFlattened = false;
            if (argument is not LambdaExpression { Parameters: [var outer, var inner], Body: NewExpression { Arguments: [var first, var second] } row }
                || !typeof(IRow).IsAssignableFrom(row.Type)
                || second != inner)
            {
                return false;
            }

            isFlattened = first is MemberExpression { Member.Name: "A" } member && member.Expression == outer;
            return isFlattened || first == outer;
        }
    }

    public Expression ToExpression()
    {
        var query = Source;
        for (var i = 0; i < Steps.Count; i++)
        {
            var (step, type) = (Steps[i], ElementTypes[i]);
            if (step.InnerType is { } inner)
            {
                query = AddJoin(query, step, type, inner);
                continue;
            }

            if (step.IsInclude)
            {
                query = AddInclude(query, step, type);
                continue;
            }

            if (step.Method == "AsSplitQuery")
            {
                query = Expression.Call(typeof(RelationalQueryableExtensions), step.Method, [type], query);
                continue;
            }

            Type[] types = step.Method is "Select" or "GroupBy" || step.IsOrdering ? [type, step.Lambda!.ReturnType]
                : step.TypeArgument is { } argument ? [argument]
                : [type];
            query = Expression.Call(typeof(Queryable), step.Method, types, [query, .. step.Arguments]);
        }

        return query;
    }

    private static Expression AddInclude(Expression query, Step step, Type type)
    {
        var lambda = step.Lambda!;
        var property = lambda.ReturnType;
        var extensions = typeof(EntityFrameworkQueryableExtensions);
        if (step.Method == "Include")
        {
            return Expression.Call(extensions, step.Method, [type, property], query, lambda);
        }

        // There are two methods with this name: after a reference, and after a collection.
        var previous = query.Type.GetGenericArguments()[1];
        var isCollection = previous.IsGenericType && typeof(IEnumerable<>).MakeGenericType(previous.GetGenericArguments()[0]).IsAssignableFrom(previous)
            && lambda.Parameters[0].Type == previous.GetGenericArguments()[0];
        var method = extensions.GetMethods()
            .Where(m => m.Name == step.Method)
            .Single(
                m => m.GetParameters()[0].ParameterType.GetGenericArguments()[1] is { IsGenericType: true } second
                    ? isCollection && second.GetGenericTypeDefinition() == typeof(IEnumerable<>)
                    : !isCollection);
        var element = isCollection ? previous.GetGenericArguments()[0] : previous;
        return Expression.Call(method.MakeGenericMethod(type, element, property), query, lambda);
    }

    private static Expression AddJoin(Expression query, Step step, Type type, Type inner)
    {
        var outerName = ((LambdaExpression)step.Arguments[^(step.IsKeyJoin ? 2 : 1)]).Parameters[0].Name!;
        var innerName = step.IsKeyJoin ? ((LambdaExpression)step.Arguments[2]).Parameters[0].Name! : Expressions.GetName(inner);
        innerName = innerName == outerName ? innerName + "0" : innerName;
        var resultType = step.GetResultType(type);
        if (!step.IsKeyJoin)
        {
            // Without its type, the lambda would return a list, which doesn't fit.
            var collection = Expression.Lambda(
                typeof(Func<,>).MakeGenericType(type, typeof(IEnumerable<>).MakeGenericType(inner)), step.Lambda!.Body, step.Lambda.Parameters);
            return Expression.Call(typeof(Queryable), "SelectMany", [type, inner, resultType], query, collection, Result(type, outerName));
        }

        var key = ((LambdaExpression)step.Arguments[1]).ReturnType;
        if (step.Method != "GroupJoin")
        {
            return Expression.Call(typeof(Queryable), step.Method, [type, inner, key, resultType], [query, .. step.Arguments, Result(type, outerName)]);
        }

        var (outer, matches) = (Expression.Parameter(type, outerName),
            Expression.Parameter(typeof(IEnumerable<>).MakeGenericType(inner), "matches"));
        var grouped = Expression.Lambda(Seeds.NewRow([outer, matches]), outer, matches);
        var group = Expression.Parameter(grouped.ReturnType, "x");
        return Expression.Call(
            typeof(Queryable), "SelectMany", [group.Type, inner, resultType],
            Expression.Call(typeof(Queryable), "GroupJoin", [type, inner, key, group.Type], [query, .. step.Arguments, grouped]),
            Expression.Lambda(Expression.Call(typeof(Enumerable), "DefaultIfEmpty", [inner], Expression.Property(group, "B")), group),
            Result(group.Type, "x"));

        LambdaExpression Result(Type first, string name)
        {
            var (a, b) = (Expression.Parameter(first, name), Expression.Parameter(inner, innerName));
            return Expression.Lambda(Seeds.NewRow(resultType, [first == type ? a : Expression.Property(a, "A"), b]), a, b);
        }
    }

    public QueryChain? With(int index, Step step)
        => Create(Root, Source, [.. Steps.Take(index), step, .. Steps.Skip(index + 1)]);

    /// <summary>Replaces one node, wherever it is.</summary>
    public QueryChain? Replace(Expression node, Expression replacement)
    {
        try
        {
            return Create(
                Root, Source,
                Steps.Select(s => s with { Arguments = s.Arguments.Select(a => new NodeReplacer(node, replacement).Visit(a)!).ToList() })
                    .ToList());
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            // The new node has a type that doesn't fit.
            return null;
        }
    }

    public QueryChain? Insert(int index, params IReadOnlyList<Step> steps)
        => Create(Root, Source, [.. Steps.Take(index), .. steps, .. Steps.Skip(index)]);

    public QueryChain? Add(params IReadOnlyList<Step> steps)
        => Insert(Steps.Count, steps);

    /// <summary>Only the first steps.</summary>
    public QueryChain? First(int count)
        => Create(Root, Source, [.. Steps.Take(count)]);

    public QueryChain? Without(int index)
        => Create(Root, Source, [.. Steps.Take(index), .. Steps.Skip(index + 1)]);

    private static QueryChain? Create(ParameterExpression root, Expression source, List<Step> steps)
    {
        try
        {
            // Changing a step can change the type of what later steps work on, so their lambdas are rewritten for the new type.
            var type = Expressions.Element(source);
            for (var i = 0; i < steps.Count; i++)
            {
                var outer = steps[i].IsKeyJoin ? 1 : 0;
                if (!IsAllowed(steps, i, type))
                {
                    return null;
                }

                if (steps[i].Method != "ThenInclude"
                    && steps[i].Arguments.ElementAtOrDefault(outer) is LambdaExpression lambda
                    && lambda.Parameters[0].Type != type)
                {
                    var arguments = steps[i].Arguments.ToList();
                    arguments[outer] = Retyper.Retype(lambda, type);
                    steps[i] = steps[i] with { Arguments = arguments };
                }

                type = steps[i].GetResultType(type);
            }

            var chain = new QueryChain(root, source, steps);
            if (chain.Steps.Select((s, i) => (s, i)).Any(p => p.s.Method is "Distinct" or "GroupBy" && HasCollection(chain.ElementTypes[p.i])))
            {
                return null;
            }

            // A new projection can have made the key of an ordering something that has no order.
            if (chain.Steps.Any(s => s.IsOrdering && !Expressions.IsScalar(s.Lambda!.Body.Type)))
            {
                return null;
            }

            // OfType of a type that the elements can't have would be empty, and no query does that on purpose.
            if (chain.Steps.Select((s, i) => (s, i)).Any(p => p.s.Method == "OfType" && !p.s.TypeArgument!.IsSubclassOf(chain.ElementTypes[p.i])))
            {
                return null;
            }

            chain.ToExpression();
            return chain.FindKeys(steps.Count) != null && !OptionalReadFinder.FindsAny(steps) ? chain : null;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            // Expression factory methods throw these when types don't fit together.
            return null;
        }
    }

    private static bool HasCollection(Type type)
        => typeof(IRow).IsAssignableFrom(type)
            && type.GetGenericArguments().Any(t => Expressions.IsCollection(t) || HasCollection(t));

    // What C# allows but EF Core doesn't, by design.
    private static bool IsAllowed(List<Step> steps, int index, Type type)
    {
        var step = steps[index];
        if (step.IsInclude)
        {
            // Only entities have navigations to load, and a second include of one can't have another filter.
            return HelpDesk.IsEntity(type)
                && (step.Method == "Include" || index > 0 && steps[index - 1].IsInclude)
                && steps.Where(s => s.Method == "Include").Select(s => IncludeNode.GetMember(s.Lambda!.Body).Member.Name)
                    .GroupBy(n => n).All(g => g.Count() == 1);
        }

        // A collection that is part of a row can't be compared. And a set operation on entities with owned values in JSON fails in EF Core,
        // as does one on the result of another with complex values. Concat loses rows that are on both sides when a collection is loaded with
        // them, so entities with an owned or included collection are not concatenated.
        return !step.IsSetOperation
            || !HasCollection(type)
            && !HasOwnedJson(type)
            && (!HasEntities(type) || !steps.Take(index).Any(s => s.IsSetOperation))
            && (step.Method != "Concat" || !HasOwnedCollection(type) && !steps.Take(index).Any(s => s.IsInclude));

        static bool HasEntities(Type type)
            => typeof(IRow).IsAssignableFrom(type) ? type.GetGenericArguments().Any(HasEntities) : HelpDesk.HasMembers(type);

        static bool HasOwnedCollection(Type type)
            => typeof(IRow).IsAssignableFrom(type)
                ? type.GetGenericArguments().Any(HasOwnedCollection)
                : HelpDesk.IsEntity(type)
                && type.GetProperties().Any(p => Expressions.IsCollection(p.PropertyType) && p.PropertyType.GetGenericArguments().Any(HelpDesk.IsOwned));

        static bool HasOwnedJson(Type type)
            => typeof(IRow).IsAssignableFrom(type)
                ? type.GetGenericArguments().Any(HasOwnedJson)
                : HelpDesk.IsEntity(type) && type.GetProperties().Any(p => p.PropertyType == typeof(Meta));
    }

    /// <summary>
    ///     The values that together identify an element before step <paramref name="index" />. Paging needs an ordering on all values of one of
    ///     these keys: without that, a database is free to return other rows than LINQ to Objects.
    /// </summary>
    public IEnumerable<IReadOnlyList<Expression>> GetKeys(int index, ParameterExpression element)
        => FindKeys(index)!.Select(
            key => (IReadOnlyList<Expression>)key.Select(
                path =>
                {
                    var value = path.Split('.').Aggregate((Expression)element, Expression.Property);
                    return value is MemberExpression { Expression: { } instance } && Expressions.IsOptional(instance) ? Expressions.MakeNullable(value) : value;
                }).ToList());

    // Keys are paths, such as A.Id. The result is null when there is paging without an ordering on a key.
    private List<string[]>? FindKeys(int count)
    {
        List<string[]> keys = [[nameof(Ticket.Id)]];
        var isOrdered = false;
        var orderedBy = new HashSet<string?>();
        foreach (var step in Steps.Take(count))
        {
            var element = step.Lambda?.Parameters[0];
            switch (step.Method)
            {
                case "OrderBy" or "OrderByDescending":
                    orderedBy = [GetPath(step.Lambda!.Body, element!)];
                    isOrdered = keys.Any(k => k.All(orderedBy.Contains));
                    break;
                case "ThenBy" or "ThenByDescending":
                    orderedBy.Add(GetPath(step.Lambda!.Body, element!));
                    isOrdered |= keys.Any(k => k.All(orderedBy.Contains));
                    break;
                case "Skip" or "Take" when !isOrdered:
                    return null;
                case "Distinct":
                    isOrdered = false;
                    break;
                case "Union" or "Concat" or "Except" or "Intersect":
                    // Rows with the same key can come from the two sides with other values. Rows of a table can't.
                    isOrdered = false;
                    keys = HelpDesk.IsEntity(ElementTypes[Steps.TakeWhile(s => s != step).Count()]) ? keys : [];
                    break;
                case "GroupBy":
                    isOrdered = false;
                    // A key that is an entity or a value object has no order.
                    keys = step.Lambda!.Body is NewExpression { Members: { } names } ? [names.Select(n => $"Key.{n.Name}").ToArray()]
                        : Expressions.IsScalar(step.Lambda.Body.Type) ? [["Key"]]
                        : [];
                    break;
                case "Select":
                    keys = step.Lambda!.Body is NewExpression { Members: { } members } row
                        ? keys.Select(k => k.Select(p => Project(p, row.Arguments, members, element!)).ToArray()).Where(k => !k.Contains(null))
                            .Select(k => k.OfType<string>().ToArray()).ToList()
                        : [];
                    break;
                case var _ when step.InnerType is { } inner:
                    isOrdered = false;
                    keys = HelpDesk.HasMembers(inner) && inner.GetProperty("Id") != null
                        ? keys.Select(k => (string[])[.. k.Select(p => "A." + p), "B.Id"]).ToList()
                        : [];
                    break;
            }
        }

        return keys;

        static string? Project(
            string path, IReadOnlyList<Expression> values, IReadOnlyList<System.Reflection.MemberInfo> members, ParameterExpression element)
        {
            for (var i = 0; i < values.Count; i++)
            {
                if (GetPath(values[i], element) is { } value)
                {
                    if (value == path)
                    {
                        return members[i].Name;
                    }

                    if (value == "" || path.StartsWith(value + "."))
                    {
                        return members[i].Name + "." + path[(value == "" ? 0 : value.Length + 1)..];
                    }
                }
            }

            return null;
        }

        static string? GetPath(Expression value, ParameterExpression element)
            => value == element ? ""
                : value is UnaryExpression { NodeType: ExpressionType.Convert } convert && Nullable.GetUnderlyingType(convert.Type) == convert.Operand.Type
                    ? GetPath(convert.Operand, element)
                : value is MemberExpression { Expression: { } instance } member && GetPath(instance, element) is { } path
                    ? path == "" ? member.Member.Name : path + "." + member.Member.Name
                : null;
    }

    private sealed class RootFinder : ExpressionVisitor
    {
        private ParameterExpression? _root;

        /// <summary>The parameter that stands for the tickets, or a new one when the query doesn't use it.</summary>
        public static ParameterExpression Find(Expression query)
        {
            var finder = new RootFinder();
            finder.Visit(query);
            return finder._root ?? Expression.Parameter(typeof(IQueryable<Ticket>), "tickets");
        }

        protected override Expression VisitParameter(ParameterExpression node)
        {
            if (node.Type == typeof(IQueryable<Ticket>))
            {
                _root = node;
            }

            return node;
        }
    }

    /// <summary>Rewrites a lambda for elements of another type.</summary>
    private sealed class Retyper(ParameterExpression oldParameter, ParameterExpression newParameter) : ExpressionVisitor
    {
        public static LambdaExpression Retype(LambdaExpression lambda, Type type)
        {
            var parameter = Expression.Parameter(type, lambda.Parameters[0].Name);
            return Expression.Lambda(new Retyper(lambda.Parameters[0], parameter).Visit(lambda.Body), parameter);
        }

        // A new join can have made the old row a part of the new one. It is read from there then.
        protected override Expression VisitParameter(ParameterExpression node)
        {
            if (node != oldParameter)
            {
                return node;
            }

            Expression value = newParameter;
            while (value.Type != node.Type && typeof(IRow).IsAssignableFrom(node.Type) && typeof(IRow).IsAssignableFrom(value.Type))
            {
                value = Expression.Property(value, "A");
            }

            return value.Type == node.Type ? value : newParameter;
        }

        // A new join can have made a row of what was an entity. The entity is its outer element then.
        private Expression Entity(Expression visited, Type type)
        {
            while (HelpDesk.HasMembers(type) && typeof(IRow).IsAssignableFrom(visited.Type))
            {
                visited = Expression.Property(visited, "A");
            }

            return visited;
        }

        protected override Expression VisitTypeBinary(TypeBinaryExpression node)
            => Expression.TypeIs(Entity(Visit(node.Expression), node.Expression.Type), node.TypeOperand);

        protected override Expression VisitMember(MemberExpression node)
        {
            var instance = Visit(node.Expression);
            if (instance == null || instance.Type == node.Expression!.Type)
            {
                return node.Update(instance);
            }

            if (node.Member.Name == "A" && instance.Type == node.Type && !Expressions.IsScalar(node.Type))
            {
                // The join that made the row is gone, and this is its outer element.
                return instance;
            }

            if (instance is MemberExpression { Member.Name: nameof(IGrouping<,>.Key) } && !typeof(IRow).IsAssignableFrom(instance.Type))
            {
                // A composite key became a simple one.
                return instance;
            }

            if (HelpDesk.HasMembers(node.Expression.Type)
                && !typeof(IRow).IsAssignableFrom(instance.Type)
                && !node.Expression.Type.IsAssignableFrom(instance.Type))
            {
                // For example the length of a comment, where there is a string now, which has a length too.
                throw new ArgumentException("The member is read from something of another type now.");
            }

            while (instance.Type.GetProperty(node.Member.Name) == null && typeof(IRow).IsAssignableFrom(instance.Type))
            {
                // There is a new join, and what was the element is now the outer element of a row.
                instance = Expression.Property(instance, "A");
            }

            var member = Expression.Property(instance, node.Member.Name);
            return node.Member.Name == nameof(IGrouping<,>.Key)
                && typeof(IRow).IsAssignableFrom(member.Type)
                && !typeof(IRow).IsAssignableFrom(node.Type)
                    ? Expression.Property(member, "A")
                    : member;
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (node is { Object: { } instance, Method.Name: nameof(GetType) })
            {
                return node.Update(Entity(Visit(instance), instance.Type), node.Arguments);
            }

            if (node is not { Object: null, Method.IsGenericMethod: true, Arguments: [var oldSource, ..] }
                || (node.Method.DeclaringType != typeof(Enumerable) && node.Method.DeclaringType != typeof(Queryable))
                || Visit(oldSource) is var source && Expressions.Element(source) == Expressions.Element(oldSource))
            {
                return base.VisitMethodCall(node);
            }

            if (node.Method.Name == "OfType")
            {
                throw new ArgumentException("The elements have another type now.");
            }

            // An operator on a group, whose elements have another type now.
            var type = Expressions.Element(source);
            var lambda = node.Arguments.Count == 2 && node.Arguments[1] is LambdaExpression old ? Retype((LambdaExpression)Visit(old), type) : null;
            return Expression.Call(
                node.Method.DeclaringType, node.Method.Name,
                node.Method.GetGenericArguments().Length == 2 ? [type, lambda!.ReturnType] : [type],
                lambda == null ? [source, .. node.Arguments.Skip(1).Select(Visit)!] : [source, lambda]);
        }

        protected override Expression VisitNew(NewExpression node)
            => typeof(IRow).IsAssignableFrom(node.Type) ? Seeds.NewRow(Visit(node.Arguments)) : base.VisitNew(node);

        protected override Expression VisitBinary(BinaryExpression node)
            => Expression.MakeBinary(
                node.NodeType, Entity(Visit(node.Left), node.Left.Type), Entity(Visit(node.Right), node.Right.Type), node.IsLiftedToNull,
                node.Method);

        protected override Expression VisitUnary(UnaryExpression node)
        {
            var operand = Entity(Visit(node.Operand), node.Operand.Type);
            if (HelpDesk.IsEntity(node.Type) && !node.Type.IsAssignableFrom(operand.Type) && !operand.Type.IsAssignableFrom(node.Type))
            {
                // C# can't write this cast.
                throw new ArgumentException("The elements have another type now.");
            }

            if (node.NodeType == ExpressionType.Convert && IsBool(operand.Type) != IsBool(node.Type))
            {
                // For example an enum key that became a bool: the tree can convert it to int, but C# can't.
                throw new ArgumentException("The elements have another type now.");
            }

            return Expression.MakeUnary(node.NodeType, operand, node.Type, node.Method);

            static bool IsBool(Type type)
                => (Nullable.GetUnderlyingType(type) ?? type) == typeof(bool);
        }
    }

    /// <summary>
    ///     Finds values that can't be null in C#, are read through something that can be missing, and aren't cast to a type with null. EF Core
    ///     throws for those by design. Tests for equality are fine, because null is not equal to a value.
    /// </summary>
    private sealed class OptionalReadFinder : ExpressionVisitor
    {
        private bool _found;
        private Expression? _cast;

        public static bool FindsAny(IEnumerable<Step> steps)
        {
            var finder = new OptionalReadFinder();
            foreach (var argument in steps.SelectMany(s => s.Arguments))
            {
                finder.Visit(argument);
            }

            return finder._found;
        }

        private static bool IsOptionalRead(Expression node)
            => node.Type.IsValueType
                && Nullable.GetUnderlyingType(node.Type) == null
                && node switch
                {
                    MemberExpression { Expression: { } instance } => Expressions.IsOptional(instance),
                    UnaryExpression { NodeType: ExpressionType.ArrayLength, Operand: MemberExpression { Expression: { } owner } }
                        => Expressions.IsOptional(owner),
                    _ => Expressions.IsOptional(node)
                };

        // Goes on with what the value is read from.
        private Expression Skip(Expression node)
        {
            var value = node;
            while (value is UnaryExpression { NodeType: ExpressionType.Convert } convert)
            {
                value = convert.Operand;
            }

            if (IsOptionalRead(value) && value is MemberExpression member)
            {
                Visit(member.Expression);
            }
            else
            {
                // A value that is read in another way is allowed when it is cast, so only its parts are looked at.
                _cast = value;
                Visit(value);
            }

            return node;
        }

        protected override Expression VisitMember(MemberExpression node)
        {
            _found |= IsOptionalRead(node);
            return base.VisitMember(node);
        }

        // Only the second value of an OptionalRow says that it can be missing. Elsewhere, later steps would read it as if it couldn't.
        protected override Expression VisitNew(NewExpression node)
        {
            if (typeof(IRow).IsAssignableFrom(node.Type))
            {
                var isOptionalRow = node.Type.GetGenericTypeDefinition() == typeof(OptionalRow<,>);
                _found |= node.Arguments.Where((a, i) => !(isOptionalRow && i == 1) && a is MemberExpression or UnaryExpression)
                    .Any(a => HelpDesk.HasMembers(a.Type) && Expressions.IsOptional(a) && !IsElement(a));
            }

            return base.VisitNew(node);

            // The element of an earlier row, which a join takes over.
            static bool IsElement(Expression value)
                => value is MemberExpression { Member.Name: "A" or "B", Expression: ParameterExpression p }
                    && typeof(IRow).IsAssignableFrom(p.Type);
        }

        protected override Expression VisitUnary(UnaryExpression node)
            => node.NodeType == ExpressionType.Convert && Nullable.GetUnderlyingType(node.Type) != null ? Skip(node) : base.VisitUnary(node);

        protected override Expression VisitBinary(BinaryExpression node)
        {
            if (node.NodeType is not (ExpressionType.Equal or ExpressionType.NotEqual))
            {
                return base.VisitBinary(node);
            }

            Skip(node.Left);
            Skip(node.Right);
            return node;
        }

        public override Expression? Visit(Expression? node)
        {
            // An item by its position, or the number of items of an array, can be missing too.
            _found |= node is MethodCallExpression { Method.Name: "get_Item" }
                    or BinaryExpression { NodeType: ExpressionType.ArrayIndex }
                    or UnaryExpression { NodeType: ExpressionType.ArrayLength }
                && node != _cast
                && IsOptionalRead(node);
            return base.Visit(node);
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            // A variable that is used twice is one node, so marking one use can mark another one that is marked already.
            _found |= node.Method.DeclaringType == typeof(Values) && node.Arguments[0] is MethodCallExpression { Method: var inner }
                && inner.DeclaringType == typeof(Values);
            if (node.Method.Name is not ("Contains" or "Equals"))
            {
                return base.VisitMethodCall(node);
            }

            foreach (var value in node.Arguments.Prepend(node.Object).OfType<Expression>())
            {
                Skip(value);
            }

            return node;
        }
    }
}
