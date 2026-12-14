using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace Chalmers.ILL.MediaItems
{
    /// <summary>
    /// Fetches a document that a user has pointed out by URL (ImportFromUrl). Only public internet
    /// addresses are contacted; the check is made on every connection, so redirects and names that
    /// resolve differently later are covered too.
    /// </summary>
    public class DocumentDownloader
    {
        public sealed class Document
        {
            public Uri FinalUri;
            public string ContentType;
            public string ContentDisposition;
            public byte[] Data;
        }

        public const long MaxBytes = 200L * 1024 * 1024;
        private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);

        private readonly Func<IPAddress, bool> _isAllowed;

        public DocumentDownloader() : this(IsPublic) { }

        public DocumentDownloader(Func<IPAddress, bool> isAllowed)
        {
            _isAllowed = isAllowed;
        }

        public Document Download(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                throw new ArgumentException("Only http and https addresses can be imported.");

            // A handler per download: the cookies a site sets on the way through its redirects
            // belong to this download only.
            using var handler = new SocketsHttpHandler
            {
                UseProxy = false,
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = 10,
                UseCookies = true,
                CookieContainer = new CookieContainer(),
                AutomaticDecompression = DecompressionMethods.All,
                ConnectCallback = ConnectAsync,
            };
            using var client = new HttpClient(handler) { Timeout = Timeout };
            using var response = client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult();
            response.EnsureSuccessStatusCode();

            if (response.Content.Headers.ContentLength > MaxBytes)
                throw new InvalidOperationException("The document is too large.");

            var data = ReadAtMost(response.Content.ReadAsStream(), MaxBytes);
            return new Document
            {
                FinalUri = response.RequestMessage.RequestUri,
                ContentType = response.Content.Headers.ContentType?.ToString(),
                ContentDisposition = response.Content.Headers.TryGetValues("Content-Disposition", out var cd) ? string.Join(", ", cd) : null,
                Data = data,
            };
        }

        private static byte[] ReadAtMost(Stream stream, long max)
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
            {
                if (buffer.Length + read > max)
                    throw new InvalidOperationException("The document is too large.");
                buffer.Write(chunk, 0, read);
            }
            return buffer.ToArray();
        }

        private async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
        {
            var host = context.DnsEndPoint.Host;
            var addresses = IPAddress.TryParse(host, out var literal)
                ? new[] { literal }
                : await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
            var allowed = addresses.Where(_isAllowed).ToArray();
            if (allowed.Length == 0)
                throw new HttpRequestException("The address " + host + " cannot be imported from.");

            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(allowed, context.DnsEndPoint.Port, cancellationToken).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        public static bool IsPublic(IPAddress address)
        {
            if (address.IsIPv4MappedToIPv6)
                address = address.MapToIPv4();

            if (address.AddressFamily == AddressFamily.InterNetwork)
            {
                var b = address.GetAddressBytes();
                if (b[0] == 0 || b[0] == 10 || b[0] == 127) return false;
                if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return false;   // 100.64/10
                if (b[0] == 169 && b[1] == 254) return false;                   // 169.254/16
                if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return false;      // 172.16/12
                if (b[0] == 192 && b[1] == 168) return false;                   // 192.168/16
                if (b[0] == 192 && b[1] == 0 && b[2] == 0) return false;        // 192.0.0/24
                if (b[0] == 198 && (b[1] == 18 || b[1] == 19)) return false;    // 198.18/15
                if (b[0] >= 224) return false;                                  // multicast, reserved, broadcast
                return true;
            }

            if (address.AddressFamily == AddressFamily.InterNetworkV6)
            {
                if (IPAddress.IPv6Loopback.Equals(address) || IPAddress.IPv6Any.Equals(address)) return false;
                if (address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast || address.IsIPv6UniqueLocal) return false;
                var b = address.GetAddressBytes();
                if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xff && b[3] == 0x9b) return false; // NAT64 64:ff9b::/96
                if (b[0] == 0x20 && b[1] == 0x02) return false;                                  // 6to4 2002::/16
                return (b[0] & 0xe0) == 0x20;                                                    // global unicast 2000::/3
            }

            return false;
        }
    }
}
