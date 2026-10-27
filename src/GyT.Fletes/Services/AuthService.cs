using GyT.Fletes.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace GyT.Fletes.Services;

public record ResultadoLogin(bool Ok, string? Error = null, bool DebeCambiarPassword = false);

/// <summary>
/// Login local de un solo puesto. Las contraseñas se guardan hasheadas con PasswordHasher de ASP.NET Core Identity
/// (PBKDF2-HMAC-SHA512, 100.000 iteraciones, salt aleatorio). Bloquea 5 minutos tras 5 intentos fallidos.
/// </summary>
public class AuthService(IDbContextFactory<FletesDbContext> dbf, AppSettings settings)
{
    private const int MaxIntentos = 5;
    private static readonly TimeSpan Bloqueo = TimeSpan.FromMinutes(5);
    private readonly PasswordHasher<Usuario> _hasher = new();

    public Usuario? UsuarioActual { get; private set; }
    public bool Autenticado => UsuarioActual is not null;
    public event Action? Cambio;

    public async Task<ResultadoLogin> IngresarAsync(string usuario, string password)
    {
        await using var db = await dbf.CreateDbContextAsync();
        var u = await db.Usuarios.FirstOrDefaultAsync(x => x.NombreUsuario == usuario.Trim() && x.Activo);
        if (u is null) return new(false, "Usuario o contraseña incorrectos.");

        if (u.BloqueadoHasta is { } hasta && hasta > DateTime.Now)
            return new(false, $"Usuario bloqueado por intentos fallidos. Probá de nuevo a las {hasta:HH:mm}.");

        var r = _hasher.VerifyHashedPassword(u, u.PasswordHash, password);
        if (r == PasswordVerificationResult.Failed)
        {
            u.IntentosFallidos++;
            if (u.IntentosFallidos >= MaxIntentos)
            {
                u.BloqueadoHasta = DateTime.Now.Add(Bloqueo);
                u.IntentosFallidos = 0;
            }
            await db.SaveChangesAsync();
            return new(false, "Usuario o contraseña incorrectos.");
        }

        if (r == PasswordVerificationResult.SuccessRehashNeeded) u.PasswordHash = _hasher.HashPassword(u, password);
        u.IntentosFallidos = 0;
        u.BloqueadoHasta = null;
        u.UltimoAcceso = DateTime.Now;
        await db.SaveChangesAsync();

        UsuarioActual = u;
        settings.UltimoUsuario = u.NombreUsuario;
        settings.Save();
        Cambio?.Invoke();
        return new(true, DebeCambiarPassword: u.DebeCambiarPassword);
    }

    public async Task<string?> CambiarPasswordAsync(string actual, string nueva, string repetida)
    {
        if (UsuarioActual is null) return "No hay un usuario ingresado.";
        if (nueva.Length < 6) return "La contraseña nueva tiene que tener al menos 6 caracteres.";
        if (nueva != repetida) return "Las contraseñas nuevas no coinciden.";

        await using var db = await dbf.CreateDbContextAsync();
        var u = await db.Usuarios.FirstAsync(x => x.Id == UsuarioActual.Id);
        if (_hasher.VerifyHashedPassword(u, u.PasswordHash, actual) == PasswordVerificationResult.Failed)
            return "La contraseña actual no es correcta.";

        u.PasswordHash = _hasher.HashPassword(u, nueva);
        u.DebeCambiarPassword = false;
        await db.SaveChangesAsync();
        UsuarioActual = u;
        return null;
    }

    public void Salir()
    {
        UsuarioActual = null;
        Cambio?.Invoke();
    }
}
