using System;
using System.IO;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;

// Render the same vector used in the window header at Windows icon sizes.
class Mark
{
    [STAThread]
    static void Main()
    {
        var mark = (FrameworkElement)XamlReader.Parse(File.ReadAllText("src/Mark.xaml"));
        int[] sizes = {16, 24, 32, 48, 64, 128, 256};
        using (var output = new BinaryWriter(File.Create("build/app.ico")))
        {
            output.Write((ushort)0);
            output.Write((ushort)1);
            output.Write((ushort)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            foreach (int size in sizes)
            {
                mark.Measure(new Size(size, size));
                mark.Arrange(new Rect(0, 0, size, size));
                var image = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
                image.Render(mark);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(image));
                using (var png = new MemoryStream())
                {
                    encoder.Save(png);
                    output.Write((byte)size);
                    output.Write((byte)size);
                    output.Write((ushort)0);
                    output.Write((ushort)1);
                    output.Write((ushort)32);
                    output.Write((int)png.Length);
                    output.Write(offset);
                    var next = output.BaseStream.Position;
                    output.BaseStream.Position = offset;
                    output.Write(png.ToArray());
                    output.BaseStream.Position = next;
                    offset += (int)png.Length;
                }
            }
        }
    }
}
