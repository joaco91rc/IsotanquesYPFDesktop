using GyT.Fletes.Components.Shared;

namespace GyT.Fletes.Data;

public static class TiposMovimiento
{
    public const string Cile = "CILE";
    public const string Devolucion = "DEVOLUCION";
    public const string Puerto = "PUERTO";
    public static readonly string[] Todos = [Cile, Devolucion, Puerto];
}

public static class TiposConcepto
{
    public const string Interno = "Interno";
    public const string EstadiaCile = "EstadiaCILE";
    public const string EstadiaDevolucion = "EstadiaDevolucion";
    public const string Estadia14 = "Estadia14";
    public const string TramoKm = "TramoKm";
}

public static class EstadosLiquidacion
{
    public const string Generada = "Generada";
    public const string Enviada = "Enviada";
    public const string Anulada = "Anulada";
}

public class Lugar
{
    public int Id { get; set; }

    [AbmCampo("Nombre", Orden = 1, Requerido = true, Mayusculas = true, Clave = true, Alias = "LUGAR")]
    public string Nombre { get; set; } = "";

    [AbmCampo("Domicilio (para la carta de porte)", Orden = 6, Ayuda = "Se imprime junto al nombre en Lugar de carga / Lugar de entrega")]
    public string? Domicilio { get; set; }

    [AbmCampo("Tipo de movimiento si es origen", Orden = 2, Opciones = "CILE,DEVOLUCION,PUERTO",
        Ayuda = "CILE → DEVOLUCION · EXOLGAN / PUERTO BS AS → PUERTO · el resto → CILE")]
    public string TipoMovimientoComoOrigen { get; set; } = TiposMovimiento.Cile;

    [AbmCampo("Planta de descarga (CILE, DAPSA)", Orden = 3,
        Ayuda = "Donde se descarga el isotanque. Se usa en el ciclo de isotanques")]
    public bool EsPlantaDescarga { get; set; }

    [AbmCampo("Puerto (abastecimiento a Exologística)", Orden = 4,
        Ayuda = "Puertos o terminales de donde se llevan isotanques a Exologística: PUERTO BS AS, EXOLGAN, TECPLATA")]
    public bool EsPuerto { get; set; }

    [AbmCampo("Activo", Orden = 5)]
    public bool Activo { get; set; } = true;
}

public static class Categorias
{
    public const string Ypf = "Viajes YPF";
    public const string Abastecimiento = "Abastecimiento Exologística";
    public static readonly string[] Todas = [Ypf, Abastecimiento];
}

public class Semi
{
    public int Id { get; set; }

    [AbmCampo("Patente", Orden = 1, Requerido = true, Mono = true, Clave = true, EsPatente = true,
        Alias = "SEMI,PATENTE SEMI,DOMINIO", Ayuda = "Se normaliza sola: oaa751 → OAA 751")]
    public string Patente { get; set; } = "";

    /// <summary>Lo que se guarda en la base. Araña YPF = viaje Normal (lista YPF, sin estadía).</summary>
    public bool EsAranaYPF { get; set; }

    /// <summary>Semi de un tercero. Para la tarifa cuenta igual que uno de G&T (Eventual, lista GYT, con estadías).</summary>
    public bool EsSubcontratado { get; set; }

    /// <summary>Nombre del transportista dueño del semi (null = propio de G&T).</summary>
    public string? Transportista { get; set; }

    /// <summary>Vista amigable de EsAranaYPF / Transportista para el ABM (no se guarda: se calcula).</summary>
    [AbmCampo("Tipo", Orden = 2, Fuente = FuentesAbm.TiposSemi, Alias = "ARAÑA,TIPO SEMI,TRANSPORTISTA",
        Equivalencias = "ARANA=Araña YPF|YPF=Araña YPF|NORMAL=Araña YPF|SI=Araña YPF|GYT=Propio|GT=Propio|G&T=Propio|EVENTUAL=Propio|NO=Propio|P=Propio",
        Ayuda = "Araña YPF → viaje Normal, tarifa YPF, sin estadía · Propio o de un transportista → viaje Eventual, tarifa GYT")]
    public string Tipo
    {
        get => EsAranaYPF ? TiposSemi.AranaYpf : Transportista ?? (EsSubcontratado ? TiposSemi.Subcontratado : TiposChofer.Propio);
        set
        {
            EsAranaYPF = value == TiposSemi.AranaYpf;
            Transportista = value is null or TiposSemi.AranaYpf or TiposChofer.Propio or TiposSemi.Gyt ? null : value;
            EsSubcontratado = Transportista is not null;
        }
    }

