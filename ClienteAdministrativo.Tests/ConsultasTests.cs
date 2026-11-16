using ClienteAdministrativo.Opciones;
using ClienteAdministrativo.Vistas;
using Contratos.Estadisticas;
using static ClienteAdministrativo.Tests.Verificaciones;

namespace ClienteAdministrativo.Tests;

// CA2 y entradas de consola: filtros opcionales bien traducidos al contrato y validación campo a campo.
internal static class ConsultasTests
{
    public static IEnumerable<Prueba> Casos()
    {
        yield return new("F01 sin filtros no asigna ningún campo opcional", SinFiltros);
        yield return new("F02 desde y hasta son días locales y hasta incluye su día", RangoDeDias);
        yield return new("F03 un rango invertido se rechaza antes de llamar al servidor", RangoInvertido);
        yield return new("F04 precio, top y fecha validan formato y rango", Formatos_);
    }

    private static Task SinFiltros()
    {
        FiltroGeneral filtro = new CriteriosDeGenerales(null, null, null, null).AMensaje();
        Exigir(filtro.Desde is null && filtro.Hasta is null, "Sin fechas");
        Exigir(!filtro.HasTextoModelo && !filtro.HasTop, "Sin texto ni top: el servidor usa sus valores");
        return Task.CompletedTask;
    }

    private static Task RangoDeDias()
    {
        DateOnly dia = new(2026, 11, 18);
        FiltroGeneral filtro = new CriteriosDeGenerales(dia, dia, "Model", 3).AMensaje();
        DateTime medianoche = dia.ToDateTime(TimeOnly.MinValue, DateTimeKind.Local).ToUniversalTime();
        Exigir(filtro.Desde.ToDateTime() == medianoche, "Desde es la medianoche local en UTC");
        Exigir(filtro.Hasta.ToDateTime() == medianoche.AddDays(1), "Hasta es exclusivo al día siguiente");
        Exigir(filtro.HasTextoModelo && filtro.TextoModelo == "Model", "Texto asignado");
        Exigir(filtro.HasTop && filtro.Top == 3, "Top asignado");
        return Task.CompletedTask;
    }

    private static Task RangoInvertido()
    {
        CriteriosDeGenerales criterios = new(new DateOnly(2026, 11, 20), new DateOnly(2026, 11, 18), null, null);
        Exigir(criterios.Error is not null, "Desde posterior a hasta es un error");
        Exigir(new CriteriosDeGenerales(new DateOnly(2026, 11, 18), new DateOnly(2026, 11, 18), null, null)
            .Error is null, "Un mismo día es un rango válido");
        return Task.CompletedTask;
    }

    private static Task Formatos_()
    {
        Exigir(Formatos.Precio("52000", out long precio) is null && precio == 52000, "Precio entero válido");
        Exigir(Formatos.Precio("0", out _) is not null, "Precio cero rechazado");
        Exigir(Formatos.Precio("1.000", out _) is not null, "Precio con separadores rechazado");
        Exigir(Formatos.Precio("99999999999", out _) is not null, "Precio por encima del máximo");
        Exigir(Formatos.Top("101", out _) is not null && Formatos.Top("0", out _) is not null, "Top fuera de rango");
        Exigir(Formatos.Fecha("18-11-2026", out DateOnly fecha) is null && fecha == new DateOnly(2026, 11, 18),
            "Fecha dd-MM-yyyy");
        Exigir(Formatos.Fecha("2026-11-18", out _) is not null, "Otro formato de fecha rechazado");
        Exigir(Formatos.TextoDeModelo(new string('x', 61)) is not null, "Texto de más de 60 rechazado");
        return Task.CompletedTask;
    }
}
