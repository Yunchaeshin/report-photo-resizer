using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ReportPhoto
{
    public sealed class SavedPhoto
    {
        public readonly string Path;
        public readonly int Width, Height;
        public readonly long Before, After;
        public readonly bool Copied;

        public SavedPhoto(string path, int width, int height, long before, long after, bool copied)
        {
            Path = path;
            Width = width;
            Height = height;
            Before = before;
            After = after;
            Copied = copied;
        }
    }

    public static class Photo
    {
        public const int DefaultKB = 500;
        public const int MinKB = 10;
        public const int MaxKB = 50000;
        public const string Formats = "*.jpg;*.jpeg;*.jfif;*.png;*.bmp;*.tif;*.tiff;*.webp;*.heic;*.heif";
        public const string Subfolder = "보고서용";

        public static bool Supports(string path)
        {
            string ext = Path.GetExtension(path);
            return ext.Length > 1 && (";" + Formats + ";").IndexOf(";*" + ext + ";", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static BitmapFrame Decode(Stream stream, out bool isJpeg)
        {
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat |
                BitmapCreateOptions.IgnoreImageCache, BitmapCacheOption.None);
            isJpeg = decoder is JpegBitmapDecoder;
            if (decoder.Frames.Count != 1 && decoder is TiffBitmapDecoder)
                throw new InvalidDataException("여러 페이지인 TIFF는 한 장씩 분리해 주세요.");
            var frame = decoder.Frames[0];
            if ((long)frame.PixelWidth * frame.PixelHeight > 160000000)
                throw new InvalidDataException("사진이 너무 큽니다. 1억 6천만 화소까지 지원합니다.");
            return frame;
        }

        static int Orientation(BitmapFrame frame)
        {
            try
            {
                var tags = frame.Metadata as BitmapMetadata;
                if (tags != null)
                {
                    foreach (var key in new[] { "/app1/ifd/{ushort=274}", "/ifd/{ushort=274}",
                                                 "/eXIf/ifd/{ushort=274}" })
                    {
                        var value = tags.GetQuery(key);
                        if (value is ushort) return (ushort)value;
                        if (value is uint) return (int)(uint)value;
                    }
                }
            }
            catch (NotSupportedException) { }
            catch (ArgumentException) { }
            catch (FileFormatException) { }
            return 1;
        }

        static BitmapSource Upright(BitmapSource image, int orientation)
        {
            // EXIF includes four mirrored orientations as well as rotations.
            if (orientation == 2 || orientation == 4 || orientation == 5 || orientation == 7)
                image = new TransformedBitmap(image, new ScaleTransform(-1, 1));
            int angle = 0;
            switch (orientation)
            {
                case 3: case 4: angle = 180; break;
                case 6: case 7: angle = 90; break;
                case 5: case 8: angle = 270; break;
            }
            return angle == 0 ? image : new TransformedBitmap(image, new RotateTransform(angle));
        }

        static BitmapSource Scale(BitmapSource source, int edge)
        {
            int longest = Math.Max(source.PixelWidth, source.PixelHeight);
            if (longest <= edge) return source;
            double ratio = (double)edge / longest;
            double x = Math.Max(1, Math.Round(source.PixelWidth * ratio)) / source.PixelWidth;
            double y = Math.Max(1, Math.Round(source.PixelHeight * ratio)) / source.PixelHeight;
            return new TransformedBitmap(source, new ScaleTransform(x, y));
        }

        static BitmapSource Pixels(BitmapSource source)
        {
            // Materialize once to avoid decoding again for each quality trial.
            // Converting premultiplied alpha onto white keeps transparent edges clean.
            int w = source.PixelWidth, h = source.PixelHeight;
            var fmt = source.Format;
            bool opaque = fmt == PixelFormats.Bgr24 || fmt == PixelFormats.Rgb24 ||
                fmt == PixelFormats.Bgr32 || fmt == PixelFormats.Gray8 || fmt == PixelFormats.Cmyk32;
            PixelFormat target = opaque ? PixelFormats.Bgr24 : PixelFormats.Pbgra32;
            if (fmt != target) source = new FormatConvertedBitmap(source, target, null, 0);
            int stride = w * (opaque ? 3 : 4);
            byte[] data = new byte[stride * h];
            source.CopyPixels(data, stride, 0);
            if (!opaque)
            {
                for (int i = 0, j = 0; i < data.Length; i += 4, j += 3)
                {
                    int white = 255 - data[i + 3];
                    data[j] = (byte)Math.Min(255, white + data[i]);
                    data[j + 1] = (byte)Math.Min(255, white + data[i + 1]);
                    data[j + 2] = (byte)Math.Min(255, white + data[i + 2]);
                }
            }
            var result = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr24, null, data, w * 3);
            result.Freeze();
            return result;
        }

        public static BitmapSource Preview(string path, int edge)
        {
            using (var stream = File.OpenRead(path))
            {
                bool jpeg;
                var frame = Decode(stream, out jpeg);
                return Pixels(Upright(Scale(frame, edge), Orientation(frame)));
            }
        }

        static byte[] Encode(BitmapSource image, int quality, CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            var encoder = new JpegBitmapEncoder { QualityLevel = quality };
            encoder.Frames.Add(BitmapFrame.Create(image));
            using (var buffer = new MemoryStream())
            {
                encoder.Save(buffer);
                return buffer.ToArray();
            }
        }

        static byte[] Fit(BitmapSource original, long limit, CancellationToken stop, out int width, out int height)
        {
            // Preserve detail by reducing dimensions before using strong JPEG compression.
            // Each trial is encoded from pixels, never from a previous JPEG.
            int edge = Math.Max(original.PixelWidth, original.PixelHeight);
            for (int step = 0; ; step++)
            {
                stop.ThrowIfCancellationRequested();
                var image = Scale(original, edge);
                if (image != original) image = Pixels(image);
                width = image.PixelWidth;
                height = image.PixelHeight;
                const int floor = 84;
                byte[] best = Encode(image, floor, stop);
                if (best.Length <= limit)
                {
                    int low = floor + 1, high = 96;
                    while (low <= high)
                    {
                        int q = high == 96 && best.Length < limit * 0.50 ? high : (low + high) / 2;
                        byte[] trial = Encode(image, q, stop);
                        if (trial.Length <= limit)
                        {
                            best = trial;
                            low = q + 1;
                        }
                        else high = q - 1;
                    }
                    return best;
                }
                if (edge == 1) throw new InvalidDataException("용량 한도를 맞출 수 없습니다.");
                // Averaging sensor noise also reduces the number of bytes per
                // pixel. Use a gentler first reduction to keep lettering sharp.
                double shrink = Math.Min(0.95, 0.97 * Math.Pow((double)limit / best.Length, step == 0 ? 0.35 : 0.5));
                edge = Math.Max(1, (int)(edge * shrink));
            }
        }

        static string Publish(string folder, string stem, byte[] data, CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            Directory.CreateDirectory(folder);
            string temp = Path.Combine(folder, ".report-" + Guid.NewGuid().ToString("N") + ".tmp");
            var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                using (stream) stream.Write(data, 0, data.Length);
                for (int n = 1; ; n++)
                {
                    stop.ThrowIfCancellationRequested();
                    string file = Path.Combine(folder, stem + (n == 1 ? "" : " (" + n + ")") + ".jpg");
                    try
                    {
                        File.Move(temp, file);
                        return file;
                    }
                    catch (IOException)
                    {
                        if (!File.Exists(file) && !Directory.Exists(file)) throw;
                    }
                }
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        public static SavedPhoto Save(string path, string folder, int kb, CancellationToken stop)
        {
            return Save(path, folder, kb, stop, Path.GetFileNameWithoutExtension(path));
        }

        internal static SavedPhoto Save(string path, string folder, int kb, CancellationToken stop, string stem)
        {
            if (kb < MinKB || kb > MaxKB) throw new ArgumentOutOfRangeException("kb");
            if (!SavePlan.ValidName(stem + ".jpg"))
                throw new InvalidDataException("저장할 파일 이름이 너무 길거나 사용할 수 없는 이름입니다.");
            stop.ThrowIfCancellationRequested();
            long limit = kb * 1000L;
            byte[] data;
            int width, height;
            long before;
            bool copy;
            using (var stream = File.OpenRead(path))
            {
                before = stream.Length;
                bool jpeg;
                var frame = Decode(stream, out jpeg);
                int orientation = Orientation(frame);
                copy = jpeg && before <= limit;
                if (copy)
                {
                    bool swap = orientation >= 5 && orientation <= 8;
                    width = swap ? frame.PixelHeight : frame.PixelWidth;
                    height = swap ? frame.PixelWidth : frame.PixelHeight;
                    // Ensure a decodable image before reporting a successful copy.
                    Pixels(Scale(frame, 96));
                    stream.Position = 0;
                    using (var reader = new BinaryReader(stream))
                        data = reader.ReadBytes((int)before);
                }
                else
                {
                    int maxEdge = kb <= 1000 ? 4608 : 8192;
                    var source = Pixels(Upright(Scale(frame, maxEdge), orientation));
                    data = Fit(source, limit, stop, out width, out height);
                }
            }
            string dest = Publish(folder, stem, data, stop);
            return new SavedPhoto(dest, width, height, before, data.LongLength, copy);
        }
    }
}
