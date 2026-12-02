using GyT.Fletes.Components.Shared;
using GyT.Fletes.Data;

namespace GyT.Fletes.Services;

/// <summary>
/// Resuelve los desplegables del ABM genérico que salen de la base ([AbmCampo(Fuente = ...)]).
/// La pantalla no sabe de dónde vienen: el campo declara la fuente y acá se arma la lista.
/// </summary>
public class AbmOpcionesService(MaestrosService maestros)
{
    public async Task<string[]> ObtenerAsync(string fuente)
    {
        var transportistas = (await maestros.TransportistasAsync(soloActivos: true)).Select(t => t.Nombre);
        return fuente switch
        {
            FuentesAbm.Transportistas => [TiposChofer.Propio, .. transportistas],
            FuentesAbm.TiposSemi => [TiposSemi.AranaYpf, TiposChofer.Propio, .. transportistas],
            FuentesAbm.Lugares => (await maestros.LugaresAsync(soloActivos: true)).Select(l => l.Nombre).ToArray(),
            _ => throw new ArgumentException($"Fuente de opciones desconocida: {fuente}")
        };
    }

    /// <summary>Carga las opciones de todos los campos con Fuente (se llama al abrir la pantalla y al recargar).</summary>
    public async Task CargarAsync(IEnumerable<AbmCampo> campos)
    {
        foreach (var c in campos.Where(c => c.Meta.Fuente is not null))
            c.OpcionesCargadas = await ObtenerAsync(c.Meta.Fuente!);
    }
}
