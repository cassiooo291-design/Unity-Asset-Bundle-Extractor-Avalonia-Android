using System;
using System.IO;
using AssetsTools.NET.Texture;
using BCnEncoder.Encoder;
using BCnEncoder.Shared;

namespace UABEAndroid
{
    // Converte pixéis RGBA para os formatos de textura do Unity.
    // As linhas têm de vir já na ordem do Unity (de baixo para cima).
    public static class TextureEncoder
    {
        public static bool CanEncode(TextureFormat format)
        {
            switch (format)
            {
                case TextureFormat.Alpha8:
                case TextureFormat.R8:
                case TextureFormat.RGB565:
                case TextureFormat.RGBA4444:
                case TextureFormat.ARGB4444:
                case TextureFormat.RGB24:
                case TextureFormat.RGBA32:
                case TextureFormat.ARGB32:
                case TextureFormat.BGRA32:
                case TextureFormat.DXT1:
                case TextureFormat.DXT5:
                case TextureFormat.BC4:
                case TextureFormat.BC5:
                case TextureFormat.BC7:
                case TextureFormat.ETC_RGB4:
                case TextureFormat.ETC2_RGB4:
                case TextureFormat.ETC2_RGBA8:
                    return true;
                default:
                    return AstcEncoder.BlockSize(format) > 0;
            }
        }

        // tamanho aproximado dos dados convertidos, sem mipmaps
        public static long EstimateSize(TextureFormat format, int width, int height)
        {
            int block = AstcEncoder.BlockSize(format);
            if (block > 0)
                return (long)((width + block - 1) / block) * ((height + block - 1) / block) * 16;

            long blocks = (long)((width + 3) / 4) * ((height + 3) / 4);
            long pixels = (long)width * height;
            return format switch
            {
                TextureFormat.DXT1 or TextureFormat.BC4 or TextureFormat.ETC_RGB4 or TextureFormat.ETC2_RGB4 => blocks * 8,
                TextureFormat.DXT5 or TextureFormat.BC5 or TextureFormat.BC7 or TextureFormat.ETC2_RGBA8 => blocks * 16,
                TextureFormat.Alpha8 or TextureFormat.R8 => pixels,
                TextureFormat.RGB565 or TextureFormat.RGBA4444 or TextureFormat.ARGB4444 => pixels * 2,
                TextureFormat.RGB24 => pixels * 3,
                _ => pixels * 4
            };
        }

        // formatos comprimidos em blocos de 4x4, que pedem tamanhos múltiplos de 4
        public static bool UsesBlocksOf4(TextureFormat format) =>
            format is TextureFormat.DXT1 or TextureFormat.DXT5 or TextureFormat.BC4 or TextureFormat.BC5 or TextureFormat.BC7 or
                      TextureFormat.ETC_RGB4 or TextureFormat.ETC2_RGB4 or TextureFormat.ETC2_RGBA8;

        public static byte[] Encode(PixelImage image, TextureFormat format, int mipCount)
        {
            if (!CanEncode(format))
                throw new NotSupportedException($"Ainda não é possível converter para {format}. Escolhe RGBA32.");

            using MemoryStream output = new MemoryStream();
            PixelImage level = image;
            for (int i = 0; i < mipCount; i++)
            {
                output.Write(EncodeLevel(level, format));
                if (i < mipCount - 1)
                    level = level.Half();
            }
            return output.ToArray();
        }

        private static byte[] EncodeLevel(PixelImage image, TextureFormat format)
        {
            switch (format)
            {
                case TextureFormat.DXT1:
                    return EncodeBc(image, CompressionFormat.Bc1);
                case TextureFormat.DXT5:
                    return EncodeBc(image, CompressionFormat.Bc3);
                case TextureFormat.BC4:
                    return EncodeBc(image, CompressionFormat.Bc4);
                case TextureFormat.BC5:
                    return EncodeBc(image, CompressionFormat.Bc5);
                case TextureFormat.BC7:
                    return EncodeBc(image, CompressionFormat.Bc7);
                case TextureFormat.ETC_RGB4:
                case TextureFormat.ETC2_RGB4:
                    return EtcEncoder.Encode(image, false);
                case TextureFormat.ETC2_RGBA8:
                    return EtcEncoder.Encode(image, true);
            }

            int block = AstcEncoder.BlockSize(format);
            return block > 0 ? AstcEncoder.Encode(image, block) : EncodeRaw(image, format);
        }

        private static byte[] EncodeBc(PixelImage image, CompressionFormat format)
        {
            BcEncoder encoder = new BcEncoder();
            encoder.OutputOptions.Format = format;
            encoder.OutputOptions.GenerateMipMaps = false;
            encoder.OutputOptions.Quality = CompressionQuality.Fast;
            return encoder.EncodeToRawBytes(image.Rgba, image.Width, image.Height, BCnEncoder.Encoder.PixelFormat.Rgba32)[0];
        }

        private static byte[] EncodeRaw(PixelImage image, TextureFormat format)
        {
            int size = format switch
            {
                TextureFormat.Alpha8 or TextureFormat.R8 => 1,
                TextureFormat.RGB565 or TextureFormat.RGBA4444 or TextureFormat.ARGB4444 => 2,
                TextureFormat.RGB24 => 3,
                _ => 4
            };
            int count = image.Width * image.Height;
            byte[] result = new byte[count * size];
            byte[] source = image.Rgba;
            for (int i = 0; i < count; i++)
            {
                byte r = source[i * 4], g = source[i * 4 + 1], b = source[i * 4 + 2], a = source[i * 4 + 3];
                int o = i * size;
                switch (format)
                {
                    case TextureFormat.Alpha8:
                        result[o] = a;
                        break;
                    case TextureFormat.R8:
                        result[o] = r;
                        break;
                    case TextureFormat.RGB565:
                    {
                        int v = ((r * 31 + 127) / 255 << 11) | ((g * 63 + 127) / 255 << 5) | (b * 31 + 127) / 255;
                        result[o] = (byte)v;
                        result[o + 1] = (byte)(v >> 8);
                        break;
                    }
                    case TextureFormat.RGBA4444:
                    case TextureFormat.ARGB4444:
                    {
                        int nr = (r + 8) / 17, ng = (g + 8) / 17, nb = (b + 8) / 17, na = (a + 8) / 17;
                        int v = format == TextureFormat.RGBA4444
                            ? (nr << 12) | (ng << 8) | (nb << 4) | na
                            : (na << 12) | (nr << 8) | (ng << 4) | nb;
                        result[o] = (byte)v;
                        result[o + 1] = (byte)(v >> 8);
                        break;
                    }
                    case TextureFormat.RGB24:
                        result[o] = r; result[o + 1] = g; result[o + 2] = b;
                        break;
                    case TextureFormat.RGBA32:
                        result[o] = r; result[o + 1] = g; result[o + 2] = b; result[o + 3] = a;
                        break;
                    case TextureFormat.ARGB32:
                        result[o] = a; result[o + 1] = r; result[o + 2] = g; result[o + 3] = b;
                        break;
                    case TextureFormat.BGRA32:
                        result[o] = b; result[o + 1] = g; result[o + 2] = r; result[o + 3] = a;
                        break;
                }
            }
            return result;
        }
    }
}
