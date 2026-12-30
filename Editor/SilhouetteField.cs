using System;
using System.Collections.Generic;

namespace UShape
{
    /// <summary>Row-major pixels, bottom row first. Rgba is sRGB with straight alpha.</summary>
    internal sealed class ShapeImage
    {
        public int Width;
        public int Height;
        public byte[] Rgba;
        /// <summary>Silhouette coverage from 0 to 1.</summary>
        public float[] Coverage;
    }

    /// <summary>Traces the 50% coverage outline between pixels and measures exact distances to it.</summary>
    internal static class SilhouetteField
    {
        private struct Segment
        {
            public float Ax, Ay, Bx, By;
        }

        /// <summary>
        /// Signed distances in field pixels, negative inside. The image spans contentWidth x contentHeight
        /// field pixels and is surrounded by padding. Returns null when the image has no silhouette.
        /// </summary>
        public static float[] Build(ShapeImage image, int contentWidth, int contentHeight, int padding)
        {
            float scaleX = contentWidth / (float)image.Width;
            float scaleY = contentHeight / (float)image.Height;
            var segments = Trace(image, scaleX, scaleY, padding);
            if (segments.Count == 0) return null;

            int width = contentWidth + 2 * padding;
            int height = contentHeight + 2 * padding;
            var nearest = new int[width * height];
            var distances = new float[nearest.Length];
            for (int i = 0; i < nearest.Length; i++)
            {
                nearest[i] = -1;
                distances[i] = float.MaxValue;
            }

            var lines = segments.ToArray();
            Seed(lines, nearest, distances, width, height);
            // Neighbors usually share their nearest segment. Two rounds settle the remaining ones.
            for (int round = 0; round < 2; round++) Propagate(lines, nearest, distances, width, height);

            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int i = y * width + x;
                float distance = (float)Math.Sqrt(distances[i]);
                bool inside = Sample(image, (x + .5f - padding) / scaleX - .5f, (y + .5f - padding) / scaleY - .5f) >= .5f;
                distances[i] = inside ? -distance : distance;
            }
            return distances;
        }

        private static float At(ShapeImage image, int x, int y) =>
            x < 0 || y < 0 || x >= image.Width || y >= image.Height ? 0 : image.Coverage[y * image.Width + x];

        private static float Sample(ShapeImage image, float x, float y)
        {
            if (x <= -1 || y <= -1 || x >= image.Width || y >= image.Height) return 0;
            int left = (int)Math.Floor(x);
            int bottom = (int)Math.Floor(y);
            float u = x - left;
            float v = y - bottom;
            float low = At(image, left, bottom) * (1 - u) + At(image, left + 1, bottom) * u;
            float high = At(image, left, bottom + 1) * (1 - u) + At(image, left + 1, bottom + 1) * u;
            return low * (1 - v) + high * v;
        }

        // Marching squares over pixel centers, including a transparent border around the image.
        private static List<Segment> Trace(ShapeImage image, float scaleX, float scaleY, int padding)
        {
            var segments = new List<Segment>();
            for (int y = -1; y < image.Height; y++)
            for (int x = -1; x < image.Width; x++)
            {
                float a = At(image, x, y), b = At(image, x + 1, y);
                float c = At(image, x + 1, y + 1), d = At(image, x, y + 1);
                int corners = (a >= .5f ? 1 : 0) | (b >= .5f ? 2 : 0) | (c >= .5f ? 4 : 0) | (d >= .5f ? 8 : 0);
                if (corners == 0 || corners == 15) continue;

                float bottom = x + Crossing(a, b), top = x + Crossing(d, c);
                float left = y + Crossing(a, d), right = y + Crossing(b, c);
                switch (corners)
                {
                    case 1: case 14: Add(x, left, bottom, y); break;
                    case 2: case 13: Add(bottom, y, x + 1, right); break;
                    case 3: case 12: Add(x, left, x + 1, right); break;
                    case 4: case 11: Add(x + 1, right, top, y + 1); break;
                    case 6: case 9: Add(bottom, y, top, y + 1); break;
                    case 7: case 8: Add(x, left, top, y + 1); break;
                    default:
                        // Two diagonal corners are solid. The center decides whether they connect.
                        bool connected = a + b + c + d >= 2;
                        if (connected == (corners == 5))
                        {
                            Add(x, left, top, y + 1);
                            Add(bottom, y, x + 1, right);
                        }
                        else
                        {
                            Add(x, left, bottom, y);
                            Add(x + 1, right, top, y + 1);
                        }
                        break;
                }
            }
            return segments;

            void Add(float ax, float ay, float bx, float by) => segments.Add(new Segment
            {
                Ax = (ax + .5f) * scaleX + padding, Ay = (ay + .5f) * scaleY + padding,
                Bx = (bx + .5f) * scaleX + padding, By = (by + .5f) * scaleY + padding
            });
        }

