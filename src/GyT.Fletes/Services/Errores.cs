using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace GyT.Fletes.Services;

/// <summary>Convierte los errores técnicos (EF Core / SQLite) en un mensaje que el administrativo entienda.</summary>
public static class Errores
{
    public static string Mensaje(Exception ex)
    {
        if (ex is InvalidOperationException && ex is not DbUpdateException) return ex.Message;   // nuestras validaciones ya vienen en castellano
        var baseEx = ex.GetBaseException();
        if (baseEx is SqliteException sql)
        {
            var m = sql.Message;
            if (m.Contains("FechaSalidaYPF >= FechaPedido", StringComparison.OrdinalIgnoreCase))
                return "La fecha de carga no puede ser anterior a la fecha de pedido.";
            if (m.Contains("UNIQUE constraint failed", StringComparison.OrdinalIgnoreCase))
                return $"Ya existe un registro con ese dato ({Campo(m)}).";
            if (m.Contains("FOREIGN KEY constraint failed", StringComparison.OrdinalIgnoreCase))
                return "No se puede: hay otros datos que dependen de este registro.";
            if (m.Contains("CHECK constraint failed", StringComparison.OrdinalIgnoreCase))
                return $"Hay un dato fuera de lo permitido ({Campo(m)}).";
            if (m.Contains("database is locked", StringComparison.OrdinalIgnoreCase))
                return "La base está ocupada. Esperá un segundo y probá de nuevo.";
            return $"Error de la base de datos: {m}";
        }
        return baseEx.Message;
    }

    private static string Campo(string mensaje)
    {
        var i = mensaje.IndexOf("failed:", StringComparison.OrdinalIgnoreCase);
        return i < 0 ? mensaje : mensaje[(i + 7)..].Trim().TrimEnd('\'', '.');
    }
}
