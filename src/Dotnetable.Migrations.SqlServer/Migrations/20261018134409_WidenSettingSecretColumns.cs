using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dotnetable.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class WidenSettingSecretColumns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "SettingsJSON",
                table: "WebsiteWhatsAppSettings",
                type: "nvarchar(max)",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(4000)",
                oldMaxLength: 4000);

            migrationBuilder.AlterColumn<string>(
                name: "StorageSettingsJSON",
                table: "WebsiteStorageSettings",
                type: "nvarchar(max)",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(2000)",
                oldMaxLength: 2000);

            migrationBuilder.AlterColumn<string>(
                name: "SettingsJSON",
                table: "WebsiteSmsSettings",
                type: "nvarchar(max)",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(4000)",
                oldMaxLength: 4000);

            migrationBuilder.AlterColumn<string>(
                name: "TurnstileSecretKey",
                table: "WebsiteCaptchaSettings",
                type: "nvarchar(max)",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "nvarchar(200)",
                oldMaxLength: 200,
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "SettingsJSON",
                table: "PaymentGateways",
                type: "nvarchar(max)",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "nvarchar(4000)",
                oldMaxLength: 4000,
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "MerchantID",
                table: "PaymentGateways",
                type: "nvarchar(max)",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "nvarchar(200)",
                oldMaxLength: 200,
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "ApiSecret",
                table: "PaymentGateways",
                type: "nvarchar(max)",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "nvarchar(500)",
                oldMaxLength: 500,
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "ApiKey",
                table: "PaymentGateways",
                type: "nvarchar(max)",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "nvarchar(500)",
                oldMaxLength: 500,
                oldNullable: true);

            // Legacy databases were baselined at InitialCreate before marketplace tables existed.
            // Altering a missing MarketplaceChannels fails the whole sync.
            // Do not hardcode dbo. On shared hosts the login's default schema is not dbo, so EF
            // creates Websites there. A dbo-qualified OBJECT_ID then misses MarketplaceChannels,
            // CREATE runs, and SQL Server errors: FK references invalid table 'dbo.Websites'.
            migrationBuilder.Sql(
                """
                DECLARE @schema sysname =
                (
                    SELECT TOP (1) s.name
                    FROM sys.tables t
                    INNER JOIN sys.schemas s ON s.schema_id = t.schema_id
                    WHERE t.name = N'Websites'
                    ORDER BY CASE WHEN s.name = SCHEMA_NAME() THEN 0 WHEN s.name = N'dbo' THEN 1 ELSE 2 END, s.name
                );

                IF @schema IS NOT NULL
                BEGIN
                    DECLARE @sql nvarchar(max);
                    DECLARE @schemaQuoted nvarchar(258) = QUOTENAME(@schema);

                    IF OBJECT_ID(@schemaQuoted + N'.' + QUOTENAME(N'MarketplaceChannels'), N'U') IS NULL
                    BEGIN
                        SET @sql = N'
                            CREATE TABLE ' + @schemaQuoted + N'.[MarketplaceChannels] (
                                [MarketplaceChannelID] int NOT NULL IDENTITY,
                                [WebsiteID] int NOT NULL,
                                [Provider] varchar(50) NOT NULL,
                                [Title] nvarchar(150) NOT NULL,
                                [SettingsJSON] nvarchar(max) NOT NULL,
                                [FeedToken] varchar(64) NOT NULL,
                                [IncludeAllProducts] bit NOT NULL CONSTRAINT [DF_MarketplaceChannels_IncludeAllProducts] DEFAULT CAST(1 AS bit),
                                [IsActive] bit NOT NULL,
                                [SortOrder] int NOT NULL,
                                [SyncIntervalMinutes] int NOT NULL,
                                [LastSyncAt] datetime2(0) NULL,
                                [LastSyncStatus] tinyint NULL,
                                [LastSyncMessage] nvarchar(1000) NULL,
                                [CreatedAt] datetime2(0) NOT NULL,
                                CONSTRAINT [PK_MarketplaceChannels] PRIMARY KEY ([MarketplaceChannelID]),
                                CONSTRAINT [FK_MarketplaceChannels_Websites] FOREIGN KEY ([WebsiteID]) REFERENCES ' + @schemaQuoted + N'.[Websites] ([WebsiteID])
                            );
                            CREATE INDEX [IX_MarketplaceChannels_WebsiteID] ON ' + @schemaQuoted + N'.[MarketplaceChannels] ([WebsiteID]);
                            CREATE UNIQUE INDEX [UQ_MarketplaceChannels_FeedToken] ON ' + @schemaQuoted + N'.[MarketplaceChannels] ([FeedToken]);';
                        EXEC sys.sp_executesql @sql;
                    END

                    IF OBJECT_ID(@schemaQuoted + N'.' + QUOTENAME(N'MarketplaceSyncLogs'), N'U') IS NULL
                    BEGIN
                        SET @sql = N'
                            CREATE TABLE ' + @schemaQuoted + N'.[MarketplaceSyncLogs] (
                                [MarketplaceSyncLogID] int NOT NULL IDENTITY,
                                [MarketplaceChannelID] int NOT NULL,
                                [StartedAt] datetime2(0) NOT NULL,
                                [FinishedAt] datetime2(0) NULL,
                                [Status] tinyint NOT NULL,
                                [TriggeredBy] varchar(20) NOT NULL,
                                [ItemCount] int NOT NULL,
                                [FailedCount] int NOT NULL,
                                [Message] nvarchar(1000) NULL,
                                CONSTRAINT [PK_MarketplaceSyncLogs] PRIMARY KEY ([MarketplaceSyncLogID]),
                                CONSTRAINT [FK_MarketplaceSyncLogs_MarketplaceChannels] FOREIGN KEY ([MarketplaceChannelID]) REFERENCES ' + @schemaQuoted + N'.[MarketplaceChannels] ([MarketplaceChannelID]) ON DELETE CASCADE
                            );
                            CREATE INDEX [IX_MarketplaceSyncLogs_Channel] ON ' + @schemaQuoted + N'.[MarketplaceSyncLogs] ([MarketplaceChannelID], [MarketplaceSyncLogID]);';
                        EXEC sys.sp_executesql @sql;
                    END

                    IF OBJECT_ID(@schemaQuoted + N'.' + QUOTENAME(N'MarketplaceChannelCategories'), N'U') IS NULL
                    BEGIN
                        SET @sql = N'
                            CREATE TABLE ' + @schemaQuoted + N'.[MarketplaceChannelCategories] (
                                [MarketplaceChannelCategoryID] int NOT NULL IDENTITY,
                                [MarketplaceChannelID] int NOT NULL,
                                [ProductCategoryID] int NOT NULL,
                                [IsIncluded] bit NOT NULL CONSTRAINT [DF_MarketplaceChannelCategories_IsIncluded] DEFAULT CAST(1 AS bit),
                                [RemoteCategoryID] nvarchar(100) NULL,
                                [RemoteCategoryPath] nvarchar(400) NULL,
                                CONSTRAINT [PK_MarketplaceChannelCategories] PRIMARY KEY ([MarketplaceChannelCategoryID]),
                                CONSTRAINT [FK_MarketplaceChannelCategories_MarketplaceChannels] FOREIGN KEY ([MarketplaceChannelID]) REFERENCES ' + @schemaQuoted + N'.[MarketplaceChannels] ([MarketplaceChannelID]) ON DELETE CASCADE,
                                CONSTRAINT [FK_MarketplaceChannelCategories_ProductCategories] FOREIGN KEY ([ProductCategoryID]) REFERENCES ' + @schemaQuoted + N'.[ProductCategories] ([ProductCategoryID]) ON DELETE CASCADE
                            );
                            CREATE INDEX [IX_MarketplaceChannelCategories_ProductCategoryID] ON ' + @schemaQuoted + N'.[MarketplaceChannelCategories] ([ProductCategoryID]);
                            CREATE UNIQUE INDEX [UQ_MarketplaceChannelCategories_Channel_Category] ON ' + @schemaQuoted + N'.[MarketplaceChannelCategories] ([MarketplaceChannelID], [ProductCategoryID]);';
                        EXEC sys.sp_executesql @sql;
                    END

                    IF OBJECT_ID(@schemaQuoted + N'.' + QUOTENAME(N'MarketplaceChannelProducts'), N'U') IS NULL
                    BEGIN
                        SET @sql = N'
                            CREATE TABLE ' + @schemaQuoted + N'.[MarketplaceChannelProducts] (
                                [MarketplaceChannelProductID] int NOT NULL IDENTITY,
                                [MarketplaceChannelID] int NOT NULL,
                                [ProductID] int NOT NULL,
                                [IsIncluded] bit NOT NULL,
                                [RemoteProductID] nvarchar(100) NULL,
                                [LastSyncedAt] datetime2(0) NULL,
                                CONSTRAINT [PK_MarketplaceChannelProducts] PRIMARY KEY ([MarketplaceChannelProductID]),
                                CONSTRAINT [FK_MarketplaceChannelProducts_MarketplaceChannels] FOREIGN KEY ([MarketplaceChannelID]) REFERENCES ' + @schemaQuoted + N'.[MarketplaceChannels] ([MarketplaceChannelID]) ON DELETE CASCADE,
                                CONSTRAINT [FK_MarketplaceChannelProducts_Products] FOREIGN KEY ([ProductID]) REFERENCES ' + @schemaQuoted + N'.[Products] ([ProductID]) ON DELETE CASCADE
                            );
                            CREATE INDEX [IX_MarketplaceChannelProducts_ProductID] ON ' + @schemaQuoted + N'.[MarketplaceChannelProducts] ([ProductID]);
                            CREATE UNIQUE INDEX [UQ_MarketplaceChannelProducts_Channel_Product] ON ' + @schemaQuoted + N'.[MarketplaceChannelProducts] ([MarketplaceChannelID], [ProductID]);';
                        EXEC sys.sp_executesql @sql;
                    END
                END
                """);

            migrationBuilder.AlterColumn<string>(
                name: "SettingsJSON",
                table: "MarketplaceChannels",
                type: "nvarchar(max)",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(4000)",
                oldMaxLength: 4000);

            migrationBuilder.AlterColumn<string>(
                name: "Password",
                table: "EmailAccounts",
                type: "nvarchar(max)",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(256)",
                oldMaxLength: 256);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "SettingsJSON",
                table: "WebsiteWhatsAppSettings",
                type: "nvarchar(4000)",
                maxLength: 4000,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(max)");

            migrationBuilder.AlterColumn<string>(
                name: "StorageSettingsJSON",
                table: "WebsiteStorageSettings",
                type: "nvarchar(2000)",
                maxLength: 2000,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(max)");

            migrationBuilder.AlterColumn<string>(
                name: "SettingsJSON",
                table: "WebsiteSmsSettings",
                type: "nvarchar(4000)",
                maxLength: 4000,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(max)");

            migrationBuilder.AlterColumn<string>(
                name: "TurnstileSecretKey",
                table: "WebsiteCaptchaSettings",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "nvarchar(max)",
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "SettingsJSON",
                table: "PaymentGateways",
                type: "nvarchar(4000)",
                maxLength: 4000,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "nvarchar(max)",
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "MerchantID",
                table: "PaymentGateways",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "nvarchar(max)",
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "ApiSecret",
                table: "PaymentGateways",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "nvarchar(max)",
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "ApiKey",
                table: "PaymentGateways",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "nvarchar(max)",
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "SettingsJSON",
                table: "MarketplaceChannels",
                type: "nvarchar(4000)",
                maxLength: 4000,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(max)");

            migrationBuilder.AlterColumn<string>(
                name: "Password",
                table: "EmailAccounts",
                type: "nvarchar(256)",
                maxLength: 256,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(max)");
        }
    }
}
