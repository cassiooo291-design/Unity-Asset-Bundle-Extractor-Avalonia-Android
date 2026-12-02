using System;

namespace UABEAndroid
{
    // Codificador ETC1 (válido também como ETC2 RGB) e ETC2 RGBA8 com alfa EAC.
    public static class EtcEncoder
    {
        private static readonly int[][] ColorModifiers =
        {
            new[] { 2, 8 }, new[] { 5, 17 }, new[] { 9, 29 }, new[] { 13, 42 },
            new[] { 18, 60 }, new[] { 24, 80 }, new[] { 33, 106 }, new[] { 47, 183 }
        };

        private static readonly int[][] AlphaModifiers =
        {
            new[] { -3, -6, -9, -15, 2, 5, 8, 14 }, new[] { -3, -7, -10, -13, 2, 6, 9, 12 },
            new[] { -2, -5, -8, -13, 1, 4, 7, 12 }, new[] { -2, -4, -6, -13, 1, 3, 5, 12 },
            new[] { -3, -6, -8, -12, 2, 5, 7, 11 }, new[] { -3, -7, -9, -11, 2, 6, 8, 10 },
            new[] { -4, -7, -8, -11, 3, 6, 7, 10 }, new[] { -3, -5, -8, -11, 2, 4, 7, 10 },
            new[] { -2, -6, -8, -10, 1, 5, 7, 9 }, new[] { -2, -5, -8, -10, 1, 4, 7, 9 },
            new[] { -2, -4, -8, -10, 1, 3, 7, 9 }, new[] { -2, -5, -7, -10, 1, 4, 6, 9 },
            new[] { -3, -4, -7, -10, 2, 3, 6, 9 }, new[] { -1, -2, -3, -10, 0, 1, 2, 9 },
            new[] { -4, -6, -8, -9, 3, 5, 7, 8 }, new[] { -3, -5, -7, -9, 2, 4, 6, 8 }
        };

        public static byte[] Encode(PixelImage image, bool alpha)
        {
            int blocksX = (image.Width + 3) / 4, blocksY = (image.Height + 3) / 4;
            int blockBytes = alpha ? 16 : 8;
            byte[] output = new byte[blocksX * blocksY * blockBytes];
            // pixéis do bloco por colunas, como o formato exige
            byte[] block = new byte[64];

            for (int by = 0; by < blocksY; by++)
            {
                for (int bx = 0; bx < blocksX; bx++)
                {
                    for (int x = 0; x < 4; x++)
                    {
                        for (int y = 0; y < 4; y++)
                        {
                            int px = Math.Min(bx * 4 + x, image.Width - 1);
                            int py = Math.Min(by * 4 + y, image.Height - 1);
                            Buffer.BlockCopy(image.Rgba, (py * image.Width + px) * 4, block, (x * 4 + y) * 4, 4);
                        }
                    }

                    int offset = (by * blocksX + bx) * blockBytes;
                    if (alpha)
                    {
                        WriteBigEndian(output, offset, EncodeAlpha(block));
                        offset += 8;
                    }
                    WriteBigEndian(output, offset, EncodeColor(block));
                }
            }
            return output;
        }

        private static void WriteBigEndian(byte[] output, int offset, ulong value)
        {
            for (int i = 0; i < 8; i++)
                output[offset + i] = (byte)(value >> (56 - i * 8));
        }

        private static int Clamp(int value) => value < 0 ? 0 : value > 255 ? 255 : value;

