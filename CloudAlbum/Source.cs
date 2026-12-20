using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CloudAlbum
{
    internal sealed class Entry
    {
        public string Name, Path, Version;
        public bool Folder;
        public DateTimeOffset Date;
        public string Key => Path + "|" + Version;
    }

    internal sealed class Source : IDisposable
    {
        const int MaxBytes = 24 * 1024 * 1024;
        readonly string root, token;
        readonly Uri server;
        readonly HttpClient http;
        internal Source(string location) => root = Path.GetFullPath(location);

        internal Source(Connection connection, HttpMessageHandler transport = null)
        {
            server = connection.Server;
            token = connection.Token;
            http = new HttpClient(transport ?? new HttpClientHandler {
                AllowAutoRedirect = false, UseCookies = false
            }) { Timeout = TimeSpan.FromSeconds(25), MaxResponseContentBufferSize = MaxBytes };
        }

        async Task<string> Api(string operation, string path, CancellationToken ct)
        {
            var url = new Uri(server, "api/v2.1/via-repo-token/" + operation + "/?path=" + Uri.EscapeDataString(path));
            using (var request = new HttpRequestMessage(HttpMethod.Get, url))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using (var response = await http.SendAsync(request, ct).ConfigureAwait(false))
                {
                    if (!response.IsSuccessStatusCode)
                        throw new InvalidDataException("Seafile 返回 " + (int)response.StatusCode + "，请检查地址和只读令牌");
                    return await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                }
            }
        }

        static bool Supported(string name) =>
            new[] { ".jpg", ".jpeg", ".png", ".bmp" }.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);

        internal async Task<List<Entry>> List(string path, CancellationToken ct)
        {
            var items = new List<Entry>();
            if (http == null)
            {
                var dir = new DirectoryInfo(Path.Combine(root, path.TrimStart('/')));
                foreach (var file in dir.EnumerateFileSystemInfos())
                {
                    ct.ThrowIfCancellationRequested();
                    if ((file.Attributes & (FileAttributes.Hidden | FileAttributes.ReparsePoint)) != 0) continue;
                    bool folder = file is DirectoryInfo;
                    if (!folder && !Supported(file.Name)) continue;
                    items.Add(new Entry { Name = file.Name, Path = path + file.Name, Folder = folder,
                        Date = file.LastWriteTimeUtc, Version = file.LastWriteTimeUtc.Ticks.ToString() });
                }
            }
            else
            {
                var json = JObject.Parse(await Api("dir", path, ct).ConfigureAwait(false));
                var list = json["dirent_list"] as JArray;
                if (list == null) throw new InvalidDataException("服务器未返回 Seafile 目录");
                foreach (var file in list)
                {
                    var name = (string)file["name"];
                    if (string.IsNullOrEmpty(name) || name == "." || name == ".." || name.IndexOfAny(new[]{'/', '\\'}) >= 0) continue;
                    bool folder = (string)file["type"] == "dir";
                    if (!folder && !Supported(name)) continue;
                    var time = file["mtime"];
                    DateTimeOffset date;
                    if (time?.Type == JTokenType.Integer) date = DateTimeOffset.FromUnixTimeSeconds((long)time);
                    else DateTimeOffset.TryParse((string)time, out date);
                    items.Add(new Entry { Name = name, Path = path + name, Folder = folder,
                        Date = date, Version = (string)file["id"] ?? time?.ToString() });
                }
            }
            return items.OrderByDescending(i => i.Folder).ThenByDescending(i => i.Date).ThenBy(i => i.Name).ToList();
        }

        internal async Task<byte[]> Read(Entry item, CancellationToken ct)
        {
            if (http == null)
            {
                var file = new FileInfo(Path.Combine(root, item.Path.TrimStart('/')));
                if (file.Length > MaxBytes) throw new InvalidDataException("图片超过 24 MB");
                return File.ReadAllBytes(file.FullName);
            }
            var raw = await Api("download-link", item.Path, ct).ConfigureAwait(false);
            var link = new Uri(server, JsonConvert.DeserializeObject<string>(raw));
            if (link.UserInfo.Length != 0 || link.Authority != server.Authority || link.Scheme != server.Scheme)
                throw new InvalidDataException("文件下载地址与服务器不同，请检查 Seafile 外部地址");
            // 下载链接本身带有临时访问权限，不附加资料库令牌。
            using (var response = await http.GetAsync(link, ct).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            }
        }

        internal static BitmapImage Decode(byte[] bytes, int limit)
        {
            using (var input = new MemoryStream(bytes))
            {
                var frame = BitmapFrame.Create(input, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                int width = frame.PixelWidth, height = frame.PixelHeight;
                if ((long)width * height > 64000000) throw new InvalidDataException("图片像素过大");
                ushort orientation = 1;
                try { orientation = (ushort)((frame.Metadata as BitmapMetadata)?.GetQuery("/app1/ifd/{ushort=274}") ?? (ushort)1); }
                catch (Exception) { /* 部分图片没有 EXIF */ }
                using (var stream = new MemoryStream(bytes))
                {
                    var image = new BitmapImage();
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.StreamSource = stream;
                    if (width >= height) image.DecodePixelWidth = Math.Min(width, limit);
                    else image.DecodePixelHeight = Math.Min(height, limit);
                    if (orientation == 6) image.Rotation = Rotation.Rotate90;
                    if (orientation == 8) image.Rotation = Rotation.Rotate270;
                    if (orientation == 3) image.Rotation = Rotation.Rotate180;
                    image.EndInit();
                    image.Freeze();
                    return image;
                }
            }
        }

        public void Dispose() => http?.Dispose();
    }
}
