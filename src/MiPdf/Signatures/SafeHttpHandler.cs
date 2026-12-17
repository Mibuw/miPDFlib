using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.ExceptionServices;
using System.Security.Authentication;
using System.Text;

namespace MiPdf.Signatures;

/// <summary>
/// An HTTP/1.1 handler that connects through a callback, for netstandard2.0: its HttpClientHandler cannot check the
/// addresses it connects to (SocketsHttpHandler and its ConnectCallback are not part of it), so <see cref="SafeHttp"/>
/// could not stop requests to internal networks. It follows redirects as SocketsHttpHandler does (each one connects
/// through the callback again), sends "Connection: close" and keeps no connections and uses no proxy. Compiled for all
/// targets so that the tests run it everywhere.
/// </summary>
/// <param name="connect">Opens a connection to a host and port (or throws HttpRequestException).</param>
internal sealed class SafeHttpHandler(Func<string, int, CancellationToken, Task<Stream>> connect) : HttpMessageHandler
{
    /// <summary>The largest response header, as in .NET.</summary>
    private const int MaxHeaderBytes = 64 * 1024;

    private static readonly Encoding Latin1 = Encoding.GetEncoding("iso-8859-1");

    /// <summary>Redirects that are followed; the response of the next one is returned as is.</summary>
    public int MaxAutomaticRedirections { get; init; } = 50;

    /// <summary>How long connecting may take (with a TLS handshake: until the connection is open).</summary>
    public TimeSpan ConnectTimeout { get; init; } = Timeout.InfiniteTimeSpan;

    /// <summary>How long a read or write may wait for the server, also while the body is read.</summary>
    public TimeSpan IOTimeout { get; init; } = TimeSpan.FromSeconds(30);

#if !NETSTANDARD2_0
    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) =>
        SendAsync(request, cancellationToken).ConfigureAwait(false).GetAwaiter().GetResult();
