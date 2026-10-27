using System.Windows;

namespace GyT.Fletes;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        // Que nunca arranque más grande que la pantalla (notebooks con zoom de Windows al 125 % o 150 %).
        var area = SystemParameters.WorkArea;
        Width = Math.Min(Width, area.Width);
        Height = Math.Min(Height, area.Height);
        MinWidth = Math.Min(MinWidth, area.Width);
        MinHeight = Math.Min(MinHeight, area.Height);
    }

    /// <summary>
    /// Al arrancar, el foco del teclado queda en la ventana de WPF y no en la página: sin esto el cursor
    /// no aparece en la contraseña hasta hacer clic. Se le pasa el foco al navegador interno.
    /// </summary>
    private void Web_Initialized(object? sender, Microsoft.AspNetCore.Components.WebView.BlazorWebViewInitializedEventArgs e)
    {
        Activate();
        e.WebView.Focus();
    }
}
