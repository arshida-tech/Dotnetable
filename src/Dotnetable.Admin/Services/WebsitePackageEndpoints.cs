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

            var createNew = string.Equals(form["createNew"], "true", StringComparison.OrdinalIgnoreCase);
            int.TryParse(form["websiteId"], out var websiteId);
            var replace = string.Equals(form["replace"], "true", StringComparison.OrdinalIgnoreCase);
            try
            {
                await using var stream = file.OpenReadStream();
                var result = await packages.ImportAsync(new SitePackageImportRequest(
                    websiteId,
                    createNew,
                    form["newTradeName"],
                    form["newWebsiteAddress"],
                    replace), stream, ct);
                return Results.Json(new
                {
                    message = "Import finished.",
                    result.TargetWebsiteId,
                    result.TargetAddress,
                    result.EntityRows,
                    result.FilesRestored,
                    result.Warnings,
                });
            }
            catch (Exception ex)
            {
                return Results.Json(new { message = ex.Message }, statusCode: StatusCodes.Status400BadRequest);
            }
        }).RequireAuthorization(AdminPolicies.SuperAdminOnly).DisableAntiforgery();
    }
}
