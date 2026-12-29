// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

#nullable disable
#pragma warning disable

using System.Collections;
using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore.ChangeTracking.Internal;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Internal;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Internal;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Microsoft.EntityFrameworkCore.SaveCheck;

/// <summary>
///     Checks the context and the database after each successful SaveChanges that accepts the changes. Nothing is thrown: what it finds is
///     written to files. See README.md.
/// </summary>
/// <remarks>
///     1. The database holds what is tracked, and deleted keys are gone. 2. A second save would write nothing. 3. Navigations, foreign keys and
///     join entries of tracked entities agree. The state is read without DetectChanges. The database is read through a second context with a
///     service provider of its own, on the same connection and transaction.
/// </remarks>
internal static class SaveCheck
{
    public static readonly string OutputDirectory = Environment.GetEnvironmentVariable("EF_SAVE_CHECK");

    private const string Relational = ", Microsoft.EntityFrameworkCore.Relational";
    private const int PerKeyLimit = 40;
    private const int TrackedLimit = 20000;

    [ThreadStatic]
    private static bool _inCheck;

    /// <summary>One save. It listens to the events of the context until the save has succeeded or failed.</summary>
    private sealed class Capture
    {
        public readonly HashSet<object> Saved = new(ReferenceEqualityComparer.Instance);
        public readonly List<(IEntityType Type, object[] Key, string Text)> Deleted = new();
        public readonly StackTrace Stack = new(true);
        private readonly DbContext _context;

        public Capture(DbContext context)
        {
            _context = context;
            context.SavedChanges += OnSaved;
            context.SaveChangesFailed += OnFailed;
            context.ChangeTracker.StateChanged += OnStateChanged;
        }

        public void Stop()
        {
            _context.SavedChanges -= OnSaved;
            _context.SaveChangesFailed -= OnFailed;
            _context.ChangeTracker.StateChanged -= OnStateChanged;
            Captures.Remove(_context);
        }

        private void OnSaved(object sender, SavedChangesEventArgs e)
        {
            Stop();
            After(_context, this, e.AcceptAllChangesOnSuccess);
        }

        private void OnFailed(object sender, SaveChangesFailedEventArgs e)
            => Stop();

        // An accepted change shows as a change of state. It comes after the rows are written.
        private void OnStateChanged(object sender, ChangeTracking.EntityStateChangedEventArgs e)
        {
            if (e.NewState is not (EntityState.Unchanged or EntityState.Detached))
            {
                return;
            }

            try
            {
                var entry = ((IInfrastructure<InternalEntityEntry>)e.Entry).Instance;
                Saved.Add(entry);
                if (e.OldState == EntityState.Deleted
                    && e.NewState == EntityState.Detached
                    && !entry.EntityType.IsOwned()
                    && entry.EntityType.FindPrimaryKey() is { } key)
                {
                    Deleted.Add((entry.EntityType, key.Properties.Select(p => entry[p]).ToArray(), KeyText(entry)));
                }
            }
            catch (Exception exception)
            {
                Error(_context, "state", exception);
            }
        }
    }

    private static readonly ConditionalWeakTable<DbContext, Capture> Captures = new();

    private sealed class Stats
    {
        public int Checked, Skipped, Errors, Violations, Entities;
        public readonly ConcurrentDictionary<string, int> SkipReasons = new();
    }

    private static readonly ConcurrentDictionary<string, Stats> TestStats = new();
    private static readonly ConcurrentDictionary<string, int> Signatures = new();
    private static readonly object FileLock = new();
    private static int _sinceFlush;

    private static readonly ConditionalWeakTable<IModel, ConcurrentDictionary<string, IServiceProvider>> Providers = new();

