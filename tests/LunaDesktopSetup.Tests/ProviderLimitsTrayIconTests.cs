using System.Drawing;

namespace LunaDesktopSetup.Tests;

public sealed class ProviderLimitsTrayIconTests
{
    [Fact]
    public void Ring_ShrinksProportionallyToRemainingQuotaAndKeepsUnknownDistinct()
    {
        var counts = new List<int>();
        foreach (var percent in new[] { 100m, 75m, 50m, 25m, 0m })
        {
            using var bitmap = ProviderLimitsTrayIcon.Render(percent);
            counts.Add(Count(bitmap, color => color.A > 100 && color.G > 200 && color.R < 180));
            using var icon = ProviderLimitsTrayIcon.Create(percent);
            Assert.NotEqual(nint.Zero, icon.Handle);
        }

        Assert.True(counts[0] > counts[1] && counts[1] > counts[2] && counts[2] > counts[3] && counts[3] > counts[4]);
        Assert.Equal(0, counts[4]);
        Assert.InRange(counts[1] / (double)counts[0], 0.70, 0.82);
        Assert.InRange(counts[2] / (double)counts[0], 0.45, 0.57);
        Assert.InRange(counts[3] / (double)counts[0], 0.20, 0.32);
        using var empty = ProviderLimitsTrayIcon.Render(0);
        using var unknown = ProviderLimitsTrayIcon.Render(null);
        Assert.True(Count(empty, color => color.A > 0) > 0);
        Assert.True(Count(unknown, color => color.A > 0) > Count(empty, color => color.A > 0));
        Assert.Equal(0, empty.GetPixel(0, 0).A);

        static int Count(Bitmap bitmap, Func<Color, bool> matches)
        {
            var count = 0;
            for (var y = 0; y < bitmap.Height; y++)
            {
                for (var x = 0; x < bitmap.Width; x++)
                {
                    if (matches(bitmap.GetPixel(x, y)))
                    {
                        count++;
                    }
                }
            }

            return count;
        }
    }
}
