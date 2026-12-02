using System.IO;
using System.Text.Json;

namespace GyT.Fletes.Services;

public class AppSettings
{
    public string CarpetaBackup { get; set; } = "";
    public int BackupsAConservar { get; set; } = 30;
    public int DiasAdvertenciaAntiguedad { get; set; } = 60;
    public double PorcentajeIva { get; set; } = 21;
    public string? UltimoUsuario { get; set; }
    public ConfigCartaPorte CartaPorte { get; set; } = new();
    public ConfigCargasPuerto CargasPuerto { get; set; } = new();

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static AppSettings Load()
    {
        Directory.CreateDirectory(AppPaths.DataFolder);
        AppSettings s;
        if (File.Exists(AppPaths.SettingsFile))
        {
            try { s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(AppPaths.SettingsFile)) ?? new(); }
            catch { s = new(); }
        }
        else s = new();

        if (string.IsNullOrWhiteSpace(s.CarpetaBackup)) s.CarpetaBackup = CarpetaBackupPorDefecto();
        s.CartaPorte ??= new();
        s.CartaPorte.Fecha ??= new();
        s.CartaPorte.Datos ??= new();
        s.CartaPorte.Cuerpo ??= new();
        s.CartaPorte.Pie ??= new();
        s.CargasPuerto ??= new();
        s.Save();
        return s;
    }

    public void Save() => File.WriteAllText(AppPaths.SettingsFile, JsonSerializer.Serialize(this, Json));

    /// <summary>Si la PC tiene OneDrive, el backup va ahí (queda en la nube). Si no, a Documentos.</summary>
    private static string CarpetaBackupPorDefecto()
    {
        var oneDrive = Environment.GetEnvironmentVariable("OneDrive");
        var raiz = !string.IsNullOrWhiteSpace(oneDrive) && Directory.Exists(oneDrive)
            ? oneDrive
            : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return Path.Combine(raiz, "Backups GyT Fletes");
    }
}

/// <summary>
/// Remito - Carta de porte preimpreso (Imprenta Ricardo Alvarez). La app imprime solo los datos variables
/// encima del formulario; el número, el CAI y el resto del diseño ya vienen impresos.
/// </summary>
public class ConfigCartaPorte
{
    // Talonario de versiones anteriores: al arrancar se copia a la lista de talonarios (Configuración › Talonarios).
    // Ya no se edita desde acá; se deja para no perder el dato en las PCs que actualizan.
    public string Cai { get; set; } = "51413215262469";
    public DateOnly? CaiVencimiento { get; set; } = new DateOnly(2026, 10, 8);
    public int NumeroDesde { get; set; } = 23701;
    public int NumeroHasta { get; set; } = 25700;

    // Destinatario ("Señor/es") de versiones anteriores: al arrancar pasa a ser la fábrica por defecto (Maestros › Fábricas).
    // Ya no se edita desde acá; queda como respaldo si no hay ninguna fábrica cargada.
    public string Senores { get; set; } = "YPF S.A.";
    public string? Nombre { get; set; }
    public string? Domicilio { get; set; }
    public string? Localidad { get; set; }
    public string? Cuit { get; set; }
    public string? Telefono { get; set; }
    public string? CodigoPostal { get; set; }
    public string? Provincia { get; set; } = "Buenos Aires";
    public string? CondicionIva { get; set; } = "Responsable Inscripto";

    public string? TransportistaNombre { get; set; } = "G&T LOGISTICA S.A.";
    /// <summary>Lugar de carga de las devoluciones: el vacío sale físicamente de la playa de G&T.</summary>
    public string? LugarCargaDevolucion { get; set; } = "PLAYA G&T - CAMINO ALTERNATIVO ESQ. PERU, ENSENADA";
    public int Copias { get; set; } = 4;

    // Aviso para el chofer en la carta de retiro, según si el aditivo requiere calentamiento (Aditivos).
    public string? LeyendaDescargaEnElDia { get; set; } = "ESTE ISOTANQUE DESCARGA EN EL DIA, PASAR PRIMERO POR LA BALANZA PARA PESARLO";
    public string? LeyendaCalienta { get; set; } = "ESTE ISOTANQUE REQUIERE CALENTAMIENTO: NO DESCARGA EN EL DIA, DEJARLO CALENTANDO";

