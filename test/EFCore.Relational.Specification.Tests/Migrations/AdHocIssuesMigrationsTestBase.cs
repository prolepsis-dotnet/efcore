// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.EntityFrameworkCore.Design.Internal;
using Microsoft.EntityFrameworkCore.Migrations.Design;
using Microsoft.EntityFrameworkCore.Migrations.Internal;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

public abstract class AdHocIssuesMigrationsTestBase(NonSharedFixture fixture)
    : NonSharedModelTestBase(fixture), IClassFixture<NonSharedFixture>
{
    protected override string NonSharedStoreName
        => "AdHocIssuesMigrationsTest";

    protected abstract TestHelpers TestHelpers { get; }

    #region Owned_type_on_two_TPH_subtypes_keeps_its_column_name

    [Fact]
    public virtual async Task Owned_type_on_two_TPH_subtypes_keeps_its_column_name()
    {
        var contextFactory = await InitializeNonSharedTest<ContextSharedOwnedType>();

        KnownFailure.Run(
            "prolepsis-dotnet/efcore#208", "\"Address_Address_City\"", () =>
            {
                using var context = contextFactory.CreateDbContext();
                var model = context.GetService<IDesignTimeModel>().Model;

                // The column names that 9.0 gave. Another name means that the data of an existing database is no longer read.
                Assert.Equal(
                    ["Address_City", "Address_City"],
                    [
                        GetCityColumnName(typeof(ContextSharedOwnedType.Order)),
                        GetCityColumnName(typeof(ContextSharedOwnedType.Invoice))
                    ]);

                string GetCityColumnName(Type ownerType)
                {
                    var ownedType = model.FindEntityType(ownerType).FindNavigation("Address").TargetEntityType;

                    return ownedType.FindProperty("City")
                        .GetColumnName(StoreObjectIdentifier.Create(ownedType, StoreObjectType.Table).Value);
                }
            });
    }

    protected class ContextSharedOwnedType(DbContextOptions options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Document>();
            modelBuilder.Entity<Order>().OwnsOne(e => e.Address).Property(e => e.City).IsRequired();
            modelBuilder.Entity<Invoice>().OwnsOne(e => e.Address).Property(e => e.City).IsRequired();
        }

        public class Address
        {
            public string City { get; set; }
        }

        public abstract class Document
        {
            public int Id { get; set; }
        }

        public class Order : Document
        {
            public Address Address { get; set; }
        }

        public class Invoice : Document
        {
            public Address Address { get; set; }
        }
    }

    #endregion

    #region Snapshot_keeps_the_column_names_of_complex_properties_on_TPH_subtypes

    [Fact]
    public virtual async Task Snapshot_keeps_the_column_names_of_complex_properties_on_TPH_subtypes()
    {
        var contextFactory = await InitializeNonSharedTest<ContextSharedComplexType>();

        KnownFailure.Run(
            "prolepsis-dotnet/efcore#209", "add Order_Address_City", () =>
            {
                using var context = contextFactory.CreateDbContext();
                var model = context.GetService<IDesignTimeModel>().Model;
                var snapshotModel = RoundTripThroughSnapshot(context, model);

                var operations = context.GetService<IMigrationsModelDiffer>()
                    .GetDifferences(snapshotModel.GetRelationalModel(), model.GetRelationalModel());

                Assert.Empty(operations.Select(o => o is AddColumnOperation add ? "add " + add.Name : o.GetType().Name));
            });
    }

    protected class ContextSharedComplexType(DbContextOptions options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Document>();
            modelBuilder.Entity<Order>().ComplexProperty(e => e.Address, b => b.IsRequired().Property(a => a.City).IsRequired());
            modelBuilder.Entity<Invoice>().ComplexProperty(e => e.Address, b => b.IsRequired().Property(a => a.City).IsRequired());
        }

        public class Address
        {
            public string City { get; set; }
        }

        public abstract class Document
        {
            public int Id { get; set; }
        }

        public class Order : Document
        {
            public Address Address { get; set; }
        }

        public class Invoice : Document
        {
            public Address Address { get; set; }
        }
    }

    #endregion

    private IModel RoundTripThroughSnapshot(DbContext context, IModel model)
    {
        var code = TestHelpers.CreateDesignServiceProvider().GetRequiredService<IMigrationsCodeGenerator>()
            .GenerateSnapshot(modelSnapshotNamespace: null, typeof(DbContext), "Snapshot", model);

        var build = new BuildSource { Sources = { { "Snapshot.cs", code } } };
        build.References.Add(BuildReference.ByName("Microsoft.EntityFrameworkCore"));
        build.References.Add(BuildReference.ByName("Microsoft.EntityFrameworkCore.Abstractions"));
        build.References.Add(BuildReference.ByName("Microsoft.EntityFrameworkCore.Relational"));
        build.References.Add(BuildReference.ByName(context.GetService<IDatabaseProvider>().Name));

        var snapshot = (ModelSnapshot)Activator.CreateInstance(build.BuildInMemory().GetType("Snapshot"));

        return new SnapshotModelProcessor(new TestOperationReporter(), context.GetService<IModelRuntimeInitializer>())
            .Process(snapshot.Model);
    }
}
