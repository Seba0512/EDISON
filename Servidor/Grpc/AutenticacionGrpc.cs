using Contratos.Principal;
using Grpc.Core;
using Servidor.Dominio.Entidades;
using Servidor.Dominio.Servicios;

namespace Servidor.Grpc;

// Login del canal web (CWP1): reusa IniciarSesionAsync, así la regla es la misma que en la consola
// y el inicio de sesión queda en el historial del usuario. El token lo emite el servidor web.
internal sealed class AutenticacionGrpc : Autenticacion.AutenticacionBase
{
    private readonly ServicioDeUsuarios _usuarios;

    public AutenticacionGrpc(ServicioDeUsuarios usuarios)
    {
        _usuarios = usuarios;
    }

    public override async Task<UsuarioAutenticado> Autenticar(CredencialesGrpc credenciales,
        ServerCallContext contexto)
    {
        Usuario usuario = await _usuarios.IniciarSesionAsync(credenciales.Usuario, credenciales.Clave);
        return new UsuarioAutenticado { Usuario = usuario.NombreUsuario };
    }
}
