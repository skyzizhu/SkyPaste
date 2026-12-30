namespace SkyPaste.Core.Services;

/// <summary>Filters a tightly packed premultiplied BGRA selection, never sampling outside it.</summary>
public static class AnnotationPixels
{
    public static void Apply(byte[] pixels, int width, int height, int size, bool blur)
    {
        if (width <= 0 || height <= 0 || pixels.Length != checked(width * height * 4))
            throw new ArgumentException("Invalid selection dimensions.");
        size = Math.Clamp(size, 2, 512);
        if (!blur)
        {
            Mosaic(pixels, width, height, size);
            return;
        }

        // Two separable box passes soften edges. Cost stays linear as the radius increases.
        var temp = new byte[pixels.Length];
        for (var i = 0; i < 2; i++)
        {
            Box(pixels, temp, height, width, width * 4, 4, size / 2);
            Box(temp, pixels, width, height, 4, width * 4, size / 2);
        }
    }

    private static void Box(byte[] input, byte[] output, int lines, int length, int stride, int step, int radius)
    {
        for (int line = 0; line < lines; line++)
        for (int channel = 0; channel < 4; channel++)
        {
            int start = line * stride + channel, sum = 0, left = 0, right = 0;
            for (int i = 0; i < length; i++)
            {
                while (right < length && right <= i + radius) sum += input[start + right++ * step];
                if (left < i - radius) sum -= input[start + left++ * step];
                int count = right - left;
                output[start + i * step] = (byte)((sum + count / 2) / count);
            }
        }
    }

    private static void Mosaic(byte[] pixels, int width, int height, int size)
    {
        for (int y = 0; y < height; y += size)
        for (int x = 0; x < width; x += size)
        {
            int bottom = Math.Min(y + size, height), end = Math.Min(x + size, width);
            int count = (bottom - y) * (end - x);
            for (int channel = 0; channel < 4; channel++)
            {
                int sum = 0;
                for (int row = y; row < bottom; row++)
                for (int col = x; col < end; col++)
                    sum += pixels[(row * width + col) * 4 + channel];
                byte average = (byte)((sum + count / 2) / count);
                for (int row = y; row < bottom; row++)
                for (int col = x; col < end; col++)
                    pixels[(row * width + col) * 4 + channel] = average;
            }
        }
    }
}
