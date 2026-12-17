using System;

namespace UABEAndroid
{
    // Desenha o modelo por software (sombreado liso), sem depender da placa gráfica.
    public static class MeshRenderer
    {
        public static PixelImage Render(MeshModel model, int size, float yaw, float pitch, float zoom)
        {
            byte[] pixels = new byte[size * size * 4];
            for (int i = 0; i < pixels.Length; i += 4)
            {
                pixels[i] = 24; pixels[i + 1] = 30; pixels[i + 2] = 48; pixels[i + 3] = 255;
            }

            float[] p = model.Positions;
            float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue;
            float maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;
            for (int i = 0; i < p.Length; i += 3)
            {
                minX = MathF.Min(minX, p[i]); maxX = MathF.Max(maxX, p[i]);
                minY = MathF.Min(minY, p[i + 1]); maxY = MathF.Max(maxY, p[i + 1]);
                minZ = MathF.Min(minZ, p[i + 2]); maxZ = MathF.Max(maxZ, p[i + 2]);
            }
            float cx = (minX + maxX) / 2, cy = (minY + maxY) / 2, cz = (minZ + maxZ) / 2;
            float radius = MathF.Sqrt((maxX - minX) * (maxX - minX) + (maxY - minY) * (maxY - minY) +
                                      (maxZ - minZ) * (maxZ - minZ)) / 2;
            if (!(radius > 1e-9f) || float.IsInfinity(radius))
                radius = 1;
            float scale = size * 0.46f * zoom / radius;

            float sy = MathF.Sin(yaw), cosy = MathF.Cos(yaw), sp = MathF.Sin(pitch), cosp = MathF.Cos(pitch);
            float[] t = new float[p.Length];
            for (int i = 0; i < p.Length; i += 3)
            {
                float x = p[i] - cx, y = p[i + 1] - cy, z = p[i + 2] - cz;
                float rx = x * cosy + z * sy, rz = -x * sy + z * cosy;
                float ry = y * cosp - rz * sp, depth = y * sp + rz * cosp;
                t[i] = size / 2f + rx * scale;
                t[i + 1] = size / 2f - ry * scale;
                t[i + 2] = depth;
            }

            float[] zBuffer = new float[size * size];
            Array.Fill(zBuffer, float.MinValue);

            foreach (int[] indices in model.SubMeshes)
            {
                for (int i = 0; i + 2 < indices.Length; i += 3)
                {
                    int a = indices[i] * 3, b = indices[i + 1] * 3, c = indices[i + 2] * 3;
                    float ax = t[a], ay = t[a + 1], bx = t[b], by = t[b + 1], x2 = t[c], y2 = t[c + 1];
                    float area = (bx - ax) * (y2 - ay) - (by - ay) * (x2 - ax);
                    if (!(MathF.Abs(area) > 1e-6f))
                        continue;

                    // luz frontal calculada pela normal da face
                    float ux = bx - ax, uy = -(by - ay), uz = (t[b + 2] - t[a + 2]) * scale;
                    float vx = x2 - ax, vy = -(y2 - ay), vz = (t[c + 2] - t[a + 2]) * scale;
                    float nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx;
                    float length = MathF.Sqrt(nx * nx + ny * ny + nz * nz);
                    float light = length > 0 ? MathF.Abs(nx * 0.3f + ny * 0.4f + nz * 0.866f) / length : 0;
                    float shade = MathF.Min(1, 0.25f + 0.75f * light);

                    int left = Math.Max(0, (int)MathF.Floor(MathF.Min(ax, MathF.Min(bx, x2))));
                    int right = Math.Min(size - 1, (int)MathF.Ceiling(MathF.Max(ax, MathF.Max(bx, x2))));
                    int top = Math.Max(0, (int)MathF.Floor(MathF.Min(ay, MathF.Min(by, y2))));
                    int bottom = Math.Min(size - 1, (int)MathF.Ceiling(MathF.Max(ay, MathF.Max(by, y2))));

                    for (int py = top; py <= bottom; py++)
                    {
                        for (int px = left; px <= right; px++)
                        {
                            float qx = px + 0.5f, qy = py + 0.5f;
                            float w0 = ((bx - qx) * (y2 - qy) - (by - qy) * (x2 - qx)) / area;
                            float w1 = ((x2 - qx) * (ay - qy) - (y2 - qy) * (ax - qx)) / area;
                            float w2 = 1 - w0 - w1;
                            if (w0 < 0 || w1 < 0 || w2 < 0)
                                continue;

                            float depth = w0 * t[a + 2] + w1 * t[b + 2] + w2 * t[c + 2];
                            int at = py * size + px;
                            if (depth <= zBuffer[at])
                                continue;
                            zBuffer[at] = depth;
                            pixels[at * 4] = (byte)(150 * shade);
                            pixels[at * 4 + 1] = (byte)(175 * shade);
                            pixels[at * 4 + 2] = (byte)(255 * shade);
                        }
                    }
                }
            }
            return new PixelImage(size, size, pixels);
        }
    }
}
