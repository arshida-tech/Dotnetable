using System.Collections;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Update;

namespace Dotnetable.Infrastructure.Data;

/// <summary>
/// Plesk creates each SQL login with its own default schema (for example <c>usr_arshida</c>).
/// Existing migrations omit the schema, so SQL Server would create those tables there.
/// This generator writes them into <c>dbo</c>. PostgreSQL and MySQL never use this type.
/// </summary>
public sealed class SqlServerDboMigrationsSqlGenerator : SqlServerMigrationsSqlGenerator
{
    public const string SchemaName = "dbo";

    public SqlServerDboMigrationsSqlGenerator(
        MigrationsSqlGeneratorDependencies dependencies,
        ICommandBatchPreparer commandBatchPreparer)
        : base(dependencies, commandBatchPreparer)
    {
    }

    public static void Apply(DbContextOptionsBuilder options)
        => options.ReplaceService<IMigrationsSqlGenerator, SqlServerDboMigrationsSqlGenerator>();

    public override IReadOnlyList<MigrationCommand> Generate(
        IReadOnlyList<MigrationOperation> operations,
        IModel? model = null,
        MigrationsSqlGenerationOptions options = MigrationsSqlGenerationOptions.Default)
    {
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var operation in operations)
            ForceDbo(operation, seen);

        return base.Generate(operations, model, options);
    }

    private static void ForceDbo(object node, HashSet<object> seen)
    {
        if (!seen.Add(node))
            return;

        foreach (var property in node.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public))
        {
            if (!property.CanRead)
                continue;

            // Null schema means "the login's default schema". On Plesk that is the username
            // schema, not dbo. A null NewSchema is worse: SQL Server then runs
            // ALTER SCHEMA <SCHEMA_NAME()> TRANSFER and moves the table out of dbo
            // on a later rename. Pin both to dbo.
            if (property.CanWrite
                && property.PropertyType == typeof(string)
                && property.Name is "Schema" or "PrincipalSchema" or "NewSchema"
                && property.GetValue(node) is null)
            {
                property.SetValue(node, SchemaName);
                continue;
            }

            if (typeof(MigrationOperation).IsAssignableFrom(property.PropertyType))
            {
                if (property.GetValue(node) is MigrationOperation child)
                    ForceDbo(child, seen);
                continue;
            }

            if (property.PropertyType != typeof(string)
                && typeof(IEnumerable).IsAssignableFrom(property.PropertyType)
                && property.GetValue(node) is IEnumerable items)
            {
                foreach (var item in items)
                {
                    if (item is MigrationOperation nested)
                        ForceDbo(nested, seen);
                }
            }
        }
    }
}
