using System.Text;
using ClienteAdministrativo.Opciones;
using ClienteAdministrativo.Remoto;
using ClienteAdministrativo.Vistas;
using Common;
using Contratos.Estadisticas;
using Contratos.Principal;
using Grpc.Net.Client;

namespace ClienteAdministrativo;

// Cliente administrativo (CA): estadísticas en vivo por gRPC streaming (CA1), generales con
// filtros opcionales (CA2) y cambio de precio del catálogo por gRPC (§10.4). Este archivo solo
// arma las piezas (wiring).
internal static class Program
{
    private const string ServicioDeEstadisticas = "el servidor de estadísticas";
    private const string ServicioPrincipal = "el servidor principal";

    private static async Task<int> Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        Console.InputEncoding = Encoding.UTF8;
        try
        {
            await EjecutarAsync(ConfiguracionClienteAdministrativo.Cargar());
            return 0;
        }
        catch (ConfiguracionInvalidaException excepcion)
        {
            Consola.ErrorFatal($"Configuración inválida: {excepcion.Message}");
            return 1;
        }
    }

    // Un canal por servidor, reutilizado por todas las llamadas: abrir uno por llamada repetiría
    // la conexión HTTP/2 cada vez. Crear el canal no conecta: la conexión se abre en la primera
    // llamada, así que el cliente arranca aunque los servidores todavía no estén levantados.
    private static async Task EjecutarAsync(ConfiguracionClienteAdministrativo configuracion)
    {
        using GrpcChannel estadisticas = GrpcChannel.ForAddress(configuracion.UrlEstadisticas);
        using GrpcChannel principal = GrpcChannel.ForAddress(configuracion.UrlPrincipal);
        Consola.Sutil($"Estadísticas: {configuracion.UrlEstadisticas} · " +
                      $"Principal: {configuracion.UrlPrincipal}");
        await new Menu(CrearOpciones(estadisticas, principal, configuracion.TokenDeAdministracion))
            .EjecutarAsync();
    }

    private static IReadOnlyList<Opcion> CrearOpciones(GrpcChannel estadisticas, GrpcChannel principal,
        string token)
    {
        EstadisticasRemotas remotas = new(new Estadisticas.EstadisticasClient(estadisticas));
        CatalogoAdministrado catalogo = new(new Catalogo.CatalogoClient(principal),
            new Administracion.AdministracionClient(principal), token);
        return new List<Opcion>
        {
            // Sin pausa: el seguimiento ya termina con un Enter del administrador.
            new("Seguir un modelo en vivo", ServicioDeEstadisticas,
                new SeguimientoDeModelo(remotas).EjecutarAsync, RequierePausa: false),
            new("Estadísticas generales", ServicioDeEstadisticas,
                new ConsultaDeGenerales(remotas).EjecutarAsync, RequierePausa: true),
            new("Cambiar el precio de un modelo", ServicioPrincipal,
                new CambioDePrecioAdministrativo(catalogo).EjecutarAsync, RequierePausa: true)
        };
    }
}
