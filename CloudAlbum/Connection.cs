using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;

namespace CloudAlbum
{
    internal sealed class Connection
    {
        public Uri Server { get; }
        internal string Token { get; }

        private Connection(Uri server, string token)
        {
            Server = server;
            Token = token;
        }

        // 只允许相同的完整站点地址复用之前的 HTTP 确认。
        internal static Connection Create(string address, string token, Connection previous, Func<Uri,bool> confirm)
        {
            if (!Uri.TryCreate(address.Trim().TrimEnd('/') + "/", UriKind.Absolute, out var server)
                || (server.Scheme != "http" && server.Scheme != "https")
                || server.UserInfo != "" || server.Query != "" || server.Fragment != "" || server.Host == "")
                throw new ArgumentException("请填写完整的 HTTP 或 HTTPS 站点地址");
            bool same = server.AbsoluteUri == previous?.Server.AbsoluteUri;
            token = token.Trim();
            if (token.Length == 0 && same) token = previous.Token;
            if (token.Length == 0 || token.Contains("\r") || token.Contains("\n"))
                throw new ArgumentException("请输入该站点的只读资料库令牌");
            if (server.Scheme == "http" && !same && !confirm(server)) return null;
            return new Connection(server, token);
        }

        internal static Connection Restore(string address, string token)
        {
            // 地址和令牌在用户确认后作为同一份受保护的数据保存。
            return Create(address, token, null, _ => true);
        }
    }

    internal sealed class ConnectionStore
    {
        readonly string file;
        internal ConnectionStore(string directory = null)
        {
            file = Path.Combine(directory ?? Path.Combine(Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData), "Ink Canvas Ultra", "CloudAlbum"), "connection.bin");
        }

        internal void Save(Connection connection)
        {
            var json = new JObject { ["server"] = connection.Server.AbsoluteUri, ["token"] = connection.Token };
            var bytes = Encoding.UTF8.GetBytes(json.ToString());
            try
            {
                var encrypted = ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                var temp = file + "." + Guid.NewGuid().ToString("N");
                try
                {
                    File.WriteAllBytes(temp, encrypted);
                    if (File.Exists(file)) File.Replace(temp, file, null);
                    else File.Move(temp, file);
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
            finally { Array.Clear(bytes, 0, bytes.Length); }
        }

        internal Connection Read()
        {
            if (!File.Exists(file)) return null;
            var bytes = ProtectedData.Unprotect(File.ReadAllBytes(file), null, DataProtectionScope.CurrentUser);
            try
            {
                var json = JObject.Parse(Encoding.UTF8.GetString(bytes));
                return Connection.Restore((string)json["server"], (string)json["token"]);
            }
            finally { Array.Clear(bytes, 0, bytes.Length); }
        }

        internal void Forget()
        {
            if (Directory.Exists(Path.GetDirectoryName(file))) File.Delete(file);
        }
    }
}
