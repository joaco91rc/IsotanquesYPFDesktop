namespace GyT.Fletes.Services;

/// <summary>Avisos simples entre pantallas (por ejemplo, para refrescar el contador de pendientes del menú).</summary>
public class AppEvents
{
    public event Action? DatosCambiaron;
    public void NotificarCambios() => DatosCambiaron?.Invoke();
}
