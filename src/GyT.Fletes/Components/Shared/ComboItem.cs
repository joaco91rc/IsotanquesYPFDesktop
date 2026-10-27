namespace GyT.Fletes.Components.Shared;

/// <summary>Una opción del <see cref="Combo{TValue}"/>: el valor que se guarda y el texto que se ve y se busca.</summary>
public sealed record ComboItem<TValue>(TValue Value, string Texto);
