using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using Path = System.IO.Path;

[assembly: AssemblyTitle("보고서 사진 줄이기")]
[assembly: AssemblyProduct("보고서 사진 줄이기")]
[assembly: AssemblyVersion("1.3.0.0")]
[assembly: AssemblyFileVersion("1.3.0.0")]
[assembly: AssemblyInformationalVersion("1.3.0")]
[assembly: InternalsVisibleTo("Checks")]

namespace ReportPhoto
{
    internal static class Program
    {
        internal static void Configure()
        {
            System.Net.ServicePointManager.SecurityProtocol = System.Net.SecurityProtocolType.Tls12;
            AppContext.SetSwitch("Switch.System.IO.UseLegacyPathHandling", false);
            AppContext.SetSwitch("Switch.System.IO.BlockLongPaths", false);
        }

        [STAThread]
        static int Main(string[] paths)
        {
            Configure();
            if (paths.Length == 1 && (paths[0] == "--register-menu" || paths[0] == "--remove-menu"))
            {
                try { ExplorerMenu.Apply(paths[0] == "--register-menu"); return 0; }
                catch (Exception) { return 1; }
            }
            try
            {
                var updates = new Updates();
                if (updates.StartNewer(paths)) return 0;
                using (var inbox = new ExplorerInbox())
                {
                    if (inbox.Forward(paths)) return 0;
                    var app = new Application();
                    var desk = new Desk();
                    desk.StartUpdates(updates);
                    inbox.Listen(files => desk.Window.Dispatcher.BeginInvoke(new Action(() => desk.Enqueue(files))));
                    if (paths.Length > 0) desk.Enqueue(paths);
                    return app.Run(desk.Window);
                }
            }
            catch (Exception e)
            {
                MessageBox.Show("프로그램을 실행할 수 없습니다.\n" + e.GetBaseException().Message, "보고서 사진 줄이기",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return 1;
            }
        }
    }

    internal sealed class Desk
    {
        public readonly Window Window;
        public readonly ObservableCollection<QueueItem> Items = new ObservableCollection<QueueItem>();
        readonly HashSet<string> paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly ListBox list;
        readonly TextBox limit;
        readonly Button start;
        readonly TextBlock notice;
        readonly ProgressBar progress;
        CancellationTokenSource stop;
        CancellationTokenSource thumbnails;
        string custom;
        readonly Func<string> chooseDestination;
        readonly List<string> incoming = new List<string>();
        readonly DispatcherTimer collect = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        readonly DispatcherTimer recheck = new DispatcherTimer { Interval = TimeSpan.FromHours(6) };
        bool checking;
        int kb = Photo.DefaultKB;
        bool loading, closing;
        bool Busy { get { return loading || stop != null; } }
        public SavePlan Plan
        {
            get
            {
                var mode = Checked("Child") ? Location.Child : Checked("Beside") ? Location.Beside : Location.Custom;
                var naming = Checked("Prefix") ? Naming.Prefix : Checked("Suffix") ? Naming.Suffix : Naming.Original;
                return new SavePlan(mode, custom, Find<TextBox>("ChildName").Text, naming, Find<TextBox>("LabelText").Text);
            }
        }

        bool Checked(string name) { return Find<RadioButton>(name).IsChecked == true; }

        static object Load(string name)
        {
            using (var stream = typeof(Desk).Assembly.GetManifestResourceStream(name))
                return XamlReader.Load(stream);
        }

        public T Find<T>(string name) where T : FrameworkElement
        {
            return (T)Window.FindName(name);
        }

        static SolidColorBrush ColorBrush(string value)
        {
            return new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
        }

