using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace TarStamp
{
    internal static class Artwork
    {
        internal static GraphicsPath Round(RectangleF r, float radius)
        {
            float d = radius * 2;
            GraphicsPath p = new GraphicsPath();
            p.AddArc(r.Left, r.Top, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Top, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        internal static void Logo(Graphics g, float x, float y, float size)
        {
            GraphicsState save = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TranslateTransform(x, y);
            g.ScaleTransform(size / 64, size / 64);
            Color ink = Color.FromArgb(21, 47, 65);
            using (SolidBrush navy = new SolidBrush(ink))
            using (SolidBrush mint = new SolidBrush(Color.FromArgb(98, 228, 197)))
            using (SolidBrush shade = new SolidBrush(Color.FromArgb(42, 171, 153)))
            using (GraphicsPath back = Round(new RectangleF(1, 1, 62, 62), 15))
            using (GraphicsPath folder = Round(new RectangleF(10, 23, 44, 25), 4))
            using (Pen hands = new Pen(ink, 2.7f))
            {
                g.FillPath(navy, back);
                g.FillPolygon(shade, new Point[] { new Point(11, 26), new Point(11, 16),
                    new Point(25, 16), new Point(30, 21), new Point(52, 21), new Point(52, 30) });
                g.FillPath(mint, folder);
                g.FillEllipse(navy, 29, 26, 29, 29);
                g.FillEllipse(Brushes.White, 32, 29, 23, 23);
                hands.StartCap = hands.EndCap = LineCap.Round;
                g.DrawLines(hands, new PointF[] { new PointF(43.5f, 34), new PointF(43.5f, 41), new PointF(49, 44) });
            }
            g.Restore(save);
        }

#if ICON_BUILD
        public static void Main(string[] args)
        {
            int[] sizes = { 16, 24, 32, 48, 64, 128, 256 };
            using (BinaryWriter output = new BinaryWriter(File.Create(args[0])))
            {
                output.Write((short)0);
                output.Write((short)1);
                output.Write((short)sizes.Length);
                int pos = 6 + sizes.Length * 16;
                foreach (int size in sizes)
                using (Bitmap bitmap = new Bitmap(size, size))
                using (Graphics g = Graphics.FromImage(bitmap))
                using (MemoryStream data = new MemoryStream())
                {
                    Logo(g, 0, 0, size);
                    bitmap.Save(data, ImageFormat.Png);
                    output.Write((byte)(size % 256));
                    output.Write((byte)(size % 256));
                    output.Write((short)0);
                    output.Write((short)1);
                    output.Write((short)32);
                    output.Write((int)data.Length);
                    output.Write(pos);
                    long next = output.BaseStream.Position;
                    output.BaseStream.Position = pos;
                    output.Write(data.ToArray());
                    pos += (int)data.Length;
                    output.BaseStream.Position = next;
                }
            }
        }
#endif
    }
}
