namespace GyT.Fletes.Components.Shared;

/// <summary>
/// Marca qué propiedades muestra y edita el ABM genérico. La clase describe sus campos;
/// el componente se adapta solo (tabla + formulario), sin parámetros por pantalla.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class AbmCampoAttribute(string etiqueta) : Attribute
{
    public string Etiqueta { get; } = etiqueta;
    public int Orden { get; set; }
    public bool Requerido { get; set; }
    public bool Mono { get; set; }
    public bool Mayusculas { get; set; }
    /// <summary>Lista separada por comas: muestra un desplegable en lugar de un texto libre.</summary>
    public string? Opciones { get; set; }
    /// <summary>Desplegable armado desde la base (ver FuentesAbm), por ejemplo Propio + transportistas.</summary>
    public string? Fuente { get; set; }
    public string? Ayuda { get; set; }

    /// <summary>Campo que identifica el registro al importar desde Excel (si existe, se actualiza).</summary>
    public bool Clave { get; set; }
    /// <summary>
    /// La clave puede venir vacía: la fila vacía actualiza el único registro sin clave
    /// (el destino por defecto, que no tiene lugar).
    /// </summary>
    public bool ClaveOpcional { get; set; }
    /// <summary>Se compara y guarda como patente (oaa751 = OAA 751).</summary>
    public bool EsPatente { get; set; }
    /// <summary>Otros nombres de columna aceptados al importar, separados por coma.</summary>
    public string? Alias { get; set; }
    /// <summary>Valores del Excel que equivalen a una opción: "GYT=G&amp;T|EVENTUAL=G&amp;T".</summary>
    public string? Equivalencias { get; set; }
}
