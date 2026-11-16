using Contratos.Estadisticas;
using Grpc.Core;
using ServidorDeEstadisticas.Aplicacion;
using ServidorDeEstadisticas.Dominio;
using EstadisticaGrpc = Contratos.Estadisticas.EstadisticaDeModelo;
using EstadisticaDeModelo = ServidorDeEstadisticas.Dominio.EstadisticaDeModelo;

namespace ServidorDeEstadisticas.Grpc;

// Implementa el servicio Estadisticas del contrato (§6.2). Solo traduce y delega: las cifras las
// leen las consultas y los cambios en vivo llegan por la central. Los errores los traduce
// InterceptorDeErrores, no cada método.
internal sealed class EstadisticasGrpc : Estadisticas.EstadisticasBase
{
    private readonly IConsultasDeEstadisticas _consultas;
    private readonly CentralDeSuscripciones _suscripciones;

    public EstadisticasGrpc(IConsultasDeEstadisticas consultas, CentralDeSuscripciones suscripciones)
    {
        _consultas = consultas;
        _suscripciones = suscripciones;
    }

    public override async Task<EstadisticaGrpc> ObtenerDeModelo(ModeloConsultado pedido,
        ServerCallContext contexto)
    {
        DatosDeEstadistica cifras = await _consultas.ObtenerAsync(pedido.Modelo, contexto.CancellationToken);
        return TraduccionGrpc.AMensaje(cifras);
    }

    public override async Task<ListaDeNombres> ListarModelos(Vacio pedido, ServerCallContext contexto)
    {
        ListaDeNombres lista = new();
        lista.Modelos.AddRange(await _consultas.ListarModelosAsync(contexto.CancellationToken));
        return lista;
    }

    public override async Task<EstadisticasGenerales> ObtenerGenerales(FiltroGeneral pedido,
        ServerCallContext contexto)
    {
        ResumenGeneral resumen = await _consultas.ObtenerGeneralesAsync(
            TraduccionGrpc.ADominio(pedido), contexto.CancellationToken);
        return TraduccionGrpc.AMensaje(resumen);
    }

    // CA1: primero la cifra actual y después una por cada cambio, hasta que el cliente corta o el
    // servidor se apaga. Se suscribe antes de leer la cifra actual para no perder un cambio que
    // ocurra en el medio; un aviso que la foto ya incluía se descarta (las cifras solo crecen).
    public override async Task SeguirModelo(ModeloConsultado pedido,
        IServerStreamWriter<EstadisticaGrpc> salida, ServerCallContext contexto)
    {
        CancellationToken token = contexto.CancellationToken;
        string modelo = EstadisticaDeModelo.NombreValidado(pedido.Modelo);
        using CentralDeSuscripciones.Suscripcion suscripcion = _suscripciones.Suscribir(modelo);
        DatosDeEstadistica ultima = await _consultas.ObtenerAsync(modelo, token);
        await salida.WriteAsync(TraduccionGrpc.AMensaje(ultima), token);
        await foreach (DatosDeEstadistica cambio in suscripcion.Cambios.ReadAllAsync(token))
        {
            if (cambio.AvanzaSobre(ultima))
            {
                ultima = cambio;
                await salida.WriteAsync(TraduccionGrpc.AMensaje(cambio), token);
            }
        }
    }
}