    // Calibración (mm, positivo = a la derecha / hacia abajo). Primero se corre toda la hoja (lo que corre la impresora)
    // y después cada sección por separado (lo que corre la imprenta en el preimpreso).
    public double CorrimientoXmm { get; set; }
    public double CorrimientoYmm { get; set; }
    public Corrimiento Fecha { get; set; } = new();
    public Corrimiento Datos { get; set; } = new();
    public Corrimiento Cuerpo { get; set; } = new();
    public Corrimiento Pie { get; set; } = new();

    /// <summary>Corrimiento final de una sección: el de toda la hoja más el propio.</summary>
    public (double X, double Y) Total(SeccionCarta s)
    {
        if (s == SeccionCarta.Hoja) return (CorrimientoXmm, CorrimientoYmm);
        var p = Propio(s);
        return (CorrimientoXmm + p.X, CorrimientoYmm + p.Y);
    }

    /// <summary>Solo el ajuste de la sección (sin el de toda la hoja).</summary>
    public (double X, double Y) Propio(SeccionCarta s) => s switch
    {
        SeccionCarta.Hoja => (CorrimientoXmm, CorrimientoYmm),
        _ => De(s) is { } c ? (c.X, c.Y) : (0, 0)
    };

    public void Mover(SeccionCarta s, double dx, double dy)
    {
        if (s == SeccionCarta.Hoja)
        {
            CorrimientoXmm = Math.Round(CorrimientoXmm + dx, 1);
            CorrimientoYmm = Math.Round(CorrimientoYmm + dy, 1);
        }
        else if (De(s) is { } c)
        {
            c.X = Math.Round(c.X + dx, 1);
            c.Y = Math.Round(c.Y + dy, 1);
        }
    }

    public void Reiniciar(SeccionCarta s)
    {
        if (s == SeccionCarta.Hoja) { CorrimientoXmm = 0; CorrimientoYmm = 0; }
        else if (De(s) is { } c) { c.X = 0; c.Y = 0; }
    }

    private Corrimiento? De(SeccionCarta s) => s switch
    {
        SeccionCarta.Fecha => Fecha,
        SeccionCarta.Datos => Datos,
        SeccionCarta.Cuerpo => Cuerpo,
        SeccionCarta.Pie => Pie,
        _ => null
    };
}

/// <summary>Partes del remito que se calibran por separado.</summary>
public enum SeccionCarta
{
    /// <summary>Toda la hoja junta.</summary>
    Hoja,
    /// <summary>Día, mes y año en el recuadro del número de remito.</summary>
    Fecha,
    /// <summary>Señor/es, domicilio, CUIT, condición de IVA y lugar de carga.</summary>
    Datos,
    /// <summary>Renglones de artículo, descripción y cantidad (el isotanque).</summary>
    Cuerpo,
    /// <summary>Datos del transportista, lugar de entrega y tipo de viaje.</summary>
    Pie
}

public class Corrimiento
{
    public double X { get; set; }
    public double Y { get; set; }
}

/// <summary>
/// Las cargas de puerto las hace un tercero (Carvet): al completar el viaje se precargan estos datos (se pueden cambiar).
/// Excepción: las terminales de <see cref="TerminalesSinDefecto"/> las hace G&T, ahí no se precarga nada.
/// </summary>
public class ConfigCargasPuerto
{
    public string? Chofer { get; set; } = "REINA CARLOS";
    public string? Tractor { get; set; } = "AA 088 YT";
    public string? Semi { get; set; } = "FOT 954";
    /// <summary>Terminales separadas por coma donde NO se precarga el chofer, tractor y semi de Carvet.</summary>
    public string? TerminalesSinDefecto { get; set; } = "TECPLATA, DEFILAP";

    /// <summary>¿Hay que precargar los datos de Carvet? No, si el puerto o la terminal del Excel está en la lista de excepciones.</summary>
    public bool Precarga(params string?[] terminales)
    {
        static string K(string? x) => Texto.Clave(x).Replace(" ", "");   // "TEC PLATA" = "TECPLATA"
        var excluidas = (TerminalesSinDefecto ?? "").Split([',', ';'], StringSplitOptions.RemoveEmptyEntries)
            .Select(K).Where(x => x.Length > 0).ToList();
        return !terminales.Select(K).Any(t => t.Length > 0 && excluidas.Any(e => t.Contains(e)));
    }
}
