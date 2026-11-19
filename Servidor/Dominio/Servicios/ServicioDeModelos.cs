using Servidor.Dominio.Entidades;
using Servidor.Dominio.Eventos;
using Servidor.Dominio.Excepciones;
using Servidor.Dominio.Repositorios;

namespace Servidor.Dominio.Servicios;

public sealed record FiltroDeModelos(
    string? Texto,
    decimal? PrecioMinimo,
    decimal? PrecioMaximo,
    DateTime? FechaEntregaMaxima,
    int? MinimoDisponibles)
{
    public static FiltroDeModelos SinFiltros => new(null, null, null, null, null);
}

// Catálogo de modelos: alta, modificación, baja, búsqueda, consulta e imagen. Cada operación
// toma el candado global y dentro lee, valida y guarda, así dos clientes no se pisan.
public class ServicioDeModelos
{
    private readonly IRepositorioDeModelos _modelos;
    private readonly IRepositorioDeReservas _reservas;
    private readonly CandadoGlobal _candado;
    private readonly IImagenesDeModelos _imagenes;

    public ServicioDeModelos(
        IRepositorioDeModelos modelos,
        IRepositorioDeReservas reservas,
        CandadoGlobal candado,
        IImagenesDeModelos imagenes)
    {
        _modelos = modelos;
        _reservas = reservas;
        _candado = candado;
        _imagenes = imagenes;
    }

    public async Task AltaDeModeloAsync(FichaDeModelo ficha, Usuario creador)
    {
        ExigirFechaDeEntregaFutura(ficha.Datos.FechaEntregaPrometida);
        VehiculoModelo modelo = new VehiculoModelo(ficha, creador);
        await _candado.TomarAsync();
        try
        {
            if (await _modelos.BuscarPorNombreAsync(modelo.Nombre) is not null)
            {
                throw new DominioException($"Ya existe un modelo llamado {modelo.Nombre}");
            }

            await _modelos.AgregarAsync(
                modelo, Actividad.ModeloCreado(ficha.Nombre), creador.NombreUsuario,
                new[] { FabricaDeEventos.ModeloActualizado(modelo, confirmadas: 0) });
        }
        finally
        {
            _candado.Liberar();
        }
    }

    public async Task ModificarModeloAsync(FichaDeModelo ficha, Usuario solicitante)
    {
        await _candado.TomarAsync();
        try
        {
            VehiculoModelo modelo = await _modelos.ObtenerAsync(ficha.Nombre);
            // Solo se exige futura si la fecha efectivamente cambió, para permitir la edición tardía
            // de otros campos de un modelo cuya fecha ya venció.
            if (ficha.Datos.FechaEntregaPrometida.Date != modelo.FechaEntregaVigente.Date)
            {
                ExigirFechaDeEntregaFutura(ficha.Datos.FechaEntregaPrometida);
            }

            int confirmadas = await _reservas.ContarConfirmadasAsync(modelo.Id);
            modelo.ModificarDatos(
                ficha,
                solicitante,
                confirmadas,
                await _reservas.ContarActivasAsync(modelo.Id));
            // Precio y stock cambian en vivo en el catálogo web (CWP3).
            await _modelos.ActualizarAsync(
                modelo, Actividad.ModeloModificado(ficha.Nombre), solicitante.NombreUsuario,
                new[] { FabricaDeEventos.ModeloActualizado(modelo, confirmadas) });
        }
        finally
        {
            _candado.Liberar();
        }
    }

    // La imagen se aparta antes del DELETE y se descarta después de confirmar. Si no se puede
    // apartar, no se toca la base; si el DELETE falla, se intenta restaurar conservando el error SQL.
    // False significa que el modelo YA se eliminó, pero su limpieza física sigue pendiente.
    // MySQL y disco no son una única transacción.
    public async Task<bool> EliminarModeloAsync(string nombreModelo, Usuario solicitante)
    {
        await _candado.TomarAsync();
        try
        {
            VehiculoModelo modelo = await _modelos.ObtenerAsync(nombreModelo);
            string nombreArchivoImagen =
                modelo.ValidarBaja(solicitante, await _reservas.ContarActivasAsync(modelo.Id));
            _imagenes.Apartar(nombreArchivoImagen);
            await EliminarConImagenApartadaAsync(modelo, nombreArchivoImagen, solicitante);
            return _imagenes.Descartar(nombreArchivoImagen);
        }
        finally
        {
            _candado.Liberar();
        }
    }

    private async Task EliminarConImagenApartadaAsync(
        VehiculoModelo modelo, string nombreArchivoImagen, Usuario solicitante)
    {
        try
        {
            await _modelos.EliminarAsync(
                modelo, Actividad.ModeloEliminado(modelo.Nombre), solicitante.NombreUsuario,
                new[] { FabricaDeEventos.ModeloEliminado(modelo) });
        }
        catch
        {
            if (!_imagenes.Restaurar(nombreArchivoImagen))
            {
                Console.Error.WriteLine(
                    $"No se pudo completar la restauración tras el error de baja de '{modelo.Nombre}'. " +
                    "Se conserva la imagen apartada para reconciliar con MySQL al arrancar.");
            }

            throw;
        }
    }

