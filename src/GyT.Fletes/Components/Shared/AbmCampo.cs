using System.Reflection;

namespace GyT.Fletes.Components.Shared;

/// <summary>Propiedad + metadata leída por reflexión una sola vez por tipo.</summary>
public sealed record AbmCampo(PropertyInfo Prop, AbmCampoAttribute Meta)
{
    public bool EsBool => Prop.PropertyType == typeof(bool);
    public string[] Opciones => OpcionesCargadas
        ?? Meta.Opciones?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) ?? [];

    /// <summary>Opciones leídas de la base para los campos con Fuente (las carga AbmGenerico).</summary>
    public string[]? OpcionesCargadas { get; set; }

    public static List<AbmCampo> De<T>() => typeof(T).GetProperties()
        .Select(p => (p, a: p.GetCustomAttribute<AbmCampoAttribute>()))
        .Where(x => x.a is not null)
        .OrderBy(x => x.a!.Orden)
        .Select(x => new AbmCampo(x.p, x.a!))
        .ToList();

    public static T Clonar<T>(T origen) where T : new()
    {
        var copia = new T();
        foreach (var p in typeof(T).GetProperties().Where(p => p.CanRead && p.CanWrite))
            p.SetValue(copia, p.GetValue(origen));
        return copia;
    }
}
