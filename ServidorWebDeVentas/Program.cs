using System.Text;

// Servidor web de ventas (BFF del navegador): login JWT, catálogo, reservas, pagos y WebSocket del
// catálogo en vivo (§10.2). Esqueleto del día 1: lo completa el responsable del canal web.
Console.OutputEncoding = Encoding.UTF8;

WebApplication aplicacion = WebApplication.CreateBuilder(args).Build();
await aplicacion.RunAsync();
