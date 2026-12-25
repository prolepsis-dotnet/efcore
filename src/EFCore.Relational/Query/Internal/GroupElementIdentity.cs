// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.EntityFrameworkCore.Query.SqlExpressions;

namespace Microsoft.EntityFrameworkCore.Query.Internal;

/// <summary>
///     Finds out whether some columns, such as the key of an entity, are different for all rows of a group.
/// </summary>
/// <remarks>
///     <para>
///         That's the case if the values of the columns, together with those that are grouped by, fix the values of all columns that identify
///         a row. An example is grouping customers joined with their orders: the key of an order fixes its foreign key, which the join makes
///         equal to the key of the customer. So no order is repeated, but a customer can be.
///     </para>
///     <para>
///         Fixed means that rows with the same values in the given columns also have the same value here. Null counts as a value, so a rule for
///         a column on the nullable side of a join must also hold for the rows without a match, in which all columns of that side are null.
///     </para>
/// </remarks>
internal sealed class GroupElementIdentity(
    IReadOnlyList<TableExpressionBase> tables,
    SqlExpression? predicate,
    IReadOnlyList<SqlExpression> groupBy,
    IReadOnlyList<ColumnExpression> identifier)
{
    /// <summary>
    ///     Whether no two rows of a group have the same values in the given columns.
    /// </summary>
    public bool IsUnique(IEnumerable<ColumnExpression> columns)
    {
        if (identifier.Count == 0)
        {
            return false;
        }

        var dependencies = new Dependencies(tables, predicate, enclosingAliases: [], isOptional: false);
        foreach (var column in columns.Concat(groupBy.OfType<ColumnExpression>()))
        {
            dependencies.Fix(column);
        }

        while (dependencies.Expand())
        {
        }

        return identifier.All(dependencies.IsFixed);
    }

    private sealed class Dependencies
    {
        private readonly IReadOnlyList<TableExpressionBase> _tables;

        // The columns that are equal to another column or value in every row
        private readonly List<(ColumnExpression Column, SqlExpression Value)> _equalities = [];
        private readonly Dictionary<string, (SelectExpression Select, Dependencies Dependencies)> _subqueries = [];
        private readonly HashSet<(string TableAlias, string Name)> _fixedColumns = [];
        private readonly HashSet<string> _fixedTables = [];
        private readonly HashSet<string> _aliases;
        private readonly bool _isOptional;

        // A subquery is optional if the row that it's joined to can exist without a match
        public Dependencies(
            IReadOnlyList<TableExpressionBase> tables,
            SqlExpression? predicate,
            HashSet<string> enclosingAliases,
            bool isOptional)
        {
            _tables = tables;
            _isOptional = isOptional;
            _aliases = [.. enclosingAliases, .. tables.Select(t => t.UnwrapJoin().Alias).OfType<string>()];
            AddEqualities(predicate, _equalities, allowConstants: !isOptional);

            for (var i = 0; i < tables.Count; i++)
            {
                if (tables[i] is InnerJoinExpression innerJoin)
                {
                    AddEqualities(innerJoin.JoinPredicate, _equalities, allowConstants: IsAlwaysPresent(i));
                }

                if (tables[i].UnwrapJoin() is SelectExpression { Alias: string alias } subquery)
                {
                    var isSubqueryOptional = !IsAlwaysPresent(i)
                        || tables[i] is LeftJoinExpression or OuterApplyExpression or FullJoinExpression;
                    _subqueries[alias] = (subquery, new Dependencies(subquery.Tables, subquery.Predicate, _aliases, isSubqueryOptional));
                }
            }
        }

        public bool IsFixed(ColumnExpression column)
            => _fixedTables.Contains(column.TableAlias)
                || _fixedColumns.Contains((column.TableAlias, column.Name))
                || (FindInSubquery(column) is var (dependencies, innerColumn) && dependencies.IsFixed(innerColumn));

        public bool Fix(ColumnExpression column)
        {
            if (IsFixed(column))
            {
                return false;
            }

            _fixedColumns.Add((column.TableAlias, column.Name));
            if (FindInSubquery(column) is var (dependencies, innerColumn))
            {
                dependencies.Fix(innerColumn);
            }

            return true;
        }

        // Adds what follows directly from the columns that are fixed, and returns whether there was anything to add.
        public bool Expand()
        {
            var expanded = false;

            foreach (var (column, value) in _equalities)
            {
                expanded |= (IsConstant(value) || IsFixed((ColumnExpression)value)) && Fix(column);
            }

            for (var i = 0; i < _tables.Count; i++)
            {
                var unwrappedTable = _tables[i].UnwrapJoin();
                if (unwrappedTable.Alias is not { } alias || _fixedTables.Contains(alias))
                {
                    continue;
                }

                var keys = GetKeys(unwrappedTable).ToList();
                if (keys.Any(k => k.All(c => IsFixed(c)))
                    || (_tables[i] is LeftJoinExpression leftJoin && IsMatchFixed(leftJoin, alias, keys, allowConstants: IsAlwaysPresent(i))))
                {
                    expanded |= _fixedTables.Add(alias);
                }
            }

            foreach (var (_, dependencies) in _subqueries.Values)
            {
                expanded |= dependencies.Expand();
            }

            return expanded;
        }

        // Whether the values that are fixed on the other side of the join select one row at most. If there is none, then all columns are null.
        private bool IsMatchFixed(LeftJoinExpression leftJoin, string alias, List<List<ColumnExpression>> keys, bool allowConstants)
        {
            var equalities = new List<(ColumnExpression Column, SqlExpression Value)>();
            AddEqualities(leftJoin.JoinPredicate, equalities, allowConstants);
            var matchedColumns = equalities
                .Where(e => e.Column.TableAlias == alias && (e.Value as ColumnExpression)?.TableAlias != alias)
                .Select(e => e.Column.Name)
                .ToHashSet();

            return keys.Any(k => k.All(c => matchedColumns.Contains(c.Name)))
                && new ColumnFindingExpressionVisitor().Find(leftJoin.JoinPredicate).All(c => c.TableAlias == alias || IsFixed(c));
        }

        // Whether no join makes the columns of the table, and of those before it, null for some rows. For a left join, that's apart from its own
        // missing matches.
        private bool IsAlwaysPresent(int tableIndex)
            => !_isOptional && !_tables.Skip(tableIndex + 1).Any(t => t is RightJoinExpression or FullJoinExpression);

        // A column that belongs to none of the tables here comes from an outer query, which has one row for all groups.
        private bool IsConstant(SqlExpression expression)
            => expression is SqlConstantExpression or SqlParameterExpression
                || (expression is ColumnExpression column && !_aliases.Contains(column.TableAlias));

        private (Dependencies, ColumnExpression)? FindInSubquery(ColumnExpression column)
            => _subqueries.TryGetValue(column.TableAlias, out var subquery)
                && subquery.Select.Projection.FirstOrDefault(p => p.Alias == column.Name)?.Expression is ColumnExpression innerColumn
                    ? (subquery.Dependencies, innerColumn)
                    : null;

        private static IEnumerable<List<ColumnExpression>> GetKeys(TableExpressionBase table)
        {
            switch (table)
            {
                // An annotation can change which rows the table has. For example, a temporal table can have several rows with the same key.
                case TableExpression { Table: ITable storeTable } when !table.GetAnnotations().Any():
                    return storeTable.UniqueConstraints
                        // Several rows can have null. That happens when an optional entity in a shared table has an alternate key.
                        .Where(u => u.Columns.All(c => !c.IsNullable))
                        .Select(u => u.Columns.Select(c => CreateColumn(table, c.Name)).ToList());

                case TpcTablesExpression tpcTables when tpcTables.EntityType.FindPrimaryKey() is { } primaryKey:
                    return [primaryKey.Properties.Select(p => CreateColumn(table, p.GetColumnName())).ToList()];

                // The rows of a subquery over one table are rows of the table
                case SelectExpression { Tables: [not JoinExpressionBase and var innerTable] } subquery:
                    return GetKeys(innerTable)
                        .Select(k => k
                            .Select(c => subquery.Projection
                                .FirstOrDefault(p => p.Expression is ColumnExpression column
                                    && column.TableAlias == c.TableAlias
                                    && column.Name == c.Name))
                            .ToList())
                        .Where(k => k.All(p => p is not null))
                        .Select(k => k.Select(p => CreateColumn(table, p!.Alias)).ToList());

                default:
                    return [];
            }

            static ColumnExpression CreateColumn(TableExpressionBase table, string name)
                => new(name, table.Alias!, typeof(object), typeMapping: null, nullable: false);
        }

        private void AddEqualities(
            SqlExpression? predicate,
            List<(ColumnExpression Column, SqlExpression Value)> equalities,
            bool allowConstants)
        {
            if (predicate is not SqlBinaryExpression binary)
            {
                return;
            }

            switch (binary.OperatorType)
            {
                case ExpressionType.AndAlso:
                    AddEqualities(binary.Left, equalities, allowConstants);
                    AddEqualities(binary.Right, equalities, allowConstants);
                    break;

                // Values of different types can be equal without being the same, for example because of rounding
                case ExpressionType.Equal when binary.Left.TypeMapping?.StoreTypeNameBase == binary.Right.TypeMapping?.StoreTypeNameBase:
                    AddEquality(binary.Left, binary.Right);
                    AddEquality(binary.Right, binary.Left);
                    break;
            }

            void AddEquality(SqlExpression left, SqlExpression right)
            {
                if (left is ColumnExpression column
                    && (IsConstant(right) ? allowConstants : right is ColumnExpression))
                {
                    equalities.Add((column, right));
                }
            }
        }
    }

    private sealed class ColumnFindingExpressionVisitor : ExpressionVisitor
    {
        private readonly List<ColumnExpression> _columns = [];

        public List<ColumnExpression> Find(Expression expression)
        {
            Visit(expression);
            return _columns;
        }

        protected override Expression VisitExtension(Expression node)
        {
            if (node is ColumnExpression column)
            {
                _columns.Add(column);
                return node;
            }

            return base.VisitExtension(node);
        }
    }
}
