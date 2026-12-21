using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using System.Reflection;
using System.Linq;
using Ink_Canvas.Plugins;
using CloudAlbum;

class Tests
{
    static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }

    class Server : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri;
            HttpContent content;
            if (url.AbsolutePath == "/files/sample")
            {
                Check(request.Headers.Authorization == null, "no repo token on download");
                content = new ByteArrayContent(File.ReadAllBytes("Images/Screenshot1.png"));
            }
            else
            {
                Check(request.Headers.Authorization?.ToString() == "Bearer mock", "API headers");
                if (url.AbsolutePath.EndsWith("/dir/"))
                    content = new StringContent(@"{""dirent_list"":[{""type"":""file"",""name"":""a.jpg"",""mtime"":1},{""type"":""file"",""name"":""作业 1.png"",""mtime"":""2025-01-01T15:30:00+08:00""},{""type"":""dir"",""name"":""课件""},{""type"":""file"",""name"":""b.txt""}]}");
                else
                {
                    Check(url.AbsolutePath.EndsWith("/download-link/") && Uri.UnescapeDataString(url.Query) == "?path=/作业 1.png", "download link path");
                    content = new StringContent("\"" + url.Scheme + "://example.invalid/files/sample\"");
                }
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    static void Wait(Func<bool> condition)
    {
        for (int i=0;i<300 && !condition();i++) { Pump(); Thread.Sleep(10); }
        Pump();
    }

    static void CheckPictureAlignment(InkCanvas canvas)
    {
        var image = (Image)canvas.Children[0];
        var convert = typeof(Ink_Canvas.MainWindow).GetMethod("ToElementDelta",
            BindingFlags.NonPublic | BindingFlags.Static);
        image.Width = 360;
        image.Height = 480;
        InkCanvas.SetLeft(image, 310);
        InkCanvas.SetTop(image, 95);
        foreach (var origin in new[] { new Point(), new Point(.5,.5) })
        {
            image.RenderTransformOrigin = origin;
            image.RenderTransform = new MatrixTransform(Matrix.Identity);
            canvas.UpdateLayout();
            var corners = new[] { new Point(), new Point(360,0), new Point(0,480), new Point(360,480) };
            var expected = corners.Select(p => image.TranslatePoint(p,canvas)).ToArray();
            var pivot = expected[3];
            for (int step=0; step<24; step++)
            {
                var delta = Matrix.Identity;
                if (step < 20)
                {
                    delta.ScaleAt(.975,.975,pivot.X,pivot.Y);
                    delta.RotateAt(-.5,pivot.X,pivot.Y);
                }
                else if (step == 20) delta.Translate(50,-12);
                else if (step == 21) delta.ScaleAt(-1,1,450,300);
                else if (step == 22) delta.ScaleAt(1.2,.85,150,280);
                else delta.RotateAt(90,400,300);
                var local = (Matrix)convert.Invoke(null,new object[]{image,delta});
                var combined = image.RenderTransform.Value;
                combined.Append(local);
                image.RenderTransform = new MatrixTransform(combined);
                canvas.UpdateLayout();
                for (int i=0; i<corners.Length; i++)
                {
                    expected[i] = delta.Transform(expected[i]);
                    var actual = image.TranslatePoint(corners[i],canvas);
                    if ((actual-expected[i]).Length > .01) throw new Exception($"Step {step} corner {i}: {actual} vs {expected[i]}");
                }
            }
            Check(true, "picture and selection corners aligned, origin " + origin);
        }
    }

    [STAThread]
    static int Main()
    {
        try
        {
            int prompts = 0;
            Func<Uri,bool> accept = u => { prompts++; return true; };
            var plain = "http://example.invalid";
            Check(Connection.Create(plain,"mock",null,u=>false)==null, "HTTP cancel");
            var accepted = Connection.Create(plain,"mock",null,accept);
            var again = Connection.Create(plain+"/","",accepted,accept);
            Check(prompts==1 && again.Token=="mock", "one confirmation per server");
            try { Connection.Create(plain+"/other","",accepted,accept); throw new Exception("wrong site"); }
            catch (ArgumentException) { Console.WriteLine("PASS token bound to original site"); }
            Connection.Create(plain+"/other","mock",accepted,accept);
            Check(prompts==2, "different site prompts again");
            var https = Connection.Create("https://example.invalid","mock",null,accept);
            Check(prompts==2, "HTTPS no prompt");
            var directory = Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
            var store = new ConnectionStore(directory);
            store.Save(accepted);
            Check(!File.ReadAllText(Path.Combine(directory,"connection.bin")).Contains("mock"), "encrypted file");
            var saved = store.Read();
            Check(saved.Server == accepted.Server && saved.Token == accepted.Token, "DPAPI restore");
            store.Save(https);
            Check(store.Read().Server == https.Server, "replace profile");
            store.Forget();
            Check(store.Read()==null,"forget profile");
            Directory.Delete(directory);
            foreach (var connection in new[]{saved, https})
            using (var cloud = new Source(connection,new Server()))
            {
                var entries = cloud.List("/",default).GetAwaiter().GetResult();
                Check(entries.Count==3 && entries[0].Folder && entries[1].Name=="作业 1.png","filter and sort");
                var bytes = cloud.Read(entries[1],default).GetAwaiter().GetResult();
                Check(Source.Decode(bytes,260).IsFrozen, "thumbnail");
            }
            var app = new Application(); SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            Ink_Canvas.App.RootPath = AppDomain.CurrentDomain.BaseDirectory;
            var window = new Window { Width=1000, Height=700, Opacity=0, ShowInTaskbar=false, ShowActivated=false, IsHitTestVisible=false };
            var root = new Grid();
            var board = new UserControl();
            var bar = new StackPanel();
            var canvas = new InkCanvas();
            window.Content = root;
            NameScope.SetNameScope(window,new NameScope());
            NameScope.SetNameScope(board,new NameScope());
            window.RegisterName("MWBoardHost",board);
            window.RegisterName("Main_Grid",root);
            board.RegisterName("BoardToolsPanel",bar);
            board.Content = bar;
            root.Children.Add(canvas);
            root.Children.Add(board);
            int changes = 0;
            var host = PluginHost.Initialize(window, new PluginHostOptions {
                GetInkCanvas = () => canvas, CommitElementInsertHistory = item => changes++
            });
            host.LoadAll();
            window.Show();
            Pump();
            Check(bar.Children.Count==1,"plugin loads in Ink Canvas PluginHost");
            var album = (UserControl)root.Children[2];

            var type = album.GetType();
            // Tests must never open the user's stored server profile.
            album.Visibility = Visibility.Visible;
            var src = type.Assembly.GetType("CloudAlbum.Source");
            var local = Activator.CreateInstance(src,BindingFlags.Instance|BindingFlags.NonPublic,null,new object[]{"Images"},null);
            type.GetMethod("Start",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(album,new object[]{local,null,false});
            var cards = (WrapPanel)album.FindName("Cards");
            Wait(()=>cards.Children.Count>0);
            Check(cards.Children.Count>=4 && album.IsVisible,"local gallery");
            var first = (Button)cards.Children[0];
            Wait(()=>((Image)((StackPanel)first.Content).Children[0]).Source!=null);
            Check(((Image)((StackPanel)first.Content).Children[0]).Source!=null,"preview rendered");
            first.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(()=>changes==1);
            Check(changes==1 && canvas.Children.Count==1 && !album.IsVisible,"insert and undo registration");
            CheckPictureAlignment(canvas);
            host.SetPluginEnabled("zemist.cloud-album",false);
            Check(bar.Children.Count==0 && root.Children.Count==2,"unload");
            bool routed = false;
            host.RegisterRouteHandler("board-insert-image",(ep,obj) => {
                var args = obj as Tuple<BitmapSource,bool>;
                routed = args != null && args.Item1.IsFrozen && args.Item2;
                return routed;
            });
            host.SetPluginEnabled("zemist.cloud-album",true);
            Pump();

            album = (UserControl)root.Children[2];
            album.Visibility = Visibility.Visible;
            type.GetMethod("Start",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(album,new object[]{local,null,false});
            cards = (WrapPanel)album.FindName("Cards");
            Wait(()=>cards.Children.Count>0);
            var add = (CheckBox)album.FindName("NewPage");
            Check(add.IsVisible, "new page enabled on custom host");
            add.IsChecked = true;
            ((Button)cards.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(()=>routed);
            Check(routed, "new page route and frozen image");
            window.Close();
            return 0;
        }
        catch(Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
