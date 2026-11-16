using Contratos.Estadisticas;
using Google.Protobuf.WellKnownTypes;

namespace ClienteAdministrativo.Opciones;

// Filtros de CA2, todos opcionales. El administrador piensa en días locales y "hasta" incluye ese
// día; el servidor recibe instantes UTC y trata "hasta" como límite exclusivo. Por eso "hasta" se
// envía como la medianoche local del día siguiente.
internal sealed record CriteriosDeGenerales(
    DateOnly? Desde, DateOnly? Hasta, string? Texto, int? Top)
{
    public string? Error => Desde > Hasta ? "La fecha 'desde' no puede ser posterior a 'hasta'." : null;

    // Un campo optional sin asignar significa "sin ese filtro" (HasTop false), distinto de un cero.
    public FiltroGeneral AMensaje()
    {
        FiltroGeneral filtro = new();
        if (Desde is DateOnly desde)
            filtro.Desde = MedianocheLocal(desde);
        if (Hasta is DateOnly hasta)
            filtro.Hasta = MedianocheLocal(hasta.AddDays(1));
        if (Texto is not null)
            filtro.TextoModelo = Texto;
        if (Top is int top)
            filtro.Top = top;

        return filtro;
    }

    private static Timestamp MedianocheLocal(DateOnly dia)
    {
        DateTime medianoche = dia.ToDateTime(TimeOnly.MinValue, DateTimeKind.Local);
        return Timestamp.FromDateTime(medianoche.ToUniversalTime());
    }
}