        private static float Crossing(float from, float to) => from == to ? .5f : (.5f - from) / (to - from);

        private static float DistanceSquared(in Segment line, float x, float y)
        {
            float dx = line.Bx - line.Ax, dy = line.By - line.Ay;
            float px = x - line.Ax, py = y - line.Ay;
            float length = dx * dx + dy * dy;
            float t = length > 0 ? (px * dx + py * dy) / length : 0;
            t = t < 0 ? 0 : t > 1 ? 1 : t;
            px -= dx * t;
            py -= dy * t;
            return px * px + py * py;
        }

        private static void Seed(Segment[] lines, int[] nearest, float[] distances, int width, int height)
        {
            for (int n = 0; n < lines.Length; n++)
            {
                var line = lines[n];
                int left = Math.Max(0, (int)Math.Floor(Math.Min(line.Ax, line.Bx) - 1.5f));
                int right = Math.Min(width - 1, (int)Math.Ceiling(Math.Max(line.Ax, line.Bx) + .5f));
                int bottom = Math.Max(0, (int)Math.Floor(Math.Min(line.Ay, line.By) - 1.5f));
                int top = Math.Min(height - 1, (int)Math.Ceiling(Math.Max(line.Ay, line.By) + .5f));
                for (int y = bottom; y <= top; y++)
                for (int x = left; x <= right; x++)
                    Try(lines, nearest, distances, y * width + x, n, x, y);
            }
        }

        private static void Try(Segment[] lines, int[] nearest, float[] distances, int i, int candidate, int x, int y)
        {
            if (candidate < 0 || candidate == nearest[i]) return;
            float distance = DistanceSquared(lines[candidate], x + .5f, y + .5f);
            if (distance >= distances[i]) return;
            distances[i] = distance;
            nearest[i] = candidate;
        }

        private static void Propagate(Segment[] lines, int[] nearest, float[] distances, int width, int height)
        {
            for (int pass = 0; pass < 2; pass++)
            {
                int step = pass == 0 ? 1 : -1;
                for (int row = 0; row < height; row++)
                {
                    int y = pass == 0 ? row : height - 1 - row;
                    int start = y * width;
                    if (row > 0)
                    {
                        int previous = start - step * width;
                        for (int x = 0; x < width; x++)
                        {
                            Try(lines, nearest, distances, start + x, nearest[previous + x], x, y);
                            if (x > 0) Try(lines, nearest, distances, start + x, nearest[previous + x - 1], x, y);
                            if (x < width - 1) Try(lines, nearest, distances, start + x, nearest[previous + x + 1], x, y);
                        }
                    }
                    for (int x = 1; x < width; x++)
                        Try(lines, nearest, distances, start + x, nearest[start + x - 1], x, y);
                    for (int x = width - 2; x >= 0; x--)
                        Try(lines, nearest, distances, start + x, nearest[start + x + 1], x, y);
                }
            }
        }