    [AbmCampo("Activo", Orden = 3)]
    public bool Activo { get; set; } = true;
}

public static class TiposSemi
{
    public const string AranaYpf = "Araña YPF";
    /// <summary>Nombre viejo de "Propio" (se acepta al importar).</summary>
    public const string Gyt = "G&T";
    /// <summary>Semis marcados como subcontratados antes de que existieran los transportistas.</summary>
    public const string Subcontratado = "SUBCONTRATADO";
}

/// <summary>Choferes, tractores y semis: "Propio" (G&T) o el nombre de un transportista.</summary>
public static class TiposChofer
{
    public const string Propio = "Propio";
}

/// <summary>Listas que el ABM genérico arma desde la base (en vez de opciones fijas).</summary>
public static class FuentesAbm
{
    /// <summary>Propio + transportistas activos.</summary>
    public const string Transportistas = "transportistas";
    /// <summary>Araña YPF + Propio + transportistas activos.</summary>
    public const string TiposSemi = "tipos-semi";
    /// <summary>Lugares activos.</summary>
    public const string Lugares = "lugares";
}

/// <summary>Empresa de transporte que le hace viajes a G&T (Carvet, etc.). Se asocia a choferes, tractores y semis.</summary>
public class Transportista
{
    public int Id { get; set; }

    [AbmCampo("Nombre", Orden = 1, Requerido = true, Mayusculas = true, Clave = true, Alias = "TRANSPORTISTA,EMPRESA,RAZON SOCIAL",
        Ayuda = "Como querés verlo en los desplegables, por ejemplo CARVET")]
    public string Nombre { get; set; } = "";

    [AbmCampo("CUIT", Orden = 2, Mono = true, Ayuda = "Opcional")]
    public string? Cuit { get; set; }

    [AbmCampo("Teléfono", Orden = 3, Alias = "TELEFONO,CONTACTO")]
    public string? Telefono { get; set; }

    [AbmCampo("Activo", Orden = 4)]
    public bool Activo { get; set; } = true;
}

public class Tractor
{
    public int Id { get; set; }

    [AbmCampo("Patente", Orden = 1, Requerido = true, Mono = true, Clave = true, EsPatente = true,
        Alias = "TRACTOR,PATENTE TRACTOR,PATENTE CAMION,CAMION,DOMINIO", Ayuda = "Se normaliza sola: aa123bb → AA 123 BB")]
    public string Patente { get; set; } = "";

    [AbmCampo("Descripción", Orden = 2, Alias = "MARCA,MODELO,DESCRIPCION", Ayuda = "Opcional: marca y modelo")]
    public string? Descripcion { get; set; }

    /// <summary>"Propio" o el nombre del transportista (la columna se sigue llamando Tipo).</summary>
    [AbmCampo("Transportista", Orden = 3, Fuente = FuentesAbm.Transportistas, Alias = "TIPO,EMPRESA",
        Equivalencias = "P=Propio|G&T=Propio|GYT=Propio", Ayuda = "Propio (G&T) o el transportista dueño del tractor")]
    public string Tipo { get; set; } = TiposChofer.Propio;

    [AbmCampo("Activo", Orden = 4)]
    public bool Activo { get; set; } = true;
}

/// <summary>Control interno de G&T: no cambia el cálculo ni lo que se manda a YPF.</summary>
public class Chofer
{
    public int Id { get; set; }

    [AbmCampo("Nombre", Orden = 1, Requerido = true, Mayusculas = true, Clave = true, Alias = "CHOFER,APELLIDO Y NOMBRE",
        Ayuda = "Como aparece en el Excel de viajes, por ejemplo REINA CARLOS")]
    public string Nombre { get; set; } = "";

    [AbmCampo("DNI", Orden = 2, Mono = true, Alias = "DOCUMENTO,NRO DOCUMENTO,N DOCUMENTO,DNI CHOFER",
        Ayuda = "Solo números (se sacan los puntos solos)")]
    public string? Dni { get; set; }

