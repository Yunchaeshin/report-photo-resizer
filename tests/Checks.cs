using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ReportPhoto;
using Microsoft.Win32;
using System.Security.Cryptography;
using System.Text;

class Checks
{
    static int passed;
    static readonly string Root = Path.Combine(Path.GetTempPath(), "ReportPhoto-" + Guid.NewGuid().ToString("N"));
    static string FileAt(string name) { return Path.Combine(Root, name); }
    static readonly string Folder = FileAt(Photo.Subfolder);
    static readonly CancellationToken Run = CancellationToken.None;

    static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception("FAIL " + message);
        Console.WriteLine("PASS " + message);
        passed++;
    }

    static void Write(BitmapEncoder encoder, BitmapSource source, string path, BitmapMetadata meta = null)
    {
        encoder.Frames.Add(BitmapFrame.Create(source, null, meta, null));
        using (var file = File.Create(path)) encoder.Save(file);
    }

    static string Jpeg(string name, int w, int h, ushort angle)
    {
        var rng = new Random(299);
        var bytes = new byte[w * h * 3];
        for (int y = 0, i = 0; y < h; y++)
        for (int x = 0; x < w; x++, i += 3)
        {
            int noise = rng.Next(58);
            bytes[i] = (byte)(noise + x * 180 / w);
            bytes[i+1] = (byte)(noise + y * 175 / h);
            bytes[i+2] = (byte)(noise + 87);
        }
        var meta = new BitmapMetadata("jpg");
        meta.SetQuery("/app1/ifd/{ushort=274}", angle);
        var frame = BitmapSource.Create(w, h, 96, 96, PixelFormats.Rgb24, null, bytes, w * 3);
        string path = FileAt(name);
        Write(new JpegBitmapEncoder { QualityLevel = 97 }, frame, path, meta);
        return path;
    }

    static Color PointAt(BitmapSource frame, double x, double y)
    {
        var sample = new byte[3];
        frame.CopyPixels(new Int32Rect((int)(frame.PixelWidth * x), (int)(frame.PixelHeight * y), 1, 1), sample, 3, 0);
        return Color.FromRgb(sample[2], sample[1], sample[0]);
    }

    static void CheckPhoto()
    {
        string input = Jpeg("현장 사진 (가).JPG", 4032, 3024, 6);
        byte[] first = File.ReadAllBytes(input);
        var result = Photo.Save(input, Folder, 500, Run);
        var saved = Photo.Preview(result.Path, 5000);
        Console.WriteLine("{0:N0} -> {1:N0} bytes, {2} x {3}", result.Before, result.After, result.Width, result.Height);
        Check(result.Before > 500000 && result.After <= 500000 && result.After > 200000 &&
            new FileInfo(result.Path).Length == result.After, "500 KB byte limit");
        Check(first.SequenceEqual(File.ReadAllBytes(input)), "source bytes unchanged");
        Check(saved.PixelWidth == result.Width && saved.PixelHeight == result.Height &&
            Math.Abs(result.Width * 4 - result.Height * 3) <= 4, "portrait aspect ratio");
        Check(PointAt(saved, .1, .1).G > 130 && PointAt(saved, .9, .1).R < 100, "rotation 6");
        var second = Photo.Save(input, Folder, 300, Run);
        Check(second.Path != result.Path && second.After <= 300000 &&
            File.Exists(result.Path), "duplicate names and 300 KB custom limit");
        var small = Photo.Save(result.Path, Folder, 500, Run);
        Check(small.Copied && small.Path != result.Path &&
            File.ReadAllBytes(result.Path).SequenceEqual(File.ReadAllBytes(small.Path)), "lossless small JPEG, same folder");
        foreach (ushort o in Enumerable.Range(1, 8).Select(n => (ushort)n))
        {
            string image = Jpeg("test-" + o + ".jpg", 640, 480, o);
            var output = Photo.Save(image, Folder, 10, Run);
            var check = Photo.Preview(output.Path, 800);
            Color topLeft = PointAt(check, .08, .08);
            Color topRight = PointAt(check, .92, .08);
            bool flipX = new[] { 2, 3, 7, 8 }.Contains((int)o);
            bool flipY = new[] { 3, 4, 6, 7 }.Contains((int)o);
            Check(output.After <= 10000 && (check.PixelWidth < check.PixelHeight) == (o >= 5)
                && (topLeft.R > 118) == flipX && (topLeft.G > 118) == flipY &&
                (topRight.R > 118) == (o < 5 ? !flipX : flipX) &&
                (topRight.G > 118) == (o < 5 ? flipY : !flipY), "EXIF orientation " + o);
        }
        var alpha = BitmapSource.Create(60, 40, 96, 96, PixelFormats.Bgra32, null, new byte[60 * 40 * 4], 60 * 4);
        var pngPath = FileAt("사진.png");
        Write(new PngBitmapEncoder(), alpha, pngPath);
        var transparent = Photo.Save(pngPath, Folder, 500, Run);
        var white = Photo.Preview(transparent.Path, 100);
        Check(white.PixelWidth == 60 && white.PixelHeight == 40 && PointAt(white, .5, .5).B > 248,
            "transparent PNG to white JPG, no enlargement");
        foreach (var encoder in new BitmapEncoder[] {new BmpBitmapEncoder(), new TiffBitmapEncoder()})
        {
            var other = FileAt("사진" + encoder.CodecInfo.FileExtensions.Split(',')[0]);
            Write(encoder, white, other);
            var test = Photo.Save(other, Folder, 500, Run);
            Check(File.Exists(test.Path) && test.Path != transparent.Path && test.After <= 500000, "import " + Path.GetExtension(other));
        }
        bool cancelled = false;
        try { Photo.Save(input, Folder, 500, new CancellationToken(true)); }
        catch (OperationCanceledException) { cancelled = true; }
        Check(cancelled, "honor cancellation");
        var bad = FileAt("손상.jpg");
        File.WriteAllText(bad, "not a jpeg");
        bool error = false;
        try { Photo.Save(bad, Folder, 500, Run); }
        catch (Exception) { error = true; }
        Check(error && !File.Exists(Path.Combine(Folder, "손상.jpg")), "unreadable input");
        Check(Directory.GetFiles(Folder, "*.tmp").Length == 0, "no temporary files left behind");
        Check(Photo.Supports("a.JPeG") && !Photo.Supports("a.jp") && !Photo.Supports("file.exe"), "extension filter");
        var page = BitmapFrame.Create(white);
        var multi = new TiffBitmapEncoder();
        multi.Frames.Add(page);
        multi.Frames.Add(page);
        using (var file = File.Create(FileAt("multi.tif"))) multi.Save(file);
        bool multiRefused = false;
        try { Photo.Save(FileAt("multi.tif"), Folder, 500, Run); }
        catch (InvalidDataException) { multiRefused = true; }
        Check(multiRefused && !File.Exists(Path.Combine(Folder, "multi.jpg")), "no silent multi-page TIFF truncation");
        var parallel = new SavedPhoto[4];
        Parallel.For(0, parallel.Length, n => parallel[n] = Photo.Save(small.Path, Folder, 500, Run));
        Check(parallel.Select(p => p.Path).Distinct().Count() == 4 &&
            parallel.All(p => File.Exists(p.Path)), "simultaneous writes use distinct names");
        var exact = FileAt("boundary.jpg");
        File.Copy(small.Path, exact);
        using (var file = File.OpenWrite(exact)) file.SetLength(500000);
        Check(Photo.Save(exact, Folder, 500, Run).Copied, "exact 500,000 byte boundary");
        using (var file = File.OpenWrite(exact)) file.SetLength(500001);
        var above = Photo.Save(exact, Folder, 500, Run);
        Check(!above.Copied && above.After <= 500000, "one byte above boundary");
    }

    static void Snapshot(Desk desk, string file, int w = 882, int h = 671)
    {
        var page = desk.Find<Grid>("Page");
        desk.Window.Width = w + 16;
        desk.Window.Height = h + 39;
        desk.Window.UpdateLayout();
        desk.Window.UpdateLayout();
        w = (int)(page.ActualWidth + page.Margin.Left + page.Margin.Right);
        h = (int)(page.ActualHeight + page.Margin.Top + page.Margin.Bottom);
        var button = desk.Find<Button>("Start");
        Point corner = button.TranslatePoint(new Point(button.ActualWidth, button.ActualHeight), page);
        var area = desk.Find<Grid>("DropArea");
        var types = desk.Find<TextBlock>("Formats");
        if (area.IsVisible && types.TranslatePoint(new Point(0, types.ActualHeight), area).Y > area.ActualHeight - 12)
            throw new Exception("Missing margin in drag area");
        Check(corner.X <= page.ActualWidth + 1 && corner.Y <= page.ActualHeight + 1 &&
            page.DesiredSize.Height <= h + 1 && button.ActualWidth >= 170, "layout " + file + " " + w + "x" + h);
        var target = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        var canvas = new DrawingVisual();
        using (var dc = canvas.RenderOpen())
        {
            dc.DrawRectangle(desk.Window.Background, null, new Rect(0, 0, w, h));
        }
        target.Render(canvas);
        target.Render(page);
        Write(new PngBitmapEncoder(), target, "build/" + file + ".png");
    }

    static void Refuses(Action action, string message)
    {
        bool rejected = false;
        try { action(); }
        catch (InvalidDataException) { rejected = true; }
        catch (CryptographicException) { rejected = true; }
        Check(rejected, message);
    }

    static void CheckUpdates()
    {
        var binary = File.ReadAllBytes(typeof(Photo).Assembly.Location);
        var dir = FileAt("업데이트 확인");
        var older = new Version(1, 2, 0);
        byte[] manifest;
        using (var rsa = new RSACryptoServiceProvider(2048, new CspParameters(24) { Flags = CspProviderFlags.CreateEphemeralKey }))
        using (var sha = SHA256.Create())
        {
            var info = new UpdateInfo { Number = Updates.Current.ToString(), Size = binary.Length,
                Hash = BitConverter.ToString(sha.ComputeHash(binary)).Replace("-", "") };
            info.Signature = Convert.ToBase64String(rsa.SignData(info.Payload(), "SHA256"));
            using (var buffer = new MemoryStream())
            {
                new System.Runtime.Serialization.Json.DataContractJsonSerializer(typeof(UpdateInfo)).WriteObject(buffer, info);
                manifest = buffer.ToArray();
            }
            string pub = rsa.ToXmlString(false);
            byte[] asset = binary;
            int downloads = 0;
            Func<string,int,byte[]> fetch = (url,limit) => {
                if (url.EndsWith("/latest/download/update.json")) return manifest;
                if (!url.EndsWith("/download/v" + info.Number + "/ReportPhoto.exe")) throw new Exception("Unexpected URL");
                downloads++;
                return asset;
            };
            var app = new Updates(dir, older, pub, fetch);
            var current = new Updates(dir, Updates.Current, pub, fetch);
            var ahead = new Updates(dir, new Version(8,0,0), pub, fetch);
            Check(current.Check() == Updates.Current && ahead.Check() > Updates.Current && downloads == 0, "no same-version or downgrade install");
            Refuses(() => new Updates(dir,older,Updates.PinnedKey(),fetch).Check(), "reject foreign signing key");
            Refuses(() => app.VerifyManifest(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(manifest)
                .Replace(info.Number, "7.0.0"))), "reject tampered version");
            Refuses(() => app.VerifyManifest(new byte[9000]), "reject oversized metadata");
            asset = (byte[])binary.Clone();
            asset[30] ^= 1;
            Refuses(() => app.Check(), "reject tampered download");
            asset = new byte[10];
            Refuses(() => app.Check(), "reject incomplete download");
            Check(!Directory.Exists(dir), "invalid update leaves no cache");
            asset = binary;
            Check(app.Check() == Updates.Current, "stage verified update");
            UpdateInfo found;
            string path = app.FindNewer(out found);
            Check(found.Version == Updates.Current && File.ReadAllBytes(path).SequenceEqual(binary), "next launch sees verified cache");
            Check(current.FindNewer(out found) == null, "updated app does not launch itself");
            int count = downloads;
            app.Check();
            Check(count == downloads, "no repeat download");
            File.WriteAllText(path, "bad bytes");
            Check(app.FindNewer(out found) == null, "reject local corruption and keep bundled app");
            app.Check();
            Check(app.FindNewer(out found) != null, "repair corrupted cache");
            var offline = new Updates(dir, older, pub, (url, size) => {throw new System.Net.WebException();});
            Check(offline.FindNewer(out found) != null, "offline launch of verified cached update");
        }
        Check(!Updates.Trusted(new Uri("http://github.com/" + Updates.Repository + "/releases/")) &&
            !Updates.Trusted(new Uri("https://github.com.example.org/x")) &&
            !Updates.Trusted(new Uri("https://github.com/another/repo/releases/")) &&
            Updates.Trusted(new Uri("https://release-assets.githubusercontent.com/x")), "constrain HTTPS redirects");
    }

    static void VerifyPublishedRelease()
    {
        var service = new Updates(FileAt("공개 배포 확인"), new Version(1,2,0), Updates.PinnedKey(), Updates.Download);
        Check(service.Check() == Updates.Current, "live release signature and version");
        UpdateInfo found;
        var path = service.FindNewer(out found);
        Check(File.ReadAllBytes(path).SequenceEqual(File.ReadAllBytes(typeof(Photo).Assembly.Location)), "live release matches tested executable");
    }

    static void CheckExplorerMenu()
    {
        // Never use real file associations during the repeatable test.
        string temp = @"Software\ReportPhoto.Tests." + Guid.NewGuid().ToString("N");
        const string verb = "ReportPhoto.ResizeImage";
        try
        {
            using (var root = Registry.CurrentUser.CreateSubKey(temp))
            {
                using (var ext = root.CreateSubKey(".jpg")) ext.SetValue("", "Existing.Viewer");
                using (var choices = root.CreateSubKey(@".jpg\OpenWithProgids")) choices.SetValue("Existing.Viewer", "");
                ExplorerMenu.Configure(root, true);
                ExplorerMenu.Configure(root, true);
                string expected = "\"" + typeof(Photo).Assembly.Location + "\" \"%1\"";
                foreach (var filter in Photo.Formats.Split(';'))
                {
                    string ext = filter.Substring(1);
                    using (var options = root.OpenSubKey(ext + @"\OpenWithProgids"))
                    using (var command = root.OpenSubKey(@"SystemFileAssociations\" + ext + @"\shell\" + verb + @"\command"))
                        if (options.GetValue(verb) == null || (string)command.GetValue("") != expected)
                            throw new Exception("Bad registration for " + ext);
                }
                Check(root.OpenSubKey(@"SystemFileAssociations\.pdf") == null, "only supported extensions and quoted arguments");
                ExplorerMenu.Configure(root, false);
                using (var ext = root.OpenSubKey(".jpg"))
                using (var choices = root.OpenSubKey(@".jpg\OpenWithProgids"))
                    Check((string)ext.GetValue("") == "Existing.Viewer" && choices.GetValue("Existing.Viewer") != null &&
                        choices.GetValue(verb) == null && root.OpenSubKey(verb) == null, "menu removal preserves default and other apps");
            }
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(temp, false); }
    }

    static async Task CheckWindow(bool large)
    {
        string response = null;
        int prompts = 0;
        var desk = new Desk(() => { prompts++; return response; });
        desk.Window.ShowActivated = false;
        desk.Window.ShowInTaskbar = false;
        desk.Window.Opacity = 0;
        desk.Window.WindowStartupLocation = WindowStartupLocation.Manual;
        desk.Window.Left = -20000;
        desk.Window.Show();
        var limit = desk.Find<TextBox>("Limit");
        var action = desk.Find<Button>("Start");
        Check(limit.Text == "500" && !action.IsEnabled, "startup default");
        Snapshot(desk, "empty");
        Snapshot(desk, "empty-small", 732, 555);
        string named = FileAt("현장 사진 (가).JPG");
        string tiny = FileAt("사진.png");
        string other = FileAt("test-1.jpg");
        desk.Enqueue(new[] { named });
        desk.Enqueue(new[] { other, tiny, named });
        for(int i=0; i < 50 && desk.Items.Count != 3; i++) await Task.Delay(50);
        Check(desk.Items.Count == 3 && desk.Items.All(i => i.Result == null) && prompts == 0, "Explorer sends only queue files, no automatic writes");
        desk.Find<Button>("Clear").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await desk.Add(new[] { named, tiny, named, other });
        Check(desk.Items.Count == 3 && desk.Plan.NeedsFolder && action.IsEnabled, "add, duplicate removal, default asks for folder");
        var filesBeforeCancel = Directory.GetFiles(Root, "*", SearchOption.AllDirectories).Length;
        await desk.ConvertAll();
        Check(prompts == 1 && desk.Items.All(i => i.Result == null) && !desk.ResultFolders().Any() &&
            filesBeforeCancel == Directory.GetFiles(Root, "*", SearchOption.AllDirectories).Length, "cancel save picker before writing");
        limit.Text = "0";
        Check(!action.IsEnabled, "invalid limit disabled");
        limit.Text = "500";
        response = FileAt("별도 저장");
        await Task.Delay(300);
        Snapshot(desk, "queue");
        await desk.ConvertAll();
        await Task.Delay(200);
        Check(desk.Items.All(i => i.Result != null && i.Result.After <= 500000 &&
            Path.GetDirectoryName(i.Result.Path) == response) && prompts == 2, "choose on save and use one folder");
        response = null;
        desk.Find<Button>("Change").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(desk.Plan.CustomFolder == FileAt("별도 저장") && desk.Items.All(i => i.Result != null), "cancel change keeps destination");
        Check(desk.Items.All(i => i.Thumb != null), "thumbnail rendering");
        Snapshot(desk, "saved");
        Snapshot(desk, "compact", 732, 521);
        await desk.Add(new[] { FileAt("손상.jpg"), FileAt("test-4.jpg") });
        await desk.ConvertAll();
        Check(desk.Items[3].Error != null && desk.Items[4].Result != null &&
            Directory.GetFiles(desk.Plan.CustomFolder).Length == 4, "mixed input: skip saved rows, isolate errors");
        Snapshot(desk, "mixed");
        limit.Text = "300";
        Check(desk.Items.All(i => i.Result == null), "changing limit resets pending items");
        desk.Find<Button>("Clear").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!action.IsEnabled && !desk.Items.Any() && desk.Plan.NeedsFolder, "clear queue resets custom folder");
        var first = Directory.CreateDirectory(FileAt("구역 A")).FullName;
        var second = Directory.CreateDirectory(FileAt("구역 B")).FullName;
        var sameNames = new[] { Path.Combine(first, "현장.jpg"), Path.Combine(second, "현장.jpg") };
        foreach (var f in sameNames) File.Copy(other, f);
        await desk.Add(sameNames);
        desk.Find<RadioButton>("Beside").IsChecked = true;
        Check(desk.Plan.Mode == Location.Beside && desk.Find<TextBlock>("Example").Text.EndsWith("현장 (2).jpg"), "same folder preview");
        await desk.ConvertAll();
        Check(desk.ResultFolders().Length == 2 && desk.Items.All(i =>
            i.Result.Path == Path.Combine(Path.GetDirectoryName(i.Source), "현장 (2).jpg") &&
            File.ReadAllBytes(other).SequenceEqual(File.ReadAllBytes(i.Source))), "beside each original with no overwrite");
        Check(desk.Items.All(i => i.OutputLabel == "→ 현장 (2).jpg"), "display saved name after collision");
        Check(desk.Find<TextBlock>("ActionText").Text == "결과 폴더 선택", "multiple output folders");
        await Task.Delay(150);
        Snapshot(desk, "beside");
        desk.Find<RadioButton>("Child").IsChecked = true;
        Check(desk.Plan.ChildName == Photo.Subfolder && desk.Items.All(i => i.Result == null), "switching to child");
        var child = desk.Find<TextBox>("ChildName");
        foreach (var invalid in new[] { "", "..", @"..\bad", "D:\\", "NUL", "com1.txt", "x:", ".", "end." })
        {
            child.Text = invalid;
            if (action.IsEnabled) throw new Exception("Invalid folder accepted " + invalid);
        }
        Check(!action.IsEnabled, "reject invalid or escaping child paths");
        child.Text = "제출용";
        desk.Find<RadioButton>("Prefix").IsChecked = true;
        var label = desk.Find<TextBox>("LabelText");
        label.Text = @"..\";
        Check(!action.IsEnabled, "reject path in file label");
        label.Text = "[보고서용]";
        Snapshot(desk, "subfolder");
        Snapshot(desk, "subfolder-compact", 732, 555);
        await desk.ConvertAll();
        Check(desk.ResultFolders().Length == 2 && desk.Items.All(i => i.Result.Path ==
            Path.Combine(Path.GetDirectoryName(i.Source), "제출용", "[보고서용]현장.jpg")), "child per source and prefix");
        desk.Find<RadioButton>("Custom").IsChecked = true;
        desk.Find<RadioButton>("Suffix").IsChecked = true;
        label.Text = "_축소";
        response = FileAt("한 곳에 모으기");
        desk.Find<Button>("Change").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(desk.Plan.CustomFolder == response && !Directory.Exists(response), "choose before conversion without side effects");
        int chosen = prompts;
        await desk.ConvertAll();
        Check(prompts == chosen && desk.ResultFolders().Single() == response &&
            desk.Items[0].Result.Path == Path.Combine(response, "현장_축소.jpg") &&
            desk.Items[1].Result.Path == Path.Combine(response, "현장_축소 (2).jpg"), "suffix and collision across different source folders");
        desk.Find<Button>("Clear").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        desk.Find<RadioButton>("Original").IsChecked = true;
        desk.Find<RadioButton>("Child").IsChecked = true;
        child.Text = Photo.Subfolder;
        await desk.Add(new[] { Folder });
        Check(desk.Items.Count == Directory.GetFiles(Folder).Length, "folder import");
        var running = desk.ConvertAll();
        action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await running;
        Check(!desk.Items.Any(i => i.Running) && desk.Items.Any(i => i.Result == null)
            && action.IsEnabled, "stop and restore actions");
        await desk.ConvertAll();
        Check(desk.Items.All(i => i.Result != null && i.Result.After <= 300000), "resume conversion");
        if (large)
        {
            desk.Find<Button>("Clear").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            limit.Text = "500";
            var batch = Directory.CreateDirectory(FileAt("100장 테스트")).FullName;
            string medium = Jpeg("medium.jpg", 1600, 1200, 1);
            for (int i = 1; i <= 100; ++i)
                File.Copy(i % 10 == 0 ? named : medium, Path.Combine(batch, "사진 " + i + ".jpg"));
            var timer = System.Diagnostics.Stopwatch.StartNew();
            await desk.Add(new[] {batch});
            await desk.ConvertAll();
            timer.Stop();
            var files = Directory.GetFiles(desk.ResultFolders().Single());
            Check(files.Length == 100 && files.All(f => f.EndsWith(".jpg") && new FileInfo(f).Length <= 500000)
                && desk.Items.All(i => i.Result != null && !i.Result.Copied), "100 photos, 100 valid sizes");
            Console.WriteLine("Batch: {0} bytes -> {1} bytes in {2:0.0}s, peak working set {3} MB",
                desk.Items.Sum(i => i.Bytes), desk.Items.Sum(i => i.Result.After), timer.Elapsed.TotalSeconds,
                System.Diagnostics.Process.GetCurrentProcess().PeakWorkingSet64 / 1000000);
        }
        desk.Window.Close();
    }

    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            Program.Configure();
            Directory.CreateDirectory(Root);
            if (args.Contains("-published")) { VerifyPublishedRelease(); return 0; }
            CheckPhoto();
            CheckUpdates();
            CheckExplorerMenu();
            Exception problem = null;
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Startup += async delegate
            {
                try { await CheckWindow(args.Contains("-batch")); }
                catch (Exception e) { problem = e; }
                finally { app.Shutdown(); }
            };
            app.Run();
            if (problem != null) { Console.WriteLine(problem); return 1; }
            Console.WriteLine("Passed: " + passed);
            return 0;
        }
        catch (Exception e) { Console.WriteLine(e); return 1; }
        finally
        {
            if (Directory.Exists(Root)) Directory.Delete(Root, true);
        }
    }
}
