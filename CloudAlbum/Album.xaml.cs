using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Ink_Canvas.Plugins;

namespace CloudAlbum
{
    public sealed class AlbumPlugin : IPlugin
    {
        public PluginManifest Manifest { get; } = new PluginManifest {
            Id = "zemist.cloud-album", Name = "云相册", Version = "0.2.0"
        };
        IPluginHost host;
        Button button;
        Album album;
        Panel toolbar, root;

        public void Initialize(IPluginHost api)
        {
            host = api;
            api.MainWindow.Dispatcher.BeginInvoke(new Action(Attach), DispatcherPriority.Loaded);
        }

        void Attach()
        {
            if (host == null) return;
            var board = host.MainWindow.FindName("MWBoardHost") as FrameworkElement;
            root = host.MainWindow.FindName("Main_Grid") as Panel;
            toolbar = board?.FindName("BoardToolsPanel") as Panel;
            if (toolbar == null || root == null)
            {
                host.ShowNotification("云相册未找到白板工具栏，请使用配套版");
                return;
            }
            album = new Album(host) { Visibility = Visibility.Collapsed };
            Panel.SetZIndex(album, 900);
            root.Children.Add(album);
            button = new Button { Name = "BtnCloudAlbum", ToolTip = "云相册", Width = 62, Height = 55, Padding = new Thickness(0),
                Content = new TextBlock { Text = "云相册", FontSize = 14, FontWeight = FontWeights.SemiBold,
                    Foreground = Brushes.White, Background = Brushes.Teal, Padding = new Thickness(6,9,6,9) } };
            button.Click += Toggle;
            toolbar.Children.Add(button);
            host.BoardModeChanged += ModeChanged;
        }

        void Toggle(object sender, RoutedEventArgs e) => album.Toggle();
        void ModeChanged(object sender, BoardModeChangedEventArgs e)
        {
            if (e.NewMode != 1) album.Visibility = Visibility.Collapsed;
        }

        public void Shutdown()
        {
            if (host == null) return;
            host.BoardModeChanged -= ModeChanged;
            host = null;
            if (album == null) return;
            album.Stop();
            root.Children.Remove(album);
            toolbar.Children.Remove(button);
            button.Click -= Toggle;
        }
    }

    public partial class Album : UserControl
    {
        const int PageSize = 8;
        readonly IPluginHost host;
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        readonly Dictionary<string, byte[]> cache = new Dictionary<string, byte[]>();
        readonly Queue<string> order = new Queue<string>();
        Source source;
        readonly ConnectionStore store = new ConnectionStore();
        Connection previous;
        bool firstOpen = true;
        CancellationTokenSource session = new CancellationTokenSource();
        List<Entry> items;
        string folder = "/";
        int page, revision, renderVersion;
        bool loading, inserting;

        public Album(IPluginHost api)
        {
            host = api;
            InitializeComponent();
            if (api is PluginHost runtime && !runtime.IsRouteAvailable("board-insert-image"))
                NewPage.Visibility = Visibility.Collapsed;
            timer.Tick += Poll;
            IsVisibleChanged += (s,e) => { if (!IsVisible) Secret.Clear(); };
            PreviewMouseWheel += (s,e) => {
                var viewer = Browse.IsVisible ? Scroll : Setup;
                viewer.ScrollToVerticalOffset(viewer.VerticalOffset - e.Delta);
                e.Handled = true;
            };
        }

        public void Toggle()
        {
            Visibility = IsVisible ? Visibility.Collapsed : Visibility.Visible;
            if (!IsVisible) return;
            if (firstOpen)
            {
                firstOpen = false;
                try
                {
                    previous = store.Read();
                    if (previous != null)
                    {
                        Location.Text = previous.Server.AbsoluteUri;
                        Remember.IsChecked = true;
                        Start(new Source(previous));
                        return;
                    }
                }
                catch (Exception) { Status.Text = "无法读取保存的连接，请重新输入或忘记连接"; }
            }
            if (items != null && Browse.IsVisible) Load(false);
        }

        void HidePanel(object sender, RoutedEventArgs e)
        {
            Secret.Clear();
            Visibility = Visibility.Collapsed;
        }
        void Settings(object sender, RoutedEventArgs e)
        {
            bool show = !Setup.IsVisible || items == null;
            Setup.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            Browse.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
            Secret.Clear();
            if (!show) Load(false);
            else if (previous != null) Status.Text = "连接原站点可留空令牌，沿用上次的令牌";
        }

        sealed class DialogOwner : System.Windows.Forms.IWin32Window
        {
            public IntPtr Handle { get; }
            public DialogOwner(Window window) => Handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        }

