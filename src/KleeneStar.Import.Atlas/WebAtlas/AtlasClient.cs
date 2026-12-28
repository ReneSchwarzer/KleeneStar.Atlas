using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;

namespace KleeneStar.Import.Atlas.WebAtlas
{
    /// <summary>
    /// Reads the REST interface of a Jira or Confluence installation. It only ever sends
    /// <c>GET</c>, so an import cannot change the source.
    /// </summary>
    /// <remarks>
    /// The credentials go to the configured address only: an address an answer names on another
    /// host is refused, and a redirect of a download loses them. A redirect of a REST request is
    /// not followed, since it leads to a sign-in page. A server that asks to slow down
    /// (<c>429</c>, <c>503</c>) is obeyed.
    /// </remarks>
    internal sealed class AtlasClient : IDisposable
    {
        /// <summary>
        /// The oldest major version supported.
        /// </summary>
        public const int MinimumVersion = 8;

        private const int Attempts = 5;
        private const long MaxAnswer = 256L * 1024 * 1024;

        private readonly AtlasConnection _connection;
        private readonly AtlasSettings _settings;
        private readonly CancellationToken _token;
        private readonly HttpClient _api;
        private readonly HttpClient _files;

        /// <summary>
        /// Gets or sets what carries the requests instead of the network, for tests.
        /// </summary>
        internal static Func<HttpMessageHandler> Transport { get; set; }

        /// <summary>
        /// Gets the address of the installation.
        /// </summary>
        public AtlasSite Site { get; }

        /// <summary>
        /// Initializes a new instance of the class.
        /// </summary>
        /// <param name="connection">The connection.</param>
        /// <param name="settings">The settings.</param>
        /// <param name="token">Ends the requests.</param>
        public AtlasClient(AtlasConnection connection, AtlasSettings settings, CancellationToken token)
        {
            _connection = connection;
            _settings = settings;
            _token = token;
            Site = connection.IsConfigured ? new AtlasSite(connection.BaseUri) : throw new AtlasException("connection", connection.Name);
            _api = Create(followRedirects: false);
            _files = Create(followRedirects: true);
        }

        /// <summary>
        /// Reads the version of the installation and refuses one that is not supported.
        /// </summary>
        /// <returns>The version, or <see langword="null"/> when it does not tell.</returns>
        public string Version()
        {
            string version;

            if (_connection.Product == AtlasProduct.Jira)
            {
                var info = Get("rest/api/2/serverInfo");

                version = info.Text("version");

                if (string.Equals(info.Text("deploymentType"), "Cloud", StringComparison.OrdinalIgnoreCase))
                {
                    throw new AtlasException("cloud", _connection.Name);
                }
            }
            else
            {
                // Confluence tells its version in the manifest of the application links, as XML
                version = Regex.Match(ReadText("rest/applinks/1.0/manifest"), @"version""?\s*[>:]\s*""?(\d+(?:\.\d+)*)").Groups[1].Value;
            }

            if (string.IsNullOrEmpty(version))
            {
                return null;
            }

            if (int.TryParse(version.Split('.')[0], out var major) && major < MinimumVersion)
            {
                throw new AtlasException("version", _connection.Name, version);
            }

            return version;
        }

        /// <summary>
        /// Reads an address.
        /// </summary>
        /// <param name="path">The address below the base address.</param>
        /// <returns>The answer.</returns>
        /// <exception cref="AtlasException">The request was refused or answered no JSON.</exception>
        public JsonElement Get(string path)
        {
            return TryGet(path, out var answer) ? answer : throw new AtlasException("notfound", _connection.Name, path.Split('?')[0]);
        }

        /// <summary>
        /// Reads an address that may not exist or not be readable for the account.
        /// </summary>
        /// <param name="path">The address below the base address.</param>
        /// <param name="answer">The answer.</param>
        /// <returns><see langword="false"/> for <c>403</c> and <c>404</c>.</returns>
        public bool TryGet(string path, out JsonElement answer)
        {
            return Probe(path, out answer) == HttpStatusCode.OK;
        }

        /// <summary>
        /// Reads an address and tells a missing one from a closed one.
        /// </summary>
        /// <param name="path">The address below the base address.</param>
        /// <param name="answer">The answer.</param>
        /// <returns><c>OK</c>, <c>Forbidden</c> or <c>NotFound</c>; anything else is thrown.</returns>
        public HttpStatusCode Probe(string path, out JsonElement answer)
        {
            answer = default;

            using var response = Send(_api, new Uri(Site.BaseUri, path));

            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
            {
                return response.StatusCode;
            }

            Demand(response, path);

            try
            {
                using var stream = response.Content.ReadAsStream(_token);
                using var document = JsonDocument.Parse(stream);

                answer = document.RootElement.Clone();

                return HttpStatusCode.OK;
            }
            catch (Exception ex) when (ex is JsonException or IOException or HttpRequestException)
            {
                throw new AtlasException("answer", _connection.Name, ex.Message);
            }
        }

        /// <summary>
        /// Reads a paged list of Confluence to its end.
        /// </summary>
        /// <param name="path">The address without the paging parameters.</param>
        /// <param name="optional">Whether a missing or closed list counts as empty.</param>
        /// <returns>The entries.</returns>
        public IEnumerable<JsonElement> List(string path, bool optional = false)
        {
            var size = Math.Clamp(_settings.PageSize, 1, 200);
            var start = 0;
            string first = null;

            while (true)
            {
                var address = $"{path}{(path.Contains('?') ? '&' : '?')}start={start}&limit={size}";

                if (!TryGet(address, out var page))
                {
                    if (optional)
                    {
                        yield break;
                    }

                    throw new AtlasException("notfound", _connection.Name, path.Split('?')[0]);
                }

                var entries = page.ValueKind == JsonValueKind.Array ? [.. page.EnumerateArray()] : page.Entries("results").ToList();

                // a list that starts over ignores the paging, and would never end
                if (entries.Count == 0 || (first is not null && entries[0].Text("id") == first))
                {
                    yield break;
                }

                first ??= entries[0].Text("id");

                foreach (var entry in entries)
                {
                    yield return entry;
                }

                // the server may answer fewer entries than asked for (its own limit) and still
                // have more; the link to the next page tells
                if (!page.At("_links", "next").Exists() && entries.Count < size)
                {
                    yield break;
                }

                start += entries.Count;
            }
        }