    /// <summary>"Propio" o el nombre del transportista para el que maneja (la columna se sigue llamando Tipo).</summary>
    [AbmCampo("Transportista", Orden = 3, Fuente = FuentesAbm.Transportistas, Alias = "TIPO,EMPRESA",
        Equivalencias = "P=Propio|G&T=Propio|GYT=Propio", Ayuda = "Propio (G&T) o el transportista para el que maneja")]
    public string Tipo { get; set; } = TiposChofer.Propio;

    [AbmCampo("Activo", Orden = 4)]
    public bool Activo { get; set; } = true;

    /// <summary>Cómo se muestra en los desplegables (se puede buscar por nombre o por DNI).</summary>
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public string Etiqueta => Dni is { Length: > 0 } d ? $"{Nombre} · DNI {d} · {Tipo}" : $"{Nombre} · {Tipo}";
}

public class TarifaLista
{
    public int Id { get; set; }
    public string Codigo { get; set; } = "";
    public string Nombre { get; set; } = "";
    public string AplicaA { get; set; } = "";
}

public class Importacion
{
    public int Id { get; set; }
    public string Tipo { get; set; } = "";
    public string Archivo { get; set; } = "";
    public DateTime Fecha { get; set; } = DateTime.Now;
    public int FilasNuevas { get; set; }
    public int FilasActualizadas { get; set; }
    public int FilasOmitidas { get; set; }
}

public class TarifaVigencia
{
    public int Id { get; set; }
    public DateOnly FechaDesde { get; set; }
    public string Nombre { get; set; } = "";
    public string? Origen { get; set; }
    public int? ImportacionId { get; set; }
    public DateTime FechaCarga { get; set; } = DateTime.Now;
}

public class TarifaRuta
{
    public int VigenciaId { get; set; }
    public int ListaId { get; set; }
    public int OrigenId { get; set; }
    public int DestinoId { get; set; }
    public long PrecioCent { get; set; }

    public TarifaLista? Lista { get; set; }
    public Lugar? Origen { get; set; }
    public Lugar? Destino { get; set; }
}

public class TarifaConcepto
{
    public int Id { get; set; }
    public int VigenciaId { get; set; }
    public string Tipo { get; set; } = "";
    public int? KmDesde { get; set; }
    public int? KmHasta { get; set; }
    public long PrecioCent { get; set; }
}

public class Liquidacion
{
    public int Id { get; set; }
    public int Numero { get; set; }
    public string? OC { get; set; }
    public DateTime FechaGeneracion { get; set; } = DateTime.Now;
    public bool IncluyeInterno { get; set; } = true;
    public long ImporteInternoCent { get; set; }
    public double PorcentajeIVA { get; set; } = 21;
    public string Estado { get; set; } = EstadosLiquidacion.Generada;
    public DateTime? FechaEnvio { get; set; }
    public string? Observacion { get; set; }
}

/// <summary>
/// Reclamo de estadía sobre un viaje ya liquidado: días de estadía que no se cobraron (o se cobraron de menos) y se le
/// reclaman a YPF. Entra en la próxima liquidación como "Estadía reclamada" con el isotanque y la ruta del viaje.
/// </summary>
public class ReclamoEstadia
{
    public int Id { get; set; }
    /// <summary>Viaje liquidado sobre el que se reclama.</summary>
    public int ViajeId { get; set; }
    public int Dias { get; set; }
    /// <summary>Valor de un día de estadía (se propone el de la tarifa del viaje; se puede cambiar).</summary>
    public long ValorDiaCent { get; set; }
    public long ImporteCent { get; set; }
    /// <summary>Concepto de la tarifa del que salió el valor (Estadía CILE o Estadía devolución).</summary>
    public string? Concepto { get; set; }
    public string? Motivo { get; set; }
    /// <summary>Liquidación en la que se cobra (null = entra en la próxima).</summary>
    public int? LiquidacionId { get; set; }
    public DateTime FechaAlta { get; set; } = DateTime.Now;

    public Viaje? Viaje { get; set; }
    public Liquidacion? Liquidacion { get; set; }

    public string Descripcion => $"Estadía reclamada · isotanque {Viaje?.Isotanque ?? "—"} · {Viaje?.Origen?.Nombre} → {Viaje?.Destino?.Nombre}";
}

public class Viaje
{
    public int Id { get; set; }
    public string CartaPorte { get; set; } = "";