    static SaveCheck()
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) => FlushStats();

        // Tells the builds apart when one directory has the reports of several.
        var core = typeof(DbContext).Assembly.Location;
        var files = Directory.GetFiles(Path.GetDirectoryName(core), "Microsoft.EntityFrameworkCore*.dll")
            .Where(f => !f.EndsWith("Tests.dll", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(Path.GetFileName, f => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f))));
        files["version"] = typeof(DbContext).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        File.WriteAllText(FileName("build"), JsonSerializer.Serialize(files));
    }

    private static string FileName(string prefix)
        => Path.Combine(
            OutputDirectory,
            $"{prefix}-{Assembly.GetEntryAssembly()?.GetName().Name ?? "unknown"}-{Environment.ProcessId}.jsonl");

    // ---------------------------------------------------------------- hooks

    /// <summary>Called for the event that comes before change detection.</summary>
    public static void Begin(DbContext context)
    {
        if (_inCheck)
        {
            return;
        }

        try
        {
            // A canceled save has no event of its own on the context, so its capture can still be there.
            if (Captures.TryGetValue(context, out var old))
            {
                old.Stop();
            }

            Captures.AddOrUpdate(context, new Capture(context));
        }
        catch (Exception e)
        {
            Error(context, "begin", e);
        }
    }

    private static void After(DbContext context, Capture capture, bool accepted)
    {
        var test = TestName();
        var stats = TestStats.GetOrAdd(test, _ => new Stats());

        if (!accepted)
        {
            Skip(stats, "acceptAllChangesOnSuccess=false");
            return;
        }

        // A save that an interceptor suppresses accepts no change. Without such an interceptor, a save that accepts nothing although there are
        // changes is a bug in EF Core, and it is checked.
        if (capture.Saved.Count == 0
            && context.GetService<IInterceptors>().Aggregate<ISaveChangesInterceptor>() != null
            && ((IDbContextDependencies)context).StateManager.Entries
                .Any(e => e.EntityState is EntityState.Added or EntityState.Modified or EntityState.Deleted))
        {
            Skip(stats, "suppressed by interceptor");
            return;
        }

        _inCheck = true;
        try
        {
            new Run(context, capture, test, stats).Execute();
        }
        catch (Exception e)
        {
            Error(context, "run", e);
            Interlocked.Increment(ref stats.Errors);
        }
        finally
        {
            _inCheck = false;
            if (Interlocked.Increment(ref _sinceFlush) % 200 == 0)
            {
                FlushStats();
            }
        }
    }

    private static void Skip(Stats stats, string reason)
    {
        Interlocked.Increment(ref stats.Skipped);
        stats.SkipReasons.AddOrUpdate(reason, 1, (_, c) => c + 1);
    }

    private static void FlushStats()
    {
        try
        {
            var text = new StringBuilder();
            foreach (var (test, s) in TestStats)
            {
                text.AppendLine(
                    JsonSerializer.Serialize(
                        new Dictionary<string, object>
                        {
                            ["test"] = test,
                            ["checked"] = s.Checked,
                            ["skipped"] = s.Skipped,
                            ["errors"] = s.Errors,
                            ["violations"] = s.Violations,
                            ["entities"] = s.Entities,
                            ["skipReasons"] = s.SkipReasons.ToDictionary(p => p.Key, p => p.Value)
                        }));
            }

            var signatures = new StringBuilder();
            foreach (var (signature, count) in Signatures)
            {
                signatures.AppendLine(JsonSerializer.Serialize(new Dictionary<string, object> { ["signature"] = signature, ["count"] = count }));
            }

            lock (FileLock)
            {
                File.WriteAllText(FileName("stats"), text.ToString());
                File.WriteAllText(FileName("counts"), signatures.ToString());
            }
        }
        catch
        {
        }
    }

    private static void Append(string prefix, Dictionary<string, object> record)
    {
        var line = JsonSerializer.Serialize(record) + "\n";
        lock (FileLock)
        {
            File.AppendAllText(FileName(prefix), line);
        }
    }

    private static void Error(DbContext context, string where, Exception e)
    {
        try
        {
            var inner = e;
            while (inner is TargetInvocationException && inner.InnerException != null)
            {
                inner = inner.InnerException;
            }

            var message = inner.GetType().Name + ": " + inner.Message;
            var signature = "error|" + where + "|" + Truncate(message, 200);
            if (Signatures.AddOrUpdate(signature, 1, (_, c) => c + 1) <= 5)
            {
                Append(
                    "errors",
                    new Dictionary<string, object>
                    {
                        ["test"] = TestName(),
                        ["where"] = where,
                        ["context"] = context?.GetType().FullName,
                        ["error"] = Truncate(message, 1000),
                        ["stack"] = Truncate(inner.StackTrace ?? "", 3000)
                    });
            }
        }
        catch
        {
        }
    }

    private static PropertyInfo _testContextCurrent;

    private static string TestName()
    {
        try
        {
            if (_testContextCurrent == null)
            {
                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    var type = assembly.GetType("Xunit.TestContext");
                    if (type != null)
                    {
                        _testContextCurrent = type.GetProperty("Current", BindingFlags.Public | BindingFlags.Static);
                        break;
                    }
                }
            }

            var current = _testContextCurrent?.GetValue(null);
            if (current == null)
            {
                return ProgramCase();
            }

            var test = Get(current, "Test");
            if (test != null)
            {
                return (string)Get(test, "TestDisplayName");
            }

            var testClass = Get(current, "TestClass");
            return testClass != null ? "(fixture) " + Get(testClass, "TestClassName") : "(no test)";
        }
        catch (Exception e)
        {
            return "(test name failed: " + e.Message + ")";
        }
    }

    // A program with several cases can write the name of the running one to a file. Any other program is one case.
    private static string ProgramCase()
    {
        var output = Environment.GetEnvironmentVariable("REVIEW_GATE_OUTPUT");
        if (output != null && File.Exists(output + ".current"))
        {
            using var document = JsonDocument.Parse(File.ReadAllText(output + ".current"));
            return document.RootElement.GetProperty("case").GetString();
        }

        return Assembly.GetEntryAssembly()?.GetName().Name ?? "(unknown)";
    }

    private static object Get(object instance, string name)
    {
        var type = instance.GetType();
        var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
        if (property == null)
        {
            foreach (var i in type.GetInterfaces())
            {
                property = i.GetProperty(name);
                if (property != null)
                {
                    break;
                }
            }
        }

        return property?.GetValue(instance);
    }

    private static string Truncate(string s, int length)
        => s == null || s.Length <= length ? s : s.Substring(0, length) + "...";

    private static string Format(object value, int depth = 0)
    {
        try
        {
            switch (value)
            {
                case null:
                    return "null";
                case string s:
                    return "\"" + Truncate(s, 200) + "\" (len " + s.Length + ")";
                case byte[] b:
                    return "0x" + Truncate(Convert.ToHexString(b), 100) + " (len " + b.Length + ")";
                case DateTime d:
                    return d.ToString("o") + " " + d.Kind;
                case DateTimeOffset o:
                    return o.ToString("o");
                case float f:
                    return f.ToString("R");
                case double db:
                    return db.ToString("R");
                case IEnumerable e when depth < 2:
                    var items = e.Cast<object>().Take(12).Select(i => Format(i, depth + 1)).ToList();
                    return "[" + string.Join(", ", items) + "] (" + value.GetType().ShortDisplayName() + ")";
                default:
                    return Truncate(value.ToString(), 200) + " (" + value.GetType().ShortDisplayName() + ")";
            }
        }
        catch (Exception e)
        {
            return "<" + e.GetType().Name + ">";
        }
    }

    private static string KeyText(InternalEntityEntry entry)
    {
        var key = entry.EntityType.FindPrimaryKey();
        return key == null
            ? "(keyless)"
            : string.Join(", ", key.Properties.Select(p => p.Name + "=" + Format(entry[p])));
    }

    // ---------------------------------------------------------------- one check

    private sealed class Run
    {
        private readonly DbContext _context;
        private readonly Capture _capture;
        private readonly string _test;
        private readonly Stats _stats;
        private IStateManager _stateManager;
        private IStateManager _dbStateManager;
        private DbContext _db;
        private string _provider;
        private string _databaseService;
        private bool _autoDetect;
        private bool _lazyProxies;
        private List<InternalEntityEntry> _entries;

        public Run(DbContext context, Capture capture, string test, Stats stats)
        {
            _context = context;
            _capture = capture;
            _test = test;
            _stats = stats;
        }

        public void Execute()
        {
            _provider = _context.Database.ProviderName;
            if (_provider is not ("Microsoft.EntityFrameworkCore.Sqlite"
                or "Microsoft.EntityFrameworkCore.SqlServer"
                or "Microsoft.EntityFrameworkCore.InMemory"))
            {
                Skip(_stats, "provider " + _provider);
                return;
            }

            _stateManager = ((IDbContextDependencies)_context).StateManager;
            _entries = _stateManager.Entries.ToList();
            if (_entries.Count > TrackedLimit)
            {
                Skip(_stats, "too many tracked entities");
                return;
            }

            _autoDetect = _context.ChangeTracker.AutoDetectChangesEnabled;
            _databaseService = _context.GetService<Storage.IDatabase>().GetType().Name;
            _lazyProxies = _context.GetService<IDbContextOptions>().Extensions
                .Any(e => e.GetType().Name == "ProxiesOptionsExtension");

            Interlocked.Increment(ref _stats.Checked);
            Interlocked.Add(ref _stats.Entities, _entries.Count);

            Guard("check2", CheckSecondSave);
            Guard("check3", CheckConsistency);
            Guard("check1", CheckDatabase);
        }

        private void Guard(string where, Action action)
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                Interlocked.Increment(ref _stats.Errors);
                Error(_context, where, e);
            }
        }

        private void Violation(
            int check,
            string kind,
            InternalEntityEntry entry,
            string member,
            object expected,
            object actual,
            IPropertyBase property = null,
            string entityTypeName = null,
            string keyText = null)
        {
            if (property != null && member == property.Name)
            {
                for (IReadOnlyTypeBase declaring = property.DeclaringType; declaring is IReadOnlyComplexType complex; declaring = complex.ComplexProperty.DeclaringType)
                {
                    member = complex.ComplexProperty.Name + "." + member;
                }
            }

            Interlocked.Increment(ref _stats.Violations);
            var type = entityTypeName ?? entry.EntityType.DisplayName();
            var signature = $"{_test}|{check}|{kind}|{type}|{member}";
            if (Signatures.AddOrUpdate(signature, 1, (_, c) => c + 1) > 3)
            {
                return;
            }

            var record = new Dictionary<string, object>
            {
                ["test"] = _test,
                ["check"] = check,
                ["kind"] = kind,
                ["entityType"] = type,
                ["key"] = keyText ?? Safe(() => KeyText(entry)),
                ["member"] = member,
                ["tracked"] = expected is string es && es.StartsWith("#") ? es.Substring(1) : Format(expected),
                ["database"] = actual is string s && s.StartsWith("#") ? s.Substring(1) : Format(actual),
                ["state"] = entry?.EntityState.ToString(),
                ["savedNow"] = entry != null && _capture.Saved.Contains(entry),
                ["savedCount"] = _capture.Saved.Count,
                ["provider"] = _provider.Substring(_provider.LastIndexOf('.') + 1),
                ["databaseService"] = _databaseService,
                ["autoDetect"] = _autoDetect,
                ["context"] = _context.GetType().FullName,
                ["meta"] = property == null ? null : Safe(() => Describe(property)),
                ["knownFailureOnStack"] = _capture.Stack?.GetFrames().Any(f => f.GetMethod()?.DeclaringType?.FullName?.Contains("TestUtilities.KnownFailure") == true) == true,
                ["stack"] = Safe(Stack)
            };
            Append("violations", record);
        }

        private static string Safe(Func<string> f)
        {
            try
            {
                return f();
            }
            catch (Exception e)
            {
                return "<" + e.Message + ">";
            }
        }

        private string Stack()
        {
            var lines = new List<string>();
            foreach (var frame in _capture.Stack?.GetFrames() ?? [])
            {
                var method = frame.GetMethod();
                var type = method?.DeclaringType;
                var ns = type?.Namespace ?? "";
                if (type == null
                    || type.Assembly.GetName().Name is "Microsoft.EntityFrameworkCore" or "Microsoft.EntityFrameworkCore.Relational"
                    || ns.StartsWith("System") || ns.StartsWith("Xunit"))
                {
                    continue;
                }

                var file = frame.GetFileName();
                lines.Add(
                    type.FullName + "." + method.Name
                    + (file == null ? "" : " " + Path.GetFileName(file) + ":" + frame.GetFileLineNumber()));
                if (lines.Count == 10)
                {
                    break;
                }
            }

            return string.Join(" < ", lines);
        }

        private string Describe(IPropertyBase propertyBase)
        {
            var text = new StringBuilder(propertyBase.ClrType.ShortDisplayName());
            if (propertyBase.IsShadowProperty())
            {
                text.Append("; shadow");
            }

            if (propertyBase is not IProperty property)
            {
                return text.ToString();
            }

            if (property.ValueGenerated != ValueGenerated.Never)
            {
                text.Append("; ValueGenerated=" + property.ValueGenerated);
            }

            text.Append("; beforeSave=" + property.GetBeforeSaveBehavior() + "; afterSave=" + property.GetAfterSaveBehavior());
            if (property.IsKey())
            {
                text.Append("; key");
            }

            if (property.IsForeignKey())
            {
                text.Append("; fk");
            }

            if (property.IsConcurrencyToken)
            {
                text.Append("; concurrency");
            }

            var converter = property.GetTypeMapping()?.Converter ?? property.GetValueConverter();
            if (converter != null)
            {
                text.Append("; converter=" + converter.GetType().ShortDisplayName() + "->" + converter.ProviderClrType.ShortDisplayName());
            }

            if (_provider != "Microsoft.EntityFrameworkCore.InMemory")
            {
                var extensions = Type.GetType("Microsoft.EntityFrameworkCore.RelationalPropertyExtensions" + Relational);
                foreach (var name in new[] { "GetColumnName", "GetColumnType", "GetDefaultValueSql", "GetComputedColumnSql" })
                {
                    var method = extensions.GetMethods().FirstOrDefault(
                        m => m.Name == name && m.GetParameters().Length == 1
                            && m.GetParameters()[0].ParameterType == typeof(IReadOnlyProperty));
                    var value = method?.Invoke(null, [property]);
                    if (value != null)
                    {
                        text.Append("; " + name.Substring(3) + "=" + value);
                    }
                }

                var tryDefault = extensions.GetMethods().FirstOrDefault(
                    m => m.Name == "TryGetDefaultValue" && m.GetParameters().Length == 2);
                if (tryDefault != null)
                {
                    var args = new object[] { property, null };
                    if (tryDefault.Invoke(null, args) is true)
                    {
                        text.Append("; default=" + Format(args[1]));
                    }
                }
            }

            return text.ToString();
        }

        // ------------------------------------------------------------ reading values

        private bool CanRead(InternalEntityEntry entry, INavigationBase navigation)
        {
            if (!_lazyProxies || !entry.Entity.GetType().Assembly.IsDynamic)
            {
                return true;
            }

            return navigation.GetPropertyAccessMode() is PropertyAccessMode.Field or PropertyAccessMode.PreferField;
        }

        private static List<object> Targets(object value, INavigationBase navigation)
        {
            if (value == null)
            {
                return [];
            }

            return navigation.IsCollection
                ? ((IEnumerable)value).Cast<object>().ToList()
                : [value];
        }

        private static bool Same(IProperty property, object a, object b, bool key = false)
        {
            var comparer = key ? property.GetKeyValueComparer() : property.GetValueComparer();
            return comparer.Equals(a, b) || (property.ClrType == typeof(object) && Equals(a, b));
        }

        // ------------------------------------------------------------ check 2

        private void CheckSecondSave()
        {
            foreach (var entry in _entries)
            {
                if (entry.EntityState != EntityState.Unchanged)
                {
                    var modified = entry.EntityState == EntityState.Modified
                        ? string.Join(",", entry.EntityType.GetFlattenedProperties().Where(entry.IsModified).Select(p => p.Name))
                        : "";
                    Violation(2, "state-" + entry.EntityState, entry, modified, "#Unchanged", "#" + entry.EntityState + " " + modified);
                }

                if (entry.EntityState is EntityState.Deleted or EntityState.Detached)
                {
                    continue;
                }

                foreach (var property in entry.EntityType.GetFlattenedProperties())
                {
                    if (entry.HasTemporaryValue(property))
                    {
                        Violation(2, "temporary-value", entry, property.Name, entry[property], "#temporary", property);
                    }

                    if (entry.IsConceptualNull(property))
                    {
                        Violation(2, "conceptual-null", entry, property.Name, "#null", entry[property], property);
                    }

                    if (property.GetOriginalValueIndex() >= 0 && entry.IsLoaded(property))
                    {
                        var current = entry.GetCurrentValue(property);
                        var original = entry.GetOriginalValue(property);
                        if (!Same(property, current, original))
                        {
                            Violation(2, "current-differs-from-original", entry, property.Name, current, "#original " + Format(original), property);
                        }
                    }

                    if (entry.HasRelationshipSnapshot && property.GetRelationshipIndex() >= 0 && (property.IsKey() || property.IsForeignKey()))
                    {
                        var current = entry.GetCurrentValue(property);
                        var snapshot = entry.GetRelationshipSnapshotValue(property);
                        if (!Same(property, current, snapshot, key: true))
                        {
                            Violation(2, "key-differs-from-relationship-snapshot", entry, property.Name, current, "#snapshot " + Format(snapshot), property);
                        }
                    }
                }

                foreach (var navigation in entry.EntityType.GetNavigations().Cast<INavigationBase>().Concat(entry.EntityType.GetSkipNavigations()))
                {
                    if (!entry.HasRelationshipSnapshot || navigation.GetRelationshipIndex() < 0 || !CanRead(entry, navigation))
                    {
                        continue;
                    }

                    var current = Targets(entry[navigation], navigation);
                    var snapshot = Targets(entry.GetRelationshipSnapshotValue(navigation), navigation);
                    var currentSet = new HashSet<object>(current, ReferenceEqualityComparer.Instance);
                    var snapshotSet = new HashSet<object>(snapshot, ReferenceEqualityComparer.Instance);
                    var added = current.Where(c => !snapshotSet.Contains(c)).ToList();
                    var removed = snapshot.Where(c => !currentSet.Contains(c)).ToList();
                    if (added.Count > 0 || removed.Count > 0)
                    {
                        var states = added.Concat(removed)
                            .Select(t => t == null ? "null" : Find(t, navigation.TargetEntityType)?.EntityState.ToString() ?? "untracked")
                            .ToList();
                        // A second DetectChanges ignores an old target that is no longer tracked.
                        var kind = added.Count == 0 && states.All(x => x is "untracked" or "Detached")
                            ? "snapshot-holds-detached-entity"
                            : "navigation-differs-from-snapshot";
                        Violation(2, kind, entry, navigation.Name,
                            "#current has " + current.Count,
                            "#snapshot has " + snapshot.Count + "; +" + added.Count + " -" + removed.Count + " (" + string.Join(",", states.Distinct()) + ")");
                    }
                }

                CheckComplexSnapshot(entry, entry, "");
            }
        }

        private void CheckComplexSnapshot(InternalEntryBase entry, InternalEntityEntry owner, string path)
        {
            foreach (var complexProperty in entry.StructuralType.GetFlattenedComplexProperties())
            {
                var name = path + complexProperty.Name;
                if (complexProperty.GetOriginalValueIndex() < 0 || !entry.HasOriginalValuesSnapshot)
                {
                    continue;
                }

                var current = entry[complexProperty];
                var original = entry.GetOriginalValue((IPropertyBase)complexProperty);
                if (!complexProperty.IsCollection)
                {
                    if ((current == null) != (original == null))
                    {
                        Violation(2, "complex-null-differs-from-original", owner, name, current, "#original " + Format(original));
                    }

                    continue;
                }

                var currentList = (current as IEnumerable)?.Cast<object>().ToList();
                var originalList = (original as IEnumerable)?.Cast<object>().ToList();
                if ((currentList == null) != (originalList == null)
                    || (currentList != null
                        && (currentList.Count != originalList.Count
                            || currentList.Where((c, i) => !ReferenceEquals(c, originalList[i])).Any())))
                {
                    Violation(2, "complex-collection-differs-from-original", owner, name, current, "#original " + Format(original));
                    continue;
                }

                if (currentList == null)
                {
                    continue;
                }

                var entries = entry.GetComplexCollectionEntries(complexProperty);
                for (var i = 0; i < currentList.Count && i < entries.Count; i++)
                {
                    var element = entries[i];
                    if (element == null || currentList[i] == null)
                    {
                        continue;
                    }

                    var elementName = name + "[" + i + "].";
                    if (element.EntityState != EntityState.Unchanged)
                    {
                        Violation(2, "complex-element-state-" + element.EntityState, owner, name, "#Unchanged", "#" + element.EntityState);
                        continue;
                    }

                    foreach (var property in element.StructuralType.GetFlattenedProperties())
                    {
                        if (property.GetOriginalValueIndex() < 0)
                        {
                            continue;
                        }

                        var value = element[property];
                        var old = element.GetOriginalValue((IPropertyBase)property);
                        if (!Same(property, value, old))
                        {
                            Violation(2, "complex-current-differs-from-original", owner, elementName + property.Name, value, "#original " + Format(old), property);
                        }
                    }

                    CheckComplexSnapshot(element, owner, elementName);
                }
            }
        }

        // ------------------------------------------------------------ check 3

        private InternalEntityEntry Find(object entity, IEntityType type)
            => _stateManager.TryGetEntry(entity, type, throwOnTypeMismatch: false)
                ?? _stateManager.TryGetEntry(entity, throwOnNonUniqueness: false);

        private void CheckConsistency()
        {
            var live = _entries.Where(e => e.EntityState is not (EntityState.Deleted or EntityState.Detached)).ToList();
            foreach (var entry in live)
            {
                foreach (var navigation in entry.EntityType.GetNavigations().Cast<INavigationBase>().Concat(entry.EntityType.GetSkipNavigations()))
                {
                    if (!CanRead(entry, navigation))
                    {
                        continue;
                    }

                    foreach (var target in Targets(entry[navigation], navigation))
                    {
                        if (target == null)
                        {
                            Violation(3, "navigation-holds-null", entry, navigation.Name, "#entity", "#null");
                            continue;
                        }

                        var targetEntry = Find(target, navigation.TargetEntityType);
                        if (targetEntry == null || targetEntry.EntityState is EntityState.Detached or EntityState.Deleted)
                        {
                            Violation(3, "navigation-holds-" + (targetEntry == null ? "untracked" : targetEntry.EntityState.ToString()),
                                entry, navigation.Name, "#tracked entity", target);
                        }
                    }
                }

                foreach (var foreignKey in entry.EntityType.GetForeignKeys())
                {
                    var principal = _stateManager.FindPrincipal(entry, foreignKey);
                    var toPrincipal = foreignKey.DependentToPrincipal;
                    var fkText = string.Join(",", foreignKey.Properties.Select(p => p.Name));
                    if (principal == null && foreignKey.IsOwnership)
                    {
                        Violation(3, "owned-without-tracked-owner", entry, fkText, "#tracked owner", "#none");
                    }

                    if (toPrincipal != null && CanRead(entry, toPrincipal))
                    {
                        var value = entry[toPrincipal];
                        if (principal != null && !ReferenceEquals(value, principal.Entity))
                        {
                            Violation(3, value == null ? "reference-null-but-fk-principal-tracked" : "reference-disagrees-with-fk",
                                entry, toPrincipal.Name, "#principal " + KeyText(principal),
                                "#" + (value == null ? "null" : Describe(value, toPrincipal.TargetEntityType)) + " (fk " + fkText + "=" + string.Join(",", foreignKey.Properties.Select(p => Format(entry[p]))) + ")");
                        }
                        else if (principal == null && value != null)
                        {
                            Violation(3, "reference-set-but-fk-matches-no-principal", entry, toPrincipal.Name,
                                "#fk " + string.Join(",", foreignKey.Properties.Select(p => Format(entry[p]))),
                                "#" + Describe(value, toPrincipal.TargetEntityType));
                        }
                    }

                    var toDependent = foreignKey.PrincipalToDependent;
                    if (principal != null && toDependent != null && CanRead(principal, toDependent)
                        && principal.EntityState is not (EntityState.Deleted or EntityState.Detached))
                    {
                        var targets = Targets(principal[toDependent], toDependent);
                        if (!targets.Any(t => ReferenceEquals(t, entry.Entity)))
                        {
                            Violation(3, "dependent-missing-from-principal-navigation", principal, toDependent.Name,
                                "#contains " + entry.EntityType.DisplayName() + " " + KeyText(entry), "#" + targets.Count + " others");
                        }
                    }
                }

                foreach (var foreignKey in entry.EntityType.GetReferencingForeignKeys())
                {
                    var toDependent = foreignKey.PrincipalToDependent;
                    if (toDependent == null || !CanRead(entry, toDependent))
                    {
                        continue;
                    }

                    foreach (var target in Targets(entry[toDependent], toDependent))
                    {
                        var targetEntry = target == null ? null : Find(target, foreignKey.DeclaringEntityType);
                        if (targetEntry == null || targetEntry.EntityState is EntityState.Detached or EntityState.Deleted)
                        {
                            continue;
                        }

                        var principal = _stateManager.FindPrincipal(targetEntry, foreignKey);
                        if (!ReferenceEquals(principal, entry))
                        {
                            Violation(3, "principal-navigation-disagrees-with-fk", entry, toDependent.Name,
                                "#dependent " + KeyText(targetEntry) + " has this principal's key",
                                "#fk " + string.Join(",", foreignKey.Properties.Select(p => Format(targetEntry[p]))));
                        }
                    }
                }
            }

            CheckJoins(live);
        }

        private string Describe(object entity, IEntityType type)
        {
            var entry = Find(entity, type);
            return entry == null ? "untracked " + Format(entity) : entry.EntityType.DisplayName() + " " + KeyText(entry) + " " + entry.EntityState;
        }

        private void CheckJoins(List<InternalEntityEntry> live)
        {
            var skips = live.Select(e => e.EntityType).Distinct().SelectMany(t => t.GetSkipNavigations()).Distinct().ToList();
            foreach (var skip in skips)
            {
                if (skip.Inverse == null)
                {
                    continue;
                }

                var pairs = new HashSet<(object, object)>();
                foreach (var join in live)
                {
                    if (!skip.JoinEntityType.IsAssignableFrom(join.EntityType))
                    {
                        continue;
                    }

                    var left = _stateManager.FindPrincipal(join, skip.ForeignKey);
                    var right = _stateManager.FindPrincipal(join, skip.Inverse.ForeignKey);
                    if (left == null || right == null
                        || left.EntityState == EntityState.Deleted || right.EntityState == EntityState.Deleted
                        || !skip.DeclaringEntityType.IsAssignableFrom(left.EntityType))
                    {
                        continue;
                    }

                    pairs.Add((left.Entity, right.Entity));
                    if (CanRead(left, skip)
                        && !Targets(left[skip], skip).Any(t => ReferenceEquals(t, right.Entity)))
                    {
                        Violation(3, "join-entry-missing-from-skip-navigation", left, skip.Name,
                            "#contains " + KeyText(right), "#join " + KeyText(join));
                    }
                }

                foreach (var entry in live)
                {
                    if (!skip.DeclaringEntityType.IsAssignableFrom(entry.EntityType) || !CanRead(entry, skip))
                    {
                        continue;
                    }

                    foreach (var target in Targets(entry[skip], skip))
                    {
                        var targetEntry = target == null ? null : Find(target, skip.TargetEntityType);
                        if (targetEntry == null || targetEntry.EntityState is EntityState.Detached or EntityState.Deleted)
                        {
                            continue;
                        }

                        if (!pairs.Contains((entry.Entity, targetEntry.Entity)))
                        {
                            Violation(3, "skip-navigation-without-join-entry", entry, skip.Name,
                                "#join entry for " + KeyText(targetEntry), "#none tracked");
                        }
                    }
                }
            }
        }

        // ------------------------------------------------------------ check 1

        private void CheckDatabase()
        {
            var targets = _entries
                .Where(e => e.EntityState is not (EntityState.Deleted or EntityState.Detached or EntityState.Added)
                    && !e.EntityType.IsOwned()
                    && e.EntityType.FindPrimaryKey() != null
                    && e.EntityType.FindAnnotation("Relational:ViewName")?.Value == null)
                .ToList();

            var deleted = _capture.Deleted
                .Where(d => Safe(() => _stateManager.TryGetEntry(d.Type.FindPrimaryKey(), d.Key) == null ? "gone" : "reused") == "gone")
                .ToList();

            if (targets.Count == 0 && deleted.Count == 0)
            {
                return;
            }

            // Querying under an ambient transaction enlists a second context in it, which changes what the test sees.
            if (System.Transactions.Transaction.Current != null)
            {
                Skip(_stats, "database comparison under an ambient transaction");
                return;
            }

            using var db = CreateContext();
            _db = db;
            _dbStateManager = ((IDbContextDependencies)db).StateManager;

            var byRoot = targets.Select(e => (Root: e.EntityType.GetRootType(), Entry: e, Type: (IEntityType)e.EntityType, Key: (object[])null, Text: (string)null))
                .Concat(deleted.Select(d => (Root: d.Type.GetRootType(), Entry: (InternalEntityEntry)null, d.Type, d.Key, d.Text)))
                .GroupBy(t => t.Root);

            foreach (var group in byRoot)
            {
                Guard("query " + _provider + " " + group.Key.DisplayName(), () =>
                {
                    var items = group.ToList();
                    var root = (IEntityType)group.Key;
                    var key = root.FindPrimaryKey();
                    var keys = items.Select(i => i.Entry == null ? i.Key : key.Properties.Select(p => i.Entry[p]).ToArray()).ToList();
                    var load = typeof(Run).GetMethod(nameof(Load), BindingFlags.NonPublic | BindingFlags.Instance)
                        .MakeGenericMethod(root.ClrType);
                    if (keys.Count <= PerKeyLimit)
                    {
                        foreach (var values in keys)
                        {
                            load.Invoke(this, [root, values]);
                        }
                    }
                    else
                    {
                        load.Invoke(this, [root, null]);
                    }

                    for (var i = 0; i < items.Count; i++)
                    {
                        var item = items[i];
                        var found = keys[i].Any(v => v == null) ? null : _dbStateManager.TryGetEntry(key, keys[i]);
                        if (item.Entry == null)
                        {
                            if (found != null && item.Type.IsAssignableFrom(found.EntityType))
                            {
                                Violation(1, "deleted-but-still-in-database", null, "", "#deleted", "#found",
                                    entityTypeName: item.Type.DisplayName(), keyText: item.Text);
                            }
                        }
                        else if (found == null)
                        {
                            Violation(1, "not-in-database", item.Entry, "", "#tracked", "#no row for key");
                        }
                        else
                        {
                            Compare(item.Entry, found, item.Entry, "");
                        }
                    }
                });
            }
        }

        private void Load<TEntity>(IEntityType entityType, object[] keyValues)
            where TEntity : class
        {
            IQueryable<TEntity> query = entityType.HasSharedClrType
                ? _db.Set<TEntity>(entityType.Name)
                : _db.Set<TEntity>();
            query = query.IgnoreQueryFilters().IgnoreAutoIncludes().AsTracking();
            if (keyValues != null)
            {
                var parameter = Expression.Parameter(typeof(TEntity), "e");
                Expression body = null;
                var properties = entityType.FindPrimaryKey().Properties;
                for (var i = 0; i < properties.Count; i++)
                {
                    var property = properties[i];
                    var holderType = typeof(Holder<>).MakeGenericType(property.ClrType);
                    var holder = Activator.CreateInstance(holderType);
                    holderType.GetField("Value").SetValue(holder, keyValues[i]);
                    var left = Expression.Call(
                        typeof(EF), nameof(EF.Property), [property.ClrType], parameter, Expression.Constant(property.Name));
                    var right = Expression.Field(Expression.Constant(holder), "Value");
                    Expression equal;
                    try
                    {
                        equal = Expression.Equal(left, right);
                    }
                    catch (InvalidOperationException)
                    {
                        equal = Expression.Call(
                            typeof(object), nameof(object.Equals), null,
                            Expression.Convert(left, typeof(object)), Expression.Convert(right, typeof(object)));
                    }

                    body = body == null ? equal : Expression.AndAlso(body, equal);
                }

                query = query.Where(Expression.Lambda<Func<TEntity, bool>>(body, parameter));
            }

            query.ToList();
        }

        private void CompareProperty(InternalEntityEntry owner, IProperty property, string name, object tracked, object stored, string where)
        {
            if (Same(property, tracked, stored))
            {
                if (tracked is DateTimeOffset a && stored is DateTimeOffset b && a.Offset != b.Offset)
                {
                    Violation(1, "offset-differs", owner, name, tracked, stored, property);
                }

                return;
            }

            var kind = where + "value-differs";
            try
            {
                var converter = property.GetTypeMapping()?.Converter;
                if (converter != null)
                {
                    var x = converter.ConvertToProvider(tracked);
                    var y = converter.ConvertToProvider(stored);
                    if (property.GetProviderValueComparer().Equals(x, y))
                    {
                        kind = where + "value-differs-but-same-provider-value";
                    }
                }
            }
            catch
            {
            }

            Violation(1, kind, owner, name, tracked, stored, property);
        }

        private void Compare(InternalEntityEntry tracked, InternalEntityEntry stored, InternalEntityEntry report, string path)
        {
            if (tracked.EntityType != stored.EntityType)
            {
                Violation(1, "type-differs", tracked, path, "#" + tracked.EntityType.DisplayName(), "#" + stored.EntityType.DisplayName());
                return;
            }

            foreach (var property in tracked.EntityType.GetFlattenedProperties())
            {
                if (!tracked.IsLoaded(property) || IsOrdinal(property) || !property.IsAutoLoaded)
                {
                    continue;
                }

                CompareProperty(tracked, property, property.Name, tracked.GetCurrentValue(property), stored.GetCurrentValue(property), "");
            }

            foreach (var complexProperty in tracked.EntityType.GetFlattenedComplexProperties())
            {
                var a = tracked[complexProperty];
                var b = stored[complexProperty];
                if (!complexProperty.IsCollection)
                {
                    if ((a == null) != (b == null))
                    {
                        Violation(1, "complex-null-differs", tracked, complexProperty.Name, a, b, complexProperty);
                    }
                }
                else
                {
                    CompareComplexCollection(tracked, (IComplexType)complexProperty.ComplexType, a, b, complexProperty.Name);
                }
            }

            foreach (var navigation in tracked.EntityType.GetNavigations())
            {
                var foreignKey = navigation.ForeignKey;
                if (!foreignKey.IsOwnership || navigation.IsOnDependent || !CanRead(tracked, navigation))
                {
                    continue;
                }

                var targetType = navigation.TargetEntityType;
                var trackedItems = Targets(tracked[navigation], navigation)
                    .Select(t => t == null ? null : Find(t, targetType))
                    .ToList();
                var storedItems = Targets(stored[navigation], navigation)
                    .Select(t => t == null ? null : _dbStateManager.TryGetEntry(t, targetType, throwOnTypeMismatch: false)
                        ?? _dbStateManager.TryGetEntry(t, throwOnNonUniqueness: false))
                    .ToList();
                var name = path + navigation.Name;

                if (trackedItems.Any(t => t == null) || storedItems.Any(t => t == null))
                {
                    Violation(1, "owned-item-not-tracked", tracked, name,
                        "#" + trackedItems.Count(t => t != null) + "/" + trackedItems.Count,
                        "#" + storedItems.Count(t => t != null) + "/" + storedItems.Count);
                    continue;
                }

                if (trackedItems.Count != storedItems.Count)
                {
                    Violation(1, navigation.IsCollection ? "owned-count-differs" : "owned-null-differs", tracked, name,
                        "#" + trackedItems.Count + " " + string.Join("; ", trackedItems.Take(5).Select(KeyText)),
                        "#" + storedItems.Count + " " + string.Join("; ", storedItems.Take(5).Select(KeyText)));
                }

                if (!navigation.IsCollection)
                {
                    if (trackedItems.Count == 1 && storedItems.Count == 1)
                    {
                        Compare(trackedItems[0], storedItems[0], report, name + ".");
                    }
                }
                else if (IsJson(targetType))
                {
                    for (var i = 0; i < Math.Min(trackedItems.Count, storedItems.Count); i++)
                    {
                        Compare(trackedItems[i], storedItems[i], report, name + "[" + i + "].");
                    }
                }
                else
                {
                    var key = targetType.FindPrimaryKey();
                    var unmatched = storedItems.ToList();
                    foreach (var item in trackedItems)
                    {
                        var match = unmatched.FirstOrDefault(
                            u => key.Properties.All(p => Same(p, item[p], u[p], key: true)));
                        if (match == null)
                        {
                            Violation(1, "owned-item-not-in-database", item, name, "#" + KeyText(item),
                                "#has " + string.Join("; ", storedItems.Take(8).Select(KeyText)));
                        }
                        else
                        {
                            unmatched.Remove(match);
                            Compare(item, match, report, name + "[].");
                        }
                    }

                    foreach (var extra in unmatched)
                    {
                        Violation(1, "owned-item-only-in-database", tracked, name, "#none", "#" + KeyText(extra));
                    }
                }
            }
        }

        private static bool IsOrdinal(IProperty property)
            => property.Name == "__synthesizedOrdinal";

        private static bool IsJson(IEntityType entityType)
            => entityType.FindAnnotation("Relational:ContainerColumnName") != null
                || entityType.FindOwnership() is { } o && IsJson(o.PrincipalEntityType);

        private void CompareComplexCollection(InternalEntityEntry owner, IComplexType type, object a, object b, string name)
        {
            var x = (a as IEnumerable)?.Cast<object>().ToList();
            var y = (b as IEnumerable)?.Cast<object>().ToList();
            if ((x == null) != (y == null))
            {
                Violation(1, (x ?? y).Count == 0 ? "complex-collection-null-vs-empty" : "complex-collection-null-differs", owner, name, a, b);
                return;
            }

            if (x == null)
            {
                return;
            }

            if (x.Count != y.Count)
            {
                Violation(1, "complex-collection-count-differs", owner, name, a, b);
                return;
            }

            for (var i = 0; i < x.Count; i++)
            {
                CompareObjects(owner, type, x[i], y[i], name + "[" + i + "]");
            }
        }

        private void CompareObjects(InternalEntityEntry owner, IComplexType type, object a, object b, string name)
        {
            if (a == null || b == null)
            {
                if ((a == null) != (b == null))
                {
                    Violation(1, "complex-element-null-differs", owner, name, a, b);
                }

                return;
            }

            foreach (var property in type.GetProperties())
            {
                if (!property.IsShadowProperty())
                {
                    CompareProperty(
                        owner, property, name + "." + property.Name,
                        property.GetGetter().GetClrValue(a), property.GetGetter().GetClrValue(b), "complex-element-");
                }
            }

            foreach (var complexProperty in type.GetComplexProperties())
            {
                var x = complexProperty.GetGetter().GetClrValue(a);
                var y = complexProperty.GetGetter().GetClrValue(b);
                var path = name + "." + complexProperty.Name;
                if (complexProperty.IsCollection)
                {
                    CompareComplexCollection(owner, complexProperty.ComplexType, x, y, path);
                }
                else
                {
                    CompareObjects(owner, complexProperty.ComplexType, x, y, path);
                }
            }
        }

        // ------------------------------------------------------------ the second context

        private sealed class CheckContext(DbContextOptions<CheckContext> options) : DbContext(options);

        private DbContext CreateContext()
        {
            var options = _context.GetService<IDbContextOptions>();
            var core = options.FindExtension<CoreOptionsExtension>();
            var model = _context.Model;

            object relationalConnection = null;
            DbConnection connection = null;
            DbTransaction transaction = null;
            var relational = _provider != "Microsoft.EntityFrameworkCore.InMemory";
            if (relational)
            {
                var connectionType = Type.GetType("Microsoft.EntityFrameworkCore.Storage.IRelationalConnection" + Relational);
                relationalConnection = ((IInfrastructure<IServiceProvider>)_context).Instance.GetService(connectionType);
                var current = connectionType.GetProperty("CurrentTransaction")
                    ?? Type.GetType("Microsoft.EntityFrameworkCore.Storage.IRelationalTransactionManager" + Relational)
                        ?.GetProperty("CurrentTransaction")
                    ?? typeof(Storage.IDbContextTransactionManager).GetProperty("CurrentTransaction");
                if (current.GetValue(relationalConnection) is IInfrastructure<DbTransaction> accessor)
                {
                    transaction = accessor.Instance;
                }

                connection = transaction?.Connection;
                if (connection == null)
                {
                    // Don't make the test's context create its connection just for the check.
                    FieldInfo field = null;
                    for (var t = relationalConnection.GetType(); t != null && field == null; t = t.BaseType)
                    {
                        field = t.GetField("_connection", BindingFlags.NonPublic | BindingFlags.Instance);
                    }

                    connection = (DbConnection)field?.GetValue(relationalConnection);
                }
            }

            var extensions = new List<IDbContextOptionsExtension>();
            var shape = new StringBuilder(_provider);
            foreach (var extension in options.Extensions)
            {
                if (extension is CoreOptionsExtension)
                {
                    continue;
                }

                var copy = extension;
                var isRelational = false;
                for (var t = extension.GetType(); t != null; t = t.BaseType)
                {
                    isRelational |= t.FullName == "Microsoft.EntityFrameworkCore.Infrastructure.RelationalOptionsExtension";
                }

                if (isRelational)
                {
                    var type = extension.GetType();
                    if (connection != null)
                    {
                        copy = Invoke(copy, "WithConnectionString", typeof(string), null);
                        copy = Invoke(copy, "WithConnection", typeof(DbConnection), connection);
                    }

                    Func<Storage.ExecutionStrategyDependencies, Storage.IExecutionStrategy> strategy
                        = d => new Storage.NonRetryingExecutionStrategy(d);
                    copy = Invoke(copy, "WithExecutionStrategyFactory", strategy.GetType(), strategy);
                }

                extensions.Add(copy);
                shape.Append('|').Append(extension.GetType().FullName).Append(':').Append(extension.Info.GetServiceProviderHashCode());
            }

            var newCore = new CoreOptionsExtension()
                .WithModel(model)
                .WithWarningsConfiguration(
                    new WarningsConfiguration().TryWithExplicit(CoreEventId.ManyServiceProvidersCreatedWarning, WarningBehavior.Ignore));

            // Applied to the services below. EF Core rejects options that have both replaced services and a service provider.
            var replaced = core?.ReplacedServices;
            if (replaced != null)
            {
                foreach (var (service, implementation) in replaced)
                {
                    shape.Append('|').Append(service.Item1.Name).Append('=').Append(implementation.Name);
                }
            }

            object storeCache = null;
            Type storeCacheType = null;
            if (!relational)
            {
                storeCacheType = options.Extensions.First(e => e.Info.IsDatabaseProvider).GetType().Assembly
                    .GetType("Microsoft.EntityFrameworkCore.InMemory.Storage.Internal.IInMemoryDatabaseRootCache", throwOnError: true);
                storeCache = ((IInfrastructure<IServiceProvider>)_context).Instance.GetService(storeCacheType);
                shape.Append('|').Append(RuntimeHelpers.GetHashCode(storeCache));
            }

            var serviceProvider = Providers.GetOrCreateValue(model).GetOrAdd(
                shape.ToString(),
                _ =>
                {
                    var services = new ServiceCollection();
                    var listener = new DiagnosticListener("EFSaveCheck");
                    services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
                    services.AddSingleton<DiagnosticSource>(listener);
                    services.AddSingleton(listener);
                    if (storeCache != null)
                    {
                        services.AddSingleton(storeCacheType, storeCache);
                    }

                    foreach (var extension in extensions)
                    {
                        extension.ApplyServices(services);
                    }

                    if (replaced != null)
                    {
                        var updated = new ServiceCollection();
                        foreach (var descriptor in services)
                        {
                            if (replaced.TryGetValue((descriptor.ServiceType, descriptor.ImplementationType), out var replacement)
                                || replaced.TryGetValue((descriptor.ServiceType, null), out replacement))
                            {
                                ((IList<ServiceDescriptor>)updated).Add(
                                    new ServiceDescriptor(descriptor.ServiceType, replacement, descriptor.Lifetime));
                            }
                            else
                            {
                                ((IList<ServiceDescriptor>)updated).Add(descriptor);
                            }
                        }

                        services = updated;
                    }

                    return services.BuildServiceProvider();
                });

            var builder = new DbContextOptionsBuilder<CheckContext>();
            var infrastructure = (IDbContextOptionsBuilderInfrastructure)builder;
            var add = typeof(IDbContextOptionsBuilderInfrastructure).GetMethod(nameof(IDbContextOptionsBuilderInfrastructure.AddOrUpdateExtension));
            foreach (var extension in extensions)
            {
                add.MakeGenericMethod(extension.GetType()).Invoke(infrastructure, [extension]);
            }

            infrastructure.AddOrUpdateExtension(newCore.WithInternalServiceProvider(serviceProvider));

            var db = new CheckContext(builder.Options);
            db.ChangeTracker.LazyLoadingEnabled = false;
            db.ChangeTracker.CascadeDeleteTiming = ChangeTracking.CascadeTiming.Never;
            db.ChangeTracker.DeleteOrphansTiming = ChangeTracking.CascadeTiming.Never;
            if (transaction != null)
            {
                var use = Type.GetType("Microsoft.EntityFrameworkCore.RelationalDatabaseFacadeExtensions" + Relational)
                    .GetMethod("UseTransaction", [typeof(Infrastructure.DatabaseFacade), typeof(DbTransaction)]);
                use.Invoke(null, [db.Database, transaction]);
            }

            return db;
        }

        private static IDbContextOptionsExtension Invoke(IDbContextOptionsExtension extension, string name, Type parameterType, object value)
        {
            var method = extension.GetType().GetMethod(name, [parameterType]);
            return (IDbContextOptionsExtension)method.Invoke(extension, [value]);
        }
    }

    private sealed class Holder<T>
    {
        public T Value;
    }
}
