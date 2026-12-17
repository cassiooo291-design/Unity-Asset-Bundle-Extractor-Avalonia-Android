using System;
using System.IO;
using StbImageSharp;
using StbImageWriteSharp;

namespace UABEAndroid
{
    // imagem em RGBA, com a primeira linha no topo
    public class PixelImage
    {
        public int Width { get; }
        public int Height { get; }
        public byte[] Rgba { get; }

        public PixelImage(int width, int height, byte[] rgba)
        {
            if (rgba.Length < (long)width * height * 4)
                throw new ArgumentException("Dados de imagem incompletos.");
            Width = width;
            Height = height;
            Rgba = rgba;
        }

        // lê PNG, JPG, BMP ou TGA
        public static PixelImage Load(string path)
        {
            using FileStream stream = File.OpenRead(path);
            ImageInfo? info = ImageInfo.FromStream(stream);
            if (info != null && (long)info.Value.Width * info.Value.Height > 8192L * 8192L)
                throw new InvalidOperationException("A imagem é demasiado grande.");
            stream.Position = 0;
            ImageResult image = ImageResult.FromStream(stream, StbImageSharp.ColorComponents.RedGreenBlueAlpha);
            return new PixelImage(image.Width, image.Height, image.Data);
        }

        public void SavePng(string path)
        {
            using FileStream stream = File.Create(path);
            new ImageWriter().WritePng(Rgba, Width, Height, StbImageWriteSharp.ColorComponents.RedGreenBlueAlpha, stream);
        }

        public PixelImage FlipVertically()
        {
            byte[] result = new byte[Width * Height * 4];
            for (int y = 0; y < Height; y++)
                Buffer.BlockCopy(Rgba, y * Width * 4, result, (Height - 1 - y) * Width * 4, Width * 4);
            return new PixelImage(Width, Height, result);
        }

        public bool HasTransparency()
        {
            for (int i = 3; i < Width * Height * 4; i += 4)
                if (Rgba[i] < 250)
                    return true;
            return false;
        }

        // Redimensiona: média da área ao reduzir, interpolação bilinear ao ampliar.
        public PixelImage Resize(int width, int height)
        {
            if (width == Width && height == Height)
                return this;

            byte[] result = new byte[width * height * 4];
            double scaleX = (double)Width / width, scaleY = (double)Height / height;
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int samplesX = Math.Max(1, (int)Math.Ceiling(scaleX)), samplesY = Math.Max(1, (int)Math.Ceiling(scaleY));
                    double r = 0, g = 0, b = 0, a = 0, plainR = 0, plainG = 0, plainB = 0;
                    for (int j = 0; j < samplesY; j++)
                    {
                        for (int i = 0; i < samplesX; i++)
                        {
                            double u = (x + (i + 0.5) / samplesX) * scaleX - 0.5;
                            double v = (y + (j + 0.5) / samplesY) * scaleY - 0.5;
                            u = Math.Clamp(u, 0, Width - 1);
                            v = Math.Clamp(v, 0, Height - 1);
                            int x0 = (int)u, y0 = (int)v;
                            int x1 = Math.Min(x0 + 1, Width - 1), y1 = Math.Min(y0 + 1, Height - 1);
                            double fx = u - x0, fy = v - y0;
                            Add(x0, y0, (1 - fx) * (1 - fy));
                            Add(x1, y0, fx * (1 - fy));
                            Add(x0, y1, (1 - fx) * fy);
                            Add(x1, y1, fx * fy);
                        }
                    }

                    void Add(int sx, int sy, double weight)
                    {
                        int s = (sy * Width + sx) * 4;
                        double alpha = Rgba[s + 3] * weight;
                        // a cor pesa pela opacidade, para não escurecer os contornos
                        r += Rgba[s] * alpha;
                        g += Rgba[s + 1] * alpha;
                        b += Rgba[s + 2] * alpha;
                        a += alpha;
                        plainR += Rgba[s] * weight;
                        plainG += Rgba[s + 1] * weight;
                        plainB += Rgba[s + 2] * weight;
                    }

                    int count = samplesX * samplesY;
                    int o = (y * width + x) * 4;
                    result[o] = (byte)Math.Round(a > 0 ? r / a : plainR / count);
                    result[o + 1] = (byte)Math.Round(a > 0 ? g / a : plainG / count);
                    result[o + 2] = (byte)Math.Round(a > 0 ? b / a : plainB / count);
                    result[o + 3] = (byte)Math.Round(a / count);
                }
            }
            return new PixelImage(width, height, result);
        }

        // metade do tamanho, para os mipmaps
        public PixelImage Half()
        {
            int w = Math.Max(1, Width / 2), h = Math.Max(1, Height / 2);
            byte[] result = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int x0 = Math.Min(x * 2, Width - 1), x1 = Math.Min(x * 2 + 1, Width - 1);
                    int y0 = Math.Min(y * 2, Height - 1), y1 = Math.Min(y * 2 + 1, Height - 1);
                    for (int c = 0; c < 4; c++)
                    {
                        result[(y * w + x) * 4 + c] = (byte)((Rgba[(y0 * Width + x0) * 4 + c] + Rgba[(y0 * Width + x1) * 4 + c] +
                                                             Rgba[(y1 * Width + x0) * 4 + c] + Rgba[(y1 * Width + x1) * 4 + c] + 2) / 4);
                    }
                }
            }
            return new PixelImage(w, h, result);
        }
    }
}