    // Datos cargados
    public DateOnly FechaPedido { get; set; }
    public DateOnly FechaSalidaYPF { get; set; }
    public TimeOnly? HoraSalida { get; set; }
    public int SemiId { get; set; }
    public string? Tractor { get; set; }
    public int? ChoferId { get; set; }
    /// <summary>Nombre del chofer tal como quedó al cargar el viaje (para buscar y exportar sin joins).</summary>
    public string? Chofer { get; set; }
    public int OrigenId { get; set; }
    public int DestinoId { get; set; }
    public string? Isotanque { get; set; }
    public string? Denominacion { get; set; }
    public string? CileNro { get; set; }
    public string? ReporteLavadero { get; set; }
    public string? Observaciones { get; set; }
    public int? Km { get; set; }

    // Calculados (se congelan al liquidar)
    public bool? EsNormal { get; set; }
    public string? TipoMovimiento { get; set; }
    public int? VigenciaId { get; set; }
    public long FleteCent { get; set; }
    public long FleteKmCent { get; set; }
    public int DiasEstadia { get; set; }
    public long EstadiaCent { get; set; }
    public bool AplicaEstadia14 { get; set; }
    public long Estadia14Cent { get; set; }
    public long TotalCent { get; private set; }   // columna calculada en la base
    public string? ErrorCalculo { get; set; }

    // Ciclo de isotanque (null = viaje importado desde Excel)
    public int? CicloId { get; set; }
    /// <summary>"Retiro" o "Devolucion" cuando el viaje lo generó el ciclo del isotanque.</summary>
    public string? Rol { get; set; }
    /// <summary>El ciclo todavía no terminó la parte que define la estadía: no entra en la liquidación.</summary>
    public bool EnCurso { get; set; }

    // Liquidación
    public int? LiquidacionId { get; set; }
    public int? ImportacionId { get; set; }
    public DateTime FechaAlta { get; set; } = DateTime.Now;
    public DateTime? FechaModificacion { get; set; }

    public Semi? Semi { get; set; }
    public Lugar? Origen { get; set; }
    public Lugar? Destino { get; set; }
    public TarifaVigencia? Vigencia { get; set; }
    public Liquidacion? Liquidacion { get; set; }
    /// <summary>
    /// Tramos operativos internos. Vacío = el viaje se hizo de punta a punta.
    /// Dos filas = el viaje comercial se liquidó completo a YPF, pero internamente lo hicieron dos choferes.
    /// </summary>
    public List<ViajeTramo> Tramos { get; set; } = [];

    /// <summary>Total en memoria (sirve antes de guardar, cuando la columna calculada todavía no se refrescó).</summary>
    public long TotalCalculadoCent => FleteCent + FleteKmCent + EstadiaCent + Estadia14Cent;
    public bool Pendiente => LiquidacionId is null;
    public bool Dividido => Tramos.Count == 2;
    public string Ruta => $"{Origen?.Nombre} → {Destino?.Nombre}";
    public string Descripcion => $"{Origen?.Nombre} {Destino?.Nombre} - {(EsNormal == true ? "Normal" : "Eventual")}";
    /// <summary>Sale de un puerto hacia Exologística: se muestra y se liquida en la solapa de abastecimiento.</summary>
    public bool EsAbastecimiento => Origen?.EsPuerto == true;
    public string Categoria => EsAbastecimiento ? Categorias.Abastecimiento : Categorias.Ypf;
}


/// <summary>
/// Tramo operativo de un viaje YPF dividido. No participa de la liquidación a YPF:
/// sirve para dejar asentado qué chofer/equipo hizo cada parte del recorrido.
/// </summary>
public class ViajeTramo
{
    public int Id { get; set; }
    public int ViajeId { get; set; }
    public int Orden { get; set; }

    public int OrigenId { get; set; }
    public int DestinoId { get; set; }

    public string? Tractor { get; set; }
    public int SemiId { get; set; }
    public int? ChoferId { get; set; }
    public string? Chofer { get; set; }
    public int? Km { get; set; }

    public Viaje? Viaje { get; set; }
    public Lugar? Origen { get; set; }
    public Lugar? Destino { get; set; }
    public Semi? Semi { get; set; }

    public string Ruta => $"{Origen?.Nombre} → {Destino?.Nombre}";
}

public class Usuario
{
    public int Id { get; set; }
    public string NombreUsuario { get; set; } = "";
    public string? NombreCompleto { get; set; }
    public string PasswordHash { get; set; } = "";
    public bool DebeCambiarPassword { get; set; }
    public int IntentosFallidos { get; set; }
    public DateTime? BloqueadoHasta { get; set; }
    public DateTime? UltimoAcceso { get; set; }
    public bool Activo { get; set; } = true;
}

