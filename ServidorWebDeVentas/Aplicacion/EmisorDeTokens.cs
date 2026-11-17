using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace ServidorWebDeVentas.Aplicacion;

// Parámetros del JWT del canal web (§8.2, §13.7): los mismos que valida el servidor de pagos.
// Clase y no record: el ToString de un record imprimiría la clave en un log.
public sealed class OpcionesJwt
{
    public OpcionesJwt(string clave, string emisor, string audiencia, TimeSpan duracion)
    {
        Clave = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(clave));
        Emisor = emisor;
        Audiencia = audiencia;
        Duracion = duracion;
    }

    public SymmetricSecurityKey Clave { get; }
    public string Emisor { get; }
    public string Audiencia { get; }
    public TimeSpan Duracion { get; }
}

// Lo que recibe el navegador al iniciar sesión (§8.1): el token y cuándo vence.
public sealed record SesionIniciada(string Token, DateTime ExpiraEn);

// CWP1, login stateless: el servidor no guarda sesiones. Toda la información (quién es y hasta
// cuándo vale) viaja firmada en el token; por eso logout es que el navegador lo descarte.
public sealed class EmisorDeTokens
{
    private readonly OpcionesJwt _opciones;
    private readonly JsonWebTokenHandler _manejador = new();

    public EmisorDeTokens(OpcionesJwt opciones)
    {
        _opciones = opciones;
    }

    public SesionIniciada Emitir(string usuario)
    {
        DateTime ahora = DateTime.UtcNow;
        DateTime expira = ahora.Add(_opciones.Duracion);
        string token = _manejador.CreateToken(new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(new[] { new Claim(JwtRegisteredClaimNames.Sub, usuario) }),
            Issuer = _opciones.Emisor,
            Audience = _opciones.Audiencia,
            IssuedAt = ahora,
            NotBefore = ahora,
            Expires = expira,
            SigningCredentials = new SigningCredentials(_opciones.Clave, SecurityAlgorithms.HmacSha256)
        });
        return new SesionIniciada(token, expira);
    }
}