#endif

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri is not { IsAbsoluteUri: true } uri) throw new InvalidOperationException("The request has no absolute URI.");
        byte[]? body = null;
        if (request.Content != null)
        {
            // not ReadAsByteArrayAsync: .NET Framework writes the content to its buffer with BeginWrite, which MemoryStream
            // leaves to the thread pool
            using var buffer = new ContentBuffer();
            await request.Content.CopyToAsync(buffer).ConfigureAwait(false);
            body = buffer.ToArray();
        }
        for (int redirects = 0; ; redirects++)
        {
            var response = await SendOnceAsync(request, uri, body, cancellationToken).ConfigureAwait(false);
            response.RequestMessage = request;
            if (RedirectTarget(uri, response) is not { } target || redirects >= MaxAutomaticRedirections) return response;
            response.Dispose();
            // as in .NET: no credentials for the next host, and GET after some redirects of a POST
            request.Headers.Authorization = null;
            if (ForcesGet(response.StatusCode, request.Method))
            {
                request.Method = HttpMethod.Get;
                request.Content = null;
                body = null;
            }
            request.RequestUri = uri = target;
        }
    }

    /// <summary>Where a response redirects to, as in .NET: null if it is no redirect or one that is not followed.</summary>
    private static Uri? RedirectTarget(Uri uri, HttpResponseMessage response)
    {
        switch (response.StatusCode)
        {
            case HttpStatusCode.MultipleChoices:
            case HttpStatusCode.Moved:
            case HttpStatusCode.Found:
            case HttpStatusCode.SeeOther:
            case HttpStatusCode.TemporaryRedirect:
            case (HttpStatusCode)308:
                break;
            default:
                return null;
        }
        if (response.Headers.Location is not { } location) return null;
        if (!location.IsAbsoluteUri) location = new Uri(uri, location);
        if (!string.IsNullOrEmpty(uri.Fragment) && string.IsNullOrEmpty(location.Fragment))
            location = new UriBuilder(location) { Fragment = uri.Fragment.Substring(1) }.Uri;
        bool secure = uri.Scheme == Uri.UriSchemeHttps;
        // not from HTTPS to HTTP, and only to HTTP(S)
        if (location.Scheme != Uri.UriSchemeHttps && (secure || location.Scheme != Uri.UriSchemeHttp)) return null;
        return location;
    }

    private static bool ForcesGet(HttpStatusCode status, HttpMethod method) => status switch
    {
        HttpStatusCode.Moved or HttpStatusCode.Found or HttpStatusCode.MultipleChoices => method == HttpMethod.Post,
        HttpStatusCode.SeeOther => method != HttpMethod.Get && method != HttpMethod.Head,
        _ => false,
    };

    private async Task<HttpResponseMessage> SendOnceAsync(HttpRequestMessage request, Uri uri, byte[]? body, CancellationToken cancellationToken)
    {
        bool secure = uri.Scheme == Uri.UriSchemeHttps;
        if (!secure && uri.Scheme != Uri.UriSchemeHttp) throw new NotSupportedException($"The '{uri.Scheme}' scheme is not supported.");
        string host = uri.HostNameType == UriHostNameType.IPv6 ? uri.DnsSafeHost : uri.IdnHost;
        int port = uri.Port;

        Stream stream;
        using (var connectCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            if (ConnectTimeout != Timeout.InfiniteTimeSpan) connectCancellation.CancelAfter(ConnectTimeout);
            try
            {
                stream = await connect(host, port, connectCancellation.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new HttpRequestException($"The connection to {host}:{port} timed out.");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new HttpRequestException($"{ex.Message} ({host}:{port})", ex);
            }
        }

        // from here on the work is synchronous, with timeouts for the socket and cancellation by closing it
        try
        {
            using (cancellationToken.Register(stream.Dispose))
            {
                if (stream.CanTimeout) stream.ReadTimeout = stream.WriteTimeout = (int)IOTimeout.TotalMilliseconds;
                if (secure)
                {
                    var tls = new SslStream(stream, leaveInnerStreamOpen: false);
                    stream = tls;
                    tls.AuthenticateAsClient(host);
                }
                var head = Latin1.GetBytes(RequestHead(request, uri, body));
                stream.Write(head, 0, head.Length);
                if (body != null) stream.Write(body, 0, body.Length);
                stream.Flush();
                return ReadResponse(new Connection(stream), request.Method);
            }
        }
        catch (Exception ex)
        {
            stream.Dispose();
            if (cancellationToken.IsCancellationRequested && ex is not OperationCanceledException) throw new OperationCanceledException(cancellationToken);
            if (ex is IOException or SocketException or ObjectDisposedException or AuthenticationException)
                throw new HttpRequestException($"An error occurred while sending the request ({host}:{port}): {ex.Message}", ex);
            throw;
        }
    }

    private static string RequestHead(HttpRequestMessage request, Uri uri, byte[]? body)
    {
        string hostHeader = uri.HostNameType == UriHostNameType.IPv6 ? $"[{uri.DnsSafeHost.Split('%')[0]}]" : uri.IdnHost;
        if (!uri.IsDefaultPort) hostHeader += ":" + uri.Port;
        var head = new StringBuilder();
        head.Append(request.Method.Method).Append(' ').Append(uri.PathAndQuery).Append(" HTTP/1.1\r\n");
        head.Append("Host: ").Append(hostHeader).Append("\r\n");
        foreach (var header in request.Headers)
        {
            if (header.Key.Equals("Host", StringComparison.OrdinalIgnoreCase) ||
                header.Key.Equals("Connection", StringComparison.OrdinalIgnoreCase) ||
                header.Key.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
                continue;
            head.Append(header.Key).Append(": ").Append(string.Join(", ", header.Value)).Append("\r\n");
        }
        if (request.Content != null)
            foreach (var header in request.Content.Headers)
                if (!header.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                    head.Append(header.Key).Append(": ").Append(string.Join(", ", header.Value)).Append("\r\n");
        if (body != null || request.Method == HttpMethod.Post || request.Method == HttpMethod.Put)
            head.Append("Content-Length: ").Append(body?.Length ?? 0).Append("\r\n");
        head.Append("Connection: close\r\n\r\n");
        return head.ToString();
    }

    private static HttpResponseMessage ReadResponse(Connection connection, HttpMethod method)
    {
        int budget = MaxHeaderBytes;
        while (true)
        {
            string status = connection.ReadLine(ref budget) ?? throw new IOException("The response ended prematurely.");
            // "HTTP/1.1 200 OK"
            if (status.Length < 12 || !status.StartsWith("HTTP/1.", StringComparison.Ordinal) || status[7] is not ('0' or '1') || status[8] != ' ' ||
                !int.TryParse(status.Substring(9, 3), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int code) ||
                code < 100 || (status.Length > 12 && status[12] != ' '))
                throw new HttpRequestException("The server returned an invalid or unrecognized response.");
            var headers = new List<(string Name, string Value)>();
            for (string? line; !string.IsNullOrEmpty(line = connection.ReadLine(ref budget));)
            {
                if (line![0] is ' ' or '\t' && headers.Count > 0)
                {
                    // an obsolete continuation line
                    headers[^1] = (headers[^1].Name, headers[^1].Value + " " + line.Trim());
                    continue;
                }
                int colon = line.IndexOf(':');
                if (colon <= 0) throw new HttpRequestException("The server returned an invalid or unrecognized response.");
                headers.Add((line.Substring(0, colon).Trim(), line.Substring(colon + 1).Trim()));
            }
            if (code is >= 100 and < 200 and not 101) continue; // informational: the response follows

            var response = new HttpResponseMessage((HttpStatusCode)code)
            {
                Version = new Version(1, status[7] - '0'),
                ReasonPhrase = status.Length > 13 ? status.Substring(13) : "",
            };
            bool chunked = headers.Any(h => h.Name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase) &&
                                            h.Value.IndexOf("chunked", StringComparison.OrdinalIgnoreCase) >= 0);
            long? length = null;
            foreach (var (name, value) in headers)
                if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                    length = long.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long n)
                        ? n : throw new HttpRequestException("The server returned an invalid Content-Length.");
            bool noBody = method == HttpMethod.Head || code is 204 or 304;
            response.Content = new StreamContent(new BodyStream(connection, noBody ? 0 : chunked ? null : length, !noBody && chunked));
            foreach (var (name, value) in headers)
                if (!response.Headers.TryAddWithoutValidation(name, value))
                    response.Content.Headers.TryAddWithoutValidation(name, value);
            return response;
        }
    }

    /// <summary>The connection, read through a buffer.</summary>
    private sealed class Connection(Stream stream) : IDisposable
    {
        private readonly byte[] _buffer = new byte[8192];
        private int _position, _length;

        /// <summary>A line without its line break; null at the end of the data.</summary>
        public string? ReadLine(ref int budget)
        {
            var line = new StringBuilder();
            while (true)
            {
                if (_position == _length && !Fill()) return line.Length > 0 ? line.ToString() : null;
                if (--budget < 0) throw new HttpRequestException($"The response headers are larger than {MaxHeaderBytes} bytes.");
                char c = (char)_buffer[_position++];
                if (c == '\n')
                {
                    if (line.Length > 0 && line[line.Length - 1] == '\r') line.Length--;
                    return line.ToString();
                }
                line.Append(c);
            }
        }

        public int Read(byte[] buffer, int offset, int count)
        {
            if (_position == _length && !Fill()) return 0;
            int n = Math.Min(count, _length - _position);
            Buffer.BlockCopy(_buffer, _position, buffer, offset, n);
            _position += n;
            return n;
        }

        private bool Fill()
        {
            _position = 0;
            _length = Math.Max(0, stream.Read(_buffer, 0, _buffer.Length));
            return _length > 0;
        }

        public void Dispose() => stream.Dispose();
    }

    /// <summary>The body of a response: of a known length, in chunks, or to the end of the connection.</summary>
    private sealed class BodyStream(Connection connection, long? length, bool chunked) : Stream
    {
        private long _remaining = length ?? -1;
        private long _chunkRemaining;
        private bool _inChunks, _done;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_done || count == 0) return 0;
            if (chunked)
            {
                if (_chunkRemaining == 0 && !NextChunk()) return 0;
                int read = connection.Read(buffer, offset, (int)Math.Min(count, _chunkRemaining));
                if (read == 0) throw new IOException("The response ended prematurely.");
                _chunkRemaining -= read;
                return read;
            }
            if (_remaining == 0)
            {
                _done = true;
                return 0;
            }
            int n = connection.Read(buffer, offset, _remaining > 0 ? (int)Math.Min(count, _remaining) : count);
            if (_remaining < 0)
            {
                if (n == 0) _done = true; // the end of the connection ends the body
                return n;
            }
            if (n == 0) throw new IOException("The response ended prematurely.");
            _remaining -= n;
            return n;
        }

        // HttpClient reads the body asynchronously when it buffers it (with BeginRead on .NET Framework, ReadAsync on
        // .NET), and Stream's own versions of them read on the thread pool: when it is busy, the request waits until it
        // times out. They read here at once, on the calling thread, as Read does.
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested) return Task.FromCanceled<int>(cancellationToken);
            try
            {
                return Task.FromResult(Read(buffer, offset, count));
            }
            catch (Exception ex)
            {
                return Task.FromException<int>(ex);
            }
        }