// ===================== Isotanques =====================

public static class RolesViaje
{
    public const string Retiro = "Retiro";
    public const string Devolucion = "Devolucion";
}

public static class EstadosIsotanque
{
    public const string ARetirar = "A retirar";
    public const string LlenoPlaya = "Lleno en playa";
    public const string EnPlanta = "En planta";
    public const string VacioPlaya = "Vacío en playa";
    public const string DevolucionSolicitada = "Devolución solicitada";
    public const string DevolucionProgramada = "Devolución programada";
    public const string Devuelto = "Devuelto";

    public static readonly string[] Orden =
        [ARetirar, LlenoPlaya, EnPlanta, VacioPlaya, DevolucionSolicitada, DevolucionProgramada, Devuelto];
}

/// <summary>
/// A quién se le entrega el isotanque: los datos del bloque "Señor/es" de la carta de porte (Carmocal S.A. en CARMOCAL VARELA).
/// Va asociado al lugar de entrega (la planta en el retiro, el lugar de devolución en la devolución).
/// El que está "por defecto" se usa en los lugares que no tienen datos propios.
/// </summary>
public class DestinoIsotanque
{
    public int Id { get; set; }

    // Al importar, un destino se reconoce por su lugar (hay uno por lugar); el que no tiene lugar es el por defecto.
    [AbmCampo("Lugar de entrega", Orden = 1, Fuente = FuentesAbm.Lugares, Alias = "LUGAR,DESTINO", Clave = true, ClaveOpcional = true,
        Ayuda = "Cuando el isotanque se entrega acá, la carta lleva estos datos. Vacío = el destinatario por defecto")]
    public string? Lugar { get; set; }

    [AbmCampo("Señor/es", Orden = 2, Requerido = true, Alias = "SENORES,SEÑORES",
        Ayuda = "Como va en el remito: CARMOCAL VARELA")]
    public string Senores { get; set; } = "";

    [AbmCampo("Nombre", Orden = 3, Alias = "RAZON SOCIAL", Ayuda = "Razón social: Carmocal S.A.")]
    public string? Nombre { get; set; }

    [AbmCampo("C.U.I.T.", Orden = 4, Mono = true, Alias = "CUIT")]
    public string? Cuit { get; set; }

    [AbmCampo("Domicilio", Orden = 5)]
    public string? Domicilio { get; set; }

    [AbmCampo("Localidad", Orden = 6)]
    public string? Localidad { get; set; }

    [AbmCampo("C.P.", Orden = 7, Alias = "CP,CODIGO POSTAL")]
    public string? CodigoPostal { get; set; }

    [AbmCampo("Provincia", Orden = 8)]
    public string? Provincia { get; set; } = "Buenos Aires";

    [AbmCampo("Teléfono", Orden = 9, Alias = "TELEFONO")]
    public string? Telefono { get; set; }

    [AbmCampo("Cond. I.V.A.", Orden = 10, Opciones = "Responsable Inscripto,Monotributo,Exento,Consumidor Final", Alias = "IVA,CONDICION IVA")]
    public string? CondicionIva { get; set; }

    [AbmCampo("Por defecto", Orden = 11, Ayuda = "Solo el destino SIN lugar: se usa en los lugares que no tienen destinatario propio (YPF S.A.). En los que tienen lugar se ignora")]
    public bool PorDefecto { get; set; }

    [AbmCampo("Activo", Orden = 12)]
    public bool Activo { get; set; } = true;
}

public class Aditivo
{
    public int Id { get; set; }

    [AbmCampo("Nombre", Orden = 1, Requerido = true, Mayusculas = true, Clave = true, Alias = "ADITIVO,PRODUCTO")]
    public string Nombre { get; set; } = "";

    [AbmCampo("Carga peligrosa", Orden = 2, Alias = "PELIGROSA")]
    public bool CargaPeligrosa { get; set; }

    [AbmCampo("Requiere calentamiento", Orden = 3, Alias = "CALIENTA,CALENTAMIENTO")]
    public bool RequiereCalentamiento { get; set; }

    [AbmCampo("Activo", Orden = 4)]
    public bool Activo { get; set; } = true;
}

