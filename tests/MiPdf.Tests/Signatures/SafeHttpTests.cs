using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using MiPdf.Signatures;

namespace MiPdf.Tests.Signatures;

/// <summary>
/// The HTTP client for URLs from documents (SafeHttp): SocketsHttpHandler with a connect callback on .NET, a handler of
/// its own on netstandard2.0. A server on the loopback address answers with scripted responses; both handlers must
/// behave the same. The tests measure time-outs, so they run after the others, which would slow them down.
/// </summary>
[Collection(Security.SerialTests.Name)]
public sealed class SafeHttpTests : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly ConcurrentQueue<(string Method, string Path, Dictionary<string, string> Headers, byte[] Body)> _requests = new();
    private readonly int _port;

    public SafeHttpTests()
    {
        _listener.Start();
        _port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        // threads of its own: with all tests running, the thread pool of .NET Framework grows too slowly for the server
        Start(Serve);
    }

    private static void Start(Action work) => new Thread(() => work()) { IsBackground = true }.Start();

    public void Dispose() => _listener.Stop();

    private string Url(string path) => $"http://127.0.0.1:{_port}{path}";

    private void Serve()
    {
        while (true)
        {
            TcpClient client;
            try
            {
                client = _listener.AcceptTcpClient();
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException or InvalidOperationException)
            {
                return;
            }
            Start(() => Answer(client));
        }
    }

    private void Answer(TcpClient client)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                var head = new StringBuilder();
                while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
                {
                    int b = stream.ReadByte();
                    if (b < 0) return;
                    head.Append((char)b);
                }
                var lines = head.ToString().Split(["\r\n"], StringSplitOptions.RemoveEmptyEntries);
                var requestLine = lines[0].Split(' ');
                var headers = lines.Skip(1).Select(l => l.Split([':'], 2)).ToDictionary(p => p[0].Trim(), p => p[1].Trim(), StringComparer.OrdinalIgnoreCase);
                var body = new byte[headers.TryGetValue("Content-Length", out var length) ? int.Parse(length) : 0];
                for (int read = 0; read < body.Length;) read += stream.Read(body, read, body.Length - read);
                _requests.Enqueue((requestLine[0], requestLine[1], headers, body));
                if (requestLine[1] == "/stall")
                {
                    Thread.Sleep(5000);
                    return;
                }
                // one request per connection, as the final response says (otherwise .NET may send the next request on
                // a connection the server is closing)
                var text = Response(requestLine[0], requestLine[1], body);
                int final = text.LastIndexOf("HTTP/1.", StringComparison.Ordinal);
                text = text.Insert(text.IndexOf("\r\n", final, StringComparison.Ordinal) + 2, "Connection: close\r\n");
                var response = Encoding.ASCII.GetBytes(text);
                stream.Write(response, 0, response.Length);
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
            {
                // the client went away
            }
        }
    }

    private string Response(string method, string path, byte[] body) => path switch
    {
        "/length" => "HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nContent-Length: 5\r\n\r\nhello",
        "/chunked" => "HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\n\r\n5;name=value\r\nhello\r\n6\r\n world\r\n0\r\nX-Trailer: 1\r\n\r\n",
        "/close" => "HTTP/1.0 200 OK\r\n\r\nuntil the end",
        "/continue" => "HTTP/1.1 100 Continue\r\n\r\nHTTP/1.1 200 OK\r\nContent-Length: 2\r\n\r\nok",
        "/short" => "HTTP/1.1 200 OK\r\nContent-Length: 10\r\n\r\nabc",
        "/redirect" => "HTTP/1.1 302 Found\r\nLocation: /length\r\nContent-Length: 0\r\n\r\n",
        "/see-other" => "HTTP/1.1 303 See Other\r\nLocation: /echo\r\nContent-Length: 0\r\n\r\n",
        "/temporary" => "HTTP/1.1 307 Temporary Redirect\r\nLocation: /echo\r\nContent-Length: 0\r\n\r\n",
        "/loop" => "HTTP/1.1 302 Found\r\nLocation: /loop\r\nContent-Length: 0\r\n\r\n",
        "/to-localhost" => $"HTTP/1.1 302 Found\r\nLocation: http://localhost:{_port}/length\r\nContent-Length: 0\r\n\r\n",
        "/to-file" => "HTTP/1.1 302 Found\r\nLocation: file:///etc/passwd\r\nContent-Length: 0\r\n\r\n",
        "/echo" => Echo($"{method} {Encoding.ASCII.GetString(body)}"),
        "/not-found" => "HTTP/1.1 404 Not Found\r\nContent-Length: 4\r\n\r\nnone",
        "/crl" => Echo("-----BEGIN X509 CRL-----\nMAMCAQA=\n-----END X509 CRL-----\n"),
        _ => "HTTP/1.1 500 Internal Server Error\r\nContent-Length: 0\r\n\r\n",
    };

    private static string Echo(string text) => $"HTTP/1.1 200 OK\r\nContent-Length: {text.Length}\r\n\r\n{text}";

