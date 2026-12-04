using musicApp.Visualizer;
using Xunit;

namespace musicApp.Tests;

public class PaletteExtractorTests
{
    private static byte[] Image(int size, Func<int, int, (byte R, byte G, byte B)> pixel)
    {
        var bgra = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            var (r, g, b) = pixel(x, y);
            int i = (y * size + x) * 4;
            (bgra[i], bgra[i + 1], bgra[i + 2], bgra[i + 3]) = (b, g, r, 255);
        }
        return bgra;
    }

    [Fact]
    public void TwoColorCoverGivesBothColorsAtFullBrightness()
    {
        // Dark red left, blue right: dark colors still come back bright enough to glow.
        var bgra = Image(64, (x, _) => x < 40 ? ((byte)120, (byte)10, (byte)10) : ((byte)20, (byte)40, (byte)200));
        var stops = PaletteExtractor.Extract(bgra, 64, 64, 64 * 4);

        Assert.NotNull(stops);
        Assert.Contains(stops!, c => c.X > 0.9f && c.Z < 0.2f);
        Assert.Contains(stops!, c => c.Z > 0.9f && c.X < 0.2f);
        Assert.All(stops!, c => Assert.Equal(1f, MathF.Max(c.X, MathF.Max(c.Y, c.Z)), 3));
        Assert.True(stops![0].X > 0.9f); // red covers more of the image, so it leads
    }

    [Fact]
    public void BlackAndWhiteCoverHasNoPalette()
    {
        var bgra = Image(64, (x, y) => (x + y) % 2 == 0 ? ((byte)240, (byte)240, (byte)240) : ((byte)15, (byte)15, (byte)15));
        Assert.Null(PaletteExtractor.Extract(bgra, 64, 64, 64 * 4));
    }
}