        public Desk(Func<string> picker = null)
        {
            Window = (Window)Load("Main.xaml");
            Window.Height = Math.Min(Window.Height, SystemParameters.WorkArea.Height - 12);
            Window.Width = Math.Min(Window.Width, SystemParameters.WorkArea.Width - 12);
            Find<ContentControl>("Logo").Content = Load("Mark.xaml");
            Find<Button>("Version").Content = "v" + Updates.Current;
            limit = Find<TextBox>("Limit");
            limit.Text = Photo.DefaultKB.ToString();
            list = Find<ListBox>("Queue");
            list.ItemsSource = Items;
            progress = Find<ProgressBar>("Progress");
            notice = Find<TextBlock>("Notice");
            start = Find<Button>("Start");
            collect.Tick += async delegate
            {
                if (Busy || !Window.IsEnabled) return;
                collect.Stop();
                if (closing) return;
                string[] files = incoming.ToArray();
                incoming.Clear();
                if (Window.WindowState == WindowState.Minimized) Window.WindowState = WindowState.Normal;
                Window.Activate();
                await Add(files);
            };
            Find<Button>("ExplorerSettings").Click += delegate
            {
                var menu = new ContextMenu { PlacementTarget = Find<Button>("ExplorerSettings"),
                    Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
                var register = new MenuItem { Header = ExplorerMenu.IsRegistered ?
                    "현재 실행 파일로 우클릭 메뉴 다시 등록" : "사진 우클릭 메뉴에 추가" };
                var remove = new MenuItem { Header = "사진 우클릭 메뉴에서 제거", IsEnabled = ExplorerMenu.IsRegistered };
                register.Click += delegate { RegisterMenu(true); };
                remove.Click += delegate { RegisterMenu(false); };
                menu.Items.Add(register);
                menu.Items.Add(remove);
                menu.IsOpen = true;
            };
            Find<Button>("AddFiles").Click += delegate { ChooseFiles(); };
            Find<Button>("AddFolder").Click += async delegate
            {
                var folder = Pick("사진을 가져올 폴더 선택", "폴더 추가");
                if (folder != null) await Add(new[] { folder });
            };
            Find<Grid>("DropArea").MouseLeftButtonUp += delegate { ChooseFiles(); };
            Find<Grid>("DropArea").SizeChanged += (s, e) =>
                Find<Viewbox>("Artwork").Height = Math.Max(46, Math.Min(112, e.NewSize.Height - 148));
            chooseDestination = picker ?? (() => Pick("JPG 사본을 저장할 폴더 선택", "폴더 선택"));
            Find<Button>("Change").Click += delegate { ChooseDestination(); };
            Find<TextBox>("ChildName").Text = Photo.Subfolder;
            foreach (var name in new[] { "Custom", "Beside", "Child", "Original", "Prefix", "Suffix" })
                Find<RadioButton>(name).Checked += delegate { OptionsChanged(); };
            foreach (var name in new[] { "ChildName", "LabelText" })
                Find<TextBox>(name).TextChanged += delegate { OptionsChanged(); };
            Find<Button>("Clear").Click += delegate { Clear(); };
            Find<Button>("Minus").Click += delegate { Adjust(-100); };
            Find<Button>("Plus").Click += delegate { Adjust(100); };
            Find<Button>("Open").Click += delegate { OpenFolder(); };
            limit.TextChanged += delegate { Update(); };
            limit.PreviewTextInput += (s, e) => { e.Handled = e.Text.Any(c => c < '0' || c > '9'); };
            limit.GotKeyboardFocus += delegate { limit.SelectAll(); };
            limit.PreviewMouseLeftButtonDown += (s,e) =>
            {
                if (!limit.IsKeyboardFocusWithin) { e.Handled = true; limit.Focus(); }
            };
            limit.KeyDown += (s,e) => { if (e.Key == Key.Enter && start.IsEnabled) start.Focus(); };
            list.AddHandler(Button.ClickEvent, new RoutedEventHandler(RemoveClicked));
            list.PreviewKeyDown += (s,e) =>
            {
                if (e.Key != Key.Delete || Busy) return;
                e.Handled = true;
                Remove(list.SelectedItems.Cast<QueueItem>().ToList());
            };
            list.MouseDoubleClick += (s,e) =>
            {
                var row = (e.OriginalSource as FrameworkElement);
                var item = row == null ? null : row.DataContext as QueueItem;
                if (item != null && item.Error != null)
                    MessageBox.Show(Window, item.Detail, "사진을 저장하지 못했습니다", MessageBoxButton.OK, MessageBoxImage.Information);
                else if (item != null && item.Result != null && !Busy)
                    OpenPath(Path.GetDirectoryName(item.Result.Path));
            };
            start.Click += async delegate
            {
                if (stop != null) { stop.Cancel(); start.IsEnabled = false; Say("현재 작업을 중지하는 중입니다."); }
                else if (Items.Count > 0 && Items.All(i => i.Result != null)) OpenFolder();
                else await ConvertAll();
            };
            Window.PreviewKeyDown += (s,e) =>
            {
                if (!Busy && e.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control)
                {
                    e.Handled = true;
                    ChooseFiles();
                }
            };
            Window.PreviewDragOver += DragOver;
            Window.PreviewDragLeave += delegate { Show("Highlight", false); };
            Window.PreviewDrop += async (s,e) =>
            {
                e.Handled = true;
                Show("Highlight", false);
                if (!Busy && e.Data.GetDataPresent(DataFormats.FileDrop))
                    await Add((string[])e.Data.GetData(DataFormats.FileDrop));
            };
            Window.Closing += (s,e) =>
            {
                closing = true;
                collect.Stop();
                recheck.Stop();
                StopThumbnails();
                if (Busy)
                {
                    e.Cancel = true;
                    if (stop != null) stop.Cancel();
                }
            };
            Update();
        }

        public void StartUpdates(Updates updates)
        {
            var button = Find<Button>("Version");
            button.Click += async delegate { await CheckUpdates(updates, true); };
            Window.Loaded += async delegate
            {
                recheck.Start();
                await CheckUpdates(updates, false);
            };
            recheck.Tick += async delegate { await CheckUpdates(updates, false); };
        }

        async Task CheckUpdates(Updates updates, bool manual)
        {
            if (checking || closing) return;
            checking = true;
            var button = Find<Button>("Version");
            button.ToolTip = "GitHub에서 최신 버전을 확인하고 있습니다.";
            string message;
            bool ready = false;
            try
            {
                var found = await Task.Run(() => updates.Check());
                ready = found > Updates.Current;
                message = ready ? "v" + found + " 다운로드와 서명 확인을 마쳤습니다.\n다음에 앱을 열면 자동으로 적용합니다."
                    : "현재 최신 버전(v" + Updates.Current + ")입니다.";
            }
            catch (Exception)
            {
                message = "업데이트를 확인하지 못했습니다. 현재 버전은 계속 사용할 수 있습니다.";
            }
            finally { checking = false; }
            if (closing) return;
            button.ToolTip = message + "\n클릭해서 다시 확인";
            if (ready)
            {
                button.Content = "새 버전 ↓";
                button.Foreground = ColorBrush("#087969");
                if (!Busy && Items.Count == 0) Say("다음에 앱을 열면 업데이트가 자동 적용됩니다.", false, true);
            }
            if (manual) MessageBox.Show(Window, message, "업데이트 확인", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        public void Enqueue(string[] paths)
        {
            if (closing) return;
            incoming.AddRange(paths);
            collect.Stop();
            collect.Start();
        }

        void RegisterMenu(bool enable)
        {
            try
            {
                ExplorerMenu.Apply(enable);
                Say(enable ? "사진 우클릭 메뉴에 추가했습니다. ‘더 많은 옵션 표시’에서 확인하세요." :
                    "사진 우클릭 메뉴에서 제거했습니다.", false, true);
            }
            catch (Exception e) { Say("우클릭 메뉴 설정을 변경하지 못했습니다. " + e.Message, true); }
        }

        void DragOver(object sender, DragEventArgs e)
        {
            bool accept = !Busy && e.Data.GetDataPresent(DataFormats.FileDrop);
            e.Effects = accept ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
            Show("Highlight", accept);
        }

        string Pick(string title, string confirm)
        {
            try { return FolderPicker.Choose(Window, title, confirm); }
            catch (COMException) { Say("폴더 선택 창을 열지 못했습니다. 다시 시도해 주세요.", true); return null; }
        }

        async void ChooseFiles()
        {
            if (Busy) return;
            var dialog = new OpenFileDialog
            {
                Title = "보고서에 넣을 사진 선택", Filter = "사진 파일|" + Photo.Formats,
                CheckFileExists = true, Multiselect = true
            };
            try { if (dialog.ShowDialog(Window) == true) await Add(dialog.FileNames); }
            catch (Exception e) { Say("사진을 열 수 없습니다. " + e.Message, true); }
        }

        void Show(string name, bool visible)
        {
            Find<FrameworkElement>(name).Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        }

        void Say(string text, bool error = false, bool success = false)
        {
            notice.Text = text;
            notice.ToolTip = text;
            notice.Foreground = ColorBrush(error ? "#AC412D" : success ? "#066C5C" : "#425D69");
            notice.FontWeight = success ? FontWeights.Bold : FontWeights.Normal;
            Show("Shield", !error && !Busy);
        }

        public string[] ResultFolders()
        {
            return Items.Where(i => i.Result != null).Select(i => Path.GetDirectoryName(i.Result.Path))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        void OpenFolder()
        {
            var folders = ResultFolders();
            if (folders.Length == 1) { OpenPath(folders[0]); return; }
            if (folders.Length == 0) return;
            var menu = new ContextMenu { PlacementTarget = Find<Button>("Open").IsVisible ? Find<Button>("Open") : start };
            foreach (string folder in folders)
            {
                var entry = new MenuItem { Header = new TextBlock { Text = folder, MaxWidth = 560,
                    TextTrimming = TextTrimming.CharacterEllipsis }, ToolTip = folder };
                entry.Click += delegate { OpenPath(folder); };
                menu.Items.Add(entry);
            }
            menu.IsOpen = true;
        }

        void OpenPath(string folder)
        {
            try
            {
                if (!Directory.Exists(folder)) { Say("저장 폴더가 이동되었거나 삭제되었습니다.", true); return; }
                Process.Start(new ProcessStartInfo { FileName = folder, UseShellExecute = true, Verb = "open" });
            }
            catch (Exception e) { Say("폴더를 열 수 없습니다. " + e.Message, true); }
        }

        void Adjust(int delta)
        {
            int value;
            if (!int.TryParse(limit.Text, out value)) value = Photo.DefaultKB;
            limit.Text = Math.Max(Photo.MinKB, Math.Min(Photo.MaxKB, value + delta)).ToString();
        }

        void Update()
        {
            bool any = Items.Count != 0;
            int value;
            bool valid = int.TryParse(limit.Text, out value) && value >= Photo.MinKB && value <= Photo.MaxKB;
            if (valid && value != kb)
            {
                kb = value;
                ResetResults();
            }
            bool done = any && Items.All(i => i.Result != null);
            bool partial = !done && Items.Any(i => i.Result != null);
            bool failures = Items.Any(i => i.Error != null);
            Show("QueueCard", any);
            Show("DropArea", !any);
            Show("Open", partial && !Busy);
            Show("Progress", Busy);
            Find<StackPanel>("AddButtons").IsEnabled = !Busy;
            Find<Border>("Settings").IsEnabled = !Busy;
            Find<Button>("Clear").IsEnabled = !Busy;
            foreach (var row in Items)
            {
                if (row.Locked == Busy) continue;
                row.Locked = Busy;
                row.Refresh();
            }
            Find<Border>("LimitBox").BorderBrush = ColorBrush(valid ? "#D4DFE4" : "#D5553A");
            Find<TextBlock>("Count").Text = "사진 " + Items.Count.ToString("N0") + "장";
            Window.Title = any ? "보고서 사진 줄이기 · " + Items.Count.ToString("N0") + "장" : "보고서 사진 줄이기";
            Find<TextBlock>("Total").Text = QueueItem.Format(Items.Sum(i => i.Bytes));
            var plan = Plan;
            ShowSavePlan(plan);
            start.IsEnabled = !loading && (stop != null || (valid && any && plan.Error == null));
            string action = stop != null ? "중지" : done ? (ResultFolders().Length > 1 ? "결과 폴더 선택" : "결과 폴더 열기") :
                plan.NeedsFolder ? "폴더 선택 후 저장" :
                failures && !Items.Any(i => i.Error == null && i.Result == null) ? "오류 사진 재시도" :
                partial ? "이어서 줄이기" : "용량 줄이기";
            Find<TextBlock>("ActionText").Text = action;
            Show("ActionIcon", stop == null);
            Find<System.Windows.Shapes.Path>("ActionIcon").Data = (Geometry)Window.FindResource(done || plan.NeedsFolder ? "FolderIcon" : "DownloadIcon");
            if (Busy) return;
            if (!valid) Say("최대 용량은 10~50,000 KB 사이의 숫자로 입력해 주세요.", true);
            else if (plan.Error != null) Say(plan.Error, true);
            else if (failures) Say("저장 " + Items.Count(i => i.Result != null) + "장  ·  오류 " +
                Items.Count(i => i.Error != null) + "장  ·  오류 행을 더블클릭해 원인을 확인하세요.", true);
            else if (done || partial) Summary();
            else Say("원본은 그대로 두고 이름이 겹치면 번호를 붙입니다.");
        }

        void ShowSavePlan(SavePlan plan)
        {
            bool child = plan.Mode == Location.Child;
            bool labelled = plan.NameMode != Naming.Original;
            Show("ChildName", child);
            Show("ChildCaption", child);
            Show("Destination", !child);
            Show("Change", plan.Mode == Location.Custom);
            Show("LabelBox", labelled);
            Find<Button>("Change").Content = custom == null ? "폴더 선택" : "폴더 변경";
            var target = Find<TextBlock>("Destination");
            if (plan.Mode == Location.Beside)
            {
                var roots = Items.Select(i => Path.GetDirectoryName(i.Source)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                target.Text = roots.Length == 1 ? DisplayPath(roots[0]) : roots.Length == 0 ?
                    "각 원본 사진과 같은 폴더에 JPG 사본을 만듭니다." : "원본 폴더 " + roots.Length + "곳에 나누어 저장합니다.";
                target.ToolTip = roots.Length == 1 ? roots[0] : target.Text;
            }
            else
            {
                target.Text = plan.NeedsFolder ? "저장할 때 폴더를 선택합니다." : custom == null ? "" : DisplayPath(custom);
                target.ToolTip = custom ?? target.Text;
            }
            var example = Find<TextBlock>("Example");
            if (Items.Count != 0 && Items[0].Result != null)
                example.Text = "저장됨   " + Path.GetFileName(Items[0].Result.Path);
            else
            {
                string sample = Items.Count > 0 ? Items[0].Source : "사진.jpg";
                bool beside = !labelled && Path.GetExtension(sample).Equals(".jpg", StringComparison.OrdinalIgnoreCase)
                    && (plan.Mode == Location.Beside || (!plan.NeedsFolder && plan.Mode == Location.Custom &&
                    string.Equals(custom, Path.GetDirectoryName(sample), StringComparison.OrdinalIgnoreCase)));
                example.Text = "예시   " + plan.StemFor(sample) + (beside ? " (2)" : "") + ".jpg";
            }
            example.ToolTip = example.Text;
        }

        static string DisplayPath(string path)
        {
            if (path.Length <= 42) return path;
            string[] parts = path.Split('\\');
            return parts[0] + "\\…\\" + string.Join("\\", parts.Skip(Math.Max(1, parts.Length - 2)));
        }

        void Summary()
        {
            var saved = Items.Where(i => i.Result != null).Select(i => i.Result).ToList();
            long before = saved.Sum(r => r.Before), after = saved.Sum(r => r.After);
            int count = saved.Count;
            string detail = QueueItem.Format(before) + "  →  " + QueueItem.Format(after);
            if (after < before) detail += "  (" + ((before - after) * 100d / before).ToString("0.#") + "% 감소)";
            if (count == Items.Count && saved.All(r => r.Copied)) detail = "이미 용량 이내여서 그대로 복사했습니다.";
            Say(count + "장 저장  ·  " + detail, false, true);
        }

        bool ChooseDestination()
        {
            string folder = chooseDestination();
            if (string.IsNullOrEmpty(folder)) return false;
            if (string.Equals(folder, custom, StringComparison.OrdinalIgnoreCase)) return true;
            custom = folder;
            OptionsChanged();
            return true;
        }

        void OptionsChanged()
        {
            ResetResults();
            Update();
        }

        void ResetResults()
        {
            foreach (var item in Items)
            {
                item.Result = null;
                item.Error = null;
                item.Refresh();
            }
        }

        void Clear()
        {
            StopThumbnails();
            Items.Clear();
            paths.Clear();
            custom = null;
            Update();
        }

        void RemoveClicked(object sender, RoutedEventArgs e)
        {
            var button = e.OriginalSource as Button;
            if (!Busy && button != null && (string)button.Tag == "Remove")
                Remove(new[] { (QueueItem)button.DataContext });
        }

        void Remove(IEnumerable<QueueItem> removing)
        {
            foreach (var item in removing)
            {
                Items.Remove(item);
                paths.Remove(item.Source);
            }
            if (!Items.Any()) Clear();
            else Update();
        }

        sealed class Selection
        {
            public readonly List<QueueItem> Rows = new List<QueueItem>();
            public int Skipped;
            public void Collect(string source)
            {
                try
                {
                    string path = Path.GetFullPath(source);
                    if (Directory.Exists(path))
                    {
                        foreach (string child in Directory.EnumerateFiles(path).Where(Photo.Supports)
                            .OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase))
                            Include(child);
                    }
                    else if (Photo.Supports(path)) Include(path);
                    else Skipped++;
                }
                catch (Exception) { Skipped++; }
            }
            void Include(string path)
            {
                try { Rows.Add(new QueueItem(path)); }
                catch (Exception) { Skipped++; }
            }
        }

        public async Task Add(IEnumerable<string> sources)
        {
            if (Busy || sources == null) return;
            loading = true;
            progress.IsIndeterminate = true;
            Update();
            Say("사진을 불러오는 중입니다.");
            try
            {
                var selection = await Task.Run(() =>
                {
                    var entries = new Selection();
                    foreach (var source in sources) entries.Collect(source);
                    return entries;
                });
                int duplicate = 0;
                foreach (var item in selection.Rows)
                {
                    if (paths.Add(item.Source)) Items.Add(item);
                    else duplicate++;
                }
                loading = false;
                Update();
                if (selection.Rows.Count == 0)
                    Say("추가할 사진이 없습니다. 파일 형식과 폴더를 확인해 주세요.", true);
                else if (selection.Skipped > 0)
                    Say("읽을 수 없거나 지원하지 않는 항목 " + selection.Skipped + "개를 제외했습니다.", true);
                else if (duplicate > 0) Say("이미 목록에 있는 사진 " + duplicate + "장은 한 번만 처리합니다.");
                if (!closing) LoadThumbnails();
            }
            finally
            {
                loading = false;
                progress.IsIndeterminate = false;
                if (closing) Window.Close();
            }
        }

        void StopThumbnails()
        {
            if (thumbnails != null) thumbnails.Cancel();
        }

        async void LoadThumbnails()
        {
            StopThumbnails();
            var pending = Items.Where(i => i.Thumb == null && i.Error == null).ToList();
            if (pending.Count == 0) return;
            var source = new CancellationTokenSource();
            thumbnails = source;
            try
            {
                foreach (var item in pending)
                {
                    if (source.IsCancellationRequested) return;
                    try
                    {
                        var image = await Task.Run(() => Photo.Preview(item.Source, 104));
                        if (source.IsCancellationRequested) return;
                        item.Thumb = image;
                        item.Refresh();
                    }
                    catch (Exception) { /* The full conversion reports the error with the file name. */ }
                }
            }
            finally
            {
                if (thumbnails == source) thumbnails = null;
                source.Dispose();
            }
        }

        static string Explain(Exception e, string source)
        {
            if (e is InvalidDataException) return e.Message;
            if (e is FileNotFoundException) return "원본 사진을 찾을 수 없습니다. 파일 위치를 확인하세요.";
            if (e is UnauthorizedAccessException) return "사진 읽기 권한과 저장 폴더의 쓰기 권한을 확인하세요.";
            if (e is PathTooLongException) return "경로가 너무 깁니다. 저장 위치를 짧은 경로로 변경하세요.";
            if (e is IOException) return "파일을 읽거나 저장할 수 없습니다. " + e.Message;
            string ext = Path.GetExtension(source).ToLowerInvariant();
            if (ext == ".heic" || ext == ".heif" || ext == ".webp")
                return "사진을 열 수 없습니다. 이 형식에 맞는 Windows 이미지 코덱이 필요할 수 있습니다.";
            return "사진을 열 수 없습니다. 파일 손상이나 이미지 형식을 확인하세요.";
        }

        public async Task ConvertAll()
        {
            if (Busy || !start.IsEnabled) return;
            var pending = Items.Where(i => i.Result == null).ToList();
            if (pending.Count == 0) return;
            if (Plan.NeedsFolder && !ChooseDestination()) return;
            SavePlan plan = Plan;
            StopThumbnails();
            stop = new CancellationTokenSource();
            var token = stop.Token;
            int requested = kb;
            progress.Value = 0;
            progress.Maximum = pending.Count;
            Update();
            int current = 0;
            try
            {
                foreach (var item in pending)
                {
                    if (token.IsCancellationRequested) break;
                    current++;
                    item.Error = null;
                    item.Running = true;
                    item.Refresh();
                    list.ScrollIntoView(item);
                    Say("저장 중  " + current + " / " + pending.Count + "    " + item.Name);
                    try
                    {
                        var saved = await Task.Run(() => plan.Save(item.Source, requested, token));
                        item.Result = saved;
                        item.Bytes = saved.Before;
                    }
                    catch (OperationCanceledException) { break; }
                    catch (Exception e) { item.Error = Explain(e, item.Source); }
                    finally { item.Running = false; item.Refresh(); }
                    progress.Value = current;
                }
            }
            finally
            {
                stop.Dispose();
                stop = null;
                Update();
                if (token.IsCancellationRequested && Items.Any(i => i.Result == null))
                    Say("중지했습니다. 저장된 " + Items.Count(i => i.Result != null) + "장은 그대로 유지됩니다.");
                if (closing) Window.Close();
                else LoadThumbnails();
            }
        }
    }
}