        void Pick(object sender, RoutedEventArgs e)
        {
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog { Description = "选择课堂相册文件夹", ShowNewFolderButton = false })
            {
                var owner = new DialogOwner(host.MainWindow);
                if (dialog.ShowDialog(owner) == System.Windows.Forms.DialogResult.OK) Start(new Source(dialog.SelectedPath));
            }
        }

        bool ConfirmHttp(Uri server)
        {
            return MessageBox.Show(host.MainWindow,
                $"连接到 {server.AbsoluteUri}\n\nHTTP 会明文传输令牌和图片，网络中的第三方可能读取或修改内容。仍要继续吗？",
                "云相册 · HTTP 连接", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                MessageBoxResult.No) == MessageBoxResult.Yes;
        }

        void Connect(object sender, RoutedEventArgs e)
        {
            try
            {
                var connection = Connection.Create(Location.Text, Secret.Password, previous, ConfirmHttp);
                if (connection == null) return;
                Start(new Source(connection), connection, Remember.IsChecked == true);
            }
            catch (ArgumentException ex) { Status.Text = ex.Message; }
        }

        void Start(Source next, Connection pending = null, bool remember = false)
        {
            Stop();
            session = new CancellationTokenSource();
            source = next;
            Load(false, pending, remember);
        }

        internal void Stop()
        {
            timer.Stop();
            revision++;
            renderVersion++;
            session.Cancel();
            source?.Dispose();
            source = null;
            items = null;
            loading = inserting = false;
            folder = "/";
            page = 0;
            cache.Clear();
            order.Clear();
            Cards.Children.Clear();
            Secret.Clear();
            Setup.Visibility = Visibility.Visible;
            Browse.Visibility = Visibility.Collapsed;
        }

        void Disconnect(object sender, RoutedEventArgs e)
        {
            Stop();
            previous = null;
            Remember.IsChecked = false;
            Location.Clear();
            try
            {
                store.Forget();
                Status.Text = "已断开，已清除保存的连接和内存缓存";
            }
            catch (Exception) { Status.Text = "已断开，但未能删除保存的连接，请重试"; }
        }

        void Poll(object sender, EventArgs e)
        {
            if (!loading && !inserting && Setup.Visibility != Visibility.Visible) Load(true);
        }

        void Up(object sender, RoutedEventArgs e)
        {
            var path = folder.TrimEnd('/');
            Navigate(path.Substring(0, path.LastIndexOf('/') + 1));
        }

        void Navigate(string target)
        {
            renderVersion++;
            folder = target;
            items = null;
            page = 0;
            Cards.Children.Clear();
            Load(false);
        }

        void Previous(object sender, RoutedEventArgs e) { page--; Render(); }
        void Following(object sender, RoutedEventArgs e) { page++; Render(); }
        void Refresh(object sender, RoutedEventArgs e) => Load(false);

        async void Load(bool auto, Connection pending = null, bool remember = false)
        {
            var current = source;
            var ct = session.Token;
            string path = folder;
            int id = ++revision;
            loading = true;
            Back.IsEnabled = path != "/";
            Folder.Text = path == "/" ? "全部图片" : path.TrimEnd('/').Split('/').Last();
            Prev.IsEnabled = Next.IsEnabled = false;
            if (!auto) Status.Text = "正在读取相册…";
            try
            {
                var list = await Task.Run(() => current.List(path, ct), ct);
                if (id != revision) return;
                string saveError = null;
                if (pending != null)
                {
                    previous = pending;
                    try
                    {
                        if (remember) store.Save(pending);
                        else store.Forget();
                    }
                    catch (Exception)
                    {
                        saveError = "已连接，但本机保存设置失败，之前的连接可能仍保留";
                        Remember.IsChecked = false;
                    }
                }
                var old = items;
                if (old == null)
                {
                    Setup.Visibility = Visibility.Collapsed;
                    Browse.Visibility = Visibility.Visible;
                    timer.Start();
                }
                items = list;
                var count = old == null ? 0 : list.Where(x => !x.Folder).Select(x => x.Key).Except(old.Select(x => x.Key)).Count();
                if (count > 0) host.ShowNotification("云相册有 " + count + " 张新图片");
                if (!auto || old == null || !old.Select(x => x.Key).SequenceEqual(list.Select(x => x.Key)))
                    Render();
                else UpdatePager();
                Status.Text = saveError ?? (list.Count == 0 ? "这个文件夹中没有可显示的图片" : "点击图片插入白板  ·  每 10 秒刷新");
            }
            catch (Exception ex)
            {
                if (id != revision) return;
                Status.Text = ex is InvalidDataException ? ex.Message : "无法读取相册，请检查网络、路径或权限";
                if (items != null) UpdatePager();
                if (items == null && Setup.Visibility == Visibility.Visible) { current.Dispose(); source = null; }
            }
            finally { if (id == revision) loading = false; }
        }

