using MudBlazor;

namespace GyT.Fletes.Components.Layout;

/// <summary>Colores de G&T Logística: rojo, negro y naranja (como el ploteo de los camiones).</summary>
public static class GyTTheme
{
    public const string Rojo = "#C8102E";
    public const string Naranja = "#F39200";
    public const string Negro = "#141414";

    public static readonly MudTheme Tema = new()
    {
        PaletteLight = new PaletteLight
        {
            Primary = Rojo,
            PrimaryDarken = "#A30D25",
            Secondary = Naranja,
            Tertiary = Negro,
            Background = "#F2F2F3",
            Surface = "#FFFFFF",
            AppbarBackground = Negro,
            DrawerBackground = Negro,
            DrawerText = "#C9CACC",
            TextPrimary = "#161616",
            TextSecondary = "#5A5F66",
            Success = "#0B6B3A",
            Warning = "#9A6700",
            Error = "#A8231A",
            Info = "#1F5FAD",
            LinesDefault = "#E4E5E7",
            TableLines = "#EDF0F3",
            Divider = "#E4E5E7",
        },
        Typography = new Typography
        {
            Default = new DefaultTypography
            {
                FontFamily = ["Plus Jakarta Sans", "Segoe UI", "system-ui", "sans-serif"],
                FontSize = "0.875rem",
            },
            Button = new ButtonTypography
            {
                FontFamily = ["Plus Jakarta Sans", "Segoe UI", "system-ui", "sans-serif"],
                FontWeight = "700",
                TextTransform = "none",
            },
        },
        LayoutProperties = new LayoutProperties { DefaultBorderRadius = "10px" },
    };
}
