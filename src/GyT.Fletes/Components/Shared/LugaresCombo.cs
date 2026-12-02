using GyT.Fletes.Data;

namespace GyT.Fletes.Components.Shared;

/// <summary>Listas de lugares para los combos del ciclo de isotanques.</summary>
public static class LugaresCombo
{
    /// <summary>
    /// Dónde se retira lleno o se devuelve: todos los lugares. Primero los que no son planta (Exologística, lavaderos…) y
    /// después las plantas que también entregan o reciben isotanques (por ejemplo LOGINTER: se descarga, se retira y se devuelve).
    /// </summary>
    public static IEnumerable<ComboItem<int?>> RetiroODevolucion(IEnumerable<Lugar> lugares) =>
        lugares.OrderBy(l => l.EsPlantaDescarga).ThenBy(l => l.Nombre)
            .Select(l => new ComboItem<int?>(l.Id, l.EsPlantaDescarga ? $"{l.Nombre} (planta)" : l.Nombre));
}
