using System.Net;

// Simulate an interrupted client after the isolated test server has already
// committed three different writes. The server still performs all operations.
internal sealed class AlbumInterruption : DelegatingHandler
{
  public int OriginalPosts { get; private set; }
  public int ContentChecks { get; private set; }
  public int Creates { get; private set; }
  public int LostResponses { get; private set; }
  readonly HashSet<string> interrupted = new();

  public AlbumInterruption() : base(new HttpClientHandler {
    AllowAutoRedirect = false, UseCookies = false, UseProxy = false
  }) {}

  protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
  {
    var path = request.RequestUri.AbsolutePath;
    if (request.Method == HttpMethod.Post && path == "/api/assets") OriginalPosts++;
    if (request.Method == HttpMethod.Post && path == "/api/assets/bulk-upload-check") ContentChecks++;
    var response = await base.SendAsync(request, cancellation);
    if (path != "/api/albums" && !path.StartsWith("/api/albums/", StringComparison.Ordinal)) return response;
    if (!response.IsSuccessStatusCode || request.Method == HttpMethod.Get) return response;
    if (request.Method == HttpMethod.Post) Creates++;
    if (!interrupted.Add(request.Method.Method)) return response;
    LostResponses++;
    response.Dispose();
    return new HttpResponseMessage(HttpStatusCode.InternalServerError);
  }
}
