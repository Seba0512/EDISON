using System.Data.Common;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using ServidorDePagos.Aplicacion;
using ServidorDePagos.Dominio.Excepciones;

namespace ServidorDePagos.Api;

// Traduce las excepciones a ProblemDetails en un solo lugar (DRY, SRP): los controllers no tienen
// try/catch. Lo que no está en la tabla es una falla interna: se loguea y se responde 500 sin
// detalles, para no filtrar información (R1, §17).
internal sealed class FiltroDeExcepciones : IExceptionFilter
{
    // Ordenada de la más específica a la más general: las de dominio heredan de DominioException.
    private static readonly Traduccion[] Traducciones =
    {
        new(typeof(DatosInvalidosException), StatusCodes.Status400BadRequest, "Datos inválidos", true),
        new(typeof(RecursoInexistenteException), StatusCodes.Status404NotFound, "No encontrado", true),
        new(typeof(AccesoDenegadoException), StatusCodes.Status403Forbidden, "Acceso denegado", true),
        new(typeof(DominioException), StatusCodes.Status409Conflict, "Conflicto", true),
        new(typeof(PrincipalNoDisponibleException), StatusCodes.Status503ServiceUnavailable,
            "Servidor principal no disponible", true),
        new(typeof(DbException), StatusCodes.Status503ServiceUnavailable,
            "Base de datos no disponible", false)
    };

    private static readonly Traduccion ErrorInterno =
        new(typeof(Exception), StatusCodes.Status500InternalServerError, "Error interno", false);

    private readonly ProblemDetailsFactory _problemas;
    private readonly ILogger<FiltroDeExcepciones> _registro;

    public FiltroDeExcepciones(ProblemDetailsFactory problemas, ILogger<FiltroDeExcepciones> registro)
    {
        _problemas = problemas;
        _registro = registro;
    }

    public void OnException(ExceptionContext contexto)
    {
        Traduccion traduccion = Traducciones.FirstOrDefault(
            candidata => candidata.Tipo.IsInstanceOfType(contexto.Exception)) ?? ErrorInterno;
        if (traduccion.Estado >= StatusCodes.Status500InternalServerError)
        {
            _registro.LogError(contexto.Exception, "Error al atender {Ruta}", contexto.HttpContext.Request.Path);
        }

        ProblemDetails problema = _problemas.CreateProblemDetails(contexto.HttpContext,
            traduccion.Estado, traduccion.Titulo,
            detail: traduccion.MostrarMensaje ? contexto.Exception.Message : null);
        contexto.Result = new ObjectResult(problema) { StatusCode = traduccion.Estado };
        contexto.ExceptionHandled = true;
    }

    private sealed record Traduccion(Type Tipo, int Estado, string Titulo, bool MostrarMensaje);
}