/// <summary>
/// Un paso completo de un isotanque: desde el pedido semanal de YPF hasta que se devuelve vacío.
/// El mismo número de isotanque vuelve a aparecer en otro ciclo cuando YPF lo pide de nuevo.
/// </summary>
public class IsotanqueCiclo
{
    public int Id { get; set; }
    public string Isotanque { get; set; } = "";
    public int AditivoId { get; set; }
    public string Estado { get; set; } = EstadosIsotanque.ARetirar;
    /// <summary>Fecha pedido de la fila del mail de YPF: desde acá corre la estadía de la carta de retiro.</summary>
    public DateOnly FechaPedido { get; set; }
    /// <summary>"CODIGO" del mail de YPF (código del producto en SAP). Va en Artículo de la carta de porte.</summary>
    public string? CodigoYpf { get; set; }
    /// <summary>"INTERNO" del mail de YPF (ej. CILE0012/26). Es el CILE Nº del viaje.</summary>
    public string? Interno { get; set; }
    public DateOnly? FechaEstimadaIngreso { get; set; }

    // Retiro (un solo remito: Exologística → playa → planta)
    public string? CartaPorteRetiro { get; set; }
    public DateOnly? FechaRetiro { get; set; }
    public int? LugarRetiroId { get; set; }
    public int? PlantaId { get; set; }
    public int? ViajeRetiroId { get; set; }
    public DateOnly? FechaLlegadaPlaya { get; set; }

    // En planta
    public DateOnly? FechaIngresoPlanta { get; set; }
    public DateOnly? FechaSalidaVacio { get; set; }
    public TimeOnly? HoraSalidaVacio { get; set; }

    // Devolución
    public DateOnly? FechaSolicitudDevolucion { get; set; }
    public int? LugarDevolucionId { get; set; }
    public DateOnly? FechaDevolucionProgramada { get; set; }
    public string? CartaPorteDevolucion { get; set; }
    public int? ViajeDevolucionId { get; set; }
    public DateOnly? FechaDevuelto { get; set; }
    /// <summary>Número del reporte del lavadero del isotanque. Se informa a YPF en el reporte de devoluciones.</summary>
    public string? ReporteLavadero { get; set; }
    /// <summary>
    /// Semi con el que el isotanque salió vacío de YPF (si no se indicó, el del retiro). Define la estadía de la devolución,
    /// que corre de la salida a la devolución: si salió en una araña de YPF no cobra, aunque se devuelva en un semi de G&amp;T;
    /// si salió en un semi de G&amp;T cobra, aunque se devuelva en una araña de YPF.
    /// </summary>
    public int? SemiSalidaId { get; set; }
    /// <summary>
    /// YPF lo rechazó lleno (por ejemplo, porque perdía): la devolución se hace LLENO, al lavadero, y cobra flete y estadía
    /// como cualquier devolución. Cuando vuelve la carta se abre el reingreso (un ciclo nuevo que retira lleno desde el lavadero).
    /// </summary>
    public bool DevolucionLleno { get; set; }
    /// <summary>Reingreso: este ciclo retira lleno desde el lavadero un isotanque que YPF había rechazado (el ciclo de origen).</summary>
    public int? CicloOrigenId { get; set; }

    // Impresión de las cartas (última vez y cantidad de veces que se mandó a imprimir)
    public DateTime? ImpresaRetiro { get; set; }
    public int ImpresionesRetiro { get; set; }
    public DateTime? ImpresaDevolucion { get; set; }
    public int ImpresionesDevolucion { get; set; }

    public string? Observaciones { get; set; }
    public DateTime FechaAlta { get; set; } = DateTime.Now;

    public Aditivo? Aditivo { get; set; }
    public Lugar? Planta { get; set; }
    public Lugar? LugarDevolucion { get; set; }
    public Semi? SemiSalida { get; set; }

    /// <summary>Fecha del último movimiento: sirve para saber cuántos días lleva en el estado actual.</summary>
    public DateOnly FechaEstadoActual => Estado switch
    {
        EstadosIsotanque.LlenoPlaya => FechaLlegadaPlaya ?? FechaRetiro ?? FechaPedido,
        EstadosIsotanque.EnPlanta => FechaIngresoPlanta ?? FechaPedido,
        EstadosIsotanque.VacioPlaya => FechaSalidaVacio ?? FechaPedido,
        EstadosIsotanque.DevolucionSolicitada => FechaSolicitudDevolucion ?? FechaPedido,
        EstadosIsotanque.DevolucionProgramada => FechaSolicitudDevolucion ?? FechaPedido,
        EstadosIsotanque.Devuelto => FechaDevuelto ?? FechaPedido,
        _ => FechaPedido
    };
}

