using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.FileProviders;

namespace ServidorWebDeVentas.Api;

// Sirve el cliente web (wwwroot: index.html, app.js, estilos.css) desde el mismo origen que la API
// y el WebSocket, así el navegador no necesita CORS (§3). "/" devuelve index.html.
internal static class ClienteWeb
{
    // R5 hecho regla del navegador: la página solo puede cargar scripts, estilos y conexiones de
    // este mismo servidor ('self' incluye ws:// al mismo host). Si alguien agrega un CDN, no carga.
    public const string PoliticaDeContenido =
        "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; "
        + "connect-src 'self'; object-src 'none'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'";

    private const string PaginaPrincipal = "index.html";

    public static void Servir(WebApplication aplicacion)
    {
        IFileProvider archivos = ElegirArchivos(aplicacion.Environment);
        aplicacion.UseDefaultFiles(new DefaultFilesOptions { FileProvider = archivos });
        aplicacion.UseStaticFiles(new StaticFileOptions { FileProvider = archivos, OnPrepareResponse = AgregarCabeceras });
    }

    // ASP.NET busca wwwroot en la carpeta actual. En Docker y con el .exe lanzado desde su carpeta
    // está ahí; si se lanzó desde otra (por ejemplo la raíz del repo), se usa la copia junto al .dll.
    private static IFileProvider ElegirArchivos(IWebHostEnvironment entorno)
    {
        if (entorno.WebRootFileProvider.GetFileInfo(PaginaPrincipal).Exists)
        {
            return entorno.WebRootFileProvider;
        }

        string junto = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        return File.Exists(Path.Combine(junto, PaginaPrincipal))
            ? new PhysicalFileProvider(junto)
            : entorno.WebRootFileProvider;
    }

    // no-cache: el navegador revalida cada vez (304 si no cambió), así nunca queda un app.js viejo.
    private static void AgregarCabeceras(StaticFileResponseContext archivo)
    {
        IHeaderDictionary cabeceras = archivo.Context.Response.Headers;
        cabeceras.ContentSecurityPolicy = PoliticaDeContenido;
        cabeceras.XContentTypeOptions = "nosniff";
        cabeceras["Referrer-Policy"] = "no-referrer";
        cabeceras.CacheControl = "no-cache";
    }
}