#if !NETSTANDARD2_0
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (cancellationToken.IsCancellationRequested) return ValueTask.FromCanceled<int>(cancellationToken);
            try
            {
                return new ValueTask<int>(Read(buffer.Span));
            }
            catch (Exception ex)
            {
                return ValueTask.FromException<int>(ex);
            }
        }
#endif

        public override IAsyncResult BeginRead(byte[] buffer, int offset, int count, AsyncCallback? callback, object? state) =>
            Completed.Run(() => Read(buffer, offset, count), callback, state);

        public override int EndRead(IAsyncResult asyncResult) => Completed.End(asyncResult);

        /// <summary>Reads the size of the next chunk (RFC 9112, 7.1); false after the last one and its trailers.</summary>
        private bool NextChunk()
        {
            int budget = MaxHeaderBytes;
            if (_inChunks && connection.ReadLine(ref budget) is not "") throw new IOException("The response has invalid chunks.");
            _inChunks = true;
            string line = connection.ReadLine(ref budget) ?? throw new IOException("The response ended prematurely.");
            int end = line.IndexOf(';');
            string size = (end >= 0 ? line.Substring(0, end) : line).Trim();
            if (size.Length == 0 || size.Length > 15 ||
                !long.TryParse(size, System.Globalization.NumberStyles.AllowHexSpecifier, System.Globalization.CultureInfo.InvariantCulture, out _chunkRemaining))
                throw new IOException("The response has invalid chunks.");
            if (_chunkRemaining > 0) return true;
            // the last chunk: trailers up to an empty line
            while (connection.ReadLine(ref budget) is { Length: > 0 }) { }
            _done = true;
            return false;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) connection.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>The buffer of a request body: it also writes at once when it is asked to with BeginWrite.</summary>
    private sealed class ContentBuffer : MemoryStream
    {
        public override IAsyncResult BeginWrite(byte[] buffer, int offset, int count, AsyncCallback? callback, object? state) =>
            Completed.Run(() =>
            {
                Write(buffer, offset, count);
                return count;
            }, callback, state);

        public override void EndWrite(IAsyncResult asyncResult) => Completed.End(asyncResult);
    }

    /// <summary>An asynchronous read or write (APM) that is done when it begins.</summary>
    private sealed class Completed(object? state) : IAsyncResult
    {
        private int _bytes;
        private ExceptionDispatchInfo? _error;
        private ManualResetEvent? _handle;

        public object? AsyncState => state;
        public bool CompletedSynchronously => true;
        public bool IsCompleted => true;
        public WaitHandle AsyncWaitHandle => LazyInitializer.EnsureInitialized(ref _handle, () => new ManualResetEvent(true))!;

        public static IAsyncResult Run(Func<int> operation, AsyncCallback? callback, object? state)
        {
            var result = new Completed(state);
            try
            {
                result._bytes = operation();
            }
            catch (Exception ex)
            {
                result._error = ExceptionDispatchInfo.Capture(ex);
            }
            callback?.Invoke(result);
            return result;
        }

        public static int End(IAsyncResult asyncResult)
        {
            var result = asyncResult as Completed ?? throw new ArgumentException("The result is not one of this stream.", nameof(asyncResult));
            result._error?.Throw();
            return result._bytes;
        }
    }
}
