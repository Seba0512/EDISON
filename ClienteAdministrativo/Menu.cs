using ClienteAdministrativo.Remoto;
using ClienteAdministrativo.Vistas;
using Grpc.Core;

namespace ClienteAdministrativo;

// Menú del cliente administrativo (§10.4), con el mismo esquema que el del Cliente. Es el borde de
// la consola: un error remoto se informa y se vuelve al menú, nunca cierra el programa.
internal sealed class Menu
{
    private readonly IReadOnlyList<Opcion> _opciones;
    private bool _seguirEjecutando = true;

    public Menu(IReadOnlyList<Opcion> acciones)
    {
        _opciones = acciones.Append(new Opcion("Salir", "el cliente", SalirAsync, RequierePausa: false))
            .ToList();
    }

    public async Task EjecutarAsync()
    {
        while (_seguirEjecutando)
        {
            Mostrar();
            int? indice = LectorDeConsola.LeerOpcion(_opciones.Count);
            if (indice is null)
            {
                Consola.Info("Se terminó la entrada estándar: el cliente se cierra. " +
                             "En Docker, ejecútelo con -it.");
                return;
            }

            Console.WriteLine();
            if (await EjecutarOpcionAsync(_opciones[indice.Value]))
                LectorDeConsola.EsperarEnter();
        }
    }

    private void Mostrar()
    {
        Consola.Titulo("Cliente administrativo de Edison");
        for (int numero = 1; numero <= _opciones.Count; numero++)
            Console.WriteLine($"{numero}. {_opciones[numero - 1].Titulo}");

        Console.WriteLine();
    }

    // Devuelve si hay que pausar antes de redibujar el menú. Ante un error se pausa siempre, para
    // que el mensaje alcance a leerse.
    private static async Task<bool> EjecutarOpcionAsync(Opcion opcion)
    {
        try
        {
            await opcion.Ejecutar();
            return opcion.RequierePausa;
        }
        catch (RpcException error)
        {
            Consola.Error(ErroresRemotos.Describir(error, opcion.Servicio));
            return true;
        }
    }

    private Task SalirAsync()
    {
        _seguirEjecutando = false;
        return Task.CompletedTask;
    }
}

// Servicio: a quién llama la opción, para nombrarlo en los mensajes de error.
internal sealed record Opcion(string Titulo, string Servicio, Func<Task> Ejecutar, bool RequierePausa);
