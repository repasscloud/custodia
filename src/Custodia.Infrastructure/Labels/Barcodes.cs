using System.Globalization;
using System.Text;
using Custodia.Domain.Common;
using QRCoder;

namespace Custodia.Infrastructure.Labels;

public static class Barcodes
{
    // Widths of the bars and spaces for each Code 128 symbol, from ISO/IEC 15417. 106 is the stop symbol.
    private static readonly string[] Patterns = (
        "212222 222122 222221 121223 121322 131222 122213 122312 132212 221213 221312 231212 112232 122132 122231 113222 123122 123221 " +
        "223211 221132 221231 213212 223112 312131 311222 321122 321221 312212 322112 322211 212123 212321 232121 111323 131123 131321 " +
        "112313 132113 132311 211313 231113 231311 112133 112331 132131 113123 113321 133121 313121 211331 231131 213113 213311 213131 " +
        "311123 311321 331121 312113 312311 332111 314111 221411 431111 111224 111422 121124 121421 141122 141221 112214 112412 122114 " +
        "122411 142112 142211 241211 221114 413111 241112 134111 111242 121142 121241 114212 124112 124211 411212 421112 421211 212141 " +
        "214121 412121 111143 111341 131141 114113 114311 411113 411311 113141 114131 311141 411131 211412 211214 211232 2331112").Split(' ');
    private const int StartB = 104, Stop = 106, Quiet = 10;

    /// <summary>One row of modules, true for black, including the blank margin a scanner needs on each side.</summary>
    public static bool[] Code128(string text)
    {
        if (text.Length == 0 || text.Any(c => c is < ' ' or > '~'))
            throw new DomainException($"'{text}' has characters that Code 128 labels cannot hold. Use a QR label instead.");
        var symbols = new List<int> { StartB };
        symbols.AddRange(text.Select(c => c - ' '));
        symbols.Add(symbols.Select((s, i) => s * Math.Max(1, i)).Sum() % 103);
        symbols.Add(Stop);
        var modules = new List<bool>(Enumerable.Repeat(false, Quiet));
        foreach (var symbol in symbols)
            for (var i = 0; i < Patterns[symbol].Length; i++) modules.AddRange(Enumerable.Repeat(i % 2 == 0, Patterns[symbol][i] - '0'));
        modules.AddRange(Enumerable.Repeat(false, Quiet));
        return [.. modules];
    }

    public static bool[][] Qr(string text)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        return data.ModuleMatrix.Select(row => row.Cast<bool>().ToArray()).ToArray();
    }

    /// <summary>Vector output, so the code stays sharp at any printer resolution.</summary>
    public static string Svg(bool[][] rows, string cssClass, string label, bool stretch = false)
    {
        var path = new StringBuilder();
        for (var y = 0; y < rows.Length; y++)
            for (var x = 0; x < rows[y].Length; x++)
            {
                if (!rows[y][x]) continue;
                var start = x;
                while (x + 1 < rows[y].Length && rows[y][x + 1]) x++;
                path.Append(CultureInfo.InvariantCulture, $"M{start} {y}h{x - start + 1}v1h-{x - start + 1}z");
            }
        return $"""<svg class="{cssClass}" role="img" aria-label="{label}" viewBox="0 0 {rows[0].Length} {rows.Length}" shape-rendering="crispEdges"{(stretch ? " preserveAspectRatio=\"none\"" : "")}><path d="{path}"/></svg>""";
    }
}