        /// <summary>
        /// Downloads a file.
        /// </summary>
        /// <param name="address">The address, absolute or below the base address.</param>
        /// <param name="contentType">The type the original is known by.</param>
        /// <returns>The content, or <see langword="null"/> when the file cannot be read.</returns>
        public byte[] Download(string address, string contentType)
        {
            var uri = Site.Resolve(address);

            if (uri is null || !Site.IsOwn(uri))
            {
                return null;
            }

            using var response = Send(_files, uri);

            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            // a sign-in page in place of the file
            if (response.Content.Headers.ContentType?.MediaType == "text/html" && contentType?.Contains("html", StringComparison.OrdinalIgnoreCase) != true)
            {
                return null;
            }

            var limit = Math.Max(1, _settings.MaxAttachmentMegabytes) * 1024L * 1024L;

            if (response.Content.Headers.ContentLength > limit)
            {
                return null;
            }

            try
            {
                using var stream = response.Content.ReadAsStream(_token);
                using var memory = new MemoryStream();
                var buffer = new byte[81920];

                for (int read; (read = stream.Read(buffer)) > 0;)
                {
                    _token.ThrowIfCancellationRequested();

                    if (memory.Length + read > limit)
                    {
                        return null;
                    }

                    memory.Write(buffer, 0, read);
                }

                return memory.ToArray();
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException)
            {
                return null;
            }
        }

        /// <summary>
        /// Closes the connections.
        /// </summary>
        public void Dispose()
        {
            _api.Dispose();
            _files.Dispose();
        }

        /// <summary>
        /// Reads an address as text; an address that does not exist is empty.
        /// </summary>
        private string ReadText(string path)
        {
            using var response = Send(_api, new Uri(Site.BaseUri, path));

            return response.IsSuccessStatusCode ? response.Content.ReadAsStringAsync(_token).GetAwaiter().GetResult() : string.Empty;
        }

        /// <summary>
        /// Turns a refusal into a problem the reader understands.
        /// </summary>
        private void Demand(HttpResponseMessage response, string path)
        {
            if (response.IsSuccessStatusCode)
            {
                return;
            }

            // a REST request is redirected to the sign-in page only
            throw response.StatusCode == HttpStatusCode.Unauthorized || (int)response.StatusCode is >= 300 and < 400
                ? new AtlasException("credentials", _connection.Name)
                : new AtlasException("status", _connection.Name, ((int)response.StatusCode).ToString(), path.Split('?')[0]);
        }

        /// <summary>
        /// Sends a request, again after a pause when the server is busy or the connection broke.
        /// </summary>
        private HttpResponseMessage Send(HttpClient client, Uri uri)
        {
            for (var attempt = 1; ; attempt++)
            {
                _token.ThrowIfCancellationRequested();

                if (_settings.DelayMilliseconds > 0)
                {
                    _token.WaitHandle.WaitOne(_settings.DelayMilliseconds);
                }

                TimeSpan pause;

                try
                {
                    var response = client.SendAsync(new HttpRequestMessage(HttpMethod.Get, uri), HttpCompletionOption.ResponseHeadersRead, _token).GetAwaiter().GetResult();

                    if (attempt >= Attempts || response.StatusCode is not (HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable or HttpStatusCode.BadGateway or HttpStatusCode.GatewayTimeout))
                    {
                        return response;
                    }

                    pause = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(1 << attempt);
                    response.Dispose();
                }
                catch (Exception ex) when (ex is HttpRequestException || (ex is OperationCanceledException && !_token.IsCancellationRequested))
                {
                    if (attempt >= Attempts)
                    {
                        throw new AtlasException("unreachable", _connection.Name, (ex.InnerException ?? ex).Message);
                    }

                    pause = TimeSpan.FromSeconds(attempt);
                }

                _token.WaitHandle.WaitOne(pause > TimeSpan.FromMinutes(2) ? TimeSpan.FromMinutes(2) : pause);
            }
        }

        /// <summary>
        /// Creates a client that signs in with every request.
        /// </summary>
        private HttpClient Create(bool followRedirects)
        {
            var client = new HttpClient(Transport?.Invoke() ?? new SocketsHttpHandler
            {
                AllowAutoRedirect = followRedirects,
                MaxAutomaticRedirections = 3,
                UseCookies = false,
                AutomaticDecompression = DecompressionMethods.All,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5)
            })
            {
                Timeout = TimeSpan.FromMinutes(2),
                MaxResponseContentBufferSize = MaxAnswer
            };

            client.DefaultRequestHeaders.Authorization = !string.IsNullOrWhiteSpace(_connection.AccessToken)
                ? new AuthenticationHeaderValue("Bearer", _connection.AccessToken.Trim())
                : new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{_connection.UserName}:{_connection.Password}")));
            client.DefaultRequestHeaders.UserAgent.ParseAdd("KleeneStar-Import");

            if (!followRedirects)
            {
                client.DefaultRequestHeaders.Accept.ParseAdd("application/json, application/xml;q=0.5");
            }

            return client;
        }
    }
}