        /// <summary>Area-averages straight-alpha pixels. Never enlarges the image.</summary>
        public static ShapeImage Shrink(ShapeImage image, int width, int height)
        {
            if (width >= image.Width && height >= image.Height) return image;
            var rgba = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
            {
                float y0 = y * (image.Height / (float)height), y1 = (y + 1) * (image.Height / (float)height);
                for (int x = 0; x < width; x++)
                {
                    float x0 = x * (image.Width / (float)width), x1 = (x + 1) * (image.Width / (float)width);
                    float r = 0, g = 0, b = 0, a = 0, total = 0;
                    for (int sy = (int)y0; sy < Math.Min(image.Height, Math.Ceiling(y1)); sy++)
                    for (int sx = (int)x0; sx < Math.Min(image.Width, Math.Ceiling(x1)); sx++)
                    {
                        float weight = (Math.Min(sx + 1, x1) - Math.Max(sx, x0)) * (Math.Min(sy + 1, y1) - Math.Max(sy, y0));
                        int s = (sy * image.Width + sx) * 4;
                        float alpha = image.Rgba[s + 3] * weight;
                        r += image.Rgba[s] * alpha;
                        g += image.Rgba[s + 1] * alpha;
                        b += image.Rgba[s + 2] * alpha;
                        a += alpha;
                        total += weight;
                    }
                    int i = (y * width + x) * 4;
                    if (a <= 0) continue;
                    rgba[i] = (byte)(r / a + .5f);
                    rgba[i + 1] = (byte)(g / a + .5f);
                    rgba[i + 2] = (byte)(b / a + .5f);
                    rgba[i + 3] = (byte)(a / total + .5f);
                }
            }
            return new ShapeImage { Width = width, Height = height, Rgba = rgba };
        }

        /// <summary>
        /// Extends interior colors over the antialiased rim, so the distance field alone shapes the edge
        /// and filtering never mixes in the color of transparent pixels.
        /// </summary>
        public static void ExtendColors(ShapeImage art, float[] field, int contentWidth, int contentHeight, int padding)
        {
            int width = art.Width, height = art.Height;
            float scaleX = contentWidth / (float)width, scaleY = contentHeight / (float)height;
            float rim = 1.5f * Math.Max(scaleX, scaleY);
            int stride = contentWidth + 2 * padding;
            var source = new int[width * height];
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int fx = padding + Math.Min(contentWidth - 1, (int)((x + .5f) * scaleX));
                int fy = padding + Math.Min(contentHeight - 1, (int)((y + .5f) * scaleY));
                source[y * width + x] = field[fy * stride + fx] <= -rim ? y * width + x : -1;
            }

            SpreadNearest(source, width, height);
            // Features thinner than the rim have no interior pixels. They keep their own colors.
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int i = y * width + x;
                if (art.Rgba[i * 4 + 3] < 128) source[i] = -1;
                else if (source[i] < 0 || OffsetSquared(source[i], x, y, width) > 9) source[i] = i;
            }
            SpreadNearest(source, width, height);

            var pixels = (byte[])art.Rgba.Clone();
            for (int i = 0; i < source.Length; i++)
            {
                if (source[i] < 0 || source[i] == i) continue;
                Array.Copy(pixels, source[i] * 4, art.Rgba, i * 4, 4);
            }
        }

        private static int OffsetSquared(int source, int x, int y, int width)
        {
            int dx = source % width - x, dy = source / width - y;
            return dx * dx + dy * dy;
        }

        // Fills negative entries with the index of a nearby non-negative source pixel.
        private static void SpreadNearest(int[] source, int width, int height)
        {
            var distances = new int[source.Length];
            for (int i = 0; i < source.Length; i++)
                distances[i] = source[i] < 0 ? int.MaxValue : OffsetSquared(source[i], i % width, i / width, width);

            for (int pass = 0; pass < 2; pass++)
            {
                int step = pass == 0 ? 1 : -1;
                for (int row = 0; row < height; row++)
                {
                    int y = pass == 0 ? row : height - 1 - row;
                    int start = y * width;
                    if (row > 0)
                    {
                        int previous = start - step * width;
                        for (int x = 0; x < width; x++)
                        {
                            Try(start + x, previous + x, x, y);
                            if (x > 0) Try(start + x, previous + x - 1, x, y);
                            if (x < width - 1) Try(start + x, previous + x + 1, x, y);
                        }
                    }
                    for (int x = 1; x < width; x++) Try(start + x, start + x - 1, x, y);
                    for (int x = width - 2; x >= 0; x--) Try(start + x, start + x + 1, x, y);
                }
            }

            void Try(int i, int neighbor, int x, int y)
            {
                if (source[neighbor] < 0 || source[neighbor] == source[i]) return;
                int distance = OffsetSquared(source[neighbor], x, y, width);
                if (distance >= distances[i]) return;
                distances[i] = distance;
                source[i] = source[neighbor];
            }
        }
    }
}