#if NETFRAMEWORK
    private const bool OwnHandlerEverywhere = true; // SafeHttp uses the handler of netstandard2.0
#else
    private const bool OwnHandlerEverywhere = false;
#endif

    /// <summary>The client of SafeHttp for this platform, or the handler of netstandard2.0 on every platform.</summary>
    private static HttpClient Client(bool ownHandler, IReadOnlyCollection<string>? allowedHosts = null, int timeoutSeconds = 10) =>
        ownHandler
            ? new HttpClient(new SafeHttpHandler((host, port, token) => SafeHttp.ConnectAsync(host, port, true, allowedHosts, token))
            {
                MaxAutomaticRedirections = 3,
                ConnectTimeout = TimeSpan.FromSeconds(10),
                IOTimeout = TimeSpan.FromSeconds(timeoutSeconds + 5),
            }) { Timeout = TimeSpan.FromSeconds(timeoutSeconds) }
            : SafeHttp.CreateClient(true, allowedHosts, TimeSpan.FromSeconds(timeoutSeconds));

    private static (HttpStatusCode Status, string Body) Get(HttpClient client, string url)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        using var response = client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult();
        return (response.StatusCode, response.Content.ReadAsStringAsync().GetAwaiter().GetResult());
    }

    private static string Post(HttpClient client, string url, string body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new ByteArrayContent(Encoding.ASCII.GetBytes(body)) };
        using var response = client.SendAsync(request).GetAwaiter().GetResult();
        return response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadsBodiesOfEveryKind(bool ownHandler)
    {
        using var client = Client(ownHandler);
        Assert.Equal((HttpStatusCode.OK, "hello"), Get(client, Url("/length")));
        Assert.Equal((HttpStatusCode.OK, "hello world"), Get(client, Url("/chunked")));
        Assert.Equal((HttpStatusCode.OK, "until the end"), Get(client, Url("/close")));
        Assert.Equal((HttpStatusCode.OK, "ok"), Get(client, Url("/continue")));
        Assert.Equal((HttpStatusCode.NotFound, "none"), Get(client, Url("/not-found")));
        Assert.Equal("POST data", Post(client, Url("/echo"), "data"));
        var request = _requests.Single(r => r.Method == "POST");
        Assert.Equal($"127.0.0.1:{_port}", request.Headers["Host"]);
        Assert.Equal("4", request.Headers["Content-Length"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ABodyThatEndsEarlyIsAnError(bool ownHandler)
    {
        using var client = Client(ownHandler);
        var error = Record.Exception(() => Get(client, Url("/short")));
        Assert.True(error is HttpRequestException or IOException, error?.ToString());
    }

    /// <summary>
    /// HttpClient buffers a body with asynchronous reads (BeginRead on .NET Framework, ReadAsync on .NET); those of the
    /// own handler read at once, on the calling thread, so that a busy thread pool does not hold up the request.
    /// </summary>
    [Theory]
    [InlineData("/length", "hello")]
    [InlineData("/chunked", "hello world")]
    [InlineData("/close", "until the end")]
    public void TheOwnHandlerBuffersBodiesAtOnce(string path, string body)
    {
        using var client = Client(ownHandler: true);
        Assert.Equal((true, body), Buffer(client, Url(path)));
    }

    /// <summary>Whether buffering the body was done when it returned, and the body.</summary>
    private static (bool AtOnce, string Body) Buffer(HttpClient client, string url)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        using var response = client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult();
        var buffering = response.Content.LoadIntoBufferAsync();
        bool atOnce = buffering.IsCompleted;
        buffering.GetAwaiter().GetResult();
        return (atOnce, response.Content.ReadAsStringAsync().GetAwaiter().GetResult());
    }

    /// <summary>
    /// Once connected, the own handler sends the request - also the body of a POST, which .NET Framework copies with
    /// BeginWrite - and reads the head of the response at once, on the calling thread.
    /// </summary>
    [Fact]
    public void TheOwnHandlerSendsAtOnce()
    {
        using var client = new HttpClient(new SafeHttpHandler((host, port, token) =>
        {
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
            socket.Connect(IPAddress.Parse(host), port);
            return Task.FromResult<Stream>(new NetworkStream(socket, ownsSocket: true));
        }));
        Assert.Equal((true, "POST data"), PostAtOnce(client, Url("/echo"), "data"));
    }

    /// <summary>Whether sending the request was done when it returned, and the body of the response.</summary>
    private static (bool AtOnce, string Body) PostAtOnce(HttpClient client, string url, string body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(body) };
        var sending = client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        bool atOnce = sending.IsCompleted;
        using var response = sending.GetAwaiter().GetResult();
        return (atOnce, response.Content.ReadAsStringAsync().GetAwaiter().GetResult());
    }

#if NETFRAMEWORK
    /// <summary>
    /// Names are resolved at once, on the calling thread: .NET Framework's own asynchronous resolution waits for the
    /// thread pool.
    /// </summary>
    [Fact]
    public void NamesAreResolvedAtOnce() => Assert.True(Dns.GetHostAddressesAsync("localhost", CancellationToken.None).IsCompleted);
#endif

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FollowsRedirectsAsDotNetDoes(bool ownHandler)
    {
        using var client = Client(ownHandler);
        Assert.Equal((HttpStatusCode.OK, "hello"), Get(client, Url("/redirect")));
        Assert.Equal("GET ", Post(client, Url("/see-other"), "data"));      // 303: GET without the body
        Assert.Equal("POST data", Post(client, Url("/temporary"), "data")); // 307: the same request
        // three redirects are followed, the fourth is returned
        while (_requests.TryDequeue(out _)) { }
        Assert.Equal(HttpStatusCode.Found, Get(client, Url("/loop")).Status);
        Assert.Equal(4, _requests.Count);
        // not to other schemes: the own handler returns the redirect, .NET follows it and fails on the missing host
        if (ownHandler || OwnHandlerEverywhere) Assert.Equal(HttpStatusCode.Found, Get(client, Url("/to-file")).Status);
        else Assert.ThrowsAny<Exception>(() => Get(client, Url("/to-file")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RedirectsAreCheckedAsTheFirstRequest(bool ownHandler)
    {
        using var client = Client(ownHandler, allowedHosts: ["127.0.0.1"]);
        Assert.Equal((HttpStatusCode.OK, "hello"), Get(client, Url("/redirect")));
        var error = Assert.ThrowsAny<HttpRequestException>(() => Get(client, Url("/to-localhost")));
        Assert.Contains("allowed hosts", error.ToString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PrivateAddressesAreBlocked(bool ownHandler)
    {
        using var client = ownHandler
            ? new HttpClient(new SafeHttpHandler((host, port, token) => SafeHttp.ConnectAsync(host, port, false, null, token)))
            : SafeHttp.CreateClient(false, null, TimeSpan.FromSeconds(10));
        var error = Assert.ThrowsAny<HttpRequestException>(() => Get(client, Url("/length")));
        Assert.Contains("private", error.ToString());
        Assert.Empty(_requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AServerThatDoesNotAnswerTimesOut(bool ownHandler)
    {
        using var client = Client(ownHandler, timeoutSeconds: 1);
        Assert.ThrowsAny<OperationCanceledException>(() => Get(client, Url("/stall")));
    }

    [Fact]
    public void TheRevocationSourceDownloadsCrls()
    {
        // the CRL distribution point of a certificate points to the server
        using var key = TestRsa.Create(2048);
        var request = new CertificateRequest("CN=CRL test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(CertificateRevocationListBuilder.BuildCrlDistributionPointExtension([Url("/crl")]));
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var source = new HttpRevocationSource { AllowPrivateNetworks = true };
        var crl = Assert.Single(source.GetCrls(certificate));
        Assert.Equal(Convert.FromBase64String("MAMCAQA="), crl); // PEM is converted to DER
    }
}
