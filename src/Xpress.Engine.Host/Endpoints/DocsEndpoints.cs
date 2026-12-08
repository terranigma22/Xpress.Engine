using System.Collections.Frozen;
using System.Reflection;
using Microsoft.AspNetCore.StaticFiles;

namespace Xpress.Engine.Host.Endpoints;

/// <summary>
/// La documentación (ES/EN) incrustada en el ensamblado: <c>GET /docs/…</c> la sirve sin conexión y
/// <c>POST /api/docs/open</c> la abre en el navegador del sistema. Solo se sirve lo que está en la
/// lista de recursos, así que ninguna ruta puede salir de la documentación.
/// </summary>
public static class DocsEndpoints
{
    private const string Prefix = "docs/";
    private static readonly Assembly Assembly = typeof(DocsEndpoints).Assembly;

    /// <summary>Ruta relativa (con «/») → nombre del recurso.</summary>
    private static readonly FrozenDictionary<string, string> Files = Assembly.GetManifestResourceNames()
        .Where(n => n.StartsWith(Prefix, StringComparison.Ordinal))
        .ToFrozenDictionary(n => n[Prefix.Length..].Replace('\\', '/'), n => n, StringComparer.OrdinalIgnoreCase);

    private static readonly FileExtensionContentTypeProvider Types = new();

    public static IEndpointRouteBuilder MapDocsEndpoints(this IEndpointRouteBuilder app)
    {
        var shell = app.ServiceProvider.GetRequiredService<DesktopShell>();

        app.MapGet("/docs", () => Results.Redirect("/docs/index.html"));
        app.MapGet("/docs/{**path}", (string? path) =>
        {
            path = string.IsNullOrEmpty(path) ? "index.html" : path;
            if (!Files.TryGetValue(path, out var resource)) return Results.NotFound();
            var stream = Assembly.GetManifestResourceStream(resource);
            if (stream is null) return Results.NotFound();
            if (!Types.TryGetContentType(path, out var type)) type = "application/octet-stream";
            if (type.StartsWith("text/", StringComparison.Ordinal) || type.EndsWith("javascript", StringComparison.Ordinal))
                type += "; charset=utf-8";
            return Results.Stream(stream, type);
        });

        // La UI pide abrir una página (la de la vista en la que está) en el idioma elegido.
        app.MapPost("/api/docs/open", (HttpRequest request, string? page, string? lang) =>
        {
            page = string.IsNullOrEmpty(page) ? "index" : page;
            if (!Files.ContainsKey(page + ".html")) return Results.NotFound(new { error = "Esa página de la documentación no existe." });
            var url = $"{request.Scheme}://{request.Host}/docs/{Uri.EscapeDataString(page)}.html";
            if (lang is "es" or "en") url += "?lang=" + lang;
            shell.Launch(url);
            return Results.Ok(new { url });
        });
        return app;
    }
}
