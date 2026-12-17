using System;
using AssetsTools.NET.Texture;

namespace UABEAndroid
{
    // Codificador ASTC simples: uma partição, cores RGBA diretas de 8 bits
    // e uma grelha de 4x4 pesos de 2 bits. Qualidade básica, melhor em blocos 4x4.
    public static class AstcEncoder
    {
        private static readonly int[] Weights = { 0, 21, 43, 64 };

        public static int BlockSize(TextureFormat format)
        {
            switch (format)
            {
                case TextureFormat.ASTC_RGB_4x4: case TextureFormat.ASTC_RGBA_4x4: return 4;
                case TextureFormat.ASTC_RGB_5x5: case TextureFormat.ASTC_RGBA_5x5: return 5;
                case TextureFormat.ASTC_RGB_6x6: case TextureFormat.ASTC_RGBA_6x6: return 6;
                case TextureFormat.ASTC_RGB_8x8: case TextureFormat.ASTC_RGBA_8x8: return 8;
                case TextureFormat.ASTC_RGB_10x10: case TextureFormat.ASTC_RGBA_10x10: return 10;
                case TextureFormat.ASTC_RGB_12x12: case TextureFormat.ASTC_RGBA_12x12: return 12;
                default: return 0;
            }
        }

        public static byte[] Encode(PixelImage image, int size)
        {
            int blocksX = (image.Width + size - 1) / size, blocksY = (image.Height + size - 1) / size;
            byte[] output = new byte[blocksX * blocksY * 16];
            int count = size * size;
            byte[] pixels = new byte[count * 4];
            double[] ideal = new double[count];

            for (int by = 0; by < blocksY; by++)
            {
                for (int bx = 0; bx < blocksX; bx++)
                {
                    for (int y = 0; y < size; y++)
                    {
                        for (int x = 0; x < size; x++)
                        {
                            int px = Math.Min(bx * size + x, image.Width - 1);
                            int py = Math.Min(by * size + y, image.Height - 1);
                            Buffer.BlockCopy(image.Rgba, (py * image.Width + px) * 4, pixels, (y * size + x) * 4, 4);
                        }
                    }
                    EncodeBlock(pixels, ideal, size, output, (by * blocksX + bx) * 16);
                }
            }
            return output;
        }

        private static void EncodeBlock(byte[] pixels, double[] ideal, int size, byte[] output, int offset)
        {
            int count = size * size;
            double[] mean = new double[4];
            for (int i = 0; i < count; i++)
                for (int c = 0; c < 4; c++)
                    mean[c] += pixels[i * 4 + c] / (double)count;

            // eixo principal das cores, por iteração de potência
            double[] axis = { 1, 1, 1, 1 };
            double[] next = new double[4];
            for (int pass = 0; pass < 6; pass++)
            {
                Array.Clear(next, 0, 4);
                for (int i = 0; i < count; i++)
                {
                    double dot = 0;
                    for (int c = 0; c < 4; c++)
                        dot += (pixels[i * 4 + c] - mean[c]) * axis[c];
                    for (int c = 0; c < 4; c++)
                        next[c] += (pixels[i * 4 + c] - mean[c]) * dot;
                }
                double length = Math.Sqrt(next[0] * next[0] + next[1] * next[1] + next[2] * next[2] + next[3] * next[3]);
                if (length < 1e-6)
                    break;
                for (int c = 0; c < 4; c++)
                    axis[c] = next[c] / length;
            }
            double norm = Math.Sqrt(axis[0] * axis[0] + axis[1] * axis[1] + axis[2] * axis[2] + axis[3] * axis[3]);
            for (int c = 0; c < 4; c++)
                axis[c] /= norm;

            double min = double.MaxValue, max = double.MinValue;
            for (int i = 0; i < count; i++)
            {
                double dot = 0;
                for (int c = 0; c < 4; c++)
                    dot += (pixels[i * 4 + c] - mean[c]) * axis[c];
                ideal[i] = dot;
                min = Math.Min(min, dot);
                max = Math.Max(max, dot);
            }

            int[] low = new int[4], high = new int[4];
            for (int c = 0; c < 4; c++)
            {
                low[c] = Math.Max(0, Math.Min(255, (int)Math.Round(mean[c] + axis[c] * min)));
                high[c] = Math.Max(0, Math.Min(255, (int)Math.Round(mean[c] + axis[c] * max)));
            }
            for (int i = 0; i < count; i++)
                ideal[i] = max - min < 1e-6 ? 0 : (ideal[i] - min) / (max - min);

            // se a segunda cor fosse mais escura, o descodificador aplicaria "blue contraction"
            if (high[0] + high[1] + high[2] < low[0] + low[1] + low[2])
            {
                (low, high) = (high, low);
                for (int i = 0; i < count; i++)
                    ideal[i] = 1 - ideal[i];
            }

            // reduz os pesos dos texéis à grelha 4x4 (mesma interpolação do descodificador)
            double[] sum = new double[16], total = new double[16];
            int scale = (1024 + size / 2) / (size - 1);
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    int gs = (scale * x * 3 + 32) >> 6, gt = (scale * y * 3 + 32) >> 6;
                    int js = gs >> 4, jt = gt >> 4, fs = gs & 15, ft = gt & 15;
                    int w11 = (fs * ft + 8) >> 4;
                    Add(js, jt, 16 - fs - ft + w11);
                    Add(js + 1, jt, fs - w11);
                    Add(js, jt + 1, ft - w11);
                    Add(js + 1, jt + 1, w11);

                    void Add(int gx, int gy, int weight)
                    {
                        if (weight <= 0 || gx > 3 || gy > 3)
                            return;
                        sum[gy * 4 + gx] += weight * ideal[y * size + x];
                        total[gy * 4 + gx] += weight;
                    }
                }
            }

            // modo de bloco 0x042 (grelha 4x4, pesos 0..3), 1 partição, CEM 12
            SetBits(output, offset, 0, 11, 0x042);
            SetBits(output, offset, 11, 2, 0);
            SetBits(output, offset, 13, 4, 12);
            for (int c = 0; c < 4; c++)
            {
                SetBits(output, offset, 17 + c * 16, 8, low[c]);
                SetBits(output, offset, 25 + c * 16, 8, high[c]);
            }

            for (int i = 0; i < 16; i++)
            {
                double wanted = total[i] > 0 ? sum[i] / total[i] * 64 : 0;
                int chosen = 0;
                for (int w = 1; w < 4; w++)
                    if (Math.Abs(Weights[w] - wanted) < Math.Abs(Weights[chosen] - wanted))
                        chosen = w;
                // os pesos são gravados a partir do fim do bloco, com os bits invertidos
                SetBits(output, offset, 127 - i * 2, 1, chosen & 1);
                SetBits(output, offset, 126 - i * 2, 1, chosen >> 1);
            }
        }

        private static void SetBits(byte[] output, int offset, int start, int count, int value)
        {
            for (int i = 0; i < count; i++)
            {
                if (((value >> i) & 1) != 0)
                    output[offset + (start + i) / 8] |= (byte)(1 << ((start + i) % 8));
            }
        }
    }
}
