using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace UShape
{
    /// <summary>
    /// Renders the static vector part of an SVG: shapes, paths, strokes, dashes, solid colors,
    /// gradients, clip paths, transforms, use and simple style sheets.
    /// </summary>
    internal sealed class SvgImage
    {
        private const int SubRows = 8;
        private const int MaxDepth = 32;
        private static readonly XNamespace XLink = "http://www.w3.org/1999/xlink";

        private static readonly HashSet<string> Inherited = new HashSet<string>
        {
            "fill", "fill-opacity", "fill-rule", "stroke", "stroke-opacity", "stroke-width", "stroke-linecap",
            "stroke-linejoin", "stroke-miterlimit", "stroke-dasharray", "stroke-dashoffset", "color",
            "clip-rule", "visibility"
        };

        private static readonly HashSet<string> Containers = new HashSet<string> { "svg", "g", "a", "switch" };

        private static readonly HashSet<string> Ignored = new HashSet<string>
        {
            "defs", "title", "desc", "metadata", "style", "script", "symbol", "clipPath", "linearGradient",
            "radialGradient", "namedview", "marker", "mask", "filter", "pattern"
        };

        private readonly XElement root;
        private readonly Dictionary<string, XElement> ids = new Dictionary<string, XElement>();
        private readonly List<Rule> rules = new List<Rule>();
        private readonly HashSet<string> unsupported = new HashSet<string>();
        private readonly double viewX, viewY, viewWidth, viewHeight;

        private int width, height;
        private float[] coverage;
        private float[] colors; // Premultiplied sRGB, top row first.
        private float[] mask;

        private struct Rule
        {
            public string Tag, Id, Class;
            public int Weight;
            public Dictionary<string, string> Values;
        }

        private struct Matrix
        {
            public double A, B, C, D, E, F;
            public static readonly Matrix Identity = new Matrix { A = 1, D = 1 };

            public Point Map(double x, double y) => new Point(A * x + C * y + E, B * x + D * y + F);
            public double Scale => Math.Sqrt(Math.Abs(A * D - B * C));

            // The right matrix applies first.
            public static Matrix operator *(Matrix l, Matrix r) => new Matrix
            {
                A = l.A * r.A + l.C * r.B, B = l.B * r.A + l.D * r.B,
                C = l.A * r.C + l.C * r.D, D = l.B * r.C + l.D * r.D,
                E = l.A * r.E + l.C * r.F + l.E, F = l.B * r.E + l.D * r.F + l.F
            };

            public bool TryInvert(out Matrix inverse)
            {
                double det = A * D - B * C;
                inverse = default;
                if (Math.Abs(det) < 1e-14) return false;
                inverse = new Matrix
                {
                    A = D / det, B = -B / det, C = -C / det, D = A / det,
                    E = (C * F - D * E) / det, F = (B * E - A * F) / det
                };
                return true;
            }
        }

        private readonly struct Point
        {
            public readonly double X, Y;
            public Point(double x, double y) { X = x; Y = y; }
            public static Point operator +(Point a, Point b) => new Point(a.X + b.X, a.Y + b.Y);
            public static Point operator -(Point a, Point b) => new Point(a.X - b.X, a.Y - b.Y);
            public static Point operator *(Point a, double s) => new Point(a.X * s, a.Y * s);
            public double Length => Math.Sqrt(X * X + Y * Y);
        }

        private sealed class Contour
        {
            public readonly List<Point> Points = new List<Point>();
            public bool Closed;
        }

        private delegate void PaintSource(double x, double y, float[] rgba);

        public double AspectRatio => viewWidth / viewHeight;

        /// <summary>Visual features that were skipped by the last Render call.</summary>
        public IEnumerable<string> Unsupported => unsupported.OrderBy(item => item, StringComparer.Ordinal);

        public SvgImage(string text)
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Parse, // Illustrator declares namespaces as local entities.
                XmlResolver = null,
                MaxCharactersFromEntities = 1_000_000
            };
            using (var reader = XmlReader.Create(new StringReader(text), settings))
                root = XDocument.Load(reader).Root;
            if (root == null || root.Name.LocalName != "svg") throw new FormatException("The file has no <svg> root element.");

            foreach (var element in root.DescendantsAndSelf())
            {
                string id = (string)element.Attribute("id");
                if (!string.IsNullOrEmpty(id) && !ids.ContainsKey(id)) ids.Add(id, element);
                if (element.Name.LocalName == "style") ReadStyleSheet(element.Value);
            }

            var box = Numbers((string)root.Attribute("viewBox"));
            if (box.Count == 4)
            {
                viewX = box[0];
                viewY = box[1];
                viewWidth = box[2];
                viewHeight = box[3];
            }
            else
            {
                viewWidth = Length((string)root.Attribute("width"), 0, 0);
                viewHeight = Length((string)root.Attribute("height"), 0, 0);
            }
            if (!(viewWidth > 0 && viewHeight > 0) || double.IsInfinity(viewWidth) || double.IsInfinity(viewHeight))
                throw new FormatException("The SVG needs a viewBox, or width and height.");
        }

        public ShapeImage Render(int pixelWidth, int pixelHeight)
        {
            width = pixelWidth;
            height = pixelHeight;
            coverage = new float[width * height];
            colors = new float[width * height * 4];
            mask = null;
            unsupported.Clear();

            var view = new Matrix
            {
                A = width / viewWidth, D = height / viewHeight,
                E = -viewX * width / viewWidth, F = -viewY * height / viewHeight
            };
            Draw(root, new Dictionary<string, string>(), view, 1, 0);

            var image = new ShapeImage
            {
                Width = width, Height = height, Rgba = new byte[width * height * 4], Coverage = new float[width * height]
            };
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int from = (height - 1 - y) * width + x;
                int to = y * width + x;
                image.Coverage[to] = coverage[from];
                float alpha = colors[from * 4 + 3];
                if (alpha <= 0) continue;
                for (int c = 0; c < 3; c++) image.Rgba[to * 4 + c] = ToByte(colors[from * 4 + c] / alpha);
                image.Rgba[to * 4 + 3] = ToByte(alpha);
            }
            coverage = colors = mask = null;
            return image;
        }

        private static byte ToByte(float value) => (byte)(Math.Max(0, Math.Min(1, value)) * 255 + .5f);

        // ---------------------------------------------------------------- Document tree

        private void Draw(XElement element, Dictionary<string, string> parent, Matrix matrix, double opacity, int depth)
        {
            string tag = element.Name.LocalName;
            if (Ignored.Contains(tag)) return;
            if (depth > MaxDepth) { unsupported.Add("deep nesting"); return; }

            var style = Resolve(element, parent);
            if (Get(style, "display", "inline") == "none") return;
            matrix *= ReadTransform((string)element.Attribute("transform"));
            opacity *= Opacity(style, "opacity");
            if (Get(style, "mask", "none") != "none") unsupported.Add("mask");
            if (Get(style, "filter", "none") != "none") unsupported.Add("filter");

            var outerMask = mask;
            string clip = Get(style, "clip-path", "none");
            if (clip != "none") mask = Clip(clip, element, matrix, outerMask);

            if (Containers.Contains(tag))
            {
                if (tag == "svg" && depth > 0) matrix *= Viewport(element, element);
                foreach (var child in element.Elements()) Draw(child, style, matrix, opacity, depth + 1);
            }
            else if (tag == "use") DrawUse(element, style, matrix, opacity, depth);
            else
            {
                var contours = ReadShape(element, matrix.Scale);
                if (contours == null) unsupported.Add("<" + tag + ">");
                else if (Get(style, "visibility", "visible") == "visible") Paint(contours, style, matrix, opacity);
            }
            mask = outerMask;
        }

        private void DrawUse(XElement element, Dictionary<string, string> style, Matrix matrix, double opacity, int depth)
        {
            var target = Reference(element);
            if (target == null) return;
            matrix *= new Matrix { A = 1, D = 1, E = Coordinate(element, "x", viewWidth), F = Coordinate(element, "y", viewHeight) };
            if (target.Name.LocalName != "symbol")
            {
                Draw(target, style, matrix, opacity, depth + 1);
                return;
            }
            style = Resolve(target, style);
            matrix *= Viewport(target, element);
            foreach (var child in target.Elements()) Draw(child, style, matrix, opacity, depth + 1);
        }

        private Matrix Viewport(XElement content, XElement placement)
        {
            bool symbol = content != placement;
            double x = symbol ? 0 : Coordinate(content, "x", viewWidth);
            double y = symbol ? 0 : Coordinate(content, "y", viewHeight);
            var box = Numbers((string)content.Attribute("viewBox"));
            if (box.Count != 4 || box[2] <= 0 || box[3] <= 0) return new Matrix { A = 1, D = 1, E = x, F = y };
            double w = Length((string)placement.Attribute("width"), viewWidth, viewWidth);
            double h = Length((string)placement.Attribute("height"), viewHeight, viewHeight);
            double scale = Math.Min(w / box[2], h / box[3]);
            return new Matrix
            {
                A = scale, D = scale,
                E = x + (w - box[2] * scale) * .5 - box[0] * scale,
                F = y + (h - box[3] * scale) * .5 - box[1] * scale
            };
        }

        private XElement Reference(XElement element)
        {
            string link = (string)element.Attribute("href") ?? (string)element.Attribute(XLink + "href");
            return link != null && link.StartsWith("#") && ids.TryGetValue(link.Substring(1), out var target) ? target : null;
        }

        private XElement UrlTarget(string value)
        {
            var match = Regex.Match(value, @"^url\(\s*['""]?#([^'"")]+)['""]?\s*\)");
            return match.Success && ids.TryGetValue(match.Groups[1].Value, out var target) ? target : null;
        }

        private float[] Clip(string value, XElement element, Matrix matrix, float[] outer)
        {
            var clip = UrlTarget(value);
            if (clip == null || clip.Name.LocalName != "clipPath") return outer;
            if ((string)clip.Attribute("clipPathUnits") == "objectBoundingBox")
            {
                var contours = ReadShape(element, matrix.Scale);
                if (contours == null || contours.Count == 0) { unsupported.Add("clipPathUnits"); return outer; }
                matrix *= Bounds(contours);
            }
            matrix *= ReadTransform((string)clip.Attribute("transform"));

            var result = new float[width * height];
            foreach (var child in clip.Elements()) AddClip(child, new Dictionary<string, string>(), matrix, result, 0);
            if (outer != null)
                for (int i = 0; i < result.Length; i++) result[i] *= outer[i];
            return result;
        }

        private void AddClip(XElement element, Dictionary<string, string> parent, Matrix matrix, float[] result, int depth)
        {
            var style = Resolve(element, parent);
            if (depth > MaxDepth || Get(style, "display", "inline") == "none") return;
            matrix *= ReadTransform((string)element.Attribute("transform"));
            if (element.Name.LocalName == "use")
            {
                var target = Reference(element);
                if (target == null) return;
                matrix *= new Matrix { A = 1, D = 1, E = Coordinate(element, "x", viewWidth), F = Coordinate(element, "y", viewHeight) };
                AddClip(target, style, matrix, result, depth + 1);
                return;
            }
            var contours = ReadShape(element, matrix.Scale);
            if (contours == null) return;
            Fill(Map(contours, matrix), Get(style, "clip-rule", "nonzero") == "evenodd",
                (i, x, y, amount) => result[i] += amount * (1 - result[i]));
        }

        // ---------------------------------------------------------------- Styles

        private void ReadStyleSheet(string css)
        {
            css = Regex.Replace(css, @"/\*.*?\*/|<!--|-->", "", RegexOptions.Singleline);
            if (css.Contains("@")) unsupported.Add("CSS at-rules");
            foreach (Match block in Regex.Matches(css, @"([^{}]+)\{([^{}]*)\}"))
            {
                var values = Declarations(block.Groups[2].Value);
                foreach (string part in block.Groups[1].Value.Split(','))
                {
                    var selector = Regex.Match(part.Trim(), @"^([\w-]+|\*)?(?:#([\w-]+))?(?:\.([\w-]+))?$");
                    if (!selector.Success || selector.Length == 0) continue;
                    var rule = new Rule
                    {
                        Tag = selector.Groups[1].Value, Id = selector.Groups[2].Value,
                        Class = selector.Groups[3].Value, Values = values
                    };
                    if (rule.Tag == "*") rule.Tag = "";
                    rule.Weight = (rule.Id != "" ? 100 : 0) + (rule.Class != "" ? 10 : 0) + (rule.Tag != "" ? 1 : 0);
                    int index = rules.Count;
                    while (index > 0 && rules[index - 1].Weight > rule.Weight) index--;
                    rules.Insert(index, rule);
                }
            }
        }

        private static Dictionary<string, string> Declarations(string text)
        {
            var values = new Dictionary<string, string>();
            foreach (string item in text.Split(';'))
            {
                int colon = item.IndexOf(':');
                if (colon <= 0) continue;
                values[item.Substring(0, colon).Trim()] = item.Substring(colon + 1).Replace("!important", "").Trim();
            }
            return values;
        }

        private Dictionary<string, string> Resolve(XElement element, Dictionary<string, string> parent)
        {
            var style = new Dictionary<string, string>();
            foreach (var pair in parent)
                if (Inherited.Contains(pair.Key)) style[pair.Key] = pair.Value;

            foreach (var attribute in element.Attributes())
                if (attribute.Name.NamespaceName == "") Set(attribute.Name.LocalName, attribute.Value.Trim());

            string id = (string)element.Attribute("id") ?? "";
            var classes = ((string)element.Attribute("class") ?? "").Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            foreach (var rule in rules)
            {
                if (rule.Tag != "" && rule.Tag != element.Name.LocalName) continue;
                if (rule.Id != "" && rule.Id != id) continue;
                if (rule.Class != "" && Array.IndexOf(classes, rule.Class) < 0) continue;
                foreach (var pair in rule.Values) Set(pair.Key, pair.Value);
            }
            foreach (var pair in Declarations((string)element.Attribute("style") ?? "")) Set(pair.Key, pair.Value);
            return style;

            void Set(string key, string value)
            {
                if (value != "inherit") style[key] = value;
                else if (parent.TryGetValue(key, out string inherited)) style[key] = inherited;
            }
        }

        private static string Get(Dictionary<string, string> style, string key, string fallback) =>
            style.TryGetValue(key, out string value) && value != "" ? value : fallback;

        private static double Opacity(Dictionary<string, string> style, string key)
        {
            string value = Get(style, key, "1");
            return Math.Max(0, Math.Min(1, Length(value, 1, 1)));
        }

        // ---------------------------------------------------------------- Painting

        private void Paint(List<Contour> contours, Dictionary<string, string> style, Matrix matrix, double opacity)
        {
            var fill = ReadPaint(Get(style, "fill", "black"), style, contours, matrix);
            if (fill != null)
                PaintArea(Map(contours, matrix), Get(style, "fill-rule", "nonzero") == "evenodd", fill,
                    opacity * Opacity(style, "fill-opacity"));

            double diagonal = Math.Sqrt((viewWidth * viewWidth + viewHeight * viewHeight) / 2);
            double stroke = Length(Get(style, "stroke-width", "1"), diagonal, 1);
            if (stroke <= 0) return;
            var strokePaint = ReadPaint(Get(style, "stroke", "none"), style, contours, matrix);
            if (strokePaint == null) return;
            if (Get(style, "vector-effect", "none") == "non-scaling-stroke") unsupported.Add("non-scaling-stroke");
            var outline = Stroke(contours, style, stroke, matrix.Scale, diagonal);
            var mapped = Map(outline, matrix);
            // Every piece winds the same way, so overlapping pieces add up under the nonzero rule.
            foreach (var piece in mapped)
                if (SignedArea(piece.Points) < 0) piece.Points.Reverse();
            PaintArea(mapped, false, strokePaint, opacity * Opacity(style, "stroke-opacity"));
        }

        private void PaintArea(List<Contour> contours, bool evenOdd, PaintSource paint, double opacity)
        {
            var rgba = new float[4];
            Fill(contours, evenOdd, (i, x, y, amount) =>
            {
                if (mask != null) amount *= mask[i];
                if (amount <= 0) return;
                paint(x + .5, y + .5, rgba);
                if (rgba[3] <= 0) return;
                // Opacity changes the artwork. The silhouette follows the geometry.
                coverage[i] += amount * (1 - coverage[i]);
                float alpha = amount * rgba[3] * (float)opacity;
                int c = i * 4;
                for (int channel = 0; channel < 3; channel++)
                    colors[c + channel] = rgba[channel] * alpha + colors[c + channel] * (1 - alpha);
                colors[c + 3] = alpha + colors[c + 3] * (1 - alpha);
            });
        }

        private PaintSource ReadPaint(string value, Dictionary<string, string> style, List<Contour> contours, Matrix matrix)
        {
            if (value.StartsWith("url("))
            {
                var target = UrlTarget(value);
                if (target != null && target.Name.LocalName.EndsWith("Gradient")) return Gradient(target, contours, matrix);
                if (target != null) unsupported.Add("<" + target.Name.LocalName + "> paint");
                value = value.Substring(value.IndexOf(')') + 1).Trim();
                if (value == "") return null;
            }
            if (value == "none") return null;
            var color = ReadColor(value, style);
            if (color == null || color[3] <= 0) return null;
            return (x, y, rgba) => Array.Copy(color, rgba, 4);
        }

        private float[] ReadColor(string value, Dictionary<string, string> style)
        {
            value = value.Trim();
            if (value.Equals("currentColor", StringComparison.OrdinalIgnoreCase))
            {
                value = Get(style, "color", "black");
                if (value.Equals("currentColor", StringComparison.OrdinalIgnoreCase)) value = "black";
            }
            if (value == "none" || value == "transparent") return new float[4];
            if (value.StartsWith("#"))
            {
                string hex = value.Substring(1);
                if (hex.Length == 3 || hex.Length == 4) hex = string.Concat(hex.Select(digit => new string(digit, 2)));
                if (hex.Length == 6) hex += "ff";
                if (hex.Length == 8 && uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint packed))
                    return new[] { (packed >> 24) / 255f, (packed >> 16 & 255) / 255f, (packed >> 8 & 255) / 255f, (packed & 255) / 255f };
            }
            else if (value.StartsWith("rgb", StringComparison.OrdinalIgnoreCase))
            {
                var parts = Regex.Matches(value, @"([-+]?[\d.]+(?:e[-+]?\d+)?)(%?)");
                if (parts.Count >= 3)
                {
                    var rgba = new[] { 0f, 0f, 0f, 1f };
                    for (int i = 0; i < Math.Min(4, parts.Count); i++)
                    {
                        double.TryParse(parts[i].Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number);
                        number /= parts[i].Groups[2].Value == "%" ? 100 : i < 3 ? 255 : 1;
                        rgba[i] = (float)Math.Max(0, Math.Min(1, number));
                    }
                    return rgba;
                }
            }
            else
            {
                var named = Color.FromName(value.Replace("grey", "gray"));
                if (named.IsKnownColor && !named.IsSystemColor)
                    return new[] { named.R / 255f, named.G / 255f, named.B / 255f, 1f };
            }
            unsupported.Add("color " + value);
            return new[] { 0f, 0f, 0f, 1f };
        }

        private PaintSource Gradient(XElement element, List<Contour> contours, Matrix matrix)
        {
            // Attributes and stops can come from a chain of referenced gradients.
            var chain = new List<XElement>();
            for (var item = element; item != null && !chain.Contains(item); item = Reference(item)) chain.Add(item);
            string Attribute(string name) => chain.Select(item => (string)item.Attribute(name)).FirstOrDefault(item => item != null);

            var offsets = new List<double>();
            var stops = new List<float[]>();
            var owner = chain.FirstOrDefault(item => item.Elements().Any(child => child.Name.LocalName == "stop"));
            if (owner == null) return null;
            foreach (var stop in owner.Elements().Where(child => child.Name.LocalName == "stop"))
            {
                var style = Resolve(stop, Resolve(owner, new Dictionary<string, string>()));
                var color = ReadColor(Get(style, "stop-color", "black"), style);
                color[3] *= (float)Opacity(style, "stop-opacity");
                double offset = Math.Max(0, Math.Min(1, Length((string)stop.Attribute("offset"), 1, 0)));
                offsets.Add(offsets.Count > 0 ? Math.Max(offset, offsets[offsets.Count - 1]) : offset);
                stops.Add(color);
            }

            bool user = Attribute("gradientUnits") == "userSpaceOnUse";
            double w = user ? viewWidth : 1, h = user ? viewHeight : 1;
            var space = user ? matrix : matrix * Bounds(contours);
            space *= ReadTransform(Attribute("gradientTransform"));
            if (!space.TryInvert(out var inverse)) return null;
            string spread = Attribute("spreadMethod");

            if (element.Name.LocalName == "linearGradient")
            {
                double x1 = Length(Attribute("x1"), w, 0), y1 = Length(Attribute("y1"), h, 0);
                double dx = Length(Attribute("x2"), w, w) - x1, dy = Length(Attribute("y2"), h, 0) - y1;
                double length = dx * dx + dy * dy;
                return (x, y, rgba) =>
                {
                    var p = inverse.Map(x, y);
                    Ramp(length > 0 ? ((p.X - x1) * dx + (p.Y - y1) * dy) / length : 1, rgba);
                };
            }

            double size = user ? Math.Sqrt((w * w + h * h) / 2) : 1;
            double cx = Length(Attribute("cx"), w, .5 * w), cy = Length(Attribute("cy"), h, .5 * h);
            double r = Length(Attribute("r"), size, .5 * size), fr = Length(Attribute("fr"), size, 0);
            double fx = Length(Attribute("fx"), w, cx), fy = Length(Attribute("fy"), h, cy);
            double gap = Math.Sqrt((fx - cx) * (fx - cx) + (fy - cy) * (fy - cy));
            if (gap > r * .999)
            {
                fx = cx + (fx - cx) * r * .999 / gap;
                fy = cy + (fy - cy) * r * .999 / gap;
            }
            return (x, y, rgba) =>
            {
                // Find the circle between the focal and the outer one that passes through this point.
                var p = inverse.Map(x, y);
                double dx = cx - fx, dy = cy - fy, dr = r - fr, px = p.X - fx, py = p.Y - fy;
                double a = dx * dx + dy * dy - dr * dr, b = px * dx + py * dy + fr * dr, c = px * px + py * py - fr * fr;
                double root = b * b - a * c;
                Ramp(a == 0 || root < 0 ? 1 : (b - Math.Sqrt(root)) / a, rgba);
            };

            void Ramp(double t, float[] rgba)
            {
                if (spread == "repeat") t -= Math.Floor(t);
                else if (spread == "reflect") t = 1 - Math.Abs(t - 2 * Math.Floor(t / 2) - 1);
                int next = 0;
                while (next < offsets.Count && offsets[next] <= t) next++;
                if (next == 0 || next == offsets.Count)
                {
                    Array.Copy(stops[next == 0 ? 0 : next - 1], rgba, 4);
                    return;
                }
                float mix = (float)((t - offsets[next - 1]) / (offsets[next] - offsets[next - 1]));
                for (int i = 0; i < 4; i++) rgba[i] = stops[next - 1][i] + (stops[next][i] - stops[next - 1][i]) * mix;
            }
        }

        private static Matrix Bounds(List<Contour> contours)
        {
            double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
            foreach (var contour in contours)
            foreach (var point in contour.Points)
            {
                left = Math.Min(left, point.X);
                right = Math.Max(right, point.X);
                top = Math.Min(top, point.Y);
                bottom = Math.Max(bottom, point.Y);
            }
            return right < left ? default : new Matrix { A = right - left, D = bottom - top, E = left, F = top };
        }

        // ---------------------------------------------------------------- Scan conversion

        private static List<Contour> Map(List<Contour> contours, Matrix matrix)
        {
            var result = new List<Contour>(contours.Count);
            foreach (var contour in contours)
            {
                var mapped = new Contour { Closed = contour.Closed };
                foreach (var point in contour.Points) mapped.Points.Add(matrix.Map(point.X, point.Y));
                result.Add(mapped);
            }
            return result;
        }

        private static double SignedArea(List<Point> points)
        {
            double area = 0;
            for (int i = 0, j = points.Count - 1; i < points.Count; j = i++)
                area += points[j].X * points[i].Y - points[i].X * points[j].Y;
            return area;
        }

        // Exact horizontal coverage on several sub-rows per pixel.
        private void Fill(List<Contour> contours, bool evenOdd, Action<int, int, int, float> emit)
        {
            var buckets = new List<(double x, int winding)>[height * SubRows];
            int first = buckets.Length, last = -1;
            foreach (var contour in contours)
            {
                var points = contour.Points;
                for (int i = 0, j = points.Count - 1; i < points.Count; j = i++)
                {
                    Point a = points[j], b = points[i];
                    int winding = 1;
                    if (a.Y > b.Y)
                    {
                        (a, b) = (b, a);
                        winding = -1;
                    }
                    if (!(b.Y > a.Y)) continue;
                    int from = (int)Math.Ceiling(Math.Max(0, Math.Min(height, a.Y)) * SubRows - .5);
                    int to = (int)Math.Ceiling(Math.Max(0, Math.Min(height, b.Y)) * SubRows - .5);
                    double slope = (b.X - a.X) / (b.Y - a.Y);
                    for (int row = Math.Max(0, from); row < to; row++)
                    {
                        double x = a.X + ((row + .5) / SubRows - a.Y) * slope;
                        (buckets[row] ??= new List<(double, int)>()).Add((Math.Max(0, Math.Min(width, x)), winding));
                        first = Math.Min(first, row);
                        last = Math.Max(last, row);
                    }
                }
            }
            if (last < 0) return;

            var line = new float[width + 1];
            for (int y = first / SubRows; y <= last / SubRows; y++)
            {
                int left = width, right = -1;
                for (int row = y * SubRows; row < (y + 1) * SubRows; row++)
                {
                    var crossings = buckets[row];
                    if (crossings == null) continue;
                    crossings.Sort((l, r) => l.x.CompareTo(r.x));
                    int winding = 0;
                    for (int i = 0; i + 1 < crossings.Count; i++)
                    {
                        winding += crossings[i].winding;
                        if (evenOdd ? (i & 1) != 0 : winding == 0) continue;
                        double from = crossings[i].x, to = crossings[i + 1].x;
                        if (to <= from) continue;
                        int start = (int)from, end = Math.Min(width - 1, (int)to);
                        left = Math.Min(left, start);
                        right = Math.Max(right, end);
                        if (start == end) line[start] += (float)(to - from);
                        else
                        {
                            line[start] += (float)(start + 1 - from);
                            for (int x = start + 1; x < end; x++) line[x] += 1;
                            line[end] += (float)(to - end);
                        }
                    }
                }
                for (int x = left; x <= right; x++)
                {
                    float amount = Math.Min(1, line[x] / SubRows);
                    line[x] = 0;
                    if (amount > .0005f) emit(y * width + x, x, y, amount);
                }
            }
        }

        // ---------------------------------------------------------------- Strokes

        private List<Contour> Stroke(List<Contour> contours, Dictionary<string, string> style, double strokeWidth,
            double scale, double diagonal)
        {
            string join = Get(style, "stroke-linejoin", "miter");
            string cap = Get(style, "stroke-linecap", "butt");
            double miter = Length(Get(style, "stroke-miterlimit", "4"), 1, 4);
            double radius = strokeWidth / 2;
            var pieces = new List<Contour>();

            var dashText = Get(style, "stroke-dasharray", "none");
            var dashes = dashText == "none" ? new List<double>()
                : dashText.Split(new[] { ',', ' ', '\t', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(item => Length(item, diagonal, 0)).ToList();
            if (dashes.Any(item => item < 0) || dashes.Sum() * scale < .05) dashes.Clear();
            if (dashes.Count % 2 == 1) dashes.AddRange(dashes.ToArray());
            double dashOffset = Length(Get(style, "stroke-dashoffset", "0"), diagonal, 0);

            foreach (var source in contours)
            {
                var clean = new Contour { Closed = source.Closed };
                foreach (var point in source.Points)
                    if (clean.Points.Count == 0 || (point - clean.Points[clean.Points.Count - 1]).Length > 1e-9) clean.Points.Add(point);
                if (clean.Closed && clean.Points.Count > 1 && (clean.Points[0] - clean.Points[clean.Points.Count - 1]).Length <= 1e-9)
                    clean.Points.RemoveAt(clean.Points.Count - 1);
                if (clean.Points.Count == 1)
                {
                    // A zero-length line is visible as a dot only when it has caps.
                    if (source.Points.Count < 2 && !source.Closed || cap == "butt") continue;
                    if (cap == "round") Circle(clean.Points[0]);
                    else Quad(clean.Points[0] - new Point(radius, 0), clean.Points[0] + new Point(radius, 0));
                    continue;
                }
                if (clean.Points.Count == 0) continue;
                foreach (var part in dashes.Count > 0 ? Dash(clean, dashes, dashOffset) : new List<Contour> { clean }) Line(part);
            }
            return pieces;

            void Line(Contour part)
            {
                var points = part.Points;
                int count = points.Count;
                int segments = part.Closed ? count : count - 1;
                for (int i = 0; i < segments; i++)
                {
                    Point a = points[i], b = points[(i + 1) % count];
                    Point direction = Direction(a, b);
                    if (!part.Closed && cap == "square")
                    {
                        if (i == 0) a -= direction * radius;
                        if (i == segments - 1) b += direction * radius;
                    }
                    Quad(a, b);
                    if (i > 0 || part.Closed) Join(points[(i + count - 1) % count], points[i], points[(i + 1) % count]);
                }
                if (part.Closed || cap != "round") return;
                Circle(points[0]);
                Circle(points[count - 1]);
            }

            void Quad(Point a, Point b)
            {
                Point direction = Direction(a, b);
                var side = new Point(-direction.Y * radius, direction.X * radius);
                Add(a + side, b + side, b - side, a - side);
            }

            void Join(Point before, Point corner, Point after)
            {
                Point from = Direction(before, corner), to = Direction(corner, after);
                double cross = from.X * to.Y - from.Y * to.X;
                double dot = from.X * to.X + from.Y * to.Y;
                if (Math.Abs(cross) < 1e-9 && dot > 0) return;
                if (join == "round")
                {
                    Circle(corner);
                    return;
                }
                double outer = cross > 0 ? -radius : radius;
                var a = corner + new Point(-from.Y * outer, from.X * outer);
                var b = corner + new Point(-to.Y * outer, to.X * outer);
                double halfSine = Math.Sqrt(Math.Max(0, (1 - dot) / 2)); // Of the turn, so the miter ratio is 1 / cosine.
                double cosine = Math.Sqrt(Math.Max(0, 1 - halfSine * halfSine));
                if (join != "bevel" && cosine * miter >= 1)
                {
                    var middle = (a + b) * .5 - corner;
                    double length = middle.Length;
                    var tip = corner + middle * (radius / cosine / length);
                    Add(corner, a, tip, b);
                }
                else Add(corner, a, b);
            }

            void Circle(Point center)
            {
                var circle = new Contour { Closed = true };
                int steps = Math.Max(8, Math.Min(256, (int)Math.Ceiling(Math.PI / Math.Acos(1 - Math.Min(.5, .02 / Math.Max(1e-9, radius * scale))))));
                for (int i = 0; i < steps; i++)
                {
                    double angle = 2 * Math.PI * i / steps;
                    circle.Points.Add(center + new Point(Math.Cos(angle) * radius, Math.Sin(angle) * radius));
                }
                pieces.Add(circle);
            }

            void Add(params Point[] points)
            {
                var piece = new Contour { Closed = true };
                piece.Points.AddRange(points);
                pieces.Add(piece);
            }
        }

        private static Point Direction(Point a, Point b)
        {
            var delta = b - a;
            double length = delta.Length;
            return length > 0 ? delta * (1 / length) : new Point(1, 0);
        }

        private static List<Contour> Dash(Contour contour, List<double> dashes, double offset)
        {
            var result = new List<Contour>();
            double total = dashes.Sum();
            offset %= total;
            if (offset < 0) offset += total;
            int index = 0;
            while (offset >= dashes[index])
            {
                offset -= dashes[index];
                index = (index + 1) % dashes.Count;
            }
            double left = dashes[index] - offset;
            var points = new List<Point>(contour.Points);
            if (contour.Closed) points.Add(points[0]);
            Contour current = null;
            if (index % 2 == 0) Begin(points[0]);
            for (int i = 0; i + 1 < points.Count; i++)
            {
                double length = (points[i + 1] - points[i]).Length, travelled = 0;
                var direction = Direction(points[i], points[i + 1]);
                while (length - travelled > left)
                {
                    travelled += left;
                    var cut = points[i] + direction * travelled;
                    current?.Points.Add(cut);
                    current = null;
                    index = (index + 1) % dashes.Count;
                    left = dashes[index];
                    if (index % 2 == 0) Begin(cut);
                }
                left -= length - travelled;
                current?.Points.Add(points[i + 1]);
            }
            return result;

            void Begin(Point point)
            {
                current = new Contour();
                current.Points.Add(point);
                result.Add(current);
            }
        }

        // ---------------------------------------------------------------- Geometry

        private List<Contour> ReadShape(XElement element, double scale)
        {
            var path = new PathBuilder(scale);
            double X(string name, double fallback = 0) => Length((string)element.Attribute(name), viewWidth, fallback);
            double Y(string name, double fallback = 0) => Length((string)element.Attribute(name), viewHeight, fallback);
            switch (element.Name.LocalName)
            {
                case "path":
                    path.Read((string)element.Attribute("d") ?? "");
                    break;
                case "rect":
                {
                    double x = X("x"), y = Y("y"), w = X("width"), h = Y("height");
                    if (w <= 0 || h <= 0) break;
                    double rx = X("rx", -1), ry = Y("ry", -1);
                    if (rx < 0) rx = Math.Max(0, ry);
                    if (ry < 0) ry = rx;
                    rx = Math.Min(rx, w / 2);
                    ry = Math.Min(ry, h / 2);
                    path.Move(new Point(x + rx, y));
                    path.Line(new Point(x + w - rx, y));
                    path.Arc(rx, ry, 0, false, true, new Point(x + w, y + ry));
                    path.Line(new Point(x + w, y + h - ry));
                    path.Arc(rx, ry, 0, false, true, new Point(x + w - rx, y + h));
                    path.Line(new Point(x + rx, y + h));
                    path.Arc(rx, ry, 0, false, true, new Point(x, y + h - ry));
                    path.Line(new Point(x, y + ry));
                    path.Arc(rx, ry, 0, false, true, new Point(x + rx, y));
                    path.Close();
                    break;
                }
                case "circle":
                case "ellipse":
                {
                    bool circle = element.Name.LocalName == "circle";
                    double cx = X("cx"), cy = Y("cy");
                    double rx = X(circle ? "r" : "rx", -1), ry = circle ? rx : Y("ry", -1);
                    if (rx < 0) rx = ry;
                    if (ry < 0) ry = rx;
                    if (rx <= 0 || ry <= 0) break;
                    path.Move(new Point(cx + rx, cy));
                    path.Arc(rx, ry, 0, false, true, new Point(cx - rx, cy));
                    path.Arc(rx, ry, 0, false, true, new Point(cx + rx, cy));
                    path.Close();
                    break;
                }
                case "line":
                    path.Move(new Point(X("x1"), Y("y1")));
                    path.Line(new Point(X("x2"), Y("y2")));
                    break;
                case "polyline":
                case "polygon":
                    var numbers = Numbers((string)element.Attribute("points"));
                    for (int i = 0; i + 1 < numbers.Count; i += 2)
                    {
                        var point = new Point(numbers[i], numbers[i + 1]);
                        if (i == 0) path.Move(point);
                        else path.Line(point);
                    }
                    if (element.Name.LocalName == "polygon") path.Close();
                    break;
                default:
                    return null;
            }
            return path.Contours;
        }

        private sealed class PathBuilder
        {
            public readonly List<Contour> Contours = new List<Contour>();
            private readonly double scale;
            private Contour current;
            private Point pen, start;

            public PathBuilder(double scale) => this.scale = scale;

            public void Move(Point point)
            {
                pen = start = point;
                current = null;
            }

            public void Line(Point point)
            {
                if (current == null)
                {
                    current = new Contour();
                    current.Points.Add(pen);
                    Contours.Add(current);
                }
                current.Points.Add(point);
                pen = point;
            }

            public void Close()
            {
                if (current == null) Line(pen);
                current.Closed = true;
                pen = start;
                current = null;
            }

            public void Cubic(Point b, Point c, Point d)
            {
                Point a = pen;
                // Bound the flattening error by a fiftieth of a pixel.
                double bend = Math.Max((a - b * 2 + c).Length, (b - c * 2 + d).Length) * 6 * scale;
                int steps = Math.Max(1, Math.Min(512, (int)Math.Ceiling(Math.Sqrt(bend / 8 / .02))));
                for (int i = 1; i <= steps; i++)
                {
                    double t = i / (double)steps, s = 1 - t;
                    Line(i == steps ? d : a * (s * s * s) + b * (3 * s * s * t) + c * (3 * s * t * t) + d * (t * t * t));
                }
            }

            public void Quadratic(Point control, Point end) =>
                Cubic(pen + (control - pen) * (2 / 3.0), end + (control - end) * (2 / 3.0), end);

            public void Arc(double rx, double ry, double rotation, bool large, bool sweep, Point end)
            {
                Point from = pen;
                rx = Math.Abs(rx);
                ry = Math.Abs(ry);
                if ((end - from).Length == 0) return;
                if (rx == 0 || ry == 0)
                {
                    Line(end);
                    return;
                }
                double angle = rotation * Math.PI / 180, cos = Math.Cos(angle), sin = Math.Sin(angle);
                var half = (from - end) * .5;
                double x = cos * half.X + sin * half.Y, y = cos * half.Y - sin * half.X;
                double excess = x * x / (rx * rx) + y * y / (ry * ry);
                if (excess > 1)
                {
                    rx *= Math.Sqrt(excess);
                    ry *= Math.Sqrt(excess);
                }
                double denominator = rx * rx * y * y + ry * ry * x * x;
                double factor = Math.Sqrt(Math.Max(0, (rx * rx * ry * ry - denominator) / denominator)) * (large == sweep ? -1 : 1);
                double cx = factor * rx * y / ry, cy = -factor * ry * x / rx;
                var center = new Point(cos * cx - sin * cy, sin * cx + cos * cy) + (from + end) * .5;
                double begin = Math.Atan2((y - cy) / ry, (x - cx) / rx);
                double span = Math.Atan2((-y - cy) / ry, (-x - cx) / rx) - begin;
                if (sweep && span < 0) span += 2 * Math.PI;
                else if (!sweep && span > 0) span -= 2 * Math.PI;
                double size = Math.Max(1e-9, Math.Max(rx, ry) * scale);
                double step = 2 * Math.Acos(1 - Math.Min(.5, .02 / size));
                int steps = Math.Max(2, Math.Min(1024, (int)Math.Ceiling(Math.Abs(span) / step)));
                for (int i = 1; i <= steps; i++)
                {
                    double t = begin + span * i / steps, px = rx * Math.Cos(t), py = ry * Math.Sin(t);
                    Line(i == steps ? end : center + new Point(cos * px - sin * py, sin * px + cos * py));
                }
            }

            public void Read(string data)
            {
                var scanner = new Scanner(data);
                char command = '\0', previous = '\0';
                Point control = default;
                while (scanner.More())
                {
                    if (scanner.TryCommand(out char next)) command = next;
                    else if (command == '\0' || command == 'Z' || command == 'z') return;
                    bool relative = char.IsLower(command);
                    char kind = char.ToUpperInvariant(command);
                    if (kind == 'Z')
                    {
                        Close();
                        previous = kind;
                        continue;
                    }

                    Point origin = relative ? pen : default;
                    bool complete = true;
                    double Number()
                    {
                        if (scanner.TryNumber(out double value)) return value;
                        complete = false;
                        return 0;
                    }
                    Point Pair()
                    {
                        double x = Number(), y = Number();
                        return origin + new Point(x, y);
                    }

                    // An error keeps everything drawn before it, as the SVG specification requires.
                    switch (kind)
                    {
                        case 'M':
                        {
                            var point = Pair();
                            if (!complete) return;
                            Move(point);
                            command = relative ? 'l' : 'L';
                            break;
                        }
                        case 'L':
                        {
                            var point = Pair();
                            if (!complete) return;
                            Line(point);
                            break;
                        }
                        case 'H':
                        {
                            double x = Number() + origin.X;
                            if (!complete) return;
                            Line(new Point(x, pen.Y));
                            break;
                        }
                        case 'V':
                        {
                            double y = Number() + origin.Y;
                            if (!complete) return;
                            Line(new Point(pen.X, y));
                            break;
                        }
                        case 'C':
                        case 'S':
                        {
                            Point first = kind == 'C' ? Pair() : previous == 'C' ? pen * 2 - control : pen;
                            Point second = Pair(), end = Pair();
                            if (!complete) return;
                            Cubic(first, second, end);
                            control = second;
                            kind = 'C';
                            break;
                        }
                        case 'Q':
                        case 'T':
                        {
                            Point middle = kind == 'Q' ? Pair() : previous == 'Q' ? pen * 2 - control : pen;
                            Point end = Pair();
                            if (!complete) return;
                            Quadratic(middle, end);
                            control = middle;
                            kind = 'Q';
                            break;
                        }
                        case 'A':
                        {
                            double rx = Number(), ry = Number(), rotation = Number();
                            if (!scanner.TryFlag(out bool large) || !scanner.TryFlag(out bool sweep)) return;
                            Point end = Pair();
                            if (!complete) return;
                            Arc(rx, ry, rotation, large, sweep, end);
                            break;
                        }
                        default:
                            return;
                    }
                    previous = kind;
                }
            }
        }

        // ---------------------------------------------------------------- Text parsing

        private sealed class Scanner
        {
            private readonly string text;
            private int at;

            public Scanner(string text) => this.text = text;

            public bool More()
            {
                while (at < text.Length && (char.IsWhiteSpace(text[at]) || text[at] == ',')) at++;
                return at < text.Length;
            }

            public bool TryCommand(out char command)
            {
                command = More() ? text[at] : '\0';
                if (!char.IsLetter(command)) return false;
                at++;
                return true;
            }

            // Arc flags may be written without separators, as in "a1 1 0 0110 10".
            public bool TryFlag(out bool flag)
            {
                flag = More() && text[at] == '1';
                if (at >= text.Length || text[at] != '0' && text[at] != '1') return false;
                at++;
                return true;
            }

            public bool TryNumber(out double value)
            {
                value = 0;
                if (!More()) return false;
                int end = at;
                if (text[end] == '+' || text[end] == '-') end++;
                while (end < text.Length && IsDigit(text[end])) end++;
                if (end < text.Length && text[end] == '.')
                {
                    end++;
                    while (end < text.Length && IsDigit(text[end])) end++;
                }
                if (end < text.Length && (text[end] == 'e' || text[end] == 'E'))
                {
                    int exponent = end + 1;
                    if (exponent < text.Length && (text[exponent] == '+' || text[exponent] == '-')) exponent++;
                    if (exponent < text.Length && IsDigit(text[exponent]))
                    {
                        while (exponent < text.Length && IsDigit(text[exponent])) exponent++;
                        end = exponent;
                    }
                }
                if (!double.TryParse(text.Substring(at, end - at), NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return false;
                at = end;
                return true;
            }

            private static bool IsDigit(char value) => value >= '0' && value <= '9';
        }

        private static List<double> Numbers(string text)
        {
            var numbers = new List<double>();
            var scanner = new Scanner(text ?? "");
            while (scanner.TryNumber(out double number)) numbers.Add(number);
            return numbers;
        }

        private double Coordinate(XElement element, string name, double whole) => Length((string)element.Attribute(name), whole, 0);

        private static double Length(string text, double whole, double fallback)
        {
            if (string.IsNullOrWhiteSpace(text)) return fallback;
            var match = Regex.Match(text.Trim(), @"^([-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?)\s*(%|[a-z]*)$");
            if (!match.Success) return fallback;
            double value = double.Parse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture);
            switch (match.Groups[2].Value)
            {
                case "%": return value * whole / 100;
                case "in": return value * 96;
                case "cm": return value * 96 / 2.54;
                case "mm": return value * 96 / 25.4;
                case "pt": return value * 96 / 72;
                case "pc": return value * 16;
                case "em": case "rem": return value * 16;
                default: return value;
            }
        }

        private static Matrix ReadTransform(string text)
        {
            var result = Matrix.Identity;
            if (string.IsNullOrEmpty(text)) return result;
            foreach (Match match in Regex.Matches(text, @"(\w+)\s*\(([^)]*)\)"))
            {
                var n = Numbers(match.Groups[2].Value);
                double At(int index, double fallback) => index < n.Count ? n[index] : fallback;
                double angle = At(0, 0) * Math.PI / 180;
                switch (match.Groups[1].Value)
                {
                    case "matrix" when n.Count == 6:
                        result *= new Matrix { A = n[0], B = n[1], C = n[2], D = n[3], E = n[4], F = n[5] };
                        break;
                    case "translate":
                        result *= new Matrix { A = 1, D = 1, E = At(0, 0), F = At(1, 0) };
                        break;
                    case "scale":
                        result *= new Matrix { A = At(0, 1), D = At(1, At(0, 1)) };
                        break;
                    case "rotate":
                        double cos = Math.Cos(angle), sin = Math.Sin(angle), x = At(1, 0), y = At(2, 0);
                        result *= new Matrix { A = cos, B = sin, C = -sin, D = cos, E = x - cos * x + sin * y, F = y - sin * x - cos * y };
                        break;
                    case "skewX":
                        result *= new Matrix { A = 1, D = 1, C = Math.Tan(angle) };
                        break;
                    case "skewY":
                        result *= new Matrix { A = 1, D = 1, B = Math.Tan(angle) };
                        break;
                }
            }
            return result;
        }
    }
}
