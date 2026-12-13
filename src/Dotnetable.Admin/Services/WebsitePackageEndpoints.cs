using System.Text.Json;
using Dotnetable.Admin.Auth;
using Dotnetable.Application.Interfaces;
using Microsoft.AspNetCore.Http.Features;

namespace Dotnetable.Admin.Services;

/// <summary>Download and upload endpoints for a full website package. The zip can be larger than the Blazor circuit allows.</summary>
public static class WebsitePackageEndpoints
{
    public const long MaxBytes = 1024L * 1024 * 1024;

    public static void Map(WebApplication app)
    {
        app.MapGet("/websites/package/download/{token}", (string token, ISitePackageService packages) =>
        {
            var ticket = packages.OpenDownload(token);
            if (ticket is null)
                return Results.NotFound();

            var stream = new FileStream(ticket.PhysicalPath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.DeleteOnClose);
            return Results.File(stream, "application/zip", ticket.FileName);
        }).RequireAuthorization(AdminPolicies.SuperAdminOnly);

        app.MapPost("/websites/package/import", async (HttpContext http, ISitePackageService packages, CancellationToken ct) =>
        {
            var limit = http.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (limit is { IsReadOnly: false })
                limit.MaxRequestBodySize = MaxBytes;

            if (!http.Request.HasFormContentType)
                return Results.BadRequest(new { message = "Choose a package file." });

            var form = await http.Request.ReadFormAsync(ct);
            var file = form.Files["package"];
            if (file is null || file.Length == 0)
                return Results.BadRequest(new { message = "Choose a package file." });

            var createWebsite = IsTrue(form["createWebsite"]);
            int? targetWebsiteId = int.TryParse(form["targetWebsiteId"], out var chosen) && chosen > 0 ? chosen : null;
            if (!createWebsite && targetWebsiteId is null)
                return Results.BadRequest(new { message = "Choose the website that should receive this package." });

            try
            {
                await using var stream = file.OpenReadStream();
                var result = await packages.ImportAsync(stream, createWebsite, targetWebsiteId, ct);
                return Results.Json(new
                {
                    message = result.CreatedWebsite
                        ? "Created the website from the package and imported its data."
                        : "Added the package to " + result.TargetAddress + ".",
                    result.TargetWebsiteId,
                    result.TargetAddress,
                    result.EntityRows,
                    result.FilesRestored,
                    result.Warnings,
                    result.CreatedWebsite,
                });
            }
            catch (Exception ex)
            {
                return Results.Json(new { message = ImportError(ex) }, statusCode: StatusCodes.Status400BadRequest);
            }
        }).RequireAuthorization(AdminPolicies.SuperAdminOnly).DisableAntiforgery();
    }

    private static bool IsTrue(string? value) =>
        string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) || value == "1";

    /// <summary>
    /// EF wraps the database error. The outer text is always
    /// "An error occurred while saving the entity changes..." and hides the duplicate key.
    /// </summary>
    private static string ImportError(Exception ex)
    {
        var parts = new List<string>();
        for (var cursor = ex; cursor is not null && parts.Count < 5; cursor = cursor.InnerException)
        {
            if (string.IsNullOrWhiteSpace(cursor.Message))
                continue;
            if (cursor.Message.StartsWith("An error occurred while saving the entity changes", StringComparison.Ordinal))
                continue;
            if (parts.Contains(cursor.Message))
                continue;
            parts.Add(cursor.Message);
        }

        return parts.Count == 0 ? ex.Message : string.Join(" ", parts);
    }
}