/// <summary>
/// Carga de puerto a Exologística informada por YPF en Excel (FORMATO_YPF). No lleva carta de porte:
/// cuando se hace el viaje se completan semi, tractor y chofer y pasa a ser un viaje de abastecimiento.
/// </summary>
/// <summary>Tipos de carta de porte suelta (fuera del ciclo del pedido semanal).</summary>
public static class TiposCartaSuelta
{
    /// <summary>Viaje puntual: un isotanque con pérdida que va al lavadero y vuelve, un traslado entre lugares, etc.</summary>
    public const string Extraordinario = "Extraordinario";
    /// <summary>Carga de puerto que hace G&amp;T (las de Carvet no llevan carta).</summary>
    public const string Abastecimiento = "Carga de puerto";
}

/// <summary>
/// Carta de porte que no sale del ciclo de un isotanque del pedido semanal: viajes extraordinarios y cargas de puerto que
/// hace G&amp;T. Usa el mismo talonario y la misma impresión. Cuando vuelve la carta se completa el viaje (tractor, semi y
/// chofer) y queda como cualquier viaje: se calcula y se liquida a YPF.
/// </summary>
public class CartaSuelta
{
    public int Id { get; set; }
    public string Numero { get; set; } = "";
    public string Tipo { get; set; } = TiposCartaSuelta.Extraordinario;
    public DateOnly Fecha { get; set; }
    public int OrigenId { get; set; }
    public int DestinoId { get; set; }
    public string Isotanque { get; set; } = "";
    public string? Producto { get; set; }
    /// <summary>Viaja lleno (se imprime LLENO) o vacío.</summary>
    public bool Lleno { get; set; } = true;
    public string? Codigo { get; set; }
    public string? Interno { get; set; }
    /// <summary>Por qué se hace (por ejemplo "Pérdida: va al lavadero"). Pasa a las observaciones del viaje.</summary>
    public string? Motivo { get; set; }
    public int? CargaPuertoId { get; set; }
    /// <summary>Viaje que se generó al volver la carta (null = falta completarlo).</summary>
    public int? ViajeId { get; set; }
    public DateTime? Impresa { get; set; }
    public int Impresiones { get; set; }
    public DateTime FechaAlta { get; set; } = DateTime.Now;

    public Lugar? Origen { get; set; }
    public Lugar? Destino { get; set; }
}

public class CargaPuerto
{
    public int Id { get; set; }
    public string Contenedor { get; set; } = "";
    public string? Producto { get; set; }
    public string? InternoCile { get; set; }
    public string? PedidoYpf { get; set; }
    public string? RemitoDoxa { get; set; }
    public string? Buque { get; set; }
    public string? Terminal { get; set; }
    public int? OrigenId { get; set; }
    public DateOnly? Eta { get; set; }
    public DateOnly? SalidaPuerto { get; set; }
    public DateOnly? VencimientoForzoso { get; set; }
    public double? Kilos { get; set; }
    public string? Archivo { get; set; }
    public int? ViajeId { get; set; }
    public DateTime FechaAlta { get; set; } = DateTime.Now;

    public Lugar? Origen { get; set; }

    /// <summary>Se usa como carta de porte del viaje: estas cargas no tienen remito de G&T.</summary>
    public string Identificador => RemitoDoxa is { Length: > 0 } r ? $"DOXA {r}" : $"PTO {Contenedor}";
}

/// <summary>
/// Talonario de remitos - carta de porte preimpresos (imprenta). Se pueden cargar varios: el sistema usa el primero
/// que no esté vencido ni agotado y pasa solo al siguiente. El CAI viene impreso en el remito: acá es para avisar.
/// </summary>
public class Talonario
{
    public int Id { get; set; }
    public string Cai { get; set; } = "";
    public DateOnly? Vencimiento { get; set; }
    public int Desde { get; set; }
    public int Hasta { get; set; }
    public string? Observaciones { get; set; }
    public DateTime FechaAlta { get; set; } = DateTime.Now;

    public int Cantidad => Hasta - Desde + 1;
    public bool Contiene(int numero) => numero >= Desde && numero <= Hasta;
    public bool Vencido(DateOnly hoy) => Vencimiento is { } v && v < hoy;
}