    // Lo usa el cliente administrativo por gRPC, ya autorizado con su token. El administrador no es
    // un usuario del sistema, así que no deja actividad en ningún historial; sí avisa al catálogo.
    public async Task<LecturaDeModelo> CambiarPrecioAdministrativoAsync(string nombreModelo, decimal precioNuevo)
    {
        await _candado.TomarAsync();
        try
        {
            string nombre = nombreModelo?.Trim() ?? string.Empty;
            VehiculoModelo modelo = await _modelos.BuscarPorNombreAsync(nombre)
                ?? throw new RecursoInexistenteException($"No existe el modelo {nombre}");
            modelo.CambiarPrecioAdministrativo(precioNuevo);
            int confirmadas = await _reservas.ContarConfirmadasAsync(modelo.Id);
            await _modelos.ActualizarAsync(modelo, actividad: null, nombreUsuario: null,
                new[] { FabricaDeEventos.ModeloActualizado(modelo, confirmadas) });
            return modelo.TomarLectura(confirmadas);
        }
        finally
        {
            _candado.Liberar();
        }
    }

    // Devuelve el nombre de la imagen reemplazada para que la capa de arriba borre el archivo viejo.
    public async Task<string> CambiarImagenDeModeloAsync(
        string nombreModelo, string nuevoNombreArchivoImagen, Usuario solicitante)
    {
        await _candado.TomarAsync();
        try
        {
            VehiculoModelo modelo = await _modelos.ObtenerAsync(nombreModelo);
            string nombreArchivoAnterior = modelo.CambiarImagen(
                solicitante,
                nuevoNombreArchivoImagen,
                await _reservas.ContarConfirmadasAsync(modelo.Id));
            await _modelos.ActualizarAsync(
                modelo, Actividad.ModeloModificado(modelo.Nombre), solicitante.NombreUsuario);
            return nombreArchivoAnterior;
        }
        finally
        {
            _candado.Liberar();
        }
    }

    // Al arrancar: la base dice qué imágenes están en uso y la carpeta se ajusta a eso. Cubre lo que
    // pudo quedar desparejo tras un cierre forzado o un commit de resultado incierto.
    public async Task ReconciliarImagenesAsync()
    {
        await _candado.TomarAsync();
        try
        {
            HashSet<string> enUso = (await _modelos.ListarAsync())
                .Select(item => item.Modelo.Datos.NombreArchivoImagen)
                .Where(nombre => nombre.Length > 0)
                .ToHashSet();
            _imagenes.Reconciliar(enUso);
        }
        finally
        {
            _candado.Liberar();
        }
    }

    public async Task<IReadOnlyList<LecturaDeModelo>> BuscarAsync(FiltroDeModelos filtro)
    {
        await _candado.TomarAsync();
        try
        {
            return (await _modelos.ListarAsync())
                .Select(item => item.Modelo.TomarLectura(item.Confirmadas))
                .Where(modelo => modelo.TieneUnidadDisponible)
                .Where(modelo => Cumple(modelo, filtro))
                .ToList();
        }
        finally
        {
            _candado.Liberar();
        }
    }

    // Catálogo de los canales nuevos (web y cliente administrativo): a diferencia de BuscarAsync
    // incluye los agotados, así el precio y la disponibilidad en cero se siguen viendo en vivo.
    public async Task<IReadOnlyList<LecturaDeModelo>> ListarCatalogoAsync(string? texto)
    {
        FiltroDeModelos filtro = FiltroDeModelos.SinFiltros with
        {
            Texto = string.IsNullOrWhiteSpace(texto) ? null : texto
        };
        await _candado.TomarAsync();
        try
        {
            return (await _modelos.ListarAsync())
                .Select(item => item.Modelo.TomarLectura(item.Confirmadas))
                .Where(modelo => Cumple(modelo, filtro))
                .ToList();
        }
        finally
        {
            _candado.Liberar();
        }
    }

    public async Task<LecturaDeModelo> ConsultarLecturaAsync(string nombreModelo)
    {
        await _candado.TomarAsync();
        try
        {
            VehiculoModelo modelo = await _modelos.ObtenerAsync(nombreModelo);
            return modelo.TomarLectura(await _reservas.ContarConfirmadasAsync(modelo.Id));
        }
        finally
        {
            _candado.Liberar();
        }
    }

    private static bool Cumple(LecturaDeModelo modelo, FiltroDeModelos filtro)
    {
        if (filtro.Texto is not null
            && !modelo.Nombre.Contains(filtro.Texto.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (filtro.PrecioMinimo is decimal minimo && modelo.Precio < minimo)
        {
            return false;
        }

        if (filtro.PrecioMaximo is decimal maximo && modelo.Precio > maximo)
        {
            return false;
        }

        if (filtro.FechaEntregaMaxima is DateTime fechaLimite
            && modelo.FechaEntregaPrometida > fechaLimite)
        {
            return false;
        }

        if (filtro.MinimoDisponibles is int minimoDisponibles
            && modelo.UnidadesDisponibles < minimoDisponibles)
        {
            return false;
        }

        return true;
    }

    private static void ExigirFechaDeEntregaFutura(DateTime fechaEntregaPrometida)
    {
        // La fecha de entrega es una fecha de calendario sin zona: se compara con el día local,
        // igual que el cliente. Con UTC, en Uruguay después de las 21 "hoy" ya sería mañana.
        if (fechaEntregaPrometida.Date <= DateTime.Today)
        {
            throw new DominioException("La fecha de entrega debe ser futura");
        }
    }
}
