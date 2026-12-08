namespace Xpress.Engine.Copy.Internal;

/// <summary>Orden natural de nombres: «Capítulo 2» antes que «Capítulo 10». Sin distinguir mayúsculas.</summary>
internal sealed class NaturalComparer : IComparer<string>
{
    public static NaturalComparer Instance { get; } = new();

    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x is null) return -1;
        if (y is null) return 1;
        int i = 0, j = 0;
        while (i < x.Length && j < y.Length)
        {
            if (char.IsAsciiDigit(x[i]) && char.IsAsciiDigit(y[j]))
            {
                int si = i, sj = j;
                while (i < x.Length && char.IsAsciiDigit(x[i])) i++;
                while (j < y.Length && char.IsAsciiDigit(y[j])) j++;
                var a = x.AsSpan(si, i - si).TrimStart('0');
                var b = y.AsSpan(sj, j - sj).TrimStart('0');
                if (a.Length != b.Length) return a.Length.CompareTo(b.Length);
                var c = a.CompareTo(b, StringComparison.Ordinal);
                if (c != 0) return c;
                continue;
            }
            // Atajo: iguales, o letras ASCII iguales sin mayúsculas (lo normal en rutas largas con el
            // mismo principio). Solo lo distinto pasa por la comparación cultural, que es lenta.
            if (x[i] == y[j] || (char.IsAscii(x[i]) && char.IsAscii(y[j]) && char.ToLowerInvariant(x[i]) == char.ToLowerInvariant(y[j])))
            {
                i++; j++;
                continue;
            }
            var d = string.Compare(x, i, y, j, 1, StringComparison.CurrentCultureIgnoreCase);
            if (d != 0) return d;
            i++; j++;
        }
        return (x.Length - i).CompareTo(y.Length - j);
    }
}