        void UpdatePager()
        {
            int total = Math.Max(1, (items.Count + PageSize - 1) / PageSize);
            page = Math.Min(page, total - 1);
            Prev.IsEnabled = page > 0;
            Next.IsEnabled = page + 1 < total;
            Page.Text = (page + 1) + " / " + total;
        }

        async void Render()
        {
            UpdatePager();
            Scroll.ScrollToHome();
            Cards.Children.Clear();
            int id = ++renderVersion;
            var pending = new List<Tuple<Entry, Image>>();
            foreach (var entry in items.Skip(page * PageSize).Take(PageSize))
            {
                var stack = new StackPanel();
                if (entry.Folder)
                    stack.Children.Add(new TextBlock { Text = "文件夹", Foreground = Brushes.Teal, Margin = new Thickness(0,8,0,6) });
                else
                {
                    var preview = new Image { Width = 126, Height = 91, Stretch = Stretch.Uniform };
                    stack.Children.Add(preview);
                    pending.Add(Tuple.Create(entry, preview));
                }
                stack.Children.Add(new TextBlock { Text = entry.Name, Width = 125, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 13 });
                var card = new Button { Content = stack, Width = 140, Padding = new Thickness(4,6,4,6), ToolTip = entry.Name };
                card.Click += (s,e) => { if (entry.Folder) Navigate(entry.Path + "/"); else Insert(entry); };
                Cards.Children.Add(card);
            }
            foreach (var pair in pending)
            {
                if (renderVersion != id) return;
                try { pair.Item2.Source = await ImageFor(pair.Item1, 260); }
                catch (Exception) { pair.Item2.ToolTip = "预览不可用，点击重试"; }
            }
        }

        async Task<BitmapImage> ImageFor(Entry item, int size)
        {
            var current = source;
            var ct = session.Token;
            if (!cache.TryGetValue(item.Key, out var bytes))
            {
                bytes = await Task.Run(() => current.Read(item, ct), ct);
                ct.ThrowIfCancellationRequested();
                if (!cache.ContainsKey(item.Key))
                {
                    while (order.Count >= 16 || cache.Values.Sum(x => x.Length) + bytes.Length > 48 * 1024 * 1024)
                        cache.Remove(order.Dequeue());
                    cache[item.Key] = bytes;
                    order.Enqueue(item.Key);
                }
            }
            return await Task.Run(() => Source.Decode(bytes, size), ct);
        }

        async void Insert(Entry entry)
        {
            if (inserting) return;
            inserting = true;
            var ct = session.Token;
            int view = renderVersion;
            int index = host.GetCurrentPageIndex();
            bool add = NewPage.IsChecked == true;
            try
            {
                Status.Text = "正在准备图片…";
                var image = await ImageFor(entry, 3000);
                if (ct.IsCancellationRequested || view != renderVersion || !Browse.IsVisible || host.GetCurrentPageIndex() != index) return;
                if (!add && host is PluginHost runtime && !runtime.IsRouteAvailable("board-insert-image"))
                {
                    // 未安装配套主程序时仍可使用公开的画布和撤销接口。
                    var canvas = host.GetInkCanvas();
                    if (canvas == null || !canvas.IsVisible) return;
                    double scale = Math.Min(1, .8 * Math.Min(canvas.ActualWidth / image.Width, canvas.ActualHeight / image.Height));
                    var transforms = new TransformGroup();
                    transforms.Children.Add(new ScaleTransform());
                    transforms.Children.Add(new TranslateTransform());
                    var element = new Image { Source = image, Name = "paste_" + Guid.NewGuid().ToString("N"),
                        Width = image.Width * scale, Height = image.Height * scale, RenderTransform = transforms };
                    InkCanvas.SetLeft(element, (canvas.ActualWidth - element.Width) / 2);
                    InkCanvas.SetTop(element, (canvas.ActualHeight - element.Height) / 2);
                    canvas.Children.Add(element);
                    host.CommitElementInsertHistory(element);
                    canvas.EditingMode = InkCanvasEditingMode.Select;
                    canvas.Select(new UIElement[] { element });
                }
                else if (!host.TriggerRoute("board-insert-image", Tuple.Create<BitmapSource,bool>(image,add)))
                {
                    Status.Text = "请确认使用配套定制版，且白板页数未达到上限";
                    return;
                }
                Visibility = Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested) Status.Text = ex is InvalidDataException ? ex.Message : "读取失败，请确认图片已同步且格式正确";
            }
            finally { if (!ct.IsCancellationRequested) inserting = false; }
        }
    }
}