        private static ulong EncodeColor(byte[] block)
        {
            ulong best = 0;
            long bestError = long.MaxValue;
            int[] average = new int[6];
            int[] quantized = new int[6];
            int[] expanded = new int[6];

            for (int flip = 0; flip < 2; flip++)
            {
                Array.Clear(average, 0, 6);
                for (int i = 0; i < 16; i++)
                {
                    int half = Half(i, flip);
                    for (int c = 0; c < 3; c++)
                        average[half * 3 + c] += block[i * 4 + c];
                }
                for (int i = 0; i < 6; i++)
                    average[i] = (average[i] + 4) / 8;

                // modo diferencial (5 bits) quando as duas metades são parecidas; senão individual (4 bits)
                bool differential = true;
                for (int c = 0; c < 3; c++)
                {
                    int a = (average[c] * 31 + 127) / 255, b = (average[3 + c] * 31 + 127) / 255;
                    if (b - a < -4 || b - a > 3)
                        differential = false;
                }
                for (int i = 0; i < 6; i++)
                {
                    int q = differential ? (average[i] * 31 + 127) / 255 : (average[i] * 15 + 127) / 255;
                    quantized[i] = q;
                    expanded[i] = differential ? (q << 3) | (q >> 2) : q * 17;
                }

                long error = 0;
                uint indices = 0;
                int[] tables = new int[2];
                for (int half = 0; half < 2; half++)
                {
                    long halfBest = long.MaxValue;
                    uint halfIndices = 0;
                    for (int table = 0; table < 8; table++)
                    {
                        long tableError = 0;
                        uint tableIndices = 0;
                        for (int i = 0; i < 16; i++)
                        {
                            if (Half(i, flip) != half)
                                continue;

                            long pixelBest = long.MaxValue;
                            int chosen = 0;
                            for (int m = 0; m < 4; m++)
                            {
                                // índice: bit alto = sinal, bit baixo = amplitude
                                int modifier = ColorModifiers[table][m & 1] * ((m & 2) != 0 ? -1 : 1);
                                long d = 0;
                                for (int c = 0; c < 3; c++)
                                {
                                    int diff = Clamp(expanded[half * 3 + c] + modifier) - block[i * 4 + c];
                                    d += diff * diff;
                                }
                                if (d < pixelBest)
                                {
                                    pixelBest = d;
                                    chosen = m;
                                }
                            }
                            tableError += pixelBest;
                            tableIndices |= (uint)(chosen >> 1) << (16 + i);
                            tableIndices |= (uint)(chosen & 1) << i;
                        }
                        if (tableError < halfBest)
                        {
                            halfBest = tableError;
                            halfIndices = tableIndices;
                            tables[half] = table;
                        }
                    }
                    error += halfBest;
                    indices |= halfIndices;
                }

                if (error >= bestError)
                    continue;

                bestError = error;
                ulong value = 0;
                for (int c = 0; c < 3; c++)
                {
                    int shift = 56 - c * 8;
                    int packed = differential
                        ? (quantized[c] << 3) | ((quantized[3 + c] - quantized[c]) & 7)
                        : (quantized[c] << 4) | quantized[3 + c];
                    value |= (ulong)packed << shift;
                }
                int control = (tables[0] << 5) | (tables[1] << 2) | (differential ? 2 : 0) | flip;
                value |= (ulong)control << 32;
                best = value | indices;
            }
            return best;
        }

        // flip 0: metades esquerda/direita; flip 1: cima/baixo
        private static int Half(int index, int flip)
        {
            int x = index / 4, y = index % 4;
            return (flip == 0 ? x : y) >= 2 ? 1 : 0;
        }

        private static ulong EncodeAlpha(byte[] block)
        {
            int min = 255, max = 0;
            for (int i = 0; i < 16; i++)
            {
                min = Math.Min(min, block[i * 4 + 3]);
                max = Math.Max(max, block[i * 4 + 3]);
            }

            ulong best = 0;
            long bestError = long.MaxValue;
            for (int table = 0; table < 16; table++)
            {
                int low = AlphaModifiers[table][3], high = AlphaModifiers[table][7];
                int ideal = Math.Max(1, Math.Min(15, (int)Math.Round((max - min) / (double)(high - low))));
                for (int multiplier = Math.Max(1, ideal - 1); multiplier <= Math.Min(15, ideal + 1); multiplier++)
                {
                    int center = Clamp((int)Math.Round((min + max) / 2.0 - (low + high) * multiplier / 2.0));
                    long error = 0;
                    ulong indices = 0;
                    for (int i = 0; i < 16; i++)
                    {
                        int pixelBest = int.MaxValue, chosen = 0;
                        for (int m = 0; m < 8; m++)
                        {
                            int diff = Math.Abs(Clamp(center + AlphaModifiers[table][m] * multiplier) - block[i * 4 + 3]);
                            if (diff < pixelBest)
                            {
                                pixelBest = diff;
                                chosen = m;
                            }
                        }
                        error += (long)pixelBest * pixelBest;
                        indices |= (ulong)chosen << (45 - i * 3);
                    }
                    if (error < bestError)
                    {
                        bestError = error;
                        best = ((ulong)center << 56) | ((ulong)multiplier << 52) | ((ulong)table << 48) | indices;
                    }
                }
            }
            return best;
        }
    }
}
